using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// Notchy Chat tab: drag the eyes onto something (or circle it on screen) and ask Claude about it.
/// Answers come from the user's own Claude Code ("claude -p"), streamed live into the island.
/// </summary>
public partial class MainWindow
{
    private static readonly Color ChatColor = Color.FromRgb(0xFF, 0xAA, 0x4C);
    private static string G(int code) => ((char)code).ToString();

    private enum ChatView { Idle, Answer }

    private ClaudeRunner? _claudeRunner;
    private GeminiRunner? _geminiRunner;
    private IChatRunner? _runner => S.ChatUseGemini ? _geminiRunner : _claudeRunner;
    private ChatView _chatView = ChatView.Idle;
    private CapturedText? _ctxText;
    private string? _ctxImage;
    private bool _ctxChangedSinceAnswer;
    private string _answer = "";
    private string _lastAction = "";
    private bool _hasConversation;
    private bool _draggingEyes;

    // UI
    private StackPanel _idleView = null!;
    private Grid _answerView = null!;
    private Border _ctxCard = null!, _ctxThumb = null!;
    private TextBlock _ctxLabel = null!, _ctxPreview = null!, _ctxIcon = null!;
    private TextBlock _chatTitle = null!, _chatSub = null!;
    private TextBox _chatInput = null!;
    private TextBlock _chatPlaceholder = null!;
    private TextBlock _answerLabel = null!, _answerText = null!;
    // thinking: the start screen's big eyes stay, with a pool of light under them, until the first word comes
    private Grid _thinkingView = null!;
    private TextBlock _thinkingHint = null!;
    private Ellipse _thinkPool = null!;
    private bool _thinkingOn;
    private readonly TranslateTransform _thinkLook = new(), _thinkRise = new();
    private readonly ScaleTransform _thinkShrink = new(1, 1), _thinkPoolScale = new(1, 1);
    private ScrollViewer _answerScroll = null!;
    private Button _copyButton = null!, _replaceButton = null!, _settingsButton = null!, _retryButton = null!;
    private Button _ctxClear = null!,_newChatButton = null!, _sendButton = null!;
    // the answer's header: the context card, shrunk to one line (variant B)
    private Border _ansCard = null!, _ansThumb = null!;
    private TextBlock _ansIcon = null!, _ansText = null!;
    private readonly TranslateTransform _ansCardMove = new();
    private StackPanel _errorPanel = null!;
    private TextBlock _errTitle = null!, _errSub = null!;
    private string _lastQuestion = "";
    private bool _sendDimmed = true;
    private FrameworkElement _bigEyes = null!;
    private readonly ScaleTransform _bigEyesScale = new(1, 1);
    private Window? _ghost;
    private readonly Dictionary<string, TextBlock> _chipLabels = new();

    private bool HasContext => _ctxText != null || _ctxImage != null;
    private double ChatContentHeight => _chatView == ChatView.Answer ? 292 : HasContext ? 262 : 214;
    private bool ChatKeepsOpen => (_chatInput != null && (_chatInput.IsKeyboardFocused && IsActive || _draggingEyes || _chatPinned)) || FocusTaskBox.IsKeyboardFocused && IsActive;

    // =====================================================================================
    // build
    // =====================================================================================

    private void InitChat()
    {
        _claudeRunner = new ClaudeRunner(Dispatcher);
        _geminiRunner = new GeminiRunner(Dispatcher);
        foreach (IChatRunner runner in new IChatRunner[] { _claudeRunner, _geminiRunner })
        {
            runner.TextChanged += t =>
            {
                _answer = t;
                RenderAnswer(t, streaming: true);
            };
            runner.Finished += OnChatFinished;
        }

        ChatTab.RowDefinitions.Add(new RowDefinition());
        ChatTab.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        BuildIdleView();
        BuildAnswerView();
        var input = BuildInput();
        Grid.SetRow(input, 1);
        ChatTab.Children.Add(_idleView);
        ChatTab.Children.Add(_answerView);
        ChatTab.Children.Add(input);

        Deactivated += (_, _) => OnIslandDeactivated();

        ApplyChatTexts();
        UpdateChatView(animate: false);
    }

