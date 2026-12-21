using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace Notchy;

/// <summary>Text grabbed from the screen for Notchy Chat.</summary>
/// <param name="Editable">Text of a whole editable field (message box, input...): Replace rewrites the field.</param>
/// <param name="Field">That field, to put the focus back in it.</param>
/// <param name="Ocr">Read from the screen image (the app doesn't expose its text); Drop* = where the eyes were dropped.</param>
/// <param name="Edit">A classic Win32 text box (Notepad...): read and replaced with its own messages, no clipboard.</param>
/// <param name="SelStart">Selected range in <paramref name="Edit"/> (-1 = the whole box).</param>
public sealed record CapturedText(string Text, string App, IntPtr Window, bool FromSelection, bool Editable = false,
    AutomationElement? Field = null, bool Ocr = false, int DropX = 0, int DropY = 0,
    IntPtr Edit = default, int SelStart = -1, int SelEnd = -1)
{
    /// <summary>Where the text is on screen (device pixels, one box per line when known): the eyes' marker.</summary>
    public System.Windows.Rect[] Lines { get; init; } = Array.Empty<System.Windows.Rect>();
}

/// <summary>
/// Reads text from whatever is under a screen point using Windows UI Automation (the accessibility
/// API): the current selection first, then the paragraph/field under the point. Nothing is typed or
/// copied in the target app, so it is safe in terminals too.
/// </summary>
public static class ScreenContext
{
    private const int MaxChars = 8000;

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Native.POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

    public static IntPtr RootWindowAt(int x, int y)
    {
        IntPtr h = WindowFromPoint(new Native.POINT { X = x, Y = y });
        return h == IntPtr.Zero ? IntPtr.Zero : GetAncestor(h, 2 /* GA_ROOT */);
    }

    public static IntPtr RootWindowAtWindow(IntPtr hwnd) => hwnd == IntPtr.Zero ? IntPtr.Zero : GetAncestor(hwnd, 2 /* GA_ROOT */);

