using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// Marching-ants outline of a selection, ready to draw fast at any zoom:
/// one path per 512x512 tile (only tiles on screen are drawn), plus coarser outlines built from
/// the selection shrunk 4x and 16x for zoomed-out views, where a full-detail outline of a
/// country-sized selection would be millions of points redrawn ten times a second.
/// Built once, off the UI thread; never changed afterwards.
/// </summary>
public sealed class SelectionOutlines
{
    private const int T = SelectionMask.T;
    private static readonly int[] Factors = [1, 4, 16];
    private readonly Dictionary<(int tx, int ty), SKPath>[] _levels;

    public SelectionOutlines(SelectionMask mask)
    {
        _levels = new Dictionary<(int, int), SKPath>[Factors.Length];
        for (var i = 0; i < Factors.Length; i++)
        {
            var m = Factors[i] == 1 ? mask : mask.Downsample(Factors[i]);
            var d = new Dictionary<(int, int), SKPath>();
            foreach (var k in m.TileKeys.ToList()) d[k] = m.BuildTileOutline(k.tx, k.ty);
            _levels[i] = d;
        }
    }

    /// <summary>Total points, for tests and diagnostics.</summary>
    public int PointCount(int level) => _levels[level].Values.Sum(p => p.PointCount);

    /// <summary>
    /// Strokes the ants: a 1px hairline in screen space with a stripe shader shifted by phase.
    /// The canvas must be in screen coordinates; scale/offset map the map onto the screen.
    /// </summary>
    /// <returns>How many path points were drawn (the canvas stops animating very complex outlines).</returns>
    public int Draw(SKCanvas canvas, double scale, float ox, float oy, float viewW, float viewH, SKBitmap antBitmap, int phase)
    {
        // Pick the coarsest level whose cells are still at least ~1 screen pixel.
        var level = scale >= 0.5 ? 0 : scale >= 0.25 ? 1 : 2;
        var f = Factors[level];
        var s = (float)scale * f;               // screen pixels per cell of this level
        var tileSpan = T * s;                    // screen size of one tile of this level
        var tx0 = Math.Max(0, (int)Math.Floor(-ox / tileSpan));
        var ty0 = Math.Max(0, (int)Math.Floor(-oy / tileSpan));
        var tx1 = (int)Math.Floor((viewW - ox) / tileSpan);
        var ty1 = (int)Math.Floor((viewH - oy) / tileSpan);

        var toScreen = SKMatrix.CreateScaleTranslation(s, s, ox, oy);
        canvas.Save();
        canvas.SetMatrix(SKMatrix.Concat(canvas.TotalMatrix, toScreen));
        // The shader must stay in screen space: undo the map transform for it.
        var local = SKMatrix.Concat(toScreen.Invert(), SKMatrix.CreateTranslation(phase, 0));
        using var shader = SKShader.CreateBitmap(antBitmap, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, local);
        using var ants = new SKPaint { Shader = shader, Style = SKPaintStyle.Stroke, StrokeWidth = 0, IsAntialias = false };
        var paths = _levels[level];
        var drawn = 0;
        for (var ty = ty0; ty <= ty1; ty++)
        for (var tx = tx0; tx <= tx1; tx++)
            if (paths.TryGetValue((tx, ty), out var p)) { canvas.DrawPath(p, ants); drawn += p.PointCount; }
        canvas.Restore();
        return drawn;
    }
}
