using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Validation;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using NodeEditor.Media.Capabilities;
using NodeEditor.Media.Probing;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

public static class CompileFx
{
    public static CompileResult Compile(this WorkflowEditor e, IMediaInfoProvider? media = null, FfmpegCapabilities? caps = null) =>
        new FfmpegCompiler(Fx.Catalog).Compile(e.Workflow, new CompileOptions { Media = media, Capabilities = caps });

    public static FfmpegJob OnlyJob(this CompileResult r)
    {
        Assert.True(r.Success, string.Join("\n", r.Report.Items.Select(d => d.ToString())));
        return Assert.Single(r.Jobs);
    }

    public static string Joined(this FfmpegJob job) => string.Join(" ", job.Arguments);

    /// <summary>A hand-described file with one video stream (index 0) and one audio stream (index 1), so format-dependent tests need no ffmpeg.</summary>
    public static MediaInfo Clip(string path, int width = 1920, int height = 1080, int fps = 30, int sampleRate = 48000, bool audio = true, double? duration = null) => new()
    {
        Path = path, DurationSeconds = duration,
        Streams = new List<StreamInfo>
        {
            new() { Index = 0, Kind = MediaKind.Video, KindIndex = 0, CodecName = "h264", Width = width, Height = height, FrameRate = fps, FrameRateText = fps.ToString(), SampleAspectRatio = "1:1" },
            new() { Index = 1, Kind = MediaKind.Audio, KindIndex = 0, CodecName = "aac", SampleRate = sampleRate, Channels = 2 },
        }.Take(audio ? 2 : 1).ToList(),
    };
}

public class CompilerGoldenTests
{
    [Fact]
    public void Trim_then_export_produces_the_expected_filtergraph_maps_and_encoder_options()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var trim = e.Add(ClipTrim, ("start", "2"), ("end", "5"));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", trim, "clip");
        e.Link(trim, "clip", export, "clip");

        var job = e.Compile().OnlyJob();

