using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

public class WaypointTests
{
    private static (WorkflowEditor E, NodeInstance A, NodeInstance B, Connection C) Pair()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput, ("path", "/x/a.mp4"));
        var b = e.Add(ClipTrim);
        var c = e.Link(a, "clip", b, "clip");
        return (e, a, b, c);
    }

    [Fact]
    public void Reroute_points_can_be_added_moved_removed_and_undone()
    {
        var (e, _, _, c) = Pair();
        e.AddWaypoint(c.Id, 0, 100, 50);
        e.AddWaypoint(c.Id, 1, 200, 90);
        Assert.Equal(2, c.Waypoints.Count);
        e.MoveWaypoint(c.Id, 0, 120, 60);
        Assert.Equal(new Waypoint(120, 60), c.Waypoints[0]);
        e.RemoveWaypoint(c.Id, 0);
        Assert.Equal(new Waypoint(200, 90), c.Waypoints[0]);
        e.Undo(); Assert.Equal(2, c.Waypoints.Count);
        e.Undo(); Assert.Equal(new Waypoint(100, 50), c.Waypoints[0]);
        e.Undo(); e.Undo(); Assert.Empty(c.Waypoints);
        e.Redo(); Assert.Single(c.Waypoints);
    }

    [Fact]
    public void Reroute_points_do_not_change_what_the_graph_compiles_to()
    {
        var (e, a, b, c) = Pair();
        var export = e.Add(ClipExport, ("path", "/x/out.mp4"));
        e.Link(b, "clip", export, "clip");
        var before = e.Compile();
        e.AddWaypoint(c.Id, 0, 10, 10);
        var after = e.Compile();
        Assert.Equal(before.Success, after.Success);
        Assert.Equal(string.Join(" ", before.Jobs.Select(j => j.ToCommandLine())), string.Join(" ", after.Jobs.Select(j => j.ToCommandLine())));
    }

    [Fact]
    public void Reroute_points_are_saved_and_loaded()
    {
        var (e, _, _, c) = Pair();
        e.AddWaypoint(c.Id, 0, 111.5, 22);
        var loaded = WorkflowSerializer.FromJson(WorkflowSerializer.ToJson(e.Workflow));
        Assert.Equal(new Waypoint(111.5, 22), Assert.Single(loaded.Connections).Waypoints[0]);
    }

    [Fact]
    public void Moving_both_ends_carries_the_reroute_points_along_and_one_end_does_not()
    {
        var (e, a, b, c) = Pair();
        e.AddWaypoint(c.Id, 0, 100, 100);
        e.MoveNodes(new[] { a.Id, b.Id }, 30, 10);
        Assert.Equal(new Waypoint(130, 110), c.Waypoints[0]);
        e.MoveNodes(new[] { a.Id }, 500, 0);
        Assert.Equal(new Waypoint(130, 110), c.Waypoints[0]);
        e.Undo(); e.Undo();
        Assert.Equal(new Waypoint(100, 100), c.Waypoints[0]);
    }

    [Fact]
    public void Duplicating_a_connected_pair_copies_the_reroute_points()
    {
        var (e, a, b, c) = Pair();
        e.AddWaypoint(c.Id, 0, 100, 100);
        e.Duplicate(new[] { a.Id, b.Id }, 50, 60);
        var copy = e.Workflow.Connections.Single(x => x.Id != c.Id);
        Assert.Equal(new Waypoint(150, 160), copy.Waypoints[0]);
    }

    [Fact]
    public void Disconnect_and_undo_keeps_the_reroute_points()
    {
        var (e, _, _, c) = Pair();
        e.AddWaypoint(c.Id, 0, 5, 5);
        e.Disconnect(c.Id);
        e.Undo();
        Assert.Equal(new Waypoint(5, 5), e.Workflow.Connections.Single().Waypoints[0]);
    }
}

public class FrameTests
{
    [Fact]
    public void Frames_are_added_edited_removed_and_undone()
    {
        var e = Fx.NewEditor();
        var f = e.AddFrame("Intro", 0, 0, 300, 200, "green");
        e.SetFrameTitle(f.Id, "Opening"); e.SetFrameColor(f.Id, "purple"); e.ResizeFrame(f.Id, 500, 350);
        Assert.Equal(("Opening", "purple", 500d, 350d), (f.Title, f.Color, f.Width, f.Height));
        e.SetFrameColor(f.Id, "not-a-colour");
        Assert.Equal("blue", f.Color);
        e.RemoveFrame(f.Id); Assert.Empty(e.Workflow.Frames);
        e.Undo(); Assert.Single(e.Workflow.Frames);
        e.Undo(); e.Undo(); e.Undo(); e.Undo();
        Assert.Equal(("Intro", "green"), (f.Title, f.Color));
        e.Undo(); Assert.Empty(e.Workflow.Frames);
    }

