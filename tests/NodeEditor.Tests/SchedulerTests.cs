using System.Collections.Concurrent;
using System.Diagnostics;
using NodeEditor.Ffmpeg;
using Xunit;

namespace NodeEditor.Tests;

public class SchedulerTests
{
    private static FfmpegJob Job(string name, string source, string? output = null, JobKind kind = JobKind.Render, params string[] extra) => new()
    {
        SinkNodeId = Guid.NewGuid(), Name = name, Kind = kind, OutputPath = output, InputPaths = Array.Empty<string>(),
        Arguments = extra.Concat(new[] { "-re", "-f", "lavfi", "-i", source }).Concat(output is null ? new[] { "-f", "null", "-" } : new[] { "-y", output }).ToList(),
    };

    [Fact]
    public void Hardware_encoders_are_recognised()
    {
        Assert.True(JobScheduler.UsesHardware(Job("a", "testsrc", null, JobKind.Render, "-c:v", "h264_nvenc")));
        Assert.True(JobScheduler.UsesHardware(Job("a", "testsrc", null, JobKind.Render, "-hwaccel", "cuda")));
        Assert.True(JobScheduler.UsesHardware(Job("a", "testsrc", null, JobKind.Render, "-c:v", "hevc_qsv")));
        Assert.False(JobScheduler.UsesHardware(Job("a", "testsrc", null, JobKind.Render, "-c:v", "libx264")));
    }

    [SkippableFact]
    public async Task Independent_jobs_run_at_the_same_time()
    {
        TestMedia.RequireFfmpeg();
        var jobs = new[] { Job("one", "testsrc=d=1.5:s=64x64"), Job("two", "testsrc=d=1.5:s=64x64"), Job("three", "testsrc=d=1.5:s=64x64") };
        var running = 0; var peak = 0;
        var scheduler = new JobScheduler(new SchedulerOptions { MaxParallelJobs = 3 });
        scheduler.StateChanged += (_, s) =>
        {
            if (s == JobState.Running) { var n = Interlocked.Increment(ref running); int p; while (n > (p = peak) && Interlocked.CompareExchange(ref peak, n, p) != p) { } }
            if (s is JobState.Succeeded or JobState.Failed or JobState.Cancelled) Interlocked.Decrement(ref running);
        };
        var sw = Stopwatch.StartNew();
        var result = await scheduler.RunAsync(jobs, TestMedia.Ffmpeg!);
        Assert.True(result.Success, string.Join("\n", result.Outcomes.Select(o => o.Run?.ErrorOutput)));
        Assert.Equal(3, peak);
        Assert.True(sw.Elapsed.TotalSeconds < 4.0, $"three 1.5 s jobs took {sw.Elapsed.TotalSeconds:0.0} s: they did not overlap");
    }

    [SkippableFact]
    public async Task The_parallel_limit_is_respected()
    {
        TestMedia.RequireFfmpeg();
        var jobs = Enumerable.Range(0, 4).Select(i => Job("j" + i, "testsrc=d=0.8:s=64x64")).ToArray();
        var running = 0; var peak = 0;
        var scheduler = new JobScheduler(new SchedulerOptions { MaxParallelJobs = 2 });
        scheduler.StateChanged += (_, s) =>
        {
            if (s == JobState.Running) { var n = Interlocked.Increment(ref running); int p; while (n > (p = peak) && Interlocked.CompareExchange(ref peak, n, p) != p) { } }
            if (s is JobState.Succeeded or JobState.Failed or JobState.Cancelled) Interlocked.Decrement(ref running);
        };
        var result = await scheduler.RunAsync(jobs, TestMedia.Ffmpeg!);
        Assert.True(result.Success);
        Assert.Equal(2, peak);
    }

    [SkippableFact]
    public async Task A_failing_job_does_not_stop_the_others()
    {
        TestMedia.RequireFfmpeg();
        var good = Job("good", "testsrc=d=0.5:s=64x64");
        var bad = new FfmpegJob { SinkNodeId = Guid.NewGuid(), Name = "bad", InputPaths = Array.Empty<string>(), Arguments = new[] { "-i", "/no/such/file.mp4", "-f", "null", "-" } };
        var result = await new JobScheduler().RunAsync(new[] { bad, good }, TestMedia.Ffmpeg!);
        Assert.Equal(JobState.Failed, result.Outcomes[0].State);
        Assert.Equal(JobState.Succeeded, result.Outcomes[1].State);
        Assert.False(result.Success);
        Assert.Contains("No such file", result.Outcomes[0].Run!.ErrorOutput);
    }

