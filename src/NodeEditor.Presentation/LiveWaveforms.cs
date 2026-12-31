using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Ffmpeg;
using NodeEditor.Media.Probing;

namespace NodeEditor.Presentation;

public enum WavePhase { Reading, Ready, Message }

/// <summary>What a Trim node's ramp draws behind its markers: the sound's waveform, or a short line saying why there is none.</summary>
public sealed record WaveState(WavePhase Phase, Waveform? Wave, string Message)
{
    public static WaveState Note(string message) => new(WavePhase.Message, null, message);
    public static readonly WaveState Reading = new(WavePhase.Reading, null, "Reading the sound…");
}

/// <summary>
/// Reads the waveform of what is plugged into every Trim node that shows one (a clip or audio samples) and keeps it current: a moment after
/// any change the node's input is planned like a preview, its sound decoded in the background and the peaks handed to the node. Results for
/// the same sound are reused; a newer change cancels the reading in progress. Studio mode only: it needs FFmpeg and the file here.
/// </summary>
public sealed class LiveWaveforms : IDisposable
{
    private static readonly Lazy<CompilerRegistry> Registry = new(() => StandardCompilers.RegisterAll(new CompilerRegistry()));

    private readonly CanvasViewModel _canvas;
    private readonly BackgroundMediaInfo _media;
    private readonly Func<string?> _ffmpegPath;
    private readonly Dictionary<string, Waveform> _cache = new();
    private readonly Dictionary<Guid, string> _shownKey = new();
    private CancellationTokenSource? _debounce, _work;
    private int _generation;
    private bool _disposed;

    public LiveWaveforms(CanvasViewModel canvas, BackgroundMediaInfo media, Func<string?> ffmpegPath)
    {
        _canvas = canvas; _media = media; _ffmpegPath = ffmpegPath;
    }

    public Action<Action> UiInvoke { get; set; } = a => a();
    public int DebounceMilliseconds { get; set; } = 500;
    public bool IsBusy { get; private set; }

    /// <summary>Raised on the UI thread when a node's waveform changed (tests wait on it).</summary>
    public event Action? Changed;

    private readonly HashSet<Guid> _pinned = new();

    private IEnumerable<NodeViewModel> Wanted() => _canvas.Nodes.Where(n => (n.HasRamp && n.RampWave) || _pinned.Contains(n.Id));

    /// <summary>Asks for a node's waveform even though its ramp is not showing one (the big Trim editor needs it). Release it with <see cref="Unpin"/>.</summary>
    public void Pin(NodeViewModel node) { _pinned.Add(node.Id); Schedule(); }

    public void Unpin(NodeViewModel node) { _pinned.Remove(node.Id); Schedule(); }

    /// <summary>Call after every change to the graph.</summary>
    public void Schedule()
    {
        if (_disposed) return;
        _debounce?.Cancel();
        if (!Wanted().Any()) { Stop(); ClearOthers(); return; }
        var cts = _debounce = new CancellationTokenSource();
        _ = Task.Delay(DebounceMilliseconds, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            UiInvoke(() => { if (!cts.IsCancellationRequested && !_disposed) _ = RefreshAsync(); });
        });
    }

    private void Stop() { try { _work?.Cancel(); } catch (ObjectDisposedException) { } }

    private void ClearOthers()
    {
        foreach (var n in _canvas.Nodes.Where(n => n.Wave is not null && !(n.HasRamp && n.RampWave) && !_pinned.Contains(n.Id))) n.SetWave(null);
    }

    /// <summary>Reads whatever is out of date now. Returns when everything has settled (or a newer change took over).</summary>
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
            foreach (var n in nodes) Show(n, WaveState.Note("The waveform is drawn in Studio mode, where FFmpeg runs on this computer."));
            return;
        }
        var ffmpeg = _ffmpegPath() ?? FfmpegTools.FindFfmpeg();
        if (ffmpeg is null)
        {
            foreach (var n in nodes) Show(n, WaveState.Note("FFmpeg was not found, so no waveform."));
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

            var todo = new List<(NodeViewModel Node, LiveGraph Graph, string Key)>();
            foreach (var n in nodes)
            {
                var plan = Plan(n);
                if (plan.Problem is not null && plan.Live is null) { Show(n, WaveState.Note(Short(plan.Problem))); continue; }
                if (plan.Live is not { Audio: not null } graph || plan.Signature is null) { Show(n, WaveState.Note("There is no sound here.")); continue; }
                var key = plan.Signature;
                if (_cache.TryGetValue(key, out var known)) { Show(n, new WaveState(WavePhase.Ready, known, "")); continue; }
                todo.Add((n, graph, key));
                Show(n, n.Wave is { Phase: WavePhase.Ready } ? n.Wave : WaveState.Reading);       // keep the old picture while the new one is read
            }

            foreach (var (node, graph, key) in todo)
            {
                if (ct.IsCancellationRequested || generation != _generation) return;
                try
                {
                    var wave = await Waveform.ReadAsync(ffmpeg, graph, ct).ConfigureAwait(true);
                    if (ct.IsCancellationRequested || generation != _generation) return;
                    if (_cache.Count > 30) _cache.Clear();
                    _cache[key] = wave;
                    Show(node, new WaveState(WavePhase.Ready, wave, ""));
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { Show(node, WaveState.Note(Short(ex.Message))); }
            }
        }
        finally { if (generation == _generation) IsBusy = false; }
    }

    private PreviewPlan Plan(NodeViewModel trim)
    {
        var wf = _canvas.Workflow;
        var link = wf.IncomingTo(trim.Id).FirstOrDefault(c => trim.Definition!.GetInputs(_canvas.Catalog.Settings(trim.Node)).Any(p => p.Id == c.ToPort && !p.IsValue));
        if (link is null) return new PreviewPlan { Problem = "Connect something to see its waveform." };
        return PreviewCompiler.Plan(wf, _canvas.Catalog, Registry.Value, new PreviewRequest
        {
            NodeId = link.FromNode, PortId = link.FromPort, Quality = PreviewQuality.Proxy, Media = _media, Capabilities = _canvas.Environment.Capabilities,
        });
    }

    private static string Short(string text)
    {
        text = text.Replace('\n', ' ').Trim();
        return text.Length > 90 ? text[..87] + "…" : text;
    }

    private void Show(NodeViewModel node, WaveState state)
    {
        if (Equals(node.Wave, state)) return;
        node.SetWave(state);
        _canvas.Redraw();
        Changed?.Invoke();
    }

    public void Dispose() { _disposed = true; _debounce?.Cancel(); Stop(); }
}
