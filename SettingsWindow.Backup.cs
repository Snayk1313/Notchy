using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

// Sobre → Backup (option A, chosen 30/11/2026): Exportar opens the groups to tick right there and then asks where to save;
// Importar reads the file and shows, group by group, what would change before applying; after applying, Desfazer.
public sealed partial class SettingsWindow
{
    private const string IconUp = "", IconDown = "";
    private bool _bkExporting;
    private HashSet<string> _bkTicks = SettingsBackup.Groups.Where(g => g.OnByDefault).Select(g => g.Key).ToHashSet();
    private SettingsBackup.Loaded? _bkFile;
    private HashSet<string> _bkApply = new(), _bkOpen = new();
    private string? _bkExportNote, _bkImportNote;
    private int _bkDone = -1; // options changed by the last import (-1: none to undo)
    private readonly List<(string path, byte[] data)> _bkNotes = new(); // (the notes and pictures it brought)
    private bool _bkNotesFailed;
    private int _bkTagged; // (notes that got their tag back)

    private void BackupSection(StackPanel page)
    {
        var sec = Section(page, Loc.T("s.sec.backup"));
        var exp = Row(sec, Loc.T("bk.export"), _bkExportNote ?? Loc.T("bk.export.d"), ActionButton(Loc.T("bk.export.b"), () =>
        {
            _bkExporting = !_bkExporting;
            _bkExportNote = null;
            Rebuild();
        }, icon: IconUp));
        if (_bkExportNote != null) exp.Foreground = new SolidColorBrush(HappyGreen);
        if (_bkExporting) sec.Children.Add(ExportPanel());

        var imp = Row(sec, Loc.T("bk.import"), _bkImportNote ?? Loc.T("bk.import.d"), ActionButton(Loc.T("bk.import.b"), PickImport, icon: IconDown));
        if (_bkImportNote != null) imp.Foreground = new SolidColorBrush(_bkImportGood ? HappyGreen : Color.FromRgb(0xFF, 0xB0, 0xB0));
        if (_bkFile != null) sec.Children.Add(ImportPanel(_bkFile));
        else if (_bkDone >= 0) sec.Children.Add(DoneStrip());
    }

