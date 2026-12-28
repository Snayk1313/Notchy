#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// A whole note made by Claude (NOTCHY_NOTESMAKETEST, ~1 min): the sheet, the questions, the search, the writing with photos, "Trocar foto" and changes to
/// the whole note (NOTCHY_PART=1), with pretend answers and photos from the folder in NOTCHY_PHOTOS; then stopped, left, deleted and closed halfway (NOTCHY_PART=2; the two can run at once, without it both do). Off the screen.
/// </summary>
public partial class MainWindow
{
    private async Task NotesMakeTestAsync(string folder)
    {
        string log = Path.Combine(folder, "criar.txt");
        File.WriteAllText(log, "");
        int fails = 0, crashes = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}{Environment.NewLine}"); }
        DispatcherUnhandledExceptionEventHandler crash = (_, e) => { crashes++; e.Handled = true; File.AppendAllText(log, "EXCEÇÃO " + e.Exception + Environment.NewLine); };
        Application.Current.DispatcherUnhandledException += crash;
        _notesDontCommit = NotesWindow.DontCommit = NotesWindow.TestQuiet = NotesWindow.TestNoBin = true;
        string dir = Path.Combine(folder, "notas"), photos = Environment.GetEnvironmentVariable("NOTCHY_PHOTOS") ?? "";
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesTags = new(); S.NotesCard = ""; S.NotesTypingTold = true;
        S.NotesWindow = "-4000,100,1080,700,0";
        File.WriteAllText(Path.Combine(dir, "Reunião.md"), "Reunião com o pessoal do evento");
        // Wikipedia and Commons, pretended
        static string Slug(string s) => Regex.Replace(s.ToLowerInvariant().Replace('ō', 'o'), "[^a-z0-9]+", "-").Trim('-');
        NotePhotos.TestGet = async url =>
        {
            await Task.Delay(60);
            if (url.StartsWith("https://en.wikipedia.org/"))
            {
                var pages = Uri.UnescapeDataString(url[(url.IndexOf("&titles=") + 8)..]).Split('|').Select(n => File.Exists(Path.Combine(photos, Slug(n) + ".jpg"))
                    ? (object)new { title = n, pageimage = "Foto_de_" + Slug(n) + ".jpg", thumbnail = new { source = "https://thumb.wikimedia.org/t/960px-" + Slug(n) + ".jpg" } } : new { title = n });
                return JsonSerializer.SerializeToUtf8Bytes(new { query = new { pages } });
            }
            if (url.StartsWith("https://commons.wikimedia.org/"))
                return url.Contains("gsrlimit=1&") || url.Contains("gcmlimit") ? Encoding.UTF8.GetBytes("{}") : JsonSerializer.SerializeToUtf8Bytes(new { query = new { pages = Enumerable.Range(0, 8).Select(i => new { index = 8 - i, title = $"File:Troca {i}.jpg", imageinfo = new[] { new { thumburl = $"https://upload.wikimedia.org/t/500px-troca{i}.jpg" } } }) } });
            string f = Path.Combine(photos, Regex.Replace(url.Split('/')[^1], @"^\d+px-", ""));
            return File.Exists(f) ? File.ReadAllBytes(f) : null;
        };
        try
        {
            var w = NotesWindow.Open(Path.Combine(dir, "Reunião.md"));
            await Task.Delay(1200);
            if (Environment.GetEnvironmentVariable("NOTCHY_REAL") == "1")
            {
                // the real Claude and the real photos, once
                NotePhotos.TestGet = null;
                var since = System.Diagnostics.Stopwatch.StartNew();
                NotePhotos.TestSaw = s => { lock (log) File.AppendAllText(log, $"     {since.Elapsed.TotalSeconds:0.0} s {s}{Environment.NewLine}"); };
                foreach (string name in new[] { "Sensō-ji", "Tokyo Skytree", "Tokyo National Museum", "Meiji Shrine", "Zōjō-ji" })
                    Check("foto de " + name, (await NotePhotos.FindAsync(new[] { name }, default)).TryGetValue(name, out var p) && await NotePhotos.KeepAsync(dir, name, p, default) != null, p?.Url ?? "não achou");
                Check("outras fotos para trocar", (await NotePhotos.SearchAsync("Tokyo Skytree", 9, 500, default)) is { Count: 9 } more && await NotePhotos.KeepAsync(dir, "troca", NotePhotos.Wide(more[3], 960), default) != null);
                int busy = 0;
                NotePhotos.TestBusy = u => u.Contains("generator=search") && ++busy > 0;
                Check("busca ocupada: usa a categoria", (await NotePhotos.SearchAsync("Tokyo Skytree", 9, 500, default)).Count == 9 && busy == 2, busy.ToString());
                NotePhotos.TestBusy = null;
                if (Environment.GetEnvironmentVariable("NOTCHY_ONLYPHOTOS") == "1") return;
                await w.MakeRealAsync((what, ok, got) => Check(what, ok, got), (name, wait) => ShotAsync(folder, name, wait, w.TestRoot));
            }
            else await w.MakeTestAsync(dir, Check, (name, wait) => ShotAsync(folder, name, wait, w.TestRoot), (name, el) => ShotAsync(folder, name, 0, el));
        }
        catch (Exception ex) { fails++; File.AppendAllText(log, "ERRO parou: " + ex + Environment.NewLine); }
        Application.Current.DispatcherUnhandledException -= crash;
        Check("nenhuma exceção", crashes == 0, crashes.ToString());
        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} erro(s)") + Environment.NewLine);
    }
}

