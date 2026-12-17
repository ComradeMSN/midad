using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;

namespace Midad.ViewModels;

/// <summary>
/// Per the user: brush, eraser and line sizes and the extra Border-Lock colours are remembered in
/// each map, so they come back when the map is opened again.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>Colours the user added to Border-Lock (shown as chips next to the option).</summary>
    public ObservableCollection<SwatchItem> LockColors { get; } = new();

    partial void OnBrushSizeChanged(double value) => Document.Settings.BrushSize = value;
    partial void OnEraserSizeChanged(double value) => Document.Settings.EraserSize = value;

    /// <summary>Takes the saved sizes and lock colours of a freshly opened map.</summary>
    private void ApplyMapSettings(CanvasDocument doc)
    {
        var s = doc.Settings;
        var (b, e, l) = (s.BrushSize, s.EraserSize, s.LineSize);
        if (b is { } bs) BrushSize = bs; else s.BrushSize = BrushSize;
        if (e is { } es) EraserSize = es; else s.EraserSize = EraserSize;
        if (l is { } ls) LineSize = ls; else s.LineSize = LineSize;
        ApplyFlagSettings(doc);
        LockColors.Clear();
        foreach (var hex in s.LockColors)
            if (Color.TryParse(hex, out var c)) LockColors.Add(new SwatchItem("Border-Lock colour (right-click to remove)", c));
        SyncLockColors();
    }

    private void SyncLockColors()
    {
        Engine.BorderLock.SetCustom(LockColors.Select(c => 0xFF000000u | ((uint)c.Color.R << 16) | ((uint)c.Color.G << 8) | c.Color.B));
        Document.Settings.LockColors = LockColors.Select(c => $"#{c.Color.R:X2}{c.Color.G:X2}{c.Color.B:X2}").ToList();
    }

    private bool _pickForLock;

    /// <summary>
    /// Border-Lock "+" (per the user): switches to the Color Picker; the next colour clicked on the
    /// map is added to Border-Lock and the previous tool comes back. Esc or another tool cancels.
    /// </summary>
    [RelayCommand]
    private void AddLockColor()
    {
        _pickForLock = true;
        SelectToolByKey("K");
        _pickForLock = true;
        StatusMessage = "Click a colour on the map to add it to Border-Lock (Esc to cancel)";
    }

    public void AddLockColorValue(Color c)
    {
        if (LockColors.Any(x => x.Color.R == c.R && x.Color.G == c.G && x.Color.B == c.B))
        {
            StatusMessage = "That colour is already locked";
            return;
        }
        LockColors.Add(new SwatchItem("Border-Lock colour (right-click to remove)", Color.FromRgb(c.R, c.G, c.B)));
        SyncLockColors();
        BorderLock = true;
        StatusMessage = $"Border-Lock now also protects #{c.R:X2}{c.G:X2}{c.B:X2}: fills and brushes will not paint over it";
        RequestLiveUpdate();
    }

    public void RemoveLockColor(SwatchItem item)
    {
        LockColors.Remove(item);
        SyncLockColors();
        StatusMessage = "Removed that colour from Border-Lock";
        RequestLiveUpdate();
    }
}
