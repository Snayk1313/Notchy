using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The settings window, in Notchy's look: a dark sidebar with the little eyes (they follow the mouse, blink
/// and smile when you turn something on), a search box and one category per feature, each in the colour of
/// its tab on the island. Built in code so it can be rebuilt on language change.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private static readonly Color Bg = Color.FromRgb(0x12, 0x13, 0x17);
    private static readonly Color Side = Color.FromRgb(0x0B, 0x0C, 0x0F);
    private static readonly Color Ink = Color.FromRgb(0x14, 0x0E, 0x1E); // text on a coloured fill

    private static AppSettings S => AppSettings.Current;

    /// <summary>A category: key, icon, whether the icon is a symbol (✻), colour.</summary>
    private sealed record Category(string Key, string Glyph, bool Symbol, Color Color);

    private static readonly Category[] Categories =
    {
        new("general", "", false, Color.FromRgb(0xE6, 0xE6, 0xEE)),
        new("look", "", false, Color.FromRgb(0xA7, 0x8B, 0xFA)),
        new("place", "", false, Color.FromRgb(0x7E, 0xE0, 0xC8)),
        new("notif", "\uEA8F", false, Color.FromRgb(0xFF, 0x7A, 0x7A)),
        new("sounds", "", false, Color.FromRgb(0xFF, 0xD3, 0x6B)),
        new("music", "", false, Color.FromRgb(0xFF, 0x7E, 0xB6)),
        new("calendar", "\uE787", false, Color.FromRgb(0x7C, 0xC8, 0xFF)),
        new("clock", "\uE121", false, Color.FromRgb(0x6F, 0xD6, 0xE8)),
        new("focus", "", false, Color.FromRgb(0xB7, 0x9C, 0xFF)),
        new("files", "", false, Color.FromRgb(0x5E, 0xD6, 0x7D)),
        new("clip", "\uE77F", false, Color.FromRgb(0x8F, 0xB8, 0xFF)),
        new("claude", "✻", true, Color.FromRgb(0xE8, 0x82, 0x5F)),
        new("chat", "", false, Color.FromRgb(0xFF, 0xAA, 0x4C)),
        new("about", "", false, Color.FromRgb(0x9A, 0xA3, 0xB5)),
    };

    /// <summary>Something was switched on: the sidebar's eyes smile for a moment.</summary>
    public static event Action? Cheer;

    private readonly StackPanel _sideItems = new();
    private readonly ContentControl _pageHost = new();
    private readonly ScrollViewer _scroll;
    private readonly Dictionary<string, (Border item, Border tile, Border glow, TextBlock icon, TextBlock text)> _side = new();
    private string _page = "general";
    // the selected category's highlight: one shape that slides from one to the other
    private readonly TranslateTransform _sideMarkMove = new();
    private readonly SolidColorBrush _sideMarkBrush = new(Colors.Transparent);
    private readonly Border _sideMark = new() { CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Top, Height = 0, IsHitTestVisible = false };
    private bool _sideMarkPlaced;
    private Color _accent = Categories[0].Color;
    private TextBlock? _sideSub, _searchHint;
    private TextBox? _search;
    private string _lang = AppSettings.Current.Language;

    // the sidebar's eyes
    private readonly TranslateTransform _eyesLook = new();
    private readonly ScaleTransform _eyesBlink = new(1, 1), _eyesSquash = new(1, 1);
    private readonly EyeFlip _eyesFlip = new();
    private readonly List<Rectangle> _eyes = new();
    private readonly List<Path> _smiles = new();
    private const double SideGlowRoom = 8, EyesFollowSeconds = 0.06, EyesMaxFrameSeconds = 0.05;
    private readonly DropShadowEffect _eyesGlow = new() { ShadowDepth = 0, BlurRadius = 8, Opacity = 0.9 };
    private TimeSpan _eyesLastFrame;
    private FrameworkElement? _eyesPill;
    private DateTime _joyUntil;

    // search: while a page is built for the results, every row is collected here
    private List<(Grid row, string text)>? _collect;

    // the "Sobre" page's update row: repainted whenever Updater changes
    private Action? _paintUpdate;
    private UpdatePhase _lastUpdatePhase = Updater.Phase;

    /// <summary>Everything is drawn this much bigger, for comfortable reading.</summary>
    private const double Scale = 1.2;

    public SettingsWindow(bool setup = false)
    {
        _setup = setup;
        Title = "Notchy";
        var area = SystemParameters.WorkArea;
        Width = Math.Min((setup ? 700 : 920) * Scale, area.Width - 40);
        Height = Math.Min((setup ? 650 : 690) * Scale, area.Height - 40);
        MinWidth = 680;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Bg);
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        Foreground = Brushes.White;
        UseLayoutRounding = true;
        Icon = TrayIconFactory.CreateImage(64); // same icon as the tray

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 40 * Scale,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });

        var root = new Grid { Background = new SolidColorBrush(Bg) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(228) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        // ---- sidebar
        var side = new Border { Background = new SolidColorBrush(Side), BorderBrush = new SolidColorBrush(Color.FromArgb(0x10, 255, 255, 255)), BorderThickness = new Thickness(0, 0, 1, 0) };
        var sideGrid = new Grid { Margin = new Thickness(12, 18, 12, 14) };
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sideGrid.RowDefinitions.Add(new RowDefinition());
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sideGrid.Children.Add(setup ? SetupBrand() : Brand());
        if (!setup)
        {
            var search = SearchBox();
            Grid.SetRow(search, 1);
            sideGrid.Children.Add(search);
        }
        // (the scroll area clips at its own edge: this extra room keeps the selected icon's glow whole, and nothing moves on screen)
        _sideItems.Margin = new Thickness(SideGlowRoom, SideGlowRoom, SideGlowRoom, 0);
        var sideLayers = new Grid();
        _sideMark.Margin = new Thickness(SideGlowRoom, SideGlowRoom, SideGlowRoom, 0);
        sideLayers.Children.Add(_sideMark);
        sideLayers.Children.Add(_sideItems);
        var itemsScroll = new GlideScrollViewer { Content = sideLayers, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FocusVisualStyle = null,
            Margin = new Thickness(-SideGlowRoom, -SideGlowRoom, -SideGlowRoom, 0) };
        ScrollPolish.Fade(itemsScroll, horizontal: false);
        ScrollPolish.Glow(itemsScroll);
        Grid.SetRow(itemsScroll, 2);
        sideGrid.Children.Add(itemsScroll);
        var version = new TextBlock { Text = "Notchy " + Updater.CurrentVersion, FontSize = 10.5, Foreground = Dim(0x44), Margin = new Thickness(10, 8, 0, 0) };
        Grid.SetRow(version, 3);
        if (!setup) sideGrid.Children.Add(version);
        side.Child = sideGrid;
        root.Children.Add(side);

        // ---- content
        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        content.RowDefinitions.Add(new RowDefinition());
        _scroll = new GlideScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _pageHost,
            FocusVisualStyle = null
        };
        // The scroll area clips at its own edge, so the margins go inside it: the glows have room and nothing moves on screen
        Grid.SetRowSpan(_scroll, 2);
        // The page scrolls only below the window buttons' band (they have no background: it showed through them),
        // and fades out at that edge instead of being cut. The page itself starts where it always did.
        const double ScrollTop = 24;
        _scroll.Margin = new Thickness(0, ScrollTop, 0, 0);
        _pageHost.Margin = new Thickness(34, 40 - ScrollTop, 34, 30);
        ScrollPolish.Fade(_scroll, horizontal: false); // (fades at the top once scrolled, and at the bottom while there's more)
        ScrollPolish.Glow(_scroll);
        _scroll.Loaded += (_, _) =>
        {
            // ...and the scroll bar starts under the band too
            if (_scroll.Template?.FindName("PART_VerticalScrollBar", _scroll) is FrameworkElement bar) bar.Margin = new Thickness(-10, 40 - ScrollTop, 0, 0);
        };
        content.Children.Add(_scroll);
        if (setup)
        {
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_setupFoot, 2);
            content.Children.Add(_setupFoot);
            content.Children.Insert(0, BuildSetupAura());
            content.ClipToBounds = true;
            BuildSetupFoot();
        }
        Grid.SetColumn(content, 1);
        root.Children.Add(content);

        root.LayoutTransform = new ScaleTransform(Scale, Scale);

        // (minimize / maximize / close stay at the standard Windows size, outside the scaled area)
        var outer = new Grid { Background = new SolidColorBrush(Bg) };
        outer.Children.Add(root);
        outer.Children.Add(CaptionButtons());
        Content = outer;

        BuildSidebar();
        ShowPage("general", animate: false);

        AppSettings.Changed += OnSettingsChanged;
        if (Island?.Calendar is { } calendar) calendar.ExternalsChanged += OnExternalsChanged;
        Cheer += OnCheer;
        Updater.Changed += OnUpdaterChanged;
        CompositionTarget.Rendering += OnEyesFrame;
        if (setup) InitSetup();
        Closed += (_, _) =>
        {
            AppSettings.Changed -= OnSettingsChanged;
            if (Island?.Calendar is { } calendar) calendar.ExternalsChanged -= OnExternalsChanged;
            Cheer -= OnCheer;
            Updater.Changed -= OnUpdaterChanged;
            CompositionTarget.Rendering -= OnEyesFrame;
        };
    }

    private void OnUpdaterChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (Updater.Phase == UpdatePhase.Ready && _lastUpdatePhase == UpdatePhase.Downloading) RaiseCheer();
        _lastUpdatePhase = Updater.Phase;
        _paintUpdate?.Invoke();
    });

    private void OnSettingsChanged()
    {
        if (_lang == S.Language) return;
        _lang = S.Language;
        AfterSlide(() =>
        {
            BuildSidebar();
            ShowPage(_page, animate: false);
        });
    }

    /// <summary>Redraws that follow a choice wait for the selector's highlight to finish sliding (or it never shows).</summary>
    private async void AfterSlide(Action redraw)
    {
        await System.Threading.Tasks.Task.Delay(320);
        redraw();
    }

    // =====================================================================================
    // sidebar
    // =====================================================================================

    /// <summary>The little island with its eyes, and the name.</summary>
    private UIElement Brand()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 16) };
        var eyes = new Grid();
        var look = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = _eyesLook };
        for (int i = 0; i < 2; i++)
        {
            var cell = new Grid { Width = 9, Height = 12, Margin = new Thickness(2, 0, 2, 0), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _eyesSquash };
            var eye = new Rectangle { Width = 6, Height = 10, RadiusX = 3, RadiusY = 3, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _eyesBlink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var smile = new Path
            {
                Data = Geometry.Parse("M0,6 Q4.5,0 9,6"), StrokeThickness = 2.2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            cell.Children.Add(eye);
            cell.Children.Add(smile);
            look.Children.Add(cell);
            _eyes.Add(eye);
            _smiles.Add(smile);
        }
        // on the part that stays still: an element with an effect moves in whole pixels, so the eyes would go in little jumps
        eyes.Effect = _eyesGlow;
        eyes.Children.Add(look);
        var pill = new Border
        {
            Width = 56, Height = 26, CornerRadius = new CornerRadius(13), Background = Brushes.Black,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)), BorderThickness = new Thickness(1), Child = eyes
        };
        _eyesPill = pill;
        row.Children.Add(pill);
        var texts = new StackPanel { Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = "Notchy", FontSize = 15, FontWeight = FontWeights.Bold });
        _sideSub = new TextBlock { FontSize = 11, Foreground = Dim(0x77) };
        texts.Children.Add(_sideSub);
        row.Children.Add(texts);
        WindowChrome.SetIsHitTestVisibleInChrome(row, false);
        PaintEyes();
        return row;
    }

    private void PaintEyes() => PaintEyes(_accent);

    private void PaintEyes(Color color)
    {
        _eyeTint = color;
        var b = new SolidColorBrush(color);
        foreach (var e in _eyes) e.Fill = b;
        foreach (var s in _smiles) s.Stroke = b;
        _eyesGlow.Color = color;
    }

    private void OnCheer()
    {
        _joyUntil = DateTime.Now.AddMilliseconds(750);
        if (_setup) Island?.SetupCheer();
    }

    /// <summary>Eyes follow the mouse, blink now and then, and smile (^ ^) for a moment after something's turned on.</summary>
    private void OnEyesFrame(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs frame || frame.RenderingTime == _eyesLastFrame) return; // (raised more than once per frame sometimes)
        double seconds = Math.Min((frame.RenderingTime - _eyesLastFrame).TotalSeconds, EyesMaxFrameSeconds);
        _eyesLastFrame = frame.RenderingTime;
        AnimateEyes(seconds);
        if (_setup) SetupArtFrame(seconds);
    }

    private void AnimateEyes(double seconds)
    {
        if (_eyesPill == null || !IsVisible) return;
        var now = DateTime.Now;
        bool happy = now < _happyUntil, squeeze = now < _squeezeUntil, relief = now < _reliefUntil;
        // a dangerous row is waiting: red; just confirmed: green; otherwise the page's colour
        var tint = _alarm || squeeze ? DangerRed : happy ? HappyGreen : _accent;
        if (tint != _eyeTint) PaintEyes(tint);
        var (shape, squash) = _eyesFlip.Step(now < _joyUntil || happy ? 1 : 0, seconds);
        bool joy = shape == 1;
        _eyesSquash.ScaleY = squash;
        foreach (var e in _eyes) e.Visibility = joy ? Visibility.Collapsed : Visibility.Visible;
        foreach (var s in _smiles) s.Visibility = joy ? Visibility.Visible : Visibility.Collapsed;
        double tx = 0, ty = 0;
        try
        {
            var c = _eyesPill.PointToScreen(new Point(_eyesPill.ActualWidth / 2, _eyesPill.ActualHeight / 2));
            Native.GetCursorPos(out var p);
            tx = Math.Clamp((p.X - c.X) / 320, -1, 1) * 4;
            ty = Math.Clamp((p.Y - c.Y) / 320, -1, 1) * 2.5;
        }
        catch
        {
            // not on screen yet
        }
        if (_alarm) (tx, ty) = (3, 2.5); // staring at the row that's waiting, down and to the right
        double follow = 1 - Math.Exp(-seconds / EyesFollowSeconds); // the same speed at any frame rate
        _lookX += (tx - _lookX) * follow;
        _lookY += (ty - _lookY) * follow;
        // scared: a small tremble on top of the look
        _eyesLook.X = _lookX + (_alarm ? (Random.Shared.NextDouble() - 0.5) * 1.2 : 0);
        _eyesLook.Y = _lookY + (_alarm ? (Random.Shared.NextDouble() - 0.5) * 1.0 : 0);
        double t = Environment.TickCount64 / 1000.0;
        double wide = _alarm ? 1.3 : 1;
        _eyesBlink.ScaleX = wide;
        _eyesBlink.ScaleY = squeeze ? 0.18 : relief ? 0.3 : _alarm ? wide : t % 4.3 < 0.13 ? 0.15 : 1;
    }

    // the sidebar's eyes reacting to a dangerous row (ConfirmRow)
    private static readonly Color DangerRed = Color.FromRgb(0xFF, 0x6B, 0x6B), HappyGreen = Color.FromRgb(0x5E, 0xD6, 0x7D);
    private Color _eyeTint;
    private double _lookX, _lookY;
    private bool _alarm;
    private DateTime _reliefUntil, _squeezeUntil, _happyUntil;
    private Action<bool>? _alarmCancel; // (sigh) — false when the page just changed under it

    private UIElement SearchBox()
    {
        var grid = new Grid();
        _search = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White, CaretBrush = Brushes.White,
            FontSize = 12.5, Padding = new Thickness(26, 7, 8, 7), FocusVisualStyle = null, VerticalContentAlignment = VerticalAlignment.Center
        };
        _searchHint = new TextBlock { FontSize = 12.5, Foreground = Dim(0x55), Margin = new Thickness(28, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var glass = new TextBlock
        {
            Text = "", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 11.5, Foreground = Dim(0x77),
            Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        };
        grid.Children.Add(_search);
        grid.Children.Add(_searchHint);
        grid.Children.Add(glass);
        _search.TextChanged += (_, _) =>
        {
            _searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            string q = _search.Text.Trim();
            if (q.Length == 0) ShowPage(_page, animate: false);
            else ShowResults(q);
        };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            _search.Text = "";
            e.Handled = true;
        };
        var box = new FieldBox(grid, Categories[0].Color, search: true) { Margin = new Thickness(2, 0, 2, 12) };
        WindowChrome.SetIsHitTestVisibleInChrome(box, true);
        return box;
    }

    private UIElement CaptionButtons()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        panel.Children.Add(Caption("", () => WindowState = WindowState.Minimized));
        panel.Children.Add(Caption("", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized));
        panel.Children.Add(Caption("", Close, close: true));
        if (_setup) panel.Children.RemoveAt(1); // the assistant has a fixed size: no maximize
        return panel;
    }

    private UIElement Caption(string glyph, Action action, bool close = false)
    {
        var b = new Border { Width = 46, Height = 34, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        b.Child = new TextBlock
        {
            Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 10, Foreground = Dim(0xCC),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(close ? Color.FromRgb(0xC4, 0x2B, 0x1C) : Color.FromArgb(0x1A, 255, 255, 255));
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => action();
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        return b;
    }

    private void BuildSidebar()
    {
        if (_setup)
        {
            BuildSetupSidebar();
            return;
        }
        if (_sideSub != null) _sideSub.Text = Loc.T("set.title");
        if (_searchHint != null) _searchHint.Text = Loc.T("s.search");
        _sideItems.Children.Clear();
        _side.Clear();
        foreach (var c in Categories) AddSide(c);
        HighlightSide();
    }

    private void AddSide(Category c)
    {
        var icon = new TextBlock
        {
            Text = c.Glyph, FontFamily = c.Symbol ? new FontFamily("Segoe UI Symbol") : (FontFamily)Application.Current.FindResource("IconFont"),
            FontSize = c.Symbol ? 13.5 : 12.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var tile = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(8), Child = TargetIcon.Show(icon) };
        // the selected tile glows: a plain shape behind it carries the glow (the icon stays crisp)
        var glow = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(c.Color), Opacity = 0,
            Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Opacity = 0.7, Color = c.Color }
        };
        var tileHost = new Grid();
        tileHost.Children.Add(glow);
        tileHost.Children.Add(tile);
        var text = new TextBlock { Text = Loc.T("s.page." + c.Key), FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(tileHost);
        row.Children.Add(text);

        // (a breath before each group: alerts, features, assistants, about)
        double gap = c.Key is "notif" or "music" or "claude" or "about" ? 10 : 1;
        var item = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, gap, 0, 1), Cursor = Cursors.Hand, Background = Brushes.Transparent, Child = row };
        item.MouseEnter += (_, _) => { if (_page != c.Key || Searching) item.Background = new SolidColorBrush(Color.FromArgb(0x0C, 255, 255, 255)); };
        item.MouseLeave += (_, _) => HighlightSide();
        item.MouseLeftButtonUp += (_, _) =>
        {
            SoundService.Play(Sfx.Click);
            if (_search != null && _search.Text.Length > 0) _search.Text = "";
            if (_page != c.Key) ShowPage(c.Key);
        };
        _sideItems.Children.Add(item);
        _side[c.Key] = (item, tile, glow, icon, text);
    }

    private bool Searching => _search != null && _search.Text.Trim().Length > 0;

    private void HighlightSide()
    {
        foreach (var c in Categories)
        {
            if (!_side.TryGetValue(c.Key, out var s)) continue;
            bool sel = c.Key == _page && !Searching;
            s.item.Background = Brushes.Transparent; // (the selected one's colour is the mark behind it)
            s.tile.Background = new SolidColorBrush(sel ? c.Color : Color.FromArgb(0x2E, c.Color.R, c.Color.G, c.Color.B));
            s.icon.Foreground = new SolidColorBrush(sel ? Ink : c.Color);
            s.text.Foreground = sel ? Brushes.White : Dim(0xB0);
            s.glow.BeginAnimation(OpacityProperty, new DoubleAnimation(sel ? 1 : 0, TimeSpan.FromMilliseconds(220)));
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(MoveSideMark));
    }

    private void MoveSideMark()
    {
        _sideMark.Background = _sideMarkBrush;
        _sideMark.RenderTransform = _sideMarkMove;
        if (Searching || _setup || !_side.TryGetValue(_page, out var s) || s.item.ActualHeight < 1)
        {
            _sideMarkBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Colors.Transparent, TimeSpan.FromMilliseconds(160)));
            return;
        }
        var c = Categories.First(x => x.Key == _page).Color;
        double y = s.item.TranslatePoint(new Point(0, 0), _sideItems).Y;
        _sideMark.Height = s.item.ActualHeight;
        var time = TimeSpan.FromMilliseconds(_sideMarkPlaced ? 300 * Math.Max(0.3, S.SpeedFactor) : 0);
        _sideMarkPlaced = true;
        _sideMarkMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, time) { EasingFunction = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut } });
        _sideMarkBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x26, c.R, c.G, c.B), time));
    }

    // =====================================================================================
    // pages
    // =====================================================================================

    public void ShowPage(string key) => ShowPage(key, animate: true);

    private void ShowPage(string key, bool animate)
    {
        if (_setup)
        {
            ShowSetupStep(animate);
            return;
        }
        key = key switch { "island" => "look", "spotify" => "music", _ => key }; // old names
        if (Categories.All(c => c.Key != key)) key = "general";
        _alarmCancel?.Invoke(false);
        _page = key;
        _accent = Categories.First(c => c.Key == key).Color;
        PaintEyes();
        HighlightSide();
        var page = BuildPage(key);
        _pageHost.Content = page;
        _scroll.ScrollToTop();
        if (animate) Appear(page);
    }

    private StackPanel BuildPage(string key) => key switch
    {
        "look" => LookPage(),
        "place" => PlacePage(),
        "notif" => NoticesPage(),
        "calendar" => CalendarPage(),
        "music" => MusicPage(),
        "claude" => ClaudePage(),
        "chat" => ChatPage(),
        "focus" => FocusPage(),
        "clock" => ClockPage(),
        "clip" => ClipPage(),
        "files" => FilesPage(),
        "sounds" => SoundsPage(),
        "about" => AboutPage(),
        _ => GeneralPage()
    };

    private static void Appear(FrameworkElement page)
    {
        var tt = new TranslateTransform();
        page.RenderTransform = tt;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
    }

    /// <summary>Every page's rows that mention the text, grouped by page.</summary>
    private void ShowResults(string q)
    {
        HighlightSide();
        var keep = _accent;
        var p = new StackPanel { MaxWidth = 760 };
        p.Children.Add(Header("", false, Color.FromArgb(0x30, 255, 255, 255), Loc.T("s.results"), Loc.F("s.results.for", q), whiteIcon: true));
        int found = 0;
        foreach (var c in Categories)
        {
            _accent = c.Color;
            _collect = new List<(Grid, string)>();
            BuildPage(c.Key);
            var hits = _collect.Where(r => r.text.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
            _collect = null;
            if (hits.Count == 0) continue;
            found += hits.Count;
            var label = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 18, 0, 7) };
            label.Children.Add(TargetIcon.Show(new TextBlock
            {
                Text = c.Glyph, FontFamily = c.Symbol ? new FontFamily("Segoe UI Symbol") : (FontFamily)Application.Current.FindResource("IconFont"),
                FontSize = 11, Foreground = new SolidColorBrush(c.Color), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0)
            }));
            label.Children.Add(new TextBlock { Text = Loc.T("s.page." + c.Key), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(c.Color), VerticalAlignment = VerticalAlignment.Center }); // (like the sections' titles)
            p.Children.Add(label);
            var rows = new StackPanel();
            p.Children.Add(CardOf(rows));
            foreach (var (row, _) in hits)
            {
                if (row.Parent is Panel parent) parent.Children.Remove(row);
                AddToCard(rows, row);
            }
        }
        _accent = keep;
        if (found == 0)
            p.Children.Add(new TextBlock { Text = Loc.T("s.nothing") + " 👀", FontSize = 13, Foreground = Dim(0x66), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 50, 0, 0) });
        _pageHost.Content = p;
        _scroll.ScrollToTop();
        p.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(170)));
    }

    private StackPanel Page(string key)
    {
        var c = Categories.First(x => x.Key == key);
        var p = new StackPanel { MaxWidth = 760 };
        p.Children.Add(Header(c.Glyph, c.Symbol, c.Color, Loc.T("s.page." + key), Loc.T("s.page." + key + ".sub")));
        return p;
    }

    private UIElement Header(string glyph, bool symbol, Color color, string title, string subtitle, bool whiteIcon = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 6) };
        var tile = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(color),
            Child = TargetIcon.Show(new TextBlock
            {
                Text = glyph, FontFamily = symbol ? new FontFamily("Segoe UI Symbol") : (FontFamily)Application.Current.FindResource("IconFont"),
                FontSize = symbol ? 19 : 17, Foreground = whiteIcon ? Brushes.White : new SolidColorBrush(Ink),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            })
        };
        var glow = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(color), Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 20, Opacity = whiteIcon ? 0 : 0.55, Color = color } };
        var host = new Grid();
        host.Children.Add(glow);
        host.Children.Add(tile);
        row.Children.Add(host);
        var texts = new StackPanel { Margin = new Thickness(13, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.Bold });
        texts.Children.Add(new TextBlock { Text = subtitle, FontSize = 12.5, Foreground = Dim(0x80), Margin = new Thickness(0, 1, 0, 0) });
        row.Children.Add(texts);
        return row;
    }

    private StackPanel Section(StackPanel page, string? title = null)
    {
        if (title != null)
        {
            // the group's title in a light tint of the page's colour, and a thin line running from it and fading out to the right
            var tint = Color.FromRgb((byte)(_accent.R * 0.7 + 255 * 0.3), (byte)(_accent.G * 0.7 + 255 * 0.3), (byte)(_accent.B * 0.7 + 255 * 0.3));
            var head = new Grid { Margin = new Thickness(4, 24, 0, 8), Tag = new GlideKey("sec:" + title) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(tint), VerticalAlignment = VerticalAlignment.Center });
            var line = new Border
            {
                Height = 1, Margin = new Thickness(10, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = new LinearGradientBrush(Color.FromArgb(0x1A, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 0)
            };
            Grid.SetColumn(line, 1);
            head.Children.Add(line);
            page.Children.Add(head);
        }
        else page.Children.Add(new Border { Height = 12 });
        var rows = new StackPanel();
        page.Children.Add(CardOf(rows));
        return rows;
    }

    private static Border CardOf(StackPanel rows) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(0x08, 255, 255, 255)), CornerRadius = new CornerRadius(14),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x0E, 255, 255, 255)), BorderThickness = new Thickness(1), Child = rows
    };

    private static void AddToCard(StackPanel card, Grid row)
    {
        if (card.Children.Count > 0)
            card.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x0B, 255, 255, 255)), Margin = new Thickness(16, 0, 16, 0) });
        card.Children.Add(row);
    }

    /// <summary>A row: title, description (returned, so it can change) and the control on the right.</summary>
    /// <param name="below">The control under the texts instead of beside them (a wide one in a narrow page).</param>
    private TextBlock Row(StackPanel section, string title, string desc, UIElement control, bool sub = false, bool below = false)
    {
        var g = new Grid { Margin = new Thickness(sub ? 34 : 16, 11, 16, 11), MinHeight = 32 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (below)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, below ? 0 : 20, 0) };
        texts.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var d = new TextBlock { Text = desc, FontSize = 11.5, Foreground = Dim(0x80), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), LineHeight = 16 };
        if (string.IsNullOrEmpty(desc)) d.Visibility = Visibility.Collapsed;
        texts.Children.Add(d);
        g.Children.Add(texts);
        if (control is FrameworkElement fe)
        {
            fe.VerticalAlignment = VerticalAlignment.Center;
            if (below)
            {
                fe.HorizontalAlignment = HorizontalAlignment.Left;
                fe.Margin = new Thickness(0, 10, 0, 0);
            }
        }
        if (below)
        {
            Grid.SetRow(control, 1);
            Grid.SetColumnSpan(texts, 2);
        }
        else Grid.SetColumn(control, 1);
        g.Children.Add(control);
        g.Tag = new GlideKey("row:" + title);
        if (section.Children.Count == 0 && section.Parent is Border card) card.Tag = new GlideKey("card:" + title); // (a card is known by its first row)
        AddToCard(section, g);
        _collect?.Add((g, title + " " + desc));
        return d;
    }

    private static MainWindow? Island => Application.Current.MainWindow as MainWindow;

    // ------------------------------------------------------------------ Geral

    private StackPanel GeneralPage()
    {
        var p = Page("general");
        var main = Section(p);
        Row(main, Loc.T("gen.language"), Loc.T("s.language.d"),
            Segmented(new[] { ("pt", "Português"), ("en", "English") }, S.Language, v => { S.Language = v; Loc.Language = v; }));
        Row(main, Loc.T("s.startup"), Loc.T("s.startup.d"), new Switch(StartupManager.IsEnabled, StartupManager.SetEnabled, _accent));
        Row(main, Loc.T("s.game"), Loc.T("s.game.d"), Toggle(S.GameMode, v => S.GameMode = v));
        Row(main, Loc.T("s.setup.redo"), Loc.T("s.setup.redo.d"), ActionButton(Loc.T("s.setup.redo.b"), App.OpenSetup));
        return p;
    }

    // ------------------------------------------------------------------ Aparência

    private StackPanel LookPage()
    {
        var p = Page("look");
        var island = Section(p, Loc.T("s.sec.island"));
        Row(island, Loc.T("s.size"), Loc.T("s.size.d"),
            Segmented(new[] { (IslandSize.Compact, Loc.T("isl.size.compact")), (IslandSize.Normal, Loc.T("isl.size.normal")), (IslandSize.Large, Loc.T("isl.size.large")) },
                S.Size, v => S.Size = v));
        Row(island, Loc.T("s.style"), Loc.T("s.style.d"),
            Segmented(new[] { (IslandStyle.Attached, Loc.T("isl.style.attached")), (IslandStyle.Floating, Loc.T("isl.style.floating")) }, S.Style, v => S.Style = v));
        Row(island, Loc.T("s.glass"), Loc.T("s.glass.d"), new Switch(S.BlurEnabled, v =>
        {
            S.BlurEnabled = v;
            AppSettings.Commit();
            AfterSlide(Rebuild);
        }, _accent));
        if (S.BlurEnabled)
        {
            Row(island, Loc.T("s.blur"), Loc.T("s.blur.d"), Slider(S.BlurIntensity, 0, 100, v => S.BlurIntensity = v, "%"), sub: true);
            Row(island, Loc.T("s.tint"), Loc.T("s.tint.d"), Slider(S.BlurTint, 0, 100, v => S.BlurTint = v, "%"), sub: true);
        }
        else Row(island, Loc.T("s.see"), Loc.T("s.see.d"), Slider(S.SeeThrough, 0, 85, v => S.SeeThrough = v, "%"));
        Row(island, Loc.T("s.shadow"), Loc.T("s.shadow.d"), Toggle(S.IslandShadow, v => S.IslandShadow = v));

        var colors = Section(p, Loc.T("s.sec.colors"));
        Row(colors, Loc.T("s.glow"), Loc.T("s.glow.d"),
            Segmented(new[] { (0, Loc.T("off")), (1, Loc.T("isl.glow.subtle")), (2, Loc.T("isl.glow.medium")), (3, Loc.T("isl.glow.strong")) }, S.GlowLevel, v => S.GlowLevel = v));
        Row(colors, Loc.T("s.gradient"), Loc.T("s.gradient.d"), Slider(S.GradientStrength, 0, 100, v => S.GradientStrength = v, "%"));

        var eyes = Section(p, Loc.T("s.sec.eyes"));
        Row(eyes, Loc.T("s.eyecolor"), Loc.T("s.eyecolor.d"), EyeSwatches());
        Row(eyes, Loc.T("s.eyealbum"), Loc.T("s.eyealbum.d"), Toggle(S.EyesUseAlbumColor, v => S.EyesUseAlbumColor = v));
        Row(eyes, Loc.T("s.lively"), Loc.T("s.lively.d"), Toggle(S.LivelyEyes, v => S.LivelyEyes = v));
        var intro = new StackPanel { Orientation = Orientation.Horizontal };
        var watch = ActionButton(Loc.T("isl.intro.b"), () => Island?.PlayIntro());
        watch.Margin = new Thickness(0, 0, 10, 0);
        intro.Children.Add(watch);
        intro.Children.Add(Toggle(S.IntroAnimation, v => S.IntroAnimation = v));
        Row(eyes, Loc.T("s.intro"), Loc.T("s.intro.d"), intro);

        var behave = Section(p, Loc.T("s.sec.behave"));
        Row(behave, Loc.T("s.open"), Loc.T("s.open.d"),
            Segmented(new[] { (OpenMode.Hover, Loc.T("isl.open.hover")), (OpenMode.Click, Loc.T("isl.open.click")) }, S.Open, v => S.Open = v));
        Row(behave, Loc.T("s.speed"), Loc.T("s.speed.d"),
            Segmented(new[] { (AnimSpeed.Fast, Loc.T("gen.speed.fast")), (AnimSpeed.Normal, Loc.T("gen.speed.normal")), (AnimSpeed.Smooth, Loc.T("gen.speed.smooth")) }, S.Speed, v => S.Speed = v));
        return p;
    }

    /// <summary>Redraws the page as it is, at the same scroll position (after an option shows or hides others).</summary>
    private void Rebuild()
    {
        double offset = _scroll.VerticalOffset;
        if (Searching) ShowResults(_search!.Text.Trim());
        else
        {
            // rows that appear or go (an option that shows others, the next step of a wizard): the rest glides to its place
            var before = _pageHost.Content is FrameworkElement old && !_setup ? ListGlide.Snap(old) : null;
            ShowPage(_page, animate: false);
            if (before != null && _pageHost.Content is FrameworkElement now) ListGlide.Play(now, before, 280 * Math.Max(0, S.SpeedFactor));
        }
        _scroll.ScrollToVerticalOffset(offset);
    }

    private static readonly string[] EyePresets = { "#FFFFFF", "#B8F5D0", "#FFB070", "#FF8FC8", "#7FE3FF", "#C4B0FF", "#FFE27A" };

    private UIElement EyeSwatches()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        bool manual = !S.EyesUseAlbumColor;

        void Pick(string hex)
        {
            S.EyeColor = hex;
            S.EyesUseAlbumColor = false;
            AppSettings.Commit();
            if (_setup) PaintSwatches();
            else Dispatcher.InvokeAsync(Rebuild);
        }

        _swatches.Clear();
        foreach (var hex in EyePresets)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            bool selected = manual && string.Equals(S.EyeColor, hex, StringComparison.OrdinalIgnoreCase);
            var dot = new Ellipse
            {
                Width = 20, Height = 20, Fill = new SolidColorBrush(color),
                Stroke = new SolidColorBrush(selected ? Colors.White : Color.FromArgb(0x30, 255, 255, 255)), StrokeThickness = selected ? 2.5 : 1,
                Margin = new Thickness(3, 0, 3, 0), Cursor = Cursors.Hand, ToolTip = hex
            };
            if (selected) dot.Effect = new DropShadowEffect { Color = color, ShadowDepth = 0, BlurRadius = 10, Opacity = 0.9 };
            dot.MouseLeftButtonUp += (_, _) => { SoundService.Play(Sfx.Toggle); Cheer?.Invoke(); Pick(hex); };
            panel.Children.Add(dot);
            _swatches.Add((dot, hex));
        }
        if (_setup) PrepareSwatches();

        bool custom = manual && Array.FindIndex(EyePresets, h => string.Equals(h, S.EyeColor, StringComparison.OrdinalIgnoreCase)) < 0;
        Button? customButton = null;
        customButton = ActionButton("+", () => OpenEyePicker(customButton!, Pick));
        customButton.ToolTip = Loc.T("eye.custom");
