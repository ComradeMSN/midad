using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Midad.Models;

public enum ToolKind { Brush, Eraser, Bucket, Wand, Lasso, Picker, Line, Move, Text, Flag }

public partial class ToolItem(ToolKind kind, string name, string key, Geometry icon) : ObservableObject
{
    public ToolKind Kind { get; } = kind;
    public string Name { get; } = name;
    public string Key { get; } = key;
    public Geometry Icon { get; } = icon;
    public string Tip => $"{Name} ({Key})";

    [ObservableProperty] private bool _isSelected;
}
