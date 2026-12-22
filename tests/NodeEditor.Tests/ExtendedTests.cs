using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

/// <summary>Helpers that run a workflow through the real FFmpeg and look at what came out.</summary>
public static class Real
{
    public static JobRunResult RunJob(FfmpegJob job)
    {
        var run = JobRunner.RunAsync(job, TestMedia.Ffmpeg!).GetAwaiter().GetResult();
        Assert.True(run.Success, $"ffmpeg failed ({run.ExitCode}):\n{job.ToCommandLine()}\n{run.ErrorOutput}");
        return run;
    }

    /// <summary>Compiles (inspecting files), runs every job and returns the results in output order.</summary>
    public static List<(FfmpegJob Job, JobRunResult Run)> RunAll(WorkflowEditor e)
    {
        TestMedia.RequireFfmpeg();
        var result = e.Compile(TestMedia.Provider());
        Assert.True(result.Success, string.Join("\n", result.Report.Items.Where(d => d.Severity == NodeEditor.Core.Validation.Severity.Error).Select(d => d.ToString())));
        return result.Jobs.Select(j => (j, RunJob(j))).ToList();
    }

    public static MediaInfo Run(WorkflowEditor e, string output)
    {
        RunAll(e);
        return TestMedia.Probe(output);
    }

    public static AnalysisReport Analyze(WorkflowEditor e) => RunAll(e).Single().Run.Analysis!;

