#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// The notes' footer and its card (NOTCHY_NOTESFOOTTEST, ~35 s): what shows and when, the card by mouse, click and keys, the spring,
/// saving that fails, small windows, big texts, everything in a hurry. Nothing is saved in the settings.
/// </summary>
public partial class MainWindow
{
    private async Task NotesFootTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "rodape.txt");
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
        string P(string n) => Path.Combine(dir, n);
        File.WriteAllText(P("Festa.md"), "Combinar tudo com o pessoal até sexta.\n- [x] Reservar o salão\n- [ ] Ligar para a empresa de som\n- [ ] Levar o cabo grande");
        File.WriteAllText(P("Ideias.md"), "Um texto sem nenhuma tarefa.");
        File.WriteAllText(P("Pronta.md"), "- [x] Tudo feito");
        File.WriteAllText(P("Feita.md"), "- [x] Reservar o salão\n- [x] Ligar\n- [x] Levar o cabo");
        File.WriteAllText(P("Grande.md"), string.Join("\n", Enumerable.Range(1, 6000).Select(i => $"linha {i} de um texto bem comprido para contar")));
        string txt = Path.Combine(folder, "config.txt");
        File.WriteAllText(txt, "porta = 8765\r\ntentativas = 3");
        await Task.Delay(800);
        var w = NotesWindow.Open(P("Festa.md"));
        w.Left = -4000; w.Top = 120; w.Width = 900; w.Height = 640;
        w.SetScale(1, animate: false);
        w.Zoom(S.NotesZoom);
        await Task.Delay(1200);
        var (pin, card, box, again, glow, sizes) = w.TestFootParts;

        void Shot(FrameworkElement root, string name)
        {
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
        void Mouse_(UIElement e, bool on) => e.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = on ? MouseEnterEvent : MouseLeaveEvent });
        async Task<List<double>> Track(Func<double> at, int ms)
        {
            var seen = new List<double>();
            EventHandler tick = (_, _) => seen.Add(at());
            CompositionTarget.Rendering += tick;
            await Task.Delay(ms);
            CompositionTarget.Rendering -= tick;
            return seen;
        }
        void Key_(Key k) => w.TestKey(k);
        double GlowX() => ((TranslateTransform)glow.RenderTransform).X;
        double SizeX(int n) => sizes[n].TranslatePoint(new Point(), (UIElement)sizes[n].Parent).X;
        void Text(string t) { var r = w.TestEditor!.Rich!; r.CaretPosition = r.Document.ContentEnd; r.CaretPosition.InsertTextInRun(t); }

        // ---- opened: words and to-dos, nothing else
        var open = w.TestFootOpen;
        Check("aberta: só palavras, tarefas e o ponto", open == (false, true, false, false) && w.TestFootWidth.Status < 0.5, $"{open} {w.TestFoot}");
        Check("anel em 1 de 3", Math.Abs(w.TestTaskRing - 1 / 3.0) < 0.01, $"{w.TestTaskRing:0.00}");
        Shot(w.TestRoot, "a0_parado");

        // ---- under the mouse
        Mouse_(pin, true);
        await Task.Delay(60);
        bool soon = w.TestFootUp.Up;
        await Task.Delay(150);
        Shot(w.TestRoot, "a1_subindo");
        await Task.Delay(600);
        Check("mouse em cima: sobe depois de um instante", !soon && w.TestFootUp == (true, false) && card.Opacity > 0.99);
        var area = card.TransformToAncestor(w.TestRoot).TransformBounds(new Rect(card.RenderSize));
        var foot = w.TestFootBar.TransformToAncestor(w.TestRoot).TransformBounds(new Rect(w.TestFootBar.RenderSize));
        Check("cartão logo acima do rodapé, sem cobrir", area.Bottom <= foot.Top + 1 && area.Bottom > foot.Top - 16, $"{area.Bottom:0} de {foot.Top:0}");
        Shot(w.TestRoot, "a2_aberto");
        Shot(card, "a3_cartao");
        Mouse_(pin, false);
        await Task.Delay(80);
        Mouse_(card, true); // (on the way from the words to the card)
        await Task.Delay(400);
        Check("do rodapé para o cartão: continua aberto", w.TestFootUp.Up);
        Mouse_(card, false);
        await Task.Delay(550);
        Check("mouse saiu: desce", !w.TestFootUp.Up && !box.IsVisible);
        Mouse_(pin, true); await Task.Delay(50); Mouse_(pin, false);
        await Task.Delay(500);
        Check("mouse só passou: não abre", !w.TestFootUp.Up && !box.IsVisible);

        // ---- a click keeps it
        KeyButton.Click(pin);
        Mouse_(pin, true); Mouse_(pin, false);
        await Task.Delay(600);
        Check("clique segura aberto", w.TestFootUp == (true, true) && box.IsVisible);

        // ---- the window's size: the spring of the window's buttons
        Mouse_(sizes[0], true);
        await Task.Delay(400);
        double from = GlowX(), to = SizeX(3);
        Mouse_(sizes[3], true);
        var way = await Track(GlowX, 400);
        double past = (way.Max() - to) / (to - from);
        Check("tamanho da janela: mesma mola dos botões", past > 0.03 && past < 0.07 && Math.Abs(GlowX() - to) < 0.1, $"{past:P1}");
        Mouse_((UIElement)sizes[0].Parent, false);
        await Task.Delay(350);
        Check("mouse saiu: o fundo volta para o tamanho em uso", Math.Abs(GlowX() - SizeX(1)) < 0.1);
        foreach (int n in new[] { 4, 0, 2 })
        {
            KeyButton.Click(sizes[n]);
            await Task.Delay(500);
            Check($"janela em {NotesWindow.Scales[n]:P0}: muda, avisa e o cartão fica", w.TestScaleState.label == $"{NotesWindow.Scales[n] * 100:0}%" && Math.Abs(w.TestScaleState.scale - NotesWindow.Scales[n]) < 0.01 && w.TestFootOpen.Scale && w.TestFootUp.Up && Math.Abs(GlowX() - SizeX(n)) < 0.1, $"{w.TestScaleState} {GlowX():0.0} de {SizeX(n):0.0}");
        }
        Shot(w.TestRoot, "b0_janela115");
        w.TestZoom(1.2);
        await Task.Delay(500);
        Check("zoom fora do normal: aparece", w.TestFootOpen.Zoom && w.TestFootWidth.Zoom > 60 && w.TestFoot.EndsWith("120%"), $"{w.TestFootWidth.Zoom:0}");
        Shot(w.TestRoot, "b1_zoom");
        w.TestZoom(1);
        await Task.Delay(2700);
        Check("zoom normal e janela já avisada: os dois somem", !w.TestFootOpen.Zoom && !w.TestFootOpen.Scale && w.TestFootWidth is { Zoom: 0, Scale: 0 }, $"{w.TestFootWidth}");
        w.SetScale(1);
        Key_(Key.Escape);
        await Task.Delay(400);
        Check("Esc fecha o cartão", !w.TestFootUp.Up && !box.IsVisible);

        // ---- writing, saved
        Text(" agora");
        await Task.Delay(300);
        Check("escrevendo: diz Editando", w.TestFootOpen.Status && w.TestStatus == Loc.T("notes.editing"));
        Shot(w.TestRoot, "c0_editando");
        await Task.Delay(900);
        Check("salvou: diz Salvo", w.TestStatus == Loc.T("notes.saved") && w.TestFootOpen.Status);
        Shot(w.TestRoot, "c1_salvo");
        await Task.Delay(2000);
        Check("e volta a ser só o ponto", !w.TestFootOpen.Status && w.TestFootWidth.Status < 0.5, $"{w.TestFootWidth.Status:0}");
        var rich = w.TestEditor!.Rich!;
        var line = (System.Windows.Documents.Paragraph)rich.Document.Blocks.First();
        rich.Selection.Select(line.ContentStart, line.ContentEnd);
        await Task.Delay(250);
        Check("trecho marcado: palavras dele", w.TestFooter.StartsWith("7 de "), w.TestFooter);
        KeyButton.Click(pin);
        await Task.Delay(500);
        Shot(w.TestRoot, "c2_trecho");
        w.TestCloseFoot();
        rich.Selection.Select(line.ContentStart, line.ContentStart);
        await Task.Delay(150);
        Check("desmarcou: a nota inteira", !w.TestFooter.Split(" | ")[0].Contains(" de "), w.TestFooter);

        // ---- the last to-do
        w.OpenFile(P("Feita.md"));
        await Task.Delay(1000);
        Check("tudo feito: anel cheio", Math.Abs(w.TestTaskRing - 1) < 0.01 && w.TestFoot.Contains("3 de 3"), w.TestFoot);
        Shot(w.TestRoot, "c3_tudo_feito");
        w.OpenFile(P("Ideias.md"));
        await Task.Delay(900);
        Check("sem tarefas: somem", !w.TestFootOpen.Tasks, w.TestFoot);
        Shot(w.TestRoot, "c4_sem_tarefas");
        w.OpenFile(P("Pronta.md"));
        await Task.Delay(700);
        Check("nota de uma tarefa pronta", w.TestFootOpen.Tasks && Math.Abs(w.TestTaskRing - 1) < 0.01);

        // ---- doesn't save: says so and tries again by hand
        using (File.Open(P("Pronta.md"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Text(" mais uma");
            await Task.Delay(3000);
            Check("não salvou: avisa e fica", w.TestStatus == Loc.T("notes.notsaved") && w.TestFootOpen.Status && again.IsVisible && w.TestDot is { R: > 240, G: < 120 }, $"{w.TestStatus} {w.TestDot}");
            Shot(w.TestRoot, "d0_nao_salvo");
            KeyButton.Click(again);
            await Task.Delay(200);
            Check("tentou e ainda não dá: continua avisando", w.TestStatus == Loc.T("notes.notsaved") && again.IsVisible);
        }
        KeyButton.Click(again);
        await Task.Delay(400);
        Check("tentar de novo: salva", w.TestStatus == Loc.T("notes.saved") && !again.IsVisible && File.ReadAllText(P("Pronta.md")).Contains("mais uma"), w.TestStatus);

        // ---- a .txt
        w.OpenFile(txt);
        await Task.Delay(700);
        w.TestEditor!.Plain!.SelectedText = "x";
        await Task.Delay(2200);
        Check(".txt mudado: diz que falta salvar e não some", w.TestStatus == Loc.T("notes.unsaved") && w.TestFootOpen.Status && !again.IsVisible, w.TestStatus);
        KeyButton.Click(pin);
        await Task.Delay(500);
        Check(".txt no cartão", w.TestFoot.Contains(Loc.T("notes.foot.plain") + " · UTF-8 · CRLF"), w.TestFoot);
        Shot(w.TestRoot, "d1_txt");
        w.TestCloseFoot();
        w.OpenFile(P("Festa.md"));
        await Task.Delay(600);

        // ---- by keys
        w.TestGo(pin);
        Key_(Key.Enter);
        await Task.Delay(500);
        string at = w.TestKeyAt;
        Check("Enter abre e entra no cartão", w.TestFootUp == (true, true) && at == Loc.T("notes.goto"), at);
        Key_(Key.Down); Key_(Key.Down);
        await Task.Delay(200);
        Check("setas andam", w.TestKeyAt == Loc.T("notes.zoom.more"), w.TestKeyAt);
        Key_(Key.Enter);
        await Task.Delay(300);
        Check("Enter aumenta o texto", w.TestFoot.EndsWith("110%"), w.TestFoot);
        Shot(w.TestRoot, "e0_teclado");
        w.TestZoom(1);
        Key_(Key.Escape);
        await Task.Delay(400);
        Check("Esc fecha e volta para as palavras", !w.TestFootUp.Up && w.TestKeyAt.Contains(Loc.T("notes.foot.words")), w.TestKeyAt);

        // ---- the smallest window, the biggest scale
        w.Width = 560; w.Height = 360;
        w.SetScale(1.5, animate: false);
        await Task.Delay(500);
        KeyButton.Click(pin);
        await Task.Delay(600);
        area = card.TransformToAncestor(w.TestRoot).TransformBounds(new Rect(card.RenderSize));
        Check("janela mínima a 150%: o cartão cabe inteiro", area.Top >= 0 && area.Left >= 0 && area.Right <= w.TestRoot.ActualWidth && area.Bottom <= w.TestRoot.ActualHeight, $"{area}");
        Shot(w.TestRoot, "f0_minima");
        w.TestCloseFoot();
        w.SetScale(1, animate: false);
        w.Width = 900; w.Height = 640;
        await Task.Delay(400);

        // ---- in a hurry
        var rnd = new Random(5);
        string[] all = { "Festa.md", "Ideias.md", "Pronta.md" };
        for (int i = 0; i < 90; i++)
        {
            switch (rnd.Next(8))
            {
                case 0: KeyButton.Click(pin); break;
                case 1: Mouse_(pin, true); break;
                case 2: Mouse_(pin, false); break;
                case 3: w.TestZoom(1 + rnd.Next(4) / 10.0); break;
                case 4: KeyButton.Click(sizes[rnd.Next(5)]); break;
                case 5: w.OpenFile(P(all[rnd.Next(3)])); break;
                case 6: if (w.TestEditor?.Rich != null) Text(" a"); break;
                case 7: Key_(Key.Escape); break;
            }
            await Task.Delay(rnd.Next(0, 70));
        }
        w.TestCloseFoot();
        w.TestZoom(1);
        KeyButton.Click(sizes[1]);
        await Task.Delay(5200);
        Check("90 ações ao acaso: tudo volta ao repouso", !w.TestFootUp.Up && !box.IsVisible && w.TestFootOpen is { Status: false, Zoom: false, Scale: false } && w.TestFootWidth is { Zoom: 0, Scale: 0 }, $"{w.TestFootOpen} {w.TestFootWidth} {w.TestStatus}");
        KeyButton.Click(pin);
        await Task.Delay(600);
        Check("e o cartão ainda abre inteiro", card.Opacity > 0.99 && Math.Abs(((TransformGroup)card.RenderTransform).Value.M11 - 1) < 0.001 && Math.Abs(GlowX() - SizeX(1)) < 0.1);
        w.TestCloseFoot();

        // ---- a big text
        w.OpenFile(P("Grande.md"));
        await Task.Delay(4000);
        Check("texto grande: conta à parte", w.TestFoot.StartsWith("54000 "), w.TestFoot);
        Shot(w.TestRoot, "g0_grande");

        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} ERRO(S)") + Environment.NewLine);
        w.Close();
    }
}
#endif
