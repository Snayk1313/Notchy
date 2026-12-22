using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The .md editor's small motions besides the rising letters: a letter erased goes 2 px down while it fades (drawn as a
/// copy over the text, the document already without it), and the lines below glide (160 ms) when Enter opens a line or
/// erasing joins two. All drawn with text effects: the document's text never changes for them, and nothing enters the undo.
/// </summary>
public sealed partial class NoteEditor
{
    public const int FallMs = 70, LineMs = 160, WrapMs = 140;
#if DEBUG
    /// <summary>Tests: every one of these motions this many times slower (to catch them mid-way).</summary>
    internal static double TestSlow = 1;
    internal static List<string>? TestMoves;
#else
    private const double TestSlow = 1;
#endif
    private List<(Block Block, double Top)>? _lines;
    private bool _holdLines;

    private void LinesDone(int ms = LineMs)
    {
        _holdLines = false;
        if (_lines == null) return;
        _rich!.UpdateLayout();
        Glide(ms);
    }
    private double _origin = double.NaN;

    /// <summary>Before Backspace, Delete or Enter changes the text: the letter going away, or where the lines below are.</summary>
    private void BeforeEdit(object sender, KeyEventArgs e)
    {
        var rich = _rich!;
        if (!rich.Selection.IsEmpty || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        var caret = rich.CaretPosition;
        var here = caret.Paragraph;
        if (here == null) return;
        if (e.Key is Key.Back or Key.Delete)
        {
            bool back = e.Key == Key.Back;
            var other = caret.GetNextInsertionPosition(back ? LogicalDirection.Backward : LogicalDirection.Forward);
            if (other == null) return;
            if (other.Paragraph == here)
            {
                var (from, to) = back ? (other, caret) : (caret, other);
                string letter = new TextRange(from, to).Text;
                if (letter.Length is > 0 and <= 2 && !letter.Contains('\n') && from.Parent is Run run)
                    Caret?.Fall(letter, from.GetCharacterRect(LogicalDirection.Forward), run, TimeSpan.FromMilliseconds(FallMs * TestSlow));
                Remember(back ? -1 : 0);
            }
            // two lines become one: the ones below go up
            else Note(back ? here.NextBlock : other.Paragraph?.NextBlock, double.NaN);
        }
        else if (e.Key == Key.Enter)
        {
            Note(here.NextBlock, here.ContentStart.GetCharacterRect(LogicalDirection.Forward).Top);
            _holdLines = !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift); // (Shift+Enter: the box's own line break, one change)
        }
    }

    /// <summary>Where the lines from <paramref name="from"/> down are now (those on screen); <paramref name="origin"/>: the line Enter splits.</summary>
    private void Note(Block? from, double origin)
    {
        double bottom = _rich!.ActualHeight + 40;
        _lines = new();
        for (var b = from; b != null && _lines.Count < 80; b = b.NextBlock)
        {
            double top = b.ContentStart.GetCharacterRect(LogicalDirection.Forward).Top;
            if (top > bottom) break;
            _lines.Add((b, top));
        }
        _origin = origin;
    }

    /// <summary>
    /// Right after the text changed, before the screen is drawn (no frame with things already in their new place): the
    /// lines glide, and letters that went to another line (a word the line's end pushed down, or pulled back up) glide too.
    /// </summary>
    private void AfterEdit()
    {
        bool lines = _lines != null && !_holdLines;
        if (!lines && _near == null) return;
        _rich!.UpdateLayout();
        if (lines) Glide();
        Reflow();
    }

    /// <summary>The letters around the caret (40 each way, its line's paragraph) and where they are: (place from the caret, box).</summary>
    private List<(int At, Rect Box)>? _near;
    /// <summary>What the edit does at the caret: 1 a letter typed, -1 Backspace, 0 Delete.</summary>
    private int _edit;

    private void Remember(int edit)
    {
        _near = Around(_rich!.CaretPosition);
        _edit = edit;
    }

