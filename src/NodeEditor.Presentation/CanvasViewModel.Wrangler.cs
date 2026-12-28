using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;

namespace NodeEditor.Presentation;

/// <summary>Blender and Node Wrangler style operations: mute, link the selection, lazy connect, reroutes along a stroke, the Viewer.</summary>
public sealed partial class CanvasViewModel
{
    // ------------------------------------------------------------------ mute

    /// <summary>Mutes the selected nodes, or un-mutes them when all are already muted (Blender's M).</summary>
    public void ToggleMuteSelection()
    {
        var sel = SelectedNodes;
        if (sel.Count == 0) return;
        var mute = sel.Any(n => !n.IsMuted);
        Editor.SetMuted(sel.Select(n => n.Id), mute);
        Status = mute ? "Muted: the node is passed over and its input comes out unchanged." : "Unmuted.";
    }

    public void InvertSelection()
    {
        var keep = Nodes.Where(n => !_selected.Contains(n.Id)).Select(n => n.Id).ToList();
        SelectNodes(keep);
    }

    // ------------------------------------------------------------------ linking

    /// <summary>
    /// Node Wrangler's "Make Links" (F): joins the selected nodes from left to right, each to the next, using the first output that fits
    /// a free input. With <paramref name="replace"/> (Shift+F) an input that already has a wire is rewired. One undo step.
    /// </summary>
    public int LinkSelection(bool replace)
    {
        var ordered = SelectedNodes.OrderBy(n => n.X).ThenBy(n => n.Y).ToList();
        if (ordered.Count < 2) { Status = "Select two or more nodes to link them."; return 0; }
        var made = 0;
        using (Editor.BeginGroup(replace ? "Link nodes (replace)" : "Link nodes"))
            for (var i = 0; i + 1 < ordered.Count; i++)
                if (Editor.LinkNodes(ordered[i].Id, ordered[i + 1].Id, replace) is not null) made++;
        Status = made == 0 ? "Nothing to link: no output of one node fits a free input of the next." : made == 1 ? "Linked 1 pair of nodes." : $"Linked {made} pairs of nodes.";
        return made;
    }

    /// <summary>Alt + right-drag from one node to another: joins them with the first output that fits (Node Wrangler's lazy connect).</summary>
    public bool LazyConnect(NodeViewModel from, NodeViewModel to, bool replace = false)
    {
        if (ReferenceEquals(from, to)) return false;
        var link = Editor.LinkNodes(from.Id, to.Id, replace);
        if (link is null)
        {
            // The stroke may have run the other way round.
            link = Editor.LinkNodes(to.Id, from.Id, replace);
            if (link is null) { Status = $"No output of {from.Title} fits a free input of {to.Title}."; return false; }
        }
        Status = "Connected.";
        return true;
    }

    /// <summary>Ctrl+X: deletes the selection and rejoins what fed each node to what it fed.</summary>
    public void DeleteSelectionReconnecting()
    {
        if (_selected.Count == 0) return;
        var joined = Editor.RemoveNodesReconnecting(_selected.ToList());
        Status = joined == 0 ? "Deleted." : joined == 1 ? "Deleted and rejoined 1 connection." : $"Deleted and rejoined {joined} connections.";
    }

    /// <summary>Alt + drag: lifts the selected nodes out of their connections (what fed a node is rejoined to what it fed). Returns the lines cut.</summary>
    public int DetachSelection()
    {
        if (_selected.Count == 0) return 0;
        var cut = Editor.DetachNodes(_selected.ToList());
        if (cut > 0) Status = cut == 1 ? "Detached: cut 1 connection." : $"Detached: cut {cut} connections.";
        return cut;
    }

    // ------------------------------------------------------------------ reroutes along a stroke

    /// <summary>
    /// Shift + right-drag: puts a reroute point on every line the stroke crosses, at the crossing, as one undo step. Returns how many.
    /// </summary>
    public int AddReroutesAlong(double x1, double y1, double x2, double y2) => AddReroutesAlong(new[] { (x1, y1), (x2, y2) });

