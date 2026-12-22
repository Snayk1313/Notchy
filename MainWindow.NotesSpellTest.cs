#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Notchy;

public partial class MainWindow
{
    /// <summary>
    /// NOTCHY_NOTESSPELLTEST (~40 s): the window's longest jobs while a note opens and while typing, by the size and language of the note (the speller is checked off the window's thread).
    /// </summary>
    private async Task NotesSpellTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "corretor.txt");
        File.WriteAllText(log, "");
        _notesDontCommit = NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesTags = new(); S.NotesWindow = ""; S.NotesTypingTold = true;
        string pt = "Comprar pão e leite, falar com o Bruno sobre a viagem de domingo e revisar o roteiro do vídeo novo. ";
        string en = "He said the bow was trash, so we went back to the base and found the richest player in the game. ";
        var notes = new (string Name, string Text)[]
        {
            ("Pequena", pt),
            ("Media", string.Concat(Enumerable.Repeat(pt + "\n", 30))),
            ("Grande", string.Concat(Enumerable.Repeat(pt + "\n", 300))),
            ("Ingles", string.Concat(Enumerable.Repeat(en + "\n", 30))),
            ("Erros", string.Concat(Enumerable.Repeat("Conprar paum e leiti, falarr com o Bruno sobri a viagen de domingo. \n", 30))),
        };
        foreach (var (name, text) in notes) File.WriteAllText(Path.Combine(dir, name + ".md"), text);
        // every job of the window's queue, and how long it held it
        var started = new Dictionary<DispatcherOperation, long>();
        var spells = new List<double>();
        var slow = new List<string>();
        Dispatcher.Hooks.OperationStarted += (_, e) => started[e.Operation] = Stopwatch.GetTimestamp();
        Dispatcher.Hooks.OperationCompleted += (_, e) =>
        {
            if (!started.Remove(e.Operation, out long t0)) return;
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            spells.Add(ms);
            if (ms > 50 && typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(e.Operation) is Delegate d)
                slow.Add($"{ms:0} ms {d.Method.DeclaringType?.Name}.{d.Method.Name}");
        };
        var w = NotesWindow.Open(Path.Combine(dir, "Pequena.md"));
        w.Left = -4000; w.Top = 120; w.Width = 900; w.Height = 640;
        await Task.Delay(2500);
        string Sum(string what) => $"{what}: pior {(spells.Count > 0 ? spells.Max() : 0):0} ms, acima de 50 ms {spells.Count(s => s > 50)}, acima de 20 ms {spells.Count(s => s > 20)}";
        try
        {
            foreach (var (name, _) in notes)
            {
                w.OpenFile(Path.Combine(dir, name + ".md"));
                spells.Clear();
                await Task.Delay(2000);
                string open = Sum("abrir");
                spells.Clear();
                slow.Clear();
                var rich = w.TestEditor!.Rich!;
                rich.Focus();
                rich.CaretPosition = rich.Document.ContentEnd.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Backward);
                foreach (char c in "escrevendo umas palavras novas aqui ")
                {
                    rich.CaretPosition.InsertTextInRun(c.ToString());
                    rich.CaretPosition = rich.CaretPosition.GetPositionAtOffset(1) ?? rich.CaretPosition;
                    await Task.Delay(90);
                }
                await Task.Delay(2500);
                File.AppendAllText(log, $"{name} ({w.TestEditor.Text.Length} letras) — {open} | {Sum("digitar")} | marcadas: {w.TestEditor.TestSquiggles} linhas na tela | lentas: {string.Join("; ", slow)}" + Environment.NewLine);
                slow.Clear();
            }
        }
        catch (Exception ex) { File.AppendAllText(log, "EXCEÇÃO " + ex + Environment.NewLine); }
        File.AppendAllText(log, "FIM");
    }
}
#endif
