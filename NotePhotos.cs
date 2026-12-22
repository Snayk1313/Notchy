using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Notchy;

/// <summary>A free photo: where to get it, and its name at Wikimedia (kept in the file's name: its author can be found by it).</summary>
internal sealed record NotePhoto(string Url, string File);

/// <summary>
/// Photos for the notes Claude makes. Claude names them (<c>![caption](foto:Wikipedia article in English)</c>); here the name becomes
/// the article's own photo, saved in the note's "Anexos". Only Wikipedia and Wikimedia Commons are ever asked, and only for that name.
/// </summary>
internal static class NotePhotos
{
    /// <summary>At most this many in one note.</summary>
    public const int Most = 10;
    private const int MaxBytes = 12 * 1024 * 1024;
    private static readonly HttpClient Http = Client();
    private static HttpClient Client()
    {
        var c = FastHttp.Client(TimeSpan.FromSeconds(15));
        c.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopNotes/1.0");
        c.MaxResponseContentBufferSize = MaxBytes;
        return c;
    }

#if DEBUG
    /// <summary>Tests answer with this instead of the internet (null: not found).</summary>
    internal static Func<string, Task<byte[]?>>? TestGet;
    internal static Action<string>? TestSaw;
    /// <summary>These addresses answer "too busy".</summary>
    internal static Func<string, bool>? TestBusy;
#endif

    // ---------------------------------------------------------------- Claude's lines

    private static readonly Regex Asked = new(@"^\s*(?:[-*+]\s+)?!\[([^\]\n]*)\]\(\s*foto:\s*(.+?)\s*\)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The photo a line asks for: its caption and the article's name; null when it's another kind of line.</summary>
    public static (string Caption, string Name)? AskedIn(string line) =>
        Asked.Match(line) is { Success: true } m ? (Regex.Replace(m.Groups[1].Value, @"[|\[\]]", " ").Trim(), m.Groups[2].Value.Replace('_', ' ')) : null;

    /// <summary>The line with its photo in it, as the note keeps it.</summary>
    public static string Line(string caption, string address) => $"![{caption}|{NoteImages.Small:0}]({address})";

    // ---------------------------------------------------------------- Wikipedia and Commons

    /// <summary>The photo of each article (all asked for at once: many requests in a row are refused); one without a photo gets the best one Commons has by that name.</summary>
    public static async Task<Dictionary<string, NotePhoto>> FindAsync(IReadOnlyList<string> names, CancellationToken stop)
    {
        var found = new Dictionary<string, NotePhoto>(StringComparer.OrdinalIgnoreCase);
        string titles = string.Join('|', names.Select(n => n.Replace("|", " ")).Take(50));
        using (var doc = await AskAsync("https://en.wikipedia.org/w/api.php?action=query&format=json&formatversion=2&redirects=1&prop=pageimages&piprop=thumbnail%7Cname&pithumbsize=960&pilimit=max&titles=" + Uri.EscapeDataString(titles), stop))
            if (doc != null && doc.RootElement.TryGetProperty("query", out var q))
            {
                // (the name as asked → tidied up → where it redirects)
                var next = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string kind in new[] { "normalized", "redirects" })
                    if (q.TryGetProperty(kind, out var list))
                        foreach (var x in list.EnumerateArray()) next.TryAdd(Str(x, "from"), Str(x, "to"));
                var pages = new Dictionary<string, NotePhoto>(StringComparer.Ordinal);
                if (q.TryGetProperty("pages", out var all))
                    foreach (var p in all.EnumerateArray())
                        if (p.TryGetProperty("thumbnail", out var t) && Safe(Str(t, "source")) is { } url) pages[Str(p, "title")] = new(url, Str(p, "pageimage"));
                foreach (string name in names)
                {
                    string at = name.Replace("|", " ");
                    for (int i = 0; i < 4 && next.TryGetValue(at, out var to); i++) at = to;
                    if (pages.TryGetValue(at, out var photo)) found[name] = photo;
                }
            }
        foreach (string name in names)
            if (!found.ContainsKey(name) && (await SearchAsync(name, 1, 960, stop)).FirstOrDefault() is { } other) found[name] = other;
        return found;
    }

    /// <summary>Photos Commons has for some words, the best first; when its search gives none (it's often "too busy"), those in the category of that name.</summary>
    public static async Task<List<NotePhoto>> SearchAsync(string words, int most, int width, CancellationToken stop)
    {
        words = Regex.Replace(words, @"[""|:]", " ").Trim();
        if (words.Length == 0) return new();
        var list = await FilesAsync($"generator=search&gsrnamespace=6&gsrlimit={most}&gsrsearch=" + Uri.EscapeDataString(words + " filetype:bitmap"), width, stop);
        return list.Count > 0 ? list : (await FilesAsync($"generator=categorymembers&gcmtype=file&gcmlimit={most}&gcmtitle=" + Uri.EscapeDataString("Category:" + words), width, stop));
    }

