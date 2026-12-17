using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Notchy;

// The shelf's keys (chosen 30/11/2026, A of the previews): Notchy never takes the keyboard, so they only count with the
// island open on the shelf and the mouse over it (a low-level hook lives only then); anywhere else the keys go to your app.
// Ctrl+A marks all, Del takes off the shelf (the file stays where it is; Desfazer), F2 renames, Esc leaves the menu or the
// selection, Enter opens, Ctrl+C copies the files. The ••• menu and the selecting hint show them.
public partial class MainWindow
{
    private KeyboardHook? _shelfKeys;
    private List<string> _shelfMenuPaths = new(); // the files the open ••• menu is for
    private readonly HashSet<int> _shelfKeysEaten = new();

    /// <summary>Each frame: the hook is there exactly while the keys can count.</summary>
    private void SyncShelfKeys()
    {
        bool want = _state == IslandState.Expanded && _tab == Tab.Shelf && _shelf.Count > 0 && Island.IsMouseOver;
        if (want == (_shelfKeys != null)) return;
        // (ShelfKey reads the island: it runs on the UI thread, and only while the mouse is over the shelf)
        if (want) _shelfKeys = new KeyboardHook((vk, down) => Dispatcher.Invoke(() => ShelfKey(vk, down)));
        else
        {
            _shelfKeys!.Dispose();
            _shelfKeys = null;
            _shelfKeysEaten.Clear();
        }
    }

    /// <summary>(virtual key, down) → swallow it? Quick: the work itself runs after.</summary>
    private bool ShelfKey(int vk, bool down)
    {
        if (!down) return _shelfKeysEaten.Remove(vk); // (the key's release goes where its press went)
        if (Keyboard.FocusedElement is TextBox) return false; // (renaming: the box has the keys)
        bool ctrl = Native.IsKeyDown(0x11), other = Native.IsKeyDown(0x12) || Native.IsKeyDown(0x5B) || Native.IsKeyDown(0x5C) || Native.IsKeyDown(0x10);
        if (other) return false;
        Action? act = (vk, ctrl) switch
        {
            (0x41, true) => () => { SoundService.Play(Sfx.Click); _shelfSel.MarkAll(); },
            (0x43, true) => () => ShelfCopyFiles(ShelfKeyTargets()),
            (0x2E, false) => ShelfKeyTargets() is { Count: > 0 } t ? () => RemoveFromShelf(t) : null,
            (0x71, false) => ShelfKeyTargets() is { Count: 1 } r ? () => RunShelfAct(r, "rename", null) : null,
            (0x0D, false) => ShelfKeyTargets() is { Count: > 0 } o ? () => ShelfOpen(o) : null,
            (0x1B, false) => _shelfMenu != null || _shelfTray != null ? CloseShelfMenu
                : _shelfSel.Mode ? () => _shelfSel.Reset() : null,
            _ => null
        };
        if (act == null) return false;
        _shelfKeysEaten.Add(vk);
        Dispatcher.BeginInvoke(act);
        return true;
    }

    private string? ShelfHovered() => _shelfCards.FirstOrDefault(kv => kv.Value.card.IsMouseOver).Key;

    /// <summary>The files the open ••• menu is for; or the marked files; or else the one under the mouse.</summary>
    private List<string> ShelfKeyTargets()
    {
        if (_shelfMenu != null) return _shelfMenuPaths.Where(_shelf.Contains).ToList();
        var marked = _shelf.Where(_shelfSel.Marked.Contains).ToList();
        return marked.Count > 0 ? marked : ShelfHovered() is { } h ? new List<string> { h } : new List<string>();
    }

    private static void ShelfOpen(List<string> paths)
    {
        foreach (var p in paths.Take(10)) // (a slip on a big selection shouldn't open dozens of windows)
            try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); } catch { }
    }

    private void ShelfCopyFiles(List<string> paths)
    {
        if (paths.Count == 0) return;
        var list = new StringCollection();
        list.AddRange(paths.ToArray());
        try { Clipboard.SetFileDropList(list); } catch { return; }
        SoundService.Play(Sfx.Click);
        ShowShelfNote(Loc.T("sa.done.copy"), null);
    }

    /// <summary>Off the shelf (the files themselves stay where they are), with Desfazer putting them back where they were.</summary>
    private void RemoveFromShelf(List<string> paths)
    {
        var at = paths.Select(p => (p, i: _shelf.IndexOf(p))).Where(x => x.i >= 0).OrderBy(x => x.i).ToList();
        if (at.Count == 0) return;
        SoundService.Play(Sfx.Click);
        foreach (var (p, _) in at) _shelf.Remove(p);
        _shelfSel.Reset();
        SaveShelf();
        RenderShelf();
        ShowShelfNote(at.Count == 1 ? Loc.T("sa.done.remove") : Loc.F("sa.done.removeN", at.Count), () =>
        {
            foreach (var (p, i) in at)
                if (!_shelf.Contains(p)) _shelf.Insert(Math.Min(i, _shelf.Count), p);
            SaveShelf();
            RenderShelf();
        });
    }

    /// <summary>A key as a little keycap ("Ctrl", "F2", "Del").</summary>
    private static Border KeyCap(string key) => new()
    {
        Child = new TextBlock { Text = key, FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center },
        MinWidth = 16, Padding = new Thickness(4, 0, 4, 1), CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Color.FromArgb(0x1F, 255, 255, 255)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)), BorderThickness = new Thickness(1, 1, 1, 2)
    };

    /// <summary>The selecting hint, with its keys: "Clique para marcar · [Ctrl][A] todos · [Del] tirar · [Esc] sair".</summary>
    private void ShowShelfKeysHint()
    {
        ShelfHint.Inlines.Clear();
        ShelfHint.Inlines.Add(new Run(Loc.T("shelf.keys.mark")));
        foreach (var (keys, word) in new[] { (new[] { "Ctrl", "A" }, "shelf.keys.all"), (new[] { "Del" }, "shelf.keys.remove"), (new[] { "Esc" }, "shelf.keys.exit") })
        {
            ShelfHint.Inlines.Add(new Run(" · "));
            foreach (var k in keys)
            {
                var cap = KeyCap(k);
                cap.Margin = new Thickness(0, 0, 3, 0);
                ShelfHint.Inlines.Add(new InlineUIContainer(cap) { BaselineAlignment = BaselineAlignment.Center });
            }
            ShelfHint.Inlines.Add(new Run(Loc.T(word)));
        }
    }
}
