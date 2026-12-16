using Avalonia.Media;

namespace Midad.Models;

public enum ToolKind { Brush, Eraser, Bucket, Wand, Lasso, Picker, Line, Move, Text, Flag }

public sealed record ToolItem(ToolKind Kind, string Name, string Key, Geometry Icon)
{
    public string Tip => $"{Name} ({Key})";
}