    [Fact]
    public void Moving_a_frame_moves_the_nodes_inside_it_as_one_undo_step()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput); var b = e.Add(ClipTrim);
        e.MoveNodes(new[] { a.Id }, 20, 20); e.MoveNodes(new[] { b.Id }, 300, 20);
        var f = e.AddFrame("G", 0, 0, 600, 300);
        e.MoveFrame(f.Id, 100, 50, new[] { a.Id, b.Id });
        Assert.Equal((100d, 50d, 120d, 70d, 400d, 70d), (f.X, f.Y, a.X, a.Y, b.X, b.Y));
        e.Undo();
        Assert.Equal((0d, 0d, 20d, 20d, 300d, 20d), (f.X, f.Y, a.X, a.Y, b.X, b.Y));
    }

    [Fact]
    public void Frames_survive_saving_and_loading()
    {
        var e = Fx.NewEditor();
        e.AddFrame("Colour work", 10, 20, 330, 220, "orange");
        var loaded = WorkflowSerializer.FromJson(WorkflowSerializer.ToJson(e.Workflow));
        var f = Assert.Single(loaded.Frames);
        Assert.Equal(("Colour work", "orange", 10d, 20d, 330d, 220d), (f.Title, f.Color, f.X, f.Y, f.Width, f.Height));
    }

    [Fact]
    public void Files_from_before_frames_existed_still_load()
    {
        var json = "{\"schema\":1,\"name\":\"old\",\"target\":{\"mode\":\"local\"},\"nodes\":[],\"connections\":[]}";
        Assert.Empty(WorkflowSerializer.FromJson(json).Frames);
    }
}

public class SnippetTests
{
    [Fact]
    public void A_group_can_be_extracted_and_inserted_elsewhere_with_new_ids()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput, ("path", "/x/a.mp4")); var t = e.Add(ClipTrim, ("start", "2"));
        var line = e.Link(a, "clip", t, "clip");
        e.AddWaypoint(line.Id, 0, 150, 150);
        var snippet = Snippets.Extract(e.Workflow, new[] { a.Id, t.Id }, "My group");

        var json = Snippets.ToJson(snippet);
        var loaded = Snippets.FromJson(json);
        var made = e.InsertSnippet(loaded, 1000, 500);

        Assert.Equal(2, made.Count);
        Assert.Equal(4, e.Workflow.Nodes.Count);
        Assert.DoesNotContain(made, n => n.Id == a.Id || n.Id == t.Id);
        Assert.Equal(2, e.Workflow.Connections.Count);
        Assert.Equal(1000d, made.Min(n => n.X)); Assert.Equal(500d, made.Min(n => n.Y));
        Assert.Equal("2", made.First(n => n.TypeId == ClipTrim).Settings["start"]?.ToString());
        Assert.Single(e.Workflow.Connections.First(c => c.Id != line.Id).Waypoints);
        e.Undo();
        Assert.Equal(2, e.Workflow.Nodes.Count);
        Assert.Single(e.Workflow.Connections);
    }

    [Fact]
    public void Connections_to_nodes_outside_the_selection_are_left_behind()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput); var t = e.Add(ClipTrim); var x = e.Add(ClipExport, ("path", "/x/o.mp4"));
        e.Link(a, "clip", t, "clip"); e.Link(t, "clip", x, "clip");
        var snippet = Snippets.Extract(e.Workflow, new[] { t.Id, x.Id });
        Assert.Equal(2, snippet.Nodes.Count);
        Assert.Single(snippet.Connections);
    }

    [Fact]
    public void A_frame_made_of_the_selection_comes_along_but_a_partial_one_does_not()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput); var t = e.Add(ClipTrim);
        e.MoveNodes(new[] { a.Id }, 10, 10); e.MoveNodes(new[] { t.Id }, 700, 10);
        e.AddFrame("Whole", 0, 0, 300, 200);
        e.AddFrame("Mixed", 0, 0, 900, 300);
        var snippet = Snippets.Extract(e.Workflow, new[] { a.Id });
        Assert.Equal("Whole", Assert.Single(snippet.Frames).Title);
    }

    [Fact]
    public void Built_in_templates_are_valid_graphs_whose_connections_all_hold()
    {
        var catalog = NodeCatalog.CreateStandard();
        foreach (var template in BuiltInTemplates.All())
        {
            Assert.NotEmpty(template.Workflow.Nodes);
            var e = new WorkflowEditor(new Workflow(), catalog);
            e.InsertSnippet(template.Workflow, 0, 0);
            Assert.Equal(template.Workflow.Connections.Count, e.Workflow.Connections.Count);
            foreach (var c in e.Workflow.Connections)
            {
                var check = new WorkflowEditor(new Workflow(), catalog);
                var from = e.Workflow.FindNode(c.FromNode)!; var to = e.Workflow.FindNode(c.ToNode)!;
                var f = check.Workflow.AddNode(new NodeInstance { Id = from.Id, TypeId = from.TypeId });
                var t = check.Workflow.AddNode(new NodeInstance { Id = to.Id, TypeId = to.TypeId });
                Assert.True(check.CanConnect(f.Id, c.FromPort, t.Id, c.ToPort).Success, $"{template.Name}: {from.TypeId}.{c.FromPort} -> {to.TypeId}.{c.ToPort}");
            }
        }
    }
}

