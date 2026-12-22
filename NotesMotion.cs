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

    /// <summary>From a value to another after a wait, holding the first one meanwhile (a BeginTime would show what was there before).</summary>
    public static DoubleAnimationUsingKeyFrames Later(double from, double to, double ms, double wait, IEasingFunction? ease = null)
    {
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.Zero));
        if (wait > 0) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.FromMilliseconds(wait)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(to, TimeSpan.FromMilliseconds(wait + ms), ease ?? Ease));
        return a;
    }

    /// <summary>Springs to its own size (and fades in, if asked): keeps the element's own scale when it has one.</summary>
    public static void Pop(FrameworkElement e, double from, double wait = 0, bool fade = false)
    {
        if (e.RenderTransform is not ScaleTransform { IsFrozen: false } grow) e.RenderTransform = grow = new ScaleTransform();
        e.RenderTransformOrigin = new Point(0.5, 0.5);
        var back = Later(from, 1, fade ? 240 : 340, wait, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 });
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, back);
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, back);
        if (fade) e.BeginAnimation(UIElement.OpacityProperty, Later(0, 1, 160, wait));
    }

    private static double Step(int count) => Math.Min(55, 165.0 / Math.Max(1, count)); // (many rows: the whole cascade stays short)

    /// <summary>Rows that came in (a group opened): one after the other, from the top.</summary>
    public static void Cascade(IReadOnlyList<FrameworkElement> rows)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            var t = new TranslateTransform();
            rows[i].RenderTransform = t;
            t.BeginAnimation(TranslateTransform.XProperty, Later(-14, 0, 190, i * Step(rows.Count)));
            rows[i].BeginAnimation(UIElement.OpacityProperty, Later(0, 1, 170, i * Step(rows.Count)));
        }
    }

    /// <summary>
    /// Rows that left the list, shown a moment more where they were (in a layer behind it): a closed group's go one by one from the
    /// bottom (<paramref name="cascade"/>), a deleted one goes out to the left.
    /// </summary>
    public static void Leave(Canvas layer, List<(FrameworkElement Row, Point At, double Width)> rows, bool cascade)
    {
        rows = rows.OrderBy(r => r.At.Y).Take(14).ToList(); // (further down is out of sight)
        for (int i = 0; i < rows.Count; i++)
        {
            var (row, at, width) = rows[i];
            var t = new TranslateTransform();
            row.RenderTransform = t;
            row.Margin = new Thickness(0);
            row.Width = width;
            Canvas.SetLeft(row, at.X);
            Canvas.SetTop(row, at.Y);
            layer.Children.Add(row);
            double wait = cascade ? (rows.Count - 1 - i) * Step(rows.Count) : 0, ms = cascade ? 170 : 190;
            t.BeginAnimation(TranslateTransform.XProperty, Later(0, cascade ? -14 : -0.6 * width, ms, wait, cascade ? Ease : new CubicEase { EasingMode = EasingMode.EaseIn }));
            var fade = Later(1, 0, ms, wait);
            fade.Completed += (_, _) => layer.Children.Remove(row);
            row.BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }

    /// <summary>
    /// One soft background for a row of buttons, gliding to the one under the mouse (as the island's tabs do) and fading out when
    /// the mouse leaves them. <paramref name="row"/> holds the buttons, at any depth. <paramref name="max"/>: its size at most, centred on the button.
    /// <paramref name="down"/>: a column (a menu), where the arrows move it too, quicker and with no spring.
    /// </summary>
    public static Grid Glide(Panel row, IEnumerable<FrameworkElement> buttons, Size max, double radius, Func<FrameworkElement, Color> color, bool down = false)
    {
        var t = new TranslateTransform();
        var ink = new SolidColorBrush();
        var glow = new Border { CornerRadius = new CornerRadius(radius), Background = ink, Opacity = 0, RenderTransform = t, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var span = TimeSpan.FromMilliseconds(260);
        var back = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut };
        var host = new Grid { Children = { glow, row } };
        FrameworkElement? on = null;
        foreach (var b in buttons)
        {
            b.MouseEnter += (_, _) =>
            {
                if (b.ActualWidth <= 0) return;
                on = b;
                var (x, y, w, h) = At(b);
                if (!down) t.Y = y;
                glow.Height = h;
                if (glow.Opacity < 0.05)
                {
                    // (from nothing: it appears in place)
                    t.BeginAnimation(TranslateTransform.XProperty, null);
                    glow.BeginAnimation(FrameworkElement.WidthProperty, null);
                    ink.BeginAnimation(SolidColorBrush.ColorProperty, null);
                    if (down) { t.BeginAnimation(TranslateTransform.YProperty, null); t.Y = y; }
                    t.X = x;
                    glow.Width = w;
                    ink.Color = color(b);
                }
                else
                {
                    if (down) t.BeginAnimation(TranslateTransform.YProperty, b is KeyButton { Lit: true } ? new DoubleAnimation(y, TimeSpan.FromMilliseconds(90)) { EasingFunction = Ease } : new DoubleAnimation(y, span) { EasingFunction = back });
                    t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, span) { EasingFunction = back });
                    glow.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(w, span) { EasingFunction = Ease });
                    ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(color(b), Quick));
                }
                glow.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(110)));
            };
            // (its word changed under the mouse: the background goes along)
            b.SizeChanged += (_, _) =>
            {
                if (on != b || b.ActualWidth <= 0) return;
                var (x, _, w, _) = At(b);
                t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, Quick) { EasingFunction = Ease });
                glow.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(w, Quick) { EasingFunction = Ease });
            };
        }
        // (a moment's wait: the gap between two buttons isn't leaving)
        void Out(object s, EventArgs e) { on = null; glow.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)) { BeginTime = TimeSpan.FromMilliseconds(60) }); }
        row.MouseLeave += Out;
        if (down) foreach (var b in buttons) b.MouseLeave += Out; // (the arrows only tell the button)
        return host;

        (double X, double Y, double W, double H) At(FrameworkElement b)
        {
            var mid = b.TranslatePoint(new Point(b.ActualWidth / 2, b.ActualHeight / 2), host); // (its middle: the same while it's pressed, smaller)
            double w = Math.Min(max.Width, b.ActualWidth), h = Math.Min(max.Height, b.ActualHeight);
            return (mid.X - w / 2, mid.Y - h / 2, w, h);
        }
    }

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

    /// <summary>The list shows <paramref name="next"/>: what's already in it stays (its layout too), only the rest goes in and out.</summary>
    public static void Swap(Panel list, IReadOnlyList<FrameworkElement> next)
    {
        var c = list.Children;
        var stays = next.ToHashSet();
        for (int i = c.Count - 1; i >= 0; i--) if (!stays.Contains((FrameworkElement)c[i])) c.RemoveAt(i);
        for (int i = 0; i < next.Count; i++)
        {
            if (i < c.Count && c[i] == next[i]) continue;
            if (i + 1 < c.Count && c[i + 1] == next[i]) { c.RemoveAt(i); continue; } // (one that moved down: put back when its turn comes)
            if (next[i].Parent != null) c.Remove(next[i]);
            c.Insert(i, next[i]);
        }
    }

    /// <summary>
    /// After the list was redrawn: each row slides from where it was, the highlight (a box behind the list, in the same
    /// grid cell) glides to the open row and takes its size. Returns where the open row was before (null: it wasn't shown).
    /// </summary>
    public static double? Settle(Panel list, Border sel, Places was, string? open, double wait = 0, IEasingFunction? ease = null)
    {
        list.UpdateLayout();
        var rows = list.Children.OfType<FrameworkElement>().Where(r => r.Tag is string).ToList();
        var openRow = open == null ? null : rows.FirstOrDefault(r => string.Equals((string)r.Tag, open, StringComparison.OrdinalIgnoreCase));
        if (openRow == null) sel.Visibility = Visibility.Collapsed;
        else
        {
            double y = openRow.TranslatePoint(new Point(), list).Y, h = openRow.ActualHeight;
            sel.Margin = new Thickness(openRow.Margin.Left, 0, openRow.Margin.Right, 0);
            var t = new TranslateTransform(); // (a new one: moved twice in the same instant, the old one stayed drawn at its first place)
            sel.RenderTransform = t;
            bool glide = was.Sel != null && sel.Visibility == Visibility.Visible && list.IsVisible;
            sel.Visibility = Visibility.Visible;
            t.BeginAnimation(TranslateTransform.YProperty, glide ? Later(was.Sel!.Value, y, 320, wait) : null);
            t.Y = y;
            sel.BeginAnimation(FrameworkElement.HeightProperty, glide ? Later(was.SelHeight, h, 320, wait) : null);
            sel.Height = h;
            if (!glide && list.IsVisible) sel.BeginAnimation(UIElement.OpacityProperty, Later(0, 1, 220, wait));
        }
        foreach (var r in rows)
        {
            if (!was.Rows.TryGetValue((string)r.Tag, out double before)) continue;
            double d = before - r.TranslatePoint(new Point(), list).Y;
            if (Math.Abs(d) < 0.5) continue;
            var t = new TranslateTransform();
            r.RenderTransform = t;
            t.BeginAnimation(TranslateTransform.YProperty, Later(d, 0, ease == null ? 320 : 380, wait, ease));
        }
        return open != null && was.Rows.TryGetValue(open, out double o) ? o : null;
    }

    /// <summary>The spring of what comes back: a little past its place, then to it.</summary>
    public static readonly IEasingFunction Spring = Springy();
    private static IEasingFunction Springy() { var e = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 }; e.Freeze(); return e; }

    /// <summary>A deleted note brought back: its row and the highlight come in together from the left, in an outline of light that goes out slowly.</summary>
    public static void Return(FrameworkElement row, Border sel, Color accent)
    {
        var t = new TranslateTransform();
        row.RenderTransform = t;
        t.BeginAnimation(TranslateTransform.XProperty, Later(-24, 0, 380, 0, Spring));
        row.BeginAnimation(UIElement.OpacityProperty, Later(0, 1, 260, 0));
        if (sel.RenderTransform is TranslateTransform { IsFrozen: false } at) at.BeginAnimation(TranslateTransform.XProperty, Later(-24, 0, 380, 0, Spring));
        sel.BeginAnimation(UIElement.OpacityProperty, Later(0, 1, 200, 0));
        var rest = sel.BorderBrush;
        var line = new SolidColorBrush(accent);
        var glow = new DropShadowEffect { Color = accent, BlurRadius = 18, ShadowDepth = 2, Direction = 270, Opacity = 0.85 };
        sel.BorderBrush = line;
        sel.Effect = glow;
        var span = TimeSpan.FromMilliseconds(950);
        line.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(rest is SolidColorBrush s ? s.Color : Colors.Transparent, span));
        var fade = new DoubleAnimation(0, span);
        fade.Completed += (_, _) => { if (sel.Effect == glow) sel.Effect = null; if (sel.BorderBrush == line) sel.BorderBrush = rest; };
        glow.BeginAnimation(DropShadowEffect.OpacityProperty, fade);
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
        // (while it's up or pressed it still counts as under a mouse on the edge it moved away from: or it would come down, go up again and flicker; not above it: that may be the title bar)
        var child = b.Child;
        b.Child = null;
        var hold = new Border { Background = Brushes.Transparent };
        b.Child = new Grid { Children = { hold, child } };
        void Hold(double more) => hold.Margin = new Thickness(-b.Padding.Left - more, -b.Padding.Top, -b.Padding.Right - more, -b.Padding.Bottom - more);
        Hold(0);
        void To(bool on)
        {
            Hold(on ? 5 : 0);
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
        fade.Completed += (_, _) => { if (sel.Effect == glow) sel.Effect = null; if (sel.Background == brush) sel.Background = rest; }; // (pinned twice in a row: the later one ends it)
        glow.BeginAnimation(DropShadowEffect.OpacityProperty, fade);
    }
}
