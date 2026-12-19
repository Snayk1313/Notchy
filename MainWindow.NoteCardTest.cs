#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Notchy;

/// <summary>The home page's Notas widget (NOTCHY_NOTECARDTEST, ~25 s): ticks, adds, changes size and note, in a folder of its own; no keys, no settings saved.</summary>
public partial class MainWindow
{
    private async Task NoteCardTestAsync(string folder)
    {
        string log = Path.Combine(folder, "cardnotas.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}{Environment.NewLine}"); }
        var bad = NoteTasks.SelfCheck();
        Check("ler, marcar e somar no texto", bad.Count == 0, string.Join(" / ", bad));
        _notesDontCommit = NotesWindow.DontCommit = NotesWindow.TestQuiet = _widgetTestNoSave = _tiltOffForTest = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesCard = "";
        _forcedState = IslandState.Expanded;
        _userTab = Tab.Home; // (music playing would open its own tab)
        UpdateState();
        await Task.Delay(2500); // (the island opening)
        SelectTab(Tab.Home, false);
        async Task Size(int w, int h)
        {
            S.Widgets = new() { new() { Id = "notes", W = w, H = h }, new() { Id = "music", W = w == 4 ? 4 : 2, H = 1 } };
            _widgetPage = 0;
            ArrangeHomeCards();
            await Task.Delay(700);
        }
        void Click(UIElement el) => el.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        string Rows() => string.Join("|", NoteCardRows().Select(r => r.Tag));

        // ---- nothing yet: the first to-do makes the note
        await Size(2, 1);
        Check("sem nota: nenhum arquivo criado", Directory.GetFiles(dir).Length == 0);
        await ShotAsync(folder, "c_0_vazio", 0);
        SetNoteCardAdding(true, keyboard: false);
        _ncBox.Text = "Comprar café";
        await ShotAsync(folder, "c_1_escrevendo", 300);
        AddNoteCardTask();
        string path = Path.Combine(dir, Loc.T("card.notes.list") + ".md");
        Check("a primeira cria a nota Tarefas", File.Exists(path) && File.ReadAllText(path) == "- [ ] Comprar café" && S.NotesCard == path);
        SetNoteCardAdding(false);

        // ---- ticking: written at once, then the next one comes
        const string body = "# Semana\n- [x] Pagar a internet\n- [ ] Responder o contador\n- [ ] Revisar o roteiro do vídeo novo antes de mandar para a equipe toda\n- [ ] Marcar a revisão do carro\n- [ ] Renovar o seguro\nfim";
        File.WriteAllText(path, body);
        UpdateHomeLive();
        await Task.Delay(500);
        Check("mudou no arquivo, mudou no card", Rows() == "Responder o contador", Rows());
        await ShotAsync(folder, "c_2_2x1", 0);
        Click(NoteCardRows()[0]);
        Check("marcada já está na nota", File.ReadAllText(path) == body.Replace("[ ] Responder", "[x] Responder"));
        await ShotAsync(folder, "c_3_marcada", 350);
        await Task.Delay(1400);
        Check("entra a próxima", Rows().StartsWith("Revisar o roteiro") && NoteCardRows().Count == 1, Rows());
        await ShotAsync(folder, "c_4_proxima", 0);

        // ---- open in the Notas tab with something not saved: both stay
        OpenNote(path);
        _noteEditor!.Text = File.ReadAllText(path) + " escrito na aba";
        _noteDirty = true;
        Click(NoteCardRows()[0]);
        string after = File.ReadAllText(path);
        Check("nota aberta na aba: nada se perde", after.EndsWith("fim escrito na aba") && after.Contains("[x] Revisar"), after);
        await Task.Delay(1500);

        foreach (var (w, h) in WidgetSizes)
        {
            File.WriteAllText(path, body);
            await Size(w, h);
            await ShotAsync(folder, $"t_{w}x{h}", 0);
            foreach (var r in NoteCardRows())
                Check($"{w}x{h}: cabe no card", r.TranslatePoint(new Point(r.ActualWidth, r.ActualHeight), Card("notes").Body) is var p && p.Y <= Card("notes").Body.ActualHeight - 4 && p.X <= Card("notes").Body.ActualWidth + 1, $"{p} de {Card("notes").Body.RenderSize}");
        }

