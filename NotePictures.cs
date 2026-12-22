using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Notchy;

/// <summary>
/// The pictures of a note, as files: copied to "Anexos" beside the note and written in it as <c>![](Anexos/x.png)</c>
/// (plain Markdown: Obsidian, VS Code and GitHub show them too).
/// </summary>
public static class NotePictures
{
    public const string FolderName = "Anexos";
    private static readonly string[] Types = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff" };

    public static bool IsPicture(string path) => Types.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The file a note's address means; null when it isn't one inside reach of the note. Only relative addresses: a full or
    /// network path (\\server\x.png) in a note from someone else would make Windows sign in to that server just by opening it.
    /// </summary>
    public static string? Resolve(string folder, string url)
    {
        try
        {
            string rel = Uri.UnescapeDataString(url).Replace('/', '\\');
            if (rel.Length == 0 || rel.Contains(':') || Path.IsPathRooted(rel)) return null;
            return Path.GetFullPath(Path.Combine(folder, rel));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>The name shown for an address ("praia.jpg").</summary>
    public static string NameOf(string url) => Uri.UnescapeDataString(url).Split('/', '\\')[^1];

    /// <summary>Copies a picture into the note's "Anexos" (one already in the note's folder stays where it is); its address for the note.</summary>
    public static string Import(string folder, string file)
    {
        string root = Path.GetFullPath(folder).TrimEnd('\\') + "\\", full = Path.GetFullPath(file);
        if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return Address(full[root.Length..]);
        string to = Free(folder, Path.GetFileNameWithoutExtension(file), Path.GetExtension(file).ToLowerInvariant());
        File.Copy(full, to);
        return Address(FolderName + "\\" + Path.GetFileName(to));
    }

    /// <summary>A pasted picture (already a PNG) saved in "Anexos"; its address for the note.</summary>
    public static string Save(string folder, byte[] png)
    {
        return Save(folder, png, $"imagem-{DateTime.Now:yyyy-MM-dd-HHmmss}", ".png");
    }

    /// <summary>A picture's bytes saved in "Anexos" by that name (or "name-2"…); its address for the note.</summary>
    public static string Save(string folder, byte[] picture, string name, string ext)
    {
        string to = Free(folder, name, ext);
        File.WriteAllBytes(to, picture);
        return Address(FolderName + "\\" + Path.GetFileName(to));
    }

    private static string Address(string relative) =>
        string.Join('/', relative.Split('\\').Select(p => Uri.EscapeDataString(p).Replace("(", "%28").Replace(")", "%29")));

    private static string Free(string folder, string name, string ext)
    {
        string dir = Path.Combine(folder, FolderName);
        Directory.CreateDirectory(dir);
        for (int i = 1; ; i++)
        {
            string p = Path.Combine(dir, (i == 1 ? name : $"{name}-{i}") + ext);
            if (!File.Exists(p)) return p;
        }
    }

    /// <summary>"Salvar como" in another folder: the pictures the note uses go along (those beside it; never over a file that's there).</summary>
    public static void CopyUsed(string text, string from, string to)
    {
        if (string.Equals(Path.GetFullPath(from), Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase)) return;
        foreach (var pic in MarkdownLite.ParseDoc(text).SelectMany(l => l.Images))
        {
            if (Uri.UnescapeDataString(pic.Url).Contains("..")) continue;
            string? a = Resolve(from, pic.Url), b = Resolve(to, pic.Url);
            if (a == null || b == null || !File.Exists(a) || File.Exists(b)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(b)!);
            File.Copy(a, b);
        }
    }

    // ---------------------------------------------------------------- what's on the clipboard, or dragged in

    /// <summary>Text wins over the picture that Word or Excel also copy of it.</summary>
    public static bool Has(IDataObject? d) => d != null && (Files(d).Count > 0
        || !d.GetDataPresent(DataFormats.UnicodeText) && (d.GetDataPresent("PNG") || d.GetDataPresent(DataFormats.Bitmap)));

    /// <summary>The picture files in it; none when something else is there too (a folder, a .txt...).</summary>
    public static List<string> Files(IDataObject d)
    {
        if (!d.GetDataPresent(DataFormats.FileDrop) || d.GetData(DataFormats.FileDrop) is not string[] all) return new();
        return all.Length > 0 && all.All(f => IsPicture(f) && File.Exists(f)) ? all.ToList() : new();
    }

    /// <summary>The copied picture as a PNG maker to run off the screen's thread (its own PNG when there's one: it keeps the see-through parts).</summary>
    public static Func<byte[]>? Copied(IDataObject d)
    {
        if (d.GetData("PNG") is MemoryStream ms) { var bytes = ms.ToArray(); return () => bytes; }
        if (d.GetData(DataFormats.Bitmap) is not BitmapSource src) return null;
        // (a plain copied bitmap often says its see-through channel is 0 everywhere: the picture would come out invisible)
        var solid = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);
        var still = BitmapFrame.Create(new WriteableBitmap(solid));
        still.Freeze();
        return () =>
        {
            var png = new PngBitmapEncoder();
            png.Frames.Add(still);
            using var o = new MemoryStream();
            png.Save(o);
            return o.ToArray();
        };
    }

    // ---------------------------------------------------------------- reading

    /// <summary>The picture's size, turned as the camera held it (only the file's header is read); null when it can't be shown.</summary>
    public static Size? SizeOf(string? path)
    {
        try
        {
            if (path == null || !File.Exists(path)) return null;
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var frame = BitmapDecoder.Create(f, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            return Turn(frame) is 90 or 270 ? new Size(frame.PixelHeight, frame.PixelWidth) : new Size(frame.PixelWidth, frame.PixelHeight);
        }
        catch (Exception ex) when (Unreadable(ex)) { return null; }
    }

    /// <summary>The picture itself, read and shrunk off the screen's thread (the file isn't held open).</summary>
    public static Task<BitmapSource?> LoadAsync(string path, int maxWidth) => Task.Run(() =>
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            int turn, width;
            using (var head = new MemoryStream(bytes))
            {
                var frame = BitmapDecoder.Create(head, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                (turn, width) = (Turn(frame), frame.PixelWidth);
            }
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (width > maxWidth) bmp.DecodePixelWidth = maxWidth;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            BitmapSource result = turn == 0 ? bmp : new CachedBitmap(new TransformedBitmap(bmp, new RotateTransform(turn)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            result.Freeze();
            return result;
        }
        catch (Exception ex) when (Unreadable(ex)) { return null; }
    });

    private static int Turn(BitmapFrame frame)
    {
        try { return (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") is ushort o ? o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 } : 0; }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or IOException) { return 0; }
    }

    private static bool Unreadable(Exception ex) => ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException
        or ArgumentException or InvalidOperationException or OverflowException or System.Runtime.InteropServices.COMException;
}
