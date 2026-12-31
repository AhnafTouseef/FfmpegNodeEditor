using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Ffmpeg;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

public class WaveformTests
{
    private static byte[] Pcm(params (int Samples, short Level)[] parts)
    {
        var bytes = new List<byte>();
        foreach (var (n, level) in parts)
            for (var i = 0; i < n; i++) { var v = (short)(i % 2 == 0 ? level : -level); bytes.Add((byte)(v & 0xFF)); bytes.Add((byte)((v >> 8) & 0xFF)); }
        return bytes.ToArray();
    }

    /// <summary>A stream that hands out its bytes in tiny odd-sized pieces, so a sample is often split between two reads.</summary>
    private sealed class Trickle(byte[] data, int piece) : Stream
    {
        private int _at;
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(Math.Min(piece, count), data.Length - _at);
            Array.Copy(data, _at, buffer, offset, n); _at += n; return n;
        }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => data.Length; public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    [Fact]
    public void Peaks_follow_the_loudness_over_time_and_give_the_length()
    {
        var data = Pcm((Waveform.SampleRate, 16384), (Waveform.SampleRate, 0), (Waveform.SampleRate / 2, 32767));
        var w = Waveform.FromPcm(new MemoryStream(data));
        Assert.Equal((int)(2.5 * Waveform.PeaksPerSecond), w.Peaks.Length);
        Assert.Equal(2.5, w.Seconds, 3);
        Assert.InRange(w.Peaks[10], 0.49f, 0.51f);
        Assert.Equal(0f, w.Peaks[(int)(1.5 * Waveform.PeaksPerSecond)]);
        Assert.InRange(w.Peaks[(int)(2.25 * Waveform.PeaksPerSecond)], 0.99f, 1f);
        Assert.InRange(w.Loudest, 0.99f, 1f);
    }

    [Fact]
    public void Reading_in_odd_pieces_gives_the_same_peaks()
    {
        var data = Pcm((Waveform.SampleRate, 9000), (Waveform.SampleRate / 4, 20000));
        var whole = Waveform.FromPcm(new MemoryStream(data));
        var odd = Waveform.FromPcm(new Trickle(data, 7));
        Assert.Equal(whole.Peaks, odd.Peaks);
    }

    [Fact]
    public void Range_shows_any_part_of_the_sound_zoomed_in_or_out()
    {
        var w = new Waveform(new float[] { 0.1f, 0.9f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f });
        double S(int peaks) => peaks / (double)Waveform.PeaksPerSecond;
        Assert.Equal(new[] { 0.9f, 0.3f }, w.Range(2, 0, S(4)));                    // peaks 0-1 and 2-3 under two columns
        Assert.Equal(new[] { 0.4f, 0.5f, 0.6f, 0.7f }, w.Range(4, S(4), S(8)));     // a window that starts later
        Assert.Equal(new[] { 0f, 0f, 0.1f, 0.9f }, w.Range(4, -S(2), S(2)));        // before the start: silence
        Assert.Equal(new[] { 0.7f, 0f }, w.Range(2, S(7), S(9)));                   // past the end: silence
        Assert.All(w.Range(5, S(20), S(30)), v => Assert.Equal(0f, v));
    }

    [Fact]
    public void Columns_keep_the_highest_peak_under_each_column()
    {
        var w = new Waveform(new float[] { 0.1f, 0.9f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f });
        var cols = w.Columns(4, 8.0 / Waveform.PeaksPerSecond);
        Assert.Equal(new[] { 0.9f, 0.3f, 0.5f, 0.7f }, cols);
        var wide = w.Columns(16, 8.0 / Waveform.PeaksPerSecond);                   // more columns than peaks: each peak is repeated, none is lost
        Assert.Equal(16, wide.Length); Assert.Contains(0.9f, wide);
        Assert.All(new Waveform(Array.Empty<float>()).Columns(5, 3), v => Assert.Equal(0f, v));
    }

    [SkippableFact]
    public async Task A_real_sound_is_read_with_its_true_length()
    {
        TestMedia.RequireFfmpeg();
        var (c, trim, live, _) = Setup(WorkflowMode.Local, "audio");
        Assert.True(trim.RampWave);
        await live.RefreshAsync();
        Assert.Equal(WavePhase.Ready, trim.Wave!.Phase);
        Assert.InRange(trim.Wave.Wave!.Seconds, 2.8, 3.2);
        Assert.True(trim.Wave.Wave.Loudest > 0.05f, $"the sine is not silent ({trim.Wave.Wave.Loudest})");
    }

