using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace Midad.Controls;

/// <summary>
/// Paint.NET style clickable / draggable 0..100 % bar with mouse-wheel stepping.
/// </summary>
public class PercentBar : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<PercentBar, double>(nameof(Value), 100, defaultBindingMode: BindingMode.TwoWay,
            coerce: (_, v) => Math.Clamp(Math.Round(v), 0, 100));

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    static PercentBar()
    {
        AffectsRender<PercentBar>(ValueProperty);
        FocusableProperty.OverrideDefaultValue<PercentBar>(true);
    }

    private static readonly IBrush Back = new SolidColorBrush(Color.Parse("#1A1A1A"));
    private static readonly IBrush Fill = new SolidColorBrush(Color.Parse("#3E6A96"));
    private static readonly IPen Edge = new Pen(new SolidColorBrush(Color.Parse("#3D3D3D")));
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#E6E6E6"));
    private bool _dragging;

    public PercentBar()
    {
        Height = 22;
        Width = 90;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public override void Render(DrawingContext ctx)
    {
        var r = new Rect(Bounds.Size).Deflate(0.5);
        ctx.DrawRectangle(Back, Edge, r, 2, 2);
        var w = Math.Max(0, (r.Width - 2) * Value / 100.0);
        if (w > 0) ctx.DrawRectangle(Fill, null, new Rect(r.X + 1, r.Y + 1, w, r.Height - 2), 1, 1);
        var ft = new FormattedText($"{Value:0}%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, 11.5, TextBrush);
        ctx.DrawText(ft, new Point((Bounds.Width - ft.Width) / 2, (Bounds.Height - ft.Height) / 2));
    }

    private void SetFromX(double x) => Value = Math.Clamp(x / Math.Max(1, Bounds.Width) * 100.0, 0, 100);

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
