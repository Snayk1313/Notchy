using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Notchy;

/// <summary>
/// One line of pictures in a note. In the window: the picture itself (P/M/G or its original size), or up to three side by side with a divider
/// to drag; in the island, which is narrow: a small row with a thumbnail. (Public: the undo of WPF refuses to delete another kind.)
/// </summary>
public sealed class NoteImages : FrameworkElement
{
    internal const double Gap = 8, Small = 220, Medium = 420, Large = 640, MaxTall = 620;
    private static readonly Color Pink = NotesMenu.Accent;
    private static Brush B(byte a, byte r = 255, byte g = 255, byte b = 255) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
    private static Brush PinkAt(byte a) => B(a, Pink.R, Pink.G, Pink.B);

    private sealed class Cell
    {
        public Border Pic = null!;
        public FrameworkElement Root = null!;
        public Border Ring = null!;
        /// <summary>The dark a photo that just came comes out of.</summary>
        public Border? Veil;
        public StackPanel? Bar;
        public Size? Size;
        public BitmapSource? Shown;
        public string? Path;
        /// <summary>How wide (pixels) the picture was asked for.</summary>
        public int Asked;
    }

    private readonly Grid _root = new() { HorizontalAlignment = HorizontalAlignment.Left };
    private readonly List<Cell> _cells = new();
    private readonly NoteEditor _host;
    private double _drawn;
    private Point? _down;

    public NoteImages(string source, NoteEditor host)
    {
        _host = host;
        AddVisualChild(_root);
        Cursor = Cursors.Arrow;
        Items = MarkdownLite.ImagesIn(source);
        Draw();
    }

    internal List<MdImage> Items { get; }

    /// <summary>The line as the note's file has it.</summary>
    public string Source => MarkdownLite.Emit(new MdLine { Kind = LineKind.Image, Images = Items });

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _root;
    protected override Size MeasureOverride(Size s) { _root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return _root.DesiredSize; }
    protected override Size ArrangeOverride(Size s) { _root.Arrange(new Rect(_root.DesiredSize)); return s; }

    // ---------------------------------------------------------------- drawing

    private void Draw()
    {
        var host = _host;
        for (int i = 0; i < Items.Count; i++)
        {
            string? path = NotePictures.Resolve(host.Folder, Items[i].Url);
            var cell = new Cell { Path = path, Size = NotePictures.SizeOf(path) };
            _cells.Add(cell);
            if (host.SmallPictures)
            {
                DrawRow(cell, i);
                _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(cell.Root, i);
            }
            else
            {
                DrawPicture(cell, i);
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(cell.Root, i);
                if (i > 0) _root.Children.Add(Divider(i - 1));
            }
            _root.Children.Add(cell.Root);
        }
        Fit();
    }

