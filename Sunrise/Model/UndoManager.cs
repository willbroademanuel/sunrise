namespace Sunrise.Model;

/// <summary>
/// Snapshot-based undo/redo of the project's edits. Call Checkpoint() BEFORE each change.
/// Rapid changes with the same key (slider drags, timeline drags) merge into one undo step.
/// </summary>
public sealed class UndoManager
{
    readonly Func<string> _capture;
    readonly Action<string> _restore;
    readonly Stack<string> _undo = new(), _redo = new();
    string? _lastKey;
    DateTime _lastTime;
    const int Limit = 200;

    public event Action? Changed;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public UndoManager(Func<string> capture, Action<string> restore)
    {
        _capture = capture;
        _restore = restore;
    }

    public void Checkpoint(string key = "")
    {
        var now = DateTime.UtcNow;
        if (key.Length > 0 && key == _lastKey && (now - _lastTime).TotalSeconds < 1.5)
        {
            _lastTime = now;
            return;
        }
        _undo.Push(_capture());
        if (_undo.Count > Limit)
        {
            var keep = _undo.Take(Limit).Reverse().ToList();
            _undo.Clear();
            foreach (var k in keep) _undo.Push(k);
        }
        _redo.Clear();
        _lastKey = key;
        _lastTime = now;
        Changed?.Invoke();
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        _redo.Push(_capture());
        _restore(_undo.Pop());
        _lastKey = null;
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        _undo.Push(_capture());
        _restore(_redo.Pop());
        _lastKey = null;
        Changed?.Invoke();
        return true;
    }
}
