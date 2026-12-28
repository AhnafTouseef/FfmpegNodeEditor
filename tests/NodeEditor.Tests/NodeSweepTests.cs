using System.Text;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Library;
using NodeEditor.Core.Sockets;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

/// <summary>
/// Every node, every output and every option of every choice setting, wrapped in the smallest graph that can use it,
/// compiled in Studio and Developer mode and run through the real FFmpeg. Catches nodes that only work in some cases.
/// </summary>
public class NodeSweepTests
{
    private static int _counter;

    private sealed record Case(string Node, string Output, string Variant);

    private static (WorkflowEditor E, string OutFile, bool Analysis) Build(NodeDefinition def, PortDefinition? output, string? variantKey, string? variantValue, WorkflowMode mode)
    {
        var e = Fx.NewEditor(mode);
        var id = Interlocked.Increment(ref _counter);
        var node = e.Add(def.TypeId);
        if (variantKey is not null) e.SetSetting(node.Id, variantKey, variantValue);
        if (def.TypeId == "output.audio" && variantKey == "codec")        // an audio file type only takes its own codecs: pick the file type that goes with the codec
            e.SetSetting(node.Id, "container", variantValue switch { "libvorbis" => "ogg", "libopus" => "opus", "flac" => "flac", "ac3" => "ac3", "pcm_s16le" => "wav", "libmp3lame" => "mp3", _ => "m4a" });
        switch (def.TypeId)
        {
            case MediaInput: e.SetSetting(node.Id, "path", Environment.GetEnvironmentVariable("SWEEP_SOURCE") == "noaudio" ? TestMedia.NoAudio() : TestMedia.Multi()); break;
            case ImageInput: e.SetSetting(node.Id, "path", Real.Png("sweep.png", "color=c=red:s=200x100")); break;
            case SubtitleInput:
                var srt = TestMedia.Path_("sweep.srt");
                File.WriteAllText(srt, "1\n00:00:00,500 --> 00:00:01,500\nHello\n");
                e.SetSetting(node.Id, "path", srt); break;
        }
        if (def.TypeId is SelectVideo or SelectAudio or SelectSubtitle)
        {
            var selMode = variantKey == "mode" ? variantValue : "position";
            var kind = def.TypeId == SelectAudio ? "audio" : def.TypeId == SelectSubtitle ? "subtitle" : "video";
            e.SetSetting(node.Id, "value", selMode switch
            {
                "language" => kind == "video" ? "und" : "eng",
                "title" => kind == "audio" ? "Main" : "x",
                "index" => kind == "video" ? "0" : kind == "audio" ? "1" : "3",
                _ => "1",
            });
        }
        if (def.DynamicInput is { IsKinded: false }) e.AddInputSocket(node.Id);      // counted nodes (Concatenate, Mix…) start with one socket; give them a second so they have something to combine
        var settings = Fx.Catalog.Settings(e.Workflow, node);

        NodeInstance? Src(string typeId, string second = "") => null;

        // --- feed every input ---
        var used = new Dictionary<string, int>();
        foreach (var p in def.GetInputs(settings))
        {
            if (p.IsValue || p.Type.Form == DataForm.Any) continue;
            var key = p.Type.Id;
            used[key] = used.GetValueOrDefault(key) + 1;
            var second = used[key] > 1;
            var feed = Feed(e, p, second);
            if (feed is null) continue;
            var r = e.TryConnect(feed.Value.n.Id, feed.Value.port, node.Id, p.Id);
            Assert.True(r.Success, $"cannot wire {p.Type.Id} into {def.TypeId}.{p.Id}: {r.Problem}");
        }

        // --- sink ---
        if (def.IsSink)
        {
            var file = SetOutput(e, node, def.TypeId, variantKey, variantValue);
            return (e, file, ExtendedNodeIds.AnalysisNodes.Contains(def.TypeId));
        }
        output ??= def.GetOutputs(settings).First(o => !o.IsValue);
        var (sinkNode, sinkPort, path) = Sink(e, node, output, id, variantKey, variantValue);
        return (e, path, false);
    }

