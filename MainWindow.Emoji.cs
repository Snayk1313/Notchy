extern alias EmojiWpf;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using EmojiText = EmojiWpf::Emoji.Wpf.TextBlock;

namespace Notchy;

/// <summary>
/// Emojis in colour in what other apps send: notifications, Copiados, the song's title and artist. WPF draws them in
/// the text's one colour, and the emoji library draws each one from the font's coloured shapes every time it's shown
/// (some 170 ms for a couple of lines: the bell froze). So each emoji is drawn once per size into a picture that's
/// kept, and the text shows that picture between its words. Text without emojis stays plain.
/// </summary>
public partial class MainWindow
{
    private const double EmojiLine = 1.2; // (an emoji's picture, in font sizes: about the height of a line of Inter)

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBlock, string> _emojiTexts = new();
    private static readonly Dictionary<(string emoji, double size), (ImageSource image, double width)> _emojiPictures = new();
    private static bool _plainEmojiForTest; // (snapshot tests: the text as it was, to compare)

    /// <summary>Puts <paramref name="text"/> in <paramref name="tb"/>, its emojis in colour.</summary>
    private static void SetEmojiText(TextBlock tb, string text)
    {
        if (_plainEmojiForTest || !HasEmoji(text))
        {
            tb.Text = text;
            _emojiTexts.Remove(tb);
            _emojiFitKey.Remove(tb);
            _emojiBuilt.Remove(tb);
            return;
        }
        tb.Text = "";
        _emojiTexts.AddOrUpdate(tb, text);
        AddEmojiText(tb.Inlines, text, tb.FontSize);
        _emojiBuilt.AddOrUpdate(tb, tb.Inlines.FirstInline);
        _emojiFitKey.Remove(tb);
        if (!_emojiFitHooked.TryGetValue(tb, out _))
        {
            _emojiFitHooked.Add(tb, new object());
            // its room or its size changed (a longer title, the poster's bigger font): cut again
            tb.SizeChanged += (_, _) => FitEmojiText(tb);
            // (a text sized to what it shows doesn't change when its place grows: its holder does)
            if (tb.Parent is FrameworkElement holder) holder.SizeChanged += (_, _) => FitEmojiText(tb);
        }
        FitEmojiText(tb);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBlock, object> _emojiFitHooked = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBlock, object> _emojiFitKey = new();

    /// <summary>
    /// A one-line text with emojis that ends in "…" when it doesn't fit: WPF's own cut only hides letters, so an
    /// emoji's picture kept showing at the end of a cut title. Here the text is cut where it fits its place (whole
    /// letters and emojis), "…" after it; opened onto more lines, or with room again, it's all of it. It runs again by
    /// itself when its size or its holder's changes.
    /// </summary>
    private static void FitEmojiText(TextBlock tb)
    {
        if (!_emojiTexts.TryGetValue(tb, out var full)) return;
        bool cuts = tb.TextTrimming != TextTrimming.None && tb.TextWrapping == TextWrapping.NoWrap;
        double room = cuts ? EmojiRoom(tb) : double.PositiveInfinity;
        if (cuts && room <= 0) return; // (not laid out yet: its SizeChanged comes back)
        // (the size too: the emojis' pictures are drawn for it, and a bigger font fits fewer letters)
        var key = (room, tb.FontSize, tb.FontWeight);
        if (_emojiFitKey.TryGetValue(tb, out var done) && done.Equals(key)) return;
        _emojiFitKey.AddOrUpdate(tb, key);
        string shown = full;
        bool cut = false;
        if (cuts && EmojiTextWidth(tb, full, false) > room + 0.5)
        {
            // whole letters and whole emojis (a family emoji is several characters): the most of them that fit with "…"
            var parts = new List<string>();
            var each = System.Globalization.StringInfo.GetTextElementEnumerator(full);
            while (each.MoveNext()) parts.Add((string)each.Current);
            int lo = 0, hi = parts.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (EmojiTextWidth(tb, string.Concat(parts.Take(mid)).TrimEnd(), true) <= room + 0.5) lo = mid;
                else hi = mid - 1;
            }
            shown = string.Concat(parts.Take(lo)).TrimEnd();
            cut = true;
        }
        tb.Inlines.Clear();
        AddEmojiText(tb.Inlines, shown, tb.FontSize);
        if (cut) tb.Inlines.Add(new Run("…"));
        _emojiBuilt.AddOrUpdate(tb, tb.Inlines.FirstInline);
    }

