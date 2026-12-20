using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Notchy;

/// <summary>
/// Claude in Notchy Notas: the "✦ Claude" button (Ctrl+J) opens its actions; the answer comes in a card over the note while
/// it's written, and only goes into the note when asked (Substituir / Inserir abaixo), one Ctrl+Z away. All of it in
/// Claude's own orange; it runs on the same Claude (or Gemini) as Notchy Chat.
/// </summary>
public sealed partial class NotesWindow
{
    internal static readonly Color ClaudeOrange = Color.FromRgb(0xE8, 0x82, 0x5F), ClaudeEye = Color.FromRgb(0xFF, 0xB8, 0x94);
    private static readonly Brush Orange = Frozen(ClaudeOrange), OrangeInk = Frozen(Color.FromRgb(0x1E, 0x12, 0x0C));

    private Border? _claudeBtn, _card;
    private StackPanel? _cardOut, _cardActs;
    private TextBlock? _cardState;
    private TextBox? _cardAsk;
    private Rectangle[] _eyes = Array.Empty<Rectangle>();
    private IChatRunner? _claude;
    private string _answer = "";
    private bool _wholeNote, _cardClosing;
    private System.Windows.Controls.Primitives.Popup? _claudeMenu;

#if DEBUG
    /// <summary>Tests answer with this instead of the real Claude.</summary>
    internal static Func<IChatRunner>? TestRunner;
#endif

    private Border ClaudeButton()
    {
        var b = Btn("", "✦ Claude", Loc.T("notes.ai.tip") + " (Ctrl+J)", ShowClaudeMenu);
        b.Tag = true; // (its own hover)
        foreach (var t in ((Panel)b.Child).Children.OfType<TextBlock>()) { t.Foreground = Orange; t.FontWeight = FontWeights.SemiBold; }
        var tint = Frozen(Color.FromArgb(0x2E, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B));
        b.MouseEnter += (_, _) => Paint(b, tint);
        b.MouseLeave += (_, _) => Paint(b, Clear);
        b.Margin = new Thickness(0, 0, 6, 0);
        return b;
    }

