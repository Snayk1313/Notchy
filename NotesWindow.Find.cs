using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// One search for everything: the list shows, under each note, the lines it was found in; a click on one opens the note there.
/// In the note, a small capsule over the text goes from one match to the next (Ctrl+F opens it with its own field, Ctrl+H to replace).
/// </summary>
public sealed partial class NotesWindow
{
    private readonly TextBlock _searchInfo = new() { FontSize = 11, Foreground = T2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), RenderTransform = new TranslateTransform() };
    private readonly TranslateTransform _findAt = new();
    private readonly ScaleTransform _findSize = new(1, 1);
    private readonly RotateTransform _findTurn = new();
    private Border _searchClear = null!, _searchWrap = null!, _findWrap = null!, _findMore = null!;
    private DockPanel _findRow = null!;
    private FootRoom _findField = null!;
    /// <summary>What's in the capsule came from the list's search: it closes with it.</summary>
    private bool _findFromList;
    private bool _findQuiet, _findTop, _searchNone;
    private string _findNone = "", _findSwapped = "";

    // ---------------------------------------------------------------- the pieces

    private (Border Bar, Grid Replace, TextBox Find, TextBox With, TextBlock Info) BuildFind(Grid page)
    {
        var find = Box(Loc.T("notes.find"), out _findWrap, "");
        _findWrap.Margin = new Thickness(2, 0, 4, 0);
        _findField = new FootRoom(_findWrap);
        var info = new TextBlock { FontSize = 11.5, Foreground = T2, Margin = new Thickness(5, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center, RenderTransform = new TranslateTransform() };
        _findMore = Btn("\uE76C", null, Loc.T("notes.replace1") + " (Ctrl+H)", () => ShowReplace(!Shown(_replacePart)), hover: true);
        _findMore.Child.RenderTransformOrigin = new Point(0.5, 0.5);
        _findMore.Child.RenderTransform = _findTurn;
        _findRow = new DockPanel
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                Btn("\uE721", null, Loc.T("notes.find.change") + " (Ctrl+F)", () => { if (!_findField.Open) ShowFind(false); else { _findField.Show(false); if (find.IsKeyboardFocusWithin) GoText(); } }, hover: true),
                _findField, info,
                Btn("\uE70E", null, Loc.T("notes.findprev") + " (Shift+Enter)", () => StepFind(-1), hover: true),
                Btn("\uE70D", null, Loc.T("notes.findnext") + " (Enter)", () => StepFind(1), hover: true),
                _findMore, Btn("\uE711", null, Loc.T("notes.find.close") + " (Esc)", CloseFind, hover: true),
            },
        };
        foreach (var b in _findRow.Children.OfType<KeyButton>()) b.Margin = new Thickness(0);

        var with = Box(Loc.T("notes.replace"), out var withWrap, "");
        withWrap.Margin = new Thickness(2, 5, 4, 1);
        var one = Btn("", Loc.T("notes.replace1"), "", ReplaceNext, hover: true);
        var all = Btn("", Loc.T("notes.replaceall"), "", ReplaceAll, hover: true);
        one.Margin = all.Margin = new Thickness(0, 5, 2, 1);
        Grid.SetColumn(one, 1);
        Grid.SetColumn(all, 2);
        var replace = new Grid
        {
            Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, ClipToBounds = true, Width = 0,
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } },
            Children = { withWrap, one, all },
        };
        // (as wide as the line above, which is the one that grows)
        _findRow.SizeChanged += (_, e) => replace.Width = e.NewSize.Width;

        var back = new Border
        {
            CornerRadius = new CornerRadius(16), Background = Frozen(Color.FromArgb(0xFA, 0x21, 0x18, 0x2B)), BorderBrush = Tint(Accent, 0x4D), BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 7, Direction = 270, Opacity = 0.45, Color = Colors.Black },
        };
        var bar = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 8, 8, 14), Visibility = Visibility.Collapsed, RenderTransform = _findAt,
            Child = new Grid { RenderTransform = _findSize, RenderTransformOrigin = new Point(0.5, 1), Children = { back, new StackPanel { Margin = new Thickness(5), Children = { _findRow, replace } } } },
        };
        Panel.SetZIndex(bar, 5);
        Grid.SetRow(bar, 3);
        page.Children.Add(bar);
        page.SizeChanged += (_, _) => FitFind(page.ActualWidth);

        find.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; StepFind(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); } };
        with.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; ReplaceNext(); } };
        find.GotKeyboardFocus += (_, _) => _editor?.SeekFromCaret();
        find.TextChanged += (_, _) => { if (_findQuiet) return; _findFromList = false; Seek(); };
        return (bar, replace, find, with, info);
    }

    /// <summary>A small window: the field gives way, the buttons don't.</summary>
    private void FitFind(double page) => _findWrap.Width = Math.Clamp(page - 262, 60, 190);

    /// <summary>The list's field: how many notes were found, and an "x" to clear.</summary>
    private void SetupSearch(Border wrap)
    {
        _searchWrap = wrap;
        wrap.RenderTransform = new TranslateTransform();
        var ink = new SolidColorBrush(Colors.Transparent);
        _searchClear = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(6), Background = ink, Child = Glyph("\uE711", 8, T2), Margin = new Thickness(6, -2, -4, -2), Cursor = Cursors.Hand, Visibility = Visibility.Collapsed };
        SetTip(_searchClear, Loc.T("notes.search.clear") + " (Esc)");
        _searchClear.MouseEnter += (_, _) => ink.Color = Color.FromArgb(0x22, 255, 255, 255);
        _searchClear.MouseLeave += (_, _) => ink.Color = Colors.Transparent;
        _searchClear.MouseLeftButtonUp += (_, e) => { e.Handled = true; _search.Text = ""; _search.Focus(); };
        var dock = (DockPanel)wrap.Child;
        foreach (var e in new FrameworkElement[] { _searchInfo, _searchClear })
        {
            DockPanel.SetDock(e, Dock.Right);
            dock.Children.Insert(0, e);
        }
    }

    // ---------------------------------------------------------------- the capsule

    private void OpenFind(bool field)
    {
        PlaceFind();
        FitFind(((FrameworkElement)_findBar.Parent).ActualWidth);
        if (field) _findField.Show(true);
        if (Shown(_findBar)) return;
        if (!field) _findField.Show(false);
        bool from = _findBar.Visibility != Visibility.Visible;
        _findBar.Tag = null;
        _findBar.Visibility = Visibility.Visible;
        _findBar.IsHitTestVisible = true;
        _findBar.BeginAnimation(OpacityProperty, new DoubleAnimation(from ? 0 : _findBar.Opacity, 1, TimeSpan.FromMilliseconds(140)));
        _findAt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from ? _findTop ? -26 : 26 : _findAt.Y, 0, TimeSpan.FromMilliseconds(340)) { EasingFunction = NotesMotion.Spring });
        var grow = new DoubleAnimation(from ? 0.9 : _findSize.ScaleX, 1, TimeSpan.FromMilliseconds(340)) { EasingFunction = NotesMotion.Spring };
        _findSize.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        _findSize.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    /// <summary>At the bottom of the note; on top while Claude's answer is in it, and above the "deleted" notice.</summary>
    private void PlaceFind()
    {
        _findTop = _cardIn != null;
        _findBar.VerticalAlignment = _findTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        var to = new Thickness(8, 8, 8, _gone is { IsHitTestVisible: true } ? 66 : 14);
        if (_findBar.Margin == to) return;
        if (_findBar.IsVisible) _findBar.BeginAnimation(MarginProperty, new ThicknessAnimation(to, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        _findBar.Margin = to;
    }

    /// <summary>Ctrl+F, or Ctrl+H to replace too: with the field, already on what is selected.</summary>
    private void ShowFind(bool replace)
    {
        OpenFind(field: true);
        _findMore.Visibility = _file?.ReadOnly == true ? Visibility.Collapsed : Visibility.Visible;
        if (replace != Shown(_replacePart)) ShowReplace(replace, focus: false);
        _findBox.Focus();
        _editor?.SeekFromCaret();
        if (_editor?.SelectedText is { Length: > 0 and < 80 } sel && !sel.Contains('\n') && sel != _findBox.Text) _findBox.Text = sel;
        else Seek();
        _findBox.SelectAll();
    }

    private void ShowReplace(bool on, bool focus = true)
    {
        on &= _file?.ReadOnly != true;
        bool had = Shown(_replacePart);
        if (on) _findField.Show(true);
        _findTurn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(on ? 90 : 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = NotesMotion.Spring });
        if (on != had) Reveal(_replacePart, on);
        if (on && !had) for (int i = 0; i < _replacePart.Children.Count; i++) NotesMotion.Pop((FrameworkElement)_replacePart.Children[i], 0.8, 60 + i * 50, fade: true);
        if (!focus) return;
        if (on) _replaceBox.Focus();
        else if (_replacePart.IsKeyboardFocusWithin) _findBox.Focus();
        Seek(); // (what would be replaced: accents count)
    }

    /// <summary>Esc or the "x": back to the text, with what was found selected.</summary>
    private void CloseFind()
    {
        _editor?.SelectHit();
        HideFind();
        _editor?.Focus();
    }

    private void HideFind()
    {
        _findFromList = false;
        _findNone = _findSwapped = "";
        _editor?.MarkAll("");
        MarkFound();
        if (!Shown(_findBar)) return;
        _findBar.Tag = "closing";
        _findBar.IsHitTestVisible = false;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(150));
        fade.Completed += (_, _) =>
        {
            if (_findBar.Tag is not "closing") return;
            _findBar.Tag = _replacePart.Tag = null;
            _findBar.Visibility = _replacePart.Visibility = Visibility.Collapsed;
            _findTurn.BeginAnimation(RotateTransform.AngleProperty, null);
            _replacePart.BeginAnimation(HeightProperty, null);
            _replacePart.BeginAnimation(OpacityProperty, null);
        };
        _findBar.BeginAnimation(OpacityProperty, fade);
        _findAt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(_findTop ? -14 : 14, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
    }

    // ---------------------------------------------------------------- finding

    /// <summary>What's in the field, from the caret on.</summary>
    private void Seek()
    {
        if (_editor is not { } ed) return;
        _findSwapped = "";
        ed.MarkAll(_findBox.Text, exact: Shown(_replacePart));
        ed.SeekHit();
        ShowHits();
        if (ed.HitCount > 0 || _findBox.Text.Length == 0) _findNone = "";
        else if (_findNone.Length == 0) { _findNone = _findBox.Text; Shake(_findWrap); }
    }

    /// <summary>Enter, F3 and the arrows (Shift: back).</summary>
    private void StepFind(int by)
    {
        if (_editor is not { } ed) return;
        if (!Shown(_findBar))
        {
            if (_findBox.Text.Length == 0) { ShowFind(false); return; }
            OpenFind(field: false);
            Seek();
            return;
        }
        _findSwapped = "";
        if (ed.HitCount == 0) { if (_findBox.Text.Length > 0) Shake(_findWrap); return; }
        ed.GoHit(ed.HitAt + by);
        ShowHits(by);
    }

    private void ReplaceNext()
    {
        _findSwapped = "";
        if (_editor?.ReplaceHit(_replaceBox.Text) == false) Shake(_findWrap);
        ShowHits();
    }

    private void ReplaceAll()
    {
        int n = _editor?.ReplaceAll(_replaceBox.Text) ?? 0;
        _findSwapped = n == 0 ? "" : n == 1 ? Loc.T("notes.replaced1") : Loc.F("notes.replaced", n);
        if (n == 0) Shake(_findWrap);
        ShowHits();
    }

    /// <summary>
    /// The list's search in the open note: the capsule comes when it has it (at a line picked in the list, or at the first match) and goes
    /// when it hasn't. Without a search in the list, a capsule left open looks for the same in this note.
    /// </summary>
    private void FindHere(int? line = null)
    {
        if (_editor is not { } ed) return;
        string q = _search.Text.Trim();
        if (q.Length == 0)
        {
            if (_findFromList) HideFind();
            else if (Shown(_findBar)) { if (_file?.ReadOnly == true) ShowReplace(false, focus: false); Seek(); }
            return;
        }
        if (line != null && Shown(_findBar)) { if (Shown(_replacePart)) ShowReplace(false, focus: false); _findField.Show(false); }
        ed.MarkAll(q, exact: Shown(_findBar) && Shown(_replacePart));
        if (ed.HitCount == 0) { HideFind(); return; }
        _findQuiet = true;
        _findBox.Text = q;
        _findQuiet = false;
        _findFromList = true;
        _findNone = _findSwapped = "";
        _findMore.Visibility = _file?.ReadOnly == true ? Visibility.Collapsed : Visibility.Visible;
        OpenFind(field: false);
        ed.GoHit(line is { } n ? ed.HitOnLine(n) : 0);
        ShowHits();
    }

    /// <summary>"2 de 5": the number rolls the way it goes.</summary>
    private void ShowHits(int by = 1)
    {
        if (_editor is not { } ed) return;
        MarkFound();
        string at = (ed.HitAt + 1).ToString("N0", Loc.Culture), all = ed.HitCount.ToString("N0", Loc.Culture);
        if (_findSwapped.Length > 0) Roll(_findInfo, _findSwapped, "", by);
        else if (_findBox.Text.Length == 0) Roll(_findInfo, "", "", by);
        else if (ed.HitCount == 0) Roll(_findInfo, Loc.T("notes.notfound"), "", by);
        else if (ed.HitAt < 0) Roll(_findInfo, all, all, by);
        else Roll(_findInfo, Loc.F("notes.hits", at, all), at, by);
    }

    /// <summary>New words come in from below (or above), with their start in bold.</summary>
    private static void Roll(TextBlock t, string text, string bold, int by = 1)
    {
        if (t.Tag as string == text) return;
        t.Tag = text;
        t.Inlines.Clear();
        if (bold.Length > 0) t.Inlines.Add(new Run(bold) { FontWeight = FontWeights.SemiBold, Foreground = FootInk });
        t.Inlines.Add(new Run(text[bold.Length..]));
        t.RenderTransform.BeginAnimation(TranslateTransform.YProperty, NotesMotion.Later(7 * by, 0, 240, 0));
        t.BeginAnimation(OpacityProperty, NotesMotion.Later(0, 1, 200, 0));
    }

    /// <summary>"No": nothing found.</summary>
    private static void Shake(FrameworkElement e)
    {
        if (e.RenderTransform is not TranslateTransform { IsFrozen: false } at) e.RenderTransform = at = new TranslateTransform();
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(360) };
        foreach (var (x, when) in new[] { (-5.0, 0.2), (4, 0.5), (-2, 0.78), (0, 1) }) a.KeyFrames.Add(new EasingDoubleKeyFrame(x, KeyTime.FromPercent(when), new SineEase { EasingMode = EasingMode.EaseInOut }));
        at.BeginAnimation(TranslateTransform.XProperty, a);
    }

    // ---------------------------------------------------------------- the list: where it was found

    private const int FoundEach = 5;

    private string _query = "";
    private readonly Dictionary<string, NotesStore.Found?> _found = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, FoundLines> _lines = new(StringComparer.OrdinalIgnoreCase), _linesBefore = new(StringComparer.OrdinalIgnoreCase);
    private int? _findLine;

    /// <summary>In its name or in its text (the open one's as it is now, saved or not).</summary>
    private bool Matches(NoteEntry e, byte[] q) => NotesStore.Has(e, q) || OpenText(e.Path) is { } text && NotesStore.In(NotesStore.Fold(text), q);

    private string? OpenText(string path) => _file != null && Same(path, _file.Path) && _editor is { CanReturn: true } ed ? ed.Text : null;

    /// <summary>The lines of a note it's in: only asked for the ones drawn.</summary>
    private NotesStore.Found? FoundIn(string path)
    {
        if (_query.Length == 0) return null;
        if (_found.TryGetValue(path, out var found)) return found;
        string? text = OpenText(path) ?? NotesStore.Read(path);
        return _found[path] = text == null ? null : NotesStore.Look(text, _query, path.EndsWith(".md", StringComparison.OrdinalIgnoreCase), FoundEach);
    }

    // ---- a big folder: the list draws what's seen and a little more, the rest as it scrolls

    /// <summary>A step: a screenful (with what was found under each, a note is much taller).</summary>
    private int RowsStep => _query.Length > 0 ? 10 : 30;
    private int _most = 30, _fit, _hidden, _folded;
    private bool _moreSoon;

    /// <summary>As many of these as still fit in what the list draws now.</summary>
    private IEnumerable<T> Fit<T>(IEnumerable<T> rows)
    {
        foreach (var r in rows)
        {
            if (_fit-- <= 0) yield break;
            yield return r;
        }
    }

    /// <summary>(Its offset set again: told to go "to the end", it would stay at the end as rows come, and all of them would.)</summary>
    private void MoreRows()
    {
        if (_hidden == 0 || _moreSoon || _listScroll.VerticalOffset + _listScroll.ViewportHeight < _listScroll.ExtentHeight - 500) return;
        _moreSoon = true;
        Dispatcher.InvokeAsync(() => { _moreSoon = false; _listScroll.ScrollToVerticalOffset(_listScroll.VerticalOffset); _most += RowsStep; RenderList(); }, DispatcherPriority.Background);
    }

    /// <summary>More of a big folder was read meanwhile.</summary>
    private void NotesFilled() => Dispatcher.BeginInvoke(() => { if (IsVisible) RenderList(); }, DispatcherPriority.Background);

    private IEnumerable<Border> WithLines(string path, Border row)
    {
        yield return row;
        if (_lines.ContainsKey(path) || FoundIn(path) is not { Lines.Count: > 0 } found) yield break;
        var ink = NoteTags.Of(path)?.Ink ?? Accent;
        string says = _query + "\n" + ink + string.Join("\n", found.Lines);
        if (!_linesBefore.TryGetValue(path, out var lines) || lines.Says != says)
            lines = new FoundLines(says, path, _query, found.Lines, ink, arrives: lines == null, n => OpenAt(path, n));
        yield return _lines[path] = lines;
    }

    private void OpenAt(string path, int line)
    {
        if (_file != null && Same(path, _file.Path)) { FindHere(line); return; }
        _findLine = line;
        OpenFile(path);
    }

    /// <summary>A note was opened: once it's laid out, the search goes on in it.</summary>
    private void FindSoon()
    {
        var ed = _editor;
        int? line = _findLine;
        _findLine = null;
        if (_search.Text.Trim().Length == 0 && !Shown(_findBar)) return;
        Dispatcher.InvokeAsync(() => { if (ed == _editor) FindHere(line); }, DispatcherPriority.Loaded);
    }

    /// <summary>In the list, the line the capsule is at.</summary>
    private void MarkFound()
    {
        int line = _editor is { HitLine: >= 0 } ed && _file != null && _query.Length > 0 && _findBox.Text == _query ? ed.HitLine : -1;
        foreach (var (path, lines) in _lines) lines.On(line >= 0 && Same(path, _file!.Path) ? line : -1);
    }

    private void ShowFoundCount(int n)
    {
        bool any = _query.Length > 0;
        _searchClear.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        string many = n.ToString("N0", Loc.Culture), still = NotesStore.Filling ? "…" : ""; // (a big folder still being read)
        if (!any || n == 0) Roll(_searchInfo, "", "");
        else Roll(_searchInfo, (n == 1 ? Loc.T("notes.found1") : Loc.F("notes.found", many)) + still, many);
        bool none = any && n == 0 && still.Length == 0;
        if (none && !_searchNone) Shake(_searchWrap);
        _searchNone = none;
    }

    private static Border FoundBadge(int n)
    {
        var badge = new Border
        {
            CornerRadius = new CornerRadius(7), Background = Tint(Accent, 0x2B), Padding = new Thickness(6, 0.5, 6, 1.5), Margin = new Thickness(6, -1, 0, -1), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = n.ToString(Loc.Culture), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = FootInk },
        };
        DockPanel.SetDock(badge, Dock.Right);
        return badge;
    }

    /// <summary>
    /// One line of text with every <paramref name="q"/> on a soft pill, which can wipe in from the left. Drawn in one piece:
    /// an element for each word found took seconds with a letter that is everywhere.
    /// </summary>
    private sealed class LitText : FrameworkElement
    {
        private static readonly DependencyProperty WipeProperty = DependencyProperty.Register("Wipe", typeof(double), typeof(LitText), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly Brush Under = Tint(Accent, 0x66);
        private readonly string _text;
        private readonly double _size;
        private readonly FontWeight _weight;
        private readonly List<(int At, int Length)> _lit;
        private Brush _ink;
        private FormattedText? _shape;

        public LitText(string text, string q, double size, FontWeight weight, Brush ink, double? wait = null)
        {
            (_text, _size, _weight, _ink) = (text, size, weight, ink);
            _lit = NotesStore.Every(text, q).Take(4).ToList(); // (a letter that is everywhere: enough to see it)
            if (wait is { } later) BeginAnimation(WipeProperty, NotesMotion.Later(0, 1, 380, later));
        }

        public Brush Ink { set { if (_ink == value) return; _ink = value; _shape = null; InvalidateVisual(); } }

        private FormattedText Shape(double width)
        {
            if (_shape == null)
            {
                _shape = new FormattedText(_text, Loc.Culture, FlowDirection.LeftToRight, new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, _weight, FontStretches.Normal), _size, _ink, VisualTreeHelper.GetDpi(this).PixelsPerDip)
                { Trimming = TextTrimming.CharacterEllipsis, MaxLineCount = 1 };
                foreach (var (at, length) in _lit) { _shape.SetFontWeight(FontWeights.SemiBold, at, length); _shape.SetForegroundBrush(Brushes.White, at, length); }
            }
            _shape.MaxTextWidth = double.IsInfinity(width) ? 0 : Math.Max(1, width); // (0: no end)
            return _shape;
        }

        protected override Size MeasureOverride(Size room)
        {
            var s = Shape(room.Width);
            return new(Math.Min(room.Width, s.Width), s.Height);
        }

        protected override void OnRender(DrawingContext dc)
        {
            var s = Shape(ActualWidth + 0.5);
            double wipe = (double)GetValue(WipeProperty);
            foreach (var (at, length) in _lit)
            {
                if (s.BuildHighlightGeometry(new Point(), at, length) is not { Bounds: { IsEmpty: false, Width: > 0 } r }) break; // (cut off by the "…")
                dc.DrawRoundedRectangle(Under, null, new Rect(r.X - 1.5, r.Y, (r.Width + 3) * wipe, r.Height), 4, 4);
            }
            dc.DrawText(s, new Point());
        }
    }

    /// <summary>The lines of a note the search is in, under it: a soft box glides to the one under the mouse and rests on the one the note is at.</summary>
    private sealed class FoundLines : Border
    {
        internal readonly string Says;
        private readonly StackPanel _rows = new();
        private readonly Border _glow;
        private readonly TranslateTransform _glowAt = new();
        private readonly List<int> _at = new();
        private KeyButton? _on;
        private bool _lit;

        public FoundLines(string says, string path, string q, List<(int N, string Text)> lines, Color ink, bool arrives, Action<int> open)
        {
            Says = says;
            Tag = path + "|"; // (its own place in the list, for the sliding)
            Margin = new Thickness(14, 2, 0, 6);
            Padding = new Thickness(7, 0, 0, 0);
            BorderThickness = new Thickness(1, 0, 0, 0);
            BorderBrush = Tint(ink, 0x55);
            _glow = new Border { CornerRadius = new CornerRadius(7), Background = Tint(ink, 0x2E), Opacity = 0, VerticalAlignment = VerticalAlignment.Top, RenderTransform = _glowAt, IsHitTestVisible = false };
            Child = new Grid { Children = { _glow, _rows } };
            foreach (var (n, text) in lines)
            {
                int i = _rows.Children.Count;
                var words = new LitText(text, q, 11.5, FontWeights.Normal, T2, arrives ? i * 35 : null);
                var row = new KeyButton { Padding = new Thickness(7, 4, 7, 4), CornerRadius = new CornerRadius(7), Background = Clear, Cursor = Cursors.Hand, Child = words, Tag = path };
                AutomationProperties.SetName(row, text);
                row.MouseEnter += (_, _) => Glow(row);
                row.MouseLeftButtonUp += (_, e) => { e.Handled = true; open(n); };
                _rows.Children.Add(row);
                _at.Add(n);
                if (!arrives) continue;
                var slide = new TranslateTransform();
                row.RenderTransform = slide;
                slide.BeginAnimation(TranslateTransform.YProperty, NotesMotion.Later(-6, 0, 280, i * 35));
                row.BeginAnimation(OpacityProperty, NotesMotion.Later(0, 1, 220, i * 35));
            }
            MouseLeave += (_, _) => Glow(_on);
        }

        public void On(int line)
        {
            int i = line < 0 ? -1 : _at.IndexOf(line);
            var on = i < 0 ? null : (KeyButton)_rows.Children[i];
            if (on == _on) return;
            if (_on != null) ((LitText)_on.Child).Ink = T2;
            _on = on;
            if (on != null) ((LitText)on.Child).Ink = T1;
            if (!IsMouseOver) Glow(on);
        }

        private void Glow(KeyButton? to)
        {
            if (to != null)
            {
                _rows.UpdateLayout();
                double y = VisualTreeHelper.GetOffset(to).Y;
                _glow.Height = to.ActualHeight;
                _glowAt.BeginAnimation(TranslateTransform.YProperty, _lit ? new DoubleAnimation(y, TimeSpan.FromMilliseconds(260)) { EasingFunction = NotesMotion.Spring } : null);
                _glowAt.Y = y;
            }
            _lit = to != null;
            _glow.BeginAnimation(OpacityProperty, new DoubleAnimation(_lit ? 1 : 0, TimeSpan.FromMilliseconds(150)));
        }

#if DEBUG
        internal IEnumerable<KeyButton> TestRows => _rows.Children.OfType<KeyButton>();
        internal int TestOn => _on == null ? -1 : _rows.Children.IndexOf(_on);
#endif
    }

