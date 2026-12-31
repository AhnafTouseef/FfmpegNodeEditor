using System.Text;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Sockets;
using NodeEditor.Ffmpeg;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.ExtendedNodeIds;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>
/// The dedicated (non-filter) video and audio nodes with their default settings, on two clips that differ in everything (A: 1280x720@25, stereo 48k, 3 s;
/// B: 640x360@30, mono 44.1k, 2 s). Each is run for real; the editor's prediction of what comes out (size, rate, length, channels) must match what FFmpeg wrote,
/// and nothing may fail or silently change the picture's shape.
/// </summary>
public class DedicatedNodeAuditTests
{
    private static readonly string[] VideoNodes = { VideoScale, VideoCrop, VideoTransform, VideoRotate, VideoFps, VideoFade, VideoFit, VideoBlur, VideoSharpen, VideoColor, VideoHue,
        VideoGrayscale, VideoDenoise, VideoDeinterlace, VideoDelay, VideoText };
    private static readonly string[] AudioNodes = { AudioVolume, AudioFade, AudioDelay, AudioChannels, AudioNormalize, AudioFrequency };

    private static string Describe(ClipFormat? f) => f is null ? "unknown" : $"{f.Width}x{f.Height} {f.Fps:0.###}fps {f.SampleRate}Hz ch{f.Channels} {f.Duration:0.###}s";

    private static List<string> Audit(string nodeId, string source, bool video)
    {
        var problems = new List<string>();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", source));
        var (frames, samples) = Real.Split(e, src);
        var node = e.Add(nodeId);
        var compose = e.Add(ClipCompose);
        // the node under test sits on the picture or on the sound; the other stream goes straight through so the file has both
        var fx = Fx.Catalog.Get(nodeId)!;
        var settings = Fx.Catalog.Settings(e.Workflow, node);
        var inPort = fx.GetInputs(settings).First(p => !p.IsValue);
        var outPort = fx.GetOutputs(settings).First(p => !p.IsValue);
        if (video) { e.Link(frames, "frames", node, inPort.Id); e.Link(node, outPort.Id, compose, "frames"); e.Link(samples, "samples", compose, "samples"); }
        else { e.Link(samples, "samples", node, inPort.Id); e.Link(node, outPort.Id, compose, "samples"); e.Link(frames, "frames", compose, "frames"); }
        var file = TestMedia.Path_($"audit-{nodeId}-{Guid.NewGuid():N}.mp4");
        var export = e.Add(ClipExport, ("path", file), ("preset", "ultrafast"));
        e.Link(compose, "clip", export, "clip");

        var media = new BackgroundMediaInfo(new FfprobeRunner(TestMedia.Ffprobe!));
        media.EnsureAsync(source).GetAwaiter().GetResult();
        var canvas = new CanvasViewModel(e, Fx.Catalog, new HelpService(Ui.Docs), media);
        var predicted = canvas.InputFormat(canvas.Nodes.Single(n => n.Id == export.Id));
        var result = e.Compile(TestMedia.Provider());
        var errors = result.Report.Items.Where(d => d.Severity == NodeEditor.Core.Validation.Severity.Error).Select(d => d.Code + ": " + d.Message + " " + d.Hint).ToList();
        var warnings = result.Report.Items.Where(d => d.Severity == NodeEditor.Core.Validation.Severity.Warning).Select(d => d.Code).ToList();
        if (errors.Count > 0) { problems.Add($"does not compile: {string.Join(" | ", errors)}"); return problems; }
        foreach (var job in result.Jobs)
        {
            var run = JobRunner.RunAsync(job, TestMedia.Ffmpeg!).GetAwaiter().GetResult();
            if (!run.Success) { problems.Add($"FFmpeg fails: {run.ErrorOutput.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim()} (warnings: {string.Join(",", warnings)})"); return problems; }
        }
        var actual = TestMedia.Probe(file);
        var v = actual.PrimaryVideo; var a = actual.PrimaryAudio;
        if (predicted is null) { problems.Add("format unknown to the editor"); return problems; }
        if (v is not null)
        {
            if (predicted.Width is { } w && predicted.Height is { } h && (v.Width != w || v.Height != h)) problems.Add($"size: predicted {w}x{h}, FFmpeg wrote {v.Width}x{v.Height}");
            if (predicted.Fps is { } pf && Math.Abs((v.FrameRate ?? 0) - pf) > 0.5) problems.Add($"frame rate: predicted {pf:0.###}, FFmpeg wrote {v.FrameRate:0.###}");
        }
        if (a is not null)
        {
            if (predicted.SampleRate is { } sr && a.SampleRate != sr) problems.Add($"sample rate: predicted {sr}, FFmpeg wrote {a.SampleRate}");
            if (predicted.Channels is { } ch && a.Channels != ch) problems.Add($"channels: predicted {ch}, FFmpeg wrote {a.Channels}");
        }
        var wrote = actual.DurationSeconds ?? 0;
        if (predicted.Duration is { } pd && Math.Abs(pd - wrote) > 0.3) problems.Add($"length: predicted {pd:0.###} s, FFmpeg wrote {wrote:0.###} s");
        return problems;
    }

