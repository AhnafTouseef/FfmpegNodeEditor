using System.Globalization;
using NodeEditor.Core.Library;
using NodeEditor.Media;

namespace NodeEditor.Ffmpeg;

/// <summary>
/// FFmpeg knowledge about how each encoder family is configured. Different encoders spell
/// "quality" differently (<c>-crf</c>, <c>-cq</c>, ...), so the graph stores one neutral quality
/// number and this table maps it.
/// </summary>
public static class EncoderArgs
{
    public static EncoderSpec Video(string codec, int quality, string? preset, string? pixelFormat, IReadOnlyList<string> extra)
    {
        var o = new List<KeyValuePair<string, string>> { new("c", codec) };
        var q = quality.ToString(CultureInfo.InvariantCulture);

        switch (ContainerRules.CodecFamily(codec))
        {
            case "h264" or "hevc" when codec is "libx264" or "libx265":
                o.Add(new("crf", q));
                if (!string.IsNullOrWhiteSpace(preset)) o.Add(new("preset", preset!));
                break;
            case "h264" or "hevc" or "av1" when codec.EndsWith("_nvenc", StringComparison.Ordinal):
                o.Add(new("rc", "vbr"));
                o.Add(new("cq", q));
                o.Add(new("b", "0"));
                break;
            case "vp9" or "av1" when codec is "libvpx-vp9" or "libaom-av1":
                // These need "-b:v 0" or the CRF value is treated as a cap on a default bitrate instead.
                o.Add(new("crf", q));
                o.Add(new("b", "0"));
                break;
            case "av1" when codec == "libsvtav1":
                o.Add(new("crf", q));
                break;
        }

        if (!string.IsNullOrWhiteSpace(pixelFormat)) o.Add(new("pix_fmt", pixelFormat!));
        return new EncoderSpec(MediaKind.Video, o, extra);
    }

    public static EncoderSpec Audio(string codec, string? bitrate, IReadOnlyList<string> extra)
    {
        var o = new List<KeyValuePair<string, string>> { new("c", codec) };
        if (EncoderRules.IsLossyAudio(codec) && !string.IsNullOrWhiteSpace(bitrate))
            o.Add(new("b", bitrate!));
        return new EncoderSpec(MediaKind.Audio, o, extra);
    }

    /// <summary>
    /// Adjusts an encoder for the container it is written to. H.265 in MP4/MOV needs the 'hvc1' tag
    /// for QuickTime and Apple devices to play it; FFmpeg's default tag ('hev1') is not accepted there.
    /// </summary>
    public static EncoderSpec ForContainer(EncoderSpec spec, string? containerExtension)
    {
        if (spec.Kind != MediaKind.Video) return spec;
        var codec = spec.Options.FirstOrDefault(kv => kv.Key == "c").Value;
        if (ContainerRules.CodecFamily(codec) == "hevc" && containerExtension is "mp4" or "mov"
            && !spec.ExtraArguments.Any(a => a.StartsWith("-tag", StringComparison.Ordinal)))
        {
            var options = spec.Options.Append(new KeyValuePair<string, string>("tag", "hvc1")).ToList();
            return spec with { Options = options };
        }
        return spec;
    }

    /// <summary>Emits per-stream output options, e.g. <c>-c:v:0 libx264 -crf:v:0 20</c>.</summary>
    public static IEnumerable<string> Emit(EncoderSpec spec, int outputIndexWithinKind)
    {
        var letter = spec.Kind.Letter();
        foreach (var kv in spec.Options)
        {
            yield return $"-{kv.Key}:{letter}:{outputIndexWithinKind}";
            yield return kv.Value;
        }
    }

    /// <summary>
    /// Keeps each output stream's tags (language, title...). FFmpeg copies them automatically for streams mapped
    /// straight from an input, but loses them on filter outputs, and the moment ANY manual
    /// <c>-map_metadata:s</c> option is present it stops copying automatically for ALL streams. So when at least one
    /// stream passes through a filter, every stream is copied explicitly from its origin.
    /// </summary>
    /// <param name="streams">Every output stream in output order, with its index among streams of its kind.</param>
    /// <returns>The arguments, or null when a stream's origin cannot be addressed individually (an un-inspected collection).</returns>
    public static List<string>? StreamMetadata(IReadOnlyList<(MediaRef Source, MediaKind Kind, int Index, bool Addressable)> streams)
    {
        var args = new List<string>();
        if (!streams.Any(s => s.Source.IsFilterOutput)) return args;   // FFmpeg does it by itself

        foreach (var (source, kind, index, addressable) in streams)
        {
            if (!addressable) return null;
            var origin = source.OriginPad;
            var colon = origin?.IndexOf(':') ?? -1;
            if (origin is null || colon < 0) continue;
            args.Add($"-map_metadata:s:{kind.Letter()}:{index}");
            args.Add($"{origin[..colon]}:s:{origin[(colon + 1)..]}");
        }
        return args;
    }
}
