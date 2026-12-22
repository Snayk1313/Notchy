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
/// 3.0: the home page's cards, chosen in "‹ Cards" (••• → Cards): up to 4 of them, in the order you drag them.
/// The four first ones live in the XAML; the new ones (Relógio, Calendário, Dispositivos, Copiados, Downloads) are
/// made here, the same shape, so the 3D tilt and the glow treat them all alike.
/// </summary>
public partial class MainWindow
{
    private sealed record HomeCard(string Id, string NameKey, string Glyph, Button Button, Border Card, Grid Body, Func<Color> Color, TextBlock? Big = null, TextBlock? Sub = null, TextBlock? Label = null);

    private readonly List<HomeCard> _homeCards = new();
    private const int MaxHomeCards = 4;

    private static readonly Color CalCardColor = Color.FromRgb(0xFF, 0x7A, 0x9A), DevCardColor = Color.FromRgb(0x4F, 0xD1, 0xC5);

    /// <summary>Before the glow and the tilt: they go over every card listed here.</summary>
    private void InitHomeCards()
    {
        _homeCards.Add(new("claude", "Claude", "✻", (Button)HomeClaudeCard.Parent, HomeClaudeCard, (Grid)HomeClaudeCard.Child, () => ClaudeColor));
        _homeCards.Add(new("music", "tab.music", "", (Button)HomeMusicCard.Parent, HomeMusicCard, (Grid)HomeMusicCard.Child, () => Bright(_musicAccent)));
        _homeCards.Add(new("focus", "tab.focus", "", (Button)HomeFocusCard.Parent, HomeFocusCard, (Grid)HomeFocusCard.Child, () => FocusColor));
        _homeCards.Add(new("weather", "weather.title", "", (Button)HomeWeatherCard.Parent, HomeWeatherCard, (Grid)HomeWeatherCard.Child, () => WeatherGlowColor(_weather.Current)));
        Extra("clock", "tab.clock", "", TimerColor, () => Go(Tab.Clock));
        Extra("calendar", "cal.title", "", CalCardColor, () => OpenCalendar(DateTime.Today));
        Extra("devices", "dev.title", "", DevCardColor, OpenDevicesPage);
        Extra("clip", "tab.clip", "", ClipColor, () => Go(Tab.Clip));
        Extra("downloads", "tab.downloads", "", DoneGreen, () => Go(Tab.Downloads));
        Extra("monitor", "mon.title", "\uE9D9", MonitorColor, OpenMonitorPage);
        Extra("notes", "tab.notes", "\uE70B", NotesColor, OpenNoteCard);

        void Go(Tab t) { _userTab = t; SelectTab(t, true); }
        InitCardActions();
        InitMonitor();
        InitNoteCard();
        foreach (var c in _homeCards) HookWidgetHold(c);

        void Extra(string id, string nameKey, string glyph, Color color, Action click)
        {
            var grid = new Grid();
            var label = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = White(0xD9), Margin = new Thickness(0, 0, 26, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            grid.Children.Add(label);
            grid.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 17, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 2, 0) });
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            var big = new TextBlock { FontSize = 24, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
            var sub = new TextBlock { FontSize = 10.5, Foreground = White(0xB3), TextTrimming = TextTrimming.CharacterEllipsis };
            texts.Children.Add(big);
            texts.Children.Add(sub);
            grid.Children.Add(texts);
            Color Dim(double k) => Color.FromRgb((byte)(color.R * k), (byte)(color.G * k), (byte)(color.B * k));
            var card = new Border { Height = 112, CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 10, 12, 10), Background = CardGradient(Dim(0.22), Dim(0.62)), Child = grid };
            var button = new Button { Style = (Style)FindResource("CardButton"), Content = card, Visibility = Visibility.Collapsed };
            button.Click += (_, _) => click();
            HomeTab.Children.Add(button);
            _homeCards.Add(new(id, nameKey, glyph, button, card, grid, () => color, big, sub, label));
        }
    }

    /// <summary>The ids shown, in order.</summary>
    private List<string> HomeOrder() => Widgets.Select(w => w.Id).ToList();

    /// <summary>The widgets where the grid puts them (MainWindow.Widgets.cs), then their texts.</summary>
    private void ArrangeHomeCards()
    {
        LayoutWidgets(animate: false);
        foreach (var c in _homeCards)
            if (c.Label != null) c.Label.Text = Loc.T(c.NameKey);
        UpdateExtraCards();
    }

    /// <summary>The new cards' numbers (with the home page's own live update).</summary>
    private void UpdateExtraCards()
    {
        var shown = HomeOrder();
        foreach (var c in _homeCards)
        {
            if (c.Big == null || c.Sub == null || !shown.Contains(c.Id)) continue;
            if (c.Id == "notes") { UpdateNoteCard(); continue; } // (MainWindow.NoteCard.cs)
            var (big, sub) = c.Id switch
            {
                "clock" => ClockCardText(),
                "calendar" => CalendarCardText(),
                "devices" => ("", ""), // (its own bars or rings: MainWindow.CardActions.cs)
                "monitor" => ("", ""), // (its own rings, bars or chart: MainWindow.Monitor.cs)
                "clip" => (_clip.Items.Count.ToString(), Loc.T("card.clip.empty")),
                "downloads" => ActiveTransfer is { Kind: TransferKind.Download } t ? (t.Progress is double p ? $"{p:P0}".Replace(" ", "") : "…", t.Name)
                    : _dlHistory.Entries.Count == 0 ? ("0", Loc.T("card.dl.none"))
                    : (_dlHistory.Entries.Count.ToString(), System.IO.Path.GetFileName(_dlHistory.Entries[0].Path)),
                _ => ("", "")
            };
            if (c.Big.Text != big) c.Big.Text = big;
            if (c.Sub.Text != sub) c.Sub.Text = sub;
        }
        UpdateClipChip();
        UpdateCardActions();
    }

    /// <summary>Relógio: the timer (running or paused), or the length a new one starts with and the next alarm.</summary>
    private (string big, string sub) ClockCardText()
    {
        if (Spec("clock")?.V == 1)
            return (DateTime.Now.ToString("HH:mm"), DateTime.Now.ToString("ddd, d MMM", Loc.Culture));
        if ((_clockSel ?? _clock.Soonest) is { } t)
            return (FormatTimer(t.Remaining), t.Name.Length > 0 ? t.Name : Loc.T(t.Running ? "card.clock.timer" : "clock.paused"));
        string big = FormatTimer(TimeSpan.FromMinutes(S.TimerMinutes));
        var alarm = NextAlarm()?.alarm ?? (_cardAlarm != null && _clock.Alarms.Contains(_cardAlarm) ? _cardAlarm : null);
        return alarm == null ? (big, Loc.T("card.clock.none")) : (big, Loc.F("card.clock.alarmat", $"{alarm.Hour:00}:{alarm.Minute:00}"));
    }

    /// <summary>Calendário: one of the next events (the wheel goes through them), its colour, and how long until it.</summary>
    private (string big, string sub) CalendarCardText()
    {
        var now = DateTime.Now;
        if (Spec("calendar") is { W: 1, H: 1 })
        {
            if (_calDot != null) _calDot.Visibility = Visibility.Collapsed;
            int today = _calendar.On(DateTime.Today).Count;
            return (DateTime.Today.Day.ToString(), DateTime.Today.ToString("ddd", Loc.Culture).TrimEnd('.') + (today > 0 ? $" · {today}" : ""));
        }
        var next = _calendar.After(now, 5);
        if (next.Count == 0) { if (_calDot != null) _calDot.Visibility = Visibility.Collapsed; _calDots?.Children.Clear(); return ("--", Loc.T("card.cal.none")); }
        _calIndex = ((_calIndex % next.Count) + next.Count) % next.Count;
        var (e, day) = next[_calIndex];
        string big = day.Date == now.Date
            ? (e.HasTime ? e.Start(day).ToString("HH:mm") : Loc.T("card.cal.today"))
            : day.ToString("ddd d", Loc.Culture).Replace(".", "");
        string when = "";
        if (day.Date == now.Date && e.HasTime && e.Start(day) > now)
        {
            var left = e.Start(day) - now;
            when = left.TotalMinutes < 60 ? Loc.F("card.cal.inmin", Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))) : Loc.F("card.cal.inh", (int)Math.Round(left.TotalHours));
        }
        else if (day.Date == now.Date.AddDays(1)) when = Loc.T("clock.strip.tomorrow");
        if (_calDot != null)
        {
            _calDot.Visibility = Visibility.Visible;
            _calDot.Fill = new SolidColorBrush(CalendarService.ColorOf(e));
        }
        if (_calDots != null)
        {
            _calDots.Children.Clear();
            if (next.Count > 1)
                for (int k = 0; k < next.Count; k++)
                    _calDots.Children.Add(new Ellipse { Width = 4, Height = 4, Margin = new Thickness(1.5, 0, 1.5, 0), Fill = k == _calIndex ? Brushes.White : White(0x55) });
        }
        return (big, when.Length > 0 ? $"{e.Name} · {when}" : e.Name);
    }

    /// <summary>Copiados: the copy the wheel is on (the last one at first), with its picture if it's an image.</summary>
    private void UpdateClipChip()
    {
        if (_clipChip == null) return;
        var items = _clip.Items;
        _clipChip.Visibility = items.Count == 0 || Spec("clip") is not { W: 2, H: 1 } ? Visibility.Collapsed : Visibility.Visible;
        if (_clipChip.Visibility != Visibility.Visible) { Card("clip").Sub!.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed; return; }
        Card("clip").Sub!.Visibility = Visibility.Collapsed;
        _clipIndex = ((_clipIndex % items.Count) + items.Count) % items.Count;
        var x = items[_clipIndex];
        _clipChipThumb!.Source = x.Thumb;
        if (x.Kind == ClipKind.Image && x.Thumb == null) _ = ShowWhenRead();
        async System.Threading.Tasks.Task ShowWhenRead()
        {
            if (await x.ReadThumb() != null) UpdateClipChip();
        }
        _clipChipThumb.Visibility = x.Kind == ClipKind.Image ? Visibility.Visible : Visibility.Collapsed;
        _clipChipText!.Text = x.Kind == ClipKind.Image ? $"{x.Width} × {x.Height}" : x.Text.ReplaceLineEndings(" ").Trim();
        _clipChipCount!.Text = $"{_clipIndex + 1}/{items.Count}";
    }

    // ---- "‹ Cards": a switch on each card; the ones shown first, dragged by ⠿ to reorder

    private void OpenHomeCardsPage() => OpenSubPage(Loc.T("cards.title"), HomeCardsPage);

    /// <summary>The widget whose sizes are showing in "‹ Widgets" (null: none open).</summary>
    private string? _openWidgetRow;

    /// <summary>"‹ Widgets": the ones on the home page (in order), then the others; a tap opens a widget's sizes and variations.</summary>
    private FrameworkElement HomeCardsPage()
    {
        var on = Widgets.Select(w => w.Id).ToList();
        var list = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        list.Children.Add(ListTop(Loc.F("cards.hint", on.Count), null));
        // one open at a time: a tap opens a widget's pictures under its line (and closes the one that was open), in place
        var rows = new Dictionary<string, (Border row, Action<bool, bool> look)>();
        Border? openBox = null;
        void Toggle(HomeCard c)
        {
            string? was = _openWidgetRow;
            _openWidgetRow = was == c.Id ? null : c.Id;
            if (was != null && rows.TryGetValue(was, out var old))
            {
                old.look(false, true);
                if (openBox != null) FoldWidgetChoices(list, openBox, open: false);
                openBox = null;
            }
            if (_openWidgetRow == null) return;
            var (row, look) = rows[c.Id];
            look(true, true);
            openBox = WidgetChoices(c);
            list.Children.Insert(list.Children.IndexOf(row) + 1, openBox);
            FoldWidgetChoices(list, openBox, open: true);
        }
        foreach (var c in on.Select(id => _homeCards.First(h => h.Id == id)).Concat(_homeCards.Where(h => !on.Contains(h.Id))))
        {
            var row = WidgetRow(c, on.Contains(c.Id), () => Toggle(c), out var look);
            rows[c.Id] = (row, look);
            list.Children.Add(row);
            if (_openWidgetRow != c.Id) continue;
            var choices = openBox = WidgetChoices(c);
            list.Children.Add(choices);
            // (the open widget's pictures scroll into sight)
            Dispatcher.BeginInvoke(() => choices.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        return Capped(list, PageContentHeight - 4);
    }

    private const double WidgetFoldMs = 320;

    /// <summary>
    /// A widget's pictures opening under its line (growing from nothing, the lines below moving down with it) or closing
    /// (shrinking back, then gone from the list).
    /// </summary>
    private void FoldWidgetChoices(Panel list, Border box, bool open)
    {
        var time = TimeSpan.FromMilliseconds(Dur(WidgetFoldMs));
        IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        box.ClipToBounds = true;
        double from = open ? 0 : box.ActualHeight, to = 0;
        if (open)
        {
            box.Measure(new Size(list.ActualWidth > 0 ? list.ActualWidth : WidgetPageWidth, double.PositiveInfinity));
            to = box.DesiredSize.Height - box.Margin.Top - box.Margin.Bottom;
        }
        box.BeginAnimation(HeightProperty, null);
        box.Height = to; // (the page measures where it ends; the animation starts from where it is)
        ResizeSubPage();
        var grow = new DoubleAnimation(from, to, time) { EasingFunction = ease };
        grow.Completed += (_, _) =>
        {
            if (!open) { list.Children.Remove(box); return; }
            if (!list.Children.Contains(box)) return;
            box.BeginAnimation(HeightProperty, null);
            box.Height = double.NaN;
            // what opened past the bottom glides into sight (its line staying in sight too)
            DependencyObject? up = box;
            while (up != null && up is not GlideScrollViewer) up = VisualTreeHelper.GetParent(up);
            if (up is not GlideScrollViewer sv) return;
            int at = list.Children.IndexOf(box);
            var line = at > 0 ? list.Children[at - 1] : box;
            double over = box.TranslatePoint(new Point(0, box.ActualHeight + box.Margin.Bottom), sv).Y - sv.ViewportHeight;
            double lineTop = line.TranslatePoint(new Point(), sv).Y;
            if (over > 0.5) sv.GlideTo(sv.VerticalOffset + Math.Min(over, Math.Max(0, lineTop)));
        };
        box.BeginAnimation(HeightProperty, grow);
        // its bottom gap opens and closes with it (else the lines under it would jump by it)
        var gap = box.Margin;
        box.BeginAnimation(MarginProperty, new ThicknessAnimation(new Thickness(gap.Left, gap.Top, gap.Right, open ? 0 : gap.Bottom),
            new Thickness(gap.Left, gap.Top, gap.Right, open ? gap.Bottom : 0), time) { EasingFunction = ease });
        box.Child.BeginAnimation(OpacityProperty, new DoubleAnimation(open ? 0 : 1, open ? 1 : 0, TimeSpan.FromMilliseconds(Dur(open ? WidgetFoldMs : WidgetFoldMs * 0.6))));
    }

    private Border WidgetRow(HomeCard c, bool on, Action toggle, out Action<bool, bool> look)
    {
        var spec = Spec(c.Id);
        bool open = _openWidgetRow == c.Id;
        var g = new Grid { Height = 26 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var color = c.Color();
        var dot = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(6), Background = CardGradient(Color.FromArgb(0xFF, (byte)(color.R * 0.4), (byte)(color.G * 0.4), (byte)(color.B * 0.4)), color),
            Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = c.Glyph, FontFamily = c.Glyph == "✻" ? new FontFamily("Segoe UI Symbol") : (FontFamily)FindResource("IconFont"), FontSize = 10, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        var name = new TextBlock { Text = Loc.T(c.NameKey), FontSize = 12.5, Foreground = on ? Brushes.White : White(0x99), VerticalAlignment = VerticalAlignment.Center };
        var variants = WidgetVariants(c.Id);
        var info = new TextBlock { FontSize = 10.5, Foreground = White(0x88), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
            Text = spec == null ? Loc.T("widget.off") : $"{spec.W}×{spec.H}" + (variants.Length > 1 ? " · " + Loc.T(variants[spec.V]) : "") };
        var turn = new RotateTransform(open ? 180 : 0);
        var chevron = new TextBlock { Text = "\uE70D", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 9, Foreground = White(0x99), VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = turn };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(info, 2);
        Grid.SetColumn(chevron, 3);
        g.Children.Add(dot);
        g.Children.Add(name);
        g.Children.Add(info);
        g.Children.Add(chevron);
        var row = new Border { Child = g, CornerRadius = open ? new CornerRadius(10, 10, 0, 0) : new CornerRadius(10), Padding = new Thickness(8, 2, 10, 2), Margin = new Thickness(0, 0, 0, open ? 0 : 3),
            Background = open ? White(0x1C) : White(on ? (byte)0x0F : (byte)0x07) };
        row.MouseEnter += (_, _) => { if (_openWidgetRow != c.Id) row.Background = White(0x16); };
        row.MouseLeave += (_, _) => { if (_openWidgetRow != c.Id) row.Background = White(on ? (byte)0x0F : (byte)0x07); };
        HoldToPick(row, () => { var sp = Spec(c.Id); PickFromList(c, sp?.W ?? 2, sp?.H ?? 1, sp?.V ?? 0); });
        // open: joined to its pictures under it (square bottom corners, no gap), lighter, its arrow turned up
        look = (opening, animate) =>
        {
            var time = TimeSpan.FromMilliseconds(Dur(animate ? WidgetFoldMs : 0));
            IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(opening ? 180 : 0, time) { EasingFunction = ease });
            row.Background = opening ? White(0x1C) : White(row.IsMouseOver ? (byte)0x16 : on ? (byte)0x0F : (byte)0x07);
            // (closing: it stays joined until its pictures are gone)
            row.BeginAnimation(MarginProperty, new ThicknessAnimation(new Thickness(0, 0, 0, opening ? 0 : 3), time) { EasingFunction = ease });
            if (opening) row.CornerRadius = new CornerRadius(10, 10, 0, 0);
            else if (!animate) row.CornerRadius = new CornerRadius(10);
            else AfterMs(Dur(WidgetFoldMs), () => { if (_openWidgetRow != c.Id) row.CornerRadius = new CornerRadius(10); });
        };
        Tap(row, toggle);
        return row;
    }

    /// <summary>A widget's sizes as little pictures, per variation; the one in use outlined. A tap uses it (or adds the widget).</summary>
    private Border WidgetChoices(HomeCard c)
    {
        var spec = Spec(c.Id);
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var names = WidgetVariants(c.Id);
        for (int v = 0; v < names.Length; v++)
        {
            if (names.Length > 1)
                box.Children.Add(new TextBlock { Text = Loc.T(names[v]), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = White(0xD9), Margin = new Thickness(2, 6, 0, 4) });
            // two rows filling the width: 1×1 2×1 1×2 2×2, then 3×1 4×1 (as big as the wide row allows)
            double avail = WidgetPageWidth - 40;
            double k = Math.Min(0.56, (avail - 2 * 12) / (7 * CellW + 5 * WGap));
            foreach (var row in new[] { new[] { (1, 1), (2, 1), (1, 2), (2, 2) }, new[] { (3, 1), (4, 1) } })
            {
                double used = row.Sum(z => (z.Item1 * CellW + (z.Item1 - 1) * WGap) * k + 12);
                double extra = Math.Max(0, avail - used) / row.Length;
                var line = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                foreach (var (w, h) in row)
                {
                    double pw = (w * CellW + (w - 1) * WGap) * k;
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(pw + 12 + extra) });
                    bool now = spec != null && spec.W == w && spec.H == h && spec.V == v;
                    int vv = v;
                    var pic = WidgetThumb(c, w, h, v, k);
                    var label = new TextBlock { Text = $"{w}×{h}", FontSize = 9, Foreground = White(0xAA), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
                    var cell = new StackPanel();
                    cell.Children.Add(pic);
                    cell.Children.Add(label);
                    var choice = new Border { Child = cell, Padding = new Thickness(4), CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center,
                        BorderThickness = new Thickness(1.5), BorderBrush = now ? new SolidColorBrush(Color.FromRgb(0x9B, 0x8C, 0xFF)) : Brushes.Transparent,
                        Background = now ? new SolidColorBrush(Color.FromArgb(0x26, 0x9B, 0x8C, 0xFF)) : Brushes.Transparent };
                    choice.MouseEnter += (_, _) => { if (!now) choice.Background = White(0x12); };
                    choice.MouseLeave += (_, _) => { if (!now) choice.Background = Brushes.Transparent; };
                    Tap(choice, () =>
                    {
                        var s = Spec(c.Id);
                        if (s == null) Widgets.Add(s = new WidgetSpec { Id = c.Id });
                        s.W = w;
                        s.H = h;
                        s.V = vv;
                        if (!_widgetTestNoSave) S.Save();
                        LayoutWidgets(animate: true);
                        UpdateExtraCards();
                        OpenSubPage(Loc.T("cards.title"), HomeCardsPage, slide: 0);
                    });
                    HoldToPick(choice, () => PickFromList(c, w, h, vv)); // (held: carried to the home page)
                    Grid.SetColumn(choice, line.ColumnDefinitions.Count - 1);
                    line.Children.Add(choice);
                }
                box.Children.Add(line);
            }
        }
        if (spec != null && Widgets.Count > 1)
        {
            var remove = CardPill(Loc.T("widget.remove"), false);
            remove.HorizontalAlignment = HorizontalAlignment.Left;
            remove.Margin = new Thickness(2, 2, 0, 0);
            Tap(remove, () =>
            {
                Widgets.RemoveAll(w => w.Id == c.Id);
                if (!_widgetTestNoSave) S.Save();
                LayoutWidgets(animate: true);
                OpenSubPage(Loc.T("cards.title"), HomeCardsPage, slide: 0);
            });
            box.Children.Add(remove);
        }
        return new Border { Child = box, Background = White(0x1C), CornerRadius = new CornerRadius(0, 0, 12, 12), Padding = new Thickness(8, 2, 8, 6), Margin = new Thickness(0, 0, 0, 4) };
    }

    /// <summary>A small picture of a widget at a size: its colours, name, icon and number, with the extra a bigger size shows.</summary>
    private FrameworkElement WidgetThumb(HomeCard c, int w, int h, int v, double k = 0.36)
    {
        double pw = (w * CellW + (w - 1) * WGap) * k, ph = (h * CellH + (h - 1) * WGap) * k;
        var g = new Grid { Width = pw, Height = ph };
        g.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = c.Card.Background });
        var inside = new Grid { Margin = new Thickness(5, 4, 5, 4) };
        g.Children.Add(inside);
        bool small = w == 1 && h == 1;
        if (!small) inside.Children.Add(new TextBlock { Text = Loc.T(c.NameKey), FontSize = 6, FontWeight = FontWeights.SemiBold, Foreground = White(0xD9) });
        inside.Children.Add(new TextBlock { Text = c.Glyph, FontFamily = c.Glyph == "✻" ? new FontFamily("Segoe UI Symbol") : (FontFamily)FindResource("IconFont"), FontSize = small ? 9 : 7, Foreground = Brushes.White,
            HorizontalAlignment = small ? HorizontalAlignment.Center : HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, small ? 4 : 0, 0, 0) });
        inside.Children.Add(new TextBlock { Text = ThumbNumber(c, v), FontSize = small ? 10 : 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
            HorizontalAlignment = small ? HorizontalAlignment.Center : HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, small ? 3 : 0) });
        // what the bigger sizes add: lines (lists), rings or bars, drawn simply
        if (h == 2 || w >= 3)
        {
            var extra = new StackPanel { Orientation = w >= 3 ? Orientation.Horizontal : Orientation.Vertical, VerticalAlignment = h == 2 ? VerticalAlignment.Center : VerticalAlignment.Bottom,
                HorizontalAlignment = w >= 3 ? HorizontalAlignment.Right : HorizontalAlignment.Stretch, Margin = new Thickness(0, h == 2 ? 6 : 0, 0, h == 2 ? 8 : 1) };
            bool rings = c.Id == "devices" && v == 1;
            for (int i = 0; i < (w >= 3 ? w + 1 : 3); i++)
                extra.Children.Add(rings
                    ? new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Stroke = White(0xCC), StrokeThickness = 1.6, Margin = new Thickness(1.5) }
                    : new Border { Height = 2.5, Width = w >= 3 ? 14 : double.NaN, CornerRadius = new CornerRadius(1.2), Background = White(0x70), Margin = new Thickness(1.5, 2, 1.5, 2) });
            inside.Children.Add(extra);
        }
        return g;
    }

    private string ThumbNumber(HomeCard c, int v) => c.Id switch
    {
        "claude" => HomeClaudeBig.Text,
        "music" => "\u266A",
        "focus" => HomeFocusBig.Text,
        "weather" => HomeWeatherBig.Text,
        "clock" when v == 1 => DateTime.Now.ToString("HH:mm"),
        "devices" => _devices.Count > 0 ? _devices.Min(d => d.Percent) + "%" : "--",
        _ => c.Big?.Text ?? ""
    };

    /// <summary>A small on/off switch, the colour of the island's accent when on.</summary>
    private static Border Switch(bool on)
    {
        var knob = new Border { Width = 13, Height = 13, CornerRadius = new CornerRadius(6.5), Background = Brushes.White, HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(2) };
        return new Border { Width = 30, Height = 17, CornerRadius = new CornerRadius(8.5), Background = on ? new SolidColorBrush(Color.FromRgb(0x9B, 0x8C, 0xFF)) : White(0x33), Child = knob, VerticalAlignment = VerticalAlignment.Center };
    }

    private void SaveHomeCards(List<string> order)
    {
        var keep = Widgets.ToDictionary(w => w.Id);
        S.Widgets = order.Select(id => keep.TryGetValue(id, out var w) ? w : new WidgetSpec { Id = id }).ToList();
        S.HomeCards = order;
        S.Save();
        ArrangeHomeCards();
        ApplyGlowEffects();
    }
}
