using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Notchy;

/// <summary>
/// Music playing while the quick note is open: the music island comes off as a pill of its own and goes down under the note; when the note closes it
/// goes back up and is the island again. It isn't a copy: the island's own music panel (cover, line, wave, bell) moves into the pill and back.
/// </summary>
public partial class MainWindow
{
    private const double QuickPillGap = 7, QuickPillRadius = 17, QuickSplitMs = 340; // (as long as the island takes to change size)
    private const double QuickMusicGrace = 1.2;                                      // seconds: the gap between two songs doesn't take it away

    private readonly Grid _quickPill = new() { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, Background = Brushes.Transparent, UseLayoutRounding = false }; // (as the island: it slides between pixels)
    private readonly Border _quickPillBody = new() { CornerRadius = new CornerRadius(QuickPillRadius) };
    private readonly Grid _quickPillHost = new() { ClipToBounds = true };
    private Panel _musicHome = null!; // the island's panels, and the music's place among them
    private int _musicHomeAt;

    private bool _quickPillOn, _quickPillFading;
    /// <summary>The note is closing: its card goes up while the pill takes the island's place back.</summary>
    private bool _quickLeaving;
    private double _quickSplit, _quickSplitFrom, _quickSplitTo, _quickSplitAt = -100; // 0: the pill is where the music island is; 1: under the note
    private double _quickMusicAt = -100, _quickPillBottom;

    /// <summary>What the generic panel (<see cref="CompactPanel"/>) is showing: the island's mode, or the music while it's in the pill.</summary>
    private CompactMode PanelMode => _quickPillOn ? CompactMode.Music : _compactMode;

    private void InitQuickPill()
    {
        _quickPill.Children.Add(_quickPillBody);
        _quickPill.Children.Add(_quickPillHost);
        _quickPill.RenderTransform = new ScaleTransform(1, 1);
        _quickPill.MouseLeftButtonUp += (_, e) => e.Handled = true;
        var parent = (Panel)Island.Parent;
        parent.Children.Insert(parent.Children.IndexOf(Island), _quickPill); // behind the island: it comes out from under it
    }

    private Size MusicSize => OnSide ? PillSize(IslandState.Compact) : new Size(_musicCompactWidth, 34);

    // ---- on a side the lyric stands, and a long line can need more than what's left under the note: the two go up together, just enough (and stay
    //      there till the note closes: nothing sways while you type). A long line makes the pill wider first.

    private const double QuickEdge = 8, QuickWideStep = 24;
    private const int QuickLyricLines = 4; // (the music is in second place here: a longer line makes the pill wider, not taller)
    private double _quickLift, _quickLiftAt = -100;

    /// <summary>The music's size in the pill: standing, up to 4 lines of lyric, and no taller than the room there is under the note.</summary>
    private Size FitMusicSize()
    {
        if (!OnSide) return MusicSize;
        double width = LyricPillWidth, sc = S.SizeScale;
        double room = _quickLeaving ? double.PositiveInfinity : (ActualHeight - 2 * QuickEdge) / sc - _quickHeight - QuickPillGap;
        Size size;
        do
        {
            SetLyricPillWidth(width);
            size = MusicSize;
            width += QuickWideStep;
        } while (!_quickLeaving && width <= QuickWidth && (size.Height > room || CompactText.DesiredSize.Height > (QuickLyricLines + 0.5) * CompactText.FontSize * CompactText.FontFamily.LineSpacing));
        return size;
    }

    /// <summary>Up as much as a pill this tall needs (0: back to the middle). Closing, the card goes into the edge from where it is.</summary>
    private void LiftQuick(double pillHeight)
    {
        if (_quickLeaving) return;
        double sc = S.SizeScale, middle = ActualHeight / 2, half = _quickHeight * sc / 2, lift = 0;
        if (OnSide && _quickPillOn && !_quickPillFading)
        {
            double over = middle + half + (QuickPillGap + pillHeight) * sc + QuickEdge - ActualHeight;
            lift = Math.Max(0, Math.Min(Math.Max(_quickLift, over), middle - half - QuickEdge));
        }
        if (Math.Abs(lift - _quickLift) < 0.5) return;
        _quickLift = lift;
        _quickLiftAt = AnimNow;
        IslandDrop.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-lift, TimeSpan.FromMilliseconds(Dur(QuickSplitMs))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        FollowQuickFrames();
    }

