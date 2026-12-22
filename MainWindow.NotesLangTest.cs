#if DEBUG
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Notchy;

public partial class MainWindow
{
    /// <summary>
    /// NOTCHY_NOTESLANGTEST (~15 s): how long the window is held when a note in English opens (the speller changes language)
    /// and when a file from another folder does, each the first time and again.
    /// </summary>
    private async Task NotesLangTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "idioma.txt");
        File.WriteAllText(log, "");
        _notesDontCommit = NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas"), other = Path.Combine(folder, "fora");
        foreach (var d in new[] { dir, other }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesTags = new(); S.NotesWindow = ""; S.NotesTypingTold = true;
        string pt = Path.Combine(dir, "Mercado.md"), en = Path.Combine(dir, "Videos.md"), out1 = Path.Combine(other, "Lista.md"), en2 = Path.Combine(dir, "Videos 2.md");
        File.WriteAllText(pt, "Comprar pão, leite e café para a semana que vem.\nVer com o Bruno o que falta na casa.");
        string list = string.Join("\n", "He Said The Bow Was Trash", "Magnet Fruit", "Escape Artist", "Most Expensive Rare Base", "I Went Undercover To Find This",
            "Doing Secret Quests", "Zombie Army", "Richest Player in the Game", "I Rescued The Pumpkin King", "The Golden Wanted My Crates") + "\n\nTotal = $2.000";
        File.WriteAllText(en, list);
        File.WriteAllText(en2, list.Replace("Magnet", "Iron"));
        File.WriteAllText(out1, "Lista de coisas para a viagem: mala, carregador, documentos.");
        var w = NotesWindow.Open(pt);
        w.Left = -4000; w.Top = 120; w.Width = 900; w.Height = 640;
        await Task.Delay(2500);
        async Task Time(string what, string path)
        {
            var c = Stopwatch.StartNew();
            w.OpenFile(path);
            double open = c.Elapsed.TotalMilliseconds;
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            double idle = c.Elapsed.TotalMilliseconds;
            await Task.Delay(1800); // (the speller works in the idle time after)
            File.AppendAllText(log, $"{what}: abrir {open:0} ms, até a janela ficar livre {idle:0} ms" + Environment.NewLine);
        }
        try
        {
            await Time("inglês, 1ª vez", en);
            await Time("português", pt);
            await Time("inglês de novo", en);
            await Time("outra nota em inglês", en2);
            await Time("arquivo de outra pasta", out1);
            await Time("português", pt);
            await Time("outra pasta de novo", out1);
        }
        catch (Exception ex) { File.AppendAllText(log, "EXCEÇÃO " + ex + Environment.NewLine); }
        File.AppendAllText(log, "FIM");
    }
}
#endif
