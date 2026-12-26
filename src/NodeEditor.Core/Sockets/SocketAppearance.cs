using NodeEditor.Media;

namespace NodeEditor.Core.Sockets;

/// <summary>How a socket is drawn: a circle for one item, a diamond for a combined collection.</summary>
public enum SocketShape { Circle, Diamond }

/// <summary>
/// Everything the interface needs to know about one kind of socket, in one place: what it is called, its colour,
/// its shape, whether it carries one item or a collection, and what to tell the user when they hover it.
/// Colour and shape are purely visual: connection rules stay in <see cref="SocketCompatibility"/>.
/// </summary>
public sealed record SocketAppearance(
    string Key,
    string DisplayName,
    string ColorHex,
    SocketShape Shape,
    Cardinality Cardinality,
    string Description)
{
    /// <summary>True when the colour is so light that it needs a dark outline to be seen on a pale background.</summary>
    public bool NeedsOutline => Luminance(ColorHex) > 0.80;

    /// <summary>True when the colour is so dark that it would vanish into a dark node, so the socket gets a light rim.</summary>
    public bool IsDark => Luminance(ColorHex) < 0.12;

    /// <summary>"Collection" or "Individual value": the one-word answer to "what does this socket carry?".</summary>
    public string CardinalityText => Cardinality == Cardinality.Many ? "Collection (combined)" : "Individual item";

    /// <summary>What a hover tooltip shows: the type, its cardinality, and what it is.</summary>
    public string Tooltip => $"{DisplayName}\n{CardinalityText}\n{Description}";

    public static double Luminance(string hex)
    {
        var (r, g, b) = Rgb(hex);
        return (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
    }

    public static (int R, int G, int B) Rgb(string hex)
    {
        var h = hex.TrimStart('#');
        return (Convert.ToInt32(h[0..2], 16), Convert.ToInt32(h[2..4], 16), Convert.ToInt32(h[4..6], 16));
    }
}

/// <summary>
/// The shared socket-type definitions. Every colour, shape and name in the editor (sockets, connection lines, tooltips,
/// feedback sentences) comes from here, so a type looks the same on every node and on both ends of a line.
/// New types are added with <see cref="Register"/> or <see cref="AddRule"/> without touching any node.
/// </summary>
public static class SocketAppearances
{
    // ---- the colours, exactly as specified (the "new improved palette")
    public const string MediaClip = "#A875D0";
    public const string CombinedVideo = "#0F0C88";
    public const string SingleVideo = CombinedVideo;     // the shape (circle / diamond) says "one" or "many"; the colour only says what kind of data
    public const string CombinedAudio = "#27A65B";
    public const string SingleAudio = CombinedAudio;
    public const string VideoFrames = "#13D1CA";
    public const string AudioSamples = "#35E635";
    public const string Subtitle = "#FFCC33";
    public const string DataStream = "#5C0000";
    public const string Chapters = "#FF0000";
    public const string Metadata = "#66612E";
    public const string Attachments = "#CC0033";
    public const string AnyStream = "#E5E7EB";
    // Plain values (not media)
    public const string NumberValue = "#FF6600";
    public const string TextValue = "#FF99FF";
    public const string TimeValue = "#008383";
    // Not in the palette; chosen so it cannot be mistaken for any listed colour.
    public const string OnlineStream = "#5AA0FF";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, SocketAppearance> ByKey = new(StringComparer.Ordinal);
    private static readonly List<(Func<SocketType, bool> Matches, Func<SocketType, string> Key)> Computed = new();

    static SocketAppearances()
    {
        Define("clip", "Media Clip", MediaClip, SocketShape.Circle, Cardinality.One,
            "A whole media item with its streams, timing and metadata together.");
        Define("video-streams", "Combined Video Streams", CombinedVideo, SocketShape.Diamond, Cardinality.Many,
            "All the video streams of a clip, still encoded, travelling as one bundle.");
        Define("video-stream", "Single Video Stream", SingleVideo, SocketShape.Circle, Cardinality.One,
            "One encoded video stream.");
        Define("audio-streams", "Combined Audio Streams", CombinedAudio, SocketShape.Diamond, Cardinality.Many,
            "All the audio streams of a clip, still encoded, travelling as one bundle.");
        Define("audio-stream", "Single Audio Stream", SingleAudio, SocketShape.Circle, Cardinality.One,
            "One encoded audio stream.");
        // The existing decoded-video socket carries every frame of a stream in order, so it is drawn as a collection.
        Define("video-frames", "Video Frames", VideoFrames, SocketShape.Diamond, Cardinality.Many,
            "The decoded pictures of a video stream, in order. Filters work on these.");
        Define("video-frame", "Single Video Frame", VideoFrames, SocketShape.Circle, Cardinality.One,
            "One decoded picture.");
        Define("audio-samples", "Audio Samples", AudioSamples, SocketShape.Diamond, Cardinality.Many,
            "The decoded sound of an audio stream, in order. Filters work on these.");
        Define("subtitle-stream", "Subtitle", Subtitle, SocketShape.Circle, Cardinality.One,
            "One subtitle or caption track.");
        Define("subtitle-streams", "Subtitle Tracks", Subtitle, SocketShape.Diamond, Cardinality.Many,
            "All the subtitle tracks of a clip, travelling as one bundle.");
        Define("data-stream", "Data Stream", DataStream, SocketShape.Circle, Cardinality.One,
            "One data track (timecode, telemetry and similar).");
        Define("data-streams", "Data Streams", DataStream, SocketShape.Diamond, Cardinality.Many,
            "All the data tracks of a clip, travelling as one bundle.");
        Define("chapters", "Chapters", Chapters, SocketShape.Diamond, Cardinality.Many,
            "The chapter markers of a clip.");
        Define("metadata", "Metadata", Metadata, SocketShape.Circle, Cardinality.One,
            "Title, artist, dates and other tags.");
        Define("attachment", "Attachment", Attachments, SocketShape.Circle, Cardinality.One,
            "One attached file (a font, cover art).");
        Define("attachments", "Attachments", Attachments, SocketShape.Diamond, Cardinality.Many,
            "All the files attached to a clip (fonts, cover art), travelling as one bundle.");
        Define("online-stream", "Online Stream", OnlineStream, SocketShape.Circle, Cardinality.One,
            "A live stream on a network address.");
        Define("any-stream", "Any Stream", AnyStream, SocketShape.Circle, Cardinality.One,
            "One encoded stream of any kind.");
        Define("any-streams", "Combined Streams (any kind)", AnyStream, SocketShape.Diamond, Cardinality.Many,
            "Any number of encoded streams of any kind.");
        Define("number", "Number", NumberValue, SocketShape.Circle, Cardinality.One,
            "A number: a size, a count, or a length of time in seconds.");
        Define("time", "Time", TimeValue, SocketShape.Circle, Cardinality.One,
            "A moment or a length of time (kept in seconds). Shown as hours:minutes:seconds, with milliseconds or frames.");
        Define("text", "Text", TextValue, SocketShape.Circle, Cardinality.One,
            "A piece of text: a file name, a folder, a path or a caption.");
        Define("anything", "Anything", AnyStream, SocketShape.Circle, Cardinality.One,
            "Takes any picture or sound: a clip, a stream or a collection, decoded or not.");
        Define("unknown", "Unknown type", "#CCCCCC", SocketShape.Circle, Cardinality.One, "A socket type this version does not know.");

        AddBuiltInRules();
    }

    private static string KeyForStream(SocketType t)
    {
        var many = t.Cardinality == Cardinality.Many;
        return t.Media switch
        {
            MediaKind.Video => many ? "video-streams" : "video-stream",
            MediaKind.Audio => many ? "audio-streams" : "audio-stream",
            MediaKind.Subtitle => many ? "subtitle-streams" : "subtitle-stream",
            MediaKind.Data => many ? "data-streams" : "data-stream",
            MediaKind.Attachment => many ? "attachments" : "attachment",
            MediaKind.Any => many ? "any-streams" : "any-stream",
            _ => "unknown",
        };
    }

    private static void AddRuleCore(Func<SocketType, bool> matches, string key) => Computed.Add((matches, _ => key));
    private static void AddRuleCore(Func<SocketType, bool> matches, Func<SocketType, string> key) => Computed.Add((matches, key));

    private static void Define(string key, string name, string color, SocketShape shape, Cardinality cardinality, string description) =>
        ByKey[key] = new SocketAppearance(key, name, color, shape, cardinality, description);

    /// <summary>Adds (or replaces) a type definition. Use this for a type that has no <see cref="SocketType"/> yet, or to restyle one.</summary>
    public static void Register(SocketAppearance appearance) { lock (Gate) ByKey[appearance.Key] = appearance; }

    /// <summary>Makes sockets that match <paramref name="matches"/> use the definition registered under <paramref name="key"/>. Newest rule wins.</summary>
    public static void AddRule(Func<SocketType, bool> matches, string key) { lock (Gate) Computed.Insert(0, (matches, _ => key)); }

    /// <summary>Removes rules added with <see cref="AddRule"/> (tests use this to leave the registry as they found it).</summary>
    public static void ResetRules() { lock (Gate) { Computed.Clear(); AddBuiltInRules(); } }

    private static void AddBuiltInRules()
    {
        AddRuleCore(t => t.Form == DataForm.Clip, "clip");
        AddRuleCore(t => t.Form == DataForm.Chapters, "chapters");
        AddRuleCore(t => t.Form == DataForm.Metadata, "metadata");
        AddRuleCore(t => t.Form == DataForm.Number, "number");
        AddRuleCore(t => t.Form == DataForm.Text, "text");
        AddRuleCore(t => t.Form == DataForm.Time, "time");
        AddRuleCore(t => t.Form == DataForm.Any, "anything");
        AddRuleCore(t => t.Form == DataForm.Decoded && t.Media == MediaKind.Video, "video-frames");
        AddRuleCore(t => t.Form == DataForm.Decoded && t.Media == MediaKind.Audio, "audio-samples");
        AddRuleCore(t => t.Form == DataForm.Encoded, t => KeyForStream(t));
    }

    /// <summary>The definition registered under a key, or null.</summary>
    public static SocketAppearance? Find(string key) { lock (Gate) return ByKey.GetValueOrDefault(key); }

    public static IReadOnlyList<SocketAppearance> All { get { lock (Gate) return ByKey.Values.OrderBy(a => a.Key, StringComparer.Ordinal).ToList(); } }

    /// <summary>The appearance of a socket type. Never null: an unrecognised type gets a neutral grey circle.</summary>
    public static SocketAppearance For(SocketType type)
    {
        lock (Gate)
        {
            foreach (var (matches, key) in Computed)
                if (matches(type) && ByKey.TryGetValue(key(type), out var found)) return found;
            return ByKey["unknown"];
        }
    }
}