    [SkippableFact]
    public async Task Jobs_writing_the_same_file_never_overlap()
    {
        TestMedia.RequireFfmpeg();
        var path = TestMedia.Path_("same.mkv");
        var a = Job("a", "testsrc=d=0.6:s=64x64", path, JobKind.Render); var b = Job("b", "testsrc=d=0.6:s=64x64", path, JobKind.Render);
        var running = 0; var peak = 0;
        var scheduler = new JobScheduler(new SchedulerOptions { MaxParallelJobs = 4 });
        scheduler.StateChanged += (_, s) =>
        {
            if (s == JobState.Running) { var n = Interlocked.Increment(ref running); int p; while (n > (p = peak) && Interlocked.CompareExchange(ref peak, n, p) != p) { } }
            if (s is JobState.Succeeded or JobState.Failed or JobState.Cancelled) Interlocked.Decrement(ref running);
        };
        var result = await scheduler.RunAsync(new[] { a, b }, TestMedia.Ffmpeg!);
        Assert.True(result.Success);
        Assert.Equal(1, peak);
    }

    [SkippableFact]
    public async Task Cancelling_stops_running_and_waiting_jobs_quickly()
    {
        TestMedia.RequireFfmpeg();
        var jobs = Enumerable.Range(0, 4).Select(i => Job("long" + i, "testsrc=d=60:s=64x64")).ToArray();
        using var cts = new CancellationTokenSource();
        var scheduler = new JobScheduler(new SchedulerOptions { MaxParallelJobs = 2 });
        var task = scheduler.RunAsync(jobs, TestMedia.Ffmpeg!, null, cts.Token);
        await Task.Delay(700);
        var sw = Stopwatch.StartNew();
        cts.Cancel();
        var result = await task;
        Assert.True(sw.Elapsed.TotalSeconds < 5, $"cancel took {sw.Elapsed.TotalSeconds:0.0} s");
        Assert.True(result.Cancelled);
        Assert.All(result.Outcomes, o => Assert.Equal(JobState.Cancelled, o.State));
    }

    [SkippableFact]
    public async Task A_stream_runs_until_cancelled_and_does_not_hold_back_other_jobs()
    {
        TestMedia.RequireFfmpeg();
        var stream = Job("stream", "testsrc=d=60:s=64x64", null, JobKind.Stream);
        var quick = Job("quick", "testsrc=d=0.4:s=64x64");
        using var cts = new CancellationTokenSource();
        var done = new ConcurrentDictionary<string, JobState>();
        var scheduler = new JobScheduler(new SchedulerOptions { MaxParallelJobs = 1 });
        scheduler.StateChanged += (j, s) => done[j.Name] = s;
        var task = scheduler.RunAsync(new[] { stream, quick }, TestMedia.Ffmpeg!, null, cts.Token);
        var sw = Stopwatch.StartNew();
        while (!(done.TryGetValue("quick", out var s) && s == JobState.Succeeded) && sw.Elapsed.TotalSeconds < 10) await Task.Delay(50);
        Assert.Equal(JobState.Succeeded, done["quick"]);
        Assert.Equal(JobState.Running, done["stream"]);
        cts.Cancel();
        var result = await task;
        Assert.Equal(JobState.Succeeded, result.Outcomes[0].State);   // stopping a stream is how it is meant to end
    }

    [SkippableFact]
    public async Task Analysis_results_come_back_with_the_outcome()
    {
        TestMedia.RequireFfmpeg();
        var job = new FfmpegJob
        {
            SinkNodeId = Guid.NewGuid(), Name = "volume", Kind = JobKind.Analysis, AnalysisKind = "volume", InputPaths = Array.Empty<string>(),
            Arguments = new[] { "-f", "lavfi", "-i", "sine=frequency=440:duration=1", "-af", "volumedetect", "-f", "null", "-" },
        };
        var result = await new JobScheduler().RunAsync(new[] { job }, TestMedia.Ffmpeg!);
        Assert.True(result.Success);
        Assert.NotNull(result.Outcomes[0].Analysis);
        Assert.Contains("Peak volume", result.Outcomes[0].Analysis!.ToString());
    }
}