    private static async Task<List<NotePhoto>> FilesAsync(string which, int width, CancellationToken stop)
    {
        var list = new List<(int At, NotePhoto Photo)>();
        using var doc = await AskAsync($"https://commons.wikimedia.org/w/api.php?action=query&format=json&formatversion=2&{which}&prop=imageinfo&iiprop=url%7Cmime&iiurlwidth={width}", stop);
        if (doc != null && doc.RootElement.TryGetProperty("query", out var q) && q.TryGetProperty("pages", out var pages))
            foreach (var p in pages.EnumerateArray())
                if (p.TryGetProperty("imageinfo", out var info) && info.GetArrayLength() > 0 && Safe(Str(info[0], "thumburl")) is { } url)
                    list.Add((p.TryGetProperty("index", out var i) ? i.GetInt32() : 99, new(url, Str(p, "title").Replace("File:", ""))));
        return list.OrderBy(x => x.At).Select(x => x.Photo).ToList();
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    /// <summary>Only a picture file, and only from Wikimedia's own servers (the smaller sizes come from "thumb").</summary>
    private static string? Safe(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && u.Host is "upload.wikimedia.org" or "thumb.wikimedia.org" && NotePictures.IsPicture(u.AbsolutePath) ? url : null;

    /// <summary>The same photo in another width (Wikimedia makes them by the address); as it is when it has no other.</summary>
    public static NotePhoto Wide(NotePhoto p, int width) => p with { Url = Regex.Replace(p.Url, @"/\d+px-(?=[^/]*$)", $"/{width}px-") };

    private static async Task<JsonDocument?> AskAsync(string url, CancellationToken stop)
    {
        for (int tries = 0; ; tries++)
        {
            try
            {
                if (await GetAsync(url, stop) is not { } b) return null;
                var doc = JsonDocument.Parse(b);
                // ("search is too busy, try again later" comes as an answer like any other)
                if (tries >= 1 || doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("error", out _)) return doc;
                doc.Dispose();
            }
            catch (JsonException) { return null; }
            await Task.Delay(1000, stop);
        }
    }

    /// <summary>What's at an address; null when it can't be had. "Too many requests" waits a little and tries again.</summary>
    public static async Task<byte[]?> GetAsync(string url, CancellationToken stop)
    {
#if DEBUG
        if (TestGet != null) { var b = await TestGet(url); stop.ThrowIfCancellationRequested(); return b; }
#endif
#if DEBUG
        if (TestBusy?.Invoke(url) == true) return "{\"error\":{}}"u8.ToArray();
#endif
        for (int tries = 0; ; tries++)
        {
            try
            {
                using var r = await Http.GetAsync(url, stop);
#if DEBUG
                TestSaw?.Invoke($"{new Uri(url).Host} {(int)r.StatusCode} espera {r.Headers.RetryAfter?.Delta?.TotalSeconds}");
#endif
                if (r.IsSuccessStatusCode) return await r.Content.ReadAsByteArrayAsync(stop);
                if (tries >= 3 || r.StatusCode != HttpStatusCode.TooManyRequests && (int)r.StatusCode < 500) return null;
                double wait = r.Headers.RetryAfter?.Delta?.TotalSeconds ?? 2 << tries;
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait, 1, 12)), stop);
            }
            catch (Exception ex) when (!stop.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or IOException)
            {
                stop.ThrowIfCancellationRequested();
#if DEBUG
                TestSaw?.Invoke($"{new Uri(url).Host} {ex.GetType().Name} {ex.Message}");
#endif
                if (tries >= 1) return null;
            }
        }
    }

    // ---------------------------------------------------------------- kept in the note's folder

    /// <summary>Downloads it into "Anexos" as "Article - name at Wikimedia.jpg"; its address for the note, or null.</summary>
    public static async Task<string?> KeepAsync(string folder, string name, NotePhoto photo, CancellationToken stop)
    {
        if (await GetAsync(photo.Url, stop) is not { } bytes) return null;
        return await Task.Run(() =>
        {
            try
            {
                string from = Path.GetFileNameWithoutExtension(photo.File).Replace('_', ' ');
                string address = NotePictures.Save(folder, bytes, Short(name, 50) + " - " + Short(from, 70), Path.GetExtension(new Uri(photo.Url).AbsolutePath).ToLowerInvariant());
                if (NotePictures.Resolve(folder, address) is not { } path) return null;
                if (NotePictures.SizeOf(path) != null) return address;
                File.Delete(path); // (not a picture after all)
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
            return null;
        }, CancellationToken.None);
        static string Short(string s, int most) { s = NotesStore.CleanTitle(s.Replace('#', ' ').Replace('%', ' ')); return s.Length <= most ? s : s[..most].TrimEnd(); }
    }

    /// <summary>What to search for to find others like the picture at an address: the article it came from, or its caption.</summary>
    public static string WordsFor(MdImage picture)
    {
        string file = Path.GetFileNameWithoutExtension(NotePictures.NameOf(picture.Url));
        if (file.IndexOf(" - ", StringComparison.Ordinal) is > 0 and var i) return file[..i];
        return picture.Sized(null).Alt.Split('|')[0].Trim();
    }
}