    public static string AppName(IntPtr hwnd)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out int pid);
            using var p = Process.GetProcessById(pid);
            try
            {
                var desc = p.MainModule?.FileVersionInfo.FileDescription;
                if (!string.IsNullOrWhiteSpace(desc)) return desc!;
            }
            catch
            {
                // access denied for some processes
            }
            return p.ProcessName;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// UI Automation first (exact text, selections); if the app doesn't expose its text (e.g. WhatsApp),
    /// read it with the Windows built-in OCR around the point. Runs off the UI thread.
    /// </summary>
    /// <param name="preview">While the eyes are dragged: no second try (the next look asks again), OCR only if <paramref name="ocr"/>.</param>
    public static async Task<CapturedText?> TextAtAsync(int x, int y, bool preview = false, bool ocr = true)
    {
        var viaUia = await AskApp(RootWindowAt(x, y), () => TextAt(x, y));
        // (Chromium/Firefox give their text: nothing from them here means an empty spot, and reading the screen image
        // there marked whatever text was nearby while the eyes rested)
        if (preview && (viaUia != null || !ocr || BuildsTreeLazily(RootWindowAt(x, y)))) return viaUia;
        if (viaUia == null && !preview && BuildsTreeLazily(RootWindowAt(x, y)))
        {
            // the first question woke its accessibility tree up: ask again once it is built
            await Task.Delay(350);
            viaUia = await AskApp(RootWindowAt(x, y), () => TextAt(x, y));
        }
        if (viaUia != null) return viaUia;
        try
        {
            var (read, lines) = await OcrAroundAsync(x, y);
            if (!string.IsNullOrWhiteSpace(read))
            {
                IntPtr root = RootWindowAt(x, y);
                // Apps that hide their text (WhatsApp...) keep the message box at the bottom of the window:
                // text dropped there is treated as that box, so Replace can click into it and paste.
                bool likelyMessageBox = false;
                if (GetWindowRect(root, out RECT wr) && wr.Bottom > wr.Top)
                    likelyMessageBox = y >= wr.Bottom - Math.Max(110, (wr.Bottom - wr.Top) * 0.22);
                return new CapturedText(Clip(read!), AppName(root), root, false, likelyMessageBox, null, true, x, y) { Lines = lines };
            }
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
        return null;
    }

    // Chromium (Discord, the Claude app, Edge...) and Firefox build their accessibility tree only once something asks
    // for it (and drop it again after a while unused): the first question finds nothing. (The eyes' marker asks while
    // they are dragged, so the tree is usually ready by the drop.)
    private static bool BuildsTreeLazily(IntPtr root)
    {
        if (root == IntPtr.Zero) return false;
        var sb = new System.Text.StringBuilder(64);
        GetClassName(root, sb, sb.Capacity);
        string cls = sb.ToString();
        return cls.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal) || cls == "MozillaWindowClass";
    }

    private static CapturedText? TextAt(int x, int y)
    {
        IntPtr root = RootWindowAt(x, y);
        string app = AppName(root);

        // classic Win32 text box (Notepad, old dialogs...): UI Automation sees it as an empty pane
        IntPtr hit = WindowFromPoint(new Native.POINT { X = x, Y = y });
        if (IsWin32Edit(hit))
            return FromWin32Edit(hit, app, root, preferSelection: true) is { } w && GetWindowRect(hit, out RECT er)
                ? w with { Lines = new[] { new System.Windows.Rect(er.Left, er.Top, er.Right - er.Left, er.Bottom - er.Top) } } : null;

        try
        {
            var pt = new System.Windows.Point(x, y);
            var el = AutomationElement.FromPoint(pt);
            if (el == null) return null;

            var walker = TreeWalker.ControlViewWalker;

            // 0) dropped on a text box you can type in (Discord / WhatsApp message box...)?
            //    The point usually hits a text piece inside it, so look a few levels up.
            CapturedText? FromBox(AutomationElement editBox)
            {
                string? sel = null, all = null;
                TextPatternRange[]? selRanges = null;
                TextPattern? boxText = null;
                if (editBox.TryGetCurrentPattern(TextPattern.Pattern, out object btp))
                {
                    boxText = (TextPattern)btp;
                    try { selRanges = boxText.GetSelection(); sel = string.Join("\n", selRanges.Select(r => r.GetText(MaxChars))).Trim(); } catch { }
                    try { all = boxText.DocumentRange.GetText(MaxChars).Trim(); } catch { }
                }
                if (string.IsNullOrEmpty(all) && editBox.TryGetCurrentPattern(ValuePattern.Pattern, out object bvp))
                    all = (((ValuePattern)bvp).Current.Value ?? "").Trim();
                if (!string.IsNullOrEmpty(sel) && sel!.Length > 1 && sel != all)
                    return new CapturedText(Clip(sel), app, root, true, true, editBox) { Lines = BoxesOf(selRanges, editBox) };
                if (!string.IsNullOrEmpty(all) && all!.Length > 1)
                    return new CapturedText(Clip(all!), app, root, false, true, editBox) { Lines = BoxesOf(boxText == null ? null : new[] { boxText.DocumentRange }, editBox) };
                return null;
            }
            AutomationElement? editBox = el;
            bool boxFound = false;
            for (int i = 0; editBox != null && i < 6; i++)
            {
                if (IsEditable(editBox))
                {
                    boxFound = true;
                    if (FromBox(editBox) is { } t) return t;
                    break;
                }
                editBox = walker.GetParent(editBox);
            }
            // Chromium apps (Discord...) sometimes answer the point with a piece that doesn't lead up to the box
            // around it: an editable box of this window whose area holds the point is the one you dropped on
            // (only in those: it goes through every element of the window, and in a big app such as Premiere, with every
            // clip and button, that kept the app busy answering, frozen until Notchy closed)
            if (!boxFound && root != IntPtr.Zero && BuildsTreeLazily(root))
            {
                var edits = AutomationElement.FromHandle(root).FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
                foreach (AutomationElement editable in edits)
                {
                    var area = editable.Current.BoundingRectangle;
                    if (area.IsEmpty || !area.Contains(pt) || !IsEditable(editable)) continue;
                    if (FromBox(editable) is { } t) return t;
                    break;
                }
            }

            // 1) selection / paragraph from the nearest element that exposes text
            AutomationElement? cur = el;
            // (deep: in Discord, the space around a message's text sits far below the page, which has the text; stopping
            // short left the message's own label, name and time included)
            for (int i = 0; cur != null && i < 30; i++)
            {
                if (cur.TryGetCurrentPattern(TextPattern.Pattern, out object p))
                {
                    var tp = (TextPattern)p;
                    try
                    {
                        var selRanges = tp.GetSelection();
                        string sel = string.Join("\n", selRanges.Select(r => r.GetText(MaxChars))).Trim();
                        if (sel.Length > 1) return new CapturedText(Clip(sel), app, root, true) { Lines = BoxesOf(selRanges, cur) };
                    }
                    catch
                    {
                        // some providers don't support selection
                    }
                    // an editable box (Discord / WhatsApp message box, inputs...): take its whole text
                    if (IsEditable(cur))
                    {
                        try
                        {
                            string all = tp.DocumentRange.GetText(MaxChars).Trim();
                            if (all.Length > 1) return new CapturedText(Clip(all), app, root, false, true, cur) { Lines = BoxesOf(new[] { tp.DocumentRange }, cur) };
                        }
                        catch
                        {
                            // fall back to the paragraph
                        }
                    }
                    try
                    {
                        var (para, lines) = BlockAt(tp, pt, el);
                        if (para.Length > 1) return new CapturedText(Clip(para), app, root, false) { Lines = lines };
                        // a Chromium/Firefox page with nothing readable right here: its other answers (the whole
                        // message's label, name and time included) would only mark the wrong thing
                        if (BuildsTreeLazily(root)) return null;
                    }
                    catch
                    {
                        // ignore
                    }
                    break;
                }
                cur = walker.GetParent(cur);
            }

            // 2) value of an input field (a document's value is its address: Zen gave "chrome://browser/...")
            if (el.Current.ControlType != ControlType.Document && el.TryGetCurrentPattern(ValuePattern.Pattern, out object vp))
            {
                var value = ((ValuePattern)vp).Current;
                string v = value.Value ?? "";
                if (v.Trim().Length > 1) return new CapturedText(Clip(v.Trim()), app, root, false, !value.IsReadOnly, el) { Lines = BoxesOf(null, el) };
            }

            // 3) text elements: the element itself, or the text pieces inside it (chat bubbles, cards...)
            string title = "";
            try { title = AutomationElement.FromHandle(root).Current.Name ?? ""; } catch { }
            string name = (el.Current.Name ?? "").Trim();
            var type = el.Current.ControlType;
            bool texty = type == ControlType.Text || type == ControlType.ListItem || type == ControlType.Hyperlink ||
                         type == ControlType.DataItem || type == ControlType.TreeItem;
            if (texty && name.Length > 2 && name != title) return new CapturedText(Clip(name), app, root, false) { Lines = BoxesOf(null, el) };

            var box = el.Current.BoundingRectangle;
            if (box.IsEmpty || box.Width * box.Height > 900 * 500) return null; // whole window: too broad, let OCR decide
            var inner = el.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
            var pieces = inner.Cast<AutomationElement>().Take(40)
                .Select(e => (e.Current.Name ?? "").Trim())
                .Where(t => t.Length > 0 && t != title)
                .Distinct()
                .ToList();
            string joined = string.Join("\n", pieces).Trim();
            if (joined.Length > 2 && joined.Length < MaxChars) return new CapturedText(joined, app, root, false) { Lines = new[] { box } };
        }
        catch
        {
            // the target app doesn't support UI Automation
        }
        return null;
    }

    private static readonly string ObjectChar = ((char)0xFFFC).ToString();

    // U+FFFC = "object replacement" (emoji / image placeholders that Chromium apps put in their text)
    /// <summary>A text box you can type in (not a read-only document or label).</summary>
    private static bool IsEditable(AutomationElement el)
    {
        try
        {
            // only real text boxes (a web page "Document" also has a value, but you can't type in it)
            if (el.Current.ControlType != ControlType.Edit) return false;
            if (el.TryGetCurrentPattern(ValuePattern.Pattern, out object vp)) return !((ValuePattern)vp).Current.IsReadOnly;
            return el.Current.IsKeyboardFocusable;
        }
        catch
        {
            return false;
        }
    }

    private static string Clip(string s)
    {
        s = s.Replace(ObjectChar, "").Trim();
        return s.Length > MaxChars ? s[..MaxChars] : s;
    }

    /// <summary>
    /// The paragraph under the point, grown over the paragraphs right above/below it that belong with it: Chromium
    /// makes every line of a message with line breaks (Shift+Enter in Discord) its own paragraph, so only one line
    /// came. Stops at a gap, a different indent, a name/time line, a heading or another list item. Text that sits off
    /// to the side (hidden screen-reader text, in Discord between the name line and the message) is stepped over and
    /// left out of both the text and the marker. On a name/time line, it is the message under it.
    /// </summary>
    internal static System.Text.StringBuilder? BlockTrace; // debug: --diagblock

    internal static (string text, System.Windows.Rect[] lines) BlockAt(TextPattern tp, System.Windows.Point pt, AutomationElement? under = null)
    {
        // the paragraph at the point; but Chromium's "text at this point" can jump to hidden text nearby (over a Discord
        // message's name line it gave the screen-reader text): it must lie in the text piece under the point, else
        // that piece's paragraph is taken (from its first letter: the piece itself can be part of a line, or many)
        TextPatternRange? piece = null;
        try
        {
            if (under != null && under.Current.ControlType == ControlType.Text && under.Current.BoundingRectangle.Contains(pt))
                piece = tp.RangeFromChild(under);
        }
        catch { }
        var start = tp.RangeFromPoint(pt);
        start.ExpandToEnclosingUnit(TextUnit.Paragraph);
        if (piece != null && !Inside(start, piece))
        {
            start = piece.Clone();
            start.MoveEndpointByRange(TextPatternRangeEndpoint.End, start, TextPatternRangeEndpoint.Start);
            start.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, 1);
            start.ExpandToEnclosingUnit(TextUnit.Paragraph);
        }
        string startText = start.GetText(MaxChars).Trim();
        var startBoxes = Connected(LineBoxes(start), pt);
        BlockTrace?.AppendLine($"start=\"{(startText.Length > 40 ? startText[..40] : startText)}\" rects={string.Join(" ; ", startBoxes)}");
        // nothing readable right here (the space between lines, a message's padding...): Chromium answers with some
        // text further away, which lit up for a moment while the eyes moved
        if (startBoxes.Length == 0 || !OnALine(startBoxes, pt))
            return ("", Array.Empty<System.Windows.Rect>());
        var item = ItemOf(start);
        // a name/time line: Discord gives the name and the time as pieces of their own, so look at the whole line
        var headerBoxes = startBoxes;
        bool onHeader = LooksLikeHeader(startText, startBoxes);
        if (!onHeader && piece != null)
        {
            var pieceBoxes = LineBoxes(piece);
            if (pieceBoxes.Length > 0 && LooksLikeHeader(piece.GetText(200), pieceBoxes))
            {
                onHeader = true;
                headerBoxes = pieceBoxes;
            }
        }
        if (onHeader) startBoxes = headerBoxes;

        var above = new System.Collections.Generic.List<string>();
        var below = new System.Collections.Generic.List<string>();
        var boxes = onHeader ? new System.Collections.Generic.List<System.Windows.Rect>() : startBoxes.ToList();
        System.Windows.Rect top = startBoxes.OrderBy(r => r.Top).First(), bottom = startBoxes.OrderBy(r => r.Bottom).Last();
        double left = startBoxes.Min(r => r.Left), right = startBoxes.Max(r => r.Right);
        int length = startText.Length;
        for (int dir = onHeader ? 1 : -1; dir <= 1; dir += 2)
        {
            var edge = start;
            for (int i = 0, aside = 0; i < 24 && length < MaxChars; i++)
            {
                var next = edge.Clone();
                if (next.Move(TextUnit.Paragraph, dir) == 0) break;
                next.ExpandToEnclosingUnit(TextUnit.Paragraph);
                if (next.CompareEndpoints(TextPatternRangeEndpoint.Start, edge, TextPatternRangeEndpoint.Start) == 0) break;
                edge = next;
                string text = next.GetText(MaxChars).Trim();
                if (text.Length == 0) break; // a blank line ends the block
                var r = LineBoxes(next);
                if (r.Length > 0) r = Connected(r, Center(r.OrderByDescending(b => b.Width).First()));
                BlockTrace?.AppendLine($"dir={dir} next=\"{(text.Length > 40 ? text[..40] : text)}\" rects={string.Join(" ; ", r)}");
                double lineH = r.Length > 0 ? r.Max(b => b.Height) : 0;
                if (r.Length == 0 || r.All(b => b.Left > right + lineH || b.Right < left - lineH) ||
                    (onHeader && boxes.Count == 0 && r.All(b => b.Bottom <= bottom.Bottom + 2)))
                {
                    if (++aside > 8) break;
                    continue; // hidden, off to the side, or the rest of the name/time line: not part of what you see here
                }
                bool joins = onHeader && boxes.Count == 0
                    // the first line under a name line: right below it, starting where the name starts
                    ? r[0].Top >= bottom.Bottom - 4 && r[0].Top - bottom.Bottom < lineH && Math.Abs(r[0].Left - left) < lineH * 1.5
                    : SameBlock(dir > 0 ? bottom : top, dir > 0 ? r[0] : r[^1]) &&
                      !LooksLikeHeader(text, r) && !IsHeading(next);
                if (!joins || !SameItem(item, ItemOf(next))) break;
                (dir > 0 ? below : above).Add(text);
                boxes.AddRange(r);
                length += text.Length;
                if (dir > 0) bottom = r.OrderBy(b => b.Bottom).Last();
                else top = r.OrderBy(b => b.Top).First();
                left = Math.Min(left, r.Min(b => b.Left));
                right = Math.Max(right, r.Max(b => b.Right));
            }
        }
        if (onHeader && boxes.Count == 0) return (startText, startBoxes); // a name line with nothing under it
        above.Reverse();
        var parts = above.Concat(onHeader ? Array.Empty<string>() : new[] { startText }).Concat(below);
        string all = string.Join("\n", parts);
        return (all.Length > MaxChars ? all[..MaxChars] : all, boxes.Distinct().OrderBy(b => b.Top).ThenBy(b => b.Left).ToArray());
    }

    private static System.Windows.Point Center(System.Windows.Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// <summary>The point is on one of the lines (a few px of slack above/below, a bit more past its end).</summary>
    internal static bool OnALine(System.Windows.Rect[] boxes, System.Windows.Point pt) => boxes.Any(b =>
    {
        double dx = pt.X < b.Left ? b.Left - pt.X : pt.X > b.Right ? pt.X - b.Right : 0;
        double dy = pt.Y < b.Top ? b.Top - pt.Y : pt.Y > b.Bottom ? pt.Y - b.Bottom : 0;
        return dy <= 6 && dx <= b.Height * 1.5;
    });

    private static bool Inside(TextPatternRange r, TextPatternRange piece)
    {
        try
        {
            return r.CompareEndpoints(TextPatternRangeEndpoint.Start, piece, TextPatternRangeEndpoint.End) < 0 &&
                   r.CompareEndpoints(TextPatternRangeEndpoint.End, piece, TextPatternRangeEndpoint.Start) > 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// Only the boxes that join up with the one under <paramref name="pt"/> (line after line, piece after piece):
    /// Discord keeps hidden text for screen readers inside a message, and its boxes lit up spots with no text.
    /// </summary>
    internal static System.Windows.Rect[] Connected(System.Windows.Rect[] boxes, System.Windows.Point pt)
    {
        if (boxes.Length < 2) return boxes;
        int seed = 0;
        double best = double.MaxValue;
        for (int i = 0; i < boxes.Length; i++)
        {
            var b = boxes[i];
            double dx = pt.X < b.Left ? b.Left - pt.X : pt.X > b.Right ? pt.X - b.Right : 0;
            double dy = pt.Y < b.Top ? b.Top - pt.Y : pt.Y > b.Bottom ? pt.Y - b.Bottom : 0;
            if (dx * dx + dy * dy < best) { best = dx * dx + dy * dy; seed = i; }
        }
        static bool Touch(System.Windows.Rect a, System.Windows.Rect b)
        {
            double h = Math.Max(a.Height, b.Height);
            double vgap = Math.Max(a.Top, b.Top) - Math.Min(a.Bottom, b.Bottom); // < 0: they share rows
            double hgap = Math.Max(a.Left, b.Left) - Math.Min(a.Right, b.Right); // < 0: they share columns
            return vgap < h * 0.6 && hgap < h * 1.5;
        }
        var keep = new bool[boxes.Length];
        keep[seed] = true;
        for (bool grew = true; grew;)
        {
            grew = false;
            for (int i = 0; i < boxes.Length; i++)
            {
                if (keep[i]) continue;
                for (int j = 0; j < boxes.Length; j++)
                    if (keep[j] && Touch(boxes[i], boxes[j])) { keep[i] = grew = true; break; }
            }
        }
        return boxes.Where((_, i) => keep[i]).ToArray();
    }

    /// <summary>
    /// A chat message's name/time line ("Dash  Hoje às 17:02"): short, has a time, and mixes text sizes on its row
    /// (the time is smaller than the name). A message line that only mentions a time has one size.
    /// </summary>
    internal static bool LooksLikeHeader(string text, System.Windows.Rect[] boxes)
    {
        text = text.Trim();
        if (text.Length == 0 || text.Length > 80 || boxes.Length < 2 ||
            !System.Text.RegularExpressions.Regex.IsMatch(text, @"\d{1,2}[:h]\d{2}")) return false;
        var row = boxes.Where(b => Math.Abs((b.Top + b.Bottom) / 2 - (boxes[0].Top + boxes[0].Bottom) / 2) < boxes[0].Height * 0.6).ToArray();
        return row.Length >= 2 && row.Max(b => b.Height) > row.Min(b => b.Height) * 1.12;
    }

    /// <summary>
    /// The line boxes of <paramref name="ranges"/> inside <paramref name="el"/> (a long box only shows its visible
    /// lines; capped so a huge page stays cheap), or <paramref name="el"/>'s own box when the app gives none.
    /// </summary>
    private static System.Windows.Rect[] BoxesOf(TextPatternRange[]? ranges, AutomationElement el)
    {
        var area = System.Windows.Rect.Empty;
        try { area = el.Current.BoundingRectangle; } catch { }
        var boxes = Array.Empty<System.Windows.Rect>();
        try
        {
            if (ranges != null)
                boxes = ranges.SelectMany(LineBoxes)
                    .Select(b => area.IsEmpty ? b : System.Windows.Rect.Intersect(b, area))
                    .Where(b => !b.IsEmpty && b.Width > 2).Take(80).ToArray();
        }
        catch { }
        return boxes.Length > 0 || area.IsEmpty ? boxes : new[] { area };
    }

    // (a paragraph's line break comes as a 1 px box at the start of the next line: it made every gap look closed;
    // and a box taller than any line is a whole panel, as Discord answers between messages)
    private static System.Windows.Rect[] LineBoxes(TextPatternRange r) => r.GetBoundingRectangles().Where(b => b.Width > 2 && b.Height < 160).ToArray();

    /// <summary>
    /// The element holding the range's first character: the range's own enclosing element takes in its line break,
    /// so it was the whole page.
    /// </summary>
    private static AutomationElement? StartElement(TextPatternRange range)
    {
        var r = range.Clone();
        r.MoveEndpointByRange(TextPatternRangeEndpoint.End, r, TextPatternRangeEndpoint.Start);
        r.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, 1);
        return r.GetEnclosingElement();
    }

    /// <summary>Two lines of one block: no gap between them (a new paragraph has one) and the same indent.</summary>
    internal static bool SameBlock(System.Windows.Rect a, System.Windows.Rect b)
    {
        double lineH = Math.Max(a.Height, b.Height);
        double gap = b.Top >= a.Top ? b.Top - a.Bottom : a.Top - b.Bottom;
        return gap < lineH * 0.5 && Math.Abs(a.Left - b.Left) < lineH;
    }

    // UIA_AriaRolePropertyId: the managed UI Automation client has no field for it
    private static readonly AutomationProperty? AriaRoleProp = AutomationProperty.LookupById(30101);

    private static string AriaRole(AutomationElement el)
    {
        try { return AriaRoleProp == null ? "" : el.GetCurrentPropertyValue(AriaRoleProp) as string ?? ""; } catch { return ""; }
    }

    private static bool IsHeading(TextPatternRange range)
    {
        try
        {
            var walker = TreeWalker.ControlViewWalker;
            var el = StartElement(range);
            for (int i = 0; el != null && i < 3; i++)
            {
                var c = el.Current;
                if (c.ControlType == ControlType.Document) return false;
                if (c.ControlType == ControlType.Header || c.ControlType == ControlType.HeaderItem ||
                    AriaRole(el).StartsWith("heading", StringComparison.OrdinalIgnoreCase))
                    return true;
                el = walker.GetParent(el);
            }
        }
        catch { }
        return false;
    }

    /// <summary>The list item / article (a chat message, a feed post...) the range is in, if any.</summary>
    private static AutomationElement? ItemOf(TextPatternRange range)
    {
        try
        {
            var walker = TreeWalker.ControlViewWalker;
            var el = StartElement(range);
            for (int i = 0; el != null && i < 8; i++)
            {
                var c = el.Current;
                if (c.ControlType == ControlType.Document) return null;
                if (c.ControlType == ControlType.ListItem || c.ControlType == ControlType.DataItem ||
                    string.Equals(AriaRole(el), "article", StringComparison.OrdinalIgnoreCase))
                    return el;
                el = walker.GetParent(el);
            }
        }
        catch { }
        return null;
    }

    private static bool SameItem(AutomationElement? a, AutomationElement? b)
    {
        if (a == null || b == null) return a == b;
        try { return Automation.Compare(a, b); } catch { return false; }
    }

    // ------------------------------------------------------------------ OCR fallback

    /// <summary>Reads the paragraph under (x, y) with Windows.Media.Ocr (offline, built into Windows).</summary>
    private static async Task<(string? text, System.Windows.Rect[] lines)> OcrAroundAsync(int x, int y)
    {
        var none = (default(string), Array.Empty<System.Windows.Rect>());
        var engine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages()
                     ?? Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));
        if (engine == null) return none;

        var screen = System.Windows.Forms.SystemInformation.VirtualScreen;
        int left = x - 450, right = x + 450, top = y - 180, bottom = y + 180;
        if (GetWindowRect(RootWindowAt(x, y), out RECT wr) && wr.Right > wr.Left)
        {
            // the whole width of the window under the point: a fixed box around it cut lines at its edges ("ute")
            left = Math.Max(wr.Left, x - 900);
            right = Math.Min(wr.Right, x + 900);
            top = Math.Max(wr.Top, y - 300);
            bottom = Math.Min(wr.Bottom, y + 300);
        }
        left = Math.Max(left, screen.Left);
        top = Math.Max(top, screen.Top);
        int w = Math.Min(right, screen.Right) - left, h = Math.Min(bottom, screen.Bottom) - top;
        if (w < 40 || h < 20) return none;

        using var bmp = new System.Drawing.Bitmap(w, h);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
            g.CopyFromScreen(left, top, 0, 0, bmp.Size);

        using var ms = new System.IO.MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        using var ras = System.IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(ms);
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras);
        using var soft = await decoder.GetSoftwareBitmapAsync();
        var result = await engine.RecognizeAsync(soft);

        var lines = result.Lines
            .Select(l =>
            {
                double lx = l.Words.Min(wd => wd.BoundingRect.X), ly = l.Words.Min(wd => wd.BoundingRect.Y);
                double rx = l.Words.Max(wd => wd.BoundingRect.X + wd.BoundingRect.Width);
                double by = l.Words.Max(wd => wd.BoundingRect.Y + wd.BoundingRect.Height);
                return (text: l.Text, box: new System.Windows.Rect(lx, ly, rx - lx, by - ly));
            })
            .OrderBy(l => l.box.Top)
            .ToList();
        var (from, to) = ParagraphAround(lines.Select(l => l.box).ToList(), x - left, y - top);
        if (from < 0) return none;
        var taken = lines.Skip(from).Take(to - from + 1).ToList();
        return (string.Join("\n", taken.Select(l => l.text)).Trim(),
                taken.Select(l => new System.Windows.Rect(l.box.X + left, l.box.Y + top, l.box.Width, l.box.Height)).ToArray());
    }

    /// <summary>
    /// The OCR lines (sorted top to bottom) of the paragraph at (px, py): the line under it or the closest one,
    /// grown over the lines right above/below that start where it starts (or share its centre, for centred text).
    /// A message's name/time line starts elsewhere, so it stays out. (-1, -1) when nothing is near.
    /// </summary>
    internal static (int from, int to) ParagraphAround(System.Collections.Generic.IReadOnlyList<System.Windows.Rect> lines, double px, double py)
    {
        int hit = -1;
        double best = 80 * 80;
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            double dx = px < l.Left ? l.Left - px : px > l.Right ? px - l.Right : 0;
            double dy = py < l.Top ? l.Top - py : py > l.Bottom ? py - l.Bottom : 0;
            double d = dx * dx + dy * dy * 4;
            if (d <= best) { best = d; hit = i; }
        }
        if (hit < 0) return (-1, -1);

        static bool Near(System.Windows.Rect a, System.Windows.Rect b)
        {
            double lineH = Math.Max(a.Height, b.Height);
            double gap = b.Top > a.Bottom ? b.Top - a.Bottom : a.Top - b.Bottom;
            bool aligned = Math.Abs(a.Left - b.Left) < lineH * 1.5 ||
                           Math.Abs((a.Left + a.Right) - (b.Left + b.Right)) / 2 < lineH * 1.5;
            return gap < lineH * 0.9 && aligned;
        }
        int from = hit, to = hit;
        while (from > 0 && Near(lines[from], lines[from - 1])) from--;
        while (to < lines.Count - 1 && Near(lines[to], lines[to + 1])) to++;
        return (from, to);
    }

