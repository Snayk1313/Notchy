using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Documents;
using System.Windows.Media;

namespace Notchy;

/// <summary>What Claude works on in a note, and putting its answer back (formatted, one step for Ctrl+Z).</summary>
public sealed partial class NoteEditor
{
    /// <summary>The note's text is English (the translation goes the other way).</summary>
    internal bool IsEnglish => _english;

    /// <summary>The selection, or the whole note when nothing is selected (<c>Whole</c>).</summary>
    internal (string Text, bool Whole) ClaudeSource()
    {
        string sel = SelectedText.Replace("\r\n", "\n");
        return sel.Trim().Length > 0 ? (sel, false) : (Text, true);
    }

    private const int PutMs = 320;

    /// <summary>
    /// Claude's answer (Markdown) in place of what it worked on (<paramref name="replace"/>) or on new lines below it; the
    /// new text glows in <paramref name="glow"/> and Ctrl+Z takes it all back at once. <paramref name="from"/>: where its lines were
    /// drawn until now (they glide from there).
    /// </summary>
    internal void PutMarkdown(string md, bool replace, Color glow, List<double>? from = null)
    {
        if (IsReadOnly || _view != null) return;
        md = md.Replace("\r\n", "\n").Trim('\n');
        // (what was held is what goes, whatever is selected now; erased meanwhile, nothing goes)
        if (!SelectSource()) replace = false;
        if (_plain != null)
        {
            if (replace)
            {
                if (_plain.SelectionLength == 0) _plain.SelectAll();
                _plain.SelectedText = md;
            }
            else
            {
                int end = _plain.SelectionLength == 0 ? _plain.Text.Length : _plain.SelectionStart + _plain.SelectionLength;
                int nl = _plain.Text.IndexOf('\n', end);
                _plain.Select(nl < 0 ? _plain.Text.Length : nl, 0);
                _plain.SelectedText = "\n" + md;
            }
            _plain.Select(_plain.SelectionStart + _plain.SelectionLength, 0);
            return;
        }
        var rich = _rich!;
        var lines = MarkdownLite.ParseDoc(md);
        var blocks = rich.Document.Blocks;
        var sel = rich.Selection;
        bool whole = sel.Text.Trim().Length == 0;
        var (head, tail) = LinesOf(sel.Start, sel.End);
        var first = whole ? blocks.FirstBlock : head;
        var last = whole ? blocks.LastBlock : tail;
        if (from != null) Note(last?.NextBlock, double.NaN);
        _holdLines = true;
        DropSource();
        Paragraph? top = null, bottom = null;
        (TextPointer From, TextPointer To)? lit = null;
        rich.BeginChange();
        try
        {
            // a few words of one line, rewritten as one line: just those words
            if (replace && !whole && first == last && lines is [{ Kind: LineKind.Text } one])
            {
                string plain = string.Concat(one.Spans.Select(x => x.Text));
                sel.Text = plain;
                lit = (sel.Start, sel.End);
                rich.Selection.Select(sel.End, sel.End);
                return;
            }
            // a picture among the lines that go, which the answer left out, stays (at its end)
            if (replace)
                for (Block? b = first, stop = last?.NextBlock; b != null && b != stop; b = b.NextBlock)
                    if (Pictures(b as Paragraph) is { } row && row.Items.Where(i => !lines.Any(l => l.Images.Any(x => x.Url == i.Url))).ToList() is { Count: > 0 } left)
                        lines.Add(new MdLine { Kind = LineKind.Image, Images = left });
            Block? anchor = replace ? first?.PreviousBlock : last;
            if (replace && first != null)
            {
                // the lines it worked on go (whole lines: the answer is lines too)
                for (Block? b = first, stop = last?.NextBlock; b != null && b != stop;)
                {
                    var next = b.NextBlock;
                    blocks.Remove(b);
                    b = next;
                }
            }
            foreach (var l in lines)
            {
                var np = Build(l);
                if (anchor != null) blocks.InsertAfter(anchor, np);
                else if (blocks.FirstBlock != null) blocks.InsertBefore(blocks.FirstBlock, np);
                else blocks.Add(np);
                anchor = np;
                top ??= np;
                bottom = np;
            }
            if (blocks.FirstBlock == null) blocks.Add(Build(new MdLine()));
            if (top == null || bottom == null) return;
            if (top.Tag is LineTag { Kind: LineKind.Numbered }) Renumber(top);
            rich.CaretPosition = bottom.ContentEnd;
            lit = (TextStart(top), bottom.ContentEnd);
        }
        finally
        {
            rich.EndChange();
            LinesDone(PutMs);
            for (var (p, i) = (top as Block, 0); from != null && p != null && i < from.Count; p = p == bottom ? null : p.NextBlock, i++)
                Slide(p, from[i] - p.ContentStart.GetCharacterRect(LogicalDirection.Forward).Top, PutMs);
            // (after the change: the glow lays the text out)
            if (lit is { } g) Glow(g.From, g.To, glow);
        }
    }
}
