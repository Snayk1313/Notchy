using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notchy;

/// <summary>Notchy Notas' tags in the window: the list's groups, the tag under the title and the menu that puts, makes and deletes them.</summary>
public partial class NotesWindow
{
    private readonly Border _tagChip = new KeyButton() { CornerRadius = new CornerRadius(11), Height = 22, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly Border _tagBtn = new KeyButton() { CornerRadius = new CornerRadius(11), Height = 22, Padding = new Thickness(9, 0, 10, 0), Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand };
    private readonly TextBlock _tagBtnText = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private Popup? _tagPop;

    private static SolidColorBrush Tint(Color c, byte a) => Frozen(Color.FromArgb(a, c.R, c.G, c.B));

    /// <summary>The line under the title: when, the note's tag, "Etiqueta".</summary>
    private FrameworkElement BuildMetaRow()
    {
        var icon = Glyph("\uE8EC", 10, T2);
        icon.Margin = new Thickness(0, 0, 6, 0);
        _tagBtnText.Foreground = T2;
        _tagBtn.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, _tagBtnText } };
        var back = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255));
        _tagBtn.Background = back;
        _tagBtn.MouseEnter += (_, _) => back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x26, 255, 255, 255), TimeSpan.FromMilliseconds(110)));
        _tagBtn.MouseLeave += (_, _) => back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x14, 255, 255, 255), TimeSpan.FromMilliseconds(160)));
        _tagBtn.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowTags(_tagBtn); };
        _tagChip.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowTags(_tagChip); };
        _meta.Margin = new Thickness(0);
        _meta.VerticalAlignment = VerticalAlignment.Center;
        _createdBox.Child = _createdText;
        var dateBack = new SolidColorBrush(Colors.Transparent);
        var date = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_createdBox, Dock.Right);
        date.Children.Add(_createdBox);
        date.Children.Add(_meta);
        var dateBox = new Border { Child = date, Background = dateBack, CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(-6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        dateBox.MouseEnter += (_, _) =>
        {
            if (_createdWidth == 0) return;
            dateBack.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x10, 255, 255, 255), TimeSpan.FromMilliseconds(110)));
            SlideCreated(true);
        };
        dateBox.MouseLeave += (_, _) =>
        {
            dateBack.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Colors.Transparent, TimeSpan.FromMilliseconds(160)));
            SlideCreated(false);
        };
        // (as wide as what's in it: the tag sits right after the words, which are cut first)
        var row = new DockPanel { Height = 24, Margin = new Thickness(0, 2, 0, 10), HorizontalAlignment = HorizontalAlignment.Left };
        DockPanel.SetDock(_tagBtn, Dock.Right);
        DockPanel.SetDock(_tagChip, Dock.Right);
        row.Children.Add(_tagBtn);
        row.Children.Add(_tagChip);
        row.Children.Add(dateBox);
        return row;
    }

    private void UpdateTag()
    {
        bool can = IsNote && File.Exists(_file!.Path);
        var tag = can ? NoteTags.Of(_file!.Path) : null;
        _tagBtn.Visibility = can ? Visibility.Visible : Visibility.Collapsed;
        _tagBtnText.Text = Loc.T(tag == null ? "notes.tag" : "notes.tag.change");
        _tagChip.Visibility = tag == null ? Visibility.Collapsed : Visibility.Visible;
        // "Editada hoje, 14:32": when it was edited in the tag's color, as in the list
        string words = _meta.Text;
        int from = words.IndexOf(' ') + 1, to = words.IndexOf("  ·  ", StringComparison.Ordinal);
        if (to < 0) to = words.Length;
        if (can && from > 0 && to > from)
        {
            _meta.Inlines.Clear();
            _meta.Inlines.Add(new System.Windows.Documents.Run(words[..from]));
            _meta.Inlines.Add(new System.Windows.Documents.Run(words[from..to]) { Foreground = Br(tag?.Ink ?? Accent), FontWeight = FontWeights.SemiBold });
            _meta.Inlines.Add(new System.Windows.Documents.Run(words[to..]));
        }
        if (tag == null) return;
        _tagChip.Background = Tint(tag.Ink, 0x33);
        _tagChip.Child = new TextBlock { Text = tag.Name, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Br(tag.Ink), VerticalAlignment = VerticalAlignment.Center };
    }

    // ---------------------------------------------------------------- the list

    /// <summary>The notes that aren't pinned, under their tags; the ones without any at the end.</summary>
    private void TagSections(List<NoteEntry> notes, bool searching)
    {
        var rest = notes;
        foreach (var tag in NoteTags.All)
        {
            var its = tag.Notes.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var mine = rest.Where(e => its.Contains(e.Path)).ToList();
            if (mine.Count == 0 || _fit <= 0) continue;
            rest = rest.Where(e => !its.Contains(e.Path)).ToList();
            bool folded = tag.Folded && !searching;
            _next.Add(TagHead(tag, mine.Count, folded));
            if (folded) _folded += mine.Count;
            // (pinned: first in its tag's group, and still there when the group is folded)
            var rows = folded ? mine.Where(e => IsPinned(e.Path)).ToList() : PinsFirst(mine);
            if (folded) _folded += mine.Count - rows.Count;
            foreach (var e in Fit(PinsFirst(rows))) _next.AddRange(WithLines(e.Path, NoteItem(e, IsPinned(e.Path))));
        }
        Section(Loc.T(rest.Count == notes.Count ? "notes.sec.all" : "notes.sec.untagged"), Fit(PinsFirst(rest)).SelectMany(e => WithLines(e.Path, NoteItem(e, IsPinned(e.Path)))));
    }

    private List<NoteEntry> PinsFirst(List<NoteEntry> notes) =>
        notes.Where(e => IsPinned(e.Path)).OrderBy(e => S.NotesPinned.FindIndex(p => Same(p, e.Path))).Concat(notes.Where(e => !IsPinned(e.Path))).ToList();

    // ---------------------------------------------------------------- when it was made, on hover

    private readonly TextBlock _createdText = new() { FontSize = 11, Foreground = T3, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _createdBox = new() { Width = 0, ClipToBounds = true, Opacity = 0 };
    private double _createdWidth;

    /// <summary>"  ·  Criada ontem": hidden next to when it was edited, it slides out while the mouse is on the date.</summary>
    private void ShowCreated(string created)
    {
        _createdText.Text = created.Length > 0 ? "  ·  " + created : "";
        _createdWidth = created.Length == 0 ? 0 : new FormattedText(_createdText.Text, Loc.Culture, FlowDirection.LeftToRight,
            new Typeface(_meta.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), _createdText.FontSize, T3, VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace + 1;
        if (_createdBox.Width > 0) SlideCreated(_createdBox.IsMouseOver || _meta.IsMouseOver);
    }

    private void SlideCreated(bool open)
    {
        var to = open ? _createdWidth : 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _createdBox.BeginAnimation(WidthProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(open ? 380 : 220)) { EasingFunction = ease });
        _createdBox.BeginAnimation(OpacityProperty, new DoubleAnimation(open && to > 0 ? 1 : 0, TimeSpan.FromMilliseconds(open ? 260 : 160)));
    }

    private DockPanel TagHead(NoteTag tag, int count, bool folded)
    {
        var ink = Br(tag.Ink);
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = ink, Margin = new Thickness(0, 0, 7, 0) };
        var arrow = Glyph("\uE70D", 8, ink);
        arrow.Width = 12;
        arrow.RenderTransformOrigin = new Point(0.5, 0.5);
        arrow.RenderTransform = new RotateTransform(folded ? -90 : 0);
        var head = new KeyHead { Background = Clear, Cursor = Cursors.Hand, Height = 22, Margin = new Thickness(4, _next.Count == 0 ? 2 : 8, 6, 1), Tag = "#" + tag.Name }; // (a Tag: it slides like the rows)
        DockPanel.SetDock(dot, Dock.Left);
        DockPanel.SetDock(arrow, Dock.Right);
        head.Children.Add(dot);
        head.Children.Add(arrow);
        if (folded)
        {
            var many = new TextBlock { Text = count.ToString(), FontSize = 11, Foreground = T3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 5, 0) };
            DockPanel.SetDock(many, Dock.Right);
            head.Children.Add(many);
        }
        head.Children.Add(new TextBlock { Text = tag.Name, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = ink, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        head.MouseLeftButtonUp += (_, e) => { e.Handled = true; FoldTag(tag); };
        return head;
    }

    private void FoldTag(NoteTag tag)
    {
        if (_search.Text.Trim().Length > 0) return; // (searching: every group open)
        tag.Folded = !tag.Folded;
        Commit();
        _ghosts.Children.Clear(); // (closed and opened again at once)
        RenderList(tag.Folded ? Leaving.Cascade : Leaving.No);
        if (_list.Children.OfType<DockPanel>().FirstOrDefault(h => h.Tag as string == "#" + tag.Name) is { } head)
        {
            ((RotateTransform)head.Children[1].RenderTransform).BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(tag.Folded ? 0 : -90, tag.Folded ? -90 : 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            if (tag.Folded) head.Children[2].BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        }
        if (!tag.Folded) NotesMotion.Cascade(_list.Children.OfType<Border>().Where(r => r.Tag is string p && tag.Notes.Any(n => Same(n, p)) && !IsPinned(p)).ToList());
    }

    /// <summary>A tagged note's ribbon, on the left edge of its row (also the island's).</summary>
    internal static Border Ribbon(NoteTag tag, double left, double air) => new()
    {
        Width = 3, CornerRadius = new CornerRadius(1.5), Background = Br(tag.Ink), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(left, air, 0, air), IsHitTestVisible = false,
    };

    // ---------------------------------------------------------------- the menu

    private void PutTag(NoteTag? tag)
    {
        if (_file == null || !IsNote || !File.Exists(_file.Path)) return;
        NoteTags.Put(_file.Path, tag);
        if (string.Equals(_created, _file.Path, StringComparison.OrdinalIgnoreCase) && tag != null) _created = null; // (tagged: kept even empty, as when pinned)
        Commit();
        UpdateTag();
        RenderList();
        if (tag == null) return;
        // the tag pops in under the title
        NotesMotion.Pop(_tagChip, 0.4);
        _tagChip.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        NotesMotion.Glow(_sel, tag.Ink);
    }

    private const double TagMenuWidth = 278;
    private bool _tagEdited; // (names and colours changed in the menu: saved once, when it closes)

    private void ShowTags(FrameworkElement from)
    {
        if (JustClosed() || _file == null || !IsNote) return;
        var col = new StackPanel { Width = TagMenuWidth, ClipToBounds = true };
        var panel = NotesMenu.Panel(col);
        var pop = _tagPop = new Popup { PlacementTarget = from, Placement = PlacementMode.Bottom, VerticalOffset = -1, HorizontalOffset = -12, AllowsTransparency = true, StaysOpen = false, Child = panel };
        FillTags(col, pop);
        NotesMenu.Open(pop, () => { _popClosed = DateTime.UtcNow; KeepTagEdits(); });
    }

    private void KeepTagEdits()
    {
        if (!_tagEdited) return;
        _tagEdited = false;
        Commit();
    }

    /// <summary>The menu shows something else in the same place: it comes in from the side (1: forward, -1: back), the height follows.</summary>
    private static void SwapTags(StackPanel col, int dir, Action fill)
    {
        double was = col.ActualHeight;
        fill();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        col.BeginAnimation(HeightProperty, null);
        col.Measure(new Size(TagMenuWidth, double.PositiveInfinity));
        if (was > 0) col.BeginAnimation(HeightProperty, new DoubleAnimation(was, col.DesiredSize.Height, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        if (dir == 0) return;
        foreach (FrameworkElement part in col.Children)
        {
            var move = new TranslateTransform();
            part.RenderTransform = move;
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(22 * dir, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
            part.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        }
    }

    private static Border TagDot(NoteTag tag, double size) => new() { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Br(tag.Ink), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A small square button of the menu: the hover is a light square (or a tint).</summary>
    private static Border TagButton(UIElement inside, string tip, Action click, Color? hover = null)
    {
        var b = new KeyButton { Width = 28, Height = 28, CornerRadius = new CornerRadius(8), Background = Clear, Cursor = Cursors.Hand, Child = inside };
        SetTip(b, tip);
        b.MouseEnter += (_, _) => b.Background = Tint(hover ?? Color.FromRgb(255, 255, 255), 0x24);
        b.MouseLeave += (_, _) => b.Background = Clear;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private static Border TagAction(string text, Action click)
    {
        var b = new KeyButton { CornerRadius = new CornerRadius(9), Background = Br(Accent), Padding = new Thickness(13, 5, 13, 6), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
            Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Br(Color.FromRgb(0x2A, 0x0B, 0x33)) } };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private static DockPanel TagTitle(string text, UIElement? left, UIElement? right)
    {
        var head = new DockPanel { Height = 34, Margin = new Thickness(left == null ? 10 : 3, 0, 6, 3) };
        if (left != null) { DockPanel.SetDock(left, Dock.Left); head.Children.Add(left); }
        if (right != null) { DockPanel.SetDock(right, Dock.Right); head.Children.Add(right); }
        head.Children.Add(new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = NotesMenu.Ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(left == null ? 0 : 5, 0, 0, 0) });
        return head;
    }

    /// <summary>The tags' rows; many of them scroll.</summary>
    private static GlideScrollViewer TagRows(UIElement rows) => new() { Content = rows, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

    /// <summary>The menu as it opens: a click only chooses the note's tag.</summary>
    private void FillTags(StackPanel col, Popup pop)
    {
        col.Children.Clear();
        if (NoteTags.All.Count == 0) { FillNewTag(col, pop); return; }
        col.Children.Add(new TextBlock { Text = Loc.T("notes.tag.this"), FontSize = 11.5, Foreground = NotesMenu.Soft, Margin = new Thickness(10, 5, 10, 6) });
        var now = NoteTags.Of(_file!.Path);
        var rows = new StackPanel();
        Border Row(FrameworkElement dot, string name, string? note, bool on, Color ink, Action click)
        {
            var item = NotesMenu.Item("", name, on ? Loc.T("notes.tag.here") : note, () => { pop.IsOpen = false; if (!on) click(); }, tint: false);
            item.Padding = new Thickness(10, 9, 12, 9);
            var row = (DockPanel)item.Child;
            dot.Margin = new Thickness(0, 0, 11, 0);
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.RemoveAt(0);
            row.Children.Insert(0, dot);
            if (on)
            {
                foreach (var t in row.Children.OfType<TextBlock>()) t.FontWeight = FontWeights.SemiBold;
                row.Children.OfType<TextBlock>().First().Foreground = NotesMenu.Ink;
            }
            return new Border { CornerRadius = new CornerRadius(8), Background = on ? Tint(ink, 0x2B) : Clear, Child = item, Margin = new Thickness(0, 0, 0, 1) };
        }
        foreach (var tag in NoteTags.All)
        {
            int many = tag.Notes.Count(File.Exists);
            rows.Children.Add(Row(TagDot(tag, 13), tag.Name, many == 1 ? Loc.T("bk.notes.one") : Loc.F("bk.notes.n", many), tag == now, tag.Ink, () => PutTag(tag)));
        }
        rows.Children.Add(Row(new System.Windows.Shapes.Ellipse { Width = 13, Height = 13, Stroke = NotesMenu.Faint, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 1.8, 1.4 } }, Loc.T("notes.sec.untagged"), null, now == null, Color.FromRgb(255, 255, 255), () => PutTag(null)));
        col.Children.Add(TagRows(rows));
        col.Children.Add(NotesMenu.Line());
        col.Children.Add(NotesMenu.Item("\uE710", Loc.T("notes.tag.new"), null, () => SwapTags(col, 1, () => FillNewTag(col, pop))));
        col.Children.Add(NotesMenu.Item("\uE70F", Loc.T("notes.tag.edit"), null, () => SwapTags(col, 1, () => FillEditTags(col, pop))));
    }

    /// <summary>"Editar etiquetas": every tag's colour, name and bin at once. The colours come out of the tag's dot, in the name's place.</summary>
    private void FillEditTags(StackPanel col, Popup pop)
    {
        col.Children.Clear();
        void Back() { KeepTagEdits(); SwapTags(col, -1, () => FillTags(col, pop)); }
        col.Children.Add(TagTitle(Loc.T("notes.tag.edit"), null, TagAction(Loc.T("notes.tag.done"), Back)));
        var rows = new StackPanel();
        Action? shut = null; // (puts away the colours that are showing: one tag's at a time)
        foreach (var tag in NoteTags.All)
        {
            DockPanel row = null!;
            var bin = TagButton(Glyph("\uE74D", 12, T2), Loc.T("notes.tag.delete"), () =>
            {
                if (!row.IsHitTestVisible) return; // (a second click while it goes)
                row.IsHitTestVisible = row.IsEnabled = false;
                DeleteTag(tag);
                // out to the left, then its room closes
                var move = new TranslateTransform();
                row.RenderTransform = move;
                move.BeginAnimation(TranslateTransform.XProperty, NotesMotion.Later(0, -0.6 * TagMenuWidth, 190, 0, new CubicEase { EasingMode = EasingMode.EaseIn }));
                row.BeginAnimation(OpacityProperty, NotesMotion.Later(1, 0, 190, 0));
                var shutRow = NotesMotion.Later(38, 0, 190, 190);
                shutRow.Completed += (_, _) =>
                {
                    rows.Children.Remove(row);
                    if (rows.Children.Count == 0 && col.IsAncestorOf(rows)) SwapTags(col, 0, () => FillTags(col, pop));
                };
                row.BeginAnimation(HeightProperty, shutRow);
            }, Color.FromRgb(0xFF, 0x8A, 0x8A));
            bin.Margin = new Thickness(6, 0, 5, 0);
            DockPanel.SetDock(bin, Dock.Right);
            var name = new DockPanel { Children = { bin, TagNameBox(tag, pop, Back) } };
            var place = new Grid { Children = { name } };

            var dot = TagDot(tag, 15);
            dot.HorizontalAlignment = HorizontalAlignment.Center;
            UniformGrid? colors = null;
            void Shut(int picked)
            {
                if (colors is not { } gone) return;
                colors = null;
                shut = null;
                FoldColors(gone, picked, () => place.Children.Remove(gone));
                name.IsEnabled = true;
                name.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)) { BeginTime = TimeSpan.FromMilliseconds(100) });
            }
            var paint = TagButton(dot, Loc.T("notes.tag.color"), () =>
            {
                if (colors != null) { Shut(-1); return; }
                shut?.Invoke();
                shut = () => Shut(-1);
                NotesMotion.Pop(dot, 0.6);
                name.IsEnabled = false; // (nor typed in behind the colours)
                name.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(90)));
                colors = TagColors(tag.Color, c =>
                {
                    var ink = new SolidColorBrush(tag.Ink);
                    tag.Color = c;
                    _tagEdited = true;
                    dot.Background = ink;
                    ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(tag.Ink, TimeSpan.FromMilliseconds(220)));
                    NotesMotion.Pop(dot, 1.45);
                    UpdateTag();
                    RenderList();
                    if (NoteTags.Of(_file?.Path ?? "") == tag) NotesMotion.Pop(_tagChip, 0.8);
                    Shut(c);
                });
                colors.Margin = new Thickness(0, 0, 8, 0);
                place.Children.Add(colors);
                SpreadColors(colors);
            });
            paint.Margin = new Thickness(5, 0, 7, 0);
            DockPanel.SetDock(paint, Dock.Left);
            rows.Children.Add(row = new DockPanel { Height = 38, Children = { paint, place } });
        }
        col.Children.Add(TagRows(rows));
        col.Children.Add(new TextBlock { Text = Loc.T("notes.tag.edit.d"), FontSize = 11, Foreground = NotesMenu.Faint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 6, 10, 6) });
    }

    private const double ColorStep = 32; // (about a colour's room in the row)

    /// <summary>The colours fan out from the tag's dot, one after the other.</summary>
    private static void SpreadColors(UniformGrid colors)
    {
        for (int i = 0; i < colors.Children.Count; i++)
        {
            var ring = (FrameworkElement)colors.Children[i];
            double from = -ColorStep * (i + 0.8);
            var move = new TranslateTransform(from, 0);
            var grow = new ScaleTransform(0.3, 0.3);
            ring.Opacity = 0;
            ring.RenderTransformOrigin = new Point(0.5, 0.5);
            ring.RenderTransform = new TransformGroup { Children = { grow, move } };
            var wait = TimeSpan.FromMilliseconds(22 * i);
            var span = TimeSpan.FromMilliseconds(320);
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, 0, span) { BeginTime = wait, EasingFunction = ease });
            grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.3, 1, span) { BeginTime = wait, EasingFunction = ease });
            grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.3, 1, span) { BeginTime = wait, EasingFunction = ease });
            ring.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { BeginTime = wait });
        }
    }

    /// <summary>They go back into the dot; the picked one (-1: none) goes last, whole.</summary>
    private static void FoldColors(UniformGrid colors, int picked, Action done)
    {
        colors.IsHitTestVisible = false;
        for (int i = 0; i < colors.Children.Count; i++)
        {
            var ring = (FrameworkElement)colors.Children[i];
            var parts = (TransformGroup)ring.RenderTransform;
            var span = TimeSpan.FromMilliseconds(i == picked ? 240 : 150);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            parts.Children[1].BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-ColorStep * (i + 0.8), span) { EasingFunction = ease });
            if (i != picked)
            {
                parts.Children[0].BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.3, span));
                parts.Children[0].BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.3, span));
            }
            ring.BeginAnimation(OpacityProperty, new DoubleAnimation(0, i == picked ? TimeSpan.FromMilliseconds(90) : span) { BeginTime = TimeSpan.FromMilliseconds(i == picked ? 160 : 0) });
        }
        var end = new DoubleAnimation(1, TimeSpan.FromMilliseconds(260));
        end.Completed += (_, _) => done();
        colors.BeginAnimation(OpacityProperty, end);
    }

    private static (Border field, TextBox box) TagField()
    {
        var box = new TextBox { Background = Clear, BorderThickness = new Thickness(0), Foreground = Brushes.White, CaretBrush = Br(Accent), SelectionBrush = Br(Accent), FontSize = 12.5, MaxLength = NoteTags.MaxName, Padding = new Thickness(0), FocusVisualStyle = null, VerticalAlignment = VerticalAlignment.Center };
        return (new Border { CornerRadius = new CornerRadius(8), Background = W(0x14), BorderBrush = W(0x24), BorderThickness = new Thickness(1), Padding = new Thickness(8, 0, 8, 0), Height = 30, Child = box }, box);
    }

    /// <summary>A tag's name, changed as it's typed. Empty or another tag's: red, and the last good one comes back on leaving.</summary>
    private Border TagNameBox(NoteTag tag, Popup pop, Action done)
    {
        var (field, box) = TagField();
        box.Text = tag.Name;
        box.TextChanged += (_, _) =>
        {
            string name = box.Text.Trim();
            bool good = name.Length > 0 && !NoteTags.All.Any(t => t != tag && string.Equals(t.Name, name, StringComparison.CurrentCultureIgnoreCase));
            field.BorderBrush = good ? Tint(Accent, 0x80) : Br(Color.FromRgb(0xFF, 0x8A, 0x8A));
            if (!good || name == tag.Name) return;
            if (_list.Children.OfType<DockPanel>().FirstOrDefault(h => h.Tag is string t && t == "#" + tag.Name) is { } head) // (only the heading: not the whole list for each key)
            {
                head.Tag = "#" + name;
                head.Children.OfType<TextBlock>().Last().Text = name;
            }
            tag.Name = name;
            _tagEdited = true;
            UpdateTag();
        };
        box.GotKeyboardFocus += (_, _) => field.BorderBrush = Tint(Accent, 0x80);
        box.LostKeyboardFocus += (_, _) =>
        {
            if (box.Text != tag.Name) box.Text = tag.Name;
            field.BorderBrush = W(0x24);
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; done(); }
            else if (e.Key == Key.Escape) { e.Handled = true; pop.IsOpen = false; }
        };
        return field;
    }

    private static UniformGrid TagColors(int now, Action<int> pick)
    {
        var dots = new UniformGrid { Rows = 1 };
        for (int i = 0; i < NoteTags.Colors.Length; i++)
        {
            int c = i;
            var ring = new KeyButton { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1.6), BorderBrush = i == now ? Brushes.White : Clear, Background = Clear, Cursor = Cursors.Hand,
                Child = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Br(NoteTags.Colors[i]) } };
            ring.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                foreach (Border d in dots.Children) d.BorderBrush = d == ring ? Brushes.White : Clear;
                pick(c);
            };
            dots.Children.Add(ring);
        }
        return dots;
    }

    /// <summary>A new tag: its name and one of seven colours; Enter or the button makes it and puts it on the note.</summary>
    private void FillNewTag(StackPanel col, Popup pop)
    {
        col.Children.Clear();
        int color = NoteTags.FreeColor();
        var back = NoteTags.All.Count == 0 ? null : TagButton(Glyph("\uE76B", 10, T2), Loc.T("notes.tag.back"), () => SwapTags(col, -1, () => FillTags(col, pop)));
        col.Children.Add(TagTitle(Loc.T("notes.tag.new"), back, null));
        var (field, box) = TagField();
        field.BorderBrush = Tint(Accent, 0x80);
        field.Child = null;
        var hint = new TextBlock { Text = Loc.T("notes.tag.name"), FontSize = 12.5, Foreground = T3, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        field.Child = new Grid { Children = { box, hint } };
        void Make()
        {
            if (box.Text.Trim().Length == 0) { box.Focus(); return; }
            pop.IsOpen = false;
            PutTag(NoteTags.Named(box.Text, color));
        }
        var ok = TagAction(Loc.T("notes.tag.make"), Make);
        ok.Opacity = 0.4;
        box.TextChanged += (_, _) =>
        {
            hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ok.Opacity = box.Text.Trim().Length == 0 ? 0.4 : 1;
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Make(); }
            else if (e.Key == Key.Escape) { e.Handled = true; pop.IsOpen = false; }
        };
        UniformGrid dots = null!;
        dots = TagColors(color, c => { color = c; NotesMotion.Pop((FrameworkElement)dots.Children[c], 0.7); if (!TestQuietNow) box.Focus(); });
        field.Margin = new Thickness(10, 0, 10, 0);
        dots.Margin = new Thickness(6, 10, 6, 10);
        ok.Margin = new Thickness(0, 0, 10, 7);
        col.Children.Add(field);
        col.Children.Add(dots);
        col.Children.Add(ok);
        // (the popup is opening: the keys go to the box once it's there)
        if (!TestQuietNow) box.Loaded += (_, _) => Dispatcher.BeginInvoke(() => { box.Focus(); Keyboard.Focus(box); }, DispatcherPriority.Input);
    }

    // ---------------------------------------------------------------- deleting, with a way back

    private Border? _gone;

    /// <summary>The tag leaves every note; "Desfazer" at the bottom of the window brings it back for a few seconds.</summary>
    private void DeleteTag(NoteTag tag)
    {
        int at = NoteTags.All.IndexOf(tag);
        if (at < 0) return;
        NoteTags.All.RemoveAt(at);
        Commit();
        UpdateTag();
        RenderList(Leaving.Side);
        ShowGone(Loc.F("notes.tag.gone", tag.Name), () =>
        {
            // (since then: a note that got another tag keeps it, and a new tag of the same name takes these notes)
            var notes = tag.Notes.Where(p => NoteTags.Of(p) == null && File.Exists(p)).ToList();
            var same = NoteTags.All.FirstOrDefault(t => string.Equals(t.Name, tag.Name, StringComparison.CurrentCultureIgnoreCase));
            if (same != null) same.Notes.AddRange(notes);
            else
            {
                tag.Notes = notes;
                NoteTags.All.Insert(Math.Min(at, NoteTags.All.Count), tag);
            }
            Commit();
            UpdateTag();
            RenderList();
        }, tag.Ink);
    }

    /// <summary>
    /// "... apagada · Desfazer", for a tag or a note (one at a time: the latest). What was deleted peeks from the corner as a little
    /// page of its color: it looks at the button, smiles when the mouse gets there and jumps when it's brought back. The outline is the time left (<see cref="GoneRing"/>).
    /// </summary>
    private void ShowGone(string text, Action undo, Color color)
    {
        if (_gone == null)
        {
            _gone = new Border
            {
                CornerRadius = new CornerRadius(14), Background = Frozen(Color.FromArgb(0xF5, 0x2C, 0x25, 0x36)), BorderBrush = Line, BorderThickness = new Thickness(1), Padding = new Thickness(11, 6, 7, 6),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 44), RenderTransform = new TranslateTransform(),
            };
            Panel.SetZIndex(_gone, 20);
            Grid.SetColumnSpan(_gone, 9);
            Grid.SetRowSpan(_gone, 9);
            ((Grid)_root.Child).Children.Add(_gone);
            _gone.MouseEnter += (_, _) => { _goneRing!.Hold(true); _goneLeaf!.Look(true); };
            _gone.MouseLeave += (_, _) => { if (!_gone.IsHitTestVisible || _gone.IsKeyboardFocusWithin) return; _goneRing!.Hold(false); _goneLeaf!.Look(false); };
            _gone.IsKeyboardFocusWithinChanged += (_, e) => { if (!_gone.IsHitTestVisible || _gone.IsMouseOver) return; _goneRing!.Hold((bool)e.NewValue); _goneLeaf!.Look((bool)e.NewValue); };
        }
        var leaf = _goneLeaf = new GoneLeaf(color);
        var back = UndoButton(leaf);
        back.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (!_gone.IsHitTestVisible) return; HideGone(undone: true); undo(); };
        _goneRing?.Stop(); // (the one of the notice before)
        var ring = _goneRing = new GoneRing(color) { Margin = new Thickness(-12, -7, -8, -7) }; // (over the notice's own edge: its padding and border)
        var words = new StackPanel { Orientation = Orientation.Horizontal, Children = { leaf, new TextBlock { Text = text, FontSize = 12.5, Foreground = T1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) }, back } };
        _gone.Child = new Grid { Children = { ring, words } }; // (the page stands over the outline)
        _gone.Visibility = Visibility.Visible;
        _gone.IsHitTestVisible = true;
        _gone.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        _gone.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(360)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } });
        leaf.Arrive();
        PlaceFind();
        ring.Run(TimeSpan.FromSeconds(6), () => { if (ring == _goneRing && _gone.IsHitTestVisible) HideGone(); });
        if (_gone.IsMouseOver) { ring.Hold(true); leaf.Look(true); }
    }

    private Border UndoButton(GoneLeaf leaf)
    {
        // (the words at rest: its color, most of the way to white)
        Color full = leaf.Color, rest = Color.FromArgb(0x2E, full.R, full.G, full.B), light = Color.FromRgb(Pale(full.R), Pale(full.G), Pale(full.B)), dark = Color.FromRgb(0x2A, 0x0B, 0x33);
        static byte Pale(byte c) => (byte)(c + (255 - c) * 0.65);
        SolidColorBrush bg = new(rest), ink = new(light);
        var size = new ScaleTransform(1, 1);
        var icon = Glyph("\uE7A7", 11, ink);
        icon.Margin = new Thickness(0, 1, 7, 0);
        var b = new KeyButton
        {
            CornerRadius = new CornerRadius(10), Background = bg, Padding = new Thickness(11, 4, 12, 5), Margin = new Thickness(14, 0, 0, 0), Cursor = Cursors.Hand, RenderTransform = size, RenderTransformOrigin = new Point(0.5, 0.5),
            Child = new DockPanel { Children = { icon, new TextBlock { Text = Loc.T("notes.undo"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = ink, VerticalAlignment = VerticalAlignment.Center } } },
        };
        void Grow(double to, int ms)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
            size.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            size.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }
        void Light(bool on)
        {
            bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? full : rest, TimeSpan.FromMilliseconds(200)));
            ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? dark : light, TimeSpan.FromMilliseconds(200)));
            Grow(on ? 1.05 : 1, 300);
            leaf.Cheer(on);
        }
        b.MouseEnter += (_, _) => Light(true);
        b.MouseLeave += (_, _) => { if (_gone!.IsHitTestVisible) Light(false); }; // (clicked: it leaves as it is)
        b.MouseLeftButtonDown += (_, _) => Grow(0.93, 90);
        b.GotKeyboardFocus += (_, _) => Light(true);
        b.LostKeyboardFocus += (_, _) => { if (_gone!.IsHitTestVisible && !b.IsMouseOver) Light(false); };
        return b;
    }

    private void HideGone(bool undone = false)
    {
        _goneRing!.Stop();
        var gone = _gone!;
        gone.IsHitTestVisible = false;
        PlaceFind();
        if (gone.IsKeyboardFocusWithin) GoText();
        _goneLeaf!.Go(undone);
        double wait = undone ? 240 : 160;
        var fade = NotesMotion.Later(1, 0, 180, wait);
        fade.Completed += (_, _) => { if (!gone.IsHitTestVisible) gone.Visibility = Visibility.Collapsed; };
        gone.BeginAnimation(OpacityProperty, fade);
        if (!undone) gone.RenderTransform.BeginAnimation(TranslateTransform.YProperty, NotesMotion.Later(0, 10, 200, wait, new CubicEase { EasingMode = EasingMode.EaseIn }));
    }

    private GoneLeaf? _goneLeaf;
    private GoneRing? _goneRing;