    /// <summary>The caret's word (up to a space each way, 30 letters at most): the letters a line's end can push down or pull up.</summary>
    private static List<(int At, Rect Box)> Around(TextPointer caret)
    {
        var list = new List<(int, Rect)>();
        var para = caret.Paragraph;
        var p = caret;
        for (int i = 0; i < 30 && p != null && p.Paragraph == para; i++)
        {
            var next = p.GetNextInsertionPosition(LogicalDirection.Forward);
            list.Add((i, p.GetCharacterRect(LogicalDirection.Forward)));
            if (next == null || p.GetTextInRun(LogicalDirection.Forward) is { Length: > 0 } t && char.IsWhiteSpace(t[0])) break;
            p = next;
        }
        p = caret.GetNextInsertionPosition(LogicalDirection.Backward);
        for (int i = -1; i >= -30 && p != null && p.Paragraph == para; i--, p = p.GetNextInsertionPosition(LogicalDirection.Backward))
        {
            if (p.GetTextInRun(LogicalDirection.Forward) is { Length: > 0 } t && char.IsWhiteSpace(t[0])) break;
            list.Add((i, p.GetCharacterRect(LogicalDirection.Forward)));
        }
        return list;
    }

    private void Reflow()
    {
        var near = _near;
        int edit = _edit;
        _near = null;
        if (near == null) return;
        var caret = _rich!.CaretPosition;
        int hi = near.Max(n => n.At) + 1, lo = near.Min(n => n.At) - 1;
        var now = new Dictionary<int, TextPointer>();
        var p = caret;
        for (int i = 0; i <= hi && p != null && p.Paragraph == caret.Paragraph; i++, p = p.GetNextInsertionPosition(LogicalDirection.Forward)) now[i] = p;
        p = caret.GetNextInsertionPosition(LogicalDirection.Backward);
        for (int i = -1; i >= lo && p != null && p.Paragraph == caret.Paragraph; i--, p = p.GetNextInsertionPosition(LogicalDirection.Backward)) now[i] = p;
        bool moved = false;
        foreach (var (at, box) in near)
        {
            // where that letter is now, seen from the new caret
            int? to = edit switch
            {
                1 => at < 0 ? at - 1 : at,
                -1 => at == -1 ? null : at < 0 ? at + 1 : at,
                _ => at == 0 ? null : at > 0 ? at - 1 : at,
            };
            if (to is not int n || !now.TryGetValue(n, out var letter)) continue;
            var then = letter.GetCharacterRect(LogicalDirection.Forward);
            if (Math.Abs(then.Top - box.Top) < 2) continue; // (same line: only the line's own letters move, as they always did)
            moved |= Shift(letter, box.Left - then.Left, box.Top - then.Top);
#if DEBUG
            TestMoves?.Add($"{n}:{box.Left:0},{box.Top:0}→{then.Left:0},{then.Top:0}");
#endif
        }
        // the word went to another line: the erased letter's copy would stay behind, where nothing is anymore
        if (moved && edit <= 0) Caret?.ClearFalls();
    }

    /// <summary>The letter right after <paramref name="at"/> starts (dx, dy) away and glides to its place.</summary>
    private bool Shift(TextPointer at, double dx, double dy)
    {
        if (at.Parent is not Run run || at.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) return false;
        Animate(run, at, 1, dx, dy, fade: false, WrapMs);
        return true;
    }

    /// <summary>Once laid out again: each line starts where it was and glides to where it is.</summary>
    private void Glide(int ms = LineMs)
    {
        var lines = _lines;
        double origin = _origin;
        _lines = null;
        if (lines == null) return;
        Block? first = lines.FirstOrDefault(l => l.Block.Parent != null).Block;
        // Enter: the new line (the rest of the split one) comes down from the line it was part of
        if (!double.IsNaN(origin) && _rich!.CaretPosition.Paragraph is { } made)
            for (var b = (Block)made; b != null && b != first; b = b.NextBlock)
                Slide(b, origin - b.ContentStart.GetCharacterRect(LogicalDirection.Forward).Top);
        foreach (var (block, top) in lines)
            if (block.Parent != null) Slide(block, top - block.ContentStart.GetCharacterRect(LogicalDirection.Forward).Top, ms);
    }

