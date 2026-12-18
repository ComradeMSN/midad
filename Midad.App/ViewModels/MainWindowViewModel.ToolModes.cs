using Midad.Models;

namespace Midad.ViewModels;

/// <summary>
/// Per the user: pressing a tool's key again cycles its mode (B: Solid, Occupation, Annex; F the same;
/// W: Replace, Add, Subtract, Intersect; S: Freehand, Polygon; K: Layer, Merged; L: line styles;
/// T: Straight, Curved; E: round / square; M: pixels / outline), and every tool remembers its own mode
/// when you come back to it, even where two tools share one option (Brush and Bucket fills, Wand and Lasso modes).
/// </summary>
public partial class MainWindowViewModel
{
    private readonly Dictionary<ToolKind, int> _toolPattern = new();
    private readonly Dictionary<ToolKind, int> _toolSelMode = new();

    /// <summary>The mode the tool's key cycles: (current, count, set, names), or null when it has none.</summary>
    private (int value, int count, Action<int> set, string[] names)? ToolMode(ToolKind kind) => kind switch
    {
        ToolKind.Brush => (PatternIndex, 3, v => PatternIndex = v, ["Solid", "Occupation", "Annex"]),
        ToolKind.Bucket => (PatternIndex, 3, v => PatternIndex = v, ["Solid", "Stripes", "Annex"]),
        ToolKind.Eraser => (ShapeIndex, 2, v => ShapeIndex = v, ["Round", "Square"]),
        ToolKind.Wand => (SelModeIndex, 4, v => SelModeIndex = v, ["Replace", "Add", "Subtract", "Intersect"]),
        ToolKind.Lasso => (LassoTypeIndex, 2, v => LassoTypeIndex = v, ["Freehand", "Polygon"]),
        ToolKind.Picker => (SampleIndex, 2, v => SampleIndex = v, ["Active layer", "Merged"]),
        ToolKind.Line => (LineStyleIndex, 3, v => LineStyleIndex = v, ["Solid", "Dashed", "Pin"]),
        ToolKind.Text => (TextPathIndex, 2, v => TextPathIndex = v, ["Straight", "Curved"]),
        _ => null,
    };

    /// <summary>The key of the tool already chosen was pressed again: next mode.</summary>
    private bool CycleToolMode()
    {
        if (ToolMode(SelectedTool.Kind) is not { } m) return false;
        var next = (m.value + 1) % m.count;
        m.set(next);
        StatusMessage = $"{SelectedTool.Name}: {m.names[next]}";
        return true;
    }

    /// <summary>Tool switch: keep the old tool's shared options, give the new tool back its own.</summary>
    private void SwapToolModes(ToolKind? old, ToolKind now)
    {
        if (old is { } o)
        {
            if (o is ToolKind.Brush or ToolKind.Bucket) _toolPattern[o] = PatternIndex;
            if (o is ToolKind.Wand or ToolKind.Lasso) _toolSelMode[o] = SelModeIndex;
        }
        if (now is ToolKind.Brush or ToolKind.Bucket) PatternIndex = _toolPattern.GetValueOrDefault(now);
        if (now is ToolKind.Wand or ToolKind.Lasso) SelModeIndex = _toolSelMode.GetValueOrDefault(now);
    }
}
