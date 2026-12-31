using NodeEditor.Media;

namespace NodeEditor.Presentation;

/// <summary>
/// What the big Trim editor does, without any window: the kept range in seconds on the real length of what is plugged in, markers that land on
/// whole frames when the frame rate is known, nudging by frames, typed times, and a way back (Cancel puts the node exactly as it was; OK keeps
/// everything done in the editor as one undo step). The node follows every change at once, so the Viewer and the command update while you work.
/// </summary>
public sealed class TrimEditorModel : IDisposable
{
    private readonly CanvasViewModel _canvas;
    private readonly IDisposable _group;
    private readonly int _undoAtStart;
    private bool _closed;

    public TrimEditorModel(CanvasViewModel canvas, NodeViewModel node, TimecodeStyle style = TimecodeStyle.Milliseconds)
    {
        _canvas = canvas; Node = node; Style = style;
        var format = canvas.InputFormat(node);
        Fps = format?.Fps is > 0 ? format.Fps : null;
        Length = format?.Duration is > 0 ? format.Duration.Value : 0;
        _undoAtStart = canvas.Editor.UndoCount;
        _group = canvas.BeginRamp(node);
    }

    public NodeViewModel Node { get; }
    public TimecodeStyle Style { get; }
    /// <summary>The frame rate of what is plugged in, when known: markers then land on whole frames.</summary>
    public double? Fps { get; }
    /// <summary>How long what is plugged in is, in seconds (0 when it is not known, and then nothing can be edited here).</summary>
    public double Length { get; }
    public bool CanEdit => Length > 0 && State is { Enabled: true };
    public double FrameLength => Fps is > 0 ? 1 / Fps.Value : 0.001;
    public double MinimumKept => Math.Max(FrameLength, Length * 0.0005);
    public bool Changed => _canvas.Editor.UndoCount > _undoAtStart || _grouped;
    private bool _grouped;

    public event Action? Updated;

    public RampState? State => _canvas.RampOf(Node);
    public double Start => State is { } s ? s.Start * Length : 0;
    public double End => State is { } s ? s.End * Length : Length;
    public double Kept => Math.Max(0, End - Start);
    public bool StartLocked => State?.StartLocked == true;
    public bool EndLocked => State?.EndLocked == true;

    /// <summary>The nearest whole frame (or the millisecond when the rate is not known).</summary>
    public double Snap(double seconds) => Fps is > 0 ? Math.Round(seconds * Fps.Value) / Fps.Value : Math.Round(seconds, 3);

    public int FrameOf(double seconds) => Fps is > 0 ? (int)Math.Floor(seconds * Fps.Value + 1e-6) : 0;

    public string Format(double seconds) => TimeSpec.Format(seconds, Style, Fps);

    public bool TryParse(string? text, out double seconds) => TimeSpec.TryParseSeconds(text, Fps, out seconds);

    /// <summary>Moves a marker to a time (0 = start, 1 = end); it never passes the other one or leaves the clip. Returns where it landed.</summary>
    public double SetMarker(int marker, double seconds, bool snap = true)
    {
        if (!CanEdit) return marker == 0 ? Start : End;
        var (a, b) = (Start, End);
        if (snap) seconds = Snap(seconds);
        if (marker == 0) { if (StartLocked) return a; a = Math.Clamp(seconds, 0, Math.Max(0, b - MinimumKept)); }
        else { if (EndLocked) return b; b = Math.Clamp(seconds, Math.Min(Length, a + MinimumKept), Length); }
        _canvas.SetRamp(Node, a / Length, b / Length);
        _grouped = true;
        Updated?.Invoke();
        return marker == 0 ? a : b;
    }

    /// <summary>Moves a marker by whole frames (or milliseconds when the rate is not known).</summary>
    public double Nudge(int marker, int frames)
    {
        var now = marker == 0 ? Start : End;
        var moved = Fps is > 0 ? Math.Round(now * Fps.Value) + frames : Math.Round(now * 1000) + frames;
        return SetMarker(marker, Fps is > 0 ? moved / Fps.Value : moved / 1000.0, snap: false);
    }

    /// <summary>Keeps the whole clip.</summary>
    public void Reset()
    {
        if (!CanEdit) return;
        _canvas.SetRamp(Node, 0, 1); _grouped = true; Updated?.Invoke();
    }

    /// <summary>Applies a typed start or end time. False when the text is not a time.</summary>
    public bool TypeMarker(int marker, string? text)
    {
        if (!TryParse(text, out var seconds)) return false;
        SetMarker(marker, seconds);
        return true;
    }

    /// <summary>OK: everything done here becomes one undo step.</summary>
    public void Commit() { if (_closed) return; _closed = true; _group.Dispose(); }

    /// <summary>Cancel: the node is put back exactly as it was when the editor opened.</summary>
    public void Cancel()
    {
        if (_closed) return;
        _closed = true; _group.Dispose();
        if (_canvas.Editor.UndoCount > _undoAtStart) _canvas.Editor.Undo();
        _canvas.Redraw();
    }

    public void Dispose() => Commit();
}
