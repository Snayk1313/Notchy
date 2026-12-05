using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Notchy;

/// <summary>
/// 3.0: what each home card does besides opening its tab — buttons always there, more with the mouse over it, the wheel
/// adjusting something, and what the moment calls for (a timer running, a download, Claude asking). Clicking the card
/// anywhere else still opens its tab.
/// </summary>
public partial class MainWindow
{
    private HomeCard Card(string id) => _homeCards.First(c => c.Id == id);

    // ---- small pieces

    /// <summary>A click that stays on the piece (the card under it doesn't open its tab).</summary>
    private static void Tap(FrameworkElement el, Action a)
    {
        el.Cursor = Cursors.Hand;
        el.MouseLeftButtonDown += (_, e) => e.Handled = true;
        el.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            a();
        };
    }

    private Border CardRound(string glyph, bool solid, Color? ink = null, double size = 24)
    {
        var text = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = size * 0.42, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Foreground = solid ? new SolidColorBrush(ink ?? Color.FromRgb(0x22, 0x22, 0x22)) : Brushes.White };
        return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = solid ? Brushes.White : White(0x2E), Child = text };
    }

    private static Border CardPill(string text, bool solid, Color? ink = null) => new()
    {
        CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 3), Background = solid ? Brushes.White : White(0x2E),
        Child = new TextBlock { Text = text, FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = solid ? new SolidColorBrush(ink ?? Color.FromRgb(0x22, 0x22, 0x22)) : Brushes.White }
    };

    private static void SetRoundGlyph(Border round, string glyph) { if (round.Child is TextBlock t && t.Text != glyph) t.Text = glyph; }

    /// <summary>Shown only with the mouse over the card (fading in and out).</summary>
    private static void Reveal(Button card, params UIElement[] els)
    {
        foreach (var x in els) { x.Opacity = 0; x.IsHitTestVisible = false; }
        void Show(bool on)
        {
            foreach (var x in els)
            {
                if (!on && x is FrameworkElement { Tag: "pinned" }) continue;
                x.IsHitTestVisible = on;
                x.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(160)));
            }
        }
        card.MouseEnter += (_, _) => Show(true);
        card.MouseLeave += (_, _) => Show(false);
    }

    private static void Wheel(Button card, Action<int> step) => card.PreviewMouseWheel += (_, e) =>
    {
        e.Handled = true;
        step(e.Delta > 0 ? 1 : -1);
    };

    /// <summary>A word over the whole card for a moment ("Copiado ✓").</summary>
    private void CardToast(HomeCard c, string text)
    {
        var t = new Border { Margin = new Thickness(-12, -10, -12, -10), CornerRadius = new CornerRadius(16), Background = new SolidColorBrush(Color.FromArgb(0x88, 0, 0, 0)), IsHitTestVisible = false,
            Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        Grid.SetColumnSpan(t, 3);
        Grid.SetRowSpan(t, 3);
        c.Body.Children.Add(t);
        var fade = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1100) };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.15)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.75)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        fade.Completed += (_, _) => c.Body.Children.Remove(t);
        t.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>A thin progress ring around a round button (null share: none).</summary>
    private static Path RingAround(double size) => new() { Width = size, Height = size, StrokeThickness = 2.5, Stroke = Brushes.White, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false };

    // ---- the pieces each card keeps

    private StackPanel? _musicMore;
    private bool _musicHover; // (the mouse over the Música widget: its buttons showing)
    private Border? _musicLike;
    private Grid? _musicVolume;
    private Border? _musicVolumeFill;
    private Path? _focusCardRing, _claudeCardRing;
    private Border? _focusQuietPill, _claudeOpenPill, _clockPlayRound, _clockPlus, _calAdd, _dlCancel, _dlOpen, _dlFolder, _clipChip;
    private Grid? _claudeAskPanel;
    private TextBlock? _dlIcon;
    private TextBlock? _claudeAskText, _wxMaxMin, _clipChipText, _clipChipCount;
    private Image? _clipChipThumb;
    private Border? _clockSwitchHost, _dlBar, _dlBarFill;
    private Ellipse? _calDot;
    private StackPanel? _calDots;
    private Grid? _devPanel;
    private string _devPanelKey = "";
    private int _calIndex, _clipIndex;
    private Alarm? _cardAlarm;

    private void InitCardActions()
    {
        // ---- Música: always pause; with the mouse ⏮ ♡ ⏭; the wheel: volume
        var music = Card("music");
        var musicBottom = (Grid)HomeMusicPlay.Parent;
        var musicTexts = (FrameworkElement)musicBottom.Children[0];
        _musicMore = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 31, 1) };
        var prev = CardRound("", false);
        _musicLike = CardRound("", false);
        var next = CardRound("", false);
        prev.Margin = _musicLike.Margin = next.Margin = new Thickness(0, 0, 4, 0);
        Tap(prev, () => _ = _media.PreviousAsync());
        Tap(_musicLike, () => Like_Click(LikeButton, new RoutedEventArgs()));
        Tap(next, () => _ = _media.NextAsync());
        _musicMore.Children.Add(prev);
        _musicMore.Children.Add(_musicLike);
        _musicMore.Children.Add(next);
        musicBottom.Children.Add(_musicMore);
        Reveal(music.Button, _musicMore);
        music.Button.MouseEnter += (_, _) => { _musicHover = true; MusicTextsLayout(hover: true); };
        music.Button.MouseLeave += (_, _) => { _musicHover = false; MusicTextsLayout(hover: false); };
        _musicVolumeFill = new Border { CornerRadius = new CornerRadius(2), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
        _musicVolume = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 22, 40, 0), Opacity = 0, IsHitTestVisible = false };
        _musicVolume.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = White(0x33) });
        _musicVolume.Children.Add(_musicVolumeFill);
        music.Body.Children.Add(_musicVolume);

        // ---- Foco: always start; a ring while it runs; with the mouse "Não perturbe"; the wheel: minutes (stopped)
        var focus = Card("focus");
        _focusCardRing = RingAround(34);
        _focusCardRing.HorizontalAlignment = HorizontalAlignment.Right;
        _focusCardRing.VerticalAlignment = VerticalAlignment.Top;
        _focusCardRing.Margin = new Thickness(0, -3, -3, 0);
        focus.Body.Children.Insert(focus.Body.Children.IndexOf(HomeFocusPlay), _focusCardRing);
        _focusQuietPill = CardPill("☾ " + Loc.T("focus.quiet"), false);
        _focusQuietPill.HorizontalAlignment = HorizontalAlignment.Right;
        _focusQuietPill.VerticalAlignment = VerticalAlignment.Bottom;
        Tap(_focusQuietPill, () =>
        {
            S.FocusQuiet = !S.FocusQuiet;
            S.Save();
            UpdateFocusUi();
            UpdateCardActions();
        });
        focus.Body.Children.Add(_focusQuietPill);
        Reveal(focus.Button, _focusQuietPill);
        Wheel(focus.Button, d =>
        {
            if (_focus.Started) return;
            int now = _focus.Mode == FocusMode.Focus ? S.FocusMinutes : S.BreakMinutes;
            if (_focus.SetMinutes(Math.Max(5, now + d * 5))) UpdateFocusUi();
        });

        // ---- Claude: a ring of the steps while it works; asking: Negar / Permitir; with the mouse "Abrir"
        var claude = Card("claude");
        _claudeCardRing = RingAround(34);
        _claudeCardRing.HorizontalAlignment = HorizontalAlignment.Right;
        _claudeCardRing.VerticalAlignment = VerticalAlignment.Top;
        _claudeCardRing.Margin = new Thickness(0, -3, -3, 0);
        claude.Body.Children.Add(_claudeCardRing);
        _claudeOpenPill = CardPill("✻ " + Loc.T("card.open"), false);
        _claudeOpenPill.HorizontalAlignment = HorizontalAlignment.Right;
        _claudeOpenPill.VerticalAlignment = VerticalAlignment.Bottom;
        Tap(_claudeOpenPill, () => ClaudeOpen_Click(this, new RoutedEventArgs()));
        claude.Body.Children.Add(_claudeOpenPill);
        Reveal(claude.Button, _claudeOpenPill);
        LineGivesWay(claude, HomeClaudeSub);
        LineGivesWay(focus, HomeFocusSub);
        _claudeAskText = new TextBlock { FontSize = 10, Foreground = White(0xE6), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 4) };
        var deny = CardPill(Loc.T("claude.ask.deny"), false);
        var allow = CardPill(Loc.T("claude.ask.allow"), true, Color.FromRgb(0x93, 0x50, 0x2F));
        allow.Margin = new Thickness(5, 0, 0, 0);
        Tap(deny, () => { if (_claude.Active?.Ask is { } a) _claude.Answer(a, false); });
        Tap(allow, () => { if (_claude.Active?.Ask is { } a) _claude.Answer(a, true); });
        var askRow = new StackPanel { Orientation = Orientation.Horizontal };
        askRow.Children.Add(deny);
        askRow.Children.Add(allow);
        var ask = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        ask.Children.Add(_claudeAskText);
        ask.Children.Add(askRow);
        _claudeAskPanel = new Grid { Visibility = Visibility.Collapsed };
        _claudeAskPanel.Children.Add(ask);
        claude.Body.Children.Add(_claudeAskPanel);

        // ---- Clima: with the mouse, ↑ max ↓ min in place of the temperature
        var weather = Card("weather");
        _wxMaxMin = new TextBlock { FontSize = 19, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 15) };
        weather.Body.Children.Add(_wxMaxMin);
        Reveal(weather.Button, _wxMaxMin);
        weather.Button.MouseEnter += (_, _) => HomeWeatherBig.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
        weather.Button.MouseLeave += (_, _) => HomeWeatherBig.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));

        // ---- Relógio: ▶ with the last length (pause while running, +1 beside it); the next alarm's switch; the wheel: minutes
        var clock = Card("clock");
        _clockPlayRound = CardRound("", true, Color.FromRgb(0x1C, 0x4E, 0x73), 26);
        _clockPlayRound.HorizontalAlignment = HorizontalAlignment.Right;
        _clockPlayRound.VerticalAlignment = VerticalAlignment.Bottom;
        Tap(_clockPlayRound, () => { ClockPlay(); UpdateCardActions(); });
        _clockPlus = CardPill("+1", false);
        _clockPlus.HorizontalAlignment = HorizontalAlignment.Right;
        _clockPlus.VerticalAlignment = VerticalAlignment.Bottom;
        _clockPlus.Margin = new Thickness(0, 0, 31, 5);
        Tap(_clockPlus, () =>
        {
            if ((_clockSel ?? _clock.Soonest) is { } t) _clock.Add(t, 60);
            UpdateExtraCards();
        });
        clock.Body.Children.Add(_clockPlus);
        clock.Body.Children.Add(_clockPlayRound);
        _clockSwitchHost = new Border { Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        SubRow(clock).Children.Insert(0, _clockSwitchHost);
        Wheel(clock.Button, d =>
        {
            if ((_clockSel ?? _clock.Soonest) != null) return;
            SetTimerMinutes(S.TimerMinutes + d);
            UpdateExtraCards();
        });

        // ---- Calendário: the event's colour; the wheel: the next ones; with the mouse "+" (a new event)
        var cal = Card("calendar");
        _calDot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        SubRow(cal).Children.Insert(0, _calDot);
        _calAdd = CardRound("", true, CalCardColor, 24);
        _calAdd.HorizontalAlignment = HorizontalAlignment.Right;
        _calAdd.VerticalAlignment = VerticalAlignment.Top;
        _calAdd.Margin = new Thickness(0, -2, -2, 0);
        Tap(_calAdd, () => { OpenCalendar(DateTime.Today); OpenCalEditor(null); });
        cal.Body.Children.Add(_calAdd);
        Reveal(cal.Button, _calAdd);
        var calIcon = cal.Body.Children.OfType<TextBlock>().First(t => t.HorizontalAlignment == HorizontalAlignment.Right);
        cal.Button.MouseEnter += (_, _) => calIcon.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
        cal.Button.MouseLeave += (_, _) => calIcon.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
        _calDots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3), IsHitTestVisible = false };
        cal.Body.Children.Add(_calDots);
        Wheel(cal.Button, d => { _calIndex -= d; UpdateExtraCards(); });

        // ---- Dispositivos: bars (up to 3) or rings (up to 4), chosen in "‹ Cards"
        var dev = Card("devices");
        ((FrameworkElement)dev.Big!.Parent).Visibility = Visibility.Collapsed;
        _devPanel = new Grid { VerticalAlignment = VerticalAlignment.Bottom };
        dev.Body.Children.Add(_devPanel);

        // ---- Copiados: the last copy (a click copies it again); the wheel: the ones before
        var clip = Card("clip");
        clip.Sub!.Visibility = Visibility.Collapsed;
        var chip = new Grid();
        chip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chip.ColumnDefinitions.Add(new ColumnDefinition());
        chip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _clipChipThumb = new Image { Width = 22, Height = 14, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        _clipChipText = new TextBlock { FontSize = 10, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        _clipChipCount = new TextBlock { FontSize = 9, Foreground = White(0x99), Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_clipChipText, 1);
        Grid.SetColumn(_clipChipCount, 2);
        chip.Children.Add(_clipChipThumb);
        chip.Children.Add(_clipChipText);
        chip.Children.Add(_clipChipCount);
        _clipChip = new Border { Child = chip, Background = White(0x1F), CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 2, 6, 3), Cursor = Cursors.Hand };
        ((StackPanel)clip.Big!.Parent).Children.Add(_clipChip);
        Tap(_clipChip, async () =>
        {
            var items = _clip.Items;
            if (items.Count == 0) return;
            var item = items[Math.Clamp(_clipIndex, 0, items.Count - 1)];
            if (await _clip.CopyBack(item)) CardToast(clip, Loc.T("card.copied"));
        });
        Wheel(clip.Button, d => { _clipIndex -= d; UpdateExtraCards(); });

        // ---- Downloads: downloading, a bar and ✕; done, "Abrir" and the folder (the file can be dragged out)
        var dl = Card("downloads");
        _dlBarFill = new Border { CornerRadius = new CornerRadius(2), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
        var bar = new Grid { Height = 4, Margin = new Thickness(0, 4, 0, 0) };
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = White(0x33) });
        bar.Children.Add(_dlBarFill);
        _dlBar = new Border { Child = bar };
        ((StackPanel)dl.Big!.Parent).Children.Add(_dlBar);
        _dlCancel = CardRound("", false);
        _dlOpen = CardPill(Loc.T("card.dl.open"), true, Color.FromRgb(0x1F, 0x6B, 0x3C));
        _dlFolder = CardRound("", false);
        foreach (var b in new[] { _dlCancel, _dlOpen, _dlFolder })
        {
            b.HorizontalAlignment = HorizontalAlignment.Right;
            b.VerticalAlignment = VerticalAlignment.Bottom;
            dl.Body.Children.Add(b);
        }
        _dlOpen.Margin = new Thickness(0, 0, 29, 4);
        _dlCancel.Margin = new Thickness(0, 0, 0, 10);
        _dlFolder.Margin = new Thickness(0, 0, 0, 1);
        Tap(_dlCancel, () => { if (ActiveTransfer is { Kind: TransferKind.Download } t) CancelDownload(t.PartialPath); });
        Tap(_dlOpen, () => { if (_dlHistory.Entries.Count > 0) OpenFile(_dlHistory.Entries[0].Path); });
        Tap(_dlFolder, () => { if (_dlHistory.Entries.Count > 0) ShowInFolder(_dlHistory.Entries[0].Path); });
        dl.Sub!.Cursor = Cursors.Hand;
        dl.Sub.MouseLeftButtonDown += (_, e) => { if (ActiveTransfer == null && _dlHistory.Entries.Count > 0) e.Handled = true; };
        dl.Sub.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || ActiveTransfer != null || _dlHistory.Entries.Count == 0) return;
            var path = _dlHistory.Entries[0].Path;
            if (System.IO.File.Exists(path)) DragDrop.DoDragDrop(dl.Sub, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy);
        };
    }

    /// <summary>1 wide and tall: the pill shown with the mouse sits where the line under the number was; that line fades meanwhile.</summary>
    private void LineGivesWay(HomeCard c, FrameworkElement line)
    {
        void To(double v) => line.BeginAnimation(OpacityProperty, new DoubleAnimation(v, TimeSpan.FromMilliseconds(160)));
        c.Button.MouseEnter += (_, _) => { if (Spec(c.Id) is { W: 1, H: > 1 }) To(0); };
        c.Button.MouseLeave += (_, _) => To(1);
    }

    /// <summary>The new cards' second line, in a row (so a dot or a switch can sit before the text).</summary>
    private static StackPanel SubRow(HomeCard c)
    {
        if (c.Sub!.Parent is StackPanel { Orientation: Orientation.Horizontal } row) return row;
        var texts = (StackPanel)c.Sub.Parent;
        int i = texts.Children.IndexOf(c.Sub);
        texts.Children.Remove(c.Sub);
        row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(c.Sub);
        texts.Children.Insert(i, row);
        return row;
    }

    /// <summary>The state-dependent pieces (a few times a second while the home page is open, and on every change).</summary>
    private void UpdateCardActions()
    {
        if (_musicMore == null) return;

        // Música
        if (_musicLike!.Visibility != LikeButton.Visibility)
        {
            _musicLike.Visibility = LikeButton.Visibility;
            MusicTextsLayout(_musicHover);
        }
        if (LikeButton.Content is string heart) SetRoundGlyph(_musicLike, heart);
        if (_audio.TryGet(out float vol, out _) && _musicVolume!.Opacity == 0) _musicVolumeFill!.Width = Math.Max(0, (_musicVolume.ActualWidth > 0 ? _musicVolume.ActualWidth : 140) * vol);

        // Foco
        _focusCardRing!.Data = _focus.Started ? ArcGeometry(17, 15.75, Math.Clamp(_focus.Progress, 0.001, 1)) : null;
        _focusQuietPill!.Background = S.FocusQuiet ? new SolidColorBrush(FocusColor) : White(0x2E);
        ((TextBlock)_focusQuietPill.Child).Foreground = S.FocusQuiet ? new SolidColorBrush(Color.FromRgb(0x1B, 0x14, 0x30)) : Brushes.White;

        // Claude
        var c = _claude.Active;
        bool working = c is { IsWorking: true };
        _claudeCardRing!.Data = working && c!.StepCount > 0 ? ArcGeometry(17, 15.75, Math.Clamp((double)c.StepIndex / c.StepCount, 0.001, 1)) : null;
        if (working && c!.StepCount > 0) HomeClaudeSub.Text = ClaudeShortStatus(c) + $" · {c.StepIndex}/{c.StepCount}";
        _claudeOpenPill!.Visibility = c != null && _claudeOpenPill.Tag is not "off" ? Visibility.Visible : Visibility.Collapsed;
        var ask = c?.Ask;
        _claudeAskPanel!.Visibility = ask != null ? Visibility.Visible : Visibility.Collapsed;
        ((FrameworkElement)HomeClaudeBig.Parent).Visibility = ask != null ? Visibility.Hidden : Visibility.Visible;
        if (ask != null)
        {
            string tool = ask.Tool.Contains("__") ? ask.Tool[(ask.Tool.LastIndexOf("__", StringComparison.Ordinal) + 2)..] : ask.Tool;
            _claudeAskText!.Text = Loc.F("card.claude.ask", ask.Summary.Length > 0 ? ask.Summary : tool);
        }

        // Clima: ↑ max ↓ min (shown with the mouse)
        if (_weather.Current is { } w)
            _wxMaxMin!.Text = $"↑{Math.Round(w.TodayMax)}°  ↓{Math.Round(w.TodayMin)}°";

        // Relógio
        var timer = _clockSel ?? _clock.Soonest;
        SetRoundGlyph(_clockPlayRound!, timer?.Running == true ? "" : "");
        bool clockTime = Spec("clock")?.V == 1;
        _clockPlayRound!.Visibility = clockTime ? Visibility.Collapsed : Visibility.Visible;
        _clockPlus!.Visibility = timer != null && !clockTime ? Visibility.Visible : Visibility.Collapsed;
        var alarm = NextAlarm()?.alarm ?? (_cardAlarm != null && _clock.Alarms.Contains(_cardAlarm) ? _cardAlarm : null);
        if (timer != null || clockTime) alarm = null;
        if (alarm != _cardAlarm || (alarm != null && _clockSwitchHost!.Tag as bool? != alarm.Enabled))
        {
            _cardAlarm = alarm ?? _cardAlarm;
            _clockSwitchHost!.Child = alarm == null ? null : MiniSwitch(alarm.Enabled, on => { _clock.SetEnabled(alarm, on); UpdateExtraCards(); });
            _clockSwitchHost.Tag = alarm?.Enabled;
        }
        _clockSwitchHost!.Visibility = alarm != null ? Visibility.Visible : Visibility.Collapsed;

        // Downloads
        bool downloading = ActiveTransfer is { Kind: TransferKind.Download };
        bool hasDone = _dlHistory.Entries.Count > 0;
        _dlBar!.Visibility = _dlCancel!.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        var dlSpec = Spec("downloads");
        bool dlNarrow = dlSpec?.W == 1, dlWide = dlSpec?.W > 2;
        _dlFolder!.Visibility = !downloading && hasDone ? Visibility.Visible : Visibility.Collapsed;
        _dlOpen!.Visibility = !downloading && hasDone && !dlNarrow ? Visibility.Visible : Visibility.Collapsed;
        var dlSub = Card("downloads").Sub!;
        _dlIcon ??= Card("downloads").Body.Children.OfType<TextBlock>().First(t => t.HorizontalAlignment == HorizontalAlignment.Right);
        bool cancelUp = downloading && dlNarrow;
        _dlIcon.Visibility = cancelUp ? Visibility.Hidden : Visibility.Visible;
        _dlCancel.VerticalAlignment = cancelUp ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        _dlCancel.Margin = cancelUp ? new Thickness(0, -2, -2, 0) : new Thickness(0, 0, 0, 10);
        double dlRoom = dlWide || cancelUp ? 0 : downloading ? 30 : !hasDone ? 0 : dlNarrow ? 30 : 92;
        if (dlSub.Margin.Right != dlRoom) dlSub.Margin = new Thickness(dlSub.Margin.Left, dlSub.Margin.Top, dlRoom, dlSub.Margin.Bottom);
        if (downloading && ActiveTransfer!.Progress is double pr) _dlBarFill!.Width = Math.Max(2, ((FrameworkElement)_dlBarFill.Parent).ActualWidth * pr);

        UpdateDevicesCard();
        UpdateWidgetExtras();
    }

    // ---- Dispositivos: the same icons as the Dispositivos page

    private void UpdateDevicesCard()
    {
        if (_devPanel == null) return;
        var spec = Spec("devices");
        bool rings = spec?.V == 1;
        var size = spec == null ? WSize.Base : SizeOf(spec);
        string key = rings + size.ToString() + spec?.W + string.Join("|", _devices.Select(d => $"{d.Name}{d.Percent}{d.Charging}"));
        if (key == _devPanelKey) return;
        _devPanelKey = key;
        _devPanel.Children.Clear();
        var dev = Card("devices");
        if (_devices.Count == 0)
        {
            _devPanel.Children.Add(new TextBlock { Text = Loc.T("dev.none"), FontSize = 10, Foreground = White(0xB3), TextWrapping = TextWrapping.Wrap });
            return;
        }
        Color ColorOf(DeviceBattery d) => d.Charging ? DeviceGreen : DeviceColor(d.Percent);
        if (!rings)
        {
            int rowsN = size switch { WSize.Small => 2, WSize.Tall => 4, WSize.Big => 4, _ => 3 };
            bool withNames = size is not (WSize.Small or WSize.Tall);
            _devPanel.VerticalAlignment = size is WSize.Tall or WSize.Big ? VerticalAlignment.Center : VerticalAlignment.Bottom;
            var rows = new StackPanel();
            foreach (var d in _devices.Take(rowsN))
            {
                var row = new Grid { Margin = new Thickness(0, 3, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(withNames ? (size is WSize.Wide or WSize.Big ? 110 : 52) : 0) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                var icon = new TextBlock { Text = DeviceGlyph(d.Kind), FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10.5, Foreground = new SolidColorBrush(ColorOf(d)), VerticalAlignment = VerticalAlignment.Center };
                var name = new TextBlock { Text = d.Name, FontSize = 9.5, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                var bar = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
                bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = White(0x30) });
                var fill = new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(ColorOf(d)), HorizontalAlignment = HorizontalAlignment.Stretch };
                fill.RenderTransform = new ScaleTransform(Math.Clamp(d.Percent, 0, 100) / 100.0, 1);
                bar.Children.Add(fill);
                var pct = new TextBlock { Text = (d.Charging ? "⚡" : "") + d.Percent + "%", FontSize = 9.5, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(name, 1);
                Grid.SetColumn(bar, 2);
                Grid.SetColumn(pct, 3);
                row.Children.Add(icon);
                row.Children.Add(name);
                row.Children.Add(bar);
                row.Children.Add(pct);
                rows.Children.Add(row);
            }
            _devPanel.Children.Add(rows);
            return;
        }
        // rings: places by size (the empty ones a plain ring); the name under each with the mouse over the card
        int places = size switch { WSize.Small => 1, WSize.Tall => 2, WSize.Big => 4, WSize.Wide => spec!.W == 4 ? 7 : 5, _ => 4 };
        int cols = size switch { WSize.Small => 1, WSize.Tall => 1, WSize.Big => 2, _ => places };
        double rs = size switch { WSize.Small => 52, WSize.Big => 56, WSize.Tall => 50, _ => 40 };
        _devPanel.VerticalAlignment = size is WSize.Tall or WSize.Big or WSize.Small ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        _devPanel.Margin = size == WSize.Small ? new Thickness(0, 6, 0, 0) : new Thickness(0);
        var line = new UniformGrid4(cols);
        var names = new List<UIElement>();
        var shown = size == WSize.Small ? _devices.OrderBy(d => d.Charging ? 101 : d.Percent).Take(1).ToList() : _devices;
        for (int i = 0; i < places; i++)
        {
            var slot = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, size is WSize.Big or WSize.Tall ? 6 : 0) };
            var ring = new Grid { Width = rs, Height = rs };
            ring.Children.Add(new Ellipse { Stroke = White(0x26), StrokeThickness = 4, Fill = new SolidColorBrush(Color.FromArgb(0x22, 0, 0, 0)) });
            if (i < shown.Count)
            {
                var d = shown[i];
                ring.Children.Add(new Path { Width = rs, Height = rs, StrokeThickness = 4, Stroke = new SolidColorBrush(ColorOf(d)), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                    Data = ArcGeometry(rs / 2, rs / 2 - 2, Math.Clamp(d.Percent / 100.0, 0.001, 1)) });
                var inside = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                inside.Children.Add(new TextBlock { Text = d.Charging ? "" : DeviceGlyph(d.Kind), FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10.5, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center });
                inside.Children.Add(new TextBlock { Text = d.Percent + "%", FontSize = rs / 4.7, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) });
                ring.Children.Add(inside);
            }
            slot.Children.Add(ring);
            var label = new TextBlock { Text = i < shown.Count ? shown[i].Name : "", FontSize = 7.5, Foreground = White(0xD9), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0), MaxWidth = 50, TextTrimming = TextTrimming.CharacterEllipsis };
            slot.Children.Add(label);
            names.Add(label);
            line.Add(slot);
        }
        _devPanel.Children.Add(line.Grid);
        foreach (var n in names) n.Opacity = dev.Button.IsMouseOver ? 1 : 0;
        dev.Button.MouseEnter -= ShowDevNames;
        dev.Button.MouseLeave -= HideDevNames;
        dev.Button.MouseEnter += ShowDevNames;
        dev.Button.MouseLeave += HideDevNames;
    }

    private void ShowDevNames(object? s, MouseEventArgs e) => FadeDevNames(1);
    private void HideDevNames(object? s, MouseEventArgs e) => FadeDevNames(0);
    private void FadeDevNames(double to)
    {
        if (_devPanel?.Children.Count > 0 && _devPanel.Children[0] is Grid g)
            foreach (var slot in g.Children.OfType<StackPanel>())
                if (slot.Children.Count > 1) slot.Children[1].BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(160)));
    }

    /// <summary>Equal places: columns filled row by row, or (rows) one column of equal rows.</summary>
    private sealed class UniformGrid4
    {
        public readonly Grid Grid = new();
        private readonly int _cols;
        public UniformGrid4(int cols = 4, bool rows = false)
        {
            _cols = rows ? 1 : cols;
            if (rows) for (int i = 0; i < cols; i++) Grid.RowDefinitions.Add(new RowDefinition());
            else for (int i = 0; i < cols; i++) Grid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        public void Add(UIElement e)
        {
            int i = Grid.Children.Count;
            if (i / _cols >= Grid.RowDefinitions.Count) Grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(e, i % _cols);
            Grid.SetRow(e, i / _cols);
            Grid.Children.Add(e);
        }
    }
}
