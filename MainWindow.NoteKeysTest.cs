#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>Notchy Notas by keyboard (NOTCHY_NOTEKBTEST, ~20 s). Window away from the screen; the keys go straight to the window's handler (none is pressed), no settings saved.</summary>
public partial class MainWindow
{
    private async Task NoteKeysTestAsync(string folder)
    {
        string log = Path.Combine(folder, "teclado.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}{Environment.NewLine}"); }
        _notesDontCommit = NotesWindow.DontCommit = NotesWindow.TestQuiet = NotesWindow.TestNoBin = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        string P(string n) => Path.Combine(dir, n + ".md");
        S.NotesPinned = new() { P("Mercado") }; S.NotesRecent = new(); S.NotesTags = new(); S.NotesCard = ""; S.NotesTypingTold = true; S.NotesSideAway = false;
        S.NotesWindow = "-4000,100,1080,700,0";
        var names = new[] { "Mercado", "Roteiro", "Ideias", "Viagem" };
        for (int i = 0; i < names.Length; i++)
        {
            File.WriteAllText(P(names[i]), "Texto de " + names[i]);
            File.SetLastWriteTime(P(names[i]), DateTime.Now.AddHours(-i));
        }
        NoteTags.Put(P("Roteiro"), NoteTags.Named("Trabalho", 1));

        var w = NotesWindow.Open(P("Mercado"));
        await Task.Delay(1500);
        async Task Do(Key k, ModifierKeys m = ModifierKeys.None, int wait = 60) { w.TestKey(k, m); await Task.Delay(wait); }
        string Open() => Path.GetFileNameWithoutExtension(w.OpenPath ?? "");
        bool Fits() => w.TestKeySpot is { } s && (s.TopLeft - w.TestKeyRing.Shown.TopLeft).Length < 1 && Math.Abs(s.Width - w.TestKeyRing.Shown.Width) < 1;

        File.AppendAllText(log, "paradas: " + w.TestStops + Environment.NewLine);
        Check("começa no texto, sem contorno", w.TestKeyAt == "texto" && !w.TestKeyRing.On, w.TestKeyAt);
        Check("Tab no texto é do editor", !w.TestKey(Key.Tab) && !w.TestKey(Key.Down) && !w.TestKey(Key.Enter));

        await Do(Key.Escape, wait: 700);
        Check("Esc: vai para a nota aberta na lista", w.TestKeyAt.StartsWith("Mercado"), w.TestKeyAt);
        Check("contorno em volta dela, rosa", w.TestKeyRing.On && Fits() && w.TestKeyRing.Ink == NotesWindow.TestAccent, $"{w.TestKeyRing.Shown} {w.TestKeySpot} {w.TestKeyRing.Ink}");
        Check("olhos do ícone olham para ela", w.TestLook.Y > 0.5 && w.TestLook.Length < 1.6, w.TestLook.ToString());
        await ShotAsync(folder, "k_1_lista", 0, w.TestRoot);

        await Do(Key.Down, wait: 0);
        for (int i = 0; i < 4; i++) await ShotAsync(folder, $"k_2_gota{i}", 45, w.TestRoot);
        Check("↓: o título do grupo", w.TestKeyAt.Contains("Trabalho"), w.TestKeyAt);
        await Do(Key.Down, wait: 700);
        Check("↓: a nota da etiqueta, contorno na cor dela", w.TestKeyAt.StartsWith("Roteiro") && Color.AreClose(w.TestKeyRing.Ink, NoteTags.Colors[1]) && Fits(), $"{w.TestKeyAt} {w.TestKeyRing.Ink}");
        await ShotAsync(folder, "k_3_etiqueta", 0, w.TestRoot);
        await Do(Key.Up);
        await Do(Key.Enter, wait: 700);
        Check("Enter no grupo: recolhe e continua nele", !w.TestList.Contains("Roteiro") && w.TestKeyAt.Contains("Trabalho") && Fits(), w.TestKeyAt);
        await Do(Key.Enter, wait: 700);
        Check("Enter de novo: abre", w.TestList.Contains("Roteiro") && w.TestKeyAt.Contains("Trabalho"), w.TestKeyAt);
        await Do(Key.Down);
        await Do(Key.Enter, wait: 700);
        Check("Enter na nota: abre e vai para o texto", Open() == "Roteiro" && w.TestKeyAt == "texto" && !w.TestKeyRing.On, $"{Open()} {w.TestKeyAt}");
        Check("olhos do ícone voltam ao meio", w.TestLook.Length < 0.05, w.TestLook.ToString());

