using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// Annexing (Bucket, Fill: Annex). The clicked piece (a whole country, or a slice cut off with a new
/// border drawn by the Brush) takes the nation's colour, and the old border between the piece and land
/// of that colour can be dissolved.
///
/// Which border pixels go: every border pixel near the piece gets three distances, walking only through
/// border pixels: to the piece (d1), to land of the nation's colour (d2) and to anything else (d3: another
/// country, the sea, transparent). A pixel whose two nearest sides are the piece and the nation
/// (d3 &gt; max(d1, d2)) only separates the nation from itself, so it is painted the nation's colour.
/// Borders with a third country or the sea stay, and so do their junctions.
/// Border pixels: near black, red or the border colour (the brush's primary colour). Other Border-Lock
/// colours (the sea, for example) are never dissolved.
/// </summary>
public static unsafe class Annex
{
    private const int T = TileBuffer.TileSize;
    /// <summary>How far from the piece border pixels are looked at.</summary>
    public const int Reach = 64;
    /// <summary>Borders thicker than about twice this are left alone.</summary>
    public const int MaxHalfWidth = 30;
    private const int BorderSlack = 24, NationSlack = 6;

    private enum Kind : byte { Piece, Border, Nation, Other, Outside }

    /// <summary>Finds the old border pixels between <paramref name="piece"/> and land of <paramref name="nation"/> (straight ARGB).</summary>
    public static SelectionMask FindOldBorder(TileBuffer layer, SelectionMask piece, uint nation, uint borderColor)
    {
        int w = layer.Width, h = layer.Height;
        var reader = new Reader(layer);

        Kind KindAt(int x, int y)
        {
            if ((uint)x >= (uint)w || (uint)y >= (uint)h) return Kind.Outside;
            if (piece.Get(x, y)) return Kind.Piece;
            var c = FloodFill.Straight(reader.Get(x, y));
            if ((c >> 24) < 200) return Kind.Other;
            if (Close(c, nation, NationSlack)) return Kind.Nation;
            if (Close(c, BorderLock.Black, BorderSlack) || Close(c, BorderLock.Red, BorderSlack)
                || ((borderColor >> 24) >= 200 && !Close(borderColor, nation, NationSlack) && Close(c, borderColor, BorderSlack)))
                return Kind.Border;
            return Kind.Other;
        }

        // 1. Border pixels touching the piece (d1 = 1).
        var index = new Dictionary<long, int>();
        var xs = new List<int>(); var ys = new List<int>(); var d1 = new List<int>();
        long Key(int x, int y) => (long)y * w + x;
        ForEachEdge(piece, (x, y) =>
        {
            for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if ((dx | dy) == 0 || (uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                var key = Key(nx, ny);
                if (index.ContainsKey(key) || KindAt(nx, ny) != Kind.Border) continue;
                index[key] = xs.Count; xs.Add(nx); ys.Add(ny); d1.Add(1);
            }
        });
        TouchedNation = false;
        if (xs.Count == 0) return new SelectionMask(w, h);

        // 2. Grow through border pixels up to Reach: d1 for every pixel of the area looked at.
        for (var i = 0; i < xs.Count; i++)
        {
            if (d1[i] >= Reach) continue;
            for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
            {
                int nx = xs[i] + dx, ny = ys[i] + dy;
                if ((dx | dy) == 0 || (uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                var key = Key(nx, ny);
                if (index.ContainsKey(key) || KindAt(nx, ny) != Kind.Border) continue;
                index[key] = xs.Count; xs.Add(nx); ys.Add(ny); d1.Add(d1[i] + 1);
            }
        }

        // 3. d2 (nation) and d3 (anything else) inside the same area.
        var n = xs.Count;
        var d2 = new int[n]; var d3 = new int[n];
        Array.Fill(d2, int.MaxValue); Array.Fill(d3, int.MaxValue);
        var q2 = new Queue<int>(); var q3 = new Queue<int>();
        var otherColor = new Dictionary<int, uint>(); // source pixel -> the colour of the other land it faces
        for (var i = 0; i < n; i++)
        {
            bool nat = false, oth = false;
            for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
            {
                if ((dx | dy) == 0) continue;
                var kd = KindAt(xs[i] + dx, ys[i] + dy);
                if (kd == Kind.Nation) nat = true;
                else if (kd == Kind.Other && !oth)
                {
                    oth = true;
                    int ox = xs[i] + dx, oy = ys[i] + dy;
                    otherColor[i] = (uint)ox < (uint)w && (uint)oy < (uint)h ? FloodFill.Straight(reader.Get(ox, oy)) : 0;
                }
            }
            if (nat) { d2[i] = 1; q2.Enqueue(i); }
            if (oth) { d3[i] = 1; q3.Enqueue(i); }
        }
        // t3 = thickness of the kept border a pixel belongs to: measured where it faces the other land
        // (the distance across it to our side), carried along with d3.
        var t3 = new int[n];
        void Spread(Queue<int> q, int[] d, int[]? carry)
        {
            while (q.Count > 0)
            {
                var i = q.Dequeue();
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    if ((dx | dy) == 0) continue;
                    if (!index.TryGetValue(Key(xs[i] + dx, ys[i] + dy), out var j)) continue;
                    if (d[j] < d[i] + 1 || (d[j] == d[i] + 1 && (carry == null || carry[j] >= carry[i]))) continue;
                    d[j] = d[i] + 1;
                    if (carry != null) carry[j] = carry[i];
                    q.Enqueue(j);
                }
            }
        }
        Spread(q2, d2, null);
        // d1 / d2 must be final before the thickness is read at the sources
        foreach (var i in otherColor.Keys) t3[i] = Math.Min(d1[i], d2[i]);
        // Where a border met the kept one, the distance across looks larger than it is (it is measured
        // into the corner): take the thinnest reading nearby along the same kept border.
        var raw = otherColor.ToDictionary(kv => kv.Key, kv => t3[kv.Key]);
        foreach (var (i, c) in otherColor)
        {
            var r = Math.Min(raw[i], MaxHalfWidth);
            var thinnerNext = false; // only near a corner does the reading change from pixel to pixel
            for (var dy = -1; dy <= 1 && !thinnerNext; dy++)
            for (var dx = -1; dx <= 1; dx++)
                if (index.TryGetValue(Key(xs[i] + dx, ys[i] + dy), out var j) && otherColor.TryGetValue(j, out var cj) && cj == c && raw[j] < raw[i])
                { thinnerNext = true; break; }
            if (!thinnerNext) continue;
            for (var dy = -r; dy <= r; dy++)
            for (var dx = -r; dx <= r; dx++)
                if (index.TryGetValue(Key(xs[i] + dx, ys[i] + dy), out var j) && otherColor.TryGetValue(j, out var cj) && cj == c && raw[j] < t3[i])
                    t3[i] = raw[j];
        }
        Spread(q3, d3, t3);

        // 4. Pixels between the piece and the nation, outside every kept border band.
        //    A kept border (with a third country, the sea, or a new border) keeps exactly its own
        //    thickness, so where the old border met it the corner stays clean.
        var result = new SelectionMask(w, h);
        var touches = false;
        for (var i = 0; i < n; i++)
        {
            int a = d1[i], b = d2[i];
            if (b == int.MaxValue || a > MaxHalfWidth || b > MaxHalfWidth) continue;
            touches = true;
            if (Math.Max(a, b) + a >= Reach) continue; // the area looked at is too small to be sure
            if (d3[i] == int.MaxValue || d3[i] > t3[i]) result.Set(xs[i], ys[i]);
        }
        TouchedNation = touches;
        return result;
    }

    /// <summary>Set by the last <see cref="FindOldBorder"/> on this thread: the piece lies next to the nation's land (across a border).</summary>
    [ThreadStatic] public static bool TouchedNation;

    /// <summary>Calls <paramref name="visit"/> for every pixel of the mask with a 4-neighbour outside it.</summary>
    private static void ForEachEdge(SelectionMask mask, Action<int, int> visit)
    {
        var h = mask.Height;
        foreach (var (tx, ty) in mask.TileKeys.ToList())
        {
            for (var ly = 0; ly < T; ly++)
            {
                var y = ty * T + ly;
                if (y >= h) break;
                for (var k = 0; k < T / 64; k++)
                {
                    var wx = tx * (T / 64) + k;
                    var word = mask.Word(wx, y);
                    if (word == 0) continue;
                    var left = (word << 1) | (mask.Word(wx - 1, y) >> 63);
                    var right = (word >> 1) | (mask.Word(wx + 1, y) << 63);
                    var edge = word & ~(left & right & mask.Word(wx, y - 1) & mask.Word(wx, y + 1));
                    while (edge != 0)
                    {
                        visit(wx * 64 + System.Numerics.BitOperations.TrailingZeroCount(edge), y);
                        edge &= edge - 1;
                    }
                }
            }
        }
    }

    private static readonly uint Sea = 0xFF34587Cu;

    /// <summary>
    /// What the Annex brush's new border never covers (straight ARGB of the pixel before the stroke):
    /// see-through pixels, Border-Lock colours, the border colour, the sea and the winner's own land,
    /// so a stroke may start and end inside the winner.
    /// </summary>
    public static Func<uint, bool> BrushSkips(uint borderColor, uint nation) => c =>
        (c >> 24) < 200 || BorderLock.IsLocked(c) || Close(c, Sea, NationSlack) || Close(c, nation, NationSlack)
        || ((borderColor >> 24) >= 200 && Close(c, borderColor, BorderSlack));

    /// <summary>
    /// Annex brush, when the stroke ends. <paramref name="line"/> is the new border just drawn (per the user:
    /// from the winner to the winner, or from one border to another, like the Golan Heights). Every country
    /// it crosses is split into parts; the parts next to the winner's land join it (when every part is,
    /// the largest stays with its country), and with <paramref name="dissolve"/> the old border between them goes.
    /// Returns the annexed and dissolved pixel counts.
    /// </summary>
    public static (long annexed, long dissolved) FinishBrush(TileBuffer layer, SelectionMask line, SKColor nation, SKColor border,
        bool dissolve, TileEditSession session, double tolerance = 0, SelectionMask? clip = null)
    {
        int w = layer.Width, h = layer.Height;
        var nationArgb = Argb(nation);
        var borderArgb = Argb(border);
        var reader = new Reader(layer);
        var skips = BrushSkips(borderArgb, nationArgb);
        var limit = FloodFill.Limit(tolerance);

        // The land beside the new border, one part per connected area of one colour (Tolerance as the bucket's).
        var seeds = new List<(int x, int y, uint c)>();
        ForEachEdge(line, (x, y) =>
        {
            foreach (var (nx, ny) in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
            {
                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h || line.Get(nx, ny)) continue;
                var c = FloodFill.Straight(reader.Get(nx, ny));
                if (!skips(c)) seeds.Add((nx, ny, c));
            }
        });
        // parts of one country (same colour, within tolerance) form a group
        var groups = new List<(uint color, List<(SelectionMask mask, long size)> parts)>();
        foreach (var (x, y, c) in seeds)
        {
            if (groups.Any(g => g.parts.Any(p => p.mask.Get(x, y)))) continue;
            var m = FloodFill.Find(layer, x, y, tolerance, true, 0, false);
            if (clip != null) m = SelectionMask.Combine(clip, m, SelectionMode.Intersect);
            if (m.IsEmpty) continue;
            var g = groups.FirstOrDefault(g => FloodFill.Near(g.color, c, limit));
            if (g.parts == null) groups.Add(g = (c, new()));
            g.parts.Add((m, m.CountPixels()));
        }

        // Parts next to the winner join it. A country cut in two that touches the winner on both sides
        // keeps its largest part. Repeated, so a part that touches the winner only through another part
        // just annexed (a line across two countries) joins too.
        var keep = new HashSet<SelectionMask>();
        var done = new HashSet<SelectionMask>();
        long annexed = 0, gone = 0;
        var firstPass = true;
        while (true)
        {
            var take = new List<(SelectionMask piece, long size, SelectionMask old)>();
            foreach (var (_, list) in groups)
            {
                var open = list.Where(p => !done.Contains(p.mask) && !keep.Contains(p.mask)).ToList();
                // after the first pass (a line across two countries), the country's largest part always stays
                if (!firstPass && list.Count > 1) open.Remove(list.MaxBy(p => p.size));
                var found = open.Select(p => (p.mask, p.size, old: FindOldBorder(layer, p.mask, nationArgb, borderArgb), touches: TouchedNation)).ToList();
                var touching = found.Where(f => f.touches).ToList();
                // never the whole country: one part always stays (a line that cuts nothing off takes nothing)
                if (touching.Count > 0 && !list.Any(p => keep.Contains(p.mask))
                    && list.Count(p => done.Contains(p.mask)) + touching.Count == list.Count)
                {
                    var largest = touching.MaxBy(f => f.size);
                    keep.Add(largest.mask);
                    touching.Remove(largest);
                }
                take.AddRange(touching.Select(f => (f.mask, f.size, f.old)));
            }
            firstPass = false;
            if (take.Count == 0) break;
            foreach (var (piece, size, _) in take)
            {
                done.Add(piece);
                PaintEngine.FillMask(layer, piece, nation, 1, erase: false, session);
                annexed += size;
            }
        }
        // The old borders go once every piece has the winner's colour, so a border between two pieces
        // annexed together (a line across two countries) goes too, junctions included.
        if (dissolve)
            foreach (var piece in done)
            {
                var old = FindOldBorder(layer, piece, nationArgb, borderArgb);
                if (clip != null) old = SelectionMask.Combine(clip, old, SelectionMode.Intersect);
                if (old.IsEmpty) continue;
                gone += old.CountPixels();
                PaintEngine.FillMask(layer, old, nation, 1, erase: false, session);
            }
        return (annexed, gone);
    }

    /// <summary>
    /// The nearest place a new border may end on, within <paramref name="radius"/> of (x, y): a border pixel
    /// (Border-Lock colours or the border colour), the nation's land, or the map's edge. Pixels of
    /// <paramref name="line"/> itself do not count. Null when there is none.
    /// </summary>
    public static (int x, int y, double dist)? Anchor(TileBuffer layer, SelectionMask line, double x, double y, int radius, uint nation, uint borderColor)
    {
        int w = layer.Width, h = layer.Height;
        var reader = new Reader(layer);
        int cx = (int)Math.Floor(x), cy = (int)Math.Floor(y);
        (int x, int y, double dist)? best = null;
        for (var py = cy - radius; py <= cy + radius; py++)
        for (var px = cx - radius; px <= cx + radius; px++)
        {
            var d = Math.Sqrt((px + 0.5 - x) * (px + 0.5 - x) + (py + 0.5 - y) * (py + 0.5 - y));
            if (d > radius || (best != null && d >= best.Value.dist)) continue;
            bool anchor;
            if ((uint)px >= (uint)w || (uint)py >= (uint)h) anchor = true; // the map's edge
            else if (line.Get(px, py)) anchor = false;
            else
            {
                var c = FloodFill.Straight(reader.Get(px, py));
                anchor = (c >> 24) >= 200 && (BorderLock.IsLocked(c) || Close(c, nation, NationSlack)
                    || ((borderColor >> 24) >= 200 && Close(c, borderColor, BorderSlack)));
            }
            if (anchor) best = (Math.Clamp(px, 0, w - 1), Math.Clamp(py, 0, h - 1), d);
        }
        return best;
    }

    /// <summary>Whether any pixel of <paramref name="color"/> (straight ARGB, within a small slack) is left on the layer.</summary>
    public static bool ColorLeft(TileBuffer layer, uint color)
    {
        var found = 0;
        Parallel.ForEach(layer.Keys(), (key, state) =>
        {
            var tile = layer.GetTile(key.tx, key.ty, false);
            if (tile == null) return;
            var px = (uint*)tile.GetPixels();
            for (var i = 0; i < T * T; i++)
            {
                var c = px[i];
                if ((c >> 24) < 200 || !Close(FloodFill.Straight(c), color, NationSlack)) continue;
                Interlocked.Exchange(ref found, 1);
                state.Stop();
                return;
            }
        });
        return found == 1;
    }

    /// <summary>Straight ARGB of one pixel.</summary>
    public static uint PixelAt(TileBuffer layer, int x, int y) => FloodFill.Straight(new Reader(layer).Get(x, y));

    /// <summary>Two straight colours are the same nation colour.</summary>
    public static bool SameNation(uint a, uint b) => Close(a, b, NationSlack);

    /// <summary>Colours that cannot be a nation: see-through, Border-Lock colours and the sea.</summary>
    public static bool BadNation(uint c) => (c >> 24) < 200 || BorderLock.IsLocked(c) || Close(c, Sea, NationSlack);

    /// <summary>Pixels a bucket annex click cannot start on: see-through, borders, the sea.</summary>
    public static bool BadStart(TileBuffer layer, int x, int y, uint borderColor)
    {
        var c = FloodFill.Straight(new Reader(layer).Get(x, y));
        return BadNation(c) || ((borderColor >> 24) >= 200 && Close(c, borderColor, BorderSlack));
    }

    /// <summary>Straight 0xAARRGGBB from an SKColor.</summary>
    public static uint Argb(SKColor c) => ((uint)c.Alpha << 24) | ((uint)c.Red << 16) | ((uint)c.Green << 8) | c.Blue;

    private static bool Close(uint a, uint b, int slack) =>
        Math.Abs((int)((a >> 16) & 0xFF) - (int)((b >> 16) & 0xFF)) <= slack
        && Math.Abs((int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF)) <= slack
        && Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF)) <= slack;

    /// <summary>Reads pixels (premultiplied, as stored) with the last tile kept at hand.</summary>
    private sealed class Reader(TileBuffer layer)
    {
        private (int, int) _key = (-1, -1);
        private uint* _px;
        private bool _has;

        public uint Get(int x, int y)
        {
            var key = (x >> 9, y >> 9);
            if (key != _key)
            {
                _key = key;
                var tile = layer.GetTile(key.Item1, key.Item2, false);
                _has = tile != null;
                _px = _has ? (uint*)tile!.GetPixels() : null;
            }
            return _has ? _px[(y & (T - 1)) * T + (x & (T - 1))] : 0u;
        }
    }
}
