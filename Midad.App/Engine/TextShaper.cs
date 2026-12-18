using System.Collections.Concurrent;
using HarfBuzzSharp;
using SkiaSharp;
using HbBuffer = HarfBuzzSharp.Buffer;
using HbFont = HarfBuzzSharp.Font;

namespace Midad.Engine;

/// <summary>A line of text shaped by HarfBuzz: glyph ids with their positions (left to right on screen).</summary>
public sealed class ShapedText(SKFont font, ushort[] glyphs, SKPoint[] positions, float[] advances, float width)
{
    public SKFont Font { get; } = font;
    public ushort[] Glyphs { get; } = glyphs;
    /// <summary>Pen position of each glyph, relative to the start of the line on its baseline.</summary>
    public SKPoint[] Positions { get; } = positions;
    /// <summary>How far each glyph moves the pen (used to lay glyphs along a curve).</summary>
    public float[] Advances { get; } = advances;
    public float Width { get; } = width;
    public bool IsEmpty => Glyphs.Length == 0;

    /// <summary>The whole line as one text blob, its start at (0, 0) on the baseline.</summary>
    public SKTextBlob? ToBlob()
    {
        if (IsEmpty) return null;
        using var b = new SKTextBlobBuilder();
        var run = b.AllocatePositionedRun(Font, Glyphs.Length);
        run.SetGlyphs(Glyphs);
        run.SetPositions(Positions);
        return b.Build();
    }
}

/// <summary>
/// Shapes text with HarfBuzz so Arabic letters join correctly (per the spec: never place Arabic letters one by
/// one by string index). The direction and script come from the text itself; HarfBuzz returns the glyphs in
/// screen order, so an Arabic line is drawn left to right like any other.
/// </summary>
public static class TextShaper
{
    private const int Scale = 512; // HarfBuzz units per em used for shaping (scaled to the font size after)
    private static readonly ConcurrentDictionary<(string, bool, bool, bool), SKTypeface> Faces = new();
    private static readonly ConcurrentDictionary<SKTypeface, (Blob Blob, Face Face, HbFont Font)> Hb = new();
    private static readonly object ShapeLock = new();

    public static bool HasArabic(string s) => s.Any(c => c is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F' or >= '\u08A0' and <= '\u08FF' or >= '\uFB50' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF');

    /// <summary>
    /// The typeface for a family and style; when it has no Arabic letters but the text needs them, the system's
    /// choice for an Arabic letter in that style (Windows: Segoe UI / Arial / Tahoma).
    /// </summary>
    public static SKTypeface Typeface(string family, bool bold, bool italic, bool arabic)
    {
        return Faces.GetOrAdd((family, bold, italic, arabic), k =>
        {
            var style = new SKFontStyle(bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
            var tf = SKFontManager.Default.MatchFamily(family, style) ?? SKFontManager.Default.MatchFamily(null, style) ?? SKTypeface.Default;
            if (arabic && tf.GetGlyph('\u0645') == 0)
                tf = SKFontManager.Default.MatchCharacter(family, style, ["ar"], '\u0645') ?? tf;
            return tf;
        });
    }

    private static (Blob Blob, Face Face, HbFont Font) HarfBuzzFor(SKTypeface tf) => Hb.GetOrAdd(tf, t =>
    {
        using var asset = t.OpenStream(out var index);
        var bytes = new byte[asset.Length];
        asset.Read(bytes, bytes.Length);
        // the font bytes live in unmanaged memory for as long as the app runs (one copy per typeface)
        var mem = System.Runtime.InteropServices.Marshal.AllocHGlobal(bytes.Length);
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, mem, bytes.Length);
        var blob = new Blob(mem, bytes.Length, MemoryMode.ReadOnly);
        var face = new Face(blob, index);
        var font = new HbFont(face);
        font.SetScale(Scale, Scale);
        font.SetFunctionsOpenType();
        return (blob, face, font);
    });

