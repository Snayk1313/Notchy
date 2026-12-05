using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Notchy;

/// <summary>
/// Downloads and copies.
/// - Alone on the island: a small island with a download/copy icon, green eyes watching the progress light and
///   the %, while a green light fills the island's outline. The eyes react: they follow the light, get excited
///   near 100%, get sleepy when a download stalls, smile ^ ^ when it's done and look sad if it fails.
/// - With music, Claude or Focus on the island: a little green bubble next to it shows the download (eyes and
///   progress around it); hovering or clicking it opens the Downloads tab. Copies just light the outline.
/// - Downloads tab (expanded island): the downloads in progress (name, speed, size, time left, open folder,
///   cancel) and the last 5 finished ones (click to open, button to show in the folder).
/// </summary>
public partial class MainWindow
{
    private readonly TransferWatcher _transfers = new();
    private readonly IslandOutline _transferOutline = new();
    private readonly DownloadHistory _dlHistory = new();
    private bool _transferPolling;
    private double _transferFill;          // smoothed 0..1
    private double _transferDrawn = -1;
    private double _transferOpacity;       // smoothed
    private DateTime _transferDoneUntil;   // the outline fills green and fades after a transfer ends
    private TransferKind _transferDoneKind;
    private DateTime _transferStallSince = DateTime.MaxValue;
    private bool _dlOpenRequest;           // opened from the green bubble: show the Downloads tab
    private static readonly Color DoneGreen = Color.FromRgb(0x5E, 0xD6, 0x7D);
    private static readonly Color DownloadEyeColor = Color.FromRgb(0x9C, 0xF5, 0xB6);
    private const double TransferHeight = 34, TransferWidth = 200;

    private EyeRig? _transferRig, _dlPodRig;
    private bool _transferHappyShown, _dlPodHappyShown;

    private static bool IsTransferMode(CompactMode m) => m is CompactMode.Transfer or CompactMode.TransferDone or CompactMode.TransferFailed;

    private void InitTransfers()
    {
        _transfers.Finished += (kind, name, path) => Dispatcher.BeginInvoke(() => OnTransferFinished(kind, name, path));
        _transfers.Failed += name => Dispatcher.BeginInvoke(OnTransferFailed);

        var brush = new SolidColorBrush(DoneGreen);
        brush.Freeze();
        TransferLight.Stroke = TransferTrack.Stroke = brush;
        TransferLightGlow.Color = DoneGreen;
        TransferIcon.Foreground = TransferPercent.Foreground = brush;
        var eye = new SolidColorBrush(DownloadEyeColor);
        eye.Freeze();
        TransferEyeL.Fill = TransferEyeR.Fill = DlEyeL.Fill = DlEyeR.Fill = eye;
        TransferHappyL.Stroke = TransferHappyR.Stroke = DlHappyL.Stroke = DlHappyR.Stroke = eye;

        _transferRig = new EyeRig { Look = TransferLook, Left = TransferEyeLScale, Right = TransferEyeRScale };
        _dlPodRig = new EyeRig { Look = DlPodLook, Left = DlEyeLScale, Right = DlEyeRScale };
        BuildDownloadPodOutline();
        _dlSel.AfterDrag = () => UpdateDownloadsTab(force: true); // moved away: off the list
        _dlHistory.Load();
    }

    private TransferInfo? ActiveTransfer => S.TransferProgress ? _transfers.Current : null;

    private void OnTransferFinished(TransferKind kind, string name, string? path)
    {
        if (!S.TransferProgress) return;
        _transferDoneUntil = DateTime.UtcNow.AddSeconds(1.6);
        _transferDoneKind = kind;
        if (kind == TransferKind.Download) NavDone(Tab.Downloads);
        if (kind == TransferKind.Download && path != null)
        {
            _dlHistory.Add(path);
            if (_state == IslandState.Expanded && _tab == Tab.Downloads) UpdateDownloadsTab(force: true);
        }
        if (_dlPodShown) _dlPodMoodUntil = (DateTime.UtcNow.AddSeconds(2.4), true);
        bool alone = DecideCompactWithoutTransfer() == CompactMode.None;
        // a download: its card under the island, in line with the notifications (the island stays free to open);
        // alone on the island: happy eyes ^ ^ (with music/Claude, the bubble smiles)
        if (kind == TransferKind.Download && path != null)
        {
            if (alone) Happy();
            ShowDownloadCard(path);
        }
        else if (alone) ShowTransient(CompactMode.TransferDone, "", "", 2.6);
    }

    // ---- the download's card: its picture or icon, "Downloads · agora", the file, Abrir · Mostrar na pasta

    /// <summary>A finished download's card: the file.</summary>
    private sealed record DownloadCard(string Path);

    private StackPanel? _dlButtons;

    private void ShowDownloadCard(string path)
    {
        var icon = Thumb(path) as System.Windows.Media.Imaging.BitmapSource;
        var n = new Notice(0, Loc.T("tab.downloads"), "", Path.GetFileName(path), Loc.T("dl.finished"), DateTime.Now, icon, false)
        {
            Accent = DoneGreen,
            Local = new DownloadCard(path)
        };
        _noticeQueue.Enqueue(n);
        if (_noticeShown == null) ShowNextNotice();
        else UpdateNoticeCount();
    }

    private void ShowDownloadCardNow(Notice n, DownloadCard dl)
    {
        if (_dlButtons == null)
        {
            _dlButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            _dlButtons.Children.Add(ShotButton("M9,2.5 H13.5 V7 M13.5,2.5 L7.5,8.5 M11.5,9.5 V13.5 H2.5 V4.5 H6.5", Loc.T("dl.open"), () => OpenDownloadCard(false)));
            _dlButtons.Children.Add(ShotButton("M2.5,4.5 A1,1 0 0 1 3.5,3.5 H6.5 L8,5 H12.5 A1,1 0 0 1 13.5,6 V12.5 A1,1 0 0 1 12.5,13.5 H3.5 A1,1 0 0 1 2.5,12.5 Z", Loc.T("dl.folder"), () => OpenDownloadCard(true)));
            Grid.SetColumn(_dlButtons, 2);
            _pillRow.Children.Add(_dlButtons);
        }
        _dlButtons.Visibility = Visibility.Visible;
        ShowNoticePill(n);
    }

    private void OpenDownloadCard(bool folder)
    {
        if (_noticeShown?.Local is not DownloadCard dl) return;
        DismissNotice();
        if (folder) ShowInFolder(dl.Path);
        else OpenFile(dl.Path);
    }

    private void OnTransferFailed()
    {
        if (!S.TransferProgress) return;
        if (_dlPodShown) _dlPodMoodUntil = (DateTime.UtcNow.AddSeconds(2.2), false);
        if (DecideCompactWithoutTransfer() == CompactMode.None)
            ShowTransient(CompactMode.TransferFailed, "", "", 2.4);
        if (_state == IslandState.Expanded && _tab == Tab.Downloads) UpdateDownloadsTab(force: true);
    }