#if DEBUG
        _eyePlus = customButton;
#endif
        customButton.Padding = new Thickness(9, 3, 9, 3);
        if (custom)
        {
            var c = (Color)ColorConverter.ConvertFromString(S.EyeColor);
            customButton.Background = new SolidColorBrush(Color.FromArgb(0x50, c.R, c.G, c.B));
        }
        panel.Children.Add(customButton);
        return panel;
    }

    // ------------------------------------------------------------------ Notificações, Calendário e clima

    private StackPanel NoticesPage()
    {
        var p = Page("notif");
        NotifyRows(p);
        return p;
    }

    private StackPanel CalendarPage()
    {
        var p = Page("calendar");
        var calendar = Section(p, Loc.T("s.sec.calendar"));
        Row(calendar, Loc.T("s.calholidays"), Loc.T("s.calholidays.d"), Toggle(S.CalendarHolidays, v => S.CalendarHolidays = v));
        if (Island?.Calendar is { } connected) ExternalCalendarRowsInto(calendar, connected);
        WeatherRows(Section(p, Loc.T("s.sec.weather")));
        return p;
    }

    // ------------------------------------------------------------------ Música (+ Spotify)

    private StackPanel MusicPage()
    {
        var p = Page("music");
        var main = Section(p);
        Row(main, Loc.T("s.lyrics"), Loc.T("s.lyrics.d"), Toggle(S.LyricsEnabled, v => S.LyricsEnabled = v));
        Row(main, Loc.T("s.musiccolor"), Loc.T("s.musiccolor.d"), Toggle(S.MusicColor, v => S.MusicColor = v));

        var sp = Section(p, Loc.T("s.sec.spotify"));
        var spotify = Island?.Spotify;
        bool connected = spotify?.IsConnected == true;
        var account = new StackPanel { Orientation = Orientation.Horizontal };
        account.Children.Add(StatusDot(connected ? Color.FromRgb(0x1D, 0xB9, 0x54) : Color.FromRgb(0x66, 0x66, 0x6E), Loc.T(connected ? "sp.status.on" : "sp.status.off")));
        TextBlock? accountDesc = null;
        if (!connected)
        {
            account.Children.Add(ActionButton(Loc.T("sp.connect"), async () =>
            {
                if (spotify == null) return;
                if (accountDesc != null) accountDesc.Text = Loc.T("sp.waiting");
                var (ok, msg) = await spotify.ConnectAsync();
                if (accountDesc != null) accountDesc.Text = msg;
                if (ok) Rebuild();
            }, primary: true, icon: IconLink));
        }
        else account.Children.Add(ActionButton(Loc.T("sp.disconnect"), () => { spotify?.Disconnect(); Rebuild(); }, icon: IconUnlink));
        accountDesc = Row(sp, Loc.T("s.sp.account"), connected ? "…" : Loc.T("sp.status.off.d"), account);
        if (connected && spotify != null && _collect == null) // (not while only searching)
        {
            var d = accountDesc;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                var name = await spotify.UserNameAsync();
                d.Text = name != null ? Loc.F("sp.status.as", name) : Loc.T("sp.status.check");
                d.Visibility = Visibility.Visible;
            });
        }

        if (connected)
            Row(sp, Loc.T("s.sp.setup"), Loc.T("s.sp.setup.d"), ActionButton(Loc.T(_spSetupOpen ? "s.sp.setup.close" : "s.sp.setup.open"), () =>
            {
                _spSetupOpen = !_spSetupOpen;
                Rebuild(); // (the rows glide open)
            }));
        if (connected && !_spSetupOpen && _collect == null) return p; // (the search still finds them)

        var idBox = FieldText(S.SpotifyClientId);
        idBox.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        idBox.TextChanged += (_, _) =>
        {
            S.SpotifyClientId = idBox.Text.Trim();
            S.Save();
        };
        Row(sp, Loc.T("sp.clientid"), Loc.T("s.sp.clientid.d"), new FieldBox(idBox, _accent) { Width = 250 });
        Row(sp, Loc.T("s.sp.dev"), Loc.T("s.sp.dev.d"), ActionButton(Loc.T("sp.dashboard.b"), () =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SpotifyService.DashboardUrl) { UseShellExecute = true }); } catch { }
        }));
        var uri = new StackPanel { Orientation = Orientation.Horizontal };
        uri.Children.Add(new TextBlock { Text = SpotifyService.RedirectUri, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11.5, Foreground = Dim(0xCC), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        uri.Children.Add(ActionButton(Loc.T("chat.copy"), () => { try { Clipboard.SetText(SpotifyService.RedirectUri); } catch { } }));
        Row(sp, Loc.T("sp.redirect"), Loc.T("sp.redirect.d"), uri);

        // the steps open right under their row
        var steps = new TextBlock { Text = Loc.T("sp.steps"), FontSize = 12, Foreground = Dim(0xAA), TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new Thickness(16, 0, 16, 14), Visibility = Visibility.Collapsed };
        Button? toggle = null;
        bool stepsClosing = false;
        toggle = ActionButton(Loc.T("s.sp.show"), () =>
        {
            bool open = steps.Visibility != Visibility.Visible || stepsClosing;
            stepsClosing = !open;
            // the steps open and fold with their height
            steps.Visibility = Visibility.Visible;
            steps.ClipToBounds = true;
            steps.BeginAnimation(HeightProperty, null);
            double from = open ? 0 : steps.ActualHeight;
            steps.Measure(new Size(Math.Max(100, sp.ActualWidth - 32), double.PositiveInfinity));
            var time = TimeSpan.FromMilliseconds(300 * Math.Max(0.3, S.SpeedFactor));
            var fold = new DoubleAnimation(from, open ? steps.DesiredSize.Height : 0, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            fold.Completed += (_, _) =>
            {
                if (stepsClosing) steps.Visibility = Visibility.Collapsed;
                steps.BeginAnimation(HeightProperty, null);
                stepsClosing = false;
            };
            steps.BeginAnimation(HeightProperty, fold);
            steps.BeginAnimation(OpacityProperty, new DoubleAnimation(open ? 1 : 0, time));
            if (toggle != null) SetLabel(toggle, Loc.T(open ? "s.sp.hide" : "s.sp.show"));
        });
        Row(sp, Loc.T("s.sp.howto"), Loc.T("s.sp.howto.d"), toggle);
        sp.Children.Add(steps);
        return p;
    }

    /// <summary>
    /// Weather location: Automática (the PC's location) or Manual, with a box to type the city and its matches
    /// right under it (there are several "Alagoinha": the state tells them apart).
    /// </summary>
    private void WeatherRows(StackPanel section)
    {
        Row(section, Loc.T("s.weather"), Loc.T("s.weather.d"),
            Segmented(new[] { (true, Loc.T("weather.auto")), (false, Loc.T("weather.manual")) }, S.WeatherAuto, v =>
            {
                S.WeatherAuto = v;
                _focusCityBox = !v;
                AfterSlide(Rebuild);
            }));
        if (S.WeatherAuto) return; // the box is only for picking a city by hand

        // the same field as the search at the top of the sidebar: a dark rounded box with the magnifier
        var cityBox = new TextBox
        {
            Text = S.WeatherCity, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White, CaretBrush = Brushes.White,
            Padding = new Thickness(26, 6, 8, 6), FontSize = 12, FocusVisualStyle = null, VerticalContentAlignment = VerticalAlignment.Center
        };
        var cityGrid = new Grid();
        cityGrid.Children.Add(cityBox);
        cityGrid.Children.Add(new TextBlock
        {
            Text = "", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 11.5, Foreground = Dim(0x77),
            Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        });
        var cityField = new FieldBox(cityGrid, _accent, search: true) { Width = _setup ? 170 : 250 }; // (the assistant is narrower: the title keeps its room)
        var results = new StackPanel { Margin = new Thickness(16, 0, 16, 10) };
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            string text = cityBox.Text;
            results.Children.Clear();
            if (text.Trim().Length < 2 || text == S.WeatherCity) return;
            results.Children.Add(new TextBlock { Text = Loc.T("weather.searching"), FontSize = 12, Foreground = Dim(0x88), Margin = new Thickness(4, 2, 0, 4) });
            RevealWhenLaidOut(results);
            var found = await WeatherService.SearchAsync(text);
            if (cityBox.Text != text) return;
            results.Children.Clear();
            if (found.Count == 0) results.Children.Add(new TextBlock { Text = Loc.T("weather.noresult"), FontSize = 12, Foreground = Dim(0x88), Margin = new Thickness(4, 2, 0, 4) });
            foreach (var c in found)
            {
                var city = c;
                var row = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 6), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                var t = new TextBlock { FontSize = 12.5, Foreground = Brushes.White };
                t.Inlines.Add(new System.Windows.Documents.Run(c.Name) { FontWeight = FontWeights.SemiBold });
                t.Inlines.Add(new System.Windows.Documents.Run("   " + c.Region) { Foreground = Dim(0x88) });
                row.Child = t;
                row.MouseEnter += (_, _) => row.Background = Dim(0x10);
                row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
                row.MouseLeftButtonUp += (_, _) =>
                {
                    SoundService.Play(Sfx.Toggle);
                    S.WeatherAuto = false;
                    S.WeatherCity = city.Name;
                    S.WeatherLat = city.Lat;
                    S.WeatherLon = city.Lon;
                    AppSettings.Commit();
                    Rebuild(); // the switch shows Manual, the box the city
                };
                results.Children.Add(row);
            }
            RevealWhenLaidOut(results); // the list opens below the box, often past the bottom of the window
        };
        cityBox.TextChanged += (_, _) =>
        {
            timer.Stop();
            timer.Start();
        };
        Row(section, Loc.T("s.weather.city"), Loc.T("s.weather.city.d"), cityField);
        section.Children.Add(results);
        if (_focusCityBox)
        {
            _focusCityBox = false;
            if (_setup && cityBox.Parent is FrameworkElement cityRow) Appear(cityRow);
            Dispatcher.BeginInvoke(() =>
            {
                cityBox.Focus();
                cityBox.BringIntoView();
            }, DispatcherPriority.Loaded);
        }
    }

    private bool _focusCityBox, _spSetupOpen;

    private void RevealWhenLaidOut(FrameworkElement element) =>
        Dispatcher.BeginInvoke(() => element.BringIntoView(), DispatcherPriority.Loaded);

    /// <summary>Notifications on the island, and an on/off per app that has sent one.</summary>
    private void NotifyRows(StackPanel page)
    {
        var section = Section(page);
        Row(section, Loc.T("s.notif"), Loc.T("s.notif.d"), new Switch(S.NotifyEnabled, v =>
        {
            S.NotifyEnabled = v;
            AppSettings.Commit();
            AfterSlide(Rebuild);
        }, _accent));
        if (S.NotifyEnabled)
        {
            Row(section, Loc.T("s.notif.only"), Loc.T("s.notif.only.d"), Toggle(S.NotifyOnlyNotchy, v => S.NotifyOnlyNotchy = v), sub: true);
            Row(section, Loc.T("s.notif.full"), Loc.T("s.notif.full.d"), Toggle(S.NotifyFullscreen, v => S.NotifyFullscreen = v), sub: true);
            Row(section, Loc.T("s.so.notice"), Loc.T("s.so.notice.d"), WithListen(Sfx.Notice, Toggle(S.SoundNotice, v => S.SoundNotice = v)), sub: true);
        }
#if DEBUG
        Row(section, "Enviar notificação de teste", "Só na versão de testes", ActionButton("Enviar", () => Island?.SendNoticeTest(), primary: true));
#endif
        if (S.NotifyApps.Count == 0) return;
        var apps = Section(page, Loc.T("s.sec.apps"));
        foreach (var app in S.NotifyApps.OrderBy(a => a))
        {
            var name = app;
            var d = Row(apps, name, Loc.T("s.notif.app.d"), Toggle(!S.NotifyMuted.Contains(name), on =>
            {
                S.NotifyMuted.Remove(name);
                if (!on) S.NotifyMuted.Add(name);
            }));
            // the app's icon before its name and description (its first letter when no notification of it brought one yet)
            if (d.Parent is StackPanel texts && texts.Parent is Grid g)
            {
                g.Children.Remove(texts);
                var withIcon = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                withIcon.Children.Add(AppTile(name, Island?.NoticeAppIcon(name)));
                withIcon.Children.Add(texts);
                g.Children.Add(withIcon);
            }
        }
    }

    private static UIElement AppTile(string name, System.Windows.Media.Imaging.BitmapSource? icon)
    {
        var tile = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        if (icon != null)
        {
            var img = new Image { Source = icon, Width = 24, Height = 24, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            tile.Child = img;
        }
        else
        {
            tile.Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255));
            tile.Child = new TextBlock
            {
                Text = name.Length > 0 ? name[..1].ToUpper(Loc.Culture) : "?", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Dim(0xAA),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
        }
        return tile;
    }

    private static UIElement StatusDot(Color color, string text)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        s.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(color), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center, Effect = new DropShadowEffect { Color = color, ShadowDepth = 0, BlurRadius = 8, Opacity = 0.8 } });
        s.Children.Add(new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        return s;
    }

    // ------------------------------------------------------------------ Claude

    private StackPanel ClaudePage()
    {
        var p = Page("claude");

        var conn = Section(p, Loc.T("s.sec.connection"));
        bool installed = ClaudeHooks.IsInstalled;
        bool moved = installed && ClaudeHooks.PointsElsewhere;
        var control = new StackPanel { Orientation = Orientation.Horizontal };
        control.Children.Add(StatusDot(installed && !moved ? Color.FromRgb(0x34, 0xC7, 0x59) : moved ? Color.FromRgb(0xF5, 0xA5, 0x24) : Color.FromRgb(0x66, 0x66, 0x6E),
            Loc.T(moved ? "cl.status.moved" : installed ? "cl.status.on" : "cl.status.off")));
        TextBlock? connDesc = null;
        void Do(Func<string> op)
        {
            try
            {
                op();
                Rebuild();
            }
            catch (Exception ex)
            {
                if (connDesc != null) connDesc.Text = $"{Loc.T("cl.error")}: {ex.Message}";
                App.Log(ex);
            }
        }
        if (!installed || moved)
            control.Children.Add(ActionButton(Loc.T(moved ? "cl.update" : "cl.connect"), () => Do(ClaudeHooks.Install), primary: true, icon: moved ? IconSync : IconLink));
        if (installed)
            control.Children.Add(ActionButton(Loc.T("cl.disconnect"), () => Do(ClaudeHooks.Uninstall), icon: IconUnlink));
        connDesc = Row(conn, "Claude Code", Loc.T(moved ? "s.cl.moved.d" : installed ? "s.cl.on.d" : "s.cl.off.d"), control);

        var on = Section(p, Loc.T("s.sec.onisland"));
        Row(on, Loc.T("s.cl.enabled"), Loc.T("s.cl.enabled.d"), Toggle(S.ClaudeEnabled, v => S.ClaudeEnabled = v));
        Row(on, Loc.T("s.cl.compact"), Loc.T("s.cl.compact.d"), Toggle(S.ClaudeShowInCompact, v => S.ClaudeShowInCompact = v));
        Row(on, Loc.T("s.cl.pod"), Loc.T("s.cl.pod.d"), Toggle(S.ClaudePod, v => S.ClaudePod = v));
        Row(on, Loc.T("s.cl.answer"), Loc.T("s.cl.answer.d"), Toggle(S.ClaudeAnswerOnIsland, v => S.ClaudeAnswerOnIsland = v));

        var alerts = Section(p, Loc.T("s.sec.alerts"));
        Row(alerts, Loc.T("s.cl.done"), Loc.T("s.cl.done.d"), WithListen(Sfx.Done, Toggle(S.ClaudeSoundDone, v => S.ClaudeSoundDone = v)));
        Row(alerts, Loc.T("s.cl.att"), Loc.T("s.cl.att.d"), WithListen(Sfx.Attention, Toggle(S.ClaudeSoundAttention, v => S.ClaudeSoundAttention = v)));
        Row(alerts, Loc.T("s.cl.notify"), Loc.T("s.cl.notify.d"), Toggle(S.ClaudeWindowsNotifications, v => S.ClaudeWindowsNotifications = v));
        Row(alerts, Loc.T("s.cl.test"), Loc.T("s.cl.test.d"), ActionButton(Loc.T("cl.test.b"), () => Island?.SimulateClaudeTask()));

        return p;
    }

    /// <summary>The hidden "claude auth login" while it waits for you in the browser.</summary>
    private System.Diagnostics.Process? _login;

    private void StopLogin()
    {
        var p = _login;
        _login = null;
        if (p == null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        p.Dispose();
    }

    private void OnClosedStopLogin(object? sender, EventArgs e) => StopLogin();

#if DEBUG
    /// <summary>Test: the Chat page's Claude Code pill in a state ("wait", "ok", or anything else to check again).</summary>
    internal Action<string>? TestLogin;
#endif

    private StackPanel ChatPage()
    {
        var p = Page("chat");
        var chat = Section(p);
        // the status in a pill, and "Entrar" when Claude Code is logged out: one click signs in through the browser
        var chatStatus = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var pillDot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var pillRow = new StackPanel { Orientation = Orientation.Horizontal };
        pillRow.Children.Add(pillDot);
        pillRow.Children.Add(chatStatus);
        var pill = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 4, 11, 4), VerticalAlignment = VerticalAlignment.Center, Child = pillRow };
        var check = new StackPanel { Orientation = Orientation.Horizontal };
        check.Children.Add(pill);
        Button verify = null!, login = null!, cancel = null!;
        Color orange = Color.FromRgb(0xF5, 0xA5, 0x24), green = Color.FromRgb(0x5E, 0xD6, 0x7D), grey = Color.FromRgb(0x99, 0x99, 0x99);
        void Show(string text, Color c, Button button, bool pulse = false)
        {
            chatStatus.Text = text;
            chatStatus.Foreground = pillDot.Fill = new SolidColorBrush(c);
            pill.Background = new SolidColorBrush(Color.FromArgb(0x18, c.R, c.G, c.B));
            pillDot.BeginAnimation(OpacityProperty, pulse ? new DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(0.6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever } : null);
            foreach (var b in new[] { verify, login, cancel }) b.Visibility = b == button ? Visibility.Visible : Visibility.Collapsed;
        }
        async void Check()
        {
            Show("…", grey, verify);
            var (found, loggedIn, _) = await ClaudeRunner.CheckAsync();
            if (_login != null) return; // (a sign-in started meanwhile: its pill stays)
            if (!found) Show(Loc.T("cl.check.missing"), orange, verify);
            else if (loggedIn) Show(Loc.T("cl.pill.ok"), green, verify);
            else Show(Loc.T("cl.pill.nologin"), orange, login);
        }
        async void Login()
        {
            Show(Loc.T("cl.login.opening"), orange, cancel, pulse: true);
            var p = await ClaudeRunner.StartLoginAsync();
            if (p == null) { Check(); return; }
            _login = p;
            await Task.Delay(1200);
            if (_login == p && !p.HasExited) Show(Loc.T("cl.login.wait"), orange, cancel, pulse: true);
            // it ends once you have signed in; given up after a while (a closed browser tab leaves it waiting forever)
            await Task.WhenAny(p.WaitForExitAsync(), Task.Delay(TimeSpan.FromMinutes(5)));
            if (_login != p) return; // (cancelled)
            StopLogin();
            Check();
        }
        verify = ActionButton(Loc.T("cl.check"), Check);
        login = ActionButton(Loc.T("cl.login"), Login, primary: true);
        cancel = ActionButton(Loc.T("cl.cancel"), () => { StopLogin(); Check(); });
        check.Children.Add(verify);
        check.Children.Add(login);
        check.Children.Add(cancel);
        Closed -= OnClosedStopLogin;
        Closed += OnClosedStopLogin;
