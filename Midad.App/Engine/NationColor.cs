using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// The territory colour under a placed flag (per the user: the nation's colour, so Midad knows "this colour =
/// USSR" for later work such as automatic state labels). The map layers under the flag's box are read and the
/// most common colour wins; borders (black, red, Border-Lock colours), the sea and see-through pixels never count.
/// </summary>
public static class NationColor
{
    private const int T = TileBuffer.TileSize;

    /// <summary>The default sea colour (slate blue): never a nation's colour.</summary>
    public static readonly SKColor Sea = SKColor.Parse("#34587C");

    /// <summary>
    /// The most common colour of <paramref name="layers"/> inside <paramref name="area"/> (drawn over
    /// <paramref name="background"/>), skipping borders, sea and see-through pixels. When the box holds none,
    /// it looks again in a box three times as large. Null when there is no land colour at all.
    /// </summary>
    public static SKColor? Learn(RenderLayer[] layers, int width, int height, SKRectI area, SKColor background)
    {
        if (layers.Length == 0) return null;
        return Majority(layers, width, height, area, background)
            ?? Majority(layers, width, height, SKRectI.Inflate(area, area.Width, area.Height), background);
    }

    /// <summary>True for colours that are never a nation: borders, locked colours, the sea, see-through.</summary>
    public static bool Ignored(SKColor c, SKColor background)
    {
        if (c.Alpha < 200) return true;
        if (BorderLock.IsLocked(c.Red, c.Green, c.Blue, c.Alpha)) return true;
        if (Near(c, Sea, 10)) return true;
        // a map without a base layer: the empty background is the sea
        if (background.Alpha > 0 && Near(c, background, 3) && Near(background, Sea, 40)) return true;
        return false;
    }

    private static bool Near(SKColor a, SKColor b, int d) =>
        Math.Abs(a.Red - b.Red) <= d && Math.Abs(a.Green - b.Green) <= d && Math.Abs(a.Blue - b.Blue) <= d;

    private static SKColor? Majority(RenderLayer[] layers, int width, int height, SKRectI area, SKColor background)
    {
        area = SKRectI.Intersect(area, SKRectI.Create(0, 0, width, height));
        if (area.Width <= 0 || area.Height <= 0) return null;
        // very large boxes are read every few pixels (a 2000 px flag needs no 4 million reads)
        var step = Math.Max(1, (int)Math.Sqrt((double)area.Width * area.Height / 250_000));
        using var bmp = new SKBitmap(new SKImageInfo(area.Width, area.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(background);
            var sampling = new SKSamplingOptions(SKFilterMode.Nearest);
            for (var ty = area.Top / T; ty <= (area.Bottom - 1) / T; ty++)
            for (var tx = area.Left / T; tx <= (area.Right - 1) / T; tx++)
            {
                var dst = SKRect.Create(tx * T - area.Left, ty * T - area.Top, T, T);
                c.Save();
                c.ClipRect(dst);
                CanvasDocument.CompositeTile(c, layers, tx, ty, dst, sampling);
                c.Restore();
            }
        }
        var counts = new Dictionary<uint, int>();
        var px = bmp.GetPixelSpan();
        var stride = bmp.RowBytes;
        for (var y = 0; y < area.Height; y += step)
        for (var x = 0; x < area.Width; x += step)
        {
            var o = y * stride + x * 4;
            var col = new SKColor(px[o + 2], px[o + 1], px[o], px[o + 3]);
            if (Ignored(col, background)) continue;
            var key = (uint)col;
            counts[key] = counts.TryGetValue(key, out var k) ? k + 1 : 1;
        }
        if (counts.Count == 0) return null;
        var best = counts.MaxBy(kv => kv.Value).Key;
        var bc = new SKColor(best);
        return new SKColor(bc.Red, bc.Green, bc.Blue);
    }
}
