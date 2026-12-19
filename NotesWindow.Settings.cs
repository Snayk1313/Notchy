using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Notchy;

/// <summary>The gear in the title bar: the notes' settings in a panel beside the note (over it when there's no room), and the first-time word about the typing sound.</summary>
public sealed partial class NotesWindow
{
    private const double PanelWidth = 340, NoteRoom = 320;
    private readonly Border _gear;
    private Border _panel = null!;
    private GlideScrollViewer _panelScroll = null!;
    private Action? _panelDone;
    private string _panelState = "";
    private bool _panelOpen;

    private Border GearButton()
    {
        var turn = new RotateTransform();
        var icon = Glyph("\uE713", 13, T2);
        icon.RenderTransformOrigin = new Point(0.5, 0.5);
        icon.RenderTransform = turn;
        var b = new Border
        {
            Width = 32, Height = 28, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Colors.Transparent), Child = icon,
        };
        SetTip(b, Loc.T("notes.settings"));
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        void Turn(double to) => turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        b.MouseEnter += (_, _) => { if (!_panelOpen) Paint(b, Pill); Turn(45); };
        b.MouseLeave += (_, _) => { if (!_panelOpen) Paint(b, Clear); Turn(0); };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowSettings(!_panelOpen); };
        return b;
    }

    private void SetupSettings(Grid page)
    {
        var close = Btn("\uE8BB", null, Loc.T("notes.settings.close") + " (Esc)", () => ShowSettings(false));
        DockPanel.SetDock(close, Dock.Right);
        var head = new DockPanel
        {
            Margin = new Thickness(18, 10, 8, 4),
            Children = { close, new TextBlock { Text = Loc.T("notes.settings"), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = T1, VerticalAlignment = VerticalAlignment.Center } },
        };
        DockPanel.SetDock(head, Dock.Top);
        _panelScroll = new GlideScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        ScrollPolish.Fade(_panelScroll, horizontal: false);
        ScrollPolish.Glow(_panelScroll);
        _panel = new Border
        {
            Child = new DockPanel { Children = { head, _panelScroll } }, BorderBrush = Line, BorderThickness = new Thickness(1, 0, 0, 0), CornerRadius = new CornerRadius(0, 15, 15, 0),
            HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed, RenderTransform = new TranslateTransform(),
        };
        _doc.Child = null;
        _doc.Child = new Grid { ClipToBounds = true, Children = { page, _panel } };
        _doc.SizeChanged += (_, _) => { if (_panelOpen) MakeRoom(animate: false); };
        // (bubbling: what Esc closes first, such as a menu or the find bar, has already taken it)
        _root.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None || !_panelOpen && _told == null) return;
            e.Handled = true;
            if (_told != null) HideTold(); else ShowSettings(false);
        };
        _body.Tag = NotesMenu.Quiet;
        NotesMenu.Clicks(_root);
        Activated += (_, _) => { if (_panelState != SettingsWindow.NotesState) FillSettings(); }; // (changed in Configurações meanwhile)
        TypingSound.Typed += OnTyped;
        Closed += (_, _) => { TypingSound.Typed -= OnTyped; _panelDone?.Invoke(); _panelDone = null; };
    }

    /// <summary>The note gives the panel its room; in a narrow window the panel lies over the note instead.</summary>
    private void MakeRoom(bool animate)
    {
        bool over = _doc.ActualWidth - PanelWidth < NoteRoom;
        _panel.Width = Math.Clamp(_doc.ActualWidth - 2, 0, PanelWidth);
        _panel.Background = Frozen(over ? Color.FromRgb(0x22, 0x1A, 0x2C) : Color.FromArgb(0x22, 0, 0, 0));
        var room = new Thickness(0, 0, _panelOpen && !over ? PanelWidth : 0, 0);
        if (!animate) { _page!.BeginAnimation(MarginProperty, null); _page.Margin = room; return; }
        _page!.BeginAnimation(MarginProperty, new ThicknessAnimation(room, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>The rows made again with what's set now.</summary>
    private void FillSettings()
    {
        if (!_panelOpen) return;
        _panelDone?.Invoke();
        var rows = SettingsWindow.NotesPanel(this, out _panelDone);
        rows.Margin = new Thickness(12, -14, 14, 16); // (the first group's title comes with the room between groups above it)
        _panelScroll.Content = rows;
        _panelState = SettingsWindow.NotesState;
    }

    internal void ShowSettings(bool show, bool atSound = false)
    {
        HideTold();
        if (show != _panelOpen)
        {
            _panelOpen = show;
            Paint(_gear, show ? Frozen(Color.FromArgb(0x3D, Accent.R, Accent.G, Accent.B)) : Clear);
            ((TextBlock)_gear.Child).Foreground = show ? Br(Accent) : T2;
            FillSettings();
            MakeRoom(animate: true);
            if (show) _panel.Visibility = Visibility.Visible;
            var slide = new DoubleAnimation(show ? _panel.Width : 0, show ? 0 : _panel.Width, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            slide.Completed += (_, _) =>
            {
                if (_panelOpen) return;
                _panel.Visibility = Visibility.Collapsed;
                _panelScroll.Content = null;
            };
            ((TranslateTransform)_panel.RenderTransform).BeginAnimation(TranslateTransform.XProperty, slide);
            _panel.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(220)));
            if (!show)
            {
                if (_panel.IsKeyboardFocusWithin) _editor?.Focus();
                _panelDone?.Invoke();
                _panelDone = null;
            }
        }
        if (show && atSound && _panelScroll.Content is StackPanel rows)
            Dispatcher.BeginInvoke(() => SettingsWindow.Spotlight(rows, Loc.T("s.no.typing"), Accent), DispatcherPriority.Loaded);
    }

    // ---------------------------------------------------------------- another notes folder

    internal string? OpenPath => _file?.Path;

    /// <summary>Something is about to be added to <paramref name="path"/>: if it's the open note, it's saved now; false when it couldn't be.</summary>
    internal bool SaveNow(string path)
    {
        if (_file == null || !NotesStore.SamePath(_file.Path, path)) return true;
        Flush();
        return !_dirty;
    }

    /// <summary>What's open is saved before the notes change folder; false when it couldn't be (nothing must change then).</summary>
    internal bool LeaveForFolder()
    {
        LeaveFile();
        return !_dirty;
    }

    // ---------------------------------------------------------------- "the sound is turned off here", once

    private Grid? _told;

    private void OnTyped(TextBoxBase box)
    {
        if (S.NotesTypingTold || _panelOpen || !_root.IsAncestorOf(box)) return;
        S.NotesTypingTold = true;
        Commit();
        ShowTold();
    }

    private void ShowTold()
    {
        var lids = new ScaleTransform();
        var eyes = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = lids };
        for (int i = 0; i < 2; i++) eyes.Children.Add(new Rectangle { Width = 5, Height = 11, RadiusX = 2.5, RadiusY = 2.5, Fill = Br(Accent), Margin = new Thickness(i * 5, 0, 0, 0) });
        var blink = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(3.4) };
        foreach (var (at, to) in new[] { (0, 1.0), (1500, 1), (1580, 0.12), (1700, 1) }) blink.KeyFrames.Add(new LinearDoubleKeyFrame(to, TimeSpan.FromMilliseconds(at)));
        lids.BeginAnimation(ScaleTransform.ScaleYProperty, blink);

        var texts = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = Loc.T("notes.told"), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = T1 },
                new TextBlock { Text = Loc.T("notes.told.d"), FontSize = 11.5, Foreground = T2, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) },
            },
        };
        DockPanel.SetDock(eyes, Dock.Left);
        Border Pick(string key, bool main, Action act)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(6, 0, 0, 0), Cursor = Cursors.Hand,
                Background = main ? Br(Accent) : Pill, Child = new TextBlock { Text = Loc.T(key), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = main ? Br(Color.FromRgb(0x14, 0x0E, 0x1E)) : T1 },
            };
            b.MouseEnter += (_, _) => b.Opacity = 0.86;
            b.MouseLeave += (_, _) => b.Opacity = 1;
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; act(); };
            return b;
        }
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0),
            Children = { Pick("notes.told.go", false, () => ShowSettings(true, atSound: true)), Pick("notes.told.ok", true, HideTold) },
        };
        var fill = Frozen(Color.FromArgb(0xFB, 0x24, 0x18, 0x32));
        var edge = Frozen(Color.FromArgb(0x66, Accent.R, Accent.G, Accent.B));
        var card = new Border
        {
            Background = fill, BorderBrush = edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(15, 13, 13, 13), Margin = new Thickness(0, 7, 0, 0),
            Child = new StackPanel { Children = { new DockPanel { Children = { eyes, texts } }, buttons } },
        };
        // the tip under the gear, whose centre is 158 from the window's right edge (three 46-wide buttons, the gap, half the gear)
        var tip = new Path
        {
            Data = Geometry.Parse("M 0,8 L 7,0 L 14,8"), Fill = fill, Stroke = edge, StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 18, 0),
        };
        var grow = new ScaleTransform(0.94, 0.94);
        var told = _told = new Grid
        {
            Width = 300, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 36, 133, 0), Opacity = 0,
            RenderTransform = grow, RenderTransformOrigin = new Point(0.92, 0), Children = { card, tip },
        };
        Grid.SetRowSpan(told, 2);
        Panel.SetZIndex(told, 5);
        _grid.Children.Add(told);
        var pop = new DoubleAnimation(1, TimeSpan.FromMilliseconds(280)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } };
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        told.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
    }

    private void HideTold()
    {
        if (_told is not { } told) return;
        _told = null;
        told.IsHitTestVisible = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => _grid.Children.Remove(told);
        told.BeginAnimation(OpacityProperty, fade);
    }

#if DEBUG
    internal bool TestTold => _told != null;
    internal FrameworkElement TestPanel => _panel;
    internal double TestNoteRoom => _page!.Margin.Right;
    internal FrameworkElement TestDelete => _deleteBtn;
    internal FrameworkElement TestGear => _gear;
    internal FrameworkElement TestPage => _body;
    internal FrameworkElement TestSearchBox => _search;
    internal void TestTyped() => OnTyped(_title);
    internal void TestMarkDirty() => _dirty = true;
#endif
}
