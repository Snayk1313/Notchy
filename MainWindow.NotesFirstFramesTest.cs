#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// The notes window's first frames (NOTCHY_NOTESFRAMESTEST, ~10 s): opened over black and white stripes in a corner of the
/// screen, never activated, the screen printed over and over. The stripes sharp inside the window = it was see-through.
/// </summary>
public partial class MainWindow
{
    private async Task NotesFirstFramesTestAsync(string folder)
    {
        string log = Path.Combine(folder, "abrir.txt");
        File.WriteAllText(log, "");
        void Log(string t) => File.AppendAllText(log, t + Environment.NewLine);
        _notesDontCommit = NotesWindow.DontCommit = NotesWindow.TestQuiet = NotesWindow.TestOnTop = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        string md = Path.Combine(dir, "Plano.md");
        File.WriteAllText(md, "# Plano da semana\n\n- [x] Comprar café\n- [ ] Revisar o **relatório**\n");
        S.NotesPinned = new(); S.NotesRecent = new();
        var area = SystemParameters.WorkArea;
        double left = area.Right - 780, top = area.Bottom - 480;
        S.NotesWindow = FormattableString.Invariant($"{left:0},{top:0},760,460,0");
        var stripes = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Topmost = true,
            Left = left - 10, Top = top - 10, Width = 780, Height = 480,
            Background = new DrawingBrush(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 8, 8))))
            {
                TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 16, 8), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 16, 8), ViewboxUnits = BrushMappingMode.Absolute,
            },
        };
        stripes.Show();
        await Task.Delay(2500);
        double dpi = VisualTreeHelper.GetDpi(stripes).DpiScaleX;
        var from = stripes.PointToScreen(new Point(10, 10));
        int fails = 0;
        for (int round = 1; round <= 3; round++)
        {
            var shots = new List<(double ms, System.Drawing.Bitmap bmp)>();
            var clock = Stopwatch.StartNew();
            var watch = Task.Run(() =>
            {
                while (clock.ElapsedMilliseconds < 1300)
                {
                    DwmFlushT();
                    var bmp = new System.Drawing.Bitmap((int)(760 * dpi), (int)(460 * dpi));
                    double ms = clock.Elapsed.TotalMilliseconds;
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen((int)from.X, (int)from.Y, 0, 0, bmp.Size);
                    shots.Add((ms, bmp));
                }
            });
            await Task.Delay(100);
            double at = clock.Elapsed.TotalMilliseconds;
            var w = NotesWindow.Open(md);
            double back = clock.Elapsed.TotalMilliseconds;
            await watch;
            // the contrast along a line of the empty part of the page: stripes 255, glass a few
            int Contrast(System.Drawing.Bitmap b, double y)
            {
                var v = Enumerable.Range(0, 64).Select(i => (int)b.GetPixel((int)((480 + i) * dpi), (int)(y * dpi)).G).ToList();
                return v.Max() - v.Min();
            }
            int before = Contrast(shots[0].bmp, 350);
            var seen = shots.Select(s => (s.ms, c: Contrast(s.bmp, 350))).ToList();
            // only a change counts as the window showing: the bare stripes before it are the test's own
            int first = seen.FindIndex(s => Math.Abs(s.c - before) > 12), settled = seen.FindIndex(s => s.c < 30);
            Log($"vez {round}: Open {at:0} a {back:0} ms | 1º quadro mudado {(first < 0 ? "-" : seen[first].ms.ToString("0"))} | vidro pronto {(settled < 0 ? "-" : seen[settled].ms.ToString("0"))} ms");
            Log("   " + string.Join(" ", seen.Where(s => s.ms > at - 20 && s.ms < at + 900).Select(s => $"{s.ms - at:0}:{s.c}")));
            for (int i = 0; i < shots.Count; i++)
            {
                if (round != 2 && round != 1) break;
                if (shots[i].ms > at - 20 && i % 2 == 0 && shots[i].ms < at + 700) shots[i].bmp.Save(Path.Combine(folder, $"v{round}_{shots[i].ms - at:000}.png"));
            }
            foreach (var s in shots) s.bmp.Dispose();
            // minimized and back, without taking the focus
            var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            ShowWindowT(h, 7 /* SW_SHOWMINNOACTIVE */);
            await Task.Delay(900);
            var back2 = new List<string>();
            int worst = 0;
            clock.Restart();
            var again = Task.Run(() =>
            {
                while (clock.ElapsedMilliseconds < 1300)
                {
                    DwmFlushT();
                    using var bmp = new System.Drawing.Bitmap((int)(760 * dpi), (int)(460 * dpi));
                    double ms = clock.Elapsed.TotalMilliseconds;
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen((int)from.X, (int)from.Y, 0, 0, bmp.Size);
                    int c = Contrast(bmp, 350);
                    if (ms > 350) worst = Math.Max(worst, c);
                    back2.Add($"{ms:0}:{c}");
                }
            });
            await Task.Delay(60);
            ShowWindowT(h, 4 /* SW_SHOWNOACTIVATE: restored */);
            await again;
            Log("   restaurada: " + string.Join(" ", back2));
            // (Windows' own fade in takes the first ~150 ms; after it nothing sharp may show through)
            int sharp = seen.Where(s => s.ms > at + 260).Select(s => s.c).DefaultIfEmpty().Max();
            bool ok = settled >= 0 && sharp < 30 && worst < 30;
            if (!ok) fails++;
            Log($"   {(ok ? "ok" : "ERRO")}: nitidez atrás depois da animação {sharp} ao abrir, {worst} ao restaurar");
            w.Close();
            await Task.Delay(700);
        }
        stripes.Close();
        NotesWindow.TestOnTop = false;
        Log(fails == 0 ? "TUDO OK" : $"{fails} erro(s)");
    }
}
#endif
