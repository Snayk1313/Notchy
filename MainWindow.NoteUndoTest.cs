#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>A deleted note and "Desfazer" (NOTCHY_NOTEUNDOTEST, ~25 s). Window away from the screen; no keys, no settings saved, nothing in the Recycle Bin.</summary>
public partial class MainWindow
{
    private async Task NoteUndoTestAsync(string folder)
    {
        string log = Path.Combine(folder, "desfazer.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}{Environment.NewLine}"); }
        static void Click(UIElement e) => e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
        _notesDontCommit = NotesWindow.DontCommit = NotesWindow.TestQuiet = NotesWindow.TestNoBin = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        string P(string n) => Path.Combine(dir, n + ".md");
        S.NotesPinned = new() { P("Mercado"), P("Roteiro") }; S.NotesRecent = new(); S.NotesTags = new(); S.NotesCard = ""; S.NotesTypingTold = true;
        S.NotesWindow = "-4000,100,1080,700,0";
        foreach (var n in new[] { "Mercado", "Roteiro", "Ideias" }) File.WriteAllText(P(n), "Texto de " + n);
        var when = DateTime.Now.AddDays(-3);
        File.SetLastWriteTime(P("Roteiro"), when);
        NoteTags.Put(P("Roteiro"), NoteTags.Named("Trabalho", 1));
        byte[] was = File.ReadAllBytes(P("Roteiro"));
        NotesWindow? w = null;
        async Task<bool> Undo() { if (w!.TestGone is not { } g || w.TestPart("Desfazer", g) is not { } b) return false; Click(b); await Task.Delay(500); return true; }

        w = NotesWindow.Open(P("Roteiro"));
        await Task.Delay(1500);
        var editor = w.TestEditor;
        Click(w.TestDelete);
        await Task.Delay(500);
        Check("apagar: some da pasta, da lista, das fixadas e da etiqueta", !File.Exists(P("Roteiro")) && !w.TestList.Contains("Roteiro") && S.NotesPinned.Count == 1 && NoteTags.Of(P("Roteiro")) == null, w.TestList);
        Check("aviso com Desfazer", w.TestGone != null);
        Check("folhinha na cor da etiqueta da nota", w.TestLeaf.Color == NoteTags.Colors[1], w.TestLeaf.Color.ToString());
        await ShotAsync(folder, "u_1_apagada", 0, w.TestRoot);
        static void Mouse_(UIElement e, RoutedEvent what) => e.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = what });
        var gone = w.TestGone!;
        var back = w.TestPart("Desfazer", gone)!;
        double high = gone.ActualHeight;
        Mouse_(gone, Mouse.MouseEnterEvent);
        await ShotAsync(folder, "u_1b_olhando", 400, w.TestRoot);
        double left = w.TestRing.Leftover;
        await Task.Delay(6200);
        Check("mouse em cima: o tempo não corre", w.TestGone != null && left is > 0.3 and < 1 && w.TestRing.Leftover == left, left.ToString("0.00"));
        Mouse_(back, Mouse.MouseEnterEvent);
        await ShotAsync(folder, "u_1c_sorrindo", 500, w.TestRoot);
        Check("no botão: acende na cor da etiqueta", ((SolidColorBrush)((System.Windows.Controls.Border)back).Background).Color == NoteTags.Colors[1]);
        // the button's dark words over each tag color, lit (WCAG: 4.5 or more)
        static double Lum(Color c) { static double L(byte v) { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); } return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B); }
        double worst = NoteTags.Colors.Min(c => (Lum(c) + 0.05) / (Lum(Color.FromRgb(0x2A, 0x0B, 0x33)) + 0.05));
        Check("texto escuro legível em todas as cores", worst >= 4.5, worst.ToString("0.0"));
        Check("no botão: sorri, e o aviso não muda de altura", w.TestLeaf.Smiling && gone.ActualHeight == high);
        Mouse_(back, Mouse.MouseLeaveEvent);
        await Task.Delay(400);
        Check("saiu do botão: para de sorrir", !w.TestLeaf.Smiling);
        Mouse_(back, Mouse.MouseEnterEvent);
        Click(back);
        foreach (int at in new[] { 1, 2, 3, 4, 5, 6 }) await ShotAsync(folder, "u_1d_volta" + at, 30, w.TestRoot);
        await Task.Delay(400);
        Check("volta igual: texto e data", File.Exists(P("Roteiro")) && File.ReadAllBytes(P("Roteiro")).AsSpan().SequenceEqual(was) && Math.Abs((File.GetLastWriteTime(P("Roteiro")) - when).TotalSeconds) < 2);
        Check("volta fixada no mesmo lugar e com etiqueta", S.NotesPinned.IndexOf(P("Roteiro")) == 1 && NoteTags.Of(P("Roteiro"))?.Name == "Trabalho");
        Check("volta aberta, com o mesmo editor (Ctrl+Z) e sem aviso", w.OpenPath == P("Roteiro") && w.TestEditor == editor && w.TestGone == null, w.OpenPath ?? "");
        await ShotAsync(folder, "u_2_voltou", 400, w.TestRoot);

        // typed and not saved yet: that comes back too
        w.OpenFile(P("Ideias"));
        await Task.Delay(400);
        w.TestEditor!.Text = "Escrito agora";
        w.TestDirty();
        Click(w.TestDelete);
        File.WriteAllText(P("Ideias"), "outra nota"); // (the name taken meanwhile)
        Check("sem etiqueta: folhinha rosa", w.TestLeaf.Color == Color.FromRgb(0xF0, 0x8C, 0xFF), w.TestLeaf.Color.ToString());
        await Undo();
        Check("o que não tinha salvo volta, sem passar por cima de outra", File.Exists(P("Ideias 2")) && File.ReadAllText(P("Ideias 2")).Contains("Escrito agora") && File.ReadAllText(P("Ideias")) == "outra nota");

        // two in a row: the notice is of the latest
        w.OpenFile(P("Mercado"));
        await Task.Delay(300);
        Click(w.TestDelete);
        w.OpenFile(P("Ideias"));
        await Task.Delay(300);
        Click(w.TestDelete);
        await Undo();
        Check("duas seguidas: volta a última", File.Exists(P("Ideias")) && !File.Exists(P("Mercado")));
        Click(w.TestDelete);
        await Task.Delay(600);
        Mouse_(w.TestGone!, Mouse.MouseEnterEvent);
        await Task.Delay(1000);
        Mouse_(w.TestGone!, Mouse.MouseLeaveEvent);
        await Task.Delay(500);
        Check("mouse saiu: o tempo continua de onde parou", w.TestRing.Leftover is > 0.5 and < 0.95, w.TestRing.Leftover.ToString("0.00"));
        await ShotAsync(folder, "u_3_correndo", 1500, w.TestRoot);
        await Task.Delay(5000);
        Check("aviso some sozinho e a nota continua apagada", w.TestGone == null && !File.Exists(P("Ideias")));
        w.Close();
        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} erro(s)") + Environment.NewLine);
    }
}
#endif