#if DEBUG
        TestLogin = s => { if (s == "wait") Show(Loc.T("cl.login.wait"), orange, cancel, pulse: true); else if (s == "ok") Show(Loc.T("cl.pill.ok"), green, verify); else Check(); };
#endif
        ChatEngineRows(chat);
        if (!S.ChatUseGemini) Row(chat, Loc.T("s.cl.chat"), Loc.T("s.cl.chat.d"), check);
        Row(chat, Loc.T("s.cl.translate"), Loc.T("s.cl.translate.d"),
            Segmented(new[] { ("pt", "Português"), ("en", "English"), ("es", "Español") }, S.ChatTranslateTo, v => S.ChatTranslateTo = v));
        // (not while only searching; and after the page is on screen, so opening it never stutters)
        if (_collect == null && !S.ChatUseGemini) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Check));
        return p;
    }

    // ------------------------------------------------------------------ Relógio

    private StackPanel ClockPage()
    {
        var p = Page("clock");
        var main = Section(p);
        Row(main, Loc.T("s.ck.format"), Loc.T("s.clock.d"),
            Segmented(new[] { (ClockMode.Auto, Loc.T("isl.clock.auto")), (ClockMode.H12, "12h"), (ClockMode.H24, "24h") }, S.Clock, v => S.Clock = v));
        Row(main, Loc.T("s.so.alarm"), Loc.T("s.so.alarm.d"), Slider(S.AlarmVolume, 10, 100, v => S.AlarmVolume = v, "%", () => SoundService.Preview(Sfx.Alarm)));
        Row(main, Loc.T("s.ck.full"), Loc.T("s.game.ring.d"), Toggle(S.RingFullscreen, v => S.RingFullscreen = v));
        return p;
    }

    // ------------------------------------------------------------------ Foco, Arquivos, Sons

    private StackPanel FocusPage()
    {
        var p = Page("focus");
        var main = Section(p);
        Row(main, Loc.T("s.fo.len"), Loc.T("s.fo.len.d"),
            Segmented(new[] { (10, "10"), (15, "15"), (30, "30"), (60, "60") }, S.FocusMinutes, v => S.FocusMinutes = v));
        Row(main, Loc.T("s.fo.break"), Loc.T("s.fo.break.d"),
            Segmented(new[] { (5, "5"), (10, "10"), (15, "15") }, S.BreakMinutes, v => S.BreakMinutes = v));
        Row(main, Loc.T("s.fo.quiet"), Loc.T("s.fo.quiet.d"), Toggle(S.FocusQuiet, v => S.FocusQuiet = v));
        Row(main, Loc.T("s.fo.sound"), Loc.T("s.fo.sound.d"), WithListen(Sfx.FocusEnd, Toggle(S.SoundFocus, v => S.SoundFocus = v)));
        return p;
    }

    /// <summary>The capture's shortcut field (Configurações and the assistant): Print Screen by default, any combination, or a key alone.</summary>
    private ShortcutSpec CaptureShortcut(Action<string>? changed = null) => new(Loc.T("s.cap.key"),
        () => S.CaptureHotkey, v => S.CaptureHotkey = v,
        v =>
        {
            Island?.SetCaptureHotkey(v);
            changed?.Invoke(v);
        },
        () => false, () => Island?.SetCaptureHotkey(""),
        (name, labels) => name == "Snapshot" ? Loc.T("s.cap.key.prtsc") : Loc.F("s.cap.key.set", string.Join(" + ", labels)),
        Loc.T("s.cap.key.off"), Loc.T("s.cap.key.needmod"), true);

    /// <summary>Notchy Notas' shortcut field: Win+Alt+N by default, any combination with Ctrl, Alt, Shift or Win.</summary>
    private ShortcutSpec NotesShortcut() => new(Loc.T("s.no.key"),
        () => S.NotesHotkey, v => S.NotesHotkey = v, v => Island?.SetNotesHotkey(v),
        () => false, () => Island?.SetNotesHotkey(""),
        (name, labels) => Loc.F("s.no.key.set", string.Join(" + ", labels)),
        Loc.T("s.no.key.off"), Loc.T("s.no.key.needmod"), false);

    private StackPanel FilesPage()
    {
        var p = Page("files");
        var main = Section(p);
        Row(main, Loc.T("s.fi.xfer"), Loc.T("s.fi.xfer.d"), Toggle(S.TransferProgress, v => S.TransferProgress = v));
        Row(main, Loc.T("s.fi.shelf"), Loc.T("s.fi.shelf.d"), Toggle(S.ShelfEnabled, v => S.ShelfEnabled = v));
        Row(main, Loc.T("s.fi.notes"), Loc.T("s.fi.notes.d"), ActionButton(Loc.T("s.fi.notes.b"), NotesSend.OpenDefaultApps));
        ShortcutRow(main, NotesShortcut());
        Row(main, Loc.T("s.no.scale"), Loc.T("s.no.scale.d"),
            Segmented(NotesWindow.Scales.Select(s => (s, $"{s * 100:0}%")), S.NotesScale, v => { S.NotesScale = v; NotesWindow.Current?.SetScale(v); }));
        Row(main, Loc.T("s.no.spell"), Loc.T("s.no.spell.d"), Toggle(S.NotesSpell, v => { S.NotesSpell = v; NotesWindow.Current?.ApplySpell(); }));
        Row(main, Loc.T("s.no.auto"), Loc.T("s.no.auto.d"), Toggle(S.NotesAutocorrect, v => S.NotesAutocorrect = v));
        Row(main, Loc.T("s.no.typing"), Loc.T("s.no.typing.d"), Toggle(S.NotesTyping, v => S.NotesTyping = v));
        Row(main, Loc.T("s.no.typingvol"), Loc.T("s.no.typingvol.d"), Slider(S.NotesTypingVolume, 0, 100, v => S.NotesTypingVolume = v, "%", () => TypingSound.Play(TypeKey.Letter)));

        var cap = Section(p, Loc.T("s.sec.capture"));
        ShortcutRow(cap, CaptureShortcut());
        string Folder() => string.IsNullOrWhiteSpace(S.CaptureFolder)
            ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Notchy") : S.CaptureFolder;
        var folderButtons = new StackPanel { Orientation = Orientation.Horizontal };
        TextBlock folderDesc = null!;
        folderButtons.Children.Add(ActionButton(Loc.T("s.cap.folder.pick"), () =>
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = Folder(), UseDescriptionForTitle = true, Description = Loc.T("s.cap.folder") };
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            S.CaptureFolder = dlg.SelectedPath;
            AppSettings.Commit();
            folderDesc.Text = Folder();
        }, primary: true));
        var open = ActionButton(Loc.T("s.cap.folder.open"), () =>
        {
            try
            {
                System.IO.Directory.CreateDirectory(Folder());
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Folder()) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                App.Log(ex);
            }
        });
        open.Margin = new Thickness(8, 0, 0, 0);
        folderButtons.Children.Add(open);
        folderDesc = Row(cap, Loc.T("s.cap.folder"), Folder(), folderButtons);
        return p;
    }

    private StackPanel SoundsPage()
    {
        var p = Page("sounds");
        var main = Section(p, Loc.T("s.sec.notchysounds"));
        Row(main, Loc.T("s.so.enabled"), Loc.T("s.so.enabled.d"), Toggle(S.SoundsEnabled, v => S.SoundsEnabled = v));
        Row(main, Loc.T("s.so.volume"), Loc.T("s.so.volume.d"), Slider(S.SoundVolume, 0, 100, v => S.SoundVolume = v, "%", () => SoundService.Preview(Sfx.Toggle)));
        var when = main;
        Row(when, Loc.T("s.so.openclose"), Loc.T("s.so.openclose.d"), WithListen(Sfx.Expand, Toggle(S.SoundOpenClose, v => S.SoundOpenClose = v)));
        Row(when, Loc.T("s.so.clicks"), Loc.T("s.so.clicks.d"), WithListen(Sfx.Click, Toggle(S.SoundClicks, v => S.SoundClicks = v)));

        var volume = Section(p, Loc.T("s.sec.volume"));
        Row(volume, Loc.T("s.volume"), Loc.T("s.volume.d"), Toggle(S.VolumeOsd, v => S.VolumeOsd = v));
        Row(volume, Loc.T("s.hideosd"), Loc.T("s.hideosd.d"), Toggle(S.HideWindowsOsd, v =>
        {
            S.HideWindowsOsd = v;
            if (!v) OsdHider.Restore();
        }));

        var devices = Section(p, Loc.T("s.sec.devices"));
        Row(devices, Loc.T("s.buds"), Loc.T("s.buds.d"), Toggle(S.BudsAlerts, v => S.BudsAlerts = v));
        Row(devices, Loc.T("s.bat"), Loc.T("s.bat.d"), Toggle(S.BatteryAlerts, v => S.BatteryAlerts = v));
        Row(devices, Loc.T("s.batlow"), Loc.T("s.batlow.d"),
            Segmented(new[] { (10, "10%"), (15, "15%"), (20, "20%"), (30, "30%") }, S.BatteryLowPercent, v => S.BatteryLowPercent = v));
        return p;
    }

    // ------------------------------------------------------------------ Sobre

    private StackPanel AboutPage()
    {
        var p = Page("about");
        var upd = Section(p, Loc.T("s.sec.updates"));
        UpdateRow(upd);
        Row(upd, Loc.T("s.ab.auto"), Loc.T("s.ab.auto.d"), Toggle(S.AutoUpdate, v => S.AutoUpdate = v));
        Row(upd, Loc.T("s.ab.news"), Loc.F("s.ab.news.d", WhatsNew.Version), ActionButton(Loc.T("s.ab.news.b"), () => Island?.ShowWhatsNew()));
#if DEBUG
        var simulate = new StackPanel { Orientation = Orientation.Horizontal };
        simulate.Children.Add(ActionButton("Tem atualização", () => _ = Updater.SimulateAsync("found")));
        simulate.Children.Add(ActionButton("Já atualizado", () => _ = Updater.SimulateAsync("latest")));
        simulate.Children.Add(ActionButton("GitHub instável", () => _ = Updater.SimulateAsync("flaky")));
        simulate.Children.Add(ActionButton("Cartão de instalação", () => _ = InstallCard.DemoAsync()));
        simulate.Children[0].SetValue(MarginProperty, new Thickness(0)); // (under the texts: first button flush left)
        Row(upd, "Simular atualização", "Só na versão de testes", simulate, below: true);
#endif

        BackupSection(p);

        var app = Section(p);
        ConfirmRow(app, Loc.T("s.ab.reset"), Loc.T("s.ab.reset.d"), Loc.T("gen.reset.b"), Loc.T("s.ab.reset.warn"), Loc.T("s.ab.reset.yes"), null, () =>
        {
            AppSettings.ResetAll();
            Loc.Language = S.Language;
            _lang = S.Language;
            BuildSidebar();
            ShowPage(_page, animate: false);
        }, IconSync);
        Row(app, Loc.T("s.ab.quit"), Loc.T("s.ab.quit.d"), ActionButton(Loc.T("gen.quit.b"), () => Application.Current.Shutdown(), danger: true, icon: IconPower));
        return p;
    }

    // =====================================================================================
    // controls (in the page's colour)
    // =====================================================================================

