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

    public CursorOutline? Outline => _pin != null ? null : SelectedTool.Kind switch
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
        if (newValue.Kind != ToolKind.Picker) { _pickForLock = false; _pickForGlow = false; } // another tool cancels the lock pick
        if (oldValue != null && oldValue.Kind != newValue.Kind) OnToolSwitchedAway();
        if (oldValue?.Kind != newValue.Kind) SwapToolModes(oldValue?.Kind, newValue.Kind);
        RememberPreviousTool(oldValue);
        OnFlagSelectionChanged();
        OnLabelToolChanged();
        FoldColorsForFlags(oldValue?.Kind, newValue.Kind);
        SmartSelectLayer();
    }

    private static SKColor ToSk(Color c) => new(c.R, c.G, c.B, c.A);

    // ---------------- ICanvasToolHost ----------------

    public void PointerDown(double x, double y, bool rightButton, KeyModifiers modifiers)
    {
        if (IsBusy) return; // a file is being opened or saved
        if (_pin != null) { PinDown(x, y, rightButton); return; }
        SmartSelectLayer();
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
            case ToolKind.Move:
                _lastMoveX = x; _lastMoveY = y;
                if (!rightButton) MoveDown(x, y);
                break;
            case ToolKind.Flag:
                FlagDown(x, y, rightButton);
                break;
            case ToolKind.Text:
                LabelDown(x, y, rightButton);
                break;
            default:
                StatusMessage = $"{SelectedTool.Name} arrives in a later phase";
                break;
        }
    }

    public void PointerDrag(double x, double y)
    {
        if (_pin != null) { PinDrag(x, y); return; }
        if (SelectedTool.Kind == ToolKind.Lasso) { LassoDrag(x, y); return; }
        if (SelectedTool.Kind == ToolKind.Line) { LineDrag(x, y); return; }
        if (SelectedTool.Kind == ToolKind.Move) { _lastMoveX = x; _lastMoveY = y; MoveDrag(x, y); return; }
        if (SelectedTool.Kind == ToolKind.Flag) { FlagDrag(x, y); return; }
        if (SelectedTool.Kind == ToolKind.Text) { LabelDrag(x, y); return; }
        if (_liveDragging) { LiveDrag(x, y); return; }
        if (_dash != null) { _dash.LineTo(x, y); CanvasInvalidated?.Invoke(); return; }
        if (_stroke == null) return;
        _stroke.LineTo(x, y);
        CanvasInvalidated?.Invoke();
    }

    public void PointerUp()
    {
        if (_pin != null) { PinUp(); return; }
        if (SelectedTool.Kind == ToolKind.Lasso && LassoTypeIndex == 0) { FinishLasso(); return; }
        if (SelectedTool.Kind == ToolKind.Line) { LineUp(); return; }
        if (SelectedTool.Kind == ToolKind.Move) { MoveUp(_lastMoveX, _lastMoveY); return; }
        if (SelectedTool.Kind == ToolKind.Flag) { FlagUp(); return; }
        if (SelectedTool.Kind == ToolKind.Text) { LabelUp(); return; }
        if (_liveDragging) { LiveDragEnd(); return; }
        if (_session == null) return;
        var annexNote = _annexStroke && _stroke != null ? FinishAnnexStroke(_stroke, _session) : null;
        _annexStroke = false;
        IUndoCommand? cmd = _session.Commit(_strokeName);
        if (_strokeExtra.Count > 0)
        {
            if (cmd != null) _strokeExtra.Add(cmd);
            cmd = new CompositeCommand(_strokeName, _strokeExtra.ToList());
            _strokeExtra.Clear();
        }
        if (cmd != null) Document.History.Push(cmd);
        _stroke = null;
        _dash = null;
        _session = null;
        if (annexNote != null && cmd != null) { AfterEdit(annexNote); return; }
        AfterEdit(cmd is TileDiffCommand td ? $"{_strokeName} stroke ({td.TileCount} tile{(td.TileCount == 1 ? "" : "s")})" : cmd != null ? $"{_strokeName} stroke" : "Nothing changed");
    }

    private double _lastMoveX, _lastMoveY;
    private readonly List<IUndoCommand> _strokeExtra = new();
    private DashBrush? _dash;

    /// <summary>
    /// The occupation (dashed) brush: along the stroke, Dash px of the paint colour, then Gap px left
    /// see-through (or painted with the other colour), again and again. Real pixels on the layer, so
    /// the bucket can recolour them later.
    /// </summary>
    private sealed class DashBrush
    {
        private readonly TileBuffer _buf;
        private readonly TileEditSession _session;
        private readonly StrokeSettings _paint;
        private readonly StrokeSettings? _gapPaint;
        private readonly float _dashLen, _gapLen;
        private float _pos;
        private bool _inDash = true;
        private Stroke? _cur;
        private SKPoint _last;
        public Stroke First { get; }

        public DashBrush(TileBuffer buf, TileEditSession session, StrokeSettings paint, StrokeSettings? gapPaint, int dash, int gap, double x, double y)
        {
            _buf = buf; _session = session; _paint = paint; _gapPaint = gapPaint;
            // round ends reach half the size past each dash: with see-through gaps, shorten the
            // dashes and widen the gaps by the size so they look as long as asked
            var w = paint.Size;
            _dashLen = gapPaint == null && gap > 0 ? Math.Max(0.5f, dash - w) : dash;
            _gapLen = gapPaint == null && gap > 0 ? gap + w : gap;
            _last = new SKPoint((float)x, (float)y);
            First = _cur = new Stroke(buf, paint, session, x, y);
        }

        public void LineTo(double x, double y)
        {
            var p = new SKPoint((float)x, (float)y);
            var len = SKPoint.Distance(_last, p);
            var t = 0f;
            while (t < len)
            {
                var phase = _inDash ? _dashLen : _gapLen;
                var step = Math.Min(phase - _pos, len - t);
                t += step;
                _pos += step;
                var q = new SKPoint(_last.X + (p.X - _last.X) * t / len, _last.Y + (p.Y - _last.Y) * t / len);
                _cur?.LineTo(q.X, q.Y);
                if (_pos >= phase - 1e-4f)
                {
                    _pos = 0;
                    if (_gapLen > 0) _inDash = !_inDash;
                    var s = _inDash ? _paint : _gapPaint;
                    _cur = s == null ? null : new Stroke(_buf, s, _session, q.X, q.Y);
                }
            }
            _last = p;
        }
    }

    private void BeginStroke(double x, double y, Color color, bool erase, int size, string name)
    {
        if (LayerLocked()) return;
        _strokeName = name;
        var buffer = Document.Layer;
        _strokeExtra.Clear();
        _session = new TileEditSession(buffer);
        var settings = new StrokeSettings(Math.Max(1, size), ShapeIndex == 1, ToolOpacity / 100.0, HardEdge, BorderLock, ToSk(color), erase, Clip);
        _dash = null;
        _annexStroke = false;
        if (!erase && PatternIndex == 2 && SelectedTool.Kind == ToolKind.Brush)
        {
            // Annex brush (per the user): draw the new border (the clicked button's colour, brush size = its thickness)
            // from the winner (the other colour) across the land it takes; the cut-off land joins it on release
            _annexSecondary = color == SecondaryColor && color != PrimaryColor;
            if (AnnexColorProblem(brush: true, _annexSecondary) is { } problem) { _session = null; AfterEdit(problem); return; }
            _annexStroke = true;
            var (nationColor, borderColor) = AnnexColors(brush: true, _annexSecondary);
            _strokeName = "Annex";
            settings = settings with { Color = ToSk(borderColor), Opacity = 1, HardEdge = true, BorderLock = false,
                Skip = Annex.BrushSkips(Annex.Argb(ToSk(borderColor)), Annex.Argb(ToSk(nationColor))) };
            _stroke = new Stroke(buffer, settings, _session, x, y);
            CanvasInvalidated?.Invoke();
            return;
        }
        if (!erase && PatternIndex == 1 && SelectedTool.Kind == ToolKind.Brush)
        {
            // Occupation (dashed) brush, per the user: paint, stop (see-through or the other colour), paint again
            var other = color == SecondaryColor ? PrimaryColor : SecondaryColor;
            _dash = new DashBrush(buffer, _session, settings, BrushGapIndex == 1 ? settings with { Color = ToSk(other) } : null,
                Math.Max(1, BrushDash), Math.Max(0, BrushGap), x, y);
            _stroke = _dash.First;
            _strokeName = "Occupation Brush";
            CanvasInvalidated?.Invoke();
            return;
        }
        _stroke = new Stroke(buffer, settings, _session, x, y);
        CanvasInvalidated?.Invoke();
    }

    private void Pick(double x, double y, bool secondary, bool switchBack)
    {
        var px = (int)Math.Floor(x);
        var py = (int)Math.Floor(y);
        if (px < 0 || py < 0 || px >= DocWidth || py >= DocHeight) return;
        // picking a lock / glow colour always reads the map as seen, never the (empty) selected layer
        var merged = SelectedTool.Kind != ToolKind.Picker || SampleIndex == 1 || _pickForGlow || _pickForLock;
        var c = merged ? Document.SampleMerged(px, py) : PaintEngine.Sample(Document.Layer, px, py);
        var color = Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);
        if (_pickForGlow)
        {
            _pickForGlow = false;
            AddGlowColorValue(color);
            if (_toolBeforePicker != null) SelectedTool = _toolBeforePicker;
            return;
        }
        if (_pickForLock)
        {
            // Border-Lock "+": the clicked colour goes into the lock list, then back to the tool before.
            _pickForLock = false;
            AddLockColorValue(color);
            if (_toolBeforePicker != null) SelectedTool = _toolBeforePicker;
            return;
        }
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
        if (_pin != null) { PinUndo(); return; }
        // undoing a move / resize keeps the image picked up, with its handles (per the user)
        if (Document.History.Last is MoveStepCommand) KeepMoveDrop(); else DropPending();
        var cmd = Document.History.Undo();
        AfterEdit(cmd == null ? "Nothing to undo" : $"Undo: {cmd.Name}");
    }

    [RelayCommand]
    private void Redo()
    {
        if (_stroke != null || IsBusy) return;
        if (_pin != null) return;
        if (Document.History.NextRedo is MoveStepCommand) KeepMoveDrop(); else DropPending();
        var cmd = Document.History.Redo();
        AfterEdit(cmd == null ? "Nothing to redo" : $"Redo: {cmd.Name}");
    }
}
