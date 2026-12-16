using System.Diagnostics;
using Avalonia.Input;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>Selection tools (Magic Wand, Lasso), Paint Bucket and Line / Curve.</summary>
public partial class MainWindowViewModel
{
    private SelectionMask? _selection;
    private List<SKPoint>? _lasso;
    private SelectionMode _lassoMode;
    private List<SKPoint>? _line;
    private int _dragHandle = -1;
    private bool _lineCreating;
    private bool _lineSecondary;

    public ToolKind ActiveTool => SelectedTool.Kind;
    public SKPath? SelectionOutline { get; private set; }
    public ToolOverlay? Overlay { get; private set; }
    public double ViewScale { get; set; } = 1;
    public bool HasSelection => _selection != null;

    /// <summary>The selection that painting is clipped to (null = paint anywhere).</summary>
    private SelectionMask? Clip => _selection;

    // ---------------- Selection ----------------

    private void SetSelection(SelectionMask? mask, string? status = null)
    {
        _selection = mask is { IsEmpty: false } ? mask : null;
        SelectionOutline = _selection?.BuildOutline();
        OnPropertyChanged(nameof(HasSelection));
        StatusMessage = status ?? (_selection == null ? "Selection cleared" : $"Selected {_selection.CountPixels():N0} pixels");
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Ctrl adds and Alt subtracts, otherwise the Mode box decides (Paint.NET behaviour).</summary>
    private SelectionMode ModeFor(KeyModifiers m) =>
        m.HasFlag(KeyModifiers.Control) ? SelectionMode.Add
        : m.HasFlag(KeyModifiers.Alt) ? SelectionMode.Subtract
        : (SelectionMode)SelModeIndex;

    [RelayCommand]
    private void Deselect() => SetSelection(null);

    [RelayCommand]
    private void SelectAll() => SetSelection(SelectionMask.All(DocWidth, DocHeight), "Selected everything");

    /// <summary>Delete key: erase what is inside the selection (undoable).</summary>
    [RelayCommand]
    private void EraseSelection()
    {
        if (_selection == null) { StatusMessage = "Nothing selected"; return; }
        if (LayerLocked()) return;
        var session = new TileEditSession(Document.Layer);
        PaintEngine.FillMask(Document.Layer, _selection, SKColors.Transparent, 1, erase: true, session);
        PushEdit(session, "Erase Selection");
    }

    private bool LayerLocked()
    {
        if (SelectedLayer?.IsLocked != true) return false;
        StatusMessage = $"Layer \"{SelectedLayer.Name}\" is locked";
        return true;
    }

    private void PushEdit(TileEditSession session, string name)
    {
        var cmd = session.Commit(name);
        if (cmd != null) Document.History.Push(cmd);
        AfterEdit(cmd == null ? "Nothing changed" : $"{name} ({cmd.TileCount} tile{(cmd.TileCount == 1 ? "" : "s")})");
    }

    // ---------------- Magic Wand ----------------

    private void WandClick(double x, double y, KeyModifiers mods)
    {
        var global = mods.HasFlag(KeyModifiers.Shift) || !Contiguous;
        var sw = Stopwatch.StartNew();
        var found = FloodFill.Find(Document.Layer, (int)Math.Floor(x), (int)Math.Floor(y), Tolerance, !global, (int)GapJump, lockBorders: false);
        var mode = ModeFor(mods);
        SetSelection(SelectionMask.Combine(_selection, found, mode),
            $"Magic Wand ({(global ? "global" : "contiguous")}, {mode}): {found.CountPixels():N0} pixels in {sw.ElapsedMilliseconds} ms");
    }

    // ---------------- Paint Bucket ----------------

    private void BucketClick(double x, double y, bool secondary, KeyModifiers mods)
    {
        if (LayerLocked()) return;
        var global = mods.HasFlag(KeyModifiers.Shift) || !Contiguous;
        var color = secondary ? SecondaryColor : PrimaryColor;
        var sw = Stopwatch.StartNew();
        var region = FloodFill.Find(Document.Layer, (int)Math.Floor(x), (int)Math.Floor(y), Tolerance, !global, (int)GapJump, BorderLock);
        if (_selection != null) region = SelectionMask.Combine(_selection, region, SelectionMode.Intersect);
        if (region.IsEmpty) { StatusMessage = "Nothing to fill there"; return; }
        var session = new TileEditSession(Document.Layer);
        PaintEngine.FillMask(Document.Layer, region, ToSk(color), ToolOpacity / 100.0, erase: false, session);
        PushEdit(session, global ? "Global Fill" : "Fill");
        StatusMessage += $" in {sw.ElapsedMilliseconds} ms" + (PatternIndex == 1 ? ". Stripes arrive in Phase 2, filled solid for now" : "");
    }

    // ---------------- Lasso ----------------

    private void LassoDown(double x, double y, bool right, KeyModifiers mods)
    {
        var p = new SKPoint((float)x, (float)y);
        if (LassoTypeIndex == 0)
        {
            _lassoMode = ModeFor(mods);
            _lasso = [p];
        }
        else
        {
            if (_lasso == null) { _lassoMode = ModeFor(mods); _lasso = [p]; }
            else if (right || (_lasso.Count >= 3 && SKPoint.Distance(p, _lasso[0]) * ViewScale <= 7)) { FinishLasso(); return; }
            else _lasso.Add(p);
        }
        UpdateLassoOverlay();
    }

    private void LassoDrag(double x, double y)
    {
        if (_lasso == null || LassoTypeIndex != 0) return;
        var p = new SKPoint((float)x, (float)y);
        if (SKPoint.Distance(p, _lasso[^1]) * ViewScale >= 1.5) _lasso.Add(p);
        UpdateLassoOverlay();
    }

    private void FinishLasso()
    {
        if (_lasso == null) return;
        var pts = _lasso;
        _lasso = null;
        Overlay = null;
        if (pts.Count < 3) { CanvasInvalidated?.Invoke(); return; }
        var shape = SelectionMask.FromPolygon(pts, DocWidth, DocHeight);
        SetSelection(SelectionMask.Combine(_selection, shape, _lassoMode));
    }

    private void UpdateLassoOverlay()
    {
        if (_lasso == null) { Overlay = null; CanvasInvalidated?.Invoke(); return; }
        var path = new SKPath();
        path.AddPoly(_lasso.ToArray(), close: LassoTypeIndex == 0);
        Overlay = new ToolOverlay { Lasso = path, Handles = LassoTypeIndex == 1 ? [_lasso[0]] : [] };
        CanvasInvalidated?.Invoke();
    }

    // ---------------- Line / Curve ----------------

    private void LineDown(double x, double y, bool right)
    {
        var p = new SKPoint((float)x, (float)y);
        if (_line != null)
        {
            for (var i = 0; i < _line.Count; i++)
                if (SKPoint.Distance(p, _line[i]) * ViewScale <= 8) { _dragHandle = i; return; }
            CommitLine(); // clicked away from the handles: finish this line, start a new one
        }
        if (LayerLocked()) return;
        _lineSecondary = right;
        _line = LineTypeIndex == 1 ? [p, p, p, p] : [p, p];
        _dragHandle = _line.Count - 1;
        _lineCreating = true;
        UpdateLineOverlay();
    }

    private void LineDrag(double x, double y)
    {
        if (_line == null || _dragHandle < 0) return;
        var p = new SKPoint((float)x, (float)y);
        _line[_dragHandle] = p;
        if (_lineCreating && _line.Count == 4)
        {
            // While first dragging a curve, keep the two inner handles at 1/3 and 2/3 of the line.
            var a = _line[0];
            _line[1] = new SKPoint(a.X + (p.X - a.X) / 3, a.Y + (p.Y - a.Y) / 3);
            _line[2] = new SKPoint(a.X + (p.X - a.X) * 2 / 3, a.Y + (p.Y - a.Y) * 2 / 3);
        }
        UpdateLineOverlay();
    }

    private void LineUp()
    {
        if (_line != null && _lineCreating && SKPoint.Distance(_line[0], _line[^1]) < 0.5)
        {
            _line = null; // a click without a drag draws nothing
            UpdateLineOverlay();
        }
        _dragHandle = -1;
        _lineCreating = false;
        if (_line != null) StatusMessage = "Drag the handles to adjust; press Enter (or click elsewhere) to finish, Esc to cancel";
    }

    private void UpdateLineOverlay()
    {
        if (_line == null) { Overlay = null; CanvasInvalidated?.Invoke(); return; }
        var path = new SKPath();
        path.MoveTo(_line[0]);
        if (_line.Count == 4) path.CubicTo(_line[1], _line[2], _line[3]);
        else path.LineTo(_line[1]);
        Overlay = new ToolOverlay
        {
            Stroke = path,
            StrokeColor = ToSk(_lineSecondary ? SecondaryColor : PrimaryColor).WithAlpha((byte)Math.Round(255 * ToolOpacity / 100.0)),
            StrokeWidth = (float)LineSize,
            StrokeAntialias = !HardEdge,
            Handles = _line.ToArray(),
        };
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Writes the pending line / curve into the layer as one undo step.</summary>
    private void CommitLine()
    {
        if (_line == null) return;
        var pts = PaintEngine.CurvePoints(_line);
        _line = null;
        _dragHandle = -1;
        Overlay = null;
        var color = _lineSecondary ? SecondaryColor : PrimaryColor;
        var session = new TileEditSession(Document.Layer);
        var stroke = new Stroke(Document.Layer,
            new StrokeSettings((int)LineSize, false, ToolOpacity / 100.0, HardEdge, BorderLock, ToSk(color), false, Clip),
            session, pts[0].X, pts[0].Y);
        foreach (var p in pts.Skip(1)) stroke.LineTo(p.X, p.Y);
        PushEdit(session, LineTypeIndex == 1 ? "Curve" : "Line");
        if (LineStyleIndex == 1) StatusMessage += ". Multi-color dashes arrive in Phase 2, drawn solid for now";
    }

    // ---------------- Enter / Escape ----------------

    /// <summary>Enter: finish the pending line or close the polygon lasso.</summary>
    public void CommitPending()
    {
        if (_line != null) CommitLine();
        else if (_lasso != null) FinishLasso();
    }

    /// <summary>Escape: drop the pending line or lasso without changing anything.</summary>
    public void CancelPending()
    {
        if (_line == null && _lasso == null) return;
        _line = null;
        _lasso = null;
        _dragHandle = -1;
        Overlay = null;
        StatusMessage = "Cancelled";
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Called when the tool changes: Paint.NET finishes a pending line rather than losing it.</summary>
    private void OnToolSwitchedAway()
    {
        CommitLine();
        if (_lasso != null) { _lasso = null; Overlay = null; CanvasInvalidated?.Invoke(); }
    }
}
