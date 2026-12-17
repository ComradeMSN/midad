namespace Midad.Engine;

/// <summary>
/// Collects the original bytes of every 512x512 tile touched during one edit (a stroke or a fill),
/// before the first pixel of that tile changes.
/// </summary>
public sealed class TileEditSession(TileBuffer buffer)
{
    private readonly Dictionary<(int tx, int ty), byte[]?> _before = new();

    public TileBuffer Buffer { get; } = buffer;
    public IReadOnlyCollection<(int tx, int ty)> Touched => _before.Keys;

    /// <summary>Snapshot the tile if this is the first time the edit touches it.</summary>
    public void Touch(int tx, int ty)
    {
        Also?.Touch(tx, ty);
        if (!_before.ContainsKey((tx, ty))) _before[(tx, ty)] = Buffer.CopyTileBytes(tx, ty);
    }

    /// <summary>A second session that records the same tiles (one undo step of a longer edit, like a move).</summary>
    public TileEditSession? Also { get; set; }

    /// <summary>Original bytes of a touched tile (null when the tile did not exist before).</summary>
    public byte[]? Before(int tx, int ty) => _before.TryGetValue((tx, ty), out var b) ? b : null;

    /// <summary>Freeze the edit into an undoable command. Returns null if nothing actually changed.</summary>
    public TileDiffCommand? Commit(string name)
    {
        Buffer.CompactTiles(_before.Keys.ToList());
        var diffs = new Dictionary<(int tx, int ty), (byte[]? before, byte[]? after)>();
        foreach (var (key, before) in _before)
        {
            var after = Buffer.CopyTileBytes(key.tx, key.ty);
            if (before == null && after == null) continue;
            if (before != null && after != null && before.AsSpan().SequenceEqual(after)) continue;
            diffs[key] = (before, after);
        }
        return diffs.Count == 0 ? null : new TileDiffCommand(name, Buffer, diffs);
    }
}

/// <summary>One undo step of any kind (pixels, selection).</summary>
public interface IUndoCommand
{
    string Name { get; }
    void Undo();
    void Redo();
}

/// <summary>A selection change: Ctrl+Z brings back the previous selection (like Paint.NET).</summary>
public sealed class SelectionCommand(string name, SelectionMask? before, SelectionMask? after, Action<SelectionMask?> apply) : IUndoCommand
{
    public string Name { get; } = name;
    public void Undo() => apply(before);
    public void Redo() => apply(after);
}

/// <summary>One undo step: the before and after bytes of only the tiles that changed.</summary>
public sealed class TileDiffCommand(string name, TileBuffer buffer, Dictionary<(int tx, int ty), (byte[]? before, byte[]? after)> diffs) : IUndoCommand
{
    public string Name { get; } = name;
    public int TileCount => diffs.Count;

    public void Undo()
    {
        foreach (var (key, d) in diffs) buffer.RestoreTile(key.tx, key.ty, d.before);
    }

    public void Redo()
    {
        foreach (var (key, d) in diffs) buffer.RestoreTile(key.tx, key.ty, d.after);
    }
}

/// <summary>Linear undo / redo stack, capped at 50 steps.</summary>
public sealed class UndoHistory
{
    public const int MaxSteps = 50;
    private readonly LinkedList<IUndoCommand> _undo = new();
    private readonly Stack<IUndoCommand> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public IUndoCommand? NextRedo => _redo.TryPeek(out var c) ? c : null;

    /// <summary>The step Ctrl+Z would undo next.</summary>
    public IUndoCommand? Last => _undo.Last?.Value;

    /// <summary>Steps that are done, oldest first.</summary>
    public IReadOnlyList<IUndoCommand> Done => _undo.ToList();
    /// <summary>Steps that were undone, the next one to redo first.</summary>
    public IReadOnlyList<IUndoCommand> Undone => _redo.ToList();

    /// <summary>Raised after any push, undo or redo (for the History panel).</summary>
    public event Action? Changed;

    /// <summary>True while an undo / redo runs (changes it makes are not new steps).</summary>
    public bool IsApplying { get; private set; }

    /// <summary>Raised before a step is pushed (lets pending layer-property changes fold into it).</summary>
    public event Action<IUndoCommand>? Pushing;

    public void Push(IUndoCommand cmd)
    {
        Pushing?.Invoke(cmd);
        _undo.AddLast(cmd);
        if (_undo.Count > MaxSteps) _undo.RemoveFirst();
        _redo.Clear();
        Changed?.Invoke();
    }

    /// <summary>Swaps the newest step for an updated one (a move dragged again), without running either.</summary>
    public void ReplaceLast(IUndoCommand old, IUndoCommand cmd)
    {
        if (_undo.Last?.Value != old) { Push(cmd); return; }
        _undo.Last.Value = cmd;
        Changed?.Invoke();
    }

    public IUndoCommand? Undo()
    {
        if (_undo.Last is not { } node) return null;
        _undo.RemoveLast();
        IsApplying = true;
        try { node.Value.Undo(); } finally { IsApplying = false; }
        _redo.Push(node.Value);
        Changed?.Invoke();
        return node.Value;
    }

    public IUndoCommand? Redo()
    {
        if (!_redo.TryPop(out var cmd)) return null;
        IsApplying = true;
        try { cmd.Redo(); } finally { IsApplying = false; }
        _undo.AddLast(cmd);
        Changed?.Invoke();
        return cmd;
    }
}
