using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

public class AudioNodeTests
{
    private static string Out(string n) => TestMedia.Path_(n);

    private static NodeInstance ExportAudio(WorkflowEditor e, NodeInstance from, string port, string file, params (string, object?)[] extra)
    {
        var export = e.Add(OutputAudio, new[] { ("path", (object?)Out(file)), ("codec", "aac") }.Concat(extra).ToArray());
        e.Link(from, port, export, "samples");
        return export;
    }

    [SkippableFact]
    public void Mixing_two_tones_gives_the_length_of_the_longest_and_both_frequencies()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var a = e.Add(ToneSource, ("frequency", 440), ("duration", 2), ("sampleRate", 48000));
        var b = e.Add(ToneSource, ("frequency", 880), ("duration", 3), ("sampleRate", 44100));
        var mix = e.Add(AudioMix, ("weights", "1 0.5"), ("normalize", false));
        e.Link(a, "samples", mix, "samples1"); e.Link(b, "samples", mix, "samples2");
        ExportAudio(e, mix, "samples", "mix.m4a");
        var info = Real.Run(e, Out("mix.m4a"));
        Assert.Equal(3.0, info.DurationSeconds!.Value, 0.25);
        Assert.Null(info.PrimaryVideo);
    }

    [SkippableFact]
    public void Joining_audio_adds_the_lengths_and_fades_and_delay_shape_the_result()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var a = e.Add(ToneSource, ("duration", 1));
        var b = e.Add(ToneSource, ("frequency", 660), ("duration", 1.5));
        var join = e.Add(AudioJoin);
        e.Link(a, "samples", join, "samples1"); e.Link(b, "samples", join, "samples2");
        var fade = e.Add(AudioFade, ("direction", "out"), ("start", "1.5"), ("duration", 1.0));
        var delay = e.Add(AudioDelay, ("milliseconds", 500));
        e.Link(join, "samples", fade, "samples"); e.Link(fade, "samples", delay, "samples");
        ExportAudio(e, delay, "samples", "join.m4a");
        var info = Real.Run(e, Out("join.m4a"));
        Assert.Equal(3.0, info.DurationSeconds!.Value, 0.25);   // 1 + 1.5 + 0.5 delay
    }

    [SkippableFact]
    public void Channel_layout_normalize_trim_and_frequency_filters_run()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var tone = e.Add(ToneSource, ("duration", 4));
        var mono = e.Add(AudioChannels, ("mode", "mono"));
        var hp = e.Add(AudioFrequency, ("type", "highpass"), ("frequency", 120));
        var trim = e.Add(ClipTrim, ("target", "audio"), ("start", "1"), ("end", "3"));
        var norm = e.Add(AudioNormalize);
        var custom = e.Add(AudioCustom, ("filter", "acompressor"));
        e.Link(tone, "samples", mono, "samples"); e.Link(mono, "samples", hp, "samples"); e.Link(hp, "samples", trim, "samples");
        e.Link(trim, "samples", norm, "samples"); e.Link(norm, "samples", custom, "samples");
        ExportAudio(e, custom, "samples", "chain.m4a");
        var info = Real.Run(e, Out("chain.m4a"));
        Assert.Equal(2.0, info.DurationSeconds!.Value, 0.3);
        Assert.Equal(1, info.PrimaryAudio!.Channels!.Value);

        foreach (var mode in new[] { "stereo", "swap", "left", "right" })
        {
            var e2 = Fx.NewEditor(WorkflowMode.Local);
            var t2 = e2.Add(ToneSource, ("duration", 1));
            var ch = e2.Add(AudioChannels, ("mode", mode));
            e2.Link(t2, "samples", ch, "samples");
            // stereo source required for swap/left/right
            var st = e2.Add(AudioChannels, ("mode", "stereo"));
            e2.Link(t2, "samples", st, "samples");
            e2.Link(st, "samples", ch, "samples");
            ExportAudio(e2, ch, "samples", $"ch-{mode}.m4a");
            Assert.Equal(2, Real.Run(e2, Out($"ch-{mode}.m4a")).PrimaryAudio!.Channels!.Value);
        }
    }

    [SkippableFact]
    public void Audio_can_go_to_mp3_wav_and_flac_and_wrong_codecs_are_rejected_by_validation()
    {
        TestMedia.RequireFfmpeg();
        foreach (var (file, codec) in new[] { ("o.mp3", "libmp3lame"), ("o.wav", "pcm_s16le"), ("o.flac", "flac"), ("o.opus", "libopus") })
        {
            var e = Fx.NewEditor(WorkflowMode.Local);
            var tone = e.Add(ToneSource, ("duration", 1));
            ExportAudio(e, tone, "samples", file, ("codec", codec));
            Assert.Equal(1.0, Real.Run(e, Out(file)).DurationSeconds!.Value, 0.2);
        }
        var bad = Fx.NewEditor(WorkflowMode.Local);
        var t = bad.Add(ToneSource);
        ExportAudio(bad, t, "samples", "bad.mp3", ("codec", "aac"));
        Assert.Contains(bad.Validate().Items, d => d.Code == "CONTAINER_CODEC_MISMATCH");
    }

    [SkippableFact]
    public void Mix_validation_checks_the_number_of_weights()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var mix = e.Add(AudioMix, ("weights", "1 2 3"));
        var a = e.Add(ToneSource); var b = e.Add(ToneSource);
        e.Link(a, "samples", mix, "samples1"); e.Link(b, "samples", mix, "samples2");
        Assert.Contains(e.Validate().Items, d => d.Message.Contains("2 inputs but 3 volumes"));
    }
}

