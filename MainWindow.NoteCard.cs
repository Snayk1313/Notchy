using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Path = System.IO.Path;

namespace Notchy;

/// <summary>
/// The home page's Notas widget: one note. With to-dos, the next one, big: ticked, it goes up and the one after comes in;
/// "+" writes a new one right there. Without, the beginning of its text. The file is the only truth: every tick and every
/// new to-do is written at once, and the card is drawn again when the file changes.
/// </summary>
public partial class MainWindow
{
    private Grid _ncHead = null!, _ncInput = null!, _ncBar = null!, _ncList = null!;
    private TextBlock _ncTitle = null!, _ncSide = null!, _ncGlyph = null!;
    private Border _ncPlus = null!;
    private TextBox _ncBox = null!;
    private StackPanel _ncPage = null!;
    private Grid? _ncMenu;
    private string _ncKey = "", _ncShown = "";   // (what's drawn; the note and size it's of)
    private int _ncLeaving, _ncDone;              // (to-dos on their way out; how many were done when last drawn)
    private bool _ncAdding;

    private string NoteCardDefault => Path.Combine(NotesStore.Folder, Loc.T("card.notes.list") + ".md");

    /// <summary>The note chosen; none (or gone): the "Tarefas" one, which may not exist yet.</summary>
    private string NoteCardPath => S.NotesCard.Length > 0 && File.Exists(S.NotesCard) ? S.NotesCard : NoteCardDefault;

    private bool NoteCardTyping => _ncBox?.IsKeyboardFocused == true;

