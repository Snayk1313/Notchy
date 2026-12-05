using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// 3.0: the home page's widgets — a 4 × 2 grid (the old cards are 2×1), each widget 1×1, 2×1, 1×2, 2×2, 3×1 or 4×1,
/// packed in order with no holes, the rest on more pages (dots, the wheel). Edited right on the page: hold a widget
/// half a second, then ✕ takes it off, the ◢ corner resizes it (snapping to the nearest size), dragging moves it,
/// ‹ › changes its variation, "+ Widget" opens the list. Everything moves and grows with an animation.
/// </summary>
public partial class MainWindow
{
    public static readonly (int w, int h)[] WidgetSizes = { (1, 1), (2, 1), (1, 2), (2, 2), (3, 1), (4, 1) };
    private const int WCols = 4, WRows = 2;
    private const double WGap = 10;

    /// <summary>The variations each widget has (names: keys in Strings.cs); one = none to choose.</summary>
    private static string[] WidgetVariants(string id) => id switch
    {
        "devices" => new[] { "widget.v.bars", "widget.v.rings" },
        "calendar" => new[] { "widget.v.events", "widget.v.month" },
        "clock" => new[] { "widget.v.timer", "widget.v.time" },
        "weather" => new[] { "widget.v.now", "widget.v.hours" },
        "monitor" => new[] { "widget.v.rings", "widget.v.bars", "widget.v.chart" },
        _ => new[] { "" }
    };

    /// <summary>The widgets on the home page, in order (the first time: the cards there were, 2×1).</summary>
    private List<WidgetSpec> Widgets
    {
        get
        {
            if (_widgetIds?.Count != _homeCards.Count)
            {
                // (once, with every widget made: one of each, and a look that no longer exists goes back to the first)
                _widgetIds = _homeCards.Select(c => c.Id).ToHashSet();
                S.Widgets = S.Widgets.GroupBy(w => w.Id).Select(g => g.First()).ToList();
                foreach (var w in S.Widgets) if (w.V < 0 || w.V >= WidgetVariants(w.Id).Length) w.V = 0;
            }
            var known = _widgetIds;
            S.Widgets.RemoveAll(w => !known.Contains(w.Id) || !WidgetSizes.Contains((w.W, w.H)));
            if (S.Widgets.Count == 0 && _homeCards.Count > 0)
            {
                var old = (S.HomeCards ?? new()).Where(known.Contains).Distinct().ToList();
                if (old.Count == 0) old = new() { "claude", "music", "focus", "weather" };
                S.Widgets = old.Select(id => new WidgetSpec { Id = id, W = 2, H = 1, V = id == "devices" && S.DevCardStyle == "rings" ? 1 : 0 }).ToList();
            }
            return S.Widgets;
        }
    }

    private WidgetSpec? Spec(string id) => Widgets.FirstOrDefault(w => w.Id == id);
    private HashSet<string>? _widgetIds;

    // ---- the grid

    private double WidgetPageWidth => HomeTab.ActualWidth > 0 ? HomeTab.ActualWidth : 436;
    private double CellW => (WidgetPageWidth - (WCols - 1) * WGap) / WCols;
    private double CellH => ((OnSide ? SidePageHeight : TopPageHeight) - SidePageBottom - WGap) / WRows;
    private double PageStride => WidgetPageWidth + 60;

    /// <summary>Where each widget goes: first fit, row by row, a new page when one is full.</summary>
    private static List<(int page, int row, int col)> PackWidgets(IReadOnlyList<WidgetSpec> list, out int pages)
    {
        var grids = new List<bool[,]>();
        var at = new List<(int, int, int)>();
        foreach (var w in list)
        {
            for (int p = 0; ; p++)
            {
                if (p == grids.Count) grids.Add(new bool[WRows, WCols]);
                var g = grids[p];
                bool Fits(int r, int c)
                {
                    for (int i = 0; i < w.H; i++)
                        for (int j = 0; j < w.W; j++)
                            if (g[r + i, c + j]) return false;
                    return true;
                }
                (int r, int c)? spot = null;
                for (int r = 0; r <= WRows - w.H && spot == null; r++)
                    for (int c = 0; c <= WCols - w.W && spot == null; c++)
                        if (Fits(r, c)) spot = (r, c);
                if (spot is not { } s) continue;
                for (int i = 0; i < w.H; i++)
                    for (int j = 0; j < w.W; j++)
                        g[s.r + i, s.c + j] = true;
                at.Add((p, s.r, s.c));
                break;
            }
        }
        pages = Math.Max(1, grids.Count);
        return at;
    }

    private int _widgetPage;
    private StackPanel? _widgetDots;
    private readonly Dictionary<string, Rect> _widgetRects = new();
    private HomeCard? _draggingWidget;

    /// <summary>Puts every widget where the grid says, growing and moving there (animate) or at once.</summary>
    private void LayoutWidgets(bool animate)
    {
        if (_homeCards.Count == 0) return;
        HomeTab.RowDefinitions.Clear();
        foreach (var col in HomeTab.ColumnDefinitions) col.Width = new GridLength(1, GridUnitType.Star);
        var list = Widgets;
        var at = PackWidgets(list, out int pages);
        _widgetPage = Math.Clamp(_widgetPage, 0, pages - 1);
        var d = TimeSpan.FromMilliseconds(Dur(animate ? 380 : 0));
        IEasingFunction ease = new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut };
        _widgetRects.Clear();

