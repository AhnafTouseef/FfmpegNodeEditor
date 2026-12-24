using System.Globalization;
using NodeEditor.Media;

namespace NodeEditor.Core.Library;

public static class StandardNodeIds
{
    public const string MediaInput = "media.input";
    public const string SelectVideo = "stream.select_video";
    public const string SeparateVideo = "stream.separate_video";
    public const string SeparateAudio = "stream.separate_audio";
    public const string SeparateSubtitle = "stream.separate_subtitle";
    public const string SeparateData = "stream.separate_data";
    public const string SeparateAttachments = "stream.separate_attachments";
    public const string SelectAudio = "stream.select_audio";
    public const string SelectSubtitle = "stream.select_subtitle";
    public const string DecodeVideo = "stream.decode_video";
    public const string DecodeAudio = "stream.decode_audio";
    public const string VideoScale = "video.scale";
    public const string AudioVolume = "audio.volume";
    public const string EncodeVideo = "encode.video";
    public const string EncodeAudio = "encode.audio";
    public const string ClipTrim = "clip.trim";
    public const string ClipConcat = "clip.concat";
    public const string ClipExport = "clip.export";
    public const string OutputMux = "output.mux";
}

/// <summary>How a Stream Selector picks one stream out of a collection.</summary>
public static class StreamSelector
{
    public const string Position = "position";
    public const string Index = "index";
    public const string Language = "language";
    public const string Title = "title";
    public const string Default = "default";

    /// <summary>
    /// Picks from <paramref name="candidates"/> (all streams of the right kind, in file order) using
    /// real stream information. Returns null with a reason when nothing matches.
    /// </summary>
    public static StreamInfo? Resolve(IReadOnlyList<StreamInfo> candidates, string mode, string value, out string? problem)
    {
        problem = null;
        switch (mode)
        {
            case Position:
                if (!TryInt(value, out var n) || n < 1) { problem = "The track number must be 1 or higher."; return null; }
                var byPos = n <= candidates.Count ? candidates[n - 1] : null;
                if (byPos is null) problem = $"There is no track number {n}; the file has {candidates.Count}.";
                return byPos;

            case Index:
                if (!TryInt(value, out var idx) || idx < 0) { problem = "The stream index must be 0 or higher."; return null; }
                var byIdx = candidates.FirstOrDefault(s => s.Index == idx);
                if (byIdx is null) problem = $"Stream {idx} does not exist or is not of this kind.";
                return byIdx;

            case Language:
                if (string.IsNullOrWhiteSpace(value)) { problem = "Enter a language code such as eng or jpn."; return null; }
                var byLang = candidates.FirstOrDefault(s => string.Equals(s.Language, value.Trim(), StringComparison.OrdinalIgnoreCase));
                if (byLang is null) problem = $"No stream is tagged with language '{value.Trim()}'.";
                return byLang;

            case Title:
                if (string.IsNullOrWhiteSpace(value)) { problem = "Enter the stream title to look for."; return null; }
                var byTitle = candidates.FirstOrDefault(s => string.Equals(s.Title, value.Trim(), StringComparison.OrdinalIgnoreCase));
                if (byTitle is null) problem = $"No stream has the title '{value.Trim()}'.";
                return byTitle;

            case Default:
                var def = candidates.FirstOrDefault(s => s.Disposition.Default);
                if (def is null) problem = "No stream is flagged as the default one.";
                return def;

            default:
                problem = $"Unknown selection mode '{mode}'.";
                return null;
        }
    }

    /// <summary>
    /// A stream specifier (the part after "&lt;input&gt;:") that selects without knowing the file,
    /// for example <c>a:1</c> or <c>a:m:language:eng</c>. Null with a reason when that is impossible.
    /// </summary>
    public static string? SymbolicSpecifier(MediaKind kind, string mode, string value, out string? problem)
    {
        problem = null;
        var letter = kind.Letter();
        switch (mode)
        {
            case Position:
                if (!TryInt(value, out var n) || n < 1) { problem = "The track number must be 1 or higher."; return null; }
                return $"{letter}:{n - 1}";
            case Index:
                if (!TryInt(value, out var idx) || idx < 0) { problem = "The stream index must be 0 or higher."; return null; }
                return idx.ToString(CultureInfo.InvariantCulture);
            case Language:
                if (string.IsNullOrWhiteSpace(value)) { problem = "Enter a language code such as eng or jpn."; return null; }
                return $"{letter}:m:language:{value.Trim()}";
            case Title:
                if (string.IsNullOrWhiteSpace(value)) { problem = "Enter the stream title to look for."; return null; }
                if (value.Contains(':')) { problem = "A title containing ':' cannot be used without inspecting the file."; return null; }
                return $"{letter}:m:title:{value.Trim()}";
            case Default:
                problem = "Selecting the default track needs the file's real stream flags, which are not available here.";
                return null;
            default:
                problem = $"Unknown selection mode '{mode}'.";
                return null;
        }
    }