#if DEBUG
    /// <summary>Acts out every update state on the "Sobre" page, saves a picture of each and quits.</summary>
    /// <summary>Snapshot tests: where the page's edge fade sits and what it shows.</summary>
    public string TestScrollMask()
    {
        var p = _scroll.Template?.FindName("PART_ScrollContentPresenter", _scroll) as FrameworkElement;
        var m = (p?.OpacityMask ?? _scroll.OpacityMask) as LinearGradientBrush;
        return $"presenter {(p == null ? "não" : "sim")} máscara em {(p?.OpacityMask != null ? "presenter" : _scroll.OpacityMask != null ? "scroll" : "nada")} " +
            (m == null ? "" : string.Join(" ", m.GradientStops.Select(g => $"{g.Offset:0.00}/{g.Color.A}"))) + $" offset {_scroll.VerticalOffset:0}/{_scroll.ScrollableHeight:0}";
    }

    /// <summary>Snapshot tests: "Conectar agenda" open on a service.</summary>
    public void TestExtWizard(string provider)
    {
        _extWizard = true;
        _extProvider = provider;
        Rebuild();
    }

    /// <summary>Snapshot tests: something on the page is moving.</summary>
    public bool TestAnyMoving()
    {
        static bool Moving(DependencyObject o)
        {
            if (o is UIElement u && u.RenderTransform is TranslateTransform t && Math.Abs(t.Y) > 0.3) return true;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) if (Moving(VisualTreeHelper.GetChild(o, i))) return true;
            return false;
        }
        return _pageHost.Content is DependencyObject page && Moving(page);
    }

    /// <summary>Snapshot tests: where the sidebar's highlight is right now.</summary>
    public double TestSideMarkY() => _sideMarkMove.Y;

    /// <summary>Snapshot tests: scrolls the page.</summary>
    public void ScrollPageTo(double y) => _scroll.ScrollToVerticalOffset(y);

    public async System.Threading.Tasks.Task UpdateTestAsync(string dir)
    {
        System.IO.Directory.CreateDirectory(dir);
        void Save(string name)
        {
            var root = (FrameworkElement)Content;
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            picture.Render(root);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
            using var file = System.IO.File.Create(System.IO.Path.Combine(dir, name + ".png"));
            png.Save(file);
        }
        await System.Threading.Tasks.Task.Delay(900);
        var run = Updater.SimulateAsync("found");
        await System.Threading.Tasks.Task.Delay(700);
        Save("1-procurando");
        await System.Threading.Tasks.Task.Delay(1500);
        Save("2-encontrou");
        await System.Threading.Tasks.Task.Delay(2500);
        Save("3-baixando");
        ShowPage("general", animate: false);
        ShowPage("about", animate: false);
        await System.Threading.Tasks.Task.Delay(200);
        Save("4-voltou-a-pagina");
        await run;
        await System.Threading.Tasks.Task.Delay(500);
        Save("5-pronto");
        run = Updater.SimulateAsync("flaky");
        await System.Threading.Tasks.Task.Delay(2400);
        Save("6-tentando");
        await run;
        await System.Threading.Tasks.Task.Delay(500);
        Save("7-erro");
        run = Updater.SimulateAsync("found");
        await System.Threading.Tasks.Task.Delay(2400);
        Save("8-reabriu");
        Application.Current.Shutdown();
    }
