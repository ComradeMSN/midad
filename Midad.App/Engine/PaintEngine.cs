using SkiaSharp;

namespace Midad.Engine;

public sealed record StrokeSettings(int Size, bool Square, double Opacity, bool HardEdge, bool BorderLock, SKColor Color, bool Erase);

/// <summary>
/// One brush or eraser stroke. Every pixel's result is computed from its ORIGINAL value
/// (the undo snapshot) and the highest coverage the stroke has given it so far, so
/// overlapping stamps never build up: a 50% stroke is 50% everywhere, like Paint.NET.
/// </summary>
public sealed class Stroke
{
    /// <summary>Colours protected by Border-Lock (borders and frontlines).</summary>
    public static readonly SKColor[] LockedColors = [SKColors.Black, new SKColor(255, 0, 0)];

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
        Stamp(x, y);
    }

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

    private static bool IsLocked(byte r, byte g, byte b, byte a) =>
        a == 255 && LockedColors.Any(c => c.Red == r && c.Green == g && c.Blue == b);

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

                        var o = ly * rowBytes + lx * 4;
                        byte ob = 0, og = 0, or = 0, oa = 0;
                        if (before != null) { ob = before[o]; og = before[o + 1]; or = before[o + 2]; oa = before[o + 3]; }
                        if (_lockActive && oa == 255 && IsLocked(or, og, ob, oa)) continue;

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
    /// <summary>Reads the straight (non-premultiplied) colour of one map pixel.</summary>
    public static SKColor Sample(TileBuffer layer, SKColor background, int x, int y, bool merged)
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
        if (merged)
        {
            // Layer (premultiplied) over the opaque background.
            var k = 1 - a / 255.0;
            return new SKColor((byte)Math.Round(r + background.Red * k), (byte)Math.Round(g + background.Green * k),
                (byte)Math.Round(b + background.Blue * k), 255);
        }
        if (a == 0) return SKColors.Transparent;
        return new SKColor((byte)Math.Min(255, r * 255 / a), (byte)Math.Min(255, g * 255 / a), (byte)Math.Min(255, b * 255 / a), a);
    }
}
