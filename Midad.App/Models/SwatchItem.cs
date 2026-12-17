using Avalonia.Media;

namespace Midad.Models;

public sealed class SwatchItem
{
    public SwatchItem(string name, Color color, int key = 0)
    {
        Key = key;
        Name = name;
        Color = color;
        Brush = new SolidColorBrush(color);
    }

    public string Name { get; }
    public Color Color { get; }
    public IBrush Brush { get; }
    public int Key { get; }
    public string Tip => $"{Name}  #{Color.R:X2}{Color.G:X2}{Color.B:X2}" + (Key > 0 ? $"\nPress {Key % 10} to swap it with the paint colour (press again to swap back)" : "");
}
