using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Notchy;

/// <summary>
/// After an update with notes (WhatsNew.cs), the small island says "✦ What's new in Notchy 2.0" with happy
/// golden eyes; opening it shows the Novidades tab: highlight cards (a little animation each, passing by
/// themselves or with the arrows) and "See all" with the full notes. Shown once; later from Settings → About.
/// New installs don't get it (they just met the app).
/// </summary>
public partial class MainWindow
{
    private static readonly Color NewsGold = Color.FromRgb(0xFF, 0xD3, 0x6B);
    private bool _whatsNewPending;
    private bool _whatsNewTeased; // the notice already showed itself once this time (over whatever the island had)

    private Border? _newsCard;
    private Grid? _newsArt;
    private TextBlock? _newsTag, _newsTitle, _newsText;
    private StackPanel? _newsDots;
    private Grid? _newsList;
    private ScrollViewer? _newsScroll;
    private TextBlock? _newsAllText;
    private Border? _newsPrev, _newsNext;
    private int _newsIndex;
    private double _newsShownAt;
    private bool _newsManual;
    private readonly List<Action<double>> _newsArtFrames = new();

    private void InitWhatsNew()
    {
        if (AppSettings.WasFirstRun) S.LastSeenNotes = WhatsNew.Version; // a new install: nothing is "new" yet
        else if (S.LastSeenNotes != WhatsNew.Version) _whatsNewPending = true;
        if (AppSettings.WasFirstRun) S.Save();
        BuildNewsTab();
    }

    /// <summary>Opens the island on the Novidades tab (Settings → About).</summary>
    public void ShowWhatsNew()
    {
        SelectTab(Tab.News, animate: false);
        _clickOpened = true;
        _hoverRequested = false;
        UpdateState();
        if (_state == IslandState.Expanded && _tab != Tab.News) SelectTab(Tab.News, animate: true);
    }

    private void MarkWhatsNewSeen()
    {
        if (!_whatsNewPending && S.LastSeenNotes == WhatsNew.Version) return;
        _whatsNewPending = false;
        S.LastSeenNotes = WhatsNew.Version;
        S.Save();
    }

    // ------------------------------------------------------------------ the small island

    /// <summary>Wide enough for "✦ What's new in Notchy 2.0" on a single line, whatever the language.</summary>
    private double WhatsNewWidth()
    {
        WhatsNewText.Text = Loc.F("news.compact", WhatsNew.Version);
        WhatsNewText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(WhatsNewText.DesiredSize.Width) + 20 + 13 + 8 + 9 + 24 + 20;
    }

    private void UpdateWhatsNewCompact()
    {
        if (_state != IslandState.Compact || _compactMode != CompactMode.WhatsNew) return;
        double t = AnimNow;
        double tw = 0.5 + 0.5 * Math.Sin(t * Math.PI * 2 / 1.4);
        WhatsNewSparkScale.ScaleX = WhatsNewSparkScale.ScaleY = 0.78 + 0.22 * tw;
        WhatsNewSparkRotate.Angle = 20 * (1 - tw);
        WhatsNewSpark.Opacity = 0.65 + 0.35 * tw;
        WhatsNewEyesBob.Y = -1.5 * (0.5 + 0.5 * Math.Sin(t * Math.PI * 2));
        WhatsNewLine.Opacity = 0.25 + 0.6 * (0.5 + 0.5 * Math.Sin(t * Math.PI * 2 / 2.2));
    }

    // ------------------------------------------------------------------ the tab

