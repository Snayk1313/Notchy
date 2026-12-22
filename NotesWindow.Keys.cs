using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The window by keyboard: Tab goes from area to area, the arrows inside one, Enter clicks, Esc goes from the text to the list and back,
/// Alt+Up/Down changes notes, Ctrl+Shift+F searches them. A thin outline (<see cref="KeyRing"/>) slides to where the keyboard is and the
/// title bar's little page looks at it; a click of the mouse puts it out. Inside the text the keys are the editor's (Tab moves a list's line).
/// </summary>
public sealed partial class NotesWindow
{
    private readonly KeyRing _ring = new();
    private readonly TranslateTransform _iconLook = new();
    private FrameworkElement _appIcon = null!;
    private Border _newBtn = null!;
    private GlideScrollViewer _listScroll = null!;
    private bool _byKey, _keyPeek, _keyTip, _keyStay;
    /// <summary>Where the keyboard last went: back to it when a menu closes.</summary>
    private FrameworkElement? _keyBack;
    /// <summary>What the outline is around (null: put out).</summary>
    private FrameworkElement? _keyOn;
    /// <summary>Coming back to an area: the button it was left on.</summary>
    private readonly Dictionary<FrameworkElement, FrameworkElement> _keyLast = new();

    /// <summary>The app's icon, with eyes that move.</summary>
    private FrameworkElement AppIcon()
    {
        var eyes = new Canvas { RenderTransform = _iconLook };
        foreach (var r in NotesIcon.Eyes)
        {
            var eye = new Rectangle { Width = r.Width / 4, Height = r.Height / 4, RadiusX = r.Width / 8, RadiusY = r.Width / 8, Fill = Br(NotesIcon.Ink) };
            Canvas.SetLeft(eye, r.X / 4);
            Canvas.SetTop(eye, r.Y / 4);
            eyes.Children.Add(eye);
        }
        return _appIcon = new Grid
        {
            Width = 16, Height = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { new Image { Source = NotesIcon.Render(32, eyes: false) }, eyes },
        };
    }