        // ---- 2×2: two ticked one after the other, then adding
        await Size(2, 2);
        var two = NoteCardRows();
        Click(two[0]);
        await Task.Delay(150);
        Click(two[2]);
        await Task.Delay(1700);
        Check("duas seguidas", Rows().Count(ch => ch == '|') == 1 && !Rows().Contains("contador") && !Rows().Contains("revisão"), Rows());
        SetNoteCardAdding(true, keyboard: false);
        _ncBox.Text = "Ligar para a oficina";
        AddNoteCardTask();
        await Task.Delay(500);
        Check("a nova é a da vez", Rows().StartsWith("Ligar para a oficina|"), Rows());
        await ShotAsync(folder, "c_5_nova_2x2", 0);
        SetNoteCardAdding(false);
        while (NoteCardRows().FirstOrDefault() is { } next) { Click(next); await Task.Delay(1100); }
        await ShotAsync(folder, "c_6_tudo_feito", 300);
        Check("tudo feito", !File.ReadAllText(path).Contains("[ ]"));

        // ---- the list where widgets are chosen; being edited
        OpenSubPage(Loc.T("cards.title"), HomeCardsPage, slide: 0);
        await ShotAsync(folder, "l_lista", 900);
        CloseSubPage(animate: false);
        EnterWidgetEdit();
        await ShotAsync(folder, "l_editando", 900);
        ExitWidgetEdit();
        await Task.Delay(600);

        // ---- on a side
        var place = S.Place;
        File.WriteAllText(path, body);
        S.Place = IslandPlace.Left;
        ApplySettings();
        await Task.Delay(1500);
        UpdateState();
        SelectTab(Tab.Home, false);
        foreach (var (w, h) in new[] { (2, 1), (2, 2), (1, 2) })
        {
            await Size(w, h);
            await ShotAsync(folder, $"s_lateral_{w}x{h}", 600);
        }
        S.Place = place;
        ApplySettings();
        await Task.Delay(1500);
        SelectTab(Tab.Home, false);

        // ---- another note: the menu, a text, many to-dos, a .txt
        File.WriteAllText(Path.Combine(dir, "Roteiro do vídeo.md"), "# Abertura\nComeçar pela cidade vista de cima, sem narração, e só depois entrar com a voz.\n\n- som da rua\n- **luz** da tarde\nLembrar de gravar à noite também, se não chover.");
        File.WriteAllText(Path.Combine(dir, "Muitas.md"), string.Join("\n", Enumerable.Range(1, 40).Select(i => $"- [{(i < 18 ? 'x' : ' ')}] tarefa {i}")));
        File.WriteAllText(Path.Combine(dir, "solto.txt"), "- [ ] num .txt é só texto\nsegunda linha");
        OpenNoteCardMenu();
        await ShotAsync(folder, "c_7_menu", 400);
        CloseNoteCardMenu();
        foreach (var (n, w, h) in new[] { ("Roteiro do vídeo.md", 2, 1), ("Roteiro do vídeo.md", 2, 2), ("Roteiro do vídeo.md", 1, 1), ("Muitas.md", 2, 1), ("solto.txt", 2, 1) })
        {
            S.NotesCard = Path.Combine(dir, n);
            await Size(w, h);
            await ShotAsync(folder, $"n_{Path.GetFileNameWithoutExtension(n)}_{w}x{h}", 0);
        }
        Check(".txt: sem tarefas para marcar", NoteCardRows().Count == 0);

        // ---- renamed, and deleted
        S.NotesCard = path;
        OpenNote(path);
        _noteTitle.Text = "Minha semana";
        RenameNote();
        Check("renomeada: o card acompanha", S.NotesCard.EndsWith("Minha semana.md") && File.Exists(S.NotesCard), S.NotesCard);
        File.Delete(S.NotesCard);
        UpdateNoteCard();
        Check("apagada: volta para Tarefas, sem criar nada", _ncTitle.Text == Loc.T("card.notes.list") && !File.Exists(path), _ncTitle.Text);

        Card("notes").Button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Task.Delay(500);
        Check("clicar no card abre a aba Notas", _tab == Tab.Notes);
        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} erro(s)") + Environment.NewLine);
    }
}
#endif
