using System.Security.Cryptography;
using SkiaSharp;

namespace Midad.Engine;

/// <summary>
/// A flag picture as it came from the library (PNG bytes), shared by every copy of a placed flag.
/// Decoded once; the last scaled sizes are kept so dragging a flag around never rescales it.
/// </summary>
public sealed class FlagPicture
{
    private readonly object _lock = new();
    private SKImage? _image;
    private readonly List<(int W, int H, SKBitmap Bmp)> _scaled = new();
    private string? _key;

    public FlagPicture(byte[] png)
    {
        Png = png;
        using var codec = SKCodec.Create(new SKMemoryStream(png)) ?? throw new InvalidDataException("This flag picture cannot be read.");
        Width = codec.Info.Width;
        Height = codec.Info.Height;
        if (Width < 1 || Height < 1) throw new InvalidDataException("This flag picture is empty.");
    }

    public byte[] Png { get; }
    public int Width { get; }
    public int Height { get; }
    public double Aspect => (double)Width / Height;

    /// <summary>Content hash: the file name inside a .midad, so a flag placed many times is stored once.</summary>
    public string Key => _key ??= Convert.ToHexString(SHA1.HashData(Png)).ToLowerInvariant();

    public SKImage Image
    {
        get
        {
            lock (_lock)
            {
                if (_image != null) return _image;
                using var bmp = SKBitmap.Decode(Png, new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul))
                                ?? throw new InvalidDataException("This flag picture cannot be read.");
                bmp.SetImmutable();
                return _image = SKImage.FromBitmap(bmp);
            }
        }
    }

    /// <summary>
    /// The picture at w x h pixels. Shrinking halves the picture step by step (each step averages 2 x 2
    /// pixels), then a cubic filter makes the last step, so thin lines and stars stay clean; enlarging
    /// uses the cubic filter. Nothing is blurred into a shadow: the flag stays a crisp rectangle.
    /// </summary>
    public SKBitmap Scaled(int w, int h)
    {
        lock (_lock)
        {
            foreach (var s in _scaled) if (s.W == w && s.H == h) return s.Bmp;
            var src = Image;
            SKImage? owned = null;
            try
            {
                while (src.Width >= 2 * w && src.Height >= 2 * h)
                {
                    int hw = (src.Width + 1) / 2, hh = (src.Height + 1) / 2;
                    using var surf = SKSurface.Create(new SKImageInfo(hw, hh, SKColorType.Bgra8888, SKAlphaType.Premul));
                    surf.Canvas.Clear(SKColors.Transparent);
                    surf.Canvas.DrawImage(src, new SKRect(0, 0, src.Width, src.Height), new SKRect(0, 0, hw, hh), new SKSamplingOptions(SKFilterMode.Linear));
                    var next = surf.Snapshot();
                    owned?.Dispose();
                    owned = next;
                    src = next;
                }
                var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
                using (var c = new SKCanvas(bmp))
                {
                    c.Clear(SKColors.Transparent);
                    var sampling = src.Width == w && src.Height == h ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKCubicResampler.Mitchell);
                    c.DrawImage(src, new SKRect(0, 0, src.Width, src.Height), new SKRect(0, 0, w, h), sampling);
                }
                bmp.SetImmutable();
                _scaled.Insert(0, (w, h, bmp));
                if (_scaled.Count > 3) { _scaled[^1].Bmp.Dispose(); _scaled.RemoveAt(_scaled.Count - 1); }
                return bmp;
            }
            finally { owned?.Dispose(); }
        }
    }
}

