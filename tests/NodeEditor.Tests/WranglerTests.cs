using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;
using NodeEditor.Media;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>Mute, the Viewer, Node Wrangler style linking, delete-and-reconnect, and the Viewer shortcut.</summary>
public class WranglerTests
{
    // ------------------------------------------------------------------ the Viewer node

    [Fact]
    public void The_Viewer_accepts_clips_streams_and_decoded_data_but_not_values_and_is_not_a_job()
    {
        var def = Fx.Catalog.Get(ViewerNode.Id);
        Assert.True(def.IsViewer);
        Assert.False(def.IsSink);
        Assert.Empty(def.GetOutputs(Fx.Catalog.Settings(Fx.Catalog.CreateNode(ViewerNode.Id))));

        var c = Ui.NewCanvas(WorkflowMode.Export);                                                 // Developer mode declares every output
        var viewer = c.Add(ViewerNode.Id, 800, 0);
        var input = c.Add(MediaInput, 0, 0);
        Assert.True(c.Wire(input.Out("clip"), viewer.In("input")).Success);                       // a clip
        Assert.True(c.Wire(input.Out("video"), viewer.In("input")).Success);                      // a combined video stream
        var math = c.Add(ValueNodes.MathId, 0, 300);
        Assert.False(c.Wire(math.Out("result"), viewer.In("input")).Success);                     // numbers are not something to look at
    }

    [Fact]
    public void A_Viewer_counts_as_used_and_says_so_when_empty_or_in_Developer_mode()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var src = e.Add(MediaInput, ("path", "in.mp4"));
        var viewer = e.Add(ViewerNode.Id);
        var media = Fx.Provider(CompileFx.Clip("in.mp4"));
        Assert.Contains(e.Validate(media).Items, d => d.Code == "VIEWER_EMPTY");

        e.Link(src, "clip", viewer, "input");
        var report = e.Validate(media);
        Assert.DoesNotContain(report.Items, d => d.Code == "VIEWER_EMPTY");
        Assert.DoesNotContain(report.Items, d => d.Code == "UNUSED_NODE" && d.NodeId == src.Id);   // the Viewer uses the input

