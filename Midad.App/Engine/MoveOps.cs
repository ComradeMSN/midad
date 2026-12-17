using SkiaSharp;

namespace Midad.Engine;

/// <summary>Pixel moving, copying and pasting on sparse tile buffers.</summary>
public static class MoveOps
{
    private const int T = TileBuffer.TileSize;

    /// <summary>A copy of the pixels of <paramref name="layer"/> inside <paramref name="mask"/> (null = all).</summary>
    public static TileBuffer Lift(TileBuffer layer, SelectionMask? mask)
    {
        var f = new TileBuffer(layer.Width, layer.Height);
        foreach (var (tx, ty) in layer.Keys())
        {
            var bits = mask?.TileBits(tx, ty);
            if (mask != null && bits == null) continue;
            var src = layer.GetTile(tx, ty, false);
            if (src == null) continue;
            var dst = f.GetTile(tx, ty, true)!;
            lock (layer.SyncRoot)
            {
                var s = src.GetPixelSpan();
                var d = dst.GetPixelSpan();
                if (bits == null) s.CopyTo(d);
                else
                    for (var i = 0; i < T * T; i++)
                        if ((bits[i >> 6] & (1UL << (i & 63))) != 0)
                        {
                            var o = i * 4;
                            d[o] = s[o]; d[o + 1] = s[o + 1]; d[o + 2] = s[o + 2]; d[o + 3] = s[o + 3];
                        }
            }
            dst.NotifyPixelsChanged();
        }
        f.Compact();
        return f;
    }

    /// <summary>Draws <paramref name="src"/> over <paramref name="layer"/> moved by (dx, dy).</summary>
    public static void Stamp(TileBuffer layer, TileBuffer src, int dx, int dy, TileEditSession session)
    {
        foreach (var (sx, sy) in src.Keys())
        {
            var srcTile = src.GetTile(sx, sy, false);
            if (srcTile == null) continue;
            using var image = SKImage.FromBitmap(srcTile);
            var x = sx * T + dx;
            var y = sy * T + dy;
            int tx0 = Math.Max(0, FloorDiv(x, T)), ty0 = Math.Max(0, FloorDiv(y, T));
            int tx1 = Math.Min(layer.TilesX - 1, FloorDiv(x + T - 1, T)), ty1 = Math.Min(layer.TilesY - 1, FloorDiv(y + T - 1, T));
            for (var ty = ty0; ty <= ty1; ty++)
            for (var tx = tx0; tx <= tx1; tx++)
            {
                session.Touch(tx, ty);
                var tile = layer.GetTile(tx, ty, true)!;
                lock (layer.SyncRoot)
                {
                    using var c = new SKCanvas(tile);
                    c.DrawImage(image, x - tx * T, y - ty * T);
                }
                layer.MarkDirty(tx, ty);
            }
        }
    }

    private static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    /// <summary>Smallest rectangle holding every non-transparent pixel (empty when there is none).</summary>
    public static SKRectI Bounds(TileBuffer buf)
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        foreach (var (tx, ty) in buf.Keys())
        {
            var tile = buf.GetTile(tx, ty, false);
            if (tile == null) continue;
            lock (buf.SyncRoot)
            {
                var p = tile.GetPixelSpan();
                for (var ly = 0; ly < T; ly++)
                for (var lx = 0; lx < T; lx++)
                {
                    if (p[(ly * T + lx) * 4 + 3] == 0) continue;
                    int X = tx * T + lx, Y = ty * T + ly;
                    if (X < x0) x0 = X; if (X > x1) x1 = X;
                    if (Y < y0) y0 = Y; if (Y > y1) y1 = Y;
                }
            }
        }
        return x1 < 0 ? SKRectI.Empty : new SKRectI(x0, y0, x1 + 1, y1 + 1);
    }

    /// <summary>The pixels inside <paramref name="r"/> as a PNG (for the Windows clipboard).</summary>
    public static byte[] EncodePng(TileBuffer buf, SKRectI r)
    {
        using var bmp = new SKBitmap(new SKImageInfo(r.Width, r.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(SKColors.Transparent);
            foreach (var (tx, ty) in buf.Keys())
            {
                var tile = buf.GetTile(tx, ty, false);
                if (tile == null) continue;
                lock (buf.SyncRoot) c.DrawBitmap(tile, tx * T - r.Left, ty * T - r.Top);
            }
        }
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>An image placed at (x, y) on an empty buffer of the map's size.</summary>
    public static TileBuffer FromImage(SKBitmap image, int width, int height, int x, int y)
    {
        var f = new TileBuffer(width, height);
        f.DrawRegion(new SKRectI(Math.Max(0, x), Math.Max(0, y), Math.Min(width, x + image.Width), Math.Min(height, y + image.Height)),
            c => c.DrawBitmap(image, x, y));
        return f;
    }
}
