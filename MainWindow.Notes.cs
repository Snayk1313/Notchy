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
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// Notchy Notas in the island (variation C): the notes on the left, the open note on the right, editable right there.
/// The note saves itself a moment after you stop typing. Files: <see cref="NotesStore"/> / <see cref="NoteFile"/>.
/// </summary>
public partial class MainWindow
{
    private static readonly Color NotesColor = Color.FromRgb(0xF0, 0x8C, 0xFF);
    private static readonly Color SavedGreen = Color.FromRgb(0x7B, 0xE6, 0x95);
    /// <summary>The tab's small texts and icons: lilac, readable over the island and the note's card.</summary>
    private static readonly Color NotesSoft = Color.FromRgb(0xEA, 0xD6, 0xF5);

    private Grid _notesTab = null!;
    private StackPanel _notesList = null!;
    private Border _noteHost = null!;
    private TextBox _noteTitle = null!;
    private TextBlock _noteOpenWin = null!;
    private TextBlock _noteMeta = null!, _notePin = null!, _noteStatus = null!;
    private Border _noteStatusDot = null!;
    /// <summary>The open note's highlight, behind the list: it glides from row to row (<see cref="NotesMotion"/>).</summary>
    private Border _notesSel = null!;
    /// <summary>Title, when and text: they come in from the side the note was picked on.</summary>
    private FrameworkElement[] _noteParts = Array.Empty<FrameworkElement>();
    private TextBox _notesSearch = null!;
    private TextBlock _notesSearchHint = null!, _notesSearchClear = null!;
    private Border _newNote = null!;
    /// <summary>The "+" and its gap: closes while you search, and the box takes its room.</summary>
    private Grid _newNoteSlot = null!;
    private DropShadowEffect _notesSearchGlow = null!;
    private Border _notesSearchBack = null!;
    private string _notesQuery = "";
    private int _notesMost = 40, _notesHidden;
    private bool? _notesSearchWide, _notesSearchLit;
    private Color _notesSelColor;
    private NoteEditor? _noteEditor;
    private NoteFile? _noteFile;
    private bool _noteDirty, _noteFailed;
    /// <summary>A note "+ Nova nota" made this time: left empty, it's removed when you go to another one.</summary>
    private string? _noteCreated;
    private readonly DispatcherTimer _noteSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };

    private bool NotesKeepsOpen => IsActive && (_noteEditor?.IsKeyboardFocusWithin == true || _noteTitle?.IsKeyboardFocused == true || _notesSearch?.IsKeyboardFocused == true || NoteCardTyping);

    private void InitNotes()
    {
        _notesTab = new Grid { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, Height = TopPageHeight };
        ((Panel)ClipTab.Parent).Children.Add(_notesTab);
        _notesTab.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(146) });
        _notesTab.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        _notesTab.ColumnDefinitions.Add(new ColumnDefinition());
        _noteSaveTimer.Tick += (_, _) => FlushNote();
        // text files from outside ("Abrir com", Notchy.exe --notas) open in the window
        _claude.NotesFiles += OpenInNotesWindow;
        if (NotesSend.Pending is { } pending)
        {
            NotesSend.Pending = null;
            Dispatcher.BeginInvoke(() => OpenInNotesWindow(pending), DispatcherPriority.ApplicationIdle);
        }
        // another app taken in front: the note saved and the island back to never taking the keyboard
        Deactivated += (_, _) => { if (_noteEditor?.IsKeyboardFocusWithin == true || _noteTitle.IsKeyboardFocused || _notesSearch.IsKeyboardFocused) LeaveNotes(); };

        // ---- left: search and "+" on top, the notes below
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition());
        left.Children.Add(NotesTopBar());
        _notesList = new StackPanel();
        _notesSel = new Border
        {
            Background = Brushes.Transparent, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        // (it goes a little past the column on both sides: a row comes in from the left uncut, and ends where the "+" does)
        var list = Scroller(new Grid { Margin = new Thickness(14, 0, 0, 0), Children = { _notesSel, _notesList } });
        // (a big folder: the rest of the rows as it scrolls)
        list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (_notesHidden == 0 || e.VerticalOffset + e.ViewportHeight < e.ExtentHeight - 200) return;
            _notesHidden = 0; // (once)
            _notesMost += 40;
            Dispatcher.InvokeAsync(() => RenderNotesList(), System.Windows.Threading.DispatcherPriority.Background);
        }));
        NotesStore.Filled += () => Dispatcher.InvokeAsync(() => { if (_notesTab.IsVisible) RenderNotesList(); }, System.Windows.Threading.DispatcherPriority.Background);
        list.Margin = new Thickness(-14, 0, -8, 0);
        Grid.SetRow(list, 1);
        left.Children.Add(list);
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
        _noteMeta = new TextBlock { FontSize = 11, Foreground = Br(NotesSoft), VerticalAlignment = VerticalAlignment.Center };
        _noteOpenWin = new TextBlock
        {
            Text = "\uE8A7", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 11, Foreground = Br(NotesSoft), Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Padding = new Thickness(6, 2, 0, 2),
        };
        _noteOpenWin.MouseEnter += (_, _) => _noteOpenWin.Foreground = Br(NotesColor);
        _noteOpenWin.MouseLeave += (_, _) => _noteOpenWin.Foreground = Br(NotesSoft);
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
        _noteStatus = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0), Children = { _noteStatusDot, _noteStatus } };
        Grid.SetRow(foot, 3);
        inside.Children.Add(foot);
        card.Child = inside;
        _noteParts = new FrameworkElement[] { _noteTitle, meta, _noteHost };
        _notesTab.Children.Add(card);
        ApplyNotesTexts();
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
        _newNote.ToolTip = Loc.T("notes.new");
        System.Windows.Automation.AutomationProperties.SetName(_newNote, Loc.T("notes.new"));
        _notesSearchHint.Text = Loc.T("notes.search");
        System.Windows.Automation.AutomationProperties.SetName(_notesSearch, Loc.T("notes.search"));
        UpdateNoteStatus();
        UpdateNoteMeta();
    }

    /// <summary>The search box and, beside it, the lit "+".</summary>
    private FrameworkElement NotesTopBar()
    {
        const double h = 29;
        var icons = (FontFamily)FindResource("IconFont");
        TextBlock Icon(string glyph, double size) => new() { Text = glyph, FontFamily = icons, FontSize = size, Foreground = Br(NotesSoft), VerticalAlignment = VerticalAlignment.Center };

        _notesSearchGlow = new DropShadowEffect { Color = NotesColor, BlurRadius = 14, ShadowDepth = 0, Opacity = 0 };
        _notesSearchBack = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Background = White(0x17), BorderBrush = White(0x17) };
        var glass = Icon("\uE721", 11);
        glass.Margin = new Thickness(9, 0, 0, 0);
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.IsHitTestVisible = false;
        _notesSearchHint = new TextBlock { FontSize = 11.5, Foreground = Br(NotesSoft), Margin = new Thickness(27, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis };
        // (as big as the field: a click anywhere in it types)
        _notesSearch = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White, CaretBrush = Br(NotesColor), SelectionBrush = Br(NotesColor),
            FontSize = 11.5, Padding = new Thickness(25, 0, 22, 0), VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null,
        };
        _notesSearchClear = Icon("\uE711", 9);
        _notesSearchClear.HorizontalAlignment = HorizontalAlignment.Right;
        _notesSearchClear.Padding = new Thickness(7, 8, 9, 8);
        _notesSearchClear.Background = Brushes.Transparent;
        _notesSearchClear.Cursor = Cursors.Hand;
        _notesSearchClear.Visibility = Visibility.Collapsed;
        _notesSearchClear.MouseEnter += (_, _) => _notesSearchClear.Foreground = Br(NotesColor);
        _notesSearchClear.MouseLeave += (_, _) => _notesSearchClear.Foreground = Br(NotesSoft);
        _notesSearchClear.MouseLeftButtonUp += (_, e) => { e.Handled = true; SoundService.Play(Sfx.Click); EndNotesSearch(); };
        _notesSearch.TextChanged += (_, _) =>
        {
            bool any = _notesSearch.Text.Length > 0;
            _notesSearchHint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            if (any && _notesSearchClear.Visibility != Visibility.Visible) NotesMotion.Pop(_notesSearchClear, 0.5, fade: true);
            _notesSearchClear.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            UpdateNotesSearch();
            string q = _notesSearch.Text.Trim();
            if (q == _notesQuery) return;
            _notesQuery = q;
            RenderNotesList(searched: true);
        };
        _notesSearch.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) _notesSearch.Text = "";
            else if (e.Key == Key.Enter && _notesQuery.Length > 0 && _notesList.Children.OfType<Border>().FirstOrDefault()?.Tag is string first && !IsOpenNote(first)) OpenNote(first);
        }; // (then MakeTypable gives the keyboard back)
        MakeTypable(_notesSearch, null);
        TypingSound.Attach(_notesSearch);
        _notesSearch.GotKeyboardFocus += (_, _) => UpdateNotesSearch();
        _notesSearch.LostKeyboardFocus += (_, _) => UpdateNotesSearch();
        var field = new Grid { Height = h, Children = { _notesSearchBack, _notesSearchHint, _notesSearch, glass, _notesSearchClear } };
        field.MouseEnter += (_, _) => _notesSearchBack.Background = White(0x24);
        field.MouseLeave += (_, _) => _notesSearchBack.Background = White(0x17);

        var plus = Icon("\uE710", 11);
        plus.HorizontalAlignment = HorizontalAlignment.Center;
        Color rest = Color.FromRgb(0xFA, 0xD6, 0xFF), over = Color.FromRgb(0x2A, 0x0B, 0x33);
        var ink = new SolidColorBrush(rest);
        plus.Foreground = ink;
        var turn = new RotateTransform();
        plus.RenderTransform = turn;
        plus.RenderTransformOrigin = new Point(0.5, 0.5);
        _newNote = new Border { Width = h, Height = h, CornerRadius = new CornerRadius(10), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Right, Child = plus };
        NotesMotion.Lift(_newNote, NotesColor, Color.FromArgb(0x38, NotesColor.R, NotesColor.G, NotesColor.B), NotesColor);
        void Turn(bool on)
        {
            ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? over : rest, TimeSpan.FromMilliseconds(170)));
            turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(on ? 90 : 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = NotesMotion.Spring });
        }
        _newNote.MouseEnter += (_, _) => Turn(true);
        _newNote.MouseLeave += (_, _) => Turn(false);
        _newNote.MouseLeftButtonUp += (_, e) => { e.Handled = true; SoundService.Play(Sfx.Click); NewNote(); };
        _newNoteSlot = new Grid { Width = h + 6, Children = { _newNote } };
        DockPanel.SetDock(_newNoteSlot, Dock.Right);
        return new DockPanel { Margin = new Thickness(0, 0, 0, 7), Children = { _newNoteSlot, field } };
    }

    /// <summary>The box lights up while you type in it, and is as wide as the column while there's a search.</summary>
    private void UpdateNotesSearch()
    {
        bool lit = _notesSearch.IsKeyboardFocused, wide = lit || _notesSearch.Text.Length > 0;
        if (lit != _notesSearchLit)
        {
            _notesSearchLit = lit;
            var span = TimeSpan.FromMilliseconds(220);
            _notesSearchBack.BorderBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(lit ? NotesColor : Color.FromArgb(0x17, 255, 255, 255), span));
            if (lit) _notesSearchBack.Effect = _notesSearchGlow; // (only there while it shows)
            var fade = new DoubleAnimation(lit ? 0.6 : 0, span);
            if (!lit) fade.Completed += (_, _) => { if (!_notesSearch.IsKeyboardFocused) _notesSearchBack.Effect = null; };
            _notesSearchGlow.BeginAnimation(DropShadowEffect.OpacityProperty, fade);
        }
        if (wide != _notesSearchWide)
        {
            _notesSearchWide = wide;
            _newNoteSlot.IsHitTestVisible = !wide;
            _newNoteSlot.BeginAnimation(WidthProperty, new DoubleAnimation(wide ? 0 : _newNote.Width + 6, TimeSpan.FromMilliseconds(wide ? 260 : 340)) { EasingFunction = wide ? new CubicEase { EasingMode = EasingMode.EaseOut } : new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 } });
            _newNoteSlot.BeginAnimation(OpacityProperty, new DoubleAnimation(wide ? 0 : 1, TimeSpan.FromMilliseconds(wide ? 120 : 240)));
        }
    }

    /// <summary>The whole list again, and the keyboard given back.</summary>
    private void EndNotesSearch()
    {
        _notesSearch.Text = "";
        LeaveNotesSearch();
    }

    private void LeaveNotesSearch()
    {
        if (!_notesSearch.IsKeyboardFocused) return;
        Keyboard.ClearFocus();
        if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, false);
    }

    private bool IsOpenNote(string path) => _noteFile != null && string.Equals(path, _noteFile.Path, StringComparison.OrdinalIgnoreCase);

    /// <summary>The note's color: its tag's, or Notas pink.</summary>
    private static Color NoteInk(string? path) => path != null && NoteTags.Of(path) is { } tag ? tag.Ink : NotesColor;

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
        else { UpdateNoteMeta(); RenderNotesList(); } // (the tag may have changed in the window)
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
        foreach (var (from, to) in moved) S.NoteMoved(from, to);
        CommitNotesSettings();
        // a note left in the old folder gives its place to one of the new; a file from elsewhere stays open
        string? After(string path) => moved.TryGetValue(path, out var to) ? to
            : Path.GetDirectoryName(path) is { } dir && NotesStore.SameFolder(dir, before) && !NotesStore.SameFolder(before, NotesStore.Folder) ? null : path;
        if (inIsland != null) OpenNote(After(inIsland));
        if (inWindow != null) window!.OpenFile(After(inWindow));
        return problem;
    }

    /// <summary>What's being written, here and in the window, goes to the files now (the backup reads them).</summary>
    internal void SaveOpenNotes()
    {
        FlushNote();
        NotesWindow.Current?.Flush();
    }

    /// <summary>Notes came to the folder or left it: the lists, and whatever was open and isn't there anymore.</summary>
    internal void RefreshNotes()
    {
        NotesWindow.Current?.FolderChanged();
        if (_noteFile == null) return;
        if (_noteFile.Path is var path && !File.Exists(path) && !_noteDirty) OpenNote(null);
        else { UpdateNoteMeta(); RenderNotesList(); }
    }

    /// <summary>Leaving the tab (or the island closing): the note saved and the keyboard given back.</summary>
    private void LeaveNotes()
    {
        NotePeek.Drop(_notesTab);
        FlushNote();
        EndNotesSearch();
        if (_noteEditor?.IsKeyboardFocusWithin == true || _noteTitle.IsKeyboardFocused)
        {
            Keyboard.ClearFocus();
            if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, false);
        }
    }

    /// <summary>Opens a note in the card; null = the first pinned one, else the newest, else a new empty one (made on the first letter).</summary>
    private void OpenNote(string? path, bool keepCreated = false, bool arrives = false)
    {
        LeaveNote();
        _noteMemory.Keep(_noteFile?.Path, _noteEditor);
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
        NotePeek.Drop(_notesTab);
        var ed = _noteMemory.Take(file.Path, file.IsMarkdown, file.Text) ?? NewNoteEditor(file);
        ed.IsEnabled = !file.ReadOnly;
        _noteEditor = ed;
        _noteHost.Child = ed;
        _noteTitle.Text = file.Title;
        UpdateNoteMeta();
        UpdateNoteStatus();
        RenderNotesList(arrives: arrives);
    }

    private readonly NoteMemory _noteMemory = new();

    private NoteEditor NewNoteEditor(NoteFile file)
    {
        var ed = new NoteEditor(file.IsMarkdown, NotesColor, 12.5) { SmallPictures = true, Folder = Path.GetDirectoryName(file.Path)! };
        ed.PictureOpened += (from, shown, picture) => NotePeek.Open(_notesTab, from, shown, picture, 14);
        ed.PictureInPlain += () => _noteStatus.Text = Loc.T("notes.image.plain");
        ed.PictureFailed += () => _noteStatus.Text = Loc.T("notes.image.failed");
        ed.Text = file.Text;
        ed.Changed += () =>
        {
            if (ed != _noteEditor) return; // (one put away, finishing something)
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
        return ed;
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
        EndNotesSearch();
        // the empty note you're already on is the new note
        if (_noteFile != null && _noteEditor != null && _noteEditor.Text.Length == 0 && !File.Exists(_noteFile.Path)) { FocusNote(); return; }
        string path;
        try { path = NotesStore.Create(Loc.T("notes.new")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); return; }
        OpenNote(path, arrives: true);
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
                S.NoteGone(now);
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
            if (pin >= 0) S.NotesPinned[pin] = now;
            if (S.NoteMoved(old, now) | pin >= 0) CommitNotesSettings();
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
        if (i < 0) NotesMotion.Glow(_notesSel, NoteInk(_noteFile.Path));
    }

    /// <summary>Tests never save the settings (another Notchy's copy would lose what the user just changed).</summary>
    private bool _notesDontCommit;
    private void CommitNotesSettings() { if (!_notesDontCommit) AppSettings.Commit(); }

    private bool IsPinned(string path) => S.NotesPinned.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

    private void UpdateNoteMeta()
    {
        if (_noteMeta == null || _noteFile == null) return;
        bool pinned = IsPinned(_noteFile.Path);
        _notePin.Text = pinned ? "\uE841" : "";
        _notePin.Foreground = pinned ? Br(NotesColor) : Br(NotesSoft);
        _notePin.ToolTip = Loc.T(pinned ? "notes.unpin" : "notes.pin");
        string when = "";
        if (File.Exists(_noteFile.Path))
        {
            var t = File.GetLastWriteTime(_noteFile.Path);
            when = t.Date == DateTime.Today ? Loc.T("notes.today") + " " + t.ToString("HH:mm") : t.ToString("d MMM", Loc.Culture);
        }
        string kind = _noteFile.IsMarkdown ? "" : " · .txt";
        // (the full pin says it's pinned; the date in the tag's color, as in the window)
        _noteMeta.Inlines.Clear();
        _noteMeta.Inlines.Add(new Run(when) { Foreground = Br(NotesWindow.Pale(NoteInk(_noteFile.Path))), FontWeight = FontWeights.SemiBold });
        _noteMeta.Inlines.Add(new Run(kind + (_noteFile.ReadOnly ? " · " + Loc.T("notes.readonly") : "")));
    }

    private void UpdateNoteStatus()
    {
        if (_noteStatus == null) return;
        var (text, color) = _noteFailed ? (Loc.T("notes.notsaved"), Color.FromRgb(0xFF, 0x6B, 0x6B))
            : _noteDirty ? (Loc.T("notes.editing"), NotesSoft)
            : (Loc.T("notes.saved"), SavedGreen);
        _noteStatus.Text = text;
        _noteStatus.Foreground = Br(color);
        _noteStatusDot.Background = Br(color);
        if (!_noteDirty) UpdateNoteMeta();
    }

    /// <summary>
    /// The left column: pinned notes first, then the newest; with a search, only what has it. Only redrawn when notes come, go or move.
    /// <paramref name="arrives"/>: the open note is new and comes in with light.
    /// </summary>
    private void RenderNotesList(bool searched = false, bool arrives = false)
    {
        var was = NotesMotion.Read(_notesList, _notesSel);
        _notesList.Children.Clear();
        var all = NotesStore.List();
        var ordered = all.Where(e => IsPinned(e.Path)).OrderBy(e => S.NotesPinned.FindIndex(p => string.Equals(p, e.Path, StringComparison.OrdinalIgnoreCase)))
            .Concat(all.Where(e => !IsPinned(e.Path))).ToList();
        // the open note, still without a file (no letter yet), shows too
        if (_noteFile != null && !ordered.Any(e => string.Equals(e.Path, _noteFile.Path, StringComparison.OrdinalIgnoreCase)))
            ordered.Insert(0, new NoteEntry(_noteFile.Path, _noteFile.Title, DateTime.Now, "", false));
        if (_notesQuery.Length > 0)
        {
            var q = NotesStore.Fold(_notesQuery);
            ordered.RemoveAll(e => !NotesStore.Has(e, q));
        }
        if (searched) _notesMost = 40;
        _notesHidden = Math.Max(0, ordered.Count - _notesMost);
        foreach (var e in ordered.Take(_notesMost))
        {
            bool open = IsOpenNote(e.Path);
            bool pinned = IsPinned(e.Path);
            var ink = pinned ? Br(NotesColor) : Br(NotesSoft);
            var name = new TextBlock { FontSize = 11.5, Foreground = open ? Brushes.White : White(0xD9), VerticalAlignment = VerticalAlignment.Center };
            var (at, length) = _notesQuery.Length > 0 ? NotesStore.Find(e.Title, _notesQuery) : (-1, 0);
            if (at < 0) name.Text = e.Title;
            else name.Inlines.AddRange(new[] { new Run(e.Title[..at]), new Run(e.Title.Substring(at, length)) { Foreground = Br(NotesColor), FontWeight = FontWeights.SemiBold }, new Run(e.Title[(at + length)..]) });
            var row = NoteRow(pinned ? "" : e.IsList ? "" : "", name, ink);
            if (NoteTags.Of(e.Path) is { } tag)
            {
                var inside = row.Child;
                row.Child = null;
                row.Child = new Grid { Children = { inside, NotesWindow.Ribbon(tag, -7, 0) } };
            }
            row.ToolTip = e.Preview.Length > 0 ? e.Preview : null;
            row.Tag = e.Path;
            // (the open one's highlight is _notesSel, behind the list, so it can glide to the next one)
            if (!open) NotesMotion.Hover(row, name, Color.FromArgb(0x10, 255, 255, 255));
            string path = e.Path;
            row.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; LeaveNotesSearch(); if (!open) { SoundService.Play(Sfx.Click); OpenNote(path); } };
            _notesList.Children.Add(row);
        }
        if (_notesList.Children.Count == 0 && _notesQuery.Length > 0)
            _notesList.Children.Add(new TextBlock { Text = Loc.T("notes.notfound"), FontSize = 11.5, Foreground = Br(NotesSoft), Margin = new Thickness(9, 6, 0, 0) });
        PaintNotesSel(NoteInk(_noteFile?.Path), glide: was.Sel != null && !arrives);
        NotesMotion.Settle(_notesList, _notesSel, arrives ? was with { Sel = null } : was, _noteFile?.Path, ease: arrives ? NotesMotion.Spring : null);
        var rows = _notesList.Children.OfType<Border>().ToList();
        if (searched) NotesMotion.Cascade(rows.Where(r => !was.Rows.ContainsKey((string)r.Tag)).ToList<FrameworkElement>());
        if (arrives && rows.FirstOrDefault(r => IsOpenNote((string)r.Tag)) is { } fresh)
        {
            fresh.BringIntoView();
            NotesMotion.Return(fresh, _notesSel, NotesColor);
        }
    }

    /// <summary>The highlight takes the open note's color, on its way to it.</summary>
    private void PaintNotesSel(Color ink, bool glide)
    {
        var to = Color.FromArgb(0x42, ink.R, ink.G, ink.B);
        if (to == _notesSelColor) return;
        _notesSelColor = to;
        var brush = new SolidColorBrush(glide && _notesSel.Background is SolidColorBrush now ? now.Color : to); // (a new one: a flare still going out leaves it alone)
        _notesSel.Background = _notesSel.BorderBrush = brush;
        if (glide) brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(300)));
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
