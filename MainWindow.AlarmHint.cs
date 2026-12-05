using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Notchy;

// A small bell on the closed island while an alarm is set. When 10 minutes are left the alarm's time shows next to it
// for 15 seconds, and the idle island stretches to fit. Only on the idle island and with music.
// After it, in the island's last corner: a little lilac moon while notifications' "Não perturbe" is on.
public partial class MainWindow
{
    private const double AlarmHintGap = 8, AlarmBellSize = 12, AlarmTimeGap = 4, IdleHintEdge = 13, QuietMoonSize = 12, QuietMoonGap = 6;
    private static readonly TimeSpan AlarmSoon = TimeSpan.FromMinutes(10), AlarmSoonShown = TimeSpan.FromSeconds(15);
    private DateTime? _soonFor;
    private DateTime _soonUntil;
    private static readonly Geometry BellGeometry = Geometry.Parse(
        "M12,2.5 A1.6,1.6 0 0 0 10.4,4.1 V4.6 A6.5,6.5 0 0 0 5.5,11 V14.6 L3.8,17.2 C3.5,17.7 3.8,18.4 4.5,18.4 H19.5 C20.2,18.4 20.5,17.7 20.2,17.2 " +
        "L18.5,14.6 V11 A6.5,6.5 0 0 0 13.6,4.6 V4.1 A1.6,1.6 0 0 0 12,2.5 Z M9.6,20 A2.5,2.5 0 0 0 14.4,20 Z");

    private FrameworkElement? _idleBell, _musicBell, _idleMoon, _musicMoon, _claudeMoon;
    private bool _quietShown, _moonUp; // (on / still on screen, fading out included)
    private const double SideHintEdge = 12, SideHintGap = 4;
    private StackPanel? _compactRight; // (the music's right column: the wave, then the bell's row)
    private TextBlock? _idleSoon, _musicSoon;
    private bool _alarmHas;
    private string? _alarmSoon;
#if DEBUG
    private (bool has, string? soon)? _alarmHintForced; // (snapshot test)
#endif

