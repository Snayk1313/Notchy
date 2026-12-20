#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The notes window's small animations (NOTCHY_NOTESMOTIONTEST, ~1 min): each one once, with frames, then the worst of it: clicked many
/// times in a row, interrupted halfway, the window closed in the middle. Off the screen; no keys, no mouse, no settings saved.
/// </summary>
public partial class MainWindow
{
    private async Task NotesMotionTestAsync(string folder)
    {
        string log = Path.Combine(folder, "animacoes.txt");
        File.WriteAllText(log, "");
        int fails = 0, crashes = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}{Environment.NewLine}"); }
        DispatcherUnhandledExceptionEventHandler crash = (_, e) => { crashes++; e.Handled = true; File.AppendAllText(log, "EXCEÇÃO " + e.Exception + Environment.NewLine); };
        Application.Current.DispatcherUnhandledException += crash;
        _notesDontCommit = NotesWindow.DontCommit = NotesWindow.TestQuiet = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesTags = new(); S.NotesCard = ""; S.NotesTypingTold = true;
        S.NotesWindow = "-4000,100,1080,700,0";
        string P(string n) => Path.Combine(dir, n + ".md");
        for (int i = 0; i < 12; i++)
        {
            File.WriteAllText(P("Nota " + i), "Comprar pão e café, pão de novo");
            File.SetLastWriteTime(P("Nota " + i), DateTime.Now.AddMinutes(-i));
        }
        for (int i = 0; i < 4; i++) NoteTags.Put(P("Nota " + i), NoteTags.Named("Trabalho", 4));
        for (int i = 4; i < 6; i++) NoteTags.Put(P("Nota " + i), NoteTags.Named("Casa", 1));
        try
        {
            var w = NotesWindow.Open(P("Nota 5"));
            await Task.Delay(1500);
            await w.MotionTestAsync(dir, Check, (name, wait) => ShotAsync(folder, name, wait, w.TestRoot));

            // closed in the middle of everything
            for (int i = 0; i < 4; i++)
            {
                w = NotesWindow.Open(P("Nota 5"));
                await Task.Delay(400);
                w.MotionMess();
                await Task.Delay(i * 60);
                w.Close();
                await Task.Delay(250);
            }
            await Task.Delay(800);
            Check("fechar a janela no meio das animações", crashes == 0);
        }
        catch (Exception ex) { fails++; File.AppendAllText(log, "ERRO parou: " + ex + Environment.NewLine); }
        Application.Current.DispatcherUnhandledException -= crash;
        Check("nenhuma exceção", crashes == 0, crashes.ToString());
        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} erro(s)") + Environment.NewLine);
    }
}