#endif

    /// <summary>The version row and, below it, the panel that opens while a new version is found and downloaded.</summary>
    private void UpdateRow(StackPanel section)
    {
        Color accent = _accent, blue = Color.FromRgb(0x5A, 0xC8, 0xFA), green = Color.FromRgb(0x5E, 0xD6, 0x7D), amber = Color.FromRgb(0xF5, 0xA5, 0x24);
        Updater.ForgetError();

        var check = ActionButton(Loc.T("upd.check.b"), () =>
        {
            if (Updater.Phase == UpdatePhase.Ready) Updater.ApplyAndRestart();
            else _ = Updater.CheckAndDownloadAsync();
        }, primary: true, icon: IconSync);
        var status = Row(section, "Notchy " + Updater.CurrentVersion, Loc.T("upd.latest"), check);

        // ---- the panel
        var tileBrush = new SolidColorBrush(blue);
        var tileGlow = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 12, Opacity = 0.55, Color = blue };
        var icon = new TextBlock { FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 14, Foreground = new SolidColorBrush(Ink), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var tile = new Grid { Width = 30, Height = 30 };
        tile.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = tileBrush, Effect = tileGlow });
        tile.Children.Add(icon);

        var title = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold };
        var sub = new TextBlock { FontSize = 11.5, Foreground = Dim(0x99), Margin = new Thickness(0, 1, 0, 0) };
        var texts = new StackPanel { Margin = new Thickness(11, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(title);
        texts.Children.Add(sub);
        Grid.SetColumn(texts, 1);

        var percent = new TextBlock { FontSize = 20, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Documents.Typography.SetNumeralAlignment(percent, FontNumeralAlignment.Tabular);
        Grid.SetColumn(percent, 2);

        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(tile);
        line.Children.Add(texts);
        line.Children.Add(percent);

        var doneColumn = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) };
        var restColumn = new ColumnDefinition { Width = new GridLength(100, GridUnitType.Star) };
        var fillBrush = new SolidColorBrush(blue);
        var fillGlow = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 10, Opacity = 0.9, Color = blue };
        var bar = new Grid { Height = 6, Margin = new Thickness(0, 10, 0, 0) };
        bar.ColumnDefinitions.Add(doneColumn);
        bar.ColumnDefinitions.Add(restColumn);
        var track = new Border { CornerRadius = new CornerRadius(3), Background = Dim(0x14) };
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = fillBrush, Effect = fillGlow });

        var content = new StackPanel();
        content.Children.Add(line);
        content.Children.Add(bar);
        var inner = new Border { Background = new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0)), CornerRadius = new CornerRadius(11), Padding = new Thickness(14, 12, 14, 12), Child = content };
        var panel = new Border { Child = inner, Padding = new Thickness(0, 0, 0, 12), Margin = new Thickness(12, 0, 12, 0), ClipToBounds = true, MaxHeight = 0, Opacity = 0 };
        section.Children.Add(panel);

        bool open = false;
        void Slide(bool show, bool animate)
        {
            open = show;
            if (!animate)
            {
                panel.MaxHeight = show ? double.PositiveInfinity : 0;
                panel.Opacity = show ? 1 : 0;
                return;
            }
            inner.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double target = show ? inner.DesiredSize.Height + panel.Padding.Bottom : 0;
            var time = TimeSpan.FromMilliseconds(350);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            panel.BeginAnimation(MaxHeightProperty, new DoubleAnimation(panel.ActualHeight, target, time) { EasingFunction = ease });
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, time) { EasingFunction = ease });
        }

        void PaintButton(string text, Color background, Color foreground, bool enabled, Effect? effect = null)
        {
            SetLabel(check, text);
            check.Background = new SolidColorBrush(background);
            check.Foreground = new SolidColorBrush(foreground);
            check.IsEnabled = enabled;
            check.Effect = effect;
        }

        void Paint(bool animate)
        {
            var phase = Updater.Phase;
            string version = Updater.TargetVersion ?? "", size = Updater.Megabytes(Updater.TotalBytes);
            bool ready = phase == UpdatePhase.Ready, warn = phase is UpdatePhase.Retrying or UpdatePhase.Error;
            Color busyBack = Color.FromArgb(0x0D, 255, 255, 255), busyInk = Color.FromArgb(0x88, 255, 255, 255);

            status.Foreground = warn ? new SolidColorBrush(amber) : Dim(0x80);
            status.Text = phase switch
            {
                UpdatePhase.Checking => Loc.T("upd.checking"),
                UpdatePhase.Retrying => Loc.F("upd.retry", Updater.Retry, Updater.MaxRetries),
                UpdatePhase.Found => Loc.F("upd.found.new", version, size),
                UpdatePhase.Downloading => Loc.T("upd.downloading"),
                UpdatePhase.Ready => Loc.F("upd.found", version, size),
                UpdatePhase.Error => Loc.T(Updater.DownloadFailed ? "upd.error.down" : "upd.error"),
                _ => Loc.T(Updater.IsInstalled ? "upd.latest" : "upd.dev")
            };

            switch (phase)
            {
                case UpdatePhase.Checking or UpdatePhase.Retrying:
                    PaintButton(Loc.T("upd.checking"), busyBack, busyInk, false);
                    break;
                case UpdatePhase.Found or UpdatePhase.Downloading:
                    PaintButton(Loc.T("upd.downloading.b"), busyBack, busyInk, false);
                    break;
                case UpdatePhase.Ready:
                    PaintButton(Loc.T("upd.install.b"), green, Color.FromRgb(0x07, 0x21, 0x0F), true,
                        new DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Opacity = 0.5, Color = green });
                    break;
                default:
                    PaintButton(Loc.T("upd.check.b"), accent, Ink, Updater.IsInstalled);
                    break;
            }

            bool show = phase is UpdatePhase.Found or UpdatePhase.Downloading or UpdatePhase.Ready;
            if (show)
            {
                int done = ready ? 100 : Updater.Progress;
                var color = ready ? green : blue;
                icon.Text = ((char)(ready ? 0xE73E : 0xE896)).ToString();
                tileBrush.Color = color;
                tileGlow.Color = color;
                fillBrush.Color = color;
                fillGlow.Color = color;
                title.Text = Loc.F("upd.panel.version", version);
                sub.Text = ready ? Loc.F("upd.panel.ready", size)
                    : phase == UpdatePhase.Found ? Loc.F("upd.panel.found", size)
                    : Loc.F("upd.panel.progress", Updater.Megabytes(Updater.TotalBytes * done / 100), size);
                percent.Text = done + "%";
                doneColumn.Width = new GridLength(done, GridUnitType.Star);
                restColumn.Width = new GridLength(100 - done, GridUnitType.Star);
            }
            if (show != open) Slide(show, animate);
        }

        Paint(false);
        _paintUpdate = () => Paint(true);
    }

    private static SolidColorBrush Dim(byte alpha) => new(Color.FromArgb(alpha, 255, 255, 255));

    private Switch Toggle(bool value, Action<bool> set) => new(value, v =>
    {
        set(v);
        AppSettings.Commit();
    }, _accent);

    /// <summary>A switch with a small ▶ before it, to hear the sound it's about.</summary>
    private UIElement WithListen(Sfx sfx, UIElement control)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var play = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 10, 0), Cursor = Cursors.Hand,
            Background = Dim(0x10), ToolTip = Loc.T("snd.play"),
            Child = new TextBlock { Text = "", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 9, Foreground = new SolidColorBrush(_accent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 0, 0) }
        };
        play.MouseEnter += (_, _) => play.Background = Dim(0x22);
        play.MouseLeave += (_, _) => play.Background = Dim(0x10);
        play.MouseLeftButtonUp += (_, _) => SoundService.Preview(sfx);
        panel.Children.Add(play);
        panel.Children.Add(control);
        return panel;
    }

    // the same sliding highlight as in the first-run setup
    private UIElement Segmented<T>(IEnumerable<(T value, string label)> options, T current, Action<T> set) => SlidingSegmented(options, current, set);

    private UIElement Slider(int value, int min, int max, Action<int> set, string suffix, Action? onCommit = null)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var bar = new BarSlider { Width = 150, Height = 20, Value = (value - min) / (double)(max - min), FillBrush = new SolidColorBrush(_accent) };
        var text = new TextBlock { Text = value + suffix, FontSize = 11.5, Foreground = Dim(0xAA), Width = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        bar.ValueChanging += v =>
        {
            int iv = (int)Math.Round(min + v * (max - min));
            text.Text = iv + suffix;
            set(iv);
            AppSettings.Commit();
        };
        bar.ValueCommitted += _ => onCommit?.Invoke();
        panel.Children.Add(bar);
        panel.Children.Add(text);
        return panel;
    }

    // icons of the action buttons (Segoe Fluent Icons), like the island's editors
    internal const string IconTrash = "", IconAdd = "", IconSync = "", IconLink = "", IconRecord = "", IconPower = "", IconUnlink = "";
    private static readonly Color NeutralFill = Color.FromArgb(0x16, 255, 255, 255), DangerFill = Color.FromArgb(0x33, 0xFF, 0x5A, 0x5A), DangerText = Color.FromRgb(0xFF, 0xB0, 0xB0);

    /// <summary>The settings' buttons (option C): the main action filled in the page's colour; the rest grey; a dangerous one grey
    /// with a red icon (trash unless told), red only under the mouse, so the strong red is kept for ConfirmRow's alert.</summary>
    private Button ActionButton(string text, Action action, bool primary = false, bool danger = false, string? icon = null)
    {
        if (danger) icon ??= IconTrash;
        var label = new TextBlock { Text = text, FontFamily = (FontFamily)Application.Current.FindResource("UiFont"), FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        object content = label;
        TextBlock? glyph = null;
        if (icon != null)
        {
            glyph = new TextBlock { Text = icon, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
            if (danger) glyph.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A));
            var both = new StackPanel { Orientation = Orientation.Horizontal };
            both.Children.Add(glyph);
            both.Children.Add(label);
            content = both;
        }
        var b = new Button
        {
            Style = (Style)Application.Current.FindResource("PillButton"),
            Background = new SolidColorBrush(primary ? _accent : NeutralFill),
            Foreground = new SolidColorBrush(primary ? Ink : Colors.White),
            Padding = new Thickness(icon != null ? 11 : 13, 6, 13, 6),
            Margin = new Thickness(6, 0, 0, 0),
            Content = content
        };
        if (danger)
        {
            b.MouseEnter += (_, _) => { b.Background = new SolidColorBrush(DangerFill); label.Foreground = new SolidColorBrush(DangerText); };
            b.MouseLeave += (_, _) => { b.Background = new SolidColorBrush(NeutralFill); label.ClearValue(TextBlock.ForegroundProperty); };
        }
        b.Click += (_, _) => action();
        return b;
    }

    /// <summary>Changes an ActionButton's text (with or without its icon).</summary>
    private static void SetLabel(Button b, string text)
    {
        if (b.Content is TextBlock t) t.Text = text;
        else if (b.Content is StackPanel { Children.Count: 2 } sp && sp.Children[1] is TextBlock l) l.Text = text;
    }

    /// <summary>A row whose action can't be undone. The first click puts the row on alert: it tints red, a red outline drains
    /// in 5 s (the island's light), the description says what's lost, "Cancelar" / the confirm button appear and the sidebar's
    /// eyes go wide and red, trembling, looking at it. The outline running out cancels by itself.</summary>
    private void ConfirmRow(StackPanel section, string title, string desc, string button, string warn, string yes, string? done, Action action, string? icon = null)
    {
        var acts = new StackPanel { Orientation = Orientation.Horizontal };
        var d = Row(section, title, desc, acts);
        var g = (Grid)((FrameworkElement)d.Parent).Parent;
        var card = (StackPanel)g.Parent;
        int at = card.Children.IndexOf(g);
        card.Children.Remove(g);
        g.Margin = new Thickness(g.Margin.Left - 4, g.Margin.Top - 4, g.Margin.Right - 4, g.Margin.Bottom - 4);
        var ring = new Rectangle
        {
            RadiusX = 11, RadiusY = 11, Stroke = new SolidColorBrush(DangerRed), StrokeThickness = 1.5, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 7, Opacity = 0.85, Color = DangerRed }
        };
        var tint = new SolidColorBrush(Colors.Transparent);
        var layers = new Grid();
        layers.Children.Add(g);
        layers.Children.Add(ring);
        card.Children.Insert(at, new Border { Margin = new Thickness(4), CornerRadius = new CornerRadius(11), Background = tint, Child = layers });

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        var descBrush = d.Foreground;
        void Show(params UIElement[] items)
        {
            acts.Children.Clear();
            foreach (var i in items) acts.Children.Add(i);
            acts.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        }
        void Calm()
        {
            timer.Stop();
            _alarm = false;
            _alarmCancel = null;
            ring.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            ring.Visibility = Visibility.Collapsed;
            tint.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Colors.Transparent, TimeSpan.FromMilliseconds(250)));
            d.Text = desc;
            d.Foreground = descBrush;
        }
        void Idle() => Show(ActionButton(button, Ask, danger: true, icon: icon));
        void Cancel(bool sigh)
        {
            Calm();
            Idle();
            if (sigh) _reliefUntil = DateTime.Now.AddMilliseconds(450);
        }
        void Ask()
        {
            _alarmCancel?.Invoke(false); // only one row on alert at a time
            _alarm = true;
            _alarmCancel = Cancel;
            d.Text = warn;
            d.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0xB0));
            tint.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x14, 0xFF, 0x6B, 0x6B), TimeSpan.FromMilliseconds(200)));
            Show(ActionButton(Loc.T("gen.cancel"), () => Cancel(true)), DangerButton(yes, Confirm));
            // the outline drains like the island's light: one dash the length of the whole border, slid out of sight
            layers.UpdateLayout();
            double w = layers.ActualWidth - ring.StrokeThickness, h = layers.ActualHeight - ring.StrokeThickness, r = ring.RadiusX;
            double dash = (2 * (w + h) - (8 - 2 * Math.PI) * r) / ring.StrokeThickness;
            ring.StrokeDashArray = new DoubleCollection { dash, dash };
            ring.Visibility = Visibility.Visible;
            ring.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(0, dash, TimeSpan.FromSeconds(5)));
            timer.Start();
        }
        void Confirm()
        {
            Calm();
            _squeezeUntil = DateTime.Now.AddMilliseconds(260);
            _happyUntil = _squeezeUntil.AddMilliseconds(1300);
            action();
            if (done == null) { Idle(); return; }
            Show(new TextBlock { Text = "✓ " + done, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(HappyGreen), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) });
            var back = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
            back.Tick += (_, _) => { back.Stop(); Idle(); };
            back.Start();
        }
        timer.Tick += (_, _) => Cancel(true);
        Idle();
