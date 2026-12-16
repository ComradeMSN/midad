using Avalonia.Media;

namespace Midad.Models;

public sealed class SwatchItem
{
    public SwatchItem(string name, Color color)
    {
        Name = name;
        Color = color;
        Brush = new SolidColorBrush(color);
    }

    public string Name { get; }
    public Color Color { get; }
    public IBrush Brush { get; }
    public string Tip => $"{Name}  #{Color.R:X2}{Color.G:X2}{Color.B:X2}";
}
