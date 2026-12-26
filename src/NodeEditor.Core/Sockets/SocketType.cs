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
    /// <summary>A number (a size, a length of time, a count). Made by Math and Time Convert nodes.</summary>
    Number,
    /// <summary>A piece of text (a file name, a folder, a caption). Made by the String node and the converters.</summary>
    Text,
    /// <summary>A moment or a length of time, kept in seconds. Made by Time Convert, Make Time, Timecode Math and the Trim node; read as hours, minutes, seconds, frames or text by the converters.</summary>
    Time,
    /// <summary>Only on an input: takes any picture-or-sound socket (a clip, a stream, frames, samples, whole or single). The Viewer's input.</summary>
    Any,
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
    public static SocketType Number => new(DataForm.Number, MediaKind.None, Cardinality.One);
    public static SocketType Text => new(DataForm.Text, MediaKind.None, Cardinality.One);
    public static SocketType Time => new(DataForm.Time, MediaKind.None, Cardinality.One);
    /// <summary>An input that accepts whatever carries picture or sound. Only the Viewer uses it.</summary>
    public static SocketType Anything => new(DataForm.Any, MediaKind.Any, Cardinality.One);

    /// <summary>Stable identifier, also the key of this type's documentation entry (<c>socket/{Id}</c>).</summary>
    public string Id => Form switch
    {
        DataForm.Clip => "clip",
        DataForm.Encoded => (Cardinality == Cardinality.Many ? "collection:" : "stream:") + Media.Noun(),
        DataForm.Decoded => "decoded:" + Media.Noun(),
        DataForm.Chapters => "chapters",
        DataForm.Metadata => "metadata",
        DataForm.Number => "number",
        DataForm.Text => "text",
        DataForm.Time => "time",
        DataForm.Any => "any",
        _ => "unknown",
    };

    /// <summary>The name users see. It comes from the shared <see cref="SocketAppearances"/> definitions so every label agrees.</summary>
    public string DisplayName => SocketAppearances.For(this).DisplayName;

    /// <summary>Colour, shape, cardinality and tooltip text for this type.</summary>
    public SocketAppearance Appearance => SocketAppearances.For(this);

    public override string ToString() => DisplayName;

}
