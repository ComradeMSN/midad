using SkiaSharp;

namespace Midad.Engine;

/// <summary>Settings of a live Border Glow layer (saved with the map).</summary>
public sealed class GlowSettings
{
    /// <summary>Border / coastline colours the glow comes from.</summary>
    public List<string> Colors { get; set; } = ["#000000", "#FF0000"];
    /// <summary>How close a pixel must be to one of <see cref="Colors"/>, 0..100 %.</summary>
    public int Tolerance { get; set; } = 10;
    /// <summary>How far the glow spreads, in pixels.</summary>
    public int Radius { get; set; } = 5;
    /// <summary>How dense the glow is, 100..400 %.</summary>
    public int Strength { get; set; } = 100;
    /// <summary>Old single glow colour (files from before each colour glowed in its own colour).</summary>
    public string Color { get; set; } = "#000000";
    /// <summary>The map layer the glow comes from, by name (the same name in every era); null = each era's main map layer.</summary>
    public string? Source { get; set; }
    /// <summary>Only on land: no glow over pixels of the sea colour.</summary>
    public bool LandOnly { get; set; }
    /// <summary>The sea colour Land Only leaves out.</summary>
    public string Sea { get; set; } = "#34587C";

    public GlowSettings Clone() => new()
    {
        Colors = [.. Colors], Tolerance = Tolerance, Radius = Radius, Strength = Strength, Color = Color, LandOnly = LandOnly, Sea = Sea, Source = Source,
    };

    /// <summary>Pixels the glow reaches beyond its source (blur kernel size).</summary>
    public int Apron => (int)Math.Ceiling(Sigma * 3) + 1;
    public float Sigma => Math.Max(0.5f, Radius / 2f);
}

/// <summary>
/// Live Border Glow (spec 6.2): pixels of the chosen border colours, taken from the map layers
/// under it, blurred into a soft 0,0 shadow / glow around the lines. The lines themselves stay clear.
/// </summary>
public static class GlowFx
{
    private const int T = TileBuffer.TileSize;

    private static uint ParseRgb(string hex) => SKColor.TryParse(hex, out var c) ? ((uint)c.Red << 16) | ((uint)c.Green << 8) | c.Blue : 0;

    /// <summary>Glow pixels of tile (tx, ty), premultiplied BGRA, or null when the tile has no glow.</summary>
    public static byte[]? RenderTile(RenderLayer[] sources, GlowSettings s, int tx, int ty)
    {
        if (sources.Length == 0 || s.Colors.Count == 0) return null;
        var a = s.Apron;
        var size = T + 2 * a;
        int ox = tx * T - a, oy = ty * T - a;

        // 1. the map under the glow, with an apron around the tile
        using var src = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        src.Erase(SKColors.Transparent);
        var any = false;
        using (var c = new SKCanvas(src))
        {
            var sampling = new SKSamplingOptions(SKFilterMode.Nearest);
            for (var ny = ty - 1; ny <= ty + 1; ny++)
            for (var nx = tx - 1; nx <= tx + 1; nx++)
            {
                if (nx < 0 || ny < 0) continue;
                any |= CanvasDocument.CompositeTile(c, sources, nx, ny, SKRect.Create(nx * T - ox, ny * T - oy, T, T), sampling);
            }
        }
        if (!any) return null;

        // 2. the border pixels, as the glow colour
        var targets = s.Colors.Select(ParseRgb).ToArray();
        var tol = (int)Math.Round(s.Tolerance * 255 / 100.0);
        // each border colour glows in its own colour (per the user: red borders red, black borders black)
        var mask = new byte[size * size]; // 0 = no line, else 1 + index of the colour
        var span = src.GetPixelSpan();
        var found = false;
        for (var i = 0; i < size * size; i++)
        {
            var al = span[i * 4 + 3];
            if (al < 128) continue;
            int b = span[i * 4] * 255 / al, g = span[i * 4 + 1] * 255 / al, r = span[i * 4 + 2] * 255 / al;
            for (var ti = 0; ti < targets.Length; ti++)
            {
                var t = targets[ti];
                if (Math.Abs(r - (int)(t >> 16 & 255)) <= tol && Math.Abs(g - (int)(t >> 8 & 255)) <= tol && Math.Abs(b - (int)(t & 255)) <= tol)
                {
                    mask[i] = (byte)(1 + ti);
                    found = true;
                    break;
                }
            }
        }
        if (!found) return null;

        using var lines = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        var lp = lines.GetPixelSpan();
        for (var i = 0; i < size * size; i++)
        {
            if (mask[i] == 0) continue;
            var t = targets[mask[i] - 1];
            lp[i * 4] = (byte)(t & 255); lp[i * 4 + 1] = (byte)(t >> 8 & 255); lp[i * 4 + 2] = (byte)(t >> 16 & 255); lp[i * 4 + 3] = 255;
        }
        lines.NotifyPixelsChanged();

        // 3. blurred into the tile
        using var outBmp = new SKBitmap(new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul));
        outBmp.Erase(SKColors.Transparent);
        using (var c = new SKCanvas(outBmp))
        using (var img = SKImage.FromBitmap(lines))
        using (var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(s.Sigma, s.Sigma, SKShaderTileMode.Decal) })
            c.DrawImage(img, -a, -a, paint);

        // 4. denser, the lines themselves clear, and (Land Only) nothing over the sea
        var k = Math.Clamp(s.Strength, 10, 1000) / 100.0;
        var sea = ParseRgb(s.Sea);
        var op = outBmp.GetPixelSpan();
        var anyOut = false;
        for (var y = 0; y < T; y++)
        for (var x = 0; x < T; x++)
        {
            var o = (y * T + x) * 4;
            var al = op[o + 3];
            if (al == 0) continue;
            var si = (y + a) * size + x + a;
            var clear = mask[si] != 0;
            if (!clear && s.LandOnly)
            {
                var sa = span[si * 4 + 3];
                if (sa < 128) clear = true;
                else
                {
                    int b = span[si * 4] * 255 / sa, g = span[si * 4 + 1] * 255 / sa, r = span[si * 4 + 2] * 255 / sa;
                    clear = Math.Abs(r - (int)(sea >> 16 & 255)) <= 24 && Math.Abs(g - (int)(sea >> 8 & 255)) <= 24 && Math.Abs(b - (int)(sea & 255)) <= 24;
                }
            }
            if (clear) { op[o] = op[o + 1] = op[o + 2] = op[o + 3] = 0; continue; }
            if (k != 1)
            {
                var na = Math.Min(255, al * k);
                var f = na / al;
                op[o] = (byte)Math.Min(na, op[o] * f);
                op[o + 1] = (byte)Math.Min(na, op[o + 1] * f);
                op[o + 2] = (byte)Math.Min(na, op[o + 2] * f);
                op[o + 3] = (byte)na;
            }
            anyOut = true;
        }
        return anyOut ? op.ToArray() : null;
    }
}