    /// <summary>Checks for transfers in the background (reading the browser / Explorer can take a moment).</summary>
    private void PollTransfers()
    {
        if (!S.TransferProgress || _transferPolling) return;
        _transferPolling = true;
        Task.Run(() =>
        {
            try
            {
                _transfers.Poll();
            }
            catch (Exception ex)
            {
                App.Log(ex);
            }
            finally
            {
                _transferPolling = false;
            }
        });
    }

    // ------------------------------------------------------------------ texts

    /// <summary>"3,2 MB/s · 12,3 de 60 MB · faltam 12 s"</summary>
    private static string TransferDetail(TransferInfo t)
    {
        var parts = new List<string>();
        if (t.BytesPerSecond is double s && s >= 1024) parts.Add(FormatBytes((long)s) + "/s");
        // (the speed fades out a while after the file stops growing: no speed on a download means it's standing still)
        else if (t.Kind == TransferKind.Download && t.Bytes > 0) parts.Add(Loc.T("xfer.stalled"));
        if (t.Kind == TransferKind.Download)
        {
            // without its size, "2,9 MB" alone would read like a finished file
            if (t.Total is long total) parts.Add(Loc.F("xfer.of", FormatBytes(t.Bytes, total), FormatBytes(total)));
            else
            {
                parts.Add(Loc.F("xfer.got", FormatBytes(t.Bytes)));
                parts.Add(Loc.T("xfer.unknown"));
            }
        }
        string eta = TransferEta(t);
        if (eta != "") parts.Add(eta);
        return string.Join("  ·  ", parts);
    }

    private static string TransferEta(TransferInfo t)
    {
        if (t.Eta is not TimeSpan eta) return "";
        double s = Math.Max(1, eta.TotalSeconds);
        string left = s < 60 ? $"{Math.Ceiling(s)} s"
            : s < 3600 ? $"{Math.Ceiling(s / 60)} min"
            : $"{(int)(s / 3600)} h {(int)(s % 3600 / 60)} min";
        return Loc.F("xfer.left", left);
    }

    private static string FormatBytes(long b) => FormatBytes(b, b);

    /// <summary>Size in the unit that fits <paramref name="scale"/> (so "12,3 de 60 MB" share a unit).</summary>
    private static string FormatBytes(long b, long scale) => scale switch
    {
        < 1024 * 1024 => $"{Math.Max(1, b / 1024)} KB",
        < 1024L * 1024 * 1024 => $"{b / (1024.0 * 1024):0.#} MB",
        _ => $"{b / (1024.0 * 1024 * 1024):0.##} GB"
    };

