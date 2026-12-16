namespace NodeEditor.Ffmpeg;

/// <summary>How the scheduler shares the machine between jobs.</summary>
public sealed class SchedulerOptions
{
    /// <summary>Most CPU-bound jobs running at once. Every FFmpeg process already uses several threads, so the default stays low.</summary>
    public int MaxParallelJobs { get; init; } = DefaultParallelism();

    /// <summary>Most jobs using the same hardware encoder or decoder at once. Consumer GPUs allow only a few encode sessions.</summary>
    public int MaxHardwareJobs { get; init; } = 1;

    public static int DefaultParallelism() => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
}

public enum JobState { Waiting, Running, Succeeded, Failed, Cancelled }

/// <summary>What happened to one job of a batch.</summary>
public sealed record JobOutcome(FfmpegJob Job, JobState State, JobRunResult? Run, TimeSpan Elapsed)
{
    public AnalysisReport? Analysis => Run?.Analysis;
}

public sealed record BatchResult(IReadOnlyList<JobOutcome> Outcomes, bool Cancelled)
{
    public bool Success => !Cancelled && Outcomes.All(o => o.State == JobState.Succeeded);
}

/// <summary>
/// Runs the jobs of one workflow. Jobs that come from different output nodes do not depend on each other, so they run side by side:
/// up to <see cref="SchedulerOptions.MaxParallelJobs"/> at a time, with jobs that need the GPU queued behind a separate limit and
/// jobs that write the same file never overlapping. A failing job does not stop the others. Live streams run until cancelled and do
/// not hold back the rest of the batch.
/// </summary>
public sealed class JobScheduler
{
    private readonly SchedulerOptions _options;

    public JobScheduler(SchedulerOptions? options = null) => _options = options ?? new SchedulerOptions();

    /// <summary>Raised on a pool thread; marshal to the UI thread before touching UI state.</summary>
    public event Action<FfmpegJob, JobState>? StateChanged;

    public async Task<BatchResult> RunAsync(
        IReadOnlyList<FfmpegJob> jobs, string ffmpegPath, Action<FfmpegJob, JobProgress>? progress = null, CancellationToken ct = default)
    {
        var cpu = new SemaphoreSlim(Math.Max(1, _options.MaxParallelJobs));
        var hardware = new SemaphoreSlim(Math.Max(1, _options.MaxHardwareJobs));
        var fileLocks = jobs.Where(j => j.OutputPath is not null && j.Kind == JobKind.Render)
            .Select(j => Path.GetFullPath(j.OutputPath!)).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(p => p, _ => new SemaphoreSlim(1), StringComparer.OrdinalIgnoreCase);

        // Hardware jobs first so the single GPU slot is busy from the start, then the long CPU jobs, in the order the user drew them otherwise.
        var order = jobs.Select((j, i) => (j, i)).OrderBy(t => t.j.Kind == JobKind.Stream ? 0 : 1)
                        .ThenBy(t => UsesHardware(t.j) ? 0 : 1).ThenBy(t => t.i).Select(t => t.j).ToList();

        var tasks = order.Select(job => Task.Run(() => RunOne(job))).ToList();
        var outcomes = await Task.WhenAll(tasks).ConfigureAwait(false);
        var byJob = outcomes.ToDictionary(o => o.Job);
        return new BatchResult(jobs.Select(j => byJob[j]).ToList(), ct.IsCancellationRequested);

        async Task<JobOutcome> RunOne(FfmpegJob job)
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var held = new List<SemaphoreSlim>();
            try
            {
                StateChanged?.Invoke(job, JobState.Waiting);
                // Always take locks in the same order (file, hardware, cpu) so two jobs can never wait on each other.
                if (job.OutputPath is not null && job.Kind == JobKind.Render
                    && fileLocks.TryGetValue(Path.GetFullPath(job.OutputPath), out var fileLock)) { await fileLock.WaitAsync(ct).ConfigureAwait(false); held.Add(fileLock); }
                if (UsesHardware(job)) { await hardware.WaitAsync(ct).ConfigureAwait(false); held.Add(hardware); }
                if (job.Kind != JobKind.Stream) { await cpu.WaitAsync(ct).ConfigureAwait(false); held.Add(cpu); }

                started.Restart();
                StateChanged?.Invoke(job, JobState.Running);
                var run = await JobRunner.RunAsync(job, ffmpegPath, progress is null ? null : new SyncProgress(p => progress(job, p)), ct).ConfigureAwait(false);
                var state = job.Kind == JobKind.Stream && run.Cancelled ? JobState.Succeeded   // stopping a stream is how it is meant to end
                          : run.Cancelled ? JobState.Cancelled
                          : run.Success ? JobState.Succeeded : JobState.Failed;
                StateChanged?.Invoke(job, state);
                return new JobOutcome(job, state, run, started.Elapsed);
            }
            catch (OperationCanceledException)
            {
                StateChanged?.Invoke(job, JobState.Cancelled);
                return new JobOutcome(job, JobState.Cancelled, null, started.Elapsed);
            }
            finally
            {
                foreach (var s in held) s.Release();
            }
        }
    }

    /// <summary>Hardware encoders and decoders (NVENC, Quick Sync, AMF, VAAPI, VideoToolbox and friends) compete for one device.</summary>
    public static bool UsesHardware(FfmpegJob job)
    {
        foreach (var a in job.Arguments)
        {
            if (a is "-hwaccel" or "-init_hw_device" or "-hwaccel_device") return true;
            if (a.EndsWith("_nvenc", StringComparison.Ordinal) || a.EndsWith("_qsv", StringComparison.Ordinal) || a.EndsWith("_amf", StringComparison.Ordinal)
                || a.EndsWith("_vaapi", StringComparison.Ordinal) || a.EndsWith("_videotoolbox", StringComparison.Ordinal) || a.EndsWith("_cuvid", StringComparison.Ordinal)
                || a.EndsWith("_mf", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>Reports on the calling thread immediately, unlike <see cref="Progress{T}"/> which posts to a context.</summary>
    private sealed class SyncProgress : IProgress<JobProgress>
    {
        private readonly Action<JobProgress> _report;
        public SyncProgress(Action<JobProgress> report) => _report = report;
        public void Report(JobProgress value) => _report(value);
    }
}
