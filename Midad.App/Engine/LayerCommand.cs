namespace Midad.Engine;

/// <summary>An undo step that changes the layer tree (add, delete, move, duplicate, merge).</summary>
public sealed class LayerCommand(string name, Action undo, Action redo) : IUndoCommand
{
    public string Name { get; } = name;
    public void Undo() => undo();
    public void Redo() => redo();
}

/// <summary>Several undo steps done and undone as one.</summary>
public sealed class CompositeCommand(string name, IReadOnlyList<IUndoCommand> parts) : IUndoCommand
{
    public string Name { get; } = name;
    public void Undo() { for (var i = parts.Count - 1; i >= 0; i--) parts[i].Undo(); }
    public void Redo() { foreach (var p in parts) p.Redo(); }
}
