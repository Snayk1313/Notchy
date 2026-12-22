using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace Notchy;

/// <summary>
/// The speller, ours: the words are checked on <see cref="Spelling"/>'s thread a moment after typing stops, and the red
/// wavy lines are drawn by us, only under the words on screen. WPF's own did both on the window's thread and made every
/// wrong word's suggestions on each check (up to 170 ms a pause in a note with names or English words in it).
/// </summary>
public sealed partial class NoteEditor
{
    /// <summary>One wrong word. In a note, From/To go along with the text as it's edited; in a .txt, At/Length are moved by the edits.</summary>
    private sealed class Wrong
    {
        public TextPointer? From, To;
        public int At, Length;
        public string Word = "";
        /// <summary>Where its wavy lines go, in the text's own place (null: to be measured; the text moved or this line was edited).</summary>
        public List<Rect>? Lines;
    }

    private bool _spellOn;
    private readonly Dictionary<Paragraph, (string Text, List<Wrong> Words)> _wrongLines = new();
    private List<Wrong> _wrongPlain = new();
    /// <summary>A line's text → its wrong words, in <see cref="_checkedTag"/> (lines not changed aren't checked again).</summary>
    private readonly Dictionary<string, List<(int At, int Length)>> _checked = new();
    private string _checkedTag = "";
    private int _checkedAge, _spellRun;
    private DispatcherTimer? _spellTimer;
    private readonly Squiggles _squiggles = new();
    private bool _squigglesSoon;

    private string SpellTag => _english ? "en-US" : "pt-BR";

    /// <summary>Windows' speller on the text (a .txt too big for it goes without).</summary>
    public void UseSpell(bool on)
    {
        on &= _spellReady && Box != null && _view == null && (_plain == null || _plain.Text.Length < 100_000);
        if (on == _spellOn) return;
        _spellOn = on;
        SpellAgain();
    }

    /// <summary>Everything checked anew (a new text, or the speller turned on or off).</summary>
    private void SpellAgain()
    {
        _spellRun++;
        _wrongLines.Clear();
        _wrongPlain = new();
        _squiggles.Show(new(), default);
        if (_spellOn) SpellNow();
    }

    /// <summary>The text changed: the lines on screen follow at once, the words are checked once typing stops for a moment.</summary>
    private void SpellEdited(TextChangedEventArgs e)
    {
        if (!_spellOn) return;
        _spellRun++;
        if (_plain != null)
            foreach (var c in e.Changes)
            {
                string text = _plain.Text;
                int start = c.Offset <= 0 ? 0 : text.LastIndexOf('\n', Math.Min(c.Offset, text.Length) - 1) + 1, end = text.IndexOf('\n', Math.Min(c.Offset + c.AddedLength, text.Length));
                if (end < 0) end = text.Length;
                foreach (var w in _wrongPlain)
                {
                    if (c.Offset >= w.At + w.Length) { if (w.At >= start) w.Lines = null; continue; }
                    if (c.Offset + c.RemovedLength <= w.At) w.At += c.AddedLength - c.RemovedLength;
                    else w.Length = 0; // (the edit is in the word)
                    if (w.At <= end) w.Lines = null; // (on the edited line: moved sideways)
                }
            }
        else
            foreach (var c in e.Changes)
                if (_rich!.Document.ContentStart.GetPositionAtOffset(c.Offset)?.Paragraph is { } p && _wrongLines.TryGetValue(p, out var line))
                    foreach (var w in line.Words) w.Lines = null;
        SquigglesSoon();
        if (_spellTimer == null)
        {
            _spellTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _spellTimer.Tick += (_, _) => { _spellTimer.Stop(); SpellNow(); };
        }
        _spellTimer.Stop();
        _spellTimer.Start();
    }

