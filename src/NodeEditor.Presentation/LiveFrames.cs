using NodeEditor.Core.Graph;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using NodeEditor.Media.Probing;

namespace NodeEditor.Presentation;

public enum FramePhase { Message, Reading, Ready }

/// <summary>A picture of what is plugged into a node, as PNG bytes (or a note saying why there is none).</summary>
public sealed record FrameState(FramePhase Phase, byte[]? Png, int Width, int Height, double Time, string Message)
{
    public static FrameState Note(string message) => new(FramePhase.Message, null, 0, 0, 0, message);
    public static readonly FrameState Reading = new(FramePhase.Reading, null, 0, 0, 0, "Getting a picture…");
}

/// <summary>
/// Gets one picture for every node that shows a rectangle picker (Crop, Delogo, Drawbox, Pad) and keeps it current: a moment after any change the
/// node's input is planned like a preview and one frame at the node's chosen time is written out by FFmpeg. The same picture is reused until
/// what is plugged in (or the time) changes. Studio mode only: it needs FFmpeg and the file here.
/// </summary>
public sealed class LiveFrames : IDisposable
{
    private static readonly Lazy<CompilerRegistry> Registry = new(() => StandardCompilers.RegisterAll(new CompilerRegistry()));

    private readonly CanvasViewModel _canvas;
    private readonly BackgroundMediaInfo _media;
    private readonly Func<string?> _ffmpegPath;
    private readonly Dictionary<string, FrameState> _cache = new();
    private readonly HashSet<Guid> _pinned = new();
    private readonly HashSet<Guid> _pinnedOut = new();
    private CancellationTokenSource? _debounce, _work;
    private int _generation;
    private bool _disposed;

    public LiveFrames(CanvasViewModel canvas, BackgroundMediaInfo media, Func<string?> ffmpegPath)
    {
        _canvas = canvas; _media = media; _ffmpegPath = ffmpegPath;
    }

    public Action<Action> UiInvoke { get; set; } = a => a();
    public int DebounceMilliseconds { get; set; } = 400;
    /// <summary>How long to wait after a change while an editor with a live preview of the node's result is open (the picture should follow a drag).</summary>
    public int LiveDebounceMilliseconds { get; set; } = 60;
    public bool IsBusy { get; private set; }

    /// <summary>Raised on the UI thread when a node's picture changed (tests wait on it).</summary>
    public event Action? Changed;

    private IEnumerable<NodeViewModel> Wanted() => _canvas.Nodes.Where(n => n.HasRegion || (_pinned.Contains(n.Id) && (n.Region is not null || n.Graph is not null)));

    /// <summary>The big editor wants the picture even when the node is collapsed.</summary>
    public void Pin(NodeViewModel node) { _pinned.Add(node.Id); Schedule(); }
    public void Unpin(NodeViewModel node) { _pinned.Remove(node.Id); _pinnedOut.Remove(node.Id); Schedule(); }

    /// <summary>Like <see cref="Pin"/>, and also makes the picture the node itself produces (the "after" of a Curves node), following changes quickly.</summary>
    public void PinWithResult(NodeViewModel node) { _pinned.Add(node.Id); _pinnedOut.Add(node.Id); Schedule(); }

    /// <summary>Chooses which moment of what is plugged in the node shows.</summary>
    public void SetTime(NodeViewModel node, double seconds)
    {
        seconds = Math.Max(0, seconds);
        if (Math.Abs(node.RegionTime - seconds) < 1e-6) return;
        node.RegionTime = seconds;
        Schedule();
    }

