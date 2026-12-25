using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>The one Trim node (clip, video frames, audio samples) (time and normalized 0..1) and Combine Streams.</summary>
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
        var tv = e.Add(ClipTrim, ("target", "video"), ("start", "1"), ("end", "4"));
        var ta = e.Add(ClipTrim, ("target", "audio"), ("unit", "normalized"), ("startFraction", 0.5), ("endFraction", 1.0));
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

    [Fact]
    public void Trim_on_decoded_frames_knows_the_length_from_the_file_even_when_the_stream_does_not_say()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var sep = e.Add(SeparateVideo); var dec = e.Add(DecodeVideo);
        var trim = e.Add(ClipTrim, ("target", "video"), ("unit", "normalized"), ("startFraction", 0.25), ("endFraction", 0.75));
        var compose = e.Add(ExtendedNodeIds.ClipCompose); var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "video", sep, "streams"); e.Link(sep, "stream1", dec, "stream"); e.Link(dec, "frames", trim, "frames");
        e.Link(trim, "frames", compose, "frames"); e.Link(compose, "clip", export, "clip");
        var result = e.Compile(Fx.Provider(CompileFx.Clip("in.mp4", fps: 25, duration: 40)));
        Assert.Contains("trim=start=10:end=30,setpts", result.OnlyJob().FilterGraph!);        // the stream carries no duration of its own: the file's is used
        Assert.DoesNotContain("CLIP_SECONDS", result.OnlyJob().Joined());
    }

    [Fact]
    public void Trim_outputs_its_start_and_end_in_seconds_and_another_trim_can_use_them()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var first = e.Add(ClipTrim, ("unit", "normalized"), ("startFraction", 0.25), ("endFraction", 0.75));
        var second = e.Add(ClipTrim);
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", first, "clip"); e.Link(first, "clip", second, "clip"); e.Link(second, "clip", export, "clip");
        e.Link(first, "startTime", second, "start");             // the second trim starts where the first one started
        var graph = e.Compile(Fx.Provider(CompileFx.Clip("in.mp4", fps: 25, duration: 40))).OnlyJob().FilterGraph!;
        Assert.Contains("trim=start=10:end=30,setpts", graph);
        Assert.Contains("trim=start=10,setpts", graph);          // second: start = 10 s, taken from the first's output
    }

    [Fact]
    public void A_time_that_needs_the_length_is_reported_when_the_length_is_not_known()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var first = e.Add(ClipTrim, ("unit", "normalized"), ("startFraction", 0.25), ("endFraction", 0.75));
        var second = e.Add(ClipTrim);
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", first, "clip"); e.Link(first, "clip", second, "clip"); e.Link(second, "clip", export, "clip");
        e.Link(first, "endTime", second, "end");
        var result = e.Compile();
        Assert.False(result.Success);
        Assert.Contains(result.Report.Items, d => d.Message.Contains("cannot be worked out"));
    }

    [Fact]
    public void Old_Trim_Video_and_Trim_Audio_nodes_open_as_the_one_Trim_node_with_their_connections()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(ExtendedNodeIds.ClipVideo);
        var old = e.Add(ClipTrim, ("target", "video"), ("start", "1"), ("end", "2"));
        var snd = e.Add(ClipTrim, ("target", "audio"));
        e.Link(src, "frames", old, "frames");
        // What an older version saved: the same nodes under their old type ids and without the "Trim what" setting.
        var json = WorkflowSerializer.ToJson(e.Workflow)
            .Replace("\"target\": \"video\",", "").Replace("\"target\": \"audio\",", "").Replace("\"target\": \"audio\"", "\"unit\": \"time\"").Replace("\"target\": \"video\"", "\"unit\": \"time\"");
        var ids = new[] { (old.Id, "video.trim"), (snd.Id, "audio.trim") };
        foreach (var (id, type) in ids)
        {
            var at = json.IndexOf(id.ToString(), StringComparison.OrdinalIgnoreCase);
            var typeAt = json.IndexOf("\"clip.trim\"", at, StringComparison.Ordinal);
            json = json[..typeAt] + $"\"{type}\"" + json[(typeAt + "\"clip.trim\"".Length)..];
        }
        var wf = WorkflowSerializer.FromJson(json);
        Assert.Equal(2, OutputPaths.MigrateLegacy(wf, Fx.Catalog));
        var a = wf.FindNode(old.Id)!; var b = wf.FindNode(snd.Id)!;
        Assert.Equal("clip.trim", a.TypeId); Assert.Equal("video", a.Settings["target"]); Assert.Equal("clip.trim", b.TypeId); Assert.Equal("audio", b.Settings["target"]);
        Assert.Single(wf.Connections.Where(c => c.ToNode == old.Id && c.ToPort == "frames"));
        Assert.Contains(Fx.Catalog.Get("clip.trim").GetInputs(Fx.Catalog.Settings(a)), p => p.Id == "frames");
    }

    [Fact]
    public void Changing_Trim_what_changes_the_sockets_and_drops_connections_that_no_longer_fit()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var trim = e.Add(ClipTrim);
        e.Link(input, "clip", trim, "clip");
        e.SetSetting(trim.Id, "target", "audio");
        var s = Fx.Catalog.Settings(trim);
        Assert.Contains(Fx.Catalog.Get("clip.trim").GetInputs(s), p => p.Id == "samples");
        Assert.DoesNotContain(Fx.Catalog.Get("clip.trim").GetInputs(s), p => p.Id == "clip");
        Assert.Empty(e.Workflow.Connections.Where(c => c.ToNode == trim.Id && c.ToPort == "clip"));
        Assert.DoesNotContain(Fx.Catalog.Get("clip.trim").Settings.First(x => x.Id == "unit").ChoicesFrom!(new DynamicChoiceContext(s, null, WorkflowMode.Local))!, o => o.Value == "frames");
    }
}
