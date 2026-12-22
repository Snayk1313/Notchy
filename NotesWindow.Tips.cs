using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The window's own button tips, drawn in the window (Windows' tooltips got stuck here: the content lives in a child
/// window). The first shows after half a second still; moving to the next button it slides there at once; leaving the
/// button, clicking or leaving the window hides it.
/// </summary>
public sealed partial class NotesWindow
{
    private static readonly DependencyProperty TipProperty = DependencyProperty.RegisterAttached("NotesTip", typeof(string), typeof(NotesWindow), new PropertyMetadata(null));

    private static void SetTip(UIElement e, string? text) => e.SetValue(TipProperty, string.IsNullOrEmpty(text) ? null : text);

    internal static string? TipOf(DependencyObject? e) => e?.GetValue(TipProperty) as string;

    private readonly Canvas _tipLayer = new() { IsHitTestVisible = false };
    private readonly DispatcherTimer _tipWait = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Border? _tip;
    private TextBlock? _tipText, _tipKey;
    private FrameworkElement? _tipFor;
    private bool _tipShown, _tipClicked;
    private DateTime _tipGone;

    private void SetupTips(Grid grid)
    {
        Grid.SetRowSpan(_tipLayer, 2);
        grid.Children.Add(_tipLayer);
        _root.PreviewMouseMove += (_, _) => TipTrack();
        _root.MouseLeave += (_, _) => { _tipFor = null; _tipWait.Stop(); TipHide(); };
        _root.PreviewMouseDown += (_, _) => { _tipWait.Stop(); _tipClicked = true; TipHide(); };
        _tipWait.Tick += (_, _) => { _tipWait.Stop(); if (_tipFor != null) TipShow(); };
    }

    private FrameworkElement? TipOwner(DependencyObject? d)
    {
        for (; d != null && d != _root; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is FrameworkElement fe && fe.GetValue(TipProperty) is string) return fe;
        return null;
    }

    private void TipTrack()
    {
        var over = TipOwner(Mouse.DirectlyOver as DependencyObject);
        if (over == _tipFor) return;
        _tipFor = over;
        _tipClicked = false;
        _tipWait.Stop();
        if (over == null) { TipHide(); return; }
        // one tip just seen: the next follows at once
        if (_tipShown || (DateTime.UtcNow - _tipGone).TotalMilliseconds < 450) TipShow();
        else _tipWait.Start();
    }

    private void TipShow()
    {
        if (_tipFor is not { IsVisible: true } owner || _tipClicked || owner.GetValue(TipProperty) is not string text) return;
        if (_tip == null)
        {
            _tipText = new TextBlock { FontSize = 11.5, Foreground = T1, VerticalAlignment = VerticalAlignment.Center };
            _tipKey = new TextBlock { FontSize = 10.5, Foreground = Frozen(Color.FromRgb(0xF6, 0xB8, 0xFF)), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            _tip = new Border
            {
                Background = Frozen(Color.FromArgb(0xF0, 0x1C, 0x1A, 0x22)), BorderBrush = Frozen(Color.FromArgb(0x33, Accent.R, Accent.G, Accent.B)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 5, 9, 5), Opacity = 0,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _tipText, _tipKey } },
                RenderTransform = new TranslateTransform(),
            };
            _tipLayer.Children.Add(_tip);
        }
        // "Negrito (Ctrl+B)": the keys apart, in the accent
        int k = text.LastIndexOf(" (", StringComparison.Ordinal);
        bool keys = k > 0 && text.EndsWith(')');
        _tipText!.Text = keys ? text[..k] : text;
        _tipKey!.Text = keys ? text[(k + 2)..^1] : "";
        _tipKey.Visibility = keys ? Visibility.Visible : Visibility.Collapsed;
        _tipLayer.UpdateLayout(); // (its real size, with the window's font: a measure apart came out a few pixels short)
        var size = _tip.RenderSize;
        var at = owner.TranslatePoint(new Point(owner.ActualWidth / 2, owner.ActualHeight + 6), _tipLayer);
        double x = Math.Clamp(at.X - size.Width / 2, 8, Math.Max(8, _tipLayer.ActualWidth - size.Width - 10));
        double y = at.Y + size.Height > _tipLayer.ActualHeight - 4 ? owner.TranslatePoint(new Point(0, -size.Height - 6), _tipLayer).Y : at.Y;
        var span = TimeSpan.FromMilliseconds(150);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (_tipShown)
        {
            // from the last button to this one
            _tip.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(x, span) { EasingFunction = ease });
            _tip.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(y, span) { EasingFunction = ease });
        }
        else
        {
            _tip.BeginAnimation(Canvas.LeftProperty, null);
            _tip.BeginAnimation(Canvas.TopProperty, null);
            Canvas.SetLeft(_tip, x);
            Canvas.SetTop(_tip, y);
            ((TranslateTransform)_tip.RenderTransform).BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-3, 0, span) { EasingFunction = ease });
        }
        _tip.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        _tipShown = true;
    }

#if DEBUG
    /// <summary>Tests: the tip of the n-th format button, as if the mouse stood on it.</summary>
    internal void TestTip(int n) { _tipFor = n < 0 ? _deleteBtn : (FrameworkElement)_format.Children[n]; _tipClicked = false; TipShow(); }
    internal string TestTipBox => _tip == null ? "" : $"x {Canvas.GetLeft(_tip):0} w {_tip.ActualWidth:0} camada {_tipLayer.ActualWidth:0} janela {ActualWidth:0}";
#endif

    private void TipHide()
    {
        if (!_tipShown || _tip == null) return;
        _tipShown = false;
        _tipGone = DateTime.UtcNow;
        _tip.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(100)));
    }
}