    private void Slide(Block block, double from, int ms = LineMs)
    {
        if (Math.Abs(from) < 0.5 || block is not Paragraph p) return;
        var span = TimeSpan.FromMilliseconds(ms * TestSlow);
        foreach (var inline in Flatten(p.Inlines).ToList())
        {
            if (inline is Run { Text.Length: > 0 } run) Animate(run, run.ContentStart, run.Text.Length, 0, from, fade: false, ms);
            else if (inline is InlineUIContainer { Child: FrameworkElement box })
            {
                var move = new TranslateTransform();
                box.RenderTransform = move;
                move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, span) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
        }
    }

    /// <summary>Ours, on a text effect (and on the copies the box makes of it when you type next to its letter).</summary>
    private static readonly DependencyProperty OursProperty = DependencyProperty.RegisterAttached("NotesMotion", typeof(bool), typeof(NoteEditor), new PropertyMetadata(false));
    private readonly HashSet<TextEffect> _moving = new();

    /// <summary>
    /// <paramref name="count"/> letters of <paramref name="run"/> from <paramref name="from"/> start (dx, dy) away (and see-through, with <paramref name="fade"/>)
    /// and come to their place. The effect's own values are the end ones: a copy the box makes while it runs (a letter
    /// typed next to it) shows the letters in place, never hidden or away; the copies are swept when it ends.
    /// </summary>
    private void Animate(Run run, TextPointer from, int count, double dx, double dy, bool fade, int ms)
    {
        // (a text effect's place counts from the document's start, not from its run's)
        int at = _rich!.Document.ContentStart.GetOffsetToPosition(from);
        var para = run.ContentStart.Paragraph;
        var move = new TranslateTransform();
        var paint = fade ? new SolidColorBrush((run.Foreground as SolidColorBrush)?.Color ?? Colors.White) : null;
        var effect = new TextEffect { PositionStart = at, PositionCount = count, Transform = move, Foreground = paint };
        effect.SetValue(OursProperty, true);
        _moving.Add(effect);
        _building = true;
        try
        {
            var effects = run.TextEffects ??= new TextEffectCollection();
            // a letter still rising that now goes to another line: only one effect shows per letter, the new one
            for (int i = effects.Count - 1; i >= 0; i--)
                if ((bool)effects[i].GetValue(OursProperty) && effects[i].PositionStart == at && effects[i].PositionCount == count)
                {
                    _moving.Remove(effects[i]);
                    effects.RemoveAt(i);
                }
            effects.Add(effect);
        }
        finally { _building = false; }
        var span = TimeSpan.FromMilliseconds(ms * TestSlow);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var last = new DoubleAnimation(dy, 0, span) { EasingFunction = ease };
        last.Completed += (_, _) =>
        {
            _moving.Remove(effect);
            Sweep(para);
        };
        if (dx != 0) move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, span) { EasingFunction = ease });
        paint?.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(0, 1, span) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, last);
    }

    /// <summary>Our effects that ended (and their copies) off the line's letters; a letter without any is a plain run again.</summary>
    private void Sweep(Paragraph? para)
    {
        if (para == null || para.Parent == null) return;
        _building = true;
        try
        {
            foreach (var run in Flatten(para.Inlines).OfType<Run>())
            {
                if (run.TextEffects is not { Count: > 0 } effects) continue;
                for (int i = effects.Count - 1; i >= 0; i--)
                    if ((bool)effects[i].GetValue(OursProperty) && !_moving.Contains(effects[i])) effects.RemoveAt(i);
                // (the emptied list stays: clearing the property would be one more step for Ctrl+Z)
            }
            foreach (var inline in Flatten(para.Inlines))
                if (inline is InlineUIContainer { Child: FrameworkElement { RenderTransform: TranslateTransform t } box } && !t.HasAnimatedProperties) box.RenderTransform = Transform.Identity;
        }
        finally { _building = false; }
    }

    private static IEnumerable<Inline> Flatten(InlineCollection inlines)
    {
        foreach (var i in inlines)
        {
            if (i is Span span) foreach (var inner in Flatten(span.Inlines)) yield return inner;
            else yield return i;
        }
    }
}
