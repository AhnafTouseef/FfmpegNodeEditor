using NodeEditor.Core.Nodes;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Sockets;

namespace NodeEditor.Presentation;

public sealed partial class CanvasViewModel
{
    // ------------------------------------------------------------------ a new node follows the cursor

    /// <summary>
    /// Raised after a node chosen from a menu has been added: the canvas carries it with the pointer until the next click.
    /// The int is the undo mark from before the node was added, so cancelling can remove it again.
    /// </summary>
    public event Action<NodeViewModel, int>? PlacementRequested;

    /// <summary>
    /// Adds a node and, when a canvas is listening, hands it over to be carried with the cursor until it is put down
    /// (adding, moving and dropping it on a line are then one undo step). Without a listener it is a plain add.
    /// </summary>
    public NodeViewModel? AddNodeForPlacement(string typeId, double x, double y)
    {
        if (PlacementRequested is null) return AddNode(typeId, x, y);
        EndMove();
        var mark = Editor.UndoCount;
        _moveScope = Editor.BeginGroup("Add node");
        var node = AddNode(typeId, x, y);
        if (node is null) { EndMove(); return null; }
        BeginMove();
        PlacementRequested.Invoke(node, mark);
        return node;
    }

    // ------------------------------------------------------------------ dropping a node on a line

    /// <summary>The line a single, unconnected node being moved would be inserted into if it were dropped now.</summary>
    public ConnectionViewModel? InsertTarget { get; private set; }
    private (string In, string Out, PortVariants.Variant Variant)? _insertPorts;

    private void UpdateInsertTarget()
    {
        var before = InsertTarget;
        InsertTarget = null; _insertPorts = null;
        if (_moveOrigin is { Count: 1 } && Nodes.FirstOrDefault(n => _moveOrigin.ContainsKey(n.Id)) is { } node
            && !Workflow.Connections.Any(c => c.FromNode == node.Id || c.ToNode == node.Id) && node.Definition is { IsViewer: false })
        {
            var (x0, y0, x1, y1) = (node.X, node.Y, node.X + node.Width, node.Y + node.Height);
            var (cx, cy) = ((x0 + x1) / 2, (y0 + y1) / 2);
            double best = double.MaxValue;
            foreach (var c in Connections)
            {
                if (c.IsBroken || c.From is null || c.To is null) continue;
                var near = NearestSampleInside(c, x0, y0, x1, y1, cx, cy);
                if (near >= best) continue;
                var ports = FindInsertPorts(node, c);
                if (ports is null) continue;
                best = near; InsertTarget = c; _insertPorts = ports;
            }
        }
        if (!ReferenceEquals(before, InsertTarget)) Invalidate();
    }

    private static double NearestSampleInside(ConnectionViewModel c, double x0, double y0, double x1, double y1, double cx, double cy)
    {
        var best = double.MaxValue;
        foreach (var seg in c.Segments)
            for (var i = 0; i <= 24; i++)
            {
                var (x, y) = seg.At(i / 24.0);
                if (x < x0 || x > x1 || y < y0 || y > y1) continue;
                var d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                if (d < best) best = d;
            }
        return best;
    }

    private static (string In, string Out, PortVariants.Variant Variant)? FindInsertPorts(NodeViewModel node, ConnectionViewModel c)
    {
        var from = c.From!; var to = c.To!;
        var input = node.Inputs.Where(p => p.IsShown && !p.IsDynamicAdd && SocketCompatibility.Check(from.Type, p.Type).IsCompatible)
            .OrderBy(p => p.Type.Equals(from.Type) ? 0 : 1).FirstOrDefault();
        var output = node.Outputs.Where(p => p.IsShown && !p.IsDynamicAdd && SocketCompatibility.Check(p.Type, to.Type).IsCompatible)
            .OrderBy(p => p.Type.Equals(to.Type) ? 0 : 1).FirstOrDefault();
        if (input is not null && output is not null) return (input.Id, output.Id, PortVariants.Variant.Default);
        // A node whose sockets depend on a dropdown (Trim) can still go into this line once it is set to the version that fits.
        if (node.Definition is { } def && PortVariants.FindBetween(def, from.Type, to.Type) is { } fit && !fit.Variant.IsDefault)
            return (fit.In.Id, fit.Out.Id, fit.Variant);
        return null;
    }

