using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Midad.Engine;
using SkiaSharp;

namespace Midad.Controls;

/// <summary>
/// Viewport onto a <see cref="CanvasDocument"/>. Draws only the 512x512 tiles that are on screen,
/// using Skia directly through ISkiaSharpApiLeaseFeature.
/// Wheel / Ctrl+Wheel zooms around the cursor, Space+LeftDrag or MiddleDrag pans.
/// </summary>
public class MapCanvasControl : Control
{
    public const double MinZoom = 5, MaxZoom = 1600;

    public static readonly StyledProperty<CanvasDocument?> DocumentProperty =
        AvaloniaProperty.Register<MapCanvasControl, CanvasDocument?>(nameof(Document));

    /// <summary>Zoom in percent (100 = one map pixel per screen pixel).</summary>
    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.Register<MapCanvasControl, double>(nameof(Zoom), 100, defaultBindingMode: BindingMode.TwoWay,
            coerce: (_, v) => Math.Clamp(v, MinZoom, MaxZoom));

    public CanvasDocument? Document { get => GetValue(DocumentProperty); set => SetValue(DocumentProperty, value); }
    public double Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }

    /// <summary>Raised with the map pixel under the cursor, or null when the cursor is off the map.</summary>
    public event Action<PixelPoint?>? CursorMoved;

    /// <summary>Set by the window while the Space key is held (Space + LeftDrag pans).</summary>
    public bool SpaceHeld
    {
        get => _spaceHeld;
        set { _spaceHeld = value; UpdateCursor(); }
    }

    private bool _spaceHeld;
    private Point _offset;            // screen position of map pixel (0,0)
    private bool _internalZoom;       // zoom change came from the wheel (already anchored)
    private bool _needsFit = true;
    private bool _panning;
    private Point _panStart, _panOffsetStart;

    static MapCanvasControl()
    {
        AffectsRender<MapCanvasControl>(DocumentProperty, ZoomProperty);
        FocusableProperty.OverrideDefaultValue<MapCanvasControl>(true);
        ClipToBoundsProperty.OverrideDefaultValue<MapCanvasControl>(true);
    }

    private double Scale => Zoom / 100.0;

    // ---------------- View operations ----------------

    public void FitToScreen()
    {
        if (Document is not { } doc || Bounds.Width < 10 || Bounds.Height < 10) { _needsFit = true; return; }
        const double margin = 24;
        var s = Math.Min((Bounds.Width - margin * 2) / doc.Width, (Bounds.Height - margin * 2) / doc.Height);
        SetZoomAnchored(s * 100, null);
        Center();
        _needsFit = false;
    }

    public void ActualSize() => SetZoomAnchored(100, null);

    private void Center()
    {
        if (Document is not { } doc) return;
        _offset = new Point(Math.Round((Bounds.Width - doc.Width * Scale) / 2), Math.Round((Bounds.Height - doc.Height * Scale) / 2));
        InvalidateVisual();
    }

    /// <summary>Zoom so that the screen point <paramref name="anchor"/> stays over the same map pixel.</summary>
    private void SetZoomAnchored(double zoom, Point? anchor)
    {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        var a = anchor ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var docX = (a.X - _offset.X) / Scale;
        var docY = (a.Y - _offset.Y) / Scale;
        _internalZoom = true;
        Zoom = zoom;
        _internalZoom = false;
        _offset = new Point(Math.Round(a.X - docX * Scale), Math.Round(a.Y - docY * Scale));
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == ZoomProperty && !_internalZoom)
        {
            // Zoom changed from outside (slider, +/- buttons): keep the view centre fixed.
            var oldScale = change.GetOldValue<double>() / 100.0;
            var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
            var docX = (c.X - _offset.X) / oldScale;
            var docY = (c.Y - _offset.Y) / oldScale;
            _offset = new Point(Math.Round(c.X - docX * Scale), Math.Round(c.Y - docY * Scale));
        }
        base.OnPropertyChanged(change);
        if (change.Property == DocumentProperty) { _needsFit = true; FitToScreen(); }
        if (change.Property == BoundsProperty && _needsFit) FitToScreen();
    }

    // ---------------- Input ----------------

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var factor = e.Delta.Y > 0 ? 1.2 : 1 / 1.2;
        SetZoomAnchored(Zoom * factor, e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var p = e.GetCurrentPoint(this).Properties;
        if (p.IsMiddleButtonPressed || (p.IsLeftButtonPressed && _spaceHeld))
        {
            _panning = true;
            _panStart = e.GetPosition(this);
            _panOffsetStart = _offset;
            e.Pointer.Capture(this);
            UpdateCursor();
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        if (_panning)
        {
            var d = pos - _panStart;
            _offset = new Point(Math.Round(_panOffsetStart.X + d.X), Math.Round(_panOffsetStart.Y + d.Y));
            InvalidateVisual();
        }
        ReportCursor(pos);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_panning)
        {
            _panning = false;
            e.Pointer.Capture(null);
            UpdateCursor();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        CursorMoved?.Invoke(null);
    }

    private void ReportCursor(Point pos)
    {
        if (Document is not { } doc) return;
        var x = (int)Math.Floor((pos.X - _offset.X) / Scale);
        var y = (int)Math.Floor((pos.Y - _offset.Y) / Scale);
        CursorMoved?.Invoke(x >= 0 && y >= 0 && x < doc.Width && y < doc.Height ? new PixelPoint(x, y) : null);
    }

    private void UpdateCursor() =>
        Cursor = new Cursor(_panning || _spaceHeld ? StandardCursorType.SizeAll : StandardCursorType.Cross);

    // ---------------- Rendering ----------------

    public override void Render(DrawingContext context)
    {
        context.Custom(new MapDrawOp(new Rect(Bounds.Size), Document, _offset, Scale));
    }

    private sealed class MapDrawOp(Rect bounds, CanvasDocument? doc, Point offset, double scale) : ICustomDrawOperation
    {
        private static readonly SKColor Backdrop = SKColor.Parse("#2B2B2B");
        private static readonly SKShader Checker = CreateChecker();

        public Rect Bounds => bounds;
        public bool HitTest(Point p) => true;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        private static SKShader CreateChecker()
        {
            using var bmp = new SKBitmap(16, 16);
            using (var c = new SKCanvas(bmp))
            {
                c.Clear(SKColors.White);
                using var p = new SKPaint { Color = SKColor.Parse("#CCCCCC") };
                c.DrawRect(0, 0, 8, 8, p);
                c.DrawRect(8, 8, 8, 8, p);
            }
            return SKShader.CreateBitmap(bmp, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
        }

        public void Render(ImmediateDrawingContext context)
        {
            var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (lease == null) return;
            using var l = lease.Lease();
            var canvas = l.SkCanvas;
            canvas.Save();
            canvas.ClipRect(SKRect.Create(0, 0, (float)bounds.Width, (float)bounds.Height));
            canvas.Clear(Backdrop);

            if (doc != null) DrawDocument(canvas);
            canvas.Restore();
        }

        private void DrawDocument(SKCanvas canvas)
        {
            var s = (float)scale;
            var ox = (float)offset.X;
            var oy = (float)offset.Y;
            var sheet = SKRect.Create(ox, oy, doc!.Width * s, doc.Height * s);

            // Drop shadow, checkerboard, then the ocean background colour.
            using (var shadow = new SKPaint { Color = new SKColor(0, 0, 0, 150), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 6), IsAntialias = true })
                canvas.DrawRect(SKRect.Create(sheet.Left, sheet.Top + 3, sheet.Width, sheet.Height), shadow);
            using (var cp = new SKPaint { Shader = Checker })
                canvas.DrawRect(sheet, cp);
            using (var bg = new SKPaint { Color = doc.Background })
                canvas.DrawRect(sheet, bg);

            // Visible part of the map, in map pixels.
            var visL = Math.Max(0, (int)Math.Floor(-ox / s));
            var visT = Math.Max(0, (int)Math.Floor(-oy / s));
            var visR = Math.Min(doc.Width, (int)Math.Ceiling(((float)bounds.Width - ox) / s));
            var visB = Math.Min(doc.Height, (int)Math.Ceiling(((float)bounds.Height - oy) / s));
            if (visR <= visL || visB <= visT) return;

            canvas.Save();
            canvas.Translate(ox, oy);
            canvas.Scale(s);
            using var paint = new SKPaint { IsAntialias = false };

            if (scale < 0.25)
            {
                // Far out: draw the cached overview instead of hundreds of tiles.
                var ov = doc.GetOverview();
                canvas.DrawImage(ov, SKRect.Create(0, 0, ov.Width, ov.Height), SKRect.Create(0, 0, doc.Width, doc.Height),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
            }
            else
            {
                var sampling = scale >= 1 ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear);
                const int T = TileBuffer.TileSize;
                var layer = doc.Layer;
                lock (layer.SyncRoot)
                {
                    for (var ty = visT / T; ty <= (visB - 1) / T; ty++)
                    for (var tx = visL / T; tx <= (visR - 1) / T; tx++)
                    {
                        var img = layer.GetImage(tx, ty);
                        if (img == null) continue; // never painted: costs nothing
                        canvas.DrawImage(img, SKRect.Create(0, 0, T, T), SKRect.Create(tx * T, ty * T, T, T), sampling, paint);
                    }
                }
            }
            canvas.Restore();

            // Pixel grid at 400% and above, drawn in screen space so lines stay 1px.
            if (scale >= 4)
            {
                using var grid = new SKPaint { Color = new SKColor(128, 128, 128, 90), StrokeWidth = 1, IsAntialias = false };
                var top = Math.Max(sheet.Top, 0);
                var bottom = Math.Min(sheet.Bottom, (float)bounds.Height);
                var left = Math.Max(sheet.Left, 0);
                var right = Math.Min(sheet.Right, (float)bounds.Width);
                for (var x = visL; x <= visR; x++)
                {
                    var sx = MathF.Floor(ox + x * s) + 0.5f;
                    canvas.DrawLine(sx, top, sx, bottom, grid);
                }
                for (var y = visT; y <= visB; y++)
                {
                    var sy = MathF.Floor(oy + y * s) + 0.5f;
                    canvas.DrawLine(left, sy, right, sy, grid);
                }
            }
        }
    }
}
