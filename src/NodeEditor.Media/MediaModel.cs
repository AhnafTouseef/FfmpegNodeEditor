using System.Globalization;

namespace NodeEditor.Media;

/// <summary>
/// The kind of media a stream carries. <see cref="None"/> and <see cref="Any"/> are socket-level
/// markers: None = "not a stream" (clips, chapters, metadata), Any = wildcard on an input socket.
/// </summary>
public enum MediaKind
{
    None = 0,
    Video,
    Audio,
    Subtitle,
    Data,
    Attachment,
    Any,
}

public static class MediaKindExtensions
{
    /// <summary>FFmpeg stream-specifier letter (v, a, s, d, t).</summary>
    public static string Letter(this MediaKind kind) => kind switch
    {
        MediaKind.Video => "v",
        MediaKind.Audio => "a",
        MediaKind.Subtitle => "s",
        MediaKind.Data => "d",
        MediaKind.Attachment => "t",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "This media kind has no FFmpeg stream specifier letter."),
    };

    public static string Noun(this MediaKind kind) => kind switch
    {
        MediaKind.Video => "video",
        MediaKind.Audio => "audio",
        MediaKind.Subtitle => "subtitle",
        MediaKind.Data => "data",
        MediaKind.Attachment => "attachment",
        MediaKind.Any => "media",
        _ => "unknown",
    };

    public static MediaKind FromFfprobe(string? codecType) => codecType?.ToLowerInvariant() switch
    {
        "video" => MediaKind.Video,
        "audio" => MediaKind.Audio,
        "subtitle" => MediaKind.Subtitle,
        "data" => MediaKind.Data,
        "attachment" => MediaKind.Attachment,
        _ => MediaKind.Data,
    };
}

/// <summary>Disposition flags FFprobe reports for a stream (default, forced, attached_pic, ...).</summary>
public sealed class StreamDisposition
{
    public static readonly StreamDisposition None = new(new Dictionary<string, bool>());

    private readonly IReadOnlyDictionary<string, bool> _flags;

    public StreamDisposition(IReadOnlyDictionary<string, bool> flags) => _flags = flags;

    public IReadOnlyDictionary<string, bool> Flags => _flags;
    public bool IsSet(string name) => _flags.TryGetValue(name, out var v) && v;

    public bool Default => IsSet("default");
    public bool Forced => IsSet("forced");
    public bool AttachedPicture => IsSet("attached_pic");
    public bool Comment => IsSet("comment");
    public bool HearingImpaired => IsSet("hearing_impaired");
}

/// <summary>One stream inside a container, as reported by FFprobe.</summary>
public sealed class StreamInfo
{
    /// <summary>Absolute stream index within the file (what FFmpeg calls <c>0:N</c>).</summary>
    public int Index { get; init; }
    public MediaKind Kind { get; init; }
    /// <summary>Zero-based position among streams of the same kind (<c>0:a:N</c>).</summary>
    public int KindIndex { get; init; }

    public string? CodecName { get; init; }
    public string? CodecLongName { get; init; }
    public string? Profile { get; init; }

    // Video
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? PixelFormat { get; init; }
    public string? SampleAspectRatio { get; init; }
    /// <summary>Average frame rate as FFprobe's rational text, e.g. "30000/1001".</summary>
    public string? FrameRateText { get; init; }
    public double? FrameRate { get; init; }

    // Audio
    public int? SampleRate { get; init; }
    public int? Channels { get; init; }
    public string? ChannelLayout { get; init; }
    public string? SampleFormat { get; init; }

    public long? BitRate { get; init; }
    public double? DurationSeconds { get; init; }
    public long? FrameCount { get; init; }

    public string? Language => Tag("language");
    public string? Title => Tag("title");

    public StreamDisposition Disposition { get; init; } = StreamDisposition.None;
    public IReadOnlyDictionary<string, string> Tags { get; init; } = EmptyTags.Instance;

    public string? Tag(string key) => Tags.TryGetValue(key, out var v) ? v : null;

    /// <summary>Short human description, e.g. "audio #1 (stream 2): eng \"Commentary\" aac 2ch 48000Hz".</summary>
    public string Describe()
    {
        var parts = new List<string> { $"{Kind.Noun()} #{KindIndex + 1} (stream {Index})" };
        var tail = new List<string>();
        if (!string.IsNullOrWhiteSpace(Language)) tail.Add(Language!);
        if (!string.IsNullOrWhiteSpace(Title)) tail.Add($"\"{Title}\"");
        if (CodecName != null) tail.Add(CodecName);
        if (Kind == MediaKind.Video && Width is { } w && Height is { } h) tail.Add($"{w}x{h}");
        if (Kind == MediaKind.Audio)
        {
            if (Channels is { } c) tail.Add($"{c}ch");
            if (SampleRate is { } sr) tail.Add($"{sr.ToString(CultureInfo.InvariantCulture)}Hz");
        }
        if (Disposition.Default) tail.Add("default");
        if (Disposition.Forced) tail.Add("forced");
        return tail.Count == 0 ? parts[0] : parts[0] + ": " + string.Join(' ', tail);
    }
}

internal static class EmptyTags
{
    public static readonly IReadOnlyDictionary<string, string> Instance =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

public sealed class ChapterInfo
{
    public long Id { get; init; }
    public double StartSeconds { get; init; }
    public double EndSeconds { get; init; }
    public string? Title { get; init; }
}

/// <summary>Everything FFprobe knows about one media file.</summary>
public sealed class MediaInfo
{
    public string Path { get; init; } = "";
    public string? FormatName { get; init; }
    public string? FormatLongName { get; init; }
    public double? DurationSeconds { get; init; }
    public long? BitRate { get; init; }
    public long? SizeBytes { get; init; }
    public IReadOnlyDictionary<string, string> Tags { get; init; } = EmptyTags.Instance;
    public IReadOnlyList<StreamInfo> Streams { get; init; } = Array.Empty<StreamInfo>();
    public IReadOnlyList<ChapterInfo> Chapters { get; init; } = Array.Empty<ChapterInfo>();

    public IEnumerable<StreamInfo> OfKind(MediaKind kind) => Streams.Where(s => s.Kind == kind);

    /// <summary>
    /// The video stream FFmpeg-style editing treats as "the" picture: the first video stream that
    /// is a real video (cover art stored as an attached picture is skipped).
    /// </summary>
    public StreamInfo? PrimaryVideo =>
        OfKind(MediaKind.Video).FirstOrDefault(s => !s.Disposition.AttachedPicture);

    public StreamInfo? PrimaryAudio => OfKind(MediaKind.Audio).FirstOrDefault();
}
