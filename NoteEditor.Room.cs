using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// Claude's place inside the note: what it was asked about is held (whatever is clicked or typed meanwhile) and an empty
/// space opens right below it, where the window draws the answer. The space is a padding that comes from a resource of
/// the line: a property set on the line itself would be one more step for Ctrl+Z, and it never gets to the file.
/// </summary>
public sealed partial class NoteEditor
{
    private const string RoomKey = "NoteRoom";
    private static readonly Setter RoomSetter = new(Block.PaddingProperty, new DynamicResourceExtension(RoomKey));

    private bool _held, _heldWhole;
    private TextPointer? _heldFrom, _heldTo;
    private (int At, string Text) _heldPlain;
    private Paragraph? _roomAt;
    private double _room;

    /// <summary>From now on Claude works on this: the selection, or the whole note.</summary>
    internal void HoldSource()
    {
        _held = true;
        _heldWhole = SelectedText.Trim().Length == 0;
        if (_rich != null) (_heldFrom, _heldTo) = (_rich.Selection.Start, _rich.Selection.End);
        else if (_plain != null) _heldPlain = (_plain.SelectionStart, _plain.SelectedText);
    }

    internal void DropSource()
    {
        Room = 0;
        _held = false;
        _heldFrom = _heldTo = null;
    }

    /// <summary>The held text selected again. False: it isn't in the note anymore (erased meanwhile).</summary>
    internal bool SelectSource()
    {
        if (!_held) return true;
        if (_rich is { } rich)
        {
            if (_heldWhole) { rich.Selection.Select(rich.CaretPosition, rich.CaretPosition); return true; }
            if (!_heldFrom!.IsInSameDocument(rich.Document.ContentStart)) return false;
            rich.Selection.Select(_heldFrom, _heldTo!);
            return rich.Selection.Text.Trim().Length > 0;
        }
        if (_plain == null) return false;
        if (_heldWhole) { _plain.Select(_plain.CaretIndex, 0); return true; }
        var (at, text) = _heldPlain;
        if (string.CompareOrdinal(_plain.Text, at, text, 0, text.Length) != 0) at = _plain.Text.IndexOf(text, StringComparison.Ordinal);
        if (at < 0) return false;
        _plain.Select(at, text.Length);
        return true;
    }

    /// <summary>The first and the last line between two places; a selection that ends at a line's very start doesn't take that line.</summary>
    private static (Paragraph? First, Paragraph? Last) LinesOf(TextPointer from, TextPointer to)
    {
        Paragraph? first = from.Paragraph, last = to.Paragraph;
        if (last != null && last != first && Col(last, to) == 0 && last.PreviousBlock is Paragraph before) last = before;
        return (first, last);
    }

    private (Paragraph? First, Paragraph? Last) HeldLines()
    {
        var blocks = _rich!.Document.Blocks;
        var all = (blocks.FirstBlock as Paragraph, blocks.LastBlock as Paragraph);
        if (_heldWhole || _heldFrom?.IsInSameDocument(_rich.Document.ContentStart) != true) return all;
        var some = LinesOf(_heldFrom, _heldTo!);
        return some.First == null || some.Last == null ? all : some;
    }

    /// <summary>How tall the empty space is (below the held text; in plain text, above the note: its box has nowhere to open one).</summary>
    internal double Room
    {
        get => _room;
        set
        {
            var last = value > 0 && _rich != null ? HeldLines().Last : null;
            if (_room == value && last == _roomAt) return;
            _room = value;
            if (_rich == null) { Padding = new Thickness(0, value, 0, 0); return; }
            bool building = _building, hold = _holdLines;
            _building = _holdLines = true; // (nothing of the text changed)
            try
            {
                if (_roomAt != last) _roomAt?.Resources.Remove(RoomKey);
                if (last != null) last.Resources[RoomKey] = new Thickness(0, 0, 0, value);
                _roomAt = last;
            }
            finally { (_building, _holdLines) = (building, hold); }
            Caret?.Refresh();
        }
    }

    /// <summary>Where the space starts, in this editor's own place.</summary>
    internal double RoomTop => _rich != null && HeldLines().Last is { } last ? Bottom(last) : 0;

    private static double Bottom(Paragraph p) => p.ContentEnd.GetCharacterRect(LogicalDirection.Backward) is { IsEmpty: false } r ? r.Bottom : 0;

    /// <summary>Where the held text is: one box behind whole lines, or a box per line of some words.</summary>
    internal List<Rect> SourceBoxes()
    {
        if (!_held || _rich is not { } rich) return new();
        var (first, last) = HeldLines();
        if (first == null || last == null) return new();
        if (!_heldWhole && first == last && _heldFrom!.IsInSameDocument(first.ContentStart) && (Col(first, _heldFrom!) > 0 || _heldTo!.GetNextInsertionPosition(LogicalDirection.Forward)?.Paragraph == first)) return SourceLines();
        var top = first.ContentStart.GetCharacterRect(LogicalDirection.Forward);
        return new() { new Rect(new Point(-2, top.Top - 3), new Point(Math.Max(0, rich.ViewportWidth - 2), Bottom(last) + 3)) };
    }

    /// <summary>The held text line by line as drawn, only what's on screen.</summary>
    internal List<Rect> SourceLines()
    {
        var lines = new List<Rect>();
        if (!_held || _rich is not { } rich) return lines;
        var (first, last) = HeldLines();
        if (first == null || last == null) return lines;
        bool some = !_heldWhole && _heldFrom!.IsInSameDocument(first.ContentStart);
        TextPointer from = some ? _heldFrom! : first.ContentStart, to = some && _heldTo!.CompareTo(last.ContentEnd) < 0 ? _heldTo : last.ContentEnd;
        if (rich.GetPositionFromPoint(new Point(4, 1), true) is { } seen && seen.CompareTo(from) > 0) from = seen.GetLineStartPosition(0) is { } start && start.CompareTo(from) > 0 ? start : from;
        for (var p = from; p != null && p.CompareTo(to) < 0 && lines.Count < 200;)
        {
            var next = p.GetLineStartPosition(1, out int moved);
            var end = moved == 1 && next != null && next.CompareTo(to) <= 0 ? next.GetNextInsertionPosition(LogicalDirection.Backward) ?? next : to;
            var text = p.Paragraph is { } line && p.CompareTo(TextStart(line)) < 0 ? TextStart(line) : p;
            Rect a = text.GetCharacterRect(LogicalDirection.Forward), b = end.GetCharacterRect(LogicalDirection.Backward);
            if (!a.IsEmpty && a.Top > rich.ActualHeight) break;
            if (!a.IsEmpty && !b.IsEmpty && Math.Abs(a.Top - b.Top) < Math.Max(a.Height, b.Height) && b.Left > a.Left) lines.Add(new Rect(a.Left, a.Top, b.Left - a.Left, a.Height));
            if (moved != 1) break;
            p = next;
        }
        return lines;
    }

    internal double ScrollTop
    {
        get => ((TextBoxBase?)_rich ?? _plain)?.VerticalOffset ?? 0;
        set => ((TextBoxBase?)_rich ?? _plain)?.ScrollToVerticalOffset(value);
    }

    /// <summary>The wheel turned over what is drawn in the space: it's the note that scrolls.</summary>
    internal void Wheel(MouseWheelEventArgs e)
    {
        ((UIElement?)_rich ?? _plain)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = PreviewMouseWheelEvent });
    }
}