    private static bool TryInt(string s, out int v) =>
        int.TryParse(s?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
}

/// <summary>What a container can hold. Intentionally small and conservative: only combinations FFmpeg really rejects are errors.</summary>
public sealed record ContainerInfo(
    string Extension, string Muxer, string DisplayName,
    bool AudioOnly = false,
    IReadOnlySet<string>? VideoCodecs = null,
    IReadOnlySet<string>? AudioCodecs = null,
    bool SupportsFastStart = false);

public static class ContainerRules
{
    private static readonly Dictionary<string, ContainerInfo> Containers = new[]
    {
        new ContainerInfo("mp4", "mp4", "MP4", SupportsFastStart: true),
        new ContainerInfo("mov", "mov", "QuickTime MOV", SupportsFastStart: true),
        new ContainerInfo("mkv", "matroska", "Matroska (MKV)"),
        new ContainerInfo("webm", "webm", "WebM",
            VideoCodecs: new HashSet<string> { "vp8", "vp9", "av1" },
            AudioCodecs: new HashSet<string> { "vorbis", "opus" }),
        new ContainerInfo("avi", "avi", "AVI"),
        new ContainerInfo("ts", "mpegts", "MPEG transport stream"),
        new ContainerInfo("mp3", "mp3", "MP3", AudioOnly: true, AudioCodecs: new HashSet<string> { "mp3" }),
        new ContainerInfo("m4a", "ipod", "M4A audio", AudioOnly: true, AudioCodecs: new HashSet<string> { "aac", "alac", "ac3", "eac3" }),
        new ContainerInfo("flac", "flac", "FLAC", AudioOnly: true, AudioCodecs: new HashSet<string> { "flac" }),
        new ContainerInfo("wav", "wav", "WAV", AudioOnly: true, AudioCodecs: new HashSet<string> { "pcm" }),
        new ContainerInfo("opus", "opus", "Ogg Opus", AudioOnly: true, AudioCodecs: new HashSet<string> { "opus" }),
    }.ToDictionary(c => c.Extension, StringComparer.OrdinalIgnoreCase);

    /// <summary>"Automatic" means the codec that belongs with the file type; anything else is used as chosen.</summary>
    public static string ResolveAudioCodec(string? choice, string path)
    {
        if (!string.IsNullOrEmpty(choice) && choice != "auto") return choice;
        return ExtensionOf(path) switch
        {
            "mp3" => "libmp3lame", "flac" => "flac", "wav" => "pcm_s16le", "opus" => "libopus",
            "ogg" or "oga" => "libvorbis", "ac3" => "ac3", _ => "aac",
        };
    }

    public static string? ExtensionOf(string path)
    {
        var ext = Path.GetExtension(path ?? "").TrimStart('.');
        return ext.Length == 0 ? null : ext.ToLowerInvariant();
    }

    public static ContainerInfo? ForPath(string path) =>
        ExtensionOf(path) is { } ext && Containers.TryGetValue(ext, out var c) ? c : null;

    /// <summary>Maps an encoder name (libx264, hevc_nvenc, libopus...) to the codec it produces.</summary>
    public static string? CodecFamily(string encoder)
    {
        if (string.IsNullOrWhiteSpace(encoder)) return null;
        var e = encoder.ToLowerInvariant();
        if (e.StartsWith("h264_") || e is "libx264" or "libx264rgb") return "h264";
        if (e.StartsWith("hevc_") || e is "libx265") return "hevc";
        if (e is "libvpx-vp9" || e.StartsWith("vp9_")) return "vp9";
        if (e is "libvpx") return "vp8";
        if (e is "libaom-av1" or "libsvtav1" or "librav1e" || e.StartsWith("av1_")) return "av1";
        if (e is "libopus" or "opus") return "opus";
        if (e is "libvorbis" or "vorbis") return "vorbis";
        if (e is "libmp3lame") return "mp3";
        if (e.StartsWith("pcm_")) return "pcm";
        return e; // aac, flac, ac3, mpeg4, prores_ks ... are their own family names
    }

