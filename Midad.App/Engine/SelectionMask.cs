using System.Numerics;
using SkiaSharp;

namespace Midad.Engine;

public enum SelectionMode { Replace, Add, Subtract, Intersect }

/// <summary>
/// Map-sized selection stored as sparse 512x512 tiles of bits (32 KB per tile).
/// Unselected tiles cost nothing, so even a full 24K selection stays small.
/// Bit layout inside a tile: row r, word k (64 bits) covers x = k*64 .. k*64+63.
/// </summary>
public sealed class SelectionMask
{
    public const int T = TileBuffer.TileSize;
    private const int WordsPerRow = T / 64;
    private readonly Dictionary<(int tx, int ty), ulong[]> _tiles = new();
    private (int tx, int ty) _lastKey = (-1, -1);
    private ulong[]? _lastTile;

    public SelectionMask(int width, int height)
    {
        Width = width;
        Height = height;
        TilesX = (width + T - 1) / T;
        TilesY = (height + T - 1) / T;
    }

    public int Width { get; }
    public int Height { get; }
    public int TilesX { get; }
    public int TilesY { get; }
    public bool IsEmpty => _tiles.Count == 0;
    public IEnumerable<(int tx, int ty)> TileKeys => _tiles.Keys;
    public ulong[]? TileBits(int tx, int ty) => _tiles.GetValueOrDefault((tx, ty));

    private ulong[]? Tile(int tx, int ty, bool create)
    {
        // The last lookup is cached, including a miss, because fills read one tile many times in a row.
        if (_lastKey == (tx, ty) && (_lastTile != null || !create)) return _lastTile;
        if (!_tiles.TryGetValue((tx, ty), out var t) && create)
        {
            t = new ulong[T * WordsPerRow];
            _tiles[(tx, ty)] = t;
        }
        _lastKey = (tx, ty);
        _lastTile = t;
        return t;
    }

    public bool Get(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return false;
        var t = Tile(x >> 9, y >> 9, false);
        if (t == null) return false;
        int lx = x & (T - 1), ly = y & (T - 1);
        return (t[ly * WordsPerRow + (lx >> 6)] & (1UL << (lx & 63))) != 0;
    }

    public void Set(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        var t = Tile(x / T, y / T, true)!;
        int lx = x % T, ly = y % T;
        t[ly * WordsPerRow + (lx >> 6)] |= 1UL << (lx & 63);
    }

    /// <summary>Selects x0..x1 (inclusive) on row y.</summary>
    public void SetSpan(int x0, int x1, int y)
    {
        if ((uint)y >= (uint)Height) return;
        x0 = Math.Max(0, x0);
        x1 = Math.Min(Width - 1, x1);
        for (var x = x0; x <= x1;)
        {
            var t = Tile(x / T, y / T, true)!;
            var lx = x % T;
            var lend = Math.Min(T - 1, lx + (x1 - x));
            var row = (y % T) * WordsPerRow;
            for (var i = lx; i <= lend;)
            {
                var bit = i & 63;
                var n = Math.Min(64 - bit, lend - i + 1);
                var mask = n == 64 ? ulong.MaxValue : ((1UL << n) - 1) << bit;
                t[row + (i >> 6)] |= mask;
                i += n;
            }
            x += lend - lx + 1;
        }
    }

    /// <summary>Selects one whole tile (clipped to the map edge).</summary>
    public void SetTile(int tx, int ty)
    {
        var y1 = Math.Min(Height, ty * T + T);
        for (var y = ty * T; y < y1; y++) SetSpan(tx * T, tx * T + T - 1, y);
    }

    /// <summary>The same shape moved by (dx, dy); parts that leave the map are dropped.</summary>
    public SelectionMask Translate(int dx, int dy)
    {
        var r = new SelectionMask(Width, Height);
        foreach (var ((tx, ty), bits) in _tiles)
        for (var ly = 0; ly < T; ly++)
        for (var k = 0; k < WordsPerRow; k++)
        {
            var w = bits[ly * WordsPerRow + k];
            var x0 = tx * T + k * 64;
            while (w != 0)
            {
                var b = BitOperations.TrailingZeroCount(w);
                var rest = w >> b;
                var len = rest == ulong.MaxValue ? 64 - b : BitOperations.TrailingZeroCount(~rest);
                r.SetSpan(x0 + b + dx, x0 + b + len - 1 + dx, ty * T + ly + dy);
                w = len + b >= 64 ? 0 : w & ~(((1UL << len) - 1) << b);
            }
        }
        return r;
    }

