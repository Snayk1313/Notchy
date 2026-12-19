using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The notes' typing cursor, drawn by us over the text (Windows' own is hidden): it glides when you move it (a click,
/// the arrows, Home/End...), follows the letters quickly while you type, and its blink fades instead of switching on/off.
/// </summary>
public sealed class NoteCaret : Canvas
{
    private readonly TextBoxBase _box;
    private readonly Rectangle _bar;
    private readonly TranslateTransform _at = new();
    /// <summary>How long the next move glides: 0 jumps (Enter, Backspace, scrolling...).</summary>
    private int _glide;
    private bool _queued, _placed;
    private const int MoveMs = 130, TypeMs = 50;

    /// <summary>The caret is on a picture: its outline shows it, a bar as tall as the picture wouldn't look like a caret.</summary>
    public Func<bool>? Hidden;

    public NoteCaret(TextBoxBase box, Brush color)
    {
        _box = box;
        IsHitTestVisible = false;
        ClipToBounds = true;
        _bar = new Rectangle { Width = 1.6, Fill = color, RadiusX = 0.8, RadiusY = 0.8, RenderTransform = _at, Opacity = 0 };
        Children.Add(_bar);
        box.CaretBrush = Brushes.Transparent;
        // moved by hand: glide there; a letter typed: a quick glide after it (its height never animates then)
        box.PreviewKeyDown += (_, e) => _glide = e.Key switch
        {
            Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown => MoveMs,
            Key.Back or Key.Delete => TypeMs,
            Key.Enter => NoteEditor.LineMs, // (with the line that glides down)
            _ => 0,
        };
        box.PreviewMouseLeftButtonDown += (_, _) => _glide = MoveMs;
        box.PreviewTextInput += (_, _) => _glide = TypeMs;
        box.SelectionChanged += (_, _) => Queue();
        box.TextChanged += (_, _) => Queue();
        // (a real scroll jumps with the text; the text only growing is not one)
        box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) => { if (e.VerticalChange != 0 || e.HorizontalChange != 0) _glide = 0; Queue(); }));
        box.SizeChanged += (_, _) => { _glide = 0; Queue(); };
        box.IsKeyboardFocusWithinChanged += (_, _) => Queue();
    }

    /// <summary>Something beside the caret changed size after it was placed (a line's new mark growing in): glide to where it is now.</summary>
    public void Refresh() { _glide = TypeMs; Queue(); }

    /// <summary>A mark growing in before the caret, to <paramref name="width"/>: the caret glides along with it, to where it will end.</summary>
    public void Along(FrameworkElement mark, double width, int ms) { _along = (mark, width); _glide = ms; Queue(); }
    private (FrameworkElement Mark, double Width)? _along;

    /// <summary>Placed once the text is laid out (where the caret really is), once per batch of changes.</summary>
    private void Queue()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
    }

    private void Place()
    {
        _queued = false;
        int ms = _placed ? _glide : 0;
        _glide = 0;
        var along = _along;
        _along = null;
        Rect r = Rect.Empty;
        bool focused = _box.IsKeyboardFocusWithin;
#if DEBUG
        focused |= TestAlwaysOn;
#endif
        if (focused && _box.IsVisible && Hidden?.Invoke() != true)
        {
            if (_box is RichTextBox rich && rich.Selection.IsEmpty)
                r = rich.CaretPosition.GetCharacterRect(rich.CaretPosition.LogicalDirection);
            else if (_box is TextBox plain && plain.SelectionLength == 0)
                r = plain.GetRectFromCharacterIndex(plain.CaretIndex);
        }
        if (along is { } a && !r.IsEmpty) r.X += Math.Max(0, a.Width - a.Mark.ActualWidth);
        if (r.IsEmpty || double.IsInfinity(r.Top))
        {
            // no caret (a selection, or the keyboard elsewhere): the blink stops too
            _bar.BeginAnimation(OpacityProperty, null);
            _bar.Opacity = 0;
            _placed = false;
            return;
        }
        var span = TimeSpan.FromMilliseconds(ms);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        bool glide = ms > 0, grow = ms == MoveMs;
        _at.BeginAnimation(TranslateTransform.XProperty, glide ? new DoubleAnimation(r.Left, span) { EasingFunction = ease } : null);
        _at.BeginAnimation(TranslateTransform.YProperty, glide ? new DoubleAnimation(r.Top, span) { EasingFunction = ease } : null);
        _bar.BeginAnimation(HeightProperty, grow ? new DoubleAnimation(r.Height, span) { EasingFunction = ease } : null);
        if (!glide) { _at.X = r.Left; _at.Y = r.Top; }
        if (!grow) _bar.Height = r.Height;
        _placed = true;
        Blink();
    }

    /// <summary>Solid right after it moves, then a soft fade out and in at Windows' blink pace, while it has the keyboard.</summary>
    private void Blink()
    {
        double half = Math.Clamp(GetCaretBlinkTime(), 300, 1200);
        var fade = new SineEase { EasingMode = EasingMode.EaseInOut };
        var blink = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(half))));
        blink.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(half * 1.6)), fade));
        blink.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(half * 2)), fade));
        blink.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(half * 2.6)), fade));
        _bar.BeginAnimation(OpacityProperty, blink);
    }

    /// <summary>A letter just erased: a copy of it where it was, going 2 px down while it fades.</summary>
    public void Fall(string letter, Rect at, System.Windows.Documents.Run run, TimeSpan span)
    {
        if (at.IsEmpty || double.IsInfinity(at.Top)) return;
        var copy = new TextBlock
        {
            Text = letter, FontFamily = run.FontFamily, FontSize = run.FontSize, FontWeight = run.FontWeight, FontStyle = run.FontStyle,
            Foreground = run.Foreground, LineHeight = at.Height, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            RenderTransform = new TranslateTransform(),
        };
        SetLeft(copy, at.Left);
        SetTop(copy, at.Top);
        Children.Insert(0, copy);
        // fades fast from the start (gone about when the cursor gets there), a small drop
        var fade = new DoubleAnimation(0, span) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        fade.Completed += (_, _) => Children.Remove(copy);
        copy.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(1.5, span) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        copy.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>The erased letters' copies away at once.</summary>
    public void ClearFalls()
    {
        for (int i = Children.Count - 1; i >= 0; i--)
            if (Children[i] is TextBlock) Children.RemoveAt(i);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetCaretBlinkTime();
#if DEBUG
    /// <summary>Tests: drawn without the keyboard (they never take the focus from the person using the PC).</summary>
    internal static bool TestAlwaysOn;
    internal (double X, double Y, double H, double Opacity, bool Moving, bool Growing) TestState =>
        (_at.X, _at.Y, _bar.Height, _bar.Opacity, _at.HasAnimatedProperties, _bar.HasAnimatedProperties && _bar.Height != _bar.GetAnimationBaseValue(HeightProperty) as double?);
#endif
}
