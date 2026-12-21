extern alias EmojiWpf;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
// what other apps send keeps its emojis in colour (WPF alone draws them in the text's one colour)
using EmojiText = EmojiWpf::Emoji.Wpf.TextBlock;

namespace Notchy;

/// <summary>
/// Notifications from other apps on the island. When one arrives, the island drops down into a card (like an
/// iPhone banner): the sender's photo (or the app's icon), "WhatsApp · agora", who sent it and
/// the message. Several in a row come one after another ("+2" while more wait). A bell next to the clock counts
/// the new ones and opens "‹ Notificações", grouped by app; clicking one opens its app.
/// </summary>
public partial class MainWindow
{
    private const double NoticeWidth = 380, NoticeHeight = 76, NoticeSeconds = 5;

    private readonly NotificationService _notices = new();

    /// <summary>An app's icon for the settings' "Por aplicativo" list, from one of its notifications in the history (null if none brought one).</summary>
    public System.Windows.Media.Imaging.BitmapSource? NoticeAppIcon(string app)
    {
        string? appId = null;
        foreach (var n in _notices.History)
        {
            if (n.App != app) continue;
            if (_notices.IconOf(n.AppId) is { } icon) return icon;
            appId ??= n.AppId;
        }
        // none cached yet: look the program up the way the tray notices do (once per app, remembered)
        if (_settingsIcons.TryGetValue(app, out var found)) return found;
        try { found = DesktopAppIcon.Find(appId ?? app, app); } catch { found = null; }
        return _settingsIcons[app] = found;
    }

    private readonly Dictionary<string, System.Windows.Media.Imaging.BitmapSource?> _settingsIcons = new();
    private readonly Queue<Notice> _noticeQueue = new();
    private Notice? _noticeShown;
    private int _noticeUnseen;

    private Grid _noticePanel = null!;
    private Border _noticeAvatar = null!;
    private TextBlock _noticeApp = null!, _noticeMore = null!, _noticeTitle = null!, _noticeBody = null!; // (title and body: SetEmojiText, for their emojis)
    private StackPanel _noticeTexts = null!;
    // the mouse resting on a card whose text doesn't fit: it grows to show all of it
    private bool _noticeCardOpen;
    private double _noticeCardOpenHeight;
    private DateTime? _noticeHoverSince;
    private const double NoticeCardBodyLines = 6, NoticeCardHoverMs = 350;
    private double NoticeCardHeight => _noticeCardOpen ? _noticeCardOpenHeight : NoticeHeight;
    private Border _bell = null!;
    private TextBlock _bellBadge = null!, _bellIcon = null!;
    private string _bellGlyph = "";

    // =====================================================================================
    // build
    // =====================================================================================

    private void InitNotices()
    {
        _noticePanel = new Grid { Height = NoticeHeight, VerticalAlignment = VerticalAlignment.Top, Opacity = 0, IsHitTestVisible = false, Cursor = Cursors.Hand };
        _noticePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _noticePanel.ColumnDefinitions.Add(new ColumnDefinition());
        _noticePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // (the button that copies a code)
        _noticeAvatar = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Margin = new Thickness(20, 4, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = White(0x14) };
        _noticePanel.Children.Add(_noticeAvatar);

        var texts = _noticeTexts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 44, 0) };
        Grid.SetColumn(texts, 1);
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        _noticeApp = new TextBlock { FontSize = 10.5, Foreground = White(0x88), VerticalAlignment = VerticalAlignment.Center };
        top.Children.Add(_noticeApp);
        texts.Children.Add(top);
        _noticeTitle = new TextBlock { FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        texts.Children.Add(_noticeTitle);
        _noticeBody = new TextBlock { FontSize = 12, Foreground = White(0xCC), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, MaxHeight = 18 };
        texts.Children.Add(_noticeBody);
        _noticePanel.Children.Add(texts);

        _noticeMore = new TextBlock { FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 18, 0), Visibility = Visibility.Collapsed };
        Grid.SetColumn(_noticeMore, 1);
        Grid.SetColumnSpan(_noticeMore, 2);
        _noticePanel.Children.Add(_noticeMore);

        var close = NoticeCloseButton();
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 4, 16, 0);
        Grid.SetColumn(close, 1);
        Grid.SetColumnSpan(close, 2);
        _noticePanel.Children.Add(close);

        // a click on the card opens the app; dragging it sideways dismisses it
        _noticePanel.RenderTransform = _noticeCardMove;
        MakeSwipeable(_noticePanel, _noticeCardMove, close, ClickNotice, pull: down => PullNotice(down, _noticeTitle, _noticeBody));
        _cardCodeSlot = new Border { VerticalAlignment = VerticalAlignment.Center, Margin = CardCodeRest, Visibility = Visibility.Collapsed };
        Grid.SetColumn(_cardCodeSlot, 2);
        _noticePanel.Children.Add(_cardCodeSlot);
        ((Panel)CompactPanel.Parent).Children.Add(_noticePanel);

        BuildNoticePill();
        BuildBell();
        BuildDevicesChip();
        BuildStatusCapsule();
        _notices.AccessChecked += () => { SyncQuietMode(); UpdateBell(); }; // (the bell, and "Não perturbe"'s moon, once notifications can be read)
        _notices.Arrived += OnNotice;
        _notices.HistoryChanged += RefreshNoticesPage;
        _notices.HistoryChanged += PrepareNoticesPageSoon;
        _notices.Start();
        _ = WarmEmojis(); // (the emoji list, read now off the screen's thread: the first one in Notificações doesn't wait for it)
        // how to open each app from its notification, found ahead of time (the first click doesn't wait for it)
        _ = Task.Run(async () =>
        {
            await Task.Delay(15000);
            NotificationOpener.Warm();
        });
    }

