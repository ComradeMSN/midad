using System.Collections.Concurrent;
using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// Occupation stripes of a layer (spec 6.3). The layer's pixels stay flat colour regions (so the
/// Magic Wand takes a whole zone in one click); the stripes are drawn on top when the map is drawn,
/// so their width, gap, angle and colours stay editable. Stripe 1 is the region's own colour,
/// stripes 2 and 3 (optional) other colours, then a see-through gap.
/// </summary>
public sealed record StripeStyle(int Width = 8, int Gap = 8, double Angle = 45, string? Color2 = null, string? Color3 = null)
{
    public int ColorCount => Color3 != null && Color2 != null ? 3 : Color2 != null ? 2 : 1;
    public int Period => Math.Max(1, Width) * ColorCount + Math.Max(0, Gap);
}

public static class Stripes
{
    private const int T = TileBuffer.TileSize;
    private static readonly ConcurrentDictionary<StripeStyle, (SKImage? Colors, SKImage? Gaps)> Cache = new();

    private static (SKImage? Colors, SKImage? Gaps) Patterns(StripeStyle s) => Cache.GetOrAdd(s, st =>
    {
        int w = Math.Max(1, st.Width), p = st.Period, n = st.ColorCount;
        SKImage? colors = null, gaps = null;
        if (n > 1)
        {
            using var b = new SKBitmap(new SKImageInfo(p, 1, SKColorType.Bgra8888, SKAlphaType.Premul));
            b.Erase(SKColors.Transparent);
            var c2 = SKColor.Parse(st.Color2!);
            var c3 = st.Color3 != null ? SKColor.Parse(st.Color3) : c2;
            for (var x = w; x < w * n; x++) b.SetPixel(x, 0, x < 2 * w ? c2.WithAlpha(255) : c3.WithAlpha(255));
            b.SetImmutable();
            colors = SKImage.FromBitmap(b);
        }
        if (st.Gap > 0)
        {
            using var b = new SKBitmap(new SKImageInfo(p, 1, SKColorType.Bgra8888, SKAlphaType.Premul));
            b.Erase(SKColors.Transparent);
            for (var x = w * n; x < p; x++) b.SetPixel(x, 0, SKColors.Black);
            b.SetImmutable();
            gaps = SKImage.FromBitmap(b);
        }
        return (colors, gaps);
    });

    private static float AxisFactor(double angle)
    {
        var r = angle * Math.PI / 180;
        return (float)(Math.Abs(Math.Cos(r)) + Math.Abs(Math.Sin(r)));
    }

    /// <summary>Draws a striped layer's tile (like DrawTileUncached, with the layer's alpha and blend in paint).</summary>
    public static bool DrawTile(SKCanvas canvas, TileBuffer buffer, StripeStyle s, int tx, int ty, SKRect dst, SKSamplingOptions sampling, SKPaint? paint)
    {
        if (!buffer.HasTile(tx, ty)) return false;
        var k = dst.Width / T;
        // pattern space = the map's own pixels, turned by the angle: the same stripes at every tile and zoom
        var m = SKMatrix.CreateTranslation(dst.Left, dst.Top)
            .PreConcat(SKMatrix.CreateScale(k, k))
            .PreConcat(SKMatrix.CreateTranslation(-tx * T, -ty * T))
            .PreConcat(SKMatrix.CreateRotationDegrees((float)s.Angle))
            // widths count pixels along a row / column, not across the slant (per the user): a 1 px
            // stripe is then a connected staircase at every angle, never pixels touching only at corners
            .PreConcat(SKMatrix.CreateScale(AxisFactor(s.Angle), 1));
        var (colors, gaps) = Patterns(s);
        canvas.SaveLayer(dst, paint);
        canvas.ClipRect(dst);
        buffer.DrawTileUncached(canvas, tx, ty, dst, sampling);
        var nearest = new SKSamplingOptions(SKFilterMode.Nearest);
        if (colors != null)
        {
            using var sh = colors.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, nearest, m);
            using var p = new SKPaint { Shader = sh, BlendMode = SKBlendMode.SrcATop };
            canvas.DrawRect(dst, p);
        }
        if (gaps != null)
        {
            using var sh = gaps.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, nearest, m);
            using var p = new SKPaint { Shader = sh, BlendMode = SKBlendMode.DstOut };
            canvas.DrawRect(dst, p);
        }
        canvas.Restore();
        return true;
    }
}
