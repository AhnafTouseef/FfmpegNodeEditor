using NodeEditor.Media;

namespace NodeEditor.Core.Sockets;

/// <summary>What kind of data a socket carries, ignoring which media kind and how many items.</summary>
public enum DataForm
{
    /// <summary>A complete media asset: its streams, timing and metadata travel together.</summary>
    Clip,
    /// <summary>Compressed, still-encoded stream(s). Can be remuxed (copied) but not filtered.</summary>
    Encoded,
    /// <summary>Raw decoded video frames or audio samples. Can be filtered, must be encoded to be stored.</summary>
    Decoded,
    Chapters,
    Metadata,
}

public enum Cardinality
{
    /// <summary>Exactly one item.</summary>
    One,
    /// <summary>A collection of zero, one or many items.</summary>
    Many,
}

/// <summary>
/// The type of a socket. Deliberately finer than "video" / "audio": a connection is only valid when
/// the <see cref="Form"/>, <see cref="Media"/> kind and <see cref="Cardinality"/> all fit.
/// </summary>
public readonly record struct SocketType(DataForm Form, MediaKind Media, Cardinality Cardinality)
{
    public static SocketType Clip => new(DataForm.Clip, MediaKind.None, Cardinality.One);

    /// <summary>One encoded stream of the given kind (use <see cref="MediaKind.Any"/> on inputs that accept every kind).</summary>
    public static SocketType Stream(MediaKind kind) => new(DataForm.Encoded, kind, Cardinality.One);

    /// <summary>A collection of encoded streams of the given kind.</summary>
    public static SocketType Collection(MediaKind kind) => new(DataForm.Encoded, kind, Cardinality.Many);

    public static SocketType DecodedVideo => new(DataForm.Decoded, MediaKind.Video, Cardinality.One);
    public static SocketType DecodedAudio => new(DataForm.Decoded, MediaKind.Audio, Cardinality.One);
    public static SocketType Chapters => new(DataForm.Chapters, MediaKind.None, Cardinality.Many);
    public static SocketType Metadata => new(DataForm.Metadata, MediaKind.None, Cardinality.One);

    /// <summary>Stable identifier, also the key of this type's documentation entry (<c>socket/{Id}</c>).</summary>
    public string Id => Form switch
    {
        DataForm.Clip => "clip",
        DataForm.Encoded => (Cardinality == Cardinality.Many ? "collection:" : "stream:") + Media.Noun(),
        DataForm.Decoded => "decoded:" + Media.Noun(),
        DataForm.Chapters => "chapters",
        DataForm.Metadata => "metadata",
        _ => "unknown",
    };

    public string DisplayName => Form switch
    {
        DataForm.Clip => "Complete Media Clip",
        DataForm.Encoded when Cardinality == Cardinality.Many => $"{Cap(Media)} Stream Collection",
        DataForm.Encoded => $"{Cap(Media)} Stream",
        DataForm.Decoded when Media == MediaKind.Video => "Decoded Video Frames",
        DataForm.Decoded when Media == MediaKind.Audio => "Decoded Audio Samples",
        DataForm.Decoded => $"Decoded {Cap(Media)}",
        DataForm.Chapters => "Chapter Collection",
        DataForm.Metadata => "Media Metadata",
        _ => "Unknown",
    };

    public override string ToString() => DisplayName;

    private static string Cap(MediaKind k) => k == MediaKind.Any ? "Any" : char.ToUpperInvariant(k.Noun()[0]) + k.Noun()[1..];
}
