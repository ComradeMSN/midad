using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Midad.Engine;
using SkiaSharp;

namespace Midad.Controls;

/// <summary>
/// Navigator (per the user, like Paint.NET's): a small picture of the whole map with a box showing
/// what the canvas shows. Click or drag to move the view there; the wheel zooms.
/// </summary>
public class NavigatorControl : Control
{
    private MapCanvasControl? _canvas;
    private bool _dragging;

    public MapCanvasControl? Canvas
    {
        get => _canvas;
        set
        {
            if (_canvas != null) _canvas.ViewChanged -= InvalidateVisual;
            _canvas = value;
            if (_canvas != null) _canvas.ViewChanged += InvalidateVisual;
            InvalidateVisual();
        }
    }

    public NavigatorControl()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        ClipToBounds = true;
    }

    /// <summary>Where the map sits inside this control (keeps its aspect ratio).</summary>
    private Rect MapRect(CanvasDocument doc)
    {
        var k = Math.Min(Bounds.Width / doc.Width, Bounds.Height / doc.Height);
        double w = doc.Width * k, h = doc.Height * k;
        return new Rect((Bounds.Width - w) / 2, (Bounds.Height - h) / 2, w, h);
    }

    protected override Size MeasureOverride(Size available)
    {
        var w = double.IsInfinity(available.Width) ? 200 : available.Width;
        var doc = _canvas?.Document;
        var h = doc == null ? w / 2 : Math.Clamp(w * doc.Height / doc.Width, 40, 260);
        return new Size(w, h);
    }

    public override void Render(DrawingContext context)
    {
        if (_canvas?.Document is not { } doc) return;
        var map = MapRect(doc);
        var view = _canvas.VisibleDocRect;
        var k = map.Width / doc.Width;
        var box = new Rect(map.X + view.X * k, map.Y + view.Y * k, view.Width * k, view.Height * k).Intersect(map);
        context.Custom(new Op(new Rect(Bounds.Size), doc, map));
        context.DrawRectangle(null, new Pen(Brushes.Black, 3), box);
        context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.Parse("#5B9BD5")), 1.5), box);
    }

    // Measure again when a map with another shape is opened.
    private CanvasDocument? _lastDoc;

    private void MoveTo(Point p)
    {
        if (_canvas?.Document is not { } doc) return;
        var map = MapRect(doc);
        var k = map.Width / doc.Width;
        _canvas.CenterOn((p.X - map.X) / k, (p.Y - map.Y) / k);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        e.Pointer.Capture(this);
        MoveTo(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_canvas?.Document != _lastDoc) { _lastDoc = _canvas?.Document; InvalidateMeasure(); }
        if (_dragging) MoveTo(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_canvas == null) return;
        _canvas.Zoom = Math.Clamp(_canvas.Zoom * (e.Delta.Y > 0 ? 1.25 : 0.8), MapCanvasControl.MinZoom, MapCanvasControl.MaxZoom);
        e.Handled = true;
    }

    private sealed class Op(Rect bounds, CanvasDocument doc, Rect map) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => true;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (lease == null) return;
            using var l = lease.Lease();
            var c = l.SkCanvas;
            var img = doc.GetOverview();
            lock (doc.CompositeLock)
                c.DrawImage(img, SKRect.Create(0, 0, img.Width, img.Height),
                    SKRect.Create((float)map.X, (float)map.Y, (float)map.Width, (float)map.Height),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
    }
}
