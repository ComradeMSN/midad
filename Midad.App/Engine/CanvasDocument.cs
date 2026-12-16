using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// One open map document. Step 1.2: a solid ocean background plus one sparse raster layer.
/// Real per-layer backing (one TileBuffer per layer node) arrives in Phase 2.
/// </summary>
public sealed class CanvasDocument : IDisposable
{
    /// <summary>Overview is the whole map shrunk by this factor, used when zoomed out below 25%.</summary>
    public const int OverviewFactor = 8;

    public CanvasDocument(int width, int height)
    {
        Width = width;
        Height = height;
        Layer = new TileBuffer(width, height);
        Layer.TileChanged += OnTileChanged;
    }

    /// <summary>Undo / redo history for this document.</summary>
    public UndoHistory History { get; } = new();

    public int Width { get; }
    public int Height { get; }
    public SKColor Background { get; set; } = SKColor.Parse("#34587C");
    public TileBuffer Layer { get; }

    private SKBitmap? _overviewBmp;
    private SKImage? _overview;
    private readonly object _overviewLock = new();
    private readonly HashSet<(int tx, int ty)> _overviewDirty = new();
    private bool _overviewDirtyAll = true;

    private void OnTileChanged(int tx, int ty)
    {
        lock (_overviewDirty) _overviewDirty.Add((tx, ty));
    }

    /// <summary>
    /// Downscaled copy of the whole layer for far-out zoom. Built once, then only the
    /// tiles that changed since the last frame are redrawn into it.
    /// </summary>
    public SKImage GetOverview()
    {
        lock (_overviewLock)
        {
            List<(int tx, int ty)> dirty;
            lock (_overviewDirty)
            {
                dirty = _overviewDirty.ToList();
                _overviewDirty.Clear();
            }
            if (_overview != null && !_overviewDirtyAll && dirty.Count == 0) return _overview;

            if (_overviewBmp == null)
            {
                _overviewBmp = new SKBitmap(new SKImageInfo(Math.Max(1, Width / OverviewFactor), Math.Max(1, Height / OverviewFactor),
                    SKColorType.Bgra8888, SKAlphaType.Premul));
                _overviewDirtyAll = true;
            }

            const int T = TileBuffer.TileSize;
            const int S = T / OverviewFactor; // one tile = 64 overview pixels
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            using (var c = new SKCanvas(_overviewBmp))
            lock (Layer.SyncRoot)
            {
                IEnumerable<(int tx, int ty)> todo = dirty;
                if (_overviewDirtyAll)
                {
                    c.Clear(SKColors.Transparent);
                    todo = Layer.Keys();
                    _overviewDirtyAll = false;
                }
                foreach (var (tx, ty) in todo)
                {
                    var dst = SKRect.Create(tx * S, ty * S, S, S);
                    c.Save();
                    c.ClipRect(dst);
                    c.Clear(SKColors.Transparent);
                    c.Restore();
                    Layer.DrawTileUncached(c, tx, ty, dst, sampling);
                }
            }
            _overviewBmp.NotifyPixelsChanged();
            _overview?.Dispose();
            _overview = SKImage.FromBitmap(_overviewBmp);
            return _overview;
        }
    }

    /// <summary>
    /// A demo continent drawn with hard (non anti-aliased) edges, so zoom, pan, the pixel grid
    /// and sparse tiles can be tested before the painting tools exist.
    /// </summary>
    public static CanvasDocument CreateDemo(int width, int height)
    {
        var doc = new CanvasDocument(width, height);
        var sx = width / 1600f;
        var sy = height / 800f;
        SKPath Shape(params float[] pts)
        {
            var p = new SKPath();
            p.MoveTo(pts[0] * sx, pts[1] * sy);
            for (var i = 2; i < pts.Length; i += 2) p.LineTo(pts[i] * sx, pts[i + 1] * sy);
            p.Close();
            return p;
        }
        using var main = Shape(520, 120, 640, 90, 760, 140, 820, 110, 930, 150, 1010, 120, 1120, 170, 1180, 260,
            1140, 330, 1210, 400, 1150, 480, 1060, 500, 1000, 600, 900, 620, 860, 560, 780, 590, 700, 540,
            640, 600, 560, 560, 520, 470, 450, 430, 470, 340, 420, 280, 470, 200);
        using var isle = Shape(300, 420, 360, 380, 400, 430, 360, 480, 310, 470);
        using var islet = Shape(1240, 300, 1252, 296, 1256, 310, 1244, 314);
        using var border = new SKPath();
        border.MoveTo(820 * sx, 110 * sy);
        border.LineTo(800 * sx, 260 * sy);
        border.LineTo(860 * sx, 380 * sy);
        border.LineTo(860 * sx, 560 * sy);

        using var land = new SKPaint { Color = SKColor.Parse("#ABA194"), IsAntialias = false, Style = SKPaintStyle.Fill };
        using var coast = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 6 };
        using var front = new SKPaint { Color = SKColors.Red, IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 4 };

        foreach (var p in new[] { main, isle, islet })
        {
            var b = p.Bounds;
            var r = new SKRectI((int)b.Left - 8, (int)b.Top - 8, (int)b.Right + 8, (int)b.Bottom + 8);
            doc.Layer.DrawRegion(r, c =>
            {
                c.DrawPath(p, land);
                c.DrawPath(p, coast);
                if (p == main) c.DrawPath(border, front);
            });
        }
        return doc;
    }

    public void Dispose()
    {
        Layer.Dispose();
        _overview?.Dispose();
        _overviewBmp?.Dispose();
    }
}
