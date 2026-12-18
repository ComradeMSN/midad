using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Midad.Engine;
using SkiaSharp;

namespace Midad.Controls;

/// <summary>
/// Viewport onto a <see cref="CanvasDocument"/>. Draws only the 512x512 tiles that are on screen,
/// using Skia directly through ISkiaSharpApiLeaseFeature.
/// Paint.NET navigation: Wheel scrolls up/down, Shift+Wheel scrolls left/right, Ctrl+Wheel zooms
/// around the cursor, Space+LeftDrag or MiddleDrag pans. Tool clicks go to <see cref="ToolHost"/>.
/// </summary>
public class MapCanvasControl : Control
{
    public const double MinZoom = 5, MaxZoom = 1600;
    private const double ScrollStep = 90;   // screen pixels per wheel notch
    private const double EdgeMargin = 40;   // how far past the map edge you can scroll

    public static readonly StyledProperty<CanvasDocument?> DocumentProperty =
        AvaloniaProperty.Register<MapCanvasControl, CanvasDocument?>(nameof(Document));

    /// <summary>Zoom in percent (100 = one map pixel per screen pixel).</summary>
    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.Register<MapCanvasControl, double>(nameof(Zoom), 100, defaultBindingMode: BindingMode.TwoWay,
            coerce: (_, v) => Math.Clamp(v, MinZoom, MaxZoom));

    public static readonly StyledProperty<ICanvasToolHost?> ToolHostProperty =
        AvaloniaProperty.Register<MapCanvasControl, ICanvasToolHost?>(nameof(ToolHost));

