using SkiaSharp;

namespace Midad.Engine;

/// <summary>Clip, when set, limits painting to the current selection (as in Paint.NET).</summary>
public sealed record StrokeSettings(int Size, bool Square, double Opacity, bool HardEdge, bool BorderLock, SKColor Color, bool Erase,
    SelectionMask? Clip = null, Func<uint, bool>? Skip = null);

/// <summary>
/// One brush or eraser stroke. Every pixel's result is computed from its ORIGINAL value
/// (the undo snapshot) and the highest coverage the stroke has given it so far, so
/// overlapping stamps never build up: a 50% stroke is 50% everywhere, like Paint.NET.
/// </summary>
public sealed class Stroke
{

    private const int T = TileBuffer.TileSize;
    private readonly TileBuffer _buf;
    private readonly StrokeSettings _s;
    private readonly TileEditSession _session;
    private readonly Dictionary<(int tx, int ty), byte[]> _coverage = new();
    private readonly bool _lockActive;
    private double _lastX, _lastY;

    public Stroke(TileBuffer buffer, StrokeSettings settings, TileEditSession session, double x, double y)
    {
        _buf = buffer;
        _s = settings;
        _session = session;
        // Drawing WITH a border colour (or erasing nothing special) means you are drawing borders: no lock then.
        _lockActive = settings.BorderLock && (settings.Erase || !IsLocked(settings.Color.Red, settings.Color.Green, settings.Color.Blue, 255));
        _lastX = x;
        _lastY = y;
        StartX = x;
        StartY = y;
        Stamp(x, y);
    }

    /// <summary>Where the stroke began and where it is now (the Annex brush extends its ends to the nearest border).</summary>
    public double StartX { get; }
    public double StartY { get; }
    public double LastX => _lastX;
    public double LastY => _lastY;
    public StrokeSettings Settings => _s;

    public void LineTo(double x, double y)
    {
        var dx = x - _lastX;
        var dy = y - _lastY;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        var step = Math.Max(0.5, _s.Size * 0.2);
        var n = (int)Math.Ceiling(dist / step);
        for (var i = 1; i <= n; i++) Stamp(_lastX + dx * i / n, _lastY + dy * i / n);
        _lastX = x;
        _lastY = y;
    }

    private static bool IsLocked(byte r, byte g, byte b, byte a) => BorderLock.IsLocked(r, g, b, a);

    /// <summary>The pixels this stroke painted (Annex brush).</summary>
    public SelectionMask PaintedMask()
    {
        var m = new SelectionMask(_buf.Width, _buf.Height);
        foreach (var ((tx, ty), cov) in _coverage)
        {
            var bits = new ulong[T * T / 64];
            var any = false;
            for (var i = 0; i < cov.Length; i++)
                if (cov[i] != 0) { bits[i >> 6] |= 1UL << (i & 63); any = true; }
            if (any) m.PutTile(tx, ty, bits);
        }
        return m;
    }

    /// <summary>Pixel-centre snapping: odd sizes centre on a pixel, even sizes on a pixel corner, so edges stay crisp.</summary>
    public static (double cx, double cy) SnapCenter(double x, double y, int size) =>
        size % 2 == 1 ? (Math.Floor(x) + 0.5, Math.Floor(y) + 0.5) : (Math.Round(x), Math.Round(y));

