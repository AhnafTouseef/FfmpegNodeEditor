using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.ExtendedNodeIds;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>
/// The frame rate, length and sample rate travel with a stream through every node, so a Trim anywhere downstream can still draw its
/// timeline. These tests run each filter that changes them for real and check that what the editor predicted is what FFmpeg wrote.
/// </summary>
public class FormatPropagationTests
{
    private static (ClipFormat? Predicted, MediaInfo Actual) Run(string filter, bool video, params (string, object?)[] settings)
    {
        TestMedia.RequireFfmpeg();
        var source = TestMedia.A();                                           // 3 s, 25 fps, 48000 Hz stereo
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", source));
        var (frames, samples) = Real.Split(e, src);
        var spec = FilterLibrary.Find(filter)!;
        var fx = e.Add(spec.Family, new[] { ("filter", (object?)filter) }.Concat(settings).ToArray());
        var compose = e.Add(ClipCompose);
        if (video) { e.Link(frames, "frames", fx, "frames"); e.Link(fx, "frames", compose, "frames"); }
        else { e.Link(samples, "samples", fx, "samples"); e.Link(fx, "samples", compose, "samples"); }
        var file = TestMedia.Path_($"fmt-{filter}-{Guid.NewGuid():N}.mp4");
        var export = e.Add(ClipExport, ("path", file), ("preset", "ultrafast"));
        e.Link(compose, "clip", export, "clip");

        var media = new BackgroundMediaInfo(new FfprobeRunner(TestMedia.Ffprobe!));
        media.EnsureAsync(source).GetAwaiter().GetResult();
        var canvas = new CanvasViewModel(e, Fx.Catalog, new HelpService(Ui.Docs), media);
        var predicted = canvas.InputFormat(canvas.Nodes.Single(n => n.Id == export.Id));
        return (predicted, Real.Run(e, file));
    }

    private static void Video(string filter, double fps, double seconds, params (string, object?)[] settings)
    {
        var (p, actual) = Run(filter, true, settings);
        Assert.NotNull(p);
        Assert.True(p!.Fps is { } pf && Math.Abs(pf - fps) < 0.01, $"{filter}: predicted {p.Fps} fps, expected {fps}");
        Assert.True(p.Duration is { } pd && Math.Abs(pd - seconds) < 0.05, $"{filter}: predicted {p.Duration} s, expected {seconds}");
        var v = actual.PrimaryVideo!;
        Assert.True(Math.Abs((v.FrameRate ?? 0) - fps) < 0.5, $"{filter}: FFmpeg wrote {v.FrameRate} fps, predicted {fps}");
        var wrote = v.DurationSeconds ?? actual.DurationSeconds ?? 0;
        Assert.True(Math.Abs(wrote - seconds) < 0.25, $"{filter}: FFmpeg wrote {wrote} s, predicted {seconds}");
    }

    private static void Audio(string filter, int rate, double seconds, params (string, object?)[] settings)
    {
        var (p, actual) = Run(filter, false, settings);
        Assert.NotNull(p);
        Assert.True(p!.SampleRate == rate, $"{filter}: predicted {p.SampleRate} Hz, expected {rate}");
        Assert.True(p.Duration is { } pd && Math.Abs(pd - seconds) < 0.05, $"{filter}: predicted {p.Duration} s, expected {seconds}");
        var a = actual.PrimaryAudio!;
        Assert.Equal(rate, a.SampleRate);
        var wrote = a.DurationSeconds ?? actual.DurationSeconds ?? 0;
        Assert.True(Math.Abs(wrote - seconds) < 0.1, $"{filter}: FFmpeg wrote {wrote} s, predicted {seconds}");
    }

    [SkippableFact] public void Frame_step_divides_the_frame_rate_and_keeps_the_length() => Video("framestep", 12.5, 3, ("framestep.step", 2));
    [SkippableFact] public void Telecine_raises_the_frame_rate_by_the_pattern() => Video("telecine", 31.25, 3);
    [SkippableFact] public void Pad_time_adds_seconds_or_frames_to_the_length() { Video("tpad", 25, 6, ("tpad.start_duration", 1.0), ("tpad.stop_duration", 2.0)); Video("tpad", 25, 6, ("tpad.start", 25), ("tpad.stop", 50)); }
    [SkippableFact] public void Loop_adds_the_repeats_to_the_length() => Video("loop", 25, 5, ("loop.loop", 2), ("loop.size", 25));
    [SkippableFact] public void Frame_interpolation_sets_the_new_frame_rate() => Video("minterpolate", 50, 3, ("minterpolate.fps", 50));
    [SkippableFact] public void Dropping_duplicate_frames_keeps_the_nominal_rate() { var (p, _) = Run("mpdecimate", true); Assert.Equal(25, p!.Fps); Assert.True(p.Duration.HasValue); }
    [SkippableFact] public void Tempo_scales_the_audio_length() => Audio("atempo", 48000, 1.5, ("atempo.tempo", 2.0));
    [SkippableFact] public void Echo_adds_its_tail() => Audio("aecho", 48000, 4, ("aecho.delays", "1000"), ("aecho.decays", "0.5"));
    [SkippableFact] public void Pad_audio_adds_silence_or_reaches_a_whole_length() { Audio("apad", 48000, 5, ("apad.pad_dur", 2.0)); Audio("apad", 48000, 6, ("apad.pad_dur", 0.0), ("apad.whole_dur", 6.0)); }
    [SkippableFact] public void Loop_audio_adds_the_repeats_to_the_length() => Audio("aloop", 48000, 4, ("aloop.loop", 1), ("aloop.size", 48000));
    [SkippableFact] public void Set_sample_rate_changes_rate_and_length_together() => Audio("asetrate", 24000, 6, ("asetrate.sample_rate", 24000));