/// <summary>
/// A flag placed on the map (Phase 3): an object on its own Flags layer inside an era. The layer's
/// pixels are drawn from the picture at <see cref="Rect"/>, so moving or resizing never loses quality,
/// and every other part of Midad (compositing, export, thumbnails) sees an ordinary layer.
/// </summary>
public sealed class PlacedFlag(FlagPicture picture)
{
    public FlagPicture Picture { get; } = picture;
    /// <summary>Where the flag sits, in map pixels (whole pixels, so its edges stay sharp).</summary>
    public SKRectI Rect { get; set; }
    /// <summary>Library file it came from ("Egypt/Egypt_1922.png"), for reference.</summary>
    public string Source { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public int? Year { get; set; }
    /// <summary>The territory colour under the flag (<see cref="NationColor"/>), learned when it is placed or moved.</summary>
    public SKColor? Color { get; set; }

    public PlacedFlag Copy() => new(Picture) { Rect = Rect, Source = Source, NameEn = NameEn, NameAr = NameAr, Year = Year, Color = Color };

    /// <summary>The box of a flag <paramref name="height"/> pixels tall centred on (cx, cy), the picture's shape kept.</summary>
    public static SKRectI Around(FlagPicture p, double cx, double cy, int height)
    {
        height = Math.Max(1, height);
        var w = Math.Max(1, (int)Math.Round(height * p.Aspect));
        var x = (int)Math.Round(cx - w / 2.0);
        var y = (int)Math.Round(cy - height / 2.0);
        return SKRectI.Create(x, y, w, height);
    }

    /// <summary>The same flag resized to <paramref name="height"/>, its centre kept.</summary>
    public SKRectI Resized(int height) => Around(Picture, Rect.Left + Rect.Width / 2.0, Rect.Top + Rect.Height / 2.0, height);

    /// <summary>
    /// Resizing by a corner (keeping the shape): <paramref name="anchor"/> is the opposite corner, which
    /// stays put; the flag grows towards the pointer at (px, py).
    /// </summary>
    public static SKRectI FromCorner(FlagPicture p, SKRectI start, int corner, double px, double py, int minHeight = 4)
    {
        // corners: 0 top-left, 1 top-right, 2 bottom-right, 3 bottom-left
        double ax = corner is 0 or 3 ? start.Right : start.Left;
        double ay = corner is 0 or 1 ? start.Bottom : start.Top;
        var k = Math.Max(Math.Abs(px - ax) / Math.Max(1, start.Width), Math.Abs(py - ay) / Math.Max(1, start.Height));
        var h = Math.Max(minHeight, (int)Math.Round(start.Height * k));
        var w = Math.Max(1, (int)Math.Round(h * p.Aspect));
        var x = corner is 0 or 3 ? (int)ax - w : (int)ax;
        var y = corner is 0 or 1 ? (int)ay - h : (int)ay;
        return SKRectI.Create(x, y, w, h);
    }
}

/// <summary>
/// How every flag of a map is drawn (per the user, the style of the flag maker they used before): a black frame
/// of <see cref="Frame"/> % of the flag's height (5 % = 6 px on a 120 px flag), and the name centred in a band
/// above it (band = 48 % of the flag height, text = <see cref="NameSize"/> % of the band, shrunk to fit its
/// padding), white with a black outline drawn behind it. English in bold Times New Roman, Arabic in bold
/// Calibri (ENG | AR). Never a shadow.
/// </summary>
public sealed record FlagLook(double Frame = 5, bool Names = true, double NameSize = 80, bool Arabic = false,
    string Font = "Times New Roman", string FontAr = "Calibri")
{
    public static readonly SKColor FrameColor = SKColors.Black;
    public static readonly SKColor NameColor = SKColors.White;
    public static readonly SKColor OutlineColor = SKColors.Black;
    /// <summary>Height of the name band, as a share of the flag height (58 px over a 120 px flag).</summary>
    public const double BandShare = 58.0 / 120.0;
    public static FlagLook Default { get; } = new();

    /// <summary>Frame thickness in whole pixels for a flag of this height (at least 1 px when the frame is on).</summary>
    public int FrameFor(int flagHeight) => Frame <= 0 ? 0 : Math.Max(1, (int)Math.Round(flagHeight * Frame / 100.0));
}

public static class FlagRender
{
    private const int T = TileBuffer.TileSize;

    /// <summary>The name shown above the flag in this look (Arabic falls back to English when it has none).</summary>
    public static string NameOf(PlacedFlag f, FlagLook look) =>
        (look.Arabic && f.NameAr.Trim().Length > 0 ? f.NameAr : f.NameEn).Trim();