    /// <summary>Puts a reroute point on every line the stroke (a line that follows the mouse) crosses.</summary>
    public int AddReroutesAlong(IReadOnlyList<(double X, double Y)> path)
    {
        var found = new List<(ConnectionViewModel Line, int Segment, double X, double Y)>();
        foreach (var c in Connections)
        {
            if (c.IsBroken) continue;
            var done = false;
            for (var s = 0; s < c.Segments.Count && !done; s++)
            {
                var seg = c.Segments[s];
                double px = seg.X1, py = seg.Y1;
                for (var i = 1; i <= 24; i++)
                {
                    var (qx, qy) = seg.At(i / 24.0);
                    if (PathCrosses(path, px, py, qx, qy)) { found.Add((c, s, (px + qx) / 2, (py + qy) / 2)); done = true; break; }
                    px = qx; py = qy;
                }
            }
        }
        if (found.Count == 0) return 0;
        // Several lines out of the same socket crossed at their first stretch get ONE reroute point between them (placed on the first of them),
        // so the wires leave the socket together, meet there and fan out from it.
        var made = 0;
        using (Editor.BeginGroup(found.Count == 1 ? "Add reroute point" : "Add reroute points"))
        {
            var groups = found.GroupBy(f => (f.Line.Connection.FromNode, f.Line.Connection.FromPort));
            foreach (var group in groups)
            {
                var firstStretch = group.Where(f => f.Segment == 0 && f.Line.Waypoints.Count == 0).ToList();
                if (firstStretch.Count > 1)
                {
                    var anchor = firstStretch[0];
                    foreach (var f in firstStretch) Editor.AddWaypoint(f.Line.Id, 0, anchor.X, anchor.Y);
                    made++;
                }
                foreach (var f in group.Where(f => firstStretch.Count <= 1 || !firstStretch.Contains(f)))
                { Editor.AddWaypoint(f.Line.Id, f.Segment, f.X, f.Y); made++; }
            }
        }
        Status = made == 1 ? "Added 1 reroute point." : $"Added {made} reroute points.";
        return made;
    }

    // ------------------------------------------------------------------ the Viewer

    private Guid? _activeViewer;

    /// <summary>The Viewer that "view this node" reuses: the one used last, otherwise the first on the canvas.</summary>
    public NodeViewModel? ActiveViewer =>
        Nodes.FirstOrDefault(n => n.Id == _activeViewer && n.Definition?.IsViewer == true)
        ?? Nodes.FirstOrDefault(n => n.Definition?.IsViewer == true);

    /// <summary>Asks the shell to show a Viewer in the Preview tab.</summary>
    public event Action<Guid>? ViewerShown;

    /// <summary>The output a Viewer should look at for this node: the picture-and-sound clip first, then frames, samples and streams.</summary>
    private PortViewModel? ViewablePort(NodeViewModel node, PortViewModel? preferred, Guid? viewer)
    {
        if (preferred is { IsInput: false } p && SocketCompatibility.Check(p.Type, SocketType.Anything).IsCompatible) return p;
        var candidates = node.Outputs.Where(o => !o.IsDynamicAdd && SocketCompatibility.Check(o.Type, SocketType.Anything).IsCompatible)
            .OrderBy(o => o.Type.Form switch { DataForm.Clip => 0, DataForm.Decoded => 1, _ => 2 }).ThenBy(o => o.Index).ToList();
        if (candidates.Count == 0) return null;
        // Looking at the same node again moves on to its next output, as Node Wrangler does.
        if (viewer is { } v)
        {
            var current = Workflow.IncomingTo(v, "input").FirstOrDefault(c => c.FromNode == node.Id);
            if (current is not null)
            {
                var at = candidates.FindIndex(o => o.Id == current.FromPort);
                if (at >= 0) return candidates[(at + 1) % candidates.Count];
            }
        }
        return candidates[0];
    }

    /// <summary>A spot to the right of a node where a box of this size overlaps nothing, searching downward then upward.</summary>
    private (double X, double Y) FreeSpaceBeside(NodeViewModel node, double width, double height)
    {
        var x = node.Right + 60;
        bool Free(double y) => !Nodes.Any(n => n.X < x + width + 20 && n.Right > x - 20 && n.Y < y + height + 20 && n.Bottom > y - 20);
        for (var step = 0; step < 14; step++)
        {
            var down = node.Y + step * 70;
            if (Free(down)) return (x, down);
            var up = node.Y - step * 70;
            if (step > 0 && Free(up)) return (x, up);
        }
        return (x, node.Y);
    }

