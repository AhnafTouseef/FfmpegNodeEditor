using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;
using NodeEditor.Media;
using NodeEditor.Media.Capabilities;
using NodeEditor.Media.Probing;

namespace NodeEditor.Ffmpeg;

/// <summary>How much work a preview does. Lower quality decodes faster and plays smoother on slow machines.</summary>
public enum PreviewQuality
{
    /// <summary>Full resolution and frame rate (pictures wider than 1280 pixels are shrunk to that).</summary>
    Full,
    /// <summary>Half the width and height.</summary>
    Half,
    /// <summary>A quarter of the width and height.</summary>
    Quarter,
    /// <summary>A small, light-weight picture (360 pixels high, at most 15 frames per second).</summary>
    Proxy,
}

public sealed class PreviewRequest
{
    public required Guid NodeId { get; init; }
    /// <summary>Which output of the node to show. Null picks the first clip, frames or stream output.</summary>
    public string? PortId { get; init; }
    public PreviewQuality Quality { get; init; } = PreviewQuality.Half;
    /// <summary>Play only a part: where it starts and how long it runs, in seconds.</summary>
    public double? Start { get; init; }
    public double? Duration { get; init; }
    public IMediaInfoProvider? Media { get; init; }
    public FfmpegCapabilities? Capabilities { get; init; }
}

/// <summary>
/// What the live player needs to start one FFmpeg process for a Viewer: the inputs and filters of the graph, and which picture and sound to
/// take from it. Nothing is written to disk; the picture goes out through a pipe as raw pixels and the sound to a local socket as raw samples.
/// </summary>
public sealed class LiveGraph
{
    public required IReadOnlyList<string> InputArguments { get; init; }
    public required IReadOnlyList<string> Filters { get; init; }
    public MediaRef? Video { get; init; }
    public MediaRef? Audio { get; init; }
    /// <summary>Where the part being played starts, in seconds (the "From" box).</summary>
    public double RangeStart { get; init; }
    /// <summary>How long the part is, or null for everything from <see cref="RangeStart"/> on.</summary>
    public double? RangeLength { get; init; }

    public const int SampleRate = 48000;
    public const int Channels = 2;
    /// <summary>Bytes of one second of the sound the player receives (16-bit samples).</summary>
    public const int AudioBytesPerSecond = SampleRate * Channels * 2;

    /// <summary>
    /// The FFmpeg arguments that play from <paramref name="position"/> seconds into the part (the picture goes to standard output as BGRA pixels).
    /// Sound is sent to <paramref name="audioUrl"/> (such as tcp://127.0.0.1:5000) as 16-bit samples when given; leave it null for no sound.
    /// </summary>
    public IReadOnlyList<string> Arguments(double position, string? audioUrl)
    {
        var withAudio = Audio is not null && audioUrl is not null;
        var maps = new List<string>();
        if (Video is not null) maps.Add(Video.AsMapArgument);
        if (withAudio) maps.Add(Audio!.AsMapArgument);
        var filters = FilterGraphPruner.Prune(Filters.ToList(), maps);

        var args = new List<string> { "-hide_banner", "-nostdin", "-nostats", "-loglevel", "info" };
        args.AddRange(InputArguments);
        if (filters.Count > 0) { args.Add("-filter_complex"); args.Add(string.Join(';', filters)); }

        var from = RangeStart + Math.Max(0, position);
        var left = RangeLength is { } len ? Math.Max(0.01, len - Math.Max(0, position)) : (double?)null;
        void Window()
        {
            if (from > 0) { args.Add("-ss"); args.Add(from.ToString("0.###", CultureInfo.InvariantCulture)); }
            if (left is { } l) { args.Add("-t"); args.Add(l.ToString("0.###", CultureInfo.InvariantCulture)); }
        }
        if (Video is not null)
        {
            args.AddRange(new[] { "-map", Video.AsMapArgument, "-an", "-sn", "-c:v", "rawvideo", "-pix_fmt", "bgra" });
            Window();
            args.AddRange(new[] { "-f", "rawvideo", "pipe:1" });
        }
        if (withAudio)
        {
            args.AddRange(new[] { "-map", Audio!.AsMapArgument, "-vn", "-sn", "-c:a", "pcm_s16le", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture), "-ac", Channels.ToString(CultureInfo.InvariantCulture) });
            Window();
            args.AddRange(new[] { "-f", "s16le", audioUrl! });
        }
        return args;
    }

    /// <summary>FFmpeg arguments that write the single picture at <paramref name="position"/> seconds into the part as a PNG on standard output. Needs <see cref="Video"/>.</summary>
    public IReadOnlyList<string> FrameArguments(double position)
    {
        if (Video is null) throw new InvalidOperationException("There is no picture in this graph.");
        var filters = FilterGraphPruner.Prune(Filters.ToList(), new[] { Video.AsMapArgument });
        var args = new List<string> { "-hide_banner", "-nostdin", "-nostats", "-loglevel", "error" };
        args.AddRange(InputArguments);
        if (filters.Count > 0) { args.Add("-filter_complex"); args.Add(string.Join(';', filters)); }
        args.AddRange(new[] { "-map", Video.AsMapArgument, "-an", "-sn", "-dn" });
        var from = RangeStart + Math.Max(0, position);
        if (from > 0) { args.Add("-ss"); args.Add(from.ToString("0.###", CultureInfo.InvariantCulture)); }
        args.AddRange(new[] { "-frames:v", "1", "-c:v", "png", "-f", "image2pipe", "pipe:1" });
        return args;
    }

    /// <summary>FFmpeg arguments that decode only the sound to quiet 8 kHz mono samples on standard output (for drawing a waveform). Needs <see cref="Audio"/>.</summary>
    public IReadOnlyList<string> WaveformArguments()
    {
        if (Audio is null) throw new InvalidOperationException("There is no sound in this graph.");
        var filters = FilterGraphPruner.Prune(Filters.ToList(), new[] { Audio.AsMapArgument });
        var args = new List<string> { "-hide_banner", "-nostdin", "-nostats", "-loglevel", "error" };
        args.AddRange(InputArguments);
        if (filters.Count > 0) { args.Add("-filter_complex"); args.Add(string.Join(';', filters)); }
        args.AddRange(new[] { "-map", Audio.AsMapArgument, "-vn", "-sn", "-dn", "-c:a", "pcm_s16le", "-ac", "1", "-ar", Waveform.SampleRate.ToString(CultureInfo.InvariantCulture), "-f", "s16le", "pipe:1" });
        return args;
    }
}