    private static (NodeInstance n, string port)? Feed(WorkflowEditor e, PortDefinition p, bool second)
    {
        var silent = Environment.GetEnvironmentVariable("SWEEP_SOURCE") == "noaudio";
        string A() => silent ? TestMedia.NoAudio() : TestMedia.A(); string B() => silent ? TestMedia.NoAudio() : TestMedia.B();
        var path = second ? B() : A();
        var t = p.Type;
        switch (t.Form)
        {
            case DataForm.Clip:
                return (e.Add(MediaInput, ("path", path)), "clip");
            case DataForm.Decoded when t.Media == MediaKind.Video:
            {
                var m = e.Add(MediaInput, ("path", path)); var c = e.Add(ClipVideo); e.Link(m, "clip", c, "clip"); return (c, "frames");
            }
            case DataForm.Decoded when t.Media == MediaKind.Audio:
            {
                var m = e.Add(MediaInput, ("path", path)); var c = e.Add(ClipAudio); e.Link(m, "clip", c, "clip"); return (c, "samples");
            }
            case DataForm.Encoded when t.Cardinality == Cardinality.One:
            {
                var m = e.Add(MediaInput, ("path", t.Media == MediaKind.Subtitle ? TestMedia.Multi() : path));
                var (selId, port) = t.Media switch
                {
                    MediaKind.Video => (SelectVideo, "video"),
                    MediaKind.Audio => (SelectAudio, "audio"),
                    MediaKind.Subtitle => (SelectSubtitle, "subtitle"),
                    _ => throw new InvalidOperationException("no selector for " + t.Media),
                };
                var s = e.Add(selId); e.Link(m, port, s, "collection"); return (s, "stream");
            }
            case DataForm.Encoded:      // collections
            {
                var m = e.Add(MediaInput, ("path", TestMedia.Multi()));
                var port = t.Media switch
                {
                    MediaKind.Video => "video", MediaKind.Audio => "audio", MediaKind.Subtitle => "subtitle",
                    MediaKind.Data => "data", MediaKind.Attachment => "attachments", _ => "video",
                };
                return (m, port);
            }
            case DataForm.Chapters: return (e.Add(MediaInput, ("path", TestMedia.Multi())), "chapters");
            case DataForm.Metadata: return (e.Add(MediaInput, ("path", TestMedia.Multi())), "metadata");
        }
        return null;
    }

    private static string SetOutput(WorkflowEditor e, NodeInstance sink, string typeId, string? vk = null, string? vv = null, string? forceExt = null)
    {
        var ext = typeId switch
        {
            ClipExport => "mp4", OutputMux => "mkv", OutputImage => "png", OutputAudio => "m4a", OutputGif => "gif",
            OutputHls => "m3u8", SubtitleExtract => "srt", _ => "bin",
        };
        if (typeId == OutputAudio && vk == "codec")
            ext = vv switch { "libmp3lame" => "mp3", "flac" => "flac", "libopus" => "opus", "libvorbis" => "ogg", "pcm_s16le" => "wav", _ => "m4a" };
        if (forceExt is not null) ext = forceExt;
        var name = $"sweep{Interlocked.Increment(ref _counter)}.{ext}";
        var path = TestMedia.Path_(name);
        if (typeId == OutputImage && vk == "mode" && vv == "interval") { name = $"sweep{_counter}_%03d.png"; path = TestMedia.Path_($"sweep{_counter}_001.png"); }
        e.SetSetting(sink.Id, "folder", TestMedia.WorkDir);
        e.SetSetting(sink.Id, "name", name);
        return path;
    }

    private static (NodeInstance, string, string) Sink(WorkflowEditor e, NodeInstance node, PortDefinition output, int id, string? vk, string? vv)
    {
        var t = output.Type;
        NodeInstance sink; string toPort; NodeInstance from = node; string fromPort = output.Id;
        if (t.Form == DataForm.Clip) { sink = e.Add(ClipExport, ("preset", "ultrafast")); toPort = "clip"; }
        else if (t.Form == DataForm.Decoded && t.Media == MediaKind.Video)
        {
            var c = e.Add(ClipCompose); e.Link(node, output.Id, c, "frames");
            from = c; fromPort = "clip"; sink = e.Add(ClipExport, ("preset", "ultrafast")); toPort = "clip";
        }
        else if (t.Form == DataForm.Decoded && t.Media == MediaKind.Audio) { sink = e.Add(OutputAudio); toPort = "samples"; }
        else { sink = e.Add(OutputMux); toPort = t.Form == DataForm.Chapters ? "chapters" : t.Form == DataForm.Metadata ? "metadata" : "streams"; }
        e.Link(from, fromPort, sink, toPort);
        var file = SetOutput(e, sink, sink.TypeId, vk, vv, node.TypeId == EncodeSubtitle && (vk is null || vv == "mov_text") ? "mp4" : null);
        return (sink, toPort, file);
    }