    /// <summary>Every pixel that is not fully transparent in <paramref name="buffer"/>.</summary>
    public static SelectionMask FromAlpha(TileBuffer buffer)
    {
        var r = new SelectionMask(buffer.Width, buffer.Height);
        lock (buffer.SyncRoot)
            foreach (var (tx, ty) in buffer.Keys())
            {
                var tile = buffer.GetTile(tx, ty, false);
                if (tile == null) continue;
                var px = tile.GetPixelSpan();
                var bits = new ulong[T * WordsPerRow];
                var any = false;
                for (var i = 0; i < T * T; i++)
                    if (px[i * 4 + 3] != 0) { bits[i / 64] |= 1UL << (i & 63); any = true; }
                if (any) r.PutTile(tx, ty, bits);
            }
        return r;
    }

    public static SelectionMask All(int width, int height)
    {
        var m = new SelectionMask(width, height);
        for (var ty = 0; ty < m.TilesY; ty++)
        for (var tx = 0; tx < m.TilesX; tx++) m.SetTile(tx, ty);
        return m;
    }

    private void RemoveEmptyTiles()
    {
        foreach (var k in _tiles.Where(kv => kv.Value.All(w => w == 0)).Select(kv => kv.Key).ToList()) _tiles.Remove(k);
        _lastTile = null;
        _lastKey = (-1, -1);
    }

    /// <summary>Combines a new shape with the existing selection using Paint.NET's modes.</summary>
    public static SelectionMask Combine(SelectionMask? current, SelectionMask shape, SelectionMode mode)
    {
        if (current == null || mode == SelectionMode.Replace) return shape;
        var result = new SelectionMask(shape.Width, shape.Height);
        var keys = mode switch
        {
            SelectionMode.Add => current._tiles.Keys.Union(shape._tiles.Keys),
            SelectionMode.Subtract => current._tiles.Keys,
            _ => current._tiles.Keys.Intersect(shape._tiles.Keys),
        };
        foreach (var k in keys.ToList())
        {
            var a = current._tiles.GetValueOrDefault(k);
            var b = shape._tiles.GetValueOrDefault(k);
            var r = new ulong[T * WordsPerRow];
            for (var i = 0; i < r.Length; i++)
            {
                ulong wa = a?[i] ?? 0, wb = b?[i] ?? 0;
                r[i] = mode switch
                {
                    SelectionMode.Add => wa | wb,
                    SelectionMode.Subtract => wa & ~wb,
                    _ => wa & wb,
                };
            }
            result._tiles[k] = r;
        }
        result.RemoveEmptyTiles();
        return result;
    }

    public long CountPixels() => _tiles.Values.Sum(t => t.Sum(w => (long)BitOperations.PopCount(w)));

