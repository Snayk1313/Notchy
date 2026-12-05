using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// 3.0: the Monitor widget (CPU, GPU and RAM) in three looks — rings (the default), bars and a chart of the last
/// minute — and its page with the three side by side. Read once a second, only while the widget or the page is seen.
/// </summary>
public partial class MainWindow
{
    private static readonly Color MonitorColor = Color.FromRgb(0x5E, 0x87, 0xB5);
    private static readonly Color[] MonColors = { Color.FromRgb(0x5C, 0xB8, 0xFF), Color.FromRgb(0x7B, 0xE0, 0x8A), Color.FromRgb(0xC7, 0x92, 0xFF) };
    private static readonly string[] MonNames = { "CPU", "GPU", "RAM" };
    private const int MonHistory = 60;

    private SystemMonitor? _mon;
    private MonitorReading? _monNow;
    private readonly List<double>[] _monHist = { new(), new(), new() };
    private DispatcherTimer? _monTimer;
    private bool _monBusy;
    private Grid? _monPanel;
    private string _monKey = "";
    private readonly List<Action> _monCardUpdate = new(), _monPageUpdate = new();
    private FrameworkElement? _monPage;

    private void InitMonitor()
    {
        var c = Card("monitor");
        _monPanel = new Grid { Margin = new Thickness(0, 22, 0, 0) };
        c.Body.Children.Add(_monPanel);
        _monTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _monTimer.Tick += (_, _) => MonitorTick();
        _monTimer.Start();
    }

    private void OpenMonitorPage() => OpenSubPage(Loc.T("mon.page"), MonitorPage);

