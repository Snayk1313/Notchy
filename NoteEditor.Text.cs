using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Notchy;

/// <summary>
/// The editor's text tools after the Windows Notepad: struck text, links (Ctrl+K, Ctrl+click), numbered and nested lists
/// (Tab / Shift+Tab), clear formatting, go to line (Ctrl+G), date and time (F5), the speller's menu and common typos fixed.
/// Their motions: the to-do box pops and its tick draws, a format glows on its text, a list mark slides in, the line
/// gone to glows. Glows are drawn on a layer over the text, never in it (nothing enters Ctrl+Z).
/// </summary>
public sealed partial class NoteEditor
{
    private static readonly Brush LinkInk = Frozen(Color.FromRgb(0xF6, 0xB8, 0xFF));
    private readonly Canvas _layer = new() { ClipToBounds = true };
    private Border? _ask;
    /// <summary>Which little box is open ("link", "line"), and which one just closed and when (its own button or key closes it).</summary>
    private string? _askKind, _askGone;
    private DateTime _askGoneAt;

    /// <summary>The same box asked again while it's open (or as it closes from that click): only closes it.</summary>
    private bool Toggled(string kind)
    {
        if (_ask != null && _askKind == kind) { CloseAsk(true); _askGone = null; return true; }
        return _askGone == kind && (DateTime.UtcNow - _askGoneAt).TotalMilliseconds < 300;
    }

    /// <summary>The caret moved or the selection changed (the window's footer: line, column, characters picked).</summary>
    public event Action? CaretMoved;

    private bool IsReadOnly => _rich?.IsReadOnly ?? _plain?.IsReadOnly ?? true;

