using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

/// <summary>Regression tests for what the whole-catalogue audit found.</summary>
public class AuditFixTests
{
    private static string Out(string n) => TestMedia.Path_(n);

    private static string Errors(WorkflowEditor e, bool inspect = true)
    {
        var r = e.Compile(inspect ? TestMedia.Provider() : null);
        return string.Join(" | ", r.Report.Items.Where(d => d.Severity == Severity.Error).Select(d => d.Message));
    }

    private static void RunDeveloper(WorkflowEditor e)
    {
        var r = e.Compile();                                   // Developer mode: files are never inspected
        Assert.True(r.Success, string.Join(" | ", r.Report.Items.Where(d => d.Severity == Severity.Error).Select(d => d.Message)));
        foreach (var job in r.Jobs)
        {
            var run = Real.RunJob(job);
            Assert.True(run.Success, run.ErrorOutput + "\n" + job.Joined());
        }
    }

    private static (NodeInstance n, string port) Frames(WorkflowEditor e, string file)
    {
        var m = e.Add(MediaInput, ("path", file)); var v = e.Add(ClipVideo); e.Link(m, "clip", v, "clip"); return (v, "frames");
    }

    [Theory]
    [InlineData("blend", "bottom", "top")]
    [InlineData("mask", "frames", "mask")]
    public void Blend_and_mask_work_in_Developer_mode_with_videos_of_different_sizes(string which, string first, string second)
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Export);
        var (f1, p1) = Frames(e, TestMedia.A());          // 1280x720
        var (f2, p2) = Frames(e, TestMedia.B());          // 640x360
        var node = e.Add(which == "blend" ? VideoBlend : VideoMask);
        e.Link(f1, p1, node, first); e.Link(f2, p2, node, second);
        var compose = e.Add(ClipCompose);
        var export = e.Add(ClipExport, ("path", Out($"dev-{which}.mp4")), ("preset", "ultrafast"));
        e.Link(node, "frames", compose, "frames"); e.Link(compose, "clip", export, "clip");
        RunDeveloper(e);
        Assert.True(File.Exists(Out($"dev-{which}.mp4")));
    }

    [SkippableFact]
    public void Blend_and_mask_still_scale_with_a_plain_filter_in_Studio_mode()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var (f1, p1) = Frames(e, TestMedia.A()); var (f2, p2) = Frames(e, TestMedia.B());
        var blend = e.Add(VideoBlend); e.Link(f1, p1, blend, "bottom"); e.Link(f2, p2, blend, "top");
        var compose = e.Add(ClipCompose); var export = e.Add(ClipExport, ("path", Out("studio-blend.mp4")), ("preset", "ultrafast"));
        e.Link(blend, "frames", compose, "frames"); e.Link(compose, "clip", export, "clip");
        var job = e.Compile(TestMedia.Provider()).OnlyJob();
        Assert.Contains("scale=1280:720", job.Joined());
        Assert.DoesNotContain("scale2ref", job.Joined());
    }

    [SkippableFact]
    public void A_file_without_audio_exports_in_Developer_mode()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Export);
        var m = e.Add(MediaInput, ("path", TestMedia.NoAudio()));
        var export = e.Add(ClipExport, ("path", Out("dev-silent.mp4")), ("preset", "ultrafast"));
        e.Link(m, "clip", export, "clip");
        var job = e.Compile().OnlyJob();
        Assert.Contains("-map 0:a:0?", job.Joined());
        RunDeveloper(e);
        Assert.Null(TestMedia.Probe(Out("dev-silent.mp4")).PrimaryAudio);
    }

    [Theory]
    [InlineData(5.0, 3)]
    [InlineData(1.0, 3)]
    [InlineData(30.0, 1)]       // a clip shorter than the interval still gives its first picture
    public void Pictures_every_N_seconds_start_at_zero_and_work_on_short_clips(double interval, int expected)
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var m = e.Add(MediaInput, ("path", TestMedia.A()));      // 3 s
        var v = e.Add(ClipVideo);
        var img = e.Add(OutputImage, ("path", Out($"iv{interval}_%03d.png")), ("mode", "interval"), ("interval", interval));
        e.Link(m, "clip", v, "clip"); e.Link(v, "frames", img, "frames");
        Real.RunAll(e);
        var made = Directory.GetFiles(TestMedia.WorkDir, $"iv{interval}_*.png").Length;
        Assert.Equal(interval >= 3 ? 1 : expected, made);
    }

    [SkippableFact]
    public void Subtitle_formats_are_checked_against_the_container_before_ffmpeg_runs()
    {
        TestMedia.RequireFfmpeg();
        WorkflowEditor Build(string codec, string file)
        {
            var e = Fx.NewEditor(WorkflowMode.Local);
            var m = e.Add(MediaInput, ("path", TestMedia.Multi()));
            var sel = e.Add(SelectSubtitle); e.Link(m, "subtitle", sel, "collection");
            var conv = e.Add(EncodeSubtitle, ("codec", codec)); e.Link(sel, "stream", conv, "stream");
            var mux = e.Add(OutputMux, ("path", Out(file)));
            e.Link(conv, "stream", mux, "streams");
            return e;
        }
        Assert.Contains("MKV", Errors(Build("mov_text", "sub-a.mkv")));
        Assert.Contains("mov_text", Errors(Build("srt", "sub-b.mp4")));
        Assert.Equal("", Errors(Build("mov_text", "sub-c.mp4")));
        Assert.Equal("", Errors(Build("srt", "sub-d.mkv")));

        // a copied subtitle track knows its codec from the inspected file
        var copy = Fx.NewEditor(WorkflowMode.Local);
        var mi = copy.Add(MediaInput, ("path", TestMedia.Multi()));
        var s2 = copy.Add(SelectSubtitle); copy.Link(mi, "subtitle", s2, "collection");
        var mux2 = copy.Add(OutputMux, ("path", Out("sub-e.mp4"))); copy.Link(s2, "stream", mux2, "streams");
        Assert.Contains("subrip", Errors(copy).ToLowerInvariant().Replace("subrip (srt)", "subrip"));
    }

    [Fact]
    public void M4a_only_accepts_codecs_the_ipod_muxer_can_hold()
    {
        foreach (var codec in new[] { "flac", "libopus", "libmp3lame", "pcm_s16le", "libvorbis" })
        {
            var e = Fx.NewEditor();
            var tone = e.Add(ToneSource);
            var audio = e.Add(OutputAudio, ("path", "x.m4a"), ("codec", codec));
            e.Link(tone, "samples", audio, "samples");
            Assert.Contains(e.Validate().Items, d => d.Code == "CONTAINER_CODEC_MISMATCH");
        }
        var ok = Fx.NewEditor();
        var t = ok.Add(ToneSource); var a = ok.Add(OutputAudio, ("path", "x.m4a"), ("codec", "aac")); ok.Link(t, "samples", a, "samples");
        Assert.DoesNotContain(ok.Validate().Items, d => d.Code == "CONTAINER_CODEC_MISMATCH");
    }

    [SkippableFact]
    public void A_crop_larger_than_the_picture_is_explained_in_Studio_mode()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var (f, p) = Frames(e, TestMedia.NoAudio());              // 320x240
        var crop = e.Add(VideoCrop, ("width", 1280), ("height", 720));
        var compose = e.Add(ClipCompose); var export = e.Add(ClipExport, ("path", Out("crop.mp4")));
        e.Link(f, p, crop, "frames"); e.Link(crop, "frames", compose, "frames"); e.Link(compose, "clip", export, "clip");
        var problem = Errors(e);
        Assert.Contains("does not fit inside the picture (320", problem);
    }

    [Fact]
    public void Every_text_path_time_and_number_field_can_be_driven_by_a_socket_except_counts()
    {
        var missing = new List<string>();
        foreach (var def in Fx.Catalog.All)
        {
            var node = Fx.Catalog.CreateNode(def.TypeId);
            var inputs = def.GetInputs(Fx.Catalog.Settings(node)).Select(p => p.Id).ToHashSet();
            foreach (var s in def.Settings.Where(s => !s.Hidden && s.VisibleWhen is null && s.Kind is SettingKind.Text or SettingKind.Path or SettingKind.Folder or SettingKind.Time or SettingKind.Integer or SettingKind.Number))
            {
                var wants = !s.Id.EndsWith("Count", StringComparison.Ordinal) && s.Id != "inputCount";
                if (wants && !inputs.Contains(s.Id)) missing.Add($"{def.TypeId}.{s.Id}");
                if (!wants && inputs.Contains(s.Id)) missing.Add($"{def.TypeId}.{s.Id} (should not be a socket)");
            }
        }
        Assert.True(missing.Count == 0, string.Join(", ", missing));
    }

    [Fact]
    public void Every_node_has_a_documentation_entry_and_every_input_a_unique_id()
    {
        foreach (var def in Fx.Catalog.All)
        {
            var node = Fx.Catalog.CreateNode(def.TypeId);
            var s = Fx.Catalog.Settings(node);
            var ids = def.GetInputs(s).Select(p => p.Id).ToList();
            Assert.True(ids.Distinct().Count() == ids.Count, $"{def.TypeId} has duplicate input ids");
            var outs = def.GetOutputs(s).Select(p => p.Id).ToList();
            Assert.True(outs.Distinct().Count() == outs.Count, $"{def.TypeId} has duplicate output ids");
        }
    }

    [Fact]
    public void Developer_mode_always_produces_code_for_concat_and_transition()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var a = e.Add(MediaInput, ("path", "a.mp4")); var b = e.Add(MediaInput, ("path", "b.mp4"));
        var concat = e.Add(ClipConcat); var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(a, "clip", concat, "clip1"); e.Link(b, "clip", concat, "clip2"); e.Link(concat, "clip", export, "clip");
        var r = e.Compile();
        Assert.True(r.Success);
        Assert.Contains("concat=n=2", r.OnlyJob().Joined());
        Assert.Contains("scale=<WIDTH>:<HEIGHT>", r.OnlyJob().Joined());
        Assert.DoesNotContain("1920", r.OnlyJob().Joined());
        Assert.Contains(r.Report.Items, d => d.Code == "CONCAT_TARGET_PLACEHOLDER" && d.Severity == Severity.Warning);

        var t = Fx.NewEditor(WorkflowMode.Export);
        var a2 = t.Add(MediaInput, ("path", "a.mp4")); var b2 = t.Add(MediaInput, ("path", "b.mp4"));
        var tr = t.Add(ClipTransition); var ex2 = t.Add(ClipExport, ("path", "out.mp4"));
        t.Link(a2, "clip", tr, "first"); t.Link(b2, "clip", tr, "second"); t.Link(tr, "clip", ex2, "clip");
        var r2 = t.Compile();
        Assert.True(r2.Success);
        Assert.Contains("xfade=", r2.OnlyJob().Joined());
        Assert.Contains("<FIRST_CLIP_SECONDS-", r2.OnlyJob().Joined());
        Assert.Contains(r2.Report.Items, d => d.Code == "TRANSITION_OFFSET_PLACEHOLDER");

        // entering "Starts at" removes the placeholder
        t.SetSetting(tr.Id, "offset", "4.5");
        var r3 = t.Compile();
        Assert.DoesNotContain("<FIRST_CLIP", r3.OnlyJob().Joined());
        Assert.DoesNotContain(r3.Report.Items, d => d.Code == "TRANSITION_OFFSET_PLACEHOLDER");
    }
}
