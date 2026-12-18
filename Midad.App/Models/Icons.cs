using Avalonia.Media;

namespace Midad.Models;

/// <summary>
/// All UI icons as 16x16 vector line-art geometries (stroked, never emoji glyphs).
/// Rendered with the "icon" Path style defined in App.axaml.
/// </summary>
public static class Icons
{
    private static Geometry P(string d) => Geometry.Parse(d);

    // Tools
    public static Geometry Brush { get; } = P("M10.5,2.5 L13.5,5.5 L5,14 L2,14 L2,11 Z M9,4 L12,7");
    public static Geometry Eraser { get; } = P("M6,14 L2.5,10.5 L9.5,3.5 L14,8 L8,14 Z M14.5,14 L6,14 M5.5,7.5 L10,12");
    public static Geometry Bucket { get; } = P("M2.5,8 L8,2.5 L13.5,8 L8,13.5 Z M2.5,8 L13.5,8 M8,2.5 L6,0.8 M14.5,11 C14.5,12.2 13.9,13 13.2,13 C12.5,13 12,12.2 12,11 C12,10 13.2,8.8 13.2,8.8 C13.2,8.8 14.5,10 14.5,11 Z");
    public static Geometry Wand { get; } = P("M1.5,14.5 L9.5,6.5 M10,1 L10,3 M14.5,6 L12.5,6 M13,2.5 L11.8,3.7 M7,2.5 L8.2,3.7 M13,9.5 L11.8,8.3 M8.5,5.5 L10.5,7.5");
    public static Geometry Lasso { get; } = P("M8,2 C11.9,2 14.5,3.7 14.5,6.2 C14.5,8.7 11.9,10.4 8,10.4 C4.1,10.4 1.5,8.7 1.5,6.2 C1.5,3.7 4.1,2 8,2 Z M5.2,10 C4,11.4 4.6,13.2 6.2,13.1 C7.4,13 7.6,14.2 6.6,15");
    public static Geometry Picker { get; } = P("M13.6,2.4 C12.8,1.6 11.6,1.6 10.8,2.4 L8.8,4.4 L11.6,7.2 L13.6,5.2 C14.4,4.4 14.4,3.2 13.6,2.4 Z M7.6,3.6 L12.4,8.4 M9.6,6.4 L3.4,12.6 L2.2,14.6 L1.4,13.8 L3.4,12.6");
    public static Geometry Curve { get; } = P("M2.5,12.5 C5.5,1.5 10.5,14.5 13.5,3.5 M2.5,11 A1.5,1.5 0 1,1 2.5,14 A1.5,1.5 0 1,1 2.5,11 Z M13.5,2 A1.5,1.5 0 1,1 13.5,5 A1.5,1.5 0 1,1 13.5,2 Z");
    public static Geometry Move { get; } = P("M8,1.5 L8,14.5 M1.5,8 L14.5,8 M6,3.5 L8,1.5 L10,3.5 M6,12.5 L8,14.5 L10,12.5 M3.5,6 L1.5,8 L3.5,10 M12.5,6 L14.5,8 L12.5,10");
    /// <summary>Label nations: a curved baseline under a letter T (HOI4-style curved state names).</summary>
    public static Geometry LabelNations { get; } = P("M1.5,13.5 C5,9.5 11,9.5 14.5,13.5 M4.5,2.5 L11.5,2.5 M8,2.5 L8,9");
    public static Geometry TextCurve { get; } = P("M1.5,13 C4.5,5.5 11.5,5.5 14.5,13 M3.6,8.2 L2,6.4 M8,5.9 L8,3 M12.4,8.2 L14,6.4");
    public static Geometry NationTint { get; } = P("M2,13.5 L5.5,3 L9,13.5 M3.2,10 L7.8,10 M10.5,6.5 C12.5,9 14.5,10.5 14.5,12.2 A2,2 0 0 1 10.5,12.2 C10.5,10.5 10.5,9 10.5,6.5 Z");
    public static Geometry Text { get; } = P("M2.5,4 L2.5,2.5 L13.5,2.5 L13.5,4 M8,2.5 L8,13.5 M5.5,13.5 L10.5,13.5");
    public static Geometry Flag { get; } = P("M3.5,14.5 L3.5,1.5 M3.5,2.5 L12.5,2.5 L10.5,5.5 L12.5,8.5 L3.5,8.5");

