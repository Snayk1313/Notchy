using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The note's footer: the words, the to-dos and a dot that says it's saved. The rest (characters, position, file, text and window
/// size) is in a card that comes up from the words, under the mouse or with a click, which keeps it there.
/// </summary>
public sealed partial class NotesWindow
{
    private readonly TextBlock _words = FootText(), _tasks = FootText(), _status = FootText(), _zoomText = FootText(), _zoomOff = FootText(), _scaleText = FootText(),
        _enc = FootText(), _lnCol = FootText(), _wordNum = BigText(), _charNum = BigText(), _wordName = FootText(), _charName = FootText();
    private readonly Border _dot = new() { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) };
    private readonly RotateTransform _footTurn = new();
    private readonly SolidColorBrush _taskInk = new(Accent), _pinBack = new(Colors.Transparent);
    private readonly DispatcherTimer _restTimer = new() { Interval = TimeSpan.FromMilliseconds(1700) }, _footTimer = new(), _scaleTimer = new() { Interval = TimeSpan.FromSeconds(3) },
        _pickTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly List<KeyButton> _scaleBtns = new();
    private static readonly Brush FootInk = Frozen(Color.FromRgb(0xFA, 0xD6, 0xFF));

    private DockPanel _foot = null!;
    private KeyButton _footPin = null!, _again = null!;
    private Border _footPanel = null!, _scaleGlow = null!;
    private Viewbox _footCard = null!;
    private StackPanel _footRows = null!;
    private FootRoom _statusRoom = null!, _taskRoom = null!, _zoomRoom = null!, _scaleRoom = null!;
    private Grid _taskRing = null!;
    private Ellipse _taskArc = null!;
    private bool _footUp, _footHeld, _footNext;
    private int _wordCount, _pickedWords, _pickedChars;
    private NoteFile? _taskFile;

    private static TextBlock FootText() => new() { FontSize = 10.5, Foreground = T3, VerticalAlignment = VerticalAlignment.Center };
    private static TextBlock BigText() => new() { FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = FootInk };

    /// <summary>A piece of the footer that makes its own room as it comes, and gives it back.</summary>
    private sealed class FootRoom : Border
    {
        public bool Open { get; private set; }
        public FootRoom(FrameworkElement inside) { Child = inside; ClipToBounds = true; Visibility = Visibility.Collapsed; Opacity = 0; }

        public void Show(bool on)
        {
            if (!on && !Open) return;
            double from = Visibility == Visibility.Visible ? ActualWidth : 0;
            bool was = Open;
            Open = on;
            Visibility = Visibility.Visible;
            Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double to = on ? Child.DesiredSize.Width : 0;
            if (was == on && Math.Abs(from - to) < 0.5) return;
            Width = on ? double.NaN : 0; // (open, it's as wide as what's in it, which changes)
            var a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
            a.Completed += (_, _) => { if (!Open) Visibility = Visibility.Collapsed; };
            BeginAnimation(WidthProperty, a);
            BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(180)));
        }
    }

    private static Path Line_(string data, Brush ink, double size) => new()
    {
        Data = Geometry.Parse(data), Stroke = ink, StrokeThickness = 1.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center,
    };

    private void BuildFoot(Grid page)
    {
        // ---- the words, which open the card
        var chevron = Line_("M2 6.5 5 3.5 8 6.5", T3, 10);
        chevron.Margin = new Thickness(6, 1, 0, 0);
        chevron.RenderTransformOrigin = new Point(0.5, 0.5);
        chevron.RenderTransform = _footTurn;
        _footPin = new KeyButton
        {
            Height = 24, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 0, 7, 0), Background = _pinBack, Cursor = Cursors.Hand,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _words, chevron } },
        };
        _footPin.MouseEnter += (_, _) => { if (Mouse.LeftButton == MouseButtonState.Released) FootSoon(true, 130); PinBack(); }; // (not on the way of a selection)
        _footPin.MouseLeave += (_, _) => { FootSoon(false, 220); PinBack(); };
        _footPin.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _footTimer.Stop();
            _footHeld = !_footHeld;
            ShowFoot(_footHeld);
            if (_footHeld && NotesMenu.ByKey) Dispatcher.BeginInvoke(() => { if (_footUp) Go(KeyButton.In(_footPanel)[0]); }, DispatcherPriority.Input);
        };
        _footTimer.Tick += (_, _) => { _footTimer.Stop(); if (_footNext || !_footHeld) ShowFoot(_footNext); };

        // ---- the to-dos: a ring that fills
        Ellipse Ring(Brush ink) => new() { Width = 14, Height = 14, StrokeThickness = 2.4, Stroke = ink };
        _taskArc = Ring(_taskInk);
        _taskArc.StrokeDashCap = PenLineCap.Round;
        _taskArc.StrokeDashArray = new DoubleCollection { RingLength, RingLength };
        _taskArc.StrokeDashOffset = RingLength;
        _taskArc.RenderTransformOrigin = new Point(0.5, 0.5);
        _taskArc.RenderTransform = new RotateTransform(-90);
        _taskRing = new Grid { Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Children = { Ring(W(0x26)), _taskArc } };
        _taskRoom = new FootRoom(new StackPanel { Orientation = Orientation.Horizontal, Height = 24, Margin = new Thickness(7, 0, 7, 0), Children = { _taskRing, _tasks } });

        // ---- out of the usual: the text's zoom while it lasts, the window's size for a moment when it changes
        _zoomRoom = new FootRoom(BackPill("M1.5 10 5 2 8.5 10M2.7 7.3H7.300M10 5V9", _zoomOff, Loc.T("notes.zoom.back") + " (Ctrl+0)", () => Zoom(S.NotesZoom)));
        _scaleRoom = new FootRoom(BackPill("M1.2 3.500Q1.200 2 2.700 2H9.300Q10.800 2 10.800 3.500V8.500Q10.800 10 9.300 10H2.700Q1.200 10 1.200 8.500ZM1.200 4.600H10.800", _scaleText, Loc.T("notes.scale.back"), () => SetScale(1)));
        _scaleTimer.Tick += (_, _) => { if (_scaleRoom.IsMouseOver) return; _scaleTimer.Stop(); _scaleRoom.Show(false); };

        // ---- saved
        _again = new KeyButton
        {
            Height = 20, CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(7, 0, 0, 0), Cursor = Cursors.Hand, Visibility = Visibility.Collapsed,
            Background = Frozen(Color.FromArgb(0x33, Red.R, Red.G, Red.B)), Child = new TextBlock { Text = Loc.T("notes.again"), FontSize = 10.5, Foreground = Frozen(Color.FromRgb(0xFF, 0xC9, 0xC0)), VerticalAlignment = VerticalAlignment.Center },
        };
        _again.MouseLeftButtonUp += (_, e) => { e.Handled = true; Write(); };
        _statusRoom = new FootRoom(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0), Children = { _status, _again } });
        var saved = new StackPanel { Orientation = Orientation.Horizontal, Height = 24, Background = Clear, Children = { new Border { Width = 9 }, _dot, _statusRoom, new Border { Width = 9 } } };
        saved.MouseEnter += (_, _) => _statusRoom.Show(true);
        saved.MouseLeave += (_, _) => { if (Rests) _statusRoom.Show(false); };
        _restTimer.Tick += (_, _) =>
        {
            _restTimer.Stop();
            _dot.Effect = null;
            if (Rests && !saved.IsMouseOver) _statusRoom.Show(false);
        };

        DockPanel.SetDock(saved, Dock.Right);
        _foot = new DockPanel { Margin = new Thickness(8, 4, 8, 4), Children = { saved, new WrapPanel { Height = 24, ClipToBounds = true, Children = { _footPin, _taskRoom, _zoomRoom, _scaleRoom } } } }; // (one line: what has no room wraps out of sight, whole)
        var line = new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Child = _foot };
        Grid.SetRow(line, 4);
        page.Children.Add(line);
        BuildFootCard(page);

        _pickTimer.Tick += (_, _) =>
        {
            _pickTimer.Stop();
            if (_editor == null || _file == null || _pickedChars == 0) return;
            // shortcut: a selection over 200 thousand letters shows the note's words only; count it aside if anyone misses it
            _pickedWords = _pickedChars > 200_000 ? 0 : NoteEditor.Count(_editor.SelectedText, _file.IsMarkdown).words;
            ShowWords();
        };
        _root.PreviewMouseDown += (_, e) =>
        {
            if (!_footUp || e.OriginalSource is not Visual on || _footPanel.IsAncestorOf(on) || _footPin.IsAncestorOf(on)) return;
            CloseFoot();
        };
        Deactivated += (_, _) => CloseFoot();
    }

    private KeyButton BackPill(string icon, TextBlock text, string tip, Action click)
    {
        text.Foreground = FootInk;
        text.Margin = new Thickness(6, 0, 6, 0);
        var turn = new RotateTransform();
        var back = Line_("M2.500 6A3.700 3.700 0 1 0 3.700 3.300M3.500 1.200V3.500H5.800", FootInk, 12);
        back.RenderTransformOrigin = new Point(0.5, 0.5);
        back.RenderTransform = turn;
        Color soft = Color.FromArgb(0x24, Accent.R, Accent.G, Accent.B), lit = Color.FromArgb(0x45, Accent.R, Accent.G, Accent.B);
        var ink = new SolidColorBrush(soft);
        var b = new KeyButton
        {
            Height = 22, Margin = new Thickness(3, 1, 3, 1), CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 0, 8, 0), Background = ink, Cursor = Cursors.Hand,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { Line_(icon, FootInk, 12), text, back } },
        };
        SetTip(b, tip);
        void Over(bool on)
        {
            ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? lit : soft, TimeSpan.FromMilliseconds(150)));
            turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(on ? -180 : 0, TimeSpan.FromMilliseconds(400)) { EasingFunction = NotesMotion.Spring });
        }
        b.MouseEnter += (_, _) => Over(true);
        b.MouseLeave += (_, _) => Over(false);
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    // ---------------------------------------------------------------- the card

    private void BuildFootCard(Grid page)
    {
        Border Tile(TextBlock number, TextBlock name) => new() { CornerRadius = new CornerRadius(10), Background = W(0x0D), Padding = new Thickness(11, 7, 8, 8), Child = new StackPanel { Children = { number, name } } };
        var second = Tile(_charNum, _charName);
        Grid.SetColumn(second, 2);
        var big = new Grid { ColumnDefinitions = { new(), new() { Width = new GridLength(7) }, new() }, Children = { Tile(_wordNum, _wordName), second }, Margin = new Thickness(0, 0, 0, 6) };

        DockPanel Row(string key, FrameworkElement value, string? tip = null)
        {
            var name = new TextBlock { Text = Loc.T(key), FontSize = 11.5, Foreground = T2, VerticalAlignment = VerticalAlignment.Center };
            if (tip != null) SetTip(name, tip);
            DockPanel.SetDock(value, Dock.Right);
            value.VerticalAlignment = VerticalAlignment.Center;
            return new DockPanel { Height = 30, Margin = new Thickness(4, 0, 0, 0), LastChildFill = false, Children = { value, name } };
        }
        KeyButton Small(UIElement inside, Action click)
        {
            var b = new KeyButton { Height = 26, MinWidth = 31, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 0, 8, 0), Background = Clear, Child = inside, Cursor = Cursors.Hand };
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            return b;
        }
        static TextBlock Mid(TextBlock t) { t.HorizontalAlignment = HorizontalAlignment.Center; t.FontSize = 11.5; return t; }
        Grid Glows(Panel row, params KeyButton[] on) => NotesMotion.Glide(row, on, new Size(double.PositiveInfinity, double.PositiveInfinity), 8, _ => Color.FromArgb(0x33, Accent.R, Accent.G, Accent.B));

        _lnCol.Foreground = _enc.Foreground = _zoomText.Foreground = T1;
        _enc.FontSize = 11.5;
        _enc.Margin = new Thickness(0, 0, 8, 0);
        var line = Small(Mid(_lnCol), () => { CloseFoot(); _editor?.AskLine(); });
        SetTip(line, Loc.T("notes.goto") + " (Ctrl+G)");

        var less = Small(Mid(new TextBlock { Text = "−", Foreground = T1, VerticalAlignment = VerticalAlignment.Center }), () => Zoom(_zoom - 0.1));
        var more = Small(Mid(new TextBlock { Text = "+", Foreground = T1, VerticalAlignment = VerticalAlignment.Center }), () => Zoom(_zoom + 0.1));
        SetTip(less, Loc.T("notes.zoom.less") + " (Ctrl+−)");
        SetTip(more, Loc.T("notes.zoom.more") + " (Ctrl++)");
        Mid(_zoomText).Width = 44;
        _zoomText.TextAlignment = TextAlignment.Center;
        var zoom = new Border { CornerRadius = new CornerRadius(9), Background = W(0x0D), Height = 26, Child = Glows(new StackPanel { Orientation = Orientation.Horizontal, Children = { less, _zoomText, more } }, less, more) };

        // (one highlight: on the size in use, off to the one under the mouse and back)
        _scaleGlow = new Border { CornerRadius = new CornerRadius(8), Background = Frozen(Color.FromArgb(0x33, Accent.R, Accent.G, Accent.B)), HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = new TranslateTransform(), Width = 0 };
        var sizes = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (double s in Scales)
        {
            var b = Small(Mid(new TextBlock { Text = $"{s * 100:0}", VerticalAlignment = VerticalAlignment.Center }), () => SetScale(s));
            AutomationProperties.SetName(b, $"{s * 100:0}%");
            b.MouseEnter += (_, _) => GlowTo(b);
            _scaleBtns.Add(b);
            sizes.Children.Add(b);
        }
        sizes.MouseLeave += (_, _) => GlowTo(null);

        _footRows = new StackPanel
        {
            Width = 280, Margin = new Thickness(6),
            Children =
            {
                big, Row("notes.foot.place", Glows(new StackPanel { Children = { line } }, line)), Row("notes.foot.file", _enc), Row("notes.foot.text", zoom),
                Row("notes.foot.window", new Border { CornerRadius = new CornerRadius(9), Background = W(0x0D), Height = 26, Child = new Grid { Children = { _scaleGlow, sizes } } }, Loc.T("notes.scale.tip")),
            },
        };
        _footPanel = NotesMenu.Panel(_footRows);
        _footPanel.Background = Frozen(Color.FromArgb(0xFC, 0x1D, 0x15, 0x26)); // (the note's own text is right behind)
        _footPanel.RenderTransformOrigin = new Point(0.18, 1);
        _footPanel.Margin = new Thickness(8, 6, 12, 6);
        _footPanel.MouseEnter += (_, _) => _footTimer.Stop();
        _footPanel.MouseLeave += (_, _) => FootSoon(false, 220);
        _footPanel.PreviewMouseLeftButtonUp += (_, _) => _footHeld = true; // (used: it stays, even if the window changes size under the mouse)
        // (a window too small for it: smaller, never cut)
        _footCard = new Viewbox { StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Child = _footPanel, Visibility = Visibility.Collapsed };
        Grid.SetRowSpan(_footCard, 4);
        Panel.SetZIndex(_footCard, 15);
        page.Children.Add(_footCard);
    }

    private void FootSoon(bool up, double ms)
    {
        _footNext = up;
        _footTimer.Stop();
        _footTimer.Interval = TimeSpan.FromMilliseconds(ms);
        _footTimer.Start();
    }

    private void CloseFoot()
    {
        _footTimer.Stop();
        _footHeld = false;
        ShowFoot(false);
    }

    private void PinBack() => _pinBack.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb((byte)(_footUp || _footPin.IsMouseOver ? 0x14 : 0), 255, 255, 255), TimeSpan.FromMilliseconds(150)));

    private void ShowFoot(bool up)
    {
        if (up == _footUp) return;
        bool keys = !up && KeyAt is { } at && _footPanel.IsAncestorOf(at);
        _footUp = up;
        PinBack();
        _footTurn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(up ? 180 : 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = NotesMotion.Spring });
        _footCard.IsHitTestVisible = up;
        if (up)
        {
            _footCard.Visibility = Visibility.Visible;
            _footCard.UpdateLayout();
            GlowTo(null, slide: false);
            NotesMenu.Arrive(_footPanel, 0.95, -9);
            for (int i = 0; i < _footRows.Children.Count; i++)
            {
                var row = (FrameworkElement)_footRows.Children[i];
                var t = new TranslateTransform();
                row.RenderTransform = t;
                t.BeginAnimation(TranslateTransform.YProperty, NotesMotion.Later(7, 0, 300, i * 28));
                row.BeginAnimation(OpacityProperty, NotesMotion.Later(0, 1, 220, i * 28));
            }
            return;
        }
        if (keys) Go(_footPin);
        var span = TimeSpan.FromMilliseconds(140);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var parts = ((TransformGroup)_footPanel.RenderTransform).Children;
        parts[0].BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, span) { EasingFunction = ease });
        parts[0].BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, span) { EasingFunction = ease });
        parts[1].BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(9, span) { EasingFunction = ease });
        var fade = new DoubleAnimation(0, span);
        fade.Completed += (_, _) => { if (!_footUp) _footCard.Visibility = Visibility.Collapsed; };
        _footPanel.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>The window sizes' highlight goes to this one, or back to the one in use, with the buttons' spring.</summary>
    private void GlowTo(KeyButton? b, bool slide = true)
    {
        b ??= _scaleBtns[Math.Max(0, Array.IndexOf(Scales, S.NotesScale))];
        if (b.ActualWidth <= 0) return;
        double x = b.TranslatePoint(new Point(), (UIElement)b.Parent).X;
        var t = (TranslateTransform)_scaleGlow.RenderTransform;
        var span = TimeSpan.FromMilliseconds(slide ? 260 : 0);
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, span) { EasingFunction = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut } });
        _scaleGlow.BeginAnimation(WidthProperty, new DoubleAnimation(b.ActualWidth, span) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    // ---------------------------------------------------------------- what it says

    /// <summary>The window's size, told for a moment when it <paramref name="changed"/>.</summary>
    private void ShowScale(bool changed)
    {
        _scaleText.Text = $"{S.NotesScale * 100:0}%";
        for (int i = 0; i < _scaleBtns.Count; i++)
        {
            bool on = Scales[i] == S.NotesScale;
            var t = (TextBlock)_scaleBtns[i].Child;
            t.Foreground = on ? FootInk : T2;
            t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        if (!changed) return;
        if (_footUp) { _footCard.UpdateLayout(); GlowTo(_scaleBtns.FirstOrDefault(b => b.IsMouseOver)); }
        _scaleRoom.Show(true);
        _scaleTimer.Stop();
        _scaleTimer.Start();
    }

    private void ShowZoom()
    {
        _zoomText.Text = $"{_zoom * 100:0}%";
        bool off = Math.Abs(_zoom - S.NotesZoom) > 0.01;
        if (off) _zoomOff.Text = _zoomText.Text; // (going away, it keeps what it said)
        _zoomRoom.Show(off);
    }

    private const double RingLength = Math.PI * (14 - 2.4) / 2.4; // (dashes are counted in line widths)

    private void ShowTasks(int done, int tasks)
    {
        if (tasks > 0)
        {
            Numbers(_tasks, Loc.F("notes.tasks.of", done, tasks));
            SetTip(_taskRing, Loc.F("notes.tasks", done, tasks));
            bool full = done == tasks, was = _taskInk.HasAnimatedProperties && (Color)_taskInk.GetAnimationBaseValue(SolidColorBrush.ColorProperty) == Green;
            var ink = full ? Green : Accent;
            _taskInk.Color = ink;
            _taskInk.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(ink, TimeSpan.FromMilliseconds(250)));
            _taskArc.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(RingLength * (1 - (double)done / tasks), TimeSpan.FromMilliseconds(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            _taskArc.BeginAnimation(OpacityProperty, new DoubleAnimation(done > 0 ? 1 : 0, TimeSpan.FromMilliseconds(200)));
            if (full && !was && _taskFile == _file) NotesMotion.Pop(_taskRing, 1.45); // (the last one ticked now, not a note opened already done)
        }
        _taskFile = _file;
        _taskRoom.Show(tasks > 0);
    }

    private void ShowCounts((int words, int chars, int done, int tasks) c)
    {
        if (c.words != _wordCount && _editor?.IsKeyboardFocusWithin == true) // (typing: the count hops)
        {
            var hop = new TranslateTransform();
            _words.RenderTransform = hop;
            hop.BeginAnimation(TranslateTransform.YProperty, NotesMotion.Later(-2.5, 0, 260, 0, NotesMotion.Spring));
        }
        (_wordCount, _charCount) = (c.words, c.chars);
        ShowCaret();
        ShowTasks(c.done, c.tasks);
    }

    /// <summary>The note's words and characters, or the selection's out of them.</summary>
    private void ShowWords()
    {
        Numbers(_words, _pickedWords > 0 ? Loc.F("notes.wordsof", _pickedWords, _wordCount) : Loc.F(_wordCount == 1 ? "notes.word" : "notes.words", _wordCount));
        _wordNum.Text = $"{(_pickedWords > 0 ? _pickedWords : _wordCount)}";
        _wordName.Text = _pickedWords > 0 ? Loc.F("notes.foot.wordsof", _wordCount) : Loc.T(_wordCount == 1 ? "notes.foot.word" : "notes.foot.words");
        _charNum.Text = $"{(_pickedChars > 0 ? _pickedChars : _charCount)}";
        _charName.Text = _pickedChars > 0 ? Loc.F("notes.foot.charsof", _charCount) : Loc.T("notes.foot.chars");
    }

    private void ShowCaret()
    {
        if (_editor == null) return;
        var (line, col, picked) = _editor.Where();
        _lnCol.Text = Loc.F("notes.lncol", line, col);
        ShowFormats();
        _pickedChars = picked;
        if (picked == 0) { _pickedWords = 0; _pickTimer.Stop(); }
        else if (!_pickTimer.IsEnabled) _pickTimer.Start(); // (while it's dragged: now and then, not at every letter)
        ShowWords();
    }

    /// <summary>Saved and already told: only the dot.</summary>
    private bool Rests => !_dirty && !_failed && !_restTimer.IsEnabled;

    private void UpdateStatus()
    {
        if (_file == null) return;
        var (text, color) = _failed ? (Loc.T("notes.notsaved"), Red)
            : _dirty && IsNote ? (Loc.T("notes.editing"), Accent)
            : _dirty ? (Loc.T("notes.unsaved"), Accent)
            : (Loc.T("notes.saved"), Green);
        if (_status.Text != text)
        {
            bool first = _status.Text.Length == 0, saved = !_dirty && !_failed;
            _status.Text = text;
            _status.Foreground = color == Accent ? FootInk : Br(color);
            _status.BeginAnimation(OpacityProperty, NotesMotion.Later(0, 1, 180, 50));
            if (_dot.Background is not SolidColorBrush { IsFrozen: false } ink) _dot.Background = ink = new SolidColorBrush(color);
            ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(color, TimeSpan.FromMilliseconds(200)));
            _again.Visibility = _failed ? Visibility.Visible : Visibility.Collapsed;
            _restTimer.Stop();
            _dot.Effect = null;
            Pulse(_dirty && IsNote && !_failed);
            if (saved && !first)
            {
                NotesMotion.Pop(_dot, 0.3);
                _dot.Effect = new DropShadowEffect { Color = Green, BlurRadius = 9, ShadowDepth = 0 };
                _restTimer.Start();
            }
            if (!first || !saved) _statusRoom.Show(true); // (a note just opened is saved: nothing to tell)
        }
        if (!_dirty) UpdateMeta();
    }

    /// <summary>The dot beats while there's something being written.</summary>
    private void Pulse(bool on)
    {
        if (_dot.RenderTransform is not ScaleTransform { IsFrozen: false } grow) _dot.RenderTransform = grow = new ScaleTransform();
        _dot.RenderTransformOrigin = new Point(0.5, 0.5);
        DoubleAnimation? Beat(double to) => on ? new DoubleAnimation(1, to, TimeSpan.FromMilliseconds(500)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } } : null;
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, Beat(0.6));
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, Beat(0.6));
        _dot.BeginAnimation(OpacityProperty, Beat(0.6));
    }

