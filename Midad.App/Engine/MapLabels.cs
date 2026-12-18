using SkiaSharp;

namespace Midad.Engine;

/// <summary>Label groups (per the spec): a style change applies to every label of the group.</summary>
public enum LabelGroup { States, Regions, Cities, Seas, YearStamp }

/// <summary>The look of one label group. Saved per map.</summary>
public sealed record LabelStyle
{
    public string Font { get; init; } = "Segoe UI";
    public double Size { get; init; } = 36;
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public double Spacing { get; init; }
    /// <summary>Text colour, #AARRGGBB.</summary>
    public string Color { get; init; } = "#FF000000";
    /// <summary>Outline on by default (per the user).</summary>
    public bool Outline { get; init; } = true;
    public double OutlineWidth { get; init; } = 3;
    public string OutlineColor { get; init; } = "#FFFFFFFF";
    public bool Shadow { get; init; }
    public string ShadowColor { get; init; } = "#B4000000";
    /// <summary>Text in a deep shade of the label's country colour (<see cref="MapLabel.Nation"/>); labels without one use <see cref="Color"/>.</summary>
    public bool NationTint { get; init; }

    /// <summary>
    /// The text colour of a label: with <see cref="NationTint"/>, the country's colour made deep (same hue, a little
    /// more saturated, under half its lightness and at most 24%), the classic atlas look on top of a light halo.
    /// </summary>
    public SKColor FillFor(MapLabel l)
    {
        var plain = Parse(Color, SKColors.Black);
        if (!NationTint || l.Nation is not { } n || !SKColor.TryParse(n, out var c)) return plain;
        c.ToHsl(out var h, out var sat, out var lig);
        return SKColor.FromHsl(h, Math.Min(100, sat * 1.15f + 8), Math.Min(24, lig * 0.45f)).WithAlpha(plain.Alpha);
    }

    public static LabelStyle DefaultFor(LabelGroup g) => g switch
    {
        // deep country-colour text on a soft light halo (per the user: something better than black on white)
        LabelGroup.States => new LabelStyle { Size = 40, Bold = true, Spacing = 6, Color = "#FF1E1E1E", NationTint = true, OutlineColor = "#A6FFFFFF", OutlineWidth = 3 },
        LabelGroup.Regions => new LabelStyle { Size = 24, Italic = true, Spacing = 3, Color = "#FF3A3A3A" },
        LabelGroup.Cities => new LabelStyle { Size = 18, Color = "#FF000000" },
        LabelGroup.Seas => new LabelStyle { Size = 28, Italic = true, Spacing = 5, Color = "#FFC9D6E3", OutlineWidth = 2, OutlineColor = "#FF1F3650" },
        // per the spec: "1945" bold italic with an outline and a drop shadow
        _ => new LabelStyle { Size = 96, Bold = true, Italic = true, Color = "#FFFFFFFF", Outline = true, OutlineWidth = 4, OutlineColor = "#FF000000", Shadow = true },
    };

    public static SKColor Parse(string hex, SKColor fallback) => SKColor.TryParse(hex, out var c) ? c : fallback;
}

