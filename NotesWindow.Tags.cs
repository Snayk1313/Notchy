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
    private readonly Border _tagChip = new() { CornerRadius = new CornerRadius(11), Height = 22, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly Border _tagBtn = new() { CornerRadius = new CornerRadius(11), Height = 22, Padding = new Thickness(9, 0, 10, 0), Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand };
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
        // (as wide as what's in it: the tag sits right after the words, which are cut first)
        var row = new DockPanel { Height = 24, Margin = new Thickness(0, 2, 0, 10), HorizontalAlignment = HorizontalAlignment.Left };
        DockPanel.SetDock(_tagBtn, Dock.Right);
        DockPanel.SetDock(_tagChip, Dock.Right);
        row.Children.Add(_tagBtn);
        row.Children.Add(_tagChip);
        row.Children.Add(_meta);
        return row;
    }

    private void UpdateTag()
    {
        bool can = IsNote && File.Exists(_file!.Path);
        var tag = can ? NoteTags.Of(_file!.Path) : null;
        _tagBtn.Visibility = can ? Visibility.Visible : Visibility.Collapsed;
        _tagBtnText.Text = Loc.T(tag == null ? "notes.tag" : "notes.tag.change");
        _tagChip.Visibility = tag == null ? Visibility.Collapsed : Visibility.Visible;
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
            var mine = rest.Where(e => tag.Notes.Any(p => Same(p, e.Path))).ToList();
            if (mine.Count == 0) continue;
            rest = rest.Except(mine).ToList();
            bool folded = tag.Folded && !searching;
            _list.Children.Add(TagHead(tag, mine.Count, folded));
            if (!folded) foreach (var e in mine) _list.Children.Add(NoteItem(e, false));
        }
        Section(Loc.T(rest.Count == notes.Count ? "notes.sec.all" : "notes.sec.untagged"), rest.Select(e => NoteItem(e, false)));
    }

    private DockPanel TagHead(NoteTag tag, int count, bool folded)
    {
        var ink = Br(tag.Ink);
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = ink, Margin = new Thickness(0, 0, 7, 0) };
        var arrow = Glyph("\uE70D", 8, ink);
        arrow.Width = 12;
        arrow.RenderTransformOrigin = new Point(0.5, 0.5);
        arrow.RenderTransform = new RotateTransform(folded ? -90 : 0);
        var head = new DockPanel { Background = Clear, Cursor = Cursors.Hand, Height = 22, Margin = new Thickness(4, _list.Children.Count == 0 ? 2 : 8, 6, 1), Tag = "#" + tag.Name }; // (a Tag: it slides like the rows)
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
        var b = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(8), Background = Clear, Cursor = Cursors.Hand, Child = inside };
        SetTip(b, tip);
        b.MouseEnter += (_, _) => b.Background = Tint(hover ?? Color.FromRgb(255, 255, 255), 0x24);
        b.MouseLeave += (_, _) => b.Background = Clear;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private static Border TagAction(string text, Action click)
    {
        var b = new Border { CornerRadius = new CornerRadius(9), Background = Br(Accent), Padding = new Thickness(13, 5, 13, 6), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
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
            var ring = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1.6), BorderBrush = i == now ? Brushes.White : Clear, Background = Clear, Cursor = Cursors.Hand,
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

    private readonly DispatcherTimer _tagGoneTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private Border? _tagGone;

    /// <summary>The tag leaves every note; "Desfazer" at the bottom of the window brings it back for a few seconds.</summary>
    private void DeleteTag(NoteTag tag)
    {
        int at = NoteTags.All.IndexOf(tag);
        if (at < 0) return;
        NoteTags.All.RemoveAt(at);
        Commit();
        UpdateTag();
        RenderList(Leaving.Side);
        ShowTagGone(tag, () =>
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
        });
    }

    private void ShowTagGone(NoteTag tag, Action undo)
    {
        if (_tagGone == null)
        {
            _tagGone = new Border
            {
                CornerRadius = new CornerRadius(12), Background = Frozen(Color.FromArgb(0xF5, 0x2C, 0x25, 0x36)), BorderBrush = W(0x26), BorderThickness = new Thickness(1), Padding = new Thickness(15, 6, 7, 6),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 44), RenderTransform = new TranslateTransform(),
            };
            Panel.SetZIndex(_tagGone, 20);
            Grid.SetColumnSpan(_tagGone, 9);
            Grid.SetRowSpan(_tagGone, 9);
            ((Grid)_root.Child).Children.Add(_tagGone);
            _tagGoneTimer.Tick += (_, _) => { if (!_tagGone.IsMouseOver) HideTagGone(); };
        }
        var back = new Border { CornerRadius = new CornerRadius(8), Background = Tint(Accent, 0x2E), Padding = new Thickness(11, 4, 11, 5), Margin = new Thickness(14, 0, 0, 0), Cursor = Cursors.Hand, Child = new TextBlock { Text = Loc.T("notes.undo"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Br(Color.FromRgb(0xFA, 0xD6, 0xFF)) } };
        back.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (!_tagGone.IsHitTestVisible) return; HideTagGone(); undo(); };
        _tagGone.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = Loc.F("notes.tag.gone", tag.Name), FontSize = 12.5, Foreground = T1, VerticalAlignment = VerticalAlignment.Center }, back } };
        _tagGone.Visibility = Visibility.Visible;
        _tagGone.IsHitTestVisible = true;
        _tagGone.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        _tagGone.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } });
        _tagGoneTimer.Stop();
        _tagGoneTimer.Start();
    }

    private void HideTagGone()
    {
        _tagGoneTimer.Stop();
        var gone = _tagGone!;
        gone.IsHitTestVisible = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => { if (!gone.IsHitTestVisible) gone.Visibility = Visibility.Collapsed; };
        gone.BeginAnimation(OpacityProperty, fade);
    }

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
    internal Border? TestTagGone => _tagGone is { IsHitTestVisible: true } g ? g : null;
    internal void TestCloseTags() => _tagPop!.IsOpen = false;
    internal string TestTagChip => _tagChip.Visibility == Visibility.Visible ? ((TextBlock)_tagChip.Child).Text : "";
    internal void TestRename() => RenameNote();
    internal void TestFold(NoteTag tag) => FoldTag(tag);
    /// <summary>The list as read: "#Trabalho, Reunião, …" (the plain headings in capitals).</summary>
    internal string TestList => string.Join(", ", _list.Children.OfType<FrameworkElement>().Select(e => e is TextBlock t ? t.Text : ((string)e.Tag).StartsWith('#') ? (string)e.Tag : Path.GetFileNameWithoutExtension((string)e.Tag)));
#else
    private const bool TestQuietNow = false;
#endif
}
