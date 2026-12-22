using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Notchy;

/// <summary>The little page with eyes in the notes window's "Desfazer" notice (<c>ShowGone</c>). Every movement runs once.</summary>
internal sealed class GoneLeaf : Canvas
{
    private static readonly Geometry PageShape = Shape("M5 0h12l9 9v17a5 5 0 0 1-5 5H5a5 5 0 0 1-5-5V5a5 5 0 0 1 5-5z"), Fold = Shape("M17 0l9 9h-6a3 3 0 0 1-3-3z"),
        SmileShape = Shape("M6.4 18.5q2.4-4 4.8 0M14 18.5q2.4-4 4.8 0");
    private static Geometry Shape(string d) { var g = Geometry.Parse(d); g.Freeze(); return g; }

    private readonly Canvas _page = new() { Width = 26, Height = 31, RenderTransformOrigin = new Point(0.5, 1) }, _eyes = new();
    private readonly Path _smile;
    // coming and going / leaning when the mouse is on the button
    private readonly TranslateTransform _at = new(), _up = new(), _look = new();
    private readonly ScaleTransform _size = new(1, 1);
    private readonly RotateTransform _turn = new(), _lean = new();
    private readonly DropShadowEffect _glow;

    internal Color Color { get; }

    public GoneLeaf(Color color)
    {
        Color = color;
        // (as tall as the notice's text: the page stands out of it without making it taller)
        Width = 26;
        Height = 26;
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Center;
        _glow = new DropShadowEffect { Color = color, BlurRadius = 14, ShadowDepth = 2, Direction = 270, Opacity = 0 };
        var ink = new SolidColorBrush(Color.FromRgb(0x2A, 0x0B, 0x33));
        _page.Children.Add(new Path { Data = PageShape, Fill = new SolidColorBrush(color) });
        _page.Children.Add(new Path { Data = Fold, Fill = new SolidColorBrush(Color.FromArgb(0xA6, 255, 255, 255)) });
        foreach (double x in new[] { 7, 14.6 })
        {
            var eye = new Rectangle { Width = 3.6, Height = 8, RadiusX = 1.8, RadiusY = 1.8, Fill = ink };
            SetLeft(eye, x);
            SetTop(eye, 13);
            _eyes.Children.Add(eye);
        }
        _eyes.RenderTransform = _look;
        _smile = new Path { Data = SmileShape, Stroke = ink, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Opacity = 0 };
        _page.Children.Add(_eyes);
        _page.Children.Add(_smile);
        _page.RenderTransform = new TransformGroup { Children = { _size, _lean, _turn, _up, _at } };
        SetTop(_page, -4);
        Children.Add(_page);
    }

    internal bool Smiling { get; private set; }

    /// <summary>Peeks out from below.</summary>
    public void Arrive()
    {
        var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 };
        _page.BeginAnimation(OpacityProperty, NotesMotion.Later(0, 1, 140, 180));
        _at.BeginAnimation(TranslateTransform.YProperty, NotesMotion.Later(16, 0, 420, 180, spring));
        Scale(NotesMotion.Later(0.3, 1, 420, 180, spring));
    }

    /// <summary>The mouse is on the notice: the eyes turn to the button.</summary>
    public void Look(bool on) => _look.BeginAnimation(TranslateTransform.XProperty, To(on ? 2.5 : 0, 240));

    /// <summary>The mouse is on the button: it smiles, rises and leans to it.</summary>
    public void Cheer(bool on)
    {
        Smile(on);
        var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 };
        _up.BeginAnimation(TranslateTransform.YProperty, To(on ? -5 : 0, 400, spring));
        _lean.BeginAnimation(RotateTransform.AngleProperty, To(on ? 7 : 0, 400, spring));
        // (the glow is only there while it shows: an effect takes the page off the graphics card's fast path)
        if (on) _page.Effect = _glow;
        var fade = To(on ? 0.7 : 0, 260);
        if (!on) fade.Completed += (_, _) => { if (!Smiling) _page.Effect = null; };
        _glow.BeginAnimation(DropShadowEffect.OpacityProperty, fade);
    }

    /// <summary>Brought back: a jump, smiling. Left to go: down, out of sight.</summary>
    public void Go(bool back)
    {
        if (back)
        {
            Smile(true);
            _at.BeginAnimation(TranslateTransform.YProperty, To(-32, 400));
            _turn.BeginAnimation(RotateTransform.AngleProperty, To(-14, 400));
            Scale(NotesMotion.Later(1, 0.5, 220, 190));
            _page.BeginAnimation(OpacityProperty, NotesMotion.Later(1, 0, 200, 210));
        }
        else
        {
            _at.BeginAnimation(TranslateTransform.YProperty, To(18, 280, new CubicEase { EasingMode = EasingMode.EaseIn }));
            _page.BeginAnimation(OpacityProperty, NotesMotion.Later(1, 0, 180, 80));
        }
    }

    private void Smile(bool on)
    {
        Smiling = on;
        _smile.BeginAnimation(OpacityProperty, To(on ? 1 : 0, 120));
        _eyes.BeginAnimation(OpacityProperty, To(on ? 0 : 1, 120));
    }

    private void Scale(AnimationTimeline a)
    {
        _size.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        _size.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    private static DoubleAnimation To(double to, int ms, IEasingFunction? ease = null) =>
        new(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut } };
}