    // Quick actions
    public static Geometry New { get; } = P("M3.5,1.5 L9.5,1.5 L12.5,4.5 L12.5,14.5 L3.5,14.5 Z M9.5,1.5 L9.5,4.5 L12.5,4.5");
    public static Geometry Open { get; } = P("M1.5,13.5 L1.5,2.5 L6,2.5 L7.5,4 L13,4 L13,6.5 M1.5,13.5 L3.5,6.5 L15,6.5 L13,13.5 Z");
    public static Geometry Save { get; } = P("M2.5,2.5 L11.5,2.5 L13.5,4.5 L13.5,13.5 L2.5,13.5 Z M5,2.5 L5,6 L10,6 L10,2.5 M4.5,13.5 L4.5,9.5 L11.5,9.5 L11.5,13.5");
    public static Geometry Undo { get; } = P("M5.5,3 L2.5,6 L5.5,9 M2.5,6 L10,6 C12.5,6 14,7.5 14,9.8 C14,12.1 12.5,13.5 10,13.5 L7,13.5");
    /// <summary>Circular arrow: update flags to their era's year.</summary>
    public static Geometry Update { get; } = P("M13,8.5 A5,5 0 1 1 11.2,4.2 M11.6,1.6 L11.6,4.6 L8.6,4.6");
    public static Geometry Redo { get; } = P("M10.5,3 L13.5,6 L10.5,9 M13.5,6 L6,6 C3.5,6 2,7.5 2,9.8 C2,12.1 3.5,13.5 6,13.5 L9,13.5");
    public static Geometry Cut { get; } = P("M4.5,10 A2,2 0 1,1 4.5,14 A2,2 0 1,1 4.5,10 Z M11.5,10 A2,2 0 1,1 11.5,14 A2,2 0 1,1 11.5,10 Z M5.6,10.3 L11,1.5 M10.4,10.3 L5,1.5");
    public static Geometry Copy { get; } = P("M5.5,5.5 L13.5,5.5 L13.5,14.5 L5.5,14.5 Z M10.5,5.5 L10.5,1.5 L2.5,1.5 L2.5,10.5 L5.5,10.5");
    public static Geometry Paste { get; } = P("M4,3 L2.5,3 L2.5,14.5 L13.5,14.5 L13.5,3 L12,3 M5.5,1.5 L10.5,1.5 L10.5,4.5 L5.5,4.5 Z");
    public static Geometry Deselect { get; } = P("M2.5,4.5 L2.5,2.5 L4.5,2.5 M7,2.5 L9,2.5 M11.5,2.5 L13.5,2.5 L13.5,4.5 M13.5,7 L13.5,9 M13.5,11.5 L13.5,13.5 L11.5,13.5 M9,13.5 L7,13.5 M4.5,13.5 L2.5,13.5 L2.5,11.5 M2.5,9 L2.5,7 M6,6 L10,10 M10,6 L6,10");
    public static Geometry Swap { get; } = P("M3.5,12 L3.5,6 C3.5,4.6 4.6,3.5 6,3.5 L12.5,3.5 M10.5,1.5 L12.5,3.5 L10.5,5.5 M12.5,4 L12.5,10 C12.5,11.4 11.4,12.5 10,12.5 L3.5,12.5 M5.5,10.5 L3.5,12.5 L5.5,14.5");