#if DEBUG
        _confirmTest[title] = (Ask, () => Cancel(true));
#endif
    }

#if DEBUG
    private readonly Dictionary<string, (Action ask, Action cancel)> _confirmTest = new();

    /// <summary>Test: focuses the page's last text field (its FieldBox lights up), or lights a FieldBox that has no text box.</summary>
    internal void TestFocusField()
    {
        FieldBox? last = null;
        void Walk(DependencyObject o)
        {
            if (o is FieldBox f && !ReferenceEquals(f.Parent, null) && f.Margin.Bottom != 12) last = f; // (not the sidebar's search)
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Walk(VisualTreeHelper.GetChild(o, i));
        }
        Walk(_pageHost);
        if (last == null) return;
        TextBox? box = null;
        void Find(DependencyObject o)
        {
            if (o is TextBox t) box = t;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Find(VisualTreeHelper.GetChild(o, i));
        }
        Find(last);
        if (box != null) Keyboard.Focus(box);
        else last.Light(true);
    }

    /// <summary>Test: puts a ConfirmRow (by its title) on alert, or cancels it. Never confirms.</summary>
    internal void TestConfirm(string title, bool ask)
    {
        var (a, c) = _confirmTest[title];
        (ask ? a : c)();
    }
#endif

    /// <summary>The text inside a FieldBox: no edge or background of its own (the box draws them).</summary>
    private static TextBox FieldText(string text) => new()
    {
        Text = text, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White, CaretBrush = Brushes.White,
        Padding = new Thickness(9, 7, 9, 7), FontSize = 12, FocusVisualStyle = null, VerticalContentAlignment = VerticalAlignment.Center
    };

    /// <summary>The red confirm button of a dangerous row: solid red with its glow on a shape behind it, so the text stays sharp.</summary>
    private UIElement DangerButton(string text, Action action)
    {
        var b = ActionButton(text, action);
        b.Background = new SolidColorBrush(DangerRed);
        b.Foreground = new SolidColorBrush(Color.FromRgb(0x2A, 0x0C, 0x0C));
        b.Margin = new Thickness(0);
        var glow = new Border
        {
            CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(DangerRed), Opacity = 0.55, IsHitTestVisible = false,
            Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Opacity = 1, Color = DangerRed }
        };
        var host = new Grid { Margin = new Thickness(6, 0, 0, 0) };
        host.Children.Add(glow);
        host.Children.Add(b);
        return host;
    }

    internal static void RaiseCheer() => Cheer?.Invoke();
}

