using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// Copiados: the clipboard history in its own tab (search, filter by kind, pinned on top, hover a picture to see it bigger,
/// click to copy again, swipe to delete with "Desfazer"), and the closed island's outline glowing a moment when something is copied.
/// </summary>
public partial class MainWindow
{
    private static readonly Color ClipColor = Color.FromRgb(0x8F, 0xB8, 0xFF);
    private const double ClipTabHeight = 240, ClipListHeight = 180;
    private FrameworkElement? _clipScroller;

    private readonly ClipboardService _clip = new();
    private string _clipQuery = "";
    private ClipKind? _clipFilter;          // null: everything (colours count as text)
    private StackPanel _clipList = null!;
    private StackPanel _clipChips = null!;
    private readonly List<(ClipKind? kind, string key, Border chip, TextBlock text)> _clipChipList = new();
    private Border _clipChipPill = null!;
    private Border? _clipClear;
    private ClipKind? _clipPillAt;
    private bool _clipPillPlaced;
    private Border _clipPause = null!;      // ⏸ inside the search box
    private Border _clipHotkeyTag = null!;  // the shortcut, written small at the search box's end
    private Border _clipFound = null!;      // while searching, in the shortcut's place: how many it found and the X that clears it
    private bool _clipHintOn;               // opened by the shortcut: the keys' hint takes the shortcut's place (unless searching)
    private DockPanel _clipTop = null!;
    private Canvas _clipOver = null!;        // the bigger picture on hover
    private List<ClipItem>? _clipCleared;
    private string _clipClearedText = "";
    private DateTime _clipUndoUntil;
    private DispatcherTimer? _clipUndoTimer;
    private System.Windows.Shapes.Path? _clipLight;
    private readonly IslandOutline _clipOutline = new();

    internal ClipboardService ClipHistory => _clip;

    // opened by the shortcut: the keyboard drives it (↑↓ choose, Enter pastes into the app that was in front, Esc closes)
    private TextBox _clipBox = null!;
    private TextBlock _clipKeysHint = null!;
    private readonly List<(ClipItem item, Border row, Border pin, Border note)> _clipRows = new();
    /// <summary>A row as it was built: kept, and only its line below changes, for as long as <paramref name="Key"/> is the same.</summary>
    private sealed record ClipRowKept(Border Row, Border Pin, Border Note, string Key, Action<bool> Keys, Func<bool> AtRest, Action<string> Say);
    private readonly Dictionary<ClipItem, ClipRowKept> _clipKept = new();
    private int _clipDrawn; // (each drawing of the list: what the one before was still adding stops)
    private readonly Dictionary<Border, Action<bool>> _clipRowKeys = new(); // the chosen row's line below: its keys (on) or its own text again
    private int _clipSel = -1;
    private bool _clipKeys;
    private IntPtr _clipTarget;
    private bool ClipKeepsOpen => _clipKeys;

