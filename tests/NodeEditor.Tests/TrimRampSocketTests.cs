using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Presentation;
using NodeEditor.Core.Graph;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

public class TrimRampSocketTests
{
    [Fact]
    public void The_Value_node_sends_its_number()
    {
        var e = Fx.NewEditor(NodeEditor.Core.Graph.WorkflowMode.Local);
        var v = e.Add(ValueNodes.NumberId, ("value", 0.35));
        var (value, problem) = NodeEditor.Core.Values.ValueGraph.Output(e.Workflow, Fx.Catalog, v.Id, "value");
        Assert.Null(problem);
        Assert.Equal(0.35, Convert.ToDouble(value));
    }

    [Fact]
    public void The_Value_node_is_findable_and_needs_no_consumer_check()
    {
        var def = Fx.Catalog.Find(ValueNodes.NumberId)!;
        Assert.Equal("Value", def.DisplayName);
        Assert.Contains(ValueNodes.NumberId, ValueNodes.AllIds);
        Assert.Contains(Fx.Catalog.Search("number constant"), d => d.TypeId == ValueNodes.NumberId);
    }

    [Fact]
    public void The_ramp_reads_values_that_arrive_by_socket_and_locks_those_markers()
    {
        var c = Ui.NewCanvas();
        var trim = c.Add(ClipTrim, 600, 0);
        c.Editor.SetSetting(trim.Id, "unit", "normalized");
        var value = c.Add(ValueNodes.NumberId, 0, 0);
        c.Editor.SetSetting(value.Id, "value", 0.4);
        c.Wire(value.Out("value"), trim.In("startFraction"));
        var state = c.RampOf(trim);
        Assert.NotNull(state);
        Assert.Equal(0.4, state!.Start, 6);
        Assert.True(state.StartLocked);
        Assert.False(state.EndLocked);
        Assert.True(state.CanDrag);

        c.SetRamp(trim, 0.1, 0.8);                                   // only the free marker is written
        Assert.Equal(0.4, c.RampOf(trim)!.Start, 6);
        Assert.Equal(0.8, c.RampOf(trim)!.End, 6);
        Assert.False(c.Workflow.Nodes.First(n => n.Id == trim.Id).Settings.ContainsKey("startFraction") && Convert.ToDouble(c.Workflow.Nodes.First(n => n.Id == trim.Id).Settings["startFraction"]) == 0.1);
    }
}

public class TrimTimesInTheEditorTests
{
    private static (CanvasViewModel C, NodeViewModel Trim, Presentation.BackgroundMediaInfo Media) Build(NodeEditor.Core.Graph.WorkflowMode mode, bool knownLength)
    {
        var media = new Presentation.BackgroundMediaInfo(null);
        if (knownLength) media.Add(CompileFx.Clip("in.mp4", fps: 25, duration: 40));
        var c = Ui.NewCanvas(mode, media);
        var input = c.Add(MediaInput, 0, 0, ("path", "in.mp4"));
        var trim = c.Add(ClipTrim, 300, 0, ("unit", "normalized"), ("startFraction", 0.25), ("endFraction", 0.75));
        c.Wire(input.Out("clip"), trim.In("clip"));
        return (c, trim, media);
    }

    [Fact]
    public void Trim_start_and_end_time_reach_the_inspection_nodes_in_the_editor()
    {
        var (c, trim, media) = Build(NodeEditor.Core.Graph.WorkflowMode.Local, true);
        var inspect = c.Add(InspectorNodes.TimeId, 700, 0);
        c.Wire(trim.Out("startTime"), inspect.In("value"));
        c.Wire(trim.Out("endTime"), c.Add(InspectorNodes.TimeId, 700, 200).In("value"));
        Assert.Equal(10.0, Convert.ToDouble(c.RuntimeNumbers[(trim.Id, "startTime")]));
        Assert.Equal(30.0, Convert.ToDouble(c.RuntimeNumbers[(trim.Id, "endTime")]));
        var live = new Presentation.LiveAnalysis(c, media, () => null);
        live.RefreshValueInspectors();
        Assert.Equal(Presentation.AnalysisPhase.Ready, inspect.Analysis!.Phase);
        Assert.Contains(inspect.Analysis.Lines, l => l.Contains("10"));
    }

