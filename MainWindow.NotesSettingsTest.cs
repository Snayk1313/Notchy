#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Notchy;

/// <summary>
/// Notchy Notas' settings (NOTCHY_NOTESCFGTEST, ~20 s): the panel beside and over the note, the word about the sound said once, the category, and
/// the notes folder changed and the notes brought along. Away from the screen, in folders of its own, nothing saved.
/// </summary>
public partial class MainWindow
{
    private async Task NotesSettingsTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "config.txt");
        File.WriteAllText(log, "");
        void Note(string s) => File.AppendAllText(log, s + Environment.NewLine);
        int fails = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; Note($"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}"); }
        void Print(FrameworkElement root, string name)
        {
            var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (var dc = back.RenderOpen()) dc.DrawRectangle(Brushes.DimGray, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            bmp.Render(back);
            bmp.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(folder, name + ".png"));
            png.Save(f);
        }
        _notesDontCommit = NotesWindow.DontCommit = true;

        string one = Path.Combine(folder, "notas"), two = Path.Combine(folder, "outra"), outside = Path.Combine(folder, "fora.txt");
        Directory.CreateDirectory(Path.Combine(one, "Anexos"));
        Directory.CreateDirectory(Path.Combine(two, "Anexos"));
        NotesStore.Folder = one;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        Directory.CreateDirectory(NoteDrafts.Folder);
        string list = Path.Combine(one, "Lista.md"), plan = Path.Combine(one, "Plano.md"), pic = Path.Combine(one, "Anexos", "foto.png");
        File.WriteAllText(list, "# Compras\n\n- [ ] café\n- [x] pão\n\nUm texto um pouco mais longo, para ver a nota se ajeitar quando o painel abre ao lado dela.");
        File.WriteAllText(plan, "plano");
        File.WriteAllText(Path.Combine(two, "Lista.md"), "outra lista");
        File.WriteAllText(outside, "de fora");
        File.WriteAllBytes(pic, new byte[] { 1, 2, 3 });
        S.NotesPinned = new() { plan }; S.NotesRecent = new(); S.NotesWindow = "-4000,100,1080,700,0"; S.NotesSideAway = false; S.NotesScale = 1; S.NotesFolder = ""; S.NotesTypingTold = false; S.NotesTyping = true;

        var w = NotesWindow.Open(list);
        w.Left = -4000;
        await Task.Delay(1200);
        w.TestTyped();
        await Task.Delay(500);
        Check("aviso na primeira tecla", w.TestTold && S.NotesTypingTold);
        Print(w.TestRoot, "1-aviso");
        w.ShowSettings(true, atSound: true);
        await Task.Delay(900);
        Check("aviso sai e painel abre ao lado", !w.TestTold && w.TestPanel.IsVisible && w.TestNoteRoom > 300, $"{w.TestNoteRoom}");
        Print(w.TestRoot, "2-painel-som");
        S.SoundClicks = false; // (counted, not heard)
        int clicks = 0;
        NotesMenu.TestClick = () => clicks++;
        int Click(UIElement on)
        {
            clicks = 0;
            on.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseUpEvent });
            return clicks;
        }
        Check("clique soa: engrenagem, nota da lista, barra e botão do painel", Click(((Border)w.TestGear).Child) == 1 && Click(TestFind<TextBlock>(w.TestSidePanel, t => t.Text == "Plano")!) == 1 && Click(w.TestDelete) == 1 && Click(TestFind<Button>(w.TestPanel, _ => true)!) == 1);
        Check("clique quieto: texto, título, busca", Click(w.TestEditor!.Rich!) == 0 && Click(w.TestTitle) == 0 && Click(w.TestPage) == 0 && Click(w.TestSearchBox) == 0);
        Check("clique quieto: em nada (lista, painel, rodapé)", Click(w.TestSidePanel) == 0 && Click(w.TestPanel) == 0 && Click(TestFind<TextBlock>(w.TestPanel, t => t.Text == Loc.T("s.no.spell"))!) == 0 && Click(w.TestRoot) == 0);
        Check("sem som dobrado: chave, volume e tamanhos", Click(TestFind<Switch>(w.TestPanel, _ => true)!) == 0 && Click(TestFind<BarSlider>(w.TestPanel, _ => true)!) == 0
            && Click(TestFind<TextBlock>(w.TestPanel, t => t.Text == "115%")!) == 0);
        var menu = NotesMenu.Item("1.", "teste", null, () => { });
        NotesMenu.Panel(menu);
        Check("menu soa uma vez", Click(menu) == 1);
        NotesMenu.TestClick = null;
        await Task.Delay(2600);
        var scroll = TestFind<ScrollViewer>(w.TestPanel, _ => true)!;
        scroll.ScrollToBottom();
        await Task.Delay(500);
        Print(w.TestRoot, "3-painel-fim");
        w.Width = 620;
        await Task.Delay(500);
        Check("janela estreita: por cima da nota", w.TestNoteRoom == 0);
        Print(w.TestRoot, "4-estreita");
        w.ShowSettings(false);
        foreach (var (file, width) in new[] { (list, 560.0), (list, 700), (list, 820), (list, 1080), (outside, 560), (outside, 1080) })
        {
            NotesWindow.Open(file);
            w.Width = width;
            await Task.Delay(700);
            Check($"botões cabem em {width} ({Path.GetExtension(file)})", w.TestToolsFit && (width < 800) == (w.TestAway.Length > 0), "no Mais: " + w.TestAway);
            if (width == 700) Print(w.TestRoot, "6-barra");
        }
        NotesWindow.Open(list);
        w.Width = 1080;
        w.ShowSettings(true);
        await Task.Delay(600);
        Check("com o painel: o resto no Mais", w.TestAway.Length > 0 && w.TestToolsFit, w.TestAway);
        Print(w.TestRoot, "7-barra-painel");
        w.TestMore();
        await Task.Delay(400);
        Print(w.TestMenu!, "8-mais");
        w.ShowSettings(false);
        await Task.Delay(600);
        Check("fecha e devolve o espaço", !w.TestPanel.IsVisible && w.TestNoteRoom == 0);
        w.TestTyped();
        Check("aviso só uma vez", !w.TestTold);

        w.Zoom(1.3);
        S.NotesZoom = 1.2; S.NotesWrap = false;
        w.Close();
        w = NotesWindow.Open(outside);
        w.Left = -4000;
        await Task.Delay(900);
        Check("abre com a letra e a quebra escolhidas", w.TestFoot.Contains("120%") && w.TestEditor!.Plain!.TextWrapping == TextWrapping.NoWrap, w.TestFoot);
        w.SetWrap(true);
        Check("quebra ligada na hora", w.TestEditor!.Plain!.TextWrapping == TextWrapping.Wrap);
        S.NotesZoom = 1; S.NotesWrap = true;
        w.Zoom(1);
        NotesWindow.Open(list);

        // ---- the folder
        w.TestEditor!.Text = "editada agora";
        w.TestMarkDirty();
        Check("troca de pasta", UseNotesFolder(two) == null && NotesStore.Folder == two && S.NotesFolder == two);
        Check("a nota aberta foi salva antes", File.ReadAllText(list).Contains("editada agora"));
        Check("abre uma nota da pasta nova", w.OpenPath == Path.Combine(two, "Lista.md"), w.OpenPath ?? "");
        Check("nada saiu da antiga", NotesStore.List(one).Count == 2 && File.Exists(pic));
        File.WriteAllBytes(Path.Combine(two, "Anexos", "foto.png"), new byte[] { 9, 9, 9 });
        Check("imagem diferente com o mesmo nome: nada é movido", UseNotesFolder(two, bringFrom: one) != null && NotesStore.List(one).Count == 2 && File.Exists(pic));
        File.Delete(Path.Combine(two, "Anexos", "foto.png"));
        NotesWindow.Open(outside);
        Check("traz as notas", UseNotesFolder(two, bringFrom: one) == null && NotesStore.List(one).Count == 0 && NotesStore.List().Count == 3, string.Join(", ", NotesStore.List().Select(n => n.Title)));
        Check("a de mesmo nome não foi trocada", File.ReadAllText(Path.Combine(two, "Lista.md")) == "outra lista" && File.ReadAllText(Path.Combine(two, "Lista 2.md")).Contains("editada agora"));
        Check("imagem veio junto", File.ReadAllBytes(Path.Combine(two, "Anexos", "foto.png")).SequenceEqual(new byte[] { 1, 2, 3 }) && !File.Exists(pic));
        Check("fixada continua fixada", S.NotesPinned.SequenceEqual(new[] { Path.Combine(two, "Plano.md") }));
        Check("arquivo de fora continua aberto", w.OpenPath == outside, w.OpenPath ?? "");
        Check("pasta que não dá para usar", UseNotesFolder(Path.Combine(outside, "x")) != null && NotesStore.Folder == two && w.OpenPath == outside);
        w.Close();

        var set = new SettingsWindow { Left = -4000, Top = 100, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
        set.Show();
        set.Left = -4000;
        foreach (var page in new[] { "notes", "files" })
        {
            set.ShowPage(page);
            await Task.Delay(1000);
            Print((FrameworkElement)set.Content, "5-" + page);
        }
        set.Close();
        Note(fails == 0 ? "TUDO OK" : $"{fails} erro(s)");
    }
}
#endif