        await Do(Key.Down, ModifierKeys.Alt, 500);
        string second = Open();
        Check("Alt+↓: a nota de baixo, ainda no texto", second != "Roteiro" && w.TestKeyAt == "texto", second);
        await Do(Key.Up, ModifierKeys.Alt, 500);
        Check("Alt+↑: volta", Open() == "Roteiro", Open());

        await Do(Key.F, ModifierKeys.Control | ModifierKeys.Shift, 700);
        Check("Ctrl+Shift+F: busca, com contorno", w.TestKeyAt == "busca" && w.TestKeyRing.On && Fits(), w.TestKeyAt);
        await ShotAsync(folder, "k_4_busca", 0, w.TestRoot);
        await Do(Key.Tab, ModifierKeys.Shift);
        Check("Shift+Tab: Nova nota", w.TestKeyAt.StartsWith("Nova nota"), w.TestKeyAt);
        await Do(Key.Tab);
        await Do(Key.Down);
        Check("↓ na busca: primeira da lista", w.TestKeyAt.StartsWith("Mercado"), w.TestKeyAt);
        await Do(Key.Up);
        Check("↑ na primeira: volta à busca", w.TestKeyAt == "busca", w.TestKeyAt);
        await Do(Key.Tab);
        Check("Tab: a nota aberta", w.TestKeyAt.StartsWith("Roteiro"), w.TestKeyAt);
        await Do(Key.Tab, wait: 700);
        Check("Tab: ferramentas", w.TestKeyAt == "Negrito" && Fits(), w.TestKeyAt);
        await ShotAsync(folder, "k_5_negrito", 0, w.TestRoot);
        string last = w.TestKeyAt;
        await Do(Key.Right);
        Check("→: a próxima", w.TestKeyAt == "Itálico", w.TestKeyAt);
        await Do(Key.Left);
        await Do(Key.Left);
        Check("← na primeira: dá a volta", w.TestKeyAt == "Apagar" || w.TestKeyAt.Contains("xclu") || w.TestKeyAt.Contains("ixeira"), w.TestKeyAt);
        for (int i = 0; i < 20 && !w.TestKeyAt.Contains("Claude"); i++) await Do(Key.Left);
        await Task.Delay(700);
        Check("botão do Claude: contorno laranja", w.TestKeyRing.Ink.R > 0xD0 && w.TestKeyRing.Ink.B < 0x90, $"{w.TestKeyAt} {w.TestKeyRing.Ink}");
        await ShotAsync(folder, "k_6_claude", 0, w.TestRoot);
        await Do(Key.Enter, wait: 500);
        string first = NotesMenu.TestLit;
        Check("Enter: abre o menu com o 1º aceso", first.Length > 0, first);
        await Do(Key.Down, wait: 250);
        Check("↓ no menu: o 2º", NotesMenu.TestLit.Length > 0 && NotesMenu.TestLit != first, NotesMenu.TestLit);
        if (NotesMenu.TestOpen is { } menu) await ShotAsync(folder, "k_7_menu", 0, menu);
        await Do(Key.Up);
        await Do(Key.Up);
        Check("↑ no 1º: o último", NotesMenu.TestLit != first && NotesMenu.TestLit.Length > 0, NotesMenu.TestLit);
        await Do(Key.Escape, wait: 300);
        Check("Esc: fecha só o menu", NotesMenu.TestOpen == null && w.TestKeyAt.Contains("Claude"), w.TestKeyAt);

