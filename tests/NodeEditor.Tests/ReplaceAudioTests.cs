using NodeEditor.Core.Graph;
using NodeEditor.Ffmpeg;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

public class ReplaceAudioTests
{
    private static string Out(string n) => TestMedia.Path_(n);

    private static WorkflowEditor Build(string output, string trimEnd = "2.5", string fit = "picture")
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var a = e.Add(MediaInput, ("path", TestMedia.A()));      // 3 s picture + sound
        var b = e.Add(MediaInput, ("path", TestMedia.B()));      // 2 s mono sound
        var trim = e.Add(ClipTrim, ("start", "0.5"), ("end", trimEnd));
        var sel = e.Add(SelectAudio);
        var dec = e.Add(DecodeAudio);
        var vol = e.Add(AudioVolume, ("gain", -3));
        var replace = e.Add(ClipReplaceAudio, ("fit", fit));
        var export = e.Add(ClipExport, ("path", Out(output)), ("preset", "ultrafast"));
        e.Link(a, "clip", trim, "clip"); e.Link(trim, "clip", replace, "clip");
        e.Link(b, "audio", sel, "collection"); e.Link(sel, "stream", dec, "stream");
        e.Link(dec, "samples", vol, "samples"); e.Link(vol, "samples", replace, "samples");
        e.Link(replace, "clip", export, "clip");
        return e;
    }

    [SkippableFact]
    public void A_trimmed_clip_with_sound_from_a_shorter_other_file_renders()
    {
        TestMedia.RequireFfmpeg();
        var info = Real.Run(Build("ra1.mp4"), Out("ra1.mp4"));          // picture 2.0 s, new sound 2.0 s
        Assert.NotNull(info.PrimaryAudio);
        Assert.Equal(2.0, info.DurationSeconds!.Value, 0.25);
    }

    [SkippableFact]
    public void Sound_shorter_than_the_picture_is_padded_with_silence()
    {
        TestMedia.RequireFfmpeg();
        var info = Real.Run(Build("ra2.mp4", trimEnd: "3"), Out("ra2.mp4"));      // picture 2.5 s, sound 2 s
        Assert.Equal(2.5, info.DurationSeconds!.Value, 0.25);
        Assert.NotNull(info.PrimaryAudio);
    }

    [SkippableFact]
    public void Sound_longer_than_the_picture_is_cut_where_the_picture_ends()
    {
        TestMedia.RequireFfmpeg();
        var info = Real.Run(Build("ra3.mp4", trimEnd: "1.5"), Out("ra3.mp4"));    // picture 1.0 s, sound 2 s
        Assert.Equal(1.0, info.DurationSeconds!.Value, 0.25);
    }

    [SkippableFact]
    public void Leave_as_it_is_keeps_the_new_sounds_own_length_and_still_renders()
    {
        TestMedia.RequireFfmpeg();
        var info = Real.Run(Build("ra4.mp4", trimEnd: "1.5", fit: "asis"), Out("ra4.mp4"));
        Assert.NotNull(info.PrimaryAudio);
    }

    [Fact]
    public void The_clips_own_unused_sound_leaves_no_dangling_filter_behind()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput, ("path", "a.mp4"));
        var b = e.Add(MediaInput, ("path", "b.mp4"));
        var trim = e.Add(ClipTrim, ("start", "0.5"), ("end", "2.5"));
        var sel = e.Add(SelectAudio); var dec = e.Add(DecodeAudio);
        var replace = e.Add(ClipReplaceAudio);
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(a, "clip", trim, "clip"); e.Link(trim, "clip", replace, "clip");
        e.Link(b, "audio", sel, "collection"); e.Link(sel, "stream", dec, "stream"); e.Link(dec, "samples", replace, "samples");
        e.Link(replace, "clip", export, "clip");
        var graph = e.Compile().OnlyJob().FilterGraph!;
        Assert.DoesNotContain("[0:a:0]", graph);          // the first clip's own sound is never used
        Assert.Contains("trim=start=0.5:end=2.5", graph);
    }

    [Fact]
    public void Pruning_keeps_used_chains_and_shrinks_splits()
    {
        var kept = FilterGraphPruner.Prune(new[]
        {
            "[0:0]trim=end=2[v1]",
            "[v1]split=3[v2][v3][v4]",
            "[0:1]atrim=end=2[a1]",
            "[v2]scale=100:100[v5]",
        }, new[] { "-map", "[v5]", "-map", "[v3]" });
        Assert.Equal(new[] { "[0:0]trim=end=2[v1]", "[v1]split=2[v2][v3]", "[v2]scale=100:100[v5]" }, kept);

        var one = FilterGraphPruner.Prune(new[] { "[0:1]asplit=2[a1][a2]", "[a1]volume=2[a3]" }, new[] { "-map", "[a3]" });
        Assert.Equal(new[] { "[0:1]anull[a1]", "[a1]volume=2[a3]" }, one);
    }

    [SkippableFact]
    public void Concatenated_clips_feeding_Replace_Audio_drop_the_joined_sound_and_render()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var a = e.Add(MediaInput, ("path", TestMedia.A()));
        var b = e.Add(MediaInput, ("path", TestMedia.A()));
        var cat = e.Add(ClipConcat);
        var snd = e.Add(MediaInput, ("path", TestMedia.B()));
        var sel = e.Add(SelectAudio);
        var dec = e.Add(DecodeAudio);
        var replace = e.Add(ClipReplaceAudio);
        var export = e.Add(ClipExport, ("path", Out("ra_concat.mp4")), ("preset", "ultrafast"));
        e.Link(a, "clip", cat, "clip1"); e.Link(b, "clip", cat, "clip2"); e.Link(cat, "clip", replace, "clip");
        e.Link(snd, "audio", sel, "collection"); e.Link(sel, "stream", dec, "stream"); e.Link(dec, "samples", replace, "samples");
        e.Link(replace, "clip", export, "clip");
        var info = Real.Run(e, Out("ra_concat.mp4"));
        Assert.NotNull(info.PrimaryAudio);
        Assert.Equal(6.0, info.DurationSeconds!.Value, 0.4);
    }

    [Fact]
    public void Pruner_turns_a_concat_whose_audio_is_unread_into_a_video_only_concat()
    {
        var pruned = FilterGraphPruner.Prune(new[]
        {
            "[0:v:0]setpts=PTS-STARTPTS[v0]", "[0:a:0]asetpts=PTS-STARTPTS[a0]", "[1:v:0]setpts=PTS-STARTPTS[v1]", "[1:a:0]asetpts=PTS-STARTPTS[a1]",
            "[v0][a0][v1][a1]concat=n=2:v=1:a=1[cv][ca]",
        }, new[] { "-map", "[cv]" });
        Assert.Contains("[v0][v1]concat=n=2:v=1:a=0[cv]", pruned);
        Assert.DoesNotContain(pruned, f => f.Contains("a0") || f.Contains("a1"));
    }
}