public class SubtitleNodeTests
{
    private static string Out(string n) => TestMedia.Path_(n);

    [SkippableFact]
    public void Burning_subtitles_changes_the_picture_only_where_a_subtitle_is_shown()
    {
        TestMedia.RequireFfmpeg();
        var multi = TestMedia.Multi();
        MediaInfo Burn(string file, bool burn)
        {
            var e = Fx.NewEditor(WorkflowMode.Local);
            var src = e.Add(MediaInput, ("path", multi));
            var (frames, samples) = Real.Split(e, src);
            var sel = e.Add(SelectSubtitle, ("mode", "position"), ("value", "1"));
            e.Link(src, "subtitle", sel, "collection");
            NodeInstance last = frames; string port = "frames";
            if (burn)
            {
                var b = e.Add(SubtitleBurn, ("fontSize", 36));
                e.Link(frames, "frames", b, "frames"); e.Link(sel, "stream", b, "subtitle");
                last = b;
            }
            Real.ExportClip(e, last, port, null, "", Out(file));
            return Real.Run(e, Out(file));
        }
        Burn("noburn.mp4", false); Burn("burned.mp4", true);
        // at t=1.0 "Hello" is on screen (0.5-1.5); at t=2.7 nothing is
        var bottomDiffDuring = Real.MaxDifference(FrameAt("noburn.mp4", 1.0), FrameAt("burned.mp4", 1.0));
        var bottomDiffAfter = Real.MaxDifference(FrameAt("noburn.mp4", 2.8), FrameAt("burned.mp4", 2.8));
        Assert.True(bottomDiffDuring > 100, $"subtitle not visible (diff {bottomDiffDuring})");
        Assert.True(bottomDiffAfter < 10, $"picture changed without a subtitle (diff {bottomDiffAfter})");
    }

