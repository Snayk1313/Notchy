using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The search inside the text: every match softly marked, the current one under a pill that glides from one to the next.
/// The pill is drawn over the letters (with the same letters in dark on it), so nothing is changed in the text itself.
/// </summary>
public sealed partial class NoteEditor
{
    /// <summary>Line: the paragraph (null in plain text, where At counts from the start of the text). N: the line's number, from 0.</summary>
    private readonly record struct Hit(Paragraph? Line, int At, int Length, int N);

    private static readonly Color Swapped = Color.FromRgb(0x6B, 0xE0, 0x8F);
    private readonly List<Hit> _hits = new();
    /// <summary>What is drawn for each match (by its place in <see cref="_hits"/>); drawn once, it scrolls with the text.</summary>
    private readonly Dictionary<int, List<UIElement>> _marks = new();
    /// <summary>The marks and the pill stand where the text does (its whole height); this moves with the scrolling.</summary>
    private readonly Canvas _found = new() { IsHitTestVisible = false };
    private readonly TranslateTransform _foundAt = new(), _pillAt = new();
    private Border? _pill, _pillRing;
    private TextBlock? _pillText;
    private Rect _pillTo = Rect.Empty;
    private string _markQuery = "";
    private bool _markExact, _lookSoon, _marksSoon;
    private int _hit = -1, _scrollRun;

    /// <summary>The text changed while searching: the matches were counted again.</summary>
    internal event Action? HitsChanged;
    internal int HitCount => _hits.Count;
    internal int HitAt => _hit;
    /// <summary>The line of the current match (-1: none).</summary>
    internal int HitLine => _hit < 0 ? -1 : _hits[_hit].N;

    private TextBoxBase? Box => (TextBoxBase?)_rich ?? _plain;

    /// <summary>Marks every <paramref name="q"/> in the text ("" takes the marks away). Exact: accents count too (what would be replaced).</summary>
    public void MarkAll(string q, bool exact = false)
    {
        (_markQuery, _markExact) = (q, exact);
        _hit = -1;
        if (q.Length == 0) _from = null;
        Look();
        // (the text ends above the search's capsule. Of the box, not of the page: that would lay out the whole note again)
        double air = _hits.Count > 0 ? 60 : 0;
        if (Box is { } box && box.Padding.Bottom != air) box.Padding = new Thickness(0, 0, BarRoom, air);
        DrawMarks();
    }

    private void RedrawMarks()
    {
        if (_markQuery.Length == 0 || _lookSoon) return;
        _lookSoon = true;
        Dispatcher.BeginInvoke(() =>
        {
            _lookSoon = false;
            if (_markQuery.Length == 0) return;
            Look();
            _hit = Math.Min(_hit, _hits.Count - 1);
            DrawMarks();
            HitsChanged?.Invoke();
        }, DispatcherPriority.Background);
    }

    private void Look()
    {
        _hits.Clear();
        ClearMarks();
        string q = _markQuery;
        if (q.Length == 0) return;
        if (_view != null)
        {
            // (a big file: one per line, accents count)
            for (int i = 0; i < _viewLines!.Length; i++) if (_viewLines[i].T.Contains(q, StringComparison.OrdinalIgnoreCase)) _hits.Add(new(null, 0, 0, i));
            return;
        }
        int n = 0;
        if (_plain != null)
        {
            string t = _plain.Text;
            for (int from = 0; from <= t.Length; n++)
            {
                int end = t.IndexOf('\n', from);
                if (end < 0) end = t.Length;
                foreach (var (at, length) in NotesStore.Every(t[from..end], q, _markExact)) _hits.Add(new(null, from + at, length, n));
                from = end + 1;
            }
            return;
        }
        foreach (var b in _rich!.Document.Blocks)
        {
            if (b is Paragraph p) foreach (var (at, length) in NotesStore.Every(Letters(p), q, _markExact)) _hits.Add(new(p, at, length, n));
            n++;
        }
    }

