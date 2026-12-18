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
    /// <summary>Ctrl+Alt+Wheel (per the user): the second most used setting of the tool.</summary>
    public void AdjustSecondSetting(int dir)
    {
        if (dir == 0) return;
        switch (SelectedTool.Kind)
        {
            case ToolKind.Wand:
                Tolerance = Math.Clamp(Math.Round(Tolerance / 5) * 5 + dir * 5, 0, 100);
                StatusMessage = $"Tolerance: {Tolerance:0}%";
                break;
            case ToolKind.Bucket:
                GapJump = Math.Clamp(GapJump + dir, 0, 35);
                StatusMessage = $"Gap Jump: {GapJump:0} px";
                break;
            case ToolKind.Brush or ToolKind.Eraser:
                ToolOpacity = Math.Clamp(Math.Round(ToolOpacity / 5) * 5 + dir * 5, 1, 100);
                StatusMessage = $"Opacity: {ToolOpacity:0}%";
                break;
            case ToolKind.Line:
                LineJoints = Math.Clamp(JointCount + dir, 0, 12);
                StatusMessage = $"Joints: {JointCount:0}";
                break;
            case ToolKind.Lasso:
                LassoTypeIndex = LassoTypeIndex == 1 ? 0 : 1;
                StatusMessage = $"Lasso type: {(LassoTypeIndex == 1 ? "Polygon" : "Freehand")}";
                break;
            case ToolKind.Picker:
                SwitchBack = !SwitchBack;
                StatusMessage = $"Switch back after pick: {(SwitchBack ? "on" : "off")}";
                break;
            default:
                StatusMessage = $"{SelectedTool.Name} has no second quick setting yet";
                break;
        }
    }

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
            case ToolKind.Flag:
                FlagHeight = Math.Clamp(FlagHeight + dir * Math.Max(1, Math.Round(FlagHeight / 10)), 4, 4000);
                StatusMessage = $"Flag height: {FlagHeight:0} px";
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
        if (NameEnter()) return;
        if (_pin != null) { ApplyPinAlign(); return; }
        if (DeselectLabel()) { StatusMessage = "Done"; return; }
        if (DeselectFlag()) { StatusMessage = "Done"; return; }
        if (_move != null) { FinishMove(); StatusMessage = "Done"; return; }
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
