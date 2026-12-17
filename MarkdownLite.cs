using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Notchy;

public enum LineKind { Text, H1, H2, H3, Bullet, Check, Raw }

public readonly record struct MdSpan(string Text, bool Bold, bool Italic);

/// <summary>One line of a note, as Notchy Notas shows it.</summary>
public sealed class MdLine
{
    public LineKind Kind { get; set; }
    public bool Checked { get; set; }
    /// <summary>The spaces/tabs before a list mark, kept as they were.</summary>
    public string Indent { get; set; } = "";
    /// <summary>The list mark the file used ("-", "*" or "+").</summary>
    public char Marker { get; set; } = '-';
    /// <summary>A ticked box as the file wrote it ("x" or "X": Obsidian takes both).</summary>
    public char Tick { get; set; } = 'x';
    public List<MdSpan> Spans { get; set; } = new();
    /// <summary>Raw lines: frontmatter and code blocks, drawn dimmer.</summary>
    public bool Dim { get; set; }
    /// <summary>Raw: the line exactly as in the file.</summary>
    public string RawText { get; set; } = "";
}

/// <summary>
/// The part of Markdown Notchy Notas understands: titles (#, ##, ###), lists (- * +), to-dos (- [ ] / - [x]), bold (**)
/// and italic (*). Everything else stays exactly as typed: any line that wouldn't be written back identical is kept raw,
/// so opening and saving a note never changes what the app doesn't show (Obsidian links, tables, code, frontmatter…).
/// </summary>
public static class MarkdownLite
{
    private static readonly Regex Heading = new(@"^(#{1,3}) (.*)$", RegexOptions.Compiled);
    private static readonly Regex Check = new(@"^([ \t]*)([-*+]) \[([ xX])\] (.*)$", RegexOptions.Compiled);
    private static readonly Regex Bullet = new(@"^([ \t]*)([-*+]) (.*)$", RegexOptions.Compiled);
    private static readonly Regex Inline = new(
        @"\*\*\*(?=\S)(.+?)(?<=\S)\*\*\*|\*\*(?=\S)(.+?)(?<=\S)\*\*|\*(?=[^\s*])([^*]+?)(?<=[^\s*])\*", RegexOptions.Compiled);

    /// <summary>A whole note: lines in order, the ones inside frontmatter or code blocks kept raw.</summary>
    public static List<MdLine> ParseDoc(string text)
    {
        var lines = text.Split('\n');
        var result = new List<MdLine>(lines.Length);
        bool front = lines.Length > 1 && lines[0] == "---" && System.Array.IndexOf(lines, "---", 1) > 0;
        bool fence = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string l = lines[i];
            if (front)
            {
                result.Add(RawLine(l, dim: true));
                if (i > 0 && l == "---") front = false;
                continue;
            }
            string t = l.TrimStart();
            if (t.StartsWith("```") || t.StartsWith("~~~"))
            {
                fence = !fence;
                result.Add(RawLine(l, dim: true));
                continue;
            }
            result.Add(fence ? RawLine(l, dim: true) : Parse(l));
        }
        return result;
    }

    public static MdLine RawLine(string l, bool dim = false) => new() { Kind = LineKind.Raw, RawText = l, Dim = dim };

    /// <summary>One line on its own (no frontmatter or code block around it).</summary>
    public static MdLine Parse(string line)
    {
        MdLine md;
        Match m;
        if ((m = Heading.Match(line)).Success)
            md = new MdLine { Kind = m.Groups[1].Length switch { 1 => LineKind.H1, 2 => LineKind.H2, _ => LineKind.H3 }, Spans = Spans(m.Groups[2].Value) };
        else if ((m = Check.Match(line)).Success)
            md = new MdLine { Kind = LineKind.Check, Indent = m.Groups[1].Value, Marker = m.Groups[2].Value[0], Checked = m.Groups[3].Value != " ", Tick = m.Groups[3].Value == "X" ? 'X' : 'x', Spans = Spans(m.Groups[4].Value) };
        else if ((m = Bullet.Match(line)).Success)
            md = new MdLine { Kind = LineKind.Bullet, Indent = m.Groups[1].Value, Marker = m.Groups[2].Value[0], Spans = Spans(m.Groups[3].Value) };
        else
            md = new MdLine { Kind = LineKind.Text, Spans = Spans(line) };
        // the promise: what isn't written back identical is shown (and kept) exactly as typed
        return Emit(md) == line ? md : RawLine(line);
    }

    public static List<MdSpan> Spans(string s)
    {
        var list = new List<MdSpan>();
        int at = 0;
        foreach (Match m in Inline.Matches(s))
        {
            if (m.Index > at) list.Add(new MdSpan(s[at..m.Index], false, false));
            if (m.Groups[1].Success) list.Add(new MdSpan(m.Groups[1].Value, true, true));
            else if (m.Groups[2].Success) list.Add(new MdSpan(m.Groups[2].Value, true, false));
            else list.Add(new MdSpan(m.Groups[3].Value, false, true));
            at = m.Index + m.Length;
        }
        if (at < s.Length) list.Add(new MdSpan(s[at..], false, false));
        return list;
    }

    public static string Emit(MdLine l) => l.Kind switch
    {
        LineKind.Raw => l.RawText,
        LineKind.H1 => "# " + EmitSpans(l.Spans),
        LineKind.H2 => "## " + EmitSpans(l.Spans),
        LineKind.H3 => "### " + EmitSpans(l.Spans),
        LineKind.Bullet => $"{l.Indent}{l.Marker} " + EmitSpans(l.Spans),
        LineKind.Check => $"{l.Indent}{l.Marker} [{(l.Checked ? l.Tick : ' ')}] " + EmitSpans(l.Spans),
        _ => EmitSpans(l.Spans),
    };

    /// <summary>Spans back to text: neighbours with the same look joined, spaces kept outside the marks ("** a**" isn't bold).</summary>
    public static string EmitSpans(IEnumerable<MdSpan> spans)
    {
        var merged = new List<MdSpan>();
        foreach (var s in spans)
        {
            if (s.Text.Length == 0) continue;
            if (merged.Count > 0 && merged[^1].Bold == s.Bold && merged[^1].Italic == s.Italic)
                merged[^1] = merged[^1] with { Text = merged[^1].Text + s.Text };
            else merged.Add(s);
        }
        var sb = new StringBuilder();
        foreach (var s in merged)
        {
            if (!s.Bold && !s.Italic) { sb.Append(s.Text); continue; }
            string core = s.Text.Trim();
            if (core.Length == 0) { sb.Append(s.Text); continue; }
            string mark = s.Bold && s.Italic ? "***" : s.Bold ? "**" : "*";
            int lead = s.Text.Length - s.Text.TrimStart().Length;
            sb.Append(s.Text, 0, lead).Append(mark).Append(core).Append(mark).Append(s.Text[(lead + core.Length)..]);
        }
        return sb.ToString();
    }

    public static string EmitDoc(IEnumerable<MdLine> lines)
    {
        var sb = new StringBuilder();
        bool first = true;
        foreach (var l in lines)
        {
            if (!first) sb.Append('\n');
            sb.Append(Emit(l));
            first = false;
        }
        return sb.ToString();
    }
}