    /// <summary>Read only as big as it's shown (a note full of photos would weigh hundreds of MB), again when it grows a lot.</summary>
    private async void Load(Cell cell, double width)
    {
        int want = (int)Math.Min(2400, width * VisualTreeHelper.GetDpi(this).DpiScaleX * 1.5);
        if (cell.Path == null || cell.Size == null || want <= cell.Asked * 1.2 || cell.Asked >= cell.Size.Value.Width) return;
        cell.Asked = want;
        var bmp = await NotePictures.LoadAsync(cell.Path, want);
        if (bmp == null || want != cell.Asked) return;
        bool first = cell.Shown == null;
        cell.Shown = bmp;
        if (!first) { ((ImageBrush)cell.Pic.Background).ImageSource = bmp; return; }
        var brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
        cell.Pic.Background = brush;
        if (_develops) { Reveal(cell, brush); return; }
        brush.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    private bool _develops, _soft;

    /// <summary>A photo that just came: from its frame's height (<paramref name="from"/>) to its own, coming out of the dark into its colours; <paramref name="soft"/>: just a quick fade (one put in another's place).</summary>
    internal void Develop(double from, bool soft = false)
    {
        (_develops, _soft) = (true, soft);
        if (!soft)
            foreach (var c in _cells)
                if (c.Size != null && c.Root is Grid root && c.Veil == null)
                {
                    // (as its frame was, until it's read)
                    c.Veil = new Border { CornerRadius = c.Pic.CornerRadius, Background = new SolidColorBrush(PhotoHole.Dark), IsHitTestVisible = false, Child = PhotoHole.Picture(out _) };
                    root.Children.Insert(1, c.Veil);
                }
        if (from <= 0 || _cells.Count != 1 || _cells[0].Pic is not { Height: > 0 } pic) return;
        // (after its first layout, when it has its real room)
        pic.BeginAnimation(HeightProperty, new DoubleAnimation(Math.Max(24, from - 8), pic.Height, TimeSpan.FromMilliseconds(340)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
    }

    private void Reveal(Cell cell, ImageBrush brush)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (_soft || cell.Veil is not { } veil)
        {
            brush.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
            cell.Ring.BorderBrush = B(0xFF, 0xE8, 0x82, 0x5F);
            cell.Ring.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(900)));
            return;
        }
        var blur = new BlurEffect { Radius = 14, RenderingBias = RenderingBias.Performance };
        cell.Pic.Effect = blur;
        // (the blur would shine past its edges)
        var pic = cell.Pic;
        void Cut(object? s, SizeChangedEventArgs? e) => pic.Clip = new RectangleGeometry(new Rect(0, 0, pic.ActualWidth, pic.ActualHeight), pic.CornerRadius.TopLeft, pic.CornerRadius.TopLeft);
        Cut(null, null);
        pic.SizeChanged += Cut;
        var span = TimeSpan.FromMilliseconds(1300);
        var clear = new DoubleAnimation(0, span) { EasingFunction = ease };
        clear.Completed += (_, _) => { pic.Effect = null; pic.SizeChanged -= Cut; pic.Clip = null; ((Grid)cell.Root).Children.Remove(veil); cell.Veil = null; }; // (an effect costs while it's there)
        blur.BeginAnimation(BlurEffect.RadiusProperty, clear);
        var size = new ScaleTransform(1.08, 1.08, 0.5, 0.5);
        brush.RelativeTransform = size;
        var settle = new DoubleAnimation(1, span) { EasingFunction = ease };
        size.BeginAnimation(ScaleTransform.ScaleXProperty, settle);
        size.BeginAnimation(ScaleTransform.ScaleYProperty, settle);
        ((SolidColorBrush)veil.Background).BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(1, 0, span) { EasingFunction = ease });
        var icon = veil.Child;
        var grow = new ScaleTransform(1, 1);
        icon.RenderTransformOrigin = new Point(0.5, 0.5);
        icon.RenderTransform = grow;
        var up = new DoubleAnimation(1.5, TimeSpan.FromMilliseconds(380)) { EasingFunction = ease };
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, up);
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, up);
        icon.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(320)));
    }

    /// <summary>Another photo seen in this one's place while it's being chosen; null: itself again.</summary>
    internal void Try(int i, BitmapSource? other)
    {
        var pic = _cells[i].Pic;
        if ((other ?? _cells[i].Shown) is not { } show || pic.Background is ImageBrush now && now.ImageSource == show) { if (_cells[i].Size != null) pic.Child = null; return; }
        // (over the one it takes the place of, so there's no gap between them)
        var was = pic.Background;
        var brush = new ImageBrush(show) { Stretch = Stretch.UniformToFill };
        var over = new Border { CornerRadius = pic.CornerRadius, Background = brush, IsHitTestVisible = false };
        pic.Child = over;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => { if (pic.Child == over) { pic.Background = brush; pic.Child = null; } };
        over.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>The whole picture, with the outline and the little bar it shows when clicked.</summary>
    private void DrawPicture(Cell cell, int i)
    {
        cell.Pic = new Border { CornerRadius = new CornerRadius(10), Background = B(0x14) };
        RenderOptions.SetBitmapScalingMode(cell.Pic, BitmapScalingMode.HighQuality);
        if (cell.Size == null)
            cell.Pic.Child = new TextBlock
            {
                Text = Loc.F("notes.image.lost", NotePictures.NameOf(Items[i].Url)), FontSize = 12, Foreground = B(0x99), TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            };
        cell.Ring = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), BorderBrush = PinkAt(255), Margin = new Thickness(-3), Opacity = 0, IsHitTestVisible = false };
        cell.Root = new Grid
        {
            Children = { cell.Pic, cell.Ring }, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(i == 0 ? 3 : 0, 4, i == Items.Count - 1 ? 3 : Gap, 4),
        };
        cell.Pic.SizeChanged += (_, _) => Stick();
        cell.Pic.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _host.PickPicture(this, i, bar: true);
            _down = null;
            if (e.ClickCount == 2) Peek(i);
            else _down = e.GetPosition(this);
        };
        cell.Pic.MouseLeftButtonUp += (_, _) => _down = null;
        cell.Pic.MouseRightButtonDown += (_, _) => _host.PickPicture(this, i, bar: false); // (its menu copies or cuts this picture)
        cell.Pic.MouseMove += (_, e) =>
        {
            if (_down is not { } d || e.LeftButton != MouseButtonState.Pressed) { _down = null; return; }
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - d.X) < 8 && Math.Abs(p.Y - d.Y) < 8) return;
            _down = null;
            var box = BoxOf(i);
            _host.DragPicture(this, i, new Point((d.X - box.X) / box.Width, (d.Y - box.Y) / box.Height));
        };
    }

    /// <summary>The island's row: thumbnail, name and size; a click opens it big over the note.</summary>
    private void DrawRow(Cell cell, int i)
    {
        cell.Pic = new Border { Width = 46, Height = 34, CornerRadius = new CornerRadius(7), Background = B(0x14), Margin = new Thickness(0, 0, 9, 0) };
        RenderOptions.SetBitmapScalingMode(cell.Pic, BitmapScalingMode.HighQuality);
        var name = new TextBlock { Text = NotePictures.NameOf(Items[i].Url), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B(0xE6), TextTrimming = TextTrimming.CharacterEllipsis };
        var info = new TextBlock { Text = cell.Size is { } s ? $"{s.Width:0} × {s.Height:0}" : Loc.T("notes.image.lost.short"), FontSize = 10.5, Foreground = B(0x80) };
        var remove = Button("\uE711", Loc.T("notes.image.remove"), () => _host.RemovePicture(this, i));
        remove.Opacity = 0;
        DockPanel.SetDock(cell.Pic, Dock.Left);
        DockPanel.SetDock(remove, Dock.Right);
        var row = new Border
        {
            CornerRadius = new CornerRadius(10), Background = B(0x12), BorderBrush = B(0x18), BorderThickness = new Thickness(1), Padding = new Thickness(5, 5, 6, 5), Margin = new Thickness(0, 3, 0, 3), Cursor = Cursors.Hand,
            Child = new DockPanel { Children = { cell.Pic, remove, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, info } } } },
        };
        cell.Ring = row;
        cell.Root = row;
        row.MouseEnter += (_, _) => { row.Background = B(0x1E); if (_host.CanEdit) remove.Opacity = 1; };
        row.MouseLeave += (_, _) => { row.Background = B(0x12); remove.Opacity = 0; };
        row.MouseLeftButtonDown += (_, e) => { e.Handled = true; _host.PickPicture(this, i, bar: false); };
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; Peek(i); };
        row.MouseRightButtonDown += (_, _) => _host.PickPicture(this, i, bar: false);
    }

    internal void Peek(int i)
    {
        if (_cells[i].Shown is { } bmp && NotePictures.Resolve(_host.Folder, Items[i].Url) is { } path) _host.ShowPicture(_cells[i].Pic, bmp, path);
    }

    // ---------------------------------------------------------------- sizes

    /// <summary>The note got wider or narrower.</summary>
    internal void Refit() { if (Math.Abs(_host.PictureRoom - _drawn) > 0.5) Fit(); }

    private static double Shape(Cell c) => c.Size is { Width: > 0, Height: > 0 } s ? s.Width / s.Height : 1.6;

    /// <summary>The width of each picture in the room there is.</summary>
    internal double[] Widths()
    {
        double room = _host.PictureRoom - 6;
        if (_cells.Count == 1)
        {
            // (as it is, never blown up; a tall phone picture isn't a page long)
            double w = Items[0].Width ?? Math.Min(_cells[0].Size?.Width ?? room, MaxTall * Shape(_cells[0]));
            return new[] { Math.Clamp(w, 24, Math.Max(24, room)) };
        }
        double avail = Math.Max(60, room - Gap * (_cells.Count - 1));
        // the shares the divider left, or else all the same height
        var share = Items.TrueForAll(x => x.Width != null) ? Items.Select(x => (double)x.Width!).ToArray() : _cells.Select(Shape).ToArray();
        return share.Select(x => x / share.Sum() * avail).ToArray();
    }

    private void Fit(bool animate = false)
    {
        _drawn = _host.PictureRoom;
        if (_host.SmallPictures)
        {
            foreach (var c in _cells) { c.Root.Width = Math.Max(80, _drawn); Load(c, 100); }
            return;
        }
        var w = Widths();
        for (int i = 0; i < _cells.Count; i++)
        {
            var pic = _cells[i].Pic;
            double h = _cells[i].Size == null ? 44 : w[i] / Shape(_cells[i]);
            if (animate && pic.ActualWidth > 0)
            {
                var t = TimeSpan.FromMilliseconds(240);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                pic.BeginAnimation(WidthProperty, new DoubleAnimation(pic.ActualWidth, w[i], t) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
                pic.BeginAnimation(HeightProperty, new DoubleAnimation(pic.ActualHeight, h, t) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            }
            pic.Width = w[i];
            pic.Height = h;
            Load(_cells[i], w[i]);
        }
    }

    internal void Resize(int? width)
    {
        Items[0] = Items[0].Sized(width);
        Fit(animate: true);
        PaintSizes();
        _host.PictureChanged(this);
    }

    /// <summary>The handle between two pictures: dragged, one grows as the other shrinks.</summary>
    private FrameworkElement Divider(int left)
    {
        var pill = new Border { Width = 4, Height = 34, CornerRadius = new CornerRadius(2), Background = PinkAt(255), Opacity = 0, VerticalAlignment = VerticalAlignment.Center };
        // (over the gap after the left picture, a little wider than it: easier to catch)
        var grip = new Border { Width = 14, Background = Brushes.Transparent, Cursor = Cursors.SizeWE, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, -3, 4), Child = pill };
        Grid.SetColumn(grip, left);
        Panel.SetZIndex(grip, 5);
        double from = 0;
        double[] was = Array.Empty<double>();
        string before = "";
        void Light(bool on) => pill.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(130)));
        grip.MouseEnter += (_, _) => { if (_host.CanEdit) Light(true); };
        grip.MouseLeave += (_, _) => { if (!grip.IsMouseCaptured) Light(false); };
        grip.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (!_host.CanEdit) return;
            from = e.GetPosition(_host).X;
            was = Widths();
            before = Source;
            grip.CaptureMouse();
        };
        grip.MouseMove += (_, e) => { if (grip.IsMouseCaptured) Divide(left, was, e.GetPosition(_host).X - from); };
        grip.MouseLeftButtonUp += (_, e) => { if (grip.IsMouseCaptured) { e.Handled = true; grip.ReleaseMouseCapture(); } };
        // (also when the drag is cut short: what's on screen is what's saved)
        grip.LostMouseCapture += (_, _) => { if (!grip.IsMouseOver) Light(false); if (Source != before) _host.PictureChanged(this); };
        return grip;
    }

    internal void Divide(int left, double[] was, double dx)
    {
        double both = was[left] + was[left + 1], min = Math.Min(60, both / 2);
        double a = Math.Clamp(was[left] + dx, min, both - min);
        for (int i = 0; i < Items.Count; i++)
            Items[i] = Items[i].Sized((int)Math.Round(i == left ? a : i == left + 1 ? both - a : was[i]));
        Fit();
    }

    // ---------------------------------------------------------------- picked

    internal void Show(int picked, bool bar)
    {
        for (int i = 0; i < _cells.Count; i++)
        {
            var c = _cells[i];
            bool on = i == picked;
            if (_host.SmallPictures) { c.Ring.BorderBrush = on ? PinkAt(0x88) : B(0x18); continue; }
            if (on) c.Ring.BorderBrush = PinkAt(255);
            c.Ring.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(130)));
            Panel.SetZIndex(c.Root, on ? 6 : 0); // (its bar may be wider than it)
            if (on && bar && c.Bar == null) AddBar(c, i);
            else if (c.Bar != null && !(on && bar))
            {
                ((Grid)c.Root).Children.Remove((UIElement)c.Bar.Parent);
                c.Bar = null;
            }
        }
    }

    private void AddBar(Cell c, int i)
    {
        c.Bar = new StackPanel { Orientation = Orientation.Horizontal };
        bool edit = _host.CanEdit;
        if (edit && Items.Count == 1 && c.Size != null)
            foreach (var (size, w) in new[] { ("small", (int)Small), ("medium", (int)Medium), ("large", (int)Large), ("original", (int)c.Size.Value.Width) })
            {
                string tip = Loc.T("notes.image." + size);
                var b = Button(tip[..1], tip, () => Resize(w), glyph: false); // (P, M, G, O; S, M, L, O in English)
                b.Tag = w;
                c.Bar.Children.Add(b);
            }
        if (edit && c.Size != null)
        {
            var swap = Button("", Loc.T("notes.photo.swap"), () => _host.AskSwap(this, i, c.Pic), over: B(0x40, 0xE8, 0x82, 0x5F));
            swap.Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M2 5h9.5L9 2.5M12.5 9H3l2.5 2.5"), Stroke = B(0xFF, 0xF0, 0xA1, 0x84), StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            c.Bar.Children.Add(swap);
        }
        if (c.Size != null) c.Bar.Children.Add(Button("\uE740", Loc.T("notes.image.open"), () => Peek(i)));
        if (edit) c.Bar.Children.Add(Button("\uE74D", Loc.T("notes.image.remove"), () => _host.RemovePicture(this, i), over: B(0xFF, 0xF0, 0x40, 0x5A)));
        var shell = new Border
        {
            Child = c.Bar, CornerRadius = new CornerRadius(10), Padding = new Thickness(3), Background = B(0xF2, 0x1A, 0x14, 0x24), BorderBrush = B(0x22), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 8, -400, -400), RenderTransform = new TransformGroup { Children = { new TranslateTransform(), new TranslateTransform() } },
        };
        shell.MouseLeftButtonDown += (_, e) => e.Handled = true;
        ((Grid)c.Root).Children.Add(shell);
        var t = TimeSpan.FromMilliseconds(170);
        shell.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, t));
        ((TransformGroup)shell.RenderTransform).Children[1].BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-5, 0, t) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        PaintSizes();
        Stick();
    }

    /// <summary>The bar stays in sight: at the picture's top, or at the note's top once that has scrolled away.</summary>
    internal void Stick()
    {
        foreach (var c in _cells)
            if (c.Bar?.Parent is Border shell && _host.TopOf(c.Pic) is { } top)
                ((TranslateTransform)((TransformGroup)shell.RenderTransform).Children[0]).Y = Math.Clamp(-top, 0, Math.Max(0, c.Pic.ActualHeight - 50)); // (a transform: moving it doesn't lay the text out again)
    }

    /// <summary>The size it has now is lit: P, M, G or the original one.</summary>
    private void PaintSizes()
    {
        if (Items.Count != 1 || _cells[0].Bar is not { } bar) return;
        // (never chosen: the original size, as far as it fits; none when it was too tall for that)
        double own = _cells[0].Size!.Value.Width;
        int now = Items[0].Width ?? (Math.Min(own, _host.PictureRoom - 6) <= MaxTall * Shape(_cells[0]) ? (int)own : 0);
        foreach (var b in bar.Children.OfType<Border>().Where(b => b.Tag is int))
        {
            bool on = (int)b.Tag == now;
            b.Background = on ? PinkAt(255) : Brushes.Transparent;
            ((TextBlock)b.Child).Foreground = on ? B(255, 0x14, 0x0E, 0x1E) : B(0xD9);
        }
    }

    private static Border Button(string text, string tip, Action click, bool glyph = true, Brush? over = null)
    {
        var t = new TextBlock { Text = text, FontSize = 11.5, FontWeight = glyph ? FontWeights.Normal : FontWeights.SemiBold, Foreground = B(0xD9), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (glyph) t.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        var b = new Border { MinWidth = 26, Height = 24, CornerRadius = new CornerRadius(7), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = t, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
        over ??= B(0x20);
        b.MouseEnter += (_, _) => { if (b.Background == Brushes.Transparent) b.Background = over; };
        b.MouseLeave += (_, _) => { if (b.Background == over) b.Background = Brushes.Transparent; };
        b.MouseLeftButtonDown += (_, e) => e.Handled = true;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    /// <summary>Just added: it grows in.</summary>
    internal void Enter()
    {
        var s = new ScaleTransform();
        _root.RenderTransformOrigin = new Point(0.2, 0);
        _root.RenderTransform = s;
        var a = new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 } };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        _root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
    }

    internal BitmapSource? ShownAt(int i) => _cells[i].Shown;
    /// <summary>Being dragged: what's left in its place is faint.</summary>
    internal void Faint(int i, bool on) => _cells[i].Root.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 0.35 : 1, TimeSpan.FromMilliseconds(140)));

    internal Rect BoxOf(int i) => _cells[i].Pic.TransformToAncestor(this).TransformBounds(new Rect(_cells[i].Pic.RenderSize));

    /// <summary>The picture nearest to <paramref name="x"/> (in this element), and which side of it.</summary>
    internal (int Index, bool After) Beside(double x)
    {
        int i = Enumerable.Range(0, _cells.Count).MinBy(k => BoxOf(k) is var b ? Math.Max(b.Left - x, x - b.Right) : 0);
        var box = BoxOf(i);
        return (i, x > box.X + box.Width / 2);
    }

