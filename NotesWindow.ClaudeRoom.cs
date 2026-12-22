using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Notchy;

/// <summary>
/// Where Claude's card is: in the note, in a space opened right below what it was asked about (NoteEditor.Room), so the
/// two can be compared. The held text has a soft orange behind it, and pointing at a button shows what it would do.
/// </summary>
public sealed partial class NotesWindow
{
    private const double RoomGap = 9;
    private const int RoomMs = 300;

    /// <summary>Over the text, cut at its edges: the card and the marks scroll with the note.</summary>
    private readonly Grid _cardRoom = new() { ClipToBounds = true, Margin = new Thickness(-20, 0, 0, 0) };
    private readonly TranslateTransform _cardAt = new();
    private readonly Path _srcMark = new() { Fill = Frozen(Color.FromArgb(0x24, ClaudeOrange.R, ClaudeOrange.G, ClaudeOrange.B)), IsHitTestVisible = false, Opacity = 0 };
    private readonly Path _srcVeil = new() { Fill = Frozen(Color.FromArgb(0x66, 0x12, 0x0C, 0x18)), IsHitTestVisible = false, Opacity = 0 };
    private readonly Path _srcStrike = new() { Stroke = Frozen(Color.FromRgb(0xF0, 0xA1, 0x84)), StrokeThickness = 1.2, IsHitTestVisible = false, Opacity = 0 };
    private readonly Rectangle _spot = new() { Height = 2, RadiusX = 1, RadiusY = 1, Fill = Orange, Width = 0, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(20, 0, 0, 0), IsHitTestVisible = false };
    private readonly TranslateTransform _spotAt = new();
    private NoteEditor? _cardIn;
    private double _roomOpen, _roomFrom;
    private bool _roomWanted, _roomTicking, _follow, _placing, _going;
    private readonly Stopwatch _roomClock = new();
    private TimeSpan _roomLast;

    private FrameworkElement CardRoom()
    {
        _spot.RenderTransform = _spotAt; // (its width grows, not a scale: a scale animated in a group with this stayed drawn at its start)
        foreach (var e in new UIElement[] { _srcMark, _srcVeil, _srcStrike, _spot }) _cardRoom.Children.Add(e);
        _cardRoom.SizeChanged += (_, _) => { if (_cardIn != null) { FitCard(); RoomSoon(); } };
        return _cardRoom;
    }

    /// <summary>A long answer scrolls inside the card, which leaves some of the text it's about in sight.</summary>
    private void FitCard()
    {
        double most = Math.Clamp(_cardRoom.ActualHeight - 155, 80, 260);
        if (_cardScroll!.MaxHeight == most) return;
        _cardScroll.MaxHeight = most;
        if (ClaudeOpen) GrowCard();
    }

