using NodeEditor.Media;

namespace NodeEditor.Ffmpeg;

/// <summary>
/// A stream reference inside an FFmpeg command: either an input stream specifier such as
/// <c>0:2</c> or <c>1:a:m:language:eng</c>, or the label of a filtergraph output such as <c>v3</c>.
/// </summary>
/// <param name="MayBeMissing">A stream that was only assumed to exist because the file was not inspected (Developer mode): when mapped directly it is mapped with FFmpeg's "?" so a file without it still works.</param>
/// <param name="Origin">
/// For a filter output: the input stream it ultimately derives from (e.g. <c>0:2</c>). FFmpeg does not carry a
/// stream's language/title through a filter, so the output step copies those tags back from the origin.
/// </param>
public sealed record MediaRef(string Pad, bool IsFilterOutput, string? Origin = null, bool MayBeMissing = false)
{
    /// <summary>A filter output produced from this stream; remembers where the data originally came from.</summary>
    public MediaRef Derive(string label) => new(label, true, Origin ?? (IsFilterOutput ? null : Pad));

    /// <summary>The input stream this data came from: itself when mapped directly, otherwise the remembered origin.</summary>
    public string? OriginPad => IsFilterOutput ? Origin : Pad;

    /// <summary>As the input of a filter: always bracketed, e.g. <c>[0:2]</c> or <c>[v3]</c>.</summary>
    public string AsFilterInput => $"[{Pad}]";

    /// <summary>As the argument of <c>-map</c>: filter outputs are bracketed, input streams are not.</summary>
    public string AsMapArgument => IsFilterOutput ? $"[{Pad}]" : MayBeMissing ? Pad + "?" : Pad;
}

/// <summary>What is known about a clip's pictures and sound. Null means "not known".</summary>
public sealed record ClipFormat(
    int? Width, int? Height, double? Fps, string? FpsText,
    string? SampleAspectRatio, int? SampleRate, int? Channels, double? Duration = null);

/// <summary>The value flowing along a connection while compiling. One subtype per socket form.</summary>
public abstract record CompiledValue;

/// <summary>A whole clip: its picture and sound as decoded-capable references plus what is known about their format.</summary>
public sealed record ClipValue(MediaRef? Video, MediaRef? Audio, ClipFormat Format) : CompiledValue
{
    /// <summary>Streams beyond the first video and audio (more tracks, subtitles, data, attachments, chapters, tags) made by Combine Streams into Clip. Only Export Clip writes them.</summary>
    public ClipExtras? Extras { get; init; }
}

/// <summary>Everything a combined clip carries besides its picture and sound.</summary>
public sealed record ClipExtras(IReadOnlyList<EncodedStreamValue> Streams, ChaptersValue? Chapters, MetadataValue? Metadata);

/// <summary>
/// The streams of one kind in an input file. <paramref name="Known"/> holds the real streams when the
/// file was inspected, otherwise it is null and selections are expressed symbolically.
/// </summary>
public sealed record StreamCollectionValue(int InputIndex, MediaKind Kind, IReadOnlyList<StreamInfo>? Known) : CompiledValue
{
    /// <summary>Set by the Combine Streams nodes: single streams (possibly from different files) gathered in socket order. InputIndex is -1 then.</summary>
    public IReadOnlyList<EncodedStreamValue>? Members { get; init; }

    /// <summary>The length of the whole file; handed to the single streams picked from this collection.</summary>
    public double? ContainerDuration { get; init; }
}

/// <summary>How a stream is written to the output: <c>-c:v:0 libx264 -crf:v:0 20 ...</c>.</summary>
public sealed record EncoderSpec(MediaKind Kind, IReadOnlyList<KeyValuePair<string, string>> Options, IReadOnlyList<string> ExtraArguments);

/// <summary>An encoded stream. <paramref name="Encoder"/> null means "copy the stream unchanged".</summary>
/// <param name="KnownCodec">The codec of a copied stream when the file was inspected (e.g. subrip); null when unknown.</param>
public sealed record EncodedStreamValue(MediaRef Source, MediaKind Kind, EncoderSpec? Encoder, string? KnownCodec = null) : CompiledValue
{
    /// <summary>What the inspected file says about this very stream (size, frame rate, sample rate…). Null when the file was not inspected. Decode copies it into the decoded value so later nodes know the frame rate.</summary>
    public StreamInfo? Info { get; init; }

    /// <summary>The length of the whole file, used when the stream itself does not say how long it is (MKV and WebM streams usually do not).</summary>
    public double? ContainerDuration { get; init; }

    /// <summary>The format a decoded copy of this stream carries.</summary>
    public ClipFormat? DecodedFormat() => Info is not { } i ? null
        : Kind == MediaKind.Video ? new ClipFormat(i.Width, i.Height, i.FrameRate, i.FrameRateText, i.SampleAspectRatio, null, null, i.DurationSeconds ?? ContainerDuration)
        : Kind == MediaKind.Audio ? new ClipFormat(null, null, null, null, null, i.SampleRate, i.Channels, i.DurationSeconds ?? ContainerDuration)
        : null;
}

/// <summary>Raw frames or samples, ready for filtering or encoding.</summary>
/// <param name="Format">What is known about the frames or samples (size, frame rate, sample rate, duration), carried along so later nodes can adapt to it.</param>
public sealed record DecodedValue(MediaRef Ref, MediaKind Kind, ClipFormat? Format = null) : CompiledValue;

/// <summary>A plain number a node worked out while compiling (the Trim node's start and end time), for Number sockets.</summary>
public sealed record NumberValue(double Value) : CompiledValue;

public sealed record ChaptersValue(int InputIndex) : CompiledValue;
public sealed record MetadataValue(int InputIndex) : CompiledValue;