    // Layers
    public static Geometry Eye { get; } = P("M1.5,8 C3.5,4.6 5.6,3.5 8,3.5 C10.4,3.5 12.5,4.6 14.5,8 C12.5,11.4 10.4,12.5 8,12.5 C5.6,12.5 3.5,11.4 1.5,8 Z M8,6 A2,2 0 1,1 8,10 A2,2 0 1,1 8,6 Z");
    public static Geometry EyeOff { get; } = P("M1.5,8 C3.5,4.6 5.6,3.5 8,3.5 C10.4,3.5 12.5,4.6 14.5,8 C12.5,11.4 10.4,12.5 8,12.5 C5.6,12.5 3.5,11.4 1.5,8 Z M2.5,2.5 L13.5,13.5");
    public static Geometry Lock { get; } = P("M3.5,7.5 L12.5,7.5 L12.5,14 L3.5,14 Z M5.5,7.5 L5.5,5 C5.5,3.5 6.5,2.5 8,2.5 C9.5,2.5 10.5,3.5 10.5,5 L10.5,7.5");
    public static Geometry Unlock { get; } = P("M3.5,7.5 L12.5,7.5 L12.5,14 L3.5,14 Z M5.5,7.5 L5.5,5 C5.5,3.5 6.5,2.5 8,2.5 C9.2,2.5 10.1,3.1 10.4,4.2");
    public static Geometry Folder { get; } = P("M1.5,13.5 L1.5,2.5 L6,2.5 L7.5,4 L14.5,4 L14.5,13.5 Z M1.5,6 L14.5,6");
    public static Geometry Layer { get; } = P("M8,2 L14.5,5.5 L8,9 L1.5,5.5 Z M1.5,8.5 L8,12 L14.5,8.5");
    public static Geometry Reference { get; } = P("M2.5,3.5 L13.5,3.5 L13.5,12.5 L2.5,12.5 Z M2.5,10.5 L6,7 L9,10 L10.5,8.5 L13.5,11.5 M10.5,5.5 A1,1 0 1,1 10.5,7.5 A1,1 0 1,1 10.5,5.5 Z");
    public static Geometry Glow { get; } = P("M8,5 A3,3 0 1,1 8,11 A3,3 0 1,1 8,5 Z M8,0.8 L8,2.5 M8,13.5 L8,15.2 M0.8,8 L2.5,8 M13.5,8 L15.2,8 M2.9,2.9 L4.1,4.1 M11.9,11.9 L13.1,13.1 M2.9,13.1 L4.1,11.9 M11.9,4.1 L13.1,2.9");
    public static Geometry Topo { get; } = P("M1,13.5 L6,4.5 L9,10 L11,7 L15,13.5 Z");
    public static Geometry Pin { get; } = P("M8,14.5 C8,14.5 3,9.5 3,6.5 C3,3.5 5.2,1.5 8,1.5 C10.8,1.5 13,3.5 13,6.5 C13,9.5 8,14.5 8,14.5 Z M8,5 A1.5,1.5 0 1,1 8,8 A1.5,1.5 0 1,1 8,5 Z");
    public static Geometry Globe { get; } = P("M8,1.5 A6.5,6.5 0 1,1 8,14.5 A6.5,6.5 0 1,1 8,1.5 Z M1.5,8 L14.5,8 M8,1.5 C5.6,4 5.6,12 8,14.5 M8,1.5 C10.4,4 10.4,12 8,14.5");
    public static Geometry NewLayer { get; } = P("M2.5,2.5 L13.5,2.5 L13.5,13.5 L2.5,13.5 Z M8,5 L8,11 M5,8 L11,8");
    public static Geometry NewEra { get; } = P("M1.5,13.5 L1.5,2.5 L6,2.5 L7.5,4 L14.5,4 L14.5,13.5 Z M8,6.5 L8,11.5 M5.5,9 L10.5,9");
    public static Geometry MoveUp { get; } = P("M8,13.5 L8,2.5 M4,6.5 L8,2.5 L12,6.5");
    public static Geometry MoveDown { get; } = P("M8,2.5 L8,13.5 M4,9.5 L8,13.5 L12,9.5");
    public static Geometry History { get; } = P("M8,2 A6,6 0 1,1 2.4,5.8 M2,2.5 L2.4,5.8 L5.6,5.3 M8,5 L8,8.5 L10.5,10");
    public static Geometry CollapseLeft { get; } = P("M10,3.5 L5.5,8 L10,12.5");
    public static Geometry CollapseRight { get; } = P("M6,3.5 L10.5,8 L6,12.5");
    public static Geometry FoldOpen { get; } = P("M3.5,6 L8,10.5 L12.5,6");
    public static Geometry CloneEra { get; } = P("M1.5,5.5 L1.5,13.5 L10.5,13.5 L10.5,6.5 L6,6.5 L5,5.5 Z M5.5,3.5 L5.5,2.5 L9,2.5 L10,3.5 L14.5,3.5 L14.5,10.5 L12.5,10.5");
    public static Geometry MergeDown { get; } = P("M2.5,2.5 L13.5,2.5 L13.5,6.5 L2.5,6.5 Z M8,7.5 L8,11 M5.5,9 L8,11.5 L10.5,9 M2.5,12.5 L13.5,12.5 L13.5,14.5 L2.5,14.5 Z");
    public static Geometry Delete { get; } = P("M2.5,4 L13.5,4 M6,4 L6,2 L10,2 L10,4 M3.5,4 L4.5,14.5 L11.5,14.5 L12.5,4 M6.5,7 L6.5,12 M9.5,7 L9.5,12");

