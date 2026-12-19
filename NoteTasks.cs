using System;
using System.Collections.Generic;
using System.Linq;

namespace Notchy;

/// <summary>The to-dos of a note ("- [ ] …") for the home card: read, tick one, add one. The rest of the note is never touched.</summary>
public static class NoteTasks
{
    public readonly record struct Item(int Line, string Text, bool Done);

    public static List<Item> Read(string note) => MarkdownLite.ParseDoc(note)
        .Select((l, i) => (l, i)).Where(x => x.l.Kind == LineKind.Check)
        .Select(x => new Item(x.i, Plain(x.l), x.l.Checked)).Where(x => x.Text.Length > 0).ToList();

    public static string Plain(MdLine l) => string.Concat(l.Spans.Select(s => s.Text)).Trim();

    /// <summary>The note with <paramref name="task"/> ticked; null when it isn't there to tick anymore. (The note may have changed since: the same words, nearest to where they were.)</summary>
    public static string? Tick(string note, Item task)
    {
        var same = Read(note).Where(t => !t.Done && t.Text == task.Text).ToList();
        if (same.Count == 0) return null;
        int at = same.MinBy(t => Math.Abs(t.Line - task.Line)).Line;
        var lines = note.Split('\n');
        var line = MarkdownLite.Parse(lines[at]);
        line.Checked = true;
        lines[at] = MarkdownLite.Emit(line);
        return string.Join("\n", lines);
    }

    /// <summary>The note with a new to-do before the ones it has, written like the first; with none, at the end.</summary>
    public static string Add(string note, string task)
    {
        task = task.ReplaceLineEndings(" ").Trim();
        var doc = MarkdownLite.ParseDoc(note);
        int at = doc.FindIndex(l => l.Kind == LineKind.Check);
        if (at < 0) return note.TrimEnd('\n') is { Length: > 0 } had ? $"{had}\n- [ ] {task}" : $"- [ ] {task}";
        var lines = note.Split('\n').ToList();
        lines.Insert(at, $"{doc[at].Indent}{doc[at].Marker} [ ] {task}");
        return string.Join("\n", lines);
    }

#if DEBUG
    /// <summary>What failed (nothing: all right).</summary>
    internal static List<string> SelfCheck()
    {
        var bad = new List<string>();
        void Is(string what, string? got, string? want) { if (got != want) bad.Add($"{what}: {got ?? "null"}"); }
        const string note = "---\nx: 1\n---\n# Casa\n- [x] feito\n* [ ] **pão** e leite\n```\n- [ ] código\n```\n- [ ] \n\t- [ ] igual\ntexto\n- [ ] igual\n";
        var items = Read(note);
        Is("lidas", string.Join("|", items.Select(i => $"{i.Line}{i.Text}{i.Done}")), "4feitoTrue|5pão e leiteFalse|10igualFalse|12igualFalse");
        Is("marcar mantém o resto", Tick(note, items[1]), note.Replace("* [ ] **", "* [x] **"));
        Is("duas iguais: a certa", Tick(note, items[3]), note.Replace("texto\n- [ ]", "texto\n- [x]"));
        Is("a nota mudou: só uma marcada", Tick("nova linha\n" + note, items[3])?.Split('\n').Count(l => l.Contains("[x] igual")).ToString(), "1");
        Is("não existe mais", Tick("- [x] pão e leite", items[1]), null);
        Is("entra antes da primeira", Add(note, " novo\n x "), note.Replace("- [x] feito", "- [ ] novo  x\n- [x] feito"));
        Is("nota vazia", Add("", "a"), "- [ ] a");
        Is("sem tarefas: no fim", Add("texto\n\n", "a"), "texto\n- [ ] a");
        return bad;
    }
#endif
}
