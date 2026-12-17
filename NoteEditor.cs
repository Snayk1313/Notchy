using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Notchy;

/// <summary>
/// Notchy Notas' editor, the same in the island's tab and in the window. A .md note is shown formatted (titles, lists,
/// to-do boxes, bold, italic) and written back as Markdown line by line (<see cref="MarkdownLite"/>); a .txt is plain
/// text. Pasting always brings plain text.
/// </summary>
public sealed class NoteEditor : Border
{
    private sealed class LineTag
    {
        public LineKind Kind;
        public bool Checked;
        public string Indent = "";
        public char Marker = '-';
        public char Tick = 'x';
        public bool Dim;
    }

    private static readonly Brush Ink = Frozen(Color.FromArgb(0xE6, 255, 255, 255));
    private static readonly Brush Soft = Frozen(Color.FromArgb(0xB3, 255, 255, 255));
    private static readonly Brush Faint = Frozen(Color.FromArgb(0x78, 255, 255, 255));
    private static readonly Brush BoxEdge = Frozen(Color.FromArgb(0x66, 255, 255, 255));
    private static readonly Brush Clear = Frozen(Colors.Transparent);
    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private readonly RichTextBox? _rich;
    private readonly TextBox? _plain;
    private readonly Brush _accent;
    private bool _building;

    public bool Markdown => _rich != null;
    public double BaseSize { get; }

    /// <summary>The text changed (typed, a box ticked, a format applied); not raised while <see cref="Text"/> is set.</summary>
    public event Action? Changed;