        int pageDir = Math.Sign(_widgetPage - _lastWidgetPage);
        _lastWidgetPage = _widgetPage;
        bool pageChange = animate && pageDir != 0;
        if (pageChange)
        {
            // a page change: the pages turn like the faces of a cube (they slide, the one going narrows toward the edge
            // it turns on, the one coming widens from the other), fading as they go
            d = TimeSpan.FromMilliseconds(Dur(560));
            _pageEase = new PowerEase { Power = 3, EasingMode = EasingMode.EaseOut };
            FlattenHomeTilts(d + TimeSpan.FromMilliseconds(80));
        }
        IEasingFunction slideEase = pageChange ? _pageEase! : ease;
        foreach (var c in _homeCards)
        {
            int i = list.FindIndex(w => w.Id == c.Id);
            var b = c.Button;
            var (_, move) = Motion(c);
            if (i < 0)
            {
                b.Visibility = Visibility.Collapsed;
                if (_widgetEditors.TryGetValue(c.Id, out var gone)) gone.Visibility = Visibility.Collapsed;
                continue;
            }
            var spec = list[i];
            var (p, r, col) = at[i];
            double x = col * (CellW + WGap) + (p - _widgetPage) * PageStride, y = r * (CellH + WGap);
            double width = spec.W * CellW + (spec.W - 1) * WGap, height = spec.H * CellH + (spec.H - 1) * WGap;
            _widgetRects[c.Id] = new Rect(x, y, width, height);
            Grid.SetRow(b, 0);
            Grid.SetColumn(b, 0);
            Grid.SetColumnSpan(b, WCols);
            b.HorizontalAlignment = HorizontalAlignment.Left;
            b.VerticalAlignment = VerticalAlignment.Top;
            bool wasShown = b.Visibility == Visibility.Visible && b.Opacity > 0.01;
            bool onPage = p == _widgetPage;
            // where its picture is now (its place + what's left of a slide)
            double fromX = b.Margin.Left + move.X, fromY = b.Margin.Top + move.Y;
            if (!wasShown && animate && onPage) { fromX = x + pageDir * PageStride; fromY = y; } // (coming from the page it was on)
            b.Visibility = Visibility.Visible;
            if (c != _draggingWidget)
            {
                // (the right margin gives it room: a page parked to the right, past the grid, would be cut off whole -
                //  going back a page, the one leaving vanished at once instead of turning away)
                b.Margin = new Thickness(x, y, -(x + width), 0);
                bool resize = animate && wasShown && (Math.Abs(b.Width - width) > 0.5 || Math.Abs(c.Card.Height - height) > 0.5);
                if (resize)
                {
                    // only this one is re-drawn while it grows
                    b.BeginAnimation(WidthProperty, new DoubleAnimation(width, d) { EasingFunction = slideEase });
                    c.Card.BeginAnimation(HeightProperty, new DoubleAnimation(height, d) { EasingFunction = slideEase });
                }
                else
                {
                    b.BeginAnimation(WidthProperty, null);
                    c.Card.BeginAnimation(HeightProperty, null);
                    b.Width = width;
                    c.Card.Height = height;
                }
                double dx = fromX - x, dy = fromY - y;
                if (animate && (Math.Abs(dx) > 0.5 || Math.Abs(dy) > 0.5))
                {
                    if (!resize) CacheWidget(c, true);
                    var slideX = new DoubleAnimation(dx, 0, d) { EasingFunction = slideEase };
                    bool leaving = !onPage;
                    slideX.Completed += (_, _) =>
                    {
                        if (!_editingWidgets) CacheWidget(c, false);
                        if (leaving && !b.IsHitTestVisible) { b.Opacity = 0; b.Visibility = Visibility.Collapsed; } // (off the page now)
                    };
                    move.BeginAnimation(TranslateTransform.XProperty, slideX);
                    move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, d) { EasingFunction = slideEase });
                }
                else
                {
                    move.BeginAnimation(TranslateTransform.XProperty, null);
                    move.BeginAnimation(TranslateTransform.YProperty, null);
                    move.X = move.Y = 0;
                }
            }
            b.IsHitTestVisible = onPage;
            TurnPage(c, pageChange && c != _draggingWidget && (onPage || wasShown), onPage, pageDir, x - (p - _widgetPage) * PageStride, y, width, height, d);
            // (another page's widgets: out of sight they're not drawn at all - parked off the page, with their glow, they
            //  kept the island from drawing; sliding away, they go once the slide is over)
            if (pageChange)
            {
                // (Notchy's usual fade, with the slide: the ones arriving come in, the ones leaving go)
                if (!onPage && !wasShown)
                {
                    b.BeginAnimation(OpacityProperty, null);
                    b.Opacity = 0;
                    b.Visibility = Visibility.Collapsed;
                }
                else
                {
                    if (!wasShown) { b.BeginAnimation(OpacityProperty, null); b.Opacity = 0; }
                    b.BeginAnimation(OpacityProperty, new DoubleAnimation(onPage ? 1 : 0, TimeSpan.FromMilliseconds(Dur(onPage ? 420 : 360))));
                }
            }
            else if (!animate || (!onPage && !wasShown))
            {
                b.BeginAnimation(OpacityProperty, null);
                b.Opacity = onPage ? 1 : 0;
                if (!onPage) b.Visibility = Visibility.Collapsed;
            }
            else
            {
                var fade = new DoubleAnimation(onPage ? 1 : 0, TimeSpan.FromMilliseconds(Dur(onPage ? 260 : 320)));
                if (!onPage) fade.Completed += (_, _) => { if (b.Opacity < 0.02 && !b.IsHitTestVisible) b.Visibility = Visibility.Collapsed; };
                b.BeginAnimation(OpacityProperty, fade);
            }
            ApplyWidgetLook(c, spec);
            // (the one being dragged keeps its editor: it holds the mouse until it's let go)
            PlaceWidgetEditor(c, new Rect(x, y, width, height), animate && c != _draggingWidget && !pageChange, c == _draggingWidget || (onPage && !pageChange));
        }
        if (pageChange && _editingWidgets)
        {
            // (the editors come back once the widgets are in place)
            var back = new DispatcherTimer { Interval = d };
            back.Tick += (_, _) => { back.Stop(); if (_editingWidgets) foreach (var w in Widgets) if (_widgetEditors.TryGetValue(w.Id, out var e2) && _widgetRects.TryGetValue(w.Id, out var r2) && r2.X >= -1 && r2.X < WidgetPageWidth) e2.Visibility = Visibility.Visible; };
            back.Start();
        }
        // (the wheel anywhere on the page, even between widgets)
        HomeTab.Background = Brushes.Transparent;
        // (the other pages' widgets slide out of sight: the page is clipped a little wider than it, for the glows)
        HomeTab.Clip = new RectangleGeometry(new Rect(-26, -60, WidgetPageWidth + 52, (OnSide ? SidePageHeight : TopPageHeight) + 120));

        // the page dots under the grid (more than one page)
        if (_widgetDots == null)
        {
            _widgetDots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumnSpan(_widgetDots, WCols);
            Panel.SetZIndex(_widgetDots, 30);
            HomeTab.Children.Add(_widgetDots);
            HomeTab.MouseWheel += (_, e) =>
            {
                if (_widgetPageCount < 2) return;
                e.Handled = true;
                ShowWidgetPage(_widgetPage + (e.Delta < 0 ? 1 : -1));
            };
        }
        _widgetPageCount = pages;
        // (just under the last row of widgets, in the middle of the strip kept for them: clear of the tabs at the top,
        //  and the same on a side, where the page itself ends at the widgets)
        double dotsTop = WRows * CellH + (WRows - 1) * WGap + (SidePageBottom - 5) / 2;
        _widgetDots.Margin = new Thickness(0, dotsTop, 0, -(dotsTop + 20)); // (room below: past the page's end it would be cut off whole)
        _widgetDots.Children.Clear();
        if (pages > 1)
            for (int k = 0; k < pages; k++)
            {
                int page = k;
                var dot = new Border { Width = k == _widgetPage ? 12 : 5, Height = 5, CornerRadius = new CornerRadius(2.5), Margin = new Thickness(2.5, 0, 2.5, 0), Background = k == _widgetPage ? Brushes.White : White(0x55), Cursor = Cursors.Hand };
                Tap(dot, () => ShowWidgetPage(page));
                _widgetDots.Children.Add(dot);
            }

    }

    private int _lastWidgetPage;
    private IEasingFunction? _pageEase;
    private readonly Dictionary<string, (RotateTransform rot, TranslateTransform move)> _widgetMotion = new();
    private readonly Dictionary<string, ScaleTransform> _widgetLift = new();

    /// <summary>A widget's wiggle and slide, on its picture (outside its cache, so moving it never re-draws it).</summary>
    private (RotateTransform rot, TranslateTransform move) Motion(HomeCard c)
    {
        if (_widgetMotion.TryGetValue(c.Id, out var m)) return m;
        m = (new RotateTransform(), new TranslateTransform());
        var lift = new ScaleTransform();
        _widgetLift[c.Id] = lift;
        var turn = new ScaleTransform(); // (a page change: the page turning like a cube's face, see TurnPage)
        _widgetTurn[c.Id] = turn;
        if (c.Button.Content is FrameworkElement layers)
        {
            layers.RenderTransformOrigin = new Point(0.5, 0.5);
            layers.RenderTransform = new TransformGroup { Children = { m.rot, lift, turn, m.move } };
        }
        _widgetMotion[c.Id] = m;
        return m;
    }

    private readonly Dictionary<string, ScaleTransform> _widgetTurn = new();

    /// <summary>
    /// A page change's turn for one widget (2D: no perspective here, so the turn is the page narrowing toward the edge
    /// it turns on, a little shorter too). Going forward, the page leaving turns on its left edge and the one coming on
    /// its right; back, the other way round. Anything else: flat.
    /// </summary>
    private void TurnPage(HomeCard c, bool turning, bool coming, int dir, double xInPage, double y, double width, double height, TimeSpan d)
    {
        if (!_widgetTurn.TryGetValue(c.Id, out var turn)) return;
        if (!turning)
        {
            turn.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            turn.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            turn.ScaleX = turn.ScaleY = 1;
            return;
        }
        // the edge it turns on, and the page's middle, from this widget's centre (its transforms work from there)
        bool onLeftEdge = coming ? dir < 0 : dir > 0;
        double pageH = (OnSide ? SidePageHeight : TopPageHeight) - SidePageBottom;
        turn.CenterX = (onLeftEdge ? 0 : WidgetPageWidth) - xInPage - width / 2;
        turn.CenterY = pageH / 2 - y - height / 2;
        const double narrow = 0.72, shorter = 0.93;
        var ease = new PowerEase { Power = 3, EasingMode = EasingMode.EaseOut };
        turn.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(coming ? narrow : 1, coming ? 1 : narrow, d) { EasingFunction = ease });
        turn.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(coming ? shorter : 1, coming ? 1 : shorter, d) { EasingFunction = ease });
    }

    /// <summary>While a widget moves or wiggles, a ready picture of it (its glow included) moves instead of re-drawing it every frame.</summary>
    private void CacheWidget(HomeCard c, bool on)
    {
        if (c.Button.Content is not FrameworkElement layers) return;
        if (!on) { layers.CacheMode = null; return; }
        if (layers.CacheMode != null) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        // (not snapped to the screen's pixels: a picture that turns a little would jump from pixel to pixel instead of gliding)
        // (drawn at twice the screen's size: turned, it's resampled, and from a bigger picture it stays sharp)
        layers.CacheMode = new BitmapCache(dpi.DpiScaleX * 2);
        RenderOptions.SetBitmapScalingMode(layers, BitmapScalingMode.HighQuality);
    }

    private int _widgetPageCount = 1;

    private void ShowWidgetPage(int page)
    {
        page = Math.Clamp(page, 0, _widgetPageCount - 1);
        if (page == _widgetPage) return;
        _widgetPage = page;
        SoundService.Play(Sfx.Click);
        LayoutWidgets(animate: true);
    }

    // ---- editing

    private bool _editingWidgets, _widgetTestNoSave;
    private DispatcherTimer? _holdTimer;
    private Button? _holdButton;
    private Point _holdAt;
    private StackPanel? _editChips;
    private readonly Dictionary<string, Grid> _widgetEditors = new();

    /// <summary>Hold a widget half a second (or right-click it): edit mode.</summary>
    private void HookWidgetHold(HomeCard c)
    {
        var b = c.Button;
        b.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_editingWidgets) return;
            _holdButton = b;
            _holdAt = e.GetPosition(this);
            _holdTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _holdTimer.Tick -= HoldDone;
            _holdTimer.Tick += HoldDone;
            _holdTimer.Stop();
            _holdTimer.Start();
        };
        b.PreviewMouseMove += (_, e) =>
        {
            if (_holdButton == b && (e.GetPosition(this) - _holdAt).Length > 6) StopHold();
        };
        b.PreviewMouseLeftButtonUp += (_, _) => StopHold();
        b.MouseLeave += (_, _) => StopHold();
    }

    private void StopHold()
    {
        _holdTimer?.Stop();
        _holdButton = null;
    }

    private void HoldDone(object? sender, EventArgs e)
    {
        _holdTimer?.Stop();
        var b = _holdButton;
        _holdButton = null;
        if (b == null) return;
        b.ReleaseMouseCapture(); // (so letting go doesn't also open the tab)
        EnterWidgetEdit();
        // (still holding: it's picked up at once, and follows the mouse until it's let go)
        if (_homeCards.FirstOrDefault(h => h.Button == b) is { } c && Mouse.LeftButton == MouseButtonState.Pressed && _widgetEditors.TryGetValue(c.Id, out var ed))
            BeginWidgetDrag(c, ed, Mouse.GetPosition(HomeTab), pickedUp: true);
    }

    private const double WidgetSwayEdgePx = 1.2; // (how far a widget's ends go each way)
    private const int WidgetSwayMs = 170;

    private void EnterWidgetEdit()
    {
        if (_editingWidgets || _tab != Tab.Home) return;
        _editingWidgets = true;
        SoundService.Play(Sfx.Toggle);
        SetMoreOpen(false);
        // the header: "+ Widget" and "Pronto" in place of the date
        if (_editChips == null)
        {
            _editChips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), Visibility = Visibility.Collapsed };
            _editChips.Children.Add(HeaderChip("", "widget.add", White(0x1F), Brushes.White, OpenWidgetsList));
            _editChips.Children.Add(HeaderChip("", "widget.done", Brushes.White, new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)), ExitWidgetEdit));
            var right = (StackPanel)MoreButton.Parent;
            right.Children.Insert(right.Children.IndexOf(MoreButton), _editChips);
            foreach (var chip in _editChips.Children.OfType<Border>())
                if (chip.Child is StackPanel sp && sp.Children[1] is TextBlock tb && tb.Tag is string key) tb.Text = Loc.T(key);
        }
        // first the header's own things fade away (the date, "⋯", the pencil); only then the chips and the widgets' buttons come
        foreach (var ed in _widgetEditors.Values) { ed.BeginAnimation(OpacityProperty, null); ed.Opacity = 0; }
        UpdateWidgetPencil();
        EditFade(MoreButton, false, () => _editingWidgets, gone: Visibility.Visible); // (only fades: it keeps its room until the chips take it)
        EditFade(_headerWave, false, () => _editingWidgets, gone: Visibility.Visible);
        EditFade(_headerCenter, false, () => _editingWidgets, gone: Visibility.Hidden, after: () =>
        {
            // the battery and the bell slide over to where they sit beside the chips (the chips' room is there, still unseen)
            _waveHeld = true;
            double slid = SlideHeader(() =>
            {
                MoreButton.Visibility = Visibility.Collapsed;
                _headerWave.Visibility = Visibility.Collapsed;
                _editChips!.BeginAnimation(OpacityProperty, null);
                _editChips.Opacity = 0;
                _editChips.Visibility = Visibility.Visible;
            });
            PopEditors(true);
            // and once they're there, the chips come
            AfterMs(slid, () => { if (_editingWidgets) EditFade(_editChips!, true, () => _editingWidgets, slide: 12); });
        });
        foreach (var c in _homeCards)
        {
            // the widgets sway gently (a ready picture of each, so it costs nothing); their buttons rest under the editor
            var (rot, _) = Motion(c);
            CacheWidget(c, true);
            // (big enough to read as a sway - a fraction of a pixel looked stuck - and quick, each one out of step with the others)
            // (the same swing at the ends for every size: a wide one turns less)
            double w = Math.Max(40, c.Button.ActualWidth > 0 ? c.Button.ActualWidth : CellW);
            double deg = Math.Clamp(Math.Atan(WidgetSwayEdgePx / (w / 2)) * 180 / Math.PI, 0.3, 1.0);
            var sway = new DoubleAnimation(-deg, deg, TimeSpan.FromMilliseconds(WidgetSwayMs))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                BeginTime = TimeSpan.FromMilliseconds(-Random.Shared.Next(0, 2 * WidgetSwayMs)) // (already under way: no widget starts from a stop)
            };
            rot.BeginAnimation(RotateTransform.AngleProperty, sway);
        }
        LayoutWidgets(animate: false);
        FaceReact(Mood.Curious, 0.5);
    }

    private void ExitWidgetEdit()
    {
        if (!_editingWidgets) return;
        _editingWidgets = false;
        _draggingWidget = null;
        // the chips go first; then the header's own things come back (the date, "⋯", the pencil)
        void HeaderBack()
        {
            // the battery and the bell slide back to their own places ("⋯" keeps its room, still unseen)
            double slid = SlideHeader(() =>
            {
                if (_editChips != null) _editChips.Visibility = Visibility.Collapsed;
                MoreButton.BeginAnimation(OpacityProperty, null);
                MoreButton.Opacity = 0;
                MoreButton.Visibility = Visibility.Visible;
            });
            // and once they're there, the rest fades in
            AfterMs(slid, () =>
            {
                if (_editingWidgets) return;
                _waveHeld = false;
                EditFade(_headerWave, true, () => !_editingWidgets);
                EditFade(MoreButton, true, () => !_editingWidgets);
                EditFade(_headerCenter, true, () => !_editingWidgets);
                UpdateWidgetPencil();
            });
        }
        if (_editChips is { Visibility: Visibility.Visible }) EditFade(_editChips, false, () => !_editingWidgets, gone: Visibility.Hidden, slide: 12, after: HeaderBack);
        else HeaderBack();
        foreach (var c in _homeCards)
        {
            var (rot, _) = Motion(c);
            rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(Dur(150))));
            CacheWidget(c, false);
        }
        PopEditors(false);
        if (!_widgetTestNoSave) S.Save();
        LayoutWidgets(animate: true);
    }

    /// <summary>Edit mode's buttons on the widgets: they grow in (a little bounce) and shrink away, fading.</summary>
    private void PopEditors(bool show)
    {
        var d = TimeSpan.FromMilliseconds(Dur(show ? 300 : 180));
        foreach (var ed in _widgetEditors.Values)
        {
            if (!show && ed.Visibility != Visibility.Visible) continue;
            foreach (var x in ed.Children.OfType<FrameworkElement>())
            {
                if (x.RenderTransform is not ScaleTransform st || st.IsFrozen)
                {
                    x.RenderTransform = st = new ScaleTransform();
                    x.RenderTransformOrigin = new Point(0.5, 0.5);
                }
                IEasingFunction e = show ? new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } : new CubicEase { EasingMode = EasingMode.EaseIn };
                var grow = new DoubleAnimation(show ? 0.4 : 1, show ? 1 : 0.4, d) { EasingFunction = e };
                st.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            }
            var fade = new DoubleAnimation(show ? 0 : 1, show ? 1 : 0, show ? TimeSpan.FromMilliseconds(Dur(200)) : d);
            var me = ed;
            if (!show) fade.Completed += (_, _) => { if (!_editingWidgets) me.Visibility = Visibility.Collapsed; };
            ed.BeginAnimation(OpacityProperty, fade);
        }
    }

    /// <summary>The header's right-hand icons change places (chips in or out): each slides from where it was to where it is now.</summary>
    private double SlideHeader(Action change)
    {
        double ms = 0;
        var row = (Panel)MoreButton.Parent;
        var before = row.Children.OfType<FrameworkElement>().Where(x => x.IsVisible).ToDictionary(x => x, x => x.TranslatePoint(new Point(), this).X);
        change();
        UpdateLayout();
        foreach (var (x, was) in before)
        {
            if (!x.IsVisible || x == _editChips || x == MoreButton) continue;
            double dx = was - x.TranslatePoint(new Point(), this).X;
            if (Math.Abs(dx) < 0.5) continue;
            // (a button with its own press effect, like "Atualizar", just moves: its transform stays the style's)
            if (x.RenderTransform is not TranslateTransform tt || tt.IsFrozen)
            {
                if (x.RenderTransform != Transform.Identity) continue;
                x.RenderTransform = tt = new TranslateTransform();
            }
            dx += tt.X; // (already on its way: from where it shows now)
            ms = Dur(320);
            tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        }
        return ms;
    }

    /// <summary>Runs <paramref name="a"/> after <paramref name="ms"/> (at once when 0).</summary>
    private void AfterMs(double ms, Action a)
    {
        if (ms <= 0) { a(); return; }
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); a(); };
        t.Start();
    }

    /// <summary>A piece of the header coming or going in edit mode: a fade (and a short slide); still() says it's still wanted at the end.</summary>
    private void EditFade(FrameworkElement el, bool show, Func<bool> still, Visibility gone = Visibility.Collapsed, double slide = 0, Action? after = null)
    {
        var d = TimeSpan.FromMilliseconds(Dur(show ? 240 : 160));
        IEasingFunction ease = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn };
        var a = new DoubleAnimation { To = show ? 1 : 0, Duration = d, EasingFunction = ease };
        if (show && el.Visibility != Visibility.Visible) a.From = 0;
        a.Completed += (_, _) =>
        {
            if (!still()) return;
            if (!show) el.Visibility = gone;
            after?.Invoke();
        };
        if (show) el.Visibility = Visibility.Visible;
        el.BeginAnimation(OpacityProperty, a);
        if (slide == 0) return;
        if (el.RenderTransform is not TranslateTransform tt || tt.IsFrozen) el.RenderTransform = tt = new TranslateTransform();
        tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(show ? slide : 0, show ? 0 : slide, d) { EasingFunction = ease });
    }

    /// <summary>The editing layer over a widget: ✕, ◢, ‹ › and the whole widget to drag.</summary>
    private void PlaceWidgetEditor(HomeCard c, Rect r, bool animate, bool onPage)
    {
        if (!_widgetEditors.TryGetValue(c.Id, out var ed))
        {
            ed = BuildWidgetEditor(c);
            _widgetEditors[c.Id] = ed;
        }
        if (_editingWidgets) ed.Visibility = onPage ? Visibility.Visible : Visibility.Collapsed; // (leaving edit mode: they shrink away first, PopEditors)
        if (c == _draggingWidget) return; // (it follows the mouse, with its widget)
        var margin = new Thickness(r.X, r.Y, 0, 0);
        // (a new editor has no size yet: an animation from "no size" fails on every frame and the island stops drawing)
        if (animate && !double.IsNaN(ed.Width) && !double.IsNaN(ed.Height))
        {
            var d = TimeSpan.FromMilliseconds(Dur(380));
            var ease = new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut };
            ed.BeginAnimation(MarginProperty, new ThicknessAnimation(margin, d) { EasingFunction = ease });
            ed.BeginAnimation(WidthProperty, new DoubleAnimation(r.Width, d) { EasingFunction = ease });
            ed.BeginAnimation(HeightProperty, new DoubleAnimation(r.Height, d) { EasingFunction = ease });
        }
        else
        {
            ed.BeginAnimation(MarginProperty, null);
            ed.BeginAnimation(WidthProperty, null);
            ed.BeginAnimation(HeightProperty, null);
            ed.Margin = margin;
            ed.Width = r.Width;
            ed.Height = r.Height;
        }
        // the variation dots and the size
        if (ed.Tag is (StackPanel variants, TextBlock size))
        {
            var spec = Spec(c.Id);
            size.Text = spec == null ? "" : $"{spec.W}×{spec.H}";
            var names = WidgetVariants(c.Id);
            ((FrameworkElement)variants.Parent).Visibility = names.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            variants.Children[3].Visibility = spec?.W > 1 ? Visibility.Visible : Visibility.Collapsed; // (1 wide: just ‹ • ›)
            if (names.Length > 1 && spec != null)
            {
                var dots = (StackPanel)variants.Children[1];
                dots.Children.Clear();
                for (int k = 0; k < names.Length; k++)
                    dots.Children.Add(new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(2, 0, 2, 0), Background = k == spec.V ? Brushes.White : White(0x66) });
                ((TextBlock)variants.Children[3]).Text = Loc.T(names[spec.V]);
            }
        }
    }

    private Grid BuildWidgetEditor(HomeCard c)
    {
        var ed = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent, Cursor = Cursors.SizeAll, Visibility = Visibility.Collapsed };
        Grid.SetColumnSpan(ed, WCols);
        Panel.SetZIndex(ed, 20);

        Border Dark(double size) => new() { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), Cursor = Cursors.Hand };

        // ✕: off the page
        var remove = Dark(18);
        remove.HorizontalAlignment = HorizontalAlignment.Left;
        remove.VerticalAlignment = VerticalAlignment.Top;
        remove.Margin = new Thickness(-4, -4, 0, 0);
        remove.Child = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 8, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Tap(remove, () =>
        {
            if (Widgets.Count <= 1) return; // (one at least)
            Widgets.RemoveAll(w => w.Id == c.Id);
            LayoutWidgets(animate: true);
        });
        ed.Children.Add(remove);

        // ◢: drag to resize, snapping to the nearest size
        var corner = new Border { Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Background = Brushes.Transparent, Cursor = Cursors.SizeNWSE,
            Child = new System.Windows.Shapes.Path { Data = Geometry.Parse("M14,4 V14 H4"), Stroke = Brushes.White, StrokeThickness = 2.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Margin = new Thickness(2) } };
        ed.Children.Add(corner);
        Point start = default;
        (int w, int h) from = default;
        corner.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (Spec(c.Id) is not { } s) return;
            start = e.GetPosition(HomeTab);
            from = (s.W, s.H);
            corner.CaptureMouse();
        };
        corner.MouseMove += (_, e) =>
        {
            if (!corner.IsMouseCaptured || Spec(c.Id) is not { } s) return;
            var now = e.GetPosition(HomeTab);
            double w = from.w + (now.X - start.X) / (CellW + WGap), h = from.h + (now.Y - start.Y) / (CellH + WGap);
            var best = WidgetSizes.OrderBy(z => (z.w - w) * (z.w - w) + (z.h - h) * (z.h - h)).First();
            if (best == (s.W, s.H)) return;
            s.W = best.w;
            s.H = best.h;
            SoundService.Play(Sfx.Click);
            LayoutWidgets(animate: true);
        };
        corner.MouseLeftButtonUp += (_, e) => { e.Handled = true; corner.ReleaseMouseCapture(); };

        // ‹ variation ›
        var variants = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
        var prev = Dark(16);
        prev.Child = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 7, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var next = Dark(16);
        next.Child = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 7, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
        var name = new TextBlock { FontSize = 8.5, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) };
        variants.Children.Add(prev);
        variants.Children.Add(dots);
        variants.Children.Add(next);
        variants.Children.Add(name);
        void Step(int d)
        {
            if (Spec(c.Id) is not { } s) return;
            int n = WidgetVariants(c.Id).Length;
            if (n < 2) return;
            s.V = ((s.V + d) % n + n) % n;
            LayoutWidgets(animate: true);
            UpdateExtraCards();
        }
        Tap(prev, () => Step(-1));
        Tap(next, () => Step(1));
        ed.MouseWheel += (_, e) => { if (WidgetVariants(c.Id).Length > 1) { e.Handled = true; Step(e.Delta < 0 ? 1 : -1); } };
        var variantsBack = new Border { Child = variants, Background = new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)), CornerRadius = new CornerRadius(10), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) };
        ed.Children.Add(variantsBack);

        // the size, top right
        var size = new TextBlock { FontSize = 8.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
        ed.Children.Add(new Border { Child = size, Background = new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), CornerRadius = new CornerRadius(6), Padding = new Thickness(5, 1, 5, 1), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 4, 0), IsHitTestVisible = false });
        ed.Tag = (variants, size);

        // drag the widget anywhere: it follows the mouse; the others make room where it's going
        ed.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            BeginWidgetDrag(c, ed, e.GetPosition(HomeTab), pickedUp: false);
        };
        ed.MouseMove += (_, e) => { if (ed.IsMouseCaptured) DragWidget(c, ed, e.GetPosition(HomeTab)); };
        ed.MouseLeftButtonUp += (_, e) => { e.Handled = true; DropWidget(c, ed); };
        ed.LostMouseCapture += (_, _) => { if (_draggingWidget == c) DropWidget(c, ed); };

        HomeTab.Children.Add(ed);
        return ed;
    }

    private Point _dragGrab;
    private Thickness _dragOrigin;
    private bool _dragMoving;
    private DateTime _dragLastMove, _dragEdgeSince;

    private void BeginWidgetDrag(HomeCard c, Grid ed, Point at, bool pickedUp)
    {
        _dragGrab = at;
        _dragOrigin = new Thickness(c.Button.Margin.Left + Motion(c).move.X, c.Button.Margin.Top + Motion(c).move.Y, 0, 0);
        _dragMoving = false;
        _dragEdgeSince = DateTime.MinValue;
        ed.CaptureMouse();
        if (pickedUp) StartMoving(c, ed);
    }

    private void StartMoving(HomeCard c, Grid ed)
    {
        _dragMoving = true;
        _draggingWidget = c;
        Panel.SetZIndex(c.Button, 15);
        var (_, move) = Motion(c);
        move.BeginAnimation(TranslateTransform.XProperty, null);
        move.BeginAnimation(TranslateTransform.YProperty, null);
        move.X = move.Y = 0;
        c.Button.Margin = _dragOrigin;
        ed.BeginAnimation(MarginProperty, null);
        ed.Margin = _dragOrigin;
        // (lifted a little: its own scale, not the button's, which comes frozen from the style)
        Motion(c);
        var lift = _widgetLift[c.Id];
        lift.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.05, TimeSpan.FromMilliseconds(Dur(140))));
        lift.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.05, TimeSpan.FromMilliseconds(Dur(140))));
    }

    private void DragWidget(HomeCard c, Grid ed, Point now)
    {
        if (!_dragMoving)
        {
            if ((now - _dragGrab).Length < 5) return;
            StartMoving(c, ed);
        }
        var m = new Thickness(_dragOrigin.Left + now.X - _dragGrab.X, _dragOrigin.Top + now.Y - _dragGrab.Y, 0, 0);
        c.Button.Margin = ed.Margin = m;

        // at the edge of the page a moment: the next (or previous) page
        double w = WidgetPageWidth;
        int edge = now.X > w - 14 ? 1 : now.X < 14 ? -1 : 0;
        if (edge == 0) _dragEdgeSince = DateTime.MinValue;
        else if (_dragEdgeSince == DateTime.MinValue) _dragEdgeSince = DateTime.Now;
        else if ((DateTime.Now - _dragEdgeSince).TotalMilliseconds > 550)
        {
            _dragEdgeSince = DateTime.Now;
            int target = _widgetPage + edge;
            if (target >= 0 && (target < _widgetPageCount || edge > 0))
            {
                MoveDraggedToPage(c, target);
                return;
            }
        }

        if ((DateTime.Now - _dragLastMove).TotalMilliseconds < 220) return; // (one move at a time: no flicker back and forth)
        var list = Widgets;
        int from = list.FindIndex(x => x.Id == c.Id);
        if (from < 0) return;
        // where the widget is held now (its middle), and every place it could take in the list: the one that puts it
        // nearest wins (the others make room: a 2×2 dropped among 2×1s pushes them along)
        var me = list[from];
        double mw = me.W * CellW + (me.W - 1) * WGap, mh = me.H * CellH + (me.H - 1) * WGap;
        var held = new Point(m.Left + mw / 2, m.Top + mh / 2);
        var others = list.Where(x => x != me).ToList();
        int best = from;
        double bestDist = double.MaxValue, nowDist = double.MaxValue;
        for (int k = 0; k <= others.Count; k++)
        {
            var trial = new List<WidgetSpec>(others);
            trial.Insert(k, me);
            var spot = PackWidgets(trial, out _)[k];
            if (spot.page != _widgetPage) continue;
            var center = new Point(spot.col * (CellW + WGap) + mw / 2, spot.row * (CellH + WGap) + mh / 2);
            double dist = (center - held).Length;
            if (k == from) nowDist = dist;
            if (dist < bestDist) { bestDist = dist; best = k; }
        }
        if (best != from && bestDist < nowDist - 12)
        {
            list.RemoveAt(from);
            list.Insert(best, me);
            Reflow();
        }

        void Reflow()
        {
            _dragLastMove = DateTime.Now;
            SoundService.Play(Sfx.Click);
            LayoutWidgets(animate: true);
        }
    }

    /// <summary>Dragged to the edge: the widget goes along to that page (a new one, past the last).</summary>
    private void MoveDraggedToPage(HomeCard c, int page)
    {
        var list = Widgets;
        int from = list.FindIndex(x => x.Id == c.Id);
        if (from < 0) return;
        var at = PackWidgets(list, out _);
        var me = list[from];
        list.RemoveAt(from);
        at.RemoveAt(from);
        // in front of the first widget on that page, or at the very end
        int first = at.FindIndex(a => a.page == page);
        list.Insert(first < 0 ? list.Count : first, me);
        _widgetPage = page;
        _dragLastMove = DateTime.Now;
        SoundService.Play(Sfx.Click);
        LayoutWidgets(animate: true);
    }

    private void DropWidget(HomeCard c, Grid ed)
    {
        if (ed.IsMouseCaptured) ed.ReleaseMouseCapture();
        if (!_dragMoving) return;
        _dragMoving = false;
        _draggingWidget = null;
        Panel.SetZIndex(c.Button, 0);
        if (_widgetLift.TryGetValue(c.Id, out var lift))
        {
            lift.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(Dur(160))));
            lift.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(Dur(160))));
        }
        LayoutWidgets(animate: true);
    }

    // ---- from the list: hold a widget (or one of its sizes) and it's carried to the home page, to drop anywhere

    private void HoldToPick(FrameworkElement el, Action pick)
    {
        DispatcherTimer? timer = null;
        Point at = default;
        void Stop() { timer?.Stop(); timer = null; }
        el.PreviewMouseLeftButtonDown += (_, e) =>
        {
            at = e.GetPosition(this);
            Stop();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
            timer.Tick += (_, _) => { Stop(); pick(); };
            timer.Start();
        };
        el.PreviewMouseMove += (_, e) =>
        {
            // (pulled away while pressed: picked up at once)
            if (timer == null || (e.GetPosition(this) - at).Length < 8) return;
            Stop();
            if (e.LeftButton == MouseButtonState.Pressed) pick();
        };
        el.PreviewMouseLeftButtonUp += (_, _) => Stop();
    }

    private void PickFromList(HomeCard c, int w, int h, int v)
    {
        var s = Spec(c.Id);
        if (s == null) Widgets.Add(s = new WidgetSpec { Id = c.Id });
        s.W = w;
        s.H = h;
        s.V = v;
        _openWidgetRow = null;
        SoundService.Play(Sfx.Click);
        CloseSubPage(animate: true);
        var at = PackWidgets(Widgets, out _);
        _widgetPage = at[Widgets.IndexOf(s)].page;
        LayoutWidgets(animate: false);
        UpdateExtraCards();
        // once the home page is back: the widget under the mouse, following it until it's let go
        Dispatcher.BeginInvoke(() =>
        {
            if (!_widgetEditors.TryGetValue(c.Id, out var ed)) return;
            if (Mouse.LeftButton != MouseButtonState.Pressed && !_widgetTestNoSave) { S.Save(); return; }
            var p = Mouse.GetPosition(HomeTab);
            double mw = w * CellW + (w - 1) * WGap, mh = h * CellH + (h - 1) * WGap;
            _dragGrab = p;
            _dragOrigin = new Thickness(p.X - mw / 2, p.Y - mh / 2, 0, 0);
            _dragEdgeSince = DateTime.MinValue;
            ed.Visibility = Visibility.Visible;
            ed.CaptureMouse();
            StartMoving(c, ed);
            DragWidget(c, ed, p);
        }, DispatcherPriority.Loaded);
    }

    // ---- the pencil next to the title on the home page: edit the widgets

    private Border? _widgetPencil;

    private void UpdateWidgetPencil()
    {
        if (_widgetPencil == null)
        {
            _widgetPencil = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = White(0x1A), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "\uE70F", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 9.5, Foreground = White(0xDD), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            _widgetPencil.MouseEnter += (_, _) => _widgetPencil.Background = White(0x33);
            _widgetPencil.MouseLeave += (_, _) => _widgetPencil.Background = White(0x1A);
            Tap(_widgetPencil, EnterWidgetEdit);
            ((Panel)HeaderA.Parent).Children.Add(_widgetPencil);
        }
        bool want = _tab == Tab.Home && !_editingWidgets;
        if (want == _pencilWanted) return;
        bool fade = _pencilWanted != null && _tab == Tab.Home; // (edit mode in and out: it fades; another tab: at once)
        _pencilWanted = want;
        if (fade) EditFade(_widgetPencil, want, () => _pencilWanted == want);
        else
        {
            _widgetPencil.BeginAnimation(OpacityProperty, null);
            _widgetPencil.Opacity = 1;
            _widgetPencil.Visibility = want ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private bool? _pencilWanted;
    private bool _waveHeld; // (edit mode: the header's wave stays away until the battery and the bell are back)

    /// <summary>The widgets list, from "+ Widget" (the island shows "‹ Widgets").</summary>
    private void OpenWidgetsList() => OpenHomeCardsPage();
}

/// <summary>A widget on the home page: which, its size in cells and its variation.</summary>
public sealed class WidgetSpec
{
    public string Id { get; set; } = "";
    public int W { get; set; } = 2;
    public int H { get; set; } = 1;
    public int V { get; set; }
}