    public static IEnumerable<string> VideoCodecProblems(ContainerInfo c, string encoder)
    {
        if (c.AudioOnly)
            yield return $"{c.DisplayName} files hold audio only, so they cannot contain video.";
        else if (c.VideoCodecs is { } allowed && CodecFamily(encoder) is { } fam && !allowed.Contains(fam))
            yield return $"{c.DisplayName} only accepts {string.Join("/", allowed.Select(Pretty))} video, but '{encoder}' produces {Pretty(fam)}.";
    }

    public static IEnumerable<string> AudioCodecProblems(ContainerInfo c, string encoder)
    {
        if (c.AudioCodecs is { } allowed && CodecFamily(encoder) is { } fam && !allowed.Contains(fam))
            yield return $"{c.DisplayName} only accepts {string.Join("/", allowed.Select(Pretty))} audio, but '{encoder}' produces {Pretty(fam)}.";
    }

    /// <summary>
    /// Subtitle formats differ a lot between containers: MP4/MOV take only mov_text, MKV takes everything except mov_text,
    /// WebM takes only WebVTT, and audio-only files take none. Returns the reason a codec cannot go in the container, or null.
    /// </summary>
    public static string? SubtitleProblem(ContainerInfo c, string? codec)
    {
        if (c.AudioOnly) return $"{c.DisplayName} files hold audio only, so they cannot contain subtitles.";
        if (string.IsNullOrWhiteSpace(codec) || codec == "copy") return null;
        var fam = codec.ToLowerInvariant() switch { "srt" => "subrip", "tx3g" => "mov_text", var x => x };
        switch (c.Extension)
        {
            case "mp4" or "mov":
                return fam == "mov_text" ? null : $"{c.DisplayName} only accepts MP4 text (mov_text) subtitles, but this one is {Subtitle(fam)}.";
            case "mkv":
                return fam == "mov_text" ? "Matroska (MKV) cannot hold MP4 text (mov_text) subtitles." : null;
            case "webm":
                return fam == "webvtt" ? null : $"WebM only accepts WebVTT subtitles, but this one is {Subtitle(fam)}.";
            case "avi" or "ts":
                return fam is "subrip" or "ass" or "ssa" or "mov_text" or "webvtt" ? $"{c.DisplayName} cannot hold text subtitles such as {Subtitle(fam)}." : null;
            default: return null;
        }
    }

    private static string Subtitle(string family) => family switch
    {
        "subrip" => "SubRip (srt)", "ass" or "ssa" => "ASS", "webvtt" => "WebVTT", "mov_text" => "mov_text",
        "hdmv_pgs_subtitle" => "PGS (picture based)", "dvd_subtitle" => "DVD (picture based)", _ => family,
    };

    private static string Pretty(string family) => family switch
    {
        "h264" => "H.264", "hevc" => "H.265", "vp8" => "VP8", "vp9" => "VP9", "av1" => "AV1",
        "aac" => "AAC", "opus" => "Opus", "vorbis" => "Vorbis", "mp3" => "MP3", "flac" => "FLAC", "pcm" => "PCM",
        _ => family,
    };
}

/// <summary>Which encoder settings are meaningful per codec family. Shared by validation and the FFmpeg compiler.</summary>
public static class EncoderRules
{
    public static bool IsLossyAudio(string encoder) =>
        ContainerRules.CodecFamily(encoder) is "aac" or "opus" or "vorbis" or "mp3" or "ac3";

    /// <summary>The valid CRF/CQ range for a video encoder, or null when this tool does not know.</summary>
    public static (int Min, int Max)? QualityRange(string encoder) => ContainerRules.CodecFamily(encoder) switch
    {
        "h264" or "hevc" => (0, 51),
        "vp9" or "av1" => (0, 63),
        _ => null,
    };

    /// <summary>Only the x264/x265 families use the named presets (ultrafast .. veryslow).</summary>
    public static bool UsesNamedPreset(string encoder) => encoder is "libx264" or "libx265";
}
