using NodeEditor.Core.Graph;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

public class SharedRerouteTests
{
    private static (CanvasViewModel c, NodeViewModel a, NodeViewModel b1, NodeViewModel b2) TwoLines()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0);
        var b1 = c.Add(ClipTrim, 700, -200); var b2 = c.Add(ClipTrim, 700, 300);
        c.Wire(a.Out("clip"), b1.In("clip")); c.Wire(a.Out("clip"), b2.In("clip"));
        return (c, a, b1, b2);
    }

    [Fact]
    public void A_stroke_across_lines_from_one_socket_makes_one_shared_reroute_point()
    {
        var (c, a, _, _) = TwoLines();
        var x = a.Out("clip").X + 40;
        var made = c.AddReroutesAlong(x, -3000, x, 3000);
        Assert.Equal(1, made);
        var lines = c.Workflow.Connections.ToList();
        Assert.All(lines, l => Assert.Single(l.Waypoints));
        Assert.Equal(lines[0].Waypoints[0], lines[1].Waypoints[0]);
        c.Editor.Undo();
        Assert.All(c.Workflow.Connections, l => Assert.Empty(l.Waypoints));
    }

    [Fact]
    public void Moving_and_removing_a_shared_point_affects_every_line_through_it()
    {
        var (c, a, _, _) = TwoLines();
        var x = a.Out("clip").X + 40;
        c.AddReroutesAlong(x, -3000, x, 3000);
        var line = c.Connections.First();
        Assert.Equal(2, c.Editor.LinesSharingWaypoint(line.Id, 0).Count);

        c.BeginWaypointDrag(line, 0);
        c.DragWaypointTo(150, 20); c.DragWaypointTo(200, 40);
        c.EndWaypointDrag();
        Assert.All(c.Workflow.Connections, l => Assert.Equal(c.Workflow.Connections.First().Waypoints[0], l.Waypoints[0]));
        Assert.Equal(200d, c.Workflow.Connections.First().Waypoints[0].X, 0.5);

        c.RemoveWaypoint(line, 0);
        Assert.All(c.Workflow.Connections, l => Assert.Empty(l.Waypoints));
        c.Editor.Undo();                                                          // one undo step brings it back on both
        Assert.All(c.Workflow.Connections, l => Assert.Single(l.Waypoints));
    }

    [Fact]
    public void Letting_a_point_go_next_to_another_point_of_the_same_socket_joins_them()
    {
        var (c, _, _, _) = TwoLines();
        var l1 = c.Connections[0]; var l2 = c.Connections[1];
        c.AddWaypointAt(l1, 0, 300, -100);
        c.AddWaypointAt(l2, 0, 300, 200);
        Assert.Single(c.Editor.LinesSharingWaypoint(l1.Id, 0));
        c.BeginWaypointDrag(l2, 0);
        c.DragWaypointTo(302, -96);
        c.EndWaypointDrag();
        Assert.Equal(2, c.Editor.LinesSharingWaypoint(l1.Id, 0).Count);
        Assert.Equal(l1.Waypoints[0], l2.Waypoints[0]);

        // Far apart: stays separate.
        var (d, _, _, _) = TwoLines();
        var m1 = d.Connections[0]; var m2 = d.Connections[1];
        d.AddWaypointAt(m1, 0, 300, -100); d.AddWaypointAt(m2, 0, 300, 200);
        d.BeginWaypointDrag(m2, 0); d.DragWaypointTo(300, 100); d.EndWaypointDrag();
        Assert.Single(d.Editor.LinesSharingWaypoint(m1.Id, 0));
    }

    [Fact]
    public void A_new_line_can_be_pulled_out_of_a_reroute_point()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var b = c.Add(ClipTrim, 700, 0); var b2 = c.Add(ClipTrim, 700, 400);
        c.Wire(a.Out("clip"), b.In("clip"));
        var line = c.Connections.Single();
        c.AddWaypointAt(line, 0, 300, 120);

        Assert.True(c.BeginConnectionFromWaypoint(line, 0, 300, 120));
        Assert.NotNull(c.Draft!.Via);
        c.UpdateConnection(b2.In("clip").X, b2.In("clip").Y, b2.In("clip"));
        var result = c.CompleteConnection(b2.In("clip"));
        Assert.True(result!.Success);
        Assert.Equal(2, c.Workflow.Connections.Count);
        var made = c.Workflow.Connections.Single(x => x.ToNode == b2.Id);
        Assert.Single(made.Waypoints);
        Assert.Equal(new Waypoint(300, 120), made.Waypoints[0]);
        Assert.Equal(2, c.Editor.LinesSharingWaypoint(line.Id, 0).Count);

        c.Editor.Undo();                                                          // connect + route are one undo step
        Assert.Single(c.Workflow.Connections);

        // Dropped on empty canvas: nothing happens.
        Assert.True(c.BeginConnectionFromWaypoint(line, 0, 300, 120));
        c.CompleteConnection(null);
        Assert.Single(c.Workflow.Connections);
        Assert.Null(c.Draft);
    }
}