    private enum Dir { L, R, N }

    private static Dir DirOf(char c)
    {
        if (c is >= '\u0660' and <= '\u0669' or >= '\u06F0' and <= '\u06F9') return Dir.L; // Arabic-Indic digits read left to right
        if (c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF') return Dir.R;
        if (char.IsLetterOrDigit(c)) return Dir.L;
        return Dir.N;
    }

    /// <summary>
    /// Splits a line into runs of one direction (a small bidi: an Arabic line is right to left, numbers and Latin
    /// words inside it stay left to right, spaces and marks go with their neighbours), in reading order.
    /// </summary>
    private static List<(int Start, int Length, bool Rtl)> Runs(string text, bool rtlLine)
    {
        var dirs = text.Select(DirOf).ToArray();
        for (var i = 0; i < dirs.Length; i++)
        {
            if (dirs[i] != Dir.N) continue;
            var j = i;
            while (j < dirs.Length && dirs[j] == Dir.N) j++;
            var prev = i > 0 ? dirs[i - 1] : (rtlLine ? Dir.R : Dir.L);
            var next = j < dirs.Length ? dirs[j] : (rtlLine ? Dir.R : Dir.L);
            var d = prev == next ? prev : (rtlLine ? Dir.R : Dir.L);
            for (var k = i; k < j; k++) dirs[k] = d;
            i = j - 1;
        }
        var runs = new List<(int, int, bool)>();
        for (var i = 0; i < dirs.Length;)
        {
            var j = i;
            while (j < dirs.Length && dirs[j] == dirs[i]) j++;
            runs.Add((i, j - i, dirs[i] == Dir.R));
            i = j;
        }
        return runs;
    }

    /// <summary>Shapes one line. <paramref name="spacing"/> adds that many pixels after every letter (not inside Arabic joins).</summary>
    public static ShapedText Shape(string text, SKTypeface tf, float size, float spacing = 0)
    {
        var font = new SKFont(tf, size) { Subpixel = true, Edging = SKFontEdging.Antialias };
        if (string.IsNullOrEmpty(text)) return new ShapedText(font, [], [], [], 0);
        var hb = HarfBuzzFor(tf);
        var arabic = HasArabic(text);
        var runs = Runs(text, arabic);
        if (arabic) runs.Reverse(); // a right-to-left line shows its last run on the left
        var k = size / Scale;
        var glyphs = new List<ushort>();
        var points = new List<SKPoint>();
        var advances = new List<float>();
        float x = 0;
        foreach (var (start, length, rtl) in runs)
        {
            GlyphInfo[] infos;
            GlyphPosition[] pos;
            lock (ShapeLock)
            {
                using var buf = new HbBuffer();
                buf.AddUtf16(text, start, length);
                buf.GuessSegmentProperties();
                buf.Direction = rtl ? Direction.RightToLeft : Direction.LeftToRight;
                hb.Font.Shape(buf);
                infos = buf.GlyphInfos.ToArray();
                pos = buf.GlyphPositions.ToArray();
            }
            for (var i = 0; i < infos.Length; i++)
            {
                glyphs.Add((ushort)infos[i].Codepoint);
                // HarfBuzz +Y is up, Skia +Y is down
                points.Add(new SKPoint(x + pos[i].XOffset * k, -pos[i].YOffset * k));
                var cluster = (int)infos[i].Cluster;
                // letter spacing never splits a joined Arabic word: there only after spaces
                var extra = !rtl || (cluster < text.Length && char.IsWhiteSpace(text[cluster])) ? spacing : 0;
                var adv = pos[i].XAdvance * k + extra;
                advances.Add(adv);
                x += adv;
            }
        }
        if (spacing != 0 && !arabic && glyphs.Count > 0) x -= spacing; // no spacing after the last letter
        return new ShapedText(font, glyphs.ToArray(), points.ToArray(), advances.ToArray(), Math.Max(0, x));
    }
}