    /// <summary>The line's text as <see cref="At"/> counts it: no list mark, a word half in bold in one piece.</summary>
    private static string Letters(Paragraph p)
    {
        var text = new System.Text.StringBuilder();
        void Read(IEnumerable<Inline> all) { foreach (var i in all) if (i is Run r) text.Append(r.Text); else if (i is Span s) Read(s.Inlines); }
        Read(Marked(p) ? p.Inlines.Skip(1) : p.Inlines);
        return text.ToString();
    }

    /// <summary>Where the search started: as its words change it looks from there, not from where the words before had led.</summary>
    private (int N, int At)? _from;

    /// <summary>The field was entered again: from where the caret is now.</summary>
    internal void SeekFromCaret() => _from = null;

    /// <summary>To the first match from the caret on (round to the first one).</summary>
    internal void SeekHit()
    {
        if (_markQuery.Length == 0) return;
        var from = _from ??= CaretPlace();
        GoHit(Math.Max(0, _hits.FindIndex(h => h.N > from.N || h.N == from.N && h.At >= from.At)));
        _from = from;
    }

    private (int N, int At) CaretPlace()
    {
        if (_view != null) return (_view.SelectedIndex, 0);
        if (_plain != null) return (_plain.Text.AsSpan(0, _plain.SelectionStart).Count('\n'), _plain.SelectionStart);
        var caret = _rich!.Selection.Start;
        return caret.Paragraph is { } p ? (_rich.Document.Blocks.TakeWhile(b => b != p).Count(), Col(p, caret)) : (0, 0);
    }

    internal int HitOnLine(int n) => Math.Max(0, _hits.FindIndex(h => h.N == n));

    /// <summary>To that match (round at the ends): the pill glides there, the text scrolls if it has to, the caret goes along.</summary>
    internal void GoHit(int i)
    {
        _from = null;
        if (_hits.Count == 0) { _hit = -1; DrawMarks(); return; }
        _hit = (i % _hits.Count + _hits.Count) % _hits.Count;
        var h = _hits[_hit];
        if (_view != null)
        {
            _view.SelectedIndex = h.N;
            _view.ScrollIntoView(_viewLines![h.N]);
            return;
        }
        var box = Box!;
        box.UpdateLayout();
        if (_rich != null) _rich.CaretPosition = At(h.Line!, h.At);
        else
        {
            _plain!.Select(h.At, 0);
            if (_plain.GetRectFromCharacterIndex(h.At).IsEmpty) { _plain.ScrollToLine(_plain.GetLineIndexFromCharacterIndex(h.At)); _plain.UpdateLayout(); }
        }
        DrawMarks(glide: true);
        if (Boxes(h) is not [var r, ..]) return;
        // (some air around it)
        double view = box.ViewportHeight;
        if (r.Top < Math.Min(40, view * 0.15) || r.Bottom > view - Math.Min(30, view * 0.15))
            ScrollTo(box, box.VerticalOffset + r.Top - view * 0.4, () => DrawMarks());
    }

    internal void SelectHit()
    {
        if (_hit < 0 || _view != null) return;
        var h = _hits[_hit];
        if (_rich != null) _rich.Selection.Select(At(h.Line!, h.At), At(h.Line!, h.At + h.Length));
        else _plain!.Select(h.At, h.Length);
    }

    private List<Rect> Boxes(Hit h) => ByLine(h.Line is { } p ? Boxes(At(p, h.At), At(p, h.At + h.Length)) : PlainBoxes(h.At, h.Length));