    private void BuildIdleView()
    {
        _idleView = new StackPanel { VerticalAlignment = VerticalAlignment.Top };

        // big draggable eyes
        var eyes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 2; i++)
            eyes.Children.Add(new Ellipse
            {
                Width = 22,
                Height = 14,
                Margin = new Thickness(7, 0, 7, 0),
                Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xA5, 0x3D)),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _blink
            });
        eyes.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Opacity = 0.9, Color = Color.FromRgb(0xFF, 0x96, 0x2E) };
        var eyesHost = new Border
        {
            Width = 110,
            Height = 42,
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = eyes,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _bigEyesScale,
            Margin = new Thickness(0, 4, 0, 0)
        };
        eyesHost.MouseEnter += (_, _) => AnimateScale(_bigEyesScale, 1.12);
        eyesHost.MouseLeave += (_, _) => { if (!_draggingEyes) AnimateScale(_bigEyesScale, 1); };
        eyesHost.MouseLeftButtonDown += EyesDragStart;
        eyesHost.MouseMove += EyesDragMove;
        eyesHost.MouseLeftButtonUp += EyesDragEnd;
        eyesHost.LostMouseCapture += (_, _) => { if (_draggingEyes) EndDragCancelled(); };
        _bigEyes = eyesHost;
        _idleView.Children.Add(eyesHost);

        _chatTitle = new TextBlock { FontSize = 15.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        _chatSub = new TextBlock { FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _idleView.Children.Add(_chatTitle);
        _idleView.Children.Add(_chatSub);

        // captured context card
        _ctxThumb = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(7), Visibility = Visibility.Collapsed };
        _ctxIcon = new TextBlock { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 15, Foreground = new SolidColorBrush(ChatColor), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) };
        _ctxLabel = new TextBlock { FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)), TextTrimming = TextTrimming.CharacterEllipsis };
        _ctxPreview = new TextBlock { FontSize = 12, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
        texts.Children.Add(_ctxLabel);
        texts.Children.Add(_ctxPreview);
        var clear = _ctxClear = new Button { Style = (Style)FindResource("IconButton"), Content = G(0xE711), FontSize = 10, Padding = new Thickness(7), VerticalAlignment = VerticalAlignment.Center };
        clear.Click += (_, _) => ClearContext();
        var cardGrid = new Grid();
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition());
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lead = new Grid();
        lead.Children.Add(_ctxThumb);
        lead.Children.Add(_ctxIcon);
        cardGrid.Children.Add(lead);
        Grid.SetColumn(texts, 1);
        cardGrid.Children.Add(texts);
        Grid.SetColumn(clear, 2);
        cardGrid.Children.Add(clear);
        _ctxCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, ChatColor.R, ChatColor.G, ChatColor.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 5, 4, 5),
            Margin = new Thickness(0, 9, 0, 0),
            Child = cardGrid,
            Visibility = Visibility.Collapsed
        };
        _idleView.Children.Add(_ctxCard);

        // quick actions
        var chips = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        chips.Children.Add(Chip("explain", 0xE82F));
        chips.Children.Add(Chip("spelling", 0xE8FB));
        chips.Children.Add(Chip("translate", 0xE774));
        chips.Children.Add(Chip("summarize", 0xE8FD));
        chips.Children.Add(Chip("lens", 0xE8B3));
        _idleView.Children.Add(chips);
    }

    private Button Chip(string action, int glyph)
    {
        // (white: the other features' colours belong to them; the Chat's amber is in the eyes)
        var icon = new TextBlock { Text = G(glyph), FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(0xD9, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { FontFamily = (FontFamily)FindResource("UiFont"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _chipLabels[action] = label;
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(icon);
        content.Children.Add(label);
        var b = new Button { Style = (Style)FindResource("PillButton"), Content = content, Padding = new Thickness(11, 6, 12, 6), Margin = new Thickness(3) };
        // Grab the selection the moment the button goes down, before anything can move the focus.
        // (not with text typed in the box: that is what the button acts on, and the other app gets no Ctrl+C)
        if (action != "lens") b.PreviewMouseLeftButtonDown += (_, _) => { if (_chatInput.Text.Trim().Length == 0) BeginSelectionCapture(action); else _pendingSelection = null; };
        b.Click += (_, _) =>
        {
            if (action == "lens") _ = LensCaptureAsync();
            else RunChatAction(action, "");
        };
        return b;
    }

    private void BuildAnswerView()
    {
        _answerView = new Grid { Visibility = Visibility.Collapsed };
        _answerView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _answerView.RowDefinitions.Add(new RowDefinition());
        _answerView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // header: the context card from the start screen, shrunk to one line, and "new conversation"
        var header = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        _ansThumb = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(5), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        _ansIcon = new TextBlock { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, Foreground = new SolidColorBrush(ChatColor), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        _ansText = new TextBlock { FontSize = 12, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        // (no X here: once answered, taking the text away left the answer in place and the card empty; + starts over)
        var ansGrid = new Grid();
        ansGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ansGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var ansLead = new Grid();
        ansLead.Children.Add(_ansThumb);
        ansLead.Children.Add(_ansIcon);
        ansGrid.Children.Add(ansLead);
        Grid.SetColumn(_ansText, 1);
        ansGrid.Children.Add(_ansText);
        _ansCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, ChatColor.R, ChatColor.G, ChatColor.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 2, 10, 2),
            MinHeight = 28,
            Margin = new Thickness(0, 0, 36, 0),
            RenderTransform = _ansCardMove,
            Child = ansGrid
        };
        _newChatButton = new Button { Style = (Style)FindResource("IconButton"), Content = G(0xE710), FontSize = 11, Padding = new Thickness(7), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _newChatButton.Click += (_, _) => NewChat();
        header.Children.Add(_ansCard);
        header.Children.Add(_newChatButton);
        _answerView.Children.Add(header);

        _answerLabel = new TextBlock { FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 7, 0, 2) };
        BuildThinkingView();
        _answerText = new TextBlock { FontSize = 13, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, LineHeight = 19 };

        // an error: what went wrong in white, the way out in the buttons below (the eyes are already sad)
        _errTitle = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, LineHeight = 19 };
        _errSub = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 2, 0, 0) };
        var errTexts = new StackPanel();
        errTexts.Children.Add(_errTitle);
        errTexts.Children.Add(_errSub);
        var errIcon = new TextBlock { Text = G(0xE783), FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 14, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), Margin = new Thickness(0, 3, 8, 0) };
        var errGrid = new Grid();
        errGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        errGrid.ColumnDefinitions.Add(new ColumnDefinition());
        errGrid.Children.Add(errIcon);
        Grid.SetColumn(errTexts, 1);
        errGrid.Children.Add(errTexts);
        _errorPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
        _errorPanel.Children.Add(errGrid);

        var answerStack = new StackPanel();
        answerStack.Children.Add(_answerLabel);
        answerStack.Children.Add(_thinkingView);
        answerStack.Children.Add(_answerText);
        answerStack.Children.Add(_errorPanel);
        var answerHost = Scroller(answerStack);
        _answerScroll = (ScrollViewer)answerHost.Children[0];
        // (rises with the card: alone, the card slid over "Corrigir ortografia" under it)
        answerHost.RenderTransform = _ansCardMove;
        Grid.SetRow(answerHost, 1);
        _answerView.Children.Add(answerHost);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        // Copy keeps the conversation: the button says "Copiado!" for a moment, and you can still ask more
        _copyButton = SmallPill(0xE8C8, "chat.copy", async () =>
        {
            try { Clipboard.SetText(_answer); } catch { }
            Happy();
            var parts = ((StackPanel)_copyButton.Content).Children;
            var icon = (TextBlock)parts[0];
            var label = (TextBlock)parts[1];
            icon.Text = G(0xE73E);
            label.Text = Loc.T("chat.copied");
            icon.Foreground = label.Foreground = new SolidColorBrush(ChatColor);
            await Task.Delay(1600);
            icon.Text = G(0xE8C8);
            label.Text = Loc.T("chat.copy");
            icon.ClearValue(TextBlock.ForegroundProperty);
            label.ClearValue(TextBlock.ForegroundProperty);
        });
        _replaceButton = SmallPill(0xE8AB, "chat.replace", async () =>
        {
            if (_ctxText == null) return;
            _replacingText = true; // (it clicks into the other app itself: that's not a click outside)
            try { await ScreenContext.ReplaceSelectionAsync(_ctxText, _answer); }
            finally { _replacingText = false; }
            FlashLabel(Loc.T("chat.replaced"));
            Happy();
            await BackToChatHomeAsync();
        });
        _settingsButton = SmallPill(0xE713, "chat.settings", () => App.OpenSettings("chat"));
        _settingsButton.Background = new SolidColorBrush(ChatColor);
        _settingsButton.Foreground = new SolidColorBrush(Color.FromRgb(0x14, 0x0E, 0x1E));
        _retryButton = SmallPill(0xE72C, "chat.retry", RetryChat);
        foreach (var b in new[] { _copyButton, _replaceButton, _settingsButton, _retryButton })
        {
            b.Visibility = Visibility.Collapsed;
            buttons.Children.Add(b);
        }
        Grid.SetRow(buttons, 2);
        _answerView.Children.Add(buttons);
    }

    private void BuildThinkingView()
    {
        // the same big eyes as the start screen, squinting a little ("hmm..."), looking up and drifting to the side
        var eyes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 28, 0, 0), RenderTransform = _thinkLook };
        for (int i = 0; i < 2; i++)
            eyes.Children.Add(new Ellipse
            {
                Width = 22,
                Height = 14,
                Margin = new Thickness(7, 0, 7, 0),
                Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xA5, 0x3D)),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new TransformGroup { Children = { new ScaleTransform(1, 0.72), _blink } }
            });
        eyes.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Opacity = 0.9, Color = Color.FromRgb(0xFF, 0x96, 0x2E) };

        var pool = new RadialGradientBrush(Color.FromArgb(0x3A, ChatColor.R, ChatColor.G, ChatColor.B), Color.FromArgb(0, ChatColor.R, ChatColor.G, ChatColor.B));
        _thinkPool = new Ellipse { Width = 130, Height = 38, Fill = pool, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 34, 0, 0), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _thinkPoolScale };
        _thinkingHint = new TextBlock { FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(0x77, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 60, 0, 0) };

        _thinkingView = new Grid
        {
            Height = 78,
            Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(0.5, 0.3),
            RenderTransform = new TransformGroup { Children = { _thinkShrink, _thinkRise } }
        };
        _thinkingView.Children.Add(_thinkPool);
        _thinkingView.Children.Add(eyes);
        _thinkingView.Children.Add(_thinkingHint);
    }

    /// <summary>
    /// On: the big eyes think in the answer's place (and the header's small pair steps aside: one pair at a time).
    /// Off: they shrink and rise toward the header, where the small pair comes back.
    /// </summary>
    private void SetThinking(bool on)
    {
        if (on)
        {
            _thinkingOn = true;
            _thinkingHint.Text = Loc.T("chat.thinking");
            foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty }) _thinkShrink.BeginAnimation(p, null);
            _thinkRise.BeginAnimation(TranslateTransform.YProperty, null);
            _thinkingView.BeginAnimation(OpacityProperty, null);
            _thinkingView.Opacity = 1;
            _thinkingView.Visibility = Visibility.Visible;
            var slow = new SineEase { EasingMode = EasingMode.EaseInOut };
            _thinkLook.Y = -3;
            _thinkLook.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(1, 6, TimeSpan.FromSeconds(1.2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = slow });
            _thinkPool.BeginAnimation(OpacityProperty, new DoubleAnimation(0.5, 1, TimeSpan.FromSeconds(1.1)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = slow });
            foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
                _thinkPoolScale.BeginAnimation(p, new DoubleAnimation(0.85, 1.1, TimeSpan.FromSeconds(1.1)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = slow });
            return;
        }
        if (!_thinkingOn) return;
        _thinkingOn = false;
        void Stop()
        {
            _thinkingView.Visibility = Visibility.Collapsed;
            _thinkLook.BeginAnimation(TranslateTransform.XProperty, null);
            _thinkPool.BeginAnimation(OpacityProperty, null);
            foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty }) _thinkPoolScale.BeginAnimation(p, null);
        }
        if (!IsLoaded || S.SpeedFactor <= 0 || _state != IslandState.Expanded || _chatView != ChatView.Answer)
        {
            Stop();
            return;
        }
        // shrink and rise toward the header, fading as the small pair grows back up there
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var d = TimeSpan.FromMilliseconds(Dur(340));
        foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
            _thinkShrink.BeginAnimation(p, new DoubleAnimation(0.3, d) { EasingFunction = ease });
        _thinkRise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-90, d) { EasingFunction = ease });
        var fade = new DoubleAnimation(0, d) { EasingFunction = ease };
        fade.Completed += (_, _) => { if (!_thinkingOn) Stop(); };
        _thinkingView.BeginAnimation(OpacityProperty, fade);
    }

    private readonly IslandOutline _chatOutline = new();
    private double _chatLightOpacity;

    /// <summary>Every frame: while Notchy Chat thinks, the island's outline breathes in amber (unless another light is on).</summary>
    private void UpdateChatLight()
    {
        bool otherLight = ClaudeLight.Visibility == Visibility.Visible || TransferLight.Visibility == Visibility.Visible || FocusLight.Visibility == Visibility.Visible;
        bool show = _thinkingOn && _chatView == ChatView.Answer && _tab == Tab.Chat && _state == IslandState.Expanded &&
                    !otherLight && !_introActive && !_islandMorphing && !IslandLightsOff;
        double k = Ease(Math.Clamp(0.14 / Math.Max(0.3, S.SpeedFactor), 0.05, 0.5));
        _chatLightOpacity += ((show ? 1 : 0) - _chatLightOpacity) * k;
        if (IslandLightsOff || otherLight) _chatLightOpacity = 0;
        if (_chatLightOpacity < 0.01 && !show)
        {
            if (ChatLight.Visibility == Visibility.Visible) ChatLight.Visibility = Visibility.Collapsed;
            return;
        }
        ChatLight.Visibility = Visibility.Visible;
        double W = Island.ActualWidth, H = Island.ActualHeight - _topHidden;
        if (W < 2 || H < 2) return;
        if (_chatOutline.Build(W, H, _topHidden, OutlineTurn))
        {
            ChatLight.Width = W;
            ChatLight.Height = H + _topHidden;
            ChatLight.Data = _chatOutline.Segment(0, _chatOutline.Length);
        }
        ChatLight.Margin = Island.Margin;
        ChatLight.RenderTransform = Island.RenderTransform;
        double breath = 0.25 + 0.75 * (0.5 + 0.5 * Math.Sin(AnimNow * Math.PI * 2 / 2.2));
        ChatLight.Opacity = _chatLightOpacity * breath;
    }

    private Button SmallPill(int glyph, string key, Action action)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock { Text = G(glyph), FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
        var label = new TextBlock { FontFamily = (FontFamily)FindResource("UiFont"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Tag = key };
        content.Children.Add(label);
        var b = new Button { Style = (Style)FindResource("PillButton"), Content = content, Padding = new Thickness(10, 4, 11, 4), Margin = new Thickness(0, 0, 6, 0), Tag = label };
        b.Click += (_, _) => action();
        return b;
    }

    private UIElement BuildInput()
    {
        _chatInput = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Brushes.White,
            CaretBrush = Brushes.White,
            SelectionBrush = new SolidColorBrush(ChatColor),
            FontSize = 13,
            FontFamily = (FontFamily)FindResource("UiFont"),
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(12, 0, 6, 0),
            FocusVisualStyle = null
        };
        _chatPlaceholder = new TextBlock { FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(0x77, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), IsHitTestVisible = false };
        _chatInput.TextChanged += (_, _) =>
        {
            bool empty = _chatInput.Text.Length == 0;
            _chatPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            // the white send button only lights up when there is something to send (it was the brightest thing on the page)
            if (empty != _sendDimmed)
            {
                _sendDimmed = empty;
                _sendButton.BeginAnimation(OpacityProperty, new DoubleAnimation(empty ? 0.35 : 1, TimeSpan.FromMilliseconds(Dur(180))));
            }
        };
        _chatInput.PreviewMouseLeftButtonDown += (_, _) => FocusChatInput();
        _chatInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SendTyped();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Keyboard.ClearFocus();
                if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, false);
            }
        };

        var send = _sendButton = new Button { Style = (Style)FindResource("CircleButton"), Width = 30, Height = 30, FontSize = 12, Content = G(0xE74A), FontFamily = (FontFamily)FindResource("IconFont"), Margin = new Thickness(0, 0, 5, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        send.Click += (_, _) => SendTyped();
        send.Opacity = 0.35;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(_chatInput);
        grid.Children.Add(_chatPlaceholder);
        Grid.SetColumn(send, 1);
        grid.Children.Add(send);

        return new Border
        {
            Height = 40,
            CornerRadius = new CornerRadius(20),
            Background = new SolidColorBrush(Color.FromArgb(0x1F, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 8, 0, 0),
            Child = grid
        };
    }

    private void ApplyChatTexts()
    {
        if (_chatTitle == null) return;
        _chatTitle.Text = Loc.T("chat.title");
        if (!_chatSubFlashing) _chatSub.Text = Loc.T("chat.sub");
        UpdatePlaceholder();
        foreach (var (key, label) in _chipLabels) label.Text = Loc.T("chat.a." + key);
        foreach (var b in new[] { _copyButton, _replaceButton, _settingsButton, _retryButton })
            if (b.Tag is TextBlock tb && tb.Tag is string k) tb.Text = Loc.T(k);
        // icon-only buttons: a tip for the mouse, a name for screen readers
        foreach (var (b, key) in new[] { (_ctxClear, "chat.clearctx"),(_newChatButton, "chat.new"), (_sendButton, "chat.send") })
        {
            b.ToolTip = Loc.T(key);
            System.Windows.Automation.AutomationProperties.SetName(b, Loc.T(key));
        }
        UpdateContextCard();
    }

    /// <summary>"Pergunte ao Notchy…" to start, "Pergunte mais…" under an answer.</summary>
    private void UpdatePlaceholder() =>
        _chatPlaceholder.Text = Loc.T(_chatView == ChatView.Answer && _hasConversation ? "chat.placeholder.more" : "chat.placeholder");

    // =====================================================================================
    // view state
    // =====================================================================================

    private void UpdateChatView(bool animate)
    {
        var show = _chatView == ChatView.Answer ? (UIElement)_answerView : _idleView;
        var hide = _chatView == ChatView.Answer ? (UIElement)_idleView : _answerView;
        hide.Visibility = Visibility.Collapsed;
        show.Visibility = Visibility.Visible;
        ChatTab.Height = TabHeight(Tab.Chat) - 76;
        UpdatePlaceholder();
        if (animate) SlideIn((FrameworkElement)show);
        if (animate && _chatView == ChatView.Answer && HasContext)
        {
            // the card rises from where it sat on the start screen (under the big eyes) to the top
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var d = TimeSpan.FromMilliseconds(Dur(420));
            _ansCardMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(36, 0, d) { EasingFunction = ease });
        }
        if (_state == IslandState.Expanded && _tab == Tab.Chat)
            AnimateIslandSize(TargetSize(IslandState.Expanded), bigMove: false);
    }

    private void SetChatView(ChatView view)
    {
        if (_chatView == view)
        {
            UpdateChatView(animate: false);
            return;
        }
        _chatView = view;
        UpdateChatView(animate: true);
    }

    private bool _chatSubFlashing;

    private async void FlashSub(string text)
    {
        _chatSubFlashing = true;
        _chatSub.Text = text;
        _chatSub.Foreground = new SolidColorBrush(ChatColor);
        SlideIn(_chatSub);
        await Task.Delay(2600);
        _chatSubFlashing = false;
        _chatSub.Text = Loc.T("chat.sub");
        _chatSub.Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255));
    }

    private async void FlashLabel(string text)
    {
        string old = _answerLabel.Text;
        _answerLabel.Text = text;
        _answerLabel.Foreground = new SolidColorBrush(ChatColor);
        await Task.Delay(1600);
        _answerLabel.Text = old;
        _answerLabel.Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255));
    }

    private static void AnimateScale(ScaleTransform s, double to)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(220)) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    // =====================================================================================
    // context
    // =====================================================================================

    private void SetContext(CapturedText text)
    {
        _ctxJustDropped = false;
        _ctxText = text;
        _ctxImage = null;
        _ctxChangedSinceAnswer = true;
        UpdateContextCard();
        SetChatView(ChatView.Idle);
    }

    private void SetContextImage(string file)
    {
        _ctxJustDropped = false;
        _ctxImage = file;
        _ctxText = null;
        _ctxChangedSinceAnswer = true;
        UpdateContextCard();
        SetChatView(ChatView.Idle);
    }

    private void ClearContext()
    {
        _ctxText = null;
        _ctxImage = null;
        UpdateContextCard();
        UpdateAnswerHeader();
        UpdateChatView(animate: false);
    }

    /// <summary>
    /// The answer's header: the card shows what Notchy is looking at (or, with nothing, your question), and the line
    /// under it the action used, or your question when the card shows the context.
    /// </summary>
    private void UpdateAnswerHeader()
    {
        if (_ansCard == null) return;
        bool ask = _lastAction == "ask";
        _ansText.Inlines.Clear();
        if (_ctxImage != null)
        {
            _ansIcon.Visibility = Visibility.Collapsed;
            _ansThumb.Visibility = Visibility.Visible;
            _ansThumb.Background = _ctxThumb.Background;
            _ansText.Inlines.Add(new Run(Loc.T("chat.ctx.image")));
        }
        else
        {
            _ansThumb.Visibility = Visibility.Collapsed;
            _ansIcon.Visibility = Visibility.Visible;
            _ansIcon.Text = G(_ctxText == null ? 0xE8BD : _ctxText.FromSelection ? 0xE8E9 : 0xE8A5);
            if (_ctxText != null && !string.IsNullOrWhiteSpace(_ctxText.App))
                _ansText.Inlines.Add(new Run(_ctxText.App + " · ") { Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)) });
            string body = _ctxText != null ? Regex.Replace(_ctxText.Text.Length > 300 ? _ctxText.Text[..300] : _ctxText.Text, @"\s+", " ") : _lastQuestion;
            if (body.Length > 0 && char.IsHighSurrogate(body[^1])) body = body[..^1];
            AddEmojiText(_ansText.Inlines, body, _ansText.FontSize, words => new Run(words));
        }
        string label = _lastAction.Length == 0 ? "" : !ask ? Loc.T("chat.a." + _lastAction) : HasContext ? _lastQuestion : "";
        _answerLabel.Text = label;
        _answerLabel.Visibility = label.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateContextCard()
    {
        if (_ctxCard == null) return;
        bool has = HasContext;
        _ctxCard.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        // (3.0: the card takes the title's place, so the page stays the empty Chat's height)
        _chatTitle.Visibility = _chatSub.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        // the card is a bit taller than the title it replaces: the eyes' room and the gap above the card shrink, so both rows
        // of actions still sit above the question box (they were cut by it)
        _bigEyes.Height = has ? 30 : 42;
        _ctxCard.Margin = new Thickness(0, has ? 2 : 9, 0, 0);
        if (!has) return;

        if (_ctxImage != null)
        {
            _ctxIcon.Visibility = Visibility.Collapsed;
            _ctxThumb.Visibility = Visibility.Visible;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 240;
                bmp.UriSource = new Uri(_ctxImage);
                bmp.EndInit();
                _ctxThumb.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
            }
            catch
            {
                _ctxThumb.Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255));
            }
            _ctxLabel.Text = Loc.T("chat.ctx.image");
            SetEmojiText(_ctxPreview, Loc.T("chat.ctx.imagehint"));
        }
        else if (_ctxText != null)
        {
            _ctxThumb.Visibility = Visibility.Collapsed;
            _ctxIcon.Visibility = Visibility.Visible;
            _ctxIcon.Text = G(_ctxText.FromSelection ? 0xE8E9 : 0xE8A5);
            string from = string.IsNullOrWhiteSpace(_ctxText.App) ? "" : " · " + _ctxText.App;
            _ctxLabel.Text = (_ctxText.FromSelection ? Loc.T("chat.ctx.selection") : Loc.T("chat.ctx.text")) + from;
            // (one line, cut with "…": only its start can show; its emojis in colour)
            string preview = Regex.Replace(_ctxText.Text.Length > 400 ? _ctxText.Text[..400] : _ctxText.Text, @"\s+", " ");
            SetEmojiText(_ctxPreview, preview.Length > 0 && char.IsHighSurrogate(preview[^1]) ? preview[..^1] : preview);
        }
        SlideIn(_ctxCard);
    }

    /// <summary>The last window you were using before touching the island (the one with your selection).</summary>
    private IntPtr _lastForeign;

    private void RememberForeground()
    {
        var fg = ScreenContext.ForegroundWindow();
        if (fg != IntPtr.Zero && fg != _hwnd) _lastForeign = ScreenContext.RootWindowAtWindow(fg);
    }

    /// <summary>
    /// No context yet? Use the text you have selected in the app you were using (UI Automation, then a
    /// careful Ctrl+C), and only then what's on the clipboard.
    /// </summary>
    private Task<CapturedText?>? _pendingSelection;

    /// <summary>Starts reading the selection of the app you were using (UI Automation, then a careful Ctrl+C).</summary>
    private void BeginSelectionCapture(string action)
    {
        var fg = ScreenContext.ForegroundWindow();
        if (fg != IntPtr.Zero && fg != _hwnd) _lastForeign = ScreenContext.RootWindowAtWindow(fg);
        bool typing = _chatInput.IsKeyboardFocused;
        if (!typing && _hwnd != IntPtr.Zero && !Native.IsNoActivate(_hwnd)) Native.SetActivatable(_hwnd, false);
        ChatLog($"[{action}] mouse-down: foreground={(fg == _hwnd ? "NOTCHY" : ScreenContext.AppName(fg))} source={ScreenContext.AppName(_lastForeign)} " +
                $"noActivate={(_hwnd != IntPtr.Zero && Native.IsNoActivate(_hwnd))} typing={typing} ctxImage={_ctxImage != null}");
        if (_ctxImage != null || _lastForeign == IntPtr.Zero)
        {
            _pendingSelection = null;
            return;
        }
        _pendingSelection = CaptureSelectionAsync(_lastForeign, allowCopy: CopyMayHelp);
    }

    /// <summary>
    /// Ctrl+C waits up to ~0.8 s for an answer that never comes when nothing is selected. Not worth it when the text
    /// is already in hand: a text box the eyes read, or what the eyes were just dropped on (the selection check that
    /// asks the app directly still runs).
    /// </summary>
    private bool CopyMayHelp => !(_ctxText is { Editable: true } c && c.Window == _lastForeign) && !_ctxJustDropped;

    private bool _ctxJustDropped;

    private async Task<CapturedText?> CaptureSelectionAsync(IntPtr window, bool allowCopy = true)
    {
        var viaUia = await ScreenContext.FocusedSelectionAsync(window);
        ChatLog($"   uia selection: {(viaUia == null ? "none" : $"\"{Short(viaUia.Text)}\"")}");
        if (viaUia != null) return viaUia;
        if (!allowCopy)
        {
            ChatLog($"   ctrl+c skipped ({(_ctxJustDropped ? "eyes just dropped" : "editable box already captured")})");
            return null;
        }
        var viaCopy = await ScreenContext.SelectionViaCopyAsync(window);
        ChatLog($"   ctrl+c selection: {(viaCopy == null ? (ScreenContext.IsTerminal(window) ? "skipped (terminal)" : "none") : $"\"{Short(viaCopy.Text)}\"")}");
        return viaCopy;
    }

    private static string Short(string s) => s.Length > 60 ? s[..60] + "…" : s.Replace("\n", " ");

