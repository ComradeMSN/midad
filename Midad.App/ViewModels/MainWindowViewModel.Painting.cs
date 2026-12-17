using System.ComponentModel;
using Avalonia.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>Painting tools (Brush, Eraser, Color Picker) and Undo / Redo.</summary>
public partial class MainWindowViewModel : ICanvasToolHost
{
    private Stroke? _stroke;
    private TileEditSession? _session;
    private string _strokeName = "";
    private ToolItem? _toolBeforePicker;

    public event Action? CanvasInvalidated;

    /// <summary>Lets the canvas control reach the tool host through a binding.</summary>
    public ICanvasToolHost ToolHost => this;

    public CursorOutline? Outline => SelectedTool.Kind switch
    {
        ToolKind.Brush => new CursorOutline((int)BrushSize, ShapeIndex == 1),
        ToolKind.Eraser => new CursorOutline((int)EraserSize, ShapeIndex == 1),
        _ => null,
    };

    private static readonly HashSet<string> OutlineProps =
        [nameof(SelectedTool), nameof(BrushSize), nameof(EraserSize), nameof(ShapeIndex)];

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName != null && OutlineProps.Contains(e.PropertyName)) CanvasInvalidated?.Invoke();
        if (_live != null && e.PropertyName != null && LiveProps.Contains(e.PropertyName)) RequestLiveUpdate();
    }

    partial void OnSelectedToolChanged(ToolItem? oldValue, ToolItem newValue)
    {
        if (newValue.Kind == ToolKind.Picker && oldValue != null && oldValue.Kind != ToolKind.Picker)
            _toolBeforePicker = oldValue;
        if (oldValue != null && oldValue.Kind != newValue.Kind) OnToolSwitchedAway();
        RememberPreviousTool(oldValue);
    }

    private static SKColor ToSk(Color c) => new(c.R, c.G, c.B, c.A);

    // ---------------- ICanvasToolHost ----------------

    public void PointerDown(double x, double y, bool rightButton, KeyModifiers modifiers)
    {
        if (IsBusy) return; // a file is being opened or saved
        switch (SelectedTool.Kind)
        {
            case ToolKind.Brush when modifiers.HasFlag(KeyModifiers.Control):
                Pick(x, y, rightButton, switchBack: false);
                break;
            case ToolKind.Brush:
                BeginStroke(x, y, rightButton ? SecondaryColor : PrimaryColor, erase: false, (int)BrushSize, "Brush");
                break;
            case ToolKind.Eraser:
                BeginStroke(x, y, Colors.Transparent, erase: true, (int)EraserSize, "Eraser");
                break;
            case ToolKind.Picker:
                Pick(x, y, rightButton, SwitchBack);
                break;
            case ToolKind.Bucket:
                LiveClick(x, y, rightButton, modifiers);
                break;
            case ToolKind.Wand:
                if (!rightButton) LiveClick(x, y, false, modifiers);
                break;
            case ToolKind.Lasso:
                LassoDown(x, y, rightButton, modifiers);
                break;
            case ToolKind.Line:
                LineDown(x, y, rightButton);
                break;
            default:
                StatusMessage = $"{SelectedTool.Name} arrives in a later phase";
                break;
        }
    }

    public void PointerDrag(double x, double y)
    {
        if (SelectedTool.Kind == ToolKind.Lasso) { LassoDrag(x, y); return; }
        if (SelectedTool.Kind == ToolKind.Line) { LineDrag(x, y); return; }
        if (_liveDragging) { LiveDrag(x, y); return; }
        if (_stroke == null) return;
        _stroke.LineTo(x, y);
        CanvasInvalidated?.Invoke();
    }

    public void PointerUp()
    {
        if (SelectedTool.Kind == ToolKind.Lasso && LassoTypeIndex == 0) { FinishLasso(); return; }
        if (SelectedTool.Kind == ToolKind.Line) { LineUp(); return; }
        if (_liveDragging) { LiveDragEnd(); return; }
        if (_session == null) return;
        var cmd = _session.Commit(_strokeName);
        if (cmd != null) Document.History.Push(cmd);
        _stroke = null;
        _session = null;
        AfterEdit(cmd != null ? $"{_strokeName} stroke ({cmd.TileCount} tile{(cmd.TileCount == 1 ? "" : "s")})" : "Nothing changed");
    }

    private void BeginStroke(double x, double y, Color color, bool erase, int size, string name)
    {
        if (SelectedLayer?.IsLocked == true)
        {
            StatusMessage = $"Layer \"{SelectedLayer.Name}\" is locked";
            return;
        }
        _strokeName = name;
        _session = new TileEditSession(Document.Layer);
        var settings = new StrokeSettings(Math.Max(1, size), ShapeIndex == 1, ToolOpacity / 100.0, HardEdge, BorderLock, ToSk(color), erase, Clip);
        _stroke = new Stroke(Document.Layer, settings, _session, x, y);
        CanvasInvalidated?.Invoke();
    }

    private void Pick(double x, double y, bool secondary, bool switchBack)
    {
        var px = (int)Math.Floor(x);
        var py = (int)Math.Floor(y);
        if (px < 0 || py < 0 || px >= DocWidth || py >= DocHeight) return;
        var merged = SelectedTool.Kind != ToolKind.Picker || SampleIndex == 1;
        var c = PaintEngine.Sample(Document.Layer, Document.Background, px, py, merged);
        var color = Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);
        if (secondary) SecondaryColor = color; else PrimaryColor = color;
        StatusMessage = $"Picked #{c.Red:X2}{c.Green:X2}{c.Blue:X2} into {(secondary ? "secondary" : "primary")}";
        if (switchBack && _toolBeforePicker != null) SelectedTool = _toolBeforePicker;
    }

    private void AfterEdit(string status)
    {
        StatusMessage = status;
        OnPropertyChanged(nameof(MemoryText));
        CanvasInvalidated?.Invoke();
    }

    // ---------------- Undo / Redo ----------------

    [RelayCommand]
    private void Undo()
    {
        if (_stroke != null || IsBusy) return;
        // A lasso being drawn goes away on its own; the line just drawn is the last undo step.
        if (CancelLassoInProgress()) return;
        DropPending();
        var cmd = Document.History.Undo();
        AfterEdit(cmd == null ? "Nothing to undo" : $"Undo: {cmd.Name}");
    }

    [RelayCommand]
    private void Redo()
    {
        if (_stroke != null || IsBusy) return;
        DropPending();
        var cmd = Document.History.Redo();
        AfterEdit(cmd == null ? "Nothing to redo" : $"Redo: {cmd.Name}");
    }
}
