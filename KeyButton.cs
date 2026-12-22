using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Notchy;

/// <summary>
/// A button drawn as a <see cref="Border"/> that the keyboard and screen readers reach too. The click is whatever listens to its
/// MouseLeftButtonUp; a mouse click never takes the keyboard from the text. Who moves between them: NotesWindow.Keys.cs and <see cref="NotesMenu.Key"/>.
/// </summary>
internal sealed class KeyButton : Border
{
    public KeyButton() => Reach(this);
    protected override AutomationPeer OnCreateAutomationPeer() => new KeyPeer(this);

    internal static void Reach(FrameworkElement e)
    {
        e.Focusable = true;
        e.FocusVisualStyle = null;
        KeyboardNavigation.SetIsTabStop(e, false);
    }

    /// <summary>As if clicked, with its sound.</summary>
    internal static void Click(FrameworkElement e)
    {
        SoundService.Play(Sfx.Click);
        e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
    }

    /// <summary>The buttons and text boxes inside, in order (a button's own insides don't count).</summary>
    internal static List<FrameworkElement> In(DependencyObject area)
    {
        var found = new List<FrameworkElement>();
        void Look(DependencyObject d)
        {
            if (d is UIElement { Visibility: not Visibility.Visible }) return;
            if (d is KeyButton or KeyHead or TextBox) { found.Add((FrameworkElement)d); return; }
            foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) Look(c);
        }
        Look(area);
        return found;
    }

    /// <summary>The outline's color when <see cref="Lit"/>.</summary>
    internal Brush LitBrush { get; init; } = NotesMenu.AccentBrush;

    private bool _lit;
    /// <summary>In a menu, the one the arrows are on: the look it has under the mouse, and an outline.</summary>
    internal bool Lit
    {
        get => _lit;
        set
        {
            if (_lit == value) return;
            _lit = value;
            RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = value ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });
            InvalidateVisual();
            if (!value) return;
            BringIntoView();
            if (AutomationPeer.ListenerExists(AutomationEvents.AutomationFocusChanged))
                UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.AutomationFocusChanged);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (!_lit || ActualWidth < 4 || ActualHeight < 4) return;
        double r = Math.Max(0, Math.Min(CornerRadius.TopLeft, ActualHeight / 2) - 0.5);
        dc.DrawRoundedRectangle(null, new Pen(LitBrush, 1), new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1), r, r);
    }
}

/// <summary>The same for a heading of the list (a tag's group).</summary>
internal sealed class KeyHead : DockPanel
{
    public KeyHead() => KeyButton.Reach(this);
    protected override AutomationPeer OnCreateAutomationPeer() => new KeyPeer(this);
}

/// <summary>What a screen reader hears: a button named by its tip ("Negrito") or by the words in it.</summary>
internal sealed class KeyPeer : FrameworkElementAutomationPeer, IInvokeProvider
{
    public KeyPeer(FrameworkElement owner) : base(owner) { }
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
    protected override string GetClassNameCore() => "Button";
    public override object? GetPattern(PatternInterface p) => p == PatternInterface.Invoke ? this : base.GetPattern(p);
    public void Invoke() => Owner.Dispatcher.BeginInvoke(() => KeyButton.Click((FrameworkElement)Owner));

    protected override string GetNameCore()
    {
        if (AutomationProperties.GetName(Owner) is { Length: > 0 } given) return given;
        if (NotesWindow.TipOf(Owner) is { } tip)
        {
            int keys = tip.LastIndexOf(" (", StringComparison.Ordinal);
            return keys > 0 ? tip[..keys] : tip;
        }
        var words = new List<string>();
        void Read(DependencyObject d)
        {
            if (d is TextBlock t) { if (t.Text.Length > 0 && t.Text[0] is < '\uE000' or > '\uF8FF') words.Add(t.Text); return; } // (icons are letters of the icon font)
            var parts = LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>();
            foreach (var c in d is DockPanel { LastChildFill: true } ? parts.Reverse() : parts) Read(c); // (its last part is the main one: "Nova nota", then "Ctrl+N")
        }
        Read(Owner);
        return string.Join(", ", words);
    }
}

/// <summary>
/// The thin outline around what has the keyboard: it slides to the next place in no time, and when keys come faster than that it is simply there
/// (never seen on two things at once). Where that is gets asked at every frame of the way: the list may be scrolling meanwhile.
/// </summary>
internal sealed class KeyRing : FrameworkElement
{
    internal readonly record struct Spot(Rect Box, double Radius, Rect? Clip = null);

    private static readonly DependencyProperty ClockProperty = DependencyProperty.Register("Clock", typeof(double), typeof(KeyRing), new FrameworkPropertyMetadata(Slide, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>The way takes this; the clock goes on a little (450 ms), so it stays with a list still scrolling or coming out.</summary>
    private const double Slide = 90;
    private static readonly CubicEase Out = new() { EasingMode = EasingMode.EaseOut };

    private Func<Spot?>? _where;
    private Spot _from, _shown, _to;
    private Color _shownInk;
    private bool _jump;

    public KeyRing() { IsHitTestVisible = false; Opacity = 0; }

    internal bool On => _where != null;
    internal Rect Shown => _shown.Box;
    internal Color Ink => _shownInk;

    public void Go(Func<Spot?> where, Color ink)
    {
        if (where() is not { } to) return;
        _jump = _where == null || (double)GetValue(ClockProperty) < Slide || (to.Box.TopLeft - _shown.Box.TopLeft).Length > 90; // (just lit, the last way not finished yet, or far: no crossing the window)
        _from = _shown;
        _where = where;
        _shownInk = ink;
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(60)));
        BeginAnimation(ClockProperty, new DoubleAnimation(0, 450, TimeSpan.FromMilliseconds(450)));
    }

    public void Leave()
    {
        if (_where == null) return;
        _where = null; // (it goes out where it is)
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(90)));
    }

    /// <summary>Something was laid out again: what it's around may have moved.</summary>
    public void Follow() { if (_where?.Invoke() is { } now && now != _to) InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        if (_where?.Invoke() is { } to)
        {
            _to = to;
            _shown = _jump ? to : Between(_from, to, At(Out, (double)GetValue(ClockProperty) / Slide));
        }
        if (_shown.Box.Width <= 0) return;
        if (_to.Clip is { } clip) dc.PushClip(new RectangleGeometry(clip));
        double r = Math.Min(_shown.Radius, _shown.Box.Height / 2);
        // (the glow: one wider, faint line)
        foreach (var (wide, a) in new (double, byte)[] { (4, 0x1E), (1.25, 0xD0) })
            dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(a, _shownInk.R, _shownInk.G, _shownInk.B)), wide), _shown.Box, r, r);
    }

    private static double At(IEasingFunction ease, double t) => t >= 1 ? 1 : ease.Ease(Math.Max(0, t));
    private static Spot Between(Spot a, Spot b, double t)
    {
        double M(double x, double y) => x + (y - x) * t;
        return new(new Rect(M(a.Box.X, b.Box.X), M(a.Box.Y, b.Box.Y), M(a.Box.Width, b.Box.Width), M(a.Box.Height, b.Box.Height)), M(a.Radius, b.Radius));
    }
}
