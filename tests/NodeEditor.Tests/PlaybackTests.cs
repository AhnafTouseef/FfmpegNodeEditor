using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation.Playback;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

public class PreviewCompilerTests
{
    private static string Cache => Path.Combine(TestMedia.WorkDir, "preview-cache");

    private static PreviewPlan Plan(WorkflowEditor e, NodeInstance node, PreviewQuality q, double? start = null, double? duration = null, string? port = null) =>
        PreviewCompiler.Plan(e.Workflow, NodeCatalog.CreateStandard(), CompilerRegistry.CreateStandard(), new PreviewRequest
        {
            NodeId = node.Id, PortId = port, Quality = q, Start = start, Duration = duration, CacheDirectory = Cache, Media = TestMedia.Provider(),
        });

    private static (WorkflowEditor E, NodeInstance Src, NodeInstance Blur, NodeInstance Export) Graph()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", TestMedia.A()));
        var (frames, samples) = Real.Split(e, src);
        var blur = e.Add(VideoBlur, ("strength", 2));
        e.Link(frames, "frames", blur, "frames");
        var export = Real.ExportClip(e, blur, "frames", samples, "samples", TestMedia.Path_("never-written.mp4"));
        return (e, src, blur, export);
    }

    private static async Task<string> Render(PreviewPlan plan)
    {
        var r = await PreviewRenderer.RenderAsync(plan, TestMedia.Ffmpeg!);
        Assert.True(r.Success, r.Error);
        return r.Path!;
    }

    [SkippableFact]
    public void Quality_modes_scale_the_preview_and_previewing_a_node_matches_the_export_graph()
    {
        TestMedia.RequireFfmpeg();
        var (e, src, blur, export) = Graph();
        var sizes = new Dictionary<PreviewQuality, (int W, int H)>
        {
            [PreviewQuality.Full] = (1280, 720), [PreviewQuality.Half] = (640, 360), [PreviewQuality.Quarter] = (320, 180), [PreviewQuality.Proxy] = (640, 360),
        };
        foreach (var (q, size) in sizes)
        {
            var plan = Plan(e, blur, q);
            Assert.True(plan.CanPlay, plan.Problem);
            var file = Render(plan).GetAwaiter().GetResult();
            var info = TestMedia.Probe(file);
            Assert.Equal(size, (info.PrimaryVideo!.Width!.Value, info.PrimaryVideo.Height!.Value));
        }
    }

    [SkippableFact]
    public void Previewing_an_output_node_shows_what_flows_into_it_with_picture_and_sound_and_never_touches_its_path()
    {
        TestMedia.RequireFfmpeg();
        var (e, _, _, export) = Graph();
        var plan = Plan(e, export, PreviewQuality.Half);
        Assert.True(plan.CanPlay, plan.Problem);
        Assert.True(plan.HasVideo && plan.HasAudio);
        var file = Render(plan).GetAwaiter().GetResult();
        var info = TestMedia.Probe(file);
        Assert.NotNull(info.PrimaryAudio);
        Assert.Equal(3.0, info.DurationSeconds!.Value, 0.3);
        Assert.False(File.Exists(TestMedia.Path_("never-written.mp4")));
    }

    [SkippableFact]
    public void A_second_request_for_the_same_graph_is_served_from_the_cache_and_cached_mode_prefers_what_exists()
    {
        TestMedia.RequireFfmpeg();
        var (e, _, blur, export) = Graph();
        var first = Plan(e, export, PreviewQuality.Quarter);
        Assert.False(first.IsCached);
        Render(first).GetAwaiter().GetResult();
        var second = Plan(e, export, PreviewQuality.Quarter);
        Assert.True(second.IsCached);
        Assert.Equal(first.FinalPath, second.FinalPath);

        var cached = Plan(e, export, PreviewQuality.Cached);
        Assert.True(cached.IsCached);
        Assert.Equal(PreviewQuality.Quarter, cached.EffectiveQuality);

        // changing a setting changes the graph, so the old preview no longer applies
        e.SetSetting(blur.Id, "strength", 9.0);
        Assert.False(Plan(e, export, PreviewQuality.Quarter).IsCached);
        var none = Plan(e, export, PreviewQuality.Cached);
        Assert.False(none.IsCached);
        Assert.Equal(PreviewQuality.Half, none.EffectiveQuality);
    }

    [SkippableFact]
    public void A_range_limits_the_preview_and_problems_upstream_are_reported_in_words()
    {
        TestMedia.RequireFfmpeg();
        var (e, _, blur, export) = Graph();
        var plan = Plan(e, export, PreviewQuality.Quarter, start: 1, duration: 1);
        var info = TestMedia.Probe(Render(plan).GetAwaiter().GetResult());
        Assert.Equal(1.0, info.DurationSeconds!.Value, 0.3);

        var broken = Fx.NewEditor(WorkflowMode.Local);
        var node = broken.Add(VideoBlur);
        var bad = Plan(broken, node, PreviewQuality.Half);
        Assert.False(bad.CanPlay);
        Assert.NotNull(bad.Problem);
    }

    [SkippableFact]
    public void The_preview_of_a_comparison_branch_can_be_the_raw_input()
    {
        TestMedia.RequireFfmpeg();
        var (e, src, _, _) = Graph();
        var plan = Plan(e, src, PreviewQuality.Half);
        Assert.True(plan.CanPlay, plan.Problem);
        Assert.True(plan.HasVideo && plan.HasAudio);
    }
}

