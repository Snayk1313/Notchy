#if DEBUG
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// The typing sound (NOTCHY_TYPINGTEST, ~25 s): which keys sound, in the text and the titles, that the taps are the ones chosen in the
/// preview page, and how long a key waits for the output. Nothing is heard (volume zero) and no real key is pressed.
/// </summary>
public partial class MainWindow
{
    private async Task TypingTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "digitacao.txt");
        File.WriteAllText(log, "");
        void Note(string s) => File.AppendAllText(log, s + Environment.NewLine);
        int fails = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; Note($"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}"); }
        _notesDontCommit = NotesWindow.DontCommit = true;
        S.SoundsEnabled = S.NotesTyping = true;
        S.NotesTypingVolume = 40;

        foreach (var (key, mods, want) in new (Key, ModifierKeys, TypeKey?)[]
        {
            (Key.A, 0, TypeKey.Letter), (Key.D7, ModifierKeys.Shift, TypeKey.Letter), (Key.NumPad3, 0, TypeKey.Letter), (Key.OemComma, 0, TypeKey.Letter), (Key.AbntC1, 0, TypeKey.Letter),
            (Key.DeadCharProcessed, 0, TypeKey.Letter), (Key.Q, ModifierKeys.Control | ModifierKeys.Alt, TypeKey.Letter), (Key.Space, 0, TypeKey.Space), (Key.Enter, 0, TypeKey.Enter),
            (Key.Back, 0, TypeKey.Back), (Key.Back, ModifierKeys.Control, TypeKey.Back), (Key.Delete, 0, TypeKey.Back),
            (Key.B, ModifierKeys.Control, null), (Key.N, ModifierKeys.Windows | ModifierKeys.Alt, null), (Key.Left, 0, null), (Key.F5, 0, null), (Key.LeftShift, 0, null), (Key.LWin, 0, null), (Key.Escape, 0, null), (Key.System, ModifierKeys.Alt, null),
        })
            Check($"tecla {mods}+{key}", TypingSound.KindOf(key, mods) == want, $"{TypingSound.KindOf(key, mods)}");

        // the same numbers measured in previa-som-ajuste.html (tom −6, toque 0)
        foreach (var (kind, bright, peak) in new[] { (TypeKey.Letter, 1599.0, 0.33), (TypeKey.Space, 1373, 0.27), (TypeKey.Enter, 1305, 0.25), (TypeKey.Back, 1969, 0.38) })
        {
            var b = TypingSound.TestTaps(kind)[1];
            double z = 0, e = 0;
            for (int i = 1; i < b.Length; i++) { z += Math.Pow((b[i] - b[i - 1]) * 48000 / (2 * Math.PI), 2); e += b[i] * b[i]; }
            double got = Math.Sqrt(z / e), top = b.Max(Math.Abs);
            Check($"som igual ao da prévia: {kind}", Math.Abs(got - bright) < 8 && Math.Abs(top - peak) < 0.01, $"brilho {got:0} (prévia {bright}), pico {top:0.00} (prévia {peak})");
        }

        // how long the output takes: the first time, going on, and after it stopped
        var clock = Stopwatch.StartNew();
        double opened = 0;
        TypingSound.TestOpened = () => opened = clock.Elapsed.TotalMilliseconds;
        async Task<double> Drained() { double t = clock.Elapsed.TotalMilliseconds; TypingSound.Play(TypeKey.Letter); while (TypingSound.TestWaiting > 0 && clock.Elapsed.TotalMilliseconds - t < 2000) await Task.Delay(5); return clock.Elapsed.TotalMilliseconds - t; }
        double from = clock.Elapsed.TotalMilliseconds, first = await Drained();
        Check("primeira tecla chega à saída", opened > 0 && first < 2000, $"abriu em {opened - from:0} ms, som entregue em {first:0} ms (o som tem 90)");
        await Task.Delay(300);
        double next = await Drained();
        Check("digitando, sem espera", next < 170, $"{next:0} ms para entregar 90 ms de som");
        for (int i = 0; i < 40; i++) { TypingSound.Play(TypeKey.Letter); await Task.Delay(20); }
        await Task.Delay(200);
        Check("rajada rápida não acumula", TypingSound.TestWaiting == 0);
        await Task.Delay(9000);
        opened = 0; from = clock.Elapsed.TotalMilliseconds;
        double again = await Drained();
        Check("parou sozinha e voltou depois de 8 s", opened > 0 && again < 2000, $"reabriu em {opened - from:0} ms");

        // the boxes: only events raised here, with the window away from the screen
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesWindow = "-4000,100,900,600,0";
        string md = Path.Combine(dir, "Som.md"), txt = Path.Combine(dir, "Som.txt");
        File.WriteAllText(md, "- [ ] caixa\n\ntexto");
        File.WriteAllText(txt, "texto puro");
        var w = NotesWindow.Open(md);
        w.Left = -4000;
        await Task.Delay(1200);
        int heard = 0;
        TypingSound.TestPlayed = (_, _) => heard++;
        int Press(UIElement to, Key k)
        {
            heard = 0;
            if (PresentationSource.FromVisual(to) is { } src) to.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            return heard;
        }
        if (Keyboard.Modifiers != 0) Note("(uma tecla real estava apertada: os próximos podem falhar à toa)");
        var ed = w.TestEditor!;
        Check("texto .md", Press(ed.Rich!, Key.A) == 1 && Press(ed.Rich!, Key.Left) == 0);
        Check("título da janela", Press(w.TestTitle, Key.A) == 1);
        ed.ReadOnly = true;
        Check("só leitura fica quieto", Press(ed.Rich!, Key.A) == 0);
        ed.ReadOnly = false;
        S.NotesTyping = false;
        Check("desligado fica quieto", Press(ed.Rich!, Key.A) == 0);
        S.NotesTyping = true; S.SoundsEnabled = false;
        Check("sem os sons do Notchy, quieto", Press(ed.Rich!, Key.A) == 0);
        S.SoundsEnabled = true;
        NotesWindow.Open(txt);
        await Task.Delay(900);
        Check("texto .txt", w.TestEditor!.Plain is { } plain && Press(plain, Key.A) == 1);
        Check("título da ilha", Press(_noteTitle, Key.A) == 1);
        Check("busca da ilha", Press(_notesSearch, Key.A) == 1);
        w.Close();

        var set = new SettingsWindow { Left = -4000, Top = 100, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
        set.Show();
        set.Left = -4000;
        set.ShowPage("notes");
        await Task.Delay(1500);
        var root = (FrameworkElement)set.Content;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using (var f = File.Create(Path.Combine(folder, "ajustes.png"))) png.Save(f);
        set.Close();
        Note(fails == 0 ? "TUDO OK" : $"{fails} erro(s)");
    }
}
#endif
