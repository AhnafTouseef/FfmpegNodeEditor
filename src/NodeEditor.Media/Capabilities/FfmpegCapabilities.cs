using System.Text.RegularExpressions;
using NodeEditor.Media.Probing;

namespace NodeEditor.Media.Capabilities;

/// <summary>
/// What the locally installed FFmpeg can do. Used for validation and execution in Local mode only;
/// the authoring catalog never depends on it.
/// </summary>
public sealed class FfmpegCapabilities
{
    /// <summary>The ffmpeg program these answers came from.</summary>
    public string? Path { get; init; }
    public string? Version { get; init; }
    /// <summary>"FFmpeg 6.1.1 (C:\tools\ffmpeg.exe)": says which program answered.</summary>
    public string Describe() => $"FFmpeg {Version ?? "(unknown version)"}" + (Path is null ? "" : $" at {Path}");
    public int? MajorVersion { get; init; }
    public IReadOnlySet<string> Encoders { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> Decoders { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> Muxers { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> Filters { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> HardwareAccelerations { get; init; } = new HashSet<string>();

    public bool HasEncoder(string name) => Encoders.Contains(name);
    public bool HasDecoder(string name) => Decoders.Contains(name);
    public bool HasMuxer(string name) => Muxers.Contains(name);
    public bool HasFilter(string name) => Filters.Contains(name);

    // ---------- parsing (pure, unit-testable) ----------

    private static readonly Regex VersionRegex =
        new(@"^\s*(?:ff\w+)\s+version\s+(\S+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MajorRegex =
        new(@"^[nN]?(\d+)\.", RegexOptions.Compiled);

    public static string? ParseVersion(string versionOutput)
    {
        foreach (var line in Lines(versionOutput))
        {
            var m = VersionRegex.Match(line);
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }

    public static int? ParseMajor(string? version)
    {
        if (version is null) return null;
        var m = MajorRegex.Match(version);
        return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }

    /// <summary>Parses <c>ffmpeg -encoders</c> or <c>-decoders</c> (flags column "V....D", then name).</summary>
    public static HashSet<string> ParseCodecList(string output)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tokens in DataRows(output))
        {
            if (tokens.Length >= 2 && tokens[0].Length == 6 && "VAS".Contains(tokens[0][0]) && tokens[0][1..].All(c => ".FSXBD".Contains(c)))
                result.Add(tokens[1]);
        }
        return result;
    }

    /// <summary>Parses <c>ffmpeg -muxers</c> (flags column "E" or "DE", then name).</summary>
    public static HashSet<string> ParseMuxers(string output)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tokens in DataRows(output))
            if (tokens.Length >= 2 && (tokens[0] == "E" || tokens[0] == "DE"))
                result.Add(tokens[1]);
        return result;
    }

    /// <summary>Parses <c>ffmpeg -filters</c> (flags "T..", name, then "A-&gt;A" style pad description).</summary>
    public static HashSet<string> ParseFilters(string output)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tokens in DataRows(output))
            if (tokens.Length >= 3 && tokens[0].Length == 3 && tokens[0].All(c => "TSC.".Contains(c)) && tokens[2].Contains("->"))
                result.Add(tokens[1]);
        return result;
    }

    public static HashSet<string> ParseHwAccels(string output)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var started = false;
        foreach (var raw in Lines(output))
        {
            var line = raw.Trim();
            if (!started) { started = line.StartsWith("Hardware acceleration methods", StringComparison.OrdinalIgnoreCase); continue; }
            if (line.Length > 0) result.Add(line);
        }
        return result;
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n').Select(l => l.TrimEnd('\r'));

    /// <summary>Rows of a listing that appear after the legend separator line ("------" or "--").</summary>
    private static IEnumerable<string[]> DataRows(string output)
    {
        var inData = false;
        foreach (var line in Lines(output))
        {
            var trimmed = line.Trim();
            if (!inData)
            {
                // The legend and the data are separated by a dashed line in encoders/decoders/muxers.
                if (trimmed.Length >= 2 && trimmed.All(c => c == '-')) inData = true;
                else if (LooksLikeFilterRow(trimmed)) { inData = true; yield return Split(trimmed); }
                continue;
            }
            if (trimmed.Length == 0) continue;
            yield return Split(trimmed);
        }
    }

    // `-filters` has no separator line; the legend uses "= " lines, data rows have 3 flag chars + name + "A->A".
    private static bool LooksLikeFilterRow(string trimmed)
    {
        var t = Split(trimmed);
        return t.Length >= 3 && t[0].Length == 3 && t[0].All(c => "TSC.".Contains(c)) && t[2].Contains("->");
    }

    private static string[] Split(string line) =>
        line.Split((char[]?)null, 4, StringSplitOptions.RemoveEmptyEntries);

    // ---------- detection ----------

    public static async Task<FfmpegCapabilities> DetectAsync(string ffmpegPath, CancellationToken ct = default)
    {
        static Task<ProcessResult> Run(string exe, CancellationToken ct, params string[] args)
            => ProcessRunner.RunAsync(exe, new[] { "-hide_banner" }.Concat(args), ct);

        var version = Run(ffmpegPath, ct, "-version");
        var encoders = Run(ffmpegPath, ct, "-encoders");
        var decoders = Run(ffmpegPath, ct, "-decoders");
        var muxers = Run(ffmpegPath, ct, "-muxers");
        var filters = Run(ffmpegPath, ct, "-filters");
        var hw = Run(ffmpegPath, ct, "-hwaccels");
        await Task.WhenAll(version, encoders, decoders, muxers, filters, hw).ConfigureAwait(false);

        var v = ParseVersion(version.Result.StdOut);
        return new FfmpegCapabilities
        {
            Path = ffmpegPath,
            Version = v,
            MajorVersion = ParseMajor(v),
            Encoders = ParseCodecList(encoders.Result.StdOut),
            Decoders = ParseCodecList(decoders.Result.StdOut),
            Muxers = ParseMuxers(muxers.Result.StdOut),
            Filters = ParseFilters(filters.Result.StdOut),
            HardwareAccelerations = ParseHwAccels(hw.Result.StdOut),
        };
    }
}
