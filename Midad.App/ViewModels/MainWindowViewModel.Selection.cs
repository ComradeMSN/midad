using System.Diagnostics;
using Avalonia.Input;
using Avalonia.Media;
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
        DeselectLabel();
        DeselectFlag();
        CommitLive();
        if (_selection != null) SetSelection(null, name: "Deselect");
    }

    [RelayCommand]
    private void SelectAll() { CommitLive(); SetSelection(SelectionMask.All(DocWidth, DocHeight), "Selected everything", "Select All"); }

    /// <summary>Delete key: erase what is inside the selection (undoable).</summary>
    [RelayCommand]
    private void EraseSelection()
    {
        CommitLive();
        if (_selection == null) { StatusMessage = "Nothing selected"; return; }
        if (IsBusy) return;
        if (LayerLocked()) return;
        var session = new TileEditSession(Document.Layer);
        PaintEngine.FillMask(Document.Layer, _selection, SKColors.Transparent, 1, erase: true, session);
        PushEdit(session, "Erase Selection");
    }

    private bool LayerLocked()
    {
        var node = SelectedLayer;
        if (node is { Pixels: null })
        {
            // per the user: with an era / folder selected, paint goes to its shown map layer
            if (FolderPaintTarget(node) is not { } target)
            {
                StatusMessage = $"\"{node.Name}\" has no shown map layer to paint on";
                return true;
            }
            Document.Layer = target.Pixels!;
            node = target;
        }
        if (node is { Labels: not null } lab)
        {
            StatusMessage = $"\"{lab.Name}\" holds labels: edit them with the Text tool (T)";
            return true;
        }
        if (node is { PlacedFlags: not null } flag)
        {
            StatusMessage = $"\"{flag.Name}\" holds placed flags: move or resize them with the Flag tool (G)";
            return true;
        }
        if (node?.IsLocked != true) return false;
        StatusMessage = $"Layer \"{node.Name}\" is locked";
        return true;
    }

    /// <summary>
    /// The layer painting goes to when an era or folder is selected (per the user): its top shown
    /// map layer, looking inside shown sub-folders; null when there is none.
    /// </summary>
    public static LayerNode? FolderPaintTarget(LayerNode folder)
    {
        foreach (var c in folder.Children)
        {
            if (!c.IsVisible) continue;
            if (c.IsContainer) { if (FolderPaintTarget(c) is { } inner) return inner; continue; }
            if (c.Pixels != null && c.Role == LayerRole.EraMap && c.PlacedFlags == null && c.Labels == null) return c;
        }
        return null;
    }

    private static bool IsMapTool(ToolKind k) => k is ToolKind.Brush or ToolKind.Eraser or ToolKind.Bucket or ToolKind.Wand
        or ToolKind.Lasso or ToolKind.Picker or ToolKind.Line or ToolKind.Move;

    /// <summary>
    /// Smart layer selection (per the user): a map tool used (or chosen) while an era, a folder, a Flags or a Labels
    /// layer is selected selects the map layer it should work on: the folder's shown map layer, or the one of the
    /// selected layer's era (the active era when nothing is selected).
    /// </summary>
    private void SmartSelectLayer()
    {
        if (!IsMapTool(SelectedTool.Kind)) return;
        var node = SelectedLayer;
        if (node is { Pixels: not null, PlacedFlags: null, Labels: null }) return; // already a paintable layer
        LayerNode? target = node switch
        {
            null => ActiveEra is { } a ? FolderPaintTarget(a) : null,
            { Pixels: null } folder => FolderPaintTarget(folder),
            _ => (node.Parent is { } p ? FolderPaintTarget(p) : null) ?? (EraOf(node) is { } e ? FolderPaintTarget(e) : null),
        };
        if (target != null && target != node) SelectedLayer = target;
    }

    /// <summary>The layer tools work on: the selected layer, or an era's / folder's shown map layer.</summary>
    public LayerNode? PaintNode => SelectedLayer is { Pixels: null } f ? FolderPaintTarget(f) : SelectedLayer;

    private TileDiffCommand? PushEdit(TileEditSession session, string name)
    {
        var cmd = session.Commit(name);
        if (cmd != null) Document.History.Push(cmd);
        AfterEdit(cmd == null ? "Nothing changed" : $"{name} ({cmd.TileCount} tile{(cmd.TileCount == 1 ? "" : "s")})");
        return cmd;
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
        if (LineStyleIndex == 1) DrawDashes(pts, session, ToSk(color));
        else
        {
            var stroke = new Stroke(Document.Layer,
                new StrokeSettings(Math.Max(1, (int)LineSize), false, ToolOpacity / 100.0, HardEdge, BorderLock, ToSk(color), false, Clip),
                session, pts[0].X, pts[0].Y);
            foreach (var p in pts.Skip(1)) stroke.LineTo(p.X, p.Y);
        }
        if (LineStyleIndex == 2)
        {
            // Pin (per the user): starts with a filled dot, always PinRatio times the line width.
            var end = pts[0];
            _ = new Stroke(Document.Layer,
                new StrokeSettings(PinDotSize, false, ToolOpacity / 100.0, HardEdge, BorderLock, ToSk(color), false, Clip),
                session, end.X, end.Y);
        }
        _lineCmd = PushEdit(session, LineStyleIndex == 2 ? "Pin Line" : LineStyleIndex == 1 ? "Dashed Line" : "Line");
        UpdateLineOverlay(preview: false);
    }

    /// <summary>
    /// Multi-colour dashed line (spec 6.3): dashes of Dash px take the line colour, then colour 2 and 3
    /// in turn, with Gap px between them (0 = the colours touch, like a disputed border).
    /// </summary>
    private void DrawDashes(List<SKPoint> pts, TileEditSession session, SKColor c1)
    {
        var colors = new List<SKColor> { c1 };
        if (DashColorsIndex >= 1) colors.Add(ToSk(DashColor2));
        if (DashColorsIndex >= 2) colors.Add(ToSk(DashColor3));
        var w = Math.Max(1, (int)LineSize);
        float dash = Math.Max(1, DashLength), gap = Math.Max(0, DashGap);
        // round brush ends reach w/2 past a dash: trim them so a gap really shows as wide as asked
        var trim = gap > 0 ? w / 2f : 0;
        var cum = new List<float> { 0 };
        for (var i = 1; i < pts.Count; i++) cum.Add(cum[^1] + SKPoint.Distance(pts[i - 1], pts[i]));
        var total = cum[^1];
        SKPoint At(float s)
        {
            var i = cum.BinarySearch(s);
            if (i >= 0) return pts[i];
            i = ~i;
            if (i <= 0) return pts[0];
            if (i >= pts.Count) return pts[^1];
            var f = (s - cum[i - 1]) / Math.Max(1e-6f, cum[i] - cum[i - 1]);
            return new SKPoint(pts[i - 1].X + (pts[i].X - pts[i - 1].X) * f, pts[i - 1].Y + (pts[i].Y - pts[i - 1].Y) * f);
        }
        var k = 0;
        for (var s = 0f; s < total; s += dash + gap, k++)
        {
            float a = s + trim, b = Math.Min(total, s + dash) - trim;
            if (b < a) a = b = (s + Math.Min(total, s + dash)) / 2;
            var settings = new StrokeSettings(w, false, ToolOpacity / 100.0, HardEdge, BorderLock, colors[k % colors.Count], false, Clip);
            var p0 = At(a);
            var st = new Stroke(Document.Layer, settings, session, p0.X, p0.Y);
            for (var i = 0; i < pts.Count; i++)
                if (cum[i] > a && cum[i] < b) st.LineTo(pts[i].X, pts[i].Y);
            var p1 = At(b);
            st.LineTo(p1.X, p1.Y);
        }
    }

    partial void OnDashLengthChanged(int value) => RefreshPendingLine(resample: false);
    partial void OnDashGapChanged(int value) => RefreshPendingLine(resample: false);
    partial void OnDashColorsIndexChanged(int value) => RefreshPendingLine(resample: false);
    partial void OnDashColor2Changed(Color value) { OnPropertyChanged(nameof(DashColor2Brush)); RefreshPendingLine(resample: false); }
    partial void OnDashColor3Changed(Color value) { OnPropertyChanged(nameof(DashColor3Brush)); RefreshPendingLine(resample: false); }
    public IBrush DashColor2Brush => new SolidColorBrush(DashColor2);
    public IBrush DashColor3Brush => new SolidColorBrush(DashColor3);
    public bool ShowDashOptions => ShowLineStyle && LineStyleIndex == 1;
    [RelayCommand] private void DashColor2FromPrimary() { DashColor2 = PrimaryColor; if (DashColorsIndex < 1) DashColorsIndex = 1; }
    [RelayCommand] private void DashColor3FromPrimary() { DashColor3 = PrimaryColor; DashColorsIndex = 2; }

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
    partial void OnLineSizeChanged(double value) { RefreshPendingLine(resample: false); Document.Settings.LineSize = value; }
    partial void OnLineStyleIndexChanged(int value) { OnPropertyChanged(nameof(ShowDashOptions)); RefreshPendingLine(resample: false); }

    /// <summary>Pin dot diameter = 25 / 9 of the line width (the user's example: 9 px line, 25 px dot).</summary>
    public const double PinRatio = 25.0 / 9.0;
    private int PinDotSize => Math.Max(3, (int)Math.Round(Math.Max(1, (int)LineSize) * PinRatio));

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
            if (LineStyleIndex == 2)
            {
                // Filled dot preview: rings one line-width apart.
                var w = Math.Max(1, (int)LineSize);
                for (var r = w / 2f; r < PinDotSize / 2f; r += w * 0.8f) path.AddCircle(pts[0].X, pts[0].Y, r);
            }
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
        if (IsNaming) { StopNaming(); return; }
        if (_pin != null) { CancelPinAlign(); return; }
        if (CancelFlagPick()) return;
        if (DeselectLabel()) return;
        if (_pickForGlow)
        {
            _pickForGlow = false;
            if (_toolBeforePicker != null) SelectedTool = _toolBeforePicker;
            StatusMessage = "Glow colour not added";
            return;
        }
        if (_pickForLock)
        {
            _pickForLock = false;
            if (_toolBeforePicker != null) SelectedTool = _toolBeforePicker;
            StatusMessage = "Border-Lock colour not added";
            return;
        }
        if (_live != null) { CancelLive(); return; }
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
        if (_pin != null) CancelPinAlign();
        FinishMove();
        CommitLive();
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
        FinishMove();
        CommitLive();
        if (_line != null) DropLineHandles();
        if (_lasso != null) { _lasso = null; Overlay = null; CanvasInvalidated?.Invoke(); }
    }
}