    private void OnTextKey(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_menu is { IsOpen: true } && key == Key.Escape) { e.Handled = true; _menu.IsOpen = false; return; }
        if (_ask?.IsKeyboardFocusWithin == true)
        {
            // its own shortcut again closes the box
            if (mods == ModifierKeys.Control && (key, _askKind) is (Key.K, "link") or (Key.G, "line")) { e.Handled = true; CloseAsk(true); }
            return;
        }
        Action? act = (mods, key) switch
        {
            (ModifierKeys.Control, Key.G) => AskLine,
            (ModifierKeys.None, Key.F5) when !IsReadOnly && _view == null => InsertDate,
            (ModifierKeys.Control, Key.K) when _rich is { IsReadOnly: false } => AskLink,
            (ModifierKeys.Control | ModifierKeys.Shift, Key.X) when _rich is { IsReadOnly: false } => ToggleStrike,
            _ => null,
        };
        if (act == null) return;
        e.Handled = true;
        act();
    }

    /// <summary>What the caret is on (the window's buttons light up): bold, italic, struck, the line's kind, a link.</summary>
    public (bool Bold, bool Italic, bool Strike, LineKind Kind, bool Link) Formats()
    {
        if (_rich == null) return default;
        var sel = _rich.Selection;
        var p = sel.Start.Paragraph;
        var kind = p?.Tag is LineTag t ? (MarkdownLite.IsList(t.Kind) && !Marked(p) ? LineKind.Text : t.Kind) : LineKind.Text;
        bool heading = kind is LineKind.H1 or LineKind.H2 or LineKind.H3;
        bool bold = !heading && sel.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight w && w.ToOpenTypeWeight() >= 600;
        bool italic = sel.GetPropertyValue(TextElement.FontStyleProperty) is FontStyle f && f == FontStyles.Italic;
        bool strike = sel.GetPropertyValue(Inline.TextDecorationsProperty) is TextDecorationCollection d && !(bool)d.GetValue(OursProperty)
            && d.Any(x => x.Location == TextDecorationLocation.Strikethrough);
        return (bold, italic, strike, kind, LinkAt(sel.Start) != null);
    }

    // ---------------------------------------------------------------- a line's text, by letter

    /// <summary>Where a line's text starts: after its list mark / to-do box.</summary>
    private static TextPointer TextStart(Paragraph p) => Marked(p) ? p.Inlines.FirstInline.ElementEnd : p.ContentStart;

    /// <summary>How many letters of the line's text are before <paramref name="at"/>.</summary>
    private static int Col(Paragraph p, TextPointer at) => at.CompareTo(TextStart(p)) <= 0 ? 0 : new TextRange(TextStart(p), at).Text.Length;

    /// <summary>The place <paramref name="col"/> letters into the line's text.</summary>
    private static TextPointer At(Paragraph p, int col)
    {
        var q = TextStart(p);
        while (col > 0 && q.CompareTo(p.ContentEnd) < 0)
        {
            if (q.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                int n = Math.Min(col, q.GetTextRunLength(LogicalDirection.Forward));
                q = q.GetPositionAtOffset(n)!;
                col -= n;
            }
            else q = q.GetNextContextPosition(LogicalDirection.Forward)!;
        }
        return q;
    }

    /// <summary>The spans with the letters [<paramref name="from"/>, <paramref name="to"/>) changed.</summary>
    private static List<MdSpan> Change(List<MdSpan> spans, int from, int to, Func<MdSpan, MdSpan> change)
    {
        var list = new List<MdSpan>();
        int at = 0;
        foreach (var s in spans)
        {
            int a = at, b = at + s.Text.Length;
            at = b;
            int x = Math.Clamp(from, a, b), y = Math.Clamp(to, a, b);
            if (x > a) list.Add(s with { Text = s.Text[..(x - a)] });
            if (y > x) list.Add(change(s with { Text = s.Text[(x - a)..(y - a)] }));
            if (b > y) list.Add(s with { Text = s.Text[(y - a)..] });
        }
        return list;
    }

    private Paragraph Replace(Paragraph p, MdLine l)
    {
        var np = Build(l);
        _rich!.BeginChange(); // (one step for Ctrl+Z)
        try
        {
            _rich.Document.Blocks.InsertBefore(p, np);
            _rich.Document.Blocks.Remove(p);
        }
        finally { _rich.EndChange(); }
        return np;
    }

    /// <summary>The lines the selection touches; not the pictures (a title or a list mark means nothing on them).</summary>
    private List<Paragraph> SelectedLines()
    {
        var sel = _rich!.Selection;
        return Lines.Where(p => p.ContentEnd.CompareTo(sel.Start) >= 0 && p.ContentStart.CompareTo(sel.End) <= 0 && Pictures(p) == null).ToList();
    }

    // ---------------------------------------------------------------- struck, clear formatting

    public void ToggleStrike()
    {
        if (_rich == null) return;
        var sel = _rich.Selection;
        bool on = sel.GetPropertyValue(Inline.TextDecorationsProperty) is TextDecorationCollection d && !(bool)d.GetValue(OursProperty)
            && d.Any(x => x.Location == TextDecorationLocation.Strikethrough);
        sel.ApplyPropertyValue(Inline.TextDecorationsProperty, on ? new TextDecorationCollection() : TextDecorations.Strikethrough);
        GlowSelection();
    }

    /// <summary>The selection (or the caret's line) back to plain text: no bold, italic, struck, link, title or list.</summary>
    public void ClearFormat()
    {
        if (_rich == null) return;
        var sel = _rich.Selection;
        var lines = SelectedLines();
        if (lines.Count == 0) return;
        using var step = _rich.DeclareChangeBlock(); // (one step for Ctrl+Z)
        int from = sel.IsEmpty ? 0 : Col(lines[0], sel.Start), to = sel.IsEmpty ? int.MaxValue : Col(lines[^1], sel.End);
        var made = new List<Paragraph>();
        for (int i = 0; i < lines.Count; i++)
        {
            var p = lines[i];
            var l = Read(p);
            if (l.Kind == LineKind.Raw) { made.Add(p); continue; }
            l.Spans = Change(l.Spans, i == 0 ? from : 0, i == lines.Count - 1 ? to : int.MaxValue, s => new MdSpan(s.Text, false, false));
            l.Kind = LineKind.Text;
            l.Checked = false;
            double size = p.FontSize;
            var np = Replace(p, l);
            Arrive(np, size);
            made.Add(np);
        }
        var start = sel.IsEmpty ? TextStart(made[0]) : At(made[0], from);
        var end = sel.IsEmpty ? made[^1].ContentEnd : to == int.MaxValue ? made[^1].ContentEnd : At(made[^1], to);
        _rich.Selection.Select(start, end);
        Renumber(made[^1]);
        Glow(start, end);
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- links

    private TextDecorationCollection? _linkLine;

    private Hyperlink Link(string url)
    {
        if (_linkLine == null)
        {
            var c = ((SolidColorBrush)_accent).Color;
            _linkLine = new TextDecorationCollection { new TextDecoration(TextDecorationLocation.Underline, new Pen(Frozen(Color.FromArgb(0xB0, c.R, c.G, c.B)), 1), 1, TextDecorationUnit.FontRecommended, TextDecorationUnit.FontRecommended) };
            _linkLine.SetValue(OursProperty, true);
            _linkLine.Freeze();
        }
        return new Hyperlink { Tag = url, Foreground = LinkInk, TextDecorations = _linkLine, ToolTip = url + "  ·  " + Loc.T("notes.link.open") };
    }

    private static Hyperlink? LinkAt(TextPointer at)
    {
        for (var el = at.Parent as TextElement; el != null; el = el.Parent as TextElement)
            if (el is Hyperlink h) return h;
        return null;
    }

    /// <summary>Ctrl+K: a little box under the selection for the address; inside a link, its address to change (empty: no link).</summary>
    public void AskLink()
    {
        if (_rich == null || _rich.IsReadOnly || Toggled("link")) return;
        var sel = _rich.Selection;
        var link = LinkAt(sel.Start);
        if (link == null && sel.IsEmpty && WordAt(sel.Start) is { } word) sel.Select(word.Start, word.End);
        var (a, b) = link != null ? (link.ContentStart, link.ContentEnd) : (sel.Start, sel.End);
        if (a.Paragraph is not { } p) return;
        if (b.Paragraph != p) b = p.ContentEnd;
        int from = Col(p, a), to = Col(p, b);
        _rich.Selection.Select(a, b);
        var box = a.GetCharacterRect(LogicalDirection.Forward);
        var more = link is { Tag: string url }
            ? new (string, string, string?, Action)[] { ("\uE8A7", Loc.T("notes.link.go"), Loc.T("notes.link.click"), () => Open(url)), ("\uE738", Loc.T("notes.link.remove"), null, () => SetLink(p, from, to, "")) }
            : Array.Empty<(string, string, string?, Action)>();
        Ask("link", Loc.T("notes.link.hint"), link?.Tag as string ?? "", 220, new Point(box.Left - 6, box.Bottom + 6), url => SetLink(p, from, to, url.Trim()), "\uE71B", more);
    }

    /// <summary>The word the caret is in (letters and digits), or null between words.</summary>
    private static TextRange? WordAt(TextPointer at)
    {
        string back = at.GetTextInRun(LogicalDirection.Backward), ahead = at.GetTextInRun(LogicalDirection.Forward);
        int b = back.Length, a = 0;
        while (b > 0 && char.IsLetterOrDigit(back[b - 1])) b--;
        while (a < ahead.Length && char.IsLetterOrDigit(ahead[a])) a++;
        if (b == back.Length && a == 0) return null;
        return new TextRange(at.GetPositionAtOffset(b - back.Length)!, at.GetPositionAtOffset(a)!);
    }

    private void SetLink(Paragraph p, int from, int to, string url)
    {
        if (p.Parent == null || Pictures(p) != null) return;
        var l = Read(p);
        if (l.Kind == LineKind.Raw) return;
        if (from == to)
        {
            if (url.Length == 0) return;
            // nothing picked: the address goes in as the link's own text
            l.Spans = Change(l.Spans, 0, from, s => s);
            int at = 0, k = 0;
            for (; k < l.Spans.Count && at < from; k++) at += l.Spans[k].Text.Length;
            l.Spans.Insert(k, new MdSpan(url, false, false));
            to = from + url.Length;
        }
        l.Spans = Change(l.Spans, from, to, s => s with { Url = url.Length > 0 ? url : null });
        var np = Replace(p, l);
        var start = At(np, from);
        var end = At(np, to);
        _rich!.Selection.Select(end, end);
        Glow(start, end);
        Changed?.Invoke();
    }

    /// <summary>Ctrl+click on a link opens it (web and e-mail addresses only: a note can't start a program).</summary>
    private void OpenLink(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (_rich!.GetPositionFromPoint(e.GetPosition(_rich), false) is not { } at || LinkAt(at) is not { Tag: string url }) return;
        e.Handled = true;
        Open(url);
    }

    internal static bool Open(string url)
    {
        string u = url.Trim();
        if (!Regex.IsMatch(u, @"^(https?|mailto):", RegexOptions.IgnoreCase))
        {
            if (u.Contains(':') || u.Contains('\\') || !u.Contains('.')) return false;
            u = "https://" + u;
        }
        try { Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); return true; }
        catch { return false; }
    }

    // ---------------------------------------------------------------- lists: numbers, nesting, motion

    private static bool IsItem(Paragraph p) => p.Tag is LineTag t && MarkdownLite.IsList(t.Kind) && Marked(p);
    private static int Depth(string indent) => indent.Sum(c => c == '\t' ? 4 : 1);

    /// <summary>The numbers of the list around <paramref name="p"/> in order, each level on its own (its first keeps its number).</summary>
    private void Renumber(Paragraph p)
    {
        if (!IsItem(p))
        {
            if (p.NextBlock is Paragraph next && IsItem(next)) p = next;
            else return;
        }
        Block? b = p;
        while (b.PreviousBlock is Paragraph prev && IsItem(prev)) b = prev;
        var counters = new Dictionary<int, int>();
        for (; b is Paragraph q && IsItem(q); b = q.NextBlock)
        {
            var tag = (LineTag)q.Tag!;
            int depth = Depth(tag.Indent);
            foreach (int k in counters.Keys.Where(k => k > depth).ToList()) counters.Remove(k);
            if (tag.Kind != LineKind.Numbered) { counters.Remove(depth); continue; }
            int n = counters.TryGetValue(depth, out int c) ? c + 1 : tag.Number;
            counters[depth] = n;
            if (tag.Number == n) continue;
            tag.Number = n;
            if (q.Inlines.FirstInline is InlineUIContainer { Child: TextBlock t }) t.Text = $"{n}{tag.Marker}";
        }
    }

    /// <summary>Tab / Shift+Tab on list lines: one level in or out, at most one deeper than the item above; one step for Ctrl+Z. False when the caret isn't on a list.</summary>
    private bool Nest(bool outdent)
    {
        var lines = SelectedLines().Where(IsItem).ToList();
        if (lines.Count == 0) return false;
        int above = lines[0].PreviousBlock is Paragraph prev && IsItem(prev) ? Depth(((LineTag)prev.Tag!).Indent) : 0;
        if (!outdent && Depth(((LineTag)lines[0].Tag!).Indent) > above) return true;
        var caret = lines.Count == 1 && _rich!.Selection.IsEmpty ? _rich.CaretPosition : null;
        int col = caret == null ? 0 : Col(lines[0], caret);
        _rich!.BeginChange();
        try
        {
            foreach (var p in lines)
            {
                var tag = (LineTag)p.Tag!;
                int spaces = tag.Indent.Length - tag.Indent.TrimStart(' ').Length;
                string indent = !outdent ? "\t" + tag.Indent
                    : tag.Indent.StartsWith('\t') ? tag.Indent[1..] : tag.Indent[Math.Min(spaces, 4)..];
                if (indent == tag.Indent) continue;
                double was = p.Margin.Left;
                // (a tag of its own: WPF's undo puts the old one back, with the old indent and number)
                Restyle(p, new LineTag
                {
                    Kind = tag.Kind, Checked = tag.Checked, Indent = indent, Marker = tag.Marker, Tick = tag.Tick, Dim = tag.Dim,
                    Number = !outdent && tag.Kind == LineKind.Numbered ? 1 : tag.Number, // (a list inside starts at 1)
                });
                // (only the mark slides: each frame of an animated paragraph margin would be one more step for Ctrl+Z)
                if (p.Inlines.FirstInline is InlineUIContainer { Child: FrameworkElement m })
                {
                    var slide = new TranslateTransform();
                    m.RenderTransform = slide;
                    slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(was - p.Margin.Left, 0, Ms(120)) { EasingFunction = Out });
                }
            }
            Renumber(lines[0]);
            if (caret != null) _rich.CaretPosition = At(lines[0], col);
        }
        finally { _rich.EndChange(); }
        return true;
    }

    /// <summary>
    /// Backspace at the start of a list line's text: one level out, then the mark goes. (WPF's own only drew the line further left: the note still
    /// had the indent, and the next lines took it.)
    /// </summary>
    private bool BackOut()
    {
        if (!_rich!.Selection.IsEmpty || _rich.CaretPosition.Paragraph is not { } p || !IsItem(p) || Col(p, _rich.CaretPosition) > 0) return false;
        if (((LineTag)p.Tag!).Indent.Length > 0) return Nest(outdent: true);
        Unlist(p);
        return true;
    }

    /// <summary>The line stops being a list item, in one step for Ctrl+Z.</summary>
    private void Unlist(Paragraph p)
    {
        _rich!.BeginChange();
        try
        {
            Restyle(p, new LineTag());
            _rich.CaretPosition = p.ContentStart;
            Renumber(p);
        }
        finally { _rich.EndChange(); }
    }

    /// <summary>Tabs just put in with nothing else typed since, and where the caret was left.</summary>
    private int _tabs, _tabEnd;
    private bool _tabbing;

    /// <summary>
    /// Tab / Shift+Tab on other lines: a tab in the text, at the caret or at the start of each selected line. (WPF's own Tab at a line's start only
    /// pushed the line aside, a step at a time for Ctrl+Z, and that isn't in the file: it was gone when the note opened again.)
    /// </summary>
    private void Indent(bool outdent)
    {
        var lines = SelectedLines().Where(p => Pictures(p) == null).ToList();
        if (lines.Count == 0) return;
        if (!outdent && lines.Count == 1)
        {
            // (tabs one after the other are put in again together: one Ctrl+Z takes them all)
            int caret = _rich!.Document.ContentStart.GetOffsetToPosition(_rich.CaretPosition);
            _tabbing = true;
            try
            {
                if (_tabs > 0 && caret == _tabEnd && _rich.Selection.IsEmpty && _rich.CanUndo) _rich.Undo(); else _tabs = 0;
                _rich.BeginChange();
                try
                {
                    if (!_rich.Selection.IsEmpty) _rich.Selection.Text = "";
                    var at = _rich.CaretPosition.GetPositionAtOffset(0, LogicalDirection.Forward);
                    at.InsertTextInRun(new string('\t', ++_tabs));
                    _rich.CaretPosition = at;
                }
                finally { _rich.EndChange(); }
            }
            finally { _tabbing = false; }
            _tabEnd = _rich.Document.ContentStart.GetOffsetToPosition(_rich.CaretPosition);
            return;
        }
        _rich!.BeginChange();
        try
        {
            foreach (var p in lines)
            {
                if (!outdent) { p.ContentStart.InsertTextInRun("\t"); continue; }
                var start = p.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
                string text = start.GetTextInRun(LogicalDirection.Forward);
                int cut = text.StartsWith('\t') ? 1 : Math.Min(4, text.Length - text.TrimStart(' ').Length);
                if (cut > 0) start.DeleteTextInRun(cut);
            }
        }
        finally { _rich.EndChange(); }
    }

    private static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms * TestSlow);

    /// <summary>A line that changed kind: its mark slides in from the left as it opens room, a title's size grows (or shrinks) to its new one.</summary>
    private void Arrive(Paragraph np, double oldSize)
    {
        var span = Ms(240);
        if (Math.Abs(np.FontSize - oldSize) > 0.5)
            np.BeginAnimation(TextElement.FontSizeProperty, new DoubleAnimation(oldSize, np.FontSize, span) { FillBehavior = FillBehavior.Stop, EasingFunction = Out });
        if (np.Inlines.FirstInline is not InlineUIContainer { Child: FrameworkElement { Name: "mark" } m }) return;
        m.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = m.DesiredSize.Width - m.Margin.Left - m.Margin.Right;
        var grow = new DoubleAnimation(0, w, span) { FillBehavior = FillBehavior.Stop, EasingFunction = Out };
        grow.Completed += (_, _) => Caret?.Refresh(); // (in case the caret was placed while the mark was still narrow)
        m.BeginAnimation(WidthProperty, grow);
        Caret?.Along(m, w, (int)span.TotalMilliseconds);
        m.BeginAnimation(MinWidthProperty, grow);
        m.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, span));
        var slide = new TranslateTransform();
        m.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-10, 0, span) { EasingFunction = Out });
    }

    // ---------------------------------------------------------------- Markdown as you type

    /// <summary>
    /// A space typed after "-", "*", "1.", "[]", "#", "##" or "###" at a line's start: the line becomes that list, to-do
    /// or title (as in Obsidian); "[]" on a list line makes it a to-do. <paramref name="spaceIn"/>: the space is already in
    /// the text (Windows' own typing help, as its text suggestions, puts it there without a text-input event).
    /// </summary>
    private bool Shortcut(bool spaceIn = false)
    {
        if (_rich == null || !_rich.Selection.IsEmpty) return false;
        var caret = _rich.CaretPosition;
        if (caret.Paragraph is not { } p || Pictures(p) != null) return false;
        var tag = p.Tag as LineTag ?? new LineTag(); // (a line WPF made itself, as after deleting everything, has no tag: it's plain text)
        if (tag.Kind == LineKind.Raw) return false;
        var now = MarkdownLite.IsList(tag.Kind) && !Marked(p) ? LineKind.Text : tag.Kind;
        int col = Col(p, caret);
        if (col is 0 or > 7) return false;
        string head = new TextRange(TextStart(p), caret).Text;
        if (spaceIn) { if (!head.EndsWith(' ')) return false; head = head[..^1]; }
        if (head.Length > 6) return false;
        LineKind? to = null;
        int number = 1;
        if (now == LineKind.Text)
        {
            to = head switch
            {
                "-" or "*" or "+" => LineKind.Bullet, "#" => LineKind.H1, "##" => LineKind.H2, "###" => LineKind.H3,
                "[]" or "[ ]" or "-[]" or "-[ ]" => LineKind.Check, _ => null,
            };
            if (to == null && Regex.Match(head, @"^(\d{1,4})\.$") is { Success: true } m) { to = LineKind.Numbered; number = int.Parse(m.Groups[1].Value); }
        }
        else if (now is LineKind.Bullet && head is "[]" or "[ ]") to = LineKind.Check;
        if (to is not { } kind) return false;
        var l = Read(p);
        if (l.Kind == LineKind.Text && tag.Indent.Length > 0 && MarkdownLite.IsList(tag.Kind)) return false;
        l.Spans = Change(l.Spans, 0, col, s => s with { Text = "" });
        l.Spans.RemoveAll(x => x.Text.Length == 0);
        l.Kind = kind;
        l.Number = number;
        l.Checked = false;
        l.Marker = kind == LineKind.Numbered ? '.' : l.Marker is '.' or ')' ? '-' : l.Marker;
        double size = p.FontSize;
        var np = Replace(p, l);
        Arrive(np, size);
        _rich.CaretPosition = TextStart(np);
        Renumber(np);
        Changed?.Invoke();
        return true;
    }

    // ---------------------------------------------------------------- the to-do box

    /// <summary>The same line, drawn from left to right as the box is ticked (its resting values are the drawn ones: a copy never hides it).</summary>
    private static TextDecoration DrawnLine()
    {
        var ink = ((SolidColorBrush)Faint).Color;
        var gone = Color.FromArgb(0, ink.R, ink.G, ink.B);
        GradientStop edge = new(ink, 1), after = new(gone, 1);
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5), GradientStops = { new GradientStop(ink, 0), edge, after, new GradientStop(gone, 1) } };
        var line = new TextDecoration(TextDecorationLocation.Strikethrough, new Pen(brush, 1), 0, TextDecorationUnit.FontRecommended, TextDecorationUnit.FontRecommended);
        var draw = new DoubleAnimationUsingKeyFrames { Duration = Ms(340) };
        draw.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        draw.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(0.24)));
        draw.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), new CubicEase { EasingMode = EasingMode.EaseInOut }));
        edge.BeginAnimation(GradientStop.OffsetProperty, draw);
        after.BeginAnimation(GradientStop.OffsetProperty, draw);
        return line;
    }

    /// <summary>The box squeezes and springs back, fills (or empties) and its tick draws itself; the text fades to its new ink.</summary>
    private void Tick(Paragraph p, LineTag tag)
    {
        bool on = tag.Checked;
        if (p.Inlines.FirstInline is not InlineUIContainer { Child: Border box }) return;
        var pop = new ScaleTransform();
        box.RenderTransformOrigin = new Point(0.5, 0.5);
        box.RenderTransform = pop;
        var squeeze = new DoubleAnimationUsingKeyFrames { Duration = Ms(on ? 320 : 240) };
        squeeze.KeyFrames.Add(new EasingDoubleKeyFrame(on ? 0.78 : 0.86, KeyTime.FromPercent(0.35), Out));
        squeeze.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 }));
        pop.BeginAnimation(ScaleTransform.ScaleXProperty, squeeze);
        pop.BeginAnimation(ScaleTransform.ScaleYProperty, squeeze);
        var accent = ((SolidColorBrush)_accent).Color;
        var empty = Color.FromArgb(0, accent.R, accent.G, accent.B);
        var edge = ((SolidColorBrush)BoxEdge).Color;
        box.Background = Fade(on ? empty : accent, on ? accent : empty, 160);
        box.BorderBrush = Fade(on ? edge : accent, on ? accent : edge, 160);
        if (on && box.Child is System.Windows.Shapes.Path tick)
        {
            tick.StrokeDashArray = new DoubleCollection { 8, 8 };
            var draw = new DoubleAnimationUsingKeyFrames { Duration = Ms(320) };
            draw.KeyFrames.Add(new DiscreteDoubleKeyFrame(8, KeyTime.FromPercent(0)));
            draw.KeyFrames.Add(new DiscreteDoubleKeyFrame(8, KeyTime.FromPercent(0.25)));
            draw.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), Out));
            tick.BeginAnimation(Shape.StrokeDashOffsetProperty, draw);
        }
        if (tag.TaskInk is { } ink)
        {
            // (the brush changed in place, its resting color the new one: no document change)
            var to = ((SolidColorBrush)(on ? Faint : Ink)).Color;
            ink.Color = to;
            ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(((SolidColorBrush)(on ? Ink : Faint)).Color, to, Ms(220)) { EasingFunction = Out });
        }
    }

    private static SolidColorBrush Fade(Color from, Color to, double ms)
    {
        var b = new SolidColorBrush(to);
        b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(from, to, Ms(ms)) { EasingFunction = Out });
        return b;
    }

    // ---------------------------------------------------------------- glow (a format applied, the date, the line gone to)

    private void GlowSelection()
    {
        if (_rich == null || _rich.Selection.IsEmpty) return;
        Glow(_rich.Selection.Start, _rich.Selection.End);
    }

    /// <summary>A soft accent behind the text from <paramref name="from"/> to <paramref name="to"/>, fading out.</summary>
    private void Glow(TextPointer from, TextPointer to, Color? color = null)
    {
        _rich!.UpdateLayout();
        var boxes = Boxes(from, to);
        if (boxes.Count == 0) { var c = from.GetCharacterRect(LogicalDirection.Forward); boxes.Add(new Rect(c.Left, c.Top, 28, c.Height)); }
        Glow(boxes, color);
    }

    /// <summary>The letters' boxes from <paramref name="from"/> to <paramref name="to"/>, in the text box's own place.</summary>
    private static List<Rect> Boxes(TextPointer from, TextPointer to)
    {
        var boxes = new List<Rect>();
        int guard = 0;
        for (var p = from; p != null && p.CompareTo(to) < 0 && guard++ < 4000;)
        {
            var next = p.GetNextInsertionPosition(LogicalDirection.Forward);
            if (next == null) break;
            Rect a = p.GetCharacterRect(LogicalDirection.Forward), b = next.GetCharacterRect(LogicalDirection.Backward);
            if (Math.Abs(a.Top - b.Top) < 2 && b.Left > a.Left) boxes.Add(new Rect(a.Left, a.Top, b.Left - a.Left, a.Height));
            p = next;
        }
        return boxes;
    }

    private void GlowPlain(int start, int length)
    {
        _plain!.UpdateLayout();
        var boxes = PlainBoxes(start, length);
        if (boxes.Count == 0 && _plain.GetRectFromCharacterIndex(Math.Min(start, _plain.Text.Length)) is { IsEmpty: false } c) boxes.Add(new Rect(c.Left, c.Top, 28, c.Height));
        Glow(boxes);
    }

    private List<Rect> PlainBoxes(int start, int length)
    {
        var boxes = new List<Rect>();
        for (int i = start; i < start + length && i < _plain.Text.Length; i++)
        {
            Rect a = _plain.GetRectFromCharacterIndex(i), b = _plain.GetRectFromCharacterIndex(i, true);
            if (!a.IsEmpty && Math.Abs(a.Top - b.Top) < 2 && b.Left > a.Left) boxes.Add(new Rect(a.Left, a.Top, b.Left - a.Left, a.Height));
        }
        return boxes;
    }

    private static List<Rect> ByLine(List<Rect> boxes)
    {
        var lines = new List<Rect>();
        foreach (var r in boxes)
        {
            if (lines.Count > 0 && Math.Abs(lines[^1].Top - r.Top) < 2) lines[^1] = Rect.Union(lines[^1], r);
            else lines.Add(r);
        }
        return lines;
    }

    private void Glow(List<Rect> boxes, Color? color = null)
    {
        // letters side by side on one line are one glow
        var lines = ByLine(boxes);
        var c = color ?? ((SolidColorBrush)_accent).Color;
        foreach (var r in lines)
        {
            var glow = new Border { Width = r.Width + 4, Height = r.Height + 2, CornerRadius = new CornerRadius(4), Background = Frozen(Color.FromArgb(0x60, c.R, c.G, c.B)), IsHitTestVisible = false };
            Canvas.SetLeft(glow, r.Left - 2);
            Canvas.SetTop(glow, r.Top - 1);
            _layer.Children.Add(glow);
            var fade = new DoubleAnimationUsingKeyFrames { Duration = Ms(700) };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.15)));
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new CubicEase { EasingMode = EasingMode.EaseIn }));
            fade.Completed += (_, _) => _layer.Children.Remove(glow);
            glow.BeginAnimation(OpacityProperty, fade);
        }
    }

    // ---------------------------------------------------------------- the little box (link address, line number)

    /// <summary>
    /// A small field over the text (at <paramref name="at"/>, or at the top in the middle); Enter gives its text to
    /// <paramref name="ok"/>, Esc or clicking away closes it. It comes down 6 px as it appears.
    /// </summary>
    private TextBox? _askField;

    private void Ask(string kind, string hint, string text, double width, Point? at, Action<string> ok, string glyph = "",
        params (string Icon, string Text, string? Keys, Action Act)[] more)
    {
        CloseAsk(false);
        _askKind = kind;
        var field = _askField = new TextBox
        {
            Text = text, Width = width, Background = Clear, BorderThickness = new Thickness(0), Foreground = Ink, CaretBrush = _accent,
            SelectionBrush = _accent, FontSize = 12.5, Padding = new Thickness(0), FocusVisualStyle = null, VerticalAlignment = VerticalAlignment.Center,
        };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 3, 7, 3) };
        if (glyph.Length > 0)
        {
            var icon = new TextBlock { Text = glyph, FontSize = 12, Foreground = NotesMenu.AccentBrush, Width = 22, VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            line.Children.Add(icon);
        }
        line.Children.Add(new TextBlock { Text = hint, Foreground = NotesMenu.Faint, FontSize = 12, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(field);
        var col = new StackPanel { Children = { line } };
        if (more.Length > 0)
        {
            col.Children.Add(NotesMenu.Line());
            foreach (var m in more)
            {
                var act = m.Act;
                col.Children.Add(NotesMenu.Item(m.Icon, m.Text, m.Keys, () => { CloseAsk(true); act(); }));
            }
        }
        var ask = _ask = NotesMenu.Panel(col);
        ask.Margin = new Thickness(0);
        ask.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = ask.DesiredSize.Width, room = ActualWidth > 0 ? ActualWidth : 400;
        var place = at ?? new Point((room - w) / 2, 6);
        Canvas.SetLeft(ask, Math.Clamp(place.X, 0, Math.Max(0, room - w - 4)));
        Canvas.SetTop(ask, Math.Max(0, Math.Min(place.Y, ActualHeight - ask.DesiredSize.Height - 4)));
        _layer.Children.Add(ask);
        NotesMenu.Arrive(ask);
        field.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; string t = field.Text; CloseAsk(true); ok(t); }
            else if (e.Key == Key.Escape) { e.Handled = true; CloseAsk(true); }
        };
        field.LostKeyboardFocus += (_, _) => { if (_ask == ask) CloseAsk(false); };
        field.Focus();
        field.SelectAll();
        Dispatcher.BeginInvoke(() => { if (_ask == ask && !field.IsKeyboardFocused) { field.Focus(); field.SelectAll(); } }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void CloseAsk(bool backToText)
    {
        if (_ask is not { } ask) return;
        _ask = null;
        _askGone = _askKind;
        _askGoneAt = DateTime.UtcNow;
        var fade = new DoubleAnimation(0, Ms(120));
        fade.Completed += (_, _) => _layer.Children.Remove(ask);
        ask.IsHitTestVisible = false;
        ask.BeginAnimation(OpacityProperty, fade);
        if (backToText) Focus();
    }

#if DEBUG
    /// <summary>Tests: the little box's field, to type in it.</summary>
    internal bool TestNest(bool outdent) => Nest(outdent);
    internal void TestPaste(string text) => OnPaste(_rich!, new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText, text), false, DataFormats.UnicodeText));
    internal void TestMenu() => ShowMenu(((TextBoxBase?)_rich ?? _plain)!, atCaret: true);
    internal Popup? TestMenuPopup => _menu;
    internal void TestMenuOpen() => ShowMenu((TextBoxBase?)_rich ?? _plain!, atCaret: true);
    internal TextBox? TestAskField => _ask != null ? _askField : null;
    /// <summary>Tests: would Ctrl+click open this address (without opening it)?</summary>
    internal static bool TestOpenable(string url) => Regex.IsMatch(url.Trim(), @"^(https?|mailto):", RegexOptions.IgnoreCase) || !(url.Contains(':') || url.Contains('\\') || !url.Contains('.'));
