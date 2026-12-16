using System.Globalization;
using System.Text.Json;

namespace NodeEditor.Media.Probing;

/// <summary>
/// Parses the JSON produced by
/// <c>ffprobe -v error -print_format json -show_format -show_streams -show_chapters</c>.
/// Pure and side-effect free so it can be tested without FFprobe installed.
/// </summary>
public static class FfprobeParser
{
    public static MediaInfo Parse(string json, string? pathOverride = null)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var streams = new List<StreamInfo>();
        var kindCounters = new Dictionary<MediaKind, int>();

        if (root.TryGetProperty("streams", out var streamsEl) && streamsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in streamsEl.EnumerateArray())
            {
                var kind = MediaKindExtensions.FromFfprobe(Str(s, "codec_type"));
                kindCounters.TryGetValue(kind, out var kindIndex);
                kindCounters[kind] = kindIndex + 1;

                var rate = Rational(Str(s, "avg_frame_rate"));
                if (rate is null || rate == 0) rate = Rational(Str(s, "r_frame_rate"));
                var rateText = Str(s, "avg_frame_rate");
                if (rateText is null or "0/0") rateText = Str(s, "r_frame_rate");
                if (rateText == "0/0") rateText = null;

                streams.Add(new StreamInfo
                {
                    Index = Int(s, "index") ?? streams.Count,
                    Kind = kind,
                    KindIndex = kindIndex,
                    CodecName = Str(s, "codec_name"),
                    CodecLongName = Str(s, "codec_long_name"),
                    Profile = Str(s, "profile"),
                    Width = Int(s, "width"),
                    Height = Int(s, "height"),
                    PixelFormat = Str(s, "pix_fmt"),
                    SampleAspectRatio = Str(s, "sample_aspect_ratio"),
                    FrameRateText = kind == MediaKind.Video ? rateText : null,
                    FrameRate = kind == MediaKind.Video ? rate : null,
                    SampleRate = Int(s, "sample_rate"),
                    Channels = Int(s, "channels"),
                    ChannelLayout = Str(s, "channel_layout"),
                    SampleFormat = Str(s, "sample_fmt"),
                    BitRate = Long(s, "bit_rate"),
                    DurationSeconds = Double(s, "duration"),
                    FrameCount = Long(s, "nb_frames"),
                    Disposition = ParseDisposition(s),
                    Tags = ParseTags(s),
                });
            }
        }

        var chapters = new List<ChapterInfo>();
        if (root.TryGetProperty("chapters", out var chEl) && chEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in chEl.EnumerateArray())
            {
                var tags = ParseTags(c);
                chapters.Add(new ChapterInfo
                {
                    Id = Long(c, "id") ?? chapters.Count,
                    StartSeconds = Double(c, "start_time") ?? 0,
                    EndSeconds = Double(c, "end_time") ?? 0,
                    Title = tags.TryGetValue("title", out var t) ? t : null,
                });
            }
        }

        double? duration = null; long? bitRate = null, size = null;
        string? formatName = null, formatLong = null, filename = null;
        IReadOnlyDictionary<string, string> formatTags = EmptyTags.Instance;
        if (root.TryGetProperty("format", out var fmt) && fmt.ValueKind == JsonValueKind.Object)
        {
            duration = Double(fmt, "duration");
            bitRate = Long(fmt, "bit_rate");
            size = Long(fmt, "size");
            formatName = Str(fmt, "format_name");
            formatLong = Str(fmt, "format_long_name");
            filename = Str(fmt, "filename");
            formatTags = ParseTags(fmt);
        }

        return new MediaInfo
        {
            Path = pathOverride ?? filename ?? "",
            FormatName = formatName,
            FormatLongName = formatLong,
            DurationSeconds = duration,
            BitRate = bitRate,
            SizeBytes = size,
            Tags = formatTags,
            Streams = streams,
            Chapters = chapters,
        };
    }

    private static StreamDisposition ParseDisposition(JsonElement stream)
    {
        if (!stream.TryGetProperty("disposition", out var d) || d.ValueKind != JsonValueKind.Object)
            return StreamDisposition.None;
        var flags = new Dictionary<string, bool>();
        foreach (var p in d.EnumerateObject())
            flags[p.Name] = p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var i) && i != 0;
        return new StreamDisposition(flags);
    }

    private static IReadOnlyDictionary<string, string> ParseTags(JsonElement el)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (el.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Object)
            foreach (var p in t.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String)
                    result[p.Name] = p.Value.GetString() ?? "";
        return result;
    }

    // FFprobe emits many numbers as JSON strings; accept both.
    private static string? Str(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
    }

    private static long? Long(JsonElement el, string name)
        => long.TryParse(Str(el, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : null;

    private static int? Int(JsonElement el, string name)
        => int.TryParse(Str(el, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : null;

    private static double? Double(JsonElement el, string name)
        => double.TryParse(Str(el, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : null;

    /// <summary>Parses "30000/1001" or "25" into a double; "0/0" yields null.</summary>
    public static double? Rational(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var slash = text.IndexOf('/');
        if (slash < 0)
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        if (!double.TryParse(text.AsSpan(0, slash), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return null;
        if (!double.TryParse(text.AsSpan(slash + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var den)) return null;
        return den == 0 ? null : n / den;
    }
}