    private void SetupKeys(Grid grid)
    {
        Grid.SetRowSpan(_ring, 2);
        Panel.SetZIndex(_ring, 30);
        grid.Children.Add(_ring);
        _root.PreviewMouseDown += (_, _) => { _byKey = false; ShowKeyPlace(); };
        _root.GotKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus != _root) return;
            // (Windows gives it to the whole window when a menu that was typed in closes: on to a place that takes keys)
            Dispatcher.BeginInvoke(() =>
            {
                if (KeyAt != _root) return;
                if (_byKey && _keyBack is { IsVisible: true } back) Go(back); else GoText();
            }, DispatcherPriority.Input);
        };
        _root.GotKeyboardFocus += (_, e) => { if (_byKey && e.NewFocus is FrameworkElement f) f.FocusVisualStyle = null; ShowKeyPlace(); };
        _root.LostKeyboardFocus += (_, e) => { if (e.NewFocus is not Visual v || !_root.IsAncestorOf(v)) ShowKeyPlace(gone: true); };
        // (bubbling, after the settings': what Esc closes first has already taken it)
        _root.KeyDown += (_, e) => { if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; EscKey(); } };
        _root.LayoutUpdated += (_, _) =>
        {
            if (_keyOn == null) return;
            if (_keyOn.IsVisible) { _ring.Follow(); return; }
            _keyOn = null; // (it went away, such as "Desfazer" after its time: the keyboard goes back to the text)
            _ring.Leave();
            GoText();
        };
    }

    private FrameworkElement? KeyAt => (TestQuietNow ? FocusManager.GetFocusedElement(FocusManager.GetFocusScope(_root)) : Keyboard.FocusedElement) as FrameworkElement;

    private bool InText => KeyAt is not { } at || _editor != null && (at == _editor || _editor.IsAncestorOf(at));

    private void Go(FrameworkElement to)
    {
        _byKey = true;
        _keyBack = to;
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(to), to);
        to.Focus();
        // (in the list with some air: the edges fade, and the group's name stays in sight)
        if (_list.IsAncestorOf(to)) to.BringIntoView(new Rect(0, -30, to.ActualWidth, to.ActualHeight + 60)); else to.BringIntoView();
        if (to == _search) _search.SelectAll();
        ShowKeyPlace();
    }

    private void GoText()
    {
        if (TestQuietNow) FocusManager.SetFocusedElement(FocusManager.GetFocusScope(_root), null);
        _editor?.Focus();
        ShowKeyPlace();
    }

    private FrameworkElement? OpenRow => _file == null ? null : _list.Children.OfType<KeyButton>().FirstOrDefault(r => r.Tag is string p && Same(p, _file.Path));

    // ---------------------------------------------------------------- where things are

    /// <summary>Tab's stops: each text box is one, the buttons of an area are one together.</summary>
    private List<(FrameworkElement Area, List<FrameworkElement> Parts)> KeyStops()
    {
        var all = new List<(FrameworkElement, List<FrameworkElement>)>();
        void Add(FrameworkElement? area)
        {
            if (area is not { IsVisible: true }) return;
            var parts = KeyButton.In(area);
            foreach (var box in parts.OfType<TextBox>()) all.Add((box, new() { box }));
            var buttons = parts.Where(p => p is not TextBox).ToList();
            // (docked to the right, the first in the code is the last on screen)
            if (area != _list && area != _footPanel) buttons = buttons.OrderBy(b => b.TranslatePoint(new Point(), area).X).ToList();
            if (buttons.Count > 0) all.Add((area, buttons));
        }
        Add(_newBtn);
        Add(_askBtn);
        Add(_search);
        Add(_list);
        Add(_tools);
        if (_gone is { IsHitTestVisible: true }) Add(_gone);
        Add(_bar);
        Add(_title);
        Add((FrameworkElement)_tagBtn.Parent);
        Add(_card);
        if (_editor != null) all.Add((_editor, new()));
        if (Shown(_findBar)) { Add(_findRow); Add(_replacePart); }
        foreach (var part in _sheetKeys) Add(part);
        Add(_hint.IsHitTestVisible ? _hint : null);
        Add(_stopBtn);
        Add(_foot);
        if (_footUp) Add(_footPanel);
        if (_panelOpen) Add(_panel); // shortcut: only its own buttons; the settings' switches and sliders need keys in SettingsWindow first
        Add(_told);
        Add(_titleBar);
        return all;
    }

    private void Land(FrameworkElement area, List<FrameworkElement> parts)
    {
        if (area == _editor) GoText();
        else if (area == _list && OpenRow is { } row) Go(row);
        else Go(_keyLast.TryGetValue(area, out var last) && parts.Contains(last) ? last : parts[0]);
    }

    // ---------------------------------------------------------------- the keys

    /// <summary>A key pressed outside the text, or one that leaves it; false: not ours.</summary>
    private bool KeyMoves(Key key, ModifierKeys mods, bool repeat)
    {
        if (NotePeek.IsOpen) return false;
        if (NotesMenu.IsFrom(_root)) return NotesMenu.Key(key, mods);
        if (mods == ModifierKeys.Alt && key is (Key.Up or Key.Down)) { StepNote(key == Key.Down ? 1 : -1); return true; }
        if (InText) return false;
        var at = KeyAt!;
        if (key == Key.Tab && (mods & ~ModifierKeys.Shift) == 0)
        {
            var stops = KeyStops();
            int i = stops.FindIndex(s => s.Parts.Contains(at)), to = i < 0 ? 0 : (i + (mods == ModifierKeys.Shift ? -1 : 1) + stops.Count) % stops.Count;
            Land(stops[to].Area, stops[to].Parts);
            return true;
        }
        if (mods != ModifierKeys.None) return false;
        if (at == _search)
        {
            if (key is not (Key.Down or Key.Enter) || KeyButton.In(_list).FirstOrDefault() is not { } first) return false;
            Go(first);
            return true;
        }
        if (at is not (KeyButton or KeyHead)) return false;
        if (key is Key.Enter or Key.Space) { if (!repeat) KeyClick(at); return true; }
        bool list = _list.IsAncestorOf(at);
        bool card = _footPanel.IsAncestorOf(at); // (rows of buttons: all four arrows)
        int step = key == Key.Down && (list || card) || key == Key.Right && !list ? 1 : key == Key.Up && (list || card) || key == Key.Left && !list ? -1 : 0;
        if (step == 0 && key is not (Key.Home or Key.End)) return false;
        var stop = KeyStops().FirstOrDefault(s => s.Parts.Contains(at));
        if (stop.Parts == null) return false;
        int now = stop.Parts.IndexOf(at), last = stop.Parts.Count - 1;
        if (list && step < 0 && now == 0) { Go(_search); return true; }
        // (a row of buttons goes round, the list doesn't)
        var next = stop.Parts[key == Key.Home ? 0 : key == Key.End ? last : list ? Math.Min(now + step, last) : (now + step + last + 1) % (last + 1)];
        _keyLast[stop.Area] = next;
        Go(next);
        return true;
    }

    private void KeyClick(FrameworkElement b)
    {
        bool note = b is KeyButton && _list.IsAncestorOf(b);
        _tipClicked = true;
        TipHide();
        _keyStay = b == _deleteBtn;
        NotesMenu.ByKey = true; // (a menu it opens has its first item lit)
        try { KeyButton.Click(b); }
        finally { NotesMenu.ByKey = _keyStay = false; }
        if (note) TextSoon(); // (on to its text)
        else if (b == _deleteBtn) Go(OpenRow ?? _newBtn); // (a second Enter must not delete the next one too)
    }

    /// <summary>Esc: from the text to the open note in the list, from anywhere else to the text.</summary>
    private void EscKey()
    {
        if (!InText) GoText();
        else if ((OpenRow ?? KeyButton.In(_list).FirstOrDefault()) is { } row) Go(row);
        else Go(_search);
    }

    /// <summary>Alt+Up/Down: the note above or below in the list as it is now (its search, its open groups), round at the ends.</summary>
    private void StepNote(int step)
    {
        var rows = _list.Children.OfType<KeyButton>().ToList();
        if (rows.Count == 0) return;
        if (step > 0 && _hidden > 0 && rows[^1] == OpenRow) { _most += RowsStep; RenderList(); rows = _list.Children.OfType<KeyButton>().ToList(); }
        int at = OpenRow is KeyButton open ? rows.IndexOf(open) : step > 0 ? -1 : 0;
        OpenFile((string)rows[(at + step + rows.Count) % rows.Count].Tag);
        OpenRow?.BringIntoView();
        TextSoon();
    }

    private void TextSoon() => Dispatcher.BeginInvoke(GoText, DispatcherPriority.Input);

    // ---------------------------------------------------------------- what's seen

    private void ShowKeyPlace(bool gone = false)
    {
        var at = KeyAt;
        // (in the text and in the title the caret already says it)
        var on = gone || !_byKey || InText || at == _root || at == _title || !_root.IsAncestorOf(at!) ? null : at == _search || at == _findBox || at == _replaceBox ? Around(at!) : at;
        // put away, the list comes out while the keyboard is in it
        bool peek = _sideAway && on != null && _sidePanel.IsAncestorOf(on);
        if (peek != _keyPeek)
        {
            _keyPeek = peek;
            if (_sideAway && (peek || !_sidePanel.IsMouseOver)) Peek(peek);
        }
        if (on == _keyOn) return;
        _keyOn = on;
        if (on == null) _ring.Leave();
        else _ring.Go(() => KeySpot(on), KeyInk(on));

        var look = on != null && KeySpot(on) is { } s ? s.Box.TopLeft + new Vector(s.Box.Width / 2, s.Box.Height / 2) - _appIcon.TranslatePoint(new Point(8, 8), _ring) : new Vector();
        if (look.Length > 0) look *= 1.3 / look.Length;
        var turn = new CubicEase { EasingMode = EasingMode.EaseOut };
        _iconLook.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(look.X, TimeSpan.FromMilliseconds(300)) { EasingFunction = turn });
        _iconLook.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(look.Y, TimeSpan.FromMilliseconds(300)) { EasingFunction = turn });

        // an icon's name, as under the mouse
        bool tip = TipOf(on) != null;
        if (!tip && !_keyTip) return;
        _keyTip = tip;
        _tipFor = tip ? on : null;
        _tipClicked = false;
        _tipWait.Stop();
        if (!tip) TipHide();
        else if (_tipShown || (DateTime.UtcNow - _tipGone).TotalMilliseconds < 450) TipShow();
        else _tipWait.Start();
    }

    /// <summary>A text box made by <see cref="Box"/>: the rounded field it's in.</summary>
    private static FrameworkElement Around(FrameworkElement box)
    {
        for (var d = box.Parent as FrameworkElement; d != null; d = d.Parent as FrameworkElement) if (d is Border b) return b;
        return box;
    }

    /// <summary>Where it stands, leaving out its own movement (pressed, or sliding in the list).</summary>
    private KeyRing.Spot? KeySpot(FrameworkElement e)
    {
        if (!e.IsVisible || VisualTreeHelper.GetParent(e) is not Visual parent || !_grid.IsAncestorOf(e)) return null;
        var at = parent.TransformToVisual(_ring).Transform((Point)VisualTreeHelper.GetOffset(e));
        var box = Rect.Inflate(new Rect(at, e.RenderSize), 1.5, 1.5);
        Rect? clip = null;
        if (_list.IsAncestorOf(e)) // (scrolled out of sight, it isn't drawn over what's above the list)
        {
            var seen = Rect.Inflate(new Rect(_listScroll.TranslatePoint(new Point(), _ring), _listScroll.RenderSize), 2, 2);
            if (!seen.Contains(box)) clip = seen;
        }
        else if (_cardRoom.IsAncestorOf(e))
        {
            var seen = new Rect(_cardRoom.TranslatePoint(new Point(), _ring), _cardRoom.RenderSize);
            if (!seen.Contains(box)) clip = seen;
        }
        return new(box, (e is Border b ? b.CornerRadius.TopLeft : 7) + 1.5, clip);
    }

    private Color KeyInk(FrameworkElement on) =>
        on == _claudeBtn || on == _askBtn || on == _stopBtn || _sheet.IsAncestorOf(on) || _hint.IsAncestorOf(on) || _card?.IsAncestorOf(on) == true ? ClaudeOrange
        : _gone?.IsAncestorOf(on) == true ? _goneLeaf!.Color
        : !_list.IsAncestorOf(on) || on.Tag is not string tag ? Accent
        : on is KeyHead ? NoteTags.All.FirstOrDefault(t => "#" + t.Name == tag)?.Ink ?? Accent
        : NoteTags.Of(tag)?.Ink ?? Accent;

