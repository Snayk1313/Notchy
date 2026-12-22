using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Notchy;

/// <summary>A note written by Claude before one's eyes (NotesWindow.ClaudeNote.cs): only the lines that changed are made again, the text can't be edited meanwhile, and none of it is a step of Ctrl+Z.</summary>
public sealed partial class NoteEditor
{
    private bool _growing;
    private readonly List<(string Line, Paragraph At, Warmth Ink)> _grown = new();

    /// <summary>Words arrive in Claude's orange and cool to their own colour in this long.</summary>
    internal const int WarmMs = 1100;
    private static readonly Color WarmInk = Color.FromRgb(0xFF, 0x9E, 0x78);
    /// <summary>Which of a line's letters are new: from where, their colour (cooling by itself, whatever paragraph it's in) and since when.</summary>
    private sealed class Warmth
    {
        public int Long;
        public readonly List<(int From, SolidColorBrush Ink, long At)> Parts = new();
    }

    /// <summary>The note as it is so far. A line that asks for a photo (<see cref="NotePhotos.AskedIn"/>) is a frame waiting for it.</summary>
    internal void Grow(IReadOnlyList<string> lines)
    {
        if (_rich is not { } rich) return;
        _building = true;
        try
        {
            bool all = !_growing; // (what's already written when the note is opened isn't new)
            if (!_growing)
            {
                _growing = true;
                rich.IsReadOnly = true;
                rich.IsUndoEnabled = false;
                rich.Document = NewDocument();
                _grown.Clear();
            }
            // what's the same at the start and at the end stays (a photo that arrived in the middle changes only its line)
            int a = 0, b = 0, most = Math.Min(lines.Count, _grown.Count);
            while (a < most && lines[a] == _grown[a].Line) a++;
            while (b < most - a && lines[^(b + 1)] == _grown[^(b + 1)].Line) b++;
            if (a == lines.Count && a == _grown.Count) return;
            var gone = _grown.GetRange(a, _grown.Count - a - b);
            var came = new List<(string, Paragraph, Warmth)>();
            var blocks = rich.Document.Blocks;
            Block? before = a > 0 ? _grown[a - 1].At : null;
            for (int i = a; i < lines.Count - b; i++)
            {
                double frame = i - a < gone.Count && Hole(gone[i - a].At) is { } hole ? hole.ActualHeight : 0;
                var p = NotePhotos.AskedIn(lines[i]) != null ? new Paragraph(new InlineUIContainer(new PhotoHole(Math.Min(NoteImages.Small, PictureRoom - 6))) { BaselineAlignment = BaselineAlignment.Bottom }) : Build(MarkdownLite.Parse(lines[i]));
                if (before != null) blocks.InsertAfter(before, p);
                else if (blocks.FirstBlock != null) blocks.InsertBefore(blocks.FirstBlock, p);
                else blocks.Add(p);
                if (Pictures(p) is { } row) row.Develop(frame);
                var ink = i - a < gone.Count ? gone[i - a].Ink : new Warmth();
                Warm(p, ink, all);
                came.Add((lines[i], p, ink));
                before = p;
            }
            foreach (var g in gone) blocks.Remove(g.At);
            _grown.RemoveRange(a, gone.Count);
            _grown.InsertRange(a, came);
        }
        finally { _building = false; }
    }

