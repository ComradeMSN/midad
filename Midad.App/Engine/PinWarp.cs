using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// Pin Alignment maths: pairs of points (a place on the reference, where it belongs on the map)
/// give a mapping. 1 pin moves, 2 pins move + turn + resize, 3 pins also stretch / skew (affine),
/// 4 or more bend the picture smoothly so every pin lands exactly (thin-plate spline,
/// the "rubber sheeting" used by map georeferencers) - for a different projection.
/// </summary>
public sealed class PinWarp
{
    private SKMatrix _affine = SKMatrix.Identity;
    private double[]? _wx, _wy, _ax, _ay; // spline weights and affine part (normalised coordinates)
    private SKPoint[] _ctrl = [];
    private float _cx, _cy, _scale = 1;

    /// <summary>Set when the mapping is a plain matrix (up to 3 pins).</summary>
    public SKMatrix? Matrix { get; private set; } = SKMatrix.Identity;

    public string Kind { get; private set; } = "none";

    public static PinWarp Fit(IReadOnlyList<SKPoint> from, IReadOnlyList<SKPoint> to)
    {
        var w = new PinWarp();
        var n = Math.Min(from.Count, to.Count);
        if (n == 0) return w;
        if (n == 1)
        {
            w.Matrix = w._affine = SKMatrix.CreateTranslation(to[0].X - from[0].X, to[0].Y - from[0].Y);
            w.Kind = "moved";
            return w;
        }
        if (n == 2)
        {
            // z' = a z + b with complex numbers: move, turn and resize, no stretching
            double zx = from[1].X - from[0].X, zy = from[1].Y - from[0].Y;
            double vx = to[1].X - to[0].X, vy = to[1].Y - to[0].Y;
            var d = zx * zx + zy * zy;
            if (d < 1e-9) return Fit([from[0]], [to[0]]);
            double ar = (vx * zx + vy * zy) / d, ai = (vy * zx - vx * zy) / d;
            double bx = to[0].X - (ar * from[0].X - ai * from[0].Y), by = to[0].Y - (ai * from[0].X + ar * from[0].Y);
            w.Matrix = w._affine = new SKMatrix((float)ar, (float)-ai, (float)bx, (float)ai, (float)ar, (float)by, 0, 0, 1);
            w.Kind = "moved, turned and resized";
            return w;
        }
        // 3 or more: thin-plate spline (with exactly 3 pins it is a plain affine map)
        float minX = from.Min(p => p.X), maxX = from.Max(p => p.X), minY = from.Min(p => p.Y), maxY = from.Max(p => p.Y);
        w._cx = (minX + maxX) / 2; w._cy = (minY + maxY) / 2;
        w._scale = Math.Max(1, Math.Max(maxX - minX, maxY - minY));
        w._ctrl = from.Take(n).Select(p => new SKPoint((p.X - w._cx) / w._scale, (p.Y - w._cy) / w._scale)).ToArray();
        var m = n + 3;
        var A = new double[m, m];
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++) A[i, j] = i == j ? 1e-9 : U(w._ctrl[i], w._ctrl[j]);
            A[i, n] = 1; A[i, n + 1] = w._ctrl[i].X; A[i, n + 2] = w._ctrl[i].Y;
            A[n, i] = 1; A[n + 1, i] = w._ctrl[i].X; A[n + 2, i] = w._ctrl[i].Y;
        }
        var bxv = new double[m]; var byv = new double[m];
        for (var i = 0; i < n; i++) { bxv[i] = to[i].X; byv[i] = to[i].Y; }
        var sx = Solve((double[,])A.Clone(), bxv);
        var sy = Solve(A, byv);
        if (sx == null || sy == null) return Fit(from.Take(2).ToList(), to.Take(2).ToList()); // pins in a line
        w._wx = sx[..n]; w._wy = sy[..n]; w._ax = sx[n..]; w._ay = sy[n..];
        if (n == 3)
        {
            // affine in normalised coords -> matrix in map coords
            double a0 = w._ax[0], a1 = w._ax[1] / w._scale, a2 = w._ax[2] / w._scale;
            double b0 = w._ay[0], b1 = w._ay[1] / w._scale, b2 = w._ay[2] / w._scale;
            var tx = a0 - a1 * w._cx - a2 * w._cy;
            var ty = b0 - b1 * w._cx - b2 * w._cy;
            w.Matrix = w._affine = new SKMatrix((float)a1, (float)a2, (float)tx, (float)b1, (float)b2, (float)ty, 0, 0, 1);
            w._wx = w._wy = null;
            w.Kind = "moved, turned, resized and stretched";
        }
        else
        {
            w.Matrix = null;
            w.Kind = $"bent to fit all {n} pins";
        }
        return w;
    }

    private static double U(SKPoint a, SKPoint b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, r2 = dx * dx + dy * dy;
        return r2 < 1e-20 ? 0 : r2 * Math.Log(r2) * 0.5;
    }

    public SKPoint Map(SKPoint p) => Map(p.X, p.Y);

    public SKPoint Map(float x, float y)
    {
        if (Matrix is { } mx) return mx.MapPoint(x, y);
        double px = (x - _cx) / _scale, py = (y - _cy) / _scale;
        double rx = _ax![0] + _ax[1] * px + _ax[2] * py, ry = _ay![0] + _ay[1] * px + _ay[2] * py;
        for (var i = 0; i < _ctrl.Length; i++)
        {
            double dx = px - _ctrl[i].X, dy = py - _ctrl[i].Y, r2 = dx * dx + dy * dy;
            if (r2 < 1e-20) continue;
            var u = r2 * Math.Log(r2) * 0.5;
            rx += _wx![i] * u; ry += _wy![i] * u;
        }
        return new SKPoint((float)rx, (float)ry);
    }

    private static double[]? Solve(double[,] a, double[] b)
    {
        var n = b.Length;
        b = (double[])b.Clone();
        for (var c = 0; c < n; c++)
        {
            var piv = c;
            for (var r = c + 1; r < n; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[piv, c])) piv = r;
            if (Math.Abs(a[piv, c]) < 1e-12) return null;
            if (piv != c)
            {
                for (var k = 0; k < n; k++) (a[c, k], a[piv, k]) = (a[piv, k], a[c, k]);
                (b[c], b[piv]) = (b[piv], b[c]);
            }
            for (var r = c + 1; r < n; r++)
            {
                var f = a[r, c] / a[c, c];
                if (f == 0) continue;
                for (var k = c; k < n; k++) a[r, k] -= f * a[c, k];
                b[r] -= f * b[c];
            }
        }
        var x = new double[n];
        for (var r = n - 1; r >= 0; r--)
        {
            var s = b[r];
            for (var k = r + 1; k < n; k++) s -= a[r, k] * x[k];
            x[r] = s / a[r, r];
        }
        return x;
    }

    // ---------------- Drawing through a warp ----------------

    /// <summary>Where the picture inside <paramref name="src"/> lands (box around its mapped outline).</summary>
    public SKRect MappedBounds(SKRect src)
    {
        float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
        const int N = 64;
        for (var i = 0; i <= N; i++)
        {
            var f = i / (float)N;
            foreach (var p in new[] { new SKPoint(src.Left + f * src.Width, src.Top), new SKPoint(src.Left + f * src.Width, src.Bottom),
                                      new SKPoint(src.Left, src.Top + f * src.Height), new SKPoint(src.Right, src.Top + f * src.Height) })
            {
                var q = Map(p);
                l = Math.Min(l, q.X); t = Math.Min(t, q.Y); r = Math.Max(r, q.X); b = Math.Max(b, q.Y);
            }
        }
        return new SKRect(l, t, r, b);
    }

    /// <summary>
    /// Full-size result: every map pixel inside <paramref name="dstBounds"/> looks up its place on the
    /// original through <paramref name="inverse"/> (map to reference), smoothly sampled. The mapping is worked
    /// out exactly every 8 pixels and blended in between, which is invisible and much faster.
    /// </summary>
    public static TileBuffer Render(TileBuffer src, PinWarp inverse, SKRect dstBounds, IProgress<double>? progress = null)
    {
        const int T = TileBuffer.TileSize, G = 8;
        var dst = new TileBuffer(src.Width, src.Height);
        var tiles = new Dictionary<(int, int), byte[]>();
        foreach (var (tx, ty) in src.Keys()) if (src.CopyTileBytes(tx, ty) is { } b) tiles[(tx, ty)] = b;
        int tx0 = Math.Max(0, (int)Math.Floor(dstBounds.Left / T)), ty0 = Math.Max(0, (int)Math.Floor(dstBounds.Top / T));
        int tx1 = Math.Min(dst.TilesX - 1, (int)Math.Floor(dstBounds.Right / T)), ty1 = Math.Min(dst.TilesY - 1, (int)Math.Floor(dstBounds.Bottom / T));
        var jobs = new List<(int tx, int ty)>();
        for (var ty = ty0; ty <= ty1; ty++) for (var tx = tx0; tx <= tx1; tx++) jobs.Add((tx, ty));
        var results = new System.Collections.Concurrent.ConcurrentDictionary<(int, int), byte[]>();
        var done = 0;
        Parallel.ForEach(jobs, job =>
        {
            var (tx, ty) = job;
            const int GN = T / G + 1;
            var gx = new float[GN * GN]; var gy = new float[GN * GN];
            for (var j = 0; j < GN; j++)
            for (var i = 0; i < GN; i++)
            {
                var q = inverse.Map(tx * T + i * G + 0.5f, ty * T + j * G + 0.5f);
                gx[j * GN + i] = q.X; gy[j * GN + i] = q.Y;
            }
            var outp = new byte[T * T * 4];
            var any = false;
            for (var y = 0; y < T; y++)
            {
                int j = y / G; var fy = (y % G) / (float)G;
                for (var x = 0; x < T; x++)
                {
                    int i = x / G; var fx = (x % G) / (float)G;
                    int k = j * GN + i;
                    var sxp = Lerp(Lerp(gx[k], gx[k + 1], fx), Lerp(gx[k + GN], gx[k + GN + 1], fx), fy) - 0.5f;
                    var syp = Lerp(Lerp(gy[k], gy[k + 1], fx), Lerp(gy[k + GN], gy[k + GN + 1], fx), fy) - 0.5f;
                    if (Sample(tiles, src.Width, src.Height, sxp, syp, outp, (y * T + x) * 4)) any = true;
                }
            }
            if (any) results[(tx, ty)] = outp;
            progress?.Report(Interlocked.Increment(ref done) / (double)jobs.Count);
        });
        foreach (var (key, bytes) in results) dst.RestoreTile(key.Item1, key.Item2, bytes);
        dst.Compact();
        return dst;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    /// <summary>Bilinear sample of premultiplied pixels; false when fully outside the picture.</summary>
    private static bool Sample(Dictionary<(int, int), byte[]> tiles, int w, int h, float x, float y, byte[] outp, int o)
    {
        const int T = TileBuffer.TileSize;
        if (x < -1 || y < -1 || x >= w || y >= h) return false;
        var x0 = (int)Math.Floor(x); var y0 = (int)Math.Floor(y);
        float fx = x - x0, fy = y - y0;
        float b = 0, g = 0, r = 0, a = 0;
        for (var dy = 0; dy <= 1; dy++)
        for (var dx = 0; dx <= 1; dx++)
        {
            int px = x0 + dx, py = y0 + dy;
            if ((uint)px >= (uint)w || (uint)py >= (uint)h) continue;
            if (!tiles.TryGetValue((px / T, py / T), out var tile)) continue;
            var wgt = (dx == 0 ? 1 - fx : fx) * (dy == 0 ? 1 - fy : fy);
            if (wgt == 0) continue;
            var i = ((py % T) * T + (px % T)) * 4;
            b += tile[i] * wgt; g += tile[i + 1] * wgt; r += tile[i + 2] * wgt; a += tile[i + 3] * wgt;
        }
        if (a < 0.5f) return false;
        outp[o] = (byte)Math.Round(b); outp[o + 1] = (byte)Math.Round(g); outp[o + 2] = (byte)Math.Round(r); outp[o + 3] = (byte)Math.Round(a);
        return true;
    }

    /// <summary>A small warped picture for the live preview: <paramref name="preview"/> shows <paramref name="srcRect"/> of the original.</summary>
    public static (SKImage Image, SKRect MapRect)? RenderPreview(SKBitmap preview, SKRect srcRect, PinWarp forward, PinWarp inverse, int max, SKRect docRect)
    {
        var mb = forward.MappedBounds(srcRect);
        mb.Intersect(docRect);
        if (mb.Width < 1 || mb.Height < 1) return null;
        var k = Math.Min(1f, max / Math.Max(mb.Width, mb.Height));
        int W = Math.Max(1, (int)(mb.Width * k)), H = Math.Max(1, (int)(mb.Height * k));
        var outBmp = new SKBitmap(new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul));
        var src = preview.GetPixelSpan().ToArray();
        int pw = preview.Width, ph = preview.Height;
        float sk = pw / srcRect.Width;
        var dst = new byte[W * H * 4];
        const int G = 8;
        int GW = W / G + 2, GH = H / G + 2;
        var gx = new float[GW * GH]; var gy = new float[GW * GH];
        for (var j = 0; j < GH; j++)
        for (var i = 0; i < GW; i++)
        {
            var q = inverse.Map(mb.Left + i * G / k, mb.Top + j * G / k);
            gx[j * GW + i] = (q.X - srcRect.Left) * sk; gy[j * GW + i] = (q.Y - srcRect.Top) * sk;
        }
        Parallel.For(0, H, y =>
        {
            int j = y / G; var fy = (y % G) / (float)G;
            for (var x = 0; x < W; x++)
            {
                int i = x / G; var fx = (x % G) / (float)G; int c = j * GW + i;
                var sx = Lerp(Lerp(gx[c], gx[c + 1], fx), Lerp(gx[c + GW], gx[c + GW + 1], fx), fy);
                var sy = Lerp(Lerp(gy[c], gy[c + 1], fx), Lerp(gy[c + GW], gy[c + GW + 1], fx), fy);
                int ix = (int)sx, iy = (int)sy;
                if (sx < 0 || sy < 0 || ix >= pw || iy >= ph) continue;
                var si = (iy * pw + ix) * 4; var di = (y * W + x) * 4;
                dst[di] = src[si]; dst[di + 1] = src[si + 1]; dst[di + 2] = src[si + 2]; dst[di + 3] = src[si + 3];
            }
        });
        System.Runtime.InteropServices.Marshal.Copy(dst, 0, outBmp.GetPixels(), dst.Length);
        outBmp.NotifyPixelsChanged();
        var img = SKImage.FromBitmap(outBmp);
        outBmp.Dispose();
        return (img, mb);
    }
}