#if DEBUG
    static ScreenContext()
    {
        static System.Windows.Rect R(double l, double t, double w, double h) => new(l, t, w, h);
        // Discord: the time sits after the name, the message starts under the name: the time stays out
        var chat = new[] { R(100, 0, 90, 12), R(48, 16, 560, 20), R(48, 38, 300, 20) };
        Debug.Assert(ParagraphAround(chat, 60, 45) == (1, 2), "OCR: the name/time line joined the message");
        // a wrapped paragraph comes whole, from any of its lines
        var para = new[] { R(48, 0, 600, 20), R(48, 24, 600, 20), R(48, 48, 200, 20) };
        Debug.Assert(ParagraphAround(para, 60, 2) == (0, 2), "OCR: a wrapped paragraph came cut");
        // two paragraphs a blank line apart stay apart
        var two = new[] { R(48, 0, 600, 20), R(48, 40, 600, 20) };
        Debug.Assert(ParagraphAround(two, 60, 45) == (1, 1), "OCR: two paragraphs were joined");
        // nothing near the point
        Debug.Assert(ParagraphAround(two, 900, 400) == (-1, -1), "OCR: took a line far from the point");
        // Chromium lines of one message (no gap, same indent) vs. the next message / a new paragraph
        Debug.Assert(SameBlock(R(248, 243, 596, 44), R(248, 288, 570, 22)), "UIA: lines of one message were split");
        Debug.Assert(!SameBlock(R(248, 288, 570, 22), R(248, 381, 43, 21)), "UIA: the next message was joined");
        // a hidden screen-reader piece far from the message is left out; the message's lines stay
        var withStray = new[] { R(248, 249, 596, 22), R(248, 271, 197, 22), R(700, 180, 90, 18) };
        Debug.Assert(Connected(withStray, new System.Windows.Point(300, 260)).Length == 2, "UIA: a box away from the text was marked");
        // name + smaller time = header; a message line that mentions a time is not
        Debug.Assert(LooksLikeHeader("DashOntem às 17:02", new[] { R(40, 210, 42, 22), R(90, 214, 72, 17) }), "header not seen");
        Debug.Assert(!LooksLikeHeader("a reunião é às 15:30", new[] { R(40, 210, 160, 22) }), "a line with a time taken for a header");
        // between messages (13 px above the name line) nothing is marked; on a line, or just past its end, it is
        Debug.Assert(!OnALine(new[] { R(620, 258, 112, 20) }, new System.Windows.Point(700, 245)), "marked text from the gap between messages");
        Debug.Assert(OnALine(new[] { R(491, 280, 600, 27) }, new System.Windows.Point(1110, 290)), "the end of a line was not taken");
        Debug.Assert(!LooksLikeHeader("vamos 15:30 com @Dash", new[] { R(40, 210, 100, 22), R(142, 210, 50, 22) }), "a line with a mention taken for a header");
    }
