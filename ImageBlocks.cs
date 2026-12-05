using System;
using System.Collections.Generic;

namespace Notchy;

/// <summary>
/// Finding what's under the mouse from the picture alone, for apps that show no elements to UI Automation (Premiere,
/// Electron apps, Firefox-based browsers, games). From the pixel under the mouse outwards: the area of the same colour
/// grows ring by ring, and a box counts only when its sides are straight and a real edge (that leaves out the ragged
/// patches inside photos and videos). Inside a flat panel, what's drawn on it (text, icons) near the mouse is grouped by
/// distance: a word or an icon, then the line, then the group. Tried first in a browser prototype on a real Premiere
/// print (Ideias/Captura detectar blocos pela imagem).
/// </summary>
public sealed class ImageBlocks
{
    private const int Near = 14, Far = 52; // (colour step between neighbours / distance from where the area started, max over the channels)
    private const int MinSide = 10;

    private readonly byte[] _px; // BGRA, the whole frozen screen
    private readonly int _stride;
    private int _x0, _y0, _w, _h; // the window being looked at (pixels of the picture)
    private int[] _seen = Array.Empty<int>();
    private int[] _stack = new int[1 << 16];
    private int _gen, _lookGen;
    private Box _win;
    // what earlier looks already found in this window: the areas (by the number in _seen, with the colour they started
    // from) and the ink of the panels (moving the mouse inside one panel reads it once, not on every move)
    private readonly Dictionary<int, (Box box, int seed)> _areas = new();
    private readonly Dictionary<(Box, int), bool[]> _inks = new();

    public ImageBlocks(byte[] bgra, int stride)
    {
        _px = bgra;
        _stride = stride;
    }

    public readonly record struct Box(int X0, int Y0, int X1, int Y1)
    {
        public long Area => (long)(X1 - X0 + 1) * (Y1 - Y0 + 1);
        public int W => X1 - X0 + 1;
        public int H => Y1 - Y0 + 1;
        public Box Union(Box b) => new(Math.Min(X0, b.X0), Math.Min(Y0, b.Y0), Math.Max(X1, b.X1), Math.Max(Y1, b.Y1));
        public bool Same(Box b) => Math.Abs(X0 - b.X0) <= 3 && Math.Abs(Y0 - b.Y0) <= 3 && Math.Abs(X1 - b.X1) <= 3 && Math.Abs(Y1 - b.Y1) <= 3;
    }

    private int Off(int x, int y) => y * _stride + x * 4;

    private int Diff(int a, int b) => Math.Max(Math.Abs(_px[a] - _px[b]), Math.Max(Math.Abs(_px[a + 1] - _px[b + 1]), Math.Abs(_px[a + 2] - _px[b + 2])));

    /// <summary>
    /// The boxes under (x, y) inside the window <paramref name="win"/> (picture pixels), smallest first, the window itself
    /// last.
    /// </summary>
    public List<Box> Chain(Box win, int x, int y)
    {
        if (win != _win || _areas.Count > 20000)
        {
            _win = win;
            _x0 = win.X0;
            _y0 = win.Y0;
            _w = win.W;
            _h = win.H;
            if (_seen.Length < _w * _h) _seen = new int[_w * _h];
            Array.Clear(_seen, 0, _w * _h);
            _gen = 0;
            _areas.Clear();
            _inks.Clear();
        }
        _lookGen = _gen;
        x = Math.Clamp(x, win.X0, win.X1);
        y = Math.Clamp(y, win.Y0, win.Y1);

        var found = new List<Box>();
        var (cur, bg) = Flood(x, y);
        Box? container = null;
        int containerBg = bg;
        for (int step = 0; step < 60; step++)
        {
            if (cur.W >= MinSide && cur.H >= MinSide && (found.Count == 0 || !found[^1].Same(cur)) && Straight(cur))
            {
                found.Add(cur);
                if (container == null)
                {
                    container = cur;
                    containerBg = bg;
                }
            }
            if (cur.X0 <= win.X0 && cur.Y0 <= win.Y0 && cur.X1 >= win.X1 && cur.Y1 >= win.Y1) break;
            // the next ring out: the area just outside each side; the smallest that grows the box
            int mx = (cur.X0 + cur.X1) / 2, my = (cur.Y0 + cur.Y1) / 2;
            Box? best = null;
            int bestBg = bg;
            foreach (var (sx, sy) in new[] { (mx, cur.Y0 - 2), (mx, cur.Y1 + 2), (cur.X0 - 2, my), (cur.X1 + 2, my) })
            {
                if (sx < win.X0 || sy < win.Y0 || sx > win.X1 || sy > win.Y1) continue;
                var (f, seed) = Flood(sx, sy);
                var u = cur.Union(f);
                if (best == null || u.Area < best.Value.Area)
                {
                    best = u;
                    bestBg = seed;
                }
            }
            if (best == null) break;
            cur = best.Value;
            bg = bestBg;
        }
        if (container != null)
        {
            var inner = InkGroups(x, y, container.Value, containerBg);
            inner.RemoveAll(b => b.Area >= container.Value.Area * 0.85);
            for (int i = inner.Count - 1; i >= 1; i--)
                if (inner[i].Same(inner[i - 1])) inner.RemoveAt(i);
            found.InsertRange(0, inner);
        }
        if (found.Count == 0 || !found[^1].Same(win)) found.Add(win);
        // a step must grow the box clearly (a timeline row clip by clip would be a dozen steps)
        var kept = new List<Box>();
        foreach (var f in found)
            if (kept.Count == 0 || f.Equals(found[^1]) || f.Area >= kept[^1].Area * 1.8) kept.Add(f);
        return kept;
    }