/// <summary>
/// A text label on the map (Phase 3): an English and an Arabic text sharing one place, angle and curve
/// (moving or bending one moves the other). Never turned into pixels for good: the Labels layer's tiles
/// are redrawn from its labels.
/// </summary>
public sealed class MapLabel
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string TextEn { get; set; } = "";
    public string TextAr { get; set; } = "";
    public LabelGroup Group { get; set; }
    /// <summary>Centre of a straight label, in map pixels.</summary>
    public float X { get; set; }
    public float Y { get; set; }
    /// <summary>Degrees, clockwise (straight labels).</summary>
    public float Angle { get; set; }
    /// <summary>Size of this label as a percentage of its group's size.</summary>
    public float Scale { get; set; } = 100;
    /// <summary>Curved labels: start, middle and end of the curve (the text sits on it, centred). Null = straight.</summary>
    public float[]? Curve { get; set; }
    /// <summary>
    /// The nation this label names (its territory colour, #RRGGBB), set by automatic labelling and by labels fitted
    /// to an area. Null for ordinary labels.
    /// </summary>
    public string? Nation { get; set; }
    /// <summary>Placed by "Label nations" and not touched by hand since: labelling again replaces it.</summary>
    public bool Auto { get; set; }

    public bool IsCurved => Curve is { Length: 6 };

    /// <summary>The point the label sits on: the middle handle of a curved label, else its centre.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public SKPoint Anchor => Curve is { Length: 6 } c ? new SKPoint(c[2], c[3]) : new SKPoint(X, Y);

    public MapLabel Copy() => new()
    {
        Id = Id, TextEn = TextEn, TextAr = TextAr, Group = Group, X = X, Y = Y, Angle = Angle, Scale = Scale,
        Curve = Curve?.ToArray(), Nation = Nation, Auto = Auto,
    };

    public string TextFor(bool arabic) => (arabic && TextAr.Trim().Length > 0 ? TextAr : TextEn).Trim();

    /// <summary>Moves the label (and its curve) by dx, dy.</summary>
    public void Offset(float dx, float dy)
    {
        X += dx; Y += dy;
        if (Curve != null) for (var i = 0; i < 6; i += 2) { Curve[i] += dx; Curve[i + 1] += dy; }
    }

    /// <summary>A gentle arc of the given length through (x, y), for a label switched to Curved.</summary>
    public static float[] DefaultCurve(float x, float y, float length, float angle = 0)
    {
        var a = angle * MathF.PI / 180;
        float cx = MathF.Cos(a), sy = MathF.Sin(a);
        var h = length / 2;
        var bend = length * 0.12f;
        return [x - h * cx, y - h * sy, x + bend * sy, y - bend * cx, x + h * cx, y + h * sy];
    }

    /// <summary>The curve as a path from left to right (so text is never upside down): a quadratic through the middle handle.</summary>
    public SKPath? CurvePath()
    {
        if (Curve is not { Length: 6 } c) return null;
        SKPoint a = new(c[0], c[1]), m = new(c[2], c[3]), b = new(c[4], c[5]);
        if (b.X < a.X) (a, b) = (b, a);
        var ctrl = new SKPoint(2 * m.X - (a.X + b.X) / 2, 2 * m.Y - (a.Y + b.Y) / 2);
        var p = new SKPath();
        p.MoveTo(a);
        p.QuadTo(ctrl, b);
        return p;
    }
}

/// <summary>Draws labels with their group's style: shadow, outline, then the letters.</summary>
public static class LabelRender
{
    private const int T = TileBuffer.TileSize;

    public static LabelStyle StyleOf(IReadOnlyDictionary<LabelGroup, LabelStyle>? styles, LabelGroup g) =>
        styles != null && styles.TryGetValue(g, out var s) ? s : LabelStyle.DefaultFor(g);

    private sealed record Prepared(ShapedText Text, SKTextBlob Blob, SKRect Box, SKMatrix? Matrix, SKPath? Path, float Start);

