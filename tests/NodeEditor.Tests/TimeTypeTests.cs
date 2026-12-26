using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Values;
using NodeEditor.Media;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

public class TimeTypeTests
{
    private static object? Out(WorkflowEditor e, NodeInstance n, string port)
    {
        var (v, p) = ValueGraph.Output(e.Workflow, Fx.Catalog, n.Id, port);
        Assert.True(p is null, p?.Message);
        return v;
    }

    private static ValueProblem? Problem(WorkflowEditor e, NodeInstance n) => ValueGraph.Output(e.Workflow, Fx.Catalog, n.Id, "time").Problem;

    [Fact]
    public void Time_is_its_own_socket_type_with_the_teal_colour_and_mixes_with_numbers_and_text_one_way()
    {
        Assert.Equal("#008383", SocketType.Time.Appearance.ColorHex.ToUpperInvariant().Replace("#008383", "#008383"));
        Assert.Equal("Time", SocketType.Time.DisplayName);
        Assert.True(SocketCompatibility.Check(SocketType.Time, SocketType.Number).IsCompatible);
        Assert.True(SocketCompatibility.Check(SocketType.Number, SocketType.Time).IsCompatible);
        Assert.True(SocketCompatibility.Check(SocketType.Time, SocketType.Text).IsCompatible);
        Assert.False(SocketCompatibility.Check(SocketType.Text, SocketType.Time).IsCompatible);
        Assert.False(SocketCompatibility.Check(SocketType.Clip, SocketType.Time).IsCompatible);
        Assert.False(SocketCompatibility.Check(SocketType.Time, SocketType.Clip).IsCompatible);
    }

    [Fact]
    public void Times_parse_and_format_in_both_timecode_styles()
    {
        Assert.True(TimeSpec.TryParseSeconds("0:01:02.250", out var a)); Assert.Equal(62.25, a, 6);
        Assert.False(TimeSpec.TryParseSeconds("0:01:02:12", out _));                         // frames need a frame rate
        Assert.True(TimeSpec.TryParseSeconds("0:01:02:12", 24, out var b)); Assert.Equal(62.5, b, 6);
        Assert.True(TimeSpec.TryParseSeconds("1:02:03:00", 25, out var c)); Assert.Equal(3723, c, 6);
        Assert.False(TimeSpec.TryParseSeconds("1:2:3:4:5", 25, out _));
        Assert.Equal("00:01:02.250", TimeSpec.Format(62.25));
        Assert.Equal("00:01:02:06", TimeSpec.Format(62.25, TimecodeStyle.Frames, 24));
        Assert.Equal("01:02:03:00", TimeSpec.Format(3723, TimecodeStyle.Frames, 25));
        Assert.Equal("00:00:08.250", TimeSpec.Format(8.25, TimecodeStyle.Frames, null));      // no frame rate: falls back to milliseconds
    }

    [Fact]
    public void Time_Convert_reads_and_writes_both_timecodes_and_gives_a_Time()
    {
        var e = Fx.NewEditor();
        var n = e.Add(ValueNodes.TimeId, ("value", "00:01:30:12"), ("from", "timecode"), ("to", "timecode_frames"), ("fps", 24.0));
        Assert.Equal(90.5, (double)Out(e, n, "time")!, 6);
        Assert.Equal("00:01:30:12", Out(e, n, "text"));
        var ms = e.Add(ValueNodes.TimeId, ("value", "90.5"), ("from", "seconds"), ("to", "timecode_ms"));
        Assert.Equal("00:01:30.500", Out(e, ms, "text"));
        var noFps = e.Add(ValueNodes.TimeId, ("value", "00:01:30:12"), ("from", "timecode"), ("to", "seconds"));
        Assert.Contains("frame rate", Problem(e, noFps)!.Message);
    }

    [Fact]
    public void Time_Convert_takes_a_connected_Time_and_ignores_the_unit()
    {
        var e = Fx.NewEditor();
        var src = e.Add(ValueNodes.TimeId, ("value", "125"), ("from", "seconds"), ("to", "seconds"));
        var conv = e.Add(ValueNodes.TimeId, ("value", "7"), ("from", "hours"), ("to", "minutes"));
        e.Link(src, "time", conv, "time");
        Assert.Equal(125.0 / 60, (double)Out(e, conv, "value")!, 6);
    }

    [Fact]
    public void Time_Parts_splits_a_time_and_Make_Time_puts_it_back()
    {
        var e = Fx.NewEditor();
        var parts = e.Add(ValueNodes.TimePartsId, ("time", "1:02:03.250"), ("fps", 25.0));
        Assert.Equal(1.0, Out(e, parts, "hours")); Assert.Equal(2.0, Out(e, parts, "minutes")); Assert.Equal(3.0, Out(e, parts, "seconds")); Assert.Equal(250.0, Out(e, parts, "milliseconds"));
        Assert.Equal(6.0, Out(e, parts, "frames"));                                           // 0.25 s at 25 fps
        Assert.Equal(3723.25, (double)Out(e, parts, "totalSeconds")!, 6);
        Assert.Equal(93081.0, (double)Out(e, parts, "totalFrames")!, 6);
        var noFps = e.Add(ValueNodes.TimePartsId, ("time", "90"));
        Assert.Null(Out(e, noFps, "frames"));                                                 // nothing is guessed

        var make = e.Add(ValueNodes.MakeTimeId, ("hours", 1.0), ("minutes", 2.0), ("seconds", 3.0), ("milliseconds", 250.0));
        e.Link(parts, "hours", make, "hours");
        Assert.Equal(3723.25, (double)Out(e, make, "time")!, 6);
        Assert.Equal("01:02:03.250", Out(e, make, "text"));
        var frames = e.Add(ValueNodes.MakeTimeId, ("seconds", 1.0), ("frames", 12.0), ("format", "frames"));
        Assert.Contains("frame rate", Problem(e, frames)!.Message);
        var ok = e.Add(ValueNodes.MakeTimeId, ("seconds", 1.0), ("frames", 12.0), ("fps", 24.0), ("format", "frames"));
        Assert.Equal(1.5, (double)Out(e, ok, "time")!, 6); Assert.Equal("00:00:01:12", Out(e, ok, "text"));
    }

