using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Notchy;

/// <summary>
/// Notchy Notas' movement, the same in the island's tab and in the window: rows slide to their new place when the list is
/// redrawn, the open note's highlight glides to it, its text comes from the side it was picked on, a pinned note glows.
/// Everything runs once per event (nothing loops).
/// </summary>
internal static class NotesMotion
{
    private static readonly IEasingFunction Ease = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });
    private static readonly Duration Slide = TimeSpan.FromMilliseconds(320), Quick = TimeSpan.FromMilliseconds(170);

    private static IEasingFunction Frozen(CubicEase e) { e.Freeze(); return e; }

    /// <summary>The list's rows (Tag = their file) where they are now, and the highlight's place and height.</summary>
    public sealed record Places(Dictionary<string, double> Rows, double? Sel, double SelHeight);

    public static Places Read(Panel list, Border sel)
    {
        var rows = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (list.IsVisible)
            foreach (var r in list.Children.OfType<FrameworkElement>())
                if (r.Tag is string p) rows[p] = r.TranslatePoint(new Point(), list).Y;
        double? y = sel.IsVisible && sel.RenderTransform is TranslateTransform t ? t.Y : null;
        return new(rows, y, sel.ActualHeight);
    }

    /// <summary>
    /// After the list was redrawn: each row slides from where it was, the highlight (a box behind the list, in the same
    /// grid cell) glides to the open row and takes its size. Returns where the open row was before (null: it wasn't shown).
    /// </summary>
    public static double? Settle(Panel list, Border sel, Places was, string? open)
    {
        list.UpdateLayout();
        var rows = list.Children.OfType<FrameworkElement>().Where(r => r.Tag is string).ToList();
        var openRow = open == null ? null : rows.FirstOrDefault(r => string.Equals((string)r.Tag, open, StringComparison.OrdinalIgnoreCase));
        if (openRow == null) sel.Visibility = Visibility.Collapsed;
        else
        {
            double y = openRow.TranslatePoint(new Point(), list).Y, h = openRow.ActualHeight;
            sel.Margin = new Thickness(openRow.Margin.Left, 0, openRow.Margin.Right, 0);
            var t = sel.RenderTransform as TranslateTransform ?? new TranslateTransform();
            sel.RenderTransform = t;
            bool glide = was.Sel != null && sel.Visibility == Visibility.Visible && list.IsVisible;
            sel.Visibility = Visibility.Visible;
            t.BeginAnimation(TranslateTransform.YProperty, glide ? new DoubleAnimation(was.Sel!.Value, y, Slide) { EasingFunction = Ease } : null);
            t.Y = y;
            sel.BeginAnimation(FrameworkElement.HeightProperty, glide ? new DoubleAnimation(was.SelHeight, h, Slide) { EasingFunction = Ease } : null);
            sel.Height = h;
        }
        foreach (var r in rows)
        {
            if (!was.Rows.TryGetValue((string)r.Tag, out double before)) continue;
            double d = before - r.TranslatePoint(new Point(), list).Y;
            if (Math.Abs(d) < 0.5) continue;
            var t = new TranslateTransform();
            r.RenderTransform = t;
            t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(d, 0, Slide) { EasingFunction = Ease });
        }
        return open != null && was.Rows.TryGetValue(open, out double o) ? o : null;
    }

    /// <summary>The open note's text comes in from below (picked lower in the list) or from above.</summary>
    public static void Enter(FrameworkElement el, int dir, double reach)
    {
        if (dir == 0) return;
        var t = new TranslateTransform();
        el.RenderTransform = t;
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dir * reach, 0, Slide) { EasingFunction = Ease });
        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
    }

    /// <summary>A soft background and the name nudged right while the mouse is on the row.</summary>
    public static void Hover(Border row, UIElement name, Color over)
    {
        var bg = new SolidColorBrush(Color.FromArgb(0, over.R, over.G, over.B));
        row.Background = bg;
        var t = new TranslateTransform();
        name.RenderTransform = t;
        void To(bool on)
        {
            bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? over : Color.FromArgb(0, over.R, over.G, over.B), Quick) { EasingFunction = Ease });
            t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(on ? 4 : 0, Quick) { EasingFunction = Ease });
        }
        row.MouseEnter += (_, _) => To(true);
        row.MouseLeave += (_, _) => To(false);
    }

    /// <summary>"+ Nova nota": rises 2 px over a soft glow of its color, sinks a little while pressed.</summary>
    public static void Lift(Border b, Color accent, Color restBg, Color overBg)
    {
        var bg = new SolidColorBrush(restBg);
        b.Background = bg;
        var t = new TranslateTransform();
        var s = new ScaleTransform(1, 1);
        b.RenderTransformOrigin = new Point(0.5, 0.5);
        b.RenderTransform = new TransformGroup { Children = { s, t } };
        var glow = new DropShadowEffect { Color = accent, BlurRadius = 18, ShadowDepth = 6, Direction = 270, Opacity = 0 };
        void To(bool on)
        {
            // (the shadow is only there while it shows: an effect re-draws the button off the graphics card's fast path)
            if (on) b.Effect = glow;
            bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? overBg : restBg, Quick));
            t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(on ? -2 : 0, Quick) { EasingFunction = Ease });
            var fade = new DoubleAnimation(on ? 0.45 : 0, Quick);
            if (!on) fade.Completed += (_, _) => { if (!b.IsMouseOver) b.Effect = null; };
            glow.BeginAnimation(DropShadowEffect.OpacityProperty, fade);
        }
        void Press(double k)
        {
            s.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(k, TimeSpan.FromMilliseconds(90)));
            s.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(k, TimeSpan.FromMilliseconds(90)));
        }
        b.MouseEnter += (_, _) => To(true);
        b.MouseLeave += (_, _) => { To(false); Press(1); };
        b.PreviewMouseLeftButtonDown += (_, _) => Press(0.97);
        b.PreviewMouseLeftButtonUp += (_, _) => Press(1);
    }

    /// <summary>Pinned: the highlight flares in the note's color and fades back while the row slides to its section.</summary>
    public static void Glow(Border sel, Color accent)
    {
        if (sel.Background is not SolidColorBrush rest) return;
        var brush = new SolidColorBrush(Color.FromArgb(0x66, accent.R, accent.G, accent.B));
        sel.Background = brush;
        var anim = new ColorAnimation(rest.Color, TimeSpan.FromMilliseconds(700)) { EasingFunction = Ease };
        brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
        var glow = new DropShadowEffect { Color = accent, BlurRadius = 20, ShadowDepth = 0, Opacity = 0.7 };
        sel.Effect = glow;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(700)) { EasingFunction = Ease };
        fade.Completed += (_, _) => { sel.Effect = null; sel.Background = rest; };
        glow.BeginAnimation(DropShadowEffect.OpacityProperty, fade);
    }
}
