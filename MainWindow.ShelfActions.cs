using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Notchy;

// Quick actions on the shelf's files, without another program (chosen 30/11/2026, A + B of the previews): with nothing
// marked, a file's ••• (or a right click) opens a little menu in two columns inside the island; with files marked, the
// bottom row turns into the actions for them. The result lands on the shelf beside the original (which is never touched),
// with "Desfazer". Only what Windows and .NET already do: images (PNG/JPG; WEBP can be read but Windows can't write it)
// and zip.
public partial class MainWindow
{
    private Canvas _shelfLayer = null!;        // over the whole shelf tab: the menu and the choices' tray
    private Border? _shelfMenu, _shelfTray;
    private StackPanel _shelfActs = null!;     // the bottom row's actions while files are marked
    private Grid _shelfNote = null!;     // "✓ Convertida para JPG · Desfazer" in the hint's place
    private TextBlock _shelfNoteText = null!, _shelfNoteUndo = null!;
    private Action? _shelfUndo;
    private DispatcherTimer? _shelfNoteTimer;
    private readonly HashSet<string> _shelfMade = new(StringComparer.OrdinalIgnoreCase); // made here: rotating these turns them in place
    private readonly Dictionary<string, (Border card, TextBlock label)> _shelfCards = new(StringComparer.OrdinalIgnoreCase);

    private const string GlyphMore = "", GlyphConvert = "", GlyphResize = "", GlyphRotate = "", GlyphZip = "",
        GlyphExtract = "", GlyphRename = "", GlyphCopyPath = "", GlyphFolder = "", GlyphRemove = "\uE711";

    private sealed record ShelfAct(string Key, string Glyph, string Label, string[]? Choices);

    private void InitShelfActions()
    {
        // a file deleted or moved away (in Explorer, by another app) leaves the shelf: looked for when the shelf shows,
        // and every 1.5 s while it's open
        var gone = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        gone.Tick += (_, _) => DropMissingFromShelf();
        ShelfTab.IsVisibleChanged += (_, _) =>
        {
            if (!ShelfTab.IsVisible)
            {
                gone.Stop();
                return;
            }
            DropMissingFromShelf();
            gone.Start();
        };
        _shelfLayer = new Canvas { ClipToBounds = false };
        Grid.SetRowSpan(_shelfLayer, 2);
        Panel.SetZIndex(_shelfLayer, 50);
        ShelfTab.Children.Add(_shelfLayer);

        var row = (Grid)ShelfHint.Parent;
        _shelfActs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        row.Children.Add(_shelfActs);
        _shelfNoteText = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(ShelfColor), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _shelfNoteUndo = new TextBlock { Text = Loc.T("sa.undo"), FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(10, 0, 0, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        _shelfNoteUndo.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            var undo = _shelfUndo;
            HideShelfNote();
            undo?.Invoke();
        };
        // (a long file name is cut with "…" and Desfazer stays right after it, never under Limpar)
        _shelfNote = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), Visibility = Visibility.Collapsed };
        _shelfNote.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _shelfNote.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _shelfNote.Children.Add(_shelfNoteText);
        Grid.SetColumn(_shelfNoteUndo, 1);
        _shelfNote.Children.Add(_shelfNoteUndo);
        row.Children.Add(_shelfNote);

