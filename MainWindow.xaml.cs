using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Notchy;

public partial class MainWindow : Window
{
    private enum IslandState { None, Idle, Compact, Volume, Expanded }
    private enum Tab { Home, Claude, Music, Chat, Focus, Clock, Shelf, Clip, Notes, Downloads, News }
    private enum CompactMode { None, Music, MusicPaused, Claude, ClaudeDone, ClaudeAttention, Focus, FocusDone, Battery, BatteryLow, Update, Transfer, TransferDone, TransferFailed, WhatsNew, Timer, TimerRing, Buds, BudsLow, BudsOff, Notice, CalNotice, QuickNote }

    private static readonly Color ClaudeColor = Color.FromRgb(0xE8, 0x82, 0x5F);
    private static readonly Color FocusColor = Color.FromRgb(0xB7, 0x9C, 0xFF);

    private readonly MediaService _media;
    private readonly ClaudeService _claude;
    private readonly FocusTimer _focus = new();
    private readonly LyricsService _lyrics = new();
    private readonly AudioService _audio = new();
    private readonly DispatcherTimer _hoverTimer;
    private readonly ScaleTransform _blink = new(1, 1);
    private readonly ContextMenu _menu;
    private readonly Random _rand = new();

    private static AppSettings S => AppSettings.Current;

    private IntPtr _hwnd;
    private IslandState _state = IslandState.None;
    private Tab _tab = Tab.Home;
    private Tab? _userTab;          // last tab YOU picked (nav, home cards)
    private bool _shelfUnseen;      // a file was just dropped on the shelf: the next open shows it once
    private bool _podOpenRequest;   // opened by clicking the Claude pod: show Claude this time only
    private CompactMode _compactMode = CompactMode.None;
    private bool _hoverRequested, _hoverActive, _clickOpened, _hiddenForFullscreen;
    private double _topHidden = 30;
    private DateTime _volumeOsdUntil = DateTime.MinValue;
    private float _lastVol = -1;
    private bool _lastMute;
    private int _tick;
    private Color _musicAccent = ColorUtil.Fallback;

    // transient compact messages
    private CompactMode _transient = CompactMode.None;
    private DateTime _transientUntil;
    private string _transientText = "", _transientRight = "";

    // lyrics
    private List<LyricLine>? _lines;
    private int _lineIdx = int.MinValue;
    private bool _lyricsLoading;
    private string _trackKey = "";
    /// <summary>A new song shows its name on the compact island until then (unless a lyric line starts first).</summary>
    private DateTime _titleUntil;
    private bool _titleWindowShown;
    private const double TitleSeconds = 5;
    private CancellationTokenSource? _lyricsCts;
    private string _compactShown = "\0";
    private string _lyricShown = "\0";
    private string _musicCompactText = "";
    private string _musicTitleText = ""; // "title — artist": shown instead of the eyes while a bubble has eyes

    private readonly Dictionary<Tab, (Button button, TextBlock label)> _nav = new();
    private readonly Dictionary<Tab, FrameworkElement> _navContent = new(); // icon + name (glows when selected)
    private readonly Border[] _stepFills = new Border[4];
    private readonly TextBlock[] _stepLabels = new TextBlock[4];

    public MainWindow()
    {
        InitializeComponent();
        // (every picture on the island shrinks smoothly: icons and covers are read big, and WPF's default shrinks them jagged)
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

        _media = new MediaService(Dispatcher);
        _media.MediaChanged += OnMediaChanged;
        _media.PlaybackChanged += OnPlaybackChanged;

        _claude = new ClaudeService(Dispatcher);
        _claude.Changed += OnClaudeChanged;
        _claude.TaskDone += OnClaudeDone;
        _claude.AttentionNeeded += OnClaudeAttention;

        _focus.Finished += OnFocusFinished;

        EyeL.RenderTransform = EyeR.RenderTransform = EyeL2.RenderTransform = EyeR2.RenderTransform = _blink;
        StartBlinking();
        StartSpinners();

        ProgressSlider.ValueChanging += v => ElapsedText.Text = Format(TimeSpan.FromTicks((long)(_media.Duration.Ticks * v)));
        ProgressSlider.ValueCommitted += async v => await _media.SeekAsync(TimeSpan.FromTicks((long)(_media.Duration.Ticks * v)));
        ProgressSlider.HoverLabel = v => Format(TimeSpan.FromTicks((long)(_media.Duration.Ticks * v)));
        VolumeSlider.HoverLabel = v => $"{Math.Round(v * 100)}%";
        VolumeSlider.ValueChanging += SetMusicVolume;
        VolumeSlider.ValueCommitted += SetMusicVolume;

        Island.SizeChanged += (_, _) => { UpdateIslandShape(); UpdatePodPosition(); };
        InitFileSelect();
        InitShelfActions();
        InitAlarmHint();
        InitExtras();
        InitChat();
        InitSpotify();
        InitFace();
        InitAudioOut();
        InitUpdates();
        InitHomeCards();
        InitCardGlow();
        InitCardTilt();
        InitArtTilt();
        InitTransfers();
        InitClaudeFace();
        InitShelfFace();
        InitCapture();
        InitPlaceDrag();
        InitWhatsNew();
        InitFocusTab();
        InitClockTab();
        InitClockRing();
        InitVolumeIsland();
        InitSubPages();
        InitBuds();
        InitWeather();
        InitNotices();
        InitCalendar();
        InitClipboard();
        InitNotes();
        InitQuickNote();
        UpdateOutputIcon();
        _menu = BuildMenu();
        BuildNav();
        BuildSteps();

        _hoverTimer = new DispatcherTimer();
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (Mouse.Captured is System.Windows.Controls.Primitives.Thumb { TemplatedParent: System.Windows.Controls.Primitives.ScrollBar }) { _hoverTimer.Start(); return; } // (a list's bar being dragged: stay open until it's let go)
            // The ••• menu grabs the mouse, which looks like "left the island". Ignore that while it's
            // open; when it closes, menu.Closed checks where the cursor really is.
            if (_menu.IsOpen || _devicesMenuOpen?.IsOpen == true || _outMenuOpen?.IsOpen == true) return;
            // a shelf file on its way to the Notas icon, and the notes it opens: the drag hides the mouse from the island, which would close
            if (!_hoverRequested && (ShelfDragging || _shelfMenu != null) && CursorOverIsland())
            {
                _hoverTimer.Interval = TimeSpan.FromMilliseconds(120);
                _hoverTimer.Start();
                return;
            }
            if (!_hoverRequested && CursorInKeepOpenArea())
            {
                // a tab switch made the island smaller under a still mouse: wait until it really moves away
                _hoverTimer.Interval = TimeSpan.FromMilliseconds(120);
                _hoverTimer.Start();
                return;
            }
            bool dragging = ProgressSlider.IsDragging || VolumeSlider.IsDragging;
            if (S.Open == OpenMode.Hover) _hoverActive = _hoverRequested || dragging;
            if (!_hoverRequested && !dragging) _clickOpened = false;
            UpdateState();
        };

        AppSettings.Changed += ApplySettings;

        ApplySettings();
        OnMediaChanged();
        OnPlaybackChanged();
        OnClaudeChanged();
        SelectTab(Tab.Home, animate: false);

        Loaded += async (_, _) =>
        {
#if DEBUG
            if (!Environment.GetCommandLineArgs().Contains("--snapshot")) WatchSlowJobs();
#endif
            PositionWindow();
            if (S.IntroAnimation) PlayIntro();
            else UpdateState();
            StartFrameLoop();
            _claude.Start();
            if (AppSettings.WasFirstRun) _ = OpenSetupAfterIntroAsync();
            // (not under the other snapshot tests: they point the notes at test folders after this would have opened a real one)
            if (!Environment.GetCommandLineArgs().Contains("--snapshot") || Environment.GetEnvironmentVariable("NOTCHY_NOTESPERFTEST") == "1")
                _notesWarm = WarmNotesAsync();
            try
            {
                await _media.InitAsync();
            }
            catch (Exception ex)
            {
                App.Log(ex);
            }
        };

        // the screen changed (resolution, scale, a driver update blinking it): placed again now and as it settles; and
        // every 2 s a look that it's still where it should be (whatever moved it)
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            PositionWindow();
            foreach (int ms in new[] { 400, 1500, 4000 })
            {
                var again = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                again.Tick += (_, _) => { again.Stop(); PositionWindow(); };
                again.Start();
            }
        });
        var keepPlaced = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        keepPlaced.Tick += (_, _) =>
        {
            var (left, top) = WindowPlace();
            if (Math.Abs(Left - left) > 0.5 || Math.Abs(Top - top) > 0.5 || Math.Abs(Height - WindowTall) > 0.5) PositionWindow(); // (also a new size)
        };
        keepPlaced.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.MakeOverlayWindow(_hwnd);
#if DEBUG
        if (Environment.GetEnvironmentVariable("NOTCHY_RENDER") == "cpu") SetCpuRender(true);
#endif
    }

#if DEBUG
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    /// <summary>Snapshot tests: a key as if typed (wherever the keyboard is).</summary>
    private static void LensKey(byte vk, bool up) => keybd_event(vk, 0, up ? 2u : 0u, UIntPtr.Zero);
#endif

    private void PositionWindow()
    {
        // on a side the island stands centred in the window, open as tall as its column of tabs (with Notas, too tall for
        // 540): room for a notification's bubble under it, and the same over it
        if (Math.Abs(Height - WindowTall) > 0.5) Height = WindowTall;
        var (left, top) = WindowPlace();
        Left = left;
        Top = top;
    }

    private double WindowTall => OnSide ? Math.Max(540, Math.Ceiling((RailMinHeight + 2 * (PillGap + PillHeight + 16)) * S.SizeScale)) : 540;

    /// <summary>Where the window goes: centred at the top of the main screen, or by its side.</summary>
    private (double left, double top) WindowPlace()
    {
        if (OnSide)
        {
            var wa = PrimaryWorkArea;
            return (PlaceRight ? wa.Right - Width : wa.Left, SideWindowTop());
        }
        var screen = PrimaryScreenArea;
        return (screen.Left + (screen.Width - Width) / 2, screen.Top);
    }

    /// <summary>
    /// The main screen, asked of Windows each time and turned into the island's units (WPF's own copy, read the moment
    /// the screen changes, can still hold the old size: after a video driver update the island stayed off centre).
    /// </summary>
    private Rect PrimaryScreenArea => ScreenRect(Native.PrimaryScreen()?.screen) ?? new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);

    private Rect PrimaryWorkArea => ScreenRect(Native.PrimaryScreen()?.work) ?? SystemParameters.WorkArea;

    private Rect? ScreenRect(Native.RECT? r)
    {
        if (r is not { } px) return null;
        var dpi = VisualTreeHelper.GetDpi(this);
        return new Rect(px.Left / dpi.DpiScaleX, px.Top / dpi.DpiScaleY, (px.Right - px.Left) / dpi.DpiScaleX, (px.Bottom - px.Top) / dpi.DpiScaleY);
    }

    private double Dur(double ms) => ms * S.SpeedFactor;

    /// <summary>
    /// Audio level for the waveforms and the dancing eyes: only the app playing the media (Spotify, the
    /// browser, a video player...), not everything else that makes sound. Read once per frame.
    /// </summary>
    private float MusicPeak()
    {
        if (_peakTick == _tick) return _peakValue;
        _peakTick = _tick;
        _peakValue = _media.HasSession ? _audio.GetSourcePeak(_media.SourceAppId, out _) : _audio.GetPeak();
        return _peakValue;
    }
    private long _peakTick = -1;
    private float _peakValue;

    // =====================================================================================
    // settings / language
    // =====================================================================================

    /// <summary>The island coming back on top (every few seconds) would leave an open tooltip under it: tips go back above.</summary>
    private void RaiseOpenTips()
    {
        foreach (PresentationSource s in PresentationSource.CurrentSources)
            if (s is System.Windows.Interop.HwndSource h && h.Handle != _hwnd && h.RootVisual?.GetType().Name == "PopupRoot") // (WPF's popup host: tips)
                Native.BringToTopmost(h.Handle);
    }

    private void ApplySettings()
    {
        Loc.Language = S.Language;
        IslandScale.ScaleX = IslandScale.ScaleY = S.SizeScale;

        SyncPlace();
        bool floating = S.Style == IslandStyle.Floating || OnSide; // (on a side the open island floats by the edge)
        _topHidden = floating ? 0 : 30;
        // the scale grows the island from its hidden top: hide 30 px at that scale so the visible part still starts at the screen edge
        Island.Margin = new Thickness(0, floating ? 8 : -_topHidden * S.SizeScale, 0, 0);
        PanelsHost.Margin = new Thickness(0, _topHidden, 0, 0);

        byte alpha = (byte)Math.Round(255 * (1 - Math.Clamp(S.SeeThrough, 0, 85) / 100.0));
        Island.Background = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
        ClaudePod.Background = Island.Background;
        ClaudePod.Margin = Island.Margin;
        DownloadPod.Background = Island.Background;
        PodContent.Margin = new Thickness(0, _topHidden, 0, 0);
        ApplyExtrasSettings();
        ApplyPlaceLayout(); // (after the blur: the pill takes the island's background)
        if (_nav.Count > 0) ApplyGlowEffects();

        if (!S.GameMode && _hiddenForFullscreen)
        {
            _hiddenForFullscreen = false;
            Island.Visibility = Visibility.Visible;
        }

        _focus.Refresh();
        if (_weather.PlaceChanged) _ = _weather.RefreshAsync(); // the weather's place was changed in the settings
        if (_bell != null) UpdateBell();
        SyncQuietMode();
        ApplyTexts();
        ApplyGlow();
        _lineIdx = int.MinValue;
        if (_trackKey != "") { _trackKey = "\0"; OnMediaChanged(); }

        if (_state != IslandState.None)
        {
            var s = _state;
            _state = IslandState.None;
            _reapplyingState = true; // (the same island again: it stays on the tab and page it shows)
            try { ApplyState(s, playSound: false); }
            finally { _reapplyingState = false; }
        }
    }

    /// <summary>The settings changed and the island's state is laid out again: not an opening (no tab chosen anew).</summary>
    private bool _reapplyingState;

    private void ApplyTexts()
    {
        foreach (var (tab, (_, label)) in _nav)
            label.Text = tab switch
            {
                Tab.Home => Loc.T("tab.home"),
                Tab.Claude => "Claude",
                Tab.Music => Loc.T("tab.music"),
                Tab.Shelf => Loc.T("tab.shelf"),
                Tab.Clip => Loc.T("tab.clip"),
                Tab.Notes => Loc.T("tab.notes"),
                Tab.Downloads => Loc.T("tab.downloads"),
                Tab.Chat => "Notchy",
                Tab.Clock => Loc.T("tab.clock"),
                _ => Loc.T("tab.focus")
            };
        ShelfEmptyText.Text = Loc.T("shelf.empty");
        ShelfHint.Text = Loc.T("shelf.hint");
        ShelfClearText.Text = Loc.T("shelf.clear");
        if (_notesTab != null) ApplyNotesTexts();
        string[] steps = { Loc.T("claude.step.read"), Loc.T("claude.step.edit"), Loc.T("claude.step.test"), Loc.T("claude.step.done") };
        for (int i = 0; i < 4; i++) if (_stepLabels[i] != null) _stepLabels[i].Text = steps[i];

        HomeMusicLabel.Text = Loc.T("tab.music");
        HomeFocusLabel.Text = Loc.T("tab.focus");
        ClaudeRecentTitle.Text = Loc.T("claude.recent");
        ApplyFocusTexts();
        ApplyClockTexts();
        ApplySubPageTexts();
        UpdateSelChrome();
        SourceButton.ToolTip = Loc.T("music.openapp");
        MoreButton.ToolTip = Loc.T("menu.options");
        UpdateHeader();
        UpdateClock();
        OnClaudeChanged();
        UpdateFocusUi();
        ApplyChatTexts();
    }

    // =====================================================================================
    // state machine
    // =====================================================================================

    private CompactMode _leftMode = CompactMode.None; // what the minimized island showed before its last change
    private DateTime _leftAt;

    /// <summary>The minimized island was showing that kind of mode a moment ago (and now shows the music).</summary>
    private bool IslandJustLeft(Func<CompactMode, bool> kind) =>
        _state == IslandState.Compact && _compactMode == CompactMode.Music && kind(_leftMode)
        && (DateTime.UtcNow - _leftAt).TotalMilliseconds < 400 && !_introActive;

    private void UpdateState()
    {
        if (_introActive) return; // the opening animation hands over when it ends
        IslandState next;
        bool ringing = _ring != null && (!_hiddenForFullscreen || S.RingFullscreen); // a timer/alarm calling you takes the island
        // a notification card stays a card under the mouse (so you can click it), instead of opening the island
        ringing |= _noticeShown != null && _transient == CompactMode.Notice && DateTime.UtcNow < _transientUntil;
        ringing |= CalNoticeHolds;
        if (_forcedState is { } forced) next = forced;
        else if (!QuickHolds && (!ringing && _hoverActive && !FullscreenHidesIsland || _clickOpened && !FullscreenHidesIsland || _holdOpenAfterPill || _menu.IsOpen || _devicesMenuOpen?.IsOpen == true || _dragOver || _lassoing || ChatKeepsOpen || ClipKeepsOpen || NotesKeepsOpen)) next = IslandState.Expanded;
        else if (!QuickHolds && (!ringing && DateTime.UtcNow < _volumeOsdUntil || !ringing && (_state == IslandState.Volume && (_volHover || _outMenuOpen?.IsOpen == true))))
            next = IslandState.Volume;
        else
        {
            var mode = DecideCompact();
            if (mode != _compactMode)
            {
                if (_state == IslandState.Compact) (_leftMode, _leftAt) = (_compactMode, DateTime.UtcNow);
                _compactMode = mode;
                ConfigureCompact();
                if (_state == IslandState.Compact && mode != CompactMode.None)
                {
                    _state = IslandState.None; // force a resize to the new compact width
                }
            }
            next = mode == CompactMode.None ? IslandState.Idle : IslandState.Compact;
        }

        if (next != _state) ApplyState(next);
    }

    /// <summary>The island's size for a state (on a side, minimized: the standing pill's).</summary>
    private Size TargetSize(IslandState state) => OnSide && PillState(state) ? PillSize(state) : state switch
    {
        IslandState.Idle => new Size(IdleWidth, 30),
        IslandState.Volume => LevelSize(),
        IslandState.Expanded => new Size(480 + (OnSide ? RailWidth : 0), ExpandedHeight(_subOpen ? SubPageHeight : TabHeight(_tab))),
        _ => new Size(CompactWidth(_compactMode), _compactMode == CompactMode.TimerRing ? RingHeight : _compactMode == CompactMode.Notice ? NoticeCardHeight : _compactMode == CompactMode.CalNotice ? CalNoticeHeight : _compactMode == CompactMode.QuickNote ? _quickHeight : IsTransferMode(_compactMode) ? TransferHeight : 34)
    };

    /// <summary>At the top every tab is this tall (3.0: one size, the empty Chat's); on a side the pages keep their own heights.</summary>
    private const double TopPageHeight = 214;

    private double TabHeight(Tab t) => 34 + 40 + 2 + (!OnSide ? TopPageHeight : t switch
    {
        Tab.Home => 118,
        Tab.Claude => 150,
        Tab.Music => 186 + (_lyricTwoLines ? LyricExtraHeight : 0),
        Tab.Shelf => 118,
        Tab.Clip => ClipTabHeight,
        Tab.Notes => TopPageHeight,
        Tab.Downloads => _dlTabHeight,
        Tab.Focus => 150,
        Tab.Clock => 150,
        Tab.News => 186,
        Tab.Chat => ChatContentHeight,
        _ => 128
    });

    private double CompactWidth(CompactMode m) => m switch
    {
        CompactMode.Music => _musicCompactWidth,
        CompactMode.MusicPaused => 300 + CompactMoonExtra(m),
        CompactMode.Claude or CompactMode.ClaudeDone or CompactMode.ClaudeAttention => ClaudeIslandWidth,
        CompactMode.Focus or CompactMode.Timer => 190 + CompactMoonExtra(m),
        CompactMode.TimerRing => RingWidth,
        CompactMode.Buds or CompactMode.BudsLow => BudsWidth,
        CompactMode.BudsOff => BudsOffWidth,
        CompactMode.Notice => NoticeWidth,
        CompactMode.CalNotice => _calWidth,
        CompactMode.QuickNote => QuickWidth,
        CompactMode.WhatsNew => WhatsNewWidth(),
        CompactMode.Transfer or CompactMode.TransferDone or CompactMode.TransferFailed => TransferWidth,
        _ => 320
    };

    private void ApplyState(IslandState state, bool playSound = true)
    {
        // full screen: the bar goes back up still drawn as the bar; the island changes once it's out of sight
        if (_fsRising && state != IslandState.Volume)
        {
            _state = state;
            return;
        }
        if (_hiddenForFullscreen && _state == IslandState.Volume && state != IslandState.Volume && Island.Visibility == Visibility.Visible
            && !FullscreenCardUp)
        {
            RiseVolumeBar(state);
            return;
        }
        var prev = _state;
        bool fsDrop = _hiddenForFullscreen && state == IslandState.Volume && prev != IslandState.Volume && (Island.Visibility != Visibility.Visible || _fsRising);
        bool expanding = state == IslandState.Expanded;
        _state = state;
#if DEBUG
        if (Environment.GetEnvironmentVariable("NOTCHY_DEBUG") == "1")
            System.IO.File.AppendAllText(System.IO.Path.Combine(AppSettings.Folder, "debug.log"), $"{DateTime.Now:HH:mm:ss.fff} {prev} -> {state}" + Environment.NewLine);
#endif

        if (prev == IslandState.Expanded && !expanding) { ResetFileSelection(); ExitWidgetEdit(); }
        if (expanding && prev != IslandState.Expanded)
        {
            Tab target;
            if (_whatsNewPending && !_dlOpenRequest && !_podOpenRequest) target = Tab.News; // the update's news first
            // a click on the download or Claude bubble opens that tab
            else if (S.TransferProgress && _dlOpenRequest) target = Tab.Downloads;
            else if (_podOpenRequest) target = Tab.Claude;
            else if (_shelfUnseen && S.ShelfEnabled) target = Tab.Shelf;
            // something playing: open on the player (downloads and Claude have their own bubbles meanwhile)
            else if (_media.HasSession && _media.IsPlaying) target = Tab.Music;
            else if (S.TransferProgress && _compactMode == CompactMode.Transfer && ActiveTransfer?.Kind == TransferKind.Download)
                target = Tab.Downloads;
            else if (_claude.Active?.NeedsAttention == true) target = Tab.Claude;
            else if (_userTab is Tab ut && (ut != Tab.Shelf || S.ShelfEnabled)) target = ut;
            else target = SmartTab();
            // back within a moment: the page it was on (notifications, calendar…) is still there; later, the tab as usual
            bool backToPage = _subOpen && (DateTime.UtcNow - _subLeftAt).TotalSeconds <= SubReturnSeconds && !_dlOpenRequest && !_podOpenRequest && !_dragOver;
            _podOpenRequest = false;
            _dlOpenRequest = false;
            _shelfUnseen = false;
            if (!backToPage && !_reapplyingState)
            {
                if (!_dragOver) SelectTab(target, animate: false); // (closes the page left open)
                else CloseSubPage(animate: false);
            }
            if (playSound && prev != IslandState.None) SoundService.Play(Sfx.Expand);
            UpdateClock();
            MaybePulseDate();
        }
        else if (prev == IslandState.Expanded && playSound)
        {
            SoundService.Play(Sfx.Collapse);
        }

        AnimateIslandSize(TargetSize(state), expanding || prev == IslandState.Expanded);

        bool pill = OnSide && PillState(state); // (on a side, minimized: the standing pill, just its eyes for now)
        Fade(IdlePanel, state == IslandState.Idle);
        Fade(CompactPanel, _quickPillOn || state == IslandState.Compact && !IsTransferMode(_compactMode) && !IsClaudeMode(_compactMode) && _compactMode is not (CompactMode.WhatsNew or CompactMode.TimerRing) && !IsBudsMode(_compactMode) && _compactMode is not (CompactMode.Notice or CompactMode.CalNotice or CompactMode.QuickNote));
        Fade(_budsPanel, state == IslandState.Compact && IsBudsMode(_compactMode));
        Fade(_noticePanel, state == IslandState.Compact && _compactMode == CompactMode.Notice);
        Fade(_calPanel, state == IslandState.Compact && _compactMode == CompactMode.CalNotice);
        Fade(_quickPanel, state == IslandState.Compact && _compactMode == CompactMode.QuickNote);
        Fade(_ringPanel, state == IslandState.Compact && _compactMode == CompactMode.TimerRing);
        Fade(WhatsNewPanel, state == IslandState.Compact && _compactMode == CompactMode.WhatsNew);
        Fade(ClaudePanel, state == IslandState.Compact && IsClaudeMode(_compactMode));
        Fade(TransferPanel, state == IslandState.Compact && IsTransferMode(_compactMode));
        Fade(VolumePanel, state == IslandState.Volume);
        if (state != IslandState.Volume) SetDeviceListOpen(false);
        bool stow = !expanding && prev == IslandState.Expanded && _subOpen;
        if (!expanding)
        {
            // a page inside the island stays as it is while the island closes (no jump back to the tab); the next opening
            // decides: back soon, the same page; later, the tab
            if (stow) _subLeftAt = DateTime.UtcNow;
            SetMoreOpen(false);
        }
        Fade(ExpandedPanel, expanding);
        if (stow) StowPage();
        AccentGlow.BeginAnimation(OpacityProperty,
            new DoubleAnimation(expanding ? 1 : 0, TimeSpan.FromMilliseconds(Dur(expanding ? 420 : 160))));
        if (expanding) Dispatcher.InvokeAsync(() => MoveNavPill(false), DispatcherPriority.Loaded);
        if (prev == IslandState.Expanded && !expanding) TurnPillIntoCard();
        if (prev == IslandState.Idle && state == IslandState.Volume) ArriveFromIdle();
        else if (prev == IslandState.Volume && state == IslandState.Idle) DepartToIdle();
        else if (_departAt >= 0) FinishDepart(); // somewhere else meanwhile: no eyes left behind
        // in a full-screen game the island shows just for the volume/brightness bar, then hides again
        if (fsDrop) DropVolumeBar();
        else if (_hiddenForFullscreen && state == IslandState.Volume) ApplyFullscreenHide();
        else if (_hiddenForFullscreen && prev == IslandState.Volume) HideAfterCard();
    }

    private void AnimateIslandSize(Size size, bool bigMove)
    {
        // on a side, while the pill stands in for it, the island shrinks into the pill's shape (and opens out of it)
        if (AsPill)
        {
            size = PillSize(_state);
            _pillAsked = size;
            // what a state change measures can be a step behind (texts and pieces still switching): check again once settled
            Dispatcher.InvokeAsync(() =>
            {
                if (AsPill && _pillAsked is Size asked && PillSize(_state) is var now && (Math.Abs(now.Width - asked.Width) > 1 || Math.Abs(now.Height - asked.Height) > 1))
                    AnimateIslandSize(now, bigMove: false);
            }, System.Windows.Threading.DispatcherPriority.Background);
        }
        // the little overshoot only when opening; closing settles without bouncing (a bounce makes
        // a wide compact island - long lyric line - wobble sideways before it rests)
        bool growing = size.Height + _topHidden > Island.ActualHeight + 0.5;
        IEasingFunction ease = bigMove && growing
            ? new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut }
            : bigMove ? new QuarticEase { EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(Dur(bigMove ? 460 : 340));
        if (bigMove) _islandMovingUntil = DateTime.UtcNow + duration;
        if (_podEntering)
        {
            // the island is hiding while a bubble moves out of its place: it comes down when that's done
            Island.BeginAnimation(SpanProperty, new DoubleAnimation(SpanOf(size), TimeSpan.Zero));
        }
        else
        {
            Island.BeginAnimation(WidthProperty, new DoubleAnimation(size.Width, duration) { EasingFunction = ease });
            Island.BeginAnimation(HeightProperty, new DoubleAnimation(size.Height + _topHidden, duration) { EasingFunction = ease });
        }
        // The compact content takes its final width right away (so nothing is cut at the edges) and the
        // island animates around it. Animating the content's width too made long lyric lines re-layout on
        // every frame and shake.
        if (_state == IslandState.Compact)
        {
            if (!_quickPillOn) SizeMusicPanel(size);
            TransferPanel.Width = size.Width;
            ClaudePanel.Width = size.Width;
            _ringPanel.Width = size.Width;
            _budsPanel.Width = size.Width;
            _noticePanel.Width = size.Width;
            if (AsPill) TransferPanel.Height = ClaudePanel.Height = size.Height; // (standing)
        }
        if (_state == IslandState.Volume)
        {
            // (on a side the bar is turned to stand: its own width runs along the edge, it keeps its size when the
            // outputs list opens beside it)
            VolumePanel.Width = OnSide ? LevelPillHeight : size.Width;
            VolumePanel.Height = OnSide ? SidePillWidth : size.Height;
        }
    }

    private void Fade(UIElement panel, bool visible)
    {
        panel.IsHitTestVisible = visible;
        if (visible) panel.Visibility = Visibility.Visible;
        var fade = new DoubleAnimation(visible ? 1 : 0, TimeSpan.FromMilliseconds(Dur(visible ? 240 : 90)))
        {
            BeginTime = TimeSpan.FromMilliseconds(Dur(visible ? 110 : 0))
        };
        // gone, not just see-through: WPF still works on what's inside a transparent panel (and its loops keep going)
        if (!visible) fade.Completed += (_, _) => { if (!panel.IsHitTestVisible) panel.Visibility = Visibility.Hidden; };
        panel.BeginAnimation(OpacityProperty, fade);
    }

    private void UpdateIslandShape()
    {
        double w = Island.ActualWidth, h = Island.ActualHeight;
        double radius = Math.Clamp((h - _topHidden) / 2, 8, 26);
        if (OnSide)
        {
            radius = Math.Clamp(Math.Min(w, h) / 2, 8, 26); // (a standing pill: half its width)
            // glued to the edge: square corners on that side (the clip runs past it)
            Island.CornerRadius = PlaceRight ? new CornerRadius(radius, 0, 0, radius) : new CornerRadius(0, radius, radius, 0);
            IslandContent.Clip = new RectangleGeometry(new Rect(PlaceRight ? 0 : -radius, 0, w + radius, h), radius, radius);
            return;
        }
        Island.CornerRadius = new CornerRadius(radius);
        IslandContent.Clip = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius);
    }

    private bool _blinkPaused;

    /// <summary>Stops the periodic blink while the eyes are closed (sleepy) and resumes it when they open.</summary>
    private void PauseBlinking(bool paused)
    {
        if (paused == _blinkPaused) return;
        _blinkPaused = paused;
        if (paused)
        {
            _blink.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _blink.ScaleY = 1;
        }
        else StartBlinking();
    }

    private void StartBlinking()
    {
        var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(15), RepeatBehavior = RepeatBehavior.Forever };
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(14.6))));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(14.68))));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(14.8))));
        _blink.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void StartSpinners()
    {
        var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(2.4)) { RepeatBehavior = RepeatBehavior.Forever };
        LoopWhileVisible(CompactClaudeGlyph, ClaudeSpin, RotateTransform.AngleProperty, spin);

        var pulse = new DoubleAnimation(1, 0.25, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        LoopWhileVisible(CompactAlertDot, CompactAlertDot, OpacityProperty, pulse);
        LoopWhileVisible(HeaderClaudeDot, HeaderClaudeDot, OpacityProperty, pulse);
    }

    /// <summary>Eyes glance around now and then.</summary>
    private void MaybeGlance()
    {
        if (_rand.NextDouble() > 0.004) return;
        double x = (_rand.NextDouble() - 0.5) * 6;
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(1.6) };
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(x, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.25)), ease));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(x, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.3))));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.6)), ease));
        EyesLook.BeginAnimation(TranslateTransform.XProperty, anim);
    }

    // =====================================================================================
    // frame loop
    // =====================================================================================

    private void OnFrame()
    {
        BeginFrame();
        _focus.Tick();
        UpdateClockFrame();
        UpdateClockRingFrame();
        UpdateVolumeIsland();
        UpdateBudsFrame();
        UpdateNoticesFrame();
        UpdateCalendarFrame();
        UpdateQuickFrame();
        CheckClickOutside();
        var pos = _media.Position;

        if (_state == IslandState.Expanded)
        {
            switch (_tab)
            {
                case Tab.Music when !ProgressSlider.IsDragging:
                    var dur = _media.Duration;
                    ProgressSlider.Value = dur > TimeSpan.Zero ? pos.TotalMilliseconds / dur.TotalMilliseconds : 0;
                    ElapsedText.Text = Format(pos);
                    RemainingText.Text = dur > TimeSpan.Zero ? Format(dur) : ""; // the song's length
                    break;
                case Tab.Claude when _slowTick && _tick % 6 == 0:
                    UpdateClaudeTimer();
                    break;
            }
            if (_slowTick && _tick % 6 == 0)
            {
                UpdateFocusUi();
                if (_tab == Tab.Clock) UpdateClockUi();
                if (_tab == Tab.Home) UpdateHomeLive();
            }
        }

        UpdateLyrics(pos);
        UpdateMusicAccentFrame();
        SideFrame();

        if (_state == IslandState.Expanded) UpdateFace(MusicPeak());
        else if (_compactFaceOn) UpdateCompactFace();

        bool compactViz = _state == IslandState.Compact && CompactViz.Visibility == Visibility.Visible;
        bool expandedViz = _state == IslandState.Expanded && _tab == Tab.Music;
        if (_slowTick && _tick % 2 == 0)
        {
            float peak = MusicPeak();
            if (compactViz) CompactViz.Tick(peak, _media.IsPlaying, _audio.HasMeter);
            if (expandedViz) ExpandedViz.Tick(peak, _media.IsPlaying, _audio.HasMeter);
        }
        if (compactViz) CompactViz.Step();
        if (expandedViz) ExpandedViz.Step();

        if (_state == IslandState.Compact && _slowTick && _tick % 10 == 0) UpdateCompactRight();
        UpdateExtrasFrame();
        if (_slowTick && _tick % 30 == 0) PollTransfers();
        UpdateTransferLight();
        UpdateClaudeFace();
        UpdateChatLight();
        if (_slowTick && _tick % 15 == 0 && IsTransferMode(_compactMode)) UpdateTransferPanel();
        UpdateTransferEyes();
        UpdateEyeTrip();
        UpdateShelfFace();
        UpdateClipEmpty();
        UpdateClipLight();
        UpdateNavActivity();
        UpdateFocusFrame();
        UpdateFocusPod();
        UpdateWhatsNewFrame();
        if (_state == IslandState.Expanded && _tab == Tab.Downloads) UpdateDownloadsTab(texts: _slowTick && _tick % 2 == 0);

        if (_slowTick && _tick % 6 == 0) PollVolume();
        if (_slowTick && _tick % 8 == 0) CheckFullscreen(); // ~4 times a second: a game going full screen hides the island right away
        if (_slowTick) CheckPlaceRules(); // (an app with a rule in Posição moves it: at once)
        if (S.PlaceRules.Count > 0 || _placeMoving) PlaceLog();
        if (_slowTick && _tick % 60 == 0) UpdateClock();
        if (_slowTick && _tick % 180 == 0)
        {
            _media.PickSession();
            _audio.EnsureDevice();
            UpdateOutputIcon();
            if (_hwnd != IntPtr.Zero && !_menu.IsOpen && _devicesMenuOpen?.IsOpen != true && _outMenuOpen?.IsOpen != true)
            {
                Native.BringToTopmost(_hwnd);
                RaiseOpenTips();
            }
        }
        SyncShelfKeys();

        UpdateState();
        PaceLoop();
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var culture = Loc.Culture;
        DateRun.Text = now.ToString("ddd d MMM", culture); // (the pill needs the room the year took; the calendar shows it)
        TimeRun.Text = FormatClock(now);
        UpdateDateDot();

        // a laptop's battery: "Este PC" in Dispositivos (the header has a single battery for everything)
#if DEBUG
        if (_testPcBattery) return;
#endif
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        bool none = power.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) ||
                    power.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.Unknown;
        SetPcBattery(none ? null : new DeviceBattery(Loc.T("dev.pc"), DeviceKind.Computer, (int)Math.Round(power.BatteryLifePercent * 100),
            power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online));
    }

    private static string FormatClock(DateTime t) => S.Clock switch
    {
        ClockMode.H12 => t.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture),
        ClockMode.H24 => t.ToString("HH:mm"),
        _ => t.ToString(Loc.Culture.DateTimeFormat.ShortTimePattern, Loc.Culture)
    };

    private void CheckFullscreen()
    {
        // (prints: whatever is full screen on your PC right now must not hide the island being tested; the full-screen tests fake it)
        if (_hwnd == IntPtr.Zero || !S.GameMode || App.IsSnapshot) return;
        bool fullscreen = Native.IsForegroundFullscreen(_hwnd);
        if (fullscreen != _hiddenForFullscreen) SetFullscreen(fullscreen);
    }

    private void SetFullscreen(bool on)
    {
        _hiddenForFullscreen = on;
        if (on && _noticeInPill) DismissNotice(); // a pill under the island goes to the history, not over the game
        ApplyFullscreenHide();
    }

    // =====================================================================================
    // tabs
    // =====================================================================================

    private void BuildNav()
    {
        AddNav(Tab.Home, "\uE80F");
        AddNav(Tab.Claude, "✻", symbol: true);
        AddNav(Tab.Music, "\uE8D6");
        AddNav(Tab.Chat, ((char)0xE8BD).ToString());
        AddNav(Tab.Focus, "\uE916");
        AddNav(Tab.Clock, "\uE121");
        AddNav(Tab.Shelf, "\uE7B8");
        AddNav(Tab.Clip, "\uE77F");
        AddNav(Tab.Notes, "\uE70B");
        AddNav(Tab.Downloads, "\uE896");
        InitNotesDrop();
    }

    private void AddNav(Tab tab, string glyph, bool symbol = false)
    {
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = symbol ? new FontFamily("Segoe UI Symbol") : (FontFamily)FindResource("IconFont"),
            FontSize = symbol ? 14 : 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        var label = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(6, 0, 0, 0), // (inside its width: it opens from nothing, gap included)
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(MakeNavIcon(tab, icon));
        content.Children.Add(label);

        var button = new Button { Style = (Style)FindResource("NavButton"), Content = content, Margin = new Thickness(2, 0, 2, 0) };
        button.Click += (_, _) =>
        {
            _userTab = tab;
            if (tab == Tab.Shelf) _shelfUnseen = false;
            SelectTab(tab, animate: true);
        };
        NavBar.Children.Add(button);
        _nav[tab] = (button, label);
        _navContent[tab] = content;
    }

    private Tab SmartTab()
    {
        var c = _claude.Active;
        if (c != null && (c.NeedsAttention || c.IsWorking)) return Tab.Claude;
        if (_focus.Running) return Tab.Focus;
        if (_clock.AnyRunning) return Tab.Clock;
        if (_media.HasSession && _media.IsPlaying) return Tab.Music;
        return Tab.Home;
    }

    private UIElement TabElement(Tab t) => t switch
    {
        Tab.Home => HomeTab,
        Tab.Claude => ClaudeTab,
        Tab.Music => MusicTab,
        Tab.Chat => ChatTab,
        Tab.Shelf => ShelfTab,
        Tab.Clip => ClipTab,
        Tab.Notes => _notesTab,
        Tab.Downloads => DownloadsTab,
        Tab.News => NewsTab,
        Tab.Clock => ClockTab,
        _ => FocusTab
    };

    private void SelectTab(Tab tab, bool animate)
    {
        CloseSubPage(animate: false);
        SetMoreOpen(false);
        if (tab != Tab.Home) ExitWidgetEdit();
        var old = _tab;
        if (old != tab) ResetFileSelection();
        _tab = tab;
        UpdateSelChrome();
        if (old != tab && _state == IslandState.Expanded) RememberKeepOpenArea();
        if (animate && old != tab && _state == IslandState.Expanded)
        {
            FaceReact(Mood.Curious, 0.45);
        }

        foreach (var (t, (button, label)) in _nav)
        {
            bool sel = t == tab;
            // (icons only, at the top too: the header already says which tab it is, and the icons never move under the mouse)
            NavLabel(label, sel && !OnSide && NavNames, animate && old != tab && _state == IslandState.Expanded && !OnSide);
            button.Foreground = sel ? new SolidColorBrush(TabColor(t)) : (Brush)new SolidColorBrush(Color.FromArgb(0x8C, 255, 255, 255));
        }

        // the way it slides: sideways at the top; standing on a side, up and down the column of tabs (further down the
        // column: the new page comes from below)
        int Rank(Tab t)
        {
            int i = 0;
            foreach (var k in _nav.Keys)
            {
                if (k == t) return i;
                i++;
            }
            return (int)t;
        }
        double slideDir = (OnSide ? Rank(tab) > Rank(old) : (int)tab > (int)old) ? 1 : -1;
        var slideAxis = OnSide ? TranslateTransform.YProperty : TranslateTransform.XProperty;
        foreach (Tab t in Enum.GetValues(typeof(Tab)))
        {
            var el = TabElement(t);
            if (t == tab)
            {
                el.Visibility = Visibility.Visible;
                el.IsHitTestVisible = true;
                if (animate && old != tab)
                {
                    double dir = slideDir;
                    var tt = new TranslateTransform();
                    el.RenderTransform = tt;
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    tt.BeginAnimation(slideAxis,
                        new DoubleAnimation(28 * dir, 0, TimeSpan.FromMilliseconds(Dur(320))) { EasingFunction = ease });
                    el.BeginAnimation(OpacityProperty,
                        new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(260))) { EasingFunction = ease });
                }
                else
                {
                    el.BeginAnimation(OpacityProperty, null);
                    el.Opacity = 1;
                    el.RenderTransform = null;
                }
            }
            else if (animate && t == old && _state == IslandState.Expanded && el.Visibility == Visibility.Visible && S.SpeedFactor > 0)
            {
                // the tab you leave goes out to the other side (like the pages inside the island), then it's put away
                double dir = slideDir;
                var leaving = t;
                var away = new TranslateTransform();
                el.RenderTransform = away;
                el.IsHitTestVisible = false;
                var time = TimeSpan.FromMilliseconds(Dur(140)); // (short: two tabs on top of each other is a blur)
                away.BeginAnimation(slideAxis, new DoubleAnimation(0, -28 * dir, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                var fade = new DoubleAnimation(0, time);
                fade.Completed += (_, _) =>
                {
                    if (_tab == leaving) return;
                    el.Visibility = Visibility.Collapsed;
                };
                el.BeginAnimation(OpacityProperty, fade);
            }
            else
            {
                el.BeginAnimation(OpacityProperty, null);
                el.Visibility = Visibility.Collapsed;
            }
        }

        UpdateHeader();
        ApplyGlow();
        if (tab == Tab.Claude) RefreshClaudeTab();
        if (tab == Tab.Focus) UpdateFocusUi();
        if (tab == Tab.Clock)
        {
            // a timer under way: open on it; otherwise on the page you used last
            if (old != Tab.Clock && _clock.AnyRunning && _clockOnAlarms)
            {
                _clockOnAlarms = false;
                PlaceClockPages(animate: false);
            }
            if (_clockSel == null && old != Tab.Clock) _clockSel = _clock.Soonest;
            _clockSideKey = _alarmCardsKey = "";
            UpdateClockUi();
            if (_clockOnAlarms && old != Tab.Clock) ScrollToNextAlarm(instant: true);
        }
        else if (old == Tab.Clock) CloseAlarmEditor();
        if (tab == Tab.Home) UpdateHomeLive();
        if (tab == Tab.Music) _ = PollSpotifyAsync();
        if (tab == Tab.Downloads) UpdateDownloadsTab(force: true);
        if (tab == Tab.Clip) RenderClip();
        if (tab == Tab.Notes) ShowNotes();
        else if (old == Tab.Notes) LeaveNotes();
        if (tab == Tab.News) OnNewsShown();
        NavPill.Opacity = _nav.ContainsKey(tab) ? 1 : 0; // the news tab has no button in the menu

        if (_state == IslandState.Expanded)
        {
            AnimateIslandSize(TargetSize(IslandState.Expanded), bigMove: false);
            Dispatcher.InvokeAsync(() => MoveNavPill(animate), DispatcherPriority.Loaded);
        }
        ApplyGlowEffects();
    }

    /// <summary>
    /// A tab's name in the row of tabs: it opens from nothing (a little spring), pushing the icons beside it along, and
    /// the one left closes at the same time; without animation it's just there or not.
    /// </summary>
    // 3.0: the tab's name in the row of tabs (opening, pushing the icons along) - off: quick clicks lost their target
    private const bool NavNames = false;

    private void NavLabel(TextBlock label, bool show, bool animate)
    {
        if (!animate)
        {
            label.BeginAnimation(WidthProperty, null);
            label.BeginAnimation(OpacityProperty, null);
            label.Width = double.NaN;
            label.Opacity = 1;
            label.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        bool Shown() => _nav.TryGetValue(_tab, out var n) && n.label == label && !OnSide;
        if (show)
        {
            label.BeginAnimation(WidthProperty, null);
            label.Width = double.NaN;
            label.Visibility = Visibility.Visible;
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double from = label.ActualWidth > 0 && label.Opacity > 0.05 ? label.ActualWidth : 0; // (coming back while closing: from where it is)
            var grow = new DoubleAnimation(from, label.DesiredSize.Width, TimeSpan.FromMilliseconds(Dur(360)))
            {
                EasingFunction = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut }
            };
            grow.Completed += (_, _) =>
            {
                if (!Shown()) return;
                label.BeginAnimation(WidthProperty, null);
                label.Width = double.NaN; // (its own size again: a new language's word fits)
            };
            label.BeginAnimation(WidthProperty, grow);
            label.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(Dur(240))) { BeginTime = TimeSpan.FromMilliseconds(Dur(60)) });
        }
        else if (label.Visibility == Visibility.Visible)
        {
            var shrink = new DoubleAnimation(label.ActualWidth, 0, TimeSpan.FromMilliseconds(Dur(280))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
            shrink.Completed += (_, _) =>
            {
                if (Shown()) return;
                label.Visibility = Visibility.Collapsed;
                label.BeginAnimation(WidthProperty, null);
                label.Width = double.NaN;
            };
            label.BeginAnimation(WidthProperty, shrink);
            label.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(Dur(150))));
        }
    }

    // the highlight follows the chosen tab's button every frame while the names open and close (its own move would
    // aim at where the button ends up and miss it on the way)
    private double _pillFollowUntil, _pillStart, _pillFromX, _pillFromW;
    private Tab _pillTab;
    private bool _pillFollowing;

    private void FollowNavPill(object? sender, EventArgs e)
    {
        // (the tab this slide aims at, not the current one: a tab picked a moment later starts its own slide, from here)
        if (AnimNow > _pillFollowUntil || OnSide || !_nav.TryGetValue(_pillTab, out var nav) || nav.button.ActualWidth <= 0)
        {
            CompositionTarget.Rendering -= FollowNavPill;
            _pillFollowing = false;
            return;
        }
        // from where it was to the button (which is still moving), along an ease-out with a touch of spring
        var p = nav.button.TranslatePoint(new Point(0, 0), NavBar);
        double k = Math.Clamp((AnimNow - _pillStart) / Math.Max(0.001, _pillFollowUntil - _pillStart - 0.06), 0, 1);
        double eased = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut }.Ease(k);
        NavPillX.X = _pillFromX + (p.X - _pillFromX) * eased;
        NavPill.Width = _pillFromW + (nav.button.ActualWidth - _pillFromW) * eased;
    }

    private void MoveNavPill(bool animate)
    {
        if (!_nav.TryGetValue(_tab, out var nav)) return;
        nav.button.UpdateLayout();
        var p = nav.button.TranslatePoint(new Point(0, 0), NavBar);
        double x = p.X, w = nav.button.ActualWidth;
        if (w <= 0) return;
        if (OnSide)
        {
            // the column of tabs: the highlight goes up and down, a round-ish pill around the icon
            NavPill.Background = new SolidColorBrush(Color.FromArgb(0x2E, TabColor(_tab).R, TabColor(_tab).G, TabColor(_tab).B));
            double h = nav.button.ActualHeight + 8, y = p.Y - 4, size = Math.Min(w, 34); // (a little taller than the icon: room around it)
            NavPill.BeginAnimation(WidthProperty, null);
            NavPill.Width = size;
            NavPill.Height = h;
            NavPillX.BeginAnimation(TranslateTransform.XProperty, null);
            NavPillX.X = 0;
            var to = new DoubleAnimation(y, TimeSpan.FromMilliseconds(Dur(animate ? 380 : 0))) { EasingFunction = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut } };
            NavPillX.BeginAnimation(TranslateTransform.YProperty, to);
            return;
        }
        NavPillX.BeginAnimation(TranslateTransform.YProperty, null);
        NavPillX.Y = 0;
        NavPill.Background = new SolidColorBrush(Color.FromArgb(0x2E, TabColor(_tab).R, TabColor(_tab).G, TabColor(_tab).B));
        if (!animate)
        {
            NavPillX.BeginAnimation(TranslateTransform.XProperty, null);
            NavPill.BeginAnimation(WidthProperty, null);
            NavPillX.X = x;
            NavPill.Width = w;
            return;
        }
        // (it rides along with the button while the names open and close)
        // (from where it shows now: a tab picked while it's still moving goes on from there)
        _pillFromX = NavPillX.X;
        _pillFromW = NavPill.ActualWidth > 0 ? NavPill.ActualWidth : w;
        NavPillX.BeginAnimation(TranslateTransform.XProperty, null);
        NavPill.BeginAnimation(WidthProperty, null);
        NavPillX.X = _pillFromX;
        NavPill.Width = _pillFromW;
        _pillStart = AnimNow;
        _pillTab = _tab;
        _pillFollowUntil = AnimNow + Dur(460) / 1000;
        if (!_pillFollowing)
        {
            _pillFollowing = true;
            CompositionTarget.Rendering += FollowNavPill;
        }
    }

    private Color TabColor(Tab t) => t switch
    {
        Tab.Claude => ClaudeColor,
        Tab.Music => Bright(_musicAccent),
        Tab.Focus => FocusColor,
        Tab.Clock => TimerColor,
        Tab.Shelf => ShelfColor,
        Tab.Clip => ClipColor,
        Tab.Notes => NotesColor,
        Tab.Downloads => DoneGreen,
        Tab.Chat => ChatColor,
        Tab.News => NewsGold,
        _ => Colors.White
    };

    private void UpdateHeader()
    {
        (string a, string b) = _tab switch
        {
            Tab.Claude => ("Claude", " Code"),
            Tab.Music => (Loc.T("music.head.a"), Loc.T("music.head.b")),
            Tab.Focus => (Loc.T("focus.head.a"), Loc.T("focus.head.b")),
            Tab.Shelf => (Loc.T("shelf.head.a"), Loc.T("shelf.head.b")),
            Tab.Clip => (Loc.T("clip.head.a"), Loc.T("clip.head.b")),
            Tab.Notes => (Loc.T("notes.head.a"), Loc.T("notes.head.b")),
            Tab.Downloads => (Loc.T("downloads.head.a"), Loc.T("downloads.head.b")),
            Tab.Chat => ("Notchy", " Chat"),
            Tab.News => (Loc.T("news.title"), " " + WhatsNew.Version),
            Tab.Clock => ("", Loc.T("tab.clock")), // (on a side: a plain title, the Timer and the Alarmes are both on the page)
            _ => ("Not", "chy") // (the home: the name itself, its second half lit like the other tabs' titles)
        };
        // Relógio at the top: "Timer · Alarmes" in place of the title, it switches between them (MainWindow.Clock.cs)
        bool clock = _tab == Tab.Clock; // (3.0: "Timer · Alarmes" on a side too)
        ((FrameworkElement)HeaderA.Parent).Visibility = clock ? Visibility.Collapsed : Visibility.Visible;
        _clockHeader.Visibility = clock ? Visibility.Visible : Visibility.Collapsed;
        if (clock) UpdateClockHeader();
        HeaderA.Text = a;
        HeaderB.Text = HeaderBGlow.Text = b;
        UpdateWidgetPencil();
        HeaderB.Foreground = HeaderBGlow.Foreground = new SolidColorBrush(_tab == Tab.Home ? Color.FromRgb(0xFF, 0xB0, 0x60) : TabColor(_tab));
        if (_subOpen)
        {
            // a sub-page has its own "‹ title"
            ((FrameworkElement)HeaderA.Parent).Visibility = Visibility.Collapsed;
            _clockHeader.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyGlow()
    {
        Color dark = _tab switch
        {
            Tab.Claude => Color.FromRgb(0x6B, 0x33, 0x22),
            Tab.Focus => Color.FromRgb(0x3E, 0x2A, 0x86),
            Tab.Clock => Color.FromRgb(0x1C, 0x44, 0x66),
            Tab.Shelf => Color.FromRgb(0x1C, 0x4A, 0x40),
            Tab.Clip => Color.FromRgb(0x1E, 0x32, 0x5C),
            Tab.Notes => Color.FromRgb(0x4A, 0x1E, 0x52),
            Tab.Downloads => Color.FromRgb(0x1C, 0x4A, 0x2A),
            Tab.Chat => Color.FromRgb(0x4A, 0x2E, 0x12),
            Tab.News => Color.FromRgb(0x4A, 0x3A, 0x12),
            Tab.Music when S.MusicColor => Dark(_musicAccent),
            _ => Color.FromRgb(0x26, 0x26, 0x2B)
        };
        var glow = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, dark.R, dark.G, dark.B), 0.3),
                new GradientStop(Color.FromArgb((byte)Math.Round(235 * Math.Clamp(S.GradientStrength, 0, 100) / 100.0), dark.R, dark.G, dark.B), 1.0),
            }
        };
        glow.Freeze();
        AccentGlow.Background = glow;
    }

    private static Color Bright(Color c)
    {
        var (h, s, _) = ColorUtil.ToHsv(c);
        return s < 0.12 ? Color.FromRgb(0xE6, 0xE6, 0xE6) : ColorUtil.FromHsv(h, Math.Max(s, 0.5), 1.0);
    }

    private static Color Dark(Color c)
    {
        var (h, s, _) = ColorUtil.ToHsv(c);
        return s < 0.12 ? Color.FromRgb(0x40, 0x40, 0x40) : ColorUtil.FromHsv(h, Math.Max(s, 0.55), 0.45);
    }

    // =====================================================================================
    // compact
    // =====================================================================================

    private CompactMode DecideCompact()
    {
        if (_ring != null) return CompactMode.TimerRing;
        if (_quickShown || _quickLeaving) return CompactMode.QuickNote;
        if (_transient != CompactMode.None)
        {
            if (DateTime.UtcNow < _transientUntil) return _transient;
            _transient = CompactMode.None;
        }
        var mode = DecideCompactWithoutTransfer();
        // nothing else going on: the download / copy gets the whole compact island
        if (mode == CompactMode.None && ActiveTransfer != null) return CompactMode.Transfer;
        // nothing at all: an update's news, until they're seen
        if (mode == CompactMode.None && _whatsNewPending) return CompactMode.WhatsNew;
        return mode;
    }

    /// <summary>What the compact island would show if no download/copy were running.</summary>
    private CompactMode DecideCompactWithoutTransfer()
    {

        var c = S.ClaudeShowInCompact ? _claude.Active : null;
        bool hasMusic = _media.HasSession && !string.IsNullOrEmpty(_media.Title);

        if (hasMusic && _media.IsPlaying) return CompactMode.Music;
        if (c is { IsWorking: true }) return CompactMode.Claude;
        if (_focus.Running) return CompactMode.Focus;
        if (_clock.AnyRunning) return CompactMode.Timer;
        return CompactMode.None; // paused music => small pill with glowing eyes
    }

    private void ShowTransient(CompactMode mode, string text, string right, double seconds)
    {
        _transient = mode;
        _transientText = text;
        _transientRight = right;
        _transientUntil = DateTime.UtcNow.AddSeconds(seconds);
        _compactMode = CompactMode.None; // force reconfigure
        UpdateState();
    }

    private void ConfigureCompact()
    {
        var m = PanelMode;
        // Claude / download alone have their own panels: leave the generic one as it was while it fades out
        if (IsClaudeMode(m) || IsTransferMode(m) || m is CompactMode.WhatsNew or CompactMode.TimerRing or CompactMode.Notice or CompactMode.CalNotice or CompactMode.QuickNote || IsBudsMode(m))
        {
            if (IsTransferMode(m)) UpdateTransferPanel();
            ShowCompactFace(false);
            return;
        }
        var c = _claude.Active;
        bool art = m is CompactMode.Music or CompactMode.MusicPaused;

        CompactArt.Visibility = art ? Visibility.Visible : Visibility.Collapsed;
        CompactClaudeGlyph.Visibility = m == CompactMode.Claude || (art && c is { IsWorking: true } && S.ClaudeShowInCompact && !S.ClaudePod)
            ? Visibility.Visible : Visibility.Collapsed;
        CompactAlertDot.Visibility = m == CompactMode.ClaudeAttention || (c?.NeedsAttention == true && S.ClaudeShowInCompact && !(art && S.ClaudePod))
            ? Visibility.Visible : Visibility.Collapsed;

        CompactFocusEyes.Visibility = m is CompactMode.Focus or CompactMode.Timer ? Visibility.Visible : Visibility.Collapsed;
        CompactIcon.Visibility = m is CompactMode.ClaudeDone or CompactMode.FocusDone or CompactMode.Battery or CompactMode.BatteryLow or CompactMode.Update
            or CompactMode.Transfer or CompactMode.TransferDone
            ? Visibility.Visible : Visibility.Collapsed;
        CompactIcon.Text = m switch
        {
            CompactMode.Battery => _batteryCharging ? "\uE945" : "\uE83F",
            CompactMode.BatteryLow => "\uE850",
            CompactMode.ClaudeDone => "\uE73E",
            CompactMode.Focus => "\uE916",
            CompactMode.FocusDone => "\uEA8F",
            CompactMode.Update => ((char)0xE896).ToString(),
            CompactMode.Transfer => ActiveTransfer?.Kind == TransferKind.Copy ? "\uE8C8" : "\uE896",
            CompactMode.TransferDone => "\uE73E",
            _ => ""
        };
        CompactIcon.Foreground = new SolidColorBrush(m switch
        {
            CompactMode.ClaudeDone => Color.FromRgb(0x5E, 0xD6, 0x7D),
            CompactMode.Focus or CompactMode.FocusDone => FocusColor,
            CompactMode.Battery => _batteryCharging ? Color.FromRgb(0x5E, 0xD6, 0x7D) : Colors.White,
            CompactMode.BatteryLow => Color.FromRgb(0xFF, 0x5F, 0x57),
            CompactMode.Update => UpdateColor,
            CompactMode.Transfer => DoneGreen,
            CompactMode.TransferDone => DoneGreen,
            _ => Colors.White
        });
        CompactRight.Foreground = new SolidColorBrush(m switch
        {
            CompactMode.Battery when _batteryCharging => Color.FromRgb(0x5E, 0xD6, 0x7D),
            CompactMode.BatteryLow => Color.FromRgb(0xFF, 0x5F, 0x57),
            _ => Color.FromArgb(0xCC, 255, 255, 255)
        });

        bool eyes = m == CompactMode.MusicPaused;
        CompactEyes.Visibility = eyes ? Visibility.Visible : Visibility.Collapsed;
        CompactText.Visibility = eyes ? Visibility.Collapsed : Visibility.Visible;

        ShowCompactFace(m == CompactMode.Music && _compactInstrumental && !_islandFaceBlocked);

        CompactViz.Visibility = art ? Visibility.Visible : Visibility.Collapsed;
        CompactRight.Visibility = art ? Visibility.Collapsed : Visibility.Visible;

        UpdateCompactText();
        UpdateCompactRight();
        UpdateAlarmHint(force: true);
        FitCompactText();
        if (IsTransferMode(m)) UpdateTransferPanel();
        ApplyGlowEffects();
    }

    private void UpdateCompactText()
    {
        var c = _claude.Active;
        string text = PanelMode switch
        {
            CompactMode.Music => MusicCompactShown,
            CompactMode.Claude when c != null => ClaudeShortStatus(c),
            CompactMode.ClaudeDone or CompactMode.ClaudeAttention or CompactMode.FocusDone or CompactMode.Battery or CompactMode.BatteryLow or CompactMode.Update
                or CompactMode.TransferDone => _transientText,
            CompactMode.Focus => "", // the eyes say it
            _ => ""
        };
        SetCompactText(text);
    }

    private void UpdateCompactRight()
    {
        var c = _claude.Active;
        CompactRight.Text = PanelMode switch
        {
            CompactMode.Claude when c != null => FormatTimer(c.Elapsed),
            CompactMode.Focus => FormatTimer(_focus.Remaining),
            CompactMode.Timer => FormatTimer(_clock.Soonest?.Remaining ?? TimeSpan.Zero),
            CompactMode.ClaudeDone or CompactMode.FocusDone or CompactMode.ClaudeAttention or CompactMode.Battery or CompactMode.BatteryLow or CompactMode.Update
                or CompactMode.TransferDone => _transientRight,
            CompactMode.Transfer when ActiveTransfer is { } t => (t.Progress is double tp ? $"{Math.Floor(tp * 100)}%" : ""),
            _ => ""
        };
        if (_compactMode == CompactMode.Claude && c != null) SetCompactText(ClaudeShortStatus(c));
    }

    private void SetCompactText(string text)
    {
        if (text == _compactShown) return;
        _compactShown = text;
        CapSideTitle();
        SetEmojiText(CompactText, text); // (a lyric line or a song's name: emojis in colour)
        SlideIn(CompactText);
        FitCompactText();
    }

    /// <summary>
    /// On a side the pill grows with its text: a song's (or a video's) name stops at 3 lines with "…". A lyric line is
    /// never cut, it always shows whole.
    /// </summary>
    private void CapSideTitle()
    {
        bool cap = OnSide && PanelMode == CompactMode.Music && _compactShown.Length > 0 && _compactShown == _musicTitleText;
        CompactText.MaxHeight = cap ? Math.Ceiling(3 * CompactText.FontSize * CompactText.FontFamily.LineSpacing) + 1 : double.PositiveInfinity;
        CompactText.TextTrimming = cap ? TextTrimming.CharacterEllipsis : TextTrimming.None;
    }

    // ---- long lyric lines: grow the island, then slide the text if it still doesn't fit
    private const double MinMusicWidth = 340, MaxMusicWidth = 700, LyricExtraHeight = 22;
    private double _musicCompactWidth = MinMusicWidth;
    private bool _lyricTwoLines;

    private double MeasureText(TextBlock tb, string text) =>
        new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.White,
            VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;

    private void FitCompactText()
    {
        if (OnSide)
        {
            // standing, the text wraps instead of sliding: the pill just takes its new height
            if (CompactText.RenderTransform is TranslateTransform st) { st.BeginAnimation(TranslateTransform.XProperty, null); st.X = 0; }
            CompactTextHost.HorizontalAlignment = HorizontalAlignment.Center;
            ResizeMusic();
            return;
        }
        double textW = MeasureText(CompactText, ShownText(CompactText));
        // everything around the text in the music layout: margins, cover art, visualizer
        double musicChrome = 16 + 22 + 20 + 28 + 14 + 10 + CompactAlarmExtra;

        if (PanelMode == CompactMode.Music)
        {
            double want = Math.Clamp(Math.Ceiling(textW + musicChrome), MinMusicWidth, _quickPillOn && !_quickLeaving ? QuickWidth : MaxMusicWidth); // (under a quick note, no wider than the note)
            if (Math.Abs(want - _musicCompactWidth) > 2)
            {
                _musicCompactWidth = want;
                ResizeMusic();
            }
        }

        double available = CompactWidth(PanelMode) - (PanelMode == CompactMode.Music ? musicChrome - 10 : 100);
        double overflow = textW - available;
        var tt = CompactText.RenderTransform as TranslateTransform ?? new TranslateTransform();
        CompactText.RenderTransform = tt;
        if (overflow > 2)
        {
            CompactTextHost.HorizontalAlignment = HorizontalAlignment.Left;
            double slide = overflow / 45.0; // seconds, ~45 px/s
            var anim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.4))));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.4 + slide)), ease));
            anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.8 + slide))));
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(3.5 + slide)), ease));
            LoopWhileVisible(CompactText, tt, TranslateTransform.XProperty, anim);
        }
        else
        {
            CompactTextHost.HorizontalAlignment = HorizontalAlignment.Center;
            double slid = tt.X;
            LoopWhileVisible(CompactText, tt, TranslateTransform.XProperty, null);
            tt.X = 0;
            if (_quickLeaving && slid < -1) // (the same line, with its room back: it glides to its place)
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(slid, 0, TimeSpan.FromMilliseconds(Dur(QuickSplitMs))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        }
    }

    /// <summary>On the Music tab a long line wraps to two lines and the island grows a little.</summary>
    private void FitExpandedLyric()
    {
        bool two = MeasureText(LyricCurrent, LyricCurrent.Text) > 440 - 2;
        if (two == _lyricTwoLines) return;
        _lyricTwoLines = two;
        MusicTab.Height = TabHeight(Tab.Music) - 76;
        if (_state == IslandState.Expanded && _tab == Tab.Music)
            AnimateIslandSize(TargetSize(IslandState.Expanded), bigMove: false);
    }

    private void SlideIn(FrameworkElement el)
    {
        var tt = new TranslateTransform();
        el.RenderTransform = tt;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var d = TimeSpan.FromMilliseconds(Dur(300));
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, d) { EasingFunction = ease });
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
    }

    // =====================================================================================
    // media
    // =====================================================================================

    private void OnMediaChanged()
    {
        bool has = _media.HasSession && !string.IsNullOrEmpty(_media.Title);
        SwapText(TitleText, has ? _media.Title : Loc.T("music.nothing"));
        SwapText(ArtistText, has ? _media.Artist : Loc.T("music.hint"));
        SourceText.Text = _media.SourceName;
        SourceButton.Visibility = _media.HasSession ? Visibility.Visible : Visibility.Collapsed;

        SwapText(HomeMusicTitle, has ? _media.Title : Loc.T("music.nothing.short"));
        SetEmojiText(HomeMusicSub, has ? (_media.IsPlaying ? _media.Artist : Loc.T("music.paused")) : "—");
        HomeMusicPlay.Visibility = _media.HasSession ? Visibility.Visible : Visibility.Collapsed;

        Brush art = _media.Art != null
            ? new ImageBrush(_media.Art) { Stretch = Stretch.UniformToFill }
            : new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A));
        bool newArt = !ReferenceEquals(_media.Art, _artShown); // (the cover often arrives a moment after the title)
        _artShown = _media.Art;
        SwapArt(CompactArt, art, newArt);
        SwapArt(ExpandedArt, art, newArt, pop: true);
        SwapArt(HomeMusicArt, _media.Art != null ? art : new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255)), newArt);

        SetMusicAccent(_media.ArtColor ?? ColorUtil.Fallback);
        if (has && _media.Art == null) _ = FillArtFromSpotifyAsync(); // (Windows gave no cover: Spotify's own, if it's Spotify)
        if (_spTimer != null)
        {
            UpdateSpotifyControls();
            _ = PollSpotifyAsync();
        }
        ApplyMusicAccent();

        string key = has ? _media.Artist + "|" + _media.Title : "";
        if (key != _trackKey)
        {
            _trackKey = key;
            _titleUntil = has ? DateTime.UtcNow.AddSeconds(TitleSeconds) : default;
            LoadLyrics();
        }
        UpdateState();
    }

    private void OnPlaybackChanged()
    {
        string glyph = _media.IsPlaying ? "\uE769" : "\uE768";
        SwapGlyph(PlayButton, glyph);
        SwapGlyph(HomeMusicPlay, glyph);
        UpdateEyeColor();
        bool has = _media.HasSession && !string.IsNullOrEmpty(_media.Title);
        SetEmojiText(HomeMusicSub, has ? (_media.IsPlaying ? _media.Artist : Loc.T("music.paused")) : "—");
        UpdateState();
    }

    // =====================================================================================
    // lyrics
    // =====================================================================================

    private async void LoadLyrics()
    {
        _lyricsCts?.Cancel();
        _lines = null;
        _lineIdx = int.MinValue;
        _lyricsLoading = false;

        if (!S.LyricsEnabled || string.IsNullOrWhiteSpace(_media.Title)) return;

        var cts = new CancellationTokenSource();
        _lyricsCts = cts;
        _lyricsLoading = true;
        string title = _media.Title, artist = _media.Artist, album = _media.Album;
        try
        {
            await Task.Delay(400, cts.Token);
            var lines = await _lyrics.GetAsync(title, artist, album, _media.Duration, cts.Token);
            if (cts.IsCancellationRequested) return;
            _lines = lines;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return; // (another song: it's that one's turn)
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
        if (_lyricsCts == cts)
        {
            _lyricsLoading = false;
            _lineIdx = int.MinValue;
            _ = PrefetchLyrics(cts.Token);
        }
    }

    /// <summary>
    /// With Spotify connected: the next songs in its queue get their lyrics fetched now, one after another, so they show
    /// at once when the song starts. Only ones not saved yet; stops when the song changes (the next one starts its own).
    /// </summary>
    private async Task PrefetchLyrics(CancellationToken ct)
    {
        if (!S.LyricsEnabled || !Spotify.IsConnected) return;
        try
        {
            var queue = await Spotify.QueueAsync();
            foreach (var next in queue.Where(q => q.Name.Length > 0).Take(3))
            {
                if (ct.IsCancellationRequested) return;
                if (_lyrics.IsKnown(next.Name, next.Artists)) continue;
                try
                {
                    await _lyrics.GetAsync(next.Name, next.Artists, next.Album, next.Duration, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex) when (ex is TimeoutException or System.Net.Http.HttpRequestException)
                {
                    // (the site is slow now: this one is tried again when it plays)
                }
            }
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    private void UpdateLyrics(TimeSpan pos)
    {
        int idx = -1;
        if (_lines != null)
        {
            var t = pos + TimeSpan.FromMilliseconds(250);
            for (int i = 0; i < _lines.Count && _lines[i].Time <= t; i++) idx = i;
        }
        bool has = _media.HasSession && !string.IsNullOrEmpty(_media.Title);
        bool titleWindow = has && DateTime.UtcNow < _titleUntil;
        if (idx == _lineIdx && titleWindow == _titleWindowShown) return;
        _lineIdx = idx;
        _titleWindowShown = titleWindow;

        string fallback = has ? (string.IsNullOrEmpty(_media.Artist) ? _media.Title : $"{_media.Title} — {_media.Artist}") : "";
        string current, next, compact;

        if (!has)
        {
            current = next = compact = "";
        }
        else if (!S.LyricsEnabled)
        {
            current = "♪";
            next = Loc.T("lyrics.off");
            compact = fallback;
        }
        else if (_lines == null)
        {
            current = "♪";
            next = _lyricsLoading ? Loc.T("lyrics.loading") : Loc.T("lyrics.none");
            compact = fallback;
        }
        else
        {
            current = idx >= 0 ? LineText(idx) : "♪";
            next = idx + 1 < _lines.Count ? LineText(idx + 1) : "";
            compact = idx >= 0 && current != "♪" ? current : fallback;
        }

        // no line being sung right now (intro, solo, instrumental): little eyes swaying instead of the title
        bool instrumental = has && S.LyricsEnabled && _lines != null && !(idx >= 0 && current != "♪");
        // a new song first shows its name for a few seconds; a lyric line that starts earlier replaces it
        if (instrumental && titleWindow) instrumental = false;
        if (instrumental) compact = "";
        if (instrumental != _compactInstrumental)
        {
            _compactInstrumental = instrumental;
            if (PanelMode == CompactMode.Music) ShowCompactFace(instrumental && !_islandFaceBlocked);
        }

        // no lyrics for this song (or lyrics off): the cover takes their room, a poster (while still searching, the usual layout)
        bool poster = has && (!S.LyricsEnabled || _lines == null && !_lyricsLoading);
        if (poster != _musicPoster) SetMusicPoster(poster, animate: _state == IslandState.Expanded && _tab == Tab.Music);
        if (poster) _posterNote!.Text = Loc.T(S.LyricsEnabled ? "lyrics.none.short" : "lyrics.off");

        LyricNext.Text = next;
        if (current != _lyricShown)
        {
            _lyricShown = current;
            LyricCurrent.Text = current;
            SlideIn(LyricCurrent);
            FitExpandedLyric();
        }
        _musicCompactText = compact;
        _musicTitleText = fallback;
        if (PanelMode == CompactMode.Music) SetCompactText(MusicCompactShown);
    }

    private string LineText(int i) => string.IsNullOrWhiteSpace(_lines![i].Text) ? "♪" : _lines[i].Text;

    // =====================================================================================
    // Claude
    // =====================================================================================

    // ---- a song without lyrics: the cover grows into the lyrics' room ("pôster"), a small note under the artist
    private bool _musicPoster;
    private TextBlock? _posterNote;
    private const double PosterArt = 150, NormalArt = 96, NormalArtRow = 106;

    private void SetMusicPoster(bool on, bool animate)
    {
        _musicPoster = on;
        if (_posterNote == null && TitleText.Parent is StackPanel texts)
        {
            _posterNote = new TextBlock { FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromArgb(0x77, 255, 255, 255)), Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            texts.Children.Add(_posterNote);
        }
        var lyrics = (FrameworkElement)LyricCurrent.Parent;
        // the art row takes the lyrics' row (the page keeps its height: the bar and the buttons stay where they are)
        double room = MusicTab.ActualHeight > 0 ? MusicTab.ActualHeight : MusicTab.Height;
        double artRow = on && room > 0 ? Math.Max(NormalArtRow, room - MusicTab.RowDefinitions[2].Height.Value - MusicTab.RowDefinitions[3].Height.Value) : NormalArtRow;
        double art = on ? Math.Min(PosterArt, artRow - 8) : NormalArt;
        MusicTab.RowDefinitions[0].Height = new GridLength(artRow);
        lyrics.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _posterNote!.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        TitleText.FontSize = on ? 24 : 20;
        ExpandedArt.CornerRadius = new CornerRadius(on ? 18 : 14);
        var time = TimeSpan.FromMilliseconds(animate ? Dur(380) : 0);
        var ease = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut };
        foreach (var dp in new[] { WidthProperty, HeightProperty })
            ExpandedArt.BeginAnimation(dp, animate ? new DoubleAnimation(art, time) { EasingFunction = ease } : null);
        if (!animate) ExpandedArt.Width = ExpandedArt.Height = art;
    }

    private void BuildSteps()
    {
        for (int i = 0; i < 4; i++)
        {
            ClaudeSteps.ColumnDefinitions.Add(new ColumnDefinition());
            var track = new Border
            {
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)),
                Margin = new Thickness(i == 0 ? 0 : 4, 0, i == 3 ? 0 : 4, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            var fill = new Border
            {
                CornerRadius = new CornerRadius(1.5),
                Background = Brushes.White,
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = new ScaleTransform(0, 1)
            };
            track.Child = fill;
            var label = new TextBlock
            {
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(0x77, 255, 255, 255)),
                Margin = new Thickness(i == 0 ? 0 : 4, 8, 0, 0)
            };
            var cell = new Grid();
            cell.Children.Add(track);
            cell.Children.Add(label);
            Grid.SetColumn(cell, i);
            ClaudeSteps.Children.Add(cell);
            _stepFills[i] = fill;
            _stepLabels[i] = label;
        }
    }

    private void OnClaudeChanged()
    {
        var c = _claude.Active;
        bool working = c is { IsWorking: true };
        HeaderClaudeDot.Visibility = working || c?.NeedsAttention == true ? Visibility.Visible : Visibility.Collapsed;
        HeaderClaudeDot.Fill = c?.NeedsAttention == true ? (Brush)FindResource("ClaudeOrange") : (Brush)FindResource("ClaudeOrange");

        // Idle eyes turn orange while Claude waits for you (the discreet indicator).
        UpdateEyeColor();

        if (_compactMode != CompactMode.None) ConfigureCompact();
        if (_tab == Tab.Claude) RefreshClaudeTab();
        UpdateHomeLive();
        UpdateState();
    }

    private void OnClaudeDone(ClaudeSession s)
    {
        if (!_claude.AnyWorking) NavDone(Tab.Claude); // the check only when Claude is really done (no other session busy)
        string dur = FormatTimer(s.Elapsed);
        Happy();
        ClaudeFaceDone();
        if (_podShown && _podKind == PodKind.Claude) PodDone();
        else ShowTransient(CompactMode.ClaudeDone, Loc.T("claude.done.compact"), dur, 3.2);
        SoundService.Play(Sfx.Done);
        if (S.ClaudeWindowsNotifications)
            App.Notify(Loc.T("claude.done.title"), $"{s.Project} · {dur}" + (s.Prompt.Length > 0 ? $"\n{s.Prompt}" : ""));
    }

    private void OnClaudeAttention(ClaudeSession s)
    {
        FaceReact(Mood.Worried, 3);
        if (!ClaudePodWanted(includeDone: false)) ShowTransient(CompactMode.ClaudeAttention, Loc.T("claude.attention.compact"), "", 6);
        SoundService.Play(Sfx.Attention);
        if (S.ClaudeWindowsNotifications)
            App.Notify(Loc.T("claude.attention.title"), s.AttentionMessage);
    }

    private string ClaudeShortStatus(ClaudeSession c)
    {
        if (c.NeedsAttention) return Loc.T("claude.attention.compact");
        string detail = c.Detail;
        return c.Phase switch
        {
            ClaudePhase.Thinking => Loc.T("claude.thinking"),
            ClaudePhase.Reading => Loc.F("claude.reading", detail),
            ClaudePhase.Editing => Loc.F("claude.editing", detail),
            ClaudePhase.Testing => Loc.T("claude.testing"),
            ClaudePhase.Running => Loc.F("claude.running", detail),
            ClaudePhase.Done => Loc.T("claude.finished"),
            _ => Loc.T("claude.idle")
        };
    }

    private string ClaudeLongStatus(ClaudeSession c)
    {
        if (c.NeedsAttention)
            return Loc.T("claude.attention.compact") + (c.AttentionMessage.Length > 0 ? " · " + c.AttentionMessage : "");
        string phase = c.Phase switch
        {
            ClaudePhase.Thinking => Loc.T("claude.thinking"),
            ClaudePhase.Reading => Loc.T("claude.phase.reading"),
            ClaudePhase.Editing => Loc.T("claude.phase.editing"),
            ClaudePhase.Testing => Loc.T("claude.testing"),
            ClaudePhase.Running => Loc.T("claude.phase.running"),
            ClaudePhase.Done => Loc.T("claude.finished"),
            _ => Loc.T("claude.idle")
        };
        if (c.StepCount > 0 && c.Phase != ClaudePhase.Done)
            phase += " · " + Loc.F("claude.stepof", c.StepIndex, c.StepCount);
        return phase;
    }

    private void RefreshClaudeTab()
    {
        var c = _claude.Active;
        bool showActive = c != null && (c.IsWorking || c.NeedsAttention ||
                                         (c.TaskEnd != null && (DateTime.Now - c.TaskEnd.Value).TotalMinutes < 3));

        FadeVisible(ClaudeActive, showActive, rise: 0);
        FadeVisible(ClaudeIdle, !showActive, rise: 0);

        if (!showActive || c == null)
        {
            int jobs = _claude.JobsToday;
            ClaudeJobsBig.Text = jobs.ToString();
            ClaudeJobsSub.Text = jobs == 1 ? Loc.T("claude.jobtoday") : Loc.T("claude.jobstoday");
            bool connected = ClaudeHooks.IsInstalled;
            ClaudeConnectButton.Visibility = connected && !ClaudeHooks.PointsElsewhere ? Visibility.Collapsed : Visibility.Visible;
            ClaudeConnectText.Text = connected ? Loc.T("claude.reconnect") : Loc.T("claude.connect");

            ClaudeRecentList.Children.Clear();
            if (_claude.Recent.Count == 0)
            {
                ClaudeRecentList.Children.Add(new TextBlock
                {
                    Text = connected ? Loc.T("claude.norecent") : Loc.T("claude.notconnected"),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromArgb(0x88, 255, 255, 255)),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            foreach (var job in _claude.Recent.GetRange(0, Math.Min(5, _claude.Recent.Count))) // (3.0: the same 5 at the top and on a side)
                ClaudeRecentList.Children.Add(RecentRow(job));
            UpdateClaudeWeek();
            return;
        }

        ClaudeProject.Text = c.Project;
        ClaudeStatus.Text = ClaudeLongStatus(c);
        ClaudeStatus.Foreground = c.NeedsAttention ? (Brush)FindResource("ClaudeOrange") : new SolidColorBrush(Color.FromArgb(0xB3, 255, 255, 255));
        UpdateClaudeTimer();
        UpdateClaudeRing(c);

        // open where the session lives; a question waiting for permission takes the right side
        ClaudeOpenText.Text = Loc.T("claude.open");
        var ask = c.Ask;
        FadeVisible(ClaudeAskCard, ask != null, rise: 8);
        if (ask != null)
        {
            ClaudeAskTool.Text = ask.Tool.Contains("__") ? ask.Tool[(ask.Tool.LastIndexOf("__", StringComparison.Ordinal) + 2)..] : ask.Tool;
            ClaudeAskWants.Text = Loc.T("claude.ask.wants");
            ClaudeAskMore.Text = c.Asks.Count > 1 ? Loc.F("claude.ask.more", c.Asks.Count - 1) : "";
            ClaudeAskWhat.Text = ask.Summary.Length > 0 ? ask.Summary : ask.Tool;
            ClaudeAskWhat.ToolTip = ask.Summary.Length > 60 ? ask.Summary : null;
            ClaudeAllowText.Text = Loc.T("claude.ask.allow");
            ClaudeDenyText.Text = Loc.T("claude.ask.deny");
        }

        var edit = ask == null ? c.LastEdit : null;
        FadeVisible(ClaudeFileCard, edit != null, rise: 8);
        if (edit != null)
        {
            ClaudeLang.Text = edit.Lang;
            ClaudeFile.Text = edit.FileName;
            ClaudeFileState.Text = c.IsWorking && c.Phase == ClaudePhase.Editing ? Loc.T("claude.beingedited") : Loc.T("claude.edited");
            ClaudeDiff.Children.Clear();
            for (int i = 0; i < edit.Lines.Length; i++) ClaudeDiff.Children.Add(DiffRow(i + 1, edit.Lines[i]));
        }

        // Read / Edit / Test / Done
        ClaudePhase[] phases = { ClaudePhase.Reading, ClaudePhase.Editing, ClaudePhase.Testing, ClaudePhase.Done };
        for (int i = 0; i < 4; i++)
        {
            bool seen = c.PhasesSeen.Contains(phases[i]);
            bool current = c.IsWorking && (c.Phase == phases[i] || (phases[i] == ClaudePhase.Reading && c.Phase == ClaudePhase.Running));
            double target = current ? 0.55 : seen ? 1 : 0;
            var scale = (ScaleTransform)_stepFills[i].RenderTransform;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(target, TimeSpan.FromMilliseconds(Dur(450))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            _stepFills[i].Background = phases[i] == ClaudePhase.Done && seen
                ? new SolidColorBrush(Color.FromRgb(0x5E, 0xD6, 0x7D))
                : Brushes.White;
            if (phases[i] == ClaudePhase.Done && seen) Glow(_stepFills[i], Color.FromRgb(0x5E, 0xD6, 0x7D)); else NoGlow(_stepFills[i]);
            LoopWhileVisible(_stepFills[i], _stepFills[i], OpacityProperty,
                current ? new DoubleAnimation(1, 0.45, TimeSpan.FromSeconds(0.7)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever } : null);
            if (!current) _stepFills[i].Opacity = 1;
            _stepLabels[i].Foreground = new SolidColorBrush(current || seen ? Colors.White : Color.FromArgb(0x66, 255, 255, 255));
        }
    }

    private void UpdateClaudeTimer()
    {
        var c = _claude.Active;
        if (c != null) ClaudeTimer.Text = FormatTimer(c.Elapsed);
    }

    private static UIElement DiffRow(int n, string code)
    {
        var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var mono = new FontFamily("Cascadia Mono, Consolas");
        var num = new TextBlock { Text = n.ToString(), FontFamily = mono, FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(0x66, 255, 255, 255)), TextAlignment = TextAlignment.Right };
        var plus = new TextBlock { Text = "+", FontFamily = mono, FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0x5E, 0xD6, 0x7D)), Margin = new Thickness(4, 0, 0, 0) };
        var text = new TextBlock { FontFamily = mono, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis };
        foreach (var run in SyntaxRuns(code)) text.Inlines.Add(run);
        Grid.SetColumn(plus, 1);
        Grid.SetColumn(text, 2);
        g.Children.Add(num);
        g.Children.Add(plus);
        g.Children.Add(text);
        return g;
    }

    /// <summary>Tiny highlighter: strings orange, tags/keywords blue, the rest light.</summary>
    private static IEnumerable<System.Windows.Documents.Run> SyntaxRuns(string code)
    {
        var plain = new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE7));
        var str = new SolidColorBrush(Color.FromRgb(0xF2, 0x8B, 0x6E));
        var kw = new SolidColorBrush(Color.FromRgb(0x6C, 0xC6, 0xFF));
        var matches = System.Text.RegularExpressions.Regex.Matches(code,
            "(\"[^\"]*\"?|'[^']*'?)|(</?[A-Za-z][\\w:.]*|\\b(?:public|private|protected|internal|class|void|var|const|let|function|return|if|else|for|foreach|while|new|using|import|from|export|static|async|await|def|string|int|bool|true|false|null)\\b)");
        int last = 0;
        foreach (System.Text.RegularExpressions.Match m in matches)
        {
            if (m.Index > last) yield return new System.Windows.Documents.Run(code[last..m.Index]) { Foreground = plain };
            yield return new System.Windows.Documents.Run(m.Value) { Foreground = m.Groups[1].Success ? str : kw };
            last = m.Index + m.Length;
        }
        if (last < code.Length) yield return new System.Windows.Documents.Run(code[last..]) { Foreground = plain };
    }

    private UIElement RecentRow(ClaudeJob job)
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var check = new Grid { Width = 14, Height = 14, Margin = new Thickness(0, 0, 7, 0) };
        check.Children.Add(new Ellipse { Fill = new SolidColorBrush(Color.FromRgb(0x34, 0xC7, 0x59)) });
        check.Children.Add(new TextBlock
        {
            Text = "\uE73E",
            FontFamily = (FontFamily)FindResource("IconFont"),
            FontSize = 8,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        var text = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(job.Prompt) ? job.Project : job.Prompt,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var time = new TextBlock
        {
            Text = FormatClock(job.Finished),
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromArgb(0x88, 255, 255, 255)),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(time, 2);
        g.Children.Add(check);
        g.Children.Add(text);
        g.Children.Add(time);
        return g;
    }

    private void ClaudeConnect_Click(object sender, RoutedEventArgs e) => App.OpenSettings("claude");

    private bool _simulatingClaude;

    /// <summary>
    /// Plays a fake Claude task through every stage (from the settings "Simulate" button):
    /// thinking, reading, editing, running a command, testing, asking for permission, then done.
    /// </summary>
    public async void SimulateClaudeTask()
    {
        if (_simulatingClaude) return;
        _simulatingClaude = true;
        try
        {
            const string sid = "\"session_id\":\"notchy-demo\",\"cwd\":\"C:/Projetos/Notchy\"";
            void Send(string body) => _claude.Inject("{" + sid + "," + body + "}");
            const int stage = 3500;

            // thinking
            Send("\"hook_event_name\":\"UserPromptSubmit\",\"prompt\":\"Demonstração do Notchy\"");
            Send("\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"TodoWrite\",\"tool_input\":{\"todos\":[{\"status\":\"in_progress\"},{\"status\":\"pending\"},{\"status\":\"pending\"}]}");
            await Task.Delay(stage);
            // reading
            Send("\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Read\",\"tool_input\":{\"file_path\":\"C:/Projetos/Notchy/App.xaml\"}");
            await Task.Delay(stage);
            // editing
            Send("\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"TodoWrite\",\"tool_input\":{\"todos\":[{\"status\":\"completed\"},{\"status\":\"in_progress\"},{\"status\":\"pending\"}]}");
            Send("\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Edit\",\"tool_input\":{\"file_path\":\"C:/Projetos/Notchy/Island.cs\",\"new_string\":\"public class Island\\n{\\n    public string Name = \\\"Notchy\\\";\"}");
            await Task.Delay(stage);
            // running a command
            Send("\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"git status\"}");
            await Task.Delay(stage);
            // testing
            Send("\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"TodoWrite\",\"tool_input\":{\"todos\":[{\"status\":\"completed\"},{\"status\":\"completed\"},{\"status\":\"in_progress\"}]}");
            Send("\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"dotnet test\"}");
            await Task.Delay(stage);
            // asking for permission
            Send("\"hook_event_name\":\"Notification\",\"message\":\"Claude needs your permission to use Bash\"");
            await Task.Delay(stage + 1000);
            // allowed: one more step, then done
            Send("\"hook_event_name\":\"PostToolUse\",\"tool_name\":\"Bash\"");
            Send("\"hook_event_name\":\"PreToolUse\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"git commit\"}");
            await Task.Delay(1500);
            Send("\"hook_event_name\":\"Stop\"");
        }
        finally
        {
            _simulatingClaude = false;
        }
    }

    // =====================================================================================
    // focus
    // =====================================================================================

    private void OnFocusFinished(FocusMode finished)
    {
        NavDone(Tab.Focus);
        SoundService.Play(Sfx.FocusEnd);
        Happy();
        ShowTransient(CompactMode.FocusDone,
            finished == FocusMode.Focus ? Loc.T("focus.done") : Loc.T("focus.breakdone"), "", 6);
        if (S.ClaudeWindowsNotifications)
            App.Notify(Loc.T("tab.focus"), finished == FocusMode.Focus ? Loc.T("focus.done") : Loc.T("focus.breakdone"));
        UpdateFocusUi();
    }

    private void FocusPlay_Click(object sender, RoutedEventArgs e)
    {
        _focus.Toggle();
        UpdateFocusUi();
        e.Handled = true;
        UpdateState();
    }

    private void FocusReset_Click(object sender, RoutedEventArgs e)
    {
        _focus.Reset();
        UpdateFocusUi();
    }

    private void FocusSkip_Click(object sender, RoutedEventArgs e)
    {
        _focus.Skip();
        UpdateFocusUi();
    }

    // =====================================================================================
    // home
    // =====================================================================================

    private void UpdateHomeLive()
    {
        UpdateExtraCards();
        var c = _claude.Active;
        if (c is { IsWorking: true })
        {
            HomeClaudeBig.Text = FormatTimer(c.Elapsed);
            HomeClaudeSub.Text = ClaudeShortStatus(c);
            if (!HomeClaudeSpin.HasAnimatedProperties)
                HomeClaudeSpin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(2.4)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        else
        {
            int jobs = _claude.JobsToday;
            HomeClaudeBig.Text = jobs.ToString();
            HomeClaudeSub.Text = c?.NeedsAttention == true ? Loc.T("claude.attention.compact")
                : jobs == 1 ? Loc.T("claude.jobtoday") : Loc.T("claude.jobstoday");
            HomeClaudeSpin.BeginAnimation(RotateTransform.AngleProperty, null);
            HomeClaudeSpin.Angle = 0;
        }
    }

    private void HomeClaude_Click(object sender, RoutedEventArgs e) { _userTab = Tab.Claude; SelectTab(Tab.Claude, true); }
    private void HomeMusic_Click(object sender, RoutedEventArgs e) { _userTab = Tab.Music; SelectTab(Tab.Music, true); }
    private void HomeFocus_Click(object sender, RoutedEventArgs e) { _userTab = Tab.Focus; SelectTab(Tab.Focus, true); }

    // =====================================================================================
    // volume
    // =====================================================================================

    private void PollVolume()
    {
        if (!_audio.TryGet(out float vol, out bool mute)) return;

        bool changed = _lastVol >= 0 && (Math.Abs(vol - _lastVol) > 0.004 || mute != _lastMute);
        if (changed && S.VolumeOsd && !VolumeSlider.IsDragging && _state != IslandState.Expanded)
        {
            if (_levelKind != LevelKind.Volume) SetDeviceListOpen(false);
            ShowVolumeLevel(vol, mute);
            _volumeOsdUntil = DateTime.UtcNow.AddSeconds(_hiddenForFullscreen ? 1.2 : 1.6);
            OsdHider.HideWindowsOsd();
        }

        _lastVol = vol;
        _lastMute = mute;
        if (_levelKind == LevelKind.Volume && !_levelDragging) ShowVolumeLevel(vol, mute);

        // Music tab: the slider controls only the playing app (Spotify...), like the Volume Mixer.
        // With the Spotify integration, the slider shows Spotify's own volume instead (PollSpotifyAsync).
        if (SpotifyActive && _spState is { SupportsVolume: true }) return;
        string app = _media.SourceProcess;
        bool appVol = _audio.TryGetApp(app, out float av, out bool am);
        if (!appVol)
        {
            av = vol;
            am = mute;
        }
        if (!VolumeSlider.IsDragging) VolumeSlider.Value = am ? 0 : av;
        SetMuteGlyph(av, am);
        MuteButton.ToolTip = appVol ? Loc.F("music.appvolume", _media.SourceName) : null;
    }

    /// <summary>The Music tab's speaker icon, swapped only when it changes (a new content rebuilds the button and redraws the island ~5 times a second).</summary>
    private void SetMuteGlyph(float vol, bool mute)
    {
        string glyph = VolumeGlyph(vol, mute);
        if (MuteButton.Content as string != glyph) MuteButton.Content = glyph;
    }

    private static string VolumeGlyph(float vol, bool mute) =>
        ((char)(mute || vol <= 0.001 ? 0xE74F : vol < 0.34 ? 0xE993 : vol < 0.67 ? 0xE994 : 0xE995)).ToString();

    /// <summary>Music tab slider: the playing app's own volume when it has an audio session, else the system's.</summary>
    private void SetMusicVolume(double value)
    {
        if (TrySetSpotifyVolume(value)) return; // Spotify's own volume bar (Web API)
        string app = _media.SourceProcess;
        if (_audio.TryGetApp(app, out _, out _)) _audio.SetApp(app, (float)value);
        else SetVolume(value);
    }

    private void SetVolume(double value)
    {
        _audio.SetVolume((float)value);
        _lastVol = (float)value;
        _lastMute = false;
    }

    // =====================================================================================
    // input
    // =====================================================================================

    private void Island_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_placeDragging) return; // (being carried: it doesn't open)
        if (DateTime.UtcNow < _ignoreHoverUntil) return; // a notification was just dismissed right here
        if (_holdOpenAfterPill && ReferenceEquals(sender, Island))
        {
            // back on the island after dismissing a pill: from here on, leaving it closes it as usual
            _holdOpenAfterPill = false;
            if (S.Open == OpenMode.Hover) _hoverActive = true;
            else _clickOpened = true;
        }
        RememberForeground();
        if (_chatPinned && !_draggingEyes)
        {
            // hand over from "pinned after a capture" to "mouse is on it" with no gap, so it doesn't blink shut
            if (S.Open == OpenMode.Hover) _hoverActive = true;
            else _clickOpened = true;
            UnpinChat();
        }
        // the volume pop-up stays a pop-up under the mouse (output menu, drag the bar) instead of opening the island
        if (_state == IslandState.Volume && _forcedState == null)
        {
            _volHover = true;
            return;
        }
        _hoverRequested = true;
        PaceLoop(); // back to the screen's pace now: a timer waiting on an idle window can lag
        _keepOpenArea = null;
        _hoverTimer.Stop();
        if (S.Open == OpenMode.Click) return;
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(60); // just enough to ignore the mouse passing by the top of the screen
        _hoverTimer.Start();
    }

    private Rect? _keepOpenArea;

    /// <summary>
    /// Switching tabs resizes the island; if the new tab is smaller the mouse can end up outside it without
    /// moving. Until the mouse leaves the area the island had before the switch, that doesn't count as leaving.
    /// </summary>
    private void RememberKeepOpenArea()
    {
        if (Island.ActualWidth < 1) return;
        var r = Island.TransformToAncestor(this).TransformBounds(new Rect(0, _topHidden, Island.ActualWidth, Island.ActualHeight - _topHidden));
        // a moment ago the island may have been bigger still (quick switches): keep the union
        _keepOpenArea = _keepOpenArea is Rect prev ? Rect.Union(prev, r) : r;
    }

    private bool CursorInKeepOpenArea()
    {
        if (_keepOpenArea is not Rect r || _state != IslandState.Expanded) return false;
        Native.GetCursorPos(out var p);
        var pt = PointFromScreen(new Point(p.X, p.Y));
        r.Inflate(6, 6);
        if (r.Contains(pt)) return true;
        _keepOpenArea = null; // it moved away: back to normal
        return false;
    }

    private void Island_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_ignoreHoverTillLeave)
        {
            // off the island after opening a notification: back on it is on purpose, it opens right away
            _ignoreHoverTillLeave = false;
            _ignoreHoverUntil = DateTime.MinValue;
        }
        if (_volHover)
        {
            _volHover = false;
            if (_outMenuOpen?.IsOpen != true) _volumeOsdUntil = DateTime.UtcNow.AddSeconds(1.5);
        }
        _hoverRequested = false;
        _hoverTimer.Stop();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(450);
        _hoverTimer.Start();
    }

    private void Island_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_ring != null)
        {
            // a click on the ringing island (not on its buttons): stop it and open the Relógio tab
            SoundService.Play(Sfx.Click);
            StopRing();
            _userTab = Tab.Clock;
        }
        if (_state == IslandState.Expanded) return;
        // a click on the earbuds / low battery island opens Dispositivos
        bool toDevices = _state == IslandState.Compact && _compactMode is CompactMode.Buds or CompactMode.BudsLow && _devices.Count > 0;
        // the volume pop-up is all controls (the level, the device button, the output list)
        if (_state == IslandState.Volume) return;
        if (S.Open == OpenMode.Click)
        {
            _clickOpened = true;
            UpdateState();
        }
        else
        {
            _hoverTimer.Stop();
            _hoverActive = true;
            UpdateState();
        }
        if (toDevices && _state == IslandState.Expanded) OpenDevicesPage();
    }

#if DEBUG
    private bool _testCursorOverIsland; // (tests: as if the mouse were on the island)
#endif

    private void Collapse()
    {
        _holdOpenAfterPill = false;
        _hoverActive = false;
        _clickOpened = false;
        _forcedState = null;
        UpdateState();
    }

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await _media.TogglePlayPauseAsync();
    }

    private async void Next_Click(object sender, RoutedEventArgs e) => await _media.NextAsync();
    private async void Prev_Click(object sender, RoutedEventArgs e) => await _media.PreviousAsync();
    private void Source_Click(object sender, RoutedEventArgs e)
    {
        if (SpotifyActive) _ = OpenSpotifyDevicesAsync();
        else _media.ActivateSourceApp();
    }
    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        if (TryToggleSpotifyMute()) return;
        string app = _media.SourceProcess;
        if (_audio.TryGetApp(app, out _, out _)) _audio.ToggleAppMute(app);
        else _audio.ToggleMute();
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        SoundService.Play(Sfx.Click);
        SetMoreOpen(!_moreOpen); // Configurações / Sair as pills in the header
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string key, string glyph, Action action, Brush? color = null)
        {
            var mi = new MenuItem { Tag = key, Header = Loc.T(key), Icon = new TextBlock { Text = glyph, FontSize = 12 } };
            if (color != null) mi.Foreground = color;
            mi.Click += (_, _) => action();
            return mi;
        }

        menu.Items.Add(Item("menu.settings", "\uE713", () => App.OpenSettings()));
        menu.Items.Add(Item("menu.foldin", "\uE70E", Collapse));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("menu.quit", "\uE7E8", () => Application.Current.Shutdown(), new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B))));

        menu.Opened += (_, _) => RaisePopup(menu);
        menu.Closed += (_, _) =>
        {
            // While the menu was open it held the mouse, so WPF thinks the pointer left the island.
            // Ask where the cursor really is instead, so the island doesn't close and re-open.
            bool over = CursorOverIsland();
            _hoverTimer.Stop();
            _hoverRequested = over;
            _hoverActive = over && S.Open == OpenMode.Hover;
            if (over && S.Open == OpenMode.Click) _clickOpened = true;
            if (!over) _clickOpened = false;
            UpdateState();
        };
        return menu;
    }

    /// <summary>True if the mouse cursor is really over the visible island right now.</summary>
    private bool CursorOverIsland()
    {
#if DEBUG
        if (_testCursorOverIsland) return true;
#endif
        try
        {
            Native.GetCursorPos(out var p);
            var local = Island.PointFromScreen(new Point(p.X, p.Y));
            return local.X >= 0 && local.X <= Island.ActualWidth &&
                   local.Y >= _topHidden - 1 && local.Y <= Island.ActualHeight + 2;
        }
        catch
        {
            return Island.IsMouseOver;
        }
    }

    // =====================================================================================
    // helpers
    // =====================================================================================

    private static string Format(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    private static string FormatTimer(TimeSpan t) => Format(TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, t.TotalSeconds) - 0.0001)));

    // =====================================================================================
    // debug snapshot  (Notchy.exe --snapshot <folder>)
    // =====================================================================================

    private IslandState? _forcedState;

#if DEBUG
    /// <summary>Test: after a short wait, saves a picture of the whole window (on a purple backdrop) as &lt;folder&gt;/&lt;name&gt;.png.</summary>
    private async Task ShotAsync(string folder, string name, int wait, FrameworkElement? root = null)
    {
        await Task.Delay(wait);
        root ??= (FrameworkElement)Content;
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth * 2, (int)root.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x5B, 0x2A, 0x86)), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        picture.Render(back);
        picture.Render(root);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
        using var file = System.IO.File.Create(System.IO.Path.Combine(folder, name + ".png"));
        png.Save(file);
    }

    /// <summary>Snapshot tests: the first visible element under <paramref name="root"/> that passes <paramref name="ok"/>.</summary>
    private static T? TestFind<T>(DependencyObject root, Func<T, bool> ok) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t && ok(t) && (t is not UIElement u || u.IsVisible)) return t;
            if (TestFind(c, ok) is T found) return found;
        }
        return null;
    }

    /// <summary>Snapshot tests: a click (mouse up) on the nearest clickable Border from <paramref name="from"/> up.</summary>
    private static bool TestClick(DependencyObject? from)
    {
        for (var d = from; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is Border { Cursor: not null } b && b.Cursor == Cursors.Hand)
            {
                b.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
                return true;
            }
        return false;
    }

    /// <summary>
    /// Only the paste from Copiados (NOTCHY_PASTETEST, quick): the real shortcut, a real Enter, into a test window and into
    /// Explorer's search box. The saved history is left alone.
    /// </summary>
    private async Task PasteTestAsync(string folder)
    {
        string log = System.IO.Path.Combine(folder, "paste.txt");
        int fails = 0;
        void Check(string what, bool ok, string got)
        {
            if (!ok) fails++;
            System.IO.File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}: {got}" + Environment.NewLine);
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        var saved = _clip.Items.ToList();
        _clip.DontSave = true;
        _clip.Items.Clear();
        bool wasPaused = S.ClipPaused;
        S.ClipPaused = false;
        System.Windows.Clipboard.SetText("https://github.com/notchy/notchy");
        await Task.Delay(600);
        Check("link no histórico", _clip.Items.FirstOrDefault()?.Kind == ClipKind.Link, $"{_clip.Items.Count} itens");

        var hk = KeyboardHook.Parse(S.ClipHotkey)!.Value;
        var hkKeys = new (uint mod, byte vk)[] { (KeyboardHook.ModWin, 0x5B), (KeyboardHook.ModCtrl, 0x11), (KeyboardHook.ModAlt, 0x12), (KeyboardHook.ModShift, 0x10) }
            .Where(m => (hk.mods & m.mod) != 0).Select(m => m.vk).Append((byte)hk.vk).ToList();
        string Value(System.Windows.Automation.AutomationElement? el)
        {
            try { return el != null && el.TryGetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern, out var p) ? ((System.Windows.Automation.ValuePattern)p).Current.Value : "(sem valor)"; }
            catch (Exception e) { return e.GetType().Name; }
        }
        // the shortcut over the window in front, ↵ held a moment like a real press, then what landed in the box
        async Task PasteInto(string name, IntPtr window)
        {
            for (int i = 0; i < 30 && window != IntPtr.Zero && !Native.IsForeground(window); i++) await Task.Delay(100);
            var box = await Task.Run(() => System.Windows.Automation.AutomationElement.FocusedElement);
            string boxName = box == null ? "(nada)" : await Task.Run(() => $"{box.Current.ControlType.ProgrammaticName} “{box.Current.Name}”");
            Check($"{name}: na frente com a caixa focada", window != IntPtr.Zero && box != null && Native.IsForeground(window), boxName);
            foreach (var k in hkKeys) keybd_event(k, 0, 0, UIntPtr.Zero);
            foreach (var k in Enumerable.Reverse(hkKeys)) keybd_event(k, 0, 2, UIntPtr.Zero);
            await Task.Delay(900);
            Check($"{name}: atalho abre por cima", _clipKeys && _clipTarget == window, $"teclado={_clipKeys} alvo certo={_clipTarget == window}");
            if (_clipKeys && _clipTarget == window)
            {
                keybd_event(0x0D, 0, 0, UIntPtr.Zero);
                await Task.Delay(110);
                keybd_event(0x0D, 0, 2, UIntPtr.Zero);
            }
            await Task.Delay(900);
            string typed = await Task.Run(() => Value(box));
            Check($"{name}: Enter cola na caixa", typed.Contains("github.com/notchy"), $"“{typed}”");
        }

        // a plain test window
        string ps1 = System.IO.Path.Combine(folder, "target.ps1");
        System.IO.File.WriteAllText(ps1, "Add-Type -AssemblyName System.Windows.Forms\n" +
            "$f = New-Object System.Windows.Forms.Form; $f.Text = 'Notchy teste'; $f.TopMost = $true; $f.Width = 420; $f.Height = 140\n" +
            "$t = New-Object System.Windows.Forms.TextBox; $t.Dock = 'Fill'; $t.Multiline = $false; $f.Controls.Add($t)\n" +
            "$timer = New-Object System.Windows.Forms.Timer; $timer.Interval = 12000; $timer.Add_Tick({ $f.Close() }); $timer.Start()\n" +
            "$f.Add_Shown({ $f.Activate(); $t.Focus() }); [void]$f.ShowDialog()\n");
        using (var other = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell", $"-NoProfile -ExecutionPolicy Bypass -File \"{ps1}\"") { UseShellExecute = false, CreateNoWindow = true })!)
        {
            IntPtr win = IntPtr.Zero;
            for (int i = 0; i < 40 && win == IntPtr.Zero; i++)
            {
                await Task.Delay(150);
                other.Refresh();
                win = other.MainWindowHandle;
            }
            await Task.Delay(400);
            await PasteInto("app de teste", win);
            if (win != IntPtr.Zero) Native.CloseWindow(win);
        }

        // Explorer's search box (Ctrl+E): with Enter down it gives the focus to the file list and drops the Ctrl+V
        var cabinet = new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ClassNameProperty, "CabinetWClass");
        int[] Cabinets() => System.Windows.Automation.AutomationElement.RootElement.FindAll(System.Windows.Automation.TreeScope.Children, cabinet)
            .Cast<System.Windows.Automation.AutomationElement>().Select(e => e.Current.NativeWindowHandle).ToArray();
        var openBefore = (await Task.Run(Cabinets)).ToHashSet();
        System.Diagnostics.Process.Start("explorer.exe", folder);
        IntPtr ex = IntPtr.Zero;
        for (int i = 0; i < 40 && ex == IntPtr.Zero; i++)
        {
            await Task.Delay(150);
            ex = new IntPtr((await Task.Run(Cabinets)).FirstOrDefault(h => !openBefore.Contains(h)));
        }
        for (int i = 0; i < 30 && ex != IntPtr.Zero && !Native.IsForeground(ex); i++) await Task.Delay(100);
        await Task.Delay(1200); // (Explorer draws the folder before the search box takes keys)
        keybd_event(0x11, 0, 0, UIntPtr.Zero); keybd_event(0x45, 0, 0, UIntPtr.Zero);
        keybd_event(0x45, 0, 2, UIntPtr.Zero); keybd_event(0x11, 0, 2, UIntPtr.Zero);
        await Task.Delay(700);
        await PasteInto("Explorer", ex);
        if (ex != IntPtr.Zero) Native.CloseWindow(ex);

        _clip.Items.Clear();
        _clip.Items.AddRange(saved);
        _clip.DontSave = false;
        S.ClipPaused = wasPaused;
        System.IO.File.AppendAllText(log, $"falhas: {fails}" + Environment.NewLine);
    }

    public async Task SnapshotAsync(string folder)
    {
        TypingSound.TestMuted = true;
        System.IO.Directory.CreateDirectory(folder);
        await Task.Delay(2500);
        // the notifications' tests alone (quick): straight to them, without the tour of every tab and setting before
        bool noticeTests = new[] { "NOTCHY_CHEVRONTEST", "NOTCHY_UNDOHERETEST", "NOTCHY_EMOJIMUSICTEST", "NOTCHY_BELLTEST", "NOTCHY_EMOJIPERFTEST", "NOTCHY_NOTIFCLEARTEST", "NOTCHY_TELEGRAMOPENTEST", "NOTCHY_TELEGRAMTWICETEST", "NOTCHY_BELLPERFTEST", "NOTCHY_STACKOPENTEST", "NOTCHY_BELLFRAMESTEST", "NOTCHY_BELLBURSTTEST", "NOTCHY_CHATCARDTEST" }
            .Any(v => Environment.GetEnvironmentVariable(v) == "1");
        string? settingsOnly = null; // (set further down; declared here so the jump below skips no declaration)
        if (noticeTests)
        {
            await Task.Delay(2500); // (the hello wave at start holds the island closed)
            goto NoticeTests;
        }
        // copying a code from its notification
        if (Environment.GetEnvironmentVariable("NOTCHY_CODETEST") == "1")
        {
            await Task.Delay(2500); // (the hello wave at start holds the island closed)
            await CodeTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        // the bell clicked with its page already open, and pages swapped quickly: the list must keep taking clicks; then every sound (quick)
        if (Environment.GetEnvironmentVariable("NOTCHY_BELLAGAINTEST") == "1")
        {
            await Task.Delay(2500); // (the hello wave at start holds the island closed)
            string alog = System.IO.Path.Combine(folder, "bellagain.txt");
            void ALog(bool ok, string what) => System.IO.File.AppendAllText(alog, $"{(ok ? "OK" : "FALHOU")}  {what}\n");
            _notices.History.Clear();
            for (uint i = 0; i < 6; i++) _notices.AddLocal(new Notice(i + 1, "WhatsApp", "", $"Pessoa {i}", $"Mensagem {i}", DateTime.Now.AddMinutes(-i), null, false));
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(1200);
            void ClickBell() => _bell.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            void Check(string what)
            {
                var page = _subPage.Children.Count == 1 ? _subPage.Children[0] as FrameworkElement : null;
                ALog(page != null && page.IsHitTestVisible && page.Opacity > 0.99 && ReferenceEquals(page, _noticesKept?.Page),
                    $"{what}: {_subPage.Children.Count} página(s), aceita cliques {page?.IsHitTestVisible}, opacidade {page?.Opacity:0.##}");
            }
            void Try(string what, Action act)
            {
                try { act(); }
                catch (Exception ex) { ALog(false, $"{what}: {ex.GetType().Name}"); }
            }
            Try("1º clique", ClickBell);
            await Task.Delay(700);
            Check("aberta");
            Try("2º clique", ClickBell);
            await Task.Delay(700);
            Check("sino de novo com a página aberta");
            Try("3 cliques seguidos", () => { ClickBell(); ClickBell(); ClickBell(); });
            await Task.Delay(700);
            Check("3 cliques seguidos");
            Try("clima e de volta", () => { OpenSubPage(Loc.T("weather.title"), WeatherPage); ClickBell(); });
            await Task.Delay(700);
            Check("outra página e de volta na hora");
            OpenSubPage(Loc.T("weather.title"), WeatherPage);
            await Task.Delay(700);
            Try("de volta depois", ClickBell);
            await Task.Delay(700);
            Check("outra página e de volta depois");
            Try("fecha e reabre", () => { CloseSubPage(animate: true); ClickBell(); });
            await Task.Delay(700);
            Check("fechada e reaberta na hora");
            await ShotAsync(folder, "bell_again", 100);
            foreach (var sfx in Enum.GetValues<Sfx>())
            {
                SoundService.Preview(sfx);
                await Task.Delay(700);
            }
            Application.Current.Shutdown();
            return;
        }
        // Notchy Notas, base and editor (quick): MainWindow.NotesTest.cs
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESTEST") == "1")
        {
            await NotesTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESRESIZETEST") == "1")
        {
            await NotesResizeTestAsync(folder);
            Application.Current.Shutdown();
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESGLASSTEST") == "1")
        {
            await NotesGlassTestAsync(folder);
            Application.Current.Shutdown();
        }
        // the notes icon written as a file (NOTCHY_NOTESICON = where; the launcher's NotchyNotas.ico comes from it) and a picture
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESICON") is { Length: > 0 } icoPath)
        {
            NotesIcon.Write(icoPath);
            foreach (int size in new[] { 24, 32, 256 })
            {
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(NotesIcon.Render(size)));
                using var f = System.IO.File.Create(System.IO.Path.Combine(folder, $"icone_{size}.png"));
                enc.Save(f);
            }
            Application.Current.Shutdown();
            return;
        }
        // quick: a notification on a side, the window's own picture and where each part sits against the window's edges
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDECUTTEST") == "1")
        {
            _notesDontCommit = true;
            NotesStore.Folder = System.IO.Path.Combine(folder, "notas");
            System.IO.Directory.CreateDirectory(NotesStore.Folder);
            S.NotesPinned = new();
            await Task.Delay(6000);
            S.Place = IslandPlace.Right;
            SyncPlace();
            string log = System.IO.Path.Combine(folder, "lateral-corte.txt");
            string Box(FrameworkElement e) => e.IsVisible ? $"{e.TransformToAncestor(this).TransformBounds(new Rect(e.RenderSize))}" : "escondido";
            void Log(string what) => System.IO.File.AppendAllText(log, $"{what}: janela {ActualWidth:0}x{ActualHeight:0} ilha {Box(Island)} cartão {Box(_noticePanel)} pílula {Box(_noticePill)} estado {_state}/{_compactMode}{Environment.NewLine}");
            await Task.Delay(7000);
            uint id = 910000;
            foreach (var (name, music, open) in new[] { ("com_musica", true, false), ("aberta", true, true), ("aberta_notas", true, true) })
            {
                _media.Fake(music ? "Waking up" : "", "Teste", music);
                _forcedState = open ? IslandState.Expanded : null;
                UpdateState();
                if (open) SelectTab(name == "aberta_notas" ? Tab.Notes : Tab.Home, false);
                await Task.Delay(2500);
                OnNotice(new Notice(id++, "WhatsApp", "", "Rafael", "Já chegou no trabalho? Me avisa quando chegar, o pessoal já está aqui", DateTime.Now, null, false));
                foreach (int ms in new[] { 400, 1200, 3000 })
                {
                    await Task.Delay(ms == 400 ? 400 : ms == 1200 ? 800 : 1800);
                    Log($"{name} {ms} ms");
                    await ShotAsync(folder, $"lc_{name}_{ms}", 0);
                }
                EndNotice();
                _forcedState = null;
                UpdateState();
                await Task.Delay(2000);
            }
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESPERFTEST") == "1")
        {
            await NotesPerfTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (int.TryParse(Environment.GetEnvironmentVariable("NOTCHY_NOTESMANYTEST"), out int manyNotes))
        {
            await NotesManyTestAsync(folder, manyNotes);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESLANGTEST") == "1")
        {
            await NotesLangTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESSPELLTEST") == "1")
        {
            await NotesSpellTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESFINDTEST") == "1")
        {
            await NotesFindTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESFOOTTEST") == "1")
        {
            await NotesFootTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESAIMENUTEST") == "1")
        {
            await NotesAiMenuTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESROOMTEST") == "1")
        {
            await NotesRoomTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESCLAUDETEST") == "1")
        {
            await NotesClaudeTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESKEEPTEST") == "1")
        {
            await NotesKeepTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESMAXTEST") == "1")
        {
            await NotesMaxTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESMAKETEST") == "1")
        {
            await NotesMakeTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESMOTIONTEST") == "1" || Environment.GetEnvironmentVariable("NOTCHY_NOTESLIFTTEST") == "1")
        {
            await NotesMotionTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTEKBTEST") == "1")
        {
            await NoteKeysTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTEKBHARDTEST") is "1" or "2" or "3" or "4" or "5")
        {
            await NoteKeysHardTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTEUNDOTEST") == "1")
        {
            await NoteUndoTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTETAGSTEST") == "1")
        {
            await NoteTagsTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTECARDTEST") == "1")
        {
            await NoteCardTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESMEMORYTEST") == "1")
        {
            await NotesMemoryTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESFLASHTEST") == "1")
        {
            await NotesFlashTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESFRAMESTEST") == "1")
        {
            await NotesFirstFramesTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_QUICKNOTETEST") == "1")
        {
            await QuickNoteTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESSHELFTEST") == "1")
        {
            await NotesShelfTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESSAFETEST") == "1")
        {
            await NotesSafeTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESCFGTEST") == "1")
        {
            await NotesSettingsTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_TYPINGTEST") == "1")
        {
            await TypingTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESTEXTTEST") == "1")
        {
            await NotesTextTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESCARETTEST") == "1")
        {
            await NotesCaretTestAsync(folder);
            Application.Current.Shutdown();
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESTYPETEST") == "1")
        {
            await NotesTypeTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESPOLISHTEST") == "1")
        {
            await NotesPolishTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESKEYTEST") == "1")
        {
            await NotesKeyTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESOPENTEST") == "1")
        {
            await NotesOpenTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESWINTEST") == "1")
        {
            await NotesWindowTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_BARSTEST") == "1")
        {
            await BarsTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESSCROLLTEST") == "1")
        {
            await NotesScrollTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESIMAGETEST") == "1")
        {
            await NotesImageTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESTABTEST") == "1")
        {
            await NotesTabTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        // only Dispositivos with the real devices (quick): the first reading, the page, then a made-up low HyperX warning and its click
        if (Environment.GetEnvironmentVariable("NOTCHY_DEVREALTEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(12000);
            log.AppendLine("aparelhos: " + string.Join(" | ", _devices.Select(d => $"{d.Name} {d.Kind} {d.Percent}% carregando={d.Charging}")));
            log.AppendLine($"chip={_devChip.Visibility}");
            _forcedState = IslandState.Expanded; UpdateState(); await Task.Delay(900);
            await Shot("dev-cabecalho");
            OpenDevicesPage(); await Task.Delay(900);
            await Shot("dev-pagina");
            CloseSubPage(animate: false);
            _forcedState = null; UpdateState(); await Task.Delay(1500);
            _hyperx = new HidBattery.Reading("HyperX Cloud Alpha", 12, false);
            _hyperxWarned = 100;
            MaybeWarnHyperX();
            RefreshBluetoothDevices();
            await Task.Delay(1200);
            log.AppendLine($"aviso: {_state}/{_compactMode} chipPct={_devChipText.Text}");
            await Shot("dev-aviso");
            _testCursorOverIsland = true;
            Island_MouseLeftButtonUp(Island, new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
            await Task.Delay(1200);
            log.AppendLine($"depois do clique: {_state} pagina={(_subOpen ? _subTitle.Text : "-")}");
            await Shot("dev-clique");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "devreal.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // the receivers' raw answers every 2 s for 3 minutes, while the charging cables go in and out (finding the charging byte)
        if (Environment.GetEnvironmentVariable("NOTCHY_CHARGETEST") == "1")
        {
            var path = System.IO.Path.Combine(folder, "carregando.txt");
            HidBattery.ReadRapoo();
            var t0 = DateTime.Now;
            while ((DateTime.Now - t0).TotalSeconds < 180)
            {
                var line = new System.Text.StringBuilder($"{(DateTime.Now - t0).TotalSeconds:000}s ");
                await Task.Run(() =>
                {
                    HidBattery.ReadHyperX(m => { if (m.Contains("lido 0C") || m.Contains("lido 0B")) line.Append(m.Trim()).Append(" | "); });
                });
                line.Append("rapoo ").Append(HidBattery.RapooRaw ?? "-");
                System.IO.File.AppendAllText(path, line + Environment.NewLine);
                await Task.Delay(2000);
            }
            Application.Current.Shutdown();
            return;
        }
        // only the free chat on a recent fact (quick): the real Gemini, with today's date and Google search
        if (Environment.GetEnvironmentVariable("NOTCHY_GEMINIDATETEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            var g = new GeminiRunner(Dispatcher);
            var done = new TaskCompletionSource<(string, bool)>();
            g.Finished += (t, err) => done.TrySetResult((t, err));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            log.AppendLine("sistema: " + FreeSystemPrompt);
            g.Run(TodayNote + " Quando o GTA 6 vai ser lançado?", FreeSystemPrompt, false, null);
            var (answer, isError) = await done.Task;
            log.AppendLine($"erro={isError} em {clock.ElapsedMilliseconds} ms");
            log.AppendLine(answer);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "gemini.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only Esc right after Print Screen (quick): another app in front, nothing clicked, Esc cancels the capture
        if (Environment.GetEnvironmentVariable("NOTCHY_CAPESCTEST") == "1")
        {
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            var np = System.Diagnostics.Process.Start("charmap.exe")!;
            for (int i = 0; i < 40 && np.MainWindowHandle == IntPtr.Zero; i++) { await Task.Delay(250); np.Refresh(); }
            for (int round = 1; round <= 3; round++)
            {
                SetForegroundWindow(np.MainWindowHandle);
                await Task.Delay(1000);
                keybd_event(0x2C, 0, 0, UIntPtr.Zero);
                keybd_event(0x2C, 0, 2, UIntPtr.Zero);
                await Task.Delay(1200);
                bool open = _capture != null;
                keybd_event(0x1B, 0, 0, UIntPtr.Zero);
                keybd_event(0x1B, 0, 2, UIntPtr.Zero);
                await Task.Delay(800);
                log.AppendLine($"rodada {round}: captura abriu={open} · depois do Esc ainda aberta={_capture != null}");
                if (_capture != null) { _capture.Close(); _capture = null; EndCapture(); await Task.Delay(500); }
            }
            try { np.CloseMainWindow(); } catch { }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "capesc.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // the capture's spotlight over the browser already open (nothing opened or closed in it): a grid of spots, what lights up
        if (Environment.GetEnvironmentVariable("NOTCHY_SPOTWEBTEST") == "1")
        {
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.RECT r);
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            var browser = (Environment.GetEnvironmentVariable("NOTCHY_SPOTAPP") is { Length: > 0 } app ? new[] { app } : new[] { "zen", "firefox", "floorp", "librewolf", "opera", "msedge", "chrome", "brave", "vivaldi", "arc" })
                .SelectMany(System.Diagnostics.Process.GetProcessesByName).FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
            if (browser == null) log.AppendLine("nenhum navegador aberto");
            else
            {
                var bh = browser.MainWindowHandle;
                log.AppendLine($"navegador: {browser.ProcessName}");
                SetForegroundWindow(bh);
                await Task.Delay(1500);
                GetWindowRect(bh, out var wr);
                keybd_event(0x2C, 0, 0, UIntPtr.Zero);
                keybd_event(0x2C, 0, 2, UIntPtr.Zero);
                await Task.Delay(1200);
                var cw = _capture;
                if (cw != null)
                {
                    var dpiC = VisualTreeHelper.GetDpi(cw);
                    int k = 0;
                    foreach (double fy in new[] { 0.012, 0.03, 0.06, 0.12, 0.3, 0.6 })
                        foreach (double fx in new[] { 0.08, 0.3, 0.55, 0.85 })
                        {
                            var p = new Point((wr.Left + (wr.Right - wr.Left) * fx) / dpiC.DpiScaleX, (wr.Top + (wr.Bottom - wr.Top) * fy) / dpiC.DpiScaleY);
                            cw.TestHover(p);
                            await Task.Delay(1500);
                            log.AppendLine($"#{k} ({fx:0.00},{fy:0.000}) ponto=({p.X:0},{p.Y:0}): {cw.TestLit}");
                            log.Append(cw.TestChain(p));
                            cw.TestSave(System.IO.Path.Combine(folder, $"web-{k++:00}.png"));
                        }
                    keybd_event(0x1B, 0, 0, UIntPtr.Zero);
                    keybd_event(0x1B, 0, 2, UIntPtr.Zero);
                }
                else log.AppendLine("a captura não abriu");
            }
            await Task.Delay(800);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "spotweb.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only the capture's spotlight (quick): Character Map open, Print Screen, the mouse over a few spots of it and the wheel
        if (Environment.GetEnvironmentVariable("NOTCHY_SPOTTEST") == "1")
        {
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.RECT r);
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            // (Character Map: an app of its own, full of buttons; only the window this test opens is closed at the end)
            var np = System.Diagnostics.Process.Start("charmap.exe")!;
            IntPtr nh = IntPtr.Zero;
            for (int i = 0; i < 40 && nh == IntPtr.Zero; i++)
            {
                await Task.Delay(250);
                np.Refresh();
                nh = np.MainWindowHandle;
            }
            SetForegroundWindow(nh);
            await Task.Delay(1500);
            GetWindowRect(nh, out var wr);
            keybd_event(0x2C, 0, 0, UIntPtr.Zero);
            keybd_event(0x2C, 0, 2, UIntPtr.Zero);
            await Task.Delay(1200);
            var cw = _capture;
            if (cw != null)
            {
                var dpiC = VisualTreeHelper.GetDpi(cw);
                Point At(double fx, double fy) => new((wr.Left + (wr.Right - wr.Left) * fx) / dpiC.DpiScaleX, (wr.Top + (wr.Bottom - wr.Top) * fy) / dpiC.DpiScaleY);
                var spots = new (string, Point)[] { ("grade de caracteres", At(0.3, 0.45)), ("botão do canto", At(0.88, 0.9)), ("caixa da fonte", At(0.6, 0.12)), ("fora (área de trabalho?)", new Point(5, 5)) };
                int k = 0;
                foreach (var (name, p) in spots)
                {
                    cw.TestHover(p);
                    await Task.Delay(1500);
                    log.AppendLine($"{name} ({p.X:0},{p.Y:0}): {cw.TestLit}");
                    cw.TestSave(System.IO.Path.Combine(folder, $"spot-{k++}.png"));
                    if (k == 1)
                    {
                        cw.TestWheel(120); await Task.Delay(400);
                        log.AppendLine($"  rodinha para cima: {cw.TestLit}");
                        cw.TestWheel(120); cw.TestWheel(120); cw.TestWheel(120); await Task.Delay(400);
                        log.AppendLine($"  mais 3 para cima: {cw.TestLit}");
                        cw.TestSave(System.IO.Path.Combine(folder, $"spot-{k++}-janela.png"));
                        cw.TestWheel(-120); cw.TestWheel(-120); cw.TestWheel(-120); cw.TestWheel(-120); await Task.Delay(400);
                        log.AppendLine($"  de volta para baixo: {cw.TestLit}");
                    }
                }
                keybd_event(0x1B, 0, 0, UIntPtr.Zero);
                keybd_event(0x1B, 0, 2, UIntPtr.Zero);
            }
            else log.AppendLine("a captura não abriu");
            await Task.Delay(800);
            try { np.CloseMainWindow(); } catch { }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "spot.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only the wireless receivers (quick): HyperX and Rapoo, what each answers
        if (Environment.GetEnvironmentVariable("NOTCHY_HYPERXTEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            for (int round = 1; round <= 2; round++)
            {
                foreach (var read in new Func<Action<string>, HidBattery.Reading?>[] { HidBattery.ReadHyperX })
                {
                    var r = await Task.Run(() => read(m => log.AppendLine(m)));
                    log.AppendLine($"== rodada {round}: {(r == null ? "nada" : $"{r.Name} {r.Percent}% carregando={r.Charging}")}");
                }
            }
            HidBattery.ReadRapoo(); await Task.Delay(8000);
            log.AppendLine($"== Rapoo pelo leitor de fundo: {HidBattery.ReadRapoo()?.Percent.ToString() ?? "nada"}%");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "hyperx.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only the header's right side at its fullest (quick): update ready, the music shortcut, a laptop battery, the bell, the
        // devices battery, the ••• pills and the sub-pages; top and right; logs anything that overlaps
        // the tab title on each tab (quick): its real scale and font, and a print of it
        if (Environment.GetEnvironmentVariable("NOTCHY_TITLEFONTTEST") == "1")
        {
            await Task.Delay(5000);
            _forcedState = IslandState.Expanded; UpdateState(); await Task.Delay(900);
            var log = new System.Text.StringBuilder();
            foreach (var t in new[] { Tab.Home, Tab.Claude, Tab.Music, Tab.Shelf, Tab.Home })
            {
                SelectTab(t, false); await Task.Delay(900);
                var m = HeaderA.TransformToAncestor(this).Transform(new Point(100, 0)) - HeaderA.TransformToAncestor(this).Transform(new Point(0, 0));
                log.AppendLine($"{t}: '{HeaderA.Text}|{HeaderB.Text}' escala={m.X / 100:0.000} fonte={HeaderA.FontSize}/{HeaderB.FontSize} familia={HeaderA.FontFamily}/{HeaderB.FontFamily} peso={HeaderA.FontWeight}/{HeaderB.FontWeight} alt={HeaderA.ActualHeight:0.0}/{HeaderB.ActualHeight:0.0} y={HeaderA.TransformToAncestor(this).Transform(new Point(0, 0)).Y:0.0}/{HeaderB.TransformToAncestor(this).Transform(new Point(0, 0)).Y:0.0} modo={TextOptions.GetTextFormattingMode(HeaderA)}/{TextOptions.GetTextRenderingMode(HeaderA)}");
                var tl = HeaderA.PointToScreen(new Point(-6, -6));
                var r = new System.Drawing.Rectangle((int)tl.X, (int)tl.Y, 130, 32);
                using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                using var big = new System.Drawing.Bitmap(r.Width * 4, r.Height * 4);
                using (var g = System.Drawing.Graphics.FromImage(big)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor; g.DrawImage(bmp, 0, 0, big.Width, big.Height); }
                big.Save(System.IO.Path.Combine(folder, $"titulo-{log.ToString().Split('\n').Length - 1}-{t}.png"));
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "titulo.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_HEADERFITTEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            Rect B(FrameworkElement e) => e.IsVisible && e.Opacity > 0.05 && e.ActualWidth > 0 ? e.TransformToAncestor(this).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)) : Rect.Empty;
            var right = (Panel)MoreButton.Parent;
            void Check(string tag)
            {
                var parts = new List<(string, Rect)> { ("centro", B(_headerCenter)), ("titulo", B(_subHeader)), ("titulo-aba", B((FrameworkElement)HeaderA.Parent)) };
                // (the status capsule: its pieces, one by one)
                foreach (var c in right.Children.Cast<FrameworkElement>().SelectMany(c => c is Border { Child: StackPanel sp } && sp.Children.Contains(_bell) ? sp.Children.Cast<FrameworkElement>() : new[] { c })) parts.Add((c == _devChip ? "bateria" : c == _bell ? "sino" : c == _headerWave ? "wave" : c == _updateButton || c is Panel pu && pu.Children.Contains(_updateButton) ? "atualizar" : c == BatteryText ? "bat-pc" : c == MoreButton ? "•••" : c == _moreChips ? "pilulas" : "?", B(c)));
                parts.RemoveAll(p => p.Item2.IsEmpty);
                var bad = new List<string>();
                for (int i = 0; i < parts.Count; i++)
                    for (int j = i + 1; j < parts.Count; j++)
                        if (Rect.Intersect(parts[i].Item2, parts[j].Item2) is { IsEmpty: false } r && r.Width > 0.5) bad.Add($"{parts[i].Item1}x{parts[j].Item1}({r.Width:0})");
                log.AppendLine($"{tag}: {string.Join(" ", parts.Select(p => $"{p.Item1}[{p.Item2.Left:0}-{p.Item2.Right:0}]"))} wave={_headerWave.Visibility} textoAtualizar={_updateLabel.Visibility} pct={_devChipText.Visibility} " + (bad.Count == 0 ? "OK" : "SOBREPOE " + string.Join(" ", bad)));
            }
            foreach (var place in new[] { IslandPlace.Top, IslandPlace.Right })
            {
                S.Place = place;
                ApplySettings();
                _media.Fake("Waking up", "Teste", true);
                _noticeUnseen = 12; UpdateBell();
                _updateButton.Visibility = Visibility.Visible;
                SetDevices(new() { new("HyperX Cloud Alpha", DeviceKind.Headset, 100, true), new("Buds3 de Pedro", DeviceKind.Earbuds, 100, false) });
                await Task.Delay(2500);
                _forcedState = IslandState.Expanded; UpdateState(); await Task.Delay(900);
                foreach (bool laptop in new[] { false, true })
                {
                    _testPcBattery = true;
                    _pcBattery = null;
                    SetPcBattery(laptop ? new DeviceBattery("Este PC", DeviceKind.Computer, 100, true) : null);
                    SelectTab(Tab.Home, false); await Task.Delay(700);
                    string tag = $"{place}{(laptop ? "-notebook" : "")}";
                    Check($"{tag} inicio"); await Shot($"hdr-{tag}-inicio");
                    SetMoreOpen(true); await Task.Delay(700);
                    Check($"{tag} ••• aberto"); await Shot($"hdr-{tag}-mais");
                    SetMoreOpen(false); await Task.Delay(500);
                    OpenDevicesPage(); await Task.Delay(900);
                    Check($"{tag} dispositivos"); await Shot($"hdr-{tag}-dispositivos");
                    OpenSubPage(Loc.T("notif.title"), NoticesPage); await Task.Delay(900);
                    Check($"{tag} notificacoes"); await Shot($"hdr-{tag}-notificacoes");
                    CloseSubPage(animate: false);
                    SetDevices(new() { new("Mouse Rapoo", DeviceKind.Mouse, 14, false), new("HyperX Cloud Alpha", DeviceKind.Headset, 62, false) });
                    SelectTab(Tab.Clock, false); await Task.Delay(700);
                    Check($"{tag} relogio fraca"); await Shot($"hdr-{tag}-fraca");
                    _updateButton.Visibility = Visibility.Collapsed; SelectTab(Tab.Home, false); await Task.Delay(700);
                    Check($"{tag} fraca sem atualizacao"); await Shot($"hdr-{tag}-fraca-semupd");
                    SetDevices(new() { new("HyperX Cloud Alpha", DeviceKind.Headset, 62, false) }); await Task.Delay(700);
                    Check($"{tag} normal sem atualizacao (wave deve aparecer)"); await Shot($"hdr-{tag}-normal-semupd");
                    _updateButton.Visibility = Visibility.Visible;
                    SetDevices(new() { new("HyperX Cloud Alpha", DeviceKind.Headset, 100, true), new("Buds3 de Pedro", DeviceKind.Earbuds, 100, false) });
                }
                _forcedState = null; UpdateState(); await Task.Delay(800);
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "headerfit.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only the notification pill under the minimized island (quick): top and right, idle and with music, the island's outline flash
        if (Environment.GetEnvironmentVariable("NOTCHY_PILLTOPTEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            uint id = 910000;
            await Task.Delay(5000);
            foreach (var place in new[] { IslandPlace.Top, IslandPlace.Right })
                foreach (bool music in new[] { false, true })
                {
                    S.Place = place;
                    ApplySettings();
                    _media.Fake(music ? "Waking up" : "", music ? "Teste" : "", music);
                    UpdateState();
                    await Task.Delay(2500);
                    string tag = $"{place}-{(music ? "musica" : "parada")}";
                    OnNotice(new Notice(id++, "WhatsApp", "", "Rafael", "Já chegou no trabalho? Me avisa quando chegar", DateTime.Now, null, false) { Accent = Color.FromRgb(0x25, 0xD3, 0x66) });
                    foreach (int ms in new[] { 350, 900, 2600 })
                    {
                        await Task.Delay(ms == 350 ? 350 : ms == 900 ? 550 : 1700);
                        log.AppendLine($"{tag} {ms}ms: {_state}/{_compactMode} pilula={_noticeInPill} luz={FocusLight.Visibility}:{FocusLight.Opacity:0.00} cartao={_noticePanel.Opacity:0.00}");
                        await Shot($"pill-{tag}-{ms}");
                    }
                    DismissNotice();
                    await Task.Delay(800);
                }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "pilltop.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only the shelf's "open once on a new file" (quick): opens on the shelf the first time, then on the last tab
        if (Environment.GetEnvironmentVariable("NOTCHY_SHELFOPENTEST") == "1")
        {
            await Task.Delay(5000);
            _media.Fake("", "", false);
            var log = new System.Text.StringBuilder();
            _userTab = Tab.Home;
            _shelfUnseen = true; // (as Island_Drop leaves it)
            for (int i = 1; i <= 2; i++)
            {
                _forcedState = IslandState.Expanded; UpdateState(); await Task.Delay(900);
                log.AppendLine($"abertura {i}: {_tab}");
                await Shot($"shelfopen-{i}");
                _forcedState = IslandState.Idle; UpdateState(); await Task.Delay(900);
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "shelfopen.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only the music bars' hover (quick): the lighter stretch and the label, on progress and volume
        // the alarm cards with the red bin showing (as with the mouse on a card): right, left and top, three sizes
        if (Environment.GetEnvironmentVariable("NOTCHY_ALARMBINTEST") == "1")
        {
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            bool wasAlarms = S.ClockOnAlarms;
            await Task.Delay(6000);
            _media.Fake("", "", false);
            // a made-up alarm for the cards (switched off, so it never rings; removed at the end)
            var testAlarm = new Alarm { Hour = 7, Minute = 0, Days = 0b0011111, Name = "Teste", Enabled = false };
            _clock.SaveAlarm(testAlarm);
            foreach (var size in new[] { IslandSize.Compact, IslandSize.Normal, IslandSize.Large })
                foreach (var place in new[] { IslandPlace.Right, IslandPlace.Left, IslandPlace.Top })
                {
                    S.Size = size;
                    S.Place = place;
                    ApplySettings();
                    await Task.Delay(1800);
                    _forcedState = IslandState.Expanded;
                    UpdateState();
                    SelectTab(Tab.Clock, animate: false);
                    if (place == IslandPlace.Top) ShowClockPage(alarms: true);
                    await Task.Delay(900);
                    // every bin out, as if the mouse were on its card
                    void Bins(DependencyObject d)
                    {
                        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                        {
                            var c = VisualTreeHelper.GetChild(d, i);
                            if (c is Border b && b.ToolTip as string == Loc.T("clock.delete") && b.Width == 22)
                            {
                                b.BeginAnimation(OpacityProperty, null);
                                b.Opacity = 1;
                                if (b.RenderTransform is ScaleTransform st) { st.BeginAnimation(ScaleTransform.ScaleXProperty, null); st.BeginAnimation(ScaleTransform.ScaleYProperty, null); st.ScaleX = st.ScaleY = 1; }
                                b.Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0x6B, 0x6B));
                            }
                            Bins(c);
                        }
                    }
                    Bins(ClockTab);
                    await Task.Delay(200);
                    {
                        // how much each part needs (unconstrained) vs what it gets
                        double Need(FrameworkElement f) { var h0 = f.Height; f.Height = double.NaN; f.Measure(new Size(f.ActualWidth, double.PositiveInfinity)); double n = f.DesiredSize.Height; f.Height = h0; f.UpdateLayout(); return n; }
                        System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "medidas.txt"),
                            $"{size} {place}: timer precisa {Need(_timerPage):0.0} tem {_timerPage.ActualHeight:0.0} · alarmes precisa {Need(_alarmPage):0.0} tem {_alarmPage.ActualHeight:0.0} · página {SidePageHeight - SidePageBottom:0.0}{Environment.NewLine}");
                    }
                    var grab = place == IslandPlace.Top
                        ? new System.Drawing.Rectangle((int)((wa.Left + wa.Width / 2 - 320) * dpiS.DpiScaleX), (int)(wa.Top * dpiS.DpiScaleY), (int)(640 * dpiS.DpiScaleX), (int)(400 * dpiS.DpiScaleY))
                        : new System.Drawing.Rectangle((int)((place == IslandPlace.Left ? wa.Left : wa.Right - 640) * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 240) * dpiS.DpiScaleY), (int)(640 * dpiS.DpiScaleX), (int)(480 * dpiS.DpiScaleY));
                    using (var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                        bmp.Save(System.IO.Path.Combine(folder, $"{size}_{place}.png"));
                    }
                    _forcedState = null;
                    UpdateState();
                    await Task.Delay(700);
                }
            _clock.RemoveAlarm(testAlarm);
            S.Size = IslandSize.Large;
            ShowClockPage(alarms: wasAlarms);
            Application.Current.Shutdown();
            return;
        }
        // the alarm editor open (Cancelar / Salvar must fit): right, left and top, in the three island sizes
        if (Environment.GetEnvironmentVariable("NOTCHY_ALARMEDITTEST") == "1")
        {
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            await Task.Delay(6000);
            _media.Fake("", "", false);
            var placesToTest = Environment.GetEnvironmentVariable("NOTCHY_ALARMEDITTOP") == "1" ? new[] { IslandPlace.Top } : new[] { IslandPlace.Right, IslandPlace.Left, IslandPlace.Top };
            foreach (var size in new[] { IslandSize.Compact, IslandSize.Normal, IslandSize.Large })
                foreach (var place in placesToTest)
                {
                    S.Size = size;
                    S.Place = place;
                    ApplySettings();
                    await Task.Delay(1800);
                    _forcedState = IslandState.Expanded;
                    UpdateState();
                    SelectTab(Tab.Clock, animate: false);
                    await Task.Delay(700);
                    if (place == IslandPlace.Top) { ShowClockPage(alarms: true); await Task.Delay(600); }
                    OpenAlarmEditor(null);
                    await Task.Delay(900);
                    var grab = place == IslandPlace.Top
                        ? new System.Drawing.Rectangle((int)((wa.Left + wa.Width / 2 - 320) * dpiS.DpiScaleX), (int)(wa.Top * dpiS.DpiScaleY), (int)(640 * dpiS.DpiScaleX), (int)(400 * dpiS.DpiScaleY))
                        : new System.Drawing.Rectangle((int)((place == IslandPlace.Left ? wa.Left : wa.Right - 640) * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 240) * dpiS.DpiScaleY), (int)(640 * dpiS.DpiScaleX), (int)(480 * dpiS.DpiScaleY));
                    using (var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                        bmp.Save(System.IO.Path.Combine(folder, $"{size}_{place}.png"));
                    }
                    CloseAlarmEditor();
                    _forcedState = null;
                    UpdateState();
                    await Task.Delay(700);
                }
            S.Size = IslandSize.Large;
            ShowClockPage(alarms: false); // (back to the Timer page: the test doesn't change which page the Relógio remembers)
            Application.Current.Shutdown();
            return;
        }
        // is the island centred? every state, at the top (left / right gaps) and on both sides (top / bottom gaps),
        // also in the middle of its animations (positions only, nothing filmed)
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDECENTERTEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            var wa = SystemParameters.WorkArea;
            double worst = 0;
            S.ClaudeShowInCompact = true;
            await Task.Delay(6000);
            void Note(string what)
            {
                var r = Island.TransformToAncestor(this).TransformBounds(new Rect(0, 0, Island.ActualWidth, Island.ActualHeight));
                double l = Left + r.Left, t = Top + r.Top, rr = Left + r.Right, b = Top + r.Bottom;
                double off = OnSide ? (t - wa.Top) - (wa.Bottom - b) : (l - wa.Left) - (wa.Right - rr);
                worst = Math.Max(worst, Math.Abs(off));
                log.AppendLine(OnSide
                    ? $"{_place} {what}: {_state}/{_compactMode} acima={t - wa.Top:0.0} abaixo={wa.Bottom - b:0.0} diferença={off:0.0}"
                    : $"{_place} {what}: {_state}/{_compactMode} esquerda={l - wa.Left:0.0} direita={wa.Right - rr:0.0} diferença={off:0.0}");
            }
            async Task Watch(string what, int ms) { for (int t = 0; t < ms; t += 40) { await Task.Delay(40); Note($"{what} {t}ms"); } }
            foreach (var place in new[] { IslandPlace.Right, IslandPlace.Left, IslandPlace.Top })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(2200);
                Note("parada");
                _media.Fake("Waking up", "Teste", true); await Watch("música", 700);
                _transfers.Fake = new TransferInfo(TransferKind.Download, "filme.mp4", 1, 0.3, 300_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70)); PollTransfers();
                await Watch("música+download", 900);
                _claude.FakeWorking(true); UpdateState(); await Watch("música+download+claude", 900);
                ShowVolumeLevel(0.5, false); _volumeOsdUntil = DateTime.UtcNow.AddSeconds(1.5); UpdateState(); await Watch("volume", 1800);
                OnNotice(new Notice(920001, "WhatsApp", "", "Rafael", "Oi", DateTime.Now, null, false)); await Watch("aviso", 700); EndNotice();
                _forcedState = IslandState.Expanded; UpdateState(); await Watch("abrindo", 700);
                _forcedState = null; UpdateState(); await Watch("fechando", 700);
                _claude.FakeWorking(false); _media.Fake("", "", false); _transfers.Fake = null; PollTransfers(); UpdateState();
                await Watch("voltando a parada", 1500);
            }
            log.Insert(0, $"maior diferença entre os dois lados: {worst:0.0} px{Environment.NewLine}");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "center-log.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // the volume / brightness bar on a side (the top's bar, standing), on the right and on the left
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDEVOLTEST") == "1")
        {
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            await Task.Delay(6000);
            _media.Fake("", "", false);
            foreach (var place in new[] { IslandPlace.Right, IslandPlace.Left })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(2000);
                var grab = new System.Drawing.Rectangle((int)((place == IslandPlace.Left ? wa.Left : wa.Right - 120) * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 120) * dpiS.DpiScaleY), (int)(120 * dpiS.DpiScaleX), (int)(240 * dpiS.DpiScaleY));
                async Task Grab(string name, int wait)
                {
                    await Task.Delay(wait);
                    using var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height);
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                    bmp.Save(System.IO.Path.Combine(folder, $"{place}_{name}.png"));
                }
                void Level(Action show) { show(); _volumeOsdUntil = DateTime.UtcNow.AddSeconds(2.5); UpdateState(); }
                Level(() => ShowVolumeLevel(0.3, false));
                await Grab("1_chegando", 150);
                await Grab("2_volume30", 600);
                Level(() => ShowVolumeLevel(0.85, false));
                await Grab("3_volume85", 600);
                // closing: the eyes slide back to the empty island's place (filmed)
                _volumeOsdUntil = DateTime.UtcNow;
                UpdateState();
                for (int f = 0; f < 14; f++) await Grab($"3b_fechando_{f:00}", 35);
                await Task.Delay(800);
                Level(() => ShowVolumeLevel(0.5, true));
                await Grab("4_mudo", 600);
                await Task.Delay(2600);
                ShowBrightness(0.9);
                await Grab("5_brilho90", 700);
                await Task.Delay(2600);
            }
            Application.Current.Shutdown();
            return;
        }
        // how long finding an app's notification activator takes (nothing is opened): the first time, and again
        if (Environment.GetEnvironmentVariable("NOTCHY_ACTIVATORTEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(17000); // (after the shortcuts were read ahead, 15 s after start)
            var ids = _notices.History.Select(h => (h.App, h.AppId)).Distinct().Take(8).ToList();
            if (!ids.Any(i => i.App.Contains("Discord", StringComparison.OrdinalIgnoreCase))) ids.Insert(0, ("Discord", "com.squirrel.Discord.Discord"));
            foreach (var round in new[] { "1ª vez", "2ª vez" })
                foreach (var (app, id) in ids)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var g = await Task.Run(() => NotificationOpener.ActivatorFor(id));
                    log.AppendLine($"{round} · {app} ({id}): {clock.ElapsedMilliseconds} ms · ativador {(g == null ? "não achado" : "achado")}");
                }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // clicking a notification in the open island: it closes once and stays closed (old way vs now)
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTICECLICKTEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            var (fgBefore, _) = Native.Foreground();
            foreach (bool old in new[] { true, false })
            {
                log.AppendLine($"---- {(old ? "como era antes" : "com a correção")}");
                _testCursorOverIsland = true;
                _hoverActive = _hoverRequested = true;
                UpdateState();
                await Task.Delay(1200);
                var n = new Notice(1, "Teste", NotificationService.TrayAppPrefix + "notchy-teste", "Rafael", "Oi", DateTime.Now, null, false);
                OpenNoticeApp(n);
                if (old) _ignoreHoverUntil = DateTime.MinValue; // (as before: nothing kept it closed)
                await Task.Delay(150);
                OnIslandDeactivated(); // the app comes to the front: Notchy is deactivated (as Windows does it after a real click)
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string last = "";
                while (clock.ElapsedMilliseconds < 1500)
                {
                    string now = _state.ToString();
                    if (now != last) log.AppendLine($"{clock.ElapsedMilliseconds,5} ms  ilha {now}");
                    last = now;
                    await Task.Delay(20);
                }
                _testCursorOverIsland = false;
                _hoverActive = _hoverRequested = _clickOpened = false;
                UpdateState();
                await Task.Delay(1500);
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // the cover under the mouse by its size on screen: grown, its grown part still counts as on it
        if (Environment.GetEnvironmentVariable("NOTCHY_ARTHITTEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(6000);
            var place0 = S.Place;
            bool real = _media.HasSession && !string.IsNullOrEmpty(_media.Title);
            if (!real) _media.Fake("Waking up", "Teste", true);
            foreach (var place in new[] { IslandPlace.Top, IslandPlace.Right })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(1600);
                _forcedState = IslandState.Expanded;
                UpdateState();
                SelectTab(Tab.Music, false);
                await Task.Delay(900);
                var host = _artTilt!.Button;
                double w = host.ActualWidth, h = host.ActualHeight, g = 1 + ArtGrow;
                async Task At(string what, double x, double y)
                {
                    ArtMouse(new Point(x, y));
                    await Task.Delay(500);
                    log.AppendLine($"{place} · {what} ({x:0},{y:0}) de {w:0}x{h:0}: {(_artTilt.TargetHover > 0 ? "crescida" : "normal")} · plano 3D {(_artTilt.View != null ? "sim" : "não")}");
                }
                // what the mouse would hit at points of the grown cover: the page (MusicTab) or only the island behind it
                foreach (var (name, fx, fy) in new[] { ("meio", 0.5, 0.5), ("direita", 1.25, 0.5), ("embaixo", 0.5, 1.25), ("canto de baixo à direita", 1.3, 1.3) })
                {
                    var pt = host.TranslatePoint(new Point(w * fx, h * fy), Island);
                    var hit = Island.InputHitTest(pt) as DependencyObject;
                    bool inPage = false;
                    for (var d = hit; d != null; d = VisualTreeHelper.GetParent(d)) if (d == MusicTab) { inPage = true; break; }
                    log.AppendLine($"{place} · ponto {name}: atinge {(hit as FrameworkElement)?.GetType().Name ?? hit?.GetType().Name ?? "nada"} · {(inPage ? "dentro da página" : "só a ilha (a página não sente o mouse ali)")}");
                }
                await At("dentro da capa", w * 0.5, h * 0.5);
                await At("parte crescida, fora do tamanho original", w * 1.2, h * 1.2);
                await At("canto da parte crescida", w * g - 2, h * g - 2);
                await At("fora da capa crescida", w * g + 10, h * 0.5);
                await At("volta para a parte crescida (já encolhida)", w * 1.2, h * 1.2);
                ArtMouse(null);
                _forcedState = null;
                UpdateState();
                await Task.Delay(700);
            }
            if (!real) _media.Fake("", "", false);
            S.Place = place0;
            ApplySettings();
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            await Task.Delay(1200);
            Application.Current.Shutdown();
            return;
        }
        // the music's cover under the mouse (made up: no real mouse): grown, tilted, the app's icon in its corner
        if (Environment.GetEnvironmentVariable("NOTCHY_ARTTILTTEST") == "1")
        {
            await Task.Delay(6000);
            var place0 = S.Place;
            bool real = _media.HasSession && !string.IsNullOrEmpty(_media.Title);
            if (!real) _media.Fake("Waking up", "Teste", true);
            foreach (var place in new[] { IslandPlace.Top, IslandPlace.Right, IslandPlace.Left })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(1600);
                _forcedState = IslandState.Expanded;
                UpdateState();
                SelectTab(Tab.Music, false);
                await Task.Delay(900);
                async Task Grab(string name)
                {
                    await Task.Delay(700);
                    var tl = Island.PointToScreen(new Point(0, 0));
                    var br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
                    var r = new System.Drawing.Rectangle((int)tl.X - 8, (int)tl.Y - 8, (int)(br.X - tl.X) + 16, (int)(br.Y - tl.Y) + 16);
                    using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                    bmp.Save(System.IO.Path.Combine(folder, name + ".png"));
                }
                await Grab($"{place}_1_parada");
                UpdateArtBadge();
                _artTilt!.TargetHover = 1;
                _artTilt.TargetX = 0.6;
                _artTilt.TargetY = -0.5;
                Enter3D(_artTilt);
                StartTilt();
                await Grab($"{place}_2_mouse_em_cima");
                System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "log.txt"),
                    $"{place}: app {_media.SourceName} ({_media.SourceProcess}) · ícone {(_artBadgeIcon?.Source != null ? "sim" : "não")} · real {real}{Environment.NewLine}");
                _artTilt.TargetHover = 0;
                _artTilt.TargetX = _artTilt.TargetY = 0;
                StartTilt();
                await Grab($"{place}_3_saiu");
                _forcedState = null;
                UpdateState();
                await Task.Delay(700);
            }
            // the home cards still tilt (the same 3D code, now shared with the cover)
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(900);
            var card = _tilts[0];
            card.TargetHover = 1;
            card.TargetX = 0.7;
            card.TargetY = 0.4;
            Enter3D(card);
            StartTilt();
            await Task.Delay(700);
            {
                var tl = Island.PointToScreen(new Point(0, 0));
                var br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
                var r = new System.Drawing.Rectangle((int)tl.X - 8, (int)tl.Y - 8, (int)(br.X - tl.X) + 16, (int)(br.Y - tl.Y) + 16);
                using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, "home_card_tilt.png"));
            }
            card.TargetHover = 0;
            card.TargetX = card.TargetY = 0;
            StartTilt();
            _forcedState = null;
            UpdateState();
            if (!real) _media.Fake("", "", false);
            S.Place = place0;
            ApplySettings();
            await Task.Delay(1200);
            Application.Current.Shutdown();
            return;
        }
        // the home cards' glow (the shape behind each card): as tall as the card, at the top and standing on a side
        if (Environment.GetEnvironmentVariable("NOTCHY_CARDGLOWTEST") == "1")
        {
            await Task.Delay(6000);
            var place0 = S.Place;
            foreach (var place in new[] { IslandPlace.Right, IslandPlace.Top })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(1600);
                _forcedState = IslandState.Expanded;
                UpdateState();
                SelectTab(Tab.Home, false);
                await Task.Delay(1200);
                foreach (var (card, halo) in _cardGlow)
                    System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "medidas.txt"),
                        $"{place} {card.Name}: card {card.ActualWidth:0}x{card.ActualHeight:0} · brilho {halo.ActualWidth:0}x{halo.ActualHeight:0}{Environment.NewLine}");
                var tl = Island.PointToScreen(new Point(0, 0));
                var br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
                var r = new System.Drawing.Rectangle((int)tl.X - 8, (int)tl.Y - 8, (int)(br.X - tl.X) + 16, (int)(br.Y - tl.Y) + 16);
                using (var bmp = new System.Drawing.Bitmap(r.Width, r.Height))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                    bmp.Save(System.IO.Path.Combine(folder, $"{place}_inicio.png"));
                }
                _forcedState = null;
                UpdateState();
                await Task.Delay(700);
            }
            S.Place = place0;
            ApplySettings();
            await Task.Delay(1200);
            Application.Current.Shutdown();
            return;
        }
        // Calendário and Clima open on the island: on both sides and at the top (just the island grabbed)
        if (Environment.GetEnvironmentVariable("NOTCHY_CALWEATHERTEST") == "1")
        {
            await Task.Delay(6000);
            var place0 = S.Place;
            async Task GrabIsland(string name)
            {
                await Task.Delay(1400);
                var tl = Island.PointToScreen(new Point(0, 0));
                var br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
                var r = new System.Drawing.Rectangle((int)tl.X - 8, (int)tl.Y - 8, (int)(br.X - tl.X) + 16, (int)(br.Y - tl.Y) + 16);
                using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, name + ".png"));
                System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "medidas.txt"), $"{name}: ilha {Island.ActualWidth:0}x{Island.ActualHeight:0} · página {_subHeight:0}{Environment.NewLine}");
            }
            foreach (var place in new[] { IslandPlace.Right, IslandPlace.Left, IslandPlace.Top })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(1600);
                _forcedState = IslandState.Expanded;
                UpdateState();
                SelectTab(Tab.Home, false);
                await Task.Delay(700);
                OpenSubPage(Loc.T("cal.title"), CalendarPage);
                await GrabIsland($"{place}_1_calendario");
                // a six-week month: moving to it, and opening on it
                _calMonth = new DateTime(2026, 8, 1);
                _calLevel = CalLevel.Day;
                CalSwap(CalMove.Down, null);
                await GrabIsland($"{place}_1b_seis_semanas");
                CloseSubPage(animate: false);
                OpenCalendar(new DateTime(2026, 8, 15));
                await GrabIsland($"{place}_1c_abre_em_seis_semanas");
                CloseSubPage(animate: false);
                _calDay = DateTime.Today;
                _calMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
                OpenSubPage(Loc.T("weather.title"), WeatherPage);
                await GrabIsland($"{place}_2_clima");
                CloseSubPage(animate: false);
                _forcedState = null;
                UpdateState();
                await Task.Delay(700);
            }
            S.Place = place0;
            ApplySettings();
            await Task.Delay(1200);
            Application.Current.Shutdown();
            return;
        }
        // switching tabs on the open island: up and down the column on a side, sideways at the top (filmed numbers + a frame)
        if (Environment.GetEnvironmentVariable("NOTCHY_TABSLIDETEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            var place0 = S.Place;
            foreach (var place in new[] { IslandPlace.Right, IslandPlace.Left, IslandPlace.Top })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(1600);
                _forcedState = IslandState.Expanded;
                UpdateState();
                SelectTab(Tab.Home, false);
                await Task.Delay(900);
                foreach (var (from, to) in new[] { (Tab.Home, Tab.Clock), (Tab.Clock, Tab.Music) })
                {
                    log.AppendLine($"---- {place}: {from} -> {to}");
                    SelectTab(to, animate: true);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    string last = "";
                    while (clock.ElapsedMilliseconds < 380)
                    {
                        await Task.Delay(15);
                        var inEl = TabElement(to);
                        var outEl = TabElement(from);
                        string T(UIElement e) => e.RenderTransform is TranslateTransform tt ? $"{tt.X:0},{tt.Y:0} op {e.Opacity:0.00}" : $"- op {e.Opacity:0.00}";
                        string line = $"entra {T(inEl)} · sai {(outEl.Visibility == Visibility.Visible ? T(outEl) : "guardada")} · destaque {NavPillX.X:0},{NavPillX.Y:0}";
                        if (line != last) log.AppendLine($"{clock.ElapsedMilliseconds,4} ms  {line}");
                        last = line;
                    }
                    await Task.Delay(500);
                }
                _forcedState = null;
                UpdateState();
                await Task.Delay(800);
            }
            S.Place = place0;
            ApplySettings();
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            await Task.Delay(1200);
            Application.Current.Shutdown();
            return;
        }
        // the bubbles (Claude working, a download) when the island changes place: they must slide with it
        if (Environment.GetEnvironmentVariable("NOTCHY_PODMOVETEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            S.ClaudeShowInCompact = true;
            await Task.Delay(6000);
            var place0 = S.Place;
            S.Place = IslandPlace.Left;
            ApplySettings();
            await Task.Delay(1500);
            _claude.FakeWorking(true);
            _media.Fake("Waking up", "Teste", true);
            _transfers.Fake = new TransferInfo(TransferKind.Download, "filme.mp4", 1, 0.3, 300_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70));
            PollTransfers();
            UpdateState();
            await Task.Delay(2500);
            Rect Box(FrameworkElement f) => f.IsVisible && f.Opacity > 0.05 ? f.TransformToAncestor(this).TransformBounds(new Rect(0, 0, f.ActualWidth, f.ActualHeight)) : Rect.Empty;
            string R(Rect r) => r.IsEmpty ? "-" : $"{r.X + Left:0},{r.Y + Top:0}";
            foreach (var to in new[] { IslandPlace.Top, IslandPlace.Right, IslandPlace.Left })
            {
                log.AppendLine($"---- {_place} -> {to}");
                S.Place = to;
                ApplySettings();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string last = "";
                while (clock.ElapsedMilliseconds < 1300)
                {
                    await Task.Delay(10);
                    var isl = Box(Island);
                    var cp = Box(ClaudePod);
                    var dp = Box(DownloadPod);
                    string rel(Rect r) => r.IsEmpty || isl.IsEmpty ? "-" : $"{r.X - isl.X:0},{r.Y - isl.Y:0}";
                    string line = $"lugar {_place}{(_placeMoving ? " movendo" : "")} · drop {IslandDrop.X:0},{IslandDrop.Y:0} · ilha {R(isl)} · claude {R(cp)} (rel {rel(cp)}) · download {R(dp)} (rel {rel(dp)})";
                    if (line != last) log.AppendLine($"{clock.ElapsedMilliseconds,5} ms  {line}");
                    last = line;
                }
                await Task.Delay(700);
            }
            _claude.FakeWorking(false);
            _media.Fake("", "", false);
            _transfers.Fake = null;
            PollTransfers();
            S.Place = place0;
            ApplySettings();
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            await Task.Delay(1500);
            Application.Current.Shutdown();
            return;
        }
        // the resting island's signs (calendar dot, alarm bell, its time) on the top and standing on a side
        if (Environment.GetEnvironmentVariable("NOTCHY_IDLESIGNTEST") == "1")
        {
            await Task.Delay(5000);
            _media.Fake("", "", false);
            var place0 = S.Place;
            double Mid(FrameworkElement f) => f.IsVisible ? f.TranslatePoint(new Point(f.ActualWidth / 2, 0), Island).X : double.NaN;
            void Measure(string name) => System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "centros.txt"),
                $"{name}: ilha {Island.ActualWidth / 2:0.0} · olhos {Mid(IdleEyes):0.0} · bolinha {Mid(_idleCalDot):0.0} · sino {Mid(_idleBell!):0.0} · horário {Mid(_idleSoon!):0.0}{Environment.NewLine}");
            async Task GrabIsland(string name)
            {
                await Task.Delay(900);
                var tl = Island.PointToScreen(new Point(0, 0));
                var br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
                var r = new System.Drawing.Rectangle((int)tl.X - 12, (int)tl.Y - 12, (int)(br.X - tl.X) + 24, (int)(br.Y - tl.Y) + 24);
                using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, name + ".png"));
            }
            var pink = Color.FromRgb(0xFF, 0x5C, 0xB0);
            _idleCalDot.Visibility = Visibility.Visible;
            _idleCalDot.Fill = new SolidColorBrush(pink);
            _idleCalDot.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = pink, BlurRadius = 8, ShadowDepth = 0, Opacity = 0.8 };
            foreach (var place in new[] { IslandPlace.Left, IslandPlace.Right, IslandPlace.Top })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(1800);
                _alarmHintForced = (false, null);
                UpdateAlarmHint(force: true);
                await GrabIsland($"{place}_1_lembrete"); Measure($"{place} lembrete");
                _alarmHintForced = (true, null);
                UpdateAlarmHint(force: true);
                await GrabIsland($"{place}_2_lembrete_alarme"); Measure($"{place} alarme");
                _alarmHintForced = (true, "07:00");
                UpdateAlarmHint(force: true);
                await GrabIsland($"{place}_3_alarme_perto"); Measure($"{place} horário");
            }
            _alarmHintForced = null;
            S.Place = place0;
            ApplySettings();
            await Task.Delay(1500);
            Application.Current.Shutdown();
            return;
        }
        // Posição: a window with a rule is minimized (what the island does, every 10 ms)
        if (Environment.GetEnvironmentVariable("NOTCHY_RULEMINTEST") is { Length: > 0 } formScript)
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(4000);
            var rules0 = S.PlaceRules.ToList();
            var other = Environment.GetEnvironmentVariable("NOTCHY_RULEMINTOP") == "1" ? IslandPlace.Top : _place == IslandPlace.Right ? IslandPlace.Left : IslandPlace.Right;
            var when = Environment.GetEnvironmentVariable("NOTCHY_RULEMINFULL") == "1" ? PlaceWhen.Fullscreen : PlaceWhen.Front;
            S.PlaceRules = new List<PlaceRule> { new() { Process = "powershell", Name = "teste", When = when, Place = other } };
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{formScript}\"") { UseShellExecute = false, CreateNoWindow = true });
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string last = "";
            while (clock.ElapsedMilliseconds < 11000)
            {
                await Task.Delay(10);
                var (fg, pid) = Native.Foreground();
                string line = $"frente {(pid == 0 ? "-" : ProcessName(pid))}{(fg != IntPtr.Zero && Native.FillsPrimaryScreen(fg) ? " (cheia)" : "")} · regra {(_rulePlace?.ToString() ?? "-")} · lugar {_place}{(_placeMoving ? " movendo" : "")} · drop {IslandDrop.X:0},{IslandDrop.Y:0} · ilha {Island.ActualWidth:0}x{Island.ActualHeight:0} · janela {Left:0},{Top:0} {Width:0}x{Height:0} · {_state}";
                if (line != last) log.AppendLine($"{clock.ElapsedMilliseconds,5} ms  {line}");
                last = line;
            }
            S.PlaceRules = rules0;
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            await Task.Delay(1500);
            Application.Current.Shutdown();
            return;
        }
        // Posição: how long a rule takes to move the island (it starts moving, it's there), and back
        if (Environment.GetEnvironmentVariable("NOTCHY_RULETIMETEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            var rules0 = S.PlaceRules.ToList();
            var (_, fgp) = Native.Foreground();
            string proc = ProcessName(fgp);
            var start = _place;
            var other = start == IslandPlace.Right ? IslandPlace.Left : IslandPlace.Right;
            async Task Time(string what, IslandPlace want)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                long moving = -1, arrived = -1, there = -1;
                while (clock.ElapsedMilliseconds < 6000)
                {
                    await Task.Delay(10);
                    if (moving < 0 && (_placeMoving || _place == want)) moving = clock.ElapsedMilliseconds;
                    if (arrived < 0 && _place == want && !_placeMoving) arrived = clock.ElapsedMilliseconds;
                    // (slid all the way out at the new place)
                    if (arrived >= 0 && clock.ElapsedMilliseconds - arrived > 40 && Math.Abs(IslandDrop.X) < 0.5 && Math.Abs(IslandDrop.Y) < 0.5) { there = clock.ElapsedMilliseconds; break; }
                }
                log.AppendLine($"{what}: começa a mover em {moving} ms · chegou em {there} ms");
            }
            for (int round = 1; round <= 3; round++)
            {
                S.PlaceRules = new List<PlaceRule> { new() { Process = proc, Name = proc, When = PlaceWhen.Front, Place = other } };
                await Time($"rodada {round} · regra liga ({start} -> {other})", other);
                await Task.Delay(800);
                S.PlaceRules = new List<PlaceRule>();
                await Time($"rodada {round} · regra desliga ({other} -> {start})", start);
                await Task.Delay(800);
            }
            S.PlaceRules = rules0;
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), $"app na frente: {proc}{Environment.NewLine}" + log);
            Application.Current.Shutdown();
            return;
        }
        // Clima: switching the place between automatic and manual must keep the page open (as the buttons do it)
        if (Environment.GetEnvironmentVariable("NOTCHY_WEATHERPAGETEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            bool auto0 = S.WeatherAuto;
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(800);
            OpenSubPage(Loc.T("weather.title"), WeatherPage);
            await Task.Delay(900);
            log.AppendLine($"aberta: página {_subOpen} · {_subTitle.Text} · automática {S.WeatherAuto}");
            for (int i = 0; i < 2; i++)
            {
                S.WeatherAuto = !S.WeatherAuto;
                AppSettings.Commit();
                RefreshSubPage(WeatherPage);
                await Task.Delay(900);
                log.AppendLine($"trocou para {(S.WeatherAuto ? "automática" : "manual")}: página {_subOpen} · {_subTitle.Text} · ilha {_state}");
            }
            S.WeatherAuto = auto0;
            AppSettings.Commit();
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            _forcedState = null;
            Application.Current.Shutdown();
            return;
        }
        // how long a spelling fix takes through the chat's own runner (the same prompt the button builds)
        // (=claude: through Claude Code, then a follow-up that must remember the fix)
        if (Environment.GetEnvironmentVariable("NOTCHY_CHATSPEEDTEST") is "1" or "claude" && _geminiRunner != null)
        {
            bool viaClaude = Environment.GetEnvironmentVariable("NOTCHY_CHATSPEEDTEST") == "claude";
            IChatRunner runner = viaClaude ? _claudeRunner : _geminiRunner;
            var log = new System.Text.StringBuilder();
            await Task.Delay(3000);
            string sample = "But I can send you the cuts I've alredy made, did you finis the other video yet? I think we shuold talk tomorow.";
            string prompt = Loc.T("chat.p.spelling") + "\n\n" + Loc.T("chat.p.content") + " (Discord):\n<<<\n" + sample + "\n>>>";
            for (int i = 1; i <= (viaClaude ? 4 : 3); i++)
            {
                bool followUp = viaClaude && i == 4;
                var done = new TaskCompletionSource<(string, bool)>();
                void Got(string text, bool err) => done.TrySetResult((text, err));
                long firstText = -1;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                void First(string _) { if (firstText < 0) firstText = clock.ElapsedMilliseconds; }
                runner.Finished += Got;
                runner.TextChanged += First;
                _geminiRunner.Quick = true;
                if (followUp) runner.Run("Quantas palavras você corrigiu na última mensagem?", SystemPrompt, true, null);
                else runner.Run(prompt, viaClaude ? SystemPrompt : FreeSystemPrompt, false, null);
                var finished = await Task.WhenAny(done.Task, Task.Delay(60000));
                runner.Finished -= Got;
                runner.TextChanged -= First;
                var (answer, error) = finished == done.Task ? done.Task.Result : ("(sem resposta em 60 s)", true);
                log.AppendLine($"{(followUp ? "seguinte" : "correção " + i)}: 1ª letra {firstText} ms · fim {clock.ElapsedMilliseconds} ms · erro={error} · {answer.Trim()}");
                await Task.Delay(800);
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // the chat's states for a design review, with no model called (NOTCHY_CHATCRITTEST)
        // the card rising from the start screen to the answer, frame by frame (NOTCHY_CHATRISETEST)
        if (Environment.GetEnvironmentVariable("NOTCHY_CHATRISETEST") == "1")
        {
            await Task.Delay(5000);
            _forcedState = IslandState.Expanded; UpdateState();
            SelectTab(Tab.Chat, false);
            await Task.Delay(1000);
            foreach (var (name, sample) in new[] { ("curto", "I'll let Dash know"), ("longo", "I will work on the next one in the meantime, but I can send you the cuts I've already made so you can check them before tomorrow.") })
            {
                SetContext(new CapturedText(sample, "Discord", IntPtr.Zero, false));
                await ShotAsync(folder, $"{name}_00_inicio", 1500);
                _lastAction = "spelling"; _lastQuestion = "";
                UpdateAnswerHeader();
                _answerText.Inlines.Clear();
                SetThinking(true);
                SetChatView(ChatView.Answer);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (int f = 1; clock.ElapsedMilliseconds < 700; f++)
                    await ShotAsync(folder, $"{name}_{f:00}_{clock.ElapsedMilliseconds:000}ms", 16);
                await ShotAsync(folder, $"{name}_99_fim", 600);
                // the same rise held still at each step (a live frame takes ~150 ms to grab)
                foreach (double y in new[] { 36.0, 27, 18, 9 })
                {
                    _ansCardMove.BeginAnimation(TranslateTransform.YProperty, null);
                    _ansCardMove.Y = y;
                    await ShotAsync(folder, $"{name}_passo_y{y:00}", 50);
                }
                _ansCardMove.Y = 0;
                NewChat();
                await Task.Delay(800);
            }
            _forcedState = null;
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_CHATCRITTEST") == "1")
        {
            await Task.Delay(5000);
            _forcedState = IslandState.Expanded; UpdateState();
            SelectTab(Tab.Chat, false);
            await ShotAsync(folder, "c1_inicio", 1200);
            FlashSub(Loc.T("chat.needctx"));
            await ShotAsync(folder, "c2_sem_contexto", 400);
            SetContext(new CapturedText("Oi, tudo bem? Amanhã a gente se fala sobre o projeto novo, tá bom? Abraço!", "Discord", IntPtr.Zero, true));
            await ShotAsync(folder, "c3_contexto", 3000);
            _lastAction = "explain"; _lastQuestion = "";
            UpdateAnswerHeader();
            _answerText.Inlines.Clear();
            SetThinking(true);
            SetChatView(ChatView.Answer);
            await ShotAsync(folder, "c4_pensando", 900);
            OnChatFinished("**Resumo:** é uma mensagem curta e amigável.\n\n- Cumprimenta a pessoa\n- Marca a conversa sobre o `projeto novo` para amanhã\n- Termina com um abraço", false);
            await ShotAsync(folder, "c5_resposta", 900);
            _lastAction = "ask"; _lastQuestion = "e como eu respondo de um jeito curto?";
            UpdateAnswerHeader();
            OnChatFinished("Algumas opções:\n- **Fechado, até amanhã!**\n- Combinado, falamos amanhã", false);
            await ShotAsync(folder, "c5b_continuacao", 900);
            _lastAction = "spelling";
            _ctxText = new CapturedText("eu nao sei oque fazer amanha, voce pode me ajuda?", "WhatsApp", (IntPtr)1, true);
            UpdateAnswerHeader();
            OnChatFinished("Eu não sei o que fazer amanhã, você pode me ajudar?", false);
            await ShotAsync(folder, "c6_correcao", 900);
            _ctxText = null; _ctxImage = null;
            _lastAction = "ask"; _lastQuestion = "qual a capital da austrália?";
            UpdateAnswerHeader();
            OnChatFinished(Loc.T("chat.err.noclaude"), true);
            await ShotAsync(folder, "c7_erro", 900);
            _chatInput.Clear();
            OnChatFinished(Loc.T("chat.err.gnet"), true);
            await ShotAsync(folder, "c8_erro_rede", 900);
            _chatInput.Clear();
            _forcedState = null;
            Application.Current.Shutdown();
            return;
        }
        // a post on X as the media's title (quick): cut to one line and ~80 letters; on a side at most 3 lines
        if (Environment.GetEnvironmentVariable("NOTCHY_LONGTITLETEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            foreach (var t in new[] { "Mr. Brightside", "Bohemian Rhapsody - Remastered 2011", "Is this Minecraft? 🧱\nYes, made inside the game.", new string('a', 120), "Symphony No. 9 in D minor, Op. 125 \"Choral\": IV. Presto - Allegro assai - Allegro ma non tanto" })
                log.AppendLine($"'{t.Replace("\n", "\\n")}' -> '{MediaService.CleanTitle(t)}'");
            await Task.Delay(5000);
            const string post = "Is this Minecraft? 🧱 Yes, made inside the game. Building a full 3D animation studio in Minecraft: IK/FK rig within your player! Multi-camera cuts, motion paths, volumetric spotlights and a real-time timeline. Change a light's color and the whole scene reacts live. Early test. — Captain Ahoy";
            var place0 = S.Place;
            foreach (var place in new[] { IslandPlace.Top, IslandPlace.Right, IslandPlace.Left })
            {
                S.Place = place;
                ApplySettings();
                _media.Fake(post, "Captain Ahoy", true);
                await Task.Delay(2500);
                var tl = Island.PointToScreen(new Point(0, 0));
                var br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
                var r = new System.Drawing.Rectangle((int)tl.X - 10, (int)tl.Y - 10, (int)(br.X - tl.X) + 20, (int)(br.Y - tl.Y) + 20);
                using (var bmp = new System.Drawing.Bitmap(r.Width, r.Height))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                    bmp.Save(System.IO.Path.Combine(folder, $"titulo_{place}.png"));
                }
                log.AppendLine($"{place}: ilha {Island.ActualWidth:0}x{Island.ActualHeight:0} · texto '{ShownText(CompactText)}' · altura do texto {CompactText.ActualHeight:0}");
                _media.Fake("Outra", "Teste", true); // (a new song each time: its name shows again)
                await Task.Delay(400);
            }
            S.Place = place0;
            ApplySettings();
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // the Chat when Claude Code's sign-in ran out (quick): Claude Code's own error becomes the how-to, with Abrir configurações
        if (Environment.GetEnvironmentVariable("NOTCHY_CHATLOGINERRTEST") == "1")
        {
            await Task.Delay(5000);
            _forcedState = IslandState.Expanded; UpdateState();
            SelectTab(Tab.Chat, false); await Task.Delay(900);
            const string raw = "Failed to authenticate: this login reached its time limit and cannot be renewed. Run `claude auth login` to sign in again, or use `claude setup-token` and set CLAUDE_CODE_OAUTH_TOKEN for unattended jobs";
            _lastAction = "ask"; _lastQuestion = "oi";
            SetChatView(ChatView.Answer);
            OnChatFinished(ClaudeRunner.IsLoginError(raw) ? Loc.T("chat.err.login") : raw, true);
            await Task.Delay(1200);
            var tl = Island.PointToScreen(new Point(0, 0));
            var br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
            var r = new System.Drawing.Rectangle((int)tl.X - 10, (int)tl.Y - 10, (int)(br.X - tl.X) + 20, (int)(br.Y - tl.Y) + 20);
            using (var bmp = new System.Drawing.Bitmap(r.Width, r.Height))
            {
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, "login_erro.png"));
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), $"reconhecido={ClaudeRunner.IsLoginError(raw)} botaoConfig={_settingsButton.Visibility}");
            _chatInput.Clear();
            _forcedState = null;
            Application.Current.Shutdown();
            return;
        }
        // text typed in the chat's box, then Corrigir ortografia (quick): the button fixes what was typed
        if (Environment.GetEnvironmentVariable("NOTCHY_CHATTYPEDTEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            _forcedState = IslandState.Expanded; UpdateState();
            SelectTab(Tab.Chat, false); await Task.Delay(900);
            _chatInput.Text = "eu nao sei oque fazer amanha, voce pode me ajuda?";
            await Task.Delay(300);
            Grab("1_digitado");
            RunChatAction("spelling", "");
            await Task.Delay(1500);
            for (int i = 0; i < 60 && _runner!.Busy; i++) await Task.Delay(500);
            await Task.Delay(800);
            log.AppendLine($"contexto='{_ctxText?.Text}' caixa='{_chatInput.Text}' rótulo='{_answerLabel.Text}' resposta='{_answer.Trim()}'");
            Grab("2_corrigido");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            _forcedState = null;
            Application.Current.Shutdown();
            return;
            void Grab(string name)
            {
                var tl = Island.PointToScreen(new Point(0, 0));
                var br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
                var r = new System.Drawing.Rectangle((int)tl.X - 10, (int)tl.Y - 10, (int)(br.X - tl.X) + 20, (int)(br.Y - tl.Y) + 20);
                using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, name + ".png"));
            }
        }
        // the chat's box focused in a window that isn't active (the stuck-open bug): the island must close
        if (Environment.GetEnvironmentVariable("NOTCHY_CHATFOCUSTEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            _clickOpened = true;
            UpdateState();
            SelectTab(Tab.Chat, false);
            await Task.Delay(900);
            Keyboard.Focus(_chatInput); // (focus without activating the window, as it ended up in daily use)
            await Task.Delay(200);
            log.AppendLine($"aberta: {_state} · campo focado {_chatInput.IsKeyboardFocused} · janela ativa {IsActive}");
            _clickOpened = _hoverActive = _hoverRequested = false; // the mouse left and the click outside happened
            UpdateState();
            await Task.Delay(1200);
            log.AppendLine($"depois de sair: {_state} · campo focado {_chatInput.IsKeyboardFocused} · janela ativa {IsActive}");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            Keyboard.ClearFocus();
            Application.Current.Shutdown();
            return;
        }
        // the chat open on a side (idle, and thinking: a page taller than the tabs), just the island grabbed
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDECHATTEST") == "1")
        {
            await Task.Delay(5000);
            var place0 = S.Place;
            async Task GrabIsland(string name)
            {
                await Task.Delay(900);
                var tl = Island.PointToScreen(new Point(0, 0));
                var br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
                var r = new System.Drawing.Rectangle((int)tl.X - 10, (int)tl.Y - 10, (int)(br.X - tl.X) + 20, (int)(br.Y - tl.Y) + 20);
                using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, name + ".png"));
            }
            foreach (var place in new[] { IslandPlace.Right, IslandPlace.Left, IslandPlace.Top })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(1800);
                _forcedState = IslandState.Expanded;
                UpdateState();
                SelectTab(Tab.Chat, false);
                SetChatView(ChatView.Idle);
                await GrabIsland($"{place}_1_chat");
                _answerLabel.Text = "Corrigir ortografia · Discord";
                _answerText.Inlines.Clear();
                SetThinking(true);
                SetChatView(ChatView.Answer);
                await GrabIsland($"{place}_2_pensando");
                SetChatView(ChatView.Idle);
                _forcedState = null;
                UpdateState();
                await Task.Delay(800);
            }
            S.Place = place0;
            ApplySettings();
            await Task.Delay(1500);
            Application.Current.Shutdown();
            return;
        }
        // dragging, filmed from the drag layer only (no screen grabs): top → right, the drop, then back
        if (Environment.GetEnvironmentVariable("NOTCHY_DRAGTEST") == "1")
        {
            await Task.Delay(5000);
            var place0 = S.Place;
            S.Place = IslandPlace.Top;
            ApplySettings();
            await Task.Delay(2500);
            var wa = SystemParameters.WorkArea;
            int f = 0;
            void Film()
            {
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(700, 500, 96, 96, PixelFormats.Pbgra32);
                var v = new DrawingVisual();
                using (var dc = v.RenderOpen())
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2A, 0x2E, 0x45)), null, new Rect(0, 0, 700, 500));
                    dc.DrawRectangle(new VisualBrush(_dragCanvas) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(wa.Width - 700, wa.Height / 2 - 250, 700, 500) }, null, new Rect(0, 0, 700, 500));
                }
                rtb.Render(v);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using var fs = System.IO.File.Create(System.IO.Path.Combine(folder, $"d{f++:00}.png"));
                enc.Save(fs);
            }
            StartPlaceDrag();
            var path = new[] { new Point(wa.Width / 2, 15), new Point(wa.Width * 0.62, wa.Height * 0.3), new Point(wa.Width * 0.8, wa.Height * 0.45),
                new Point(wa.Width - 320, wa.Height * 0.5), new Point(wa.Width - 200, wa.Height * 0.52), new Point(wa.Width - 120, wa.Height * 0.52), new Point(wa.Width - 50, wa.Height * 0.51) };
            for (int i = 1; i < path.Length; i++)
                for (int k = 1; k <= 4; k++)
                {
                    var a0 = path[i - 1]; var a1 = path[i];
                    MovePlaceDrag(new Point(a0.X + (a1.X - a0.X) * k / 4, a0.Y + (a1.Y - a0.Y) * k / 4));
                    await Task.Delay(45);
                    Film();
                }
            for (int k = 0; k < 6; k++)
            {
                await Task.Delay(50);
                Film();
            }
            // the drop, filmed on the real screen (just the right edge) with the island's numbers
            var dlog = new System.Text.StringBuilder();
            var edge = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
            var er = new System.Drawing.Rectangle(edge.Right - 200, edge.Top + edge.Height / 2 - 150, 200, 300);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            EndPlaceDrag();
            for (int k = 0; k < 40; k++)
            {
                await Task.Delay(16);
                using (var bmp = new System.Drawing.Bitmap(er.Width, er.Height))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(er.Left, er.Top, 0, 0, bmp.Size);
                    bmp.Save(System.IO.Path.Combine(folder, $"r{k:00}.png"));
                }
                dlog.AppendLine($"{k:00} {clock.ElapsedMilliseconds,4} ms · janela {Opacity:0.00} · camada {(_dragLayer != null ? "sim" : "não")} · lugar {_place} · ilha {Island.ActualWidth:0}x{Island.ActualHeight:0} · drop {IslandDrop.X:0},{IslandDrop.Y:0} · escala {IslandScale.ScaleX:0.00} · olhos {IdlePanel.Opacity:0.00} · estado {_state}/{_compactMode}");
            }
            await Task.Delay(1000);
            // and back to the top (numbers only: the top of the screen has the user's windows)
            dlog.AppendLine("---- de volta ao topo");
            StartPlaceDrag();
            var back = new[] { new Point(wa.Width - 50, wa.Height * 0.51), new Point(wa.Width * 0.7, wa.Height * 0.3), new Point(wa.Width / 2 + 40, 60), new Point(wa.Width / 2, 14) };
            for (int i = 1; i < back.Length; i++)
                for (int k = 1; k <= 4; k++)
                {
                    MovePlaceDrag(new Point(back[i - 1].X + (back[i].X - back[i - 1].X) * k / 4, back[i - 1].Y + (back[i].Y - back[i - 1].Y) * k / 4));
                    await Task.Delay(45);
                }
            await Task.Delay(400);
            clock.Restart();
            EndPlaceDrag();
            for (int k = 0; k < 30; k++)
            {
                await Task.Delay(16);
                dlog.AppendLine($"{k:00} {clock.ElapsedMilliseconds,4} ms · janela {Opacity:0.00} · camada {(_dragLayer != null ? "sim" : "não")} · lugar {_place} · ilha {Island.ActualWidth:0}x{Island.ActualHeight:0} · drop {IslandDrop.X:0},{IslandDrop.Y:0} · olhos {IdlePanel.Opacity:0.00} · estado {_state}/{_compactMode}");
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "drop.txt"), dlog.ToString());
            await Task.Delay(800);
            var full = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
            var b = new System.Drawing.Rectangle(full.Right - 300, full.Top + full.Height / 2 - 200, 300, 400); // (just the right edge)
            using (var bmp = new System.Drawing.Bitmap(b.Width, b.Height))
            {
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(b.Left, b.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, "z_solto_direita.png"));
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), $"lugar: {_place} · S.Place {S.Place}");
            S.Place = place0;
            AppSettings.Commit();
            await Task.Delay(1500);
            Application.Current.Shutdown();
            return;
        }
        // Posição: the settings page (rules in memory only), a rule for the app in front, the drag layer
        if (Environment.GetEnvironmentVariable("NOTCHY_PLACETEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            var place0 = S.Place;
            var rules0 = S.PlaceRules.ToList();
            void ShotScreen(string name)
            {
                var full = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                var b = new System.Drawing.Rectangle(full.Right - 420, full.Top, 420, full.Height); // (just the right edge: the user's windows stay out)
                using var bmp = new System.Drawing.Bitmap(b.Width, b.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(b.Left, b.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, name + ".png"));
            }
            // 1 · the page
            S.PlaceRules.Add(new PlaceRule { Process = "zen", Name = "Zen", When = PlaceWhen.Fullscreen, Place = IslandPlace.Right });
            S.PlaceRules.Add(new PlaceRule { Process = "Adobe Premiere Pro", Name = "Premiere Pro", When = PlaceWhen.Front, Place = IslandPlace.Left, On = false });
            var psw = new SettingsWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = 100, Top = 100 };
            psw.Show();
            psw.ShowPage("place");
            await Task.Delay(900);
            {
                var root = (FrameworkElement)psw.Content;
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)psw.ActualWidth, (int)psw.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                var host = new DrawingVisual();
                using (var dc = host.RenderOpen())
                    dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, psw.ActualWidth, psw.ActualHeight));
                rtb.Render(host);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using var fs = System.IO.File.Create(System.IO.Path.Combine(folder, "1_aba_posicao.png"));
                enc.Save(fs);
            }
            psw.Close();
            S.PlaceRules.Clear();
            await Task.Delay(800);
            // 2 · a rule for the app in front now: the island goes right, then back when it's gone
            var (fgw, fgp) = Native.Foreground();
            string proc = ProcessName(fgp);
            log.AppendLine($"app na frente: {proc} · enche a tela: {Native.FillsPrimaryScreen(fgw)} · lugar: {_place}");
            S.PlaceRules.Add(new PlaceRule { Process = proc, Name = proc, When = PlaceWhen.Front, Place = IslandPlace.Right });
            await Task.Delay(2500);
            log.AppendLine($"com a regra: {_place} (regra {_rulePlace})");
            ShotScreen("2_regra_direita");
            S.PlaceRules[0].When = PlaceWhen.Fullscreen;
            await Task.Delay(2500);
            log.AppendLine($"regra só em tela cheia: {_place} (regra {_rulePlace})");
            S.PlaceRules.Clear();
            await Task.Delay(2500);
            log.AppendLine($"sem a regra: {_place} (regra {_rulePlace})");
            ShotScreen("3_sem_regra");
            // 3 · dragging: the spots, carried, snapped to the left, dropped there (then back to top)
            StartPlaceDrag();
            await Task.Delay(300);
            var wa = SystemParameters.WorkArea;
            MovePlaceDrag(new Point(wa.Width * 0.4, wa.Height * 0.45));
            await Task.Delay(300);
            MovePlaceDrag(new Point(wa.Width - 60, wa.Height * 0.5 + 30));
            await Task.Delay(400);
            ShotScreen("5_ima_direita");
            log.AppendLine($"encaixe: {_dragSnap}");
            EndPlaceDrag();
            await Task.Delay(1500);
            log.AppendLine($"solto: {_place} · S.Place {S.Place}");
            ShotScreen("6_solto_direita");
            S.Place = place0;
            S.PlaceRules = rules0;
            AppSettings.Commit();
            await Task.Delay(1500);
            log.AppendLine($"de volta: {_place}");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "log.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // a finished download's card: a picture and a file with an icon, top, right, left
        if (Environment.GetEnvironmentVariable("NOTCHY_DLCARDTEST") is { Length: > 0 } dlFiles)
        {
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            var place0 = S.Place;
            await Task.Delay(6000);
            _media.Fake("", "", false);
            foreach (var place in new[] { IslandPlace.Top, IslandPlace.Right, IslandPlace.Left })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(2000);
                double gx = place == IslandPlace.Top ? wa.Left + wa.Width / 2 - 300 : place == IslandPlace.Left ? wa.Left : wa.Right - 560;
                double gy = place == IslandPlace.Top ? wa.Top : wa.Top + wa.Height * SideCenterAt - 260;
                double gw = place == IslandPlace.Top ? 600 : 560, gh = place == IslandPlace.Top ? 380 : 560;
                var grab = new System.Drawing.Rectangle((int)(gx * dpiS.DpiScaleX), (int)(gy * dpiS.DpiScaleY), (int)(gw * dpiS.DpiScaleX), (int)(gh * dpiS.DpiScaleY));
                async Task Grab(string name, int wait)
                {
                    await Task.Delay(wait);
                    using var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height);
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                    bmp.Save(System.IO.Path.Combine(folder, $"{place}_{name}.png"));
                }
                int k = 0;
                foreach (var file in dlFiles.Split('|'))
                {
                    Happy();
                    ShowDownloadCard(file);
                    await Grab($"{++k}_card", 700);
                    _hoverActive = true;
                    UpdateState();
                    await Grab($"{k}_ilha_aberta", 900);
                    _hoverActive = false;
                    UpdateState();
                    DismissNotice();
                    _holdOpenAfterPill = false;
                    UpdateState();
                    await Task.Delay(1200);
                }
            }
            S.Place = place0;
            ApplySettings();
            await Task.Delay(500);
            Application.Current.Shutdown();
            return;
        }
        // a screenshot's card under the island, in line with a notification: top, right, left
        if (Environment.GetEnvironmentVariable("NOTCHY_SHOTCARDTEST") == "1")
        {
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            var place0 = S.Place;
            await Task.Delay(6000);
            _media.Fake("", "", false);
            int pw = 320, ph = 200;
            var px = new byte[pw * ph * 4];
            for (int y = 0; y < ph; y++)
                for (int x = 0; x < pw; x++)
                {
                    int i = (y * pw + x) * 4;
                    px[i] = (byte)(200 - x / 3); px[i + 1] = (byte)(80 + y / 2); px[i + 2] = (byte)(90 + x / 2); px[i + 3] = 255;
                }
            var pic = System.Windows.Media.Imaging.BitmapSource.Create(pw, ph, 96, 96, PixelFormats.Bgra32, null, px, pw * 4);
            foreach (var place in new[] { IslandPlace.Top, IslandPlace.Right, IslandPlace.Left })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(2000);
                double gx = place == IslandPlace.Top ? wa.Left + wa.Width / 2 - 300 : place == IslandPlace.Left ? wa.Left : wa.Right - 560;
                double gy = place == IslandPlace.Top ? wa.Top : wa.Top + wa.Height * SideCenterAt - 260;
                double gw = place == IslandPlace.Top ? 600 : 560, gh = place == IslandPlace.Top ? 380 : 560;
                var grab = new System.Drawing.Rectangle((int)(gx * dpiS.DpiScaleX), (int)(gy * dpiS.DpiScaleY), (int)(gw * dpiS.DpiScaleX), (int)(gh * dpiS.DpiScaleY));
                async Task Grab(string name, int wait)
                {
                    await Task.Delay(wait);
                    using var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height);
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                    bmp.Save(System.IO.Path.Combine(folder, $"{place}_{name}.png"));
                }
                ShowShotNotice(pic, Loc.T("cap.copied"), null, CaptureAction.Copy);
                await Grab("1_chega", 120);
                await Grab("2_card", 700);
                _noticeQueue.Enqueue(new Notice(7, "WhatsApp", "", "Rafael", "Já chegou no trabalho?", DateTime.Now, null, false) { Accent = Color.FromRgb(0x25, 0xD3, 0x66) });
                UpdateNoticeCount();
                await Grab("3_fila", 300);
                _hoverActive = true;
                UpdateState();
                await Grab("4_ilha_aberta", 900);
                DismissNotice();
                await Grab("5_notificacao_assume", 900);
                _hoverActive = _holdOpenAfterPill = false; // (as if the mouse had come back and left)
                UpdateState();
                await Grab("6_ilha_fecha", 1200);
                DismissNotice();
                await Task.Delay(1500);
            }
            S.Place = place0;
            ApplySettings();
            await Task.Delay(500);
            Application.Current.Shutdown();
            return;
        }
        // the outputs list beside the standing volume bar: both sides, the three sizes
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDEDEVTEST") == "1")
        {
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            var size0 = S.Size;
            var place0 = S.Place;
            await Task.Delay(6000);
            _media.Fake("", "", false);
            foreach (var size in new[] { IslandSize.Compact, IslandSize.Normal, IslandSize.Large })
            foreach (var place in new[] { IslandPlace.Right, IslandPlace.Left })
            {
                S.Size = size;
                S.Place = place;
                ApplySettings();
                await Task.Delay(2000);
                var grab = new System.Drawing.Rectangle((int)((place == IslandPlace.Left ? wa.Left : wa.Right - 420) * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 200) * dpiS.DpiScaleY), (int)(420 * dpiS.DpiScaleX), (int)(400 * dpiS.DpiScaleY));
                async Task Grab(string name, int wait)
                {
                    await Task.Delay(wait);
                    using var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height);
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                    bmp.Save(System.IO.Path.Combine(folder, $"{size}_{place}_{name}.png"));
                }
                ShowVolumeLevel(0.6, false);
                _volumeOsdUntil = DateTime.UtcNow.AddSeconds(8);
                UpdateState();
                _levelHover = true;
                await Grab("1_botao", 700);
                SetDeviceListOpen(true);
                await Grab("2_abrindo", 150);
                await Grab("3_aberta", 700);
                SetDeviceListOpen(false);
                _levelHover = false;
                await Grab("4_fechada", 700);
                _volumeOsdUntil = DateTime.UtcNow;
                UpdateState();
                await Task.Delay(1200);
            }
            S.Size = size0;
            S.Place = place0;
            ApplySettings();
            await Task.Delay(500);
            Application.Current.Shutdown();
            return;
        }
        // the island open on a side: every tab, on the right and on the left, from the real screen
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDEOPENTEST") == "1")
        {
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            var log = new System.Text.StringBuilder();
            await Task.Delay(6000);
            _media.Fake("Waking up", "Teste", true);
            // some files on the shelf (made-up, in the test folder; not saved)
            var shelfFiles = new[] { "Anne's Voice.wav", "Dash_2026-11-14.mp4", "Pretending_to_be.wav", "capa.png", "roteiro.docx", "thumb_final.jpg", "B ROLL.mp4", "notas.txt", "trilha.mp3", "logo.svg", "planilha.xlsx", "intro.mp4" }
                .Select(n => { var p = System.IO.Path.Combine(folder, n); System.IO.File.WriteAllText(p, "x"); return p; }).ToList();
            _shelf.Clear();
            _shelf.AddRange(shelfFiles);
            RenderShelf();
            var places = Environment.GetEnvironmentVariable("NOTCHY_SIDEOPENTOP") == "1" ? new[] { IslandPlace.Top } : new[] { IslandPlace.Right, IslandPlace.Left };
            foreach (var place in places)
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(2000);
                _forcedState = IslandState.Expanded;
                UpdateState();
                await Task.Delay(800);
                var grab = place == IslandPlace.Top
                    ? new System.Drawing.Rectangle((int)((wa.Left + wa.Width / 2 - 300) * dpiS.DpiScaleX), (int)(wa.Top * dpiS.DpiScaleY), (int)(600 * dpiS.DpiScaleX), (int)(400 * dpiS.DpiScaleY))
                    : new System.Drawing.Rectangle((int)((place == IslandPlace.Left ? wa.Left : wa.Right - 600) * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 280) * dpiS.DpiScaleY), (int)(600 * dpiS.DpiScaleX), (int)(560 * dpiS.DpiScaleY));
                foreach (var tab in new[] { Tab.Home, Tab.Claude, Tab.Music, Tab.Chat, Tab.Focus, Tab.Clock, Tab.Shelf, Tab.Clip, Tab.Downloads })
                {
                    SelectTab(tab, animate: true);
                    await Task.Delay(700);
                    using (var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                        bmp.Save(System.IO.Path.Combine(folder, $"{place}_{(int)tab:00}_{tab}.png"));
                    }
                    log.AppendLine($"{place} {tab}: ilha={Island.ActualWidth:0}x{Island.ActualHeight:0} painel={ExpandedPanel.ActualWidth:0}x{ExpandedPanel.ActualHeight:0} pilula={NavPill.ActualWidth:0}x{NavPill.ActualHeight:0} y={NavPillX.Y:0}");
                }
                SelectTab(Tab.Home, animate: false);
                _forcedState = null;
                UpdateState();
                await Task.Delay(1500);
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "open-log.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // the opening animation on the right, on the left and at the top, filmed from the real screen
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDEINTROTEST") == "1")
        {
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            await Task.Delay(6000);
            _media.Fake("", "", false);
            foreach (var place in new[] { IslandPlace.Right, IslandPlace.Left, IslandPlace.Top })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(2000);
                var grab = place == IslandPlace.Top
                    ? new System.Drawing.Rectangle((int)((wa.Left + wa.Width / 2 - 100) * dpiS.DpiScaleX), (int)(wa.Top * dpiS.DpiScaleY), (int)(200 * dpiS.DpiScaleX), (int)(80 * dpiS.DpiScaleY))
                    : new System.Drawing.Rectangle((int)((place == IslandPlace.Left ? wa.Left : wa.Right - 100) * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 70) * dpiS.DpiScaleY), (int)(100 * dpiS.DpiScaleX), (int)(140 * dpiS.DpiScaleY));
                PlayIntro();
                var t0 = DateTime.UtcNow;
                for (int f = 0; (DateTime.UtcNow - t0).TotalMilliseconds < 4300; f++)
                {
                    using (var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                        bmp.Save(System.IO.Path.Combine(folder, $"{place}_{f:00}.png"));
                    }
                    await Task.Delay(90);
                }
                await Task.Delay(800);
            }
            Application.Current.Shutdown();
            return;
        }
        // music + Claude + a download: Claude finishes first (its eyes travel to the download bubble), then starts again
        // (back to Claude's), on the right and on the left, filmed from the real screen
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDETRIPTEST") == "1")
        {
            S.ClaudeShowInCompact = true;
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            var log = new System.Text.StringBuilder();
            await Task.Delay(7000);
            foreach (var place in new[] { IslandPlace.Right, IslandPlace.Left })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(1500);
                double x = place == IslandPlace.Left ? wa.Left : wa.Right - 160;
                var grab = new System.Drawing.Rectangle((int)(x * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 200) * dpiS.DpiScaleY), (int)(160 * dpiS.DpiScaleX), (int)(400 * dpiS.DpiScaleY));
                async Task Film(string name, int ms)
                {
                    var t0 = DateTime.UtcNow;
                    for (int f = 0; (DateTime.UtcNow - t0).TotalMilliseconds < ms; f++)
                    {
                        using (var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height))
                        {
                            using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                            bmp.Save(System.IO.Path.Combine(folder, $"{place}_{name}_{f:00}.png"));
                        }
                        log.AppendLine($"{place}_{name}_{f:00} {(DateTime.UtcNow - t0).TotalMilliseconds:0}ms viagem={EyeTripActive} {TripProgress:0.00} podTrip={PodTrip.Y:0} dlTrip={DlPodTrip.Y:0} brilho={EyeTripGlow.Opacity:0.00} x={EyeTripGlowX.X:0} y={EyeTripGlowX.Y:0} claude={ClaudePod.Visibility}:{ClaudePod.Opacity:0.00} dl={DownloadPod.Visibility}");
                        await Task.Delay(40);
                    }
                }
                _media.Fake("Waking up", "Teste", true);
                _transfers.Fake = new TransferInfo(TransferKind.Download, "filme.mp4", 1, 0.3, 300_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70));
                PollTransfers();
                _claude.FakeWorking(true);
                UpdateState();
                await Task.Delay(3000);
                _claude.FakeDone();
                await Task.Delay(2700);
                await Film("a_claude_done", 1800);
                await Task.Delay(1000);
                _claude.FakeWorking(true);
                await Film("b_claude_again", 2000);
                _claude.FakeWorking(false);
                _media.Fake("", "", false);
                _transfers.Fake = null;
                PollTransfers();
                UpdateState();
                await Task.Delay(2500);
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "trip-log.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // Claude + music + download + a notification at once, on the left and on the right (quick)
        if (Environment.GetEnvironmentVariable("NOTCHY_IDLEWATCH") == "1")
        {
            await IdleWatchAsync(folder);
            Application.Current.Shutdown();
            return;
        }

        // what the island costs at rest (CPU of this process), with parts of it switched off in turn
        if (Environment.GetEnvironmentVariable("NOTCHY_IDLECOST") == "1")
        {
            await Task.Delay(1000);
            var log = new System.Text.StringBuilder();
            log.AppendLine($"estado={_state} vsync={_vsync} música={_media.HasSession}/{_media.IsPlaying} tab={_tab}");
            async Task Cost(string name)
            {
                var me = System.Diagnostics.Process.GetCurrentProcess();
                await Task.Delay(1500);
                me.Refresh();
                var c0 = me.TotalProcessorTime;
                await Task.Delay(8000);
                me.Refresh();
                log.AppendLine($"{name}: {(me.TotalProcessorTime - c0).TotalMilliseconds / 80:0.0}% de um núcleo  (vsync={_vsync})");
            }
            for (int k = 0; k < 14; k++) await Cost($"{(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds:0}s após abrir");
            _testNoFrame = true;
            await Cost("sem OnFrame");
            _testNoFrame = false;
            Island.Visibility = Visibility.Hidden;
            await Cost("ilha escondida");
            Island.Visibility = Visibility.Visible;
            Visibility = Visibility.Hidden;
            await Cost("janela escondida");
            Visibility = Visibility.Visible;
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "idlecost.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }

        // 3.0: every tab at the top at the one fixed height (NOTCHY_TOPALLTEST, NOTCHY_TOPALLTABS=Music,Chat to pick some)
        if (Environment.GetEnvironmentVariable("NOTCHY_TOPALLTEST") == "1")
        {
            await Task.Delay(5000);
            var place0 = S.Place;
            S.Place = Environment.GetEnvironmentVariable("NOTCHY_TOPALLPLACE") switch { "Right" => IslandPlace.Right, "Left" => IslandPlace.Left, _ => IslandPlace.Top };
            ApplySettings();
            await Task.Delay(1500);
            _claude.FakeWorking(true);
            _media.Fake("Waking up", "Teste", true);
            _transfers.Fake = new TransferInfo(TransferKind.Download, "filme.mp4", 1, 0.07, 70_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70));
            PollTransfers();
            _forcedState = IslandState.Expanded;
            UpdateState();
            var only = Environment.GetEnvironmentVariable("NOTCHY_TOPALLTABS")?.Split(',');
            var log = new System.Text.StringBuilder();
            foreach (Tab t in Enum.GetValues(typeof(Tab)))
            {
                if (only != null && !only.Contains(t.ToString())) continue;
                SelectTab(t, false);
                await ShotAsync(folder, $"top_{(int)t}_{t}", 1200);
                log.AppendLine($"{t}: ilha {Island.ActualHeight:0} página {TabElement(t).RenderSize.Height:0}");
            }
            if (only != null && only.Contains("HoverPage"))
            {
                // the mouse over a widget (3D on) while the page changes: no picture left behind (only in memory)
                _widgetTestNoSave = true;
                var saved = S.Widgets;
                SelectTab(Tab.Home, false);
                S.Widgets = new()
                {
                    new() { Id = "weather", W = 2, H = 1 }, new() { Id = "devices", W = 2, H = 1 }, new() { Id = "clock", W = 2, H = 1 }, new() { Id = "downloads", W = 2, H = 1 },
                    new() { Id = "music", W = 2, H = 2 }
                };
                _widgetPage = 0;
                ArrangeHomeCards();
                await Task.Delay(1200);
                foreach (int to in new[] { 1, 0 })
                {
                    var w = Card(to == 1 ? "devices" : "music");
                    w.Button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
                    w.Button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseMoveEvent });
                    await Task.Delay(400);
                    int planes = _tilts.Count(t => t.View != null);
                    ShowWidgetPage(to);
                    await ShotAsync(folder, $"h_{to}_meio", 120);
                    int planesAfter = _tilts.Count(t => t.View != null && t != _artTilt);
                    bool flatHidden = _tilts.Any(t => t != _artTilt && t.Flat.Opacity < 0.5);
                    await ShotAsync(folder, $"h_{to}_fim", 500);
                    log.AppendLine($"para a página {to + 1}: planos 3D antes {planes}, durante o deslize {planesAfter}, algum widget escondido sob o 3D: {flatHidden}");
                }
                S.Widgets = saved;
                _widgetPage = 0;
                ArrangeHomeCards();
                _widgetTestNoSave = false;
            }
            if (only != null && only.Contains("Drag2"))
            {
                // the user's case: Música 2×2 on page 2 dragged to page 1, which has two 2×1; then one held in the list and
                // dropped on the home page; the list's pictures (only in memory: nothing saved)
                _widgetTestNoSave = true;
                _tiltOffForTest = true;
                var saved = S.Widgets;
                SelectTab(Tab.Home, false);
                S.Widgets = new() { new() { Id = "weather", W = 2, H = 1 }, new() { Id = "devices", W = 2, H = 1 }, new() { Id = "music", W = 2, H = 2 } };
                _widgetPage = 1;
                ArrangeHomeCards();
                await Task.Delay(1200);
                EnterWidgetEdit();
                await ShotAsync(folder, "d_1_musica_na_pagina2", 500);
                string Order() => string.Join(", ", PackWidgets(Widgets, out _).Select((a, i) => $"{Widgets[i].Id} {Widgets[i].W}x{Widgets[i].H} p{a.page + 1} l{a.row} c{a.col}"));
                log.AppendLine("antes: " + Order());
                var mc = Card("music");
                var med = _widgetEditors["music"];
                var r = _widgetRects["music"];
                var p0 = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
                BeginWidgetDrag(mc, med, p0, pickedUp: true);
                for (int k = 1; k <= 8; k++) { DragWidget(mc, med, new Point(p0.X - k * (p0.X - 6) / 8, p0.Y)); await Task.Delay(40); }
                var t0 = DateTime.Now;
                while ((DateTime.Now - t0).TotalMilliseconds < 800)
                {
                    DragWidget(mc, med, new Point(6, p0.Y));
                    log.AppendLine($"   borda: movendo={_dragMoving} arrastando={_draggingWidget?.Id} desde={(_dragEdgeSince == DateTime.MinValue ? "-" : ((int)(DateTime.Now - _dragEdgeSince).TotalMilliseconds).ToString())} captura={med.IsMouseCaptured} página={_widgetPage}");
                    await Task.Delay(50);
                }
                log.AppendLine($"na borda esquerda: página {_widgetPage + 1}");
                // held over the left half of page 1
                for (int k = 0; k < 8; k++) { DragWidget(mc, med, new Point(40 + k * 10, 100)); await Task.Delay(60); }
                await ShotAsync(folder, "d_2_arrastando_na_pagina1", 300);
                DropWidget(mc, med);
                await ShotAsync(folder, "d_3_soltou", 700);
                log.AppendLine("depois: " + Order());
                // from the list: Calendário 1×1 carried to the home page and dropped at the bottom right
                OpenWidgetsList();
                await Task.Delay(700);
                PickFromList(Card("calendar"), 1, 1, 0);
                await Task.Delay(400);
                var cc = Card("calendar");
                var ced = _widgetEditors["calendar"];
                for (int k = 0; k < 10; k++) { DragWidget(cc, ced, new Point(300 + k * 8, 120 + k * 4)); await Task.Delay(60); }
                await ShotAsync(folder, "d_4_trazido_da_lista", 200);
                DropWidget(cc, ced);
                await ShotAsync(folder, "d_5_soltou_da_lista", 700);
                log.AppendLine("da lista: " + Order());
                // the list's pictures
                _openWidgetRow = "devices";
                OpenWidgetsList();
                await ShotAsync(folder, "d_6_lista_miniaturas", 1000);
                CloseSubPage(animate: false);
                _openWidgetRow = null;
                ExitWidgetEdit();
                S.Widgets = saved;
                _widgetPage = 0;
                ArrangeHomeCards();
                _widgetTestNoSave = false;
            }
            if (only != null && only.Contains("PageAnim"))
            {
                // the page change, frame by frame (prints every 50 ms), forward and back, out of and in edit mode
                _widgetTestNoSave = true;
                _tiltOffForTest = true;
                var saved = S.Widgets;
                SelectTab(Tab.Home, false);
                S.Widgets = new()
                {
                    new() { Id = "weather", W = 2, H = 1 }, new() { Id = "devices", W = 2, H = 1 }, new() { Id = "clock", W = 2, H = 1 }, new() { Id = "downloads", W = 2, H = 1 },
                    new() { Id = "music", W = 2, H = 2 }, new() { Id = "claude", W = 1, H = 1 }
                };
                _widgetPage = 0;
                ArrangeHomeCards();
                await Task.Delay(1500);
                foreach (bool editing in new[] { false, true })
                {
                    if (editing) { EnterWidgetEdit(); await Task.Delay(500); }
                    foreach (int to in new[] { 1, 0 })
                    {
                        ShowWidgetPage(to);
                        for (int k = 0; k < 9; k++) await ShotAsync(folder, $"pa_{(editing ? "ed" : "n")}_{to}_{k}", k == 0 ? 0 : 50);
                        await Task.Delay(400);
                    }
                }
                ExitWidgetEdit();
                S.Widgets = saved;
                _widgetPage = 0;
                ArrangeHomeCards();
                _widgetTestNoSave = false;
            }
            if (only != null && only.Contains("WidgetPerf"))
            {
                // editing, measured with the home page in sight: frames while wiggling, resizing, adding (a new page),
                // changing page and dragging to the edge; prints half-way (only in memory: nothing saved)
                _widgetTestNoSave = true;
                _tiltOffForTest = true;
                void Step(string text) => System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "passos.txt"), $"{DateTime.Now:HH:mm:ss.fff} {text}" + Environment.NewLine);
                Step("início");
                var saved = S.Widgets;
                SelectTab(Tab.Home, false);
                S.Widgets = new()
                {
                    new() { Id = "music", W = 2, H = 1 }, new() { Id = "weather", W = 2, H = 1 }, new() { Id = "devices", W = 2, H = 1 }, new() { Id = "downloads", W = 2, H = 1 }
                };
                _widgetPage = 0;
                ArrangeHomeCards();
                await Task.Delay(1500);
                async Task<string> Frames(string what, int ms, string? shot = null)
                {
                    var gaps = new List<double>();
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    double last = 0;
                    EventHandler tick = (_, _) => { double now = clock.Elapsed.TotalMilliseconds; if (last > 0) gaps.Add(now - last); last = now; };
                    CompositionTarget.Rendering += tick;
                    if (shot != null) { await ShotAsync(folder, shot, 150); await Task.Delay(Math.Max(0, ms - 150)); }
                    else await Task.Delay(ms);
                    CompositionTarget.Rendering -= tick;
                    gaps.Sort();
                    return gaps.Count == 0 ? $"{what}: sem quadros" : $"{what}: {gaps.Count} quadros, média {gaps.Average():0.0} ms, pior {gaps[^1]:0} ms, 95% {gaps[(int)(gaps.Count * 0.95)]:0} ms";
                }
                Step("antes: " + nameof(Frames));log.AppendLine(await Frames("parado", 1500));
                Step("EnterWidgetEdit();");
                EnterWidgetEdit();
                Step("antes: " + nameof(Frames));log.AppendLine(await Frames("tremendo", 2500));
                await ShotAsync(folder, "p_1_tremendo", 0);
                Step("redimensionar");
                S.Widgets[0].W = 2; S.Widgets[0].H = 2;
                LayoutWidgets(animate: true);
                Step("antes: " + nameof(Frames));log.AppendLine(await Frames("redimensionando Música 2x1→2x2", 700, "p_2_redimensionando"));
                Step("adicionar");
                Widgets.Add(new WidgetSpec { Id = Environment.GetEnvironmentVariable("NOTCHY_PERFADD") ?? "clock", W = 2, H = 1 });
                LayoutWidgets(animate: true);
                UpdateExtraCards();
                Step("antes: " + nameof(Frames));log.AppendLine(await Frames($"adicionando (agora {_widgetPageCount} páginas)", 700));
                Step("ShowWidgetPage(1);");
                ShowWidgetPage(1);
                Step("antes: " + nameof(Frames));log.AppendLine(await Frames("indo para a página 2", 700, "p_3_meio_da_troca"));
                await ShotAsync(folder, "p_4_pagina2", 0);
                Step("ShowWidgetPage(0);");
                ShowWidgetPage(0);
                Step("antes: " + nameof(Frames));log.AppendLine(await Frames("voltando para a página 1", 700, "p_5_meio_da_volta"));
                // dragging the Clima widget to the right edge: it goes to the next page
                var wc = Card("weather");
                var ed = _widgetEditors["weather"];
                var r0 = _widgetRects["weather"];
                var start = new Point(r0.X + r0.Width / 2, r0.Y + r0.Height / 2);
                log.AppendLine($"Clima em {r0} · célula {CellW:0}x{CellH:0} · página {WidgetPageWidth:0}");
                Step("BeginWidgetDrag(wc, ed, start, pickedUp: true);");
                BeginWidgetDrag(wc, ed, start, pickedUp: true);
                for (int k = 1; k <= 10; k++) { DragWidget(wc, ed, new Point(start.X + k * (WidgetPageWidth - 6 - start.X) / 10, start.Y)); await Task.Delay(40); }
                await ShotAsync(folder, "p_6_arrastando", 100);
                var t0 = DateTime.Now;
                while ((DateTime.Now - t0).TotalMilliseconds < 900) { DragWidget(wc, ed, new Point(WidgetPageWidth - 6, start.Y)); await Task.Delay(50); }
                log.AppendLine($"arrastar até a borda: agora na página {_widgetPage + 1} de {_widgetPageCount}");
                DragWidget(wc, ed, new Point(WidgetPageWidth / 2, start.Y));
                await Task.Delay(300);
                Step("DropWidget(wc, ed);");
                DropWidget(wc, ed);
                Step("antes: " + nameof(Frames));log.AppendLine(await Frames("soltando", 700, "p_7_soltou"));
                log.AppendLine("ordem: " + string.Join(", ", Widgets.Select(w => $"{w.Id} {w.W}x{w.H}")) + $" · página {_widgetPage + 1}");
                Step("ExitWidgetEdit();");
                ExitWidgetEdit();
                Step("antes: " + nameof(Frames));log.AppendLine(await Frames("saindo da edição", 700));
                await ShotAsync(folder, "p_8_fora", 0);
                S.Widgets = saved;
                _widgetPage = 0;
                ArrangeHomeCards();
                _widgetTestNoSave = false;
            }
            if (only != null && only.Contains("Perf"))
            {
                // open and close the island a few times drawn by the GPU, then by the processor: perf.log gets a line each
                _claude.FakeWorking(false);
                _transfers.Fake = null;
                PollTransfers();
                foreach (bool cpu in new[] { false, true })
                {
                    SetCpuRender(cpu);
                    for (int i = 0; i < 4; i++)
                    {
                        _forcedState = IslandState.Idle;
                        UpdateState();
                        await Task.Delay(2600);
                        _forcedState = IslandState.Expanded;
                        UpdateState();
                        await Task.Delay(900);
                        SelectTab(i % 2 == 0 ? Tab.Music : Tab.Home, animate: true);
                        await Task.Delay(900);
                    }
                }
                _forcedState = IslandState.Idle;
                UpdateState();
                await Task.Delay(2600);
                SetCpuRender(false);
            }
            if (only != null && only.Contains("NavQuick"))
            {
                // quick tab changes (a click every 80 ms, then every 200 ms): the highlight must still slide, not jump
                SelectTab(Tab.Home, false);
                await Task.Delay(1500);
                var row = (FrameworkElement)NavBar.Parent;
                foreach (var (gap, name) in new[] { (80, "nq_80ms"), (200, "nq_200ms") })
                {
                    var frames = new List<(string, System.Windows.Media.Imaging.BitmapSource)>();
                    var t0 = DateTime.Now;
                    var tabs = new[] { Tab.Music, Tab.Focus, Tab.Shelf, Tab.Downloads };
                    int next = 0;
                    var nextAt = DateTime.Now;
                    while ((DateTime.Now - t0).TotalMilliseconds < gap * tabs.Length + 500)
                    {
                        if (next < tabs.Length && DateTime.Now >= nextAt) { SelectTab(tabs[next++], animate: true); nextAt = DateTime.Now.AddMilliseconds(gap); }
                        await Task.Delay(20);
                        frames.Add(($"{(DateTime.Now - t0).TotalMilliseconds:0} ms · {_tab} · x={NavPillX.X:0}", Snap(row)));
                    }
                    SaveSheet(folder, name, frames.Where((_, i) => i % 2 == 0).ToList(), 2);
                    log.AppendLine($"{name}: " + string.Join(" ", frames.Select(f => f.Item1.Split("x=")[1])));
                    SelectTab(Tab.Home, false);
                    await Task.Delay(800);
                }
            }
            if (only != null && only.Contains("NavFrames"))
            {
                // the tab names opening and closing in the row of tabs, frame by frame
                SelectTab(Tab.Home, false);
                await Task.Delay(1200);
                var row = (FrameworkElement)NavBar.Parent;
                foreach (var (to, name) in new[] { (Tab.Music, "nf_musica"), (Tab.Clip, "nf_copiados"), (Tab.Home, "nf_inicio") })
                {
                    var frames = new List<(string, System.Windows.Media.Imaging.BitmapSource)>();
                    var t0 = DateTime.Now;
                    SelectTab(to, animate: true);
                    for (int i = 0; i < 12; i++)
                    {
                        await Task.Delay(35);
                        frames.Add(($"{(DateTime.Now - t0).TotalMilliseconds:0} ms", Snap(row)));
                    }
                    SaveSheet(folder, name, frames, 2);
                    await Task.Delay(600);
                }
            }
            if (only != null && only.Contains("BigDownload"))
            {
                // big downloads, written bit by bit for a few seconds like the browsers do: seen while they grow, then done once
                _transfers.WatchAlways = true;
                var got = new List<string>();
                Action<TransferKind, string, string?> seen = (k, n, p) => { lock (got) got.Add(n); };
                Action<string> failed = n => { lock (got) got.Add("CANCELADO " + n); };
                _transfers.Fake = null; // (the island's other tests leave a made-up download running)
                PollTransfers();
                _transfers.Finished += seen;
                _transfers.Failed += failed;
                await Task.Delay(5000);
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "notchy-teste-downloads");
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(dir, "escolhida"));
                var chunk = new byte[2 * 1024 * 1024];
                async Task Big(string what, string[] names, string final, int seconds)
                {
                    // names: the temp's names in turn (Chrome renames it once a moment in); final: the file it becomes
                    string path = System.IO.Path.Combine(dir, names[0]);
                    int steps = seconds * 5, seenGrowing = 0;
                    string shown = "";
                    var fs = new System.IO.FileStream(path, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
                    for (int i = 0; i < steps; i++)
                    {
                        await fs.WriteAsync(chunk);
                        await fs.FlushAsync();
                        if (names.Length > 1 && i == 5)
                        {
                            fs.Dispose();
                            string next = System.IO.Path.Combine(dir, names[1]);
                            System.IO.File.Move(path, next);
                            path = next;
                            fs = new System.IO.FileStream(path, System.IO.FileMode.Append, System.IO.FileAccess.Write, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
                        }
                        await Task.Delay(200);
                        if (_transfers.Current is { Kind: TransferKind.Download } t) { seenGrowing++; shown = $"{t.Name} {t.Bytes / 1048576} MB"; }
                    }
                    fs.Dispose();
                    System.IO.File.Move(path, System.IO.Path.Combine(dir, final));
                    await Task.Delay(3000);
                    string name = System.IO.Path.GetFileName(final);
                    int done; lock (got) done = got.Count(g => g == name);
                    log.AppendLine($"download grande {what}: visto crescendo em {seenGrowing} de {steps} olhadas (último: {shown}); concluído {done} vez(es) → {(seenGrowing > steps / 2 && done == 1 ? "ok" : "ERRO")}");
                }
                await Big("Edge", new[] { "Unconfirmed 551234.crdownload" }, "video-edge.mp4", 5);
                await Big("Chrome (troca de nome no meio)", new[] { "Unconfirmed 662345.crdownload", "video-chrome.mp4.crdownload" }, "video-chrome.mp4", 5);
                await Big("Opera GX", new[] { "video-opera.mp4.opdownload" }, "video-opera.mp4", 5);
                await Big("Salvar como (outra pasta)", new[] { "Unconfirmed 773456.crdownload" }, @"escolhida\video-escolhido.mp4", 5);
                _transfers.Finished -= seen;
                _transfers.Failed -= failed;
                _transfers.WatchAlways = false;
                lock (got) log.AppendLine("eventos: " + string.Join(" | ", got));
                foreach (var f in System.IO.Directory.GetFiles(dir, "*", System.IO.SearchOption.AllDirectories)) _dlHistory.Remove(f);
                for (int tries = 0; tries < 10; tries++)
                {
                    try { System.IO.Directory.Delete(dir, true); break; }
                    catch (System.IO.IOException) { await Task.Delay(300); }
                    catch (UnauthorizedAccessException) { await Task.Delay(300); }
                }
            }
            if (only != null && only.Contains("QuickDownload"))
            {
                // Edge / Opera: a small download (a picture) whose temp becomes the real file before the next look
                _transfers.WatchAlways = true;
                var got = new List<string>();
                Action<TransferKind, string, string?> seen = (k, n, p) => { lock (got) got.Add(n); };
                _transfers.Finished += seen;
                await Task.Delay(5000); // (the disk watch starts within a few seconds)
                // (in Downloads, like a real one: files under AppData are left out on purpose; removed at the end)
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "notchy-teste-downloads");
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(dir, "escolhida"));
                var bytes = new byte[200_000];
                async Task Quick(string temp, string final, int waitMs)
                {
                    string t = System.IO.Path.Combine(dir, temp);
                    await System.IO.File.WriteAllBytesAsync(t, bytes);
                    await Task.Delay(waitMs);
                    System.IO.File.Move(t, System.IO.Path.Combine(dir, final));
                }
                await Quick("Unconfirmed 48213.crdownload", "foto-edge.png", 20);         // Edge, quick
                await Quick("foto-opera.jpg.opdownload", "foto-opera.jpg", 20);           // Opera, quick
                await Quick("foto-chrome.webp.crdownload", "foto-chrome.webp", 20);       // Chrome, quick
                await Quick("Unconfirmed 99120.crdownload", @"escolhida\escolhida.png", 3500); // "save as": the folder picked after it ended
                await Task.Delay(4000);
                _transfers.Finished -= seen;
                _transfers.WatchAlways = false;
                lock (got)
                {
                    foreach (var name in new[] { "foto-edge.png", "foto-opera.jpg", "foto-chrome.webp", "escolhida.png" })
                        log.AppendLine($"download rápido {name}: {got.Count(g => g == name)} vez(es) → {(got.Count(g => g == name) == 1 ? "ok" : "ERRO")}");
                }
                foreach (var f in System.IO.Directory.GetFiles(dir, "*", System.IO.SearchOption.AllDirectories)) _dlHistory.Remove(f); // (the user's history as it was)
                for (int tries = 0; tries < 10; tries++) // (the folder can be held a moment after its files go)
                {
                    try { System.IO.Directory.Delete(dir, true); break; }
                    catch (System.IO.IOException) { await Task.Delay(300); }
                }
            }
            if (only != null && only.Contains("Replace"))
            {
                // the island knocked out of place (as a video driver update left it): it goes back by itself
                var want = WindowPlace();
                log.AppendLine($"tela pelo Windows {PrimaryScreenArea} · pelo WPF {SystemParameters.PrimaryScreenWidth}x{SystemParameters.PrimaryScreenHeight} · lugar certo {want.left:0},{want.top:0} · agora {Left:0},{Top:0}");
                Left = 37;
                Top = 140;
                await ShotAsync(folder, "rp_1_torta", 300, null);
                await Task.Delay(2600);
                log.AppendLine($"reposicionar: depois de 2,6 s em {Left:0},{Top:0} (certo {want.left:0},{want.top:0}) → {(Math.Abs(Left - want.left) < 1 && Math.Abs(Top - want.top) < 1 ? "voltou" : "ERRO")}");
            }
            if (only != null && only.Contains("PageFrames"))
            {
                // the widget pages turning, frame by frame, forward then back (only in memory)
                _widgetTestNoSave = true;
                var saved = S.Widgets;
                SelectTab(Tab.Home, false);
                _tiltOffForTest = true;
                S.Widgets = _homeCards.Take(8).Select((c, i) => new WidgetSpec { Id = c.Id, W = 2, H = 1 }).ToList();
                _widgetPage = 0;
                ArrangeHomeCards();
                await Task.Delay(1200);
                var area = (FrameworkElement)HomeTab.Parent;
                foreach (var (to, name) in new[] { (1, "pf_ida"), (0, "pf_volta") })
                {
                    var frames = new List<(string, System.Windows.Media.Imaging.BitmapSource)>();
                    var t0 = DateTime.Now;
                    ShowWidgetPage(to);
                    for (int i = 0; i < 16; i++)
                    {
                        await Task.Delay(40);
                        frames.Add(($"{(DateTime.Now - t0).TotalMilliseconds:0} ms", Snap(area)));
                        if (i < 2)
                            foreach (var w in S.Widgets)
                            {
                                var wc = Card(w.Id);
                                var (_, mv) = Motion(wc);
                                log.AppendLine($"{name} {i} {w.Id}: vis={wc.Button.Visibility} op={wc.Button.Opacity:0.00} x={wc.Button.Margin.Left:0} mov={mv.X:0} turn={_widgetTurn[w.Id].ScaleX:0.00} hit={wc.Button.IsHitTestVisible}");
                            }
                    }
                    SaveSheet(folder, name, frames, 4);
                    await Task.Delay(500);
                }
                S.Widgets = saved;
                _widgetPage = 0;
                ArrangeHomeCards();
                _widgetTestNoSave = false;
            }
            if (only != null && only.Contains("Icons"))
            {
                // the island's file and app icons: before (Windows' 32 px "large" icon) and now (256 px), at the sizes they're shown
                var paths = new[] { Environment.ProcessPath!, @"C:\Windows\explorer.exe", @"C:\Program Files\Mozilla Firefox\firefox.exe",
                    @"C:\Users\pedro\Downloads\Dynamic Island for Windows\Builds de teste\Notchy 3.0 - teste Logitech.zip", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    System.IO.Path.Combine(AppSettings.Folder, "settings.json") };
                var sheet = new List<(string, System.Windows.Media.Imaging.BitmapSource)>();
                foreach (var size in new[] { 20, 48 })
                    foreach (var pth in paths.Where(p => System.IO.File.Exists(p) || System.IO.Directory.Exists(p)))
                        foreach (var (label, src) in new[] { ("antes", Native.ShellIconSmall(pth)), ("agora", Native.ShellIcon(pth)) })
                        {
                            var v = new DrawingVisual();
                            RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
                            using (var dc = v.RenderOpen())
                            {
                                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2B, 0x22, 0x36)), null, new Rect(0, 0, size + 8, size + 8));
                                if (src != null) dc.DrawImage(src, new Rect(4, 4, size, size));
                            }
                            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((size + 8) * 2, (size + 8) * 2, 192, 192, PixelFormats.Pbgra32);
                            bmp.Render(v);
                            sheet.Add(($"{label} {size}", bmp));
                        }
                SaveSheet(folder, "icones", sheet, 12);
            }
            if (only != null && only.Contains("ChatStart"))
            {
                // what a chat button costs the UI thread before the answer: finding claude and starting a process (a harmless one here)
                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 5; i++) ClaudeRunner.FindClaude();
                long find = watch.ElapsedMilliseconds / 5;
                watch.Restart();
                for (int i = 0; i < 5; i++)
                {
                    var psi = new System.Diagnostics.ProcessStartInfo(ClaudeRunner.FindClaude() ?? "cmd.exe", "--version") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
                    using var pr = System.Diagnostics.Process.Start(psi)!;
                }
                log.AppendLine($"chat: achar o claude {find} ms · iniciar o claude.exe {watch.ElapsedMilliseconds / 5} ms ({ClaudeRunner.FindClaude()}) (cada clique, na thread da tela)");
            }
            if (only != null && only.Contains("ArtGlow"))
            {
                // the cover under the mouse: the page darkens, takes its colours, a glow behind it (with a cover drawn here)
                var keepArt = _media.Art;
                // (NOTCHY_ARTLIGHT=1: a light cover with a dark picture in the middle, like the ones that looked wrong)
                bool light = Environment.GetEnvironmentVariable("NOTCHY_ARTLIGHT") == "1";
                if (_media.Art == null || light)
                {
                    var paint = new DrawingVisual();
                    using (var dc = paint.RenderOpen())
                        if (light)
                        {
                            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xF2, 0xEC, 0xE0)), null, new Rect(0, 0, 300, 300));
                            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x30, 0x2A, 0x26)), null, new Rect(70, 80, 160, 140));
                            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x8A, 0x9A, 0x70)), null, new Rect(100, 110, 100, 80));
                        }
                        else dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0xFF, 0x9A, 0x3D), Color.FromRgb(0x7B, 0x2F, 0xF7), 45), null, new Rect(0, 0, 300, 300));
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(300, 300, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(paint);
                    bmp.Freeze();
                    _media.FakeArt(bmp);
                }
                SelectTab(Tab.Music, false);
                await Task.Delay(1500);
                var host = _artTilt!.Button;
                await ShotAsync(folder, "ag_0_parado", 200);
                ArtMouse(new Point(host.ActualWidth * 0.7, host.ActualHeight * 0.4));
                await ShotAsync(folder, "ag_1_meio", 160);
                await ShotAsync(folder, "ag_2_mouse", 900);
                ArtMouse(null);
                await ShotAsync(folder, "ag_3_saindo", 200);
                await ShotAsync(folder, "ag_4_fora", 1200);
                log.AppendLine($"fundo da capa: camada {_artScrim?.Visibility} opacidade {_artScrim?.Opacity:0.00}, brilho {_artGlow?.Visibility}");
                if (keepArt == null || light) _media.FakeArt(keepArt);
            }
            if (only != null && only.Contains("ShelfSend"))
            {
                // "Notchy.exe --prateleira": another process sends a file to this running Notchy (the shelf back as it was afterwards)
                var before = _shelf.ToList();
                string tmp = System.IO.Path.Combine(folder, "enviado pela linha de comando.txt");
                System.IO.File.WriteAllText(tmp, "teste");
                var sender = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "--prateleira", tmp }, UseShellExecute = false })!;
                bool quit = sender.WaitForExit(5000);
                await Task.Delay(1200);
                log.AppendLine($"prateleira por comando: o outro processo {(quit ? $"saiu (código {sender.ExitCode})" : "NÃO saiu")}; chegou: {_shelf.Contains(tmp)}");
                await ShotAsync(folder, "ss_prateleira", 300);
                string link = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "Notchy.lnk");
                log.AppendLine($"Enviar para: atalho existe: {System.IO.File.Exists(link)}");
                _shelf.Clear();
                _shelf.AddRange(before);
                SaveShelf();
                RenderShelf();
            }
            if (only != null && only.Contains("ClipFind"))
            {
                // the Copiados search with made-up items (only in memory: the real history comes back untouched)
                var keep = _clip.Items.ToList();
                bool keepSave = _clip.DontSave;
                _clip.DontSave = true;
                _clip.Items.Clear();
                _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Notas da reunião de terça", App = "Notepad", Time = DateTime.Now.AddMinutes(-1) });
                _clip.Items.Add(new ClipItem { Kind = ClipKind.Link, Text = "https://youtube.com/watch?v=jump", App = "Zen", Time = DateTime.Now.AddMinutes(-2) });
                _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "I Pretended to be a NOOB in JUMP TO STEAL PHONKS", App = "Zen", Time = DateTime.Now.AddMinutes(-5) });
                _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Configuração da ação do botão", App = "Code", Time = DateTime.Now.AddMinutes(-9) });
                SelectTab(Tab.Clip, false);
                await Task.Delay(700);
                foreach (var (q, name) in new[] { ("I jump", "a_i_jump"), ("jum", "b_comeco"), ("acao", "c_acento"), ("phonks noob", "d_ordem") })
                {
                    _clipBox!.Text = q;
                    await ShotAsync(folder, "cf_" + name, 500);
                    log.AppendLine($"busca “{q}”: " + string.Join(" | ", _clipRows.Select(r => ClipTitle(r.item))));
                }
                _clipBox!.Text = "";
                _clip.Items.Clear();
                _clip.Items.AddRange(keep);
                _clip.DontSave = keepSave;
                RenderClip();
            }
            if (only != null && only.Contains("SelfCheck"))
            {
                var fails = SelfCheck();
                // the app's font: Inter, from the file inside Notchy (not a copy installed on this PC), in every weight used
                foreach (var weight in new[] { FontWeights.Normal, FontWeights.SemiBold, FontWeights.Bold, FontWeights.ExtraBold })
                {
                    var face = new Typeface((FontFamily)FindResource("UiFont"), FontStyles.Normal, weight, FontStretches.Normal);
                    bool got = face.TryGetGlyphTypeface(out var glyphs);
                    string from = got ? glyphs.FontUri.ToString() : "nenhuma";
                    bool ours = got && from.Contains("Fonts/Inter-", StringComparison.OrdinalIgnoreCase) && !glyphs.StyleSimulations.HasFlag(StyleSimulations.BoldSimulation);
                    log.AppendLine($"fonte {weight}: {(ours ? "Inter do app" : "ERRO")} ({from}, simulação: {(got ? glyphs.StyleSimulations : default)})");
                }
                log.AppendLine($"AUTOTESTE: {(fails.Count == 0 ? "tudo certo" : fails.Count + " ERROS")}");
                foreach (var f in fails.Take(20)) log.AppendLine("  ERRO " + f);
                // the real readers on this PC (no Logitech here: they must come back empty, quickly, without errors)
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var logi = await Task.Run(HidBattery.ReadLogitech);
                long logiMs = watch.ElapsedMilliseconds;
                watch.Restart();
                var btp = await _bt.ReadPeripheralsAsync();
                log.AppendLine($"periféricos: logitech {logi.Count} em {logiMs} ms · bluetooth {btp.Count} em {watch.ElapsedMilliseconds} ms: " + string.Join(", ", logi.Concat(btp).Select(p => $"{p.Name} {p.Percent}% {p.Kind}")));
            }
            if (only != null && only.Contains("AudioLeak"))
            {
                // the per-app meters looked up thousands of times (days of music at one look every 2 s), the output list and
                // the device: native memory and handles must stay put, and the meters still read
                using var me = System.Diagnostics.Process.GetCurrentProcess();
                long Priv() { me.Refresh(); return me.PrivateMemorySize64 / (1024 * 1024); }
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                long p0 = Priv(); int h0 = me.HandleCount;
                int fromApp = 0;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                int rounds = int.TryParse(Environment.GetEnvironmentVariable("NOTCHY_AUDIOLEAKN"), out int rn) ? rn : 3000;
                for (int i = 0; i < rounds; i++)
                {
                    _audio.GetSourcePeak(i % 2 == 0 ? "Spotify.exe" : "MSEdge", out bool fa); // (a new app each call: looked up every time)
                    if (fa) fromApp++;
                    if (i % 10 == 0) AudioDevices.List();
                    if (i % 60 == 0) _audio.EnsureDevice();
                }
                long p1 = Priv(); int h1 = me.HandleCount;
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                long p2 = Priv(); int h2 = me.HandleCount;
                log.AppendLine($"áudio: {rounds} buscas em {watch.ElapsedMilliseconds} ms, {fromApp} acharam o app · privada {p0}→{p1} MB (depois do GC {p2}) · handles {h0}→{h1} ({h2}) · saídas {AudioDevices.List().Count} · pico {_audio.GetPeak():0.000}");
                watch.Restart();
                var btp = await _bt.ReadPeripheralsAsync();
                log.AppendLine($"bluetooth: {btp.Count} periféricos em {watch.ElapsedMilliseconds} ms");
            }
            if (only != null && only.Contains("Monitor"))
            {
                // the Monitor widget: each look at each size (real readings), then its page (only in memory)
                _widgetTestNoSave = true;
                var saved = S.Widgets;
                SelectTab(Tab.Home, false);
                _tiltOffForTest = true;
                var mc = Card("monitor");
                var sheet = new List<(string, System.Windows.Media.Imaging.BitmapSource)>();
                for (int v = 0; v < 3; v++)
                    foreach (var (w, h) in WidgetSizes)
                    {
                        S.Widgets = new() { new WidgetSpec { Id = "monitor", W = w, H = h, V = v } };
                        _widgetPage = 0;
                        ArrangeHomeCards();
                        await Task.Delay(v == 0 && w == 1 && h == 1 ? 3500 : 1300);
                        UpdateLayout();
                        sheet.Add(($"v{v} {w}x{h}", Snap(mc.Card)));
                        log.AppendLine($"monitor v{v} {w}x{h}: " + (OverlapsIn(mc) is { Count: > 0 } o ? string.Join("; ", o) : "ok"));
                    }
                SaveSheet(folder, "mon_widgets", sheet, 6);
                log.AppendLine($"leitura: cpu={_monNow?.Cpu:0} gpu={_monNow?.Gpu:0} temp={_monNow?.GpuTemp} vram={_monNow?.VramUsedGb:0.0}/{_mon?.VramTotalGb:0.0} ram={_monNow?.RamPercent:0} ({_monNow?.RamUsedGb:0.0}/{_mon?.RamTotalGb:0.0}) threads={_monNow?.Cores.Length} cpuName={_mon?.CpuName} gpuName={_mon?.GpuName}");
                OpenMonitorPage();
                await ShotAsync(folder, "mon_pagina", 3500);
                CloseSubPage(animate: false);
                S.Widgets = saved;
                _widgetPage = 0;
                ArrangeHomeCards();
                _widgetTestNoSave = false;
            }
            if (only != null && only.Contains("EditFrames"))
            {
                // edit mode's header, frame by frame: coming in, then going out (only in memory)
                _widgetTestNoSave = true;
                SelectTab(Tab.Home, false);
                await Task.Delay(800);
                await HeaderFramesAsync(folder, "ef_abre", EnterWidgetEdit);
                await Task.Delay(400);
                await HeaderFramesAsync(folder, "ef_fecha", ExitWidgetEdit);
                _widgetTestNoSave = false;
            }
            if (only != null && only.Contains("Overlap"))
            {
                // every widget × size × variation, idle and busy, with and without the mouse: no piece over another, none out of the card (only in memory)
                _widgetTestNoSave = true;
                var saved = S.Widgets;
                SelectTab(Tab.Home, false);
                _tiltOffForTest = true;
                int bad = 0, cases = 0;
                foreach (bool busy in new[] { false, true })
                {
                    _claude.FakeWorking(busy);
                    _media.Fake(busy ? "Killing In The Name Of The Longest Song Title Ever" : "Waking up", busy ? "Rage Against The Machine And Friends" : "Teste", true);
                    _transfers.Fake = busy ? new TransferInfo(TransferKind.Download, "um arquivo com nome comprido.mp4", 1, 0.4, 400_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70)) : null;
                    PollTransfers();
                    UpdateState();
                    await Task.Delay(700);
                    foreach (var hc in _homeCards)
                        foreach (var (w, h) in WidgetSizes)
                            for (int v = 0; v < WidgetVariants(hc.Id).Length; v++)
                            {
                                S.Widgets = new() { new WidgetSpec { Id = hc.Id, W = w, H = h, V = v } };
                                _widgetPage = 0;
                                ArrangeHomeCards();
                                UpdateExtraCards();
                                UpdateCardActions();
                                foreach (bool hover in new[] { false, true })
                                {
                                    hc.Button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = hover ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });
                                    await Task.Delay(320);
                                    UpdateLayout();
                                    cases++;
                                    var found = OverlapsIn(hc);
                                    if (found.Count == 0) continue;
                                    bad++;
                                    string tag = $"ov_{hc.Id}_{w}x{h}_v{v}_{(busy ? "ativo" : "parado")}_{(hover ? "mouse" : "sem")}";
                                    log.AppendLine($"{tag}: " + string.Join("; ", found));
                                    await ShotAsync(folder, tag, 0);
                                }
                                hc.Button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
                            }
                }
                log.AppendLine($"SOBREPOSIÇÃO: {bad} problemas em {cases} casos");
                _claude.FakeWorking(false);
                _media.Fake("", "", false);
                _transfers.Fake = null;
                PollTransfers();
                S.Widgets = saved;
                _widgetPage = 0;
                ArrangeHomeCards();
                _widgetTestNoSave = false;
            }
            if (only != null && only.Contains("MusicNames"))
            {
                // Música with a long name and artist: every size, with and without ♡, with and without the mouse (only in memory)
                _widgetTestNoSave = true;
                var saved = S.Widgets;
                SelectTab(Tab.Home, false);
                _tiltOffForTest = true;
                _media.Fake("Killing In The Name Of The Longest Song Title Ever", "Rage Against The Machine And Friends", true);
                await Task.Delay(800);
                var music = Card("music");
                var likeWas = LikeButton.Visibility;
                foreach (var (w, h) in WidgetSizes)
                {
                    S.Widgets = new() { new WidgetSpec { Id = "music", W = w, H = h } };
                    _widgetPage = 0;
                    ArrangeHomeCards();
                    foreach (bool like in new[] { false, true })
                    {
                        LikeButton.Visibility = like ? Visibility.Visible : Visibility.Collapsed;
                        UpdateCardActions();
                        foreach (bool hover in new[] { false, true })
                        {
                            music.Button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = hover ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });
                            await ShotAsync(folder, $"mn_{w}x{h}_{(like ? "like" : "semlike")}_{(hover ? "mouse" : "parado")}", 600);
                            // the name's right edge must stay left of the first visible button
                            var texts = (FrameworkElement)((Grid)HomeMusicPlay.Parent).Children[0];
                            var tr = texts.TransformToAncestor(music.Card).TransformBounds(new Rect(texts.RenderSize));
                            double firstButton = HomeMusicPlay.TransformToAncestor(music.Card).Transform(new Point(0, 0)).X;
                            if (_musicMore!.Opacity > 0.5 && _musicMore.IsVisible)
                                firstButton = Math.Min(firstButton, _musicMore.TransformToAncestor(music.Card).Transform(new Point(0, 0)).X);
                            var btnTop = HomeMusicPlay.TransformToAncestor(music.Card).Transform(new Point(0, 0)).Y;
                            bool overlaps = texts.IsVisible && tr.Right > firstButton + 0.5 && tr.Bottom > btnTop + 0.5;
                            log.AppendLine($"{w}x{h} like={like} mouse={hover}: nome até {tr.Right:0}x{tr.Bottom:0}, botões a partir de {firstButton:0}x{btnTop:0} → {(overlaps ? "ENCOSTA" : "ok")}");
                        }
                    }
                }
                LikeButton.Visibility = likeWas;
                _media.Fake("", "", false);
                S.Widgets = saved;
                _widgetPage = 0;
                ArrangeHomeCards();
                _widgetTestNoSave = false;
            }
            if (only != null && only.Contains("WidgetSizes"))
            {
                // every widget at every size, page by page; then the variations (only in memory)
                _widgetTestNoSave = true;
                var saved = S.Widgets;
                SelectTab(Tab.Home, false);
                var ids = _homeCards.Select(h => h.Id).ToList();
                foreach (var (w, h) in WidgetSizes)
                    foreach (int v in new[] { 0, 1 })
                    {
                        var which = v == 0 ? ids : ids.Where(id => WidgetVariants(id).Length > 1).ToList();
                        S.Widgets = which.Select(id => new WidgetSpec { Id = id, W = w, H = h, V = v }).ToList();
                        _widgetPage = 0;
                        ArrangeHomeCards();
                        await Task.Delay(600);
                        for (int pg = 0; pg < _widgetPageCount; pg++)
                        {
                            ShowWidgetPage(pg);
                            await ShotAsync(folder, $"ws_{w}x{h}_v{v}_p{pg}", 800);
                        }
                    }
                S.Widgets = saved;
                _widgetPage = 0;
                ArrangeHomeCards();
                _widgetTestNoSave = false;
            }
            if (only == null || only.Contains("Widgets"))
            {
                // (only in memory: nothing saved)
                _widgetTestNoSave = true;
                var saved = S.Widgets;
                S.Widgets = new()
                {
                    new() { Id = "music", W = 2, H = 1 }, new() { Id = "focus", W = 1, H = 1 }, new() { Id = "weather", W = 1, H = 1 },
                    new() { Id = "calendar", W = 2, H = 1 }, new() { Id = "devices", W = 2, H = 1, V = 1 },
                    new() { Id = "clip", W = 2, H = 2 }, new() { Id = "clock", W = 1, H = 1 }, new() { Id = "claude", W = 1, H = 1 }, new() { Id = "downloads", W = 3, H = 1 }
                };
                SelectTab(Tab.Home, false);
                ArrangeHomeCards();
                await ShotAsync(folder, "w_1_pagina1", 1500);
                ShowWidgetPage(1);
                await ShotAsync(folder, "w_2_pagina2", 900);
                ShowWidgetPage(0);
                await Task.Delay(500);
                EnterWidgetEdit();
                await ShotAsync(folder, "w_3_editando", 900);
                S.Widgets[0].W = 4;
                LayoutWidgets(animate: true);
                await ShotAsync(folder, "w_4_redimensionando", 120);
                await ShotAsync(folder, "w_5_4x1", 700);
                S.Widgets[0].W = 2; S.Widgets[0].H = 2;
                LayoutWidgets(animate: true);
                await ShotAsync(folder, "w_6_2x2", 900);
                OpenWidgetsList();
                await ShotAsync(folder, "w_8_lista", 900);
                _openWidgetRow = "devices";
                OpenSubPage(Loc.T("cards.title"), HomeCardsPage, slide: 0);
                await ShotAsync(folder, "w_9_lista_dispositivos", 900);
                _openWidgetRow = null;
                CloseSubPage(animate: false);
                ExitWidgetEdit();
                await ShotAsync(folder, "w_7_fora_da_edicao", 900);
                log.AppendLine($"widgets: páginas {_widgetPageCount}");
                S.Widgets = saved;
                ArrangeHomeCards();
                _widgetTestNoSave = false;
            }
            if (only == null || only.Contains("Cards"))
            {
                // (only in memory: S.Save is never called here)
                var saved = S.HomeCards;
                S.HomeCards = new() { "clock", "calendar", "devices", "downloads" };
                SelectTab(Tab.Home, false);
                ArrangeHomeCards();
                await ShotAsync(folder, "top_cards_novos", 1500);
                S.HomeCards = new() { "music", "focus", "claude", "weather" };
                ArrangeHomeCards();
                await ShotAsync(folder, "top_cards_a", 1500);
                S.HomeCards = new() { "clock", "calendar", "devices", "clip" };
                ArrangeHomeCards();
                await ShotAsync(folder, "top_cards_b", 1500);
                var devStyle = S.DevCardStyle;
                S.DevCardStyle = "rings";
                UpdateDevicesCard();
                S.HomeCards = new() { "devices", "downloads", "clock", "calendar" };
                ArrangeHomeCards();
                await ShotAsync(folder, "top_cards_c", 1500);
                S.DevCardStyle = devStyle;
                UpdateDevicesCard();
                S.HomeCards = new() { "music", "clip", "weather" };
                ArrangeHomeCards();
                await ShotAsync(folder, "top_cards_tres", 1200);
                OpenHomeCardsPage();
                await ShotAsync(folder, "top_cards_pagina", 1200);
                log.AppendLine($"cards: ilha {Island.ActualHeight:0} conteúdo {_subHeight:0}");
                CloseSubPage(animate: false);
                SetMoreOpen(true);
                await ShotAsync(folder, "top_cards_menu", 900);
                SetMoreOpen(false);
                S.HomeCards = saved;
                ArrangeHomeCards();
            }
            if (only == null || only.Contains("Sub"))
            {
                SelectTab(Tab.Home, false);
                foreach (var (name, build) in new (string, Func<FrameworkElement>)[] { ("cal.title", CalendarPage), ("weather.title", WeatherPage), ("notif.title", NoticesPage), ("dev.title", DevicesPage) })
                {
                    OpenSubPage(Loc.T(name), build);
                    await ShotAsync(folder, $"top_sub_{name}", 1200);
                    log.AppendLine($"sub {name}: ilha {Island.ActualHeight:0} conteúdo {_subHeight:0}");
                    CloseSubPage(animate: false);
                }
            }
            if (only == null || only.Contains("Claude"))
            {
                SelectTab(Tab.Claude, false);
                if (_claude.Active is { } fake)
                {
                    fake.Prompt = "Ajusta a altura das abas para ficar igual à do chat vazio, e organiza o Relógio e o Foco";
                    fake.Phase = ClaudePhase.Editing;
                    fake.StepIndex = 3;
                    fake.StepCount = 7;
                    RefreshClaudeTab();
                    await ShotAsync(folder, "top_claude_trabalhando", 1200);
                    fake.LastEdit = new FileEdit("MainWindow.cs", "C#", new[] { "-private const double H = 150;", "+private const double H = 214;", "+// 3.0: one size" });
                    RefreshClaudeTab();
                    await ShotAsync(folder, "top_claude_edicao", 1200);
                }
                _claude.FakeWorking(false);
                RefreshClaudeTab();
                await ShotAsync(folder, "top_claude_parado", 1500);
            }
            if (only == null || only.Contains("Clock"))
            {
                SelectTab(Tab.Clock, false);
                _clockOnAlarms = false;
                PlaceClockPages(animate: false);
                UpdateClockUi();
                await ShotAsync(folder, "top_clock_timer", 1000);
                _clockOnAlarms = true;
                PlaceClockPages(animate: false);
                await ShotAsync(folder, "top_clock_alarmes", 1000);
                _clockOnAlarms = false;
                PlaceClockPages(animate: false);
            }
            if (only == null || only.Contains("Chat"))
            {
                SelectTab(Tab.Chat, false);
                SetContext(new CapturedText("Oi, tudo bem? Amanhã a gente se fala sobre o projeto novo.", "Discord", IntPtr.Zero, true));
                await ShotAsync(folder, "top_chat_contexto", 1200);
                _answerLabel.Text = "Corrigir ortografia · Discord";
                _answerText.Inlines.Clear();
                _answerText.Inlines.Add(new System.Windows.Documents.Run(string.Join(" ", Enumerable.Repeat("Uma resposta longa do Notchy para ver se a rolagem aparece.", 8))));
                SetThinking(false);
                SetChatView(ChatView.Answer);
                await ShotAsync(folder, "top_chat_resposta", 1200);
                SetChatView(ChatView.Idle);
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "top-log.txt"), log.ToString());
            _claude.FakeWorking(false);
            _media.Fake("", "", false);
            _transfers.Fake = null;
            _forcedState = null;
            S.Place = place0;
            ApplySettings();
            await Task.Delay(800);
            Application.Current.Shutdown();
            return;
        }
        // a notification arriving while the island is open: on the notifications' list no bubble under it (the list has it), on Início the bubble
        // (WhatsApp is already in the settings' app list, so nothing is saved)
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTIFLISTTEST") == "1")
        {
            await Task.Delay(5000);
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(800);
            OpenSubPage(Loc.T("notif.title"), NoticesPage);
            await Task.Delay(800);
            OnNotice(new Notice(910101, "WhatsApp", "", "Rafael", "Já chegou no trabalho?", DateTime.Now, null, false));
            await ShotAsync(folder, "notif_lista_aberta", 1200);
            CloseSubPage(animate: false);
            await Task.Delay(600);
            OnNotice(new Notice(910102, "WhatsApp", "", "Rafael", "Me liga quando puder", DateTime.Now, null, false));
            await ShotAsync(folder, "notif_inicio", 1200);
            Application.Current.Shutdown();
            return;
        }
        // the Downloads tab in each state, at the top and on the side (only in memory: nothing saved)
        if (Environment.GetEnvironmentVariable("NOTCHY_DLTABTEST") == "1")
        {
            await Task.Delay(5000);
            var place0 = S.Place;
            var now = DateTime.UtcNow;
            var hist = new[] { ("Relatório anual 2026 - versão final revisada.pdf", 4_812_000L, 2), ("ferias.jpg", 2_300_000L, 14), ("setup-obs-31.0.exe", 142_000_000L, 55), ("aula-07.mp4", 812_000_000L, 180), ("projeto.zip", 58_000_000L, 1500), ("podcast.mp3", 61_000_000L, 4000), ("planilha.xlsx", 88_000L, 9000), ("dados.bin", 1_000_000L, 90000) }
                .Select(h => new DownloadEntry($@"C:\Users\teste\Downloads\{h.Item1}", h.Item2, now.AddMinutes(-h.Item3))).ToList();
            var act = new List<DownloadFile> { new(@"C:\t\filme.mkv.crdownload", "filme.mkv", 420_000_000, 9_500_000, 1_400_000_000), new(@"C:\t\driver.zip.part", "driver.zip", 3_000_000, 0), new(@"C:\t\live.ts.part", "live.ts", 48_000_000, 2_400_000) };
            void Fill()
            {
                foreach (var f in act)
                    if (_dlRows.TryGetValue(f.PartialPath, out var r))
                    {
                        var info = new TransferInfo(TransferKind.Download, f.Name, 1, f.Progress, f.Bytes, f.Total, f.BytesPerSecond > 0 ? f.BytesPerSecond : null, f.Eta);
                        r.name.Text = f.Name; r.detail.Text = TransferDetail(info); r.pct.Text = f.Progress is double v ? $"{Math.Floor(v * 100)}%" : "";
                        r.fill.Width = f.Progress is double pv ? Math.Max(4, r.bar.ActualWidth * pv) : r.bar.ActualWidth * 0.28;
                    }
            }
            var blur0 = S.BlurEnabled; var see0 = S.SeeThrough;
            foreach (var (place, name, blur) in new[] { (IslandPlace.Top, "topo", false), (IslandPlace.Left, "lateral", false), (IslandPlace.Top, "vidro_topo", true), (IslandPlace.Left, "vidro_lateral", true) })
            {
                S.Place = place;
                S.BlurEnabled = blur; S.SeeThrough = 0;
                ApplySettings();
                await Task.Delay(1500);
                _forcedState = IslandState.Expanded;
                UpdateState();
                SelectTab(Tab.Downloads, false);
                BuildDownloadsTab(null, new List<DownloadFile>(), new List<DownloadEntry>());
                await ShotAsync(folder, $"dl_{name}_1_vazio", 900);
                BuildDownloadsTab(null, act, hist.Take(3).ToList());
                await Task.Delay(400); Fill();
                await ShotAsync(folder, $"dl_{name}_2_ativos", 500);
                // the ✕ held halfway: the red ring half full
                static IEnumerable<Button> Buttons(DependencyObject o)
                {
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
                    {
                        var c = VisualTreeHelper.GetChild(o, i);
                        if (c is Button bt) yield return bt;
                        foreach (var x in Buttons(c)) yield return x;
                    }
                }
                if (Buttons(DownloadsList).FirstOrDefault(x => (x.ToolTip as string) == Loc.T("dl.cancel")) is { } hx)
                {
                    hx.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = PreviewMouseLeftButtonDownEvent });
                    await ShotAsync(folder, $"dl_{name}_2b_segurando", 420);
                    hx.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = PreviewMouseLeftButtonUpEvent });
                    await ShotAsync(folder, $"dl_{name}_2c_soltou", 120);
                }
                BuildDownloadsTab(null, new List<DownloadFile>(), hist);
                await ShotAsync(folder, $"dl_{name}_3_recentes", 700);
                _dlHistoryRows[1].RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
                await ShotAsync(folder, $"dl_{name}_3b_hover", 200);
                _dlHistoryRows[1].RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
                _dlSel.SetMode(true); _dlSel.Marked.Add(hist[0].Path); _dlSel.Marked.Add(hist[2].Path); _dlSel.Sync(); UpdateSelChrome();
                await ShotAsync(folder, $"dl_{name}_4_marcados", 600);
                _dlSel.Reset(); UpdateSelChrome();
                _dlRemoved = (hist[1], 1); _dlUndoUntil = DateTime.UtcNow.AddSeconds(DlUndoSeconds);
                BuildDownloadsTab(null, new List<DownloadFile>(), hist.Where((_, i) => i != 1).ToList());
                await ShotAsync(folder, $"dl_{name}_4b_tirado", 700);
                _dlRemoved = null;
                _dlCleared = new List<DownloadEntry>(); _dlUndoUntil = DateTime.UtcNow.AddSeconds(DlUndoSeconds);
                BuildDownloadsTab(null, new List<DownloadFile>(), new List<DownloadEntry>());
                await ShotAsync(folder, $"dl_{name}_5_desfazer", 1200);
                _dlCleared = null;
                _forcedState = null;
                UpdateState();
            }
            S.Place = place0; S.BlurEnabled = blur0; S.SeeThrough = see0;
            ApplySettings();
            await Task.Delay(800);
            Application.Current.Shutdown();
            return;
        }
        // the download bubble beside the music island: arrow + %, at the top and standing on the left (only in memory: nothing saved)
        if (Environment.GetEnvironmentVariable("NOTCHY_DLPODTEST") == "1")
        {
            await Task.Delay(5000);
            var place0 = S.Place;
            foreach (var (place, name) in new[] { (IslandPlace.Top, "topo"), (IslandPlace.Left, "lateral") })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(1500);
                _media.Fake("Waking up", "Teste", true);
                _claude.FakeWorking(true);
                foreach (var p in new[] { 0.07, 1.0 })
                {
                    _transfers.Fake = new TransferInfo(TransferKind.Download, "filme.mp4", 1, p >= 1 ? 0.999 : p, 70_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70));
                    PollTransfers();
                    UpdateState();
                    await ShotAsync(folder, $"dlpod_{name}_{(int)(p * 100)}", 2500);
                }
                _transfers.Fake = null;
                PollTransfers();
            }
            S.Place = place0;
            ApplySettings();
            await Task.Delay(800);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDEALLTEST") == "1")
        {
            S.ClaudeShowInCompact = true;
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            await Task.Delay(7000);
            foreach (var place in new[] { IslandPlace.Left, IslandPlace.Right })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(1500);
                _claude.FakeWorking(true);
                _media.Fake("Waking up", "Teste", true);
                _transfers.Fake = new TransferInfo(TransferKind.Download, "filme.mp4", 1, 0.07, 70_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70));
                PollTransfers();
                UpdateState();
                await Task.Delay(2500);
                OnNotice(new Notice(910001, "WhatsApp", "", "Rafael", "Já chegou no trabalho?", DateTime.Now, null, false));
                await Task.Delay(1200);
                double x = place == IslandPlace.Left ? wa.Left : wa.Right - 460;
                var grab = new System.Drawing.Rectangle((int)(x * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 230) * dpiS.DpiScaleY), (int)(460 * dpiS.DpiScaleX), (int)(460 * dpiS.DpiScaleY));
                using (var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                    bmp.Save(System.IO.Path.Combine(folder, $"all_{place}.png"));
                }
                System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "all-log.txt"),
                    $"{place}: claude {ClaudePod.ActualWidth:0}x{ClaudePod.ActualHeight:0} canto={ClaudePod.CornerRadius} dl {DownloadPod.ActualWidth:0}x{DownloadPod.ActualHeight:0} canto={DownloadPod.CornerRadius} pilulaFundo={_pillBody.Background}" + Environment.NewLine);
                EndNotice();
                _claude.FakeWorking(false);
                _media.Fake("", "", false);
                _transfers.Fake = null;
                PollTransfers();
                UpdateState();
                await Task.Delay(2000);
            }
            Application.Current.Shutdown();
            return;
        }
        // notifications on a side, every scenario, filmed from the real screen: closed island with nothing / music / Claude /
        // Claude + music / music + download / focus; the island opening and closing with a notification up; one arriving
        // while it's open; the volume over a notification
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDENOTIFTEST") == "1")
        {
            S.Place = IslandPlace.Right;
            S.ClaudeShowInCompact = true;
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            var grab = new System.Drawing.Rectangle((int)((wa.Right - 560) * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 250) * dpiS.DpiScaleY),
                (int)(560 * dpiS.DpiScaleX), (int)(500 * dpiS.DpiScaleY));
            var log = new System.Text.StringBuilder();
            string State() => $"{_state}/{_compactMode} ilha={Island.ActualWidth:0}x{Island.ActualHeight:0} vis={Island.Visibility} aviso={_noticeShown?.Title ?? "-"} pilula={_noticeInPill} pilulaVis={_noticePill.Visibility}:{_noticePill.Opacity:0.00} cartao={_noticePanel.Opacity:0.00} bolhaClaude={ClaudePod.Visibility}:{ClaudePod.Opacity:0.00} bolhaDl={DownloadPod.Visibility}:{DownloadPod.Opacity:0.00}";
            async Task Film(string name, int ms, int every)
            {
                var t0 = DateTime.UtcNow;
                for (int f = 0; (DateTime.UtcNow - t0).TotalMilliseconds < ms; f++)
                {
                    using (var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                        bmp.Save(System.IO.Path.Combine(folder, $"{name}_{f:00}.png"));
                    }
                    log.AppendLine($"{name}_{f:00} {(DateTime.UtcNow - t0).TotalMilliseconds:0}ms {State()}");
                    await Task.Delay(every);
                }
            }
            uint id = 900000;
            Notice Make(string title, string text) => new(id++, "WhatsApp", "", title, text, DateTime.Now, null, false);
            async Task Reset()
            {
                EndNotice();
                _forcedState = null;
                _hoverActive = _clickOpened = false;
                _claude.FakeWorking(false);
                _media.Fake("", "", false);
                _transfers.Fake = null;
                PollTransfers();
                _focus.Reset();
                UpdateState();
                await Task.Delay(2500);
            }
            async Task Closed(string name, Action setup)
            {
                setup();
                UpdateState();
                await Task.Delay(2200);
                log.AppendLine($"--- {name}: antes {State()}");
                OnNotice(Make("Rafael", "Já chegou no trabalho? Me avisa quando chegar"));
                await Film(name, 2600, 160);
                await Reset();
            }

            await Task.Delay(7000); // (the intro at the top, then the move to the side)
            await Closed("n1_parada", () => { });
            await Closed("n2_musica", () => _media.Fake("Waking up", "Teste", true));
            await Closed("n3_claude", () => _claude.FakeWorking(true));
            await Closed("n4_claude_musica", () => { _claude.FakeWorking(true); _media.Fake("Waking up", "Teste", true); });
            await Closed("n5_musica_download", () =>
            {
                _media.Fake("Waking up", "Teste", true);
                _transfers.Fake = new TransferInfo(TransferKind.Download, "filme.mp4", 1, 0.42, 420_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70));
                PollTransfers();
            });
            await Closed("n6_foco", () => _focus.Start());

            // a notification up, the island opens (mouse on it) and closes again
            _media.Fake("Waking up", "Teste", true);
            UpdateState();
            await Task.Delay(2200);
            log.AppendLine($"--- n7_abre_fecha: antes {State()}");
            OnNotice(Make("Bruno", "chego em 10 min!"));
            await Film("n7a_aviso", 700, 100);
            _forcedState = IslandState.Expanded;
            UpdateState();
            await Film("n7b_abrindo", 1200, 60);
            _forcedState = null;
            UpdateState();
            await Film("n7c_fechando", 1500, 60);
            await Reset();

            // the island open, a notification arrives (the pill under it), then the island closes
            _media.Fake("Waking up", "Teste", true);
            _forcedState = IslandState.Expanded;
            UpdateState();
            await Task.Delay(1500);
            log.AppendLine($"--- n8_aberta: antes {State()}");
            OnNotice(Make("Pedro", "olha isso"));
            await Film("n8a_chega", 1200, 80);
            _forcedState = null;
            UpdateState();
            await Film("n8b_fecha", 1500, 60);
            await Reset();

            // the volume over a notification
            _media.Fake("Waking up", "Teste", true);
            UpdateState();
            await Task.Delay(2200);
            OnNotice(Make("Rafael", "Já chegou?"));
            await Task.Delay(500);
            ShowVolumeLevel(0.5, false);
            _volumeOsdUntil = DateTime.UtcNow.AddSeconds(1.2);
            UpdateState();
            await Film("n9_volume", 2400, 120);
            await Reset();

            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "notif-log.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // stage 2 of the island on a side, from the real screen: each minimized state on the standing pill
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDE2TEST") == "1")
        {
            S.Place = IslandPlace.Right;
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            var grab = new System.Drawing.Rectangle((int)((wa.Right - 260) * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 200) * dpiS.DpiScaleY),
                (int)(260 * dpiS.DpiScaleX), (int)(400 * dpiS.DpiScaleY));
            async Task Grab(string name, int wait)
            {
                await Task.Delay(wait);
                using var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, name + ".png"));
            }
            var log = new System.Text.StringBuilder();
            void Note(string what)
            {
                log.AppendLine($"{what}: {_state}/{_compactMode} pilula={AsPill} ilha={Island.ActualWidth:0}x{Island.ActualHeight:0} texto='{CompactText.Text}' pede={PillSize(_state)}");
                foreach (FrameworkElement c in CompactPanel.Children)
                    log.AppendLine($"   {c.GetType().Name} linha={Grid.GetRow(c)} {c.DesiredSize} vis={c.Visibility}");
                foreach (FrameworkElement c in ((StackPanel)CompactPanel.Children[0]).Children)
                    log.AppendLine($"      {c.Name} {c.DesiredSize} vis={c.Visibility}");
            }
            await Task.Delay(7000); // (the intro at the top, then the move to the side)
            S.ClaudeShowInCompact = false;
            _media.Fake("", "", false);
            await Grab("s01_idle", 1200); Note("parada");
            _media.Fake("Waking up", "Teste", true);
            await Grab("s02_music_title", 1500); Note("musica");
            SetCompactText("Those nights and those dreams we had");
            await Grab("s03_music_lyric", 900); Note("letra");
            SetCompactText("");
            await Grab("s03b_music_solo", 900); Note("solo");
            ShowVolumeLevel(0.62, false);
            _volumeOsdUntil = DateTime.UtcNow.AddSeconds(2);
            UpdateState();
            await Grab("s04_volume", 700); Note("volume");
            await Task.Delay(2200);
            _transfers.Fake = new TransferInfo(TransferKind.Download, "filme.mp4", 1, 0.42, 420_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70));
            PollTransfers();
            await Grab("s05_music_and_download", 1800); Note("musica+download");
            _media.Fake("", "", false);
            await Grab("s06_download_morph", 350); Note("download virando ilha");
            await Grab("s07_download", 1500); Note("download");
            _transfers.Fake = null;
            PollTransfers();
            await Grab("s08_download_done", 600); Note("download acabou");
            await Task.Delay(2500);
            S.ClaudeShowInCompact = true;
            UpdateState();
            await Grab("s09_claude", 1500); Note("claude");
            _media.Fake("Waking up", "Teste", true);
            await Grab("s10_claude_to_bubble", 350); Note("claude virando bolha");
            await Grab("s11_music_and_claude", 1500); Note("musica+claude");
            _media.Fake("", "", false);
            S.ClaudeShowInCompact = false;
            UpdateState();
            await Task.Delay(1500);
            _focus.Start();
            UpdateState();
            await Grab("s12_focus", 1500); Note("foco");
            _focus.Reset();
            UpdateState();
            await Grab("s13_back_idle", 2000); Note("de volta");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "side2-log.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // the island on a side, filmed from the real screen (pill, island and glass together): after the intro, opening,
        // closing back into the pill, a notification with the island closed
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDEANIMTEST") == "1")
        {
            S.Place = IslandPlace.Right;
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            var grab = new System.Drawing.Rectangle((int)((wa.Right - 620) * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 260) * dpiS.DpiScaleY),
                (int)(620 * dpiS.DpiScaleX), (int)(520 * dpiS.DpiScaleY));
            void Grab(string name)
            {
                using var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, name + ".png"));
            }
            async Task Film(string prefix, int ms)
            {
                var t0 = DateTime.UtcNow;
                for (int f = 0; (DateTime.UtcNow - t0).TotalMilliseconds < ms; f++)
                {
                    Grab($"{prefix}{f:00}_{(DateTime.UtcNow - t0).TotalMilliseconds:0000}");
                    await Task.Delay(40);
                }
            }
            await Task.Delay(1500);
            await Film("a_intro_to_side_", 6000);
            _forcedState = IslandState.Expanded;
            UpdateState();
            await Film("b_open_", 800);
            _forcedState = null;
            UpdateState();
            await Film("c_close_", 900);
            await Task.Delay(500);
            OnNotice(new Notice(999999, "WhatsApp", "", "Rafael", "Já chegou no trabalho? Me avisa quando chegar 🎉", DateTime.Now, null, false));
            await Film("d_notice_", 1600);
            EndNotice();
            await Film("e_notice_gone_", 1200);
            _forcedState = IslandState.Expanded;
            UpdateState();
            await Task.Delay(700);
            OnNotice(new Notice(999998, "WhatsApp", "", "Bruno", "chego em 10 min!", DateTime.Now, null, false));
            await Film("f_open_notice_", 1200);
            _forcedState = null;
            UpdateState();
            await Task.Delay(1500);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "side-log.txt"),
                $"place {_place} state {_state} {_compactMode} pilula {AsPill} ilha {Island.ActualWidth:0}x{Island.ActualHeight:0}");
            Application.Current.Shutdown();
            return;
        }
        // only the island on a side (2.5): out of the top and into the right edge, open there, the left edge, back to the top
        if (Environment.GetEnvironmentVariable("NOTCHY_SIDETEST") == "1")
        {
            await Task.Delay(4500); // (the hello wave first)
            await ShotAsync(folder, "side_0_top", 0);
            S.Place = IslandPlace.Right;
            ApplySettings();
            await ShotAsync(folder, "side_1_leaving_top", 120);
            await ShotAsync(folder, "side_2_pill_coming", 330);
            await ShotAsync(folder, "side_3_pill_right", 700);
            _forcedState = IslandState.Expanded;
            UpdateState();
            await ShotAsync(folder, "side_4_open_right", 900);
            _forcedState = null;
            UpdateState();
            await ShotAsync(folder, "side_5_pill_back", 900);
            _media.Fake("Waking up", "Teste", true);
            await ShotAsync(folder, "side_6_pill_music", 1200);
            S.Place = IslandPlace.Left;
            ApplySettings();
            await ShotAsync(folder, "side_7_pill_left", 1200);
            _forcedState = IslandState.Expanded;
            UpdateState();
            await ShotAsync(folder, "side_8_open_left", 900);
            _forcedState = null;
            S.Place = IslandPlace.Top;
            ApplySettings();
            await ShotAsync(folder, "side_9_back_top", 1400);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "side-log.txt"),
                $"place {_place} state {_state} janela {Left:0},{Top:0} pilula {AsPill}");
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_BARHOVERTEST") == "1")
        {
            await Task.Delay(4000); // (the hello wave first)
            _media.Fake("Waking up", "Teste", true);
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Music, false);
            await Task.Delay(900);
            ProgressSlider.HoverAt(0.8);
            VolumeSlider.HoverAt(null);
            await ShotAsync(folder, "bar_progress_ahead", 300);
            ProgressSlider.HoverAt(0.1);
            await ShotAsync(folder, "bar_progress_behind", 300);
            ProgressSlider.HoverAt(null);
            VolumeSlider.HoverAt(0.9);
            await ShotAsync(folder, "bar_volume", 300);
            VolumeSlider.HoverAt(null);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_CLIPPERFTEST") == "1")
        {
            await ClipPerfTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
        // only Copiados' search order (quick): copied text first, then pictures the words were read in (only in memory)
        if (Environment.GetEnvironmentVariable("NOTCHY_CLIPORDERTEST") == "1")
        {
            await Task.Delay(4000);
            var keep = _clip.Items.ToList();
            bool keepSave = _clip.DontSave;
            _clip.DontSave = true;
            _clip.Items.Clear();
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Image, Width = 800, Height = 600, App = "Notchy", Ocr = "Reunião remarcada para quinta às 14h", Time = DateTime.Now.AddMinutes(-1) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Notas soltas", App = "Code", Time = DateTime.Now.AddMinutes(-2) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Reunião remarcada para quinta às 14h, sala 3", App = "Bloco de Notas", Time = DateTime.Now.AddMinutes(-30) });
            SelectTab(Tab.Clip, false);
            var log = new System.Text.StringBuilder();
            foreach (var q in new[] { "reuniao quinta", "" })
            {
                _clipBox.Text = q;
                RenderClip();
                await Task.Delay(200);
                log.AppendLine($"busca “{q}”: " + string.Join(" | ", _clipRows.Select(r => r.item.Kind + ":" + ClipTitle(r.item))));
            }
            bool ok = _clipRows.Count == 3 && _clipRows[0].item.Kind == ClipKind.Image; // (no search: newest first, as before)
            _clipBox.Text = "reuniao quinta";
            RenderClip();
            ok &= _clipRows.Count == 2 && _clipRows[0].item.Kind == ClipKind.Text && _clipRows[1].item.Kind == ClipKind.Image;
            log.AppendLine($"ok: {ok}");
            _clipBox.Text = "";
            _clip.Items.Clear();
            _clip.Items.AddRange(keep);
            _clip.DontSave = keepSave;
            RenderClip();
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "order.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only Copiados' colours filter and the empty clipboard drawing (quick; made-up items only in memory)
        if (Environment.GetEnvironmentVariable("NOTCHY_CLIPCOLORTEST") == "1")
        {
            await Task.Delay(4000); // (the hello wave first)
            _forcedState = IslandState.Expanded;
            UpdateState();
            var log = new System.Text.StringBuilder();
            var keep = _clip.Items.ToList();
            bool keepSave = _clip.DontSave;
            _clip.DontSave = true;
            _clip.Items.Clear();
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Color, Text = "#E8825F", App = "Zen", Time = DateTime.Now.AddMinutes(-1) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Notas da reunião de terça", App = "Bloco de Notas", Time = DateTime.Now.AddMinutes(-2) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Color, Text = "rgb(127, 208, 255)", App = "Code", Time = DateTime.Now.AddMinutes(-3) });
            SelectTab(Tab.Clip, false);
            _clipFilter = ClipKind.Color;
            RenderClip();
            await ShotAsync(folder, "color_filter", 700);
            log.AppendLine($"Cores: {string.Join(", ", _clipRows.Select(r => r.item.Text))}");
            _clipFilter = ClipKind.Text;
            RenderClip();
            await Task.Delay(300);
            log.AppendLine($"Texto: {string.Join(", ", _clipRows.Select(r => r.item.Text))}");
            _clipFilter = null;
            _clip.Items.Clear();
            RenderClip();
            await ShotAsync(folder, "empty_a", 900);   // the sheet falling
            await ShotAsync(folder, "empty_b", 1000);  // on the board
            _clip.Items.AddRange(keep);
            _clip.DontSave = keepSave;
            RenderClip();
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "colors.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only Copiados' picture preview (quick): a row chosen with the arrows shows its picture, left of the pin
        // (made-up items only in memory; the one test picture file is deleted at the end)
        if (Environment.GetEnvironmentVariable("NOTCHY_CLIPPICTEST") == "1")
        {
            await Task.Delay(4000); // (the hello wave first)
            _forcedState = IslandState.Expanded;
            UpdateState();
            var keep = _clip.Items.ToList();
            bool keepSave = _clip.DontSave;
            _clip.DontSave = true;
            var pic = new ClipItem { Kind = ClipKind.Image, Width = 640, Height = 400, App = "Notchy", Time = DateTime.Now.AddMinutes(-2) };
            System.IO.Directory.CreateDirectory(ClipboardService.ImageFolder);
            var art = new DrawingVisual();
            using (var dc = art.RenderOpen())
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x3B, 0x4D, 0x7A), Color.FromRgb(0xD9, 0x8A, 0x6A), 30), null, new Rect(0, 0, 640, 400));
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(640, 400, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(art);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var f = System.IO.File.Create(pic.ImagePath)) enc.Save(f);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            _clip.Items.Clear();
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Notas da reunião de terça", App = "Bloco de Notas", AppPath = System.IO.Path.Combine(win, "notepad.exe"), Time = DateTime.Now.AddMinutes(-1) });
            _clip.Items.Add(pic);
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Files, Text = @"C:\teste\relatorio.pdf", App = "Explorador", AppPath = System.IO.Path.Combine(win, "explorer.exe"), Time = DateTime.Now.AddMinutes(-3) });
            _clipFilter = null;
            SelectTab(Tab.Clip, false);
            RenderClip();
            await Task.Delay(600);
            _clipKeys = true;
            ShowClipKeysHint(true);
            _clipSel = 1;
            MarkClipSel(scroll: true);
            await ShotAsync(folder, "pic_keys", 500);
            _clipSel = 2; // (moving on: the picture goes)
            MarkClipSel(scroll: true);
            await ShotAsync(folder, "pic_keys_next", 400);
            _clipKeys = false;
            _clipSel = -1;
            ShowClipKeysHint(false);
            MarkClipSel(scroll: false);
            _clipOver.Children.Clear();
            _clip.Items.Clear();
            _clip.Items.AddRange(keep);
            _clip.DontSave = keepSave;
            try { System.IO.File.Delete(pic.ImagePath); } catch { }
            Application.Current.Shutdown();
            return;
        }
        // only Copiados' rows and top line (quick): lower rows, the hint on hover, ⏸ and the shortcut, paused, empty
        // (made-up items and settings only in memory: nothing is saved)
        if (Environment.GetEnvironmentVariable("NOTCHY_CLIPROWTEST") == "1")
        {
            await Task.Delay(4000); // (the hello wave first)
            _forcedState = IslandState.Expanded;
            UpdateState();
            var keep = _clip.Items.ToList();
            bool keepSave = _clip.DontSave, keepPaused = S.ClipPaused;
            string keepKey = S.ClipHotkey;
            _clip.DontSave = true;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            _clip.Items.Clear();
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Notas da reunião de terça — levar o relatório impresso", App = "Bloco de Notas", AppPath = System.IO.Path.Combine(win, "notepad.exe"), Time = DateTime.Now.AddMinutes(-1) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Link, Text = "https://youtube.com/watch?v=jump", App = "Notchy", AppPath = Environment.ProcessPath!, Time = DateTime.Now.AddMinutes(-2) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Files, Text = @"C:\teste\relatorio.pdf", App = "Explorador", AppPath = System.IO.Path.Combine(win, "explorer.exe"), Time = DateTime.Now.AddMinutes(-3) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Color, Text = "#E8825F", App = "Zen", Time = DateTime.Now.AddMinutes(-4) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Configuração da ação do botão", App = "Code", Time = DateTime.Now.AddDays(-1) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "pedido #48213 — chega na quinta", App = "Code", Time = DateTime.Now.AddDays(-2) });
            S.ClipHotkey = "Win+V";
            S.ClipPaused = false;
            _clipFilter = null;
            SelectTab(Tab.Clip, false);
            RenderClip();
            await Task.Delay(600);
            _clipRows[1].row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
            await ShotAsync(folder, "row_hover", 300);
            _clipRows[1].row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
            // as if opened by the shortcut: the keys hint, the search box outlined, the chosen row's keys
            _clipKeys = true;
            _clipSel = 2;
            ShowClipKeysHint(true);
            Activate();
            Keyboard.Focus(_clipBox);
            MarkClipSel(scroll: false);
            await ShotAsync(folder, "row_keys", 300);
            _clipKeys = false;
            _clipSel = -1;
            ShowClipKeysHint(false);
            Keyboard.ClearFocus();
            MarkClipSel(scroll: false);
            S.ClipPaused = true;
            RenderClip();
            await ShotAsync(folder, "row_paused", 400);
            S.ClipPaused = false;
            _clip.Items.Clear();
            RenderClip();
            await ShotAsync(folder, "row_empty", 400);
            _clip.Items.AddRange(keep);
            _clip.DontSave = keepSave;
            S.ClipPaused = keepPaused;
            S.ClipHotkey = keepKey;
            Application.Current.Shutdown();
            return;
        }
        // only Copiados' app icons (quick): new copies with their program, an old one without (made-up items, only in memory)
        if (Environment.GetEnvironmentVariable("NOTCHY_CLIPICONTEST") == "1")
        {
            await Task.Delay(4000); // (the hello wave first)
            _forcedState = IslandState.Expanded;
            UpdateState();
            var keep = _clip.Items.ToList();
            bool keepSave = _clip.DontSave;
            _clip.DontSave = true;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            _clip.Items.Clear();
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Notas da reunião de terça", App = "Bloco de Notas", AppPath = System.IO.Path.Combine(win, "notepad.exe"), Time = DateTime.Now.AddMinutes(-1) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Link, Text = "https://youtube.com/watch?v=jump", App = "Notchy", AppPath = Environment.ProcessPath!, Time = DateTime.Now.AddMinutes(-2) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Files, Text = @"C:\teste\relatorio.pdf", App = "Explorador de Arquivos", AppPath = System.IO.Path.Combine(win, "explorer.exe"), Time = DateTime.Now.AddMinutes(-3) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Color, Text = "#E8825F", App = "Zen", Time = DateTime.Now.AddMinutes(-4) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Cópia antiga, sem programa guardado", App = "Code", Time = DateTime.Now.AddDays(-1) });
            _clipFilter = null;
            SelectTab(Tab.Clip, false);
            RenderClip();
            await ShotAsync(folder, "clip_icons", 900);
            var old = _clip.Items[^1]; // the old copy on top: its sign and the app's name in words
            _clip.Items.Remove(old);
            _clip.Items.Insert(0, old);
            RenderClip();
            await ShotAsync(folder, "clip_icons_old", 500);
            _clip.Items.Clear();
            _clip.Items.AddRange(keep);
            _clip.DontSave = keepSave;
            Application.Current.Shutdown();
            return;
        }
        // only Copiados' Limpar (quick): it clears what the filter or the search shows, never the pinned (made-up items, only in memory)
        if (Environment.GetEnvironmentVariable("NOTCHY_CLIPCLEARTEST") == "1")
        {
            await Task.Delay(4000); // (the hello wave first)
            _forcedState = IslandState.Expanded;
            UpdateState();
            var log = new System.Text.StringBuilder();
            var keep = _clip.Items.ToList();
            bool keepSave = _clip.DontSave;
            _clip.DontSave = true;
            void Seed()
            {
                _clip.Items.Clear();
                _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Notas da reunião de terça", App = "Notepad", Time = DateTime.Now.AddMinutes(-1) });
                _clip.Items.Add(new ClipItem { Kind = ClipKind.Image, Width = 800, Height = 600, App = "Notchy", Time = DateTime.Now.AddMinutes(-2) });
                _clip.Items.Add(new ClipItem { Kind = ClipKind.Link, Text = "https://youtube.com/watch?v=jump", App = "Zen", Time = DateTime.Now.AddMinutes(-3) });
                _clip.Items.Add(new ClipItem { Kind = ClipKind.Image, Width = 320, Height = 200, App = "Zen", Time = DateTime.Now.AddMinutes(-4), Pinned = true });
                _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Nota fiscal do mês", App = "Code", Time = DateTime.Now.AddMinutes(-5) });
            }
            string Kinds() => string.Join(",", _clip.Items.Select(x => x.Kind + (x.Pinned ? "*" : "")));
            async Task Clear(string shot)
            {
                await ShotAsync(folder, shot, 500);
                var pill = TestFind<TextBlock>(_clipChips, t => t.Text.StartsWith(Loc.T("clip.clear")));
                log.AppendLine($"{shot}: botão “{pill?.Text}”");
                TestClick(pill);
                await Task.Delay(800);
                EndClipUndo();
                log.AppendLine($"  depois: {Kinds()}");
            }
            SelectTab(Tab.Clip, false);
            Seed(); _clipFilter = ClipKind.Image; RenderClip();
            await Clear("clear_imagens");     // want: only the unpinned image gone
            log.AppendLine($"  ok: {Kinds() == "Text,Link,Image*,Text"}");
            Seed(); _clipFilter = null; _clipBox.Text = "nota"; RenderClip();
            await Clear("clear_busca");       // want: the two "nota" texts gone
            log.AppendLine($"  ok: {Kinds() == "Image,Link,Image*"}");
            _clipBox.Text = "";
            Seed(); RenderClip();
            await Clear("clear_tudo");        // want: only the pinned left
            log.AppendLine($"  ok: {Kinds() == "Image*"}");
            _clip.Items.Clear();
            _clip.Items.AddRange(keep);
            _clip.DontSave = keepSave;
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "clipclear.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only Copiados' search box (quick): empty, then with text
        if (Environment.GetEnvironmentVariable("NOTCHY_LENSESCTEST") == "1")
        {
            // the screen selection opened while another app has the keyboard (as after dropping the eyes on it): Esc closes it
            await Task.Delay(3000);
            var fg = Native.Foreground();
            var pick = LensWindow.SelectAsync(System.IO.Path.GetTempPath());
            await Task.Delay(800);
            var keysAt = Native.Foreground();
            await ShotAsync(folder, "lens_open", 100);
            LensKey(0x1B, false);
            LensKey(0x1B, true);
            bool closed = await Task.WhenAny(pick, Task.Delay(1500)) == pick;
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "lens.txt"),
                $"teclado antes: pid {fg.pid} · com a seleção aberta: pid {keysAt.pid} (Notchy {Environment.ProcessId}) · Esc fechou: {closed}");
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_UIAHANGTEST") is { Length: > 0 } hangAt)
        {
            // an app that doesn't answer (a window whose screen thread is stuck, like Premiere was): the eyes' question
            // gives up in time, the next ones don't wait on it again, and another app still gets read
            var log = new System.Text.StringBuilder();
            var xy = hangAt.Split(',').Select(int.Parse).ToArray();
            await Task.Delay(3000);
            log.AppendLine($"no ponto 1: {ScreenContext.AppAt(xy[0], xy[1])} · no ponto 2: {(xy.Length >= 4 ? ScreenContext.AppAt(xy[2], xy[3]) : "-")}");
            for (int i = 0; i < 4; i++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var got = await ScreenContext.TextAtAsync(xy[0], xy[1], preview: true, ocr: false);
                log.AppendLine($"janela travada, pergunta {i + 1}: {watch.ElapsedMilliseconds} ms · {(got == null ? "nada" : "texto")} · sem resposta: {ScreenContext.Unanswered}");
            }
            if (xy.Length >= 4)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var other = await ScreenContext.TextAtAsync(xy[2], xy[3], preview: true, ocr: false);
                log.AppendLine($"outro app: {watch.ElapsedMilliseconds} ms · {(other == null ? "nada" : "“" + other.Text[..Math.Min(40, other.Text.Length)] + "”")}");
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "uiahang.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTICEFLOODTEST") == "1")
        {
            // ~200 notifications piled up in Windows' notification center (days without clearing them): what Notchy's
            // memory does while it keeps reading them. Silent and without pop-ups, from built-in apps (Windows keeps
            // at most 20 per app), all in one group that is taken away at the end (and they expire in an hour anyway).
            var log = new System.Text.StringBuilder();
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            string Mem() { me.Refresh(); return $"privada {me.PrivateMemorySize64 / 1048576} MB · ws {me.WorkingSet64 / 1048576} MB · .NET {GC.GetTotalMemory(false) / 1048576} MB · handles {me.HandleCount}"; }
            int floodSeconds = int.TryParse(Environment.GetEnvironmentVariable("NOTCHY_FLOODSECONDS"), out int fs) ? fs : 180;
            void Gc() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
            async Task Watch(string what, int seconds)
            {
                int step = seconds > 300 ? 60 : 15;
                for (int s = 0; s < seconds; s += step)
                {
                    await Task.Delay(step * 1000);
                    log.AppendLine($"  {what} +{s + step}s: {Mem()} · lista {_notices.History.Count} · vistas {_notices.SeenCount}");
                }
            }
            await Task.Delay(6000);
            async Task<int> Center() => (await Windows.UI.Notifications.Management.UserNotificationListener.Current
                .GetNotificationsAsync(Windows.UI.Notifications.NotificationKinds.Toast)).Count;
            Gc();
            log.AppendLine($"início: {Mem()} · central do Windows {await Center()} · lista {_notices.History.Count}");
            await Watch("sem as 200", 60);
            Gc();
            log.AppendLine($"sem as 200, depois do GC: {Mem()}");

            string[] apps =
            {
                "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Microsoft.WindowsCamera_8wekyb3d8bbwe!App",
                "Microsoft.BingWeather_8wekyb3d8bbwe!App", "Microsoft.ScreenSketch_8wekyb3d8bbwe!App", "Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe!App",
                "Microsoft.WindowsStore_8wekyb3d8bbwe!App", "Microsoft.Todos_8wekyb3d8bbwe!App", "Microsoft.Paint_8wekyb3d8bbwe!App", "Microsoft.WindowsAlarms_8wekyb3d8bbwe!App",
            };
            const string Group = "notchyflood";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 200; i++)
            {
                var xml = new Windows.Data.Xml.Dom.XmlDocument();
                xml.LoadXml($"<toast><visual><binding template=\"ToastGeneric\"><text>Mensagem de teste {i + 1}</text>"
                    + $"<text>Uma notificação comum, com uma frase de texto como as de um chat ou e-mail, número {i + 1}.</text></binding></visual><audio silent=\"true\"/></toast>");
                var toast = new Windows.UI.Notifications.ToastNotification(xml)
                    { SuppressPopup = true, Group = Group, Tag = "t" + i, ExpirationTime = DateTimeOffset.Now.AddHours(1) };
                try { Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier(apps[i % apps.Length]).Show(toast); }
                catch (Exception ex) { log.AppendLine($"  envio {i} falhou: {ex.Message}"); }
                await Task.Delay(40);
            }
            await Task.Delay(8000);
            log.AppendLine($"200 enviadas em {clock.Elapsed.TotalSeconds:0} s: {Mem()} · central do Windows {await Center()} · lista {_notices.History.Count} · vistas {_notices.SeenCount}");
            await Watch("com as 200", floodSeconds);
            Gc();
            log.AppendLine($"com as 200, depois do GC: {Mem()}");

            // the bell's page, opened and closed again and again
            _forcedState = IslandState.Expanded;
            UpdateState();
            for (int k = 0; k < 10; k++)
            {
                OpenSubPage(Loc.T("notif.title"), NoticesPageForBell);
                await Task.Delay(700);
                if (k == 0) await ShotAsync(folder, "notices_flood", 300);
                CloseSubPage(false);
                await Task.Delay(300);
            }
            Gc();
            log.AppendLine($"página aberta 10 vezes, depois do GC: {Mem()}");

            foreach (var a in apps)
                try { Windows.UI.Notifications.ToastNotificationManager.History.RemoveGroup(Group, a); }
                catch (Exception ex) { log.AppendLine($"  limpeza {a} falhou: {ex.Message}"); }
            await Task.Delay(5000);
            Gc();
            log.AppendLine($"depois de tirar as 200: {Mem()} · central do Windows {await Center()}");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "flood.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_CLIPSEARCHTEST") == "1")
        {
            await Task.Delay(4000); // (the hello wave first)
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Clip, false);
            await ShotAsync(folder, "search_empty", 900);
            _clipBox.Text = "boleto";
            await ShotAsync(folder, "search_typed", 400);
            _clipBox.Text = "";
            // scrolled down, then a search: back at the top, where the results start
            var clipSv = _clipScroller as ScrollViewer ?? FindScroller(_clipScroller!)!;
            clipSv.ScrollToVerticalOffset(400);
            await ShotAsync(folder, "search_scrolled", 500);
            double before = clipSv.VerticalOffset;
            _clipBox.Text = "a";
            await ShotAsync(folder, "search_after_scroll", 500);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "search.txt"), $"rolagem antes {before:0} · depois de pesquisar {clipSv.VerticalOffset:0}");
            // the pill with how many it found; its X empties the search
            _clip.DontSave = true;
            _clip.Items.Clear();
            foreach (var t in new[] { "Reunião remarcada para quinta", "Lista: pão e café", "Pauta da reunião" }) _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = t });
            _clipBox.Text = "reuniao";
            ShowClipKeysHint(true); // (opened by the shortcut: the pill still wins)
            string Pill() => ((TextBlock)((StackPanel)_clipFound.Child).Children[0]).Text;
            bool pillOk = _clipFound.IsVisible && !_clipKeysHint.IsVisible && Pill() == Loc.F("clip.found", 2);
            await ShotAsync(folder, "search_pill", 500);
            _clipBox.Text = "pauta";
            pillOk &= Pill() == Loc.T("clip.found.one");
            ClearClipSearch();
            await ShotAsync(folder, "search_clearing", 60);
            await ShotAsync(folder, "search_cleared", 500);
            pillOk &= _clipBox.Text == "" && !_clipFound.IsVisible && _clipKeysHint.IsVisible && _clipRows.Count == 3;
            ShowClipKeysHint(false);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "search.txt"), $"{Environment.NewLine}pílula ok: {pillOk}");
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_UIFIXTEST") == "1")
        {
            await Task.Delay(4000); // (the hello wave first)
            _forcedState = IslandState.Expanded;
            UpdateState();
            // Downloads: "agora" whole, folder at the edge, the X on hover, the thin bar when it scrolls
            SelectTab(Tab.Downloads, false);
            var dl = Enumerable.Range(1, 9).Select(i => new DownloadEntry($@"C:\teste\arquivo gigante {i}.zip", i * 9_678_123, DateTime.UtcNow)).ToList();
            BuildDownloadsTab(null, new List<DownloadFile>(), dl);
            await ShotAsync(folder, "dl", 900);
            _dlHistoryRows[1].RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
            DownloadsScroll.ScrollToVerticalOffset(30);
            await ShotAsync(folder, "dl_hover_scroll", 300);
            _dlSel.SetMode(true);
            _dlSel.Marked.Add(dl[0].Path);
            _dlSel.Sync();
            DownloadsScroll.ScrollToTop();
            await ShotAsync(folder, "dl_mode", 500);
            _dlSel.Reset();
            // Chat: one pair of eyes on the start screen; the thin bar on a long answer
            SelectTab(Tab.Chat, false);
            await ShotAsync(folder, "chat_idle", 900);
            SetChatView(ChatView.Answer);
            _answerText.Text = string.Join("\n\n", Enumerable.Range(1, 12).Select(i => $"Parágrafo {i}: a ilha dinâmica mostra música, timers e alertas no topo da tela."));
            await Task.Delay(500);
            _answerScroll.ScrollToVerticalOffset(60);
            await ShotAsync(folder, "chat_answer", 300);
            SetChatView(ChatView.Idle);
            // What's new: the full list with the thin bar
            SelectTab(Tab.News, false);
            _newsManual = true;
            ToggleNewsList();
            await Task.Delay(500);
            _newsScroll?.ScrollToVerticalOffset(40);
            await ShotAsync(folder, "news_list", 300);
            // Weather: the city box as a search pill
            SelectTab(Tab.Home, false);
            OpenCityPage();
            await ShotAsync(folder, "city_typed", 900);
            _cityBox!.Text = "";
            await ShotAsync(folder, "city_empty", 400);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_PATTERNTEST") == "1")
        {
            await Task.Delay(4000); // (the hello wave first)
            _forcedState = IslandState.Expanded;
            UpdateState();
            // Limpar pills and plain section titles
            SelectTab(Tab.Downloads, false);
            BuildDownloadsTab(null, new List<DownloadFile>(), Enumerable.Range(1, 3).Select(i => new DownloadEntry($@"C:\teste\arquivo{i}.pdf", i * 1234567, DateTime.UtcNow)).ToList());
            await ShotAsync(folder, "p_dl", 900);
            SelectTab(Tab.Clip, false);
            await ShotAsync(folder, "p_clip", 900);
            SelectTab(Tab.Home, false);
            OnNotice(new Notice(999961, "WhatsApp", "", "Carlos", "Já chegou?", DateTime.Now, null, false) { Accent = Color.FromRgb(0x25, 0xD3, 0x66) });
            await Task.Delay(300);
            EndNotice();
            OpenSubPage(Loc.T("notif.title"), NoticesPage);
            await ShotAsync(folder, "p_notices", 900);
            CloseSubPage(animate: false);
            // the event editor: name box, choices, buttons; and the list's "Próximos"
            OpenCalendar(DateTime.Today);
            await ShotAsync(folder, "p_cal", 900);
            OpenCalEditor(null);
            await ShotAsync(folder, "p_cal_editor", 900);
            CloseSubPage(animate: false);
            // clock: timer name box and shortcuts; alarm editor buttons
            SelectTab(Tab.Clock, false);
            ShowClockPage(alarms: false);
            await ShotAsync(folder, "p_timer", 900);
            ShowClockPage(alarms: true);
            OpenAlarmEditor(null);
            await ShotAsync(folder, "p_alarm_editor", 900);
            _edName.Focus();
            Keyboard.Focus(_edName);
            await ShotAsync(folder, "p_alarm_editor_focus", 300);
            CloseAlarmEditor();
            SelectTab(Tab.Focus, false);
            await ShotAsync(folder, "p_focus", 900);
            Application.Current.Shutdown();
            return;
        }
        // what a picture holds, frame by frame (NOTCHY_PICINFO=a.gif|b.webp): to see why a moving one stopped moving
        if (Environment.GetEnvironmentVariable("NOTCHY_PICINFO") is { Length: > 0 } infoPics)
        {
            var log = new System.Text.StringBuilder();
            foreach (var pic in infoPics.Split('|').SelectMany(x => x.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ? new[] { x, SaveWebp(x) } : new[] { x }))
            {
                try
                {
                    using var img = SixLabors.ImageSharp.Image.Load(pic);
                    log.AppendLine($"{System.IO.Path.GetFileName(pic)}: {img.Width}x{img.Height} formato {img.Metadata.DecodedImageFormat?.Name} quadros {img.Frames.Count} bytes {new System.IO.FileInfo(pic).Length}");
                    var gm = SixLabors.ImageSharp.MetadataExtensions.GetGifMetadata(img.Metadata);
                    var wm = SixLabors.ImageSharp.MetadataExtensions.GetWebpMetadata(img.Metadata);
                    log.AppendLine($"  gif: repetir {gm.RepeatCount} · webp: repetir {wm.RepeatCount} formato {wm.FileFormat} fundo {wm.BackgroundColor}");
                    for (int i = 0; i < Math.Min(img.Frames.Count, 6); i++)
                    {
                        var f = img.Frames[i];
                        var g = SixLabors.ImageSharp.MetadataExtensions.GetGifMetadata(f.Metadata);
                        var w = SixLabors.ImageSharp.MetadataExtensions.GetWebpMetadata(f.Metadata);
                        log.AppendLine($"  quadro {i}: gif atraso {g.FrameDelay} descarte {g.DisposalMethod} · webp atraso {w.FrameDelay} mistura {w.BlendMethod} descarte {w.DisposalMethod}");
                    }
                }
                catch (Exception ex) { log.AppendLine($"{pic}: {ex.Message}"); }
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "picinfo.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // the capture over a picture, the mouse moved by the test from one thing to the next (and back): how long each
        // takes to light up after the mouse gets there (NOTCHY_CAPLIVETEST=print.png; the picture is Premiere's window)
        if (Environment.GetEnvironmentVariable("NOTCHY_CAPLIVETEST") is { Length: > 0 } livePic)
        {
            var log = new System.Text.StringBuilder();
            var premiere = System.Diagnostics.Process.GetProcessesByName("Adobe Premiere Pro").FirstOrDefault()?.MainWindowHandle ?? IntPtr.Zero;
            log.AppendLine($"elementos pedidos a: {(premiere == IntPtr.Zero ? "ninguém" : "Premiere aberto")}");
            CaptureWindow.TestPicture = (livePic, new System.Drawing.Point(-8, -8), premiere);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var cap = new CaptureWindow(new Point(1720, 20), 400);
            log.AppendLine($"abrir: {clock.ElapsedMilliseconds}ms");
            double lastChange = 0;
            Rect lit = Rect.Empty;
            cap.LitChanged = r => { lastChange = clock.Elapsed.TotalMilliseconds; lit = r; };
            cap.Show();
            await Task.Delay(1500);
            var size = System.Drawing.Image.FromFile(livePic).Size;
            Point Dev(double fx, double fy) => new(-8 + fx * size.Width, -8 + fy * size.Height);
            var at = Dev(0.5, 0.5);
            var targets = new (string name, double fx, double fy)[]
            {
                ("ícone do painel", .03, .19), ("linha do tempo", .3, .645), ("texto no topo", .84, .14), ("vídeo", .7, .4),
                ("lista à direita", .93, .325), ("botão sob o vídeo", .7, .615), ("clipe", .47, .77),
                ("ícone do painel (de novo)", .03, .19), ("texto no topo (de novo)", .84, .14), ("clipe (de novo)", .47, .77)
            };
            foreach (var (name, fx, fy) in targets)
            {
                var to = Dev(fx, fy);
                for (int i = 1; i <= 25; i++) // (the mouse travels there in about 200 ms)
                {
                    var q = at + (to - at) * (i / 25.0);
                    cap.TestTrack(cap.StageOf(q.X, q.Y));
                    await Task.Delay(8);
                }
                at = to;
                double arrived = clock.Elapsed.TotalMilliseconds;
                while (clock.Elapsed.TotalMilliseconds - arrived < 3000 && clock.Elapsed.TotalMilliseconds - Math.Max(arrived, lastChange) < 700) await Task.Delay(10);
                var k = (cap.StageOf(1, 1) - cap.StageOf(0, 0)).X;
                log.AppendLine($"{name}: {(lastChange < arrived ? "já estava aceso ao chegar" : $"{lastChange - arrived:0}ms depois de chegar")} · {lit.Width / k:0}x{lit.Height / k:0}");
            }
            cap.Close();
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "caplive.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // the capture's blocks from a picture alone (NOTCHY_BLOCKSTEST=print.png): the boxes at some spots, as text
        if (Environment.GetEnvironmentVariable("NOTCHY_BLOCKSTEST") is { Length: > 0 } blockPic)
        {
            using var bmp = new System.Drawing.Bitmap(blockPic);
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var bytes = new byte[data.Stride * data.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            var blocks = new ImageBlocks(bytes, data.Stride);
            var sb = new System.Text.StringBuilder();
            foreach (var (fx, fy) in new[] { (.03, .19), (.30, .645), (.84, .14), (.70, .40), (.93, .325), (.70, .615), (.47, .77), (.035, .155) })
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var chain = blocks.Chain(new ImageBlocks.Box(0, 0, bmp.Width - 1, bmp.Height - 1), (int)(fx * bmp.Width), (int)(fy * bmp.Height));
                sb.AppendLine($"{fx},{fy}: {clock.ElapsedMilliseconds}ms " + string.Join(" > ", chain.Select(c => $"{c.W}x{c.H}@{c.X0},{c.Y0}")));
            }
            bmp.UnlockBits(data);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "blocks.txt"), sb.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only Settings pages (e.g. NOTCHY_SETTINGSTEST=calendar): straight to them, the island prints skipped
        settingsOnly = Environment.GetEnvironmentVariable("NOTCHY_SETTINGSTEST");
        if (!string.IsNullOrEmpty(settingsOnly)) goto settings;
        // only the pinned capture (quick): the names under the buttons, the zoom inside the picture, a corner resize
        if (Environment.GetEnvironmentVariable("NOTCHY_PINTEST") == "1")
        {
            await Task.Delay(1500);
            var v = new DrawingVisual();
            using (var dc = v.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x1E, 0x3A, 0x5F), Color.FromRgb(0xC9, 0x73, 0x5A), 30), null, new Rect(0, 0, 600, 360));
                for (int i = 0; i < 5; i++) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)(80 + i * 35), 200, (byte)(220 - i * 30))), null, new Rect(60 + i * 100, 300 - i * 45, 60, 40 + i * 45));
                dc.DrawEllipse(Brushes.White, null, new Point(300, 120), 30, 30);
            }
            var pic = new System.Windows.Media.Imaging.RenderTargetBitmap(600, 360, 96, 96, PixelFormats.Pbgra32);
            pic.Render(v);
            pic.Freeze();
            var pin = new PinWindow(pic, new Int32Rect(400, 300, 600, 360), _ => { }, (_, _) => { });
            pin.Show();
            await Task.Delay(700);
            // the real screen around it: Windows' rounded corners and shadow only show there
            using (var screen = new System.Drawing.Bitmap(700, 460))
            {
                using (var g = System.Drawing.Graphics.FromImage(screen)) g.CopyFromScreen(350, 250, 0, 0, screen.Size);
                screen.Save(System.IO.Path.Combine(folder, "p0_screen.png"));
            }
            pin.TestShowTools();
            pin.TestTip(0);
            await Task.Delay(400);
            pin.TestTip(1);
            await Task.Delay(70);
            pin.TestSave(System.IO.Path.Combine(folder, "p1_tip_sliding.png"));
            await Task.Delay(300);
            pin.TestTip(2);
            await Task.Delay(300);
            pin.TestSave(System.IO.Path.Combine(folder, "p2_tip_close.png"));
            double w0 = pin.Width, h0 = pin.Height;
            pin.TestZoom(new Point(300, 120), 2.5);
            await Task.Delay(200);
            pin.TestSave(System.IO.Path.Combine(folder, "p3_zoom.png"));
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "pin.txt"), $"zoom muda a janela: {pin.Width != w0 || pin.Height != h0} · {pin.TestZoomState}");
            pin.TestPan(new Vector(-150, -80));
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "pin.txt"), $"{Environment.NewLine}depois de mover: {pin.TestZoomState}");
            await Task.Delay(100);
            pin.TestSave(System.IO.Path.Combine(folder, "p3b_panned.png"));
            pin.TestResize(2, new Vector(-200, 0));
            await Task.Delay(300);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "pin.txt"), $"{Environment.NewLine}depois de diminuir: {pin.TestZoomState}{Environment.NewLine}");
            await Task.Delay(300);
            pin.TestSave(System.IO.Path.Combine(folder, "p4_smaller.png"));
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "pin.txt"), $" · depois de diminuir: {pin.Width:0}x{pin.Height:0} (era {w0:0}x{h0:0})");
            double right = pin.Left + pin.Width, bottom = pin.Top + pin.Height;
            pin.TestResize(3, new Vector(80, 0)); // the bottom-left corner, inward
            await Task.Delay(300);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "pin.txt"),
                $"{Environment.NewLine}canto esquerdo: {pin.Width:0}x{pin.Height:0} · borda direita {right:0} → {pin.Left + pin.Width:0} · topo {pin.Top:0}");
            var sweep = pin.TestSweep();
            double jump = sweep.Zip(sweep.Skip(1), (a, b) => Math.Abs(b - a)).Max();
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "pin.txt"), $"{Environment.NewLine}arrasto: {string.Join(" ", sweep)} · maior passo {jump:0.0}");
            pin.TestResetZoom();
            await Task.Delay(120);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "pin.txt"), $"{Environment.NewLine}voltando: {pin.TestZoomState}");
            await Task.Delay(400);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "pin.txt"), $"{Environment.NewLine}clique no %: {pin.TestZoomState}");
            pin.TestSave(System.IO.Path.Combine(folder, "p5_reset.png"));
            pin.Close();
            Application.Current.Shutdown();
            return;
        }
        // only copying back from Copiados (quick): the item the user saw fail, a few times
        if (Environment.GetEnvironmentVariable("NOTCHY_COPYBACKTEST") == "1")
        {
            var log = System.IO.Path.Combine(folder, "copiar.txt");
            await Task.Delay(2000);
            var item = _clip.Items.FirstOrDefault(i => i.Text.Contains("Never Met")) ?? _clip.Items.FirstOrDefault(i => i.Kind == ClipKind.Text);
            System.IO.File.AppendAllText(log, $"item: {(item == null ? "nenhum" : $"{item.Kind} '{item.Text}' de {item.App}")}{Environment.NewLine}");
            if (item != null)
                for (int i = 0; i < 4; i++)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    bool ok = await _clip.CopyBack(item);
                    string now = "";
                    try { now = Clipboard.GetText(); } catch (Exception ex) { now = "erro ao ler: " + ex.GetType().Name; }
                    System.IO.File.AppendAllText(log, $"vez {i + 1}: {(ok ? "copiou" : "FALHOU")} em {clock.ElapsedMilliseconds} ms · área de transferência: '{now}'{Environment.NewLine}");
                    await Task.Delay(400);
                }
            Application.Current.Shutdown();
            return;
        }
        // only the lyrics (quick): straight to LRCLIB for a few songs, how long and whether it found them
        if (Environment.GetEnvironmentVariable("NOTCHY_LYRICSTEST") == "1")
        {
            var log = System.IO.Path.Combine(folder, "letras.txt");
            foreach (var (t, a, al, secs) in new[]
                     {
                         ("High and Dry", "Radiohead", "The Bends", 257), ("Evidências", "Chitãozinho & Xororó", "", 278),
                         ("Bohemian Rhapsody", "Queen", "A Night at the Opera", 354), ("Tempo Perdido", "Legião Urbana", "", 301),
                         ("Blinding Lights", "The Weeknd", "After Hours", 200)
                     })
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string result;
                try
                {
                    var lrc = await _lyrics.TestFetchAsync(t, a, al, TimeSpan.FromSeconds(secs), CancellationToken.None);
                    result = lrc == null ? "sem letra" : $"achou ({LyricsService.Parse(lrc).Count} linhas)";
                }
                catch (Exception ex)
                {
                    result = "falhou: " + ex.GetType().Name + " " + ex.Message;
                }
                System.IO.File.AppendAllText(log, $"{t} — {a}: {result} em {clock.Elapsed.TotalSeconds:0.0} s{Environment.NewLine}");
            }
            // a song that doesn't exist: the second time it's known at once
            string fake = "Musica que nao existe " + DateTime.Now.Ticks;
            for (int i = 1; i <= 2; i++)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string what;
                try
                {
                    using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    var got = await _lyrics.GetAsync(fake, "Ninguem", "", TimeSpan.FromSeconds(180), guard.Token);
                    what = got == null ? "sem letra" : "achou?";
                }
                catch (Exception ex)
                {
                    what = "erro " + ex.GetType().Name + ": " + ex.Message;
                }
                System.IO.File.AppendAllText(log, $"inventada, vez {i}: {what} em {clock.Elapsed.TotalSeconds:0.00} s · guardada {_lyrics.IsKnown(fake, "Ninguem")}{Environment.NewLine}");
            }
            // the Spotify queue, fetched ahead
            if (Spotify.IsConnected)
            {
                var queue = (await Spotify.QueueAsync()).Take(3).ToList();
                System.IO.File.AppendAllText(log, $"fila do Spotify: {string.Join(" | ", queue.Select(q => $"{q.Name} — {q.Artists} ({q.Album}, {q.Duration.TotalSeconds:0} s) já tinha {_lyrics.IsKnown(q.Name, q.Artists)}"))}{Environment.NewLine}");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                await PrefetchLyrics(CancellationToken.None);
                System.IO.File.AppendAllText(log, $"busca adiantada em {clock.Elapsed.TotalSeconds:0.0} s: {string.Join(" | ", queue.Select(q => $"{q.Name}: {_lyrics.IsKnown(q.Name, q.Artists)}"))}{Environment.NewLine}");
            }
            else System.IO.File.AppendAllText(log, "Spotify não conectado: a busca adiantada não foi testada" + Environment.NewLine);
            Application.Current.Shutdown();
            return;
        }
        // only the news of this version (quick): each highlight card with its little picture, then the full list
        if (Environment.GetEnvironmentVariable("NOTCHY_NEWSTEST") == "1")
        {
            await Task.Delay(4000);
            // (seen in memory only: showing it must not save "seen" over the user's settings)
            S.LastSeenNotes = WhatsNew.Version;
            _whatsNewPending = false;
            ShowWhatsNew();
            await Task.Delay(1000);
            _newsManual = true;
            for (int i = 0; i < WhatsNew.Highlights.Length; i++)
            {
                ShowNewsCard(i, animate: false);
                await ShotAsync(folder, $"n{i}_{WhatsNew.Highlights[i].Art}_a", 900);
                await ShotAsync(folder, $"n{i}_{WhatsNew.Highlights[i].Art}_b", 700);
            }
            ToggleNewsList();
            await ShotAsync(folder, "n9_list", 700);
            Application.Current.Shutdown();
            return;
        }
        // only the glass (quick): the real island over a colourful window, the same spot without it, and the bar's
        // glass made from that for several blur strengths; the closest one wins (mean difference per channel)
        if (Environment.GetEnvironmentVariable("NOTCHY_GLASSTEST") == "1")
        {
            await Task.Delay(4000);
            var log = System.IO.Path.Combine(folder, "vidro.txt");
            var dpiNow = VisualTreeHelper.GetDpi(this);
            var a = Island.PointToScreen(new Point(0, _topHidden));
            var b = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
            const int Pad = 320;
            var rect = new System.Drawing.Rectangle((int)a.X - Pad, (int)a.Y, (int)(b.X - a.X) + 2 * Pad, (int)(b.Y - a.Y) + 360);
            var colours = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                Left = rect.Left / dpiNow.DpiScaleX - 60, Top = 0, Width = rect.Width / dpiNow.DpiScaleX + 120, Height = rect.Bottom / dpiNow.DpiScaleY + 60
            };
            bool dark = Environment.GetEnvironmentVariable("NOTCHY_GLASSDARK") == "1";
            var canvas = new Canvas { Background = dark
                ? new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(0x10, 0x14, 0x30), 0), new(Color.FromRgb(0x3A, 0x10, 0x40), 0.5), new(Color.FromRgb(0x08, 0x30, 0x28), 1) }, 0)
                : new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(0xFF, 0x5A, 0x5F), 0), new(Color.FromRgb(0xFF, 0xD1, 0x66), 0.25),
                new(Color.FromRgb(0x6E, 0xE7, 0xC4), 0.5), new(Color.FromRgb(0x7F, 0xD0, 0xFF), 0.75), new(Color.FromRgb(0xB9, 0xA6, 0xFF), 1) }, 0) };
            var rnd = new Random(4);
            for (int i = 0; i < 160; i++)
            {
                var e = new System.Windows.Shapes.Ellipse { Width = 10 + rnd.Next(40), Height = 10 + rnd.Next(40), Fill = new SolidColorBrush(Color.FromRgb((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256))) };
                Canvas.SetLeft(e, rnd.Next((int)colours.Width));
                Canvas.SetTop(e, rnd.Next((int)colours.Height));
                canvas.Children.Add(e);
            }
            colours.Content = canvas;
            colours.Show();
            colours.Activate();
            Activate();
            await Task.Delay(1200);
            System.Drawing.Bitmap Grab()
            {
                var bmp = new System.Drawing.Bitmap(rect.Width, rect.Height);
                using var g = System.Drawing.Graphics.FromImage(bmp);
                g.CopyFromScreen(rect.Left, rect.Top, 0, 0, bmp.Size);
                return bmp;
            }
            using var withIsland = Grab();
            withIsland.Save(System.IO.Path.Combine(folder, "g_real.png"));
            Opacity = 0; // (the glass goes with it)
            await Task.Delay(500);
            using var behind = Grab();
            behind.Save(System.IO.Path.Combine(folder, "g_behind.png"));
            Opacity = 1;
            colours.Close();
            var behindSrc = new System.Windows.Media.Imaging.BitmapImage();
            behindSrc.BeginInit();
            behindSrc.UriSource = new Uri(System.IO.Path.Combine(folder, "g_behind.png"));
            behindSrc.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            behindSrc.EndInit();
            // only the inside of the island counts (no text: a strip below the middle, away from the edges)
            int x0 = Pad + 60, x1 = rect.Width - Pad - 60, y0 = (int)((b.Y - a.Y) * 0.55), y1 = (int)((b.Y - a.Y) * 0.85);
            double Diff(System.Drawing.Bitmap mine)
            {
                double sum = 0;
                int n = 0;
                for (int y = y0; y < y1; y += 2)
                    for (int x = x0; x < x1; x += 2)
                    {
                        var p = withIsland.GetPixel(x, y);
                        var q = mine.GetPixel(x, y);
                        sum += Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B);
                        n += 3;
                    }
                return sum / Math.Max(1, n);
            }
            System.IO.File.AppendAllText(log, $"desfoque {S.BlurIntensity}% · escurecimento {S.BlurTint}% · sem vidro (só a tela): {Diff(behind):0.0}{Environment.NewLine}");
            var best = (diff: double.MaxValue, scale: 0.0, radius: 0.0);
            foreach (var scale in new[] { 1.0 / 8, 1.0 / 16 })
                foreach (var radius in new[] { 3.0, 5.0, 7.0, 9.0, 12.0 })
                {
                    var glass = CaptureWindow.TestGlassOver(behindSrc, scale, radius);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(glass));
                    string file = System.IO.Path.Combine(folder, $"g_{1 / scale:0}_{radius:0}.png");
                    using (var f = System.IO.File.Create(file)) enc.Save(f);
                    using var mine = new System.Drawing.Bitmap(file);
                    double d = Diff(mine);
                    System.IO.File.AppendAllText(log, $"1/{1 / scale:0} raio {radius:0}: {d:0.0}{Environment.NewLine}");
                    if (d < best.diff) best = (d, scale, radius);
                }
            System.IO.File.AppendAllText(log, $"melhor: 1/{1 / best.scale:0} raio {best.radius:0} ({best.diff:0.0}){Environment.NewLine}");
            Application.Current.Shutdown();
            return;
        }
        // only the screen capture (quick): Print Screen opens it, an area with marks, the colours, the trip to the island, the notice
        // while the picture flies up to the island: does the capture window still take the clicks? (asks Windows which
        // window is under a few points of the screen, the same thing it does to decide who gets a click)
        if (Environment.GetEnvironmentVariable("NOTCHY_CAPTURECLICKTEST") == "1")
        {
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Native.POINT p);
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern long GetWindowLongPtr(IntPtr h, int index);
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
            var log = new System.Text.StringBuilder();
            await Task.Delay(5000);
            keybd_event(0x2C, 0, 0, UIntPtr.Zero);
            keybd_event(0x2C, 0, 2, UIntPtr.Zero);
            await Task.Delay(900);
            var cw = _capture;
            if (cw != null)
            {
                var own = new System.Windows.Interop.WindowInteropHelper(cw).Handle;
                void Probe(string when)
                {
                    long ex = GetWindowLongPtr(own, -20);
                    log.Append($"{when}: estilo transparente={(ex & 0x20) != 0} camada={(ex & 0x80000) != 0} ·");
                    var dpiC = VisualTreeHelper.GetDpi(cw);
                    int mx = (int)(650 * dpiC.DpiScaleX), my = (int)(450 * dpiC.DpiScaleY); // (the middle of the picked area: where the picture starts)
                    foreach (var (x, y) in new[] { (mx, my), (200, 200), (900, 700), (1600, 1100) })
                    {
                        var h = GetAncestor(WindowFromPoint(new Native.POINT { X = x, Y = y }), 2);
                        GetWindowThreadProcessId(h, out uint pid);
                        string who = h == own ? "CAPTURA" : h == _hwnd ? "ilha" : pid == (uint)Environment.ProcessId ? "outra janela do Notchy" : "app de baixo";
                        log.Append($" ({x},{y})={who}");
                    }
                    log.AppendLine();
                }
                Probe("escolhendo");
                cw.TestSelect(new Rect(400, 300, 500, 300));
                await Task.Delay(400);
                Probe("editando");
                cw.TestHoldFly();
                var fly = cw.TestFinish(CaptureAction.Copy);
                await Task.Delay(300);
                cw.TestFlyAt(0.05);
                await Task.Delay(100);
                Probe("voo começando");
                cw.TestFlyAt(0.3);
                await Task.Delay(100);
                Probe("voando");
                // a few frames of the flight, from the real screen (the picture in its own window now)
                var scr = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                foreach (var t in new[] { 0.12, 0.3, 0.45, 0.6, 0.72, 0.8, 0.9 })
                {
                    cw.TestFlyAt(t);
                    await Task.Delay(120);
                    using var bmp = new System.Drawing.Bitmap(scr.Width / 2, scr.Height / 2);
                    using (var full = new System.Drawing.Bitmap(scr.Width, scr.Height))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(full)) g.CopyFromScreen(scr.Left, scr.Top, 0, 0, full.Size);
                        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.DrawImage(full, 0, 0, bmp.Width, bmp.Height);
                    }
                    bmp.Save(System.IO.Path.Combine(folder, $"voo_{t:0.00}.png"));
                }
                cw.TestFlyAt(5);
                await Task.Delay(500);
            }
            else log.AppendLine("a captura não abriu");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "clique-log.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_CAPTURETEST") == "1")
        {
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
            var log = System.IO.Path.Combine(folder, "captura.txt");
            void Note(string line) => System.IO.File.AppendAllText(log, line + Environment.NewLine);
            await Task.Delay(4000); // (the hello wave first)
            keybd_event(0x2C, 0, 0, UIntPtr.Zero);
            keybd_event(0x2C, 0, 2, UIntPtr.Zero);
            await Task.Delay(900);
            var cw = _capture;
            Note($"Print Screen abriu: {cw?.IsVisible == true} · ilha escondida: {Opacity:0}");
            if (cw == null)
            {
                Application.Current.Shutdown();
                return;
            }
            var isl = cw.TestIsland;
            Note($"ilha em {isl.X:0},{isl.Y:0}");
            cw.TestHover(new Point(isl.X - 300, 300));
            await Task.Delay(300);
            cw.TestSave(System.IO.Path.Combine(folder, "k1_hover.png"));
            var area = new Rect(isl.X - 380, 220, 620, 360);
            cw.TestDrag(area);
            await Task.Delay(200);
            cw.TestSave(System.IO.Path.Combine(folder, "k2_drag.png"));
            cw.TestHoldBar();
            cw.TestSelect(area);
            await Task.Delay(100);
            // the toolbar's entrance, moment by moment (the island down to the area)
            var film = new Rect(area.X - 80, 0, Math.Max(area.Width + 160, 760), area.Bottom + 110);
            int frame = 0;
            foreach (var t in new[] { 0.0, 0.04, 0.08, 0.12, 0.18, 0.24, 0.3, 0.36, 0.42, 0.46, 0.5, 0.54, 0.58, 0.62, 0.66, 0.72, 0.8, 0.9 })
            {
                cw.TestBarAt(t);
                await Task.Delay(30);
                cw.TestSaveRegion(System.IO.Path.Combine(folder, $"b{frame++:00}_{t:0.00}.png"), film);
            }
            await Task.Delay(300);
            cw.TestMark("Arrow", new Point(area.X + 60, area.Y + 60), new Point(area.X + 220, area.Y + 140));
            cw.TestMark("Rect", new Point(area.X + 260, area.Y + 40), new Point(area.X + 420, area.Y + 200));
            cw.TestColor(3);
            cw.TestMark("Pen", new Point(area.X + 60, area.Y + 260), new Point(area.X + 300, area.Y + 300));
            cw.TestColor(2);
            cw.TestMark("Marker", new Point(area.X + 330, area.Y + 290), new Point(area.X + 560, area.Y + 290));
            cw.TestMark("Blur", new Point(area.X + 450, area.Y + 60), new Point(area.X + 590, area.Y + 150));
            cw.TestColor(0);
            cw.TestText(new Point(area.X + 70, area.Y + 200), "olha aqui!");
            await Task.Delay(300);
            cw.TestSave(System.IO.Path.Combine(folder, "k3_edit.png"));
            cw.TestPop(true);
            await Task.Delay(350);
            cw.TestSave(System.IO.Path.Combine(folder, "k4_colors.png"));
            cw.TestPop(false);
            cw.TestHoldFly();
            var fly = cw.TestFinish(CaptureAction.Copy);
            await Task.Delay(50);
            // the trip to the island, moment by moment (the top of the screen, where it arrives)
            // the real screen around the island (the live island is over the capture now, and takes the picture in)
            var islandMid = Island.PointToScreen(new Point(Island.ActualWidth / 2, _topHidden));
            var grabRect = new System.Drawing.Rectangle((int)islandMid.X - 330, (int)islandMid.Y - 4, 660, 150);
            void GrabScreen(string name)
            {
                using var bmp = new System.Drawing.Bitmap(grabRect.Width, grabRect.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grabRect.Left, grabRect.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, name + ".png"));
            }
            double oldW = Island.ActualWidth;
            int f2 = 0;
            foreach (var t in new[] { 0.3, 0.5, 0.62, 0.68 })
            {
                cw.TestFlyAt(t);
                await Task.Delay(60);
                GrabScreen($"h{f2++:00}_{t:0.00}");
            }
            // from the arrival on, in real time: the island opens while the capture fades over it
            var real = System.Diagnostics.Stopwatch.StartNew();
            while (real.Elapsed.TotalSeconds < 0.7)
            {
                double t = 0.72 + real.Elapsed.TotalSeconds;
                cw.TestFlyAt(t);
                await Task.Delay(45);
                GrabScreen($"h{f2++:00}_{t:0.00}");
                System.IO.File.AppendAllText(log, $"{t:0.00}: {_state} {_compactMode} ilha {Island.ActualWidth:0}x{Island.ActualHeight:0} vis {Island.Visibility} janela {Opacity:0.0} compacto {CompactPanel.Opacity:0.00} aviso {_noticePill.Opacity:0.00} topo {_topHidden:0} captura {cw.IsVisible} · luz {FocusLight.Visibility} {FocusLight.Opacity:0.00} {(FocusLight.Stroke as SolidColorBrush)?.Color} {FocusLight.Width:0}x{FocusLight.Height:0} trilho {FocusTrack.Opacity:0.00}{Environment.NewLine}");
            }
            cw.TestFlyAt(2);
            await Task.Delay(100);
            // which window draws what: the island, then its glass, left out of the picture
            GrabScreen("x0_tudo");
            // who still has the old width (and shows)?
            void Walk(DependencyObject d, int depth)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                {
                    var c = VisualTreeHelper.GetChild(d, i);
                    if (c is FrameworkElement fe && fe.IsVisible && fe.Opacity > 0.01 && Math.Abs(fe.ActualWidth - oldW) < 8)
                        System.IO.File.AppendAllText(log, $"largura antiga ({oldW:0}): {fe.GetType().Name} '{fe.Name}' {fe.ActualWidth:0}x{fe.ActualHeight:0} opac {fe.Opacity:0.00} pai '{(VisualTreeHelper.GetParent(fe) as FrameworkElement)?.Name}'{Environment.NewLine}");
                    Walk(c, depth + 1);
                }
            }
            Walk(this, 0);
            SetWindowDisplayAffinity(_hwnd, 0x11);
            await Task.Delay(80);
            GrabScreen("x1_sem_ilha");
            SetWindowDisplayAffinity(_hwnd, 0);
            if (_backdrop != null) SetWindowDisplayAffinity(_backdrop.Hwnd, 0x11);
            await Task.Delay(80);
            GrabScreen("x2_sem_vidro");
            if (_backdrop != null) SetWindowDisplayAffinity(_backdrop.Hwnd, 0);
            await fly;
            await Task.Delay(400);
            Note($"copiado: {Clipboard.ContainsImage()} · aviso: {_compactMode} · ilha visível: {Opacity:0}");
            await ShotAsync(folder, "k6_notice", 200);
            await ShotAsync(folder, "k7_notice_later", 1200);
            if (ShotPicture != null) Note($"imagem {ShotPicture.PixelWidth}x{ShotPicture.PixelHeight} · arquivo {ShotShown?.File}");
            Application.Current.Shutdown();
            return;
        }
        // only the shelf's sideways scroll (quick): many files, the wheel walks along them and the thin bar shows
        if (Environment.GetEnvironmentVariable("NOTCHY_SHELFSCROLLTEST") == "1")
        {
            _shelfDontSave = true; // (made-up files; the saved shelf is left alone)
            _shelf.Clear();
            string dir = System.IO.Path.Combine(folder, "arquivos");
            System.IO.Directory.CreateDirectory(dir);
            for (int i = 1; i <= 14; i++)
            {
                var p = System.IO.Path.Combine(dir, $"arquivo {i}.txt");
                System.IO.File.WriteAllText(p, "x");
                _shelf.Add(p);
            }
            RenderShelf();
            await Task.Delay(4000); // (the hello wave first)
            _forcedState = IslandState.Expanded;
            UpdateState();
            await Task.Delay(900);
            SelectTab(Tab.Shelf, false);
            // 14 files: rows of 5 read left to right, two rows seen, the third reached scrolling down
            await ShotAsync(folder, "h1_start", 1200);
            _shelfSel.SetMode(true);
            _shelfSel.MarkAll();
            await ShotAsync(folder, "h1_marked", 500);
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -360) { RoutedEvent = UIElement.MouseWheelEvent };
            ShelfScroll.RaiseEvent(wheel);
            await ShotAsync(folder, "h2a_gliding", 60);
            await ShotAsync(folder, "h2_wheel", 600);
            ShelfScroll.ScrollToBottom();
            await ShotAsync(folder, "h3_end", 400);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "result.txt"), $"rolável para baixo {ShelfScroll.ScrollableHeight:0} posição {ShelfScroll.VerticalOffset:0} · para o lado {ShelfScroll.ScrollableWidth:0}");
            // a vertical list too: the news
            _shelfSel.SetMode(false);
            ShowWhatsNew();
            await Task.Delay(1000);
            ToggleNewsList();
            await ShotAsync(folder, "v1_top", 700);
            if (_newsScroll != null)
            {
                var trail = new System.Text.StringBuilder($" | antes {_newsScroll.VerticalOffset:0}:");
                _newsScroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -240) { RoutedEvent = UIElement.MouseWheelEvent });
                for (int i = 0; i < 12; i++)
                {
                    await Task.Delay(30);
                    trail.Append($" {_newsScroll.VerticalOffset:0}");
                }
                System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "result.txt"), trail.ToString());
                await ShotAsync(folder, "v2_gliding", 60);
                await ShotAsync(folder, "v3_middle", 600);
                System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "result.txt"), $" | novidades {_newsScroll.VerticalOffset:0} de {_newsScroll.ScrollableHeight:0}");
            }
            Application.Current.Shutdown();
            return;
        }
        // only Limpar on the shelf (quick): the files pop, the box swallows the sparks. Puts the saved shelf back after.
        if (Environment.GetEnvironmentVariable("NOTCHY_CLEARTEST") == "1")
        {
            var saved = _shelf.ToList();
            var files = new[] { "foto-praia.png", "relatório.pdf", "músicas.zip" }.Select(n =>
            {
                var p = System.IO.Path.Combine(folder, n);
                System.IO.File.WriteAllText(p, "x");
                return p;
            }).ToList();
            _shelf.Clear();
            _shelf.AddRange(files);
            RenderShelf();
            await Task.Delay(4000); // (the hello wave first)
            _forcedState = IslandState.Expanded;
            UpdateState();
            await Task.Delay(900);
            SelectTab(Tab.Shelf, false);
            await Task.Delay(1200);
            ShelfClear_Click(this, new RoutedEventArgs());
            foreach (var (name, ms) in new[] { ("c1_pop", 120), ("c2_hang", 250), ("c3_box", 300), ("c4_pull", 350), ("c5_pull", 200), ("c6_closed", 300), ("c7_rest", 1200) })
                await ShotAsync(folder, name, ms);
            _shelf.Clear();
            _shelf.AddRange(saved);
            SaveShelf();
            Application.Current.Shutdown();
            return;
        }
        // the shelf's layout by how many files it holds (made-up files; the saved shelf is left alone)
        if (Environment.GetEnvironmentVariable("NOTCHY_SHELFLAYOUTTEST") == "1")
        {
            _shelfDontSave = true;
            string dir = System.IO.Path.Combine(folder, "arquivos");
            if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true);
            System.IO.Directory.CreateDirectory(dir);
            var files = new List<string>();
            for (int i = 0; i < 12; i++)
            {
                string f;
                if (i % 3 == 2)
                {
                    f = System.IO.Path.Combine(dir, new[] { "notas da reunião de segunda.txt", "relatório.pdf", "músicas.zip", "planilha.xlsx" }[i / 3]);
                    System.IO.File.WriteAllText(f, new string('x', 2000 * (i + 1)));
                }
                else
                {
                    var v = new DrawingVisual();
                    using (var dc = v.RenderOpen())
                        dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb((byte)(0x40 + i * 15), 0xB0, 0x90), Color.FromRgb(0x50, 0x40, (byte)(0xD0 - i * 10)), 45), null, new Rect(0, 0, 300, 220));
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(300, 220, 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(v);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                    f = System.IO.Path.Combine(dir, $"foto-{i + 1}.png");
                    using (var fs = System.IO.File.Create(f)) enc.Save(fs);
                }
                files.Add(f);
            }
            async Task Show(int n, string name)
            {
                _shelf.Clear();
                _shelf.AddRange(files.Take(n));
                RenderShelf();
                if (n >= 3) { _shelfSel.Marked.Clear(); _shelfSel.Marked.Add(files[1]); _shelfSel.Sync(); }
                await ShotAsync(folder, name, 700);
                _shelfSel.Reset();
                if (n == 10)
                {
                    // the whole name on hover: opens right under the cut name, centred on it
                    var (card, lbl) = _shelfCards[files[2]];
                    var tt = (ToolTip)card.ToolTip;
                    tt.IsOpen = true;
                    await Task.Delay(500);
                    var l = lbl.PointToScreen(new Point(lbl.ActualWidth / 2, lbl.ActualHeight));
                    var t = tt.PointToScreen(new Point(tt.ActualWidth / 2, 0));
                    System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "nome-dica.txt"),
                        $"cortado: {string.Concat(lbl.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text))} · dica aberta {tt.IsOpen} · centro x nome {l.X:0} dica {t.X:0} · topo da dica {t.Y - l.Y:0}px abaixo do nome · largura {tt.ActualWidth:0} · cor do nome {((TextBlock)((StackPanel)tt.Content).Children[0]).Foreground}");
                    // the island comes back on top every few seconds: the tip must come back above it
                    var tipHwnd = (PresentationSource.FromVisual(tt) as System.Windows.Interop.HwndSource)?.Handle ?? IntPtr.Zero;
                    Native.BringToTopmost(_hwnd);
                    bool under = !Native.IsInFront(tipHwnd, _hwnd);
                    RaiseOpenTips();
                    System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "nome-dica.txt"),
                        $"\nilha volta ao topo: dica ficou atrás {under} · depois de RaiseOpenTips na frente {tipHwnd != IntPtr.Zero && Native.IsInFront(tipHwnd, _hwnd)}");
                    tt.IsOpen = false;
                }
            }
            foreach (var place in new[] { IslandPlace.Top, IslandPlace.Right })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(2500);
                _forcedState = IslandState.Expanded;
                UpdateState();
                await Task.Delay(900);
                SelectTab(Tab.Shelf, false);
                await Task.Delay(900);
                foreach (int n in place == IslandPlace.Top ? new[] { 2, 4, 5, 10, 12 } : new[] { 3, 7 })
                    await Show(n, $"{place}-{n:00}");
                // "Selecionar" with nothing marked yet: the count says so, Todos and ✕ beside it
                _shelfSel.SetMode(true);
                await ShotAsync(folder, $"{place}-modo", 600);
                _shelfSel.Reset();
            }
            Application.Current.Shutdown();
            return;
        }
        // the shelf's quick actions on real files made here (the saved shelf is left alone): the ••• menu, its choices, a
        // conversion and its undo, the bottom row with files marked, renaming
        if (Environment.GetEnvironmentVariable("NOTCHY_SHELFACTTEST") == "1")
        {
            _shelfDontSave = true;
            var log = new System.Text.StringBuilder();
            string dir = System.IO.Path.Combine(folder, "arquivos");
            if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true);
            System.IO.Directory.CreateDirectory(dir);
            string Pic(string name, Color a, Color b)
            {
                var v = new DrawingVisual();
                using (var dc = v.RenderOpen())
                {
                    dc.DrawEllipse(new LinearGradientBrush(a, b, 45), null, new Point(160, 120), 150, 110); // (transparent corners)
                    dc.DrawRectangle(Brushes.White, null, new Rect(120, 90, 80, 60));
                }
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(320, 240, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(v);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                string p = System.IO.Path.Combine(dir, name);
                using (var f = System.IO.File.Create(p)) enc.Save(f);
                return p;
            }
            System.Windows.Media.Imaging.BitmapFrame Open(string p) =>
                System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri(p), System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreImageCache, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
            string photo = Pic("foto-praia.png", Color.FromRgb(0xF4, 0xB8, 0x60), Color.FromRgb(0x5B, 0x4B, 0xD6));
            string shot = Pic("print-tela.png", Color.FromRgb(0x3A, 0xD0, 0xB0), Color.FromRgb(0x20, 0x40, 0x90));
            string notes = System.IO.Path.Combine(dir, "notas.txt");
            System.IO.File.WriteAllText(notes, "notas de teste");
            string zip = System.IO.Path.Combine(dir, "músicas.zip");
            using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
                System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(z, notes, "faixa.txt");
            _shelf.Clear();
            _shelf.AddRange(new[] { photo, shot, notes, zip });
            RenderShelf();
            await Task.Delay(4000);
            _forcedState = IslandState.Expanded;
            UpdateState();
            await Task.Delay(900);
            SelectTab(Tab.Shelf, false);
            await Task.Delay(1200);
            OpenShelfMenu(photo, _shelfCards[photo].card);
            await ShotAsync(folder, "a1_menu", 400);
            log.AppendLine($"menu: desfoque {S.BlurEnabled} (intensidade {S.BlurIntensity}, escurecer {S.BlurTint}) · transparência {S.SeeThrough} · fundo {_shelfMenu?.Background} · arquivos desfocados {(_shelfRowHost?.Effect as System.Windows.Media.Effects.BlurEffect)?.Radius:0.#}");
            if ((_shelfMenu?.Child as Panel)?.Children[^1] is Grid { Children.Count: > 0 } menuHost && menuHost.Children[0] is System.Windows.Controls.Primitives.UniformGrid menuGrid)
            {
                // the choices coming in (part way, then settled), and back to the list
                menuGrid.Children[0].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                await ShotAsync(folder, "a1c_menu_choices_mid", 90);
                await ShotAsync(folder, "a1c_menu_choices", 500);
                var backText = ((StackPanel)menuHost.Children[^1]).Children[0];
                backText.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                await ShotAsync(folder, "a1d_menu_back_mid", 90);
                await ShotAsync(folder, "a1d_menu_back", 500);
            }
            else log.AppendLine("menu: sem a grade de itens");
            // WEBP: a picture, and a moving GIF that stays moving
            string gif = System.IO.Path.Combine(dir, "anima.gif");
            {
                var genc = new System.Windows.Media.Imaging.GifBitmapEncoder();
                foreach (var c in new[] { Colors.OrangeRed, Colors.SteelBlue })
                {
                    var v = new DrawingVisual();
                    using (var dc = v.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(c), null, new Rect(0, 0, 64, 48));
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(64, 48, 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(v);
                    genc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                }
                using (var f = System.IO.File.Create(gif)) genc.Save(f);
            }
            log.AppendLine($"opções de converter (png): {string.Join(", ", ShelfActsFor(new[] { photo }, false).First(x => x.Key == "convert").Choices!)} · (gif): {string.Join(", ", ShelfActsFor(new[] { gif }, false).First(x => x.Key == "convert").Choices!)}");
            var webps = DoShelfAct(new List<string> { photo, gif }, "convert", "WEBP");
            foreach (var w in webps)
                using (var img = SixLabors.ImageSharp.Image.Load(w))
                    log.AppendLine($"webp: {System.IO.Path.GetFileName(w)} {img.Width}x{img.Height} quadros {img.Frames.Count} formato {img.Metadata.DecodedImageFormat?.Name}");
            var backToPng = DoShelfAct(new List<string> { webps[0] }, "convert", "PNG");
            log.AppendLine($"webp de volta para png: {System.IO.Path.GetFileName(backToPng[0])} {new System.IO.FileInfo(backToPng[0]).Length > 0}");
            using (var anim = SixLabors.ImageSharp.Image.Load(webps[1]))
                log.AppendLine($"gif animado: tempo do 1º quadro {SixLabors.ImageSharp.MetadataExtensions.GetWebpMetadata(anim.Frames[0].Metadata).FrameDelay} ms (esperado 100)");
            // a TIFF never reaches ImageSharp's own reader (3.1.12 has holes there): Windows reads it, ImageSharp gets a PNG
            string tif = System.IO.Path.Combine(dir, "digitalizado.tif");
            {
                var tenc = new System.Windows.Media.Imaging.TiffBitmapEncoder();
                tenc.Frames.Add(Open(photo));
                using var f = System.IO.File.Create(tif);
                tenc.Save(f);
            }
            var tifWebp = DoShelfAct(new List<string> { tif }, "convert", "WEBP");
            using (var tw = SixLabors.ImageSharp.Image.Load(tifWebp[0]))
                log.AppendLine($"tiff para webp: {System.IO.Path.GetFileName(tifWebp[0])} {tw.Width}x{tw.Height} · opções do tiff: {string.Join(", ", ShelfActsFor(new[] { tif }, false).First(x => x.Key == "convert").Choices!)}");
            bool refused;
            try { using var _ = SixLabors.ImageSharp.Image.Load(SafeRead(keepMetadata: false), tif); refused = false; }
            catch (SixLabors.ImageSharp.UnknownImageFormatException) { refused = true; }
            log.AppendLine($"o ImageSharp recusa ler TIFF direto: {refused}");
            foreach (var f in webps.Concat(backToPng).Append(gif).Concat(tifWebp).Append(tif)) System.IO.File.Delete(f);
            CloseShelfMenu();
            OpenShelfMenu(zip, _shelfCards[zip].card);
            await ShotAsync(folder, "a1b_menu_zip", 400);
            CloseShelfMenu();
            await Task.Delay(200);
            RunShelfAct(new List<string> { photo }, "convert", "JPG");
            await Task.Delay(1500);
            string jpg = System.IO.Path.Combine(dir, "foto-praia.jpg");
            log.AppendLine($"converter: jpg existe {System.IO.File.Exists(jpg)} · na prateleira depois da foto {_shelf.IndexOf(jpg) == _shelf.IndexOf(photo) + 1} · original intacto {System.IO.File.Exists(photo)}");
            if (System.IO.File.Exists(jpg))
            {
                var px = new byte[4];
                new System.Windows.Media.Imaging.FormatConvertedBitmap(Open(jpg), PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(1, 1, 1, 1), px, 4, 0);
                log.AppendLine($"  canto transparente virou branco: {px[0] > 240 && px[1] > 240 && px[2] > 240} ({px[2]},{px[1]},{px[0]})");
            }
            await ShotAsync(folder, "a2_converted", 300);
            _shelfUndo?.Invoke();
            await Task.Delay(500);
            log.AppendLine($"desfazer: jpg apagado {!System.IO.File.Exists(jpg)} · fora da prateleira {!_shelf.Contains(jpg)}");
            await ShotAsync(folder, "a3_undone", 300);
            RunShelfAct(new List<string> { photo }, "resize", "50%");
            await Task.Delay(1500);
            string half = System.IO.Path.Combine(dir, "foto-praia (50%).png");
            if (System.IO.File.Exists(half))
            {
                var d = Open(half);
                log.AppendLine($"reduzir 50%: {d.PixelWidth}x{d.PixelHeight} (esperado 160x120)");
            }
            else log.AppendLine("reduzir 50%: arquivo não apareceu");
            RunShelfAct(new List<string> { half }, "rotate", null);
            await Task.Delay(1200);
            if (System.IO.File.Exists(half))
            {
                var d = Open(half);
                log.AppendLine($"girar um arquivo feito aqui gira no lugar: {d.PixelWidth}x{d.PixelHeight} (esperado 120x160) · arquivos na pasta {System.IO.Directory.GetFiles(dir).Length}");
            }
            await ShotAsync(folder, "a4_resized_rotated", 300);
            // files marked: the bottom row turns into their actions
            _shelfSel.Marked.Add(photo);
            _shelfSel.Marked.Add(shot);
            _shelfSel.Sync();
            await ShotAsync(folder, "a5_marked_row", 500);
            var chip = (FrameworkElement)_shelfActs.Children[0];
            OpenShelfTray(chip, new List<(string, Action)> { ("PNG", () => { }), ("JPG", () => { }), ("WEBP", () => { }) });
            await ShotAsync(folder, "a6_marked_tray_mid", 100);
            await ShotAsync(folder, "a6_marked_tray", 400);
            CloseShelfMenu();
            RunShelfAct(new List<string> { photo, shot }, "zip", null);
            await Task.Delay(1500);
            string zipped = System.IO.Path.Combine(dir, Loc.T("sa.zipname") + ".zip");
            if (System.IO.File.Exists(zipped))
                using (var z = System.IO.Compression.ZipFile.OpenRead(zipped))
                    log.AppendLine($"compactar 2: {string.Join(", ", z.Entries.Select(e => e.FullName))}");
            else log.AppendLine("compactar 2: sem zip");
            await ShotAsync(folder, "a7_zipped", 300);
            RunShelfAct(new List<string> { zip }, "extract", null);
            await Task.Delay(1200);
            log.AppendLine($"extrair: {System.IO.File.Exists(System.IO.Path.Combine(dir, "músicas", "faixa.txt"))}");
            RunShelfAct(new List<string> { notes }, "rename", null);
            await Task.Delay(300);
            await ShotAsync(folder, "a8_renaming", 200);
            TextBox? renBox = null;
            void Find(DependencyObject o)
            {
                if (o is TextBox t) renBox = t;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Find(VisualTreeHelper.GetChild(o, i));
            }
            Find(_shelfCards[notes].card);
            if (renBox != null)
            {
                renBox.Text = "lista.txt";
                renBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(renBox)!, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            }
            else log.AppendLine("renomear: sem caixa de texto");
            await Task.Delay(400);
            log.AppendLine($"renomear: {System.IO.File.Exists(System.IO.Path.Combine(dir, "lista.txt"))} · prateleira atualizada {_shelf.Any(p => p.EndsWith("lista.txt"))}");
            await ShotAsync(folder, "a9_renamed", 300);
            // a long name in the result line: cut with "…", Desfazer still there
            ShowShelfNote("Compactado em Tema cômico de suspense e mistério (Hollywood Edition) versão final.zip", () => { });
            await ShotAsync(folder, "a10_long_note", 300);
            // the keys (called as the hook would, with the mouse on the shelf): Del takes the marked ones off (Desfazer
            // puts them back), Esc leaves the selection and closes the menu; the menu and the selecting hint show them
            _shelfSel.Marked.Add(photo);
            _shelfSel.Marked.Add(shot);
            _shelfSel.Sync();
            int before = _shelf.Count;
            bool ate = ShelfKey(0x2E, true);
            ShelfKey(0x2E, false);
            await Task.Delay(400);
            log.AppendLine($"Del: engolida {ate} · na prateleira {before} → {_shelf.Count} · arquivos ainda no disco {System.IO.File.Exists(photo) && System.IO.File.Exists(shot)}");
            await ShotAsync(folder, "a11_key_del", 200);
            _shelfUndo?.Invoke();
            await Task.Delay(300);
            log.AppendLine($"Desfazer: de volta {_shelf.Count == before} · foto no lugar {_shelf.IndexOf(photo) == 0}");
            HideShelfNote(); // (as clicking Desfazer leaves it)
            _shelfSel.SetMode(true);
            await ShotAsync(folder, "a12_keys_hint", 400);
            ShelfKey(0x1B, true);
            ShelfKey(0x1B, false);
            await Task.Delay(200);
            log.AppendLine($"Esc: saiu da seleção {!_shelfSel.Mode}");
            OpenShelfMenu(photo, _shelfCards[photo].card);
            await ShotAsync(folder, "a13_menu_keys", 400);
            ShelfKey(0x1B, true);
            ShelfKey(0x1B, false);
            await Task.Delay(300);
            log.AppendLine($"Esc: fechou o menu {_shelfMenu == null} · tecla sem uso passa {!ShelfKey(0x42, true)}");
            // F2 with the menu open (by a right click: the mouse is on the menu, not the file) renames the menu's file;
            // the box takes the keyboard, and Esc gives up and gives it back
            string zipNow = _shelf.First(p => p.EndsWith("músicas.zip"));
            OpenShelfMenu(zipNow, _shelfCards[zipNow].card);
            await Task.Delay(300);
            bool f2 = ShelfKey(0x71, true);
            ShelfKey(0x71, false);
            await Task.Delay(400);
            TextBox? box2 = null;
            void Find2(DependencyObject o)
            {
                if (o is TextBox t) box2 = t;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Find2(VisualTreeHelper.GetChild(o, i));
            }
            Find2(_shelfCards[zipNow].card);
            log.AppendLine($"F2 com o menu aberto: engolida {f2} · caixa de renomear {box2 != null} · teclado na caixa {box2?.IsKeyboardFocused} · janela pode receber o teclado {!Native.IsNoActivate(_hwnd)}");
            if (box2 != null)
            {
                box2.Text = "outro-nome.zip";
                box2.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box2)!, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                await Task.Delay(300);
                log.AppendLine($"Esc ao renomear: cancelou {System.IO.File.Exists(zipNow) && !_shelf.Any(p => p.EndsWith("outro-nome.zip"))} · caixa sumiu {box2.Parent == null} · janela voltou a não pegar o teclado {Native.IsNoActivate(_hwnd)}");
            }
            // a file deleted outside (in Explorer): it leaves the shelf on its own
            string listed = _shelf.First(p => p.EndsWith("lista.txt"));
            System.IO.File.Delete(listed);
            await Task.Delay(2000);
            log.AppendLine($"apagado fora: saiu da prateleira {!_shelf.Contains(listed)} · ficaram {_shelf.Count}");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "shelfact.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // only the first files caught by the shelf box (quick); the saved shelf file is left alone
        if (Environment.GetEnvironmentVariable("NOTCHY_SHELFTEST") == "1")
        {
            var files = new[] { "foto-praia.png", "relatório.pdf", "músicas.zip", "notas.txt" }.Select(n =>
            {
                var p = System.IO.Path.Combine(folder, n);
                System.IO.File.WriteAllText(p, "x");
                return p;
            }).ToList();
            _shelf.Clear();
            RenderShelf();
            await Task.Delay(4000); // (the hello wave first)
            _forcedState = IslandState.Expanded;
            UpdateState();
            await Task.Delay(900);
            SelectTab(Tab.Shelf, false);
            await Task.Delay(1200);
            _dragOver = true;
            _dragLast = DateTime.Now.AddSeconds(10);
            _shelfDragPos = new Point(34, -6);
            await ShotAsync(folder, "s1_drag", 600);
            _dragOver = false;
            _shelf.AddRange(files.Take(3));
            ShelfStored(true);
            await ShotAsync(folder, "s2_jump", 150);
            await ShotAsync(folder, "s3_sparks", 150);
            await ShotAsync(folder, "s4_vanish", 250);
            await ShotAsync(folder, "s5_spread", 250);
            await ShotAsync(folder, "s5b_spread", 200);
            await ShotAsync(folder, "s6_done", 900);
            _shelf.Add(files[3]);
            ShelfStored(false);
            await ShotAsync(folder, "s7_next", 120);
            await ShotAsync(folder, "s8_next_done", 600);
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_PASTETEST") == "1")
        {
            await PasteTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }

        // fake a Claude task so the Claude views have content
        _claude.Inject("""{"hook_event_name":"UserPromptSubmit","session_id":"demo","cwd":"C:\\proj\\Notchy","prompt":"Adicionar abas e sons"}""");
        _claude.Inject("""{"hook_event_name":"PreToolUse","session_id":"demo","cwd":"C:\\proj\\Notchy","tool_name":"Read","tool_input":{"file_path":"C:\\proj\\Notchy\\App.xaml"}}""");
        _claude.Inject("""{"hook_event_name":"PreToolUse","session_id":"demo","tool_name":"TodoWrite","tool_input":{"todos":[{"content":"a","status":"completed"},{"content":"b","status":"in_progress"},{"content":"c","status":"pending"},{"content":"d","status":"pending"}]}}""");
        _claude.Inject("""{"hook_event_name":"PreToolUse","session_id":"demo","tool_name":"Edit","tool_input":{"file_path":"C:\\proj\\Notchy\\MainWindow.xaml","old_string":"x","new_string":"<Window x:Class=\"Notchy.MainWindow\"\n        xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n        Title=\"Notchy\">"}}""");
        await Task.Delay(300);

        Task Shot(string name) => ShotAsync(folder, name, (int)Dur(900));

        _forcedState = IslandState.Compact;
        UpdateState();
        await Shot("1_compact");

        _forcedState = IslandState.Expanded;
        foreach (Tab t in Enum.GetValues(typeof(Tab)))
        {
            UpdateState();
            SelectTab(t, true);
            await Shot("2_tab_" + t);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "face.txt"),
                $"{t}: tab={_tab} wave={_headerWave.Visibility} faceColor={_face.Color} state={_state}" + Environment.NewLine);
        }

        // alarm rules: writes alarm.txt with OK / FALHOU per case (made-up alarms, the real clock.json is left alone)
        if (Environment.GetEnvironmentVariable("NOTCHY_ALARMTEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            var mon = new DateTime(2026, 11, 16); // a Monday
            void Case(string name, Alarm a, DateTime[] ticks, int expected)
            {
                var c = new ClockService { DontSave = true };
                c.Alarms.Add(a);
                int fired = 0;
                c.AlarmFired += _ => fired++;
                foreach (var t in ticks) c.Tick(t);
                log.AppendLine($"{(fired == expected ? "OK    " : "FALHOU")} {name}: tocou {fired}x (esperado {expected})");
            }
            Alarm Daily(int h, int m) => new() { Hour = h, Minute = m, Days = 0b1111111, ArmedAt = mon.AddDays(-7) };
            Case("na hora", Daily(7, 30), new[] { mon.AddHours(7.5).AddSeconds(30) }, 1);
            Case("3 min atrasado não toca", Daily(7, 30), new[] { mon.AddHours(7.5).AddMinutes(3) }, 0);
            Case("toca uma vez só", Daily(7, 30), new[] { mon.AddHours(7.5).AddSeconds(5), mon.AddHours(7.5).AddSeconds(40) }, 1);
            Case("23:59 visto à 00:00:30", Daily(23, 59), new[] { mon.AddDays(1).AddSeconds(30) }, 1);
            Case("só segunda, numa terça", new Alarm { Hour = 7, Minute = 30, Days = Alarm.DayBit(DayOfWeek.Monday), ArmedAt = mon.AddDays(-7) }, new[] { mon.AddDays(1).AddHours(7.5) }, 0);
            Case("uma vez, ligado depois da hora", new Alarm { Hour = 7, Minute = 30, Days = 0, ArmedAt = mon.AddHours(7.5).AddMinutes(1) }, new[] { mon.AddHours(7.5).AddMinutes(1.5) }, 0);
            Case("uma vez, desliga depois de tocar", new Alarm { Hour = 7, Minute = 30, Days = 0, ArmedAt = mon }, new[] { mon.AddHours(7.5), mon.AddDays(1).AddHours(7.5) }, 1);
            Case("soneca", new Alarm { Hour = 7, Minute = 30, Days = 0b1111111, ArmedAt = mon, SnoozeUntil = mon.AddHours(7.6) }, new[] { mon.AddHours(7.55), mon.AddHours(7.6).AddSeconds(1) }, 1);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "alarm.txt"), log.ToString());
        }

        // 2.2.9 fixes: header with the update button + waveform, and a long Spotify device name
        if (Environment.GetEnvironmentVariable("NOTCHY_FIXTEST") == "1")
        {
            _updateButton.Visibility = Visibility.Visible;
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Claude, false);
            await Shot("20_header_update");
            _updateButton.Visibility = Visibility.Collapsed;
            await Shot("20_header_noupdate");
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "face.txt"),
                $"fix: music={_media.HasSession && !string.IsNullOrEmpty(_media.Title)} wave={_headerWave.Visibility}" + Environment.NewLine);
            SelectTab(Tab.Music, false);
            QueueButton.Visibility = Visibility.Visible;
            SourceText.Text = "Alto-falante da sala de estar do Pedro (Echo Dot)";
            await Shot("20_music_longdevice");
        }

        // melhorias: clock icon lit by an armed alarm; the volume bar showing over a full-screen game
        if (Environment.GetEnvironmentVariable("NOTCHY_IMPROVETEST") == "1")
        {
            string log = System.IO.Path.Combine(folder, "improve.txt");
            _clock.DontSave = true;
            _clock.Alarms.Add(new Alarm { Hour = 7, Minute = 30, Days = 0b1111111, Name = "Teste" });
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Shot("21_clock_lit");
            System.IO.File.AppendAllText(log, $"clock nav: {NavState(Tab.Clock).motion}" + Environment.NewLine);
            _clock.Alarms.Clear();
            await Shot("21_clock_off");
            System.IO.File.AppendAllText(log, $"clock nav sem alarme: {NavState(Tab.Clock).motion}" + Environment.NewLine);

            // the empty island's eyes pulling the volume bar out
            _forcedState = IslandState.Idle;
            UpdateState();
            await Shot("22_arrive_0_idle");
            _levelTarget = 0.38;
            _forcedState = IslandState.Volume;
            UpdateState();
            await ShotAsync(folder, "22_arrive_1", 90);
            await ShotAsync(folder, "22_arrive_2", 110);
            await ShotAsync(folder, "22_arrive_3", 140);
            await ShotAsync(folder, "22_arrive_4", 600);
            _forcedState = IslandState.Idle;
            UpdateState();
            await ShotAsync(folder, "23_depart_1", 90);
            await ShotAsync(folder, "23_depart_2", 110);
            await ShotAsync(folder, "23_depart_3", 120);
            await ShotAsync(folder, "23_depart_4", 500);
            System.IO.File.AppendAllText(log, $"volta: idle={IdlePanel.Opacity:0.##} barra={VolumePanel.Opacity:0.##}" + Environment.NewLine);

            _forcedState = null;
            Collapse();
            S.GameMode = false; // keep CheckFullscreen from undoing the fake full screen
            _hiddenForFullscreen = true;
            ApplyFullscreenHide();
            await System.Threading.Tasks.Task.Delay(300);
            System.IO.File.AppendAllText(log, $"tela cheia, parado: {Island.Visibility}" + Environment.NewLine);
            _volumeOsdUntil = DateTime.UtcNow.AddSeconds(4);
            UpdateState();
            await ShotAsync(folder, "24_fs_drop_1", 90);
            System.IO.File.AppendAllText(log, $"tela cheia, descendo: y={IslandDrop.Y:0} w={Island.ActualWidth:0}" + Environment.NewLine);
            await ShotAsync(folder, "24_fs_drop_2", 400);
            System.IO.File.AppendAllText(log, $"tela cheia, volume: {_state} {Island.Visibility} y={IslandDrop.Y:0}" + Environment.NewLine);
            _volumeOsdUntil = DateTime.MinValue;
            UpdateState();
            await ShotAsync(folder, "24_fs_rise_1", 130);
            System.IO.File.AppendAllText(log, $"tela cheia, subindo: y={IslandDrop.Y:0} barra={VolumePanel.Opacity:0.##}" + Environment.NewLine);
            // changed again on the way up: turns around and comes back down
            _volumeOsdUntil = DateTime.UtcNow.AddSeconds(1.2);
            UpdateState();
            await ShotAsync(folder, "24_fs_back_1", 400);
            System.IO.File.AppendAllText(log, $"tela cheia, voltou: {_state} y={IslandDrop.Y:0}" + Environment.NewLine);
            _volumeOsdUntil = DateTime.MinValue;
            UpdateState();
            await ShotAsync(folder, "24_fs_gone", 700);
            System.IO.File.AppendAllText(log, $"tela cheia, depois: {_state} {Island.Visibility} y={IslandDrop.Y:0}" + Environment.NewLine);
            _hiddenForFullscreen = false;
            ApplyFullscreenHide();
        }

        // Full screen: every kind of island (Claude, download, focus, timer, ringing, notification) going full screen,
        // the volume bar coming down over it and going back up, then leaving full screen
        if (Environment.GetEnvironmentVariable("NOTCHY_FSTEST") == "1")
        {
            string fsLog = System.IO.Path.Combine(folder, "fullscreen.txt");
            void Log(string step) => System.IO.File.AppendAllText(fsLog,
                $"{step,-22} ilha={Island.Visibility,-7} estado={_state}/{_compactMode} y={IslandDrop.Y:0} " +
                $"claude={ClaudeLight.Visibility}:{ClaudeLight.Opacity:0.##} download={TransferLight.Visibility}:{TransferLight.Opacity:0.##} " +
                $"foco={FocusLight.Visibility}:{FocusLight.Opacity:0.##} bolhaClaude={ClaudePod.Visibility} bolhaDl={DownloadPod.Visibility} pilula={_noticePill.Visibility}" + Environment.NewLine);
            bool claudeWas = S.ClaudeShowInCompact, gameWas = S.GameMode, notifWas = S.NotifyFullscreen;
            S.GameMode = false; // keep CheckFullscreen from undoing the fake full screen
            _forcedState = null;
            _hoverActive = _clickOpened = false;
            var fsPlace = S.Place;
            if (Environment.GetEnvironmentVariable("NOTCHY_TOPALLPLACE") is "Right" or "Left" or "Top")
            {
                S.Place = Environment.GetEnvironmentVariable("NOTCHY_TOPALLPLACE") switch { "Right" => IslandPlace.Right, "Left" => IslandPlace.Left, _ => IslandPlace.Top };
                ApplySettings();
                await Task.Delay(1500);
            }

            async Task Case(string name, Action setup, Action teardown, bool claude = false)
            {
                S.ClaudeShowInCompact = claude;
                setup();
                UpdateState();
                await ShotAsync(folder, $"fs_{name}_0_normal", 1200);
                Log($"{name} normal");
                SetFullscreen(true);
                await ShotAsync(folder, $"fs_{name}_1_tela_cheia", 600);
                Log($"{name} tela cheia");
                ShowVolumeLevel(0.4, false);
                _volumeOsdUntil = DateTime.UtcNow.AddSeconds(1.2);
                UpdateState();
                await ShotAsync(folder, $"fs_{name}_2_descendo", 110);
                Log($"{name} descendo");
                await ShotAsync(folder, $"fs_{name}_3_barra", 400);
                Log($"{name} barra");
                await ShotAsync(folder, $"fs_{name}_4_subindo", 820);
                Log($"{name} subindo");
                await ShotAsync(folder, $"fs_{name}_5_depois", 900);
                Log($"{name} depois");
                SetFullscreen(false);
                await ShotAsync(folder, $"fs_{name}_6_saiu", 900);
                Log($"{name} saiu");
                teardown();
                UpdateState();
                await Task.Delay(900);
            }

            await Case("claude", () => { }, () => { }, claude: true);
#if DEBUG
            await Case("download", () =>
            {
                _transfers.Fake = new TransferInfo(TransferKind.Download, "filme.mp4", 1, 0.42, 420_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70));
                PollTransfers();
            }, () => { _transfers.Fake = null; PollTransfers(); });
#endif
            await Case("foco", () => _focus.Start(), () => _focus.Reset());
            ClockTimer? tm = null;
            await Case("timer", () => tm = _clock.Start(5 * 60, "☕ Café"), () => _clock.Remove(tm!));
            await Case("tocando", () => { tm = _clock.Start(5 * 60, "☕ Café"); OnClockTimerFinished(tm); }, () => { StopRing(); _clock.Remove(tm!); });
            S.NotifyFullscreen = true;
            await Case("notificacao", () => OnNotice(new Notice(999981, "WhatsApp", "", "Carlos", "Já chegou?", DateTime.Now, null, false) { Accent = Color.FromRgb(0x25, 0xD3, 0x66) }), () => { });

            // a timer going off while already in full screen, with the option on and off
            bool ringWas = S.RingFullscreen;
            S.NotifyFullscreen = false;
            foreach (bool on in new[] { true, false })
            {
                S.RingFullscreen = on;
                string n = on ? "alarme_ligado" : "alarme_desligado";
                SetFullscreen(true);
                await Task.Delay(400);
                tm = _clock.Start(5 * 60, "⏰ Acordar");
                OnClockTimerFinished(tm);
                await ShotAsync(folder, $"fs_{n}_1_tocando", 900);
                Log($"{n} tocando");
                _hoverRequested = _hoverActive = true; // the mouse on the card, clicking "Parar"
                StopRing();
                _clock.Remove(tm);
                await ShotAsync(folder, $"fs_{n}_2_parou", 60);
                Log($"{n} parou");
                await ShotAsync(folder, $"fs_{n}_3_depois", 1500);
                Log($"{n} depois");
                _hoverRequested = _hoverActive = false;
                SetFullscreen(false);
                await Task.Delay(600);
            }
            S.RingFullscreen = ringWas;

            // a notification card over the game, with the mouse on it: dismissed, then one that runs out
            S.NotifyFullscreen = true;
            foreach (bool dismiss in new[] { true, false })
            {
                string n = dismiss ? "cartao_dispensado" : "cartao_expirou";
                SetFullscreen(true);
                await Task.Delay(400);
                OnNotice(new Notice(dismiss ? 999971u : 999972u, "WhatsApp", "", "Carlos", "Bora?", DateTime.Now, null, false) { Accent = Color.FromRgb(0x25, 0xD3, 0x66) });
                await ShotAsync(folder, $"fs_{n}_1_cartao", 700);
                Log($"{n} cartao");
                _hoverRequested = _hoverActive = true;
                if (dismiss) DismissNotice();
                else _transientUntil = DateTime.UtcNow; // its time is up (the mouse isn't really on it)
                await ShotAsync(folder, $"fs_{n}_2_fim", 120);
                Log($"{n} fim");
                await ShotAsync(folder, $"fs_{n}_3_depois", 1500);
                Log($"{n} depois");
                _hoverRequested = _hoverActive = false;
                SetFullscreen(false);
                await Task.Delay(600);
            }

            S.ClaudeShowInCompact = claudeWas;
            S.GameMode = gameWas;
            S.NotifyFullscreen = notifWas;
            S.Place = fsPlace;
        }

        NoticeTests:
        // a Telegram notification (Windows keeps nothing of it): the opener gives up, and Telegram comes to the front
        if (Environment.GetEnvironmentVariable("NOTCHY_TELEGRAMOPENTEST") == "1")
        {
            var n = new Notice(0, "Telegram", "Telegram.TelegramDesktop", "Teste", "Oi", DateTime.Now, null, false) { Payload = "" };
            bool handed = await NotificationOpener.OpenAsync(n);
            OpenNoticeApp(n);
            await Task.Delay(3000);
            var (_, pid) = Native.Foreground();
            string front = "?";
            try { front = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "telegram.txt"),
                $"ativador chamado: {handed} (esperado False)\nna frente: {front} (esperado Telegram)\n");
            Application.Current.Shutdown();
            return;
        }
        // the newest Telegram notification opened twice, another chat in between: Telegram goes back to its chat both times
        if (Environment.GetEnvironmentVariable("NOTCHY_TELEGRAMTWICETEST") == "1")
        {
            var log = new System.Text.StringBuilder();
            var n = new Notice(0, "Telegram", "Telegram.TelegramDesktop", "", "", DateTime.Now, null, false);
            n = n with { Payload = NotificationService.PayloadFor(n) };
            string Chat()
            {
                using var p = System.Diagnostics.Process.GetProcessesByName("Telegram").FirstOrDefault();
                return p?.MainWindowTitle.Split('–')[0].Trim().Length > 0 ? $"conversa de {p.MainWindowTitle.Split('–')[0].Trim().Length} letras" : "?";
            }
            log.AppendLine($"tem o código: {!string.IsNullOrEmpty(n.Payload)}");
            foreach (string round in new[] { "1º clique", "2º clique", "3º clique" })
            {
                bool handed = await NotificationOpener.OpenAsync(n);
                await Task.Delay(2500);
                log.AppendLine($"{round}: ativador {handed}, {Chat()}");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("tg://resolve?domain=telegram") { UseShellExecute = true });
                await Task.Delay(2500);
                log.AppendLine($"  outra conversa: {Chat()}");
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "telegram.txt"), log.ToString());
            Application.Current.Shutdown();
            return;
        }
        // the "▾" must settle (quick): texts ending in an emoji, of every length around where the row cuts them; the
        // "…" taking the emoji away made the "▾" blink for ever (the whole app froze)
        if (Environment.GetEnvironmentVariable("NOTCHY_CHEVRONTEST") == "1")
        {
            string clog = System.IO.Path.Combine(folder, "chevron.txt");
            _notices.History.Clear();
            var now = DateTime.Now;
            for (uint i = 0; i < 24; i++)
                _notices.AddLocal(new Notice(100 + i, "Telegram " + i, "", "Pessoa " + i,
                    "Ainda tem esse cupom do dia 1 Sonho de" + new string('a', (int)i * 2) + " 🛒 valsa r$34 com ele e mais coisa pra cortar", now.AddMinutes(-i), null, false));
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(500);
            OpenSubPage(Loc.T("notif.title"), NoticesPage);
            await Task.Delay(1500);
            var page = (FrameworkElement)_subPage.Children[^1];
            var chevrons = new List<Border>();
            void Find(DependencyObject d) { foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) { if (c is Border { Child: TextBlock { Text: "▾" } } b) chevrons.Add(b); Find(c); } }
            Find(page);
            int flips = 0, passes = 0;
            foreach (var b in chevrons) b.IsVisibleChanged += (_, _) => flips++;
            EventHandler lu = (_, _) => passes++;
            page.LayoutUpdated += lu;
            await Task.Delay(1500);
            page.LayoutUpdated -= lu;
            // (the window's other layouts count too: the same 1,5 s with the page closed, to compare)
            int open = passes, flipped = flips;
            CloseSubPage(animate: false);
            passes = 0;
            Island.LayoutUpdated += lu;
            await Task.Delay(1500);
            Island.LayoutUpdated -= lu;
            System.IO.File.WriteAllText(clog, $"▾ trocas em 1,5 s: {flipped} (esperado 0), medições: {open} (sem a página, na janela: {passes}),▾ visíveis {chevrons.Count(b => b.Visibility == Visibility.Visible)} de {chevrons.Count} (esperado todos: todo texto é cortado){Environment.NewLine}");
            await ShotAsync(folder, "chevron", 100);
            Application.Current.Shutdown();
            return;
        }
        // "Desfazer" where the one swiped away was, the list staying where it was scrolled (quick): one cleared down the
        // list, then several one after another fast, undo, the time running out; then inside an opened stack
#if DEBUG
        // a conversation's card, its bubbles (MainWindow.NoticeChatTest.cs)
        if (Environment.GetEnvironmentVariable("NOTCHY_CHATCARDTEST") == "1")
        {
            await ChatCardTestAsync(folder);
            Application.Current.Shutdown();
            return;
        }
#endif
        if (Environment.GetEnvironmentVariable("NOTCHY_UNDOHERETEST") == "1")
        {
            string ulog = System.IO.Path.Combine(folder, "undohere.txt");
            void ULog(string line) => System.IO.File.AppendAllText(ulog, line + Environment.NewLine);
            _notices.History.Clear();
            var now = DateTime.Now;
            var tg = Color.FromRgb(0x2A, 0xAB, 0xEE);
            var wa = Color.FromRgb(0x25, 0xD3, 0x66);
            for (uint i = 0; i < 14; i++) // (oldest first: the history puts the newest on top)
                _notices.AddLocal(new Notice(100 + i, i % 2 == 0 ? "Telegram" : "WhatsApp", "", $"Pessoa {i}", $"mensagem número {i}", now.AddMinutes(-60 + i * 3), null, false) { Accent = i % 2 == 0 ? tg : wa });
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(500);
            OpenSubPage(Loc.T("notif.title"), NoticesPage);
            await Task.Delay(900);
            ScrollViewer Sv() => FindScroller(_subPage)!;
            Sv().ScrollToEnd();
            await Task.Delay(400);
            int Lines() { int k = 0; void Walk(DependencyObject d) { if (d is FrameworkElement { Name: "undoHere", IsVisible: true }) k++; for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i)); } Walk(_subPage); return k; }
            string State() => $"rolagem {Sv().VerticalOffset:0}/{Sv().ScrollableHeight:0}, no histórico {_notices.History.Count}, linhas de desfazer {Lines()}, desfazer no topo {TestFind<TextBlock>(_subPage, t => t.Text == Loc.T("notif.cleared.all") || t.Text == Loc.T("notif.cleared.one") && t.FontSize == 12) != null}";
            ULog($"embaixo: {State()}");
            await ShotAsync(folder, "uh_0_bottom", 10);

            // where it lands: the line must sit between the one above and the one below the cleared one
            FrameworkElement? UndoLine() { FrameworkElement? f = null; void Walk(DependencyObject d) { if (f == null && d is FrameworkElement { Name: "undoHere", IsVisible: true } e) f = e; for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d) && f == null; i++) Walk(VisualTreeHelper.GetChild(d, i)); } Walk(_subPage); return f; }
            double Y(FrameworkElement e) => e.TranslatePoint(new Point(0, 0), _subPage).Y;
            double? TextY(string s) => TestFind<TextBlock>(_subPage, t => ShownText(t) == s) is { } t ? Y(t) : null;
            // the glow of one back with "Desfazer": its own layer behind the line's content
            byte LayerGlow(Border? row) => (row?.Child as Grid)?.Children.OfType<Border>().FirstOrDefault(b => !b.IsHitTestVisible && b.Background is SolidColorBrush)?.Background is SolidColorBrush s ? s.Color.A : (byte)0;
            string Between(string above, string below)
            {
                var line = UndoLine();
                if (line == null) return "nenhuma linha";
                double ly = Y(line);
                double? a = TextY(above), b = TextY(below);
                return $"linha em {ly:0}, “{above}” em {a:0}, “{below}” em {b:0} → no lugar: {a < ly && ly < b}";
            }
            {
                var middle = _notices.History.First(n => n.Body == "mensagem número 6"); // (Telegram: 8 above it, 4 below)
                Sv().ScrollToVerticalOffset(150);
                await Task.Delay(300);
                ClearNotices(new List<Notice> { middle }, Loc.T("notif.cleared.one"), null, here: true);
                await ShotAsync(folder, "uh_m_middle", 500);
                ULog($"uma do meio (número 6): {Between("mensagem número 8", "mensagem número 4")}, rolagem {Sv().VerticalOffset:0}");
                // back with "Desfazer": frame by frame (the line grows into it, it slides in, glows, settles)
                var lineY = UndoLine() is { } l ? Y(l) : double.NaN;
                if (UndoLine() is { } toShow) Sv().ScrollToVerticalOffset(Sv().VerticalOffset + lineY - 120); // (it on screen, for the prints)
                await Task.Delay(300);
                UndoNoticeClear();
                foreach (var (ms, name) in new[] { (60, "uh_r1"), (140, "uh_r2"), (400, "uh_r3"), (1000, "uh_r4") })
                {
                    await ShotAsync(folder, name, ms);
                    var back = TestFind<TextBlock>(_subPage, t => ShownText(t) == "mensagem número 6");
                    Border? row = null;
                    for (DependencyObject? d = back; d != null && row == null; d = VisualTreeHelper.GetParent(d)) if (d is Border { Tag: GlideKey } b) row = b;
                    if (name == "uh_r1" && row != null) row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent }); // (the mouse is where "Desfazer" was)
                    ULog($"  {name}: de volta {row != null}, deslocada {(row?.RenderTransform as TranslateTransform)?.X:0.0} px, opacidade {row?.Opacity:0.00}, " +
                         $"brilho {LayerGlow(row)}, altura {row?.ActualHeight:0}");
                }
                await Task.Delay(400);
                Sv().ScrollToEnd();
                await Task.Delay(300);
            }

            // one, down the list
            var oldest = _notices.History.OrderBy(n => n.Time).First();
            ClearNotices(new List<Notice> { oldest }, Loc.T("notif.cleared.one"), null, here: true);
            await ShotAsync(folder, "uh_1_one", 500);
            ULog($"uma apagada lá embaixo: {State()}");

            // several, one after another, faster than the list redraws
            foreach (var n in _notices.History.OrderBy(n => n.Time).Take(5).ToList())
            {
                ClearNotices(new List<Notice> { n }, Loc.T("notif.cleared.one"), null, here: true);
                await Task.Delay(80);
            }
            await ShotAsync(folder, "uh_2_fast", 500);
            ULog($"mais 5 seguidas, rápido: {State()}");

            // undo the last one, then one more and let its time run out
            TestClick(TestFind<TextBlock>(_subPage, t => t.Text == Loc.T("dl.undo")));
            await ShotAsync(folder, "uh_3_undone", 500);
            ULog($"desfeita a última: {State()}");
            ClearNotices(new List<Notice> { _notices.History.OrderBy(n => n.Time).First() }, Loc.T("notif.cleared.one"), null, here: true);
            await Task.Delay(400);
            ULog($"mais uma: {State()}");
            await ShotAsync(folder, "uh_4_timeout", (int)(NoticeUndoSeconds * 1000) + 600);
            ULog($"depois do tempo: {State()}");

            // inside an opened stack: several of its cards fast
            _notices.History.Clear();
            for (uint i = 0; i < 8; i++)
                _notices.AddLocal(new Notice(200 + i, "Ofertas", "", "NERD OFERTAS", $"oferta {i}", now.AddMinutes(-30 + i), null, false) { Accent = tg });
            _noticeOpenStacks.Add("Ofertas\nNERD OFERTAS");
            RefreshSubPage(NoticesPage);
            await Task.Delay(700);
            int Cards() => Enumerable.Range(0, 8).Count(i => TestFind<TextBlock>(_subPage, t => ShownText(t) == $"oferta {i}") != null);
            ULog($"pilha aberta: {Cards()} cartões");
            ClearNotices(new List<Notice> { _notices.History.First(n => n.Body == "oferta 4") }, Loc.T("notif.cleared.one"), null, here: true);
            await ShotAsync(folder, "uh_5a_stack_middle", 700);
            ULog($"uma do meio da pilha (oferta 4): {Between("oferta 5", "oferta 3")}, {Cards()} cartões");
            UndoNoticeClear();
            {
                await Task.Delay(60);
                Border? back4 = null;
                for (DependencyObject? d = TestFind<TextBlock>(_subPage, t => ShownText(t) == "oferta 4"); d != null && back4 == null; d = VisualTreeHelper.GetParent(d))
                    if (d is Border { CornerRadius.TopLeft: 12 } b) back4 = b;
                back4?.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent }); // (the mouse is where "Desfazer" was)
                await ShotAsync(folder, "uh_5b_stack_back", 400);
                ULog($"de volta na pilha, com o mouse em cima: brilho {LayerGlow(back4)}");
            }
            await Task.Delay(700);
            foreach (var n in _notices.History.Take(3).ToList())
            {
                ClearNotices(new List<Notice> { n }, Loc.T("notif.cleared.one"), null, here: true);
                await Task.Delay(80);
            }
            await ShotAsync(folder, "uh_5_stack", 600);
            ULog($"3 da pilha, rápido: {Cards()} cartões, {State()}, pilha ainda aberta {_noticeOpenStacks.Contains("Ofertas\nNERD OFERTAS")}");
            _noticeOpenStacks.Clear();

            // all cleared and back with "Desfazer": a closed stack of 13 and 10 alone (23: more than any limit) — what glows?
            await Task.Delay((int)(NoticeUndoSeconds * 1000) + 300);
            _notices.History.Clear();
            for (uint i = 0; i < 10; i++)
                _notices.AddLocal(new Notice(300 + i, "WhatsApp", "", $"Contato {i}", $"oi {i}", now.AddMinutes(-90 + i), null, false) { Accent = wa });
            for (uint i = 0; i < 13; i++)
                _notices.AddLocal(new Notice(400 + i, "Ofertas", "", "NERD OFERTAS", $"promo {i}", now.AddMinutes(-50 + i), null, false) { Accent = tg });
            RefreshSubPage(NoticesPage);
            await Task.Delay(600);
            var everything = _notices.History.Where(n => n.App != "x").ToList();
            ClearNotices(everything, Loc.T("notif.cleared.all"), null);
            await Task.Delay(600);
            UndoNoticeClear();
            await ShotAsync(folder, "uh_6_back_all", 450);
            Border? RowOf(string body) { var t = TestFind<TextBlock>(_subPage, x => ShownText(x) == body); for (DependencyObject? d = t; d != null; d = VisualTreeHelper.GetParent(d)) if (d is Border { CornerRadius.TopLeft: 12 } b) return b; return null; }
            byte Glow(Border? b) => (b?.Background as SolidColorBrush)?.Color is { } c && c.B > c.R ? c.A : (byte)0; // (the blue of Telegram's/the green of WhatsApp's)
            byte GreenGlow(Border? b) => LayerGlow(b); // (a line's glow: its own layer)
            var frontRow = RowOf("promo 12");
            var frontFace = frontRow == null ? null : VisualTreeHelper.GetParent(frontRow) as Border;
            var behind = RowOf("promo 11");
            ULog($"tudo de volta: no histórico {_notices.History.Count}; pilha fechada — frente acesa {Glow(frontFace)}, mensagem de trás visível {behind?.Opacity:0.00}; " +
                 $"a mais nova sozinha acesa {GreenGlow(RowOf("oi 9"))}, a mais antiga acesa {GreenGlow(RowOf("oi 0"))}");
            CloseSubPage(animate: false);
            _notices.History.Clear();
            _forcedState = null;
            Collapse();
        }

        // Emojis in colour in Copiados and in a song (quick): made-up items and song, only in memory (the real history comes back untouched)
        if (Environment.GetEnvironmentVariable("NOTCHY_EMOJIMUSICTEST") == "1")
        {
            string elog = System.IO.Path.Combine(folder, "emojimusic.txt");
            void ELog(string line) => System.IO.File.AppendAllText(elog, line + Environment.NewLine);
            var keep = _clip.Items.ToList();
            bool keepSave = _clip.DontSave;
            _clip.DontSave = true;
            _clip.Items.Clear();
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Pizza hoje à noite? 🍕🎉 quem topa", App = "WhatsApp", Time = DateTime.Now.AddMinutes(-1) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "Notas da reunião de terça", App = "Notepad", Time = DateTime.Now.AddMinutes(-3) });
            _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "✅ feito  ❌ falta  ⚠️ revisar " + new string('x', 400) + " 😀", App = "Code", Time = DateTime.Now.AddMinutes(-6) });
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Clip, false);
            await ShotAsync(folder, "em_1_clip", 900);
            if (TestFind<TextBlock>(Island, t => ShownText(t).StartsWith("✅")) is { } longClip)
            {
                string drawn = string.Concat(longClip.Inlines.Select(i => i is System.Windows.Documents.Run r ? r.Text : "[emoji]"));
                ELog($"Copiados, o texto longo desenhado termina em “{drawn[Math.Max(0, drawn.Length - 25)..]}”");
            }
            _clipBox!.Text = "pizza";
            await ShotAsync(folder, "em_2_clip_search", 600);
            ELog($"busca “pizza”: {string.Join(" | ", _clipRows.Select(r => ClipTitle(r.item)[..Math.Min(40, ClipTitle(r.item).Length)]))}");
            _clipBox!.Text = "";
            _clip.Items.Clear();
            _clip.Items.AddRange(keep);
            _clip.DontSave = keepSave;
            RenderClip();

            _media.Fake("Lua de Mel 🌙💛", "Ana Banana 🍌", true);
            await Task.Delay(400);
            SelectTab(Tab.Music, false);
            await ShotAsync(folder, "em_3_music", 900);
            ELog($"título: “{ShownText(TitleText)}”, artista: “{ShownText(ArtistText)}”");
            // a title too long for its line, its emoji at the end: cut with "…", the emoji gone with the rest
            _media.Fake("Fall Asleep While I MOW EVERY LAWN in Roblox 😴", "VitaminSleepy", true);
            await ShotAsync(folder, "em_3b_music_long", 900);
            string Drawn(TextBlock tb) => string.Concat(tb.Inlines.Select(i => i is System.Windows.Documents.Run r ? r.Text : i is System.Windows.Documents.InlineUIContainer ? "[emoji]" : "?"));
            ELog($"título longo desenhado: “{Drawn(TitleText)}” (largura {TitleText.ActualWidth:0} px)");
            ELog($"  espaço {EmojiRoom(TitleText):0.0}, fonte {TitleText.FontSize} {TitleText.FontWeight} {TitleText.FontFamily}, " +
                 $"“Fall Asleep While I…” medido {EmojiTextWidth(TitleText, "Fall Asleep While I", true):0.0}, pelo FormattedText {MeasureText(TitleText, "Fall Asleep While I…"):0.0}, " +
                 $"vaga {System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(TitleText).Width:0.0}, pai {((FrameworkElement)TitleText.Parent).ActualWidth:0.0}");
            SelectTab(Tab.Home, false);
            await ShotAsync(folder, "em_3c_home_long", 900);
            ELog($"início com o título longo: “{Drawn(HomeMusicTitle)}”");
            _media.Fake("Lua de Mel 🌙💛", "Ana Banana 🍌", true);
            await Task.Delay(500);
            SelectTab(Tab.Home, false);
            await ShotAsync(folder, "em_4_home", 900);
            ELog($"início: “{ShownText(HomeMusicTitle)}” / “{ShownText(HomeMusicSub)}”");

            // the chat: an answer with emojis in plain words, bold, a bullet and code (code keeps them as they are), then a correction
            SelectTab(Tab.Chat, false);
            await Task.Delay(500);
            SetChatView(ChatView.Answer);
            _answerLabel.Text = "Pergunta";
            RenderAnswer("Claro! 😀 Aqui vai:\n**Pronto 🎉 resolvido**\n- pizza 🍕 de calabresa\n- `codigo 😀` fica igual", streaming: false);
            await ShotAsync(folder, "em_6_chat", 700);
            int pictures = _answerText.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().Count();
            ELog($"chat: {pictures} emojis coloridos (esperado 3: 😀 🎉 🍕; o do código fica como texto)");
            RenderCorrection("oi tudo bem 😀 vamo", "Oi, tudo bem? 😀 Vamos");
            await ShotAsync(folder, "em_7_correction", 500);
            ELog($"correção: {_answerText.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().Count()} emoji colorido, {_answerText.Inlines.OfType<System.Windows.Documents.Run>().Count(r => r.TextDecorations?.Count > 0)} palavras sublinhadas");
            _forcedState = null;
            Collapse();
            await ShotAsync(folder, "em_5_closed", 1200);
            ELog($"ilha fechada: “{ShownText(CompactText)}”, largura medida {MeasureText(CompactText, ShownText(CompactText)):0} px, desenhada {CompactText.ActualWidth:0} px");
            _media.Fake("", "", false);
        }

        // The bell with the real notifications Windows has now (quick): building, laying out and reaching the screen, with
        // coloured emojis and plain ones
        if (Environment.GetEnvironmentVariable("NOTCHY_BELLTEST") == "1")
        {
            string blog = System.IO.Path.Combine(folder, "bell.txt");
            void BLog(string line) => System.IO.File.AppendAllText(blog, line + Environment.NewLine);
            for (int i = 0; i < 30 && _notices.History.Count == 0; i++) await Task.Delay(300);
            BLog($"{_notices.History.Count} notificações reais: {string.Join(" | ", _notices.History.Take(6).Select(n => $"{n.App}: {n.Title} (foto {n.Avatar != null}, emoji {HasEmoji(n.Title + n.Body)})"))}");
            // each one taken away alone, as a swipe does: does it leave the history?
            foreach (var n in _notices.History.ToList())
            {
                int before = _notices.History.Count;
                _notices.Remove(new List<Notice> { n });
                BLog($"  id {n.Id} {n.App} “{n.Title}” / “{n.Body[..Math.Min(30, n.Body.Length)]}” {n.Time:dd/MM HH:mm}: {before} → {_notices.History.Count}");
                _notices.Restore(new[] { n });
            }
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(1000);

            // the biggest conversation: every one of its messages has a card in its stack; one cleared leaves the screen
            string clearedFile = System.IO.Path.Combine(AppSettings.Folder, "notifications-cleared.json");
            var fileBefore = System.IO.File.Exists(clearedFile) ? System.IO.File.GetLastWriteTimeUtc(clearedFile) : default;
            var chat = _notices.History.GroupBy(n => n.App + "|" + n.Title).OrderByDescending(g => g.Count()).First().ToList();
            int OnScreen(IEnumerable<Notice> which) => which.Count(n => n.Body.Length > 0 && TestFind<TextBlock>(_subPage, t => ShownText(t) == n.Body) != null);
            string stackKey = chat[0].App + "\n" + chat[0].Title;
            _noticeOpenStacks.Add(stackKey); // (open: every message has its card; closed, only the three you see are built)
            OpenSubPage(Loc.T("notif.title"), NoticesPage);
            await Task.Delay(1500); // (the apps further down are built right after)
            BLog($"maior conversa: {chat[0].App} “{chat[0].Title}”, {chat.Count} mensagens; com cartão na tela: {OnScreen(chat)}");
            var gone = chat[^1];
            ClearNotices(new List<Notice> { gone }, Loc.T("notif.cleared.one"), null);
            await Task.Delay(1500);
            BLog($"apagada a das {gone.Time:HH:mm} (“{gone.Body[..Math.Min(30, gone.Body.Length)]}”): ainda na tela {OnScreen(new[] { gone }) > 0}, " +
                 $"no histórico {_notices.History.Contains(gone)}; a conversa agora com cartão: {OnScreen(chat.Where(n => n != gone))} de {chat.Count - 1}");
            _notices.Restore(new[] { gone });
            CloseSubPage(animate: false);
            _noticeOpenStacks.Remove(stackKey);
            var fileAfter = System.IO.File.Exists(clearedFile) ? System.IO.File.GetLastWriteTimeUtc(clearedFile) : default;
            BLog($"arquivo das apagadas mexido pelo teste: {fileAfter != fileBefore}");
            await Task.Delay(700);

            async Task Bell(string label)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                OpenSubPage(Loc.T("notif.title"), NoticesPage);
                double open = clock.Elapsed.TotalMilliseconds;
                Island.UpdateLayout();
                double layout = clock.Elapsed.TotalMilliseconds - open;
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
                BLog($"{label}: abrir {open:0} ms, medir {layout:0} ms, resto até a tela {clock.Elapsed.TotalMilliseconds - open - layout:0} ms");
                await Task.Delay(700);
                CloseSubPage(animate: false);
                await Task.Delay(700);
            }
            for (int i = 0; i < 3; i++) await Bell("coloridos");
            _plainEmojiForTest = true;
            for (int i = 0; i < 3; i++) await Bell("comuns");
            _plainEmojiForTest = false;
            _forcedState = null;
            Collapse();
        }

        // How long the bell takes to open Notificações (quick): ~40 notifications, half with emojis; cold, then warm,
        // with coloured emojis and with plain ones
        // a burst of notifications and the bell clicked very soon after (quick): the long jobs of each opening
        if (Environment.GetEnvironmentVariable("NOTCHY_BELLBURSTTEST") == "1")
        {
            string ulog = System.IO.Path.Combine(folder, "bellburst.txt");
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            uint id = 1;
            void Arrive(int person) => _notices.AddLocal(new Notice(id++, person % 6 == 5 ? "Telegram" : "WhatsApp", "", $"Pessoa {person} 🤓", $"🔥 mensagem {id} 🏷️ com um texto comprido que não cabe na linha da ilha", DateTime.Now, null, false));
            for (int i = 0; i < 60; i++) Arrive(i % 25);
            await Task.Delay(9000); // (ready)
            var clock = new System.Diagnostics.Stopwatch();
            var jobs = new List<(double at, double ms)>();
            double start = 0;
            Dispatcher.Hooks.OperationStarted += (_, _) => start = clock.Elapsed.TotalMilliseconds;
            Dispatcher.Hooks.OperationCompleted += (_, _) =>
            {
                double ms = clock.Elapsed.TotalMilliseconds - start;
                if (clock.IsRunning && ms > 8) jobs.Add((start, ms));
            };
            void Mouse1(RoutedEvent what) => _bell.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = what });
            async Task Case(string name, Func<Task> before)
            {
                var results = new List<string>();
                for (int round = 0; round < 4; round++)
                {
                    await before();
                    jobs.Clear();
                    clock.Restart();
                    Mouse1(UIElement.MouseLeftButtonUpEvent);
                    double click = clock.Elapsed.TotalMilliseconds;
                    await Task.Delay(1800);
                    clock.Stop();
                    results.Add($"clique {click:0}, depois {string.Join(" ", jobs.Where(j => j.at > 0).Select(j => $"{j.ms:0}@{j.at:0}"))}");
                    if (round == 3) await ShotAsync(folder, $"burst_{id}", 10);
                    // all of it there, and in the same order as a page built anew
                    string Shown(NoticesKept k) => string.Join("|", NoticesPageRows(k).SelectMany(r => k.Chats.Where(c => c.Value.parts.Contains(r)).Select(c => c.Key.app + c.Key.title + c.Value.shown.Count + c.Value.shown[0].Id)));
                    string want = string.Join("|", _notices.History.GroupBy(n => n.App).SelectMany(g => g.GroupBy(n => n.Title)).Select(c => c.First().App + c.Key + c.Count() + c.First().Id));
                    if (Shown(_noticesKept!) != want) results.Add("PÁGINA DIFERENTE");
                    CloseSubPage(animate: false);
                    await Task.Delay(5000); // (ready again)
                }
                System.IO.File.AppendAllText(ulog, $"{name}\n    {string.Join("\n    ", results)}\n");
            }
            void Burst(int n) { for (int i = 0; i < n; i++) Arrive((int)(id * 7 % 25)); }
            await Case("8 de uma vez, clique no mesmo instante", () => { Burst(8); return Task.CompletedTask; });
            await Case("20 de uma vez, clique no mesmo instante", () => { Burst(20); return Task.CompletedTask; });
            await Case("8 de uma vez, mouse no sino 150 ms, clique", async () => { Burst(8); _bell.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent }); await Task.Delay(150); });
            await Case("8 de uma vez, clique 1,5 s depois", async () => { Burst(8); await Task.Delay(1500); });
            await Case("sem parar (uma a cada 250 ms por 4 s), clique", async () => { for (int i = 0; i < 16; i++) { Burst(1); await Task.Delay(250); } });
            Application.Current.Shutdown();
            return;
        }
        // a stack of 23 opened with a click (quick): until the screen has it, the first time and again
        if (Environment.GetEnvironmentVariable("NOTCHY_STACKOPENTEST") == "1")
        {
            string slog = System.IO.Path.Combine(folder, "stackopen.txt");
            _notices.History.Clear();
            var now = DateTime.Now;
            for (uint i = 0; i < 9; i++)
                _notices.AddLocal(new Notice(i + 1, "WhatsApp", "", $"Pessoa {i}", $"Uma mensagem comum número {i}", now.AddMinutes(-90 + i), null, false));
            for (uint i = 0; i < 23; i++)
                _notices.AddLocal(new Notice(100 + i, "Ofertas", "", "NERD OFERTAS 🤓 Super Ofertas e Cupons",
                    $"➡️Foto, 🔥 Cupons Magalu 🏷️ R$ 100 OFF em R$ {1000 + i * 37} 🚨 corre que acaba 😱 número {i}", now.AddMinutes(-40 + i), null, false));
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(1200);
            OpenSubPage(Loc.T("notif.title"), NoticesPageForBell);
            await Task.Delay(1500);
            for (int round = 1; round <= 3; round++)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                TestToggleChat("Ofertas", "NERD OFERTAS 🤓 Super Ofertas e Cupons");
                double click = clock.Elapsed.TotalMilliseconds;
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
                System.IO.File.AppendAllText(slog, $"{round}ª vez: clique {click:0} ms, até a tela {clock.Elapsed.TotalMilliseconds:0} ms, aberta {_noticeOpenStacks.Count == 1}\n");
                await Task.Delay(1200);
                if (round == 1) await ShotAsync(folder, "stack_open", 10);
                CloseNoticeStacks();
                await Task.Delay(1200);
            }
            Application.Current.Shutdown();
            return;
        }
        // the bell with 60 notifications (quick): the gaps between frames and the long jobs while the page slides in and right after
        if (Environment.GetEnvironmentVariable("NOTCHY_BELLFRAMESTEST") == "1")
        {
            string flog = System.IO.Path.Combine(folder, "bellframes.txt");
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            var now = DateTime.Now;
            void Fill(int chats)
            {
                _notices.History.Clear();
                for (uint i = 0; i < 60; i++)
                    _notices.History.Add(new Notice(i + 1, i % 6 == 5 ? "Telegram" : "WhatsApp", "", $"Pessoa {i % chats} 🤓",
                        $"🔥 Uma mensagem com emoji número {i} 🏷️ e um texto comprido que não cabe na linha da ilha, para cortar", now.AddMinutes(-i * 3), null, false));
            }
            var clock = new System.Diagnostics.Stopwatch();
            var jobs = new List<(double at, double ms, string what)>();
            double jobStart = 0, lastFrame = 0;
            var gaps = new List<(double at, double ms)>();
            Dispatcher.Hooks.OperationStarted += (_, _) => jobStart = clock.Elapsed.TotalMilliseconds;
            Dispatcher.Hooks.OperationCompleted += (_, e) =>
            {
                double at = clock.Elapsed.TotalMilliseconds;
                if (clock.IsRunning && at - jobStart > 8) jobs.Add((jobStart, at - jobStart, e.Operation.Priority.ToString()));
            };
            CompositionTarget.Rendering += (_, _) =>
            {
                double at = clock.Elapsed.TotalMilliseconds;
                if (clock.IsRunning && at - lastFrame > 12) gaps.Add((lastFrame, at - lastFrame));
                lastFrame = at;
            };
            async Task Open(string name)
            {
                jobs.Clear(); gaps.Clear(); lastFrame = 0;
                clock.Restart();
                _bell.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                double click = clock.Elapsed.TotalMilliseconds;
                await Task.Delay(1500);
                clock.Stop();
                System.IO.File.AppendAllText(flog, $"{name}: clique {click:0} ms; intervalos >12 ms: {string.Join(" ", gaps.Select(g => $"{g.ms:0}@{g.at:0}"))}\n" +
                    $"    tarefas >8 ms: {string.Join(" ", jobs.Select(j => $"{j.ms:0}@{j.at:0}[{j.what}]"))}\n");
            }
            async Task Shut() { CloseSubPage(animate: false); await Task.Delay(900); }
            foreach (int chats in new[] { 40, 4 })
            {
                Fill(chats);
                _noticesKept = null;
                await Task.Delay(1500);
                await Open($"{chats} conversas, 1ª vez");
                await ShotAsync(folder, $"bell_{chats}", 10);
                int rows = _noticesKept!.Chats.Count;
                System.IO.File.AppendAllText(flog, $"    conversas na página {rows} (esperado {_notices.History.GroupBy(n => (n.App, n.Title)).Count()})\n");
                await Shut();
                await Open("    2ª vez");
                await Shut();
                for (uint k = 0; k < 8; k++)
                    _notices.AddLocal(new Notice(900 + k, "WhatsApp", "", $"Pessoa {k % chats} 🤓", $"chegou 🔥 {k}", DateTime.Now, null, false));
                await Task.Delay(1500);
                await Open("    depois de 8 novas");
                await Shut();
                _noticesKept = null;
                _subPage.Children.Clear();
                _notices.AddLocal(new Notice(990, "WhatsApp", "", "Pessoa 0 🤓", "mais uma 🔥", DateTime.Now, null, false));
                clock.Restart(); jobs.Clear();
                await Task.Delay(8000); // (the page gets ready on its own)
                System.IO.File.AppendAllText(flog, $"    preparando, largura {_subPage.ActualWidth:0}, tarefas >8 ms: {string.Join(" ", jobs.Select(j => $"{j.ms:0}"))}\n");
                await Open("    preparada antes do clique");
                await ShotAsync(folder, $"bell_{chats}_pronta", 10);
                System.IO.File.AppendAllText(flog, $"    conversas na página {_noticesKept!.Chats.Count} (esperado {_notices.History.GroupBy(n => (n.App, n.Title)).Count()})\n");
                await Shut();
                // one message at a time, the page closed: what changes put in, then laid out (the two apps and the conversations taking turns on top)
                var each = new List<string>();
                for (uint k = 0; k < 10; k++)
                {
                    _notices.AddLocal(new Notice(2000 + k, k % 5 == 4 ? "Telegram" : "WhatsApp", "", $"Pessoa {(k % 5 == 4 ? 1 : k * 3 % chats)} 🤓", $"uma por vez 🔥 {k}", DateTime.Now, null, false));
                    _noticePrepareTimer!.Stop(); _noticeTrickle.Clear();
                    var one = System.Diagnostics.Stopwatch.StartNew();
                    PatchNoticesPage(_noticesKept!);
                    double patch = one.Elapsed.TotalMilliseconds;
                    LayOutHiddenNotices();
                    each.Add($"{patch:0.0}+{one.Elapsed.TotalMilliseconds - patch:0.0}");
                    await Task.Delay(400);
                }
                System.IO.File.AppendAllText(flog, $"    uma mensagem (atualizar+posicionar ms): {string.Join("  ", each)}\n");
                await Task.Delay(4000);
                for (uint k = 0; k < 3; k++)
                {
                    _notices.AddLocal(new Notice(2100 + k, "WhatsApp", "", $"Pessoa {(k + 1) % chats} 🤓", $"clique logo depois 🔥 {k}", DateTime.Now, null, false));
                    await Open("    clique logo depois de 1 nova");
                    if (k == 2) await ShotAsync(folder, $"cmp_{chats}_atualizada", 10);
                    await Shut();
                    await Task.Delay(1000);
                }
                _noticesKept = null;
                await Open("    (página nova, para comparar)");
                await ShotAsync(folder, $"cmp_{chats}_nova", 10);
                await Shut();
            }
            Application.Current.Shutdown();
            return;
        }
        // the bell's open, timed like perf.log does (until the screen has it): the real page, an empty one, the stacks open
        if (Environment.GetEnvironmentVariable("NOTCHY_BELLPERFTEST") == "1")
        {
            string blog = System.IO.Path.Combine(folder, "bellperf.txt");
            _notices.History.Clear();
            var now = DateTime.Now;
            for (uint i = 0; i < 60; i++)
            {
                bool tg = i % 3 == 0;
                string chat = tg ? (i % 2 == 0 ? "NERD OFERTAS 🤓" : $"Grupo {i % 4}") : $"Pessoa {i % 6}";
                _notices.AddLocal(new Notice(i + 1, tg ? "Telegram" : "WhatsApp", "", chat,
                    tg ? "📷 Foto, Deu bom demais 🚨 Cupom Mercado Livre em Selecionados 🏷️" : $"Uma mensagem comum número {i}, só texto", now.AddMinutes(-i * 3), null, false));
            }
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(1200);
            var parts = new List<string>();
            async Task<double> Bell(Func<FrameworkElement> page)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                double built = 0;
                OpenSubPage(Loc.T("notif.title"), () => { var p = page(); built = sw.Elapsed.TotalMilliseconds; return p; });
                double opened = sw.Elapsed.TotalMilliseconds;
                Island.UpdateLayout();
                double laid = sw.Elapsed.TotalMilliseconds;
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
                double ms = sw.Elapsed.TotalMilliseconds;
                parts.Add($"{built:0}/{opened - built:0}/{laid - opened:0}/{ms - laid:0}");
                await Task.Delay(700);
                CloseSubPage(animate: false);
                await Task.Delay(500);
                return ms;
            }
            async Task Row(string name, Func<FrameworkElement> page, Action? before = null)
            {
                var all = new List<double>();
                parts.Clear();
                for (int i = 0; i < 5; i++) { before?.Invoke(); all.Add(await Bell(page)); }
                System.IO.File.AppendAllText(blog, $"{name}: {string.Join(", ", all.Select(x => x.ToString("0")))} ms  (montar/abrir/layout/tela: {string.Join("  ", parts)})\n");
            }
            await Row("página vazia", () => new Border { Height = 400 });
            await Row("pilhas fechadas", NoticesPage, () => _noticeOpenStacks.Clear());
            await Row("como o sino (a mesma página de novo)", NoticesPageForBell);
            {
                var k = _noticesKept!;
                var sw0 = System.Diagnostics.Stopwatch.StartNew();
                bool ok = PatchNoticesPage(k);
                double patchMs = sw0.Elapsed.TotalMilliseconds;
                sw0.Restart();
                int stamps = AllOf<TextBlock>(k.List).Count(t => t.Tag is NoticeWhenStamp);
                System.IO.File.AppendAllText(blog, $"  (diagnóstico: atualizar {patchMs:0.0} ms → {ok}, mesma página {_noticesKept == k}; horários {stamps} em {sw0.Elapsed.TotalMilliseconds:0.0} ms\n");
            }
            // what each page shows (its pieces and their texts, in order), to compare one brought up to date with a new one
            string Sig(DependencyObject root)
            {
                var sb = new System.Text.StringBuilder();
                void W(DependencyObject d, int depth)
                {
                    foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
                    {
                        if (c is UIElement { Opacity: 0 }) continue; // (unseen: the cards an opened stack built, gathered again)
                        sb.Append(' ', depth).Append(c.GetType().Name);
                        if (c is TextBlock tb) sb.Append(" = ").Append(ShownText(tb));
                        if (c is Border { Tag: GlideKey } b && b.ReadLocalValue(HeightProperty) is double h && !double.IsNaN(h)) sb.Append(" altura ").Append(h);
                        sb.Append('\n');
                        if (c is not TextBlock) W(c, depth + 1);
                    }
                }
                W(root, 0);
                return sb.ToString();
            }
            uint id = 1000;
            async Task Step(string name, Action change)
            {
                var before = _noticesKept?.Page;
                change();
                CloseNoticeStacks(); // (as the bell does)
                parts.Clear();
                double ms = await Bell(NoticesPageForBell);
                var kept = _noticesKept;
                bool patched = kept?.Page == before && before != null;
                string mine = Sig(kept!.Page);
                FrameworkElement page = null!;
                await Bell(() => page = NoticesPage()); // (a new one, shown like the other, only to compare: the kept one stays)
                string whole = Sig(page);
                _noticesKept = kept;
                bool same = mine == whole;
                if (!same)
                {
                    System.IO.File.WriteAllText(System.IO.Path.Combine(folder, $"sig_{id}_atualizada.txt"), mine);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(folder, $"sig_{id}_nova.txt"), whole);
                }
                System.IO.File.AppendAllText(blog, $"{name}: {ms:0} ms ({parts[0]}), atualizada no lugar {patched} (esperado True), igual a uma nova {same} (esperado True)\n");
            }
            Notice New(string app, string chat, string body, int secondsAgo = 0) => new(id++, app, "", chat, body, DateTime.Now.AddSeconds(-secondsAgo), null, false);
            await Step("mensagem nova numa pilha", () => _notices.AddLocal(New("Telegram", "NERD OFERTAS 🤓", "🔥 Mais uma oferta 🏷️")));
            await Step("três novas na mesma pilha", () => { for (int i = 0; i < 3; i++) _notices.AddLocal(New("Telegram", "NERD OFERTAS 🤓", $"oferta {i} 🏷️")); });
            await Step("a da frente da pilha apagada", () => _notices.Remove(new[] { LiveNotices("Telegram").First(n => n.Title == "NERD OFERTAS 🤓") }));
            await Step("uma do meio da pilha apagada", () => _notices.Remove(new[] { LiveNotices("Telegram").Where(n => n.Title == "NERD OFERTAS 🤓").ElementAt(1) }));
            await Step("conversa nova", () => _notices.AddLocal(New("WhatsApp", "Pessoa Nova", "oi, tudo bem?", 45)));
            await Step("app novo", () => _notices.AddLocal(New("Discord", "#geral", "alguém aí?")));
            await Step("linha sozinha vira pilha", () => _notices.AddLocal(New("WhatsApp", "Pessoa Nova", "me responde")));
            await Step("a mais antiga apagada", () => _notices.Remove(new[] { _notices.History.OrderBy(n => n.Time).First() }));
            await Task.Delay(12000); // ("Pessoa Nova"'s first one: "agora" turns into its time)
            await Step("só o horário", () => { });
            await Step("app inteiro apagado", () => _notices.Remove(LiveNotices("Discord")));
            await Step("sem mudança", () => { });
            void Click(UIElement on, RoutedEvent what) => on.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = what });
            await Step("app recolhido", () => Click(_noticesKept!.Groups["Telegram"].head, UIElement.MouseLeftButtonUpEvent));
            await Step("mensagem nova no app recolhido", () => _notices.AddLocal(New("Telegram", "Grupo 1", "oi")));
            await Step("app aberto de novo", () => Click(_noticesKept!.Groups["Telegram"].head, UIElement.MouseLeftButtonUpEvent));
            await Step("pilha aberta, o sino fecha", () =>
            {
                TestToggleChat("Telegram", "NERD OFERTAS 🤓");
            });
            await Step("app silenciado", () => S.NotifyMuted.Add("WhatsApp")); // (never saved: a test)
            await Step("app de volta", () => S.NotifyMuted.Remove("WhatsApp"));
            bool quiet = S.NotifyQuiet;
            await Step("Não perturbe trocado por fora", () => S.NotifyQuiet = !quiet);
            S.NotifyQuiet = quiet;

            // with the page open: cleared, undone, the undo running out; each change put in place, the page then the same as a new one
            async Task Open(string name, Func<Task> change)
            {
                OpenSubPage(Loc.T("notif.title"), NoticesPageForBell);
                await Task.Delay(500);
                var before = _noticesKept?.Page;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await change();
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Input);
                double ms = sw.Elapsed.TotalMilliseconds;
                await Task.Delay(900);
                var kept = _noticesKept!;
                bool inPlace = kept.Page == before && ReferenceEquals(_subPage.Children[^1], kept.Page);
                string mine = Sig(kept.Page);
                RefreshSubPage(NoticesPage); // (a new one on screen, only to compare)
                await Task.Delay(900);
                string whole = Sig(_subPage.Children[^1]);
                _noticesKept = kept;
                CloseSubPage(animate: false);
                await Task.Delay(300);
                bool same = mine == whole;
                if (!same)
                {
                    System.IO.File.WriteAllText(System.IO.Path.Combine(folder, $"sig_{name}_atualizada.txt"), mine);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(folder, $"sig_{name}_nova.txt"), whole);
                }
                System.IO.File.AppendAllText(blog, $"aberta, {name}: {ms:0} ms, no lugar {inPlace} (esperado True), igual a uma nova {same} (esperado True)\n");
            }
            Notice Oldest(string app) => LiveNotices(app).OrderBy(n => n.Time).First();
            await Open("uma apagada (Desfazer no lugar)", async () => { ClearNotices(new List<Notice> { Oldest("WhatsApp") }, Loc.T("notif.cleared.one"), null, here: true); await Task.Yield(); });
            await Open("desfeita", async () => { UndoNoticeClear(); await Task.Yield(); });
            await Open("uma de pilha apagada", async () => { ClearNotices(new List<Notice> { LiveNotices("Telegram").First(n => n.Title == "NERD OFERTAS 🤓") }, Loc.T("notif.cleared.one"), null, here: true); await Task.Yield(); });
            await Open("Desfazer acabou", async () => { EndNoticeUndo(); await Task.Yield(); });
            await Open("app inteiro, deslizando", async () =>
            {
                var g = _noticesKept!.Groups["Telegram"];
                var slide = new List<FrameworkElement> { g.head }.Concat(g.rows.Children.OfType<FrameworkElement>()).ToList();
                ClearNotices(LiveNotices("Telegram"), Loc.F("notif.cleared.app", "Telegram"), slide);
                await Task.Delay((int)(Dur(40) * slide.Count + Dur(200)) + 100);
            });
            await Open("app desfeito", async () => { UndoNoticeClear(); await Task.Yield(); });
            await Open("todas, e desfeito", async () =>
            {
                ClearNotices(LiveNotices(null), Loc.T("notif.cleared.all"), null);
                await Task.Delay(300);
                UndoNoticeClear();
            });
            await Open("mensagem nova numa pilha aberta", async () =>
            {
                TestToggleChat("Telegram", "NERD OFERTAS 🤓");
                await Task.Delay(600);
                _notices.AddLocal(New("Telegram", "NERD OFERTAS 🤓", "chegou com a pilha aberta 🔥"));
            });
            var keys = _notices.History.Select(n => n.App + "\n" + n.Title).Distinct().ToList();
            await Row("pilhas abertas", NoticesPage, () => keys.ForEach(k => _noticeOpenStacks.Add(k)));
            _noticeOpenStacks.Clear();
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_EMOJIPERFTEST") == "1")
        {
            string plog = System.IO.Path.Combine(folder, "emojiperf.txt");
            void PLog(string line) => System.IO.File.AppendAllText(plog, line + Environment.NewLine);
            _notices.History.Clear();
            var now = DateTime.Now;
            string[] apps = { "WhatsApp", "Telegram", "Discord", "Gmail" };
            for (uint i = 0; i < 40; i++)
            {
                bool emoji = i % 2 == 0;
                _notices.AddLocal(new Notice(i + 1, apps[i % 4], "", emoji ? $"NERD OFERTAS 🤓 {i}" : $"Pessoa {i % 7}",
                    emoji ? "📷 Foto, 🚨 Cupom Mercado Livre em Selecionados 🏷️ aproveite 😂🎉" : "Uma mensagem comum, sem nada de especial, só texto", now.AddMinutes(-i * 3), null, false));
            }
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(800);
            // until the first picture can be drawn, and until everything after it is done too (the rows' "▾"s)
            async Task<string> Open()
            {
                Island.UpdateLayout();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                OpenSubPage(Loc.T("notif.title"), NoticesPage);
                var page = (FrameworkElement)_subPage.Children[^1];
                int passes = 0;
                EventHandler lu = (_, _) => passes++;
                page.LayoutUpdated += lu;
                Island.UpdateLayout();
                double frame = sw.Elapsed.TotalMilliseconds;
                int framePasses = passes;
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                double settled = sw.Elapsed.TotalMilliseconds;
                page.LayoutUpdated -= lu;
                int chevrons = 0;
                void Count(DependencyObject d) { foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) { if (c is Border { Child: TextBlock { Text: "▾" } } b && b.Visibility == Visibility.Visible) chevrons++; Count(c); } }
                Count(page);
                CloseSubPage(animate: false);
                Island.UpdateLayout();
                return $"1º quadro {frame:0} ms ({framePasses} passadas), tudo pronto {settled:0} ms ({passes} passadas), ▾ visíveis {chevrons}";
            }
            if (Environment.GetEnvironmentVariable("NOTCHY_EMOJISPLIT") == "1")
            {
                if (Environment.GetEnvironmentVariable("NOTCHY_EMOJIWARM") == "1") await WarmEmojis();
                EmojiColdParts(out double data, out double first);
                PLog($"lista de emojis: {data:0} ms, primeiro emoji desenhado: {first:0} ms");
            }
            PLog($"1ª vez (fria), coloridos: {await Open()}");
            for (int i = 0; i < 3; i++)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var page = NoticesPage();
                double built = clock.Elapsed.TotalMilliseconds;
                page.Measure(new Size(460, 600));
                page.Arrange(new Rect(page.DesiredSize));
                PLog($"  só a página: montar {built:0} ms, medir e posicionar {clock.Elapsed.TotalMilliseconds - built:0} ms");
            }
            for (int i = 0; i < 3; i++) PLog($"coloridos: {await Open()}");
            _plainEmojiForTest = true;
            for (int i = 0; i < 3; i++) PLog($"comuns: {await Open()}");
            _plainEmojiForTest = false;
            OpenSubPage(Loc.T("notif.title"), NoticesPage);
            await ShotAsync(folder, "ep_page", 700);
            CloseSubPage(animate: false);
            _notices.History.Clear();
            _forcedState = null;
            Collapse();
        }

        // Notificações: grouped by app, a group folded and opened, cleared with its X, undone, one cleared, the undo running out
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTIFCLEARTEST") == "1")
        {
            string nlog = System.IO.Path.Combine(folder, "notifclear.txt");
            void NLog(string line) => System.IO.File.AppendAllText(nlog, line + Environment.NewLine);
            _notices.History.Clear();
            var now = DateTime.Now;
            Notice Fake(uint id, string app, string who, string text, int minAgo, Color accent) => new(id, app, "", who, text, now.AddMinutes(-minAgo), null, false) { Accent = accent };
            var wa = Color.FromRgb(0x25, 0xD3, 0x66);
            var dc = Color.FromRgb(0x58, 0x65, 0xF2);
            var gm = Color.FromRgb(0xEA, 0x43, 0x35);
            int yesterday = (int)(now - DateTime.Today.AddDays(-1).AddHours(18).AddMinutes(20)).TotalMinutes; // (its time must say "ontem")
            foreach (var n in new[] { Fake(1, "Gmail", "Fatura de novembro", "Sua fatura está disponível", yesterday, gm), Fake(2, "Discord", "Bruno", "te mandei o link", 43, dc),
                         Fake(3, "WhatsApp", "João 🔥", "Bora amanhã? 😂🎉", 34, wa),Fake(4, "Discord", "#geral", "Lucas: alguém online pra jogar mais tarde? tô montando o time e falta gente pra fechar", 19, dc),
                         Fake(5, "WhatsApp", "NERD OFERTAS 🤓 Super Ofertas e Cupons", "📷 Foto, 🚨 Cupom Mercado Livre em Selecionados 🏷️ aproveite antes que acabe", 12, wa), Fake(7, "WhatsApp", "Carlos", "tá aí?", 6, wa),
                         Fake(8, "WhatsApp", "Carlos", "e acabou o coisa não é", 3, wa), Fake(6, "WhatsApp", "Carlos", "Já chegou no trabalho?", 1, wa) }.Prepend(
                         // (more than the three a closed stack builds: the rest come when it opens; older, so added first)
                         Fake(11, "WhatsApp", "Carlos", "me liga depois", 38, wa)).Prepend(Fake(10, "WhatsApp", "Carlos", "tudo bem?", 39, wa)).Prepend(Fake(9, "WhatsApp", "Carlos", "oi", 40, wa)))
                _notices.AddLocal(n);
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(500);
            OpenSubPage(Loc.T("notif.title"), NoticesPage);
            await ShotAsync(folder, "nc_1_page", 600);
            var (plainMs, emojiMs) = EmojiCost();
            NLog($"200 linhas: texto comum {plainMs:0.0} ms, com emojis coloridos {emojiMs:0.0} ms");

            // Carlos's: one card, opened and closed again
            TestToggleChat("WhatsApp", "Carlos");
            await ShotAsync(folder, "nc_s1_opening", 150);
            await ShotAsync(folder, "nc_s2_open", 400);
            NLog($"conversa aberta: {_noticeOpenStacks.Count == 1}, balões do Carlos na tela: {new[] { "oi", "tudo bem?", "me liga depois", "tá aí?", "e acabou o coisa não é", "Já chegou no trabalho?" }.Count(b => TestFind<TextBlock>(_subPage, t => ShownText(t) == b) != null)} de 5 (a mais antiga, no Ver mais)");
            var sv = TestFind<ScrollViewer>(_subPage, _ => true);
            NLog($"rolagem: {(sv == null ? "nenhuma" : $"pode rolar {sv.ScrollableHeight:0} px, visível {sv.ViewportHeight:0} de {sv.ExtentHeight:0}")}");
            TestToggleChat("WhatsApp", "Carlos");
            await ShotAsync(folder, "nc_s3_closing", 150);
            await ShotAsync(folder, "nc_s4_closed", 400);
            await ShotAsync(folder, "nc_s5_settled", 400); // (must be just like before it was opened: nc_1_page)
            NLog($"pilha fechada: {_noticeOpenStacks.Count == 0}");

            TestClick(TestFind<TextBlock>(Island, t => t.Text == "Discord"));
            await ShotAsync(folder, "nc_2_folding", 120);
            await ShotAsync(folder, "nc_3_folded", 400);
            NLog($"recolhido: {_noticeFolded.Contains("Discord")}");
            TestClick(TestFind<TextBlock>(Island, t => t.Text == "Discord"));
            await ShotAsync(folder, "nc_4_opened", 500);
            NLog($"aberto de novo: {!_noticeFolded.Contains("Discord")}");

            // the cut text of #geral: its own "▾" opens it (the rest of the row would open the app)
            var geral = TestFind<TextBlock>(Island, t => ShownText(t) == "#geral");
            var moreBtn = geral == null ? null : TestFind<Border>(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(geral))!, b => b.ToolTip as string == Loc.T("notif.more"));
            NLog($"setinha no #geral: {moreBtn != null}");
            // (the row hears it the way the real mouse goes: MouseUp bubbles, each element turns it into its MouseLeftButtonUp)
            void ClickMore() => moreBtn?.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
            moreBtn?.BringIntoView();
            ClickMore();
            await ShotAsync(folder, "nc_4b_more", 500);
            NLog($"texto aberto: {_noticeOpenRows.Any(r => r.Title == "#geral")}");
            ClickMore();
            await ShotAsync(folder, "nc_4c_less", 500);
            NLog($"texto fechado: {!_noticeOpenRows.Any(r => r.Title == "#geral")}");
            // pulled down / up: what the drag calls once it's gone far enough (the drag itself needs the real mouse)
            Func<bool, bool>? pullRow = null;
            for (DependencyObject? d = geral; d != null && pullRow == null; d = VisualTreeHelper.GetParent(d))
                if (d is Border b) pullRow = RowPull(b);
            // one drag, held: down past the mark (opens), back up (closes), down again (opens), as the drag would go
            bool GeralOpen() => _noticeOpenRows.Any(r => r.Title == "#geral");
            var rowLive = new LivePull(pullRow!);
            TestFind<ScrollViewer>(_subPage, _ => true)?.ScrollToEnd(); // (#geral on screen, for the prints)
            await Task.Delay(300);
            rowLive.Update(10);
            NLog($"arrasto 10 px: aberto {GeralOpen()} (ainda não)");
            rowLive.Update(30);
            NLog($"arrasto 30 px: aberto {GeralOpen()}");
            await ShotAsync(folder, "nc_4d_pull_opening", 120);
            await ShotAsync(folder, "nc_4e_pull_open", 400);
            rowLive.Update(5);
            NLog($"de volta a 5 px: aberto {GeralOpen()}");
            await ShotAsync(folder, "nc_4f_pull_closing", 120);
            rowLive.Update(30);
            NLog($"no meio de fechar, desce de novo: aberto {GeralOpen()}");
            await ShotAsync(folder, "nc_4g_pull_reopening", 120);
            await ShotAsync(folder, "nc_4h_pull_reopened", 450);
            rowLive.Reset();
            rowLive.Update(-30);
            NLog($"outro arrasto, para cima: aberto {GeralOpen()}");
            await Task.Delay(450);

            // the swipe's spring, on #geral's row: heavier further out; past the mark (90 px of mouse) a jump ahead; back under, back
            Border? geralRow = null;
            for (DependencyObject? d = geral; d != null && geralRow == null; d = VisualTreeHelper.GetParent(d))
                if (d is Border b && RowPull(b) != null) geralRow = b;
            double drawn = 0;
            var swipeMove = new TranslateTransform();
            geralRow!.RenderTransform = swipeMove;
            var spring = new SwipeSpring(x => { drawn = x; swipeMove.X = x; SwipeEdgeFade(geralRow, x); }, () => S.SpeedFactor);
            spring.Move(60);
            NLog($"mola: mouse 60 px, desenhada {drawn:0.0} (menos que 60)");
            spring.Move(100);
            await ShotAsync(folder, "nc_4i_swipe_kick", 60);
            await Task.Delay(400);
            NLog($"mola: mouse 100 px, desenhada {drawn:0.0} (borracha {SwipeSpring.Rubber(100):0.0} + pulinho 16)");
            await ShotAsync(folder, "nc_4j_swipe_armed", 10);
            spring.Move(85);
            await Task.Delay(400);
            NLog($"mola: de volta a 85 px, desenhada {drawn:0.0} (ainda armada)");
            spring.Move(70);
            await Task.Delay(400);
            NLog($"mola: 70 px, desenhada {drawn:0.0} (borracha {SwipeSpring.Rubber(70):0.0}, sem pulinho)");
            spring.Move(-100); // (the other way: the fade on its left side)
            await ShotAsync(folder, "nc_4k_swipe_left", 450);
            spring.Stop();
            swipeMove.X = 0;
            SwipeEdgeFade(geralRow, 0);
            NLog($"máscara depois de voltar: {(geralRow.OpacityMask == null ? "nenhuma" : "ficou")}");

            TestClick(TestFind<Border>(Island, b => b.ToolTip as string == Loc.F("notif.clear.app", "WhatsApp")));
            await ShotAsync(folder, "nc_5_clearing", 110);
            await ShotAsync(folder, "nc_6_cleared", 500);
            NLog($"WhatsApp limpo: restam {_notices.History.Count} ({string.Join(", ", _notices.History.Select(n => n.App))}), desfazer na tela: {_noticeCleared != null}");
            TestClick(TestFind<TextBlock>(Island, t => t.Text == Loc.T("dl.undo")));
            await ShotAsync(folder, "nc_7_undone", 500);
            NLog($"desfeito: {_notices.History.Count} ({string.Join(", ", _notices.History.Select(n => n.Title))})");

            ClearNotices(new List<Notice> { _notices.History.First(n => n.Title == "Bruno") }, Loc.T("notif.cleared.one"), null);
            await ShotAsync(folder, "nc_8_one", 400);
            NLog($"uma limpa: {_notices.History.Count}");
            await ShotAsync(folder, "nc_9_undo_gone", (int)(NoticeUndoSeconds * 1000) + 300);
            NLog($"depois do tempo: desfazer na tela {_noticeCleared != null}, restam {_notices.History.Count}");

            // closing with the page open: it goes up into the island; back soon, the same page; later, the tab
            _forcedState = null;
            _hoverActive = _clickOpened = false;
            UpdateState();
            await ShotAsync(folder, "nc_c1_closing", 45);
            await ShotAsync(folder, "nc_c2_closing", 80);
            await ShotAsync(folder, "nc_c3_closed", 500);
            NLog($"fechou: estado {_state}, página guardada {_subOpen}");
            _forcedState = IslandState.Expanded;
            UpdateState();
            await ShotAsync(folder, "nc_c4_back_soon", 600);
            NLog($"voltou logo: página {(_subOpen ? _subTitle.Text : "nenhuma")}, painel {ExpandedPanel.Opacity:0.##}");
            _forcedState = null;
            UpdateState();
            await Task.Delay((int)(SubReturnSeconds * 1000) + 400);
            _forcedState = IslandState.Expanded;
            UpdateState();
            await ShotAsync(folder, "nc_c5_back_later", 600);
            NLog($"voltou depois: página {(_subOpen ? _subTitle.Text : "nenhuma")}, aba {_tab}");
            OpenSubPage(Loc.T("notif.title"), NoticesPage);

            // an icon with a wide see-through margin: only the drawn part is shown
            var px = new byte[64 * 64 * 4];
            for (int y = 16; y < 48; y++) for (int x = 16; x < 48; x++) { int i = (y * 64 + x) * 4; px[i + 2] = 255; px[i + 3] = 255; }
            var padded = System.Windows.Media.Imaging.BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, px, 64 * 4);
            NLog($"area desenhada: {DesktopAppIcon.DrawnArea(padded)} (esperado 0,25;0,25;0,5;0,5)");

            CloseSubPage(animate: false);
            _notices.History.Clear();
            _forcedState = null;
            Collapse();

            // the notification that comes down on the island, with more text than fits: pulled down, it shows all of it; up, one line again
            await Task.Delay(800);
            _noticeQueue.Enqueue(new Notice(90, "WhatsApp", "", "Carlos 🎉", "Mandei as fotos do almoço de domingo 📸🍝, quem quiser baixar antes que o link expire é só abrir hoje ainda, depois some 😅", DateTime.Now, null, false) { Accent = wa });
            ShowNextNotice();
            await ShotAsync(folder, "nc_p1_card", 900);
            var (pullTitle, pullBody) = _noticeInPill ? (_pillTitle, _pillText) : (_noticeTitle, _noticeBody);
            var cardLive = new LivePull(down => PullNotice(down, pullTitle, pullBody));
            cardLive.Update(30);
            NLog($"cartão a 30 px: aberto {_noticeCardOpen} (pílula {_noticeInPill})");
            await ShotAsync(folder, "nc_p2_opening", 120);
            await ShotAsync(folder, "nc_p3_open", 400);
            cardLive.Update(5);
            await ShotAsync(folder, "nc_p4_fading", 60);
            NLog($"cartão de volta a 5 px: fechando {_noticeClosing}");
            await ShotAsync(folder, "nc_p5_closing", 150);
            await ShotAsync(folder, "nc_p6_closed", 400);
            NLog($"cartão fechado: aberto {_noticeCardOpen}");
            cardLive.Update(30);
            await ShotAsync(folder, "nc_p7_reopened", 450);
            cardLive.Update(5);
            await Task.Delay(40);
            cardLive.Update(30); // (back down while its lines were still fading: it stays open)
            await ShotAsync(folder, "nc_p8_kept", 400);
            NLog($"desceu de novo no meio do fade: aberto {_noticeCardOpen}, fechando {_noticeClosing}");
            DismissNotice();
        }
        if (noticeTests)
        {
            Application.Current.Shutdown();
            return;
        }

        // Music paused and played again quickly while Claude works (bubble at the side): nothing may stay over the song's text.
        // A made-up song with made-up lyrics: sung lines and instrumental stretches (the island's own eyes) every 1.5 s.
        if (Environment.GetEnvironmentVariable("NOTCHY_MUSICPAUSETEST") == "1")
        {
            string plog = System.IO.Path.Combine(folder, "musicpause.txt");
            void PLog(string line) => System.IO.File.AppendAllText(plog, line + Environment.NewLine);
            PLog("início");
            bool claudeWas = S.ClaudeShowInCompact, podWas = S.ClaudePod;
            S.ClaudeShowInCompact = true;
            S.ClaudePod = true;
            _forcedState = null;
            _hoverActive = _clickOpened = false;
            _claude.Inject("""{"hook_event_name":"PreToolUse","session_id":"demo","tool_name":"Edit","tool_input":{"file_path":"a.cs"}}""");
            PLog("claude ok");
            _media.Fake("Waking up", "Teste", true);
            PLog("música falsa ok");
            await Task.Delay(700);
            var fakeLines = new List<LyricLine>();
            for (int i = 0; i < 200; i++) fakeLines.Add(new LyricLine(TimeSpan.FromSeconds(i * 1.5), i % 2 == 0 ? "Waking up to you never felt so real" : ""));
            _lyricsCts?.Cancel();
            _lines = fakeLines;
            _lineIdx = int.MinValue;
            _titleUntil = DateTime.UtcNow;
            PLog("letra ok");
            await ShotAsync(folder, "pp_0_playing", 2500);
            PLog("print ok");

            string Look() => $"pos={_media.Position.TotalSeconds:0.0}s linha={_lineIdx} letra={(_lines == null ? "nula" : _lines.Count.ToString())} tocando={_media.IsPlaying} estado={_state}/{_compactMode} carinha={(_compactFaceOn ? "ligada" : "desligada")}:{_compactFace.Opacity:0.##} instrumental={_compactInstrumental} bloqueada={_islandFaceBlocked} " +
                             $"texto=\"{CompactText.Text}\" claudePanel={ClaudePanel.Opacity:0.##} bolha={ClaudePod.Visibility}:{ClaudePod.Opacity:0.##} transformando={_podMorphing}";
            PLog("tocando: " + Look());
            int bugs = 0;
            async Task Watch(string name, int ms)
            {
                // the bug: the island's eyes on screen while a sung line (or the title) is shown
                for (int t = 0; t < ms; t += 50)
                {
                    await Task.Delay(50);
                    bool shown = _compactFace.IsVisible && _compactFace.Opacity > 0.15 && ShownText(CompactText).Length > 0 && CompactText.IsVisible && CompactPanel.Opacity > 0.15 && _state == IslandState.Compact;
                    if (shown)
                    {
                        bugs++;
                        PLog($"  BUG {name} +{t}ms: " + Look());
                        await Shot($"pp_bug_{name}_{t}");
                    }
                }
            }
            foreach (int ms in new[] { 60, 120, 200, 350, 500, 800, 1200, 2000 })
            {
                _media.Fake("Waking up", "Teste", false);
                await Watch($"pausa{ms}", ms);
                PLog($"  fim da pausa {ms} ms: " + Look());
                _media.Fake("Waking up", "Teste", true);
                if (ms is 60 or 350 or 1200)
                {
                    int waited = 0;
                    foreach (int at in new[] { 80, 200, 350, 550, 800, 1200, 2000 })
                    {
                        await ShotAsync(folder, $"pp_f_{ms}_{at}", at - waited);
                        waited = at;
                        PLog($"    +{at} ms: " + Look());
                    }
                }
                await Watch($"volta{ms}", 3000);
                PLog($"pausa {ms} ms: " + Look());
            }
            for (int k = 0; k < 6; k++) // several quick ones in a row
            {
                _media.Fake("Waking up", "Teste", k % 2 == 1);
                await Watch($"seguidas{k}", 90);
            }
            _media.Fake("Waking up", "Teste", true);
            await Watch("seguidas_fim", 3000);
            PLog($"seguidas: " + Look());
            PLog($"total de quadros com o bug: {bugs}");

            // the same with the focus' bubble and the download's bubble (same move, same undo)
            async Task Other(string name, Action start, Action stop)
            {
                start();
                await Task.Delay(2500);
                PLog($"{name} tocando: estado={_state}/{_compactMode} bolhaFoco={ClaudePod.Visibility}:{ClaudePod.Opacity:0.##} bolhaDl={DownloadPod.Visibility}:{DownloadPod.Opacity:0.##}");
                foreach (int ms in new[] { 60, 350 })
                {
                    _media.Fake("Waking up", "Teste", false);
                    await Task.Delay(ms);
                    _media.Fake("Waking up", "Teste", true);
                    int waited = 0;
                    foreach (int at in new[] { 120, 350, 800 })
                    {
                        await ShotAsync(folder, $"pp_{name}_{ms}_{at}", at - waited);
                        waited = at;
                    }
                    await Task.Delay(1500);
                    PLog($"{name} pausa {ms} ms: estado={_state}/{_compactMode} bolhaFoco={ClaudePod.Visibility}:{ClaudePod.Opacity:0.##} x={PodX.X:0} bolhaDl={DownloadPod.Visibility}:{DownloadPod.Opacity:0.##} x={DlPodX.X:0} transformando={_podMorphing}/{_dlPodMorphing}");
                }
                stop();
                await Task.Delay(1500);
            }
            S.ClaudeShowInCompact = false;
            await Task.Delay(1500);
            await Other("foco", () => _focus.Start(), () => _focus.Reset());
#if DEBUG
            bool progWas = S.TransferProgress;
            S.TransferProgress = true;
            await Other("download", () =>
            {
                _transfers.Fake = new TransferInfo(TransferKind.Download, "filme.mp4", 1, 0.42, 420_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70));
                PollTransfers();
            }, () => { _transfers.Fake = null; PollTransfers(); });
            S.TransferProgress = progWas;
#endif
            S.ClaudeShowInCompact = claudeWas;
            S.ClaudePod = podWas;
        }

        // Agendas conectadas: the iCal reader against a sample with every case, then that calendar on the island
        if (Environment.GetEnvironmentVariable("NOTCHY_ICSTEST") == "1")
        {
            string ilog = System.IO.Path.Combine(folder, "ics.txt");
            int fails = 0;
            void Check(string what, bool ok, string got)
            {
                if (!ok) fails++;
                System.IO.File.AppendAllText(ilog, $"{(ok ? "ok  " : "ERRO")} {what}: {got}" + Environment.NewLine);
            }
            var ics = string.Join("\r\n", new[]
            {
                "BEGIN:VCALENDAR", "VERSION:2.0", "X-WR-CALNAME:Trabalho",
                "BEGIN:VTIMEZONE", "TZID:America/Sao_Paulo", "END:VTIMEZONE",
                // timed, in São Paulo
                "BEGIN:VEVENT", "UID:a1", "SUMMARY:Reunião\\, sala 3", "DTSTART;TZID=America/Sao_Paulo:20261117T140000", "DTEND;TZID=America/Sao_Paulo:20261117T150000",
                "BEGIN:VALARM", "TRIGGER:-PT10M", "DESCRIPTION:alarme", "END:VALARM", "END:VEVENT",
                // UTC
                "BEGIN:VEVENT", "UID:a2", "SUMMARY:Ligação com Lisboa", "DTSTART:20261118T120000Z", "DTEND:20261118T123000Z", "END:VEVENT",
                // all-day over three days
                "BEGIN:VEVENT", "UID:a3", "SUMMARY:Férias", "DTSTART;VALUE=DATE:20261123", "DTEND;VALUE=DATE:20261126", "END:VEVENT",
                // weekly on Monday and Wednesday, 4 times
                "BEGIN:VEVENT", "UID:a4", "SUMMARY:Inglês", "DTSTART;TZID=America/Sao_Paulo:20261116T190000", "RRULE:FREQ=WEEKLY;BYDAY=MO,WE;COUNT=4", "END:VEVENT",
                // every 2 days until the 22nd, except the 20th; the 18th moved to 10:00
                "BEGIN:VEVENT", "UID:a5", "SUMMARY:Remédio", "DTSTART;TZID=America/Sao_Paulo:20261116T080000", "RRULE:FREQ=DAILY;INTERVAL=2;UNTIL=20261122T235959Z",
                "EXDATE;TZID=America/Sao_Paulo:20261120T080000", "END:VEVENT",
                "BEGIN:VEVENT", "UID:a5", "SUMMARY:Remédio (mais tarde)", "RECURRENCE-ID;TZID=America/Sao_Paulo:20261118T080000",
                "DTSTART;TZID=America/Sao_Paulo:20261118T100000", "END:VEVENT",
                // the 2nd Tuesday of each month
                "BEGIN:VEVENT", "UID:a6", "SUMMARY:Condomínio", "DTSTART;VALUE=DATE:20261110", "RRULE:FREQ=MONTHLY;BYDAY=2TU", "END:VEVENT",
                // every year, and a cancelled one
                "BEGIN:VEVENT", "UID:a7", "SUMMARY:Aniversário da Ana", "DTSTART;VALUE=DATE:20101125", "RRULE:FREQ=YEARLY", "END:VEVENT",
                "BEGIN:VEVENT", "UID:a8", "STATUS:CANCELLED", "SUMMARY:Cancelado", "DTSTART:20261119T150000Z", "END:VEVENT",
                // a folded long line
                "BEGIN:VEVENT", "UID:a9", "SUMMARY:Um nome muito compri", " do que foi dobrado", "DTSTART;VALUE=DATE:20261127", "END:VEVENT",
                "END:VCALENDAR"
            });
            var (name, evs) = IcsCalendar.Parse(ics, new DateTime(2026, 11, 1), new DateTime(2027, 2, 28));
            string Days(string n) => string.Join(" ", evs.Where(e => e.Name == n).Select(e => e.Date.ToString("dd/MM") + (e.HasTime ? $" {e.Hour:00}:{e.Minute:00}" : "")));
            Check("nome da agenda", name == "Trabalho", name ?? "nulo");
            Check("com fuso (14:00 em São Paulo)", Days("Reunião, sala 3") == $"17/11 {new DateTime(2026, 11, 17, 17, 0, 0, DateTimeKind.Utc).ToLocalTime():HH:mm}", Days("Reunião, sala 3"));
            Check("UTC", Days("Ligação com Lisboa") == $"18/11 {new DateTime(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc).ToLocalTime():HH:mm}", Days("Ligação com Lisboa"));
            Check("vários dias", Days("Férias") == "23/11 24/11 25/11", Days("Férias"));
            Check("semanal seg/qua 4x", Days("Inglês").Split(' ').Where((_, i) => i % 2 == 0).SequenceEqual(new[] { "16/11", "18/11", "23/11", "25/11" }), Days("Inglês"));
            Check("a cada 2 dias até 22, sem o 20, o 18 movido", Days("Remédio").Replace(" 08:00", "") == "16/11 22/11" && Days("Remédio (mais tarde)") == "18/11 10:00", Days("Remédio") + " | " + Days("Remédio (mais tarde)"));
            Check("2ª terça do mês", Days("Condomínio").StartsWith("10/11 08/12 12/01 09/02"), Days("Condomínio"));
            Check("todo ano", Days("Aniversário da Ana") == "25/11", Days("Aniversário da Ana"));
            Check("cancelado fica de fora", Days("Cancelado") == "", Days("Cancelado"));
            Check("linha dobrada", Days("Um nome muito comprido que foi dobrado") == "27/11", string.Join(" / ", evs.Select(e => e.Name).Distinct()));
            Check("evento ignora o alarme", evs.Count(e => e.Name == "alarme") == 0, "");
            System.IO.File.AppendAllText(ilog, $"falhas: {fails}" + Environment.NewLine);

            // the real way, through the internet: a public Google calendar (Brazil's holidays), then a broken link
            _calendar.DontSave = true;
            string? err = await _calendar.AddExternalAsync("https://calendar.google.com/calendar/ical/pt-br.brazilian%23holiday%40group.v.calendar.google.com/public/basic.ics", "google");
            var real = _calendar.Externals.LastOrDefault();
            System.IO.File.AppendAllText(ilog, $"internet: erro={err ?? "nenhum"} nome={real?.Name} eventos={real?.Events.Count} primeiro={real?.Events.FirstOrDefault()?.Name} {real?.Events.FirstOrDefault()?.Date:dd/MM/yyyy}" + Environment.NewLine);
            if (real != null) _calendar.RemoveExternal(real);
            string? bad = await _calendar.AddExternalAsync("https://calendar.google.com/calendar/ical/nao-existe-123/public/basic.ics", "google");
            System.IO.File.AppendAllText(ilog, $"link quebrado: {bad}" + Environment.NewLine);
            string? notLink = await _calendar.AddExternalAsync("isso não é um link", "google");
            System.IO.File.AppendAllText(ilog, $"não é link: {notLink}" + Environment.NewLine);

            // that calendar, as if connected (not saved), on the island and in the settings
            _calendar.DontSave = true;
            var ext = new ExternalCalendar { Name = "Trabalho", Url = "https://example.com/basic.ics", Provider = "google", Color = CalendarService.ExternalColors[0], LastSync = DateTime.Now.AddMinutes(-4) };
            var shift = DateTime.Today - new DateTime(2026, 11, 17); // (the sample's days moved to around today)
            foreach (var e in evs) { e.Date = e.Date + shift; e.Source = ext; }
            ext.Events = evs;
            _calendar.Externals.Add(ext);
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(500);
            OpenCalendar(DateTime.Today);
            await ShotAsync(folder, "ics_1_island", 900);
            CloseSubPage(animate: false);
            _forcedState = null;
            Collapse();
        }

        // Copiados: real copies through the clipboard (the saved history is left alone), the glow, the tab
        if (Environment.GetEnvironmentVariable("NOTCHY_CLIPTEST") == "1")
        {
            string clog = System.IO.Path.Combine(folder, "clip.txt");
            int cfails = 0;
            void CCheck(string what, bool ok, string got)
            {
                if (!ok) cfails++;
                System.IO.File.AppendAllText(clog, $"{(ok ? "ok  " : "ERRO")} {what}: {got}" + Environment.NewLine);
            }
            var saved = _clip.Items.ToList();
            _clip.DontSave = true;
            _clip.Items.Clear();
            bool wasPaused = S.ClipPaused;
            S.ClipPaused = false;
            _forcedState = IslandState.Idle;
            UpdateState();
            await Task.Delay(800);

            async Task Copy(Action set) { set(); await Task.Delay(500); }
            ClipItem? Top() => _clip.Items.FirstOrDefault();

            await Copy(() => System.Windows.Clipboard.SetText("Reunião remarcada para quinta às 14h, sala 3. Leva o relatório impresso."));
            CCheck("texto", Top()?.Kind == ClipKind.Text && Top()!.Text.StartsWith("Reunião"), $"{Top()?.Kind} {Top()?.App}");
            await Copy(() => System.Windows.Clipboard.SetText("https://github.com/notchy/notchy"));
            CCheck("link", Top()?.Kind == ClipKind.Link, $"{Top()?.Kind}");
            System.Windows.Clipboard.SetText("#E8825F");
            await ShotAsync(folder, "clip_0_glow", 140);
            await Task.Delay(400);
            CCheck("cor", Top()?.Kind == ClipKind.Color, $"{Top()?.Kind}");
            int before = _clip.Items.Count;
            await Copy(() =>
            {
                var d = new DataObject(DataFormats.UnicodeText, "senha-secreta-123");
                d.SetData("ExcludeClipboardContentFromMonitorProcessing", new System.IO.MemoryStream(new byte[] { 1, 0, 0, 0 }));
                System.Windows.Clipboard.SetDataObject(d, true);
            });
            CCheck("senha marcada fica de fora", _clip.Items.Count == before && Top()?.Text != "senha-secreta-123", $"{_clip.Items.Count} itens");
            await Copy(() =>
            {
                var d = new DataObject(DataFormats.UnicodeText, "não guardar");
                d.SetData("CanIncludeInClipboardHistory", new System.IO.MemoryStream(BitConverter.GetBytes(0)));
                System.Windows.Clipboard.SetDataObject(d, true);
            });
            CCheck("“não guardar no histórico” fica de fora", Top()?.Text != "não guardar", $"{Top()?.Text}");
            var bmpSrc = new System.Windows.Media.Imaging.RenderTargetBitmap(320, 200, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0xFF, 0x9A, 0x62), Color.FromRgb(0x4A, 0x3A, 0x8A), 45), null, new Rect(0, 0, 320, 200));
            bmpSrc.Render(dv);
            await Copy(() => System.Windows.Clipboard.SetImage(bmpSrc));
            CCheck("imagem", Top()?.Kind == ClipKind.Image && System.IO.File.Exists(Top()!.ImagePath) && Top()!.Width == 320, $"{Top()?.Kind} {Top()?.Width}x{Top()?.Height}");
            await Copy(() => System.Windows.Clipboard.SetImage(bmpSrc));
            CCheck("mesma imagem não repete", _clip.Items.Count(x => x.Kind == ClipKind.Image) == 1, $"{_clip.Items.Count(x => x.Kind == ClipKind.Image)}");
            string tmpFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Relatório final.pdf");
            System.IO.File.WriteAllText(tmpFile, "x");
            await Copy(() => System.Windows.Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { tmpFile }));
            CCheck("arquivo", Top()?.Kind == ClipKind.Files, $"{Top()?.Kind}");
            await Copy(() => System.Windows.Clipboard.SetText("https://github.com/notchy/notchy"));
            CCheck("copiar de novo sobe sem repetir", Top()?.Kind == ClipKind.Link && _clip.Items.Count(x => x.Kind == ClipKind.Link) == 1, $"{_clip.Items.Count} itens");
            var text = _clip.Items.First(x => x.Kind == ClipKind.Text);
            await _clip.CopyBack(text);
            await Task.Delay(400);
            CCheck("clicar copia de volta", System.Windows.Clipboard.GetText() == text.Text && Top() == text && _clip.Items.Count(x => x.Kind == ClipKind.Text) == 1, System.Windows.Clipboard.GetText());
            S.ClipPaused = true;
            await Copy(() => System.Windows.Clipboard.SetText("pausado"));
            CCheck("pausado não guarda", Top()?.Text != "pausado", $"{Top()?.Text}");
            S.ClipPaused = false;

            // the tab
            _clip.TogglePin(_clip.Items.First(x => x.Kind == ClipKind.Color));
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Clip, false);
            await ShotAsync(folder, "clip_1_tab", 900);
            var imgRow = TestFind<TextBlock>(ClipTab, t => t.Text.StartsWith(Loc.F("clip.image", 320, 200)));
            DependencyObject? up = imgRow;
            while (up != null && !(up is Border { Child: Grid })) up = VisualTreeHelper.GetParent(up);
            if (up is Border r) ShowClipPicture(_clip.Items.First(x => x.Kind == ClipKind.Image), r);
            await ShotAsync(folder, "clip_2_hover_image", 400);
            _clipOver.Children.Clear();
            _clipFilter = ClipKind.Image;
            RenderClip();
            await ShotAsync(folder, "clip_3_filter_images", 300);
            _clipFilter = null;
            _clipQuery = "github";
            RenderClip();
            await ShotAsync(folder, "clip_4_search", 300);
            _clipQuery = "";
            ClearClip(new List<ClipItem> { _clip.Items.First(x => x.Kind == ClipKind.Files) }, Loc.T("clip.deleted"), slide: false);
            await ShotAsync(folder, "clip_5_deleted_undo", 400);
            CCheck("apagar", !_clip.Items.Any(x => x.Kind == ClipKind.Files), "");
            TestClick(TestFind<TextBlock>(ClipTab, t => t.Text == Loc.T("dl.undo")));
            await Task.Delay(200);
            CCheck("desfazer", _clip.Items.Any(x => x.Kind == ClipKind.Files), "");
            // private windows: the names browsers give them, then a real one (Edge InPrivate) opened and closed again
            // (Opera ignores --private when it's already open: its "(privada)" name was checked by hand)
            foreach (var (title, name, want) in new[]
            {
                ("about:blank - Opera", "about:blank - Opera (privada)", true),
                ("about:blank - Opera", "about:blank - Opera", false),
                ("Nova guia - Google Chrome", "Nova guia - Google Chrome (Incognito)", true),
                ("Nova guia - Google Chrome", "Nova guia - Google Chrome (anônima)", true),
                ("Nova guia - Google Chrome", "Nova guia - Google Chrome (Pessoa 1)", false),
                ("Private notes (draft) - Google Chrome", "Private notes (draft) - Google Chrome", false),
                ("about:blank — [InPrivate] — Microsoft​ Edge", "", true),
                ("Página — Navegação privativa do Mozilla Firefox", "Página — Navegação privativa do Mozilla Firefox", true),
                ("Private browsing tips — Mozilla Firefox", "Private browsing tips — Mozilla Firefox", false),
            })
                CCheck($"janela {(want ? "privada" : "normal")}: {name.Length switch { 0 => title, _ => name }}", ClipboardService.IsPrivateName(title, name) == want, "");
            async Task LivePrivate(string exe, string arg, string label)
            {
                if (!System.IO.File.Exists(exe)) return;
                // every browser window (a browser has several): the new ones are the test's, and only those get closed
                static List<IntPtr> Windows() => System.Windows.Automation.AutomationElement.RootElement
                    .FindAll(System.Windows.Automation.TreeScope.Children, new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1"))
                    .Cast<System.Windows.Automation.AutomationElement>().Select(e => new IntPtr(e.Current.NativeWindowHandle)).ToList();
                var before = Windows();
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, arg + " about:blank") { UseShellExecute = false });
                await Task.Delay(4000);
                var fresh = Windows().Except(before).ToList();
                CCheck($"{label} de verdade é reconhecida", fresh.Count > 0 && fresh.Any(ClipboardService.IsPrivateWindow), $"{fresh.Count} janela(s) nova(s)");
                foreach (var h in fresh) Native.CloseWindow(h);
            }
            await LivePrivate(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "--inprivate", "janela InPrivate do Edge");
            CCheck("a própria ilha não é privada", !ClipboardService.IsPrivateWindow(_hwnd), "");

            // text in images: a picture with words, read by Windows, then found by the search
            var ocrBmp = new System.Windows.Media.Imaging.RenderTargetBitmap(640, 160, 96, 96, PixelFormats.Pbgra32);
            var ocrDv = new DrawingVisual();
            using (var dc = ocrDv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 640, 160));
                dc.DrawText(new FormattedText("Boleto vence dia 20", Loc.Culture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 44, Brushes.Black, 1.0), new Point(30, 50));
            }
            ocrBmp.Render(ocrDv);
            await Copy(() => System.Windows.Clipboard.SetImage(ocrBmp));
            var withText = Top();
            for (int i = 0; i < 30 && withText?.Ocr == null; i++) await Task.Delay(200);
            CCheck("lê o texto da imagem", withText?.Ocr?.Contains("Boleto", StringComparison.OrdinalIgnoreCase) == true, $"“{withText?.Ocr}”");
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Clip, false);
            _clipQuery = "boleto";
            RenderClip();
            CCheck("busca acha a imagem pelo texto", _clipRows.Count == 1 && _clipRows[0].item == withText, $"{_clipRows.Count} resultado(s)");
            await ShotAsync(folder, "clip_11_ocr_search", 500);
            _clipQuery = "";
            RenderClip();

            // the keyboard: the real shortcut opens it, ↓ chooses, Enter pastes into the window that was in front
            _forcedState = null;
            Collapse();
            await Task.Delay(700);
            string got = System.IO.Path.Combine(folder, "pasted.txt");
            string ps1 = System.IO.Path.Combine(folder, "target.ps1");
            System.IO.File.WriteAllText(ps1, "Add-Type -AssemblyName System.Windows.Forms\n" +
                "$f = New-Object System.Windows.Forms.Form; $f.Text = 'Notchy teste'; $f.TopMost = $true; $f.Width = 420; $f.Height = 140\n" +
                "$t = New-Object System.Windows.Forms.TextBox; $t.Dock = 'Fill'; $t.Multiline = $true; $f.Controls.Add($t)\n" +
                "$timer = New-Object System.Windows.Forms.Timer; $timer.Interval = 14000; $timer.Add_Tick({ [IO.File]::WriteAllText('" + got + "', $t.Text); $f.Close() }); $timer.Start()\n" +
                "$f.Add_Shown({ $f.Activate(); $t.Focus() }); [void]$f.ShowDialog()\n");
            using var other = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell", $"-NoProfile -ExecutionPolicy Bypass -File \"{ps1}\"") { UseShellExecute = false, CreateNoWindow = true })!;
            IntPtr otherHwnd = IntPtr.Zero;
            for (int i = 0; i < 40 && otherHwnd == IntPtr.Zero; i++)
            {
                await Task.Delay(150);
                other.Refresh();
                otherHwnd = other.MainWindowHandle;
            }
            CCheck("app de teste aberto", otherHwnd != IntPtr.Zero, "");
            // (the test window takes the front itself once it's shown: only then the shortcut, or it takes it from the island)
            for (int i = 0; i < 30 && otherHwnd != IntPtr.Zero && !Native.IsForeground(otherHwnd); i++) await Task.Delay(100);
            await Task.Delay(400);
            CCheck("atalho registrado", !_clip.HotkeyTaken, S.ClipHotkey);
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
            // the shortcut that's set (Win+V goes through the keyboard hook, the others through RegisterHotKey)
            var hk = KeyboardHook.Parse(S.ClipHotkey)!.Value;
            var hkKeys = new (uint mod, byte vk)[] { (KeyboardHook.ModWin, 0x5B), (KeyboardHook.ModCtrl, 0x11), (KeyboardHook.ModAlt, 0x12), (KeyboardHook.ModShift, 0x10) }
                .Where(m => (hk.mods & m.mod) != 0).Select(m => m.vk).Append((byte)hk.vk).ToList();
            foreach (var k in hkKeys) keybd_event(k, 0, 0, UIntPtr.Zero);
            foreach (var k in Enumerable.Reverse(hkKeys)) keybd_event(k, 0, 2, UIntPtr.Zero);
            await Task.Delay(900);
            CCheck("atalho abre a aba com o teclado", _clipKeys && _state == IslandState.Expanded && _tab == Tab.Clip && _clipBox.IsKeyboardFocused,
                $"teclado={_clipKeys} estado={_state} aba={_tab} foco={_clipBox.IsKeyboardFocused} ilha na frente={Native.IsForeground(_hwnd)}");
            await ShotAsync(folder, "clip_7_keys_open", 200);
            if (!_clipKeys) // (another window took the front first: the rest is still checked)
            {
                OpenClipFromKeys(otherHwnd);
                await Task.Delay(600);
            }
            void Press(Key k)
            {
                var src = PresentationSource.FromVisual(_clipBox);
                _clipBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            }
            Press(Key.Down);
            Press(Key.Down);
            await ShotAsync(folder, "clip_8_keys_down", 250);
            var chosen = _clipSel >= 0 && _clipSel < _clipRows.Count ? _clipRows[_clipSel].item : null;
            CCheck("↓ escolhe", _clipSel == 2, $"{_clipSel} {chosen?.Kind}");
            _clipBox.Text = "github";
            await Task.Delay(150);
            CCheck("digitar busca e volta para o primeiro", _clipSel == 0 && _clipRows.Count == 1 && _clipRows[0].item.Kind == ClipKind.Link, $"{_clipSel} de {_clipRows.Count}");
            await ShotAsync(folder, "clip_9_keys_search", 250);
            // the window in front when the shortcut came may be anything on this desktop (Windows won't let the test window take
            // the front from a terminal): the paste goes only to the test window, never to whatever app was open
            // another app holds the clipboard open for a moment: Enter must not hold the island's thread (it's also the one
            // answering the keyboard hook) and the paste still goes through once the clipboard is free
            _clipTarget = otherHwnd;
            // (another process, with a window: Windows lets the same process, or one without a window, open it anyway)
            string heldMark = System.IO.Path.Combine(folder, "held.txt");
            string holdPs1 = System.IO.Path.Combine(folder, "hold.ps1");
            System.IO.File.WriteAllText(holdPs1, "Add-Type -AssemblyName System.Windows.Forms; $f = New-Object System.Windows.Forms.Form\n" + "Add-Type -Name C -Namespace W -MemberDefinition '[DllImport(\"user32.dll\")] public static extern bool OpenClipboard(System.IntPtr h); [DllImport(\"user32.dll\")] public static extern bool CloseClipboard();'\n" +
                "if ([W.C]::OpenClipboard($f.Handle)) { Set-Content '" + heldMark + "' 1; Start-Sleep -Milliseconds 1500; [void][W.C]::CloseClipboard() }\n");
            using var busy = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell", $"-NoProfile -ExecutionPolicy Bypass -File \"{holdPs1}\"") { UseShellExecute = false, CreateNoWindow = true })!;
            for (int t = 0; t < 80 && !System.IO.File.Exists(heldMark); t++) await Task.Delay(50);
            bool held0 = System.IO.File.Exists(heldMark);
            var enter = System.Diagnostics.Stopwatch.StartNew();
            if (otherHwnd != IntPtr.Zero && _clipTarget == otherHwnd) Press(Key.Enter);
            long held = enter.ElapsedMilliseconds;
            Press(Key.Enter); // (a second Enter while waiting doesn't paste twice)
            await Task.Delay(100);
            CCheck("Enter com a área de transferência ocupada não trava", held < 100 && _clipKeys, $"{held} ms, ainda esperando={_clipKeys}, ocupada={held0}");
            busy.WaitForExit(5000);
            await Task.Delay(400);
            await Task.Delay(900);
            bool front = Native.IsForeground(otherHwnd);
            other.WaitForExit(16000);
            string pasted = System.IO.File.Exists(got) ? System.IO.File.ReadAllText(got) : "(nada)";
            CCheck("Enter cola no app que estava na frente", pasted == "https://github.com/notchy/notchy", $"“{pasted}” frente={front}");
            CCheck("ilha fecha depois de colar", !_clipKeys && _state != IslandState.Expanded, $"{_state}");
            await ShotAsync(folder, "clip_10_pasted", 200);


            _clip.Items.Clear();
            RenderClip();
            await ShotAsync(folder, "clip_6_empty", 300);
            System.IO.File.AppendAllText(clog, $"falhas: {cfails}" + Environment.NewLine);

            // back as it was (the test's pictures go)
            foreach (var f in System.IO.Directory.GetFiles(ClipboardService.ImageFolder, "*.png"))
                if (!saved.Any(x => x.Kind == ClipKind.Image && string.Equals(x.ImagePath, f, StringComparison.OrdinalIgnoreCase))) System.IO.File.Delete(f);
            _clip.Items.AddRange(saved);
            _clip.DontSave = false;
            S.ClipPaused = wasPaused;
            System.IO.File.Delete(tmpFile);
            _forcedState = null;
            Collapse();
        }

        // Revisão das animações: each change caught in the middle (something must be moving), then at rest
        if (Environment.GetEnvironmentVariable("NOTCHY_ANIMTEST") == "1")
        {
            string alog = System.IO.Path.Combine(folder, "anim.txt");
            void ACheck(string what, bool ok, string got) => System.IO.File.AppendAllText(alog, $"{(ok ? "ok  " : "ERRO")} {what}: {got}" + Environment.NewLine);
            static bool Moving(DependencyObject root)
            {
                if (root is UIElement u && u.RenderTransform is TranslateTransform t && Math.Abs(t.Y) > 0.3) return true;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) if (Moving(VisualTreeHelper.GetChild(root, i))) return true;
                return false;
            }
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(600);

            // 1 · a page opened from another: both are there for a moment, sliding; then only the new one
            OpenCalendar(DateTime.Today);
            await Task.Delay(700);
            OpenCalEditor(null);
            await ShotAsync(folder, "an_1_editor_mid", 90);
            int during = _subPage.Children.Count;
            await Task.Delay(500);
            ACheck("calendário → editor desliza", during == 2 && _subPage.Children.Count == 1, $"durante {during} páginas, depois {_subPage.Children.Count}");
            SubPageBack();
            await ShotAsync(folder, "an_2_back_mid", 90);
            during = _subPage.Children.Count;
            await Task.Delay(500);
            ACheck("‹ volta deslizando", during == 2 && _subPage.Children.Count == 1 && _subTitle.Text == Loc.T("cal.title"), $"durante {during}, depois {_subPage.Children.Count} ({_subTitle.Text})");
            CloseSubPage(animate: false);

            // 3 · the filters' highlight slides; 4 · a new copy glides in
            var savedClip = _clip.Items.ToList();
            _clip.DontSave = true;
            _clip.Items.Clear();
            foreach (var t in new[] { "https://github.com/notchy", "Endereço: Rua das Flores, 120", "#E8825F" })
                _clip.Items.Add(new ClipItem { Kind = ClipboardService.KindOf(t), Text = t, App = "Teste", Time = DateTime.Now.AddMinutes(-5) });
            _clipBox.Text = ""; // (an earlier test may have left a search)
            _clipFilter = null;
            SelectTab(Tab.Clip, false);
            await Task.Delay(600);
            var pillT = (TranslateTransform)_clipChipPill.RenderTransform;
            double x0 = pillT.X;
            _clipFilter = ClipKind.Link;
            RenderClip();
            await ShotAsync(folder, "an_3_filter_mid", 110);
            double xMid = pillT.X;
            await Task.Delay(450);
            ACheck("destaque do filtro desliza", xMid > x0 + 1 && xMid < pillT.X - 1, $"{x0:0} → {xMid:0} → {pillT.X:0}");
            _clipFilter = null;
            RenderClip();
            await Task.Delay(450);
            _clip.Add(new ClipItem { Kind = ClipKind.Text, Text = "Chegou agora", App = "Teste" });
            await ShotAsync(folder, "an_4_new_mid", 90);
            bool moving = Moving(_clipList);
            await Task.Delay(450);
            ACheck("item novo entra e os outros descem", moving && !Moving(_clipList), $"no meio: {moving}");
            _clip.Items.Clear();
            _clip.Items.AddRange(savedClip);
            _clip.DontSave = false;
            _forcedState = null;
            Collapse();
        }

        // Assistente: what the real island does for each tip of the tour
        if (Environment.GetEnvironmentVariable("NOTCHY_SETUPTEST") == "1")
        {
            string slog = System.IO.Path.Combine(folder, "setup.txt");
            _forcedState = null;
            Collapse();
            await Task.Delay(700);
            foreach (var tip in new[] { "open", "date", "bell", "clip", "volume", "shelf" })
            {
                SetupTour(tip);
                await ShotAsync(folder, "tour_" + tip, 950);
                System.IO.File.AppendAllText(slog, $"{tip}: estado {_state}, aba {_tab}" + Environment.NewLine);
            }
            SetupTour(null);
            await Task.Delay(600);
            System.IO.File.AppendAllText(slog, $"fim: estado {_state}, forçado {(_forcedState == null ? "não" : "sim")}" + Environment.NewLine);
            SetupClipDemo();
            await ShotAsync(folder, "setup_clip_demo", 140);
        }

        // Animações, segunda passada: each change caught in the middle, then at rest
        if (Environment.GetEnvironmentVariable("NOTCHY_ANIM2TEST") == "1")
        {
            string blog = System.IO.Path.Combine(folder, "anim2.txt");
            void BCheck(string what, bool ok, string got) => System.IO.File.AppendAllText(blog, $"{(ok ? "ok  " : "ERRO")} {what}: {got}" + Environment.NewLine);
            static double ScaleOf(FrameworkElement? cell) => cell?.RenderTransform is TransformGroup { Children.Count: 2 } g && g.Children[0] is ScaleTransform st ? st.ScaleY : 1;

            // 3 · eyes ↔ smile (the island at rest)
            _forcedState = IslandState.Idle;
            UpdateState();
            await Task.Delay(900);
            Happy(); // (keeps the smile for a moment, as when something finishes)
            await Task.Delay(50);
            bool eyesStill = EyeL.Visibility == Visibility.Visible;
            double squash = ScaleOf(EyeL.Parent as FrameworkElement);
            await ShotAsync(folder, "b3_eyes_mid", 10);
            await Task.Delay(600);
            BCheck("olhos se espremem antes do sorriso", eyesStill && squash < 0.98 && HappyL.Visibility == Visibility.Visible && ScaleOf(EyeL.Parent as FrameworkElement) > 0.97,
                $"no meio: olhos {eyesStill}, altura {squash:0.00}; depois: sorriso {HappyL.Visibility}, altura {ScaleOf(EyeL.Parent as FrameworkElement):0.00}");
            await ShotAsync(folder, "b3_smile", 10);
            _happyUntil = DateTime.Now;
            await Task.Delay(900);
            BCheck("e voltam", EyeL.Visibility == Visibility.Visible && HappyL.Visibility != Visibility.Visible, $"{EyeL.Visibility}");

            // 1 · a new song, 2 · play ↔ pause (Música tab)
            _media.Fake("Noite Azul", "Lia Monte", true);
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Music, false);
            await Task.Delay(900);
            _media.Fake("Maré Alta", "Os Faróis", true);
            await Task.Delay(60);
            bool leaving = _textComing.ContainsKey(TitleText);
            string midTitle = TitleText.Text;
            await ShotAsync(folder, "b1_song_mid", 60);
            await Task.Delay(600);
            BCheck("título desliza para a música nova", leaving && midTitle == "Noite Azul" && TitleText.Text == "Maré Alta" && ArtistText.Text == "Os Faróis", $"no meio “{midTitle}” (saindo {leaving}), depois “{TitleText.Text}”");
            _media.Fake("Maré Alta", "Os Faróis", false);
            await Task.Delay(70);
            double hop = PlayButton.Content is TextBlock { RenderTransform: ScaleTransform ps } ? ps.ScaleX : -1;
            await Task.Delay(500);
            BCheck("play/pause com pulinho", hop > 0 && hop < 0.98 && PlayButton.Content is TextBlock { RenderTransform: ScaleTransform { ScaleX: > 0.99 } }, $"no meio {hop:0.00}");
            await ShotAsync(folder, "b1_song_after", 10);

            // 4 · tabs: the old one is still there, on its way out
            SelectTab(Tab.Home, false);
            await Task.Delay(400);
            SelectTab(Tab.Clock, true);
            await Task.Delay(70);
            bool both = HomeTab.Visibility == Visibility.Visible && ClockTab.Visibility == Visibility.Visible && HomeTab.Opacity < 1;
            await ShotAsync(folder, "b4_tabs_mid", 10);
            await Task.Delay(500);
            BCheck("aba antiga sai deslizando", both && HomeTab.Visibility == Visibility.Collapsed && ClockTab.Opacity > 0.99, $"no meio as duas: {both}; depois Início {HomeTab.Visibility}");
            SelectTab(Tab.Home, true);
            await Task.Delay(500);
            BCheck("e a aba volta inteira", HomeTab.Visibility == Visibility.Visible && HomeTab.Opacity > 0.99 && HomeTab.IsHitTestVisible && ClockTab.Visibility == Visibility.Collapsed, $"{HomeTab.Visibility} {HomeTab.Opacity:0.00}");

            // 5 · calendar: the ring glides to the day
            OpenCalendar(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 10));
            await Task.Delay(700);
            var dayBefore = _calDay;
            _calDay = new DateTime(dayBefore.Year, dayBefore.Month, 20);
            GlideCalDay(dayBefore);
            await Task.Delay(90);
            bool flying = _calRing != null;
            await ShotAsync(folder, "b5_day_mid", 10);
            await Task.Delay(500);
            BCheck("anel desliza até o dia", flying && _calRing == null && _subOpen, $"no meio {flying}, depois {( _calRing == null ? "pousou" : "no ar")}");
            await ShotAsync(folder, "b5_day_after", 10);
            CloseSubPage(animate: false);

            // 9 · the bell's count hops
            int unseen = _noticeUnseen;
            _noticeUnseen = 1;
            UpdateBell();
            await Task.Delay(400);
            _noticeUnseen = 2;
            UpdateBell();
            await Task.Delay(40);
            double badge = ((FrameworkElement)_bellBadge.Parent).RenderTransform is ScaleTransform bs ? bs.ScaleX : -1;
            await ShotAsync(folder, "b9_bell_mid", 10);
            await Task.Delay(450);
            BCheck("contador do sininho pula", _bell.IsVisible ? badge > 1.02 : badge == -1 || badge >= 1, $"{badge:0.00} (sininho visível: {_bell.IsVisible})");
            _noticeUnseen = unseen;
            UpdateBell();

            // 8 · Claude tab: the states fade
            SelectTab(Tab.Claude, false);
            await ShotAsync(folder, "b8_claude", 500);
            _forcedState = null;
            Collapse();
        }

        // Calendário: the month page and the editor of an event (a made-up one, removed afterwards)
        if (Environment.GetEnvironmentVariable("NOTCHY_CALTEST") == "1")
        {
            var ev = new CalEvent { Name = "Dentista", Date = DateTime.Today.AddDays(2), HasTime = true, Hour = 14, Minute = 30, Type = CalType.Personal, NoticeMinutes = 15 };
            _calendar.Put(ev);
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(500);
            OpenSubPage(Loc.T("cal.title"), CalendarPage);
            await ShotAsync(folder, "cal_1_page", 700);
            string calLog = System.IO.Path.Combine(folder, "calendar.txt");
            void CalLog(string line) => System.IO.File.AppendAllText(calLog, line + Environment.NewLine);
            T? Find<T>(DependencyObject root, Func<T, bool> ok) where T : DependencyObject => TestFind(root, ok);
            void Click(DependencyObject? from) { if (!TestClick(from)) CalLog("clique: nada para clicar"); }

            // drop target: the cell under a point of the grid knows its day
            var cell17 = Find<Border>(_calBody, b => b.Tag is DateTime d && d == ev.Date.Date);
            var centre = cell17!.TranslatePoint(new Point(cell17.ActualWidth / 2, cell17.ActualHeight / 2), _calBody);
            CalLog($"celula sob o ponto: {(CalCellAt(centre)?.Tag as DateTime?)?.ToString("dd/MM") ?? "nenhuma"} (esperado {ev.Date:dd/MM})");

            // B: the editor's day opens the small month, a day is picked, saved
            OpenCalEditor(ev);
            await ShotAsync(folder, "cal_2_editor", 700);
            Click(Find<TextBlock>(Island, t => t.Text == DayLine(ev.Date)));
            await ShotAsync(folder, "cal_3a_abrindo_linhas", 70);
            await ShotAsync(folder, "cal_3b_abrindo_mes", 150);
            await ShotAsync(folder, "cal_3_mini_open", 400);
            var target = ev.Date.Date.AddDays(7);
            Click(Find<TextBlock>(Island, t => t.Text == target.Day.ToString() && t.FontSize == 11));
            await ShotAsync(folder, "cal_4a_fechando_mes", 110);
            await ShotAsync(folder, "cal_4b_fechando_linhas", 200);
            await ShotAsync(folder, "cal_4_mini_picked", 400);
            Click(Find<TextBlock>(Island, t => t.Text == Loc.T("cal.save")));
            await ShotAsync(folder, "cal_5_saved", 700);
            CalLog($"editor: dia salvo {ev.Date:dd/MM} (esperado {target:dd/MM})");

            // C: dropping moves it; a weekly one moves whole, keeping its rhythm
            MoveCalEvent(ev, ev.Date, ev.Date.AddDays(-3));
            CalLog($"arrastar: {ev.Date:dd/MM} (esperado {target.AddDays(-3):dd/MM})");
            var weekly = new CalEvent { Name = "Inglês", Date = new DateTime(2026, 11, 3), Repeat = CalRepeat.Weekly, NotifiedFor = new DateTime(2026, 11, 10) };
            MoveCalEvent(weekly, new DateTime(2026, 11, 17), new DateTime(2026, 11, 19));
            CalLog($"semanal: começa {weekly.Date:dd/MM ddd}, dia 19 {weekly.OccursOn(new DateTime(2026, 11, 19))}, dia 17 {weekly.OccursOn(new DateTime(2026, 11, 17))}, aviso zerado {weekly.NotifiedFor == null}");
            _calendar.Remove(weekly);
            RefreshCalendar();
            await ShotAsync(folder, "cal_6_page_after", 600);

            CloseSubPage(animate: false);
            _calendar.Remove(ev);
            _forcedState = null;
            Collapse();
        }

        // Relógio: a timer in the ring with others running, the alarms, the editor, the small island and the ring
        if (Environment.GetEnvironmentVariable("NOTCHY_CLOCKTEST") == "1")
        {
            _clockSel = _clock.Start(8 * 60 - 18, "🍝 Macarrão");
            _clock.Start(4 * 60, "☕ Café");
            _clock.Start(45 * 60, "🧺 Roupa");
            _clock.SaveAlarm(new Alarm { Hour = 7, Minute = 30, Days = 0b0011111, Name = "Acordar" });
            _clock.SaveAlarm(new Alarm { Hour = 14, Minute = 0, Days = 0, Name = "Remédio", Enabled = false });
            _clock.SaveAlarm(new Alarm { Hour = 22, Minute = 15, Days = 0b1111111, Name = "Dormir" });
            _clock.SaveAlarm(new Alarm { Hour = 3, Minute = 0, Days = 0b1111111 });
            _clock.SaveAlarm(new Alarm { Hour = 18, Minute = 30, Days = 0b0011111, Name = "Treino" });
            _clockOnAlarms = false;
            PlaceClockPages(animate: false);
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Clock, false);
            await Shot("8_clock_timer");
            ShowClockPage(alarms: true);
            await Shot("8_clock_alarms");
            SetAlarmHover(true);
            _alarmTarget = AlarmMaxOffset;
            await Shot("8_clock_alarms_end");
            _alarmTarget = 0;
            SetAlarmHover(false);
            DeleteAlarmWithUndo(_clock.Alarms[1], null);
            await Shot("8_clock_undo");
            HideUndo();
            OpenAlarmEditor(null);
            await Shot("8_clock_editor");
            CloseAlarmEditor();
            ShowClockPage(alarms: false);
            foreach (var t in System.Linq.Enumerable.ToList(_clock.Timers)) if (t != _clockSel) _clock.Remove(t);
            await Shot("8_clock_single");
            _forcedState = null;
            _hoverActive = _clickOpened = false;
            bool claudeShown = S.ClaudeShowInCompact;
            S.ClaudeShowInCompact = false; // the demo Claude task would take the bubble (not saved)
            UpdateState();
            await Shot("8_clock_compact");
            await Task.Delay(1500);
            await Shot("8_clock_compact2");
            S.ClaudeShowInCompact = claudeShown;
            OnClockTimerFinished(_clockSel!);
            await Task.Delay(600);
            await Shot("8_clock_ring");
            StopRing();
            foreach (var t in System.Linq.Enumerable.ToList(_clock.Timers)) _clock.Remove(t);
            foreach (var a in System.Linq.Enumerable.ToList(_clock.Alarms)) _clock.RemoveAlarm(a);
        }

        // Bluetooth earbuds: connected, low battery, disconnected (simulated), and what the real watcher found
        if (Environment.GetEnvironmentVariable("NOTCHY_BUDSTEST") == "1")
        {
            _forcedState = null;
            _hoverActive = _clickOpened = false;
            var fake = new BudsInfo("test", "Buds3 de Pedro", true, 77, false);
            ShowBuds(CompactMode.Buds, fake, 6);
            await Task.Delay(400);
            await Shot("11_buds");
            ShowBuds(CompactMode.BudsLow, fake with { Battery = 12 }, 6);
            await Task.Delay(400);
            await Shot("11_buds_low");
            ShowBuds(CompactMode.BudsOff, fake with { Connected = false }, 6);
            await Task.Delay(400);
            await Shot("11_buds_off");
            _transient = CompactMode.None;
            System.IO.File.WriteAllLines(System.IO.Path.Combine(folder, "buds.txt"),
                System.Linq.Enumerable.Select(_bt.Known, d => $"{d.Name} | conectado={d.Connected} | bateria={d.Battery} | caixa={d.Speaker}"));
        }

        if (Environment.GetEnvironmentVariable("NOTCHY_ACTTEST") == "1")
        {
            var ids = new[] { "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App", "com.squirrel.Discord.Discord", "Telegram.TelegramDesktop" };
            System.IO.File.WriteAllLines(System.IO.Path.Combine(folder, "activators.txt"),
                System.Linq.Enumerable.Select(ids, id => $"{id} -> {NotificationOpener.ActivatorFor(id)?.ToString() ?? "nenhum"}"));
        }

        // notifications: the card coming down (with the sender's photo from a real WhatsApp notification) and the history
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTIFTEST") == "1")
        {
            for (int i = 0; i < 20 && _notices.History.Count == 0; i++) await Task.Delay(300);
            var wa = System.Linq.Enumerable.FirstOrDefault(_notices.History, n => n.App.Contains("WhatsApp"));
            var photo = wa == null ? null : await NotificationService.SenderPhotoAsync(wa.Id, wa.AppId, wa.Title);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "notif.txt"),
                $"history={_notices.History.Count} apps={string.Join(",", System.Linq.Enumerable.Distinct(System.Linq.Enumerable.Select(_notices.History, n => n.App)))} whatsapp={(wa != null)} photo={(photo != null)}");
            _forcedState = null;
            _hoverActive = _clickOpened = false;
            var demo = new Notice(999999, "WhatsApp", wa?.AppId ?? "", "Rafael", "Já chegou no trabalho? Me avisa quando chegar 🎉", DateTime.Now, photo ?? wa?.Avatar, photo != null);
            OnNotice(demo);
            await Task.Delay(500);
            await Shot("13_notice");
            EndNotice();
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Shot("13_bell");
            OpenSubPage(Loc.T("notif.title"), NoticesPage);
            await Shot("13_history");
            CloseSubPage(animate: false);
        }

        // "‹ Widgets": a widget's sizes opening under its line, another one taking its place, and closing - every frame
        if (Environment.GetEnvironmentVariable("NOTCHY_WIDGETFOLDTEST") == "1")
        {
            _widgetTestNoSave = true;
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            _openWidgetRow = null;
            OpenHomeCardsPage();
            await Task.Delay(800);
            var log = new System.Text.StringBuilder();
            List<Border> Rows() => Descend(_subPage).OfType<Border>().Where(b => b.Child is Grid { Height: 26 }).ToList();
            static IEnumerable<DependencyObject> Descend(DependencyObject o)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
                {
                    var c = VisualTreeHelper.GetChild(o, i);
                    yield return c;
                    foreach (var d in Descend(c)) yield return d;
                }
            }
            async Task TapRow(int index, string what)
            {
                var rows = Rows();
                var below = rows[Math.Min(index + 2, rows.Count - 1)];
                var sw = System.Diagnostics.Stopwatch.StartNew();
                EventHandler tick = (_, _) => log.Append($"{what} {sw.ElapsedMilliseconds,4}ms  linha_abaixo.y={below.TranslatePoint(new Point(), _subPage).Y:0.0}" + Environment.NewLine);
                CompositionTarget.Rendering += tick;
                rows[index].RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
                await Task.Delay(140);
                await Shot($"17_{what}_meio");
                await Task.Delay(500);
                CompositionTarget.Rendering -= tick;
                await Shot($"17_{what}");
            }
            await Shot("17_lista");
            await TapRow(0, "abrir");
            await TapRow(1, "trocar");
            await TapRow(1, "fechar");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "widgetfold.txt"), log.ToString());
            CloseSubPage(animate: false);
            EnterWidgetEdit();
            await Task.Delay(900);
            await Shot("17_editar");
            ExitWidgetEdit();
            _widgetTestNoSave = false;
        }

        // what's really playing: its cover, from Windows or (when Spotify sends none) from Spotify's API
        if (Environment.GetEnvironmentVariable("NOTCHY_ARTFALLBACKTEST") == "1")
        {
            for (int i = 0; i < 40 && (_media.Title.Length == 0 || _media.Art == null); i++) await Task.Delay(250);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "art.txt"),
                $"{_media.SourceAppId} | {_media.Title} — {_media.Artist} | capa={(_media.Art is { } a ? $"{a.PixelWidth}x{a.PixelHeight}" : "nenhuma")} spotify={SpotifyActive}");
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Music, false);
            await Task.Delay(700);
            await Shot("16_music_art");
        }

        // a notification too long for its line: opened in the list (on its own and in a stack), and the card growing under the mouse
        if (Environment.GetEnvironmentVariable("NOTCHY_HINTSTEST") == "1")
        {
            // every mix of the little signs on the closed island (calendar's dot, alarm's bell, its time, "Não perturbe"'s
            // moon), resting and with music, at the top and on a side: filmed tight around the island (nothing saved)
            S.ClaudeShowInCompact = false;
            S.LastSeenNotes = WhatsNew.Version;
            _whatsNewPending = false;
            bool quietWas = S.NotifyQuiet;
            var pink = Color.FromRgb(0xFF, 0x5C, 0xB0);
            await Task.Delay(7000);
            S.GameMode = false; // (in memory: a video full screen behind mustn't hide the island being filmed)
            if (_hiddenForFullscreen) SetFullscreen(false);
            void Signs(bool cal, bool alarm, bool soon, bool moon)
            {
                _calSign = cal ? pink : null;
                foreach (var d in new[] { _idleCalDot, _musicCalDot })
                {
                    d.Visibility = cal ? Visibility.Visible : Visibility.Collapsed;
                    d.Fill = new SolidColorBrush(pink);
                    d.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = pink, BlurRadius = 8, ShadowDepth = 0, Opacity = 0.8 };
                }
                _alarmHintForced = (alarm || soon, soon ? "07:30" : null);
                S.NotifyQuiet = moon;
                UpdateBell();
                UpdateAlarmHint(force: true);
                if (_compactMode == CompactMode.Music) FitCompactText();
                AnimateIslandSize(TargetSize(_state), bigMove: false);
            }
            async Task Grab(string name)
            {
                await Task.Delay(1400);
                var tl = Island.PointToScreen(new Point(0, 0));
                var br = Island.PointToScreen(new Point(Island.ActualWidth, Island.ActualHeight));
                var r = new System.Drawing.Rectangle((int)tl.X - 10, Math.Max(0, (int)tl.Y - 10), (int)(br.X - tl.X) + 20, (int)(br.Y - Math.Max(0, tl.Y)) + 20);
                using var bmp = new System.Drawing.Bitmap(r.Width, r.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                bmp.Save(System.IO.Path.Combine(folder, name + ".png"));
            }
            var mixes = new (string name, bool cal, bool alarm, bool soon, bool moon)[]
            {
                ("a_nada", false, false, false, false), ("b_cal", true, false, false, false), ("c_alarme", false, true, false, false),
                ("d_lua", false, false, false, true), ("e_cal_alarme", true, true, false, false), ("f_cal_lua", true, false, false, true),
                ("g_alarme_lua", false, true, false, true), ("h_cal_alarme_lua", true, true, false, true), ("i_horario", false, false, true, false),
                ("j_horario_lua", false, false, true, true), ("k_cal_horario_lua", true, false, true, true),
            };
            foreach (var place in new[] { IslandPlace.Top, IslandPlace.Right })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(2500);
                foreach (bool music in new[] { false, true })
                {
                    _media.Fake(music ? "Waking up" : "", music ? "Teste" : "", music);
                    _forcedState = null; // (the usual snapshots leave it open on the news)
                    _hoverActive = _clickOpened = _hoverRequested = false;
                    UpdateState();
                    await Task.Delay(2200);
                    foreach (var m in mixes)
                    {
                        Signs(m.cal, m.alarm, m.soon, m.moon);
                        await Grab($"{place}_{(music ? "musica" : "parada")}_{m.name}");
                    }
                }
                _media.Fake("", "", false);
                Signs(false, false, false, false);
            }
            _alarmHintForced = null;
            S.NotifyQuiet = quietWas;
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_QUIETLOOKTEST") == "1")
        {
            // the closed island in each of its everyday looks, at the top and on a side, filmed from the screen (pictures to draw
            // "Não perturbe" on; nothing saved, no notice sent)
            S.ClaudeShowInCompact = Environment.GetEnvironmentVariable("NOTCHY_QUIETLOOKNOCLAUDE") != "1";
            _clock.DontSave = true;
            S.LastSeenNotes = WhatsNew.Version; // (in memory: no news page over the island)
            _whatsNewPending = false;
            var dpiS = VisualTreeHelper.GetDpi(this);
            var wa = SystemParameters.WorkArea;
            await Task.Delay(7000);
            bool quietWas = S.NotifyQuiet;
            if (Environment.GetEnvironmentVariable("NOTCHY_QUIETLOOKON") == "1")
            {
                S.NotifyQuiet = true;
                UpdateBell();
                System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "quietlook.txt"), $"lua: {_quietShown} (notificações disponíveis: {_notices.Available})");
            }
            foreach (var place in new[] { IslandPlace.Top, IslandPlace.Right })
            {
                S.Place = place;
                ApplySettings();
                await Task.Delay(2500);
                var grab = place == IslandPlace.Top
                    ? new System.Drawing.Rectangle((int)((SystemParameters.PrimaryScreenWidth / 2 - 330) * dpiS.DpiScaleX), 0, (int)(660 * dpiS.DpiScaleX), (int)(90 * dpiS.DpiScaleY))
                    : new System.Drawing.Rectangle((int)((wa.Right - 300) * dpiS.DpiScaleX), (int)((wa.Top + wa.Height * SideCenterAt - 170) * dpiS.DpiScaleY), (int)(300 * dpiS.DpiScaleX), (int)(340 * dpiS.DpiScaleY));
                ClockTimer? tm = null;
                async Task Case(string name, Action setup)
                {
                    _forcedState = null;
                    _hoverActive = _clickOpened = _hoverRequested = false;
                    setup();
                    UpdateState();
                    await Task.Delay(2600);
                    using (var bmp = new System.Drawing.Bitmap(grab.Width, grab.Height))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(grab.Left, grab.Top, 0, 0, bmp.Size);
                        bmp.Save(System.IO.Path.Combine(folder, $"q_{place}_{name}.png"));
                    }
                    _claude.FakeWorking(false);
                    _media.Fake("", "", false);
                    _transfers.Fake = null;
                    PollTransfers();
                    _focus.Reset();
                    if (tm != null) { _clock.Remove(tm); tm = null; }
                    UpdateState();
                    await Task.Delay(2200);
                }
                await Case("1_parada", () => { });
                await Case("2_musica", () => _media.Fake("Waking up", "Teste", true));
                await Case("3_pausada", () => _media.Fake("Waking up", "Teste", false));
                await Case("4_claude", () => _claude.FakeWorking(true));
                await Case("5_claude_musica", () => { _claude.FakeWorking(true); _media.Fake("Waking up", "Teste", true); });
                await Case("6_musica_download", () =>
                {
                    _media.Fake("Waking up", "Teste", true);
                    _transfers.Fake = new TransferInfo(TransferKind.Download, "filme.mp4", 1, 0.42, 420_000_000, 1_000_000_000, 8_000_000, TimeSpan.FromSeconds(70));
                    PollTransfers();
                });
                await Case("7_foco", () => _focus.Start());
                await Case("8_timer", () => tm = _clock.Start(5 * 60, "☕ Café"));
                _alarmHintForced = (true, null);
                UpdateAlarmHint(force: true);
                await Case("9_alarme", () => { });
                await Case("9_alarme_musica", () => _media.Fake("Waking up", "Teste", true));
                _alarmHintForced = (true, "07:30");
                UpdateAlarmHint(force: true);
                await Case("9_alarme_logo", () => { });
                _alarmHintForced = null;
                UpdateAlarmHint(force: true);
                _forcedState = IslandState.Expanded;
                UpdateState();
                await Task.Delay(900);
                await Shot($"q_{place}_aberta");
                _forcedState = null;
                UpdateState();
                await Task.Delay(1500);
            }
            S.NotifyQuiet = quietWas;
            Application.Current.Shutdown();
            return;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_QUIETTEST") == "1")
        {
            // "Não perturbe" in the notifications' list: the pill off and on, and a notice that comes while it's on (in memory only: nothing saved)
            await Task.Delay(1500);
            bool was = S.NotifyQuiet;
            _notices.History.Clear();
            _notices.History.Add(new Notice(990101, "WhatsApp", "", "Bruno", "Chego em 10 minutos, pode descer", DateTime.Now, null, true));
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            OpenSubPage(Loc.T("notif.title"), NoticesPage);
            await Task.Delay(700);
            await Shot("20_quiet_off");
            S.NotifyQuiet = true;
            RefreshSubPage(NoticesPage);
            await Task.Delay(700);
            await Shot("21_quiet_on");
            _notices.History.Clear();
            RefreshSubPage(NoticesPage);
            await Task.Delay(700);
            await Shot("22_quiet_empty");
            CloseSubPage(false);
            _forcedState = null;
            UpdateState();
            await Task.Delay(700);
            bool wasEnabled = S.NotifyEnabled;
            S.NotifyEnabled = true;
            OnNotice(new Notice(990102, "WhatsApp", "", "Bruno", "Tô saindo", DateTime.Now, null, true));
            await Task.Delay(900);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "quiet.txt"), $"shown while quiet: {_noticeShown != null}, queued: {_noticeQueue.Count}");
            await Shot("23_quiet_arrived");
            S.NotifyEnabled = wasEnabled;
            S.NotifyQuiet = was;
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_EXPANDTEST") == "1")
        {
            await Task.Delay(1500);
            var now = DateTime.Now;
            _notices.History.Clear();
            _notices.History.AddRange(new[]
            {
                new Notice(990001, "Segurança do Windows", "", "Itens ignorados durante a verificação", "A verificação do Microsoft Defender Antivírus ignorou um item devido a configurações de exclusão ou de verificação de rede.", now, null, false),
                new Notice(990002, "Segurança do Windows", "", "Resultados da verificação do Microsoft Defender", "O Microsoft Defender Antivírus verificou seu dispositivo. Nenhuma ameaça foi encontrada.", now.AddSeconds(-5), null, false),
                new Notice(990003, "WhatsApp", "", "Bruno", "Oi! Chego aí umas 19h, mas antes passo no mercado. Precisa de alguma coisa? Pensei em levar pão, queijo e aquele suco de uva que você gosta.", now.AddMinutes(-2), null, true),
                new Notice(990004, "WhatsApp", "", "Bruno", "Tô saindo", now.AddMinutes(-3), null, true),
                new Notice(990005, "Discord", "", "João", "Bora jogar?", now.AddMinutes(-4), null, true),
            });
            static IEnumerable<T> FindVisuals<T>(DependencyObject o) where T : DependencyObject
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
                {
                    var c = VisualTreeHelper.GetChild(o, i);
                    if (c is T t) yield return t;
                    foreach (var d in FindVisuals<T>(c)) yield return d;
                }
            }
            Border RowOf(string title)
            {
                var tb = FindVisuals<TextBlock>(_subPage).First(t => t.Text == title);
                DependencyObject d = tb;
                while (d is not Border { Padding.Left: 8, Padding.Top: 6 }) d = VisualTreeHelper.GetParent(d);
                return (Border)d;
            }
            void Click(UIElement el, RoutedEvent ev) => el.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = ev });
            // (MouseUp, like a real click: it rises through the row, and each element on the way hears its left-button-up from where it began)
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            OpenSubPage(Loc.T("notif.title"), NoticesPage);
            await Task.Delay(700);
            await Shot("15_list");
            // every frame of the opening and the closing: the row's height and where its text is (no jumps, nothing moving sideways)
            var track = new System.Text.StringBuilder();
            async Task Track(string what, Border r)
            {
                var title = FindVisuals<TextBlock>(r).First();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var body = FindVisuals<TextBlock>(r).Skip(1).First();
                EventHandler tick = (_, _) => track.Append($"{what} {sw.ElapsedMilliseconds,4}ms  altura={r.ActualHeight:0.0}  texto.y={title.TranslatePoint(new Point(), r).Y:0.0}  corpo.h={body.ActualHeight:0.0}  corpo.op={body.Opacity:0.00}" + Environment.NewLine);
                CompositionTarget.Rendering += tick;
                Click(title, MouseUpEvent); // (the title opens and closes it)
                await Task.Delay(120);
                await Shot("15_" + what + "_meio");
                await Task.Delay(600);
                CompositionTarget.Rendering -= tick;
            }
            var defender = RowOf("Itens ignorados durante a verificação");
            await Track("abrir", defender);
            await Shot("15_open");
            await Track("fechar", defender);
            // a click on the text (not the title) goes to the app: the row stays one line
            Click(FindVisuals<TextBlock>(defender).Skip(1).First(), MouseUpEvent);
            await Task.Delay(500);
            track.Append($"clique no texto: altura={defender.ActualHeight:0.0} (fica fechada e vai para o app)" + Environment.NewLine);
            await Shot("15_closed");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "expand.txt"), track.ToString());
            _noticeOpenStacks.Add("WhatsApp" + "\n" + "Bruno"); // (the stack, opened)
            RefreshSubPage(NoticesPage);
            await Task.Delay(600);
            Click(FindVisuals<TextBlock>(RowOf(FindVisuals<TextBlock>(_subPage).First(t => t.Text.StartsWith("Oi! Chego")).Text)).First(), MouseUpEvent);
            await Task.Delay(600);
            foreach (var sv in FindVisuals<ScrollViewer>(_subPage)) sv.ScrollToEnd();
            await Task.Delay(300);
            await Shot("15_stack");
            CloseSubPage(animate: false);
            _noticeOpenRows.Clear();
            _forcedState = null;
            _hoverActive = _clickOpened = false;
            var (game, fsCards) = (S.GameMode, S.NotifyFullscreen); // (in memory only: never saved)
            S.GameMode = false;
            S.NotifyFullscreen = true;
            _hiddenForFullscreen = true; // (the card from the island: only over a full screen; else the pill under it)
            ApplyFullscreenHide();
            OnNotice(new Notice(990006, "Segurança do Windows", "", "Itens ignorados durante a verificação", "A verificação do Microsoft Defender Antivírus ignorou um item devido a configurações de exclusão ou de verificação de rede.", now, null, false));
            await Task.Delay(700);
            await Shot("15_card");
            SetNoticeCardOpen(true); // (what resting the mouse on it does)
            await Task.Delay(700);
            await Shot("15_card_open");
            EndNotice();
            _hiddenForFullscreen = false;
            (S.GameMode, S.NotifyFullscreen) = (game, fsCards);
            ApplyFullscreenHide();
            await Task.Delay(500);
            OnNotice(new Notice(990007, "Segurança do Windows", "", "Itens ignorados durante a verificação", "A verificação do Microsoft Defender Antivírus ignorou um item devido a configurações de exclusão ou de verificação de rede.", now, null, false));
            await Task.Delay(700);
            await Shot("15_pill");
            SetNoticeCardOpen(true);
            await Task.Delay(600);
            await Shot("15_pill_open");
        }

        // a notification under the open island: the pill, how it goes up with the island, dismissing; and clearing the downloads
        if (Environment.GetEnvironmentVariable("NOTCHY_PILLTEST") == "1")
        {
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Task.Delay(700);
            OnNotice(new Notice(999991, "WhatsApp", "", "Carlos", "Já chegou no trabalho?", DateTime.Now, null, false) { Accent = Color.FromRgb(0x25, 0xD3, 0x66) });
            OnNotice(new Notice(999992, "Discord", "", "João", "Bora jogar?", DateTime.Now, null, false) { Accent = Color.FromRgb(0x58, 0x65, 0xF2) });
            await Task.Delay(800);
            await Shot("14_pill");
            _forcedState = null;
            _hoverActive = _clickOpened = false;
            UpdateState();
            await Task.Delay(120);
            await Shot("14_merging");
            await Task.Delay(900);
            await Shot("14_card");
            DismissNotice();
            await Task.Delay(900);
            await Shot("14_next");
            // the mouse was on the card when it was dismissed: the island must not open
            OnNotice(new Notice(999994, "WhatsApp", "", "Carlos", "Oi", DateTime.Now, null, false) { Accent = Color.FromRgb(0x25, 0xD3, 0x66) });
            await Task.Delay(500);
            await Shot("14_line");
            _hoverActive = _hoverRequested = true;
            DismissNotice();
            await Task.Delay(700);
            string afterCard = $"{_state} hover={_hoverActive}";
            // a pill dismissed: the island stays open even with nothing asking for it, until the mouse has been back
            _forcedState = IslandState.Expanded;
            UpdateState();
            await Task.Delay(600);
            OnNotice(new Notice(999993, "WhatsApp", "", "Carlos", "Oi", DateTime.Now, null, false) { Accent = Color.FromRgb(0x25, 0xD3, 0x66) });
            await Task.Delay(500);
            DismissNotice();
            _forcedState = null;
            _hoverActive = _clickOpened = false;
            UpdateState();
            await Task.Delay(800);
            string held = $"{_state} hold={_holdOpenAfterPill} pill={_noticePill.Visibility}";
            _holdOpenAfterPill = false;
            UpdateState();
            await Task.Delay(800);
            string musicBefore = $"{_state} {_compactMode} tocando={_media.IsPlaying}";
            OnNotice(new Notice(999995, "WhatsApp", "", "Carlos", "Com música", DateTime.Now, null, false) { Accent = Color.FromRgb(0x25, 0xD3, 0x66) });
            await Task.Delay(700);
            await Shot("14_music");
            string musicDuring = $"{_state} {_compactMode} napilula={_noticeInPill}";
            DismissNotice();
            await Task.Delay(500);
            string musicAfter = $"{_state} {_compactMode} segura={_holdOpenAfterPill}";
            // the activity ends with the pill on screen: up it goes, as the card
            OnNotice(new Notice(999996, "WhatsApp", "", "Carlos", "Acabou", DateTime.Now, null, false) { Accent = Color.FromRgb(0x25, 0xD3, 0x66) });
            await Task.Delay(400);
            string endBefore = $"{_state} {_compactMode} napilula={_noticeInPill}";
            _testIslandNotBusy = true;
            await Task.Delay(480);
            await Shot("14_morph_up");
            await Task.Delay(800);
            await Shot("14_morph_card");
            string endAfter = $"{_state} {_compactMode} napilula={_noticeInPill} transiente={_transient} ilha={Island.ActualWidth:0}x{Island.ActualHeight:0}";
            _testIslandNotBusy = false; // the activity is back: the card goes down as a pill
            await Task.Delay(420);
            await Shot("14_morph_down");
            await Task.Delay(800);
            await Shot("14_morph_pill");
            string backAfter = $"{_state} {_compactMode} napilula={_noticeInPill} transiente={_transient} forma={_noticePill.Height:0}/{_pillMove.Y:0}";
            DismissNotice();
            await Task.Delay(400);
            System.IO.File.WriteAllLines(System.IO.Path.Combine(folder, "music.txt"), new[] { "antes: " + musicBefore, "durante: " + musicDuring, "depois: " + musicAfter, "pilula antes de acabar: " + endBefore, "depois de acabar: " + endAfter, "atividade voltou: " + backAfter });
            _holdOpenAfterPill = true;
            Island_MouseEnter(Island, null!);
            string back = $"depois de voltar: hold={_holdOpenAfterPill} hover={_hoverActive}";
            _hoverTimer.Stop();
            _hoverRequested = false;
            Collapse();
            await Task.Delay(500);
            System.IO.File.WriteAllLines(System.IO.Path.Combine(folder, "pill.txt"), new[] { "cartao dispensado: " + afterCard, "pilula dispensada: " + held, back, "fechou: " + _state });
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Downloads, false);
            var entries = Enumerable.Range(1, 10).Select(i => new DownloadEntry($@"C:\teste\arquivo{i}.pdf", i * 1234567, DateTime.UtcNow)).ToList();
            BuildDownloadsTab(null, new List<DownloadFile>(), entries);
            await Task.Delay(700);
            await Shot("14_dl_list");
            _dlCleared = new List<DownloadEntry>();
            BuildDownloadsTab(null, new List<DownloadFile>(), new List<DownloadEntry>());
            await Task.Delay(500);
            await Shot("14_dl_undo");
            _dlCleared = null;
            _forcedState = null;
        }

        // weather: the home card and the "‹ Clima" sub-page (real data: Windows location + Open-Meteo)
        if (Environment.GetEnvironmentVariable("NOTCHY_WEATHERTEST") == "1")
        {
            await _weather.RefreshAsync(force: true);
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Home, false);
            await Shot("12_home");
            OpenSubPage(Loc.T("weather.title"), WeatherPage);
            await Shot("12_weather");
            await Shot("12_weather_place");
            RefreshWeatherNow();
            await Shot("12_refresh_busy");
            for (int i = 0; i < 60 && _weatherRefreshing; i++) await Task.Delay(250);
            await Shot("12_refresh_done");
            await Task.Delay(2500);
            await Shot("12_refresh_idle");
            OpenCityPage();
            _cityBox!.Text = "Alagoinha";
            for (int i = 0; i < 40 && (_cityResults?.Children.Count ?? 0) < 2; i++) await Task.Delay(500);
            await Task.Delay(400);
            await Shot("12_weather_city");
            (_cityResults?.Parent as ScrollViewer)?.ScrollToEnd();
            await Task.Delay(100);
            await Shot("12_weather_city_scrolled");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "city.txt"),
                $"results={_cityResults?.Children.Count} box='{_cityBox?.Text}' sub={_subHeight} editing={_cityEditing} timer={_citySearch?.IsEnabled}");
            SubPageBack();
            await Shot("12_weather_back");
            CloseSubPage(animate: false);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "weather.txt"),
                $"problem={_weather.Problem} city={_weather.Current?.City} temp={_weather.Current?.Temp} sky={_weather.Current?.Sky}");
        }

        // marking several files (in memory only: nothing is saved to the shelf or the history)
        if (Environment.GetEnvironmentVariable("NOTCHY_SELTEST") == "1")
        {
            _forcedState = IslandState.Expanded;
            UpdateState();
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "notchy-seltest");
            System.IO.Directory.CreateDirectory(dir);
            var names = new[] { "aula.mp4", "musica.mp3", "foto.png", "contrato.pdf", "projeto.zip", "setup.exe", "dados.bin" };
            var fake = names.Select(n => System.IO.Path.Combine(dir, n)).ToList();
            foreach (var f in fake) System.IO.File.WriteAllText(f, "x");
            _shelf.Clear();
            _shelf.AddRange(fake);
            SelectTab(Tab.Shelf, false);
            RenderShelf();
            await Shot("11_shelf");
            _shelfSel.Marked.Add(fake[0]);
            _shelfSel.Marked.Add(fake[2]);
            _shelfSel.Sync();
            await Shot("11_shelf_marked");
            _shelfSel.SetMode(true);
            _shelfSel.Marked.Add(fake[1]);
            _shelfSel.Sync();
            await Shot("11_shelf_mode");
            _shelfSel.Reset();

            SelectTab(Tab.Downloads, false);
            BuildDownloadsTab(null, new List<DownloadFile>(), fake.Select(f => new DownloadEntry(f, 1234567, DateTime.UtcNow)).ToList());
            UpdateSelChrome();
            await Shot("11_dl");
            _dlSel.Marked.Add(fake[0]);
            _dlSel.Marked.Add(fake[2]);
            _dlSel.Sync();
            await Shot("11_dl_marked");
            _dlSel.SetMode(true);
            _dlSel.Marked.Add(fake[1]);
            _dlSel.Sync();
            await Shot("11_dl_mode");
            _dlSel.Reset();
            _shelf.Clear();
            SelectTab(Tab.Focus, false);
            await Shot("11_focus");
            SelectTab(Tab.Home, false);
            await Shot("11_home");

            // the pictures of the news
            SelectTab(Tab.News, false);
            _newsManual = true;
            for (int i = 0; i < WhatsNew.Highlights.Length; i++)
            {
                ShowNewsCard(i, animate: false);
                await Task.Delay(1000);
                await Shot("13_news" + i);
            }
            SelectTab(Tab.Home, false);

            // the bell on the closed island
            _forcedState = IslandState.Idle;
            UpdateState();
            _alarmHintForced = (true, null);
            UpdateAlarmHint();
            await Shot("12_idle_bell");
            _alarmHintForced = (true, FormatClock(DateTime.Now.AddMinutes(8)));
            UpdateAlarmHint();
            await Shot("12_idle_soon");
            _forcedState = IslandState.Compact;
            _compactMode = CompactMode.Music;
            ConfigureCompact();
            UpdateState();
            _alarmHintForced = (true, null);
            UpdateAlarmHint();
            await Shot("12_music_bell");
            _alarmHintForced = (true, FormatClock(DateTime.Now.AddMinutes(8)));
            UpdateAlarmHint();
            await Shot("12_music_soon");
            _alarmHintForced = null;
            _forcedState = IslandState.Expanded;
            UpdateState();
        }

        // menus inside the open island: the output sub-page and the ••• pills
        if (Environment.GetEnvironmentVariable("NOTCHY_MENUTEST") == "1")
        {
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Music, false);
            await Shot("10_music");
            OpenOutputSubPage();
            await Shot("10_output_sub");
            CloseSubPage(animate: true);
            await Shot("10_back");
            SetMoreOpen(true);
            await Shot("10_more");
            SetMoreOpen(false);
            await Task.Delay(500);
            await Shot("10_more_closed");
            await OpenQueueAsync();
            await Shot("10_queue");
            CloseQueue();

            // the tray menu, drawn on its own
            TrayMenu.ShowAtCursor();
            await Task.Delay(700);
            foreach (Window w in Application.Current.Windows)
            {
                if (w is not TrayMenu tm || tm.Content is not FrameworkElement tc) continue;
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)tc.ActualWidth * 2, (int)tc.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x24)), null, new Rect(0, 0, tc.ActualWidth, tc.ActualHeight));
                rtb.Render(dv);
                rtb.Render(tc);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using (var fs = System.IO.File.Create(System.IO.Path.Combine(folder, "10_tray.png"))) enc.Save(fs);
                tm.Close();
            }
        }

        // volume / brightness: the filling island, the device button, the output list, mute and brightness
        if (Environment.GetEnvironmentVariable("NOTCHY_VOLTEST") == "1")
        {
            _forcedState = IslandState.Volume;
            ShowVolumeLevel(0.62, false);
            UpdateState();
            await Shot("9_vol");
            _levelHover = true;
            await Shot("9_vol_hover");
            SetDeviceListOpen(true);
            await Shot("9_vol_list");
            SetDeviceListOpen(false);
            _levelHover = false;
            ShowVolumeLevel(0.62, true);
            await Shot("9_vol_mute");
            _levelKind = LevelKind.Brightness;
            _levelTarget = 0.85;
            _levelMuted = false;
            await Shot("9_bright");
            _levelKind = LevelKind.Volume;
            _forcedState = null;
        }

        _claude.Inject("""{"hook_event_name":"Notification","session_id":"demo","message":"Claude needs your permission to use Bash"}""");
        _forcedState = null;
        UpdateState();
        await Shot("3_attention");

        _claude.Inject("""{"hook_event_name":"Stop","session_id":"demo"}""");
        await Shot("4_done");

        _forcedState = IslandState.Expanded;
        UpdateState();
        SelectTab(Tab.Claude, true);
        await Shot("5_claude_after");

        if (Environment.GetEnvironmentVariable("NOTCHY_CHATTEST") == "1")
        {
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Chat, false);
            SetContext(new CapturedText("A ilha dinâmica é a área em forma de pílula no topo da tela que mostra música, timers e alertas.", "Teste", IntPtr.Zero, true));
            await Shot("7_chat_context");
            RunChatAction("explain", "");
            await Task.Delay(2500);
            await Shot("7_chat_streaming");
            for (int i = 0; i < 60 && _runner!.Busy; i++) await Task.Delay(500);
            await Shot("7_chat_answer");
            if (S.ChatUseGemini)
            {
                RunChatAction("ask", "E o que mais?"); // a follow-up: the earlier messages go along
                await Task.Delay(300);
                for (int i = 0; i < 60 && _runner!.Busy; i++) await Task.Delay(250);
                await Shot("7_chat_followup");
                _ctxText = null;
                _ctxImage = System.IO.Path.Combine(folder, "7_chat_context.png");
                _ctxChangedSinceAnswer = true;
                RunChatAction("explain", "");
                await Task.Delay(300);
                for (int i = 0; i < 60 && _runner!.Busy; i++) await Task.Delay(250);
                await Shot("7_chat_image");
            }
        }

        settings:
        var sw = new SettingsWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = 100, Top = 100 };
        sw.Show();
        void RenderSettings(string name)
        {
            var root = (FrameworkElement)sw.Content;
            var bounds = VisualTreeHelper.GetDescendantBounds(root);
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)sw.ActualWidth, (int)sw.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var host = new DrawingVisual();
            using (var dc = host.RenderOpen())
                dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                    null, new Rect(0, 0, sw.ActualWidth, sw.ActualHeight));
            rtb.Render(host);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using var fs = System.IO.File.Create(System.IO.Path.Combine(folder, "6_settings_" + name + ".png"));
            enc.Save(fs);
        }
        foreach (var page in !string.IsNullOrEmpty(settingsOnly) ? settingsOnly.Split(',') : new[] { "general", "look", "notif", "sounds", "music", "calendar", "clock", "focus", "files", "clip", "notes", "claude", "chat", "about" })
        {
            sw.ShowPage(page);
            await Task.Delay(700);
            RenderSettings(page);
            if (page != "notes") continue;
            sw.ScrollPageTo(600); // (the shortcut and the folder, further down)
            await Task.Delay(300);
            RenderSettings("notes_end");
        }
        // Chat: the Claude Code pill as it really is, then waiting in the browser and signed in (no sign-in started)
        if (Environment.GetEnvironmentVariable("NOTCHY_LOGINTEST") == "1")
        {
            sw.ShowPage("chat");
            await Task.Delay(3000);
            RenderSettings("chat_real");
            sw.TestLogin?.Invoke("wait");
            await Task.Delay(500);
            RenderSettings("chat_wait");
            sw.TestLogin?.Invoke("ok");
            await Task.Delay(300);
            RenderSettings("chat_ok");
        }
        // text fields: the page's last one focused (outline and glow in the page's colour)
        if (Environment.GetEnvironmentVariable("NOTCHY_FIELDTEST") == "1")
        {
            sw.Activate();
            foreach (var page in new[] { "clip", "calendar" })
            {
                sw.ShowPage(page);
                await Task.Delay(700);
                sw.TestFocusField();
                await Task.Delay(400);
                RenderSettings(page + "_focus");
            }
            // the apps under "Por aplicativo", with their icons
            sw.ShowPage("notif");
            await Task.Delay(700);
            sw.ScrollPageTo(420);
            await Task.Delay(300);
            RenderSettings("notif_apps");
            Application.Current.Shutdown();
            return;
        }
        // Sobre → Backup: the self-check, the export panel, a file read for import. Nothing is applied or saved.
        if (Environment.GetEnvironmentVariable("NOTCHY_BACKUPTEST") == "1")
        {
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "backup.txt"), SettingsBackup.SelfCheck() + NotesBackup.SelfCheck(folder));
            NotesStore.Folder = System.IO.Path.Combine(folder, "nb-a"); // (never the user's notes)
            var other = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(S))!;
            other.Size = S.Size == IslandSize.Large ? IslandSize.Compact : IslandSize.Large;
            other.EyeColor = S.EyeColor == "#C4B0FF" ? "#FFFFFF" : "#C4B0FF";
            other.GlowLevel = (S.GlowLevel + 1) % 4;
            other.FocusMinutes = S.FocusMinutes + 5;
            other.CaptureHotkey = "Ctrl+Shift+S";
            var file = System.IO.Path.Combine(folder, "Notchy-config-teste" + SettingsBackup.Extension);
            System.IO.File.WriteAllText(file, SettingsBackup.Export(SettingsBackup.Groups.Select(g => g.Key), other, new[] { new Alarm { Hour = 6, Minute = 45 } }));
            NotesStore.Folder = System.IO.Path.Combine(folder, "nb-vazia");
            sw.ShowPage("about");
            await Task.Delay(700);
            sw.TestBackup(true);
            await Task.Delay(600);
            sw.ScrollPageTo(230);
            await Task.Delay(300);
            RenderSettings("backup_export");
            sw.TestBackup(false, file, "look");
            await Task.Delay(600);
            sw.ScrollPageTo(330);
            await Task.Delay(300);
            RenderSettings("backup_import");
            sw.TestBackup(false, file, "notes");
            await Task.Delay(600);
            sw.ScrollPageTo(900);
            await Task.Delay(300);
            RenderSettings("backup_notes");
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "bad.notchy"), "{ nada }");
            sw.TestBackup(false, System.IO.Path.Combine(folder, "bad.notchy"));
            await Task.Delay(500);
            sw.ScrollPageTo(230);
            await Task.Delay(300);
            RenderSettings("backup_bad");
            sw.TestBackupDone(9);
            await Task.Delay(500);
            RenderSettings("backup_done");
            Application.Current.Shutdown();
            return;
        }
        // dangerous rows: on alert (eyes red and wide, outline full), half drained, then cancelled (eyes sigh). Never confirmed.
        if (Environment.GetEnvironmentVariable("NOTCHY_CONFIRMTEST") == "1")
        {
            foreach (var (page, title) in new[] { ("about", Loc.T("s.ab.reset")), ("clip", Loc.T("s.cl.clear")) })
            {
                sw.ShowPage(page);
                await Task.Delay(700);
                if (page == "clip") { sw.ScrollPageTo(400); await Task.Delay(300); }
                sw.TestConfirm(title, true);
                await Task.Delay(350);
                RenderSettings(page + "_alert");
                await Task.Delay(2200);
                RenderSettings(page + "_half");
                sw.TestConfirm(title, false);
                await Task.Delay(120);
                RenderSettings(page + "_sigh");
                await Task.Delay(600);
                RenderSettings(page + "_back");
            }
            Application.Current.Shutdown();
            return;
        }
        // scrolled down: the page must pass under the window's buttons' band, not through the buttons
        sw.ShowPage("look");
        await Task.Delay(500);
        sw.ScrollPageTo(140);
        await Task.Delay(300);
        RenderSettings("look_scrolled");
        System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "mask.txt"), sw.TestScrollMask());
        sw.ShowPage("calendar");
        await Task.Delay(500);
        sw.TestExtWizard("google");
        await Task.Delay(300);
        sw.ScrollPageTo(330);
        await Task.Delay(300);
        RenderSettings("calendar_wizard");
        sw.TestExtWizard("samsung");
        await Task.Delay(300);
        sw.ScrollPageTo(330);
        await Task.Delay(300);
        RenderSettings("calendar_wizard_samsung");
        if (Environment.GetEnvironmentVariable("NOTCHY_HOTKEYTEST") == "1")
        {
            // the shortcut: recorded with real keys through the field, then Win + V taken from Windows
            string hlog = System.IO.Path.Combine(folder, "hotkey.txt");
            void HCheck(string what, bool ok, string got) => System.IO.File.AppendAllText(hlog, $"{(ok ? "ok  " : "ERRO")} {what}: {got}" + Environment.NewLine);
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
            void Keys(params byte[] vks)
            {
                foreach (var k in vks) keybd_event(k, 0, 0, UIntPtr.Zero);
                for (int i = vks.Length - 1; i >= 0; i--) keybd_event(vks[i], 0, 2, UIntPtr.Zero);
            }
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
            static bool GetAsyncKeyStateWin() => GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0;
            string saved = S.ClipHotkey;
            sw.ShowPage("clip");
            sw.Activate();
            await Task.Delay(700);
            RenderSettings("hk_1_idle");
            var rec = TestFind<Button>((DependencyObject)sw.Content, b => b.Content is TextBlock { Text: var t } && t == Loc.T("s.cl.key.rec"));
            rec?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Task.Delay(300);
            keybd_event(0x11, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 0, UIntPtr.Zero);
            await Task.Delay(300);
            RenderSettings("hk_2_holding");
            keybd_event(0x4B, 0, 0, UIntPtr.Zero); keybd_event(0x4B, 0, 2, UIntPtr.Zero);
            keybd_event(0x12, 0, 2, UIntPtr.Zero); keybd_event(0x11, 0, 2, UIntPtr.Zero);
            await Task.Delay(500);
            RenderSettings("hk_3_recorded");
            HCheck("gravar Ctrl + Alt + K", S.ClipHotkey == "Ctrl+Alt+K" && !_clip.HotkeyTaken, S.ClipHotkey);
            Collapse();
            await Task.Delay(500);
            Keys(0x11, 0x12, 0x4B);
            await Task.Delay(900);
            HCheck("Ctrl + Alt + K abre a aba", _clipKeys && _tab == Tab.Clip, $"{_state} {_tab} teclado {_clipKeys}");
            if (_clipKeys) EndClipKeys();
            await Task.Delay(500);

            S.ClipHotkey = "Win+V";
            _clip.SetHotkey(S.ClipHotkey, force: true);
            await Task.Delay(300);
            Keys(0x5B, 0x56);
            await Task.Delay(900);
            HCheck("Win + V abre o Notchy no lugar do Windows", _clipKeys && _tab == Tab.Clip && !_clip.HotkeyTaken, $"{_state} {_tab} teclado {_clipKeys}");
            HCheck("Win não fica preso depois", GetAsyncKeyStateWin() == false, "");
            if (_clipKeys) EndClipKeys();
            await Task.Delay(500);

            S.ClipHotkey = saved;
            AppSettings.Commit();
            _clip.SetHotkey(saved, force: true);
            HCheck("de volta ao atalho de antes", !_clip.HotkeyTaken, saved);
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_ANIM2TEST") == "1")
        {
            // 13 · the sidebar's highlight slides; 14 · the search results come in
            sw.ShowPage("general");
            await Task.Delay(600);
            double y0 = sw.TestSideMarkY();
            sw.ShowPage("files");
            await Task.Delay(90);
            double yMid = sw.TestSideMarkY();
            RenderSettings("b13_side_mid");
            await Task.Delay(500);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "anim2.txt"),
                $"{(yMid > y0 + 1 && yMid < sw.TestSideMarkY() - 1 ? "ok  " : "ERRO")} Configurações: destaque da barra lateral desliza: {y0:0} → {yMid:0} → {sw.TestSideMarkY():0}" + Environment.NewLine);
            RenderSettings("b13_side_after");
            sw.ShowPage("calendar"); // (back where the next test expects it)
            await Task.Delay(500);
        }
        if (Environment.GetEnvironmentVariable("NOTCHY_ANIMTEST") == "1")
        {
            // 5 · a step of the wizard: the rows glide instead of jumping
            sw.TestExtWizard("google");
            await Task.Delay(70);
            RenderSettings("glide_mid");
            bool glide = sw.TestAnyMoving();
            await Task.Delay(450);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, "anim.txt"),
                $"{(glide && !sw.TestAnyMoving() ? "ok  " : "ERRO")} Configurações: linhas deslizam ao mudar: no meio {glide}" + Environment.NewLine);
        }

        Application.Current.Shutdown();
    }
#endif
}