#if DEBUG
    /// <summary>Snapshot tests: the first emoji's cost, split: reading the emoji list, then laying out and drawing one.</summary>
    internal void EmojiColdParts(out double data, out double first)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _ = EmojiWpf::Emoji.Wpf.EmojiData.AllEmoji;
        data = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var one = new EmojiText { Text = "Oi 😀", FontSize = 12 };
        one.Measure(new Size(200, 50));
        one.Arrange(new Rect(one.DesiredSize));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(200, 50, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(one);
        first = clock.Elapsed.TotalMilliseconds;
    }

    /// <summary>Snapshot tests: how long 200 notification lines take to build and lay out, plain and with coloured emojis (ms each).</summary>
    internal (double plain, double emoji) EmojiCost()
    {
        const string text = "📷 Foto, 🚨 Cupom Mercado Livre em Selecionados 🏷️ aproveite 😂🎉";
        double Time(Func<TextBlock> make)
        {
            var host = new StackPanel();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 200; i++) host.Children.Add(make());
            host.Measure(new Size(400, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            return sw.Elapsed.TotalMilliseconds;
        }
        Time(() => NoticeText(text, 12)); // (warm: each emoji is drawn once)
        return (Time(() => new TextBlock { Text = text, FontSize = 12 }), Time(() => NoticeText(text, 12)));
    }

    /// <summary>Settings' test button: 2 s later, time to move the mouse off the settings window and onto the island (or away).</summary>
    internal async void SendNoticeTest()
    {
        await System.Threading.Tasks.Task.Delay(2000);
        _notices.SendTest();
    }
#endif

    /// <summary>"Só no Notchy" only applies once Notchy is known to be able to read notifications: otherwise they'd show nowhere.</summary>
    private void SyncQuietMode()
    {
        if (!_notices.AccessKnown) return;
        bool quiet = S.NotifyEnabled && S.NotifyOnlyNotchy && _notices.Available;
        QuietMode.Sync(quiet);
        _notices.WatchTray = quiet;
    }

    /// <summary>A notification card or a ringing timer/alarm that may show over a full-screen game (each has its own option).</summary>
    private bool FullscreenCardUp => S.NotifyFullscreen && _noticeShown != null && !_noticeInPill || S.RingFullscreen && _ring != null;

    /// <summary>Full screen with nothing allowed to show: the mouse can't open the island.</summary>
    private bool FullscreenHidesIsland => _hiddenForFullscreen && Island.Visibility != Visibility.Visible;

    /// <summary>A full-screen game or video hides the island, except while the volume/brightness bar or a notification card / ringing timer (if that's turned on) is up.</summary>
    private void ApplyFullscreenHide()
    {
        Island.Visibility = _hiddenForFullscreen && !(FullscreenCardUp || _state == IslandState.Volume) ? Visibility.Hidden : Visibility.Visible;
        // the game may have covered the glass under the island since it was last put in place
        if (_hiddenForFullscreen && Island.Visibility == Visibility.Visible && _backdrop != null && _backdrop.Hwnd != IntPtr.Zero) _backdrop.KeepBelow(_hwnd);
    }

    /// <summary>
    /// Full screen: once the card (notification, ringing timer) or bar is done the island goes at once, with no closing
    /// animation over the game, and the mouse that was on it doesn't open it. Call it before the state changes.
    /// </summary>
    private void HideAfterCard()
    {
        if (!_hiddenForFullscreen) return;
        ApplyFullscreenHide();
        if (Island.Visibility == Visibility.Visible) return;
        _hoverTimer.Stop();
        _hoverRequested = _hoverActive = _clickOpened = false;
        _ignoreHoverUntil = DateTime.UtcNow.AddSeconds(1);
    }

    /// <summary>The bell next to the clock, with how many arrived since you last looked.</summary>
    private void BuildBell()
    {
        var right = (StackPanel)MoreButton.Parent;
        // the count right after the bell, in red (inside the header's status capsule: no pill of its own)
        _bellBadge = new TextBlock { FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8D)) };
        var badge = new Border { Child = _bellBadge, Margin = new Thickness(3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5) };
        var g = new StackPanel { Orientation = Orientation.Horizontal };
        g.Children.Add(_bellIcon = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, Foreground = White(0xDD), VerticalAlignment = VerticalAlignment.Center });
        g.Children.Add(badge);
        _bell = new Border { Child = g, Padding = new Thickness(5, 2, 5, 2), CornerRadius = new CornerRadius(9), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center, ToolTip = Loc.T("notif.title") };
        _bell.MouseEnter += (_, _) => _bell.Background = White(0x26);
        _bell.MouseEnter += (_, _) => PrepareNoticesPage(); // (about to be clicked)
        _bell.MouseLeave += (_, _) => _bell.Background = Brushes.Transparent;
        _bell.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            SoundService.Play(Sfx.Click);
            _noticeUnseen = 0;
            UpdateBell();
            double before = clock.Elapsed.TotalMilliseconds;
            _pageTimes = new double[3];
            double built = 0;
            CloseNoticeStacks();
            OpenSubPage(Loc.T("notif.title"), () =>
            {
                var page = NoticesPageForBell();
                built = clock.Elapsed.TotalMilliseconds - before;
                return page;
            });
            double opened = clock.Elapsed.TotalMilliseconds;
            var times = _pageTimes;
            _pageTimes = null;
            // perf.log: where opening Notificações from the bell spends its time (the screen updates at Render; Input runs after it)
            Dispatcher.BeginInvoke(() => PerfWrite($"{DateTime.Now:HH:mm:ss} sino: antes {before:0}ms, montar {built:0}ms (cabeçalhos {times[0]:0}, linhas {times[1]:0}, pilhas {times[2]:0}), " +
                $"abrir {opened - before - built:0}ms, até a tela {clock.Elapsed.TotalMilliseconds - opened:0}ms  |  {_notices.History.Count} notificações"),
                System.Windows.Threading.DispatcherPriority.Input);
        };
        right.Children.Insert(right.Children.IndexOf(MoreButton), _bell);
        UpdateBell();
    }

    private void UpdateBell()
    {
        var badge = (FrameworkElement)_bellBadge.Parent;
        string count = _noticeUnseen > 9 ? "9+" : _noticeUnseen.ToString();
        bool was = badge.Visibility == Visibility.Visible, changed = _bellBadge.Text != count;
        _bellBadge.Text = count;
        badge.Visibility = _noticeUnseen > 0 ? Visibility.Visible : Visibility.Collapsed;
        // it grows in when it shows up, and hops when another one arrives
        if (_noticeUnseen > 0 && (changed || !was)) PopIn(badge, was ? 1.5 : 0.2);
        _bell.Visibility = _notices.Available && S.NotifyEnabled ? Visibility.Visible : Visibility.Collapsed;
        // "Não perturbe": the bell turns into a lilac moon (and the closed island gets its little moon)
        if (_bellGlyph == "") _bellGlyph = _bellIcon.Text;
        bool quiet = S.NotifyQuiet;
        string glyph = quiet ? "\uE708" : _bellGlyph;
        if (_bellIcon.Text != glyph)
        {
            _bellIcon.Text = glyph;
            _bellIcon.Foreground = quiet ? new SolidColorBrush(FocusColor) : White(0xDD);
            _bellIcon.Effect = quiet ? new DropShadowEffect { ShadowDepth = 0, BlurRadius = 7, Opacity = 0.7, Color = FocusColor } : null;
            _bellIcon.RenderTransformOrigin = new Point(0.5, 0.5);
            _bellIcon.RenderTransform = new RotateTransform();
            ((RotateTransform)_bellIcon.RenderTransform).BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(quiet ? -70 : 70, 0, TimeSpan.FromMilliseconds(Dur(420))) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } });
            _bellIcon.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(260))));
        }
        _bell.ToolTip = Loc.T(quiet ? "notif.quiet.on" : "notif.title");
        UpdateQuietSign();
    }

    // =====================================================================================
    // arriving
    // =====================================================================================

    private void OnNotice(Notice n)
    {
        // remember the apps, for the list in the settings
        if (!S.NotifyApps.Contains(n.App))
        {
            S.NotifyApps.Add(n.App);
            S.Save();
        }
        if (!S.NotifyEnabled || S.NotifyMuted.Contains(n.App)) return;
        _ = Task.Run(NotificationOpener.Warm); // (the shortcuts read before the click: once, a no-op after that)
        // the open island already shows the notifications' list, which gets this one on top: seen already, and no copy in a bubble under it
        if (NoticesListOpen && n.Local == null)
        {
            if (!SoundService.Hushed && !S.NotifyQuiet) SoundService.Play(Sfx.Notice);
            return;
        }
        _noticeUnseen++;
        UpdateBell();
        // "Não perturbe" (here or while focusing), or a game/video full screen (unless the card may show there): kept in the history, not shown
        if (S.NotifyQuiet || SoundService.Hushed || _hiddenForFullscreen && !S.NotifyFullscreen) return;
        _noticeQueue.Enqueue(n);
        if (_noticeShown == null) ShowNextNotice();
        else UpdateNoticeCount();
    }

    /// <summary>The open island is on the notifications' list.</summary>
    private bool NoticesListOpen => _state == IslandState.Expanded && _subOpen && _subTitle.Text == Loc.T("notif.title");

    private void UpdateNoticeCount()
    {
        _noticeMore.Text = _pillMore.Text = "+" + _noticeQueue.Count;
        _noticeMore.Visibility = _pillMore.Visibility = _noticeQueue.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowNextNotice()
    {
        if (_noticeQueue.Count == 0)
        {
            _noticeShown = null;
            return;
        }
        var n = _noticeQueue.Dequeue();
        _noticeShown = n;
        ShowNoticeCode(n);
        SetNoticeCardOpen(false);
        _noticeTexts.Margin = NoticeTextsRest;
        _noticePulledShut = _noticeClosing = false;
        _noticeCloseVersion++; // (a pull still folding the one before doesn't touch this one)
        foreach (var t in new[] { _noticeTexts, (FrameworkElement)_pillTitle.Parent })
        {
            t.BeginAnimation(OpacityProperty, null);
            t.Opacity = 1;
        }
        _noticeApp.Text = $"{n.App} · {Loc.T("notif.now")}";
        SetEmojiText(_noticeTitle, n.Title);
        SetEmojiText(_noticeBody, n.Body);
        _noticeBody.Visibility = n.Body.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _noticeAvatar.CornerRadius = new CornerRadius(n.IsPhoto ? 20 : 11);
        _noticeAvatar.Background = n.Avatar != null ? new ImageBrush(n.Avatar) { Stretch = Stretch.UniformToFill } : White(0x14);
        _noticeAccent = n.Accent ?? NoticeNoAccent;
        UpdateNoticeCount();
        if (n.Local is ShotCard shot)
        {
            ShowShotCard(n, shot);
            return;
        }
        if (n.Local is DownloadCard dl)
        {
            ShowDownloadCardNow(n, dl);
            return;
        }
        ApplyFullscreenHide();
        SoundService.Play(Sfx.Notice);
        // the island in use isn't disturbed: under it, as a pill
        if (NoticeGoesUnderIsland)
        {
            ShowNoticePill(n);
            return;
        }
        ShowTransient(CompactMode.Notice, "", "", NoticeStays);
        if (_state == IslandState.Compact && _compactMode == CompactMode.Notice) Fade(_noticePanel, true); // (the one before may have been swiped away)
    }

    /// <summary>
    /// The card (or the pill) dragged down: all of its text at once, as the mouse resting on it would do; dragged up,
    /// back to one line (and it stays so while the mouse is still on it). False when there was nothing to do.
    /// </summary>
    private bool PullNotice(bool down, TextBlock title, TextBlock body)
    {
        if (_noticeShown == null || _noticeShown.Local != null || _pillMorphing) return false;
        var texts = (FrameworkElement)(_noticeInPill ? _pillTitle.Parent : _noticeTexts);
        if (down)
        {
            if (_noticeClosing)
            {
                // back down while its extra lines were fading out: they come back, it stays open
                _noticeClosing = false;
                _noticeCloseVersion++;
                texts.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(Dur(160))));
                return true;
            }
            if (_noticeCardOpen || !(Trimmed(title) || body.Visibility == Visibility.Visible && Trimmed(body))) return false;
            SetNoticeCardOpen(true);
            return true;
        }
        if (!_noticeCardOpen || _noticeClosing) return false;
        // like a row closing: the extra lines fade out first, then it folds to one line, which fades in as it shrinks
        _noticeClosing = true;
        _noticePulledShut = true;
        int version = ++_noticeCloseVersion;
        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(Dur(NoticeTextSwapMs))) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
        fadeOut.Completed += (_, _) =>
        {
            if (version != _noticeCloseVersion) return;
            _noticeClosing = false;
            var time = TimeSpan.FromMilliseconds(Dur(300));
            double pillWas = _noticePill.ActualHeight;
            SetNoticeCardOpen(false);
            if (_noticeInPill)
                _noticePill.BeginAnimation(HeightProperty, new DoubleAnimation(pillWas, PillHeight, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
            if (_state == IslandState.Compact && _compactMode == CompactMode.Notice) AnimateIslandSize(TargetSize(IslandState.Compact), bigMove: false);
            texts.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        };
        texts.BeginAnimation(OpacityProperty, fadeOut);
        return true;
    }

    /// <summary>Pulled back to one line: resting there doesn't open it again until the mouse has left it.</summary>
    private bool _noticePulledShut;
    /// <summary>Pulled up: its extra lines are fading out before it folds (the version tells a later pull from this one).</summary>
    private bool _noticeClosing;
    private int _noticeCloseVersion;

    /// <summary>The mouse resting a moment on the card (or the pill) whose text doesn't fit: it opens.</summary>
    private void HoverOpensNotice(bool over, TextBlock title, TextBlock body)
    {
        if (!over || _noticeSwiping)
        {
            _noticeHoverSince = null;
            _noticePulledShut = false;
            return;
        }
        if (_noticePulledShut) return;
        // held (being pulled or dragged): the pull decides, not the resting mouse
        if (Mouse.LeftButton == MouseButtonState.Pressed)
        {
            _noticeHoverSince = null;
            return;
        }
        _noticeHoverSince ??= DateTime.UtcNow;
        if (!_noticeCardOpen && (DateTime.UtcNow - _noticeHoverSince.Value).TotalMilliseconds >= NoticeCardHoverMs
            && (Trimmed(title) || body.Visibility == Visibility.Visible && Trimmed(body)))
            SetNoticeCardOpen(true);
    }

    /// <summary>
    /// The card, or the pill under the island, at its full height (all of its text, up to a few lines of it), growing
    /// down under its content, which stays where it was; or back to one line, at once (a new one, or a change of shape).
    /// </summary>
    private void SetNoticeCardOpen(bool open)
    {
        if (open == _noticeCardOpen) return;
        _noticeCardOpen = open;
        var pillTexts = (FrameworkElement)_pillTitle.Parent;
        var parts = new (FrameworkElement el, Thickness rest)[]
        {
            (_noticeAvatar, new Thickness(20, 4, 12, 0)), (_noticeTexts, NoticeTextsRest),
            (_pillAvatar, new Thickness(0, 0, 12, 0)), (pillTexts, new Thickness(0)),
            (_cardCodeSlot, CardCodeRest), (_pillCodeSlot, PillCodeRest), (_pillMore, new Thickness(8, 0, 0, 0)),
        };
        if (!open)
        {
            foreach (var tb in new[] { _noticeTitle, _noticeBody, _pillTitle, _pillText })
            {
                tb.TextWrapping = TextWrapping.NoWrap;
                FitEmojiText(tb);
            }
            _noticeBody.MaxHeight = _pillText.MaxHeight = 18;
            foreach (var (el, rest) in parts)
            {
                el.VerticalAlignment = VerticalAlignment.Center;
                el.Margin = rest;
            }
            _noticePill.BeginAnimation(HeightProperty, null);
            _noticePill.Height = PillHeight;
            _noticePanel.Height = NoticeHeight;
            return;
        }
        // the room under the text now: it stays the same under all of it
        double Below(FrameworkElement texts, FrameworkElement frame, double height) =>
            texts.ActualHeight > 0 ? height - (texts.TranslatePoint(new Point(), frame).Y + texts.ActualHeight) : 0;
        double pillBelow = Below(pillTexts, _noticePill, PillHeight), cardBelow = Below(_noticeTexts, _noticePanel, NoticeHeight);
        // pinned where they are now (from the top, so they stay put as it grows)
        foreach (var (el, rest) in parts)
        {
            if (el.Parent is not FrameworkElement host || el.ActualHeight <= 0) continue;
            double y = el.TranslatePoint(new Point(), host).Y;
            el.VerticalAlignment = VerticalAlignment.Top;
            el.Margin = new Thickness(rest.Left, y, rest.Right, 0);
        }
        foreach (var tb in new[] { _noticeTitle, _noticeBody, _pillTitle, _pillText })
        {
            tb.TextWrapping = TextWrapping.Wrap;
            FitEmojiText(tb); // (with emojis: all of it, no longer cut)
        }
        _noticeBody.MaxHeight = _pillText.MaxHeight = (_noticeCode != null ? CodeBodyLines : NoticeCardBodyLines) * 16;
        // where the text starts (it doesn't move) + all of it + the same room under it
        double Opened(FrameworkElement texts, FrameworkElement frame, double below, double least)
        {
            double top = texts.TranslatePoint(new Point(), frame).Y; // (laid out as before: the pin keeps it there)
            texts.Measure(new Size(Math.Max(1, texts.ActualWidth) + texts.Margin.Left + texts.Margin.Right, double.PositiveInfinity));
            return Math.Max(least, top + texts.DesiredSize.Height - texts.Margin.Top + below);
        }
        if (_noticeInPill && !_pillMorphing)
            _noticePill.BeginAnimation(HeightProperty, new DoubleAnimation(Opened(pillTexts, _noticePill, pillBelow, PillHeight), TimeSpan.FromMilliseconds(Dur(360)))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        _noticeCardOpenHeight = Opened(_noticeTexts, _noticePanel, cardBelow, NoticeHeight);
        _noticePanel.Height = NoticeCardHeight;
        if (_state == IslandState.Compact && _compactMode == CompactMode.Notice) AnimateIslandSize(TargetSize(IslandState.Compact), bigMove: false);
    }

    /// <summary>A notification's text at <paramref name="size"/>, its emojis in colour (<see cref="SetEmojiText"/>).</summary>
    private static TextBlock NoticeText(string text, double size)
    {
        var tb = new TextBlock { FontSize = size };
        SetEmojiText(tb, text);
        return tb;
    }


    /// <summary>Its text doesn't fit on its line (it ends in "…").</summary>
    private static List<Action>? _afterLayout;
    /// <summary>Runs <paramref name="check"/> once the layout is done, with every other one asked for meanwhile, in one go (so they make one layout, not one each).</summary>
    private void AfterLayoutInOneGo(Action check)
    {
        if (_afterLayout == null)
        {
            _afterLayout = new();
            Dispatcher.BeginInvoke(() =>
            {
                var all = _afterLayout;
                _afterLayout = null;
                foreach (var each in all!) each();
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        _afterLayout.Add(check);
    }

    private static bool Trimmed(TextBlock tb)
    {
        string all = ShownText(tb); // (an emoji text keeps its words in its own Text)
        if (tb.ActualWidth <= 0 || all.Length == 0) return false;
        // one line: its width alone, kept from the last time (emojis by their pictures: as letters, Windows looks for their font)
        if (tb.TextWrapping == TextWrapping.NoWrap && !all.Contains('\n')) return EmojiTextWidth(tb, all, false) > tb.ActualWidth + 0.5;
        var text = new FormattedText(all, System.Globalization.CultureInfo.CurrentUICulture, tb.FlowDirection,
            new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.White, VisualTreeHelper.GetDpi(tb).PixelsPerDip);
        return text.WidthIncludingTrailingWhitespace > tb.ActualWidth + 0.5 || text.Height > tb.ActualHeight + 2;
    }

    private void EndNotice()
    {
        if (_transient == CompactMode.Notice) _transient = CompactMode.None;
        _noticeShown = null;
        HideAfterCard();
        UpdateState();
    }

    /// <summary>Every frame: when a card's time is up, the next one (if any) comes down.</summary>
    private void UpdateNoticesFrame()
    {
        PlaceNoticePill();
        if (_noticeShown == null) return;
        if (_pillMorphing) return;
        CheckCardStillFits();
        if (_noticeInPill)
        {
            if (_noticePill.IsMouseOver || _noticeSwiping) _pillUntil = KeepNotice(_pillUntil, PillKeepSeconds);
            HoverOpensNotice(_noticePill.IsMouseOver && !_pillMorphing && _noticeShown.Local == null, _pillTitle, _pillText);
            if (DateTime.UtcNow < _pillUntil)
            {
                CheckPillStillNeeded();
                return;
            }
            HideNoticePill();
            _noticeShown = null;
            if (_noticeQueue.Count > 0) ShowNextNotice();
            return;
        }
        // reading it: it waits while the mouse is on it (and, after a moment there, shows all of its text)
        if (_transient == CompactMode.Notice && (_noticePanel.IsMouseOver || _noticeSwiping)) _transientUntil = KeepNotice(_transientUntil, 1.5);
        HoverOpensNotice(_transient == CompactMode.Notice && _noticePanel.IsMouseOver, _noticeTitle, _noticeBody);
        if (_transient == CompactMode.Notice && DateTime.UtcNow < _transientUntil) return;
        _noticeShown = null;
        if (_noticeQueue.Count > 0) ShowNextNotice();
        else HideAfterCard();
    }

    // =====================================================================================
    // the history
    // =====================================================================================

    /// <summary>The empty Notificações: a white bell, eyes shut, two little "z" floating up from it.</summary>
    private static FrameworkElement SleepyBell()
    {
        Path Line(string data, double width) => new()
        {
            Data = Geometry.Parse(data), Stroke = Brushes.White, StrokeThickness = width, StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
        };
        var bell = new Canvas { Width = 52, Height = 52, HorizontalAlignment = HorizontalAlignment.Center };
        bell.Children.Add(Line("M10,40 C13,36 13,32 13,24 A13,13 0 0 1 39,24 C39,32 39,36 42,40 Z", 2.6));
        bell.Children.Add(Line("M21,46 A5,5 0 0 0 31,46", 2.6));
        bell.Children.Add(Line("M20,27 Q22.5,29.5 25,27 M28,27 Q30.5,29.5 33,27", 2.2));
        for (int i = 0; i < 2; i++)
        {
            var z = new TextBlock { Text = "z", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Opacity = 0, RenderTransform = new TranslateTransform() };
            Canvas.SetLeft(z, 44 + i * 5);
            Canvas.SetTop(z, 2 - i * 9);
            bell.Children.Add(z);
            var begin = TimeSpan.FromSeconds(i * 1.5);
            var fade = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(3), RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromPercent(0.3)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            LoopWhileVisible(z, z, UIElement.OpacityProperty, fade);
            var rise = new DoubleAnimation(0, -14, TimeSpan.FromSeconds(3)) { RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin };
            LoopWhileVisible(z, (TranslateTransform)z.RenderTransform, TranslateTransform.YProperty, rise);
        }
        return bell;
    }

    /// <summary>"Não perturbe" (a switch), a thin line, then the trash that clears them all (an action, set apart from it).</summary>
    private FrameworkElement NoticeTopPills(FrameworkElement? clear)
    {
        var pills = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        pills.Children.Add(NoticeQuietPill());
        if (clear != null)
        {
            pills.Children.Add(new Border { Width = 1, Height = 14, Background = White(0x24), Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            pills.Children.Add(clear);
        }
        return pills;
    }

    /// <summary>The trash alone, round: it clears every notification (with the way back for a few seconds).</summary>
    private Border NoticeClearAllButton(Action clear)
    {
        var trash = ListPill(Glyph(0xE74D), "", false, clear);
        ((Panel)trash.Child).Children.RemoveAt(1);
        trash.Padding = new Thickness(7, 5, 7, 5);
        trash.ToolTip = Loc.T("notif.clear.tip");
        return trash;
    }

    /// <summary>
    /// "☾ Não perturbe" over the list, with a switch: on, the switch slides over in the focus colour and glows, and new
    /// notifications only come to the list - no card on the island, no sound.
    /// </summary>
    private FrameworkElement NoticeQuietPill()
    {
        Border pill = null!;
        var knob = new Ellipse { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(2, 0, 2, 0), RenderTransform = new TranslateTransform() };
        var track = new Border { Width = 24, Height = 14, CornerRadius = new CornerRadius(7), Child = knob, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        void Look(bool animate)
        {
            bool on = S.NotifyQuiet;
            var time = TimeSpan.FromMilliseconds(Dur(animate ? 260 : 0));
            track.Background = on ? new SolidColorBrush(FocusColor) : White(0x26);
            knob.Fill = on ? new SolidColorBrush(Color.FromRgb(0x1B, 0x12, 0x30)) : White(0xDD);
            ((TranslateTransform)knob.RenderTransform).BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(on ? 10 : 0, time) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } });
            if (on)
            {
                Glow(track, FocusColor);
                if (track.Effect is DropShadowEffect fx) { fx.BlurRadius = 10; fx.Opacity = 0.7; }
            }
            else track.Effect = null;
            var ink = on ? new SolidColorBrush(Color.FromRgb(0xD9, 0xCC, 0xFF)) : White(0xDD);
            foreach (var t in ((Panel)pill.Child).Children.OfType<TextBlock>()) t.Foreground = ink;
            pill.ToolTip = Loc.T(on ? "notif.quiet.on" : "notif.quiet.tip");
        }
        pill = ListPill(Glyph(0xE708), Loc.T("focus.quiet"), false, () =>
        {
            S.NotifyQuiet = !S.NotifyQuiet;
            S.Save();
            Look(true);
            UpdateBell();
        });
        ((Panel)pill.Child).Children.Add(track);
        pill.Padding = new Thickness(9, 4, 5, 4);
        Look(false);
        return pill;
    }

    /// <summary>
    /// The last Notificações page built and its pieces, so the bell shows it again (some 20 ms, instead of 100+ to build
    /// and lay out a whole new one) with only what changed put in: a conversation with a new message, one gone, a time.
    /// </summary>
    private NoticesKept? _noticesKept;

    private sealed class NoticesKept
    {
        public FrameworkElement Page = null!;
        public required StackPanel List;
        public required string Rest; // (what makes it another page altogether: the language)
        public FrameworkElement? Top; // (the line on top, or "Desfazer" in its place)
        public string TopState = "";
        public bool Stale; // (some conversations are still as they were, or missing)
        public readonly Queue<Action> Later = new(); // (conversations down the list, not built yet)
        public readonly Dictionary<string, (Border head, Border body, StackPanel rows)> Groups = new();
        public readonly Dictionary<(string app, string title), (List<Notice> shown, Notice? here, List<FrameworkElement> parts)> Chats = new();
    }

    /// <summary>A notification line's time ("agora", "14:32"…), to bring up to date on a kept page.</summary>
    private sealed record NoticeWhenStamp(DateTime Time);

    // (all else is put in place: a muted app is a group gone, "Não perturbe" the top line, a folded app, an opened
    // text or stack change the kept page themselves)
    private static string NoticesRestKey() => Loc.Culture.Name;

    /// <summary>What the top line shows: "Desfazer" or the count and the quiet switch.</summary>
    private string NoticesTopState(int count, bool undoOnTop) => undoOnTop ? "undo\n" + _noticeClearedText + "\n" + _noticeUndoUntil.Ticks : $"{count}\n{S.NotifyQuiet}";

    /// <summary>Lines swiped or slid away (cleared): back with "Desfazer", they're built again, not shown as they were left.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object> _noticeGone = new();
    private bool NoticeGone(FrameworkElement e) => _noticeGone.TryGetValue(e, out _);

    /// <summary>A stack's conversation, how to close it at once, and how to give it its messages as they are now (false: build it again).</summary>
    /// <param name="Bubbles">A messaging conversation's bubbles (<see cref="NoticeChatCard"/>).</param>
    private sealed record NoticeStackCloser(string Key, Action Close, Func<List<Notice>, bool> Update, Panel? Bubbles = null);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, NoticeStackCloser> _noticeStackClosers = new();

    /// <summary>The bell opens Notificações with every stack closed (an open one is long to lay out): the kept page's, in place.</summary>
    private void CloseNoticeStacks()
    {
        if (_noticeOpenStacks.Count > 0 && _noticesKept is { } kept)
            foreach (var (_, _, parts) in kept.Chats.Values)
                foreach (var p in parts)
                    if (_noticeStackClosers.TryGetValue(p, out var c) && _noticeOpenStacks.Contains(c.Key)) c.Close();
        _noticeOpenStacks.Clear();
    }

    /// <summary>The notifications the page lists (an app's, or all), as they are now.</summary>
    private List<Notice> LiveNotices(string? app) => _notices.History.Where(n => !S.NotifyMuted.Contains(n.App) && (app == null || n.App == app)).ToList();

    /// <summary>The page for the bell: the kept one brought up to date, else a new one.</summary>
    private FrameworkElement NoticesPageForBell()
    {
        // (many at once and clicked right away: what shows is right from the first frame, the rest of the list follows the slide)
        if (_noticesKept is not { } kept || !PatchNoticesPage(kept, 0, onScreen: true)) return NoticesPage();
        if (kept.Stale) NoticeTrickle(NoticesStep);
        foreach (var tb in AllOf<TextBlock>(kept.List))
            if (tb.Tag is NoticeWhenStamp s && NoticeWhen(s.Time) is var when && tb.Text != when) tb.Text = when;
        NoticeTrickle(null); // (still building: not while it slides in)
        if (kept.Page is ScrollViewer sv) sv.ScrollToTop(); // (back at the top, as a new one would be)
        else FindScroller(kept.Page)?.ScrollToTop();
        LayOutHiddenNotices(); // (all of its layout before the slide starts, none in the middle of it)
        return kept.Page;
    }

    /// <summary>The kept page, closed, laid out and drawn as it will be on screen (hidden, the island's own layout skips it).</summary>
    private void LayOutHiddenNotices()
    {
        if (_noticesKept?.Page is not { } page || _subPage.Visibility == Visibility.Visible || _subPage.Children.Count != 1 || !ReferenceEquals(_subPage.Children[0], page)) return;
        double width = _subPage.ActualWidth > 0 ? _subPage.ActualWidth : 440;
        page.Measure(new Size(width, double.PositiveInfinity));
        page.Arrange(new Rect(0, 0, width, Math.Min(Math.Ceiling(page.DesiredSize.Height), MaxSubHeight)));
        page.UpdateLayout();
    }

    private System.Windows.Threading.DispatcherTimer? _noticePrepareTimer;

    /// <summary>
    /// The list changed with its page closed: once the notification has come in, the page is brought up to date out of
    /// sight, so the bell only shows it. More of them meanwhile don't put it off (a busy group would keep it from ever being ready).
    /// </summary>
    private void PrepareNoticesPageSoon()
    {
        if (_noticePrepareTimer == null)
        {
            _noticePrepareTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Dur(460) + 340) };
            _noticePrepareTimer.Tick += (_, _) => PrepareNoticesPage();
        }
        if (!_noticePrepareTimer.IsEnabled && !NoticesPageOpen) _noticePrepareTimer.Start();
    }

    /// <summary>What changed goes into the closed page from now on, a conversation at a time (the mouse on the bell doesn't wait for <see cref="PrepareNoticesPageSoon"/>).</summary>
    private void PrepareNoticesPage()
    {
        if (_noticePrepareTimer?.IsEnabled != true) return; // (nothing new)
        _noticePrepareTimer.Stop();
        NoticeTrickle(NoticesStep, sliding: false);
    }

    /// <summary>Brings one more conversation of Notificações up to date, the top ones first; whether there are more.</summary>
    private bool NoticesStep()
    {
        if (!S.NotifyEnabled || LiveNotices(null).Count == 0) return false;
        if (NoticesPageOpen)
        {
            if (_noticesKept is not { Stale: true } open) return false;
            if (FindScroller(_subPage)?.VerticalOffset > 0)
            {
                RefreshNoticesPage(); // (scrolled already: all of it, what's being read stays where it is)
                return false;
            }
            if (!PatchNoticesPage(open, 1, onScreen: true)) return false;
            FitSubPage();
            return open.Stale;
        }
        if (_subOpen) return false; // (another page is in its place)
        var page = _noticesKept is { } kept && PatchNoticesPage(kept, 1) ? kept.Page : NoticesPage();
        if (_subPage.Children.Count != 1 || !ReferenceEquals(_subPage.Children[0], page))
        {
            _subPage.Children.Clear();
            _subPage.Children.Add(page);
        }
        return _noticesKept!.Stale;
    }

    /// <summary>
    /// The open Notificações after the list changed (one cleared, undone, one arrived…): the page on screen gets only what
    /// changed, and the rest glides to its new place; built whole only when it can't be (another page is on screen).
    /// </summary>
    private void RefreshNoticesPage()
    {
        if (!NoticesPageOpen) return;
        if (_noticesKept is { } kept && _subPage.Children.Count > 0 && ReferenceEquals(_subPage.Children[^1], kept.Page) && _state == IslandState.Expanded)
        {
            var before = ListGlide.Snap(_subPage);
            var sv = FindScroller(_subPage);
            double scrolled = sv?.VerticalOffset ?? 0;
            var reading = ReadingChat(sv);
            if (PatchNoticesPage(kept))
            {
                FitSubPage();
                if (sv != null && (scrolled > 0 || reading != null))
                {
                    // the list stays where it was scrolled to (as when it was drawn again)
                    _subPage.UpdateLayout();
                    sv.ScrollToVerticalOffset(scrolled);
                    if (reading is { } was)
                    {
                        sv.UpdateLayout();
                        KeepReading(sv, was);
                    }
                    sv.UpdateLayout(); // (before the glide reads where everything is now)
                }
                if (reading != null) FadeThoseItPassed(_subPage, before, reading.Value.card);
                ListGlide.Play(_subPage, before, Dur(300), newInPlace: reading != null);
                return;
            }
        }
        RefreshSubPage(() => _noticesKept is { } k && PatchNoticesPage(k) ? k.Page : NoticesPage());
    }

    /// <summary>The island's height follows the open page's (only what changed is measured again).</summary>
    private void FitSubPage()
    {
        if (!_subOpen || _subPage.Children.Count == 0 || _subPage.Children[^1] is not FrameworkElement content) return;
        content.Measure(new Size(440, double.PositiveInfinity));
        double h = Math.Min(Math.Ceiling(content.DesiredSize.Height), MaxSubHeight);
        if (Math.Abs(h - _subHeight) < 0.5) return;
        _subHeight = h;
        if (_state == IslandState.Expanded) AnimateIslandSize(TargetSize(IslandState.Expanded), bigMove: false);
    }

    private static IEnumerable<T> AllOf<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (c is T t) yield return t;
            foreach (var d in AllOf<T>(c)) yield return d;
        }
    }

    /// <summary>
    /// Puts into the kept page what changed since it was built: each conversation whose notifications changed is built
    /// again (the rest stay as they are, already laid out), its app's line with its count, the order, the top line.
    /// False when it can't (nothing left to list, or another language): the page is built whole then.
    /// </summary>
    /// <param name="limit">How many conversations to build at most; with more, the page is left <see cref="NoticesKept.Stale"/>.</param>
    /// <param name="onScreen">Those the island shows without scrolling are all built, whatever the limit.</param>
    private bool PatchNoticesPage(NoticesKept kept, int limit = int.MaxValue, bool onScreen = false)
    {
        if (kept.Rest != NoticesRestKey()) return false;
        var all = LiveNotices(null);
        if (all.Count == 0) return false;
        kept.Later.Clear(); // (what's still missing goes in below)
        kept.Stale = false;
        // (as NoticesPage places them: the one swiped away keeps its place as its "Desfazer" line)
        var here = _noticeClearedHere;
        bool undoOnTop = _noticeCleared != null && here == null;
        var placed = all.ToList();
        if (here != null)
        {
            int older = placed.FindIndex(n => n.Time < here.Time);
            placed.Insert(older >= 0 ? older : placed.Count, here);
        }
        var groups = placed.GroupBy(n => n.App).ToList();
        var changed = new HashSet<string>();
        // an app's line or place slid away (cleared, then back with "Desfazer"): the app is built anew
        foreach (var (app, g) in kept.Groups.ToList())
            if (NoticeGone(g.head) || NoticeGone(g.body))
            {
                kept.Groups.Remove(app);
                foreach (var key in kept.Chats.Keys.Where(k => k.app == app).ToList()) kept.Chats.Remove(key);
                changed.Add(app);
            }
        var now = new HashSet<(string, string)>();
        double y = 36; // (about where each conversation is, rather too high than too low: the top line, an app's, a stack, a line)
        foreach (var g in groups)
        {
            y += 30;
            foreach (var chat in g.GroupBy(n => n.Title))
            {
                bool seen = onScreen && y < MaxSubHeight;
                if (!_noticeFolded.Contains(g.Key)) y += chat.Count() > 1 && !IsChatApp(g.Key) ? 56 : 42;
                var key = (g.Key, chat.Key);
                now.Add(key);
                var shown = chat.ToList();
                var hereIn = here != null && shown.Contains(here) ? here : null; // (its "Desfazer" line in it, or not)
                if (kept.Chats.TryGetValue(key, out var had) && had.shown.SequenceEqual(shown) && had.here == hereIn && !had.parts.Any(NoticeGone)
                    && !shown.Any(_noticeRestoring.Contains)) continue; // (back with "Desfazer": built anew, so it glows as it comes back)
                // (one to be undone, or slid away, can't wait)
                if (!seen && here == null && _noticeRestoring.Count == 0 && had.parts?.Any(NoticeGone) != true && limit-- <= 0)
                {
                    kept.Stale = true;
                    continue;
                }
                // a stack with new messages (or some gone): only those cards are made (or leave), the others stay as they are
                if (had.parts is [var stack] && hereIn == null && had.here == null && !NoticeGone(stack) && !shown.Any(_noticeRestoring.Contains)
                    && _noticeStackClosers.TryGetValue(stack, out var its) && its.Update(shown))
                {
                    kept.Chats[key] = (shown, null, had.parts);
                    changed.Add(g.Key);
                    continue;
                }
                kept.Chats[key] = (shown, hereIn, NoticeChatParts(g.Key, chat.Key, shown, here));
                changed.Add(g.Key);
            }
        }
        groups.RemoveAll(g => g.All(n => !kept.Chats.ContainsKey((g.Key, n.Title)))); // (none of it built yet: with its first one)
        foreach (var key in kept.Chats.Keys.Where(k => !now.Contains(k)).ToList())
        {
            kept.Chats.Remove(key);
            changed.Add(key.app);
        }
        string top = NoticesTopState(all.Count, undoOnTop);
        if (changed.Count == 0 && top == kept.TopState) return true;
        if (top != kept.TopState || kept.Top == null)
        {
            kept.Top = undoOnTop ? ListGlide.Key(NoticeUndoRow(), "undo") : NoticesTop(all.Count, kept);
            kept.TopState = top;
        }
        foreach (var app in kept.Groups.Keys.Where(a => groups.All(g => g.Key != a)).ToList()) kept.Groups.Remove(app);
        var want = new List<UIElement> { kept.Top };
        foreach (var g in groups)
        {
            var listed = g.ToList();
            var items = listed.Where(n => n != here).ToList();
            if (!kept.Groups.TryGetValue(g.Key, out var parts)) kept.Groups[g.Key] = parts = NoticeGroupParts(g.Key, listed, items);
            else if (changed.Contains(g.Key))
            {
                kept.Groups[g.Key] = parts = (NoticeGroupHeadOf(g.Key, items.Count > 0 ? items : listed, parts.body, parts.rows, items.Count), parts.body, parts.rows);
                // its light's thread too (its colour may be known only now)
                var inside = (Grid)parts.body.Child;
                while (inside.Children.Count > 1) inside.Children.RemoveAt(1);
                if (NoticeAccentThread(items) is { } thread) inside.Children.Add(thread);
            }
            if (changed.Contains(g.Key)) SetChildren(parts.rows, g.GroupBy(n => n.Title).Where(c => kept.Chats.ContainsKey((g.Key, c.Key))).SelectMany(c => kept.Chats[(g.Key, c.Key)].parts));
            want.Add(parts.head);
            want.Add(parts.body);
        }
        SetChildren(kept.List, want);
        return true;
    }

    /// <summary>
    /// Makes <paramref name="panel"/> hold these, in this order. What leaves the panel is laid out again when it comes
    /// back, so whatever can stays in it: the tallest set already in the right order; only the rest is taken out and put in.
    /// </summary>
    private static void SetChildren(Panel panel, IEnumerable<UIElement> want)
    {
        var list = want.ToList();
        if (panel.Children.Cast<UIElement>().SequenceEqual(list)) return;
        var had = panel.Children.Cast<UIElement>().ToList();
        // the heaviest run of those that are already in order: best[i] ends at list[i], after list[from[i]]
        var at = list.Select(e => had.IndexOf(e)).ToArray();
        var best = new double[list.Count];
        var from = new int[list.Count];
        int last = -1;
        for (int i = 0; i < list.Count; i++)
        {
            from[i] = -1;
            if (at[i] < 0) continue;
            for (int j = 0; j < i; j++)
                if (at[j] >= 0 && at[j] < at[i] && best[j] > best[i]) (best[i], from[i]) = (best[j], j);
            best[i] += 1 + list[i].DesiredSize.Height;
            if (last < 0 || best[i] > best[last]) last = i;
        }
        var stay = new HashSet<UIElement>();
        for (; last >= 0; last = from[last]) stay.Add(list[last]);
        foreach (var el in had) if (!stay.Contains(el)) panel.Children.Remove(el);
        for (int i = 0; i < list.Count; i++) if (!stay.Contains(list[i])) panel.Children.Insert(i, list[i]);
    }

    private FrameworkElement NoticesPage()
    {
        FrameworkElement? page = null;
        var list = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var all = LiveNotices(null);
        // one swiped away: its "Desfazer" goes where it was (it stays in the list for its place, drawn as that line)
        var here = all.Count > 0 ? _noticeClearedHere : null;
        // others just cleared (all of them, an app, a conversation): "Desfazer" takes the top line's place for a moment
        bool undoOnTop = _noticeCleared != null && here == null;
        FrameworkElement? undoRow = undoOnTop ? ListGlide.Key(NoticeUndoRow(), "undo") : null;
        if (undoRow != null) list.Children.Add(undoRow);
        var placed = all.ToList();
        if (here != null)
        {
            int older = placed.FindIndex(n => n.Time < here.Time); // (back where it was: before the first one older than it)
            placed.Insert(older >= 0 ? older : placed.Count, here);
        }
        var groups = placed.GroupBy(n => n.App).ToList();
        if (all.Count == 0)
        {
            // (the page kept stays: everything back with "Desfazer", it's brought up to date)
            // (3.0: the page is tall now, so nothing to show is a sleeping bell)
            if (!undoOnTop) list.Children.Add(ListGlide.Key(ListTop("", NoticeQuietPill()), "top"));
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, Math.Max(0, (PageContentHeight - 98) / 2 - 32), 0, 0) }; // (in the middle of the page)
            empty.Children.Add(SleepyBell());
            empty.Children.Add(new TextBlock { Text = Loc.T("notif.empty"), FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0), Foreground = White(0x99), HorizontalAlignment = HorizontalAlignment.Center });
            list.Children.Add(ListGlide.Key(empty, "top"));
            return Scroller(list, maxHeight: MaxSubHeight - 10);
        }
        var kept = new NoticesKept { List = list, Rest = NoticesRestKey(), TopState = NoticesTopState(all.Count, undoOnTop) };
        kept.Top = undoRow ?? NoticesTop(all.Count, kept);
        if (undoRow == null) list.Children.Add(kept.Top);
        // grouped by app, the app with the newest one first. What the island shows at first is built now; the conversations
        // further down (off the screen until it scrolls, or in a folded app) come one by one once the page is in, so a long list opens at once.
        int built = 0;
        bool redrawn = NoticesPageOpen; // (drawn again while open, perhaps scrolled down: all of it now, so it can stay where it was)
        foreach (var group in groups)
        {
            var listed = group.ToList();
            if (redrawn || built < NoticeRowsAtOnce) AddGroup(listed);
            // the same person / conversation more than once: one stack (iOS-like), opened with a click
            // (every conversation: one left out could never be cleared alone, only with its whole app)
            foreach (var chat in listed.GroupBy(n => n.Title))
                if (redrawn || built < NoticeRowsAtOnce && !_noticeFolded.Contains(group.Key)) built += AddChat(listed, chat);
                else kept.Later.Enqueue(() => AddChat(listed, chat));
        }
        if (kept.Later.Count > 0)
            NoticeTrickle(() =>
            {
                // (another page built meanwhile, or this one brought up to date, which puts in all that was missing: nothing left to do)
                if (_noticesKept != kept || !kept.Later.TryDequeue(out var next)) return false;
                next();
                if (kept.Later.Count > 0) return true;
                if (NoticesPageOpen) FitSubPage();
                return false;
            });
        // always in a scroller: an opened stack or group can make it taller than the island after it's built
        page = Scroller(list, maxHeight: MaxSubHeight - 10);
        kept.Page = page;
        _noticesKept = kept;
        return page;

        void AddGroup(List<Notice> listed)
        {
            string app = listed[0].App;
            // (what's really there: the one swiped away is only its line)
            var parts = kept.Groups[app] = NoticeGroupParts(app, listed, listed.Where(n => n != here).ToList());
            list.Children.Add(parts.head);
            list.Children.Add(parts.body);
        }

        // one conversation's lines, under its app's (put in first when it isn't there yet); how many they are
        int AddChat(List<Notice> listed, IGrouping<string, Notice> chat)
        {
            string app = listed[0].App;
            if (!kept.Groups.ContainsKey(app)) AddGroup(listed);
            var withHere = chat.ToList();
            var chatParts = NoticeChatParts(app, chat.Key, withHere, here);
            kept.Chats[(app, chat.Key)] = (withHere, here != null && withHere.Contains(here) ? here : null, chatParts);
            foreach (var p in chatParts) kept.Groups[app].rows.Children.Add(p);
            return chatParts.Count;
        }
    }

    // what Notificações still has to build (conversations, cards hidden in the stacks): a piece at a time
    private readonly List<Func<bool>> _noticeTrickle = new();
    private System.Windows.Threading.DispatcherTimer? _noticeTrickleTimer;
    private DateTime _islandMovingUntil; // (opening or closing: nothing is built meanwhile)

    /// <summary>
    /// Builds what isn't seen yet a small piece at a time, with frames in between, never while the page slides in or the island opens.
    /// <paramref name="step"/> builds one and says whether there's more; null: only wait for the slide again.
    /// </summary>
    private void NoticeTrickle(Func<bool>? step, bool sliding = true)
    {
        // (the conversations before the cards hidden in them)
        if (step != null && !_noticeTrickle.Contains(step)) _noticeTrickle.Insert(step == NoticesStep ? 0 : _noticeTrickle.Count, step);
        if (_noticeTrickle.Count == 0) return;
        if (_noticeTrickleTimer == null)
        {
            _noticeTrickleTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            _noticeTrickleTimer.Tick += (_, _) =>
            {
                if (DateTime.UtcNow < _islandMovingUntil) return;
                _noticeTrickleTimer.Interval = TimeSpan.FromMilliseconds(30);
                var next = _noticeTrickle[0];
                if (!next()) _noticeTrickle.Remove(next);
                if (!_subOpen) LayOutHiddenNotices(); // (that piece laid out now, not in the bell's click)
                if (_noticeTrickle.Count == 0) _noticeTrickleTimer.Stop();
            };
        }
        if (_noticeTrickleTimer.IsEnabled && step != null && sliding) return;
        _noticeTrickleTimer.Stop();
        _noticeTrickleTimer.Interval = TimeSpan.FromMilliseconds(sliding ? Dur(300) + 150 : 30);
        _noticeTrickleTimer.Start();
    }

    /// <summary>The line on top: how many, the quiet switch and the X that clears them all (the ones there when it's clicked).</summary>
    private FrameworkElement NoticesTop(int count, NoticesKept kept) =>
        ListGlide.Key(ListTop(count == 1 ? Loc.T("notif.count1") : Loc.F("notif.count", count),
            NoticeTopPills(NoticeClearAllButton(() => ClearNotices(LiveNotices(null), Loc.T("notif.cleared.all"), NoticesPageRows(kept).ToList())))), "top");

    /// <summary>Every app's line and notification line on the page, top to bottom (they slide away when all are cleared).</summary>
    private static IEnumerable<FrameworkElement> NoticesPageRows(NoticesKept kept)
    {
        foreach (var el in kept.List.Children.OfType<FrameworkElement>())
            foreach (var (head, body, rows) in kept.Groups.Values)
            {
                if (el == head) yield return head;
                else if (el == body) foreach (var r in rows.Children.OfType<FrameworkElement>()) yield return r;
            }
    }

    /// <summary>An app's line and the (still empty) place under it for its notifications, with the thread of its light.</summary>
    private (Border head, Border body, StackPanel rows) NoticeGroupParts(string app, List<Notice> listed, List<Notice> items)
    {
        var rows = new StackPanel();
        // a thread of the app's light down the side of its notifications, fading out
        var inside = new Grid();
        inside.Children.Add(rows);
        if (NoticeAccentThread(items) is { } thread) inside.Children.Add(thread);
        var body = new Border { Child = inside, ClipToBounds = true, Tag = new GlideKey("body:" + app) };
        if (_noticeFolded.Contains(app)) body.Height = 0;
        return (NoticeGroupHeadOf(app, items.Count > 0 ? items : listed, body, rows, items.Count), body, rows);
    }

    /// <summary>The thread of the app's light down the side of its notifications (none while its colour isn't known).</summary>
    private static Border? NoticeAccentThread(List<Notice> items) => NoticeAppAccent(items) is Color c
        ? new Border { Width = 2, CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 6),
            Opacity = 0.55, IsHitTestVisible = false, Background = new LinearGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B), 90) }
        : null;

    /// <summary>An app's line; its X and swipe clear the app's notifications there when it's done.</summary>
    private Border NoticeGroupHeadOf(string app, List<Notice> items, Border body, StackPanel rows, int count)
    {
        Border head = null!;
        head = Timed(0, () => NoticeGroupHead(items, body, count,
            () => ClearNotices(LiveNotices(app), Loc.F("notif.cleared.app", app), new List<FrameworkElement> { head }.Concat(rows.Children.OfType<FrameworkElement>()).ToList())));
        SwipeToClear(head, () => new FrameworkElement[] { head, body }, () => ClearNotices(LiveNotices(app), Loc.F("notif.cleared.app", app), null));
        head.Tag = new GlideKey("head:" + app);
        return head;
    }

    /// <summary>
    /// One conversation's lines: a stack when it has more than one notification, else its line; with the "Desfazer" line
    /// of the one just swiped away (<paramref name="here"/>) where it was.
    /// </summary>
    private List<FrameworkElement> NoticeChatParts(string app, string title, List<Notice> withHere, Notice? here)
    {
        var parts = new List<FrameworkElement>();
        var msgs = withHere.Where(n => n != here).ToList();
        bool hasHere = here != null && withHere.Contains(here);
        string stackKey = app + "\n" + title;
        if (msgs.Count > 1 && IsChatApp(app))
        {
            parts.Add(ListGlide.Key(Timed(2, () => NoticeChatCard(msgs)), "stack:" + app + "|" + title));
            if (hasHere) parts.Add(NoticeUndoHere(here!));
            return parts;
        }
        if (msgs.Count > 1)
        {
            // all of its messages (with only the newest few, clearing one brought the next in its place: it looked as if it hadn't gone);
            // opened, the one swiped away keeps its place in it as its "Desfazer" line
            bool inStack = hasHere && _noticeOpenStacks.Contains(stackKey);
            var cardsOf = (inStack ? withHere : msgs).Take(NoticeStackMax).ToList();
            parts.Add(ListGlide.Key(Timed(2, () => NoticeStack(cardsOf, msgs, inStack ? here : null)), "stack:" + app + "|" + title));
            if (hasHere && !inStack) parts.Add(NoticeUndoHere(here!)); // (closed: under it)
            return parts;
        }
        // one message or none left: the line and the message in the order they came
        foreach (var n in withHere)
        {
            if (n == here)
            {
                parts.Add(NoticeUndoHere(n));
                continue;
            }
            var row = Timed(1, () => NoticeRow(n, out _));
            row.Tag = new GlideKey(n);
            if (_noticeRestoring.Contains(n)) PlayRestored(row, row, n.Accent, Brushes.Transparent); // (back with "Desfazer")
            SwipeToClear(row, () => new[] { row }, () => ClearNotices(new List<Notice> { n }, Loc.T("notif.cleared.one"), null, here: true), pull: RowPull(row));
            parts.Add(row);
        }
        return parts;
    }

    /// <summary>While the bell builds the page: ms spent on the apps' lines, the notification lines and the stacks (for perf.log).</summary>
    private double[]? _pageTimes;


    private T Timed<T>(int part, Func<T> make)
    {
        if (_pageTimes == null) return make();
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        var made = make();
        _pageTimes[part] += System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return made;
    }

    /// <summary>How many notification lines Notificações builds before it shows (more than the island fits); the rest come right after.</summary>
    private const int NoticeRowsAtOnce = 8;

    // ---- the same title again: a stack (a messaging app's conversation is one card: MainWindow.NoticeChat.cs)

    private const double StackPeek = 7, StackGap = 4;
    private const int NoticeStackMax = 30; // (a conversation's cards in its stack: all of them, short of a flood)
    private readonly HashSet<string> _noticeOpenStacks = new();

    /// <summary>
    /// Several notifications from one person or conversation. Closed: the newest in front, the next two peeking out under
    /// it, smaller and dimmer; a click fans them out one under the other, with "Mostrar menos" above to gather them again.
    /// Swiping it clears the whole conversation.
    /// </summary>
    /// <param name="cleared">One just swiped away from it (in <paramref name="shown"/>, not in <paramref name="all"/>): its card is its "Desfazer" line, in its place.</param>
    private FrameworkElement NoticeStack(List<Notice> shown, List<Notice> all, Notice? cleared = null)
    {
        string key = shown[0].App + "\n" + shown[0].Title;
        var cards = new List<(Border card, FrameworkElement row, ScaleTransform scale, TranslateTransform move, object? tip, Notice n, Action<bool, bool> setOpen)>();
        var deck = new Grid { Background = Brushes.Transparent };
        bool IsOpen() => _noticeOpenStacks.Contains(key);
        // "+3": how many more are under the front one (only while it's closed)
        var more = new Border { CornerRadius = new CornerRadius(8), Background = White(0x22), Padding = new Thickness(6, 0, 6, 1),
            Child = new TextBlock { Text = "+" + (all.Count - 1), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White } };
        Action relay = () => { }; // (a card opened or closed: Lay, once it exists)
        var titles = new List<TextBlock>();
        static TextBlock TitleOf(FrameworkElement row) => (TextBlock)((Panel)((Grid)((Border)row).Child).Children[1]).Children[0];
        // a card, behind the ones already there (or a new message's, in front of them). Closed, only the front one and the two peeking under it are built;
        // the rest come when it opens (a long conversation would make Notificações slow to open)
        void AddCard(Notice n, bool inFront = false)
        {
            if (n == cleared)
            {
                // the one swiped away: its "Desfazer" line holds its place among the cards
                var line = NoticeUndoHere(n);
                line.Margin = new Thickness(0);
                var lineScale = new ScaleTransform(1, 1);
                var lineMove = new TranslateTransform();
                var lineHolder = new Border { Child = new Border { Child = line, CornerRadius = new CornerRadius(13) }, VerticalAlignment = VerticalAlignment.Top,
                    RenderTransformOrigin = new Point(0.5, 1), RenderTransform = new TransformGroup { Children = { lineScale, lineMove } } };
                cards.Add((lineHolder, line, lineScale, lineMove, null, n, (_, _) => { }));
                deck.Children.Insert(0, lineHolder);
                lineHolder.SizeChanged += (_, _) => Refit();
                return;
            }
            var row = NoticeRow(n, out var setOpen, n == shown.First(m => m != cleared) ? more : null, resized: () => relay());
            row.Margin = new Thickness(0);
            // back with "Desfazer", the stack open: this card on its own (closed, the stack plays it as one: below)
            if (IsOpen() && _noticeRestoring.Contains(n)) PlayRestored(row, row, n.Accent, Brushes.Transparent);
            // opened, "Lucas · 3" heads the cards: each one is just its message (a card with none keeps its title)
            if (n.Body.Length > 0) titles.Add(TitleOf(row));
            var card = new Border { Child = row, CornerRadius = new CornerRadius(13), Background = White(0x10) };
            // the holder keeps the card's place in the stack; the card inside is what a swipe moves
            var scale = new ScaleTransform(1, 1);
            var move = new TranslateTransform();
            var holder = new Border { Child = card, VerticalAlignment = VerticalAlignment.Top, RenderTransformOrigin = new Point(0.5, 1), RenderTransform = new TransformGroup { Children = { scale, move } } };
            var one = n;
            // opened stack: a card pulled down opens its text; pulled up, it closes it
            var rowPull = RowPull(row);
            SwipeToClear(card, () => new[] { card }, () => ClearNotices(new List<Notice> { one }, Loc.T("notif.cleared.one"), null, here: true), active: IsOpen,
                pull: down => rowPull?.Invoke(down) == true);
            cards.Insert(inFront ? 0 : cards.Count, (holder, row, scale, move, row.ToolTip, n, setOpen));
            deck.Children.Insert(inFront ? deck.Children.Count : 0, holder); // (the newest drawn last: in front)
            holder.SizeChanged += (_, _) => Refit();
        }
        // a card's height: an opened one is taller (its own height, already the one it's growing to, or measured)
        double H(int i)
        {
            if (cards[i].row.ReadLocalValue(HeightProperty) is double d && !double.IsNaN(d)) return d;
            cards[i].card.Measure(new Size(deck.ActualWidth > 0 ? deck.ActualWidth : 440, double.PositiveInfinity));
            return cards[i].card.DesiredSize.Height;
        }

        // card i's part below the card above, in its own coordinates (it's moved down i peeks and shrunk from its bottom)
        Rect PeekClip(int i) => PeekClipOf(i, H);
        var laidUntil = DateTime.MinValue; // (when the last open/close finishes moving)
        Rect PeekClipOf(int i, Func<int, double> height)
        {
            double h = height(i), scale = 1 - i * 0.06;
            double strip = h + i * StackPeek - (height(i - 1) + (i - 1) * StackPeek);
            double top = Math.Clamp(h - strip / scale, 0, h);
            return new Rect(0, top, 4000, h - top + 1);
        }

        var less = new DockPanel { Height = 0, Opacity = 0, ClipToBounds = true, Margin = new Thickness(6, 0, 0, 0) };
        var gather = ListPill("", Loc.T("notif.less"), false, () => Lay(false));
        gather.Padding = new Thickness(9, 1, 10, 2);
        DockPanel.SetDock(gather, Dock.Right);
        less.Children.Add(gather);
        var lessText = NoticeText($"{shown[0].Title} · {all.Count}", 10.5);
        (lessText.FontWeight, lessText.Foreground) = (FontWeights.SemiBold, White(0x99));
        (lessText.VerticalAlignment, lessText.TextTrimming) = (VerticalAlignment.Center, TextTrimming.CharacterEllipsis);
        less.Children.Add(lessText);
        var wrap = new StackPanel { Margin = new Thickness(0, 1, 0, 3) };
        wrap.Children.Add(less);
        wrap.Children.Add(deck);

        void Lay(bool open, bool animate = true)
        {
            if (open) _noticeOpenStacks.Add(key);
            else _noticeOpenStacks.Remove(key);
            // opening: the cards not built yet, set behind the last one, from where they fan out with the others
            while (open && cards.Count < shown.Count)
            {
                AddCard(shown[cards.Count]);
                var (holder, _, s, m, _, _, _) = cards[^1];
                holder.Opacity = 0;
                m.Y = 2 * StackPeek;
                s.ScaleX = s.ScaleY = 1 - 2 * 0.06;
            }
            var time = TimeSpan.FromMilliseconds(Dur(animate ? 380 : 0));
            laidUntil = DateTime.UtcNow + time;
            IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            void To(Animatable target, DependencyProperty prop, double value) =>
                target.BeginAnimation(prop, new DoubleAnimation(value, time) { EasingFunction = ease });
            // gathered, they're all one line again
            if (!open) foreach (var c in cards) if (_noticeOpenRows.Contains(c.n)) c.setOpen(false, animate);
            foreach (var t in titles) t.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            double top = 0, h = H(0);
            for (int i = 0; i < cards.Count; i++)
            {
                var (card, row, scale, move, tip, _, _) = cards[i];
                int back = Math.Min(i, 2);
                To(move, TranslateTransform.YProperty, open ? top : back * StackPeek);
                top += H(i) + StackGap;
                To(scale, ScaleTransform.ScaleXProperty, open ? 1 : 1 - back * 0.06);
                To(scale, ScaleTransform.ScaleYProperty, open ? 1 : 1 - back * 0.06);
                // closed: the front one a touch darker, the ones behind lighter as they go back, each seen only on the
                // strip under the card above (whole, they'd light the see-through front up)
                var face = (Border)card.Child;
                face.Background = White(open ? (byte)0x10 : i == 0 ? (byte)0x0B : i == 1 ? (byte)0x16 : (byte)0x1C);
                if (open || i is not (1 or 2)) face.Clip = null;
                else if (face.Clip == null)
                {
                    // closing: the cut follows the card as it slides under the one above (cut at once, the strips would float)
                    var peek = PeekClip(i);
                    var clip = new RectangleGeometry(animate ? new Rect(0, 0, peek.Width, peek.Y + peek.Height) : peek);
                    if (animate) clip.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(peek, time) { EasingFunction = ease });
                    face.Clip = clip;
                }
                card.BeginAnimation(OpacityProperty, new DoubleAnimation(open || i <= 2 ? 1 : 0, time) { EasingFunction = ease });
                // closing, the text behind goes first: the cards are see-through, it would show through the front one
                var textTime = open || !animate ? time : TimeSpan.FromMilliseconds(Dur(130));
                row.BeginAnimation(OpacityProperty, new DoubleAnimation(open || i == 0 ? 1 : 0, textTime) { EasingFunction = ease });
                card.IsHitTestVisible = open || i == 0;
                row.ToolTip = open ? tip : null; // closed, a click opens the stack, not the app
            }
            // the island measures the final sizes first, then everything moves from where it is
            double fromDeck = deck.ActualHeight, fromLess = less.ActualHeight;
            double toDeck = open ? top - StackGap : h + Math.Min(cards.Count - 1, 2) * StackPeek;
            double toLess = open ? 24 : 0;
            deck.BeginAnimation(HeightProperty, null);
            less.BeginAnimation(HeightProperty, null);
            deck.Height = toDeck;
            less.Height = toLess;
            if (animate) ResizeSubPage();
            if (animate && fromDeck > 0)
            {
                deck.BeginAnimation(HeightProperty, new DoubleAnimation(fromDeck, toDeck, time) { EasingFunction = ease });
                less.BeginAnimation(HeightProperty, new DoubleAnimation(fromLess, toLess, time) { EasingFunction = ease });
            }
            less.BeginAnimation(OpacityProperty, new DoubleAnimation(open ? 1 : 0, time) { EasingFunction = ease });
            // (gone from the layout once faded, so the open card's line is like the others)
            if (!open) more.Visibility = Visibility.Visible;
            var fadeMore = new DoubleAnimation(open ? 0 : 1, time) { EasingFunction = ease };
            if (open) fadeMore.Completed += (_, _) => { if (IsOpen()) more.Visibility = Visibility.Collapsed; };
            more.BeginAnimation(OpacityProperty, fadeMore);
        }
        // Closing, the heights are measured before the cards have settled (the title back, the line centred again), so
        // they can be a few pixels off: once the cards have their real size, the cut strips and the deck follow it.
        void Refit()
        {
            if (IsOpen() || cards.Count < 2 || cards[0].card.ActualHeight <= 0) return;
            double Actual(int i) => cards[i].card.ActualHeight;
            // (mid-close, they finish with it, at its pace; otherwise a short glide)
            var time = TimeSpan.FromMilliseconds(Math.Max(Dur(140), (laidUntil - DateTime.UtcNow).TotalMilliseconds));
            IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            for (int i = 1; i < Math.Min(cards.Count, 3); i++)
                if (((Border)cards[i].card.Child).Clip is RectangleGeometry clip)
                {
                    var peek = PeekClipOf(i, Actual);
                    if (clip.Rect != peek) clip.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(peek, time) { EasingFunction = ease });
                }
            double deckHeight = Actual(0) + Math.Min(cards.Count - 1, 2) * StackPeek;
            if (Math.Abs(deck.ActualHeight - deckHeight) > 0.5 && deck.ActualHeight > 0)
            {
                deck.Height = deckHeight;
                deck.BeginAnimation(HeightProperty, new DoubleAnimation(deckHeight, time) { EasingFunction = ease });
            }
        }
        foreach (var n in shown.Take(_noticeOpenStacks.Contains(key) ? shown.Count : 3)) AddCard(n);
        // closed, the cards still to come are built one at a time once the page is up, hidden behind the
        // third one: opening then only moves them (all built in the click, a long conversation stuttered)
        bool BuildRest()
        {
            if (IsOpen() || cards.Count >= shown.Count) return false;
            AddCard(shown[cards.Count]);
            var (holder, row, s, m, _, _, _) = cards[^1];
            (holder.Opacity, row.Opacity, holder.IsHitTestVisible) = (0, 0, false);
            m.Y = 2 * StackPeek;
            s.ScaleX = s.ScaleY = 1 - 2 * 0.06;
            return cards.Count < shown.Count;
        }
        wrap.Loaded += (_, _) => { if (cards.Count < shown.Count) NoticeTrickle(BuildRest); };

        // its messages changed: the new ones get a card in front, the ones gone lose theirs, the others' stay
        bool Update(List<Notice> now)
        {
            var old = cleared == null ? now.Where(all.Contains).ToList() : new();
            if (now.Count < 2 || old.Count == 0 || !now.TakeLast(old.Count).SequenceEqual(old) || !all.Where(old.Contains).SequenceEqual(old)) return false;
            (all, shown) = (now, now.Take(NoticeStackMax).ToList());
            for (int i = cards.Count - 1; i >= 0; i--)
            {
                if (shown.Contains(cards[i].n)) continue;
                deck.Children.Remove(cards[i].card);
                titles.Remove(TitleOf(cards[i].row));
                cards.RemoveAt(i);
            }
            // (none of those built is left: the first ones go behind each other, as when it was built)
            int fresh = cards.Count > 0 ? shown.IndexOf(cards[0].n) : 0;
            (more.Parent as Panel)?.Children.Remove(more); // ("+3" goes to the one in front now)
            ((TextBlock)more.Child).Text = "+" + (all.Count - 1);
            for (int i = fresh - 1; i >= 0; i--) AddCard(shown[i], inFront: true);
            while (cards.Count < Math.Min(IsOpen() ? shown.Count : 3, shown.Count)) AddCard(shown[cards.Count]);
            if (more.Parent == null) ((Panel)((Grid)((Border)cards[0].row).Child).Children[2]).Children.Insert(0, more);
            SetEmojiText(lessText, $"{shown[0].Title} · {all.Count}");
            foreach (var c in cards) ((Border)c.card.Child).Clip = null; // (each is cut for its new place)
            Lay(IsOpen(), animate: false);
            if (cards.Count < shown.Count) NoticeTrickle(BuildRest);
            return true;
        }

        relay = () => Lay(true);
        _noticeStackClosers.AddOrUpdate(wrap, new NoticeStackCloser(key, () => Lay(false, animate: false), Update)); // (the bell opens the page with it closed)
        Lay(_noticeOpenStacks.Contains(key), animate: false);
        // back with "Desfazer", the stack closed: it comes back as one, its front card glowing (the ones behind are only edges)
        if (!IsOpen() && all.Any(_noticeRestoring.Contains) && cards[0].card.Child is Border front)
            PlayRestored(deck, front, all[0].Accent, front.Background);

        // closed: pulled down, it fans out (like a click); back up in the same drag, it gathers again
        SwipeToClear(deck, () => new FrameworkElement[] { wrap }, () => ClearNotices(all, Loc.F("notif.cleared.chat", shown[0].Title), null), active: () => !IsOpen(),
            pull: down =>
            {
                if (down == IsOpen()) return false;
                Lay(down);
                return true;
            });
        // closed: a click opens it (before the row's own click, which would open the app)
        deck.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled || _noticeOpenStacks.Contains(key)) return;
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            Lay(true);
        };
        return wrap;
    }

    // ---- by app: fold a group, clear it with its X or by swiping, and the way back

    private const double NoticeUndoSeconds = 5, NoticeSwipeAway = 90;
    // pulling a notification down (or up): how far it must go to open (or close) all of its text, how far back undoes
    // it in the same drag, and the most it stretches
    private const double NoticePullOpen = 24, NoticePullBack = 12, NoticePullStretch = 10;

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, LinearGradientBrush> _swipeMasks = new();

    /// <summary>
    /// Something swiped <paramref name="x"/> away from its place: where it crosses the edge it had (the list's, the
    /// island's), it fades out over the same width as a scrolling list's edges, instead of being cut there.
    /// </summary>
    private void SwipeEdgeFade(FrameworkElement el, double x)
    {
        _swipeMasks.TryGetValue(el, out var mine);
        double w = el.ActualWidth;
        if (Math.Abs(x) < 0.5 || w < 1)
        {
            if (mine != null && el.OpacityMask == mine) el.OpacityMask = null;
            return;
        }
        if (el.OpacityMask != null && el.OpacityMask != mine) return; // (a mask of its own: left alone)
        if (mine == null)
        {
            mine = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0) };
            for (int i = 0; i < 4; i++) mine.GradientStops.Add(new GradientStop());
            _swipeMasks.Add(el, mine);
        }
        // (in its own coordinates, which move with it: the edge it crossed is at w - x going right, at -x going left)
        mine.EndPoint = new Point(w, 0);
        double fade = ScrollPolish.FadeWidth / w, edge = x > 0 ? (w - x) / w : -x / w;
        var (a, b) = x > 0 ? (Colors.Black, Colors.Transparent) : (Colors.Transparent, Colors.Black);
        var at = x > 0 ? new[] { 0, edge - fade, edge, 1 } : new[] { 0, edge, edge + fade, 1 };
        for (int i = 0; i < 4; i++)
        {
            mine.GradientStops[i].Color = i < 2 ? a : b;
            mine.GradientStops[i].Offset = at[i];
        }
        el.OpacityMask = mine;
    }

    /// <summary>Keeps <see cref="SwipeEdgeFade"/> in step every frame while something animates on its own (flying out, coming back); call what it returns to stop.</summary>
    private Action TrackSwipeFade(Func<IEnumerable<(FrameworkElement el, TranslateTransform move)>> parts)
    {
        EventHandler frame = (_, _) =>
        {
            foreach (var (el, move) in parts()) SwipeEdgeFade(el, move.X);
        };
        CompositionTarget.Rendering += frame;
        bool stopped = false;
        return () =>
        {
            if (stopped) return;
            stopped = true;
            CompositionTarget.Rendering -= frame;
            foreach (var (el, move) in parts()) SwipeEdgeFade(el, move.X);
        };
    }

    /// <summary>
    /// The spring of a swipe that throws something away (as on Samsung phones): it gets heavier the further it goes
    /// and, once past the mark where letting go throws it away, jumps a little ahead on a spring (back under the mark,
    /// it jumps back). Each frame it hands where the thing must be drawn; the mouse's own distance decides the throw.
    /// </summary>
    private sealed class SwipeSpring(Action<double> apply, Func<double> speed)
    {
        private const double Kick = 16, Stiffness = 700, Damping = 24, Reach = 150, Weight = 160;
        private double _dx, _kick, _velocity, _target;
        private TimeSpan _last;
        private bool _running;

        /// <summary>Where it's drawn for the mouse <paramref name="dx"/> away: free at first, heavier further out.</summary>
        public static double Rubber(double dx) => Math.Sign(dx) * Reach * (1 - Math.Exp(-Math.Abs(dx) / Weight));

        public double Shown => Rubber(_dx) + _kick;

        public void Move(double dx)
        {
            _dx = dx;
            double far = Math.Abs(dx);
            if (_target == 0 ? far > NoticeSwipeAway : far >= NoticeSwipeAway - 10) _target = Math.Sign(dx) * Kick; // (a little before the mark to go back: no flicker on it)
            else _target = 0;
            if (!_running && _target != _kick)
            {
                _running = true;
                _last = TimeSpan.Zero;
                CompositionTarget.Rendering += Tick;
            }
            apply(Shown);
        }

        /// <summary>Let go (or taken away): it stops springing; whatever moves it next starts from <see cref="Shown"/>.</summary>
        public void Stop()
        {
            if (_running) CompositionTarget.Rendering -= Tick;
            _running = false;
            _dx = _kick = _velocity = _target = 0;
        }

        private void Tick(object? sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (_last == TimeSpan.Zero || now == _last)
            {
                _last = now;
                return;
            }
            double dt = Math.Min((now - _last).TotalSeconds, 1 / 30.0) / Math.Max(0.1, speed());
            _last = now;
            _velocity += (Stiffness * (_target - _kick) - Damping * _velocity) * dt;
            _kick += _velocity * dt;
            if (Math.Abs(_target - _kick) < 0.05 && Math.Abs(_velocity) < 0.5)
            {
                _kick = _target;
                _velocity = 0;
                CompositionTarget.Rendering -= Tick;
                _running = false;
            }
            apply(Shown);
        }
    }

    /// <summary>
    /// A pull, like a phone's, while the button is still held: past the mark down, all of its text opens at once; back
    /// up past it in the same drag, it closes again (and the other way round for an open one). Letting go changes nothing.
    /// </summary>
    private sealed class LivePull(Func<bool, bool> pull)
    {
        private int _done; // +1: this drag opened it; -1: this drag closed it

        public void Reset() => _done = 0;

        public void Update(double dy)
        {
            bool changed = false;
            if (_done == 0)
            {
                if (dy >= NoticePullOpen && pull(true)) (_done, changed) = (1, true);
                else if (dy <= -NoticePullOpen && pull(false)) (_done, changed) = (-1, true);
            }
            else if (_done == 1 && dy < NoticePullBack || _done == -1 && dy > -NoticePullBack)
            {
                changed = pull(_done == -1);
                _done = 0;
            }
            if (changed) SoundService.Play(Sfx.Click);
        }
    }
    private readonly HashSet<string> _noticeFolded = new();
    private List<Notice>? _noticeCleared;
    private string _noticeClearedText = "";
    private DateTime _noticeUndoUntil;
    private System.Windows.Threading.DispatcherTimer? _noticeUndoTimer;

    private bool NoticesPageOpen => _subOpen && _subTitle.Text == Loc.T("notif.title");

    /// <summary>An app's colour (taken from its icon), or null while none is known.</summary>
    private static Color? NoticeAppAccent(List<Notice> items) => items.Select(n => n.Accent).FirstOrDefault(a => a != null);

    /// <summary>The app's line over its notifications: icon, name, how many, the fold arrow and the X that clears them.</summary>
    private Border NoticeGroupHead(List<Notice> items, Border body, int howMany, Action clear)
    {
        string app = items[0].App;
        bool folded = _noticeFolded.Contains(app);
        // the app's icon (a photo on a notification is the sender's, not the app's); its colour only while none is known
        var logo = _notices.IconOf(items[0].AppId) ?? items.FirstOrDefault(n => !n.IsPhoto && n.Avatar != null)?.Avatar;
        var icon = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(logo != null ? 3 : 5), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0),
            Background = logo != null ? new ImageBrush(logo) { Stretch = Stretch.Uniform, Viewbox = DesktopAppIcon.DrawnArea(logo) } : items[0].Accent is Color c ? Br(c) : White(0x30) };
        var name = new TextBlock { Text = app, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = White(0xB8), VerticalAlignment = VerticalAlignment.Center };
        // the app's own light: its icon glows and the count wears its colour (none known: as before)
        var accent = NoticeAppAccent(items);
        if (accent is Color glow)
        {
            Glow(icon, glow);
            if (icon.Effect is DropShadowEffect fx) { fx.BlurRadius = 10; fx.Opacity = 0.6; }
        }
        var count = new Border { CornerRadius = new CornerRadius(7), Background = accent is Color tint ? new SolidColorBrush(Color.FromArgb(0x8C, tint.R, tint.G, tint.B)) : White(0x14),
            Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = howMany.ToString(), FontSize = 9, FontWeight = FontWeights.SemiBold, Foreground = accent != null ? Brushes.White : White(0xAA) } };
        var turn = new RotateTransform(folded ? -90 : 0);
        var chevron = new TextBlock { Text = "▾", FontSize = 11, Foreground = White(0xAA), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = turn };
        // (only while the mouse is on the app's line: three apps aren't three X's in a column)
        var x = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = White(0x0E), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Opacity = 0,
            ToolTip = Loc.F("notif.clear.app", app),
            Child = new TextBlock { Text = Glyph(0xE711), FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 8, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        x.MouseEnter += (_, _) => x.Background = White(0x2A);
        x.MouseLeave += (_, _) => x.Background = White(0x0E);
        x.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            clear();
        };
        var line = new DockPanel();
        DockPanel.SetDock(x, Dock.Right);
        line.Children.Add(x);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(icon);
        left.Children.Add(name);
        left.Children.Add(count);
        left.Children.Add(chevron);
        line.Children.Add(left);
        var head = new Border { Child = line, Padding = new Thickness(6, 3, 4, 3), Margin = new Thickness(0, 6, 0, 2), CornerRadius = new CornerRadius(9), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        head.MouseEnter += (_, _) =>
        {
            head.Background = White(0x0A);
            x.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(Dur(120))));
        };
        head.MouseLeave += (_, _) =>
        {
            head.Background = Brushes.Transparent;
            x.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(Dur(200))));
        };
        head.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            FoldNoticeGroup(app, body, turn);
        };
        return head;
    }

    /// <summary>Folds an app's notifications away under its line, or opens them again; the island follows.</summary>
    private void FoldNoticeGroup(string app, Border body, RotateTransform turn)
    {
        bool fold = !_noticeFolded.Remove(app);
        if (fold) _noticeFolded.Add(app);
        var time = TimeSpan.FromMilliseconds(Dur(280));
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(fold ? -90 : 0, time) { EasingFunction = ease });
        double from = body.ActualHeight;
        body.Child.Measure(new Size(440, double.PositiveInfinity));
        double full = body.Child.DesiredSize.Height;
        // the island measures the final height first (the animation then starts from where it is), so both move together
        body.BeginAnimation(HeightProperty, null);
        body.Height = fold ? 0 : full;
        ResizeSubPage();
        var grow = new DoubleAnimation(from, fold ? 0 : full, time) { EasingFunction = ease };
        if (!fold) grow.Completed += (_, _) => { if (!_noticeFolded.Contains(app)) { body.BeginAnimation(HeightProperty, null); body.Height = double.NaN; } };
        body.BeginAnimation(HeightProperty, grow);
    }

    /// <summary>
    /// Clears these notifications: their lines slide away one after the other (unless a swipe already took them), then
    /// "Desfazer" stays for a few seconds: at the top, or (<paramref name="here"/>: one, or a conversation, swiped away) as a thin line where
    /// it was, so the list stays as you were looking at it. A new clear makes the one before final.
    /// </summary>
    private async void ClearNotices(List<Notice> gone, string text, List<FrameworkElement>? slide, bool here = false)
    {
        _noticeClearedHere = here ? gone[0] : null; // (a conversation: its newest one holds its place)
        foreach (var s in slide ?? new List<FrameworkElement>()) _noticeGone.AddOrUpdate(s, true);
        if (slide is { Count: > 0 })
        {
            double stagger = Dur(40), fade = Dur(200);
            for (int i = 0; i < slide.Count; i++) SlideRowAway(slide[i], TimeSpan.FromMilliseconds(i * stagger), TimeSpan.FromMilliseconds(fade));
            await Task.Delay((int)((slide.Count - 1) * stagger + fade));
        }
        _noticeCleared = gone;
        _noticeClearedText = text;
        _noticeUndoUntil = DateTime.UtcNow.AddSeconds(NoticeUndoSeconds);
        _noticeUndoTimer?.Stop();
        _noticeUndoTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(NoticeUndoSeconds) };
        _noticeUndoTimer.Tick += (_, _) => EndNoticeUndo();
        _noticeUndoTimer.Start();
        _notices.Remove(gone); // (the page is drawn again, with the undo line on top)
    }

    private void EndNoticeUndo()
    {
        _noticeUndoTimer?.Stop();
        if (_noticeCleared == null) return;
        _noticeCleared = null;
        _noticeClearedHere = null;
        RefreshNoticesPage();
    }

    /// <summary>The notification just swiped away (a conversation's newest) whose "Desfazer" shows where it was (null: at the top, or none).</summary>
    private Notice? _noticeClearedHere;

    /// <summary>Puts back what was just cleared (from either "Desfazer").</summary>
    private void UndoNoticeClear()
    {
        var back = _noticeCleared;
        _noticeCleared = null;
        _noticeClearedHere = null;
        _noticeUndoTimer?.Stop();
        if (back == null) return;
        // the page is drawn again at once: the lines of the ones coming back are built in it knowing so (NoticeRow)
        _noticeRestoring = back.ToHashSet();
        _notices.Restore(back);
        _noticeRestoring.Clear();
    }

    /// <summary>Coming back with "Desfazer" (only while the page is drawn again): what shows them plays <see cref="PlayRestored"/>.</summary>
    private HashSet<Notice> _noticeRestoring = new();

    /// <summary>
    /// Back with "Desfazer": <paramref name="slide"/> slides in from the side it was swiped to, with a little spring, and
    /// <paramref name="glowOn"/> glows a moment in the app's colour before settling on <paramref name="rest"/>, so it's
    /// clear which one came back. A notification's own line, or a closed stack as one (its front card glows: the ones
    /// behind are only their edges).
    /// </summary>
    private void PlayRestored(FrameworkElement slide, Border glowOn, Color? accent, Brush? rest)
    {
        slide.Loaded += Once;
        void Once(object? sender, RoutedEventArgs e)
        {
            slide.Loaded -= Once;
            if (slide.RenderTransform is not TranslateTransform move) slide.RenderTransform = move = new TranslateTransform();
            var time = TimeSpan.FromMilliseconds(Dur(460));
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(40, 0, time) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 } });
            slide.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(240))));
            var c = accent ?? Colors.White;
            var glow = new SolidColorBrush(Color.FromArgb(0x40, c.R, c.G, c.B));
            var fade = new ColorAnimation { Duration = TimeSpan.FromMilliseconds(Dur(1300)), BeginTime = TimeSpan.FromMilliseconds(Dur(350)),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
            if (glowOn.Child is Grid content)
            {
                // a notification's line: the glow is a layer of its own behind its content. The mouse is right where it
                // comes back ("Desfazer" was there), and the line's hover shade takes its background: the glow was lost
                var layer = new Border { Background = glow, CornerRadius = glowOn.CornerRadius, IsHitTestVisible = false,
                    Margin = new Thickness(-glowOn.Padding.Left, -glowOn.Padding.Top, -glowOn.Padding.Right, -glowOn.Padding.Bottom) };
                Grid.SetRowSpan(layer, Math.Max(1, content.RowDefinitions.Count));
                Grid.SetColumnSpan(layer, Math.Max(1, content.ColumnDefinitions.Count));
                content.Children.Insert(0, layer);
                fade.To = Color.FromArgb(0, c.R, c.G, c.B);
                fade.Completed += (_, _) => content.Children.Remove(layer);
            }
            else
            {
                // a closed stack's front card: its own shade is what it settles on (nothing else changes it meanwhile)
                glowOn.Background = glow;
                fade.To = (rest as SolidColorBrush)?.Color ?? Color.FromArgb(0, c.R, c.G, c.B);
                fade.Completed += (_, _) => { if (glowOn.Background == glow) glowOn.Background = rest; };
            }
            glow.BeginAnimation(SolidColorBrush.ColorProperty, fade);
        }
    }

    /// <summary>"Notificação limpa · Desfazer" where <paramref name="n"/> was, a thin bar running out under it.</summary>
    private FrameworkElement NoticeUndoHere(Notice n)
    {
        var grid = new Grid { Height = 34, Margin = new Thickness(0, 0, 0, 2), Name = "undoHere" };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var back = new Border { CornerRadius = new CornerRadius(12), Background = White(0x0A), ClipToBounds = true };
        Grid.SetColumnSpan(back, 2);
        var scale = new ScaleTransform(1, 1);
        back.Child = new Border { Height = 2, CornerRadius = new CornerRadius(1), Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Bottom,
            Background = White(0x55), RenderTransform = scale };
        double secondsLeft = Math.Clamp((_noticeUndoUntil - DateTime.UtcNow).TotalSeconds, 0, NoticeUndoSeconds);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(secondsLeft / NoticeUndoSeconds, 0, TimeSpan.FromSeconds(secondsLeft)));
        grid.Children.Add(back);
        grid.Children.Add(new TextBlock { Text = _noticeClearedText, FontSize = 11.5, Foreground = White(0xBB), Margin = new Thickness(12, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var undo = ListPill("", Loc.T("dl.undo"), false, UndoNoticeClear);
        undo.Margin = new Thickness(0, 0, 5, 0);
        Grid.SetColumn(undo, 1);
        grid.Children.Add(undo);
        // (its notification's own key, or its conversation's: back with "Desfazer", the line grows into it)
        grid.Tag = new GlideKey(_noticeCleared is { Count: > 1 } ? "stack:" + n.App + "|" + n.Title : n);
        return grid;
    }

    /// <summary>"Notificações do WhatsApp limpas", a bar running out, and the way back (like the downloads').</summary>
    private FrameworkElement NoticeUndoRow()
    {
        var grid = new Grid { Height = 30, Margin = new Thickness(4, 0, 0, 2) }; // (as tall as the top line it stands in for)
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = _noticeClearedText, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
        var scale = new ScaleTransform(1, 1);
        left.Children.Add(new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 4, 14, 0), Background = White(0xCC), RenderTransform = scale });
        // from where it really is: the page is drawn again whenever something arrives
        double secondsLeft = Math.Clamp((_noticeUndoUntil - DateTime.UtcNow).TotalSeconds, 0, NoticeUndoSeconds);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(secondsLeft / NoticeUndoSeconds, 0, TimeSpan.FromSeconds(secondsLeft)));
        grid.Children.Add(left);
        var undo = ListPill("", Loc.T("dl.undo"), false, UndoNoticeClear);
        Grid.SetColumn(undo, 1);
        grid.Children.Add(undo);
        return grid;
    }

    /// <summary>
    /// Drag <paramref name="handle"/> sideways: <paramref name="parts"/> follow it, fading; let go far enough and they fly
    /// out and <paramref name="clear"/> runs, otherwise they spring back. A press that didn't move stays a click.
    /// With <paramref name="pull"/>, dragging it down (or up) instead stretches it a little and, while held, opens or
    /// closes all of its text as it passes the mark (<see cref="LivePull"/>); the first few pixels decide which way the drag goes. <paramref name="follow"/> has the first say over a vertical drag.
    /// </summary>
    private void SwipeToClear(FrameworkElement handle, Func<IEnumerable<FrameworkElement>> parts, Action clear, Func<bool>? active = null, Func<bool, bool>? pull = null, NoticeFollow? follow = null)
    {
        var live = pull == null ? null : new LivePull(pull);
        Point? start = null;
        bool swiping = false, pulling = false;
        double dx = 0, dy = 0;
        void Stretch(double y)
        {
            var t = Shift(handle);
            t.BeginAnimation(TranslateTransform.YProperty, null);
            t.Y = Math.Sign(y) * Math.Min(Math.Abs(y) * 0.35, NoticePullStretch); // (a little, with resistance)
        }
        void Unstretch() => Shift(handle).BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, TimeSpan.FromMilliseconds(Dur(280))) { EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } });

        TranslateTransform Shift(FrameworkElement p)
        {
            if (p.RenderTransform is not TranslateTransform t) p.RenderTransform = t = new TranslateTransform();
            return t;
        }
        void Show(double x)
        {
            foreach (var p in parts())
            {
                var t = Shift(p);
                t.BeginAnimation(TranslateTransform.XProperty, null);
                t.X = x;
                p.BeginAnimation(OpacityProperty, null);
                p.Opacity = 1 - Math.Min(0.75, Math.Abs(x) / 180);
                SwipeEdgeFade(p, x);
            }
        }
        var spring = new SwipeSpring(Show, () => S.SpeedFactor);
        void Settle(bool away)
        {
            spring.Stop();
            // out from where it is, speeding up; or back, bouncing a little past its place
            var time = TimeSpan.FromMilliseconds(Dur(away ? 170 : 420));
            double to = away ? Math.Sign(dx) * 460 : 0;
            bool first = true;
            var stopFade = TrackSwipeFade(() => parts().Select(p => (p, Shift(p))));
            foreach (var p in parts())
            {
                var move = new DoubleAnimation(to, time) { EasingFunction = away ? new CubicEase { EasingMode = EasingMode.EaseIn } : new BackEase { Amplitude = 0.6, EasingMode = EasingMode.EaseOut } };
                if (first) move.Completed += (_, _) => stopFade();
                if (away && first) move.Completed += (_, _) => clear();
                if (away) _noticeGone.AddOrUpdate(p, true);
                first = false;
                Shift(p).BeginAnimation(TranslateTransform.XProperty, move);
                p.BeginAnimation(OpacityProperty, new DoubleAnimation(away ? 0 : 1, time));
            }
        }

        handle.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (active?.Invoke() == false)
            {
                start = null; // (a stack: open, each card swipes alone; closed, the whole stack)
                return;
            }
            start = e.GetPosition(this);
            swiping = pulling = false;
            dx = dy = 0;
            live?.Reset();
        };
        handle.MouseMove += (_, e) =>
        {
            if (start is not Point s || e.LeftButton != MouseButtonState.Pressed) return;
            var at = e.GetPosition(this);
            dx = at.X - s.X;
            dy = at.Y - s.Y;
            if (!swiping && !pulling)
            {
                // a click, not a drag; then whichever way it went further decides
                if (pull != null && Math.Abs(dy) >= 8 && Math.Abs(dy) > Math.Abs(dx)) pulling = true;
                else if (Math.Abs(dx) >= 8) swiping = true;
                else return;
                handle.CaptureMouse();
            }
            if (pulling)
            {
                if (follow?.Move(dy) == true) return;
                Stretch(dy);
                live!.Update(dy);
            }
            else spring.Move(dx); // (heavier further out, and the jump past the mark)
        };
        handle.PreviewMouseLeftButtonUp += (_, e) =>
        {
            start = null;
            if (!swiping && !pulling) return;
            e.Handled = true; // not a click: nothing opens
            if (pulling)
            {
                pulling = false;
                handle.ReleaseMouseCapture();
                follow?.LetGo();
                Unstretch(); // (opened or closed already, while it was pulled)
                return;
            }
            swiping = false;
            handle.ReleaseMouseCapture();
            bool away = Math.Abs(dx) > NoticeSwipeAway;
            if (away) SoundService.Play(Sfx.Click);
            Settle(away);
        };
        handle.LostMouseCapture += (_, _) =>
        {
            if (pulling)
            {
                pulling = false;
                start = null;
                follow?.LetGo();
                Unstretch();
                return;
            }
            if (!swiping) return;
            swiping = false;
            start = null;
            Settle(false);
        };
    }

    /// <summary>
    /// Opens a notification's app. Notchy's window never takes the focus, and Windows won't let a background program
    /// bring another app to the front (Discord would get the request but stay hidden in the tray); so Notchy takes the
    /// focus for a moment and lets the app come forward.
    /// </summary>
    private const double LeftForAppMs = 1200;

    private async void OpenNoticeApp(Notice n)
    {
#if DEBUG
        _noticeOpenedForTest = n;
#endif
        string appId = n.AppId;
        if (appId.Length == 0) return;
        if (appId == CalendarAppId)
        {
            OpenCalendar(DateTime.Today);
            return;
        }
        if (_hwnd != IntPtr.Zero)
        {
            Native.SetActivatable(_hwnd, true);
            Native.FocusWindow(_hwnd);
        }
        Native.AllowSetForegroundWindow(-1); // ASFW_ANY: whoever opens next may come to the front
        // it closes once and stays closed: the mouse still on the shrinking island (or the app taking the front a
        // moment later) isn't a reason to open it again
        _hoverTimer.Stop();
        _hoverRequested = false;
        _ignoreHoverUntil = DateTime.UtcNow.AddMilliseconds(LeftForAppMs);
        _ignoreHoverTillLeave = true;
        // like a click on Windows' own pop-up: the app's activator goes to that chat; otherwise just the app
        Collapse();
        // (tray programs have nothing Windows can open: the search below brings their window, if they have one)
        if (!appId.StartsWith(NotificationService.TrayAppPrefix, StringComparison.Ordinal) && !await NotificationOpener.OpenAsync(n)) NotificationService.OpenApp(appId);
        // apps living in the tray (Discord…) show their window but may stay behind: find it and bring it forward
        string app = _notices.History.FirstOrDefault(n => n.AppId == appId)?.App ?? "";
        int tries = 0;
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        t.Tick += (_, _) =>
        {
            tries++;
            IntPtr w = app.Length > 0 ? Native.FindAppWindow(app) : IntPtr.Zero;
            if (w != IntPtr.Zero) Native.FocusWindow(w);
            if (w != IntPtr.Zero && Native.IsForeground(w) || tries > 16)
            {
                t.Stop();
                if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, false);
            }
        };
        t.Start();
    }

    private readonly HashSet<Notice> _noticeOpenRows = new();
    /// <summary>Each notification row's pull (down: open all of its text; up: close it), for its drag.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Border, Func<bool, bool>> _noticeRowPull = new();
    private Func<bool, bool>? RowPull(Border row) => _noticeRowPull.TryGetValue(row, out var pull) ? pull : null;
    private const double NoticeTextSwapMs = 110; // (closing: how long the extra lines take to fade out)

    private Border NoticeRow(Notice n) => NoticeRow(n, out _);

    /// <summary>"Copiar", which says "Copiado" for a moment.</summary>
    private Border NoticeCopyPill(string text)
    {
        Border copy = null!;
        copy = ListPill(Glyph(0xE8C8), Loc.T("chat.copy"), false, async () =>
        {
            try { Clipboard.SetText(text); } catch { return; }
            var label = (TextBlock)((StackPanel)copy.Child).Children[1];
            label.Text = Loc.T("chat.copied");
            await Task.Delay(1500);
            label.Text = Loc.T("chat.copy");
        });
        return copy;
    }

    /// <summary>"agora", "10:42" today, "ontem 18:20", "seg. 09:10" this week, "28/11 09:10" before that: a time alone never means another day.</summary>
    private static string NoticeWhen(DateTime t)
    {
        if ((DateTime.Now - t).TotalMinutes < 1) return Loc.T("notif.now");
        int daysAgo = (DateTime.Today - t.Date).Days;
        string clock = FormatClock(t);
        return daysAgo switch
        {
            <= 0 => clock,
            1 => Loc.T("clip.yesterday") + " " + clock,
            < 7 => t.ToString("ddd", Loc.Culture).TrimEnd('.') + " " + clock,
            _ => t.ToString("d/M", Loc.Culture) + " " + clock,
        };
    }

    /// <summary>
    /// One notification in a list: a click opens its app. When its text doesn't fit, a "▾" shows by the time and the
    /// click opens it right there instead (all of the text, and "Abrir o …" / "Copiar" under it); another click closes it.
    /// <paramref name="resized"/> hears when it opens or closes (a stack moves the cards under it).
    /// </summary>
    private Border NoticeRow(Notice n, out Action<bool, bool> setOpen, FrameworkElement? badge = null, Action? resized = null)
    {
        var avatar = n.CalendarType is CalType calType ? CalNoticeIcon(calType)
            : new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(n.IsPhoto ? 15 : 8),
                Background = n.Avatar != null ? new ImageBrush(n.Avatar) { Stretch = Stretch.UniformToFill } : White(0x14) };
        // everything hangs from the top (centred on the one-line row by Pin): opening, nothing moves, the row just grows under it
        avatar.VerticalAlignment = VerticalAlignment.Top;
        var texts = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        var title = NoticeText(n.Title, 12);
        (title.FontWeight, title.Foreground, title.TextTrimming) = (FontWeights.SemiBold, Brushes.White, TextTrimming.CharacterEllipsis);
        var ink = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255));
        var body = NoticeText(n.Body, 11);
        (body.Foreground, body.TextTrimming) = (ink, TextTrimming.CharacterEllipsis);
        texts.Children.Add(title);
        if (n.Body.Length > 0) texts.Children.Add(body);
        var when = new TextBlock { Text = NoticeWhen(n.Time), FontSize = 10, Foreground = White(0x66),
            VerticalAlignment = VerticalAlignment.Center, Tag = new NoticeWhenStamp(n.Time) };
        var turn = new RotateTransform();
        var chevron = new TextBlock { Text = "▾", FontSize = 10, Foreground = White(0xCC), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = turn };
        // the "▾" is a button of its own: it opens all of the text; anywhere else on the row opens the app
        var more = new Border { Width = 22, Height = 18, CornerRadius = new CornerRadius(9), Background = White(0x12), Child = chevron, Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -2, 6, 0), Visibility = Visibility.Collapsed };
        more.MouseEnter += (_, _) => more.Background = White(0x30);
        more.MouseLeave += (_, _) => more.Background = White(0x12);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // (both rows Auto: while the row is shorter than its content, the content is cut at the bottom, not squeezed)
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(texts, 1);
        // on the time's line, before it: the time stays where the other rows have theirs
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        if (badge != null)
        {
            badge.VerticalAlignment = VerticalAlignment.Center;
            badge.Margin = new Thickness(0, 0, 6, 0);
            right.Children.Add(badge);
        }
        if (NoticeCode.Find(n.Title, n.Body) is { } code)
        {
            var copyCode = NoticeCodeButton(code);
            copyCode.Margin = new Thickness(0, 0, 6, 0);
            right.Children.Add(copyCode);
        }
        right.Children.Add(more);
        right.Children.Add(when);
        Grid.SetColumn(right, 2);
        // opened: what to do with it, under the text
        var acts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(40, 8, 0, 2), Visibility = Visibility.Collapsed };
        acts.Children.Add(ListPill(Glyph(0xE8A7), Loc.F("notif.open", n.App), false, () => OpenNoticeApp(n)));
        var copy = NoticeCopyPill(n.Body.Length > 0 ? n.Title + Environment.NewLine + n.Body : n.Title);
        copy.Margin = new Thickness(6, 0, 0, 0);
        acts.Children.Add(copy);
        Grid.SetRow(acts, 1);
        Grid.SetColumnSpan(acts, 3);
        grid.Children.Add(avatar);
        grid.Children.Add(texts);
        grid.Children.Add(right);
        grid.Children.Add(acts);
        var row = new Border { Child = grid, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(12),
            Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = Loc.F("notif.open", n.App), ClipToBounds = true };
        bool IsOpen() => _noticeOpenRows.Contains(n);
        SoftHover(row, when: () => !IsOpen());

        bool Wrapped() => title.TextWrapping == TextWrapping.Wrap;
        // one line (cut with "…") or all of the text with what to do with it
        void Look(bool open)
        {
            foreach (var tb in new[] { title, body })
            {
                tb.TextWrapping = open ? TextWrapping.Wrap : TextWrapping.NoWrap;
                tb.TextTrimming = open ? TextTrimming.None : TextTrimming.CharacterEllipsis;
                FitEmojiText(tb); // (with emojis: all of it opened, cut with "…" closed)
            }
            acts.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        }
        // one line: avatar, text and time centred on each other (as tops, so opening moves none of them)
        void Pin()
        {
            if (Wrapped()) return;
            var parts = new FrameworkElement[] { avatar, texts, right };
            double h = parts.Max(p => p.ActualHeight);
            foreach (var p in parts)
            {
                var m = p.Margin;
                double top = Math.Round((h - p.ActualHeight) / 2);
                if (m.Top != top) p.Margin = new Thickness(m.Left, top, m.Right, m.Bottom);
            }
        }

        void SetOpen(bool open, bool animate)
        {
            if (open) _noticeOpenRows.Add(n);
            else _noticeOpenRows.Remove(n);
            if (open) more.Visibility = Visibility.Visible;
            more.ToolTip = Loc.T(open ? "notif.less" : "notif.more");
            row.Background = open ? White(0x0E) : row.IsMouseOver ? White(0x0E) : Brushes.Transparent;
            var time = TimeSpan.FromMilliseconds(Dur(animate ? 360 : 0));
            IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(open ? 180 : 0, time) { EasingFunction = ease });
            ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(open ? (byte)0xD0 : (byte)0x99, 255, 255, 255), time));
            // the buttons: in once there's room for them, out first
            acts.BeginAnimation(OpacityProperty, open
                ? new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(animate ? 220 : 0))) { BeginTime = TimeSpan.FromMilliseconds(Dur(animate ? 140 : 0)) }
                : new DoubleAnimation(0, TimeSpan.FromMilliseconds(Dur(animate ? 120 : 0))));
            double from = row.ActualHeight;
            // what was wrapped onto more lines: the part of the text that changes when it closes (the title often doesn't)
            var changing = new List<TextBlock> { body };
            if (title.ActualHeight > title.FontSize * 1.8) changing.Add(title);
            foreach (var tb in new[] { title, body }) { tb.BeginAnimation(OpacityProperty, null); tb.Opacity = 1; }
            row.BeginAnimation(HeightProperty, null);
            row.Height = double.NaN;
            Look(open);
            if (!animate || from <= 0) return;
            // its real height in the list (with whatever scrollbar that brings), then from where it was to there
            // (and as tall as it wants: in a stack the deck still has its old height and would hold it back)
            row.UpdateLayout();
            grid.Measure(new Size(grid.ActualWidth, double.PositiveInfinity));
            double to = Math.Max(row.ActualHeight, grid.DesiredSize.Height + row.Padding.Top + row.Padding.Bottom);
            if (!open)
            {
                // closing, the text goes with it: the extra lines fade out as it starts to fold, then the one line
                // (with its "…") fades in while it finishes
                Look(true);
                var fadeOut = TimeSpan.FromMilliseconds(Dur(NoticeTextSwapMs));
                var gone = new DoubleAnimation(0, fadeOut) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
                gone.Completed += (_, _) =>
                {
                    if (IsOpen()) return;
                    Look(false);
                    foreach (var tb in changing)
                        tb.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time - fadeOut) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
                };
                changing[0].BeginAnimation(OpacityProperty, gone);
                foreach (var tb in changing.Skip(1)) tb.BeginAnimation(OpacityProperty, new DoubleAnimation(0, fadeOut) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });
            }
            row.Height = to;
            ResizeSubPage();
            var grow = new DoubleAnimation(from, to, time) { EasingFunction = ease };
            grow.Completed += (_, _) =>
            {
                if (IsOpen() != open) return;
                if (!open && Wrapped()) Look(false);
                row.BeginAnimation(HeightProperty, null);
                row.Height = double.NaN;
            };
            row.BeginAnimation(HeightProperty, grow);
        }
        setOpen = SetOpen;
        // pulled down: all of its text, like its "▾" (only where some is cut); pulled up: back to one line
        _noticeRowPull.AddOrUpdate(row, down =>
        {
            if (down == IsOpen() || down && more.Visibility != Visibility.Visible) return false;
            SetOpen(down, true);
            resized?.Invoke();
            return true;
        });
        if (IsOpen()) SetOpen(true, false);
        // the "▾" only where the text doesn't fit (checked again when the width changes)
        right.SizeChanged += (_, _) => Pin();
        int moreTurns = 0;
        texts.SizeChanged += (_, _) =>
        {
            Pin();
            // every row's after the layout, all at once: one at a time, each "▾" made a layout of its own (the bell froze)
            AfterLayoutInOneGo(() =>
            {
                if (IsOpen() || Wrapped()) return;
                bool cut = Trimmed(title) || n.Body.Length > 0 && Trimmed(body);
                var shown = cut ? Visibility.Visible : Visibility.Collapsed;
                // (a brake: should showing it ever undo the reason for it, it stops after a few turns, not freezing the app)
                if (more.Visibility != shown && moreTurns++ < 6) more.Visibility = shown;
                more.ToolTip = cut ? Loc.T("notif.more") : null;
            });
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            // the "▾" opens or closes all of the text; anywhere else, the app
            bool onMore = false;
            for (var d = e.OriginalSource as DependencyObject; d != null && d != row; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d == more) { onMore = true; break; }
            if (!onMore || more.Visibility != Visibility.Visible)
            {
                OpenNoticeApp(n);
                return;
            }
            SetOpen(!IsOpen(), true);
            resized?.Invoke();
        };
        return row;
    }

}