    /// <summary>The actions, under the button: on the selection, or the whole note.</summary>
    private void ShowClaudeMenu()
    {
        if (_editor == null || _claudeBtn is not { IsVisible: true } || JustClosed()) return;
        var col = new StackPanel { MinWidth = 210 };
        var panel = NotesMenu.Panel(col, edge: ClaudeOrange);
        var pop = _claudeMenu = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = _claudeBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, VerticalOffset = -2, HorizontalOffset = -60,
            AllowsTransparency = true, StaysOpen = false, Child = panel,
        };
        void Add(string icon, string key, Action act) =>
            col.Children.Add(NotesMenu.Item(icon, Loc.T(key), null, () => { pop.IsOpen = false; act(); }, accent: ClaudeOrange));
        Add("\uE8E4", "notes.ai.summary", () => AskClaude(Loc.T("notes.ai.p.summary")));
        Add("\uE8FD", "notes.ai.topics", () => AskClaude(Loc.T("notes.ai.p.topics")));
        Add("\uE73A", "notes.ai.tasks", () => AskClaude(Loc.T("notes.ai.p.tasks")));
        Add("\uE70F", "notes.ai.improve", () => AskClaude(Loc.T("notes.ai.p.improve")));
        bool english = _editor.IsEnglish;
        Add("\uF2B7", english ? "notes.ai.topt" : "notes.ai.toen", () => AskClaude(Loc.T(english ? "notes.ai.p.topt" : "notes.ai.p.toen")));
        col.Children.Add(NotesMenu.Line());
        Add("\uE8BD", "notes.ai.other", OpenClaudeAsk);
        NotesMenu.Open(pop, () => _popClosed = DateTime.UtcNow);
    }

    // ---------------------------------------------------------------- the card

    private Border Card()
    {
        if (_card != null) return _card;
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var eyes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Height = 12 };
        _eyes = new[] { Eye(), Eye() };
        _eyes[1].Margin = new Thickness(4, 0, 0, 0);
        foreach (var e in _eyes) eyes.Children.Add(e);
        head.Children.Add(eyes);
        head.Children.Add(new TextBlock { Text = "Claude", Foreground = Orange, FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        _cardState = new TextBlock { Foreground = T2, FontSize = 12, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        head.Children.Add(_cardState);
        _cardOut = new StackPanel();
        _cardAsk = new TextBox
        {
            Background = W(0x0E), BorderBrush = Frozen(Color.FromArgb(0x55, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B)), BorderThickness = new Thickness(1),
            Foreground = T1, CaretBrush = Orange, SelectionBrush = Orange, FontSize = 12.5, Padding = new Thickness(8, 6, 8, 6), FocusVisualStyle = null,
            Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
        };
        _cardAsk.Resources[typeof(Border)] = new Style(typeof(Border)) { Setters = { new Setter(Border.CornerRadiusProperty, new CornerRadius(9)) } };
        _cardAsk.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _cardAsk.Text.Trim().Length > 0) { e.Handled = true; AskClaude(_cardAsk.Text.Trim()); }
            else if (e.Key == Key.Escape) { e.Handled = true; CloseClaude(); }
        };
        _cardActs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        _cardOut.Margin = new Thickness(0, 0, 10, 0);
        var scroll = new GlideScrollViewer { Content = _cardOut, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 260, Focusable = false, Margin = new Thickness(0, 0, -10, 0) };
        ScrollPolish.Fade(scroll, horizontal: false);
        ScrollPolish.Glow(scroll);
        var inside = new StackPanel { Children = { head, _cardAsk, scroll, _cardActs } };
        _card = new Border
        {
            Background = Frozen(Color.FromRgb(0x1E, 0x18, 0x22)), BorderBrush = Frozen(Color.FromArgb(0x66, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 11, 14, 12),
            Margin = new Thickness(14, 10, 14, 0), VerticalAlignment = VerticalAlignment.Top, Child = inside, Visibility = Visibility.Collapsed,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 26, ShadowDepth = 6, Direction = 270, Opacity = 0.5, Color = Colors.Black },
        };
        Grid.SetRow(_card, 3);
        Panel.SetZIndex(_card, 20);
        _page!.Children.Add(_card);
        return _card;
    }

    private static Rectangle Eye() => new() { Width = 5, Height = 11, RadiusX = 2.5, RadiusY = 2.5, Fill = Frozen(ClaudeEye), VerticalAlignment = VerticalAlignment.Center, RenderTransform = new TranslateTransform() };

    /// <summary>Thinking: the eyes look left and right; done: a smile (short and round); otherwise still.</summary>
    private void Look(string how)
    {
        foreach (var e in _eyes)
        {
            var move = (TranslateTransform)e.RenderTransform;
            if (how == "think")
            {
                var look = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromMilliseconds(1400) };
                look.KeyFrames.Add(new EasingDoubleKeyFrame(-2, KeyTime.FromPercent(0.3), new CubicEase()));
                look.KeyFrames.Add(new EasingDoubleKeyFrame(2, KeyTime.FromPercent(0.7), new CubicEase()));
                look.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new CubicEase()));
                move.BeginAnimation(TranslateTransform.XProperty, look);
            }
            else move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(150)));
            e.BeginAnimation(HeightProperty, new DoubleAnimation(how == "happy" ? 5 : 11, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase() });
        }
    }

    private bool _cardNew; // (just shown: it opens at its size)
    private double _cardTo;

    /// <summary>The card takes the height of what's in it now, gliding there (asked again on the way: from where it is).</summary>
    private void GrowCard()
    {
        var card = _card!;
        card.UpdateLayout();
        double to = ((StackPanel)card.Child).Children.Cast<UIElement>().Sum(c => c.DesiredSize.Height) + card.Padding.Top + card.Padding.Bottom + 2;
        bool fresh = _cardNew;
        _cardNew = false;
        if (!fresh && Math.Abs(to - _cardTo) < 0.5) return;
        _cardTo = to;
        card.BeginAnimation(HeightProperty, fresh ? null : new DoubleAnimation(card.ActualHeight, to, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
    }

    private void Say(string text)
    {
        if (_cardState!.Text == text) return;
        _cardState.Text = text;
        _cardState.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
    }

    /// <summary>The card's buttons, popping in one by one.</summary>
    private void PutActs(params Border[] acts)
    {
        _cardActs!.Children.Clear();
        for (int i = 0; i < acts.Length; i++)
        {
            _cardActs.Children.Add(acts[i]);
            NotesMotion.Pop(acts[i], 0.7, 120 + i * 60, fade: true);
        }
    }

    private void ShowCard()
    {
        var card = Card();
        if (card.Visibility == Visibility.Visible && !_cardClosing) return;
        _cardClosing = false;
        _cardNew = true;
        card.Visibility = Visibility.Visible;
        NotesMenu.Arrive(card, 0.98, 8);
    }

    /// <summary>"Pedir outra coisa…": the card with a field for what to do.</summary>
    private void OpenClaudeAsk()
    {
        if (_editor == null) return;
        Stop();
        ShowCard();
        _cardOut!.Children.Clear();
        PutActs(CardButton("notes.ai.discard", false, CloseClaude));
        bool whole = _editor.ClaudeSource().Whole;
        Say(Loc.T(whole ? "notes.ai.ask.all" : "notes.ai.ask.sel"));
        _cardAsk!.Text = "";
        _cardAsk.Visibility = Visibility.Visible;
        GrowCard();
        Look("");
        Dispatcher.BeginInvoke(() => { _cardAsk.Focus(); Keyboard.Focus(_cardAsk); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Runs <paramref name="task"/> on the selection (or the note) and shows the answer as it comes.</summary>
    private void AskClaude(string task)
    {
        if (_editor == null) return;
        var (text, whole) = _editor.ClaudeSource();
        Stop();
        ShowCard();
        _cardAsk!.Visibility = Visibility.Collapsed;
        _cardOut!.Children.Clear();
        PutActs(CardButton("notes.ai.stop", false, CloseClaude));
        _answer = "";
        _wholeNote = whole;
        if (text.Trim().Length == 0)
        {
            Fail(Loc.T("notes.ai.empty"));
            return;
        }
        Say(Loc.T("notes.ai.writing"));
        GrowCard();
        Look("think");
        var runner = _claude = NewRunner();
        runner.TextChanged += t => { if (runner == _claude) Render(_answer = Clean(t)); };
        runner.Finished += (t, error) =>
        {
            if (runner != _claude) return;
            if (error) { Fail(t); return; }
            _answer = Clean(t.Length > 0 ? t : _answer);
            Render(_answer);
            Say(Loc.T("notes.ai.done"));
            Look("happy");
            var acts = new List<Border>();
            if (_file?.ReadOnly == false)
            {
                acts.Add(CardButton("notes.ai.replace", false, () => Apply(true)));
                acts.Add(CardButton("notes.ai.below", true, () => Apply(false)));
            }
            acts.Add(CardButton("notes.ai.copy", false, CopyAnswer));
            acts.Add(CardButton("notes.ai.discard", false, CloseClaude));
            PutActs(acts.ToArray());
            GrowCard();
        };
        string prompt = task + (_file?.IsMarkdown == false ? " " + Loc.T("notes.ai.p.plain") : "") + "\n\n" + Loc.T(whole ? "notes.ai.p.note" : "notes.ai.p.sel") + "\n<<<\n" + text + "\n>>>";
        runner.Run(prompt, Loc.T("notes.ai.sys"), false, null);
    }

    private IChatRunner NewRunner()
    {
#if DEBUG
        if (TestRunner != null) return TestRunner();
#endif
        return S.ChatUseGemini ? new GeminiRunner(Dispatcher) : new ClaudeRunner(Dispatcher);
    }

    private void Fail(string message)
    {
        Say(Loc.T("notes.ai.failed"));
        Look("");
        _cardOut!.Children.Clear();
        _cardOut.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Frozen(Color.FromRgb(0xFF, 0x9A, 0x8A)) });
        PutActs(CardButton("notes.ai.discard", false, CloseClaude));
        GrowCard();
    }

    /// <summary>An answer wrapped in a code fence loses it (it's text for the note).</summary>
    private static string Clean(string t)
    {
        t = t.Replace("\r\n", "\n").Trim();
        var m = Regex.Match(t, @"^```[a-zA-Z]*\n(.*?)\n?```$", RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value.Trim() : t;
    }

    /// <summary>The answer as the note will show it: to-do boxes, bullets, headings in bold.</summary>
    private void Render(string md)
    {
        if (_cardOut == null) return;
        // (a line keeps its place as the answer comes: only what changed is made again, and a new one rises in)
        var lines = md.Split('\n');
        var rows = _cardOut.Children;
        while (rows.Count > lines.Length) rows.RemoveAt(rows.Count - 1);
        int before = rows.Count;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd();
            if (i == rows.Count)
            {
                var rise = new TranslateTransform();
                var added = new Border { RenderTransform = rise };
                double wait = Math.Min(70, 350.0 / lines.Length) * (i - before);
                rise.BeginAnimation(TranslateTransform.YProperty, NotesMotion.Later(10, 0, 240, wait));
                added.BeginAnimation(OpacityProperty, NotesMotion.Later(0, 1, 240, wait));
                rows.Add(added);
            }
            var holder = (Border)rows[i];
            if (holder.Tag as string == line) continue;
            holder.Tag = line;
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var m = Regex.Match(line, @"^(\s*)[-*+]\s+\[([ xX])\]\s*(.*)$");
            bool bold = false;
            string text = line;
            if (m.Success)
            {
                var box = new Border
                {
                    Width = 13, Height = 13, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.5), Margin = new Thickness(m.Groups[1].Length * 8, 0, 8, 0),
                    BorderBrush = W(0x88), Background = m.Groups[2].Value == " " ? Clear : Orange, VerticalAlignment = VerticalAlignment.Center,
                };
                row.Children.Add(box);
                text = m.Groups[3].Value;
            }
            else if (Regex.Match(line, @"^(#{1,6})\s+(.*)$") is { Success: true } h) { text = h.Groups[2].Value; bold = true; }
            else if (Regex.Match(line, @"^(\s*)[-*+]\s+(.*)$") is { Success: true } b) text = new string(' ', b.Groups[1].Length * 2) + "•  " + b.Groups[2].Value;
            text = Regex.Replace(text, @"\*\*(.+?)\*\*|__(.+?)__|~~(.+?)~~|\*(.+?)\*", x => x.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value);
            text = Regex.Replace(text, @"\[(.+?)\]\((.+?)\)", "$1");
            row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = bold ? 13.5 : 12.8, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = T1, LineHeight = 20 });
            holder.Child = row;
        }
        GrowCard();
    }

    private Border CardButton(string key, bool main, Action click)
    {
        var text = new TextBlock { Text = Loc.T(key), FontSize = 11.5, Foreground = main ? OrangeInk : T1, FontWeight = main ? FontWeights.SemiBold : FontWeights.Normal };
        var back = new SolidColorBrush(main ? ClaudeOrange : Color.FromArgb(0x12, 255, 255, 255));
        var b = new Border { Child = text, Background = back, CornerRadius = new CornerRadius(9), Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand };
        var rest = back.Color;
        var lit = main ? Color.FromRgb(0xF2, 0x96, 0x75) : Color.FromArgb(0x24, 255, 255, 255);
        b.MouseEnter += (_, _) => back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(lit, TimeSpan.FromMilliseconds(110)));
        b.MouseLeave += (_, _) => back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(rest, TimeSpan.FromMilliseconds(160)));
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    /// <summary>The answer into the note: in place of what Claude worked on, or below it. Ctrl+Z takes it back.</summary>
    private void Apply(bool replace)
    {
        if (_editor == null || _answer.Length == 0) return;
        _editor.Focus();
        _editor.PutMarkdown(_answer, replace, ClaudeOrange);
        CloseClaude();
    }

    private void CopyAnswer()
    {
        try { Clipboard.SetText(_answer); } catch (System.Runtime.InteropServices.COMException) { return; }
        Say(Loc.T("notes.ai.copied"));
    }

    private void Stop()
    {
        _claude?.Cancel();
        _claude = null;
    }

    /// <summary>Discard: the run stops, the card goes (fades out), the note keeps the keyboard.</summary>
    private void CloseClaude()
    {
        Stop();
        if (_card is not { Visibility: Visibility.Visible } card || _cardClosing) return;
        _cardClosing = true;
        foreach (var e in _eyes) ((TranslateTransform)e.RenderTransform).BeginAnimation(TranslateTransform.XProperty, null);
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) => { if (_cardClosing) { card.Visibility = Visibility.Collapsed; card.BeginAnimation(OpacityProperty, null); } };
        card.BeginAnimation(OpacityProperty, fade);
        _editor?.Focus();
    }

    private bool ClaudeOpen => _card is { Visibility: Visibility.Visible } && !_cardClosing;