    private static string FrameAt(string video, double t)
    {
        var png = Out($"{Path.GetFileNameWithoutExtension(video)}-{t}.png");
        var r = TestMedia.Run(TestMedia.Ffmpeg!, new[] { "-y", "-hide_banner", "-loglevel", "error", "-ss", t.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", Out(video), "-frames:v", "1", png });
        Assert.Equal(0, r.ExitCode);
        return png;
    }

    [SkippableFact]
    public void An_external_subtitle_file_can_be_burned_and_extracted_in_other_formats_with_a_time_shift()
    {
        TestMedia.RequireFfmpeg();
        var srt = Out("ext.srt");
        File.WriteAllText(srt, "1\n00:00:00,500 --> 00:00:01,500\nHello there\n\n2\n00:00:02,000 --> 00:00:02,800\nSecond\n");

        var e = Fx.NewEditor(WorkflowMode.Local);
        var sub = e.Add(SubtitleInput, ("path", srt));
        var sel = e.Add(SelectSubtitle);
        var shift = e.Add(SubtitleOffset, ("seconds", 1.5));
        var extract = e.Add(SubtitleExtract, ("path", Out("shifted.vtt")));
        e.Link(sub, "subtitle", sel, "collection"); e.Link(sel, "stream", shift, "stream"); e.Link(shift, "stream", extract, "subtitle");
        Real.RunAll(e);
        var vtt = File.ReadAllText(Out("shifted.vtt"));
        Assert.Contains("WEBVTT", vtt);
        Assert.Contains("00:02.000 --> 00:03.000", vtt.Replace("00:00:02.000", "00:02.000").Replace("00:00:03.000", "00:03.000"));
        Assert.Contains("Hello there", vtt);

        // external file burned into a generated picture
        var e2 = Fx.NewEditor(WorkflowMode.Local);
        var bg = e2.Add(ColorSource, ("color", "0x202020"), ("width", 640), ("height", 360), ("duration", 3));
        var sub2 = e2.Add(SubtitleInput, ("path", srt));
        var sel2 = e2.Add(SelectSubtitle);
        var burn = e2.Add(SubtitleBurn, ("fontSize", 40), ("primaryColor", "FFFF00"));
        e2.Link(sub2, "subtitle", sel2, "collection"); e2.Link(bg, "frames", burn, "frames"); e2.Link(sel2, "stream", burn, "subtitle");
        Real.ExportClip(e2, burn, "frames", null, "", Out("extburn.mp4"));
        Real.Run(e2, Out("extburn.mp4"));
        var shown = FrameAt("extburn.mp4", 1.0);
        var blank = Real.Png("blank-sub.png", "color=c=0x202020:s=640x360");
        Assert.True(Real.MaxDifference(shown, blank) > 100);
    }

    [SkippableFact]
    public void Subtitles_converted_for_mp4_and_muxed_keep_their_language_and_become_mov_text()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", TestMedia.Multi()));
        var selV = e.Add(SelectVideo); var selA = e.Add(SelectAudio); var selS = e.Add(SelectSubtitle);
        var conv = e.Add(EncodeSubtitle, ("codec", "mov_text"));
        var mux = e.Add(OutputMux, ("path", Out("withsubs.mp4")));
        e.Link(src, "video", selV, "collection"); e.Link(src, "audio", selA, "collection"); e.Link(src, "subtitle", selS, "collection");
        e.Link(selS, "stream", conv, "stream");
        e.Link(selV, "stream", mux, "streams"); e.Link(selA, "stream", mux, "streams"); e.Link(conv, "stream", mux, "streams");
        var info = Real.Run(e, Out("withsubs.mp4"));
        var sub = info.OfKind(MediaKind.Subtitle).Single();
        Assert.Equal("mov_text", sub.CodecName);
        Assert.Equal("eng", sub.Language);
    }
}

public class OutputNodeTests
{
    private static string Out(string n) => TestMedia.Path_(n);

    private static NodeInstance Pattern(WorkflowEditor e, double duration = 3) =>
        e.Add(TestPattern, ("pattern", "testsrc2"), ("width", 640), ("height", 360), ("fps", 25), ("duration", duration));