    /// <summary>Once a second: a reading (off the UI thread), only with the widget or its page in sight.</summary>
    private void MonitorTick()
    {
        bool page = _monPage != null && _subOpen && _subPage.Children.Count > 0 && _subPage.Children[^1] == _monPage;
        if (!page && _monPage != null) { _monPage = null; _monPageUpdate.Clear(); }
        bool card = _state == IslandState.Expanded && _tab == Tab.Home && !_subOpen && Card("monitor").Button.IsVisible;
        if (!(page || card) || _monBusy) return;
        _monBusy = true;
        Task.Run(() => (_mon ??= new SystemMonitor()).Sample()).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            _monBusy = false;
            if (!t.IsCompletedSuccessfully) { App.Log(t.Exception); return; }
            if (t.Result == null) return; // (the very first one: too soon after setting up)
            _monNow = t.Result;
            for (int k = 0; k < 3; k++)
            {
                _monHist[k].Add(MonValue(k));
                if (_monHist[k].Count > MonHistory) _monHist[k].RemoveAt(0);
            }
            foreach (var u in _monCardUpdate) u();
            foreach (var u in _monPageUpdate) u();
        }));
    }

    // ---- the numbers

    private double MonValue(int k) => _monNow == null ? 0 : k switch { 0 => _monNow.Cpu, 1 => _monNow.Gpu, _ => _monNow.RamPercent };
    private string MonPct(int k) => _monNow == null ? "—" : $"{Math.Round(MonValue(k))}%";
    private string? MonTemp() => _monNow?.GpuTemp is double t ? $"{Math.Round(t)}°" : null;
    private string Gb(double v) => v.ToString("0.0", Loc.Culture);

    /// <summary>The line under a component: its name, the GPU's temperature first, the RAM's GB.</summary>
    private string MonDetail(int k) => k switch
    {
        0 => SystemMonitor.Short(_mon?.CpuName ?? ""),
        1 => (MonTemp() is { } t ? t + " · " : "") + SystemMonitor.Short(_mon?.GpuName ?? ""),
        _ => _monNow == null ? "" : $"{Gb(_monNow.RamUsedGb)} / {Gb(_mon?.RamTotalGb ?? 0)} GB"
    };

    // ---- the widget

    /// <summary>Lays the widget out for its size and look (again only when one of them changed), then its numbers.</summary>
    private void UpdateMonitorCard()
    {
        if (_monPanel == null || Spec("monitor") is not { } spec) return;
        double w = spec.W * CellW + (spec.W - 1) * WGap - 24, h = spec.H * CellH + (spec.H - 1) * WGap - 20 - 22;
        string key = $"{spec.W}{spec.H}{spec.V}{w:0}{h:0}";
        if (key != _monKey)
        {
            _monKey = key;
            _monCardUpdate.Clear();
            _monPanel.Children.Clear();
            _monPanel.Children.Add(spec.V switch { 1 => MonBars(spec, w, h), 2 => MonCharts(spec, w, h), _ => MonRings(spec, w, h) });
        }
        foreach (var u in _monCardUpdate) u();
    }

    private UIElement MonRings(WidgetSpec spec, double w, double h)
    {
        var size = SizeOf(spec);
        if (size is WSize.Small or WSize.Big)
        {
            // the three one inside the other (CPU outside); 2×2: the numbers beside them
            double sz = Math.Min(h, size == WSize.Big ? 112 : w);
            var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center, LastChildFill = true };
            var nested = Nested(sz);
            DockPanel.SetDock(nested, Dock.Left);
            row.Children.Add(nested);
            if (size == WSize.Big)
            {
                var legend = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                for (int k = 0; k < 3; k++)
                {
                    int kk = k;
                    var pct = new TextBlock { FontWeight = FontWeights.Bold, Margin = new Thickness(4, 0, 0, 0) };
                    var line = new StackPanel { Orientation = Orientation.Horizontal, Children = { Dot(k), new TextBlock { Text = MonNames[k], Foreground = Brushes.White, FontSize = 10.5, Margin = new Thickness(5, 0, 0, 0) } } };
                    pct.FontSize = 10.5;
                    pct.Foreground = Brushes.White;
                    line.Children.Add(pct);
                    var detail = Small("", 8.5, 0x99);
                    detail.Margin = new Thickness(11, 0, 0, 7);
                    legend.Children.Add(line);
                    legend.Children.Add(detail);
                    _monCardUpdate.Add(() => { pct.Text = MonPct(kk); detail.Text = MonDetail(kk); });
                }
                row.Children.Add(legend);
            }
            return row;
        }
        if (size == WSize.Tall)
        {
            // one under the other, the name beside each
            double sz = Math.Min(46, h / 3 - 6);
            var col = new UniformGrid4(3, rows: true);
            for (int k = 0; k < 3; k++)
            {
                int kk = k;
                var (ring, set) = MonRing(sz, 4.5, MonColors[k], sz / 4.2);
                var name = new TextBlock { Text = MonNames[k], FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
                var temp = Small("", 8.5, 0x99);
                var item = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { ring, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Children = { name, temp } } } };
                col.Add(item);
                _monCardUpdate.Add(() => { set(MonValue(kk), MonPct(kk), null); temp.Text = kk == 1 ? MonTemp() ?? "" : ""; temp.Visibility = temp.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; });
            }
            return col.Grid;
        }
        // side by side: 2×1 the name under each ring; wide, the name and the detail beside it
        bool wide = size == WSize.Wide;
        double s = Math.Min(h - (wide ? 4 : 14), wide ? 62 : 50);
        var line3 = new UniformGrid4(3);
        for (int k = 0; k < 3; k++)
        {
            int kk = k;
            var (ring, set) = MonRing(s, s > 55 ? 5.5 : 4.5, MonColors[k], s / 4.4);
            if (wide)
            {
                var name = new TextBlock { Text = MonNames[k], FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
                var detail = Small("", 8.5, 0x99);
                var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Children = { name, detail } };
                var item = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                DockPanel.SetDock(ring, Dock.Left);
                item.Children.Add(ring);
                item.Children.Add(texts);
                line3.Add(item);
                _monCardUpdate.Add(() => { set(MonValue(kk), MonPct(kk), null); detail.Text = MonDetail(kk); });
            }
            else
            {
                var name = Small(MonNames[k], 8.5, 0x99);
                name.HorizontalAlignment = HorizontalAlignment.Center;
                ring.HorizontalAlignment = HorizontalAlignment.Center;
                line3.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { ring, name } });
                _monCardUpdate.Add(() => set(MonValue(kk), MonPct(kk), kk == 1 ? MonTemp() : null));
            }
        }
        return line3.Grid;
    }

    private UIElement MonBars(WidgetSpec spec, double w, double h)
    {
        var size = SizeOf(spec);
        bool wide = size == WSize.Wide, big = size is WSize.Big or WSize.Wide, tall = spec.H > 1;
        var holder = new UniformGrid4(3, rows: !wide);
        if (!tall && !wide) holder.Grid.VerticalAlignment = VerticalAlignment.Bottom;
        for (int k = 0; k < 3; k++)
        {
            int kk = k;
            var name = new TextBlock { Text = MonNames[k], FontSize = size == WSize.Small ? 8.5 : 10, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Bottom };
            var pct = new TextBlock { FontSize = big ? 13 : size == WSize.Small ? 9 : 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right };
            var detail = Small("", 8.5, 0x99);
            detail.VerticalAlignment = VerticalAlignment.Bottom;
            detail.Margin = new Thickness(5, 0, 5, 1);
            var head = new DockPanel();
            DockPanel.SetDock(name, Dock.Left);
            DockPanel.SetDock(pct, Dock.Right);
            head.Children.Add(name);
            head.Children.Add(pct);
            if (spec.W > 1) head.Children.Add(detail);
            var (track, set) = MonTrack(big ? 6 : 4, MonColors[k]);
            track.Margin = new Thickness(0, 3, 0, 0);
            var below = Small("", 8.5, 0x99);
            var item = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = wide ? new Thickness(0, 0, 14, 0) : new Thickness(0, tall ? 0 : 2, 0, 0), Children = { head, track } };
            if (spec.W == 1 && tall && k > 0) item.Children.Add(below); // (1 wide and tall: the temperature, the GB under the bar)
            holder.Add(item);
            _monCardUpdate.Add(() =>
            {
                pct.Text = MonPct(kk);
                set(MonValue(kk));
                detail.Text = MonDetail(kk);
                below.Text = kk == 1 ? MonTemp() ?? "" : _monNow == null ? "" : Gb(_monNow.RamUsedGb) + " GB";
            });
        }
        return holder.Grid;
    }

    private UIElement MonCharts(WidgetSpec spec, double w, double h)
    {
        var size = SizeOf(spec);
        if (size == WSize.Small)
        {
            // the CPU alone
            var pct = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
            var head = new DockPanel { Children = { new TextBlock { Text = "CPU", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White } } };
            DockPanel.SetDock(pct, Dock.Right);
            head.Children.Insert(0, pct);
            var (chart, draw) = MonChart(w, h - 18, new[] { 0 });
            chart.VerticalAlignment = VerticalAlignment.Bottom;
            _monCardUpdate.Add(() => { pct.Text = MonPct(0); draw(); });
            return new Grid { Children = { head, chart } };
        }
        if (size is WSize.Tall or WSize.Wide)
        {
            // a small chart for each
            bool wide = size == WSize.Wide;
            var holder = new UniformGrid4(3, rows: !wide);
            double cw = wide ? (w - 28) / 3 : w, ch = wide ? h - 18 : h / 3 - 20;
            for (int k = 0; k < 3; k++)
            {
                int kk = k;
                var pct = new TextBlock { FontSize = wide ? 12 : 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right };
                var name = new TextBlock { Text = MonNames[k], FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Bottom };
                var detail = Small("", 8.5, 0x99);
                detail.Margin = new Thickness(5, 0, 5, 1);
                detail.VerticalAlignment = VerticalAlignment.Bottom;
                var head = new DockPanel();
                DockPanel.SetDock(name, Dock.Left);
                DockPanel.SetDock(pct, Dock.Right);
                head.Children.Add(name);
                head.Children.Add(pct);
                if (wide && k > 0) head.Children.Add(detail);
                var (chart, draw) = MonChart(cw, ch, new[] { k });
                var item = new StackPanel { VerticalAlignment = wide ? VerticalAlignment.Bottom : VerticalAlignment.Center, Margin = wide ? new Thickness(0, 0, 14, 0) : new Thickness(0), Children = { head, chart } };
                holder.Add(item);
                _monCardUpdate.Add(() => { pct.Text = MonPct(kk); detail.Text = MonDetail(kk); draw(); });
            }
            return holder.Grid;
        }
        // 2×1 and 2×2: the numbers, then the three lines together
        var nums = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        var texts = new TextBlock[3];
        for (int k = 0; k < 3; k++)
        {
            texts[k] = new TextBlock { FontSize = size == WSize.Big ? 11 : 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(4, 0, 10, 0) };
            nums.Children.Add(Dot(k));
            nums.Children.Add(texts[k]);
        }
        var (lines, drawAll) = MonChart(w, h - 18, new[] { 2, 1, 0 });
        lines.VerticalAlignment = VerticalAlignment.Bottom;
        _monCardUpdate.Add(() =>
        {
            for (int k = 0; k < 3; k++) texts[k].Text = MonPct(k) + (k == 1 && size == WSize.Big && MonTemp() is { } t ? "  " + t : "");
            drawAll();
        });
        return new Grid { Children = { nums, lines } };
    }

    // ---- the page: CPU, GPU and RAM side by side, a minute of each

    private FrameworkElement MonitorPage()
    {
        _monPageUpdate.Clear();
        double h = (OnSide ? SidePageHeight : TopPageHeight) - 8;
        var grid = new Grid { Height = h, Width = 440 };
        double colW = (440 - 16) / 3.0, innerW = colW - 20;
        for (int k = 0; k < 3; k++)
        {
            int kk = k;
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var name = new TextBlock { Text = MonNames[k], FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(5, 0, 0, 0) };
            var model = Small("", 8.5, 0x99);
            model.HorizontalAlignment = HorizontalAlignment.Right;
            model.Margin = new Thickness(6, 0, 0, 0);
            var head = new DockPanel { Children = { Dot(k), name, model } };
            DockPanel.SetDock(head.Children[0], Dock.Left);
            DockPanel.SetDock(name, Dock.Left);
            var pct = new TextBlock { FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
            var temp = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = White(0xB3), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
            var number = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4), Children = { pct, temp } };
            // under the chart: the CPU's threads, the GPU's memory, the RAM in GB
            FrameworkElement extra;
            Action extraSet;
            if (k == 0)
            {
                var label = Small("", 8.5, 0x99);
                var (threads, set) = MonThreads(innerW);
                extra = new StackPanel { Children = { label, threads } };
                extraSet = () => { label.Text = Loc.F("mon.threads", _monNow?.Cores.Length ?? Environment.ProcessorCount); set(); };
            }
            else
            {
                var label = Small("", 8.5, 0x99);
                var (track, set) = MonTrack(5, MonColors[k]);
                track.Margin = new Thickness(0, 4, 0, 0);
                extra = new StackPanel { Children = { label, track } };
                extraSet = () =>
                {
                    if (_monNow == null || _mon == null) return;
                    label.Text = kk == 1 ? Loc.F("mon.vram", Gb(_monNow.VramUsedGb), Gb(_mon.VramTotalGb)) : Loc.F("mon.ram", Gb(_monNow.RamUsedGb), Gb(_mon.RamTotalGb));
                    set(kk == 1 ? (_mon.VramTotalGb > 0 ? _monNow.VramUsedGb / _mon.VramTotalGb * 100 : 0) : _monNow.RamPercent);
                };
            }
            extra.Margin = new Thickness(0, 6, 0, 0);
            double chartH = h - 18 - 16 - 32 - (k == 0 ? 42 : 26);
            var (chart, draw) = MonChart(innerW, Math.Max(20, chartH), new[] { k });
            var stack = new DockPanel { LastChildFill = false };
            foreach (var (el, dock) in new (FrameworkElement, Dock)[] { (head, Dock.Top), (number, Dock.Top), (extra, Dock.Bottom), (chart, Dock.Bottom) })
            {
                DockPanel.SetDock(el, dock);
                stack.Children.Add(el);
            }
            var col = new Border { Background = White(0x0C), CornerRadius = new CornerRadius(14), Padding = new Thickness(10, 9, 10, 9), Margin = new Thickness(k == 0 ? 0 : 4, 0, k == 2 ? 0 : 4, 0), Child = stack };
            Grid.SetColumn(col, k);
            grid.Children.Add(col);
            _monPageUpdate.Add(() =>
            {
                model.Text = kk switch { 0 => SystemMonitor.Short(_mon?.CpuName ?? ""), 1 => SystemMonitor.Short(_mon?.GpuName ?? ""), _ => _mon == null ? "" : $"{Math.Round(_mon.RamTotalGb)} GB" };
                pct.Text = MonPct(kk);
                temp.Text = kk == 1 && MonTemp() is { } t ? " · " + t : "";
                extraSet();
                draw();
            });
        }
        _monPage = grid;
        foreach (var u in _monPageUpdate) u();
        return grid;
    }

    // ---- pieces

    private static Ellipse Dot(int k) => new() { Width = 6, Height = 6, Fill = new SolidColorBrush(MonColors[k]), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A ring of a share, the number (and a second line) in the middle.</summary>
    private static (Grid ring, Action<double, string?, string?> set) MonRing(double size, double stroke, Color color, double font)
    {
        var g = new Grid { Width = size, Height = size };
        g.Children.Add(new Ellipse { Stroke = new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255)), StrokeThickness = stroke });
        var arc = new Path { Stroke = new SolidColorBrush(color), StrokeThickness = stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        g.Children.Add(arc);
        var top = new TextBlock { FontSize = font, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
        var under = new TextBlock { FontSize = Math.Max(7, font * 0.66), Foreground = new SolidColorBrush(Color.FromArgb(0xB3, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center };
        g.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Children = { top, under } });
        return (g, (p, a, b) =>
        {
            arc.Data = ArcGeometry(size / 2, size / 2 - stroke / 2, Math.Clamp(p / 100, 0.001, 1));
            top.Text = a ?? "";
            top.Visibility = a == null ? Visibility.Collapsed : Visibility.Visible;
            under.Text = b ?? "";
            under.Visibility = b == null ? Visibility.Collapsed : Visibility.Visible;
        });
    }

    /// <summary>Three rings one inside the other: CPU outside, then GPU, RAM inside.</summary>
    private Grid Nested(double size)
    {
        double stroke = Math.Max(4, size * 0.085), gap = stroke * 0.45;
        var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        for (int k = 0; k < 3; k++)
        {
            int kk = k;
            var (ring, set) = MonRing(size - k * 2 * (stroke + gap), stroke, MonColors[k], 1);
            ring.HorizontalAlignment = HorizontalAlignment.Center;
            ring.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(ring);
            _monCardUpdate.Add(() => set(MonValue(kk), null, null));
        }
        return g;
    }

    /// <summary>A thin bar of a share.</summary>
    private static (Grid track, Action<double> set) MonTrack(double height, Color color)
    {
        // (two columns sharing the width: right from the first reading, before anything is measured)
        var g = new Grid { Height = height };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100, GridUnitType.Star) });
        var back = new Border { CornerRadius = new CornerRadius(height / 2), Background = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)) };
        Grid.SetColumnSpan(back, 2);
        g.Children.Add(back);
        g.Children.Add(new Border { CornerRadius = new CornerRadius(height / 2), Background = new SolidColorBrush(color) });
        return (g, p =>
        {
            p = Math.Clamp(p, 0, 100);
            g.ColumnDefinitions[0].Width = new GridLength(p, GridUnitType.Star);
            g.ColumnDefinitions[1].Width = new GridLength(100 - p, GridUnitType.Star);
        });
    }

    /// <summary>The last minute as lines, the newest on the right (one alone gets a soft fill under it).</summary>
    private (FrameworkElement chart, Action draw) MonChart(double w, double h, int[] keys)
    {
        var g = new Grid { Width = Math.Max(1, w), Height = Math.Max(1, h), ClipToBounds = true };
        g.Children.Add(new Rectangle { Height = 1, VerticalAlignment = VerticalAlignment.Center, Fill = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)) });
        var paths = keys.Select(k =>
        {
            var c = MonColors[k];
            var p = new Path { Stroke = new SolidColorBrush(c), StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, Fill = keys.Length == 1 ? new SolidColorBrush(Color.FromArgb(0x2E, c.R, c.G, c.B)) : null };
            g.Children.Add(p);
            return (k, p);
        }).ToList();
        return (g, () =>
        {
            foreach (var (k, p) in paths) p.Data = ChartGeometry(_monHist[k], g.Width, g.Height, keys.Length == 1);
        });
    }

    private static Geometry ChartGeometry(List<double> values, double w, double h, bool closed)
    {
        if (values.Count < 2) return Geometry.Empty;
        double step = w / (MonHistory - 1);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            double x0 = w - (values.Count - 1) * step;
            ctx.BeginFigure(new Point(x0, closed ? h : h - values[0] / 100 * h), closed, false);
            for (int i = 0; i < values.Count; i++) ctx.LineTo(new Point(x0 + i * step, h - values[i] / 100 * (h - 2) - 1), !(closed && i == 0), true); // (filled: no line up its left edge)
            if (closed) ctx.LineTo(new Point(w, h), false, false);
        }
        geo.Freeze();
        return geo;
    }

    /// <summary>The CPU's threads as tiny bars (two or three rows).</summary>
    private (FrameworkElement grid, Action set) MonThreads(double width)
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        var fills = new List<Border>();
        int built = -1;
        return (g, () =>
        {
            int n = _monNow?.Cores.Length ?? 0;
            if (n != built)
            {
                built = n;
                g.Children.Clear();
                g.ColumnDefinitions.Clear();
                g.RowDefinitions.Clear();
                fills.Clear();
                int rows = n <= 24 ? 2 : n <= 48 ? 3 : 4, cols = Math.Max(1, (n + rows - 1) / rows);
                for (int c = 0; c < cols; c++) g.ColumnDefinitions.Add(new ColumnDefinition());
                for (int r = 0; r < rows; r++) g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rows == 2 ? 11 : 8) });
                for (int i = 0; i < n; i++)
                {
                    var fill = new Border { CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(MonColors[0]), VerticalAlignment = VerticalAlignment.Bottom };
                    var cell = new Grid { Margin = new Thickness(1, 1, 1, 1), Background = new SolidColorBrush(Color.FromArgb(0x1C, 255, 255, 255)), Children = { fill } };
                    Grid.SetColumn(cell, i % cols);
                    Grid.SetRow(cell, i / cols);
                    g.Children.Add(cell);
                    fills.Add(fill);
                }
            }
            for (int i = 0; i < fills.Count && _monNow != null; i++)
                fills[i].Height = Math.Max(1, (g.RowDefinitions[0].Height.Value - 2) * _monNow.Cores[i] / 100);
        });
    }
}
