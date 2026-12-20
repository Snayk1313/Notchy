using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Notchy;

/// <summary>The tool bar with no room for everything (a narrow window, the settings' panel open): what doesn't fit goes into "Mais".</summary>
public sealed partial class NotesWindow
{
    private DockPanel _toolRow = null!;
    private Border _tools = null!, _wrapHold = null!, _mdHold = null!, _moreBtn = null!;
    private readonly Dictionary<UIElement, double> _toolWidths = new();
    private List<Border> _away = new();

    private void SetupMore(Border bar, DockPanel tools)
    {
        _tools = bar;
        _toolRow = tools;
        // (in a holder: their own Visibility says whether they're for this file, the holder's whether they fit)
        tools.Children.Add(_wrapHold = new Border { Child = _wrapBtn });
        tools.Children.Add(_mdHold = new Border { Child = _mdBtn });
        _moreBtn = Btn("\uE712", null, Loc.T("notes.more"), ShowMore);
        _moreBtn.Visibility = Visibility.Collapsed;
        tools.Children.Add(_moreBtn);
        // one background under the mouse for all of them; on one that's on (bold here, the note pinned) it adds to its own
        bar.Child = null;
        bar.Child = NotesMotion.Glide(tools, tools.Children.OfType<Border>().Where(b => b != _wrapHold && b != _mdHold).Concat(_format.Children.OfType<Border>().Where(b => !IsLine(b))).Append(_wrapBtn).Append(_mdBtn),
            new Size(double.PositiveInfinity, double.PositiveInfinity), 12, b => b == _claudeBtn ? Color.FromArgb(0x2E, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B) : Color.FromArgb(0x18, 255, 255, 255));
        bar.SizeChanged += (_, _) => FitTools();
    }

    /// <summary>The note or a button changed: fitted again once their sizes are known.</summary>
    private void FitToolsSoon() => Dispatcher.BeginInvoke(FitTools, DispatcherPriority.Loaded);

    private void FitTools()
    {
        var all = new List<(Border Hold, Border Button)>();
        if (_format.Visibility == Visibility.Visible) all.AddRange(_format.Children.OfType<Border>().Select(b => (b, b)));
        if (_wrapBtn.Visibility == Visibility.Visible) all.Add((_wrapHold, _wrapBtn));
        if (_mdBtn.Visibility == Visibility.Visible) all.Add((_mdHold, _mdBtn));

        double room = _tools.ActualWidth - 20 - 1; // (the bar's side margins; a hair for rounding)
        foreach (UIElement right in _toolRow.Children)
            if (DockPanel.GetDock(right) == Dock.Right && right.Visibility == Visibility.Visible) room -= right.DesiredSize.Width;
        int fit = all.Count;
        if (all.Sum(t => WidthOf(t.Hold)) > room)
        {
            room -= WidthOf(_moreBtn);
            for (fit = 0; fit < all.Count && (room -= WidthOf(all[fit].Hold)) >= 0;) fit++;
            while (fit > 0 && IsLine(all[fit - 1].Button)) fit--;
        }
        for (int i = 0; i < all.Count; i++) all[i].Hold.Visibility = i < fit ? Visibility.Visible : Visibility.Collapsed;
        _away = all.Skip(fit).Select(t => t.Button).Where(b => !IsLine(b)).ToList();
        _moreBtn.Visibility = _away.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool IsLine(Border b) => b.Child == null;

    private double WidthOf(UIElement e)
    {
        if (_toolWidths.TryGetValue(e, out double w)) return w;
        var was = e.Visibility;
        e.Visibility = Visibility.Visible;
        e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        w = e.DesiredSize.Width;
        e.Visibility = was;
        return _toolWidths[e] = w;
    }

    private void ShowMore()
    {
        if (JustClosed()) return;
        var col = new StackPanel { MinWidth = 210 };
        var panel = NotesMenu.Panel(col);
        var pop = new Popup
        {
            PlacementTarget = _moreBtn, Placement = PlacementMode.Bottom, VerticalOffset = -2, HorizontalOffset = -12, AllowsTransparency = true, StaysOpen = false, Child = panel,
        };
        foreach (var b in _away)
        {
            // the button's own icon, tip ("Negrito (Ctrl+B)") and click
            string tip = b == _wrapBtn ? Loc.T("notes.wrap") : b == _mdBtn ? Loc.T("notes.tomd") : (string)b.GetValue(TipProperty);
            int at = tip.LastIndexOf(" (", StringComparison.Ordinal);
            string icon = ((Panel)b.Child).Children.OfType<TextBlock>().First().Text;
            string? keys = at > 0 ? tip[(at + 2)..^1] : b == _headBtn || b == _listBtn ? "›" : null;
            col.Children.Add(NotesMenu.Item(icon, at > 0 ? tip[..at] : tip, keys, () =>
            {
                pop.IsOpen = false;
                Dispatcher.BeginInvoke(() =>
                {
                    _popClosed = default; // (the lists' and titles' menus open in this one's place)
                    b.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
                });
            }, on: b != _mdBtn && b.Tag is true));
        }
        NotesMenu.Open(pop, () => _popClosed = DateTime.UtcNow);
#if DEBUG
        TestMenu = panel;
#endif
    }

#if DEBUG
    internal FrameworkElement? TestMenu;
    internal string TestAway => string.Join(", ", _away.Select(b => b == _wrapBtn ? "quebra" : b == _mdBtn ? "md" : (string)b.GetValue(TipProperty)));
    internal bool TestToolsFit => _toolRow is var d && d.Children.OfType<FrameworkElement>().Where(c => c.IsVisible && DockPanel.GetDock(c) != Dock.Right && c.ActualWidth > 0).All(c =>
        c.TranslatePoint(new Point(c.ActualWidth, 0), d).X <= _claudeBtn!.TranslatePoint(new Point(), d).X + 1 && c.ActualWidth + c.Margin.Left + c.Margin.Right >= c.DesiredSize.Width - 1);
    internal void TestMore() => ShowMore();
#endif
}