    /// <summary>A group to tick: a little box, its name and what's in it.</summary>
    private Border TickTile(string title, string desc, bool on, bool enabled, Action<bool> set, string? right = null, Action? open = null)
    {
        var check = new TextBlock { Text = "✓", FontSize = 10.5, FontWeight = FontWeights.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1, 0, 0) };
        var box = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1.5), Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Top, Child = check, Cursor = Cursors.Hand };
        var texts = new StackPanel();
        texts.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold });
        if (desc.Length > 0) texts.Children.Add(new TextBlock { Text = desc, FontSize = 11, Foreground = Dim(0x80), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(box);
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);
        if (right != null)
        {
            var r = new TextBlock { Text = right, FontSize = 11.5, Foreground = Dim(0x90), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            Grid.SetColumn(r, 2);
            g.Children.Add(r);
        }
        var tile = new Border { CornerRadius = new CornerRadius(10), Background = Dim(0x0A), Padding = new Thickness(11, 8, 11, 8), Child = g, Cursor = enabled ? Cursors.Hand : Cursors.Arrow };
        void Paint()
        {
            box.Background = on ? new SolidColorBrush(_accent) : Brushes.Transparent;
            box.BorderBrush = on ? new SolidColorBrush(_accent) : Dim(0x55);
            check.Foreground = new SolidColorBrush(on ? Ink : Colors.Transparent);
            tile.Opacity = !enabled ? 0.4 : on ? 1 : 0.65;
        }
        Paint();
        if (enabled)
        {
            tile.MouseEnter += (_, _) => tile.Background = Dim(0x14);
            tile.MouseLeave += (_, _) => tile.Background = Dim(0x0A);
            // the box ticks; the rest of the tile opens the group when it can (Importar), else ticks too
            box.MouseLeftButtonUp += (_, e) => { e.Handled = true; on = !on; Paint(); set(on); };
            tile.MouseLeftButtonUp += (_, _) =>
            {
                if (open != null) { open(); return; }
                on = !on;
                Paint();
                set(on);
            };
        }
        return tile;
    }

    private static UIElement Buttons(params UIElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var i in items) row.Children.Add(i);
        return row;
    }

    private UIElement LockLine() => new TextBlock
    {
        Text = "🔒  " + Loc.T("bk.lock"), FontSize = 11.5, Foreground = Dim(0x8C), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 12, 0, 0)
    };

    private UIElement ExportPanel()
    {
        var grid = new UniformGrid { Columns = 2 };
        foreach (var g in SettingsBackup.Groups)
        {
            var tile = TickTile(Loc.T("bk.g." + g.Key), Loc.T("bk.g." + g.Key + ".d"), _bkTicks.Contains(g.Key), true, on => { if (on) _bkTicks.Add(g.Key); else _bkTicks.Remove(g.Key); });
            tile.Margin = new Thickness(0, 0, 8, 8);
            grid.Children.Add(tile);
        }
        var panel = new StackPanel { Margin = new Thickness(16, 0, 8, 14), Tag = new GlideKey("bk:export") };
        panel.Children.Add(grid);
        panel.Children.Add(LockLine());
        panel.Children.Add(Buttons(ActionButton(Loc.T("gen.cancel"), () => { _bkExporting = false; Rebuild(); }), ActionButton(Loc.T("bk.save"), SaveExport, primary: true)));
        return panel;
    }

    private void SaveExport()
    {
        if (_bkTicks.Count == 0) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"Notchy-config-{DateTime.Now:dd-MM-yyyy}{SettingsBackup.Extension}",
            DefaultExt = SettingsBackup.Extension,
            Filter = $"{Loc.T("bk.filter")} (*{SettingsBackup.Extension})|*{SettingsBackup.Extension}",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (_bkTicks.Contains(SettingsBackup.NotesGroup)) Island?.SaveOpenNotes();
            File.WriteAllText(dialog.FileName, SettingsBackup.Export(_bkTicks, S, Island?.AlarmsForBackup ?? new List<Alarm>()));
            _bkExportNote = Loc.F("bk.saved", dialog.FileName);
            _bkExporting = false;
            SoundService.Play(Sfx.Done);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _bkExportNote = null;
            MessageBox.Show(this, Loc.T("bk.savefail"), "Notchy");
        }
        Rebuild();
    }

    private void PickImport()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = $"{Loc.T("bk.filter")} (*{SettingsBackup.Extension})|*{SettingsBackup.Extension};*.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true) return;
        OpenImport(dialog.FileName);
    }

    private void OpenImport(string path)
    {
        _bkDone = -1;
        _bkFile = SettingsBackup.Read(path);
        _bkImportNote = _bkFile == null ? Loc.T("bk.bad") : null;
        _bkImportGood = false;
        _bkOpen.Clear();
        _bkApply = _bkFile == null ? new HashSet<string>() : Changes(_bkFile).Where(c => c.props.Count > 0).Select(c => c.group.Key).ToHashSet();
        Rebuild();
    }

    private List<(SettingsBackup.Group group, List<string> props)> Changes(SettingsBackup.Loaded f) =>
        SettingsBackup.Diff(f, S, Island?.AlarmsForBackup ?? new List<Alarm>());

    private UIElement ImportPanel(SettingsBackup.Loaded f)
    {
        var panel = new StackPanel { Margin = new Thickness(16, 0, 16, 14), Tag = new GlideKey("bk:import") };
        // the file: its name, where and when it was made
        var doc = new Border
        {
            Width = 34, Height = 40, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 12, 0),
            Background = new LinearGradientBrush(Color.FromRgb(0xE5, 0xE8, 0xEF), Color.FromRgb(0xB9, 0xBF, 0xCC), 90),
            Child = new TextBlock { Text = SettingsBackup.Extension, FontSize = 8.5, FontWeight = FontWeights.Black, Foreground = new SolidColorBrush(Ink), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock { Text = f.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        string made = f.Made == default ? "" : f.Made.ToLocalTime().ToString("g", Loc.Culture);
        info.Children.Add(new TextBlock { Text = Loc.F("bk.file.d", f.Version, f.Pc, made).TrimEnd(' ', '·'), FontSize = 11, Foreground = Dim(0x80), Margin = new Thickness(0, 2, 0, 0) });
        var card = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        card.Children.Add(doc);
        card.Children.Add(info);
        panel.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = Dim(0x0A), Padding = new Thickness(10), Child = card });
        panel.Children.Add(new TextBlock { Text = Loc.T("bk.what"), FontSize = 11.5, Foreground = Dim(0x8C), Margin = new Thickness(2, 12, 0, 6) });

        var changes = Changes(f).Where(c => c.props.Count > 0).ToList(); // (groups the file has but that change nothing aren't listed)
        if (changes.Count == 0)
            panel.Children.Add(new TextBlock { Text = Loc.T("bk.same"), FontSize = 12.5, Margin = new Thickness(2, 0, 0, 4) });
        foreach (var (group, props) in changes)
        {
            string key = group.Key;
            bool notes = key == SettingsBackup.NotesGroup;
            string count = notes && !f.Notes.Coming(NotesStore.Folder).pictures ? props.Count == 1 ? Loc.T("bk.notes.one") : Loc.F("bk.notes.n", props.Count)
                : props.Count == 0 ? Loc.T("bk.none") : props.Count == 1 ? Loc.T("bk.one") : Loc.F("bk.n", props.Count);
            bool open = _bkOpen.Contains(key) && props.Count > 0;
            var tile = TickTile(Loc.T("bk.g." + key), notes ? Loc.T("bk.notes.d") : "", _bkApply.Contains(key), props.Count > 0,
                on => { if (on) _bkApply.Add(key); else _bkApply.Remove(key); },
                count + (props.Count > 0 ? (open ? "  ˅" : "  ›") : ""),
                () => { if (!_bkOpen.Remove(key)) _bkOpen.Add(key); Rebuild(); });
            tile.Margin = new Thickness(0, 0, 0, 6);
            panel.Children.Add(tile);
            if (open)
            {
                var names = props.Select(SettingsBackup.Label).Where(n => n != null).Distinct().ToList();
                int hidden = props.Count - Math.Min(names.Count, 6);
                string text = string.Join(", ", names.Take(6)) + (hidden > 0 ? (names.Count > 0 ? ", " : "") + Loc.F("bk.more", hidden) : "");
                panel.Children.Add(new TextBlock { Text = text, FontSize = 11.5, Foreground = Dim(0xA0), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(38, -2, 8, 8) });
            }
        }
        panel.Children.Add(LockLine());
        panel.Children.Add(Buttons(ActionButton(Loc.T("gen.cancel"), () => { _bkFile = null; Rebuild(); }), ActionButton(Loc.T("bk.apply"), ApplyImport, primary: true)));
        return panel;
    }

    private void ApplyImport()
    {
        if (_bkFile == null || _bkApply.Count == 0) return;
        var alarms = Island?.AlarmsForBackup.ToList() ?? new List<Alarm>();
        int changed = Changes(_bkFile).Where(c => _bkApply.Contains(c.group.Key) && c.group.Key != SettingsBackup.NotesGroup).Sum(c => c.props.Count);
        SettingsBackup.KeepForUndo(S, alarms);
        var (next, newAlarms) = SettingsBackup.Apply(_bkFile, _bkApply, S);
        AppSettings.Replace(next);
        if (newAlarms != null) Island?.ReplaceAlarms(newAlarms);
        _bkNotes.Clear();
        _bkNotesFailed = false;
        _bkTagged = 0;
        if (_bkApply.Contains(SettingsBackup.NotesGroup))
        {
            Island?.SaveOpenNotes();
            try { _bkFile.Notes.Bring(NotesStore.Folder, _bkNotes); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); _bkNotesFailed = true; }
            foreach (var (path, tag, color) in _bkFile.Notes.Tagging(NotesStore.Folder)) { NoteTags.Put(path, NoteTags.Named(tag, color)); _bkTagged++; }
            if (_bkTagged > 0) AppSettings.Commit();
            Island?.RefreshNotes();
        }
        _bkFile = null;
        _bkDone = changed;
        SoundService.Play(Sfx.Done);
        AfterSettingsSwap();
    }

    private void UndoImport()
    {
        if (SettingsBackup.ReadUndo() is not { } before) return;
        AppSettings.Replace(before.settings);
        Island?.ReplaceAlarms(before.alarms);
        if (_bkNotes.Count > 0)
        {
            Island?.SaveOpenNotes(); // (written in since: it stays)
            NotesBackup.TakeBack(_bkNotes);
            _bkNotes.Clear();
            Island?.RefreshNotes();
        }
        _bkDone = -1;
        _bkImportNote = "✓ " + Loc.T("bk.undone");
        _bkImportGood = true;
        AfterSettingsSwap();
    }

    private bool _bkImportGood;

    /// <summary>All the settings changed at once: the language and the window follow, like after "Restaurar padrões".</summary>
    private void AfterSettingsSwap()
    {
        Loc.Language = S.Language;
        _lang = S.Language;
        BuildSidebar();
        ShowPage(_page, animate: false);
    }