public sealed class PreviewPlan
{
    /// <summary>How to play it live. Null when no preview can be made (see <see cref="Problem"/>).</summary>
    public LiveGraph? Live { get; init; }
    public bool HasVideo { get; init; }
    public bool HasAudio { get; init; }
    /// <summary>How long the part to play is, when that is known.</summary>
    public double? Duration { get; init; }
    public PreviewQuality EffectiveQuality { get; init; }
    /// <summary>Identifies what this plan shows: the same text means the same picture and sound.</summary>
    public string? Signature { get; init; }
    public ValidationReport Report { get; init; } = new();
    /// <summary>Set when no preview can be made; says why, in words for the person.</summary>
    public string? Problem { get; init; }
    public bool CanPlay => Problem is null && Live is not null;
}

/// <summary>
/// Turns "show me what this node produces" into one FFmpeg job that renders a small preview file. It uses the
/// same node compilers as the final export, so a preview shows exactly what the export would contain; only the
/// size, quality and encoder speed differ.
/// </summary>
public static class PreviewCompiler
{
    public static PreviewPlan Plan(Workflow workflow, NodeCatalog catalog, CompilerRegistry registry, PreviewRequest request)
    {
        var node = workflow.FindNode(request.NodeId);
        if (node is null) return Fail("That node no longer exists.");
        var def = catalog.Get(node.TypeId);

        var env = new ValidationEnvironment { Catalog = catalog, Media = request.Media, Capabilities = request.Capabilities };

        // What is shown: the node's own output, or (for an output node) what flows into it.
        var viewing = def.IsSink || def.IsViewer;
        var upstreamRoots = viewing ? workflow.IncomingTo(node.Id).Select(c => c.FromNode).Distinct().ToList() : new List<Guid> { node.Id };
        if (upstreamRoots.Count == 0)
            return Fail(def.IsViewer ? "Nothing is connected to this Viewer, so there is nothing to look at. Plug a socket into its Input." : $"{def.DisplayName} has nothing connected, so there is nothing to preview.");

        var validationScope = WorkflowValidator.UpstreamOf(workflow, upstreamRoots);
        var report = WorkflowValidator.Validate(workflow, env, validationScope);
        if (report.HasErrors)
            return new PreviewPlan { Report = report, Problem = "Fix the problems in this part of the workflow first: " + report.Errors.First().Message };

        var scope = WorkflowValidator.UpstreamOf(workflow, new[] { node.Id });
        var session = new CompileSession(workflow, catalog, registry, request.Media) { Scope = scope };

        MediaRef? video = null, audio = null;
        ClipFormat? format = null;
        try
        {
            var values = new List<CompiledValue>();
            if (viewing)
            {
                var context = new NodeCompileContext(session, node, def);
                foreach (var port in def.GetInputs(context.Settings).Where(p => !p.IsValue))
                    values.AddRange(context.Inputs(port.Id));
            }
            else
            {
                var outputs = session.Evaluate(node.Id);
                var pick = request.PortId is not null && outputs.TryGetValue(request.PortId, out var chosen) ? chosen
                    : outputs.Values.FirstOrDefault(v => v is ClipValue) ?? outputs.Values.FirstOrDefault(v => v is DecodedValue)
                      ?? outputs.Values.FirstOrDefault(v => v is EncodedStreamValue);
                if (pick is null) return Fail($"{def.DisplayName} has no picture or sound output that can be previewed.");
                values.Add(pick);
            }

            foreach (var v in values)
            {
                switch (v)
                {
                    case ClipValue clip:
                        video ??= clip.Video; audio ??= clip.Audio; format ??= clip.Format; break;
                    case DecodedValue d when d.Kind == MediaKind.Video:
                        video ??= d.Ref; format ??= d.Format; break;
                    case DecodedValue d when d.Kind == MediaKind.Audio:
                        audio ??= d.Ref; format ??= d.Format; break;
                    case EncodedStreamValue s when s.Kind == MediaKind.Video: video ??= s.Source; break;
                    case EncodedStreamValue s when s.Kind == MediaKind.Audio: audio ??= s.Source; break;
                    case StreamCollectionValue { Kind: MediaKind.Video } coll: video ??= new MediaRef($"{coll.InputIndex}:v:0", false); break;
                    case StreamCollectionValue { Kind: MediaKind.Audio } coll: audio ??= new MediaRef($"{coll.InputIndex}:a:0", false); break;
                }
            }
        }
        catch (CompileException ex)
        {
            return new PreviewPlan { Report = report, Problem = ex.Message + (ex.Hint is null ? "" : " " + ex.Hint) };
        }

        if (video is null && audio is null)
            return new PreviewPlan { Report = report, Problem = $"{def.DisplayName} produces nothing that can be played (no picture and no sound)." };

        // --- identity of this graph's picture and sound, independent of quality ---
        var signature = Signature(session, video, audio, request);
        var wanted = request.Quality;

        // --- the live graph: the same inputs and filters the export uses, then the size the picture is shown at ---
        var scaleFilter = wanted switch
        {
            PreviewQuality.Half => "scale=trunc(iw/4)*2:trunc(ih/4)*2:flags=fast_bilinear,setsar=1",
            PreviewQuality.Quarter => "scale=trunc(iw/8)*2:trunc(ih/8)*2:flags=fast_bilinear,setsar=1",
            PreviewQuality.Proxy => "scale=trunc(oh*a/2)*2:360:flags=fast_bilinear,setsar=1,fps=15",
            _ => "scale=min(1280\\,trunc(iw/2)*2):-2:flags=fast_bilinear,setsar=1",
        };
        var args = new List<string>();
        for (var i = 0; i < session.InputPaths.Count; i++)
        {
            args.AddRange(session.InputOptions[i]);
            args.Add("-i"); args.Add(session.InputPaths[i]);
        }
        var filters = session.Filters.ToList();
        var videoOut = video;
        if (video is not null)
        {
            var label = session.NewLabel("v");
            filters.Add($"{video.AsFilterInput}{scaleFilter}[{label}]");
            videoOut = video.Derive(label);
        }
        var live = new LiveGraph
        {
            InputArguments = args, Filters = filters, Video = videoOut, Audio = audio,
            RangeStart = Math.Max(0, request.Start ?? 0), RangeLength = request.Duration is { } dur && dur > 0 ? dur : null,
        };
        return new PreviewPlan
        {
            Live = live, HasVideo = video is not null, HasAudio = audio is not null,
            EffectiveQuality = wanted, Signature = signature, Report = report, Duration = Length(format, request),
        };
    }

    private static double? Length(ClipFormat? f, PreviewRequest r)
    {
        var d = f?.Duration;
        if (d is null) return r.Duration;
        var start = r.Start ?? 0;
        var left = Math.Max(0, d.Value - start);
        return r.Duration is { } want ? Math.Min(want, left) : left;
    }

    private static PreviewPlan Fail(string problem) => new() { Problem = problem };

    private static string Signature(CompileSession session, MediaRef? video, MediaRef? audio, PreviewRequest request)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < session.InputPaths.Count; i++)
        {
            var path = session.InputPaths[i];
            sb.Append(path).Append('|');
            try { var fi = new FileInfo(path); sb.Append(fi.Exists ? fi.Length : -1).Append('|').Append(fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0); } catch { /* unreadable: ignore */ }
            sb.Append('|').AppendJoin(' ', session.InputOptions[i]).Append('\n');
        }
        sb.AppendJoin(';', session.Filters).Append('\n');
        sb.Append(video?.Pad).Append('|').Append(audio?.Pad).Append('\n');
        sb.Append(request.Start).Append('|').Append(request.Duration);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..20].ToLowerInvariant();
    }
}
