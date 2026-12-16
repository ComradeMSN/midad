using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;

namespace Midad.Controls;

/// <summary>
/// Binds a row of segmented RadioButtons to one int index: each button is checked when the
/// index equals its ConverterParameter, and checking it sets the index to that value.
/// </summary>
public sealed class IndexConverter : IValueConverter
{
    public static readonly IndexConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int i && int.TryParse(parameter?.ToString(), out var p) && i == p;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && int.TryParse(parameter?.ToString(), out var p) ? p : BindingOperations.DoNothing;
}
