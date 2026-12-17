using System.Reflection;
using Avalonia.Threading;
using Midad.Engine;
using Midad.Models;

namespace Midad.ViewModels;

/// <summary>
/// Per the user: every change to how the map looks is an undo step listed in History, including
/// showing / hiding a layer, opacity, blend mode, rename, lock, groups and switching eras.
/// Property changes made in one go (clicking an era also hides the others) become one step;
/// changes made while an explicit layer command is pushed belong to that command; dragging the
/// opacity bar is merged into one step.
/// </summary>
public partial class MainWindowViewModel
{
    private static readonly string[] TrackedProps =
    [
        nameof(LayerNode.IsVisible), nameof(LayerNode.Opacity), nameof(LayerNode.BlendMode), nameof(LayerNode.Name),
        nameof(LayerNode.IsLocked), nameof(LayerNode.Group), nameof(LayerNode.IsActiveEra), nameof(LayerNode.Role), nameof(LayerNode.Stripes),
    ];

    private readonly List<PropChange> _pendingProps = new();
    private readonly Dictionary<(LayerNode, string), object?> _oldValues = new();
    private bool _flushQueued;
    private CanvasDocument? _undoHookedDoc;

    private sealed record PropChange(LayerNode Node, string Prop, object? Old, object? New);

    /// <summary>One or more layer property changes as one undo step.</summary>
    private sealed class PropertyCommand(string name, List<PropChange> changes) : IUndoCommand
    {
        public string Name { get; } = name;
        public List<PropChange> Changes { get; } = changes;
        public DateTime At { get; set; } = DateTime.UtcNow;
        public void Undo() { for (var i = Changes.Count - 1; i >= 0; i--) Set(Changes[i].Node, Changes[i].Prop, Changes[i].Old); }
        public void Redo() { foreach (var c in Changes) Set(c.Node, c.Prop, c.New); }
    }

    private static object? Get(LayerNode n, string prop) => typeof(LayerNode).GetProperty(prop)!.GetValue(n);
    private static void Set(LayerNode n, string prop, object? v) => typeof(LayerNode).GetProperty(prop)!.SetValue(n, v);

    private void HookLayerUndo()
    {
        if (_undoHookedDoc != null)
        {
            _undoHookedDoc.NodeChanging -= OnNodeChangingUndo;
            _undoHookedDoc.NodeChanged -= OnNodeChangedUndo;
            _undoHookedDoc.History.Pushing -= OnHistoryPushing;
        }
        _undoHookedDoc = Document;
        _pendingProps.Clear();
        _oldValues.Clear();
        Document.NodeChanging += OnNodeChangingUndo;
        Document.NodeChanged += OnNodeChangedUndo;
        Document.History.Pushing += OnHistoryPushing;
    }

    /// <summary>Changes made in this UI tick (setting up a freshly opened map) are not History steps.</summary>
    public void IgnoreLayerChangesThisTick() => OnHistoryPushing(null!);

    private bool Recording => !Document.History.IsApplying && !_explicitCommandTick;
    private bool _explicitCommandTick;

    private void OnNodeChangingUndo(LayerNode n, string prop)
    {
        if (!Recording || Array.IndexOf(TrackedProps, prop) < 0) return;
        _oldValues.TryAdd((n, prop), Get(n, prop));
    }

    private void OnNodeChangedUndo(LayerNode n, string prop)
    {
        if (!_oldValues.Remove((n, prop), out var old)) return;
        var now = Get(n, prop);
        if (Equals(old, now)) return;
        _pendingProps.Add(new PropChange(n, prop, old, now));
        if (!_flushQueued)
        {
            _flushQueued = true;
            Dispatcher.UIThread.Post(FlushProps, DispatcherPriority.Background);
        }
    }

    /// <summary>An explicit command (new layer, group, clone, ...) already restores what it changed.</summary>
    private void OnHistoryPushing(IUndoCommand cmd)
    {
        if (cmd is PropertyCommand) return;
        if (Document.History.IsApplying) return;
        _pendingProps.Clear();
        _oldValues.Clear();
        _explicitCommandTick = true;
        if (!_flushQueued)
        {
            _flushQueued = true;
            Dispatcher.UIThread.Post(FlushProps, DispatcherPriority.Background);
        }
    }

    /// <summary>Turns the changes made since the last flush into one History step.</summary>
    public void FlushProps()
    {
        _flushQueued = false;
        _explicitCommandTick = false;
        if (_pendingProps.Count == 0) return;
        var changes = _pendingProps.ToList();
        _pendingProps.Clear();
        // Merge with the previous step when the same setting of the same layer keeps changing (dragging a bar).
        if (Document.History.Last is PropertyCommand last && !Document.History.CanRedo
            && (DateTime.UtcNow - last.At).TotalSeconds < 1.5
            && changes.Count == 1 && last.Changes.Count == 1
            && last.Changes[0].Node == changes[0].Node && last.Changes[0].Prop == changes[0].Prop
            && changes[0].Prop is nameof(LayerNode.Opacity) or nameof(LayerNode.Name))
        {
            last.Changes[0] = last.Changes[0] with { New = changes[0].New };
            last.At = DateTime.UtcNow;
            if (Equals(last.Changes[0].Old, last.Changes[0].New)) { /* back where it started: leave the step */ }
            return;
        }
        Document.History.Push(new PropertyCommand(StepName(changes), changes) { At = DateTime.UtcNow });
    }


    private static string StepName(List<PropChange> changes)
    {
        var era = changes.FirstOrDefault(c => c.Prop == nameof(LayerNode.IsActiveEra) && c.New is true);
        if (era != null) return $"Show Era {era.Node.Name}";
        var c = changes[0];
        return c.Prop switch
        {
            nameof(LayerNode.IsVisible) when changes.Count > 1 && changes.Count(x => x.New is true) == 1 && changes.Any(x => x.New is false)
                => $"Show Only {changes.First(x => x.New is true).Node.Name}",
            nameof(LayerNode.IsVisible) => (c.New is true ? "Show " : "Hide ") + c.Node.Name,
            nameof(LayerNode.Opacity) => $"Opacity {c.Node.Name}",
            nameof(LayerNode.BlendMode) => $"Mode {c.New}: {c.Node.Name}",
            nameof(LayerNode.Name) => $"Rename {c.Old} to {c.New}",
            nameof(LayerNode.IsLocked) => (c.New is true ? "Lock " : "Unlock ") + c.Node.Name,
            nameof(LayerNode.Group) => "Layer Group",
            _ => $"Layer Properties {c.Node.Name}",
        };
    }
}
