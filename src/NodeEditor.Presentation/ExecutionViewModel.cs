using System.Text;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Validation;
using NodeEditor.Ffmpeg;
using NodeEditor.Media.Probing;

namespace NodeEditor.Presentation;

/// <summary>Shows the FFmpeg command(s) a workflow produces and runs them with progress and cancel.</summary>
public sealed class ExecutionViewModel : ObservableObject
{
    private readonly CanvasViewModel _canvas;
    private readonly BackgroundMediaInfo _media;
    private CancellationTokenSource? _cts;
    private string _commandText = "";
    private string _status = "Ready.";
    private string _progress = "";
    private bool _isRunning;
    private ShellStyle _shell = OperatingSystem.IsWindows() ? ShellStyle.WindowsCmd : ShellStyle.Posix;

    public ExecutionViewModel(CanvasViewModel canvas, BackgroundMediaInfo media)
    {
        _canvas = canvas; _media = media;
        RunCommand = new RelayCommand(() => _ = RunAsync(), () => !IsRunning);
        CancelCommand = new RelayCommand(Cancel, () => IsRunning);
        CompileCommand = new RelayCommand(() => Compile());
        // The command text follows the graph: every edit (and every finished file probe) refreshes it a moment later.
        canvas.Editor.Changed += ScheduleLiveCompile;
        media.Updated += ScheduleLiveCompile;
        Compile(live: true);
    }

    private bool _livePending;
    private void ScheduleLiveCompile()
    {
        if (_livePending || IsRunning) return;
        _livePending = true;
        Task.Delay(LiveDelayMs).ContinueWith(_ => _canvas.UiInvoke(() => { _livePending = false; if (!IsRunning) Compile(live: true); }));
    }

    /// <summary>How long after an edit the command text refreshes. Edits that come faster than this are folded into one refresh.</summary>
    public int LiveDelayMs { get; set; } = 120;

    public RelayCommand RunCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand CompileCommand { get; }

    /// <summary>Where to find ffmpeg. Null means "look on PATH / FFMPEG_PATH".</summary>
    public string? FfmpegPath { get; set; }

