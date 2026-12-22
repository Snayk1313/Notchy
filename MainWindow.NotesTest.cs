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

        // the search: title and text, without accents; the "+" gives its room; a new note ends it
        string Names() => string.Join("|", _notesList.Children.OfType<Border>().Select(r => Path.GetFileNameWithoutExtension((string)r.Tag)));
        string everything = Names();
        double narrow = _notesSearch.ActualWidth;
        _notesSearch.Focus();
        _notesSearch.Text = "reuniao";
        await ShotAsync(folder, "nt8_busca", 600);
        Check("busca sem acento", Names() == "Reunião sexta", Names());
        Check("a parte achada acende", _notesList.Children.OfType<Border>().First().Child is DockPanel d && d.Children.OfType<TextBlock>().Last().Inlines.OfType<System.Windows.Documents.Run>().Any(r => r.Text == "Reunião" && r.FontWeight == FontWeights.SemiBold));
        Check("campo cresce, + sai", _notesSearch.ActualWidth > narrow + 30 && _newNoteSlot.Opacity < 0.01 && !_newNoteSlot.IsHitTestVisible, $"{narrow:0} → {_notesSearch.ActualWidth:0}");
        Check("nota aberta fora da busca: sem destaque", !_notesSel.IsVisible && _noteTitle.Text == "Mercado");
        _notesSearch.Text = "prints";
        Check("busca no texto", Names() == "Reunião sexta", Names());
        _notesSearch.Text = "zzz";
        await ShotAsync(folder, "nt9_nada", 500);
        Check("nada encontrado", _notesList.Children.Count == 1 && _notesList.Children[0] is TextBlock no && no.Text == Loc.T("notes.notfound"));
        EndNotesSearch();
        await Task.Delay(600);
        Check("limpar traz tudo", Names() == everything && !_notesSearch.IsKeyboardFocused && _notesSel.IsVisible, Names());
        Check("+ volta", Math.Abs(_notesSearch.ActualWidth - narrow) < 1 && _newNoteSlot.Opacity > 0.99 && _newNoteSlot.IsHitTestVisible, $"{_notesSearch.ActualWidth:0}");
        _notesSearch.Text = "prints";
        NewNote();
        await ShotAsync(folder, "nt10_nova_chega", 120);
        Check("nota nova limpa a busca", _notesSearch.Text == "" && Names().Contains(Loc.T("notes.new")), Names());
        await Task.Delay(1300);
        Check("a luz da nova apaga", _notesSel.Effect == null && _notesSel.Opacity > 0.99);

        // the open note's color is its tag's
        OpenNote(mercado);
        await Task.Delay(500);
        Check("sem etiqueta: rosa", ((SolidColorBrush)_notesSel.Background).Color == Color.FromArgb(0x42, NotesColor.R, NotesColor.G, NotesColor.B), ((SolidColorBrush)_notesSel.Background).Color.ToString());
        var tag = NoteTags.Named("Casa de teste", 4); // (in this process only)
        NoteTags.Put(mercado, tag);
        RefreshNotes();
        await ShotAsync(folder, "nt11_etiqueta", 500);
        var ink = tag.Ink;
        Check("destaque na cor da etiqueta", Color.AreClose(((SolidColorBrush)_notesSel.Background).Color, Color.FromArgb(0x42, ink.R, ink.G, ink.B)), ((SolidColorBrush)_notesSel.Background).Color.ToString());
        Check("data na cor da etiqueta", ((SolidColorBrush)_noteMeta.Inlines.First().Foreground).Color == NotesWindow.Pale(ink));
        double Right(FrameworkElement el) => el.TranslatePoint(new Point(el.ActualWidth, 0), _notesTab).X;
        Check("lista acaba onde o + acaba", Math.Abs(Right(_notesSel) - Right(_newNote)) < 1, $"{Right(_notesSel):0.0} e {Right(_newNote):0.0}");
        Check("data sem 'Fixada'", _noteMeta.Inlines.OfType<System.Windows.Documents.Run>().First().Text.Length > 0 && !_noteMeta.Text.Contains(Loc.T("notes.pinned")), _noteMeta.Text);

        // leaving the tab gives the keyboard back and forgets the search
        _notesSearch.Text = "prints";
        _notesSearch.Focus();
        SelectTab(Tab.Home, false);
        Check("sair da aba limpa a busca", _notesSearch.Text == "" && !_notesSearch.IsKeyboardFocused);
        SelectTab(Tab.Notes, false);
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

    /// <summary>
    /// The Notchy Notas window (NOTCHY_NOTESWINTEST, quick): notes save themselves, find/replace, a .txt from elsewhere
    /// (Ctrl+S, draft kept when left and put back), changed outside, new + rename + pin, search, zoom, "Abrir na janela"
    /// from the island. Test folders only; the settings are never saved; nothing goes to the Recycle Bin.
    /// </summary>
    private async Task NotesWindowTestAsync(string folder)
    {
        string log = Path.Combine(folder, "notasjanela.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}" + Environment.NewLine);
        }
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas"), outside = Path.Combine(folder, "fora");
        foreach (var d in new[] { dir, outside, Path.Combine(folder, "rascunhos") }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        string ideias = Path.Combine(dir, "Ideias pro Notchy.md"), mercado = Path.Combine(dir, "Mercado.md"), txt = Path.Combine(outside, "lista.txt");
        File.WriteAllText(ideias, "Um bloco de notas **próprio**, com a mesma cara da ilha.\n\n## Pra fazer\n- [x] Salvar sozinho a cada tecla\n- [ ] Fundo de vidro igual ao da ilha\n- [ ] Arrastar texto pra dentro");
        File.WriteAllText(mercado, "- [ ] Café\n- [ ] Leite\n- [x] Pão de forma");
        File.WriteAllText(Path.Combine(dir, "Reunião sexta.md"), "Levar prints do novo tema.");
        File.WriteAllText(txt, "linha um\r\nlinha dois\r\n", new System.Text.UTF8Encoding(false));
        File.SetLastWriteTime(mercado, DateTime.Now.AddDays(-1));
        S.NotesPinned = new() { ideias };
        S.NotesRecent = new();
        S.NotesWindow = "";
        await Task.Delay(3000);

        var w = NotesWindow.Open();
        await Task.Delay(1500);
        // NOTCHY_NOTESWINHOLD: the window stays open to measure the CPU: 30 s still, then 15 s with a letter every 100 ms
        if (Environment.GetEnvironmentVariable("NOTCHY_NOTESWINHOLD") == "1")
        {
            File.AppendAllText(log, $"parada {DateTime.Now:HH:mm:ss}" + Environment.NewLine);
            await Task.Delay(30000);
            File.AppendAllText(log, $"digitando {DateTime.Now:HH:mm:ss}" + Environment.NewLine);
            var held = w.TestEditor!;
            held.Rich!.CaretPosition = held.Lines.Last().ContentEnd;
            for (int i = 0; i < 150; i++) { held.Rich.CaretPosition.InsertTextInRun("a"); held.Rich.CaretPosition = held.Lines.Last().ContentEnd; await Task.Delay(100); }
            File.AppendAllText(log, $"fim {DateTime.Now:HH:mm:ss}" + Environment.NewLine);
            w.Close();
            return;
        }
        Check("abre na fixada", w.TestFile?.Path == ideias, w.TestFile?.Path ?? "nada");
        Check("rodapé", w.TestFoot.StartsWith("29 palavras | 1 de 3 feitas | Markdown · UTF-8 · LF"), w.TestFoot);
        Check("editada/criada", w.TestMeta.StartsWith("Editada hoje, ") && w.TestMeta.Contains("Criada hoje") && !w.TestCreatedShown, w.TestMeta);
        Check("barra de formatação na nota", w.TestFormat);
        await ShotAsync(folder, "nw1_janela", 200, w.TestRoot);
        GrabWindow(w, Path.Combine(folder, "nw1_vidro.png"));

        // a note saves itself
        var ed = w.TestEditor!;
        ed.Rich!.CaretPosition = ed.Lines.Last().ContentEnd;
        ed.BreakLine();
        ed.Rich.CaretPosition.InsertTextInRun("Mandar a nota fixada pra ilha");
        Check("editando", w.TestStatus == Loc.T("notes.editing"), w.TestStatus);
        await Task.Delay(1300);
        Check("salvou sozinha", w.TestStatus == Loc.T("notes.saved") && File.ReadAllText(ideias).EndsWith("- [ ] Mandar a nota fixada pra ilha"), w.TestStatus);
        Check("contagem atualizada", w.TestFoot.Contains("1 de 4 feitas"), w.TestFoot);

        // find and replace
        w.TestFind("vidro", null);
        Check("buscar acha", string.Equals(ed.TestHit, "vidro", StringComparison.OrdinalIgnoreCase), ed.TestHit);
        w.TestFind("ilha", "Ilha");
        Check("substituir todas", w.TestFindInfo == Loc.F("notes.replaced", 3), w.TestFindInfo);
        await ShotAsync(folder, "nw2_buscar", 300, w.TestRoot);
        w.TestFind("zzz", null);
        Check("nada encontrado", w.TestFindInfo == Loc.T("notes.notfound"), w.TestFindInfo);
        await Task.Delay(1000);
        Check("substituição salva", File.ReadAllText(ideias).Contains("mesma cara da Ilha."));

        // a .txt from elsewhere: only Ctrl+S writes it
        w.OpenFile(txt);
        await Task.Delay(300);
        Check("txt aberto", w.TestTitle.Text == "lista.txt" && !w.TestFormat && w.TestTitle.IsReadOnly, w.TestTitle.Text);
        Check("txt nos recentes", S.NotesRecent.FirstOrDefault() == txt);
        Check("txt rodapé", w.TestFoot.Contains("UTF-8 · CRLF"), w.TestFoot);
        var plain = w.TestEditor!.Plain!;
        plain.CaretIndex = plain.Text.Length;
        plain.SelectedText = "linha três";
        Check("txt não salvo", w.TestStatus == Loc.T("notes.unsaved"), w.TestStatus);
        await Task.Delay(1200);
        Check("txt não se salva sozinho", File.ReadAllText(txt) == "linha um\r\nlinha dois\r\n");
        await ShotAsync(folder, "nw3_txt", 100, w.TestRoot);

        // left unsaved: a draft, put back when it opens again
        w.OpenFile(mercado);
        Check("arquivo intacto ao sair", File.ReadAllText(txt) == "linha um\r\nlinha dois\r\n");
        w.OpenFile(txt);
        await Task.Delay(200);
        Check("rascunho volta", w.TestEditor!.Plain!.Text.EndsWith("linha três") && w.TestBar == Loc.T("notes.draft"), w.TestBar ?? "sem aviso");
        await ShotAsync(folder, "nw4_rascunho", 200, w.TestRoot);
        w.TestSave();
        Check("Ctrl+S grava (CRLF mantido)", File.ReadAllText(txt) == "linha um\r\nlinha dois\r\nlinha três" && w.TestBar == null && w.TestStatus == Loc.T("notes.saved"));
        Check("rascunho apagado", Directory.GetFiles(NoteDrafts.Folder).Length == 0);

        // changed by another program
        await Task.Delay(1100);
        File.WriteAllText(txt, "mudou lá fora");
        File.SetLastWriteTime(txt, DateTime.Now.AddSeconds(5));
        w.TestCheckDisk();
        Check("recarrega sozinho sem mudanças aqui", w.TestEditor!.Plain!.Text == "mudou lá fora");
        w.TestEditor!.Plain!.SelectedText = "meu ";
        File.WriteAllText(txt, "mudou de novo");
        File.SetLastWriteTime(txt, DateTime.Now.AddSeconds(10));
        w.TestCheckDisk();
        Check("com mudanças aqui, pergunta", w.TestBar == Loc.T("notes.changed"), w.TestBar ?? "sem aviso");
        await ShotAsync(folder, "nw5_mudou", 200, w.TestRoot);
        w.TestBarButton(1); // Manter o meu
        Check("manter o meu", w.TestBar == null && w.TestEditor!.Plain!.Text.StartsWith("meu "));
        w.TestCheckDisk();
        Check("não pergunta de novo", w.TestBar == null);
        w.TestSave();
        Check("o meu gravado", File.ReadAllText(txt).StartsWith("meu mudou lá fora"), File.ReadAllText(txt));

        // new note, renamed, pinned; search; zoom
        w.TestNew();
        await Task.Delay(300);
        string created = w.TestFile!.Path;
        Check("nova nota", File.Exists(created) && w.TestTitle.IsKeyboardFocused, Path.GetFileName(created));
        w.TestTitle.Text = "Diário";
        w.TestEditor!.Focus(); // (leaving the title renames)
        await Task.Delay(200);
        Check("renomeada", w.TestFile.Path == Path.Combine(dir, "Diário.md") && !File.Exists(created), Path.GetFileName(w.TestFile.Path));
        w.TestEditor!.Rich!.CaretPosition.InsertTextInRun("Hoje testei a janela.");
        w.TestPin();
        Check("fixada", S.NotesPinned.FirstOrDefault() == w.TestFile.Path && File.ReadAllText(w.TestFile.Path) == "Hoje testei a janela.");
        w.TestSearch("café");
        Check("busca no texto", w.TestRows == 1, $"{w.TestRows} na lista");
        await ShotAsync(folder, "nw6_busca_lista", 200, w.TestRoot);
        w.TestSearch("");
        w.TestZoom(1.3);
        Check("zoom", w.TestFoot.EndsWith("130%"), w.TestFoot);
        await ShotAsync(folder, "nw7_nova", 200, w.TestRoot);
        w.TestZoom(1);

        // a picture dropped in doesn't open as text; a recent file comes out of the list with its X
        string png = Path.Combine(outside, "foto.png");
        File.WriteAllBytes(png, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52 });
        w.OpenFile(png);
        await Task.Delay(300);
        Check("imagem não abre como texto", w.TestFile?.Path != png && w.TestBar == Loc.F("notes.nottext", "foto.png") && !S.NotesRecent.Contains(png), w.TestBar ?? "sem aviso");
        await ShotAsync(folder, "nw9_imagem", 200, w.TestRoot);
        w.OpenFile(txt);
        await Task.Delay(200);
        w.TestForget(txt);
        await Task.Delay(300);
        Check("tirar dos recentes fecha e some da lista", w.TestFile?.Path != txt && !S.NotesRecent.Any(p => string.Equals(p, txt, StringComparison.OrdinalIgnoreCase)), w.TestFile?.Path ?? "nada");

        // a new note left empty goes away
        w.TestNew();
        string empty = w.TestFile!.Path;
        w.OpenFile(mercado);
        Check("nova vazia some", !File.Exists(empty));
        w.Close();
        Check("fechou", NotesWindow.Current == null && S.NotesWindow.Length > 0, S.NotesWindow);

        // "Abrir na janela" from the island
        _forcedState = IslandState.Expanded;
        UpdateState();
        await Task.Delay(800);
        SelectTab(Tab.Notes, false);
        OpenNote(mercado);
        OpenNoteInWindow();
        await Task.Delay(800);
        Check("abrir na janela pela ilha", NotesWindow.Current?.TestFile?.Path == mercado, NotesWindow.Current?.TestFile?.Path ?? "nada");
        NotesWindow.Current?.Close();
        File.AppendAllText(log, fails == 0 ? "TUDO OK" + Environment.NewLine : $"{fails} ERRO(S)" + Environment.NewLine);
    }

    /// <summary>
    /// How long the notes hold the screen (NOTCHY_NOTESPERFTEST, ~1 min): the island's Notes tab the first time, then
    /// switching between two long .md notes in the window, the speller off, on, and on without the own dictionary.
    /// A timer every 10 ms tells the longest gap (the screen frozen). Settings never saved.
    /// </summary>
    private async Task NotesPerfTestAsync(string folder)
    {
        string log = Path.Combine(folder, "notasperf.txt");
        File.WriteAllText(log, "");
        void Log(string t) => File.AppendAllText(log, t + Environment.NewLine);
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        var words = "casa rapido projeto ideia janela teclado música notas lista tarefa amanhã reunião".Split(' ');
        string Long(int seed)
        {
            var r = new Random(seed);
            var sb = new System.Text.StringBuilder();
            for (int l = 0; l < 160; l++)
            {
                string line = string.Join(" ", Enumerable.Range(0, 12).Select(_ => words[r.Next(words.Length)]));
                sb.Append(l % 20 == 0 ? "## " + line : l % 3 == 0 ? "- [ ] " + line : l % 3 == 1 ? "- **" + line + "**" : line).Append('\n');
            }
            return sb.ToString();
        }
        string a = Path.Combine(dir, "Longa A.md"), b = Path.Combine(dir, "Longa B.md");
        File.WriteAllText(a, Long(1));
        File.WriteAllText(b, Long(2));
        File.SetLastWriteTime(a, DateTime.Now.AddDays(-1));
        File.SetLastWriteTime(b, DateTime.Now.AddDays(-1));
        string c = Path.Combine(dir, "Curta.md"), d = Path.Combine(dir, "Curta 2.md");
        File.WriteAllText(c, "Uma nota **curta** com erro: tsete.\n- [ ] tarefa");
        File.WriteAllText(d, "Outra nota curta.\n## Título");
        S.NotesPinned = new();
        S.NotesRecent = new();
        await _notesWarm;

        double worst = 0;
        var last = System.Diagnostics.Stopwatch.StartNew();
        var probe = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(10) };
        probe.Tick += (_, _) => { worst = Math.Max(worst, last.Elapsed.TotalMilliseconds); last.Restart(); };
        probe.Start();
        async Task<string> Watch(Action act, int ms)
        {
            await Task.Delay(100);
            worst = 0; last.Restart();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            act();
            double call = sw.Elapsed.TotalMilliseconds;
            await Task.Delay(ms);
            return $"chamada {call:0} ms, pior parada {Math.Max(worst, call):0} ms";
        }

        S.NotesSpell = true;
        _forcedState = IslandState.Expanded;
        UpdateState();
        await Task.Delay(1000);
        {
            var gaps = new System.Collections.Generic.List<double>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double prev = 0;
            EventHandler tick = (_, _) => { double now = clock.Elapsed.TotalMilliseconds; gaps.Add(now - prev); prev = now; };
            CompositionTarget.Rendering += tick;
            Log("aba Notas na ilha (1ª vez): " + await Watch(() => { prev = clock.Elapsed.TotalMilliseconds; SelectTab(Tab.Notes, true); }, 600));
            CompositionTarget.Rendering -= tick;
            var g = gaps.Where(x => x > 0).ToList();
            Log($"   quadros na abertura da aba: {g.Count(x => x < 500)} em ~600 ms, maior intervalo {(g.Count > 0 ? g.Max() : 0):0} ms, acima de 25 ms: {g.Count(x => x > 25)}");
            await Task.Delay(1500);
        }
        Log("aba Notas na ilha (outra nota curta): " + await Watch(() => OpenNote(d), 2500));
        Log("aba Notas na ilha (nota longa): " + await Watch(() => OpenNote(b), 2500));
        SelectTab(Tab.Music, false);
        _forcedState = null;
        UpdateState();

        var w = NotesWindow.Open();
        await Task.Delay(1500);
        foreach (var (name, spell) in new[] { ("corretor desligado", false), ("corretor ligado", true) })
        {
            S.NotesSpell = spell;
            for (int i = 0; i < 3; i++) Log($"{name}, curtas, troca {i + 1}: " + await Watch(() => w.OpenFile(i % 2 == 0 ? c : d), 2500));
            for (int i = 0; i < 3; i++)
            {
                Log($"{name}, troca {i + 1}: " + await Watch(() => w.OpenFile(i % 2 == 0 ? a : b), 2500));
            }
        }
        // copies of the user's own pinned notes (read only; NOTCHY_PERFNOTES = their paths, separated by |)
        if (Environment.GetEnvironmentVariable("NOTCHY_PERFNOTES") is { Length: > 0 } real)
        {
            var copies = real.Split('|').Select((src, n) => { string to = Path.Combine(dir, $"Real {n}.md"); File.Copy(src, to, true); return to; }).ToList();
            foreach (var spell in new[] { true, false })
            {
                S.NotesSpell = spell;
                for (int i = 0; i < 6; i++)
                {
                    await Task.Delay(700);
                    var gaps = new System.Collections.Generic.List<double>();
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    double prev = 0;
                    EventHandler tick = (_, _) => { double now = clock.Elapsed.TotalMilliseconds; gaps.Add(now - prev); prev = now; };
                    CompositionTarget.Rendering += tick;
                    prev = clock.Elapsed.TotalMilliseconds;
                    w.OpenFile(copies[i % copies.Count]);
                    double call = clock.Elapsed.TotalMilliseconds - prev;
                    var lay = System.Diagnostics.Stopwatch.StartNew();
                    w.UpdateLayout();
                    double layout = lay.Elapsed.TotalMilliseconds;
                    await Task.Delay(450);
                    CompositionTarget.Rendering -= tick;
                    Log($"notas reais, corretor {(spell ? "ligado" : "desligado")}: chamada {call:0} ms, layout depois {layout:0} ms, {gaps.Count} quadros, maior {gaps.Max():0} ms, intervalos: {string.Join(" ", gaps.Take(6).Select(g => g.ToString("0")))}");
                }
            }
        }

        // the switch's slide: frames drawn in its 320 ms (165 Hz screen: ~50 when smooth) and the longest gap between two
        foreach (var spell in new[] { false, true })
        {
            S.NotesSpell = spell;
            for (int i = 0; i < 4; i++)
            {
                await Task.Delay(800);
                var gaps = new System.Collections.Generic.List<double>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                double prev = 0;
                EventHandler tick = (_, _) => { double now = clock.Elapsed.TotalMilliseconds; gaps.Add(now - prev); prev = now; };
                CompositionTarget.Rendering += tick;
                w.OpenFile(i % 2 == 0 ? c : d);
                prev = clock.Elapsed.TotalMilliseconds;
                await Task.Delay(400);
                CompositionTarget.Rendering -= tick;
                Log($"animação da troca, corretor {(spell ? "ligado" : "desligado")}: {gaps.Count(g => g > 0)} quadros, maior intervalo {(gaps.Count > 0 ? gaps.Max() : 0):0} ms");
            }
        }
        foreach (var spell in new[] { false, true })
        {
            S.NotesSpell = spell;
            w.OpenFile(a);
            await Task.Delay(1500);
            var rich = w.TestEditor!.Rich!;
            rich.Focus();
            rich.CaretPosition = rich.Document.ContentEnd;
            worst = 0; last.Restart();
            void Type(string t) => System.Windows.Input.TextCompositionManager.StartComposition(new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, rich, t));
            foreach (char ch in "escrevendo um texto com algums erros de digitaçao pra ver se o corretor trava a tela enquanto digito ")
            {
                Type(ch.ToString());
                await Task.Delay(60);
            }
            await Task.Delay(1500);
            Log($"digitando na nota longa, corretor {(spell ? "ligado" : "desligado")}: pior parada {worst:0} ms");
        }
        probe.Stop();
        w.Close();
        Log("FIM");
    }

    /// <summary>
    /// Files from outside (NOTCHY_NOTESOPENTEST, quick): "Notchy.exe --notas" over the local channel, several at once,
    /// a big file read-only with its notice, and the "Abrir com" entries written and removed. Test folders only.
    /// </summary>
    private async Task NotesOpenTestAsync(string folder)
    {
        string log = Path.Combine(folder, "notasabrir.txt");
        File.WriteAllText(log, "");
        WatchHangs(log);
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}" + Environment.NewLine);
        }
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas"), outside = Path.Combine(folder, "fora");
        foreach (var d in new[] { dir, outside, Path.Combine(folder, "rascunhos") }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        S.NotesRecent = new();
        S.NotesWindow = "";
        string a = Path.Combine(outside, "compras.txt"), b = Path.Combine(outside, "LEIA-ME.md"), big = Path.Combine(outside, "registro.log");
        File.WriteAllText(a, "pão\r\nleite\r\n");
        File.WriteAllText(b, "# Projeto\n\n- [ ] testar o Abrir com\n");
        File.WriteAllText(big, string.Concat(Enumerable.Repeat("linha de registro bem comprida para encher o arquivo\r\n", 110_000)));
        await Task.Delay(3000);

        // "Notchy.exe --notas compras.txt" while Notchy runs: over the local channel
        _hangStep = "--notas compras.txt";
        bool sent = ShelfSend.ToRunning(new[] { a }, NotesSend.Key);
        await Task.Delay(1200);
        Check("--notas pelo canal local", sent && NotesWindow.Current?.TestFile?.Path == a, sent ? NotesWindow.Current?.TestFile?.Path ?? "janela não abriu" : "canal fechado");
        Check("vira arquivo recente", S.NotesRecent.FirstOrDefault() == a);

        // several at once: the last stays open, all in the recent files
        _hangStep = "vários (registro.log de 6 MB + LEIA-ME.md)";
        OpenInNotesWindow(new[] { big, b });
        await Task.Delay(500);
        var w = NotesWindow.Current!;
        Check("vários: o último fica aberto", w.TestFile?.Path == b, w.TestFile?.Path ?? "");
        Check("vários: todos nos recentes", S.NotesRecent.Take(3).SequenceEqual(new[] { b, big, a }), string.Join(" | ", S.NotesRecent.Select(Path.GetFileName)));
        Check("md de fora com formatação", w.TestFormat);
        await ShotAsync(folder, "na1_md_de_fora", 200, w.TestRoot);
        _hangStep = "abrir registro.log (6 MB)";
        w.OpenFile(big);
        await Task.Delay(400);
        _hangStep = "registro.log aberto";
        await Task.Delay(2000);
        Check("arquivo grande só leitura", w.TestFile?.ReadOnly == true && w.TestBar == Loc.T("notes.ro"), w.TestBar ?? "sem aviso");
        await ShotAsync(folder, "na2_grande", 200, w.TestRoot);
        // the light viewer: find goes to the line, the picked line is what Ctrl+C copies, nothing to replace
        var ed = w.TestEditor!;
        Check("arquivo grande no visualizador leve", ed.TestBox is ListBox, ed.TestBox.GetType().Name);
        ed.MarkAll("comprida");
        ed.GoHit(0);
        bool found = ed.HitCount > 0;
        Check("buscar no arquivo grande", found && ed.SelectedText.Contains("comprida"), ed.SelectedText);
        Check("nada a substituir no arquivo grande", !ed.ReplaceHit("x") && ed.ReplaceAll("x") == 0);
        // none: just the window
        _hangStep = "fechar a janela";
        w.Close();
        OpenInNotesWindow(Array.Empty<string>());
        await Task.Delay(500);
        Check("sem arquivo: só a janela", NotesWindow.Current != null);
        NotesWindow.Current?.Close();

        // "Abrir com": written for this exe, then removed
        _hangStep = "registro do Abrir com";
        NotesSend.Register(repoint: true);
        using (var cmd = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Notchy.Notas\shell\open\command"))
            Check("abrir com: pelo Notchy Notas.exe", (cmd?.GetValue(null) as string) == $"\"{Path.Combine(Path.GetDirectoryName(Environment.ProcessPath)!, "Notchy Notas.exe")}\" \"%1\"", cmd?.GetValue(null) as string ?? "nada");
        using (var with = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\.md\OpenWithProgids"))
            Check("abrir com: .md", with?.GetValueNames().Contains("Notchy.Notas") == true);
        using (var reg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications"))
            Check("apps padrão do Windows", (reg?.GetValue(NotesSend.AppName) as string) == @"Software\Notchy\Notas\Capabilities");
        NotesSend.Unregister();
        using (var gone = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Notchy.Notas"))
            Check("desinstalar remove", gone == null && Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\.md\OpenWithProgids")?.GetValueNames().Contains("Notchy.Notas") != true);
        File.AppendAllText(log, fails == 0 ? "TUDO OK" + Environment.NewLine : $"{fails} ERRO(S)" + Environment.NewLine);
    }

    /// <summary>
    /// The tray (NOTCHY_NOTESKEYTEST, quick): "Nova nota" opens the window on a new note, its name ready to type. Test folders only.
    /// </summary>
    private async Task NotesKeyTestAsync(string folder)
    {
        string log = Path.Combine(folder, "notasatalho.txt");
        File.WriteAllText(log, "");
        WatchHangs(log);
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}" + Environment.NewLine);
        }
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas");
        foreach (var d in new[] { dir, Path.Combine(folder, "rascunhos") }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        S.NotesPinned = new();
        S.NotesWindow = "";
        string mercado = Path.Combine(dir, "Mercado.md");
        File.WriteAllText(mercado, "- [ ] Café\n- [ ] Leite");
        await Task.Delay(4000);

        // the tray's "Nova nota"
        _hangStep = "bandeja abre a janela";
        NotesWindow.OpenNew();
        await Task.Delay(800);
        _hangStep = "janela aberta";
        await Task.Delay(3000);
        var w = NotesWindow.Current;
        Check("bandeja: nova nota na janela", w?.TestFile != null && Path.GetFileName(w.TestFile.Path) == Loc.T("notes.new") + ".md" && File.Exists(w.TestFile.Path), w?.TestFile?.Path ?? "nada");
        Check("bandeja: nome pronto para digitar", w?.TestTitle.IsKeyboardFocused == true, $"foco win32 {GetFocusT():X} conteúdo {w?.TestContentHwnd:X} janela {(w == null ? 0 : new System.Windows.Interop.WindowInteropHelper(w).Handle):X} ativa {w?.IsActive} foco wpf {System.Windows.Input.Keyboard.FocusedElement?.GetType().Name}");
        _hangStep = "fechando a janela";
        w?.Close();
        await Task.Delay(1500);
        _hangStep = "fim";
        File.AppendAllText(log, fails == 0 ? "TUDO OK" + Environment.NewLine : $"{fails} ERRO(S)" + Environment.NewLine);
    }

    /// <summary>Snapshot tests: the step the app is in, for <see cref="WatchHangs"/>.</summary>
    private static volatile string _hangStep = "abrindo";

    /// <summary>A watcher for the snapshot tests: every time the app takes over 150 ms to answer, how long and in which step.</summary>
    private void WatchHangs(string log)
    {
        var ui = Dispatcher;
        new System.Threading.Thread(() =>
        {
            var clock = new System.Diagnostics.Stopwatch();
            while (!ui.HasShutdownStarted)
            {
                clock.Restart();
                try { ui.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Input, System.Threading.CancellationToken.None, TimeSpan.FromSeconds(30)); }
                catch (Exception) { break; }
                if (clock.ElapsedMilliseconds > 150) File.AppendAllText(log, $"TRAVOU {clock.ElapsedMilliseconds} ms em: {_hangStep}" + Environment.NewLine);
                System.Threading.Thread.Sleep(50);
            }
        }) { IsBackground = true }.Start();
    }

    /// <summary>
    /// The polish (NOTCHY_NOTESPOLISHTEST, quick): the highlight glides and the text comes in when switching notes, a pinned
    /// note glows and slides, the list put away and peeked, a .txt turned into .md and back, the icon. Test folders only.
    /// </summary>
    private async Task NotesPolishTestAsync(string folder)
    {
        string log = Path.Combine(folder, "notaspolimento.txt");
        File.WriteAllText(log, "");
        WatchHangs(log);
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}" + Environment.NewLine);
        }
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        bool sideWas = S.NotesSideAway;
        S.NotesSideAway = false;
        string dir = Path.Combine(folder, "notas"), outside = Path.Combine(folder, "fora");
        foreach (var d in new[] { dir, outside, Path.Combine(folder, "rascunhos") }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        string a = Path.Combine(dir, "Ideias.md"), b = Path.Combine(dir, "Mercado.md"), c = Path.Combine(dir, "Viagem.md"), txt = Path.Combine(outside, "lista.txt");
        File.WriteAllText(a, "Olhos que piscam ao salvar.");
        File.WriteAllText(b, "- [ ] Café\n- [ ] Leite");
        File.WriteAllText(c, "Passaporte e mala.");
        File.SetLastWriteTime(b, DateTime.Now.AddMinutes(-5));
        File.SetLastWriteTime(c, DateTime.Now.AddMinutes(-10));
        File.WriteAllText(txt, "**Viagem**\r\n- [ ] passaporte\r\n", new System.Text.UTF8Encoding(false));
        S.NotesPinned = new();
        S.NotesRecent = new();
        S.NotesWindow = "";
        await Task.Delay(3000);

        // switching: the highlight glides down, the text comes in from below
        _hangStep = "janela";
        var w = NotesWindow.Open(a);
        await Task.Delay(1200);
        Check("destaque na nota aberta", w.TestSel.IsVisible && Math.Abs(((TranslateTransform)w.TestSel.RenderTransform).Y - w.TestRowY(a)) < 1);
        _hangStep = "trocar de nota";
        w.OpenFile(c);
        await Task.Delay(70); // (an animation shows its first value only on the next frame)
        double mid = ((TranslateTransform)w.TestSel.RenderTransform).Y;
        Check("texto entrando", w.TestBody.Opacity < 0.5 && w.TestBody.RenderTransform is TranslateTransform { Y: > 0 }, $"opacidade {w.TestBody.Opacity:0.00}");
        await Task.Delay(50);
        GrabWindow(w, Path.Combine(folder, "np1_trocando.png"));
        await Task.Delay(450);
        double end = ((TranslateTransform)w.TestSel.RenderTransform).Y;
        Check("destaque deslizou até a nota", mid < end && Math.Abs(end - w.TestRowY(c)) < 1 && w.TestBody.Opacity > 0.99, $"de {mid:0} a {end:0}, linha {w.TestRowY(c):0}");

        // pinned: glows, then sits on top under Fixadas
        _hangStep = "fixar";
        w.TestPin();
        Check("fixar brilha", w.TestSel.Effect != null);
        await Task.Delay(150);
        GrabWindow(w, Path.Combine(folder, "np2_fixando.png"));
        await Task.Delay(900);
        Check("brilho some e nota no topo", w.TestSel.Effect == null && w.TestRowY(c) < w.TestRowY(a), $"{w.TestRowY(c):0} < {w.TestRowY(a):0}");
        w.TestPin();
        await Task.Delay(500);

        // the list put away, peeked from the edge, back
        _hangStep = "recolher lista";
        w.TestSideAway(true);
        await Task.Delay(500);
        Check("lista recolhida", w.TestSideRoom.ActualWidth < 1 && w.TestSidePanel.Opacity < 0.01 && S.NotesSideAway, $"{w.TestSideRoom.ActualWidth:0}");
        GrabWindow(w, Path.Combine(folder, "np3_recolhida.png"));
        w.TestPeek(true);
        await Task.Delay(450);
        Check("espiar mostra a lista por cima", w.TestSidePanel.Opacity > 0.99 && w.TestSideRoom.ActualWidth < 1);
        GrabWindow(w, Path.Combine(folder, "np4_espiando.png"));
        w.TestPeek(false);
        await Task.Delay(150);
        Check("sai deslizando com o mesmo visual", w.TestSidePanel.Background is SolidColorBrush { Color.A: > 0 } && w.TestSidePanel.Opacity is > 0.05 and < 0.95, $"opacidade {w.TestSidePanel.Opacity:0.00}");
        await Task.Delay(400);
        Check("e só depois volta ao normal", w.TestSidePanel.Background is SolidColorBrush { Color.A: 0 } && w.TestSidePanel.Opacity < 0.01);

        w.SetScale(1, animate: false); // (whatever the one chosen in the settings)
        await Task.Delay(200);
        // window scale: Ctrl+Shift+= twice → 130%, the whole grid drawn bigger
        var s0 = w.TestScaleState;
        w.TestScale(1); w.TestScale(1);
        await Task.Delay(450);
        var s1 = w.TestScaleState;
        Check("escala 130%", Math.Abs(s1.scale - 1.3) < 0.01 && s1.label == "130%", $"{s1.scale:0.00} {s1.label}");
        Check("a janela inteira cresce junto (cabe na janela)", s1.width < s0.width * 0.8, $"{s0.width:0} → {s1.width:0}");
        GrabWindow(w, Path.Combine(folder, "np5_escala130.png"));
        w.TestScale(-2);
        await Task.Delay(450);
        Check("volta a 100%", w.TestScaleState.label == "100%");
        w.TestSideAway(false);
        await Task.Delay(500);
        Check("lista de volta", w.TestSideRoom.ActualWidth > 200 && w.TestSidePanel.Opacity > 0.99, $"{w.TestSideRoom.ActualWidth:0}");

        // .txt into .md and back
        _hangStep = "converter";
        w.OpenFile(txt);
        await Task.Delay(500);
        Check("botão converter no .txt", w.TestMdButton);
        GrabWindow(w, Path.Combine(folder, "np5_txt.png"));
        w.TestConvert();
        await Task.Delay(500);
        string md = Path.ChangeExtension(txt, ".md");
        Check("virou .md", File.Exists(md) && !File.Exists(txt) && w.TestFile?.IsMarkdown == true && !w.TestMdButton && w.TestFormat, w.TestFile?.Path ?? "nada");
        Check("mesmo texto", File.ReadAllText(md) == "**Viagem**\r\n- [ ] passaporte\r\n");
        Check("aviso com desfazer", w.TestBar == Loc.T("notes.tomd.done"), w.TestBar ?? "sem aviso");
        GrabWindow(w, Path.Combine(folder, "np6_md.png"));
        w.TestBarButton(0);
        await Task.Delay(400);
        Check("desfazer volta ao .txt", File.Exists(txt) && !File.Exists(md) && w.TestFile?.Path == txt && S.NotesRecent.Contains(txt));

        // the icon
        string? ico = NotesIcon.EnsureFile();
        Check("ícone gravado", ico != null && File.Exists(ico) && new FileInfo(ico).Length > 1000, ico ?? "nada");
        Check("ícone na janela", w.Icon != null);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(NotesIcon.Render(256)));
        using (var fs = File.Create(Path.Combine(folder, "np7_icone.png"))) enc.Save(fs);
        w.Close();

        // the island's tab moves the same way
        _hangStep = "aba da ilha";
        _forcedState = IslandState.Expanded; // (whatever is on the screen: something full screen would close it)
        UpdateState();
        SelectTab(Tab.Notes, animate: false);
        await Task.Delay(800);
        OpenNote(a);
        await Task.Delay(400);
        OpenNote(c);
        await Task.Delay(70);
        double coming = _noteHost.Opacity;
        bool moving = coming < 0.5;
        await Task.Delay(500);
        Check("aba: texto entra e destaque vai junto", moving && _notesSel.IsVisible && _noteHost.Opacity > 0.99, $"opacidade {coming:0.00} → {_noteHost.Opacity:0.00}, destaque {_notesSel.IsVisible}, aba {_tab}, {_state}");
        await ShotAsync(folder, "np8_aba", 100);
        S.NotesSideAway = sideWas;
        File.AppendAllText(log, fails == 0 ? "TUDO OK" + Environment.NewLine : $"{fails} ERRO(S)" + Environment.NewLine);
    }

    /// <summary>
    /// Typing lag (NOTCHY_NOTESTYPETEST): real keys typed in the window, in a .md and a .txt, normal size and maximized;
    /// how long each key takes until the app is idle again, and the frames' gaps meanwhile. Test folders only.
    /// </summary>
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    /// <summary>A RichTextBox without its accessibility layer, to see if that is what slows typing.</summary>
    private sealed class QuietRich : RichTextBox { protected override System.Windows.Automation.Peers.AutomationPeer? OnCreateAutomationPeer() => null; }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessageMm(IntPtr h, int msg, IntPtr w, IntPtr l);

    /// <summary>Letters rising as they're typed and the gliding cursor; quiet (no real keys, no focus taken).</summary>
    private async Task NotesCaretTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        NoteCaret.TestAlwaysOn = true;
        string log = Path.Combine(folder, "notascursor.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}" + Environment.NewLine);
        }
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        string md = Path.Combine(dir, "Plano.md");
        File.WriteAllText(md, "# Plano\n\nLinha um\nLinha dois");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesWindow = "";
        await Task.Delay(1500);
        var w = NotesWindow.Open(md);
        w.Left = 200; w.Top = 150; w.Width = 900; w.Height = 600;
        await Task.Delay(1200);
        var ed = w.TestEditor!;
        var rich = ed.Rich!;
        var caret = ed.Caret!;
        string before = ed.Text;
        int changed = 0;
        ed.Changed += () => changed++;
        rich.CaretPosition = rich.Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
        await Task.Delay(300);
        Check("cursor desenhado", caret.TestState.Opacity > 0 && caret.TestState.H > 5, $"{caret.TestState}");
        int Effects() => rich.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().SelectMany(p => p.Inlines.OfType<System.Windows.Documents.Run>()).Sum(r => r.TextEffects?.Count ?? 0);
        void Type(string t) => System.Windows.Input.TextCompositionManager.StartComposition(new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, rich, t));

        double x0 = caret.TestState.X;
        Type("a");
        await Task.Delay(5);
        var c5 = caret.TestState;
        await Task.Delay(15);
        File.AppendAllText(log, $"      cursor 5 ms: {c5}  20 ms: {caret.TestState}" + Environment.NewLine);
        Check("a letra sobe enquanto aparece", Effects() == 1, $"efeitos {Effects()}");
        Check("o cursor segue deslizando (sem mudar de altura)", caret.TestState.Moving && !caret.TestState.Growing, $"{caret.TestState}");
        var grab = new System.Windows.Media.Imaging.RenderTargetBitmap((int)rich.ActualWidth, (int)rich.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        grab.Render(rich);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(grab));
        using (var f = File.Create(Path.Combine(folder, "nc1_subindo.png"))) png.Save(f);
        await Task.Delay(30);
        Type("b");
        await Task.Delay(30);
        Type("c");
        await Task.Delay(350);
        Check("o efeito some no fim", Effects() == 0, $"efeitos {Effects()}");
        var end = rich.CaretPosition.GetCharacterRect(LogicalDirection.Backward);
        Check("o cursor chega depois da letra", Math.Abs(caret.TestState.X - end.Left) < 0.5 && caret.TestState.X > x0, $"{caret.TestState.X:0.0} vs {end.Left:0.0}");
        Check("o texto é só o digitado", ed.Text == before + "abc", ed.Text.Replace("\n", "⏎"));
        Check("avisou 3 mudanças (uma por letra)", changed == 3, $"{changed}");
        System.Windows.Input.ApplicationCommands.Undo.Execute(null, rich);
        await Task.Delay(100);
        Check("Ctrl+Z desfaz só o texto", ed.Text == before, ed.Text.Replace("\n", "⏎"));
        System.Windows.Input.ApplicationCommands.Redo.Execute(null, rich);
        await Task.Delay(100);
        Check("e refaz", ed.Text == before + "abc", ed.Text.Replace("\n", "⏎"));

        // moved with the arrows: a longer glide, to the line above
        await Task.Delay(200);
        double y0 = caret.TestState.Y;
        rich.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(rich)!, 0, System.Windows.Input.Key.Up) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
        System.Windows.Documents.EditingCommands.MoveUpByLine.Execute(null, rich);
        await Task.Delay(60);
        var mid = caret.TestState;
        Check("seta: desliza até a linha de cima", mid.Moving && mid.Y < y0, $"{mid}");
        await Task.Delay(250);
        var up = rich.CaretPosition.GetCharacterRect(rich.CaretPosition.LogicalDirection);
        Check("seta: chega no lugar", Math.Abs(caret.TestState.Y - up.Top) < 0.5, $"{caret.TestState.Y:0.0} vs {up.Top:0.0}");
        // a selection: no cursor
        rich.SelectAll();
        await Task.Delay(100);
        Check("com seleção, sem cursor", caret.TestState.Opacity == 0);
        rich.Selection.Select(rich.Document.ContentEnd, rich.Document.ContentEnd);
        await Task.Delay(100);
        Check("sem seleção, volta", caret.TestState.Opacity > 0);

        // erasing and lines: each motion caught mid-way (8x slower), drawn over a dark page
        void Shot(string name)
        {
            var host = (FrameworkElement)rich.Parent;
            var text = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(host.ActualWidth * 2), (int)(host.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            text.Render(host);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1C, 0x18, 0x22)), null, new Rect(0, 0, host.ActualWidth, 160));
                dc.DrawImage(text, new Rect(0, 0, host.ActualWidth, host.ActualHeight));
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(host.ActualWidth * 2), 320, 192, 192, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(folder, name));
            enc.Save(f);
        }
        void Key(System.Windows.Input.Key k) => rich.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(rich)!, 0, k) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
        NoteEditor.TestSlow = 8;
        rich.CaretPosition = rich.Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
        await Task.Delay(200);
        Shot("nc2_antes.png");
        Key(System.Windows.Input.Key.Back);
        System.Windows.Documents.EditingCommands.Backspace.Execute(null, rich);
        await Task.Delay(90);
        int copies = caret.Children.OfType<TextBlock>().Count();
        Check("apagar: a letra desce e some (cópia por cima)", copies == 1, $"{copies}");
        Shot("nc3_apagando.png");
        await Task.Delay(800);
        Check("apagar: a cópia sai no fim", !caret.Children.OfType<TextBlock>().Any());
        Check("apagar: o texto perde só a letra", ed.Text == before + "ab", ed.Text.Replace("\n", "⏎"));
        // Enter in the middle of "Linha um": the rest comes down, the lines below glide
        var um = rich.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().First(p => new System.Windows.Documents.TextRange(p.ContentStart, p.ContentEnd).Text.StartsWith("Linha um"));
        rich.CaretPosition = um.ContentStart.GetPositionAtOffset(6 + 1) ?? um.ContentEnd;
        await Task.Delay(200);
        Key(System.Windows.Input.Key.Enter);
        await Task.Delay(500);
        Check("Enter: as linhas de baixo deslizam", Effects() > 0, $"efeitos {Effects()}");
        Shot("nc4_enter.png");
        await Task.Delay(1400);
        Check("Enter: e param no lugar (efeitos saem)", Effects() == 0, $"efeitos {Effects()}");
        Check("Enter: o texto ganhou a linha", ed.Text.Contains("Linha \num"), ed.Text.Replace("\n", "⏎"));
        // erase at the start of the new line: it goes back up
        Key(System.Windows.Input.Key.Back);
        System.Windows.Documents.EditingCommands.Backspace.Execute(null, rich);
        await Task.Delay(500);
        Check("juntar linhas: as de baixo sobem deslizando", Effects() > 0, $"efeitos {Effects()}");
        await Task.Delay(1400);
        Check("juntar linhas: param no lugar", Effects() == 0 && ed.Text == before + "ab", ed.Text.Replace("\n", "⏎"));
        System.Windows.Input.ApplicationCommands.Undo.Execute(null, rich);
        await Task.Delay(100);
        Check("Ctrl+Z desfaz a junção, sem passos a mais", ed.Text.Contains("Linha \num"), ed.Text.Replace("\n", "⏎"));
        // a letter typed in the middle of a line: that one appears (not another)
        var line2 = rich.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().Last();
        rich.CaretPosition = line2.ContentStart.GetPositionAtOffset(3)!;
        NoteEditor.TestSlow = 40;
        await Task.Delay(300);
        Type("W");
        await Task.Delay(400);
        Shot("nc6_meio.png");
        File.AppendAllText(log, "      efeitos da linha: " + string.Join(" | ", line2.Inlines.OfType<System.Windows.Documents.Run>().Select(r => $"'{r.Text}' " + string.Join(",", (r.TextEffects ?? new()).Select(t => $"{t.PositionStart}+{t.PositionCount}")))) + Environment.NewLine);
        await Task.Delay(4000);
        System.Windows.Input.ApplicationCommands.Undo.Execute(null, rich);
        NoteEditor.TestSlow = 8;
        // the line's end pushes a word down (typing), and pulls it back up (erasing)
        rich.CaretPosition = rich.Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward);
        await Task.Delay(300);
        double top0 = rich.CaretPosition.GetCharacterRect(LogicalDirection.Backward).Top;
        bool wrapped = false;
        NoteEditor.TestMoves = new();
        int typedN = 0;
        int wordLen = 0;
        for (; typedN < 400 && !wrapped; typedN++)
        {
            // (a word whose first letter already doesn't fit starts on the next line: nothing slides; make the word before longer instead)
            string ch = wordLen == 5 ? " " : "x";
            Type(ch);
            wordLen = ch == " " ? 0 : wordLen + 1;
            await Task.Delay(5);
            wrapped = rich.CaretPosition.GetCharacterRect(LogicalDirection.Backward).Top > top0 + 5;
            if (wrapped && wordLen <= 1) // (also the caret after a space at the line's very end: it shows on the next line)
            {
                for (int k = 0; k <= wordLen; k++) System.Windows.Documents.EditingCommands.Backspace.Execute(null, rich);
                await Task.Delay(300);
                wrapped = false;
                wordLen = 6; // (the word before goes on: one more letter makes it wrap)
            }
            if (!wrapped) NoteEditor.TestMoves!.Clear();
        }
        int moving = Effects();
        bool aWord = NoteEditor.TestMoves!.Count >= 2; // (else only the caret went down: no word to bring back up)
        File.AppendAllText(log, "      movidas: " + string.Join("  ", NoteEditor.TestMoves ?? new()) + Environment.NewLine);
        Check("quebra automática: a palavra desce deslizando", wrapped && moving >= 2, $"quebrou={wrapped} depois de {typedN}, efeitos {moving}");
        Shot("nc5_quebra.png");
        await Task.Delay(2000);
        Check("quebra automática: termina no lugar", Effects() == 0, $"efeitos {Effects()}");
        bool back = false;
        NoteEditor.TestMoves = new();
        for (int i = 0; i < 12 && !back; i++)
        {
            Key(System.Windows.Input.Key.Back);
            System.Windows.Documents.EditingCommands.Backspace.Execute(null, rich);
            await Task.Delay(5);
            back = rich.CaretPosition.GetCharacterRect(LogicalDirection.Backward).Top < top0 + 5;
        }
        File.AppendAllText(log, "      movidas ao apagar: " + string.Join("  ", NoteEditor.TestMoves ?? new()) + Environment.NewLine);
        if (!aWord) File.AppendAllText(log, "      (nesta largura só o cursor desceu: sem palavra para subir, conferência pulada)" + Environment.NewLine);
        else Check("apagando: a palavra volta subindo, sem letra perdida para trás", back && Effects() >= 1 && !caret.Children.OfType<TextBlock>().Any(), $"voltou={back}, efeitos {Effects()}, cópias {caret.Children.OfType<TextBlock>().Count()}");
        await Task.Delay(2000);
        NoteEditor.TestSlow = 1;
        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} ERRO(S)") + Environment.NewLine);
        w.Close();
    }

    private async Task NotesTypeTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "notasdigitar.txt");
        File.WriteAllText(log, "");
        void Log(string t) => File.AppendAllText(log, t + Environment.NewLine);
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas"), outside = Path.Combine(folder, "fora");
        foreach (var d in new[] { dir, outside, Path.Combine(folder, "rascunhos") }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        var sb = new System.Text.StringBuilder("# Plano da semana\n\n");
        for (int i = 0; i < 30; i++) sb.Append(i % 3 == 0 ? $"- [ ] Tarefa número {i} com **negrito** e *itálico*\n" : $"Linha {i} de texto comum para encher a nota um pouco.\n");
        string md = Path.Combine(dir, "Plano.md"), txt = Path.Combine(outside, "texto.txt");
        File.WriteAllText(md, sb.ToString());
        File.WriteAllText(txt, sb.ToString().Replace("**", "").Replace("- [ ] ", ""));
        for (int i = 0; i < 6; i++) File.WriteAllText(Path.Combine(dir, $"Nota {i}.md"), "texto");
        S.NotesPinned = new();
        S.NotesRecent = new();
        S.NotesWindow = "";
        await Task.Delay(3000);

        // every queued job over 50 ms: which one
        var started = new System.Collections.Generic.Dictionary<System.Windows.Threading.DispatcherOperation, long>();
        var method = typeof(System.Windows.Threading.DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Dispatcher.Hooks.OperationStarted += (_, e) => started[e.Operation] = System.Diagnostics.Stopwatch.GetTimestamp();
        Dispatcher.Hooks.OperationCompleted += (_, e) =>
        {
            if (!started.Remove(e.Operation, out long t0)) return;
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (ms > 50 && method?.GetValue(e.Operation) is Delegate d) Log($"      tarefa {ms:0} ms [{e.Operation.Priority}]: {d.Method.DeclaringType?.FullName}.{d.Method.Name}");
        };
        var gaps = new System.Collections.Generic.List<double>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double last = 0;
        EventHandler frame = (_, _) => { double t = clock.Elapsed.TotalMilliseconds; if (last > 0) gaps.Add(t - last); last = t; };
        // NOTCHY_REALKEYS=1: real keys (only with the person away from the PC: they go to the window in front);
        // stops at once if another window comes forward, so nothing leaks elsewhere
        bool real = Environment.GetEnvironmentVariable("NOTCHY_REALKEYS") == "1";
        var runs = real
            ? new[] { (md, true, true), (md, true, false), ("bare", true, true), ("bare", true, false), ("bare-noime", true, true), ("bare-nopeer", true, true), (txt, true, true) }
            : new[] { (md, false, true), (md, true, true), (txt, true, true), ("bare", true, true) };
        bool lost = false;
        foreach (var (file, max, wide) in runs)
        {
            if (lost) break;
            // bare: a plain WPF window with only a RichTextBox (or a TextBox), to see if it's WPF itself
            Window w;
            if (file.StartsWith("bare"))
            {
                Control box = file == "bare" ? new RichTextBox { FontSize = 14 } : file == "bare-nopeer" ? new QuietRich { FontSize = 14 } : file == "bare-noime" ? new RichTextBox { FontSize = 14 } : new TextBox { FontSize = 14, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
                if (box is RichTextBox rb) { rb.Document.Blocks.Clear(); foreach (var l in sb.ToString().Split('\n')) rb.Document.Blocks.Add(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run(l))); }
                else ((TextBox)box).Text = sb.ToString();
                if (file == "bare-noime") System.Windows.Input.InputMethod.SetIsInputMethodEnabled(box, false);
                w = new Window { Content = box, ShowActivated = false };
                w.Show();
                SetWindowPos(new System.Windows.Interop.WindowInteropHelper(w).Handle, (IntPtr)1, 0, 0, 0, 0, 0x13);
            }
            else w = NotesWindow.Open(file);
            // "maximized" = the work area's size, not the real state (maximizing would bring it forward)
            var area = SystemParameters.WorkArea;
            if (real && max && wide) w.WindowState = WindowState.Maximized; // (here wide = truly maximized)
            else if (max) { w.Left = area.Left; w.Top = area.Top; w.Width = area.Width; w.Height = area.Height; }
            else { w.Left = 200; w.Top = 150; w.Width = 1000; w.Height = 640; }
            await Task.Delay(1200);
            var ed0 = (FrameworkElement?)(w as NotesWindow)?.TestEditor ?? (FrameworkElement)w.Content;
            if (w is NotesWindow nw) { nw.SendBehind(); if (nw.TestEditor!.Rich is { } r1) r1.CaretPosition = r1.Document.ContentEnd; else nw.TestEditor.Plain!.CaretIndex = nw.TestEditor.Plain.Text.Length; } else { if (w.Content is RichTextBox r0) r0.CaretPosition = r0.Document.ContentEnd; else ((TextBox)w.Content).CaretIndex = ((TextBox)w.Content).Text.Length; }
            var over = ed0.PointToScreen(new Point(200, 60));
            // (no real keys or mouse unless NOTCHY_REALKEYS: the person keeps using the PC while this runs)
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (real)
            {
                w.Topmost = true;
                w.Activate();
                Native.FocusWindow(hwnd);
                ((Control?)(w as NotesWindow)?.TestEditor?.Rich ?? (Control?)(w as NotesWindow)?.TestEditor?.Plain ?? (Control)w.Content).Focus();
            }
            await Task.Delay(400);
            var lat = new System.Collections.Generic.List<double>();
            var inTextAll = new System.Collections.Generic.List<double>();
            gaps.Clear();
            last = 0;
            System.Windows.Media.CompositionTarget.Rendering += frame;
            foreach (char ch in "abc def ghi jkl mno pqr stu vwx yz abc def ghi")
            {
                byte vk = ch == ' ' ? (byte)0x20 : (byte)char.ToUpperInvariant(ch);
                var t0 = clock.Elapsed.TotalMilliseconds;
                int g0 = GC.CollectionCount(0), g2 = GC.CollectionCount(2);
                // shown = the letter is in the text and the next frame got drawn
                var typed = new TaskCompletionSource();
                var drawn = new TaskCompletionSource();
                double inText = 0;
                void OnTyped(object? _, EventArgs __) { inText = clock.Elapsed.TotalMilliseconds - t0; typed.TrySetResult(); }
                void OnFrame(object? _, EventArgs __) { if (typed.Task.IsCompleted) drawn.TrySetResult(); }
                var tb = (System.Windows.Controls.Primitives.TextBoxBase)((w as NotesWindow)?.TestEditor?.Rich ?? (object?)(w as NotesWindow)?.TestEditor?.Plain ?? w.Content);
                tb.TextChanged += OnTyped;
                System.Windows.Media.CompositionTarget.Rendering += OnFrame;
                if (real)
                {
                    if (GetForegroundWindow() != hwnd) { Log("PAROU: outra janela veio para frente"); lost = true; break; }
                    keybd_event(vk, 0, 0, UIntPtr.Zero);
                    keybd_event(vk, 0, 2, UIntPtr.Zero);
                }
                else System.Windows.Input.TextCompositionManager.StartComposition(new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, tb, ch.ToString()));
                await Task.WhenAny(drawn.Task, Task.Delay(2000));
                tb.TextChanged -= OnTyped;
                System.Windows.Media.CompositionTarget.Rendering -= OnFrame;
                lat.Add(clock.Elapsed.TotalMilliseconds - t0);
                inTextAll.Add(inText);
                if (lat[^1] > 120) Log($"    lenta {lat[^1]:0} ms: gc0 +{GC.CollectionCount(0) - g0}, gc2 +{GC.CollectionCount(2) - g2}");
                await Task.Delay(60);
            }
            if (lost) { System.Windows.Media.CompositionTarget.Rendering -= frame; w.Close(); break; }
            // the .md's own functions, each until the next frame is drawn
            if (!real && w is NotesWindow fw && fw.TestEditor!.Rich is { } fr)
            {
                var ed = fw.TestEditor;
                foreach (var (name, act) in new (string, Action)[] {
                    ("Enter", ed.BreakLine), ("negrito", ed.ToggleBold), ("título", () => ed.SetKind(LineKind.H1)),
                    ("lista", () => ed.SetKind(LineKind.Bullet)), ("tarefa", () => ed.SetKind(LineKind.Check)), ("Enter na tarefa", ed.BreakLine),
                    ("marcar", () => ed.ToggleCheck(fr.CaretPosition.Paragraph!)) })
                {
                    var t0 = clock.Elapsed.TotalMilliseconds;
                    act();
                    var drawn = new TaskCompletionSource();
                    EventHandler f2 = (_, _) => drawn.TrySetResult();
                    System.Windows.Media.CompositionTarget.Rendering += f2;
                    await Task.WhenAny(drawn.Task, Task.Delay(2000));
                    System.Windows.Media.CompositionTarget.Rendering -= f2;
                    Log($"    função {name}: {clock.Elapsed.TotalMilliseconds - t0:0} ms");
                    await Task.Delay(150);
                }
            }
            await Task.Delay(900); // (the autosave too)
            System.Windows.Media.CompositionTarget.Rendering -= frame;
            Log("  " + string.Join(" ", lat.Select(x => x.ToString("0"))));
            lat.Sort();
            var g = gaps.OrderBy(x => x).ToList();
            Log($"{(file.StartsWith("bare") ? file : Path.GetExtension(file))} {(w.WindowState == WindowState.Maximized ? "MAXIMIZADA" : max ? "tamanho da tela" : "normal")} {w.ActualWidth:0}x{w.ActualHeight:0}: " +
                $"até o texto: mediana {inTextAll.OrderBy(x => x).ElementAt(inTextAll.Count / 2):0} ms, pior {inTextAll.Max():0} ms; até a tela: mediana {lat[lat.Count / 2]:0} ms, pior {lat[^1]:0} ms | quadros {g.Count}, intervalo mediano {(g.Count > 0 ? g[g.Count / 2] : 0):0} ms, pior {(g.Count > 0 ? g[^1] : 0):0} ms");
            w.Close();
            await Task.Delay(500);
        }
        Log("FIM");
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>NOTCHY_NOTESGLASSTEST=1: the notes window shown over a corner for a moment (never activated) and printed, drawn as active too; where the mouse goes through its content.</summary>
    private async Task NotesGlassTestAsync(string folder)
    {
        string log = Path.Combine(folder, "vidro.txt");
        File.WriteAllText(log, "");
        void Log(string t) => File.AppendAllText(log, t + Environment.NewLine);
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        NotesWindow.TestQuiet = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        string md = Path.Combine(dir, "Plano.md");
        File.WriteAllText(md, "# Plano da semana\n\n- [x] Comprar café\n- [ ] Revisar o **relatório**\n\nUma linha de texto comum.\n");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesWindow = "";
        var w = NotesWindow.Open(md);
        var area = SystemParameters.WorkArea;
        w.Width = 760; w.Height = 460; w.Left = area.Right - 780; w.Top = area.Bottom - 480;
        w.Topmost = true; // (over everything for a moment, still not activated: DWM draws it, the screen is printed)
        await Task.Delay(1500);
        var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        long style = (long)GetWindowLongPtrT(h, -16);
        Log($"menu do sistema (botões do Windows): {((style & 0x00080000) != 0 ? "LIGADO (erro)" : "desligado")}, moldura: {((style & 0x00C00000) == 0x00C00000 ? "sim" : "não")}, min/max: {((style & 0x00030000) == 0x00030000 ? "sim" : "não")}");
        GrabWindow(w, Path.Combine(folder, "notas_vidro.png"));
        SendMessageMm(h, 0x0086 /* WM_NCACTIVATE: drawn as the active window, without taking the focus */, new IntPtr(1), IntPtr.Zero);
        await Task.Delay(800);
        GrabWindow(w, Path.Combine(folder, "notas_vidro_ativa.png"));
        // the mouse: the content lets the title bar and the edges through to the window, except the buttons
        var c = w.TestContentHwnd;
        var dpi = VisualTreeHelper.GetDpi(w).DpiScaleX;
        var at = w.PointToScreen(new Point(0, 0));
        IntPtr Hit(IntPtr hw, double x, double y) => SendMessageMm(hw, 0x0084, IntPtr.Zero, new IntPtr(((int)(at.Y + y * dpi) << 16) | ((int)(at.X + x * dpi) & 0xFFFF)));
        Log($"janela do conteúdo {w.TestRoot.ActualWidth:0}x{w.TestRoot.ActualHeight:0} | janela {w.ActualWidth:0}x{w.ActualHeight:0}");
        foreach (var (name, x, y, want) in new[] { ("barra", 300.0, 19.0, -1), ("botão fechar", 740.0, 19.0, 1), ("botão lateral", 20.0, 19.0, 1), ("texto", 400.0, 200.0, 1), ("borda esquerda", 2.0, 200.0, -1), ("borda de baixo", 400.0, 458.0, -1) })
        {
            int got = (int)Hit(c, x, y);
            Log($"conteúdo em {name}: {got} {(got == want ? "ok" : "ERRO, esperado " + want)}");
        }
        Log($"janela na barra: {(int)Hit(h, 300, 19)} (2 = arrastar) | na borda esquerda: {(int)Hit(h, 2, 200)} (10 = redimensionar) | embaixo: {(int)Hit(h, 400, 458)} (15)");
        // pulled by the left/top edge: the window moves and grows, the content has to go with it
        var r0 = new System.Windows.Rect(w.Left, w.Top, w.ActualWidth, w.ActualHeight);
        SetWindowPosT(h, IntPtr.Zero, (int)((r0.Left - 200) * dpi), (int)((r0.Top - 120) * dpi), (int)((r0.Width + 200) * dpi), (int)((r0.Height + 120) * dpi), 0x0014);
        await Task.Delay(800);
        GrabWindow(w, Path.Combine(folder, "notas_esquerda.png"));
        var cr = new System.Windows.Rect(); GetWindowRectT(c, out var cw); GetWindowRectT(h, out var pw);
        Log($"puxada pela esquerda: janela em {pw.L},{pw.T} conteúdo em {cw.L},{cw.T} {(pw.L == cw.L && pw.T == cw.T ? "ok" : "ERRO: conteúdo fora do lugar")}");
        w.Topmost = false;
        w.Close();
        Log("FIM");
    }

    /// <summary>
    /// NOTCHY_NOTESRESIZETEST=1: resizing the notes window (by SetWindowPos, as dragging an edge does, never activated),
    /// how long each step takes until the next frame is on screen, with the content drawn in different ways.
    /// </summary>
    private async Task NotesResizeTestAsync(string folder)
    {
        string log = Path.Combine(folder, "redimensionar.txt");
        File.WriteAllText(log, "");
        void Log(string t) => File.AppendAllText(log, t + Environment.NewLine);
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        NotesWindow.TestQuiet = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        string md = Path.Combine(dir, "Plano.md");
        File.WriteAllText(md, "# Plano da semana\n\n" + string.Concat(Enumerable.Range(1, 30).Select(i => $"- [ ] Tarefa número {i} com um pouco de texto para quebrar a linha\n")));
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesWindow = "";
        var w = NotesWindow.Open(md);
        await Task.Delay(1500);
        var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        var src = System.Windows.Interop.HwndSource.FromHwnd(w.TestContentHwnd);
        var area = SystemParameters.WorkArea;
        double dpi = VisualTreeHelper.GetDpi(w).DpiScaleX;
        int x0 = (int)(area.Left * dpi) + 40, y0 = (int)(area.Top * dpi) + 40;
        async Task Run(string name, IntPtr hw = default)
        {
            if (hw == IntPtr.Zero) hw = h;
            var steps = new System.Collections.Generic.List<double>();
            var sets = new System.Collections.Generic.List<double>();
            var frames = new System.Collections.Generic.List<double>();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 80; i++)
            {
                int k = i < 40 ? i : 80 - i;
                var t0 = sw.Elapsed.TotalMilliseconds;
                SetWindowPosT(hw, IntPtr.Zero, x0, y0, 900 + k * 30, 560 + k * 15, 0x0014);
                sets.Add(sw.Elapsed.TotalMilliseconds - t0);
                var frame = new TaskCompletionSource();
                EventHandler r = (_, _) => frame.TrySetResult();
                System.Windows.Media.CompositionTarget.Rendering += r;
                await frame.Task;
                System.Windows.Media.CompositionTarget.Rendering -= r;
                frames.Add(sw.Elapsed.TotalMilliseconds - t0);
                await Task.Run(() => DwmFlushT());
                steps.Add(sw.Elapsed.TotalMilliseconds - t0);
            }
            steps.Sort(); sets.Sort(); frames.Sort();
            Log($"   (o conteúdo se ajustou {w.TestFits} vezes em 80 passos)");
            w.TestFits = 0;
            Log($"{name}: SetWindowPos mediano {sets[sets.Count / 2]:0} ms, até o quadro {frames[frames.Count / 2]:0} ms | passo mediano {steps[steps.Count / 2]:0} ms, 90% {steps[(int)(steps.Count * 0.9)]:0} ms, pior {steps[^1]:0} ms, total {sw.ElapsedMilliseconds} ms");
        }
        await Run("hardware");
        async Task Drag(string name)
        {
        // like a mouse dragging the edge: a new size every 8 ms, whether or not the last one is drawn
        var sw2 = System.Diagnostics.Stopwatch.StartNew();
        var late = new System.Collections.Generic.List<double>();
        for (int i = 0; i < 120; i++)
        {
            int k = i < 60 ? i : 120 - i;
            var t0 = sw2.Elapsed.TotalMilliseconds;
            SetWindowPosT(h, IntPtr.Zero, x0, y0, 900 + k * 20, 560 + k * 10, 0x0014);
            late.Add(sw2.Elapsed.TotalMilliseconds - t0);
            await Task.Delay(8);
        }
        await Task.Delay(300);
        late.Sort();
        Log($"{name} arrastando (um tamanho a cada 8 ms): moldura parou o mouse por mediana {late[60]:0.0} ms, pior {late[^1]:0} ms; conteúdo se ajustou {w.TestFits} vezes em 120; total {sw2.ElapsedMilliseconds} ms; conteúdo no fim {w.TestRoot.ActualWidth:0}x{w.TestRoot.ActualHeight:0} | janela {w.ActualWidth:0}x{w.ActualHeight:0}");
        w.TestFits = 0;
        }
        await Drag("hardware");

        src.CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        await Task.Delay(300);
        await Run("software");
        await Drag("software");
        src.CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.Default;
        await Task.Delay(300);
        await Run("hardware de novo");
        async Task Idle(string name)
        {
            var me = System.Diagnostics.Process.GetCurrentProcess();
            var c0 = me.TotalProcessorTime;
            await Task.Delay(5000);
            me.Refresh();
            Log($"{name}: parada com o cursor piscando, CPU {(me.TotalProcessorTime - c0).TotalMilliseconds / 5000 * 100 / Environment.ProcessorCount:0.00}% do PC ({(me.TotalProcessorTime - c0).TotalMilliseconds:0} ms em 5 s), memória {me.PrivateMemorySize64 / 1048576} MB");
        }
        w.TestEditor?.Focus();
        SetWindowPosT(h, IntPtr.Zero, x0, y0, 900, 560, 0x0014);
        await Task.Delay(500);
        await Idle("janela filha");
        ShowWindowT(w.TestContentHwnd, 0);
        await Task.Delay(300);
        await Run("sem conteúdo (só a moldura e o vidro)");
        w.TestContentInWindow();
        await Task.Delay(500);
        await Run("conteúdo na própria janela (como antes)");
        SetWindowPosT(h, IntPtr.Zero, x0, y0, 900, 560, 0x0014);
        w.TestEditor?.Focus();
        await Task.Delay(500);
        await Idle("como antes");
        var plain = new Window { Width = 900, Height = 560, ShowActivated = false, Content = new TextBlock { Text = "janela comum" } };
        plain.Show();
        await Task.Delay(500);
        await Run("janela comum do WPF", new System.Windows.Interop.WindowInteropHelper(plain).Handle);
        plain.Close();
        w.Close();
        Log("FIM");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowPos")] private static extern bool SetWindowPosT(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "ShowWindow")] private static extern bool ShowWindowT(IntPtr h, int cmd);
    [System.Runtime.InteropServices.DllImport("dwmapi.dll", EntryPoint = "DwmFlush")] private static extern int DwmFlushT();

    private struct RectT { public int L, T, R, B; }
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowRect")] private static extern bool GetWindowRectT(IntPtr h, out RectT r);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetFocus")] private static extern IntPtr GetFocusT();
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtrT(IntPtr h, int i);

    /// <summary>The window as it is on screen (its glass included), for the snapshot tests.</summary>
    private static void GrabWindow(Window w, string file)
    {
        var dpi = VisualTreeHelper.GetDpi(w);
        var at = w.PointToScreen(new Point(0, 0));
        int width = (int)(w.ActualWidth * dpi.DpiScaleX), height = (int)(w.ActualHeight * dpi.DpiScaleY);
        using var bmp = new System.Drawing.Bitmap(width, height);
        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen((int)at.X, (int)at.Y, 0, 0, bmp.Size);
        bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }
    /// <summary>
    /// The text tools (NOTCHY_NOTESTEXTTEST, quick): Markdown round trips, numbered and nested lists, struck, link, clear
    /// formatting, the to-do box, Ctrl+G, F5, the typo fix, the footer and the speller. Text typed by injection, no real keys.
    /// </summary>
    private async Task NotesTextTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "notastexto.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got.Replace("\n", "⏎").Replace("\t", "⇥") : "")}" + Environment.NewLine);
        }
        foreach (string line in new[] { "~~riscado~~ e **negrito**", "[site](https://a.com) fim", "1. um", "\t2) dois", "- [x] feito ~~não~~", "[**forte** link](a.com)", "~~**os dois**~~", "texto [quebrado](sem fim" })
        {
            var md = MarkdownLite.Parse(line);
            Check($"Markdown ida e volta: {line}", MarkdownLite.Emit(md) == line && (md.Kind != LineKind.Raw || line.StartsWith("texto")), md.Kind.ToString());
        }
        Check("riscado lido", MarkdownLite.Parse("~~a~~").Spans is [{ Strike: true, Text: "a" }]);
        Check("link lido", MarkdownLite.Parse("[a](b.com)").Spans is [{ Url: "b.com", Text: "a" }]);

        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        string file = Path.Combine(dir, "Texto.md");
        File.WriteAllText(file, "# Lista\n\nComprar café\nRevisar\nLigar");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesWindow = "";
        await Task.Delay(1500);
        var w = NotesWindow.Open(file);
        w.Left = 200; w.Top = 150; w.Width = 900; w.Height = 620;
        await Task.Delay(1400);
        var ed = w.TestEditor!;
        var rich = ed.Rich!;
        System.Windows.Documents.Paragraph Line(int i) => (System.Windows.Documents.Paragraph)rich.Document.Blocks.ElementAt(i);
        void Pick(int line, string word)
        {
            var p = Line(line);
            var r = new System.Windows.Documents.TextRange(p.ContentStart, p.ContentEnd);
            for (var q = p.ContentStart; q != null && q.CompareTo(p.ContentEnd) < 0; q = q.GetNextContextPosition(LogicalDirection.Forward))
                if (q.GetPointerContext(LogicalDirection.Forward) == System.Windows.Documents.TextPointerContext.Text && q.GetTextInRun(LogicalDirection.Forward).IndexOf(word, StringComparison.Ordinal) is int k and >= 0)
                {
                    rich.Selection.Select(q.GetPositionAtOffset(k)!, q.GetPositionAtOffset(k + word.Length)!);
                    return;
                }
        }
        void Key(UIElement to, System.Windows.Input.Key k, bool preview = true) => to.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(to)!, 0, k) { RoutedEvent = preview ? System.Windows.Input.Keyboard.PreviewKeyDownEvent : System.Windows.Input.Keyboard.KeyDownEvent });
        void Type(string t) => System.Windows.Input.TextCompositionManager.StartComposition(new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, System.Windows.Input.Keyboard.FocusedElement ?? rich, t));
        void Shot(string name)
        {
            var root = w.TestRoot;
            int pw = (int)root.ActualWidth, ph = (int)root.ActualHeight;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x18, 0x2C)), null, new Rect(0, 0, pw, ph));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, pw, ph));
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(folder, name + ".png"));
            png.Save(f);
        }

        // "1. " typed where the line came from somewhere other than ed.Text: an empty note, Enter, everything deleted
        rich.Focus();
        await Task.Delay(400);
        foreach (var (what, setup) in new (string, Action)[]
        {
            ("nota vazia", () => ed.Text = ""),
            ("depois do Enter", () => { ed.Text = "abc"; rich.CaretPosition = rich.Document.ContentEnd; Key(rich, System.Windows.Input.Key.Enter); }),
            ("depois de apagar tudo", () => { ed.Text = "abc\ndef"; rich.SelectAll(); System.Windows.Documents.EditingCommands.Delete.Execute(null, rich); }),
            ("depois de um título", () => { ed.Text = "# T"; rich.CaretPosition = rich.Document.ContentEnd; Key(rich, System.Windows.Input.Key.Enter); }),
        })
        {
            setup();
            await Task.Delay(200);
            if (what == "nota vazia") rich.CaretPosition = rich.Document.ContentStart;
            foreach (char ch in "1. a") { Type(ch.ToString()); await Task.Delay(30); }
            await Task.Delay(200);
            Check($"\"1. \" vira lista: {what}", ed.Text.EndsWith("1. a") && rich.CaretPosition.Paragraph?.Inlines.FirstInline is System.Windows.Documents.InlineUIContainer, ed.Text);
        }
        // the space put straight into the text, as Windows' text suggestions do (no text-input event)
        ed.Text = "abc";
        await Task.Delay(200);
        rich.CaretPosition = rich.Document.ContentEnd;
        Key(rich, System.Windows.Input.Key.Enter);
        await Task.Delay(200);
        foreach (char ch in "1.") { Type(ch.ToString()); await Task.Delay(30); }
        NoteCaret.TestAlwaysOn = true;
        rich.CaretPosition.InsertTextInRun(" ");
        rich.CaretPosition = rich.CaretPosition.Paragraph!.ContentEnd;
        await Task.Delay(90);
        var mid = ed.Caret!.TestState;
        await Task.Delay(510);
        double drawn = ed.Caret!.TestState.X, real = rich.CaretPosition.GetCharacterRect(rich.CaretPosition.LogicalDirection).Left;
        NoteCaret.TestAlwaysOn = false;
        Check("cursor desenhado depois do número", Math.Abs(drawn - real) < 0.5 && real > 10, $"{drawn:0.0} vs {real:0.0}");
        Check("e vai junto com a marca desde o começo", mid.Moving && mid.X > 12, $"{mid}");
        Type("a");
        await Task.Delay(200);
        Check("\"1. \" vira lista: espaço vindo do Windows", ed.Text == "abc\n1. a" && rich.CaretPosition.Paragraph?.Inlines.FirstInline is System.Windows.Documents.InlineUIContainer, ed.Text);
        // every Markdown shortcut, with the space typed and with the space put straight in by Windows
        foreach (bool windows in new[] { false, true })
            foreach (var (typed, want, mark) in new (string, string, bool)[]
            {
                ("-", "- a", true), ("*", "- a", true), ("+", "- a", true), ("1.", "1. a", true), ("12.", "12. a", true),
                ("[]", "- [ ] a", true), ("[ ]", "- [ ] a", true), ("-[]", "- [ ] a", true), ("-[ ]", "- [ ] a", true),
                ("#", "# a", false), ("##", "## a", false), ("###", "### a", false),
            })
            {
                ed.Text = "abc";
                await Task.Delay(250);
                rich.Focus();
                rich.CaretPosition = rich.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward);
                ed.BreakLine();
                await Task.Delay(150);
                foreach (char ch in typed) { Type(ch.ToString()); await Task.Delay(25); }
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); // (the letters are in: a busy PC takes longer)
                if (windows) { rich.CaretPosition.InsertTextInRun(" "); rich.CaretPosition = rich.CaretPosition.Paragraph!.ContentEnd; }
                else Type(" ");
                await Task.Delay(150);
                Type("a");
                await Task.Delay(150);
                var pr = rich.CaretPosition.Paragraph;
                bool changed = mark ? pr?.Inlines.FirstInline is System.Windows.Documents.InlineUIContainer : pr?.FontSize > ed.BaseSize + 0.5;
                Check($"atalho \"{typed} \" ({(windows ? "espaço do Windows" : "espaço digitado")})", changed && ed.Text == "abc\n" + want, ed.Text);
            }
        // "[] " on a list line makes it a to-do
        ed.Text = "- item";
        await Task.Delay(150);
        rich.CaretPosition = rich.Document.ContentEnd;
        Key(rich, System.Windows.Input.Key.Enter);
        await Task.Delay(150);
        foreach (char ch in "[] a") { Type(ch.ToString()); await Task.Delay(25); }
        await Task.Delay(150);
        Check("atalho \"[] \" numa linha de lista vira tarefa", ed.Text == "- item\n- [ ] a", ed.Text);

        // the fixes too, with the space put straight in (.md and .txt)
        ed.Text = "abc";
        await Task.Delay(200);
        rich.CaretPosition = rich.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward);
        foreach (char ch in " voce") { Type(ch.ToString()); await Task.Delay(30); }
        rich.CaretPosition.InsertTextInRun(" ");
        rich.CaretPosition = rich.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward);
        await Task.Delay(200);
        Type("x");
        await Task.Delay(200);
        Check("corrige com o espaço vindo do Windows (.md)", ed.Text == "abc você x", ed.Text);
        var plainEd = new NoteEditor(false, Colors.White);
        plainEd.Text = "abc voce";
        var pb = plainEd.Plain!;
        pb.CaretIndex = pb.Text.Length;
        pb.SelectedText = " ";
        pb.CaretIndex = pb.Text.Length;
        await Task.Delay(200);
        Check("corrige com o espaço vindo do Windows (.txt)", plainEd.Text == "abc você " && pb.CaretIndex == pb.Text.Length, $"{plainEd.Text}|{pb.CaretIndex}");
        if (Environment.GetEnvironmentVariable("NOTCHY_NUMONLY") == "1") { File.AppendAllText(log, "SÓ NUMERADA" + Environment.NewLine); Application.Current.Shutdown(); return; }
        ed.Text = "# Lista\n\nComprar café\nRevisar\nLigar";
        await Task.Delay(300);

        // numbered list from three lines; its mark slides in (caught mid-way, 8x slower)
        rich.Selection.Select(Line(2).ContentStart, Line(4).ContentEnd);
        NoteEditor.TestSlow = 8;
        ed.SetKind(LineKind.Numbered);
        await Task.Delay(700);
        Shot("nt1_numerada_entrando");
        NoteEditor.TestSlow = 1;
        await Task.Delay(1600);
        Check("lista numerada", ed.Text == "# Lista\n\n1. Comprar café\n2. Revisar\n3. Ligar", ed.Text);
        // Tab: "Revisar" one level in, its own list from 1; the next goes back to 2
        rich.CaretPosition = Line(3).ContentEnd;
        ed.TestNest(false);
        await Task.Delay(300);
        Check("Tab põe dentro", ed.Text == "# Lista\n\n1. Comprar café\n\t1. Revisar\n2. Ligar", ed.Text);
        rich.CaretPosition = Line(3).ContentEnd;
        ed.BreakLine();
        Type("Agenda");
        await Task.Delay(200);
        Check("Enter continua a lista de dentro", ed.Text == "# Lista\n\n1. Comprar café\n\t1. Revisar\n\t2. Agenda\n2. Ligar", ed.Text);
        rich.Selection.Select(Line(3).ContentStart, Line(4).ContentEnd);
        ed.TestNest(false); // (Tab again: already one deeper than the item above)
        await Task.Delay(200);
        Check("Tab de novo não passa de um nível abaixo do item de cima", ed.Text.Contains("café\n\t1. Revisar\n\t2. Agenda"), ed.Text);

        // struck and a link (the little box under the word)
        Pick(2, "Comprar");
        ed.ToggleStrike();
        await Task.Delay(100);
        Shot("nt2_riscado_brilho");
        Check("riscado", ed.Text.Contains("1. ~~Comprar~~ café"), ed.Text);
        Pick(5, "Ligar");
        ed.AskLink();
        await Task.Delay(300);
        var field = ed.TestAskField;
        Check("caixinha do link aberta e com o teclado", field != null && field.IsKeyboardFocused, $"{field?.IsKeyboardFocused}");
        Type("exemplo.com.br");
        await Task.Delay(100);
        Shot("nt3_caixinha_link");
        if (field != null) Key(field, System.Windows.Input.Key.Enter, preview: false);
        await Task.Delay(300);
        Check("link escrito como [texto](endereço)", ed.Text.Contains("2. [Ligar](exemplo.com.br)"), ed.Text);
        rich.CaretPosition = Line(5).ContentEnd.GetInsertionPosition(LogicalDirection.Backward).GetNextInsertionPosition(LogicalDirection.Backward)!;
        await Task.Delay(100);
        Check("botões acesos no link da lista", w.TestLit == "L,K", w.TestLit);
        rich.CaretPosition = Line(2).ContentStart.GetPositionAtOffset(4)!;
        await Task.Delay(100);
        Check("botões acesos no riscado", w.TestLit == "S,L", w.TestLit);
        ed.AskLink();
        await Task.Delay(250);
        ed.AskLink();
        await Task.Delay(250);
        Check("link de novo com a caixinha aberta: só fecha", ed.TestAskField == null);
        ed.AskLink();
        await Task.Delay(250);
        Shot("nt3b_caixinha_estilo");
        Check("e abre na outra vez, já com a palavra do cursor", ed.TestAskField != null && rich.Selection.Text == "Comprar", rich.Selection.Text);
        ed.AskLink();
        await Task.Delay(400);
        Check("Ctrl+clique abre só endereços da web", !NoteEditor.TestOpenable("C:\\Windows\\notepad.exe") && NoteEditor.TestOpenable("exemplo.com.br"));
        await Task.Delay(900);
        Shot("nt4_link");
        w.TestTip(0);
        await Task.Delay(300);
        w.TestTip(9);
        await Task.Delay(60);
        Shot("nt4b_dica_deslizando");
        await Task.Delay(300);
        Shot("nt4c_dica");
        w.TestTip(-1);
        await Task.Delay(400);
        Shot("nt4d_dica_lixeira");
        File.AppendAllText(log, "      dica da lixeira: " + w.TestTipBox + Environment.NewLine);
        // clear formatting on the struck line: plain text again
        rich.CaretPosition = Line(2).ContentEnd;
        ed.ClearFormat();
        await Task.Delay(300);
        Check("limpar formatação", ed.Text.Contains("\nComprar café\n"), ed.Text);

        // the to-do box: ticked mid-way, then done
        ed.Text = "# Tarefas\n- [ ] Tarefa um\n- [ ] Tarefa ~~dois~~";
        await Task.Delay(300);
        NoteEditor.TestSlow = 8;
        ed.ToggleCheck(Line(1));
        await Task.Delay(1100);
        Shot("nt5_tarefa_marcando");
        NoteEditor.TestSlow = 1;
        await Task.Delay(2200);
        Shot("nt6_tarefa_marcada");
        ed.ToggleCheck(Line(2));
        await Task.Delay(500);
        Check("tarefas marcadas sem \"~~\" a mais", ed.Text == "# Tarefas\n- [x] Tarefa um\n- [x] Tarefa ~~dois~~", ed.Text);
        ed.ToggleCheck(Line(2));
        await Task.Delay(500);
        Check("desmarcar mantém o riscado do texto", ed.Text == "# Tarefas\n- [x] Tarefa um\n- [ ] Tarefa ~~dois~~", ed.Text);
        ed.ToggleCheck(Line(2));
        await Task.Delay(400);
        System.Windows.Input.ApplicationCommands.Undo.Execute(null, rich);
        await Task.Delay(300);
        Check("Ctrl+Z depois de marcar desmarca", ed.Text == "# Tarefas\n- [x] Tarefa um\n- [ ] Tarefa ~~dois~~", ed.Text);
        Shot("nt6b_ctrlz_desmarcou");

        // Markdown as you type: "- ", "1. ", "[] ", "## "
        ed.Text = "Topo\n\n\n\n";
        await Task.Delay(200);
        rich.Focus();
        async Task TypeAt(int line, string text) { rich.CaretPosition = Line(line).ContentStart; foreach (char ch in text) { Type(ch.ToString()); await Task.Delay(30); } }
        await TypeAt(1, "- item");
        await TypeAt(2, "3. terceiro");
        await TypeAt(3, "[] tarefa");
        await TypeAt(4, "## Seção");
        await Task.Delay(300);
        Check("atalhos de Markdown ao digitar", ed.Text == "Topo\n- item\n3. terceiro\n- [ ] tarefa\n## Seção", ed.Text);
        Shot("nt6c_atalhos");
        rich.Selection.Select(Line(2).ContentStart.GetPositionAtOffset(3)!, Line(2).ContentEnd);
        ed.TestPaste("https://exemplo.com");
        await Task.Delay(300);
        Check("colar endereço sobre texto vira link", ed.Text.Contains("[terceiro](https://exemplo.com)"), ed.Text);

        // Ctrl+G, F5, the typo fix
        ed.Text = string.Join("\n", Enumerable.Range(1, 60).Select(i => $"Linha {i}"));
        await Task.Delay(300);
        rich.Focus();
        rich.CaretPosition = rich.Document.ContentStart;
        Key(rich, System.Windows.Input.Key.G); // (Ctrl isn't down: nothing)
        ed.AskLine();
        await Task.Delay(300);
        Type("40");
        await Task.Delay(100);
        Shot("nt7_ir_para_linha");
        if (ed.TestAskField is { } go) Key(go, System.Windows.Input.Key.Enter, preview: false);
        await Task.Delay(500);
        Shot("nt8_linha_brilha");
        ed.MarkAll("Linha 4");
        await Task.Delay(100);
        Check("busca marca todas as ocorrências visíveis", ed.TestMarks > 1, $"{ed.TestMarks}");
        Shot("nt8b_busca_marca");
        ed.MarkAll("");
        Check("e tira ao fechar", ed.TestMarks == 0);
        Check("Ctrl+G foi para a linha 40", ed.Where().line == 40 && rich.VerticalOffset > 100, $"{ed.Where()} rolagem {rich.VerticalOffset:0}");
        Check("rodapé", w.TestFooter.Contains("Linha 40, coluna 1") && w.TestFooter.Contains("caracteres"), w.TestFooter);
        rich.CaretPosition = Line(39).ContentEnd;
        Type(" ");
        await Task.Delay(50);
        ed.InsertDate();
        await Task.Delay(150);
        Shot("nt9_data");
        Check("F5 põe hora e data", ed.Text.Contains("Linha 40 " + DateTime.Now.ToString("t")) && ed.Text.Contains(DateTime.Now.ToString("d")), ed.Text.Split('\n')[39]);
        rich.CaretPosition = Line(0).ContentEnd;
        foreach (string t in new[] { " ", "v", "o", "c", "e", " ", "N", "a", "o", "." }) { Type(t); await Task.Delay(20); }
        await Task.Delay(100);
        Check("corrige erros comuns", ed.Text.StartsWith("Linha 1 você Não."), ed.Text.Split('\n')[0]);
        rich.Selection.Select(Line(0).ContentStart, Line(0).ContentEnd);
        await Task.Delay(100);
        Check("rodapé com seleção", w.TestFooter.Contains(" de "), w.TestFooter);

        // the speller: a wrong word gets its line
        ed.Text = "Isso aqui esta erradu mesmo";
        await Task.Delay(1500);
        var wrong = Line(0).ContentStart.GetPositionAtOffset(18)!;
        Check("corretor marca a palavra errada", ed.TestSpellOn && ed.TestWrong("erradu") && ed.TestSquiggles > 0,
            $"ligado={ed.TestSpellOn} marcada={ed.TestWrong("erradu")} linhas={ed.TestSquiggles} sugestões={string.Join(", ", Spelling.Suggest("erradu", "pt-BR", 3))}");
        rich.CaretPosition = wrong.GetPositionAtOffset(2)!;
        await Task.Delay(100);
        ed.TestMenu();
        await Task.Delay(500);
        Check("menu do botão direito com sugestões", ed.TestMenuPopup?.IsOpen == true);
        if (ed.TestMenuPopup?.Child is FrameworkElement menuPanel)
        {
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)menuPanel.ActualWidth + 40, (int)menuPanel.ActualHeight + 40, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2A, 0x20, 0x3A)), null, new Rect(0, 0, bmp.Width, bmp.Height));
                dc.DrawRectangle(new VisualBrush(menuPanel), null, new Rect(20, 20, menuPanel.ActualWidth, menuPanel.ActualHeight));
            }
            bmp.Render(dv);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(folder, "nt11_menu_direito.png"));
            png.Save(f);
        }
        ed.TestMenuPopup!.IsOpen = false;
        Shot("nt10_corretor");
        Check("sugestão troca a palavra", ed.TestCorrect("errado") && ed.Text == "Isso aqui esta errado mesmo", ed.Text);
        await Task.Delay(1000);
        Check("e a linha vermelha sai", !ed.TestWrong("erradu") && ed.TestSquiggles == 0, $"linhas={ed.TestSquiggles}");

        // a note in English: the speller in English (its words aren't red), a typo still is
        ed.Text = "This is a beautiful note about the things I need to do tomorrow, with one mistakke";
        await Task.Delay(1500);
        Check("nota em inglês: corretor em inglês", ed.TestEnglish && rich.Language.IetfLanguageTag.Equals("en-US", StringComparison.OrdinalIgnoreCase) && !ed.TestWrong("beautiful"),
            $"inglês={ed.TestEnglish} idioma={rich.Language.IetfLanguageTag} bom={(ed.TestWrong("beautiful") ? "marcado" : "ok")} erro={(ed.TestWrong("mistakke") ? "marcado" : "não")}");
        // (the typo is only marked where Windows has English spelling: Settings > Idioma > English, "Digitação básica")
        File.AppendAllText(log, $"      erro em inglês marcado: {ed.TestWrong("mistakke")}" + Environment.NewLine);
        Shot("nt10b_corretor_ingles");
        ed.Text = "Isso aqui é uma nota em português de novo, com o que eu preciso fazer";
        await Task.Delay(300);
        Check("e volta ao português", !ed.TestEnglish && rich.Language.IetfLanguageTag.Equals("pt-BR", StringComparison.OrdinalIgnoreCase), rich.Language.IetfLanguageTag);

        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} FALHA(S)") + Environment.NewLine);
        w.Close();
    }

    /// <summary>The notes' scrolling (NOTCHY_NOTESSCROLLTEST, quick): the wheel glides, the glowing bar shows, can be dragged and clicked.</summary>
    private async Task NotesScrollTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "notasrolagem.txt");
        File.WriteAllText(log, "");
        void Check(string what, bool ok, string got = "") => File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}: {got}" + Environment.NewLine);
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesWindow = "";
        string lines = string.Join("\n", Enumerable.Range(1, 200).Select(i => i % 9 == 0 ? $"- [ ] tarefa **{i}**" : $"linha {i} com um texto comum, comprido o bastante para ocupar mais de uma linha na janela das notas, até a borda da direita"));
        string md = Path.Combine(dir, "Longa.md"), txt = Path.Combine(dir, "Longa.txt"), huge = Path.Combine(dir, "Enorme.txt");
        File.WriteAllText(md, lines);
        File.WriteAllText(txt, lines);
        File.WriteAllText(huge, string.Join("\n", Enumerable.Range(1, 30000).Select(i => $"{i} registro de um arquivo enorme, só para leitura, com muitas linhas")));
        for (int i = 0; i < 40; i++) File.WriteAllText(Path.Combine(dir, $"Nota {i:00}.md"), "texto " + i);
        await Task.Delay(1000);
        Opacity = 0; // (someone is using the PC)

        async Task Roll(string what, Control box)
        {
            await Task.Delay(400);
            var sv = box as ScrollViewer ?? FindScroller(box)!;
            sv.ScrollToVerticalOffset(0);
            await Task.Delay(1600);
            var bar = (System.Windows.Controls.Primitives.ScrollBar)sv.Template.FindName("PART_VerticalScrollBar", sv);
            double resting = bar.Opacity;
            var at = new System.Collections.Generic.List<(double T, double Y)>();
            EventHandler frame = (_, e) =>
            {
                double t = ((RenderingEventArgs)e).RenderingTime.TotalMilliseconds;
                if (at.Count == 0 || t > at[^1].T) at.Add((t, sv.VerticalOffset)); else at[^1] = (t, sv.VerticalOffset);
            };
            void Wheel(int delta)
            {
                // (someone using the PC with Ctrl down: the window takes the notch as zoom)
                if (System.Windows.Input.Keyboard.Modifiers != 0) File.AppendAllText(log, "     tecla apertada por quem usa o PC: um erro aqui não vale" + Environment.NewLine);
                // as Windows sends it: the tunnel, then (nobody took it) the bubble
                var on = (UIElement)sv.Content is { } c && box is ScrollViewer ? c : sv;
                var e = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, delta) { RoutedEvent = PreviewMouseWheelEvent };
                on.RaiseEvent(e);
                if (!e.Handled) on.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, delta) { RoutedEvent = MouseWheelEvent });
            }
            CompositionTarget.Rendering += frame;
            for (int i = 0; i < 12; i++) { Wheel(-120); await Task.Delay(60); }
            double shown = bar.Opacity;
            var moving = at.Zip(at.Skip(1), (a, b) => (Ms: b.T - a.T, Px: b.Y - a.Y)).Skip(4).ToArray();
            await Task.Delay(800);
            CompositionTarget.Rendering -= frame;
            double still = moving.Count(g => g.Px < 0.01) * 100.0 / moving.Length, end = Math.Min(sv.ScrollableHeight, 12 * 48);
            Check(what + ": a roda desliza", still < 12 && Math.Abs(sv.VerticalOffset - end) < 2, $"{moving.Length} quadros, {still:0}% parados, maior passo {moving.Max(g => g.Px):0.0} px, quadro médio {moving.Average(g => g.Ms):0.0} ms, pior {moving.Max(g => g.Ms):0} ms, parou em {sv.VerticalOffset:0} de {end:0}");
            Check(what + ": a barra aparece ao rolar", resting < 0.05 && shown > 0.5, $"{resting:0.00} -> {shown:0.00}");
            double before = sv.VerticalOffset;
            Wheel(-30);
            await Task.Delay(700);
            Check(what + ": toque pequeno anda pouco", Math.Abs(sv.VerticalOffset - Math.Min(sv.ScrollableHeight, before + 12)) < 1.5, $"{sv.VerticalOffset - before:0.0} px");
            var thumb = bar.Track.Thumb;
            before = sv.VerticalOffset;
            thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(0, -20));
            await Task.Delay(200);
            Check(what + ": arrastar a barra rola", sv.VerticalOffset < before - 5 || before < 5, $"{before:0} -> {sv.VerticalOffset:0}");
            Check(what + ": barra inteira e clicável", bar.ActualWidth == 10 && thumb.ActualHeight >= 23 && bar.InputHitTest(new Point(5, bar.ActualHeight - 6)) != null, $"{bar.ActualWidth:0}x{bar.ActualHeight:0}, marcador {thumb.ActualHeight:0}");
            bar.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = PreviewMouseLeftButtonDownEvent });
            await Task.Delay(1300);
            Check(what + ": clicar no trilho leva para lá", bar.Track.Thumb.IsMouseOver || sv.VerticalOffset is 0 || Math.Abs(sv.VerticalOffset - sv.ScrollableHeight) < Math.Max(2, sv.ScrollableHeight / 1000), $"{sv.VerticalOffset:0} de {sv.ScrollableHeight:0}"); // (the mouse is away from here: one end or the other)
            sv.ScrollToVerticalOffset(sv.ScrollableHeight / 2);
            await Task.Delay(400);
        }

        async Task Pace(string what, ScrollViewer sv)
        {
            var t = new System.Collections.Generic.List<double>();
            sv.ScrollToVerticalOffset(0);
            await Task.Delay(500);
            EventHandler f = (_, e) => { double n = ((RenderingEventArgs)e).RenderingTime.TotalMilliseconds; if (t.Count == 0 || n > t[^1]) { t.Add(n); sv.ScrollToVerticalOffset(sv.VerticalOffset + 4); } };
            CompositionTarget.Rendering += f;
            await Task.Delay(1500);
            CompositionTarget.Rendering -= f;
            File.AppendAllText(log, $"     {what}: {(t[^1] - t[0]) / (t.Count - 1):0.0} ms por quadro" + Environment.NewLine);
        }

        var w = NotesWindow.Open(md);
        w.Left = -4000; w.Top = 100; w.Width = 900; w.Height = 600;
        await Task.Delay(1300);
        void Shot(string name)
        {
            var root = w.TestRoot;
            int pw = (int)root.ActualWidth, ph = (int)root.ActualHeight;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x18, 0x2C)), null, new Rect(0, 0, pw, ph));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, pw, ph));
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(pw * 2, ph * 2, 192, 192, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(folder, name + ".png"));
            enc.Save(f);
        }
        await Roll("janela .md", w.TestEditor!.Rich!);
        await Roll("janela lista", w.TestListScroll);
        Shot("nr2_lista");
        await Task.Delay(1500);
        var mask = (LinearGradientBrush)((UIElement)w.TestListScroll.Template.FindName("PART_ScrollContentPresenter", w.TestListScroll)).OpacityMask;
        Check("lista esmaece em cima e embaixo", mask.GradientStops[0].Color.A == 0 && mask.GradientStops[3].Color.A == 0, $"{w.TestListScroll.VerticalOffset:0} de {w.TestListScroll.ScrollableHeight:0}: {string.Join(" ", mask.GradientStops.Select(g => $"{g.Color.A}@{g.Offset:0.00}"))}");
        w.OpenFile(txt);
        await Task.Delay(700);
        // (the first seconds of a long note are heavier: Windows' spell checker is still reading it, bar or no bar)
        await Pace(".txt recém-aberto", FindScroller(w.TestEditor!.TestBox)!);
        await Pace(".txt", FindScroller(w.TestEditor!.TestBox)!);
        await Roll("janela .txt", w.TestEditor!.TestBox);
        w.TestEditor!.Wrap = false;
        await Task.Delay(300);
        w.TestEditor!.TestBox.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = MouseEnterEvent });
        await Task.Delay(400);
        Shot("nr3_txt_sem_quebra");
        w.OpenFile(huge);
        await Task.Delay(900);
        await Roll("janela arquivo enorme", w.TestEditor!.TestBox);
        Shot("nr4_enorme");
        w.Close();

        _forcedState = IslandState.Expanded;
        UpdateState();
        await Task.Delay(900);
        SelectTab(Tab.Notes, false);
        OpenNote(md);
        await Task.Delay(700);
        var text = FindScroller(_noteEditor!.Rich!)!;
        await Pace("ilha texto, recém-aberta", text);
        await Pace("ilha texto", text);
        await Pace("ilha lista (de novo)", FindScroller(_notesTab)!);
        await Roll("ilha texto", _noteEditor!.Rich!);
        await ShotAsync(folder, "nr5_ilha", 100);
    }

    /// <summary>
    /// Pictures in the notes (NOTCHY_NOTESIMAGETEST, quick, ~20 s): the file's lines, paste, side by side, the divider, sizes,
    /// moving, Enter/Backspace/typing around one, Ctrl+Z, a missing one, a .txt, "Salvar como", seen big, the island's row.
    /// The window stays off the screen; the clipboard, the mouse and the keys aren't touched.
    /// </summary>
    private async Task NotesImageTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "notasimagens.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got.Replace("\n", "⏎") : "")}" + Environment.NewLine);
        }
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas"), other = Path.Combine(folder, "fora");
        foreach (var d in new[] { dir, other }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesWindow = "";

        System.Windows.Media.Imaging.BitmapSource Drawn(int w, int h, Color a, Color b)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(a, b, 60), null, new Rect(0, 0, w, h));
                dc.DrawEllipse(Brushes.White, null, new Point(w * 0.25, h * 0.3), h * 0.1, h * 0.1);
            }
            var r = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            r.Render(dv);
            return r;
        }
        void Keep(System.Windows.Media.Imaging.BitmapEncoder enc, System.Windows.Media.Imaging.BitmapFrame frame, string path)
        {
            enc.Frames.Add(frame);
            using var f = File.Create(path);
            enc.Save(f);
        }
        string sea = Path.Combine(other, "praia (1) á.png"), hill = Path.Combine(other, "serra.jpg"), tall = Path.Combine(other, "retrato.jpg");
        Keep(new System.Windows.Media.Imaging.PngBitmapEncoder(), System.Windows.Media.Imaging.BitmapFrame.Create(Drawn(1600, 900, Colors.DeepSkyBlue, Colors.SandyBrown)), sea);
        Keep(new System.Windows.Media.Imaging.JpegBitmapEncoder(), System.Windows.Media.Imaging.BitmapFrame.Create(Drawn(800, 800, Colors.SeaGreen, Colors.Gold)), hill);
        // a phone's picture: kept lying down, with "turn me 90°" written in it
        var turned = new System.Windows.Media.Imaging.BitmapMetadata("jpg");
        turned.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
        Keep(new System.Windows.Media.Imaging.JpegBitmapEncoder(), System.Windows.Media.Imaging.BitmapFrame.Create(Drawn(1200, 600, Colors.HotPink, Colors.Indigo), null, turned, null), tall);

        // the file's lines: what it reads is what it writes, and only safe, local pictures are drawn
        foreach (var (line, kind) in new[]
        {
            ("![](Anexos/a.png)", LineKind.Image), ("![praia|300](Anexos/a%20b.png)", LineKind.Image), ("![](a.png) ![x|20](b.jpg)", LineKind.Image), ("![](../fotos/a.webp)", LineKind.Image),
            ("![](https://site.com/a.png)", LineKind.Text), ("![](a.pdf)", LineKind.Text), ("olha ![](a.png)", LineKind.Text), ("![](a.png) legenda", LineKind.Text), ("![](a.png)  ![](b.png)", LineKind.Text), ("- ![](a.png)", LineKind.Bullet), ("![[a.png]]", LineKind.Text),
        })
        {
            var l = MarkdownLite.Parse(line);
            Check("linha " + line, (l.Kind == kind || kind == LineKind.Text && l.Kind == LineKind.Raw) && MarkdownLite.Emit(l) == line, l.Kind + " " + MarkdownLite.Emit(l));
        }
        Check("no meio de código não vira imagem", MarkdownLite.ParseDoc("```\n![](a.png)\n```")[1].Kind == LineKind.Raw);
        foreach (var bad in new[] { "//servidor/x.png", "%5C%5Cservidor%5Cx.png", "\\\\servidor\\x.png", "/x.png", "C:/x.png", "C%3A/x.png", "file:///C:/x.png" })
            Check("endereço recusado " + bad, NotePictures.Resolve(dir, bad) == null);
        Check("foto deitada aparece em pé", NotePictures.SizeOf(tall) is { Width: 600, Height: 1200 }, NotePictures.SizeOf(tall)?.ToString() ?? "nada");

        string file = Path.Combine(dir, "Viagem.md");
        File.WriteAllText(file, "# Viagem\nlinha A\nlinha B");
        await Task.Delay(1000);
        Opacity = 0; // (the island too: someone is using the PC)
        var w = NotesWindow.Open(file);
        w.Left = -4000; w.Top = 100; w.Width = 900; w.Height = 760;
        await Task.Delay(1300);
        var ed = w.TestEditor!;
        var rich = ed.Rich!;
        System.Windows.Documents.Paragraph Line(int i) => (System.Windows.Documents.Paragraph)rich.Document.Blocks.ElementAt(i);
        void Shot(string name)
        {
            var root = w.TestRoot;
            int pw = (int)root.ActualWidth, ph = (int)root.ActualHeight;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x18, 0x2C)), null, new Rect(0, 0, pw, ph));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, pw, ph));
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            Keep(new System.Windows.Media.Imaging.PngBitmapEncoder(), System.Windows.Media.Imaging.BitmapFrame.Create(bmp), Path.Combine(folder, name + ".png"));
        }
        static DataObject Files(params string[] f) { var d = new DataObject(); var c = new System.Collections.Specialized.StringCollection(); c.AddRange(f); d.SetFileDropList(c); return d; }
        static DataObject Picture(System.Windows.Media.Imaging.BitmapSource b) { var d = new DataObject(); d.SetImage(b); return d; }

        // pasted: a file, then a copied picture right after
        rich.CaretPosition = Line(1).ContentEnd;
        var two = Files(sea);
        Check("arquivo de imagem é aceito", NotePictures.Has(two));
        Check("texto com imagem junto: vale o texto", !NotePictures.Has(new Func<DataObject>(() => { var d = Picture(Drawn(9, 9, Colors.Red, Colors.Red)); d.SetText("a"); return d; })()));
        Check("imagem com outro arquivo junto: não", !NotePictures.Has(Files(sea, file)));
        await ed.PastePicture(two);
        await Task.Delay(500);
        const string Sea = "![](Anexos/praia%20%281%29%20%C3%A1.png)";
        Check("colou embaixo da linha", ed.Text == "# Viagem\nlinha A\n" + Sea + "\n\nlinha B", ed.Text);
        Check("copiou para Anexos", File.Exists(Path.Combine(dir, "Anexos", "praia (1) á.png")));
        Check("imagem carregou", ed.TestPictures(2)!.TestLoaded);
        Check("lida só no tamanho mostrado", ed.TestPictures(2)!.TestPixels[0] is > 400 and < 1600, ed.TestPictures(2)!.TestPixels[0] + " px");
        Shot("ni1_colada");
        await ed.PastePicture(Picture(Drawn(500, 300, Colors.OrangeRed, Colors.Purple)));
        await Task.Delay(500);
        var texts = ed.Text.Split('\n');
        Check("segunda fica embaixo da primeira", texts.Length == 6 && texts[2] == Sea && texts[3].StartsWith("![](Anexos/imagem-") && texts[4] == "" && texts[5] == "linha B", ed.Text);
        Check("imagem copiada tem cor", ed.TestPictures(3)!.TestLoaded && ed.TestPictures(3)!.TestSizes[0].W > 400, ed.TestPictures(3)!.TestSizes[0].ToString());
        await Task.Delay(900);
        Check("salvou sozinho", File.ReadAllText(file) == ed.Text);
        string before = ed.Text;
        rich.Undo();
        await Task.Delay(400);
        Check("Ctrl+Z tira a segunda", !ed.Text.Contains("imagem-") && ed.Text.Contains(Sea), ed.Text);
        rich.Redo();
        await Task.Delay(500);
        Check("Ctrl+Y traz de volta", ed.Text == before, ed.Text);
        Check("e ela aparece", ed.TestPictures(3) is { TestLoaded: true });

        // picked, its sizes
        ed.PickPicture(ed.TestPictures(2)!, 0, bar: true);
        await Task.Delay(300);
        Check("clicada mostra a barrinha", ed.TestPictures(2)!.TestBar);
        Check("barrinha: P M G O, a original acesa", ed.TestPictures(2)!.TestBarText == "PMGO*", ed.TestPictures(2)!.TestBarText);
        Shot("ni2_escolhida");
        ed.TestPictures(2)!.Resize((int)NoteImages.Small);
        await Task.Delay(400);
        Check("tamanho P", ed.Text.Contains("![|220](Anexos/praia") && Math.Abs(ed.TestPictures(2)!.TestSizes[0].W - 220) < 1, ed.Text);
        Shot("ni3_pequena");
        ed.TestPictures(2)!.Resize(null);
        Check("tamanho G", ed.Text == before, ed.Text);

        // side by side, the divider
        ed.PickPicture(ed.TestPictures(2)!, 0, bar: false);
        await ed.AddFiles(new[] { hill });
        await Task.Delay(500);
        Check("colada com uma escolhida fica ao lado", ed.Text.Split('\n')[2] == Sea + " ![](Anexos/serra.jpg)", ed.Text);
        var row = ed.TestPictures(2)!;
        Check("as duas com a mesma altura", Math.Abs(row.TestSizes[0].H - row.TestSizes[1].H) < 1.5, string.Join(" ", row.TestSizes));
        Shot("ni4_lado_a_lado");
        double total = row.TestSizes.Sum(x => x.W);
        row.Divide(0, row.Widths(), -90);
        ed.PictureChanged(row);
        Check("divisória muda as duas, a soma não", Math.Abs(row.TestSizes.Sum(x => x.W) - total) < 2, string.Join(" ", row.TestSizes));
        string shares = ed.Text;
        Check("tamanhos vão para o arquivo", System.Text.RegularExpressions.Regex.IsMatch(shares.Split('\n')[2], @"^!\[\|\d+\].* !\[\|\d+\]"), shares);
        row.Divide(0, row.Widths(), -9999);
        Check("divisória tem limite", row.TestSizes[0].W >= 59, string.Join(" ", row.TestSizes));
        row.Divide(0, row.Widths(), 200);
        await Task.Delay(200);
        Shot("ni5_divisoria");
        w.Width = 640;
        await Task.Delay(400);
        Check("janela estreita: cabe", ed.TestPictures(2)!.TestSizes.Sum(x => x.W) + 8 <= ed.PictureRoom, $"{ed.TestPictures(2)!.TestSizes.Sum(x => x.W):0} em {ed.PictureRoom:0}");
        Shot("ni6_estreita");
        w.Width = 900;
        await Task.Delay(300);

        // moved: out to its own line, back beside, the order swapped
        ed.TestMark(new NoteEditor.Spot(Line(2), 0, true));
        await Task.Delay(100);
        Shot("ni7_marca");
        ed.TestMark(null);
        ed.MovePicture(ed.TestPictures(2)!, 1, new NoteEditor.Spot(Line(0), -1, true));
        await Task.Delay(300);
        Check("sai para uma linha só dela", ed.Text.Split('\n')[1] == "![](Anexos/serra.jpg)" && ed.Text.Split('\n')[3] == Sea, ed.Text);
        ed.MovePicture(ed.TestPictures(3)!, 0, new NoteEditor.Spot(Line(1), 0, false));
        await Task.Delay(300);
        Check("vai para a esquerda da outra", ed.Text.Split('\n')[1] == Sea + " ![](Anexos/serra.jpg)" && ed.Text.Split('\n')[2] == "linha A", ed.Text);
        ed.MovePicture(ed.TestPictures(1)!, 0, new NoteEditor.Spot(Line(1), 1, true));
        Check("troca a ordem na mesma linha", ed.Text.Split('\n')[1] == "![](Anexos/serra.jpg) " + Sea, ed.Text);
        string moved = ed.Text;
        ed.MovePicture(ed.TestPictures(1)!, 0, new NoteEditor.Spot(Line(1), 0, true));
        Check("largada no mesmo lugar não muda", ed.Text == moved);
        rich.UpdateLayout();
        var mid = ed.TestPictures(1)!.TranslatePoint(ed.TestPictures(1)!.BoxOf(1).TopRight + new Vector(-6, 50), rich);
        Check("soltar na direita da imagem = ao lado", ed.DropAt(mid) is { Beside: 1, After: true } at1 && at1.Line == Line(1), ed.DropAt(mid).ToString());
        mid = ed.TestPictures(1)!.TranslatePoint(new Point(ed.TestPictures(1)!.BoxOf(0).X + ed.TestPictures(1)!.BoxOf(0).Width * 0.4, 60), rich);
        Check("soltar perto do meio já vale como ao lado", ed.DropAt(mid) is { Beside: 0, After: false }, ed.DropAt(mid).ToString());
        mid = ed.TestPictures(1)!.TranslatePoint(new Point(ed.TestPictures(1)!.BoxOf(1).X + ed.TestPictures(1)!.BoxOf(1).Width / 2, 8), rich);
        Check("soltar no meio, em cima = acima dela", ed.DropAt(mid) is { Beside: -1, After: false }, ed.DropAt(mid).ToString());

        async Task Reset(string text) { ed.Text = text; await Task.Delay(250); }
        // dragged: the little copy, the note scrolling at its edges; the bar of sizes stays in sight
        ed.Text = "topo\n![](Anexos/retrato.jpg)\n![|220](Anexos/serra.jpg)\n" + string.Join("\n", Enumerable.Range(1, 40).Select(i => "linha " + i));
        await ed.AddFiles(new[] { tall });
        ed.Text = "topo\n![](Anexos/retrato.jpg)\n![|220](Anexos/serra.jpg)\n" + string.Join("\n", Enumerable.Range(1, 40).Select(i => "linha " + i));
        rich.ScrollToVerticalOffset(0);
        await Task.Delay(500);
        ed.TestLift(ed.TestPictures(1)!, 0);
        ed.TestTrack(new Point(260, 300));
        await Task.Delay(250);
        Shot("ni15_arrastando");
        Check("arrastando: miniatura e nada rola no meio", ed.TestGhost && rich.VerticalOffset == 0);
        for (int i = 0; i < 25; i++) { ed.TestTrack(new Point(260, rich.ActualHeight - 8)); await Task.Delay(15); }
        double down = rich.VerticalOffset;
        Check("perto da borda de baixo rola para baixo", down > 100, down.ToString("0"));
        var level = ed.TestPictures(2)!.TranslatePoint(new Point(ed.PictureRoom - 20, 110), rich);
        Check("soltar no vazio à direita de uma pequena = ao lado", ed.DropAt(level) is { Beside: 0, After: true } at2 && at2.Line == Line(2), ed.DropAt(level).ToString());
        ed.TestTrack(level);
        await Task.Delay(60);
        Shot("ni16_ao_lado");
        for (int i = 0; i < 60; i++) { ed.TestTrack(new Point(260, -20)); await Task.Delay(8); }
        Check("e para cima", rich.VerticalOffset < 1, rich.VerticalOffset.ToString("0"));
        ed.TestPutDown();
        Check("solto: a miniatura some", !ed.TestGhost);
        ed.PickPicture(ed.TestPictures(1)!, 0, bar: true);
        await Task.Delay(200);
        rich.ScrollToVerticalOffset(300);
        await Task.Delay(200);
        double seen = ed.TestPictures(1)!.TranslatePoint(new Point(0, ed.TestPictures(1)!.TestBarTop), rich).Y;
        Check("barrinha acompanha a rolagem", seen is > 0 and < 30, seen.ToString("0"));
        Shot("ni17_barrinha");
        ed.TestPictures(1)!.Resize((int)NoteImages.Small);
        await Task.Delay(500);
        Check("diminuída rolada: a barrinha fica dentro dela", ed.TestPictures(1)!.TestBarTop <= ed.TestPictures(1)!.TestSizes[0].H - 34 && ed.TestPictures(1)!.TestBarText == "P*MGO", ed.TestPictures(1)!.TestBarText + " " + ed.TestPictures(1)!.TestBarTop);

        // two pictures sharing the line, the divider dragged until the note is just about as tall as the room: the scroll bar
        // coming in shrank them, which took it away, which made them grow... for ever (it held the app still)
        Keep(new System.Windows.Media.Imaging.PngBitmapEncoder(), System.Windows.Media.Imaging.BitmapFrame.Create(Drawn(246, 214, Colors.Gray, Colors.Black)), Path.Combine(dir, "Anexos", "a.png"));
        Keep(new System.Windows.Media.Imaging.PngBitmapEncoder(), System.Windows.Media.Imaging.BitmapFrame.Create(Drawn(550, 550, Colors.Crimson, Colors.Navy)), Path.Combine(dir, "Anexos", "b.png"));
        var sizeWas = new Size(w.Width, w.Height);
        w.Width = 1163; w.Height = 726;
        ed.Text = "um\n\ndois\n![](Anexos/a.png) ![](Anexos/b.png)";
        await Task.Delay(500);
        int flips = 0, worst = 0;
        rich.AddHandler(System.Windows.Controls.ScrollViewer.ScrollChangedEvent, new System.Windows.Controls.ScrollChangedEventHandler((_, e) => { if (e.ViewportWidthChange != 0) flips++; }));
        var split = ed.TestPictures(3)!;
        ed.PickPicture(split, 1, bar: true);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 160; i++)
        {
            flips = 0;
            split.Divide(0, split.Widths(), -2);
            await Task.Delay(25);
            worst = Math.Max(worst, flips);
            if (flips > 2) File.AppendAllText(log, $"     largura mudou {flips} vezes em 25 ms, passo {i}, tamanhos {string.Join(" ", split.TestSizes)}\n");
        }
        Check("divisória no limite da barra de rolagem: sem vaivém", worst <= 2, $"{worst} vezes; {clock.ElapsedMilliseconds / 160} ms por passo");
        Shot("ni18_limite");
        (w.Width, w.Height) = (sizeWas.Width, sizeWas.Height);
        await Task.Delay(200);

        // rolling while dragging: as even as the screen's own pace
        ed.Text = string.Join("\n", Enumerable.Range(1, 60).Select(i => i % 8 == 3 ? (i % 16 == 3 ? "![](Anexos/serra.jpg)" : "![](Anexos/a.png) ![](Anexos/b.png)") : "linha " + i));
        await Task.Delay(900);
        rich.ScrollToVerticalOffset(0);
        await Task.Delay(200);
        var at4 = new System.Collections.Generic.List<(double T, double Y)>();
        // (the same frame of the screen is told twice: by its own time)
        EventHandler frame = (_, e) =>
        {
            double t = ((RenderingEventArgs)e).RenderingTime.TotalMilliseconds;
            if (at4.Count == 0 || t > at4[^1].T) at4.Add((t, rich.VerticalOffset)); else at4[^1] = (t, rich.VerticalOffset);
        };
        ed.TestMouse = new Point(260, rich.ActualHeight - 4);
        ed.TestDrag(ed.TestPictures(2)!, 0);
        CompositionTarget.Rendering += frame;
        await Task.Delay(1800);
        CompositionTarget.Rendering -= frame;
        ed.TestMouse = null;
        ed.TestPutDown();
        var gaps = at4.Zip(at4.Skip(1), (a, b) => (Ms: b.T - a.T, Px: b.Y - a.Y)).Skip(10).Where(g => g.Ms > 0.5).ToArray();
        double still = gaps.Count(g => g.Px < 0.01) * 100.0 / gaps.Length, slow = gaps.Max(g => g.Ms);
        Check("rolar arrastando: anda em todo quadro", still < 10 && gaps.Sum(g => g.Px) > 400, $"{gaps.Length} quadros, {still:0}% parados, maior passo {gaps.Max(g => g.Px):0.0} px, quadro médio {gaps.Average(g => g.Ms):0.0} ms, pior {slow:0} ms, acima de 10 ms: {gaps.Count(g => g.Ms > 10)}, rolou {gaps.Sum(g => g.Px):0} px");

        // minimized and back (without activating): the note stays where it was rolled to
        foreach (bool end in new[] { true, false })
        {
            rich.ScrollToVerticalOffset(end ? 1e6 : 300);
            await Task.Delay(300);
            double at = rich.VerticalOffset;
            w.TestShow(7 /* SW_SHOWMINNOACTIVE */);
            await Task.Delay(500);
            string small = $"{rich.ActualWidth:0}x{rich.ActualHeight:0}";
            w.TestShow(4 /* SW_SHOWNOACTIVATE */);
            await Task.Delay(700);
            Check($"minimizar e voltar {(end ? "no fim" : "no meio")}: no mesmo lugar", at > 100 && Math.Abs(rich.VerticalOffset - at) < 1, $"{at:0} -> {rich.VerticalOffset:0}, minimizada o texto tinha {small}");
        }

        // copied as a right click leaves it: the picture selected, not just the caret on it
        await Reset("um\n![](Anexos/serra.jpg)\ndois");
        rich.Selection.Select(Line(1).ContentStart, Line(1).ContentEnd);
        NoteEditor.TestClipboard = new DataObject();
        Check("selecionada (botão direito): Copiar ligado", !rich.Selection.IsEmpty && System.Windows.Input.ApplicationCommands.Copy.CanExecute(null, rich));
        System.Windows.Input.ApplicationCommands.Copy.Execute(null, rich);
        var copied = (DataObject)NoteEditor.TestClipboard;
        Check("copia o arquivo e a imagem", copied.ContainsFileDropList() && copied.GetFileDropList()[0]!.EndsWith("serra.jpg") && copied.ContainsImage() && !copied.ContainsText(), string.Join(",", copied.GetFormats()));
        NoteEditor.TestClipboard = null;
        Check("e Delete apaga só ela", ed.TestPictureKey(System.Windows.Input.Key.Delete) && ed.Text == "um\ndois", ed.Text);

        // around one: Enter, Backspace, Delete, letters
        await Reset("antes\n![](Anexos/serra.jpg)\ndepois");
        ed.PickPicture(ed.TestPictures(1)!, 0, bar: false);
        ed.BreakLine();
        Check("Enter na imagem abre linha embaixo", ed.Text == "antes\n![](Anexos/serra.jpg)\n\ndepois", ed.Text);
        rich.CaretPosition.InsertTextInRun("oi");
        Check("e escreve nela", ed.Text == "antes\n![](Anexos/serra.jpg)\noi\ndepois", ed.Text);
        rich.CaretPosition = Line(1).ContentStart;
        ed.BreakLine();
        Check("Enter antes da imagem abre linha em cima", ed.Text == "antes\n\n![](Anexos/serra.jpg)\noi\ndepois", ed.Text);
        await Reset("antes\n![](Anexos/serra.jpg)\ndepois");
        rich.CaretPosition = Line(2).ContentStart;
        Check("Backspace no começo da linha de baixo só escolhe", ed.TestPictureKey(System.Windows.Input.Key.Back) && ed.Text == "antes\n![](Anexos/serra.jpg)\ndepois" && rich.CaretPosition.Paragraph == Line(1), ed.Text);
        Check("de novo apaga a imagem", ed.TestPictureKey(System.Windows.Input.Key.Back) && ed.Text == "antes\ndepois", ed.Text);
        rich.Undo();
        await Task.Delay(400);
        Check("Ctrl+Z devolve", ed.Text == "antes\n![](Anexos/serra.jpg)\ndepois" && ed.TestPictures(1) is { TestLoaded: true }, ed.Text);
        rich.CaretPosition = Line(0).ContentEnd;
        Check("Delete no fim da linha de cima só escolhe", ed.TestPictureKey(System.Windows.Input.Key.Delete) && ed.Text.Contains("serra"), ed.Text);
        rich.CaretPosition = Line(0).ContentStart.GetPositionAtOffset(3)!;
        Check("Backspace no meio do texto segue normal", !ed.TestPictureKey(System.Windows.Input.Key.Back));
        // text running into a picture (typed there, lines joined by a selection erased)
        rich.CaretPosition = Line(1).ContentEnd;
        rich.CaretPosition.InsertTextInRun("legenda");
        Check("letra na imagem: no arquivo já sai separado", ed.Text == "antes\n![](Anexos/serra.jpg)\nlegenda\ndepois", ed.Text);
        await Task.Delay(200);
        Check("e vira linha própria", Line(2).Inlines.Count > 0 && ed.TestPictures(2) == null && ed.TestPictures(1) != null && rich.Document.Blocks.Count == 4, ed.Text);
        await Reset("antes\n![](Anexos/serra.jpg)\ndepois");
        rich.Selection.Select(Line(0).ContentStart.GetPositionAtOffset(3)!, Line(1).ContentStart);
        rich.Selection.Text = "";
        await Task.Delay(200);
        Check("linha juntada à imagem não perde nada", ed.Text.Contains("![](Anexos/serra.jpg)") && ed.Text.StartsWith("an") && ed.Text.EndsWith("depois") && !ed.Text.Contains("an!"), ed.Text);
        await Reset("![](Anexos/serra.jpg)");
        ed.PickPicture(ed.TestPictures(0)!, 0, bar: false);
        Check("única linha da nota: apaga e sobra uma vazia", ed.TestPictureKey(System.Windows.Input.Key.Delete) && ed.Text == "" && rich.Document.Blocks.Count == 1, ed.Text);
        await Reset("um\n![](Anexos/serra.jpg)\ndois");
        rich.SelectAll();
        ed.SetKind(LineKind.Bullet);
        Check("lista na nota toda pula a imagem", ed.Text == "- um\n![](Anexos/serra.jpg)\n- dois", ed.Text);
        rich.SelectAll();
        ed.ClearFormat();
        Check("limpar formatação também", ed.Text == "um\n![](Anexos/serra.jpg)\ndois", ed.Text);
        rich.Selection.Select(Line(0).ContentStart, Line(0).ContentStart);
        ed.PutMarkdown("resumo", replace: true, NotesColor);
        Check("Claude substituindo a nota não some com a imagem", ed.Text == "resumo\n![](Anexos/serra.jpg)", ed.Text);

        // what came back with Ctrl+Z goes on working: its size, moving it, a to-do's box
        await Reset("![](Anexos/serra.jpg)\n- [ ] tarefa\nfim");
        ed.TestPictures(0)!.Resize(300);
        ed.PickPicture(ed.TestPictures(0)!, 0, bar: false);
        ed.TestPictureKey(System.Windows.Input.Key.Delete);
        rich.Undo();
        await Task.Delay(300);
        Check("Ctrl+Z volta com o tamanho que tinha", ed.Text == "![|300](Anexos/serra.jpg)\n- [ ] tarefa\nfim" && Math.Abs(ed.TestPictures(0)!.TestSizes[0].W - 300) < 1, ed.Text);
        ed.TestPictures(0)!.Resize(null);
        ed.MovePicture(ed.TestPictures(0)!, 0, new NoteEditor.Spot(Line(2), -1, true));
        Check("e dá para mudar e mover", ed.Text.StartsWith("- [ ] tarefa\nfim\n![](Anexos/serra.jpg)"), ed.Text);
        for (int i = 0; i < 6; i++) rich.Undo();
        for (int i = 0; i < 6; i++) rich.Redo();
        Check("desfazer e refazer tudo chega no mesmo lugar", ed.Text.StartsWith("- [ ] tarefa\nfim\n!["), ed.Text);
        await Reset("um\n- [ ] tarefa\nfim");
        rich.Selection.Select(Line(0).ContentStart, Line(2).ContentStart);
        rich.Selection.Text = "";
        rich.Undo();
        await Task.Delay(300);
        if ((Line(1).Inlines.FirstInline as System.Windows.Documents.InlineUIContainer)?.Child is UIElement box)
            box.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        Check("caixinha que voltou com Ctrl+Z marca", ed.Text == "um\n- [x] tarefa\nfim", ed.Text);

        // the real commands and drag events, with a made-up clipboard
        await Reset("topo\nfim");
        rich.CaretPosition = Line(0).ContentEnd;
        NoteEditor.TestClipboard = Files(hill);
        Check("Colar está ligado com uma imagem copiada", System.Windows.Input.ApplicationCommands.Paste.CanExecute(null, rich));
        System.Windows.Input.ApplicationCommands.Paste.Execute(null, rich);
        await Task.Delay(400);
        Check("comando Colar", ed.Text.StartsWith("topo\n![](Anexos/serra") && ed.Text.EndsWith(".jpg)\n\nfim"), ed.Text);
        NoteEditor.TestClipboard = null;
        bool Drop(UIElement on, IDataObject data, Point at, RoutedEvent what)
        {
            var e = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null,
                new object[] { data, DragDropKeyStates.None, DragDropEffects.Copy | DragDropEffects.Move, on, at }, null)!;
            e.RoutedEvent = what;
            on.RaiseEvent(e);
            return e.Handled;
        }
        await Reset("topo\nfim");
        rich.UpdateLayout();
        var under = new Point(20, Line(0).ContentStart.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward).Bottom - 2);
        Drop(rich, Files(sea), under, DragDrop.PreviewDragOverEvent);
        bool took = Drop(rich, Files(sea), under, DragDrop.PreviewDropEvent);
        await Task.Delay(400);
        Check("soltar arquivo de imagem no texto", took && ed.Text.StartsWith("topo\n![](Anexos/praia") && ed.Text.EndsWith(")\nfim"), ed.Text);
        Drop(w.TestTitle, Files(hill), new Point(5, 5), DragDrop.PreviewDropEvent);
        await Task.Delay(400);
        Check("soltar no resto da janela também entra na nota", ed.Text.Contains("serra") && w.TestFile!.Path == file, ed.Text);
        string md2 = Path.Combine(dir, "Outra.md");
        File.WriteAllText(md2, "outra");
        Drop(rich, Files(md2), under, DragDrop.PreviewDropEvent);
        await Task.Delay(500);
        Check("soltar uma nota continua abrindo a nota", w.TestFile!.Path == md2, w.TestFile!.Path);
        w.OpenFile(file);
        await Task.Delay(500);
        ed = w.TestEditor!;
        rich = ed.Rich!;

        // a fourth one goes below; a lost one says so; read again from the file
        await Reset("![](Anexos/serra.jpg) ![](Anexos/serra.jpg) ![](Anexos/serra.jpg)");
        ed.PickPicture(ed.TestPictures(0)!, 2, bar: false);
        await ed.AddFiles(new[] { tall });
        await Task.Delay(400);
        Check("a quarta vai para baixo", ed.Text.Split('\n')[1].StartsWith("![](Anexos/retrato"), ed.Text);
        await Reset("![](Anexos/retrato.jpg)\n![](Anexos/sumiu.png)\nfim");
        Check("em pé e sem ocupar a página", ed.TestPictures(0)!.TestSizes[0] is var up && up.H <= NoteImages.MaxTall + 1 && up.H > up.W, ed.TestPictures(0)!.TestSizes[0].ToString());
        await Task.Delay(300);
        Shot("ni8_retrato_e_sumida");

        // seen big, and back
        ed.TestPictures(0)!.Peek(0);
        await Task.Delay(150);
        Shot("ni9_abrindo");
        await Task.Delay(500);
        Check("abre grande", NotePeek.IsOpen);
        Shot("ni10_grande");
        // Esc, as the window gets it (no real key)
        var esc = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(ed)!, 0, System.Windows.Input.Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent };
        rich.RaiseEvent(esc);
        await Task.Delay(350);
        Check("Esc fecha", !NotePeek.IsOpen && esc.Handled);
        // a quick second one while the first still grows; the note changed under it
        ed.TestPictures(0)!.Peek(0); ed.TestPictures(0)!.Peek(0); NotePeek.Close(); NotePeek.Close();
        await Task.Delay(350);
        Check("abrir e fechar depressa não deixa nada preso", !NotePeek.IsOpen);
        ed.TestPictures(0)!.Peek(0);
        w.OpenFile(file);
        Check("trocar de nota fecha", !NotePeek.IsOpen);
        w.TestFlush();

        // a .txt: offers to become a .md; "Salvar como" elsewhere takes the pictures along
        string txt = Path.Combine(dir, "Lista.txt");
        File.WriteAllText(txt, "um texto");
        w.OpenFile(txt);
        await Task.Delay(500);
        w.TestAddImages(new() { hill });
        await Task.Delay(400);
        Check("no .txt só avisa", w.TestEditor!.Text == "um texto" && File.Exists(txt));
        Shot("ni11_txt");
        w.TestBarButton(0);
        await Task.Delay(800);
        Check("vira .md com a imagem", w.TestEditor!.Text == "um texto\n![](Anexos/serra.jpg)\n" || w.TestEditor!.Text.StartsWith("um texto\n![](Anexos/serra"), w.TestEditor!.Text);
        // (the news goes by itself; a question that came in its place waits for its answer)
        w.TestBarStays = TimeSpan.FromSeconds(1);
        w.TestFlush();
        File.WriteAllText(txt, "outro texto");
        w.OpenFile(txt);
        await Task.Delay(400);
        w.TestConvert();
        await Task.Delay(400);
        string? news = w.TestBar;
        await Task.Delay(1400);
        Check("aviso da conversão sai sozinho", news == Loc.T("notes.tomd.done") && w.TestBar == null, $"{news} -> {w.TestBar ?? "nada"}");
        string away = Path.Combine(other, "Fora.txt"); // (not a note: nothing saves it by itself)
        File.WriteAllText(away, "terceiro");
        w.OpenFile(away);
        await Task.Delay(400);
        w.TestConvert();
        await Task.Delay(300);
        w.TestEditor!.Rich!.AppendText(" mexi aqui");
        File.WriteAllText(w.TestFile!.Path, "mudou por fora, bem diferente");
        w.TestCheckDisk();
        await Task.Delay(1800);
        Check("pergunta no lugar dele fica", w.TestBar == Loc.T("notes.changed"), w.TestBar ?? "nada");
        w.TestFlush();
        NotePictures.CopyUsed("![](Anexos/serra.jpg)\n![](../fora/praia.png)\n![](Anexos/nada.png)", dir, other);
        Check("Salvar como leva as imagens", File.Exists(Path.Combine(other, "Anexos", "serra.jpg")));
        Check("lista mostra o texto, não a imagem", NotesStore.List().All(e => !e.Preview.Contains("![")));
        w.Close();
        await Task.Delay(300);

        // the island's row
        File.WriteAllText(file, "# Viagem\n![](Anexos/serra.jpg)\n![](Anexos/praia%20%281%29%20%C3%A1.png) ![](Anexos/sumiu.png)\nlinha B");
        await Task.Delay(1500);
        _forcedState = IslandState.Expanded;
        UpdateState();
        await Task.Delay(900);
        SelectTab(Tab.Notes, false);
        OpenNote(file);
        await Task.Delay(700);
        Check("ilha: miniaturas", _noteEditor!.TestPictures(1) is { TestLoaded: true });
        await ShotAsync(folder, "ni12_ilha", 300);
        _noteEditor.TestPictures(1)!.Peek(0);
        await ShotAsync(folder, "ni13_ilha_grande", 700);
        Check("ilha: abre grande", NotePeek.IsOpen);
        SelectTab(Tab.Music, false);
        Check("sair da aba fecha", !NotePeek.IsOpen);
        SelectTab(Tab.Notes, false);
        _noteEditor.Rich!.CaretPosition = _noteEditor.Lines.Last().ContentEnd;
        await _noteEditor.PastePicture(Picture(Drawn(640, 360, Colors.Teal, Colors.Black)));
        await Task.Delay(1500);
        Check("ilha: colar salva na nota", File.ReadAllText(file).Split('\n') is [.., "linha B", var pic, ""] && pic.StartsWith("![](Anexos/imagem-"), File.ReadAllText(file));
        await ShotAsync(folder, "ni14_ilha_colada", 300);
        Check("ilha: não disputa o arrastar da prateleira", !_noteEditor.TakesDrop(Files(sea)));
        File.AppendAllText(log, fails == 0 ? "TUDO OK" : $"{fails} ERRO(S)");
    }

    /// <summary>
    /// Claude in the notes window (NOTCHY_NOTESCLAUDETEST, quick, ~15 s; a pretend Claude answers): the menu, the card while
    /// it writes and when done, Inserir abaixo / Substituir (whole lines and a few words), Ctrl+Z, an empty note, a .txt.
    /// </summary>
    private async Task NotesClaudeTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "notasclaude.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got.Replace("\n", "⏎") : "")}" + Environment.NewLine);
        }
        _notesDontCommit = true;
        NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        const string Note = "# Reunião\nfalamos sobre o lançamento, precisa revisar o site até sexta, a Ana vai cuidar das fotos\no evento fica pro dia 12";
        string file = Path.Combine(dir, "Reunião.md");
        File.WriteAllText(file, Note);
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesWindow = "";
        string answer = "- [ ] Revisar o site (até sexta)\n- [ ] Fotos — Ana";
        FakeRunner? fake = null;
        NotesWindow.TestRunner = () => fake = new FakeRunner(answer);
        await Task.Delay(1200);
        var w = NotesWindow.Open(file);
        w.Left = 200; w.Top = 150; w.Width = 900; w.Height = 620;
        await Task.Delay(1400);
        var ed = w.TestEditor!;
        var rich = ed.Rich!;
        System.Windows.Documents.Paragraph Line(int i) => (System.Windows.Documents.Paragraph)rich.Document.Blocks.ElementAt(i);
        void Render(FrameworkElement root, string name)
        {
            int pw = (int)root.ActualWidth, ph = (int)root.ActualHeight;
            if (pw <= 0 || ph <= 0) return;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x18, 0x2C)), null, new Rect(0, 0, pw, ph));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, pw, ph));
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(folder, name + ".png"));
            png.Save(f);
        }
        void Shot(string name) => Render(w.TestRoot, name);
        Shot("nc0_botao");

        w.TestClaudeMenu();
        await Task.Delay(400);
        Check("menu do Claude abre", w.TestClaudeMenuPanel != null);
        if (w.TestClaudeMenuPanel is { } menu) Render(menu, "nc1_menu");
        w.TestCloseClaudeMenu();

        // the whole note: written little by little, then done
        w.TestClaude(Loc.T("notes.ai.p.tasks"));
        await Task.Delay(90);
        Check("cartão escrevendo", w.TestClaudeOpen && w.TestClaudeState == Loc.T("notes.ai.writing"), w.TestClaudeState);
        Shot("nc2_escrevendo");
        await Task.Delay(700);
        Check("cartão pronto", w.TestClaudeState == Loc.T("notes.ai.done"), w.TestClaudeState);
        Check("pediu com a nota inteira", fake!.Prompt.Contains("a Ana vai cuidar das fotos") && fake.Prompt.Contains("# Reunião"), fake.Prompt);
        Shot("nc3_pronto");

        w.TestClaudeApply(false);
        await Task.Delay(250);
        Check("inserir abaixo", ed.Text == Note + "\n" + answer, ed.Text);
        Check("e fecha o cartão", !w.TestClaudeOpen);
        Shot("nc4_inserido");
        await Task.Delay(900);
        System.Windows.Input.ApplicationCommands.Undo.Execute(null, rich);
        await Task.Delay(250);
        Check("Ctrl+Z tira tudo de uma vez", ed.Text == Note, ed.Text);

        // the selected line, replaced
        rich.Selection.Select(Line(1).ContentStart, Line(1).ContentEnd);
        w.TestClaude(Loc.T("notes.ai.p.tasks"));
        await Task.Delay(800);
        Check("pediu só com o trecho", fake.Prompt.Contains("a Ana vai cuidar das fotos") && !fake.Prompt.Contains("Reunião"), fake.Prompt);
        w.TestClaudeApply(true);
        await Task.Delay(250);
        Check("substituir a linha selecionada", ed.Text == "# Reunião\n" + answer + "\no evento fica pro dia 12", ed.Text);
        Shot("nc5_substituido");
        System.Windows.Input.ApplicationCommands.Undo.Execute(null, rich);
        await Task.Delay(250);
        Check("e o Ctrl+Z volta", ed.Text == Note, ed.Text);

        // a few words rewritten: just those words
        answer = "precisamos revisar o site";
        int at = new System.Windows.Documents.TextRange(Line(1).ContentStart, Line(1).ContentEnd).Text.IndexOf("precisa revisar o site");
        var run = (System.Windows.Documents.Run)Line(1).Inlines.FirstInline;
        rich.Selection.Select(run.ContentStart.GetPositionAtOffset(at)!, run.ContentStart.GetPositionAtOffset(at + "precisa revisar o site".Length)!);
        w.TestClaude(Loc.T("notes.ai.p.improve"));
        await Task.Delay(800);
        w.TestClaudeApply(true);
        await Task.Delay(250);
        Check("substituir só as palavras", ed.Text == Note.Replace("precisa revisar o site", "precisamos revisar o site"), ed.Text);
        System.Windows.Input.ApplicationCommands.Undo.Execute(null, rich);
        await Task.Delay(250);

        // Esc / Descartar
        w.TestClaude(Loc.T("notes.ai.p.summary"));
        await Task.Delay(60);
        w.TestCloseClaude();
        await Task.Delay(300);
        Check("descartar fecha e não mexe na nota", !w.TestClaudeOpen && ed.Text == Note, ed.Text);
        w.TestClaude(Loc.T("notes.ai.p.summary"));
        await Task.Delay(30);
        w.TestCloseClaude();
        w.TestClaude(Loc.T("notes.ai.p.summary"));
        await Task.Delay(800);
        Check("reabrir enquanto ele some", w.TestClaudeOpen && w.TestClaudeState == Loc.T("notes.ai.done"), w.TestClaudeState);
        w.TestCloseClaude();
        await Task.Delay(300);

        // an empty note
        ed.Text = "";
        await Task.Delay(200);
        w.TestClaude(Loc.T("notes.ai.p.summary"));
        await Task.Delay(200);
        Check("nota vazia avisa", w.TestClaudeState == Loc.T("notes.ai.failed"), w.TestClaudeState);
        Shot("nc6_vazia");
        w.TestCloseClaude();

        // a .txt: plain lines below the selected one
        var plain = new NoteEditor(false, Colors.White) { Text = "a\nb" };
        plain.Plain!.Select(0, 1);
        plain.PutMarkdown("x\ny", false, NotesWindow.ClaudeOrange);
        Check(".txt: inserir abaixo", plain.Text == "a\nx\ny\nb", plain.Text);
        plain.Plain.SelectAll();
        plain.PutMarkdown("z", true, NotesWindow.ClaudeOrange);
        Check(".txt: substituir", plain.Text == "z", plain.Text);

        NotesWindow.TestRunner = null;
        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} FALHA(S)") + Environment.NewLine);
        w.Close();
    }
}
#endif
