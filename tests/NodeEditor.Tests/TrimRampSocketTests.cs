using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Presentation;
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
