using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Midad.Controls;

/// <summary>true = italic (undone History steps), false = normal.</summary>
public sealed class BoolToItalic : IValueConverter
{
    public static readonly BoolToItalic Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? FontStyle.Italic : FontStyle.Normal;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
