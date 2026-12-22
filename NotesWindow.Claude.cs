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
/// Claude in Notchy Notas: the "✦ Claude" button (Ctrl+J) opens its actions; the answer comes in a card inside the note (NotesWindow.ClaudeRoom.cs) while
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
    private GlideScrollViewer? _cardScroll;
    private Rectangle[] _eyes = Array.Empty<Rectangle>();
    private IChatRunner? _claude;
    private string _answer = "";
    private bool _wholeNote, _cardClosing;

#if DEBUG
    /// <summary>Tests answer with this instead of the real Claude.</summary>
    internal static Func<IChatRunner>? TestRunner;
#endif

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
        _cardActs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        _cardOut.Margin = new Thickness(0, 0, 10, 0);
        var scroll = _cardScroll = new GlideScrollViewer { Content = _cardOut, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 260, Focusable = false, Margin = new Thickness(0, 0, -10, 0) };
        ScrollPolish.Fade(scroll, horizontal: false);
        ScrollPolish.Glow(scroll);
        var inside = new StackPanel { Children = { head, scroll, _cardActs } };
        _card = new Border
        {
            Background = Frozen(Color.FromArgb(0x18, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B)), BorderBrush = Frozen(Color.FromArgb(0x66, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 11, 14, 12),
            Margin = new Thickness(5, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top, Child = inside, Visibility = Visibility.Collapsed,
        };
        _card.SizeChanged += (_, _) => RoomSoon();
        _card.PreviewMouseWheel += (_, e) => { if (scroll.ScrollableHeight < 1 || !scroll.IsMouseOver) { e.Handled = true; _follow = false; _cardIn?.Wheel(e); } };
        _cardRoom.Children.Add(new Grid { VerticalAlignment = VerticalAlignment.Top, RenderTransform = _cardAt, Children = { _card } });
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
        OpenRoom();
        _cardOut!.Opacity = 1;
        if (card.Visibility == Visibility.Visible && !_cardClosing) return;
        _cardClosing = false;
        _cardNew = true;
        card.Visibility = Visibility.Visible;
        NotesMenu.Arrive(card, 0.98, 8);
    }

    /// <summary>Runs <paramref name="task"/> on the selection (or the note) and shows the answer as it comes.</summary>
    private void AskClaude(string task)
    {
        if (_editor == null) return;
        _editor.HoldSource();
        var ed = _editor;
        var (text, whole) = ed.ClaudeSource();
        Stop();
        ShowCard();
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
        StarSpins(true);
        runner.TextChanged += t => { if (runner == _claude) Render(_answer = Clean(t)); };
        runner.Finished += async (t, error) =>
        {
            if (runner != _claude) return;
            if (error) { _claude = null; StarSpins(false); Fail(t); return; }
            _answer = Clean(t.Length > 0 ? t : _answer);
            if (_answer.Contains("](foto:", StringComparison.OrdinalIgnoreCase))
            {
                // a photo of something new in the note: found now, so that the card's buttons put it in ready
                Say(Loc.T("notes.new.photos"));
                string withPhotos = await WithPhotos(_answer, ed.Folder);
                if (runner != _claude) return;
                _answer = withPhotos;
            }
            _claude = null;
            StarSpins(false);
            Render(_answer);
            Say(Loc.T("notes.ai.done"));
            Look("happy");
            var acts = new List<Border>();
            if (_file?.ReadOnly == false)
            {
                bool changed = Continues(text, _answer);
                acts.Add(Hinted(CardButton("notes.ai.replace", changed, () => Apply(true)), true));
                acts.Add(Hinted(CardButton("notes.ai.below", !changed, () => Apply(false)), false));
            }
            acts.Add(CardButton("notes.ai.copy", false, CopyAnswer));
            acts.Add(CardButton("notes.ai.discard", false, CloseClaude));
            PutActs(acts.ToArray());
            GrowCard();
        };
        string prompt = task + (_file?.IsMarkdown == false ? " " + Loc.T("notes.ai.p.plain") : "") + "\n\n" + Loc.T(whole ? "notes.ai.p.note" : "notes.ai.p.sel") + "\n<<<\n" + text + "\n>>>";
        runner.Run(prompt, Loc.T("notes.ai.sys") + (_file?.IsMarkdown == true ? Loc.T("notes.ai.sys.photos") : ""), false, null);
    }

    /// <summary>The answer is the same text with changes (most of its lines are still there): putting it below would repeat it all.</summary>
    internal static bool Continues(string text, string answer)
    {
        static string[] Rows(string s) => s.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        var (had, has) = (Rows(text), Rows(answer).ToHashSet());
        return had.Length >= 3 && had.Count(has.Contains) * 2 >= had.Length;
    }

    /// <summary>An answer with the photos it asks for in it; a line whose photo isn't found goes.</summary>
    private static async System.Threading.Tasks.Task<string> WithPhotos(string text, string folder)
    {
        var lines = text.Split('\n');
        var names = lines.Select(NotePhotos.AskedIn).Where(p => p != null).Select(p => p!.Value.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(NotePhotos.Most).ToList();
        var photos = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var found = await NotePhotos.FindAsync(names, default);
        foreach (string name in names) photos[name] = found.TryGetValue(name, out var p) ? await NotePhotos.KeepAsync(folder, name, p, default) : null;
        return string.Join('\n', lines.Select(l => WithPhoto(l, photos, null)).Where(l => l != null));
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
            // a picture: just its caption, with a small frame
            if (Regex.Match(line, @"^!\[([^\]]*)\]\(") is { Success: true } pic)
            {
                var frame = Glyph("\uEB9F", 12, Orange);
                frame.Margin = new Thickness(0, 0, 8, 0);
                row.Children.Add(frame);
                row.Children.Add(new TextBlock { Text = new MdImage(pic.Groups[1].Value, "").Sized(null).Alt is { Length: > 0 } says ? says : Loc.T("notes.image"), FontSize = 13, Foreground = T3, LineHeight = 20, TextTrimming = TextTrimming.CharacterEllipsis });
                holder.Child = row;
                continue;
            }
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
            row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = bold ? 15.5 : 14, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = T1, LineHeight = 20 });
            holder.Child = row;
        }
        GrowCard();
    }

    private Border CardButton(string key, bool main, Action click)
    {
        var text = new TextBlock { Text = Loc.T(key), FontSize = 11.5, Foreground = main ? OrangeInk : T1, FontWeight = main ? FontWeights.SemiBold : FontWeights.Normal };
        var back = new SolidColorBrush(main ? ClaudeOrange : Color.FromArgb(0x12, 255, 255, 255));
        var b = new KeyButton { Child = text, Background = back, CornerRadius = new CornerRadius(9), Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand };
        var rest = back.Color;
        var lit = main ? Color.FromRgb(0xF2, 0x96, 0x75) : Color.FromArgb(0x24, 255, 255, 255);
        b.MouseEnter += (_, _) => back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(lit, TimeSpan.FromMilliseconds(110)));
        b.MouseLeave += (_, _) => back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(rest, TimeSpan.FromMilliseconds(160)));
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private Border Hinted(Border b, bool replace)
    {
        b.MouseEnter += (_, _) => Hint(replace);
        b.MouseLeave += (_, _) => Hint(null);
        b.GotKeyboardFocus += (_, _) => Hint(replace);
        b.LostKeyboardFocus += (_, _) => Hint(null);
        return b;
    }

    /// <summary>The answer into the note: in place of what Claude worked on, or below it. Ctrl+Z takes it back.</summary>
    private void Apply(bool replace)
    {
        if (_editor == null || _answer.Length == 0) return;
        var ed = _editor;
        // (its lines go from the card to the note: from where they're drawn now)
        var from = ed.Rich == null ? null : _cardOut!.Children.Cast<FrameworkElement>().Select(r => r.TranslatePoint(new Point(0, 2), ed).Y).ToList();
        if (replace && ed.Rich != null) SourceLeaves(ed);
        ed.Focus();
        _placing = true; // (the card stays where it is while it fades)
        try { ed.PutMarkdown(_answer, replace, ClaudeOrange, from); }
        finally { _placing = false; }
        if (ed.Rich != null) { LeaveRoom(); _cardOut!.Opacity = 0; }
        CloseClaude(70); // (the lines glide past its buttons)
    }

    private void CopyAnswer()
    {
        try { Clipboard.SetText(_answer); } catch (System.Runtime.InteropServices.COMException) { return; }
        Say(Loc.T("notes.ai.copied"));
    }

    private void Stop()
    {
        if (_claude == null) return;
        _claude.Cancel();
        _claude = null;
        StarSpins(false);
    }

    /// <summary>Discard: the run stops, the card goes (fades out), the note keeps the keyboard.</summary>
    private void CloseClaude() => CloseClaude(140);

    private void CloseClaude(int ms)
    {
        Stop();
        bool here = _cardIn == null || _cardIn == _editor;
        CloseRoom();
        if (_card is not { Visibility: Visibility.Visible } card || _cardClosing) return;
        if (!here) { card.Visibility = Visibility.Collapsed; return; }
        _cardClosing = true;
        foreach (var e in _eyes) ((TranslateTransform)e.RenderTransform).BeginAnimation(TranslateTransform.XProperty, null);
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(ms));
        fade.Completed += (_, _) => { if (_cardClosing) { card.Visibility = Visibility.Collapsed; card.BeginAnimation(OpacityProperty, null); } };
        card.BeginAnimation(OpacityProperty, fade);
        _editor?.Focus();
    }

    private bool ClaudeOpen => _card is { Visibility: Visibility.Visible } && !_cardClosing;

