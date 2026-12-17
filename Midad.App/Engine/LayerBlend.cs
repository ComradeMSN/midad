using SkiaSharp;

namespace Midad.Engine;

/// <summary>One raster layer as the compositor sees it: pixels, opacity (0-255) and blend mode.</summary>
public readonly record struct RenderLayer(TileBuffer Buffer, byte Alpha, SKBlendMode Blend, StripeStyle? Stripes = null);

/// <summary>Layer blend modes by name (the names Paint.NET uses), and how Skia draws them.</summary>
public static class LayerBlend
{
    /// <summary>Paint.NET's blend modes, in its own order (also the order of its LayerBlendMode numbers 0-12).</summary>
    public static readonly string[] Names =
        ["Normal", "Multiply", "Color Burn", "Color Dodge", "Reflect", "Glow", "Overlay", "Difference", "Negation", "Lighten", "Darken", "Screen", "Xor"];

    /// <summary>Paint.NET 5 numbers after Xor (13 Hard Light, 14 Soft Light, 15 Color, 16 Luminosity, 17 Hue, 18 Saturation).</summary>
    private static readonly string[] Extra = ["Hard Light", "Soft Light", "Color", "Luminosity", "Hue", "Saturation"];

    public static string FromPdn(int value) =>
        value >= 0 && value < Names.Length ? Names[value] : value - Names.Length is var i && i >= 0 && i < Extra.Length ? Extra[i] : "Normal";

    /// <summary>True when Skia draws this mode exactly (Reflect, Glow, Negation and Xor fall back to Normal).</summary>
    public static bool IsExact(string name) => name is not ("Reflect" or "Glow" or "Negation" or "Xor");

    public static SKBlendMode ToSkia(string? name) => name switch
    {
        "Multiply" => SKBlendMode.Multiply,
        "Color Burn" => SKBlendMode.ColorBurn,
        "Color Dodge" => SKBlendMode.ColorDodge,
        "Overlay" => SKBlendMode.Overlay,
        "Difference" => SKBlendMode.Difference,
        "Lighten" => SKBlendMode.Lighten,
        "Darken" => SKBlendMode.Darken,
        "Screen" => SKBlendMode.Screen,
        "Hard Light" => SKBlendMode.HardLight,
        "Soft Light" => SKBlendMode.SoftLight,
        "Color" => SKBlendMode.Color,
        "Luminosity" => SKBlendMode.Luminosity,
        "Hue" => SKBlendMode.Hue,
        "Saturation" => SKBlendMode.Saturation,
        "Additive" => SKBlendMode.Plus,
        _ => SKBlendMode.SrcOver,
    };
}
