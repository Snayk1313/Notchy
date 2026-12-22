using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Notchy;

/// <summary>
/// Notchy Notas' little menus (lists, scale, the link box, the right-click menu): dark, a fuchsia edge, the row under the
/// mouse tinted fuchsia with its icon lit; they come down 6 px and grow a little as they open.
/// </summary>
internal static class NotesMenu
{
    public static readonly Color Accent = Color.FromRgb(0xF0, 0x8C, 0xFF);
    public static readonly Brush Ink = Frozen(Color.FromArgb(0xE6, 255, 255, 255)), Soft = Frozen(Color.FromArgb(0xB3, 255, 255, 255)),
        Faint = Frozen(Color.FromArgb(0x70, 255, 255, 255)), Pink = Frozen(Color.FromRgb(0xF6, 0xB8, 0xFF)), AccentBrush = Frozen(Accent);
    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>The panel: <paramref name="plain"/> is the right-click menu's neutral edge, otherwise the fuchsia one.</summary>
    public static Border Panel(UIElement child, bool plain = false, Color? edge = null) => Clicks(new Border
    {
        Background = Frozen(plain ? Color.FromArgb(0xF2, 0x1A, 0x1A, 0x1E) : Color.FromArgb(0xF0, 0x1C, 0x1A, 0x22)),
        BorderBrush = Frozen(plain ? Color.FromArgb(0x2A, 255, 255, 255) : Color.FromArgb(0x40, (edge ?? Accent).R, (edge ?? Accent).G, (edge ?? Accent).B)),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(plain ? 14 : 12), Padding = new Thickness(plain ? 6 : 5),
        Child = child, Margin = new Thickness(12, 6, 12, 16), // (room for the shadow inside the popup)
        Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 5, Direction = 270, Opacity = 0.45, Color = Colors.Black },
        RenderTransformOrigin = new Point(0, 0),
    });

    /// <summary>The Tag of what Clicks leaves alone: the note's own page, and controls that already sound.</summary>
    public const string Quiet = "quiet";
#if DEBUG
    internal static Action? TestClick;