#if DEBUG
    internal void TestClaude(string task) => AskClaude(task);
    internal void TestClaudeApply(bool replace) => Apply(replace);
    internal string TestClaudeState => _cardState?.Text ?? "";
    internal bool TestClaudeOpen => ClaudeOpen;
    internal void TestCloseClaude() => CloseClaude();
#endif
}

#if DEBUG
/// <summary>A pretend Claude for the tests: the answer comes a few letters at a time.</summary>
internal sealed class FakeRunner : IChatRunner
{
    private string _answer;
    /// <summary>What it answers when it isn't asked to look things up.</summary>
    public string? Plain { get; init; }
    private readonly string[] _looks;
    private global::System.Windows.Threading.DispatcherTimer? _timer;
    /// <summary>What it "looks up" first, 400 ms each; "erro: …" as the answer fails with that.</summary>
    public FakeRunner(string answer, params string[] looks) => (_answer, _looks) = (answer, looks);
    public event Action<string>? Searching;
    public bool Research { get; set; }
    public string System { get; private set; } = "";
    public event Action<string>? TextChanged;
    public event Action<string, bool>? Finished;
    public bool Busy => _timer != null;
    public string Prompt { get; private set; } = "";
    public void Cancel() { _timer?.Stop(); _timer = null; }
    public void Run(string prompt, string systemPrompt, bool followUp, string? imagePath)
    {
        (Prompt, System) = (prompt, systemPrompt);
        int at = 0, look = Research ? 0 : _looks.Length, wait = 0;
        if (!Research && Plain != null) _answer = Plain;
        _timer = new global::System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _timer.Tick += (_, _) =>
        {
            if (look < _looks.Length || wait > 0)
            {
                if (wait-- > 0) return;
                Searching?.Invoke(_looks[look++]);
                wait = 13;
                return;
            }
            if (_answer.StartsWith("erro: ")) { Cancel(); Finished?.Invoke(_answer[6..], true); return; }
            at = Math.Min(_answer.Length, at + (Research || Plain != null ? 24 : 6));
            TextChanged?.Invoke(_answer[..at]);
            if (at < _answer.Length) return;
            Cancel();
            Finished?.Invoke(_answer, false);
        };
        _timer.Start();
    }
}
#endif
