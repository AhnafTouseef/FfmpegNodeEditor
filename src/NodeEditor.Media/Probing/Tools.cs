using System.Diagnostics;
using System.Text;

namespace NodeEditor.Media.Probing;

/// <summary>Result of running an external process to completion.</summary>
public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr);

public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(
        string executable, IEnumerable<string> arguments, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        process.Start();
        ChildProcesses.Track(process);
        process.StandardInput.Close();

        using var reg = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        });

        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        var result = new ProcessResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        ct.ThrowIfCancellationRequested();
        return result;
    }
}

/// <summary>
/// Finds ffmpeg / ffprobe / ffplay. Order: a path chosen in Settings, then the environment variable, then a copy that
/// sits next to the program (portable installs: <c>ffmpeg.exe</c>, <c>ffmpeg/bin</c> or <c>tools</c>), then PATH.
/// </summary>
public static class FfmpegTools
{
    private static readonly Dictionary<string, string> Chosen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Remembers the path the user picked for a tool ("ffmpeg", "ffprobe", "ffplay"); null or a missing file clears it.</summary>
    public static void Choose(string name, string? path)
    {
        lock (Chosen)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) Chosen.Remove(name);
            else Chosen[name] = path;
        }
    }

    public static string? Find(string name, string? envVar = null)
    {
        lock (Chosen) { if (Chosen.TryGetValue(name, out var chosen) && File.Exists(chosen)) return chosen; }
        if (envVar != null)
        {
            var fromEnv = Environment.GetEnvironmentVariable(envVar);
            if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv)) return fromEnv;
        }

        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        var baseDir = AppContext.BaseDirectory;
        foreach (var dir in new[] { baseDir, Path.Combine(baseDir, "ffmpeg"), Path.Combine(baseDir, "ffmpeg", "bin"), Path.Combine(baseDir, "tools"), Path.Combine(baseDir, "bin") })
        {
            var candidate = Path.Combine(dir, name + suffix);
            if (File.Exists(candidate)) return candidate;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE").Split(';', StringSplitOptions.RemoveEmptyEntries)
            : new[] { "" };

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(dir.Trim('"'), name + ext);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    public static string? FindFfmpeg() => Find("ffmpeg", "FFMPEG_PATH");
    public static string? FindFfprobe() => Find("ffprobe", "FFPROBE_PATH");
    public static string? FindFfplay() => Find("ffplay", "FFPLAY_PATH");

    /// <summary>Looks for a sibling tool in the same folder as a known one (ffprobe next to ffmpeg), then on PATH.</summary>
    public static string? FindSibling(string knownToolPath, string name, string? envVar = null)
    {
        var dir = Path.GetDirectoryName(knownToolPath);
        if (!string.IsNullOrEmpty(dir))
        {
            var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
            var candidate = Path.Combine(dir, name + suffix);
            if (File.Exists(candidate)) return candidate;
        }
        return Find(name, envVar);
    }
}

public sealed class ProbeFailedException : Exception
{
    public ProbeFailedException(string message) : base(message) { }
}

/// <summary>Runs FFprobe and returns the parsed <see cref="MediaInfo"/>.</summary>
public sealed class FfprobeRunner
{
    private readonly string _ffprobePath;

    public FfprobeRunner(string? ffprobePath = null)
    {
        _ffprobePath = ffprobePath ?? FfmpegTools.FindFfprobe()
            ?? throw new FileNotFoundException(
                "ffprobe was not found. Install FFmpeg and put it on PATH, or set the FFPROBE_PATH environment variable.");
    }

    public async Task<MediaInfo> ProbeAsync(string path, CancellationToken ct = default)
    {
        var result = await ProcessRunner.RunAsync(_ffprobePath, new[]
        {
            "-v", "error", "-print_format", "json",
            "-show_format", "-show_streams", "-show_chapters",
            "-i", path,
        }, ct).ConfigureAwait(false);

        if (result.ExitCode != 0)
            throw new ProbeFailedException($"ffprobe could not read '{path}': {result.StdErr.Trim()}");

        return FfprobeParser.Parse(result.StdOut, path);
    }

    public MediaInfo Probe(string path) => ProbeAsync(path).GetAwaiter().GetResult();
}
