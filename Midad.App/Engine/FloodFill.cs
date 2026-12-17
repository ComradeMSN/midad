using System.Numerics;

namespace Midad.Engine;

/// <summary>
/// Bucket / Magic Wand region finder with Tolerance, Contiguous, Gap Jump and Border-Lock.
///
/// Fast path: the colour test runs once per pixel, tile by tile, straight over the tile memory,
/// producing a bit mask of "matching" pixels. The fill itself then works on 64 pixels at a time
/// (runs found with bit scans), so even selecting most of a 16K map takes well under a second.
/// Safe to run off the UI thread while nothing paints the layer.
/// </summary>
public static unsafe class FloodFill
{
    private const int T = TileBuffer.TileSize;
    private const int Words = T / 64;

    /// <summary>
    /// Paint.NET's colour distance limit: it grows with the square of the Tolerance slider,
    /// so 50% is far stricter than "any channel within half the range". limit = (t*t*256)^2 * 4, t = 0..1.
    /// </summary>
    public static int Limit(double tolerancePercent)
    {
        var t = Math.Clamp(tolerancePercent, 0, 100) / 100.0;
        var tol = (int)(t * t * 256);
        return tol * tol * 4;
    }

    /// <summary>Paint.NET's CheckColor on straight (not premultiplied) 0xAARRGGBB colours; colour differences are weighted by the seed's alpha.</summary>
    public static bool Near(uint seed, uint c, int limit)
    {
        if (seed == c) return true;
        int sa = (int)(seed >> 24);
        int d, sum = 0;
        d = (int)((seed >> 16) & 0xFF) - (int)((c >> 16) & 0xFF); sum += (1 + d * d) * sa / 256;
        d = (int)((seed >> 8) & 0xFF) - (int)((c >> 8) & 0xFF); sum += (1 + d * d) * sa / 256;
        d = (int)(seed & 0xFF) - (int)(c & 0xFF); sum += (1 + d * d) * sa / 256;
        d = sa - (int)(c >> 24); sum += d * d;
        return sum <= limit;
    }