#endif

    /// <summary>A click on what can be clicked in <paramref name="area"/> (the hand cursor, a button, the title bar's) sounds like the rest of Notchy; on nothing, or where text is written, it doesn't. (On the preview: before the click's
    /// own work, which may open a dialog and wait.)</summary>
    public static T Clicks<T>(T area) where T : UIElement
    {
        area.PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
            bool button = false;
            for (var d = e.OriginalSource as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                if (d is System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.Primitives.ScrollBar or Switch or BarSlider
                    or FrameworkElement { Tag: Quiet } || d is FrameworkElement f && f.Cursor == System.Windows.Input.Cursors.IBeam) return;
                button |= d is System.Windows.Controls.Primitives.ButtonBase || d is FrameworkElement { Cursor: { } c } && c == System.Windows.Input.Cursors.Hand
                    || d is UIElement u && System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(u);
                if (d == area) break;
            }
            if (!button) return;
#if DEBUG
            TestClick?.Invoke();
#endif
            SoundService.Play(Sfx.Click);
        };
        return area;
    }

    /// <summary>
    /// A row: icon (a Segoe glyph, or text such as "1."), name, keys on the right; <paramref name="on"/>: the one in use;
    /// <paramref name="accent"/>: another tint than the notes' fuchsia (Claude's orange).
    /// </summary>
    public static Border Item(string icon, string text, string? keys, Action click, bool on = false, bool tint = true, Color? accent = null)
    {
        var lit = accent is { } ac ? Frozen(ac) : AccentBrush;
        var tone = accent ?? Accent;
        var mark = new TextBlock { Text = icon, Width = 24, FontSize = icon.Length == 1 && icon[0] >= 0xE000 ? 12 : 12.5, Foreground = on ? lit : Soft, VerticalAlignment = VerticalAlignment.Center };
        if (icon.Length == 1 && icon[0] >= 0xE000) mark.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        else mark.FontWeight = FontWeights.SemiBold;
        var name = new TextBlock { Text = text, FontSize = 12.5, Foreground = on ? Pink : Ink, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);
        if (!string.IsNullOrEmpty(keys))
        {
            var k = new TextBlock { Text = keys, FontSize = 11, Foreground = Faint, Margin = new Thickness(22, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(k, Dock.Right);
            row.Children.Add(k);
        }
        row.Children.Add(name);
        var back = new SolidColorBrush(Colors.Transparent);
        var item = new KeyButton { LitBrush = lit, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 12, 7), Background = back, Child = row, Cursor = System.Windows.Input.Cursors.Hand };
        var hover = tint ? Color.FromArgb(0x26, tone.R, tone.G, tone.B) : Color.FromArgb(0x20, 255, 255, 255);
        item.MouseEnter += (_, _) =>
        {
            back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(hover, TimeSpan.FromMilliseconds(110)));
            if (tint) mark.Foreground = lit;
        };
        item.MouseLeave += (_, _) =>
        {
            back.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Colors.Transparent, TimeSpan.FromMilliseconds(160)));
            if (tint && !on) mark.Foreground = Soft;
        };
        item.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return item;
    }

    /// <summary>"Guardar em uma nota": a new note, or the end of one of the last three (a picture only goes in a Markdown one).</summary>
    public static StackPanel Keep(bool picture, Action<string?> pick)
    {
        var menu = new StackPanel { Width = 210 };
        menu.Children.Add(Item("\uE710", Loc.T("notes.new"), null, () => pick(null)));
        var last = NotesStore.List().Where(n => !picture || n.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
        if (last.Count > 0) menu.Children.Add(new TextBlock { Text = Loc.T("notes.keep.end"), FontSize = 10.5, Foreground = Faint, Margin = new Thickness(10, 4, 0, 2) });
        foreach (var n in last) menu.Children.Add(Item("\uE70B", n.Title, null, () => pick(n.Path)));
        return menu;
    }

    // ---- by keyboard: the keys stay with the window (it gives them here) and the item the arrows are on is lit

    private static System.Windows.Controls.Primitives.Popup? _open;
    private static FrameworkElement? _at;
    /// <summary>The menu about to open was asked for with a key: its first item comes lit.</summary>
    internal static bool ByKey;

    /// <summary>A menu of something in <paramref name="area"/> is open.</summary>
    internal static bool IsFrom(Visual area) => _open is { IsOpen: true, PlacementTarget: { } from } && area.IsAncestorOf(from);

    private static void Light(FrameworkElement? to)
    {
        if (_at is KeyButton was) was.Lit = false;
        _at = to;
        if (to is KeyButton b) b.Lit = true;
        else if (to is TextBox box) { box.Focus(); box.SelectAll(); }
    }

    /// <summary>The arrows let go of what they were on.</summary>
    internal static void Unlight() => Light(null);

    internal static bool Key(System.Windows.Input.Key key, ModifierKeys mods)
    {
        if (_open is not { IsOpen: true, Child: FrameworkElement panel } pop || (mods & ~ModifierKeys.Shift) != 0) return false;
        var items = KeyButton.In(panel);
        var box = Keyboard.FocusedElement as TextBox;
        bool typing = box != null && items.Contains(box);
        int step = key switch
        {
            System.Windows.Input.Key.Tab => mods == 0 ? 1 : -1,
            System.Windows.Input.Key.Down => 1,
            System.Windows.Input.Key.Up => -1,
            System.Windows.Input.Key.Right when !typing => 1,
            System.Windows.Input.Key.Left when !typing => -1,
            _ => 0,
        };
        if (step != 0 && items.Count > 0)
        {
            int now = _at != null ? items.IndexOf(_at) : typing ? items.IndexOf(box!) : -1;
            Light(items[now < 0 ? step > 0 ? 0 : items.Count - 1 : (now + step + items.Count) % items.Count]);
            return true;
        }
        if (key == System.Windows.Input.Key.Escape) { pop.IsOpen = false; return true; }
        if (_at is KeyButton { IsVisible: true } lit && (key == System.Windows.Input.Key.Enter || key == System.Windows.Input.Key.Space && !typing))
        {
            KeyButton.Click(lit);
            return true;
        }
        if (typing && key is not (System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift)) Light(null); // (writing again: Enter is the box's)
        return false;
    }

#if DEBUG
    internal static string TestLit => _open is { IsOpen: true } && _at != null ? new KeyPeer(_at).GetName() : "";
    internal static FrameworkElement? TestOpen => _open is { IsOpen: true } ? _open.Child as FrameworkElement : null;
#endif

    public static Border Line() => new() { Height = 1, Margin = new Thickness(6, 4, 6, 4), Background = Frozen(Color.FromArgb(0x1F, 255, 255, 255)) };

    /// <summary>
    /// Opens a menu and, whatever closes it, sends it back the way it came (Windows keeps its window 150 ms more to fade, without
    /// taking clicks). <paramref name="closed"/> runs at once when it closes, not after the fade.
    /// </summary>
    public static void Open(System.Windows.Controls.Primitives.Popup pop, Action? closed = null, double from = 0.97, double drop = 6)
    {
        var panel = (FrameworkElement)pop.Child;
        pop.IsOpen = true;
        _open = pop;
        _at = null;
        if (ByKey) Light(KeyButton.In(panel).FirstOrDefault());
        panel.PreviewKeyDown += (_, e) => { if (Key(e.Key, Keyboard.Modifiers)) e.Handled = true; }; // (typing in the menu itself: a tag's name)
        pop.PopupAnimation = System.Windows.Controls.Primitives.PopupAnimation.Fade; // (from now on: the opening is ours)
        Arrive(panel, from, drop);
        var open = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(System.Windows.Controls.Primitives.Popup.IsOpenProperty, typeof(System.Windows.Controls.Primitives.Popup));
        void Changed(object? s, EventArgs e)
        {
            if (pop.IsOpen) return;
            open.RemoveValueChanged(pop, Changed);
            if (_open == pop) _open = null;
            closed?.Invoke();
            var span = TimeSpan.FromMilliseconds(130);
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var parts = ((TransformGroup)panel.RenderTransform).Children;
            parts[0].BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(from, span) { EasingFunction = ease });
            parts[0].BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(from, span) { EasingFunction = ease });
            parts[1].BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-drop, span) { EasingFunction = ease });
        }
        open.AddValueChanged(pop, Changed);
    }

    /// <summary>Opening: fades in, comes down 6 px and grows from 97% (200 ms).</summary>
    public static void Arrive(FrameworkElement panel, double from = 0.97, double drop = 6)
    {
        var move = new TranslateTransform();
        var grow = new ScaleTransform();
        panel.RenderTransform = new TransformGroup { Children = { grow, move } };
        var span = TimeSpan.FromMilliseconds(200);
        var back = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
        panel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(from, 1, span) { EasingFunction = back });
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(from, 1, span) { EasingFunction = back });
        if (drop != 0) move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-drop, 0, span) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }
}
