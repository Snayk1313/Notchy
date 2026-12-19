using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// Notchy Notas in the island (variation C): the notes on the left, the open note on the right, editable right there.
/// The note saves itself a moment after you stop typing. Files: <see cref="NotesStore"/> / <see cref="NoteFile"/>.
/// </summary>
public partial class MainWindow
{
    private static readonly Color NotesColor = Color.FromRgb(0xF0, 0x8C, 0xFF);
    private static readonly Color SavedGreen = Color.FromRgb(0x5E, 0xD6, 0x7D);

    private Grid _notesTab = null!;
    private StackPanel _notesList = null!;
    private Border _noteHost = null!;
    private TextBox _noteTitle = null!;
    private TextBlock _noteOpenWin = null!;
    private TextBlock _noteMeta = null!, _notePin = null!, _noteStatus = null!, _newNoteText = null!;
    private Border _noteStatusDot = null!;
    /// <summary>The open note's highlight, behind the list: it glides from row to row (<see cref="NotesMotion"/>).</summary>
    private Border _notesSel = null!;
    /// <summary>Title, when and text: they come in from the side the note was picked on.</summary>
    private FrameworkElement[] _noteParts = Array.Empty<FrameworkElement>();
    private NoteEditor? _noteEditor;
    private NoteFile? _noteFile;
    private bool _noteDirty, _noteFailed;
    /// <summary>A note "+ Nova nota" made this time: left empty, it's removed when you go to another one.</summary>
    private string? _noteCreated;
    private readonly DispatcherTimer _noteSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };

    private bool NotesKeepsOpen => IsActive && (_noteEditor?.IsKeyboardFocusWithin == true || _noteTitle?.IsKeyboardFocused == true);

    private void InitNotes()
    {
        _notesTab = new Grid { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, Height = TopPageHeight };
        ((Panel)ClipTab.Parent).Children.Add(_notesTab);
        _notesTab.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(146) });
        _notesTab.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        _notesTab.ColumnDefinitions.Add(new ColumnDefinition());
        _noteSaveTimer.Tick += (_, _) => FlushNote();
        SetNotesHotkey(S.NotesHotkey);
        // text files from outside ("Abrir com", Notchy.exe --notas) open in the window
        _claude.NotesFiles += OpenInNotesWindow;
        if (NotesSend.Pending is { } pending)
        {
            NotesSend.Pending = null;
            Dispatcher.BeginInvoke(() => OpenInNotesWindow(pending), DispatcherPriority.ApplicationIdle);
        }
        // another app taken in front: the note saved and the island back to never taking the keyboard
        Deactivated += (_, _) => { if (_noteEditor?.IsKeyboardFocusWithin == true || _noteTitle.IsKeyboardFocused) LeaveNotes(); };

        // ---- left: the notes, "+ Nova nota" at the bottom
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition());
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _notesList = new StackPanel();
        _notesSel = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x2E, NotesColor.R, NotesColor.G, NotesColor.B)), CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        left.Children.Add(Scroller(new Grid { Children = { _notesSel, _notesList } }));
        _newNoteText = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var add = NoteRow("", _newNoteText, White(0x78));
        NotesMotion.Lift(add, NotesColor, Colors.Transparent, Color.FromArgb(0x26, NotesColor.R, NotesColor.G, NotesColor.B));
        add.MouseLeftButtonUp += (_, e) => { e.Handled = true; SoundService.Play(Sfx.Click); NewNote(); };
        Grid.SetRow(add, 1);
        left.Children.Add(add);
        _notesTab.Children.Add(left);

        // ---- right: the open note
        var card = new Border { CornerRadius = new CornerRadius(14), Background = White(0x12), Padding = new Thickness(14, 9, 12, 7) };
        Grid.SetColumn(card, 2);
        var inside = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            inside.RowDefinitions.Add(new RowDefinition { Height = h });
        _noteTitle = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White, CaretBrush = Br(NotesColor),
            SelectionBrush = Br(NotesColor), FontSize = 14, FontWeight = FontWeights.Bold, Padding = new Thickness(-2, 0, 0, 0), FocusVisualStyle = null,
        };
        MakeTypable(_noteTitle, RenameNote);
        TypingSound.Attach(_noteTitle);
        inside.Children.Add(_noteTitle);
        _notePin = new TextBlock { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10, Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        _notePin.MouseLeftButtonUp += (_, e) => { e.Handled = true; SoundService.Play(Sfx.Click); TogglePin(); };
        _noteMeta = new TextBlock { FontSize = 10, Foreground = White(0x78), VerticalAlignment = VerticalAlignment.Center };
        _noteOpenWin = new TextBlock
        {
            Text = "\uE8A7", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 11, Foreground = White(0x78), Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Padding = new Thickness(6, 2, 0, 2),
        };
        _noteOpenWin.MouseEnter += (_, _) => _noteOpenWin.Foreground = Br(NotesColor);
        _noteOpenWin.MouseLeave += (_, _) => _noteOpenWin.Foreground = White(0x78);
        _noteOpenWin.MouseLeftButtonUp += (_, e) => { e.Handled = true; SoundService.Play(Sfx.Click); OpenNoteInWindow(); };
        DockPanel.SetDock(_noteOpenWin, Dock.Right);
        var meta = new DockPanel { Margin = new Thickness(0, 1, 0, 6), Children = { _noteOpenWin, _notePin, _noteMeta } };
        DockPanel.SetDock(_notePin, Dock.Left);
        Grid.SetRow(meta, 1);
        inside.Children.Add(meta);
        _noteHost = new Border { Margin = new Thickness(-6, 0, 0, 0) }; // (the editor's own inner gap: its text lines up with the title)
        Grid.SetRow(_noteHost, 2);
        inside.Children.Add(_noteHost);
        _noteStatusDot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        _noteStatus = new TextBlock { FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0), Children = { _noteStatusDot, _noteStatus } };
        Grid.SetRow(foot, 3);
        inside.Children.Add(foot);
        card.Child = inside;
        _noteParts = new FrameworkElement[] { _noteTitle, meta, _noteHost };
        _notesTab.Children.Add(card);
        ApplyNotesTexts();
    }

    private KeyboardHook? _notesHook;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "keybd_event")] private static extern void SendKey(byte vk, byte scan, uint flags, UIntPtr extra);

    /// <summary>Notchy Notas' shortcut (Win+Alt+N by default; "" = none), through the keyboard hook like the capture's.</summary>
    public void SetNotesHotkey(string name)
    {
        _notesHook?.Dispose();
        _notesHook = null;
        if (KeyboardHook.Parse(name) is not { } k) return;
        _notesHook = new KeyboardHook((vk, down) =>
        {
            if (vk != k.vk || HeldMods() != k.mods) return false;
            if (down)
                Dispatcher.BeginInvoke(() =>
                {
                    // a key nobody uses, so letting go of Win doesn't open the Start menu (nor Alt an app's menu bar)
                    if ((k.mods & (KeyboardHook.ModWin | KeyboardHook.ModAlt)) != 0) { SendKey(0xE8, 0, 0, UIntPtr.Zero); SendKey(0xE8, 0, 2, UIntPtr.Zero); }
                    OpenNotesFromKeys();
                });
            return true;
        });
    }

    /// <summary>The shortcut: the island opens on Notas with the keyboard at the end of the note (pressed again while writing: closes).</summary>
    internal void OpenNotesFromKeys()
    {
        if (FullscreenHidesIsland) return;
        if (_state == IslandState.Expanded && _tab == Tab.Notes && (_noteEditor?.IsKeyboardFocusWithin == true || _noteTitle.IsKeyboardFocused))
        {
            LeaveNotes();
            Collapse();
            return;
        }
        _clickOpened = true;
        _hoverRequested = false;
        UpdateState();
        if (_tab != Tab.Notes) SelectTab(Tab.Notes, animate: false);
        if (_hwnd != IntPtr.Zero)
        {
            Native.SetActivatable(_hwnd, true);
            Native.FocusWindow(_hwnd); // (over Explorer, Activate alone is refused and the keys stay there)
        }
        Activate();
        _noteEditor?.FocusEnd();
    }

    /// <summary>Files for the Notchy Notas window, each in turn (the last stays open, all go to "Arquivos recentes"); none: the window.</summary>
    internal void OpenInNotesWindow(string[] files)
    {
        if (_tab == Tab.Notes) LeaveNotes();
        if (files.Length == 0) { NotesWindow.Open(); return; }
        foreach (var f in files) NotesWindow.Open(f);
    }

    /// <summary>"Abrir na janela": the note goes on in the Notchy Notas window (saved first; the island gives the keyboard back).</summary>
    private void OpenNoteInWindow()
    {
        FlushNote();
        string? path = _noteFile != null && File.Exists(_noteFile.Path) ? _noteFile.Path : null;
        _noteCreated = null; // (the window has it now: not removed from here even if still empty)
        LeaveNotes();
        NotesWindow.Open(path);
    }

    private void ApplyNotesTexts()
    {
        _noteOpenWin.ToolTip = Loc.T("notes.openwin");
        _newNoteText.Text = Loc.T("notes.new");
        UpdateNoteStatus();
        UpdateNoteMeta();
    }

    /// <summary>A row of the left column: a small icon and a name.</summary>
    private Border NoteRow(string glyph, TextBlock text, Brush ink)
    {
        var icon = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10, Foreground = ink, Width = 16, VerticalAlignment = VerticalAlignment.Center };
        if (text.ReadLocalValue(TextBlock.ForegroundProperty) == DependencyProperty.UnsetValue) text.Foreground = ink;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        var row = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 6, 8, 6), Margin = new Thickness(0, 0, 0, 2), Cursor = Cursors.Hand, Background = Brushes.Transparent,
            Child = new DockPanel { Children = { icon, text } },
        };
        DockPanel.SetDock(icon, Dock.Left);
        return row;
    }

    /// <summary>The tab is shown: the note it had (read again if something else changed it), or the first one.</summary>
    private void ShowNotes()
    {
        if (_noteFile == null) OpenNote(null);
        else if (!_noteDirty && _noteFile.ChangedOnDisk()) OpenNote(_noteFile.Path, keepCreated: true);
        else RenderNotesList();
    }

    /// <summary>
    /// The notes are kept in <paramref name="folder"/> from now on; with <paramref name="bringFrom"/>, the ones there are moved to it. What's open is
    /// saved first and opened again after. Returns what went wrong, for the settings to say (null: nothing).
    /// </summary>
    internal string? UseNotesFolder(string folder, string? bringFrom = null)
    {
        FlushNote();
        var window = NotesWindow.Current;
        if (_noteDirty || window?.LeaveForFolder() == false) return Loc.T("s.no.folder.unsaved");
        string before = NotesStore.Folder;
        string? inIsland = _noteFile?.Path, inWindow = window?.OpenPath, problem = null;
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // (one that can't be written would lose the next note)
            Directory.CreateDirectory(folder);
            string probe = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(probe, Array.Empty<byte>());
            File.Delete(probe);
            if (bringFrom != null)
            {
                int had = NotesStore.List(bringFrom).Count;
                if (NotesStore.Bring(bringFrom, folder) is not { } done) problem = Loc.T("s.no.folder.clash");
                else
                {
                    moved = done;
                    if (done.Count < had) problem = Loc.F("s.no.folder.some", had - done.Count);
                }
            }
            NotesStore.Choose(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            problem = Loc.T("s.no.folder.failed");
        }
        S.NotesPinned = S.NotesPinned.Select(p => moved.GetValueOrDefault(p, p)).ToList();
        S.NotesRecent = S.NotesRecent.Select(p => moved.GetValueOrDefault(p, p)).ToList();
        CommitNotesSettings();
        // a note left in the old folder gives its place to one of the new; a file from elsewhere stays open
        string? After(string path) => moved.TryGetValue(path, out var to) ? to
            : Path.GetDirectoryName(path) is { } dir && NotesStore.SameFolder(dir, before) && !NotesStore.SameFolder(before, NotesStore.Folder) ? null : path;
        if (inIsland != null) OpenNote(After(inIsland));
        if (inWindow != null) window!.OpenFile(After(inWindow));
        return problem;
    }

    /// <summary>Leaving the tab (or the island closing): the note saved and the keyboard given back.</summary>
    private void LeaveNotes()
    {
        NotePeek.Drop(_notesTab);
        FlushNote();
        if (_noteEditor?.IsKeyboardFocusWithin == true || _noteTitle.IsKeyboardFocused)
        {
            Keyboard.ClearFocus();
            if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, false);
        }
    }

    /// <summary>Opens a note in the card; null = the first pinned one, else the newest, else a new empty one (made on the first letter).</summary>
    private void OpenNote(string? path, bool keepCreated = false)
    {
        LeaveNote();
        DropEmptyCreated(except: keepCreated ? path : null);
        if (path == null)
        {
            var all = NotesStore.List();
            path = S.NotesPinned.FirstOrDefault(p => File.Exists(p) && NotesStore.Has(p)) ?? all.FirstOrDefault()?.Path;
        }
        NoteFile file;
        try { file = path != null && File.Exists(path) ? NoteFile.Load(path) : NoteFile.Empty(NotesStore.FreeName(NotesStore.Folder, Loc.T("notes.new"), ".md")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            file = NoteFile.Empty(NotesStore.FreeName(NotesStore.Folder, Loc.T("notes.new"), ".md"));
        }
        // the text comes from the side the note was picked on (lower in the list: from below)
        var was = NotesMotion.Read(_notesList, _notesSel);
        int dir = _noteFile != null && !string.Equals(_noteFile.Path, file.Path, StringComparison.OrdinalIgnoreCase)
            && was.Rows.TryGetValue(file.Path, out double to) && was.Rows.TryGetValue(_noteFile.Path, out double from) ? Math.Sign(to - from) : 0;
        foreach (var part in _noteParts) NotesMotion.Enter(part, dir, 14);
        _noteFile = file;
        _noteDirty = _noteFailed = false;
        var ed = new NoteEditor(file.IsMarkdown, NotesColor, 12.5) { IsEnabled = !file.ReadOnly, SmallPictures = true, Folder = Path.GetDirectoryName(file.Path)! };
        NotePeek.Drop(_notesTab);
        ed.PictureOpened += (from, shown, picture) => NotePeek.Open(_notesTab, from, shown, picture, 14);
        ed.PictureInPlain += () => _noteStatus.Text = Loc.T("notes.image.plain");
        ed.PictureFailed += () => _noteStatus.Text = Loc.T("notes.image.failed");
        ed.Text = file.Text;
        ed.Changed += () =>
        {
            _noteDirty = true;
            _noteSaveTimer.Stop();
            _noteSaveTimer.Start();
            UpdateNoteStatus();
        };
        // the island never takes the keyboard by itself: a click in the note asks for it (as the Chat's box)
        ed.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, true);
            Activate();
            if (!ed.IsKeyboardFocusWithin) ed.Focus();
        };
        ed.IsKeyboardFocusWithinChanged += (_, e) => { if (!(bool)e.NewValue) FlushNote(); };
        _noteEditor = ed;
        _noteHost.Child = ed;
        _noteTitle.Text = file.Title;
        UpdateNoteMeta();
        UpdateNoteStatus();
        RenderNotesList();
    }

    /// <summary>Writes the open note now if it changed (the timer does it a moment after typing stops).</summary>
    internal void FlushNote()
    {
        _noteSaveTimer.Stop();
        if (!_noteDirty || _noteFile == null || _noteEditor == null) return;
        bool isNew = !File.Exists(_noteFile.Path), aside = false;
        _noteSaveTimer.Interval = TimeSpan.FromMilliseconds(700);
        try
        {
            string text = _noteEditor.Text;
            // another program wrote in it meanwhile: both texts stay, and you go on in yours (the window asks instead)
            if (aside = _noteFile.Overtaken(text)) KeepAside(text);
            else _noteFile.Save(text);
            _noteDirty = _noteFailed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_noteFailed) App.Log(ex);
            _noteFailed = true; // (kept "dirty": tried again by itself)
            _noteSaveTimer.Interval = TimeSpan.FromSeconds(3);
            _noteSaveTimer.Start();
        }
        UpdateNoteStatus();
        if (aside && !_noteFailed) _noteStatus.Text = Loc.T("notes.aside.short");
        if ((isNew || aside) && !_noteFailed) RenderNotesList();
    }

    private void KeepAside(string text)
    {
        _noteFile = _noteFile!.SaveAside(text);
        _noteTitle.Text = _noteFile.Title;
    }

    /// <summary>Going to another note or quitting: one that can't be written even now is kept in a note of its own, or as a draft.</summary>
    internal void LeaveNote()
    {
        FlushNote();
        _noteSaveTimer.Stop();
        if (!_noteDirty || _noteFile == null || _noteEditor == null) return;
        try { KeepAside(_noteEditor.Text); _noteDirty = _noteFailed = false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); NoteDrafts.Write(_noteFile.Path, _noteEditor.Text); }
    }

    private void NewNote()
    {
        FlushNote();
        // the empty note you're already on is the new note
        if (_noteFile != null && _noteEditor != null && _noteEditor.Text.Length == 0 && !File.Exists(_noteFile.Path)) { FocusNote(); return; }
        string path;
        try { path = NotesStore.Create(Loc.T("notes.new")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); return; }
        OpenNote(path);
        _noteCreated = path;
        FaceReact(Mood.Happy, 1.0);
        _noteTitle.Dispatcher.InvokeAsync(() =>
        {
            if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, true);
            Activate();
            _noteTitle.Focus();
            _noteTitle.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void FocusNote()
    {
        if (_noteEditor == null) return;
        if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, true);
        Activate();
        _noteEditor.Focus();
    }

    /// <summary>A note "+ Nova nota" made and left empty: the empty file goes away (only that one, never another empty file).</summary>
    private void DropEmptyCreated(string? except)
    {
        string? p = _noteCreated;
        if (p == null || string.Equals(p, except, StringComparison.OrdinalIgnoreCase)) return;
        _noteCreated = null;
        try
        {
            string now = _noteFile != null && string.Equals(_noteFile.Path, p, StringComparison.OrdinalIgnoreCase) ? _noteFile.Path : p;
            if (File.Exists(now) && new FileInfo(now).Length == 0)
            {
                File.Delete(now);
                S.NotesPinned.Remove(now);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
    }

    /// <summary>The title box: renames the file (the name is the title, as in Obsidian).</summary>
    private void RenameNote()
    {
        if (_noteFile == null) return;
        string want = _noteTitle.Text.Trim();
        if (want.Length == 0 || want == _noteFile.Title) { _noteTitle.Text = _noteFile.Title; return; }
        FlushNote();
        string old = _noteFile.Path;
        try
        {
            string now = _noteFile.Rename(want);
            int pin = S.NotesPinned.FindIndex(p => string.Equals(p, old, StringComparison.OrdinalIgnoreCase));
            if (pin >= 0) { S.NotesPinned[pin] = now; CommitNotesSettings(); }
            if (string.Equals(_noteCreated, old, StringComparison.OrdinalIgnoreCase)) _noteCreated = now;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
        _noteTitle.Text = _noteFile.Title;
        RenderNotesList();
    }

    private void TogglePin()
    {
        if (_noteFile == null) return;
        FlushNote();
        if (!File.Exists(_noteFile.Path)) return; // (nothing to pin until it has a letter)
        int i = S.NotesPinned.FindIndex(p => string.Equals(p, _noteFile.Path, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) S.NotesPinned.RemoveAt(i); else S.NotesPinned.Insert(0, _noteFile.Path);
        if (string.Equals(_noteCreated, _noteFile.Path, StringComparison.OrdinalIgnoreCase)) _noteCreated = null; // (pinned: kept even empty)
        CommitNotesSettings();
        UpdateNoteMeta();
        RenderNotesList();
        if (i < 0) NotesMotion.Glow(_notesSel, NotesColor);
    }

    /// <summary>Tests never save the settings (another Notchy's copy would lose what the user just changed).</summary>
    private bool _notesDontCommit;
    private void CommitNotesSettings() { if (!_notesDontCommit) AppSettings.Commit(); }

    private bool IsPinned(string path) => S.NotesPinned.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

    private void UpdateNoteMeta()
    {
        if (_noteMeta == null || _noteFile == null) return;
        bool pinned = IsPinned(_noteFile.Path);
        _notePin.Text = pinned ? "" : "";
        _notePin.Foreground = pinned ? Br(NotesColor) : White(0x60);
        _notePin.ToolTip = Loc.T(pinned ? "notes.unpin" : "notes.pin");
        string when = "";
        if (File.Exists(_noteFile.Path))
        {
            var t = File.GetLastWriteTime(_noteFile.Path);
            when = t.Date == DateTime.Today ? Loc.T("notes.today") + " " + t.ToString("HH:mm") : t.ToString("d MMM", Loc.Culture);
        }
        string kind = _noteFile.IsMarkdown ? "" : " · .txt";
        _noteMeta.Text = (pinned ? Loc.T("notes.pinned") + (when.Length > 0 ? " · " : "") : "") + when + kind + (_noteFile.ReadOnly ? " · " + Loc.T("notes.readonly") : "");
    }

    private void UpdateNoteStatus()
    {
        if (_noteStatus == null) return;
        var (text, color) = _noteFailed ? (Loc.T("notes.notsaved"), Color.FromRgb(0xFF, 0x6B, 0x6B))
            : _noteDirty ? (Loc.T("notes.editing"), Color.FromArgb(0x78, 255, 255, 255))
            : (Loc.T("notes.saved"), SavedGreen);
        _noteStatus.Text = text;
        _noteStatus.Foreground = Br(color);
        _noteStatusDot.Background = Br(color);
        if (!_noteDirty) UpdateNoteMeta();
    }

    /// <summary>The left column: pinned notes first, then the newest. Only redrawn when notes come, go or move.</summary>
    private void RenderNotesList()
    {
        var was = NotesMotion.Read(_notesList, _notesSel);
        _notesList.Children.Clear();
        var all = NotesStore.List();
        var ordered = all.Where(e => IsPinned(e.Path)).OrderBy(e => S.NotesPinned.FindIndex(p => string.Equals(p, e.Path, StringComparison.OrdinalIgnoreCase)))
            .Concat(all.Where(e => !IsPinned(e.Path))).ToList();
        // the open note, still without a file (no letter yet), shows too
        if (_noteFile != null && !ordered.Any(e => string.Equals(e.Path, _noteFile.Path, StringComparison.OrdinalIgnoreCase)))
            ordered.Insert(0, new NoteEntry(_noteFile.Path, _noteFile.Title, DateTime.Now, "", false));
        foreach (var e in ordered)
        {
            bool open = _noteFile != null && string.Equals(e.Path, _noteFile.Path, StringComparison.OrdinalIgnoreCase);
            bool pinned = IsPinned(e.Path);
            var ink = open || pinned ? Br(NotesColor) : White(0x78);
            var name = new TextBlock { Text = e.Title, FontSize = 11.5, Foreground = open ? Brushes.White : White(0xB3), VerticalAlignment = VerticalAlignment.Center };
            var row = NoteRow(pinned ? "" : e.IsList ? "" : "", name, ink);
            row.ToolTip = e.Preview.Length > 0 ? e.Preview : null;
            row.Tag = e.Path;
            // (the open one's highlight is _notesSel, behind the list, so it can glide to the next one)
            if (!open) NotesMotion.Hover(row, name, Color.FromArgb(0x10, 255, 255, 255));
            string path = e.Path;
            row.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; if (!open) { SoundService.Play(Sfx.Click); OpenNote(path); } };
            _notesList.Children.Add(row);
        }
        NotesMotion.Settle(_notesList, _notesSel, was, _noteFile?.Path);
    }

    private System.Threading.Tasks.Task _notesWarm = System.Threading.Tasks.Task.CompletedTask;

    /// <summary>
    /// The first note editor with the speller costs ~0.4 s (WPF loads Windows' speller, only on the screen's thread):
    /// paid once a few seconds after startup, with the island closed (compact with the lyrics counts as closed), by opening
    /// the tab's note out of sight, instead of on the first click on Notas.
    /// </summary>
    private async System.Threading.Tasks.Task WarmNotesAsync()
    {
        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(6));
        while (_state == IslandState.Expanded) await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(3));
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        // the tab's note made ready too (its file read, its list built): the first click only shows it
        try { if (_noteFile == null) OpenNote(null); }
        catch (Exception ex) { App.Log(ex); }
    }
}
