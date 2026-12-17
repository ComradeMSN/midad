using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;
using SkiaSharp;

namespace Midad.ViewModels;

/// <summary>
/// Pin Alignment for reference layers (per the user): click a place on the reference picture, then
/// where it belongs on the map; repeat. The picture follows after every pin. 1 pin moves it,
/// 2 pins also turn and resize it, 3 also stretch it, 4 or more bend it so every pin lands exactly
/// (for a map in another projection). Right-click removes the last pin, drag a pin to adjust it,
/// Enter applies (one undo step), Esc cancels.
/// </summary>
public partial class MainWindowViewModel
{
    private sealed class PinSession
    {
        public required LayerNode Node { get; init; }
        public required TileBuffer Source { get; init; }        // the layer's pixels as they were
        public required SKRect SourceRect { get; init; }        // box around its pixels
        public required SKBitmap PreviewBitmap { get; init; }   // small copy for the live view
        public required bool WasVisible { get; init; }
        public List<SKPoint> Ref { get; } = [];                 // places on the original picture
        public List<SKPoint> Map { get; } = [];                 // where they belong on the map
        public SKPoint? Pending;                                // a reference point waiting for its map point
        public PinWarp Forward = new(), Inverse = new();
        public int Dragging = -1;                               // index of a map pin being dragged
        public SKImage? Warped;
    }

    private PinSession? _pin;

    [ObservableProperty] private bool _isPinAligning;

    /// <summary>Starts Pin Alignment on the selected layer (meant for Reference layers).</summary>
    [RelayCommand]
    private void PinAlign()
    {
        if (_pin != null) { ApplyPinAlign(); return; }
        if (SelectedLayer is not { Pixels: { } px } node) { StatusMessage = "Pick the reference layer to align first"; return; }
        if (LayerLocked()) return;
        DropPending();
        var bounds = MoveOps.Bounds(px);
        if (bounds.IsEmpty) { StatusMessage = "This layer is empty: paste the reference picture first (Ctrl+V)"; return; }
        var rect = new SKRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        using var img = MoveOps.PreviewImage(px, rect, 2048);
        var bmp = SKBitmap.FromImage(img);
        IgnoreLayerChangesThisTick();
        _pin = new PinSession { Node = node, Source = px, SourceRect = rect, PreviewBitmap = bmp, WasVisible = node.IsVisible };
        node.IsVisible = false; // the live picture is drawn instead until Enter
        IsPinAligning = true;
        UpdatePinView();
        StatusMessage = PinHint();
    }

    private string PinHint()
    {
        var p = _pin!;
        var n = p.Map.Count;
        if (p.Pending != null) return $"Pin {n + 1}: now click where that place belongs on the map";
        var what = n switch
        {
            0 => "click a place on the reference picture (a coast corner, a river mouth, a city)",
            1 => "1 pin: the picture only moves. Add a 2nd to turn and resize it",
            2 => "2 pins: moved, turned and resized. Add a 3rd to stretch it, or press Enter",
            3 => "3 pins: also stretched. Add more if another projection makes it bend, or press Enter",
            _ => $"{n} pins: bent to fit every pin. Add more where it is still off, or press Enter",
        };
        return $"Pin Alignment: {what}. Right-click or Ctrl+Z takes back the last pin, drag a green pin to adjust, Esc cancels";
    }

    private void Refit()
    {
        var p = _pin!;
        p.Forward = PinWarp.Fit(p.Ref, p.Map);
        p.Inverse = PinWarp.Fit(p.Map, p.Ref);
        UpdatePinView();
    }

    private void UpdatePinView()
    {
        var p = _pin!;
        p.Warped?.Dispose();
        p.Warped = null;
        var opacity = (float)(p.Node.Opacity / 100.0 * 0.85 + 0.1);
        var srcToPreview = SKMatrix.CreateScale(p.SourceRect.Width / p.PreviewBitmap.Width, p.SourceRect.Height / p.PreviewBitmap.Height)
            .PostConcat(SKMatrix.CreateTranslation(p.SourceRect.Left, p.SourceRect.Top));
        SKImage image; SKMatrix matrix;
        if (p.Forward.Matrix is { } fm)
        {
            image = p.Warped = SKImage.FromBitmap(p.PreviewBitmap);
            matrix = srcToPreview.PostConcat(fm);
        }
        else if (PinWarp.RenderPreview(p.PreviewBitmap, p.SourceRect, p.Forward, p.Inverse, 1600, new SKRect(0, 0, DocWidth, DocHeight)) is { } r)
        {
            image = p.Warped = r.Image;
            matrix = SKMatrix.CreateScale(r.MapRect.Width / r.Image.Width, r.MapRect.Height / r.Image.Height)
                .PostConcat(SKMatrix.CreateTranslation(r.MapRect.Left, r.MapRect.Top));
        }
        else { Overlay = null; CanvasInvalidated?.Invoke(); return; }
        var pins = new List<(SKPoint, SKPoint?)>();
        for (var i = 0; i < p.Map.Count; i++) pins.Add((p.Map[i], p.Map[i]));
        if (p.Pending is { } pend) pins.Add((p.Forward.Map(pend), null));
        Overlay = new ToolOverlay { Preview = image, PreviewMatrix = matrix, PreviewOpacity = Math.Min(opacity, 0.75f), Pins = pins };
        CanvasInvalidated?.Invoke();
    }

