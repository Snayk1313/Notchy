using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Notchy;

/// <summary>
/// Notchy Notas: one text file as it is on disk. The text is kept with "\n" line breaks; the encoding, the byte-order
/// mark and the file's own line break go back as they came when it's saved.
/// </summary>
public sealed class NoteFile
{
    /// <summary>Above this, the file opens read-only (the editor isn't meant for logs and dumps).</summary>
    /// <summary>Above this a file only opens to read, in the light viewer (a text box takes ~1 s per MB to show).</summary>
    public const long MaxEditBytes = 1024 * 1024;

    public string Path { get; private set; }
    public Encoding Encoding { get; private set; }
    public bool Bom { get; private set; }
    public string Eol { get; private set; }
    public string Text { get; private set; }
    public bool ReadOnly { get; private set; }
    public bool IsMarkdown => System.IO.Path.GetExtension(Path).Equals(".md", StringComparison.OrdinalIgnoreCase);
    public string Title => System.IO.Path.GetFileNameWithoutExtension(Path);
    private DateTime _stamp;
    private long _length;

    static NoteFile() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private NoteFile(string path, Encoding enc, bool bom, string eol, string text)
    {
        Path = path; Encoding = enc; Bom = bom; Eol = eol; Text = text;
    }

    /// <summary>For the footer: "UTF-8", "UTF-8 com BOM", "UTF-16 LE", "ANSI".</summary>
    public string EncodingName => Encoding switch
    {
        UTF8Encoding => Bom ? "UTF-8 BOM" : "UTF-8",
        UnicodeEncoding u when u.CodePage == 1201 => "UTF-16 BE",
        UnicodeEncoding => "UTF-16 LE",
        _ => "ANSI",
    };
    public string EolName => Eol == "\r\n" ? "CRLF" : "LF";

    /// <summary>A new, empty note in UTF-8 with Windows line breaks (what Notepad makes).</summary>
    public static NoteFile Empty(string path) => new(path, new UTF8Encoding(false), false, "\r\n", "") { };

