using NodeEditor.Core.Graph;

namespace NodeEditor.Presentation;

/// <summary>Blender-style behaviour: collapsing nodes, frames that wrap their nodes, picking a connection up by its input, cutting lines.</summary>
public sealed partial class CanvasViewModel
{
    // ------------------------------------------------------------------ collapsing

    /// <summary>
    /// Collapses the selected nodes, or expands them when all of them are already collapsed (like Blender's H).
    /// A collapsed node shows its title and only the sockets that have a connection.
    /// </summary>
    public void ToggleCollapseSelection()
    {
        var sel = SelectedNodes;
        if (sel.Count == 0) return;
        Editor.SetCollapsed(sel.Select(n => n.Id), collapsed: sel.Any(n => !n.Collapsed));
    }

    public void ToggleCollapse(NodeViewModel node) => Editor.SetCollapsed(new[] { node.Id }, !node.Collapsed);

    public const double ViewerButtonWidth = 70, ViewerButtonHeight = 18;

    /// <summary>Where a Viewer's Preview button sits (in its title bar, left of the warning badge when there is one).</summary>
    public static (double X, double Y, double W, double H) ViewerButtonRect(NodeViewModel n)
    {
        var right = n.Right - (n.Severity is NodeEditor.Core.Validation.Severity.Error or NodeEditor.Core.Validation.Severity.Warning ? 28 : 8);
        return (right - ViewerButtonWidth, n.Y + (NodeLayout.HeaderHeight - ViewerButtonHeight) / 2, ViewerButtonWidth, ViewerButtonHeight);
    }

    /// <summary>The Viewer whose Preview button is under the point.</summary>
    public NodeViewModel? ViewerButtonAt(double x, double y)
    {
        var n = NodeAt(x, y);
        if (n?.Definition?.IsViewer != true) return null;
        var r = ViewerButtonRect(n);
        return x >= r.X && x <= r.X + r.W && y >= r.Y && y <= r.Y + r.H ? n : null;
    }

    /// <summary>The node whose collapse arrow (left end of the title bar) is under the point.</summary>
    public NodeViewModel? CollapseArrowAt(double x, double y)
    {
        var n = NodeAt(x, y);
        return n is not null && x >= n.X + 3 && x <= n.X + NodeLayout.ArrowWidth + 3 && y >= n.Y + 2 && y <= n.Y + NodeLayout.HeaderHeight - 2 ? n : null;
    }

    // ------------------------------------------------------------------ frames wrap their nodes

    private Dictionary<Guid, (double X, double Y, double W, double H)> _moveFrameRects = new();

    private void CaptureFrameRects()
    {
        _moveFrameRects = Workflow.Frames.ToDictionary(f => f.Id, f => (f.X, f.Y, f.Width, f.Height));
    }

    // A member never leaves its frame just because it is dragged (or dragged fast): the frame grows to keep it. Taking a node out is
    // explicit: Alt+P or "Take out of its frame".
    private bool IsLeavingItsFrame(FrameBox frame, NodeInstance node) => false;

    /// <summary>
    /// Fits every frame that has members to the bounding box of those nodes plus padding. A member being dragged out of its frame
    /// is ignored while it is dragged, so the frame shrinks behind it instead of following it. Derived layout: not an undo step.
    /// </summary>
    private void RefitFrames()
    {
        foreach (var f in Workflow.Frames)
        {
            if (f.Members.Count == 0) continue;
            var boxes = new List<(double L, double T, double R, double B)>();
            foreach (var id in f.Members)
            {
                var vm = Nodes.FirstOrDefault(n => n.Id == id);
                if (vm is null || IsLeavingItsFrame(f, vm.Node)) continue;
                boxes.Add((vm.X, vm.Y, vm.Right, vm.Bottom));
            }
            if (boxes.Count == 0) continue;
            double l = boxes.Min(b => b.L) - FrameViewModel.Padding, t = boxes.Min(b => b.T) - FrameViewModel.TitleHeight - FrameViewModel.Padding;
            double r = boxes.Max(b => b.R) + FrameViewModel.Padding, bt = boxes.Max(b => b.B) + FrameViewModel.Padding;
            f.X = l; f.Y = t; f.Width = r - l; f.Height = bt - t;
        }
    }

