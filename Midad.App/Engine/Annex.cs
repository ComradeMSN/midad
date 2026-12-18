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
        for (var i = 0; i < n; i++)
        {
            bool nat = false, oth = false;
            for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
            {
                if ((dx | dy) == 0) continue;
                var kd = KindAt(xs[i] + dx, ys[i] + dy);
                if (kd == Kind.Nation) nat = true;
                else if (kd == Kind.Other) oth = true;
            }
            if (nat) { d2[i] = 1; q2.Enqueue(i); }
            if (oth) { d3[i] = 1; q3.Enqueue(i); }
        }
        void Spread(Queue<int> q, int[] d)
        {
            while (q.Count > 0)
            {
                var i = q.Dequeue();
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    if ((dx | dy) == 0) continue;
                    if (!index.TryGetValue(Key(xs[i] + dx, ys[i] + dy), out var j) || d[j] <= d[i] + 1) continue;
                    d[j] = d[i] + 1;
                    q.Enqueue(j);
                }
            }
        }
        Spread(q2, d2);
        Spread(q3, d3);

        // 4. Pixels whose two nearest sides are the piece and the nation.
        var result = new SelectionMask(w, h);
        for (var i = 0; i < n; i++)
        {
            int a = d1[i], b = d2[i];
            if (b == int.MaxValue || a > MaxHalfWidth || b > MaxHalfWidth) continue;
            var near = Math.Max(a, b);
            if (near + a >= Reach) continue; // the area looked at is too small to be sure
            if (d3[i] > near) result.Set(xs[i], ys[i]);
        }
        return result;
    }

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
    /// What the Annex brush leaves alone (straight ARGB of the pixel before the stroke): see-through pixels,
    /// Border-Lock colours, the border colour and the sea. It only takes land.
    /// </summary>
    public static Func<uint, bool> BrushSkips(uint borderColor) => c =>
        (c >> 24) < 200 || BorderLock.IsLocked(c) || Close(c, Sea, NationSlack)
        || ((borderColor >> 24) >= 200 && Close(c, borderColor, BorderSlack));

    /// <summary>
    /// Annex brush, when the stroke ends. <paramref name="painted"/> already has the nation's colour.
    /// 1. A new border (<paramref name="width"/> px, border colour) inside the painted land wherever it meets
    ///    another country's land. 2. With <paramref name="dissolve"/>, old borders between the painted land
    ///    and the nation's land (or between two painted parts) go. Returns the pixel counts.
    /// </summary>
    public static (long border, long dissolved) FinishBrush(TileBuffer layer, SelectionMask painted, SKColor nation, SKColor border,
        int width, bool dissolve, TileEditSession session)
    {
        int w = layer.Width, h = layer.Height;
        var nationArgb = Argb(nation);
        var borderArgb = Argb(border);
        var reader = new Reader(layer);
        var skips = BrushSkips(borderArgb);
        bool OtherLand(int x, int y)
        {
            if ((uint)x >= (uint)w || (uint)y >= (uint)h || painted.Get(x, y)) return false;
            var c = FloodFill.Straight(reader.Get(x, y));
            return !skips(c) && !Close(c, nationArgb, NationSlack);
        }

        // 1. New border: painted pixels closer than `width` (4-way steps) to another country's land.
        var line = new SelectionMask(w, h);
        var queue = new Queue<(int x, int y, int d)>();
        ForEachEdge(painted, (x, y) =>
        {
            if (OtherLand(x - 1, y) || OtherLand(x + 1, y) || OtherLand(x, y - 1) || OtherLand(x, y + 1))
            {
                line.Set(x, y);
                queue.Enqueue((x, y, 1));
            }
        });
        while (queue.Count > 0)
        {
            var (x, y, d) = queue.Dequeue();
            if (d >= width) continue;
            foreach (var (nx, ny) in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
            {
                if (!painted.Get(nx, ny) || line.Get(nx, ny)) continue;
                line.Set(nx, ny);
                queue.Enqueue((nx, ny, d + 1));
            }
        }
        var lineCount = line.CountPixels();
        if (lineCount > 0) PaintEngine.FillMask(layer, line, border, 1, erase: false, session);
        if (!dissolve) return (lineCount, 0);

        // 2. Old borders: each separate painted part against the nation (other parts already have its colour).
        var land = SelectionMask.Combine(painted, line, SelectionMode.Subtract);
        var gone = new SelectionMask(w, h);
        foreach (var part in Parts(land))
        {
            var old = FindOldBorder(layer, part, nationArgb, borderArgb);
            if (!old.IsEmpty) gone = SelectionMask.Combine(gone, old, SelectionMode.Add);
        }
        var goneCount = gone.CountPixels();
        if (goneCount > 0) PaintEngine.FillMask(layer, gone, nation, 1, erase: false, session);
        return (lineCount, goneCount);
    }

    /// <summary>The 4-connected parts of a mask.</summary>
    public static List<SelectionMask> Parts(SelectionMask mask)
    {
        var left = SelectionMask.Combine(null, mask, SelectionMode.Replace);
        var parts = new List<SelectionMask>();
        while (!left.IsEmpty)
        {
            (int x, int y)? seed = null;
            foreach (var (tx, ty) in left.TileKeys)
            {
                var bits = left.TileBits(tx, ty)!;
                for (var i = 0; i < bits.Length && seed == null; i++)
                    if (bits[i] != 0)
                    {
                        var b = System.Numerics.BitOperations.TrailingZeroCount(bits[i]);
                        seed = (tx * T + (i % (T / 64)) * 64 + b, ty * T + i / (T / 64));
                    }
                if (seed != null) break;
            }
            if (seed == null) break;
            var part = new SelectionMask(mask.Width, mask.Height);
            var stack = new Stack<(int x, int y)>();
            stack.Push(seed.Value);
            part.Set(seed.Value.x, seed.Value.y);
            while (stack.Count > 0)
            {
                var (x, y) = stack.Pop();
                foreach (var (nx, ny) in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
                {
                    if (!left.Get(nx, ny) || part.Get(nx, ny)) continue;
                    part.Set(nx, ny);
                    stack.Push((nx, ny));
                }
            }
            parts.Add(part);
            left = SelectionMask.Combine(left, part, SelectionMode.Subtract);
        }
        return parts;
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
