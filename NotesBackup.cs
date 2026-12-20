using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Notchy;

/// <summary>
/// The notes inside a settings backup (<see cref="SettingsBackup"/>, the "notes" group): the files byte for byte and the pictures they use. Coming back
/// they never take another note's place: one already there (same content) is left out, a different one with the same name comes in as "Nome 2".
/// shortcut: all in memory and on the UI thread; a zip written in the background if folders with hundreds of MB of pictures make it wait.
/// </summary>
public sealed class NotesBackup
{
    private sealed record Item(string Name, byte[] Data, DateTime Modified);

    private readonly Dictionary<string, (string tag, int color)> _tags = new(StringComparer.OrdinalIgnoreCase); // (by the note's name in the file)
    private readonly Dictionary<string, string> _came = new(StringComparer.OrdinalIgnoreCase);                  // (where each one that came was written)
    private readonly List<Item> _notes = new(), _pictures = new(); // (a picture's name: its path from the notes folder, with "\")
    public bool Empty => _notes.Count == 0;

    /// <summary>The folder's notes, for the file (null: none).</summary>
    public static JsonNode? Pack(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        JsonArray notes = new(), pictures = new();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.GetFiles(folder).Where(NotesStore.IsNote))
        {
            var note = Entry(folder, path);
            if (NoteTags.Of(path) is { } tag) (note["tag"], note["color"]) = (tag.Name, tag.Color);
            notes.Add(note);
            if (new FileInfo(path).Length > NoteFile.MaxEditBytes || !Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var pic in Used(NoteFile.Load(path).Text))
                if (NotePictures.Resolve(folder, pic) is { } at && SafeName(Path.GetRelativePath(folder, at)) && NotePictures.IsPicture(at) && File.Exists(at) && taken.Add(at))
                    pictures.Add(Entry(folder, at));
        }
        return notes.Count == 0 ? null : new JsonObject { ["files"] = notes, ["pictures"] = pictures };
    }

    private static JsonObject Entry(string folder, string path) => new()
    {
        ["name"] = Path.GetRelativePath(folder, path), ["modified"] = File.GetLastWriteTimeUtc(path).ToString("o"), ["data"] = Convert.ToBase64String(File.ReadAllBytes(path)),
    };

    private static IEnumerable<string> Used(string text) => MarkdownLite.ParseDoc(text).SelectMany(l => l.Images).Select(i => i.Url).Distinct().ToList();

    /// <summary>What a file says it has. It may come from anyone: only notes and pictures, and only to places inside the notes folder.</summary>
    public static NotesBackup Parse(JsonNode? node)
    {
        var back = new NotesBackup();
        if (node is not JsonObject o) return back;
        Read(o["files"], back._notes, n => NotesStore.IsNote(n) && Path.GetFileName(n) == n);
        Read(o["pictures"], back._pictures, NotePictures.IsPicture);
        foreach (var e in (o["files"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            if ((string?)e["name"] is { } name && e["tag"] is JsonValue t && t.TryGetValue(out string? tag) && !string.IsNullOrWhiteSpace(tag))
                back._tags[name] = (tag, e["color"] is JsonValue v && v.TryGetValue(out int color) ? color : 0);
        return back;

        static void Read(JsonNode? list, List<Item> to, Func<string, bool> wanted)
        {
            if (list is not JsonArray items) return;
            foreach (var i in items)
            {
                if (i is not JsonObject e || (string?)e["name"] is not { } name || !SafeName(name) || !wanted(name) || (string?)e["data"] is not { } data) continue;
                if (!DateTime.TryParse((string?)e["modified"], null, System.Globalization.DateTimeStyles.RoundtripKind, out var when) || when.Year < 1990 || when > DateTime.UtcNow) when = DateTime.UtcNow;
                to.Add(new Item(name, Convert.FromBase64String(data), when));
            }
        }
    }

    private static bool SafeName(string name) => name.Length is > 0 and < 200 && name.Split('\\').All(part =>
        part.Trim().Length > 0 && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !part.EndsWith('.') && !part.EndsWith(' ') && !part.StartsWith('.'));

    private static bool Is(string path, byte[] data) => new FileInfo(path) is { Exists: true } f && f.Length == data.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(data);

    private List<Item> NewNotes(string folder)
    {
        var there = Directory.Exists(folder) ? Directory.GetFiles(folder).Where(NotesStore.IsNote).ToLookup(p => new FileInfo(p).Length) : null;
        return _notes.Where(n => there?[n.Data.Length].Any(p => Is(p, n.Data)) != true).ToList();
    }

    /// <summary>The names of the notes that would come in; with none, the pictures missing in the ones already there.</summary>
    public (List<string> names, bool pictures) Coming(string folder)
    {
        var notes = NewNotes(folder).Select(n => Path.GetFileNameWithoutExtension(n.Name)).ToList();
        if (notes.Count > 0) return (notes, false);
        var pictures = _pictures.Where(p => !File.Exists(Path.Combine(folder, p.Name))).Select(p => Path.GetFileName(p.Name)).ToList();
        return pictures.Count > 0 ? (pictures, true) : (Tagging(folder).Select(t => Path.GetFileNameWithoutExtension(t.path)).ToList(), false);
    }

    /// <summary>The tags for the notes that came, and for the same ones already here: only where there's no tag yet.</summary>
    public List<(string path, string tag, int color)> Tagging(string folder)
    {
        var list = new List<(string, string, int)>();
        foreach (var n in _notes)
        {
            if (!_tags.TryGetValue(n.Name, out var t)) continue;
            string path = _came.GetValueOrDefault(n.Name) ?? Path.Combine(folder, n.Name);
            if (NoteTags.Of(path) == null && (_came.ContainsKey(n.Name) ? File.Exists(path) : Is(path, n.Data))) list.Add((path, t.tag, t.color));
        }
        return list;
    }

    /// <summary>Writes what's missing in the folder. <paramref name="made"/> gets each file as it's written: what was done stays known if one fails.</summary>
    public void Bring(string folder, List<(string path, byte[] data)> made)
    {
        Directory.CreateDirectory(folder);
        var notes = NewNotes(folder);
        var moved = new List<(string from, string to)>(); // (another picture has the name: this one takes a new name, in the notes that use it too)
        foreach (var p in _pictures)
        {
            string to = Path.Combine(folder, p.Name);
            if (Is(to, p.Data) || File.Exists(to) && notes.Count == 0) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (File.Exists(to))
            {
                to = NotesStore.FreeName(Path.GetDirectoryName(to)!, Path.GetFileNameWithoutExtension(to), Path.GetExtension(to));
                moved.Add((Path.Combine(folder, p.Name), to));
            }
            Write(to, p, made);
        }
        foreach (var n in notes)
        {
            string to = NotesStore.FreeName(folder, Path.GetFileNameWithoutExtension(n.Name), Path.GetExtension(n.Name));
            Write(to, n, made);
            _came[n.Name] = to;
            if (moved.Count == 0 || !Path.GetExtension(to).Equals(".md", StringComparison.OrdinalIgnoreCase) || n.Data.Length > NoteFile.MaxEditBytes) continue;
            var file = NoteFile.Load(to);
            string text = file.Text;
            foreach (var url in Used(text))
                if (moved.FirstOrDefault(m => NotePictures.Resolve(folder, url) is { } at && NotesStore.SamePath(at, m.from)).to is { } now)
                    text = text.Replace($"]({url}", $"]({NotePictures.Import(folder, now)}");
            if (text == file.Text) continue;
            file.Save(text);
            made[^1] = (to, File.ReadAllBytes(to));
        }
    }

    private static void Write(string path, Item item, List<(string, byte[])> made)
    {
        string tmp = path + ".notchy-tmp"; // (a copy cut short never passes for the note)
        File.WriteAllBytes(tmp, item.Data);
        File.SetLastWriteTimeUtc(tmp, item.Modified);
        File.Move(tmp, path);
        made.Add((path, item.Data));
    }

    /// <summary>"Desfazer": the files that came go to the Recycle Bin, except the ones changed since.</summary>
    public static void TakeBack(IEnumerable<(string path, byte[] data)> made, Action<string>? remove = null)
    {
        remove ??= p => Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        foreach (var (path, data) in made)
            try { if (Is(path, data)) remove(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { App.Log(ex); }
    }

#if DEBUG
    /// <summary>Self-check (with the backup's, NOTCHY_BACKUPTEST): folders of the test's own.</summary>
    internal static string SelfCheck(string root)
    {
        var log = new System.Text.StringBuilder();
        void Check(bool ok, string what) => log.AppendLine((ok ? "ok   " : "FALHA ") + "notas: " + what);
        string a = Path.Combine(root, "nb-a"), b = Path.Combine(root, "nb-b");
        foreach (var d in new[] { a, b }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(Path.Combine(d, "Anexos")); }
        string pic = "![foto](Anexos/foto%20um.png)";
        File.WriteAllText(Path.Combine(a, "Plano.md"), "# Plano\r\n" + pic, new System.Text.UTF8Encoding(true));
        File.WriteAllBytes(Path.Combine(a, "Antiga.txt"), new byte[] { 0x63, 0x61, 0x66, 0xE9 }); // (ANSI)
        File.WriteAllText(Path.Combine(a, "Igual.md"), "igual");
        File.SetLastWriteTimeUtc(Path.Combine(a, "Igual.md"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        File.WriteAllBytes(Path.Combine(a, "Anexos", "foto um.png"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(a, "Anexos", "sobra.png"), new byte[] { 9 });
        var node = JsonNode.Parse(Pack(a)!.ToJsonString());
        Check(node!["files"]!.AsArray().Count == 3 && node["pictures"]!.AsArray().Count == 1, "leva as notas e só as imagens usadas");
        var back = Parse(node);
        File.WriteAllText(Path.Combine(b, "Igual.md"), "igual");
        File.WriteAllText(Path.Combine(b, "Plano.md"), "o meu plano");
        File.WriteAllBytes(Path.Combine(b, "Anexos", "foto um.png"), new byte[] { 7 });
        Check(back.Coming(b) is { pictures: false, names.Count: 2 }, "a que já está lá não conta");
        var made = new List<(string path, byte[] data)>();
        back.Bring(b, made);
        Check(File.ReadAllText(Path.Combine(b, "Plano.md")) == "o meu plano" && File.ReadAllBytes(Path.Combine(b, "Anexos", "foto um.png")) is [7], "nada do que havia é substituído");
        var copy = NoteFile.Load(Path.Combine(b, "Plano 2.md"));
        Check(copy.Text.Contains("Anexos/foto%20um%202.png") && NotePictures.Resolve(b, Used(copy.Text).Single()) is { } at && File.ReadAllBytes(at) is [1, 2, 3], "nota diferente entra como cópia, com a imagem dela");
        Check(Is(Path.Combine(b, "Antiga.txt"), new byte[] { 0x63, 0x61, 0x66, 0xE9 }), "o .txt antigo chega byte por byte");
        string c = Path.Combine(root, "nb-c");
        if (Directory.Exists(c)) Directory.Delete(c, true);
        var all = new List<(string path, byte[] data)>();
        back.Bring(c, all);
        Check(Directory.GetFiles(c).Length == 3 && File.GetLastWriteTimeUtc(Path.Combine(c, "Igual.md")).Year == 2026 && File.GetLastWriteTimeUtc(Path.Combine(c, "Igual.md")).Month == 1, "PC novo: cria a pasta e mantém as datas");
        Check(back.Coming(c).names.Count == 0, "importar de novo não repete");
        File.AppendAllText(Path.Combine(b, "Antiga.txt"), " mexida");
        TakeBack(made, File.Delete);
        Check(!File.Exists(Path.Combine(b, "Plano 2.md")) && File.Exists(Path.Combine(b, "Antiga.txt")) && File.Exists(Path.Combine(b, "Plano.md")) && File.Exists(Path.Combine(b, "Igual.md")), "desfazer tira só o que veio e não foi mexido");
        JsonObject E(string n) => new() { ["name"] = n, ["data"] = "AQ==" };
        var bad = Parse(new JsonObject
        {
            ["files"] = new JsonArray(E("..\\fora.md"), E("C:\\fora.md"), E("C:fora.md"), E("\\\\pc\\x\\fora.md"), E("sub\\fora.md"), E("../fora.md"), E("virus.exe"), E("nota.md:x.md"), E("boa.md")),
            ["pictures"] = new JsonArray(E("..\\..\\fora.png"), E("Anexos\\..\\..\\fora.png"), E("Anexos\\x.lnk"), E("Anexos\\boa.png")),
        });
        Check(bad._notes.Single().Name == "boa.md" && bad._pictures.Single().Name == "Anexos\\boa.png", "arquivo mal-intencionado: nada sai da pasta de notas");
        return log.ToString();
    }
#endif
}