        w.TestMouse();
        await Task.Delay(250);
        Check("clique do mouse: o contorno sai", !w.TestKeyRing.On && w.TestKeyRing.Opacity < 0.05);
        await Do(Key.Tab);
        await Do(Key.Tab, ModifierKeys.Shift);
        Check("de volta às ferramentas: a última usada", w.TestKeyAt.Contains("Claude"), w.TestKeyAt);
        await Do(Key.Escape);
        Check("Esc: volta ao texto", w.TestKeyAt == "texto", w.TestKeyAt);

        // the title menu, chosen by keys
        await Do(Key.Escape);
        await Do(Key.Tab);
        for (int i = 0; i < 20 && !w.TestKeyAt.StartsWith("Título"); i++) await Do(Key.Right);
        await Do(Key.Enter, wait: 500);
        Check("menu dos títulos", NotesMenu.TestLit.Length > 0, w.TestKeyAt + " / " + NotesMenu.TestLit);
        await Do(Key.Enter, wait: 400);
        Check("Enter no item: vira título e volta ao texto", w.TestEditor!.Text.StartsWith("# ") && NotesMenu.TestOpen == null, w.TestEditor.Text);
        w.TestKey(Key.Escape);

        // every stop of a full round, and everything with a name
        await Do(Key.F, ModifierKeys.Control | ModifierKeys.Shift);
        var round = new System.Collections.Generic.List<string>();
        for (int i = 0; i < 12 && w.TestKeyAt != "texto"; i++) { round.Add(w.TestKeyAt); await Do(Key.Tab); }
        Check("Tab dá a volta até o texto", w.TestKeyAt == "texto" && round.Count is > 3 and < 12, string.Join(" > ", round));
        Check("todos os botões têm nome", !w.TestStops.Contains(",,") && !w.TestStops.Contains("> ,") && !w.TestStops.Contains(", >") && !w.TestStops.Contains(">  >"), w.TestStops);

        // the list put away comes out for the keyboard
        await Do(Key.OemBackslash, ModifierKeys.Control); // (Ctrl+\)
        if (!S.NotesSideAway) await Do(Key.OemPipe, ModifierKeys.Control);
        if (!S.NotesSideAway) await Do(Key.Oem5, ModifierKeys.Control);
        await Task.Delay(500);
        await Do(Key.Escape, wait: 700);
        Check("lista recolhida: aparece com Esc", S.NotesSideAway && w.TestKeyRing.On && Fits(), $"{S.NotesSideAway} {w.TestKeyAt} {w.TestKeyRing.Shown}");
        await ShotAsync(folder, "k_8_recolhida", 0, w.TestRoot);
        await Do(Key.Escape, wait: 600);
        await ShotAsync(folder, "k_9_escondida", 0, w.TestRoot);
        Check("e some ao voltar ao texto", w.TestKeyAt == "texto" && !w.TestKeyRing.On);

        // undo by keys
        w.TestDelete.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
        await Task.Delay(600);
        await Do(Key.F, ModifierKeys.Control | ModifierKeys.Shift);
        for (int i = 0; i < 8 && w.TestKeyAt != "Desfazer"; i++) await Do(Key.Tab);
        await Task.Delay(500);
        await ShotAsync(folder, "k_10_desfazer", 0, w.TestRoot);
        Check("Tab chega no Desfazer", w.TestKeyAt == "Desfazer", w.TestKeyAt);
        Check("contorno na cor da nota apagada", w.TestKeyRing.Ink == NoteTags.Colors[1], w.TestKeyRing.Ink.ToString());
        await Do(Key.Enter, wait: 1200);
        Check("Enter: a nota volta e o teclado vai ao texto", File.Exists(P("Roteiro")) && w.TestKeyAt == "texto", w.TestKeyAt);

        File.AppendAllText(log, fails == 0 ? "TUDO OK" : $"{fails} ERRO(S)");
        w.Close();
    }
}
#endif