    /// <summary>Which matches are in the part of the text on screen.</summary>
    private IEnumerable<int> Seen()
    {
        if (_hits.Count == 0) return Enumerable.Empty<int>();
        if (_plain != null)
        {
            int top = _plain.GetFirstVisibleLineIndex(), end = _plain.GetLastVisibleLineIndex();
            if (top < 0 || end < 0) return Enumerable.Empty<int>();
            int from = _plain.GetCharacterIndexFromLineIndex(top), to = _plain.GetCharacterIndexFromLineIndex(end) + _plain.GetLineLength(end);
            return Enumerable.Range(0, _hits.Count).Where(i => _hits[i].At + _hits[i].Length > from && _hits[i].At < to);
        }
        // (asked before it is laid out, the text box throws; once it is, the scroll event asks again)
        _rich!.UpdateLayout();
        if (!_rich.Document.ContentStart.HasValidLayout) return Enumerable.Empty<int>();
        var first = _rich.GetPositionFromPoint(new Point(4, 1), true)?.Paragraph;
        var last = _rich.GetPositionFromPoint(new Point(4, Math.Max(1, _rich.ActualHeight - 1)), true)?.Paragraph;
        if (first == null || last == null) return Enumerable.Range(0, _hits.Count);
        int a = -1, b = -1, n = 0;
        foreach (var block in _rich.Document.Blocks) { if (block == first) a = n; if (block == last) { b = n; break; } n++; }
        return Enumerable.Range(0, _hits.Count).Where(i => _hits[i].N >= a && _hits[i].N <= b);
    }

    private void ClearMarks()
    {
        foreach (var m in _marks.Values.SelectMany(m => m)) _found.Children.Remove(m);
        _marks.Clear();
    }

    /// <summary>The text scrolled, or was laid out again (<paramref name="moved"/>: the marks aren't where the words are any more).</summary>
    private void MarksScrolled(bool moved)
    {
        if (_hits.Count == 0) return;
        if (moved) ClearMarks();
        DrawMarks();
    }

    private void DrawMarks(bool glide = false)
    {
        if (_view != null || Box is not { } box) return;
        if (_hits.Count == 0 || _hit < 0) HidePill();
        if (_hits.Count == 0) return;
        if (_found.Parent == null) { _found.RenderTransform = _foundAt; _layer.Children.Insert(0, _found); }
        var by = new Vector(box.HorizontalOffset, box.VerticalOffset);
        (_foundAt.X, _foundAt.Y) = (-by.X, -by.Y);
        // (where the text ends, above the capsule, its marks end too)
        _found.Clip = new RectangleGeometry(new Rect(by.X - 4, by.Y - 2, box.ActualWidth + 8, Math.Max(0, box.ActualHeight - box.Padding.Bottom) + 2));
        if (_hit >= 0)
        {
            if (_marks.Remove(_hit, out var under)) foreach (var m in under) _found.Children.Remove(m);
            var on = Boxes(_hits[_hit]);
            if (on.Count == 0) HidePill();
            else
            {
                // (cut in two by the end of a line: the letters stay as they are, both parts under a stronger mark)
                if (on.Count > 1) _marks[_hit] = on.Skip(1).Select(r => Mark(Rect.Offset(r, by), 0x80)).ToList();
                ShowPill(_hits[_hit], Rect.Offset(on[0], by), on.Count == 1, glide);
            }
        }
        MoreMarks();
    }

    /// <summary>
    /// The matches on screen that aren't marked yet, a few milliseconds at a time: a letter that is everywhere never holds a key or the scrolling.
    /// shortcut: 300 marks at most on one screen; more only if someone looks for a single letter in a page of tiny text.
    /// </summary>
    private void MoreMarks()
    {
        if (_hits.Count == 0 || Box is not { } box) return;
        var by = new Vector(box.HorizontalOffset, box.VerticalOffset);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (int i in Seen().Take(300))
        {
            if (i == _hit || _marks.ContainsKey(i)) continue;
            _marks[i] = Boxes(_hits[i]).Select(r => Mark(Rect.Offset(r, by), 0x38)).ToList();
            if (clock.ElapsedMilliseconds < 8) continue;
            if (_marksSoon) return;
            _marksSoon = true;
            Dispatcher.BeginInvoke(() => { _marksSoon = false; MoreMarks(); }, DispatcherPriority.Background);
            return;
        }
    }

