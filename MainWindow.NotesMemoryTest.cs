#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Notchy;

/// <summary>Going back to a note finds it as it was: caret, scrolling, Ctrl+Z (NOTCHY_NOTESMEMORYTEST, ~15 s), in the window (away from the screen) and in the island.</summary>
public partial class MainWindow
{
    private async Task NotesMemoryTestAsync(string folder)
    {
        string log = Path.Combine(folder, "memoria.txt");
        File.WriteAllText(log, "");
        int fails = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; File.AppendAllText(log, $"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}{Environment.NewLine}"); }
        _notesDontCommit = NotesWindow.DontCommit = NotesWindow.TestQuiet = true;
        string dir = Path.Combine(folder, "notas"), away = Path.Combine(folder, "fora");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(away);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesWindow = "-4000,100,1080,700,0"; S.NotesTypingTold = true;
        string P(string n) => Path.Combine(dir, n + ".md");
        string body = string.Join("\n", Enumerable.Range(1, 120).Select(i => i % 5 == 0 ? $"- [ ] tarefa {i}" : $"linha {i} com **negrito**"));
        foreach (var n in new[] { "Longa", "Outra" }) File.WriteAllText(P(n), body);
        string txt = Path.Combine(away, "solto.txt");
        File.WriteAllText(txt, body);

        static (int caret, double scroll) Where(NoteEditor ed) => ed.TestBox is RichTextBox r
            ? (r.Document.ContentStart.GetOffsetToPosition(r.CaretPosition), r.VerticalOffset) : (((TextBox)ed.TestBox).CaretIndex, ((TextBox)ed.TestBox).VerticalOffset);
        static void Type(NoteEditor ed, string s)
        {
            if (ed.TestBox is RichTextBox r) { r.CaretPosition = r.Document.Blocks.ElementAt(60).ContentStart; r.CaretPosition.InsertTextInRun(s); }
            else { var t = (TextBox)ed.TestBox; t.CaretIndex = 900; t.SelectedText = s; }
        }
        async Task Round(string at, Func<NoteEditor> editor, Action<string> open, string path, string other, bool saves)
        {
            open(path);
            await Task.Delay(700);
            var first = editor();
            Type(first, "escrito ");
            var box = (TextBoxBase)first.TestBox;
            box.ScrollToVerticalOffset(500); // (the caret somewhere else than what's being read)
            await Task.Delay(300);
            var before = Where(first);
            open(other);
            await Task.Delay(900);
            Check($"{at}: a outra nota é outra", editor() != first);
            open(path);
            await Task.Delay(900);
            var after = Where(editor());
            Check($"{at}: volta no mesmo lugar", after.caret == before.caret && Math.Abs(after.scroll - before.scroll) < 1 && before.scroll > 100, $"{before} / {after}");
            Check($"{at}: o que foi escrito está lá", editor().Text.Contains("escrito ") && (!saves || File.ReadAllText(path).Contains("escrito ")));
            ((TextBoxBase)editor().TestBox).Undo();
            Check($"{at}: Ctrl+Z ainda desfaz", editor().Text == body);
            await Task.Delay(900); // (saved as it was)
            if (saves) Check($"{at}: e salva", File.ReadAllText(path).Replace("\r\n", "\n") == body);
            open(other);
            await Task.Delay(500);
            File.WriteAllText(path, "mudou por fora");
            NoteDrafts.Delete(path);
            open(path);
            await Task.Delay(500);
            Check($"{at}: mudada por fora: mostra o texto novo", editor().Text == "mudou por fora", editor().Text[..Math.Min(30, editor().Text.Length)]);
            File.WriteAllText(path, body);
            open(other);
            await Task.Delay(300);
        }

        var w = NotesWindow.Open(P("Outra"));
        w.Left = -4000;
        await Task.Delay(1000);
        await Round("janela", () => w.TestEditor!, p => w.OpenFile(p), P("Longa"), P("Outra"), saves: true);
        await Round("janela, .txt de fora", () => w.TestEditor!, p => w.OpenFile(p), txt, P("Outra"), saves: false);
        w.Close();

        ApplyState(IslandState.Expanded);
        SelectTab(Tab.Notes, false);
        await Task.Delay(800);
        await Round("ilha", () => _noteEditor!, p => OpenNote(p), P("Longa"), P("Outra"), saves: true);
        File.AppendAllText(log, (fails == 0 ? "TUDO OK" : $"{fails} erro(s)") + Environment.NewLine);
    }
}
#endif