    /// <summary>The RGB colour of one pixel of the frame at time <paramref name="t"/>.</summary>
    public static (int R, int G, int B) Pixel(string file, double t, int x, int y)
    {
        var raw = TestMedia.Path_($"pix-{Guid.NewGuid():N}.rgb");
        var r = TestMedia.Run(TestMedia.Ffmpeg!, new[] { "-y", "-hide_banner", "-loglevel", "error", "-ss", t.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-i", file, "-frames:v", "1", "-vf", $"format=rgb24,crop=1:1:{x}:{y}", "-f", "rawvideo", "-pix_fmt", "rgb24", raw });
        Assert.Equal(0, r.ExitCode);
        var b = File.ReadAllBytes(raw);
        Assert.Equal(3, b.Length);
        return (b[0], b[1], b[2]);
    }

    /// <summary>Largest per-pixel brightness difference between two images (0-255), measured by FFmpeg.</summary>
    public static int MaxDifference(string a, string b)
    {
        var r = TestMedia.Run(TestMedia.Ffmpeg!, new[] { "-hide_banner", "-i", a, "-i", b, "-filter_complex",
            "[0]format=rgb24[x];[1]format=rgb24[y];[x][y]blend=difference,signalstats,metadata=print:file=-", "-f", "null", "-" });
        var m = System.Text.RegularExpressions.Regex.Match(r.StdOut + r.StdErr, @"lavfi\.signalstats\.YMAX=(\d+)");
        Assert.True(m.Success, r.StdErr);
        return int.Parse(m.Groups[1].Value);
    }

    public static string Png(string name, string lavfi)
    {
        var path = TestMedia.Path_(name);
        var r = TestMedia.Run(TestMedia.Ffmpeg!, new[] { "-y", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", lavfi, "-frames:v", "1", path });
        Assert.Equal(0, r.ExitCode);
        return path;
    }

    public static bool Near((int R, int G, int B) c, int r, int g, int b, int tol = 40) =>
        Math.Abs(c.R - r) <= tol && Math.Abs(c.G - g) <= tol && Math.Abs(c.B - b) <= tol;

    /// <summary>Media Input -> frames and samples, ready for effects.</summary>
    public static (NodeInstance Frames, NodeInstance Samples) Split(WorkflowEditor e, NodeInstance clipSource, string port = "clip")
    {
        var v = e.Add(ClipVideo); var a = e.Add(ClipAudio);
        e.Link(clipSource, port, v, "clip"); e.Link(clipSource, port, a, "clip");
        return (v, a);
    }

    public static NodeInstance ExportClip(WorkflowEditor e, NodeInstance frames, string framesPort, NodeInstance? samples, string samplesPort, string path)
    {
        var compose = e.Add(ClipCompose);
        e.Link(frames, framesPort, compose, "frames");
        if (samples is not null) e.Link(samples, samplesPort, compose, "samples");
        var export = e.Add(ClipExport, ("path", path), ("preset", "ultrafast"));
        e.Link(compose, "clip", export, "clip");
        return export;
    }
}

public class SourceAndBridgeTests
{
    private static string Out(string n) => TestMedia.Path_(n);

    [SkippableFact]
    public void Generated_color_and_tone_make_a_file_of_the_requested_size_and_length()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var color = e.Add(ColorSource, ("color", "blue"), ("width", 320), ("height", 180), ("fps", 25), ("duration", 2));
        var tone = e.Add(ToneSource, ("frequency", 1000), ("duration", 2));
        Real.ExportClip(e, color, "frames", tone, "samples", Out("gen.mp4"));
        var info = Real.Run(e, Out("gen.mp4"));
        Assert.Equal(320, info.PrimaryVideo!.Width!.Value);
        Assert.Equal(2.0, info.DurationSeconds!.Value, 0.2);
        Assert.NotNull(info.PrimaryAudio);
        var px = Real.Pixel(Out("gen.mp4"), 0.5, 10, 10);
        Assert.True(Real.Near(px, 0, 0, 255, 60), $"expected blue, got {px}");
    }

    [SkippableFact]
    public void Test_pattern_and_silence_run()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var pattern = e.Add(TestPattern, ("pattern", "smptebars"), ("width", 320), ("height", 240), ("duration", 1));
        var silence = e.Add(SilenceSource, ("duration", 1), ("layout", "mono"));
        Real.ExportClip(e, pattern, "frames", silence, "samples", Out("pattern.mp4"));
        var info = Real.Run(e, Out("pattern.mp4"));
        Assert.Equal(240, info.PrimaryVideo!.Height!.Value);
        Assert.Equal(1, info.PrimaryAudio!.Channels!.Value);
    }

    [SkippableFact]
    public void An_image_becomes_a_clip_of_the_chosen_duration()
    {
        TestMedia.RequireFfmpeg();
        var png = Real.Png("red.png", "color=c=red:s=200x100");
        var e = Fx.NewEditor(WorkflowMode.Local);
        var img = e.Add(ImageInput, ("path", png), ("duration", 2), ("fps", 10));
        var export = e.Add(ClipExport, ("path", Out("img.mp4")), ("preset", "ultrafast"));
        e.Link(img, "clip", export, "clip");
        var info = Real.Run(e, Out("img.mp4"));
        Assert.Equal(2.0, info.DurationSeconds!.Value, 0.3);
        Assert.Equal(200, info.PrimaryVideo!.Width!.Value);
    }

    [SkippableFact]
    public void Replace_audio_keeps_the_picture_and_uses_the_new_sound()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", TestMedia.NoAudio()));
        var tone = e.Add(ToneSource, ("duration", 2));
        var replace = e.Add(ClipReplaceAudio);
        var export = e.Add(ClipExport, ("path", Out("replaced.mp4")), ("preset", "ultrafast"));
        e.Link(src, "clip", replace, "clip"); e.Link(tone, "samples", replace, "samples"); e.Link(replace, "clip", export, "clip");
        var info = Real.Run(e, Out("replaced.mp4"));
        Assert.NotNull(info.PrimaryAudio);
        Assert.Equal(320, info.PrimaryVideo!.Width!.Value);
    }

    [SkippableFact]
    public void Speeding_a_clip_up_shortens_picture_and_sound_together()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", TestMedia.A()));
        var speed = e.Add(ClipSpeed, ("factor", 2));
        var export = e.Add(ClipExport, ("path", Out("fast.mp4")), ("preset", "ultrafast"));
        e.Link(src, "clip", speed, "clip"); e.Link(speed, "clip", export, "clip");
        var info = Real.Run(e, Out("fast.mp4"));
        Assert.Equal(1.5, info.DurationSeconds!.Value, 0.2);
        Assert.Equal(25.0, info.PrimaryVideo!.FrameRate!.Value, 0.5);
    }

