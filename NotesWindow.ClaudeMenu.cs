using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Notchy;

/// <summary>
/// Claude's menu (the orange button, Ctrl+J): what it can do with the note or the selection, a field to ask for anything else, and
/// a little page that shows what the action pointed at does (<see cref="ClaudeLeaf"/>).
/// </summary>
public sealed partial class NotesWindow
{
    private Popup? _claudeMenu;
    private RotateTransform? _starTurn;

    private Border ClaudeButton()
    {
        var b = Btn("", "Claude", Loc.T("notes.ai.tip") + " (Ctrl+J)", ShowClaudeMenu);
        var inside = (Panel)b.Child;
        inside.Children.Insert(0, new TextBlock
        {
            Text = "✦", FontSize = 11.5, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _starTurn = new RotateTransform(),
        });
        foreach (var t in inside.Children.OfType<TextBlock>()) { t.Foreground = Orange; t.FontWeight = FontWeights.SemiBold; }
        b.Margin = new Thickness(0, 0, 6, 0);
        b.MouseEnter += (_, _) => StarTo(90);
        b.MouseLeave += (_, _) => StarTo(0);
        return b;
    }

    /// <summary>The button's star turns a quarter under the mouse…</summary>
    private void StarTo(double angle)
    {
        if (_claude == null) _starTurn!.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(angle, TimeSpan.FromMilliseconds(420)) { EasingFunction = NotesMotion.Spring });
    }

    /// <summary>…and goes round while Claude writes.</summary>
    private void StarSpins(bool on)
    {
        var a = on ? new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1300)) { RepeatBehavior = RepeatBehavior.Forever }
            : new DoubleAnimation(_starTurn!.Angle, _starTurn.Angle > 180 ? 360 : 0, TimeSpan.FromMilliseconds(260)) { FillBehavior = FillBehavior.Stop };
        _starTurn!.BeginAnimation(RotateTransform.AngleProperty, a);
    }

    private void ShowClaudeMenu()
    {
        if (_editor == null || _claudeBtn is not { IsVisible: true } || JustClosed()) return;
        bool whole = _editor.SelectedText.Trim().Length == 0, english = _editor.IsEnglish;
        var pop = _claudeMenu = new Popup { PlacementTarget = _claudeBtn, Placement = PlacementMode.Bottom, VerticalOffset = -2, AllowsTransparency = true, StaysOpen = false };
        void Run(string task) { pop.IsOpen = false; AskClaude(task); }

        // ---- the page that shows it
        var leaf = new ClaudeLeaf { To = english ? "PT" : "EN" };
        var capMove = new TranslateTransform();
        var cap = new TextBlock
        {
            FontSize = 11.5, LineHeight = 15.5, Foreground = Frozen(Color.FromArgb(0xD0, 0xF3, 0xE4, 0xEE)), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(8, 0, 8, 6), Height = 34, RenderTransform = capMove,
        };
        void Show(int action, string words, Vector look)
        {
            leaf.Show(action, look);
            string text = Loc.T(words);
            if (cap.Text == text) return;
            cap.Text = text;
            cap.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            capMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-5, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        // ---- what it can do
        var rows = new StackPanel();
        var items = new List<KeyButton>();
        void Add(string name)
        {
            int n = items.Count;
            var text = new TextBlock { Text = Loc.T("notes.ai." + name), FontSize = 12.5, Foreground = T1, VerticalAlignment = VerticalAlignment.Center };
            var b = new KeyButton { LitBrush = Orange, CornerRadius = new CornerRadius(9), Height = 34, Padding = new Thickness(11, 0, 11, 0), Background = Clear, Child = text, Cursor = Cursors.Hand };
            b.MouseEnter += (_, _) =>
            {
                if (!b.Lit) NotesMenu.Unlight(); // (the mouse took over from the arrows)
                Show(n, "notes.ai.c." + name, new Vector(-3, n - 2));
            };
            b.MouseLeave += (_, _) => { if (!rows.IsMouseOver) Rest(); };
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; Run(Loc.T("notes.ai.p." + name)); };
            items.Add(b);
            rows.Children.Add(b);
        }

        // ---- anything else
        var field = ClaudeField(Loc.T("notes.ai.field"), 35, 12.5, Run, out var box);
        void Rest()
        {
            if (box.Text.Trim().Length > 0) Show(-1, "notes.ai.c.other", new Vector(-3, 4));
            else Show(-1, whole ? "notes.ai.idle.all" : "notes.ai.idle.sel", default);
        }
        foreach (string name in new[] { "summary", "topics", "tasks", "improve", english ? "topt" : "toen" }) Add(name);
        // (the same background as the window's own buttons, going up and down)
        var list = NotesMotion.Glide(rows, items, new Size(double.PositiveInfinity, double.PositiveInfinity), 9, _ => Color.FromArgb(0x2C, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B), down: true);

        field.Margin = new Thickness(0, 6, 0, 0);
        box.TextChanged += (_, _) =>
        {
            bool has = box.Text.Trim().Length > 0;
            if (has == list.Opacity > 0.75) list.BeginAnimation(OpacityProperty, new DoubleAnimation(has ? 0.5 : 1, TimeSpan.FromMilliseconds(160)));
            Rest();
        };

        // ---- together
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(11, 4, 0, 8) };
        head.Children.Add(new TextBlock { Text = "Claude", Foreground = Orange, FontWeight = FontWeights.SemiBold, FontSize = 12 });
        head.Children.Add(new TextBlock { Text = Loc.T(whole ? "notes.ai.on.all" : "notes.ai.on.sel"), Foreground = T2, FontSize = 12, Margin = new Thickness(6, 0, 0, 0) });
        var left = new StackPanel { Width = 224, Children = { head, list, field } };
        var stage = new Border
        {
            Width = 152, Margin = new Thickness(10, 0, 0, 0), CornerRadius = new CornerRadius(10), Background = W(0x0A),
            Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { leaf, cap } },
        };
        var ring = Sweep(out var sweep);
        var panel = NotesMenu.Panel(new Grid { Children = { new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4), Children = { left, stage } }, ring } }, edge: ClaudeOrange);
        panel.RenderTransformOrigin = new Point(0.8, 0);
        pop.Child = panel;
        panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        pop.HorizontalOffset = _claudeBtn.ActualWidth + 60 - panel.DesiredSize.Width;
        Rest();

        var before = Keyboard.FocusedElement;
        NotesMenu.Open(pop, () =>
        {
            _popClosed = DateTime.UtcNow;
            if (panel.IsKeyboardFocusWithin) before?.Focus();
        }, 0.95, 9);
        if (IsActive && !NotesMenu.ByKey) box.Focus(); // (ready to write; the arrows go to the list)

        // ---- coming in: one after the other, and a light that goes once around the edge
        var parts = items.Select(b => (FrameworkElement)b.Child).Prepend(head).Append(field).ToList(); // (what's in a row, not the row: the background asks where that is)
        for (int i = 0; i < parts.Count; i++)
        {
            var t = new TranslateTransform();
            parts[i].RenderTransform = t;
            t.BeginAnimation(TranslateTransform.YProperty, NotesMotion.Later(-7, 0, 300, 30 + i * 22));
            parts[i].BeginAnimation(OpacityProperty, NotesMotion.Later(0, 1, 220, 30 + i * 22));
        }
        NotesMotion.Pop(leaf, 0.8, 70, fade: true);
        sweep();
