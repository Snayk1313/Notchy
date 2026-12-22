#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace Notchy;

/// <summary>
/// The worst for Notchy Notas by keyboard (NOTCHY_NOTEKBHARDTEST, ~60 s): real focus and real key messages, sent only to this window's own thread.
/// It takes the focus, so it only runs in a desktop of Windows nobody sees (NOTCHY_HIDDENDESKTOP=1, set by who starts it there).
/// </summary>
public partial class MainWindow
{
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] s);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] s);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint c, uint t);

    private async Task NoteKeysHardTestAsync(string folder)
    {
        if (Environment.GetEnvironmentVariable("NOTCHY_HIDDENDESKTOP") != "1") return;
        string part = Environment.GetEnvironmentVariable("NOTCHY_NOTEKBHARDTEST")!; // ("1": real keys everywhere; "2": a big folder; "3": keys at random)
        string log = Path.Combine(folder, "pior.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Say(string t) => File.AppendAllText(log, t + Environment.NewLine);
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; Say($"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}"); }
        Application.Current.DispatcherUnhandledException += (_, e) => { fails++; e.Handled = true; Say("EXCEÇÃO " + e.Exception); };
        _notesDontCommit = NotesWindow.DontCommit = NotesWindow.TestNoBin = true;
        NotesWindow.TestQuiet = false;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        string P(string n) => Path.Combine(dir, n + ".md");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesTags = new(); S.NotesCard = ""; S.NotesTypingTold = true; S.NotesSideAway = false;
        S.NotesWindow = "100,60,1080,700,0";
        var names = new[] { "Mercado", "Roteiro", "Ideias", "Viagem", "Receitas", "Estudos" };
        for (int i = 0; i < names.Length; i++) { File.WriteAllText(P(names[i]), "Texto de " + names[i]); File.SetLastWriteTime(P(names[i]), DateTime.Now.AddHours(-i)); }

        var w = NotesWindow.Open(P("Mercado"));
        await Task.Delay(1500);
        w.Activate();
        await Task.Delay(300);

        void Send(Key k, ModifierKeys m)
        {
            var hold = new byte[256];
            GetKeyboardState(hold);
            byte Down(ModifierKeys x) => (byte)(m.HasFlag(x) ? 0x80 : 0);
            hold[0x10] = hold[0xA0] = Down(ModifierKeys.Shift); hold[0x11] = hold[0xA2] = Down(ModifierKeys.Control); hold[0x12] = hold[0xA4] = Down(ModifierKeys.Alt);
            SetKeyboardState(hold);
            int vk = KeyInterop.VirtualKeyFromKey(k);
            long l = 1 | (long)MapVirtualKey((uint)vk, 0) << 16 | (k is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.Delete ? 1L << 24 : 0) | (m == ModifierKeys.Alt ? 1L << 29 : 0);
            var to = GetFocus();
            PostMessage(to, m == ModifierKeys.Alt ? 0x104 : 0x100, (IntPtr)vk, (IntPtr)l);
            PostMessage(to, m == ModifierKeys.Alt ? 0x105 : 0x101, (IntPtr)vk, (IntPtr)(l | 0xC0000000L));
        }
        async Task Do(Key k, ModifierKeys m = ModifierKeys.None, int wait = 60) { Send(k, m); await Task.Delay(wait); }
        async Task Type(string t) { foreach (char c in t) await Do(KeyInterop.KeyFromVirtualKey(char.ToUpper(c)), wait: 25); }
        const ModifierKeys Find = ModifierKeys.Control | ModifierKeys.Shift;
        string Open() => Path.GetFileNameWithoutExtension(w!.OpenPath ?? "");
        bool Fits() => w!.TestKeySpot is { } s && (s.TopLeft - w.TestKeyRing.Shown.TopLeft).Length < 1.5;
        async Task ToGear() { w!.TestKey(Key.F, Find); for (int i = 0; i < 2; i++) await Do(Key.Tab, ModifierKeys.Shift); Part("Configurações"); }
        async Task To(string what) { w!.TestKey(Key.F, Find); for (int i = 0; i < 12 && !w.TestStops.Split(" > ")[0].StartsWith("?"); i++) { if (Part(what)) return; await Do(Key.Tab); if (w.TestKeyAt == "texto") return; } }
        bool Part(string what)
        {
            for (int i = 0; i < 16; i++) { if (w!.TestKeyAt.StartsWith(what)) return true; string was = w.TestKeyAt; if (was is "busca" or "título" or "texto" || !w.TestKey(Key.Right) || w.TestKeyAt == was) return false; }
            return false;
        }

        if (part == "1") {
        // ---- real focus, real keys
        Check("a janela tem o teclado", w.TestHasKeys && w.TestKeyAt == "texto", $"{w.IsActive} {w.TestKeyAt}");
        await Type("abc");
        await Task.Delay(400);
        Check("digitar vai para a nota", w.TestEditor!.Text.Contains("abc", StringComparison.OrdinalIgnoreCase), w.TestEditor.Text);
        await Do(Key.Escape);
        Check("Esc: lista", w.TestKeyAt.StartsWith("Mercado"), w.TestKeyAt);
        string text = w.TestEditor.Text;
        await Type("xyz");
        Check("letras fora do texto não mexem na nota", w.TestEditor.Text == text);
        await Do(Key.Down);
        string next = w.TestKeyAt.Split(',')[0];
        await Do(Key.Enter, wait: 500);
        Check("Enter abre e o teclado está no texto", Open() == next && w.TestKeyAt == "texto" && w.TestHasKeys, $"{Open()} {w.TestKeyAt}");
        await Type("q");
        Check("e já dá para escrever", w.TestEditor!.Text.Contains("q", StringComparison.OrdinalIgnoreCase), w.TestEditor.Text);
        await Do(Key.Down, ModifierKeys.Alt, 400);
        Check("Alt+↓ de verdade", Open() != next && w.TestKeyAt == "texto" && w.TestHasKeys, Open());
        await Do(Key.F, Find, 300);
        await Type("zzzz");
        await Task.Delay(500);
        await Do(Key.Down); await Do(Key.Enter); await Do(Key.Up);
        Check("busca sem resultado: ↓ e Enter não fazem nada", w.TestKeyAt == "busca" && w.TestHasKeys, w.TestKeyAt);
        await Do(Key.Escape, wait: 400);
        Check("Esc na busca: limpa e volta ao texto", w.TestList.Contains("Mercado") && w.TestKeyAt == "texto", w.TestKeyAt);
        await Do(Key.F, Find, 200);
        await Type("roteiro");
        await Task.Delay(500);
        await Do(Key.Enter); await Do(Key.Enter, wait: 500);
        Check("busca, Enter, Enter: abre a achada", Open() == "Roteiro" && w.TestKeyAt == "texto", $"{Open()} {w.TestKeyAt}");
        await Do(Key.F, Find); await Do(Key.Escape, wait: 400);

        // ---- the tag's menu, with a name typed in it
        await To("Etiqueta");
        await Do(Key.Enter, wait: 700);
        Check("menu da etiqueta aberto pelo teclado", NotesMenu.TestOpen != null, w.TestKeyAt);
        await Type("casa");
        await Do(Key.Enter, wait: 700);
        Check("nome digitado e Enter: etiqueta criada", NoteTags.Of(P("Roteiro"))?.Name.ToLower() == "casa" && NotesMenu.TestOpen == null, string.Join(",", NoteTags.All.Select(t => t.Name)));
        Check("menu fechado: o teclado volta para a janela", w.TestHasKeys, Keyboard.FocusedElement?.ToString() ?? "nada");
        await To("Trocar");
        await Do(Key.Enter, wait: 500);
        for (int i = 0; i < 6 && !NotesMenu.TestLit.StartsWith("Editar"); i++) await Do(Key.Down);
        await Do(Key.Enter, wait: 600);
        for (int i = 0; i < 12; i++) await Do(Key.Tab, wait: 25);
        Check("editar etiquetas: Tab dá voltas no menu", NotesMenu.TestOpen != null);
        await Do(Key.Escape, wait: 500);
        Check("Esc fecha e o teclado volta", NotesMenu.TestOpen == null && w.TestHasKeys, w.TestKeyAt);

        // ---- the settings
        await ToGear();
        Check("Shift+Tab chega na barra do título", w.TestKeyAt == "Configurações", w.TestKeyAt);
        await Do(Key.Enter, wait: 700);
        Check("ajustes: abrem e o teclado está lá (ou na engrenagem)", w.TestHasKeys && (w.TestInPanel || w.TestKeyAt == "Configurações"), $"{w.TestInPanel} {w.TestKeyAt}");
        var seen = new List<string>();
        for (int i = 0; i < 40; i++) { await Do(Key.Tab, ModifierKeys.Shift, 15); seen.Add(w.TestInPanel ? "ajustes" : w.TestKeyAt); }
        Check("ajustes: o Tab não fica preso", seen.Distinct().Count() > 1, string.Join(" > ", seen.Take(26)));
        await ShotAsync(folder, "p_1_ajustes", 300, w.TestRoot);
        for (int i = 0; i < 4 && w.TestPanel.IsVisible; i++) await Do(Key.Escape, wait: 400);
        Check("Esc fecha os ajustes", !w.TestPanel.IsVisible && w.TestHasKeys, w.TestKeyAt);

        // ---- deleting
        int count = Directory.GetFiles(dir, "*.md").Length;
        await To("Mover para a Lixeira");
        string deleted = Open();
        await Do(Key.Enter, wait: 30); await Do(Key.Enter, wait: 700);
        Check("Enter duas vezes na lixeira: só uma nota apagada", Directory.GetFiles(dir, "*.md").Length == count - 1, $"{count} → {Directory.GetFiles(dir, "*.md").Length} {w.TestKeyAt}");
        await To("Desfazer");
        await Do(Key.Enter, wait: 1200);
        Check("Desfazer pelo teclado", File.Exists(P(deleted)) && w.TestHasKeys, w.TestKeyAt);

        // ---- what it's on goes away
        await Do(Key.Escape); if (w.TestKeyAt == "texto") await Do(Key.Escape);
        await Do(Key.End);
        string on = w.TestKeyAt.Split(',')[0];
        File.Delete(P(on));
        w.TestKey(Key.F5);
        await Do(Key.Enter, wait: 900);
        Check("nota apagada por fora com o foco nela: Enter não trava", w.TestHasKeys, $"{on} → {Open()} {w.TestKeyAt}");
        await To("Limpar formatação");
        w.Width = 560;
        await Task.Delay(700);
        Check("janela estreita: o botão focado sumiu, o teclado não", w.TestHasKeys, w.TestKeyAt);
        await ShotAsync(folder, "p_2_estreita", 0, w.TestRoot);
        await To("Mais");
        await Do(Key.Enter, wait: 500);
        Check("botão \"mais\" pelo teclado", NotesMenu.TestLit.Length > 0, w.TestKeyAt + " / " + NotesMenu.TestLit);
        w.Close(); // (with the menu open)
        await Task.Delay(700);
        w = NotesWindow.Open(P("Mercado"));
        await Task.Delay(1200);
        w.Activate();
        await Task.Delay(300);
        w.Width = 1080;
        await Do(Key.Escape, wait: 500);
        Check("fechada com um menu aberto: ao reabrir as teclas funcionam", w.TestKeyAt.StartsWith("Mercado") && Fits(), w.TestKeyAt);
        await Do(Key.Escape);

        }
        var clock = new Stopwatch();
        if (part != "1") for (int i = 0; i < (part == "2" ? 1500 : 40); i++) File.WriteAllText(P($"Nota {i:0000} com um nome comprido para ver onde ele é cortado na lista"), $"Linha um da nota {i}\n\n- item\n- outro");
        if (part == "2") {
        // ---- a folder with 1500 notes, and a long one
        File.WriteAllText(P("Enorme"), string.Join("\n\n", Enumerable.Range(0, 1500).Select(i => $"Parágrafo {i} com algumas palavras para dar trabalho ao texto.")));
        w.OpenFile(P("Mercado"));
        await Task.Delay(2500);
        await Do(Key.Escape, wait: 600);
        double worst = 0, sum = 0;
        for (int i = 0; i < 120; i++) { clock.Restart(); w.TestKey(Key.Down); w.TestRoot.UpdateLayout(); double ms = clock.Elapsed.TotalMilliseconds; sum += ms; worst = Math.Max(worst, ms); if (i % 10 == 0) await Task.Delay(1); }
        await Task.Delay(900);
        Check("1500 notas: cada seta em menos de 16 ms (média)", sum / 120 < 16, $"média {sum / 120:0.0} ms, pior {worst:0.0} ms");
        Check("contorno chega certo depois de 120 setas seguidas", Fits(), $"{w.TestKeySpot} / {w.TestKeyRing.Shown}");
        await ShotAsync(folder, "p_3_muitas", 0, w.TestRoot);
        for (int i = 0; i < 40; i++) Send(Key.Down, ModifierKeys.None); // (a key held down: everything at once)
        await Task.Delay(1200);
        Check("tecla segurada: contorno no lugar", Fits() && w.TestHasKeys, w.TestKeyAt);
        await Do(Key.End, wait: 1200);
        Check("End: a última, à vista", Fits(), $"{w.TestKeyAt} {w.TestKeySpot}");
        await Do(Key.Home, wait: 1200);
        Check("Home: a primeira, à vista", Fits(), w.TestKeyAt);
        await Do(Key.Escape);
        clock.Restart();
        for (int i = 0; i < 10; i++) { Send(Key.Down, ModifierKeys.Alt); await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); }
        Say($"     Alt+↓ com 1500 notas: {clock.ElapsedMilliseconds / 10} ms por nota");
        Check("trocar de nota com 1500 na pasta: menos de 250 ms", clock.ElapsedMilliseconds / 10 < 250);
        await Task.Delay(500);
        Check("Alt+↓ dez vezes seguidas: no texto", w.TestKeyAt == "texto" && w.TestHasKeys, Open());

        }
        if (part == "3") {
        // ---- a cat on the keyboard (nothing that opens Windows' dialogs, Claude or the settings, or closes the window)
        w.OpenFile(P("Mercado"));
        await Task.Delay(1500);
        var luck = new Random(7);
        var keys = new[] { Key.Tab, Key.Tab, Key.Up, Key.Down, Key.Down, Key.Left, Key.Right, Key.Escape, Key.Enter, Key.Enter, Key.Space, Key.Home, Key.End, Key.A, Key.Back, Key.Delete };
        var trouble = new List<string>();
        int done = 0;
        for (; done < 1200; done++)
        {
            var k = keys[luck.Next(keys.Length)];
            var m = k == Key.Tab && luck.Next(3) == 0 ? ModifierKeys.Shift : k is Key.Up or Key.Down && luck.Next(5) == 0 ? ModifierKeys.Alt : ModifierKeys.None;
            if (luck.Next(25) == 0) { k = Key.F; m = Find; }
            string at = w.TestHasKeys ? w.TestKeyAt : "menu";
            if (k is Key.Enter or Key.Space && (w.TestInPanel || NotesMenu.TestLit.Length > 0 && NotesMenu.TestLit.StartsWith("Pedir") || new[] { "Abrir", "Imagem", "Minimizar", "Maximizar", "Fechar", "Configurações", "Pedir" }.Any(at.StartsWith))) continue;
            Send(k, m);
            await Task.Delay(done % 40 == 0 ? 450 : 8);
            if (done % 40 != 0) continue;
            if (Keyboard.FocusedElement == null && NotesMenu.TestOpen == null) trouble.Add($"{done}: sem teclado depois de {k} em {at}");
            else if (w.TestHasKeys && w.TestKeyRing.On && !Fits()) trouble.Add($"{done}: contorno fora do lugar em {w.TestKeyAt} {w.TestKeySpot} {w.TestKeyRing.Shown}");
        }
        Check($"{done} teclas ao acaso", trouble.Count == 0, string.Join("; ", trouble.Take(6)));
        await ShotAsync(folder, "p_4_gato", 300, w.TestRoot);
        for (int i = 0; i < 4 && NotesMenu.TestOpen != null; i++) await Do(Key.Escape, wait: 400);
        await Do(Key.F, Find, 300);
        Check("e depois disso tudo ainda responde", w.TestKeyAt == "busca" && w.TestHasKeys, w.TestKeyAt);
        }
        if (part == "4")
        {
            // ---- Tab in the text, and Ctrl+Z after it
            string Doc()
            {
                if (w!.TestEditor!.Rich is not { } rich) return w.TestEditor.Text.Replace("\t", "→").Replace("\n", "⏎");
                return string.Join("⏎", rich.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().Select(p =>
                    $"[{p.TextIndent:0},{p.Margin.Left:0}]" + new System.Windows.Documents.TextRange(p.ContentStart, p.ContentEnd).Text.Replace("\t", "→").Replace(' ', '·')));
            }
            foreach (string ext in new[] { ".md", ".txt" })
                foreach (string how in new[] { "começo", "meio", "linha nova", "linha nova e escreve", "começo três tabs", "fim três tabs", "lista", "tarefa", "numerada", "título começo" })
                {
                    string path = Path.Combine(dir, "Tab " + how + ext);
                    File.WriteAllText(path, (how switch { "lista" => "- um\n- ", "tarefa" => "- [ ] um\n- [ ] ", "numerada" => "1. um\n2. ", "título começo" => "# ", _ => "" }) + "Um texto qualquer");
                    w.OpenFile(path);
                    await Task.Delay(700);
                    await Do(how.Contains("começo") || how == "meio" ? Key.Home : Key.End);
                    if (how == "meio") await Do(Key.Right);
                    if (how.StartsWith("linha nova")) await Do(Key.Enter, wait: 300);
                    await Task.Delay(300);
                    string before = w.TestEditor!.Text;
                    Say($"--- {ext} {how}: {Doc()}");
                    for (int i = 0; i < (how.Contains("três") ? 3 : 1); i++) await Do(Key.Tab, wait: 250);
                    if (how.EndsWith("escreve")) await Type("casa");
                    string tabbed = w.TestEditor!.Text;
                    Say("  Tab:  " + Doc() + "   salvo: " + tabbed.Replace("\t", "→").Replace("\n", "⏎"));
                    for (int i = 0; i < 5; i++) { await Do(Key.Z, ModifierKeys.Control, 200); Say($"  Z{i + 1}:   " + Doc()); if (i == 0) Check($"{ext} {how}: um Ctrl+Z desfaz o Tab, e o Tab estava no arquivo", tabbed.Contains('\t') && (how.EndsWith("escreve") ? w.TestEditor!.Text == tabbed.Replace("casa", "") || ext == ".txt" : w.TestEditor!.Text == before), w.TestEditor.Text.Replace("\t", "→").Replace("\n", "⏎")); }
                }
            // several lines at once, there and back, and kept when the note opens again
            string many = Path.Combine(dir, "Tab varias.md");
            File.WriteAllText(many, "um\ndois\ntres");
            w.OpenFile(many);
            await Task.Delay(700);
            await Do(Key.A, ModifierKeys.Control);
            await Do(Key.Tab, wait: 300);
            Check("três linhas marcadas: Tab em cada uma", w.TestEditor!.Text == "\tum\n\tdois\n\ttres", w.TestEditor.Text.Replace("\t", "→"));
            await Do(Key.Z, ModifierKeys.Control, 300);
            Check("um Ctrl+Z tira das três", w.TestEditor.Text == "um\ndois\ntres", w.TestEditor.Text.Replace("\t", "→"));
            await Do(Key.Y, ModifierKeys.Control, 300);
            Check("Ctrl+Y põe de volta", w.TestEditor.Text == "\tum\n\tdois\n\ttres", w.TestEditor.Text.Replace("\t", "→"));
            await Task.Delay(1500);
            w.OpenFile(P("Mercado"));
            await Task.Delay(500);
            w.OpenFile(many);
            await Task.Delay(700);
            Check("reaberta: os Tabs continuam", w.TestEditor!.Text == "\tum\n\tdois\n\ttres", w.TestEditor.Text.Replace("\t", "→"));
            await ShotAsync(folder, "p_5_tabs", 0, w.TestRoot);
            await Do(Key.A, ModifierKeys.Control);
            await Do(Key.Tab, ModifierKeys.Shift, 300);
            Check("Shift+Tab tira", w.TestEditor.Text == "um\ndois\ntres", w.TestEditor.Text.Replace("\t", "→"));
        }
        if (part == "5")
        {
            // ---- Tab on to-dos and lists, step by step: where each box is, what's in the file
            string Items() => string.Join("  ⏎  ", w!.TestEditor!.Rich!.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().Select(p =>
                $"x{p.Margin.Left:0}/{p.TextIndent:0} " + string.Concat(p.Inlines.Select(i => i is System.Windows.Documents.InlineUIContainer ? "▢" : i is System.Windows.Documents.Run r ? r.Text.Replace("\t", "→").Replace(' ', '·') : "?")))) + "   | " + w.TestEditor.Text.Replace("\t", "→").Replace("\n", "⏎");
            const string Start = "- [x] Porque é azul\n- [ ] Porque é grande", Count = "1. um\n2. dois\n3. tres\n4. quatro", Many = "End Enter Tab Tab Tab Tab Tab a";
            int n = 0;
            foreach (var (start, steps) in new[] { "End Enter Tab", Many, "End Enter Tab a b Enter Tab c", "Home Tab", "Home Left Tab", "End Enter Home Tab a", "End Enter Tab a Enter Back Back Back Back",
                "End Enter Enter Tab Tab Space", "Tab a", "Up Home Tab", "End Enter Tab a Enter b Up Home Back Back Down", "End Enter a Tab b S-Tab c", "End a Enter a", "End Enter Back Back", "Home Back Back",
                "End Enter Enter Subtract Space a", "End Enter Tab Enter a", "Home Back Enter a", "H1 End a H2 Z", "Bullet Tab Check a", "Home Back H1 Enter a", "Up End Enter a Back Back Back", "Home Back Home Back", "End Enter Tab a Enter S-Tab b Enter Tab c" }.Select(s => (Start, s))
                .Concat(new[] { "Tab Down Tab", "Tab a Up Tab Down Down S-Tab", "Home Back", "End Enter a Tab b", "Tab Home Back Home Back" }.Select(s => (Count, s))))
            {
                string path = Path.Combine(dir, $"Caixas {n++}.md");
                File.WriteAllText(path, start);
                w.OpenFile(path);
                await Task.Delay(600);
                await Do(Key.Down); // (the last line)
                // (what's on screen has to be what's in the file: as many lines, each as far in, with its box or without it)
                bool Same()
                {
                    var lines = w!.TestEditor!.Rich!.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().ToList();
                    var file = w.TestEditor.Text.Split('\n');
                    return lines.Count == file.Length && lines.Zip(file).All(z =>
                    {
                        bool item = System.Text.RegularExpressions.Regex.IsMatch(z.Second, @"^\t*(- |\d+\. )"), box = z.First.Inlines.FirstInline is System.Windows.Documents.InlineUIContainer;
                        return (item == box || !box && z.First.Inlines.FirstInline is System.Windows.Documents.Run { Text: "- " }) && z.First.TextIndent == 0 && z.First.Margin.Left == (item ? z.Second.TakeWhile(c => c == '\t').Count() * 20 : 0);
                    });
                }
                var trace = new List<string> { Items() };
                bool same = true;
                async Task Step(string s)
                {
                    if (s is "Z" or "Y") await Do(s == "Z" ? Key.Z : Key.Y, ModifierKeys.Control, 90);
                    else if (Enum.TryParse<LineKind>(s, out var kind)) { w.TestEditor!.SetKind(kind); await Task.Delay(300); }
                    else if (s == "S-Tab") await Do(Key.Tab, ModifierKeys.Shift, 90);
                    else await Do(Enum.Parse<Key>(s.Length == 1 ? s.ToUpper() : s), wait: 90);
                    if (!Same()) { same = false; s += " (tela ≠ arquivo)"; }
                    trace.Add($"  {s,-6}{Items()}");
                }
                foreach (var s in steps.Split(' ')) await Step(s);
                string end = w.TestEditor!.Text;
                int back = 0;
                while (w.TestEditor.Rich!.CanUndo && back < 25) { await Step("Z"); back++; }
                bool undone = w.TestEditor.Text == start;
                for (int k = 0; k < back; k++) await Step("Y");
                bool redone = w.TestEditor.Text == end;
                Check($"{steps}: tela = arquivo, desfaz tudo ({back} Ctrl+Z) e refaz", same && undone && redone && back <= steps.Split(' ').Length, $"{same} {undone} {redone}\n" + string.Join("\n", trace));
                if (steps == Many) Check("Tab não leva para longe", end.Contains("\n\t- [ ] a") && !end.Contains("\t\t"), end);
            }
        }
        Say(fails == 0 ? "TUDO OK" : $"{fails} ERRO(S)");
        w.Close();
    }
}
#endif
