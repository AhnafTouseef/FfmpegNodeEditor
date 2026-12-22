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

/// <summary>How much work a preview does. Lower quality renders faster and plays smoother on slow machines.</summary>
public enum PreviewQuality
{
    /// <summary>Full resolution and frame rate.</summary>
    Full,
    /// <summary>Half the width and height.</summary>
    Half,
    /// <summary>A quarter of the width and height.</summary>
    Quarter,
    /// <summary>A small, light-weight copy (360 pixels high, at most 15 frames per second).</summary>
    Proxy,
    /// <summary>Play an already rendered preview of this exact graph if there is one; otherwise render at half size.</summary>
    Cached,
}

public sealed class PreviewRequest
{
    public required Guid NodeId { get; init; }
    /// <summary>Which output of the node to show. Null picks the first clip, frames or stream output.</summary>
    public string? PortId { get; init; }
    public PreviewQuality Quality { get; init; } = PreviewQuality.Half;
    /// <summary>Preview only a part: where it starts and how long it runs, in seconds.</summary>
    public double? Start { get; init; }
    public double? Duration { get; init; }
    public required string CacheDirectory { get; init; }
    public IMediaInfoProvider? Media { get; init; }
    public FfmpegCapabilities? Capabilities { get; init; }
}

public sealed class PreviewPlan
{
    public FfmpegJob? Job { get; init; }
    /// <summary>Where the finished preview lives. Exists already when <see cref="IsCached"/>.</summary>
    public string? FinalPath { get; init; }
    public bool IsCached { get; init; }
    public bool HasVideo { get; init; }
    public bool HasAudio { get; init; }
    public double? Duration { get; init; }
    public PreviewQuality EffectiveQuality { get; init; }
    public string? Signature { get; init; }
    public ValidationReport Report { get; init; } = new();
    /// <summary>Set when no preview can be made; says why, in words for the person.</summary>
    public string? Problem { get; init; }
    public bool CanPlay => Problem is null && (IsCached || Job is not null);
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

        if (wanted == PreviewQuality.Cached)
        {
            foreach (var q in new[] { PreviewQuality.Full, PreviewQuality.Half, PreviewQuality.Quarter, PreviewQuality.Proxy })
            {
                var existing = PathFor(request.CacheDirectory, signature, q);
                if (File.Exists(existing))
                    return new PreviewPlan { FinalPath = existing, IsCached = true, HasVideo = video is not null, HasAudio = audio is not null, EffectiveQuality = q, Signature = signature, Report = report, Duration = Length(format, request) };
            }
            wanted = PreviewQuality.Half;
        }

        var finalPath = PathFor(request.CacheDirectory, signature, wanted);
        if (File.Exists(finalPath))
            return new PreviewPlan { FinalPath = finalPath, IsCached = true, HasVideo = video is not null, HasAudio = audio is not null, EffectiveQuality = wanted, Signature = signature, Report = report, Duration = Length(format, request) };

        // --- the job ---
        var scaleFilter = wanted switch
        {
            PreviewQuality.Half => "scale=trunc(iw/4)*2:trunc(ih/4)*2",
            PreviewQuality.Quarter => "scale=trunc(iw/8)*2:trunc(ih/8)*2",
            PreviewQuality.Proxy => "scale=trunc(oh*a/2)*2:360:flags=fast_bilinear,fps=15",
            _ => null,
        };
        var args = new List<string> { "-y" };
        for (var i = 0; i < session.InputPaths.Count; i++)
        {
            args.AddRange(session.InputOptions[i]);
            args.Add("-i"); args.Add(session.InputPaths[i]);
        }
        var filters = session.Filters.ToList();
        var videoOut = video;
        if (video is not null && scaleFilter is not null)
        {
            var label = session.NewLabel("v");
            filters.Add($"{video.AsFilterInput}{scaleFilter}[{label}]");
            videoOut = video.Derive(label);
        }
        else if (video is not null && wanted == PreviewQuality.Full)
        {
            // make sure odd sizes (from crops or rotations) still encode
            var label = session.NewLabel("v");
            filters.Add($"{video.AsFilterInput}scale=trunc(iw/2)*2:trunc(ih/2)*2[{label}]");
            videoOut = video.Derive(label);
        }
        {
            var maps = new List<string>();
            if (videoOut is not null) maps.Add(videoOut.AsMapArgument);
            if (audio is not null) maps.Add(audio.AsMapArgument);
            filters = FilterGraphPruner.Prune(filters, maps);
        }
        if (filters.Count > 0) { args.Add("-filter_complex"); args.Add(string.Join(';', filters)); }

        if (videoOut is not null) { args.Add("-map"); args.Add(videoOut.AsMapArgument); }
        if (audio is not null) { args.Add("-map"); args.Add(audio.AsMapArgument); }
        if (videoOut is not null)
        {
            var crf = wanted switch { PreviewQuality.Full => "20", PreviewQuality.Half => "24", PreviewQuality.Quarter => "27", _ => "28" };
            args.AddRange(new[] { "-c:v", "libx264", "-preset", "ultrafast", "-crf", crf, "-pix_fmt", "yuv420p", "-g", "12" });
        }
        else args.Add("-vn");
        if (audio is not null) args.AddRange(new[] { "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2" });
        else args.Add("-an");
        if (request.Start is { } start && start > 0) { args.Add("-ss"); args.Add(start.ToString("0.###", CultureInfo.InvariantCulture)); }
        if (request.Duration is { } dur && dur > 0) { args.Add("-t"); args.Add(dur.ToString("0.###", CultureInfo.InvariantCulture)); }
        var partial = finalPath + ".part";
        args.AddRange(new[] { "-movflags", "+faststart", "-f", "mp4", partial });

        var job = new FfmpegJob
        {
            SinkNodeId = node.Id,
            Name = "Preview " + def.DisplayName,
            OutputPath = partial,
            InputPaths = session.InputPaths.ToList(),
            FilterGraph = filters.Count > 0 ? string.Join(';', filters) : null,
            Arguments = args,
        };
        return new PreviewPlan
        {
            Job = job, FinalPath = finalPath, HasVideo = video is not null, HasAudio = audio is not null,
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

    public static string PathFor(string cacheDirectory, string signature, PreviewQuality q) =>
        Path.Combine(cacheDirectory, $"{signature}.{q.ToString().ToLowerInvariant()}.mp4");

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

/// <summary>Renders a preview plan to its cache file, writing to a temporary name first so a cancelled or failed render never leaves a broken preview behind.</summary>
public static class PreviewRenderer
{
    public static async Task<(bool Success, string? Path, string? Error)> RenderAsync(
        PreviewPlan plan, string ffmpegPath, IProgress<JobProgress>? progress = null, CancellationToken ct = default)
    {
        if (!plan.CanPlay) return (false, null, plan.Problem);
        if (plan.IsCached) return (true, plan.FinalPath, null);

        Directory.CreateDirectory(Path.GetDirectoryName(plan.FinalPath!)!);
        var run = await JobRunner.RunAsync(plan.Job!, ffmpegPath, progress, ct).ConfigureAwait(false);
        var partial = plan.Job!.OutputPath!;
        if (run.Cancelled) { TryDelete(partial); return (false, null, "Cancelled."); }
        if (!run.Success) { TryDelete(partial); return (false, null, run.ErrorOutput); }
        File.Move(partial, plan.FinalPath!, overwrite: true);
        return (true, plan.FinalPath, null);
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch { /* best effort */ } }
}
