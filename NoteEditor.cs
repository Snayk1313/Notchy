using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Notchy;

/// <summary>
/// Notchy Notas' editor, the same in the island's tab and in the window. A .md note is shown formatted (titles, lists,
/// to-do boxes, bold, italic) and written back as Markdown line by line (<see cref="MarkdownLite"/>); a .txt is plain
/// text. Pasting always brings plain text.
/// </summary>
public sealed partial class NoteEditor : Border
{
    private sealed class LineTag
    {
        public LineKind Kind;
        public bool Checked;
        public string Indent = "";
        public char Marker = '-';
        public char Tick = 'x';
        public int Number = 1;
        public bool Dim;
        /// <summary>A to-do's own ink and its line through the text: changed in place when ticked (nothing for Ctrl+Z to undo halfway).</summary>
        public SolidColorBrush? TaskInk;
        public TextDecorationCollection? TaskLine;
    }

    private static readonly Brush Ink = Frozen(Color.FromArgb(0xE6, 255, 255, 255));
    private static readonly Brush Soft = Frozen(Color.FromArgb(0xB3, 255, 255, 255));
    private static readonly Brush Faint = Frozen(Color.FromArgb(0x78, 255, 255, 255));
    private static readonly Brush BoxEdge = Frozen(Color.FromArgb(0x66, 255, 255, 255));
    private static readonly Brush Clear = Frozen(Colors.Transparent);
    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private readonly RichTextBox? _rich;
    private readonly TextBox? _plain;
    /// <summary>A big text (a log...): read in a list that draws only the lines on screen (a TextBox lays out all of them first: 6 s for 6 MB).</summary>
    private readonly ListBox? _view;
    private readonly string? _viewText;
    private readonly ViewLine[]? _viewLines;
    private sealed record ViewLine(int N, string T);
    private readonly Brush _accent;
    private bool _building;

    public bool Markdown => _rich != null;
    /// <summary>Worth keeping to go back to (<see cref="NoteMemory"/>): not the viewer of a big text.</summary>
    public bool CanReturn => _view == null;
    public double BaseSize { get; }

    /// <summary>The text changed (typed, a box ticked, a format applied); not raised while <see cref="Text"/> is set.</summary>
    public event Action? Changed;

    /// <summary>
    /// A big text, only to read: lines drawn as they scroll into view; select lines (Shift/Ctrl + click), Ctrl+C copies
    /// them, find goes line by line. shortcut: no selecting part of a line here; a real big-file editor if that's missed.
    /// </summary>
    public static NoteEditor Viewer(string text, Color accent, double fontSize) => new(text, accent, fontSize);

