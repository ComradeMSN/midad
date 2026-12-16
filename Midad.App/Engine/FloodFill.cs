namespace Midad.Engine;

/// <summary>
/// Fast read-only pixel access for fills (UI thread only; the render thread never writes tiles).
/// Pixels are returned as packed BGRA: 0xAARRGGBB, premultiplied, as stored in the tiles.
/// </summary>
public sealed unsafe class TileReader(TileBuffer buffer)
{
    private const int T = TileBuffer.TileSize;
    private readonly Dictionary<(int, int), IntPtr> _ptrs = new();
    private int _ltx = -1, _lty = -1;
    private uint* _lp;

    public uint Get(int x, int y)
    {
        int tx = x >> 9, ty = y >> 9; // T = 512
        if (tx != _ltx || ty != _lty)
        {
            if (!_ptrs.TryGetValue((tx, ty), out var p))
            {
                var tile = buffer.GetTile(tx, ty, false);
                p = tile?.GetPixels() ?? IntPtr.Zero;
                _ptrs[(tx, ty)] = p;
            }
            _ltx = tx;
            _lty = ty;
            _lp = (uint*)p;
        }
        return _lp == null ? 0u : _lp[((y & (T - 1)) << 9) + (x & (T - 1))];
    }
}

/// <summary>Bucket / Magic Wand region finder with Tolerance, Contiguous and Gap Jump.</summary>
public static class FloodFill
{
    /// <summary>Paint.NET-style tolerance: the largest per-channel difference allowed, 0..100%.</summary>
    private static bool Near(uint a, uint b, int tol)
    {
        if (a == b) return true;
        if (tol == 0) return false;
        for (var s = 0; s < 32; s += 8)
            if (Math.Abs((int)((a >> s) & 0xFF) - (int)((b >> s) & 0xFF)) > tol) return false;
        return true;
    }

    private static bool IsLockedPixel(uint c) => c == 0xFF000000u || c == 0xFFFF0000u; // opaque black, opaque red

    /// <summary>
    /// Finds every pixel matching the colour at (x, y).
    /// gapJump: 0 = strict 4-way fill; N &gt; 0 = also reach matching pixels up to N+1 pixels away
    /// across a thin barrier (so 1 jumps 1px hairlines and diagonal pinches, 9px borders still block).
    /// Barrier pixels themselves are never included. lockBorders excludes opaque black / red pixels.
    /// </summary>
    public static SelectionMask Find(TileBuffer layer, int x, int y, double tolerancePercent, bool contiguous, int gapJump, bool lockBorders)
    {
        var w = layer.Width;
        var h = layer.Height;
        var result = new SelectionMask(w, h);
        if ((uint)x >= (uint)w || (uint)y >= (uint)h) return result;
        var rd = new TileReader(layer);
        var target = rd.Get(x, y);
        var tol = (int)Math.Round(Math.Clamp(tolerancePercent, 0, 100) / 100.0 * 255);
        var lockOn = lockBorders && !IsLockedPixel(target);
        bool Match(int px, int py)
        {
            var c = rd.Get(px, py);
            return Near(c, target, tol) && !(lockOn && IsLockedPixel(c));
        }

        if (!contiguous)
        {
            GlobalFind(layer, result, Near(0u, target, tol), Match);
            return result;
        }

        // Gap Jump neighbourhood: every offset within radius N+1 (excluding the plain 4-neighbours).
        var jump = new List<(int dx, int dy)>();
        if (gapJump > 0)
        {
            var r = gapJump + 1;
            for (var dy = -r; dy <= r; dy++)
            for (var dx = -r; dx <= r; dx++)
                if (dx * dx + dy * dy <= r * r && Math.Abs(dx) + Math.Abs(dy) > 1) jump.Add((dx, dy));
        }

        var above = new bool[w];
        var below = new bool[w];
        var stack = new Stack<(int x, int y)>();
        stack.Push((x, y));
        while (stack.Count > 0)
        {
            var (sx, sy) = stack.Pop();
            if (result.Get(sx, sy) || !Match(sx, sy)) continue;
            var lx = sx;
            while (lx > 0 && !result.Get(lx - 1, sy) && Match(lx - 1, sy)) lx--;
            var rx = sx;
            while (rx < w - 1 && !result.Get(rx + 1, sy) && Match(rx + 1, sy)) rx++;
            result.SetSpan(lx, rx, sy);

            // Scan the rows above and below once; the match flags are reused by the Gap Jump edge test.
            for (var side = 0; side < 2; side++)
            {
                var ny = side == 0 ? sy - 1 : sy + 1;
                var flags = side == 0 ? above : below;
                if ((uint)ny >= (uint)h)
                {
                    Array.Fill(flags, true, lx, rx - lx + 1); // the map edge is not a barrier to jump from
                    continue;
                }
                var inRun = false;
                for (var i = lx; i <= rx; i++)
                {
                    var m = flags[i] = Match(i, ny);
                    var ok = m && !result.Get(i, ny);
                    if (ok && !inRun) stack.Push((i, ny));
                    inRun = ok;
                }
            }

            if (jump.Count == 0) continue;
            for (var i = lx; i <= rx; i++)
            {
                // Only pixels touching a barrier can jump.
                if (i != lx && i != rx && above[i] && below[i]) continue;
                foreach (var (dx, dy) in jump)
                {
                    int px = i + dx, py = sy + dy;
                    if ((uint)px >= (uint)w || (uint)py >= (uint)h) continue;
                    if (!result.Get(px, py) && Match(px, py)) stack.Push((px, py));
                }
            }
        }
        return result;
    }

    private static void GlobalFind(TileBuffer layer, SelectionMask result, bool emptyMatches, Func<int, int, bool> match)
    {
        const int T = TileBuffer.TileSize;
        for (var ty = 0; ty < result.TilesY; ty++)
        for (var tx = 0; tx < result.TilesX; tx++)
        {
            if (!layer.HasTile(tx, ty))
            {
                // An unpainted tile is all transparent: it matches only if transparent is within tolerance.
                if (emptyMatches) result.SetTile(tx, ty);
                continue;
            }
            var y1 = Math.Min(layer.Height, ty * T + T);
            var x1 = Math.Min(layer.Width, tx * T + T);
            for (var y = ty * T; y < y1; y++)
            {
                var runStart = -1;
                for (var x = tx * T; x <= x1; x++)
                {
                    var ok = x < x1 && match(x, y);
                    if (ok && runStart < 0) runStart = x;
                    else if (!ok && runStart >= 0) { result.SetSpan(runStart, x - 1, y); runStart = -1; }
                }
            }
        }
    }
}
