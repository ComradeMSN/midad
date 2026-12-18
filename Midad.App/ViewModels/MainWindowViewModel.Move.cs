using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>
/// Move tool (M), like Paint.NET: "Move Selected Pixels" drags the selected pixels (the whole layer
/// when nothing is selected); pressing M again switches to "Move Selection", which moves only the
/// outline. Every drag is one undo step; dragging the same pixels again updates that step.
/// Copy / Cut / Paste: Ctrl+C, Ctrl+X, Ctrl+V (into the current layer, ready to move),
/// Ctrl+Shift+V (into a new layer); an image copied from another program becomes a 50% Reference layer.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>0 = move selected pixels, 1 = move the selection outline only.</summary>
    [ObservableProperty] private int _moveModeIndex;

    private sealed class MoveState
    {
        public required TileBuffer Layer { get; init; }
        public required TileBuffer Float { get; init; }
        public required TileEditSession Session { get; init; }
        public SelectionMask? LiftMask { get; init; }   // pixels cleared from the layer (null = paste, nothing cleared)
        public SelectionMask? FloatMask { get; init; }   // the outline at offset 0
        public SelectionMask? SelBefore { get; init; }
        public string Name { get; init; } = "Move Selected Pixels";
        public SKRect Rect { get; init; }               // the floating pixels' box before any change
        public bool ClearAll { get; init; }             // whole layer lifted (no selection)
        // Current placement: centre, scale and angle (Paint.NET-style handles).
        public SKPoint Centre;
        public float Sx = 1, Sy = 1, Angle;
        public int DX => (int)Math.Round(Centre.X - Rect.MidX);
        public int DY => (int)Math.Round(Centre.Y - Rect.MidY);
        public bool Plain => Sx == 1 && Sy == 1 && Angle == 0;
        public SKMatrix Matrix =>
            SKMatrix.CreateTranslation(-Rect.MidX, -Rect.MidY)
                .PostConcat(SKMatrix.CreateScale(Sx, Sy))
                .PostConcat(SKMatrix.CreateRotationDegrees(Angle))
                .PostConcat(SKMatrix.CreateTranslation(Centre.X, Centre.Y));
        public IUndoCommand? Cmd;
        public SKImage? Preview;                        // small picture of the floating pixels for live scale / rotate
    }

    private enum DragKind { None, Move, Scale, Rotate }

    private MoveState? _move;
    private DragKind _moveDrag;
    public bool HideTint => _move != null;
    private bool _outlineDragging;
    private double _moveStartX, _moveStartY;
    private SKPoint _startCentre, _anchor;
    private float _startSx, _startSy, _startAngle;
    private int _handle = -1;
    private SelectionMask? _outlineStart;
    private DateTime _lastOutlineUpdate;

    /// <summary>Keys held while dragging (Shift keeps the ratio / snaps the angle).</summary>
    public KeyModifiers Modifiers { get; set; }

    // Handle order: 0 top-left, 1 top, 2 top-right, 3 right, 4 bottom-right, 5 bottom, 6 bottom-left, 7 left.
    private static readonly (int hx, int hy)[] HandleDirs = [(-1, -1), (0, -1), (1, -1), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0)];

    private SKPoint[] HandlePoints(MoveState m)
    {
        var r = m.Rect; var mx = m.Matrix;
        return HandleDirs.Select(d => mx.MapPoint(r.MidX + d.hx * r.Width / 2, r.MidY + d.hy * r.Height / 2)).ToArray();
    }

    /// <summary>What a press at (x, y) would do: a handle index, inside (move) or outside (rotate).</summary>
    private (DragKind Kind, int Handle) HitMove(MoveState m, double x, double y)
    {
        var tol = 7 / Math.Max(ViewScale, 0.0001);
        var pts = HandlePoints(m);
        for (var i = 0; i < pts.Length; i++)
            if (Math.Abs(pts[i].X - x) <= tol && Math.Abs(pts[i].Y - y) <= tol) return (DragKind.Scale, i);
        if (m.Matrix.TryInvert(out var inv))
        {
            var q = inv.MapPoint((float)x, (float)y);
            var r = m.Rect;
            var pad = (float)(4 / Math.Max(ViewScale, 0.0001)) / Math.Max(Math.Min(Math.Abs(m.Sx), Math.Abs(m.Sy)), 0.01f);
            if (q.X >= r.Left - pad && q.X <= r.Right + pad && q.Y >= r.Top - pad && q.Y <= r.Bottom + pad) return (DragKind.Move, -1);
        }
        return (DragKind.Rotate, -1);
    }

    /// <summary>Cursor for the Move tool over the map: move inside, resize on handles, rotate outside.</summary>
    public string? HoverCursor(double x, double y)
    {
        if (_pin != null) return "pin";
        if (SelectedTool.Kind == ToolKind.Flag) return FlagHoverCursor(x, y);
        if (SelectedTool.Kind == ToolKind.Text) return LabelHoverCursor(x, y);
        if (SelectedTool.Kind != ToolKind.Move || MoveModeIndex != 0 || _move == null) return null;
        var (kind, h) = HitMove(_move, x, y);
        if (kind == DragKind.Move) return "move";
        if (kind == DragKind.Rotate) return "rotate";
        // the handle's direction on screen, after rotation
        var a = (Math.Atan2(HandleDirs[h].hy, HandleDirs[h].hx) * 180 / Math.PI + _move.Angle + 360) % 180;
        return a < 22.5 || a >= 157.5 ? "we" : a < 67.5 ? "nwse" : a < 112.5 ? "ns" : "nesw";
    }

    /// <summary>Resize handles keep the centre fixed (Alt while dragging does the same).</summary>
    [ObservableProperty] private bool _resizeFromCentre;

    /// <summary>Ctrl+Alt+F: the picked-up image as big as fits the map, keeping its shape.</summary>
    [RelayCommand] private void FitToMap() => PlaceOnMap(stretch: false);

    /// <summary>Ctrl+Alt+S: the picked-up image stretched to cover the whole map exactly.</summary>
    [RelayCommand] private void StretchToMap() => PlaceOnMap(stretch: true);

    private void PlaceOnMap(bool stretch)
    {
        if (LayerLocked()) return;
        if (SelectedTool.Kind != ToolKind.Move) { MoveModeIndex = 0; SelectedTool = Tools.First(t => t.Kind == ToolKind.Move); }
        MoveModeIndex = 0;
        if (!LiftForMove()) return;
        var m = _move!;
        BeginStep(m);
        float W = DocWidth, H = DocHeight;
        if (stretch) { m.Sx = W / m.Rect.Width; m.Sy = H / m.Rect.Height; }
        else { var k = Math.Min(W / m.Rect.Width, H / m.Rect.Height); m.Sx = m.Sy = k; }
        m.Angle = 0;
        m.Centre = new SKPoint(W / 2, H / 2);
        if (m.Plain) ApplyPlain(m, outline: true); else ApplyTransformed(m);
        var step = _stepSession!;
        _stepSession = null;
        m.Session.Also = null;
        UpdateMoveOverlay();
        PushMoveStep(m, step, _stepSelBefore, _stepParams, stretch ? "Stretch to Map" : "Fit to Map");
    }

    /// <summary>Ctrl+M: Move tool, moving only the selection outline (M = the pixels).</summary>
    public void MoveOutlineTool()
    {
        DropPending();
        SelectedTool = Tools.First(t => t.Kind == ToolKind.Move);
        MoveModeIndex = 1;
        OnMoveModeIndexChanged(1);
    }

    partial void OnMoveModeIndexChanged(int value)
    {
        StatusMessage = value == 0 ? "Move Selected Pixels: drag to move, drag the handles to resize (Shift keeps the shape), drag outside to rotate. M again: outline only"
                                   : "Move Selection: drag to move only the outline (M again: move the pixels)";
        UpdateMoveOverlay();
    }

    /// <summary>Lifts the selected pixels (the whole layer when nothing is selected) so they float.</summary>
    private bool LiftForMove()
    {
        if (_move != null && _move.Layer == Document.Layer) return true;
        FinishMove();
        CommitLive();
        var layer = Document.Layer;
        var mask = _selection;
        var lifted = MoveOps.Lift(layer, mask);
        var bounds = MoveOps.Bounds(lifted);
        if (bounds.IsEmpty) { StatusMessage = "There are no pixels there to move"; return false; }
        var session = new TileEditSession(layer);
        _move = new MoveState
        {
            Layer = layer, Float = lifted, Session = session, LiftMask = mask, FloatMask = mask, SelBefore = _selection,
            Rect = new SKRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom), ClearAll = mask == null,
            Centre = new SKPoint(bounds.MidX, bounds.MidY),
        };
        _move.Centre = new SKPoint(_move.Rect.MidX, _move.Rect.MidY);
        ClearLifted(_move);
        MoveOps.Stamp(layer, lifted, 0, 0, session);
        return true;
    }

    private void MoveDown(double x, double y)
    {
        if (MoveModeIndex == 1)
        {
            if (_selection == null) { StatusMessage = "Nothing is selected to move"; return; }
            _outlineDragging = true;
            _outlineStart = _selection;
            _moveStartX = x; _moveStartY = y;
            return;
        }
        if (LayerLocked()) return;
        var fresh = _move == null || _move.Layer != Document.Layer;
        if (!LiftForMove()) return;
        var m = _move!;
        (_moveDrag, _handle) = fresh ? (DragKind.Move, -1) : HitMove(m, x, y);
        _moveStartX = x; _moveStartY = y;
        _startCentre = m.Centre; _startSx = m.Sx; _startSy = m.Sy; _startAngle = m.Angle;
        if (_moveDrag == DragKind.Scale)
        {
            var opposite = (_handle + 4) % 8;
            _anchor = HandlePoints(m)[opposite];
        }
        BeginStep(m);
        if (_moveDrag != DragKind.Move || !m.Plain) BeginPreview(m);
        UpdateMoveOverlay();
        if (fresh) StatusMessage = "Drag to move, drag the handles to resize (Shift keeps the shape), drag outside the box to rotate. Enter when done";
    }

    private void MoveDrag(double x, double y)
    {
        if (_outlineDragging && _outlineStart != null)
        {
            if ((DateTime.UtcNow - _lastOutlineUpdate).TotalMilliseconds < 60) return;
            _lastOutlineUpdate = DateTime.UtcNow;
            int odx = (int)Math.Round(x - _moveStartX), ody = (int)Math.Round(y - _moveStartY);
            ApplySelection(_outlineStart.Translate(odx, ody));
            return;
        }
        if (_moveDrag == DragKind.None || _move is not { } m) return;
        var shift = Modifiers.HasFlag(KeyModifiers.Shift);
        switch (_moveDrag)
        {
            case DragKind.Move:
                m.Centre = new SKPoint(_startCentre.X + (float)Math.Round(x - _moveStartX), _startCentre.Y + (float)Math.Round(y - _moveStartY));
                if (m.Plain && m.Preview == null) { ApplyPlain(m, outline: (DateTime.UtcNow - _lastOutlineUpdate).TotalMilliseconds > 80); return; }
                break;
            case DragKind.Scale:
            {
                var (hx, hy) = HandleDirs[_handle];
                var rad = m.Angle * MathF.PI / 180;
                float cos = MathF.Cos(rad), sin = MathF.Sin(rad);
                if (ResizeFromCentre || Modifiers.HasFlag(KeyModifiers.Alt))
                {
                    // the centre stays put, both sides move (button on the bar, or hold Alt)
                    float ux = (float)x - _startCentre.X, uy = (float)y - _startCentre.Y;
                    float cx0 = ux * cos + uy * sin, cy0 = -ux * sin + uy * cos;
                    var w0c = m.Rect.Width * _startSx; var h0c = m.Rect.Height * _startSy;
                    var wc = hx != 0 ? Math.Max(1, 2 * cx0 * hx) : w0c;
                    var hc = hy != 0 ? Math.Max(1, 2 * cy0 * hy) : h0c;
                    if (shift)
                    {
                        var kc = hx != 0 && hy != 0 ? Math.Max(wc / w0c, hc / h0c) : hx != 0 ? wc / w0c : hc / h0c;
                        wc = w0c * kc; hc = h0c * kc;
                    }
                    m.Sx = wc / m.Rect.Width; m.Sy = hc / m.Rect.Height;
                    m.Centre = _startCentre;
                    break;
                }
                // the pointer relative to the fixed opposite handle, in the box's own (unturned) axes
                float vx = (float)x - _anchor.X, vy = (float)y - _anchor.Y;
                float lx = vx * cos + vy * sin, ly = -vx * sin + vy * cos;
                var w0 = m.Rect.Width * _startSx; var h0 = m.Rect.Height * _startSy;
                var w = hx != 0 ? Math.Max(1, lx * hx) : w0;
                var h = hy != 0 ? Math.Max(1, ly * hy) : h0;
                if (shift)
                {
                    // Shift keeps the shape (per the user)
                    var k = hx != 0 && hy != 0 ? Math.Max(w / w0, h / h0) : hx != 0 ? w / w0 : h / h0;
                    w = w0 * k; h = h0 * k;
                }
                m.Sx = w / m.Rect.Width; m.Sy = h / m.Rect.Height;
                // the centre sits half the new size away from the anchor, towards the dragged handle
                float cx = hx * w / 2, cy = hy * h / 2;
                m.Centre = new SKPoint(_anchor.X + cx * cos - cy * sin, _anchor.Y + cx * sin + cy * cos);
                break;
            }
            case DragKind.Rotate:
            {
                var a0 = Math.Atan2(_moveStartY - _startCentre.Y, _moveStartX - _startCentre.X);
                var a1 = Math.Atan2(y - _startCentre.Y, x - _startCentre.X);
                var a = _startAngle + (float)((a1 - a0) * 180 / Math.PI);
                if (shift) a = MathF.Round(a / 15) * 15; // Shift snaps to 15 degrees
                m.Angle = ((a % 360) + 360) % 360;
                break;
            }
        }
        UpdateMoveOverlay();
        CanvasInvalidated?.Invoke();
        StatusMessage = $"{m.Rect.Width * m.Sx:0} x {m.Rect.Height * m.Sy:0} px, {m.Angle:0.#}°, moved {m.DX}, {m.DY}";
    }

    private void MoveUp(double x, double y)
    {
        if (_outlineDragging)
        {
            int dx = (int)Math.Round(x - _moveStartX), dy = (int)Math.Round(y - _moveStartY);
            _outlineDragging = false;
            var start = _outlineStart!;
            _outlineStart = null;
            ApplySelection(start);
            if (dx != 0 || dy != 0) SetSelection(start.Translate(dx, dy), $"Moved the selection by {dx}, {dy}", "Move Selection");
            return;
        }
        if (_moveDrag == DragKind.None || _move is not { } m) return;
        _moveDrag = DragKind.None;
        var changed = m.Centre != _startCentre || m.Sx != _startSx || m.Sy != _startSy || m.Angle != _startAngle;
        if (m.Plain) ApplyPlain(m, outline: true);
        else if (changed || m.Preview != null) ApplyTransformed(m);
        EndPreview(m);
        UpdateMoveOverlay();
        var step = _stepSession;
        _stepSession = null;
        m.Session.Also = null;
        if (!changed || step == null) { CanvasInvalidated?.Invoke(); return; } // a click only shows the handles
        PushMoveStep(m, step, _stepSelBefore, _stepParams, m.Name);
    }

    // ---------------- One undo step per drag (per the user: undo keeps the image picked up) ----------------

    private TileEditSession? _stepSession;
    private SelectionMask? _stepSelBefore;
    private (SKPoint C, float Sx, float Sy, float A) _stepParams;

    /// <summary>Starts recording one drag: every tile the move touches is saved as it is now.</summary>
    private void BeginStep(MoveState m)
    {
        _stepSession = new TileEditSession(m.Layer);
        foreach (var (tx, ty) in m.Session.Touched) _stepSession.Touch(tx, ty);
        m.Session.Also = _stepSession;
        _stepSelBefore = _selection;
        _stepParams = (m.Centre, m.Sx, m.Sy, m.Angle);
    }

    private void PushMoveStep(MoveState m, TileEditSession step, SelectionMask? selBefore, (SKPoint C, float Sx, float Sy, float A) before, string name)
    {
        var pixels = step.Commit(name);
        var after = (m.Centre, m.Sx, m.Sy, m.Angle);
        var selAfter = _selection;
        if (pixels == null && selAfter == selBefore && after == before) return;
        Document.History.Push(new MoveStepCommand(name, pixels,
            () => RestoreMoveStep(m, before, selBefore),
            () => RestoreMoveStep(m, after, selAfter)));
        AfterEdit($"{name}: {m.Rect.Width * m.Sx:0} x {m.Rect.Height * m.Sy:0} px, {m.Angle:0.#}°, moved {m.DX}, {m.DY}. Enter when done");
    }

    /// <summary>After an undo / redo of a move step: the same image stays picked up at that step's place.</summary>
    private void RestoreMoveStep(MoveState m, (SKPoint C, float Sx, float Sy, float A) p, SelectionMask? sel)
    {
        if (_move != null && _move != m) FinishMove();
        _move = m;
        (m.Centre, m.Sx, m.Sy, m.Angle) = p;
        ApplySelection(sel);
        UpdateMoveOverlay();
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Undo / redo of a move step: other pending things end, the floating image stays.</summary>
    private void KeepMoveDrop()
    {
        CommitLive();
        if (_line != null) DropLineHandles();
    }

    /// <summary>The layer as it was before the move, with the lifted pixels taken out.</summary>
    private void ClearLifted(MoveState m)
    {
        foreach (var (tx, ty) in m.Session.Touched.ToList()) m.Layer.RestoreTile(tx, ty, m.Session.Before(tx, ty));
        if (m.LiftMask != null) PaintEngine.FillMask(m.Layer, m.LiftMask, SKColors.Transparent, 1, erase: true, m.Session);
        else if (m.ClearAll)
            foreach (var (tx, ty) in m.Layer.Keys()) { m.Session.Touch(tx, ty); m.Layer.RestoreTile(tx, ty, null); }
    }

    /// <summary>Only moved (no scale or turn): the pixels are copied tile by tile, fast enough to follow the mouse.</summary>
    private void ApplyPlain(MoveState m, bool outline)
    {
        ClearLifted(m);
        MoveOps.Stamp(m.Layer, m.Float, m.DX, m.DY, m.Session);
        if (outline && m.FloatMask != null)
        {
            _lastOutlineUpdate = DateTime.UtcNow;
            ApplySelection(m.FloatMask.Translate(m.DX, m.DY));
        }
        UpdateMoveOverlay();
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Resized or turned: drawn into the layer once, when the mouse is released.</summary>
    private void ApplyTransformed(MoveState m)
    {
        ClearLifted(m);
        var moved = MoveOps.Transform(m.Float, m.Matrix, SamplingIndex == 0 ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear));
        MoveOps.Stamp(m.Layer, moved, 0, 0, m.Session);
        if (m.FloatMask != null) ApplySelection(SelectionMask.FromAlpha(moved));
        CanvasInvalidated?.Invoke();
    }

    private void BeginPreview(MoveState m)
    {
        m.Preview ??= MoveOps.PreviewImage(m.Float, m.Rect, 2048);
        ClearLifted(m); // the real pixels come back on release
        if (m.FloatMask != null) ApplySelection(null);
        CanvasInvalidated?.Invoke();
    }

    private void EndPreview(MoveState m)
    {
        m.Preview?.Dispose();
        m.Preview = null;
    }

    private void UpdateMoveOverlay()
    {
        if (_move is not { } m || SelectedTool.Kind != ToolKind.Move || MoveModeIndex != 0)
        {
            if (Overlay?.Frame != null) { Overlay = null; CanvasInvalidated?.Invoke(); }
            return;
        }
        var r = m.Rect; var mx = m.Matrix;
        SKPoint[] corners = [mx.MapPoint(r.Left, r.Top), mx.MapPoint(r.Right, r.Top), mx.MapPoint(r.Right, r.Bottom), mx.MapPoint(r.Left, r.Bottom)];
        var opacity = SelectedLayer is { } n ? n.Opacity / 100.0 : 1;
        Overlay = new ToolOverlay
        {
            Frame = corners,
            FrameHandles = HandlePoints(m),
            Preview = m.Preview,
            PreviewMatrix = m.Preview == null ? SKMatrix.Identity
                : SKMatrix.CreateScale(r.Width / m.Preview.Width, r.Height / m.Preview.Height).PostConcat(SKMatrix.CreateTranslation(r.Left, r.Top)).PostConcat(mx),
            PreviewOpacity = (float)opacity,
        };
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Ends the floating move (pixels stay where they are).</summary>
    private void FinishMove()
    {
        if (_move != null) EndPreview(_move);
        _move = null;
        _moveDrag = DragKind.None;
        _outlineDragging = false;
        if (Overlay?.Frame != null) { Overlay = null; CanvasInvalidated?.Invoke(); }
    }

    // ---------------- Copy / Cut / Paste ----------------

    private TileBuffer? _copied;
    private SKRectI _copiedBounds;

    /// <summary>Copies the selected pixels of the current layer (the whole layer without a selection).
    /// Returns PNG bytes for the Windows clipboard, or null when there is nothing to copy.</summary>
    public byte[]? CopyPixels(bool cut)
    {
        if (Document.Layer is not { } layer || SelectedLayer is not { Pixels: not null }) { StatusMessage = "Pick a layer to copy from"; return null; }
        DropPending();
        var lifted = MoveOps.Lift(layer, _selection);
        var bounds = MoveOps.Bounds(lifted);
        if (bounds.IsEmpty) { StatusMessage = "Nothing to copy there"; return null; }
        _copied = lifted;
        _copiedBounds = bounds;
        if (cut)
        {
            if (LayerLocked()) return null;
            var s = new TileEditSession(layer);
            if (_selection != null) PaintEngine.FillMask(layer, _selection, SKColors.Transparent, 1, erase: true, s);
            else foreach (var k in layer.Keys()) { s.Touch(k.tx, k.ty); layer.RestoreTile(k.tx, k.ty, null); }
            PushEdit(s, "Cut");
        }
        StatusMessage = $"{(cut ? "Cut" : "Copied")} {bounds.Width} x {bounds.Height} px";
        return MoveOps.EncodePng(lifted, bounds);
    }

    public bool HasCopy => _copied != null;

    /// <summary>Is this clipboard image the one Midad copied (same size)? Then the exact pixels and position are used.</summary>
    public bool ClipboardIsOurs(int w, int h) => _copied != null && w == _copiedBounds.Width && h == _copiedBounds.Height;

    /// <summary>Ctrl+V: pastes Midad's own copy into the current layer (or a new one), floating, Move tool on.</summary>
    public void PasteOwn(bool newLayer)
    {
        if (_copied == null) return;
        PasteFloat(_copied, newLayer, "Paste");
    }

    /// <summary>An image from another program: a new 50% Reference layer in the active era, centred on the view.</summary>
    public void PasteImage(SKBitmap image, double centreX, double centreY)
    {
        int x = (int)Math.Round(centreX - image.Width / 2.0), y = (int)Math.Round(centreY - image.Height / 2.0);
        var buf = MoveOps.FromImage(image, DocWidth, DocHeight, x, y);
        var era = ActiveEra;
        if (era == null) { StatusMessage = "Make an era first to paste a reference into"; return; }
        var node = new LayerNode("Pasted reference", LayerRole.Reference, Avalonia.Media.Colors.Transparent, era) { Pixels = Document.NewBuffer() };
        DropPending();
        var before = SelectedLayer;
        IgnoreLayerChangesThisTick();
        era.Children.Insert(0, node);
        SelectedLayer = node;
        PasteFloat(buf, newLayer: false, "Paste Reference");
        // one step: undoing the paste takes the new layer away too (per the user)
        if (_move?.Cmd is { } pasted && Document.History.Last == pasted)
        {
            var layerCmd = new LayerCommand("", () => { era.Children.Remove(node); SelectedLayer = before; }, () => { era.Children.Insert(0, node); SelectedLayer = node; });
            _move.Cmd = new CompositeCommand("Paste Reference", [layerCmd, pasted]);
            Document.History.ReplaceLast(pasted, _move.Cmd);
        }
        StatusMessage = $"Pasted a {image.Width} x {image.Height} image as a 50% Reference layer: drag to place it";
    }

    private void PasteFloat(TileBuffer src, bool newLayer, string name)
    {
        DropPending();
        if (newLayer) NewLayerCommand.Execute(null);
        if (LayerLocked()) return;
        var layer = Document.Layer;
        var mask = SelectionMask.FromAlpha(src);
        var b = MoveOps.Bounds(src);
        if (b.IsEmpty) return;
        var session = new TileEditSession(layer);
        var m = new MoveState
        {
            Layer = layer, Float = src, Session = session, LiftMask = null, FloatMask = mask, SelBefore = _selection, Name = name,
            Rect = new SKRect(b.Left, b.Top, b.Right, b.Bottom), Centre = new SKPoint(b.MidX, b.MidY),
        };
        _move = m;
        ApplyPlain(m, outline: true);
        var pixels = session.Commit(name);
        var parts = new List<IUndoCommand>();
        if (pixels != null) parts.Add(pixels);
        parts.Add(new SelectionCommand(name, m.SelBefore, _selection, ApplySelection));
        m.Cmd = new CompositeCommand(name, parts);
        Document.History.Push(m.Cmd);
        MoveModeIndex = 0;
        SelectedTool = Tools.First(t => t.Kind == ToolKind.Move);
        _move = m;
        UpdateMoveOverlay();
        AfterEdit("Pasted: drag to place it, drag the handles to resize (Shift keeps the shape), outside to rotate. Enter when done");
    }
}

/// <summary>One drag of the Move tool: pixels plus where the floating image was / is.</summary>
public sealed class MoveStepCommand(string name, TileDiffCommand? pixels, Action undo, Action redo) : IUndoCommand
{
    public string Name { get; } = name;
    public void Undo() { pixels?.Undo(); undo(); }
    public void Redo() { pixels?.Redo(); redo(); }
}