        e.SetMode(WorkflowMode.Export);
        Assert.Contains(e.Validate(media).Items, d => d.Code == "VIEWER_NEEDS_STUDIO");
        Assert.True(e.Compile(media).Success is true or false);                                    // never throws, and a Viewer is not an output
        Assert.Empty(e.Compile(media).Jobs);
    }

    [Fact]
    public void ViewNode_makes_a_Viewer_beside_the_node_plugs_it_in_and_cycles_outputs()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var input = c.Add(MediaInput, 0, 0);
        var shown = new List<Guid>();
        c.ViewerShown += shown.Add;

        var viewer = c.ViewNode(input);
        Assert.NotNull(viewer);
        Assert.True(viewer!.Definition!.IsViewer);
        Assert.True(viewer.X > input.X);                                                           // beside it, to the right
        var wire = Assert.Single(c.Workflow.IncomingTo(viewer.Id, "input"));
        Assert.Equal("clip", wire.FromPort);                                                       // the clip first
        Assert.Equal(new[] { viewer.Id }, shown.ToArray());

        c.ViewNode(input);                                                                         // looking again moves to the next output
        Assert.NotEqual("clip", Assert.Single(c.Workflow.IncomingTo(viewer.Id, "input")).FromPort);
        Assert.Single(c.Nodes, n => n.Definition!.IsViewer);                                       // still one Viewer

        var trim = c.Add(ClipTrim, 400, 0);
        c.ViewNode(trim, trim.Out("clip"));                                                        // another node: the same Viewer is rewired
        Assert.Equal(trim.Id, Assert.Single(c.Workflow.IncomingTo(viewer.Id, "input")).FromNode);
        Assert.Single(c.Nodes, n => n.Definition!.IsViewer);
    }

    [Fact]
    public void Making_and_plugging_a_Viewer_is_one_undo_step()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var input = c.Add(MediaInput, 0, 0);
        var before = c.Nodes.Count;
        c.ViewNode(input);
        Assert.Equal(before + 1, c.Nodes.Count);
        c.Editor.Undo();
        Assert.Equal(before, c.Nodes.Count);
        Assert.Empty(c.Connections);
    }

    // ------------------------------------------------------------------ mute

    private static (WorkflowEditor E, NodeInstance Src, NodeInstance Trim, NodeInstance Export) Chain()
    {
        var e = Fx.NewEditor();
        var src = e.Add(MediaInput, ("path", "in.mp4"));
        var trim = e.Add(ClipTrim, ("start", "2"), ("end", "5"));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(src, "clip", trim, "clip");
        e.Link(trim, "clip", export, "clip");
        return (e, src, trim, export);
    }

    [Fact]
    public void A_muted_node_is_passed_over_when_compiling()
    {
        var media = Fx.Provider(CompileFx.Clip("in.mp4"));
        var (e, _, trim, _) = Chain();
        var withTrim = e.Compile(media).OnlyJob().Joined();

        e.SetMuted(new[] { trim.Id }, true);
        var muted = e.Compile(media).OnlyJob().Joined();
        Assert.NotEqual(withTrim, muted);

        var plain = Fx.NewEditor();
        var s = plain.Add(MediaInput, ("path", "in.mp4"));
        var x = plain.Add(ClipExport, ("path", "out.mp4"));
        plain.Link(s, "clip", x, "clip");
        Assert.Equal(plain.Compile(media).OnlyJob().Joined(), muted);                              // exactly as if the node were not there

        e.SetMuted(new[] { trim.Id }, false);
        Assert.Equal(withTrim, e.Compile(media).OnlyJob().Joined());
    }

    [Fact]
    public void A_muted_node_is_not_validated_and_a_muted_output_writes_nothing()
    {
        var media = Fx.Provider(CompileFx.Clip("in.mp4"));
        var (e, _, trim, export) = Chain();
        e.SetSetting(trim.Id, "start", "banana");                                                  // an invalid setting
        Assert.False(e.Compile(media).Success);
        e.SetMuted(new[] { trim.Id }, true);
        Assert.True(e.Compile(media).Success);

        e.SetMuted(new[] { export.Id }, true);
        Assert.Empty(e.Compile(media).Jobs);
    }

    [Fact]
    public void Muting_is_saved_cloned_copied_and_undoable()
    {
        var (e, _, trim, _) = Chain();
        e.SetMuted(new[] { trim.Id }, true);
        var loaded = WorkflowSerializer.FromJson(WorkflowSerializer.ToJson(e.Workflow));
        Assert.True(loaded.FindNode(trim.Id)!.Muted);
        Assert.True(e.Workflow.FindNode(trim.Id)!.CloneWithNewId().Muted);
        e.Undo();
        Assert.False(e.Workflow.FindNode(trim.Id)!.Muted);
    }

    [Fact]
    public void M_toggles_the_selection_and_invert_selection_flips_it()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var a = c.Add(MediaInput, 0, 0); var b = c.Add(ClipTrim, 300, 0); var d = c.Add(ClipTrim, 600, 0);
        c.SelectNodes(new[] { a.Id, b.Id });
        c.ToggleMuteSelection();
        Assert.True(a.IsMuted && b.IsMuted && !d.IsMuted);
        c.ToggleMuteSelection();
        Assert.False(a.IsMuted || b.IsMuted);

        c.InvertSelection();
        Assert.Equal(new[] { d.Id }, c.SelectedNodes.Select(n => n.Id).ToArray());
    }

    // ------------------------------------------------------------------ linking

    [Fact]
    public void F_links_selected_nodes_left_to_right_in_one_undo_step_and_Shift_F_replaces()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var a = c.Add(MediaInput, 0, 0); var b = c.Add(ClipTrim, 300, 0); var d = c.Add(ClipTrim, 600, 0);
        c.SelectNodes(new[] { d.Id, a.Id, b.Id });                                                 // selection order does not matter, position does
        Assert.Equal(2, c.LinkSelection(false));
        Assert.Equal(2, c.Connections.Count);
        Assert.Equal(a.Id, Assert.Single(c.Workflow.IncomingTo(b.Id, "clip")).FromNode);
        Assert.Equal(b.Id, Assert.Single(c.Workflow.IncomingTo(d.Id, "clip")).FromNode);
        c.Editor.Undo();
        Assert.Empty(c.Connections);

        c.LinkSelection(false);
        Assert.Equal(0, c.LinkSelection(false));                                                   // inputs are taken: nothing more to do
        c.SelectNodes(new[] { a.Id, d.Id });
        Assert.Equal(0, c.LinkSelection(false));
        Assert.Equal(1, c.LinkSelection(true));                                                    // Shift+F rewires the taken input
        Assert.Equal(a.Id, Assert.Single(c.Workflow.IncomingTo(d.Id, "clip")).FromNode);
    }

    [Fact]
    public void Lazy_connect_works_in_either_direction_and_refuses_what_cannot_fit()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var a = c.Add(MediaInput, 0, 0); var b = c.Add(ClipTrim, 300, 0);
        Assert.True(c.LazyConnect(b, a));                                                          // dragged backwards: still a -> b
        Assert.Equal(a.Id, Assert.Single(c.Workflow.IncomingTo(b.Id, "clip")).FromNode);
        Assert.False(c.LazyConnect(a, a));
        var viewerless = c.Add(ValueNodes.MathId, 0, 400);
        Assert.False(c.LazyConnect(viewerless, a));                                                // numbers do not fit a clip input
    }

    [Fact]
    public void Delete_with_reconnect_joins_what_fed_the_node_to_what_it_fed()
    {
        var (e, src, trim, export) = Chain();
        Assert.Equal(1, e.RemoveNodesReconnecting(new[] { trim.Id }));
        Assert.Null(e.Workflow.FindNode(trim.Id));
        var wire = Assert.Single(e.Workflow.IncomingTo(export.Id, "clip"));
        Assert.Equal(src.Id, wire.FromNode);
        e.Undo();                                                                                  // one step brings the node and both wires back
        Assert.NotNull(e.Workflow.FindNode(trim.Id));
        Assert.Equal(trim.Id, Assert.Single(e.Workflow.IncomingTo(export.Id, "clip")).FromNode);

        var plain = Ui.NewCanvas();
        var a = plain.Add(MediaInput, 0, 0); var b = plain.Add(ClipTrim, 300, 0); var x = plain.Add(ClipExport, 600, 0);
        plain.Wire(a.Out("clip"), b.In("clip")); plain.Wire(b.Out("clip"), x.In("clip"));
        plain.SelectNodes(new[] { b.Id });
        plain.DeleteSelectionReconnecting();
        Assert.Equal(2, plain.Nodes.Count);
        Assert.Single(plain.Connections);
    }

    [Fact]
    public void Shift_right_drag_adds_a_reroute_on_every_line_it_crosses()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var b = c.Add(ClipTrim, 700, 0);
        c.Wire(a.Out("clip"), b.In("clip"));
        var line = c.Connections.Single();
        var midX = (a.Out("clip").X + b.In("clip").X) / 2;
        var made = c.AddReroutesAlong(midX, -2000, midX, 2000);
        Assert.Equal(1, made);
        Assert.Single(c.Workflow.Connections.Single().Waypoints);
        c.Editor.Undo();
        Assert.Empty(c.Workflow.Connections.Single().Waypoints);
        Assert.Equal(0, c.AddReroutesAlong(-5000, 5000, -4000, 5000));                             // a stroke crossing nothing
    }

    [Fact]
    public void The_shortcut_list_has_no_empty_lines()
    {
        Assert.NotEmpty(ShortcutCatalog.Groups);
        foreach (var g in ShortcutCatalog.Groups)
            foreach (var s in g.Items) { Assert.True(s.Keys.Length > 0); Assert.True(s.Action.Length > 8); }
    }

    // ------------------------------------------------------------------ dropping a node on a line

    [Fact]
    public void Inserting_a_node_on_a_line_connects_both_sides_in_one_undo_step()
    {
        var e = Fx.NewEditor();
        var src = e.Add(MediaInput, ("path", "in.mp4"));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(src, "clip", export, "clip");
        var trim = e.Add(ClipTrim);
        var line = e.Workflow.Connections.Single();

        Assert.True(e.InsertNodeOnConnection(trim.Id, line.Id, "clip", "clip"));
        Assert.Equal(2, e.Workflow.Connections.Count);
        Assert.Equal(src.Id, Assert.Single(e.Workflow.IncomingTo(trim.Id, "clip")).FromNode);
        Assert.Equal(trim.Id, Assert.Single(e.Workflow.IncomingTo(export.Id, "clip")).FromNode);
        e.Undo();
        Assert.Equal(src.Id, Assert.Single(e.Workflow.IncomingTo(export.Id, "clip")).FromNode);
        Assert.Empty(e.Workflow.IncomingTo(trim.Id, "clip"));
    }

    [Fact]
    public void Inserting_is_refused_and_changes_nothing_when_a_side_does_not_fit()
    {
        var e = Fx.NewEditor();
        var src = e.Add(MediaInput, ("path", "in.mp4"));
        var export = e.Add(ClipExport, ("path", "out.mp4"));
        e.Link(src, "clip", export, "clip");
        var math = e.Add(ValueNodes.MathId);
        var line = e.Workflow.Connections.Single();
        var marks = e.UndoCount;
        Assert.False(e.InsertNodeOnConnection(math.Id, line.Id, "a", "result"));
        Assert.Equal(src.Id, Assert.Single(e.Workflow.IncomingTo(export.Id, "clip")).FromNode);
        Assert.False(e.InsertNodeOnConnection(src.Id, line.Id, "file", "clip"));                    // a node cannot be inserted into its own line
    }

    [Fact]
    public void AddNodeForPlacement_is_a_plain_add_when_nobody_is_listening_and_hands_over_when_someone_is()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var plain = c.AddNodeForPlacement(ClipTrim, 10, 20);
        Assert.Equal((10d, 20d), (plain!.X, plain.Y));
        Assert.Equal(1, c.Nodes.Count);

        NodeViewModel? given = null; var mark = -1;
        c.PlacementRequested += (n, m) => { given = n; mark = m; };
        var before = c.Editor.UndoCount;
        var node = c.AddNodeForPlacement(ClipTrim, 100, 100);
        Assert.Same(node, given);
        Assert.Equal(before, mark);
        c.EndMove();                                                                                // the canvas would do this when the node is put down
        Assert.Equal(before + 1, c.Editor.UndoCount);                                               // adding is one undo step
        c.Editor.Undo();
        Assert.Equal(1, c.Nodes.Count);
    }

    [Fact]
    public void A_lone_node_moved_over_a_line_targets_it_and_EndMove_inserts()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var a = c.Add(MediaInput, 0, 100); var x = c.Add(ClipExport, 900, 100);
        c.Wire(a.Out("clip"), x.In("clip"));
        var trim = c.Add(ClipTrim, 400, 600);
        var mid = c.Connections.Single().Segments[0].At(0.5);

        c.SelectNodes(new[] { trim.Id }); c.BeginMove();
        c.MoveTotal(0, 0, 0);
        Assert.Null(c.InsertTarget);                                                                // far from the line
        c.MoveTotal(mid.Item1 - trim.X, mid.Item2 - trim.Y - 10, 0);
        Assert.NotNull(c.InsertTarget);
        c.EndMove();
        Assert.Null(c.InsertTarget);
        Assert.Equal(2, c.Workflow.Connections.Count);
        Assert.Equal(trim.Id, Assert.Single(c.Workflow.IncomingTo(x.Id, "clip")).FromNode);
        c.Editor.Undo();                                                                            // the move and the insertion are one step
        Assert.Single(c.Workflow.Connections);
    }

    [Fact]
    public void Dropping_a_node_into_a_tight_line_pushes_its_neighbours_apart_and_one_undo_restores_everything()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var a = c.Add(MediaInput, 0, 100); var x = c.Add(ExtendedNodeIds.ClipSpeed, 330, 100);
        var tail = c.Add(ExtendedNodeIds.ClipSpeed, 700, 100);
        c.Wire(a.Out("clip"), x.In("clip")); c.Wire(x.Out("clip"), tail.In("clip"));
        var trim = c.Add(ClipTrim, 400, 600);
        var line = c.Connections.First(l => l.Connection.ToNode == x.Id);
        var mid = line.Segments[0].At(0.5);
        double ax = a.X, xx = x.X, tx = tail.X;

        c.SelectNodes(new[] { trim.Id }); c.BeginMove();
        c.MoveTotal(mid.Item1 - trim.X - trim.Width / 2, mid.Item2 - trim.Y - 10, 0);
        Assert.NotNull(c.InsertTarget);
        c.EndMove();

        Assert.True(x.X >= trim.Right + CanvasViewModel.AutoOffsetGap - 0.5, "the node after it was pushed clear of it");
        Assert.True(tail.X - x.X >= 370 - 0.5, "and everything behind that moved by the same amount");
        Assert.True(a.Right + CanvasViewModel.AutoOffsetGap <= trim.X + 0.5, "the node before it has room too");
        c.Editor.Undo();
        Assert.Equal(new[] { ax, xx, tx }, new[] { a.X, x.X, tail.X });
        Assert.Single(c.Workflow.Connections.Where(k => k.ToNode == x.Id));
    }
}