/// <summary>The settings' text field (option 1, the island's name box): a soft rounded box with no edge; while typing (or
/// recording a shortcut) it gets an outline and a glow in the page's colour. Search fields are rounder.</summary>
public sealed class FieldBox : Grid
{
    private static readonly Color Fill = Color.FromArgb(0x10, 255, 255, 255), FillHover = Color.FromArgb(0x16, 255, 255, 255);
    private readonly Border _glow;
    private readonly SolidColorBrush _edge, _fill = new(Fill);
    private readonly DropShadowEffect _shine;
    private readonly Color _accent;
    private bool _lit;

    public FieldBox(UIElement child, Color accent, bool search = false)
    {
        _accent = accent;
        var radius = new CornerRadius(search ? 13 : 10);
        _edge = new SolidColorBrush(accent);
        _shine = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 12, Opacity = 0.55, Color = accent };
        // the outline is a shape behind the box (the box is see-through): the text never goes through the glow's effect
        _glow = new Border { CornerRadius = radius, BorderThickness = new Thickness(1.5), BorderBrush = _edge, Opacity = 0, IsHitTestVisible = false, Effect = _shine };
        Children.Add(_glow);
        Children.Add(new Border { CornerRadius = radius, Background = _fill, Child = child });
        IsKeyboardFocusWithinChanged += (_, _) => Light(IsKeyboardFocusWithin);
        MouseEnter += (_, _) => _fill.Color = FillHover;
        MouseLeave += (_, _) => _fill.Color = Fill;
    }

    /// <summary>Outline on or off (a field that isn't typed in, like the shortcut one, lights it while recording).</summary>
    public void Light(bool on)
    {
        if (on == _lit) return;
        _lit = on;
        _glow.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(on ? 160 : 220)));
    }

    /// <summary>The outline's colour: the page's, or another one (an error).</summary>
    public void Edge(Color? color)
    {
        _edge.Color = color ?? _accent;
        _shine.Color = color ?? _accent;
    }
}