    private void BuildNewsTab()
    {
        NewsTab.Children.Clear();
        NewsTab.RowDefinitions.Clear();
        NewsTab.RowDefinitions.Add(new RowDefinition());
        NewsTab.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });

        // a highlight: its picture on the left, what it is on the right
        _newsArt = new Grid { ClipToBounds = true };
        var artBox = new Border { CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromArgb(0x55, 0, 0, 0)), Child = _newsArt };
        _newsTag = new TextBlock { FontSize = 10, FontWeight = FontWeights.ExtraBold, Margin = new Thickness(0, 0, 0, 4) };
        _newsTitle = new TextBlock { FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
        _newsText = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xBB, 255, 255, 255)), TextWrapping = TextWrapping.Wrap, LineHeight = 17 };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 4, 0) };
        texts.Children.Add(_newsTag);
        texts.Children.Add(_newsTitle);
        texts.Children.Add(_newsText);
        var cardGrid = new Grid();
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(164) });
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition());
        cardGrid.Children.Add(artBox);
        Grid.SetColumn(texts, 1);
        cardGrid.Children.Add(texts);
        _newsCard = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(12), Child = cardGrid, RenderTransform = new TranslateTransform() };
        NewsTab.Children.Add(_newsCard);

        // see all: the full notes
        var list = new StackPanel { Margin = new Thickness(2, 0, 8, 6) };
        foreach (var s in WhatsNew.Sections)
        {
            list.Children.Add(new TextBlock
            {
                Text = s.Title, FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0x77, 255, 255, 255)), Margin = new Thickness(0, 10, 0, 4)
            });
            foreach (var item in s.Items)
            {
                var row = new Grid { Margin = new Thickness(0, 1, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.Children.Add(new Ellipse { Width = 4, Height = 4, Fill = new SolidColorBrush(NewsGold), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2, 7, 0, 0) });
                var tb = new TextBlock { Text = item, FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)), TextWrapping = TextWrapping.Wrap, LineHeight = 17 };
                Grid.SetColumn(tb, 1);
                row.Children.Add(tb);
                list.Children.Add(row);
            }
        }
        _newsList = Scroller(list);
        _newsList.Visibility = Visibility.Collapsed;
        _newsScroll = (ScrollViewer)_newsList.Children[0];
        NewsTab.Children.Add(_newsList);

        // dots and buttons
        _newsDots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < WhatsNew.Highlights.Length; i++)
        {
            int k = i;
            var dot = new Border { Height = 6, Width = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand, Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)) };
            dot.MouseLeftButtonUp += (_, e) => { e.Handled = true; _newsManual = true; ShowNewsCard(k, animate: true); };
            _newsDots.Children.Add(dot);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _newsPrev = NewsButton("‹", () => { _newsManual = true; ShowNewsCard(_newsIndex - 1, animate: true); }, out _);
        _newsNext = NewsButton("›", () => { _newsManual = true; ShowNewsCard(_newsIndex + 1, animate: true); }, out _);
        buttons.Children.Add(_newsPrev);
        buttons.Children.Add(_newsNext);
        buttons.Children.Add(NewsButton(Loc.T("news.all"), ToggleNewsList, out _newsAllText, primary: true));
        buttons.Children.Add(NewsButton(Loc.T("news.close"), CloseWhatsNew, out _));
        var foot = new Grid();
        foot.Children.Add(_newsDots);
        foot.Children.Add(buttons);
        Grid.SetRow(foot, 1);
        NewsTab.Children.Add(foot);
    }

    private Border NewsButton(string text, Action click, out TextBlock label, bool primary = false)
    {
        label = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = primary ? new SolidColorBrush(Color.FromRgb(0x1C, 0x16, 0x06)) : Brushes.White };
        var b = new Border
        {
            Child = label, CornerRadius = new CornerRadius(13), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 0), Cursor = Cursors.Hand,
            Background = primary ? new SolidColorBrush(NewsGold) : new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)), Tag = primary
        };
        b.MouseEnter += (_, _) => b.Opacity = 0.82;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        b.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            click();
        };
        return b;
    }

    /// <summary>The tab came up: highlights from the first one, and it counts as seen.</summary>
    private void OnNewsShown()
    {
        MarkWhatsNewSeen();
        if (_newsList != null) _newsList.Visibility = Visibility.Collapsed;
        if (_newsCard != null) _newsCard.Visibility = Visibility.Visible;
        if (_newsDots != null) _newsDots.Visibility = Visibility.Visible;
        if (_newsAllText != null) _newsAllText.Text = Loc.T("news.all");
        if (_newsPrev != null && _newsNext != null) _newsPrev.Visibility = _newsNext.Visibility = Visibility.Visible;
        _newsManual = false;
        ShowNewsCard(0, animate: false);
    }

    private void ToggleNewsList()
    {
        if (_newsList == null || _newsCard == null || _newsDots == null || _newsAllText == null) return;
        bool showList = _newsList.Visibility != Visibility.Visible;
        _newsList.Visibility = showList ? Visibility.Visible : Visibility.Collapsed;
        _newsCard.Visibility = _newsDots.Visibility = showList ? Visibility.Collapsed : Visibility.Visible;
        _newsAllText.Text = Loc.T(showList ? "news.highlights" : "news.all");
        // the arrows are for the highlights: not in the full list
        if (_newsPrev != null && _newsNext != null) _newsPrev.Visibility = _newsNext.Visibility = showList ? Visibility.Collapsed : Visibility.Visible;
        if (showList)
        {
            _newsScroll?.ScrollToTop();
            _newsList.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(220))));
        }
        else ShowNewsCard(_newsIndex, animate: true);
    }

    private void CloseWhatsNew()
    {
        MarkWhatsNewSeen();
        _clickOpened = false;
        _hoverActive = false;
        _hoverRequested = false;
        SelectTab(SmartTab(), animate: false);
        UpdateState();
    }

    private void ShowNewsCard(int index, bool animate)
    {
        if (_newsCard == null || _newsArt == null || _newsTag == null || _newsTitle == null || _newsText == null || _newsDots == null) return;
        int n = WhatsNew.Highlights.Length;
        _newsIndex = (index % n + n) % n;
        var h = WhatsNew.Highlights[_newsIndex];
        _newsShownAt = AnimNow;

        _newsCard.Background = new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(0x38, h.Color.R, h.Color.G, h.Color.B), 0),
            new GradientStop(Color.FromArgb(0x10, h.Color.R, h.Color.G, h.Color.B), 0.6),
            new GradientStop(Color.FromArgb(0x06, 255, 255, 255), 1)
        }, new Point(0, 0), new Point(1, 1));
        _newsTag.Text = h.Tag.ToUpper(CultureInfo.CurrentCulture);
        _newsTag.Foreground = new SolidColorBrush(h.Color);
        _newsTitle.Text = h.Title;
        _newsText.Text = h.Text;
        BuildNewsArt(h);
        for (int i = 0; i < _newsDots.Children.Count; i++)
        {
            var dot = (Border)_newsDots.Children[i];
            bool on = i == _newsIndex;
            dot.Background = new SolidColorBrush(on ? h.Color : Color.FromArgb(0x30, 255, 255, 255));
            dot.BeginAnimation(WidthProperty, new DoubleAnimation(on ? 18 : 6, TimeSpan.FromMilliseconds(Dur(240))));
        }
        if (!animate) return;
        var d = TimeSpan.FromMilliseconds(Dur(260));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ((TranslateTransform)_newsCard.RenderTransform).BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(14, 0, d) { EasingFunction = ease });
        _newsCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
    }

    /// <summary>Every frame while the tab is on screen: the highlight's little animation, and the next one after a while.</summary>
    private void UpdateWhatsNewFrame()
    {
        // right after an update (once the opening animation is over), the notice shows for a few seconds even
        // over music or Claude, so the update never goes unnoticed; then it waits for a free island
        if (_whatsNewPending && !_whatsNewTeased && !_introActive && _state is IslandState.Idle or IslandState.Compact)
        {
            _whatsNewTeased = true;
            ShowTransient(CompactMode.WhatsNew, "", "", 8);
        }
        UpdateWhatsNewCompact();
        if (_state != IslandState.Expanded || _tab != Tab.News) return;
        double t = AnimNow;
        foreach (var f in _newsArtFrames) f(t);
        bool listOpen = _newsList?.Visibility == Visibility.Visible;
        if (!_newsManual && !listOpen && t - _newsShownAt > 4.2 * Math.Max(0.3, S.SpeedFactor)) ShowNewsCard(_newsIndex + 1, animate: true);
    }

    // ------------------------------------------------------------------ the little pictures

    private void BuildNewsArt(WhatsNew.Highlight h)
    {
        _newsArt!.Children.Clear();
        _newsArtFrames.Clear();
        var c = new Canvas { Width = 140, Height = 84, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _newsArt.Children.Add(c);
        var color = h.Color;
        var glow = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 8, Opacity = 0.9, Color = color };

        Rectangle Pill(double x, double y, double w, double hh, Brush fill) { var r = new Rectangle { Width = w, Height = hh, RadiusX = hh / 2, RadiusY = hh / 2, Fill = fill }; Canvas.SetLeft(r, x); Canvas.SetTop(r, y); c.Children.Add(r); return r; }
        void Eyes(double cx, double cy, Color col, double w = 6, double hh = 10, bool round = false)
        {
            for (int i = 0; i < 2; i++)
            {
                Shape e = round ? new Ellipse { Width = w, Height = hh } : new Rectangle { Width = w, Height = hh, RadiusX = w / 2, RadiusY = w / 2 };
                e.Fill = new SolidColorBrush(col);
                Canvas.SetLeft(e, cx + (i == 0 ? -w - 4 : 4));
                Canvas.SetTop(e, cy - hh / 2);
                c.Children.Add(e);
            }
        }
        TextBlock Label(string text, double x, double y, Brush fg, double size = 10, bool bold = false)
        {
            var tb = new TextBlock { Text = text, FontSize = size, Foreground = fg, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal };
            Canvas.SetLeft(tb, x); Canvas.SetTop(tb, y); c.Children.Add(tb); return tb;
        }

        switch (h.Art)
        {
            case "dl":
            {
                // the island with the green light filling its edge, and the %
                Pill(10, 14, 120, 40, Brushes.Black);
                var edge = Pill(10, 14, 120, 40, Brushes.Transparent);
                edge.Stroke = new SolidColorBrush(color);
                edge.StrokeThickness = 2.5;
                edge.Effect = glow;
                Eyes(70, 34, color);
                var pct = Label("0%", 60, 60, new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255)));
                double per = 2 * (120 - 40) + Math.PI * 40, th = 2.5;
                _newsArtFrames.Add(t =>
                {
                    double p = t % 4 / 4;
                    edge.StrokeDashArray = new DoubleCollection { Math.Max(0.01, p * per / th), per / th };
                    pct.Text = $"{Math.Floor(p * 100)}%";
                });
                break;
            }
            case "claude":
            {
                // the island with Claude's light running round, and Allow / Deny under it
                Pill(10, 4, 120, 36, Brushes.Black);
                var edge = Pill(10, 4, 120, 36, Brushes.Transparent);
                edge.Stroke = new SolidColorBrush(color);
                edge.StrokeThickness = 2.5;
                edge.Effect = glow;
                double per = 2 * (120 - 36) + Math.PI * 36, th = 2.5;
                edge.StrokeDashArray = new DoubleCollection { per * 0.18 / th, per * 0.82 / th };
                Eyes(70, 22, Color.FromRgb(0xFF, 0xD9, 0xC4), 7, 12, round: true);
                Pill(22, 52, 46, 20, new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)));
                Label(Loc.T("claude.ask.deny"), 31, 55, Brushes.White);
                Pill(74, 52, 50, 20, new SolidColorBrush(color));
                Label(Loc.T("claude.ask.allow"), 80, 55, new SolidColorBrush(Color.FromRgb(0x1B, 0x12, 0x30)), bold: true);
                _newsArtFrames.Add(t => edge.StrokeDashOffset = -(t % 2.6 / 2.6) * per / th);
                break;
            }
            case "clock":
            {
                // the island counting down, its light running out around the edge
                Pill(10, 18, 120, 40, Brushes.Black);
                var edge = Pill(10, 18, 120, 40, Brushes.Transparent);
                edge.Stroke = new SolidColorBrush(color);
                edge.StrokeThickness = 2.5;
                edge.Effect = glow;
                Eyes(50, 38, color);
                var left = Label("5:00", 84, 29, new SolidColorBrush(color), 13, bold: true);
                double per = 2 * (120 - 40) + Math.PI * 40, th = 2.5;
                _newsArtFrames.Add(t =>
                {
                    double p = 1 - t % 7 / 7;
                    edge.StrokeDashArray = new DoubleCollection { Math.Max(0.01, p * per / th), per / th };
                    int s = (int)Math.Ceiling(p * 300);
                    left.Text = $"{s / 60}:{s % 60:00}";
                });
                break;
            }
            case "level":
            {
                // the real volume island: light filling from the left, the eyes, the number; then the same for brightness
                const double x = 6, y = 25, w = 128, hh = 34;
                Pill(x, y, w, hh, Brushes.Black);
                var stopA = new GradientStop(Color.FromArgb(0x0D, 255, 255, 255), 0);
                var stopB = new GradientStop(Color.FromArgb(0x4C, 255, 255, 255), 1);
                var fill = new Rectangle { Height = hh, Fill = new LinearGradientBrush(new GradientStopCollection { stopA, stopB }, 0) };
                var line = new Rectangle { Width = 2, Height = hh, Fill = Brushes.White };
                var lineGlow = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 12, Opacity = 0.45, Color = Colors.White };
                line.Effect = lineGlow;
                var light = new Canvas { Width = w, Height = hh, Clip = new RectangleGeometry(new Rect(0, 0, w, hh), hh / 2, hh / 2) };
                light.Children.Add(fill);
                light.Children.Add(line);
                Canvas.SetLeft(light, x);
                Canvas.SetTop(light, y);
                c.Children.Add(light);
                var eyeL = new Rectangle { Width = 6, Height = 10, RadiusX = 3, RadiusY = 3, Fill = Brushes.White, RenderTransformOrigin = new Point(0.5, 0.5) };
                var eyeR = new Rectangle { Width = 6, Height = 10, RadiusX = 3, RadiusY = 3, Fill = Brushes.White, RenderTransformOrigin = new Point(0.5, 0.5) };
                var open = new ScaleTransform(1, 1);
                eyeL.RenderTransform = open;
                eyeR.RenderTransform = open;
                Canvas.SetLeft(eyeL, x + 16); Canvas.SetTop(eyeL, y + 12); c.Children.Add(eyeL);
                Canvas.SetLeft(eyeR, x + 27); Canvas.SetTop(eyeR, y + 12); c.Children.Add(eyeR);
                var pct = Label("50", x + w - 30, y + 9, new SolidColorBrush(Color.FromArgb(0xE0, 255, 255, 255)), 11.5, bold: true);
                _newsArtFrames.Add(t =>
                {
                    bool sun = t % 8 >= 4;
                    var col = sun ? SunColor : Colors.White;
                    double level = 0.28 + 0.44 * (0.5 - 0.5 * Math.Cos((t % 4) / 4 * Math.PI * 2));
                    fill.Width = w * level;
                    Canvas.SetLeft(line, w * level - 2);
                    stopA.Color = Color.FromArgb(0x0D, col.R, col.G, col.B);
                    stopB.Color = Color.FromArgb(0x4C, col.R, col.G, col.B);
                    line.Fill = new SolidColorBrush(col);
                    lineGlow.Color = col;
                    eyeL.Fill = eyeR.Fill = new SolidColorBrush(col);
                    open.ScaleY = 0.8 + 0.4 * level; // wider when it's loud, like on the island
                    pct.Text = $"{Math.Round(level * 100)}";
                });
                break;
            }
            case "buds":
            {
                // connected: the earbuds, a name and the battery filling
                Pill(6, 22, 128, 40, Brushes.Black);
                var buds = new Path { Data = EarbudsGeometry(), Fill = Brushes.White, Width = 24, Height = 24, Stretch = Stretch.Uniform };
                Canvas.SetLeft(buds, 16); Canvas.SetTop(buds, 30); c.Children.Add(buds);
                Label("Bluetooth Buds", 47, 28, Brushes.White, 10.5, bold: true);
                Pill(47, 46, 72, 5, new SolidColorBrush(Color.FromArgb(0x2E, 255, 255, 255)));
                var bat = Pill(47, 46, 14, 5, new SolidColorBrush(color));
                _newsArtFrames.Add(t =>
                {
                    double p = Math.Min(1, t % 4 / 2.4);
                    bat.Width = 72 * (0.2 + 0.6 * p);
                });
                break;
            }
            case "weather":
            {
                // the sun bobbing behind a drifting cloud, and the temperature
                var box = Pill(6, 14, 128, 56, Brushes.Black);
                box.RadiusX = box.RadiusY = 18;
                var yellow = Color.FromRgb(0xFF, 0xD3, 0x6B);
                var sun = new Ellipse { Width = 26, Height = 26, Fill = new SolidColorBrush(yellow),
                    Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Opacity = 0.9, Color = yellow } };
                Canvas.SetLeft(sun, 22); Canvas.SetTop(sun, 24); c.Children.Add(sun);
                var cloud = new Path { Data = Geometry.Parse("M7,19.5 A4.5,4.5 0 0 1 6.4,10.54 A6,6 0 0 1 17.7,9.6 A4,4 0 0 1 17.5,19.5 Z"), Fill = Brushes.White, Width = 34, Stretch = Stretch.Uniform };
                Canvas.SetLeft(cloud, 30); Canvas.SetTop(cloud, 36); c.Children.Add(cloud);
                Label("22°", 78, 22, Brushes.White, 26, bold: true);
                _newsArtFrames.Add(t =>
                {
                    Canvas.SetTop(sun, 24 - 3.5 * (0.5 - 0.5 * Math.Cos(t * Math.PI / 2)));
                    Canvas.SetLeft(cloud, 31 + 4 * Math.Sin(t * Math.PI / 3));
                });
                break;
            }
            case "notes":
            {
                // the notes' own page, looking at the to-dos as they get ticked one by one
                static double Sm(double a, double b, double x) { double u = Math.Clamp((x - a) / (b - a), 0, 1); return u * u * (3 - 2 * u); }
                var bob = new TranslateTransform();
                var page = new Image { Source = NotesIcon.Render(120), Width = 60, Height = 60, RenderTransform = bob };
                Canvas.SetLeft(page, 2); Canvas.SetTop(page, 12); c.Children.Add(page);
                var rows = new List<(Rectangle fill, Path tick, Rectangle line)>();
                for (int i = 0; i < 3; i++)
                {
                    double y = 18 + i * 19;
                    var edge = new Rectangle { Width = 12, Height = 12, RadiusX = 3.5, RadiusY = 3.5, Stroke = new SolidColorBrush(Color.FromArgb(0x88, 255, 255, 255)), StrokeThickness = 1.2 };
                    var fill = new Rectangle { Width = 12, Height = 12, RadiusX = 3.5, RadiusY = 3.5, Fill = new SolidColorBrush(color), Opacity = 0 };
                    var tick = new Path { Data = Geometry.Parse("M3,6.2 L5.2,8.4 L9,3.9"), Stroke = Brushes.Black, StrokeThickness = 1.5, Opacity = 0 };
                    foreach (var e in new UIElement[] { edge, fill, tick }) { Canvas.SetLeft(e, 72); Canvas.SetTop(e, y); c.Children.Add(e); }
                    rows.Add((fill, tick, Pill(90, y + 3.5, 42 - i * 8, 5, new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255)))));
                }
                _newsArtFrames.Add(t =>
                {
                    double p = t % 4.4;
                    bob.Y = -2 * Math.Sin(t % 2.2 / 2.2 * Math.PI * 2);
                    for (int i = 0; i < rows.Count; i++)
                    {
                        double on = Sm(0.6 + i * 0.7, 0.85 + i * 0.7, p) * (1 - Sm(3.8, 4.2, p));
                        rows[i].fill.Opacity = rows[i].tick.Opacity = on;
                        rows[i].line.Opacity = 1 - 0.55 * on;
                    }
                });
                break;
            }
            case "noteai":
            {
                // the page Claude writes on, reading with its glass (it rests as soon as this card goes)
                var leaf = new ClaudeLeaf();
                leaf.Loaded += (_, _) => leaf.Read(lens: true);
                leaf.Unloaded += (_, _) => leaf.Show(-1, default);
                var fit = new Viewbox { Width = 104, Height = 100, Child = leaf };
                Canvas.SetLeft(fit, 18); Canvas.SetTop(fit, -8); c.Children.Add(fit);
                break;
            }
            case "notices":
            {
                // a message dropping from the top, with the sender's photo
                c.ClipToBounds = true;
                int first = c.Children.Count;
                var box = Pill(4, 16, 132, 54, Brushes.Black);
                box.RadiusX = box.RadiusY = 18;
                var photo = new Ellipse { Width = 26, Height = 26, Fill = new LinearGradientBrush(Color.FromRgb(0x25, 0xD3, 0x66), Color.FromRgb(0x12, 0x8C, 0x7E), 45) };
                Canvas.SetLeft(photo, 14); Canvas.SetTop(photo, 30); c.Children.Add(photo);
                Label("Lucas", 48, 27, Brushes.White, 10.5, bold: true);
                var text = Pill(48, 47, 74, 5, new SolidColorBrush(Color.FromArgb(0x80, 255, 255, 255)));
                var drop = new TranslateTransform();
                var parts = new List<UIElement>();
                for (int i = first; i < c.Children.Count; i++)
                {
                    c.Children[i].RenderTransform = drop;
                    parts.Add(c.Children[i]);
                }
                static double Smooth(double a) => a * a * (3 - 2 * a);
                _newsArtFrames.Add(t =>
                {
                    double p = t % 4.4 / 4.4;
                    double seen = p < 0.08 ? 0 : p < 0.24 ? Smooth((p - 0.08) / 0.16) : p < 0.82 ? 1 : p < 0.96 ? 1 - Smooth((p - 0.82) / 0.14) : 0;
                    drop.Y = -34 * (1 - seen);
                    foreach (var e in parts) e.Opacity = seen;
                });
                break;
            }
            case "clip":
            {
                // the island's outline glowing as something is copied, and the copy sliding into the list below it
                c.ClipToBounds = true;
                var isl = Pill(36, 2, 68, 24, Brushes.Black);
                isl.Stroke = new SolidColorBrush(color);
                isl.StrokeThickness = 1.6;
                isl.Effect = glow;
                Eyes(70, 14, Colors.White, 5, 8);
                var rows = new List<(Rectangle thumb, Rectangle line)>();
                for (int i = 0; i < 3; i++)
                    rows.Add((Pill(22, 36 + i * 15, 11, 11, new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255))),
                              Pill(40, 39 + i * 15, 78 - i * 14, 5, new SolidColorBrush(Color.FromArgb(0x90, 255, 255, 255)))));
                var slide = new TranslateTransform();
                foreach (var (thumb, line) in rows) { thumb.RenderTransform = slide; line.RenderTransform = slide; }
                rows[0].thumb.Fill = new SolidColorBrush(color);
                static double Smooth(double a) => a * a * (3 - 2 * a);
                _newsArtFrames.Add(t =>
                {
                    double p = t % 3.2 / 3.2;
                    // copied: a flash on the outline, then the list makes room and the new one fades in on top
                    isl.StrokeThickness = p < 0.25 ? 1.6 + 1.2 * Math.Sin(p / 0.25 * Math.PI) : 0.01;
                    double come = p < 0.2 ? 0 : p < 0.45 ? Smooth((p - 0.2) / 0.25) : 1;
                    slide.Y = -15 * (1 - come);
                    rows[0].thumb.Opacity = rows[0].line.Opacity = come;
                });
                break;
            }
            case "calendar":
            {
                // the month, with the day of the event lit up and walking along
                const int columns = 7, rows = 4;
                const double left = 27, top = 14, gap = 13.5, size = 8;
                for (int row = 0; row < rows; row++)
                    for (int column = 0; column < columns; column++)
                        Pill(left + column * gap, top + row * gap, size, size, new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255)));
                var today = Pill(left, top, size + 2, size + 2, new SolidColorBrush(color));
                today.Effect = glow;
                _newsArtFrames.Add(t =>
                {
                    int day = (int)(t / 0.55) % (columns * rows);
                    Canvas.SetLeft(today, left + day % columns * gap - 1);
                    Canvas.SetTop(today, top + day / columns * gap - 1);
                });
                break;
            }
            case "chat":
            {
                // the island's eyes, and an answer writing itself below them
                Pill(30, 4, 80, 28, Brushes.Black);
                Eyes(70, 18, color);
                double[] widths = { 112, 96, 64 };
                var lines = new Rectangle[widths.Length];
                for (int i = 0; i < widths.Length; i++) lines[i] = Pill(14, 44 + i * 12, widths[i], 6, new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255)));
                _newsArtFrames.Add(t =>
                {
                    double written = t % 4 / 2.6 * widths.Length;
                    for (int i = 0; i < lines.Length; i++) lines[i].Width = Math.Max(0.01, widths[i] * Math.Clamp(written - i, 0, 1));
                });
                break;
            }
            case "focus":
            {
                // the ring filling up around concentrating eyes
                var track = new Ellipse { Width = 72, Height = 72, Stroke = new SolidColorBrush(Color.FromArgb(0x20, 255, 255, 255)), StrokeThickness = 6 };
                Canvas.SetLeft(track, 34); Canvas.SetTop(track, 6); c.Children.Add(track);
                var arc = new Path { Stroke = new SolidColorBrush(color), StrokeThickness = 6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Effect = glow };
                Canvas.SetLeft(arc, 34); Canvas.SetTop(arc, 6); c.Children.Add(arc);
                Eyes(70, 42, color, 7, 7);
                _newsArtFrames.Add(t => arc.Data = ArcGeometry(36, 33, t % 6 / 6));
                break;
            }
            case "side":
            {
                // a little screen: the island at the top slides up out of it and comes out of the right edge standing, then back
                static double Sm(double a, double b, double x) { double u = Math.Clamp((x - a) / (b - a), 0, 1); return u * u * (3 - 2 * u); }
                var screen = new Rectangle { Width = 116, Height = 74, RadiusX = 7, RadiusY = 7, Fill = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)),
                    Stroke = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), StrokeThickness = 1 };
                Canvas.SetLeft(screen, 12); Canvas.SetTop(screen, 5); c.Children.Add(screen);
                var clip = new Canvas { Width = 116, Height = 74, ClipToBounds = true };
                Canvas.SetLeft(clip, 12); Canvas.SetTop(clip, 5); c.Children.Add(clip);
                Border Isl(double w, double hh, CornerRadius r)
                {
                    var eyes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    for (int i = 0; i < 2; i++) eyes.Children.Add(new Rectangle { Width = 3.5, Height = 6, RadiusX = 1.75, RadiusY = 1.75, Fill = Brushes.White, Margin = new Thickness(1.5, 0, 1.5, 0) });
                    var b = new Border { Width = w, Height = hh, CornerRadius = r, Background = Brushes.Black, BorderBrush = new SolidColorBrush(color), BorderThickness = new Thickness(1.2), Child = eyes,
                        Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 8, Opacity = 0.8, Color = color } };
                    clip.Children.Add(b);
                    return b;
                }
                var top = Isl(40, 13, new CornerRadius(0, 0, 6.5, 6.5));
                var side = Isl(14, 30, new CornerRadius(7, 0, 0, 7));
                Canvas.SetLeft(top, 38);
                Canvas.SetTop(side, 22);
                _newsArtFrames.Add(t =>
                {
                    double p = t % 5.0;
                    // 0–1.3 at the top · 1.3–1.7 up out · 1.7–2.2 out of the right edge · 2.2–3.5 standing · then back the same way
                    double upOut = Sm(1.3, 1.7, p) * (1 - Sm(4.3, 4.7, p));
                    double sideIn = Sm(1.7, 2.2, p) * (1 - Sm(3.6, 4.1, p));
                    Canvas.SetTop(top, -1 - 16 * upOut);
                    Canvas.SetLeft(side, 116 - 14 * sideIn - 0.5);
                });
                break;
            }
            case "capture":
            {
                // an area picked on a little window, a flash, then the picture flying up into the island, which lights up
                static double Sm(double a, double b, double x) { double u = Math.Clamp((x - a) / (b - a), 0, 1); return u * u * (3 - 2 * u); }
                var win = new Rectangle { Width = 56, Height = 36, RadiusX = 5, RadiusY = 5, Fill = new SolidColorBrush(Color.FromArgb(0xE6, 255, 255, 255)) };
                Canvas.SetLeft(win, 12); Canvas.SetTop(win, 40); c.Children.Add(win);
                foreach (var (x, hh, col) in new[] { (20.0, 8.0, 0xFF7AA2), (30.0, 15.0, 0xFFD166), (40.0, 11.0, 0x6EE7C4), (50.0, 18.0, 0x7FD0FF) })
                {
                    var b = new Rectangle { Width = 7, Height = hh, Fill = new SolidColorBrush(Color.FromRgb((byte)(col >> 16), (byte)(col >> 8), (byte)col)) };
                    Canvas.SetLeft(b, x); Canvas.SetTop(b, 70 - hh); c.Children.Add(b);
                }
                var area = new Rectangle { Stroke = Brushes.White, StrokeThickness = 1.2, Fill = Brushes.Transparent };
                Canvas.SetLeft(area, 16); Canvas.SetTop(area, 44); c.Children.Add(area);
                var isl = Pill(46, 2, 48, 18, Brushes.Black);
                isl.Stroke = new SolidColorBrush(color);
                isl.Effect = glow;
                Eyes(70, 11, Colors.White, 4, 7);
                var shot = new Rectangle { Width = 48, Height = 28, RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(Color.FromArgb(0xEE, 255, 255, 255)), RenderTransformOrigin = new Point(0.5, 0.5) };
                var shotScale = new ScaleTransform();
                var shotMove = new TranslateTransform();
                shot.RenderTransform = new TransformGroup { Children = { shotScale, shotMove } };
                Canvas.SetLeft(shot, 16); Canvas.SetTop(shot, 44); c.Children.Add(shot);
                _newsArtFrames.Add(t =>
                {
                    double p = t % 3.4;
                    double g = Sm(0.2, 0.8, p);
                    area.Width = Math.Max(1, 48 * g);
                    area.Height = Math.Max(1, 28 * g);
                    area.Opacity = p < 1.0 ? 1 : 0;
                    area.Fill = new SolidColorBrush(Color.FromArgb((byte)(p is > 0.85 and < 1.1 ? 200 * (1 - Sm(0.85, 1.1, p)) : 0), 255, 255, 255));
                    double u = Sm(1.0, 1.6, p);
                    shot.Opacity = p is > 0.95 and < 1.65 ? 1 - Sm(1.45, 1.62, p) : 0;
                    shotMove.X = (70 - 40) * u;
                    shotMove.Y = (11 - 58) * u;
                    shotScale.ScaleX = shotScale.ScaleY = 1 - 0.85 * u;
                    isl.StrokeThickness = p is > 1.55 and < 2.4 ? 1.8 * (1 - Sm(1.9, 2.4, p)) + 0.01 : 0.01;
                });
                break;
            }
            case "pin":
            {
                // a picture pinned over a window: its corner pulled out, then back
                var back = new Rectangle { Width = 92, Height = 58, RadiusX = 6, RadiusY = 6, Fill = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)) };
                Canvas.SetLeft(back, 6); Canvas.SetTop(back, 18); c.Children.Add(back);
                for (int i = 0; i < 3; i++) Pill(14, 28 + i * 9, 50 - i * 12, 4, new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255)));
                var pic = new Rectangle { RadiusX = 5, RadiusY = 5, Fill = new LinearGradientBrush(Color.FromRgb(0xFF, 0xD1, 0x66), Color.FromRgb(0x7F, 0xD0, 0xFF), 30),
                    Effect = new DropShadowEffect { ShadowDepth = 3, BlurRadius = 10, Opacity = 0.6 } };
                Canvas.SetLeft(pic, 58); Canvas.SetTop(pic, 6); c.Children.Add(pic);
                var corner = new Ellipse { Width = 6, Height = 6, Fill = Brushes.White };
                c.Children.Add(corner);
                _newsArtFrames.Add(t =>
                {
                    double k = 0.5 - 0.5 * Math.Cos(t % 3.0 / 3.0 * Math.PI * 2);
                    double w = 52 + 22 * k, hh = w / 1.6;
                    pic.Width = w;
                    pic.Height = hh;
                    Canvas.SetLeft(corner, 58 + w - 3); Canvas.SetTop(corner, 6 + hh - 3);
                });
                break;
            }
            case "shelf":
            {
                // the little box jumps to catch the files, sparks fly, the files spread out
                static double Sm(double a, double b, double x) { double u = Math.Clamp((x - a) / (b - a), 0, 1); return u * u * (3 - 2 * u); }
                var zone = new Rectangle { Width = 124, Height = 58, RadiusX = 10, RadiusY = 10, Stroke = new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255)), StrokeDashArray = new DoubleCollection { 3, 3 } };
                Canvas.SetLeft(zone, 8); Canvas.SetTop(zone, 14); c.Children.Add(zone);
                var boxMove = new TranslateTransform();
                var box = new Path { Data = Geometry.Parse("M0,6 V18 A2,2 0 0 0 2,20 H20 A2,2 0 0 0 22,18 V6 M-2,1 H24 V6 H-2 Z"), Stroke = new SolidColorBrush(Color.FromArgb(0xAA, 255, 255, 255)), StrokeThickness = 1.6, RenderTransform = boxMove };
                Canvas.SetLeft(box, 59); Canvas.SetTop(box, 30); c.Children.Add(box);
                Eyes(70, 42, color, 2.5, 5);
                var sparks = new List<Ellipse>();
                for (int i = 0; i < 8; i++) { var e = new Ellipse { Width = 3, Height = 3, Fill = new SolidColorBrush(color), Effect = glow }; c.Children.Add(e); sparks.Add(e); }
                var files = new List<(Rectangle r, TranslateTransform m)>();
                foreach (var (x, col) in new[] { (22.0, 0x7FD0FF), (62.0, 0xE5484D), (102.0, 0xD9A13A) })
                {
                    var m = new TranslateTransform();
                    var r = new Rectangle { Width = 18, Height = 18, RadiusX = 4, RadiusY = 4, Fill = new SolidColorBrush(Color.FromRgb((byte)(col >> 16), (byte)(col >> 8), (byte)col)), RenderTransform = m, Opacity = 0 };
                    Canvas.SetLeft(r, x); Canvas.SetTop(r, 34); c.Children.Add(r);
                    files.Add((r, m));
                }
                _newsArtFrames.Add(t =>
                {
                    double p = t % 3.6;
                    boxMove.Y = p < 0.5 ? -8 * Math.Sin(p / 0.5 * Math.PI) : 0;
                    box.Opacity = 1 - Sm(0.9, 1.1, p) + Sm(3.2, 3.5, p);
                    double u = Sm(0.35, 0.9, p);
                    for (int i = 0; i < sparks.Count; i++)
                    {
                        double a = i * Math.PI / 4;
                        Canvas.SetLeft(sparks[i], 69 + Math.Cos(a) * 26 * u); Canvas.SetTop(sparks[i], 40 + Math.Sin(a) * 16 * u);
                        sparks[i].Opacity = p is > 0.35 and < 0.95 ? 1 - u : 0;
                    }
                    for (int i = 0; i < files.Count; i++)
                    {
                        double v = Sm(1.0 + i * 0.08, 1.5 + i * 0.08, p);
                        files[i].r.Opacity = v * (1 - Sm(3.0, 3.3, p));
                        files[i].m.X = (62 - Canvas.GetLeft(files[i].r)) * (1 - v);
                    }
                });
                break;
            }
            case "scroll":
            {
                // a list gliding up and down, transparent at the edge that has more
                var host = new Canvas { Width = 104, Height = 64, ClipToBounds = true,
                    OpacityMask = new LinearGradientBrush(new GradientStopCollection { new(Colors.Transparent, 0), new(Colors.Black, 0.25), new(Colors.Black, 0.75), new(Colors.Transparent, 1) }, 90) };
                Canvas.SetLeft(host, 18); Canvas.SetTop(host, 10); c.Children.Add(host);
                var move = new TranslateTransform();
                var list = new Canvas { RenderTransform = move };
                for (int i = 0; i < 9; i++)
                {
                    var dot = new Rectangle { Width = 10, Height = 10, RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(Color.FromArgb(0x70, 255, 255, 255)) };
                    Canvas.SetLeft(dot, 4); Canvas.SetTop(dot, i * 16); list.Children.Add(dot);
                    var line = new Rectangle { Width = 62 - i % 3 * 12, Height = 5, RadiusX = 2.5, RadiusY = 2.5, Fill = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)) };
                    Canvas.SetLeft(line, 20); Canvas.SetTop(line, i * 16 + 2.5); list.Children.Add(line);
                }
                host.Children.Add(list);
                var thumb = Pill(126, 14, 3, 18, new SolidColorBrush(Color.FromArgb(0xCC, 255, 255, 255)));
                _newsArtFrames.Add(t =>
                {
                    double k = 0.5 - 0.5 * Math.Cos(t % 4.0 / 4.0 * Math.PI * 2);
                    move.Y = -80 * k;
                    Canvas.SetTop(thumb, 14 + 38 * k);
                });
                break;
            }
            case "widgets":
            {
                // the home page's widgets, alive: the Monitor's ring filling, the clock's hand turning, the music's bars,
                // today's event glowing, and an empty slot with a "+" breathing
                const double X0 = 14, Y0 = 12, W = 26, H = 28, Gap = 3.3;
                static double Cx(int i) => X0 + i * (W + Gap);
                static double Cy(int j) => Y0 + j * (H + Gap);
                static double Cw(int n) => n * W + (n - 1) * Gap;
                static double Wave(double x) => 0.5 - 0.5 * Math.Cos(x);
                Color mon = Color.FromRgb(0x6C, 0xE6, 0xA0), clk = Color.FromRgb(0x6C, 0xC6, 0xFF), mus = Color.FromRgb(0xFF, 0x8A, 0x5C), cal = Color.FromRgb(0xC4, 0x9B, 0xFF);
                static Brush Tint(Color k, byte a) => new SolidColorBrush(Color.FromArgb(a, k.R, k.G, k.B));
                T At<T>(T e, double x, double y) where T : UIElement { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); c.Children.Add(e); return e; }
                foreach (var (i, j, n, k) in new[] { (0, 0, 1, mon), (1, 0, 1, clk), (2, 0, 2, mus), (0, 1, 2, cal) })
                    At(new Rectangle { Width = Cw(n), Height = H, RadiusX = 6, RadiusY = 6, Fill = Tint(k, 0x47), Stroke = Tint(k, 0xD9), StrokeThickness = 1 }, Cx(i), Cy(j));
                // Monitor: a ring
                double rx = Cx(0) + W / 2, ry = Cy(0) + H / 2;
                At(new Ellipse { Width = 14, Height = 14, Stroke = Tint(mon, 0x40), StrokeThickness = 2 }, rx - 7, ry - 7);
                var ring = At(new Path { Stroke = new SolidColorBrush(mon), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }, rx - 8, ry - 8);
                // Relógio: a face and its hand
                double kx = Cx(1) + W / 2, ky = Cy(0) + H / 2;
                At(new Ellipse { Width = 15, Height = 15, Stroke = new SolidColorBrush(clk), StrokeThickness = 1.4 }, kx - 7.5, ky - 7.5);
                var turn = new RotateTransform();
                At(new Line { X2 = 0, Y2 = -5.5, Stroke = new SolidColorBrush(clk), StrokeThickness = 1.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransform = turn }, kx, ky);
                // Música: the cover and the bars
                At(new Rectangle { Width = 16, Height = 16, RadiusX = 3, RadiusY = 3, Fill = Tint(mus, 0xCC) }, Cx(2) + 4, Cy(0) + 6);
                var bars = new List<Rectangle>();
                for (int b = 0; b < 5; b++) bars.Add(At(new Rectangle { Width = 2.6, RadiusX = 1.3, RadiusY = 1.3, Fill = new SolidColorBrush(mus) }, Cx(2) + 26 + b * 5, 0));
                // Calendário: today's event lit, the next one under it
                var now = At(new Rectangle { Width = Cw(2) - 6, Height = 12, RadiusX = 4, RadiusY = 4, Fill = Brushes.White, Opacity = 0 }, Cx(0) + 3, Cy(1) + 3);
                foreach (var (k, row) in new[] { (cal, 0), (clk, 1) })
                {
                    At(new Ellipse { Width = 4.4, Height = 4.4, Fill = new SolidColorBrush(k) }, Cx(0) + 4.8, Cy(1) + 6.8 + row * 10);
                    At(new Rectangle { Width = 28 - row * 8, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = Tint(Colors.White, 0x99) }, Cx(0) + 13, Cy(1) + 7.5 + row * 10);
                }
                // the free slot: "+ Widget"
                var slot = At(new Rectangle { Width = Cw(2), Height = H, RadiusX = 6, RadiusY = 6, Stroke = Brushes.White, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 2 } }, Cx(2), Cy(1));
                var plus = At(new Path { Data = Geometry.Parse("M-4,0 H4 M0,-4 V4"), Stroke = Brushes.White, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }, Cx(2) + Cw(2) / 2, Cy(1) + H / 2);
                _newsArtFrames.Add(t =>
                {
                    ring.Data = ArcGeometry(8, 7, 0.35 + 0.45 * Wave(t * 1.3));
                    turn.Angle = t * 90 % 360;
                    for (int b = 0; b < bars.Count; b++)
                    {
                        double h = 3 + 7 * Math.Abs(Math.Sin(t * 5 + b * 1.3));
                        bars[b].Height = h;
                        Canvas.SetTop(bars[b], Cy(0) + H / 2 - h / 2);
                    }
                    now.Opacity = 0.12 * Wave(t * 2);
                    double k = 0.35 + 0.4 * Wave(t * 3);
                    slot.Opacity = k;
                    plus.Opacity = Math.Min(1, k + 0.2);
                });
                break;
            }
            case "icons":
            {
                // the menu with its icons alive: ✻ turning, the download arrow breathing, the focus ring ticking
                Pill(2, 25, 136, 34, new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)));
                var star = new TextBlock { Text = "✻", FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = 16, Foreground = new SolidColorBrush(ClaudeColor), RenderTransformOrigin = new Point(0.5, 0.52), RenderTransform = new RotateTransform() };
                Canvas.SetLeft(star, 24); Canvas.SetTop(star, 30); c.Children.Add(star);
                var arrowMove = new TranslateTransform();
                var arrow = new Path { Data = Geometry.Parse("M0,-8 V3 M-5,-2 L0,3 L5,-2"), Stroke = new SolidColorBrush(DoneGreen), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, RenderTransform = arrowMove };
                Canvas.SetLeft(arrow, 70); Canvas.SetTop(arrow, 42); c.Children.Add(arrow);
                var bar = new Rectangle { Width = 14, Height = 2, RadiusX = 1, RadiusY = 1, Fill = new SolidColorBrush(Color.FromArgb(0x66, DoneGreen.R, DoneGreen.G, DoneGreen.B)) };
                Canvas.SetLeft(bar, 63); Canvas.SetTop(bar, 51); c.Children.Add(bar);
                var ringTrack = new Ellipse { Width = 18, Height = 18, Stroke = new SolidColorBrush(Color.FromArgb(0x40, FocusColor.R, FocusColor.G, FocusColor.B)), StrokeThickness = 2 };
                Canvas.SetLeft(ringTrack, 101); Canvas.SetTop(ringTrack, 33); c.Children.Add(ringTrack);
                var ring = new Path { Stroke = new SolidColorBrush(FocusColor), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                Canvas.SetLeft(ring, 101); Canvas.SetTop(ring, 33); c.Children.Add(ring);
                _newsArtFrames.Add(t =>
                {
                    ((RotateTransform)star.RenderTransform).Angle = t * 150 % 360;
                    arrowMove.Y = -1.2 + 2.4 * (0.5 - 0.5 * Math.Cos(t * Math.PI * 2 / 1.6));
                    ring.Data = ArcGeometry(9, 8, t % 5 / 5);
                });
                break;
            }
            default:
            {
                // a little settings window: the coloured categories, one picked
                var frame = new Rectangle { Width = 124, Height = 76, RadiusX = 10, RadiusY = 10, Fill = new SolidColorBrush(Color.FromRgb(0x0B, 0x0C, 0x0F)) };
                Canvas.SetLeft(frame, 8); Canvas.SetTop(frame, 4); c.Children.Add(frame);
                Color[] cats = { Color.FromRgb(0xE6, 0xE6, 0xEE), Color.FromRgb(0xA7, 0x8B, 0xFA), Color.FromRgb(0x7C, 0xC8, 0xFF), Color.FromRgb(0xFF, 0x7E, 0xB6), ClaudeColor, FocusColor };
                var tiles = new List<Rectangle>();
                for (int i = 0; i < cats.Length; i++)
                {
                    var tile = new Rectangle { Width = 8, Height = 8, RadiusX = 2.5, RadiusY = 2.5, Fill = new SolidColorBrush(cats[i]) };
                    Canvas.SetLeft(tile, 16); Canvas.SetTop(tile, 10 + i * 10.5); c.Children.Add(tile);
                    var line = new Rectangle { Width = 30 + i % 3 * 8, Height = 4, RadiusX = 2, RadiusY = 2, Fill = new SolidColorBrush(Color.FromArgb(0x44, 255, 255, 255)) };
                    Canvas.SetLeft(line, 29); Canvas.SetTop(line, 12 + i * 10.5); c.Children.Add(line);
                    tiles.Add(tile);
                }
                var card = new Rectangle { Width = 44, Height = 22, RadiusX = 5, RadiusY = 5, Fill = new SolidColorBrush(Color.FromArgb(0x10, 255, 255, 255)) };
                Canvas.SetLeft(card, 78); Canvas.SetTop(card, 28); c.Children.Add(card);
                var toggle = new Rectangle { Width = 14, Height = 8, RadiusX = 4, RadiusY = 4 };
                Canvas.SetLeft(toggle, 104); Canvas.SetTop(toggle, 35); c.Children.Add(toggle);
                _newsArtFrames.Add(t =>
                {
                    int sel = (int)(t / 1.2) % cats.Length;
                    for (int i = 0; i < tiles.Count; i++) tiles[i].Opacity = i == sel ? 1 : 0.35;
                    if (toggle.Fill is not SolidColorBrush tb || tb.Color != cats[sel]) toggle.Fill = new SolidColorBrush(cats[sel]);
                });
                break;
            }
        }
        foreach (var f in _newsArtFrames) f(AnimNow);
    }
}