#if DEBUG
    internal (double W, double H)[] TestSizes => _cells.Select(c => (c.Pic.Width, c.Pic.Height)).ToArray();
    internal bool TestLoaded => _cells.Count > 0 && _cells.All(c => c.Shown != null);
    internal int[] TestPixels => _cells.Select(c => c.Shown?.PixelWidth ?? 0).ToArray();
    internal double TestBarTop => 8 + ((TransformGroup)((Border)_cells.First(c => c.Bar != null).Bar!.Parent).RenderTransform).Children[0].Value.OffsetY;
    internal string TestBarText => string.Concat(_cells.First(c => c.Bar != null).Bar!.Children.OfType<Border>().Where(b => b.Tag is int).Select(b => ((TextBlock)b.Child).Text + (b.Background == Brushes.Transparent ? "" : "*")));
    internal bool TestBar => _cells.Any(c => c.Bar != null);
#endif
}

/// <summary>A picture seen big over the note: it grows from where it was; a click or Esc takes it back there.</summary>
internal static class NotePeek
{
    private static (Grid Host, Grid Layer, Action Close)? _open;
    internal static bool IsOpen => _open != null;
    internal static void Close() => _open?.Close();

    /// <summary>Gone at once (another note opened, the island closed); from <paramref name="host"/> only, when given.</summary>
    public static void Drop(Grid? host = null)
    {
        if (_open is not { } o || host != null && o.Host != host) return;
        _open = null;
        o.Host.Children.Remove(o.Layer);
    }

