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
/// Claude's menu in the notes window (NOTCHY_NOTESAIMENUTEST, quick): the background's spring is the window's own buttons' one, the
/// page acts out each action, the arrows, the field, and what can go wrong (in and out in a hurry, closed while opening).
/// </summary>
public partial class MainWindow
{
    private async Task NotesAiMenuTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "menu.txt");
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
        string file = Path.Combine(dir, "Reunião.md");
        File.WriteAllText(file, "Reunião com o pessoal do evento, na sala do segundo andar.\nRafael vai revisar o site até sexta. Bruno vai cuidar das fotos.\nFalta fechar o som.");
        FakeRunner? fake = null;
        NotesWindow.TestRunner = () => fake = new FakeRunner(string.Join("\n", Enumerable.Range(1, 14).Select(i => $"- [ ] Revisar o site, parte {i}")));
        await Task.Delay(800);
        var w = NotesWindow.Open(file);
        w.Left = 200; w.Top = 120; w.Width = 900; w.Height = 640;
        await Task.Delay(1200);
        var ed = w.TestEditor!;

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
        int over = -1;
        void Over(int n) // (as the mouse does: out of one, into the other)
        {
            var rows = w.TestMenuRows!;
            if (over >= 0) Mouse_(rows[over], false);
            over = n;
            if (n >= 0) Mouse_(rows[n], true); else Mouse_((UIElement)rows[0].Parent, false);
        }
        double GlowY() => ((TranslateTransform)w.TestMenuGlow!.RenderTransform).Y;
        double RowY(int n) => w.TestMenuRows![n].TranslatePoint(new Point(), (UIElement)w.TestMenuGlow!.Parent).Y;
        async Task<List<double>> Track(Func<double> at, int ms)
        {
            var seen = new List<double>();
            EventHandler tick = (_, _) => seen.Add(at());
            CompositionTarget.Rendering += tick;
            await Task.Delay(ms);
            CompositionTarget.Rendering -= tick;
            return seen;
        }
        void Open() { over = -1; w.TestCloseClaudeMenu(); w.TestClaudeMenu(); }

        // ---- opening
        Open();
        await Task.Delay(260);
        if (w.TestClaudeMenuPanel is { } early) Shot(early, "a0_abrindo");
        await Task.Delay(700);
        var panel = w.TestClaudeMenuPanel!;
        Check("abre com as 5 ações, na nota inteira", w.TestMenuRows!.Count == 5 && w.TestMenuCap!.Text == Loc.T("notes.ai.idle.all"), w.TestMenuCap!.Text);
        Check("tudo cabe", new FrameworkElement[] { w.TestMenuCap }.Concat(w.TestMenuRows.Select(r => (FrameworkElement)r.Child)).All(e => e.DesiredSize.Height <= e.ActualHeight + e.Margin.Top + e.Margin.Bottom + 0.6 && e.ActualWidth > 20));
        Shot(panel, "a1_parado");

        // ---- each action
        string[] names = { "resumir", "topicos", "tarefas", "melhorar", "traduzir" };
        for (int i = 0; i < 5; i++)
        {
            Over(i);
            await Task.Delay(i == 3 ? 150 : 220);
            Shot(panel, $"b{i}_{names[i]}_no_meio");
            await Task.Delay(800);
            Check($"{names[i]}: o fundo está nela e a folhinha mostra", Math.Abs(GlowY() - RowY(i)) < 0.1 && w.TestMenuGlow!.Opacity > 0.99 && w.TestMenuLeaf!.Now == i, $"fundo {GlowY():0.0}, linha {RowY(i):0.0}, {w.TestMenuCap!.Text}");
            Shot(panel, $"b{i}_{names[i]}");
        }

        // ---- the spring: the same as the window's buttons'
        Over(0);
        await Task.Delay(500);
        double from = GlowY(), to = RowY(3);
        Over(3);
        var way = await Track(GlowY, 450);
        double past = (way.Max() - to) / (to - from);
        // (minimize, maximize and close: a row of three in the same kind of background)
        var three = new StackPanel { Orientation = Orientation.Horizontal, Children = { new Border { Width = 46, Height = 28 }, new Border { Width = 46, Height = 28 }, new Border { Width = 46, Height = 28 } } };
        var caps = NotesMotion.Glide(three, three.Children.OfType<FrameworkElement>(), new Size(36, 28), 9, _ => Colors.White);
        var host = new Canvas { Width = 0, Height = 0, Children = { caps } };
        ((Grid)((Border)panel).Child).Children.Add(host);
        await Task.Delay(150);
        var glow = (TranslateTransform)((Border)caps.Children[0]).RenderTransform;
        Mouse_(three.Children[0], true);
        await Task.Delay(300);
        double x0 = glow.X;
        Mouse_(three.Children[2], true);
        var row = await Track(() => glow.X, 450);
        double capsPast = (row.Max() - glow.X) / (glow.X - x0);
        ((Grid)((Border)panel).Child).Children.Remove(host);
        Check("a mola passa do lugar tanto quanto a dos botões da janela", past > 0.005 && past < 0.1 && Math.Abs(past - capsPast) < 0.006, $"menu {past:P1}, janela {capsPast:P1}");

        // ---- in a hurry
        var rnd = new Random(7);
        for (int i = 0; i < 40; i++) { Over(rnd.Next(5)); await Task.Delay(rnd.Next(0, 45)); }
        Over(1);
        await Task.Delay(400);
        Check("40 trocas rápidas: para na última", Math.Abs(GlowY() - RowY(1)) < 0.1 && w.TestMenuLeaf!.Now == 1, $"{GlowY():0.0} de {RowY(1):0.0}");
        Over(-1);
        await Task.Delay(400);
        Check("mouse saiu: o fundo some e a folhinha volta", w.TestMenuGlow!.Opacity < 0.01 && w.TestMenuLeaf!.Now == -1 && w.TestMenuCap!.Text == Loc.T("notes.ai.idle.all"));
        Shot(panel, "c0_saiu");

        // ---- the arrows: quick, no spring
        NotesMenu.Key(Key.Down, ModifierKeys.None);
        await Task.Delay(300);
        string first = NotesMenu.TestLit;
        NotesMenu.Key(Key.Down, ModifierKeys.None);
        var keys = await Track(GlowY, 250);
        Check("setas: rápido e sem mola", first == Loc.T("notes.ai.summary") && NotesMenu.TestLit == Loc.T("notes.ai.topics") && keys.Max() <= RowY(1) + 0.05 && Math.Abs(GlowY() - RowY(1)) < 0.1, $"{first} → {NotesMenu.TestLit}, máximo {keys.Max():0.0} de {RowY(1):0.0}");
        Shot(panel, "c1_setas");
        Over(3);
        await Task.Delay(400);
        Check("mouse por cima das setas: só uma acesa", NotesMenu.TestLit == "" && w.TestMenuRows.All(r => !r.Lit) && Math.Abs(GlowY() - RowY(3)) < 0.1 && w.TestMenuLeaf!.Now == 3, NotesMenu.TestLit);
        for (int i = 0; i < 25; i++) { NotesMenu.Key(i % 4 == 3 ? Key.Up : Key.Down, ModifierKeys.None); if (i % 3 == 0) await Task.Delay(15); }
        await Task.Delay(300);
        int lit = w.TestMenuRows.FindIndex(r => r.Lit);
        Check("25 setas seguidas: fundo, contorno e folhinha juntos", lit < 0 ? w.TestMenuGlow!.Opacity < 0.01 : Math.Abs(GlowY() - RowY(lit)) < 0.1 && w.TestMenuLeaf!.Now == lit, $"{lit}");
        NotesMenu.Unlight();
        Over(-1);

        // ---- the field
        w.TestMenuBox!.Text = "deixe mais formal";
        await Task.Delay(400);
        Check("escrevendo: a folhinha avisa do Enter", w.TestMenuCap!.Text == Loc.T("notes.ai.c.other") && w.TestMenuLeaf!.Now == -1);
        Shot(panel, "c2_escrevendo");
        w.TestMenuBox.Text = string.Concat(Enumerable.Repeat("um pedido bem comprido ", 30));
        await Task.Delay(200);
        Check("pedido comprido não alarga o menu", Math.Abs(((FrameworkElement)w.TestMenuBox.Parent).ActualWidth - 222) < 3, $"{((FrameworkElement)w.TestMenuBox.Parent).ActualWidth:0}");
        w.TestMenuBox.Text = "   ";
        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w.TestMenuBox)!, 0, Key.Enter) { RoutedEvent = PreviewKeyDownEvent };
        w.TestMenuBox.RaiseEvent(enter);
        Check("Enter sem nada escrito: não faz nada", w.TestClaudeMenuPanel != null && !w.TestClaudeOpen);
        w.TestMenuBox.Text = "deixe mais formal";
        w.TestMenuBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w.TestMenuBox)!, 0, Key.Enter) { RoutedEvent = PreviewKeyDownEvent });
        await Task.Delay(120);
        double a = w.TestStar;
        await Task.Delay(60);
        Check("Enter: o pedido vai, o menu fecha e a estrela gira", w.TestClaudeMenuPanel == null && w.TestClaudeOpen && fake!.Prompt.Contains("deixe mais formal") && w.TestStarSpins && w.TestStar != a, $"{a:0} → {w.TestStar:0}");
        Shot(w.TestRoot, "c3_escrevendo");
        await Task.Delay(3600);
        Check("pronto: a estrela para", !w.TestStarSpins && w.TestStar % 360 == 0, $"{w.TestStar:0}");
        w.TestCloseClaude();
        await Task.Delay(400);

        // ---- a click, on a selection
        var line = (System.Windows.Documents.Paragraph)ed.Rich!.Document.Blocks.ElementAt(1);
        ed.Rich.Selection.Select(line.ContentStart, line.ContentEnd);
        Open();
        await Task.Delay(500);
        Check("com um trecho marcado", w.TestMenuCap!.Text == Loc.T("notes.ai.idle.sel"), w.TestMenuCap.Text);
        Shot(w.TestClaudeMenuPanel!, "d0_trecho");
        Over(2);
        KeyButton.Click(w.TestMenuRows![2]);
        await Task.Delay(100);
        Check("clicar em Virar lista de tarefas: só com o trecho", w.TestClaudeOpen && fake!.Prompt.Contains(Loc.T("notes.ai.p.tasks")) && fake.Prompt.Contains("Rafael") && !fake.Prompt.Contains("Falta fechar"), fake!.Prompt);
        await Task.Delay(900);
        w.TestCloseClaude();
        await Task.Delay(300);

        // ---- opened and closed in a hurry, pointed at while opening
        for (int i = 0; i < 12; i++) { Open(); await Task.Delay(rnd.Next(0, 90)); Over(i % 5); await Task.Delay(rnd.Next(0, 60)); }
        await Task.Delay(500);
        Check("abrir e fechar 12 vezes: inteiro e com o fundo no lugar", w.TestClaudeMenuPanel is { Opacity: > 0.99 } && Math.Abs(GlowY() - RowY(over)) < 0.1, $"{GlowY():0.0} de {RowY(over):0.0}");
        w.TestCloseClaudeMenu();

        // ---- a note in English
        ed.Text = "The meeting is on Friday and we still have to call the sound company about the event.";
        await Task.Delay(1500);
        Open();
        await Task.Delay(300);
        Over(4);
        await Task.Delay(900);
        Check("nota em inglês: traduz para o português", !ed.IsEnglish || ((TextBlock)w.TestMenuRows![4].Child).Text == Loc.T("notes.ai.topt") && w.TestMenuLeaf!.To == "PT", $"inglês {ed.IsEnglish}, {((TextBlock)w.TestMenuRows![4].Child).Text}");
        Shot(w.TestClaudeMenuPanel!, "e0_ingles");
        w.TestCloseClaudeMenu();

        NotesWindow.TestRunner = null;
        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} ERRO(S)") + Environment.NewLine);
        w.Close();
    }
}
#endif