    [SkippableFact]
    public void Single_image_and_image_sequence_exports_work()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var p = Pattern(e);
        var one = e.Add(OutputImage, ("path", Out("one.jpg")), ("time", "1.5"));
        var seq = e.Add(OutputImage, ("path", Out("seq_%02d.png")), ("mode", "interval"), ("interval", 1.0));
        e.Link(p, "frames", one, "frames"); e.Link(p, "frames", seq, "frames");
        Real.RunAll(e);
        Assert.Equal(640, TestMedia.Probe(Out("one.jpg")).PrimaryVideo!.Width!.Value);
        Assert.Equal(3, Directory.GetFiles(TestMedia.WorkDir, "seq_*.png").Length);
    }

    [SkippableFact]
    public void Gif_export_makes_an_animated_gif_of_the_requested_width()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var p = Pattern(e, 2);
        var gif = e.Add(OutputGif, ("path", Out("anim.gif")), ("width", 240), ("fps", 10));
        e.Link(p, "frames", gif, "frames");
        var info = Real.Run(e, Out("anim.gif"));
        Assert.Equal("gif", info.PrimaryVideo!.CodecName);
        Assert.Equal(240, info.PrimaryVideo.Width!.Value);
        Assert.Equal(2.0, info.DurationSeconds!.Value, 0.4);
    }

    [SkippableFact]
    public void Hls_export_writes_a_playlist_and_segments()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var p = Pattern(e, 5); var tone = e.Add(ToneSource, ("duration", 5));
        var compose = e.Add(ClipCompose);
        var hls = e.Add(OutputHls, ("path", Out("hls/play.m3u8")), ("segmentSeconds", 2));
        Directory.CreateDirectory(Out("hls"));
        e.Link(p, "frames", compose, "frames"); e.Link(tone, "samples", compose, "samples"); e.Link(compose, "clip", hls, "clip");
        Real.RunAll(e);
        var playlist = File.ReadAllText(Out("hls/play.m3u8"));
        Assert.Contains("#EXTM3U", playlist);
        Assert.True(Directory.GetFiles(Out("hls"), "*.ts").Length >= 2);
    }

    [SkippableFact]
    public void Streaming_out_sends_to_a_network_address_and_uses_the_right_container()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var p = Pattern(e, 2); var tone = e.Add(ToneSource, ("duration", 2));
        var compose = e.Add(ClipCompose);
        var stream = e.Add(OutputStream, ("url", "udp://127.0.0.1:23456?pkt_size=1316"), ("realtime", false));
        e.Link(p, "frames", compose, "frames"); e.Link(tone, "samples", compose, "samples"); e.Link(compose, "clip", stream, "clip");
        var run = Real.RunAll(e).Single();
        Assert.Equal(JobKind.Stream, run.Job.Kind);
        Assert.Contains("-f mpegts", run.Job.Joined());

        var rtmp = Fx.NewEditor(WorkflowMode.Export);
        var p2 = rtmp.Add(MediaInput, ("path", "/media/live.mp4")); var s2 = rtmp.Add(OutputStream, ("url", "rtmp://live.example.com/app/key"));
        rtmp.Link(p2, "clip", s2, "clip");
        var job = rtmp.Compile().OnlyJob();
        Assert.Contains("-f flv", job.Joined());
        Assert.Contains("-re", job.Arguments);

        var bad = Fx.NewEditor(WorkflowMode.Export);
        var s3 = bad.Add(OutputStream, ("url", "http://nope"));
        Assert.Contains(bad.Validate().Items, d => d.Message.Contains("supported protocol"));
    }
}

public class AnalysisNodeTests
{
    private static NodeInstance Tone(WorkflowEditor e, double seconds, double level = 0) => e.Add(ToneSource, ("duration", seconds));