    private void Stamp(double px, double py)
    {
        var size = _s.Size;
        var (cx, cy) = SnapCenter(px, py, size);
        var r = size / 2.0;
        var x0 = Math.Max(0, (int)Math.Floor(cx - r - 1));
        var y0 = Math.Max(0, (int)Math.Floor(cy - r - 1));
        var x1 = Math.Min(_buf.Width - 1, (int)Math.Ceiling(cx + r + 1));
        var y1 = Math.Min(_buf.Height - 1, (int)Math.Ceiling(cy + r + 1));
        if (x1 < x0 || y1 < y0) return;

        for (var ty = y0 / T; ty <= y1 / T; ty++)
        for (var tx = x0 / T; tx <= x1 / T; tx++)
        {
            if (_s.Erase && !_buf.HasTile(tx, ty)) continue; // nothing to erase there
            _session.Touch(tx, ty);
            var before = _session.Before(tx, ty);
            var tile = _buf.GetTile(tx, ty, true)!;
            if (!_coverage.TryGetValue((tx, ty), out var cov)) _coverage[(tx, ty)] = cov = new byte[T * T];

            var changed = false;
            lock (_buf.SyncRoot)
            {
                var span = tile.GetPixelSpan();
                var rowBytes = tile.RowBytes;
                var lx0 = Math.Max(x0, tx * T) - tx * T;
                var lx1 = Math.Min(x1, tx * T + T - 1) - tx * T;
                var ly0 = Math.Max(y0, ty * T) - ty * T;
                var ly1 = Math.Min(y1, ty * T + T - 1) - ty * T;
                for (var ly = ly0; ly <= ly1; ly++)
                {
                    var dyc = ty * T + ly + 0.5 - cy;
                    for (var lx = lx0; lx <= lx1; lx++)
                    {
                        var dxc = tx * T + lx + 0.5 - cx;
                        var c = Coverage(dxc, dyc, r);
                        var ci = ly * T + lx;
                        if (c <= cov[ci]) continue;
                        if (_s.Clip != null && !_s.Clip.Get(tx * T + lx, ty * T + ly)) continue;

                        var o = ly * rowBytes + lx * 4;
                        byte ob = 0, og = 0, or = 0, oa = 0;
                        if (before != null) { ob = before[o]; og = before[o + 1]; or = before[o + 2]; oa = before[o + 3]; }
                        if (_lockActive && IsLocked(or, og, ob, oa)) continue;
                        if (_s.Skip != null && _s.Skip(FloodFill.Straight(((uint)oa << 24) | ((uint)or << 16) | ((uint)og << 8) | ob))) continue;

                        cov[ci] = c;
                        var a = _s.Opacity * c / 255.0; // 0..1 effective strength
                        if (_s.Erase)
                        {
                            var k = 1 - a;
                            span[o] = (byte)Math.Round(ob * k);
                            span[o + 1] = (byte)Math.Round(og * k);
                            span[o + 2] = (byte)Math.Round(or * k);
                            span[o + 3] = (byte)Math.Round(oa * k);
                        }
                        else
                        {
                            var sa = _s.Color.Alpha / 255.0 * a;
                            span[o] = (byte)Math.Round(_s.Color.Blue * sa + ob * (1 - sa));
                            span[o + 1] = (byte)Math.Round(_s.Color.Green * sa + og * (1 - sa));
                            span[o + 2] = (byte)Math.Round(_s.Color.Red * sa + or * (1 - sa));
                            span[o + 3] = (byte)Math.Round(255 * sa + oa * (1 - sa));
                        }
                        changed = true;
                    }
                }
            }
            if (changed) _buf.MarkDirty(tx, ty);
        }
    }

    /// <summary>0..255 coverage of the pixel whose centre is (dx, dy) from the brush centre.</summary>
    private byte Coverage(double dx, double dy, double r)
    {
        if (_s.Square)
            return Math.Abs(dx) <= r && Math.Abs(dy) <= r ? (byte)255 : (byte)0;
        var d = Math.Sqrt(dx * dx + dy * dy);
        if (_s.HardEdge || _s.Size <= 2)
            return d <= r ? (byte)255 : (byte)0;
        var f = Math.Clamp(r - d + 0.5, 0, 1); // 1px soft edge
        return (byte)Math.Round(f * 255);
    }
}

public static class PaintEngine
{
    /// <summary>
    /// Paints (or erases) every pixel of <paramref name="mask"/> with a hard edge, blending from each
    /// pixel's original value. Used by the Paint Bucket and by Delete on a selection.
    /// </summary>
    public static void FillMask(TileBuffer layer, SelectionMask mask, SKColor color, double opacity, bool erase, TileEditSession session)
    {
        const int T = TileBuffer.TileSize;
        var sa = erase ? opacity : color.Alpha / 255.0 * opacity;
        foreach (var (tx, ty) in mask.TileKeys.ToList())
        {
            var bits = mask.TileBits(tx, ty)!;
            if (erase && !layer.HasTile(tx, ty)) continue;
            session.Touch(tx, ty);
            var tile = layer.GetTile(tx, ty, true)!;
            lock (layer.SyncRoot)
            {
                var span = tile.GetPixelSpan();
                for (var ly = 0; ly < T; ly++)
                for (var k = 0; k < T / 64; k++)
                {
                    var w = bits[ly * (T / 64) + k];
                    while (w != 0)
                    {
                        var b = System.Numerics.BitOperations.TrailingZeroCount(w);
                        w &= w - 1;
                        var o = (ly * T + k * 64 + b) * 4;
                        if (erase)
                        {
                            var keep = 1 - sa;
                            for (var c = 0; c < 4; c++) span[o + c] = (byte)Math.Round(span[o + c] * keep);
                        }
                        else
                        {
                            span[o] = (byte)Math.Round(color.Blue * sa + span[o] * (1 - sa));
                            span[o + 1] = (byte)Math.Round(color.Green * sa + span[o + 1] * (1 - sa));
                            span[o + 2] = (byte)Math.Round(color.Red * sa + span[o + 2] * (1 - sa));
                            span[o + 3] = (byte)Math.Round(255 * sa + span[o + 3] * (1 - sa));
                        }
                    }
                }
            }
            layer.MarkDirty(tx, ty);
        }
    }