public class BridgeTests
{
    [Fact]
    public void Dropping_a_clip_on_a_frames_input_inserts_the_bridge_in_one_undo_step()
    {
        var e = Fx.NewEditor();
        var photo = e.Add(ImageInput, ("path", "/x/logo.png"));
        var blur = e.Add(VideoBlur);
        var direct = e.CanConnect(photo.Id, "clip", blur.Id, "frames");
        Assert.False(direct.Success);

        var result = e.TryConnectWithBridge(photo.Id, "clip", blur.Id, "frames", out var bridge);
        Assert.True(result.Success);
        Assert.Equal(ClipVideo, bridge!.TypeId);
        Assert.Equal(3, e.Workflow.Nodes.Count);
        Assert.Equal(2, e.Workflow.Connections.Count);

        e.Undo();
        Assert.Equal(2, e.Workflow.Nodes.Count);
        Assert.Empty(e.Workflow.Connections);
    }

    [Fact]
    public void Frames_dropped_on_a_clip_input_get_a_bridge_too()
    {
        var e = Fx.NewEditor();
        var src = e.Add(MediaInput, ("path", "/x/a.mp4"));
        var frames = e.Add(ClipVideo); e.Link(src, "clip", frames, "clip");
        var export = e.Add(ClipExport, ("path", "/x/o.mp4"));
        var result = e.TryConnectWithBridge(frames.Id, "frames", export.Id, "clip", out var bridge);
        Assert.True(result.Success, result.Problem?.Message);
        Assert.Equal(ClipCompose, bridge!.TypeId);
    }

    [Fact]
    public void Nothing_is_added_when_no_bridge_can_help()
    {
        var e = Fx.NewEditor();
        var tone = e.Add(ToneSource);
        var blur = e.Add(VideoBlur);
        var result = e.TryConnectWithBridge(tone.Id, "samples", blur.Id, "frames", out var bridge);
        Assert.False(result.Success);
        Assert.Null(bridge);
        Assert.Equal(2, e.Workflow.Nodes.Count);
        Assert.False(e.CanUndo && e.NextUndoName!.StartsWith("Connect through"));
    }

    [Fact]
    public void A_compatible_pair_connects_directly_without_a_bridge()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput, ("path", "/x/a.mp4")); var t = e.Add(ClipTrim);
        var result = e.TryConnectWithBridge(a.Id, "clip", t.Id, "clip", out var bridge);
        Assert.True(result.Success); Assert.Null(bridge);
        Assert.Equal(2, e.Workflow.Nodes.Count);
    }
}

public class ArrangeTests
{
    [Fact]
    public void Arranging_nodes_is_one_undo_step()
    {
        var e = Fx.NewEditor();
        var a = e.Add(MediaInput); var b = e.Add(ClipTrim);
        e.ArrangeNodes("Align", new Dictionary<Guid, (double, double)> { [a.Id] = (10, 20), [b.Id] = (10, 90) });
        Assert.Equal((10d, 20d, 10d, 90d), (a.X, a.Y, b.X, b.Y));
        e.Undo();
        Assert.Equal((0d, 0d, 0d, 0d), (a.X, a.Y, b.X, b.Y));
    }
}
