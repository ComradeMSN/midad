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
        if (!_before.ContainsKey((tx, ty))) _before[(tx, ty)] = Buffer.CopyTileBytes(tx, ty);
    }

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

/// <summary>One undo step: the before and after bytes of only the tiles that changed.</summary>
public sealed class TileDiffCommand(string name, TileBuffer buffer, Dictionary<(int tx, int ty), (byte[]? before, byte[]? after)> diffs)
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
    private readonly LinkedList<TileDiffCommand> _undo = new();
    private readonly Stack<TileDiffCommand> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Push(TileDiffCommand cmd)
    {
        _undo.AddLast(cmd);
        if (_undo.Count > MaxSteps) _undo.RemoveFirst();
        _redo.Clear();
    }

    public TileDiffCommand? Undo()
    {
        if (_undo.Last is not { } node) return null;
        _undo.RemoveLast();
        node.Value.Undo();
        _redo.Push(node.Value);
        return node.Value;
    }

    public TileDiffCommand? Redo()
    {
        if (!_redo.TryPop(out var cmd)) return null;
        cmd.Redo();
        _undo.AddLast(cmd);
        return cmd;
    }
}
