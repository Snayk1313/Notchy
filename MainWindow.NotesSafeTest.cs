#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace Notchy;

/// <summary>
/// Nothing written in a note is lost (NOTCHY_NOTESSAFETEST, ~20 s): the file held by another program, or written by it while the note is being
/// typed, in the window and in the island. Away from the screen, in a folder of its own, nothing saved.
/// </summary>
public partial class MainWindow
{
    private async Task NotesSafeTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "seguranca.txt");
        File.WriteAllText(log, "");
        void Note(string s) => File.AppendAllText(log, s + Environment.NewLine);
        int fails = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; Note($"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}"); }
        _notesDontCommit = NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesWindow = "-4000,100,1080,700,0"; S.NotesTypingTold = true;
        string P(string n) => Path.Combine(dir, n + ".md");
        string Mine(string n) => P($"{n} ({Loc.T("notes.mine")})");
        void Outside(string n, string text) { File.WriteAllText(P(n), text); File.SetLastWriteTime(P(n), DateTime.Now.AddSeconds(5)); }
        foreach (var n in new[] { "Lista", "Outra", "Ilha" }) File.WriteAllText(P(n), "começo");

        var w = NotesWindow.Open(P("Lista"));
        w.Left = -4000;
        await Task.Delay(1000);
        void Type(string s) { w.TestEditor!.Rich!.CaretPosition.InsertTextInRun(s); }

        // held for an instant, then for long
        var hold = new FileStream(P("Lista"), FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = Task.Run(async () => { await Task.Delay(850); hold.Dispose(); });
        Type("um ");
        await Task.Delay(1100);
        Check("travado por um instante: salva", File.ReadAllText(P("Lista")) == "um começo" && w.TestStatus == Loc.T("notes.saved"), w.TestStatus);
        using (new FileStream(P("Lista"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Type("dois ");
            await Task.Delay(1800);
            Check("travado por muito tempo: diz que não salvou", w.TestStatus == Loc.T("notes.notsaved"), w.TestStatus);
        }
        await Task.Delay(3600);
        Check("destravou: salva sozinha, sem outra tecla", w.TestStatus == Loc.T("notes.saved") && File.ReadAllText(P("Lista")).Contains("dois"), w.TestStatus);

        // only the date touched (syncing)
        File.SetLastWriteTime(P("Lista"), DateTime.Now.AddSeconds(3));
        Type("três ");
        w.TestFlush();
        Check("só a data mudou: salva sem perguntar", w.TestBar == null && File.ReadAllText(P("Lista")).Contains("três"));

        // another text: asked, nothing written
        Outside("Lista", "de fora");
        Type("quatro ");
        w.TestFlush();
        Check("mudou fora: pergunta e não grava por cima", w.TestBar == Loc.T("notes.changed") && File.ReadAllText(P("Lista")) == "de fora" && w.TestStatus == Loc.T("notes.notsaved"), w.TestBar ?? "sem aviso");
        await ShotAsync(folder, "1-pergunta", 400, w.TestRoot);
        w.TestBarButton(1);
        Check("manter o meu grava na hora", w.TestBar == null && File.ReadAllText(P("Lista")).Contains("quatro") && w.TestStatus == Loc.T("notes.saved"));
        Outside("Lista", "de fora 2");
        Type("cinco ");
        w.TestFlush();
        w.TestBarButton(0);
        await Task.Delay(300);
        Check("recarregar mostra o de fora", w.TestEditor!.Text == "de fora 2" && !File.Exists(Mine("Lista")), w.TestEditor.Text);

        // left without an answer: both stay
        Outside("Lista", "de fora 3");
        Type("seis ");
        w.OpenFile(P("Outra"));
        await Task.Delay(300);
        Check("sair sem responder guarda os dois", File.ReadAllText(P("Lista")) == "de fora 3" && File.Exists(Mine("Lista")) && File.ReadAllText(Mine("Lista")).Contains("seis"));
        Check("e avisa onde ficou", w.TestBar?.Contains(Loc.T("notes.mine")) == true && w.OpenPath == P("Outra"), w.TestBar ?? "sem aviso");
        await ShotAsync(folder, "2-guardada", 300, w.TestRoot);
        w.Close();

        // the island
        OpenNote(P("Ilha"));
        _noteEditor!.Rich!.CaretPosition.InsertTextInRun("sete ");
        Outside("Ilha", "de fora");
        FlushNote();
        Check("ilha: fica com os dois e segue na sua", File.ReadAllText(P("Ilha")) == "de fora" && File.ReadAllText(Mine("Ilha")).Contains("sete") && _noteFile!.Path == Mine("Ilha") && !_noteDirty, _noteStatus.Text);
        using (new FileStream(Mine("Ilha"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _noteEditor.Rich.CaretPosition.InsertTextInRun("oito ");
            OpenNote(P("Outra"));
        }
        Check("ilha: trocar com o arquivo preso não perde", NotesStore.List().Any(n => File.ReadAllText(n.Path).Contains("oito")), string.Join(", ", NotesStore.List().Select(n => n.Title)));
        Note(fails == 0 ? "TUDO OK" : $"{fails} erro(s)");
    }
}
#endif