#if DEBUG
    private static readonly string ChatLogFile = System.IO.Path.Combine(AppSettings.Folder, "chat-debug.log");
#endif

    /// <summary>Small rolling log of how Notchy Chat found its text (to diagnose app-specific problems).</summary>
    [System.Diagnostics.Conditional("DEBUG")]
    private static void ChatLog(string line)
    {
#if DEBUG
        try
        {
            System.IO.Directory.CreateDirectory(AppSettings.Folder);
            var fi = new System.IO.FileInfo(ChatLogFile);
            if (fi.Exists && fi.Length > 200_000) fi.Delete();
            System.IO.File.AppendAllText(ChatLogFile, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch
        {
            // ignore
        }
#endif
    }

    private async Task<bool> EnsureContextForActionAsync()
    {
        // What you have selected right now wins over an older capture (except a screen snip).
        // A selection we already captured from the app is kept if nothing newer is found.
        var pending = _pendingSelection;
        _pendingSelection = null;
        if (pending == null && _ctxImage == null && _lastForeign != IntPtr.Zero)
            pending = CaptureSelectionAsync(_lastForeign, allowCopy: CopyMayHelp);
        if (pending != null)
        {
            var fresh = await pending;
            if (fresh != null)
            {
                if (_ctxText == null || !_ctxText.FromSelection || _ctxText.Text != fresh.Text || _ctxText.Window != fresh.Window)
                    SetContext(fresh);
                ChatLog($"   using fresh selection from {fresh.App}");
                return true;
            }
            if (_ctxText is { FromSelection: true } || _ctxText is { Editable: true })
            {
                ChatLog($"   keeping earlier {(_ctxText.FromSelection ? "selection" : "text box")} from {_ctxText.App}");
                return true;
            }
        }
        ChatLog($"   no selection; existing context={(HasContext ? (_ctxImage != null ? "image" : $"text from {_ctxText?.App}, fromSelection={_ctxText?.FromSelection}") : "none")}");
        if (HasContext) return true;
        if (_lastForeign != IntPtr.Zero)
        {
            var sel = await ScreenContext.FocusedSelectionAsync(_lastForeign)
                      ?? await ScreenContext.SelectionViaCopyAsync(_lastForeign);
            if (sel != null)
            {
                SetContext(sel);
                return true;
            }
        }
        try
        {
            if (Clipboard.ContainsText())
            {
                string t = Clipboard.GetText().Trim();
                if (t.Length > 1)
                {
                    SetContext(new CapturedText(t.Length > 8000 ? t[..8000] : t, Loc.T("chat.ctx.clipboard"), IntPtr.Zero, false));
                    return true;
                }
            }
        }
        catch
        {
            // clipboard busy
        }
        FlashSub(Loc.T("chat.needctx"));
        return false;
    }

    // =====================================================================================
    // drag the eyes onto something
    // =====================================================================================

    private void EyesDragStart(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _draggingEyes = true;
        _bigEyes.CaptureMouse();
        FaceReact(Mood.Wide, 1.2);
        AnimateScale(_bigEyesScale, 0.8);
        ShowGhost();
        SoundService.Play(Sfx.Toggle);
        _peekAsked = null;
        EyesPassThrough(true);
        _peekTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(110), DispatcherPriority.Normal, (_, _) => PeekUnderEyes(), Dispatcher);
        _peekTimer.Start();
    }

    private void EyesDragMove(object sender, MouseEventArgs e)
    {
        if (_draggingEyes) MoveGhost();
    }

    // ---- the highlighter: what the eyes would read, marked while you drag them
    private TextMarker? _marker;
    private DispatcherTimer? _peekTimer;
    private bool _peeking;
    private (int x, int y, bool ocr)? _peekAsked;
    private (int x, int y) _peekAt;
    private DateTime _peekMovedAt;

    /// <summary>
    /// Asks what is under the eyes (one question at a time; asking also wakes Chromium/Firefox's text up for the
    /// drop). The screen-image reading is slower, so it waits until the eyes rest for a moment.
    /// </summary>
    private async void PeekUnderEyes()
    {
        if (!_draggingEyes)
        {
            _peekTimer?.Stop();
            return;
        }
        Native.GetCursorPos(out var p);
        if (Math.Abs(p.X - _peekAt.x) > 3 || Math.Abs(p.Y - _peekAt.y) > 3)
        {
            _peekAt = (p.X, p.Y);
            _peekMovedAt = DateTime.UtcNow;
        }
        if (CursorOverIsland())
        {
            _peekAsked = null;
            _marker?.Mark(Array.Empty<Rect>(), S.SpeedFactor);
            return;
        }
        bool ocr = DateTime.UtcNow - _peekMovedAt > TimeSpan.FromMilliseconds(300);
        var ask = (_peekAt.x, _peekAt.y, ocr);
        if (_peeking || _peekAsked == ask || (_peekAsked is { } last && last.x == ask.x && last.y == ask.y && last.ocr)) return;
        _peeking = true;
        _peekAsked = ask;
        CapturedText? seen = null;
        try { seen = await ScreenContext.TextAtAsync(ask.x, ask.y, preview: true, ocr: ocr); }
        catch (Exception ex) { App.Log(ex); }
        _peeking = false;
        if (!_draggingEyes) return;
        _marker ??= new TextMarker();
        _marker.Mark(seen?.Lines ?? Array.Empty<Rect>(), S.SpeedFactor);
    }

    private bool _eyesPassThrough;

    /// <summary>
    /// While the eyes are dragged, the island's window lets points through: it is bigger than the island (shadow,
    /// glow), and text right next to the island was "the Notchy" for Windows, so nothing was marked or read there.
    /// </summary>
    private void EyesPassThrough(bool on)
    {
        if (_hwnd == IntPtr.Zero) return;
        if (on) _eyesPassThrough |= Native.SetClickThrough(_hwnd, true);
        else if (_eyesPassThrough)
        {
            _eyesPassThrough = false;
            Native.SetClickThrough(_hwnd, false);
        }
    }

    private void StopPeeking()
    {
        _peekTimer?.Stop();
        _marker?.Clear();
    }

    private async void EyesDragEnd(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingEyes) return;
        _draggingEyes = false;
        _bigEyes.ReleaseMouseCapture();
        StopPeeking();
        HideGhost();
        AnimateScale(_bigEyesScale, 1);

        Native.GetCursorPos(out var p);
        if (CursorOverIsland()) // dropped back on the island
        {
            EyesPassThrough(false);
            return;
        }
        await CaptureAtAsync(p.X, p.Y);
    }

    private void EndDragCancelled()
    {
        _draggingEyes = false;
        StopPeeking();
        EyesPassThrough(false);
        HideGhost();
        AnimateScale(_bigEyesScale, 1);
    }

    private void ShowGhost()
    {
        if (_ghost == null)
        {
            var eyes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 2; i++)
                eyes.Children.Add(new Ellipse { Width = 13, Height = 9, Margin = new Thickness(3, 0, 3, 0), Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xA5, 0x3D)) });
            eyes.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 10, Opacity = 0.9, Color = Color.FromRgb(0xFF, 0x96, 0x2E) };
            _ghost = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                Width = 64,
                Height = 34,
                Content = new Border
                {
                    CornerRadius = new CornerRadius(17),
                    Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x0C, 0x0C, 0x0E)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, ChatColor.R, ChatColor.G, ChatColor.B)),
                    BorderThickness = new Thickness(1),
                    Child = eyes
                }
            };
            _ghost.SourceInitialized += (_, _) =>
            {
                var h = new System.Windows.Interop.WindowInteropHelper(_ghost).Handle;
                Native.MakeClickThrough(h);
                SetWindowDisplayAffinity(h, 0x11); // the screen-image reading looks right under it
            };
        }
        MoveGhost();
        _ghost.Show();
    }

    private void MoveGhost()
    {
        if (_ghost == null) return;
        Native.GetCursorPos(out var p);
        var dpi = VisualTreeHelper.GetDpi(this);
        _ghost.Left = p.X / dpi.DpiScaleX - _ghost.Width / 2;
        _ghost.Top = p.Y / dpi.DpiScaleY - _ghost.Height - 6;
    }

    private void HideGhost() => _ghost?.Hide();

    /// <summary>Text under the point if there is any; otherwise let the user circle what they want.</summary>
    private async Task CaptureAtAsync(int x, int y)
    {
        _chatSubFlashing = true;
        _chatSub.Text = Loc.T("chat.reading");
        IntPtr dropWindow = ScreenContext.RootWindowAt(x, y);
        CapturedText? text;
        try { text = await ScreenContext.TextAtAsync(x, y); }
        finally { EyesPassThrough(false); } // read: the island takes clicks again

        // Apps like Discord / WhatsApp don't report their selection to UI Automation. If you dropped the eyes
        // on the app you were using, copy its selection (carefully) and prefer it when it belongs to that spot.
        if ((text == null || !(text.FromSelection || text.Editable)) && dropWindow != IntPtr.Zero &&
            (dropWindow == _lastForeign || dropWindow == ScreenContext.RootWindowAtWindow(ScreenContext.ForegroundWindow())))
        {
            // You selected something in the app you dropped the eyes on: that selection is what you meant.
            var copied = await ScreenContext.SelectionViaCopyAsync(dropWindow);
            if (copied != null) text = copied;
        }
        ChatLog($"[drop] on {ScreenContext.AppName(dropWindow)} (source={ScreenContext.AppName(_lastForeign)}): " +
                $"{(text == null ? "no text" : $"\"{Short(text.Text)}\" fromSelection={text.FromSelection} editable={text.Editable} ocr={text.Ocr}")}");
        _chatSubFlashing = false;
        _chatSub.Text = Loc.T("chat.sub");
        if (text != null)
        {
            SoundService.Play(Sfx.Expand);
            SetContext(text);
            _ctxJustDropped = true;
            // don't take the keyboard focus: the app keeps its selection, so Replace can paste over it
            OpenChatForTyping(focusInput: false);
            return;
        }
        await LensCaptureAsync();
    }

    private async Task LensCaptureAsync()
    {
        _clickOpened = false;
        _hoverActive = false;
        UpdateState();
        await Task.Delay(Math.Max(120, (int)Dur(260))); // let the island get out of the way
        string? file = await LensWindow.SelectAsync(ClaudeRunner.WorkDir);
        if (file == null) return;
        SoundService.Play(Sfx.Expand);
        SetContextImage(file);
        OpenChatForTyping();
    }

    /// <summary>Opens the island on the chat tab, ready to type or pick an action.</summary>
    private void OpenChatForTyping(bool focusInput = true)
    {
        _userTab = Tab.Chat;
        if (_tab != Tab.Chat) SelectTab(Tab.Chat, animate: _state == IslandState.Expanded);
        // The mouse is somewhere else on the screen right now: stay open until you come back to the island.
        _chatPinned = true;
        _clickOpened = true;
        _hoverRequested = false;
        UpdateState();
        if (focusInput) FocusChatInput();
    }

    /// <summary>Another window came to the front (typing in the chat is over, an app opened from the island...).</summary>
    private void OnIslandDeactivated()
    {
        // typing is over: go back to never stealing focus
        if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, false);
        // (just sent to an app from the island: it stays closed, even with the mouse still where it was)
        _clickOpened = DateTime.UtcNow >= _ignoreHoverUntil && CursorOverIsland();
        _hoverRequested = _clickOpened;
        _hoverTimer.Stop();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(300);
        _hoverTimer.Start();
    }

    /// <summary>Open after a capture (eyes / screen snip) until the mouse comes back to the island.</summary>
    private bool _chatPinned;

    private bool _replacingText, _mouseWasDown;

    /// <summary>
    /// Every frame: a click outside Notchy (another app, the desktop) lets the open island go, whatever was keeping it
    /// open (the chat's box holding the keys, open after a capture, opened by a click...).
    /// </summary>
    private void CheckClickOutside()
    {
        bool down = Native.IsKeyDown(0x01) || Native.IsKeyDown(0x02);
        bool pressed = down && !_mouseWasDown;
        _mouseWasDown = down;
        if (!pressed || _state != IslandState.Expanded || _replacingText || _draggingEyes || _placeDragging || _capturing || _lassoing) return;
        Native.GetCursorPos(out var p);
        var under = ScreenContext.RootWindowAt(p.X, p.Y);
        if (under != IntPtr.Zero && Native.ProcessOf(under) == Environment.ProcessId) return; // (Notchy's own: the island, its menus, a capture)
        if (CursorOverIsland()) return;
        if (_chatInput.IsKeyboardFocused || FocusTaskBox.IsKeyboardFocused) Keyboard.ClearFocus();
        if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, false);
        _chatPinned = _clickOpened = _hoverActive = _hoverRequested = _holdOpenAfterPill = false;
        UpdateState();
    }

    /// <summary>Called when the mouse enters the island: from now on it opens/closes with the mouse again.</summary>
    private void UnpinChat() => _chatPinned = false;

    /// <summary>After Copy / Replace: a moment to see it worked, then the chat's start screen for the next one.</summary>
    private async Task BackToChatHomeAsync()
    {
        await Task.Delay(1100);
        _runner?.Cancel();
        _hasConversation = false;
        _answer = "";
        _ctxText = null;
        _ctxImage = null;
        UpdateContextCard();
        SetChatView(ChatView.Idle);
    }

    private void FocusChatInput()
    {
        if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, true);
        Activate();
        _chatInput.Focus();
        Keyboard.Focus(_chatInput);
    }

    // =====================================================================================
    // asking Claude
    // =====================================================================================

    private void SendTyped()
    {
        string q = _chatInput.Text.Trim();
        if (q.Length == 0) return;
        _chatInput.Clear();
        RunChatAction("ask", q);
    }

    private string TranslateTarget => S.ChatTranslateTo switch
    {
        "en" => "English",
        "es" => "español",
        _ => "português do Brasil"
    };

    // (today's date too: without it the model answers from what it learned, as if that were now)
    private static string TodayNote => Loc.F("chat.p.today", DateTime.Now.ToString("D", Loc.Culture));
    private string SystemPrompt => Loc.F("chat.system", S.Language == "en" ? "English" : "português do Brasil", DateTime.Now.ToString("D", Loc.Culture));
    private string FreeSystemPrompt => Loc.F("chat.system.free", S.Language == "en" ? "English" : "português do Brasil", DateTime.Now.ToString("D", Loc.Culture));

    private async void RunChatAction(string action, string question)
    {
        if (_runner == null) return;
        string typed = _chatInput.Text.Trim();
        if (action != "ask" && typed.Length > 0)
        {
            // text typed in the box: the button acts on it (Corrigir fixes what you wrote), like a selection would
            _chatInput.Clear();
            SetContext(new CapturedText(typed, "", IntPtr.Zero, false));
        }
        else if (action != "ask" && !await EnsureContextForActionAsync()) return;
        _ctxJustDropped = false; // (used once: a later button looks for a newer selection again)

        string instruction = action switch
        {
            "explain" => Loc.T("chat.p.explain"),
            "spelling" => Loc.T("chat.p.spelling"),
            "translate" => Loc.F("chat.p.translate", TranslateTarget),
            "summarize" => Loc.T("chat.p.summarize"),
            _ => question
        };

        var prompt = new System.Text.StringBuilder();
        bool includeContext = HasContext && (action != "ask" || _ctxChangedSinceAnswer || !_hasConversation);
        if (includeContext && _ctxImage != null)
        {
            // Image: open it first, then apply the action to what is IN the image
            // (otherwise "translate the content below" translates the instruction itself).
            string task = action switch
            {
                "explain" => Loc.T("chat.pi.explain"),
                "spelling" => Loc.T("chat.pi.spelling"),
                "translate" => Loc.F("chat.pi.translate", TranslateTarget),
                "summarize" => Loc.T("chat.pi.summarize"),
                _ => Loc.F("chat.pi.ask", question)
            };
            prompt.Append(S.ChatUseGemini ? Loc.T("chat.pi.attached") : Loc.F("chat.pi.open", System.IO.Path.GetFileName(_ctxImage))).Append("\n\n").Append(task);
        }
        else
        {
            // a question also carries today's date (light models heed it there more than in the system prompt)
            if (action == "ask") prompt.Append(TodayNote).Append(' ');
            prompt.Append(instruction);
        }
        if (includeContext && _ctxImage == null)
        {
            if (_ctxText != null)
            {
                string from = string.IsNullOrWhiteSpace(_ctxText.App) ? "" : $" ({_ctxText.App})";
                prompt.Append("\n\n").Append(Loc.T("chat.p.content")).Append(from).Append(":\n<<<\n").Append(_ctxText.Text).Append("\n>>>");
            }
        }

        bool followUp = action == "ask" && _hasConversation && !includeContext;
        _ctxChangedSinceAnswer = false;
        _lastAction = action;
        _lastQuestion = question;

        UpdateAnswerHeader();
        _answer = "";
        _answerText.Inlines.Clear();
        _errorPanel.Visibility = Visibility.Collapsed;
        SetThinking(true);
        foreach (var b in new[] { _copyButton, _replaceButton, _settingsButton, _retryButton }) b.Visibility = Visibility.Collapsed;
        SetChatView(ChatView.Answer);

        if (_runner is GeminiRunner gemini) gemini.Quick = action is "spelling" or "translate";
        _runner.Run(prompt.ToString(), S.ChatUseGemini ? FreeSystemPrompt : SystemPrompt, followUp, includeContext ? _ctxImage : null);
    }

    private void OnChatFinished(string text, bool isError)
    {
        if (!isError) NavDone(Tab.Chat);
        _answer = isError ? "" : text;
        SetThinking(false);
        FaceReact(isError ? Mood.Sad : Mood.Happy, isError ? 2.5 : 1.4);
        if (isError)
            ShowChatError(text);
        else if (_lastAction == "spelling" && _ctxText != null)
            RenderCorrection(_ctxText.Text, text);
        else
            RenderAnswer(text, streaming: false);
        _hasConversation = !isError;
        UpdatePlaceholder();
        FadeVisible(_copyButton, !isError);
        FadeVisible(_retryButton, isError);
        FadeVisible(_settingsButton, isError && IsSettingsError(text));
        // spelling and translation answer with just the new text, so it can go back where it came from
        // (nothing fixed: nothing to put back)
        FadeVisible(_replaceButton, !isError && (_lastAction == "translate" || _lastAction == "spelling" && _lastCorrections > 0) && _ctxText != null && _ctxImage == null &&
                                    (_ctxText.FromSelection || _ctxText.Editable) && _ctxText.Window != IntPtr.Zero);
        if (_lastAction is "spelling" or "translate")
            ChatLog($"   finished: error={isError} replace={_replaceButton.Visibility} (fromSelection={_ctxText?.FromSelection}, editable={_ctxText?.Editable}, sourceWindow={(_ctxText?.Window ?? IntPtr.Zero) != IntPtr.Zero})");

        if (_state != IslandState.Expanded || _tab != Tab.Chat)
        {
            SoundService.Play(Sfx.Done);
            ShowTransient(CompactMode.ClaudeDone, Loc.T("chat.ready"), "", 4);
        }
    }

    /// <summary>The first sentence says what went wrong; the rest, smaller, what to do.</summary>
    private void ShowChatError(string text)
    {
        _answerText.Inlines.Clear();
        int cut = text.IndexOf(". ", StringComparison.Ordinal);
        _errTitle.Text = cut < 0 ? text : text[..(cut + 1)];
        _errSub.Text = cut < 0 ? "" : text[(cut + 2)..];
        _errSub.Visibility = cut < 0 ? Visibility.Collapsed : Visibility.Visible;
        _errorPanel.Visibility = Visibility.Visible;
        // your question goes back in the box, so it isn't lost
        if (_lastAction == "ask" && _chatInput.Text.Length == 0) _chatInput.Text = _lastQuestion;
    }

    /// <summary>Errors fixed in Settings > Notchy Chat (Claude Code missing or logged out, the Gemini key).</summary>
    private static bool IsSettingsError(string text) =>
        new[] { "chat.err.noclaude", "chat.err.login", "chat.err.start", "chat.err.gnokey", "chat.err.gkey" }
            .Any(k => text.StartsWith(Loc.T(k), StringComparison.Ordinal));

    private void RetryChat()
    {
        if (_lastAction == "ask")
        {
            _chatInput.Clear();
            RunChatAction("ask", _lastQuestion);
        }
        else if (_lastAction.Length > 0) RunChatAction(_lastAction, "");
    }

    private void NewChat()
    {
        _runner?.Cancel();
        SetThinking(false);
        _hasConversation = false;
        _answer = "";
        ClearContext();
        SetChatView(ChatView.Idle);
    }

