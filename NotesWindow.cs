using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The Notchy Notas window: an ordinary window (taskbar, Alt+Tab) on the island's own glass, a <see cref="BackdropWindow"/>
/// kept right below it (the Windows 11 system acrylic always painted the title bar's strip dark; the Premiere packer
/// moved to this for the same reason). So this window is transparent (layered): watch for stutters on the Intel Arc. Notes of the folder save themselves, as in the island; a file from
/// elsewhere is an ordinary text file: Ctrl+S saves it, and what was typed and not saved when it's left is kept as a
/// draft (<see cref="NoteDrafts"/>) and put back the next time it opens. Same editor as the island (<see cref="NoteEditor"/>).
/// </summary>
public sealed partial class NotesWindow : Window
{
    public static NotesWindow? Current { get; private set; }
    /// <summary>Tests: pinned/recent lists and the window's place are never written to the settings.</summary>
    internal static bool DontCommit;

    private static readonly Color Accent = Color.FromRgb(0xF0, 0x8C, 0xFF), Green = Color.FromRgb(0x5E, 0xD6, 0x7D), Red = Color.FromRgb(0xFF, 0x6B, 0x6B);
    private static readonly Brush T1 = W(0xE6), T2 = W(0xB3), T3 = W(0x77), Line = W(0x14), Veil = W(0x0E), Pill = W(0x1C), Clear = Frozen(Colors.Transparent);
    private static AppSettings S => AppSettings.Current;

    private readonly StackPanel _list = new();
    private readonly TextBox _search, _title, _findBox, _replaceBox;
    private readonly TextBlock _meta, _words, _chars, _lnCol, _tasks, _enc, _zoomText, _status, _statusOld, _findInfo, _barText, _maxGlyph;
    private readonly Border _host = new(), _dot, _findBar, _bar, _root;
    private IntPtr _hwnd;
    private HwndSource? _content; // the WPF content: a see-through child window over the glass (UseGlass)
    private Windows.UI.Composition.Desktop.DesktopWindowTarget? _glassTarget;
    private BackdropShape? _glassShape;
    private FrameworkElement _titleBar = null!;
    private readonly StackPanel _caps;
    private readonly StackPanel _format, _replacePart, _barButtons;
    private readonly Border _wrapBtn, _pinBtn, _deleteBtn, _mdBtn;
    /// <summary>The open note's highlight, behind the list: it glides from row to row.</summary>
    private readonly Border _sel;
    /// <summary>Title, when and text: comes in from the side the note was picked on.</summary>
    private readonly DockPanel _body;
    /// <summary>The list's room (shrinks to nothing when it's put away), the list itself over it, the edge that peeks it.</summary>
    private readonly Border _sideRoom, _sidePanel, _sideEdge, _doc;
    private bool _sideAway;
    /// <summary>A key was pressed since the text last changed (<see cref="KeyLag"/>), and which.</summary>
    private bool _keyPressed;
    private string _keyText = "";
    private DateTime _lagLogged;
    /// <summary>The whole window drawn bigger or smaller (list, buttons, text): <see cref="SetScale"/>.</summary>
    private readonly Grid _grid;
    private readonly TextBlock _scaleText;
    private System.Windows.Controls.Primitives.Popup? _scalePop;
    public static readonly double[] Scales = { 0.9, 1, 1.15, 1.3, 1.5 };
    private readonly TextBlock _pinText;
    private readonly DispatcherTimer _saveTimer = new() { Interval = SaveWait };
    private static readonly TimeSpan SaveWait = TimeSpan.FromMilliseconds(700);
    /// <summary>The note the text of the last one had to be kept in, to be told in the next.</summary>
    private string? _aside;
    private readonly DispatcherTimer _barTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer _countTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private NoteEditor? _editor;
    private Grid? _page;
    private NoteFile? _file;
    private bool _dirty, _failed, _wrap = S.NotesWrap;
    private double _zoom = S.NotesZoom;
    internal static readonly double[] Zooms = { 0.9, 1, 1.1, 1.2, 1.4 };
    /// <summary>A note "Nova nota" made here: left empty, it's removed when you go to another one.</summary>
    private string? _created;

    /// <summary>Opens the window (or brings it forward) on <paramref name="path"/>; null keeps the one it has (first time: the first pinned / newest note).</summary>
    public static NotesWindow Open(string? path = null)
    {
        var w = Current ?? new NotesWindow();
#if DEBUG
        // tests while the person uses the PC: behind everything, never taking the focus
        if (TestQuiet)
        {
            w.ShowActivated = false;
            w.WindowState = WindowState.Normal;
            w.Topmost = TestOnTop;
            w.Show();
            if (!TestOnTop) w.SendBehind();
            if (path != null || w._file == null) w.OpenFile(path);
            return w;
        }
#endif
        if (!w.IsVisible) w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
        if (path != null || w._file == null) w.OpenFile(path);
        return w;
    }

    /// <summary>The window with a new note, its name ready to type (the tray's "Nova nota").</summary>
    public static void OpenNew() => Open().NewNote();

