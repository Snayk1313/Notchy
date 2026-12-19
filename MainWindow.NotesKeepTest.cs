#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Notchy;

/// <summary>
/// "Guardar em uma nota" from Copiados and from a capture (NOTCHY_NOTESKEEPTEST, ~25 s). Made-up copies in memory, notes in a folder of the test's
/// own, the windows away from the screen; nothing is saved, the clipboard isn't touched.
/// </summary>
public partial class MainWindow
{
    private async Task NotesKeepTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        string log = Path.Combine(folder, "guardar.txt");
        File.WriteAllText(log, "");
        void Note(string s) => File.AppendAllText(log, s + Environment.NewLine);
        int fails = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; Note($"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}"); }
        static void Click(UIElement e) => e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
        static void Over(UIElement e, bool on) => e.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = on ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });
        _notesDontCommit = NotesWindow.DontCommit = true;
        string dir = Path.Combine(folder, "notas");
        Directory.CreateDirectory(dir);
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        S.NotesPinned = new(); S.NotesRecent = new(); S.NotesWindow = "-4000,100,1080,700,0"; S.NotesTypingTold = true;
        string P(string n) => Path.Combine(dir, n);
        string Read(string n) => File.ReadAllText(P(n)).Replace("\r\n", "\n");
        int age = 0;
        foreach (var n in new[] { "Ideias.md", "Compras.md", "Registro.txt", "Antiga.md", "Esquecida.md" })
        {
            File.WriteAllText(P(n), n == "Compras.md" ? "- [ ] pão\r\n\r\n" : "começo");
            File.SetLastWriteTime(P(n), DateTime.Now.AddHours(-1 - age++));
        }
        var art = new DrawingVisual();
        using (var dc = art.RenderOpen()) dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x3B, 0x4D, 0x7A), Color.FromRgb(0xD9, 0x8A, 0x6A), 30), null, new Rect(0, 0, 640, 400));
        var bmp = new RenderTargetBitmap(640, 400, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(art);
        bmp.Freeze();

        _clip.DontSave = true;
        _clip.Items.Clear();
        var pic = new ClipItem { Kind = ClipKind.Image, Width = 640, Height = 400, App = "Notchy", Time = DateTime.Now.AddMinutes(-2) };
        CaptureFiles.Write(bmp, pic.ImagePath);
        CaptureFiles.Write(bmp, Path.Combine(folder, "praia (1).png"));
        _clip.Items.Add(new ClipItem { Kind = ClipKind.Text, Text = "leite\r\novos\r\n", App = "Bloco de Notas", Time = DateTime.Now.AddMinutes(-1) });
        _clip.Items.Add(pic);
        _clip.Items.Add(new ClipItem { Kind = ClipKind.Files, Text = Path.Combine(folder, "praia (1).png") + "\n" + @"C:\teste\relatorio.pdf", App = "Explorador", Time = DateTime.Now.AddMinutes(-3) });
        for (int i = 0; i < 4; i++) _clip.Items.Add(new ClipItem { Kind = ClipKind.Link, Text = "https://exemplo.com/" + i, App = "Zen", Time = DateTime.Now.AddHours(-i - 1) });
        try
        {
            await Task.Delay(4000); // (the hello wave first)
            _clipFilter = null;
            _forcedState = IslandState.Expanded;
            UpdateState();
            SelectTab(Tab.Clip, false);
            RenderClip();
            await Task.Delay(700);

            StackPanel Menu() => (StackPanel)((Border)_clipMenu!.Children[0]).Child;
            string Names() => string.Join(", ", Menu().Children.OfType<Border>().Select(b => ((DockPanel)b.Child).Children.OfType<TextBlock>().Last().Text));
            TextBlock Sub(int i) => (TextBlock)((StackPanel)((Grid)_clipRows[i].row.Child).Children[1]).Children[1];
            string Said(int i) => new System.Windows.Documents.TextRange(Sub(i).ContentStart, Sub(i).ContentEnd).Text;
            void Pick(int i) => Click(Menu().Children.OfType<Border>().ElementAt(i));

            Over(_clipRows[0].row, true);
            Check("o ícone aparece com o mouse na linha", _clipRows[0].note.Opacity == 1);
            await ShotAsync(folder, "k1_linha", 200);
            Click(_clipRows[0].note);
            Over(_clipRows[0].row, false);
            Check("menu: nova e as 3 últimas, .txt também para texto", Names() == $"{Loc.T("notes.new")}, Ideias, Compras, Registro", Names());
            Check("a linha continua acesa com o menu aberto", _clipRows[0].note.Opacity == 1);
            await ShotAsync(folder, "k2_menu", 400);
            Pick(2);
            Check("texto no fim da nota, sem linhas em branco sobrando", Read("Compras.md") == "- [ ] pão\nleite\novos", Read("Compras.md"));
            Check("a linha diz onde foi", _clipMenu == null && Said(0).Contains("Compras") && Said(0).Contains(Loc.T("notes.kept.open")), Said(0));
            await ShotAsync(folder, "k3_guardado", 250);
            await Task.Delay(4600);
            Check("depois volta ao normal", !Said(0).Contains("Compras"), Said(0));

            Click(_clipRows[1].note);
            Check("imagem: sem as notas .txt", Names() == $"{Loc.T("notes.new")}, Compras, Ideias, Antiga", Names());
            Pick(0);
            string made = Loc.T("notes.new") + ".md";
            var shown = MarkdownLite.ParseDoc(Read(made)).SelectMany(l => l.Images).ToList();
            Check("imagem em nota nova, com o arquivo em Anexos", shown.Count == 1 && File.Exists(NotePictures.Resolve(dir, shown[0].Url)!), Read(made));
            Click(_clipRows[2].note);
            Pick(1);
            shown = MarkdownLite.ParseDoc(Read(made)).SelectMany(l => l.Images).ToList();
            Check("arquivos: foto vira imagem, o resto o caminho", shown.Count == 2 && File.Exists(NotePictures.Resolve(dir, shown[1].Url)!) && Read(made).EndsWith("relatorio.pdf"), Read(made));

            _clipRows[^1].row.BringIntoView();
            await Task.Delay(300);
            Click(_clipRows[^1].note);
            await ShotAsync(folder, "k4_ultima", 400);
            var panel = (FrameworkElement)_clipMenu!.Children[0];
            double bottom = panel.TranslatePoint(new Point(0, panel.ActualHeight), ClipTab).Y;
            Check("menu da última linha cabe na ilha", bottom <= ClipTab.ActualHeight + 0.5, $"{bottom:0} de {ClipTab.ActualHeight:0}");
            Click(_clipMenu);
            Check("clicar fora fecha", _clipMenu == null);

            // the note open in the window, with something just typed
            var w = NotesWindow.Open(P("Ideias.md"));
            w.Left = -4000;
            await Task.Delay(900);
            w.TestEditor!.Rich!.CaretPosition.InsertTextInRun("digitando ");
            Check("nota aberta na janela: guarda os dois", KeepInNote(P("Ideias.md"), _ => "mais um") != null && Read("Ideias.md") == "digitando começo\nmais um" && w.TestEditor!.Text == Read("Ideias.md"), Read("Ideias.md"));
            using (new FileStream(P("Antiga.md"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Check("arquivo preso: diz que não deu", KeepInNote(P("Antiga.md"), _ => "x") == null);
            Check("e a nota fica como estava", Read("Antiga.md") == "começo");
            int before = Directory.GetFiles(dir).Length;
            Check("nota nova que falha não deixa arquivo vazio", KeepInNote(null, _ => throw new IOException("teste")) == null && Directory.GetFiles(dir).Length == before);
            w.Close();

            // the capture, away from the screen
            _forcedState = null;
            UpdateState();
            await Task.Delay(600);
            CaptureWindow.TestPicture = (Path.Combine(folder, "praia (1).png"), new System.Drawing.Point(0, 0), IntPtr.Zero);
            var cw = new CaptureWindow(new Point(800, 20), 300) { ShowActivated = false, Topmost = false };
            cw.Left = -20000;
            cw.Done += OnCaptureDone;
            _capture = cw;
            cw.Show();
            cw.Left = -20000;
            await Task.Delay(500);
            cw.TestSelect(new Rect(300, 300, 500, 260));
            await Task.Delay(1200);
            var notes = cw.TestNotes()!;
            await Task.Delay(400);
            cw.TestSave(Path.Combine(folder, "k5_captura.png"));
            var items = ((StackPanel)notes.Child).Children.OfType<Border>().ToList();
            Check("captura: nova e as 3 últimas", items.Count == 4, $"{items.Count}");
            int had = MarkdownLite.ParseDoc(Read("Ideias.md")).SelectMany(l => l.Images).Count();
            Click(items[1]);
            for (int i = 0; i < 60 && ShotShown == null; i++) await Task.Delay(100);
            Check("captura no fim da nota escolhida", ShotShown?.Note == P("Ideias.md") && MarkdownLite.ParseDoc(Read("Ideias.md")).SelectMany(l => l.Images).Count() == had + 1, $"{ShotShown?.Note} · {_pillTitle.Text}");
            Check("o cartão só tem Abrir", _shotOpen.IsVisible && !_shotCopy.IsVisible && !_shotSave.IsVisible && !_shotEdit.IsVisible);
            await ShotAsync(folder, "k6_cartao", 700);
            DismissNotice();
            await Task.Delay(500);
            using (new FileStream(P("Ideias.md"), FileMode.Open, FileAccess.Read, FileShare.Read)) KeepShot(bmp, P("Ideias.md"));
            await Task.Delay(300);
            Check("não deu: o cartão oferece copiar e salvar", ShotShown is { Note: null, File: not null } && _shotCopy.IsVisible && _shotSave.IsVisible && !_shotOpen.IsVisible, _pillTitle.Text);
            cw.Close();
        }
        finally { try { File.Delete(pic.ImagePath); } catch (IOException) { } }
        Note(fails == 0 ? "TUDO OK" : $"{fails} erro(s)");
    }
}
#endif