public partial class NotesWindow
{
    private static void MClick(UIElement e) => e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
    private static void MHover(UIElement e, bool on) => e.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = on ? MouseEnterEvent : MouseLeaveEvent });
    private static bool Still(FrameworkElement e) => e.Opacity > 0.99 && Near(e.RenderTransform.Value.M11, 1) && Near(e.RenderTransform.Value.OffsetX, 0) && Near(e.RenderTransform.Value.OffsetY, 0);
    private static bool Looks(Color a, Color b) => (a.A, a.R, a.G, a.B) == (b.A, b.R, b.G, b.B); // (an animated colour carries fractions)
    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.6;
    private static int Menus => PresentationSource.CurrentSources.OfType<PresentationSource>().Count(s => s.RootVisual?.GetType().Name == "PopupRoot");

    /// <summary>The list at rest: nothing leaving, every row in place and whole, the highlight on the open note.</summary>
    private string ListWrong()
    {
        if (_ghosts.Children.Count > 0) return $"{_ghosts.Children.Count} saindo ainda";
        if (_list.Children.OfType<FrameworkElement>().FirstOrDefault(r => !Still(r)) is { } bad) return $"fora do lugar: {bad.Tag} opacidade {bad.Opacity:0.00} {bad.RenderTransform.Value}";
        var open = _list.Children.OfType<Border>().FirstOrDefault(r => Same(r.Tag as string ?? "", _file?.Path ?? "?"));
        if (open == null) return _sel.IsVisible ? "destaque sem nota" : "";
        double y = ((TranslateTransform)_sel.RenderTransform).Y, at = open.TranslatePoint(new Point(), _list).Y;
        return _sel.IsVisible && Near(y, at) && _sel.Opacity > 0.99 ? "" : $"destaque em {y:0}, nota em {at:0}, opacidade {_sel.Opacity:0.00}";
    }

    internal async Task MotionTestAsync(string dir, Action<string, bool, string> check, Func<string, int, Task> shot)
    {
        void Check(string what, bool ok, string got = "") => check(what, ok, got);
        string P(string n) => Path.Combine(dir, n + ".md");
        var rnd = new Random(7);
        int baseMenus = Menus;
        double worst = 0; TimeSpan last = default;
        EventHandler frame = (_, e) => { var t = ((System.Windows.Media.RenderingEventArgs)e).RenderingTime; if (last != default) worst = Math.Max(worst, (t - last).TotalMilliseconds); last = t; };
        async Task Smooth(string what, Func<Task> act)
        {
            worst = 0; last = default;
            CompositionTarget.Rendering += frame;
            await act();
            CompositionTarget.Rendering -= frame;
            check($"     {what}: maior espera entre quadros", true, $"{worst:0} ms");
        }

        // ---- 1. closing and opening a group
        var work = NoteTags.All[0];
        var home = NoteTags.All[1];
        FoldTag(work);
        await shot("m1a_fechando", 70);
        Check("1 fechar: as notas saem uma a uma", _ghosts.Children.Count is > 0 and <= 4, $"{_ghosts.Children.Count} saindo");
        await shot("m1b_fechando", 60);
        await Task.Delay(500);
        Check("1 fechado", ListWrong() == "" && !TestList.Contains("Nota 1,"), ListWrong());
        FoldTag(work);
        await shot("m1c_abrindo", 90);
        await Task.Delay(500);
        Check("1 aberto de novo", ListWrong() == "" && TestList.StartsWith("#Trabalho, Nota 0"), ListWrong());
        await Smooth("1 clicar 21 vezes", async () => { for (int i = 0; i < 21; i++) { FoldTag(work); await Task.Delay(rnd.Next(0, 90)); } });
        await Task.Delay(600);
        Check("1 clicar 21 vezes seguidas: fecha e fica certo", work.Folded && ListWrong() == "" && !TestList.Contains("Nota 1,"), ListWrong());
        for (int i = 0; i < 9; i++) { FoldTag(work); FoldTag(home); await Task.Delay(20); }
        await Task.Delay(600);
        Check("1 dois grupos ao mesmo tempo", !work.Folded && home.Folded && ListWrong() == "", ListWrong() + " " + TestList);
        Check("1 nota aberta em grupo fechado: sem destaque solto", !_sel.IsVisible);
        OpenFile(P("Nota 1")); FoldTag(home); OpenFile(P("Nota 4")); FoldTag(work); await Task.Delay(30); OpenFile(P("Nota 5"));
        await Task.Delay(600);
        Check("1 trocando de nota no meio", ListWrong() == "", ListWrong());
        FoldTag(work); TogglePin(); await Task.Delay(40); TogglePin();
        await Task.Delay(900);
        Check("1 fixando no meio", ListWrong() == "", ListWrong());
        _search.Text = "Nota"; FoldTag(work); _search.Text = "";
        await Task.Delay(500);
        Check("1 buscando: clicar no grupo não muda nada", !work.Folded && ListWrong() == "", ListWrong());

        // ---- 2. deleting
        void Gone(string n) { File.Delete(P(n)); DeleteNote(); } // (the file goes first: nothing of the test in the Recycle Bin)
        OpenFile(P("Nota 2"));
        await Task.Delay(500);
        Gone("Nota 2");
        await shot("m2a_apagando", 110);
        Check("2 apagada sai de lado, com o fundo dela", _ghosts.Children.Count == 1 && ((Border)_ghosts.Children[0]).Background == _sel.Background);
        await shot("m2b_apagando", 110);
        await Task.Delay(600);
        Check("2 apagada", ListWrong() == "" && !TestList.Contains("Nota 2,"), ListWrong());
        foreach (string n in new[] { "Nota 6", "Nota 7", "Nota 8", "Nota 9" }) { OpenFile(P(n)); Gone(n); await Task.Delay(35); }
        await Task.Delay(700);
        Check("2 quatro apagadas em seguida", ListWrong() == "" && TestList.Split(", ").Count(x => x.StartsWith("Nota")) == 7, ListWrong() + " " + TestList);
        OpenFile(P("Nota 10")); FoldTag(home); Gone("Nota 10"); FoldTag(home);
        await Task.Delay(700);
        Check("2 apagar enquanto um grupo fecha", ListWrong() == "", ListWrong());

        // ---- 3. the menus
        OpenFile(P("Nota 5"));
        await Task.Delay(400);
        var openers = new (string Name, Action Open, Func<Popup?> Pop)[]
        {
            ("etiquetas", () => ShowTags(_tagBtn), () => _tagPop), ("Claude", ShowClaudeMenu, () => _claudeMenu), ("tamanho", ShowScales, () => _scalePop),
            ("botão direito", () => _editor!.TestMenuOpen(), () => _editor!.TestMenuPopup),
        };
        foreach (var (name, open, pop) in openers)
        {
            _popClosed = default;
            open();
            await Task.Delay(350);
            var p = pop()!;
            var panel = (FrameworkElement)p.Child;
            bool was = p.IsOpen;
            p.IsOpen = false;
            bool at = JustClosed() || name == "botão direito";
            await Task.Delay(70);
            double part = ((TransformGroup)panel.RenderTransform).Children[0].Value.M11;
            int going = Menus;
            await Task.Delay(400);
            Check($"3 {name}: volta pelo caminho e some", was && at && going == baseMenus + 1 && part < 0.999 && Menus == baseMenus, $"tamanho {part:0.000}, menus {going} → {Menus}");
            for (int i = 0; i < 12; i++) { _popClosed = default; open(); await Task.Delay(rnd.Next(0, 60)); if (pop() is { } q) q.IsOpen = false; if (i % 3 == 0) await Task.Delay(30); }
            await Task.Delay(600);
            Check($"3 {name}: 12 vezes rápido não deixa menu preso", Menus == baseMenus, $"{Menus - baseMenus} presos");
            _popClosed = default;
            open();
            await Task.Delay(400);
            Check($"3 {name}: depois disso ainda abre inteiro", pop()!.IsOpen && Still((FrameworkElement)pop()!.Child));
            pop()!.IsOpen = false;
            open();
            if (name != "botão direito") Check($"3 {name}: o clique que fechou não abre de novo", !pop()!.IsOpen);
            else pop()!.IsOpen = false;
            await Task.Delay(350);
        }
        _popClosed = default;
        ShowKinds(_headBtn!, ("H1", "notes.h1", LineKind.H1), ("H2", "notes.h2", LineKind.H2));
        await Task.Delay(40);
        _popClosed = default;
        ShowClaudeMenu(); // (one opened while another is still coming in)
        await Task.Delay(300);
        _claudeMenu!.IsOpen = false;
        await Task.Delay(500);
        Check("3 um menu por cima do outro", Menus <= baseMenus + 1, $"{Menus - baseMenus}");
        foreach (var s in PresentationSource.CurrentSources.OfType<PresentationSource>().Where(s => s.RootVisual?.GetType().Name == "PopupRoot").ToList())
            if (LogicalTreeHelper.GetParent(s.RootVisual) is Popup left) left.IsOpen = false;
        await Task.Delay(400);

        // ---- tags deleted in the menu, twice on the same bin, all at once
        NoteTags.Named("Estudo", 3); NoteTags.Named("Viagem", 6);
        _popClosed = default;
        ShowTags(_tagBtn);
        await Task.Delay(250);
        MClick(TestPart("Editar etiquetas")!);
        await Task.Delay(400);
        var bins = new List<FrameworkElement>();
        void Bins(DependencyObject d) { foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) { if (c is UIElement && c.GetValue(TipProperty) as string == Loc.T("notes.tag.delete")) bins.Add((FrameworkElement)c); Bins(c); } }
        Bins(TestTagCol);
        MClick(bins[3]); MClick(bins[3]); MClick(bins[3]);
        await shot("m2c_etiqueta", 0);
        Check("2 três cliques na mesma lixeira apagam só ela", NoteTags.All.Count == 3 && NoteTags.All[2].Name == "Estudo");
        await Task.Delay(120);
        MClick(bins[2]); MClick(bins[0]); MClick(bins[1]);
        Check("2 todas as etiquetas em seguida", NoteTags.All.Count == 0);
        await Task.Delay(900);
        Check("2 sem nenhuma, volta o de criar, inteiro", TestPart("Criar e usar") != null && TestTagCol.Children.OfType<FrameworkElement>().All(e => Near(e.RenderTransform.Value.OffsetX, 0)) && ListWrong() == "", ListWrong());
        TestCloseTags();
        await Task.Delay(300);
        for (int i = 0; i < 3; i++) NoteTags.Put(P("Nota " + (i == 2 ? 3 : i)), NoteTags.Named("Trabalho", 4));
        RenderList();

        // ---- 4. Claude's card
        string answer = "# Resumo\n" + string.Join("\n", Enumerable.Range(1, 8).Select(i => $"- [ ] Passo {i} do plano"));
        TestRunner = () => new FakeRunner(answer);
        double Natural() { var c = _card!; return ((StackPanel)c.Child).Children.Cast<UIElement>().Sum(x => x.DesiredSize.Height) + c.Padding.Top + c.Padding.Bottom + 2; }
        bool CardStill() => _card!.IsVisible && Near(_card.ActualHeight, Natural()) && _cardActs!.Children.OfType<FrameworkElement>().All(Still) && _cardOut!.Children.OfType<FrameworkElement>().All(Still) && _cardState!.Opacity > 0.99;
        OpenClaudeAsk();
        await Task.Delay(500);
        Check("4 pergunta inteira", CardStill() && _cardAsk!.IsVisible, $"{_card!.ActualHeight:0} de {Natural():0}");
        double h0 = _card!.ActualHeight;
        AskClaude("resuma");
        await shot("m4a_escrevendo", 120);
        await Task.Delay(300);
        await shot("m4b_crescendo", 0);
        double h1 = _card.ActualHeight;
        await Task.Delay(2500);
        await shot("m4c_pronto", 0);
        Check("4 resposta inteira, com todos os botões", CardStill() && _cardActs!.Children.Count == 4 && _cardOut!.Children.Count == 9 && _card.ActualHeight > h1 && h1 != h0, $"{h0:0} → {h1:0} → {_card.ActualHeight:0} de {Natural():0}");
        for (int i = 0; i < 10; i++) { if (i % 3 == 0) OpenClaudeAsk(); else if (i % 3 == 1) AskClaude("de novo"); else CloseClaude(); await Task.Delay(rnd.Next(0, 130)); }
        AskClaude("por fim");
        await Task.Delay(3000);
        Check("4 pedir, parar e pedir 10 vezes: termina certo", CardStill() && _cardActs!.Children.Count == 4 && _cardOut!.Children.Count == 9, $"{_card.ActualHeight:0} de {Natural():0}, linhas {_cardOut!.Children.Count}");
        answer = string.Join("\n", Enumerable.Range(1, 70).Select(i => $"Linha {i}"));
        AskClaude("longa");
        await Smooth("4 resposta de 70 linhas", () => Task.Delay(5500));
        Check("4 resposta de 70 linhas: para no limite e rola", CardStill() && _card.ActualHeight < 400, $"{_card.ActualHeight:0}");
        CloseClaude();
        await Task.Delay(400);
        Check("4 descartada: some", !_card.IsVisible);
        AskClaude("outra"); CloseClaude(); AskClaude("e outra");
        await Task.Delay(60);
        OpenFile(P("Nota 11"));
        await Task.Delay(500);
        Check("4 trocar de nota no meio: some", !_card.IsVisible);
        TestRunner = null;

        // ---- 5. the footer
        OpenFile(P("Nota 5"));
        await Task.Delay(400);
        double Dot() => _dot.TranslatePoint(new Point(), _root).X;
        double x0 = Dot();
        _dirty = true; UpdateStatus();
        await Task.Delay(70);
        double half = _statusOld.Opacity, x1 = Dot();
        await Task.Delay(400);
        Check("5 Salvo → Editando: esmaece sem mexer a bolinha", half is > 0.05 and < 0.95 && Near(x0, x1) && Near(x0, Dot()) && _status.Opacity > 0.99 && _statusOld.Opacity < 0.01, $"meio {half:0.00}, bolinha {x0:0.0}/{x1:0.0}/{Dot():0.0}");
        for (int i = 0; i < 40; i++) { _dirty = i % 2 == 0; UpdateStatus(); await Task.Delay(rnd.Next(0, 40)); }
        _dirty = false; UpdateStatus();
        await Task.Delay(500);
        Check("5 trocando 40 vezes: termina em Salvo, verde", _status.Text == Loc.T("notes.saved") && _status.Opacity > 0.99 && _statusOld.Opacity < 0.01 && ((SolidColorBrush)_dot.Background).Color is var dot && Looks(dot, Green), $"{_status.Text} {_status.Opacity:0.00} {_statusOld.Opacity:0.00} {((SolidColorBrush)_dot.Background).Color}");

        // ---- 6. pin
        Color Back() => ((SolidColorBrush)_pinBtn.Background).Color;
        bool PinStill(bool on) => _pinBtn.Effect == null && _pinText.Opacity > 0.99 && _pinText.Text == Loc.T(on ? "notes.pinned" : "notes.pin") && Near(_pinText.ActualWidth, _pinText.DesiredSize.Width - 6) && (on ? Looks(Back(), ((SolidColorBrush)Pill).Color) : Back().A == 0) && Near(((Panel)_pinBtn.Child).Children[0].RenderTransform.Value.M11, 1);
        double pw = _pinText.ActualWidth;
        TogglePin();
        await shot("m6_fixando", 110);
        Check("6 fixar brilha", _pinBtn.Effect != null && _pinText.ActualWidth > pw, $"{pw:0.0} → {_pinText.ActualWidth:0.0}");
        await Task.Delay(1000);
        Check("6 fixada", PinStill(true) && TestToolsFit, $"{Back()} largura {_pinText.ActualWidth:0.0} de {_pinText.DesiredSize.Width - 6:0.0}");
        for (int i = 0; i < 21; i++) { TogglePin(); await Task.Delay(rnd.Next(0, 70)); }
        await Task.Delay(1000);
        Check("6 clicar 21 vezes: termina solta e apagada", PinStill(false) && ListWrong() == "" && _sel.Effect == null, $"{Back()} {ListWrong()}");
        TogglePin();
        await Task.Delay(120);
        OpenFile(P("Nota 1")); // (not pinned)
        await Task.Delay(1000);
        Check("6 trocar para uma não fixada no meio do brilho: apaga", PinStill(false), $"{Back()}");
        OpenFile(P("Nota 5"));
        TogglePin();
        await Task.Delay(900);

        // ---- 7. find and replace
        bool Parts() => _replacePart.Children.OfType<FrameworkElement>().All(e => Still(e) && e.ActualHeight > 10);
        ShowFind(false);
        await Task.Delay(400);
        double f0 = _findBar.ActualHeight;
        ShowFind(true);
        await shot("m7a_substituir", 110);
        await shot("m7b_substituir", 70);
        await Task.Delay(500);
        double f1 = _findBar.ActualHeight;
        Check("7 substituir: a barra desce e as partes aparecem", Parts() && f1 > f0 + 25, $"{f0:0} → {f1:0}");
        await shot("m7c_aberto", 0);
        ShowFind(false);
        await Task.Delay(400);
        Check("7 só buscar: a linha some", !_replacePart.IsVisible && Near(_findBar.ActualHeight, f0), $"{_findBar.ActualHeight:0}");
        for (int i = 0; i < 30; i++) { switch (rnd.Next(3)) { case 0: ShowFind(true); break; case 1: ShowFind(false); break; default: CloseFind(); break; } await Task.Delay(rnd.Next(0, 80)); }
        ShowFind(true);
        await Task.Delay(700);
        Check("7 abrir, trocar e fechar 30 vezes: termina inteiro", Parts() && Near(_findBar.ActualHeight, f1) && _findBar.Opacity > 0.99 && _replacePart.Opacity > 0.99, $"{_findBar.ActualHeight:0} de {f1:0}");
        CloseFind(); ShowFind(true);
        await Task.Delay(600);
        Check("7 fechar e abrir no mesmo instante", Parts() && Near(_findBar.ActualHeight, f1), $"{_findBar.ActualHeight:0}");
        CloseFind();
        await Task.Delay(400);
        Check("7 fechado", !_findBar.IsVisible);

        // ---- 8. the background that follows the mouse
        async Task Follow(string name, Panel row, double maxW)
        {
            var glow = (Border)((Grid)row.Parent).Children[0];
            var t = (TranslateTransform)glow.RenderTransform;
            var bs = row.Children.OfType<FrameworkElement>().ToList();
            double X(FrameworkElement b) => b.TranslatePoint(new Point(), row).X + (b.ActualWidth - Math.Min(maxW, b.ActualWidth)) / 2;
            MHover(bs[0], true);
            await Task.Delay(30);
            Check($"8 {name}: aparece no lugar", Near(t.X, X(bs[0])));
            await Task.Delay(200);
            MHover(bs[^1], true);
            await Task.Delay(70);
            double mid = t.X;
            await Task.Delay(400);
            Check($"8 {name}: desliza até o outro", mid > X(bs[0]) + 1 && mid < X(bs[^1]) + 20 && Near(t.X, X(bs[^1])) && glow.Opacity > 0.99 && Near(glow.ActualWidth, Math.Min(maxW, bs[^1].ActualWidth)), $"{X(bs[0]):0} → {mid:0} → {t.X:0}");
            for (int i = 0; i < 40; i++) { if (i % 9 == 8) row.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = MouseLeaveEvent }); else MHover(bs[rnd.Next(bs.Count)], true); await Task.Delay(rnd.Next(0, 35)); }
            MHover(bs[1], true);
            await Task.Delay(500);
            Check($"8 {name}: passando rápido 40 vezes, para no certo", Near(t.X, X(bs[1])) && glow.Opacity > 0.99, $"{t.X:0} de {X(bs[1]):0}");
            MHover(row, false);
            await Task.Delay(350);
            Check($"8 {name}: sai o mouse, apaga", glow.Opacity < 0.01);
        }
        // the tool bar: the buttons that show, left to right
        OpenFile(P("Nota 5"));
        await Task.Delay(400);
        var tglow = (Border)((Grid)_tools.Child).Children[0];
        var tools = _format.Children.OfType<Border>().Where(b => !IsLine(b)).Concat(new[] { _claudeBtn!, _toolRow.Children.OfType<Border>().ElementAt(2), _pinBtn, _deleteBtn }).ToList();
        double Tx(FrameworkElement b) => b.TranslatePoint(new Point(), (Grid)_tools.Child).X;
        bool On(FrameworkElement b) => tglow.Opacity > 0.99 && Near(((TranslateTransform)tglow.RenderTransform).X, Tx(b)) && Near(tglow.ActualWidth, b.ActualWidth) && Near(((TranslateTransform)tglow.RenderTransform).Y, b.TranslatePoint(new Point(), (Grid)_tools.Child).Y);
        MHover(tools[0], true);
        await Task.Delay(200);
        MHover(tools[3], true);
        await shot("m8c_texto", 80);
        await Task.Delay(400);
        Check("8 barra de texto: vai de um ao outro", On(tools[3]));
        foreach (var b in tools) { MHover(b, true); await Task.Delay(380); Check($"8 barra de texto: {b.GetValue(TipProperty)}", On(b), $"{((TranslateTransform)tglow.RenderTransform).X:0.0} de {Tx(b):0.0}, largura {tglow.ActualWidth:0.0} de {b.ActualWidth:0.0}"); }
        for (int i = 0; i < 60; i++) { if (i % 9 == 8) MHover(_toolRow, false); else MHover(tools[rnd.Next(tools.Count)], true); await Task.Delay(rnd.Next(0, 35)); }
        MHover(tools[1], true);
        await Task.Delay(500);
        Check("8 barra de texto: passando rápido 60 vezes, para no certo", On(tools[1]));
        bool pinnedWas = IsPinned(_file!.Path);
        MHover(_pinBtn, true);
        await Task.Delay(350);
        if (!pinnedWas) { TogglePin(); await Task.Delay(1000); }
        Check("8 fixada com o mouse em cima: os dois fundos se somam", On(_pinBtn) && Back().A > 0 && ((SolidColorBrush)tglow.Background).Color.A > 0, $"{tglow.ActualWidth:0.0} de {_pinBtn.ActualWidth:0.0}");
        await shot("m8d_fixada_mouse", 0);
        MHover(_toolRow, false);
        await shot("m8e_fixada_sem", 400);
        MHover(_pinBtn, true);
        for (int i = 0; i < 11; i++) { TogglePin(); await Task.Delay(rnd.Next(0, 70)); }
        await Task.Delay(700);
        Check("8 fixar e soltar 11 vezes com o mouse em cima: o fundo acompanha", On(_pinBtn), $"{tglow.ActualWidth:0.0} de {_pinBtn.ActualWidth:0.0}");
        if (IsPinned(_file!.Path) != pinnedWas) TogglePin();
        MHover(_toolRow, false);
        await Task.Delay(1000);
        Check("8 barra de texto: sai o mouse, apaga", tglow.Opacity < 0.01);
        MHover(_caps.Children[1], true);
        await Task.Delay(200);
        MHover(_caps.Children[3], true);
        await shot("m8a_no_caminho", 70);
        await shot("m8b_fechar", 400);
        MHover(_caps, false);
        await Task.Delay(300);
        await Follow("minimizar/maximizar/fechar", _caps, 36);
        _popClosed = default;
        ShowScales();
        await Task.Delay(350);
        await Follow("tamanho da letra", (Panel)((Grid)((Border)_scalePop!.Child).Child).Children[1], double.PositiveInfinity);
        _scalePop.IsOpen = false;
        await Task.Delay(300);

        // ---- everything at once, at random
        TestRunner = () => new FakeRunner(answer);
        await Smooth("tudo ao mesmo tempo", async () =>
        {
            for (int i = 0; i < 150; i++)
            {
                int act = rnd.Next(11);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                switch (act)
                {
                    case 0: if (NoteTags.All.Count > 0) FoldTag(NoteTags.All[0]); break;
                    case 1: TogglePin(); break;
                    case 2: ShowFind(rnd.Next(2) == 0); break;
                    case 3: CloseFind(); break;
                    case 4: if (_tagPop != null) _tagPop.IsOpen = false; /* (as the click outside does) */ _popClosed = default; ShowTags(_tagBtn); break;
                    case 5: if (_tagPop != null) _tagPop.IsOpen = false; break;
                    case 6: AskClaude("x"); break;
                    case 7: CloseClaude(); break;
                    case 8: OpenFile(P("Nota " + new[] { 0, 1, 3, 4, 5, 11 }[rnd.Next(6)])); break;
                    case 9: MHover(_caps.Children[rnd.Next(4)], true); MHover(tools[rnd.Next(tools.Count)], true); break;
                    default: SetSideAway(!_sideAway); break;
                }
                double did = clock.Elapsed.TotalMilliseconds;
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                if (clock.ElapsedMilliseconds > 60) check($"     demorou: ação {act}", true, $"{did:0} ms, com o desenho {clock.ElapsedMilliseconds} ms");
                await Task.Delay(rnd.Next(0, 45));
            }
        });
        TestRunner = null;
        if (_sideAway) SetSideAway(false);
        if (_tagPop != null) _tagPop.IsOpen = false;
        CloseClaude(); CloseFind(); MHover(_caps, false); MHover(_toolRow, false);
        if (NoteTags.All.Count > 0 && NoteTags.All[0].Folded) FoldTag(NoteTags.All[0]);
        await Task.Delay(1500);
        Check("150 ações misturadas: tudo volta ao lugar", ListWrong() == "" && !_findBar.IsVisible && !_card.IsVisible && Menus == baseMenus && PinStill(IsPinned(_file!.Path)), $"{ListWrong()} menus {Menus - baseMenus}, fixar {Back()}");
        await shot("m9_no_fim", 0);
    }

    internal void MotionMess()
    {
        if (NoteTags.All.Count > 0) FoldTag(NoteTags.All[0]);
        TogglePin();
        ShowFind(true);
        TestRunner = () => new FakeRunner("uma\nduas\ntrês");
        AskClaude("x");
        _popClosed = default;
        ShowTags(_tagBtn);
        MHover(_caps.Children[3], true);
    }
}
#endif