    /// <summary>Rasterizes a closed polygon (even-odd rule, pixel centres) into a new mask.</summary>
    public static SelectionMask FromPolygon(IReadOnlyList<SKPoint> pts, int width, int height)
    {
        var m = new SelectionMask(width, height);
        if (pts.Count < 3) return m;
        var minY = Math.Max(0, (int)Math.Floor(pts.Min(p => p.Y)));
        var maxY = Math.Min(height - 1, (int)Math.Ceiling(pts.Max(p => p.Y)));
        var xs = new List<double>();
        for (var y = minY; y <= maxY; y++)
        {
            var sy = y + 0.5;
            xs.Clear();
            for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++)
            {
                double y0 = pts[j].Y, y1 = pts[i].Y;
                if ((y0 <= sy && y1 > sy) || (y1 <= sy && y0 > sy))
                    xs.Add(pts[j].X + (sy - y0) / (y1 - y0) * (pts[i].X - pts[j].X));
            }
            xs.Sort();
            for (var k = 0; k + 1 < xs.Count; k += 2)
            {
                var x0 = (int)Math.Ceiling(xs[k] - 0.5);
                var x1 = (int)Math.Floor(xs[k + 1] - 0.5);
                if (x1 >= x0) m.SetSpan(x0, x1, y);
            }
        }
        return m;
    }

    // ---------------- Word access (used by the flood fill) ----------------

    /// <summary>The 64 bits covering x = wx*64 .. wx*64+63 on row y (0 outside the map or for an empty tile).</summary>
    public ulong Word(int wx, int y)
    {
        if (wx < 0 || (uint)y >= (uint)Height || wx * 64 >= Width) return 0;
        var t = Tile(wx >> 3, y >> 9, false);
        return t == null ? 0 : t[(y & (T - 1)) * WordsPerRow + (wx & 7)];
    }

    /// <summary>Puts a whole tile of bits in place (the array is kept, not copied).</summary>
    public void PutTile(int tx, int ty, ulong[] bits)
    {
        _tiles[(tx, ty)] = bits;
        _lastKey = (-1, -1);
        _lastTile = null;
    }

    /// <summary>
    /// A smaller mask, 1/f the size (f = 4, 16 or 64): a cell is selected when at least half its
    /// pixels are. Used to draw the marching ants cheaply when zoomed far out.
    /// </summary>
    public SelectionMask Downsample(int f)
    {
        var m = new SelectionMask((Width + f - 1) / f, (Height + f - 1) / f);
        var n = T / f;                      // cells per tile side
        var groupMask = f == 64 ? ulong.MaxValue : (1UL << f) - 1;
        var half = f * f / 2;
        var counts = new int[n * n];
        foreach (var ((tx, ty), bits) in _tiles)
        {
            Array.Clear(counts);
            for (var r = 0; r < T; r++)
            {
                var row = (r / f) * n;
                for (var k = 0; k < WordsPerRow; k++)
                {
                    var w = bits[r * WordsPerRow + k];
                    if (w == 0) continue;
                    for (var g = 0; g < 64 / f; g++)
                        counts[row + (k * 64) / f + g] += BitOperations.PopCount((w >> (g * f)) & groupMask);
                }
            }
            int cx0 = tx * n, cy0 = ty * n;
            for (var cy = 0; cy < n; cy++)
            {
                var runStart = -1;
                for (var cx = 0; cx <= n; cx++)
                {
                    var on = cx < n && counts[cy * n + cx] >= half && counts[cy * n + cx] > 0;
                    if (on && runStart < 0) runStart = cx;
                    else if (!on && runStart >= 0) { m.SetSpan(cx0 + runStart, cx0 + cx - 1, cy0 + cy); runStart = -1; }
                }
            }
        }
        return m;
    }

    /// <summary>Outline of the whole selection as one path (map coordinates).</summary>
    public SKPath BuildOutline()
    {
        var path = new SKPath();
        foreach (var key in _tiles.Keys)
        {
            using var t = BuildTileOutline(key.tx, key.ty);
            path.AddPath(t);
        }
        return path;
    }

    /// <summary>
    /// Outline segments that belong to one tile: one segment per boundary between a selected
    /// and an unselected pixel (horizontal runs merged). Computed with 64-bit word operations so
    /// large flat selections are fast.
    /// </summary>
    public SKPath BuildTileOutline(int tx, int ty)
    {
        var path = new SKPath();
        var bits = _tiles[(tx, ty)];
        {
            var above = _tiles.GetValueOrDefault((tx, ty - 1));
            var below = _tiles.GetValueOrDefault((tx, ty + 1));
            var left = _tiles.GetValueOrDefault((tx - 1, ty));
            var rightMissing = !_tiles.ContainsKey((tx + 1, ty));
            int ox = tx * T, oy = ty * T;

            // Horizontal edges: row y versus the row above it.
            var rows = below == null ? T + 1 : T;
            for (var r = 0; r < rows; r++)
            {
                for (var k = 0; k < WordsPerRow; k++)
                {
                    var cur = r < T ? bits[r * WordsPerRow + k] : 0;
                    var prev = r > 0 ? bits[(r - 1) * WordsPerRow + k] : above?[(T - 1) * WordsPerRow + k] ?? 0;
                    if (r == T && below != null) continue;
                    var diff = cur ^ prev;
                    while (diff != 0)
                    {
                        var start = BitOperations.TrailingZeroCount(diff);
                        var run = BitOperations.TrailingZeroCount(~(diff >> start));
                        if (start + run > 64) run = 64 - start;
                        var x = ox + k * 64 + start;
                        path.MoveTo(x, oy + r);
                        path.LineTo(x + run, oy + r);
                        diff = run == 64 ? 0 : diff & ~(((run == 64 ? ulong.MaxValue : (1UL << run) - 1)) << start);
                    }
                }
            }

            // Vertical edges: pixel x versus pixel x-1 on the same row.
            for (var r = 0; r < T; r++)
            {
                var carry = left != null ? left[r * WordsPerRow + WordsPerRow - 1] >> 63 : 0UL;
                for (var k = 0; k < WordsPerRow; k++)
                {
                    var w = bits[r * WordsPerRow + k];
                    var v = w ^ ((w << 1) | carry);
                    carry = w >> 63;
                    while (v != 0)
                    {
                        var b = BitOperations.TrailingZeroCount(v);
                        var x = ox + k * 64 + b;
                        path.MoveTo(x, oy + r);
                        path.LineTo(x, oy + r + 1);
                        v &= v - 1;
                    }
                }
                if (rightMissing && carry != 0)
                {
                    path.MoveTo(ox + T, oy + r);
                    path.LineTo(ox + T, oy + r + 1);
                }
            }
        }
        return path;
    }
}
