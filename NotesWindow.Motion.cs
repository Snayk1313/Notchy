using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Notchy;

/// <summary>
/// The window's own minimize and open animations (a borderless window gets none from Windows): the card shrinks
/// into the taskbar and grows back out of it. (Maximizing has none: a see-through window
/// the size of the screen can't be redrawn every frame smoothly.) Off when Windows' animations are.
/// </summary>
public sealed partial class NotesWindow
{
    private const double MorphMs = 200, IconScale = 0.18;
    private WindowState _lastState = WindowState.Normal;
    private bool _morphing, _skipMorph;

    private static bool Animate => SystemParameters.MinimizeAnimation;

    /// <summary>The minimize button: into the taskbar, then minimized (its last frame stays invisible until it opens again).</summary>
    private void MinimizeAnimated()
    {
        if (!Animate) { WindowState = WindowState.Minimized; return; }
        if (_morphing) return;
        var p = IconPoint();
        Play(1, 1, 0, 0, 1, IconScale, IconScale, p.X * (1 - IconScale), p.Y * (1 - IconScale), 0, accel: true,
            () => { _skipMorph = true; WindowState = WindowState.Minimized; });
    }

    /// <summary>From StateChanged: whatever changed the state (buttons, the taskbar, Win + arrows), the card moves into its new place.</summary>
    private void MorphState()
    {
        var was = _lastState;
        _lastState = WindowState;
        if (_skipMorph) { _skipMorph = false; return; }
        if (!Animate || WindowState == WindowState.Minimized) return;
        if (was != WindowState.Minimized) return;
        var p = IconPoint();
        Play(IconScale, IconScale, p.X * (1 - IconScale), p.Y * (1 - IconScale), 0, 1, 1, 0, 0, 1, accel: false, ClearMorph);
    }

    /// <summary>The taskbar's middle, in the window's coordinates.</summary>
    // shortcut: the primary screen's taskbar middle, not the app's own icon; finding the icon needs UI Automation on Explorer
    private Point IconPoint()
    {
        var now = ScreenRect();
        var area = SystemParameters.WorkArea;
        return new Point(area.Left + area.Width / 2 - now.Left, SystemParameters.PrimaryScreenHeight - now.Top);
    }

    private void Play(double sx0, double sy0, double x0, double y0, double o0, double sx1, double sy1, double x1, double y1, double o1, bool accel, Action done)
    {
        var s = new ScaleTransform(sx0, sy0);
        var t = new TranslateTransform(x0, y0);
        _root.RenderTransformOrigin = new Point(0, 0);
        _root.RenderTransform = new TransformGroup { Children = { s, t } };
        _morphing = true;
        _glass.Visible = false; // (the blurred glass can't fade with the card: back at the end)
        var dur = TimeSpan.FromMilliseconds(MorphMs);
        IEasingFunction ease = accel ? new CubicEase { EasingMode = EasingMode.EaseIn } : new CubicEase { EasingMode = EasingMode.EaseOut };
        DoubleAnimation A(double a, double b) => new(a, b, dur) { EasingFunction = ease };
        var lead = A(sx0, sx1);
        lead.Completed += (_, _) =>
        {
            _morphing = false;
            done();
        };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, lead);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, A(sy0, sy1));
        t.BeginAnimation(TranslateTransform.XProperty, A(x0, x1));
        t.BeginAnimation(TranslateTransform.YProperty, A(y0, y1));
        _root.BeginAnimation(OpacityProperty, A(o0, o1));
    }

    private void ClearMorph()
    {
        _morphing = false;
        _root.RenderTransform = Transform.Identity;
        _root.BeginAnimation(OpacityProperty, null);
        UpdateLayout(); // (the glass measures the card: its new size first, or the glass stays where the old one was)
        SyncGlass();
    }

    /// <summary>The window on screen now (DIPs): Left/Top keep the normal place while maximized.</summary>
    private Rect ScreenRect()
    {
        if (_hwnd == IntPtr.Zero || !GetWindowRect(_hwnd, out var r)) return Rect.Empty;
        var dpi = VisualTreeHelper.GetDpi(this);
        return new Rect(r.L / dpi.DpiScaleX, r.T / dpi.DpiScaleY, (r.R - r.L) / dpi.DpiScaleX, (r.B - r.T) / dpi.DpiScaleY);
    }

    [StructLayout(LayoutKind.Sequential)] private struct WinRect { public int L, T, R, B; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out WinRect r);
}
