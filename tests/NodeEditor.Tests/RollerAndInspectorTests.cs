using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

public class RollerAndInspectorTests
{
    // ------------------------------------------------------------------ the palette

    [Fact]
    public void The_socket_palette_is_exactly_the_one_that_was_asked_for()
    {
        void Is(string key, string hex) => Assert.Equal(hex, SocketAppearances.Find(key)!.ColorHex.ToUpperInvariant());
        Is("clip", "#A875D0"); Is("video-stream", "#0F0C88"); Is("video-streams", "#0F0C88"); Is("video-frames", "#13D1CA"); Is("video-frame", "#13D1CA");
        Is("audio-stream", "#27A65B"); Is("audio-samples", "#35E635"); Is("subtitle-stream", "#FFCC33"); Is("chapters", "#FF0000");
        Is("number", "#FF6600"); Is("text", "#FF99FF"); Is("metadata", "#66612E"); Is("data-stream", "#5C0000"); Is("attachment", "#CC0033");
        Is("time", "#008383"); Is("any-stream", "#E5E7EB");
        Assert.Equal(SocketShape.Diamond, SocketAppearances.Find("video-frames")!.Shape);      // shapes did not change
        Assert.Equal(SocketShape.Circle, SocketAppearances.Find("number")!.Shape);
    }

    [Fact]
    public void No_two_socket_kinds_share_a_colour_except_one_item_and_a_bundle_of_the_same_kind()
    {
        var kinds = new[] { "clip", "video-stream", "video-frames", "audio-stream", "audio-samples", "subtitle-stream", "chapters", "number", "text", "metadata", "data-stream", "attachment", "time", "any-stream", "online-stream" };
        var colours = kinds.Select(k => SocketAppearances.Find(k)!.ColorHex.ToUpperInvariant()).ToList();
        Assert.Equal(colours.Count, colours.Distinct().Count());
    }

    // ------------------------------------------------------------------ roller physics

    private static void Settle(RollerPhysics p, double max = 8)
    {
        for (var t = 0.0; t < max && p.Step(1.0 / 60); t += 1.0 / 60) { }
    }

    [Fact]
    public void Dragging_turns_the_roller_with_the_pointer_and_letting_go_slowly_snaps_it_into_line()
    {
        var p = new RollerPhysics(0, 59, true); p.Set(10);
        p.BeginDrag();
        for (var i = 0; i < 10; i++) p.DragBy(0.37, 0.016);        // 3.7 values forward, steadily but slowly
        Assert.True(Math.Abs(p.Position - 13.7) < 1e-9);
        Assert.Equal(14, p.Value);                                  // the nearest value is the one in line
        p.DragBy(0, 0.2);                                           // holds still before letting go: put down, not thrown
        p.Release();
        Settle(p);
        Assert.True(p.IsSettled);
        Assert.Equal(14.0, p.Position, 6);
    }

    [Fact]
    public void A_flick_keeps_turning_after_release_slows_down_by_friction_and_stops_exactly_on_a_value()
    {
        var p = new RollerPhysics(0, 59, true); p.Set(0);
        p.BeginDrag();
        for (var i = 0; i < 6; i++) p.DragBy(1.0, 0.016);          // about 60 values per second: a quick flick
        var atRelease = p.Position;
        p.Release();
        Assert.True(p.Velocity > 50, $"it keeps the speed it had ({p.Velocity:0.0})");
        var speeds = new List<double>();
        for (var i = 0; i < 40; i++) { p.Step(1.0 / 60); speeds.Add(Math.Abs(p.Velocity)); }
        Assert.True(p.Position > atRelease + 5, "it carries on turning without the pointer");
        for (var i = 1; i < speeds.Count; i++) Assert.True(speeds[i] <= speeds[i - 1] + 1e-9, "only ever slowing down");
        Assert.True(speeds[^1] < speeds[0] * 0.75, "friction takes speed away");
        Settle(p);
        Assert.True(p.IsSettled);
        Assert.Equal(Math.Round(p.Position), p.Position, 6);       // exactly in line
        Assert.True(p.Position > atRelease + 10, $"a flick travels well past where it was let go ({atRelease:0.0} -> {p.Position:0.0})");
    }

    [Fact]
    public void The_snap_is_critically_damped_it_never_swings_back_across_the_value()
    {
        var p = new RollerPhysics(0, 59, true); p.Set(5);
        p.BeginDrag(); p.DragBy(0.31, 0.016); p.DragBy(0, 0.2); p.Release();          // let go a third of a step past 5
        double min = p.Position, max = p.Position;
        for (var i = 0; i < 300; i++) { p.Step(1.0 / 120); min = Math.Min(min, p.Position); max = Math.Max(max, p.Position); }
        Assert.True(p.IsSettled);
        Assert.True(min > 4.98 && max < 5.35, $"no overshoot ({min:0.000}..{max:0.000})");
    }