    public static async void Open(Grid host, FrameworkElement from, BitmapSource shown, string path, double corner)
    {
        Drop();
        var start = from.TransformToVisual(host).TransformBounds(new Rect(from.RenderSize));
        const double Room = 22;
        // (never blown up past its own size)
        double real = NotePictures.SizeOf(path)?.Width ?? shown.PixelWidth, shape = (double)shown.PixelHeight / shown.PixelWidth;
        double w = Math.Min(Math.Max(real, start.Width), Math.Min(host.ActualWidth - Room * 2, (host.ActualHeight - Room * 2) / shape)), h = w * shape;
        if (w <= 0 || start.Width <= 0) return;
        var veil = new Border { Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x0C, 0x0A, 0x10)), CornerRadius = new CornerRadius(corner) };
        var move = new TranslateTransform();
        var brush = new ImageBrush(shown) { Stretch = Stretch.UniformToFill };
        var pic = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(10), Background = brush,
            RenderTransform = move, Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 8, Direction = 270, Opacity = 0.5 },
        };
        RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.HighQuality);
        var layer = new Grid { Children = { veil, pic }, Cursor = Cursors.Hand, ClipToBounds = true };
        if (host.ColumnDefinitions.Count > 0) Grid.SetColumnSpan(layer, host.ColumnDefinitions.Count);
        if (host.RowDefinitions.Count > 0) Grid.SetRowSpan(layer, host.RowDefinitions.Count);
        Panel.SetZIndex(layer, 900);
        host.Children.Add(layer);

        void Go(bool open)
        {
            var t = TimeSpan.FromMilliseconds(open ? 300 : 220);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            DoubleAnimation A(double a, double b) => new(open ? a : b, open ? b : a, t) { EasingFunction = ease };
            pic.BeginAnimation(FrameworkElement.WidthProperty, A(start.Width, w));
            pic.BeginAnimation(FrameworkElement.HeightProperty, A(start.Height, h));
            move.BeginAnimation(TranslateTransform.XProperty, A(start.X, (host.ActualWidth - w) / 2));
            move.BeginAnimation(TranslateTransform.YProperty, A(start.Y, (host.ActualHeight - h) / 2));
            var fade = A(0, 1);
            if (!open) fade.Completed += (_, _) => host.Children.Remove(layer);
            veil.BeginAnimation(UIElement.OpacityProperty, fade);
        }
        void OnKey(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) { e.Handled = true; Close(); } }
        void Close()
        {
            if (_open?.Layer != layer) return;
            _open = null;
            layer.IsHitTestVisible = false;
            Go(open: false);
        }
        // (a whole click: a double click opens it on its way down, and its "up" lands here)
        bool down = false;
        layer.MouseLeftButtonDown += (_, e) => e.Handled = down = true;
        layer.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (down) Close(); };
        host.PreviewKeyDown += OnKey;
        layer.Unloaded += (_, _) => host.PreviewKeyDown -= OnKey;
        _open = (host, layer, Close);
        Go(open: true);
        // the one in the note is shrunk: a sharper one takes its place
        if (await NotePictures.LoadAsync(path, 2560) is { } full && _open?.Layer == layer) brush.ImageSource = full;
    }
}