    [SkippableFact]
    public void Every_dedicated_node_with_its_defaults_does_what_the_editor_predicts()
    {
        TestMedia.RequireFfmpeg();
        var report = new StringBuilder();
        foreach (var (name, source) in new[] { ("A", TestMedia.A()), ("B", TestMedia.B()) })
        {
            foreach (var id in VideoNodes.Where(n => !(n == VideoCrop && name == "B")))   // a new Crop is 1280x720: on the smaller clip B it correctly says so instead of guessing (own test below)
                foreach (var p in SafeAudit(id, source, true)) report.AppendLine($"[{name}] {id}: {p}");
            foreach (var id in AudioNodes) foreach (var p in SafeAudit(id, source, false)) report.AppendLine($"[{name}] {id}: {p}");
        }
        var text = report.ToString();
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "dedicated-audit.txt"), text);
        Assert.True(text.Length == 0, "\n" + text);
    }

    /// <summary>Nodes that take two or more things: A and B (different in size, rate and sound) joined, mixed, overlaid, or sound swapped.</summary>
    private static List<string> Join(string what)
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var a = e.Add(MediaInput, ("path", TestMedia.A())); var b = e.Add(MediaInput, ("path", TestMedia.B()));
        var (af, asm) = Real.Split(e, a); var (bf, bsm) = Real.Split(e, b);
        var file = TestMedia.Path_($"audit-{what}-{Guid.NewGuid():N}.mp4");
        NodeInstance clip;
        switch (what)
        {
            case "concat": { var n = e.Add(ClipConcat); e.AddInputSocket(n.Id); var ca = e.Add(ClipCompose); e.Link(af, "frames", ca, "frames"); e.Link(asm, "samples", ca, "samples"); var cb = e.Add(ClipCompose); e.Link(bf, "frames", cb, "frames"); e.Link(bsm, "samples", cb, "samples"); LinkClips(e, n, ca, cb); clip = n; break; }
            case "transition": { var n = e.Add(ClipTransition); var ca = e.Add(ClipCompose); e.Link(af, "frames", ca, "frames"); e.Link(asm, "samples", ca, "samples"); var cb = e.Add(ClipCompose); e.Link(bf, "frames", cb, "frames"); e.Link(bsm, "samples", cb, "samples"); e.Link(ca, "clip", n, "first"); e.Link(cb, "clip", n, "second"); clip = n; break; }
            case "replace_audio": { var n = e.Add(ClipReplaceAudio); var ca = e.Add(ClipCompose); e.Link(af, "frames", ca, "frames"); e.Link(asm, "samples", ca, "samples"); e.Link(ca, "clip", n, "clip"); e.Link(bsm, "samples", n, "samples"); clip = n; break; }
            case "speed": { var n = e.Add(ClipSpeed); var ca = e.Add(ClipCompose); e.Link(bf, "frames", ca, "frames"); e.Link(bsm, "samples", ca, "samples"); e.Link(ca, "clip", n, "clip"); clip = n; break; }
            case "overlay": { var n = e.Add(VideoOverlay); e.Link(af, "frames", n, "base"); e.Link(bf, "frames", n, "overlay"); var ca = e.Add(ClipCompose); e.Link(n, "frames", ca, "frames"); e.Link(asm, "samples", ca, "samples"); clip = ca; break; }
            case "blend": { var n = e.Add(VideoBlend); e.Link(af, "frames", n, "bottom"); e.Link(bf, "frames", n, "top"); var ca = e.Add(ClipCompose); e.Link(n, "frames", ca, "frames"); e.Link(asm, "samples", ca, "samples"); clip = ca; break; }
            case "mix": { var n = e.Add(AudioMix); e.AddInputSocket(n.Id); e.Link(asm, "samples", n, "samples1"); e.Link(bsm, "samples", n, "samples2"); var ca = e.Add(ClipCompose); e.Link(af, "frames", ca, "frames"); e.Link(n, "samples", ca, "samples"); clip = ca; break; }
            case "join": { var n = e.Add(AudioJoin); e.AddInputSocket(n.Id); e.Link(asm, "samples", n, "samples1"); e.Link(bsm, "samples", n, "samples2"); var ca = e.Add(ClipCompose); e.Link(af, "frames", ca, "frames"); e.Link(n, "samples", ca, "samples"); clip = ca; break; }
            default: throw new ArgumentException(what);
        }
        var export = e.Add(ClipExport, ("path", file), ("preset", "ultrafast"));
        e.Link(clip, "clip", export, "clip");
        return Check(e, export, file, new[] { TestMedia.A(), TestMedia.B() });
    }

    private static void LinkClips(WorkflowEditor e, NodeInstance concat, NodeInstance first, NodeInstance second)
    {
        var inputs = Fx.Catalog.Get(ClipConcat)!.GetInputs(Fx.Catalog.Settings(e.Workflow, concat)).Where(p => !p.IsValue).ToList();
        e.Link(first, "clip", concat, inputs[0].Id); e.Link(second, "clip", concat, inputs[1].Id);
    }

    private static List<string> Check(WorkflowEditor e, NodeInstance export, string file, string[] sources)
    {
        var problems = new List<string>();
        var media = new BackgroundMediaInfo(new FfprobeRunner(TestMedia.Ffprobe!));
        foreach (var s in sources) media.EnsureAsync(s).GetAwaiter().GetResult();
        var canvas = new CanvasViewModel(e, Fx.Catalog, new HelpService(Ui.Docs), media);
        var predicted = canvas.InputFormat(canvas.Nodes.Single(n => n.Id == export.Id));
        var result = e.Compile(TestMedia.Provider());
        var errors = result.Report.Items.Where(d => d.Severity == NodeEditor.Core.Validation.Severity.Error).Select(d => d.Code + ": " + d.Message + " " + d.Hint).ToList();
        if (errors.Count > 0) { problems.Add("does not compile: " + string.Join(" | ", errors)); return problems; }
        foreach (var job in result.Jobs)
        {
            var run = JobRunner.RunAsync(job, TestMedia.Ffmpeg!).GetAwaiter().GetResult();
            if (!run.Success) { problems.Add("FFmpeg fails: " + run.ErrorOutput.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim()); return problems; }
        }
        var actual = TestMedia.Probe(file);
        var v = actual.PrimaryVideo; var au = actual.PrimaryAudio;
        problems.Add($"(wrote {v?.Width}x{v?.Height} {v?.FrameRate:0.###}fps / {au?.SampleRate}Hz ch{au?.Channels} / {actual.DurationSeconds:0.###}s; predicted {Describe(predicted)})");
        if (predicted is null) { problems.Add("format unknown to the editor"); return problems; }
        if (v is not null && predicted.Width is { } w && predicted.Height is { } h && (v.Width != w || v.Height != h)) problems.Add($"size: predicted {w}x{h}, FFmpeg wrote {v.Width}x{v.Height}");
        if (v is not null && predicted.Fps is { } pf && Math.Abs((v.FrameRate ?? 0) - pf) > 0.5) problems.Add($"frame rate: predicted {pf:0.###}, FFmpeg wrote {v.FrameRate:0.###}");
        if (au is not null && predicted.SampleRate is { } sr && au.SampleRate != sr) problems.Add($"sample rate: predicted {sr}, FFmpeg wrote {au.SampleRate}");
        if (au is not null && predicted.Channels is { } ch && au.Channels != ch) problems.Add($"channels: predicted {ch}, FFmpeg wrote {au.Channels}");
        if (predicted.Duration is { } pd && Math.Abs(pd - (actual.DurationSeconds ?? 0)) > 0.3) problems.Add($"length: predicted {pd:0.###} s, FFmpeg wrote {actual.DurationSeconds:0.###} s");
        return problems.Count == 1 ? new List<string>() : problems;
    }

    [SkippableFact]
    public void Nodes_that_combine_clips_do_what_the_editor_predicts()
    {
        TestMedia.RequireFfmpeg();
        var report = new StringBuilder();
        foreach (var what in new[] { "concat", "transition", "replace_audio", "speed", "overlay", "blend", "mix", "join" })
        {
            List<string> problems;
            try { problems = Join(what); } catch (Exception ex) { problems = new List<string> { "test could not build it: " + ex.GetType().Name + " " + ex.Message.Split('\n')[0] }; }
            foreach (var p in problems) report.AppendLine($"{what}: {p}");
        }
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "dedicated-audit-join.txt"), report.ToString());
        Assert.True(report.Length == 0, "\n" + report);
    }

    [SkippableFact]
    public void A_new_Crop_on_a_smaller_picture_says_so_and_points_to_the_picker()
    {
        TestMedia.RequireFfmpeg();
        var problems = Audit(VideoCrop, TestMedia.B(), true);
        Assert.Single(problems);
        Assert.Contains("does not fit inside the picture (640", problems[0]);
        Assert.Contains("Drag the rectangle", problems[0]);
    }

    private static List<string> SafeAudit(string id, string source, bool video)
    {
        try { return Audit(id, source, video); }
        catch (Exception ex) { return new List<string> { "test could not build it: " + ex.GetType().Name + " " + ex.Message.Split('\n')[0] }; }
    }
}