    /// <summary>Call after every change to the graph.</summary>
    public void Schedule()
    {
        if (_disposed) return;
        _debounce?.Cancel();
        if (!Wanted().Any()) { Stop(); ClearOthers(); return; }
        var cts = _debounce = new CancellationTokenSource();
        _ = Task.Delay(_pinnedOut.Count > 0 ? LiveDebounceMilliseconds : DebounceMilliseconds, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            UiInvoke(() => { if (!cts.IsCancellationRequested && !_disposed) _ = RefreshAsync(); });
        });
    }

    private void Stop() { try { _work?.Cancel(); } catch (ObjectDisposedException) { } }

    private void ClearOthers()
    {
        foreach (var n in _canvas.Nodes.Where(n => n.Frame is not null && !n.HasRegion && !_pinned.Contains(n.Id))) n.SetFrame(null);
        foreach (var n in _canvas.Nodes.Where(n => n.OutFrame is not null && !_pinnedOut.Contains(n.Id))) n.SetOutFrame(null);
    }

    public async Task RefreshAsync()
    {
        var generation = ++_generation;
        Stop();
        var cts = _work = new CancellationTokenSource();
        var ct = cts.Token;
        ClearOthers();
        var nodes = Wanted().ToList();
        if (nodes.Count == 0) return;

        if (_canvas.Mode != WorkflowMode.Local)
        {
            foreach (var n in nodes) { var note = FrameState.Note("The picture is shown in Studio mode, where FFmpeg runs on this computer."); Show(n, note); if (_pinnedOut.Contains(n.Id)) ShowOut(n, note); }
            return;
        }
        var ffmpeg = _ffmpegPath() ?? FfmpegTools.FindFfmpeg();
        if (ffmpeg is null)
        {
            foreach (var n in nodes) { var note = FrameState.Note("FFmpeg was not found, so no picture."); Show(n, note); if (_pinnedOut.Contains(n.Id)) ShowOut(n, note); }
            return;
        }

        try
        {
            IsBusy = true;
            var wf = _canvas.Workflow;
            var paths = wf.Nodes.Where(n => n.TypeId == "media.input")
                .Select(n => _canvas.Catalog.Settings(wf, n).OptionalString("path")).OfType<string>().Where(File.Exists);
            await _media.EnsureAllAsync(paths).ConfigureAwait(true);
            if (ct.IsCancellationRequested || generation != _generation) return;

            var todo = new List<(NodeViewModel Node, LiveGraph Graph, string Key, double Time, bool Result)>();
            foreach (var n in nodes)
            {
                var plan = Plan(n);
                if (plan.Problem is not null && plan.Live is null) { Show(n, FrameState.Note(Short(plan.Problem))); continue; }
                if (plan.Live is not { Video: not null } graph || plan.Signature is null) { Show(n, FrameState.Note("There is no picture here.")); continue; }
                var time = n.RegionTime;
                if (_canvas.InputFormat(n)?.Duration is { } length && time > length) time = Math.Max(0, length - 0.05);
                var key = plan.Signature + "@" + time.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                if (_cache.TryGetValue(key, out var known)) Show(n, known);
                else
                {
                    todo.Add((n, graph, key, time, false));
                    Show(n, n.Frame is { Phase: FramePhase.Ready } ? n.Frame : FrameState.Reading);      // keep the old picture while the new one is made
                }
                if (_pinnedOut.Contains(n.Id))
                {
                    var made = Plan(n, result: true);
                    if (made.Live is { Video: not null } outGraph && made.Signature is not null)
                    {
                        var outKey = made.Signature + "@" + time.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "|out";
                        if (_cache.TryGetValue(outKey, out var knownOut)) ShowOut(n, knownOut);
                        else { todo.Add((n, outGraph, outKey, time, true)); ShowOut(n, n.OutFrame is { Phase: FramePhase.Ready } ? n.OutFrame : FrameState.Reading); }
                    }
                    else ShowOut(n, FrameState.Note(Short(made.Problem ?? "There is no picture here.")));
                }
            }

            foreach (var (node, graph, key, time, result) in todo)
            {
                if (ct.IsCancellationRequested || generation != _generation) return;
                try
                {
                    var png = await FrameGrab.ReadAsync(ffmpeg, graph, time, ct).ConfigureAwait(true);
                    if (ct.IsCancellationRequested || generation != _generation) return;
                    var size = FrameGrab.Size(png) ?? (0, 0);
                    var state = new FrameState(FramePhase.Ready, png, size.Item1, size.Item2, time, "");
                    if (_cache.Count > 24) _cache.Clear();
                    _cache[key] = state;
                    if (result) ShowOut(node, state); else Show(node, state);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { if (result) ShowOut(node, FrameState.Note(Short(ex.Message))); else Show(node, FrameState.Note(Short(ex.Message))); }
            }
        }
        finally { if (generation == _generation) IsBusy = false; }
    }

    private PreviewPlan Plan(NodeViewModel node, bool result = false)
    {
        var wf = _canvas.Workflow;
        if (result)
        {
            var port = node.Definition!.GetOutputs(_canvas.Catalog.Settings(node.Node)).FirstOrDefault(p => !p.IsValue);
            if (port is null) return new PreviewPlan { Problem = "This node has no picture to show." };
            return PreviewCompiler.Plan(wf, _canvas.Catalog, Registry.Value, new PreviewRequest
            {
                NodeId = node.Id, PortId = port.Id, Quality = PreviewQuality.Full, Media = _media, Capabilities = _canvas.Environment.Capabilities,
            });
        }
        var link = wf.IncomingTo(node.Id).FirstOrDefault(c => node.Definition!.GetInputs(_canvas.Catalog.Settings(node.Node)).Any(p => p.Id == c.ToPort && !p.IsValue));
        if (link is null) return new PreviewPlan { Problem = "Connect a video to see its picture." };
        return PreviewCompiler.Plan(wf, _canvas.Catalog, Registry.Value, new PreviewRequest
        {
            NodeId = link.FromNode, PortId = link.FromPort, Quality = PreviewQuality.Full, Media = _media, Capabilities = _canvas.Environment.Capabilities,
        });
    }

    private static string Short(string text)
    {
        text = text.Replace('\n', ' ').Trim();
        return text.Length > 90 ? text[..87] + "…" : text;
    }

    private void ShowOut(NodeViewModel node, FrameState state)
    {
        if (Equals(node.OutFrame, state)) return;
        node.SetOutFrame(state);
        _canvas.Redraw();
        Changed?.Invoke();
    }

    private void Show(NodeViewModel node, FrameState state)
    {
        if (Equals(node.Frame, state)) return;
        node.SetFrame(state);
        _canvas.Redraw();
        Changed?.Invoke();
    }

    public void Dispose() { _disposed = true; _debounce?.Cancel(); Stop(); }
}