    [Fact]
    public void Timecode_Math_adds_subtracts_scales_and_snaps_to_frames()
    {
        var e = Fx.NewEditor();
        Assert.Equal(75.0, (double)Out(e, e.Add(ValueNodes.TimecodeMathId, ("a", "0:01:00"), ("b", "15")), "time")!, 6);
        var sub = e.Add(ValueNodes.TimecodeMathId, ("operation", "subtract"), ("a", "10"), ("b", "0:00:04.5"));
        Assert.Equal(5.5, (double)Out(e, sub, "time")!, 6);
        Assert.Contains("below 0", Problem(e, e.Add(ValueNodes.TimecodeMathId, ("operation", "subtract"), ("a", "1"), ("b", "2")))!.Message);
        Assert.Equal(3.0, (double)Out(e, e.Add(ValueNodes.TimecodeMathId, ("operation", "difference"), ("a", "1"), ("b", "4")), "time")!, 6);
        Assert.Equal(30.0, (double)Out(e, e.Add(ValueNodes.TimecodeMathId, ("operation", "multiply"), ("a", "10"), ("b", "3")), "time")!, 6);
        Assert.Contains("zero", Problem(e, e.Add(ValueNodes.TimecodeMathId, ("operation", "divide"), ("a", "10"), ("b", "0")))!.Message);
        var snap = e.Add(ValueNodes.TimecodeMathId, ("operation", "snap"), ("a", "1.03"), ("fps", 25.0), ("format", "frames"));
        Assert.Equal(1.04, (double)Out(e, snap, "time")!, 6); Assert.Equal("00:00:01:01", Out(e, snap, "text")); Assert.Equal(26.0, Out(e, snap, "frames"));
        Assert.Contains("frame rate", Problem(e, e.Add(ValueNodes.TimecodeMathId, ("operation", "snap"), ("a", "1")))!.Message);
        var fr = e.Add(ValueNodes.TimecodeMathId, ("a", "00:00:01:12"), ("b", "00:00:00:12"), ("fps", 24.0), ("format", "frames"));
        Assert.Equal("00:00:02:00", Out(e, fr, "text"));                                      // 1.5 s + 0.5 s at 24 fps
    }

    [Fact]
    public void Trim_times_flow_through_Timecode_Math_into_another_Trim()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var first = e.Add(ClipTrim, ("unit", "normalized"), ("startFraction", 0.25), ("endFraction", 0.75));
        var math = e.Add(ValueNodes.TimecodeMathId, ("operation", "add"), ("b", "5"));
        var second = e.Add(ClipTrim);
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", first, "clip"); e.Link(first, "clip", second, "clip"); e.Link(second, "clip", export, "clip");
        e.Link(first, "startTime", math, "a");                     // 10 s from the length of the clip...
        e.Link(math, "time", second, "start");                     // ...plus 5 s, a Time into a Trim start
        var graph = e.Compile(Fx.Provider(CompileFx.Clip("in.mp4", fps: 25, duration: 40))).OnlyJob().FilterGraph!;
        Assert.Contains("trim=start=10:end=30,setpts", graph);
        Assert.Contains("trim=start=15,setpts", graph);
    }

    [Fact]
    public void A_trim_written_with_frames_is_read_against_the_frame_rate_of_its_input()
    {
        var e = Fx.NewEditor();
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var trim = e.Add(ClipTrim, ("start", "00:00:02:12"), ("end", "00:00:04:00"));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(input, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");
        var graph = e.Compile(Fx.Provider(CompileFx.Clip("in.mp4", fps: 25, duration: 40))).OnlyJob().FilterGraph!;
        Assert.Contains("trim=start=2.48:end=4", graph);           // 12 frames at 25 fps = 0.48 s
    }

    [Fact]
    public void Trim_sockets_follow_the_target_in_what_the_canvas_shows_and_the_times_are_Time_sockets()
    {
        var e = Fx.NewEditor();
        var t = e.Add(ClipTrim, ("target", "audio"));
        var def = Fx.Catalog.Get(ClipTrim);
        var shown = PortVisibility.Outputs(def, Fx.Catalog.Settings(t), WorkflowMode.Export, null, new HashSet<string>());
        Assert.Equal(new[] { "samples", "startTime", "endTime" }, shown.Select(p => p.Id).ToArray());
        Assert.Equal(SocketType.DecodedAudio, shown[0].Type);
        Assert.Equal(SocketType.Time, shown[1].Type);
        e.SetSetting(t.Id, "target", "video");
        shown = PortVisibility.Outputs(def, Fx.Catalog.Settings(t), WorkflowMode.Export, null, new HashSet<string>());
        Assert.Equal("frames", shown[0].Id);
    }
}
