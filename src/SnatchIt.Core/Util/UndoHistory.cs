namespace SnatchIt.Core.Util;

/// <summary>
/// Snapshot-based undo/redo. The caller records the state *before* each change.
/// Snapshots are immutable values (e.g. annotation JSON plus a reference to the base image),
/// which keeps every editor operation undoable without per-command inverse logic.
/// </summary>
public sealed class UndoHistory<T>
{
    private readonly LinkedList<(T State, string Label)> _undo = new();
    private readonly Stack<(T State, string Label)> _redo = new();

    public UndoHistory(int capacity = 100) { Capacity = Math.Max(1, capacity); }

    public int Capacity { get; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoLabel => _undo.Last?.Value.Label;
    public string? RedoLabel => _redo.Count > 0 ? _redo.Peek().Label : null;
    public int UndoCount => _undo.Count;

    public event EventHandler? Changed;

    /// <summary>Records the state before a change. Clears the redo stack.</summary>
    public void Record(T stateBefore, string label)
    {
        _undo.AddLast((stateBefore, label));
        while (_undo.Count > Capacity) _undo.RemoveFirst();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Returns the state to restore; <paramref name="current"/> moves to the redo stack.</summary>
    public T Undo(T current)
    {
        if (_undo.Last is null) throw new InvalidOperationException("Nothing to undo.");
        var (state, label) = _undo.Last.Value;
        _undo.RemoveLast();
        _redo.Push((current, label));
        Changed?.Invoke(this, EventArgs.Empty);
        return state;
    }

    public T Redo(T current)
    {
        if (_redo.Count == 0) throw new InvalidOperationException("Nothing to redo.");
        var (state, label) = _redo.Pop();
        _undo.AddLast((current, label));
        Changed?.Invoke(this, EventArgs.Empty);
        return state;
    }

    /// <summary>Drops the most recent record without restoring it (for a change that was abandoned, e.g. an empty new text box).</summary>
    public bool DiscardLast()
    {
        if (_undo.Last is null) return false;
        _undo.RemoveLast();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