    private NoteEditor(string text, Color accent, double fontSize)
    {
        BaseSize = fontSize;
        _accent = Frozen(accent);
        _viewText = text;
        _viewLines = text.Split('\n').Select((t, i) => new ViewLine(i, t)).ToArray();
        var picked = Frozen(Color.FromArgb(0x55, accent.R, accent.G, accent.B));
        // each line: a plain text, a soft accent behind the picked ones (not the ListBox's own blue)
        var back = new FrameworkElementFactory(typeof(Border), "back");
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        back.AppendChild(content);
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = back };
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, picked, "back"));
        template.Triggers.Add(selected);
        var item = new Style(typeof(ListBoxItem));
        item.Setters.Add(new Setter(Control.TemplateProperty, template));
        item.Setters.Add(new Setter(FocusVisualStyleProperty, null));
        var line = new FrameworkElementFactory(typeof(TextBlock));
        line.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(ViewLine.T)));
        line.SetValue(TextBlock.ForegroundProperty, Ink);
        line.SetValue(TextBlock.FontSizeProperty, fontSize);
        line.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        _view = new ListBox
        {
            Background = Clear, BorderThickness = new Thickness(0), Padding = new Thickness(2, 0, 0, 0), ItemsSource = _viewLines,
            SelectionMode = SelectionMode.Extended, ItemContainerStyle = item, ItemTemplate = new DataTemplate { VisualTree = line },
            FocusVisualStyle = null,
        };
        VirtualizingPanel.SetIsVirtualizing(_view, true);
        VirtualizingPanel.SetVirtualizationMode(_view, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(_view, ScrollUnit.Pixel); // (line by line, the wheel couldn't glide)
        ScrollViewer.SetHorizontalScrollBarVisibility(_view, ScrollBarVisibility.Auto);
        ScrollPolish.Glow(_view);
        _view.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => { if (SelectedText.Length > 0) Clipboard.SetText(SelectedText); }));
        _view.SelectionChanged += (_, _) => CaretMoved?.Invoke();
        PreviewKeyDown += OnTextKey;
        Child = new Grid { Children = { _view, _layer } };
    }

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
                Padding = new Thickness(0, 0, BarRoom, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                IsInactiveSelectionHighlightEnabled = true, // (Ctrl+K: the words that become the link stay marked while the address is typed)
            };
            _rich.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            _rich.Document = NewDocument();
            _rich.TextChanged += (_, _) => { if (!_building) { _ticks.Clear(); Changed?.Invoke(); LanguageLater(); } RedrawMarks(); };
            _rich.PreviewKeyDown += OnPictureKey; // (first: what it handles isn't an edit of the text)
            _rich.PreviewKeyDown += BeforeEdit; // (before OnRichKey: it handles Enter)
            _rich.PreviewKeyDown += OnRichKey;
            _rich.PreviewTextInput += (_, e) =>
            {
                _inputSeen = true;
                LeavePicture();
                if (e.Text == " " && Shortcut()) { e.Handled = true; _inputSeen = false; return; }
                AutoFix(e.Text);
                _typed = e.Text.Length == 1 && !char.IsControl(e.Text[0]);
                if (_typed && _rich.Selection.IsEmpty) Remember(1);
                _typeAt = _rich.Document.ContentStart.GetOffsetToPosition(_rich.Selection.Start);
            };
            _rich.TextChanged += (_, e) =>
            {
                // a space or a mark that came in without a text-input event (Windows' typing help): the Markdown shortcut and the fixes still apply
                bool seen = _inputSeen;
                _inputSeen = false;
                if (!_building && !seen && e.Changes.Count == 1 && e.Changes.First() is { AddedLength: 1, RemovedLength: 0 } added
                    && _rich.Document.ContentStart.GetPositionAtOffset(added.Offset)?.GetTextInRun(LogicalDirection.Forward) is [var c, ..] && IsFixMark(c))
                    Dispatcher.BeginInvoke(() => { if (c != ' ' || !Shortcut(spaceIn: true)) AutoFix(c.ToString(), added.Offset); }, System.Windows.Threading.DispatcherPriority.Input);
                if (_typed) { _typed = false; Rise(); }
                AfterEdit();
                if (!_building && _rich.CaretPosition.Paragraph is { } here && (here.Tag is LineTag { Kind: LineKind.Numbered } || here.NextBlock?.Tag is LineTag { Kind: LineKind.Numbered }))
                    Renumber(here);
            };
            DataObject.AddPastingHandler(_rich, OnPaste);
            _rich.PreviewMouseLeftButtonDown += OpenLink;
            CommandManager.AddPreviewCanExecuteHandler(_rich, (_, e) =>
            {
                if (e.Command == ApplicationCommands.Undo && _ticks.Count > 0) { e.CanExecute = true; e.Handled = true; }
            });
            CommandManager.AddPreviewExecutedHandler(_rich, (_, e) =>
            {
                if (e.Command != ApplicationCommands.Undo || _ticks.Count == 0) return;
                e.Handled = true;
                var p = _ticks.Pop();
                if (p.Parent != null) ToggleCheck(p, undoing: true);
            });
            _rich.SelectionChanged += (_, _) => CaretMoved?.Invoke();
            Child = new Grid { Children = { _rich, (Caret = new NoteCaret(_rich, caret)), _layer } };
            InitPictures();
        }
        else
        {
            _plain = new TextBox
            {
                Background = Clear, BorderThickness = new Thickness(0), Foreground = Ink, CaretBrush = caret,
                SelectionBrush = selection, FontSize = fontSize, AcceptsReturn = true, AcceptsTab = true,
                TextWrapping = TextWrapping.Wrap, Padding = new Thickness(0, 0, BarRoom, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            _plain.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            _plain.TextChanged += (_, e) =>
            {
                bool seen = _inputSeen;
                _inputSeen = false;
                if (!_building && !seen && e.Changes.Count == 1 && e.Changes.First() is { AddedLength: 1, RemovedLength: 0 } added
                    && added.Offset < _plain.Text.Length && _plain.Text[added.Offset] is var c && IsFixMark(c))
                    Dispatcher.BeginInvoke(() => AutoFix(c.ToString(), added.Offset), System.Windows.Threading.DispatcherPriority.Input);
                if (!_building) { Changed?.Invoke(); LanguageLater(); }
                RedrawMarks();
            };
            _plain.PreviewTextInput += (_, e) => { _inputSeen = true; AutoFix(e.Text); };
            _plain.SelectionChanged += (_, _) => CaretMoved?.Invoke();
            Child = new Grid { Children = { _plain, (Caret = new NoteCaret(_plain, caret)), _layer } };
            InitPlainPictures();
        }
        var box = (System.Windows.Controls.Primitives.TextBoxBase?)_rich ?? _plain!;
        box.Language = System.Windows.Markup.XmlLanguage.GetLanguage(Loc.Language == "en" ? "en-US" : "pt-BR");
        ScrollPolish.Glow(box);
        TypingSound.Attach(box);
        box.ContextMenu = new ContextMenu();
        box.ContextMenuOpening += OnMenu;
        SpellLater();
        PreviewKeyDown += OnTextKey;
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => { if (_markQuery.Length > 0) DrawMarks(); }));
    }

    /// <summary>Kept free at the text's right for the scroll bar, shown or not.</summary>
    private const double BarRoom = 10;

