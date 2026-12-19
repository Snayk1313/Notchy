using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Notchy;

/// <summary>Notchy Notas' options: a category here, and the same rows in the panel beside the note in the notes window.</summary>
public sealed partial class SettingsWindow
{
    /// <summary>Whose window the rows are in, when it isn't this one (the notes window's panel).</summary>
    private readonly Window? _host;

    /// <summary>Never shown: it only makes rows for <paramref name="host"/>, narrow (the wide controls go under their texts).</summary>
    private SettingsWindow(Window host)
    {
        _host = host;
        _scroll = new ScrollViewer();
        _accent = Categories.First(c => c.Key == "notes").Color;
    }

    private bool Narrow => _host != null;

    /// <summary>The rows for the notes window's panel; <paramref name="done"/> when they're put away (a shortcut being recorded stops).</summary>
    internal static StackPanel NotesPanel(Window host, out Action done)
    {
        var rows = new SettingsWindow(host);
        var p = new StackPanel();
        rows.NotesRows(p);
        done = rows.Close;
        return p;
    }

    /// <summary>What these rows show: the category and the panel can both be open, and each is made again when the other changed something.</summary>
    internal static string NotesState => string.Join("|", S.NotesTyping, S.NotesTypingVolume, S.NotesSpell, S.NotesAutocorrect, S.NotesZoom, S.NotesWrap, S.NotesScale, S.NotesQuickHotkey, NotesStore.Folder);
    private string _notesState = "";

    private StackPanel NotesPage()
    {
        var p = Page("notes");
        NotesRows(p);
        _notesState = NotesState;
        Activated -= NotesChanged;
        Activated += NotesChanged;
        return p;
    }

    private void NotesChanged(object? sender, EventArgs e)
    {
        if (_page == "notes" && !Searching && _notesState != NotesState) ShowPage("notes", animate: false);
    }

    private void NotesRows(StackPanel p)
    {
        var sound = Section(p, Loc.T("s.sec.no.sound"));
        Row(sound, Loc.T("s.no.typing"), Loc.T("s.no.typing.d"), Toggle(S.NotesTyping, v => S.NotesTyping = v));
        Row(sound, Loc.T("s.no.typingvol"), Loc.T("s.no.typingvol.d"), Slider(S.NotesTypingVolume, 0, 100, v => S.NotesTypingVolume = v, "%", () => TypingSound.Play(TypeKey.Letter)), below: Narrow);

        var writing = Section(p, Loc.T("s.sec.no.writing"));
        Row(writing, Loc.T("s.no.spell"), Loc.T("s.no.spell.d"), Toggle(S.NotesSpell, v => { S.NotesSpell = v; NotesWindow.Current?.ApplySpell(); }));
        Row(writing, Loc.T("s.no.auto"), Loc.T("s.no.auto.d"), Toggle(S.NotesAutocorrect, v => S.NotesAutocorrect = v));
        Row(writing, Loc.T("s.no.zoom"), Loc.T("s.no.zoom.d"),
            Segmented(NotesWindow.Zooms.Select(z => (z, $"{z * 100:0}%")), S.NotesZoom, v => { S.NotesZoom = v; NotesWindow.Current?.Zoom(v); }), below: Narrow);
        Row(writing, Loc.T("s.no.wrap"), Loc.T("s.no.wrap.d"), Toggle(S.NotesWrap, v => { S.NotesWrap = v; NotesWindow.Current?.SetWrap(v); }));

        var window = Section(p, Loc.T("s.sec.no.window"));
        Row(window, Loc.T("s.no.scale"), Loc.T("s.no.scale.d"),
            Segmented(NotesWindow.Scales.Select(s => (s, $"{s * 100:0}%")), S.NotesScale, v => { S.NotesScale = v; NotesWindow.Current?.SetScale(v); }), below: Narrow);
        ShortcutRow(window, QuickNoteShortcut(), stacked: Narrow);

        var files = Section(p, Loc.T("s.sec.no.files"));
        FolderRow(files);
        Row(files, Loc.T("s.fi.notes"), Loc.T("s.fi.notes.d"), ActionButton(Loc.T("s.fi.notes.b"), NotesSend.OpenDefaultApps), below: Narrow);
    }

    /// <summary>The folder the notes were in before another was chosen: while some are still there, they're offered to be brought along.</summary>
    private static string? _notesLeft;

    private void FolderRow(StackPanel section)
    {
        var buttons = new WrapPanel();
        TextBlock desc = null!;
        Button bring = null!;
        void Show(string? problem = null)
        {
            string? from = _notesLeft != null && !NotesStore.SameFolder(_notesLeft, NotesStore.Folder) ? _notesLeft : null;
            int left = from == null ? 0 : NotesStore.List(from).Count;
            desc.Text = NotesStore.Folder + (problem != null ? "\n" + problem : left > 0 ? "\n" + Loc.F("s.no.folder.left", left, from!) : "");
            desc.Foreground = problem != null ? new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x7A)) : Dim(0x80);
            bring.Visibility = left > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        var pick = ActionButton(Loc.T("s.cap.folder.pick"), () =>
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = NotesStore.Folder, UseDescriptionForTitle = true, Description = Loc.T("s.no.folder") };
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK || NotesStore.SameFolder(dlg.SelectedPath, NotesStore.Folder)) return;
            string before = NotesStore.Folder;
            string? problem = Island?.UseNotesFolder(dlg.SelectedPath);
            if (problem == null) _notesLeft = before;
            Show(problem);
        }, primary: true);
        if (Narrow) pick.Margin = new Thickness(0);
        buttons.Children.Add(pick);
        buttons.Children.Add(ActionButton(Loc.T("s.cap.folder.open"), () =>
        {
            try
            {
                Directory.CreateDirectory(NotesStore.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(NotesStore.Folder) { UseShellExecute = true });
            }
            catch (Exception ex) { App.Log(ex); }
        }));
        bring = ActionButton(Loc.T("s.no.folder.bring"), () => Show(_notesLeft is { } from ? Island?.UseNotesFolder(NotesStore.Folder, bringFrom: from) : null));
        buttons.Children.Add(bring);
        desc = Row(section, Loc.T("s.no.folder"), " ", buttons, below: Narrow);
        Show();
    }

    /// <summary>The row called <paramref name="title"/> is brought into view, with an outline that lights up and fades out.</summary>
    internal static void Spotlight(StackPanel page, string title, Color color)
    {
        var row = page.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>().SelectMany(s => s.Children.OfType<Grid>())
            .FirstOrDefault(g => Equals(g.Tag, new GlideKey("row:" + title)));
        if (row == null) return;
        row.BringIntoView();
        var ring = new Border
        {
            Margin = new Thickness(-10, -6, -10, -6), CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1.5), IsHitTestVisible = false, Opacity = 0,
            BorderBrush = new SolidColorBrush(color), Background = new SolidColorBrush(Color.FromArgb(0x1C, color.R, color.G, color.B)),
        };
        Grid.SetColumnSpan(ring, 2);
        Grid.SetRowSpan(ring, Math.Max(1, row.RowDefinitions.Count));
        row.Children.Insert(0, ring);
        var light = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(260) };
        foreach (var (at, to) in new[] { (0, 0.0), (220, 1), (1900, 1), (2600, 0) }) light.KeyFrames.Add(new LinearDoubleKeyFrame(to, TimeSpan.FromMilliseconds(at)));
        light.Completed += (_, _) => row.Children.Remove(ring);
        ring.BeginAnimation(OpacityProperty, light);
    }
}
