using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Notchy;

/// <summary>
/// Extra island features: the separate Claude "pod", background blur, lively eyes,
/// scroll-to-change-volume, the file shelf and battery alerts.
/// </summary>
public partial class MainWindow
{
    private static readonly Color ShelfColor = Color.FromRgb(0x6E, 0xE7, 0xC4);

    // blur
    private BackdropWindow? _backdrop;
    private int _blurSyncCount;

    // pod
    private readonly TranslateTransform _podSlide = new();
    private bool _podShown, _podAttentionAnim, _podHappy;
    private DateTime _podDoneUntil = DateTime.MinValue;

    // eyes
    private DateTime _happyUntil = DateTime.MinValue;
    private bool _happyShown;


    // battery
    private bool _batteryCharging;
    private bool? _lastOnline;
    private bool _lowWarned;

    // shelf
    private readonly List<string> _shelf = new();
    private static readonly string ShelfFile = Path.Combine(AppSettings.Folder, "shelf.json");
    private bool _dragOver, _draggingOut;
    private DateTime _dragLast;

    private void InitExtras()
    {
        var group = (TransformGroup)ClaudePod.RenderTransform;
        group.Children.Add(_podSlide);
        _shelfSel.AfterDrag = () =>
        {
            if (_shelf.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p)) == 0) return; // moved away: off the shelf
            SaveShelf();
            RenderShelf();
        };
        LoadShelf();
        RenderShelf();
        _claude.ShelfFiles += files => { SelectTab(Tab.Shelf, animate: _state == IslandState.Expanded); AddToShelf(files); };
        if (ShelfSend.Pending is { } pending)
        {
            ShelfSend.Pending = null;
            Dispatcher.BeginInvoke(() => { SelectTab(Tab.Shelf, false); AddToShelf(pending); }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

    }

    private void ApplyExtrasSettings()
    {
        if (_nav.TryGetValue(Tab.Shelf, out var n))
            n.button.Visibility = S.ShelfEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (!S.ShelfEnabled && _tab == Tab.Shelf) SelectTab(Tab.Home, animate: false);
        ApplyClipSettings();

        ApplyTransferSettings();
        ClaudePod.Height = OnSide ? SidePodThickness : 34 + _topHidden; // (on a side, turned: its thickness)
        BuildPodOutline();
        if (!S.ClaudePod && _podShown && _podKind == PodKind.Claude) HidePod();
        PodScale.ScaleX = PodScale.ScaleY = _podShown ? S.SizeScale : PodScale.ScaleX;
        UpdatePodPosition();

        UpdateBlur();
        UpdateEyeColor();
        if (!S.LivelyEyes)
        {
            EyesSleep.ScaleY = 1;
            SetHappy(false);
        }
    }

    /// <summary>Called every frame from OnFrame.</summary>
    private void UpdateExtrasFrame()
    {
        if (!_introActive) UpdateLivelyEyes();
        UpdateIslandFaceGate();
        UpdatePod();

        if (_happyShown && DateTime.Now > _happyUntil) SetHappy(false);

        if (_dragOver && (DateTime.Now - _dragLast).TotalMilliseconds > 350)
        {
            _dragOver = false;
            ShelfDropZone.Background = new SolidColorBrush(Color.FromArgb(0x0D, 255, 255, 255));
            UpdateState();
        }

        if (_slowTick && _tick % 60 == 30) CheckBattery();
    }

    // =====================================================================================
    // blur
    // =====================================================================================

    private bool ShadowActive => S.IslandShadow;

    private void UpdateBlur()
    {
        bool want = S.BlurEnabled || ShadowActive;
        if (want)
        {
            if (_backdrop == null)
            {
                _backdrop = new BackdropWindow();
                SyncBlur();
            }
            _backdrop.Configure(S.BlurEnabled, S.BlurIntensity, S.BlurTint, ShadowActive);
        }
        else if (_backdrop != null)
        {
            _backdrop.Close();
            _backdrop = null;
            SyncBlur();
        }

        if (S.BlurEnabled)
        {
            // the glass itself is the background: no black bar, just enough alpha to stay hoverable
            var clear = new SolidColorBrush(Color.FromArgb(0x02, 0, 0, 0));
            Island.Background = clear;
            ClaudePod.Background = clear;
            DownloadPod.Background = clear;
        }
    }

    private void OnRenderingSyncBlur(object? sender, EventArgs e) => UpdateBlurRegion();

    private bool _blurSyncing;

    /// <summary>
    /// The glass follows every rendered frame while the island moves, and the ~32 Hz tick at rest: a Rendering handler
    /// alone keeps WPF redrawing the whole window every refresh, forever (heavy on some GPUs: Intel Arc).
    /// </summary>
    private void SyncBlur()
    {
        bool want = _backdrop != null && _vsync;
        if (want == _blurSyncing) return;
        _blurSyncing = want;
        if (want) CompositionTarget.Rendering += OnRenderingSyncBlur;
        else CompositionTarget.Rendering -= OnRenderingSyncBlur;
    }

    /// <summary>Keeps the composition blur/shadow shapes exactly under the island and the Claude pod.</summary>
    private void UpdateBlurRegion()
    {
        if (_backdrop == null || _backdrop.Hwnd == IntPtr.Zero) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        _backdrop.SetBounds(new Int32Rect((int)Math.Round(Left * dpi.DpiScaleX), (int)Math.Round(Top * dpi.DpiScaleY),
            (int)Math.Round(Width * dpi.DpiScaleX), (int)Math.Round(Height * dpi.DpiScaleY)), _hwnd);
        if (++_blurSyncCount % 240 == 0) _backdrop.KeepBelow(_hwnd);
        bool islandShown = Island.Visibility == Visibility.Visible && Opacity > 0.01; // (also true for a notification card over a full-screen game; not while the capture has the island step aside)
        bool show = !_hiddenForFullscreen && islandShown;

        (Rect r, double radius) Px(FrameworkElement el, double cornerRadius)
        {
            if (el.ActualWidth <= 0) return (Rect.Empty, 0);
            var b = el.TransformToAncestor(this).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
            double k = b.Width / el.ActualWidth;
            return (new Rect(b.X * dpi.DpiScaleX, b.Y * dpi.DpiScaleY, b.Width * dpi.DpiScaleX, b.Height * dpi.DpiScaleY),
                cornerRadius * k * dpi.DpiScaleX);
        }

        // an island pulled all the way up (while a bubble takes its place) has nothing on screen: no blur, no shadow
        bool islandOnScreen = (OnSide ? Island.ActualWidth : Island.ActualHeight - _topHidden) > 0.5;
        var island = islandShown && islandOnScreen ? Px(Island, Math.Max(Island.CornerRadius.TopLeft, Island.CornerRadius.TopRight)) : (new Rect(), 0);
        island.Item1 = GlueToEdge(island.Item1, island.Item2);
        bool podVisible = show && ClaudePod.Visibility == Visibility.Visible;
        var pod = podVisible ? Px(ClaudePod, Math.Max(ClaudePod.CornerRadius.TopLeft, ClaudePod.CornerRadius.BottomRight)) : (new Rect(), 0);
        bool dlVisible = show && DownloadPod.Visibility == Visibility.Visible;
        var dl = dlVisible ? Px(DownloadPod, Math.Max(DownloadPod.CornerRadius.TopLeft, DownloadPod.CornerRadius.BottomRight)) : (new Rect(), 0);
        double podOpacity = podVisible ? ClaudePod.Opacity : 0, dlOpacity = dlVisible ? DownloadPod.Opacity : 0;
        pod.Item1 = GlueToEdge(pod.Item1, pod.Item2);
        dl.Item1 = GlueToEdge(dl.Item1, dl.Item2);
        // the notification pill under the island has the same glass, its own (the bubbles may both be out)
        bool pillVisible = show && _noticePill.Visibility == Visibility.Visible;
        var pill = pillVisible ? Px(_noticePill, PillRadius) : (new Rect(), 0);
        bool musicPill = show && _quickPillOn;
        var music = musicPill ? Px(_quickPillBody, Math.Max(_quickPillBody.CornerRadius.TopLeft, _quickPillBody.CornerRadius.TopRight)) : (new Rect(), 0);
        music.Item1 = GlueToEdge(music.Item1, music.Item2);
        _backdrop.Update(island.Item1, island.Item2, pod.Item1, pod.Item2, podOpacity,
            dl.Item1, dl.Item2, dlOpacity, pill.Item1, pill.Item2, pillVisible ? _noticePill.Opacity : 0,
            music.Item1, music.Item2, musicPill ? _quickPill.Opacity : 0);
    }

    /// <summary>On a side, a glass shape glued to the edge runs past it by its radius: only the inner corners are round.</summary>
    private Rect GlueToEdge(Rect g, double radius) =>
        !OnSide || g.IsEmpty ? g : PlaceRight ? new Rect(g.X, g.Y, g.Width + radius, g.Height) : new Rect(g.X - radius, g.Y, g.Width + radius, g.Height);

    // =====================================================================================
    // eyes
    // =====================================================================================

    private static Color ParseColor(string hex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch
        {
            return Colors.White;
        }
    }

    private static Color Soften(Color c) => Color.FromRgb(
        (byte)(c.R + (255 - c.R) * 0.3), (byte)(c.G + (255 - c.G) * 0.3), (byte)(c.B + (255 - c.B) * 0.3));

    private void UpdateEyeColor()
    {
        // the opening animation colours the eyes itself, and keeps its colour while the eyes fade out
        if (_introActive || DateTime.Now < _eyeColorHoldUntil) return;
        var c = _claude.Active;
        bool music = _media.HasSession && !string.IsNullOrEmpty(_media.Title);
        Color color;
        if (c?.NeedsAttention == true && S.ClaudeShowInCompact) color = ClaudeColor;
        else if (!S.EyesUseAlbumColor) color = ParseColor(S.EyeColor);
        else if (music && !_media.IsPlaying) color = Soften(Bright(_musicAccent));
        else if (music) color = Bright(_musicAccent);
        else color = Colors.White;

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        EyeL.Fill = EyeR.Fill = EyeL2.Fill = EyeR2.Fill = brush;
        HappyL.Stroke = HappyR.Stroke = brush;
        EyesGlow.Color = color;
        EyesGlow.Opacity = color == Colors.White ? 0.25 : 0.95;
    }

    /// <summary>^^ eyes for a moment (Claude finished, focus finished...).</summary>
    private void Happy()
    {
        FaceReact(Mood.Happy, 1.8);
        if (!S.LivelyEyes) return;
        _happyUntil = DateTime.Now.AddSeconds(2.8);
        SetHappy(true);
    }

    /// <summary>No mouse or keyboard input for 90 s: the eyes may doze off.</summary>
    private static bool UserAway => Native.IdleSeconds() > 90;

    private void SetHappy(bool on)
    {
        if (_happyShown == on) return;
        _happyShown = on;
        FlipEyes(on, EyeL, EyeR, HappyL, HappyR);
    }

    private void UpdateLivelyEyes()
    {
        Native.GetCursorPos(out var p);

        if (!S.LivelyEyes)
        {
            PauseBlinking(false);
            if (_state == IslandState.Idle && _slowTick) MaybeGlance();
            return;
        }

        // sleepy after 90 s without using the mouse or keyboard (and nothing going on)
        bool sleepy = UserAway && !_media.IsPlaying &&
                      _claude.Active?.IsWorking != true && !_focus.Running && !_happyShown;
        double targetScale = sleepy ? 0.28 : 1;
        PauseBlinking(sleepy); // closed eyes don't blink
        if (Math.Abs(EyesSleep.ScaleY - targetScale) > 0.005)
            EyesSleep.ScaleY += (targetScale - EyesSleep.ScaleY) * Ease(sleepy ? 0.03 : 0.25);

        if (_state != IslandState.Idle || !IdleEyes.IsVisible) return;

        // follow the mouse
        Point center;
        try
        {
            center = IdleEyes.PointToScreen(new Point(IdleEyes.ActualWidth / 2, IdleEyes.ActualHeight / 2));
        }
        catch
        {
            return;
        }
        double dx = p.X - center.X, dy = p.Y - center.Y;
        double tx = sleepy ? 0 : Math.Clamp(dx / 320, -1, 1) * 3.4;
        double ty = sleepy ? 1 : Math.Clamp(dy / 320, -1, 1) * 1.8;
        if (_noticeInPill && _noticeCode != null) (tx, ty) = (0, 3); // (down, at the code under it)
        if (EyesLook.HasAnimatedProperties)
        {
            EyesLook.BeginAnimation(TranslateTransform.XProperty, null);
            EyesLook.BeginAnimation(TranslateTransform.YProperty, null);
        }
        double ek = Ease(0.16);
        // (snapped once close: an easing that only gets closer moved them by fractions of a pixel every tick, forever)
        if (Math.Abs(tx - EyesLook.X) > 0.02) EyesLook.X += (tx - EyesLook.X) * ek;
        else if (EyesLook.X != tx) EyesLook.X = tx;
        if (Math.Abs(ty - EyesLook.Y) > 0.02) EyesLook.Y += (ty - EyesLook.Y) * ek;
        else if (EyesLook.Y != ty) EyesLook.Y = ty;
    }

    // =====================================================================================
    // separate Claude island ("pod")
    // =====================================================================================

    /// <summary>Someone wants the bubble: Claude first, else the focus timer (MainWindow.FocusPod.cs).</summary>
    private bool PodWanted(bool includeDone = true) => ClaudePodWanted(includeDone) || FocusPodWanted();

    private bool ClaudePodWanted(bool includeDone = true)
    {
        if (!S.ClaudePod || !S.ClaudeShowInCompact || _hiddenForFullscreen) return false;
        if (_state != IslandState.Compact || _compactMode != CompactMode.Music) return false;
        var c = _claude.Active;
        return (c != null && (c.IsWorking || c.NeedsAttention)) || (includeDone && DateTime.Now < _podDoneUntil);
    }

    private void UpdatePodPosition()
    {
        if (_podMorphing) return;
        double scale = S.SizeScale;
        double islandW = IslandSpan * scale; // (on a side: its height, the bubble goes above it)
        const double podW = 70, gap = 8;
        PodX.X = -(islandW / 2 + gap * scale + podW * scale / 2);
    }

    private void UpdatePod()
    {
        bool claudeWants = ClaudePodWanted();
        bool want = claudeWants || FocusPodWanted();
        var kind = claudeWants ? PodKind.Claude : PodKind.Focus;
        if (want && !_podShown && !_podMorphing && kind == PodKind.Focus)
        {
            // music came back while the focus had the island: the island becomes the bubble
            if (IslandJustLeft(m => m is CompactMode.Focus or CompactMode.Timer)) MorphFocusIslandIntoPod();
            // otherwise it just pops in (after the music island's eyes have gone)
            else if (!CompactFaceVisible && !EyeTripActive)
            {
                SetPodKind(PodKind.Focus);
                ShowPod();
            }
        }
        else if (want && !_podShown && !_podMorphing)
        {
            if (_podKind != PodKind.Claude) SetPodKind(PodKind.Claude);
            // music came back while Claude had the island: the island becomes the bubble
            if (IslandJustLeft(IsClaudeMode)) MorphClaudeIslandIntoPod();
            else if (EyeTripActive) { } // the eyes are on their way: the trip brings the bubble in
            else if (CompactFaceVisible) { } // the music island's eyes go away first
            else if (DownloadPodHasEyes) StartEyeTrip(forward: false); // the download's eyes go to Claude
            else ShowPod();
        }
        else if (!want && _podShown && !_podMorphing && !EyeTripActive && !PodSwapping && _podKind == PodKind.Focus)
        {
            // music stopped and the focus takes the island: the bubble becomes the island
            if (_state == IslandState.Compact && _compactMode is CompactMode.Focus or CompactMode.Timer) MorphFocusPod();
            else HidePod();
        }
        else if (want && _podShown && !_podMorphing && !EyeTripActive && !PodSwapping && kind != _podKind)
        {
            // Claude starts (or is done) while the bubble is the focus' (or the other way): the eyes swap behind the screen
            StartPodSwap(kind);
        }
        else if (!want && _podShown && !_podMorphing && !EyeTripActive && !PodSwapping)
        {
            // music stopped and Claude takes the island: the bubble becomes the island
            if (_state == IslandState.Compact && IsClaudeMode(_compactMode)) MorphClaudePod();
            // Claude is done and a download is still going: its eyes go to the download's bubble
            else if (_dlPodShown && !_dlPodMorphing && _dlPodEyesU < 0.5) StartEyeTrip(forward: true);
            else HidePod();
        }
        if (!_podShown || _podKind != PodKind.Claude || PodSwapping) return;

        var c = _claude.Active;
        bool attention = c?.NeedsAttention == true;
        bool done = DateTime.Now < _podDoneUntil;

        // happy ^^ when done
        if (done != _podHappy)
        {
            _podHappy = done;
            FlipEyes(done, PodEyeL, PodEyeR, PodHappyL, PodHappyR);
        }

        // attention: outline + eyes pulse orange
        if (attention != _podAttentionAnim)
        {
            _podAttentionAnim = attention;
            if (attention)
            {
                PodTrack.StrokeThickness = 2;
                LoopWhileVisible(PodTrack, PodTrack, OpacityProperty,
                    new DoubleAnimation(1, 0.25, TimeSpan.FromSeconds(0.7)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            }
            else
            {
                LoopWhileVisible(PodTrack, PodTrack, OpacityProperty, null);
                PodTrack.Opacity = 0.35;
                PodTrack.StrokeThickness = 1.6;
            }
            var eye = new SolidColorBrush(attention ? ClaudeColor : Color.FromRgb(0xFF, 0xB8, 0x94));
            PodEyeL.Fill = PodEyeR.Fill = eye;
        }

        // working: a little bar running around the outline
        bool working = !attention && !done;
        if (working != _podWorking)
        {
            _podWorking = working;
            SetPodWorking(working);
        }
    }

    private bool _podWorking;

    private void SetPodWorking(bool on)
    {
        var d = TimeSpan.FromMilliseconds(Dur(240));
        // (the eyes themselves act out what Claude is doing: MainWindow.ClaudeFace.cs)

        if (on)
        {
            BuildPodOutline();
            PodArc.Visibility = Visibility.Visible;
            PodArc.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d)); // (the light itself: DrawClaudePod)
        }
        else
        {
            var fade = new DoubleAnimation(0, d);
            fade.Completed += (_, _) =>
            {
                if (_podWorking) return;
                PodArc.Visibility = Visibility.Collapsed;
            };
            PodArc.BeginAnimation(OpacityProperty, fade);
        }
    }

    /// <summary>The pod's outline is drawn every frame (DrawClaudePod): just make it redraw now.</summary>
    private void BuildPodOutline()
    {
        _podShapeW = -1;
        PodArc.StrokeDashArray = null;
        DrawClaudePod(AnimNow);
    }

    private void ShowPod()
    {
        _podShown = true;
        if (_podKind == PodKind.Claude)
        {
            _podWorking = !(_claude.Active?.NeedsAttention != true && !(DateTime.Now < _podDoneUntil)); // force refresh
            BuildPodOutline();
            _podAttentionAnim = !(_claude.Active?.NeedsAttention == true); // force refresh
            _podHappy = !(DateTime.Now < _podDoneUntil);
        }
        else BuildPodOutline();
        ClaudePod.Visibility = Visibility.Visible;
        UpdatePodPosition();

        var ease = new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut };
        var d = TimeSpan.FromMilliseconds(Dur(480));
        double s = S.SizeScale;
        PodScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(s * 0.4, s, d) { EasingFunction = ease });
        PodScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(s * 0.4, s, d) { EasingFunction = ease });
        _podSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(46, 0, d) { EasingFunction = ease });
        ClaudePod.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(220))));
    }

    private void HidePod()
    {
        _podShown = false;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var d = TimeSpan.FromMilliseconds(Dur(300));
        double s = S.SizeScale;
        PodScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(s * 0.5, d) { EasingFunction = ease });
        PodScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(s * 0.5, d) { EasingFunction = ease });
        _podSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(46, d) { EasingFunction = ease });
        var fade = new DoubleAnimation(0, d);
        fade.Completed += (_, _) => { if (!_podShown) ClaudePod.Visibility = Visibility.Collapsed; };
        ClaudePod.BeginAnimation(OpacityProperty, fade);
    }

    private void PodDone() => _podDoneUntil = DateTime.Now.AddSeconds(3.2);

    private void ClaudePod_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SoundService.Play(Sfx.Click);
        // the focus bubble opens the Focus tab (a timer's, the Relógio tab)
        var tab = _podKind == PodKind.Focus ? (PodIsTimer ? Tab.Clock : Tab.Focus) : Tab.Claude;
        if (_podKind == PodKind.Focus) _userTab = tab;
        else _podOpenRequest = true;
        SelectTab(tab, animate: false);
        _clickOpened = true;
        _hoverRequested = false;
        _hoverTimer.Stop();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(2200);
        _hoverTimer.Start();
        UpdateState();
    }

    // =====================================================================================
    // scroll on the island
    // =====================================================================================

    // (3.0: the wheel no longer changes the volume on the island; the lists and widgets keep their own wheel)
    private void Island_PreviewMouseWheel(object sender, MouseWheelEventArgs e) { }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetAsyncKeyState")]
    private static extern short GetAsyncKeyStateShift(int vk);

    private void Island_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        // (the home page: anywhere on the island, the wheel goes through the widget pages)
        if (_state != IslandState.Expanded || _tab != Tab.Home || _subOpen || _widgetPageCount < 2) return;
        e.Handled = true;
        ShowWidgetPage(_widgetPage + (e.Delta < 0 ? 1 : -1));
    }

    // =====================================================================================
    // battery
    // =====================================================================================

    private void CheckBattery()
    {
        var ps = System.Windows.Forms.SystemInformation.PowerStatus;
        if (ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) ||
            ps.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.Unknown)
            return;

        bool online = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        int pct = (int)Math.Round(ps.BatteryLifePercent * 100);

        if (_lastOnline is bool was && was != online && S.BatteryAlerts)
        {
            _batteryCharging = online;
            SoundService.Play(Sfx.Toggle);
            if (online) Happy();
            ShowTransient(CompactMode.Battery, Loc.T(online ? "bat.charging" : "bat.onbattery"), pct + "%", 3.5);
        }
        _lastOnline = online;

        if (online || pct > S.BatteryLowPercent + 3) _lowWarned = false;
        else if (!_lowWarned && pct <= S.BatteryLowPercent && S.BatteryAlerts)
        {
            _lowWarned = true;
            SoundService.Play(Sfx.Attention);
            ShowTransient(CompactMode.BatteryLow, Loc.T("bat.low"), pct + "%", 6);
        }
    }

    // =====================================================================================
    // shelf
    // =====================================================================================

    private void Island_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        // on the Notas tab, files go to the Notchy Notas window instead of the shelf
        if (_tab == Tab.Notes && _state == IslandState.Expanded && !_draggingOut && e.Data.GetData(DataFormats.FileDrop) is string[] text && text.Any(File.Exists))
        {
            e.Effects = DragDropEffects.Copy;
            return;
        }
        if (!S.ShelfEnabled || _draggingOut || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Copy;
        _dragLast = DateTime.Now;
        _shelfDragPos = e.GetPosition(ShelfFace);
        if (_dragOver) return;

        _dragOver = true;
        ShelfDropZone.Background = new SolidColorBrush(Color.FromArgb(0x30, ShelfColor.R, ShelfColor.G, ShelfColor.B));
        SelectTab(Tab.Shelf, animate: _state == IslandState.Expanded);
        UpdateState();
    }

    private void Island_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        _dragOver = false;
        ShelfDropZone.Background = new SolidColorBrush(Color.FromArgb(0x0D, 255, 255, 255));
        if (_draggingOut || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        if (_tab == Tab.Notes && _state == IslandState.Expanded) { OpenInNotesWindow(files.Where(File.Exists).ToArray()); return; }
        AddToShelf(files);
    }

    /// <summary>Files onto the shelf (dropped, or sent from outside): the new ones, a happy face, and the island open a moment to show them.</summary>
    private void AddToShelf(IEnumerable<string> files)
    {
        int added = 0;
        bool wasEmpty = _shelf.Count == 0;
        foreach (var f in files)
        {
            if (_shelf.Contains(f, StringComparer.OrdinalIgnoreCase)) continue;
            if (!File.Exists(f) && !Directory.Exists(f)) continue;
            _shelf.Add(f);
            added++;
        }
        if (added > 0)
        {
            SoundService.Play(Sfx.Expand);
            Happy();
            SaveShelf();
            ShelfStored(wasEmpty);
            _shelfUnseen = true;
        }

        // stay open a moment so you can see the new item
        _clickOpened = true;
        _hoverRequested = false;
        _hoverTimer.Stop();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(2500);
        _hoverTimer.Start();
        UpdateState();
    }

    private void LoadShelf()
    {
        try
        {
            SafeFile.TryRead(ShelfFile, out List<string>? list);
            _shelf.AddRange((list ?? new()).Where(p => File.Exists(p) || Directory.Exists(p)));
        }
        catch
        {
            // ignore
        }
    }

