using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;
using NodeEditor.Ffmpeg;
using NodeEditor.Media.Probing;

namespace NodeEditor.Presentation;

public enum AnalysisPhase { Waiting, Measuring, Ready, Failed, Unavailable }

/// <summary>What an inspection node shows inside itself: a heading, a few lines, and whether they are current.</summary>
public sealed record AnalysisState(AnalysisPhase Phase, string Title, IReadOnlyList<string> Lines)
{
    public bool IsCurrent => Phase == AnalysisPhase.Ready;
}

/// <summary>
/// Keeps the result of every inspection node (Measure Volume, Detect Silence, …) up to date inside the node itself. A moment after any
/// change the graph is compiled and each inspection node whose command changed is measured again in the background; results for a
/// command that was measured before are reused. A newer change cancels the measuring in progress. Studio mode only: it needs FFmpeg here.
/// </summary>
public sealed class LiveAnalysis : IDisposable
{
    private readonly CanvasViewModel _canvas;
    private readonly BackgroundMediaInfo _media;
    private readonly Func<string?> _ffmpegPath;
    private readonly Dictionary<string, AnalysisReport> _cache = new();
    private CancellationTokenSource? _debounce, _work;
    private int _generation;
    private bool _disposed;

    public LiveAnalysis(CanvasViewModel canvas, BackgroundMediaInfo media, Func<string?> ffmpegPath)
    {
        _canvas = canvas; _media = media; _ffmpegPath = ffmpegPath;
    }

    public Action<Action> UiInvoke { get; set; } = a => a();
    public int DebounceMilliseconds { get; set; } = 600;

    /// <summary>Raised on the UI thread when a node's result changed (tests wait on it).</summary>
    public event Action? ResultsChanged;

    /// <summary>True while anything is being measured.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>Call after every change to the graph.</summary>
    public void Schedule()
    {
        if (_disposed) return;
        RefreshValueInspectors();            // plain values need no measuring: shown at once
        _debounce?.Cancel();
        if (!_canvas.Nodes.Any(IsInspection)) { Cancel(); return; }
        var cts = _debounce = new CancellationTokenSource();
        _ = Task.Delay(DebounceMilliseconds, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            UiInvoke(() => { if (!cts.IsCancellationRequested && !_disposed) _ = RefreshAsync(); });
        });
    }

    private static bool IsInspection(NodeViewModel n) => n.IsInspection && !n.IsValueInspection;     // the ones FFmpeg measures

    /// <summary>Fills in Inspect Number / Time / Text from the values that arrive on their sockets. Instant, and the same in either mode.</summary>
    public void RefreshValueInspectors()
    {
        foreach (var n in _canvas.Nodes.Where(n => n.IsValueInspection).ToList())
        {
            AnalysisState state;
            try
            {
                var wf = _canvas.Workflow;
                var problem = Core.Values.ValueGraph.Problems(wf, _canvas.Catalog, n.Node, _canvas.RuntimeNumbers).FirstOrDefault();
                if (problem is not null) state = new AnalysisState(AnalysisPhase.Failed, "Cannot show it yet", new[] { problem.Message });
                else
                {
                    var report = n.Definition!.Inspect(_canvas.SettingsOf(n.Node));
                    var connected = wf.IncomingTo(n.Id, "value").Any();
                    state = report is null ? new AnalysisState(AnalysisPhase.Waiting, "Result", new[] { "Nothing to show." })
                          : new AnalysisState(connected ? AnalysisPhase.Ready : AnalysisPhase.Waiting, report.Title, report.Lines);
                }
            }
            catch (Exception ex) { state = new AnalysisState(AnalysisPhase.Failed, "Cannot show it yet", new[] { ex.Message }); }
            Set(n, state);
        }
    }

    private void Cancel() { try { _work?.Cancel(); } catch (ObjectDisposedException) { } }

    /// <summary>Measures whatever is out of date now. Returns when everything has settled (or a newer change took over).</summary>
    public async Task RefreshAsync()
    {
        var generation = ++_generation;
        Cancel();
        var cts = _work = new CancellationTokenSource();
        var ct = cts.Token;
        RefreshValueInspectors();
        var nodes = _canvas.Nodes.Where(IsInspection).ToList();
        if (nodes.Count == 0) return;

        if (_canvas.Mode != WorkflowMode.Local)
        {
            foreach (var n in nodes) Set(n, new AnalysisState(AnalysisPhase.Unavailable, "Result", new[] { "Measured in Studio mode, where FFmpeg runs on this computer." }));
            return;
        }
        var ffmpeg = _ffmpegPath() ?? FfmpegTools.FindFfmpeg();
        if (ffmpeg is null)
        {
            foreach (var n in nodes) Set(n, new AnalysisState(AnalysisPhase.Unavailable, "Result", new[] { "FFmpeg was not found. Install it or set FFMPEG_PATH." }));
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

            var compiled = new FfmpegCompiler(_canvas.Catalog).Compile(wf, new CompileOptions { Media = _media, Capabilities = _canvas.Environment.Capabilities });
            var todo = new List<(NodeViewModel Node, FfmpegJob Job, string Key)>();
            foreach (var n in nodes)
            {
                var job = compiled.Jobs.FirstOrDefault(j => j.SinkNodeId == n.Id && j.Kind == JobKind.Analysis);
                if (job is null)
                {
                    var scope = WorkflowValidator.UpstreamOf(wf, new[] { n.Id });
                    var why = compiled.Report.Errors.FirstOrDefault(d => d.NodeId is { } id && scope.Contains(id))?.Message;
                    Set(n, new AnalysisState(AnalysisPhase.Waiting, "Result", new[] { why ?? "Connect something to measure." }));
                    continue;
                }
                var key = job.ToCommandLine("ffmpeg", ShellStyle.Posix) + "|" + string.Join("|", job.InputPaths.Select(p => p + "@" + Stamp(p)));
                if (_cache.TryGetValue(key, out var known)) { Set(n, Ready(known)); continue; }
                todo.Add((n, job, key));
                var previous = n.Analysis;
                Set(n, new AnalysisState(AnalysisPhase.Measuring, "Measuring…", previous?.Lines ?? Array.Empty<string>()));
            }

            foreach (var (node, job, key) in todo)
            {
                if (ct.IsCancellationRequested || generation != _generation) return;
                var run = await JobRunner.RunAsync(job, ffmpeg, null, ct).ConfigureAwait(true);
                if (ct.IsCancellationRequested || generation != _generation) return;
                if (run.Analysis is { } report && run.Success)
                {
                    if (_cache.Count > 200) _cache.Clear();
                    _cache[key] = report;
                    Set(node, Ready(report));
                }
                else
                {
                    var line = run.ErrorOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "FFmpeg could not measure this.";
                    Set(node, new AnalysisState(AnalysisPhase.Failed, "Could not measure", new[] { line }));
                }
            }
        }
        finally { if (generation == _generation) IsBusy = false; }
    }

    private static AnalysisState Ready(AnalysisReport r) => new(AnalysisPhase.Ready, r.Title, r.Lines);

    private static string Stamp(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks.ToString() : "missing"; } catch { return "?"; }
    }

    private void Set(NodeViewModel node, AnalysisState state)
    {
        if (node.Analysis is { } now && now.Phase == state.Phase && now.Title == state.Title && now.Lines.SequenceEqual(state.Lines)) return;
        node.SetAnalysis(state);
        _canvas.Redraw();
        ResultsChanged?.Invoke();
    }

    public void Dispose() { _disposed = true; _debounce?.Cancel(); Cancel(); }
}
