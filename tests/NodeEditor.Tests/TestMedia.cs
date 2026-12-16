using NodeEditor.Media;
using NodeEditor.Media.Probing;
using Xunit;

namespace NodeEditor.Tests;

/// <summary>
/// Generates small real media files with FFmpeg once per test run. Tests that need them are
/// skipped when ffmpeg/ffprobe are not installed.
/// </summary>
public static class TestMedia
{
    public static readonly string? Ffmpeg = FfmpegTools.FindFfmpeg();
    public static readonly string? Ffprobe = FfmpegTools.FindFfprobe();
    public static bool Available => Ffmpeg is not null && Ffprobe is not null;

    private static readonly Lazy<string> Dir = new(() =>
    {
        var d = Path.Combine(Path.GetTempPath(), "nodeeditor-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    });

    public static string WorkDir => Dir.Value;
    public static string Path_(string name) => Path.Combine(WorkDir, name);

    public static void RequireFfmpeg() => Skip.IfNot(Available, "ffmpeg/ffprobe are not installed");

    private static readonly Dictionary<string, string> Cache = new();

    /// <summary>1280x720, 25 fps, 3 s, H.264 + stereo 48 kHz AAC.</summary>
    public static string A() => Make("a.mp4", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=25:duration=3",
        "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=3",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-ac", "2", "-shortest");

    /// <summary>640x360, 30 fps, 2 s, H.264 + mono 44.1 kHz AAC: deliberately different from A().</summary>
    public static string B() => Make("b.mp4", "-f", "lavfi", "-i", "testsrc=size=640x360:rate=30:duration=2",
        "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=44100:duration=2",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-ac", "1", "-shortest");

    /// <summary>1080p, 20 s, quick to make but slow to re-encode with a slow preset (used for cancellation tests).</summary>
    public static string Long() => Make("long.mp4", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=25:duration=20",
        "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p");

    /// <summary>Video only, 2 s.</summary>
    public static string NoAudio() => Make("silent.mp4", "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=2",
        "-c:v", "libx264", "-pix_fmt", "yuv420p");

    /// <summary>
    /// MKV with one video, two audio tracks (eng "Main" default, jpn "Commentary"), one English
    /// subtitle track and two chapters.
    /// </summary>
    public static string Multi()
    {
        if (Cache.TryGetValue("multi.mkv", out var existing)) return existing;
        var srt = Path_("subs.srt");
        File.WriteAllText(srt, "1\n00:00:00,500 --> 00:00:01,500\nHello\n\n2\n00:00:01,600 --> 00:00:02,500\nWorld\n");
        var meta = Path_("chapters.txt");
        File.WriteAllText(meta,
            ";FFMETADATA1\ntitle=Test Movie\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=1500\ntitle=One\n" +
            "[CHAPTER]\nTIMEBASE=1/1000\nSTART=1500\nEND=3000\ntitle=Two\n");
        return Make("multi.mkv",
            "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=3",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=3",
            "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000:duration=3",
            "-i", srt, "-i", meta,
            "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:s",
            "-map_metadata", "4", "-map_chapters", "4",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-c:s", "srt",
            "-metadata:s:a:0", "language=eng", "-metadata:s:a:0", "title=Main",
            "-metadata:s:a:1", "language=jpn", "-metadata:s:a:1", "title=Commentary",
            "-metadata:s:s:0", "language=eng",
            "-disposition:a:0", "default", "-disposition:a:1", "0");
    }

    private static string Make(string name, params string[] args)
    {
        if (Cache.TryGetValue(name, out var existing)) return existing;
        var path = Path_(name);
        var all = new[] { "-y", "-hide_banner", "-loglevel", "error" }.Concat(args).Append(path);
        var result = Run(Ffmpeg!, all);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Could not generate test media '{name}': {result.StdErr}");
        Cache[name] = path;
        return path;
    }

    public static ProcessResult Run(string exe, IEnumerable<string> args) =>
        ProcessRunner.RunAsync(exe, args).GetAwaiter().GetResult();

    public static MediaInfo Probe(string path) => new FfprobeRunner(Ffprobe).Probe(path);

    public static IMediaInfoProvider Provider() => new ProbingMediaInfoProvider(new FfprobeRunner(Ffprobe));
}
