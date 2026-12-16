using System.Numerics;
using Avalonia;
using Midad.Engine;
using SkiaSharp;

namespace Midad.Controls;

/// <summary>
/// Draws a light blue fill over the selected pixels so a selection stands out (the marching ants
/// are drawn on top). Each selected 512x512 tile becomes a small alpha image, built once and cached;
/// fully selected tiles are plain rectangles. Far out, the images are built at 1/4 or 1/16 size.
/// Used only on the render thread; the mask it reads is never changed once it is the selection.
/// </summary>
public sealed class SelectionTint
{
    private const int T = SelectionMask.T;
    private const int Words = T / 64;
    private const long MaxBytes = 48L * 1024 * 1024;
    public static readonly SKColor Color = new(51, 153, 255, 64);

    private SelectionMask? _mask;
    private readonly Dictionary<(int tx, int ty, int level), SKImage?> _cache = new(); // null = fully selected
    private readonly Queue<(int, int, int)> _order = new();
    private long _bytes;

    public void Draw(SKCanvas canvas, SelectionMask mask, Point offset, double scale, Rect bounds)
    {
        if (!ReferenceEquals(mask, _mask)) Reset(mask);
        var level = scale >= 0.5 ? 0 : scale >= 0.125 ? 1 : 2;
        var f = 1 << (2 * level); // 1, 4 or 16 map pixels per image pixel
        var s = (float)scale;
        var visL = Math.Max(0, (int)Math.Floor(-offset.X / s));
        var visT = Math.Max(0, (int)Math.Floor(-offset.Y / s));
        var visR = Math.Min(mask.Width, (int)Math.Ceiling((bounds.Width - offset.X) / s));
        var visB = Math.Min(mask.Height, (int)Math.Ceiling((bounds.Height - offset.Y) / s));
        if (visR <= visL || visB <= visT) return;

        canvas.Save();
        canvas.Translate((float)offset.X, (float)offset.Y);
        canvas.Scale(s);
        using var paint = new SKPaint { Color = Color, IsAntialias = false };
        var sampling = level == 0 ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear);
        for (var ty = visT / T; ty <= (visB - 1) / T; ty++)
        for (var tx = visL / T; tx <= (visR - 1) / T; tx++)
        {
            var bits = mask.TileBits(tx, ty);
            if (bits == null) continue;
            var dst = SKRect.Create(tx * T, ty * T, T, T);
            if (!_cache.TryGetValue((tx, ty, level), out var img))
            {
                img = Build(bits, f);
                _cache[(tx, ty, level)] = img;
                _order.Enqueue((tx, ty, level));
                if (img != null) _bytes += img.Width * img.Height;
                Trim();
            }
            if (img == null) canvas.DrawRect(dst, paint);
            else canvas.DrawImage(img, SKRect.Create(0, 0, img.Width, img.Height), dst, sampling, paint);
        }
        canvas.Restore();
    }

    private void Reset(SelectionMask mask)
    {
        foreach (var img in _cache.Values) img?.Dispose();
        _cache.Clear();
        _order.Clear();
        _bytes = 0;
        _mask = mask;
    }

    private void Trim()
    {
        while (_bytes > MaxBytes && _order.TryDequeue(out var key))
        {
            if (_cache.Remove(key, out var img) && img != null)
            {
                _bytes -= img.Width * img.Height;
                img.Dispose();
            }
        }
    }

    /// <summary>Alpha image of one tile at 1/f size (coverage averaged), or null when every pixel is selected.</summary>
    public static SKImage? Build(ulong[] bits, int f)
    {
        if (Array.TrueForAll(bits, w => w == ulong.MaxValue)) return null;
        var n = T / f;
        var count = new int[n * n];
        var groupMask = f == 64 ? ulong.MaxValue : (1UL << f) - 1;
        for (var y = 0; y < T; y++)
        {
            var row = (y / f) * n;
            for (var k = 0; k < Words; k++)
            {
                var w = bits[y * Words + k];
                if (w == 0) continue;
                if (f == 1)
                {
                    for (var b = 0; b < 64; b++) count[row + k * 64 + b] = (int)((w >> b) & 1);
                    continue;
                }
                // Popcount f bits at a time instead of visiting every selected pixel.
                for (var g = 0; g < 64 / f; g++)
                    count[row + k * 64 / f + g] += BitOperations.PopCount((w >> (g * f)) & groupMask);
            }
        }
        var bytes = new byte[n * n];
        var full = f * f;
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(count[i] * 255 / full);
        var info = new SKImageInfo(n, n, SKColorType.Alpha8, SKAlphaType.Premul);
        using var data = SKData.CreateCopy(bytes);
        return SKImage.FromPixels(info, data, n);
    }
}