    public NoteEditor(bool markdown, Color accent, double fontSize = 13)
    {
        BaseSize = fontSize;
        _accent = Frozen(accent);
        var caret = Frozen(accent);
        var selection = Frozen(Color.FromArgb(0x55, accent.R, accent.G, accent.B));
        if (markdown)
        {
            _rich = new RichTextBox
            {
                Background = Clear, BorderThickness = new Thickness(0), Foreground = Ink, CaretBrush = caret,
                SelectionBrush = selection, FontSize = fontSize, AcceptsTab = true, IsDocumentEnabled = true,
                Padding = new Thickness(0), SpellCheck = { IsEnabled = false }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            _rich.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            _rich.Document = NewDocument();
            _rich.TextChanged += (_, _) => { if (!_building) Changed?.Invoke(); };
            _rich.PreviewKeyDown += OnRichKey;
            DataObject.AddPastingHandler(_rich, OnPaste);
            Child = _rich;
        }
        else
        {
            _plain = new TextBox
            {
                Background = Clear, BorderThickness = new Thickness(0), Foreground = Ink, CaretBrush = caret,
                SelectionBrush = selection, FontSize = fontSize, AcceptsReturn = true, AcceptsTab = true,
                TextWrapping = TextWrapping.Wrap, Padding = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            _plain.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            _plain.TextChanged += (_, _) => { if (!_building) Changed?.Invoke(); };
            Child = _plain;
        }
    }

    public new void Focus() => ((UIElement?)_rich ?? _plain)?.Focus();

    /// <summary>The note's text, with "\n" line breaks.</summary>
    public string Text
    {
        get => _rich != null
            ? string.Join("\n", _rich.Document.Blocks.OfType<Paragraph>().Select(p => MarkdownLite.Emit(Read(p))))
            : _plain!.Text.Replace("\r\n", "\n");
        set
        {
            _building = true;
            try
            {
                if (_rich != null)
                {
                    var doc = NewDocument();
                    foreach (var l in MarkdownLite.ParseDoc(value)) doc.Blocks.Add(Build(l));
                    _rich.Document = doc;
                }
                else _plain!.Text = value;
            }
            finally { _building = false; }
        }
    }

    private FlowDocument NewDocument() => new()
    {
        PagePadding = new Thickness(0), FontSize = BaseSize, Foreground = Ink,
        // (a paragraph's own margin would put a gap after every line: lines here are file lines)
        Resources = { [typeof(Paragraph)] = new Style(typeof(Paragraph)) { Setters = { new Setter(Block.MarginProperty, new Thickness(0, 1, 0, 1)) } } },
    };

    // ---------------------------------------------------------------- lines <-> paragraphs

    private Paragraph Build(MdLine l)
    {
        var p = new Paragraph();
        var tag = new LineTag { Kind = l.Kind, Checked = l.Checked, Indent = l.Indent, Marker = l.Marker, Tick = l.Tick, Dim = l.Dim };
        p.Tag = tag;
        if (l.Kind == LineKind.Raw) p.Inlines.Add(new Run(l.RawText));
        else
            foreach (var s in l.Spans)
            {
                var r = new Run(s.Text);
                if (s.Bold) r.FontWeight = FontWeights.Bold;
                if (s.Italic) r.FontStyle = FontStyles.Italic;
                p.Inlines.Add(r);
            }
        Restyle(p, tag);
        return p;
    }

    /// <summary>A paragraph back to a line. A list line whose mark was erased (Backspace at its start) is plain text now.</summary>
    private static MdLine Read(Paragraph p)
    {
        var tag = p.Tag as LineTag ?? new LineTag();
        var spans = new List<MdSpan>();
        foreach (var i in p.Inlines) Collect(i, false, false, spans);
        bool marked = p.Inlines.FirstInline is InlineUIContainer { Child: FrameworkElement { Name: "mark" } };
        var kind = tag.Kind;
        if ((kind is LineKind.Check or LineKind.Bullet) && !marked) kind = LineKind.Text;
        if (kind == LineKind.Raw) return MarkdownLite.RawLine(string.Concat(spans.Select(s => s.Text)), tag.Dim);
        if (kind == LineKind.Text && tag.Indent.Length > 0 && (tag.Kind is LineKind.Check or LineKind.Bullet)) spans.Insert(0, new MdSpan(tag.Indent, false, false));
        return new MdLine { Kind = kind, Checked = tag.Checked, Indent = tag.Indent, Marker = tag.Marker, Tick = tag.Tick, Spans = spans };
    }

    private static void Collect(Inline i, bool bold, bool italic, List<MdSpan> into)
    {
        if (i.ReadLocalValue(TextElement.FontWeightProperty) is FontWeight w) bold = w.ToOpenTypeWeight() >= 600;
        if (i.ReadLocalValue(TextElement.FontStyleProperty) is FontStyle f) italic = f == FontStyles.Italic;
        switch (i)
        {
            case Run r: into.Add(new MdSpan(r.Text, bold, italic)); break;
            case LineBreak: into.Add(new MdSpan("\n", false, false)); break;
            case Span s: foreach (var c in s.Inlines) Collect(c, bold, italic, into); break;
        }
    }

    /// <summary>The look of a line from its kind; puts the list mark / to-do box in front when it's missing.</summary>
    private void Restyle(Paragraph p, LineTag tag)
    {
        p.Tag = tag;
        p.ClearValue(TextElement.FontSizeProperty);
        p.ClearValue(TextElement.FontWeightProperty);
        p.ClearValue(Block.MarginProperty);
        p.Foreground = tag.Dim ? Faint : Ink;
        switch (tag.Kind)
        {
            case LineKind.H1: p.FontSize = BaseSize + 7; p.FontWeight = FontWeights.Bold; p.Margin = new Thickness(0, 6, 0, 2); break;
            case LineKind.H2: p.FontSize = BaseSize + 3; p.FontWeight = FontWeights.Bold; p.Margin = new Thickness(0, 5, 0, 2); break;
            case LineKind.H3: p.FontSize = BaseSize + 1; p.FontWeight = FontWeights.SemiBold; p.Margin = new Thickness(0, 4, 0, 1); break;
        }
        bool list = tag.Kind is LineKind.Check or LineKind.Bullet;
        if (list)
        {
            double indent = tag.Indent.Sum(c => c == '\t' ? 4 : 1) * 5;
            p.Margin = new Thickness(indent, 2, 0, 2);
            if (tag.Kind == LineKind.Check && tag.Checked) p.Foreground = Faint;
        }
        if (p.Inlines.FirstInline is InlineUIContainer { Child: FrameworkElement { Name: "mark" } } old) p.Inlines.Remove(old);
        // done to-dos: the text struck through, not the box (a paragraph's line would run across the box and its gap too)
        bool strike = tag.Kind == LineKind.Check && tag.Checked;
        foreach (var i in p.Inlines.ToList())
            if (i is not InlineUIContainer) i.TextDecorations = strike ? TextDecorations.Strikethrough : null;
        if (list)
        {
            var mark = new InlineUIContainer(tag.Kind == LineKind.Check ? CheckBox(p, tag) : Dot()) { BaselineAlignment = BaselineAlignment.Center };
            if (p.Inlines.FirstInline is { } first) p.Inlines.InsertBefore(first, mark); else p.Inlines.Add(mark);
        }
    }

    private FrameworkElement Dot() => new TextBlock
    {
        Name = "mark", Text = "•", Foreground = _accent, FontSize = BaseSize + 2, Width = BaseSize + 6,
        Margin = new Thickness(0, 0, 0, 1), TextAlignment = TextAlignment.Center,
    };

    private FrameworkElement CheckBox(Paragraph p, LineTag tag)
    {
        double s = BaseSize + 1;
        var box = new Border
        {
            Name = "mark", Width = s, Height = s, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 8, 0),
            BorderThickness = new Thickness(1.5), BorderBrush = tag.Checked ? _accent : BoxEdge,
            Background = tag.Checked ? _accent : Clear, Cursor = Cursors.Hand,
        };
        if (tag.Checked)
            box.Child = new Path
            {
                Data = Geometry.Parse("M 2.6,6.6 L 5.2,9 L 10.2,3.6"), Stroke = new SolidColorBrush(Color.FromRgb(0x14, 0x0E, 0x1E)),
                StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.Uniform, Margin = new Thickness(1.5),
            };
        box.MouseLeftButtonDown += (_, e) => { ToggleCheck(p); e.Handled = true; };
        return box;
    }

    // ---------------------------------------------------------------- what the user does

    internal RichTextBox? Rich => _rich;

    internal IEnumerable<Paragraph> Lines => _rich?.Document.Blocks.OfType<Paragraph>() ?? Enumerable.Empty<Paragraph>();

    /// <summary>Ticks or unticks a to-do line.</summary>
    internal void ToggleCheck(Paragraph p)
    {
        if (p.Tag is not LineTag { Kind: LineKind.Check } tag) return;
        tag.Checked = !tag.Checked;
        Restyle(p, tag);
        Changed?.Invoke();
    }

    public void ToggleBold() { if (_rich != null) EditingCommands.ToggleBold.Execute(null, _rich); }
    public void ToggleItalic() { if (_rich != null) EditingCommands.ToggleItalic.Execute(null, _rich); }

    /// <summary>
    /// The selected lines become <paramref name="kind"/> (title, list, to-do); when they all already are, back to text.
    /// </summary>
    public void SetKind(LineKind kind)
    {
        if (_rich == null) return;
        var sel = _rich.Selection;
        var lines = Lines.Where(p => p.ContentEnd.CompareTo(sel.Start) >= 0 && p.ContentStart.CompareTo(sel.End) <= 0).ToList();
        if (lines.Count == 0) return;
        bool all = lines.All(p => Read(p).Kind == kind);
        Paragraph? last = null;
        foreach (var p in lines)
        {
            var l = Read(p);
            if (l.Kind == LineKind.Raw) l = MarkdownLite.Parse(l.RawText) is { Kind: not LineKind.Raw } re ? re : new MdLine { Spans = { new MdSpan(l.RawText, false, false) } };
            l.Kind = all ? LineKind.Text : kind;
            if (kind != LineKind.Check) l.Checked = false;
            var np = Build(l);
            _rich.Document.Blocks.InsertBefore(p, np);
            _rich.Document.Blocks.Remove(p);
            last = np;
        }
        if (last != null) _rich.CaretPosition = last.ContentEnd;
        Changed?.Invoke();
    }

    private void OnRichKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            BreakLine();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Enter: a new line that continues the list (a new empty to-do after a to-do); Enter on an empty item ends the list.
    /// A title is followed by text.
    /// </summary>
    internal void BreakLine()
    {
        if (_rich == null) return;
        if (!_rich.Selection.IsEmpty) _rich.Selection.Text = "";
        var p = _rich.CaretPosition.Paragraph;
        var tag = p?.Tag as LineTag;
        if (p != null && tag?.Kind is LineKind.Check or LineKind.Bullet && Read(p) is { Kind: LineKind.Check or LineKind.Bullet } item && MarkdownLite.EmitSpans(item.Spans).Length == 0)
        {
            Restyle(p, new LineTag()); // (the empty item stops being one: the list ends here)
            Changed?.Invoke();
            return;
        }
        var at = _rich.CaretPosition.InsertParagraphBreak();
        var np = at.Paragraph;
        if (np == null) return;
        var next = tag?.Kind is LineKind.Check or LineKind.Bullet
            ? new LineTag { Kind = tag.Kind, Indent = tag.Indent, Marker = tag.Marker }
            : new LineTag();
        Restyle(np, next);
        _rich.CaretPosition = np.Inlines.FirstInline is InlineUIContainer mark ? mark.ElementEnd : np.ContentStart;
        Changed?.Invoke();
    }

    private static void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (e.SourceDataObject.GetData(DataFormats.UnicodeText) is string text)
            e.DataObject = new DataObject(DataFormats.UnicodeText, text);
        else e.CancelCommand();
    }
}
