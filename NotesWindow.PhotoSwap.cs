using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Notchy;

/// <summary>"Trocar foto": a strip under a note's picture with others of the same thing (Wikimedia Commons). Pointing at one shows it in the note; a click puts it there.</summary>
public sealed partial class NotesWindow
{
    private const int SwapCount = 8;
    private Popup? _swap;
    /// <summary>Ctrl+V while it's open; false: no picture was copied.</summary>
    private Func<bool>? _swapPaste;

    private void ShowSwap(NoteEditor ed, NoteImages row, int i, FrameworkElement pic)
    {
        if (ed != _editor || JobHere) return;
        var stop = new CancellationTokenSource();
        var pop = _swap = new Popup { PlacementTarget = pic, Placement = PlacementMode.Bottom, VerticalOffset = 0, HorizontalOffset = -12, AllowsTransparency = true, StaysOpen = false };
        bool picked = false;
        double width = Math.Clamp(pic.ActualWidth * _zoom, 330, 460), cell = (width - 3 * 7) / 4;
        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(-3.5, -3.5, -3.5, 0) };
        var none = new TextBlock { Text = Loc.T("notes.photo.none"), FontSize = 12.5, Foreground = T3, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        Action<string>? find = null;
        var field = ClaudeField(Loc.T("notes.photo.field"), 35, 12.5, s => find!(s), out var box);
        var (paste, thumb, pasteSays) = PasteButton();
        DockPanel.SetDock(paste, Dock.Right);
        var foot = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { paste, field } };
        string words = NotePhotos.WordsFor(row.Items[i]);
        var area = new Grid { Children = { grid, none } };
        var panel = NotesMenu.Panel(new StackPanel { Width = width, Margin = new Thickness(5), Children = { area, foot } }, edge: ClaudeOrange);
        panel.RenderTransformOrigin = new Point(0.3, 0);
        pop.Child = panel;
        find = Search;
        if (words.Length > 0) Search(words);
        else area.Visibility = Visibility.Collapsed; // (nothing says what the picture is of: it's asked for)
        NotesMenu.Open(pop, () =>
        {
            _popClosed = DateTime.UtcNow;
            stop.Cancel();
            if (!picked) row.Try(i, null);
        }, 0.95, 9);
        if (IsActive && !NotesMenu.ByKey && words.Length == 0) box.Focus();