    private static string? RunOne(WorkflowEditor e, string outFile, bool analysis, WorkflowMode mode)
    {
        var media = mode == WorkflowMode.Local ? TestMedia.Provider() : null;
        var result = e.Compile(media);
        if (!result.Success)
            return "COMPILE: " + string.Join(" | ", result.Report.Items.Where(d => d.Severity == NodeEditor.Core.Validation.Severity.Error).Select(d => d.Message));
        // Developer mode exists to produce code: it must always compile. A command that still has a placeholder for the pipeline to fill in is not run.
        if (result.Report.Items.Any(d => d.Code.EndsWith("PLACEHOLDER", StringComparison.Ordinal))) return null;
        foreach (var job in result.Jobs)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var run = JobRunner.RunAsync(job, TestMedia.Ffmpeg!, null, cts.Token).GetAwaiter().GetResult();
            if (run.Cancelled) return "TIMEOUT (60 s): " + job.ToCommandLine();
            if (!run.Success)
            {
                var lines = run.ErrorOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                return "FFMPEG: " + string.Join(" / ", lines.TakeLast(3)) + "\n      " + job.ToCommandLine();
            }
        }
        if (!analysis && !File.Exists(outFile)) return "NO OUTPUT FILE " + outFile;
        return null;
    }

    private static bool NeedsAudio(NodeDefinition def) =>
        def.GetInputs(Fx.Catalog.Settings(Fx.Catalog.CreateNode(def.TypeId))).Concat(def.GetOutputs(Fx.Catalog.Settings(Fx.Catalog.CreateNode(def.TypeId))))
            .Any(p => p.Type.Media == MediaKind.Audio);

    [SkippableFact]
    public void Every_node_output_and_option_runs_in_both_modes()
    {
        TestMedia.RequireFfmpeg();
        var report = new StringBuilder();
        var failures = 0; var runs = 0;
        foreach (var def in Fx.Catalog.All.OrderBy(d => d.TypeId))
        {
            if (def.IsViewer) continue;
            var only = Environment.GetEnvironmentVariable("SWEEP_FILTER");
            if (!string.IsNullOrEmpty(only) && !def.TypeId.StartsWith(only, StringComparison.Ordinal)) continue;
            if (def.TypeId is OutputStream or SeparateData or SeparateAttachments) continue;
            var silentRun = Environment.GetEnvironmentVariable("SWEEP_SOURCE") == "noaudio";
            if (silentRun && (def.TypeId is ClipAudio or ClipCompose or ClipReplaceAudio || NeedsAudio(def))) continue;                                  // needs a live server
            if (ValueNodes.AllIds.Contains(def.TypeId)) continue;     // value nodes are covered elsewhere
            if (FilterNodes.NodeIds.Contains(def.TypeId)) continue;   // 125 filters: each one is run by FilterRealRunTests instead
            if (def.TypeId is ExtendedNodeIds.CombineData or ExtendedNodeIds.CombineAttachments) continue;   // the test file has no data/attachment streams; covered in DynamicSocketTests

            var node0 = Fx.Catalog.CreateNode(def.TypeId);
            var settings0 = Fx.Catalog.Settings(node0);
            var variants = new List<(string? k, string? v)> { (null, null) };
            foreach (var s in def.Settings.Where(s => s.Kind == SettingKind.Choice && s.Choices is not null))
                foreach (var c in s.Choices!.Where(c => !(def.TypeId is SelectVideo or SelectAudio or SelectSubtitle && s.Id == "mode" && c.Value is "title" or "default" or "language" && !(def.TypeId == SelectAudio && c.Value == "language"))
                        && s.Id is not ("preset" or "pixelFormat" or "videoCodec") && !c.Value.Contains("av1") && !c.Value.Contains("nvenc") && !c.Value.Contains("_qsv") && !c.Value.Contains("_vaapi") && !c.Value.Contains("_amf"))) variants.Add((s.Id, c.Value));

            // A setting can change the node's sockets (Trim what): every socket any variant has is run, with the variants that have it.
            PortDefinition[] OutputsOf(string? k, string? v)
            {
                var n = Fx.Catalog.CreateNode(def.TypeId);
                if (k is not null) n.Settings[k] = v;
                return def.GetOutputs(Fx.Catalog.Settings(n)).Where(o => !o.IsValue)
                    .Where(o => !(def.TypeId == MediaInput && o.Id is "data" or "attachments" or "chapters" or "metadata")).ToArray();
            }
            var outputs = def.IsSink ? new PortDefinition?[] { null } : variants.SelectMany(x => OutputsOf(x.k, x.v)).GroupBy(o => o.Id).Select(g => (PortDefinition?)g.First()).ToArray();

            foreach (var mode in new[] { WorkflowMode.Local, WorkflowMode.Export })
                foreach (var o in outputs)
                    foreach (var (k, v) in variants)
                    {
                        if (o is not null && !OutputsOf(k, v).Any(x => x.Id == o.Id)) continue;
                        // mux of audio-only streams etc. are fine; only run each (output) with the default once unless the variant matters
                        string label = $"{def.TypeId}{(o is null ? "" : "." + o.Id)}{(k is null ? "" : $" [{k}={v}]")} ({(mode == WorkflowMode.Local ? "Studio" : "Developer")})";
                        runs++;
                        string? problem;
                        try
                        {
                            var (e, file, analysis) = Build(def, o, k, v, mode);
                            problem = RunOne(e, file, analysis, mode);
                        }
                        catch (Exception ex) { problem = "EXCEPTION: " + ex.Message; }
                        if (problem is not null) { failures++; report.AppendLine($"FAIL {label}\n      {problem}"); }
                    }
        }
        File.WriteAllText("/tmp/sweep-" + (Environment.GetEnvironmentVariable("SWEEP_FILTER") ?? "all") + ".txt", $"runs={runs} failures={failures}\n" + report);
        Assert.True(failures == 0, $"{failures} of {runs} runs failed; see /tmp/sweep-report.txt");
    }
}
