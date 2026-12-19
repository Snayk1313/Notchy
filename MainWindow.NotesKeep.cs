using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Notchy;

/// <summary>"Guardar em uma nota": something copied or a capture goes to a new note, or to the end of one of the last ones.</summary>
public partial class MainWindow
{
    private Grid? _clipMenu;       // over the tab while a note is being chosen (a click outside the menu closes it)
    private Border? _clipMenuRow;

    /// <summary>
    /// Adds to the end of <paramref name="path"/> (null: a new note, called <paramref name="title"/>) what <paramref name="made"/> returns; it gets the notes folder, to put pictures in.
    /// Returns the note's path, or null when it couldn't be written (nothing is lost from the note then).
    /// </summary>
    private string? KeepInNote(string? path, Func<string, string> made, string? title = null)
    {
        string? created = null;
        try
        {
            if (path != null && !NoteIsFree(path)) return null;
            string folder = NotesStore.Folder;
            Directory.CreateDirectory(folder);
            string add = made(folder).Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
            var file = NoteFile.Load(path ?? (created = NotesStore.Create(title ?? Loc.T("notes.new"))));
            string had = file.Text.TrimEnd('\n');
            if (had.Length + add.Length > NoteFile.MaxEditBytes / 2) throw new IOException("Guardar em uma nota: grande demais para continuar editável");
            file.Save(had.Length == 0 ? add : had + "\n" + add);
            if (_tab == Tab.Notes) ShowNotes();
            NotesWindow.Current?.CheckDisk();
            return file.Path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            if (created != null) try { File.Delete(created); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); }
            return null;
        }
    }

    /// <summary>About to be written from outside its editors: if it's open somewhere with something not saved yet, that goes first (false: stuck, nothing may be written over it).</summary>
    private bool NoteIsFree(string path)
    {
        if (_noteFile != null && NotesStore.SamePath(_noteFile.Path, path))
        {
            FlushNote();
            if (_noteDirty) return false;
        }
        return NotesWindow.Current?.SaveNow(path) != false;
    }

    /// <summary>A copied thing as note text: pictures (and picture files) go to the note's "Anexos"; other files, their paths.</summary>
    private static string ClipAsNote(ClipItem x, string folder) => x.Kind switch
    {
        ClipKind.Image => $"![]({NotePictures.Save(folder, File.ReadAllBytes(x.ImagePath))})",
        ClipKind.Files => string.Join("\n", x.Files.Select(f => IsPictureFile(f) ? $"![]({NotePictures.Import(folder, f)})" : f)),
        _ => x.Text,
    };

    private static bool IsPictureFile(string f) => NotePictures.IsPicture(f) && File.Exists(f);

    // ---------------------------------------------------------------- Copiados

    private void OpenClipNotes(ClipItem x, Border row, FrameworkElement button, TextBlock sub, string normal)
    {
        CloseClipMenu();
        bool pictures = x.Kind == ClipKind.Image || x.Kind == ClipKind.Files && x.Files.Any(IsPictureFile);
        var panel = NotesMenu.Panel(NotesMenu.Keep(pictures, path =>
        {
            CloseClipMenu();
            ShowClipKept(KeepInNote(path, folder => ClipAsNote(x, folder)), sub, normal);
        }));
        panel.Margin = new Thickness(0);
        panel.HorizontalAlignment = HorizontalAlignment.Left;
        panel.VerticalAlignment = VerticalAlignment.Top;
        panel.MouseLeftButtonUp += (_, e) => e.Handled = true;
        _clipMenuRow = row;
        _clipMenu = new Grid { Background = Brushes.Transparent, Children = { panel } };
        _clipMenu.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseClipMenu(); };
        _clipMenu.PreviewMouseWheel += (_, e) => { e.Handled = true; CloseClipMenu(); };
        _clipMenu.IsVisibleChanged += (_, e) => { if (!(bool)e.NewValue) CloseClipMenu(); }; // (the island closed)
        Grid.SetRowSpan(_clipMenu, 3);
        // beside the button, as high as it fits: under it, the last rows' menu would leave the island
        panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var at = button.TranslatePoint(new Point(0, 0), ClipTab);
        panel.Margin = new Thickness(Math.Max(0, at.X - panel.DesiredSize.Width - 4), Math.Clamp(at.Y - 6, 0, Math.Max(0, ClipTab.ActualHeight - panel.DesiredSize.Height)), 0, 0);
        ClipTab.Children.Add(_clipMenu);
        NotesMenu.Arrive(panel);
    }

    private void CloseClipMenu()
    {
        if (_clipMenu is not { } menu) return;
        _clipMenu = null;
        var row = _clipMenuRow;
        _clipMenuRow = null;
        ClipTab.Children.Remove(menu);
        if (row is { IsMouseOver: false }) MarkClipSel(scroll: false);
    }

    /// <summary>The row says where it went, with "Abrir", for a moment.</summary>
    private void ShowClipKept(string? path, TextBlock sub, string normal)
    {
        sub.Inlines.Clear();
        if (path == null) sub.Text = Loc.T("notes.keep.failed");
        else
        {
            string title = Path.GetFileNameWithoutExtension(path);
            sub.Inlines.Add(new Run("✓ " + Loc.F("notes.kept", title.Length > 28 ? title[..27].TrimEnd() + "…" : title) + " · "));
            var open = new Run(Loc.T("notes.kept.open")) { TextDecorations = TextDecorations.Underline, Cursor = Cursors.Hand };
            open.MouseLeftButtonUp += (_, e) => { e.Handled = true; SoundService.Play(Sfx.Click); OpenInNotesWindow(new[] { path }); };
            sub.Inlines.Add(open);
            FaceReact(Mood.Happy, 1.4);
            GlowOutline(NotesColor);
        }
        sub.Foreground = NotesMenu.Pink;
        var shown = sub.Inlines.FirstInline;
        var back = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        back.Tick += (_, _) =>
        {
            back.Stop();
            if (sub.Inlines.FirstInline != shown) return; // (it says something else by now)
            sub.Text = normal;
            sub.Foreground = White(0x80);
        };
        back.Start();
    }

    // ---------------------------------------------------------------- Prateleira

    /// <summary>A file as note text: a picture as a picture, a .txt or .md as what's written in it, anything else as its path.</summary>
    private static string FileAsNote(string f, string folder)
    {
        if (IsPictureFile(f)) return $"![]({NotePictures.Import(folder, f)})";
        if (!File.Exists(f) || !NotesStore.IsNote(f) || new FileInfo(f).Length > NoteFile.MaxEditBytes / 2 || !NoteFile.IsText(f)) return f;
        string text = NoteFile.Load(f).Text;
        NotePictures.CopyUsed(text, Path.GetDirectoryName(Path.GetFullPath(f))!, folder);
        return text;
    }

    /// <summary>The notes to choose from, over the shelf: where its ••• menu is open (with a way back to it), or above <paramref name="by"/>.</summary>
    private void OpenShelfNotes(List<string> paths, FrameworkElement? by = null)
    {
        var from = by == null ? _shelfMenu : null;
        double x = from != null ? Canvas.GetLeft(from) : by!.TranslatePoint(new Point(by.ActualWidth / 2 - 110, 0), ShelfTab).X;
        double y = from != null ? Canvas.GetTop(from) : double.PositiveInfinity;
        CloseShelfMenu();
        var list = NotesMenu.Keep(paths.Any(IsPictureFile), note =>
        {
            CloseShelfMenu();
            ShowShelfKept(KeepInNote(note, folder => string.Join("\n", paths.Select(p => FileAsNote(p, folder).TrimEnd('\r', '\n')))));
        });
        if (from != null && _shelfCards.TryGetValue(paths[0], out var of))
            list.Children.Insert(0, NotesMenu.Item("\uE76B", Loc.T("notes.keep.in"), null, () => OpenShelfMenu(paths[0], of.card), on: true));
        var panel = NotesMenu.Panel(list);
        panel.Margin = new Thickness(0);
        BlurShelfFiles(true);
        _shelfMenuPaths = paths;
        _shelfMenu = panel;
        _shelfLayer.Children.Add(panel);
        panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(panel, Math.Clamp(x, 0, Math.Max(0, ShelfTab.ActualWidth - panel.DesiredSize.Width)));
        Canvas.SetTop(panel, Math.Clamp(y, 0, Math.Max(0, ShelfTab.ActualHeight - panel.DesiredSize.Height)));
        NotesMenu.Arrive(panel);
    }

    private void ShowShelfKept(string? path)
    {
        if (path == null) { ShowShelfNote(Loc.T("notes.keep.failed"), null, error: true); return; }
        _shelfSel.Reset();
        ShowShelfNote(Loc.F("notes.kept", Path.GetFileNameWithoutExtension(path)), () => OpenInNotesWindow(new[] { path }), button: Loc.T("notes.kept.open"));
        _shelfNoteText.Foreground = NotesMenu.Pink;
        FaceReact(Mood.Happy, 1.4);
        GlowOutline(NotesColor);
    }

    /// <summary>A file of the shelf dropped on the Notas tab's icon: the notes open above it.</summary>
    private void InitNotesDrop()
    {
        var button = _nav[Tab.Notes].button;
        button.AllowDrop = true;
        button.HorizontalAlignment = HorizontalAlignment.Center; // (in the column of tabs: round, not as wide as the column)
        button.RenderTransformOrigin = new Point(0.5, 0.5);
        _notesDropLabel = new Border // (the gap goes on the words: closed, it takes no room at all)
        {
            Width = 0, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0) }
        };
        ((Panel)_navContent[Tab.Notes]).Children.Add(_notesDropLabel);
        void Over(object _, DragEventArgs e)
        {
            if (!ShelfDragging) return; // (from outside: the island's own way)
            e.Handled = true;
            e.Effects = DragDropEffects.Copy;
            if (button.RenderTransform is not ScaleTransform) OverNotesDrop(true, true);
        }
        button.DragEnter += Over;
        button.DragOver += Over;
        button.DragLeave += (_, _) => { if (ShelfDragging) OverNotesDrop(true, false); };
        button.Drop += (_, e) =>
        {
            if (!ShelfDragging || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            e.Handled = true;
            // (once the drag is over: it still holds the mouse here)
            Dispatcher.BeginInvoke(() => { if (_tab == Tab.Shelf && _state == IslandState.Expanded) OpenShelfNotes(files.ToList(), button); }, DispatcherPriority.Background);
        };
    }

    private bool ShelfDragging => _draggingOut && _tab == Tab.Shelf;

    private Border _notesDropLabel = null!;

    /// <summary>While a file of the shelf is being dragged, the Notas icon is a pulsing "Guardar aqui" button (a round one on the sides) and the other tabs fade.</summary>
    private void LightNotesDrop(bool on)
    {
        var time = TimeSpan.FromMilliseconds(Dur(300));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        // (with no "To" it goes back to the value it had)
        void Fade(UIElement e) => e.BeginAnimation(OpacityProperty, new DoubleAnimation { To = on ? 0.3 : null, Duration = time, FillBehavior = on ? FillBehavior.HoldEnd : FillBehavior.Stop });
        void Pad(Button b, Thickness to) => b.BeginAnimation(PaddingProperty, new ThicknessAnimation { To = on ? to : null, Duration = time, EasingFunction = ease, FillBehavior = on ? FillBehavior.HoldEnd : FillBehavior.Stop });

        var notes = _nav[Tab.Notes].button;
        foreach (var (button, _) in _nav.Values)
        {
            if (button == notes) continue;
            Fade(button);
            if (!OnSide || !on) Pad(button, new Thickness(6.5, 5, 6.5, 5)); // (closer together: the wider button fits)
        }
        Fade(NavPill);
        Pad(notes, OnSide ? new Thickness(5, 5.5, 5, 5.5) : new Thickness(11, 6, 11, 6));
        notes.BorderBrush = Br(NotesColor);
        notes.BorderThickness = new Thickness(on ? 1.5 : 0);
        var label = _notesDropLabel;
        if (!on || !OnSide)
        {
            ((TextBlock)label.Child).Text = Loc.T("notes.keep.here");
            label.BeginAnimation(WidthProperty, null);
            label.Width = double.NaN;
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double full = label.DesiredSize.Width;
            label.Width = 0;
            label.BeginAnimation(WidthProperty, new DoubleAnimation(on ? 0 : label.ActualWidth, on ? full : 0, time) { EasingFunction = ease });
            MoveNavPill(true); // (the tabs make room: the highlight rides along)
        }
        if (on)
        {
            var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = NotesColor, ShadowDepth = 0, BlurRadius = 16 };
            glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(Dur(750)))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
            notes.Effect = glow;
        }
        else notes.Effect = null;
        OverNotesDrop(on, false);
        if (!on) HideShelfNote();
        else if (_shelfActs.Visibility != Visibility.Visible)
        {
            ShowShelfNote("", null);
            _shelfNoteTimer?.Stop();
            _shelfNoteText.Text = Loc.T("notes.keep.drop");
            _shelfNoteText.Foreground = NotesMenu.Pink;
        }
    }

    /// <summary>The button's colours: see-through while it waits, all pink with the file over it.</summary>
    private void OverNotesDrop(bool on, bool over)
    {
        var button = _nav[Tab.Notes].button;
        button.Background = !on ? Brushes.Transparent : over ? Br(NotesColor) : Br(WithAlpha(NotesColor, 0x38));
        button.Foreground = !on ? (_tab == Tab.Notes ? Br(TabColor(Tab.Notes)) : White(0x8C)) : over ? Br(Color.FromRgb(0x2A, 0x0B, 0x33)) : Brushes.White;
        button.RenderTransform = over ? new ScaleTransform(1.08, 1.08) : null;
    }

    // ---------------------------------------------------------------- capture

    private void KeepShot(BitmapSource picture, string? to)
    {
        string? note = KeepInNote(to, folder =>
        {
            using var png = new MemoryStream();
            var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
            encoder.Save(png);
            return $"![]({NotePictures.Save(folder, png.ToArray())})";
        });
        // it couldn't be kept: the card offers copying and saving, so the capture isn't lost
        if (note == null) ShowShotNotice(picture, Loc.T("notes.keep.failed"), TempFile(picture), CaptureAction.Note);
        else
        {
            ShowShotNotice(picture, Loc.F("notes.kept", Path.GetFileNameWithoutExtension(note)), null, CaptureAction.Note, note);
            GlowOutline(NotesColor);
        }
    }
}
