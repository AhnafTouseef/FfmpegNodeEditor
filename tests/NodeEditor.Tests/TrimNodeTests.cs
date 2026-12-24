using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>Trim Clip, Trim Video, Trim Audio (time and normalized 0..1) and Combine Streams.</summary>
public class TrimNodeTests
{
    [Fact]
    public void Trim_clip_by_normalized_range_uses_the_length_of_the_inspected_file()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var trim = e.Add(ClipTrim, ("unit", "normalized"), ("startFraction", 0.25), ("endFraction", 0.75));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");
        var graph = e.Compile(Fx.Provider(CompileFx.Clip("in.mp4", fps: 25, duration: 40))).OnlyJob().FilterGraph!;
        Assert.Contains("trim=start=10:end=30,setpts", graph);
        Assert.Contains("atrim=start=10:end=30,asetpts", graph);
    }

    [Fact]
    public void Normalized_trim_without_the_file_writes_named_placeholders_and_warns()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var trim = e.Add(ClipTrim, ("unit", "normalized"), ("startFraction", 0.5));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");
        var result = e.Compile();
        var job = result.OnlyJob();
        Assert.Contains("<CLIP_SECONDS*0.5>", job.FilterGraph!);
        Assert.Contains(result.Report.Items, d => d.Code == "TRIM_LENGTH_PLACEHOLDER");
    }

    [Fact]
    public void A_normalized_trim_of_the_whole_range_is_a_no_op_and_a_bad_range_is_rejected()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var trim = e.Add(ClipTrim, ("unit", "normalized"));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");
        Assert.Null(e.Compile().OnlyJob().FilterGraph);

        e.SetSetting(trim.Id, "startFraction", 0.8); e.SetSetting(trim.Id, "endFraction", 0.2);
        Assert.Contains(e.Compile().Report.Items, d => d.Code == "TRIM_RANGE" && d.Severity == Severity.Error);
    }

    [Fact]
    public void Trim_video_and_trim_audio_cut_one_stream_each()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var cv = e.Add(ExtendedNodeIds.ClipVideo); var ca = e.Add(ExtendedNodeIds.ClipAudio);
        var tv = e.Add(ExtendedNodeIds.VideoTrim, ("start", "1"), ("end", "4"));
        var ta = e.Add(ExtendedNodeIds.AudioTrim, ("unit", "normalized"), ("startFraction", 0.5), ("endFraction", 1.0));
        var compose = e.Add(ExtendedNodeIds.ClipCompose);
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", cv, "clip"); e.Link(input, "clip", ca, "clip");
        e.Link(cv, "frames", tv, "frames"); e.Link(ca, "samples", ta, "samples");
        e.Link(tv, "frames", compose, "frames"); e.Link(ta, "samples", compose, "samples");
        e.Link(compose, "clip", export, "clip");
        var graph = e.Compile(Fx.Provider(CompileFx.Clip("in.mp4", fps: 25, duration: 20))).OnlyJob().FilterGraph!;
        Assert.Contains("trim=start=1:end=4,setpts=PTS-STARTPTS", graph);
        Assert.Contains("atrim=start=10,asetpts=PTS-STARTPTS", graph);       // 0.5 of 20 s; an end of 1 means "to the end"
        Assert.DoesNotContain("trim=start=1:end=4,setpts=PTS-STARTPTS[a", graph);
    }

    [Fact]
    public void Combine_streams_makes_a_clip_from_separated_streams()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var sepV = e.Add(SeparateVideo); var sepA = e.Add(SeparateAudio);
        var combine = e.Add(ExtendedNodeIds.ClipFromStreams);
        var trim = e.Add(ClipTrim, ("start", "1"), ("end", "3"));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "video", sepV, "streams"); e.Link(input, "audio", sepA, "streams");
        e.Link(sepV, "stream1", combine, "video1"); e.Link(sepA, "stream1", combine, "audio1");
        e.Link(combine, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");
        var result = e.Compile(Fx.Provider(CompileFx.Clip("in.mp4", fps: 25)));
        Assert.DoesNotContain(result.Report.Items, d => d.Severity == Severity.Error);
        var graph = result.OnlyJob().FilterGraph!;
        Assert.Contains("trim=start=1:end=3", graph);
        Assert.Contains("atrim=start=1:end=3", graph);

        var empty = Fx.NewEditor();
        var lone = empty.Add(ExtendedNodeIds.ClipFromStreams);
        var ex2 = empty.Add(ClipExport, ("path", "o.mp4"));
        empty.Link(lone, "clip", ex2, "clip");
        var rep = empty.Compile();
        Assert.Contains(rep.Report.Items, d => d.Code == "NOTHING_CONNECTED");
    }
}
