using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Notchy;

/// <summary>
/// 3.0: the Copiados search. Word by word, in any order ("I jump" finds "I Pretended to be a NOOB in JUMP TO…"),
/// without minding capitals or accents ("acao" finds "ação"), and the start of a word is enough ("jum"). A word
/// typed wrong finds nothing (on purpose: no guessing). The closest matches come first.
/// </summary>
public static class ClipSearch
{
    /// <summary>Lower case, accents dropped, one character for one (so a place in it is the same place in the text).</summary>
    public static string Fold(string s)
    {
        var chars = new char[s.Length];
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c < 128) chars[i] = char.ToLowerInvariant(c);
            // half of an emoji (or another character past the basic plane): no accent to drop, and alone it can't be normalized (it threw)
            else if (char.IsSurrogate(c)) chars[i] = c;
            else
            {
                string d = c.ToString().Normalize(NormalizationForm.FormD);
                chars[i] = char.ToLowerInvariant(d.Length > 0 && CharUnicodeInfo.GetUnicodeCategory(d[0]) != UnicodeCategory.NonSpacingMark ? d[0] : c);
            }
        }
        return new string(chars);
    }

    public static string[] Words(string query) => Fold(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// How well a (folded) text matches: -1 not at all; 0 the words together, in order; 1 all of them, in order;
    /// 2 all of them, any order. No words: 0.
    /// </summary>
    public static int Rank(string folded, string[] words)
    {
        if (words.Length == 0) return 0;
        if (folded.Contains(string.Join(" ", words), StringComparison.Ordinal)) return 0;
        int pos = 0;
        bool inOrder = true;
        foreach (var w in words)
        {
            if (!folded.Contains(w, StringComparison.Ordinal)) return -1;
            int at = folded.IndexOf(w, pos, StringComparison.Ordinal);
            if (at < 0) inOrder = false;
            else pos = at + w.Length;
        }
        return inOrder ? 1 : 2;
    }

    /// <summary>
    /// Where the words are in a (folded) text, overlaps merged: for highlighting. Each word lights up where it's a whole
    /// word if it is anywhere, else where a word starts with it, else wherever it is ("I" doesn't light every "i").
    /// </summary>
    public static List<(int start, int length)> Spans(string folded, string[] words)
    {
        var hits = new List<(int s, int e)>();
        bool Edge(int i) => i < 0 || i >= folded.Length || !char.IsLetterOrDigit(folded[i]);
        foreach (var w in words)
        {
            var all = new List<int>();
            for (int i = folded.IndexOf(w, StringComparison.Ordinal); i >= 0 && all.Count < 200; i = folded.IndexOf(w, i + w.Length, StringComparison.Ordinal))
                all.Add(i);
            var whole = all.Where(i => Edge(i - 1) && Edge(i + w.Length)).ToList();
            var starts = all.Where(i => Edge(i - 1)).ToList();
            foreach (int i in whole.Count > 0 ? whole : starts.Count > 0 ? starts : all) hits.Add((i, i + w.Length));
        }
        var merged = new List<(int start, int length)>();
        foreach (var (s, e) in hits.OrderBy(h => h.s))
        {
            if (merged.Count > 0 && s <= merged[^1].start + merged[^1].length)
            {
                var last = merged[^1];
                merged[^1] = (last.start, Math.Max(last.length, e - last.start));
            }
            else merged.Add((s, e - s));
        }
        return merged;
    }
}