    /// <summary>The width its place in the layout gives it (0 before it has one).</summary>
    private static double EmojiRoom(TextBlock tb)
    {
        double room = LayoutInformation.GetLayoutSlot(tb).Width - tb.Margin.Left - tb.Margin.Right - tb.Padding.Left - tb.Padding.Right;
        if (!double.IsNaN(tb.Width)) room = Math.Min(room, tb.Width);
        return Math.Min(room, tb.MaxWidth);
    }
    /// <summary>
    /// How wide <paramref name="text"/> is drawn like <paramref name="like"/> (emojis as their pictures), with "…" after
    /// it or not: its words measured alone, its emojis by their pictures (measuring the emojis as letters makes Windows
    /// look for their font each time, and a whole text block per try was most of the bell's opening).
    /// </summary>
    private static double EmojiTextWidth(TextBlock like, string text, bool ellipsis)
    {
        double w = ellipsis ? WordsWidth(like, "…") : 0;
        if (_plainEmojiForTest || !HasEmoji(text)) return w + WordsWidth(like, text);
        int at = 0;
        foreach (System.Text.RegularExpressions.Match m in EmojiWpf::Emoji.Wpf.EmojiData.MatchOne.Matches(text))
        {
            if (m.Index > at) w += WordsWidth(like, text[at..m.Index]);
            w += EmojiPicture(m.Value, like.FontSize).width;
            at = m.Index + m.Length;
        }
        return at < text.Length ? w + WordsWidth(like, text[at..]) : w;
    }
    /// <summary>How wide <paramref name="words"/> are in <paramref name="like"/>'s font (kept: the bell opens onto the same texts again).</summary>
    internal static double WordsWidth(TextBlock like, string words)
    {
        var key = (words, like.FontFamily, like.FontSize, like.FontWeight, like.FontStyle, like.FontStretch);
        if (_wordsWidths.TryGetValue(key, out double known)) return known;
        if (_wordsWidths.Count > 4000) _wordsWidths.Clear(); // (a long day of notifications: start over)
        return _wordsWidths[key] = new FormattedText(words, System.Globalization.CultureInfo.CurrentUICulture, like.FlowDirection,
            new Typeface(like.FontFamily, like.FontStyle, like.FontWeight, like.FontStretch), like.FontSize, Brushes.White,
            VisualTreeHelper.GetDpi(like).PixelsPerDip).WidthIncludingTrailingWhitespace;
    }
    private static readonly Dictionary<(string, FontFamily, double, FontWeight, FontStyle, FontStretch), double> _wordsWidths = new();

    /// <summary>
    /// Adds <paramref name="text"/> to <paramref name="inlines"/>: its words as <paramref name="run"/> makes them (a
    /// search's highlight, say), its emojis as their pictures.
    /// </summary>
    private static void AddEmojiText(InlineCollection inlines, string text, double size, Func<string, Run>? run = null)
    {
        run ??= words => new Run(words);
        if (text.Length == 0) return;
        if (_plainEmojiForTest || !HasEmoji(text))
        {
            inlines.Add(run(text));
            return;
        }
        int at = 0;
        foreach (System.Text.RegularExpressions.Match m in EmojiWpf::Emoji.Wpf.EmojiData.MatchOne.Matches(text))
        {
            if (m.Index > at) inlines.Add(run(text[at..m.Index]));
            var (image, width) = EmojiPicture(m.Value, size);
            // as tall as the text's line, sitting on its bottom: it lines up with the letters and doesn't make the line taller
            inlines.Add(new InlineUIContainer(new Image { Source = image, Width = width, Height = size * EmojiLine, Stretch = Stretch.Fill })
                { BaselineAlignment = BaselineAlignment.TextBottom });
            at = m.Index + m.Length;
        }
        if (at < text.Length) inlines.Add(run(text[at..]));
    }

    /// <summary>
    /// All of the text given to it, emojis included (with their pictures in it, its Text holds only the words; cut with
    /// "…", only what's left). Its own Text once something else was put in it since.
    /// </summary>
    internal static string ShownText(TextBlock tb) =>
        // (not by whether an emoji's picture is still in it: a "…" that took the last one away made it read as the cut
        // text, which fits, so the "▾" went away, the emoji came back, the "▾" too… for ever, the app frozen)
        _emojiTexts.TryGetValue(tb, out var all) && _emojiBuilt.TryGetValue(tb, out var first) && tb.Inlines.FirstInline == first ? all : tb.Text;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBlock, Inline?> _emojiBuilt = new(); // (the first piece of what was put in it here)

    /// <summary>Could hold an emoji: anything outside the basic plane, the symbol and dingbat blocks, ©/®/‼/⁉, or the emoji variation mark.</summary>
    private static bool HasEmoji(string s)
    {
        foreach (char c in s)
            if (char.IsSurrogate(c) || c is >= '\u2190' and <= '\u2BFF' || c is '\u00A9' or '\u00AE' or '\u203C' or '\u2049' or '\uFE0F') return true;
        return false;
    }

    /// <summary>One emoji drawn in colour, once per size, sharp enough for the island's scale and a 200% screen.</summary>
    private static (ImageSource image, double width) EmojiPicture(string emoji, double size)
    {
        if (_emojiPictures.TryGetValue((emoji, size), out var known)) return known;
        if (_emojiPictures.Count > 1500) _emojiPictures.Clear(); // (days of notifications and lyrics: start over, the ones on screen keep their picture)
        var drawn = new EmojiText { Text = emoji, FontSize = size };
        drawn.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        drawn.Arrange(new Rect(drawn.DesiredSize));
        const double sharp = 3;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(drawn.DesiredSize.Width * sharp)),
            Math.Max(1, (int)Math.Ceiling(drawn.DesiredSize.Height * sharp)), 96 * sharp, 96 * sharp, PixelFormats.Pbgra32);
        bitmap.Render(drawn);
        bitmap.Freeze();
        double height = size * EmojiLine;
        var picture = ((ImageSource)bitmap, drawn.DesiredSize.Height > 0 ? drawn.DesiredSize.Width * height / drawn.DesiredSize.Height : height);
        return _emojiPictures[(emoji, size)] = picture;
    }

    /// <summary>
    /// Reads the emoji list ahead, off the screen's thread (some 400 ms, once): otherwise the first text with an emoji
    /// freezes the island while it loads. Plain data, nothing of the screen's; failing only means the first one pays.
    /// </summary>
    private static Task WarmEmojis() => Task.Run(() =>
    {
        try { _ = EmojiWpf::Emoji.Wpf.EmojiData.AllEmoji; } catch { }
    });
}