    [SkippableFact]
    public void A_frame_number_trim_keeps_its_length_and_rate()
    {
        TestMedia.RequireFfmpeg();
        var source = TestMedia.A();                                           // 75 frames at 25 fps
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", source));
        var trim = e.Add(ClipTrim, ("unit", "frames"), ("startFrame", 25), ("endFrame", 50));
        e.Link(src, "clip", trim, "clip");
        var export = e.Add(ClipExport, ("path", TestMedia.Path_("fmt-frames.mp4")), ("preset", "ultrafast"));
        e.Link(trim, "clip", export, "clip");
        var media = new BackgroundMediaInfo(new FfprobeRunner(TestMedia.Ffprobe!));
        media.EnsureAsync(source).GetAwaiter().GetResult();
        var canvas = new CanvasViewModel(e, Fx.Catalog, new HelpService(Ui.Docs), media);
        var f = canvas.InputFormat(canvas.Nodes.Single(n => n.Id == export.Id))!;
        Assert.Equal(1.0, f.Duration!.Value, 3);                              // frames 25 up to 50 at 25 fps
        Assert.Equal(25, f.Fps);
        var open = e.Add(ClipTrim, ("unit", "frames"), ("startFrame", 25));
        e.Link(src, "clip", open, "clip");
        var export2 = e.Add(ClipExport, ("path", TestMedia.Path_("fmt-frames2.mp4")));
        e.Link(open, "clip", export2, "clip");
        var canvas2 = new CanvasViewModel(e, Fx.Catalog, new HelpService(Ui.Docs), media);
        Assert.Equal(2.0, canvas2.InputFormat(canvas2.Nodes.Single(n => n.Id == export2.Id))!.Duration!.Value, 3);    // from frame 25 to the end of 75
    }

    private static (CanvasViewModel Canvas, NodeViewModel Trim) TrimOfVideo()
    {
        TestMedia.RequireFfmpeg();
        var media = new BackgroundMediaInfo(new FfprobeRunner(TestMedia.Ffprobe!));
        media.EnsureAsync(TestMedia.A()).GetAwaiter().GetResult();
        var c = Ui.NewCanvas(WorkflowMode.Local, media);
        var input = c.Add("media.input", 0, 0, ("path", TestMedia.A()));
        var trim = c.Add("clip.trim", 400, 0);
        Assert.True(c.Wire(input.Out("clip"), trim.In("clip")).Success);
        return (c, trim);
    }

    [SkippableFact]
    public void The_trim_editor_puts_markers_on_whole_frames_and_nudges_by_frames()
    {
        var (c, trim) = TrimOfVideo();
        using var m = new TrimEditorModel(c, trim);
        Assert.Equal(25, m.Fps);
        Assert.Equal(3.0, m.Length, 2);
        Assert.Equal(1.2, m.SetMarker(0, 1.213), 6);                              // 1.213 s is between frames 30 (1.20) and 31 (1.24)
        Assert.Equal(2.04, m.SetMarker(1, 2.049), 6);
        Assert.Equal(1.24, m.Nudge(0, 1), 6);
        Assert.Equal(1.2, m.Nudge(0, -1), 6);
        Assert.Equal(2.44, m.Nudge(1, 10), 6);
        Assert.Equal(1.2, m.SetMarker(1, 0.0), 1.2 + m.MinimumKept + 1e-9);        // the end never reaches the start
        Assert.True(m.End > m.Start);
        Assert.Equal(3.0, m.SetMarker(1, 99), 6);                                 // nor leaves the clip
        Assert.True(m.TypeMarker(0, "00:00:01.500"));
        Assert.Equal(1.5, m.Start, 6);
        Assert.False(m.TypeMarker(0, "not a time"));
        Assert.Equal("00:00:01:12", TimeSpec.Format(1.48, TimecodeStyle.Frames, 25));
    }

    [SkippableFact]
    public void Cancel_restores_the_node_and_OK_keeps_one_undo_step()
    {
        var (c, trim) = TrimOfVideo();
        var undo = c.Editor.UndoCount;
        var m = new TrimEditorModel(c, trim);
        m.SetMarker(0, 1); m.SetMarker(1, 2); m.Nudge(1, 3);
        Assert.True(m.Changed);
        m.Cancel();
        Assert.Equal(undo, c.Editor.UndoCount);
        Assert.Equal(0.0, c.RampOf(trim)!.Start);
        Assert.Equal(1.0, c.RampOf(trim)!.End);

        var k = new TrimEditorModel(c, trim);
        k.SetMarker(0, 1); k.SetMarker(1, 2); k.Nudge(1, 3);
        k.Commit();
        Assert.Equal(undo + 1, c.Editor.UndoCount);
        Assert.Equal(1.0, new TrimEditorModel(c, trim).Start, 6);
    }
}