    private void InitNoteCard()
    {
        var c = Card("notes");
        var pink = new SolidColorBrush(NotesColor);
        _ncGlyph = c.Body.Children.OfType<TextBlock>().First(t => t.HorizontalAlignment == HorizontalAlignment.Right);

        _ncTitle = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = White(0xD9), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var arrow = new TextBlock { Text = "\uE70D", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 7.5, Foreground = White(0xB3), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 1, 0, 0) };
        var name = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left, Height = 20, Children = { _ncTitle, arrow } };
        Tap(name, OpenNoteCardMenu);
        Reveal(c.Button, arrow);
        _ncSide = new TextBlock { FontSize = 10.5, Foreground = White(0xB3), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        _ncPlus = CardRound("\uE710", false, size: 20);
        _ncPlus.Margin = new Thickness(7, 0, 0, 0);
        _ncPlus.RenderTransformOrigin = new Point(0.5, 0.5);
        _ncPlus.RenderTransform = new RotateTransform();
        Tap(_ncPlus, () => SetNoteCardAdding(!_ncAdding));
        _ncHead = new Grid { VerticalAlignment = VerticalAlignment.Top, Height = 20, Margin = new Thickness(0, -2, 0, 0) };
        _ncHead.ColumnDefinitions.Add(new ColumnDefinition());
        _ncHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _ncHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_ncSide, 1);
        Grid.SetColumn(_ncPlus, 2);
        _ncHead.Children.Add(name);
        _ncHead.Children.Add(_ncSide);
        _ncHead.Children.Add(_ncPlus);

        // ---- the new to-do being written
        _ncBox = new TextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Foreground = Brushes.White, CaretBrush = pink, SelectionBrush = pink, FontSize = 12.5, MaxLength = 300, VerticalContentAlignment = VerticalAlignment.Center };
        _ncBox.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        var hint = new TextBlock { Text = Loc.T("card.notes.new"), FontSize = 12.5, Foreground = White(0x80), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        _ncInput = new Grid { Height = 25, Visibility = Visibility.Collapsed, Cursor = Cursors.IBeam, Background = Brushes.Transparent, Children = { _ncBox, hint } };
        _ncBox.TextChanged += (_, _) => hint.Visibility = _ncBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _ncInput.PreviewMouseLeftButtonDown += (_, e) => { if (!NoteCardTyping) { e.Handled = true; TakeNoteCardKeyboard(); } };
        _ncInput.MouseLeftButtonUp += (_, e) => e.Handled = true; // (the card's click opens the note)
        _ncBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; SetNoteCardAdding(false); }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (_ncBox.Text.Trim().Length == 0) SetNoteCardAdding(false); else AddNoteCardTask();
            }
        };
        // left without Enter: what was written stays there; nothing written, it closes
        _ncBox.LostKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is not TextBoxBase && _hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, false);
            if (_ncAdding && _ncBox.Text.Trim().Length == 0) SetNoteCardAdding(false);
            UpdateState();
        };
        Deactivated += (_, _) => { if (NoteCardTyping) Keyboard.ClearFocus(); };

        _ncList = new Grid();
        _ncPage = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { _ncInput, _ncList } };
        _ncBar = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1) };
        c.Body.Children.Add(_ncPage);
        c.Body.Children.Add(_ncBar);
        c.Body.Children.Add(_ncHead);
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>Draws the card again when the note, its size or what's being done there changed (looked at about once a second, only with the home page open).</summary>
    private void UpdateNoteCard(bool force = false)
    {
        if (_ncHead == null || Spec("notes") is not { } spec || _ncLeaving > 0 && !force) return;
        string path = NoteCardPath;
        var info = new FileInfo(path);
        string shown = $"{path}|{spec.W}{spec.H}{CellW:0}{CellH:0}";
        string key = $"{shown}|{(info.Exists ? $"{info.LastWriteTimeUtc.Ticks}.{info.Length}" : "")}|{Loc.Language}";
        if (key == _ncKey && !force) return;
        NoteFile? file = null;
        try { if (info.Exists) file = NoteFile.Load(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // (busy: looked at again in a second)
        bool moves = shown == _ncShown && Card("notes").Button.IsVisible;
        _ncKey = key;
        _ncShown = shown;
        DrawNoteCard(file, path, spec, moves);
    }

    private void DrawNoteCard(NoteFile? file, string path, WidgetSpec spec, bool moves)
    {
        var c = Card("notes");
        var size = SizeOf(spec);
        string text = file?.Text ?? "";
        var tasks = file is { IsMarkdown: false } ? new() : NoteTasks.Read(text);
        bool list = tasks.Count > 0 || file == null || file.IsMarkdown && text.Trim().Length == 0;
        var open = tasks.Where(t => !t.Done).ToList();
        int done = tasks.Count - open.Count;
        bool allDone = done > 0 && open.Count == 0;
        double w = spec.W * CellW + (spec.W - 1) * WGap - 24, room = spec.H * CellH + (spec.H - 1) * WGap - 20 - 22;

        // 1×1: how many are left (of a text, its first lines)
        bool number = size == WSize.Small && list;
        c.Big!.Text = allDone ? "✓" : open.Count.ToString();
        c.Sub!.Text = allDone ? Loc.T("card.notes.done").ToLower(Loc.Culture) : Loc.T(open.Count == 1 ? "card.notes.task" : "card.notes.tasks");
        ((FrameworkElement)c.Big.Parent).Visibility = _ncGlyph.Visibility = number ? Visibility.Visible : Visibility.Collapsed;
        c.Label!.Visibility = Visibility.Collapsed;
        if (!list || size == WSize.Small) _ncAdding = false;
        _ncTitle.Text = Path.GetFileNameWithoutExtension(path);
        _ncTitle.MaxWidth = Math.Max(20, w - (spec.W > 1 ? 92 : list ? 38 : 12));
        _ncSide.Text = spec.W == 1 ? "" : !list ? NoteCardWhen(file!) : tasks.Count > 0 ? Loc.F("card.notes.of", done, tasks.Count) : "";
        _ncPlus.Visibility = list && size != WSize.Small ? Visibility.Visible : Visibility.Collapsed;
        _ncInput.Visibility = _ncAdding ? Visibility.Visible : Visibility.Collapsed;
        ((RotateTransform)_ncPlus.RenderTransform).BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(_ncAdding ? 45 : 0, TimeSpan.FromMilliseconds(Dur(200))) { EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } });

        // (where each to-do was, so it slides from there)
        var was = new Dictionary<string, Point>();
        if (moves) foreach (var row in NoteCardRows()) was[(string)row.Tag] = row.TranslatePoint(new Point(0, 0), c.Body);
        _ncList.Children.Clear();
        _ncList.ColumnDefinitions.Clear();
        _ncList.MinHeight = 0;
        _ncPage.Margin = new Thickness(0, 22, 0, 0);
        double left = room - 8 - (_ncAdding ? 25 : 0); // (over the bar, under the box)
        if (number) { }
        else if (!list) _ncList.Children.Add(NoteCardText(file!, room));
        else if (open.Count == 0)
        {
            if (left >= 36)
                _ncList.Children.Add(new Grid { Height = left, Children = { new StackPanel { VerticalAlignment = VerticalAlignment.Center,
                    Children = { Centered(Loc.T(allDone ? "card.notes.done" : "card.notes.none"), spec.W == 1 ? 12.5 : 13.5, true), Centered(Loc.T("card.notes.hint"), 10.5, false) } } } });
        }
        else if (left < 36) { } // (2×1 and wide: the box takes its place)
        else if (size == WSize.Wide)
        {
            // the next one on the left, the two after it on the right
            _ncList.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
            _ncList.ColumnDefinitions.Add(new ColumnDefinition());
            _ncList.Children.Add(NoteCardRow(open[0], true, size));
            var rest = new StackPanel { Margin = new Thickness(14, -2, 0, 0) };
            foreach (var t in open.Skip(1).Take(2)) rest.Children.Add(NoteCardRow(t, false, size));
            Grid.SetColumn(rest, 1);
            _ncList.Children.Add(rest);
        }
        else
        {
            var col = new StackPanel { Children = { NoteCardRow(open[0], true, size) } };
            if (size == WSize.Big) foreach (var t in open.Skip(1).Take((int)((left - 42) / 24))) col.Children.Add(NoteCardRow(t, false, size));
            _ncList.Children.Add(col);
            if (size == WSize.Base) { _ncList.MinHeight = left; col.VerticalAlignment = VerticalAlignment.Center; } // (on a side the card is taller)
        }
        DrawNoteCardBar(list && size != WSize.Small ? tasks.Count : 0, done, spec.W == 1 ? 8 : 14, moves);
        if (!moves) return;

        c.Body.UpdateLayout();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var time = TimeSpan.FromMilliseconds(Dur(320));
        foreach (var row in NoteCardRows())
        {
            var to = row.TranslatePoint(new Point(0, 0), c.Body);
            var move = new TranslateTransform();
            row.RenderTransform = move;
            if (!was.TryGetValue((string)row.Tag, out var from))
            {
                from = to + new Vector(0, 12);
                row.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = ease });
            }
            if ((from - to).Length < 1) continue;
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from.X - to.X, 0, time) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from.Y - to.Y, 0, time) { EasingFunction = ease });
        }

        static TextBlock Centered(string s, double size, bool bold)
        {
            var t = Small(s, size, bold ? (byte)0xFF : (byte)0xB3, bold);
            t.TextAlignment = TextAlignment.Center;
            t.TextWrapping = TextWrapping.Wrap;
            return t;
        }
    }

    /// <summary>The to-dos drawn (their Tag: their words; one on its way out has none).</summary>
    private List<Grid> NoteCardRows()
    {
        var rows = new List<Grid>();
        void Look(Panel p) { foreach (UIElement x in p.Children) if (x is Grid { Tag: string } g) rows.Add(g); else if (x is Panel q) Look(q); }
        Look(_ncList);
        return rows;
    }

    private Grid NoteCardRow(NoteTasks.Item t, bool main, WSize size)
    {
        bool tall = main && size == WSize.Tall; // (1 wide: the words under the box)
        double side = main ? 24 : 15, line = main && !tall ? 18 : 16;
        var tick = new System.Windows.Shapes.Path { Data = Geometry.Parse("M 2.6,6.6 L 5.2,9 L 10.2,3.6"), Stroke = new SolidColorBrush(Color.FromRgb(0x2A, 0x0B, 0x33)), StrokeThickness = main ? 2.6 : 2,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Stretch = Stretch.Uniform, Margin = new Thickness(main ? 4 : 2), Visibility = Visibility.Hidden };
        var box = new Border { Width = side, Height = side, CornerRadius = new CornerRadius(main ? 8 : 5), BorderThickness = new Thickness(main ? 2 : 1.5), BorderBrush = White(0xA6), Background = Brushes.Transparent, Child = tick,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) };
        var words = new TextBlock { Text = t.Text, FontSize = main ? (tall ? 12.5 : 14) : 12, FontWeight = main ? FontWeights.SemiBold : FontWeights.Normal, Foreground = main ? Brushes.White : White(0xC8),
            TextWrapping = main ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = line, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            MaxHeight = line * (tall ? 5 : main ? 2 : 1), VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid { Tag = t.Text, Background = Brushes.Transparent };
        if (tall)
        {
            row.Margin = new Thickness(0, 4, 0, 0);
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            words.Margin = new Thickness(0, 6, 0, 0);
            words.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetRow(words, 1);
        }
        else
        {
            row.Height = main ? 42 : 24;
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            words.Margin = new Thickness(main ? 10 : 8, 0, 0, 0);
            Grid.SetColumn(words, 1);
        }
        row.Children.Add(box);
        row.Children.Add(words);
        row.MouseEnter += (_, _) => { if (row.IsHitTestVisible) { box.BorderBrush = Brushes.White; box.Background = White(0x1F); } };
        row.MouseLeave += (_, _) => { if (row.IsHitTestVisible) { box.BorderBrush = White(0xA6); box.Background = Brushes.Transparent; } };
        Tap(row, () => TickNoteCard(t, row, box, tick, words, main));
        return row;
    }

    /// <summary>The bar under it: a piece per to-do (more than <paramref name="most"/>: one whole), the one just done lighting up.</summary>
    private void DrawNoteCardBar(int total, int done, int most, bool moves)
    {
        int had = moves ? Math.Min(_ncDone, total) : done;
        _ncDone = done;
        _ncBar.Children.Clear();
        if (total == 0) return;
        var off = Color.FromArgb(0x30, 255, 255, 255);
        var time = TimeSpan.FromMilliseconds(Dur(300));
        static Border Piece(Brush b) => new() { CornerRadius = new CornerRadius(2), Background = b };
        if (total > most)
        {
            var share = new ScaleTransform((double)done / total, 1);
            if (had != done) share.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation((double)had / total, (double)done / total, time));
            var fill = Piece(new SolidColorBrush(NotesColor));
            fill.RenderTransform = share;
            _ncBar.Children.Add(Piece(new SolidColorBrush(off)));
            _ncBar.Children.Add(fill);
            return;
        }
        var pieces = new UniformGrid { Rows = 1, Margin = new Thickness(-2, 0, -2, 0) };
        for (int i = 0; i < total; i++)
        {
            var b = new SolidColorBrush(i < done ? NotesColor : off);
            if (i < done && i >= had) b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(off, NotesColor, time));
            var p = Piece(b);
            p.Margin = new Thickness(2, 0, 2, 0);
            pieces.Children.Add(p);
        }
        _ncBar.Children.Add(pieces);
    }

    private static string NoteCardWhen(NoteFile f)
    {
        var at = File.GetLastWriteTime(f.Path);
        return at.ToString(at.Date == DateTime.Today ? "HH:mm" : "d MMM", Loc.Culture).Replace(".", "");
    }

    /// <summary>A note without to-dos: how it begins, as many lines as fit.</summary>
    private static TextBlock NoteCardText(NoteFile f, double room)
    {
        const double line = 17;
        int most = Math.Max(1, (int)(room / line));
        var t = new TextBlock { FontSize = 12, LineHeight = line, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Foreground = White(0xDC), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = most * line };
        string head = f.Text.Length > 4000 ? f.Text[..4000] : f.Text;
        var lines = f.IsMarkdown
            ? MarkdownLite.ParseDoc(head).Where(l => !l.Dim && l.Kind != LineKind.Image).Select(l => (title: l.Kind is LineKind.H1 or LineKind.H2 or LineKind.H3,
                text: l.Kind switch { LineKind.Raw => l.RawText.Trim(), LineKind.Bullet => "• " + NoteTasks.Plain(l), LineKind.Numbered => $"{l.Number}. {NoteTasks.Plain(l)}", _ => NoteTasks.Plain(l) }))
            : head.Split('\n').Select(l => (title: false, text: l.Trim()));
        foreach (var (title, text) in lines.Where(l => l.text.Length > 0).Take(most + 1))
        {
            if (t.Inlines.Count > 0) t.Inlines.Add(new LineBreak());
            t.Inlines.Add(title ? new Run(text) { FontWeight = FontWeights.SemiBold, Foreground = Brushes.White } : new Run(text));
        }
        return t;
    }

    // ---------------------------------------------------------------- doing

    /// <summary>Changes the card's note on the disk (what's open and not saved yet goes first); false: nothing was written.</summary>
    private bool EditNoteCard(string path, Func<string, string?> edit)
    {
        try
        {
            if (!NoteIsFree(path)) return false;
            var file = NoteFile.Load(path);
            if (file.ReadOnly || edit(file.Text) is not { } now) return false;
            file.Save(now);
            NotesWindow.Current?.CheckDisk();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); return false; }
    }

    private void TickNoteCard(NoteTasks.Item t, Grid row, Border box, FrameworkElement tick, TextBlock words, bool main)
    {
        row.IsHitTestVisible = false;
        // (written now: the island may close before the to-do is gone)
        if (!EditNoteCard(NoteCardPath, note => NoteTasks.Tick(note, t)))
        {
            CardToast(Card("notes"), Loc.T("notes.keep.failed"));
            UpdateNoteCard(force: true);
            return;
        }
        box.Background = box.BorderBrush = new SolidColorBrush(NotesColor);
        tick.Visibility = Visibility.Visible;
        words.TextDecorations = TextDecorations.Strikethrough;
        var press = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(Dur(300)), KeyFrames = { new EasingDoubleKeyFrame(0.78, KeyTime.FromPercent(0.4)), new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), new BackEase { EasingMode = EasingMode.EaseOut }) } };
        box.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, press);
        box.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, press);
        words.BeginAnimation(OpacityProperty, new DoubleAnimation(0.65, TimeSpan.FromMilliseconds(Dur(300))));
        FaceReact(Mood.Happy, 1.1);
        _ncLeaving++;
        AfterMs(Dur(620), () =>
        {
            var time = TimeSpan.FromMilliseconds(Dur(200));
            var away = new TranslateTransform();
            row.RenderTransform = away;
            away.BeginAnimation(main ? TranslateTransform.YProperty : TranslateTransform.XProperty, new DoubleAnimation(main ? -16 : 18, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
            row.BeginAnimation(OpacityProperty, new DoubleAnimation(0, time));
            AfterMs(Dur(200), () =>
            {
                row.Tag = null; // (gone: nothing slides from its place)
                _ncLeaving--;
                UpdateNoteCard();
                if (_ncLeaving == 0 && Card("notes").Big!.Text == "✓") GlowOutline(NotesColor); // (the last one)
            });
        });
    }

    private void SetNoteCardAdding(bool on, bool keyboard = true)
    {
        if (_ncAdding == on) return;
        _ncAdding = on;
        if (!on) _ncBox.Clear();
        UpdateNoteCard(force: true);
        if (!on) { if (NoteCardTyping) Keyboard.ClearFocus(); }
        else if (keyboard) TakeNoteCardKeyboard();
    }

    /// <summary>The island never takes the keyboard by itself: only for the new to-do (as the Foco tab's name box).</summary>
    private void TakeNoteCardKeyboard()
    {
        if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, true);
        Activate();
        _ncBox.Focus();
        Keyboard.Focus(_ncBox);
    }

    private void AddNoteCardTask()
    {
        string task = _ncBox.Text.Trim(), path = NoteCardPath;
        bool ok;
        if (File.Exists(path)) ok = EditNoteCard(path, note => NoteTasks.Add(note, task));
        else
        {
            // the first one ever: the "Tarefas" note is made, and is the card's from now on (whatever it's called later)
            try { path = NotesStore.Create(Loc.T("card.notes.list")); ok = EditNoteCard(path, note => NoteTasks.Add(note, task)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); ok = false; }
            if (ok) { S.NotesCard = path; CommitNotesSettings(); }
        }
        if (!ok) { CardToast(Card("notes"), Loc.T("notes.keep.failed")); return; } // (what was written stays in the box)
        SoundService.Play(Sfx.Click);
        _ncBox.Clear();
        UpdateNoteCard(force: true);
    }

    /// <summary>The card clicked anywhere else: its note in the Notas tab.</summary>
    private void OpenNoteCard()
    {
        string path = NoteCardPath;
        if (File.Exists(path) && (_noteFile == null || !NotesStore.SamePath(_noteFile.Path, path))) OpenNote(path);
        _userTab = Tab.Notes;
        SelectTab(Tab.Notes, true);
    }

    /// <summary>The card's title clicked: which note it shows.</summary>
    private void OpenNoteCardMenu()
    {
        CloseNoteCardMenu();
        SetNoteCardAdding(false);
        var list = new StackPanel { Width = 200 };
        string now = NoteCardPath;
        void Choice(string path, string title, bool tasks) => list.Children.Add(NotesMenu.Item(tasks ? "\uE73A" : "\uE70B", title, null, () =>
        {
            CloseNoteCardMenu();
            S.NotesCard = path;
            CommitNotesSettings();
            UpdateNoteCard();
        }, on: NotesStore.SamePath(path, now)));
        if (!File.Exists(NoteCardDefault)) Choice(NoteCardDefault, Loc.T("card.notes.list"), true);
        // shortcut: the 30 newest, a search here if someone needs older ones
        foreach (var n in NotesStore.List().Take(30)) Choice(n.Path, n.Title, n.IsList && Path.GetExtension(n.Path).Equals(".md", StringComparison.OrdinalIgnoreCase));
        var at = _ncHead.TranslatePoint(new Point(0, _ncHead.ActualHeight), HomeTab);
        var panel = NotesMenu.Panel(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(90, HomeTab.ActualHeight - 16) });
        panel.HorizontalAlignment = HorizontalAlignment.Left;
        panel.VerticalAlignment = VerticalAlignment.Top;
        panel.MouseLeftButtonUp += (_, e) => e.Handled = true;
        panel.Margin = new Thickness(0);
        panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        panel.Margin = new Thickness(Math.Clamp(at.X - 6, 0, Math.Max(0, HomeTab.ActualWidth - panel.DesiredSize.Width)), Math.Clamp(at.Y + 2, 0, Math.Max(0, HomeTab.ActualHeight - panel.DesiredSize.Height)), 0, 0);
        _ncMenu = new Grid { Background = Brushes.Transparent, Children = { panel } };
        _ncMenu.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseNoteCardMenu(); };
        _ncMenu.MouseWheel += (_, e) => e.Handled = true; // (the page under it stays)
        _ncMenu.IsVisibleChanged += (_, e) => { if (!(bool)e.NewValue) CloseNoteCardMenu(); }; // (the island closed)
        Grid.SetColumnSpan(_ncMenu, WCols);
        Panel.SetZIndex(_ncMenu, 30);
        HomeTab.Children.Add(_ncMenu);
        NotesMenu.Arrive(panel);
    }

    private void CloseNoteCardMenu()
    {
        if (_ncMenu is not { } menu) return;
        _ncMenu = null;
        HomeTab.Children.Remove(menu);
    }
}