#endif

    // ------------------------------------------------------------------ selection of the app you were using

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

    public static IntPtr ForegroundWindow() => GetForegroundWindow();

    private static readonly string[] Terminals =
    {
        "WindowsTerminal", "cmd", "powershell", "pwsh", "conhost", "OpenConsole", "wezterm-gui", "alacritty",
        "mintty", "Hyper", "Tabby", "kitty", "putty", "wsl", "ubuntu", "bash", "WindowsTerminalPreview"
    };

    public static bool IsTerminal(IntPtr hwnd)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out int pid);
            using var p = Process.GetProcessById(pid);
            return Terminals.Any(t => string.Equals(t, p.ProcessName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return true; // unknown: play safe, no Ctrl+C
        }
    }

    // UI Automation has no time limit of its own: an app that doesn't answer (Premiere, a busy editor) held the
    // question forever, so the eyes' marker waited on it for good (nothing marked anywhere) and Notchy couldn't close.
    private const int AskLimitMs = 2000;
    private static int _unanswered;
    private static Task? _stuck;
    private static IntPtr _stuckRoot;

#if DEBUG
    internal static string AppAt(int x, int y) => $"{AppName(RootWindowAt(x, y))} ({RootWindowAt(x, y)})";
#endif

    /// <summary>A question to an app still unanswered (Notchy closes without waiting for it).</summary>
    public static bool Unanswered => Volatile.Read(ref _unanswered) > 0;

    /// <summary>Asks <paramref name="root"/>'s app through UI Automation, giving up after <see cref="AskLimitMs"/> (no answer =
    ///     null). While an earlier question to the same window is still waiting, it isn't asked again.</summary>
    private static async Task<CapturedText?> AskApp(IntPtr root, Func<CapturedText?> ask)
    {
        if (root != IntPtr.Zero && root == _stuckRoot && _stuck is { IsCompleted: false }) return null;
        Interlocked.Increment(ref _unanswered);
        var question = Task.Run(() =>
        {
            try { return ask(); }
            finally { Interlocked.Decrement(ref _unanswered); }
        });
        if (await Task.WhenAny(question, Task.Delay(AskLimitMs)) == question) return await question;
        _stuck = question;
        _stuckRoot = root;
        _ = question.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // (its late error goes nowhere)
        App.Log(new TimeoutException($"{AppName(root)} não respondeu à leitura de texto em {AskLimitMs} ms"));
        return null;
    }

    /// <summary>The selected text of the focused control, via UI Automation (no keys sent).</summary>
    public static Task<CapturedText?> FocusedSelectionAsync(IntPtr window) => AskApp(window, () =>
    {
        // classic Win32 text box with the keyboard focus: its own selection, no Ctrl+C needed
        IntPtr focus = FocusedChild(window);
        if (IsWin32Edit(focus))
        {
            var t = FromWin32Edit(focus, AppName(window), window, preferSelection: true);
            return t is { FromSelection: true } ? t : null;
        }
        try
        {
            var el = AutomationElement.FocusedElement;
            if (el == null || el.Current.ProcessId == Environment.ProcessId) return null; // that's Notchy's own text box
            var walker = TreeWalker.ControlViewWalker;
            for (int i = 0; el != null && i < 10; i++)
            {
                if (el.TryGetCurrentPattern(TextPattern.Pattern, out object p))
                {
                    string sel = string.Join("\n", ((TextPattern)p).GetSelection().Select(r => r.GetText(MaxChars))).Trim();
                    if (sel.Length > 1) return new CapturedText(Clip(sel), AppName(window), window, true);
                    return null;
                }
                el = walker.GetParent(el);
            }
        }
        catch
        {
            // ignore
        }
        return (CapturedText?)null;
    });

    /// <summary>
    /// Copies the selection of <paramref name="window"/> with Ctrl+C and gives the clipboard back afterwards.
    /// Never used on terminals (Ctrl+C would interrupt them). Must run on the UI thread.
    /// </summary>
    public static async Task<CapturedText?> SelectionViaCopyAsync(IntPtr window)
    {
        if (window == IntPtr.Zero || IsTerminal(window)) return null;
        string? previous = null;
        try { if (System.Windows.Clipboard.ContainsText()) previous = System.Windows.Clipboard.GetText(); } catch { }

        uint before = GetClipboardSequenceNumber();
        Native.FocusWindow(window);
        await Task.Delay(120);
        SendCtrl(0x43 /* C */);
        string? copied = null;
        bool changed = false;
        for (int i = 0; i < 16; i++)
        {
            await Task.Delay(40);
            if (GetClipboardSequenceNumber() == before) continue;
            changed = true;
            await Task.Delay(30); // let the app finish writing all formats
            try { if (System.Windows.Clipboard.ContainsText()) copied = System.Windows.Clipboard.GetText(); } catch { }
            break;
        }
        if (changed && previous != null)
        {
            // always give the clipboard back, whatever was copied (without a duplicate in Win+V)
            SetClipboardPrivately(previous);
        }
        copied = copied?.Trim();
        return string.IsNullOrEmpty(copied) || copied!.Length < 2 ? null : new CapturedText(Clip(copied), AppName(window), window, true);
    }

    private static void SendCtrl(byte key)
    {
        const byte VK_CONTROL = 0x11;
        const uint KEYUP = 0x2;
        keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, KEYUP, UIntPtr.Zero);
        keybd_event(VK_CONTROL, 0, KEYUP, UIntPtr.Zero);
    }

    // ------------------------------------------------------------------ replace (spelling)

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    /// <summary>
    /// Writes <paramref name="text"/> over the captured selection / text box. Win32 text boxes are edited
    /// directly (no clipboard); other apps get a paste, with the text kept out of the clipboard history.
    /// </summary>
    public static async Task ReplaceSelectionAsync(CapturedText source, string text)
    {
        if (source.Edit != IntPtr.Zero && await Task.Run(() => ReplaceInWin32Edit(source, text)))
        {
            Native.FocusWindow(source.Window);
            return;
        }

        string? previous = null;
        try { if (System.Windows.Clipboard.ContainsText()) previous = System.Windows.Clipboard.GetText(); } catch { }
        SetClipboardPrivately(text);
        Native.FocusWindow(source.Window);
        await Task.Delay(180);
        if (!source.FromSelection && source.Editable)
        {
            // whole box: put the caret back in it, select everything in it, then paste over it
            if (source.Field != null)
            {
                try { await Task.Run(() => source.Field.SetFocus()); } catch { }
                await Task.Delay(120);
            }
            else if (source.Ocr)
            {
                // the app hides its text from UI Automation: click where the eyes were dropped (the box),
                // then put the mouse back where it was
                Native.GetCursorPos(out var back);
                SetCursorPos(source.DropX, source.DropY);
                mouse_event(0x2 /* LEFTDOWN */, 0, 0, 0, UIntPtr.Zero);
                mouse_event(0x4 /* LEFTUP */, 0, 0, 0, UIntPtr.Zero);
                await Task.Delay(60);
                SetCursorPos(back.X, back.Y);
                await Task.Delay(120);
            }
            SendCtrl(0x41 /* A */);
            await Task.Delay(80);
        }
        SendCtrl(0x56 /* V */);
        // give the clipboard back once the app has pasted
        await Task.Delay(450);
        if (previous != null) SetClipboardPrivately(previous);
    }

    /// <summary>
    /// Clipboard text that Windows' clipboard history (Win+V) and cloud clipboard skip: Notchy's temporary
    /// pastes and the restore of what you had copied would otherwise pile up there. False when it couldn't copy.
    /// </summary>
    public static bool SetClipboardPrivately(string text)
    {
        var data = new System.Windows.DataObject();
        data.SetData(System.Windows.DataFormats.UnicodeText, text);
        data.SetData(System.Windows.DataFormats.Text, text);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new System.IO.MemoryStream(new byte[] { 0, 0, 0, 0 }));
        data.SetData("CanIncludeInClipboardHistory", new System.IO.MemoryStream(BitConverter.GetBytes(0)));
        data.SetData("CanUploadToCloudClipboard", new System.IO.MemoryStream(BitConverter.GetBytes(0)));
        for (int i = 0; i < 3; i++)
        {
            try
            {
                System.Windows.Clipboard.SetDataObject(data, true);
                return true;
            }
            catch
            {
                System.Threading.Thread.Sleep(50);
            }
        }
        return false;
    }

    // ------------------------------------------------------------------ classic Win32 text boxes

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int max);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(int threadId, ref GUITHREADINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeoutText(IntPtr h, uint msg, IntPtr w, System.Text.StringBuilder l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeoutString(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize, flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public RECT rcCaret;
    }

    private const uint WM_GETTEXT = 0x0D, WM_GETTEXTLENGTH = 0x0E, EM_GETSEL = 0xB0, EM_SETSEL = 0xB1, EM_REPLACESEL = 0xC2;
    private const uint SMTO_ABORTIFHUNG = 0x2;
    private const int GWL_STYLE = -16, ES_READONLY = 0x800;

    /// <summary>The control with the keyboard focus inside <paramref name="window"/> (another app's thread).</summary>
    private static IntPtr FocusedChild(IntPtr window)
    {
        if (window == IntPtr.Zero) return IntPtr.Zero;
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        int tid = GetWindowThreadProcessId(window, out _);
        return GetGUIThreadInfo(tid, ref info) ? info.hwndFocus : IntPtr.Zero;
    }

    /// <summary>A Win32 Edit / RichEdit you can type in (Notepad, WordPad, dialogs...).</summary>
    private static bool IsWin32Edit(IntPtr h)
    {
        if (h == IntPtr.Zero) return false;
        var sb = new System.Text.StringBuilder(64);
        GetClassName(h, sb, sb.Capacity);
        string cls = sb.ToString();
        bool edit = cls.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
                    cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase) ||
                    cls.StartsWith("RICHEDIT", StringComparison.OrdinalIgnoreCase);
        return edit && (GetWindowLong(h, GWL_STYLE) & ES_READONLY) == 0;
    }

    private static string? EditText(IntPtr h)
    {
        if (SendMessageTimeout(h, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 500, out IntPtr len) == IntPtr.Zero) return null;
        int n = (int)len;
        if (n <= 0) return "";
        var sb = new System.Text.StringBuilder(n + 1);
        if (SendMessageTimeoutText(h, WM_GETTEXT, (IntPtr)(n + 1), sb, SMTO_ABORTIFHUNG, 800, out _) == IntPtr.Zero) return null;
        return sb.ToString();
    }

    /// <summary>Selection of a Win32 text box. EM_GETSEL packs it in the result (exact up to 65535 chars).</summary>
    private static (int start, int end) EditSelection(IntPtr h, int length)
    {
        if (SendMessageTimeout(h, EM_GETSEL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 500, out IntPtr r) == IntPtr.Zero) return (0, 0);
        long v = (long)r;
        int start = (int)(v & 0xFFFF), end = (int)((v >> 16) & 0xFFFF);
        if (length > 0xFFFF || start > end || end > length) return (0, 0); // too long to trust the packed values
        return (start, end);
    }

    private static CapturedText? FromWin32Edit(IntPtr edit, string app, IntPtr root, bool preferSelection)
    {
        string? all = EditText(edit);
        if (all == null) return null;
        var (s, e) = EditSelection(edit, all.Length);
        if (preferSelection && e - s > 1)
        {
            string sel = all.Substring(s, e - s);
            if (sel.Trim().Length > 1) return new CapturedText(Clip(sel), app, root, true, true, null, Edit: edit, SelStart: s, SelEnd: e);
        }
        if (all.Trim().Length > 1 && all.Length <= MaxChars)
            return new CapturedText(Clip(all), app, root, false, true, null, Edit: edit);
        return null;
    }

    /// <summary>Selects the captured range again (if the text there is unchanged) and replaces it, with undo.</summary>
    private static bool ReplaceInWin32Edit(CapturedText source, string text)
    {
        try
        {
            IntPtr h = source.Edit;
            string? all = EditText(h);
            if (all == null) return false;
            int s, e;
            if (source.SelStart >= 0)
            {
                s = source.SelStart;
                e = source.SelEnd;
                // the box changed since: find the captured text again
                if (e > all.Length || Clip(all.Substring(s, e - s)) != source.Text)
                {
                    int at = all.IndexOf(source.Text, StringComparison.Ordinal);
                    if (at < 0) return false;
                    s = at;
                    e = at + source.Text.Length;
                }
            }
            else
            {
                s = 0;
                e = -1; // everything
            }
            // keep the line breaks the box uses (Notepad wants \r\n)
            if (all.Contains("\r\n")) text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            SendMessageTimeout(h, EM_SETSEL, (IntPtr)s, (IntPtr)e, SMTO_ABORTIFHUNG, 500, out _);
            return SendMessageTimeoutString(h, EM_REPLACESEL, (IntPtr)1 /* can undo */, text, SMTO_ABORTIFHUNG, 1000, out _) != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
    }
}