public partial class NotesWindow
{
    private const string MakeQuiz = """
        Claro! [{"pergunta":"Quantos dias de viagem?","opcoes":["Até 7 dias","8 a 14 dias","Mais de 14"],"varias":false},
        {"pergunta":"Quais os focos da viagem?","opcoes":["Cultura e templos","Cidades e compras","Natureza","Gastronomia"],"varias":true},
        {"pergunta":"Em que estação vai?","opcoes":["Primavera","Verão","Outono","Inverno"],"varias":false}]
        """;
    // (§ stands for #: a line that begins with it breaks the Release build, which skips this file)
    private static readonly string MakeNote = """
        Vou montar a nota.

        § Viagem ao Japão: 10 dias na primavera

        §§ Quando ir

        - A melhor janela para ver as flores vai de **26 de março a 6 de abril**
        ![Cerejeiras em flor](foto:Cherry blossom)
        - Evite a Golden Week, quando tudo fica lotado
        ![De fora](https://exemplo.com/x.png)

        §§ Roteiro sugerido
        §§§ Dias 1 a 4: Tóquio
        - Asakusa e o templo Senso-ji logo cedo
        ![Templo Senso-ji](foto:Sensō-ji)
        - O cruzamento de Shibuya no fim da tarde
        ![Cruzamento de Shibuya](foto:Shibuya Crossing)
        §§§ Dias 6 a 8: Kyoto
        - Fushimi Inari antes das 8h, com a **entrada grátis**
        ![Fushimi Inari](foto:Fushimi Inari-taisha)
        - Um lugar sem foto nenhuma
        ![Nada](foto:Lugar que não existe (Japão))

        §§ O que levar
        - [ ] Passaporte com mais de 6 meses de validade
        - [ ] Adaptador de tomada tipo A
        - [ ] Tênis confortável
        """.Replace('§', '#');