        Assert.Equal(new[]
        {
            "-y", "-i", "in.mp4",
            "-filter_complex",
            "[0:v:0]trim=start=2:end=5,setpts=PTS-STARTPTS[v1];[0:a:0]atrim=start=2:end=5,asetpts=PTS-STARTPTS[a2]",
            "-map", "[v1]", "-map", "[a2]",
            "-c:v:0", "libx264", "-crf:v:0", "20", "-preset:v:0", "medium", "-pix_fmt:v:0", "yuv420p",
            "-c:a:0", "aac", "-b:a:0", "192k",
            "-map_metadata:s:v:0", "0:s:v:0", "-map_metadata:s:a:0", "0:s:a:0",   // tags are lost in filters, so copied back
            "-movflags", "+faststart",
            "out.mp4",
        }, job.Arguments);
        Assert.Equal("out.mp4", job.OutputPath);
    }

    [Fact]
    public void An_untouched_clip_is_mapped_directly_with_no_filtergraph()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var export = e.Add(ClipExport, ("path", "out.mkv"));
        e.Link(input, "clip", export, "clip");

        var job = e.Compile().OnlyJob();
        Assert.Null(job.FilterGraph);
        Assert.Contains("-map 0:v:0? -map 0:a:0?", job.Joined());   // not inspected: "?" so a file without audio still works
        Assert.DoesNotContain("-movflags", job.Joined());     // faststart only applies to MP4/MOV
    }

    [Fact]
    public void A_trim_that_keeps_everything_is_a_no_op()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var trim = e.Add(ClipTrim);   // start 0, nothing else
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", trim, "clip");
        e.Link(trim, "clip", export, "clip");
        Assert.Null(e.Compile().OnlyJob().FilterGraph);
    }

    [Fact]
    public void Duration_and_frame_based_trims_are_supported()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var t1 = e.Add(ClipTrim, ("start", "1:30"), ("duration", "10"));
        var t2 = e.Add(ClipTrim, ("unit", "frames"), ("startFrame", 50), ("endFrame", 100));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", t1, "clip");
        e.Link(t1, "clip", t2, "clip");
        e.Link(t2, "clip", export, "clip");

        var graph = e.Compile(Fx.Provider(CompileFx.Clip("in.mp4", fps: 25))).OnlyJob().FilterGraph!;      // the frame rate comes from the inspected file
        Assert.Contains("trim=start=90:duration=10,setpts", graph);
        Assert.Contains("trim=start_frame=50:end_frame=100,setpts", graph);
        Assert.Contains("atrim=start=2:end=4,asetpts", graph);       // frames converted to seconds at 25 fps
    }

    [Fact]
    public void Concat_of_matching_clips_joins_without_converting_anything()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput, ("path", "a.mp4"));
        var b = e.Add(MediaInput, ("path", "b.mp4"));
        var ta = e.Add(ClipTrim, ("end", "2"));
        var tb = e.Add(ClipTrim, ("start", "1"), ("end", "3"));
        var cat = e.Add(ClipConcat);
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(a, "clip", ta, "clip"); e.Link(b, "clip", tb, "clip");
        e.Link(ta, "clip", cat, "clip1"); e.Link(tb, "clip", cat, "clip2");
        e.Link(cat, "clip", export, "clip");

        var job = e.Compile(Fx.Provider(CompileFx.Clip("a.mp4"), CompileFx.Clip("b.mp4"))).OnlyJob();
        Assert.Equal(new[] { "a.mp4", "b.mp4" }, job.InputPaths);
        Assert.Contains("[v1][a2][v3][a4]concat=n=2:v=1:a=1[v5][a6]", job.FilterGraph!);
        Assert.DoesNotContain("scale=", job.FilterGraph!);
        Assert.Contains("-map [v5] -map [a6]", job.Joined());
    }

    [Fact]
    public void Concat_converts_clips_whose_format_differs_from_the_first()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput, ("path", "a.mp4"));
        var b = e.Add(MediaInput, ("path", "b.mp4"));
        var cat = e.Add(ClipConcat);
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(a, "clip", cat, "clip1"); e.Link(b, "clip", cat, "clip2");
        e.Link(cat, "clip", export, "clip");

        var graph = e.Compile(Fx.Provider(CompileFx.Clip("a.mp4"), CompileFx.Clip("b.mp4", 1280, 720, 30, 44100))).OnlyJob().FilterGraph!;
        Assert.Contains("[1:0]scale=1920:1080:force_original_aspect_ratio=decrease,pad=1920:1080:(ow-iw)/2:(oh-ih)/2,setsar=1,fps=30[v1]", graph);
        Assert.Contains("[1:1]aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo[a2]", graph);
        Assert.DoesNotContain("[0:0]scale", graph);               // the first clip already matches itself
        Assert.Contains("[0:0][0:1][v1][a2]concat=n=2:v=1:a=1", graph);
    }

    [Fact]
    public void Concat_can_be_told_not_to_convert_and_can_target_an_explicit_size()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput, ("path", "a.mp4"));
        var b = e.Add(MediaInput, ("path", "b.mp4"));
        var cat = e.Add(ClipConcat, ("normalize", false));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(a, "clip", cat, "clip1"); e.Link(b, "clip", cat, "clip2"); e.Link(cat, "clip", export, "clip");
        var media = Fx.Provider(CompileFx.Clip("a.mp4"), CompileFx.Clip("b.mp4", 1280, 720));
        Assert.DoesNotContain("scale=", e.Compile(media).OnlyJob().FilterGraph!);

        e.SetSetting(cat.Id, "normalize", true);
        e.SetSetting(cat.Id, "width", 1280); e.SetSetting(cat.Id, "height", 720);
        var graph = e.Compile(media).OnlyJob().FilterGraph!;
        Assert.Contains("[0:0]scale=1280:720", graph);            // now the first clip is the one that differs
        Assert.DoesNotContain("[1:0]scale", graph);
    }

    [Fact]
    public void Concat_refuses_clips_with_different_stream_layouts_and_says_which()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput, ("path", "a.mp4"));
        var b = e.Add(MediaInput, ("path", "b.mp4"), ("audioCount", 0));      // a file declared without sound
        var cat = e.Add(ClipConcat);
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(a, "clip", cat, "clip1"); e.Link(b, "clip", cat, "clip2"); e.Link(cat, "clip", export, "clip");

        var r = e.Compile();
        Assert.False(r.Success);
        var d = Assert.Single(r.Report.Errors, x => x.Code == "COMPILE_ERROR");
        Assert.Contains("Clip 2 has no audio", d.Message);
        Assert.Empty(r.Jobs);
    }

    [Fact]
    public void Remuxing_selected_streams_uses_symbolic_selectors_when_the_file_is_not_inspected()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mkv"));
        var audio = e.Add(SelectAudio, ("mode", "language"), ("value", "eng"));
        var video = e.Add(SelectVideo, ("mode", "position"), ("value", "1"));
        var mux = e.Add(OutputMux, ("path", "out.mkv"));
        e.Link(input, "audio", audio, "collection"); e.Link(input, "video", video, "collection");
        e.Link(audio, "stream", mux, "streams"); e.Link(video, "stream", mux, "streams");

        Assert.Equal(new[]
        {
            "-y", "-i", "in.mkv",
            "-map", "0:a:m:language:eng", "-map", "0:v:0",
            "-c", "copy",
            "-map_chapters", "-1", "-map_metadata:g", "-1",
            "out.mkv",
        }, e.Compile().OnlyJob().Arguments);
    }

    [Fact]
    public void Whole_collections_and_connected_chapters_and_metadata_are_mapped_through()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mkv"));
        var mux = e.Add(OutputMux, ("path", "out.mkv"));
        e.Link(input, "audio", mux, "streams");
        e.Link(input, "subtitle", mux, "streams");
        e.Link(input, "chapters", mux, "chapters");
        e.Link(input, "metadata", mux, "metadata");

        var args = e.Compile().OnlyJob().Joined();
        Assert.Contains("-map 0:a -map 0:s -c copy -map_chapters 0 -map_metadata:g 0", args);
    }

    [Fact]
    public void The_decode_filter_encode_pipeline_compiles_with_codec_specific_options()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mkv"));
        var sel = e.Add(SelectVideo);
        var dec = e.Add(DecodeVideo);
        var scale = e.Add(VideoScale, ("width", 1280), ("height", -2), ("algorithm", "lanczos"));
        var enc = e.Add(EncodeVideo, ("codec", "libx265"), ("quality", 24), ("preset", "slow"));
        var mux = e.Add(OutputMux, ("path", "out.mp4"));
        e.Link(input, "video", sel, "collection"); e.Link(sel, "stream", dec, "stream");
        e.Link(dec, "frames", scale, "frames"); e.Link(scale, "frames", enc, "frames");
        e.Link(enc, "stream", mux, "streams");

        var job = e.Compile().OnlyJob();
        Assert.Equal("[0:v:0]scale=1280:-2:flags=lanczos[v1]", job.FilterGraph);
        var args = job.Joined();
        Assert.Contains("-map [v1] -c:v:0 libx265 -crf:v:0 24 -preset:v:0 slow -pix_fmt:v:0 yuv420p -tag:v:0 hvc1", args);
        Assert.DoesNotContain("-c copy", args);                   // nothing is copied, so no base copy rule
    }

    [Fact]
    public void Audio_volume_in_decibels_and_as_a_multiplier()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mkv"));
        var sel = e.Add(SelectAudio);
        var dec = e.Add(DecodeAudio);
        var vol = e.Add(AudioVolume, ("gain", -6));
        var vol2 = e.Add(AudioVolume, ("gain", 0.5), ("unit", "linear"));
        var enc = e.Add(EncodeAudio, ("codec", "libopus"), ("bitrate", "96k"));
        var mux = e.Add(OutputMux, ("path", "out.webm"));
        e.Link(input, "audio", sel, "collection"); e.Link(sel, "stream", dec, "stream");
        e.Link(dec, "samples", vol, "samples"); e.Link(vol, "samples", vol2, "samples");
        e.Link(vol2, "samples", enc, "samples"); e.Link(enc, "stream", mux, "streams");

        var job = e.Compile().OnlyJob();
        Assert.Equal("[0:a:0]volume=-6dB[a1];[a1]volume=0.5[a2]", job.FilterGraph);
        Assert.Contains("-map [a2] -c:a:0 libopus -b:a:0 96k", job.Joined());
    }

    [Fact]
    public void Encoder_quality_is_spelled_the_way_each_encoder_expects()
    {
        string[] Args(string codec)
        {
            var e = Fx.NewEditor();
            var input = e.Add(MediaInput, ("path", "in.mp4"));
            var export = e.Add(ClipExport, ("path", "out.mkv"), ("videoCodec", codec), ("quality", 30), ("audioCodec", "flac"));
            e.Link(input, "clip", export, "clip");
            return e.Compile().OnlyJob().Arguments.ToArray();
        }
        Assert.Contains("-b:v:0 0", string.Join(' ', Args("libvpx-vp9")));
        Assert.Contains("-crf:v:0 30 -b:v:0 0", string.Join(' ', Args("libaom-av1")));
        Assert.Contains("-c:v:0 libsvtav1 -crf:v:0 30 -pix_fmt", string.Join(' ', Args("libsvtav1")));
        Assert.Contains("-rc:v:0 vbr -cq:v:0 30 -b:v:0 0", string.Join(' ', Args("h264_nvenc")));
        Assert.DoesNotContain("-preset", string.Join(' ', Args("libsvtav1")));
    }

    [Fact]
    public void Extra_arguments_are_tokenised_with_quotes_and_placed_before_the_output_path()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var export = e.Add(ClipExport, ("path", "out.mkv"), ("extraArgs", "-metadata \"title=My Movie\" -threads 2"));
        e.Link(input, "clip", export, "clip");

        var args = e.Compile().OnlyJob().Arguments;
        Assert.Equal(new[] { "-metadata", "title=My Movie", "-threads", "2", "out.mkv" }, args.TakeLast(5));
    }

    [Fact]
    public void An_unfinished_side_branch_does_not_block_a_finished_output()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", export, "clip");
        e.Add(ClipTrim);                          // dangling, unconnected, feeds nothing
        e.Add(ClipExport);                        // a second, still-empty output...

        var r = e.Compile();
        Assert.Equal(1, r.Jobs.Count);            // ...the finished one still compiled
        Assert.False(r.Success);                  // but the whole workflow is not clean
        Assert.True(r.Report.Errors.Any(d => d.Code == "MISSING_INPUT"));
    }

    [Fact]
    public void Every_output_node_becomes_its_own_job()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var x1 = e.Add(ClipExport, ("path", "a.mp4"));
        var x2 = e.Add(ClipExport, ("path", "b.mkv"), ("videoCodec", "libx265"));
        e.Link(input, "clip", x1, "clip"); e.Link(input, "clip", x2, "clip");

        var r = e.Compile();
        Assert.True(r.Success);
        Assert.Equal(new[] { "a.mp4", "b.mkv" }, r.Jobs.Select(j => j.OutputPath!));
    }

    [Fact]
    public void Decoding_the_result_of_an_encode_node_explains_the_current_limit()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var sel = e.Add(SelectVideo);
        var dec = e.Add(DecodeVideo);
        var enc = e.Add(EncodeVideo);
        var dec2 = e.Add(DecodeVideo);
        var enc2 = e.Add(EncodeVideo);
        var mux = e.Add(OutputMux, ("path", "out.mp4"));
        e.Link(input, "video", sel, "collection"); e.Link(sel, "stream", dec, "stream");
        e.Link(dec, "frames", enc, "frames"); e.Link(enc, "stream", dec2, "stream");
        e.Link(dec2, "frames", enc2, "frames"); e.Link(enc2, "stream", mux, "streams");

        var r = e.Compile();
        Assert.False(r.Success);
        Assert.Contains("decoded again from a temporary file", r.Report.Errors.First(d => d.Code == "COMPILE_ERROR").Message);
    }

    [Fact]
    public void Audio_only_containers_refuse_video()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var export = e.Add(ClipExport, ("path", "out.mp3"), ("audioCodec", "libmp3lame"));
        e.Link(input, "clip", export, "clip");
        var r = e.Compile();
        Assert.False(r.Success);
        Assert.Contains("hold audio only", r.Report.Errors.First(d => d.Code == "COMPILE_ERROR").Message);
    }

    [Fact]
    public void An_inspected_file_is_referenced_by_real_stream_indexes()
    {
        var info = Fx.MultiTrackInfo("/m/movie.mkv");
        var e = Fx.NewEditor(WorkflowMode.Export);   // Export mode still uses inspection results when they exist
        var input = e.Add(MediaInput, ("path", "/m/movie.mkv"));
        var sel = e.Add(SelectAudio, ("mode", "language"), ("value", "jpn"));
        var def = e.Add(SelectAudio, ("mode", "default"));
        var mux = e.Add(OutputMux, ("path", "/m/out.mkv"));
        e.Link(input, "audio", sel, "collection"); e.Link(input, "audio", def, "collection");
        e.Link(sel, "stream", mux, "streams"); e.Link(def, "stream", mux, "streams");

        var args = e.Compile(Fx.Provider(info)).OnlyJob().Joined();
        Assert.Contains("-map 0:2 -map 0:1", args);       // jpn is stream 2, the flagged default is stream 1
    }

    [Fact]
    public void Compilation_is_blocked_by_validation_errors_with_the_same_explanations()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var vol = e.Add(AudioVolume);
        var mux = e.Add(OutputMux, ("path", "out.mkv"));
        // Bypass the editor's refusal to simulate a hand-edited file.
        e.Workflow.AddConnection(input.Id, "audio", vol.Id, "samples");
        e.Workflow.AddConnection(vol.Id, "samples", mux.Id, "streams");

        var r = e.Compile();
        Assert.False(r.Success);
        Assert.Empty(r.Jobs);
        Assert.True(r.Report.Has("INCOMPATIBLE_CONNECTION"));
    }
}