#if DEBUG
    /// <summary>Snapshot test: the export panel open, or a file read for import (with a group opened). Never applies.</summary>
    internal void TestBackup(bool exporting, string? import = null, string? open = null)
    {
        _bkExporting = exporting;
        _bkFile = null;
        if (import != null) OpenImport(import);
        if (open != null) _bkOpen.Add(open);
        Rebuild();
    }

    internal void TestBackupDone(int n)
    {
        _bkFile = null;
        _bkImportNote = null;
        _bkDone = n;
        Rebuild();
    }
#endif

    private string DoneText()
    {
        int notes = _bkNotes.Count(n => NotesStore.IsNote(n.path));
        var said = new List<string>();
        if (_bkDone > 0 || _bkNotes.Count == 0 && _bkTagged == 0 && !_bkNotesFailed) said.Add(_bkDone == 1 ? Loc.T("bk.done.one") : Loc.F("bk.done", _bkDone));
        if (_bkNotes.Count > 0) said.Add(notes > 0 ? Loc.F("bk.done.notes", notes) : Loc.F("bk.done.pics", _bkNotes.Count));
        if (_bkTagged > 0) said.Add(Loc.F("bk.done.tags", _bkTagged));
        if (_bkNotesFailed) said.Add(Loc.T("bk.done.notesfail"));
        return (_bkNotesFailed ? "" : "✓  ") + string.Join(" ", said);
    }

    private UIElement DoneStrip()
    {
        var row = new DockPanel { Margin = new Thickness(16, 2, 16, 12), Tag = new GlideKey("bk:done") };
        var undo = ActionButton(Loc.T("bk.undo"), UndoImport, icon: "");
        DockPanel.SetDock(undo, Dock.Right);
        row.Children.Add(undo);
        row.Children.Add(new TextBlock
        {
            Text = DoneText(), FontSize = 12, FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(_bkNotesFailed ? Color.FromRgb(0xFF, 0xB0, 0xB0) : HappyGreen), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
        });
        return row;
    }
}
