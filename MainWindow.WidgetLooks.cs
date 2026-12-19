using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Notchy;

/// <summary>
/// 3.0: how each widget looks at each size. 1×1 keeps the essentials; 1×2 and 2×2 add a block in the middle (a list,
/// days, hours, events, rings...); 3×1 and 4×1 put that block on the right. The 2×1 is the card it always was.
/// Variations: Calendário eventos/mês, Relógio timer/hora, Clima agora/horas, Dispositivos barras/anéis.
/// </summary>
public partial class MainWindow
{
    private enum WSize { Small, Tall, Base, Big, Wide }

    private static WSize SizeOf(WidgetSpec s) => (s.W, s.H) switch
    {
        (1, 1) => WSize.Small,
        (1, 2) => WSize.Tall,
        (2, 1) => WSize.Base,
        (2, 2) => WSize.Big,
        _ => WSize.Wide
    };

    private readonly Dictionary<string, Grid> _wExtra = new();
    private readonly Dictionary<string, string> _wExtraKey = new();

    private Grid ExtraOf(HomeCard c)
    {
        if (_wExtra.TryGetValue(c.Id, out var g)) return g;
        g = new Grid();
        Grid.SetColumnSpan(g, 3);
        Grid.SetRowSpan(g, 3);
        c.Body.Children.Add(g);
        _wExtra[c.Id] = g;
        return g;
    }

    /// <summary>The big number and the line under it (the bottom block every widget has).</summary>
    private FrameworkElement? BottomOf(HomeCard c) => c.Id switch
    {
        "claude" => (FrameworkElement)HomeClaudeBig.Parent,
        "focus" => (FrameworkElement)HomeFocusBig.Parent,
        "weather" => (FrameworkElement)HomeWeatherBig.Parent,
        "music" => (FrameworkElement)HomeMusicPlay.Parent,
        _ => c.Big?.Parent as FrameworkElement
    };

    private TextBlock? LabelOf(HomeCard c) => c.Id switch
    {
        "claude" => c.Body.Children.OfType<TextBlock>().FirstOrDefault(),
        "focus" => HomeFocusLabel,
        "weather" => HomeWeatherLabel,
        "music" => HomeMusicLabel,
        _ => c.Label
    };

    private TextBlock? SubOf(HomeCard c) => c.Id switch
    {
        "claude" => HomeClaudeSub,
        "focus" => HomeFocusSub,
        "weather" => HomeWeatherSub,
        "music" => null,
        _ => c.Sub
    };

    /// <summary>Lays a widget out for its size (called with every layout); the blocks' contents come in UpdateWidgetExtras.</summary>
    private readonly Dictionary<string, string> _wLookKey = new();
    private readonly Dictionary<string, Thickness> _wBottomMargin = new();
    private const double WeatherKeepLeft = 180;