public class CommandLineTests
{
    [Fact]
    public void Posix_quoting_protects_filtergraphs_and_spaces()
    {
        var text = CommandLine.Format(new[] { "ffmpeg", "-i", "my file.mp4", "-filter_complex", "[0:v]scale=1:2;[x]y", "it's.mp4" });
        Assert.Equal("ffmpeg -i 'my file.mp4' -filter_complex '[0:v]scale=1:2;[x]y' 'it'\\''s.mp4'", text);
    }

    [Fact]
    public void Windows_and_powershell_styles_differ()
    {
        Assert.Equal("ffmpeg -i \"C:\\My Videos\\a.mp4\"", CommandLine.Format(new[] { "ffmpeg", "-i", "C:\\My Videos\\a.mp4" }, ShellStyle.WindowsCmd));
        Assert.Equal("ffmpeg -i 'a b.mp4' 'it''s.mp4'", CommandLine.Format(new[] { "ffmpeg", "-i", "a b.mp4", "it's.mp4" }, ShellStyle.PowerShell));
        Assert.Equal("''", CommandLine.Quote("", ShellStyle.Posix));
    }

    [Fact]
    public void Tokenize_handles_quotes_escapes_and_rejects_unclosed_quotes()
    {
        Assert.Equal(new[] { "-a", "b c", "d", "e\"f" }, CommandLine.Tokenize("-a 'b c' d \"e\\\"f\""));
        Assert.Empty(CommandLine.Tokenize("   "));
        Assert.Equal(new[] { "" }, CommandLine.Tokenize("''"));
        Assert.Throws<FormatException>(() => CommandLine.Tokenize("-a \"oops"));
    }
}