    /// <summary>The name shaped and placed: its blob origin (baseline start), outline width and the box it covers.</summary>
    private static (ShapedText Text, SKPoint Origin, float Stroke, SKRect Box)? Name(PlacedFlag f, FlagLook look)
    {
        if (!look.Names) return null;
        var text = NameOf(f, look);
        if (text.Length == 0) return null;
        var r = f.Rect;
        var b = look.FrameFor(r.Height);
        var band = (float)Math.Max(4, r.Height * FlagLook.BandShare);
        var padY = Math.Max(2f, band * 0.05f);
        // like the old flag maker: band x 80 %, shrunk until one line (x 1.2) fits the band; above 80 % both grow
        var size = (float)Math.Max(4, Math.Min(band * look.NameSize / 100.0, (band - 2 * padY) / 1.2 * Math.Max(1, look.NameSize / 80.0)));
        var arabic = TextShaper.HasArabic(text);
        var tf = TextShaper.Typeface(arabic ? look.FontAr : look.Font, bold: true, italic: false, arabic: arabic);
        var shaped = TextShaper.Shape(text, tf, size);
        if (shaped.IsEmpty) return null;
        var m = shaped.Font.Metrics;
        var stroke = Math.Max(2f, size * 0.15f);
        var centreY = r.Top - b - band / 2f;
        var baseline = centreY - (m.Ascent + m.Descent) / 2f;
        var x = r.Left + r.Width / 2f - shaped.Width / 2f;
        var box = new SKRect(x, baseline + m.Ascent, x + shaped.Width, baseline + m.Descent);
        box.Inflate(stroke / 2 + 2, stroke / 2 + 2);
        return (shaped, new SKPoint(x, baseline), stroke, box);
    }

    /// <summary>Everything the flag draws (picture, frame, name), in whole map pixels.</summary>
    public static SKRectI Bounds(PlacedFlag f, FlagLook look)
    {
        var r = f.Rect;
        var fr = look.FrameFor(r.Height);
        var b = new SKRect(r.Left - fr, r.Top - fr, r.Right + fr, r.Bottom + fr);
        if (Name(f, look) is { } n) b.Union(n.Box);
        return SKRectI.Ceiling(b);
    }

    /// <summary>Redraws a layer holding one flag.</summary>
    public static void Render(TileBuffer buf, PlacedFlag flag, FlagLook? look = null) => RenderAll(buf, [flag], look);

    /// <summary>The tiles a box covers (clipped to the map).</summary>
    private static IEnumerable<(int, int)> TilesOf(SKRectI r, TileBuffer buf)
    {
        r = SKRectI.Intersect(r, SKRectI.Create(0, 0, buf.Width, buf.Height));
        if (r.IsEmpty) yield break;
        for (var ty = r.Top / T; ty <= (r.Bottom - 1) / T; ty++)
        for (var tx = r.Left / T; tx <= (r.Right - 1) / T; tx++)
            yield return (tx, ty);
    }

