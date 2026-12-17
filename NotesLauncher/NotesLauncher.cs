// "Notchy Notas.exe": a tiny program beside Notchy.exe that only carries Notchy Notas' icon, so Explorer's "Abrir com"
// shows it (Windows takes the handler's icon from its exe). It hands the files to Notchy (--notas) and leaves.
// Built by csc from the .NET Framework (see Notchy.csproj), like UpdateCard.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

static class NotesLauncher
{
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

    static void Main(string[] args)
    {
        string notchy = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Notchy.exe");
        if (!File.Exists(notchy)) return;
        AllowSetForegroundWindow(-1); // (the window that opens may come forward: Explorer gave this program that right)
        string files = string.Join(" ", args.Select(a => "\"" + a + "\"").ToArray());
        Process.Start(new ProcessStartInfo(notchy, "--notas " + files) { UseShellExecute = false });
    }
}