#if DEBUG
    /// <summary>Tests: a key as the window gets it (none is really pressed).</summary>
    internal bool TestKey(Key key, ModifierKeys mods = ModifierKeys.None)
    {
        if (Keyed(key, mods, false)) return true;
        if (key != Key.Escape) return false;
        EscKey();
        return true;
    }
    internal string TestKeyAt => InText ? "texto" : KeyAt is TextBox b ? b == _search ? "busca" : b == _title ? "título" : "caixa" : new KeyPeer(KeyAt!).GetName();
    internal static Color TestAccent => Accent;
    internal KeyRing TestKeyRing => _ring;
    internal Rect? TestKeySpot => _keyOn == null ? null : KeySpot(_keyOn)?.Box;
    internal Vector TestLook => new(_iconLook.X, _iconLook.Y);
    internal bool TestInPanel => KeyAt is { } at && _panelOpen && _panel.IsAncestorOf(at);
    internal bool TestHasKeys => Keyboard.FocusedElement is Visual v && _root.IsAncestorOf(v) && v != _root;
    internal void TestMouse() { _byKey = false; ShowKeyPlace(); }
    internal string TestStops => string.Join(" > ", KeyStops().Select(s => s.Area == _editor ? "texto" : s.Area == _search ? "busca" : s.Area == _title ? "título" : string.Join(",", s.Parts.Select(p => new KeyPeer(p).GetName()))));
#endif
}