    private async void SpellNow()
    {
        if (!_spellOn || Box == null) return;
        string tag = SpellTag;
        if (tag != _checkedTag || Spelling.Age != _checkedAge)
        {
            // (another language, or a word ignored / added: nothing checked before still holds)
            _checked.Clear();
            (_checkedTag, _checkedAge) = (tag, Spelling.Age);
            _wrongLines.Clear();
        }
        var lines = new List<string>();
        var paragraphs = new List<Paragraph>();
        if (_rich != null)
        {
            foreach (var b in _rich.Document.Blocks)
                if (b is Paragraph p) { paragraphs.Add(p); lines.Add(Letters(p)); }
        }
        else lines.AddRange(_plain!.Text.Split('\n').Select(l => l.TrimEnd('\r')));
        var missing = lines.Where(l => !_checked.ContainsKey(l)).Distinct().ToList();
        int run = _spellRun;
        if (missing.Count > 0)
        {
            List<(int, int)>[] found;
            try { found = await Spelling.Check(missing, tag); }
            catch (Exception) { return; }
            if (tag != _checkedTag) return;
            for (int i = 0; i < missing.Count; i++) _checked[missing[i]] = found[i];
            if (run != _spellRun || !_spellOn) return; // (edited meanwhile: the next check uses these)
        }
        if (_rich != null)
        {
            var now = new HashSet<Paragraph>(paragraphs);
            foreach (var gone in _wrongLines.Keys.Where(p => !now.Contains(p)).ToList()) _wrongLines.Remove(gone);
            for (int i = 0; i < paragraphs.Count; i++)
            {
                var (p, text) = (paragraphs[i], lines[i]);
                if (_wrongLines.TryGetValue(p, out var had) && had.Text == text) continue;
                _wrongLines[p] = (text, _checked[text].Select(w => new Wrong { From = At(p, w.At), To = At(p, w.At + w.Length), Word = text.Substring(w.At, w.Length) }).ToList());
            }
        }
        else
        {
            var all = new List<Wrong>();
            int from = 0;
            foreach (string line in _plain!.Text.Split('\n'))
            {
                string text = line.TrimEnd('\r');
                foreach (var (at, length) in _checked[text]) all.Add(new Wrong { At = from + at, Length = length, Word = text.Substring(at, length) });
                from += line.Length + 1;
            }
            _wrongPlain = all;
        }
        SquigglesSoon();
    }

    /// <summary>The wrong word the caret is in (or just after).</summary>
    private Wrong? WrongAtCaret()
    {
        if (!_spellOn) return null;
        if (_rich != null)
        {
            var caret = _rich.CaretPosition;
            return caret.Paragraph is { } p && _wrongLines.TryGetValue(p, out var line)
                ? line.Words.FirstOrDefault(w => caret.CompareTo(w.From) >= 0 && caret.CompareTo(w.To) <= 0 && Still(w))
                : null;
        }
        int i = _plain?.CaretIndex ?? -1;
        return _wrongPlain.FirstOrDefault(w => w.Length > 0 && i >= w.At && i <= w.At + w.Length);
    }

    /// <summary>Is the word still there as it was checked (not typed into since)?</summary>
    private static bool Still(Wrong w) => w.From != null ? new TextRange(w.From, w.To).Text == w.Word : w.Length > 0;

    private void Correct(Wrong w, string with)
    {
        if (w.From != null) { new TextRange(w.From, w.To).Text = with; _rich!.CaretPosition = w.To!; }
        else { _plain!.Select(w.At, w.Length); _plain.SelectedText = with; _plain.CaretIndex = w.At + with.Length; }
    }

    // ---------------------------------------------------------------- the wavy lines

    private void SquigglesSoon()
    {
        if (_squigglesSoon) return;
        _squigglesSoon = true;
        Dispatcher.BeginInvoke(() => { _squigglesSoon = false; DrawSquiggles(); }, DispatcherPriority.Background);
    }

    /// <summary>The text scrolled: the lines go along at once, the ones that came on screen are drawn a moment later.</summary>
    private void SquigglesScrolled(bool moved)
    {
        if (!_spellOn || Box is not { } box) return;
        if (moved) Remeasure();
        _squiggles.Scroll(new Vector(box.HorizontalOffset, box.VerticalOffset));
        SquigglesSoon();
    }

    private void Remeasure()
    {
        foreach (var w in _wrongLines.Values.SelectMany(l => l.Words)) w.Lines = null;
        foreach (var w in _wrongPlain) w.Lines = null;
    }