    private void ApplyWidgetLook(HomeCard c, WidgetSpec spec)
    {
        string lookKey = $"{spec.W}{spec.H}{spec.V}{OnSide}{CellW:0}{CellH:0}";
        if (_wLookKey.TryGetValue(c.Id, out var was) && was == lookKey) return;
        _wLookKey[c.Id] = lookKey;
        var size = SizeOf(spec);
        var extra = ExtraOf(c);
        double innerW = spec.W * CellW + (spec.W - 1) * WGap - 24, innerH = spec.H * CellH + (spec.H - 1) * WGap - 20;
        var bottom = BottomOf(c);
        var label = LabelOf(c);
        var sub = SubOf(c);

        // defaults: the 2×1 card
        extra.Visibility = Visibility.Collapsed;
        extra.HorizontalAlignment = HorizontalAlignment.Stretch;
        extra.VerticalAlignment = VerticalAlignment.Stretch;
        extra.Width = double.NaN;
        extra.Margin = new Thickness(0);
        if (bottom != null)
        {
            bottom.Visibility = Visibility.Visible;
            if (c.Id != "music")
            {
                if (!_wBottomMargin.ContainsKey(c.Id)) _wBottomMargin[c.Id] = bottom.Margin;
                bottom.Margin = _wBottomMargin[c.Id];
            }
        }
        if (label != null) label.Visibility = Visibility.Visible;
        if (sub != null) sub.Visibility = c.Id == "clip" ? sub.Visibility : Visibility.Visible;
        if (c.Sub?.Parent is StackPanel { Orientation: Orientation.Horizontal } subRow) subRow.Visibility = Visibility.Visible;

        // the block: in the middle when tall, on the right when wide
        double reserveRight = c.Id switch { "clock" => 34, "downloads" => 96, "claude" => 70, _ => 0 };
        double keepLeft = c.Id == "weather" ? WeatherKeepLeft : 150; // (the number and its line, on the left; Clima's ↑ ↓ with the mouse is wider)
        if (size is WSize.Tall or WSize.Big)
        {
            extra.Visibility = Visibility.Visible;
            extra.Margin = new Thickness(0, c.Id is "claude" or "focus" ? 34 : 22, 0, 48); // (under the round button on the right)
        }
        else if (size == WSize.Wide)
        {
            extra.Visibility = Visibility.Visible;
            extra.HorizontalAlignment = HorizontalAlignment.Right;
            extra.Width = Math.Max(60, innerW - keepLeft - reserveRight);
            extra.Margin = new Thickness(0, 24, reserveRight, 0);
            if (bottom != null && c.Id != "music") bottom.Margin = new Thickness(bottom.Margin.Left, bottom.Margin.Top, extra.Width + reserveRight + 10, bottom.Margin.Bottom);
        }
        if (size == WSize.Small && sub != null && c.Id is "focus" or "weather" or "clock" or "downloads") sub.Visibility = Visibility.Collapsed;
        if (size is WSize.Small or WSize.Tall or WSize.Big && c.Sub?.Parent is StackPanel { Orientation: Orientation.Horizontal } row1 && c.Id == "clock") row1.Visibility = Visibility.Collapsed;

        // per widget
        switch (c.Id)
        {
            case "music":
                LookMusic(size, innerW, innerH);
                if (size == WSize.Big) extra.Margin = new Thickness(0, 22, 0, 76); // (the bar above the name, the buttons under it)
                break;
            case "calendar":
                if (spec.V == 1 && size is WSize.Base) { extra.Visibility = Visibility.Visible; extra.Margin = new Thickness(0, 22, 0, 0); if (bottom != null) bottom.Visibility = Visibility.Collapsed; }
                if (size is WSize.Tall or WSize.Big) { extra.Margin = new Thickness(0, 22, 0, 0); if (bottom != null) bottom.Visibility = Visibility.Collapsed; }
                if (_calDots != null) _calDots.Visibility = size == WSize.Base && spec.V == 0 ? Visibility.Visible : Visibility.Collapsed;
                break;
            case "weather":
                if (spec.V == 1 && size == WSize.Base) { extra.Visibility = Visibility.Visible; extra.Margin = new Thickness(0, 22, 0, 0); if (bottom != null) bottom.Visibility = Visibility.Collapsed; }
                if (_wxMaxMin != null) _wxMaxMin.Visibility = bottom?.Visibility ?? Visibility.Visible; // (no temperature shown: nothing to swap with)
                break;
            case "claude" or "focus":
                // the pill shown with the mouse: 1×1 has no room; 1 wide, it takes the line under the number (that line fades meanwhile)
                var pill = c.Id == "claude" ? _claudeOpenPill : _focusQuietPill;
                if (pill != null)
                {
                    pill.Tag = size == WSize.Small ? "off" : null;
                    if (c.Id == "focus") pill.Visibility = size == WSize.Small ? Visibility.Collapsed : Visibility.Visible;
                    pill.HorizontalAlignment = spec.W == 1 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                    pill.Margin = new Thickness(0, 0, 0, spec.W == 1 ? -3 : 0);
                    pill.Padding = spec.W == 1 ? new Thickness(8, 1, 8, 1) : new Thickness(8, 2, 8, 3); // (1 wide: as tall as the line it replaces)
                    Grid.SetColumnSpan(pill, 3);
                }
                break;
            case "devices":
                extra.Visibility = Visibility.Collapsed; // (its own panel: UpdateDevicesCard)
                break;
            case "monitor":
                extra.Visibility = Visibility.Collapsed; // (its own panel: UpdateMonitorCard)
                if (bottom != null) bottom.Visibility = Visibility.Collapsed;
                UpdateMonitorCard();
                break;
            case "notes":
                extra.Visibility = Visibility.Collapsed; // (its own page: MainWindow.NoteCard.cs)
                UpdateNoteCard(force: true);
                break;
            case "clip":
                if (size is WSize.Tall or WSize.Big or WSize.Wide && _clipChip != null) _clipChip.Visibility = Visibility.Collapsed;
                if (size == WSize.Small && _clipChip != null) _clipChip.Visibility = Visibility.Collapsed;
                break;
        }
        _wExtraKey.Remove(c.Id);
        UpdateWidgetExtra(c, spec);
        if (c.Id == "devices") { _devPanelKey = ""; UpdateDevicesCard(); }
        if (c.Id == "clip") UpdateClipChip();
    }

