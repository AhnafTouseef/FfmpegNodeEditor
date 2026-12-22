using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using NodeEditor.Presentation.Playback;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

public class PreviewCompilerTests
{
    private static PreviewPlan Plan(WorkflowEditor e, NodeInstance node, PreviewQuality q, double? start = null, double? duration = null, string? port = null) =>
        PreviewCompiler.Plan(e.Workflow, NodeCatalog.CreateStandard(), CompilerRegistry.CreateStandard(), new PreviewRequest
        {
            NodeId = node.Id, PortId = port, Quality = q, Start = start, Duration = duration, Media = TestMedia.Provider(),
        });

    private static (WorkflowEditor E, NodeInstance Src, NodeInstance Blur, NodeInstance Export, NodeInstance Viewer) Graph()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", TestMedia.A()));
        var (frames, samples) = Real.Split(e, src);
        var blur = e.Add(VideoBlur, ("strength", 2));
        e.Link(frames, "frames", blur, "frames");
        var export = Real.ExportClip(e, blur, "frames", samples, "samples", TestMedia.Path_("never-written.mp4"));
        var viewer = e.Add(ViewerNode.Id);
        e.Link(blur, "frames", viewer, "input");
        e.Link(samples, "samples", viewer, "input");
        return (e, src, blur, export, viewer);
    }

    /// <summary>Runs the plan's FFmpeg command the way the player does and returns how many picture bytes came out, and what FFmpeg said.</summary>
    internal static (long Bytes, string Messages) RunLive(PreviewPlan plan, double position = 0, string? audioUrl = null)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(TestMedia.Ffmpeg!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in plan.Live!.Arguments(position, audioUrl)) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        long total = 0; var buf = new byte[1 << 16]; int n;
        while ((n = p.StandardOutput.BaseStream.Read(buf, 0, buf.Length)) > 0) total += n;
        p.WaitForExit();
        return (total, err.GetAwaiter().GetResult());
    }

    private static (int W, int H) SizeOf(string messages)
    {
        var inOutput = false;
        foreach (var line in messages.Split('\n'))
        {
            if (line.StartsWith("Output #")) inOutput = true;
            if (inOutput && line.Contains("Video: rawvideo"))
            {
                var m = System.Text.RegularExpressions.Regex.Match(line, @", (\d+)x(\d+)");
                if (m.Success) return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
            }
        }
        throw new Exception("no output size in: " + messages);
    }

    [SkippableFact]
    public void Quality_modes_scale_the_picture_and_a_viewer_matches_the_export_graph()
    {
        TestMedia.RequireFfmpeg();
        var (e, _, blur, _, viewer) = Graph();
        var sizes = new Dictionary<PreviewQuality, (int W, int H)>
        {
            [PreviewQuality.Full] = (1280, 720), [PreviewQuality.Half] = (640, 360), [PreviewQuality.Quarter] = (320, 180), [PreviewQuality.Proxy] = (640, 360),
        };
        foreach (var (q, size) in sizes)
        {
            var plan = Plan(e, viewer, q);
            Assert.True(plan.CanPlay, plan.Problem);
            var (bytes, messages) = RunLive(plan);
            Assert.Equal(size, SizeOf(messages));
            Assert.True(bytes > 0 && bytes % (size.W * size.H * 4L) == 0, $"{bytes} bytes is not a whole number of {size.W}x{size.H} pictures");
        }
    }

    [SkippableFact]
    public void A_viewer_plan_has_picture_and_sound_writes_no_file_and_sends_sound_to_the_given_address()
    {
        TestMedia.RequireFfmpeg();
        var (e, _, _, _, viewer) = Graph();
        var plan = Plan(e, viewer, PreviewQuality.Half);
        Assert.True(plan.CanPlay, plan.Problem);
        Assert.True(plan.HasVideo && plan.HasAudio);

        var withSound = plan.Live!.Arguments(0, "tcp://127.0.0.1:4242");
        Assert.Contains("pipe:1", withSound);
        Assert.Contains("tcp://127.0.0.1:4242", withSound);
        Assert.Contains("s16le", withSound);
        Assert.DoesNotContain(withSound, a => a.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) && !a.Contains("in") && a.Contains("never"));
        Assert.False(File.Exists(TestMedia.Path_("never-written.mp4")));

        var noSound = plan.Live.Arguments(0, null);
        Assert.DoesNotContain("s16le", noSound);                                  // no sound output asked for, so no audio is decoded at all
        Assert.DoesNotContain(noSound, a => a.Contains("asetpts") || a.Contains("[a"));
    }

    [SkippableFact]
    public void Starting_later_skips_ahead_and_a_range_limits_how_much_plays()
    {
        TestMedia.RequireFfmpeg();
        var (e, _, _, _, viewer) = Graph();
        var plan = Plan(e, viewer, PreviewQuality.Quarter);
        var all = RunLive(plan).Bytes;
        var fromOne = RunLive(plan, position: 1).Bytes;
        Assert.True(fromOne < all * 0.75 && fromOne > all * 0.4, $"from 1 s: {fromOne} of {all}");

        var ranged = Plan(e, viewer, PreviewQuality.Quarter, start: 1, duration: 1);
        var frame = 320 * 180 * 4L;
        var frames = RunLive(ranged).Bytes / frame;
        Assert.InRange(frames, 20, 30);                                           // one second at 25 fps
    }

    [SkippableFact]
    public void Previewing_any_node_still_works_and_problems_are_reported_in_words()
    {
        TestMedia.RequireFfmpeg();
        var (e, src, blur, export, _) = Graph();
        Assert.True(Plan(e, export, PreviewQuality.Half).CanPlay);
        Assert.True(Plan(e, blur, PreviewQuality.Half).CanPlay);
        Assert.True(Plan(e, src, PreviewQuality.Half) is { CanPlay: true, HasVideo: true, HasAudio: true });

        var broken = Fx.NewEditor(WorkflowMode.Local);
        var node = broken.Add(VideoBlur);
        var bad = Plan(broken, node, PreviewQuality.Half);
        Assert.False(bad.CanPlay);
        Assert.NotNull(bad.Problem);
        var lonely = Fx.NewEditor(WorkflowMode.Local);
        var empty = Plan(lonely, lonely.Add(ViewerNode.Id), PreviewQuality.Half);
        Assert.False(empty.CanPlay);
        Assert.Contains("Viewer", empty.Problem!);
    }

    [SkippableFact]
    public void The_same_graph_has_the_same_signature_and_a_changed_setting_changes_it()
    {
        TestMedia.RequireFfmpeg();
        var (e, _, blur, _, viewer) = Graph();
        var first = Plan(e, viewer, PreviewQuality.Half).Signature;
        Assert.Equal(first, Plan(e, viewer, PreviewQuality.Half).Signature);
        e.SetSetting(blur.Id, "strength", 9.0);
        Assert.NotEqual(first, Plan(e, viewer, PreviewQuality.Half).Signature);
    }
}

