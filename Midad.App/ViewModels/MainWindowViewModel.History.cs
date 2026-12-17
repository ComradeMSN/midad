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
        if (_watchedHistory != null) _watchedHistory.Changed -= RefreshHistory;
        _watchedHistory = Document.History;
        _watchedHistory.Changed += RefreshHistory;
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