    /// <summary>
    /// Redraws a Flags layer from its flags (bottom first, later flags on top). Every tile a flag covers gets its
    /// finished pixels in one go (so the screen never shows a half-drawn flag) and tiles no flag covers are freed.
    /// With <paramref name="dirty"/>, only the tiles in that box are redrawn (a moved flag: its old and new box).
    /// </summary>
    public static void RenderAll(TileBuffer buf, IReadOnlyList<PlacedFlag> flags, FlagLook? look = null, SKRectI? dirty = null)
    {
        look ??= FlagLook.Default;
        var bounds = flags.Select(f => Bounds(f, look)).ToArray();
        var wanted = new HashSet<(int, int)>();
        for (var i = 0; i < flags.Count; i++)
            foreach (var t in TilesOf(bounds[i], buf)) wanted.Add(t);
        HashSet<(int, int)>? only = dirty is { } d ? TilesOf(d, buf).ToHashSet() : null;
        foreach (var key in buf.Keys().ToList())
            if (!wanted.Contains(key) && (only == null || only.Contains(key))) buf.RestoreTile(key.tx, key.ty, null);
        if (only != null) wanted.IntersectWith(only);
        if (wanted.Count == 0) return;

        using var framePaint = new SKPaint { Color = FlagLook.FrameColor, IsAntialias = false, Style = SKPaintStyle.Fill };
        using var textPaint = new SKPaint { Color = FlagLook.NameColor, IsAntialias = true };
        using var strokePaint = new SKPaint { Color = FlagLook.OutlineColor, IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        // what each flag needs, made once (only for flags that touch a wanted tile)
        var parts = new (SKBitmap Pic, SKTextBlob? Blob, SKPoint Origin, float Stroke, int Frame)?[flags.Count];
        try
        {
            for (var i = 0; i < flags.Count; i++)
            {
                if (!TilesOf(bounds[i], buf).Any(wanted.Contains)) continue;
                var f = flags[i];
                var name = Name(f, look);
                parts[i] = (f.Picture.Scaled(f.Rect.Width, f.Rect.Height), name?.Text.ToBlob(), name?.Origin ?? default, name?.Stroke ?? 2, look.FrameFor(f.Rect.Height));
            }
            using var tile = new SKBitmap(new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul));
            foreach (var (tx, ty) in wanted)
            {
                tile.Erase(SKColors.Transparent);
                var tileRect = SKRectI.Create(tx * T, ty * T, T, T);
                using (var c = new SKCanvas(tile))
                {
                    c.Translate(-tx * T, -ty * T);
                    for (var i = 0; i < flags.Count; i++)
                    {
                        if (parts[i] is not { } p || SKRectI.Intersect(bounds[i], tileRect).IsEmpty) continue;
                        var r = flags[i].Rect;
                        if (p.Frame > 0)
                            c.DrawRect(new SKRect(r.Left - p.Frame, r.Top - p.Frame, r.Right + p.Frame, r.Bottom + p.Frame), framePaint);
                        c.DrawBitmap(p.Pic, r.Left, r.Top);
                        if (p.Blob != null)
                        {
                            // outline first, then the white letters over it (only the outer half of the stroke shows)
                            strokePaint.StrokeWidth = p.Stroke;
                            c.DrawText(p.Blob, p.Origin.X, p.Origin.Y, strokePaint);
                            c.DrawText(p.Blob, p.Origin.X, p.Origin.Y, textPaint);
                        }
                    }
                }
                buf.RestoreTile(tx, ty, tile.GetPixelSpan().ToArray());
            }
        }
        finally
        {
            foreach (var p in parts) p?.Blob?.Dispose();
        }
    }
}

/// <summary>One undo step that moves or resizes a placed flag (the whole Flags layer is redrawn where it changed).</summary>
public sealed class FlagEditCommand : IUndoCommand
{
    private readonly TileBuffer _buffer;
    private readonly IReadOnlyList<PlacedFlag> _all;
    private readonly Func<FlagLook>? _look;
    private readonly Action? _changed;

    public FlagEditCommand(string name, TileBuffer buffer, PlacedFlag flag, SKRectI before, SKRectI after, Func<FlagLook>? look = null, Action? changed = null)
        : this(name, buffer, [flag], flag, before, after, look, changed) { }

    public FlagEditCommand(string name, TileBuffer buffer, IReadOnlyList<PlacedFlag> all, PlacedFlag flag, SKRectI before, SKRectI after, Func<FlagLook>? look = null, Action? changed = null)
    {
        Name = name; _buffer = buffer; _all = all; Flag = flag; Before = before; After = after; _look = look; _changed = changed;
    }

    public string Name { get; }
    public PlacedFlag Flag { get; }
    public SKRectI Before { get; }
    public SKRectI After { get; }
    public DateTime Made { get; } = DateTime.UtcNow;
    public void Undo() => Apply(Before);
    public void Redo() => Apply(After);

    private void Apply(SKRectI r)
    {
        var look = _look?.Invoke() ?? FlagLook.Default;
        var old = FlagRender.Bounds(Flag, look);
        Flag.Rect = r;
        var now = FlagRender.Bounds(Flag, look);
        FlagRender.RenderAll(_buffer, _all, look, SKRectI.Union(old, now));
        _changed?.Invoke();
    }
}

/// <summary>One undo step that adds, removes or reorders the flags of a Flags layer (the list before and after).</summary>
public sealed class FlagListCommand(string name, List<PlacedFlag> list, TileBuffer buffer, IReadOnlyList<PlacedFlag> before, IReadOnlyList<PlacedFlag> after, Func<FlagLook> look, Action? changed = null) : IUndoCommand
{
    public string Name { get; } = name;
    public void Undo() => Apply(before);
    public void Redo() => Apply(after);

    private void Apply(IReadOnlyList<PlacedFlag> flags)
    {
        list.Clear();
        list.AddRange(flags);
        FlagRender.RenderAll(buffer, list, look());
        changed?.Invoke();
    }
}