    /// <summary>Pin clicks (instead of the tool) while Pin Alignment is on.</summary>
    private void PinDown(double x, double y, bool right)
    {
        var p = _pin!;
        var pt = new SKPoint((float)x, (float)y);
        if (right)
        {
            if (p.Pending != null) p.Pending = null;
            else if (p.Map.Count > 0) { p.Ref.RemoveAt(p.Ref.Count - 1); p.Map.RemoveAt(p.Map.Count - 1); }
            Refit();
            StatusMessage = PinHint();
            return;
        }
        var tol = 8 / Math.Max(ViewScale, 0.0001);
        if (p.Pending == null)
            for (var i = p.Map.Count - 1; i >= 0; i--)
                if (Math.Abs(p.Map[i].X - x) <= tol && Math.Abs(p.Map[i].Y - y) <= tol) { p.Dragging = i; return; }
        if (p.Pending == null)
        {
            // a click on the picture as it is shown now: back to the original picture's coordinates
            p.Pending = p.Inverse.Map(pt);
            UpdatePinView();
        }
        else
        {
            p.Ref.Add(p.Pending.Value);
            p.Map.Add(pt);
            p.Pending = null;
            Refit();
        }
        StatusMessage = PinHint();
    }

    /// <summary>Ctrl+Z while pinning: takes back one pin (per the user).</summary>
    private void PinUndo()
    {
        var p = _pin!;
        if (p.Pending != null) p.Pending = null;
        else if (p.Map.Count > 0) { p.Ref.RemoveAt(p.Ref.Count - 1); p.Map.RemoveAt(p.Map.Count - 1); }
        else { StatusMessage = "No pins to take back (Esc leaves Pin Alignment)"; return; }
        Refit();
        StatusMessage = PinHint();
    }

    private void PinDrag(double x, double y)
    {
        var p = _pin!;
        if (p.Dragging < 0) return;
        p.Map[p.Dragging] = new SKPoint((float)x, (float)y);
        Refit();
    }

    private void PinUp()
    {
        if (_pin is { } p) p.Dragging = -1;
    }

    /// <summary>Enter: the reference layer is redrawn through the pins at full size (one undo step).</summary>
    private void ApplyPinAlign()
    {
        var p = _pin!;
        if (p.Map.Count == 0) { CancelPinAlign(); return; }
        var layer = p.Source;
        TileBuffer result;
        if (p.Forward.Matrix is { } fm && p.Map.Count < 3)
            // per the user: resizing is nearest neighbour unless Smooth Bilinear is chosen
            result = MoveOps.Transform(layer, fm, SamplingIndex == 0 ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear));
        else
        {
            var bounds = p.Forward.MappedBounds(p.SourceRect);
            result = PinWarp.Render(layer, p.Inverse, bounds);
        }
        var session = new TileEditSession(layer);
        foreach (var (tx, ty) in layer.Keys()) { session.Touch(tx, ty); layer.RestoreTile(tx, ty, null); }
        MoveOps.Stamp(layer, result, 0, 0, session);
        var kind = p.Forward.Kind;
        var count = p.Map.Count;
        EndPinSession();
        var cmd = session.Commit("Pin Alignment");
        if (cmd != null) Document.History.Push(cmd);
        AfterEdit($"Aligned with {count} pin{(count == 1 ? "" : "s")}: {kind}");
    }

    [RelayCommand] private void CancelPinAlignCommand() => CancelPinAlign();

    private void CancelPinAlign()
    {
        EndPinSession();
        StatusMessage = "Pin Alignment cancelled";
    }

    private void EndPinSession()
    {
        if (_pin is not { } p) return;
        IgnoreLayerChangesThisTick();
        p.Node.IsVisible = p.WasVisible;
        p.Warped?.Dispose();
        p.PreviewBitmap.Dispose();
        _pin = null;
        IsPinAligning = false;
        Overlay = null;
        CanvasInvalidated?.Invoke();
    }
}