#if DEBUG
    /// <summary>Debug (--replacetest dir): spelling on the foreground app's selection, then Replace.</summary>
    public async Task ReplaceSelfTestAsync(string dir)
    {
        System.IO.Directory.CreateDirectory(dir);
        var log = new System.Text.StringBuilder();
        await Task.Delay(1500);
        _lastForeign = ScreenContext.RootWindowAtWindow(ScreenContext.ForegroundWindow());
        log.AppendLine($"source={ScreenContext.AppName(_lastForeign)}");
        _forcedState = IslandState.Expanded;
        UpdateState();
        SelectTab(Tab.Chat, false);
        if (Environment.GetEnvironmentVariable("NOTCHY_DRAGXY") is string xy && xy.Contains(','))
        {
            // same as dropping the eyes at that point
            var parts = xy.Split(',');
            await CaptureAtAsync(int.Parse(parts[0]), int.Parse(parts[1]));
            log.AppendLine($"afterDrop ctx={_ctxText?.Text} fromSel={_ctxText?.FromSelection} fgIsSource={ScreenContext.RootWindowAtWindow(ScreenContext.ForegroundWindow()) == _lastForeign}");
        }
        RunChatAction("spelling", "");
        await Task.Delay(1200);
        for (int i = 0; i < 80 && _runner!.Busy; i++) await Task.Delay(500);
        log.AppendLine($"ctx={_ctxText?.Text} fromSel={_ctxText?.FromSelection} app={_ctxText?.App}");
        log.AppendLine($"answer={_answer}");
        log.AppendLine($"label={_answerLabel.Text}");
        log.AppendLine($"replaceVisible={_replaceButton.Visibility}");
        await Task.Delay(600);
        var root = (FrameworkElement)Content;
        var rtb = new RenderTargetBitmap((int)root.ActualWidth * 2, (int)root.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x30, 0x24, 0x48)), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        rtb.Render(dv);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = System.IO.File.Create(System.IO.Path.Combine(dir, "replace_answer.png"))) enc.Save(fs);
        if (_replaceButton.Visibility == Visibility.Visible && _ctxText != null)
        {
            await ScreenContext.ReplaceSelectionAsync(_ctxText, _answer);
            log.AppendLine("replaced");
        }
        await Task.Delay(800);
        System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "replace_log.txt"), log.ToString());
        Application.Current.Shutdown();
    }
