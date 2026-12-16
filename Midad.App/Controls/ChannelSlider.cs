using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace Midad.Controls;

/// <summary>
/// Compact Paint.NET-style 0..255 color channel bar: a thin gradient track showing the
/// channel range for the current color, with a slim marker. Click, drag or mouse-wheel.
/// Draws strictly inside its own bounds so it never overlaps neighbouring rows or boxes.
/// </summary>
public class ChannelSlider : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<ChannelSlider, double>(nameof(Value), 0, defaultBindingMode: BindingMode.TwoWay,
            coerce: (_, v) => Math.Clamp(Math.Round(v), 0, 255));
    public static readonly StyledProperty<Color> StartColorProperty =
        AvaloniaProperty.Register<ChannelSlider, Color>(nameof(StartColor), Colors.Black);
    public static readonly StyledProperty<Color> EndColorProperty =
        AvaloniaProperty.Register<ChannelSlider, Color>(nameof(EndColor), Colors.White);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Color StartColor { get => GetValue(StartColorProperty); set => SetValue(StartColorProperty, value); }
    public Color EndColor { get => GetValue(EndColorProperty); set => SetValue(EndColorProperty, value); }

    static ChannelSlider() => AffectsRender<ChannelSlider>(ValueProperty, StartColorProperty, EndColorProperty);

    private const double Pad = 4; // room for the marker at both ends
    private bool _dragging;
    private static readonly IBrush Light = new SolidColorBrush(Color.Parse("#CCCCCC"));
    private static readonly IBrush Dark = new SolidColorBrush(Color.Parse("#888888"));
    private static readonly IPen Edge = new Pen(new SolidColorBrush(Color.Parse("#3D3D3D")));
    private static readonly IPen MarkOuter = new Pen(Brushes.Black, 3);
    private static readonly IPen MarkInner = new Pen(Brushes.White, 1.5);

    public ChannelSlider()
    {
        Height = 20;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width - Pad * 2;
        if (w <= 0) return;
        var track = new Rect(Pad, (Bounds.Height - 10) / 2, w, 10);

        // Small checkerboard so alpha gradients read correctly.
        for (var x = 0; x * 5 < track.Width; x++)
        for (var y = 0; y < 2; y++)
            ctx.FillRectangle((x + y) % 2 == 0 ? Light : Dark,
                new Rect(track.X + x * 5, track.Y + y * 5, Math.Min(5, track.Width - x * 5), 5));

        var grad = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops = { new GradientStop(StartColor, 0), new GradientStop(EndColor, 1) },
        };
        ctx.DrawRectangle(grad, Edge, track);

        var mx = Math.Round(Pad + w * Value / 255.0) + 0.5;
        var top = new Point(mx, 1);
        var bottom = new Point(mx, Bounds.Height - 1);
        ctx.DrawLine(MarkOuter, top, bottom);
        ctx.DrawLine(MarkInner, top, bottom);
    }

    private void SetFromX(double x) => Value = (x - Pad) / Math.Max(1, Bounds.Width - Pad * 2) * 255.0;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        e.Pointer.Capture(this);
        SetFromX(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) SetFromX(e.GetPosition(this).X);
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
        Value += e.Delta.Y > 0 ? 1 : -1;
        e.Handled = true;
    }
}