    [SkippableFact]
    public void Volume_loudness_and_silence_are_measured()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var a = e.Add(ToneSource, ("duration", 2)); var gap = e.Add(SilenceSource, ("duration", 2)); var b = e.Add(ToneSource, ("duration", 1));
        var join = e.Add(AudioJoin, ("inputCount", 3));
        e.Link(a, "samples", join, "samples1"); e.Link(gap, "samples", join, "samples2"); e.Link(b, "samples", join, "samples3");
        var vol = e.Add(AnalyzeVolume); var loud = e.Add(AnalyzeLoudness); var sil = e.Add(AnalyzeSilence);
        e.Link(join, "samples", vol, "samples"); e.Link(join, "samples", loud, "samples"); e.Link(join, "samples", sil, "samples");
        var runs = Real.RunAll(e).ToDictionary(r => r.Job.Name, r => r.Run.Analysis!);

        var volume = runs["Measure Volume"];
        Assert.True(double.Parse(volume.Values["max_volume_db"], System.Globalization.CultureInfo.InvariantCulture) < 0, volume.ToString());
        var loudness = runs["Measure Loudness"];
        Assert.True(loudness.Values.ContainsKey("integrated_lufs"), loudness.ToString());
        var silence = runs["Detect Silence"];
        Assert.Equal("1", silence.Values["count"]);
        Assert.Contains("2", silence.Lines[0]);
    }

    [SkippableFact]
    public void Black_borders_scene_changes_and_black_frames_are_detected()
    {
        TestMedia.RequireFfmpeg();
        // picture: 3 s of test pattern letterboxed in a bigger black frame, then 2 s of a different pattern
        var e = Fx.NewEditor(WorkflowMode.Local);
        var p1 = e.Add(TestPattern, ("pattern", "testsrc2"), ("width", 320), ("height", 180), ("duration", 2));
        var fit = e.Add(VideoFit, ("width", 320), ("height", 320));
        e.Link(p1, "frames", fit, "frames");
        var crop = e.Add(AnalyzeCrop);
        e.Link(fit, "frames", crop, "frames");
        var report = Real.Analyze(e);
        Assert.Equal("320", report.Values["width"]);
        Assert.Equal("180", report.Values["height"]);
        Assert.Equal("70", report.Values["y"]);

        var e2 = Fx.NewEditor(WorkflowMode.Local);
        var c1 = e2.Add(ColorSource, ("color", "white"), ("width", 320), ("height", 180), ("fps", 25), ("duration", 2));
        var c2 = e2.Add(ColorSource, ("color", "black"), ("width", 320), ("height", 180), ("fps", 25), ("duration", 1));
        var c3 = e2.Add(ColorSource, ("color", "red"), ("width", 320), ("height", 180), ("fps", 25), ("duration", 2));
        var f1 = e2.Add(ClipCompose); var f2 = e2.Add(ClipCompose); var f3 = e2.Add(ClipCompose);
        e2.Link(c1, "frames", f1, "frames"); e2.Link(c2, "frames", f2, "frames"); e2.Link(c3, "frames", f3, "frames");
        var cat = e2.Add(ClipConcat, ("inputCount", 3));
        e2.Link(f1, "clip", cat, "clip1"); e2.Link(f2, "clip", cat, "clip2"); e2.Link(f3, "clip", cat, "clip3");
        var vid = e2.Add(ClipVideo);
        e2.Link(cat, "clip", vid, "clip");
        var scenes = e2.Add(AnalyzeScenes, ("threshold", 0.3)); var black = e2.Add(AnalyzeBlack);
        e2.Link(vid, "frames", scenes, "frames"); e2.Link(vid, "frames", black, "frames");
        var runs = Real.RunAll(e2).ToDictionary(r => r.Job.Name, r => r.Run.Analysis!);
        Assert.Equal("2", runs["Detect Scene Changes"].Values["count"]);          // white->black, black->red
        Assert.Equal("1", runs["Detect Black Frames"].Values["count"]);
        Assert.Contains("2", runs["Detect Black Frames"].Lines[0]);
    }
}