#if DEBUG
    internal Control TestBox => (Control?)_rich ?? (Control?)_plain ?? _view!;
#endif

    private bool _typed, _inputSeen;
    internal NoteCaret? Caret { get; private set; }

    /// <summary>
    /// The letter just typed rises 2 px into place while it appears (90 ms), drawn as a text effect on its own run:
    /// the document's text stays the same, and the effect goes away when it's done.
    /// </summary>
    private int _typeAt;

    private void Rise()
    {
        // where the letter went in: the caret's place before it (the caret may not have moved yet), first text from there
        var start = _rich!.Document.ContentStart.GetPositionAtOffset(_typeAt);
        while (start != null && start.GetPointerContext(LogicalDirection.Forward) is TextPointerContext.ElementStart or TextPointerContext.ElementEnd)
            start = start.GetNextContextPosition(LogicalDirection.Forward);
        if (start?.Parent is not Run run || start.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) return;
        Animate(run, start, 1, 0, 2, fade: true, 70);
    }

    /// <summary>What's selected, as plain text (the window's find box starts with it).</summary>
    public string SelectedText => _view != null
        ? string.Join("\n", _view.SelectedItems.Cast<ViewLine>().OrderBy(l => l.N).Select(l => l.T))
        : _rich?.Selection.Text ?? _plain?.SelectedText ?? "";

    /// <summary>Read-only (a file too big, or one Windows won't let us write): it can still be read, selected and copied.</summary>
    public bool ReadOnly
    {
        set { if (_rich != null) _rich.IsReadOnly = value; if (_plain != null) _plain.IsReadOnly = value; }
    }

    /// <summary>A .txt's long lines wrap (on) or scroll sideways (off), as in the Windows Notepad. Notes always wrap.</summary>
    public bool Wrap
    {
        set
        {
            if (_plain == null) return;
            _plain.TextWrapping = value ? TextWrapping.Wrap : TextWrapping.NoWrap;
            _plain.HorizontalScrollBarVisibility = value ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        }
    }

    /// <summary>The keyboard on the text, at its end (the shortcut opens the note to go on writing).</summary>
    public void FocusEnd()
    {
        if (_view != null) { _view.Focus(); return; }
        if (_rich != null) { _rich.Focus(); _rich.CaretPosition = _rich.Document.ContentEnd; _rich.ScrollToEnd(); }
        else if (_plain != null) { _plain.Focus(); _plain.CaretIndex = _plain.Text.Length; _plain.ScrollToEnd(); }
    }

    public new void Focus() => ((UIElement?)_rich ?? (UIElement?)_plain ?? _view)?.Focus();

    /// <summary>The note's text, with "\n" line breaks.</summary>
    public string Text
    {
        get => _viewText ?? (_rich != null
            ? string.Join("\n", _rich.Document.Blocks.OfType<Paragraph>().SelectMany(ReadAll).Select(MarkdownLite.Emit))
            : _plain!.Text.Replace("\r\n", "\n"));
        set
        {
            if (_view != null) return; // (a viewer shows the text it was made with)
            _building = true;
            try
            {
                if (_rich != null)
                {
                    var doc = NewDocument();
                    foreach (var l in MarkdownLite.ParseDoc(value)) doc.Blocks.Add(Build(l));
                    _rich.Document = doc;
                }
                else
                {
                    _plain!.Text = value;
                    UseSpell(AppSettings.Current.NotesSpell);
                }
            }
            finally { _building = false; }
            FollowLanguage(value);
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
        var tag = new LineTag { Kind = l.Kind, Checked = l.Checked, Indent = l.Indent, Marker = l.Marker, Tick = l.Tick, Number = l.Number, Dim = l.Dim };
        p.Tag = tag;
        if (l.Kind == LineKind.Raw) p.Inlines.Add(new Run(l.RawText));
        else if (l.Kind == LineKind.Image)
            p.Inlines.Add(BuildPictures(l));
        else
        {
            Hyperlink? link = null;
            foreach (var s in l.Spans)
            {
                var r = new Run(s.Text);
                if (s.Bold) r.FontWeight = FontWeights.Bold;
                if (s.Italic) r.FontStyle = FontStyles.Italic;
                if (s.Strike) r.TextDecorations = TextDecorations.Strikethrough;
                if (s.Url == null) { link = null; p.Inlines.Add(r); continue; }
                if (link?.Tag as string != s.Url) p.Inlines.Add(link = Link(s.Url));
                link.Inlines.Add(r);
            }
        }
        Restyle(p, tag);
        return p;
    }

    /// <summary>A paragraph back to a line. A list line whose mark was erased (Backspace at its start) is plain text now.</summary>
    private static MdLine Read(Paragraph p)
    {
        var tag = p.Tag as LineTag ?? new LineTag();
        var spans = new List<MdSpan>();
        foreach (var i in p.Inlines) Collect(i, new MdSpan("", false, false), spans);
        var kind = tag.Kind;
        if (kind == LineKind.Image || MarkdownLite.IsList(kind) && !Marked(p)) kind = LineKind.Text; // (a picture is read by ReadAll)
        if (kind == LineKind.Raw) return MarkdownLite.RawLine(string.Concat(spans.Select(s => s.Text)), tag.Dim);
        if (kind == LineKind.Text && tag.Indent.Length > 0 && MarkdownLite.IsList(tag.Kind)) spans.Insert(0, new MdSpan(tag.Indent, false, false));
        return new MdLine { Kind = kind, Checked = tag.Checked, Indent = tag.Indent, Marker = tag.Marker, Tick = tag.Tick, Number = tag.Number, Spans = spans };
    }

    private static bool Marked(Paragraph p) => p.Inlines.FirstInline is InlineUIContainer { Child: FrameworkElement { Name: "mark" } };

    private static void Collect(Inline i, MdSpan look, List<MdSpan> into)
    {
        if (i.ReadLocalValue(TextElement.FontWeightProperty) is FontWeight w) look = look with { Bold = w.ToOpenTypeWeight() >= 600 };
        if (i.ReadLocalValue(TextElement.FontStyleProperty) is FontStyle f) look = look with { Italic = f == FontStyles.Italic };
        // (a done to-do's line and a link's underline are ours, not the text's)
        if (i.ReadLocalValue(Inline.TextDecorationsProperty) is TextDecorationCollection d && !(bool)d.GetValue(OursProperty))
            look = look with { Strike = d.Any(x => x.Location == TextDecorationLocation.Strikethrough) };
        if (i is Hyperlink { Tag: string url }) look = look with { Url = url };
        switch (i)
        {
            case Run r: into.Add(look with { Text = r.Text }); break;
            case LineBreak: into.Add(new MdSpan("\n", false, false)); break;
            case Span s: foreach (var c in s.Inlines) Collect(c, look, into); break;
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
        bool list = MarkdownLite.IsList(tag.Kind);
        if (list)
        {
            double indent = tag.Indent.Sum(c => c == '\t' ? 4 : 1) * 5;
            p.Margin = new Thickness(indent, 2, 0, 2);
            if (tag.Kind == LineKind.Check) p.Foreground = tag.TaskInk ??= new SolidColorBrush(((SolidColorBrush)(tag.Checked ? Faint : Ink)).Color);
        }
        if (p.Inlines.FirstInline is InlineUIContainer { Child: FrameworkElement { Name: "mark" } } old) p.Inlines.Remove(old);
        // done to-dos: the text struck through, not the box (a paragraph's line would run across the box and its gap too);
        // words the user struck keep their own line
        bool check = tag.Kind == LineKind.Check;
        if (check && tag.TaskLine == null)
        {
            tag.TaskLine = new TextDecorationCollection();
            tag.TaskLine.SetValue(OursProperty, true);
            if (tag.Checked) tag.TaskLine.Add(new TextDecoration { Location = TextDecorationLocation.Strikethrough });
        }
        foreach (var r in Flatten(p.Inlines).OfType<Run>())
        {
            var d = r.ReadLocalValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
            if (d is { Count: > 0 } && !(bool)d.GetValue(OursProperty)) continue;
            if (check) { if (d != tag.TaskLine) r.TextDecorations = tag.TaskLine; }
            else if (d != null) r.ClearValue(Inline.TextDecorationsProperty);
        }
        if (list)
        {
            var mark = new InlineUIContainer(tag.Kind switch { LineKind.Check => CheckBox(tag), LineKind.Numbered => Number(tag), _ => Dot() }) { BaselineAlignment = BaselineAlignment.Center };
            if (p.Inlines.FirstInline is { } first) p.Inlines.InsertBefore(first, mark); else p.Inlines.Add(mark);
        }
    }

    private FrameworkElement Dot() => new TextBlock
    {
        Name = "mark", Text = "•", Foreground = _accent, FontSize = BaseSize + 2, Width = BaseSize + 6,
        Margin = new Thickness(0, 0, 0, 1), TextAlignment = TextAlignment.Center,
    };

    private FrameworkElement Number(LineTag tag) => new TextBlock
    {
        Name = "mark", Text = $"{tag.Number}{tag.Marker}", Foreground = _accent, FontSize = BaseSize, MinWidth = BaseSize + 6,
        Margin = new Thickness(0, 0, 4, 0), TextAlignment = TextAlignment.Center,
    };

    private FrameworkElement CheckBox(LineTag tag)
    {
        double s = BaseSize + 1;
        var box = new Border
        {
            Name = "mark", Width = s, Height = s, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 8, 0),
            BorderThickness = new Thickness(1.5), BorderBrush = tag.Checked ? _accent : BoxEdge,
            Background = tag.Checked ? _accent : Clear, Cursor = Cursors.Hand,
        };
        if (tag.Checked) box.Child = Tickmark();
        box.MouseLeftButtonDown += OnBox;
        return box;
    }

    private void OnBox(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if ((sender as Border)?.Parent is InlineUIContainer { Parent: Paragraph p } && !IsReadOnly) ToggleCheck(p);
    }

    private static Path Tickmark() => new()
    {
        Data = Geometry.Parse("M 2.6,6.6 L 5.2,9 L 10.2,3.6"), Stroke = new SolidColorBrush(Color.FromRgb(0x14, 0x0E, 0x1E)),
        StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        Stretch = Stretch.Uniform, Margin = new Thickness(1.5),
    };

    // ---------------------------------------------------------------- what the user does

    internal RichTextBox? Rich => _rich;
    internal TextBox? Plain => _plain;

    internal IEnumerable<Paragraph> Lines => _rich?.Document.Blocks.OfType<Paragraph>() ?? Enumerable.Empty<Paragraph>();

    /// <summary>Ticks or unticks a to-do line.</summary>
    internal void ToggleCheck(Paragraph p)
    {
        ToggleCheck(p, undoing: false);
    }

    /// <summary>To-dos ticked since the last edit of the text: Ctrl+Z unticks them first, the last one first.</summary>
    private readonly Stack<Paragraph> _ticks = new();

    private void ToggleCheck(Paragraph p, bool undoing)
    {
        if (p.Tag is not LineTag { Kind: LineKind.Check } tag || !Marked(p)) return;
        tag.Checked = !tag.Checked;
        _building = true;
        try
        {
            if (tag.TaskLine == null) Restyle(p, tag);
            tag.TaskLine!.Clear();
            if (tag.Checked) tag.TaskLine.Add(DrawnLine());
            if (p.Inlines.FirstInline is InlineUIContainer { Child: Border box }) box.Child = tag.Checked ? Tickmark() : null;
        }
        finally { _building = false; }
        SoundService.Play(Sfx.Click);
        Tick(p, tag);
        if (!undoing) _ticks.Push(p);
        Changed?.Invoke();
    }

    public void ToggleBold() { if (_rich == null) return; EditingCommands.ToggleBold.Execute(null, _rich); GlowSelection(); }
    public void ToggleItalic() { if (_rich == null) return; EditingCommands.ToggleItalic.Execute(null, _rich); GlowSelection(); }

    /// <summary>
    /// The selected lines become <paramref name="kind"/> (title, list, to-do); when they all already are, back to text.
    /// </summary>
    public void SetKind(LineKind kind)
    {
        if (_rich == null) return;
        var sel = _rich.Selection;
        var lines = SelectedLines();
        if (lines.Count == 0) return;
        bool all = lines.All(p => Read(p).Kind == kind);
        Paragraph? last = null;
        int n = 1;
        foreach (var p in lines)
        {
            var l = Read(p);
            if (l.Kind == LineKind.Raw) l = MarkdownLite.Parse(l.RawText) is { Kind: not LineKind.Raw } re ? re : new MdLine { Spans = { new MdSpan(l.RawText, false, false) } };
            var was = l.Kind;
            l.Kind = all ? LineKind.Text : kind;
            if (kind != LineKind.Check) l.Checked = false;
            if (kind == LineKind.Numbered) { l.Number = n++; l.Marker = '.'; }
            else if (MarkdownLite.IsList(kind) && was == LineKind.Numbered) l.Marker = '-';
            double size = p.FontSize;
            var np = Replace(p, l);
            if (l.Kind != was) Arrive(np, size);
            last = np;
        }
        if (last != null)
        {
            _rich.CaretPosition = last.ContentEnd;
            Renumber(last);
        }
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- find and replace (Ctrl+F / Ctrl+H in the window)

    /// <summary>
    /// Selects the next <paramref name="q"/> after the selection (case ignored), going round to the start once.
    /// shortcut: in a formatted note a word split between two styles (half bold) isn't found; match across runs if it matters.
    /// </summary>
    public bool FindNext(string q)
    {
        if (q.Length == 0) return false;
        if (_view != null)
        {
            int from = _view.SelectedIndex + 1, n = _viewLines!.Length;
            for (int k = 0; k < n; k++)
            {
                int i = (from + k) % n;
                if (!_viewLines[i].T.Contains(q, StringComparison.CurrentCultureIgnoreCase)) continue;
                _view.SelectedIndex = i;
                _view.ScrollIntoView(_viewLines[i]);
                return true;
            }
            return false;
        }
        if (_plain != null)
        {
            string t = _plain.Text;
            int from = _plain.SelectionStart + _plain.SelectionLength;
            int at = t.IndexOf(q, Math.Min(from, t.Length), StringComparison.CurrentCultureIgnoreCase);
            if (at < 0) at = t.IndexOf(q, StringComparison.CurrentCultureIgnoreCase);
            if (at < 0) return false;
            _plain.Select(at, q.Length);
            _plain.ScrollToLine(_plain.GetLineIndexFromCharacterIndex(at));
            return true;
        }
        var hit = Find(q, _rich!.Selection.End) ?? Find(q, _rich.Document.ContentStart);
        if (hit == null) return false;
        _rich.Selection.Select(hit.Start, hit.End);
        (hit.Start.Parent as FrameworkContentElement)?.BringIntoView();
        return true;
    }

    private TextRange? Find(string q, TextPointer from)
    {
        for (var p = from; p != null && p.CompareTo(_rich!.Document.ContentEnd) < 0; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (p.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) continue;
            string run = p.GetTextInRun(LogicalDirection.Forward);
            int at = run.IndexOf(q, StringComparison.CurrentCultureIgnoreCase);
            if (at >= 0) return new TextRange(p.GetPositionAtOffset(at)!, p.GetPositionAtOffset(at + q.Length)!);
        }
        return null;
    }

    /// <summary>Replaces the selection when it's <paramref name="q"/>, then finds the next one.</summary>
    public bool ReplaceNext(string q, string with)
    {
        if (q.Length == 0 || _view != null) return false;
        if (_plain != null)
        {
            if (string.Equals(_plain.SelectedText, q, StringComparison.CurrentCultureIgnoreCase)) _plain.SelectedText = with;
        }
        else if (string.Equals(_rich!.Selection.Text, q, StringComparison.CurrentCultureIgnoreCase))
        {
            _rich.Selection.Text = with;
            _rich.Selection.Select(_rich.Selection.End, _rich.Selection.End);
        }
        return FindNext(q);
    }

    /// <summary>Every <paramref name="q"/> becomes <paramref name="with"/>; how many.</summary>
    public int ReplaceAll(string q, string with)
    {
        if (q.Length == 0 || _view != null) return 0;
        int n = 0;
        if (_plain != null)
        {
            string t = _plain.Text;
            var sb = new System.Text.StringBuilder();
            int at = 0;
            for (int i; (i = t.IndexOf(q, at, StringComparison.CurrentCultureIgnoreCase)) >= 0; at = i + q.Length, n++) sb.Append(t, at, i - at).Append(with);
            if (n > 0) _plain.Text = sb.Append(t, at, t.Length - at).ToString();
            return n;
        }
        var from = _rich!.Document.ContentStart;
        while (Find(q, from) is { } hit)
        {
            hit.Text = with;
            from = hit.End;
            n++;
        }
        return n;
    }

    /// <summary>Words, and to-dos done of all (for the window's footer).</summary>
    public static (int words, int chars, int done, int tasks) Count(string text, bool markdown)
    {
        static int Words(string t) => System.Text.RegularExpressions.Regex.Matches(t, @"[\p{L}\p{N}]+").Count;
        if (!markdown) return (Words(text), text.Count(c => c is not ('\n' or '\r')), 0, 0);
        int words = 0, chars = 0, done = 0, tasks = 0;
        foreach (var l in MarkdownLite.ParseDoc(text))
        {
            // the words and letters you read: no "##", "- [x]", "**" or a link's address
            string t = l.Kind == LineKind.Raw ? l.RawText : string.Concat(l.Spans.Select(sp => sp.Text));
            words += Words(t);
            chars += t.Length;
            if (l.Kind == LineKind.Check) { tasks++; if (l.Checked) done++; }
        }
        return (words, chars, done, tasks);
    }

    private void OnRichKey(object sender, KeyEventArgs e)
    {
        // underline has no Markdown: Ctrl+U would show something the file can't keep
        if (e.Key == Key.U && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; return; }
        if (e.Key == Key.Tab && (Keyboard.Modifiers & ~ModifierKeys.Shift) == 0 && Nest(Keyboard.Modifiers == ModifierKeys.Shift)) { e.Handled = true; return; }
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            BreakLine();
            LinesDone(); // (the new line is styled only at the end of BreakLine: glide after it)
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
        if (p != null && Holder(Pictures(p)) is { } pic)
        {
            LineBeside(p, after: _rich.CaretPosition.CompareTo(pic.ElementStart) > 0);
            return;
        }
        var tag = p?.Tag as LineTag;
        if (p != null && tag != null && MarkdownLite.IsList(tag.Kind) && Read(p) is { } item && MarkdownLite.IsList(item.Kind) && MarkdownLite.EmitSpans(item.Spans).Length == 0)
        {
            Restyle(p, new LineTag()); // (the empty item stops being one: the list ends here)
            Changed?.Invoke();
            return;
        }
        var at = _rich.CaretPosition.InsertParagraphBreak();
        var np = at.Paragraph;
        if (np == null) return;
        var next = tag != null && MarkdownLite.IsList(tag.Kind)
            ? new LineTag { Kind = tag.Kind, Indent = tag.Indent, Marker = tag.Marker, Number = tag.Number + 1 }
            : new LineTag();
        Restyle(np, next);
        _rich.CaretPosition = np.Inlines.FirstInline is InlineUIContainer mark ? mark.ElementEnd : np.ContentStart;
        if (np.Inlines.FirstInline is InlineUIContainer { Child: UIElement m })
            m.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180 * TestSlow)));
        if (next.Kind == LineKind.Numbered) Renumber(np);
        Changed?.Invoke();
    }

    private void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        LeavePicture();
        if (e.SourceDataObject.GetData(DataFormats.UnicodeText) is not string text) { e.CancelCommand(); return; }
        // an address pasted over some words of one line: those words become its link
        string url = text.Trim();
        var sel = _rich!.Selection;
        if (!sel.IsEmpty && sel.Start.Paragraph is { } p && sel.End.Paragraph == p && p.Tag is LineTag { Kind: not LineKind.Raw }
            && System.Text.RegularExpressions.Regex.IsMatch(url, @"^(https?://|mailto:|www\.)\S+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            e.CancelCommand();
            int from = Col(p, sel.Start), to = Col(p, sel.End);
            Dispatcher.BeginInvoke(() => SetLink(p, from, to, url));
            return;
        }
        e.DataObject = new DataObject(DataFormats.UnicodeText, text);
    }
}