#endif

    // =====================================================================================
    // spelling: corrected text with the changed words underlined (like the Samsung keyboard)
    // =====================================================================================

    private static readonly Color ChangeColor = Color.FromRgb(0x4D, 0x9F, 0xFF);

    private void RenderCorrection(string original, string corrected)
    {
        _answerText.Inlines.Clear();
        _answerText.Foreground = Brushes.White;

        var tokens = Regex.Matches(corrected, @"\s+|[^\s]+").Select(m => m.Value).ToList();
        var newWords = tokens.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        var oldWords = Regex.Matches(original, @"[^\s]+").Select(m => m.Value).ToList();
        var (same, oldSame, ordered) = MatchedWords(oldWords, newWords);

        var underline = new TextDecorationCollection
        {
            new TextDecoration(TextDecorationLocation.Underline, new Pen(new SolidColorBrush(ChangeColor), 2), 1.5,
                TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel)
        };

        int word = 0;
        foreach (var t in tokens)
        {
            if (string.IsNullOrWhiteSpace(t))
            {
                if (t.Contains('\n'))
                    foreach (var _ in t.Where(c => c == '\n')) _answerText.Inlines.Add(new LineBreak());
                else
                    _answerText.Inlines.Add(new Run(t));
                continue;
            }
            bool changed = !same[word++];
            // (its emojis in colour; a changed word keeps its underline)
            AddEmojiText(_answerText.Inlines, t, _answerText.FontSize, words => new Run(words) { TextDecorations = changed ? underline : null });
        }

        int changes = _lastCorrections = CountCorrections(oldSame, same, ordered);
        _answerLabel.Text = changes == 0
            ? Loc.T("chat.nochanges")
            : Loc.F(changes == 1 ? "chat.changes1" : "chat.changes", changes) + (_ctxText?.App is { Length: > 0 } app ? " · " + app : "");
    }

    private int _lastCorrections;

    /// <summary>
    /// One correction per changed stretch of the original ("oque" → "o que" is one, "eu nao" → "Eu não" two);
    /// a stretch that only adds words counts each added word.
    /// </summary>
    private static int CountCorrections(bool[] oldSame, bool[] newSame, bool ordered)
    {
        if (!ordered) return newSame.Count(m => !m);
        int i = 0, j = 0, count = 0;
        while (true)
        {
            int oldGap = 0, newGap = 0;
            while (i < oldSame.Length && !oldSame[i]) { i++; oldGap++; }
            while (j < newSame.Length && !newSame[j]) { j++; newGap++; }
            count += oldGap > 0 ? oldGap : newGap;
            if (i >= oldSame.Length || j >= newSame.Length) return count;
            i++;
            j++;
        }
    }

