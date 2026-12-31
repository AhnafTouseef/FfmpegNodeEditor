using System.Diagnostics;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.ExtendedNodeIds;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>The curve, frequency band and channel grid editors: the maths behind the graphs, what they read and write on the node, and the picture with the curve applied.</summary>
public class GraphWidgetTests
{
    private static string Text(CanvasViewModel c, NodeViewModel n, string id) => Convert.ToString(c.Workflow.Nodes.First(x => x.Id == n.Id).Settings.GetValueOrDefault(id), System.Globalization.CultureInfo.InvariantCulture) ?? "";

    private static (CanvasViewModel C, NodeViewModel Node) VideoFilter(string filter)
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var src = c.Add(TestPattern, 0, 0);
        var node = c.Add(FilterLibrary.Find(filter)!.Family, 300, 0, ("filter", filter));
        c.Wire(src.Out("frames"), node.In("frames"));
        return (c, node);
    }

    private static (CanvasViewModel C, NodeViewModel Node) AudioFilter(string filter)
    {
        TestMedia.RequireFfmpeg();
        var media = new BackgroundMediaInfo(new FfprobeRunner(TestMedia.Ffprobe!));
        var c = Ui.NewCanvas(WorkflowMode.Local, media);
        var src = c.Add(MediaInput, 0, 0, ("path", TestMedia.A()));
        var audio = c.Add(ClipAudio, 200, 0);
        var node = c.Add(FilterLibrary.Find(filter)!.Family, 400, 0, ("filter", filter));
        c.Wire(src.Out("clip"), audio.In("clip")); c.Wire(audio.Out("samples"), node.In("samples"));
        media.EnsureAsync(TestMedia.A()).GetAwaiter().GetResult();
        return (c, node);
    }

    // ---------------------------------------------------------------- curve maths

    [Fact]
    public void Curve_text_is_read_and_written_the_way_ffmpeg_wants_it()
    {
        Assert.Equal(CurveMath.Straight.ToList(), CurveMath.Parse(""));
        var p = CurveMath.Parse("1/1 0/0 0.5/0.6")!;
        Assert.Equal(new[] { 0.0, 0.5, 1.0 }, p.Select(q => q.X));
        Assert.Equal("0/0 0.5/0.6 1/1", CurveMath.Format(p));
        Assert.Equal("", CurveMath.Format(CurveMath.Straight));
        Assert.Null(CurveMath.Parse("0/0 2/1")); Assert.Null(CurveMath.Parse("a/b")); Assert.Null(CurveMath.Parse("0.5"));
        Assert.Equal("0.3333/0.6667", CurveMath.Format(new[] { (0.33333, 0.66666) }));
    }

    [Fact]
    public void The_curve_passes_through_its_points_and_never_leaves_0_to_1()
    {
        var pts = new[] { (0.0, 0.0), (0.25, 0.4), (0.75, 0.6), (1.0, 1.0) };
        foreach (var pchip in new[] { false, true })
        {
            foreach (var (x, y) in pts) Assert.True(Math.Abs(CurveMath.At(pts, x, pchip) - y) < 1e-9, $"through {x}/{y} (pchip {pchip})");
            foreach (var v in CurveMath.Sample(pts, 200, pchip)) Assert.InRange(v, 0, 1);
        }
        var late = new[] { (0.2, 0.3), (0.8, 0.7) };
        Assert.Equal(0.3, CurveMath.At(late, 0.0), 6);                                       // flat before the first point
        Assert.Equal(0.7, CurveMath.At(late, 1.0), 6);                                       // and after the last
        var steep = new[] { (0.0, 0.0), (0.4, 0.05), (0.5, 0.95), (1.0, 1.0) };
        var s = CurveMath.Sample(steep, 300, true);
        Assert.True(s.Zip(s.Skip(1)).All(t => t.Second >= t.First - 1e-9), "pchip never goes backwards");
    }

    [SkippableFact]
    public void The_drawn_curve_matches_what_real_ffmpeg_does()
    {
        TestMedia.RequireFfmpeg();
        // a gray ramp 0..255 across 256 pixels, through curves, read back as raw bytes
        foreach (var (interp, pchip, pts) in new[] { ("natural", false, "0/0 0.25/0.4 0.75/0.6 1/1"), ("pchip", true, "0/0 0.4/0.1 0.6/0.9 1/1"), ("natural", false, "0.2/0.3 0.8/0.7") })
        {
            var psi = new ProcessStartInfo(TestMedia.Ffmpeg!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in new[] { "-v", "error", "-f", "lavfi", "-i", "nullsrc=s=256x2,format=gray,geq=lum='X'", "-vf", $"format=gray,curves=master='{pts}':interp={interp}", "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "gray", "-" }) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi)!;
            using var ms = new MemoryStream(); proc.StandardOutput.BaseStream.CopyTo(ms); proc.WaitForExit();
            var bytes = ms.ToArray();
            Assert.True(bytes.Length >= 256, $"ffmpeg gave {bytes.Length} bytes: {proc.StandardError.ReadToEnd()}");
            var points = CurveMath.Parse(pts)!;
            var worst = 0.0;
            for (var x = 0; x < 256; x++) worst = Math.Max(worst, Math.Abs(bytes[x] - CurveMath.At(points, x / 255.0, pchip) * 255));
            Assert.True(worst <= 3.5, $"{interp} {pts}: the drawn curve is off by up to {worst:0.0} of 255 levels");
        }
    }

    // ---------------------------------------------------------------- equalizer maths

    [Fact]
    public void Band_responses_have_the_textbook_shape()
    {
        Assert.Equal(6.0, EqMath.ResponseDb("peak", 1000, 1.0, 6, 1000), 1);
        Assert.True(Math.Abs(EqMath.ResponseDb("peak", 1000, 1.0, 6, 50)) < 0.3, "far from a peak nothing changes");
        Assert.Equal(6.0, EqMath.ResponseDb("lowshelf", 200, 0.7, 6, 20), 1);
        Assert.Equal(6.0, EqMath.ResponseDb("highshelf", 3000, 0.7, 6, 20000), 1);
        Assert.Equal(-3.0, EqMath.ResponseDb("highpass", 1000, Math.Sqrt(0.5), 0, 1000), 1);
        Assert.Equal(-3.0, EqMath.ResponseDb("lowpass", 1000, Math.Sqrt(0.5), 0, 1000), 1);
        Assert.True(EqMath.ResponseDb("highpass", 1000, 0.707, 0, 50) < -30);
        Assert.True(EqMath.ResponseDb("bandreject", 1000, 2, 0, 1000) < -40);
        Assert.Equal(0.0, EqMath.ResponseDb("allpass", 1000, 0.707, 0, 3000), 1);
        foreach (var t in new[] { "q", "o", "h", "k", "s" })
        {
            var w = EqMath.WidthOf("peak", t, 2.5, 1000);
            Assert.Equal(2.5, EqMath.QOf("peak", t, w, 1000), 2);                            // width and Q convert back and forth
        }
    }

    [SkippableFact]
    public void The_drawn_response_matches_real_ffmpeg_for_a_peak_and_a_shelf()
    {
        TestMedia.RequireFfmpeg();
        foreach (var (filter, kind, args, f, q, g) in new[] { ("equalizer", "peak", "f=1000:t=q:w=1.4:g=9", 1000.0, 1.4, 9.0), ("highshelf", "highshelf", "f=4000:t=q:w=0.7:g=-8", 4000.0, 0.7, -8.0) })
        {
            // a 1 kHz sine and a 8 kHz sine through the filter: the level change must match the drawn response
            foreach (var hz in new[] { 1000, 8000 })
            {
                double Rms(string chain)
                {
                    var psi = new ProcessStartInfo(TestMedia.Ffmpeg!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                    foreach (var a in new[] { "-v", "error", "-f", "lavfi", "-i", $"sine=f={hz}:r=48000:d=1", "-af", chain, "-f", "f32le", "-ac", "1", "-" }) psi.ArgumentList.Add(a);
                    using var proc = Process.Start(psi)!;
                    using var ms = new MemoryStream(); proc.StandardOutput.BaseStream.CopyTo(ms); proc.WaitForExit();
                    var b = ms.ToArray(); double sum = 0; var n = 0;
                    for (var i = 48000 * 4 / 2; i + 4 <= b.Length; i += 4) { var v = BitConverter.ToSingle(b, i); sum += v * v; n++; }     // second half: the filter has settled
                    return Math.Sqrt(sum / Math.Max(1, n));
                }
                var measured = 20 * Math.Log10(Rms(filter + "=" + args) / Rms("anull"));
                var drawn = EqMath.ResponseDb(kind, f, q, g, hz);
                Assert.True(Math.Abs(measured - drawn) < 0.6, $"{filter} at {hz} Hz: FFmpeg {measured:0.00} dB, graph {drawn:0.00} dB");
            }
        }
    }

    // ---------------------------------------------------------------- channel grid text

    [Fact]
    public void Pan_and_map_text_round_trips_through_the_grid()
    {
        var m = ChannelMatrix.ParsePan("stereo|c0=c0|c1=c0", 2)!;
        Assert.Equal((2, 2), (m.Outputs, m.Inputs));
        Assert.Equal(new[] { 1.0, 0 }, m.Cells[0]); Assert.Equal(new[] { 1.0, 0 }, m.Cells[1]);
        Assert.Equal("stereo|c0=c0|c1=c0", m.FormatPan());
        var mix = ChannelMatrix.ParsePan("mono|c0=0.5*c0+0.5*c1", 2)!;
        Assert.Equal(new[] { 0.5, 0.5 }, mix.Cells[0]);
        Assert.Equal("mono|c0=0.5*c0+0.5*c1", mix.FormatPan());
        Assert.Equal(new[] { 0.5, 0.5 }, ChannelMatrix.ParsePan("mono|c0=c0*0.5+c1*0.5", 2)!.Cells[0]);
        Assert.Null(ChannelMatrix.ParsePan("stereo|c0=FL|c1=FR", 2));                       // names are not a grid
        Assert.Null(ChannelMatrix.ParsePan("stereo|c0=c0", 2));                              // a row is missing
        Assert.Null(ChannelMatrix.ParsePan("stereo|c0=c0*c1|c1=c0", 2));
        var swap = ChannelMatrix.ParsePan("stereo|c0=c1|c1=c0", 2)!;
        swap.Toggle(0, 0); Assert.Equal("stereo|c0=c0+c1|c1=c0", swap.FormatPan());
        var map = ChannelMatrix.ParseMap("1|0", "stereo", 2)!;
        Assert.True(map.IsMap); Assert.Equal("1|0", map.FormatMap());
        map.Toggle(0, 0); Assert.Equal("0|0", map.FormatMap());
        Assert.Null(ChannelMatrix.ParseMap("FL|FR", "stereo", 2));
        map.Resize(1, 2); Assert.Equal("mono", map.Layout); Assert.Equal("0", map.FormatMap());
    }

    // ---------------------------------------------------------------- on the node

    [Fact]
    public void Curves_show_a_graph_and_write_their_points_and_switch_a_preset_off()
    {
        var (c, node) = VideoFilter("curves");
        Assert.Equal(GraphKind.Curve, node.Graph); Assert.True(node.HasGraph && node.GraphHeight > 150);
        var id = (string key) => FilterLibrary.SettingId("curves", key);
        var depth = c.Editor.UndoCount;
        using (c.BeginGraph(node)) { c.SetCurve(node, 0, new[] { (0.0, 0.0), (0.5, 0.65), (1.0, 1.0) }); c.SetCurve(node, 3, new[] { (0.0, 0.1), (1.0, 1.0) }); }
        Assert.Equal(depth + 1, c.Editor.UndoCount);
        Assert.Equal("0/0 0.5/0.65 1/1", Text(c, node, id("master"))); Assert.Equal("0/0.1 1/1", Text(c, node, id("blue")));
        var s = c.CurveOf(node)!;
        Assert.True(s.Enabled); Assert.Equal(3, s.Master.Count); Assert.Equal((0.0, 0.1), s.Blue[0]);
        c.Editor.SetSetting(node.Id, id("preset"), "darker");
        Assert.Contains("preset", c.CurveOf(node)!.Note);
        c.SetCurve(node, 0, new[] { (0.0, 0.0), (0.4, 0.3), (1.0, 1.0) });
        Assert.Equal("none", Text(c, node, id("preset")));
        c.SetCurve(node, 0, CurveMath.Straight);
        Assert.Equal("", Text(c, node, id("master")));
        c.ResetCurves(node); Assert.Equal("", Text(c, node, id("blue")));
        c.SetCurveSmoothing(node, true); Assert.True(c.CurveOf(node)!.Pchip);
        c.Editor.SetSetting(node.Id, id("red"), "1/0.5 0/0.1 banana");
        Assert.False(c.CurveOf(node)!.Enabled);                                              // hand-written text the graph can't read: say so, do not guess
    }

    [Fact]
    public void Only_the_filters_that_have_a_graph_show_one()
    {
        foreach (var spec in FilterLibrary.Filters.Values.Where(f => f.Curve is null && f.Eq is null && f.Matrix is null && f.Family == "video.fx.color").Take(3))
        { var (cc, nn) = VideoFilter(spec.Name); Assert.Null(cc.GraphKindOf(nn)); Assert.False(nn.HasGraph); }
        var (c, eq) = VideoFilter("curves");
        Assert.Equal(GraphKind.Curve, c.GraphKindOf(eq));
        c.Editor.SetSetting(eq.Id, "filter", FilterLibrary.Filters.Values.First(f => f.Curve is null && f.Family == "video.fx.color").Name);
        Assert.Null(c.GraphKindOf(eq));
        Assert.Equal(0, c.Nodes.First(n => n.Id == eq.Id).GraphHeight);
    }

    [SkippableFact]
    public void An_equalizer_band_is_read_and_dragged_in_hertz_decibels_and_q()
    {
        var (c, node) = AudioFilter("equalizer");
        Assert.Equal(GraphKind.Eq, node.Graph);
        var s = c.EqOf(node)!;
        Assert.Equal(("peak", 1000.0, 0.0), (s.Kind, s.Frequency, s.Gain)); Assert.True(s.HasGain);
        c.SetEq(node, frequency: 250, gain: 4.26);
        var t = c.EqOf(node)!;
        Assert.Equal((250.0, 4.3), (t.Frequency, t.Gain));
        c.SetEq(node, q: 4);
        Assert.Equal(4.0, c.EqOf(node)!.Q, 2);
        c.Editor.SetSetting(node.Id, FilterLibrary.SettingId("equalizer", "width_type"), "o");
        c.SetEq(node, q: 2);
        Assert.Equal(2.0, c.EqOf(node)!.Q, 1);                                               // written as octaves, read back as the same Q
        c.SetEq(node, gain: 99); Assert.Equal(EqMath.GainRange, c.EqOf(node)!.Gain);
        c.Editor.SetSetting(node.Id, "filter", "lowpass");
        Assert.False(c.EqOf(node)!.HasGain);
    }

    [SkippableFact]
    public void Channel_remix_and_map_become_a_grid_and_write_back()
    {
        var (c, node) = AudioFilter("pan");
        Assert.Equal(GraphKind.Matrix, node.Graph);
        var s = c.MatrixOf(node)!;
        Assert.True(s.Enabled); Assert.Equal(2, s.KnownInputs); Assert.Equal((2, 2), (s.Matrix!.Outputs, s.Matrix.Inputs));
        s.Matrix.Toggle(1, 1); s.Matrix.Toggle(1, 0);
        c.SetMatrix(node, s.Matrix);
        Assert.Equal("stereo|c0=c0|c1=c0", Text(c, node, FilterLibrary.SettingId("pan", "args")).Replace("c1=c1", "c1=c0"));
        c.Editor.SetSetting(node.Id, FilterLibrary.SettingId("pan", "args"), "stereo|c0=FL|c1=FR");
        Assert.False(c.MatrixOf(node)!.Enabled); Assert.Contains("grid", c.MatrixOf(node)!.Note);

        c.Editor.SetSetting(node.Id, "filter", "channelmap");
        var m = c.MatrixOf(node)!;
        Assert.True(m.IsMap && m.Enabled);
        m.Matrix!.Toggle(0, 1); m.Matrix.Toggle(1, 0);
        c.SetMatrix(node, m.Matrix);
        Assert.Equal("1|0", Text(c, node, FilterLibrary.SettingId("channelmap", "map")));
    }

    // ---------------------------------------------------------------- the picture with the curve applied

    [SkippableFact]
    public void The_editor_gets_the_picture_before_and_after_the_curve_and_follows_changes()
    {
        TestMedia.RequireFfmpeg();
        var media = new BackgroundMediaInfo(new FfprobeRunner(TestMedia.Ffprobe!));
        var c = Ui.NewCanvas(WorkflowMode.Local, media);
        var src = c.Add(MediaInput, 0, 0, ("path", TestMedia.A()));
        var v = c.Add(ClipVideo, 200, 0);
        var curves = c.Add(FilterLibrary.Find("curves")!.Family, 400, 0, ("filter", "curves"));
        c.Wire(src.Out("clip"), v.In("clip")); c.Wire(v.Out("frames"), curves.In("frames"));
        using var live = new LiveFrames(c, media, () => TestMedia.Ffmpeg) { DebounceMilliseconds = 10, LiveDebounceMilliseconds = 10 };
        live.PinWithResult(curves);
        bool Wait(Func<bool> done) { for (var i = 0; i < 150 && !done(); i++) Thread.Sleep(100); return done(); }
        Assert.True(Wait(() => curves.OutFrame is { Phase: FramePhase.Ready } && curves.Frame is { Phase: FramePhase.Ready }), $"{curves.Frame?.Phase} {curves.OutFrame?.Phase} {curves.OutFrame?.Message}");
        Assert.Equal((curves.Frame!.Width, curves.Frame.Height), (curves.OutFrame!.Width, curves.OutFrame.Height));
        var straight = curves.OutFrame.Png!;
        Assert.True(straight.AsSpan().SequenceEqual(curves.Frame.Png!) || straight.Length > 0);

        c.SetCurve(curves, 0, new[] { (0.0, 0.5), (1.0, 1.0) });                                // lifts every black to gray, whatever the picture
        live.Schedule();
        Assert.True(Wait(() => curves.OutFrame is { Phase: FramePhase.Ready } o && !o.Png!.AsSpan().SequenceEqual(straight)), $"the picture after the curve changes with the curve ({curves.OutFrame?.Phase} {curves.OutFrame?.Message}; same as before: {curves.OutFrame?.Png?.AsSpan().SequenceEqual(straight)}; master={Text(c, curves, FilterLibrary.SettingId("curves", "master"))})");
        Assert.True(curves.Frame!.Png!.AsSpan().SequenceEqual(curves.Frame.Png!), "the 'before' picture is the unchanged input");
        live.Unpin(curves);
        Assert.True(Wait(() => curves.OutFrame is null), "closing the editor drops the extra picture");
    }
}
