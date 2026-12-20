#if DEBUG
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace Notchy;

/// <summary>The notes and settings windows truly maximized (NOTCHY_NOTESMAXTEST, ~15 s): whole on the screen. Cloaked (nobody sees it), never activated.</summary>
public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)] private struct WindowPosT { public IntPtr Hwnd, After; public int X, Y, W, H; public uint Flags; }

    private async Task NotesMaxTestAsync(string folder)
    {
        string log = Path.Combine(folder, "maximizar.txt");
        int fails = 0;
        void Log(string t) => File.AppendAllText(log, t + Environment.NewLine);
        void Check(string what, bool ok, string got) { if (!ok) fails++; Log($"{(ok ? "ok  " : "ERRO")} {what}: {got}"); }
        _notesDontCommit = NotesWindow.DontCommit = NotesWindow.TestQuiet = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesTags = new(); S.NotesTypingTold = true;
        S.NotesWindow = "-4000,100,1080,700,0";
        string md = Path.Combine(dir, "Plano.md");
        File.WriteAllText(md, "Uma linha");
        var notes = NotesWindow.Open(md);
        await Run("notas", notes, notes.TestRoot);
        notes.Close();
        var set = new SettingsWindow { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = 100 };
        new WindowInteropHelper(set).EnsureHandle();
        await Run("configurações", set, (FrameworkElement)set.Content);
        set.Close();

        async Task Run(string name, Window w, FrameworkElement root)
        {
            var h = new WindowInteropHelper(w).Handle;
            int on = 1;
            DwmSetWindowAttribute(h, 13 /* CLOAK */, ref on, 4);
            HwndSource.FromHwnd(h)!.AddHook((IntPtr _, int msg, IntPtr _, IntPtr l, ref bool _) =>
            {
                if (msg != 0x0046 /* WM_WINDOWPOSCHANGING */) return IntPtr.Zero;
                var p = Marshal.PtrToStructure<WindowPosT>(l);
                p.Flags |= 0x0010 | 0x0004; // (NOACTIVATE | NOZORDER)
                Marshal.StructureToPtr(p, l, false);
                return IntPtr.Zero;
            });
            w.Show();
            w.Left = SystemParameters.WorkArea.Left + 100;
            await Task.Delay(900);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w).DpiScaleX;
            var area = SystemParameters.WorkArea;
            void Where(string when, bool whole)
            {
                GetWindowRectT(h, out var o);
                Point a = root.PointToScreen(new Point()), z = root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight));
                bool Is(double x, double y) => Math.Abs(x - y) <= 1;
                bool ok = whole ? Is(a.X, area.Left * dpi) && Is(a.Y, area.Top * dpi) && Is(z.X, area.Right * dpi) && Is(z.Y, area.Bottom * dpi)
                    : Is(a.X, o.L) && Is(a.Y, o.T) && Is(z.X, o.R) && Is(z.Y, o.B);
                Check($"{name} {when}", ok, $"janela {o.L},{o.T} - {o.R},{o.B} | conteúdo {a.X:0},{a.Y:0} - {z.X:0},{z.Y:0} | área {area.Left * dpi:0},{area.Top * dpi:0} - {area.Right * dpi:0},{area.Bottom * dpi:0}");
            }
            Where("normal", false);
            for (int i = 0; i < 2; i++)
            {
                w.WindowState = WindowState.Maximized;
                await Task.Delay(900);
                Where("maximizada", true);
                await ShotAsync(folder, $"max_{name}{i}", 100, root);
                w.WindowState = WindowState.Normal;
                await Task.Delay(700);
                Where("restaurada", false);
            }
        }
        Log(fails == 0 ? "TUDO OK" : $"{fails} erro(s)");
    }
}
#endif
