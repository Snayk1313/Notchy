using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Notchy;

/// <summary>
/// A messaging app's conversation in Notificações: one card for all of its messages. Closed, the last one and "+7"; open,
/// the last five as bubbles in the chat's order (the newest at the bottom), "Ver mais" and "Abrir no WhatsApp". As on any
/// notification, a click on a message opens it in its app and the "▾" is what shows more. The other
/// apps' repeated notifications stay a stack of cards (<see cref="NoticeStack"/>).
/// </summary>
public partial class MainWindow
{
    private const int ChatBubbles = 5, ChatMoreBubbles = 15; // (the rest with "Ver mais", so many at a time: 55 at once froze the click)
    private const double ChatTitleDown = 7; // (open, the name takes the middle of its line: half the last message's height)

    private static readonly HashSet<string> ChatApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "WhatsApp", "Telegram", "Unigram", "Discord", "Signal", "Messenger", "Instagram", "Slack", "Teams", "Skype", "Viber", "WeChat",
        "Threema", "Element", "Beeper", "Chat", "Messages", "Mensagens",
    };

    /// <summary>Whether an app sends people's messages ("WhatsApp Beta", "Microsoft Teams": a word of its name says so).</summary>
    private static bool IsChatApp(string app) => app.Split(' ').Any(ChatApps.Contains);

    /// <summary>One card for a conversation of two messages or more (<paramref name="all"/>: the newest first).</summary>
    private Border NoticeChatCard(List<Notice> all)
    {
        string key = all[0].App + "\n" + all[0].Title;
        bool IsOpen() => _noticeOpenStacks.Contains(key);
        int showing = ChatBubbles; // (more with "Ver mais")
        IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        // ---- the line that's always there: who, the last message, how many more, when
        var avatar = new Border { Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Center };
        var title = NoticeText(all[0].Title, 12);
        (title.FontWeight, title.Foreground, title.TextTrimming) = (FontWeights.SemiBold, Brushes.White, TextTrimming.CharacterEllipsis);
        var titleMove = new TranslateTransform();
        title.RenderTransform = titleMove;
        var last = NoticeText("", 11);
        (last.Foreground, last.TextTrimming) = (White(0x99), TextTrimming.CharacterEllipsis);
        var texts = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Children = { title, last } };
        var count = new TextBlock { FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
        var hop = new ScaleTransform(1, 1);
        var more = new Border { CornerRadius = new CornerRadius(8), Background = White(0x22), Padding = new Thickness(6, 0, 6, 1), Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = hop, Child = count };
        var when = new TextBlock { FontSize = 10, Foreground = White(0x80), VerticalAlignment = VerticalAlignment.Center };
        var chevron = ChatChevron(18, out var turn);
        chevron.Margin = new Thickness(6, 0, 0, 0);
        // the whole end of the line opens and closes the conversation, not only the small "▾"
        var right = new Border { Background = Brushes.Transparent, Padding = new Thickness(10, 0, 0, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { more, when, chevron } } };
        right.MouseEnter += (_, _) => chevron.Background = White(0x30);
        right.MouseLeave += (_, _) => chevron.Background = White(0x12);
        var line = new DockPanel { Children = { avatar, right, texts } };
        DockPanel.SetDock(avatar, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        var front = new Border { Child = line, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(13), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        SoftHover(front);

        // ---- what opens under it (the bubbles are made the first time it does)
        var bubbles = new StackPanel { Margin = new Thickness(48, 0, 8, 4), VerticalAlignment = VerticalAlignment.Bottom };
        var older = new Border { Child = bubbles }; // ("Ver mais" and "Ver menos" unfold and fold it from above)
        var made = new Dictionary<Notice, Border>();
        Action showMore = () => { }; // (ShowMore, once the card exists)
        var morePill = ListPill("", "", false, () => showMore());
        var moreText = (TextBlock)((StackPanel)morePill.Child).Children[1];
        moreText.Margin = new Thickness(1, 0, 0, 0); // (no icon before it)
        morePill.Margin = new Thickness(0, 0, 6, 0);
        var openPill = ListPill(Glyph(0xE8A7), Loc.F("notif.openin", all[0].App), false, () => OpenNoticeApp(all[0]));
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(48, 2, 8, 9), Children = { morePill, openPill } };
        var inner = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, Opacity = 0, Children = { older, foot } };
        var fold = new Border { Child = inner, Height = 0, ClipToBounds = true };

        var rest = White(0x10);
        var card = new Border { Child = new StackPanel { Children = { front, fold } }, CornerRadius = new CornerRadius(13), Background = rest, Margin = new Thickness(0, 1, 0, 3) };

        void Labels()
        {
            front.ToolTip = IsOpen() ? null : Loc.F("notif.open", all[0].App);
            right.ToolTip = Loc.T(IsOpen() ? "notif.less" : "notif.more");
            count.Text = IsOpen() ? all.Count.ToString() : "+" + (all.Count - 1);
            morePill.Visibility = all.Count > ChatBubbles ? Visibility.Visible : Visibility.Collapsed;
            moreText.Text = all.Count <= showing ? Loc.T("notif.chat.less") : Loc.F("notif.chat.more", all.Count - showing);
        }

        void Front()
        {
            var n = all[0];
            avatar.CornerRadius = new CornerRadius(n.IsPhoto ? 15 : 8);
            avatar.Background = n.Avatar != null ? new ImageBrush(n.Avatar) { Stretch = Stretch.UniformToFill } : White(0x14);
            SetEmojiText(last, n.Body);
            (when.Text, when.Tag) = (NoticeWhen(n.Time), new NoticeWhenStamp(n.Time));
            Labels();
        }

        int olderTurn = 0;
        // the bubbles as the messages are now: only the new ones are made
        void Bubbles()
        {
            olderTurn++; // (still folding or unfolding: at its size already)
            older.BeginAnimation(HeightProperty, null);
            older.Height = double.NaN;
            var want = all.Take(showing).Reverse().ToList();
            foreach (var gone in made.Keys.Except(want).ToList()) made.Remove(gone);
            double room = (card.ActualWidth > 0 ? card.ActualWidth : 440) - bubbles.Margin.Left - bubbles.Margin.Right;
            foreach (var n in want) if (!made.ContainsKey(n)) made[n] = ChatBubble(n, room);
            SetChildren(bubbles, want.Select(n => made[n]));
            for (int i = 0; i < want.Count; i++) // (the side they come from: round only at the two ends)
                made[want[i]].CornerRadius = new CornerRadius(i == 0 ? 12 : 5, 12, 12, i == want.Count - 1 ? 12 : 5);
        }

        void Shut() // (closed and out of sight: as it opens the first time)
        {
            inner.Visibility = Visibility.Collapsed;
            showing = ChatBubbles;
            foreach (var n in made.Keys.Where(_noticeOpenRows.Remove).ToList()) made.Remove(n); // (one with all of its text: made again, on one line)
        }

        void Open(bool open, bool animate = true)
        {
            if (open) _noticeOpenStacks.Add(key);
            else _noticeOpenStacks.Remove(key);
            if (open)
            {
                Bubbles();
                inner.Visibility = Visibility.Visible;
            }
            Labels();
            var time = TimeSpan.FromMilliseconds(Dur(animate ? 360 : 0));
            void To(IAnimatable target, DependencyProperty prop, double value) => target.BeginAnimation(prop, new DoubleAnimation(value, time) { EasingFunction = ease });
            To(turn, RotateTransform.AngleProperty, open ? 180 : 0);
            To(titleMove, TranslateTransform.YProperty, open ? ChatTitleDown : 0);
            To(last, OpacityProperty, open ? 0 : 1);
            To(inner, OpacityProperty, open ? 1 : 0);
            double from = fold.ActualHeight;
            fold.BeginAnimation(HeightProperty, null);
            fold.Height = open ? double.NaN : 0;
            if (!animate)
            {
                if (!open) Shut();
                return;
            }
            // the island and the list know the final height first; then all of it moves together
            inner.Measure(new Size(card.ActualWidth > 0 ? card.ActualWidth : 440, double.PositiveInfinity));
            double to = open ? inner.DesiredSize.Height : 0;
            FitSubPage();
            if (open) ScrollAlong(fold, from, to, card); // (down to the newest message)
            var grow = new DoubleAnimation(from, to, time) { EasingFunction = ease };
            grow.Completed += (_, _) =>
            {
                if (IsOpen() != open) return;
                if (open) fold.BeginAnimation(HeightProperty, null);
                else Shut();
            };
            fold.BeginAnimation(HeightProperty, grow);
        }

        // the older ones unfold above, or fold away: what was being read, and the button under the mouse, stay where they are
        void ShowMore()
        {
            bool less = showing >= all.Count;
            double from = older.ActualHeight;
            var had = made.Keys.ToHashSet();
            showing = less ? ChatBubbles : showing + ChatMoreBubbles;
            var time = TimeSpan.FromMilliseconds(Dur(340));
            void Fade(Border b, double to) => b.BeginAnimation(OpacityProperty, new DoubleAnimation(to, less ? time * 0.6 : time) { EasingFunction = ease });
            double to = bubbles.Margin.Bottom;
            if (less)
            {
                // (they stay until it has folded over them)
                olderTurn++;
                older.BeginAnimation(HeightProperty, null);
                var stay = all.Take(showing).ToHashSet();
                foreach (var (n, b) in made)
                    if (stay.Contains(n)) to += b.DesiredSize.Height;
                    else Fade(b, 0);
            }
            else
            {
                Bubbles();
                foreach (var (n, b) in made)
                {
                    if (!had.Contains(n)) b.Opacity = 0;
                    if (b.Opacity < 1) Fade(b, 1);
                }
                bubbles.Measure(new Size(older.ActualWidth, double.PositiveInfinity));
                to = bubbles.DesiredSize.Height;
            }
            Labels();
            older.Height = to;
            MeasureAgain(older);
            FitSubPage(); // (the island knows the final height first)
            int turnNow = olderTurn;
            var sv = FindScroller(_subPage);
            double start = sv?.VerticalOffset ?? 0, end = Math.Max(0, start + to - from);
            void Along(object? sender, SizeChangedEventArgs e) => sv?.ScrollToVerticalOffset(start + (end - start) * Math.Clamp((e.NewSize.Height - from) / (to - from), 0, 1));
            if (Math.Abs(to - from) >= 1) older.SizeChanged += Along;
            var grow = new DoubleAnimation(from, to, time) { EasingFunction = ease };
            grow.Completed += (_, _) =>
            {
                older.SizeChanged -= Along;
                if (turnNow != olderTurn) return;
                Bubbles();
                sv?.ScrollToVerticalOffset(end);
            };
            older.BeginAnimation(HeightProperty, grow);
        }

        bool Update(List<Notice> now)
        {
            if (now.Count < 2) return false;
            bool arrived = now[0].Time > all[0].Time;
            if (showing > ChatBubbles) showing += Math.Max(0, now.Count - all.Count); // (the oldest one being read doesn't leave)
            all = now;
            Front();
            if (IsOpen())
            {
                fold.BeginAnimation(HeightProperty, null); // (still opening: at its size already)
                fold.Height = double.NaN;
                Bubbles();
                if (arrived && made[now[0]] is { } fresh && card.IsVisible) PopBubble(fresh);
            }
            if (arrived && card.IsVisible)
                foreach (var side in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
                    hop.BeginAnimation(side, new DoubleAnimation(1.35, 1, TimeSpan.FromMilliseconds(Dur(400))) { EasingFunction = new BackEase { Amplitude = 0.6, EasingMode = EasingMode.EaseOut } });
            return true;
        }

        showMore = ShowMore;
        Front();
        if (IsOpen()) Open(true, animate: false);
        _noticeStackClosers.AddOrUpdate(card, new NoticeStackCloser(key, () => Open(false, animate: false), Update, bubbles));
        if (all.Any(_noticeRestoring.Contains)) PlayRestored(card, card, all[0].Accent, rest); // (back with "Desfazer")
        right.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            Open(!IsOpen());
        };
        // closed, the message it shows opens in the app; open, that line has only the name: it closes
        front.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            if (IsOpen()) Open(false);
            else OpenNoticeApp(all[0]);
        };
        // the long bubble the drag began on, if any (the card's own press comes first, on its way in)
        NoticeFollow? held = null;
        card.PreviewMouseLeftButtonDown += (_, e) =>
        {
            held = null;
            for (var at = e.OriginalSource as DependencyObject; at != null && at != card; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
                if (at is Border b && _noticeFollow.TryGetValue(b, out var its)) held = its;
        };
        // swiped, the whole conversation goes, open or closed; pulled down it opens, up it closes (a long bubble follows the mouse instead)
        var follow = new NoticeFollow(dy => IsOpen() && held?.Move(dy) == true, () => held?.LetGo());
        SwipeToClear(card, () => new[] { card }, () => ClearNotices(all, Loc.F("notif.cleared.chat", all[0].Title), null, here: true), pull: Pull, follow: follow);
        _noticeRowPull.AddOrUpdate(card, Pull);
        _noticeFollow.AddOrUpdate(card, follow);
        return card;

        bool Pull(bool down)
        {
            if (down == IsOpen()) return false;
            Open(down);
            return true;
        }
    }

    /// <summary>Something inside changed and is about to be measured by hand: WPF only tells the parents at the next layout, and gives the old size until then.</summary>
    private void MeasureAgain(UIElement changed)
    {
        for (DependencyObject? at = changed; at != null && at != _subPage; at = VisualTreeHelper.GetParent(at)) (at as UIElement)?.InvalidateMeasure();
    }

    /// <summary>What a vertical drag moves along with the mouse. Move: how far it went; false when this drag isn't for it. LetGo: it settles open or closed.</summary>
    private sealed record NoticeFollow(Func<double, bool> Move, Action LetGo);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Border, NoticeFollow> _noticeFollow = new();

    /// <summary>The "▾" in its small pill (turned by <paramref name="turn"/>).</summary>
    private static Border ChatChevron(double height, out RotateTransform turn)
    {
        turn = new RotateTransform();
        return new Border { Width = 22, Height = height, CornerRadius = new CornerRadius(height / 2), Background = White(0x12), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "▾", FontSize = 10, Foreground = White(0xCC), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = turn } };
    }

    /// <summary>One message: as wide as its text, a click opens it in its app; one that doesn't fit its line ends in "…" and its "▾" shows all of it, with "Copiar".</summary>
    private Border ChatBubble(Notice n, double room)
    {
        string said = n.Body.Length > 0 ? n.Body : n.Title;
        var text = NoticeText(said, 11.5);
        text.Foreground = White(0xD9);
        var when = new TextBlock { Text = NoticeWhen(n.Time), Tag = new NoticeWhenStamp(n.Time), FontSize = 9.5, Foreground = White(0x80), VerticalAlignment = VerticalAlignment.Center };
        when.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        bool isLong = EmojiTextWidth(text, said, false) > room - 30 - when.DesiredSize.Width - 1; // (its sides and the gap before the time)
        var copy = NoticeCopyPill(said);
        (copy.HorizontalAlignment, copy.Margin) = (HorizontalAlignment.Left, new Thickness(0, 6, 0, 2));
        var texts = new StackPanel { Children = { text, copy } };
        var end = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, isLong ? 1 : 0, 0, isLong ? 0 : 1), VerticalAlignment = isLong ? VerticalAlignment.Top : VerticalAlignment.Bottom, Children = { when } };
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { texts, end } };
        Grid.SetColumn(end, 1);
        var bubble = new Border { Child = grid, Padding = new Thickness(10, 4, 10, 5), Margin = new Thickness(0, 0, 0, 3), Background = White(0x1C), ClipToBounds = true, Cursor = Cursors.Hand, ToolTip = Loc.F("notif.open", n.App),
            HorizontalAlignment = isLong ? HorizontalAlignment.Stretch : HorizontalAlignment.Left, Tag = new GlideKey(n) };
        void Look(bool all)
        {
            text.TextWrapping = all ? TextWrapping.Wrap : TextWrapping.NoWrap;
            text.TextTrimming = all ? TextTrimming.None : TextTrimming.CharacterEllipsis;
            FitEmojiText(text);
            copy.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
        }
        Look(_noticeOpenRows.Contains(n));
        copy.Opacity = _noticeOpenRows.Contains(n) ? 1 : 0;
        SoftHover(bubble, 0x2B, rest: 0x1C);
        bubble.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            OpenNoticeApp(n);
        };
        if (!isLong) return bubble;
        // how tall on one line and with all of its text; how tall as a drag took it; whether this drag moves it
        double one = 0, full = 0, held = 0;
        bool? follows = null;
        var more = ChatChevron(14, out var turn);
        more.ToolTip = Loc.T("notif.more");
        more.Margin = new Thickness(6, 0, -3, 0);
        turn.Angle = _noticeOpenRows.Contains(n) ? 180 : 0;
        more.MouseEnter += (_, _) => more.Background = White(0x38);
        more.MouseLeave += (_, _) => more.Background = White(0x12);
        end.Children.Add(more);
        more.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            SetOpen(!_noticeOpenRows.Contains(n));
        };
        // while it moves, the line its edge is crossing fades out instead of being cut
        var edge = new LinearGradientBrush(Colors.Black, Colors.Transparent, 90) { MappingMode = BrushMappingMode.Absolute };
        bubble.SizeChanged += (_, e) =>
        {
            double h = e.NewSize.Height, soft = Math.Min(12, Math.Min(full - h, h - one)), end = h - bubble.Padding.Top - bubble.Padding.Bottom;
            (edge.StartPoint, edge.EndPoint) = (new Point(0, end - soft), new Point(0, end));
            texts.OpacityMask = soft > 0.5 ? edge : null;
            // pulled open past the end of the list: the list goes up by as much
            if (follows == true && !_noticeOpenRows.Contains(n) && FindScroller(_subPage) is { } sv)
            {
                double over = Math.Min(bubble.TranslatePoint(new Point(0, h), sv).Y + ScrollPolish.FadeWidth - sv.ViewportHeight, h - e.PreviousSize.Height);
                if (over > 0) sv.ScrollToVerticalOffset(sv.VerticalOffset + over);
            }
        };
        _noticeFollow.AddOrUpdate(bubble, new NoticeFollow(Move, LetGo));
        return bubble;

        double Tall(bool all)
        {
            Look(all);
            MeasureAgain(text);
            bubble.Measure(new Size(bubble.ActualWidth, double.PositiveInfinity));
            return bubble.DesiredSize.Height - bubble.Margin.Bottom;
        }

        // its height now, free to be measured
        double Free()
        {
            double h = double.IsNaN(bubble.Height) ? bubble.ActualHeight : bubble.Height;
            bubble.BeginAnimation(HeightProperty, null);
            bubble.Height = double.NaN;
            return h;
        }

        // its lower edge goes with the mouse, between one line and all of the text (a little past it, with resistance)
        bool Move(double dy)
        {
            bool open = _noticeOpenRows.Contains(n);
            if (follows == null)
            {
                follows = open != dy > 0;
                if (follows == false) return false;
                held = Free();
                (one, full) = (Tall(false), Tall(true));
                if (!open) FitSubPage(); // (room for all of it, once)
                turn.BeginAnimation(RotateTransform.AngleProperty, null);
                copy.BeginAnimation(OpacityProperty, null);
            }
            if (follows == false) return false;
            double h = held + dy + (open ? 8 : -8); // (from where the drag was taken as one)
            h = h > full ? full + Math.Min(8, (h - full) * 0.2) : Math.Max(one, h);
            double done = Math.Clamp((h - one) / (full - one), 0, 1);
            bubble.Height = h;
            turn.Angle = 180 * done;
            copy.Opacity = Math.Max(0, done * 2 - 1);
            return true;
        }

        void LetGo()
        {
            bool moved = follows == true;
            follows = null;
            if (!moved) return;
            bool open = _noticeOpenRows.Contains(n);
            bool go = Math.Abs(bubble.Height - (open ? full : one)) >= Math.Min(NoticePullOpen, (full - one) * 0.4);
            if (go) SoundService.Play(Sfx.Click);
            SetOpen(open != go);
        }

        void SetOpen(bool all)
        {
            if (all) _noticeOpenRows.Add(n);
            else _noticeOpenRows.Remove(n);
            more.ToolTip = Loc.T(all ? "notif.less" : "notif.more");
            double from = Free();
            full = Tall(true);
            one = Tall(false);
            if (all) Tall(true);
            FitSubPage();
            double to = all ? full : one;
            if (all) ScrollAlong(bubble, from, to, bubble);
            else Look(true); // (closing, the text stays while it folds; then the one line with its "…")
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(all ? 180 : 0, TimeSpan.FromMilliseconds(Dur(320))) { EasingFunction = ease });
            copy.BeginAnimation(OpacityProperty, new DoubleAnimation(all ? 1 : 0, TimeSpan.FromMilliseconds(Dur(all ? 260 : 120))));
            var grow = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(Dur(320))) { EasingFunction = ease };
            grow.Completed += (_, _) =>
            {
                if (_noticeOpenRows.Contains(n) != all || follows == true) return;
                if (!all) Look(false);
                bubble.BeginAnimation(HeightProperty, null);
            };
            bubble.BeginAnimation(HeightProperty, grow);
        }
    }

    /// <summary>A message that just came: its bubble springs up from its corner.</summary>
    private void PopBubble(Border bubble)
    {
        var scale = new ScaleTransform(1, 1);
        (bubble.RenderTransformOrigin, bubble.RenderTransform) = (new Point(0, 1), scale);
        var pop = new DoubleAnimation(0.7, 1, TimeSpan.FromMilliseconds(Dur(420))) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    /// <summary>
    /// While <paramref name="grows"/> goes from one height to the other, the list scrolls with it, so the end of
    /// <paramref name="whole"/> is in view when it's done (after <see cref="FitSubPage"/>: the list's final height is known).
    /// </summary>
    private void ScrollAlong(FrameworkElement grows, double from, double to, FrameworkElement whole)
    {
        if (FindScroller(_subPage) is not { } sv || to - from < 1) return;
        double start = sv.VerticalOffset, height = whole.ActualHeight + to - from;
        // (clear of the fading edge; one bubble taller than the list keeps its beginning in view)
        double top = whole.TranslatePoint(new Point(), sv).Y + start, end = top + height + ScrollPolish.FadeWidth - sv.DesiredSize.Height;
        if (whole == grows) end = Math.Min(end, top - ScrollPolish.FadeWidth);
        if (end <= start + 1) return;
        void Along(object? sender, SizeChangedEventArgs e)
        {
            double done = Math.Clamp((e.NewSize.Height - from) / (to - from), 0, 1);
            bool back = e.NewSize.Height < e.PreviousSize.Height; // (closed again meanwhile)
            if (!back) sv.ScrollToVerticalOffset(start + (end - start) * done);
            if (back || e.NewSize.Height >= to - 0.5) grows.SizeChanged -= Along;
        }
        grows.SizeChanged += Along;
    }

    /// <summary>What's being read in an open conversation: its newest message when that's in view, else the first bubble there.</summary>
    private (FrameworkElement card, Panel bubbles, FrameworkElement bubble, double bottom, bool atEnd)? ReadingChat(ScrollViewer? sv)
    {
        if (sv == null || _noticeOpenStacks.Count == 0 || _noticesKept is not { } kept) return null;
        foreach (var part in kept.Chats.Values.SelectMany(c => c.parts))
        {
            if (!_noticeStackClosers.TryGetValue(part, out var c) || c.Bubbles is not { IsVisible: true, Children.Count: > 0 } list) continue;
            var seen = list.Children.OfType<FrameworkElement>().Select(b => (b, y: b.TranslatePoint(new Point(0, b.ActualHeight), sv).Y)).Where(b => b.y > 0 && b.y <= sv.ViewportHeight + 2).ToList();
            if (seen.Count == 0) continue;
            return ReferenceEquals(seen[^1].b, list.Children[^1]) ? (part, list, seen[^1].b, seen[^1].y, true) : (part, list, seen[0].b, seen[0].y, false);
        }
        return null;
    }

    /// <summary>The list changed: at the conversation's end it follows the newest message; further up, what's being read stays put.</summary>
    private static void KeepReading(ScrollViewer sv, (FrameworkElement card, Panel bubbles, FrameworkElement bubble, double bottom, bool atEnd) was)
    {
        var now = was.atEnd && was.bubbles.Children.Count > 0 ? (FrameworkElement)was.bubbles.Children[^1] : was.bubble;
        if (!now.IsVisible || !sv.IsAncestorOf(now)) return;
        double bottom = now.TranslatePoint(new Point(0, now.ActualHeight), sv).Y;
        if (was.atEnd && bottom >= was.bottom && bottom + ScrollPolish.FadeWidth <= sv.ViewportHeight) return; // (a little lower, still in view)
        sv.ScrollToVerticalOffset(sv.VerticalOffset + bottom - was.bottom);
    }

    /// <summary>The open conversation went past others (a new message takes it to the top): they fade in at their new place, not glide across its bubbles.</summary>
    private static void FadeThoseItPassed(FrameworkElement root, Dictionary<GlideKey, (double y, double h)> before, FrameworkElement card)
    {
        var now = ListGlide.Snap(root);
        if (card.Tag is not GlideKey key || !before.TryGetValue(key, out var was) || !now.TryGetValue(key, out var its)) return;
        foreach (var (k, at) in now)
            if (before.TryGetValue(k, out var had) && had.y < was.y != at.y < its.y) before.Remove(k);
    }
}