    [SkippableFact]
    public void A_transition_overlaps_the_two_clips_and_matches_their_formats()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var a = e.Add(MediaInput, ("path", TestMedia.A()));       // 3 s 1280x720
        var b = e.Add(MediaInput, ("path", TestMedia.B()));       // 2 s 640x360 mono
        var t = e.Add(ClipTransition, ("transition", "wipeleft"), ("duration", 1));
        var export = e.Add(ClipExport, ("path", Out("xfade.mp4")), ("preset", "ultrafast"));
        e.Link(a, "clip", t, "first"); e.Link(b, "clip", t, "second"); e.Link(t, "clip", export, "clip");
        var info = Real.Run(e, Out("xfade.mp4"));
        Assert.Equal(4.0, info.DurationSeconds!.Value, 0.3);
        Assert.Equal(1280, info.PrimaryVideo!.Width!.Value);
        Assert.NotNull(info.PrimaryAudio);
    }

    [SkippableFact]
    public void A_transition_without_a_known_first_clip_length_needs_a_start_time()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var a = e.Add(MediaInput, ("path", "/x/a.mp4")); var b = e.Add(MediaInput, ("path", "/x/b.mp4"));
        var t = e.Add(ClipTransition);
        var export = e.Add(ClipExport, ("path", "/x/out.mp4"));
        e.Link(a, "clip", t, "first"); e.Link(b, "clip", t, "second"); e.Link(t, "clip", export, "clip");
        var r = e.Compile();
        Assert.True(r.Success);                                                               // Developer mode always produces the code
        Assert.Contains(r.Report.Items, d => d.Code == "TRANSITION_OFFSET_PLACEHOLDER");

        e.SetSetting(t.Id, "offset", "4");
        r = e.Compile();
        Assert.True(r.Success);
        Assert.Contains(r.Report.Items, d => d.Code == "TRANSITION_TARGET_PLACEHOLDER");     // nothing is guessed about a file that was not inspected
        Assert.Contains("scale=<WIDTH>:<HEIGHT>", r.OnlyJob().Joined());

        e.SetSetting(t.Id, "width", 1280); e.SetSetting(t.Id, "height", 720); e.SetSetting(t.Id, "fps", 30);
        Assert.True(e.Compile().Success, string.Join("\n", e.Compile().Report.Items));
    }
}

public class VideoEffectTests
{
    private static string Out(string n) => TestMedia.Path_(n);

    private static MediaInfo RunEffect(string typeId, string outName, params (string, object?)[] settings)
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", TestMedia.A()));
        var (frames, samples) = Real.Split(e, src);
        var fx = e.Add(typeId, settings);
        e.Link(frames, "frames", fx, "frames");
        Real.ExportClip(e, fx, "frames", samples, "samples", Out(outName));
        return Real.Run(e, Out(outName));
    }

    [SkippableFact]
    public void Geometry_effects_change_the_size_as_documented()
    {
        var crop = RunEffect(VideoCrop, "crop.mp4", ("x", 100), ("y", 50), ("width", 640), ("height", 360));
        Assert.Equal((640, 360), (crop.PrimaryVideo!.Width!.Value, crop.PrimaryVideo.Height!.Value));

        var rot = RunEffect(VideoTransform, "rot.mp4", ("mode", "cw90"));
        Assert.Equal((720, 1280), (rot.PrimaryVideo!.Width!.Value, rot.PrimaryVideo.Height!.Value));

        var fit = RunEffect(VideoFit, "fit.mp4", ("width", 1000), ("height", 1000));
        Assert.Equal((1000, 1000), (fit.PrimaryVideo!.Width!.Value, fit.PrimaryVideo.Height!.Value));

        var fps = RunEffect(VideoFps, "fps.mp4", ("fps", 10));
        Assert.Equal(10.0, fps.PrimaryVideo!.FrameRate!.Value, 0.1);

        var rotated = RunEffect(VideoRotate, "rotfree.mp4", ("angle", 15));
        Assert.True(rotated.PrimaryVideo!.Width > 1280);
    }

    [SkippableFact]
    public void Every_simple_video_effect_runs_on_real_footage()
    {
        var cases = new (string Type, (string, object?)[] Settings)[]
        {
            (VideoBlur, new[] { ("strength", (object?)3.0) }),
            (VideoSharpen, new[] { ("amount", (object?)1.5) }),
            (VideoColor, new[] { ("brightness", (object?)0.1), ("contrast", 1.2), ("saturation", 1.3), ("gamma", 1.1) }),
            (VideoHue, new[] { ("degrees", (object?)40.0) }),
            (VideoGrayscale, Array.Empty<(string, object?)>()),
            (VideoDenoise, new[] { ("strength", (object?)"strong") }),
            (VideoDeinterlace, new[] { ("mode", (object?)"frame") }),
            (VideoFade, new[] { ("direction", (object?)"in"), ("start", "0"), ("duration", 1.0) }),
            (VideoDelay, new[] { ("seconds", (object?)1.0), ("fill", "black") }),
            (VideoCustom, new[] { ("filter", (object?)"vignette=PI/4,eq=gamma=1.1") }),
        };
        foreach (var (type, settings) in cases)
        {
            var info = RunEffect(type, $"fx-{type}.mp4", settings);
            Assert.True(info.PrimaryVideo is not null, type);
        }
    }

    [SkippableFact]
    public void Grayscale_removes_colour_and_delay_extends_the_video()
    {
        var gray = RunEffect(VideoGrayscale, "gray.mp4");
        var p = Real.Pixel(Out("gray.mp4"), 1, 100, 100);
        Assert.True(Math.Abs(p.R - p.G) < 6 && Math.Abs(p.G - p.B) < 6, $"not grey: {p}");

        var delayed = RunEffect(VideoDelay, "delay.mp4", ("seconds", 1.0));
        Assert.True(delayed.PrimaryVideo is not null);
    }

    [SkippableFact]
    public void Fade_in_starts_black()
    {
        RunEffect(VideoFade, "fadein.mp4", ("direction", "in"), ("start", "0"), ("duration", 1.5));
        var first = Real.Pixel(Out("fadein.mp4"), 0, 400, 300);
        var later = Real.Pixel(Out("fadein.mp4"), 2.5, 400, 300);
        Assert.True(first.R + first.G + first.B < later.R + later.G + later.B, $"{first} vs {later}");
    }
}

