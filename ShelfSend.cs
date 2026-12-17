using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Notchy;

/// <summary>
/// 3.0: files sent to the shelf from outside — <c>Notchy.exe --prateleira "a.zip" "b.png"</c>, and "Enviar para → Notchy"
/// in Explorer. With Notchy running, they go to it over the local channel the Claude hooks use, and land on the shelf at
/// once; without it, this start of Notchy puts them there when it opens.
/// </summary>
public static class ShelfSend
{
    public const string Key = "notchy_shelf";

    /// <summary>Files asked for when Notchy wasn't running yet (this start takes them).</summary>
    public static string[]? Pending { get; set; }

    public static bool IsCommand(string arg) => arg is "--prateleira" or "--shelf";

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Hands the files to the running Notchy (under <paramref name="key"/>: the shelf, or Notchy Notas); false when there's none.</summary>
    public static bool ToRunning(string[] paths, string key = Key)
    {
        try
        {
            AllowSetForegroundWindow(-1); // (this start came from a click: the running Notchy may bring its window forward)
            using var client = new TcpClient();
            var connect = client.ConnectAsync("127.0.0.1", Program.HookPort);
            if (!connect.Wait(400) || !client.Connected) return false;
            using var net = client.GetStream();
            net.WriteTimeout = 800;
            byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new System.Collections.Generic.Dictionary<string, string[]> { [key] = paths }));
            net.Write(payload, 0, payload.Length);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or IOException or AggregateException)
        {
            return false;
        }
    }

    /// <summary>The paths from the command line, made whole, only the ones that exist.</summary>
    public static string[] Paths(string[] args) => args.Skip(1)
        .Select(a => { try { return Path.GetFullPath(a); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return ""; } })
        .Where(p => p.Length > 0 && (File.Exists(p) || Directory.Exists(p))).ToArray();

    // ---- "Enviar para → Notchy" in Explorer's right-click menu

    private static string SendToLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "Notchy.lnk");

    /// <summary>
    /// The shortcut there, pointing at this Notchy: made when missing or when what it points at is gone; the installed
    /// Notchy (<paramref name="repoint"/>) also takes it back from a test copy.
    /// </summary>
    public static void EnsureSendTo(bool repoint)
    {
        try
        {
            string exe = Environment.ProcessPath ?? "";
            if (exe.Length == 0) return;
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            try
            {
                if (File.Exists(SendToLink))
                {
                    dynamic old = shell.CreateShortcut(SendToLink);
                    string target = old.TargetPath;
                    if (File.Exists(target) && (!repoint || string.Equals(target, exe, StringComparison.OrdinalIgnoreCase))) return;
                }
                dynamic link = shell.CreateShortcut(SendToLink);
                link.TargetPath = exe;
                link.Arguments = "--prateleira";
                link.IconLocation = exe + ",0";
                link.Description = "Notchy";
                link.Save();
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    /// <summary>Uninstalling: the shortcut goes too.</summary>
    public static void RemoveSendTo()
    {
        try { if (File.Exists(SendToLink)) File.Delete(SendToLink); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
