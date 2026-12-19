using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// What every scrolling list shares with the alarms' row: the items turn transparent at an edge that has more behind
/// it, and the wheel glides there instead of jumping.
/// </summary>
internal static class ScrollPolish
{
    public const double FadeWidth = 34; // (the alarms' AlarmFade)

    /// <summary>Fades the content at the start/end edge while there's more to scroll that way.</summary>
    public static void Fade(ScrollViewer sv, bool horizontal)
    {
        // (in pixels over what you see: a relative mask would stretch over the whole content, scrolled-away part too)
        var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = horizontal ? new Point(1, 0) : new Point(0, 1), MappingMode = BrushMappingMode.Absolute };
        foreach (var o in new[] { 0.0, 0.0, 1.0, 1.0 }) mask.GradientStops.Add(new GradientStop(Colors.Black, o));
        sv.OpacityMask = mask;
        FrameworkElement on = sv;
        bool? fadeA = null, fadeB = null;
        double size = 0;
        // only the scrolled content fades, not a scroll bar beside it (the Settings window shows one)
        sv.Loaded += (_, _) =>
        {
            if (sv.Template?.FindName("PART_ScrollContentPresenter", sv) is not FrameworkElement p || p == on) return;
            sv.OpacityMask = null;
            p.OpacityMask = mask;
            on = p;
            size = 0;
            Update();
        };
        void Update()
        {
            double length = horizontal ? on.ActualWidth : on.ActualHeight;
            if (length < 1) return;
            double at = horizontal ? sv.HorizontalOffset : sv.VerticalOffset, max = horizontal ? sv.ScrollableWidth : sv.ScrollableHeight;
            bool a = at > 2, b = at < max - 2;
            if (a == fadeA && b == fadeB && length == size) return;
            fadeA = a;
            fadeB = b;
            size = length;
            mask.EndPoint = horizontal ? new Point(length, 0) : new Point(0, length);
            double f = Math.Min(FadeWidth / length, 0.3);
            var time = TimeSpan.FromMilliseconds(200 * AppSettings.Current.SpeedFactor);
            var st = mask.GradientStops;
            st[0].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(a ? Colors.Transparent : Colors.Black, time));
            st[1].BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(a ? f : 0, time));
            st[2].BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(b ? 1 - f : 1, time));
            st[3].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(b ? Colors.Transparent : Colors.Black, time));
        }
        sv.ScrollChanged += (_, _) => Update();
        sv.SizeChanged += (_, _) => Update();
    }

    /// <summary>
    /// The island's thin glowing bar, and the wheel's glide, on something that brings its own ScrollViewer (a text box, a list) or on a
    /// <see cref="GlideScrollViewer"/>. The bar shows while the mouse is there or while it scrolls; it can be dragged, and a click on its
    /// track glides there. It lies over the content's right edge (10 px), so the content never changes width because of it.
    /// </summary>
    public static void Glow(Control box)
    {
        box.Resources[typeof(ScrollBar)] = Application.Current.FindResource("GlowScrollBar");
        bool ready = false;
        box.Loaded += (_, _) =>
        {
            box.ApplyTemplate(); // (loaded while its tab is hidden)
            if (ready || Viewer(box) is not { } sv) return;
            ready = true;
            var glide = (sv as GlideScrollViewer)?.Glide ?? new WheelGlide(sv);
            if (sv is not GlideScrollViewer) box.PreviewMouseWheel += (_, e) => glide.Wheel(e);
            box.PreviewKeyDown += (_, _) => glide.Stop();
            box.PreviewMouseDown += (_, _) => glide.Stop();
            sv.ApplyTemplate();
            var bars = new[] { "PART_VerticalScrollBar", "PART_HorizontalScrollBar" }.Select(n => sv.Template.FindName(n, sv)).OfType<ScrollBar>().ToArray();
            void Show(bool on)
            {
                foreach (var b in bars) b.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds((on ? 160 : 260) * AppSettings.Current.SpeedFactor)));
            }
            var rest = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.1) };
            rest.Tick += (_, _) => { rest.Stop(); if (!box.IsMouseOver) Show(false); };
            sv.ScrollChanged += (_, e) =>
            {
                if (e.OriginalSource != sv || e.VerticalChange == 0 && e.HorizontalChange == 0) return;
                if (!rest.IsEnabled && !box.IsMouseOver) Show(true);
                rest.Stop();
                rest.Start();
            };
            box.MouseEnter += (_, _) => Show(true);
            box.MouseLeave += (_, _) => { if (!rest.IsEnabled) Show(false); };
            foreach (var bar in bars.Where(b => b.Orientation == Orientation.Vertical))
                bar.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    if (bar.Track is not { } track || track.Thumb.IsMouseOver) return;
                    e.Handled = true;
                    glide.To(track.ValueFromPoint(e.GetPosition(track)));
                };
        };
    }

    private static ScrollViewer? Viewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Viewer(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
}

/// <summary>The wheel's glide on a ScrollViewer: each notch adds to the trip, and every frame goes part of what's left.</summary>
internal sealed class WheelGlide
{
    private readonly ScrollViewer _sv;
    private double _target, _at;
    private bool _moving;
    private TimeSpan _last;

    public WheelGlide(ScrollViewer sv)
    {
        _sv = sv;
        sv.Unloaded += (_, _) => Stop();
    }

    /// <summary>Glides to an offset, instead of jumping there.</summary>
    public void To(double offset)
    {
        _target = Math.Clamp(offset, 0, _sv.ScrollableHeight);
        if (_moving) return;
        _moving = true;
        _at = _sv.VerticalOffset;
        _last = TimeSpan.Zero;
        CompositionTarget.Rendering += Frame;
    }

    /// <summary>One turn of the wheel (left alone when there's nothing to scroll).</summary>
    public void Wheel(MouseWheelEventArgs e)
    {
        if (e.Handled || _sv.ScrollableHeight <= 1) return;
        e.Handled = true;
        To((_moving ? _target : _sv.VerticalOffset) - e.Delta / 120.0 * 48); // (a touchpad sends small parts of a notch)
    }

    private void Frame(object? sender, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        if (t == _last) return; // (the same frame can be told twice)
        double dt = _last == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((t - _last).TotalSeconds, 0, 0.1);
        _last = t;
        _target = Math.Min(_target, _sv.ScrollableHeight); // (what's inside may have got shorter)
        if (Math.Abs(_target - _at) < 0.5)
        {
            _sv.ScrollToVerticalOffset(_target);
            Stop();
            return;
        }
        // the alarms' row: 22% of the way each 60 Hz frame
        _at += (_target - _at) * (1 - Math.Exp(-dt / (0.067 * AppSettings.Current.SpeedFactor)));
        _sv.ScrollToVerticalOffset(_at);
    }

    public void Stop()
    {
        if (!_moving) return;
        _moving = false;
        CompositionTarget.Rendering -= Frame;
    }
}

/// <summary>
/// A ScrollViewer whose wheel glides to where it's going, like the alarms' row (each notch adds to the trip). Only
/// a wheel nobody inside used reaches it (the calendar's months, say, keep theirs).
/// </summary>
internal sealed class GlideScrollViewer : ScrollViewer
{
    private WheelGlide? _glide;
    public WheelGlide Glide => _glide ??= new WheelGlide(this);

    /// <summary>Glides to an offset (the wheel's glide), instead of jumping there.</summary>
    public void GlideTo(double offset) => Glide.To(offset);

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Glide.Wheel(e);
        if (!e.Handled) base.OnMouseWheel(e);
    }
}
