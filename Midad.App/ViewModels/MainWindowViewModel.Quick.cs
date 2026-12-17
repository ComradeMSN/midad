using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Models;

namespace Midad.ViewModels;

/// <summary>Quick keys: each tool's main setting, the shape toggle, and Enter-to-leave for the lasso.</summary>
public partial class MainWindowViewModel
{
    private ToolItem? _previousTool;

    public Geometry ShapeIcon => ShapeIndex == 1 ? Icons.ShapeSquare : Icons.ShapeCircle;

    partial void OnShapeIndexChanged(int value) => OnPropertyChanged(nameof(ShapeIcon));

    [RelayCommand]
    private void ToggleShape()
    {
        ShapeIndex = ShapeIndex == 1 ? 0 : 1;
        StatusMessage = ShapeIndex == 1 ? "Square tip" : "Round tip";
    }

    /// <summary>
    /// [ / ] and Alt+Wheel: change the active tool's main setting without reaching for the top bar.
    /// Brush, Eraser, Line: size. Wand, Lasso: selection mode. Bucket: tolerance. Picker: layer / merged.
    /// </summary>
    public void AdjustMainSetting(int dir)
    {
        if (dir == 0) return;
        switch (SelectedTool.Kind)
        {
            case ToolKind.Brush or ToolKind.Eraser or ToolKind.Line:
                NudgeSize(dir);
                break;
            case ToolKind.Wand or ToolKind.Lasso:
                SelModeIndex = ((SelModeIndex + dir) % 4 + 4) % 4;
                StatusMessage = $"Selection mode: {(Engine.SelectionMode)SelModeIndex}";
                break;
            case ToolKind.Bucket:
                Tolerance = Math.Clamp(Math.Round(Tolerance / 5) * 5 + dir * 5, 0, 100);
                StatusMessage = $"Tolerance: {Tolerance:0}%";
                break;
            case ToolKind.Picker:
                SampleIndex = SampleIndex == 1 ? 0 : 1;
                StatusMessage = $"Sample: {(SampleIndex == 1 ? "Merged" : "Layer")}";
                break;
            default:
                StatusMessage = $"{SelectedTool.Name} has no quick setting yet";
                break;
        }
    }

    /// <summary>
    /// Enter. First Enter closes a polygon lasso (or lets go of line handles);
    /// Enter again with nothing pending leaves the lasso for the tool used before it.
    /// </summary>
    public void EnterPressed()
    {
        if (_live != null) { CommitLive(); StatusMessage = "Done"; return; }
        if (_lasso != null || _line != null) { CommitPending(); return; }
        if (SelectedTool.Kind != ToolKind.Lasso) return;
        var back = _previousTool is { Kind: not ToolKind.Lasso } p ? p : Tools[0];
        SelectedTool = back;
        StatusMessage = $"Back to {back.Name}";
    }

    private void RememberPreviousTool(ToolItem? oldValue)
    {
        if (oldValue != null) _previousTool = oldValue;
    }
}
