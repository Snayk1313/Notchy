using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// Runs Claude Code in headless mode ("claude -p") for Notchy Chat and streams the answer back.
/// Uses the user's own Claude Code login; nothing else is needed.
/// </summary>
public sealed class ClaudeRunner : IChatRunner
{
    public static readonly string WorkDir = Path.Combine(AppSettings.Folder, "chat");

    private readonly Dispatcher _ui;
    private Process? _proc;
    private int _runId;

    /// <summary>Full answer text so far (UI thread).</summary>
    public event Action<string>? TextChanged;

    /// <summary>Final text and whether it is an error (UI thread).</summary>
    public event Action<string, bool>? Finished;

    public event Action<string>? Searching;

    /// <summary>It may search the internet (and only that: what it reads there must not reach the PC's files), and only the answer's own message counts, not what it says between searches.</summary>
    public bool Research { get; set; }

    public bool Busy { get; private set; }

    public ClaudeRunner(Dispatcher ui) => _ui = ui;

    /// <summary>Official install first, then PATH, then the copy bundled with the Claude desktop app.</summary>
    public static string? FindClaude()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new List<string> { Path.Combine(home, ".local", "bin", "claude.exe") };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            candidates.Add(Path.Combine(dir.Trim(), "claude.exe"));
            candidates.Add(Path.Combine(dir.Trim(), "claude.cmd"));
        }
        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        try
        {
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
            if (Directory.Exists(data))
            {
                var bundled = Directory.GetDirectories(data)
                    .Select(d => Path.Combine(d, "claude-code"))
                    .Where(Directory.Exists)
                    .SelectMany(d => Directory.GetFiles(d, "claude.exe", SearchOption.AllDirectories))
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (bundled != null) return bundled;
            }
        }
        catch
        {
            // ignore
        }
        return null;
    }

    /// <summary>Checks "claude auth status" (off the UI thread). Returns (found, loggedIn, path).</summary>
    public static Task<(bool found, bool loggedIn, string? path)> CheckAsync() =>
        // looking for the exe and starting it take a moment: never on the UI thread (it made the window stutter)
        Task.Run(CheckCoreAsync);

    private static async Task<(bool found, bool loggedIn, string? path)> CheckCoreAsync()
    {
        var exe = FindClaude();
        if (exe == null) return (false, false, null);
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("auth");
            psi.ArgumentList.Add("status");
            psi.Environment["NOTCHY_CHAT"] = "1";
            using var p = Process.Start(psi)!;
            string output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return (true, output.Contains("\"loggedIn\": true") || output.Contains("\"loggedIn\":true"), exe);
        }
        catch
        {
            return (true, false, exe);
        }
    }

    /// <summary>Claude Code's own words for "never signed in" or "the sign-in ran out" (both fixed by Entrar in Settings).</summary>
    internal static bool IsLoginError(string text) =>
        new[] { "Not logged in", "/login", "auth login", "Failed to authenticate", "authentication_error", "OAuth token", "Invalid API key" }
            .Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));

    /// <summary>"claude auth login" with no window: it opens the browser itself and ends once you have signed in there.</summary>
    public static Task<Process?> StartLoginAsync() => Task.Run(() =>
    {
        var exe = FindClaude();
        if (exe == null) return null;
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true, // (its "paste code here" prompt then never waits on a console)
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("auth");
        psi.ArgumentList.Add("login");
        psi.Environment["NOTCHY_CHAT"] = "1";
        try
        {
            var p = Process.Start(psi)!;
            p.OutputDataReceived += (_, _) => { }; // (read so a full pipe never stalls it)
            p.ErrorDataReceived += (_, _) => { };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return p;
        }
        catch
        {
            return (Process?)null;
        }
    });

    /// <summary>Their settings stay only when the login may depend on them (an API key helper, a gateway in "env").</summary>
    private static bool UserSettingsNeeded()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(ClaudeHooks.SettingsPath));
            foreach (var key in new[] { "env", "apiKeyHelper", "awsAuthRefresh", "awsCredentialExport" })
                if (doc.RootElement.TryGetProperty(key, out _)) return true;
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    public void Cancel()
    {
        _runId++;
        // (ending it and its children takes a moment: not on the UI thread)
        if (_proc is { } old)
            _ = Task.Run(() =>
            {
                try { if (!old.HasExited) old.Kill(true); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            });
        _proc = null;
        Busy = false;
    }

    /// <summary>What a message of Claude's searches for; null when it doesn't.</summary>
    private static string? LookedUp(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var msg) || !msg.TryGetProperty("content", out var parts) || parts.ValueKind != JsonValueKind.Array) return null;
        foreach (var part in parts.EnumerateArray())
            if (part.TryGetProperty("type", out var t) && t.GetString() == "tool_use" && part.TryGetProperty("input", out var input) && input.TryGetProperty("query", out var q)) return q.GetString();
        return null;
    }

    /// <param name="followUp">Continue the previous conversation (claude --continue).</param>
    /// <param name="imagePath">Not used here: the prompt tells Claude to open the image with its Read tool.</param>
    public void Run(string prompt, string systemPrompt, bool followUp, string? imagePath)
    {
        Cancel();
        int id = ++_runId;
        bool research = Research;
        Busy = true;
        void Fail(string message) => _ = _ui.InvokeAsync(() =>
        {
            if (id != _runId) return;
            Busy = false;
            Finished?.Invoke(message, true);
        });

        // finding claude and starting it took ~120 ms on the UI thread (the island hitched on the click): all off it now
        _ = Task.Run(() =>
        {
            var exe = FindClaude();
            if (exe == null)
            {
                Fail(Loc.T("chat.err.noclaude"));
                return;
            }

            Directory.CreateDirectory(WorkDir);
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                StandardInputEncoding = new UTF8Encoding(false),
                WorkingDirectory = WorkDir
            };
            // a chat needs none of the user's Claude Code setup: their plugins, skills, MCP connectors and hooks made
            // the first letter wait ~4 s (and every request ~14x the tokens); ~2 s now
            foreach (var a in new[]
                     {
                         "-p", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
                         "--max-turns", research ? "10" : "4", "--tools", research ? "WebSearch" : "Read", "--allowedTools", research ? "WebSearch" : "Read", "--append-system-prompt", systemPrompt,
                         "--strict-mcp-config", "--disable-slash-commands", "--no-chrome",
                         "--setting-sources", UserSettingsNeeded() ? "user" : ""
                     })
                psi.ArgumentList.Add(a);
            if (followUp) psi.ArgumentList.Add("--continue");
            psi.Environment["NOTCHY_CHAT"] = "1"; // our own hook ignores these requests

            Process proc;
            try
            {
                proc = Process.Start(psi)!;
            }
            catch (Exception ex)
            {
                Fail(Loc.T("chat.err.start") + " " + ex.Message);
                return;
            }
            // (cancelled or asked again while it was starting: this one goes)
            _ = _ui.InvokeAsync(() =>
            {
                if (id == _runId) _proc = proc;
                else try { proc.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });

            _ = Task.Run(async () =>
            {
                var text = new StringBuilder();
                string? final = null;
                bool isError = false, finished = false;
                int messageStart = 0;
                var lastPush = DateTime.MinValue;
                var stderr = proc.StandardError.ReadToEndAsync();
                try
                {
                    await proc.StandardInput.WriteAsync(prompt);
                    proc.StandardInput.Close();

                    string? line;
                    while ((line = await proc.StandardOutput.ReadLineAsync()) != null)
                    {
                        if (id != _runId) return;
                        if (line.Length == 0 || line[0] != '{') continue;
                        using var doc = JsonDocument.Parse(line);
                        var root = doc.RootElement;
                        string type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";

                        if (type == "stream_event" && root.TryGetProperty("event", out var ev))
                        {
                            string evType = ev.TryGetProperty("type", out var et) ? et.GetString() ?? "" : "";
                            if (evType == "message_start")
                            {
                                if (text.Length > 0) text.Append("\n\n");
                                messageStart = text.Length;
                            }
                            // the answer is complete here: Claude Code still writes a summary of the turn (~2 s)
                            // before its "result", and the answer sat there waiting for it. It keeps running to
                            // save the conversation for a follow-up; only the reading goes on.
                            if (evType == "message_delta" && !finished && ev.TryGetProperty("delta", out var md) &&
                                md.TryGetProperty("stop_reason", out var sr) && sr.ValueKind == JsonValueKind.String &&
                                sr.GetString() != "tool_use" && text.Length > messageStart)
                            {
                                finished = true;
                                Finish(text.ToString(messageStart, text.Length - messageStart), false);
                            }
                            if (evType == "content_block_delta" && ev.TryGetProperty("delta", out var delta) &&
                                delta.TryGetProperty("text", out var dt))
                            {
                                text.Append(dt.GetString());
                                if ((DateTime.Now - lastPush).TotalMilliseconds > 50)
                                {
                                    lastPush = DateTime.Now;
                                    string snapshot = research ? text.ToString(messageStart, text.Length - messageStart) : text.ToString();
                                    _ = _ui.InvokeAsync(() => { if (id == _runId) TextChanged?.Invoke(snapshot); });
                                }
                            }
                        }
                        else if (research && type == "assistant" && LookedUp(root) is { } query) _ = _ui.InvokeAsync(() => { if (id == _runId) Searching?.Invoke(query); });
                        else if (type == "assistant" && text.Length == 0 && root.TryGetProperty("message", out var msg) &&
                                 msg.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var part in content.EnumerateArray())
                                if (part.TryGetProperty("type", out var pt) && pt.GetString() == "text" && part.TryGetProperty("text", out var tx))
                                    text.Append(tx.GetString());
                        }
                        else if (type == "result")
                        {
                            final = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                            isError = root.TryGetProperty("is_error", out var ie) && ie.ValueKind == JsonValueKind.True;
                        }
                    }
                    await proc.WaitForExitAsync();
                }
                catch (Exception ex)
                {
                    if (final == null)
                    {
                        final = ex.Message;
                        isError = true;
                    }
                }

                if (finished) return;
                string err = "";
                try { err = await stderr; } catch { }
                if (string.IsNullOrWhiteSpace(final))
                {
                    final = text.Length > 0 ? text.ToString() : err.Trim();
                    if (text.Length == 0) isError = true;
                }
                Finish(final!, isError);
            });

            void Finish(string final, bool isError)
            {
                // (an answer that only talks about logging in stays an answer: just errors, or the old bare "Not logged in")
                if (isError ? IsLoginError(final) : final.TrimStart().StartsWith("Not logged in", StringComparison.OrdinalIgnoreCase))
                {
                    final = Loc.T("chat.err.login");
                    isError = true;
                }

                string done = final.Trim();
                _ = _ui.InvokeAsync(() =>
                {
                    if (id != _runId) return;
                    Busy = false;
                    _proc = null; // (finished early: a new question must not end it while it saves the conversation)
                    Finished?.Invoke(done, isError);
                });
            }
        });
    }
}
