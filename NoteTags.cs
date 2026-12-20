using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Notchy;

/// <summary>A coloured tag of Notchy Notas and the notes that have it (full paths): the files themselves are left alone.</summary>
public sealed class NoteTag
{
    public string Name { get; set; } = "";
    /// <summary>Which of <see cref="NoteTags.Colors"/>.</summary>
    public int Color { get; set; }
    /// <summary>Its group is closed in the window's list.</summary>
    public bool Folded { get; set; }
    public List<string> Notes { get; set; } = new();

    internal Color Ink => NoteTags.Colors[Math.Clamp(Color, 0, NoteTags.Colors.Length - 1)];
}

/// <summary>The tags: one per note at most (the list is divided by them). Nothing here saves the settings.</summary>
public static class NoteTags
{
    public const int MaxName = 24;
    public static readonly Color[] Colors =
    {
        Color.FromRgb(0xFF, 0x7A, 0x8A), Color.FromRgb(0xFF, 0xB0, 0x5C), Color.FromRgb(0xFF, 0xD9, 0x68), Color.FromRgb(0x6E, 0xDC, 0x8C),
        Color.FromRgb(0x5C, 0xC8, 0xFF), Color.FromRgb(0x8F, 0x9B, 0xFF), Color.FromRgb(0xF0, 0x8C, 0xFF),
    };

    public static List<NoteTag> All => AppSettings.Current.NotesTags;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static NoteTag? Of(string path) => All.FirstOrDefault(t => t.Notes.Any(p => Same(p, path)));

    /// <summary>The note gets this tag in place of the one it had (null: none).</summary>
    public static void Put(string path, NoteTag? tag)
    {
        foreach (var t in All) t.Notes.RemoveAll(p => Same(p, path));
        if (tag == null) return;
        tag.Notes.Add(path);
        tag.Folded = false; // (the note is seen going there)
    }

    /// <summary>The tag called that, made now if there's none.</summary>
    public static NoteTag Named(string name, int color)
    {
        name = name.ReplaceLineEndings(" ").Trim();
        if (name.Length > MaxName) name = name[..MaxName].TrimEnd();
        var tag = All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.CurrentCultureIgnoreCase));
        if (tag == null) All.Add(tag = new NoteTag { Name = name, Color = Math.Clamp(color, 0, Colors.Length - 1) });
        return tag;
    }

    /// <summary>For a new tag: the first colour no other has.</summary>
    public static int FreeColor() => Enumerable.Range(0, Colors.Length).OrderBy(i => All.Count(t => t.Color == i)).First();
}