    [SkippableFact]
    public async Task Trimming_a_clip_draws_its_sound_too_and_the_same_sound_is_not_read_again()
    {
        TestMedia.RequireFfmpeg();
        var (_, trim, live, _) = Setup(WorkflowMode.Local, "clip");
        await live.RefreshAsync();
        Assert.Equal(WavePhase.Ready, trim.Wave!.Phase);
        var first = trim.Wave;
        var changes = 0; live.Changed += () => changes++;
        await live.RefreshAsync();
        Assert.Equal(0, changes);
        Assert.Same(first, trim.Wave);
    }

    [SkippableFact]
    public async Task Frames_have_no_waveform_and_the_ramp_stays_short()
    {
        TestMedia.RequireFfmpeg();
        var (_, trim, live, _) = Setup(WorkflowMode.Local, "video");
        Assert.False(trim.RampWave);
        Assert.Equal(NodeLayout.RampRowHeight, trim.RampHeight);
        await live.RefreshAsync();
        Assert.Null(trim.Wave);
    }

    [SkippableFact]
    public async Task The_ramp_is_taller_when_it_draws_a_waveform_and_changing_the_trim_target_changes_it()
    {
        TestMedia.RequireFfmpeg();
        var (c, trim, _, _) = Setup(WorkflowMode.Local, "audio");
        Assert.Equal(NodeLayout.RampRowHeight + NodeLayout.RampWaveExtra, trim.RampHeight);
        c.Editor.SetSetting(trim.Id, "target", "video");
        Assert.False(trim.RampWave);
        Assert.Equal(NodeLayout.RampRowHeight, trim.RampHeight);
        await Task.CompletedTask;
    }

    [SkippableFact]
    public async Task Developer_mode_explains_that_the_waveform_needs_studio_mode()
    {
        TestMedia.RequireFfmpeg();
        var (_, trim, live, _) = Setup(WorkflowMode.Export, "audio");
        await live.RefreshAsync();
        Assert.Equal(WavePhase.Message, trim.Wave!.Phase);
        Assert.Contains("Studio", trim.Wave.Message);
    }

    [SkippableFact]
    public async Task A_clip_without_sound_says_so()
    {
        TestMedia.RequireFfmpeg();
        var (_, trim, live, _) = Setup(WorkflowMode.Local, "clip", TestMedia.NoAudio());
        await live.RefreshAsync();
        Assert.Equal(WavePhase.Message, trim.Wave!.Phase);
    }

    [SkippableFact]
    public async Task Changing_the_graph_reschedules_and_an_unplugged_trim_waits()
    {
        TestMedia.RequireFfmpeg();
        var (c, trim, live, _) = Setup(WorkflowMode.Local, "clip", connect: false);
        await live.RefreshAsync();
        Assert.Equal(WavePhase.Message, trim.Wave!.Phase);
        Assert.Contains("Connect", trim.Wave.Message);
    }

    [Fact]
    public void The_waveform_command_decodes_only_the_sound_to_a_pipe()
    {
        var live = new LiveGraph
        {
            InputArguments = new[] { "-i", "in.mp4" }, Filters = new[] { "[0:a:0]atrim=start=1[a1]", "[0:v:0]scale=64:36[v1]" },
            Video = new MediaRef("v1", true), Audio = new MediaRef("a1", true),
        };
        var args = string.Join(' ', live.WaveformArguments());
        Assert.Contains("-vn", args); Assert.Contains("-ac 1", args); Assert.Contains("-ar 8000", args); Assert.True(args.EndsWith("pipe:1"));
        Assert.DoesNotContain("scale=64", args);                                    // the picture's filters are pruned away
        Assert.Throws<InvalidOperationException>(() => new LiveGraph { InputArguments = Array.Empty<string>(), Filters = Array.Empty<string>() }.WaveformArguments());
    }

    private static (CanvasViewModel C, NodeViewModel Trim, LiveWaveforms Live, NodeViewModel Src) Setup(WorkflowMode mode, string target, string? path = null, bool connect = true)
    {
        var media = new BackgroundMediaInfo(TestMedia.Ffprobe is null ? null : new FfprobeRunner(TestMedia.Ffprobe));
        var c = Ui.NewCanvas(mode, media);
        var src = c.Add(MediaInput, 0, 0, ("path", path ?? TestMedia.A()));
        var trim = c.Add(ClipTrim, 400, 0, ("target", target));
        if (connect)
        {
            if (target == "clip") c.Wire(src.Out("clip"), trim.In("clip"));
            else if (target == "audio") { var a = c.Add(ClipAudio, 200, 0); c.Wire(src.Out("clip"), a.In("clip")); c.Wire(a.Out("samples"), trim.In("samples")); }
            else { var v = c.Add(ClipVideo, 200, 0); c.Wire(src.Out("clip"), v.In("clip")); c.Wire(v.Out("frames"), trim.In("frames")); }
        }
        return (c, trim, new LiveWaveforms(c, media, () => TestMedia.Ffmpeg) { DebounceMilliseconds = 10 }, src);
    }
}