    private NotesWindow()
    {
        Current = this;
        Title = Loc.T("notes.window");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        Foreground = T1;
        // A real framed window (Windows' own maximize/minimize animations, shadow and round corners) with the island's
        // glass drawn in it and the WPF content in a see-through child window above it (UseGlass). (A separate glass
        // window behind used to lag and flicker when maximizing; DWM's acrylic turns flat while the window is inactive
        // and Windows paints its caption band over it.)
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 560;
        MinHeight = 360;
        Background = Clear;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            // (the content decides what is title bar: ContentHit; this only has to reach below it at any scale)
            CaptionHeight = 120, ResizeBorderThickness = new Thickness(6), CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(-1), UseAeroCaptionButtons = false,
        });
        Place();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            NotesIcon.Apply(this, _hwnd);
            UseGlass(_hwnd);
            HwndSource.FromHwnd(_hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                // maximized: the monitor's work area, not all of it (a window without a frame would cover the taskbar)
                if (msg == 0x0024 /* WM_GETMINMAXINFO */) FitMaximized(h, l);
                // the window moved (also pulled by the left/top edge): WPF draws the see-through content window at the screen
                // position it last heard of, so tell it (it doesn't hear of its parent moving)
                if (msg == 0x0003 /* WM_MOVE */ && _content != null)
                    SetWindowPos(_content.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0004 | 0x0010 | 0x0020 /* NOSIZE | NOZORDER | NOACTIVATE | FRAMECHANGED */);
                if (msg == 0x0005 /* WM_SIZE */ && w != 1 /* minimized: a sliver of a size; laid out to it, the note lost its place */) FitContent((int)((long)l & 0xFFFF), (int)(((long)l >> 16) & 0xFFFF));
                if (msg is 0x0231 /* WM_ENTERSIZEMOVE */ or 0x0232 /* WM_EXITSIZEMOVE */)
                {
                    _sizing = msg == 0x0231;
                    GetClientRect(h, out var c);
                    FitContent(c.Right, c.Bottom);
                }
                // the keyboard belongs to the content window (its own last focused element comes back with it)
                if (msg == 0x0007 /* WM_SETFOCUS */ && _content != null) SetFocus(_content.Handle);
                return IntPtr.Zero;
            });
        };

        var grid = _grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        grid.RowDefinitions.Add(new RowDefinition());
        _root = new Border
        {
            Child = grid, Background = _glassVeil, // (corners, border and shadow: Windows')
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, // (sized by FitContent)
        };
        // (the content lives in its own window: what the window would pass down has to be set on it)
        System.Windows.Documents.TextElement.SetFontFamily(_root, FontFamily);
        System.Windows.Documents.TextElement.SetForeground(_root, Foreground);

        // ---- title bar: icon, name, Windows' three buttons
        var bar = new DockPanel { Margin = new Thickness(14, 0, 0, 0) };
        _maxGlyph = Glyph("", 10, T2);
        var close = Caption("", Close);
        var max = Caption("", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        max.Child = _maxGlyph;
        var min = Caption("", () => WindowState = WindowState.Minimized);
        _gear = GearButton();
        _caps = new StackPanel { Orientation = Orientation.Horizontal, Children = { _gear, min, max, close } };
        var caps = NotesMotion.Glide(_caps, new Size(36, 28), 9, b => b == close ? Color.FromRgb(0xC4, 0x2B, 0x1C) : ((SolidColorBrush)Pill).Color);
        DockPanel.SetDock(caps, Dock.Right);
        bar.Children.Add(caps);
        // a rounded pill (not the caption buttons' full-height square: the window's corners are round)
        var sideBtn = new Border
        {
            Width = 30, Height = 26, CornerRadius = new CornerRadius(8), Background = Clear, Margin = new Thickness(-6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center, Child = Glyph("\uE700", 11, T2),
        };
        SetTip(sideBtn, Loc.T("notes.side") + " (Ctrl+\\)");
        WindowChrome.SetIsHitTestVisibleInChrome(sideBtn, true);
        var sideBg = new SolidColorBrush(Colors.Transparent);
        sideBtn.Background = sideBg;
        sideBtn.MouseEnter += (_, _) => sideBg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x1C, 255, 255, 255), TimeSpan.FromMilliseconds(150)));
        sideBtn.MouseLeave += (_, _) => sideBg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Colors.Transparent, TimeSpan.FromMilliseconds(150)));
        sideBtn.MouseLeftButtonUp += (_, e) => { e.Handled = true; SetSideAway(!_sideAway); };
        bar.Children.Add(sideBtn);
        var appIcon = new Image { Source = NotesIcon.Render(32), Width = 16, Height = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(appIcon);
        bar.Children.Add(new TextBlock { Text = Loc.T("notes.window"), FontSize = 12, Foreground = T2, VerticalAlignment = VerticalAlignment.Center });
        grid.Children.Add(bar);
        _titleBar = bar;
        StateChanged += (_, _) =>
        {
            // (maximized, the window is exactly the work area: FitMaximized)
            _maxGlyph.Text = WindowState == WindowState.Maximized ? "" : "";
        };

        var main = new Grid();
        Grid.SetRow(main, 1);
        grid.Children.Add(main);
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.ColumnDefinitions.Add(new ColumnDefinition());

        // ---- left: "Nova nota", search, the lists (over its room, so it can be put away and peeked from the edge)
        var side = new DockPanel { Margin = new Thickness(12, 6, 12, 12) };
        _sideRoom = new Border { Width = SideWidth };
        main.Children.Add(_sideRoom);
        _sidePanel = new Border { Width = SideWidth, HorizontalAlignment = HorizontalAlignment.Left, Child = side, CornerRadius = new CornerRadius(12), RenderTransform = new TranslateTransform() };
        Grid.SetColumnSpan(_sidePanel, 2);
        Panel.SetZIndex(_sidePanel, 2);
        _sideEdge = new Border { Width = 10, HorizontalAlignment = HorizontalAlignment.Left, Background = Clear, Visibility = Visibility.Collapsed };
        Grid.SetColumnSpan(_sideEdge, 2);
        Panel.SetZIndex(_sideEdge, 3);
        _sideEdge.MouseEnter += (_, _) => Peek(true);
        _sidePanel.MouseLeave += (_, _) => { if (_sideAway) Peek(false); };
        main.Children.Add(_sidePanel);
        main.Children.Add(_sideEdge);
        var newRow = new DockPanel();
        var newKey = new TextBlock { Text = "Ctrl+N", FontSize = 11, Foreground = Frozen(Color.FromArgb(0x99, 0xFA, 0xD6, 0xFF)), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(newKey, Dock.Right);
        newRow.Children.Add(newKey);
        var plus = Glyph("", 11, Frozen(Color.FromRgb(0xFA, 0xD6, 0xFF)));
        plus.Margin = new Thickness(0, 0, 8, 0);
        newRow.Children.Add(plus);
        newRow.Children.Add(new TextBlock { Text = Loc.T("notes.new"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Frozen(Color.FromRgb(0xFA, 0xD6, 0xFF)), VerticalAlignment = VerticalAlignment.Center });
        var newBtn = new Border
        {
            BorderBrush = Frozen(Color.FromArgb(0x44, Accent.R, Accent.G, Accent.B)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(13), Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand, Child = newRow,
        };
        NotesMotion.Lift(newBtn, Accent, Color.FromArgb(0x26, Accent.R, Accent.G, Accent.B), Color.FromArgb(0x3D, Accent.R, Accent.G, Accent.B));
        newBtn.MouseLeftButtonUp += (_, e) => { e.Handled = true; NewNote(); };
        DockPanel.SetDock(newBtn, Dock.Top);
        side.Children.Add(newBtn);

        _search = Box(Loc.T("notes.search"), out var searchBox, "");
        searchBox.Margin = new Thickness(0, 0, 0, 6);
        _search.TextChanged += (_, _) => RenderList();
        _search.KeyDown += (_, e) => { if (e.Key == Key.Escape) { _search.Text = ""; _editor?.Focus(); } };
        DockPanel.SetDock(searchBox, Dock.Top);
        side.Children.Add(searchBox);
        _sel = new Border
        {
            Background = W(0x16), BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        // (the bar stands in the panel's own margin, beside the notes)
        var listScroll = new GlideScrollViewer { Content = new Grid { Margin = new Thickness(0, 0, 10, 0), Children = { _sel, _ghosts, _list } }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(0, 0, -10, 0) };
        ScrollPolish.Fade(listScroll, horizontal: false);
        ScrollPolish.Glow(listScroll);
        side.Children.Add(listScroll);

        // ---- right: the open note
        var doc = _doc = new Border { Margin = new Thickness(0, 0, 12, 12), Background = Veil, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16) };
        Grid.SetColumn(doc, 1);
        main.Children.Add(doc);
        var page = _page = new Grid();
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            page.RowDefinitions.Add(new RowDefinition { Height = h });
        doc.Child = page;

        // tools: formatting (notes) or word wrap (.txt) on the left; open, pin, recycle bin on the right
        var tools = new DockPanel { Margin = new Thickness(10, 8, 10, 8) };
        var toolBar = new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = tools };
        page.Children.Add(toolBar);
        _deleteBtn = Btn("", null, Loc.T("notes.delete"), DeleteNote);
        _pinText = new TextBlock { FontSize = 11.5, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _pinBtn = Btn("", null, "", TogglePin);
        ((StackPanel)_pinBtn.Child).Children.Add(_pinText);
        var openBtn = Btn("", null, Loc.T("notes.open") + " (Ctrl+O)", OpenDialog);
        _claudeBtn = ClaudeButton();
        foreach (var b in new[] { _deleteBtn, _pinBtn, openBtn, _claudeBtn }) { DockPanel.SetDock(b, Dock.Right); tools.Children.Add(b); }
        _format = new StackPanel { Orientation = Orientation.Horizontal };
        _format.Children.Add(_boldBtn = Btn("", null, Loc.T("notes.bold") + " (Ctrl+B)", () => _editor?.ToggleBold()));
        _format.Children.Add(_italicBtn = Btn("", null, Loc.T("notes.italic") + " (Ctrl+I)", () => _editor?.ToggleItalic()));
        _format.Children.Add(_strikeBtn = Btn("", null, Loc.T("notes.strike") + " (Ctrl+Shift+X)", () => _editor?.ToggleStrike()));
        _format.Children.Add(new Border { Width = 1, Height = 16, Background = Line, Margin = new Thickness(4, 0, 4, 0) });
        Border? heading = null;
        heading = _headBtn = Btn("", "H", Loc.T("notes.heading"), () => ShowKinds(heading!, ("H1", "notes.h1", LineKind.H1), ("H2", "notes.h2", LineKind.H2), ("H3", "notes.h3", LineKind.H3)));
        ((StackPanel)heading.Child).Children.Add(Glyph("\ue70d", 8, T3));
        ((FrameworkElement)((StackPanel)heading.Child).Children[^1]).Margin = new Thickness(5, 1, 0, 0);
        _format.Children.Add(heading);
        Border? lists = null;
        lists = Btn("", null, Loc.T("notes.lists"), () => ShowKinds(lists!, ("•", "notes.bullet", LineKind.Bullet), ("1.", "notes.numbered", LineKind.Numbered)));
        ((StackPanel)lists.Child).Children.Add(Glyph("", 8, T3));
        ((FrameworkElement)((StackPanel)lists.Child).Children[^1]).Margin = new Thickness(5, 1, 0, 0);
        _format.Children.Add(_listBtn = lists);
        _format.Children.Add(_checkBtn = Btn("", null, Loc.T("notes.check"), () => _editor?.SetKind(LineKind.Check)));
        _format.Children.Add(new Border { Width = 1, Height = 16, Background = Line, Margin = new Thickness(4, 0, 4, 0) });
        _format.Children.Add(_linkBtn = Btn("", null, Loc.T("notes.link") + " (Ctrl+K)", () => _editor?.AskLink()));
        _format.Children.Add(Btn("\uEB9F", null, Loc.T("notes.image"), PickImages));
        _format.Children.Add(Btn("", null, Loc.T("notes.clearfmt"), () => _editor?.ClearFormat()));
        tools.Children.Add(_format);
        _wrapBtn = Btn("", Loc.T("notes.wrap"), "", () => SetWrap(!_wrap));
        Act(_wrapBtn, _wrap);
        _mdBtn = MdButton();
        SetupMore(toolBar, tools);
        tools.Children.Add(new Border()); // (the last child fills: keeps the buttons on the left)

        // find / replace (Ctrl+F / Ctrl+H)
        var find = new DockPanel { Margin = new Thickness(10, 6, 10, 6) };
        _findBar = new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1), Visibility = Visibility.Collapsed };
        Grid.SetRow(_findBar, 1);
        page.Children.Add(_findBar);
        var closeFind = Btn("", null, "Esc", CloseFind);
        DockPanel.SetDock(closeFind, Dock.Right);
        find.Children.Add(closeFind);
        _findBox = Box(Loc.T("notes.find"), out var findWrap, "");
        findWrap.Width = 190;
        find.Children.Add(findWrap);
        find.Children.Add(Btn("", null, Loc.T("notes.findnext") + " (Enter)", () => FindNext()));
        _replaceBox = Box(Loc.T("notes.replace"), out var replaceWrap, "");
        replaceWrap.Width = 190;
        replaceWrap.Margin = new Thickness(10, 0, 2, 6);
        _replacePart = new StackPanel { Orientation = Orientation.Horizontal, Children = { replaceWrap } };
        _replacePart.Children.Add(Btn("", Loc.T("notes.replace1"), "", ReplaceNext));
        _replacePart.Children.Add(Btn("", Loc.T("notes.replaceall"), "", ReplaceAll));
        foreach (var b in _replacePart.Children.OfType<Border>().Skip(1)) b.Margin = new Thickness(0, 0, 2, 6);
        _findBar.Child = new StackPanel { Children = { find, _replacePart } }; // (replacing: a second line)
        _findInfo = new TextBlock { FontSize = 11, Foreground = T3, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        find.Children.Add(_findInfo);
        _findBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; FindNext(); } else if (e.Key == Key.Escape) { e.Handled = true; CloseFind(); } };
        _replaceBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; ReplaceNext(); } else if (e.Key == Key.Escape) { e.Handled = true; CloseFind(); } };
        _findBox.TextChanged += (_, _) => { _findInfo.Text = ""; _editor?.MarkAll(_findBox.Text); };

        // a line on top for "changed outside" / "draft put back"
        var barDock = new DockPanel { Margin = new Thickness(14, 7, 10, 7) };
        _bar = new Border { Background = Frozen(Color.FromArgb(0x1A, Accent.R, Accent.G, Accent.B)), Child = barDock, Visibility = Visibility.Collapsed };
        Grid.SetRow(_bar, 2);
        page.Children.Add(_bar);
        _barButtons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(_barButtons, Dock.Right);
        barDock.Children.Add(_barButtons);
        _barText = new TextBlock { FontSize = 11.5, Foreground = T1, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        barDock.Children.Add(_barText);

        // the page: title, when, text
        var body = _body = new DockPanel { Margin = new Thickness(34, 20, 20, 4) };
        Grid.SetRow(body, 3);
        page.Children.Add(body);
        _title = new TextBox
        {
            Background = Clear, BorderThickness = new Thickness(0), Foreground = T1, CaretBrush = Br(Accent), SelectionBrush = Br(Accent),
            FontSize = 24, FontWeight = FontWeights.SemiBold, Padding = new Thickness(-2, 0, 0, 0), FocusVisualStyle = null,
        };
        _title.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; _editor?.Focus(); }
            else if (e.Key == Key.Escape) { e.Handled = true; _title.Text = TitleOf(_file); _editor?.Focus(); }
        };
        _title.LostKeyboardFocus += (_, _) => RenameNote();
        TypingSound.Attach(_title);
        DockPanel.SetDock(_title, Dock.Top);
        body.Children.Add(_title);
        _meta = new TextBlock { FontSize = 11, Foreground = T3, TextTrimming = TextTrimming.CharacterEllipsis };
        var metaRow = BuildMetaRow(); // (NotesWindow.Tags.cs)
        DockPanel.SetDock(metaRow, Dock.Top);
        body.Children.Add(metaRow);
        body.Children.Add(_host);

        // footer: words, to-dos, encoding, zoom; "Salvo" on the right
        var foot = new DockPanel { Margin = new Thickness(14, 7, 14, 7) };
        page.Children.Add(new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Child = foot });
        Grid.SetRow((UIElement)page.Children[^1], 4);
        _status = new TextBlock { FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
        _dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 1, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        _statusOld = new TextBlock { FontSize = 10.5, Opacity = 0 };
        // (as wide as the two it changes between all the time, so the dot stays put; the one leaving takes no room)
        var statusBox = new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { new Canvas { Children = { _statusOld } }, _status } };
        foreach (string key in new[] { "notes.saved", "notes.editing" }) statusBox.Children.Add(new TextBlock { Text = Loc.T(key), FontSize = 10.5, Visibility = Visibility.Hidden });
        var saved = new StackPanel { Orientation = Orientation.Horizontal, Children = { _dot, statusBox } };
        DockPanel.SetDock(saved, Dock.Right);
        foot.Children.Add(saved);
        _words = FootText();
        _chars = FootText();
        _lnCol = FootText();
        _lnCol.Cursor = Cursors.Hand;
        SetTip(_lnCol, Loc.T("notes.goto") + " (Ctrl+G)");
        _lnCol.MouseLeftButtonUp += (_, e) => { e.Handled = true; _editor?.AskLine(); };
        _tasks = FootText();
        _enc = FootText();
        _zoomText = FootText();
        _zoomText.Cursor = Cursors.Hand;
        SetTip(_zoomText, "Ctrl+0");
        _zoomText.MouseLeftButtonUp += (_, _) => Zoom(S.NotesZoom);
        _scaleText = FootText();
        _scaleText.Cursor = Cursors.Hand;
        SetTip(_scaleText, Loc.T("notes.scale.tip"));
        _scaleText.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowScales(); };
        foot.Children.Add(new WrapPanel { Height = 15, ClipToBounds = true, Children = { _words, _chars, _lnCol, _tasks, _enc, _zoomText, _scaleText } }); // (one line: what has no room wraps out of sight, whole)

        _saveTimer.Tick += (_, _) => Flush();
        _barTimer.Tick += (_, _) => { if (!_bar.IsMouseOver) HideBar(); }; // (the mouse on it, perhaps about to click: next time round)
        _countTimer.Tick += (_, _) => { _countTimer.Stop(); UpdateCounts(); };
        SetupSettings(page);
        SetupTips(grid);
        _root.PreviewKeyDown += OnKey;
        _root.PreviewTextInput += (_, e) => _keyText = e.Text;
        _root.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            Zoom(_zoom + (e.Delta > 0 ? 0.1 : -0.1));
        };
        Activated += (_, _) => CheckDisk();
        Closing += (_, _) => { LeaveFile(); DropEmptyCreated(null); SavePlace(); };
        // files dragged in open here (before the editor, which would paste them into the text)
        _root.AllowDrop = true;
        _root.PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop) || OverEditor(e) && _editor!.TakesDrop(e.Data)) return;
            e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] f && f.Any(File.Exists) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        _root.PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || OverEditor(e) && _editor!.TakesDrop(e.Data)) return;
            e.Handled = true;
            // pictures go in the open note wherever they fall (the rest of the window: under the caret's line)
            if (NotePictures.Files(e.Data) is { Count: > 0 } pics && _file?.ReadOnly == false) { AddImages(pics); Activate(); return; }
            foreach (var f in files.Where(File.Exists)) OpenFile(f);
            Activate();
        };
        if (S.NotesSideAway) SetSideAway(true, animate: false);
        SetScale(S.NotesScale, animate: false);
        Loaded += (_, _) => RevealGlass();
        Closed += (_, _) =>
        {
            _content?.Dispose();
            _glassTarget?.Dispose();
            if (Current == this) Current = null;
        };
    }

    // ---------------------------------------------------------------- open / save

    private static bool InFolder(string path) => NotesStore.Has(path);

    private bool IsNote => _file != null && InFolder(_file.Path);

    private static string TitleOf(NoteFile? f) => f == null ? "" : InFolder(f.Path) ? f.Title : Path.GetFileName(f.Path);

    /// <summary>Opens a file here; null = the first pinned note, else the newest, else a new empty one (written on its first letter).</summary>
    public void OpenFile(string? path, bool keepCreated = false)
    {
        LeaveFile();
        _memory.Keep(_file?.Path, _editor);
        DropEmptyCreated(keepCreated ? path : null);
        if (path != null && !File.Exists(path))
        {
            S.NotesRecent.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            path = null;
        }
        string? problem = null;
        if (path != null && !NoteFile.IsText(path))
        {
            problem = Loc.F("notes.nottext", Path.GetFileName(path));
            S.NotesRecent.RemoveAll(p => Same(p, path));
            path = null;
        }
        path ??= S.NotesPinned.FirstOrDefault(p => File.Exists(p) && InFolder(p)) ?? NotesStore.List().FirstOrDefault()?.Path;
        NoteFile file;
        try { file = path != null ? NoteFile.Load(path) : NewEmpty(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            problem = Loc.F("notes.cantopen", Path.GetFileName(path!));
            file = NewEmpty();
        }
        // the text comes from the side the note was picked on (lower in the list: from below)
        var was = NotesMotion.Read(_list, _sel);
        int dir = _file != null && !Same(_file.Path, file.Path) && was.Rows.TryGetValue(file.Path, out double to) && was.Rows.TryGetValue(_file.Path, out double from) ? Math.Sign(to - from) : 0;
        _file = file;
        _dirty = _failed = false;
        if (!InFolder(file.Path)) Remember(file.Path);

        // a big text (a log...): the light viewer, a text box lays out every line before showing it (6 MB held the app 6 s)
        bool huge = file.Text.Length > NoteFile.MaxEditBytes;
        // what was typed here and not saved last time comes back
        string? draft = NoteDrafts.Read(file.Path);
        string text = draft != null && !file.ReadOnly ? draft : file.Text;
        var back = huge ? null : _memory.Take(file.Path, file.IsMarkdown, text);
        var ed = back ?? NewEditor(file, huge);
        ed.ReadOnly = file.ReadOnly;
        ed.Wrap = _wrap;
        NotePeek.Drop(_grid);
        ed.LayoutTransform = new ScaleTransform(_zoom, _zoom);
        if (back == null) ed.Text = text;
        HideBar();
        if (draft != null)
        {
            if (draft != file.Text && !file.ReadOnly)
            {
                _dirty = true;
                ShowBar(Loc.T("notes.draft"), (Loc.T("notes.discard"), DiscardDraft));
            }
            else NoteDrafts.Delete(file.Path);
        }
        if (_aside != null) problem ??= Loc.F("notes.aside", _aside);
        _aside = null;
        if (problem != null) ShowBar(problem);
        else if (file.ReadOnly) ShowBar(Loc.T("notes.ro"));
        _editor = ed;
        _host.Child = ed;
        _host.Margin = new Thickness(file.IsMarkdown ? -6 : -2, 0, 0, 0); // (each editor's own inner gap: the text lines up with the title)
        _title.Text = TitleOf(file);
        _title.IsReadOnly = !IsNote;
        _format.Visibility = file.IsMarkdown && !file.ReadOnly ? Visibility.Visible : Visibility.Collapsed;
        _wrapBtn.Visibility = file.IsMarkdown || huge ? Visibility.Collapsed : Visibility.Visible;
        _mdBtn.Visibility = file.IsMarkdown || file.ReadOnly ? Visibility.Collapsed : Visibility.Visible;
        _claudeBtn!.Visibility = file.ReadOnly || huge ? Visibility.Collapsed : Visibility.Visible;
        CloseClaude(); // (its answer was about the other note)
        NotesMotion.Enter(_body, dir, 22);
        Title = $"{TitleOf(file)} - {Loc.T("notes.window")}";
        UpdateMeta();
        UpdateStatus();
        UpdateCounts();
        RenderList();
        Dispatcher.InvokeAsync(() => { if (IsActive && !_search.IsKeyboardFocused) ed.Focus(); }, DispatcherPriority.Input);
    }

    private readonly NoteMemory _memory = new();

    private NoteEditor NewEditor(NoteFile file, bool huge)
    {
        var ed = huge ? NoteEditor.Viewer(file.Text, Accent, 14) : new NoteEditor(file.IsMarkdown, Accent, 14) { Folder = Path.GetDirectoryName(Path.GetFullPath(file.Path))! };
        ed.PictureOpened += (from, shown, picture) => NotePeek.Open(_grid, from, shown, picture, 12);
        ed.PictureInPlain += () => OfferMd(() => _editor?.PastePicture());
        ed.PictureFailed += () => { ShowBar(Loc.T("notes.image.failed")); _barTimer.Start(); };
        ed.Changed += () =>
        {
            if (ed != _editor) return; // (one put away, finishing something)
            KeyLag();
            _dirty = true;
            if (IsNote) { _saveTimer.Stop(); _saveTimer.Start(); }
            _countTimer.Stop();
            _countTimer.Start();
            UpdateStatus();
            ShowFormats(); // (a format applied keeps the caret where it was)
        };
        ed.CaretMoved += () => { if (ed == _editor) ShowCaret(); };
        return ed;
    }

    private static NoteFile NewEmpty() => NoteFile.Empty(NotesStore.FreeName(NotesStore.Folder, Loc.T("notes.new"), ".md"));

    /// <summary>Going to another file (or closing): a note is written now, a file from elsewhere keeps what wasn't saved as a draft.</summary>
    private void LeaveFile()
    {
        if (IsNote)
        {
            Flush();
            _saveTimer.Stop();
            // changed outside and not answered, or the file is stuck: what's written here goes to a note of its own
            if (_dirty && _file is { ReadOnly: false } && _editor != null)
                try { _aside = _file.SaveAside(_editor.Text).Title; _dirty = false; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); NoteDrafts.Write(_file.Path, _editor.Text); }
            return;
        }
        _saveTimer.Stop();
        if (_dirty && _file != null && _editor != null) NoteDrafts.Write(_file.Path, _editor.Text);
        _dirty = false;
    }

    /// <summary>The app is closing: nothing typed is lost.</summary>
    internal void SaveForExit() => LeaveFile();

    /// <summary>A note saves itself (this runs a moment after typing stops); a file from elsewhere only on Ctrl+S.</summary>
    internal void Flush()
    {
        _saveTimer.Stop();
        if (!IsNote) return;
        Write();
    }

    private void Write()
    {
        if (!_dirty || _file == null || _editor == null || _file.ReadOnly) return;
        bool isNew = !File.Exists(_file.Path);
        _saveTimer.Interval = SaveWait;
        try
        {
            string text = _editor.Text;
            if (_file.Overtaken(text))
            {
                _failed = true;
                AskChanged();
                UpdateStatus();
                return;
            }
            _file.Save(text);
            _dirty = _failed = false;
            NoteDrafts.Delete(_file.Path);
            HideBar();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_failed) App.Log(ex);
            _failed = true;
            if (IsNote) { _saveTimer.Interval = TimeSpan.FromSeconds(3); _saveTimer.Start(); } // (again by itself, without waiting for the next key)
        }
        UpdateStatus();
        if (isNew && !_failed) RenderList();
    }

    /// <summary>Ctrl+S: a file that can't be written (read-only) goes to "Salvar como".</summary>
    private void Save()
    {
        if (_file == null) return;
        if (_file.ReadOnly) { SaveAs(); return; }
        Write();
    }

    private static bool OverEditor(DragEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is NoteEditor) return true;
        return false;
    }

    /// <summary>The bar's picture button.</summary>
    private void PickImages()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = $"{Loc.T("notes.image.filter")}|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp;*.tif;*.tiff" };
        if (dlg.ShowDialog(this) == true) AddImages(dlg.FileNames.Where(NotePictures.IsPicture).ToList());
    }

    private void AddImages(List<string> files)
    {
        if (_file?.IsMarkdown == false) OfferMd(() => _editor?.AddFiles(files));
        else _editor?.AddFiles(files);
    }

    /// <summary>A .txt can't hold a picture: the bar offers to make it a .md and put it in.</summary>
    private void OfferMd(Action then)
    {
        ShowBar(Loc.T("notes.image.plain"), (Loc.T("notes.tomd"), () =>
        {
            ConvertToMd();
            if (_file?.IsMarkdown == true) then();
        }));
        _barTimer.Start();
    }

    private void SaveAs()
    {
        if (_file == null || _editor == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = Path.GetFileName(_file.Path), DefaultExt = _file.IsMarkdown ? ".md" : ".txt",
            Filter = $"{Loc.T("notes.filter")}|*.md;*.txt;*.markdown|{Loc.T("notes.filter.all")}|*.*",
            InitialDirectory = Path.GetDirectoryName(_file.Path),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var copy = _file.SaveAs(dlg.FileName, _editor.Text);
            if (_file.IsMarkdown)
            {
                try { NotePictures.CopyUsed(_editor.Text, Path.GetDirectoryName(_file.Path)!, Path.GetDirectoryName(copy.Path)!); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); } // (the note is saved; the picture shows as not found)
            }
            if (!IsNote) NoteDrafts.Delete(_file.Path); // (what wasn't saved there is in the new file now)
            _dirty = false;
            _saveTimer.Stop();
            OpenFile(copy.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            ShowBar(Loc.F("notes.cantsave", Path.GetFileName(dlg.FileName)));
        }
    }

    private void OpenDialog()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = $"{Loc.T("notes.filter")}|*.md;*.txt;*.markdown|{Loc.T("notes.filter.all")}|*.*",
            InitialDirectory = _file != null && !IsNote ? Path.GetDirectoryName(_file.Path) : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) == true) OpenFile(dlg.FileName);
    }

    private void NewNote()
    {
        LeaveFile();
        // the empty note you're already on is the new note
        if (IsNote && _editor != null && _editor.Text.Length == 0 && !File.Exists(_file!.Path)) { FocusTitle(); return; }
        string path;
        try { path = NotesStore.Create(Loc.T("notes.new")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); return; }
        OpenFile(path);
        _created = path;
        FocusTitle();
    }

    private void FocusTitle() => Dispatcher.InvokeAsync(() => { _title.Focus(); _title.SelectAll(); }, DispatcherPriority.Input);

    private void DropEmptyCreated(string? except)
    {
        string? p = _created;
        if (p == null || string.Equals(p, except, StringComparison.OrdinalIgnoreCase)) return;
        _created = null;
        try
        {
            if (File.Exists(p) && new FileInfo(p).Length == 0)
            {
                File.Delete(p);
                S.NoteGone(p);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
    }

    /// <summary>The title box (notes only): renames the file; the name is the title, as in Obsidian.</summary>
    private void RenameNote()
    {
        if (_file == null || !IsNote) return;
        string want = _title.Text.Trim();
        if (want.Length == 0 || want == _file.Title) { _title.Text = _file.Title; return; }
        Flush();
        string old = _file.Path;
        try
        {
            string now = _file.Rename(want);
            int pin = S.NotesPinned.FindIndex(p => string.Equals(p, old, StringComparison.OrdinalIgnoreCase));
            if (pin >= 0) S.NotesPinned[pin] = now;
            if (S.NoteMoved(old, now) | pin >= 0) Commit();
            if (string.Equals(_created, old, StringComparison.OrdinalIgnoreCase)) _created = now;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
        _title.Text = _file.Title;
        Title = $"{_file.Title} - {Loc.T("notes.window")}";
        RenderList();
    }

    private void TogglePin()
    {
        if (_file == null || !IsNote) return;
        Flush();
        if (!File.Exists(_file.Path)) return; // (nothing to pin until it has a letter)
        int i = S.NotesPinned.FindIndex(p => string.Equals(p, _file.Path, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) S.NotesPinned.RemoveAt(i); else S.NotesPinned.Insert(0, _file.Path);
        if (string.Equals(_created, _file.Path, StringComparison.OrdinalIgnoreCase)) _created = null; // (pinned: kept even empty)
        Commit();
        double was = _pinText.ActualWidth;
        UpdateMeta();
        RenderList();
        // the word changes softly while the button glides to its width; pinned, it also lights up
        _pinText.BeginAnimation(OpacityProperty, NotesMotion.Later(0, 1, 180, 40));
        _pinText.BeginAnimation(WidthProperty, null);
        _pinText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = new DoubleAnimation(was, _pinText.DesiredSize.Width - _pinText.Margin.Left, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        width.Completed += (_, _) => FitToolsSoon();
        _pinText.BeginAnimation(WidthProperty, width);
        NotesMotion.Pop((FrameworkElement)((Panel)_pinBtn.Child).Children[0], 0.6);
        _pinBtn.Effect = null;
        if (i >= 0) return;
        NotesMotion.Glow(_sel, Accent);
        // (on the button's own brush: whatever it has to show next just takes over)
        ((SolidColorBrush)_pinBtn.Background).BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x70, Accent.R, Accent.G, Accent.B), ((SolidColorBrush)Pill).Color, TimeSpan.FromMilliseconds(700)));
        var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = Accent, BlurRadius = 20, ShadowDepth = 0, Opacity = 0.8 };
        _pinBtn.Effect = glow;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(700));
        fade.Completed += (_, _) => { if (_pinBtn.Effect == glow) _pinBtn.Effect = null; };
        glow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, fade);
    }

    /// <summary>The note goes to the Recycle Bin (it can be brought back from there).</summary>
    private void DeleteNote()
    {
        if (_file == null || !IsNote) return;
        string path = _file.Path;
        _saveTimer.Stop();
        if (File.Exists(path))
        {
            if (_dirty && _editor != null) { try { _file.Save(_editor.Text); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); } }
            try { Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { App.Log(ex); return; }
        }
        if (S.NoteGone(path)) Commit();
        _created = null;
        _dirty = false;
        _file = null;
        _leaving = Leaving.Side;
        OpenFile(null);
    }

    /// <summary>A file from elsewhere goes on top of "Arquivos recentes" (ten at most).</summary>
    private void Remember(string path)
    {
        S.NotesRecent.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        S.NotesRecent.Insert(0, path);
        if (S.NotesRecent.Count > 10) S.NotesRecent.RemoveRange(10, S.NotesRecent.Count - 10);
        Commit();
    }

    private static void Commit() { if (!DontCommit) AppSettings.Commit(); }

    // ---------------------------------------------------------------- changed outside, drafts

    /// <summary>The window comes forward: the file changed by someone else is read again (or, with changes here, you choose).</summary>
    internal void CheckDisk()
    {
        if (_file == null || !File.Exists(_file.Path) || !_file.ChangedOnDisk()) { RenderList(); return; }
        if (!_dirty) { OpenFile(_file.Path, keepCreated: true); return; }
        AskChanged();
    }

    internal void FolderChanged()
    {
        if (IsNote && !_dirty && !File.Exists(_file!.Path)) OpenFile(null);
        else RenderList();
    }

    private void AskChanged()
    {
        if (_bar.IsVisible && _bar.Tag is not "closing" && _barText.Text == Loc.T("notes.changed")) return; // (already asking)
        ShowBar(Loc.T("notes.changed"),
            (Loc.T("notes.reload"), () => { _dirty = false; NoteDrafts.Delete(_file!.Path); OpenFile(_file.Path, keepCreated: true); }),
            (Loc.T("notes.keep"), () => { _file?.AcceptDiskStamp(); _failed = false; HideBar(); Flush(); UpdateStatus(); }));
    }

    private void DiscardDraft()
    {
        if (_file == null) return;
        NoteDrafts.Delete(_file.Path);
        _dirty = false;
        OpenFile(_file.Path);
    }

    /// <summary>The line over the note. It stays until it's answered or the note changes; news that can just go by itself starts <see cref="_barTimer"/> after it.</summary>
    private void ShowBar(string text, params (string label, Action act)[] buttons)
    {
        _barTimer.Stop();
        _barText.Text = text;
        _barButtons.Children.Clear();
        foreach (var (label, act) in buttons) _barButtons.Children.Add(Btn("", label, "", act));
        Reveal(_bar, true);
    }

    private void HideBar()
    {
        _barTimer.Stop();
        Reveal(_bar, false);
    }

    private static bool Shown(FrameworkElement bar) => bar.Visibility == Visibility.Visible && bar.Tag is not "closing";

    /// <summary>A bar opens downwards pushing the text (200 ms), or closes back up.</summary>
    private static void Reveal(FrameworkElement bar, bool show)
    {
        if (Shown(bar) == show) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (show)
        {
            bar.Tag = null;
            bar.Visibility = Visibility.Visible;
            bar.BeginAnimation(HeightProperty, null);
            bar.Measure(new Size(((FrameworkElement)bar.Parent).ActualWidth, double.PositiveInfinity));
            var open = new DoubleAnimation(bar.ActualHeight > 0 ? bar.ActualHeight : 0, bar.DesiredSize.Height, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
            bar.BeginAnimation(HeightProperty, open);
            bar.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
            return;
        }
        bar.Tag = "closing";
        var close = new DoubleAnimation(bar.ActualHeight, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease };
        close.Completed += (_, _) =>
        {
            if (bar.Tag is not "closing") return;
            bar.Tag = null;
            bar.Visibility = Visibility.Collapsed;
            bar.BeginAnimation(HeightProperty, null);
            bar.BeginAnimation(OpacityProperty, null);
        };
        bar.BeginAnimation(HeightProperty, close);
        bar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
    }

    // ---------------------------------------------------------------- find, zoom, keys

    private void ShowFind(bool replace)
    {
        bool both = replace && _file?.ReadOnly != true, open = Shown(_findBar), had = open && Shown(_replacePart);
        if (open) Reveal(_replacePart, both);
        else
        {
            // (the bar opens at its whole size)
            _replacePart.Tag = null;
            _replacePart.BeginAnimation(HeightProperty, null);
            _replacePart.BeginAnimation(OpacityProperty, null);
            _replacePart.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
            Reveal(_findBar, true);
        }
        if (both && !had)
            for (int i = 0; i < _replacePart.Children.Count; i++) NotesMotion.Pop((FrameworkElement)_replacePart.Children[i], 0.8, 100 + i * 60, fade: true);
        _editor?.MarkAll(_findBox.Text);
        if (_editor?.SelectedText is { Length: > 0 and < 80 } sel && !sel.Contains('\n')) _findBox.Text = sel;
        _findInfo.Text = "";
        _findBox.Focus();
        _findBox.SelectAll();
    }

    private void CloseFind()
    {
        Reveal(_findBar, false);
        _editor?.MarkAll("");
        _editor?.Focus();
    }

    private void FindNext() => _findInfo.Text = _editor?.FindNext(_findBox.Text) == true ? "" : Loc.T("notes.notfound");

    private void ReplaceNext() => _findInfo.Text = _editor?.ReplaceNext(_findBox.Text, _replaceBox.Text) == true ? "" : Loc.T("notes.notfound");

    private void ReplaceAll()
    {
        int n = _editor?.ReplaceAll(_findBox.Text, _replaceBox.Text) ?? 0;
        _findInfo.Text = n == 0 ? Loc.T("notes.notfound") : Loc.F("notes.replaced", n);
    }

    internal void SetWrap(bool on)
    {
        _wrap = on;
        if (_editor != null) _editor.Wrap = on;
        Act(_wrapBtn, on);
    }

    internal void Zoom(double z)
    {
        _zoom = Math.Round(Math.Clamp(z, 0.6, 2.5), 1);
        if (_editor != null) _editor.LayoutTransform = new ScaleTransform(_zoom, _zoom); // shortcut: scales the scroll bar too; size the fonts instead if that bothers
        UpdateCounts();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.System or Key.CapsLock or Key.LWin or Key.RWin))
        {
            _keyPressed = true;
            _keyText = e.Key.ToString();
        }
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool ctrl = mods == ModifierKeys.Control, ctrlShift = mods == (ModifierKeys.Control | ModifierKeys.Shift);
        if (key == Key.Escape && mods == ModifierKeys.None && ClaudeOpen && !NotePeek.IsOpen) { e.Handled = true; CloseClaude(); return; }
        Action? act = (ctrl, ctrlShift, key) switch
        {
            (true, _, Key.J) => ShowClaudeMenu,
            (true, _, Key.N) => NewNote,
            (true, _, Key.O) => OpenDialog,
            (true, _, Key.S) => Save,
            (_, true, Key.S) => SaveAs,
            (true, _, Key.F) => () => ShowFind(false),
            (true, _, Key.H) => () => ShowFind(true),
            (true, _, Key.OemPlus or Key.Add) => () => Zoom(_zoom + 0.1),
            (true, _, Key.OemMinus or Key.Subtract) => () => Zoom(_zoom - 0.1),
            (true, _, Key.D0 or Key.NumPad0) => () => Zoom(S.NotesZoom),
            (true, _, Key.Oem5 or Key.OemBackslash) => () => SetSideAway(!_sideAway),
            (_, true, Key.OemPlus or Key.Add) => () => StepScale(1),
            (_, true, Key.OemMinus or Key.Subtract) => () => StepScale(-1),
            (false, false, Key.F3) when mods == ModifierKeys.None => FindNext,
            _ => null,
        };
        if (act == null) return;
        e.Handled = true;
        act();
    }

    // ---------------------------------------------------------------- what's shown

    private void UpdateMeta()
    {
        if (_file == null) return;
        bool pinned = IsNote && IsPinned(_file.Path);
        _pinBtn.Visibility = _deleteBtn.Visibility = IsNote && File.Exists(_file.Path) ? Visibility.Visible : Visibility.Collapsed;
        _pinText.Text = Loc.T(pinned ? "notes.pinned" : "notes.pin");
        SetTip(_pinBtn, Loc.T(pinned ? "notes.unpin" : "notes.pin"));
        Act(_pinBtn, pinned);
        FitToolsSoon(); // ("Fixar" / "Fixada", and what this file has)
        var parts = new List<string>();
        if (!IsNote) parts.Add(Path.GetDirectoryName(_file.Path) ?? "");
        else if (File.Exists(_file.Path))
        {
            parts.Add(Stamp("notes.edited", File.GetLastWriteTime(_file.Path)));
            parts.Add(Stamp("notes.created", File.GetCreationTime(_file.Path)));
        }
        if (_file.ReadOnly) parts.Add(Loc.T("notes.readonly"));
        _meta.Text = string.Join("  ·  ", parts.Where(p => p.Length > 0));
        UpdateTag();
    }

    /// <summary>"Editada hoje, 14:32" / "Editada ontem" / "Criada em 3 dez".</summary>
    private static string Stamp(string key, DateTime t) =>
        Loc.F(t.Date >= DateTime.Today.AddDays(-1) ? key + ".day" : key + ".date", When(t, key == "notes.edited"));

    /// <summary>"hoje, 14:32" / "ontem" / "3 dez" (with the hour only for today, as a list shows it).</summary>
    private static string When(DateTime t, bool withHour) =>
        t.Date == DateTime.Today ? (withHour ? Loc.T("notes.today") + ", " + t.ToString("HH:mm") : Loc.T("notes.today"))
        : t.Date == DateTime.Today.AddDays(-1) ? Loc.T("notes.yesterday")
        : t.ToString(t.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy", Loc.Culture);

    private void UpdateStatus()
    {
        if (_file == null) return;
        var (text, color) = _failed ? (Loc.T("notes.notsaved"), Red)
            : _dirty && IsNote ? (Loc.T("notes.editing"), Color.FromArgb(0x78, 255, 255, 255))
            : _dirty ? (Loc.T("notes.unsaved"), Accent)
            : (Loc.T("notes.saved"), Green);
        if (_status.Text != text)
        {
            _statusOld.Text = _status.Text;
            _statusOld.Foreground = _status.Foreground;
            _status.Text = text;
            _status.Foreground = Br(color == Accent ? Color.FromRgb(0xFA, 0xD6, 0xFF) : color);
            _statusOld.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(140)));
            _status.BeginAnimation(OpacityProperty, NotesMotion.Later(0, 1, 180, 50));
            if (_dot.Background is not SolidColorBrush { IsFrozen: false } ink) _dot.Background = ink = new SolidColorBrush(color);
            ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(color, TimeSpan.FromMilliseconds(200)));
        }
        if (!_dirty) UpdateMeta();
    }

    private int _charCount;
    private Border? _boldBtn, _italicBtn, _strikeBtn, _headBtn, _listBtn, _checkBtn, _linkBtn;

    /// <summary>The format buttons lit for what the caret is on (only those that changed).</summary>
    private void ShowFormats()
    {
        if (_editor?.Markdown != true || _boldBtn == null) return;
        var f = _editor.Formats();
        void Light(Border b, bool on) { if (b.Tag is true != on) Act(b, on); }
        Light(_boldBtn, f.Bold);
        Light(_italicBtn!, f.Italic);
        Light(_strikeBtn!, f.Strike);
        Light(_headBtn!, f.Kind is LineKind.H1 or LineKind.H2 or LineKind.H3);
        Light(_listBtn!, f.Kind is LineKind.Bullet or LineKind.Numbered);
        Light(_checkBtn!, f.Kind == LineKind.Check);
        Light(_linkBtn!, f.Link);
    }

    private void ShowCounts((int words, int chars, int done, int tasks) c)
    {
        _words.Text = Loc.F(c.words == 1 ? "notes.word" : "notes.words", c.words);
        _charCount = c.chars;
        ShowCaret();
        _tasks.Text = c.tasks > 0 ? Loc.F("notes.tasks", c.done, c.tasks) : "";
        _tasks.Visibility = _tasks.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Footer: line and column, and the characters (of the picked ones, when there's a selection).</summary>
    private void ShowCaret()
    {
        if (_editor == null) return;
        var (line, col, picked) = _editor.Where();
        _lnCol.Text = Loc.F("notes.lncol", line, col);
        ShowFormats();
        _chars.Text = picked > 0 ? Loc.F("notes.charsof", picked, _charCount) : Loc.F("notes.chars", _charCount);
    }

    internal void ApplySpell() => _editor?.UseSpell(S.NotesSpell);

    private void UpdateCounts()
    {
        if (_file == null || _editor == null) return;
        string text = _editor.Text;
        if (text.Length > 200_000)
        {
            // a big text is counted aside (6 MB: half a second), the footer filled in when done if it's still the same file
            var file = _file;
            _words.Text = _chars.Text = "";
            _tasks.Text = "";
            System.Threading.Tasks.Task.Run(() => NoteEditor.Count(text, file.IsMarkdown))
                .ContinueWith(t => { if (_file == file) ShowCounts(t.Result); }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
        }
        else ShowCounts(NoteEditor.Count(text, _file.IsMarkdown));
        _enc.Text = $"{_file.EncodingName} · {_file.EolName}";
        _zoomText.Text = $"{_zoom * 100:0}%";
        _tasks.Visibility = _tasks.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool IsPinned(string path) => S.NotesPinned.Any(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>How the rows that aren't in the list any more go: at once (a search, a file gone), one by one (a group closed), to the left (deleted).</summary>
    private enum Leaving { No, Cascade, Side }
    private Leaving _leaving; // (for the next redraw)
    private string? _selOn;
    private readonly Canvas _ghosts = new() { IsHitTestVisible = false };

    /// <summary>Fixadas, Todas, Arquivos recentes; the search looks in names and in the text.</summary>
    private void RenderList(Leaving how = Leaving.No)
    {
        if (how == Leaving.No) how = _leaving;
        _leaving = Leaving.No;
        var was = NotesMotion.Read(_list, _sel);
        var old = how == Leaving.No || !_list.IsVisible ? null
            : _list.Children.OfType<FrameworkElement>().Where(r => r.Tag is string).Select(r => (Row: r, At: r.TranslatePoint(new Point(), _list), Width: r.ActualWidth)).ToList();
        string? lit = _sel.IsVisible ? _selOn : null;
        _list.Children.Clear();
        string q = _search.Text.Trim();
        var all = NotesStore.List();
        if (_file != null && IsNote && !all.Any(e => Same(e.Path, _file.Path)))
            all.Insert(0, new NoteEntry(_file.Path, _file.Title, DateTime.Now, "", false)); // (the open note, still without a file)
        bool Match(NoteEntry e) => q.Length == 0 || e.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) || Contains(e.Path, q);
        var shown = all.Where(Match).ToList();
        var pinned = shown.Where(e => IsPinned(e.Path)).OrderBy(e => S.NotesPinned.FindIndex(p => Same(p, e.Path))).ToList();
        Section(Loc.T("notes.sec.pinned"), pinned.Select(e => NoteItem(e, true)));
        TagSections(shown.Where(e => !IsPinned(e.Path)).ToList(), q.Length > 0);
        var recent = S.NotesRecent.Where(File.Exists).Where(p => q.Length == 0 || Path.GetFileName(p).Contains(q, StringComparison.CurrentCultureIgnoreCase) || Contains(p, q));
        Section(Loc.T("notes.sec.recent"), recent.Select(FileItem));
        if (_list.Children.Count == 0 && q.Length > 0)
            _list.Children.Add(new TextBlock { Text = Loc.T("notes.notfound"), FontSize = 11.5, Foreground = T3, Margin = new Thickness(6, 10, 0, 0) });
        var now = _list.Children.OfType<FrameworkElement>().Select(r => r.Tag as string ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (old != null && lit != null && !now.Contains(lit)) was = was with { Sel = null }; // (the highlight goes with the row; another one fades in)
        NotesMotion.Settle(_list, _sel, was, _file?.Path, how switch { Leaving.Side => 170, Leaving.Cascade => 40, _ => 0 });
        _selOn = _file?.Path;
        if (old == null) return;
        old.RemoveAll(r => now.Contains((string)r.Row.Tag));
        foreach (var r in old) if (r.Row is Border b && lit != null && Same((string)b.Tag, lit)) b.Background = _sel.Background; // (the highlight was behind the list)
        NotesMotion.Leave(_ghosts, old, how == Leaving.Cascade);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>shortcut: reads each file per search keystroke (skips ones over 1 MB); index the text if folders get big.</summary>
    private static bool Contains(string path, string q)
    {
        try { return new FileInfo(path).Length < 1_000_000 && File.ReadAllText(path).Contains(q, StringComparison.CurrentCultureIgnoreCase); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void Section(string name, IEnumerable<Border> rows)
    {
        var list = rows.ToList();
        if (list.Count == 0) return;
        _list.Children.Add(new TextBlock { Text = name.ToUpper(Loc.Culture), FontSize = 10.5, Foreground = T3, Margin = new Thickness(4, _list.Children.Count == 0 ? 4 : 10, 0, 3), Tag = "#" + name }); // (a Tag: it slides like the rows)
        foreach (var r in list) _list.Children.Add(r);
    }

    private Border NoteItem(NoteEntry e, bool pinned) =>
        Item(e.Path, pinned ? "" : e.IsList ? "" : "", e.Title, e.Modified.Date == DateTime.Today ? e.Modified.ToString("HH:mm") : When(e.Modified, false), e.Preview, pinned);

    private Border FileItem(string path) =>
        Item(path, "", Path.GetFileName(path), When(File.GetLastWriteTime(path), false), Path.GetDirectoryName(path) ?? "", false, () => Forget(path));

    /// <summary>A file out of Arquivos recentes (the file itself stays where it is); the open one closes.</summary>
    private void Forget(string path)
    {
        S.NotesRecent.RemoveAll(p => Same(p, path));
        Commit();
        _leaving = Leaving.Side;
        if (_file != null && Same(_file.Path, path)) OpenFile(null);
        else RenderList();
    }

    private Border Item(string path, string glyph, string title, string when, string preview, bool accent, Action? remove = null)
    {
        bool open = _file != null && Same(path, _file.Path);
        var icon = Glyph(glyph, 10, accent || open ? Br(Accent) : T3);
        icon.Width = 17;
        var head = new DockPanel();
        Border? x = null;
        if (remove != null)
        {
            var back = new SolidColorBrush(Colors.Transparent);
            x = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(6), Background = back, Opacity = 0, Child = Glyph("\ue711", 8, T2), Margin = new Thickness(6, -2, -4, -2), Cursor = Cursors.Hand };
            DockPanel.SetDock(x, Dock.Right);
            SetTip(x, Loc.T("notes.forget"));
            x.MouseEnter += (_, _) => back.Color = Color.FromArgb(0x22, 255, 255, 255);
            x.MouseLeave += (_, _) => back.Color = Colors.Transparent;
            x.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; remove(); };
            head.Children.Add(x);
        }
        head.Children.Add(icon);
        head.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = open ? Brushes.White : T1, TextTrimming = TextTrimming.CharacterEllipsis });
        var line = new TextBlock { FontSize = 11, Foreground = T3, Margin = new Thickness(17, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        line.Inlines.Add(new System.Windows.Documents.Run(when) { Foreground = W(0x55) });
        if (preview.Length > 0) line.Inlines.Add(new System.Windows.Documents.Run("  " + preview));
        // (the open one's highlight is _sel, behind the list, so it can glide to the next one)
        var row = new Border
        {
            Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
            Background = Clear, BorderBrush = Clear, Child = new StackPanel { Children = { head, line } }, Tag = path,
        };
        if (remove == null && NoteTags.Of(path) is { } tag)
        {
            var inside = row.Child;
            row.Child = null;
            row.Child = new Grid { Children = { inside, Ribbon(tag, -8, 1) } };
        }
        if (x != null)
        {
            row.MouseEnter += (_, _) => x.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
            row.MouseLeave += (_, _) => x.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(160)));
        }
        if (!open)
        {
            NotesMotion.Hover(row, head, Color.FromArgb(0x0E, 255, 255, 255));
            row.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; OpenFile(path); };
        }
        return row;
    }

#if DEBUG
    // ---------------------------------------------------------------- snapshot tests (MainWindow.NotesTest.cs)
    internal NoteEditor? TestEditor => _editor;
    internal GlideScrollViewer TestListScroll => (GlideScrollViewer)((FrameworkElement)_list.Parent).Parent;
    internal string TestLit => string.Join(",", new[] { ("B", _boldBtn), ("I", _italicBtn), ("S", _strikeBtn), ("H", _headBtn), ("L", _listBtn), ("T", _checkBtn), ("K", _linkBtn) }.Where(b => b.Item2?.Tag is true).Select(b => b.Item1));
    internal string TestFooter => $"{_words.Text} | {_chars.Text} | {_lnCol.Text} | {_tasks.Text} | {_zoomText.Text}";
    internal NoteFile? TestFile => _file;
    internal void TestForget(string path) => Forget(path);
    internal TextBox TestTitle => _title;
    internal string TestStatus => _status.Text;
    internal string TestFoot => $"{_words.Text} | {_tasks.Text} | {_enc.Text} | {_zoomText.Text}";
    internal string TestMeta => _meta.Text;
    internal TimeSpan TestBarStays { set => _barTimer.Interval = value; }
    internal string? TestBar => _bar.IsVisible && _bar.Tag is not "closing" ? _barText.Text : null;
    internal Border TestSel => _sel;
    internal FrameworkElement TestBody => _body;
    internal Border TestSideRoom => _sideRoom;
    internal Border TestSidePanel => _sidePanel;
    internal bool TestMdButton => _mdBtn.Visibility == Visibility.Visible;
    internal void TestSideAway(bool away) => SetSideAway(away);
    internal static bool TestQuiet;
    /// <summary>To the bottom of the window stack, not activated (SWP_NOMOVE|NOSIZE|NOACTIVATE).</summary>
    internal FrameworkElement TestRoot => _root;
    internal int TestFits;
    internal void TestContentInWindow() { _content!.RootVisual = null; ShowWindow(_content.Handle, 0); _content = null; _root.Width = _root.Height = double.NaN; _root.HorizontalAlignment = HorizontalAlignment.Stretch; _root.VerticalAlignment = VerticalAlignment.Stretch; Content = _root; }
    internal void TestShow(int cmd) => ShowWindow(_hwnd, cmd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    internal IntPtr TestContentHwnd => _content?.Handle ?? IntPtr.Zero;
    /// <summary>With TestQuiet: over everything instead of behind (its first frames are printed from the screen).</summary>
    internal static bool TestOnTop;
    internal void SendBehind() => SetWindowPos(new System.Windows.Interop.WindowInteropHelper(this).Handle, (IntPtr)1, 0, 0, 0, 0, 0x13);
    internal void TestScale(int step) => StepScale(step);
    internal (double scale, string label, double width) TestScaleState => (((ScaleTransform)_grid.LayoutTransform).ScaleX, _scaleText.Text, _grid.ActualWidth);
    internal void TestPeek(bool show) => Peek(show);
    internal void TestConvert() => ConvertToMd();
    internal double TestRowY(string path) => _list.Children.OfType<Border>().First(r => Same(r.Tag as string ?? "", path)).TranslatePoint(new Point(), _list).Y;
    internal bool TestFormat => _format.IsVisible;
    internal string TestFindInfo => _findInfo.Text;
    internal int TestRows => _list.Children.OfType<Border>().Count();
    internal void TestNew() => NewNote();
    internal void TestSave() => Save();
    internal void TestPin() => TogglePin();
    internal void TestCheckDisk() => CheckDisk();
    internal void TestFlush() => Flush();
    internal void TestAddImages(List<string> files) => AddImages(files);
    internal void TestBarButton(int i) => ((Border)_barButtons.Children[i]).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = MouseLeftButtonUpEvent });
    internal void TestFind(string q, string? with)
    {
        ShowFind(with != null);
        _findBox.Text = q;
        if (with == null) FindNext(); else { _replaceBox.Text = with; ReplaceAll(); }
    }
    internal void TestSearch(string q) => _search.Text = q;
    internal void TestZoom(double z) => Zoom(z);
#endif

    // ---------------------------------------------------------------- place on screen

    // ---------------------------------------------------------------- the list put away / .txt into .md

    private const double SideWidth = 250;

    /// <summary>The list put away (Ctrl+\\ or the title bar's button) gives the text the whole window; the mouse on the left edge peeks it.</summary>
    private void SetSideAway(bool away, bool animate = true)
    {
        _sideAway = away;
        if (S.NotesSideAway != away) { S.NotesSideAway = away; Commit(); }
        var span = TimeSpan.FromMilliseconds(animate ? 320 : 0);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _sideRoom.BeginAnimation(WidthProperty, new DoubleAnimation(away ? 0 : SideWidth, span) { EasingFunction = ease });
        _doc.BeginAnimation(MarginProperty, new ThicknessAnimation(new Thickness(away ? 12 : 0, 0, 12, 12), span) { EasingFunction = ease });
        _sideEdge.Visibility = away ? Visibility.Visible : Visibility.Collapsed;
        Peek(!away, animate);
    }

    /// <summary>The list shown over the text (put away: as a floating panel) or hidden past the left edge.</summary>
    private void Peek(bool show, bool animate = true)
    {
        var span = TimeSpan.FromMilliseconds(animate ? 320 : 0);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        // floating while it's out over the text, and while it slides away (the look changes only once it's gone)
        if (show) Float(_sideAway);
        var slide = new DoubleAnimation(show ? 0 : -SideWidth - 12, span) { EasingFunction = ease };
        if (!show) slide.Completed += (_, _) => { if (!_sidePanel.IsHitTestVisible) Float(false); };
        ((TranslateTransform)_sidePanel.RenderTransform).BeginAnimation(TranslateTransform.XProperty, slide);
        _sidePanel.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, span) { EasingFunction = ease });
        _sidePanel.IsHitTestVisible = show;
    }

    private void Float(bool on)
    {
        _sidePanel.Background = on ? Frozen(Color.FromArgb(0xF2, 0x16, 0x12, 0x1C)) : Clear;
        _sidePanel.BorderBrush = Line;
        _sidePanel.BorderThickness = new Thickness(on ? 1 : 0);
        _sidePanel.Effect = on ? new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 8, Direction = 0, Opacity = 0.5 } : null;
        _sidePanel.Margin = new Thickness(on ? 6 : 0, 0, 0, on ? 6 : 0);
    }

    /// <summary>The window's scale (Configurações → Notas, the footer's "100%", Ctrl+Shift+= / −), kept in the settings.</summary>
    public void SetScale(double s, bool animate = true)
    {
        s = Scales.OrderBy(x => Math.Abs(x - s)).First();
        if (S.NotesScale != s)
        {
            S.NotesScale = s;
            Commit();
            FillSettings(); // (the panel's own selector sets it before coming here)
        }
        var t = _grid.LayoutTransform as ScaleTransform ?? new ScaleTransform(1, 1);
        _grid.LayoutTransform = t;
        var span = TimeSpan.FromMilliseconds(animate ? 260 : 0);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        t.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(s, span) { EasingFunction = ease });
        t.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(s, span) { EasingFunction = ease });
        _scaleText.Text = $"{s * 100:0}%";
    }

    private void StepScale(int d) => SetScale(Scales[Math.Clamp(Array.IndexOf(Scales, S.NotesScale) + d, 0, Scales.Length - 1)]);

    private DateTime _popClosed;

    /// <summary>The popup that just closed was closed by this click on its own button: the click only closes it.</summary>
    private bool JustClosed() => (DateTime.UtcNow - _popClosed).TotalMilliseconds < 300;

    /// <summary>A format button's little menu (lists, titles): the line's kind in use marked.</summary>
    private void ShowKinds(Border button, params (string Mark, string Key, LineKind Kind)[] kinds)
    {
        if (JustClosed()) return;
        var col = new StackPanel { MinWidth = 170 };
        var panel = NotesMenu.Panel(col);
        var pop = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = button.IsVisible ? button : _moreBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, VerticalOffset = -2, HorizontalOffset = -12,
            AllowsTransparency = true, StaysOpen = false, Child = panel,
        };
        var now = _editor?.Formats().Kind;
        foreach (var (mark, key, kind) in kinds)
        {
            var pick = kind;
            col.Children.Add(NotesMenu.Item(mark, Loc.T(key), null, () => { pop.IsOpen = false; _editor?.SetKind(pick); _editor?.Focus(); }, on: now == kind));
        }
        NotesMenu.Open(pop, () => _popClosed = DateTime.UtcNow);
    }

    /// <summary>The footer's "100%": the scales right above it.</summary>
    private void ShowScales()
    {
        if (JustClosed()) return;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        _scalePop = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = _scaleText, Placement = System.Windows.Controls.Primitives.PlacementMode.Top, VerticalOffset = 10, HorizontalOffset = -12,
            AllowsTransparency = true, StaysOpen = false,
        };
        foreach (double s in Scales)
        {
            bool on = Math.Abs(s - S.NotesScale) < 0.001;
            var item = new Border
            {
                CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 5, 9, 5), Cursor = Cursors.Hand,
                Background = on ? Frozen(Color.FromArgb(0x33, Accent.R, Accent.G, Accent.B)) : Clear,
                Child = new TextBlock { Text = $"{s * 100:0}%", FontSize = 11.5, Foreground = on ? Frozen(Color.FromRgb(0xFA, 0xD6, 0xFF)) : T2 },
            };
            double pick = s;
            item.MouseLeftButtonUp += (_, e) => { e.Handled = true; _scalePop!.IsOpen = false; SetScale(pick); };
            row.Children.Add(item);
        }
        _scalePop.Child = NotesMenu.Panel(NotesMotion.Glide(row, new Size(double.PositiveInfinity, double.PositiveInfinity), 7, _ => Color.FromArgb(0x26, Accent.R, Accent.G, Accent.B)));
        NotesMenu.Open(_scalePop, () => _popClosed = DateTime.UtcNow, drop: -6);
    }

    /// <summary>
    /// perf.log: a key that took long to reach the text, from Windows' own time of the press as the keyboard hook saw it
    /// (the time a key message carries is not that: it read 100 ms-1 s for keys that took ~10 ms). Only while a hook runs.
    /// </summary>
    private void KeyLag()
    {
        if (!_keyPressed) return;
        _keyPressed = false;
        if (KeyboardHook.LastDownTime == 0) return;
        int ms = Environment.TickCount - KeyboardHook.LastDownTime;
        // (over 2 s: a key that changed nothing, then a change from elsewhere, like a toolbar button)
        if (ms < 120 || ms > 2000 || DateTime.Now - _lagLogged < TimeSpan.FromSeconds(2)) return;
        _lagLogged = DateTime.Now;
        (Application.Current.MainWindow as MainWindow)?.PerfWrite(
            $"{DateTime.Now:HH:mm:ss} NOTAS tecla lenta {ms} ms ('{_keyText}')  {Path.GetExtension(_file?.Path)} {(_editor?.Rich != null ? "rico" : "simples")}  " +
            $"{(WindowState == WindowState.Maximized ? "maximizada" : $"{ActualWidth:0}x{ActualHeight:0}")}  escala {S.NotesScale:0.##}  ativa={IsActive}");
    }

    [StructLayout(LayoutKind.Sequential)] private struct MinMaxInfo { public int RX, RY, MaxW, MaxH, MaxX, MaxY, MinTrackW, MinTrackH, MaxTrackW, MaxTrackH; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public int ML, MT, MR, MB, WL, WT, WR, WB; public int Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private static void FitMaximized(IntPtr hwnd, IntPtr lParam)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* nearest */), ref info)) return;
        var mm = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        mm.MaxX = info.WL - info.ML;
        mm.MaxY = info.WT - info.MT;
        mm.MaxW = info.WR - info.WL;
        mm.MaxH = info.WB - info.WT;
        Marshal.StructureToPtr(mm, lParam, false);
    }

    private Border MdButton()
    {
        var b = Btn("\uE8AB", Loc.T("notes.tomd"), Loc.T("notes.tomd.tip"), ConvertToMd);
        b.Background = Frozen(Color.FromArgb(0x2E, Accent.R, Accent.G, Accent.B));
        b.BorderBrush = Frozen(Color.FromArgb(0x55, Accent.R, Accent.G, Accent.B));
        b.BorderThickness = new Thickness(1);
        b.Tag = true; // (keeps its own color: not Btn's grey hover)
        foreach (var t in ((Panel)b.Child).Children.OfType<TextBlock>()) t.Foreground = Frozen(Color.FromRgb(0xFA, 0xD6, 0xFF));
        var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = Accent, BlurRadius = 12, ShadowDepth = 0, Opacity = 0.65 };
        b.MouseEnter += (_, _) => b.Effect = glow;
        b.MouseLeave += (_, _) => b.Effect = null;
        b.Visibility = Visibility.Collapsed;
        return b;
    }

    /// <summary>
    /// A .txt becomes a .md beside it, with what's typed (bold, headings and to-dos work from then on); the bar offers to undo.
    /// </summary>
    private void ConvertToMd()
    {
        if (_file == null || _editor == null || _file.IsMarkdown || _file.ReadOnly) return;
        string old = _file.Path, dir = Path.GetDirectoryName(old)!;
        string md = NotesStore.FreeName(dir, Path.GetFileNameWithoutExtension(old), ".md");
        try
        {
            _file.SaveAs(md, _editor.Text);
            File.Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log(ex);
            ShowBar(Loc.F("notes.cantsave", Path.GetFileName(md)));
            return;
        }
        Moved(old, md);
        _dirty = false;
        OpenFile(md);
        ShowBar(Loc.T("notes.tomd.done"), (Loc.T("notes.undo"), () =>
        {
            if (_file == null || !Same(_file.Path, md) || File.Exists(old)) return;
            Write(); // (what was typed since goes with it)
            try { File.Move(md, old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); return; }
            Moved(md, old);
            OpenFile(old);
        }));
        _barTimer.Start();
    }

    /// <summary>A file renamed here: the recent and pinned lists follow it, a draft kept for the old name goes.</summary>
    private void Moved(string from, string to)
    {
        for (int i = 0; i < S.NotesRecent.Count; i++) if (Same(S.NotesRecent[i], from)) S.NotesRecent[i] = to;
        for (int i = 0; i < S.NotesPinned.Count; i++) if (Same(S.NotesPinned[i], from)) S.NotesPinned[i] = to;
        S.NoteMoved(from, to);
        NoteDrafts.Delete(from);
        Commit();
    }

    private void Place()
    {
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = 1000;
        Height = 640;
        var p = S.NotesWindow.Split(',');
        if (p.Length != 5 || !double.TryParse(p[0], System.Globalization.CultureInfo.InvariantCulture, out double l)
            || !double.TryParse(p[1], System.Globalization.CultureInfo.InvariantCulture, out double t)
            || !double.TryParse(p[2], System.Globalization.CultureInfo.InvariantCulture, out double w)
            || !double.TryParse(p[3], System.Globalization.CultureInfo.InvariantCulture, out double h)) return;
        // (a monitor that's gone: back to the middle of the main one)
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!screen.IntersectsWith(new Rect(l + 40, t, Math.Max(1, w - 80), 38))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = l; Top = t; Width = Math.Max(MinWidth, w); Height = Math.Max(MinHeight, h);
        if (p[4] == "1") WindowState = WindowState.Maximized;
    }

    private void SavePlace()
    {
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (r.IsEmpty) return;
        S.NotesWindow = string.Join(",", new[] { r.Left, r.Top, r.Width, r.Height }.Select(v => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture)))
            + (WindowState == WindowState.Maximized ? ",1" : ",0");
        Commit();
    }

    // ---------------------------------------------------------------- small pieces

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Dark acrylic behind the whole window (WPF draws see-through over it), round corners, no Windows caption buttons (ours are drawn).</summary>
    /// <summary>
    /// The island's own glass (a host backdrop visual, like BackdropWindow) drawn in this window, under a see-through
    /// child window holding the WPF content: composition visuals cover what WPF draws in the same window but go below
    /// child windows, and they also cover the caption band Windows paints over a framed window.
    /// </summary>
    private void UseGlass(IntPtr hwnd)
    {
        if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } target }) target.BackgroundColor = Colors.Transparent;
        int on = 1, round = 2 /* DWMWCP_ROUND */, none = 1 /* DWMSBT_NONE */;
        DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, 4);
        DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, 4);
        DwmSetWindowAttribute(hwnd, 38 /* DWMWA_SYSTEMBACKDROP_TYPE */, ref none, 4);
        // (WS_SYSMENU off: Windows would draw its own minimize/maximize/close over ours; the min/max boxes keep Win + arrows)
        SetWindowLongPtr(hwnd, -16 /* GWL_STYLE */, new IntPtr((long)GetWindowLongPtr(hwnd, -16) & ~0x00080000L));
        Native.UseHostBackdrop(hwnd);
        try
        {
            _glassTarget = CompositionHost.CreateTarget(hwnd, false);
            var root = CompositionHost.Compositor.CreateContainerVisual();
            _glassTarget.Root = root;
            _glassShape = new BackdropShape(root, new System.Numerics.Vector2(1, 1));
            _glassShape.SetBlurAmount(1);
            _glassShape.SetTint(Windows.UI.Color.FromArgb(0, 0, 0, 0)); // (the dark veil is the content's own)
            _glassShape.SetShadow(false, 0);
        }
        catch (Exception ex) { App.Log(ex); }
        // (a see-through child window needs the app manifest's Windows 10 entry)
        _content = new HwndSource(new HwndSourceParameters("Notchy Notas")
        {
            ParentWindow = hwnd, WindowStyle = 0x40000000 | 0x10000000 | 0x04000000 /* WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS */,
            UsesPerPixelTransparency = true, Width = 1, Height = 1,
        }) { RootVisual = _root };
        _content.CompositionTarget.BackgroundColor = Colors.Transparent;
        _content.AddHook(ContentHit);
        GetClientRect(hwnd, out var r);
        FitContent(r.Right, r.Bottom);
    }

    private readonly SolidColorBrush _glassVeil = new(Color.FromRgb(0x18, 0x15, 0x1F));

    /// <summary>
    /// Windows blurs what's behind only once its opening animation is over, and until then the glass is plain see-through:
    /// the window arrives solid and turns into glass after it. (Back from minimized the blur is there at once.)
    /// shortcut: a fixed wait (the blur came ~240 ms after the window); nothing tells when it's ready, so raise it if a slower PC still flashes.
    /// </summary>
    private void RevealGlass() => _glassVeil.BeginAnimation(SolidColorBrush.ColorProperty,
        new ColorAnimation(Color.FromArgb(0x8C, 0x0C, 0x0A, 0x10), TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(380) });

    private (int w, int h) _contentSize;
    private bool _sizing;

    /// <summary>
    /// The glass follows the frame at once. While an edge is dragged the content's window is never shrunk (resizing a see-through window makes
    /// WPF build its whole surface again: ~15 ms a step); only the content inside is laid out to the new size.
    /// </summary>
    private void FitContent(int w, int h)
    {
        if (_content?.CompositionTarget == null || w <= 0 || h <= 0) return;
        _glassShape?.SetHostSize(new System.Numerics.Vector2(w, h));
        _glassShape?.Set(0, 0, w, h, 0); // (the round corners are the window's)
        // while an edge is dragged: at least the monitor, so it doesn't have to grow at every step; otherwise just the window
        // (every frame of an animation copies the whole see-through surface: a monitor's worth made them stutter)
        if (_sizing ? w > _contentSize.w || h > _contentSize.h : (w, h) != _contentSize)
        {
            var mon = MonitorFromWindow(_hwnd, 2 /* NEAREST */);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            GetMonitorInfo(mon, ref info);
            _contentSize = _sizing ? (Math.Max(w, info.MR - info.ML), Math.Max(h, info.MB - info.MT)) : (w, h);
#if DEBUG
            TestFits++;
#endif
            SetWindowPos(_content.Handle, IntPtr.Zero, 0, 0, _contentSize.w, _contentSize.h, 0x0014 /* SWP_NOZORDER | SWP_NOACTIVATE */);
        }
        var toDip = _content.CompositionTarget.TransformFromDevice;
        _root.Width = w * toDip.M11;
        _root.Height = h * toDip.M22;
    }

    /// <summary>The title bar and the edges let the mouse through to the window (drag, resize, double-click), except the buttons.</summary>
    private IntPtr ContentHit(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != 0x0084 /* WM_NCHITTEST */ || _content?.CompositionTarget == null) return IntPtr.Zero;
        var at = new NativePoint { X = (short)((long)l & 0xFFFF), Y = (short)(((long)l >> 16) & 0xFFFF) };
        ScreenToClient(h, ref at);
        var p = _content.CompositionTarget.TransformFromDevice.Transform(new Point(at.X, at.Y));
        double edge = WindowState == WindowState.Maximized ? 0 : 6;
        bool onEdge = p.X < edge || p.Y < edge || p.X > _root.ActualWidth - edge || p.Y > _root.ActualHeight - edge;
        bool onBar = _titleBar.TransformToAncestor(_root).TransformBounds(new Rect(_titleBar.RenderSize)).Contains(p);
        if (!onEdge && !onBar) return IntPtr.Zero;
        for (var hit = _root.InputHitTest(p) as DependencyObject; hit != null && !onEdge; hit = hit is Visual ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit))
            if (hit is IInputElement e && WindowChrome.GetIsHitTestVisibleInChrome(e)) return IntPtr.Zero;
        handled = true;
        return new IntPtr(-1); // HTTRANSPARENT
    }

    private struct NativePoint { public int X, Y; }
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr h, ref NativePoint p);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out NativeRect r);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);

    private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static SolidColorBrush W(byte a) => Frozen(Color.FromArgb(a, 255, 255, 255));
    private static SolidColorBrush Br(Color c) => Frozen(c);

    private static TextBlock Glyph(string g, double size, Brush ink) => new()
    {
        Text = g, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = size, Foreground = ink,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    };

    private static TextBlock FootText() => new() { FontSize = 10.5, Foreground = T3, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A button of the title bar (minimize, maximize, close); the background under the mouse is the row's (<see cref="NotesMotion.Glide"/>).</summary>
    private static Border Caption(string glyph, Action click)
    {
        var b = new Border { Width = 46, Background = Clear, Child = Glyph(glyph, 10, T2) };
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    /// <summary>A tool button: an icon and/or a word; it never takes the keyboard from the text.</summary>
    private static Border Btn(string glyph, string? text, string tip, Action click)
    {
        var inside = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph.Length > 0) inside.Children.Add(Glyph(glyph, 12, T2));
        if (text != null)
            inside.Children.Add(new TextBlock { Text = text, FontSize = 11.5, FontWeight = text == "H" ? FontWeights.Bold : FontWeights.Normal, Foreground = T2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(glyph.Length > 0 ? 6 : 0, 0, 0, 0) });
        var press = new ScaleTransform();
        var b = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 2, 0), Background = new SolidColorBrush(Colors.Transparent),
            Cursor = Cursors.Hand, Child = inside, RenderTransform = press, RenderTransformOrigin = new Point(0.5, 0.5),
        };
        SetTip(b, tip);
        void Squeeze(double to, int ms)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = to < 1 ? new CubicEase { EasingMode = EasingMode.EaseOut } : new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
            press.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            press.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }
        b.MouseEnter += (_, _) => { if (b.Tag is not true) Paint(b, Veil); };
        b.MouseLeave += (_, _) => { if (b.Tag is not true) Paint(b, Clear); Squeeze(1, 160); };
        b.MouseLeftButtonDown += (_, _) => Squeeze(0.88, 90);
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; Squeeze(1, 220); click(); };
        return b;
    }

    /// <summary>A tool button's background eases to its new color (140 ms).</summary>
    private static void Paint(Border b, Brush to)
    {
        var color = ((SolidColorBrush)to).Color;
        if (b.Background is not SolidColorBrush { IsFrozen: false } own) { b.Background = new SolidColorBrush(color); return; }
        own.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(color, TimeSpan.FromMilliseconds(140)));
    }

    /// <summary>A tool button that's "on" (the note pinned, word wrap on): the pill behind it, brighter ink.</summary>
    private static void Act(Border b, bool on)
    {
        b.Tag = on;
        Paint(b, on ? Pill : Clear);
        foreach (var t in ((Panel)b.Child).Children.OfType<TextBlock>()) t.Foreground = on ? T1 : T2;
    }

    /// <summary>A rounded text box with a hint inside while it's empty.</summary>
    private static TextBox Box(string hint, out Border wrap, string glyph)
    {
        var box = new TextBox { Background = Clear, BorderThickness = new Thickness(0), Foreground = T1, CaretBrush = Br(Accent), SelectionBrush = Br(Accent), FontSize = 11.5, FocusVisualStyle = null, Padding = new Thickness(0) };
        var hintText = new TextBlock { Text = hint, FontSize = 11.5, Foreground = T3, IsHitTestVisible = false, Margin = new Thickness(2, 0, 0, 0) };
        box.TextChanged += (_, _) => hintText.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var dock = new DockPanel();
        if (glyph.Length > 0)
        {
            var g = Glyph(glyph, 11, T3);
            g.Margin = new Thickness(0, 0, 7, 0);
            dock.Children.Add(g);
        }
        dock.Children.Add(new Grid { Children = { hintText, box }, VerticalAlignment = VerticalAlignment.Center });
        wrap = new Border { Background = Veil, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 6, 10, 6), Child = dock, Cursor = Cursors.IBeam };
        wrap.MouseLeftButtonDown += (_, _) => box.Focus();
        return box;
    }
}