        // ---- the picture that was copied, if there's one: seen in the note under the mouse, there with a click or Ctrl+V
        BitmapSource? copied = null;
        Func<string>? keep = null;
        var ready = Copied();
        _swapPaste = () => { if (keep == null) return false; Paste(); return true; };
        panel.PreviewKeyDown += (_, e) => { if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && _swapPaste!()) e.Handled = true; };
        paste.MouseEnter += (_, _) => { if (!picked && copied != null) { Paint(paste, Lights(0x59)); row.Try(i, copied); } };
        paste.MouseLeave += (_, _) => { if (!picked && copied != null) { Paint(paste, Lights(0x26)); row.Try(i, null); } };
        paste.MouseLeftButtonUp += (_, e) => { e.Handled = true; Paste(); };

        async Task Copied()
        {
            try
            {
                if (NoteEditor.OnClipboard() is not { } d || !NotePictures.Has(d)) return;
                if (NotePictures.Files(d).FirstOrDefault() is { } file)
                {
                    keep = () => NotePictures.Import(ed.Folder, file);
                    copied = await NotePictures.LoadAsync(file, 900);
                }
                else if (NotePictures.Copied(d) is { } png)
                {
                    byte[] bytes = Array.Empty<byte>();
                    keep = () => NotePictures.Save(ed.Folder, bytes);
                    copied = await Task.Run(() => Decode(bytes = png()));
                }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or OutOfMemoryException or ArgumentException or NotSupportedException or InvalidOperationException or IOException) { App.Log(ex); }
            if (copied == null) { keep = null; return; }
            paste.IsEnabled = true;
            paste.Cursor = Cursors.Hand;
            paste.Background = Lights(0x26);
            paste.BorderBrush = Lights(0x55);
            pasteSays.Text = Loc.T("notes.photo.paste");
            pasteSays.Foreground = TagInk;
            thumb.Child = null;
            thumb.Background = new ImageBrush(copied) { Stretch = Stretch.UniformToFill };
            NotesMotion.Pop(paste, 0.85);
        }

        async void Paste()
        {
            if (picked) return;
            await ready;
            if (picked || copied == null || !pop.IsOpen) return;
            picked = true;
            row.Try(i, copied);
            pop.IsOpen = false;
            string? at = null;
            try { at = await Task.Run(keep!); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException) { App.Log(ex); }
            Put(ed, row, i, at, "notes.image.failed");
        }

        async void Search(string what)
        {
            stop.Cancel();
            var mine = stop = new CancellationTokenSource();
            area.Visibility = Visibility.Visible;
            none.Visibility = Visibility.Collapsed;
            row.Try(i, null);
            var frames = new List<KeyButton>();
            grid.Children.Clear();
            for (int k = 0; k < SwapCount; k++)
            {
                var f = new KeyButton { Height = cell * 0.75, Margin = new Thickness(3.5), CornerRadius = new CornerRadius(9), Background = W(0x12), BorderThickness = new Thickness(2), BorderBrush = Clear, LitBrush = Orange, IsEnabled = false };
                RenderOptions.SetBitmapScalingMode(f, BitmapScalingMode.HighQuality);
                frames.Add(f);
                grid.Children.Add(f);
                NotesMotion.Pop(f, 0.8, 30 + k * 28, fade: true);
            }
            try
            {
                var found = (await NotePhotos.SearchAsync(what, SwapCount + 1, 500, mine.Token)).Where(p => !IsThis(p, row.Items[i])).Take(SwapCount).ToList();
                mine.Token.ThrowIfCancellationRequested();
                for (int k = found.Count; k < SwapCount; k++) frames[k].Visibility = found.Count == 0 ? Visibility.Hidden : Visibility.Collapsed;
                none.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                // (two at a time: more in a row and Wikimedia asks to wait)
                int at = -1;
                async Task Some()
                {
                    for (int k = ++at; k < found.Count; k = ++at) await Fill(frames[k], found[k], mine.Token);
                }
                await Task.WhenAll(Some(), Some());
            }
            catch (OperationCanceledException) { }
        }

        async Task Fill(KeyButton f, NotePhoto photo, CancellationToken token)
        {
            var bmp = await NotePhotos.GetAsync(photo.Url, token) is { } bytes ? await Task.Run(() => Decode(bytes), token) : null;
            token.ThrowIfCancellationRequested();
            if (bmp == null) { f.Visibility = Visibility.Collapsed; return; }
            f.Child = new Border { CornerRadius = new CornerRadius(7), Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill } };
            f.Child.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            f.IsEnabled = true;
            f.Cursor = Cursors.Hand;
            AutomationProperties.SetName(f, Path.GetFileNameWithoutExtension(photo.File));
            f.MouseEnter += (_, _) => { f.BorderBrush = Orange; if (!picked) row.Try(i, bmp); };
            f.MouseLeave += (_, _) => { f.BorderBrush = Clear; if (!picked && !grid.IsMouseOver) row.Try(i, null); };
            f.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (picked) return;
                picked = true;
                row.Try(i, bmp);
                pop.IsOpen = false;
                PutPhoto(ed, row, i, words.Length > 0 ? words : box.Text.Trim(), photo);
            };
        }
    }

    /// <summary>"Colar" beside the search: dimmed until there's a copied picture, then with that picture in small.</summary>
    private static (KeyButton Button, Border Thumb, TextBlock Says) PasteButton()
    {
        var thumb = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center, Child = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M4.5 2.5H3v9.5h8V2.5H9.5M5 1.5h4v2H5z"), Stroke = T3, StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        } };
        RenderOptions.SetBitmapScalingMode(thumb, BitmapScalingMode.HighQuality);
        var says = new TextBlock { Text = Loc.T("notes.photo.paste.none"), FontSize = 12.5, Foreground = T3, Margin = new Thickness(6, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center };
        var b = new KeyButton
        {
            Height = 35, CornerRadius = new CornerRadius(10), Padding = new Thickness(5, 0, 11, 0), Margin = new Thickness(7, 0, 0, 0), BorderThickness = new Thickness(1), BorderBrush = W(0x14), Background = W(0x0A), LitBrush = Orange, IsEnabled = false,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { thumb, says } },
        };
        Presses(b);
        return (b, thumb, says);
    }

    /// <summary>The picture the note already has, by the name kept in its file.</summary>
    private static bool IsThis(NotePhoto p, MdImage now) =>
        NotePictures.NameOf(now.Url).Contains(NotesStore.CleanTitle(Path.GetFileNameWithoutExtension(p.File).Replace('_', ' ')) is { Length: > 40 } s ? s[..40] : NotesStore.CleanTitle(Path.GetFileNameWithoutExtension(p.File)), StringComparison.OrdinalIgnoreCase);

    private static BitmapSource? Decode(byte[] bytes)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.StreamSource = new MemoryStream(bytes);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or IOException or OverflowException or System.Runtime.InteropServices.COMException) { return null; }
    }

    private async void PutPhoto(NoteEditor ed, NoteImages row, int i, string words, NotePhoto photo)
    {
        string? at = await NotePhotos.KeepAsync(ed.Folder, words, NotePhotos.Wide(photo, 960), CancellationToken.None)
            ?? await NotePhotos.KeepAsync(ed.Folder, words, photo, CancellationToken.None); // (some have no bigger one)
        if (!Put(ed, row, i, at, "notes.photo.failed") && at != null && NotePictures.Resolve(ed.Folder, at) is { } unused)
            try { File.Delete(unused); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); } // (the note was closed meanwhile: the file just made has no use)
    }

    /// <summary>The picture kept at <paramref name="at"/> into the note; null: it couldn't be, which is said. False: it isn't there.</summary>
    private bool Put(NoteEditor ed, NoteImages row, int i, string? at, string failed)
    {
        if (at != null && ed == _editor && ed.SwapPicture(row, i, at)) return true;
        row.Try(i, null);
        if (at != null) return false;
        ShowBar(Loc.T(failed));
        _barTimer.Start();
        return false;
    }

#if DEBUG
    internal KeyButton? TestPaste => TestSwapPanel is { } p ? KeyButton.In(p).OfType<KeyButton>().FirstOrDefault(k => k.Child is StackPanel) : null;
    internal bool TestCtrlV() => _swapPaste!();
    internal List<KeyButton> TestSwap => _swap is { IsOpen: true, Child: FrameworkElement p } ? KeyButton.In(p).OfType<KeyButton>().Where(k => k.Child is Border).ToList() : new();
    internal FrameworkElement? TestSwapPanel => _swap is { IsOpen: true } p ? p.Child as FrameworkElement : null;
#endif
}