    /// <summary>The same-colour area under (x, y): its box, and where it started (an offset in the picture).</summary>
    private (Box box, int seed) Flood(int x, int y)
    {
        int s = (y - _y0) * _w + (x - _x0), s4 = Off(x, y);
        // an area already found: in this look, or in an earlier one from about the same colour
        if (_areas.TryGetValue(_seen[s], out var known) && (_seen[s] > _lookGen || Diff(known.seed, s4) <= 4)) return (known.box, s4);
        _gen++;
        // (fields copied to locals: this loop runs over millions of pixels on a big panel)
        byte[] pxs = _px;
        int[] seen = _seen, stack = _stack;
        int w = _w, h = _h, stride = _stride, x0 = _x0, y0 = _y0, gen = _gen, top = 0;
        int sb = pxs[s4], sg = pxs[s4 + 1], sr = pxs[s4 + 2];
        int bx0 = x - x0, bx1 = bx0, by0 = y - y0, by1 = by0;
        stack[top++] = s;
        seen[s] = gen;
        while (top > 0)
        {
            int p = stack[--top], py = p / w, px = p - py * w;
            if (px < bx0) bx0 = px;
            else if (px > bx1) bx1 = px;
            if (py < by0) by0 = py;
            else if (py > by1) by1 = py;
            int p4 = (py + y0) * stride + (px + x0) * 4;
            int pb = pxs[p4], pg = pxs[p4 + 1], pr = pxs[p4 + 2];
            for (int k = 0; k < 4; k++)
            {
                int q, q4;
                if (k == 0) { if (px == 0) continue; q = p - 1; q4 = p4 - 4; }
                else if (k == 1) { if (px == w - 1) continue; q = p + 1; q4 = p4 + 4; }
                else if (k == 2) { if (py == 0) continue; q = p - w; q4 = p4 - stride; }
                else { if (py == h - 1) continue; q = p + w; q4 = p4 + stride; }
                if (seen[q] == gen) continue;
                int qb = pxs[q4], qg = pxs[q4 + 1], qr = pxs[q4 + 2];
                if (Math.Abs(qb - pb) > Near || Math.Abs(qg - pg) > Near || Math.Abs(qr - pr) > Near
                    || Math.Abs(qb - sb) > Far || Math.Abs(qg - sg) > Far || Math.Abs(qr - sr) > Far) continue;
                seen[q] = gen;
                if (top >= stack.Length)
                {
                    Array.Resize(ref _stack, _stack.Length * 2);
                    stack = _stack;
                }
                stack[top++] = q;
            }
        }
        bx0 += x0; bx1 += x0; by0 += y0; by1 += y0;
        var box = new Box(bx0, by0, bx1, by1);
        _areas[_gen] = (box, s4);
        return (box, s4);
    }

    /// <summary>Each side is a real edge: the line along it (just outside or just inside) barely changes, and the two sides of it differ.</summary>
    private bool Straight(Box b)
    {
        double total = 0, worst = 1;
        foreach (var side in new[] { 0, 1, 2, 3 })
        {
            double v;
            if (side == 0) v = b.Y0 <= _y0 + 1 ? 1 : Edge(b.X0, b.Y0 - 1, b.X1, b.Y0 - 1, 0, 1);
            else if (side == 1) v = b.Y1 >= _y0 + _h - 2 ? 1 : Edge(b.X0, b.Y1 + 1, b.X1, b.Y1 + 1, 0, -1);
            else if (side == 2) v = b.X0 <= _x0 + 1 ? 1 : Edge(b.X0 - 1, b.Y0, b.X0 - 1, b.Y1, 1, 0);
            else v = b.X1 >= _x0 + _w - 2 ? 1 : Edge(b.X1 + 1, b.Y0, b.X1 + 1, b.Y1, -1, 0);
            total += v;
            worst = Math.Min(worst, v);
        }
        return total / 4 >= 0.85 && worst >= 0.6;
    }

