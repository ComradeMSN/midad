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
        public int DX, DY;
        public IUndoCommand? Cmd;
    }

    private MoveState? _move;
    private bool _moveDragging, _outlineDragging;
    private double _moveStartX, _moveStartY;
    private int _dragBaseDX, _dragBaseDY;
    private SelectionMask? _outlineStart;
    private DateTime _lastOutlineUpdate;

    /// <summary>Ctrl+M: Move tool, moving only the selection outline (M = the pixels).</summary>
    public void MoveOutlineTool()
    {
        DropPending();
        SelectedTool = Tools.First(t => t.Kind == ToolKind.Move);
        MoveModeIndex = 1;
        OnMoveModeIndexChanged(1);
    }

    /// <summary>M: Move tool, moving the selected pixels; M again switches to the outline.</summary>
    partial void OnMoveModeIndexChanged(int value) =>
        StatusMessage = value == 0 ? "Move Selected Pixels: drag to move them (M again: move the selection outline only)"
                                   : "Move Selection: drag to move only the outline (M again: move the pixels)";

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
        if (_move == null || _move.Layer != Document.Layer)
        {
            CommitLive();
            var layer = Document.Layer;
            var mask = _selection;
            var session = new TileEditSession(layer);
            var lifted = MoveOps.Lift(layer, mask);
            if (lifted.TileCount == 0) { StatusMessage = "There are no pixels there to move"; return; }
            if (mask != null) PaintEngine.FillMask(layer, mask, SKColors.Transparent, 1, erase: true, session);
            else foreach (var k in layer.Keys()) { session.Touch(k.tx, k.ty); layer.RestoreTile(k.tx, k.ty, null); }
            _move = new MoveState { Layer = layer, Float = lifted, Session = session, LiftMask = mask, FloatMask = mask, SelBefore = _selection };
        }
        _moveDragging = true;
        _moveStartX = x; _moveStartY = y;
        _dragBaseDX = _move.DX; _dragBaseDY = _move.DY;
    }

    private void MoveDrag(double x, double y)
    {
        int dx = (int)Math.Round(x - _moveStartX), dy = (int)Math.Round(y - _moveStartY);
        if (_outlineDragging && _outlineStart != null)
        {
            if ((DateTime.UtcNow - _lastOutlineUpdate).TotalMilliseconds < 60) return;
            _lastOutlineUpdate = DateTime.UtcNow;
            ApplySelection(_outlineStart.Translate(dx, dy));
            return;
        }
        if (!_moveDragging || _move == null) return;
        ApplyMove(_dragBaseDX + dx, _dragBaseDY + dy, outline: (DateTime.UtcNow - _lastOutlineUpdate).TotalMilliseconds > 80);
    }

    private void MoveUp(double x, double y)
    {
        int dx = (int)Math.Round(x - _moveStartX), dy = (int)Math.Round(y - _moveStartY);
        if (_outlineDragging)
        {
            _outlineDragging = false;
            var start = _outlineStart!;
            _outlineStart = null;
            ApplySelection(start);
            if (dx != 0 || dy != 0) SetSelection(start.Translate(dx, dy), $"Moved the selection by {dx}, {dy}", "Move Selection");
            return;
        }
        if (!_moveDragging || _move == null) return;
        _moveDragging = false;
        ApplyMove(_dragBaseDX + dx, _dragBaseDY + dy, outline: true);
        var m = _move;
        var pixels = m.Session.Commit(m.Name);
        var selAfter = _selection;
        var parts = new List<IUndoCommand>();
        if (pixels != null) parts.Add(pixels);
        if (selAfter != m.SelBefore) parts.Add(new SelectionCommand(m.Name, m.SelBefore, selAfter, ApplySelection));
        if (parts.Count == 0) return;
        var cmd = new CompositeCommand(m.Name, parts);
        if (m.Cmd != null && Document.History.Last == m.Cmd) Document.History.ReplaceLast(m.Cmd, cmd);
        else Document.History.Push(cmd);
        m.Cmd = cmd;
        AfterEdit($"{m.Name}: moved by {m.DX}, {m.DY}. Drag again to keep moving, Enter or another tool to finish");
    }

    /// <summary>Puts the layer back as it was after lifting, then draws the floating pixels at (dx, dy).</summary>
    private void ApplyMove(int dx, int dy, bool outline)
    {
        var m = _move!;
        m.DX = dx; m.DY = dy;
        foreach (var (tx, ty) in m.Session.Touched.ToList()) m.Layer.RestoreTile(tx, ty, m.Session.Before(tx, ty));
        if (m.LiftMask != null) PaintEngine.FillMask(m.Layer, m.LiftMask, SKColors.Transparent, 1, erase: true, m.Session);
        else if (m.Name != "Paste")
            foreach (var (tx, ty) in m.Session.Touched.ToList()) m.Layer.RestoreTile(tx, ty, null);
        MoveOps.Stamp(m.Layer, m.Float, dx, dy, m.Session);
        if (outline && m.FloatMask != null)
        {
            _lastOutlineUpdate = DateTime.UtcNow;
            ApplySelection(m.FloatMask.Translate(dx, dy));
        }
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Ends the floating move (pixels stay where they are).</summary>
    private void FinishMove()
    {
        _move = null;
        _moveDragging = false;
        _outlineDragging = false;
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
        AddNode(era.Children, 0, node, "Paste Reference");
        SelectedLayer = node;
        PasteFloat(buf, newLayer: false, "Paste");
        StatusMessage = $"Pasted a {image.Width} x {image.Height} image as a 50% Reference layer: drag to place it";
    }

    private void PasteFloat(TileBuffer src, bool newLayer, string name)
    {
        DropPending();
        if (newLayer) NewLayerCommand.Execute(null);
        if (LayerLocked()) return;
        var layer = Document.Layer;
        var mask = SelectionMask.FromAlpha(src);
        var session = new TileEditSession(layer);
        _move = new MoveState { Layer = layer, Float = src, Session = session, LiftMask = null, FloatMask = mask, SelBefore = _selection, Name = name };
        ApplyMove(0, 0, outline: true);
        var pixels = session.Commit(name);
        var parts = new List<IUndoCommand>();
        if (pixels != null) parts.Add(pixels);
        parts.Add(new SelectionCommand(name, _move.SelBefore, _selection, ApplySelection));
        _move.Cmd = new CompositeCommand(name, parts);
        Document.History.Push(_move.Cmd);
        MoveModeIndex = 0;
        var keep = _move;
        SelectedTool = Tools.First(t => t.Kind == ToolKind.Move);
        _move = keep;
        AfterEdit("Pasted: drag to place it, Enter to finish");
    }
}