    [Fact]
    public void A_field_fed_by_Trims_time_shows_it_and_a_Math_node_in_between_works()
    {
        var (c, trim, _) = Build(NodeEditor.Core.Graph.WorkflowMode.Local, true);
        var second = c.Add(ClipTrim, 700, 0);
        c.Wire(trim.Out("endTime"), second.In("start"));
        Assert.Equal("30", c.SettingsOf(second.Node).OptionalString("start"));
        var math = c.Add(ValueNodes.MathId, 400, 300, ("operation", "subtract"), ("b", 5.0));
        c.Wire(trim.Out("endTime"), math.In("a"));
        var inspect = c.Add(InspectorNodes.NumberId, 700, 300);
        c.Wire(math.Out("result"), inspect.In("value"));
        new Presentation.LiveAnalysis(c, new Presentation.BackgroundMediaInfo(null), () => null).RefreshValueInspectors();
        Assert.Contains(inspect.Analysis!.Lines, l => l.Contains("25"));
    }

    [Fact]
    public void Typed_times_work_without_knowing_the_length_and_unknowable_ones_stay_empty()
    {
        var (c, trim, _) = Build(NodeEditor.Core.Graph.WorkflowMode.Export, false);
        Assert.False(c.RuntimeNumbers.ContainsKey((trim.Id, "startTime")));        // a fraction of a length nobody knows
        c.Editor.SetSetting(trim.Id, "unit", "time"); c.Editor.SetSetting(trim.Id, "start", "5"); c.Editor.SetSetting(trim.Id, "end", "12.5");
        var inspect = c.Add(InspectorNodes.TimeId, 700, 0);
        c.Wire(trim.Out("endTime"), inspect.In("value"));
        Assert.Equal(12.5, Convert.ToDouble(c.RuntimeNumbers[(trim.Id, "endTime")]));
    }
}

public class SearchFromSocketVariantTests
{
    private static (CanvasViewModel C, NodeSearchViewModel S) Setup()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        c.Templates = new TemplateLibrary(Path.Combine(Path.GetTempPath(), "ffne-" + Guid.NewGuid().ToString("N")));
        return (c, new NodeSearchViewModel(c, new HelpService(Ui.Docs), c.Templates));
    }

    [Theory]
    [InlineData("frames", "video")]
    [InlineData("samples", "audio")]
    public void Trim_is_offered_from_video_frame_and_audio_sample_sockets_and_set_to_fit(string port, string target)
    {
        var (c, s) = Setup();
        var src = c.Add(port == "frames" ? NodeEditor.Core.Library.ExtendedNodeIds.ClipVideo : NodeEditor.Core.Library.ExtendedNodeIds.ClipAudio, 0, 0);
        var from = src.Out(port);
        s.Open(500, 100, from); s.Query = "trim";
        Assert.Contains(s.Results, r => r.Key == ClipTrim);
        s.Query = "trim"; s.SelectedIndex = s.Results.ToList().FindIndex(r => r.Key == ClipTrim);
        var node = s.Accept()!;
        Assert.Equal(target, c.Workflow.FindNode(node.Id)!.Settings["target"]);
        Assert.Single(c.Connections);
        Assert.Equal(port, c.Connections[0].Connection.FromPort);
        Assert.Equal(port, c.Connections[0].Connection.ToPort);
        c.Undo(); c.Undo();                                                   // connect, then add (with its setting) -- two steps
        Assert.Empty(c.Nodes.Where(n => n.TypeId == ClipTrim));
    }

    [Fact]
    public void From_a_clip_socket_Trim_stays_a_clip_trim()
    {
        var (c, s) = Setup();
        var src = c.Add(MediaInput, 0, 0, ("path", "/x/a.mp4"));
        s.Open(500, 100, src.Out("clip")); s.Query = "trim";
        s.SelectedIndex = s.Results.ToList().FindIndex(r => r.Key == ClipTrim);
        var node = s.Accept()!;
        Assert.False(c.Workflow.FindNode(node.Id)!.Settings.ContainsKey("target") && Equals(c.Workflow.FindNode(node.Id)!.Settings["target"], "audio"));
        Assert.Equal("clip", c.Connections[0].Connection.ToPort);
    }

    [Fact]
    public void Dropping_on_a_line_finds_the_version_that_fits_both_ends()
    {
        var def = Fx.Catalog.Find(ClipTrim)!;
        var audio = NodeEditor.Core.Sockets.SocketType.DecodedAudio;
        var fit = NodeEditor.Core.Nodes.PortVariants.FindBetween(def, audio, audio);
        Assert.True(fit.HasValue);
        Assert.Equal("audio", fit!.Value.Variant.Value);
        Assert.Equal("samples", fit.Value.In.Id); Assert.Equal("samples", fit.Value.Out.Id);
    }
}