    [Fact]
    public void Columns_that_wrap_turn_round_the_short_way_and_others_stop_at_their_ends()
    {
        var wrap = new RollerPhysics(0, 59, true); wrap.Set(58);
        wrap.GlideTo(2); Settle(wrap);
        Assert.Equal(2, wrap.Value);
        Assert.Equal(62.0, wrap.Position, 6);                        // four values forward through 59, 0, 1, not 56 back

        var held = new RollerPhysics(0, 99, false); held.Set(3);
        held.BeginDrag(); held.DragBy(-8, 0.016); held.DragBy(0, 0.2);          // pulled far past the start
        Assert.True(held.Position < 0 && held.Position > -4, "it gives a little past the end, not all the way");
        held.Release(); Settle(held);
        Assert.Equal(0.0, held.Position, 6); Assert.Equal(0, held.Value);

        var thrown = new RollerPhysics(0, 99, false); thrown.Set(90); thrown.Throw(60);
        Settle(thrown);
        Assert.Equal(99, thrown.Value); Assert.Equal(99.0, thrown.Position, 6);
    }

    [Fact]
    public void Every_column_has_its_own_momentum()
    {
        var a = new RollerPhysics(0, 59, true); var b = new RollerPhysics(0, 999, true);
        a.Set(10); b.Set(500);
        b.Throw(200);
        for (var i = 0; i < 30; i++) { a.Step(1.0 / 60); b.Step(1.0 / 60); }
        Assert.Equal(10.0, a.Position, 9);                          // untouched
        Assert.True(Math.Abs(b.Position - 500) > 20);
        a.Throw(-30);
        var bBefore = b.Position;
        for (var i = 0; i < 10; i++) { a.Step(1.0 / 60); b.Step(1.0 / 60); }
        Assert.True(a.Position < 10 && b.Position != bBefore);      // both going their own way
    }

    [Fact]
    public void A_wheel_notch_moves_one_value_and_repeated_notches_add_up()
    {
        var p = new RollerPhysics(0, 59, true); p.Set(30);
        p.NudgeBy(1); p.NudgeBy(1); p.NudgeBy(1);
        Settle(p);
        Assert.Equal(33, p.Value);
        p.NudgeBy(-5); Settle(p);
        Assert.Equal(28, p.Value);
    }

    // ------------------------------------------------------------------ inspector nodes

    private static InspectReport Report(WorkflowEditor e, NodeInstance n)
    {
        var def = Fx.Catalog.Find(n.TypeId)!;
        return def.Inspect(Fx.Catalog.Settings(e.Workflow, n))!;
    }

    [Fact]
    public void Inspect_Number_lists_what_a_connected_number_is_and_waits_when_nothing_is_connected()
    {
        var e = Fx.NewEditor();
        var inspect = e.Add(InspectorNodes.NumberId);
        Assert.Contains("Plug a Number", Report(e, inspect).Lines[0]);
        var math = e.Add(ValueNodes.MathId, ("operation", "divide"), ("a", 7.0), ("b", 2.0));
        e.Link(math, "result", inspect, "value");
        var r = Report(e, inspect);
        Assert.Equal("Number", r.Title);
        Assert.Equal("Value: 3.5", r.Lines[0]);
        Assert.Contains("Rounded: 4", r.Lines[1]);
        Assert.Contains("Whole number: no", r.Lines[2]);
        Assert.Contains("positive", r.Lines[3]);
        Assert.Contains("00:00:03.500", string.Join("\n", r.Lines));
        Assert.True(r.Lines.Count <= NodeLayout.MaxResultLines);
    }

    [Fact]
    public void Inspect_Time_shows_every_form_and_frames_only_with_a_frame_rate()
    {
        var e = Fx.NewEditor();
        var t = e.Add(ValueNodes.TimeId, ("value", "00:01:30.500"), ("from", "timecode"), ("to", "seconds"));
        var inspect = e.Add(InspectorNodes.TimeId);
        e.Link(t, "time", inspect, "value");
        var r = Report(e, inspect);
        Assert.Equal("Seconds: 90.5", r.Lines[0]);
        Assert.Equal("HH:MM:SS.mmm: 00:01:30.500", r.Lines[1]);
        Assert.Contains("needs a frame rate", r.Lines[2]);
        Assert.Contains("0 h  1 min  30 s  500 ms", r.Lines[3]);
        e.SetSetting(inspect.Id, "fps", 25.0);
        var withFps = Report(e, inspect);
        Assert.Equal("HH:MM:SS:FF: 00:01:30:12  (at 25 fps)", withFps.Lines[2]);
        Assert.Contains("Frames: 2262 in total", withFps.Lines.Last());
        Assert.True(withFps.Lines.Count <= NodeLayout.MaxResultLines);
    }