    private void InitClipboard()
    {
        var grid = ClipTab;
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        grid.RowDefinitions.Add(new RowDefinition());

        // ---- search · pause · clear
        var box = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Brushes.White, CaretBrush = Brushes.White, FontSize = 11.5,
            Padding = new Thickness(24, 5, 6, 5), FocusVisualStyle = null, SelectionBrush = Br(ClipColor), VerticalAlignment = VerticalAlignment.Center
        };
        MakeTypable(box, null);
        _clipBox = box;
        box.TextChanged += (_, _) =>
        {
            _clipQuery = box.Text.Trim();
            if (_clipKeys) _clipSel = 0;
            RenderClip();
            // the best results are at the top: a list left scrolled down would hide them
            if (_clipScroller != null) (_clipScroller as ScrollViewer ?? FindScroller(_clipScroller))?.ScrollToTop();
        };
        box.PreviewKeyDown += ClipKey;
        _clipTop = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var search = SearchField(box, Loc.T("clip.search"));
        search.VerticalAlignment = VerticalAlignment.Center;
        // where the keys go: outlined in the tab's colour while it has them (as the name boxes)
        search.BorderThickness = new Thickness(1.3);
        search.BorderBrush = Brushes.Transparent;
        box.GotKeyboardFocus += (_, _) => search.BorderBrush = new SolidColorBrush(ClipColor);
        box.LostKeyboardFocus += (_, _) => search.BorderBrush = Brushes.Transparent;
        box.Padding = new Thickness(box.Padding.Left, box.Padding.Top, 110, box.Padding.Bottom); // (the text stops before the shortcut and ⏸)
        _clipKeysHint = new TextBlock { Text = Loc.T("clip.keys"), FontSize = 10, Foreground = White(0x66), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _clipHotkeyTag = new Border
        {
            BorderBrush = White(0x2A), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
            Child = new TextBlock { FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = White(0x77) }
        };
        _clipPause = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, Child = new TextBlock { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        _clipPause.MouseEnter += (_, _) => { if (!S.ClipPaused) _clipPause.Background = White(0x18); };
        _clipPause.MouseLeave += (_, _) => { if (!S.ClipPaused) _clipPause.Background = Brushes.Transparent; };
        _clipPause.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            S.ClipPaused = !S.ClipPaused;
            AppSettings.Commit();
            RenderClip();
        };
        var ends = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        ends.Children.Add(_clipKeysHint);
        ends.Children.Add(_clipHotkeyTag);
        // (all of it clicks: a bigger target than the X)
        var x = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 L6,6 M6,0 L0,6"), Stroke = White(0xE0), StrokeThickness = 1.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 6, Height = 6, Margin = new Thickness(6, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = false };
        var found = new SolidColorBrush(Color.FromArgb(0x38, ClipColor.R, ClipColor.G, ClipColor.B));
        var foundOver = new SolidColorBrush(Color.FromArgb(0x66, ClipColor.R, ClipColor.G, ClipColor.B));
        _clipFound = new Border { Height = 19, CornerRadius = new CornerRadius(9.5), Padding = new Thickness(8, 0, 7, 1), Margin = new Thickness(0, 0, 4, 0), Background = found, Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = White(0xE6), VerticalAlignment = VerticalAlignment.Center }, x } } };
        _clipFound.MouseEnter += (_, _) => _clipFound.Background = foundOver;
        _clipFound.MouseLeave += (_, _) => _clipFound.Background = found;
        _clipFound.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            ClearClipSearch();
            TypeIn(box); // (ready for the next search)
        };
        ends.Children.Add(_clipFound);
        ends.Children.Add(_clipPause);
        ((Grid)search.Child).Children.Add(ends);
        _clipTop.Children.Add(search);
        grid.Children.Add(_clipTop);

        // ---- Tudo · Texto · Imagens · Links · Arquivos
        _clipChips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 4) };
        _clipChipPill = new Border { CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(Color.FromArgb(0x38, ClipColor.R, ClipColor.G, ClipColor.B)),
            BorderBrush = new SolidColorBrush(ClipColor), BorderThickness = new Thickness(1.3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            RenderTransform = new TranslateTransform(), Opacity = 0, IsHitTestVisible = false };
        Grid.SetRow(_clipChipPill, 1);
        Grid.SetRow(_clipChips, 1);
        grid.Children.Add(_clipChipPill);
        grid.Children.Add(_clipChips);

        _clipList = new StackPanel();
        var scroller = _clipScroller = Scroller(_clipList, height: ClipListHeight);
        Grid.SetRow(scroller, 2);
        grid.Children.Add(scroller);

        _clipOver = new Canvas { IsHitTestVisible = false, ClipToBounds = false };
        Grid.SetRowSpan(_clipOver, 3);
        grid.Children.Add(_clipOver);

        _clip.Changed += () => { if (_tab == Tab.Clip && _state == IslandState.Expanded) RenderClip(flip: true); };
        _clip.Copied += OnClipCopied;
        _clip.HotkeyPressed += OpenClipFromKeys;
        Deactivated += (_, _) =>
        {
            // another app in front (a click outside, Alt+Tab, or the paste going back): the keyboard session is over
            if (_clipTakingFront) return; // (taking the front from Explorer flickers through a deactivation)
            _clipKeys = false;
            ShowClipKeysHint(false);
        };
        try { _clip.Start(); }
        catch (Exception ex) { App.Log(ex); }
        RenderClip();
    }

    private void ApplyClipSettings()
    {
        if (_nav.TryGetValue(Tab.Clip, out var n))
            n.button.Visibility = S.ClipEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (!S.ClipEnabled && _tab == Tab.Clip) SelectTab(Tab.Home, animate: false);
        _clip.SettingsChanged();
        _clip.SetHotkey(S.ClipHotkey);
    }

    // ---------------------------------------------------------------- the tab

    private void RenderClip(bool flip = false)
    {
        if (_clipList == null) return;
        var before = flip && _clipList.IsVisible ? ListGlide.Snap(_clipList) : null;
        DrawClip();
        if (before != null) ListGlide.Play(_clipList, before, Dur(300));
    }

    private void DrawClip()
    {
        HideClipPicture();
        CloseClipMenu();

        // ⏸ in the search box: lit while paused; the shortcut written beside it (when it works)
        var pauseGlyph = (TextBlock)_clipPause.Child;
        pauseGlyph.Text = S.ClipPaused ? "" : "";
        pauseGlyph.Foreground = S.ClipPaused ? new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x14)) : White(0xCC);
        _clipPause.Background = S.ClipPaused ? new SolidColorBrush(ClipColor) : Brushes.Transparent;
        _clipPause.ToolTip = Loc.T(S.ClipPaused ? "clip.resume" : "clip.pause");
        ((TextBlock)_clipHotkeyTag.Child).Text = S.ClipHotkey;
        ShowClipKeysHint(_clipHintOn);

        // the filters: built once; the white highlight slides under the chosen one
        if (_clipChipList.Count == 0)
        {
            foreach (var (kind, key) in new (ClipKind?, string)[] { (null, "clip.f.all"), (ClipKind.Text, "clip.f.text"), (ClipKind.Image, "clip.f.image"), (ClipKind.Link, "clip.f.link"), (ClipKind.Files, "clip.f.files"), (ClipKind.Color, "clip.f.color") })
            {
                var text = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold };
                var chip = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 2, 9, 3), Margin = new Thickness(0, 0, 5, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Child = text };
                if (kind == ClipKind.Color)
                {
                    // colours: a little rainbow dot instead of a word (the row has no room for one more)
                    chip.Child = RainbowDot();
                    chip.Padding = new Thickness(6, 2, 6, 3);
                    chip.ToolTip = Loc.T(key);
                }
                var k = kind;
                chip.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    SoundService.Play(Sfx.Click);
                    _clipFilter = k;
                    RenderClip();
                };
                _clipChips.Children.Add(chip);
                _clipChipList.Add((kind, key, chip, text));
            }
        }
        foreach (var (kind, key, chip, text) in _clipChipList)
        {
            bool on = _clipFilter == kind;
            chip.Background = on ? Brushes.Transparent : White(0x12);
            text.Text = Loc.T(key);
            text.Foreground = on ? Brushes.White : White(0xB0);
        }
        bool filterChanged = _clipPillAt != _clipFilter && _clipPillPlaced;
        Dispatcher.BeginInvoke(() => MoveClipPill(filterChanged), System.Windows.Threading.DispatcherPriority.Loaded);
        if (filterChanged) _clipList.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(180))));

        // the search: word by word, any order, no capitals or accents; what was copied as text first, then the pictures
        // the words were read in; within each, the closest first, then the newest
        var words = ClipSearch.Words(_clipQuery);
        var shown = _clip.Items.Where(KindShown).Select(x => (x, rank: words.Length == 0 ? 0 : ClipSearch.Rank(ClipHay(x), words))).Where(t => t.rank >= 0)
            .OrderBy(t => words.Length > 0 && t.x.Kind == ClipKind.Image ? 1 : 0).ThenBy(t => t.rank).Select(t => t.x).ToList();

        ((TextBlock)((StackPanel)_clipFound.Child).Children[0]).Text = shown.Count == 1 ? Loc.T("clip.found.one") : Loc.F("clip.found", shown.Count);
        _clipFound.ToolTip = Loc.T("clip.search.clear");

        // Limpar clears only what the list shows (the filter and the search), never the pinned ones
        if (_clipClear != null) _clipChips.Children.Remove(_clipClear);
        _clipClear = null;
        var clearable = shown.Where(x => !x.Pinned).ToList();
        if (clearable.Count > 0)
        {
            string label = words.Length > 0 ? Loc.F("clip.clear.n", clearable.Count)
                : Loc.T(_clipFilter switch { ClipKind.Text => "clip.clear.text", ClipKind.Image => "clip.clear.image", ClipKind.Link => "clip.clear.link", ClipKind.Files => "clip.clear.files", ClipKind.Color => "clip.clear.color", _ => "clip.clear" });
            _clipClear = ListPill("\uE74D", label, false, () => ClearClip(clearable, clearable.Count == 1 ? Loc.T("clip.deleted") : Loc.F("clip.cleared", clearable.Count)));
            _clipClear.Padding = new Thickness(8, 2, 9, 3);
            _clipClear.Margin = new Thickness(8, 0, 0, 0);
            _clipChips.Children.Add(_clipClear); // (after the chips, a little apart)
        }

        var list = new List<UIElement>();
        int drawn = ++_clipDrawn;
        _clipRows.Clear();
        _clipRowKeys.Clear();
        foreach (var gone in _clipKept.Keys.Except(_clip.Items).ToList()) _clipKept.Remove(gone);
        if (_clipCleared != null) list.Add(ListGlide.Key(ClipUndoRow(), "undo"));
        if (S.ClipPaused && shown.Count > 0)
            list.Add(ListGlide.Key(new TextBlock { Text = Loc.T("clip.paused"), FontSize = 10.5, Foreground = new SolidColorBrush(ClipColor), TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(6, 2, 6, 6) }, "paused"));
        if (shown.Count == 0)
        {
            bool keyWorks = S.ClipHotkey.Length > 0 && !_clip.HotkeyTaken;
            string text = S.ClipPaused ? Loc.T("clip.paused") : _clip.Items.Count > 0 ? Loc.T("clip.none")
                : keyWorks ? Loc.F("clip.empty.key", S.ClipHotkey) : Loc.T("clip.empty");
            bool art = !S.ClipPaused && _clip.Items.Count == 0;
            if (art) list.Add(ClipEmptyArt());
            list.Add(new TextBlock { Text = text, FontSize = 11.5, Foreground = White(0x80), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, art ? 10 : 30, 20, 0) });
            SetChildren(_clipList, list);
            return;
        }
        var pinned = shown.Where(x => x.Pinned).ToList();
        if (pinned.Count > 0) list.Add(ListGlide.Key(ClipSection(Loc.T("clip.pinned")), "pinned"));
        // shortcut: draws at most 80 rows; search reaches the rest
        var rows = pinned.Concat(clearable.Take(80)).ToList();
        // the rows kept from before go in as they are; of the others, now only those in sight (and up to the chosen one)
        double scrolled = (_clipScroller as ScrollViewer ?? (_clipScroller == null ? null : FindScroller(_clipScroller)))?.VerticalOffset ?? 0;
        int now = Math.Max((int)((scrolled + ClipListHeight) / ClipRowTall) + 2, _clipSel + 2), next = 0;
        void Add(IList<UIElement> to)
        {
            var x = rows[next++];
            to.Add(ClipRowOf(x));
            if (next == pinned.Count) to.Add(ListGlide.Key(ClipSection(Loc.T("clip.recent")), "recent"));
        }
        while (next < rows.Count && (next < now || KeptClipRow(rows[next]) != null)) Add(list);
        SetChildren(_clipList, list);
        MarkClipSel(scroll: false);
        More();

        // the rest right after, a few at a time (the island goes on moving meanwhile)
        void More()
        {
            if (next < rows.Count) Dispatcher.BeginInvoke(() =>
            {
                if (drawn != _clipDrawn || _tab != Tab.Clip) return; // (drawn again, or the next time the tab opens)
                var few = new List<UIElement>();
                for (int i = 0; i < 3 && next < rows.Count; i++) Add(few);
                foreach (var row in few) _clipList.Children.Add(row);
                More();
            }, DispatcherPriority.Background);
        }
    }

    private const double ClipRowTall = 34; // (at least: the rows in sight are counted by it)

    private string ClipRowKey(ClipItem x) => $"{x.Pinned}|{Loc.Culture.Name}|{x.AppPath}|{_clipQuery}";

    /// <summary>The row built for it before, if it still shows the same and nothing is going on in it (hovered, "Copiado", swiped away).</summary>
    private ClipRowKept? KeptClipRow(ClipItem x) => _clipKept.TryGetValue(x, out var kept) && kept.Key == ClipRowKey(x) && kept.AtRest() ? kept : null;

    private Border ClipRowOf(ClipItem x)
    {
        var kept = KeptClipRow(x);
        if (kept != null) kept.Say(ClipLine(x)); // (the time goes by)
        else _clipKept[x] = kept = ClipRow(x);
        _clipRows.Add((x, kept.Row, kept.Pin, kept.Note));
        _clipRowKeys[kept.Row] = kept.Keys;
        return kept.Row;
    }

    /// <summary>
    /// A row's line below. The square already says where it came from (the app's icon) or what it is (picture, colour):
    /// this only adds what it can't show. Without an icon (older copies): the app's name stays in words.
    /// </summary>
    private string ClipLine(ClipItem x)
    {
        string kind = x.Kind switch { ClipKind.Image => Loc.T("clip.k.image"), ClipKind.Color => Loc.T("clip.k.color"), _ => "" };
        string withText = x.Kind == ClipKind.Image && !string.IsNullOrWhiteSpace(x.Ocr) ? Loc.T("clip.hastext") : "";
        string from = x.Kind is ClipKind.Image or ClipKind.Color || ClipHasApp(x) && (!_clipAppIcons.TryGetValue(x.AppPath, out var icon) || icon != null) ? "" : x.App; // (an icon still being read counts)
        return string.Join(" · ", new[] { kind, withText, from, ClipAgo(x.Time) }.Where(s => s.Length > 0));
    }

    /// <summary>Opened by the shortcut: the keys hint takes the shortcut tag's place (the tag only shows a shortcut that works).</summary>
    private void ShowClipKeysHint(bool on)
    {
        _clipHintOn = on;
        bool searching = _clipBox.Text.Length > 0, was = _clipFound.Visibility == Visibility.Visible;
        _clipFound.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        _clipKeysHint.Visibility = on && !searching ? Visibility.Visible : Visibility.Collapsed;
        _clipHotkeyTag.Visibility = !on && !searching && S.ClipHotkey.Length > 0 && !_clip.HotkeyTaken ? Visibility.Visible : Visibility.Collapsed;
        if (searching == was) return;
        // one takes the other's place: the pill with a little spring, what was there fading back in
        if (searching) PopIn(_clipFound, 0.7);
        foreach (var el in new FrameworkElement[] { _clipFound, _clipKeysHint, _clipHotkeyTag })
            if (el.Visibility == Visibility.Visible) el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(160))));
    }

    /// <summary>The search is emptied: its words fold away towards the X, and the list comes back whole.</summary>
    private void ClearClipSearch()
    {
        var going = new TextBlock { Text = _clipBox.Text, FontSize = _clipBox.FontSize, Foreground = Brushes.White, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(26, 0, 0, 0), MaxWidth = Math.Max(0, _clipBox.ActualWidth - 136), RenderTransform = new TranslateTransform(), Effect = new BlurEffect { Radius = 0 } };
        _clipBox.Text = "";
        if (S.SpeedFactor <= 0) return;
        var grid = (Grid)VisualTreeHelper.GetParent(_clipBox);
        var time = TimeSpan.FromMilliseconds(Dur(220));
        // (the hint only comes once the words are nearly gone, so the two are never read on top of each other)
        var hint = new DoubleAnimationUsingKeyFrames { Duration = time + time, KeyFrames = { new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(0)), new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0.4)), new LinearDoubleKeyFrame(1, KeyTime.FromPercent(1)) } };
        foreach (var t in grid.Children.OfType<TextBlock>().Where(t => t.Text == Loc.T("clip.search"))) t.BeginAnimation(OpacityProperty, hint);
        grid.Children.Add(going);
        var fade = new DoubleAnimation(1, 0, time);
        fade.Completed += (_, _) => grid.Children.Remove(going);
        going.BeginAnimation(OpacityProperty, fade);
        going.Effect.BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(4, time));
        going.RenderTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(22, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private bool KindShown(ClipItem x) => _clipFilter is not ClipKind f || x.Kind == f;

    // ---------------------------------------------------------------- empty: a sheet drops onto the clipboard

    private UIElement? _clipEmptySheet;
    private TranslateTransform? _clipEmptySheetY;
    private ScaleTransform? _clipEmptyBite;
    private double _clipEmptyStart = -1;

    /// <summary>The clipboard drawing over the empty list (no eyes: the open island has its pair already).</summary>
    private FrameworkElement ClipEmptyArt()
    {
        var line = White(0x99);
        var accent = new SolidColorBrush(ClipColor);
        var art = new Canvas { Width = 40, Height = 44, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 34, 0, 0), IsHitTestVisible = false,
            LayoutTransform = new ScaleTransform(1.4, 1.4) };
        // the board, open at the top where the clip holds it
        art.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M14,6 H10 A4,4 0 0 0 6,10 V36 A4,4 0 0 0 10,40 H30 A4,4 0 0 0 34,36 V10 A4,4 0 0 0 30,6 H26"),
            Stroke = line, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        var sheet = new Canvas { Opacity = 0, RenderTransform = _clipEmptySheetY = new TranslateTransform(0, -26) };
        var paper = new Rectangle { Width = 18, Height = 22, RadiusX = 2, RadiusY = 2, Fill = new SolidColorBrush(Color.FromArgb(0x33, ClipColor.R, ClipColor.G, ClipColor.B)), Stroke = accent, StrokeThickness = 1.4 };
        Canvas.SetLeft(paper, 11);
        Canvas.SetTop(paper, 13);
        sheet.Children.Add(paper);
        sheet.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M15,20 H25 M15,25 H22"), Stroke = accent, StrokeThickness = 1.2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        art.Children.Add(_clipEmptySheet = sheet);
        var clip = new Rectangle { Width = 12, Height = 7, RadiusX = 2, RadiusY = 2, Stroke = line, StrokeThickness = 1.6,
            RenderTransform = _clipEmptyBite = new ScaleTransform(1, 1, 6, 4) };
        Canvas.SetLeft(clip, 14);
        Canvas.SetTop(clip, 3);
        art.Children.Add(clip);
        _clipEmptyStart = -1;
        return art;
    }

    /// <summary>Every frame while the empty Copiados is in sight: the sheet falls, the clip bites, the sheet fades (then again).</summary>
    private void UpdateClipEmpty()
    {
        if (_clipEmptySheet == null || _clipEmptySheetY == null || _clipEmptyBite == null) return;
        if (_state != IslandState.Expanded || _tab != Tab.Clip || !_clipEmptySheet.IsVisible)
        {
            _clipEmptyStart = -1;
            return;
        }
        double t = AnimNow;
        if (_clipEmptyStart < 0) _clipEmptyStart = t;
        double c = (t - _clipEmptyStart) % 3.2;
        _clipEmptySheetY.Y = Keys(c, (0, -26), (0.5, -26), (1.75, 2), (2.0, 0), (3.2, 0));
        _clipEmptySheet.Opacity = Keys(c, (0, 0), (0.5, 0), (1.1, 1), (2.7, 1), (3.2, 0));
        _clipEmptyBite.ScaleY = Keys(c, (0, 1), (1.66, 1), (1.86, 0.8), (2.1, 1), (3.2, 1));
    }

    /// <summary>The colours filter's sign: a dot in six colours, like a colour wheel.</summary>
    private static FrameworkElement RainbowDot()
    {
        var wheel = new DrawingGroup();
        var colors = new[] { 0xFF6B6B, 0xFFD166, 0x5ED67D, 0x7FD0FF, 0xB79CFF, 0xFF8FD8 };
        for (int i = 0; i < colors.Length; i++)
        {
            double a0 = (i * 60 - 90) * Math.PI / 180, a1 = ((i + 1) * 60 - 90) * Math.PI / 180;
            var wedge = new PathFigure { StartPoint = new Point(5, 5), IsClosed = true };
            wedge.Segments.Add(new LineSegment(new Point(5 + 5 * Math.Cos(a0), 5 + 5 * Math.Sin(a0)), false));
            wedge.Segments.Add(new ArcSegment(new Point(5 + 5 * Math.Cos(a1), 5 + 5 * Math.Sin(a1)), new Size(5, 5), 0, false, SweepDirection.Clockwise, false));
            int c = colors[i];
            wheel.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)), null, new PathGeometry(new[] { wedge })));
        }
        var img = new DrawingImage(wheel);
        img.Freeze();
        return new Image { Source = img, Width = 10, Height = 10, Margin = new Thickness(0, 2, 0, 2), VerticalAlignment = VerticalAlignment.Center };
    }

    // what the search looks through, folded once per item (again only when its text or the text read in it changed)
    private readonly Dictionary<Guid, (int text, int ocr, string hay)> _clipHay = new();

    private string ClipHay(ClipItem x)
    {
        int ocr = x.Ocr?.Length ?? -1;
        if (_clipHay.TryGetValue(x.Id, out var h) && h.text == x.Text.Length && h.ocr == ocr) return h.hay;
        if (_clipHay.Count > _clip.Items.Count * 2 + 50) _clipHay.Clear(); // (items gone: their entries go too)
        // the text (files: their paths, so their names), the app, the title shown (a link's page) and the text read in a picture
        string hay = ClipSearch.Fold(string.Join("\n", x.Text, x.App, ClipTitle(x), x.Ocr ?? ""));
        _clipHay[x.Id] = (x.Text.Length, ocr, hay);
        return hay;
    }

    /// <summary>The title, with what the search found lit up and its emojis in colour.</summary>
    private TextBlock ClipTitleText(ClipItem x)
    {
        string title = ClipTitle(x);
        // one line, cut with "…": only its start can show (a long copied text needn't be looked through for emojis)
        if (title.Length > ClipTitleShown) title = title[..(char.IsHighSurrogate(title[ClipTitleShown - 1]) ? ClipTitleShown - 1 : ClipTitleShown)]; // (not half an emoji)
        var tb = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
        var words = ClipSearch.Words(_clipQuery);
        var spans = words.Length == 0 ? new() : ClipSearch.Spans(ClipSearch.Fold(title), words);
        if (spans.Count == 0)
        {
            SetEmojiText(tb, title);
            return tb;
        }
        var lit = new SolidColorBrush(Color.FromArgb(0x66, ClipColor.R, ClipColor.G, ClipColor.B));
        int at = 0;
        foreach (var (start, length) in spans)
        {
            if (start > at) AddEmojiText(tb.Inlines, title[at..start], tb.FontSize);
            AddEmojiText(tb.Inlines, title.Substring(start, length), tb.FontSize, words => new System.Windows.Documents.Run(words) { Background = lit });
            at = start + length;
        }
        if (at < title.Length) AddEmojiText(tb.Inlines, title[at..], tb.FontSize);
        return tb;
    }

    private const int ClipTitleShown = 300; // (characters of a copied text's title: more than a line ever shows)

    private static TextBlock ClipSection(string text) =>
        new() { Text = text, FontSize = 10, Foreground = White(0x77), Margin = new Thickness(6, 6, 0, 3) };

    private static string ClipTitle(ClipItem x) => x.Kind switch
    {
        ClipKind.Image => Loc.F("clip.image", x.Width, x.Height),
        ClipKind.Files => x.Files.Length == 1 ? System.IO.Path.GetFileName(x.Files[0].TrimEnd('\\')) : Loc.F("clip.files", System.IO.Path.GetFileName(x.Files[0].TrimEnd('\\')), x.Files.Length - 1),
        ClipKind.Link when Uri.TryCreate(x.Text, UriKind.Absolute, out var u) => u.Host.Replace("www.", "") + u.PathAndQuery.TrimEnd('/'),
        _ => string.Join(" ", x.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
    };

    private static string ClipAgo(DateTime t)
    {
        var span = DateTime.Now - t;
        return span.TotalMinutes < 1 ? Loc.T("notif.now")
            : span.TotalHours < 1 ? Loc.F("ext.ago.min", (int)span.TotalMinutes)
            : t.Date == DateTime.Today ? FormatClock(t)
            : t.Date == DateTime.Today.AddDays(-1) ? Loc.T("clip.yesterday")
            : t.ToString("d MMM", Loc.Culture);
    }

    // the icons of the apps things were copied from, by program, once read (null: it has none Notchy can read)
    private readonly Dictionary<string, ImageSource?> _clipAppIcons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, System.Threading.Tasks.Task<ImageSource?>> _clipIconsReading = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Text, links and files show the icon of the app they came from, when Windows told which it was.</summary>
    private static bool ClipHasApp(ClipItem x) => x.Kind is not (ClipKind.Image or ClipKind.Color) && x.AppPath.Length > 0;

    /// <summary>A program's icon, read away from the island's thread (Windows takes 10-90 ms for each), once.</summary>
    private System.Threading.Tasks.Task<ImageSource?> ReadClipIcon(string path)
    {
        if (!_clipIconsReading.TryGetValue(path, out var reading)) _clipIconsReading[path] = reading = Read();
        return reading;
        async System.Threading.Tasks.Task<ImageSource?> Read() => _clipAppIcons[path] = await System.Threading.Tasks.Task.Run(() =>
        {
            try { return File.Exists(path) ? DesktopAppIcon.ShellImage(path, 64) : null; }
            catch { return null; }
        });
    }

    /// <summary>The little square before each item: the picture, the colour, the app it came from, or the kind's sign.</summary>
    private FrameworkElement ClipThumb(ClipItem x)
    {
        var box = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(7), VerticalAlignment = VerticalAlignment.Center, Background = White(0x12), ClipToBounds = true };
        if (ClipHasApp(x) && !_clipAppIcons.ContainsKey(x.AppPath)) _ = ReadApp();
        else if (ClipHasApp(x) && _clipAppIcons[x.AppPath] is { } known) App(known);
        else Plain();
        return box;

        void App(ImageSource icon)
        {
            box.Child = new Image { Source = icon, Width = 18, Height = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(box.Child, BitmapScalingMode.HighQuality);
            if (x.App.Length > 0) box.ToolTip = x.App;
        }

        // still being read: it fades into its square (none: the kind's sign, and the app's name in the line below)
        async System.Threading.Tasks.Task ReadApp()
        {
            if (await ReadClipIcon(x.AppPath) is { } icon)
            {
                App(icon);
                box.Child.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(180))));
                return;
            }
            Plain();
            if (_clipKept.TryGetValue(x, out var kept) && kept.AtRest()) kept.Say(ClipLine(x));
        }

        // no app: the picture, the colour or the kind's sign
        void Plain()
        {
            string glyph = "";
            switch (x.Kind)
            {
                case ClipKind.Image when x.Thumb is { } thumb:
                    box.Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill };
                    break;
                case ClipKind.Image: _ = Read(); break;
                case ClipKind.Color:
                    var c = ClipColorOf(x.Text);
                    box.Background = White(0x12);
                    box.Child = new Ellipse { Width = 14, Height = 14, Fill = new SolidColorBrush(c), Stroke = White(0x50), StrokeThickness = 1.5 };
                    break;
                case ClipKind.Link: glyph = ""; box.Background = new SolidColorBrush(Color.FromArgb(0x40, ClipColor.R, ClipColor.G, ClipColor.B)); break;
                case ClipKind.Files: glyph = x.Files.Length == 1 && Directory.Exists(x.Files[0]) ? "" : ""; break;
                default: glyph = ""; break; // (text)
            }
            if (glyph.Length > 0) Sign(glyph);
        }

        // the picture, still being read: it fades into its square (gone or unreadable: the pictures' sign)
        async System.Threading.Tasks.Task Read()
        {
            if (await x.ReadThumb() is not { } thumb) Sign("");
            else
            {
                var picture = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill };
                picture.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(180))));
                box.Background = picture;
            }
        }

        void Sign(string glyph) => box.Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, Foreground = White(0xDD), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    private static Color ClipColorOf(string text)
    {
        try
        {
            if (text.StartsWith('#')) return (Color)ColorConverter.ConvertFromString(text.Length == 9 ? "#" + text[7..9] + text[1..7] : text); // (CSS #RRGGBBAA → #AARRGGBB)
            var n = text[(text.IndexOf('(') + 1)..text.IndexOf(')')].Split(',').Select(s => s.Trim()).ToArray();
            return Color.FromRgb(byte.Parse(n[0]), byte.Parse(n[1]), byte.Parse(n[2]));
        }
        catch
        {
            return Colors.Gray;
        }
    }

    private ClipRowKept ClipRow(ClipItem x)
    {
        var texts = new StackPanel { Margin = new Thickness(9, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(ClipTitleText(x));
        var sub = new TextBlock { Text = ClipLine(x), FontSize = 10, Foreground = White(0x80), TextTrimming = TextTrimming.CharacterEllipsis };
        texts.Children.Add(sub);

        // pin: always shown when pinned, otherwise on hover
        var pin = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent,
            Opacity = x.Pinned ? 1 : 0, ToolTip = Loc.T(x.Pinned ? "clip.unpin" : "clip.pin"),
            Child = new TextBlock { Text = x.Pinned ? "" : "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 11,
                Foreground = x.Pinned ? new SolidColorBrush(Color.FromRgb(0xFF, 0xD1, 0x66)) : White(0xCC), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        pin.MouseEnter += (_, _) => pin.Background = White(0x18);
        pin.MouseLeave += (_, _) => pin.Background = Brushes.Transparent;
        pin.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            _clip.TogglePin(x);
        };

        // keep in a note: on hover, before the pin
        var note = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent,
            Opacity = 0, ToolTip = Loc.T("notes.keep.in"),
            Child = new TextBlock { Text = "\uE70B", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 11, Foreground = Br(NotesColor), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        note.MouseEnter += (_, _) => note.Background = new SolidColorBrush(Color.FromArgb(0x30, NotesColor.R, NotesColor.G, NotesColor.B));
        note.MouseLeave += (_, _) => note.Background = Brushes.Transparent;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(note, 2);
        Grid.SetColumn(pin, 3);
        grid.Children.Add(ClipThumb(x));
        grid.Children.Add(texts);
        grid.Children.Add(note);
        grid.Children.Add(pin);
        var row = new Border { Child = grid, Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(12),
            Background = Brushes.Transparent, Cursor = Cursors.Hand,
            // (a long text in full, wrapped; a picture has none: hovering it already shows the picture big, and its
            // read text only searches)
            ToolTip = x.Kind is ClipKind.Text && x.Text.Length > 60
                ? new TextBlock { Text = x.Text[..Math.Min(400, x.Text.Length)], MaxWidth = 360, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White }
                : null };
        row.Tag = new GlideKey(x);
        bool Selected() => _clipSel >= 0 && _clipSel < _clipRows.Count && _clipRows[_clipSel].row == row;
        // on hover the line below says what the row does (only over its own text: a "Copiado" or an error stays)
        string normal = sub.Text, hint = "";
        note.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            HideClipPicture();
            OpenClipNotes(x, row, note, sub, normal);
        };
        // chosen with the keys (opened by the shortcut): the line below says which keys act on it
        void Keys(bool on)
        {
            string keys = Loc.T(_clipTarget != IntPtr.Zero ? "clip.sel.paste" : "clip.sel.copy");
            if (on && sub.Text == normal)
            {
                sub.Text = keys;
                sub.Foreground = new SolidColorBrush(ClipColor);
            }
            else if (!on && sub.Text == keys)
            {
                sub.Text = normal;
                sub.Foreground = White(0x80);
            }
        }
        row.MouseEnter += (_, _) =>
        {
            if (sub.Text == normal)
            {
                hint = Loc.T(_clipKeys && _clipTarget != IntPtr.Zero ? "clip.hint.paste" : "clip.hint"); // (opened by the shortcut: a click pastes)
                sub.Text = hint;
                sub.Foreground = new SolidColorBrush(ClipColor);
            }
            if (!Selected()) row.Background = White(0x0E);
            if (!x.Pinned) pin.Opacity = 1;
            note.Opacity = 1;
            if (x.Kind == ClipKind.Image) ShowClipPicture(x, row);
        };
        row.MouseLeave += (_, _) =>
        {
            if (hint.Length > 0 && sub.Text == hint)
            {
                sub.Text = normal;
                sub.Foreground = White(0x80);
            }
            if (_clipMenuRow != row) // (its notes menu is open: it stays lit)
            {
                row.Background = Selected() ? White(0x1C) : Brushes.Transparent;
                if (!x.Pinned && !Selected()) pin.Opacity = 0;
                if (!Selected()) note.Opacity = 0;
            }
            HideClipPicture();
        };
        row.MouseLeftButtonUp += async (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            HideClipPicture();
            if (_clipKeys && _clipTarget != IntPtr.Zero)
            {
                PasteClip(x); // (opened by the shortcut: a click pastes too)
                return;
            }
            if (await _clip.CopyBack(x))
            {
                FaceReact(Mood.Happy, 0.6);
                FlashClipCopied(); // (the list is drawn again with it on top)
            }
            else sub.Text = Loc.T(_clip.LastFailGone ? "clip.gone" : "clip.busy");
        };
        SwipeToClear(row, () => new[] { row }, () => ClearClip(new List<ClipItem> { x }, Loc.T("clip.deleted"), slide: false));
        return new ClipRowKept(row, pin, note, ClipRowKey(x), Keys,
            AtRest: () => sub.Text == normal && row.Opacity == 1 && row.IsHitTestVisible && !NoticeGone(row),
            Say: line => { if (line != normal) sub.Text = normal = line; });
    }

    /// <summary>"Copiado" for a moment in the header's place of the first row.</summary>
    private void FlashClipCopied()
    {
        if (_clipList.Children.OfType<Border>().FirstOrDefault(b => b.Child is Grid) is not { Child: Grid g } || g.Children[1] is not StackPanel { Children: [_, TextBlock sub] }) return;
        sub.Text = "✓ " + Loc.T("clip.copied");
        sub.Foreground = new SolidColorBrush(ClipColor);
    }

    private int _clipPicture;
    private void HideClipPicture()
    {
        _clipPicture++; // (one still being read doesn't show)
        _clipOver.Children.Clear();
    }

    /// <summary>The picture bigger, above (or below) the row, inside the island.</summary>
    private async void ShowClipPicture(ClipItem x, FrameworkElement row)
    {
        int asked = ++_clipPicture;
        var img = await System.Threading.Tasks.Task.Run(() => ClipboardService.LoadImage(x.ImagePath, 480)); // (a big capture takes a while)
        if (img == null || asked != _clipPicture || !row.IsVisible) return;
        double maxW = 220, maxH = 120;
        double k = Math.Min(maxW / img.PixelWidth, maxH / img.PixelHeight);
        double w = Math.Max(40, img.PixelWidth * k), h = Math.Max(30, img.PixelHeight * k);
        var big = new Border
        {
            Width = w, Height = h, CornerRadius = new CornerRadius(10), Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill },
            BorderBrush = White(0x30), BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 0, Opacity = 0.7 }, RenderTransformOrigin = new Point(0, 0.5),
            RenderTransform = new ScaleTransform(0.85, 0.85), Opacity = 0
        };
        var at = row.TranslatePoint(new Point(0, 0), _clipOver);
        double top = at.Y + row.ActualHeight / 2 - h / 2;
        top = Math.Clamp(top, 0, Math.Max(0, ClipTab.ActualHeight - h));
        // to the left of the row's buttons (always shown on the row chosen with the keys)
        double rowRight = row.TranslatePoint(new Point(row.ActualWidth, 0), _clipOver).X;
        Canvas.SetLeft(big, Math.Max(0, rowRight - 64 - w));
        Canvas.SetTop(big, top);
        _clipOver.Children.Add(big);
        var d = TimeSpan.FromMilliseconds(Dur(180));
        big.BeginAnimation(OpacityProperty, new DoubleAnimation(1, d));
        var ease = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut };
        ((ScaleTransform)big.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
        ((ScaleTransform)big.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
    }

    // ---------------------------------------------------------------- delete, undo

    private async void ClearClip(List<ClipItem> gone, string text, bool slide = true)
    {
        if (gone.Count == 0) return;
        if (slide)
        {
            var rows = _clipList.Children.OfType<Border>().Where(b => b.Child is Grid).ToList();
            double stagger = Dur(30), fade = Dur(180);
            for (int i = 0; i < Math.Min(rows.Count, 8); i++) SlideRowAway(rows[i], TimeSpan.FromMilliseconds(i * stagger), TimeSpan.FromMilliseconds(fade));
            await System.Threading.Tasks.Task.Delay((int)(Math.Min(rows.Count, 8) * stagger + fade));
        }
        EndClipUndo(); // (a new delete makes the one before final)
        _clipCleared = gone;
        _clipClearedText = text;
        _clipUndoUntil = DateTime.UtcNow.AddSeconds(NoticeUndoSeconds);
        _clipUndoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(NoticeUndoSeconds) };
        _clipUndoTimer.Tick += (_, _) => EndClipUndo();
        _clipUndoTimer.Start();
        _clip.Remove(gone); // (draws the list again, with the undo line on top)
    }

    private void EndClipUndo()
    {
        _clipUndoTimer?.Stop();
        if (_clipCleared == null) return;
        ClipboardService.Discard(_clipCleared.Where(x => !_clip.Items.Contains(x)));
        _clipCleared = null;
        RenderClip(flip: true);
    }

    private FrameworkElement ClipUndoRow()
    {
        var grid = new Grid { Height = 38, Margin = new Thickness(4, 0, 2, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = _clipClearedText, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
        var scale = new ScaleTransform(1, 1);
        left.Children.Add(new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 6, 14, 0), Background = White(0xCC), RenderTransform = scale });
        double secondsLeft = Math.Clamp((_clipUndoUntil - DateTime.UtcNow).TotalSeconds, 0, NoticeUndoSeconds);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(secondsLeft / NoticeUndoSeconds, 0, TimeSpan.FromSeconds(secondsLeft)));
        grid.Children.Add(left);
        var undo = ListPill("", Loc.T("dl.undo"), false, () =>
        {
            var back = _clipCleared;
            _clipCleared = null;
            _clipUndoTimer?.Stop();
            if (back != null) _clip.Restore(back);
            else RenderClip(flip: true);
        });
        Grid.SetColumn(undo, 1);
        grid.Children.Add(undo);
        return grid;
    }

    // ---------------------------------------------------------------- copied: the outline glows, the eyes blink

    private void OnClipCopied(ClipItem item)
    {
        if (_state is not (IslandState.Idle or IslandState.Compact) || IslandLightsOff || _hiddenForFullscreen || _introActive) return;
        // a capture copied it: its own light comes with the picture into the island
        if (_capturing || DateTime.UtcNow < _quietClipUntil || ShotShown != null) return;
        var color = item.Kind == ClipKind.Color ? ClipColorOf(item.Text) : ClipColor;
        GlowOutline(color);
        BlinkOnce();
    }

    private void GlowOutline(Color color)
    {
        double W = Island.ActualWidth, H = Island.ActualHeight - _topHidden;
        if (W < 2 || H < 2) return;
        if (_clipLight == null)
        {
            _clipLight = new System.Windows.Shapes.Path
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, StrokeThickness = 2.2,
                StrokeLineJoin = PenLineJoin.Round, RenderTransformOrigin = new Point(0.5, 0), Opacity = 0,
                Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Opacity = 1 }
            };
            var parent = (Panel)TransferLight.Parent;
            parent.Children.Insert(parent.Children.IndexOf(TransferLight) + 1, _clipLight);
        }
        _clipOutline.Build(W, H, _topHidden, OutlineTurn);
        _clipLight.Width = W;
        _clipLight.Height = H + _topHidden;
        _clipLight.Data = _clipOutline.Segment(0, _clipOutline.Length);
        HangLikeIsland(_clipLight); // (wherever the island is: the top, or a side)
        _clipLight.RenderTransform = Island.RenderTransform;
        _clipLight.Stroke = new SolidColorBrush(color);
        ((DropShadowEffect)_clipLight.Effect).Color = color;
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(Dur(900)) };
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0.15), new CubicEase { EasingMode = EasingMode.EaseOut }));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.35)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new CubicEase { EasingMode = EasingMode.EaseIn }));
        _clipLight.BeginAnimation(OpacityProperty, a);
    }

    private DateTime _quietClipUntil;

    /// <summary>Every frame while the copy light is on: it keeps the island's shape if the island changes size.</summary>
    private void UpdateClipLight()
    {
        if (_clipLight == null || _clipLight.Opacity < 0.01) return;
        double W = Island.ActualWidth, H = Island.ActualHeight - _topHidden;
        if (W < 2 || H < 2 || !_clipOutline.Build(W, H, _topHidden, OutlineTurn)) return;
        _clipLight.Width = W;
        _clipLight.Height = H + _topHidden;
        _clipLight.Data = _clipOutline.Segment(0, _clipOutline.Length);
        HangLikeIsland(_clipLight); // (wherever the island is: the top, or a side)
    }

    private void BlinkOnce()
    {
        if (_blinkPaused) return; // (sleepy: the eyes are closed already)
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(240) };
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0.1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80))));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240))));
        a.Completed += (_, _) => { if (!_blinkPaused) StartBlinking(); };
        _blink.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    // ---------------------------------------------------------------- the keyboard

    /// <summary>The shortcut: open on Copiados with the search box taking the keys (pressed again: closes).</summary>
    private async void OpenClipFromKeys(IntPtr front)
    {
        if (!S.ClipEnabled || FullscreenHidesIsland) return;
        if (_clipKeys && _state == IslandState.Expanded)
        {
            EndClipKeys();
            return;
        }
        _clipTarget = front == _hwnd ? IntPtr.Zero : front;
        _clipField = null;
        var field = _clipTarget != IntPtr.Zero ? ClipboardService.FocusedAsync() : null;
        _clipKeys = true;
        _clipSel = 0;
        _clipFilter = null;
        _clipBox.Text = ""; // (draws the list)
        _clickOpened = true;
        _hoverRequested = false;
        UpdateState();
        if (_tab != Tab.Clip) SelectTab(Tab.Clip, animate: false);
        RenderClip();
        ShowClipKeysHint(true);
        // which control had the focus is read before the island takes it (a short wait at most)
        if (field != null && await System.Threading.Tasks.Task.WhenAny(field, System.Threading.Tasks.Task.Delay(250)) == field) _clipField = field.Result;
        if (!_clipKeys) return; // (closed meanwhile)
        if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, true);
        // (over Explorer, Activate alone is refused and the keys stay there)
        _clipTakingFront = true;
        try { if (_hwnd != IntPtr.Zero) Native.FocusWindow(_hwnd); }
        finally { _clipTakingFront = false; }
        Activate();
        _clipBox.Focus();
        Keyboard.Focus(_clipBox);
    }

    private void EndClipKeys()
    {
        _clipKeys = false;
        _clipTarget = IntPtr.Zero;
        _clipField = null;
        _clipSel = -1;
        ShowClipKeysHint(false);
        Keyboard.ClearFocus();
        if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, false);
        Collapse();
    }

    private void ClipKey(object sender, KeyEventArgs e)
    {
        if (_clipMenu != null)
        {
            CloseClipMenu();
            if (e.Key == Key.Escape) { e.Handled = true; return; }
        }
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        ClipItem? sel = _clipSel >= 0 && _clipSel < _clipRows.Count ? _clipRows[_clipSel].item : null;
        switch (e.Key)
        {
            case Key.Down or Key.Up:
                if (_clipRows.Count == 0) break;
                _clipSel = Math.Clamp(_clipSel + (e.Key == Key.Down ? 1 : -1), 0, _clipRows.Count - 1);
                MarkClipSel(scroll: true);
                break;
            case Key.Enter:
                if (sel == null) break;
                if (_clipTarget != IntPtr.Zero) PasteClip(sel);
                else CopyClip(sel);
                break;
            case Key.Escape:
                if (_clipBox.Text.Length > 0) ClearClipSearch();
                else if (_clipKeys) EndClipKeys();
                else Keyboard.ClearFocus();
                break;
            case Key.Tab:
                // the next (Shift: previous) filter
                ClipKind?[] order = { null, ClipKind.Text, ClipKind.Image, ClipKind.Link, ClipKind.Files, ClipKind.Color };
                int i = Array.IndexOf(order, _clipFilter);
                _clipFilter = order[(i + ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? order.Length - 1 : 1)) % order.Length];
                _clipSel = 0;
                RenderClip();
                break;
            case Key.P when ctrl:
                if (sel != null) _clip.TogglePin(sel);
                break;
            case Key.Delete when ctrl:
                if (sel != null) ClearClip(new List<ClipItem> { sel }, Loc.T("clip.deleted"), slide: false);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>Lights the chosen row (and keeps it in sight).</summary>
    private void MarkClipSel(bool scroll)
    {
        if (_clipKeys && _clipRows.Count > 0) _clipSel = Math.Clamp(_clipSel, 0, _clipRows.Count - 1);
        if (_clipKeys) HideClipPicture(); // (the picture of the row chosen before)
        for (int i = 0; i < _clipRows.Count; i++)
        {
            var (item, row, pin, note) = _clipRows[i];
            bool on = i == _clipSel;
            row.Background = on ? White(0x1C) : Brushes.Transparent;
            pin.Opacity = on || item.Pinned ? 1 : 0;
            note.Opacity = on ? 1 : 0;
            if (_clipRowKeys.TryGetValue(row, out var keys)) keys(on && _clipKeys);
            if (on && scroll) row.BringIntoView(new Rect(0, -6, row.ActualWidth, row.ActualHeight + 12));
            // chosen with the keys, a picture shows big as on hover (once the list has scrolled to it)
            int at = i; // (the loop's i is shared by every lambda)
            if (on && _clipKeys && item.Kind == ClipKind.Image)
                Dispatcher.BeginInvoke(() => { if (_clipKeys && _clipSel == at && _clipRows.Count > at && _clipRows[at].row == row) ShowClipPicture(item, row); }, DispatcherPriority.ContextIdle);
        }
    }

    /// <summary>Enter: copied, the island closes, and Ctrl+V goes to the app that was in front.</summary>
    private bool _clipTakingFront;
    private bool _clipPasting; // (a second Enter while the clipboard is busy doesn't paste twice)
    private System.Windows.Automation.AutomationElement? _clipField; // the control that had the focus when the shortcut came

    private async void PasteClip(ClipItem item)
    {
        if (_clipPasting) return;
        var target = _clipTarget;
        var field = _clipField;
        _clipPasting = true;
        bool copied;
        try { copied = await _clip.CopyBack(item); }
        finally { _clipPasting = false; }
        if (!copied)
        {
            if (_clipRows.FirstOrDefault(r => r.item == item).row?.Child is Grid { Children: [_, StackPanel { Children: [_, TextBlock sub] }, ..] }) sub.Text = Loc.T(_clip.LastFailGone ? "clip.gone" : "clip.busy");
            return;
        }
        if (!_clipKeys || _clipTarget != target) return; // (closed meanwhile: Esc or the shortcut again)
        // the app goes back to the front while the island still has it (Windows allows it then), then the island closes
        var paste = ClipboardService.PasteIntoAsync(target, field);
        EndClipKeys();
        await paste;
    }

    private async void CopyClip(ClipItem item)
    {
        if (await _clip.CopyBack(item)) FlashClipCopied();
    }

    /// <summary>The white highlight goes under the chosen filter (sliding there when it changes).</summary>
    private void MoveClipPill(bool animate)
    {
        var chip = _clipChipList.FirstOrDefault(c => c.kind == _clipFilter).chip;
        if (chip == null || chip.ActualWidth < 1) return;
        // (the highlight shares the filters' row and margin: placed from the row's corner)
        var at = chip.TranslatePoint(new Point(0, 0), _clipChips);
        _clipChipPill.Margin = new Thickness(_clipChips.Margin.Left, _clipChips.Margin.Top, 0, 0);
        var tt = (TranslateTransform)_clipChipPill.RenderTransform;
        _clipChipPill.Height = chip.ActualHeight;
        _clipChipPill.Opacity = 1;
        _clipPillAt = _clipFilter;
        if (!animate || !_clipPillPlaced)
        {
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.BeginAnimation(TranslateTransform.YProperty, null);
            _clipChipPill.BeginAnimation(WidthProperty, null);
            tt.X = at.X;
            tt.Y = at.Y;
            _clipChipPill.Width = chip.ActualWidth;
            _clipPillPlaced = true;
            return;
        }
        var d = TimeSpan.FromMilliseconds(Dur(300));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        tt.Y = at.Y;
        tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(at.X, d) { EasingFunction = ease });
        _clipChipPill.BeginAnimation(WidthProperty, new DoubleAnimation(chip.ActualWidth, d) { EasingFunction = ease });
    }
}
