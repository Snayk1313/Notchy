using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// Pictures in a note: a line of their own (<see cref="NoteImages"/>), pasted, dragged in or picked from a file. The line
/// is one paragraph with one element in it; anything typed there goes to a line of its own.
/// </summary>
public sealed partial class NoteEditor
{
    /// <summary>The note's folder: the pictures' addresses start there.</summary>
    internal string Folder { get; init; } = NotesStore.Folder;
    /// <summary>The island: a row with a thumbnail instead of the whole picture.</summary>
    internal bool SmallPictures { get; init; }
    internal bool CanEdit => !IsReadOnly;
    /// <summary>A picture to be seen big over the note: where it is now, what's shown there, its file.</summary>
    internal event Action<FrameworkElement, BitmapSource, string>? PictureOpened;
    /// <summary>A picture was pasted in a .txt, which can't hold one.</summary>
    internal event Action? PictureInPlain;
    /// <summary>A picture couldn't be copied to the note's folder.</summary>
    internal event Action? PictureFailed;

    /// <summary>
    /// The width pictures have. The scroll bar's is always left out, shown or not: if its coming shrank them, the note could get
    /// short enough for it to go, which made them grow and brought it back... for ever, with the app held still.
    /// </summary>
    internal double PictureRoom => Math.Max(60, (_rich!.ActualWidth > 0 ? _rich.ActualWidth : 480) - BarRoom - 14);
    internal void ShowPicture(FrameworkElement from, BitmapSource shown, string path) => PictureOpened?.Invoke(from, shown, path);
    /// <summary>A size changed (in place, like a to-do's tick: not a step of Ctrl+Z).</summary>
    internal void PictureChanged(NoteImages row)
    {
        if (Holder(row) is { Tag: PictureTag tag }) tag.Source = row.Source;
        Changed?.Invoke();
    }

    /// <summary>
    /// The pictures' line of the file, kept in the text's element: Ctrl+Z brings the element back with it but an empty Grid
    /// as its child (WPF only remakes its own controls), and the pictures are drawn again inside that Grid. An object changed
    /// in place: a new Tag would be a step of Ctrl+Z.
    /// </summary>
    private sealed class PictureTag { public string Source = ""; }

    private InlineUIContainer BuildPictures(MdLine l)
    {
        string source = MarkdownLite.Emit(l);
        return new InlineUIContainer(new NoteImages(source, this)) { Tag = new PictureTag { Source = source }, BaselineAlignment = BaselineAlignment.Bottom };
    }

    /// <summary>After Ctrl+Z / Ctrl+Y: what WPF remade is only a look-alike. (Into the Grid, not in the document: nothing enters the undo.)</summary>
    private void Revive()
    {
        foreach (var c in Lines.SelectMany(p => p.Inlines).OfType<InlineUIContainer>())
            if (c.Child is Border { Name: "mark" } box) { box.MouseLeftButtonDown -= OnBox; box.MouseLeftButtonDown += OnBox; }
            else if (c is { Tag: PictureTag tag, Child: Grid { Children.Count: 0 } hole }) hole.Children.Add(new NoteImages(tag.Source, this));
    }

    private const int MaxBeside = 3;
    private NoteImages? _picked;
    private int _pickedAt;

    private static NoteImages? Pictures(Paragraph? p) => p?.Inlines.OfType<InlineUIContainer>().Select(Row).FirstOrDefault(r => r != null);
    private static NoteImages? Row(InlineUIContainer c) => c.Child as NoteImages ?? (c.Child as Grid)?.Children.OfType<NoteImages>().FirstOrDefault();
    private static InlineUIContainer? Holder(NoteImages? row) => (row?.Parent is Grid g ? g.Parent : row?.Parent) as InlineUIContainer;
    private static Paragraph? LineOf(NoteImages row) => Holder(row)?.Parent as Paragraph;
    private static bool IsEmpty(Paragraph p) => Pictures(p) == null && !Marked(p) && new TextRange(p.ContentStart, p.ContentEnd).Text.Length == 0;