#if DEBUG
    private bool _shelfDontSave; // (tests work on made-up files and leave the saved shelf alone)
#endif

    private void SaveShelf()
    {
#if DEBUG
        if (_shelfDontSave) return;
#endif
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            SafeFile.Write(ShelfFile, JsonSerializer.Serialize(_shelf));
        }
        catch
        {
            // ignore
        }
    }

    private readonly HashSet<string> _shelfShown = new(StringComparer.OrdinalIgnoreCase);
    private const int ShelfBigMax = 4;
    private const double ShelfSmallH = 84;
    private bool _shelfBig = true;

    private void DropMissingFromShelf()
    {
        if (_shelfClearAt >= 0 || _shelfMenu != null) return; // (not under a clearing or an open menu)
        if (_shelf.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p)) == 0) return;
        _shelfSel.Marked.RemoveWhere(p => !_shelf.Contains(p));
        SaveShelf();
        RenderShelf();
    }

    private void RenderShelf()
    {
        _shelfShown.IntersectWith(_shelf); // (a file taken off pops in again if it comes back)
        ShelfItems.Children.Clear();
        _shelfSel.Items.Clear();
        _shelfCards.Clear();
        bool empty = _shelf.Count == 0;
        ShelfEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ShelfScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        ShelfClear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        ShelfHint.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        // (3.0: empty, the dotted area takes the whole page, the same gap on every side, the box a bit bigger)
        ShelfTab.RowDefinitions[1].Height = new GridLength(empty ? 0 : 24);
        ShelfDropZone.Margin = new Thickness(0, empty ? 4 : 0, 0, empty ? 8 : 0);
        if (ShelfFace.LayoutTransform is ScaleTransform boxSize) boxSize.ScaleX = boxSize.ScaleY = empty ? 1.6 : 1.25;
        // (up to 4 files, big cards in one row; from 5 on, smaller ones read row by row (5 a row), two rows seen, scrolling down)
        bool big = _shelf.Count <= ShelfBigMax, switched = big != _shelfBig && !empty && ShelfTab.IsVisible;
        _shelfBig = big;
        ShelfItems.Orientation = Orientation.Horizontal;
        ShelfItems.MaxWidth = big ? double.PositiveInfinity : 5 * (80 + 2);
        if (_shelfRowHost != null) _shelfRowHost.MaxHeight = big ? double.PositiveInfinity : 2 * ShelfSmallH;
        foreach (var path in _shelf) ShelfItems.Children.Add(ShelfItem(path));
        if (switched && S.SpeedFactor > 0)
            foreach (var card in ShelfItems.Children.OfType<Border>())
            {
                // the cards change size together, a quick grow into the new layout
                var grow = new DoubleAnimation(0.85, 1, TimeSpan.FromMilliseconds(Dur(260))) { EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } };
                ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, grow);
                card.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, TimeSpan.FromMilliseconds(Dur(200))));
            }
        _shelfSel.Sync();
        if (_shelfSpread) Dispatcher.BeginInvoke(SpreadShelf, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico" };

    private static ImageSource? Thumb(string path, bool fresh = false)
    {
        if (ImageExt.Contains(Path.GetExtension(path).ToLowerInvariant()) && File.Exists(path))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 256;
                if (fresh) bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache; // (a picture turned in place: not the old one from the cache)
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                // fall back to the icon
            }
        }
        return Native.ShellIcon(path);
    }

    /// <summary>"foto-praia (50%).png" → ("foto-praia (50%)", ".png"); a folder or a name without one keeps it all.</summary>
    private static (string head, string ext) SplitExt(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot > 0 && name.Length - dot <= 6 ? (name[..dot], name[dot..]) : (name, "");
    }

    /// <summary>The name cut in the middle to fit: the start, "…", the last few characters and the extension.</summary>
    private static (string head, string ext) MidTrim(string name, double max, TextBlock style)
    {
        var (b, ext) = SplitExt(name);
        var face = new Typeface(style.FontFamily, style.FontStyle, style.FontWeight, style.FontStretch);
        double W(string s) => new FormattedText(s, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            face, style.FontSize, Brushes.White, 1.0).WidthIncludingTrailingWhitespace;
        if (W(name) <= max) return (b, ext);
        int tailN = Math.Min(5, b.Length / 2);
        string tail = b[^tailN..], head = b[..^tailN];
        while (head.Length > 1 && W(head + "…" + tail + ext) > max) head = head[..^1];
        return (head.TrimEnd() + "…" + tail, ext);
    }

    /// <summary>On hover, over the name: the whole name, and the size and folder under it.</summary>
    private static object ShelfItemTip(string path, string name)
    {
        string trimmed = path.TrimEnd('\\', '/');
        string folder = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? "") is { Length: > 0 } f ? f : Path.GetDirectoryName(trimmed) ?? "";
        string size = File.Exists(trimmed) ? SizeText(trimmed) : "";
        var tip = new StackPanel();
        // (made here, the text inherits from the ToolTip itself, not from its template: colour and font set on it)
        System.Windows.Documents.TextElement.SetForeground(tip, Brushes.White);
        System.Windows.Documents.TextElement.SetFontSize(tip, 11.5);
        if (Application.Current.TryFindResource("UiFont") is FontFamily ui) System.Windows.Documents.TextElement.SetFontFamily(tip, ui);
        tip.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, MaxWidth = 320, TextWrapping = TextWrapping.Wrap });
        tip.Children.Add(new TextBlock
        {
            Text = size.Length > 0 ? $"{size} · {folder}" : folder, FontSize = 10.5, Margin = new Thickness(0, 1, 0, 0),
            Foreground = new SolidColorBrush(Color.FromArgb(0x8C, 255, 255, 255))
        });
        return tip;
    }

    private UIElement ShelfItem(string path)
    {
        string name = Path.GetFileName(path.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(name)) name = path;

        bool big = _shelfBig;
        double side = big ? 88 : 54; // (4 big or 5 small across: they fill the dotted area's width)
        var icon = new Border
        {
            Width = side,
            Height = side,
            CornerRadius = new CornerRadius(big ? 12 : 9),
            Background = Thumb(path, _shelfMade.Contains(path)) is { } src
                ? new ImageBrush(src) { Stretch = ImageExt.Contains(Path.GetExtension(path).ToLowerInvariant()) ? Stretch.UniformToFill : Stretch.Uniform }
                : new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var label = new TextBlock
        {
            FontSize = big ? 11 : 10,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            MaxWidth = big ? 92 : 74,
            Margin = new Thickness(0, big ? 8 : 5, 0, 0)
        };
        // one line (small): cut in the middle, so the end that tells copies apart ("(50%)", the photo's number) and the
        // extension stay; the extension a little dimmer
        label.FontFamily = (FontFamily)FindResource("UiFont"); // (what it inherits on the island; measured with it before it's there)
        var (head, ext) = big ? SplitExt(name) : MidTrim(name, label.MaxWidth - 2, label);
        label.Inlines.Add(new System.Windows.Documents.Run(head));
        if (ext.Length > 0) label.Inlines.Add(new System.Windows.Documents.Run(ext) { Foreground = new SolidColorBrush(Color.FromArgb(0x8C, 255, 255, 255)) });
        if (big)
        {
            // the name gets two lines, and the size goes under it
            label.TextWrapping = TextWrapping.Wrap;
            label.MaxHeight = 2 * 1.33 * 11;
            label.LineHeight = 1.33 * 11;
            label.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        }
        // (big: from a fixed top, so the pictures line up whatever the names' lengths)
        var stack = new StackPanel { VerticalAlignment = big ? VerticalAlignment.Top : VerticalAlignment.Center, Margin = new Thickness(0, big ? 18 : 0, 0, 0) };
        stack.Children.Add(icon);
        stack.Children.Add(label);
        if (big && File.Exists(path))
            stack.Children.Add(new TextBlock
            {
                Text = SizeText(path), FontSize = 9.5, Foreground = new SolidColorBrush(Color.FromArgb(0x80, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0)
            });

        var remove = new Border
        {
            Width = 17,
            Height = 17,
            CornerRadius = new CornerRadius(8.5),
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x3A, 0x3A, 0x3E)),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 2, 0),
            Visibility = Visibility.Hidden,
            Cursor = Cursors.Hand,
            Tag = "noselect",
            Child = new TextBlock
            {
                Text = "",
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 7,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        // marked: a tinted frame and a check where the X goes
        var frame = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.5), Opacity = 0, IsHitTestVisible = false,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, ShelfColor.R, ShelfColor.G, ShelfColor.B)),
            Background = new SolidColorBrush(Color.FromArgb(0x1F, ShelfColor.R, ShelfColor.G, ShelfColor.B))
        };
        var (badge, paintBadge) = SelBadge(ShelfColor, Color.FromRgb(0x06, 0x26, 0x1C));
        badge.HorizontalAlignment = HorizontalAlignment.Right;
        badge.VerticalAlignment = VerticalAlignment.Top;
        badge.Margin = new Thickness(0, 3, 3, 0);

        var grid = new Grid { Width = big ? 100 : 80, Height = big ? 172 : ShelfSmallH };
        grid.Children.Add(frame);
        grid.Children.Add(stack);
        grid.Children.Add(remove);
        grid.Children.Add(badge);

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = Brushes.Transparent,
            Margin = new Thickness(1, 0, 1, 0),
            Child = grid,
            Cursor = Cursors.Hand,
            ToolTip = ShelfItemTip(path, name),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1)
        };
        // the whole name comes up right under the cut one, centred on it, quickly
        ToolTipService.SetInitialShowDelay(card, 250);
        if (card.ToolTip is FrameworkElement tipContent)
            card.ToolTip = new ToolTip
            {
                Content = tipContent, PlacementTarget = label, Placement = System.Windows.Controls.Primitives.PlacementMode.Custom,
                CustomPopupPlacementCallback = (popup, target, _) => new[]
                {
                    new System.Windows.Controls.Primitives.CustomPopupPlacement(new Point((target.Width - popup.Width) / 2, target.Height + 3),
                        System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal)
                }
            };
        // the ••• for the quick actions, in the corner opposite the ✕ (a right click opens the same menu)
        var more = ShelfMoreButton(path, card);
        grid.Children.Add(more);
        _shelfCards[path] = (card, label);
        // a file that just landed pops in (the ones already there stay still when the shelf is drawn again)
        bool fresh = _shelfShown.Add(path);
        if (fresh && _shelfSpread) card.Opacity = 0; // (SpreadShelf brings it in from the middle)
        else if (fresh)
        {
            var pop = new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(Dur(320))) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } };
            ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(200))));
        }

        card.MouseEnter += (_, _) =>
        {
            card.Background = new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255));
            remove.Visibility = more.Visibility = _shelfSel.Mode || _shelfSel.Marked.Contains(path) ? Visibility.Hidden : Visibility.Visible;
        };
        card.MouseLeave += (_, _) =>
        {
            card.Background = Brushes.Transparent;
            remove.Visibility = more.Visibility = Visibility.Hidden;
        };
        remove.MouseLeftButtonUp += async (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            _shelf.Remove(path);
            SaveShelf();
            if (S.SpeedFactor > 0 && card.IsVisible)
            {
                // it shrinks away, and its place closes
                var time = TimeSpan.FromMilliseconds(Dur(200));
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                card.IsHitTestVisible = false;
                card.ClipToBounds = true;
                var small = new DoubleAnimation(0.5, time) { EasingFunction = ease };
                ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, small);
                ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, small);
                card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, time));
                card.BeginAnimation(WidthProperty, new DoubleAnimation(card.ActualWidth, 0, time) { EasingFunction = ease });
                await System.Threading.Tasks.Task.Delay(time);
            }
            RenderShelf();
        };
        bool wasMarked = false;
        _shelfSel.Items.Add(new SelItem
        {
            Path = path,
            Element = card,
            DoubleClick = () =>
            {
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
            },
            Paint = (marked, mode) =>
            {
                paintBadge(marked, mode);
                if (marked != wasMarked)
                {
                    wasMarked = marked;
                    frame.BeginAnimation(OpacityProperty, new DoubleAnimation(marked ? 1 : 0, TimeSpan.FromMilliseconds(Dur(160))));
                }
                remove.Visibility = more.Visibility = !marked && !mode && card.IsMouseOver ? Visibility.Visible : Visibility.Hidden;
            }
        });
        return card;
    }
}
