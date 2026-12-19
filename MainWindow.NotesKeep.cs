using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Notchy;

/// <summary>"Guardar em uma nota": something copied or a capture goes to a new note, or to the end of one of the last ones.</summary>
public partial class MainWindow
{
    private Grid? _clipMenu;       // over the tab while a note is being chosen (a click outside the menu closes it)
    private Border? _clipMenuRow;

    /// <summary>
    /// Adds to the end of <paramref name="path"/> (null: a new note) what <paramref name="made"/> returns; it gets the notes folder, to put pictures in.
    /// Returns the note's path, or null when it couldn't be written (nothing is lost from the note then).
    /// </summary>
    private string? KeepInNote(string? path, Func<string, string> made)
    {
        string? created = null;
        try
        {
            // open somewhere with something not saved yet: that goes first (stuck: nothing is written over it)
            if (path != null && _noteFile != null && NotesStore.SamePath(_noteFile.Path, path))
            {
                FlushNote();
                if (_noteDirty) return null;
            }
            if (path != null && NotesWindow.Current?.SaveNow(path) == false) return null;
            string folder = NotesStore.Folder;
            Directory.CreateDirectory(folder);
            string add = made(folder).Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
            var file = NoteFile.Load(path ?? (created = NotesStore.Create(Loc.T("notes.new"))));
            string had = file.Text.TrimEnd('\n');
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
