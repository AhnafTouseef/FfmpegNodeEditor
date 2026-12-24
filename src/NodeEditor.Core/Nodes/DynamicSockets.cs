using System.Globalization;
using NodeEditor.Core.Sockets;
using NodeEditor.Media;

namespace NodeEditor.Core.Nodes;

/// <summary>
/// Describes a node whose input sockets grow as the user connects things (the "dynamic add socket", DAS: a dashed, dark-grey socket under the
/// last real one). Connecting a noodle to the DAS makes a real socket there and a fresh DAS appears below it. Sockets are never removed by
/// disconnecting; the node's N panel removes them.
/// </summary>
/// <remarks>
/// Two shapes exist. A <em>counted</em> node has N sockets of one type (Join Strings: String 1..N); the hidden <see cref="Setting"/> holds N.
/// A <em>kinded</em> node takes streams of several kinds (Combine Streams into Clip); the hidden <see cref="Setting"/> holds the ordered
/// list of socket ids ("video1,audio1,subtitle1") and the DAS takes any kind in <see cref="Kinds"/>.
/// </remarks>
public sealed record DynamicInputSpec
{
    public const int DefaultMax = 32;
    /// <summary>Stored in a kinded node's list when every socket was removed (an empty setting would mean "never set").</summary>
    public const string EmptyList = "-";

    /// <summary>The hidden setting that stores the count (counted) or the id list (kinded).</summary>
    public required string Setting { get; init; }
    public int Min { get; init; }
    public int Max { get; init; } = DefaultMax;

    /// <summary>Counted shape: the id of socket number n (1-based).</summary>
    public Func<int, string>? IdOf { get; init; }

    /// <summary>Kinded shape: the stream kinds the DAS accepts. Null means counted.</summary>
    public IReadOnlyList<MediaKind>? Kinds { get; init; }

    /// <summary>Kinded shape: the sockets a new node starts with.</summary>
    public string DefaultList { get; init; } = "";

    /// <summary>What a socket is called in messages ("clip", "string").</summary>
    public string Noun { get; init; } = "socket";

    public bool IsKinded => Kinds is not null;

    // ------------------------------------------------------------------ kinded helpers

    public static string PrefixOf(MediaKind kind) => kind switch
    {
        MediaKind.Video => "video", MediaKind.Audio => "audio", MediaKind.Subtitle => "subtitle",
        MediaKind.Data => "data", MediaKind.Attachment => "attachment", _ => "stream",
    };

    public static string TitleOf(MediaKind kind) => kind switch
    {
        MediaKind.Video => "Video", MediaKind.Audio => "Audio", MediaKind.Subtitle => "Subtitle",
        MediaKind.Data => "Data", MediaKind.Attachment => "Attachment", _ => "Stream",
    };

    /// <summary>"audio2" gives (Audio, 2).</summary>
    public static bool TryParseKinded(string id, out MediaKind kind, out int number)
    {
        foreach (var k in new[] { MediaKind.Video, MediaKind.Audio, MediaKind.Subtitle, MediaKind.Data, MediaKind.Attachment })
        {
            var p = PrefixOf(k);
            if (id.Length > p.Length && id.StartsWith(p, StringComparison.Ordinal)
                && int.TryParse(id.AsSpan(p.Length), NumberStyles.None, CultureInfo.InvariantCulture, out number) && number >= 1)
            { kind = k; return true; }
        }
        kind = MediaKind.None; number = 0;
        return false;
    }

    /// <summary>The ordered socket ids of a kinded node.</summary>
    public IReadOnlyList<string> Ids(SettingsReader settings)
    {
        var text = settings.HasValue(Setting) ? settings.String(Setting) : DefaultList;
        if (text == EmptyList) return Array.Empty<string>();
        return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => TryParseKinded(t, out var k, out _) && Kinds!.Contains(k)).Distinct().Take(Max).ToList();
    }

    public PortDefinition KindedPort(string id)
    {
        TryParseKinded(id, out var kind, out var n);
        return new PortDefinition(id, $"{TitleOf(kind)} {n}", SocketType.Stream(kind), Optional: true) { Help = $"One {kind.Noun()} stream. Connect a {kind.Noun()} stream here." };
    }

    public IReadOnlyList<PortDefinition> KindedPorts(SettingsReader settings) => Ids(settings).Select(KindedPort).ToList();

    /// <summary>The id the next socket of <paramref name="kind"/> gets in a kinded node whose sockets are <paramref name="existing"/>.</summary>
    public static string NextId(IEnumerable<string> existing, MediaKind kind)
    {
        var highest = 0;
        foreach (var id in existing) if (TryParseKinded(id, out var k, out var n) && k == kind) highest = Math.Max(highest, n);
        return PrefixOf(kind) + (highest + 1).ToString(CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------ shared

    /// <summary>The number of sockets a node has now (not counting the DAS).</summary>
    public int Count(SettingsReader settings) =>
        IsKinded ? Ids(settings).Count : Math.Clamp(settings.Int(Setting), Min, Max);

    /// <summary>The ids of the sockets a node has now, in the order they are drawn.</summary>
    public IReadOnlyList<string> CurrentIds(SettingsReader settings) =>
        IsKinded ? Ids(settings) : Enumerable.Range(1, Count(settings)).Select(IdOf!).ToList();

    /// <summary>Counted shape: the type of every socket (and so of the DAS).</summary>
    public SocketType SocketType { get; init; }

    /// <summary>The type the DAS shows and checks a noodle against: the node's socket type, or "any stream" for a kinded node.</summary>
    public SocketType DasType => IsKinded ? SocketType.Stream(MediaKind.Any) : SocketType;
}