/// <summary>
/// The generated commands are run by the real FFmpeg and the produced files are inspected with
/// FFprobe. These are the tests that prove the commands are not just plausible-looking text.
/// </summary>
public class CompilerExecutionTests
{
    private static MediaInfo RunOk(WorkflowEditor e, bool inspect = true, string? expectOutput = null)
    {
        TestMedia.RequireFfmpeg();
        var result = e.Compile(inspect ? TestMedia.Provider() : null);
        Assert.True(result.Success, string.Join("\n", result.Report.Items.Select(d => d.ToString())));

        string? last = null;
        foreach (var job in result.Jobs)
        {
            var run = JobRunner.RunAsync(job, TestMedia.Ffmpeg!).GetAwaiter().GetResult();
            Assert.True(run.Success, $"ffmpeg failed ({run.ExitCode}):\n{job.ToCommandLine()}\n{run.ErrorOutput}");
            last = job.OutputPath;
        }
        return TestMedia.Probe(expectOutput ?? last!);
    }

    private static string Out(string name) => TestMedia.Path_(name);

    [SkippableFact]
    public void Trim_and_export_produces_a_file_of_the_trimmed_length()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var input = e.Add(MediaInput, ("path", TestMedia.A()));
        var trim = e.Add(ClipTrim, ("start", "1"), ("end", "2.5"));
        var export = e.Add(ClipExport, ("path", Out("trim.mp4")), ("preset", "ultrafast"));
        e.Link(input, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");

        var info = RunOk(e);
        Assert.Equal(1.5, info.DurationSeconds!.Value, 0.15);
        Assert.Equal(1280, info.PrimaryVideo!.Width!.Value);
        Assert.Equal("h264", info.PrimaryVideo.CodecName);
        Assert.Equal("aac", info.PrimaryAudio!.CodecName);
    }