    [Fact]
    public void Inspect_Text_makes_invisible_things_visible_and_says_what_the_text_reads_as()
    {
        var e = Fx.NewEditor();
        var text = e.Add(ValueNodes.TextId, ("value", " 12.5 "));
        var inspect = e.Add(InspectorNodes.TextId);
        e.Link(text, "text", inspect, "value");
        var r = Report(e, inspect);
        Assert.Contains("\u00B712.5\u00B7", r.Lines[0]);
        Assert.Contains("Characters: 6", r.Lines[1]);
        Assert.Contains("Words: 1", r.Lines[2]);
        Assert.Contains("Space at an end: yes", r.Lines[3]);
        Assert.Contains("Reads as a number: yes, 12.5", r.Lines[4]);
        Assert.Contains("Reads as a time: yes", r.Lines[5]);
        e.SetSetting(text.Id, "value", "my clip");
        var words = Report(e, inspect);
        Assert.Contains("Reads as a number: no", words.Lines[4]); Assert.Contains("Words: 2", words.Lines[2]);
        e.SetSetting(text.Id, "value", "");
        Assert.Contains("(empty)", Report(e, inspect).Lines[0]);
    }

    [Fact]
    public void Inspectors_are_never_jobs_never_reported_unused_and_mark_what_feeds_them_as_used()
    {
        var e = Fx.NewEditor();
        var math = e.Add(ValueNodes.MathId, ("operation", "add"), ("a", 1.0), ("b", 2.0));
        var inspect = e.Add(InspectorNodes.NumberId);
        var export = e.Add(ClipExport, ("folder", "/tmp"), ("name", "out"));       // so the workflow has an output at all
        e.Link(math, "result", inspect, "value");
        var report = e.Validate();
        Assert.DoesNotContain(report.Items, d => d.Code == "UNUSED_NODE" && (d.NodeId == math.Id || d.NodeId == inspect.Id));
        var result = e.Compile(Fx.Provider(CompileFx.Clip("in.mp4", fps: 25, duration: 10)));
        Assert.DoesNotContain(result.Jobs, j => j.SinkNodeId == inspect.Id);
        Assert.False(Fx.Catalog.Find(InspectorNodes.NumberId)!.IsSink);
        Assert.True(Fx.Catalog.Find(InspectorNodes.NumberId)!.IsValueInspector);
    }

    [Fact]
    public void Inspect_nodes_are_in_the_Analysis_group_and_found_by_search()
    {
        foreach (var id in InspectorNodes.AllIds) Assert.Equal(NodeCategory.Analysis, Fx.Catalog.Find(id)!.Category);
        Assert.Contains("Inspect Time", Fx.Catalog.Search("inspect time").Select(d => d.DisplayName));
        Assert.Contains("Inspect Text", Fx.Catalog.Search("string show").Select(d => d.DisplayName));
    }

    [Fact]
    public void Make_Time_Code_keeps_every_setting_and_socket_it_had_and_asks_for_the_roller_picker()
    {
        var def = (NodeDef)Fx.Catalog.Find(ValueNodes.MakeTimeId)!;
        Assert.Equal("Make Time Code", def.DisplayName);
        Assert.NotNull(def.Roller);
        foreach (var id in new[] { "hours", "minutes", "seconds", "milliseconds", "frames", "fps", "format" }) Assert.NotNull(def.FindSetting(id));
        var inputs = def.GetInputs(SettingsReader.For(new NodeInstance { TypeId = def.TypeId }, def)).Select(p => p.Id).ToList();
        foreach (var id in new[] { "hours", "minutes", "seconds", "milliseconds", "frames", "fps" }) Assert.Contains(id, inputs);
        var e = Fx.NewEditor();
        var n = e.Add(ValueNodes.MakeTimeId, ("hours", 0.0), ("minutes", 1.0), ("seconds", 30.0), ("milliseconds", 500.0));
        var (value, problem) = NodeEditor.Core.Values.ValueGraph.Output(e.Workflow, Fx.Catalog, n.Id, "time");
        Assert.True(problem is null); Assert.Equal(90.5, (double)value!, 6);
    }
}