    private void LookMusic(WSize size, double innerW, double innerH)
    {
        var bottom = (Grid)HomeMusicPlay.Parent;
        var texts = (FrameworkElement)bottom.Children[0];
        HomeMusicArt.HorizontalAlignment = HorizontalAlignment.Right;
        HomeMusicArt.VerticalAlignment = VerticalAlignment.Top;
        HomeMusicArt.Margin = new Thickness(0);
        HomeMusicArt.Width = HomeMusicArt.Height = 34;
        HomeMusicArt.CornerRadius = new CornerRadius(9);
        texts.Visibility = Visibility.Visible;
        bottom.Margin = new Thickness(0);
        bottom.VerticalAlignment = VerticalAlignment.Bottom;
        HomeMusicLabel.Visibility = Visibility.Visible;
        _musicMore!.Tag = null;
        _musicMore.Visibility = Visibility.Visible;
        switch (size)
        {
            case WSize.Small:
                // the cover and the play button
                HomeMusicLabel.Visibility = Visibility.Collapsed;
                HomeMusicArt.HorizontalAlignment = HorizontalAlignment.Left;
                HomeMusicArt.Width = HomeMusicArt.Height = Math.Min(56, innerW - 8);
                HomeMusicArt.CornerRadius = new CornerRadius(12);
                texts.Visibility = Visibility.Collapsed;
                _musicMore.Visibility = Visibility.Collapsed;
                break;
            case WSize.Tall:
                HomeMusicArt.HorizontalAlignment = HorizontalAlignment.Center;
                HomeMusicArt.Margin = new Thickness(0, 20, 0, 0);
                HomeMusicArt.Width = HomeMusicArt.Height = Math.Min(innerW, 76);
                HomeMusicArt.CornerRadius = new CornerRadius(14);
                _musicMore.Visibility = Visibility.Collapsed;
                break;
            case WSize.Big:
                HomeMusicArt.HorizontalAlignment = HorizontalAlignment.Left;
                HomeMusicArt.Margin = new Thickness(0, 20, 0, 0);
                HomeMusicArt.Width = HomeMusicArt.Height = Math.Clamp(innerH - 20 - 92, 56, 92); // (under it: room, the bar, the name, the buttons)
                HomeMusicArt.CornerRadius = new CornerRadius(16);
                Pin(_musicMore);
                break;
            case WSize.Wide:
                HomeMusicLabel.Visibility = Visibility.Collapsed;
                HomeMusicArt.HorizontalAlignment = HorizontalAlignment.Left;
                HomeMusicArt.VerticalAlignment = VerticalAlignment.Center;
                HomeMusicArt.Width = HomeMusicArt.Height = 62;
                HomeMusicArt.CornerRadius = new CornerRadius(12);
                bottom.Margin = new Thickness(72, 0, 0, 8);
                bottom.VerticalAlignment = VerticalAlignment.Bottom;
                Pin(_musicMore);
                break;
        }
        MusicTextsLayout(_musicHover);

        static void Pin(FrameworkElement el)
        {
            el.Tag = "pinned";
            el.BeginAnimation(OpacityProperty, null);
            el.Opacity = 1;
            el.IsHitTestVisible = true;
        }
    }

    /// <summary>
    /// Música: the name and artist never run under the buttons. 2×1: room for ⏮ ♡ ⏭ only with the mouse over it;
    /// 2×2: the name on its own line, the buttons in a row under it; wide: the buttons always there, their room kept.
    /// </summary>
    private void MusicTextsLayout(bool hover)
    {
        if (_musicMore == null || Spec("music") is not { } spec) return;
        var bottom = (Grid)HomeMusicPlay.Parent;
        var texts = (FrameworkElement)bottom.Children[0];
        double more = _musicMore.Children.OfType<UIElement>().Count(x => x.Visibility == Visibility.Visible) * 28;
        texts.Margin = SizeOf(spec) switch
        {
            WSize.Big => new Thickness(0, 0, 0, 34),
            WSize.Wide => new Thickness(0, 0, 34 + more, 0),
            WSize.Base when hover => new Thickness(0, 0, 34 + more, 0),
            _ => new Thickness(0, 0, 34, 0)
        };
    }