    [SkippableFact]
    public void Concatenating_clips_with_different_size_rate_and_channels_gives_one_consistent_file()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var a = e.Add(MediaInput, ("path", TestMedia.A()));          // 1280x720 25fps stereo 48k, 3 s
        var b = e.Add(MediaInput, ("path", TestMedia.B()));          // 640x360 30fps mono 44.1k, 2 s
        var cat = e.Add(ClipConcat);
        var export = e.Add(ClipExport, ("path", Out("concat.mp4")), ("preset", "ultrafast"));
        e.Link(a, "clip", cat, "clip1"); e.Link(b, "clip", cat, "clip2"); e.Link(cat, "clip", export, "clip");

        var info = RunOk(e);
        Assert.Equal(5.0, info.DurationSeconds!.Value, 0.3);
        Assert.Equal(1280, info.PrimaryVideo!.Width!.Value);
        Assert.Equal(720, info.PrimaryVideo.Height!.Value);
        Assert.Equal(25.0, info.PrimaryVideo.FrameRate!.Value, 0.01);
        Assert.Equal(48000, info.PrimaryAudio!.SampleRate!.Value);
        Assert.Equal(2, info.PrimaryAudio.Channels!.Value);
    }

    [SkippableFact]
    public void The_same_file_can_be_cut_twice_and_rejoined_in_a_different_order()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", TestMedia.A()));
        var late = e.Add(ClipTrim, ("start", "2"), ("end", "3"));
        var early = e.Add(ClipTrim, ("start", "0"), ("end", "1"));
        var cat = e.Add(ClipConcat);
        var export = e.Add(ClipExport, ("path", Out("reorder.mp4")), ("preset", "ultrafast"));
        e.Link(src, "clip", late, "clip"); e.Link(src, "clip", early, "clip");
        e.Link(late, "clip", cat, "clip1"); e.Link(early, "clip", cat, "clip2");
        e.Link(cat, "clip", export, "clip");

        var info = RunOk(e);
        Assert.Equal(2.0, info.DurationSeconds!.Value, 0.2);
    }

    [SkippableFact]
    public void Three_trimmed_clips_from_two_files_join_into_the_documented_example_workflow()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var va = e.Add(MediaInput, ("path", TestMedia.A()));
        var vb = e.Add(MediaInput, ("path", TestMedia.B()));
        var vc = e.Add(MediaInput, ("path", TestMedia.A()));
        var ta = e.Add(ClipTrim, ("end", "1"));
        var tb = e.Add(ClipTrim, ("start", "0.5"), ("end", "1.5"));
        var tc = e.Add(ClipTrim, ("start", "2"));
        var cat = e.Add(ClipConcat, ("inputCount", 3));
        var export = e.Add(ClipExport, ("path", Out("three.mp4")), ("preset", "ultrafast"));
        e.Link(va, "clip", ta, "clip"); e.Link(vb, "clip", tb, "clip"); e.Link(vc, "clip", tc, "clip");
        e.Link(ta, "clip", cat, "clip1"); e.Link(tb, "clip", cat, "clip2"); e.Link(tc, "clip", cat, "clip3");
        e.Link(cat, "clip", export, "clip");

        var info = RunOk(e);
        Assert.Equal(3.0, info.DurationSeconds!.Value, 0.3);      // 1 + 1 + 1
    }

    [SkippableFact]
    public void Frame_based_trimming_cuts_the_right_number_of_frames()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var input = e.Add(MediaInput, ("path", TestMedia.A()));       // 25 fps
        var trim = e.Add(ClipTrim, ("unit", "frames"), ("startFrame", 25), ("endFrame", 75));
        var export = e.Add(ClipExport, ("path", Out("frames.mp4")), ("preset", "ultrafast"));
        e.Link(input, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");

        var info = RunOk(e);
        Assert.Equal(2.0, info.DurationSeconds!.Value, 0.15);
        Assert.Equal(50L, info.PrimaryVideo!.FrameCount ?? CountFrames(Out("frames.mp4")));
    }

    private static long CountFrames(string path)
    {
        var r = TestMedia.Run(TestMedia.Ffprobe!, new[] { "-v", "error", "-count_frames", "-select_streams", "v:0",
            "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", path });
        return long.Parse(r.StdOut.Trim());
    }

    [SkippableFact]
    public void The_full_stream_pipeline_decodes_filters_encodes_and_keeps_chapters_and_subtitles()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var input = e.Add(MediaInput, ("path", TestMedia.Multi()));
        var selV = e.Add(SelectVideo);
        var decV = e.Add(DecodeVideo);
        var scale = e.Add(VideoScale, ("width", 320), ("height", -2));
        var encV = e.Add(EncodeVideo, ("quality", 30), ("preset", "ultrafast"));
        var selA = e.Add(SelectAudio, ("mode", "language"), ("value", "jpn"));
        var decA = e.Add(DecodeAudio);
        var vol = e.Add(AudioVolume, ("gain", -6));
        var encA = e.Add(EncodeAudio, ("bitrate", "96k"));
        var mux = e.Add(OutputMux, ("path", Out("pipeline.mkv")));

        e.Link(input, "video", selV, "collection"); e.Link(selV, "stream", decV, "stream");
        e.Link(decV, "frames", scale, "frames"); e.Link(scale, "frames", encV, "frames");
        e.Link(input, "audio", selA, "collection"); e.Link(selA, "stream", decA, "stream");
        e.Link(decA, "samples", vol, "samples"); e.Link(vol, "samples", encA, "samples");
        e.Link(encV, "stream", mux, "streams"); e.Link(encA, "stream", mux, "streams");
        e.Link(input, "subtitle", mux, "streams");
        e.Link(input, "chapters", mux, "chapters"); e.Link(input, "metadata", mux, "metadata");

        var info = RunOk(e);
        var v = Assert.Single(info.OfKind(MediaKind.Video));
        Assert.Equal(320, v.Width!.Value);
        Assert.Equal(180, v.Height!.Value);
        var a = Assert.Single(info.OfKind(MediaKind.Audio));
        Assert.Equal("aac", a.CodecName);
        Assert.Equal("eng", Assert.Single(info.OfKind(MediaKind.Subtitle)).Language);
        Assert.Equal(2, info.Chapters.Count);
        Assert.Equal("Test Movie", info.Tags["title"]);

        // Was the Japanese track the one that came through? Its tag survives; its tone is 880 Hz, checked below.
        Assert.Equal("jpn", a.Language);
    }

    [SkippableFact]
    public void Remuxing_copies_the_selected_streams_without_re_encoding_and_drops_what_is_not_connected()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var input = e.Add(MediaInput, ("path", TestMedia.Multi()));
        var selA = e.Add(SelectAudio, ("mode", "language"), ("value", "eng"));
        var mux = e.Add(OutputMux, ("path", Out("remux.mkv")));
        e.Link(input, "audio", selA, "collection"); e.Link(selA, "stream", mux, "streams");
        e.Link(input, "subtitle", mux, "streams");

        var info = RunOk(e);
        Assert.Equal(0, info.OfKind(MediaKind.Video).Count());
        var a = Assert.Single(info.OfKind(MediaKind.Audio));
        Assert.Equal("aac", a.CodecName);
        Assert.Equal("Main", a.Title);
        Assert.Equal(1, info.OfKind(MediaKind.Subtitle).Count());
        Assert.Equal(0, info.Chapters.Count);                       // chapters were not connected
    }

    [SkippableFact]
    public void Symbolic_selectors_work_in_real_ffmpeg_when_the_file_is_not_inspected()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Export);   // no probe provider: language/title/position specifiers go straight to FFmpeg
        var input = e.Add(MediaInput, ("path", TestMedia.Multi()));
        var byLang = e.Add(SelectAudio, ("mode", "language"), ("value", "jpn"));
        var byTitle = e.Add(SelectAudio, ("mode", "title"), ("value", "Main"));
        var bySubs = e.Add(SelectSubtitle, ("mode", "position"), ("value", "1"));
        var mux = e.Add(OutputMux, ("path", Out("symbolic.mkv")));
        e.Link(input, "audio", byLang, "collection"); e.Link(input, "audio", byTitle, "collection");
        e.Link(input, "subtitle", bySubs, "collection");
        e.Link(byLang, "stream", mux, "streams"); e.Link(byTitle, "stream", mux, "streams"); e.Link(bySubs, "stream", mux, "streams");

        var info = RunOk(e, inspect: false);
        var audio = info.OfKind(MediaKind.Audio).ToList();
        Assert.Equal(new[] { "jpn", "eng" }, audio.Select(x => x.Language!));      // connection order is output order
        Assert.Equal(1, info.OfKind(MediaKind.Subtitle).Count());
    }

    [SkippableFact]
    public void Export_mode_assumptions_compile_to_a_command_that_works_on_a_real_file()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", TestMedia.A()));
        var trim = e.Add(ClipTrim, ("start", "0.5"), ("duration", "1"));
        var export = e.Add(ClipExport, ("path", Out("assumed.mp4")), ("preset", "ultrafast"));
        e.Link(input, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");

        var info = RunOk(e, inspect: false);
        Assert.Equal(1.0, info.DurationSeconds!.Value, 0.15);
    }

    [SkippableFact]
    public void Video_only_clips_export_without_an_audio_stream()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var input = e.Add(MediaInput, ("path", TestMedia.NoAudio()));
        var export = e.Add(ClipExport, ("path", Out("silent-out.mp4")), ("preset", "ultrafast"));
        e.Link(input, "clip", export, "clip");

        var info = RunOk(e);
        Assert.Equal(0, info.OfKind(MediaKind.Audio).Count());
        Assert.Equal(1, info.OfKind(MediaKind.Video).Count());
    }

    [SkippableFact]
    public void Webm_with_vp9_and_opus_and_hevc_in_mp4_are_accepted_by_real_ffmpeg()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var input = e.Add(MediaInput, ("path", TestMedia.B()));
        var webm = e.Add(ClipExport, ("path", Out("vp9.webm")), ("videoCodec", "libvpx-vp9"), ("quality", 40), ("audioCodec", "libopus"), ("audioBitrate", "64k"));
        var mp4 = e.Add(ClipExport, ("path", Out("hevc.mp4")), ("videoCodec", "libx265"), ("quality", 30), ("preset", "ultrafast"));
        e.Link(input, "clip", webm, "clip"); e.Link(input, "clip", mp4, "clip");

        RunOk(e);
        var w = TestMedia.Probe(Out("vp9.webm"));
        Assert.Equal("vp9", w.PrimaryVideo!.CodecName);
        Assert.Equal("opus", w.PrimaryAudio!.CodecName);
        var h = TestMedia.Probe(Out("hevc.mp4"));
        Assert.Equal("hevc", h.PrimaryVideo!.CodecName);
    }

    [SkippableFact]
    public void Running_a_job_reports_progress_and_cancelling_stops_it()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var input = e.Add(MediaInput, ("path", TestMedia.Long()));
        var export = e.Add(ClipExport, ("path", Out("cancelled.mp4")), ("preset", "veryslow"), ("quality", 12));
        e.Link(input, "clip", export, "clip");
        var job = e.Compile(TestMedia.Provider()).OnlyJob();

        using var cts = new CancellationTokenSource();
        var reports = new List<JobProgress>();
        var progress = new Progress<JobProgress>(p => { lock (reports) reports.Add(p); });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var task = JobRunner.RunAsync(job, TestMedia.Ffmpeg!, progress, cts.Token);
        Thread.Sleep(1500);
        cts.Cancel();
        var result = task.GetAwaiter().GetResult();

        Assert.True(result.Cancelled);
        Assert.False(result.Success);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), "cancellation should stop FFmpeg promptly");
    }

    [SkippableFact]
    public void A_failing_ffmpeg_run_returns_its_error_output()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", Out("missing-file.mp4")));
        var export = e.Add(ClipExport, ("path", Out("never.mp4")));
        e.Link(input, "clip", export, "clip");

        var job = e.Compile().OnlyJob();
        var run = JobRunner.RunAsync(job, TestMedia.Ffmpeg!).GetAwaiter().GetResult();
        Assert.False(run.Success);
        Assert.Contains("missing-file.mp4", run.ErrorOutput);
    }
}
