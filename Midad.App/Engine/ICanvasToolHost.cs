using Avalonia.Input;
using SkiaSharp;

namespace Midad.Engine;

/// <summary>Brush outline drawn at the cursor: diameter in map pixels and shape.</summary>
public readonly record struct CursorOutline(int Size, bool Square);

/// <summary>
/// Temporary drawing shown over the map while a tool is in use (never written to tiles).
/// Immutable: the host builds a new one for every change, so the render thread can read it safely.
/// </summary>
public sealed class ToolOverlay
{
    /// <summary>Line / curve preview in map coordinates, stroked with StrokeWidth map pixels.</summary>
    public SKPath? Stroke { get; init; }
    public SKColor StrokeColor { get; init; }
    public float StrokeWidth { get; init; }
    public bool StrokeAntialias { get; init; }

    /// <summary>Draggable handles (map coordinates).</summary>
    public IReadOnlyList<SKPoint> Handles { get; init; } = [];

    /// <summary>Lasso outline in progress (map coordinates), drawn as marching ants.</summary>
    public SKPath? Lasso { get; init; }

    /// <summary>Move tool box: 4 corners and 8 square handles (map coordinates).</summary>
    public SKPoint[]? Frame { get; init; }
    public SKPoint[] FrameHandles { get; init; } = [];

    /// <summary>A picture drawn over the map (live scale / rotate, Pin Alignment), through PreviewMatrix (image pixels to map).</summary>
    public SKImage? Preview { get; init; }
    public SKMatrix PreviewMatrix { get; init; } = SKMatrix.Identity;
    public float PreviewOpacity { get; init; } = 1;

    /// <summary>Pin Alignment pairs: a point on the reference and where it belongs on the map (To null while waiting).</summary>
    public IReadOnlyList<(SKPoint From, SKPoint? To)> Pins { get; init; } = [];
}

/// <summary>
/// What the map canvas talks to while a tool is used. The canvas converts screen positions to
/// map pixel coordinates and forwards them; the host (the main view model) does the work.
/// </summary>
public interface ICanvasToolHost
{
    /// <summary>Raised when the canvas must redraw (pixels changed, undo, tool switched).</summary>
    event Action? CanvasInvalidated;

    /// <summary>Outline to draw around the cursor, or null to use the tool's own cursor.</summary>
    CursorOutline? Outline { get; }

    /// <summary>The active tool, so the canvas can show its Paint.NET-style cursor.</summary>
    Models.ToolKind ActiveTool { get; }

    /// <summary>Selection outline in map coordinates, drawn as marching ants. Null when nothing is selected.</summary>
    SelectionOutlines? SelectionOutline { get; }

    /// <summary>The selected pixels, tinted blue on screen. Never changed in place once set.</summary>
    SelectionMask? Selection { get; }

    ToolOverlay? Overlay { get; }

    /// <summary>No blue tint over the selection (a picked-up / pasted image shows as it is, per the user).</summary>
    bool HideTint { get; }

    /// <summary>Screen pixels per map pixel, set by the canvas (used for handle hit-testing).</summary>
    double ViewScale { get; set; }

    /// <summary>Alt+Wheel over the map: change the tool's main setting (size, mode, tolerance).</summary>
    void AdjustMainSetting(int direction);
    /// <summary>Ctrl+Alt+Wheel: the tool's second setting (Wand: tolerance, Bucket: Gap Jump, Brush: opacity, ...).</summary>
    void AdjustSecondSetting(int direction);

    /// <summary>Keys held while the pointer moves (Shift: keep the shape, snap the angle).</summary>
    KeyModifiers Modifiers { get; set; }

    /// <summary>A cursor name for the spot under the mouse ("move", "rotate", "nwse", "nesw", "ns", "we"), or null for the tool's own.</summary>
    string? HoverCursor(double x, double y);

    void PointerDown(double x, double y, bool rightButton, KeyModifiers modifiers);
    void PointerDrag(double x, double y);
    void PointerUp();
}