    /// <summary>Every widget's block, kept up to date (rebuilt only when what it shows changed).</summary>
    private void UpdateWidgetExtras()
    {
        foreach (var spec in Widgets)
            if (_homeCards.FirstOrDefault(h => h.Id == spec.Id) is { } c) UpdateWidgetExtra(c, spec);
    }

    private void UpdateWidgetExtra(HomeCard c, WidgetSpec spec)
    {
        if (!_wExtra.TryGetValue(c.Id, out var extra) || extra.Visibility != Visibility.Visible) return;
        var size = SizeOf(spec);
        var (key, build) = ExtraFor(c, spec, size);
        if (_wExtraKey.TryGetValue(c.Id, out var old) && old == key) return;
        _wExtraKey[c.Id] = key;
        extra.Children.Clear();
        if (build() is { } el) extra.Children.Add(el);
    }

    // ---- the blocks

    private static TextBlock Small(string text, double size = 10, byte alpha = 0xCC, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255)), TextTrimming = TextTrimming.CharacterEllipsis,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center
    };

    private (string key, Func<UIElement?> build) ExtraFor(HomeCard c, WidgetSpec spec, WSize size)
    {
        bool wide = size == WSize.Wide;
        switch (c.Id)
        {
            case "music":
            {
                // the progress bar (big and wide)
                double share = _media.Duration.TotalSeconds > 0 ? Math.Clamp(_media.Position.TotalSeconds / _media.Duration.TotalSeconds, 0, 1) : 0;
                return ($"{size}{Math.Round(share, 2)}", () =>
                {
                    if (size != WSize.Big) return null;
                    var bar = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Bottom };
                    bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = White(0x30) });
                    bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = new ScaleTransform(share, 1), Width = 1000 });
                    bar.ClipToBounds = true;
                    return bar;
                });
            }
            case "focus":
            {
                double today = _focus.FocusedTodaySeconds;
                int streak = _focus.Stats.Streak(today);
                var monday = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
                var week = Enumerable.Range(0, 7).Select(i => monday.AddDays(i) == DateTime.Today ? today : _focus.Stats.On(monday.AddDays(i))).ToArray();
                int mins = (int)(today / 60);
                string todayText = mins >= 60 ? $"{mins / 60}h {mins % 60:00}min" : $"{mins} min";
                return ($"{size}{todayText}{streak}{string.Join(",", week.Select(x => (int)(x / 60)))}{S.FocusMinutes}", () =>
                {
                    if (wide)
                    {
                        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                        foreach (var m in new[] { 15, 25, 50 })
                        {
                            var pill = CardPill(m + " min", m == S.FocusMinutes, Color.FromRgb(0x5B, 0x3F, 0xC4));
                            pill.Margin = new Thickness(5, 0, 0, 0);
                            int minutes = m;
                            Tap(pill, () => { if (_focus.SetMinutes(minutes)) { UpdateFocusUi(); UpdateWidgetExtras(); } });
                            row.Children.Add(pill);
                        }
                        return row;
                    }
                    var box = new DockPanel();
                    var top = new StackPanel { Orientation = Orientation.Horizontal };
                    DockPanel.SetDock(top, Dock.Top);
                    top.Children.Add(Small(Loc.T("focus.today.label") + " ", 10, 0x99));
                    top.Children.Add(Small(todayText, 12, 0xFF, true));
                    box.Children.Add(top);
                    if (streak > 0)
                    {
                        var s = Small("🔥 " + (streak == 1 ? Loc.T("focus.streak1") : Loc.F("focus.streak", streak)), 9.5, 0xFF);
                        s.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xD4, 0x9A));
                        DockPanel.SetDock(s, Dock.Top);
                        box.Children.Add(s);
                    }
                    double max = Math.Max(3600, week.Max());
                    var bars = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Height = 30, Margin = new Thickness(0, 4, 0, 0) };
                    for (int i = 0; i < 7; i++)
                    {
                        bars.ColumnDefinitions.Add(new ColumnDefinition());
                        var b = new Border { Height = Math.Max(3, 30 * week[i] / max), CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(1.5, 0, 1.5, 0),
                            Background = new SolidColorBrush(monday.AddDays(i) == DateTime.Today ? Colors.White : Color.FromArgb(0x66, 255, 255, 255)) };
                        Grid.SetColumn(b, i);
                        bars.Children.Add(b);
                    }
                    box.Children.Add(bars);
                    return box;
                });
            }
            case "clock":
            {
                var next = NextAlarm();
                var most = S.TimerUsage.Where(kv => int.TryParse(kv.Key, out _)).OrderByDescending(kv => kv.Value).Take(3).Select(kv => int.Parse(kv.Key)).ToList();
                if (most.Count == 0) most = new() { 5, 10, 25 };
                string alarm = next is { } n ? $"⏰ {n.at:HH:mm}" + (n.at.Date == DateTime.Today ? "" : " · " + Loc.T("clock.strip.tomorrow")) : Loc.T("card.clock.none");
                return ($"{size}{spec.V}{alarm}{string.Join(",", most)}{DateTime.Now:HH:mm}", () =>
                {
                    if (spec.V == 1)
                        return new StackPanel { VerticalAlignment = wide ? VerticalAlignment.Center : VerticalAlignment.Top, Children = { Small(DateTime.Now.ToString("dddd", Loc.Culture), 11, 0xFF, true), Small(alarm, 10) } };
                    var pills = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = wide ? HorizontalAlignment.Right : HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
                    foreach (var m in most.Take(wide && spec.W == 3 ? 2 : 3))
                    {
                        var pill = CardPill(m + " min", false);
                        pill.Margin = new Thickness(0, 0, 5, 5);
                        int minutes = m;
                        Tap(pill, () => { UseTimerPreset(minutes); UpdateExtraCards(); });
                        pills.Children.Add(pill);
                    }
                    if (wide) return pills;
                    return new StackPanel { Children = { Small(Loc.T("clock.strip.used"), 9.5, 0x99), pills, Small(alarm, 10) } };
                });
            }
            case "claude":
            {
                var jobs = _claude.Recent.Take(size == WSize.Big ? 4 : 3).ToList();
                return ($"{size}{string.Join("|", jobs.Select(j => j.Prompt + j.Finished))}", () =>
                {
                    var list = new StackPanel();
                    if (jobs.Count == 0) list.Children.Add(Small(Loc.T("claude.norecent"), 10, 0x99));
                    foreach (var j in jobs)
                    {
                        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                        var time = Small(j.Finished.ToString("HH:mm"), 9, 0x88);
                        DockPanel.SetDock(time, Dock.Right);
                        row.Children.Add(time);
                        row.Children.Add(Small("✓ " + (j.Prompt.Length > 0 ? j.Prompt.ReplaceLineEndings(" ") : j.Project), 10));
                        list.Children.Add(row);
                    }
                    return list;
                });
            }
            case "weather":
            {
                var w = _weather.Current;
                if (w == null) return ("none", () => null);
                bool hours = spec.V == 1;
                int n = size switch { WSize.Tall => 3, WSize.Big => 5, WSize.Base => 4, _ => spec.W == 4 ? 6 : 4 };
                var hs = w.Hours.Where(h => h.Time > DateTime.Now).Take(n).ToList();
                var ds = w.Days.Skip(1).Take(n).ToList();
                return ($"{size}{spec.V}{w.Fetched}{n}", () =>
                {
                    bool column = size == WSize.Tall;
                    if (hours || !column && size != WSize.Big && !wide)
                    {
                        var g = new Grid { VerticalAlignment = VerticalAlignment.Bottom };
                        if (column)
                        {
                            var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                            foreach (var h in hs) col.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2), Children = { Small($"{h.Time.Hour}h", 9.5, 0x99), SkyMini(h.Sky, h.Day), Small($"{Math.Round(h.Temp)}°", 10.5, 0xFF, true) } });
                            return col;
                        }
                        for (int i = 0; i < hs.Count; i++)
                        {
                            g.ColumnDefinitions.Add(new ColumnDefinition());
                            var h = hs[i];
                            var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                            cell.Children.Add(Small($"{h.Time.Hour}h", 9, 0x99));
                            var icon = SkyMini(h.Sky, h.Day);
                            icon.HorizontalAlignment = HorizontalAlignment.Center;
                            cell.Children.Add(icon);
                            var t = Small($"{Math.Round(h.Temp)}°", 10.5, 0xFF, true);
                            t.HorizontalAlignment = HorizontalAlignment.Center;
                            cell.Children.Add(t);
                            Grid.SetColumn(cell, i);
                            g.Children.Add(cell);
                        }
                        if (size == WSize.Big || wide) g.VerticalAlignment = VerticalAlignment.Center;
                        return g;
                    }
                    // the next days
                    var days = new StackPanel { Orientation = wide ? Orientation.Horizontal : Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = wide ? HorizontalAlignment.Right : HorizontalAlignment.Stretch };
                    int fit = Math.Max(1, (int)((spec.W * CellW + (spec.W - 1) * WGap - 24 - WeatherKeepLeft) / 168)); // (each day ~160 px wide)
                    foreach (var d in ds.Take(column ? 3 : wide ? Math.Min(n, fit) : 4))
                    {
                        var row = new DockPanel { Margin = wide ? new Thickness(8, 0, 0, 0) : new Thickness(0, 2, 0, 2) };
                        var dayName = Small(d.Date.ToString("ddd", Loc.Culture).TrimEnd('.') + " ", 9.5, 0x99);
                        var sky = SkyMini(d.Sky, true);
                        DockPanel.SetDock(dayName, Dock.Left);
                        DockPanel.SetDock(sky, Dock.Left);
                        row.Children.Add(dayName);
                        row.Children.Add(sky);
                        // (1 wide: the narrower form, and cut short rather than out of the widget)
                        row.Children.Add(Small(column ? $"{Math.Round(d.Max)}° {Math.Round(d.Min)}°" : $" ↑{Math.Round(d.Max)}° ↓{Math.Round(d.Min)}°", 10, 0xFF));
                        days.Children.Add(row);
                    }
                    return days;
                });
            }
            case "calendar":
            {
                var now = DateTime.Now;
                var evs = _calendar.After(now, 4);
                if (spec.V == 1)
                    return ($"{size}month{DateTime.Today}{evs.Count}", () => size is WSize.Tall or WSize.Big ? MonthGrid(size == WSize.Tall) : WeekStrip());
                return ($"{size}{string.Join("|", evs.Select(e => e.e.Name + e.day))}", () =>
                {
                    var list = Holder(wide, spec.W == 3 ? 2 : 3);
                    if (evs.Count == 0) list.Children.Add(Small(Loc.T("card.cal.none"), 10, 0x99));
                    foreach (var (e, day) in evs.Skip(wide ? 1 : 0).Take(size == WSize.Tall ? 3 : wide ? (spec.W == 3 ? 2 : 3) : 4))
                    {
                        string when = day.Date == now.Date ? (e.HasTime ? e.Start(day).ToString("HH:mm") : Loc.T("card.cal.today")) : day.ToString("ddd d", Loc.Culture).Replace(".", "");
                        var item = new Border { BorderBrush = new SolidColorBrush(CalendarService.ColorOf(e)), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(6, 0, 0, 0), Margin = wide ? new Thickness(8, 0, 0, 0) : new Thickness(0, 0, 0, 6),
                            Child = new StackPanel { Children = { Small(when, 10.5, 0xFF, true), Small(e.Name, 9.5) } } };
                        list.Children.Add(item);
                    }
                    return list;
                });
            }
            case "clip":
            {
                var items = _clip.Items.Take(size == WSize.Big ? 5 : wide ? (spec.W == 3 ? 2 : 3) : 4).ToList();
                return ($"{size}{string.Join("|", items.Select(x => x.Id))}", () =>
                {
                    var list = Holder(wide, items.Count);
                    foreach (var x in items)
                    {
                        var chip = new Border { Background = White(0x1F), CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 2, 6, 3), Margin = wide ? new Thickness(5, 0, 0, 0) : new Thickness(0, 0, 0, 4),
                            Child = Small(x.Kind == ClipKind.Image ? $"\U0001F5BC {x.Width} × {x.Height}" : x.Text.ReplaceLineEndings(" ").Trim(), 10, 0xFF) };
                        var item = x;
                        Tap(chip, async () => { if (await _clip.CopyBack(item)) CardToast(c, Loc.T("card.copied")); });
                        list.Children.Add(chip);
                    }
                    return list;
                });
            }
            case "downloads":
            {
                var recent = _dlHistory.Entries.Take(size == WSize.Big ? 4 : wide ? (spec.W == 3 ? 1 : 2) : 3).ToList();
                return ($"{size}{string.Join("|", recent.Select(r => r.Path))}", () =>
                {
                    var list = Holder(wide, Math.Max(1, recent.Count));
                    if (recent.Count == 0) list.Children.Add(Small(Loc.T("card.dl.none"), 10, 0x99));
                    foreach (var r in recent)
                    {
                        var name = Small("\U0001F4C4 " + System.IO.Path.GetFileName(r.Path), 10, 0xFF);
                        var chip = new Border { Child = name, Background = White(0x1F), CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 2, 6, 3), Margin = wide ? new Thickness(5, 0, 0, 0) : new Thickness(0, 0, 0, 4) };
                        var path = r.Path;
                        Tap(chip, () => OpenFile(path));
                        list.Children.Add(chip);
                    }
                    return list;
                });
            }
        }
        return ("", () => null);
    }

    /// <summary>A list's holder: a column, or (wide) equal columns side by side, only as many as fit.</summary>
    private static Panel Holder(bool wide, int cols) => wide
        ? new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = Math.Max(1, cols), VerticalAlignment = VerticalAlignment.Center }
        : new StackPanel { VerticalAlignment = VerticalAlignment.Top };

    private Path SkyMini(Sky sky, bool day)
    {
        var p = SkyPath(sky, day, 13);
        p.Margin = new Thickness(3, 1, 3, 1);
        p.StrokeThickness = 1.5;
        return p;
    }

    /// <summary>Calendário "mês": this month, today circled, a dot on days with something.</summary>
    private UIElement MonthGrid(bool tight)
    {
        var first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        int lead = ((int)first.DayOfWeek + 7) % 7;
        int days = DateTime.DaysInMonth(first.Year, first.Month);
        int rows = (lead + days + 6) / 7;
        var g = new Grid();
        for (int c = 0; c < 7; c++) g.ColumnDefinitions.Add(new ColumnDefinition());
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int r = 0; r < rows; r++) g.RowDefinitions.Add(new RowDefinition());
        for (int c = 0; c < 7; c++)
        {
            var name = Small(Loc.Culture.DateTimeFormat.GetShortestDayName((DayOfWeek)c)[..1].ToUpper(), tight ? 7.5 : 8.5, 0x88);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(name, c);
            g.Children.Add(name);
        }
        for (int d = 1; d <= days; d++)
        {
            int i = lead + d - 1;
            var day = first.AddDays(d - 1);
            bool today = day == DateTime.Today, busy = _calendar.On(day).Count > 0;
            var t = new TextBlock { Text = d.ToString(), FontSize = tight ? 8 : 9.5, FontWeight = today ? FontWeights.Bold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = today ? new SolidColorBrush(CalCardColor) : Brushes.White };
            var cell = new Grid();
            if (today) cell.Children.Add(new Ellipse { Width = tight ? 13 : 16, Height = tight ? 13 : 16, Fill = Brushes.White });
            cell.Children.Add(t);
            if (busy && !today) cell.Children.Add(new Ellipse { Width = 3, Height = 3, Fill = White(0xCC), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center });
            Grid.SetRow(cell, i / 7 + 1);
            Grid.SetColumn(cell, i % 7);
            g.Children.Add(cell);
        }
        return g;
    }

    /// <summary>Calendário "mês" at 2×1 and wide: this week, today circled, a dot on days with something.</summary>
    private UIElement WeekStrip()
    {
        var monday = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 7; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var day = monday.AddDays(i);
            bool today = day == DateTime.Today, busy = _calendar.On(day).Count > 0;
            var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var name = Small(day.ToString("ddd", Loc.Culture)[..1].ToUpper(), 8.5, 0x99);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            col.Children.Add(name);
            var num = new Grid { Width = 20, Height = 20 };
            if (today) num.Children.Add(new Ellipse { Fill = Brushes.White });
            num.Children.Add(new TextBlock { Text = day.Day.ToString(), FontSize = 11, FontWeight = FontWeights.Bold, Foreground = today ? new SolidColorBrush(CalCardColor) : Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            col.Children.Add(num);
            col.Children.Add(new Ellipse { Width = 4, Height = 4, Margin = new Thickness(0, 2, 0, 0), Fill = busy ? White(0xDD) : Brushes.Transparent });
            Grid.SetColumn(col, i);
            g.Children.Add(col);
        }
        return g;
    }
}