    private void InitPictures()
    {
        var rich = _rich!;
        Caret!.Hidden = () => Pictures(rich.CaretPosition.Paragraph) != null;
        rich.SelectionChanged += (_, _) => FollowPick();
        rich.IsKeyboardFocusWithinChanged += (_, e) => { if ((bool)e.NewValue) FollowPick(); }; // (it leaves also when the box is being taken apart, with no caret left to ask)
        rich.SizeChanged += (_, _) => RefitPictures();
        rich.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) => { if (e.VerticalChange != 0) _picked?.Stick(); }));
        rich.TextChanged += (_, e) =>
        {
            // (not on Ctrl+Z: taking apart again what it just put back, it would never get past it)
            if (e.UndoAction is UndoAction.Undo or UndoAction.Redo) Revive();
            else if (!_building) Dispatcher.BeginInvoke(SplitPicture, DispatcherPriority.Input);
        };
        CommandManager.AddPreviewCanExecuteHandler(rich, (_, e) =>
        {
            if (e.Command == ApplicationCommands.Paste ? !IsReadOnly && NotePictures.Has(OnClipboard())
                : (e.Command == ApplicationCommands.Copy || e.Command == ApplicationCommands.Cut && !IsReadOnly) && Picked() != null) { e.CanExecute = true; e.Handled = true; }
        });
        CommandManager.AddPreviewExecutedHandler(rich, (_, e) =>
        {
            if (e.Command == ApplicationCommands.Paste && !IsReadOnly && OnClipboard() is { } d && NotePictures.Has(d)) { e.Handled = true; _ = PastePicture(d); }
            else if ((e.Command == ApplicationCommands.Copy || e.Command == ApplicationCommands.Cut) && Picked() is { } p)
            {
                e.Handled = true;
                if (CopyPicture(p.Row, p.At) && e.Command == ApplicationCommands.Cut && !IsReadOnly) RemovePicture(p.Row, p.At);
            }
        });
        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            if (!TakesDrop(e.Data)) return;
            e.Handled = true;
            e.Effects = _dragged != null ? DragDropEffects.Move : DragDropEffects.Copy;
            Follow();
        };
        // (a picture of the note's own goes on being followed outside: that scrolls too)
        PreviewDragLeave += (_, _) => { if (_dragged == null) EndDrag(); };
        PreviewDrop += (_, e) =>
        {
            if (!TakesDrop(e.Data)) return;
            e.Handled = true;
            var at = DropAt(e.GetPosition(rich));
            EndDrag();
            if (_dragged is { } d) MovePicture(d.Row, d.At, at);
            else _ = AddFiles(NotePictures.Files(e.Data), at);
        };
    }

    /// <summary>A .txt: the picture pasted isn't kept, the window offers to turn it into a .md.</summary>
    private void InitPlainPictures()
    {
        CommandManager.AddPreviewCanExecuteHandler(_plain, (_, e) => { if (e.Command == ApplicationCommands.Paste && !IsReadOnly && NotePictures.Has(OnClipboard())) { e.CanExecute = true; e.Handled = true; } });
        CommandManager.AddPreviewExecutedHandler(_plain, (_, e) => { if (e.Command == ApplicationCommands.Paste && !IsReadOnly && NotePictures.Has(OnClipboard())) { e.Handled = true; PictureInPlain?.Invoke(); } });
    }

    private void RefitPictures() { foreach (var p in Lines) Pictures(p)?.Refit(); }

    internal static IDataObject? OnClipboard()
    {
#if DEBUG
        if (TestClipboard != null) return TestClipboard;
#endif
        try { return Clipboard.GetDataObject(); }
        catch (System.Runtime.InteropServices.COMException) { return null; } // (another app is using it)
    }

    // ---------------------------------------------------------------- lines

    /// <summary>The lines of the file a paragraph is: usually one; a picture that text ran into (a joined line) and the text are two.</summary>
    private static List<MdLine> ReadAll(Paragraph p)
    {
        var text = Read(p);
        if (Pictures(p) is not { } row) return new() { text };
        var pics = new MdLine { Kind = LineKind.Image, Images = row.Items.ToList() };
        if (MarkdownLite.Emit(text).Length == 0) return new() { pics };
        return p.Inlines.FirstOrDefault(i => i is not Run { Text.Length: 0 }) is InlineUIContainer { Tag: PictureTag } ? new() { pics, text } : new() { text, pics };
    }

    private void SplitPicture()
    {
        if (_rich!.CaretPosition.Paragraph is not { } p || Pictures(p) == null) return;
        var lines = ReadAll(p);
        if (lines.Count < 2) return;
        _rich.BeginChange();
        try
        {
            Paragraph words = null!;
            foreach (var l in lines)
            {
                var np = Build(l);
                _rich.Document.Blocks.InsertBefore(p, np);
                if (l.Kind != LineKind.Image) words = np;
            }
            _rich.Document.Blocks.Remove(p);
            _rich.CaretPosition = words.ContentEnd;
        }
        finally { _rich.EndChange(); }
    }

    /// <summary>The caret is on a picture and something is about to go in: a new line after it.</summary>
    private void LeavePicture()
    {
        if (_rich!.Selection.IsEmpty && _rich.CaretPosition.Paragraph is { } p && Pictures(p) != null) LineBeside(p, after: true);
    }

    private void LineBeside(Paragraph p, bool after)
    {
        var np = Build(new MdLine());
        if (after) _rich!.Document.Blocks.InsertAfter(p, np); else _rich!.Document.Blocks.InsertBefore(p, np);
        _rich.CaretPosition = np.ContentStart;
    }

    /// <summary>Backspace and Delete on a picture, or at the edge of the line next to one (which would otherwise run into it).</summary>
    private void OnPictureKey(object sender, KeyEventArgs e)
    {
        if (IsReadOnly || e.Key is not (Key.Back or Key.Delete)) return;
        if (Picked() is { } on)
        {
            e.Handled = true;
            RemovePicture(on.Row, on.At);
            return;
        }
        if (!_rich!.Selection.IsEmpty || _rich.CaretPosition.Paragraph is not { } p) return;
        bool back = e.Key == Key.Back;
        if (back && Marked(p) || new TextRange(back ? p.ContentStart : p.ContentEnd, _rich.CaretPosition).Text.Length > 0) return;
        if (Pictures((back ? p.PreviousBlock : p.NextBlock) as Paragraph) is not { } near) return;
        e.Handled = true;
        if (IsEmpty(p)) _rich.Document.Blocks.Remove(p);
        PickPicture(near, 0, bar: false);
    }

    // ---------------------------------------------------------------- picked

    /// <summary>The picture the caret is on, or the only thing selected (a right click selects it, as Shift and the arrows do).</summary>
    private (NoteImages Row, int At)? Picked()
    {
        var sel = _rich!.Selection;
        var r = sel.IsEmpty ? Pictures(_rich.CaretPosition.Paragraph) : null;
        if (!sel.IsEmpty && string.IsNullOrWhiteSpace(sel.Text))
        {
            var inside = Lines.Select(Pictures).Where(x => Holder(x) is { } c && sel.Start.CompareTo(c.ElementStart) <= 0 && sel.End.CompareTo(c.ElementEnd) >= 0).Take(2).ToList();
            if (inside.Count == 1) r = inside[0];
        }
        return r != null ? (r, _picked == r ? Math.Min(_pickedAt, r.Items.Count - 1) : 0) : null;
    }

    internal void PickPicture(NoteImages row, int i, bool bar)
    {
        if (Holder(row) is not { } c) return;
        if (_picked != row) _picked?.Show(-1, false);
        _rich!.Focus();
        (_picked, _pickedAt) = (row, i);
        _rich.CaretPosition = c.ElementEnd;
        row.Show(i, bar);
    }

    /// <summary>The caret moved onto a picture (its outline shows) or away from one.</summary>
    private void FollowPick()
    {
        var now = Picked()?.Row;
        if (now == _picked || now != null && !_rich!.IsKeyboardFocusWithin) return;
        _picked?.Show(-1, false);
        (_picked, _pickedAt) = (now, 0);
        now?.Show(0, false);
    }

    internal void RemovePicture(NoteImages row, int i)
    {
        if (IsReadOnly || LineOf(row) is not { } p) return;
        _rich!.BeginChange();
        try
        {
            if (row.Items.Count > 1)
                _rich.CaretPosition = Replace(p, Without(row, i)).ContentEnd;
            else
            {
                if (p.NextBlock == null) _rich.Document.Blocks.InsertAfter(p, Build(new MdLine()));
                _rich.CaretPosition = TextStart((Paragraph)p.NextBlock!);
                _rich.Document.Blocks.Remove(p);
            }
        }
        finally { _rich.EndChange(); }
    }

    /// <summary>The line with one picture less (the others share the room anew).</summary>
    private static MdLine Without(NoteImages row, int i) => new() { Kind = LineKind.Image, Images = row.Items.Where((_, k) => k != i).Select(x => x.Sized(null)).ToList() };

    private bool CopyPicture(NoteImages row, int i)
    {
        string? path = NotePictures.Resolve(Folder, row.Items[i].Url);
        if (path == null || !File.Exists(path)) return false;
        try
        {
            // the file itself (Explorer, a chat, another note) and the picture (Paint, Word)
            var d = new DataObject();
            d.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
            d.SetImage(BitmapFrame.Create(new MemoryStream(File.ReadAllBytes(path)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
#if DEBUG
            if (TestClipboard != null) { TestClipboard = d; return true; }
#endif
            Clipboard.SetDataObject(d, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Runtime.InteropServices.COMException) { App.Log(ex); return false; }
    }

    // ---------------------------------------------------------------- new ones

    /// <summary>Where pictures go: beside the one at <c>Beside</c> in that line, or on lines of their own before/after it.</summary>
    internal readonly record struct Spot(Paragraph Line, int Beside, bool After);

    /// <summary>Beside the picture that's picked, else under the caret's line.</summary>
    private Spot Here() => Picked() is { } on ? new(LineOf(on.Row)!, on.At, true) : new(_rich!.CaretPosition.Paragraph ?? LastLine(), -1, true);

    private Paragraph LastLine()
    {
        if (Lines.LastOrDefault() is { } p) return p;
        _rich!.Document.Blocks.Add(p = Build(new MdLine()));
        return p;
    }

    /// <summary>What was pasted: picture files, or a copied picture.</summary>
    internal async Task PastePicture(IDataObject d)
    {
        if (NotePictures.Files(d) is { Count: > 0 } files) { await AddFiles(files); return; }
        Func<byte[]>? png;
        try { png = NotePictures.Copied(d); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or OutOfMemoryException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            App.Log(ex);
            PictureFailed?.Invoke();
            return;
        }
        if (png != null) await Add(() => new() { NotePictures.Save(Folder, png()) }, null);
    }

    /// <summary>The clipboard's picture, after a .txt became a .md for it.</summary>
    internal void PastePicture() { if (OnClipboard() is { } d && NotePictures.Has(d)) _ = PastePicture(d); }

    internal Task AddFiles(IReadOnlyList<string> files, Spot? at = null) => Add(() => files.Select(f => NotePictures.Import(Folder, f)).ToList(), at);

    private async Task Add(Func<List<string>> copy, Spot? at)
    {
        if (_rich == null || IsReadOnly) return;
        List<string> urls;
        try { urls = await Task.Run(copy); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            App.Log(ex);
            PictureFailed?.Invoke();
            return;
        }
        if (!IsLoaded) await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background); // (a note just opened)
        if (urls.Count == 0 || !IsLoaded) return; // (the note was closed meanwhile)
        if (at is { Line.Parent: not null } s) Put(urls.ConvertAll(u => new MdImage("", u)), s);
        else Put(urls.ConvertAll(u => new MdImage("", u)), Here(), writeOn: true);
    }

    private void Put(List<MdImage> pics, Spot at, (NoteImages Row, int At)? from = null, bool writeOn = false)
    {
        var rich = _rich!;
        Paragraph? shown = null;
        rich.BeginChange();
        try
        {
            var line = at.Line;
            var source = from is { } f ? LineOf(f.Row) : null;
            if (at.Beside >= 0 && Pictures(line) is { } row)
            {
                var all = row.Items.ToList();
                int i = at.Beside + (at.After ? 1 : 0);
                if (source == line)
                {
                    if (from!.Value.At < i) i--;
                    all.RemoveAt(from.Value.At);
                }
                if (all.Count + pics.Count <= MaxBeside)
                {
                    all.InsertRange(i, pics);
                    shown = Replace(line, new MdLine { Kind = LineKind.Image, Images = all.ConvertAll(x => x.Sized(null)) });
                    if (source == line) source = null;
                }
            }
            if (shown == null)
            {
                // an empty line under the caret becomes the picture
                bool fill = from == null && at.Beside < 0 && IsEmpty(line);
                var mark = Build(new MdLine()); // (they go before this one, in order)
                if (at.After) rich.Document.Blocks.InsertAfter(line, mark); else rich.Document.Blocks.InsertBefore(line, mark);
                foreach (var pic in pics) rich.Document.Blocks.InsertBefore(mark, shown = Build(new MdLine { Kind = LineKind.Image, Images = { pic } }));
                rich.Document.Blocks.Remove(mark);
                if (fill) rich.Document.Blocks.Remove(line);
            }
            if (source != null && from is { } moved)
            {
                if (moved.Row.Items.Count == 1) rich.Document.Blocks.Remove(source);
                else Replace(source, Without(moved.Row, moved.At));
            }
            // pasted: an empty line after it to go on writing (or to paste the next one in); dropped: picked, where it fell
            var next = shown!.NextBlock as Paragraph;
            if (next == null || writeOn && at.Beside < 0 && !IsEmpty(next)) rich.Document.Blocks.InsertAfter(shown, next = Build(new MdLine()));
            rich.CaretPosition = writeOn ? TextStart(next) : shown.ContentEnd;
        }
        finally { rich.EndChange(); }
        Pictures(shown)?.Enter();
        Dispatcher.BeginInvoke(() => Pictures(shown)?.BringIntoView(), DispatcherPriority.Loaded);
    }

    // ---------------------------------------------------------------- dragging

    private (NoteImages Row, int At)? _dragged;
    private Rectangle? _dropMark;
    private (Border Pic, TranslateTransform At, Vector Hold)? _ghost;
    private bool _following;
    private TimeSpan _frameAt;
    private double _scrollTo;

    /// <summary>While something is dragged over the note: the mouse is looked at on every frame of the screen (a timer of its own rolls in jumps).</summary>
    private void Follow()
    {
        if (_following) return;
        _following = true;
        _frameAt = TimeSpan.Zero;
        CompositionTarget.Rendering += OnDragFrame;
    }

    private void OnDragFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _frameAt) return; // (the same frame can come twice)
        double seconds = _frameAt == TimeSpan.Zero ? 0 : Math.Min(0.05, (now - _frameAt).TotalSeconds);
        _frameAt = now;
        if (MouseAt() is { } at) Track(at, seconds);
    }

    /// <summary>Takes the picture along with the mouse, held at <paramref name="hold"/> (0–1 across and down it).</summary>
    internal void DragPicture(NoteImages row, int i, Point hold)
    {
        if (IsReadOnly || SmallPictures) return;
        Lift(row, i, hold);
        Follow();
        try { DragDrop.DoDragDrop(row, new DataObject("NotchyNotePicture", "1"), DragDropEffects.Move); }
        finally { PutDown(); }
    }

    /// <summary>It shrinks into a little copy under the mouse; a faint one stays in its place.</summary>
    private void Lift(NoteImages row, int i, Point hold)
    {
        _dragged = (row, i);
        row.Faint(i, true);
        if (row.ShownAt(i) is not { } shown) return;
        double k = Math.Min(130 / shown.Width, 96 / shown.Height), w = shown.Width * k, h = shown.Height * k;
        var held = new Vector(w * Math.Clamp(hold.X, 0, 1), h * Math.Clamp(hold.Y, 0, 1));
        var scale = new ScaleTransform(1, 1, held.X, held.Y);
        var place = new TranslateTransform();
        var pic = new Border
        {
            Width = w, Height = h, CornerRadius = new CornerRadius(8), Background = new ImageBrush(shown) { Stretch = Stretch.UniformToFill }, Opacity = 0.88, IsHitTestVisible = false, RenderTransform = new TransformGroup { Children = { scale, place } },
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 5, Direction = 270, Opacity = 0.5 }, Visibility = Visibility.Hidden,
        };
        var small = new System.Windows.Media.Animation.DoubleAnimation(row.BoxOf(i).Width / w, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, small);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, small);
        _layer.ClipToBounds = false; // (it may go over the bars)
        Panel.SetZIndex(pic, 10);
        _layer.Children.Add(pic);
        _ghost = (pic, place, held);
    }

    /// <summary>The mouse in the text box (Windows sends no mouse events while something is dragged).</summary>
    private Point? MouseAt()
    {
#if DEBUG
        if (TestMouse != null) return TestMouse;
#endif
        return PresentationSource.FromVisual(_rich!) != null && Native.GetCursorPos(out var c) ? _rich!.PointFromScreen(new Point(c.X, c.Y)) : null;
    }

    private void PutDown()
    {
        if (_dragged is { } d) d.Row.Faint(d.At, false);
        _dragged = null;
        EndDrag();
    }

    private void EndDrag()
    {
        _following = false;
        CompositionTarget.Rendering -= OnDragFrame;
        MarkDrop(null);
        if (_ghost is { } g) _layer.Children.Remove(g.Pic);
        _ghost = null;
        _layer.ClipToBounds = true;
    }

    /// <summary>The mouse, dragging, is at <paramref name="p"/> (in the text box): the copy follows, the line shows where it would go, near the top or bottom the note scrolls.</summary>
    private void Track(Point p, double seconds)
    {
        const double Edge = 64, Past = 160, Speed = 1000; // (px, px, px a second)
        double w = _rich!.ActualWidth, h = _rich.ActualHeight;
        if (_ghost is { } g)
        {
            g.Pic.Visibility = Visibility.Visible;
            (g.At.X, g.At.Y) = (p.X - g.Hold.X, p.Y - g.Hold.Y);
        }
        double into = p.Y < Edge ? p.Y - Edge : p.Y > h - Edge ? p.Y - (h - Edge) : 0;
        if (into != 0 && p.X >= 0 && p.X <= w && p.Y > -Past && p.Y < h + Past)
        {
            // (its own count: the box gives back where it was before the last move until it's laid out; someone else scrolled: from there)
            if (Math.Abs(_scrollTo - _rich.VerticalOffset) > 60) _scrollTo = _rich.VerticalOffset;
            _scrollTo = Math.Clamp(_scrollTo + Math.Clamp(into / Edge, -1, 1) * Speed * seconds, 0, Math.Max(0, _rich.ExtentHeight - _rich.ViewportHeight)); // (faster the closer to the edge)
            _rich.ScrollToVerticalOffset(_scrollTo);
        }
        else _scrollTo = _rich.VerticalOffset;
        bool inside = p.X >= 0 && p.X <= w && p.Y >= 0 && p.Y <= h;
        Spot? at = inside ? DropAt(p) : null;
        MarkDrop(at is { } s && _dragged is { } d && Stays(d.Row, d.At, s) ? null : at);
    }

    /// <summary>Dropped where it already is.</summary>
    private static bool Stays(NoteImages row, int i, Spot to) => to.Line == LineOf(row)
        && (to.Beside < 0 ? row.Items.Count == 1 : to.Beside + (to.After ? 1 : 0) is var at && (at == i || at == i + 1));

    internal bool TakesDrop(IDataObject d) => _rich != null && !IsReadOnly && !SmallPictures && (_dragged != null || NotePictures.Files(d).Count > 0);

    internal void MovePicture(NoteImages row, int i, Spot to)
    {
        if (LineOf(row) == null || to.Line.Parent == null || Stays(row, i, to)) return;
        Put(new() { row.Items[i].Sized(null) }, to, (row, i));
    }

    /// <summary>
    /// The place under the mouse: anywhere level with a picture is beside it (also the empty room next to it), but for a
    /// band at its top and bottom: above/below, as with a line of text.
    /// </summary>
    internal Spot DropAt(Point p)
    {
        foreach (var l in Lines)
        {
            if (Pictures(l) is not { } row) continue;
            var r = BoxOf(l);
            if (p.Y < r.Top || p.Y > r.Bottom) continue;
            double band = Math.Min(28, r.Height * 0.18);
            if (p.Y < r.Top + band || p.Y > r.Bottom - band || row.Items.Count >= MaxBeside && _dragged?.Row != row) return new(l, -1, p.Y > r.Top + r.Height / 2);
            var (i, after) = row.Beside(_rich!.TranslatePoint(p, row).X);
            return new(l, i, after);
        }
        var line = _rich!.GetPositionFromPoint(p, true)?.Paragraph ?? LastLine();
        var box = BoxOf(line);
        return new(line, -1, p.Y > box.Top + box.Height / 2);
    }

    /// <summary>Where a picture's top is, from the top of what's in sight of the note.</summary>
    internal double? TopOf(FrameworkElement pic) => pic.IsDescendantOf(_rich!) ? pic.TranslatePoint(new Point(), _rich).Y : null;

    private Rect BoxOf(Paragraph p)
    {
        if (Pictures(p) is { } row) return row.TransformToVisual(_rich!).TransformBounds(new Rect(row.RenderSize));
        Rect a = p.ContentStart.GetCharacterRect(LogicalDirection.Forward), b = p.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
        return new Rect(0, a.Top, PictureRoom, Math.Max(1, b.Bottom - a.Top));
    }

    /// <summary>The pink line where it would go: standing beside a picture, lying between lines.</summary>
    private void MarkDrop(Spot? at)
    {
        if (at is not { } s)
        {
            if (_dropMark != null) _layer.Children.Remove(_dropMark);
            _dropMark = null;
            return;
        }
        if (_dropMark == null)
            _layer.Children.Add(_dropMark = new Rectangle
            {
                RadiusX = 1.5, RadiusY = 1.5, Fill = new SolidColorBrush(NotesMenu.Accent), IsHitTestVisible = false,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 10, Color = NotesMenu.Accent },
            });
        Rect box;
        if (s.Beside >= 0 && Pictures(s.Line) is { } row)
        {
            var r = row.TransformToVisual(_rich!).TransformBounds(row.BoxOf(s.Beside));
            box = new Rect(s.After ? r.Right + 3 : Math.Max(0, r.Left - 6), r.Top, 3, r.Height);
        }
        else
        {
            var r = BoxOf(s.Line);
            box = new Rect(3, s.After ? r.Bottom : r.Top - 2, PictureRoom - 6, 3);
        }
        // (only what's in sight of the note: while dragging the layer may draw over the bars)
        box = new Rect(box.X, Math.Clamp(box.Y, 0, Math.Max(0, _rich!.ActualHeight - 3)), box.Width, Math.Clamp(Math.Min(box.Bottom, _rich.ActualHeight) - Math.Max(0, box.Y), 3, box.Height));
        (_dropMark.Width, _dropMark.Height) = (box.Width, box.Height);
        Canvas.SetLeft(_dropMark, box.X);
        Canvas.SetTop(_dropMark, box.Y);
    }

#if DEBUG
    /// <summary>Tests: what Paste finds (the person's clipboard isn't touched).</summary>
    internal static IDataObject? TestClipboard;
    internal NoteImages? TestPictures(int line) => Pictures(Lines.ElementAt(line));
    /// <summary>The handler alone, no real key.</summary>
    internal bool TestPictureKey(Key key)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, key) { RoutedEvent = PreviewKeyDownEvent };
        OnPictureKey(this, e);
        return e.Handled;
    }
    internal void TestMark(Spot? at) => MarkDrop(at);
    internal void TestLift(NoteImages row, int i) => Lift(row, i, new Point(0.5, 0.5));
    internal void TestTrack(Point p) { Track(p, 0.015); }
    internal Point? TestMouse;
    internal void TestDrag(NoteImages row, int i) { Lift(row, i, new Point(0.5, 0.5)); Follow(); }
    internal void TestPutDown() => PutDown();
    internal bool TestGhost => _ghost != null;
#endif
}