    public CanvasDocument? Document { get => GetValue(DocumentProperty); set => SetValue(DocumentProperty, value); }
    public double Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }
    public ICanvasToolHost? ToolHost { get => GetValue(ToolHostProperty); set => SetValue(ToolHostProperty, value); }

    /// <summary>Raised with the map pixel under the cursor, or null when the cursor is off the map.</summary>
    public event Action<PixelPoint?>? CursorMoved;

    /// <summary>Alt was used with the mouse (Alt+Wheel); the window then stops Alt from opening the menu.</summary>
    public event Action? AltUsedWithMouse;

    /// <summary>Set by the window while the Space key is held (Space + LeftDrag pans).</summary>
    public bool SpaceHeld
    {
        get => _spaceHeld;
        set { _spaceHeld = value; UpdateCursor(); }
    }

    private bool _spaceHeld;
    private Point _offset;            // screen position of map pixel (0,0)
    private bool _internalZoom;       // zoom change came from Ctrl+Wheel (already anchored)
    private bool _needsFit = true;
    private bool _panning, _drawing;
    private Point _panStart, _panOffsetStart;
    private Point? _cursorDoc;        // cursor in map coordinates (for the brush outline)
    private int _antPhase;            // marching ants animation step
    private readonly SelectionTint _tint = new(); // blue fill inside the selection (render thread only)
    private const int AntAnimationLimit = 250_000;
    private int _antPointsDrawn;              // written by the render thread after each frame
    private readonly DispatcherTimer _antTimer;

    public MapCanvasControl()
    {
        _antTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(110), DispatcherPriority.Render, (_, _) =>
        {
            // Very complex outlines (noisy, textured maps) stay still instead of redrawing 9 times a second.
            if (ToolHost is { } h && ((h.SelectionOutline != null && Volatile.Read(ref _antPointsDrawn) < AntAnimationLimit) || h.Overlay?.Lasso != null))
            {
                _antPhase = (_antPhase + 1) % 8;
                InvalidateVisual();
            }
        });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _antTimer.Start();
        UpdateCursor();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _antTimer.Stop();
    }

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
        _needsFit = false;
    }

    public void ActualSize() => SetZoomAnchored(100, null);

    /// <summary>Raised after every frame (the navigator follows the view).</summary>
    public event Action? ViewChanged;

    /// <summary>The part of the map the canvas shows, in map pixels.</summary>
    public Rect VisibleDocRect => new(-_offset.X / Scale, -_offset.Y / Scale, Bounds.Width / Scale, Bounds.Height / Scale);

    /// <summary>Scrolls so that map point (x, y) is in the middle of the canvas.</summary>
    public void CenterOn(double x, double y)
    {
        _offset = new Point(Bounds.Width / 2 - x * Scale, Bounds.Height / 2 - y * Scale);
        ClampOffset();
    }

    private Avalonia.Threading.DispatcherTimer? _fly;

    /// <summary>
    /// Glides the view (about 0.45 s, eased) so the map area (x, y, w, h) fills about 60% of the canvas: zoom and centre
    /// move together, zoom on a log scale so it feels even. Never zooms in past 400%.
    /// </summary>
    public void FlyTo(double x, double y, double w, double h)
    {
        if (Document == null || Bounds.Width < 10 || Bounds.Height < 10) return;
        _fly?.Stop();
        var vis = VisibleDocRect;
        double cx0 = vis.X + vis.Width / 2, cy0 = vis.Y + vis.Height / 2, z0 = Zoom;
        double cx1 = x + w / 2, cy1 = y + h / 2;
        var z1 = Math.Clamp(Math.Min(Bounds.Width * 0.6 / Math.Max(1, w), Bounds.Height * 0.6 / Math.Max(1, h)) * 100, MinZoom, 400);
        var start = DateTime.UtcNow;
        const double Ms = 450;
        _fly = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        _fly.Tick += (_, _) =>
        {
            var t = Math.Min(1, (DateTime.UtcNow - start).TotalMilliseconds / Ms);
            var e = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2; // ease in and out
            _internalZoom = true;
            Zoom = Math.Exp(Math.Log(z0) + (Math.Log(z1) - Math.Log(z0)) * e);
            _internalZoom = false;
            CenterOn(cx0 + (cx1 - cx0) * e, cy0 + (cy1 - cy0) * e);
            if (t >= 1) _fly?.Stop();
        };
        _fly.Start();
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
        _offset = new Point(a.X - docX * Scale, a.Y - docY * Scale);
        ClampOffset();
    }

    /// <summary>
    /// Paint.NET behaviour: a map smaller than the window stays centred on that axis; a larger one
    /// can only be scrolled until its edge (plus a small margin) reaches the window edge.
    /// </summary>
    private void ClampOffset()
    {
        if (Document is not { } doc) return;
        double Axis(double off, double view, double content) =>
            content + EdgeMargin * 2 <= view
                ? Math.Round((view - content) / 2)
                : Math.Round(Math.Clamp(off, view - content - EdgeMargin, EdgeMargin));
        _offset = new Point(Axis(_offset.X, Bounds.Width, doc.Width * Scale), Axis(_offset.Y, Bounds.Height, doc.Height * Scale));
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
            _offset = new Point(c.X - docX * Scale, c.Y - docY * Scale);
        }
        base.OnPropertyChanged(change);
        if (change.Property == ZoomProperty && !_internalZoom) ClampOffset();
        if (change.Property == DocumentProperty)
        {
            if (change.OldValue is CanvasDocument oldDoc) oldDoc.StackChanged -= InvalidateVisual;
            if (change.NewValue is CanvasDocument newDoc) newDoc.StackChanged += InvalidateVisual;
            _needsFit = true;
            FitToScreen();
        }
        if (change.Property == BoundsProperty) { if (_needsFit) FitToScreen(); else ClampOffset(); }
        if (change.Property == ToolHostProperty)
        {
            if (change.OldValue is ICanvasToolHost oldHost) oldHost.CanvasInvalidated -= OnHostInvalidated;
            if (change.NewValue is ICanvasToolHost newHost) newHost.CanvasInvalidated += OnHostInvalidated;
            UpdateCursor();
        }
    }

    private void OnHostInvalidated()
    {
        UpdateCursor();
        InvalidateVisual();
    }

    // ---------------- Input ----------------

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            var dir = Math.Sign(e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X);
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) ToolHost?.AdjustSecondSetting(dir);
            else ToolHost?.AdjustMainSetting(dir);
            AltUsedWithMouse?.Invoke();
            InvalidateVisual();
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            var factor = e.Delta.Y > 0 ? 1.2 : e.Delta.Y < 0 ? 1 / 1.2 : 1;
            SetZoomAnchored(Zoom * factor, e.GetPosition(this));
        }
        else
        {
            var dx = e.Delta.X;
            var dy = e.Delta.Y;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && dx == 0) { dx = dy; dy = 0; }
            _offset = new Point(_offset.X + dx * ScrollStep, _offset.Y + dy * ScrollStep);
            ClampOffset();
        }
        ReportCursor(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var pos = e.GetPosition(this);
        var p = e.GetCurrentPoint(this).Properties;
        if (p.IsMiddleButtonPressed || (p.IsLeftButtonPressed && _spaceHeld))
        {
            _panning = true;
            _panStart = pos;
            _panOffsetStart = _offset;
            e.Pointer.Capture(this);
            UpdateCursor();
            e.Handled = true;
            return;
        }
        if ((p.IsLeftButtonPressed || p.IsRightButtonPressed) && ToolHost is { } host && Document != null)
        {
            var d = ToDoc(pos);
            _drawing = true;
            e.Pointer.Capture(this);
            host.PointerDown(d.X, d.Y, p.IsRightButtonPressed, e.KeyModifiers);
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
            _offset = new Point(_panOffsetStart.X + d.X, _panOffsetStart.Y + d.Y);
            ClampOffset();
        }
        else if (_drawing && ToolHost is { } host)
        {
            var d = ToDoc(pos);
            host.Modifiers = e.KeyModifiers;
            host.PointerDrag(d.X, d.Y);
        }
        else if (ToolHost is { } h2)
        {
            var d = ToDoc(pos);
            var name = h2.HoverCursor(d.X, d.Y);
            if (name != _hoverCursor) { _hoverCursor = name; UpdateCursor(); }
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
        if (_drawing)
        {
            _drawing = false;
            e.Pointer.Capture(null);
            ToolHost?.PointerUp();
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _panning = false;
        if (_drawing)
        {
            _drawing = false;
            ToolHost?.PointerUp();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _cursorDoc = null;
        CursorMoved?.Invoke(null);
        InvalidateVisual();
    }

    /// <summary>Map pixel coordinates of a point on this control.</summary>
    public Point ScreenToDoc(Point screen) => ToDoc(screen);

    private Point ToDoc(Point screen) => new((screen.X - _offset.X) / Scale, (screen.Y - _offset.Y) / Scale);

    private void ReportCursor(Point pos)
    {
        if (Document is not { } doc) return;
        var d = ToDoc(pos);
        _cursorDoc = d;
        var x = (int)Math.Floor(d.X);
        var y = (int)Math.Floor(d.Y);
        CursorMoved?.Invoke(x >= 0 && y >= 0 && x < doc.Width && y < doc.Height ? new PixelPoint(x, y) : null);
        if (ToolHost?.Outline != null) InvalidateVisual();
    }

    private string? _hoverCursor;
    private static Cursor? _rotateCursor;

    /// <summary>A curved double arrow (Paint.NET's rotate cursor).</summary>
    private Cursor RotateCursor()
    {
        if (_rotateCursor != null) return _rotateCursor;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var px = (int)Math.Ceiling(24 * scale);
        var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(px, px), new Vector(96, 96));
        using (var ctx = bmp.CreateDrawingContext())
        using (ctx.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            var g = Geometry.Parse("M5,15 A8,8 0 0 1 17,5 M14,3 L17,5 L15,8 M19,9 A8,8 0 0 1 7,19 M10,21 L7,19 L9,16");
            ctx.DrawGeometry(null, new Pen(Brushes.White, 3.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), g);
            ctx.DrawGeometry(null, new Pen(Brushes.Black, 1.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), g);
        }
        var hs = (int)(12 * scale);
        return _rotateCursor = new Cursor(bmp, new PixelPoint(hs, hs));
    }

    private void UpdateCursor()
    {
        if (_panning || _spaceHeld) Cursor = new Cursor(StandardCursorType.SizeAll);
        else if (_hoverCursor != null)
            Cursor = _hoverCursor switch
            {
                "move" => new Cursor(StandardCursorType.SizeAll),
                "rotate" => RotateCursor(),
                "nwse" => new Cursor(StandardCursorType.TopLeftCorner),
                "nesw" => new Cursor(StandardCursorType.TopRightCorner),
                "ns" => new Cursor(StandardCursorType.SizeNorthSouth),
                "we" => new Cursor(StandardCursorType.SizeWestEast),
                "pin" => new Cursor(StandardCursorType.Cross),
                _ => new Cursor(StandardCursorType.Cross),
            };
        else if (ToolHost is not { } host) Cursor = new Cursor(StandardCursorType.Cross);
        else
        {
            // Brush and Eraser: the size outline is drawn by the canvas, the cursor adds just the tool icon.
            try { Cursor = ToolCursors.For(host.ActiveTool, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1, iconOnly: host.Outline != null); }
            catch { Cursor = new Cursor(StandardCursorType.Cross); } // never let a cursor image break painting
        }
    }

    // ---------------- Rendering ----------------

    public override void Render(DrawingContext context)
    {
        var outline = _panning || _spaceHeld ? null : ToolHost?.Outline;
        if (ToolHost is { } h) h.ViewScale = Scale;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => ViewChanged?.Invoke(), Avalonia.Threading.DispatcherPriority.Background);
        context.Custom(new MapDrawOp(new Rect(Bounds.Size), Document, _offset, Scale, _cursorDoc, outline,
            ToolHost?.SelectionOutline, ToolHost?.HideTint == true ? null : ToolHost?.Selection, _tint, ToolHost?.Overlay, _antPhase, n => Volatile.Write(ref _antPointsDrawn, n)));
    }

    private sealed class MapDrawOp(Rect bounds, CanvasDocument? doc, Point offset, double scale, Point? cursor, CursorOutline? outline,
        SelectionOutlines? selection, SelectionMask? selMask, SelectionTint tint, ToolOverlay? overlay, int antPhase, Action<int> reportAnts)
        : ICustomDrawOperation
    {
        private static readonly SKBitmap AntBitmap = CreateAnts();

        /// <summary>8x8 diagonal black / white stripes; scrolling them makes the ants march.</summary>
        private static SKBitmap CreateAnts()
        {
            var bmp = new SKBitmap(8, 8);
            for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
                bmp.SetPixel(x, y, (x + y) % 8 < 4 ? SKColors.Black : SKColors.White);
            return bmp;
        }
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

            if (doc != null)
            {
                DrawDocument(canvas);
                if (selMask != null) tint.Draw(canvas, selMask, offset, scale, bounds);
                DrawToolOverlay(canvas);
                reportAnts(selection?.Draw(canvas, scale, (float)offset.X, (float)offset.Y, (float)bounds.Width, (float)bounds.Height, AntBitmap, antPhase) ?? 0);
                DrawAnts(canvas, overlay?.Lasso);
                DrawOutline(canvas);
            }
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

            // Visible part of the map, in map pixels.
            var visL = Math.Max(0, (int)Math.Floor(-ox / s));
            var visT = Math.Max(0, (int)Math.Floor(-oy / s));
            var visR = Math.Min(doc.Width, (int)Math.Ceiling(((float)bounds.Width - ox) / s));
            var visB = Math.Min(doc.Height, (int)Math.Ceiling(((float)bounds.Height - oy) / s));
            if (visR <= visL || visB <= visT) return;

            canvas.Save();
            canvas.ClipRect(sheet);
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
                // Composited tiles (all visible layers over the background), half size below 50%.
                var sampling = scale >= 1 ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear);
                const int T = TileBuffer.TileSize;
                var level = scale < 0.5 ? 1 : 0;
                lock (doc.CompositeLock)
                {
                    for (var ty = visT / T; ty <= (visB - 1) / T; ty++)
                    for (var tx = visL / T; tx <= (visR - 1) / T; tx++)
                    {
                        var img = doc.GetComposite(tx, ty, level);
                        if (img == null) continue; // nothing there: the checkerboard shows
                        canvas.DrawImage(img, SKRect.Create(0, 0, img.Width, img.Height), SKRect.Create(tx * T, ty * T, T, T), sampling, paint);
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

        private SKMatrix ToScreen => SKMatrix.CreateScaleTranslation((float)scale, (float)scale, (float)offset.X, (float)offset.Y);

        /// <summary>Marching ants: the path in screen space, stroked 1px with a moving stripe shader.</summary>
        private void DrawAnts(SKCanvas canvas, SKPath? path)
        {
            if (path == null) return;
            using var screen = new SKPath(path);
            screen.Transform(ToScreen);
            using var shader = SKShader.CreateBitmap(AntBitmap, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat,
                SKMatrix.CreateTranslation(antPhase, 0));
            using var ants = new SKPaint { Shader = shader, Style = SKPaintStyle.Stroke, StrokeWidth = 1, IsAntialias = false };
            canvas.DrawPath(screen, ants);
        }

        /// <summary>Line / curve preview and its draggable handles.</summary>
        private void DrawToolOverlay(SKCanvas canvas)
        {
            if (overlay == null) return;
            if (overlay.Preview != null)
            {
                canvas.Save();
                canvas.Concat(ToScreen);
                canvas.Concat(overlay.PreviewMatrix);
                using var pp = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Clamp(overlay.PreviewOpacity * 255, 0, 255)) };
                canvas.DrawImage(overlay.Preview, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), pp);
                canvas.Restore();
            }
            if (overlay.Frame is { Length: 4 } frame)
            {
                var f = frame.Select(q => ToScreen.MapPoint(q)).ToArray();
                using var dark = new SKPaint { Color = new SKColor(0, 0, 0, 160), Style = SKPaintStyle.Stroke, StrokeWidth = 3, IsAntialias = true };
                using var light = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1, IsAntialias = true };
                using var box = new SKPath();
                box.AddPoly(f, true);
                canvas.DrawPath(box, dark);
                canvas.DrawPath(box, light);
                using var hf = new SKPaint { Color = SKColors.White, IsAntialias = true };
                using var hr = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, IsAntialias = true };
                foreach (var hp in overlay.FrameHandles.Select(q => ToScreen.MapPoint(q)))
                {
                    var rr = SKRect.Create(hp.X - 4.5f, hp.Y - 4.5f, 9, 9);
                    canvas.DrawRect(rr, hf);
                    canvas.DrawRect(rr, hr);
                }
            }
            if (overlay.Pins.Count > 0)
            {
                using var ln = new SKPaint { Color = new SKColor(255, 210, 60), Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true };
                using var from = new SKPaint { Color = new SKColor(230, 70, 60), IsAntialias = true };
                using var to = new SKPaint { Color = new SKColor(70, 200, 110), IsAntialias = true };
                using var ring = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true };
                using var txt = new SKPaint { Color = SKColors.White, IsAntialias = true };
                using var font = new SKFont(SKTypeface.Default, 11);
                var k = 1;
                foreach (var (a, b) in overlay.Pins)
                {
                    var pa = ToScreen.MapPoint(a);
                    if (b is { } bb)
                    {
                        var pb = ToScreen.MapPoint(bb);
                        canvas.DrawLine(pa, pb, ln);
                        canvas.DrawCircle(pb, 6, to); canvas.DrawCircle(pb, 6, ring);
                    }
                    canvas.DrawCircle(pa, 6, from); canvas.DrawCircle(pa, 6, ring);
                    canvas.DrawText(k.ToString(), pa.X + 8, pa.Y - 6, font, txt);
                    k++;
                }
            }
            if (overlay.Stroke != null)
            {
                canvas.Save();
                canvas.Translate((float)offset.X, (float)offset.Y);
                canvas.Scale((float)scale);
                using var p = new SKPaint
                {
                    Color = overlay.StrokeColor, Style = SKPaintStyle.Stroke, StrokeWidth = overlay.StrokeWidth,
                    StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, IsAntialias = overlay.StrokeAntialias,
                };
                canvas.DrawPath(overlay.Stroke, p);
                canvas.Restore();
            }
            if (overlay.Handles.Count > 0)
            {
                using var guide = new SKPaint { Color = new SKColor(255, 255, 255, 140), Style = SKPaintStyle.Stroke, StrokeWidth = 1, IsAntialias = true,
                    PathEffect = SKPathEffect.CreateDash([4, 3], 0) };
                using var fill = new SKPaint { Color = SKColors.White, IsAntialias = true };
                using var ring = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true };
                var pts = overlay.Handles.Select(h => ToScreen.MapPoint(h)).ToArray();
                for (var i = 0; i + 1 < pts.Length; i++) canvas.DrawLine(pts[i], pts[i + 1], guide);
                foreach (var pt in pts)
                {
                    canvas.DrawCircle(pt, 5, fill);
                    canvas.DrawCircle(pt, 5, ring);
                }
            }
        }

        /// <summary>Paint.NET-style brush outline: a black and a white ring so it shows on any colour.</summary>
        private void DrawOutline(SKCanvas canvas)
        {
            if (cursor is not { } c || outline is not { } o) return;
            // Follows the mouse smoothly (not snapped to map pixels); the paint itself stays pixel-exact.
            var sx = (float)(offset.X + c.X * scale);
            var sy = (float)(offset.Y + c.Y * scale);
            var r = (float)(o.Size * scale / 2);
            using var black = new SKPaint { Color = new SKColor(0, 0, 0, 200), Style = SKPaintStyle.Stroke, StrokeWidth = 1, IsAntialias = true };
            using var white = new SKPaint { Color = new SKColor(255, 255, 255, 220), Style = SKPaintStyle.Stroke, StrokeWidth = 1, IsAntialias = true };
            if (r >= 2)
            {
                if (o.Square)
                {
                    canvas.DrawRect(SKRect.Create(sx - r - 0.5f, sy - r - 0.5f, r * 2 + 1, r * 2 + 1), black);
                    canvas.DrawRect(SKRect.Create(sx - r + 0.5f, sy - r + 0.5f, r * 2 - 1, r * 2 - 1), white);
                }
                else
                {
                    canvas.DrawCircle(sx, sy, r + 0.5f, black);
                    canvas.DrawCircle(sx, sy, Math.Max(0.5f, r - 0.5f), white);
                }
            }
            // Small centre cross so tiny brushes are still easy to aim.
            var px = MathF.Round(sx) + 0.5f;
            var py = MathF.Round(sy) + 0.5f;
            canvas.DrawLine(px - 4, py, px + 5, py, black);
            canvas.DrawLine(px, py - 4, px, py + 5, black);
            canvas.DrawLine(px - 3, py, px + 4, py, white);
            canvas.DrawLine(px, py - 3, px, py + 4, white);
        }
    }
}
