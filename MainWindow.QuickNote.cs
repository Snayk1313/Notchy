using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The quick note: a shortcut opens a small card on the island, ready to type. Enter keeps it at the end of the "Rápidas" note (with the day and the
/// time) or of one of the last ones, and gives the keyboard back to the app it came from. Closed without keeping, the text waits for the next time.
/// </summary>
public partial class MainWindow
{
    private const double QuickWidth = 430;
    private Grid _quickPanel = null!;
    private StackPanel _quickWriting = null!, _quickTo = null!;
    private DockPanel _quickDone = null!;
    private TextBox _quickBox = null!;
    private TextBlock _quickHint = null!, _quickTip = null!, _quickDoneText = null!, _quickOpenNote = null!, _quickEnterText = null!;
    private Border _quickEnter = null!;
    private readonly EyesFace _quickFace = new() { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(16, 13, 0, 0), Color = NotesColor };
    private readonly DispatcherTimer _quickDoneTimer = new() { Interval = TimeSpan.FromSeconds(2.4) };

    private bool _quickShown, _quickKept; // on the island; already kept: just saying where
    private bool _quickTaking;            // (taking the front flickers through a deactivation)
    private double _quickHeight = 34, _quickFaceLast;
    private IntPtr _quickBack;            // the window that had the keyboard
    private int _quickPick;
    private List<(string title, string? path)> _quickNotes = new(); // the first is "Rápidas" (null: not made yet)
    private string? _quickKeptIn;

    /// <summary>Over everything else on the island, except a timer or an alarm ringing.</summary>
    private bool QuickHolds => (_quickShown || _quickLeaving) && _ring == null;

    /// <summary>What was typed and not kept is stored under this name.</summary>
    private static string QuickDraft => Path.Combine(NotesStore.Folder, "\u0001quick");

    private void InitQuickNote()
    {
        _quickPanel = new Grid { Width = QuickWidth, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0, IsHitTestVisible = false, Visibility = Visibility.Hidden, Background = Brushes.Transparent };
        _quickPanel.MouseLeftButtonUp += (_, e) => e.Handled = true; // (a click on the island opens it)
        _quickPanel.Children.Add(_quickFace);

        _quickBox = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White, CaretBrush = Br(NotesColor), SelectionBrush = Br(NotesColor),
            FontSize = 13.5, Padding = new Thickness(-2, 0, 0, 0), FocusVisualStyle = null, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 3 * 18, MaxHeight = 6 * 18, // (not MinLines: it only counts once the box was shown)
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        TypingSound.Attach(_quickBox);
        _quickBox.PreviewMouseLeftButtonDown += (_, _) => { if (!_quickBox.IsKeyboardFocused) TakeQuickKeyboard(); };
        _quickBox.PreviewKeyDown += QuickKey;
        _quickBox.TextChanged += (_, _) => { ShowQuickReady(); FitQuick(); };
        _quickHint = new TextBlock { FontSize = 13.5, Foreground = White(0x70), IsHitTestVisible = false };

        _quickEnterText = new TextBlock { Text = "Enter", FontSize = 10, FontWeight = FontWeights.SemiBold };
        _quickEnter = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(10, 1, 0, 0), VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.Hand, Child = _quickEnterText };
        _quickEnter.MouseLeftButtonUp += (_, e) => { e.Handled = true; KeepQuick(); };
        var line = new DockPanel { Margin = new Thickness(49, 10, 14, 0) };
        DockPanel.SetDock(_quickEnter, Dock.Right);
        line.Children.Add(_quickEnter);
        line.Children.Add(new Grid { Children = { _quickHint, _quickBox } });

        _quickTo = new StackPanel { Orientation = Orientation.Horizontal };
        _quickTip = new TextBlock { FontSize = 10, Foreground = White(0x70), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
        var to = new DockPanel { Margin = new Thickness(49, 8, 14, 11) };
        DockPanel.SetDock(_quickTo, Dock.Left);
        to.Children.Add(_quickTo);
        to.Children.Add(_quickTip);
        _quickWriting = new StackPanel { Children = { line, to } };

        _quickDoneText = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _quickOpenNote = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = NotesMenu.Pink, Background = Brushes.Transparent, Padding = new Thickness(10, 4, 6, 4), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        _quickOpenNote.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            string? note = _quickKeptIn;
            CloseQuickNote();
            if (note != null) OpenInNotesWindow(new[] { note });
        };
        _quickDone = new DockPanel { Height = 40, Margin = new Thickness(49, 0, 10, 0), Visibility = Visibility.Collapsed };
        DockPanel.SetDock(_quickOpenNote, Dock.Right);
        _quickDone.Children.Add(_quickOpenNote);
        _quickDone.Children.Add(_quickDoneText);

        NotesMenu.Clicks(_quickPanel).Children.Add(new StackPanel { Children = { _quickWriting, _quickDone } });
        ((Panel)CompactPanel.Parent).Children.Add(_quickPanel);
        InitQuickPill();

        _quickDoneTimer.Tick += (_, _) => { if (!_quickPanel.IsMouseOver) CloseQuickNote(); };
        Deactivated += (_, _) => { if (_quickShown && !_quickKept && !_quickTaking) CloseQuickNote(); };
        SetQuickHotkey(S.NotesQuickHotkey);
    }

    private KeyboardHook? _quickHook;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "keybd_event")] private static extern void SendKey(byte vk, byte scan, uint flags, UIntPtr extra);

    /// <summary>The quick note's shortcut (Win+Alt+Q by default; "" = none), through the keyboard hook like the capture's.</summary>
    public void SetQuickHotkey(string name)
    {
        _quickHook?.Dispose();
        _quickHook = null;
        if (KeyboardHook.Parse(name) is not { } k) return;
        _quickHook = new KeyboardHook((vk, down) =>
        {
            if (vk != k.vk || HeldMods() != k.mods) return false;
            if (down)
                Dispatcher.BeginInvoke(() =>
                {
                    // a key nobody uses, so letting go of Win doesn't open the Start menu (nor Alt an app's menu bar)
                    if ((k.mods & (KeyboardHook.ModWin | KeyboardHook.ModAlt)) != 0) { SendKey(0xE8, 0, 0, UIntPtr.Zero); SendKey(0xE8, 0, 2, UIntPtr.Zero); }
                    OpenQuickNoteFromKeys();
                });
            return true;
        });
    }

    /// <summary>The shortcut: the card opens ready to type (pressed again: closes, the text waits).</summary>
    internal void OpenQuickNoteFromKeys()
    {
        if (_quickShown && !_quickKept) { LeaveQuick(); return; }
        if (FullscreenHidesIsland || _introActive) return;
        ShowQuickNote();
        TakeQuickKeyboard();
    }

    private void ShowQuickNote()
    {
        LeaveNotes();
        _quickDoneTimer.Stop();
        var others = NotesStore.List();
        string title = Loc.T("notes.quick");
        bool Is(string name) => string.Equals(name, title, StringComparison.CurrentCultureIgnoreCase);
        _quickNotes = others.Where(n => !Is(n.Title)).Take(2).Select(n => (n.Title, (string?)n.Path)).Prepend((title, others.FirstOrDefault(n => Is(n.Title))?.Path)).ToList();
        _quickPick = 0;
        _quickKept = false;
        _quickHint.Text = Loc.T("notes.quick.hint");
        _quickWriting.Visibility = Visibility.Visible;
        _quickDone.Visibility = Visibility.Collapsed;
        _quickBox.Text = NoteDrafts.Read(QuickDraft) ?? "";
        _quickBox.CaretIndex = _quickBox.Text.Length;
        ShowQuickPick();
        ShowQuickReady();
        _quickFaceLast = _faceClock.Elapsed.TotalSeconds;
        _chatPinned = _clickOpened = _hoverActive = _hoverRequested = _holdOpenAfterPill = false;
        FitQuick(); // (the size is known before the island starts to grow)
        _quickShown = true;
        // the music on the island comes off as a pill and goes down under the note (already on its way back: down again)
        if (_quickLeaving)
        {
            _quickLeaving = false;
            SplitQuickTo(1);
            FitCompactText();
        }
        else if (!_quickPillOn && _state == IslandState.Compact && _compactMode == CompactMode.Music) ShowQuickPill(fromIsland: true);
        _compactMode = CompactMode.None; // (shown again over its own "Guardado": the island takes the new size)
        UpdateState();
    }

    private void TakeQuickKeyboard()
    {
        if (_hwnd == IntPtr.Zero) return;
        var front = ScreenContext.ForegroundWindow();
        if (front != _hwnd) _quickBack = front;
        _quickTaking = true;
        Native.SetActivatable(_hwnd, true);
        Native.FocusWindow(_hwnd); // (over Explorer, Activate alone is refused and the keys stay there)
        Activate();
        _quickBox.Focus();
        Keyboard.Focus(_quickBox);
        Dispatcher.BeginInvoke(() => _quickTaking = false, DispatcherPriority.Background);
    }

    private void QuickKey(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if (e.Key == Key.Enter && (mods & ModifierKeys.Shift) == 0) KeepQuick();
        else if (e.Key == Key.Escape) LeaveQuick();
        else if (e.Key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift)
        {
            _quickPick = (_quickPick + (mods == ModifierKeys.Shift ? _quickNotes.Count - 1 : 1)) % _quickNotes.Count;
            ShowQuickPick();
        }
        else return;
        e.Handled = true;
    }

    /// <summary>Where it goes: the one lit. (Tab goes round them.)</summary>
    private void ShowQuickPick()
    {
        _quickTo.Children.Clear();
        for (int i = 0; i < _quickNotes.Count; i++)
        {
            int at = i;
            bool on = i == _quickPick;
            var chip = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 2, 9, 3), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand, BorderThickness = new Thickness(1),
                Background = on ? Br(WithAlpha(NotesColor, 0x38)) : White(0x14), BorderBrush = on ? Br(WithAlpha(NotesColor, 0x80)) : Brushes.Transparent,
                Child = new TextBlock { Text = _quickNotes[i].title, FontSize = 11, MaxWidth = 92, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = on ? NotesMenu.Pink : White(0xB0) },
            };
            chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; _quickPick = at; ShowQuickPick(); _quickBox.Focus(); };
            _quickTo.Children.Add(chip);
        }
        _quickTip.Text = _quickNotes.Count > 1 ? Loc.T("notes.quick.tab") : "";
        _quickTip.Foreground = White(0x70);
    }

    private void ShowQuickReady()
    {
        bool has = !string.IsNullOrWhiteSpace(_quickBox.Text);
        _quickHint.Visibility = _quickBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _quickEnter.Background = has ? Br(NotesColor) : White(0x14);
        _quickEnterText.Foreground = has ? Br(Color.FromRgb(0x2A, 0x0B, 0x33)) : White(0x80);
    }

    private void KeepQuick()
    {
        string text = _quickBox.Text.Trim();
        if (_quickKept) return;
        if (text.Length == 0) { LeaveQuick(); return; }
        var (title, path) = _quickNotes[_quickPick];
        string add = _quickPick == 0 ? $"{DateTime.Now.ToString(Loc.T("notes.quick.stamp"), System.Globalization.CultureInfo.InvariantCulture)}  {text}" : text;
        _quickKeptIn = KeepInNote(path != null && File.Exists(path) ? path : null, _ => add, title);
        if (_quickKeptIn == null)
        {
            // (what was typed stays here to try again)
            _quickTip.Text = Loc.T("notes.quick.failed");
            _quickTip.Foreground = Br(Color.FromRgb(0xFF, 0x8A, 0x80));
            _quickFace.React(Mood.Sad, 2);
            return;
        }
        _quickKept = true;
        _quickBox.Text = "";
        NoteDrafts.Delete(QuickDraft);
        _quickDoneText.Inlines.Clear();
        _quickDoneText.Inlines.Add(new System.Windows.Documents.Run("✓ ") { Foreground = Br(DoneGreen) });
        _quickDoneText.Inlines.Add(Loc.F("notes.kept", Path.GetFileNameWithoutExtension(_quickKeptIn)));
        _quickOpenNote.Text = Loc.T("notes.kept.open");
        _quickWriting.Visibility = Visibility.Collapsed;
        _quickDone.Visibility = Visibility.Visible;
        _quickDone.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(220))));
        _quickFace.LookAt(null, null);
        _quickFace.React(Mood.Happy, 2.4);
        FitQuick();
        GiveKeyboardBack();
        _quickDoneTimer.Start();
        // (the outline is drawn around the size the island ends up with)
        var light = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Dur(360)) };
        light.Tick += (_, _) => { light.Stop(); if (_quickKept && _quickShown) GlowOutline(NotesColor); };
        light.Start();
    }

    /// <summary>Closed by hand (Esc, the shortcut): the app it came from goes on.</summary>
    private void LeaveQuick()
    {
        CloseQuickNote();
        GiveKeyboardBack();
    }

    private void CloseQuickNote()
    {
        if (!_quickShown) return;
        _quickShown = false;
        _quickDoneTimer.Stop();
        if (!_quickKept)
        {
            if (string.IsNullOrWhiteSpace(_quickBox.Text)) NoteDrafts.Delete(QuickDraft);
            else NoteDrafts.Write(QuickDraft, _quickBox.Text);
        }
        _clickOpened = _hoverActive = _hoverRequested = false;
        if (_quickPillOn && !_quickPillFading && _compactMode == CompactMode.QuickNote && DecideCompact() == CompactMode.Music)
        {
            MergeQuickPill();
            return;
        }
        ReturnMusicPanel();
        UpdateState();
    }

    private void GiveKeyboardBack()
    {
        _ignoreHoverUntil = DateTime.UtcNow.AddSeconds(1); // (the mouse resting on the island doesn't open it because of this)
        if (_quickBox.IsKeyboardFocused) Keyboard.ClearFocus();
        if (_hwnd == IntPtr.Zero) return;
        bool mine = Native.IsForeground(_hwnd);
        Native.SetActivatable(_hwnd, false);
        if (mine && _quickBack != IntPtr.Zero) Native.FocusWindow(_quickBack);
        _quickBack = IntPtr.Zero;
    }

    /// <summary>The card as tall as what's in it (more lines); the island follows.</summary>
    private void FitQuick()
    {
        _quickPanel.UpdateLayout(); // (Measure alone would answer with the size from before the change)
        _quickPanel.Measure(new Size(QuickWidth, double.PositiveInfinity)); // (not held back by the island's height now)
        double height = Math.Ceiling(_quickPanel.DesiredSize.Height);
        if (height < 1 || Math.Abs(height - _quickHeight) < 0.5) return;
        _quickHeight = height;
        if (_quickPillOn && !_quickLeaving && OnSide) ResizeMusic(); // (less room under the note for a long line)
        if (_state == IslandState.Compact && _compactMode == CompactMode.QuickNote) AnimateIslandSize(TargetSize(IslandState.Compact), bigMove: false);
    }

    /// <summary>Every frame while it's open: the eyes follow what's being typed.</summary>
    private void UpdateQuickFrame()
    {
        UpdateQuickPill();
        if (!_quickShown || _compactMode != CompactMode.QuickNote) return;
        double now = _faceClock.Elapsed.TotalSeconds, dt = Math.Clamp(now - _quickFaceLast, 0, 0.1);
        _quickFaceLast = now;
        if (!_quickKept && _quickBox.ActualWidth > 0)
        {
            var at = _quickBox.GetRectFromCharacterIndex(_quickBox.CaretIndex);
            if (!at.IsEmpty) _quickFace.LookAt(0.2 + 0.8 * at.X / _quickBox.ActualWidth, at.Y / 40 - 0.2);
        }
        _quickFace.Update(dt);
        _quickFace.Visibility = BubbleEyesAround ? Visibility.Hidden : Visibility.Visible;
    }
}
