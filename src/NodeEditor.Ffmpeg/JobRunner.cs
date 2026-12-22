using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace NodeEditor.Ffmpeg;

/// <summary>How far an FFmpeg job has got, parsed from <c>-progress</c> output.</summary>
public sealed record JobProgress(TimeSpan OutputTime, double? Speed, bool Finished);

public sealed record JobRunResult(int ExitCode, string ErrorOutput, bool Cancelled, AnalysisReport? Analysis = null)
{
    public bool Success => ExitCode == 0 && !Cancelled;
}

public static class JobRunner
{
    /// <summary>
    /// Runs one job and reports progress. Cancelling kills the FFmpeg process tree; a half-written
    /// output file is left for the caller to decide about.
    /// </summary>
    public static async Task<JobRunResult> RunAsync(
        FfmpegJob job, string ffmpegPath, IProgress<JobProgress>? progress = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        var analysis = job.Kind == JobKind.Analysis;
        foreach (var a in new[] { "-nostdin", "-hide_banner", "-loglevel", analysis ? "info" : "warning", "-nostats", "-progress", "pipe:1" })
            psi.ArgumentList.Add(a);
        foreach (var a in job.Arguments) psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        process.Start();
        NodeEditor.Media.Probing.ChildProcesses.Track(process);
        process.StandardInput.Close();

        var cancelled = false;
        using var registration = ct.Register(() =>
        {
            cancelled = true;
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already finished */ }
        });

        var stderr = new StringBuilder();
        var errorTask = Task.Run(async () =>
        {
            string? line;
            while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                stderr.AppendLine(line);
                var limit = analysis ? 8_000_000 : 16_000;
                if (stderr.Length > limit) stderr.Remove(0, stderr.Length - limit * 3 / 4); // keep the tail
            }
        }, CancellationToken.None);

        var outputTask = Task.Run(async () =>
        {
            TimeSpan time = TimeSpan.Zero; double? speed = null;
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                var eq = line.IndexOf('=');
                if (eq < 0) continue;
                var key = line[..eq]; var value = line[(eq + 1)..];
                switch (key)
                {
                    case "out_time_us" or "out_time_ms" when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us):
                        time = TimeSpan.FromTicks(Math.Max(0, us) * 10); // microseconds -> ticks (100 ns)
                        break;
                    case "speed" when double.TryParse(value.TrimEnd('x', ' '), NumberStyles.Float, CultureInfo.InvariantCulture, out var s):
                        speed = s;
                        break;
                    case "progress":
                        progress?.Report(new JobProgress(time, speed, value == "end"));
                        break;
                }
            }
        }, CancellationToken.None);

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await Task.WhenAll(errorTask, outputTask).ConfigureAwait(false);
        var log = stderr.ToString().Trim();
        var report = analysis && process.ExitCode == 0 && job.AnalysisKind is { } kind ? AnalysisParser.Parse(kind, log) : null;
        return new JobRunResult(process.ExitCode, log, cancelled, report);
    }
}