    /// <summary>
    /// The path a line with joints follows. Sharp: straight segments between the handles.
    /// Curvy: a smooth Catmull-Rom curve through every handle, sampled about every half pixel.
    /// </summary>
    public static List<SKPoint> CurvePoints(IReadOnlyList<SKPoint> p, bool curvy = true)
    {
        if (!curvy || p.Count <= 2) return [.. p];
        var list = new List<SKPoint> { p[0] };
        for (var i = 0; i + 1 < p.Count; i++)
        {
            var p1 = p[i];
            var p2 = p[i + 1];
            var p0 = i > 0 ? p[i - 1] : p1;
            var p3 = i + 2 < p.Count ? p[i + 2] : p2;
            var n = Math.Max(1, (int)Math.Ceiling(SKPoint.Distance(p1, p2) * 2));
            for (var k = 1; k <= n; k++)
            {
                var t = (float)k / n;
                float t2 = t * t, t3 = t2 * t;
                list.Add(new SKPoint(
                    0.5f * (2 * p1.X + (-p0.X + p2.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2 + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t3),
                    0.5f * (2 * p1.Y + (-p0.Y + p2.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2 + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3)));
            }
        }
        return list;
    }

    /// <summary>count points spread evenly (by length) along a polyline.</summary>
    public static List<SKPoint> Resample(IReadOnlyList<SKPoint> path, int count)
    {
        var cum = new double[path.Count];
        for (var i = 1; i < path.Count; i++) cum[i] = cum[i - 1] + SKPoint.Distance(path[i - 1], path[i]);
        var total = cum[^1];
        var result = new List<SKPoint>(count);
        var seg = 1;
        for (var k = 0; k < count; k++)
        {
            var d = count == 1 ? 0 : total * k / (count - 1);
            while (seg < path.Count - 1 && cum[seg] < d) seg++;
            var len = cum[seg] - cum[seg - 1];
            var t = len <= 0 ? 0 : (float)((d - cum[seg - 1]) / len);
            var a = path[seg - 1];
            var b = path[Math.Min(seg, path.Count - 1)];
            result.Add(new SKPoint(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
        }
        return result;
    }

    /// <summary>Reads the straight (non-premultiplied) colour of one map pixel.</summary>
    /// <summary>One pixel of a layer, not premultiplied.</summary>
    public static SKColor Sample(TileBuffer layer, int x, int y)
    {
        if (x < 0 || y < 0 || x >= layer.Width || y >= layer.Height) return SKColors.Transparent;
        var tx = x / TileBuffer.TileSize;
        var ty = y / TileBuffer.TileSize;
        byte b = 0, g = 0, r = 0, a = 0;
        lock (layer.SyncRoot)
        {
            var tile = layer.GetTile(tx, ty, false);
            if (tile != null)
            {
                var o = (y - ty * TileBuffer.TileSize) * tile.RowBytes + (x - tx * TileBuffer.TileSize) * 4;
                var span = tile.GetPixelSpan();
                b = span[o]; g = span[o + 1]; r = span[o + 2]; a = span[o + 3];
            }
        }
        if (a == 0) return SKColors.Transparent;
        return new SKColor((byte)Math.Min(255, r * 255 / a), (byte)Math.Min(255, g * 255 / a), (byte)Math.Min(255, b * 255 / a), a);
    }
}