public class PlayerTests
{
    private static NodeCatalog Catalog => NodeCatalog.CreateStandard();

    /// <summary>A Viewer looking at a test chart (and, when asked, a tone) that lasts <paramref name="seconds"/>.</summary>
    private static (WorkflowEditor E, NodeInstance Viewer) ViewerOn(double seconds, string pattern = "testsrc2", bool sound = true)
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var p = e.Add(TestPattern, ("pattern", pattern), ("width", 320), ("height", 180), ("fps", 25), ("duration", seconds));
        var viewer = e.Add(ViewerNode.Id);
        e.Link(p, "frames", viewer, "input");
        if (sound) e.Link(e.Add(ToneSource, ("duration", seconds)), "samples", viewer, "input");
        return (e, viewer);
    }

    private static PreviewPlan PlanOf(WorkflowEditor e, NodeInstance viewer, PreviewQuality q = PreviewQuality.Full)
    {
        var plan = PreviewCompiler.Plan(e.Workflow, Catalog, CompilerRegistry.CreateStandard(), new PreviewRequest { NodeId = viewer.Id, Quality = q, Media = TestMedia.Provider() });
        Assert.True(plan.CanPlay, plan.Problem);
        return plan;
    }

    private static MediaPlayerCore NewPlayer() => new(TestMedia.Ffmpeg!);

    private static int Running(string name) => System.Diagnostics.Process.GetProcessesByName(name).Length;

    private sealed class Capture
    {
        public readonly List<(int Slot, double Time, byte First)> Frames = new();
        public readonly object Lock = new();
        public int Ended;
        public byte[]? LastBuffer;
        public int Count(int slot) { lock (Lock) return Frames.Count(f => f.Slot == slot); }
        public void Attach(MediaPlayerCore p)
        {
            p.FrameReady += (slot, f) => { lock (Lock) { Frames.Add((slot, f.Time, f.Bgra[0])); LastBuffer = (byte[])f.Bgra.Clone(); } };
            p.Ended += () => Interlocked.Increment(ref Ended);
        }
    }

    [SkippableFact]
    public void The_first_picture_shows_at_once_even_for_a_very_long_source_because_nothing_is_rendered_first()
    {
        var (e, viewer) = ViewerOn(3600);                                         // an hour of video and sound
        using var player = NewPlayer();
        var cap = new Capture(); cap.Attach(player);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(player.OpenAsync(new[] { PlanOf(e, viewer) }).GetAwaiter().GetResult(), player.Error);
        Assert.True(sw.Elapsed.TotalSeconds < 10, $"the first picture took {sw.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(1, cap.Count(0));
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(1000);
        Assert.InRange(player.Position, 0.6, 1.6);                                // it is playing in real time, not racing ahead or waiting
        Assert.True(player.IsPlaying);
        player.Pause();
    }

    [SkippableFact]
    public void Playing_delivers_frames_at_the_clock_rate_and_pausing_stops_them()
    {
        var (e, viewer) = ViewerOn(3);
        using var player = NewPlayer();
        var cap = new Capture(); cap.Attach(player);
        Assert.True(player.OpenAsync(new[] { PlanOf(e, viewer) }).GetAwaiter().GetResult(), player.Error);
        Assert.Equal(1, cap.Count(0));                                            // the first picture is shown on opening

        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(1200);
        player.Pause();
        var frames = cap.Count(0) - 1;
        Assert.InRange(frames, 15, 35);
        Assert.InRange(player.Position, 0.8, 1.6);
        Assert.False(player.IsPlaying);

        var frozen = cap.Count(0);
        Thread.Sleep(300);
        Assert.Equal(frozen, cap.Count(0));

        // playing again carries on from where it stopped, without starting over
        var at = player.Position;
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(500);
        player.Pause();
        Assert.True(player.Position > at + 0.25, $"{at:0.00} -> {player.Position:0.00}");
        lock (cap.Lock) Assert.True(cap.Frames.Last().Time > at, "pictures after pausing continue from the pause point");
    }

    [SkippableFact]
    public void Seeking_and_stepping_show_the_exact_picture_for_that_time()
    {
        var (e, viewer) = ViewerOn(3, sound: false);
        using var player = NewPlayer();
        var cap = new Capture(); cap.Attach(player);
        player.OpenAsync(new[] { PlanOf(e, viewer) }).GetAwaiter().GetResult();
        var picture0 = cap.LastBuffer!.ToArray();

        player.SeekAsync(2.0).GetAwaiter().GetResult();
        Assert.Equal(2.0, player.Position, 0.01);
        var picture2s = cap.LastBuffer!.ToArray();
        Assert.False(picture2s.SequenceEqual(picture0), "the picture at 2 s should differ from the picture at 0 s (running timer)");

        player.SeekAsync(0).GetAwaiter().GetResult();
        Assert.True(picture0.SequenceEqual(cap.LastBuffer!));

        var before = cap.Count(0);
        player.StepAsync(1).GetAwaiter().GetResult();
        SpinWait.SpinUntil(() => cap.Count(0) > before, 3000);
        Assert.Equal(0.04, player.Position, 0.005);
        before = cap.Count(0);
        player.StepAsync(1).GetAwaiter().GetResult();
        SpinWait.SpinUntil(() => cap.Count(0) > before, 3000);
        Assert.Equal(0.08, player.Position, 0.005);
        player.StepAsync(-1).GetAwaiter().GetResult();                            // backwards starts again at the earlier picture
        Assert.Equal(0.04, player.Position, 0.01);
        player.StepAsync(-5).GetAwaiter().GetResult();
        Assert.Equal(0.0, player.Position, 0.005);

        player.SeekAsync(2.0).GetAwaiter().GetResult();                           // the same time gives exactly the same picture as before
        Assert.True(picture2s.SequenceEqual(cap.LastBuffer!));
    }

    [SkippableFact]
    public void Playback_stops_at_the_end_or_loops_when_asked()
    {
        var (e, viewer) = ViewerOn(2);
        using var player = NewPlayer();
        var cap = new Capture(); cap.Attach(player);
        player.OpenAsync(new[] { PlanOf(e, viewer) }).GetAwaiter().GetResult();
        player.SeekAsync(1.5).GetAwaiter().GetResult();
        player.PlayAsync().GetAwaiter().GetResult();
        SpinWait.SpinUntil(() => cap.Ended > 0, 5000);
        Assert.Equal(1, cap.Ended);
        Assert.False(player.IsPlaying);
        Assert.Equal(2.0, player.Position, 0.15);
        Assert.False(player.HasRunningProcesses, "nothing keeps running after the end");

        player.Loop = true;
        player.SeekAsync(1.6).GetAwaiter().GetResult();
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(1800);                                                       // passes the end at ~0.4 s and wraps
        Assert.True(player.IsPlaying);
        Assert.Equal(1, cap.Ended);
        Assert.InRange(player.Position, 0.2, 1.7);
        player.Pause();
    }

    [SkippableFact]
    public void Two_viewers_play_in_lock_step_for_comparison()
    {
        var (e1, v1) = ViewerOn(2, "testsrc2", sound: false);
        var (e2, v2) = ViewerOn(2, "smptebars", sound: false);
        using var player = NewPlayer();
        var cap = new Capture(); cap.Attach(player);
        player.OpenAsync(new[] { PlanOf(e1, v1), PlanOf(e2, v2) }).GetAwaiter().GetResult();
        Assert.Equal(1, cap.Count(0)); Assert.Equal(1, cap.Count(1));
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(900);
        player.Pause();
        Assert.True(cap.Count(0) > 10 && cap.Count(1) > 10, $"{cap.Count(0)} / {cap.Count(1)}");
        double LastTime(int slot) { lock (cap.Lock) return cap.Frames.Last(f => f.Slot == slot).Time; }
        Assert.InRange(Math.Abs(LastTime(0) - LastTime(1)), 0, 0.12);
    }

    [SkippableFact]
    public void Sound_is_played_by_ffplay_while_playing_and_stops_when_paused()
    {
        var (e, viewer) = ViewerOn(6);
        Skip.IfNot(FfmpegTools.FindSibling(TestMedia.Ffmpeg!, "ffplay") is not null, "ffplay is not installed");
        Environment.SetEnvironmentVariable("SDL_AUDIODRIVER", "dummy");   // no sound card in a test machine; ffplay still runs its audio pipeline
        using var player = NewPlayer();
        player.OpenAsync(new[] { PlanOf(e, viewer) }).GetAwaiter().GetResult();
        Assert.True(player.AudioAvailable);
        var before = Running("ffplay");
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(900);
        Assert.True(Running("ffplay") > before, "ffplay should be running while playing");
        Assert.Null(player.AudioNote);
        player.Pause();
        Thread.Sleep(400);
        Assert.Equal(before, Running("ffplay"));                                  // silent the moment it is paused

        // playing again starts the sound again; muted playback does not start ffplay at all
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(600);
        Assert.True(Running("ffplay") > before);
        player.Pause();
        Thread.Sleep(300);
        player.Muted = true;
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(500);
        Assert.Equal(before, Running("ffplay"));
        player.Pause();
    }

    [SkippableFact]
    public void Closing_the_player_ends_every_program_it_started_even_mid_playback()
    {
        var (e, viewer) = ViewerOn(600);
        Skip.IfNot(FfmpegTools.FindSibling(TestMedia.Ffmpeg!, "ffplay") is not null, "ffplay is not installed");
        Environment.SetEnvironmentVariable("SDL_AUDIODRIVER", "dummy");
        var ffmpegBefore = Running("ffmpeg"); var ffplayBefore = Running("ffplay");
        var player = NewPlayer();
        player.OpenAsync(new[] { PlanOf(e, viewer) }).GetAwaiter().GetResult();
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(800);
        Assert.True(Running("ffmpeg") > ffmpegBefore && Running("ffplay") > ffplayBefore, "both are running while playing");
        Assert.True(player.HasRunningProcesses);

        player.Dispose();
        Assert.True(SpinWait.SpinUntil(() => Running("ffmpeg") == ffmpegBefore && Running("ffplay") == ffplayBefore, 5000), "ffmpeg and ffplay are gone after closing");
        Assert.True(SpinWait.SpinUntil(() => NodeEditor.Media.Probing.ChildProcesses.Count == 0, 3000));
    }

    [SkippableFact]
    public void Restarting_with_a_changed_graph_keeps_the_place_and_the_playing_state()
    {
        var (e, viewer) = ViewerOn(10, sound: false);
        using var player = NewPlayer();
        var cap = new Capture(); cap.Attach(player);
        player.OpenAsync(new[] { PlanOf(e, viewer) }).GetAwaiter().GetResult();
        player.SeekAsync(3).GetAwaiter().GetResult();
        Assert.True(player.RestartAsync(new[] { PlanOf(e, viewer, PreviewQuality.Quarter) }).GetAwaiter().GetResult(), player.Error);
        Assert.Equal(3.0, player.Position, 0.05);
        Assert.False(player.IsPlaying);
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(500);
        Assert.True(player.RestartAsync().GetAwaiter().GetResult());
        Assert.True(player.IsPlaying);
        Assert.True(player.Position > 3.2, $"{player.Position:0.00}");
        player.Pause();
    }

    [SkippableFact]
    public void A_graph_ffmpeg_cannot_run_reports_why_instead_of_hanging()
    {
        TestMedia.RequireFfmpeg();
        var (e, viewer) = ViewerOn(2, sound: false);
        var plan = PlanOf(e, viewer);
        var broken = new PreviewPlan
        {
            Live = new LiveGraph { InputArguments = new[] { "-i", "/definitely/not/here.mp4" }, Filters = Array.Empty<string>(), Video = new MediaRef("0:v:0", false) },
            HasVideo = true, Duration = 2,
        };
        using var player = NewPlayer();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(player.OpenAsync(new[] { broken }).GetAwaiter().GetResult());
        Assert.True(sw.Elapsed.TotalSeconds < 15);
        Assert.NotNull(player.Error);
        Assert.False(player.HasRunningProcesses);
        _ = plan;
    }
}