/// <summary>Animated on/off switch, in the colour of its page.</summary>
public sealed class Switch : Border
{
    private readonly Ellipse _knob = new() { Width = 16, Height = 16, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TranslateTransform _move = new();
    private readonly Action<bool> _changed;
    private readonly Color _onColor;
    private bool _on;

    private static readonly Color OffColor = Color.FromArgb(0x24, 255, 255, 255);
    private static readonly Color KnobOn = Color.FromRgb(0x14, 0x0E, 0x1E);

    public Switch(bool on, Action<bool> changed, Color? color = null)
    {
        _on = on;
        _changed = changed;
        _onColor = color ?? Color.FromRgb(0xA7, 0x8B, 0xFA);
        Width = 40;
        Height = 22;
        CornerRadius = new CornerRadius(11);
        Padding = new Thickness(3);
        Cursor = Cursors.Hand;
        _knob.RenderTransform = _move;
        Child = _knob;
        Background = new SolidColorBrush(on ? _onColor : OffColor);
        _knob.Fill = new SolidColorBrush(on ? KnobOn : Colors.White);
        _move.X = on ? 18 : 0;
        MouseLeftButtonUp += (_, _) => Set(!_on);
    }

    private void Set(bool on)
    {
        _on = on;
        SoundService.Play(Sfx.Toggle);
        var ease = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut };
        _move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(on ? 18 : 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        var brush = new SolidColorBrush(((SolidColorBrush)Background).Color);
        Background = brush;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? _onColor : OffColor, TimeSpan.FromMilliseconds(200)));
        var knob = new SolidColorBrush(((SolidColorBrush)_knob.Fill).Color);
        _knob.Fill = knob;
        knob.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? KnobOn : Colors.White, TimeSpan.FromMilliseconds(200)));
        if (on) SettingsWindow.RaiseCheer();
        _changed(on);
    }
}
