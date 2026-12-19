using System;
using System.Collections.Generic;

namespace Notchy;

/// <summary>
/// The last notes left: going back to one finds it as it was (the caret, the scrolling, Ctrl+Z). It is the editor itself that's kept; one whose file
/// says something else by now isn't given back.
/// </summary>
internal sealed class NoteMemory
{
    private const int Most = 8;
    private readonly List<(string path, NoteEditor editor)> _left = new(); // (the latest last)

    public void Keep(string? path, NoteEditor? editor)
    {
        if (path == null || editor is not { CanReturn: true }) return;
        _left.RemoveAll(n => n.editor == editor || Same(n.path, path));
        _left.Add((path, editor));
        if (_left.Count > Most) _left.RemoveAt(0);
    }

    /// <summary>The editor this note had, if it still holds exactly <paramref name="text"/>.</summary>
    public NoteEditor? Take(string path, bool markdown, string text)
    {
        int i = _left.FindIndex(n => Same(n.path, path));
        if (i < 0) return null;
        var editor = _left[i].editor;
        _left.RemoveAt(i);
        if (editor.Markdown != markdown || editor.Text != text) return null;
        editor.MarkAll("");
        return editor;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