public class MultiInputSocketTests
{
    [Fact]
    public void Only_sockets_that_take_several_noodles_are_pills_and_the_noodles_fan_out_along_them()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var viewer = c.Add(ViewerNode.Id, 800, 0);
        var input = viewer.In("input");
        Assert.True(input.AllowsMultiple);
        Assert.False(c.Add(ClipTrim, 400, 200).In("clip").AllowsMultiple);                       // an ordinary socket stays a circle

        var src = c.Add(MediaInput, 0, 0);
        Assert.True(c.Wire(src.Out("video"), input).Success);
        var single = c.Connections.Single().Y2;
        Assert.Equal(input.Y, single, 0.001);                                                    // one noodle ends in the middle of the pill

        Assert.True(c.Wire(src.Out("clip"), input).Success);
        Assert.True(c.Wire(src.Out("audio"), input).Success);
        var ends = c.Connections.Select(l => l.Y2).ToList();
        Assert.Equal(3, ends.Distinct().Count());                                                // each noodle has its own place on the pill
        Assert.All(ends, y => Assert.InRange(y, input.Y - NodeLayout.PillHeight / 2, input.Y + NodeLayout.PillHeight / 2));
        Assert.Equal(input.Y, ends.Average(), 0.001);                                            // spread evenly around the middle
        Assert.True(ends.SequenceEqual(ends.OrderBy(y => y)), "noodles keep their order along the pill");
    }

    [Fact]
    public void A_pill_can_be_grabbed_along_its_whole_height_but_not_far_above_or_below()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var viewer = c.Add(ViewerNode.Id, 800, 0);
        var input = viewer.In("input");
        Assert.Same(input, c.PortAt(input.X, input.Y + NodeLayout.PillHeight / 2 - 1));
        Assert.Same(input, c.PortAt(input.X, input.Y - NodeLayout.PillHeight / 2 + 1));
        Assert.Null(c.PortAt(input.X, input.Y + NodeLayout.PillHeight / 2 + NodeLayout.PortHitRadius + 4));
    }
}