public class InspectShortcutTests
{
    [Fact]
    public void Ctrl_Shift_click_on_a_number_time_or_text_socket_makes_and_uses_the_matching_Inspect_node()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var number = c.Add(ValueNodes.NumberId, 0, 0, ("value", 4.0));
        var make = c.Add(ValueNodes.MakeTimeId, 0, 200);
        var text = c.Add(ValueNodes.TextId, 0, 400, ("value", "hello"));

        var a = c.ViewNode(number, number.Out("value"))!;
        Assert.Equal(InspectorNodes.NumberId, a.TypeId);
        Assert.Equal(number.Id, c.Workflow.IncomingTo(a.Id, "value").Single().FromNode);

        var b = c.ViewNode(make, make.Outputs.First(p => p.Type.Form == NodeEditor.Core.Sockets.DataForm.Time))!;
        Assert.Equal(InspectorNodes.TimeId, b.TypeId);
        var d = c.ViewNode(text, text.Outputs.First(p => p.Type.Form == NodeEditor.Core.Sockets.DataForm.Text))!;
        Assert.Equal(InspectorNodes.TextId, d.TypeId);

        // the same Inspect node is reused (as the Viewer is) and repointed
        var other = c.Add(ValueNodes.NumberId, 0, 600, ("value", 9.0));
        var again = c.ViewNode(other, other.Out("value"))!;
        Assert.Equal(a.Id, again.Id);
        Assert.Equal(other.Id, c.Workflow.IncomingTo(a.Id, "value").Single().FromNode);
        Assert.Equal(3, c.Nodes.Count(n => n.Definition!.IsValueInspector));
    }

    [Fact]
    public void On_a_node_with_nothing_to_play_the_body_click_inspects_its_value_outputs_in_turn_and_media_nodes_still_go_to_the_Viewer()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var trim = c.Add(ClipTrim, 0, 0);
        var viewed = c.ViewNode(trim)!;                                               // has a clip output: the Viewer, as before
        Assert.True(viewed.Definition!.IsViewer);

        var parts = c.Add(ValueNodes.TimePartsId, 0, 300);
        var first = c.ViewNode(parts)!;
        Assert.True(first.Definition!.IsValueInspector);
        var from1 = c.Workflow.IncomingTo(first.Id, "value").Single().FromPort;
        var second = c.ViewNode(parts)!;
        var from2 = c.Workflow.IncomingTo(second.Id, "value").Single().FromPort;
        Assert.NotEqual(from1, from2);                                                // the next output
        Assert.Contains("Inspecting", c.Status);
    }

    [Fact]
    public void An_Inspect_node_itself_is_only_selected()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var n = c.Add(InspectorNodes.NumberId, 0, 0);
        Assert.Same(n, c.ViewNode(n));
        Assert.Equal(1, c.Nodes.Count);
    }
}
