using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Midad.Engine;
using Midad.Models;

namespace Midad.ViewModels;

/// <summary>One row of the History panel.</summary>
public sealed class HistoryEntry(int index, string name, bool undone, bool current)
{
    public int Index { get; } = index;
    public string Name { get; } = name;
    /// <summary>Undone steps are shown greyed out below the current one (like Paint.NET).</summary>
    public bool IsUndone { get; } = undone;
    public bool IsCurrent { get; } = current;
    public double TextOpacity => IsUndone ? 0.45 : 1;

    /// <summary>Icon for the step, like Paint.NET's History window.</summary>
    public Avalonia.Media.Geometry Icon => IconFor(Name);

    public static Avalonia.Media.Geometry IconFor(string name) => name switch
    {
        "Open Map" => Icons.Open,
        "New Map" => Icons.New,
        _ when name.StartsWith("Brush") => Icons.Brush,
        _ when name.StartsWith("Eraser") || name == "Erase Selection" => Icons.Eraser,
        _ when name.Contains("Fill") => Icons.Bucket,
        _ when name.StartsWith("Magic Wand") => Icons.Wand,
        _ when name.StartsWith("Lasso") => Icons.Lasso,
        _ when name.StartsWith("Line") || name.StartsWith("Pin") => Icons.Curve,
        _ when name == "Deselect" => Icons.Deselect,
        _ when name.StartsWith("Select") => Icons.SelA,
        _ when name == "Merge Layer Down" => Icons.MergeDown,
        _ when name == "Move Layer Up" => Icons.MoveUp,
        _ when name.StartsWith("Move Layer") => Icons.MoveDown,
        _ when name.StartsWith("Delete") => Icons.Delete,
        _ when name.StartsWith("Duplicate") => Icons.Copy,
        _ when name == "Clone Era" => Icons.CloneEra,
        _ when name == "New Era" => Icons.NewEra,
        _ when name.Contains("Layer") => Icons.NewLayer,
        _ when name.Contains("Group") => Icons.Layer,
        _ => Icons.History,
    };
}

/// <summary>
/// The History panel (Paint.NET style): every step from the opened map to now, then the undone
/// steps greyed out. Clicking a step undoes or redoes until the map is at that step.
/// Also: collapsible side panels and full screen.
/// </summary>
public partial class MainWindowViewModel
{
    public ObservableCollection<HistoryEntry> HistoryItems { get; } = new();
    [ObservableProperty] private HistoryEntry? _currentHistory;

    private UndoHistory? _watchedHistory;

    private void WatchHistory()
    {
        if (_watchedHistory != null) { _watchedHistory.Changed -= RefreshHistory; _watchedHistory.Changed -= RefreshNations; _watchedHistory.Changed -= RefreshFlagUpdates; }
        _watchedHistory = Document.History;
        _watchedHistory.Changed += RefreshHistory;
        _watchedHistory.Changed += RefreshNations;
        _watchedHistory.Changed += RefreshFlagUpdates;
        _nationThumbs.Clear();
        RefreshNations();
        RefreshFlagUpdates();
        RefreshHistory();
    }

    private void RefreshHistory()
    {
        var done = Document.History.Done;
        var undone = Document.History.Undone;
        HistoryItems.Clear();
        HistoryItems.Add(new HistoryEntry(0, FilePath != null || _importedName != null ? "Open Map" : "New Map", false, done.Count == 0));
        for (var i = 0; i < done.Count; i++) HistoryItems.Add(new HistoryEntry(i + 1, done[i].Name, false, i == done.Count - 1));
        for (var i = 0; i < undone.Count; i++) HistoryItems.Add(new HistoryEntry(done.Count + 1 + i, undone[i].Name, true, false));
        CurrentHistory = HistoryItems[done.Count];
    }

    /// <summary>Undo or redo until the map is at the given History step.</summary>
    public void JumpToHistory(HistoryEntry? target)
    {
        if (target == null || IsBusy) return;
        var current = Document.History.Done.Count;
        var guard = 0;
        while (current > target.Index && guard++ < 200) { Undo(); var now = Document.History.Done.Count; if (now == current) break; current = now; }
        while (current < target.Index && guard++ < 200) { Redo(); var now = Document.History.Done.Count; if (now == current) break; current = now; }
        StatusMessage = $"History: {target.Name}";
    }

    [RelayCommand] private void UndoAll() => JumpToHistory(HistoryItems.FirstOrDefault());
    [RelayCommand] private void RedoAll() => JumpToHistory(HistoryItems.LastOrDefault());

    // ---------------- Panels / full screen ----------------

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ToolsPanelCollapsed))] private bool _showToolsPanel = true;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LayersPanelCollapsed))] private bool _showLayersPanel = true;
    public bool ToolsPanelCollapsed => !ShowToolsPanel;
    public bool LayersPanelCollapsed => !ShowLayersPanel;

    [RelayCommand] private void ToggleToolsPanel() => ShowToolsPanel = !ShowToolsPanel;
    [RelayCommand] private void ToggleLayersPanel() => ShowLayersPanel = !ShowLayersPanel;
}