    public ShellStyle Shell { get => _shell; set { if (Set(ref _shell, value)) Compile(); } }
    public string CommandText { get => _commandText; private set => Set(ref _commandText, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Progress { get => _progress; private set => Set(ref _progress, value); }
    public StringBuilder Log { get; } = new();
    public string LogText => Log.ToString();

    public bool IsRunning
    {
        get => _isRunning;
        private set { if (Set(ref _isRunning, value)) { RunCommand.RaiseCanExecuteChanged(); CancelCommand.RaiseCanExecuteChanged(); } }
    }

    public CompileResult? LastCompile { get; private set; }

    /// <summary>How many jobs may run together and how many may share the GPU. Change before pressing Run.</summary>
    public SchedulerOptions Scheduler { get; set; } = new();

    /// <summary>What happened to each job of the last run.</summary>
    public IReadOnlyList<JobOutcome> Outcomes { get; private set; } = Array.Empty<JobOutcome>();

    /// <summary>The most recent analysis result (volume, loudness, silence, crop, scenes, black frames), if the last run produced one.</summary>
    public AnalysisReport? LastAnalysis { get => _lastAnalysis; private set => Set(ref _lastAnalysis, value); }
    private AnalysisReport? _lastAnalysis;

    private CompileOptions Options() => new()
    {
        Media = _media,
        Capabilities = _canvas.Environment.Capabilities,
    };

    /// <summary>Compile and show the command line(s). Works in both modes and never needs FFmpeg installed.</summary>
    public CompileResult Compile(bool live = false)
    {
        var result = new FfmpegCompiler(_canvas.Catalog).Compile(_canvas.Workflow, Options());
        LastCompile = result;
        var sb = new StringBuilder();
        foreach (var job in result.Jobs)
            sb.AppendLine($"# {job.Name}").AppendLine(job.ToCommandLine("ffmpeg", _shell)).AppendLine();
        if (result.Jobs.Count == 0 || !result.Success)
        {
            // Say why there is nothing (or not everything) to copy, right where the command would be.
            if (result.SinkCount == 0) sb.AppendLine("# Add an output node (Export Clip, Mux Streams...) and the command appears here.");
            else
            {
                sb.AppendLine($"# {result.Report.Errors.Count()} problem(s) to fix before this command is complete:");
                foreach (var d in result.Report.Errors.Take(6)) sb.AppendLine("#  - " + d.Message);
            }
        }
        CommandText = sb.ToString().TrimEnd();
        if (live) return result;

        var errors = result.Report.Errors.Count();
        Status = result.Success ? $"{result.Jobs.Count} command(s) ready."
               : result.SinkCount == 0 ? "Add an output node (Export Clip or Mux Streams) to produce a command."
               : $"{errors} problem(s) to fix before this can run.";
        return result;
    }

    public async Task<bool> RunAsync()
    {
        if (IsRunning) return false;
        if (_canvas.Workflow.Target.Mode != WorkflowMode.Local)
        {
            Compile();   // still show the command, then say why nothing ran (Compile sets its own status first)
            Status = "Developer mode only produces commands for another machine. Switch to Studio mode to run here.";
            return false;
        }

        var ffmpeg = FfmpegPath ?? FfmpegTools.FindFfmpeg();
        if (ffmpeg is null) { Status = "ffmpeg was not found. Install FFmpeg or set FFMPEG_PATH."; return false; }

        IsRunning = true;
        _cts = new CancellationTokenSource();
        Log.Clear(); Raise(nameof(LogText)); LastAnalysis = null;
        try
        {
            Status = "Inspecting input files...";
            var paths = _canvas.Workflow.Nodes.Where(n => n.TypeId == "media.input")
                .Select(n => _canvas.Catalog.Settings(_canvas.Workflow, n).OptionalString("path")).OfType<string>().Where(File.Exists);
            await _media.EnsureAllAsync(paths);

            var result = Compile();
            if (!result.Success) return false;

            var jobs = result.Jobs;
            foreach (var job in jobs.Where(j => j.Kind == JobKind.Render && j.OutputPath is not null))
            {
                // FFmpeg does not make folders; a destination that does not exist yet is created here.
                // If it cannot be made, that job fails with FFmpeg's own message and the other jobs carry on.
                try { if (Path.GetDirectoryName(Path.GetFullPath(job.OutputPath!)) is { Length: > 0 } dir) Directory.CreateDirectory(dir); }
                catch { /* reported by the job that needed it */ }
            }
            var latest = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
            var context = SynchronizationContext.Current;
            void ShowProgress()
            {
                var text = string.Join("   |   ", latest.OrderBy(k => k.Key).Select(k => jobs.Count > 1 ? $"{k.Key}: {k.Value}" : k.Value));
                if (context is null) Progress = text; else context.Post(_ => Progress = text, null);
            }
            var streaming = jobs.Any(j => j.Kind == JobKind.Stream);
            Status = jobs.Count == 1 ? $"Running: {jobs[0].Name}"
                   : $"Running {jobs.Count} jobs ({Scheduler.MaxParallelJobs} at a time): independent outputs run side by side.";
            if (streaming) Status += " Streams keep running until you press Cancel.";

            var scheduler = new JobScheduler(Scheduler);
            var outcome = await scheduler.RunAsync(jobs, ffmpeg, (job, p) =>
            {
                latest[job.Name] = $"{p.OutputTime:hh\\:mm\\:ss}{(p.Speed is { } sp ? $"  ({sp:0.0}x)" : "")}";
                ShowProgress();
            }, _cts.Token);

            foreach (var o in outcome.Outcomes)
            {
                if (o.Analysis is { } report) { Log.AppendLine($"# {o.Job.Name}").AppendLine(report.ToString()).AppendLine(); LastAnalysis = report; }
                else if (o.State == JobState.Failed) Log.AppendLine($"# {o.Job.Name} failed (code {o.Run?.ExitCode})").AppendLine(o.Run?.ErrorOutput).AppendLine();
                else if (o.Run is { } r && !string.IsNullOrWhiteSpace(r.ErrorOutput)) Log.AppendLine($"# {o.Job.Name}").AppendLine(r.ErrorOutput).AppendLine();
            }
            Raise(nameof(LogText));
            Outcomes = outcome.Outcomes;

            if (outcome.Cancelled)
            {
                Status = streaming ? "Stopped." : "Cancelled.";
                Progress = "";
                return streaming && outcome.Outcomes.All(o => o.State != JobState.Failed);
            }
            if (!outcome.Success)
            {
                var failed = outcome.Outcomes.Where(o => o.State == JobState.Failed).ToList();
                Status = failed.Count == 1 ? $"FFmpeg stopped with an error in '{failed[0].Job.Name}' (code {failed[0].Run?.ExitCode}). See the log."
                                           : $"{failed.Count} of {jobs.Count} jobs failed. See the log. The others finished normally.";
                Progress = "";
                return false;
            }
            Status = LastAnalysis is not null ? "Done. The analysis result is in the Run log." : "Done.";
            Progress = "";
            return true;
        }
        finally
        {
            IsRunning = false;
            _cts?.Dispose(); _cts = null;
        }
    }

    public void Cancel() => _cts?.Cancel();
}