    /// <summary>The wavy lines on screen; words not measured yet are measured a few milliseconds at a time (a page full of them never holds a key).</summary>
    private void DrawSquiggles()
    {
        if (!_spellOn || Box is not { } box) { _squiggles.Show(new(), default); return; }
        if (_squiggles.Parent == null) _layer.Children.Insert(0, _squiggles);
        // (the text ends above the search's capsule: so do the lines)
        _squiggles.Width = box.ActualWidth;
        _squiggles.Height = Math.Max(0, box.ActualHeight - box.Padding.Bottom);
        var by = new Vector(box.HorizontalOffset, box.VerticalOffset);
        var lines = new List<Rect>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool more = false;
        if (_rich != null)
        {
            _rich.UpdateLayout();
            if (!_rich.Document.ContentStart.HasValidLayout) return;
            var first = _rich.GetPositionFromPoint(new Point(4, 1), true)?.Paragraph;
            var last = _rich.GetPositionFromPoint(new Point(4, Math.Max(1, _rich.ActualHeight - 1)), true)?.Paragraph;
            for (Block? b = first ?? _rich.Document.Blocks.FirstBlock; b != null; b = b.NextBlock)
            {
                if (b is Paragraph p && _wrongLines.TryGetValue(p, out var line))
                    foreach (var w in line.Words)
                    {
                        if (w.Lines == null)
                        {
                            if (clock.ElapsedMilliseconds > 8) { more = true; continue; }
                            Rect a = w.From!.GetCharacterRect(LogicalDirection.Forward), z = w.To!.GetCharacterRect(LogicalDirection.Backward);
                            w.Lines = !Still(w) ? new() : Math.Abs(a.Top - z.Top) < 2 ? (z.Left > a.Left ? new() { new Rect(a.Left + by.X, a.Top + by.Y, z.Left - a.Left, a.Height) } : new())
                                : ByLine(Boxes(w.From, w.To)).Select(r => Rect.Offset(r, by)).ToList();
                        }
                        lines.AddRange(w.Lines);
                    }
                if (b == last) break;
            }
        }
        else
        {
            int top = _plain!.GetFirstVisibleLineIndex(), end = _plain.GetLastVisibleLineIndex();
            if (top >= 0 && end >= 0)
            {
                int from = _plain.GetCharacterIndexFromLineIndex(top), to = _plain.GetCharacterIndexFromLineIndex(end) + _plain.GetLineLength(end);
                foreach (var w in _wrongPlain)
                {
                    if (w.Length == 0 || w.At + w.Length <= from || w.At >= to) continue;
                    if (w.Lines == null)
                    {
                        if (clock.ElapsedMilliseconds > 8) { more = true; continue; }
                        w.Lines = ByLine(PlainBoxes(w.At, w.Length)).Select(r => Rect.Offset(r, by)).ToList();
                    }
                    lines.AddRange(w.Lines);
                }
            }
        }
        _squiggles.Show(lines, by);
        if (more) SquigglesSoon();
    }

    /// <summary>Every wavy line in one element, drawn under the letters' boxes (in the text's own place, its whole height).</summary>
    private sealed class Squiggles : FrameworkElement
    {
        private static readonly Pen Ink = MakeInk();
        private List<Rect> _lines = new();
        private Vector _by;

        public Squiggles() { IsHitTestVisible = false; ClipToBounds = true; }

        private static Pen MakeInk()
        {
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(0xF0, 0x4A, 0x55)), 1.1) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            return pen;
        }

        public int Count => _lines.Count;

        public void Show(List<Rect> lines, Vector by) { (_lines, _by) = (lines, by); InvalidateVisual(); }

        public void Scroll(Vector by) { if (by != _by) { _by = by; InvalidateVisual(); } }

        protected override void OnRender(DrawingContext dc)
        {
            if (_lines.Count == 0) return;
            var wave = new StreamGeometry();
            using (var g = wave.Open())
                foreach (var r in _lines)
                {
                    double y = r.Bottom - _by.Y - 1.5, x = r.Left - _by.X, end = r.Right - _by.X;
                    if (y < -4 || y > ActualHeight + 4) continue;
                    g.BeginFigure(new Point(x, y), false, false);
                    for (int i = 1; x + i * 2 <= end + 1; i++) g.LineTo(new Point(x + i * 2, y + (i % 2 == 1 ? 2 : 0)), true, true);
                }
            wave.Freeze();
            dc.DrawGeometry(null, Ink, wave);
        }
    }

    internal bool TestSpellOn => _spellOn;
    internal bool TestWrong(string word) => _rich != null ? _wrongLines.Values.Any(l => l.Words.Any(w => w.Word == word && Still(w))) : _wrongPlain.Any(w => w.Word == word && w.Length > 0);
    internal int TestSquiggles => _squiggles.Count;
    internal bool TestCorrect(string with) { if (WrongAtCaret() is not { } w) return false; Correct(w, with); return true; }
}
