namespace NodeEditor.Presentation;

/// <summary>
/// What the big rectangle editor does to the node: everything done while it is open is one undo step. OK keeps it; Cancel puts the four
/// numbers back exactly as they were. It also owns the moment of the picture being looked at.
/// </summary>
public sealed class RegionEditorModel : IDisposable
{
    private readonly CanvasViewModel _canvas;
    private readonly IDisposable _group;
    private readonly int _undoAtStart;
    private bool _closed;

    public RegionEditorModel(CanvasViewModel canvas, NodeViewModel node)
    {
        _canvas = canvas; Node = node;
        _undoAtStart = canvas.Editor.UndoCount;
        _group = canvas.BeginRegion(node);
    }

    public NodeViewModel Node { get; }
    public bool Changed => _canvas.Editor.UndoCount > _undoAtStart;
    public void Commit() { if (_closed) return; _closed = true; _group.Dispose(); }

    public void Cancel()
    {
        if (_closed) return;
        _closed = true; _group.Dispose();
        if (_canvas.Editor.UndoCount > _undoAtStart) _canvas.Editor.Undo();
    }

    public void Dispose() => Commit();
}