    private static Prepared? Prepare(MapLabel l, LabelStyle s, bool arabic)
    {
        var text = l.TextFor(arabic);
        if (text.Length == 0) return null;
        var size = (float)Math.Max(2, s.Size * l.Scale / 100.0);
        var tf = TextShaper.Typeface(s.Font, s.Bold, s.Italic, TextShaper.HasArabic(text));
        var shaped = TextShaper.Shape(text, tf, size, (float)(s.Spacing * l.Scale / 100.0));
        if (shaped.IsEmpty) return null;
        var m = shaped.Font.Metrics;
        var pad = (float)((s.Outline ? OutlineOf(l, s) : 0) + (s.Shadow ? size * 0.12 + 4 : 0)) + 3;
        if (l.CurvePath() is { } path)
        {
            using var measure = new SKPathMeasure(path, false);
            var len = measure.Length;
            var start = (len - shaped.Width) / 2;
            using var b = new SKTextBlobBuilder();
            var run = b.AllocateRotationScaleRun(shaped.Font, shaped.Glyphs.Length);
            var xf = new SKRotationScaleMatrix[shaped.Glyphs.Length];
            var baselineShift = -(m.Ascent + m.Descent) / 2; // centre the letters on the curve
            for (var i = 0; i < shaped.Glyphs.Length; i++)
            {
                var gx = shaped.Positions[i].X;
                var mid = start + gx + shaped.Advances[i] / 2;
                measure.GetPositionAndTangent(Math.Clamp(mid, 0, len), out var p, out var t);
                if (mid < 0) p += new SKPoint(t.X * mid, t.Y * mid);
                if (mid > len) p += new SKPoint(t.X * (mid - len), t.Y * (mid - len));
                // glyph origin: back half an advance along the tangent, down by the baseline shift on the normal
                var ox = p.X - t.X * shaped.Advances[i] / 2 - t.Y * (baselineShift + shaped.Positions[i].Y);
                var oy = p.Y - t.Y * shaped.Advances[i] / 2 + t.X * (baselineShift + shaped.Positions[i].Y);
                xf[i] = new SKRotationScaleMatrix(t.X, t.Y, ox, oy);
            }
            shaped.Glyphs.CopyTo(run.Glyphs);
            xf.CopyTo(run.Positions);
            var blob = b.Build()!;
            var box = path.Bounds;
            box.Inflate(size + pad, size + pad);
            return new Prepared(shaped, blob, box, null, path, start);
        }
        var mx = SKMatrix.CreateTranslation(-shaped.Width / 2, -(m.Ascent + m.Descent) / 2)
            .PostConcat(SKMatrix.CreateRotationDegrees(l.Angle))
            .PostConcat(SKMatrix.CreateTranslation(l.X, l.Y));
        var local = new SKRect(-pad, m.Ascent - pad, shaped.Width + pad, m.Descent + pad);
        return new Prepared(shaped, shaped.ToBlob()!, mx.MapRect(local), mx, null, 0);
    }

    /// <summary>A label's outline width: the group's width at 100%, growing and shrinking with the label (a small label keeps a thin halo).</summary>
    public static float OutlineOf(MapLabel l, LabelStyle s) => s.OutlineWidth <= 0 ? 0 : (float)Math.Max(0.5, s.OutlineWidth * l.Scale / 100.0);

    /// <summary>Width of a text in a group's style at 100% (letter spacing included), in map pixels; 0 when empty.</summary>
    public static float TextWidth(string text, LabelStyle s)
    {
        text = text.Trim();
        if (text.Length == 0) return 0;
        var tf = TextShaper.Typeface(s.Font, s.Bold, s.Italic, TextShaper.HasArabic(text));
        var shaped = TextShaper.Shape(text, tf, (float)Math.Max(2, s.Size), (float)s.Spacing);
        return shaped.IsEmpty ? 0 : shaped.Width;
    }

    /// <summary>The area a label draws on (letters, outline and shadow), in map pixels.</summary>
    public static SKRectI Bounds(MapLabel l, LabelStyle s, bool arabic)
    {
        var p = Prepare(l, s, arabic);
        if (p == null)
        {
            // an empty label still has a spot to click
            var h = (float)(s.Size * l.Scale / 100.0);
            return SKRectI.Ceiling(new SKRect(l.X - h, l.Y - h / 2, l.X + h, l.Y + h / 2));
        }
        p.Blob.Dispose();
        p.Path?.Dispose();
        return SKRectI.Ceiling(p.Box);
    }

    /// <summary>The label's frame for handles: the text's own box (straight) as 4 corners in map pixels.</summary>
    public static SKPoint[]? Frame(MapLabel l, LabelStyle s, bool arabic)
    {
        var p = Prepare(l, s, arabic);
        if (p == null) return null;
        try
        {
            if (p.Matrix is not { } mx) return null;
            var m = p.Text.Font.Metrics;
            var r = new SKRect(-2, m.Ascent - 2, p.Text.Width + 2, m.Descent + 2);
            return [mx.MapPoint(r.Left, r.Top), mx.MapPoint(r.Right, r.Top), mx.MapPoint(r.Right, r.Bottom), mx.MapPoint(r.Left, r.Bottom)];
        }
        finally { p.Blob.Dispose(); p.Path?.Dispose(); }
    }