    /// <summary>The space opens below what Claude works on now, in the note that's open.</summary>
    private void OpenRoom()
    {
        var ed = _editor!;
        if (_cardIn != ed) LeaveRoom();
        if (_cardIn == null)
        {
            _cardIn = ed;
            ed.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(RoomScrolled));
            ed.PreviewMouseWheel += RoomTouched;
            ed.PreviewMouseDown += RoomTouched;
            ed.PreviewKeyDown += RoomTouched;
            ed.Changed += RoomSoon;
            PlaceFind();
        }
        FitCard();
        _follow = true;
        if (!_roomWanted) { _roomWanted = true; _roomFrom = _roomOpen; _roomClock.Restart(); }
        _srcMark.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
        RoomSoon();
    }

    /// <summary>The space closes, the lines below glide back up.</summary>
    private void CloseRoom()
    {
        if (_cardIn == null) return;
        if (_cardIn != _editor) { LeaveRoom(); return; }
        Hint(null);
        _follow = false;
        if (_roomWanted) { _roomWanted = false; _roomFrom = _roomOpen; _roomClock.Restart(); }
        _srcMark.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)));
        RoomSoon();
    }

    /// <summary>Gone at once: the answer went in, or another note is open.</summary>
    private void LeaveRoom()
    {
        if (_cardIn is not { } ed) return;
        _cardIn = null;
        PlaceFind();
        ed.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(RoomScrolled));
        ed.PreviewMouseWheel -= RoomTouched;
        ed.PreviewMouseDown -= RoomTouched;
        ed.PreviewKeyDown -= RoomTouched;
        ed.Changed -= RoomSoon;
        ed.DropSource();
        _roomWanted = _follow = false;
        _roomOpen = 0;
        Hint(null);
        _srcMark.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
    }

    private void RoomTouched(object sender, RoutedEventArgs e) => _follow = false; // (you're looking elsewhere: it doesn't pull you back)
    private void RoomScrolled(object sender, ScrollChangedEventArgs e) { if (!_placing) PlaceCard(); }

    private void RoomSoon()
    {
        if (_roomTicking) return;
        _roomTicking = true;
        _roomLast = TimeSpan.Zero;
        CompositionTarget.Rendering += RoomFrame;
    }

    private void RoomFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _roomLast) return;
        if (_roomLast == TimeSpan.Zero) { _roomFrom = _roomOpen; _roomClock.Restart(); } // (with the card's own animations, which start on this frame)
        double dt = _roomLast == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - _roomLast).TotalSeconds, 0, 0.1);
        _roomLast = now;
        if (_cardIn is not { } ed || _card is not { } card) { StopRoom(); return; }
        double t = Math.Min(1, _roomClock.ElapsedMilliseconds / (double)RoomMs), to = _roomWanted ? 1 : 0;
        _roomOpen = _roomFrom + (to - _roomFrom) * (1 - Math.Pow(1 - t, 3));
        if (t >= 1 && !_roomWanted) { LeaveRoom(); StopRoom(); return; }
        double before = ed.Room, room = _roomOpen * (card.ActualHeight + 2 * RoomGap) / _zoom;
        _placing = true;
        try
        {
            ed.Room = room;
            ed.UpdateLayout();
        }
        finally { _placing = false; }
        PlaceCard();
        // the card stays in sight as it grows (never past its own top)
        double pull = 0;
        if (_follow)
        {
            double top = _cardAt.Y, over = top + card.ActualHeight + RoomGap - _cardRoom.ActualHeight, hidden = top - RoomGap;
            pull = over > 0 ? Math.Min(over, Math.Max(0, hidden)) : hidden < 0 ? hidden : 0;
            if (Math.Abs(pull) > 0.5)
            {
                double view = _cardRoom.ActualHeight, far = Math.Abs(pull) - view;
                double step = far > 0 ? pull - Math.Sign(pull) * view * 0.5 : pull * (1 - Math.Exp(-dt / 0.07)); // (a long way: only its end is seen)
                double was = ed.ScrollTop;
                ed.ScrollTop = was + step / _zoom;
                ed.UpdateLayout();
                PlaceCard();
                if (Math.Abs(ed.ScrollTop - was) < 0.01) pull = 0; // (nowhere left to go)
            }
        }
        if (t >= 1 && Math.Abs(pull) <= 0.5 && Math.Abs(room - before) < 0.1) StopRoom();
    }

    private void StopRoom()
    {
        _roomTicking = false;
        CompositionTarget.Rendering -= RoomFrame;
    }

    /// <summary>The card and the marks where the text is now.</summary>
    private void PlaceCard()
    {
        if (_cardIn is not { IsVisible: true } ed || _card == null) return;
        double y = ed.TranslatePoint(new Point(0, ed.RoomTop), _cardRoom).Y + (ed.Rich != null ? RoomGap : 0);
        if (ed.Rich == null) y = 1;
        bool moved = Math.Abs(y - _cardAt.Y) > 0.1;
        _cardAt.Y = y;
        _spotAt.Y = Math.Round(y - RoomGap / 2 - 1);
        Matrix to = ((MatrixTransform?)(ed.TransformToVisual(_cardRoom) as MatrixTransform))?.Matrix ?? Matrix.Identity;
        var mark = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var r in ed.SourceBoxes()) mark.Children.Add(new RectangleGeometry(Rect.Transform(Rect.Inflate(r, 3, 0), to), 7, 7));
        _srcMark.Data = _srcVeil.Data = mark;
        if (_going) Strike(ed, to);
        if (moved && _keyOn is { } on && _card.IsAncestorOf(on)) _ring.Go(() => KeySpot(on), KeyInk(on));
    }

    private void Strike(NoteEditor ed, Matrix to)
    {
        var lines = new GeometryGroup();
        foreach (var r in ed.SourceLines()) lines.Children.Add(new LineGeometry(to.Transform(new Point(r.Left, r.Top + r.Height * 0.54)), to.Transform(new Point(r.Right, r.Top + r.Height * 0.54))));
        _srcStrike.Data = lines;
    }

    /// <summary>A button pointed at (or with the keyboard on it): what it replaces is struck out, or a line shows where the answer goes.</summary>
    private void Hint(bool? replace)
    {
        _going = replace == true;
        if (_going && _cardIn is { } ed && ed.TransformToVisual(_cardRoom) is MatrixTransform m) Strike(ed, m.Matrix);
        var fade = new DoubleAnimation(_going ? 1 : 0, TimeSpan.FromMilliseconds(130));
        _srcStrike.BeginAnimation(OpacityProperty, fade);
        _srcVeil.BeginAnimation(OpacityProperty, fade);
        _spot.BeginAnimation(WidthProperty, new DoubleAnimation(replace == false ? Math.Max(0, _cardRoom.ActualWidth - 34) : 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>What Claude's text takes the place of fades where it stood, going a little to the left.</summary>
    private void SourceLeaves(NoteEditor ed)
    {
        var all = ed.SourceBoxes().Aggregate(Rect.Empty, Rect.Union);
        all.Intersect(new Rect(new Point(), ed.RenderSize));
        if (all.IsEmpty || all.Width < 1 || all.Height < 1) return;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX * _zoom;
        var draw = new DrawingVisual();
        using (var dc = draw.RenderOpen())
            dc.DrawRectangle(new VisualBrush(ed) { Viewbox = all, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(all.Size));
        var picture = new RenderTargetBitmap((int)Math.Ceiling(all.Width * dpi), (int)Math.Ceiling(all.Height * dpi), 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
        picture.Render(draw);
        var at = ed.TranslatePoint(all.TopLeft, _cardRoom);
        var move = new TranslateTransform(at.X, at.Y);
        var ghost = new Image
        {
            Source = picture, Width = all.Width * _zoom, Height = all.Height * _zoom, Stretch = Stretch.Fill, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, RenderTransform = move,
        };
        _cardRoom.Children.Add(ghost);
        var span = TimeSpan.FromMilliseconds(190);
        var fade = new DoubleAnimation(0.6, 0, span);
        fade.Completed += (_, _) => _cardRoom.Children.Remove(ghost);
        ghost.BeginAnimation(OpacityProperty, fade);
        move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(at.X - 14, span) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

#if DEBUG
    internal double TestRoom => _cardIn?.Room ?? 0;
    internal Rect TestCardBox => new(_card!.TranslatePoint(new Point(), _cardRoom), _card.RenderSize);
    internal double TestRoomHeight => _cardRoom.ActualHeight;
    internal bool TestRoomResting => !_roomTicking;
    internal bool TestGhosts => _cardRoom.Children.OfType<Image>().Any();
    internal string TestSpot => $"largura {_spot.ActualWidth:0}, y {_spotAt.Y:0}, cartão {_cardAt.Y:0}";
    internal Point TestSpotPoint => _cardRoom.TranslatePoint(new Point(200, _spotAt.Y + 1), _root);
    internal void TestHint(bool? replace) => Hint(replace);
#endif
}