#if DEBUG
    private static bool TestQuietNow => TestQuiet;
    internal void TestTags() { _popClosed = default; ShowTags(_tagBtn); }
    internal StackPanel TestTagCol => (StackPanel)((Border)_tagPop!.Child).Child;
    /// <summary>A piece of the menu (or of the window) by its tip or its words.</summary>
    internal FrameworkElement? TestPart(string what, DependencyObject? from = null)
    {
        foreach (var d in LogicalTreeHelper.GetChildren(from ?? TestTagCol).OfType<DependencyObject>())
        {
            if (d is UIElement u && d.GetValue(TipProperty) as string == what || d is TextBox { } t && t.Text == what) return (FrameworkElement)d;
            if (d is Border { Cursor: not null } b && b.Child is TextBlock w && w.Text == what) return b;
            if (d is Border { Cursor: not null, Child: DockPanel row } i && row.Children.OfType<TextBlock>().Any(x => x.Text == what)) return i;
            if (TestPart(what, d) is { } found) return found;
        }
        return null;
    }
    internal GoneLeaf TestLeaf => _goneLeaf!;
    internal GoneRing TestRing => _goneRing!;
    internal Border? TestGone => _gone is { IsHitTestVisible: true } g ? g : null;
    internal void TestCloseTags() => _tagPop!.IsOpen = false;
    internal string TestTagChip => _tagChip.Visibility == Visibility.Visible ? ((TextBlock)_tagChip.Child).Text : "";
    internal void TestRename() => RenameNote();
    internal void TestFold(NoteTag tag) => FoldTag(tag);
    internal void TestHoverDate(bool on) => SlideCreated(on);
    /// <summary>The list as read: "#Trabalho, Reunião, …" (the plain headings in capitals).</summary>
    internal string TestList => string.Join(", ", _list.Children.OfType<FrameworkElement>().Where(e => e is not FoundLines).Select(e => e is TextBlock t ? t.Text : ((string)e.Tag).StartsWith('#') ? (string)e.Tag : Path.GetFileNameWithoutExtension((string)e.Tag)));
#else
    private const bool TestQuietNow = false;
#endif
}