#if DEBUG
    internal void TestClaude(string task) => AskClaude(task);
    internal void TestClaudeMenu() => ShowClaudeMenu();
    internal void TestClaudeApply(bool replace) => Apply(replace);
    internal string TestClaudeState => _cardState?.Text ?? "";
    internal bool TestClaudeOpen => ClaudeOpen;
    internal FrameworkElement? TestClaudeMenuPanel => _claudeMenu is { IsOpen: true } m ? m.Child as FrameworkElement : null;
    internal void TestCloseClaudeMenu() { if (_claudeMenu != null) _claudeMenu.IsOpen = false; _popClosed = DateTime.MinValue; }
    internal void TestCloseClaude() => CloseClaude();
#endif
}

#if DEBUG
/// <summary>A pretend Claude for the tests: the answer comes a few letters at a time.</summary>
internal sealed class FakeRunner : IChatRunner
{
    private readonly string _answer;
    private System.Windows.Threading.DispatcherTimer? _timer;
    public FakeRunner(string answer) => _answer = answer;
    public event Action<string>? TextChanged;
    public event Action<string, bool>? Finished;
    public bool Busy => _timer != null;
    public string Prompt { get; private set; } = "";
    public void Cancel() { _timer?.Stop(); _timer = null; }
    public void Run(string prompt, string systemPrompt, bool followUp, string? imagePath)
    {
        Prompt = prompt;
        int at = 0;
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _timer.Tick += (_, _) =>
        {
            at = Math.Min(_answer.Length, at + 6);
            TextChanged?.Invoke(_answer[..at]);
            if (at < _answer.Length) return;
            Cancel();
            Finished?.Invoke(_answer, false);
        };
        _timer.Start();
    }
}
#endif
