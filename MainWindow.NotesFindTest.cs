#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// The notes' search (NOTCHY_NOTESFINDTEST, ~45 s): the lines in the list, the capsule, the pill on the right letters, replacing and Ctrl+Z,
/// files, small windows, everything in a hurry. Nothing is saved in the settings.
/// </summary>
public partial class MainWindow
{
    private async Task NotesFindTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "busca.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got.Replace("\n", "⏎") : "")}" + Environment.NewLine);
        }
        _notesDontCommit = NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesTags = new(); S.NotesWindow = ""; S.NotesTypingTold = true;
        string P(string n) => Path.Combine(dir, n + ".md");
        string festa = "# Festa da firma\nRafael liga para a empresa de som na quarta.\nBruno reserva o salão.\n\n- [ ] Caixa de **som** pequena, para a entrada\n- [x] Cabo grande\n1. teste de so**m c**om a banda\n"
            + string.Join("\n", Enumerable.Range(1, 40).Select(i => $"linha {i} do meio")) + "\nDevolver o som até domingo\nPagar o *Som*";
        File.WriteAllText(P("Festa"), festa);
        File.WriteAllText(P("Reunião"), "O site novo entra no ar no dia 12.\nFalar com Bruno sobre o som do vídeo de abertura.");
        File.WriteAllText(P("Som da sala"), "Comprar fio.");
        File.WriteAllText(P("Café"), "Um café, dois cafes e um CAFÉ.\nVer [a loja](http://exemplo.com/xicara) amanhã.");
        File.WriteAllText(P("Muitas"), string.Join("\n", Enumerable.Range(1, 9).Select(i => $"palavra uva número {i}")));
        File.WriteAllText(P("Vazia"), "");
        int age = 0;
        foreach (string n in new[] { "Festa", "Reunião", "Som da sala", "Café", "Muitas", "Vazia" }) File.SetLastWriteTime(P(n), DateTime.Now.AddMinutes(-10 - age++)); // (the list's order)
        string txt = Path.Combine(folder, "config.txt");
        File.WriteAllText(txt, "som = 1\r\nporta = 8765\r\nsom alto = 2");
        S.NotesRecent.Add(txt);
        await Task.Delay(800);
        var w = NotesWindow.Open(P("Festa"));
        w.Left = -4000; w.Top = 120; w.Width = 900; w.Height = 640;
        w.SetScale(1, animate: false);
        w.Zoom(S.NotesZoom);
        await Task.Delay(1000);
        NoteEditor Ed() => w.TestEditor!;

        void Shot(string name)
        {
            var root = w.TestRoot;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x33, 0x20, 0x3F)), null, new Rect(root.RenderSize));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(root.RenderSize));
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(root.ActualWidth * 1.5), (int)(root.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(bmp) } };
            using var f = File.Create(Path.Combine(folder, name + ".png"));
            png.Save(f);
        }
        // the pill right over its letters, inside the text's own view
        string PillWrong()
        {
            var (pill, word) = Ed().TestPill;
            if (word.IsEmpty || word.Width == 0) return $"sem palavra: pílula {pill} \"{Ed().TestHit}\", linha {Ed().HitLine}, altura {Ed().ActualHeight:0}";
            if (Math.Abs(pill.X + 2 - word.X) > 1 || Math.Abs(pill.Y - word.Y) > 1 || Math.Abs(pill.Width - 4 - word.Width) > 1.5) return $"pílula {pill}, palavra {word}";
            return word.Top < 0 || word.Bottom > Ed().ActualHeight ? $"fora da vista: {word}" : "";
        }
        async Task Step(int by) { w.TestStep(by); await Task.Delay(600); }

        try
        {
            // ---- 1. the list
            w.TestSearch("som");
            await Task.Delay(700);
            Check("1 quantas notas", w.TestSearchInfo == "4 notas", w.TestSearchInfo);
            Check("1 trechos sob cada nota", w.TestFoundLines.Contains("empresa de som na quarta") && w.TestFoundLines.Contains("Caixa de som pequena") && w.TestFoundLines.Contains("teste de som com a banda") && w.TestFoundLines.Contains("som do vídeo") && w.TestFoundLines.Contains("som alto = 2"), w.TestFoundLines);
            Check("1 só o nome tem: nota sem trecho", w.TestList.Contains("Som da sala") && !w.TestFoundLines.Contains("Som da sala:"), w.TestList);
            Check("1 a nota aberta já mostra: 1 de 5", w.TestFindOpen && !w.TestFieldOpen && w.TestFindInfo == "1 de 5", w.TestFindInfo);
            Check("1 pílula na palavra", PillWrong() == "" && Ed().TestHit == "som", PillWrong());
            Check("1 o trecho atual fica marcado", w.TestFoundOn(P("Festa")) == 0, $"{w.TestFoundOn(P("Festa"))}");
            Check("1 nada mudou no texto", Ed().Text == festa && w.TestStatus != Loc.T("notes.editing"));
            Shot("f1_lista");
            await Step(1);
            Check("1 próximo: o negrito", w.TestFindInfo == "2 de 5" && PillWrong() == "" && w.TestFoundOn(P("Festa")) == 1, $"{w.TestFindInfo} {PillWrong()}");
            await Step(1);
            Check("1 palavra metade em negrito", w.TestFindInfo == "3 de 5" && Ed().TestHit == "som" && PillWrong() == "", $"{Ed().TestHit} {PillWrong()}");
            Shot("f1b_metade_negrito");
            await Step(1);
            Check("1 longe: rola até ela", w.TestFindInfo == "4 de 5" && PillWrong() == "", PillWrong());
            Shot("f1c_longe");
            await Step(1); await Step(1);
            Check("1 do último volta ao primeiro", w.TestFindInfo == "1 de 5" && PillWrong() == "", $"{w.TestFindInfo} {PillWrong()}");
            await Step(-1);
            Check("1 anterior: do primeiro ao último", w.TestFindInfo == "5 de 5" && Ed().TestHit == "Som" && PillWrong() == "", $"{w.TestFindInfo} {PillWrong()}");

            // ---- 2. a line picked in the list
            w.TestPickFound(P("Festa"), 3);
            await Task.Delay(700);
            Check("2 clicar em um trecho da nota aberta", w.TestFindInfo == "4 de 5" && w.TestFoundOn(P("Festa")) == 3 && PillWrong() == "", $"{w.TestFindInfo} {PillWrong()}");
            w.TestPickFound(P("Reunião"), 0);
            await Task.Delay(900);
            Check("2 em outra nota: abre nela", w.TestFile?.Title == "Reunião" && w.TestFindInfo == "1 de 1" && PillWrong() == "" && w.TestFoundOn(P("Reunião")) == 0 && w.TestFoundOn(P("Festa")) == -1, $"{w.TestFile?.Title} {w.TestFindInfo} {PillWrong()}");
            w.TestPickFound(P("Festa"), 4);
            await Task.Delay(900);
            Check("2 de volta, no último trecho", w.TestFile?.Title == "Festa" && w.TestFindInfo == "5 de 5" && PillWrong() == "", $"{w.TestFindInfo} {PillWrong()}");
            Shot("f2_ultimo");
            w.OpenFile(P("Som da sala"));
            await Task.Delay(600);
            Check("2 nota que só tem no nome: sem cápsula", !w.TestFindOpen && w.TestList.Contains("Festa"));
            w.TestPickFound(txt, 1);
            await Task.Delay(900);
            Check("2 arquivo .txt", w.TestFile?.Path == txt && w.TestFindInfo == "2 de 2" && PillWrong() == "", $"{w.TestFindInfo} {PillWrong()}");
            Shot("f2b_txt");

            // ---- 3. nothing found, accents, links, cleared
            w.TestSearch("violão");
            await Task.Delay(500);
            Check("3 nada: diz e fecha a cápsula", !w.TestFindOpen && w.TestList == "Nenhuma nota com “violão”" && w.TestSearchInfo == "" && Ed().TestMarks == 0, w.TestList);
            Shot("f3_nada");
            w.TestSearch("cafe");
            await Task.Delay(300);
            Check("3 sem acento acha com acento", w.TestFoundLines == "Café: Um café, dois cafes e um CAFÉ." && w.TestSearchInfo == "1 nota", w.TestFoundLines);
            w.OpenFile(P("Café"));
            await Task.Delay(700);
            Check("3 e na nota também", w.TestFindInfo == "1 de 3" && Ed().TestHit == "café", w.TestFindInfo);
            w.TestSearch("xicara");
            await Task.Delay(300);
            Check("3 só no endereço do link: na lista, sem trecho", w.TestRows == 1 && w.TestFoundLines == "" && !w.TestFindOpen, w.TestFoundLines);
            foreach (string odd in new[] { "  ", "\u0301", "*", "[", "\\", ".*", "a", new string('z', 300), "👍" }) { w.TestSearch(odd); await Task.Delay(60); }
            Check("3 buscas estranhas não quebram", true);
            w.TestSearch("");
            await Task.Delay(500);
            Check("3 limpar: tudo volta", !w.TestFindOpen && w.TestSearchInfo == "" && w.TestFoundLines == "" && Ed().TestMarks == 0 && w.TestRows == 7, $"{w.TestRows} {w.TestList}");
            w.TestSearch("uva");
            await Task.Delay(300);
            Check("3 no máximo cinco trechos por nota", w.TestFoundLines.Split(" | ").Length == 5, w.TestFoundLines);
            w.TestSearch("");

            // ---- 4. Ctrl+F and Ctrl+H in the note
            w.OpenFile(P("Café"));
            await Task.Delay(500);
            Ed().Rich!.CaretPosition = Ed().Rich!.Document.ContentStart; // (it looks from the caret on)
            w.TestKey(Key.F, ModifierKeys.Control);
            w.TestFindText = "cafe";
            await Task.Delay(500);
            Check("4 Ctrl+F: com o campo", w.TestFindOpen && w.TestFieldOpen && !w.TestReplaceOpen && w.TestFindInfo == "1 de 3", w.TestFindInfo);
            Shot("f4_ctrl_f");
            var (selAt, rowAt) = w.TestSelAt;
            Check("4 o destaque da lista está na nota aberta", Math.Abs(selAt - rowAt) < 1, $"{selAt} {rowAt} {((TranslateTransform)w.TestSel.RenderTransform).Y} {w.TestSel.HasAnimatedProperties} v={w.TestSel.VerticalAlignment} m={w.TestSel.Margin}");
            w.TestKey(Key.H, ModifierKeys.Control);
            await Task.Delay(600);
            Check("4 substituir: acento conta (não troca café por engano)", w.TestReplaceOpen && w.TestFindInfo == "1 de 1" && Ed().TestHit == "cafe", $"{w.TestFindInfo} {Ed().TestHit}");
            Shot("f4b_substituir");
            var cap = w.TestCapsule;
            var at = cap.TranslatePoint(new Point(), w.TestRoot);
            Check("4 cápsula inteira dentro da janela", at.X > 250 && at.X + cap.ActualWidth < w.TestRoot.ActualWidth - 5 && at.Y + cap.ActualHeight < w.TestRoot.ActualHeight, $"{at} {cap.RenderSize}");
            w.TestFindText = "café";
            string before = Ed().Text;
            w.TestFind("café", "chá");
            await Task.Delay(200);
            Shot("f4c_trocadas");
            Check("4 substituir todas", Ed().Text.StartsWith("Um chá, dois cafes e um chá.") && w.TestFindInfo == "2 trocadas", $"{w.TestFindInfo} {Ed().Text}");
            await Task.Delay(700);
            Check("4 o aviso continua depois", w.TestFindInfo == "2 trocadas", w.TestFindInfo);
            Ed().Rich!.Undo();
            await Task.Delay(300);
            Check("4 Ctrl+Z desfaz todas de uma vez", Ed().Text == before, Ed().Text);
            w.TestFindText = "";
            Ed().Rich!.CaretPosition = Ed().Rich!.Document.ContentStart;
            w.TestFindText = "um";
            await Task.Delay(300);
            w.TestReplaceOne("um só");
            await Task.Delay(500);
            Check("4 trocar uma: vai para a próxima, não fica na trocada", Ed().Text.StartsWith("um só café, dois cafes e um CAFÉ") && w.TestFindInfo == "2 de 2", $"{w.TestFindInfo} {Ed().Text}");
            Ed().Rich!.Undo();
            w.TestReplaceOne("");
            await Task.Delay(400);
            Check("4 trocar por nada apaga", Ed().Text.Count(c => c == 'é') == 1 || !Ed().Text.Contains(" um "), Ed().Text);
            Ed().Rich!.Undo();
            await Task.Delay(300);
            Check("4 texto como no começo", Ed().Text == before, Ed().Text);
            w.TestKey(Key.F, ModifierKeys.Control);
            w.TestFindText = "dois";
            await Task.Delay(300);
            w.TestKey(Key.Escape);
            await Task.Delay(400);
            Check("4 Esc fecha e deixa a palavra marcada", !w.TestFindOpen && Ed().SelectedText == "dois" && Ed().TestMarks == 0 && Ed().TestHit == "", Ed().SelectedText);
            w.TestKey(Key.F3);
            await Task.Delay(400);
            Check("4 F3 continua a última busca", w.TestFindOpen && w.TestFindInfo == "1 de 1", w.TestFindInfo);
            w.OpenFile(P("Festa"));
            await Task.Delay(700);
            Check("4 outra nota: a busca aberta segue nela", w.TestFindOpen && w.TestFindInfo == Loc.T("notes.notfound"), w.TestFindInfo);
            w.TestKey(Key.Escape);
            await Task.Delay(300);

            // ---- 5. a .txt: replacing and undoing
            w.OpenFile(txt);
            await Task.Delay(600);
            string plain = Ed().Text;
            w.TestFind("som", "áudio");
            await Task.Delay(300);
            Check("5 .txt: substituir todas", Ed().Text == plain.Replace("som", "áudio") && w.TestFindInfo == "2 trocadas", Ed().Text);
            ((System.Windows.Controls.TextBox)Ed().TestBox).Undo();
            await Task.Delay(200);
            Check("5 .txt: desfaz de uma vez", Ed().Text == plain, Ed().Text);
            w.TestKey(Key.Escape);
            await Task.Delay(300);

            // ---- 6. typing while it's open, the list follows
            w.OpenFile(P("Festa"));
            await Task.Delay(500);
            w.TestSearch("som");
            await Task.Delay(500);
            Ed().Rich!.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().ElementAt(2).ContentEnd.InsertTextInRun(" E mais som.");
            await Task.Delay(900);
            Check("6 escrever: conta de novo e a lista acompanha", w.TestFindInfo == "1 de 6" && w.TestFoundLines.Contains("E mais som.") && PillWrong() == "", $"{w.TestFindInfo} {PillWrong()} {w.TestFoundLines}");
            w.Zoom(1.4);
            await Task.Delay(400);
            Check("6 zoom do texto: pílula no lugar", PillWrong() == "", PillWrong());
            w.Zoom(S.NotesZoom);
            w.Width = 560; w.Height = 360;
            await Task.Delay(600);
            await Step(1);
            Check("6 janela pequena", PillWrong() == "", PillWrong());
            w.TestShowFind(true);
            await Task.Delay(700);
            at = cap.TranslatePoint(new Point(), w.TestRoot);
            Check("6 janela pequena: cápsula cabe", at.X >= 250 && at.X + cap.ActualWidth <= w.TestRoot.ActualWidth, $"{at} {cap.RenderSize} de {w.TestRoot.ActualWidth}");
            Shot("f6_pequena");
            w.Width = 900; w.Height = 640;
            w.TestKey(Key.Escape);
            await Task.Delay(400);

            // ---- 7. keys: into the lines and back
            w.TestKey(Key.F, ModifierKeys.Control | ModifierKeys.Shift);
            w.TestKey(Key.Down);
            string first = w.TestKeyAt;
            w.TestKey(Key.Down);
            Check("7 setas entram nos trechos", w.TestKeyAt.Contains("som") && w.TestKeyAt != first, $"{first} → {w.TestKeyAt}");
            w.TestKey(Key.Down);
            w.TestKey(Key.Enter);
            await Task.Delay(800);
            Check("7 Enter abre no trecho e vai para o texto", w.TestFindOpen && PillWrong() == "" && w.TestKeyAt == "texto", $"{w.TestFindInfo} {w.TestKeyAt} {PillWrong()}");
            w.TestKey(Key.Escape);
            Check("7 Esc no texto fecha a cápsula, a lista fica", !w.TestFindOpen && w.TestSearchInfo.Length > 0);
            w.TestSearch("");

            // ---- 9. in a hurry
            w.OpenFile(P("Festa"));
            await Task.Delay(400);
            var rnd = new Random(5);
            string[] words = { "som", "so", "s", "", "uva", "cafe", "nada disso", "linha" };
            string[] notes = { P("Festa"), P("Café"), P("Muitas"), P("Vazia"), txt };
            string now = File.ReadAllText(P("Muitas"));
            for (int i = 0; i < 160; i++)
            {
                switch (rnd.Next(9))
                {
                    case 0: case 1: w.TestSearch(words[rnd.Next(words.Length)]); break;
                    case 2: w.OpenFile(notes[rnd.Next(notes.Length)]); break;
                    case 3: w.TestShowFind(rnd.Next(2) == 0); break;
                    case 4: w.TestStep(rnd.Next(2) == 0 ? 1 : -1); break;
                    case 5: w.TestKey(Key.Escape); break;
                    case 6: w.TestFindText = words[rnd.Next(words.Length)]; break;
                    case 7: w.TestKey(Key.F, ModifierKeys.Control | ModifierKeys.Shift); w.TestKey(Key.Down); break;
                    default: w.TestStep(1); w.TestStep(1); break;
                }
                await Task.Delay(rnd.Next(0, 60));
            }
            w.OpenFile(P("Festa"));
            w.TestSearch("");
            w.TestKey(Key.Escape);
            w.TestSearch("som");
            await Task.Delay(1000);
            Check("9 160 ações às pressas: termina certo", w.TestFindOpen && w.TestFindInfo == "1 de 6" && PillWrong() == "" && w.TestCapsule.Opacity > 0.99, $"{w.TestFindInfo} {PillWrong()} {w.TestCapsule.Opacity}");
            Check("9 nenhuma nota mudou", File.ReadAllText(P("Muitas")) == now);
            Shot("f9_fim");
        }
        catch (Exception ex) { fails++; File.AppendAllText(log, "EXCEÇÃO " + ex + Environment.NewLine); }
        File.AppendAllText(log, fails == 0 ? "TUDO OK" : $"{fails} ERRO(S)");
        w.Close();
    }

    /// <summary>
    /// Many notes (NOTCHY_NOTESMANYTEST = how many): what a letter of the search, a scroll and an opening cost, and a note with thousands of matches.
    /// At low priority, one size at a time; stops at the first thing that takes over a second, so it never holds the computer.
    /// </summary>
    private async Task NotesManyTestAsync(string folder, int many)
    {
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Idle;
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "muitas.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "")
        {
            if (!ok) fails++;
            File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}" + Environment.NewLine);
        }
        _notesDontCommit = NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesTags = new(); S.NotesWindow = ""; S.NotesTypingTold = true;
        await Task.Run(() =>
        {
            for (int i = 0; i < many; i++)
                if (!File.Exists(Path.Combine(dir, $"Nota {i:00000}.md"))) File.WriteAllText(Path.Combine(dir, $"Nota {i:00000}.md"), $"Texto da nota {i}\nmais uma linha com palavras\ne outra com **acentuação** e assunto {i % 97}\n" + string.Concat(Enumerable.Repeat("umas palavras soltas para encher. ", 12)));
            File.WriteAllText(Path.Combine(dir, "Agulha.md"), "aqui está o pássaro raro");
            File.SetLastWriteTime(Path.Combine(dir, "Agulha.md"), DateTime.Now.AddDays(-30)); // (the last of the list)
        });
        long Time(Action a) { var c = Stopwatch.StartNew(); a(); return c.ElapsedMilliseconds; }
        try
        {
            NotesWindow w = null!;
            long open = Time(() => { w = NotesWindow.Open(Path.Combine(dir, "Nota 00001.md")); w.Left = -4000; w.Top = 120; w.Width = 900; w.Height = 640; w.UpdateLayout(); });
            var clock = Stopwatch.StartNew();
            while (NotesStore.Filling && clock.ElapsedMilliseconds < 60000) await Task.Delay(100);
            File.AppendAllText(log, $"{many} notas: abrir {open} ms, textos prontos em {clock.ElapsedMilliseconds} ms" + Environment.NewLine);
            await Task.Delay(700);
            var list = Time(() => NotesStore.List());
            var fold = NotesStore.Fold("assunto 5");
            var all = NotesStore.List();
            int hits = 0;
            long scan = Time(() => hits = all.Count(e => NotesStore.Has(e, fold)));
            File.AppendAllText(log, $"listar {list} ms, procurar em todas {scan} ms ({hits})" + Environment.NewLine);
            foreach (string q in new[] { "a", "as", "assunto", "assunto 5", "ACENTUACAO", "passaro", "nada disso", "" })
            {
                long find = Time(() => w.TestSearch(q)), draw = Time(w.UpdateLayout);
                Check($"\"{q}\"", find + draw < 250, $"{find} + {draw} ms, {w.TestSearchInfo}");
                if (find + draw > 1000) { File.AppendAllText(log, "PAROU: passou de 1 segundo" + Environment.NewLine); return; }
                if (q == "passaro") Check("acha a nota no fim da lista", w.TestSearchInfo == "1 nota" && w.TestFoundLines.Contains("pássaro raro"), w.TestFoundLines);
                if (q == "ACENTUACAO") Check("acha em todas, sem acento", w.TestSearchInfo == Loc.F("notes.found", many.ToString("N0", Loc.Culture)), w.TestSearchInfo);
                await Task.Delay(250);
            }
            int rows = w.TestRows;
            Check("desenha só o que aparece", rows <= 90, $"{rows} linhas");
            w.TestListScroll.ScrollToEnd();
            await Task.Delay(500);
            Check("rolar traz mais", (w.TestRows > rows || w.TestRows == many + 1) && w.TestRows <= rows + 60, $"{w.TestRows} linhas");

            string big = string.Join("\n", Enumerable.Range(1, Math.Min(many, 6000)).Select(i => $"linha {i} de um texto **bem** comprido"));
            File.WriteAllText(Path.Combine(dir, "Grande.md"), big);
            w.OpenFile(Path.Combine(dir, "Grande.md"));
            await Task.Delay(2000);
            w.TestShowFind(false);
            long much = Time(() => w.TestFindText = "bem");
            await Task.Delay(600);
            Check("muitos resultados em uma nota", much < 400, $"{w.TestFindInfo} em {much} ms");
            if (much > 1000) { File.AppendAllText(log, "PAROU: passou de 1 segundo" + Environment.NewLine); return; }
            long back = Time(() => w.TestStep(-1));
            await Task.Delay(700);
            var (pill, word) = w.TestEditor!.TestPill;
            Check("do primeiro ao último", back < 400 && Math.Abs(pill.Y - word.Y) < 1 && word.Top >= 0 && word.Bottom <= w.TestEditor.ActualHeight, $"{back} ms {pill} {word}");
            if (many <= 1500)
            {
                long swap = Time(() => w.TestFind("bem", "muito"));
                Check("trocar todas", w.TestEditor.Text == big.Replace("bem", "muito"), $"{swap} ms {w.TestEditor.Text[..40]}");
            }
        }
        catch (Exception ex) { fails++; File.AppendAllText(log, "EXCEÇÃO " + ex + Environment.NewLine); }
        finally { File.AppendAllText(log, fails == 0 ? "TUDO OK" : $"{fails} ERRO(S)"); }
    }
}
#endif