#if DEBUG
    private static int CorrectionsOf(string original, string corrected)
    {
        var a = Regex.Matches(original, @"[^\s]+").Select(m => m.Value).ToList();
        var b = Regex.Matches(corrected, @"[^\s]+").Select(m => m.Value).ToList();
        var (inB, inA, ordered) = MatchedWords(a, b);
        return CountCorrections(inA, inB, ordered);
    }

    static MainWindow()
    {
        System.Diagnostics.Debug.Assert(CorrectionsOf("eu nao sei oque fazer amanha, voce pode me ajuda?", "Eu não sei o que fazer amanhã, você pode me ajudar?") == 6);
        System.Diagnostics.Debug.Assert(CorrectionsOf("oi tudo bem", "oi tudo bem") == 0);
        System.Diagnostics.Debug.Assert(CorrectionsOf("eu vou casa", "eu vou para casa") == 1);
        System.Diagnostics.Debug.Assert(CorrectionsOf("teste", "") == 1);
    }
#endif

    /// <summary>
    /// For each new word (and each old one): true if it is part of the longest common word sequence. Not ordered: the
    /// texts were too long for that, and a word only counts as kept if the other text has it anywhere.
    /// </summary>
    private static (bool[] inB, bool[] inA, bool ordered) MatchedWords(List<string> a, List<string> b)
    {
        var result = new bool[b.Count];
        var inA = new bool[a.Count];
        if (a.Count == 0 || b.Count == 0) return (result, inA, true);
        if ((long)a.Count * b.Count > 4_000_000)
        {
            var set = new HashSet<string>(a);
            for (int j = 0; j < b.Count; j++) result[j] = set.Contains(b[j]);
            return (result, inA, false);
        }
        var lcs = new int[a.Count + 1, b.Count + 1];
        for (int i = a.Count - 1; i >= 0; i--)
            for (int j = b.Count - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        int x = 0, y = 0;
        while (x < a.Count && y < b.Count)
        {
            if (a[x] == b[y])
            {
                result[y] = true;
                inA[x] = true;
                x++;
                y++;
            }
            else if (lcs[x + 1, y] >= lcs[x, y + 1]) x++;
            else y++;
        }
        return (result, inA, true);
    }

    // =====================================================================================
    // tiny markdown renderer (bold, `code`, bullets, headings)
    // =====================================================================================

    private void RenderAnswer(string md, bool streaming, bool error = false)
    {
        if (md.Length > 0) SetThinking(false);
        _answerText.Inlines.Clear();
        _answerText.Foreground = error ? new SolidColorBrush(Color.FromRgb(0xFF, 0x9A, 0x8A)) : Brushes.White;
        var mono = new FontFamily("Cascadia Mono, Consolas");
        var lines = md.Replace("\r", "").Split('\n');
        bool inCode = false;
        for (int li = 0; li < lines.Length; li++)
        {
            string line = lines[li];
            if (line.TrimStart().StartsWith("```"))
            {
                inCode = !inCode;
                continue;
            }
            if (li > 0) _answerText.Inlines.Add(new LineBreak());
            if (inCode)
            {
                _answerText.Inlines.Add(new Run(line) { FontFamily = mono, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0xC6, 0x9A)) });
                continue;
            }

            string trimmed = line.TrimStart();
            bool heading = trimmed.StartsWith("#");
            if (heading) trimmed = trimmed.TrimStart('#').TrimStart();
            if (trimmed.StartsWith("- ") || trimmed.StartsWith("* "))
            {
                _answerText.Inlines.Add(new Run("  •  ") { Foreground = new SolidColorBrush(ChatColor) });
                trimmed = trimmed[2..];
            }

            foreach (Match m in Regex.Matches(trimmed, @"(\*\*[^*]+\*\*|`[^`]+`|[^*`]+|[*`])"))
            {
                string v = m.Value;
                if (v.StartsWith("**") && v.EndsWith("**") && v.Length > 4)
                    AddEmojiText(_answerText.Inlines, v[2..^2], _answerText.FontSize, words => new Run(words) { FontWeight = FontWeights.Bold });
                else if (v.StartsWith("`") && v.EndsWith("`") && v.Length > 2)
                    _answerText.Inlines.Add(new Run(v[1..^1]) { FontFamily = mono, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0xC6, 0x9A)) });
                else
                    AddEmojiText(_answerText.Inlines, v, _answerText.FontSize, words => new Run(words) { FontWeight = heading ? FontWeights.Bold : FontWeights.Normal }); // (emojis in colour)
            }
        }
        if (streaming) _answerScroll.ScrollToEnd();
    }
}