    // Zoom & steppers
    public static Geometry Plus { get; } = P("M8,3 L8,13 M3,8 L13,8");
    public static Geometry Minus { get; } = P("M3,8 L13,8");
    public static Geometry Close { get; } = P("M4,4 L12,12 M12,4 L4,12");
    public static Geometry ChevronDown { get; } = P("M4,6 L8,10 L12,6");
    public static Geometry ChevronRight { get; } = P("M6,4 L10,8 L6,12");
    public static Geometry Search { get; } = P("M7,2.5 A4.5,4.5 0 1,1 7,11.5 A4.5,4.5 0 1,1 7,2.5 Z M10.3,10.3 L13.5,13.5");
    public static Geometry TriUp { get; } = P("M0,4 L4,0 L8,4 Z");
    public static Geometry TriDown { get; } = P("M0,0 L8,0 L4,4 Z");

    // Option buttons (Paint.NET-style). *Fill geometries are filled, the rest are stroked.
    public static Geometry ShapeCircle { get; } = P("M8,2.5 A5.5,5.5 0 1,1 8,13.5 A5.5,5.5 0 1,1 8,2.5 Z");
    public static Geometry ShapeSquare { get; } = P("M2.5,2.5 H13.5 V13.5 H2.5 Z");
    public static Geometry SelA { get; } = P("M2.5,2.5 H10.5 V10.5 H2.5 Z");
    public static Geometry SelB { get; } = P("M5.5,5.5 H13.5 V13.5 H5.5 Z");
    public static Geometry SelAB { get; } = P("M2.5,2.5 H10.5 V10.5 H2.5 Z M5.5,5.5 H13.5 V13.5 H5.5 Z");
    public static Geometry SelReplaceFill { get; } = P("M5,5 H14 V14 H5 Z");
    public static Geometry SelUnionFill { get; } = P("M2,2 H11 V5 H14 V14 H5 V11 H2 Z");
    public static Geometry SelSubtractFill { get; } = P("M2,2 H11 V5 H5 V11 H2 Z");
    public static Geometry SelIntersectFill { get; } = P("M5,5 H11 V11 H5 Z");
    public static Geometry LassoFree { get; } = P("M4,10.5 C1.5,7 3.5,2.5 8.5,2.5 C13,2.5 14.5,6 13,8.5 C11.5,11 8,11 7,10 C6,9 7.5,8 8.5,9 C9.5,10 9,13 7,13.5");
    public static Geometry LassoPoly { get; } = P("M2.5,11.5 L5,3 L13,5 L11,13 Z");
    public static Geometry BendCurvy { get; } = P("M2,12 C4,2 8,2 8,8 C8,14 12,14 14,4");
    public static Geometry BendSharp { get; } = P("M2,12 L5.5,4 L10,12 L14,4");
    public static Geometry FillSolid { get; } = P("M2,2 H14 V14 H2 Z");
    /// <summary>Occupation layer: a flag-like zone with diagonal hatching.</summary>
    public static Geometry Occupation { get; } = P("M2.5,3.5 H13.5 V12.5 H2.5 Z M2.5,8.5 L7.5,3.5 M2.5,12.5 L11.5,3.5 M6.5,12.5 L13.5,5.5 M10.5,12.5 L13.5,9.5");
    public static Geometry FillStripes { get; } = P("M2.5,2.5 H13.5 V13.5 H2.5 Z M2.5,8 L8,2.5 M2.5,13.5 L13.5,2.5 M8,13.5 L13.5,8");
    /// <summary>Annex: a square split by a border, the arrow takes the other half.</summary>
    public static Geometry FillAnnex { get; } = P("M2.5,2.5 H13.5 V13.5 H2.5 Z M8,2.5 V13.5 M4,8 H11 M9,6 L11,8 L9,10");
    public static Geometry LineSolid { get; } = P("M2,8 H14");
    public static Geometry LinePin { get; } = P("M2.5,13.5 L9,7");
    public static Geometry LinePinDot { get; } = P("M14,5 A3,3 0 1 1 8,5 A3,3 0 1 1 14,5 Z");
    public static Geometry LineDashed { get; } = P("M2,8 H5 M7,8 H9 M11,8 H14");
}