#endif

    // ---------------------------------------------------------------- go to line, date and time

    public int LineCount => _viewLines?.Length ?? (_rich != null ? _rich.Document.Blocks.Count : _plain!.Text.AsSpan().Count('\n') + 1);

    /// <summary>Ctrl+G: the line's number in a little box at the top.</summary>
    public void AskLine()
    {
        if (Toggled("line")) return;
        int n = LineCount;
        Ask("line", Loc.F("notes.goto.hint", n), "", 54, null, glyph: "\uE8AD", ok: t =>
        {
            if (int.TryParse(t.Trim(), out int line)) GoToLine(Math.Clamp(line, 1, n));
        });
    }

    /// <summary>The caret to the start of that line; the text scrolls there smoothly and the line glows.</summary>
    public void GoToLine(int line)
    {
        if (_view != null)
        {
            _view.SelectedIndex = line - 1;
            _view.ScrollIntoView(_viewLines![line - 1]);
            _view.Focus();
            return;
        }
        if (_rich != null)
        {
            if (_rich.Document.Blocks.ElementAtOrDefault(line - 1) is not Paragraph p) return;
            _rich.Focus();
            _rich.CaretPosition = TextStart(p);
            double top = TextStart(p).GetCharacterRect(LogicalDirection.Forward).Top;
            ScrollTo(_rich, _rich.VerticalOffset + top - _rich.ViewportHeight / 3, () => { if (p.Parent != null) Glow(TextStart(p), p.ContentEnd); });
            return;
        }
        string text = _plain!.Text;
        int at = 0;
        for (int i = 1; i < line && at >= 0; i++) at = text.IndexOf('\n', at) is int k and >= 0 ? k + 1 : -1;
        if (at < 0) return;
        int end = text.IndexOf('\n', at);
        int length = (end < 0 ? text.Length : end) - at;
        if (length > 0 && text[at + length - 1] == '\r') length--;
        _plain.Focus();
        _plain.Select(at, 0);
        var r = _plain.GetRectFromCharacterIndex(at);
        if (r.IsEmpty) { _plain.ScrollToLine(_plain.GetLineIndexFromCharacterIndex(at)); GlowPlain(at, length); return; }
        ScrollTo(_plain, _plain.VerticalOffset + r.Top - _plain.ViewportHeight / 3, () => GlowPlain(at, length));
    }

    /// <summary>Scrolls smoothly (380 ms, slowing down at the end), then <paramref name="done"/>.</summary>
    private void ScrollTo(TextBoxBase box, double target, Action done)
    {
        double from = box.VerticalOffset;
        int run = ++_scrollRun; // (another place asked for meanwhile: that one)
        target = Math.Clamp(target, 0, Math.Max(0, box.ExtentHeight - box.ViewportHeight));
        if (Math.Abs(target - from) < 1) { done(); return; }
        var clock = Stopwatch.StartNew();
        double ms = 380 * TestSlow;
        EventHandler? frame = null;
        frame = (_, _) =>
        {
            if (run != _scrollRun) { CompositionTarget.Rendering -= frame; return; }
            double t = Math.Min(1, clock.ElapsedMilliseconds / ms), eased = 1 - Math.Pow(1 - t, 3);
            box.ScrollToVerticalOffset(from + (target - from) * eased);
            if (t < 1) return;
            CompositionTarget.Rendering -= frame;
            box.UpdateLayout();
            done();
        };
        CompositionTarget.Rendering += frame;
    }

    /// <summary>F5: the time and the date where the caret is (as the Windows Notepad: "22:40 17/12/2026"), glowing in.</summary>
    public void InsertDate()
    {
        var now = DateTime.Now;
        string s = now.ToString("t") + " " + now.ToString("d");
        if (_plain != null)
        {
            int at = _plain.SelectionStart;
            _plain.SelectedText = s;
            _plain.Select(at + s.Length, 0);
            GlowPlain(at, s.Length);
            return;
        }
        if (_rich == null) return;
        var docStart = _rich.Document.ContentStart;
        int offset = docStart.GetOffsetToPosition(_rich.Selection.Start);
        _rich.Selection.Text = s;
        var start = docStart.GetPositionAtOffset(offset, LogicalDirection.Forward);
        var end = start?.GetPositionAtOffset(s.Length, LogicalDirection.Backward);
        if (start == null || end == null) return;
        _rich.Selection.Select(end, end);
        Glow(start, end);
    }

    /// <summary>Line and column of the caret (from 1), and the letters picked (no line breaks).</summary>
    public (int line, int col, int picked) Where()
    {
        if (_view != null) return (Math.Max(_view.SelectedIndex, 0) + 1, 1, 0);
        if (_plain != null)
        {
            string t = _plain.Text;
            int i = Math.Min(_plain.CaretIndex, t.Length);
            var before = t.AsSpan(0, i);
            int line = before.Count('\n') + 1, start = before.LastIndexOf('\n') + 1;
            int picked = _plain.SelectionLength == 0 ? 0 : _plain.SelectedText.Count(c => c is not ('\r' or '\n'));
            return (line, i - start + 1, picked);
        }
        var caret = _rich!.CaretPosition;
        int n = 1;
        if (caret.Paragraph is { } p)
            foreach (var b in _rich.Document.Blocks) { if (b == p) break; n++; }
        int col = caret.Paragraph is { } q ? Col(q, caret) + 1 : 1;
        int sel = _rich.Selection.IsEmpty ? 0 : _rich.Selection.Text.Count(c => c is not ('\r' or '\n'));
        return (n, col, sel);
    }

    // ---------------------------------------------------------------- spelling

    private bool _spellReady;

    /// <summary>
    /// The speller turns on only once the note's entrance is over: its first look at a new text holds the screen for
    /// 40-130 ms (Windows checks every word), which made the switch's slide stutter. Then nothing moves.
    /// </summary>
    private void SpellLater()
    {
        // (a note switched away before that never turns it on, and one leaving turns it off: its words aren't checked while
        // the next one slides in)
        var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        wait.Tick += (_, _) =>
        {
            wait.Stop();
            if (Parent == null) return;
            _spellReady = true;
            UseSpell(AppSettings.Current.NotesSpell);
        };
        wait.Start();
        Loaded += (_, _) => { if (!_spellReady && Parent != null) wait.Start(); }; // (shown again after being hidden early)
        Unloaded += (_, _) =>
        {
            wait.Stop();
            if (Parent != null) return; // (only hidden, as when the island closes: still the open note)
            _spellReady = false;
            UseSpell(false);
        };
    }

    private Popup? _menu;

    /// <summary>
    /// The right-click menu: a row of icons (cut, copy, paste, select all); on a misspelled word, the speller's suggestions
    /// as pills, Ignorar and Adicionar ao dicionário. Drawn by us (Windows' menu has no room for the pills).
    /// </summary>
    private void OnMenu(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        ShowMenu((TextBoxBase)sender, atCaret: e.CursorLeft < 0);
    }

    private void ShowMenu(TextBoxBase box, bool atCaret)
    {
        var error = WrongAtCaret();
        string word = error?.Word ?? "", tag = SpellTag;
        var col = new StackPanel { MinWidth = 210 };
        var pop = _menu = new Popup { AllowsTransparency = true, StaysOpen = false, PlacementTarget = box, Placement = PlacementMode.MousePoint, HorizontalOffset = -12, VerticalOffset = -6 };
        if (atCaret)
        {
            // the menu key: under the caret
            var c = _rich?.CaretPosition.GetCharacterRect(LogicalDirection.Forward) ?? _plain!.GetRectFromCharacterIndex(_plain.CaretIndex);
            pop.Placement = PlacementMode.Relative;
            pop.HorizontalOffset = c.Left - 12;
            pop.VerticalOffset = c.Bottom;
        }
        void Close() => pop.IsOpen = false;

        var icons = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, 0, 2) };
        foreach (var (glyph, command) in new[] { ("\uE8C6", ApplicationCommands.Cut), ("\uE8C8", ApplicationCommands.Copy), ("\uE77F", ApplicationCommands.Paste), ("\uE8B3", ApplicationCommands.SelectAll) })
        {
            bool can = command.CanExecute(null, box);
            var g = new TextBlock { Text = glyph, FontSize = 14, Foreground = NotesMenu.Ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            var back = new SolidColorBrush(Colors.Transparent);
            var key = new Border { Height = 34, Margin = new Thickness(2, 0, 2, 0), CornerRadius = new CornerRadius(9), Background = back, Child = g, Opacity = can ? 1 : 0.35, Cursor = can ? Cursors.Hand : null };
            key.SetValue(ToolTipService.IsEnabledProperty, false);
            if (can)
            {
                key.MouseEnter += (_, _) => back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x20, 255, 255, 255), TimeSpan.FromMilliseconds(110)));
                key.MouseLeave += (_, _) => back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Colors.Transparent, TimeSpan.FromMilliseconds(160)));
                var cmd = command;
                key.MouseLeftButtonUp += (_, a) => { a.Handled = true; Close(); box.Focus(); cmd.Execute(null, box); };
            }
            icons.Children.Add(key);
        }
        col.Children.Add(icons);
        if (error != null)
        {
            col.Children.Add(new Border { Height = 1, Margin = new Thickness(2, 4, 2, 4), Background = Frozen(Color.FromArgb(0x1A, 255, 255, 255)) });
            var suggestions = Spelling.Suggest(word, tag);
            col.Children.Add(new TextBlock { Text = Loc.T(suggestions.Count > 0 ? "notes.spell.meant" : "notes.spell.none"), FontSize = 10.5, Foreground = NotesMenu.Faint, Margin = new Thickness(10, 4, 10, 4) });
            var pills = new WrapPanel { Margin = new Thickness(6, 0, 6, 4), MaxWidth = 260 };
            var c = ((SolidColorBrush)_accent).Color;
            foreach (string s in suggestions)
            {
                var back = new SolidColorBrush(Color.FromArgb(0x22, c.R, c.G, c.B));
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(20), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 5, 5), Background = back, Cursor = Cursors.Hand,
                    Child = new TextBlock { Text = s, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = NotesMenu.Pink },
                };
                pill.MouseEnter += (_, _) => back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x44, c.R, c.G, c.B), TimeSpan.FromMilliseconds(110)));
                pill.MouseLeave += (_, _) => back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x22, c.R, c.G, c.B), TimeSpan.FromMilliseconds(160)));
                string fix = s;
                pill.MouseLeftButtonUp += (_, a) => { a.Handled = true; Close(); Correct(error, fix); };
                pills.Children.Add(pill);
            }
            if (pills.Children.Count > 0) col.Children.Add(pills);
            col.Children.Add(NotesMenu.Item("\uE711", Loc.T("notes.spell.ignore"), null, async () => { Close(); await Spelling.Ignore(word, tag); SpellNow(); }, tint: false));
            col.Children.Add(NotesMenu.Item("\uE710", Loc.T("notes.spell.add"), null, async () => { Close(); await Spelling.Add(word, tag); SpellNow(); }, tint: false));
        }
        var panel = NotesMenu.Panel(col, plain: true);
        pop.Child = panel;
        NotesMenu.Open(pop, from: 0.94, drop: 0);
    }

    // ---------------------------------------------------------------- the note's language

    private bool _english = Loc.Language == "en";
    private System.Windows.Threading.DispatcherTimer? _langTimer;

    private static readonly HashSet<string> WordsEn = new(StringComparer.Ordinal)
    {
        "the", "and", "is", "are", "was", "were", "to", "of", "you", "it", "that", "this", "with", "for", "not", "i", "my", "have",
        "has", "be", "on", "in", "at", "what", "if", "or", "but", "we", "they", "he", "she", "will", "can", "just", "do", "don't",
        "it's", "i'm", "your", "from", "about", "there", "would", "should", "get", "need",
    };
    private static readonly HashSet<string> WordsPt = new(StringComparer.Ordinal)
    {
        "de", "que", "não", "é", "o", "os", "as", "um", "uma", "para", "pra", "com", "em", "do", "da", "dos", "das", "no", "na",
        "mas", "se", "por", "eu", "você", "isso", "está", "tá", "muito", "mais", "também", "quando", "ele", "ela", "nós",
        "seu", "sua", "meu", "minha", "foi", "ser", "ter", "tem", "como", "já", "só", "ao", "aos", "nao", "voce",
    };

    /// <summary>
    /// Is this text English? By the small words both languages use most ("the", "and" / "de", "que"); null when there are
    /// too few of them to tell (a list of names, a short note): the language stays as it was.
    /// </summary>
    internal static bool? LooksEnglish(string text)
    {
        int en = 0, pt = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text.Length > 4000 ? text[..4000] : text, @"[\p{L}']+"))
        {
            string w = m.Value.ToLowerInvariant();
            if (WordsEn.Contains(w)) en++;
            else if (WordsPt.Contains(w)) pt++;
        }
        return en + pt < 3 ? null : en > pt;
    }

    /// <summary>
    /// The speller (and the common typos fixed) in the note's language: a note written in English isn't all red. Decided
    /// for the whole note; a mixed one goes by what it has most of.
    /// </summary>
    private void FollowLanguage(string text)
    {
        if (LooksEnglish(text) is not { } english || english == _english && ((TextBoxBase?)_rich ?? _plain)?.Language.IetfLanguageTag.Equals(english ? "en-US" : "pt-BR", StringComparison.OrdinalIgnoreCase) == true) return;
        _english = english;
        if (((TextBoxBase?)_rich ?? _plain) is { } box) box.Language = System.Windows.Markup.XmlLanguage.GetLanguage(english ? "en-US" : "pt-BR");
        if (_spellOn) SpellNow();
    }

    /// <summary>After typing stops for a moment: the language looked at again (the speller checks the whole note anew when it changes).</summary>
    private void LanguageLater()
    {
        if (_langTimer == null)
        {
            _langTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _langTimer.Tick += (_, _) => { _langTimer.Stop(); FollowLanguage(Text); };
        }
        _langTimer.Stop();
        _langTimer.Start();
    }

    internal bool TestEnglish => _english;

    // ---------------------------------------------------------------- common typos

    private static readonly Dictionary<string, string> FixesPt = new()
    {
        ["voce"] = "você", ["voces"] = "vocês", ["nao"] = "não", ["entao"] = "então", ["tambem"] = "também", ["ate"] = "até",
        ["so"] = "só", ["ja"] = "já", ["alem"] = "além", ["atraves"] = "através", ["porem"] = "porém", ["ninguem"] = "ninguém",
        ["alguem"] = "alguém", ["agua"] = "água", ["mae"] = "mãe", ["pao"] = "pão", ["eh"] = "é",
    };
    private static readonly Dictionary<string, string> FixesEn = new()
    {
        ["teh"] = "the", ["dont"] = "don't", ["doesnt"] = "doesn't", ["didnt"] = "didn't", ["isnt"] = "isn't", ["cant"] = "can't",
        ["wouldnt"] = "wouldn't", ["couldnt"] = "couldn't", ["shouldnt"] = "shouldn't", ["im"] = "I'm", ["ive"] = "I've", ["thats"] = "that's",
    };

    /// <summary>What ends a word for the fixes (and a space, for the Markdown shortcut too).</summary>
    private static bool IsFixMark(char c) => char.IsWhiteSpace(c) || ".,;:!?)".Contains(c);

    /// <summary>
    /// A space or a mark typed after a common typo ("voce"): the word fixed first ("você"). Ctrl+Z puts it back.
    /// <paramref name="at"/>: where the mark already is (Windows' typing help puts it in without a text-input event).
    /// </summary>
    private void AutoFix(string typed, int? at = null)
    {
        if (!AppSettings.Current.NotesAutocorrect || typed.Length != 1 || !IsFixMark(typed[0])) return;
        var fixes = _english ? FixesEn : FixesPt;
        string? Fix(string before, out string word)
        {
            int k = before.Length;
            while (k > 0 && char.IsLetter(before[k - 1])) k--;
            word = before[k..];
            if (word.Length == 0 || k > 0 && (char.IsLetterOrDigit(before[k - 1]) || before[k - 1] is '\'' or '-' or '_' or '/' or '@')) return null;
            string low = word.ToLowerInvariant();
            if (!fixes.TryGetValue(low, out var fix) || fix == low) return null;
            if (word == low) return fix;
            return word == char.ToUpperInvariant(low[0]) + low[1..] ? char.ToUpperInvariant(fix[0]) + fix[1..] : null;
        }
        if (_plain != null)
        {
            if (_plain.SelectionLength > 0) return;
            int i = at ?? _plain.CaretIndex, keep = _plain.CaretIndex;
            if (i > _plain.Text.Length || Fix(_plain.Text[..i], out var w) is not { } f) return;
            _plain.Select(i - w.Length, w.Length);
            _plain.SelectedText = f;
            _plain.Select(at == null ? i - w.Length + f.Length : keep + f.Length - w.Length, 0);
            return;
        }
        if (_rich == null || !_rich.Selection.IsEmpty) return;
        var docStart = _rich.Document.ContentStart;
        var caret = at is { } o ? docStart.GetPositionAtOffset(o) : _rich.CaretPosition;
        if (caret == null || Fix(caret.GetTextInRun(LogicalDirection.Backward), out var word) is not { } fix) return;
        var from = caret.GetPositionAtOffset(-word.Length);
        if (from == null) return;
        int offset = docStart.GetOffsetToPosition(from);
        new TextRange(from, caret).Text = fix;
        if (docStart.GetPositionAtOffset(offset + fix.Length + (at == null ? 0 : 1)) is { } after) _rich.CaretPosition = after;
    }
}