    /// <summary>Draws one label onto a canvas in map coordinates.</summary>
    public static void Draw(SKCanvas c, MapLabel l, LabelStyle s, bool arabic)
    {
        var p = Prepare(l, s, arabic);
        if (p == null) return;
        try
        {
            c.Save();
            if (p.Matrix is { } mx) c.Concat(in mx);
            var size = (float)(s.Size * l.Scale / 100.0);
            if (s.Shadow)
            {
                var off = Math.Max(1, size * 0.06f);
                using var sp = new SKPaint
                {
                    IsAntialias = true, Color = LabelStyle.Parse(s.ShadowColor, new SKColor(0, 0, 0, 180)),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(0.5f, size * 0.05f)),
                };
                if (s.Outline) { sp.Style = SKPaintStyle.StrokeAndFill; sp.StrokeWidth = OutlineOf(l, s) * 2; sp.StrokeJoin = SKStrokeJoin.Round; }
                c.DrawText(p.Blob, off, off, sp);
            }
            if (s.Outline && s.OutlineWidth > 0)
            {
                using var op = new SKPaint
                {
                    IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = OutlineOf(l, s) * 2, StrokeJoin = SKStrokeJoin.Round,
                    Color = LabelStyle.Parse(s.OutlineColor, SKColors.White),
                };
                c.DrawText(p.Blob, 0, 0, op);
            }
            using var fp = new SKPaint { IsAntialias = true, Color = s.FillFor(l) };
            c.DrawText(p.Blob, 0, 0, fp);
            c.Restore();
        }
        finally { p.Blob.Dispose(); p.Path?.Dispose(); }
    }

    /// <summary>
    /// Redraws the Labels layer's tiles inside <paramref name="area"/> (null = everywhere): each tile is drawn whole
    /// from every label touching it, then put in at once.
    /// </summary>
    public static void Render(TileBuffer buf, IReadOnlyList<MapLabel> labels, IReadOnlyDictionary<LabelGroup, LabelStyle>? styles, bool arabic, SKRectI? area = null)
    {
        var boxes = labels.Select(l => (l, s: StyleOf(styles, l.Group), b: Bounds(l, StyleOf(styles, l.Group), arabic))).ToList();
        var tiles = new HashSet<(int, int)>();
        void AddRect(SKRectI r)
        {
            r = SKRectI.Intersect(r, SKRectI.Create(0, 0, buf.Width, buf.Height));
            if (r.IsEmpty) return;
            for (var ty = r.Top / T; ty <= (r.Bottom - 1) / T; ty++)
            for (var tx = r.Left / T; tx <= (r.Right - 1) / T; tx++)
                tiles.Add((tx, ty));
        }
        if (area is { } a)
        {
            AddRect(a);
        }
        else
        {
            foreach (var k in buf.Keys()) tiles.Add(k);
            foreach (var x in boxes) AddRect(x.b);
        }
        using var tile = new SKBitmap(new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul));
        foreach (var (tx, ty) in tiles)
        {
            var tr = SKRectI.Create(tx * T, ty * T, T, T);
            var hits = boxes.Where(x => SKRectI.Intersect(x.b, tr) is { IsEmpty: false }).ToList();
            if (hits.Count == 0) { if (buf.HasTile(tx, ty)) buf.RestoreTile(tx, ty, null); continue; }
            tile.Erase(SKColors.Transparent);
            using (var c = new SKCanvas(tile))
            {
                c.Translate(-tx * T, -ty * T);
                foreach (var (l, s, _) in hits) Draw(c, l, s, arabic);
            }
            var bytes = tile.GetPixelSpan().ToArray();
            if (TileBuffer.IsEmpty(tile)) { if (buf.HasTile(tx, ty)) buf.RestoreTile(tx, ty, null); }
            else buf.RestoreTile(tx, ty, bytes);
        }
    }
}

/// <summary>One undo step of a Labels layer: the whole list of labels before and after (labels are small).</summary>
public sealed class LabelsCommand(string name, List<MapLabel> target, List<MapLabel> before, List<MapLabel> after, Action redraw) : IUndoCommand
{
    public string Name { get; } = name;
    public List<MapLabel> Target { get; } = target;
    public List<MapLabel> Before { get; } = before;
    public List<MapLabel> After { get; } = after;
    public DateTime Made { get; } = DateTime.UtcNow;
    public void Undo() => Apply(Before);
    public void Redo() => Apply(After);

    private void Apply(List<MapLabel> state)
    {
        Target.Clear();
        Target.AddRange(state.Select(l => l.Copy()));
        redraw();
    }

    public static List<MapLabel> Snapshot(IEnumerable<MapLabel> labels) => labels.Select(l => l.Copy()).ToList();
}
