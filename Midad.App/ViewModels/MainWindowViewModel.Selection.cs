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
    private List<SKPoint>? _line;          // handles of the line just drawn (ends + joints)
    private IUndoCommand? _lineCmd;        // its pixels in the history, so Ctrl+Z removes it
    private int _dragHandle = -1;
    private bool _lineCreating;
    private bool _lineSecondary;

    public ToolKind ActiveTool => SelectedTool.Kind;
    public SelectionOutlines? SelectionOutline { get; private set; }
    public SelectionMask? Selection => _selection;
    public ToolOverlay? Overlay { get; private set; }
    public double ViewScale { get; set; } = 1;
    public bool HasSelection => _selection != null;

    /// <summary>The selection that painting is clipped to (null = paint anywhere).</summary>
    private SelectionMask? Clip => _selection;

    // ---------------- Selection ----------------

    /// <summary>Changes the selection as one undo step (Ctrl+Z brings the previous one back).</summary>
    private void SetSelection(SelectionMask? mask, string? status = null, string name = "Selection")
    {
        var before = _selection;
        ApplySelection(mask);
        if (before != _selection) Document.History.Push(new SelectionCommand(name, before, _selection, ApplySelection));
        StatusMessage = status ?? (_selection == null ? "Selection cleared" : $"Selected {_selection.CountPixels():N0} pixels");
    }

    private void ApplySelection(SelectionMask? mask)
    {
        _selection = mask is { IsEmpty: false } ? mask : null;
        SelectionOutline = _selection == null ? null : OutlinesFor(_selection);
        OnPropertyChanged(nameof(HasSelection));
        CanvasInvalidated?.Invoke();
    }

    // Outlines are kept with their mask, so undo / redo of a big selection is instant.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SelectionMask, SelectionOutlines> OutlineCache = new();
    private static SelectionOutlines OutlinesFor(SelectionMask m) => OutlineCache.GetValue(m, k => new SelectionOutlines(k));

    /// <summary>Ctrl adds and Alt subtracts, otherwise the Mode box decides (Paint.NET behaviour).</summary>
    private SelectionMode ModeFor(KeyModifiers m) =>
        m.HasFlag(KeyModifiers.Control) ? SelectionMode.Add
        : m.HasFlag(KeyModifiers.Alt) ? SelectionMode.Subtract
        : (SelectionMode)SelModeIndex;

    [RelayCommand]
    private void Deselect()
    {
        if (_selection != null) SetSelection(null, name: "Deselect");
    }

    [RelayCommand]
    private void SelectAll() => SetSelection(SelectionMask.All(DocWidth, DocHeight), "Selected everything", "Select All");

    /// <summary>Delete key: erase what is inside the selection (undoable).</summary>
    [RelayCommand]
    private void EraseSelection()
    {
        if (_selection == null) { StatusMessage = "Nothing selected"; return; }
        if (IsBusy) return;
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

    private TileDiffCommand? PushEdit(TileEditSession session, string name)
    {
        var cmd = session.Commit(name);
        if (cmd != null) Document.History.Push(cmd);
        AfterEdit(cmd == null ? "Nothing changed" : $"{name} ({cmd.TileCount} tile{(cmd.TileCount == 1 ? "" : "s")})");
        return cmd;
    }

    // ---------------- Magic Wand ----------------

    // Wand and bucket run off the UI thread (a country-sized region on a 16K map takes a moment),
    // with the app marked busy so nothing paints the layer meanwhile.

    private async void WandClick(double x, double y, KeyModifiers mods)
    {
        var global = mods.HasFlag(KeyModifiers.Shift) || !Contiguous;
        var mode = ModeFor(mods);
        var current = _selection;
        var layer = Document.Layer;
        int px = (int)Math.Floor(x), py = (int)Math.Floor(y);
        double tol = Tolerance; var gap = (int)GapJump;
        IsBusy = true;
        StatusMessage = "Selecting...";
        try
        {
            var sw = Stopwatch.StartNew();
            var (combined, count) = await Task.Run(() =>
            {
                var found = FloodFill.Find(layer, px, py, tol, !global, gap, lockBorders: false);
                var c = SelectionMask.Combine(current, found, mode);
                if (!c.IsEmpty) OutlinesFor(c);
                return (c, found.CountPixels());
            });
            if (layer != Document.Layer) return; // another map was opened meanwhile
            SetSelection(combined, $"Magic Wand ({(global ? "global" : "contiguous")}, {mode}): {count:N0} pixels in {sw.ElapsedMilliseconds} ms", "Magic Wand");
        }
        catch (Exception ex) { StatusMessage = $"Magic Wand failed: {ex.Message}"; }
        finally { IsBusy = false; }
    }

    // ---------------- Paint Bucket ----------------

    private async void BucketClick(double x, double y, bool secondary, KeyModifiers mods)
    {
        if (LayerLocked()) return;
        var global = mods.HasFlag(KeyModifiers.Shift) || !Contiguous;
        var color = ToSk(secondary ? SecondaryColor : PrimaryColor);
        var layer = Document.Layer;
        var clip = _selection;
        int px = (int)Math.Floor(x), py = (int)Math.Floor(y);
        double tol = Tolerance, opacity = ToolOpacity / 100.0; var gap = (int)GapJump; var lockB = BorderLock;
        IsBusy = true;
        StatusMessage = "Filling...";
        try
        {
            var sw = Stopwatch.StartNew();
            var session = await Task.Run(() =>
            {
                var region = FloodFill.Find(layer, px, py, tol, !global, gap, lockB);
                if (clip != null) region = SelectionMask.Combine(clip, region, SelectionMode.Intersect);
                if (region.IsEmpty) return null;
                var sess = new TileEditSession(layer);
                PaintEngine.FillMask(layer, region, color, opacity, erase: false, sess);
                return sess;
            });
            if (session == null) { StatusMessage = "Nothing to fill there"; return; }
            PushEdit(session, global ? "Global Fill" : "Fill");
            StatusMessage += $" in {sw.ElapsedMilliseconds} ms" + (PatternIndex == 1 ? ". Stripes arrive in Phase 2, filled solid for now" : "");
        }
        catch (Exception ex) { StatusMessage = $"Fill failed: {ex.Message}"; }
        finally { IsBusy = false; }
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
        SetSelection(SelectionMask.Combine(_selection, shape, _lassoMode), name: "Lasso");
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
    // The line is written to the layer as soon as the mouse is released (one undo step), so Ctrl+Z
    // removes it at once. Its handles stay on screen: dragging one takes the line back off the
    // layer, shows the preview, and writes it again on release. Nothing needs Enter.

    private int JointCount => Math.Clamp((int)Math.Round(LineJoints), 0, 12);
    private bool Curvy => LineTypeIndex == 0;

    private void LineDown(double x, double y, bool right)
    {
        var p = new SKPoint((float)x, (float)y);
        if (_line != null)
        {
            for (var i = 0; i < _line.Count; i++)
                if (SKPoint.Distance(p, _line[i]) * ViewScale <= 8)
                {
                    TakeLineOff();
                    _dragHandle = i;
                    UpdateLineOverlay(preview: true);
                    return;
                }
            DropLineHandles(); // clicked away from the handles: keep that line, start a new one
        }
        if (LayerLocked()) return;
        _lineSecondary = right;
        _line = [p, p];
        _dragHandle = 1;
        _lineCreating = true;
        UpdateLineOverlay(preview: true);
    }

    private void LineDrag(double x, double y)
    {
        if (_line == null || _dragHandle < 0) return;
        var p = new SKPoint((float)x, (float)y);
        if (_lineCreating)
        {
            // While first dragging, the joints sit evenly along the straight line.
            _line = PaintEngine.Resample([_line[0], p], JointCount + 2);
        }
        else _line[_dragHandle] = p;
        UpdateLineOverlay(preview: true);
    }

    private void LineUp()
    {
        if (_line == null) return;
        var wasCreating = _lineCreating;
        _dragHandle = -1;
        _lineCreating = false;
        if (wasCreating && SKPoint.Distance(_line[0], _line[^1]) < 0.5)
        {
            _line = null; // a click without a drag draws nothing
            UpdateLineOverlay(preview: false);
            return;
        }
        PutLineOn();
        StatusMessage += ". Drag a handle to reshape it; Ctrl+Z removes it";
    }

    /// <summary>Writes the line into the layer as one undo step.</summary>
    private void PutLineOn()
    {
        if (_line == null) return;
        var pts = PaintEngine.CurvePoints(_line, Curvy);
        var color = _lineSecondary ? SecondaryColor : PrimaryColor;
        var session = new TileEditSession(Document.Layer);
        var stroke = new Stroke(Document.Layer,
            new StrokeSettings(Math.Max(1, (int)LineSize), false, ToolOpacity / 100.0, HardEdge, BorderLock, ToSk(color), false, Clip),
            session, pts[0].X, pts[0].Y);
        foreach (var p in pts.Skip(1)) stroke.LineTo(p.X, p.Y);
        _lineCmd = PushEdit(session, "Line");
        if (LineStyleIndex == 1) StatusMessage += ". Multi-color dashes arrive in Phase 2, drawn solid for now";
        UpdateLineOverlay(preview: false);
    }

    /// <summary>Takes the line just drawn back off the layer (only if it is still the last step).</summary>
    private void TakeLineOff()
    {
        if (_lineCmd != null && Document.History.Last == _lineCmd) Document.History.Undo();
        _lineCmd = null;
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Re-draws the pending line after its options change (joints, bends, size, opacity...).</summary>
    private void RefreshPendingLine(bool resample)
    {
        if (_line == null || _dragHandle >= 0 || SelectedTool.Kind != ToolKind.Line) return;
        TakeLineOff();
        if (resample) _line = PaintEngine.Resample(PaintEngine.CurvePoints(_line, Curvy), JointCount + 2);
        PutLineOn();
    }

    partial void OnLineJointsChanged(double value) => RefreshPendingLine(resample: true);
    partial void OnLineTypeIndexChanged(int value) => RefreshPendingLine(resample: false);
    partial void OnLineSizeChanged(double value) => RefreshPendingLine(resample: false);
    partial void OnLineStyleIndexChanged(int value) => RefreshPendingLine(resample: false);

    /// <summary>Forget the handles; the line stays on the layer.</summary>
    private void DropLineHandles()
    {
        _line = null;
        _lineCmd = null;
        _dragHandle = -1;
        Overlay = null;
        CanvasInvalidated?.Invoke();
    }

    private void UpdateLineOverlay(bool preview)
    {
        if (_line == null) { Overlay = null; CanvasInvalidated?.Invoke(); return; }
        SKPath? path = null;
        if (preview)
        {
            var pts = PaintEngine.CurvePoints(_line, Curvy);
            path = new SKPath();
            path.AddPoly(pts.ToArray(), close: false);
        }
        Overlay = new ToolOverlay
        {
            Stroke = path,
            StrokeColor = ToSk(_lineSecondary ? SecondaryColor : PrimaryColor).WithAlpha((byte)Math.Round(255 * ToolOpacity / 100.0)),
            StrokeWidth = Math.Max(1, (int)LineSize),
            StrokeAntialias = !HardEdge,
            Handles = _line.ToArray(),
        };
        CanvasInvalidated?.Invoke();
    }

    // ---------------- Enter / Escape / Ctrl+Z ----------------

    /// <summary>Enter: close the polygon lasso, or let go of the line handles.</summary>
    public void CommitPending()
    {
        if (_lasso != null) FinishLasso();
        else if (_line != null) DropLineHandles();
    }

    /// <summary>Escape: drop the lasso being drawn, or remove the line just drawn.</summary>
    public void CancelPending()
    {
        if (_lasso != null)
        {
            _lasso = null;
            Overlay = null;
            StatusMessage = "Lasso cancelled";
            CanvasInvalidated?.Invoke();
        }
        else if (_line != null)
        {
            TakeLineOff();
            DropLineHandles();
            AfterEdit("Line removed");
        }
    }

    /// <summary>Before undo / redo: the line handles go away (the line itself is a normal undo step).</summary>
    private void DropPending()
    {
        if (_line != null) DropLineHandles();
    }

    /// <summary>Ctrl+Z while a polygon lasso is being drawn removes just that lasso.</summary>
    private bool CancelLassoInProgress()
    {
        if (_lasso == null) return false;
        CancelPending();
        return true;
    }

    /// <summary>Called when the tool changes.</summary>
    private void OnToolSwitchedAway()
    {
        if (_line != null) DropLineHandles();
        if (_lasso != null) { _lasso = null; Overlay = null; CanvasInvalidated?.Invoke(); }
    }
}
