#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// Claude's answer inside the note (NOTCHY_NOTESROOMTEST, quick): the space below the held text, nothing covered, what each
/// button shows, and what can go wrong meanwhile (typing, erasing, a long note, zoom, another note, a .txt).
/// </summary>
public partial class MainWindow
{
    private async Task NotesRoomTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "lugar.txt");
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
        const string Body = "Reunião com o pessoal do evento, na sala do segundo andar.\nRafael vai revisar o site até sexta e mandar o link para todo mundo. Bruno vai cuidar das fotos.\nFalta fechar o som, alguém precisa ligar para a empresa.\nO evento fica para o dia 12.\nLevar o cabo grande.";
        string P(string n) => Path.Combine(dir, n);
        File.WriteAllText(P("Reunião.md"), Body);
        File.WriteAllText(P("Outra.md"), "outra nota");
        File.WriteAllText(P("Plana.txt"), "um\ndois\ntres");
        File.WriteAllText(P("Longa.md"), "# Longa\n" + string.Join("\n", Enumerable.Range(1, 1500).Select(i => i % 5 == 0 ? $"- [ ] Tarefa {i}" : $"Linha {i} da nota longa, com algumas palavras a mais")));
        string answer = "- [ ] Rafael: revisar o site até sexta\n- [ ] Bruno: cuidar das fotos\n- [ ] Ligar para a empresa de som";
        NotesWindow.TestRunner = () => new FakeRunner(answer);
        await Task.Delay(800);
        var w = NotesWindow.Open(P("Reunião.md"));
        w.Left = 200; w.Top = 120; w.Width = 900; w.Height = 640;
        await Task.Delay(1200);
        NoteEditor Ed() => w.TestEditor!;
        Paragraph Line(int i) => (Paragraph)Ed().Rich!.Document.Blocks.ElementAt(i);
        double Y(Paragraph p) => p.ContentStart.GetCharacterRect(LogicalDirection.Forward).Top;
        System.Windows.Media.Imaging.RenderTargetBitmap Shot(string name)
        {
            var root = w.TestRoot;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x18, 0x2C)), null, new Rect(root.RenderSize));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(root.RenderSize));
            }
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(bmp) } };
            using var f = File.Create(Path.Combine(folder, name + ".png"));
            png.Save(f);
            return bmp;
        }
        async Task Until(Func<bool> ok, int ms = 6000) { for (int i = 0; i < ms / 40 && !ok(); i++) await Task.Delay(40); }
        async Task Ready() { await Until(() => w.TestClaudeState == Loc.T("notes.ai.done")); await Until(() => w.TestRoomResting); await Task.Delay(320); await Until(() => w.TestRoomResting); }
        void Undo() => ApplicationCommands.Undo.Execute(null, Ed().Rich);
        // (the card between the held text and the next line, over neither, and all of it in sight)
        string Fit(int last, double zoom = 1)
        {
            var card = w.TestCardBox;
            double above = Line(last).ContentEnd.GetCharacterRect(LogicalDirection.Backward).Bottom * zoom, below = last + 1 < Ed().Rich!.Document.Blocks.Count ? Y(Line(last + 1)) * zoom : double.PositiveInfinity;
            bool fits = card.Top >= above - 0.5 && card.Bottom <= below + 0.5 && card.Top - above < 14 && (double.IsInfinity(below) || below - card.Bottom < 18), seen = card.Bottom <= w.TestRoomHeight + 1 && card.Top >= -1;
            return (fits ? "" : "FORA DO LUGAR ") + (seen ? "" : "FORA DA TELA ") + $"trecho até {above:0}, cartão {card.Top:0}–{card.Bottom:0}, próxima {below:0}, tela {w.TestRoomHeight:0}";
        }
        void Placed(string what, int last, double zoom = 1) { string f = Fit(last, zoom); Check(what, !f.StartsWith("FORA"), f); }

        // ---- two lines of the note
        Ed().Focus();
        int saves = 0;
        Ed().Changed += () => saves++;
        double[] rest = Enumerable.Range(0, 5).Select(i => Y(Line(i))).ToArray();
        Ed().Rich!.Selection.Select(Line(1).ContentStart, Line(2).ContentEnd);
        w.TestClaude("x");
        await Task.Delay(110);
        Shot("r0_abrindo");
        await Ready();
        Placed("abaixo do trecho, sem cobrir nada", 2);
        Check("abrir espaço não muda a nota nem o Ctrl+Z", saves == 0 && Ed().Text == Body && !Ed().Rich!.CanUndo, $"{saves} {Ed().Rich!.CanUndo}");
        Shot("r1_pronto");
        w.TestHint(true);
        await Task.Delay(260);
        Check("Substituir: as linhas do trecho riscadas", Ed().SourceLines().Count >= 2, string.Join(" ", Ed().SourceLines().Select(r => $"{r.Left:0},{r.Top:0},{r.Width:0}")));
        Shot("r2_substituir");
        w.TestHint(false);
        await Task.Delay(300);
        var drawn = Shot("r3_abaixo");
        var px = new byte[4];
        var spot = w.TestSpotPoint;
        drawn.CopyPixels(new Int32Rect((int)spot.X, (int)spot.Y, 1, 1), px, 4, 0);
        Check("Inserir abaixo: o traço laranja aparece", px[2] > 180 && px[1] > 90 && px[0] < 130, $"cor {px[2]},{px[1]},{px[0]}, {w.TestSpot}");
        w.TestHint(null);

        // ---- clicking and typing elsewhere meanwhile: still the held text
        Ed().Rich!.CaretPosition = Line(4).ContentEnd;
        Ed().Rich!.CaretPosition.InsertTextInRun(" E a caixa.");
        Line(0).ContentStart.InsertTextInRun("Ata. ");
        await Task.Delay(300);
        Placed("escrever em outra linha: continua no lugar", 2);
        double under = Y(Line(3));
        w.TestClaudeApply(true);
        await Task.Delay(60);
        Shot("r4_entrando");
        await Task.Delay(900);
        string typed = "Ata. " + Body + " E a caixa.", want = typed.Replace(string.Join("\n", Body.Split('\n')[1..3]), answer);
        Check("Substituir troca só o trecho pedido, com o cursor em outra linha", Ed().Text == want, Ed().Text);
        Check("e o espaço fecha", w.TestRoom == 0 && !w.TestGhosts && Y(Line(4)) < under, $"{w.TestRoom} {under:0} → {Y(Line(4)):0}");
        Shot("r5_substituido");
        Undo();
        await Task.Delay(250);
        Check("um Ctrl+Z traz de volta", Ed().Text == typed, Ed().Text);
        Check("sem sobrar espaço vazio", Math.Abs(Y(Line(3)) - rest[3]) < 1.5, $"{rest[3]:0} e {Y(Line(3)):0}");
        ApplicationCommands.Redo.Execute(null, Ed().Rich);
        await Task.Delay(250);
        Check("Ctrl+Y põe de novo", Ed().Text == want, Ed().Text);
        Undo();
        await Task.Delay(200);

        // ---- the held text erased meanwhile: nothing else goes
        Ed().Rich!.Selection.Select(Line(1).ContentStart, Line(1).ContentEnd);
        w.TestClaude("x");
        await Ready();
        Ed().Rich!.Selection.Text = "";
        await Task.Delay(300);
        string left = Ed().Text;
        w.TestClaudeApply(true);
        await Task.Delay(500);
        Check("trecho apagado antes de Substituir: não leva outro texto", left.Split('\n').Where(l => l.Length > 0).All(l => Ed().Text.Contains(l)) && Ed().Text.Contains(answer), Ed().Text);
        Undo(); Undo();
        await Task.Delay(250);
        Check("e volta", Ed().Text == typed, Ed().Text);

        // ---- a selection that ends at the start of the next line doesn't take it
        Ed().Rich!.Selection.Select(Line(1).ContentStart, Line(2).ContentStart);
        w.TestClaude("x");
        await Ready();
        Placed("Shift+↓: abaixo da linha marcada", 1);
        w.TestClaudeApply(true);
        await Task.Delay(500);
        Check("Shift+↓: a linha seguinte fica", Ed().Text.Contains("Falta fechar o som") && !Ed().Text.Contains("mandar o link"), Ed().Text);
        Undo();
        await Task.Delay(200);

        // ---- some words, what was typed in the menu, a longer answer, discard
        string words = "revisar o site";
        var run = (Run)Line(1).Inlines.FirstInline;
        int at = run.Text.IndexOf(words);
        Ed().Rich!.Selection.Select(run.ContentStart.GetPositionAtOffset(at)!, run.ContentStart.GetPositionAtOffset(at + words.Length)!);
        string old = answer;
        answer = "ver o site";
        w.TestClaude("mais curto");
        await Ready();
        w.TestHint(true);
        await Task.Delay(250);
        Check("palavras: só elas riscadas", Ed().SourceLines() is [var one] && one.Width < 160 && one.Left > 40, string.Join(" ", Ed().SourceLines().Select(r => $"{r.Left:0}+{r.Width:0}")));
        Shot("r7_palavras");
        w.TestClaudeApply(true);
        await Task.Delay(400);
        Check("palavras: só elas trocadas", Ed().Text == typed.Replace(words, "ver o site"), Ed().Text);
        Undo();
        await Task.Delay(200);
        answer = string.Join("\n", Enumerable.Range(1, 40).Select(i => $"Linha {i}"));
        Ed().Rich!.Selection.Select(Line(1).ContentStart, Line(1).ContentEnd);
        w.TestClaude("x");
        await Ready();
        Placed("resposta de 40 linhas: botões à vista", 1);
        Shot("r8_resposta_longa");
        w.TestCloseClaude();
        await Task.Delay(700);
        Check("Descartar: tudo volta ao lugar", w.TestRoom == 0 && !w.TestClaudeOpen && Ed().Text == typed && Math.Abs(Y(Line(3)) - Y(Line(2)) - (rest[3] - rest[2])) < 1.5, $"{w.TestRoom}");
        answer = old;

        // ---- zoom, and the window made small
        w.TestZoom(1.5);
        await Task.Delay(300);
        Ed().Rich!.Selection.Select(Line(1).ContentStart, Line(1).ContentEnd);
        w.TestClaude("x");
        await Ready();
        Placed("zoom de 150%", 1, 1.5);
        Shot("r9_zoom");
        w.Width = 620; w.Height = 460;
        await Task.Delay(700);
        string small = Fit(1, 1.5);
        Check("janela menor com o cartão aberto", !small.StartsWith("FORA"), small);
        Shot("r9b_menor");
        w.TestZoom(1);
        w.Width = 900; w.Height = 640;
        await Task.Delay(500);
        Placed("zoom de volta a 100% com o cartão aberto", 1);

        // ---- another note while it writes, and back
        w.TestClaude("x");
        await Task.Delay(120);
        w.OpenFile(P("Outra.md"));
        await Task.Delay(500);
        Check("trocar de nota: o cartão some", !w.TestClaudeOpen && w.TestRoom == 0 && Ed().Text == "outra nota");
        w.OpenFile(P("Reunião.md"));
        await Task.Delay(500);
        Check("e a nota volta sem espaço vazio", Math.Abs(Y(Line(3)) - Y(Line(2)) - (rest[3] - rest[2])) < 1.5, $"{Y(Line(3)) - Y(Line(2)):0}");

        // ---- asked again and again, stopped halfway
        for (int i = 0; i < 12; i++)
        {
            Ed().Rich!.Selection.Select(Line(i % 4).ContentStart, Line(i % 4).ContentEnd);
            if (i % 3 == 2) w.TestCloseClaude(); else w.TestClaude("x");
            await Task.Delay(i * 23 % 140);
        }
        Ed().Rich!.Selection.Select(Line(3).ContentStart, Line(3).ContentEnd);
        w.TestClaude("x");
        await Ready();
        Placed("pedir e parar 12 vezes: no lugar certo", 3);
        w.TestCloseClaude();
        await Task.Delay(500);

        // ---- the whole of a long note: goes to its end, fast
        w.OpenFile(P("Longa.md"));
        await Task.Delay(1500);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long last = 0, worst = 0;
        int frames = 0;
        EventHandler tick = (_, _) => { long now = clock.ElapsedMilliseconds; if (now - last > worst) worst = now - last; last = now; frames++; };
        CompositionTarget.Rendering += tick;
        w.TestClaude("x");
        await Ready();
        CompositionTarget.Rendering -= tick;
        Placed("nota de 1500 linhas: no fim, à vista", 1500);
        Check("nota de 1500 linhas: sem travar", worst < 400, $"maior espera {worst} ms, {frames} quadros em {clock.ElapsedMilliseconds} ms");
        Shot("ra_nota_longa");
        w.TestCloseClaude();
        await Task.Delay(600);
        // (and a piece of its middle)
        Ed().Rich!.Selection.Select(Line(700).ContentStart, Line(701).ContentEnd);
        w.TestClaude("x");
        await Ready();
        Placed("trecho no meio da nota longa: vai até ele", 701);
        Ed().ScrollTop += 60;
        await Task.Delay(200);
        string moved = Fit(701);
        Check("rolar a nota leva o cartão junto", !moved.StartsWith("FORA DO LUGAR"), moved);
        w.TestClaudeApply(true);
        await Task.Delay(700);
        Check("substituído no meio", Ed().Text.Contains("Linha 699 da nota longa, com algumas palavras a mais\n" + answer + "\nLinha 702"), "");
        Shot("rb_meio");

        // ---- a .txt: above the text, which goes down
        w.OpenFile(P("Plana.txt"));
        await Task.Delay(700);
        Ed().Plain!.Select(3, 4);
        w.TestClaude("x");
        await Ready();
        double top = Ed().Plain!.TranslatePoint(new Point(), Ed()).Y;
        Check(".txt: a nota desce, nada coberto", top >= w.TestCardBox.Bottom, $"cartão até {w.TestCardBox.Bottom:0}, texto em {top:0}");
        Shot("rc_txt");
        Ed().Plain!.Select(0, 0);
        w.TestClaudeApply(true);
        await Task.Delay(600);
        Check(".txt: troca só o trecho, com o cursor em outro lugar", Ed().Text == "um\n" + answer + "\ntres" && Ed().Padding.Top == 0, Ed().Text);

        NotesWindow.TestRunner = null;
        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} ERRO(S)") + Environment.NewLine);
        w.Close();
    }
}
#endif