#if DEBUG
        (TestMenuLeaf, TestMenuBox, TestMenuRows, TestMenuCap) = (leaf, box, items, cap);
        TestMenuGlow = (Border)list.Children[0];
#endif
    }

    /// <summary>Where Claude is asked for something: a field whose edge lights up, with a send button that pops in once there's something to send.</summary>
    internal static Border ClaudeField(string says, double height, double size, Action<string> send, out TextBox box, bool grows = false)
    {
        var text = box = new TextBox
        {
            Background = Clear, BorderThickness = new Thickness(0), Foreground = T1, CaretBrush = Orange, SelectionBrush = Orange, FontSize = size, Padding = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null, Margin = new Thickness(11, 0, height + 1, 0), MaxLength = 2000,
        };
        AutomationProperties.SetName(text, says);
        var hint = new TextBlock { Text = says, FontSize = size, Foreground = T2, Margin = new Thickness(13, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var go = new KeyButton
        {
            LitBrush = Brushes.White, Width = height - 9, Height = height - 9, CornerRadius = new CornerRadius(8), Background = Orange, Cursor = Cursors.Hand, Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0),
            Child = new Path
            {
                Data = Geometry.Parse("M5 9.5V.8M.8 5 5 .8 9.2 5"), Stroke = OrangeInk, StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        AutomationProperties.SetName(go, Loc.T("notes.ai.send"));
        Color dim = Color.FromArgb(0x24, 255, 255, 255), lit = Color.FromArgb(0xA0, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B);
        var edge = new SolidColorBrush(dim);
        var inside = new Grid { Children = { hint, text, go } };
        var field = new Border
        {
            Height = height, CornerRadius = new CornerRadius(height > 40 ? 13 : 10), Background = W(0x12), BorderBrush = edge, BorderThickness = new Thickness(1),
            Child = inside,
        };
        if (grows)
        {
            const double Room = 12, Most = 128;
            text.TextWrapping = TextWrapping.Wrap;
            text.VerticalContentAlignment = VerticalAlignment.Top;
            text.Margin = new Thickness(11, Room, height + 1, Room);
            go.VerticalAlignment = VerticalAlignment.Bottom;
            go.Margin = new Thickness(0, 0, 4, 3.5);
            double tall = height;
            // (once its lines are laid out: how tall they are together)
            void Fit() => text.Dispatcher.BeginInvoke(() =>
            {
                double to = Math.Clamp(text.ExtentHeight + 2 * Room + 2, height, Most);
                if (Math.Abs(to - tall) < 1) return;
                tall = to;
                field.BeginAnimation(HeightProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }, System.Windows.Threading.DispatcherPriority.Loaded);
            text.TextChanged += (_, _) => Fit();
            text.SizeChanged += (_, e) => { if (e.WidthChanged) Fit(); };
            // a light once around its edge, when it appears and when it's gone into
            inside.Children.Add(Sweep(out var around, 13, 1));
            long last = 0;
            void Around() { if (Environment.TickCount64 - last < 1200) return; last = Environment.TickCount64; around(); }
            field.Loaded += (_, _) => Around();
            text.GotKeyboardFocus += (_, _) => { if (field.IsLoaded) Around(); };
        }
        void Send() { if (text.Text.Trim() is { Length: > 0 } what) send(what); }
        text.TextChanged += (_, _) =>
        {
            bool has = text.Text.Trim().Length > 0;
            hint.Visibility = text.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            if (has == (go.Visibility == Visibility.Visible)) return;
            go.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            if (has) NotesMotion.Pop(go, 0.4, fade: true);
        };
        text.IsKeyboardFocusedChanged += (_, e) => edge.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation((bool)e.NewValue ? lit : dim, TimeSpan.FromMilliseconds(150)));
        text.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Send(); } };
        go.MouseLeftButtonUp += (_, e) => { e.Handled = true; Send(); };
        return field;
    }

    /// <summary>A line of light with a tail over an edge that is <paramref name="beyond"/> outside of where it's put; <paramref name="go"/> sends it once around, or, with <paramref name="lap"/> (ms), round and round.</summary>
    private static Canvas Sweep(out Action go, double radius = 12, double beyond = 6, int lap = 0)
    {
        const double Thick = 1.5;
        var over = new Canvas { IsHitTestVisible = false, Margin = new Thickness(-beyond) }; // (over the panel's own edge: its padding and border)
        var lines = new (double Part, double Light)[] { (0.24, 0.25), (0.13, 0.4), (0.05, 0.9) }.Select(x => (x.Part, Line: new Rectangle
        {
            RadiusX = radius, RadiusY = radius, StrokeThickness = Thick, StrokeDashCap = PenLineCap.Round, Opacity = 0,
            Stroke = new SolidColorBrush(lap > 0 ? Color.FromRgb(0xFF, 0x9E, 0x78) : Color.FromRgb(0xFF, 0xC9, 0xAF)) { Opacity = x.Light },
        })).ToList();
        foreach (var l in lines) over.Children.Add(l.Line);
        go = () =>
        {
            over.UpdateLayout();
            double w = over.ActualWidth, h = over.ActualHeight, round = (2 * (w + h) - 8 * radius + 2 * Math.PI * radius) / Thick; // (dashes are counted in line widths)
            if (w < 40 || h < 40) return;
            foreach (var (part, line) in lines)
            {
                (line.Width, line.Height) = (w, h);
                line.StrokeDashArray = new DoubleCollection { part * round, lap > 0 ? (1 - part) * round : round };
                if (lap > 0)
                {
                    var turns = new DoubleAnimation(part * round, (part - 1) * round, TimeSpan.FromMilliseconds(lap)) { RepeatBehavior = RepeatBehavior.Forever };
                    Timeline.SetDesiredFrameRate(turns, 30); // (it's as big as the note: half the frames, half the work)
                    line.BeginAnimation(Shape.StrokeDashOffsetProperty, turns);
                    line.Opacity = 1;
                    continue;
                }
                line.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(part * round, (part - 1) * round, TimeSpan.FromMilliseconds(950)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                line.BeginAnimation(OpacityProperty, NotesMotion.Later(1, 0, 420, 480));
            }
        };
        return over;
    }

#if DEBUG
    internal ClaudeLeaf? TestMenuLeaf;
    internal TextBox? TestMenuBox;
    internal List<KeyButton>? TestMenuRows;
    internal TextBlock? TestMenuCap;
    internal Border? TestMenuGlow;
    internal bool TestStarSpins => _claude != null;
    internal double TestStar => _starTurn!.Angle;
    internal void TestClaudeMenu() => ShowClaudeMenu();
    internal FrameworkElement? TestClaudeMenuPanel => _claudeMenu is { IsOpen: true } m ? m.Child as FrameworkElement : null;
    internal void TestCloseClaudeMenu() { if (_claudeMenu != null) _claudeMenu.IsOpen = false; _popClosed = DateTime.MinValue; }
#endif
}
