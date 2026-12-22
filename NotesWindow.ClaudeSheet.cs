using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Notchy;

/// <summary>The sheet that takes the note's place while Claude is asked for a new one: the request, its questions (any can be gone back to), and what it's looking up.</summary>
public sealed partial class NotesWindow
{
    private enum Stage { None, Ask, Think, Quiz, Search, Leaving }

    internal sealed class Question
    {
        public string Text = "";
        public List<string> Options = new();
        public bool Many;
        public readonly List<string> Picked = new();
    }

    private readonly Grid _sheet = new() { Visibility = Visibility.Collapsed };
    private readonly Grid _sheetIn = new();
    private readonly Border _hint = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private Border _askBtn = null!, _stopBtn = null!;
    private ClaudeLeaf? _leaf;
    private Stage _stage;
    /// <summary>What the keyboard goes through in the sheet, in order.</summary>
    private readonly List<FrameworkElement> _sheetKeys = new();
    private string _asked = "";
    private List<Question> _quiz = new();
    private int _quizAt;
    private IChatRunner? _asker;
    private StackPanel? _looks;

    // ---------------------------------------------------------------- where it's asked for

    /// <summary>The orange star beside "Nova nota".</summary>
    private Border AskButton()
    {
        var turn = new RotateTransform();
        var star = new TextBlock { Text = "✦", FontSize = 15, Foreground = Orange, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = turn };
        var b = _askBtn = new KeyButton
        {
            Width = 38, Margin = new Thickness(6, 0, 0, 6), CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Child = star,
            BorderBrush = Frozen(Color.FromArgb(0x55, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B)),
        };
        NotesMotion.Lift(b, ClaudeOrange, Color.FromArgb(0x26, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B), Color.FromArgb(0x4D, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B));
        void Turn(double to) => turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(420)) { EasingFunction = NotesMotion.Spring });
        b.MouseEnter += (_, _) => Turn(90);
        b.MouseLeave += (_, _) => Turn(0);
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; AskNote(); };
        SetTip(b, Loc.T("notes.new.ai"));
        return b;
    }

    /// <summary>In an empty note: "Escreva ou ✦ peça ao Claude", gone at the first letter.</summary>
    private Border EmptyHint()
    {
        var ask = new KeyButton
        {
            CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 1, 6, 2), Background = new SolidColorBrush(Colors.Transparent), Cursor = Cursors.Hand,
            Child = new TextBlock { Text = "✦ " + Loc.T("notes.new.hint.ai"), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Frozen(Color.FromRgb(0xF0, 0xA1, 0x84)) },
        };
        ask.MouseEnter += (_, _) => Paint(ask, Frozen(Color.FromArgb(0x30, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B)));
        ask.MouseLeave += (_, _) => Paint(ask, Clear);
        ask.MouseLeftButtonUp += (_, e) => { e.Handled = true; AskNote(); };
        _hint.Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new TextBlock { Text = Loc.T("notes.new.hint"), FontSize = 14, Foreground = T3, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center }, ask },
        };
        _hint.Tag = "";
        return _hint;
    }

    private void ShowHint()
    {
        bool on = IsNote && _file is { IsMarkdown: true, ReadOnly: false } && !JobHere && _editor?.IsBlank == true;
        if (on == (_hint.Tag is "on")) return;
        _hint.Tag = on ? "on" : "";
        _hint.LayoutTransform = new ScaleTransform(_zoom, _zoom);
        if (on) _hint.Visibility = Visibility.Visible;
        _hint.IsHitTestVisible = on;
        var fade = new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(on ? 220 : 110));
        fade.Completed += (_, _) => { if (_hint.Tag is not "on") _hint.Visibility = Visibility.Collapsed; };
        _hint.BeginAnimation(OpacityProperty, fade);
    }

    private void AskNote()
    {
        if (_job != null) { if (!JobHere) OpenFile(_job.Path); return; } // (one at a time: to the one being made)
        if (_stage != Stage.None) { CloseSheet(); _editor?.Focus(); }
        else ShowAsk();
    }

    // ---------------------------------------------------------------- the sheet

    private void SetupSheet(Grid page)
    {
        BindingOperations.SetBinding(_sheet, MarginProperty, new Binding(nameof(Margin)) { Source = page }); // (the settings beside the note leave it the same room)
        _sheet.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 20, 20), Children = { new Border { Height = 146 }, _sheetIn } });
        _stopBtn = StopButton();
        _sheet.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || _stage is not (Stage.Ask or Stage.Think or Stage.Quiz)) return;
            e.Handled = true;
            if (_stage == Stage.Ask) { CloseSheet(); _editor?.Focus(); } else ShowAsk();
        };
    }

    private void OpenSheet()
    {
        if (_stage is not (Stage.None or Stage.Leaving)) return;
        CloseClaude();
        _sheetIn.BeginAnimation(OpacityProperty, null);
        _sheet.Visibility = Visibility.Visible;
        _sheet.IsHitTestVisible = true;
        _sheet.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        _leaf = new ClaudeLeaf { HorizontalAlignment = HorizontalAlignment.Center };
        ((Border)((Panel)_sheet.Children[0]).Children[0]).Child = _leaf;
        NotesMotion.Pop(_leaf, 0.7, fade: true);
        var hide = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
        hide.Completed += (_, _) => { if (_stage != Stage.None) _page!.Visibility = Visibility.Hidden; }; // (hidden: neither clicks nor keys reach it)
        _page!.BeginAnimation(OpacityProperty, hide);
    }

    /// <summary>The note back in its place.</summary>
    private void CloseSheet()
    {
        _asker?.Cancel();
        _asker = null;
        if (_stage == Stage.None) return;
        _stage = Stage.None;
        _sheetKeys.Clear();
        _page!.Visibility = Visibility.Visible;
        _page.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
        _sheet.IsHitTestVisible = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
        fade.Completed += (_, _) =>
        {
            if (_stage != Stage.None) return;
            _sheet.Visibility = Visibility.Collapsed;
            _sheetIn.Children.Clear();
            ((Border)((Panel)_sheet.Children[0]).Children[0]).Child = _leaf = null; // (nothing left going round)
        };
        _sheet.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>What the sheet says now, coming from the right (<paramref name="dir"/> 1) or, going back, from the left.</summary>
    private void PutSheet(Stage stage, int dir, params FrameworkElement[] parts)
    {
        OpenSheet();
        _stage = stage;
        _sheetKeys.Clear();
        var all = new StackPanel();
        foreach (var p in parts) { p.HorizontalAlignment = HorizontalAlignment.Center; all.Children.Add(p); }
        _sheetIn.Children.Clear();
        _sheetIn.Children.Add(all);
        var span = TimeSpan.FromMilliseconds(dir == 0 ? 220 : 340);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var slide = new TranslateTransform();
        all.RenderTransform = slide;
        slide.BeginAnimation(dir == 0 ? TranslateTransform.YProperty : TranslateTransform.XProperty, new DoubleAnimation(dir == 0 ? 9 : 24 * dir, 0, span) { EasingFunction = ease });
        all.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, span) { EasingFunction = ease });
    }

    private static TextBlock Headline(string text) => new() { Text = text, FontSize = 21, FontWeight = FontWeights.SemiBold, Foreground = T1, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, Margin = new Thickness(0, 10, 0, 0) };
    private static TextBlock Under(string text) => new() { Text = text, FontSize = 12.5, Foreground = T3, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520, Margin = new Thickness(0, 6, 0, 0) };

    private void KeysTo(FrameworkElement e) => Dispatcher.BeginInvoke(() =>
    {
        if (!e.IsVisible || !IsActive) return;
        if (_byKey && e is not TextBox) Go(e); else e.Focus();
    }, DispatcherPriority.Input);

    // ---------------------------------------------------------------- the request

    private void ShowAsk(string? problem = null)
    {
        _asker?.Cancel();
        _asker = null;
        int dir = _stage is Stage.Quiz or Stage.Think ? -1 : 0;
        var field = ClaudeField(Loc.T("notes.new.field"), 46, 14, Ask, out var box, grows: true);
        field.MaxWidth = 480;
        field.Width = 480;
        field.Margin = new Thickness(0, 16, 0, 0);
        BindingOperations.SetBinding(field, WidthProperty, new Binding(nameof(ActualWidth)) { Source = _sheetIn });
        var parts = new List<FrameworkElement> { Headline(Loc.T("notes.new.what")), field };
        if (problem != null) parts.Add(new TextBlock { Text = problem, FontSize = 12.5, Foreground = Frozen(Color.FromRgb(0xFF, 0x9A, 0x8A)), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 480, Margin = new Thickness(0, 12, 0, 0) });
        var ideas = Ideas(box);
        parts.Add(ideas);
        PutSheet(Stage.Ask, dir, parts.ToArray());
        _sheetKeys.Add(field);
        _sheetKeys.Add(ideas);
        box.Text = _asked;
        box.CaretIndex = _asked.Length;
        void Eyes() => _leaf?.Show(-1, box.Text.Length == 0 ? default : new Vector(Math.Min(7, box.Text.Length * 0.2 - 2), 3)); // (they follow what's written)
        box.TextChanged += (_, _) => { _asked = box.Text; Eyes(); };
        Eyes();
        KeysTo(box);
    }

    /// <summary>Beginnings of a request, to click: what's already written goes on after it.</summary>
    private Grid Ideas(TextBox box)
    {
        var row = new CenterWrap { Gap = 7 };
        var all = new List<FrameworkElement>();
        string[] starts = IdeaIcons.Select(x => Loc.T($"notes.new.idea.{x.Key}.start")).ToArray();
        for (int i = 0; i < IdeaIcons.Length; i++)
        {
            string start = starts[i];
            var icon = new Path { Data = Geometry.Parse(IdeaIcons[i].Icon), Stroke = IdeaInk, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
            var b = new KeyButton
            {
                Height = 31, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 0, 12, 1), BorderThickness = new Thickness(1), BorderBrush = W(0x1A), Background = Clear, Cursor = Cursors.Hand, LitBrush = Orange,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new Canvas { Width = 16, Height = 16, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center, Children = { icon } },
                        new TextBlock { Text = Loc.T($"notes.new.idea.{IdeaIcons[i].Key}"), FontSize = 13, Foreground = T1, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            Presses(b);
            b.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                string rest = box.Text;
                foreach (string s in starts) if (rest.StartsWith(s, StringComparison.Ordinal)) { rest = rest[s.Length..]; break; }
                box.Text = start + rest;
                box.CaretIndex = box.Text.Length;
                KeysTo(box);
                _leaf?.Hop();
            };
            all.Add(b);
            row.Children.Add(b);
            NotesMotion.Pop(b, 0.7, 120 + i * 60, fade: true);
        }
        var glide = NotesMotion.Glide(row, all, new Size(double.PositiveInfinity, double.PositiveInfinity), 10, _ => Color.FromArgb(0x4D, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B), down: true);
        glide.Margin = new Thickness(0, 14, 0, 0);
        return glide;
    }

    private static readonly Brush IdeaInk = Frozen(Color.FromRgb(0xFF, 0xB8, 0x94));
    private static readonly (string Key, string Icon)[] IdeaIcons =
    {
        ("trip", "M8 14.5s4.7-4.2 4.7-7.8a4.7 4.7 0 0 0-9.4 0c0 3.6 4.7 7.8 4.7 7.8zM9.6 6.7a1.6 1.6 0 1 1-3.2 0a1.6 1.6 0 1 1 3.2 0z"), ("recipe", "M2 8h12a6 6 0 0 1-12 0zM6 5.5c-1-1 1-1.5 0-3M9.5 5.5c-1-1 1-1.5 0-3"), ("study", "M8 4c-1.5-1-3.5-1.3-6-1.3v9.6c2.5 0 4.5.3 6 1.3 1.5-1 3.5-1.3 6-1.3V2.7C11.5 2.7 9.5 3 8 4zM8 4v9.6"), ("list", "M2.5 4.5l1 1 1.8-2M2.5 11l1 1 1.8-2M8 4.7h5.5M8 11.2h5.5"),
    };

    /// <summary>It sinks a little under the mouse button and springs back.</summary>
    private static void Presses(Border b, double down = 0.94)
    {
        void Squeeze(double to, int ms)
        {
            if (b.RenderTransform is not ScaleTransform { IsFrozen: false } press) { b.RenderTransform = press = new ScaleTransform(1, 1); b.RenderTransformOrigin = new Point(0.5, 0.5); }
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = to < 1 ? new CubicEase { EasingMode = EasingMode.EaseOut } : NotesMotion.Spring };
            press.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            press.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }
        bool pressed = false;
        b.PreviewMouseLeftButtonDown += (_, _) => { pressed = true; Squeeze(down, 80); };
        b.PreviewMouseLeftButtonUp += (_, _) => { if (pressed) { pressed = false; Squeeze(1, 260); } };
        b.MouseLeave += (_, _) => { if (pressed) { pressed = false; Squeeze(1, 200); } };
    }

    /// <summary>Asked: a few seconds for Claude to say what it would like to know.</summary>
    private void Ask(string what)
    {
        _asked = what;
        PutSheet(Stage.Think, 1, Under(Loc.T("notes.new.asking")));
        _leaf!.Read();
        var runner = _asker = NewRunner();
        runner.Finished += (t, error) =>
        {
            if (runner != _asker) return;
            _asker = null;
            if (error) { ShowAsk(t); return; }
            _quiz = Questions(t);
            _leaf?.Show(-1, default);
            if (_quiz.Count == 0) StartJob(); // (nothing to ask)
            else ShowQuestion(0, 1);
        };
        runner.Run(what, Loc.T("notes.new.p.ask"), false, null);
    }

    /// <summary>Claude's questions out of its JSON; none when it isn't what was asked for (the note is made anyway).</summary>
    internal static List<Question> Questions(string text)
    {
        var list = new List<Question>();
        int from = text.IndexOf('['), to = text.LastIndexOf(']');
        if (from < 0 || to <= from) return list;
        try
        {
            using var doc = JsonDocument.Parse(text[from..(to + 1)]);
            foreach (var x in doc.RootElement.EnumerateArray())
            {
                if (x.ValueKind != JsonValueKind.Object || !x.TryGetProperty("pergunta", out var q) || q.ValueKind != JsonValueKind.String || !x.TryGetProperty("opcoes", out var o) || o.ValueKind != JsonValueKind.Array) continue;
                var options = o.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!.Trim()).Where(v => v.Length > 0).Distinct().Take(6).ToList();
                if (options.Count < 2 || q.GetString()!.Trim().Length == 0) continue;
                list.Add(new Question { Text = q.GetString()!.Trim(), Options = options, Many = x.TryGetProperty("varias", out var m) && m.ValueKind == JsonValueKind.True });
                if (list.Count == 3) break;
            }
        }
        catch (JsonException) { list.Clear(); }
        return list;
    }

    // ---------------------------------------------------------------- its questions

    /// <summary><paramref name="fresh"/>: the question just answered, whose tag comes in.</summary>
    private void ShowQuestion(int n, int dir, int fresh = -1)
    {
        if (n < 0) { ShowAsk(); return; }
        if (n >= _quiz.Count) { StartJob(); return; }
        _quizAt = n;
        var q = _quiz[n];
        bool last = n == _quiz.Count - 1, gone = false;
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 20, 0, 0) };
        var chips = new Border { Margin = new Thickness(0, 16, 0, 0), MaxWidth = 560 };
        Action? keepOwn = null;
        void To(int to, int way)
        {
            if (gone || _stage != Stage.Quiz || _quizAt != n) return;
            if (q.Many || q.Picked.Count == 0) keepOwn?.Invoke(); // (an answer still being typed counts)
            gone = true;
            ShowQuestion(to, way, n);
        }
        // the next one still to be answered; none: the last one, where the note is made
        int Next()
        {
            for (int i = n + 1; i < _quiz.Count; i++) if (_quiz[i].Picked.Count == 0) return i;
            return last ? n + 1 : _quiz.Count - 1;
        }

        Border? next = null;
        string nextSays = "";
        void Foot()
        {
            string says = q.Picked.Count == 0 ? "notes.new.skip" : last ? "notes.new.make" : "notes.new.next";
            if (says == nextSays) return;
            bool first = next == null;
            nextSays = says;
            var b = CardButton(says, q.Picked.Count > 0, () => To(Next(), 1));
            b.Margin = new Thickness(12, 0, 6, 0);
            if (first) foot.Children.Add(b);
            else
            {
                int at = foot.Children.IndexOf(next!);
                foot.Children.RemoveAt(at);
                foot.Children.Insert(at, b);
                NotesMotion.Pop(b, 0.85);
            }
            next = b;
        }

        var options = new Dictionary<string, KeyButton>();
        void Chips(string? pops = null)
        {
            var row = new CenterWrap { Gap = 8 };
            var items = new List<FrameworkElement>();
            options.Clear();
            foreach (string option in q.Options)
            {
                var b = options[option] = Chip(option, q.Picked.Contains(option));
                b.MouseLeftButtonUp += (_, e) => { e.Handled = true; Pick(option, e.GetPosition(b)); };
                items.Add(b);
                row.Children.Add(b);
                if (option == pops) NotesMotion.Pop(b, 0.9);
            }
            var other = Chip(Loc.T("notes.new.other"), false);
            other.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                int at = row.Children.IndexOf(other);
                row.Children.RemoveAt(at);
                row.Children.Insert(at, Own());
            };
            items.Add(other);
            row.Children.Add(other);
            // (one soft background under the mouse that springs from option to option, as in the rest of the window)
            chips.Child = NotesMotion.Glide(row, items, new Size(double.PositiveInfinity, double.PositiveInfinity), 11, _ => Color.FromArgb(0x66, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B), down: true);
        }

        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) }; // (the chosen one springs and is seen lit before it goes; another choice starts it over)
        wait.Tick += (_, _) => { wait.Stop(); To(Next(), 1); };

        void Pick(string option, Point? from = null)
        {
            if (gone) return;
            if (q.Many && q.Picked.Remove(option)) { Spread(options[option], false); Foot(); return; }
            if (!q.Picked.Contains(option))
            {
                if (!q.Many)
                {
                    foreach (string was in q.Picked) if (options.TryGetValue(was, out var b)) Spread(b, false);
                    q.Picked.Clear();
                }
                q.Picked.Add(option);
                if (options.TryGetValue(option, out var now)) Spread(now, true, from); else Chips(option);
            }
            Foot();
            _leaf?.Hop();
            if (q.Many || last) return; // (the note is only made when its button is pressed)
            wait.Stop();
            wait.Start();
        }

        FrameworkElement Own()
        {
            var box = new TextBox
            {
                Background = Clear, BorderThickness = new Thickness(0), Foreground = T1, CaretBrush = Orange, SelectionBrush = Orange, FontSize = 13, Padding = new Thickness(0), MinWidth = 120, MaxWidth = 300, MaxLength = 80,
                VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null,
            };
            System.Windows.Automation.AutomationProperties.SetName(box, Loc.T("notes.new.other.field"));
            var hint = new TextBlock { Text = Loc.T("notes.new.other.field"), FontSize = 13, Foreground = T3, Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            box.TextChanged += (_, _) => hint.Visibility = box.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            bool done = false;
            void End(bool keep)
            {
                if (done) return;
                done = true;
                string own = box.Text.Trim();
                if (!keep || own.Length == 0) { Chips(); return; }
                if (!q.Options.Contains(own)) q.Options.Add(own);
                if (!q.Picked.Contains(own)) Pick(own); else Chips();
            }
            box.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Escape) { e.Handled = true; End(e.Key == Key.Enter); if (next != null) KeysTo(next); } };
            box.LostKeyboardFocus += (_, _) => { if (!gone) Dispatcher.BeginInvoke(() => End(true)); };
            keepOwn = () => End(true);
            KeysTo(box);
            return new Border
            {
                Height = 34, CornerRadius = new CornerRadius(11), Padding = new Thickness(12, 0, 12, 0), Background = W(0x14), BorderThickness = new Thickness(1),
                BorderBrush = Frozen(Color.FromArgb(0xA0, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B)), Child = new Grid { Children = { hint, box } },
            };
        }

        var back = CardButton("notes.new.back", false, () => To(n - 1, -1));
        back.Margin = new Thickness(0, 0, 12, 0);
        foot.Children.Add(back);
        foot.Children.Add(Dots(_quiz.Count, n));
        Foot();
        if (!last) foot.Children.Add(CardButton("notes.new.now", false, () => To(_quiz.Count, 1)));
        Chips();
        var parts = new List<FrameworkElement> { Headline(q.Text) };
        var tags = Answers(n, fresh, i => To(i, i < n ? -1 : 1));
        if (tags != null) parts.Insert(0, tags);
        if (q.Many) parts.Add(Under(Loc.T("notes.new.many")));
        parts.Add(chips);
        parts.Add(foot);
        PutSheet(Stage.Quiz, dir, parts.ToArray());
        if (tags != null) _sheetKeys.Add(tags);
        _sheetKeys.Add(chips);
        _sheetKeys.Add(foot);
        KeysTo(next!);
    }

    /// <summary>The questions already answered, but for the one on screen: a click goes back to that one.</summary>
    private CenterWrap? Answers(int n, int fresh, Action<int> to)
    {
        var row = new CenterWrap { Gap = 6, Margin = new Thickness(0, 8, 0, 2), MaxWidth = 560 };
        for (int i = 0; i < _quiz.Count; i++)
        {
            if (i == n || _quiz[i].Picked.Count == 0) continue;
            int at = i;
            var pencil = new Border { Width = 0, ClipToBounds = true, Child = Drawn("M2 10l.6-2.5L8.3 1.8l1.9 1.9L4.5 9.4z", Brushes.White, 1.4, new Thickness(6, 0, 0, 0)) };
            var b = new KeyButton
            {
                Height = 28, CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 0, 10, 1), BorderThickness = new Thickness(1), BorderBrush = Lights(0x4D), Background = Lights(0x26), Cursor = Cursors.Hand, LitBrush = Orange,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { new TextBlock { Text = string.Join(", ", _quiz[i].Picked), FontSize = 12.5, Foreground = TagInk, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180 }, pencil },
                },
            };
            System.Windows.Automation.AutomationProperties.SetName(b, string.Join(", ", _quiz[i].Picked));
            SetTip(b, _quiz[i].Text);
            Presses(b);
            void Over(bool on)
            {
                Paint(b, Lights((byte)(on ? 0x59 : 0x26)));
                pencil.BeginAnimation(WidthProperty, new DoubleAnimation(on ? 18 : 0, TimeSpan.FromMilliseconds(on ? 200 : 140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            b.MouseEnter += (_, _) => Over(true);
            b.MouseLeave += (_, _) => Over(false);
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; to(at); };
            row.Children.Add(b);
            if (i == fresh) NotesMotion.Pop(b, 0.6, 120, fade: true);
        }
        return row.Children.Count > 0 ? row : null;
    }

    private static readonly Brush TagInk = Frozen(Color.FromRgb(0xFF, 0xD9, 0xC9));
    private static Brush Lights(byte alpha) => Frozen(Color.FromArgb(alpha, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B));
    private static Path Drawn(string shape, Brush ink, double thick, Thickness margin) => new()
    {
        Data = Geometry.Parse(shape), Stroke = ink, StrokeThickness = thick, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Margin = margin,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
    };
    private const string TickShape = "M1.5 5.5 5 9l5.5-7.5";
    private const double TickLong = 7.5; // (in line widths, a little more than it has)

    private static Path Tick(Brush ink) => Drawn(TickShape, ink, 2, new Thickness(0));

    /// <summary>The tick is drawn, from its short end.</summary>
    private static void DrawTick(Path tick, double wait)
    {
        tick.StrokeDashArray = new DoubleCollection { TickLong, TickLong };
        tick.BeginAnimation(Shape.StrokeDashOffsetProperty, NotesMotion.Later(TickLong, 0, 240, wait));
    }

    private static KeyButton Chip(string text, bool on)
    {
        var b = new KeyButton
        {
            Height = 34, CornerRadius = new CornerRadius(11), Padding = new Thickness(14, 0, 14, 1), BorderThickness = new Thickness(1), Cursor = Cursors.Hand, LitBrush = Orange,
            Background = on ? Orange : W(0x14), BorderBrush = on ? Orange : W(0x1C), Tag = on ? "on" : null,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Border { Width = on ? 20 : 0, ClipToBounds = true, Child = Tick(OrangeInk) },
                    new TextBlock { Text = text, FontSize = 13, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = on ? OrangeInk : T1, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 },
                },
            },
        };
        Presses(b);
        return b;
    }

    /// <summary>Chosen: ink spreads from where it was clicked (from its middle, by the keyboard) and a tick is drawn. Not chosen any more: both go.</summary>
    private static void Spread(KeyButton b, bool on, Point? from = null)
    {
        var parts = ((Panel)b.Child).Children;
        var (room, words) = ((Border)parts[0], (TextBlock)parts[1]);
        b.Tag = on ? "on" : null;
        b.BorderBrush = on ? Orange : W(0x1C);
        words.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        var ink = new SolidColorBrush(((SolidColorBrush)words.Foreground).Color);
        words.Foreground = ink;
        ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(((SolidColorBrush)(on ? OrangeInk : T1)).Color, TimeSpan.FromMilliseconds(180)));
        room.BeginAnimation(WidthProperty, new DoubleAnimation(on ? 20 : 0, TimeSpan.FromMilliseconds(on ? 240 : 160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        var rest = ((SolidColorBrush)W(0x14)).Color;
        if (!on)
        {
            var back = new SolidColorBrush(ClaudeOrange);
            b.Background = back;
            back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(rest, TimeSpan.FromMilliseconds(180)));
            return;
        }
        DrawTick((Path)room.Child, 120);
        double w = b.ActualWidth, h = b.ActualHeight;
        var at = from is { } p && new Rect(0, 0, w, h).Contains(p) ? p : new Point(w / 2, h / 2);
        // (the brush is the chip's own background: its round corners cut the ink too)
        var drop = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = at, GradientOrigin = at, RadiusX = 1, RadiusY = 1, GradientStops = { new(ClaudeOrange, 0), new(ClaudeOrange, 0.96), new(rest, 1) } };
        b.Background = drop;
        var grow = new DoubleAnimation(4, Math.Max(at.X, w + 30 - at.X) + h, TimeSpan.FromMilliseconds(380)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        drop.BeginAnimation(RadialGradientBrush.RadiusYProperty, grow);
        grow = grow.Clone();
        grow.Completed += (_, _) => { if (b.Background == drop) b.Background = Orange; };
        drop.BeginAnimation(RadialGradientBrush.RadiusXProperty, grow);
    }

    /// <summary>One dot for each step, the one it's at longer.</summary>
    private static StackPanel Dots(int count, int at)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < count; i++)
        {
            var d = new Border { Width = i == at ? 20 : 6, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(3, 0, 3, 0), Background = i == at ? Orange : i < at ? Frozen(Color.FromArgb(0x99, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B)) : W(0x33) };
            if (i == at) d.BeginAnimation(WidthProperty, new DoubleAnimation(6, 20, TimeSpan.FromMilliseconds(320)) { EasingFunction = NotesMotion.Spring, FillBehavior = FillBehavior.Stop });
            row.Children.Add(d);
        }
        return row;
    }

    // ---------------------------------------------------------------- looking things up

    private const int LooksShown = 5;

    private void ShowSearch()
    {
        _looks = new StackPanel { Width = 330, Margin = new Thickness(0, 14, 0, 0), Children = { Under(Loc.T("notes.new.thinking")) } };
        PutSheet(Stage.Search, _stage == Stage.None ? 0 : 1, Headline(Loc.T("notes.new.searching")), _looks);
        _leaf!.Read(lens: true);
        foreach (string q in _job!.Looks.TakeLast(LooksShown)) ShowLook(q);
    }

    /// <summary>One more thing being looked up: the one before is done.</summary>
    private void ShowLook(string query)
    {
        if (_stage != Stage.Search || _looks is not { } list) return;
        if (list.Children[0] is TextBlock) list.Children.Clear();
        else if (list.Children[^1] is Border before) Found(before);
        if (list.Children.Count == LooksShown) list.Children.RemoveAt(0);

        var turn = new RotateTransform();
        var star = new TextBlock { Text = "✦", FontSize = 13, Foreground = Orange, Width = 14, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = turn };
        turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1300)) { RepeatBehavior = RepeatBehavior.Forever });
        // (a shine that goes over the words while it's the one being looked up)
        var pass = new TranslateTransform(-1, 0);
        var shine = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0.15), RelativeTransform = pass };
        foreach (var (at, alpha) in new[] { (0.3, 0xA8), (0.5, 0xFF), (0.7, 0xA8) }) shine.GradientStops.Add(new GradientStop(Color.FromArgb((byte)alpha, 255, 255, 255), at));
        pass.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-1, 1, TimeSpan.FromMilliseconds(1600)) { RepeatBehavior = RepeatBehavior.Forever });
        var words = new TextBlock { Text = query, FontSize = 13, Foreground = shine, Margin = new Thickness(9, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var row = new Border { Height = 32, CornerRadius = new CornerRadius(10), Padding = new Thickness(11, 0, 11, 0), Margin = new Thickness(0, 0, 0, 6), Background = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255)), Child = new DockPanel { Children = { star, words } } };
        var rise = new TranslateTransform();
        row.RenderTransform = rise;
        rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(380)) { EasingFunction = NotesMotion.Spring });
        row.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        list.Children.Add(row);
    }

    private static void Found(Border row)
    {
        var parts = ((DockPanel)row.Child).Children;
        if (parts[0] is not TextBlock) return;
        parts.RemoveAt(0);
        var tick = Tick(Orange);
        tick.Width = 14;
        parts.Insert(0, tick);
        DrawTick(tick, 0);
        var ink = new SolidColorBrush(Colors.White);
        ((TextBlock)parts[1]).Foreground = ink;
        ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(((SolidColorBrush)T3).Color, TimeSpan.FromMilliseconds(300)));
        Paint(row, W(0x0A));
    }

    // ---------------------------------------------------------------- "Parar"

    private bool _stopOn;

    /// <summary>In the corner while Claude makes a note; under the mouse its little square comes in and it lights up red.</summary>
    private Border StopButton()
    {
        Color red = Color.FromRgb(0xF0, 0x40, 0x5A), rest = Color.FromArgb(0x1C, 255, 255, 255);
        var turn = new RotateTransform(-90);
        var square = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(2.5), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = turn };
        var room = new Border { Width = 0, Child = square, Opacity = 0, VerticalAlignment = VerticalAlignment.Center };
        var back = new SolidColorBrush(rest);
        var b = new KeyButton
        {
            Background = back, CornerRadius = new CornerRadius(10), Padding = new Thickness(13, 6, 13, 7), Cursor = Cursors.Hand, LitBrush = Orange, Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 40, 46),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { room, new TextBlock { Text = Loc.T("notes.ai.stop"), FontSize = 12.5, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center } } },
        };
        var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = red, BlurRadius = 20, ShadowDepth = 0, Opacity = 0 };
        bool over = false;
        void Over(bool on)
        {
            over = on;
            var span = TimeSpan.FromMilliseconds(on ? 260 : 170);
            IEasingFunction ease = on ? NotesMotion.Spring : new CubicEase { EasingMode = EasingMode.EaseOut };
            back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? red : rest, TimeSpan.FromMilliseconds(160)));
            room.BeginAnimation(WidthProperty, new DoubleAnimation(on ? 17 : 0, span) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            room.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(130)));
            turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(on ? 0 : -90, span) { EasingFunction = ease });
            if (on) b.Effect = glow; // (only while it shows: an effect costs)
            var light = new DoubleAnimation(on ? 0.6 : 0, TimeSpan.FromMilliseconds(180));
            light.Completed += (_, _) => { if (!over) b.Effect = null; };
            glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, light);
        }
        b.MouseEnter += (_, _) => Over(true);
        b.MouseLeave += (_, _) => Over(false);
        Presses(b, 0.92);
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; StopJob(); };
        return b;
    }

    private void ShowStop()
    {
        if (JobHere == _stopOn) return;
        _stopOn = JobHere;
        _stopBtn.IsHitTestVisible = _stopOn;
        if (_stopOn)
        {
            _stopBtn.Visibility = Visibility.Visible;
            NotesMotion.Pop(_stopBtn, 0.7, fade: true);
            return;
        }
        var s = (ScaleTransform)_stopBtn.RenderTransform;
        var small = new DoubleAnimation(0.6, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, small);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, small);
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(170));
        fade.Completed += (_, _) => { if (!_stopOn) _stopBtn.Visibility = Visibility.Collapsed; };
        _stopBtn.BeginAnimation(OpacityProperty, fade);
    }

