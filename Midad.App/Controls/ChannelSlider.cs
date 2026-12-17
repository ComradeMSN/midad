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
            coerce: (o, v) => Math.Clamp(Math.Round(v), 0, ((ChannelSlider)o).Maximum));
    /// <summary>Top of the range: 255 for R G B A, 360 for hue, 100 for saturation and brightness.</summary>
    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<ChannelSlider, double>(nameof(Maximum), 255);
    /// <summary>Draw the track as the colour spectrum (hue bar) instead of StartColor to EndColor.</summary>
    public static readonly StyledProperty<bool> RainbowProperty =
        AvaloniaProperty.Register<ChannelSlider, bool>(nameof(Rainbow));
    public static readonly StyledProperty<Color> StartColorProperty =
        AvaloniaProperty.Register<ChannelSlider, Color>(nameof(StartColor), Colors.Black);
    public static readonly StyledProperty<Color> EndColorProperty =
        AvaloniaProperty.Register<ChannelSlider, Color>(nameof(EndColor), Colors.White);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Color StartColor { get => GetValue(StartColorProperty); set => SetValue(StartColorProperty, value); }
    public Color EndColor { get => GetValue(EndColorProperty); set => SetValue(EndColorProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public bool Rainbow { get => GetValue(RainbowProperty); set => SetValue(RainbowProperty, value); }

    static ChannelSlider() => AffectsRender<ChannelSlider>(ValueProperty, StartColorProperty, EndColorProperty, RainbowProperty, MaximumProperty);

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
        };
        if (Rainbow)
            foreach (var (c, at) in new[] { ("#FF0000", 0.0), ("#FFFF00", 1 / 6.0), ("#00FF00", 2 / 6.0), ("#00FFFF", 3 / 6.0), ("#0000FF", 4 / 6.0), ("#FF00FF", 5 / 6.0), ("#FF0000", 1.0) })
                grad.GradientStops.Add(new GradientStop(Color.Parse(c), at));
        else
        {
            grad.GradientStops.Add(new GradientStop(StartColor, 0));
            grad.GradientStops.Add(new GradientStop(EndColor, 1));
        }
        ctx.DrawRectangle(grad, Edge, track);

        var mx = Math.Round(Pad + w * Value / Maximum) + 0.5;
        var top = new Point(mx, 1);
        var bottom = new Point(mx, Bounds.Height - 1);
        ctx.DrawLine(MarkOuter, top, bottom);
        ctx.DrawLine(MarkInner, top, bottom);
    }

    private void SetFromX(double x) => Value = (x - Pad) / Math.Max(1, Bounds.Width - Pad * 2) * Maximum;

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