    private (FrameworkElement host, FrameworkElement bell, TextBlock time) MakeAlarmHint()
    {
        var glow = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 6, Opacity = 0.6, Color = TimerColor };
        var bell = new Viewbox
        {
            Width = AlarmBellSize, Height = AlarmBellSize, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, Effect = glow,
            Child = new Canvas { Width = 24, Height = 24, Children = { new Path { Data = BellGeometry, Fill = new SolidColorBrush(TimerColor) } } }
        };
        var time = new TextBlock
        {
            FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(TimerColor), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(AlarmTimeGap, 0, 0, 0), Visibility = Visibility.Collapsed
        };
        var host = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        host.Children.Add(bell);
        host.Children.Add(time);
        host.Children.Add(new TextBlock
        {
            Text = "\uE708", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = QuietMoonSize - 1, Width = QuietMoonSize, TextAlignment = TextAlignment.Center,
            Foreground = new SolidColorBrush(FocusColor), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(QuietMoonGap, 0, 0, 0), Visibility = Visibility.Collapsed, Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(),
            Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 6, Opacity = 0.7, Color = FocusColor }
        });
        return (host, bell, time);
    }

    /// <summary>Notifications' "Não perturbe" is on (and notifications are on at all).</summary>
    private bool QuietSign => S.NotifyQuiet && S.NotifyEnabled && _notices.Available;

    /// <summary>The moon in the closed island's corner comes (turning in) or goes, as "Não perturbe" is turned on or off.</summary>
    private void UpdateQuietSign()
    {
        if (_idleMoon == null || _musicMoon == null) return;
        bool on = QuietSign;
        if (on == _quietShown) return;
        _quietShown = on;
        var time = TimeSpan.FromMilliseconds(Dur(on ? 420 : 200));
        if (on)
        {
            _moonUp = true;
            Refit();
        }
        foreach (var moon in new[] { _idleMoon, _musicMoon, _claudeMoon! })
        {
            var fade = new DoubleAnimation(on ? 1 : 0, time);
            if (!on) fade.Completed += (_, _) =>
            {
                if (_quietShown || !_moonUp) return;
                _moonUp = false;
                Refit();
            };
            moon.BeginAnimation(OpacityProperty, fade);
            var spin = moon.RenderTransform as RotateTransform ?? (moon.RenderTransform as TransformGroup)?.Children[0] as RotateTransform;
            if (on) spin?.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(-60, 0, time) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } });
        }
        void Refit()
        {
            UpdateAlarmHint(force: true);
            if (_state == IslandState.Idle) AnimateIslandSize(TargetSize(IslandState.Idle), bigMove: false);
            if (_compactMode == CompactMode.Music) FitCompactText();
            else if (_state == IslandState.Compact && MoonBesideRight(_compactMode)) AnimateIslandSize(TargetSize(IslandState.Compact), bigMove: false);
        }
    }

    /// <summary>The moon's room, with its gap, while it shows.</summary>
    private double QuietMoonRoom => _moonUp ? QuietMoonGap + QuietMoonSize : 0;

    /// <summary>The other looks with the moon after what's on their right (paused music's wave, the focus' / timer's time).</summary>
    private static bool MoonBesideRight(CompactMode m) => m is CompactMode.MusicPaused or CompactMode.Focus or CompactMode.Timer;

    /// <summary>The room those looks get for it (at the top; standing, the pill measures it).</summary>
    private double CompactMoonExtra(CompactMode m) => MoonBesideRight(m) && _moonUp && !OnSide ? AlarmHintGap + QuietMoonRoom : 0;

    private void InitAlarmHint()
    {
        var idle = MakeAlarmHint();
        ((FrameworkElement)idle.host).HorizontalAlignment = HorizontalAlignment.Right;
        ((FrameworkElement)idle.host).Margin = new Thickness(0, 0, IdleHintEdge, 0);
        IdlePanel.Children.Add(idle.host);
        (_idleBell, _idleSoon) = (idle.bell, idle.time);
        _idleMoon = (FrameworkElement)((Panel)idle.host).Children[2];

        var music = MakeAlarmHint();
        ((FrameworkElement)music.host).Margin = new Thickness(AlarmHintGap, 0, 0, 0);
        CompactAlarm.Children.Add(music.host);
        (_musicBell, _musicSoon) = (music.bell, music.time);
        _musicMoon = (FrameworkElement)((Panel)music.host).Children[2];

        // Claude's island: in its corner too (its eyes stay in the middle)
        var claude = MakeAlarmHint();
        _claudeMoon = (FrameworkElement)((Panel)claude.host).Children[2];
        ((Panel)claude.host).Children.Remove(_claudeMoon);
        _claudeMoon.HorizontalAlignment = HorizontalAlignment.Right;
        _claudeMoon.Margin = new Thickness(0, 0, IdleHintEdge, 0);
        ClaudePanel.Children.Add(_claudeMoon);
    }

    /// <summary>The idle island: the usual width, or stretched so the time fits without touching the eyes.</summary>
    private double IdleWidth
    {
        get
        {
            // standing: the alarm's time takes the bell's place above the eyes; with the calendar's dot beside it, the
            // pill widens a little for its 15 seconds so neither touches the edge
            if (OnSide)
            {
                if (_alarmSoon == null || _idleSoon == null) return SidePillWidth;
                double row = MeasureText(_idleSoon, _alarmSoon) + (_calSign != null ? CalDotSize + SideHintGap : 0);
                return Math.Max(SidePillWidth, Math.Ceiling(row + 2 * 7));
            }
            if (_alarmSoon == null || _idleSoon == null) return 120;
            double hint = IdleHintEdge + AlarmBellSize + AlarmTimeGap + MeasureText(_idleSoon, _alarmSoon) + QuietMoonRoom;
            return Math.Max(120, Math.Ceiling(2 * (21 + hint)));
        }
    }

    /// <summary>Standing on a side: the resting pill (the signs above and under the eyes fit in it).</summary>
    private double IdlePillHeight => SidePillHeight;

    /// <summary>The room the bell (and the time) take beside the music's visualizer.</summary>
    private double CompactAlarmExtra
    {
        get
        {
            if (_compactMode != CompactMode.Music || (!_alarmHas && _calSign == null && !_moonUp) || _musicSoon == null) return 0;
            double extra = AlarmHintGap + (_calSign != null ? CalDotSize + CalDotGap : 0);
            if (_alarmHas) extra += AlarmBellSize + (_alarmSoon == null ? 0 : AlarmTimeGap + MeasureText(_musicSoon, _alarmSoon));
            return extra + QuietMoonRoom;
        }
    }

    private void UpdateAlarmHint(bool force = false)
    {
        if (_idleBell == null || _musicBell == null || _idleSoon == null || _musicSoon == null) return;
        bool has;
        string? soon = null;
#if DEBUG
        if (_alarmHintForced is { } f) (has, soon) = f;
        else
#endif
        {
            var next = _clock.NextAlarm();
            has = next != null;
            if (next is { } n && n.at - DateTime.Now <= AlarmSoon)
            {
                // once per alarm, and the 15 seconds only start when the time can actually be seen
                bool visible = _state == IslandState.Idle || (_state == IslandState.Compact && _compactMode == CompactMode.Music);
                if (_soonFor != n.at && visible)
                {
                    _soonFor = n.at;
                    _soonUntil = DateTime.UtcNow + AlarmSoonShown;
                }
                if (_soonFor == n.at && DateTime.UtcNow < _soonUntil) soon = FormatClock(n.at);
            }
        }
        bool changed = has != _alarmHas || soon != _alarmSoon;
        if (!changed && !force) return;
        _alarmHas = has;
        _alarmSoon = soon;

        var fade = TimeSpan.FromMilliseconds(Dur(220));
        // (standing on a side, the alarm's time takes the bell's place for its 15 seconds)
        bool bellOut = OnSide && soon != null;
        _idleBell.BeginAnimation(OpacityProperty, new DoubleAnimation(has && !bellOut ? 1 : 0, fade));
        _idleBell.Visibility = bellOut ? Visibility.Collapsed : Visibility.Visible;
        bool music = _compactMode == CompactMode.Music;
        _musicBell.BeginAnimation(OpacityProperty, new DoubleAnimation(has && music ? 1 : 0, fade));
        foreach (var t in new[] { _idleSoon, _musicSoon })
        {
            t.Text = soon ?? "";
            t.Visibility = soon == null || t == _musicSoon && !music ? Visibility.Collapsed : Visibility.Visible;
        }
        _musicBell.Visibility = has && music ? Visibility.Visible : Visibility.Collapsed;
        if (_musicCalDot != null) _musicCalDot.Visibility = _calSign != null && music ? Visibility.Visible : Visibility.Collapsed;
        bool moonHere = music || MoonBesideRight(_compactMode);
        if (_idleMoon != null && _musicMoon != null && _claudeMoon != null)
        {
            _idleMoon.Visibility = _claudeMoon.Visibility = _moonUp ? Visibility.Visible : Visibility.Collapsed;
            _musicMoon.Visibility = _moonUp && moonHere ? Visibility.Visible : Visibility.Collapsed;
        }
        // (standing, the moon isn't in it: it's under the wave / the time, the rest above the cover)
        CompactAlarm.Visibility = (has || _calSign != null) && music || !OnSide && _moonUp && moonHere ? Visibility.Visible : Visibility.Collapsed;
        if (OnSide && _idleBell.Parent is FrameworkElement hint)
        {
            // standing, at rest: the calendar's dot and the bell (or the alarm's time) side by side above the eyes, centred
            // together; the moon under them
            double hostW = !has ? 0 : soon != null ? MeasureText(_idleSoon, soon) : AlarmBellSize;
            bool both = _calSign != null && has;
            double rowH = soon != null ? Math.Ceiling(_idleSoon.FontSize * 1.33) : AlarmBellSize;
            _idleCalDot.Margin = new Thickness(0, SideHintEdge + (rowH - CalDotSize) / 2, both ? hostW + SideHintGap : 0, 0);
            hint.Margin = new Thickness(both ? CalDotSize + SideHintGap : 0, SideHintEdge, 0, 0);
        }
        bool resized = Math.Abs(IdlePanel.Width - IdleWidth) > 0.5; // (e.g. the calendar's dot came beside the alarm's time)
        IdlePanel.Width = IdleWidth;
        if (OnSide) IdlePanel.Height = IdlePillHeight;
        if (!changed && resized && _state == IslandState.Idle) AnimateIslandSize(TargetSize(IslandState.Idle), bigMove: false);
        if (!changed) return;
        if (_state == IslandState.Idle) AnimateIslandSize(TargetSize(IslandState.Idle), bigMove: false);
        if (_compactMode == CompactMode.Music) FitCompactText();
    }
}
