using System.Globalization;

namespace NodeEditor.Media;

/// <summary>Short, human names for the streams of an inspected file: "English · aac 5.1", "Commentary", "1920×1080 h264".</summary>
public static class StreamLabels
{
    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["eng"] = "English", ["en"] = "English", ["jpn"] = "Japanese", ["ja"] = "Japanese", ["fra"] = "French", ["fre"] = "French", ["fr"] = "French",
        ["deu"] = "German", ["ger"] = "German", ["de"] = "German", ["spa"] = "Spanish", ["es"] = "Spanish", ["ita"] = "Italian", ["it"] = "Italian",
        ["por"] = "Portuguese", ["pt"] = "Portuguese", ["rus"] = "Russian", ["ru"] = "Russian", ["zho"] = "Chinese", ["chi"] = "Chinese", ["zh"] = "Chinese",
        ["kor"] = "Korean", ["ko"] = "Korean", ["ara"] = "Arabic", ["ar"] = "Arabic", ["hin"] = "Hindi", ["hi"] = "Hindi", ["ben"] = "Bengali", ["bn"] = "Bengali",
        ["nld"] = "Dutch", ["dut"] = "Dutch", ["nl"] = "Dutch", ["swe"] = "Swedish", ["sv"] = "Swedish", ["nor"] = "Norwegian", ["no"] = "Norwegian",
        ["dan"] = "Danish", ["da"] = "Danish", ["fin"] = "Finnish", ["fi"] = "Finnish", ["pol"] = "Polish", ["pl"] = "Polish", ["tur"] = "Turkish", ["tr"] = "Turkish",
        ["ell"] = "Greek", ["gre"] = "Greek", ["el"] = "Greek", ["heb"] = "Hebrew", ["he"] = "Hebrew", ["tha"] = "Thai", ["th"] = "Thai", ["vie"] = "Vietnamese", ["vi"] = "Vietnamese",
        ["ind"] = "Indonesian", ["id"] = "Indonesian", ["msa"] = "Malay", ["may"] = "Malay", ["ukr"] = "Ukrainian", ["uk"] = "Ukrainian", ["ces"] = "Czech", ["cze"] = "Czech",
        ["hun"] = "Hungarian", ["hu"] = "Hungarian", ["ron"] = "Romanian", ["rum"] = "Romanian", ["urd"] = "Urdu", ["ur"] = "Urdu", ["fas"] = "Persian", ["per"] = "Persian",
        ["und"] = "Undetermined", ["mul"] = "Multiple languages", ["zxx"] = "No language",
    };

    /// <summary>Languages offered when a file is not here to be inspected (Developer mode): the three-letter codes FFmpeg files use.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> CommonLanguages = new[]
    {
        ("eng", "English"), ("jpn", "Japanese"), ("fra", "French"), ("deu", "German"), ("spa", "Spanish"), ("ita", "Italian"), ("por", "Portuguese"),
        ("rus", "Russian"), ("zho", "Chinese"), ("kor", "Korean"), ("ara", "Arabic"), ("hin", "Hindi"), ("ben", "Bengali"), ("nld", "Dutch"),
        ("swe", "Swedish"), ("pol", "Polish"), ("tur", "Turkish"), ("ukr", "Ukrainian"), ("ind", "Indonesian"), ("vie", "Vietnamese"), ("und", "Undetermined"),
    };

    /// <summary>"eng" gives "English"; a code it does not know is shown as it is; none gives null.</summary>
    public static string? LanguageName(string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : Languages.TryGetValue(code.Trim(), out var name) ? name : code.Trim();

    private static string Layout(StreamInfo s) => s.Channels switch
    {
        1 => "mono", 2 => "stereo", 6 => "5.1", 8 => "7.1", { } n => n.ToString(CultureInfo.InvariantCulture) + "ch", _ => "",
    };

    /// <summary>The name shown beside a socket: language, title, then the codec and the main numbers.</summary>
    public static string Label(StreamInfo s)
    {
        var parts = new List<string>();
        var lang = LanguageName(s.Language);
        if (lang is not null && s.Kind is not MediaKind.Video) parts.Add(lang);
        if (!string.IsNullOrWhiteSpace(s.Title)) parts.Add(s.Title!.Trim());
        var tech = new List<string>();
        if (s.CodecName is { Length: > 0 } codec) tech.Add(codec);
        if (s.Kind == MediaKind.Video && s.Width is { } w && s.Height is { } h) tech.Add($"{w}×{h}");
        if (s.Kind == MediaKind.Audio && Layout(s) is { Length: > 0 } layout) tech.Add(layout);
        if (s.Kind == MediaKind.Video && lang is not null) parts.Add(lang);
        var head = string.Join(" – ", parts);
        var tail = string.Join(' ', tech);
        var text = head.Length > 0 && tail.Length > 0 ? $"{head} · {tail}" : head.Length > 0 ? head : tail;
        if (s.Disposition.Forced) text += " (forced)";
        return text.Length == 0 ? $"{Cap(s.Kind.Noun())} {s.KindIndex + 1}" : text;
    }

    /// <summary>Labels for all the streams of one kind, in file order. Two streams that would read the same get their number added.</summary>
    public static IReadOnlyList<string> Labels(IReadOnlyList<StreamInfo> streams)
    {
        var raw = streams.Select(Label).ToList();
        return raw.Select((l, i) => raw.Count(x => x == l) > 1 ? $"{i + 1}. {l}" : l).ToList();
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