public class PlayerTests
{
    private static string Proxy(string name, double seconds = 3, string pattern = "testsrc2")
    {
        TestMedia.RequireFfmpeg();
        var e = Fx.NewEditor(WorkflowMode.Local);
        var p = e.Add(TestPattern, ("pattern", pattern), ("width", 320), ("height", 180), ("fps", 25), ("duration", seconds));
        var tone = e.Add(ToneSource, ("duration", seconds));
        Real.ExportClip(e, p, "frames", tone, "samples", TestMedia.Path_(name));
        Real.RunAll(e);
        return TestMedia.Path_(name);
    }

    private static MediaPlayerCore NewPlayer() => new(TestMedia.Ffmpeg!, TestMedia.Ffprobe!);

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
    public void Playing_delivers_frames_at_the_clock_rate_and_pausing_stops_them()
    {
        var file = Proxy("play.mp4");
        using var player = NewPlayer();
        var cap = new Capture(); cap.Attach(player);
        player.OpenAsync(new[] { file }).GetAwaiter().GetResult();
        Assert.Equal(3.0, player.Duration, 0.2);
        Assert.Equal(1, cap.Count(0));                      // the first picture is shown on opening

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
    }

    [SkippableFact]
    public void Seeking_and_stepping_show_the_exact_picture_for_that_time()
    {
        var file = Proxy("seek.mp4");
        using var player = NewPlayer();
        var cap = new Capture(); cap.Attach(player);
        player.OpenAsync(new[] { file }).GetAwaiter().GetResult();

        player.SeekAsync(2.0).GetAwaiter().GetResult();
        Assert.Equal(2.0, player.Position, 0.01);
        var picture2s = cap.LastBuffer!.ToArray();

        player.SeekAsync(0).GetAwaiter().GetResult();
        Assert.False(picture2s.SequenceEqual(cap.LastBuffer!), "the picture at 2 s should differ from the picture at 0 s (running timer)");

        player.StepAsync(1).GetAwaiter().GetResult();
        Assert.Equal(0.04, player.Position, 0.005);
        player.StepAsync(1).GetAwaiter().GetResult();
        Assert.Equal(0.08, player.Position, 0.005);
        player.StepAsync(-1).GetAwaiter().GetResult();
        Assert.Equal(0.04, player.Position, 0.005);
        player.StepAsync(-5).GetAwaiter().GetResult();
        Assert.Equal(0.0, player.Position, 0.005);

        // seeking back to 2 s gives exactly the same picture as before
        player.SeekAsync(2.0).GetAwaiter().GetResult();
        Assert.True(picture2s.SequenceEqual(cap.LastBuffer!));
    }

    [SkippableFact]
    public void Playback_stops_at_the_end_or_loops_when_asked()
    {
        var file = Proxy("end.mp4", 2);
        using var player = NewPlayer();
        var cap = new Capture(); cap.Attach(player);
        player.OpenAsync(new[] { file }).GetAwaiter().GetResult();
        player.SeekAsync(1.5).GetAwaiter().GetResult();
        player.PlayAsync().GetAwaiter().GetResult();
        SpinWait.SpinUntil(() => cap.Ended > 0, 3000);
        Assert.Equal(1, cap.Ended);
        Assert.False(player.IsPlaying);
        Assert.Equal(2.0, player.Position, 0.05);

        player.Loop = true;
        player.SeekAsync(1.6).GetAwaiter().GetResult();
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(1200);                                  // passes the end at ~0.4 s and wraps
        Assert.True(player.IsPlaying);
        Assert.Equal(1, cap.Ended);
        Assert.InRange(player.Position, 0.2, 1.4);
        player.Pause();
    }

    [SkippableFact]
    public void Two_files_play_in_lock_step_for_comparison()
    {
        var a = Proxy("cmpA.mp4", 2, "testsrc2");
        var b = Proxy("cmpB.mp4", 2, "smptebars");
        using var player = NewPlayer();
        var cap = new Capture(); cap.Attach(player);
        player.OpenAsync(new[] { a, b }).GetAwaiter().GetResult();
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
        var file = Proxy("sound.mp4", 4);
        Skip.IfNot(FfmpegTools.FindSibling(TestMedia.Ffmpeg!, "ffplay") is not null, "ffplay is not installed");
        Environment.SetEnvironmentVariable("SDL_AUDIODRIVER", "dummy");   // no sound card in a test machine; ffplay still runs its audio pipeline
        using var player = NewPlayer();
        player.OpenAsync(new[] { file }).GetAwaiter().GetResult();
        Assert.True(player.AudioAvailable);
        var before = System.Diagnostics.Process.GetProcessesByName("ffplay").Length;
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(700);
        Assert.True(System.Diagnostics.Process.GetProcessesByName("ffplay").Length > before, "ffplay should be running while playing");
        Assert.Null(player.AudioNote);
        player.Pause();
        Thread.Sleep(300);
        Assert.Equal(before, System.Diagnostics.Process.GetProcessesByName("ffplay").Length);

        // muted playback does not start ffplay at all
        player.Muted = true;
        player.PlayAsync().GetAwaiter().GetResult();
        Thread.Sleep(400);
        Assert.Equal(before, System.Diagnostics.Process.GetProcessesByName("ffplay").Length);
        player.Pause();
    }
}
