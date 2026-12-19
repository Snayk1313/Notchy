using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Notchy;

public enum LineKind { Text, H1, H2, H3, Bullet, Check, Raw, Numbered, Image }

public readonly record struct MdSpan(string Text, bool Bold, bool Italic, bool Strike = false, string? Url = null)
{
    public bool SameLook(MdSpan o) => Bold == o.Bold && Italic == o.Italic && Strike == o.Strike && Url == o.Url;
}

/// <summary>A picture: <c>![Alt](Url)</c>; Alt may end in its width, as Obsidian writes it ("praia|300").</summary>
public readonly record struct MdImage(string Alt, string Url)
{
    public int? Width => Alt.LastIndexOf('|') is >= 0 and var i && int.TryParse(Alt[(i + 1)..], out int w) && w > 0 ? w : null;
    public MdImage Sized(int? w)
    {
        string name = Width == null ? Alt : Alt[..Alt.LastIndexOf('|')];
        return this with { Alt = w is { } n ? $"{name}|{n}" : name };
    }
}

/// <summary>One line of a note, as Notchy Notas shows it.</summary>
public sealed class MdLine
{
    public LineKind Kind { get; set; }
    public bool Checked { get; set; }
    /// <summary>The spaces/tabs before a list mark, kept as they were.</summary>
    public string Indent { get; set; } = "";
    /// <summary>The list mark the file used ("-", "*" or "+"); a numbered line's "." or ")".</summary>
    public char Marker { get; set; } = '-';
    /// <summary>A ticked box as the file wrote it ("x" or "X": Obsidian takes both).</summary>
    public char Tick { get; set; } = 'x';
    /// <summary>A numbered line's number.</summary>
    public int Number { get; set; } = 1;
    public List<MdSpan> Spans { get; set; } = new();
    /// <summary>Image: the line's pictures, side by side when there's more than one.</summary>
    public List<MdImage> Images { get; set; } = new();
    /// <summary>Raw lines: frontmatter and code blocks, drawn dimmer.</summary>
    public bool Dim { get; set; }
    /// <summary>Raw: the line exactly as in the file.</summary>
    public string RawText { get; set; } = "";
}

/// <summary>
/// The part of Markdown Notchy Notas understands: titles (#, ##, ###), lists (- * +, 1.), to-dos (- [ ] / - [x]), bold (**),
/// italic (*), struck (~~) and links ([text](address)). Everything else stays exactly as typed: any line that wouldn't be written back identical is kept raw,
/// so opening and saving a note never changes what the app doesn't show (Obsidian links, tables, code, frontmatter…).
/// </summary>
public static class MarkdownLite
{
    private static readonly Regex Heading = new(@"^(#{1,3}) (.*)$", RegexOptions.Compiled);
    private static readonly Regex Check = new(@"^([ \t]*)([-*+]) \[([ xX])\] (.*)$", RegexOptions.Compiled);
    private static readonly Regex Bullet = new(@"^([ \t]*)([-*+]) (.*)$", RegexOptions.Compiled);
    private static readonly Regex Numbered = new(@"^([ \t]*)(\d{1,9})([.)]) (.*)$", RegexOptions.Compiled);
    private static readonly Regex Pictures = new(@"^!\[([^\]\n]*)\]\(([^()\s]+)\)(?: !\[([^\]\n]*)\]\(([^()\s]+)\))*$", RegexOptions.Compiled);
    private static readonly Regex Picture = new(@"!\[([^\]\n]*)\]\(([^()\s]+)\)", RegexOptions.Compiled);
    private static readonly Regex Inline = new(
        @"\[([^\]\n]+)\]\(([^()\s]+)\)|\*\*\*(?=\S)(.+?)(?<=\S)\*\*\*|\*\*(?=\S)(.+?)(?<=\S)\*\*|~~(?=\S)(.+?)(?<=\S)~~|\*(?=[^\s*])([^*]+?)(?<=[^\s*])\*", RegexOptions.Compiled);