    /// <summary>
    /// False for a picture, a program, a zip...: a zero byte in the first 8 KB (text has none, except UTF-16, told by its mark).
    /// Read as text they're megabytes of garbage that hold the window for long.
    /// </summary>
    public static bool IsText(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var b = new byte[8192];
            int n = f.Read(b, 0, b.Length);
            if (n >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || (b[0] == 0xFE && b[1] == 0xFF))) return true;
            return Array.IndexOf(b, (byte)0, 0, n) < 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; } // (Load says it can't open it)
    }

    public static NoteFile Load(string path)
    {
        var info = new FileInfo(path);
        bool tooBig = info.Length > MaxEditBytes;
        byte[] bytes = File.ReadAllBytes(path);
        var (enc, bom, skip) = Detect(bytes);
        string raw = enc.GetString(bytes, skip, bytes.Length - skip);
        int crlf = 0, lf = 0;
        for (int i = 0; i < raw.Length; i++)
            if (raw[i] == '\n') { if (i > 0 && raw[i - 1] == '\r') crlf++; else lf++; }
        // shortcut: a file mixing both line breaks comes back with the one it has most of, only when it's saved changed
        string eol = lf > crlf ? "\n" : "\r\n";
        return new NoteFile(path, enc, bom, eol, raw.Replace("\r\n", "\n"))
        {
            ReadOnly = tooBig || info.IsReadOnly, _stamp = info.LastWriteTimeUtc, _length = info.Length,
        };
    }

    private static (Encoding enc, bool bom, int skip) Detect(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return (new UTF8Encoding(true), true, 3);
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return (new UnicodeEncoding(false, true), true, 2);
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return (new UnicodeEncoding(true, true), true, 2);
        try
        {
            new UTF8Encoding(false, throwOnInvalidBytes: true).GetCharCount(b);
            return (new UTF8Encoding(false), false, 0);
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage), false, 0);
        }
    }

    /// <summary>Something else wrote the file since it was read (or saved here).</summary>
    public bool ChangedOnDisk()
    {
        try
        {
            var info = new FileInfo(Path);
            return info.Exists && (info.LastWriteTimeUtc != _stamp || info.Length != _length);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Someone else wrote another text in the file: saving <paramref name="mine"/> would lose it. (Only its date touched, as syncing does, isn't that.) Throws if it can't be read.</summary>
    public bool Overtaken(string mine)
    {
        if (!ChangedOnDisk()) return false;
        string now = Load(Path).Text;
        if (now != Text && now != mine) return true;
        AcceptDiskStamp();
        return false;
    }

    /// <summary>The text kept in a note of its own beside this one, "Título (minha versão)": that's the one returned.</summary>
    public NoteFile SaveAside(string text) =>
        SaveAs(NotesStore.FreeName(System.IO.Path.GetDirectoryName(Path)!, Title.Replace($" ({Loc.T("notes.mine")})", "") + $" ({Loc.T("notes.mine")})", System.IO.Path.GetExtension(Path)), text);

    /// <summary>"Manter o meu": the change made outside is known, it's no longer reported (the next save writes over it).</summary>
    public void AcceptDiskStamp()
    {
        try { var info = new FileInfo(Path); _stamp = info.LastWriteTimeUtc; _length = info.Length; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Writes <paramref name="text"/> ("\n" breaks) in the file's own encoding and line break, through a temporary file
    /// next to it, so a failure halfway never leaves the note cut. Throws on failure (the caller keeps "não salvo").
    /// </summary>
    public void Save(string text)
    {
        if (ReadOnly) throw new UnauthorizedAccessException("read-only");
        // ANSI can't hold every character: anything it can't is moved to UTF-8 instead of turning into "?"
        var enc = Encoding;
        if (enc is not UTF8Encoding and not UnicodeEncoding && enc.GetString(enc.GetBytes(text)) != text) { enc = new UTF8Encoding(false); }
        byte[] body = enc.GetBytes(text.Replace("\n", Eol));
        byte[] pre = Bom ? enc.GetPreamble() : Array.Empty<byte>();
        string dir = System.IO.Path.GetDirectoryName(Path)!;
        Directory.CreateDirectory(dir);
        string tmp = System.IO.Path.Combine(dir, "." + System.IO.Path.GetFileName(Path) + ".notchy-tmp");
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(pre);
            fs.Write(body);
            fs.Flush(true);
        }
        // an antivirus, the search or the cloud may hold the file for an instant: a few tries (a quarter of a second at most) before giving up
        for (int tries = 0; ; tries++)
        {
            try
            {
                if (File.Exists(Path)) File.Replace(tmp, Path, null, ignoreMetadataErrors: true);
                else File.Move(tmp, Path);
                break;
            }
            catch (Exception ex) when (tries < 5 && ex is IOException or UnauthorizedAccessException) { System.Threading.Thread.Sleep(50); }
        }
        Encoding = enc;
        Text = text;
        var info = new FileInfo(Path);
        _stamp = info.LastWriteTimeUtc;
        _length = info.Length;
    }

    /// <summary>"Salvar como": the text written to another file, in this file's encoding and line break; that file is the one open now.</summary>
    public NoteFile SaveAs(string path, string text)
    {
        var copy = new NoteFile(path, Encoding, Bom, Eol, "");
        copy.Save(text);
        return copy;
    }

    /// <summary>Renames the file on disk (same folder); returns the path it ended up at.</summary>
    public string Rename(string title)
    {
        string dir = System.IO.Path.GetDirectoryName(Path)!;
        string to = NotesStore.FreeName(dir, NotesStore.CleanTitle(title), System.IO.Path.GetExtension(Path), except: Path);
        if (!string.Equals(to, Path, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(Path)) File.Move(Path, to);
            Path = to;
        }
        return Path;
    }
}

/// <summary>An entry of the notes list: no text kept, only what the list shows.</summary>
public sealed record NoteEntry(string Path, string Title, DateTime Modified, string Preview, bool IsList);

/// <summary>Notchy Notas' own notes: plain .md files in "Documentos\Notchy Notas" (Obsidian reads the same folder).</summary>
public static class NotesStore
{
    /// <summary>The notes folder (tests point it elsewhere: the user's notes are never touched by them).</summary>
    public static string Folder
    {
        get => _folder ?? (AppSettings.Current.NotesFolder is { Length: > 0 } chosen ? chosen
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Notchy Notas"));
        set => _folder = value;
    }
    private static string? _folder;

    /// <summary>Another folder, chosen in the settings.</summary>
    internal static void Choose(string folder)
    {
        AppSettings.Current.NotesFolder = folder;
        if (_folder != null) _folder = folder; // (a test's)
    }

    public static bool SameFolder(string a, string b) =>
        string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('\\'), System.IO.Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the file is one of the notes (right in the notes folder).</summary>
    public static bool Has(string path) => System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) is { } dir && SameFolder(dir, Folder);

    /// <summary>
    /// Moves the notes of <paramref name="from"/> and their pictures to <paramref name="to"/>: where each one went. Null, with nothing moved, when another
    /// picture there already has the name of one (the notes would show the wrong one). The pictures go first and the old ones are deleted last, only when
    /// every note is across and no subfolder could have notes that use them.
    /// shortcut: on the UI thread; move it to the background if folders with many big pictures make it wait.
    /// </summary>
    internal static Dictionary<string, string>? Bring(string from, string to)
    {
        string attached = System.IO.Path.Combine(from, NotePictures.FolderName);
        var pics = Directory.GetFiles(from).Where(NotePictures.IsPicture).Concat(Directory.Exists(attached) ? Directory.GetFiles(attached) : Array.Empty<string>())
            .Select(p => (Old: p, New: System.IO.Path.Combine(to, System.IO.Path.GetRelativePath(from, p)))).ToList();
        static bool Equal(string a, string b) => new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
        var missing = pics.Where(p => !File.Exists(p.New)).ToList();
        if (pics.Except(missing).Any(p => !Equal(p.Old, p.New))) return null;
        foreach (var p in missing)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p.New)!);
            string tmp = p.New + ".notchy-tmp"; // (a copy cut short never passes for the picture)
            File.Copy(p.Old, tmp, overwrite: true);
            File.Move(tmp, p.New);
        }
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool all = true;
        foreach (var note in Directory.GetFiles(from).Where(IsNote))
        {
            string path = FreeName(to, System.IO.Path.GetFileNameWithoutExtension(note), System.IO.Path.GetExtension(note));
            try { File.Move(note, path); moved[note] = path; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); all = false; }
        }
        if (all && Directory.GetDirectories(from).All(d => SameFolder(d, attached)))
            foreach (var p in pics)
                try { File.Delete(p.Old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
        return moved;
    }

    public const string NewTitle = "Nova nota";

    public static bool SamePath(string a, string b) =>
        string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>The notes, newest first. shortcut: only the folder's top level, not subfolders; go deeper if people use them.</summary>
    public static List<NoteEntry> List(string? folder = null)
    {
        folder ??= Folder;
        var list = new List<NoteEntry>();
        if (!Directory.Exists(folder)) return list;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(folder).Where(IsNote).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); return list; }
        foreach (var p in files)
        {
            try
            {
                var (preview, isList) = Peek(p);
                list.Add(new NoteEntry(p, System.IO.Path.GetFileNameWithoutExtension(p), File.GetLastWriteTime(p), preview, isList));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return list.OrderByDescending(e => e.Modified).ToList();
    }

    public static bool IsNote(string path)
    {
        string name = System.IO.Path.GetFileName(path);
        string ext = System.IO.Path.GetExtension(path);
        return !name.StartsWith('.') && (ext.Equals(".md", StringComparison.OrdinalIgnoreCase) || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The first line of real text (no frontmatter, no title marks), and whether the note is mostly a to-do list.</summary>
    private static (string preview, bool isList) Peek(string path)
    {
        using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
        var buf = new char[4096];
        int n = reader.ReadBlock(buf, 0, buf.Length);
        var lines = new string(buf, 0, n).Replace("\r\n", "\n").Split('\n');
        int start = 0;
        if (lines.Length > 0 && lines[0] == "---")
        {
            int end = Array.IndexOf(lines, "---", 1);
            if (end > 0) start = end + 1;
        }
        int checks = 0, texts = 0;
        string preview = "";
        foreach (var l in lines.Skip(start))
        {
            var t = l.Trim();
            if (t.Length == 0) continue;
            var kind = MarkdownLite.Parse(t).Kind;
            if (kind == LineKind.Image) continue;
            if (kind == LineKind.Check) checks++; else texts++;
            if (preview.Length == 0) preview = t.TrimStart('#', ' ').Replace("**", "").Replace("- [ ] ", "").Replace("- [x] ", "");
        }
        return (preview, checks > 0 && checks >= texts);
    }

    /// <summary>A new empty note file in the folder ("Nova nota", "Nova nota 2", …).</summary>
    public static string Create(string title = NewTitle)
    {
        Directory.CreateDirectory(Folder);
        string path = FreeName(Folder, CleanTitle(title), ".md");
        File.WriteAllBytes(path, Array.Empty<byte>());
        return path;
    }

    /// <summary>A title that can be a file name (Windows forbids some characters).</summary>
    public static string CleanTitle(string title)
    {
        var bad = System.IO.Path.GetInvalidFileNameChars();
        string clean = new string(title.Select(c => bad.Contains(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.');
        return clean.Length == 0 ? NewTitle : clean.Length > 120 ? clean[..120].TrimEnd() : clean;
    }

    public static string FreeName(string dir, string title, string ext, string? except = null)
    {
        for (int i = 1; ; i++)
        {
            string p = System.IO.Path.Combine(dir, (i == 1 ? title : $"{title} {i}") + ext);
            if (!File.Exists(p) || string.Equals(p, except, StringComparison.OrdinalIgnoreCase)) return p;
        }
    }
}

/// <summary>
/// What was typed in a file from outside the notes folder and not saved (Ctrl+S) when the window closed: kept here and
/// put back the next time that file opens. The notes folder's own notes save themselves and never need one.
/// </summary>
public static class NoteDrafts
{
    private sealed record Draft(string Path, string Text, DateTime At);

    public static string Folder { get; set; } = System.IO.Path.Combine(AppSettings.Folder, "notes-drafts");

    private static string FileFor(string path)
    {
        byte[] hash = System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
        return System.IO.Path.Combine(Folder, Convert.ToHexString(hash)[..16] + ".json");
    }

    public static void Write(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            SafeFile.Write(FileFor(path), System.Text.Json.JsonSerializer.Serialize(new Draft(path, text, DateTime.Now)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
    }

    public static string? Read(string path)
    {
        string f = FileFor(path);
        return SafeFile.TryRead<Draft>(f, out var d) && d != null && string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase) ? d.Text : null;
    }

    public static void Delete(string path)
    {
        try { File.Delete(FileFor(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
    }
}

/// <summary>
/// Text files from outside for the Notchy Notas window: <c>Notchy.exe --notas "a.txt"</c>, which is what Explorer's
/// "Abrir com → Notchy Notas" runs. Over the same local channel as the shelf (<see cref="ShelfSend"/>); without a Notchy
/// running, this start opens them. Notchy Notas is offered in "Abrir com" for .txt and .md and listed in Windows'
/// default apps, but never made the default by itself: that's the user's choice, in Windows.
/// </summary>
public static class NotesSend
{
    public const string Key = "notchy_notes";
    /// <summary>The name Windows lists it by (default apps, "Abrir com").</summary>
    public const string AppName = "Notchy Notas";
    private const string ProgId = "Notchy.Notas", Caps = @"Software\Notchy\Notas\Capabilities";
    private static readonly string[] Types = { ".txt", ".md", ".markdown" };

    /// <summary>Files asked for when Notchy wasn't running yet (this start opens them; none: just the window).</summary>
    public static string[]? Pending { get; set; }

    public static bool IsCommand(string arg) => arg is "--notas" or "--notes";

    [System.Runtime.InteropServices.DllImport("shell32.dll")] private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    /// <summary>
    /// Writes the "Abrir com" entries (current user only) when missing or pointing at an exe that's gone; the installed
    /// Notchy (<paramref name="repoint"/>) also takes them back from a test copy.
    /// </summary>
    public static void Register(bool repoint)
    {
        FollowDefault();
        try
        {
            string exe = Environment.ProcessPath ?? "";
            if (exe.Length == 0) return;
            // the little "Notchy Notas.exe" beside Notchy.exe carries the notes icon ("Abrir com" shows the exe's icon)
            string launcher = Path.Combine(Path.GetDirectoryName(exe)!, "Notchy Notas.exe");
            bool own = File.Exists(launcher);
            string command = own ? $"\"{launcher}\" \"%1\"" : $"\"{exe}\" --notas \"%1\"";
            string icon = own ? launcher + ",0" : NotesIcon.EnsureFile() is { } ico ? ico + ",0" : exe + ",0";
            using var classes = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes");
            using (var old = classes.OpenSubKey(ProgId + @"\shell\open\command"))
            {
                string? was = old?.GetValue(null) as string;
                using var oldIcon = classes.OpenSubKey(ProgId + @"\DefaultIcon");
                if (was == command && oldIcon?.GetValue(null) as string == icon) return;
                // another copy of Notchy (the installed one, a Debug build) keeps it; this same copy updates its own entry
                if (was != null && !repoint && ExeOf(was) is { } prev && File.Exists(prev)
                    && !string.Equals(Path.GetDirectoryName(prev), Path.GetDirectoryName(exe), StringComparison.OrdinalIgnoreCase)) return;
            }
            using (var prog = classes.CreateSubKey(ProgId))
            {
                prog.SetValue(null, AppName);
                using (var def = prog.CreateSubKey("DefaultIcon")) def.SetValue(null, icon);
                using (var app = prog.CreateSubKey("Application")) { app.SetValue("ApplicationName", AppName); app.SetValue("ApplicationIcon", icon); }
                using (var open = prog.CreateSubKey(@"shell\open")) open.SetValue("FriendlyAppName", AppName);
                using (var cmd = prog.CreateSubKey(@"shell\open\command")) cmd.SetValue(null, command);
            }
            foreach (string ext in Types)
                using (var with = classes.CreateSubKey(ext + @"\OpenWithProgids")) with.SetValue(ProgId, Array.Empty<byte>(), Microsoft.Win32.RegistryValueKind.None);
            using (var caps = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Caps))
            {
                caps.SetValue("ApplicationName", AppName);
                caps.SetValue("ApplicationDescription", AppName);
                caps.SetValue("ApplicationIcon", icon);
                using var assoc = caps.CreateSubKey("FileAssociations");
                foreach (string ext in Types) assoc.SetValue(ext, ProgId);
            }
            using (var reg = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications")) reg.SetValue(AppName, Caps);
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            App.Log(ex);
        }
    }

    /// <summary>
    /// The type's own class (Software\Classes\.txt's default value) set to Notchy Notas while the user has chosen it as the
    /// app for that type, as WinRAR or 7-Zip do: some file managers take a file's icon from there, not from the choice
    /// Windows keeps (they showed Notepad's icon on files that open here). What was there before is kept and put back
    /// when another app is chosen, or Notchy goes.
    /// </summary>
    private static void FollowDefault(bool leaving = false)
    {
        try
        {
            var user = Microsoft.Win32.Registry.CurrentUser;
            using var saved = user.CreateSubKey(@"Software\Notchy\Notas\Antes");
            foreach (string ext in Types)
            {
                string exts = $@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}";
                string? chosen;
                using (var latest = user.OpenSubKey(exts + @"\UserChoiceLatest\ProgId")) chosen = latest?.GetValue("ProgId") as string;
                if (chosen == null) using (var choice = user.OpenSubKey(exts + @"\UserChoice")) chosen = choice?.GetValue("ProgId") as string;
                using var type = user.CreateSubKey($@"Software\Classes\{ext}");
                string? now = type.GetValue(null) as string;
                bool ours = chosen == ProgId && !leaving;
                if (ours && now != ProgId)
                {
                    saved.SetValue(ext, now ?? "");
                    type.SetValue(null, ProgId);
                }
                else if (!ours && now == ProgId)
                {
                    string before = saved.GetValue(ext) as string ?? "";
                    if (before.Length > 0) type.SetValue(null, before); else type.DeleteValue("", false);
                    saved.DeleteValue(ext, false);
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { App.Log(ex); }
    }

    /// <summary>Uninstalling: every entry goes (a file made default here falls back to Windows' choice).</summary>
    public static void Unregister()
    {
        try
        {
            var user = Microsoft.Win32.Registry.CurrentUser;
            user.DeleteSubKeyTree(@"Software\Classes\" + ProgId, false);
            foreach (string ext in Types)
                using (var with = user.OpenSubKey($@"Software\Classes\{ext}\OpenWithProgids", true)) with?.DeleteValue(ProgId, false);
            FollowDefault(leaving: true);
            user.DeleteSubKeyTree(@"Software\Notchy\Notas", false);
            using (var reg = user.OpenSubKey(@"Software\RegisteredApplications", true)) reg?.DeleteValue(AppName, false);
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            App.Log(ex);
        }
    }

    /// <summary>The exe in a command line like <c>"C:\…\Notchy.exe" --notas "%1"</c>.</summary>
    private static string? ExeOf(string command) =>
        command.StartsWith('"') && command.IndexOf('"', 1) is int end and > 1 ? command[1..end] : null;

    /// <summary>Windows' default apps page, on Notchy Notas (where the user can make it open .txt / .md).</summary>
    public static void OpenDefaultApps()
    {
        Register(repoint: false);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(AppName)) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { App.Log(ex); }
    }
}