    /// <summary>
    /// Ctrl+Shift+click (Node Wrangler's Preview Node): plugs the node (or the socket that was clicked) into a Viewer, making one beside
    /// the node if there is none, and shows it in the Preview tab. Returns the Viewer, or null when the node has nothing to look at.
    /// </summary>
    public NodeViewModel? ViewNode(NodeViewModel node, PortViewModel? port = null)
    {
        if (node.Definition is null) return null;
        if (node.Definition.IsViewer) { _activeViewer = node.Id; Select(node); ViewerShown?.Invoke(node.Id); return node; }

        if (node.Definition.IsValueInspector) { Select(node); return node; }
        // A number, time or text socket has nothing to play: the same shortcut plugs it into the matching Inspect node instead.
        if (port is { IsInput: false } valuePort && InspectorFor(valuePort.Type) is not null) return InspectValue(node, valuePort);

        var viewer = ActiveViewer;
        var target = ViewablePort(node, port, viewer?.Id);
        if (target is null)
        {
            if (InspectValue(node, null) is { } inspected) return inspected;
            Status = $"{node.Title} has no picture, sound or value output to look at."; return null;
        }

        using (Editor.BeginGroup("View node"))
        {
            if (viewer is null)
            {
                var (vx, vy) = FreeSpaceBeside(node, 230, 130); var created = Editor.AddNode(ViewerNode.Id, vx, vy);
                viewer = Nodes.FirstOrDefault(n => n.Id == created.Id);
                if (viewer is null) { Refresh(); viewer = Nodes.FirstOrDefault(n => n.Id == created.Id); }
            }
            if (viewer is null) return null;
            foreach (var old in Workflow.IncomingTo(viewer.Id, "input").ToList()) Editor.Disconnect(old.Id);
            var result = Editor.TryConnect(node.Id, target.Id, viewer.Id, "input");
            if (!result.Success) { Status = result.Problem?.Message ?? "That cannot be viewed."; return null; }
        }
        _activeViewer = viewer.Id;
        Select(Nodes.First(n => n.Id == viewer.Id));
        Status = $"Viewing {node.Title}: {target.Name}.";
        ViewerShown?.Invoke(viewer.Id);
        return Nodes.FirstOrDefault(n => n.Id == viewer.Id);
    }

    // ------------------------------------------------------------------ the Inspect nodes (a Viewer for numbers, times and text)

    private readonly Dictionary<string, Guid> _activeInspectors = new();

    /// <summary>The Inspect node that shows a socket of this type, or null when the type is not a plain value.</summary>
    private static string? InspectorFor(SocketType type) => type.Form switch
    {
        DataForm.Number => InspectorNodes.NumberId,
        DataForm.Time => InspectorNodes.TimeId,
        DataForm.Text => InspectorNodes.TextId,
        _ => null,
    };

    private NodeViewModel? InspectorOf(string typeId) =>
        (_activeInspectors.TryGetValue(typeId, out var id) ? Nodes.FirstOrDefault(n => n.Id == id && n.TypeId == typeId) : null)
        ?? Nodes.FirstOrDefault(n => n.TypeId == typeId);

    /// <summary>
    /// Ctrl+Shift+click on a number, time or text socket (or on a node that has such outputs and nothing to play): plugs it into the Inspect Number,
    /// Inspect Time or Inspect Text node that fits, made beside the node if there is none, so its value shows at once. Like the Viewer, the node used
    /// last is reused, and clicking the same node again moves on to its next value output.
    /// </summary>
    private NodeViewModel? InspectValue(NodeViewModel node, PortViewModel? port)
    {
        var candidates = node.Outputs.Where(o => !o.IsDynamicAdd && InspectorFor(o.Type) is not null).OrderBy(o => o.Index).ToList();
        var target = port;
        if (target is null)
        {
            if (candidates.Count == 0) return null;
            target = candidates[0];
            var shown = _activeInspectors.Values.SelectMany(id => Workflow.IncomingTo(id, "value")).FirstOrDefault(c => c.FromNode == node.Id);
            if (shown is not null)
            {
                var at = candidates.FindIndex(o => o.Id == shown.FromPort);
                if (at >= 0) target = candidates[(at + 1) % candidates.Count];
            }
        }
        var typeId = InspectorFor(target.Type)!;
        var inspector = InspectorOf(typeId);
        using (Editor.BeginGroup("Inspect value"))
        {
            if (inspector is null)
            {
                var (ix, iy) = FreeSpaceBeside(node, 230, 130); var created = Editor.AddNode(typeId, ix, iy);
                inspector = Nodes.FirstOrDefault(n => n.Id == created.Id);
                if (inspector is null) { Refresh(); inspector = Nodes.FirstOrDefault(n => n.Id == created.Id); }
            }
            if (inspector is null) return null;
            foreach (var old in Workflow.IncomingTo(inspector.Id, "value").ToList()) Editor.Disconnect(old.Id);
            var result = Editor.TryConnect(node.Id, target.Id, inspector.Id, "value");
            if (!result.Success) { Status = result.Problem?.Message ?? "That cannot be inspected."; return null; }
        }
        _activeInspectors[typeId] = inspector.Id;
        Select(Nodes.First(n => n.Id == inspector.Id));
        Status = $"Inspecting {node.Title}: {target.Name}.";
        return Nodes.FirstOrDefault(n => n.Id == inspector.Id);
    }
}
