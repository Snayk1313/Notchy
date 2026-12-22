using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The little page beside Claude's menu in the notes: its lines turn into what the action pointed at does (NotesWindow.ClaudeMenu.cs).
/// Drawn from one clock that runs once per change; the only thing that repeats is a blink now and then, while it's on screen.
/// </summary>
internal sealed class ClaudeLeaf : FrameworkElement
{
    private const double PlayMs = 800, BlinkMs = 170;
    private static readonly DependencyProperty ClockProperty = DependencyProperty.Register("Clock", typeof(double), typeof(ClaudeLeaf), new FrameworkPropertyMetadata(PlayMs, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty BlinkProperty = DependencyProperty.Register("Blink", typeof(double), typeof(ClaudeLeaf), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Color InkColor = Color.FromRgb(0x9A, 0x6B, 0x5A), LitColor = Color.FromRgb(0xC9, 0x51, 0x2B);
    private static readonly Brush Ink = Solid(InkColor), Lit = Solid(LitColor), Eye = Solid(Color.FromRgb(0x4A, 0x2A, 0x22)), FoldInk = Solid(Color.FromRgb(0xD9, 0x7A, 0x58)), Shade = Solid(Color.FromArgb(0x30, 0, 0, 0));
    private static readonly Brush Paper = Frozen(new LinearGradientBrush(Color.FromRgb(0xFF, 0xE9, 0xDD), Color.FromRgb(0xF7, 0xB9, 0x9D), 65));
    private static readonly Brush Glow = Frozen(new RadialGradientBrush(Color.FromArgb(0x48, 0xE8, 0x82, 0x5F), Color.FromArgb(0, 0xE8, 0x82, 0x5F)));
    private static readonly Geometry PageShape = Frozen(Geometry.Parse("M11 0H75L98 23V105a11 11 0 0 1-11 11H11a11 11 0 0 1-11-11V11a11 11 0 0 1 11-11z")), Fold = Frozen(Geometry.Parse("M75 0L98 23H84a9 9 0 0 1-9-9z")),
        Star = Frozen(Geometry.Parse("M0-3.6Q.6-.6 3.2 0 .6.6 0 3.6-.6.6-3.2 0-.6-.6 0-3.6z"));

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
    private static Brush Solid(Color c) => Frozen(new SolidColorBrush(c));
    private static Pen Round(Brush ink, double thick) => new(ink, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

    private static readonly Pen Smile = Frozen(Round(Eye, 3.6)), Handle = Frozen(Round(Solid(Color.FromRgb(0xE8, 0x82, 0x5F)), 5.5)), Rim = Frozen(new Pen(Solid(Color.FromRgb(0xE8, 0x82, 0x5F)), 4));
    private static readonly Brush Glass = Solid(Color.FromArgb(0x50, 255, 255, 255));

    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromSeconds(4.2) };
    private const int Reads = 5;
    private const double ReadMs = 1700;
    private int _was = -1;
    private bool _hops, _lens;
    private Vector _look, _lookFrom;

    /// <summary>The language the translation goes to, as written on the page.</summary>
    internal string To { get; init; } = "EN";
    /// <summary>Its eyes smile (a note is ready).</summary>
    internal bool Happy { get; init; }
    /// <summary>The action it shows (0–4, the menu's order), or -1: just its lines.</summary>
    internal int Now { get; private set; } = -1;

    public ClaudeLeaf()
    {
        Width = 152;
        Height = 146;
        IsHitTestVisible = false;
        _blink.Tick += (_, _) => BeginAnimation(BlinkProperty, new DoubleAnimation(1, 0.12, TimeSpan.FromMilliseconds(BlinkMs / 2)) { AutoReverse = true });
        Loaded += (_, _) => _blink.Start();
        Unloaded += (_, _) => _blink.Stop();
    }

    /// <summary>Reading (while Claude looks things up): its lines write themselves over and over under its eyes. The one thing here that goes on, until Show or it leaves the screen.</summary>
    public void Read(bool lens = false)
    {
        _lens = lens;
        if (Reading) return;
        _was = Now;
        Now = Reads;
        BeginAnimation(ClockProperty, new DoubleAnimation(0, ReadMs, TimeSpan.FromMilliseconds(ReadMs)) { RepeatBehavior = RepeatBehavior.Forever });
    }
    internal bool Reading => Now == Reads;

    /// <summary>A small hop, as when it's given an answer.</summary>
    public void Hop()
    {
        if (Reading) return;
        _lookFrom = LookNow;
        _was = Now;
        _hops = true;
        BeginAnimation(ClockProperty, new DoubleAnimation(0, PlayMs, TimeSpan.FromMilliseconds(PlayMs)));
    }

    /// <summary>Acts out <paramref name="action"/>, its eyes turning to <paramref name="look"/>.</summary>
    public void Show(int action, Vector look)
    {
        if (action == Now && look == _look) return;
        _lookFrom = LookNow;
        _look = look;
        _was = Reading ? -1 : Now;
        _hops = false;
        Now = action;
        BeginAnimation(ClockProperty, new DoubleAnimation(0, PlayMs, TimeSpan.FromMilliseconds(PlayMs)));
    }

    private Vector LookNow => Reading ? new(1.5 - 4.5 * Math.Cos(2 * Math.PI * (double)GetValue(ClockProperty) / ReadMs), 3) : _lookFrom + (_look - _lookFrom) * Out(Part((double)GetValue(ClockProperty), 0, 160));

    private static double Part(double t, double wait, double ms) => Math.Clamp((t - wait) / ms, 0, 1);
    private static double Out(double p) => 1 - Math.Pow(1 - p, 3);
    private static double Spring(double p) => 1 + 2.7 * Math.Pow(p - 1, 3) + 1.7 * Math.Pow(p - 1, 2); // (a little past its place, then to it)
    private static double Mix(double a, double b, double p) => a + (b - a) * p;

    protected override void OnRender(DrawingContext dc)
    {
        double t = (double)GetValue(ClockProperty);
        dc.DrawEllipse(Glow, null, new Point(76, 70), 76, 72);
        // a small hop when it changes to an action
        double hop = !Reading && (_hops || Now >= 0 && Now != _was) ? Math.Sin(Math.PI * Out(Part(t, 0, 420))) : 0;
        dc.PushTransform(new TranslateTransform(27, 16 - 5 * hop));
        dc.PushTransform(new RotateTransform(-3 + 5 * hop, 49, 116));
        dc.PushTransform(new TranslateTransform(0, 4));
        dc.DrawGeometry(Shade, null, PageShape);
        dc.Pop();
        dc.DrawGeometry(Paper, null, PageShape);
        dc.DrawGeometry(FoldInk, null, Fold);

        double turn = Out(Part(t, 0, 160));
        double tall = Mix(_was >= 0 ? 6 : 13, Now >= 0 && !Reading ? 6 : 13, Reading ? 1 : turn) * (double)GetValue(BlinkProperty);
        var look = LookNow;
        foreach (double x in Happy ? new[] { 16.0, 30 } : new[] { 18.0, 28 })
            if (Happy) dc.DrawGeometry(null, Smile, new PathGeometry(new[] { new PathFigure(new Point(x - 0.5, 28), new PathSegment[] { new QuadraticBezierSegment(new Point(x + 3, 19), new Point(x + 6.5, 28), true) }, false) }));
            else dc.DrawRoundedRectangle(Eye, null, new Rect(x + look.X, 25 - tall / 2 + look.Y, 6, tall), 3, Math.Min(3, tall / 2));

        dc.PushTransform(new TranslateTransform(8, 44));
        dc.PushTransform(new ScaleTransform(2.733, 2.733));
        double back = Now < 0 && _was >= 0 ? Part(t, 0, 160) : 1; // (back to its lines: one fades into the other)
        if (back < 1)
        {
            dc.PushOpacity(1 - back);
            Scene(dc, _was, PlayMs);
            dc.Pop();
        }
        dc.PushOpacity(back);
        Scene(dc, Now, t);
        for (int i = 0; i < 3; i++) dc.Pop();
        if (Reading && _lens)
        {
            // (it goes where the eyes go)
            double a = 2 * Math.PI * t / ReadMs;
            var at = new Point(47 - 22 * Math.Cos(a), 72 + 13 * Math.Sin(a));
            dc.DrawLine(Handle, at + new Vector(9.5, 9.5), at + new Vector(19, 19));
            dc.DrawEllipse(Glass, Rim, at, 13, 13);
        }
        dc.Pop();
        dc.Pop();
    }

    private static readonly double[] LineY = { 4, 10, 16 }, LineW = { 24, 24, 17 }, TopicW = { 17, 14, 16 };

    private static void Line(DrawingContext dc, double x, double y, double w, Brush ink) => dc.DrawRoundedRectangle(ink, null, new Rect(x, y, w, 2.4), 1.2, 1.2);

    /// <summary>The page's lines <paramref name="t"/> ms into turning into what the action makes (30 × 22).</summary>
    private void Scene(DrawingContext dc, int action, double t)
    {
        double P(double wait, double ms) => Out(Part(t, wait, ms));
        // (the third line, in what takes only two)
        void ThirdGoes(double ms, double up = 0)
        {
            double p = P(0, ms);
            if (p >= 1) return;
            dc.PushOpacity(1 - p);
            Line(dc, 3, 16 - up * p, 17, Ink);
            dc.Pop();
        }
        switch (action)
        {
            case 0: // a summary: two lines are left, the first one matters
            {
                ThirdGoes(280, 5);
                double p = P(0, 420), q = P(50, 420);
                byte C(byte a, byte b) => (byte)Mix(a, b, p);
                Line(dc, 3, Mix(4, 7, p), 24, new SolidColorBrush(Color.FromRgb(C(InkColor.R, LitColor.R), C(InkColor.G, LitColor.G), C(InkColor.B, LitColor.B))));
                Line(dc, 3, Mix(10, 13, q), Mix(24, 13, q), Ink);
                break;
            }
            case 1: // topics: each one gets its dot
                for (int i = 0; i < 3; i++)
                {
                    double p = P(i * 50, 420), dot = 1.7 * Math.Max(0, Spring(Part(t, 110 + i * 70, 320)));
                    Line(dc, Mix(3, 10, p), LineY[i], Mix(LineW[i], TopicW[i], p), Ink);
                    dc.DrawEllipse(Lit, null, new Point(5, LineY[i] + 1.2), dot, dot);
                }
                break;
            case 2: // to-dos: boxes, ticked one after the other
                ThirdGoes(200);
                for (int i = 0; i < 2; i++)
                {
                    double y = 3 + i * 9.5, p = P(i * 50, 420), box = 3.25 * Math.Max(0, Spring(Part(t, 60 + i * 80, 320))), tick = Part(t, 300 + i * 140, 220);
                    Line(dc, Mix(3, 13, p), Mix(LineY[i], y + 2, p), Mix(24, 14 - i * 3, p), Ink);
                    if (box <= 0) continue;
                    var pen = Round(Lit, 1.5);
                    dc.DrawRoundedRectangle(null, pen, new Rect(6.25 - box, y + 3.25 - box, 2 * box, 2 * box), 1.8, 1.8);
                    Point a = new(4.7, y + 3.4), b = new(5.9, y + 4.6), c = new(8, y + 2.1);
                    if (tick > 0) dc.DrawLine(pen, a, a + (b - a) * Math.Min(1, tick / 0.35));
                    if (tick > 0.35) dc.DrawLine(pen, b, b + (c - b) * ((tick - 0.35) / 0.65));
                }
                break;
            case 3: // better writing: the lines go crooked, then straight
            {
                ThirdGoes(200);
                for (int i = 0; i < 2; i++)
                {
                    double y = Mix(LineY[i] + 1.2, 8 + i * 7, P(0, 260)), bend = Math.Sin(Math.PI * Math.Pow(Part(t, i * 70, 520), 0.6)) * 3.4;
                    var g = new StreamGeometry();
                    using (var c = g.Open())
                    {
                        c.BeginFigure(new Point(4.2, y), false, false);
                        for (int k = 0; k < 3; k++) c.QuadraticBezierTo(new Point(7 + k * 5.6, y + (k % 2 == 0 ? -bend : bend)), new Point(9.8 + k * 5.6, y), true, true);
                    }
                    dc.DrawGeometry(null, Round(Ink, 2.4), g);
                }
                double star = Spring(Part(t, 300, 380));
                if (star <= 0) break;
                dc.PushTransform(new MatrixTransform(star, 0, 0, star, 26, 4.5));
                dc.PushTransform(new RotateTransform(-120 * (1 - Math.Min(1, star))));
                dc.DrawGeometry(Lit, null, Star);
                dc.Pop();
                dc.Pop();
                break;
            }
            case 4: // translated: one language goes up, the other comes in
            {
                dc.PushOpacity(1 - P(0, 170));
                for (int i = 0; i < 3; i++) Line(dc, 3, LineY[i], LineW[i], Ink);
                dc.Pop();
                double up = P(330, 320);
                dc.PushOpacity(P(60, 260));
                dc.DrawRoundedRectangle(null, new Pen(Lit, 1.5), new Rect(4.5, 3, 21, 16), 4.5, 4.5);
                dc.PushClip(new RectangleGeometry(new Rect(5.5, 4, 19, 14), 3.5, 3.5));
                Word(To == "EN" ? "PT" : "EN", Ink, -13 * up);
                Word(To, Lit, 13 * (1 - up));
                dc.Pop();
                dc.Pop();
                break;
            }
            case Reads:
                dc.PushOpacity(1 - Part(t, ReadMs - 260, 260));
                for (int i = 0; i < 3; i++) if (P(i * 270, 520) is > 0.05 and var p) Line(dc, 3, LineY[i], LineW[i] * p, Ink);
                dc.Pop();
                break;
            default:
                for (int i = 0; i < 3; i++) Line(dc, 3, LineY[i], LineW[i], Ink);
                break;
        }

        void Word(string s, Brush ink, double off)
        {
            var face = new Typeface((FontFamily)FindResource("UiFont"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var f = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 8.6, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(f, new Point(15 - f.Width / 2, 11 - f.Height / 2 + off));
        }
    }
}
