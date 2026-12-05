using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Notchy;

/// <summary>
/// Notchy Chat: while the eyes are dragged, the text they would read gets a highlighter sweep, line by line.
/// A small click-through window around the marked lines only (a whole-screen transparent window costs too much
/// to redraw); moving to other text fades the marks out, then sweeps the new ones in. Prints don't see it.
/// </summary>
public sealed class TextMarker : Window
{
    private static readonly Color Amber = Color.FromRgb(0xFF, 0xAA, 0x4C);
    private const int Pad = 4; // device px around the lines, room for the sweep's rounded ends

    private readonly Canvas _canvas = new();
    private Rect[] _shown = Array.Empty<Rect>();
    private Rect[]? _pending;
    private bool _fading;
    private double _speed = 1;

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    public TextMarker()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Content = _canvas;
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.MakeClickThrough(h);
            SetWindowDisplayAffinity(h, 0x11 /* WDA_EXCLUDEFROMCAPTURE: the OCR reading under it must not see it */);
        };
    }

    /// <summary>Marks these line boxes (device pixels); none = nothing readable under the eyes.</summary>
    public void Mark(Rect[] lines, double speed)
    {
        _speed = Math.Max(0, speed);
        if (Same(lines, _pending ?? _shown)) return;
        _pending = lines;
        if (_fading) return; // the fade in progress applies the newest marks when it ends
        if (_shown.Length == 0 || _speed == 0)
        {
            Apply();
            return;
        }
        _fading = true;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(90 * _speed));
        fade.Completed += (_, _) =>
        {
            _fading = false;
            Apply();
        };
        _canvas.BeginAnimation(OpacityProperty, fade);
    }

    public void Clear()
    {
        _pending = null;
        _shown = Array.Empty<Rect>();
        _fading = false;
        _canvas.BeginAnimation(OpacityProperty, null);
        _canvas.Children.Clear();
        Hide();
    }

    private void Apply()
    {
        var lines = _pending ?? Array.Empty<Rect>();
        _pending = null;
        _shown = lines;
        _canvas.BeginAnimation(OpacityProperty, null);
        _canvas.Opacity = 1;
        _canvas.Children.Clear();
        if (lines.Length == 0)
        {
            Hide();
            return;
        }

        var all = lines.Aggregate(Rect.Union);
        all.Inflate(Pad, Pad);
        // device px -> this window's units, the way the ghost eyes are placed
        var dpi = Application.Current.MainWindow is { } main ? VisualTreeHelper.GetDpi(main) : new DpiScale(1, 1);
        double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
        Left = all.X / sx;
        Top = all.Y / sy;
        Width = all.Width / sx;
        Height = all.Height / sy;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            double h = l.Height / sy;
            var mark = new Border
            {
                Width = (l.Width + 6) / sx,
                Height = Math.Max(4, h - 1),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(0x3D, Amber.R, Amber.G, Amber.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xC0, Amber.R, Amber.G, Amber.B)),
                BorderThickness = new Thickness(0, 0, 0, 2),
                RenderTransformOrigin = new Point(0, 0.5),
            };
            Canvas.SetLeft(mark, (l.X - 3 - all.X) / sx);
            Canvas.SetTop(mark, (l.Y + 1 - all.Y) / sy);
            _canvas.Children.Add(mark);
            if (_speed == 0) continue;
            var sweep = new ScaleTransform(0, 1);
            mark.RenderTransform = sweep;
            mark.Opacity = 0.3;
            var begin = TimeSpan.FromMilliseconds(Math.Min(i, 8) * 50 * _speed);
            var len = TimeSpan.FromMilliseconds(220 * _speed);
            sweep.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, 1, len) { BeginTime = begin, EasingFunction = ease });
            mark.BeginAnimation(OpacityProperty, new DoubleAnimation(0.3, 1, len) { BeginTime = begin });
        }
        if (!IsVisible) Show();
    }

    private static bool Same(Rect[] a, Rect[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (Math.Abs(a[i].X - b[i].X) > 1 || Math.Abs(a[i].Y - b[i].Y) > 1 ||
                Math.Abs(a[i].Width - b[i].Width) > 1 || Math.Abs(a[i].Height - b[i].Height) > 1) return false;
        return true;
    }
}