/// <summary>
/// The notice's outline is the time it has left: a line of light all around that goes out from its end. It stops while the mouse
/// is on the notice, and glows.
/// </summary>
internal sealed class GoneRing : Canvas
{
    private const double Thick = 1.5, Wide = 4.5, Radius = 14 - Thick / 2;
    private static readonly DependencyProperty LeftoverProperty = DependencyProperty.Register("Leftover", typeof(double), typeof(GoneRing), new PropertyMetadata(1.0, (d, _) => ((GoneRing)d).Cut()));
    private readonly Path _line, _soft;
    private readonly DropShadowEffect _glow;
    private AnimationClock? _clock;
    private double _length;

    public GoneRing(Color color)
    {
        IsHitTestVisible = false;
        // (a wider faint line for the glow at rest: an effect would be drawn again at every step of the way)
        _soft = new Path { Stroke = new SolidColorBrush(color) { Opacity = 0.16 }, StrokeThickness = Wide };
        _line = new Path { Stroke = new SolidColorBrush(color), StrokeThickness = Thick };
        _glow = new DropShadowEffect { Color = color, BlurRadius = 16, ShadowDepth = 0, Opacity = 0 };
        Children.Add(_soft);
        Children.Add(_line);
        SizeChanged += (_, _) => Draw();
    }

    internal double Leftover => (double)GetValue(LeftoverProperty);

    /// <summary>Goes out in <paramref name="span"/>, then <paramref name="done"/>.</summary>
    public void Run(TimeSpan span, Action done)
    {
        var a = new DoubleAnimation(1, 0, span);
        Timeline.SetDesiredFrameRate(a, 60);
        _clock = a.CreateClock();
        _clock.Completed += (_, _) => done();
        ApplyAnimationClock(LeftoverProperty, _clock);
    }

    public void Hold(bool on)
    {
        if (on) _clock?.Controller?.Pause(); else _clock?.Controller?.Resume();
        if (on) _line.Effect = _glow;
        var fade = new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(260));
        if (!on) fade.Completed += (_, _) => { if (_clock?.IsPaused != true) _line.Effect = null; };
        _glow.BeginAnimation(DropShadowEffect.OpacityProperty, fade);
    }

    /// <summary>The notice is leaving: the time stops where it is.</summary>
    public void Stop() => _clock?.Controller?.Pause();

    private void Draw()
    {
        double e = Thick / 2, w = ActualWidth - e, h = ActualHeight - e, r = Radius;
        if (w < 3 * r || h < 2 * r) return;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            var arc = new Size(r, r);
            c.BeginFigure(new Point(e + r, e), false, false);
            c.LineTo(new Point(w - r, e), true, false);
            c.ArcTo(new Point(w, e + r), arc, 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(w, h - r), true, false);
            c.ArcTo(new Point(w - r, h), arc, 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(e + r, h), true, false);
            c.ArcTo(new Point(e, h - r), arc, 0, false, SweepDirection.Clockwise, true, false);
            c.LineTo(new Point(e, e + r), true, false);
            c.ArcTo(new Point(e + r, e), arc, 0, false, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        _line.Data = _soft.Data = g;
        _length = 2 * (w - e + h - e) - 8 * r + 2 * Math.PI * r + 0.5;
        // (dashes are counted in line widths)
        _line.StrokeDashArray = new DoubleCollection { _length / Thick, _length / Thick };
        _soft.StrokeDashArray = new DoubleCollection { _length / Wide, _length / Wide };
        Cut();
    }

    private void Cut()
    {
        _line.StrokeDashOffset = (1 - Leftover) * _length / Thick;
        _soft.StrokeDashOffset = (1 - Leftover) * _length / Wide;
    }
}