    /// <summary>One side: the line outside from (xa, ya) to (xb, yb); (dx, dy) steps to the line inside.</summary>
    private double Edge(int xa, int ya, int xb, int yb, int dx, int dy)
    {
        int len = Math.Max(Math.Abs(xb - xa), Math.Abs(yb - ya));
        double step = Math.Max(1, len / 160.0);
        int prevOut = -1, prevIn = -1, n = 0, smoothOut = 0, smoothIn = 0, across = 0;
        for (double t = 0; t <= len; t += step)
        {
            int x = (int)Math.Round(xa + (xb - xa) * t / Math.Max(1, len)), y = (int)Math.Round(ya + (yb - ya) * t / Math.Max(1, len));
            int o = Off(x, y), i = Off(x + dx, y + dy);
            if (Diff(o, i) > 12) across++;
            if (prevOut >= 0)
            {
                n++;
                if (Diff(prevOut, o) <= 10) smoothOut++;
                if (Diff(prevIn, i) <= 10) smoothIn++;
            }
            prevOut = o;
            prevIn = i;
        }
        int all = (int)(len / step) + 1;
        double smooth = n == 0 ? 1 : Math.Max(smoothOut, smoothIn) / (double)n;
        return Math.Min(smooth, across / (double)Math.Max(1, all) * 1.25);
    }

    /// <summary>Inside a flat panel: what's drawn on it near the mouse, grouped with growing gaps (a word or an icon, the line, the group).</summary>
    private List<Box> InkGroups(int x, int y, Box box, int bgAt)
    {
        const int ink = 30, pad = 4;
        var output = new List<Box>();
        int bw = box.W;
        int bgColor = _px[bgAt] | _px[bgAt + 1] << 8 | _px[bgAt + 2] << 16;
        if (!_inks.TryGetValue((box, bgColor), out var inked))
        {
            inked = new bool[bw * box.H];
            byte b0 = _px[bgAt], g0 = _px[bgAt + 1], r0 = _px[bgAt + 2];
            for (int j = box.Y0; j <= box.Y1; j++)
            {
                int q = Off(box.X0, j), at = (j - box.Y0) * bw;
                for (int i = 0; i < bw; i++, q += 4)
                    inked[at + i] = Math.Abs(_px[q] - b0) > ink || Math.Abs(_px[q + 1] - g0) > ink || Math.Abs(_px[q + 2] - r0) > ink;
            }
            if (_inks.Count >= 6) _inks.Clear();
            _inks[(box, bgColor)] = inked;
        }
        bool IsInk(int i, int j) => inked[(j - box.Y0) * bw + i - box.X0];
        foreach (int g in new[] { 5, 12, 26 })
        {
            int cw = (box.W + g - 1) / g, ch = (box.H + g - 1) / g;
            if ((long)cw * ch > 400000) break;
            var cell = new bool[cw * ch];
            for (int j = 0, at = 0; j < box.H; j++)
            {
                int row = j / g * cw;
                for (int i = 0; i < bw; i++, at++)
                    if (inked[at]) cell[row + i / g] = true;
            }
            // the cell under the mouse, or an inked one right next to it
            int cx = (x - box.X0) / g, cy = (y - box.Y0) / g, start = -1;
            for (int k = 0; k < 9 && start < 0; k++)
            {
                int a = cx + (k == 0 ? 0 : (k - 1) % 3 - 1), b = cy + (k == 0 ? 0 : (k - 1) / 3 - 1);
                if (a >= 0 && b >= 0 && a < cw && b < ch && cell[b * cw + a]) start = b * cw + a;
            }
            if (start < 0) break;
            var done = new bool[cw * ch];
            var st = new Stack<int>();
            st.Push(start);
            done[start] = true;
            int a0 = cw, a1 = 0, b0 = ch, b1 = 0;
            while (st.Count > 0)
            {
                int c = st.Pop(), a = c % cw, b = c / cw;
                a0 = Math.Min(a0, a);
                a1 = Math.Max(a1, a);
                b0 = Math.Min(b0, b);
                b1 = Math.Max(b1, b);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int na = a + dx, nb = b + dy;
                        if (na < 0 || nb < 0 || na >= cw || nb >= ch) continue;
                        int n = nb * cw + na;
                        if (cell[n] && !done[n])
                        {
                            done[n] = true;
                            st.Push(n);
                        }
                    }
            }
            // the exact ink inside those cells, with a little room around it
            int e0 = int.MaxValue, e1 = -1, f0 = int.MaxValue, f1 = -1;
            for (int j = box.Y0 + b0 * g; j <= Math.Min(box.Y1, box.Y0 + (b1 + 1) * g - 1); j++)
                for (int i = box.X0 + a0 * g; i <= Math.Min(box.X1, box.X0 + (a1 + 1) * g - 1); i++)
                    if (done[(j - box.Y0) / g * cw + (i - box.X0) / g] && IsInk(i, j))
                    {
                        e0 = Math.Min(e0, i);
                        e1 = Math.Max(e1, i);
                        f0 = Math.Min(f0, j);
                        f1 = Math.Max(f1, j);
                    }
            if (e1 < e0) break;
            var r = new Box(Math.Max(box.X0, e0 - pad), Math.Max(box.Y0, f0 - pad), Math.Min(box.X1, e1 + pad), Math.Min(box.Y1, f1 + pad));
            if (r.Area >= box.Area * 0.85) break; // (already about the whole panel, as in a photo: the bigger gaps only grow it)
            if (r.W > MinSide && r.H > MinSide) output.Add(r);
        }
        return output;
    }
}