    /// <summary>The letters <paramref name="p"/> has more than the last time are new; those still warm get their colour, in runs of their own (until <see cref="GrowDone"/>).</summary>
    private static void Warm(Paragraph p, Warmth line, bool old)
    {
        var runs = p.Inlines.OfType<Run>().ToList();
        int total = runs.Sum(r => r.Text.Length), had = line.Long;
        long now = Environment.TickCount64;
        line.Long = total;
        line.Parts.RemoveAll(x => now - x.At > WarmMs || x.From >= total);
        if (old || total == 0) return;
        if (total > had && (line.Parts.Count == 0 || now - line.Parts[^1].At > 100)) // (a new colour ten times a second is enough)
        {
            var ink = new SolidColorBrush(WarmInk);
            ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(((SolidColorBrush)p.Foreground).Color, TimeSpan.FromMilliseconds(WarmMs)));
            line.Parts.Add((had, ink, now));
        }
        int at = 0;
        foreach (var r in runs)
        {
            int from = at, to = at + r.Text.Length;
            at = to;
            string text = r.Text;
            Inline after = r;
            for (int k = 0; k < line.Parts.Count; k++)
            {
                int start = Math.Max(from, line.Parts[k].From), end = Math.Min(to, k + 1 < line.Parts.Count ? line.Parts[k + 1].From : int.MaxValue);
                if (start >= end) continue;
                if (after == r) r.Text = text[..(start - from)];
                var warm = new Run(text[(start - from)..(end - from)]) { Foreground = line.Parts[k].Ink, FontWeight = r.FontWeight, FontStyle = r.FontStyle, TextDecorations = r.TextDecorations };
                p.Inlines.InsertAfter(after, warm);
                after = warm;
            }
        }
    }

    private static PhotoHole? Hole(Paragraph p) => (p.Inlines.FirstInline as InlineUIContainer)?.Child as PhotoHole;

    /// <summary>Written: from here on it's an ordinary note.</summary>
    internal void GrowDone(string text)
    {
        _growing = false;
        // (the lines that were coloured letter by letter, whole again)
        _building = true;
        try
        {
            foreach (var (line, at, ink) in _grown)
                if (_rich != null && ink.Long > 0 && at.Inlines.OfType<Run>().Any(r => r.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue))
                {
                    _rich.Document.Blocks.InsertBefore(at, Build(MarkdownLite.Parse(line)));
                    _rich.Document.Blocks.Remove(at);
                }
        }
        finally { _building = false; }
        _grown.Clear();
        if (Text != text) Text = text; // (what only a whole note says, such as a code block)
        else { SpellAgain(); FollowLanguage(text); }
        if (_rich == null) return;
        _rich.IsUndoEnabled = true;
        _rich.IsReadOnly = false;
    }

    /// <summary>Nothing written in it (asked at each letter: it only looks at the first line).</summary>
    internal bool IsBlank => _rich is { } r && (r.Document.Blocks.Count == 0 || r.Document.Blocks.Count == 1 && r.Document.Blocks.FirstBlock is Paragraph p && IsEmpty(p) && p.Tag is not LineTag { Kind: not LineKind.Text });

    internal double ScrollMost => _rich is { } r ? Math.Max(0, r.ExtentHeight - r.ViewportHeight) : 0;

    /// <summary>Where the writing is now, in this element.</summary>
    internal Rect GrowEnd => _rich is { } r && r.Document.Blocks.LastBlock is { } last && last.ContentEnd.GetCharacterRect(LogicalDirection.Backward) is { IsEmpty: false } at
        ? r.TransformToAncestor(this).TransformBounds(at) : Rect.Empty;

    // ---------------------------------------------------------------- another photo

    /// <summary>"Trocar foto" was clicked: the line, which of its pictures, and where that is drawn.</summary>
    internal event Action<NoteImages, int, FrameworkElement>? PictureSwap;
    internal void AskSwap(NoteImages row, int i, FrameworkElement at) => PictureSwap?.Invoke(row, i, at);

    /// <summary>Another picture in the place of one (its caption and size stay); one step of Ctrl+Z. False: that line isn't in the note any more.</summary>
    internal bool SwapPicture(NoteImages row, int i, string url)
    {
        if (IsReadOnly || LineOf(row) is not { } line || line.Parent != _rich!.Document) return false;
        double tall = row.ActualHeight;
        var all = row.Items.ToList();
        all[i] = all[i] with { Url = url };
        var np = Replace(line, new MdLine { Kind = LineKind.Image, Images = all });
        _rich.CaretPosition = np.ContentEnd;
        if (Pictures(np) is { } now) { now.Develop(tall, soft: true); PickPicture(now, i, bar: false); }
        return true;
    }

#if DEBUG
    internal int TestHoles => _grown.Count(g => Hole(g.At) != null);
    internal int TestPicturesIn => Lines.Count(p => Pictures(p) != null);
    internal bool TestGrowing => _growing;
#endif
}

/// <summary>The place of a photo that is on its way: dark, with a little picture whose sun moves while it's there.</summary>
internal sealed class PhotoHole : Border
{
    internal static readonly Color Dark = Color.FromRgb(0x2A, 0x1A, 0x35);

    public PhotoHole(double width)
    {
        Width = Math.Max(24, width);
        Height = Width * 0.62;
        CornerRadius = new CornerRadius(10);
        Margin = new Thickness(3, 4, 3, 4);
        var back = new SolidColorBrush(Dark);
        back.Freeze();
        Background = back;
        Child = Picture(out var sun);
        Loaded += (_, _) =>
        {
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            sun.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-1, 5.5, TimeSpan.FromMilliseconds(1500)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            sun.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(1, -1.4, TimeSpan.FromMilliseconds(750)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            BeginAnimation(HeightProperty, new DoubleAnimation(0, Height, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        };
        Unloaded += (_, _) => { sun.BeginAnimation(TranslateTransform.XProperty, null); sun.BeginAnimation(TranslateTransform.YProperty, null); };
    }

    /// <summary>The orange little picture in the middle.</summary>
    internal static FrameworkElement Picture(out TranslateTransform sun)
    {
        var ink = new SolidColorBrush(NotesWindow.ClaudeOrange);
        ink.Freeze();
        System.Windows.Shapes.Path Part(string shape) => new() { Data = Geometry.Parse(shape), Stroke = ink, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        var circle = Part("M9.7 9.5a1.7 1.7 0 1 1-3.4 0a1.7 1.7 0 1 1 3.4 0z");
        circle.RenderTransform = sun = new TranslateTransform();
        return new Viewbox
        {
            Width = 34, Height = 34, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas { Width = 24, Height = 24, Children = { Part("M5.5 4h13a3 3 0 0 1 3 3v10a3 3 0 0 1-3 3h-13a3 3 0 0 1-3-3V7a3 3 0 0 1 3-3z"), circle, Part("M3 17l5-4 3.5 3 4.5-5 5 5") } },
        };
    }
}