#if DEBUG
    internal string TestFooter => $"{_words.Text} | {_charNum.Text} {_charName.Text} | {_lnCol.Text} | {_tasks.Text} | {_zoomText.Text}";
    internal string TestFoot => $"{_words.Text} | {(_taskRoom.Open ? TipOf(_taskRing) : "")} | {_enc.Text} | {_zoomText.Text}";
    internal string TestStatus => _status.Text;
    internal (KeyButton Pin, Border Panel, Viewbox Card, KeyButton Again, Border Glow, List<KeyButton> Sizes) TestFootParts => (_footPin, _footPanel, _footCard, _again, _scaleGlow, _scaleBtns);
    internal (bool Status, bool Tasks, bool Zoom, bool Scale) TestFootOpen => (_statusRoom.Open, _taskRoom.Open, _zoomRoom.Open, _scaleRoom.Open);
    internal (double Status, double Zoom, double Scale) TestFootWidth => (_statusRoom.ActualWidth, _zoomRoom.ActualWidth, _scaleRoom.ActualWidth);
    internal (bool Up, bool Held) TestFootUp => (_footUp, _footHeld);
    internal void TestCloseFoot() => CloseFoot();
    internal void TestGo(FrameworkElement e) => Go(e);
    internal Color TestDot => ((SolidColorBrush)_dot.Background).Color;
    internal DockPanel TestFootBar => _foot;
    internal double TestTaskRing => 1 - _taskArc.StrokeDashOffset / RingLength;
#endif
}