#if DEBUG
    internal string TestStage => _stage.ToString();
    internal void TestAskNote() => AskNote();
    internal void TestAsk(string what) => Ask(what);
    internal FrameworkElement TestSheet => _sheet;
    internal ClaudeLeaf? TestSheetLeaf => _leaf;
    internal FrameworkElement TestHintBox => _hint;
    internal bool TestEmptyHint => _hint.Tag is "on";
    internal List<Question> TestQuiz => _quiz;
    internal int TestQuizAt => _quizAt;
    internal bool TestStopShown => _stopOn;
    internal string TestLooks => _looks == null ? "" : string.Join(" / ", _looks.Children.OfType<Border>().Select(r => ((DockPanel)r.Child).Children is var p && p[0] is Path ? "✓ " + ((TextBlock)p[1]).Text : "✦ " + ((TextBlock)p[1]).Text));
#endif
}

/// <summary>Things in a row, going on in another when they don't fit, each row centred.</summary>
internal sealed class CenterWrap : Panel
{
    public double Gap { get; init; }

    private List<(List<UIElement> Items, double Width, double Height)> Rows(double room)
    {
        var rows = new List<(List<UIElement> Items, double Width, double Height)>();
        foreach (UIElement c in InternalChildren)
        {
            var d = c.DesiredSize;
            if (rows.Count > 0 && rows[^1].Width + Gap + d.Width <= room + 0.1) { var r = rows[^1]; r.Items.Add(c); rows[^1] = (r.Items, r.Width + Gap + d.Width, Math.Max(r.Height, d.Height)); }
            else rows.Add((new() { c }, d.Width, d.Height));
        }
        return rows;
    }

    protected override Size MeasureOverride(Size room)
    {
        foreach (UIElement c in InternalChildren) c.Measure(new Size(room.Width, double.PositiveInfinity));
        var rows = Rows(room.Width);
        return rows.Count == 0 ? new Size() : new Size(rows.Max(r => r.Width), rows.Sum(r => r.Height) + Gap * (rows.Count - 1));
    }

    protected override Size ArrangeOverride(Size size)
    {
        double y = 0;
        foreach (var (items, width, height) in Rows(size.Width))
        {
            double x = Math.Max(0, (size.Width - width) / 2);
            foreach (var c in items) { c.Arrange(new Rect(new Point(x, y), c.DesiredSize)); x += c.DesiredSize.Width + Gap; }
            y += height + Gap;
        }
        return size;
    }
}