    /// <summary>The music changed size (a longer line): the island follows, or the pill.</summary>
    private void ResizeMusic()
    {
        if (!_quickPillOn)
        {
            if (_state == IslandState.Compact) AnimateIslandSize(TargetSize(IslandState.Compact), bigMove: false);
            return;
        }
        var size = FitMusicSize();
        SizeMusicPanel(size);
        LiftQuick(size.Height);
        var time = TimeSpan.FromMilliseconds(Dur(QuickSplitMs));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _quickPill.BeginAnimation(WidthProperty, new DoubleAnimation(size.Width, time) { EasingFunction = ease });
        _quickPill.BeginAnimation(HeightProperty, new DoubleAnimation(size.Height, time) { EasingFunction = ease });
        // (standing on a side, a line that just changed can still measure as the last one: checked again once settled, as the island does)
        if (OnSide)
            Dispatcher.InvokeAsync(() =>
            {
                if (_quickPillOn && OnSide && FitMusicSize() is var now && (Math.Abs(now.Width - size.Width) > 1 || Math.Abs(now.Height - size.Height) > 1)) ResizeMusic();
            }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>The same line in more or less room (not a new one): the cover and the wave stay at the pill's ends as it changes.</summary>
    private void GlideMusicPanel(double from, double to)
    {
        if (OnSide || Math.Abs(from - to) < 1) return;
        CompactPanel.BeginAnimation(WidthProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(Dur(QuickSplitMs))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void SizeMusicPanel(Size size)
    {
        CompactPanel.BeginAnimation(WidthProperty, null);
        CompactPanel.Width = size.Width;
        if (OnSide) CompactPanel.Height = size.Height;
    }

    /// <summary>The music goes to the pill. <paramref name="fromIsland"/>: the island is showing it now, and the pill takes over right where it is.</summary>
    private void ShowQuickPill(bool fromIsland)
    {
        var island = new Size(Island.ActualWidth, Math.Max(0, Island.ActualHeight - _topHidden));
        _quickPillOn = true;
        _quickPillFading = false;
        _musicHome = (Panel)CompactPanel.Parent;
        _musicHomeAt = _musicHome.Children.IndexOf(CompactPanel);
        _musicHome.Children.Remove(CompactPanel);
        _quickPillHost.Children.Add(CompactPanel);
        CompactPanel.BeginAnimation(OpacityProperty, null);
        CompactPanel.Opacity = 1;
        CompactPanel.Visibility = Visibility.Visible;
        ConfigureCompact();
        var size = FitMusicSize();
        SizeMusicPanel(size);
        _quickPill.BeginAnimation(WidthProperty, null);
        _quickPill.BeginAnimation(HeightProperty, null);
        _quickPill.Width = fromIsland ? island.Width : size.Width;
        _quickPill.Height = fromIsland ? island.Height : size.Height;
        _quickPill.Visibility = Visibility.Visible;
        _quickPill.BeginAnimation(OpacityProperty, fromIsland ? null : new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(240))));
        _quickPill.Opacity = 1;
        _quickSplit = fromIsland ? 0 : 1;
        SplitQuickTo(1);
        if (fromIsland)
        {
            ResizeMusic(); // (from the island's size to the pill's: a long line has less room here)
            GlideMusicPanel(island.Width, size.Width);
        }
        else LiftQuick(size.Height);
        // the note's card comes out of the edge
        if (fromIsland) SetIslandSizeNow(OnSide ? 0 : island.Width, OnSide ? island.Height : _topHidden);
        PlaceQuickPill();
    }

    private void SplitQuickTo(double to)
    {
        (_quickSplitFrom, _quickSplitTo, _quickSplitAt) = (_quickSplit, to, AnimNow);
        FollowQuickFrames();
    }

    private void FollowQuickFrames()
    {
        CompositionTarget.Rendering -= OnQuickSplitFrame;
        CompositionTarget.Rendering += OnQuickSplitFrame;
    }

    /// <summary>While it moves: at the monitor's own rate, like the island beside it (the usual frame loop may be slower).</summary>
    private void OnQuickSplitFrame(object? sender, EventArgs e)
    {
        UpdateQuickPill();
        if (!_quickPillOn || _quickSplit == _quickSplitTo && (AnimNow - _quickLiftAt) * 1000 > Dur(QuickSplitMs) + 50) CompositionTarget.Rendering -= OnQuickSplitFrame;
    }

    /// <summary>The note's card goes back into the edge as the pill comes up to its place.</summary>
    private void MergeQuickPill()
    {
        _quickLeaving = true;
        Fade(_quickPanel, false);
        double was = CompactPanel.ActualWidth;
        FitCompactText(); // (its usual room again)
        var size = MusicSize;
        GlideMusicPanel(was, size.Width);
        var time = TimeSpan.FromMilliseconds(Dur(QuickSplitMs));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Island.BeginAnimation(WidthProperty, new DoubleAnimation(OnSide ? 0 : size.Width, time) { EasingFunction = ease });
        Island.BeginAnimation(HeightProperty, new DoubleAnimation(OnSide ? size.Height : _topHidden, time) { EasingFunction = ease });
        SplitQuickTo(0);
    }

    /// <summary>The pill got there: from this frame on it's the island, with the same size and the same panel.</summary>
    private void FinishQuickMerge()
    {
        double width = _quickPill.Width, height = _quickPill.Height;
        _quickLeaving = false;
        ReturnMusicPanel(asIsland: true);
        IslandDrop.BeginAnimation(TranslateTransform.YProperty, null); // (already out of sight in the edge: in the middle at once)
        SetIslandSizeNow(width, height + _topHidden);
        UpdateState();
    }

    /// <summary>Back among the island's panels. <paramref name="asIsland"/>: the island shows it from this very frame on; otherwise it's out of sight
    /// at once (fading there, it blinked over the note).</summary>
    private void ReturnMusicPanel(bool asIsland = false)
    {
        if (!_quickPillOn) return;
        _quickPillOn = _quickPillFading = false;
        LiftQuick(0);
        if (OnSide) SetLyricPillWidth(LyricPillWidth);
        _quickPillHost.Children.Remove(CompactPanel);
        _musicHome.Children.Insert(_musicHomeAt, CompactPanel);
        _quickPill.BeginAnimation(OpacityProperty, null);
        _quickPill.Visibility = Visibility.Collapsed;
        if (asIsland) return;
        CompactPanel.BeginAnimation(OpacityProperty, null);
        CompactPanel.Opacity = 0;
        CompactPanel.Visibility = Visibility.Hidden;
        CompactPanel.IsHitTestVisible = false;
    }

    /// <summary>The music stopped with the note still open.</summary>
    private void FadeQuickPill()
    {
        _quickPillFading = true;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(Dur(200)));
        fade.Completed += (_, _) => { if (_quickPillFading) ReturnMusicPanel(); };
        _quickPill.BeginAnimation(OpacityProperty, fade);
    }

    private void UpdateQuickPill()
    {
        if (!_quickShown && !_quickPillOn) return;
        bool music = DecideCompactWithoutTransfer() == CompactMode.Music;
        if (music) _quickMusicAt = AnimNow;
        bool noteUp = _quickShown && _state == IslandState.Compact && _compactMode == CompactMode.QuickNote;
        if (!_quickPillOn && music && noteUp) ShowQuickPill(fromIsland: false);
        if (!_quickPillOn) return;

        if (_ring != null || FullscreenHidesIsland)
        {
            // (an alarm takes the island: the music waits until the note is back)
            bool leaving = _quickLeaving;
            _quickLeaving = false;
            ReturnMusicPanel();
            if (leaving) UpdateState();
            return;
        }
        if (!_quickLeaving && !_quickPillFading && AnimNow - _quickMusicAt > QuickMusicGrace) FadeQuickPill();

        double k = Math.Clamp((AnimNow - _quickSplitAt) * 1000 / Math.Max(1, Dur(QuickSplitMs)), 0, 1);
        _quickSplit = _quickSplitFrom + (_quickSplitTo - _quickSplitFrom) * (1 - Math.Pow(1 - k, 3)); // (the island's own easing)
        if (_quickLeaving && k >= 1) FinishQuickMerge();
        else PlaceQuickPill();
    }

    private void PlaceQuickPill()
    {
        double sc = S.SizeScale, p = _quickSplit, h = _quickPill.Height, top;
        var at = Island.TransformToAncestor(this).Transform(new Point(0, 0));
        double islandHeight = Island.Height * sc; // (where the animation is now: ActualHeight is a frame behind)
        double tuck = 0;
        if (OnSide)
        {
            double middle = at.Y + Island.ActualHeight * sc / 2;
            double home = ActualHeight / 2 - h * sc / 2, under = middle + islandHeight / 2 + QuickPillGap * sc;
            top = home + (under - home) * p;
        }
        else
        {
            top = at.Y + islandHeight + QuickPillGap * sc * p;
            if (_topHidden > 0) tuck = QuickPillRadius * (1 - p); // (hanging from the edge, its upper corners only round as it lets go)
        }
        double radius = OnSide ? Math.Clamp(Math.Min(_quickPill.Width, h) / 2, 8, 26) : QuickPillRadius;
        var scale = (ScaleTransform)_quickPill.RenderTransform;
        scale.ScaleX = scale.ScaleY = sc;
        _quickPill.RenderTransformOrigin = new Point(!OnSide ? 0.5 : PlaceRight ? 1 : 0, 0);
        _quickPill.HorizontalAlignment = !OnSide ? HorizontalAlignment.Center : PlaceRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        _quickPill.Margin = new Thickness(0, top, 0, 0);
        _quickPillBody.Margin = new Thickness(0, -tuck, 0, 0);
        _quickPillBody.CornerRadius = !OnSide ? new CornerRadius(radius) : PlaceRight ? new CornerRadius(radius, 0, 0, radius) : new CornerRadius(0, radius, radius, 0);
        _quickPillBody.Background = Island.Background;
        _quickPillBottom = top + h * sc;
    }
}