    /// <summary>Premultiplied BGRA (as stored in tiles, read as 0xAARRGGBB) to straight.</summary>
    public static uint Straight(uint c)
    {
        var a = c >> 24;
        if (a == 0) return 0;
        if (a == 255) return c;
        uint r = Math.Min(255u, (((c >> 16) & 0xFF) * 255 + a / 2) / a);
        uint g = Math.Min(255u, (((c >> 8) & 0xFF) * 255 + a / 2) / a);
        uint b = Math.Min(255u, ((c & 0xFF) * 255 + a / 2) / a);
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    private static bool IsLockedPixel(uint c) => BorderLock.IsLocked(c);

    /// <summary>Lazily computed bit mask of the pixels that match the seed colour.</summary>
    private sealed class MatchPlane(TileBuffer layer, uint seed, int limit, bool lockOn)
    {
        private readonly Dictionary<(int, int), ulong[]> _tiles = new();
        private readonly bool _emptyMatches = Near(seed, 0, limit);
        private (int, int) _lastKey = (-1, -1);
        private ulong[]? _last;

        public ulong[] Tile(int tx, int ty)
        {
            if (_lastKey == (tx, ty) && _last != null) return _last;
            if (!_tiles.TryGetValue((tx, ty), out var t))
            {
                t = Compute(tx, ty);
                _tiles[(tx, ty)] = t;
            }
            _lastKey = (tx, ty);
            _last = t;
            return t;
        }

        /// <summary>Every tile at once, in parallel (global selection / fill).</summary>
        public void ComputeAll(int tilesX, int tilesY)
        {
            var all = new ulong[tilesX * tilesY][];
            Parallel.For(0, all.Length, i => all[i] = Compute(i % tilesX, i / tilesX));
            for (var i = 0; i < all.Length; i++) _tiles[(i % tilesX, i / tilesX)] = all[i];
        }

        private ulong[] Compute(int tx, int ty)
        {
            var bits = new ulong[T * Words];
            int w = Math.Min(T, layer.Width - tx * T), h = Math.Min(T, layer.Height - ty * T);
            if (w <= 0 || h <= 0) return bits;
            var tile = layer.GetTile(tx, ty, false);
            if (tile == null)
            {
                // Never painted: all transparent.
                if (_emptyMatches)
                    for (var r = 0; r < h; r++)
                    for (var x = 0; x < w; x++) bits[r * Words + (x >> 6)] |= 1UL << (x & 63);
                return bits;
            }
            var p = (uint*)tile.GetPixels();
            uint lastIn = 0;
            var lastOk = _emptyMatches;
            for (var r = 0; r < h; r++)
            {
                var row = p + r * T;
                for (var k = 0; k * 64 < w; k++)
                {
                    ulong word = 0;
                    var n = Math.Min(64, w - k * 64);
                    for (var b = 0; b < n; b++)
                    {
                        var c = row[k * 64 + b];
                        if (c != lastIn)
                        {
                            lastIn = c;
                            var s = Straight(c);
                            lastOk = Near(seed, s, limit) && !(lockOn && IsLockedPixel(s));
                        }
                        if (lastOk) word |= 1UL << b;
                    }
                    bits[r * Words + k] = word;
                }
            }
            return bits;
        }
    }

    /// <summary>
    /// Finds every pixel matching the colour at (x, y).
    /// gapJump: 0 = strict 4-way fill; N &gt; 0 = also reach matching pixels up to N+1 pixels away
    /// across a thin barrier (so 1 jumps 1px hairlines and diagonal pinches, 9px borders still block).
    /// Barrier pixels themselves are never included. lockBorders excludes opaque black / red pixels.
    /// </summary>
    public static SelectionMask Find(TileBuffer layer, int x, int y, double tolerancePercent, bool contiguous, int gapJump, bool lockBorders)
    {
        int w = layer.Width, h = layer.Height;
        var result = new SelectionMask(w, h);
        if ((uint)x >= (uint)w || (uint)y >= (uint)h) return result;

        uint seed;
        {
            var t = layer.GetTile(x / T, y / T, false);
            seed = t == null ? 0 : Straight(((uint*)t.GetPixels())[(y % T) * T + x % T]);
        }
        var plane = new MatchPlane(layer, seed, Limit(tolerancePercent), lockBorders && !IsLockedPixel(seed));

        if (!contiguous)
        {
            plane.ComputeAll(layer.TilesX, layer.TilesY);
            for (var ty = 0; ty < layer.TilesY; ty++)
            for (var tx = 0; tx < layer.TilesX; tx++)
            {
                var bits = plane.Tile(tx, ty);
                if (Array.Exists(bits, b => b != 0)) result.PutTile(tx, ty, bits);
            }
            return result;
        }

        ulong MatchWord(int wx, int yy)
        {
            if (wx < 0 || (uint)yy >= (uint)h || wx * 64 >= w) return 0;
            return plane.Tile(wx >> 3, yy >> 9)[(yy & (T - 1)) * Words + (wx & 7)];
        }
        ulong Avail(int wx, int yy) => MatchWord(wx, yy) & ~result.Word(wx, yy);
        bool AvailAt(int px, int py) => (uint)px < (uint)w && ((Avail(px >> 6, py) >> (px & 63)) & 1) != 0;

        // Gap Jump neighbourhood: a disc of radius N+1, kept as one horizontal half-width per row so
        // it is scanned 64 pixels at a time (fast even at 35 px).
        var jump = new List<(int dy, int half)>();
        if (gapJump > 0)
        {
            var r = gapJump + 1;
            for (var dy = -r; dy <= r; dy++) jump.Add((dy, (int)Math.Floor(Math.Sqrt(r * r - dy * dy))));
        }

        var stack = new Stack<(int x, int y)>();
        stack.Push((x, y));
        while (stack.Count > 0)
        {
            var (sx, sy) = stack.Pop();
            if (!AvailAt(sx, sy)) continue;

            // Extend the run right and left, 64 pixels at a time.
            var rx = sx;
            while (true)
            {
                var b = rx & 63;
                var stop = ~Avail(rx >> 6, sy) >> b;
                if (stop != 0) { rx += BitOperations.TrailingZeroCount(stop) - 1; break; }
                rx += 64 - b;
                if (rx >= w) { rx = w - 1; break; }
            }
            var lx = sx;
            while (true)
            {
                var b = lx & 63;
                var stop = ~Avail(lx >> 6, sy) << (63 - b);
                if (stop != 0) { lx -= BitOperations.LeadingZeroCount(stop) - 1; break; }
                lx -= b + 1;
                if (lx < 0) { lx = 0; break; }
            }
            result.SetSpan(lx, rx, sy);

            // Rows above and below: push the start of every available run inside [lx, rx].
            for (var ny = sy - 1; ny <= sy + 1; ny += 2)
            {
                if ((uint)ny >= (uint)h) continue;
                var carry = 0UL;
                for (var wx = lx >> 6; wx <= rx >> 6; wx++)
                {
                    var a = Avail(wx, ny) & RangeMask(wx, lx, rx);
                    var starts = a & ~((a << 1) | carry);
                    carry = a >> 63;
                    while (starts != 0)
                    {
                        stack.Push((wx * 64 + BitOperations.TrailingZeroCount(starts), ny));
                        starts &= starts - 1;
                    }
                }
            }

            if (jump.Count == 0) continue;
            // Only pixels touching a barrier can jump: the run's two ends, and pixels whose
            // neighbour above or below does not match.
            for (var wx = lx >> 6; wx <= rx >> 6; wx++)
            {
                var up = sy > 0 ? MatchWord(wx, sy - 1) : ulong.MaxValue;
                var down = sy < h - 1 ? MatchWord(wx, sy + 1) : ulong.MaxValue;
                var edges = ~(up & down) & RangeMask(wx, lx, rx);
                if (wx == lx >> 6) edges |= 1UL << (lx & 63);
                if (wx == rx >> 6) edges |= 1UL << (rx & 63);
                while (edges != 0)
                {
                    var i = wx * 64 + BitOperations.TrailingZeroCount(edges);
                    edges &= edges - 1;
                    foreach (var (dy, half) in jump)
                    {
                        var py = sy + dy;
                        if ((uint)py >= (uint)h) continue;
                        int lo = Math.Max(0, i - half), hi = Math.Min(w - 1, i + half);
                        var carry = 0UL;
                        for (var jw = lo >> 6; jw <= hi >> 6; jw++)
                        {
                            var a = Avail(jw, py) & RangeMask(jw, lo, hi);
                            var starts = a & ~((a << 1) | carry);
                            carry = a >> 63;
                            while (starts != 0)
                            {
                                stack.Push((jw * 64 + BitOperations.TrailingZeroCount(starts), py));
                                starts &= starts - 1;
                            }
                        }
                    }
                }
            }
        }
        return result;
    }

    /// <summary>Bits of word wx that fall inside [lx, rx].</summary>
    private static ulong RangeMask(int wx, int lx, int rx)
    {
        var lo = Math.Max(lx - wx * 64, 0);
        var hi = Math.Min(rx - wx * 64, 63);
        if (hi < lo) return 0;
        var m = hi == 63 ? ulong.MaxValue : (1UL << (hi + 1)) - 1;
        return m & ~((1UL << lo) - 1);
    }
}