    /// <summary>Forget the line a carried node was about to be inserted into (the carry was cancelled).</summary>
    public void CancelInsertTarget() { InsertTarget = null; _insertPorts = null; Invalidate(); }

    /// <summary>
    /// A click on a node's body while a line is being carried: the first socket on that node that the line can join
    /// (an unconnected one first). Null when the click is not on a node or nothing there fits.
    /// </summary>
    public PortViewModel? ConnectTargetOnNode(PortViewModel source, double x, double y)
    {
        if (NodeAt(x, y) is not { } node || node == source.Owner) return null;
        var candidates = (source.IsInput ? node.Outputs : node.Inputs).Where(p => p.IsShown && !p.IsDynamicAdd && Evaluate(source, p).CanConnect).ToList();
        return candidates.FirstOrDefault(p => p.IsInput && !Workflow.IncomingTo(node.Id, p.Id).Any()) ?? candidates.FirstOrDefault();
    }

    private void ApplyInsertTarget()
    {
        var target = InsertTarget; var ports = _insertPorts;
        InsertTarget = null; _insertPorts = null;
        if (target is null || ports is null || _moveOrigin is not { Count: 1 }) return;
        var nodeId = _moveOrigin.Keys.First();
        var (fromId, toId) = (target.Connection.FromNode, target.Connection.ToNode);
        if (!ports.Value.Variant.IsDefault) Editor.SetSetting(nodeId, ports.Value.Variant.SettingId!, ports.Value.Variant.Value);
        if (Editor.InsertNodeOnConnection(nodeId, target.Id, ports.Value.In, ports.Value.Out))
        {
            var pushed = AutoOffsetAround(nodeId, fromId, toId);
            Status = pushed ? "Inserted the node into the line and made room for it." : "Inserted the node into the line.";
        }
    }

    /// <summary>Space kept between a node that was dropped into a line and its neighbours.</summary>
    public const double AutoOffsetGap = 60;

    /// <summary>
    /// Blender's auto-offset: after a node is dropped into a line, whatever is downstream of it is pushed right (and whatever is upstream of
    /// it pushed left) just far enough that the node does not sit on top of its new neighbours. Part of the same undo step as the insert.
    /// Returns true if anything moved.
    /// </summary>
    private bool AutoOffsetAround(Guid insertedId, Guid fromId, Guid toId)
    {
        var inserted = Nodes.FirstOrDefault(n => n.Id == insertedId);
        var next = Nodes.FirstOrDefault(n => n.Id == toId);
        var previous = Nodes.FirstOrDefault(n => n.Id == fromId);
        if (inserted is null) return false;
        var moved = false;

        HashSet<Guid> Reach(Guid start, bool downstream)
        {
            var seen = new HashSet<Guid> { start };
            var queue = new Queue<Guid>(); queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                foreach (var c in Workflow.Connections)
                {
                    var (here, there) = downstream ? (c.FromNode, c.ToNode) : (c.ToNode, c.FromNode);
                    if (here != id || there == insertedId || !seen.Add(there)) continue;
                    queue.Enqueue(there);
                }
            }
            return seen;
        }

        var downSet = next is null ? new HashSet<Guid>() : Reach(toId, true);
        if (next is not null)
        {
            var push = inserted.Right + AutoOffsetGap - next.X;
            if (push > 0.5) { Editor.MoveNodes(downSet, push, 0); moved = true; }
        }
        if (previous is not null)
        {
            var push = previous.Right + AutoOffsetGap - inserted.X;
            if (push > 0.5) { Editor.MoveNodes(Reach(fromId, false).Where(id => !downSet.Contains(id)).ToList(), -push, 0); moved = true; }
        }
        return moved;
    }
}