    internal async Task MakeRealAsync(Action<string, bool, string> check, Func<string, int, Task> shot)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        async Task<bool> Until(Func<bool> ok, int s) { for (var end = clock.Elapsed.TotalSeconds + s; clock.Elapsed.TotalSeconds < end && !ok();) await Task.Delay(50); return ok(); }
        AskNote();
        Ask("Um plano de viagem para o Japão, com fotos, dicas e o que levar");
        await Until(() => _stage != Stage.Think, 60);
        check($"perguntas em {clock.Elapsed.TotalSeconds:0} s", _stage == Stage.Quiz, string.Join(" / ", _quiz.Select(q => $"{q.Text} [{string.Join(", ", q.Options)}]{(q.Many ? " várias" : "")}")));
        await shot("r1_perguntas", 400);
        foreach (var q in _quiz) q.Picked.Add(q.Options[0]);
        if (_quiz.Count > 1) { ShowQuestion(1, 1); await shot("r2_pergunta2", 500); }
        clock.Restart();
        StartJob();
        await Until(() => _job?.Looks.Count > 0 || _job == null, 60);
        await shot("r3_pesquisa", 400);
        var job = _job;
        await Until(() => _writeTicks || _job == null, 200);
        double from = clock.Elapsed.TotalSeconds;
        await shot("r4_escrevendo", 2500);
        await Until(() => _job == null, 120);
        check($"pronta: escrever começou em {from:0} s, acabou em {clock.Elapsed.TotalSeconds:0} s, {job?.Photos.Count(p => p.Value != null)} de {job?.Wanted.Count} fotos", _job == null && _stage == Stage.None, "\n" + _title.Text + "\n" + _editor!.Text);
        await shot("r5_pronta", 1500);
    }

    internal async Task MakeTestAsync(string dir, Action<string, bool, string> check, Func<string, int, Task> shot, Func<string, FrameworkElement, Task> shotOf)
    {
        void Check(string what, bool ok, string got = "") => check(what, ok, got);
        async Task<bool> Until(Func<bool> ok, int ms = 6000) { for (int i = 0; i < ms / 25 && !ok(); i++) await Task.Delay(25); return ok(); }
        string[] Files() => Directory.GetFiles(dir, "*.md").Select(f => Path.GetFileNameWithoutExtension(f)!).OrderBy(f => f).ToArray();
        KeyButton? Btn(string text) => KeyButton.In(_sheetIn).OfType<KeyButton>().FirstOrDefault(b => new KeyPeer(b).GetName() == text);
        bool Lit(string text) => Btn(text)?.Tag is "on";
        string quiz = MakeQuiz, note = MakeNote.Replace("\r", "");
        FakeRunner? lastNote = null;
        string[] looks = { "preço do Japan Rail Pass", "previsão das cerejeiras em 2027" };
        TestRunner = () => lastNote = new FakeRunner(note, looks) { Plain = quiz };

        string part = Environment.GetEnvironmentVariable("NOTCHY_PART") ?? "";
        async Task ToSearch()
        {
            if (_stage != Stage.Ask) AskNote();
            Ask("Um plano de viagem para o Japão");
            await Until(() => _stage == Stage.Quiz);
            _quiz[1].Picked.AddRange(new[] { "Natureza", "Gastronomia" });
            await Task.Delay(120);
            MClick(Btn(Loc.T("notes.new.now"))!);
        }
        if (part == "2")
        {
            File.WriteAllText(Path.Combine(dir, "Viagem ao Japão - 10 dias na primavera.md"), "a da primeira parte");
            _asked = "Um plano";
            await Worst();
            return;
        }

        // ---- reading what comes
        var q = Questions(MakeQuiz);
        Check("perguntas lidas do JSON com conversa em volta", q.Count == 3 && !q[0].Many && q[1].Many && q[1].Options.Count == 4);
        Check("perguntas estranhas viram nenhuma", Questions("não sei").Count == 0 && Questions("[{\"pergunta\":1}]").Count == 0 && Questions("[1,2]").Count == 0 && Questions("[{").Count == 0 && Questions("][").Count == 0);
        var none = new Dictionary<string, string?>();
        string body = note[(note.IndexOf("primavera\n") + 10)..];
        var known = new Dictionary<string, string?> { ["Cherry blossom"] = "Anexos/a.jpg", ["Sensō-ji"] = "?", ["Lugar que não existe (Japão)"] = null };
        string bad = "";
        for (int i = 0; i <= body.Length; i++)
            foreach (string l in TestLines(body, i, known))
                if (Regex.Matches(l, @"\*\*").Count % 2 == 1 || l.StartsWith("![") && !l.EndsWith(")") || l.Contains("exemplo.com") || Regex.IsMatch(l, @"^(#+|-|- \[.?\]?)$")) bad = $"{i}: {l}";
        Check("nenhuma marca pela metade, letra por letra", bad == "", bad);
        var whole = TestLines(body, -1, known);
        Check("no fim: foto achada fica, a que falta e a de fora saem", whole.Count(l => l.StartsWith("![")) == 1 && whole.Contains("![Cerejeiras em flor|220](Anexos/a.jpg)"), string.Join(" / ", whole.Where(l => l.StartsWith("!["))));

        // ---- the hint of an empty note
        NewNote();
        await Task.Delay(500);
        Check("nota vazia mostra a dica", TestEmptyHint);
        await shot("n1_vazia", 100);
        ed().Rich!.CaretPosition.InsertTextInRun("a");
        await Task.Delay(300);
        Check("a dica some ao escrever", !TestEmptyHint && _hint.Visibility != Visibility.Visible);
        ed().Rich!.Document.Blocks.Clear();
        await Task.Delay(300);
        Check("a dica volta ao apagar", TestEmptyHint);

        // ---- asking
        MClick(KeyButton.In(_hint)[0]);
        await shot("n2_pedido", 500);
        Check("a dica abre o pedido", _stage == Stage.Ask && _page!.Visibility == Visibility.Hidden);
        var box = KeyButton.In(_sheetIn).OfType<TextBox>().First();
        box.Text = "Um plano de viagem para o Japão, com fotos, dicas e o que levar";
        await shot("n3_pedido", 300);
        var field = (Border)((FrameworkElement)box.Parent).Parent;
        box.Text = "Um plano de viagem"; await Task.Delay(350);
        Check("pedido de uma linha: campo baixo", Near(field.ActualHeight, 46), field.ActualHeight.ToString("0"));
        box.Text = string.Join(" ", Enumerable.Repeat("Um plano de viagem para o Japão na primavera, com fotos dos lugares.", 3));
        box.CaretIndex = box.Text.Length;
        await shot("n3b_cresce", 350);
        Check("pedido comprido: o campo cresce", field.ActualHeight is > 75 and < 110, field.ActualHeight.ToString("0"));
        box.Text += box.Text + box.Text + box.Text;
        await Task.Delay(350);
        Check("muito comprido: para em 128", Near(field.ActualHeight, 128), field.ActualHeight.ToString("0"));
        box.Text = "Japão";
        await Task.Delay(350);
        Check("curto de novo: volta", Near(field.ActualHeight, 46), field.ActualHeight.ToString("0"));
        for (int i = 0; i < 12; i++) MClick(Btn(Loc.T("notes.new.idea." + new[] { "trip", "recipe", "study", "list" }[i % 4]))!);
        Check("ideias clicadas em sequência: só o começo muda", box.Text == Loc.T("notes.new.idea.list.start") + "Japão", box.Text);
        MClick(Btn(Loc.T("notes.new.idea.trip"))!);
        Check("ideia: escreve o começo e o que já havia continua", box.Text == "Um plano de viagem para Japão" && box.CaretIndex == box.Text.Length, box.Text);
        MHover(Btn(Loc.T("notes.new.idea.recipe"))!, true);
        await shot("n3c_ideias", 350);
        Ask(box.Text);
        await shot("n4_pensando", 350);
        Check("pensando", _stage == Stage.Think && _leaf!.Reading);
        Check("perguntas", await Until(() => _stage == Stage.Quiz) && _quizAt == 0);
        await shot("n5_pergunta1", 450);
        MHover(Btn("Até 7 dias")!, true);
        await Task.Delay(300);
        MHover(Btn("Até 7 dias")!, false); MHover(Btn("Mais de 14")!, true);
        await shot("n6_mola", 90);
        MClick(Btn("8 a 14 dias")!);
        await shot("n6b_tinta", 60);
        await Task.Delay(540);
        Check("a tinta acaba numa cor só", Btn("8 a 14 dias")!.Background == Orange);
        Check("a escolhida acende antes de passar", _quizAt == 0 && Lit("8 a 14 dias"));
        await Task.Delay(600);
        Check("uma resposta: passa sozinha", _quizAt == 1);
        MClick(Btn("Cultura e templos")!); MClick(Btn("Gastronomia")!); MClick(Btn("Natureza")!); MClick(Btn("Natureza")!);
        for (int i = 0; i < 10; i++) { MClick(Btn("Cidades e compras")!); await Task.Delay(i * 13 % 70); }
        await shot("n7_varias", 500);
        Check("marcar e desmarcar 10 vezes: apagada e na cor de descanso", !Lit("Cidades e compras") && Btn("Cidades e compras")!.Background is SolidColorBrush { Color.R: 255 });
        Check("várias respostas: marca e desmarca, sem passar", _quizAt == 1 && string.Join(",", _quiz[1].Picked) == "Cultura e templos,Gastronomia", string.Join(",", _quiz[1].Picked));
        MClick(Btn(Loc.T("notes.new.other"))!);
        await Task.Delay(100);
        var own = KeyButton.In(_sheetIn).OfType<TextBox>().First();
        own.Text = "Anime e jogos";
        await shot("n8_outro", 100);
        own.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(own)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
        await Task.Delay(300);
        Check("resposta própria entra marcada", Lit("Anime e jogos") && _quizAt == 1);
        MClick(Btn(Loc.T("notes.new.back"))!);
        await shot("n9_voltou", 450);
        Check("voltar mostra o que estava escolhido", _quizAt == 0 && Lit("8 a 14 dias") && !Lit("Até 7 dias"));
        MClick(Btn("Até 7 dias")!); await Task.Delay(400); MClick(Btn("Mais de 14")!); await Task.Delay(400); MClick(Btn("8 a 14 dias")!);
        await Task.Delay(400);
        Check("outra escolha recomeça a contagem", _quizAt == 0 && Lit("8 a 14 dias"));
        await Task.Delay(800);
        Check("cliques seguidos: vale o último e vai à que falta", _quizAt == 2 && _quiz[0].Picked.SequenceEqual(new[] { "8 a 14 dias" }), $"pergunta {_quizAt} {string.Join(",", _quiz[0].Picked)}");
        await shot("n9c_etiquetas", 300);
        Check("as respondidas viram etiquetas, na ordem", Btn("8 a 14 dias") != null && Btn("Cultura e templos, Gastronomia, Anime e jogos") != null);
        MHover(Btn("8 a 14 dias")!, true);
        await shot("n9d_lapis", 300);
        MClick(Btn("8 a 14 dias")!); 
        await Task.Delay(400);
        Check("etiqueta: volta direto àquela pergunta", _quizAt == 0 && Lit("8 a 14 dias"));
        MClick(Btn("Cultura e templos, Gastronomia, Anime e jogos")!); 
        await Task.Delay(400);
        Check("as várias continuam marcadas", _quizAt == 1 && Lit("Gastronomia") && Lit("Anime e jogos") && !Lit("Natureza"));
        MClick(Btn(Loc.T("notes.new.next"))!);
        await Task.Delay(400);
        MClick(Btn("Primavera")!);
        await Task.Delay(1500);
        Check("última pergunta: espera o botão Criar nota", _stage == Stage.Quiz && _quizAt == 2 && _job == null && Lit("Primavera") && Btn(Loc.T("notes.new.make")) != null);
        await shot("n9b_ultima", 0);
        MClick(Btn(Loc.T("notes.new.make"))!);
        await Task.Delay(150);
        Check("Criar nota começa", _stage == Stage.Search && JobHere);
        StopJob();
        await Task.Delay(400);
        Ask(_asked);
        await Until(() => _stage == Stage.Quiz);
        await Task.Delay(100);
        ShowQuestion(1, 1);
        await Task.Delay(100);
        MClick(Btn(Loc.T("notes.new.back"))!);
        await Task.Delay(50);
        MClick(Btn(Loc.T("notes.new.back"))!);
        await Task.Delay(400);
        Check("voltar da primeira: o pedido, com o texto", _stage == Stage.Ask && KeyButton.In(_sheetIn).OfType<TextBox>().First().Text.StartsWith("Um plano"));

        // ---- the search, stopped, left and come back to
        await ToSearch();
        Check("criar já: começa a pesquisa", _stage == Stage.Search && JobHere, _stage.ToString());
        Check("as respostas vão no pedido", _job!.Prompt.Contains("Quais os focos da viagem? Natureza, Gastronomia"), _job.Prompt);
        Check("pesquisa ligada", lastNote!.Research && lastNote.System == Loc.T("notes.new.p.note"));
        await shot("n10_pesquisa", 600);
        await Until(() => TestLooks.StartsWith("✓"), 1500);
        Check("lista o que procura: a de antes com visto", TestLooks == $"✓ {looks[0]} / ✦ {looks[1]}", TestLooks);
        MHover(_stopBtn, true);
        await shot("n10b_parar", 350);
        MHover(_stopBtn, false);
        StopJob();
        await Task.Delay(400);
        Check("parar na pesquisa: volta ao pedido, com o texto", _job == null && _stage == Stage.Ask && _asked.StartsWith("Um plano") && !TestStopShown);
        await ToSearch();
        OpenFile(Path.Combine(dir, "Reunião.md"));
        await shot("n11_outra_nota", 300);
        Check("outra nota aberta: a folha sai e o Claude segue", _stage == Stage.None && _page!.IsVisible && _job != null);
        Check("a nota parada não deixou arquivo", Files().Length == 2, string.Join(", ", Files()));
        AskNote();
        await Task.Delay(100);
        Check("a estrela leva à nota que está sendo feita", JobHere);
        Check("começa a escrever", await Until(() => _writeTicks));
        await shot("n12_escrevendo", 250);
        Check("uma só luz em volta", _edgeLight != null && ((Grid)_stopBtn.Parent).Children.OfType<Canvas>().Count() == 1);
        Check("as molduras das fotos aparecem", await Until(() => ed().TestHoles > 0 || ed().TestPicturesIn > 0));
        await shot("n13_escrevendo", 350);
        Check("ninguém escreve junto", ed().Rich!.IsReadOnly && _format.Visibility != Visibility.Visible && _title.IsReadOnly);
        Check("termina", await Until(() => _job == null, 15000), TestJob);
        await shot("n14_comemora", 950);
        Check("a folhinha comemora no canto", ((Grid)_stopBtn.Parent).Children.OfType<Grid>().Any(g => g.Tag is "cheer"));
        await shot("n14b_estrelas", 180);
        await shot("n14_pronta", 2100);
        Check("e vai embora, com a luz", !((Grid)_stopBtn.Parent).Children.OfType<Grid>().Any(g => g.Tag is "cheer") && !((Grid)_stopBtn.Parent).Children.OfType<Canvas>().Any());
        Check("nenhuma cor de tinta quente fica no texto", !ed().Rich!.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().SelectMany(p => p.Inlines.OfType<System.Windows.Documents.Run>()).Any(r => r.ReadLocalValue(System.Windows.Documents.TextElement.ForegroundProperty) != DependencyProperty.UnsetValue));
        string path = _file!.Path, saved = File.ReadAllText(path).Replace("\r", "");
        Check("o nome da nota é o título", Path.GetFileNameWithoutExtension(path) == "Viagem ao Japão - 10 dias na primavera", Path.GetFileName(path));
        Check("salva com as 4 fotos e sem sobras", Regex.Matches(saved, @"^!\[[^\]]+\|220\]\(Anexos/[^)]+\)$", RegexOptions.Multiline).Count == 4 && !saved.Contains("foto:") && !saved.Contains("exemplo.com") && !saved.Contains("Vou montar"), saved);
        Check("o que se vê é o que foi salvo", ed().Text == saved);
        Check("as fotos estão em Anexos com o nome de origem", Directory.GetFiles(Path.Combine(dir, "Anexos")).Any(f => f.Contains("Fushimi Inari-taisha - Foto de fushimi")), string.Join(", ", Directory.GetFiles(Path.Combine(dir, "Anexos")).Select(Path.GetFileName)));
        Check("volta a ser uma nota comum", !ed().Rich!.IsReadOnly && ed().Rich!.IsUndoEnabled && !ed().Rich!.CanUndo && _format.IsVisible && _claudeBtn!.IsVisible && !TestStopShown);
        Check("terminou no começo da nota", ed().ScrollTop < 2, ed().ScrollTop.ToString("0"));

        // ---- another photo
        int line = ed().Text.Split('\n').ToList().FindIndex(l => l.Contains("Fushimi Inari|"));
        var row = ed().TestPictures(line)!;
        row.BringIntoView();
        ed().PickPicture(row, 0, bar: true);
        await shot("n15_barra", 500);
        string before = ed().Text;
        ed().AskSwap(row, 0, row);
        Check("trocar foto: 8 opções", await Until(() => TestSwap.Count == 8), TestSwap.Count.ToString());
        await Task.Delay(400);
        await shotOf("n16_troca", TestSwapPanel!);
        MHover(TestSwap[2], true); MHover(TestSwap[2], false); MHover(TestSwap[5], true);
        await shot("n17_passando", 350);
        MHover(TestSwap[5], false);
        await Task.Delay(300);
        Check("só passar por cima não muda a nota", ed().Text == before);
        MClick(TestSwap[5]); 
        Check("a escolhida entra na nota", await Until(() => ed().Text != before) && ed().Text.Contains("![Fushimi Inari|220](Anexos/Fushimi%20Inari-taisha%20-%20Troca%20"), ed().Text.Split('\n').FirstOrDefault(l => l.Contains("Fushimi Inari|")) ?? "");
        await shot("n18_trocada", 900);
        ed().Rich!.Undo();
        await Task.Delay(300);
        Check("Ctrl+Z traz a foto de antes", ed().Text == before);

        // ---- the copied picture in its place
        async Task<NoteImages> OpenSwap(IDataObject clip)
        {
            NoteEditor.TestClipboard = clip;
            var r = ed().TestPictures(line)!;
            r.BringIntoView();
            ed().PickPicture(r, 0, bar: true);
            await Task.Delay(150);
            ed().AskSwap(r, 0, r);
            await Task.Delay(500);
            return r;
        }
        var hill = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(Directory.GetFiles(Path.Combine(dir, "Anexos"), "*Foto de shibuya*")[0]), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        var clipText = new DataObject(DataFormats.UnicodeText, "só texto");
        await OpenSwap(clipText);
        Check("sem foto copiada: Colar foto apagado, Ctrl+V é do texto", TestPaste is { IsEnabled: false } && !TestCtrlV());
        await shotOf("n18b_sem_colar", TestSwapPanel!);
        _swap!.IsOpen = false;
        var clip = new DataObject(); clip.SetImage(hill);
        await OpenSwap(clip);
        Check("com foto copiada: Colar aceso", TestPaste is { IsEnabled: true });
        await shotOf("n18c_colar", TestSwapPanel!);
        MHover(TestPaste!, true);
        await shot("n18d_vendo", 350);
        Check("só passar por cima não muda a nota (colar)", ed().Text == before);
        for (int i = 0; i < 5; i++) if (TestPaste is { } p) MClick(p);
        Check("clicar 5 vezes troca uma vez", await Until(() => ed().Text != before) && ed().Text.Contains("![Fushimi Inari|220](Anexos/imagem-"), ed().Text.Split('\n')[line]);
        await Task.Delay(500);
        ed().Rich!.Undo();
        await Task.Delay(300);
        Check("Ctrl+Z desfaz a colada", ed().Text == before);
        int kept = Directory.GetFiles(Path.Combine(dir, "Anexos")).Length;
        var file = new DataObject(); file.SetFileDropList(new() { Directory.GetFiles(Path.Combine(dir, "Anexos"), "*Foto de shibuya*")[0] });
        await OpenSwap(file);
        Check("Ctrl+V com a janelinha aberta também troca", TestCtrlV() && await Until(() => ed().Text != before) && ed().Text.Split('\n')[line].Contains("shibuya"), ed().Text.Split('\n')[line]);
        Check("arquivo que já é da nota: nem copiado nem apagado", Directory.GetFiles(Path.Combine(dir, "Anexos")).Length == kept);
        ed().Rich!.Undo();
        await Task.Delay(300);
        NoteEditor.TestClipboard = null;

        // ---- a change to the whole note, with a photo of what's new
        TestRunner = () => new FakeRunner(before + "\n### Dia 10: Osaka\n- Dotonbori à noite\n![Dotonbori](foto:Dotonbori)");
        ed().Rich!.Selection.Select(ed().Rich!.Document.ContentStart, ed().Rich!.Document.ContentStart);
        AskClaude("Adiciona um dia em Osaka");
        Check("ajuste na nota inteira", await Until(() => _claude == null && _answer.Contains("Dotonbori%20-%20Foto"), 12000), _answer.Length.ToString());
        Check("mudança na nota: Substituir em destaque; resumo: Inserir abaixo", Continues(before, _answer) && !Continues(before, "Um resumo curto\n- Tóquio"));
        _cardScroll!.ScrollToEnd();
        await shot("n19_ajuste", 700);
        Apply(true);
        await Task.Delay(700);
        Check("as fotos continuam e a nova entra", Regex.Matches(ed().Text, @"\]\(Anexos/").Count == 5 && !ed().Text.Contains("foto:"), Regex.Matches(ed().Text, @"\]\(Anexos/").Count.ToString());

        if (part == "1") { Close(); return; }
        await Worst();

        // ---- the worst of it
        async Task Worst()
        {
        TestRunner = () => lastNote = new FakeRunner(note, looks) { Plain = quiz };
        OpenFile(Path.Combine(dir, "Reunião.md"));
        for (int i = 0; i < 15; i++) { AskNote(); await Task.Delay(i * 7 % 60); }
        await Task.Delay(500);
        Check("15 cliques na estrela: a folha aberta e inteira", _stage == Stage.Ask && _sheet.IsVisible && _sheet.Opacity > 0.99 && _page!.Visibility == Visibility.Hidden);
        AskNote();
        await Task.Delay(500);
        Check("mais um: a nota de volta", _stage == Stage.None && _page!.IsVisible && _page.Opacity > 0.99 && !_sheet.IsVisible);
        Check("o texto do pedido não se perde", _asked.Length > 0);

        await ToSearch();
        await Until(() => _writeTicks && _job!.Shown > 200);
        StopJob();
        await Task.Delay(500);
        string cut = File.ReadAllText(_file!.Path);
        Check("parar no meio: fica o que saiu, sem pedaços", _job == null && cut.Length > 60 && !cut.Contains("foto:") && !ed().Rich!.IsReadOnly && Path.GetFileName(_file.Path).StartsWith("Viagem ao Japão - 10 dias na primavera 2"), Path.GetFileName(_file.Path) + ": " + cut);

        await ToSearch();
        await Until(() => _writeTicks);
        OpenFile(Path.Combine(dir, "Reunião.md"));
        Check("saiu da nota no meio: termina sozinha", await Until(() => _job == null, 12000));
        await shot("n20_pronta_longe", 250);
        string away = Path.Combine(dir, "Viagem ao Japão - 10 dias na primavera 3.md");
        Check("salva inteira, com as fotos", File.Exists(away) && File.ReadAllText(away).Replace("\r", "") is var t3 && t3.Contains("Tênis confortável") && Regex.Matches(t3, @"\]\(Anexos/").Count == 4, string.Join(", ", Files()));
        Check("a nota aberta não mudou", ed().Text == "Reunião com o pessoal do evento");
        Check("a lista está no lugar", ListWrong() == "" || await Until(() => ListWrong() == "", 2000), ListWrong());

        await ToSearch();
        await Until(() => _writeTicks && _job!.Shown > 100);
        for (int i = 0; i < 8; i++) { StepNote(1); await Task.Delay(30); StepNote(-1); await Task.Delay(40); }
        Check("indo e voltando no meio", _job == null || JobHere && _writeTicks, TestJob);
        TogglePin();
        await Until(() => _job == null, 12000);
        await Task.Delay(500);
        Check("fixada no meio: continua fixada com o nome novo", IsPinned(_file!.Path) && File.Exists(_file.Path) && ed().Text.Contains("Tênis"), Path.GetFileName(_file.Path));
        int had = Files().Length;
        await ToSearch();
        await Until(() => _writeTicks && _job!.Shown > 100);
        DeleteNote();
        await Task.Delay(600);
        Check("apagada no meio: para e some", _job == null && Files().Length == had && !_writeTicks && !TestStopShown, string.Join(", ", Files()));

        // ---- things going wrong
        quiz = "erro: Sem internet agora";
        if (_stage != Stage.Ask) AskNote();
        Ask("Lista de mudança");
        await Until(() => _stage == Stage.Ask);
        await shot("n21_erro", 400);
        Check("erro nas perguntas: volta ao pedido e diz", _stage == Stage.Ask && _asked == "Lista de mudança" && ((Panel)_sheetIn.Children[0]).Children.OfType<TextBlock>().Any(x => x.Text == "Sem internet agora"));
        quiz = "[]"; note = "erro: Limite de uso atingido";
        Ask("Lista de mudança");
        Check("sem perguntas: vai direto", await Until(() => _stage == Stage.Search));
        Check("erro na pesquisa: volta ao pedido", await Until(() => _stage == Stage.Ask) && _job == null);
        note = "Só um texto sem título, com **negrito**";
        Ask("Lista de mudança");
        await Until(() => _stage == Stage.Search);
        Check("nota sem título: usa o pedido", await Until(() => _job == null, 9000) && Path.GetFileNameWithoutExtension(_file!.Path) == "Lista de mudança" && ed().Text.StartsWith("Só um texto"), Path.GetFileName(_file!.Path));
        NotePhotos.TestGet = _ => Task.FromResult<byte[]?>(null);
        (quiz, note) = ("[]", MakeNote.Replace("\r", ""));
        AskNote();
        Ask("Sem fotos");
        Check("sem internet para as fotos: a nota sai sem elas", await Until(() => _file!.Path.Contains("primavera") && _job == null, 12000) && !ed().Text.Contains("![") && ed().Text.Contains("Tênis"), ed().Text.Length.ToString());

        // ---- closed halfway
        AskNote();
        Ask("Fechar no meio");
        await Until(() => _writeTicks && _job!.Body.Contains("Kyoto"));
        had = Files().Length;
        Close();
        await Task.Delay(400);
        Check("fechar no meio: o que foi escrito fica salvo", _job == null && Files().Length == had && !Files().Any(f => f.StartsWith(Loc.T("notes.new"))), string.Join(", ", Files()));
        }

        NoteEditor ed() => _editor!;
    }
}
#endif