#if DEBUG
    internal int TestMost => _most;
    internal Border TestCapsule => _findBar;
    internal bool TestFindOpen => Shown(_findBar);
    internal bool TestReplaceOpen => Shown(_replacePart);
    internal bool TestFieldOpen => _findField.Open;
    internal string TestSearchInfo => _searchInfo.Tag as string ?? "";
    /// <summary>The lines under each note: "Festa: a | b; Ideias: c".</summary>
    internal string TestFoundLines => string.Join("; ", _list.Children.OfType<FoundLines>().Select(f => System.IO.Path.GetFileNameWithoutExtension(((string)f.Tag).TrimEnd('|')) + ": " + string.Join(" | ", f.TestRows.Select(AutomationProperties.GetName))));
    internal void TestPickFound(string path, int i) => KeyButton.Click(_list.Children.OfType<FoundLines>().First(f => Same((string)f.Tag, path + "|")).TestRows.ElementAt(i));
    internal int TestFoundOn(string path) => _list.Children.OfType<FoundLines>().FirstOrDefault(f => Same((string)f.Tag, path + "|"))?.TestOn ?? -9;
    internal void TestStep(int by) => StepFind(by);
    internal void TestShowFind(bool replace) => ShowFind(replace);
    internal void TestReplaceOne(string with) { _replaceBox.Text = with; ReplaceNext(); }
    internal string TestFindText { get => _findBox.Text; set => _findBox.Text = value; }
#endif
}