    private UIElement Mark(Rect r, byte strong)
    {
        var c = ((SolidColorBrush)_accent).Color;
        var mark = new Border { Width = r.Width + 2, Height = r.Height, CornerRadius = new CornerRadius(3), Background = Frozen(Color.FromArgb(strong, c.R, c.G, c.B)) };
        Canvas.SetLeft(mark, r.Left - 1);
        Canvas.SetTop(mark, r.Top);
        _found.Children.Insert(0, mark);
        return mark;
    }

    // ---------------------------------------------------------------- the pill

    private const double PillAir = 2;

    private void ShowPill(Hit h, Rect at, bool whole, bool glide)
    {
        var c = ((SolidColorBrush)_accent).Color;
        if (_pill == null)
        {
            _pillText = new TextBlock { Foreground = Frozen(Color.FromRgb(0x2A, 0x0B, 0x33)), Margin = new Thickness(PillAir, 0, 0, 0) };
            _pillRing = new Border { BorderBrush = _accent, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), Opacity = 0 };
            _pill = new Border
            {
                CornerRadius = new CornerRadius(5), RenderTransform = _pillAt, Opacity = 0,
                Child = new Grid { Children = { _pillRing, _pillText } },
            };
            _found.Children.Add(_pill);
        }
        _pill.Background = whole ? new LinearGradientBrush(NotesWindow.Pale(c), c, 90) : Frozen(Color.FromArgb(0x80, c.R, c.G, c.B));
        _pillText!.Text = whole ? h.Line is { } p ? Letters(p).Substring(h.At, h.Length) : _plain!.Text.Substring(h.At, h.Length) : "";
        // (written as it is there: a word in bold or in a title keeps its shape)
        var like = h.Line is { } line ? RunAt(line, h.At) : null;
        (_pillText.FontSize, _pillText.FontWeight, _pillText.FontStyle, _pillText.FontFamily) = like != null
            ? (like.FontSize, like.FontWeight, like.FontStyle, like.FontFamily) : (Box!.FontSize, Box.FontWeight, Box.FontStyle, Box.FontFamily);
        var to = new Rect(at.Left - PillAir, at.Top, at.Width + 2 * PillAir, at.Height);
        bool shown = _pill.Opacity > 0 && _pillTo != Rect.Empty, moved = !shown || Math.Abs(to.X - _pillTo.X) + Math.Abs(to.Y - _pillTo.Y) + Math.Abs(to.Width - _pillTo.Width) > 0.5;
        _pill.Height = to.Height;
        if (moved)
        {
            void Slide(DependencyProperty x, double v) => _pillAt.BeginAnimation(x, glide && shown ? new DoubleAnimation(v, Ms(340)) { EasingFunction = NotesMotion.Spring } : null);
            Slide(TranslateTransform.XProperty, to.X);
            Slide(TranslateTransform.YProperty, to.Y);
            (_pillAt.X, _pillAt.Y) = (to.X, to.Y);
            _pill.BeginAnimation(WidthProperty, glide && shown ? new DoubleAnimation(to.Width, Ms(260)) { EasingFunction = Out } : null);
            _pill.Width = to.Width;
            _pillTo = to;
        }
        if (!shown) { _pill.Opacity = 1; _pill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(150)) { FillBehavior = FillBehavior.Stop }); }
        if (!glide) return;
        _pillRing!.BeginAnimation(MarginProperty, new ThicknessAnimation(new Thickness(0), new Thickness(-7), Ms(600)) { EasingFunction = Out });
        _pillRing.BeginAnimation(OpacityProperty, new DoubleAnimation(0.6, 0, Ms(600)) { EasingFunction = Out });
    }

    private void HidePill()
    {
        if (_pill == null) return;
        _pill.Opacity = 0;
        _pillTo = Rect.Empty;
    }

    /// <summary>The piece of text (its size, bold…) at a letter of the line.</summary>
    private static TextElement RunAt(Paragraph p, int col) => Into(p, col).Parent as TextElement ?? p;

    /// <summary>As <see cref="At"/>, but where two pieces meet it is in the one that starts there: what's written over a bold word stays bold.</summary>
    private static TextPointer Into(Paragraph p, int col)
    {
        var at = At(p, col);
        while (at.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text && at.GetNextContextPosition(LogicalDirection.Forward) is { } next && next.CompareTo(p.ContentEnd) < 0) at = next;
        return at;
    }

    // ---------------------------------------------------------------- replacing

    private bool CanReplace(string with) => _hits.Count > 0 && Box is { IsReadOnly: false } && !with.Contains('\n');

    /// <summary>The new words go in before the old ones go out: a bold word emptied first would take its bold with it.</summary>
    private static void Write(Hit h, string with)
    {
        if (with.Length > 0) Into(h.Line!, h.At).InsertTextInRun(with);
        int old = h.At + with.Length;
        new TextRange(Into(h.Line!, old), At(h.Line!, old + h.Length)).Text = "";
    }

    /// <summary>The current match becomes <paramref name="with"/>; on to the next one.</summary>
    internal bool ReplaceHit(string with)
    {
        if (_hit < 0 || !CanReplace(with)) return false;
        var h = _hits[_hit];
        if (_rich != null) { using var step = _rich.DeclareChangeBlock(); Write(h, with); }
        else { _plain!.Select(h.At, h.Length); _plain.SelectedText = with; }
        Look();
        GlowSwapped(new() { h with { Length = with.Length } });
        int end = h.At + with.Length, next = _hits.FindIndex(x => _plain != null ? x.At >= end : x.N > h.N || x.N == h.N && x.At >= end);
        GoHit(Math.Max(0, next));
        return true;
    }

    /// <summary>Every match becomes <paramref name="with"/>, one step for Ctrl+Z; how many.</summary>
    internal int ReplaceAll(string with)
    {
        if (!CanReplace(with)) return 0;
        var now = new List<Hit>();
        Paragraph? line = null;
        int moved = 0;
        foreach (var h in _hits)
        {
            if (h.Line != line) { line = h.Line; moved = 0; }
            now.Add(h with { At = h.At + moved, Length = with.Length });
            moved += with.Length - h.Length;
        }
        if (_rich != null)
        {
            using var step = _rich.DeclareChangeBlock();
            for (int i = _hits.Count - 1; i >= 0; i--) Write(_hits[i], with);
        }
        else
        {
            var text = new System.Text.StringBuilder(_plain!.Text);
            for (int i = _hits.Count - 1; i >= 0; i--) text.Remove(_hits[i].At, _hits[i].Length).Insert(_hits[i].At, with);
            double top = _plain.VerticalOffset;
            _plain.SelectAll();
            _plain.SelectedText = text.ToString(); // (Text = … would forget Ctrl+Z)
            _plain.Select(now[0].At, 0);
            _plain.ScrollToVerticalOffset(top);
        }
        _hit = -1;
        Look();
        DrawMarks();
        Box!.UpdateLayout();
        GlowSwapped(now);
        return now.Count;
    }

    /// <summary>What was just written over glows green, where it's in sight.</summary>
    private void GlowSwapped(List<Hit> now)
    {
        Box!.UpdateLayout();
        var kept = _hits.ToList();
        _hits.Clear();
        _hits.AddRange(now);
        var boxes = Seen().Take(300).Select(i => Boxes(now[i])).ToList();
        _hits.Clear();
        _hits.AddRange(kept);
        foreach (var b in boxes) Glow(b, Swapped); // (each on its own: together, one line's would be a single glow)
    }

#if DEBUG
    internal int TestMarks => _marks.Count;
    internal string TestHit => _pill is { Opacity: > 0 } ? _pillText!.Text : "";
    /// <summary>The pill and the letters under it, both where they are drawn now.</summary>
    internal (Rect Pill, Rect Word) TestPill => _hit < 0 || _pill == null ? default
        : (new Rect(_pillAt.X + _foundAt.X, _pillAt.Y + _foundAt.Y, _pill.ActualWidth, _pill.ActualHeight), Boxes(_hits[_hit]) is [var r, ..] ? r : default);
#endif
}