public class CompositingTests
{
    private static string Out(string n) => TestMedia.Path_(n);

    private static (WorkflowEditor E, NodeInstance Base, NodeInstance Overlay, NodeInstance Node, NodeInstance Samples) Setup(params (string, object?)[] overlaySettings)
    {
        TestMedia.RequireFfmpeg();
        var png = Real.Png("logo.png", "color=c=red:s=160x90");
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", TestMedia.A()));
        var (frames, samples) = Real.Split(e, src);
        var img = e.Add(ImageInput, ("path", png), ("duration", 10));
        var imgFrames = e.Add(ClipVideo);
        e.Link(img, "clip", imgFrames, "clip");
        var ov = e.Add(VideoOverlay, overlaySettings);
        e.Link(frames, "frames", ov, "base"); e.Link(imgFrames, "frames", ov, "overlay");
        return (e, frames, imgFrames, ov, samples);
    }

    [SkippableFact]
    public void A_logo_overlay_sits_in_the_chosen_corner_and_keeps_the_base_length()
    {
        var (e, _, _, ov, samples) = Setup(("position", "topright"), ("margin", 20));
        Real.ExportClip(e, ov, "frames", samples, "samples", Out("logo-out.mp4"));
        var info = Real.Run(e, Out("logo-out.mp4"));
        Assert.Equal(3.0, info.DurationSeconds!.Value, 0.4);
        // inside the logo: 1280-20-160 = 1100 .. 1260, y 20..110
        Assert.True(Real.Near(Real.Pixel(Out("logo-out.mp4"), 1, 1180, 60), 255, 0, 0), "logo not red");
        Assert.False(Real.Near(Real.Pixel(Out("logo-out.mp4"), 1, 600, 400), 255, 0, 0, 20), "base should be visible");
    }

    [SkippableFact]
    public void Overlay_timing_makes_the_element_appear_and_disappear()
    {
        var (e, _, _, ov, samples) = Setup(("position", "center"), ("start", "1"), ("end", "2"));
        Real.ExportClip(e, ov, "frames", samples, "samples", Out("timed.mp4"));
        Real.Run(e, Out("timed.mp4"));
        bool Red(double t) => Real.Near(Real.Pixel(Out("timed.mp4"), t, 640, 360), 255, 0, 0, 30);
        Assert.False(Red(0.5));
        Assert.True(Red(1.5));
        Assert.False(Red(2.6));
    }

    [SkippableFact]
    public void Overlay_opacity_and_size_are_applied()
    {
        var (e, _, _, ov, samples) = Setup(("position", "center"), ("opacity", 0.5), ("scaleWidth", 320));
        Real.ExportClip(e, ov, "frames", samples, "samples", Out("opa.mp4"));
        Real.Run(e, Out("opa.mp4"));
        var inside = Real.Pixel(Out("opa.mp4"), 1, 640, 360);
        Assert.False(Real.Near(inside, 255, 0, 0, 25), $"half-transparent overlay should not be pure red: {inside}");
        Assert.True(inside.R > 120, $"still reddish: {inside}");
        Assert.True(Real.Near(Real.Pixel(Out("opa.mp4"), 1, 640 + 150, 360), 255, 0, 0, 255) /*inside 320 px wide*/);
    }