    private static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        if (d.TotalMinutes < 1) return Loc.T("dl.ago.now");
        if (d.TotalHours < 1) return Loc.F("dl.ago.min", (int)d.TotalMinutes);
        if (d.TotalDays < 1) return Loc.F("dl.ago.h", (int)d.TotalHours);
        return Loc.F("dl.ago.d", (int)d.TotalDays);
    }

    // ------------------------------------------------------------------ compact island (alone)

    /// <summary>Icon and % of the small transfer island (a few times per second).</summary>
    private void UpdateTransferPanel()
    {
        var m = _compactMode;
        if (m == CompactMode.TransferDone)
        {
            TransferIcon.Text = "";
            TransferPercent.Text = "";
            return;
        }
        if (m == CompactMode.TransferFailed)
        {
            TransferIcon.Text = "";
            TransferPercent.Text = "";
            return;
        }
        if (ActiveTransfer is not { } t) return;
        TransferIcon.Text = t.Kind == TransferKind.Copy ? "" : "";
        TransferPercent.Text = t.Progress is double p ? $"{Math.Floor(p * 100)}%" : "";
    }

    // ------------------------------------------------------------------ eyes

    /// <summary>
    /// Where the green eyes look: down along with the light (glancing at the left and the right head), excited
    /// near the end, sleepy when the download stalls, sad after a failure.
    /// </summary>
    private EyePose TransferPose(TransferInfo? t, double headDown, bool failed, double time)
    {
        var p = EyePose.Rest;
        double sf = Math.Max(0.3, S.SpeedFactor);
        double tt = time / sf;
        if (failed)
        {
            p.Y = 2.5;
            p.L = p.R = 0.5;
            return p;
        }
        bool stalled = t != null && DateTime.UtcNow - _transferStallSince > TimeSpan.FromSeconds(4);
        if (stalled)
        {
            p.Y = 1;
            p.L = p.R = 0.3;
            return p;
        }
        // watch the light: down as it goes down, glancing at one side and the other
        p.X = Keys(tt % 4.8, (0, -2.6), (1.9, -2.6), (2.4, 2.6), (4.3, 2.6), (4.8, -2.6));
        p.Y = -2.2 + 4.4 * Math.Clamp(headDown, 0, 1);
        if (t?.Progress is double prog && prog >= 0.9)
        {
            // almost there!
            p.L = p.R = 1.2;
            p.W = 1.08;
            p.Y += 0.9 * Math.Sin(tt * Math.PI * 2 * 2.2);
            p.X *= 0.5;
        }
        // natural blinks
        double bu = (tt + _blinkSeed * 1.7) % 4.3;
        if (bu < 0.16)
        {
            double f = 1 - 0.88 * Math.Sin(Math.PI * bu / 0.16);
            p.L *= f;
            p.R *= f;
        }
        return p;
    }

    private void UpdateTransferEyes()
    {
        if (_transferRig == null) return;
        var t = ActiveTransfer;
        // stall: no growth for a while
        if (t is { Kind: TransferKind.Download } && (t.BytesPerSecond ?? 0) < 2048)
        {
            if (_transferStallSince == DateTime.MaxValue) _transferStallSince = DateTime.UtcNow;
        }
        else _transferStallSince = DateTime.MaxValue;

        double time = AnimNow;
        if (_state == IslandState.Compact && IsTransferMode(_compactMode))
        {
            bool happy = _compactMode == CompactMode.TransferDone;
            if (happy != _transferHappyShown)
            {
                _transferHappyShown = happy;
                FlipEyes(happy, TransferEyeL, TransferEyeR, TransferHappyL, TransferHappyR);
            }
            double headDown = _transferOutline.Length > 0 ? _transferOutline.DownAt(_transferHead) : 0;
            var pose = happy ? EyePose.Rest : TransferPose(t, headDown, _compactMode == CompactMode.TransferFailed, time);
            ApplyPose(_transferRig, pose, Ease(0.2));
            if (_dlPodMorphing) CopyPose(_transferRig, _dlPodRig); // the bubble's eyes are the island's eyes now
            TransferPanel.Opacity = _compactMode == CompactMode.TransferFailed ? 0.75 : 1;
        }
        UpdateDownloadPod(t, time);
    }

    // ------------------------------------------------------------------ outline light

    private double _transferHead; // where the light's head is (distance along the half outline)

    /// <summary>The green light around the island's edge, every frame.</summary>
    private void UpdateTransferLight()
    {
        var t = ActiveTransfer;
        bool done = DateTime.UtcNow < _transferDoneUntil;
        bool solo = IsTransferMode(_compactMode) && _compactMode != CompactMode.TransferFailed;
        // with music/Claude/Focus a download lives in the bubble; a copy still lights their outline
        bool copyAround = t?.Kind == TransferKind.Copy || (t == null && done && _transferDoneKind == TransferKind.Copy);
        bool show = (solo || copyAround) && (t != null || done) && _state == IslandState.Compact && !_introActive && !_islandMorphing && !IslandLightsOff;
        double k = Ease(Math.Clamp(0.14 / Math.Max(0.3, S.SpeedFactor), 0.05, 0.5));
        _transferOpacity += ((show ? 1 : 0) - _transferOpacity) * k;
        if (IslandLightsOff) _transferOpacity = 0;
        if (_transferOpacity < 0.01 && !show)
        {
            if (TransferLight.Visibility == Visibility.Visible)
                TransferLight.Visibility = TransferTrack.Visibility = Visibility.Collapsed;
            _transferFill = _islandMorphing && t?.Progress is double now ? now : 0;
            _transferDrawn = -1;
            return;
        }
        TransferLight.Visibility = TransferTrack.Visibility = Visibility.Visible;
        // after the green flash, fade away (after a cancel, just fade with the look it had)
        double flash = done && t == null ? Math.Clamp((_transferDoneUntil - DateTime.UtcNow).TotalSeconds / 0.7, 0, 1) : 1;
        TransferLight.Opacity = _transferOpacity * flash;
        TransferTrack.Opacity = _transferOpacity * flash * 0.22;

        // follow the island exactly (it animates its size)
        double W = Island.ActualWidth, H = Island.ActualHeight - _topHidden;
        if (W < 2 || H < 2) return;
        if (_transferOutline.Build(W, H, _topHidden, OutlineTurn))
        {
            TransferLight.Width = TransferTrack.Width = W;
            TransferLight.Height = TransferTrack.Height = H + _topHidden;
            TransferTrack.Data = _transferOutline.Segment(0, _transferOutline.Length);
            _transferDrawn = -1;
        }
        TransferLight.Margin = TransferTrack.Margin = Island.Margin;
        TransferLight.RenderTransform = TransferTrack.RenderTransform = Island.RenderTransform;
        if (t == null && !done) return;

        double len = _transferOutline.Length;
        double? progress = t != null ? t.Progress : 1;
        if (progress is double p)
        {
            // real progress: both sides fill from the top and meet at the bottom centre
            _transferFill += (p - _transferFill) * k;
            if (Math.Abs(_transferFill - p) < 0.0005) _transferFill = p;
            if (_transferDrawn < 0 || Math.Abs(_transferFill - _transferDrawn) > 0.0004)
            {
                _transferDrawn = _transferFill;
                TransferLight.Data = _transferOutline.Segment(0, Math.Max(1.5, len * _transferFill));
            }
            _transferHead = len * _transferFill;
        }
        else
        {
            // unknown total: a short light glides down the sides and back
            double seg = len * 0.3;
            double cycle = 2.2 * Math.Max(0.3, S.SpeedFactor);
            double phase = AnimNow % cycle / cycle;
            double eased = 0.5 - 0.5 * Math.Cos(phase * Math.PI * 2);
            double from = eased * (len - seg);
            TransferLight.Data = _transferOutline.Segment(from, from + seg);
            _transferHead = from + seg;
            _transferFill = 0;
            _transferDrawn = -1;
        }
    }

    // ------------------------------------------------------------------ the green bubble (download + something else)

    private bool _dlPodShown, _dlPodMorphing;
    private (DateTime until, bool happy) _dlPodMoodUntil;

    private bool DownloadPodWanted(TransferInfo? t)
    {
        if (!S.TransferProgress || _hiddenForFullscreen || _introActive) return false;
        if (_state != IslandState.Compact || IsTransferMode(_compactMode) || _compactMode == CompactMode.None) return false;
        return t is { Kind: TransferKind.Download } || DateTime.UtcNow < _dlPodMoodUntil.until;
    }

    private void UpdateDownloadPod(TransferInfo? t, double time)
    {
        bool want = DownloadPodWanted(t);
        if (want && !_dlPodShown && !_dlPodMorphing)
        {
            // music came back while the download had the island: the island becomes the bubble
            if (IslandJustLeft(m => IsTransferMode(m))) MorphTransferIslandIntoPod(t);
            else if (CompactFaceVisible) { } // the music island's eyes go away first
            else ShowDownloadPod();
        }
        else if (!want && _dlPodShown && !_dlPodMorphing)
        {
            // music stopped and the download takes the island: the bubble becomes the island
            if (_state == IslandState.Compact && _compactMode == CompactMode.Transfer)
            {
                if (_transferRig != null && _dlPodRig != null) _transferRig.Pose = _dlPodRig.Pose;
                _dlPodShown = false;
                _dlPodMorphing = true;
                MorphPodIntoIsland(DownloadPod, DlPodX, DlPodSlide, TransferWidth, TransferPanel, () =>
                    {
                        _transferOpacity = 1;
                        CopyPose(_dlPodRig, _transferRig); // the island's eyes start where the bubble's were, then go their way
                    },
                    () => _dlPodMorphing = false, () => _state == IslandState.Compact && IsTransferMode(_compactMode), () =>
                    {
                        _dlPodShown = true;
                        _dlPodMorphing = false;
                    });
            }
            else HideDownloadPod();
        }
        if (_dlPodRig == null) return;
        if (_dlPodMorphing && !_dlPodShown)
        {
            // the eyes follow the island's (UpdateTransferEyes); the light stretches into the island's edge
            DrawDownloadPod(t?.Progress ?? (DateTime.UtcNow < _transferDoneUntil ? 1 : -1));
            return;
        }
        if (!_dlPodShown) return;

        // same size/place rules as the island and the Claude pod (which sits on the other side)
        DownloadPod.Height = OnSide ? SidePodThickness : 34 + _topHidden; // (on a side, turned: its thickness)
        DownloadPod.Margin = Island.Margin;
        DlPodContent.Margin = new Thickness(0, _topHidden, 0, 0);
        double scale = S.SizeScale;
        if (!_dlPodMorphing) DlPodX.X = IslandSpan * scale / 2 + 8 * scale + 70 * scale / 2;

        bool mood = DateTime.UtcNow < _dlPodMoodUntil.until;
        bool happy = mood && _dlPodMoodUntil.happy;
        bool sad = mood && !_dlPodMoodUntil.happy;
        if (happy != _dlPodHappyShown)
        {
            _dlPodHappyShown = happy;
            FlipEyes(happy, DlEyeL, DlEyeR, DlHappyL, DlHappyR);
        }
        double prog = happy ? 1 : t?.Progress ?? -1;
        // (turning into the island, the bubble's eyes are the island's: copied above, not its own)
        if (!(_dlPodMorphing && _state == IslandState.Compact && IsTransferMode(_compactMode)))
            ApplyPose(_dlPodRig, happy ? EyePose.Rest : TransferPose(t, prog >= 0 ? prog : 0.5, sad, time), Ease(0.2));
        UpdateDownloadPodInfo(happy, sad, prog);
        DrawDownloadPod(prog);
        DlPodArc.Opacity = sad ? 0.25 : 1;
    }

    private static readonly Geometry PodCheck = Geometry.Parse("M0,4.5 L3.6,8 L10.5,0.5");
    private static readonly Geometry PodCross = Geometry.Parse("M0,0 L7,7 M7,0 L0,7");
    private int _dlPodInfoKind = -1; // 0 = %, 1 = no size yet (icon), 2 = done (check), 3 = failed (cross)

    /// <summary>What the eyeless bubble shows: the %, the download icon while the size is unknown, ✓ when done, × if it failed.</summary>
    private void UpdateDownloadPodInfo(bool happy, bool sad, double prog)
    {
        int kind = happy ? 2 : sad ? 3 : prog >= 0 ? 0 : 1;
        if (kind != _dlPodInfoKind)
        {
            _dlPodInfoKind = kind;
            DlPodPctRow.Visibility = kind == 0 ? Visibility.Visible : Visibility.Collapsed;
            DlPodMid.Visibility = kind == 1 ? Visibility.Visible : Visibility.Collapsed;
            DlPodMark.Visibility = kind >= 2 ? Visibility.Visible : Visibility.Collapsed;
            DlPodMark.Data = kind == 3 ? PodCross : PodCheck;
            DlPodMark.Opacity = kind == 3 ? 0.55 : 1;
            if (kind >= 2)
            {
                // a little pop
                var pop = new ScaleTransform(0.4, 0.4, 5, 4);
                DlPodMark.RenderTransform = pop;
                var ease = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut };
                var d = TimeSpan.FromMilliseconds(Dur(320));
                pop.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
                pop.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
            }
        }
        if (kind == 0)
        {
            string text = Math.Floor(prog * 100).ToString("0") + "%";
            if (DlPodPct.Text != text) DlPodPct.Text = text;
        }
    }

    /// <summary>Music came back while the download had the island: the island becomes the download bubble.</summary>
    private void MorphTransferIslandIntoPod(TransferInfo? t)
    {
        _dlPodShown = true;
        _dlPodMorphing = true;
        _dlPodHappyShown = !_dlPodHappyShown; // force refresh
        DownloadPod.Height = OnSide ? SidePodThickness : 34 + _topHidden; // (on a side, turned: its thickness)
        DownloadPod.Margin = Island.Margin;
        DlPodContent.Margin = new Thickness(0, _topHidden, 0, 0);
        CopyPose(_transferRig, _dlPodRig); // the bubble's eyes start where the island's are
        _dlPodEyesU = ClaudeOnScreen ? 0 : 1;
        UpdateDownloadPodInfo(false, false, t?.Progress ?? -1);
        _transferOpacity = 0;              // the bubble draws the progress from now on
        TransferLight.Visibility = TransferTrack.Visibility = Visibility.Collapsed;
        BuildDownloadPodOutline();
        _dlShapeW = -1;
        DrawDownloadPod(t?.Progress ?? -1);

        double s = S.SizeScale;
        double toX = SpanOf(TargetSize(_state)) * s / 2 + 8 * s + 70 * s / 2;
        MorphIslandIntoPod(DownloadPod, DlPodScale, DlPodX, DlPodSlide, TransferWidth, toX, () => _dlPodMorphing = false);
    }

    private void BuildDownloadPodOutline()
    {
        _dlShapeW = -1;
        DlPodArc.StrokeDashArray = null;
        DlPodArc.Stroke = new SolidColorBrush(DoneGreen); // the island's green, so the hand-over is seamless
        DrawDownloadPod(-1);
    }

    private void ShowDownloadPod()
    {
        _dlPodShown = true;
        _dlPodHappyShown = !_dlPodHappyShown; // force refresh
        _dlPodEyesU = ClaudeOnScreen ? 0 : 1; // pops in already showing eyes or the %
        DownloadPod.Visibility = Visibility.Visible;
        var ease = new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut };
        var d = TimeSpan.FromMilliseconds(Dur(480));
        double s = S.SizeScale;
        DlPodScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(s * 0.4, s, d) { EasingFunction = ease });
        DlPodScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(s * 0.4, s, d) { EasingFunction = ease });
        DlPodSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-46, 0, d) { EasingFunction = ease });
        DownloadPod.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(220))));
    }

    private void HideDownloadPod()
    {
        _dlPodShown = false;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var d = TimeSpan.FromMilliseconds(Dur(300));
        double s = S.SizeScale;
        DlPodScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(s * 0.5, d) { EasingFunction = ease });
        DlPodScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(s * 0.5, d) { EasingFunction = ease });
        DlPodSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-46, d) { EasingFunction = ease });
        var fade = new DoubleAnimation(0, d);
        fade.Completed += (_, _) => { if (!_dlPodShown) DownloadPod.Visibility = Visibility.Collapsed; };
        DownloadPod.BeginAnimation(OpacityProperty, fade);
    }

    private void DownloadPod_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SoundService.Play(Sfx.Click);
        _dlOpenRequest = true;
        SelectTab(Tab.Downloads, animate: false);
        _clickOpened = true;
        _hoverRequested = false;
        _hoverTimer.Stop();
        KeepOpenOverDownloadPod();
        UpdateState();
    }

    private void DownloadPod_MouseEnter(object sender, MouseEventArgs e)
    {
        if (S.Open != OpenMode.Hover) return;
        _dlOpenRequest = true;
        Island_MouseEnter(sender, e);
        KeepOpenOverDownloadPod();
    }

    /// <summary>
    /// The bubble sits further out than the open island reaches: from its far corner the mouse ends up outside the island
    /// that just opened, which would close it, bring the bubble back under the mouse and start over. Until the mouse
    /// moves away from where the bubble was, that doesn't count as leaving.
    /// </summary>
    private void KeepOpenOverDownloadPod()
    {
        if (DownloadPod.ActualWidth < 1) return;
        _keepOpenArea = DownloadPod.TransformToAncestor(this).TransformBounds(new Rect(0, _topHidden, DownloadPod.ActualWidth, DownloadPod.ActualHeight - _topHidden));
    }

    // ------------------------------------------------------------------ Downloads tab

    private const double DownloadsMaxHeight = 300;
    private double _dlTabHeight = 96;
    private string _dlTabKey = "";
    private readonly Dictionary<string, (TextBlock name, TextBlock detail, TextBlock pct, Border fill, Grid bar)> _dlRows = new();
    private string? _dlCanceling;

    private void ApplyTransferSettings()
    {
        if (_nav.TryGetValue(Tab.Downloads, out var n))
            n.button.Visibility = S.TransferProgress ? Visibility.Visible : Visibility.Collapsed;
        if (!S.TransferProgress && _tab == Tab.Downloads) SelectTab(Tab.Home, animate: false);
    }

    /// <summary>Builds (when the list changes) or refreshes (texts, bars) the Downloads tab.</summary>
    private void UpdateDownloadsTab(bool force = false, bool texts = true)
    {
        var t = ActiveTransfer is { Kind: TransferKind.Download } a ? a : null;
        var files = t == null ? new List<DownloadFile>() : _transfers.Files.ToList();
        var history = _dlHistory.Entries;
        string key = string.Join("|", files.Select(f => f.PartialPath)) + "#" + string.Join("|", history.Select(h => h.Path)) +
                     "#" + (_dlCanceling ?? "") + "#" + (_dlCleared != null) + "#" + _dlRemoved?.entry.Path;
        if (force || key != _dlTabKey)
        {
            _dlTabKey = key;
            var before = _state == IslandState.Expanded && _tab == Tab.Downloads && DownloadsList.IsVisible ? ListGlide.Snap(DownloadsList) : null;
            BuildDownloadsTab(t, files, history);
            if (before != null) ListGlide.Play(DownloadsList, before, Dur(300));
        }

        // live values
        foreach (var f in files)
        {
            if (!_dlRows.TryGetValue(f.PartialPath, out var row)) continue;
            bool main = t != null && f.PartialPath == t.PartialPath && files.Count == 1;
            // each download has its own size / time left when the browser says it (Zen/Firefox always do)
            var info = main ? t! : new TransferInfo(TransferKind.Download, f.Name, 1, f.Progress, f.Bytes, f.Total,
                f.BytesPerSecond > 0 ? f.BytesPerSecond : null, f.Eta);
            double? p = info.Progress;
            if (texts || force)
            {
                row.name.Text = info.Name;
                row.detail.Text = _dlCanceling == f.PartialPath ? Loc.T("dl.canceling") : TransferDetail(info);
                row.pct.Text = p is double v ? $"{Math.Floor(v * 100)}%" : "";
            }
            double w = row.bar.ActualWidth;
            if (w > 0)
            {
                if (p is double pv)
                {
                    row.fill.Width = Math.Max(4, w * pv);
                    ((TranslateTransform)row.fill.RenderTransform).X = 0;
                }
                else
                {
                    double seg = w * 0.28, cycle = 1.8;
                    double ph = AnimNow % cycle / cycle;
                    row.fill.Width = seg;
                    ((TranslateTransform)row.fill.RenderTransform).X = (0.5 - 0.5 * Math.Cos(ph * Math.PI * 2)) * (w - seg);
                }
            }
        }
    }

    private void BuildDownloadsTab(TransferInfo? t, List<DownloadFile> files, IReadOnlyList<DownloadEntry> history)
    {
        DownloadsList.Children.Clear();
        _dlHistoryRows.Clear();
        _dlRows.Clear();
        _dlSel.Items.Clear();
        _dlSelectText = _dlAllText = null;
        _dlAllLink = _dlClearPill = _dlDragHint = null;
        double h = 0;

        _dlEmpty = files.Count == 0 && history.Count == 0 && _dlRemoved == null;
        if (_dlCleared != null)
        {
            DownloadsList.Children.Add(ListGlide.Key(ClearedRow(), "undo"));
            h += DlUndoRowHeight;
        }
        else if (_dlEmpty)
        {
            // centered in the whole page, so there's no gap under it
            h = OnSide ? Math.Max(96, SidePageHeight) : TopPageHeight;
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
            empty.Children.Add(SleepyCloud());
            empty.Children.Add(new TextBlock
            {
                Text = Loc.T("dl.empty"), FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0),
                Foreground = new SolidColorBrush(Color.FromArgb(0xBF, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center
            });
            empty.Children.Add(new TextBlock
            {
                Text = Loc.T("dl.emptyhint"), FontSize = 10.5, Margin = new Thickness(0, 3, 0, 0), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromArgb(0x80, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center
            });
            var fill = new Grid { Children = { empty } };
            fill.SetBinding(HeightProperty, new System.Windows.Data.Binding(nameof(ScrollViewer.ViewportHeight)) { Source = DownloadsScroll });
            DownloadsList.Children.Add(fill);
        }
        if (files.Count > 0)
        {
            DownloadsList.Children.Add(SectionTitle(Loc.T("dl.active")));
            h += 18;
            foreach (var f in files)
            {
                DownloadsList.Children.Add(ListGlide.Key(ActiveRow(f), "active:" + f.PartialPath));
                h += 58;
            }
        }
        if (history.Count > 0 || _dlRemoved != null)
        {
            if (history.Count > 0)
            {
                DownloadsList.Children.Add(ListGlide.Key(RecentTitle(history.Count), "recent"));
                h += 26;
            }
            int removedAt = _dlRemoved is { } rm ? Math.Min(rm.at, history.Count) : -1;
            for (int i = 0; i <= history.Count; i++)
            {
                if (i == removedAt)
                {
                    DownloadsList.Children.Add(ListGlide.Key(RemovedRow(_dlRemoved!.Value), "removed"));
                    h += DlUndoRowHeight;
                }
                if (i == history.Count) break;
                var e = history[i];
                var row = HistoryRow(e);
                _dlHistoryRows.Add(row);
                row.Tag = new GlideKey("done:" + e.Path);
                DownloadsList.Children.Add(row);
                h += 40;
            }
        }
        _dlSel.Sync();
        h = Math.Ceiling(h) + 4;
        h = OnSide ? Math.Clamp(h, 96, Math.Max(DownloadsMaxHeight, _dlEmpty ? h : 0)) : TopPageHeight;
        if (Math.Abs(h - _dlTabHeight) > 0.5)
        {
            _dlTabHeight = h;
            DownloadsTab.Height = h;
            if (_state == IslandState.Expanded && _tab == Tab.Downloads)
                AnimateIslandSize(TargetSize(IslandState.Expanded), bigMove: false);
        }
    }

    private static TextBlock SectionTitle(string text) => new()
    {
        Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Color.FromArgb(0xB3, 255, 255, 255)), Margin = new Thickness(4, 2, 0, 4), Height = 15
    };

    /// <summary>"Recentes", with "Selecionar" (and "Marcar todos" while selecting) on the right.</summary>
    private FrameworkElement RecentTitle(int count)
    {
        var title = SectionTitle(Loc.T("dl.recent"));
        title.Margin = new Thickness(0);
        // tall enough for the "Limpar" pill: overhanging, it was cut by the list's scroller at the top
        title.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid { Height = 22, Margin = new Thickness(4, 0, 0, 4) };
        // how many, in a little green pill beside the title
        var countPill = new Border
        {
            CornerRadius = new CornerRadius(7.5), Height = 15, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x29, DoneGreen.R, DoneGreen.G, DoneGreen.B)),
            Child = new TextBlock { Text = count.ToString(), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(DoneGreen), VerticalAlignment = VerticalAlignment.Center }
        };
        grid.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { title, countPill } });

        Border Link(Action click, out TextBlock text)
        {
            text = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)) };
            var b = new Border { Child = text, Padding = new Thickness(7, 2, 7, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand, Tag = "noselect", VerticalAlignment = VerticalAlignment.Center };
            b.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                SoundService.Play(Sfx.Click);
                click();
            };
            return b;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        if (count >= 2)
        {
            _dlAllLink = Link(() => _dlSel.MarkAll(), out var all);
            _dlAllText = all;
            row.Children.Add(_dlAllLink);
            row.Children.Add(Link(() => _dlSel.SetMode(!_dlSel.Mode), out var select));
            _dlSelectText = select;
        }
        // the same "Limpar" pill as Copiados and Notificações
        var clear = ListPill(Glyph(0xE74D), Loc.T("dl.clear"), false, ClearDownloads);
        clear.Margin = new Thickness(6, 0, 0, 0);
        clear.Tag = "noselect";
        row.Children.Add(clear);
        // while files are marked, "Limpar" (which empties the whole list) steps aside for what marking is for
        _dlClearPill = clear;
        _dlDragHint = new TextBlock
        {
            Text = Loc.T("dl.dragsel"), FontSize = 10, Margin = new Thickness(8, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)), Visibility = Visibility.Collapsed
        };
        row.Children.Add(_dlDragHint);
        grid.Children.Add(row);
        return grid;
    }

    // ------------------------------------------------------------------ clearing the list (the files stay)

    private const double DlUndoRowHeight = 44, DlUndoSeconds = 5;
    private List<DownloadEntry>? _dlCleared;
    private DateTime _dlUndoUntil;
    private System.Windows.Threading.DispatcherTimer? _dlUndoTimer;
    private readonly List<FrameworkElement> _dlHistoryRows = new();

    private static void SlideRowAway(FrameworkElement row, TimeSpan delay, TimeSpan time)
    {
        var move = new TranslateTransform();
        row.RenderTransform = move;
        row.IsHitTestVisible = false;
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(20, time) { BeginTime = delay });
        row.BeginAnimation(OpacityProperty, new DoubleAnimation(0, time) { BeginTime = delay });
    }

    private async void ClearDownloads()
    {
        double stagger = Dur(30), fade = Dur(200);
        var rows = _dlHistoryRows.ToList();
        for (int i = 0; i < rows.Count; i++) SlideRowAway(rows[i], TimeSpan.FromMilliseconds(i * stagger), TimeSpan.FromMilliseconds(fade));
        await Task.Delay((int)(rows.Count * stagger + fade));
        _dlRemoved = null;
        _dlCleared = _dlHistory.Clear();
        StartUndo();
    }

    /// <summary>One way back at a time (clearing the list or taking one file off it), for 5 s.</summary>
    private void StartUndo()
    {
        _dlUndoTimer?.Stop();
        _dlUndoUntil = DateTime.UtcNow.AddSeconds(DlUndoSeconds);
        _dlUndoTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(DlUndoSeconds) };
        _dlUndoTimer.Tick += (_, _) => EndUndo();
        _dlUndoTimer.Start();
        UpdateDownloadsTab(force: true);
    }

    private void EndUndo()
    {
        _dlUndoTimer?.Stop();
        _dlCleared = null;
        _dlRemoved = null;
        UpdateDownloadsTab(force: true);
    }

    private void RemoveDownload(string path, FrameworkElement row)
    {
        var time = TimeSpan.FromMilliseconds(Dur(200));
        SlideRowAway(row, TimeSpan.Zero, time);
        Task.Delay(time).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            var list = _dlHistory.Entries;
            int at = list.ToList().FindIndex(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
            if (at < 0) return;
            _dlCleared = null;
            _dlRemoved = (list[at], at);
            _dlHistory.Remove(path);
            StartUndo();
        }));
    }

    /// <summary>The file just taken off the list and where it was: it waits there as "… saiu da lista · Desfazer".</summary>
    private (DownloadEntry entry, int at)? _dlRemoved;

    private FrameworkElement RemovedRow((DownloadEntry entry, int at) r) =>
        UndoRow(Loc.F("dl.removed", System.IO.Path.GetFileName(r.entry.Path)), () => _dlHistory.Put(r.entry, r.at), indent: 45);

    private FrameworkElement ClearedRow() => UndoRow(Loc.T("dl.cleared"), () => { if (_dlCleared is { } items) _dlHistory.Restore(items); });

    /// <summary>"Lista limpa" (or one file gone), a bar running out, and the way back.</summary>
    private FrameworkElement UndoRow(string text, Action undoIt, double indent = 4)
    {
        // (in the middle of the list, the text lines up with the file names around it)
        var grid = new Grid { Height = DlUndoRowHeight - 4, Margin = new Thickness(indent, 0, 2, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
        var scale = new ScaleTransform(1, 1);
        left.Children.Add(new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 6, 14, 0), Background = new SolidColorBrush(DoneGreen), RenderTransform = scale });
        // from where it really is: this row is drawn again whenever the tab is rebuilt (the island reopening, say)
        double secondsLeft = Math.Clamp((_dlUndoUntil - DateTime.UtcNow).TotalSeconds, 0, DlUndoSeconds);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(secondsLeft / DlUndoSeconds, 0, TimeSpan.FromSeconds(secondsLeft)));
        grid.Children.Add(left);
        var undo = ListPill("", Loc.T("dl.undo"), false, () =>
        {
            undoIt();
            EndUndo();
        });
        Grid.SetColumn(undo, 1);
        grid.Children.Add(undo);
        return grid;
    }

    private Button SmallButton(string glyph, string tip, Action click)
    {
        var b = new Button
        {
            Style = (Style)FindResource("IconButton"),
            Content = new TextBlock { FontFamily = (FontFamily)FindResource("IconFont"), Text = glyph, FontSize = 12 },
            Padding = new Thickness(7, 5, 7, 5),
            Margin = new Thickness(2, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = tip
        };
        b.Click += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            click();
        };
        return b;
    }

    private static readonly Color AlertRed = Color.FromRgb(0xFF, 0x6B, 0x6B);
    private const double HoldToCancelMs = 800;

    /// <summary>
    /// The ✕ of a download in progress: held down for 0.8 s (a red ring fills around it) it cancels; let go sooner,
    /// or slide off it, and it only shakes. Cancelling can't be undone, so one stray click must not do it.
    /// </summary>
    private FrameworkElement HoldToCancel(string partial)
    {
        var red = new SolidColorBrush(AlertRed);
        var shake = new TranslateTransform();
        var glyph = new TextBlock { FontFamily = (FontFamily)FindResource("IconFont"), Text = "", FontSize = 12, RenderTransform = shake };
        var b = new Button
        {
            Style = (Style)FindResource("IconButton"), Content = glyph, Padding = new Thickness(7, 5, 7, 5),
            VerticalAlignment = VerticalAlignment.Center, ToolTip = Loc.T("dl.cancel"), IsEnabled = _dlCanceling == null
        };
        var ring = new System.Windows.Shapes.Rectangle
        {
            RadiusX = 12, RadiusY = 12, Stroke = red, StrokeThickness = 1.5, IsHitTestVisible = false,
            StrokeDashArray = new DoubleCollection { 0, 1000 }
        };
        var cell = new Grid { Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        cell.Children.Add(b);
        cell.Children.Add(ring);

        int hold = 0;
        bool holding = false;
        double len = 0;
        void Start()
        {
            if (_dlCanceling != null) return;
            int id = ++hold;
            holding = true;
            // the dash pattern counts in stroke widths: one dash the length of the whole rounded outline
            double w = ring.ActualWidth - 1.5, h = ring.ActualHeight - 1.5, r = Math.Min(12, h / 2);
            len = (2 * (w + h) - (8 - 2 * Math.PI) * r) / 1.5;
            ring.StrokeDashArray = new DoubleCollection { len, len };
            glyph.Foreground = red;
            var fill = new DoubleAnimation(len, 0, TimeSpan.FromMilliseconds(HoldToCancelMs));
            fill.Completed += (_, _) =>
            {
                if (id != hold || !holding || !b.IsPressed) return;
                holding = false;
                SoundService.Play(Sfx.Click);
                CancelDownload(partial);
            };
            ring.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, fill);
        }
        void Stop()
        {
            if (!holding) return;
            holding = false;
            hold++;
            glyph.ClearValue(TextBlock.ForegroundProperty);
            ring.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, new DoubleAnimation(len, TimeSpan.FromMilliseconds(Dur(150))));
            var k = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(Dur(300)) };
            foreach (var (x, t) in new[] { (-3.0, 0.25), (3.0, 0.6), (0.0, 1.0) })
                k.KeyFrames.Add(new EasingDoubleKeyFrame(x, KeyTime.FromPercent(t)));
            shake.BeginAnimation(TranslateTransform.XProperty, k);
        }
        b.PreviewMouseLeftButtonDown += (_, _) => Start();
        b.PreviewMouseLeftButtonUp += (_, _) => Stop();
        b.LostMouseCapture += (_, _) => Stop();
        // sliding off while held: the button stops being pressed (it keeps the mouse, so moves still come here)
        b.MouseMove += (_, _) => { if (!b.IsPressed) Stop(); };
        return cell;
    }

    private FrameworkElement ActiveRow(DownloadFile f)
    {
        var green = new SolidColorBrush(DoneGreen);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var icon = new Grid { Width = 26, Height = 26, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.Children.Add(new Border { CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(Color.FromArgb(0x2E, DoneGreen.R, DoneGreen.G, DoneGreen.B)) });
        icon.Children.Add(new TextBlock
        {
            FontFamily = (FontFamily)FindResource("IconFont"), Text = "", FontSize = 12, Foreground = green,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        grid.Children.Add(icon);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
        var detail = new TextBlock { FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        texts.Children.Add(name);
        texts.Children.Add(detail);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        var pct = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = green, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
        Grid.SetColumn(pct, 2);
        grid.Children.Add(pct);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        string partial = f.PartialPath;
        buttons.Children.Add(SmallButton("", Loc.T("dl.folder"), () => ShowInFolder(partial)));
        buttons.Children.Add(HoldToCancel(partial));
        Grid.SetColumn(buttons, 3);
        grid.Children.Add(buttons);

        // progress bar under it
        var bar = new Grid { Height = 3, Margin = new Thickness(36, 7, 0, 0), ClipToBounds = true };
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(Color.FromArgb(0x1F, 255, 255, 255)) });
        var fill = new Border
        {
            CornerRadius = new CornerRadius(1.5), Background = green, HorizontalAlignment = HorizontalAlignment.Left, Width = 0,
            RenderTransform = new TranslateTransform(),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 6, Opacity = 0.9, Color = DoneGreen }
        };
        bar.Children.Add(fill);
        Grid.SetRow(bar, 1);
        Grid.SetColumnSpan(bar, 4);
        grid.Children.Add(bar);

        _dlRows[f.PartialPath] = (name, detail, pct, fill, bar);
        return new Border
        {
            Child = grid, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 8, 8, 8), Margin = new Thickness(0, 0, 0, 6),
            Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255))
        };
    }

    /// <summary>The icon and colour of a kind of file, by its extension.</summary>
    private static (string glyph, Color color) FileKind(string path)
    {
        string ext = System.IO.Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return ext switch
        {
            "mp4" or "mkv" or "webm" or "mov" or "avi" or "wmv" or "m4v" or "flv" or "ts" or "mpg" or "mpeg" => ("\uE714", Color.FromRgb(0xFF, 0x8A, 0x8A)),
            "mp3" or "wav" or "flac" or "m4a" or "ogg" or "aac" or "wma" or "opus" => ("\uEC4F", Color.FromRgb(0xFF, 0x7E, 0xB6)),
            "png" or "jpg" or "jpeg" or "gif" or "bmp" or "webp" or "svg" or "tif" or "tiff" or "ico" or "heic" or "avif" => ("\uEB9F", Color.FromRgb(0x7C, 0xC8, 0xFF)),
            "pdf" or "doc" or "docx" or "txt" or "rtf" or "odt" or "xls" or "xlsx" or "csv" or "ods" or "ppt" or "pptx" or "odp" or "md" or "epub" => ("\uE8A5", Color.FromRgb(0xE6, 0xE6, 0xEE)),
            "zip" or "rar" or "7z" or "tar" or "gz" or "bz2" or "xz" or "iso" => ("\uF012", Color.FromRgb(0xFF, 0xD3, 0x6B)),
            "exe" or "msi" or "msix" or "msixbundle" or "appx" or "bat" or "cmd" => ("\uECAA", Color.FromRgb(0xA7, 0x8B, 0xFA)),
            _ => ("\uE7C3", Color.FromRgb(0xC8, 0xC8, 0xD0))
        };
    }

    private FrameworkElement HistoryRow(DownloadEntry e)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // what kind of file it is, in a soft little circle (hidden while the check or the ring is showing)
        var (kindGlyph, kindColor) = FileKind(e.Path);
        var glyph = new Grid { Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center };
        glyph.Children.Add(new System.Windows.Shapes.Ellipse { Fill = new SolidColorBrush(Color.FromArgb(0x2E, kindColor.R, kindColor.G, kindColor.B)) });
        glyph.Children.Add(new TextBlock
        {
            FontFamily = (FontFamily)FindResource("IconFont"), Text = kindGlyph, FontSize = 12, Foreground = new SolidColorBrush(kindColor),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        var (badge, paintBadge) = SelBadge(DoneGreen, Color.FromRgb(0x06, 0x26, 0x10));
        badge.HorizontalAlignment = HorizontalAlignment.Center;
        badge.VerticalAlignment = VerticalAlignment.Center;
        var iconCell = new Grid { Margin = new Thickness(0, 0, 10, 0) };
        iconCell.Children.Add(glyph);
        iconCell.Children.Add(badge);
        grid.Children.Add(iconCell);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = System.IO.Path.GetFileName(e.Path), HorizontalAlignment = HorizontalAlignment.Left, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock
        {
            Text = FormatBytes(e.Size) + "  ·  " + Ago(e.Finished), HorizontalAlignment = HorizontalAlignment.Left, FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255))
        });
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        string path = e.Path;
        var folder = SmallButton("", Loc.T("dl.folder"), () => ShowInFolder(path));
        // the folder sits at the right edge, like the last button of the other lists; both it and the eraser show only on hover
        folder.Visibility = Visibility.Hidden;
        Grid.SetColumn(folder, 3);
        grid.Children.Add(folder);

        var row = new Border
        {
            Child = grid, CornerRadius = new CornerRadius(10), Padding = new Thickness(8.5, 2.5, 6.5, 2.5), Margin = new Thickness(0, 0, 0, 2),
            BorderThickness = new Thickness(1.5), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent, Cursor = Cursors.Hand, Height = 38, ToolTip = Loc.T("dl.open")
        };
        var remove = SmallButton("", Loc.T("dl.remove"), () => RemoveDownload(path, row));
        remove.Visibility = Visibility.Collapsed;
        Grid.SetColumn(remove, 2);
        grid.Children.Add(remove);
        bool hovering = false, isMarked = false;
        void Tint() => row.Background = isMarked
            ? new SolidColorBrush(Color.FromArgb(0x1C, DoneGreen.R, DoneGreen.G, DoneGreen.B))
            : hovering ? new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)) : Brushes.Transparent;
        row.MouseEnter += (_, _) => { hovering = true; remove.Visibility = folder.Visibility = Visibility.Visible; Tint(); };
        row.MouseLeave += (_, _) => { hovering = false; remove.Visibility = Visibility.Collapsed; folder.Visibility = Visibility.Hidden; Tint(); };
        _dlSel.Items.Add(new SelItem
        {
            Path = path,
            Element = row,
            WholeIsFile = false,
            Click = () =>
            {
                SoundService.Play(Sfx.Click);
                OpenFile(path);
            },
            Paint = (marked, mode) =>
            {
                isMarked = marked;
                Tint();
                row.BorderBrush = marked ? new SolidColorBrush(Color.FromArgb(0x99, DoneGreen.R, DoneGreen.G, DoneGreen.B)) : Brushes.Transparent;
                glyph.Visibility = marked || mode ? Visibility.Hidden : Visibility.Visible;
                paintBadge(marked, mode);
            }
        });
        return row;
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = d; p != null; p = VisualTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }

    private static void ShowInFolder(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir)) Process.Start("explorer.exe", $"\"{dir}\"");
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    private static void OpenFile(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    private void CancelDownload(string partial)
    {
        if (_dlCanceling != null || ActiveTransfer is not { Kind: TransferKind.Download } t) return;
        _dlCanceling = partial;
        UpdateDownloadsTab(force: true);
        Task.Run(() => DownloadCanceller.Cancel(t)).ContinueWith(r => Dispatcher.BeginInvoke(() =>
        {
            _dlCanceling = null;
            UpdateDownloadsTab(force: true);
        }));
    }
}

