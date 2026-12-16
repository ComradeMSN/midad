using Avalonia.Input;

namespace Midad.Engine;

/// <summary>Brush outline drawn at the cursor: diameter in map pixels and shape.</summary>
public readonly record struct CursorOutline(int Size, bool Square);

/// <summary>
/// What the map canvas talks to while a tool is used. The canvas converts screen positions to
/// map pixel coordinates and forwards them; the host (the main view model) does the painting.
/// </summary>
public interface ICanvasToolHost
{
    /// <summary>Raised when the canvas must redraw (pixels changed, undo, tool switched).</summary>
    event Action? CanvasInvalidated;

    /// <summary>Outline to draw around the cursor, or null for a plain crosshair cursor.</summary>
    CursorOutline? Outline { get; }

    void PointerDown(double x, double y, bool rightButton, KeyModifiers modifiers);
    void PointerDrag(double x, double y);
    void PointerUp();
}
