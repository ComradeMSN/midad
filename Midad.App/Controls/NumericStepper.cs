using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Midad.Models;

namespace Midad.Controls;

/// <summary>
/// Compact numeric box with vector up/down repeat buttons, mouse-wheel stepping,
/// and Enter / focus-loss commit. MinWidth/MinHeight are forced to 0 so it fits
/// narrow grid columns under Fluent2Theme.
/// </summary>
public class NumericStepper : UserControl
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<NumericStepper, double>(nameof(Value), 1, defaultBindingMode: BindingMode.TwoWay,
            coerce: (o, v) => ((NumericStepper)o).Clamp(v));
    public static readonly StyledProperty<double> MinimumProperty =
        AvaloniaProperty.Register<NumericStepper, double>(nameof(Minimum), 0);
    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<NumericStepper, double>(nameof(Maximum), 100);
    public static readonly StyledProperty<double> IncrementProperty =
        AvaloniaProperty.Register<NumericStepper, double>(nameof(Increment), 1);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Increment { get => GetValue(IncrementProperty); set => SetValue(IncrementProperty, value); }

    private readonly TextBox _box;

    public NumericStepper()
    {
        Height = 22;
        MinWidth = 0;
        MinHeight = 0;

        _box = new TextBox
        {
            MinWidth = 0,
            MinHeight = 0,
            Height = 22,
            Padding = new Thickness(4, 0, 2, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontSize = 12,
        };
        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key == Key.Up) { Step(1); e.Handled = true; }
            else if (e.Key == Key.Down) { Step(-1); e.Handled = true; }
        };
        _box.LostFocus += (_, _) => Commit();

        var up = MakeArrow(Icons.TriUp, 1);
        var down = MakeArrow(Icons.TriDown, -1);
        var arrows = new Grid { RowDefinitions = new RowDefinitions("*,*"), Width = 14 };
        Grid.SetRow(down, 1);
        arrows.Children.Add(up);
        arrows.Children.Add(down);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(arrows, 1);
        grid.Children.Add(_box);
        grid.Children.Add(arrows);

        Content = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#1A1A1A")),
            BorderBrush = new SolidColorBrush(Color.Parse("#3D3D3D")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Child = grid,
        };

        PointerWheelChanged += (_, e) =>
        {
            Step(e.Delta.Y > 0 ? 1 : -1);
            e.Handled = true;
        };
        UpdateText();
    }

    private RepeatButton MakeArrow(Geometry g, int dir)
    {
        var b = new RepeatButton
        {
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Width = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Focusable = false,
            Delay = 350,
            Interval = 60,
            Content = new Avalonia.Controls.Shapes.Path { Data = g, Fill = new SolidColorBrush(Color.Parse("#BEBEBE")), Width = 8, Height = 4, Stretch = Stretch.None },
        };
        b.Click += (_, _) => Step(dir);
        return b;
    }

    private double Clamp(double v) => Math.Clamp(v, Minimum, Math.Max(Minimum, Maximum));

    private void Step(int dir) => Value = Clamp(Value + dir * Increment);

    private void Commit()
    {
        if (double.TryParse(_box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            Value = Clamp(v);
        UpdateText();
    }

    private void UpdateText() => _box.Text = Value.ToString("0.##", CultureInfo.InvariantCulture);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty) UpdateText();
        else if (change.Property == MinimumProperty || change.Property == MaximumProperty) CoerceValue(ValueProperty);
    }
}