/// <summary>A finished download kept in the Downloads tab.</summary>
public sealed record DownloadEntry(string Path, long Size, DateTime Finished);

/// <summary>The last 10 finished downloads (files you deleted drop out), saved next to the settings.</summary>
public sealed class DownloadHistory
{
    private const int Max = 10;
    private static readonly string FilePath = System.IO.Path.Combine(AppSettings.Folder, "downloads.json");
    private List<DownloadEntry> _list = new();
    private DateTime _checked;

    private static bool DriveThere(string path) => System.IO.Path.GetPathRoot(path) is { Length: > 0 } root && Directory.Exists(root);

    public IReadOnlyList<DownloadEntry> Entries
    {
        get
        {
            // (read many times a second: the disk is asked at most every 10 s; a drive not there now — unplugged — drops nothing)
            if ((DateTime.UtcNow - _checked).TotalSeconds < 10) return _list;
            _checked = DateTime.UtcNow;
            int before = _list.Count;
            _list = _list.Where(e => File.Exists(e.Path) || !DriveThere(e.Path)).ToList();
            if (_list.Count != before) Save();
            return _list;
        }
    }

    public void Load()
    {
        SafeFile.TryRead(FilePath, out List<DownloadEntry>? list);
        _list = list ?? new();
    }

    public void Add(string path)
    {
        long size = 0;
        try { size = new FileInfo(path).Length; } catch { }
        _list.RemoveAll(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        _list.Insert(0, new DownloadEntry(path, size, DateTime.UtcNow));
        if (_list.Count > Max) _list.RemoveRange(Max, _list.Count - Max);
        Save();
    }

    public void Remove(string path)
    {
        _list.RemoveAll(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    /// <summary>Empties the list and hands back what was in it (only the list: the files stay).</summary>
    public List<DownloadEntry> Clear()
    {
        var old = _list;
        _list = new();
        Save();
        return old;
    }

    /// <summary>Puts one taken-off file back where it was.</summary>
    public void Put(DownloadEntry entry, int at)
    {
        _list.RemoveAll(e => string.Equals(e.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
        _list.Insert(Math.Clamp(at, 0, _list.Count), entry);
        if (_list.Count > Max) _list.RemoveRange(Max, _list.Count - Max);
        Save();
    }

    /// <summary>Puts cleared items back, after anything that finished in the meantime.</summary>
    public void Restore(IEnumerable<DownloadEntry> items)
    {
        _list = _list.Concat(items.Where(i => !_list.Any(e => string.Equals(e.Path, i.Path, StringComparison.OrdinalIgnoreCase)))).Take(Max).ToList();
        Save();
    }

    private void Save()
    {
        try
        {
            SafeFile.Write(FilePath, JsonSerializer.Serialize(_list));
        }
        catch
        {
            // not important
        }
    }
}