    /// <summary>
    /// When a drag or carry of nodes ends: a node that is not in a frame yet and whose centre is over one becomes a member of it.
    /// Nodes that are already members stay members. Part of the move's undo step.
    /// </summary>
    private void AssignFrameMembership()
    {
        if (Workflow.Frames.Count == 0 || _selected.Count == 0 || _moveOrigin is null) return;
        if (!Nodes.Any(n => _moveOrigin.TryGetValue(n.Id, out var o) && (Math.Abs(o.X - n.X) > 0.01 || Math.Abs(o.Y - n.Y) > 0.01))) return;   // only a real move changes membership
        foreach (var id in _selected.ToList())
        {
            var node = Nodes.FirstOrDefault(n => n.Id == id);
            if (node is null) continue;
            double cx = node.X + node.Width / 2, cy = node.Y + node.Height / 2;
            var current = Workflow.Frames.FirstOrDefault(f => f.Members.Contains(id));
            if (current is not null) continue;                    // already a member: stays one, however it was moved
            // Frames drawn later are on top; the first one under the node's centre takes it.
            FrameBox? target = null;
            for (var i = Workflow.Frames.Count - 1; i >= 0; i--)
            {
                var f = Workflow.Frames[i];
                if (_moveFrameRects.TryGetValue(f.Id, out var fr) && f.Members.Count > 0)
                { if (cx >= fr.X && cx <= fr.X + fr.W && cy >= fr.Y && cy <= fr.Y + fr.H) { target = f; break; } }
                else if (f.ContainsPoint(cx, cy)) { target = f; break; }
            }
            if (target is not null) Editor.SetFrameMembership(new[] { id }, target.Id);
        }
        _moveFrameRects.Clear();
    }

    public void RemoveSelectionFromFrames() => Editor.SetFrameMembership(_selected.ToList(), null);

    public void ReleaseFrame(FrameViewModel frame) => Editor.ReleaseFrameMembers(frame.Id);

    // ------------------------------------------------------------------ picking a connection up by its input

    private IDisposable? _detachScope;
    private bool _detached;

    /// <summary>True while a connection that was picked up from an input is being carried.</summary>
    public bool IsCarryingConnection => _detached;

    /// <summary>The input the carried connection came from (for the "disconnected" message), if one is being carried.</summary>
    public PortViewModel? CarriedFrom { get; private set; }

    /// <summary>
    /// Escape during a drag: whatever was being dragged goes back. A connection picked up from an input is put back where it was.
    /// </summary>
    public void AbortConnection()
    {
        if (Draft is null) return;
        var scope = _detachScope; var wasDetached = _detached;
        _detachScope = null; _detached = false; CarriedFrom = null;
        CancelConnection();
        scope?.Dispose();
        if (wasDetached) Editor.Undo();
        Status = "";
    }

    // ------------------------------------------------------------------ cutting lines

    /// <summary>Removes every connection the segment (x1,y1)-(x2,y2) crosses, as one undo step. Returns how many were cut.</summary>
    public int CutConnections(double x1, double y1, double x2, double y2) => CutConnections(new[] { (x1, y1), (x2, y2) });

    /// <summary>True when the stroke (a line that follows the mouse, as many points as it has) crosses the piece (px,py)-(qx,qy).</summary>
    private static bool PathCrosses(IReadOnlyList<(double X, double Y)> path, double px, double py, double qx, double qy)
    {
        for (var i = 1; i < path.Count; i++)
            if (SegmentsCross(path[i - 1].X, path[i - 1].Y, path[i].X, path[i].Y, px, py, qx, qy)) return true;
        return false;
    }

    /// <summary>Removes every connection the stroke crosses (the stroke follows the mouse, so it can wind between lines that do not line up), as one undo step. Returns how many were cut.</summary>
    public int CutConnections(IReadOnlyList<(double X, double Y)> path)
    {
        var hit = new List<ConnectionViewModel>();
        foreach (var c in Connections)
        {
            if (c.IsBroken) continue;
            var crossed = false;
            foreach (var seg in c.Segments)
            {
                double px = seg.X1, py = seg.Y1;
                for (var i = 1; i <= 24 && !crossed; i++)
                {
                    var (qx, qy) = seg.At(i / 24.0);
                    crossed = PathCrosses(path, px, py, qx, qy);
                    px = qx; py = qy;
                }
                if (crossed) break;
            }
            if (crossed) hit.Add(c);
        }
        if (hit.Count == 0) return 0;
        using (Editor.BeginGroup(hit.Count == 1 ? "Cut connection" : "Cut connections"))
            foreach (var c in hit) Editor.Disconnect(c.Id);
        Status = hit.Count == 1 ? "Cut 1 connection." : $"Cut {hit.Count} connections.";
        return hit.Count;
    }

    private static bool SegmentsCross(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy)
    {
        static double Cross(double ux, double uy, double vx, double vy) => ux * vy - uy * vx;
        var d1 = Cross(bx - ax, by - ay, cx - ax, cy - ay); var d2 = Cross(bx - ax, by - ay, dx - ax, dy - ay);
        var d3 = Cross(dx - cx, dy - cy, ax - cx, ay - cy); var d4 = Cross(dx - cx, dy - cy, bx - cx, by - cy);
        return (d1 > 0) != (d2 > 0) && (d3 > 0) != (d4 > 0);
    }
}