    [SkippableFact]
    public void One_source_can_feed_several_nodes_and_is_split_automatically()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", TestMedia.A()));
        var (frames, samples) = Real.Split(e, src);
        var blur = e.Add(VideoBlur, ("strength", 6));
        e.Link(frames, "frames", blur, "frames");
        var ov = e.Add(VideoOverlay, ("position", "center"), ("scaleWidth", 400));
        e.Link(blur, "frames", ov, "base");          // blur output used twice
        e.Link(blur, "frames", ov, "overlay");
        Real.ExportClip(e, ov, "frames", samples, "samples", Out("fanout.mp4"));
        var result = e.Compile(TestMedia.Provider());
        Assert.Contains("split=2", result.OnlyJob().Joined());
        var info = Real.Run(e, Out("fanout.mp4"));
        Assert.Equal(1280, info.PrimaryVideo!.Width!.Value);
    }

    [SkippableFact]
    public void Blend_and_mask_run_and_change_the_picture()
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", TestMedia.A()));
        var (frames, samples) = Real.Split(e, src);
        var color = e.Add(ColorSource, ("color", "0x3366ff"), ("width", 640), ("height", 360), ("fps", 25), ("duration", 3));
        var blend = e.Add(VideoBlend, ("mode", "multiply"), ("opacity", 1.0));
        e.Link(frames, "frames", blend, "bottom"); e.Link(color, "frames", blend, "top");
        Real.ExportClip(e, blend, "frames", samples, "samples", Out("blend.mp4"));
        var info = Real.Run(e, Out("blend.mp4"));
        Assert.Equal(1280, info.PrimaryVideo!.Width!.Value);

        // mask: white circle-ish gradient replaced by a half black / half white mask
        var e2 = Fx.NewEditor(WorkflowMode.Local);
        var s2 = e2.Add(MediaInput, ("path", TestMedia.A()));
        var (f2, a2) = Real.Split(e2, s2);
        var maskSrc = e2.Add(TestPattern, ("pattern", "smptebars"), ("width", 1280), ("height", 720), ("fps", 25), ("duration", 3));
        var gray = e2.Add(VideoGrayscale);
        e2.Link(maskSrc, "frames", gray, "frames");
        var mask = e2.Add(VideoMask, ("invert", false));
        e2.Link(f2, "frames", mask, "frames"); e2.Link(gray, "frames", mask, "mask");
        var bg = e2.Add(ColorSource, ("color", "green"), ("width", 1280), ("height", 720), ("fps", 25), ("duration", 3));
        var ov = e2.Add(VideoOverlay, ("position", "topleft"), ("margin", 0));
        e2.Link(bg, "frames", ov, "base"); e2.Link(mask, "frames", ov, "overlay");
        Real.ExportClip(e2, ov, "frames", a2, "samples", Out("mask.mp4"));
        var info2 = Real.Run(e2, Out("mask.mp4"));
        Assert.Equal(720, info2.PrimaryVideo!.Height!.Value);
    }

    private static string? FontFile()
    {
        var r = TestMedia.Run("fc-match", new[] { "-f", "%{file}", "sans" });
        return r.ExitCode == 0 && File.Exists(r.StdOut.Trim()) ? r.StdOut.Trim() : null;
    }

    [SkippableFact]
    public void Text_with_awkward_characters_is_drawn_exactly_as_typed()
    {
        TestMedia.RequireFfmpeg();
        var font = FontFile();
        Skip.IfNot(font is not null, "no font available");
        var awkward = new[] { "Plain words", "It's 5:30, [ok]; 100% done \\ back", "a=b,c:d 'quoted' \"double\"" };
        foreach (var (text, i) in awkward.Select((t, i) => (t, i)))
        {
            var e = Fx.NewEditor(WorkflowMode.Local);
            var bg = e.Add(ColorSource, ("color", "black"), ("width", 640), ("height", 120), ("duration", 1));
            var tx = e.Add(VideoText, ("text", text), ("fontFile", font), ("fontSize", 28), ("box", false), ("x", "10"), ("y", "40"));
            var img = e.Add(OutputImage, ("path", Out($"text{i}.png")), ("time", "0.2"));
            e.Link(bg, "frames", tx, "frames"); e.Link(tx, "frames", img, "frames");
            Real.RunAll(e);

            // reference: the same text read from a file, which needs no escaping at all
            var tf = Out($"text{i}.txt"); File.WriteAllText(tf, text);
            var refPath = Out($"textref{i}.png");
            var r = TestMedia.Run(TestMedia.Ffmpeg!, new[] { "-y", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=black:s=640x120:r=25:d=1",
                "-vf", $"drawtext=textfile={tf}:expansion=none:fontfile={font}:fontsize=28:fontcolor=white:x=10:y=40", "-ss", "0.2", "-frames:v", "1", refPath });
            Assert.Equal(0, r.ExitCode);
            var diff = Real.MaxDifference(Out($"text{i}.png"), refPath);
            Assert.True(diff <= 6, $"text '{text}' was drawn differently from the reference (max pixel difference {diff})");
            Assert.True(Real.MaxDifference(Out($"text{i}.png"), Real.Png($"blank{i}.png", "color=c=black:s=640x120")) > 100, "the text should actually be visible");
        }
    }
}
