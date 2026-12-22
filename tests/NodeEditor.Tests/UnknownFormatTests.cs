using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Media;
using Xunit;
using static NodeEditor.Core.Library.ExtendedNodeIds;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>
/// In Developer mode a file that is not on this machine has no known size, frame rate or sample rate.
/// Nothing is guessed: nodes that need them either take an explicit value or say what to do.
/// </summary>
public class UnknownFormatTests
{
    private static (WorkflowEditor e, NodeInstance cat) TwoClips(bool normalize = true)
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var a = e.Add(MediaInput, ("path", "/x/a.mp4")); var b = e.Add(MediaInput, ("path", "/x/b.mp4"));
        var cat = e.Add(ClipConcat, ("normalize", normalize));
        var export = e.Add(ClipExport, ("path", "/x/out.mp4"));
        e.Link(a, "clip", cat, "clip1"); e.Link(b, "clip", cat, "clip2"); e.Link(cat, "clip", export, "clip");
        return (e, cat);
    }

    [Fact]
    public void Concat_writes_placeholders_instead_of_inventing_a_size_for_clips_it_cannot_inspect()
    {
        var (e, cat) = TwoClips();
        var r = e.Compile();
        Assert.True(r.Success);
        Assert.Contains(r.Report.Items, d => d.Code == "CONCAT_TARGET_PLACEHOLDER");
        Assert.DoesNotContain("1920", r.OnlyJob().Joined());
        Assert.Contains("<FPS>", r.OnlyJob().Joined());
    }

    [Fact]
    public void Concat_with_an_explicit_target_converts_every_clip_to_it()
    {
        var (e, cat) = TwoClips();
        e.SetSetting(cat.Id, "width", 1280); e.SetSetting(cat.Id, "height", 720); e.SetSetting(cat.Id, "fps", 25);
        var graph = e.Compile().OnlyJob().FilterGraph!;
        Assert.Contains("[0:v:0]scale=1280:720", graph);
        Assert.Contains("[1:v:0]scale=1280:720", graph);
        Assert.Contains("fps=25", graph);
    }

    [Fact]
    public void Concat_that_does_not_convert_needs_no_size_at_all()
    {
        var (e, _) = TwoClips(normalize: false);
        var job = e.Compile().OnlyJob();
        Assert.DoesNotContain("scale=", job.FilterGraph!);
    }

    [Fact]
    public void Frame_based_trim_of_a_clip_with_sound_needs_a_known_frame_rate()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/in.mp4"));
        var trim = e.Add(ClipTrim, ("unit", "frames"), ("startFrame", 90), ("endFrame", 100));
        var export = e.Add(ClipExport, ("path", "/x/out.mp4"));
        e.Link(input, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");
        var r = e.Compile();
        Assert.False(r.Success);
        Assert.Contains(r.Report.Items, d => d.Message.Contains("frame rate"));

        e.SetSetting(input.Id, "audioCount", 0);        // a picture-only file (no audio socket) needs no frame rate to count frames
        Assert.True(e.Compile().Success, string.Join("\n", e.Compile().Report.Items));
    }

    [Fact]
    public void Streaming_and_hls_use_a_time_schedule_for_key_frames_when_the_frame_rate_is_unknown_and_a_group_size_when_it_is_known()
    {
        var unknown = Fx.NewEditor(WorkflowMode.Export);
        var p = unknown.Add(MediaInput, ("path", "/x/live.mp4")); var s = unknown.Add(OutputStream, ("url", "rtmp://live.example.com/app/key"), ("keyframeSeconds", 2));
        unknown.Link(p, "clip", s, "clip");
        var job = unknown.Compile().OnlyJob();
        Assert.Contains("-force_key_frames expr:gte(t,n_forced*2)", job.Joined());
        Assert.DoesNotContain(" -g ", job.Joined());

        var known = Fx.NewEditor(WorkflowMode.Export);      // the file is described to the compiler; the mode only decides how strictly it is checked
        var p2 = known.Add(MediaInput, ("path", "/x/live.mp4")); var s2 = known.Add(OutputStream, ("url", "rtmp://live.example.com/app/key"), ("keyframeSeconds", 2));
        known.Link(p2, "clip", s2, "clip");
        var job2 = known.Compile(Fx.Provider(CompileFx.Clip("/x/live.mp4", fps: 25))).OnlyJob();
        Assert.Contains("-g 50", job2.Joined());
        Assert.DoesNotContain("force_key_frames", job2.Joined());
    }
}