        // a click anywhere else closes the menu (and doesn't open or mark a file on the way)
        PreviewMouseDown += (_, e) =>
        {
            if (_shelfMenu == null && _shelfTray == null) return;
            if (_shelfMenu?.IsMouseOver == true || _shelfTray?.IsMouseOver == true) return;
            CloseShelfMenu();
            if (ShelfTab.IsMouseOver) e.Handled = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && (_shelfMenu != null || _shelfTray != null))
            {
                CloseShelfMenu();
                e.Handled = true;
            }
        };
    }

    // ---- what can be done ---------------------------------------------------------------------------------------------

    private static readonly string[] WritableImage = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp" };

    private static bool IsPicture(string p) => File.Exists(p) && WritableImage.Contains(Path.GetExtension(p).ToLowerInvariant());

    private List<ShelfAct> ShelfActsFor(IReadOnlyList<string> paths, bool withMore)
    {
        var list = new List<ShelfAct>();
        if (paths.Count == 0) return list;
        bool exist = paths.All(p => File.Exists(p) || Directory.Exists(p));
        if (paths.All(IsPicture))
        {
            var exts = paths.Select(p => Path.GetExtension(p).ToLowerInvariant()).ToHashSet();
            var targets = new[] { "PNG", "JPG", "WEBP" }.Where(t => !(exts.Count == 1 && (exts.Contains("." + t.ToLowerInvariant()) || t == "JPG" && exts.Contains(".jpeg")))).ToArray();
            list.Add(new("convert", GlyphConvert, Loc.T("sa.convert"), targets));
            list.Add(new("resize", GlyphResize, Loc.T("sa.resize"), new[] { "75%", "50%", "25%" }));
            list.Add(new("rotate", GlyphRotate, Loc.T("sa.rotate"), null));
        }
        if (paths.Count == 1 && Path.GetExtension(paths[0]).Equals(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(paths[0]))
            list.Add(new("extract", GlyphExtract, Loc.T("sa.extract"), null));
        if (exist) list.Add(new("zip", GlyphZip, Loc.T("sa.zip"), null));
        if (withMore) list.Add(new("note", "\uE70B", Loc.T("notes.keep.in"), null));
        bool rename = paths.Count == 1 && exist;
        if (rename && !withMore) list.Add(new("rename", GlyphRename, Loc.T("sa.rename"), null));
        // (the bottom row has no room for renaming next to a picture's actions: it goes under its ••• there)
        if (withMore) list.Add(new("more", GlyphMore, "", (rename ? new[] { Loc.T("sa.rename") } : Array.Empty<string>()).Concat(new[] { Loc.T("sa.path"), Loc.T("sa.folder"), Loc.T("sa.remove") }).ToArray()));
        else
        {
            list.Add(new("path", GlyphCopyPath, Loc.T("sa.path"), null));
            list.Add(new("folder", GlyphFolder, Loc.T("sa.folder"), null));
            list.Add(new("remove", GlyphRemove, Loc.T("sa.remove"), null));
            list.Add(new("note", "\uE70B", Loc.T("notes.keep.in"), null));
        }
        return list;
    }

    // ---- the card's ••• (built in ShelfItem) --------------------------------------------------------------------------

    private Border ShelfMoreButton(string path, Border card)
    {
        var more = new Border
        {
            Width = 21, Height = 17, CornerRadius = new CornerRadius(8.5),
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x3A, 0x3A, 0x3E)),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2, 2, 0, 0),
            Visibility = Visibility.Hidden, Cursor = Cursors.Hand, Tag = "noselect", ToolTip = Loc.T("sa.more"),
            Child = new TextBlock { Text = GlyphMore, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 9, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
        more.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            OpenShelfMenu(path, card);
        };
        card.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenShelfMenu(path, card);
        };
        return more;
    }

    /// <summary>The menu for the file under the ••• (or every marked file, if it's one of them).</summary>
    private void OpenShelfMenu(string path, FrameworkElement card)
    {
        CloseShelfMenu();
        var paths = _shelfSel.Marked.Count > 1 && _shelfSel.Marked.Contains(path) ? _shelf.Where(_shelfSel.Marked.Contains).ToList() : new List<string> { path };
        var acts = ShelfActsFor(paths, withMore: false);
        if (acts.Count == 0) return;
        _shelfMenuPaths = paths; // (its keys act on these: the mouse is on the menu now, not on the file)
        // the island's own glass, as the user set it, with the shelf's colour on the edge
        BlurShelfFiles(true);
        var menu = new Border
        {
            Background = ShelfGlass(), CornerRadius = new CornerRadius(14), Padding = new Thickness(7),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x48, ShelfColor.R, ShelfColor.G, ShelfColor.B)), BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 4, BlurRadius = 18, Opacity = 0.4, Color = Colors.Black },
            RenderTransformOrigin = new Point(0, 0), RenderTransform = new ScaleTransform(0.88, 0.88), Opacity = 0
        };
        // which file it's for, on top: its picture, its name, its size and folder (or how many, when several are marked)
        var who = ShelfMenuHeader(paths);
        // the pages sit on top of each other in here while one gives way to the other; the menu's height glides between them
        var host = new Grid { VerticalAlignment = VerticalAlignment.Top };
        var body = new StackPanel();
        body.Children.Add(who);
        body.Children.Add(host);
        menu.Child = body;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        void Swap(FrameworkElement from, FrameworkElement to)
        {
            host.Children.Add(to);
            if (from.Parent == null || !menu.IsLoaded) return;
            from.IsHitTestVisible = false;
            double inside = menu.ActualWidth - menu.Padding.Left - menu.Padding.Right - 2;
            to.Measure(new Size(inside, double.PositiveInfinity));
            double h0 = menu.ActualHeight, h1 = to.DesiredSize.Height + who.ActualHeight + who.Margin.Bottom + menu.Padding.Top + menu.Padding.Bottom + 2;
            menu.BeginAnimation(HeightProperty, new DoubleAnimation(h0, h1, TimeSpan.FromMilliseconds(Dur(260))) { EasingFunction = ease });
            var leave = new DoubleAnimation(0, TimeSpan.FromMilliseconds(Dur(150)));
            leave.Completed += (_, _) => host.Children.Remove(from);
            from.BeginAnimation(OpacityProperty, leave);
        }
        FrameworkElement List(FrameworkElement? from)
        {
            var grid = new UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Top };
            foreach (var a in acts)
            {
                Border item = null!;
                item = MenuItemOf(a, () =>
                {
                    if (a.Choices != null) Choices(a, grid, item);
                    else if (a.Key == "note") OpenShelfNotes(paths);
                    else RunShelfAct(paths, a.Key, null);
                });
                grid.Children.Add(item);
            }
            if (from != null)
            {
                // back: the list comes down into place, item by item
                Swap(from, grid);
                for (int i = 0; i < grid.Children.Count; i++) Hop((FrameworkElement)grid.Children[i], 60 + 25 * i, -6, 1, 240, 0);
            }
            else host.Children.Add(grid);
            return grid;
        }
        // an action with choices: the item clicked rises to be the title ("‹ Converter"), the others fade, and the
        // choices hop in one by one; back undoes it
        void Choices(ShelfAct a, FrameworkElement list, FrameworkElement item)
        {
            var panel = new StackPanel { Margin = new Thickness(5, 3, 5, 5), VerticalAlignment = VerticalAlignment.Top };
            var color = new SolidColorBrush(ShelfColor);
            var back = new TextBlock { Text = "‹ " + a.Label, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = color, Cursor = Cursors.Hand, Margin = new Thickness(2, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Left };
            back.MouseLeftButtonUp += (_, e) => { e.Handled = true; List(panel); };
            panel.Children.Add(back);
            var chips = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var c in a.Choices!) chips.Children.Add(ChipOf(c, () => RunShelfAct(paths, a.Key, c), size: 12.5));
            panel.Children.Add(chips);
            Swap(list, panel);
            item.Opacity = 0; // (its words fly up as the title)
            host.UpdateLayout();
            var from = item.TranslatePoint(new Point(9 + 18 + 8 - 2 - 12, 0), host) - back.TranslatePoint(new Point(), host);
            var fly = new TranslateTransform(from.X, from.Y + (item.ActualHeight - back.ActualHeight - 8) / 2 + 4);
            back.RenderTransform = fly;
            var time = TimeSpan.FromMilliseconds(Dur(300));
            fly.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, time) { EasingFunction = ease });
            fly.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, time) { EasingFunction = ease });
            color.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Colors.White, ShelfColor, time));
            for (int i = 0; i < chips.Children.Count; i++) Hop((FrameworkElement)chips.Children[i], 140 + 55 * i, 8, 0.7, 300, 0.6);
        }
        List(null);
        _shelfLayer.Children.Add(menu);
        _shelfMenu = menu;
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var at = card.TranslatePoint(new Point(4, 2), ShelfTab);
        double w = Math.Max(menu.DesiredSize.Width, 290), h = menu.DesiredSize.Height;
        menu.Width = w;
        Canvas.SetLeft(menu, Math.Clamp(at.X, 0, Math.Max(0, ShelfTab.ActualWidth - w)));
        Canvas.SetTop(menu, Math.Clamp(at.Y, 2, Math.Max(2, ShelfDropZone.ActualHeight - h - 2))); // (inside the dotted area: the bottom row stays visible)
        var time = TimeSpan.FromMilliseconds(Dur(200));
        var pop = new DoubleAnimation(1, time) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } };
        ((ScaleTransform)menu.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        ((ScaleTransform)menu.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        menu.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(Dur(120))));
    }

    /// <summary>One thing comes in: from a little lower (or higher) and smaller, with a hop if <paramref name="spring"/> &gt; 0.</summary>
    private void Hop(FrameworkElement e, double delay, double dy, double scale, double ms, double spring)
    {
        var move = new TranslateTransform(0, dy);
        var size = new ScaleTransform(scale, scale);
        e.RenderTransformOrigin = new Point(0.5, 0.5);
        e.RenderTransform = new TransformGroup { Children = { size, move } };
        e.Opacity = 0;
        var begin = TimeSpan.FromMilliseconds(Dur(delay));
        var time = TimeSpan.FromMilliseconds(Dur(ms));
        IEasingFunction bounce = spring > 0 ? new BackEase { Amplitude = spring, EasingMode = EasingMode.EaseOut } : new CubicEase { EasingMode = EasingMode.EaseOut };
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, time) { BeginTime = begin, EasingFunction = bounce });
        size.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, time) { BeginTime = begin, EasingFunction = bounce });
        size.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, time) { BeginTime = begin, EasingFunction = bounce });
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(Dur(ms * 0.6))) { BeginTime = begin });
    }

    private FrameworkElement ShelfMenuHeader(List<string> paths)
    {
        string first = paths[0], trimmed = first.TrimEnd('\\', '/');
        var pic = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(7), VerticalAlignment = VerticalAlignment.Center,
            Background = Thumb(first) is { } src
                ? new ImageBrush(src) { Stretch = ImageExt.Contains(Path.GetExtension(first).ToLowerInvariant()) ? Stretch.UniformToFill : Stretch.Uniform }
                : new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255))
        };
        string title = paths.Count > 1 ? Loc.F("sel.count", paths.Count) : Path.GetFileName(trimmed);
        string folder = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? "") ?? "";
        string size = paths.Count == 1 && File.Exists(trimmed) ? SizeText(trimmed) : "";
        string sub = paths.Count > 1 ? folder : size.Length > 0 ? $"{size} · {folder}" : folder;
        var words = new StackPanel { Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230 });
        if (sub.Length > 0)
            words.Children.Add(new TextBlock { Text = sub, FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromArgb(0x8C, 255, 255, 255)), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230 });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(pic);
        row.Children.Add(words);
        return new Border
        {
            Child = row, Padding = new Thickness(4, 1, 4, 8), Margin = new Thickness(0, 0, 0, 5),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)), BorderThickness = new Thickness(0, 0, 0, 1)
        };
    }

    private Border MenuItemOf(ShelfAct a, Action go)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = a.Glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12.5, Width = 18, Foreground = new SolidColorBrush(a.Key == "note" ? NotesColor : ShelfColor), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = a.Label, FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        if (a.Choices != null || a.Key == "note") row.Children.Add(new TextBlock { Text = "›", FontSize = 13.5, Opacity = 0.5, Margin = new Thickness(6, -1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        TextElement.SetForeground(row, Brushes.White);
        // its key, on the right (the keys work with the mouse on the shelf: MainWindow.ShelfKeys)
        string? key = a.Key switch { "rename" => "F2", "remove" => "Del", _ => null };
        FrameworkElement content = row;
        if (key != null)
        {
            var cap = KeyCap(key);
            cap.Opacity = 0.75;
            cap.Margin = new Thickness(10, 0, 0, 0);
            var dock = new DockPanel { LastChildFill = false };
            DockPanel.SetDock(cap, Dock.Right);
            dock.Children.Add(cap);
            dock.Children.Add(row);
            content = dock;
        }
        var item = new Border { Child = content, Padding = new Thickness(9, 4.8, 9, 4.8), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        item.MouseEnter += (_, _) => item.Background = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255));
        item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
        item.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            go();
        };
        return item;
    }

    private Border ChipOf(string text, Action go, string? glyph = null, double size = 11)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null) row.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, text.Length > 0 ? 5 : 0, 0) });
        if (text.Length > 0) row.Children.Add(new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        TextElement.SetForeground(row, Brushes.White);
        var normal = new SolidColorBrush(Color.FromArgb(0x17, 255, 255, 255));
        double k = size / 11;
        var chip = new Border { Child = row, Padding = new Thickness(7 * k, 3 * k, 7 * k, 3 * k), CornerRadius = new CornerRadius(9 * k), Background = normal, Margin = new Thickness(0, 0, 4 * k, 0), Cursor = Cursors.Hand, Tag = "noselect" };
        chip.MouseEnter += (_, _) => chip.Background = new SolidColorBrush(Color.FromArgb(0x3A, ShelfColor.R, ShelfColor.G, ShelfColor.B));
        chip.MouseLeave += (_, _) => chip.Background = normal;
        chip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SoundService.Play(Sfx.Click);
            go();
        };
        return chip;
    }

    /// <summary>The island's glass for what opens over the shelf: with the blur on, the darkening set for it (the files
    /// under it blur, see BlurShelfFiles); without, the island's own see-through black.</summary>
    private Brush ShelfGlass()
    {
        double a = S.BlurEnabled ? Math.Clamp(S.BlurTint, 0, 100) / 100.0 * 0.85 : 1 - Math.Clamp(S.SeeThrough, 0, 85) / 100.0;
        a += (1 - a) * 0.35; // (a bit darker than the island's own glass: the choices sit over files, not over the desktop)
        byte alpha = (byte)Math.Round(a * 255);
        return new SolidColorBrush(S.BlurEnabled ? Color.FromArgb(alpha, 0x14, 0x14, 0x18) : Color.FromArgb(alpha, 0, 0, 0));
    }

    /// <summary>With the blur on, the files go soft behind an open menu (as the desktop does behind the island), so its
    /// words stay readable however light the darkening is.</summary>
    private void BlurShelfFiles(bool on)
    {
        if (_shelfRowHost == null) return;
        if (!on || !S.BlurEnabled)
        {
            if (_shelfRowHost.Effect is System.Windows.Media.Effects.BlurEffect old)
            {
                var gone = new DoubleAnimation(0, TimeSpan.FromMilliseconds(Dur(140)));
                gone.Completed += (_, _) => { if (_shelfMenu == null && _shelfTray == null && ReferenceEquals(_shelfRowHost.Effect, old)) _shelfRowHost.Effect = null; };
                old.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, gone);
            }
            return;
        }
        double radius = 3 + 15 * Math.Clamp(S.BlurIntensity, 0, 100) / 100.0;
        if (_shelfRowHost.Effect is not System.Windows.Media.Effects.BlurEffect blur)
            _shelfRowHost.Effect = blur = new System.Windows.Media.Effects.BlurEffect { Radius = 0, KernelType = System.Windows.Media.Effects.KernelType.Gaussian };
        blur.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, new DoubleAnimation(radius, TimeSpan.FromMilliseconds(Dur(180))));
    }

    private void CloseShelfMenu()
    {
        BlurShelfFiles(false);
        foreach (var b in new[] { _shelfMenu, _shelfTray })
        {
            if (b == null) continue;
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(Dur(110)));
            fade.Completed += (_, _) => _shelfLayer.Children.Remove(b);
            b.IsHitTestVisible = false;
            b.BeginAnimation(OpacityProperty, fade);
        }
        _shelfMenu = _shelfTray = null;
    }

    // ---- the bottom row while files are marked --------------------------------------------------------------------------

    /// <summary>Called with the selection's chrome: the hint (and Limpar) give way to the actions for the marked files.</summary>
    private void UpdateShelfActs()
    {
        if (_shelfActs == null) return;
        var marked = _shelf.Where(_shelfSel.Marked.Contains).ToList();
        bool on = marked.Count > 0;
        CloseShelfTray();
        _shelfActs.Children.Clear();
        if (on)
            foreach (var a in ShelfActsFor(marked, withMore: true))
            {
                Border chip = null!;
                bool small = a.Key is "more" or "note"; // (on a side too: the row has no "Pronto" now, the names fit)
                chip = ChipOf(small ? "" : a.Label, () =>
                {
                    if (a.Key == "note") { OpenShelfNotes(marked, chip); return; }
                    if (a.Choices == null) { RunShelfAct(marked, a.Key, null); return; }
                    OpenShelfTray(chip, a.Choices.Select(c => (c, (Action)(() =>
                        RunShelfAct(marked, a.Key == "more" ? (c == Loc.T("sa.path") ? "path" : c == Loc.T("sa.rename") ? "rename" : c == Loc.T("sa.remove") ? "remove" : "folder") : a.Key, a.Key == "more" ? null : c)))).ToList());
                }, a.Glyph);
                if (small && a.Label.Length > 0) chip.ToolTip = a.Label;
                _shelfActs.Children.Add(chip);
            }
        _shelfActs.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on) HideShelfNote();
        ShelfHint.Visibility = on || _shelfNote.Visibility == Visibility.Visible || _shelf.Count == 0 ? Visibility.Hidden : Visibility.Visible;
        ShelfClear.Visibility = on || _shelfSel.Mode || _shelf.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>A choice's options in a little balloon above its chip.</summary>
    private void OpenShelfTray(FrameworkElement chip, List<(string text, Action go)> options)
    {
        bool same = _shelfTray?.Tag == chip;
        CloseShelfMenu();
        if (same) return;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (text, go) in options) row.Children.Add(ChipOf(text, () => { CloseShelfMenu(); go(); }));
        var tray = new Border
        {
            Child = row, Padding = new Thickness(5, 5, 0, 5), CornerRadius = new CornerRadius(11), Tag = chip,
            Background = ShelfGlass(), BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x48, ShelfColor.R, ShelfColor.G, ShelfColor.B)),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 3, BlurRadius = 14, Opacity = 0.4, Color = Colors.Black }
        };
        BlurShelfFiles(true);
        _shelfLayer.Children.Add(tray);
        _shelfTray = tray;
        tray.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var at = chip.TranslatePoint(new Point(0, 0), ShelfTab);
        Canvas.SetLeft(tray, Math.Clamp(at.X, 0, Math.Max(0, ShelfTab.ActualWidth - tray.DesiredSize.Width)));
        Canvas.SetTop(tray, at.Y - tray.DesiredSize.Height - 4);
        // it opens sideways from the chip, and its choices hop in one by one
        var wide = new ScaleTransform(0.3, 1);
        tray.RenderTransformOrigin = new Point(0, 1);
        tray.RenderTransform = wide;
        var time = TimeSpan.FromMilliseconds(Dur(200));
        wide.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, time) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        tray.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time));
        for (int i = 0; i < row.Children.Count; i++) Hop((FrameworkElement)row.Children[i], 60 + 55 * i, 8, 0.7, 300, 0.6);
    }

    private void CloseShelfTray()
    {
        if (_shelfTray == null) return;
        _shelfLayer.Children.Remove(_shelfTray);
        _shelfTray = null;
        if (_shelfMenu == null) BlurShelfFiles(false);
    }

    // ---- the result line ------------------------------------------------------------------------------------------------

    private void ShowShelfNote(string text, Action? undo, bool error = false, string? button = null)
    {
        _shelfUndo = undo;
        _shelfNoteUndo.Text = button ?? Loc.T("sa.undo");
        _shelfNoteText.Text = (error ? "" : "✓ ") + text;
        _shelfNoteText.ToolTip = text;
        _shelfNoteText.Foreground = new SolidColorBrush(error ? Color.FromRgb(0xFF, 0xA8, 0xA8) : ShelfColor);
        _shelfNoteUndo.Visibility = undo != null ? Visibility.Visible : Visibility.Collapsed;
        _shelfNote.Visibility = Visibility.Visible;
        ShelfHint.Visibility = Visibility.Hidden;
        _shelfNote.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Dur(160))));
        _shelfNoteTimer?.Stop();
        _shelfNoteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(undo != null ? 8 : 4) };
        _shelfNoteTimer.Tick += (_, _) => HideShelfNote();
        _shelfNoteTimer.Start();
    }

    private void HideShelfNote()
    {
        _shelfNoteTimer?.Stop();
        _shelfUndo = null;
        if (_shelfNote.Visibility != Visibility.Visible) return;
        _shelfNote.Visibility = Visibility.Collapsed;
        if (_shelfActs.Visibility != Visibility.Visible && _shelf.Count > 0) ShelfHint.Visibility = Visibility.Visible;
    }

    // ---- doing it --------------------------------------------------------------------------------------------------------

    private async void RunShelfAct(List<string> paths, string act, string? choice)
    {
        CloseShelfMenu();
        if (act == "path")
        {
            try { Clipboard.SetText(string.Join(Environment.NewLine, paths)); } catch { }
            ShowShelfNote(Loc.T("sa.done.path"), null);
            return;
        }
        if (act == "folder")
        {
            try { Process.Start("explorer.exe", $"/select,\"{paths[0]}\""); } catch { }
            return;
        }
        if (act == "rename")
        {
            StartShelfRename(paths[0]);
            return;
        }
        if (act == "remove")
        {
            RemoveFromShelf(paths);
            return;
        }
        ShowShelfNote(Loc.T("sa.working"), null);
        _shelfNoteTimer?.Stop();
        try
        {
            var made = await Task.Run(() => DoShelfAct(paths, act, choice));
            if (act == "rotate" && made.Count == 0)
            {
                // (turned in place: a file made here; the picture just redraws)
                foreach (var p in paths) _shelfShown.Remove(p);
                RenderShelf();
                ShowShelfNote(Loc.T("sa.done.rotate"), null);
                return;
            }
            int at = paths.Max(p => _shelf.IndexOf(p));
            foreach (var m in made)
            {
                _shelfMade.Add(m);
                _shelf.Remove(m);
                _shelf.Insert(Math.Clamp(++at, 0, _shelf.Count), m);
            }
            _shelfSel.Reset(); // (done with those files: selecting ends)
            SaveShelf();
            RenderShelf();
            SoundService.Play(Sfx.Done);
            ShowShelfNote(DoneText(act, choice, paths.Count, made), () => UndoShelfMade(made));
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ShowShelfNote(Loc.F("sa.fail", ex is IOException or UnauthorizedAccessException ? ex.Message : Loc.T("sa.fail.any")), null, error: true);
        }
    }

    private static string DoneText(string act, string? choice, int n, List<string> made) => act switch
    {
        "convert" => n > 1 ? Loc.F("sa.done.convert.n", n, choice!) : Loc.F("sa.done.convert", choice!),
        "resize" => n > 1 ? Loc.F("sa.done.resize.n", n, choice!) : Loc.F("sa.done.resize", choice!, SizeText(made[0])),
        "rotate" => Loc.T("sa.done.rotate"),
        "zip" => Loc.F("sa.done.zip", Path.GetFileName(made[0]), SizeText(made[0])),
        "extract" => Loc.F("sa.done.extract", Path.GetFileName(made[0])),
        _ => ""
    };

    private static string SizeText(string path)
    {
        try
        {
            double b = new FileInfo(path).Length;
            return b < 1024 * 1024 ? $"{Math.Max(1, b / 1024):0} KB" : $"{b / 1024 / 1024:0.#} MB";
        }
        catch (IOException) { return ""; }
    }

    private void UndoShelfMade(List<string> made)
    {
        foreach (var m in made)
        {
            try
            {
                if (Directory.Exists(m)) Directory.Delete(m, recursive: true);
                else if (File.Exists(m)) File.Delete(m);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Log(ex);
            }
            _shelf.Remove(m);
            _shelfMade.Remove(m);
        }
        SaveShelf();
        RenderShelf();
        ShowShelfNote(Loc.T("sa.undone"), null);
    }

    /// <summary>The work itself (off the UI thread). Returns the new files and folders; the originals are left alone.</summary>
    private List<string> DoShelfAct(List<string> paths, string act, string? choice)
    {
        var made = new List<string>();
        switch (act)
        {
            case "convert":
                foreach (var p in paths)
                    made.Add(choice == "WEBP" ? SaveWebp(p) : SavePicture(Decode(p), p, choice == "JPG" ? ".jpg" : ".png", null));
                break;
            case "resize":
                double k = double.Parse(choice!.TrimEnd('%')) / 100;
                foreach (var p in paths)
                {
                    var src = Decode(p);
                    var small = new TransformedBitmap(src, new ScaleTransform(k, k));
                    small.Freeze();
                    made.Add(SavePicture(small, p, null, $" ({choice})"));
                }
                break;
            case "rotate":
                foreach (var p in paths)
                {
                    var turned = new TransformedBitmap(Decode(p), new RotateTransform(90));
                    turned.Freeze();
                    if (_shelfMade.Contains(p)) WritePicture(turned, p);
                    else made.Add(SavePicture(turned, p, null, " " + Loc.T("sa.rotated")));
                }
                break;
            case "zip":
            {
                string first = paths[0].TrimEnd('\\', '/');
                string name = paths.Count == 1 ? Path.GetFileNameWithoutExtension(first) : Loc.T("sa.zipname");
                string zip = Unique(Path.Combine(Path.GetDirectoryName(first)!, name + ".zip"));
                using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                    foreach (var p in paths.Select(x => x.TrimEnd('\\', '/')))
                    {
                        if (File.Exists(p)) archive.CreateEntryFromFile(p, Path.GetFileName(p), CompressionLevel.Optimal);
                        else if (Directory.Exists(p))
                        {
                            string root = Path.GetDirectoryName(p)!;
                            foreach (var f in Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories))
                                archive.CreateEntryFromFile(f, Path.GetRelativePath(root, f).Replace('\\', '/'), CompressionLevel.Optimal);
                        }
                    }
                made.Add(zip);
                break;
            }
            case "extract":
            {
                string dir = Unique(Path.Combine(Path.GetDirectoryName(paths[0])!, Path.GetFileNameWithoutExtension(paths[0])));
                ZipFile.ExtractToDirectory(paths[0], dir);
                made.Add(dir);
                break;
            }
        }
        return made;
    }

    /// <summary>WEBP (Windows reads it but can't write it): with ImageSharp; a moving GIF stays moving.</summary>
    private static string SaveWebp(string original)
    {
        string path = Unique(Path.Combine(Path.GetDirectoryName(original)!, Path.GetFileNameWithoutExtension(original) + ".webp"));
        using var img = LoadForWebp(original);
        if (img.Frames.Count > 1)
        {
            // a moving GIF: its timing goes along (ImageSharp leaves the WEBP frames at 0 ms, played once: they'd look still)
            var gif = SixLabors.ImageSharp.MetadataExtensions.GetGifMetadata(img.Metadata);
            SixLabors.ImageSharp.MetadataExtensions.GetWebpMetadata(img.Metadata).RepeatCount = gif.RepeatCount; // (0 = forever, in both)
            foreach (var frame in img.Frames)
            {
                var from = SixLabors.ImageSharp.MetadataExtensions.GetGifMetadata(frame.Metadata);
                var to = SixLabors.ImageSharp.MetadataExtensions.GetWebpMetadata(frame.Metadata);
                to.FrameDelay = from.FrameDelay == 0 ? 100u : (uint)Math.Max(20, from.FrameDelay * 10); // (GIF counts hundredths of a second, WEBP milliseconds; 0 plays as 100 ms in browsers)
                to.BlendMethod = SixLabors.ImageSharp.Formats.Webp.WebpBlendMethod.Over;
                to.DisposalMethod = from.DisposalMethod == SixLabors.ImageSharp.Formats.Gif.GifDisposalMethod.RestoreToBackground
                    ? SixLabors.ImageSharp.Formats.Webp.WebpDisposalMethod.RestoreToBackground : SixLabors.ImageSharp.Formats.Webp.WebpDisposalMethod.DoNotDispose;
            }
        }
        string tmp = path + ".tmp";
        using (var f = File.Create(tmp)) img.Save(f, new SixLabors.ImageSharp.Formats.Webp.WebpEncoder { Quality = 90 });
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    /// <summary>A picture read whole (the file isn't kept open), any format Windows reads (WEBP through ImageSharp,
    ///     where Windows lacks its extension).</summary>
    private static BitmapSource Decode(string path)
    {
        using var s = Path.GetExtension(path).Equals(".webp", StringComparison.OrdinalIgnoreCase) ? WebpAsPng(path) : File.OpenRead(path);
        var frame = BitmapDecoder.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        bgra.Freeze();
        return bgra;
    }

    /// <summary>Saves beside the original, never over a file: "foto.jpg", "foto (50%).png", "foto (2).jpg"…</summary>
    private static string SavePicture(BitmapSource pic, string original, string? ext, string? suffix)
    {
        ext ??= Path.GetExtension(original).ToLowerInvariant() is ".jpg" or ".jpeg" ? ".jpg" : ".png";
        string path = Unique(Path.Combine(Path.GetDirectoryName(original)!, Path.GetFileNameWithoutExtension(original) + suffix + ext));
        WritePicture(pic, path);
        return path;
    }

    private static void WritePicture(BitmapSource pic, string path)
    {
        BitmapEncoder enc;
        if (Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg")
        {
            enc = new JpegBitmapEncoder { QualityLevel = 92 };
            pic = OnWhite(pic); // (JPG has no transparency: what was see-through turns white, not black)
        }
        else enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(pic));
        string tmp = path + ".tmp";
        using (var f = File.Create(tmp)) enc.Save(f);
        File.Move(tmp, path, overwrite: true);
    }

    // ImageSharp 3.1.12 has known holes in its TIFF reader and its colour-profile (ICC) parsing (fixed in 3.2.0, but
    // 3.2 and 4.x ask for a license key to build). So it only ever reads PNG, GIF and WEBP, without their metadata (the ICC
    // profile among it); everything else is read by Windows first and handed over as a plain PNG.
    // shortcut: until there's a license key for SixLabors.ImageSharp 3.2 or later; then update and this can read anything again
    private static readonly SixLabors.ImageSharp.Configuration SafeImages = new(
        new SixLabors.ImageSharp.Formats.Png.PngConfigurationModule(),
        new SixLabors.ImageSharp.Formats.Gif.GifConfigurationModule(),
        new SixLabors.ImageSharp.Formats.Webp.WebpConfigurationModule());

    private static SixLabors.ImageSharp.Formats.DecoderOptions SafeRead(bool keepMetadata) =>
        new() { Configuration = SafeImages, SkipMetadata = !keepMetadata };

    /// <summary>The picture for WEBP: a GIF as it is (its frames' timing is metadata it needs), anything else through Windows.</summary>
    private static SixLabors.ImageSharp.Image LoadForWebp(string path)
    {
        if (Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase))
            return SixLabors.ImageSharp.Image.Load(SafeRead(keepMetadata: true), path);
        var png = new MemoryStream();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(Decode(path)));
        enc.Save(png);
        png.Position = 0;
        return SixLabors.ImageSharp.Image.Load(SafeRead(keepMetadata: false), png);
    }

    private static Stream WebpAsPng(string path)
    {
        using var img = SixLabors.ImageSharp.Image.Load(SafeRead(keepMetadata: false), path);
        var png = new MemoryStream();
        img.Save(png, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        png.Position = 0;
        return png;
    }

    private static BitmapSource OnWhite(BitmapSource pic)
    {
        var src = pic.Format == PixelFormats.Bgra32 ? pic : new FormatConvertedBitmap(pic, PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        src.CopyPixels(px, stride, 0);
        for (int i = 0; i < px.Length; i += 4)
        {
            int a = px[i + 3];
            for (int c = 0; c < 3; c++) px[i + c] = (byte)((px[i + c] * a + 255 * (255 - a)) / 255);
            px[i + 3] = 255;
        }
        var flat = BitmapSource.Create(w, h, src.DpiX, src.DpiY, PixelFormats.Bgra32, null, px, stride);
        flat.Freeze();
        return flat;
    }

    private static string Unique(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        if (Directory.Exists(path)) (name, ext) = (Path.GetFileName(path), "");
        for (int i = 2; ; i++)
        {
            string p = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }

    // ---- renaming in place ----------------------------------------------------------------------------------------------

    private void StartShelfRename(string path)
    {
        if (!_shelfCards.TryGetValue(path, out var c)) return;
        var label = c.label;
        var stack = (Panel)label.Parent;
        string old = Path.GetFileName(path.TrimEnd('\\', '/'));
        var box = new TextBox
        {
            Text = old, FontSize = 10, Width = 70, Foreground = Brushes.White, CaretBrush = Brushes.White, Tag = "noselect",
            Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), BorderThickness = new Thickness(0), Padding = new Thickness(2, 1, 2, 1),
            Margin = label.Margin, TextAlignment = TextAlignment.Center
        };
        int idx = stack.Children.IndexOf(label);
        label.Visibility = Visibility.Collapsed;
        stack.Children.Insert(idx, box);
        bool done = false;
        void Finish(bool keep)
        {
            if (done) return;
            done = true;
            stack.Children.Remove(box);
            label.Visibility = Visibility.Visible;
            Keyboard.ClearFocus();
            if (_hwnd != IntPtr.Zero) Native.SetActivatable(_hwnd, false); // (back to never stealing focus)
            string name = box.Text.Trim();
            if (!keep || name.Length == 0 || name == old) return;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                ShowShelfNote(Loc.T("sa.badname"), null, error: true);
                return;
            }
            string trimmed = path.TrimEnd('\\', '/');
            string to = Path.Combine(Path.GetDirectoryName(trimmed)!, name);
            try
            {
                if (File.Exists(to) || Directory.Exists(to)) throw new IOException(Loc.T("sa.exists"));
                if (Directory.Exists(trimmed)) Directory.Move(trimmed, to); else File.Move(trimmed, to);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowShelfNote(Loc.F("sa.fail", ex.Message), null, error: true);
                return;
            }
            ReplaceOnShelf(path, to);
            ShowShelfNote(Loc.T("sa.done.rename"), () =>
            {
                try
                {
                    if (Directory.Exists(to)) Directory.Move(to, trimmed); else File.Move(to, trimmed);
                    ReplaceOnShelf(to, trimmed);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ShowShelfNote(Loc.F("sa.fail", ex.Message), null, error: true);
                }
            });
        }
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Finish(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { Finish(false); e.Handled = true; }
        };
        box.LostKeyboardFocus += (_, _) => Finish(true);
        Dispatcher.BeginInvoke(() =>
        {
            // Notchy never takes the keyboard on its own: for the box it does (as the chat's), and gives it back after
            if (_hwnd != IntPtr.Zero)
            {
                Native.SetActivatable(_hwnd, true);
                Native.FocusWindow(_hwnd); // (over Explorer, Activate alone is refused and the keys stay there)
            }
            Activate();
            box.Focus();
            Keyboard.Focus(box);
            int dot = Directory.Exists(path) ? -1 : old.LastIndexOf('.');
            box.Select(0, dot > 0 ? dot : old.Length); // (the name, not the extension)
        }, DispatcherPriority.Input);
    }

    private void ReplaceOnShelf(string from, string to)
    {
        int i = _shelf.IndexOf(from);
        if (i >= 0) _shelf[i] = to;
        _shelfShown.Remove(from);
        _shelfShown.Add(to); // (no pop-in: it's the same file)
        if (_shelfMade.Remove(from)) _shelfMade.Add(to);
        SaveShelf();
        RenderShelf();
    }
}
