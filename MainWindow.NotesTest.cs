#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// Notchy Notas, base and editor (NOTCHY_NOTESTEST, quick): files go back byte for byte as they came, edits are written
/// as Markdown, and the editor is drawn. Only a test folder is used: the real "Documentos\Notchy Notas" is never touched.
/// </summary>
public partial class MainWindow
{
    private async Task NotesTestAsync(string folder)
    {
        string log = Path.Combine(folder, "notas.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}" + Environment.NewLine);
        }
        static string Show(string s) => s.Replace("\r", "\\r").Replace("\n", "\\n\n      ");

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // (the samples below use Windows-1252 before NoteFile does)
        string dir = Path.Combine(folder, "notas");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;

        // a test window to hold the editors (they draw only inside one)
        var host = new Border { Width = 520, Padding = new Thickness(22), Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x12, 0x24)) };
        var win = new Window
        {
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight,
            Left = -4000, Top = 0, Content = host,
        };
        win.Show();
        NoteEditor Editor(NoteFile f)
        {
            var ed = new NoteEditor(f.IsMarkdown, NotesColor);
            host.Child = ed;
            ed.Text = f.Text;
            return ed;
        }

        // 1) round trip: open, show, write back — the same bytes
        string md1 = "---\ntags: [ideia]\n---\n# Ideias pro Notchy\n\nUm bloco de notas **próprio**, com a *mesma cara* da ilha.\n\n" +
                     "## Pra fazer\n- [x] Salvar sozinho a cada tecla\n- [ ] Fundo de vidro\n  - [ ] Sub item com recuo\n- Lista comum\n* Outra marca\n\n" +
                     "| a | b |\n|---|---|\n\n```cs\nvar x = 2 * 3 * 4;\n```\nLink [[Outra nota]] e _itálico_ e `código` e 2 * 3.\n" +
                     "Texto com espaço no fim  \n\tTab no começo\n### Título 3\n1. Numerada\n- [X] X maiúsculo\n***negrito e itálico***\n**a****b**\n";
        var samples = new (string name, byte[] bytes, string enc, string eol)[]
        {
            ("ideias.md", new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(md1.Replace("\n", "\r\n"))).ToArray(), "UTF-8 BOM", "CRLF"),
            ("curta.md", Encoding.UTF8.GetBytes("# Só título\n- [ ] item"), "UTF-8", "LF"),
            ("ansi.txt", Encoding.GetEncoding(1252).GetBytes("Café com pão\r\nAçúcar\r\n"), "ANSI", "CRLF"),
            ("utf16.txt", new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("Olá\r\nmundo")).ToArray(), "UTF-16 LE", "CRLF"),
            ("vazia.md", Array.Empty<byte>(), "UTF-8", "CRLF"),
        };
        foreach (var (name, bytes, enc, eol) in samples)
        {
            string p = Path.Combine(dir, name);
            File.WriteAllBytes(p, bytes);
            var f = NoteFile.Load(p);
            Check($"{name} codificação", f.EncodingName == enc && f.EolName == eol, $"{f.EncodingName} {f.EolName}");
            var ed = Editor(f);
            await Task.Delay(50);
            string back = ed.Text;
            Check($"{name} ida e volta no editor", back == f.Text, back == f.Text ? "" : "\n      esperado: " + Show(f.Text) + "\n      veio:     " + Show(back));
            f.Save(back);
            Check($"{name} mesmos bytes ao salvar", File.ReadAllBytes(p).SequenceEqual(bytes));
            Check($"{name} sem mudança por fora", !f.ChangedOnDisk());
            if (name == "ideias.md") await ShotAsync(folder, "notas_editor", 400, host);
        }

        // 2) edits: tick a box, Enter continues the list, Enter on an empty item ends it
        {
            var f = NoteFile.Load(Path.Combine(dir, "curta.md"));
            var ed = Editor(f);
            await Task.Delay(50);
            var item = ed.Lines.ElementAt(1);
            ed.ToggleCheck(item);
            Check("marcar a caixa", ed.Text == "# Só título\n- [x] item", Show(ed.Text));
            ed.Rich!.Focus();
            ed.Rich.CaretPosition = item.ContentEnd;
            ed.BreakLine();
            ed.Rich.CaretPosition.InsertTextInRun("novo");
            Check("Enter continua a lista (caixa vazia)", ed.Text == "# Só título\n- [x] item\n- [ ] novo", Show(ed.Text));
            ed.Rich.CaretPosition = ed.Lines.Last().ContentEnd; // (typing leaves the caret after the text; InsertTextInRun doesn't)
            ed.BreakLine();
            ed.BreakLine();
            Check("Enter no item vazio termina a lista", ed.Text == "# Só título\n- [x] item\n- [ ] novo\n", Show(ed.Text));
            ed.ToggleCheck(ed.Lines.ElementAt(1));
            ed.ToggleCheck(ed.Lines.ElementAt(1));
            Check("desmarcar e marcar de novo", ed.Text == "# Só título\n- [x] item\n- [ ] novo\n", Show(ed.Text));
            await ShotAsync(folder, "notas_edicao", 300, host);
            f.Save(ed.Text);
            Check("salvo com a quebra do arquivo (LF)", File.ReadAllText(f.Path) == "# Só título\n- [x] item\n- [ ] novo\n");
        }

        // 3) bold and line kinds from the toolbar
        {
            string p = Path.Combine(dir, "formatos.md");
            File.WriteAllText(p, "uma palavra aqui");
            var ed = Editor(NoteFile.Load(p));
            await Task.Delay(50);
            var run = (Run)ed.Lines.First().Inlines.FirstInline;
            ed.Rich!.Selection.Select(run.ContentStart.GetPositionAtOffset(4)!, run.ContentStart.GetPositionAtOffset(11)!);
            ed.ToggleBold();
            Check("negrito", ed.Text == "uma **palavra** aqui", Show(ed.Text));
            ed.ToggleItalic();
            Check("negrito e itálico", ed.Text == "uma ***palavra*** aqui", Show(ed.Text));
            ed.ToggleItalic();
            ed.SetKind(LineKind.H2);
            Check("virar título 2", ed.Text == "## uma **palavra** aqui", Show(ed.Text));
            ed.SetKind(LineKind.Check);
            Check("virar tarefa", ed.Text == "- [ ] uma **palavra** aqui", Show(ed.Text));
            ed.SetKind(LineKind.Check);
            Check("tarefa de novo volta a texto", ed.Text == "uma **palavra** aqui", Show(ed.Text));
        }

        // 4) a character ANSI can't hold moves the file to UTF-8 instead of becoming "?"
        {
            var f = NoteFile.Load(Path.Combine(dir, "ansi.txt"));
            f.Save(f.Text + "seta → e emoji 😀\n");
            var again = NoteFile.Load(f.Path);
            Check("ANSI vira UTF-8 quando precisa", again.EncodingName == "UTF-8" && again.Text.Contains("😀"), again.EncodingName);
            File.AppendAllText(f.Path, "mais");
            Check("percebe mudança por fora", f.ChangedOnDisk());
        }

        // 5) the folder: new notes, free names, clean titles, list
        {
            string a = NotesStore.Create(), b = NotesStore.Create();
            Check("nomes livres", Path.GetFileName(a) == "Nova nota.md" && Path.GetFileName(b) == "Nova nota 2.md", $"{Path.GetFileName(a)}, {Path.GetFileName(b)}");
            var nf = NoteFile.Load(b);
            string renamed = nf.Rename("Lista: mercado/feira?");
            Check("renomear com caracteres proibidos", Path.GetFileName(renamed) == "Lista  mercado feira.md", Path.GetFileName(renamed));
            var list = NotesStore.List();
            Check("lista da pasta", list.Count == 8 && list.Any(e => e.Title == "ideias" && e.Preview.StartsWith("Ideias pro Notchy")), $"{list.Count}: " + string.Join(", ", list.Select(e => $"{e.Title}=“{e.Preview}”{(e.IsList ? " (lista)" : "")}")));
        }

        // 6) a .txt is plain text: no marks read into it
        {
            string p = Path.Combine(dir, "plano.txt");
            File.WriteAllText(p, "- [ ] não é caixa\n**não é negrito**");
            var ed = Editor(NoteFile.Load(p));
            Check(".txt fica em texto puro", !ed.Markdown && ed.Text == "- [ ] não é caixa\n**não é negrito**", Show(ed.Text));
            await ShotAsync(folder, "notas_txt", 300, host);
        }

        win.Close();
        File.AppendAllText(log, fails == 0 ? "TUDO OK" + Environment.NewLine : $"{fails} ERRO(S)" + Environment.NewLine);
    }

    /// <summary>
    /// The Notas tab in the island (NOTCHY_NOTESTABTEST, quick): typing saves by itself, boxes, a new note named, an empty
    /// new note dropped, a pin; at the top and on a side. A test folder only; the settings are never saved.
    /// </summary>
    private async Task NotesTabTestAsync(string folder)
    {
        string log = Path.Combine(folder, "notastab.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}" + Environment.NewLine);
        }
        _notesDontCommit = true;
        string dir = Path.Combine(folder, "notas");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        string ideias = Path.Combine(dir, "Ideias pro Notchy.md"), mercado = Path.Combine(dir, "Mercado.md");
        File.WriteAllText(ideias, "Um bloco de notas **próprio**, com a mesma cara da ilha.\n\n## Pra fazer\n- [x] Salvar sozinho a cada tecla\n- [ ] Fundo de vidro igual ao da ilha\n- [ ] Arrastar texto pra dentro");
        File.WriteAllText(mercado, "- [ ] Café\n- [ ] Leite\n- [x] Pão de forma");
        File.WriteAllText(Path.Combine(dir, "Reunião sexta.md"), "Levar prints do novo tema.");
        File.SetLastWriteTime(mercado, DateTime.Now.AddDays(-1));
        S.NotesPinned = new() { ideias };

        await Task.Delay(4000); // (the hello wave first)
        _forcedState = IslandState.Expanded;
        UpdateState();
        await Task.Delay(900);
        SelectTab(Tab.Notes, false);
        Check("abre na fixada", _noteFile?.Path == ideias, _noteFile?.Path ?? "nada");
        await ShotAsync(folder, "nt1_aba", 900);

        // type a new to-do at the end: "Editando…", then saved by itself
        var ed = _noteEditor!;
        FocusNote();
        ed.Rich!.CaretPosition = ed.Lines.Last().ContentEnd;
        ed.BreakLine();
        ed.Rich.CaretPosition.InsertTextInRun("Mandar a nota fixada pra ilha");
        Check("editando antes de salvar", _noteDirty && _noteStatus.Text == Loc.T("notes.editing"), _noteStatus.Text);
        await ShotAsync(folder, "nt2_editando", 150);
        await Task.Delay(1200);
        string text = File.ReadAllText(ideias);
        Check("salvou sozinho", !_noteDirty && text.EndsWith("- [ ] Arrastar texto pra dentro\n- [ ] Mandar a nota fixada pra ilha"), text.Replace("\n", "\\n"));
        ed.ToggleCheck(ed.Lines.ElementAt(4));
        FlushNote();
        Check("caixa marcada salva", File.ReadAllText(ideias).Contains("- [x] Fundo de vidro igual ao da ilha"));
        await ShotAsync(folder, "nt3_salvo", 300);

        // another note from the list
        OpenNote(mercado);
        Check("abre outra nota", _noteTitle.Text == "Mercado" && _noteEditor!.Text == "- [ ] Café\n- [ ] Leite\n- [x] Pão de forma");
        await ShotAsync(folder, "nt4_outra", 400);

        // "+ Nova nota": named in the title box, then written
        NewNote();
        string created = _noteFile!.Path;
        Check("nova nota criada", File.Exists(created) && _noteTitle.Text == Loc.T("notes.new"), Path.GetFileName(created));
        _noteTitle.Text = "Lista nova";
        RenameNote();
        Check("renomeada pelo título", _noteFile.Path == Path.Combine(dir, "Lista nova.md") && File.Exists(_noteFile.Path) && !File.Exists(created), Path.GetFileName(_noteFile.Path));
        _noteEditor!.Rich!.CaretPosition.InsertTextInRun("primeira linha");
        FlushNote();
        Check("nova nota salva", File.ReadAllText(_noteFile.Path) == "primeira linha");
        await ShotAsync(folder, "nt5_nova", 300);

        // a new note left empty goes away when you open another one
        NewNote();
        string empty = _noteFile.Path;
        OpenNote(mercado);
        Check("nova nota vazia some", !File.Exists(empty), Path.GetFileName(empty));
        Check("a nota com texto fica", File.Exists(Path.Combine(dir, "Lista nova.md")));

        // pin
        TogglePin();
        Check("fixar", IsPinned(mercado) && _notesList.Children.Count == 4, $"{_notesList.Children.Count} na lista");
        await ShotAsync(folder, "nt6_fixada", 300);

        // leaving the tab gives the keyboard back
        FocusNote();
        SelectTab(Tab.Home, false);
        Check("sair da aba devolve o teclado", _noteEditor?.IsKeyboardFocusWithin != true);

        // on a side
        var place0 = S.Place;
        S.Place = IslandPlace.Left;
        ApplySettings();
        await Task.Delay(1500);
        _forcedState = IslandState.Expanded;
        UpdateState();
        SelectTab(Tab.Notes, false);
        await ShotAsync(folder, "nt7_lateral", 1200);
        S.Place = place0;
        File.AppendAllText(log, fails == 0 ? "TUDO OK" + Environment.NewLine : $"{fails} ERRO(S)" + Environment.NewLine);
    }
}
#endif