    public static bool IsList(LineKind k) => k is LineKind.Bullet or LineKind.Check or LineKind.Numbered;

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
        if (line.StartsWith("![") && Pictures.IsMatch(line) && ImagesIn(line) is { Count: > 0 } pics)
            md = new MdLine { Kind = LineKind.Image, Images = pics };
        else if ((m = Heading.Match(line)).Success)
            md = new MdLine { Kind = m.Groups[1].Length switch { 1 => LineKind.H1, 2 => LineKind.H2, _ => LineKind.H3 }, Spans = Spans(m.Groups[2].Value) };
        else if ((m = Check.Match(line)).Success)
            md = new MdLine { Kind = LineKind.Check, Indent = m.Groups[1].Value, Marker = m.Groups[2].Value[0], Checked = m.Groups[3].Value != " ", Tick = m.Groups[3].Value == "X" ? 'X' : 'x', Spans = Spans(m.Groups[4].Value) };
        else if ((m = Numbered.Match(line)).Success && int.TryParse(m.Groups[2].Value, out int n))
            md = new MdLine { Kind = LineKind.Numbered, Indent = m.Groups[1].Value, Number = n, Marker = m.Groups[3].Value[0], Spans = Spans(m.Groups[4].Value) };
        else if ((m = Bullet.Match(line)).Success)
            md = new MdLine { Kind = LineKind.Bullet, Indent = m.Groups[1].Value, Marker = m.Groups[2].Value[0], Spans = Spans(m.Groups[3].Value) };
        else
            md = new MdLine { Kind = LineKind.Text, Spans = Spans(line) };
        // the promise: what isn't written back identical is shown (and kept) exactly as typed
        return Emit(md) == line ? md : RawLine(line);
    }

    /// <summary>The line's pictures; none when one of them is on the internet (never fetched) or isn't a picture file: the line stays text.</summary>
    public static List<MdImage> ImagesIn(string line)
    {
        var list = new List<MdImage>();
        foreach (Match m in Picture.Matches(line)) list.Add(new MdImage(m.Groups[1].Value, m.Groups[2].Value));
        return list.TrueForAll(i => !i.Url.Contains(':') && NotePictures.IsPicture(i.Url)) ? list : new();
    }

    public static List<MdSpan> Spans(string s)
    {
        var list = new List<MdSpan>();
        Spans(s, default(MdSpan) with { Text = "" }, list);
        return list;
    }

    /// <summary>Marks inside marks ("~~**a**~~", a bold word in a link) add up.</summary>
    private static void Spans(string s, MdSpan look, List<MdSpan> into)
    {
        int at = 0;
        foreach (Match m in Inline.Matches(s))
        {
            if (m.Index > at) into.Add(look with { Text = s[at..m.Index] });
            if (m.Groups[1].Success && look.Url == null) Spans(m.Groups[1].Value, look with { Url = m.Groups[2].Value }, into);
            else if (m.Groups[1].Success) into.Add(look with { Text = m.Value });
            else if (m.Groups[3].Success) Spans(m.Groups[3].Value, look with { Bold = true, Italic = true }, into);
            else if (m.Groups[4].Success) Spans(m.Groups[4].Value, look with { Bold = true }, into);
            else if (m.Groups[5].Success) Spans(m.Groups[5].Value, look with { Strike = true }, into);
            else Spans(m.Groups[6].Value, look with { Italic = true }, into);
            at = m.Index + m.Length;
        }
        if (at < s.Length) into.Add(look with { Text = s[at..] });
    }

    public static string Emit(MdLine l) => l.Kind switch
    {
        LineKind.Raw => l.RawText,
        LineKind.Image => string.Join(' ', l.Images.ConvertAll(i => $"![{i.Alt}]({i.Url})")),
        LineKind.H1 => "# " + EmitSpans(l.Spans),
        LineKind.H2 => "## " + EmitSpans(l.Spans),
        LineKind.H3 => "### " + EmitSpans(l.Spans),
        LineKind.Bullet => $"{l.Indent}{l.Marker} " + EmitSpans(l.Spans),
        LineKind.Check => $"{l.Indent}{l.Marker} [{(l.Checked ? l.Tick : ' ')}] " + EmitSpans(l.Spans),
        LineKind.Numbered => $"{l.Indent}{l.Number}{l.Marker} " + EmitSpans(l.Spans),
        _ => EmitSpans(l.Spans),
    };

    /// <summary>Spans back to text: neighbours with the same look joined, spaces kept outside the marks ("** a**" isn't bold).</summary>
    public static string EmitSpans(IEnumerable<MdSpan> spans)
    {
        var merged = new List<MdSpan>();
        foreach (var s in spans)
        {
            if (s.Text.Length == 0) continue;
            if (merged.Count > 0 && merged[^1].SameLook(s))
                merged[^1] = merged[^1] with { Text = merged[^1].Text + s.Text };
            else merged.Add(s);
        }
        var sb = new StringBuilder();
        for (int i = 0; i < merged.Count; i++)
        {
            string? url = merged[i].Url;
            if (url == null) { Styled(sb, merged[i]); continue; }
            // a link: its neighbours with the same address are one [text](address), their looks inside
            sb.Append('[');
            for (; i < merged.Count && merged[i].Url == url; i++) Styled(sb, merged[i] with { Url = null });
            i--;
            sb.Append("](").Append(url).Append(')');
        }
        return sb.ToString();
    }

    private static void Styled(StringBuilder sb, MdSpan s)
    {
        if (!s.Bold && !s.Italic && !s.Strike) { sb.Append(s.Text); return; }
        string core = s.Text.Trim();
        if (core.Length == 0) { sb.Append(s.Text); return; }
        string mark = s.Bold && s.Italic ? "***" : s.Bold ? "**" : s.Italic ? "*" : "";
        string strike = s.Strike ? "~~" : "";
        int lead = s.Text.Length - s.Text.TrimStart().Length;
        sb.Append(s.Text, 0, lead).Append(strike).Append(mark).Append(core).Append(mark).Append(strike).Append(s.Text[(lead + core.Length)..]);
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
