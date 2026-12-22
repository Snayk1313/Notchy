#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace Notchy;

/// <summary>
/// The notes window going black for a frame when another note opens (NOTCHY_NOTESFLASHTEST, ~40 s): over light stripes in a corner of
/// the screen, never activated, that corner printed at every frame. A frame much darker or lighter than the usual = a flash.
/// </summary>
public partial class MainWindow
{
    private async Task NotesFlashTestAsync(string folder)
    {
        string log = Path.Combine(folder, "piscar.txt");
        File.WriteAllText(log, "");
        void Log(string t) => File.AppendAllText(log, t + Environment.NewLine);
        _notesDontCommit = NotesWindow.DontCommit = NotesWindow.TestQuiet = NotesWindow.TestOnTop = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        var notes = Enumerable.Range(0, 6).Select(i => Path.Combine(dir, $"Nota {i}.md")).ToArray();
        foreach (var n in notes) File.WriteAllText(n, "# Plano\n\n- [x] Comprar café\n- [ ] Revisar o **relatório**\n");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesTags = new();
        var area = SystemParameters.WorkArea;
        double left = area.Right - 780, top = area.Bottom - 480;
        S.NotesWindow = FormattableString.Invariant($"{left:0},{top:0},760,460,0");
        var back = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Topmost = true,
            Left = left - 10, Top = top - 10, Width = 780, Height = 480, Background = Brushes.White,
        };
        back.Show();
        await Task.Delay(500);
        double dpi = VisualTreeHelper.GetDpi(back).DpiScaleX;
        var from = back.PointToScreen(new Point(10, 10));
        var w = NotesWindow.Open(notes[0]);
        SendMessageMm(new System.Windows.Interop.WindowInteropHelper(w).Handle, 0x0086 /* WM_NCACTIVATE: drawn as the active one, without the focus */, new IntPtr(1), IntPtr.Zero);
        await Task.Delay(2000);
        int bw = (int)(760 * dpi), bh = (int)(460 * dpi);
        // places with nothing written: title bar, under the list, the page's right and bottom
        var spots = new[] { (400, 12), (100, 440), (700, 250), (600, 380), (500, 330) };

        async Task<int> Watch(string name, int times, int every, Action<int> act)
        {
            var frames = new List<(double ms, int[] light)>();
            bool stop = false;
            var clock = Stopwatch.StartNew();
            double kept = -1000;
            int saved = 0;
            int[]? usual = null;
            var watch = Task.Run(() =>
            {
                using var bmp = new System.Drawing.Bitmap(bw, bh);
                using var g = System.Drawing.Graphics.FromImage(bmp);
                while (!stop)
                {
                    DwmFlushT();
                    double ms = clock.Elapsed.TotalMilliseconds;
                    g.CopyFromScreen((int)from.X, (int)from.Y, 0, 0, bmp.Size);
                    var light = spots.Select(s => { var p = bmp.GetPixel((int)(s.Item1 * dpi), (int)(s.Item2 * dpi)); return (p.R + p.G + p.B) / 3; }).ToArray();
                    frames.Add((ms, light));
                    usual ??= light;
                    if (saved < 6 && ms - kept > 100 && light.Where((l, i) => Math.Abs(l - usual[i]) > 25).Any()) { kept = ms; bmp.Save(Path.Combine(folder, $"{name}_{++saved}.png")); }
                }
            });
            await Task.Delay(200);
            for (int i = 0; i < times; i++) { act(i); await Task.Delay(every); }
            stop = true;
            await watch;
            var normal = Enumerable.Range(0, spots.Length).Select(k => frames.Select(f => f.light[k]).OrderBy(x => x).ElementAt(frames.Count / 2)).ToArray();
            var odd = frames.Where(f => f.light.Where((l, k) => Math.Abs(l - normal[k]) > 25).Any()).ToList();
            Log($"{name}: {frames.Count} quadros em {clock.ElapsedMilliseconds} ms, claridade normal {string.Join("/", normal)}, {odd.Count} quadros estranhos");
            foreach (var f in odd.Take(12)) Log($"   {f.ms:0} ms: {string.Join("/", f.light)}");
            return odd.Count;
        }

        await Watch("parada", 1, 3000, _ => { });
        await Watch("titulo_do_wpf", 120, 50, i => w.Title = "Nota " + i); // (what used to be done: flashes now and then)
        int byCaption = await Watch("titulo", 240, 50, i => w.Caption("Nota " + i));
        int flashes = await Watch("troca", 90, 120, i => w.OpenFile(notes[(i * 5 + 1) % 6]));
        flashes += await Watch("troca_rapida", 150, 50, i => w.OpenFile(notes[(i * 5 + 1) % 6]));
        var name = new System.Text.StringBuilder(200);
        GetWindowTextF(new System.Windows.Interop.WindowInteropHelper(w).Handle, name, 200);
        bool named = name.ToString().StartsWith(Path.GetFileNameWithoutExtension(w.OpenPath));
        Log($"{(named ? "ok  " : "ERRO")} nome na barra de tarefas: {name}");
        w.Close();
        back.Close();
        NotesWindow.TestOnTop = false;
        Log(flashes + byCaption == 0 && named ? "TUDO OK" : "ERRO: piscou ou ficou sem nome");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")] private static extern int GetWindowTextF(IntPtr h, System.Text.StringBuilder text, int max);
}
#endif
