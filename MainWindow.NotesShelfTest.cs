#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Notchy;

/// <summary>"Guardar em uma nota" from the shelf: the ••• menu, marked files and the drop on the Notas icon (NOTCHY_NOTESSHELFTEST, ~20 s). Made-up files; nothing is saved.</summary>
public partial class MainWindow
{
    private async Task NotesShelfTestAsync(string folder)
    {
        NotesWindow.TestQuiet = true;
        _shelfDontSave = _notesDontCommit = NotesWindow.DontCommit = true;
        string log = Path.Combine(folder, "prateleira.txt");
        File.WriteAllText(log, "");
        void Note(string s) => File.AppendAllText(log, s + Environment.NewLine);
        int fails = 0;
        void Check(string what, bool ok, string got = "") { if (!ok) fails++; Note($"{(ok ? "ok  " : "ERRO")} {what}{(got.Length > 0 ? ": " + got : "")}"); }
        static void Click(UIElement e) => e.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
        string dir = Path.Combine(folder, "notas"), files = Path.Combine(folder, "arquivos");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(files, "fotos"));
        NotesStore.Folder = dir;
        NoteDrafts.Folder = Path.Combine(folder, "rascunhos");
        S.NotesPinned = new(); S.NotesRecent = new();
        foreach (var n in new[] { "Ideias.md", "Compras da semana.md", "Reunião.md" }) File.WriteAllText(Path.Combine(dir, n), "começo");
        for (int i = 0; i < 3; i++) File.SetLastWriteTime(Path.Combine(dir, new[] { "Ideias.md", "Compras da semana.md", "Reunião.md" }[i]), DateTime.Now.AddHours(-1 - i));
        string Read(string n) => File.ReadAllText(Path.Combine(dir, n + ".md")).Replace("\r\n", "\n");
        var art = new DrawingVisual();
        using (var dc = art.RenderOpen()) dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0xF4, 0xB8, 0x60), Color.FromRgb(0x5B, 0x4B, 0xD6), 30), null, new Rect(0, 0, 320, 240));
        var bmp = new RenderTargetBitmap(320, 240, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(art);
        string F(string n) => Path.Combine(files, n);
        CaptureFiles.Write(bmp, F("praia.png"));
        CaptureFiles.Write(bmp, F(@"fotos\mapa.png"));
        File.WriteAllText(F("lista.txt"), "leite\r\novos\r\n");
        File.WriteAllText(F("viagem.md"), "# Roteiro\n![](fotos/mapa.png)\n");
        File.WriteAllText(F("contrato.pdf"), "%PDF");
        _shelf.Clear();
        _shelf.AddRange(new[] { F("praia.png"), F("lista.txt"), F("viagem.md"), F("contrato.pdf") });
        RenderShelf();
        await Task.Delay(4000); // (the hello wave first)
        _forcedState = IslandState.Expanded;
        UpdateState();
        await Task.Delay(700);
        SelectTab(Tab.Shelf, false);
        await Task.Delay(900);

        List<Border> Rows() => ((StackPanel)_shelfMenu!.Child).Children.OfType<Border>().ToList();
        string Name(Border b) => ((DockPanel)b.Child).Children.OfType<TextBlock>().Last().Text;
        bool Fits()
        {
            double top = Canvas.GetTop(_shelfMenu!), left = Canvas.GetLeft(_shelfMenu!);
            return top >= 0 && left >= 0 && top + _shelfMenu!.ActualHeight <= ShelfTab.ActualHeight + 0.5 && left + _shelfMenu.ActualWidth <= ShelfTab.ActualWidth + 0.5;
        }
        OpenShelfMenu(F("praia.png"), _shelfCards[F("praia.png")].card);
        await ShotAsync(folder, "p1_menu", 500);
        var grid = (Panel)((Grid)((StackPanel)_shelfMenu!.Child).Children[1]).Children[0];
        Click(grid.Children[^1]);
        await ShotAsync(folder, "p2_notas", 500);
        Check("•••: voltar, nota nova e as 3 últimas, dentro da prateleira", Rows().Count == 5 && Fits(), $"{string.Join(", ", Rows().Select(Name))} · {Canvas.GetTop(_shelfMenu):0}+{_shelfMenu.ActualHeight:0} de {ShelfTab.ActualHeight:0}");
        Click(Rows()[0]);
        await Task.Delay(300);
        Check("a seta volta ao menu", _shelfMenu?.Child is StackPanel { Children: [_, Grid] });
        OpenShelfNotes(_shelfMenuPaths);
        await Task.Delay(300);
        Click(Rows()[2]);
        var pic = MarkdownLite.ParseDoc(Read("Ideias")).SelectMany(l => l.Images).ToList();
        Check("foto no fim da nota", Read("Ideias").StartsWith("começo\n![") && File.Exists(NotePictures.Resolve(dir, pic[0].Url)!), Read("Ideias"));
        Check("continua na prateleira", _shelf.Count == 4 && File.Exists(F("praia.png")));
        await ShotAsync(folder, "p3_guardado", 300);
        Check("diz onde foi, com Abrir", _shelfNoteText.Text.Contains("Ideias") && _shelfNoteUndo.Text == Loc.T("notes.kept.open") && _shelfNoteUndo.IsVisible, _shelfNoteText.Text);
        ShowShelfNote("x", () => { });
        Check("outras ações seguem com Desfazer", _shelfNoteUndo.Text == Loc.T("sa.undo"));
        HideShelfNote();

        // several marked: from the bottom row
        _shelfSel.MarkAll();
        UpdateShelfActs();
        await ShotAsync(folder, "p4_marcados", 400);
        Click(_shelfActs.Children.OfType<Border>().First(b => (string?)b.ToolTip == Loc.T("notes.keep.in")));
        await Task.Delay(300);
        Click(Rows()[0]);
        string made = Read(Loc.T("notes.new"));
        Check("vários: foto, texto de dentro (.txt e .md) e caminho", made.StartsWith("![](Anexos/praia-2.png)") && made.Contains("\nleite\novos\n# Roteiro\n![](fotos/mapa.png)\n") && made.EndsWith("contrato.pdf"), made);
        Check("a foto do .md vem junto", File.Exists(Path.Combine(dir, "fotos", "mapa.png")));
        Check("a seleção termina", _shelfSel.Marked.Count == 0);
        HideShelfNote();

        // dropped on the Notas icon (the drag's own events, no real mouse)
        var button = _nav[Tab.Notes].button;
        DragEventArgs Drag(RoutedEvent what)
        {
            var e = (DragEventArgs)typeof(DragEventArgs).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)[0]
                .Invoke(new object[] { new DataObject(DataFormats.FileDrop, new[] { F("lista.txt") }), DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy, button, new Point(5, 5) });
            e.RoutedEvent = what;
            button.RaiseEvent(e);
            return e;
        }
        _draggingOut = true;
        double rest = button.TranslatePoint(new Point(), NavBar).X, pill = NavPillX.X;
        LightNotesDrop(true);
        await ShotAsync(folder, "p5_esperando", 700);
        Check("cabe na linha das abas", NavBar.ActualWidth <= ExpandedPanel.ActualWidth - 24, $"{NavBar.ActualWidth:0} de {ExpandedPanel.ActualWidth - 24:0}");
        Check("o destaque da aba acompanha", Math.Abs(NavPillX.X - _nav[Tab.Shelf].button.TranslatePoint(new Point(), NavBar).X) < 1);
        Check("em cima da aba Notas aceita", Drag(DragDrop.DragOverEvent).Effects == DragDropEffects.Copy);
        await ShotAsync(folder, "p5_arrastando", 300);
        Drag(DragDrop.DropEvent);
        _draggingOut = false;
        LightNotesDrop(false);
        await Task.Delay(500);
        Check("soltou: escolhe a nota, dentro da prateleira", _shelfMenu != null && Rows().Count == 4 && Fits(), _shelfMenu == null ? "sem menu" : string.Join(", ", Rows().Select(Name)));
        await ShotAsync(folder, "p6_solto", 100);
        Check("as abas voltam ao normal", button.Effect == null && button.RenderTransform is not ScaleTransform && _notesDropLabel.ActualWidth == 0 && _nav[Tab.Home].button.Opacity == 1 && NavPill.Opacity == 1
            && Math.Abs(button.TranslatePoint(new Point(), NavBar).X - rest) < 1 && Math.Abs(NavPillX.X - pill) < 1);
        Click(Rows().First(r => Name(r) == "Reunião" || Name(r) == "Compras da semana"));
        Check("o texto entrou", new[] { "Reunião", "Compras da semana" }.Any(n => Read(n) == "começo\nleite\novos"));
        Check("sem arrasto da prateleira, a ilha cuida", Drag(DragDrop.DragOverEvent).Handled && button.RenderTransform is not ScaleTransform);
        _dragOver = false;

        // standing on a side: the tabs are a column, so a round button without the words
        var place0 = S.Place;
        S.Place = IslandPlace.Left;
        ApplySettings();
        await Task.Delay(2500);
        _draggingOut = true;
        LightNotesDrop(true);
        OverNotesDrop(true, false);
        await ShotAsync(folder, "p7_lado", 800);
        Check("de lado: sem as palavras", _notesDropLabel.ActualWidth == 0 && button.Effect != null, $"aba {_tab}, de lado {OnSide}");
        _draggingOut = false;
        LightNotesDrop(false);
        S.Place = place0;
        Note(fails == 0 ? "TUDO OK" : $"{fails} erro(s)");
    }
}
#endif
