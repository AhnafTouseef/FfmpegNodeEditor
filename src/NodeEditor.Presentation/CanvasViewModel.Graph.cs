using System.Collections.ObjectModel;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;

namespace NodeEditor.Presentation;

public enum AlignMode { Left, Right, Top, Bottom, CenterHorizontally, CenterVertically }

/// <summary>An alignment guide shown while a drag lines up with another node.</summary>
public readonly record struct Guide(bool Vertical, double Position, double From, double To);

/// <summary>Groups (frames), reroute points, snapping and alignment, the clipboard, templates and context menus.</summary>
public sealed partial class CanvasViewModel
{
    // ------------------------------------------------------------------ view options and hooks

    private readonly List<Guide> _guides = new();
    private Dictionary<Guid, (double X, double Y)>? _moveOrigin;
    private double _appliedDx, _appliedDy;
    private Workflow? _clipboard;
    private int _pasteCount;
    private bool _showMinimap = true;
    private bool _snapToGrid;

    public ObservableCollection<FrameViewModel> Frames { get; } = new();
    public TemplateLibrary? Templates { get; set; }

    public bool SnapToGrid { get => _snapToGrid; set => Set(ref _snapToGrid, value); }
    /// <summary>Spacing of the background dots, in canvas units; snapping uses the same spacing.</summary>
    public const double DotSpacing = 20;
    public double GridSize { get; set; } = DotSpacing;
    private bool _showGridLines;
    /// <summary>Optional lines over the dotted background (Settings).</summary>
    public bool ShowGridLines { get => _showGridLines; set { if (Set(ref _showGridLines, value)) Invalidate(); } }
    /// <summary>While dragging, line nodes up with the edges and centres of the other nodes when they come close.</summary>
    private bool _alignGuides = true;
    public bool AlignGuides { get => _alignGuides; set => Set(ref _alignGuides, value); }
    public bool ShowMinimap { get => _showMinimap; set { if (Set(ref _showMinimap, value)) Invalidate(); } }
    public IReadOnlyList<Guide> Guides => _guides;
    public bool HasClipboard => _clipboard is { Nodes.Count: > 0 };

    /// <summary>Asks the shell to open the quick-add popup at a canvas point, optionally for a socket that was dragged onto empty space.</summary>
    public event Action<double, double, PortViewModel?>? SearchRequested;
    public event Action<NodeViewModel>? RenameNodeRequested;
    public event Action<FrameViewModel>? RenameFrameRequested;
    public event Action<IReadOnlyList<Guid>>? SaveTemplateRequested;
    /// <summary>Asks the view to fit everything (false) or the selection (true) into the window.</summary>
    public event Action<bool>? FitRequested;

    public void RequestSearch(double x, double y) => SearchRequested?.Invoke(x, y, null);
    public void RequestFit(bool selectionOnly) => FitRequested?.Invoke(selectionOnly);
    public void RequestRename(FrameViewModel frame) => RenameFrameRequested?.Invoke(frame);

    // ------------------------------------------------------------------ frames

    private FrameViewModel? _selectedFrame;
    public FrameViewModel? SelectedFrame => _selectedFrame;

    private void SyncFrames()
    {
        var existing = Frames.ToDictionary(f => f.Id);
        var desired = new List<FrameViewModel>();
        foreach (var f in Workflow.Frames)
        {
            if (!existing.TryGetValue(f.Id, out var vm)) vm = new FrameViewModel(f);
            vm.Sync();
            desired.Add(vm);
        }
        Sync(Frames, desired);
        if (_selectedFrame is not null && !desired.Contains(_selectedFrame)) _selectedFrame = null;
        foreach (var f in desired) f.IsSelected = ReferenceEquals(f, _selectedFrame);
    }

    public void SelectFrame(FrameViewModel? frame)
    {
        _selected.Clear();
        _selectedFrame = frame;
        foreach (var f in Frames) f.IsSelected = ReferenceEquals(f, frame);
        foreach (var n in Nodes) n.IsSelected = false;
        SelectionChanged?.Invoke();
        Invalidate();
    }

    private void ClearFrameSelection()
    {
        if (_selectedFrame is null) return;
        _selectedFrame = null;
        foreach (var f in Frames) f.IsSelected = false;
    }

    public enum FramePart { Title, Grip }

    /// <summary>The frame whose title bar or resize grip is under the point (frames drawn later are on top).</summary>
    public (FrameViewModel Frame, FramePart Part)? FrameHit(double x, double y)
    {
        foreach (var f in Frames.Reverse())
        {
            if (f.InGrip(x, y)) return (f, FramePart.Grip);
            if (f.InTitle(x, y)) return (f, FramePart.Title);
        }
        return null;
    }

    /// <summary>The nodes a frame wraps: its members, or for an empty frame the nodes lying inside it.</summary>
    public IReadOnlyList<NodeViewModel> NodesInside(FrameViewModel frame) =>
        frame.HasMembers
            ? Nodes.Where(n => frame.Frame.Members.Contains(n.Id)).ToList()
            : Nodes.Where(n => frame.Contains(n.X + n.Width / 2, n.Y + n.Height / 2)).ToList();

    public FrameViewModel? GroupSelection(string title = "Group")
    {
        var sel = SelectedNodes;
        if (sel.Count == 0) return null;
        const double side = FrameViewModel.Padding;
        FrameBox frame;
        using (Editor.BeginGroup("Group nodes"))
        {
            frame = Editor.AddFrame(title,
                sel.Min(n => n.X) - side, sel.Min(n => n.Y) - FrameViewModel.TitleHeight - side,
                sel.Max(n => n.Right) - sel.Min(n => n.X) + side * 2,
                sel.Max(n => n.Bottom) - sel.Min(n => n.Y) + FrameViewModel.TitleHeight + side * 2);
            Editor.SetFrameMembership(sel.Select(n => n.Id), frame.Id);
        }
        return Frames.FirstOrDefault(f => f.Id == frame.Id);
    }

    /// <summary>Ctrl+F: a frame around the selected nodes, or, with nothing selected, an empty frame at the cursor to drop nodes into.</summary>
    public FrameViewModel? CreateFrame(double x, double y, string title = "Frame")
    {
        if (_selected.Count > 0) return GroupSelection(title);
        FrameBox frame;
        using (Editor.BeginGroup("Add frame")) frame = Editor.AddFrame(title, x - 150, y - 100, 300, 200);
        var vm = Frames.FirstOrDefault(f => f.Id == frame.Id);
        if (vm is not null) SelectFrame(vm);
        return vm;
    }

    public void DeleteFrame(FrameViewModel frame) => Editor.RemoveFrame(frame.Id);
    public void SetFrameTitle(FrameViewModel frame, string title) { if (!string.IsNullOrWhiteSpace(title)) Editor.SetFrameTitle(frame.Id, title.Trim()); }
    public void SetFrameColor(FrameViewModel frame, string color) => Editor.SetFrameColor(frame.Id, color);

    private FrameViewModel? _dragFrame;
    private bool _dragFrameResize;
    private List<Guid> _dragFrameNodes = new();
    private IDisposable? _frameScope;

    public void BeginFrameDrag(FrameViewModel frame, bool resize)
    {
        EndFrameDrag();
        SelectFrame(frame);
        _dragFrame = frame; _dragFrameResize = resize;
        _dragFrameNodes = resize ? new() : NodesInside(frame).Select(n => n.Id).ToList();
        _frameScope = Editor.BeginGroup(resize ? "Resize group" : "Move group");
    }

    public void DragFrameBy(double dx, double dy)
    {
        if (_dragFrame is null) return;
        if (_dragFrameResize) Editor.ResizeFrame(_dragFrame.Id, _dragFrame.Width + dx, _dragFrame.Height + dy);
        else Editor.MoveFrame(_dragFrame.Id, dx, dy, _dragFrameNodes);
    }

    public void EndFrameDrag() { _frameScope?.Dispose(); _frameScope = null; _dragFrame = null; _dragFrameNodes = new(); }

    // ------------------------------------------------------------------ reroute points

    private ConnectionViewModel? _dragWaypointLine;
    private int _dragWaypointIndex;
    private IDisposable? _waypointScope;

    private const double WaypointRadius = 7;

    public (ConnectionViewModel Connection, int Index)? WaypointAt(double x, double y, double radius = WaypointRadius + 3)
    {
        (ConnectionViewModel, int)? best = null; var bestDistance = double.MaxValue;
        foreach (var c in Connections)
            for (var i = 0; i < c.Waypoints.Count; i++)
            {
                var d = Math.Sqrt((c.Waypoints[i].X - x) * (c.Waypoints[i].X - x) + (c.Waypoints[i].Y - y) * (c.Waypoints[i].Y - y));
                if (d <= radius && d < bestDistance) { best = (c, i); bestDistance = d; }
            }
        return best;
    }

    /// <summary>Adds a reroute point to the line at a canvas point, in the right place along the line.</summary>
    public void AddWaypointAt(ConnectionViewModel line, int segment, double x, double y)
    {
        var (px, py) = Snap(x, y);
        Editor.AddWaypoint(line.Id, segment, px, py);   // segment i lies before waypoint i, so this is the index to insert at
    }

    /// <summary>Removes a reroute point; when several lines from the same socket pass through it (one shared reroute) it goes from all of them.</summary>
    public void RemoveWaypoint(ConnectionViewModel line, int index)
    {
        var sharing = Editor.LinesSharingWaypoint(line.Id, index);
        if (sharing.Count <= 1) { Editor.RemoveWaypoint(line.Id, index); return; }
        using (Editor.BeginGroup("Remove reroute point"))
            foreach (var c in sharing) Editor.RemoveWaypoint(c.Id, index);
    }
    public void ClearWaypoints(ConnectionViewModel line) => Editor.ClearWaypoints(line.Id);

    private IReadOnlyList<Connection> _dragSharers = Array.Empty<Connection>();

    /// <summary>How close (canvas units) a dragged reroute point must be let go to another one of the same socket to join it.</summary>
    public const double WaypointMergeDistance = 16;

    public void BeginWaypointDrag(ConnectionViewModel line, int index)
    {
        EndWaypointDrag();
        _dragWaypointLine = line; _dragWaypointIndex = index;
        _dragSharers = Editor.LinesSharingWaypoint(line.Id, index);       // lines already sharing this reroute move with it
        _waypointScope = Editor.BeginGroup("Move reroute point");
    }

    public void DragWaypointTo(double x, double y)
    {
        if (_dragWaypointLine is null) return;
        var (px, py) = Snap(x, y);
        foreach (var c in _dragSharers) Editor.MoveWaypoint(c.Id, _dragWaypointIndex, px, py);
    }

    public void EndWaypointDrag()
    {
        if (_dragWaypointLine is not null) MergeDraggedWaypoint();
        _waypointScope?.Dispose(); _waypointScope = null; _dragWaypointLine = null; _dragSharers = Array.Empty<Connection>();
    }

    /// <summary>
    /// Lines out of the same socket that are routed through points close together become one reroute: a point let go near another point of the
    /// same socket (same place in the route) snaps onto it, and from then on they move, and are removed, together.
    /// </summary>
    private void MergeDraggedWaypoint()
    {
        var moved = _dragSharers;
        if (moved.Count == 0 || _dragWaypointIndex >= moved[0].Waypoints.Count) return;
        var here = moved[0].Waypoints[_dragWaypointIndex];
        var first = moved[0];
        Connection? target = null; var best = WaypointMergeDistance;
        foreach (var other in Workflow.Connections)
        {
            if (moved.Any(m => m.Id == other.Id) || other.FromNode != first.FromNode || other.FromPort != first.FromPort || other.Waypoints.Count <= _dragWaypointIndex) continue;
            var same = true;
            for (var i = 0; i < _dragWaypointIndex && same; i++) same = other.Waypoints[i] == first.Waypoints[i];
            if (!same) continue;
            var w = other.Waypoints[_dragWaypointIndex];
            var d = Math.Sqrt((w.X - here.X) * (w.X - here.X) + (w.Y - here.Y) * (w.Y - here.Y));
            if (d <= best && w != here) { best = d; target = other; }
        }
        if (target is null) return;
        var spot = target.Waypoints[_dragWaypointIndex];
        foreach (var c in moved) Editor.MoveWaypoint(c.Id, _dragWaypointIndex, spot.X, spot.Y);
        Status = "Joined the reroute points of the same socket.";
    }

    private (double X, double Y) Snap(double x, double y) =>
        SnapToGrid && GridSize > 0 ? (Math.Round(x / GridSize) * GridSize, Math.Round(y / GridSize) * GridSize) : (x, y);

    // ------------------------------------------------------------------ snapping while dragging nodes

    private void CaptureMoveOrigin()
    {
        _moveOrigin = _selected.Select(id => Nodes.FirstOrDefault(n => n.Id == id)).Where(n => n is not null)
            .ToDictionary(n => n!.Id, n => (n!.X, n.Y));
        _appliedDx = _appliedDy = 0;
    }

    /// <summary>
    /// Moves the dragged nodes so they sit <paramref name="totalDx"/>/<paramref name="totalDy"/> from where the drag began,
    /// adjusted to line up with nearby nodes (and the grid when snapping is on). Call between BeginMove and EndMove.
    /// </summary>
    public void MoveTotal(double totalDx, double totalDy, double threshold = 6)
    {
        if (_moveOrigin is null || _moveOrigin.Count == 0) return;
        var moving = Nodes.Where(n => _moveOrigin.ContainsKey(n.Id)).ToList();
        double left = moving.Min(n => _moveOrigin[n.Id].X), top = moving.Min(n => _moveOrigin[n.Id].Y);
        double right = moving.Max(n => _moveOrigin[n.Id].X + n.Width), bottom = moving.Max(n => _moveOrigin[n.Id].Y + n.Height);
        double w = right - left, h = bottom - top;
        double nl = left + totalDx, nt = top + totalDy;
        _guides.Clear();

        var snappedX = false; var snappedY = false;
        if (AlignGuides)
        {
            var others = Nodes.Where(n => !_moveOrigin.ContainsKey(n.Id)).ToList();
            double bestX = threshold + 1, bestY = threshold + 1; double fixX = nl, fixY = nt; double gx = 0, gy = 0; NodeViewModel? nx = null, ny = null;
            foreach (var o in others)
            {
                foreach (var (mine, theirs) in new[] { (nl, o.X), (nl, o.Right), (nl + w, o.X), (nl + w, o.Right), (nl + w / 2, o.X + o.Width / 2) })
                    if (Math.Abs(mine - theirs) < bestX) { bestX = Math.Abs(mine - theirs); fixX = nl + (theirs - mine); gx = theirs; nx = o; }
                foreach (var (mine, theirs) in new[] { (nt, o.Y), (nt, o.Bottom), (nt + h, o.Y), (nt + h, o.Bottom), (nt + h / 2, o.Y + o.Height / 2) })
                    if (Math.Abs(mine - theirs) < bestY) { bestY = Math.Abs(mine - theirs); fixY = nt + (theirs - mine); gy = theirs; ny = o; }
            }
            if (nx is not null && bestX <= threshold) { nl = fixX; snappedX = true; _guides.Add(new Guide(true, gx, Math.Min(nt, nx.Y) - 12, Math.Max(nt + h, nx.Bottom) + 12)); }
            if (ny is not null && bestY <= threshold) { nt = fixY; snappedY = true; _guides.Add(new Guide(false, gy, Math.Min(nl, ny.X) - 12, Math.Max(nl + w, ny.Right) + 12)); }
        }
        if (SnapToGrid && GridSize > 0)
        {
            if (!snappedX) nl = Math.Round(nl / GridSize) * GridSize;
            if (!snappedY) nt = Math.Round(nt / GridSize) * GridSize;
        }

        double dx = nl - left, dy = nt - top;
        MoveBy(dx - _appliedDx, dy - _appliedDy);
        _appliedDx = dx; _appliedDy = dy;
        UpdateInsertTarget();
        Invalidate();
    }

    // ------------------------------------------------------------------ align and distribute

    public void AlignSelection(AlignMode mode)
    {
        var sel = SelectedNodes;
        if (sel.Count < 2) return;
        double left = sel.Min(n => n.X), right = sel.Max(n => n.Right), top = sel.Min(n => n.Y), bottom = sel.Max(n => n.Bottom);
        var pos = sel.ToDictionary(n => n.Id, n => mode switch
        {
            AlignMode.Left => (left, n.Y),
            AlignMode.Right => (right - n.Width, n.Y),
            AlignMode.Top => (n.X, top),
            AlignMode.Bottom => (n.X, bottom - n.Height),
            AlignMode.CenterHorizontally => ((left + right) / 2 - n.Width / 2, n.Y),
            _ => (n.X, (top + bottom) / 2 - n.Height / 2),
        });
        Editor.ArrangeNodes("Align nodes", pos);
    }

    /// <summary>Spreads three or more nodes so the gaps between them are equal, keeping the outermost two where they are.</summary>
    public void DistributeSelection(bool horizontally)
    {
        var sel = SelectedNodes;
        if (sel.Count < 3) return;
        var ordered = (horizontally ? sel.OrderBy(n => n.X) : sel.OrderBy(n => n.Y)).ToList();
        var span = horizontally ? ordered[^1].Right - ordered[0].X : ordered[^1].Bottom - ordered[0].Y;
        var used = ordered.Sum(n => horizontally ? n.Width : n.Height);
        var gap = (span - used) / (ordered.Count - 1);
        var pos = new Dictionary<Guid, (double X, double Y)>();
        var cursor = horizontally ? ordered[0].X : ordered[0].Y;
        foreach (var n in ordered)
        {
            pos[n.Id] = horizontally ? (cursor, n.Y) : (n.X, cursor);
            cursor += (horizontally ? n.Width : n.Height) + gap;
        }
        Editor.ArrangeNodes(horizontally ? "Distribute horizontally" : "Distribute vertically", pos);
    }

    // ------------------------------------------------------------------ clipboard and templates

    public void Copy()
    {
        if (_selected.Count == 0) return;
        _clipboard = Snippets.Extract(Workflow, _selected.ToList(), "Clipboard");
        _pasteCount = 0;
        Raise(nameof(HasClipboard));
    }

    public void Cut() { Copy(); DeleteSelection(); }

    /// <summary>Pastes at a canvas point, or a little offset from the original when no point is given.</summary>
    public void Paste(double? x = null, double? y = null)
    {
        if (_clipboard is null || _clipboard.Nodes.Count == 0) return;
        var (left, top) = Snippets.TopLeft(_clipboard);
        _pasteCount++;
        var made = Editor.InsertSnippet(_clipboard, x ?? left + 40 * _pasteCount, y ?? top + 40 * _pasteCount, "Paste");
        SelectNodes(made.Select(n => n.Id));
    }

    public void SelectNodes(IEnumerable<Guid> ids)
    {
        _selected.Clear();
        foreach (var id in ids) _selected.Add(id);
        ApplySelection();
    }

    public bool SaveSelectionAsTemplate(string name)
    {
        if (Templates is null || _selected.Count == 0 || string.IsNullOrWhiteSpace(name)) return false;
        Templates.Save(name.Trim(), Snippets.Extract(Workflow, _selected.ToList(), name.Trim()));
        return true;
    }

    public bool InsertTemplate(string name, double x, double y)
    {
        var entry = Templates?.Find(name);
        if (entry is null) return false;
        var made = Editor.InsertSnippet(entry.Load(), x, y, $"Insert {entry.Name}");
        SelectNodes(made.Select(n => n.Id));
        return true;
    }

    public void DisconnectSelection()
    {
        var ids = _selected.ToHashSet();
        var lines = Workflow.Connections.Where(c => ids.Contains(c.FromNode) || ids.Contains(c.ToNode)).Select(c => c.Id).ToList();
        if (lines.Count == 0) return;
        using var scope = Editor.BeginGroup("Disconnect all");
        foreach (var id in lines) Editor.Disconnect(id);
    }

    // ------------------------------------------------------------------ context menus

    /// <summary>What a right-click at a canvas point offers. Entries are plain data: the shell just shows them.</summary>
    public IReadOnlyList<MenuEntry> BuildMenu(double x, double y, double tolerance = 8)
    {
        if (NodeAt(x, y) is { } node)
        {
            if (!node.IsSelected) Select(node);
            return NodeMenu(node, x, y);
        }
        if (ConnectionHit(x, y, tolerance) is { } hit) return ConnectionMenu(hit.Connection, hit.Segment, x, y);
        if (FrameHit(x, y) is { } fh) { SelectFrame(fh.Frame); return FrameMenu(fh.Frame); }
        return CanvasMenu(x, y);
    }

    // ------------------------------------------------------------------ added sockets (DAS) and their removal

    /// <summary>A socket the user added with a dynamic add socket, which the N panel (or the node menu) can remove.</summary>
    public sealed record RemovableSocket(string PortId, string Name, bool IsInput, bool Connected);

    /// <summary>
    /// The sockets of a node that can be removed: the grown inputs of a node with a dynamic add socket and, in Developer mode, the numbered
    /// stream outputs. A socket the file defines (Studio mode) is not listed: it follows the file.
    /// </summary>
    public IReadOnlyList<RemovableSocket> RemovableSockets(NodeViewModel node)
    {
        var list = new List<RemovableSocket>();
        if (node.Definition is not { } def) return list;
        var settings = _catalog.Settings(node.Node);
        if (def.DynamicInput is { } spec)
        {
            var ports = def.GetInputs(settings).ToDictionary(p => p.Id);
            foreach (var id in spec.CurrentIds(settings))
                list.Add(new RemovableSocket(id, ports.TryGetValue(id, out var d) ? d.DisplayName : id, true,
                    Workflow.IncomingTo(node.Id, id).Any()));
        }
        if (Mode == WorkflowMode.Export)
            foreach (var family in def.OutputFamilies.Where(f => !f.OnlyWhenConnected))
                for (var i = 1; i <= family.Count(settings); i++)
                    list.Add(new RemovableSocket(family.IdFor(i), family.NameFor(i), false,
                        Workflow.Connections.Any(c => c.FromNode == node.Id && c.FromPort == family.IdFor(i))));
        return list;
    }

    /// <summary>Removes one added socket: its noodle goes with it and the sockets after it move up.</summary>
    public void RemoveSocket(NodeViewModel node, string portId)
    {
        var name = RemovableSockets(node).FirstOrDefault(s => s.PortId == portId)?.Name ?? portId;
        Status = Editor.RemoveSocketById(node.Id, portId) ? $"Removed {name}." : "That socket cannot be removed.";
    }

    private IReadOnlyList<MenuEntry> NodeMenu(NodeViewModel node, double x, double y)
    {
        var many = _selected.Count > 1;
        var socketItems = many ? new List<MenuEntry>() : RemovableSockets(node)
            .Select(r => new MenuEntry($"Remove {r.Name}" + (r.Connected ? "  (disconnects its noodle)" : ""), () => RemoveSocket(node, r.PortId))).ToList();
        var items = new List<MenuEntry>
        {
            new(node.Collapsed && !many ? "Expand  (H)" : many && SelectedNodes.All(n => n.Collapsed) ? "Expand  (H)" : "Collapse  (H)", ToggleCollapseSelection),
            new(SelectedNodes.All(n => n.IsMuted) ? "Unmute  (M)" : "Mute  (M)", ToggleMuteSelection),
            new("View in a Viewer  (Ctrl+Shift+click)", () => ViewNode(node), !node.IsUnknown && !many),
            new("Rename…", () => RenameNodeRequested?.Invoke(node), !many),
            MenuEntry.Separator,
            new(many ? $"Duplicate {_selected.Count} nodes  (Shift+D)" : "Duplicate  (Shift+D)", () => DuplicateSelection()),
            new("Copy", Copy), new("Cut", Cut),
            new(many ? $"Delete {_selected.Count} nodes" : "Delete", DeleteSelection),
            new("Delete and reconnect  (Ctrl+X)", DeleteSelectionReconnecting),
            new("Disconnect everything", DisconnectSelection, Workflow.Connections.Any(c => _selected.Contains(c.FromNode) || _selected.Contains(c.ToNode))),
            MenuEntry.Separator,
            new("Align", null, many, new MenuEntry[]
            {
                new("Left edges", () => AlignSelection(AlignMode.Left)), new("Right edges", () => AlignSelection(AlignMode.Right)),
                new("Top edges", () => AlignSelection(AlignMode.Top)), new("Bottom edges", () => AlignSelection(AlignMode.Bottom)),
                new("Centres, vertically stacked", () => AlignSelection(AlignMode.CenterHorizontally)),
                new("Centres, in a row", () => AlignSelection(AlignMode.CenterVertically)),
            }),
            new("Distribute", null, _selected.Count > 2, new MenuEntry[]
            {
                new("Evenly across", () => DistributeSelection(true)), new("Evenly down", () => DistributeSelection(false)),
            }),
            MenuEntry.Separator,
            new("Group these nodes in a frame", () => { var f = GroupSelection(); if (f is not null) RenameFrameRequested?.Invoke(f); }),
            new("Take out of its frame", RemoveSelectionFromFrames, Workflow.Frames.Any(f => f.Members.Any(_selected.Contains))),
            new("Save as reusable group…", () => SaveTemplateRequested?.Invoke(_selected.ToList()), Templates is not null),
        };
        if (socketItems.Count > 0)
        {
            items.Add(MenuEntry.Separator);
            items.Add(new("Added sockets", null, true, socketItems));
        }
        return items;
    }

    private IReadOnlyList<MenuEntry> ConnectionMenu(ConnectionViewModel line, int segment, double x, double y) => new MenuEntry[]
    {
        new("Add reroute point here", () => AddWaypointAt(line, segment, x, y)),
        new("Remove reroute points", () => ClearWaypoints(line), line.Waypoints.Count > 0),
        MenuEntry.Separator,
        new("Delete connection", () => DeleteConnection(line)),
    };

    private IReadOnlyList<MenuEntry> FrameMenu(FrameViewModel frame) => new MenuEntry[]
    {
        new("Rename group…", () => RenameFrameRequested?.Invoke(frame)),
        new("Colour", null, true, FrameColors.Names.Select(c => new MenuEntry(char.ToUpper(c[0]) + c[1..], () => SetFrameColor(frame, c))).ToList()),
        new("Release the nodes (make it a plain rectangle)", () => ReleaseFrame(frame), frame.HasMembers),
        new("Select the nodes inside", () => SelectNodes(NodesInside(frame).Select(n => n.Id))),
        new("Save as reusable group…", () => { SelectNodes(NodesInside(frame).Select(n => n.Id)); SaveTemplateRequested?.Invoke(_selected.ToList()); }, Templates is not null && NodesInside(frame).Count > 0),
        MenuEntry.Separator,
        new("Delete group (keeps the nodes)", () => DeleteFrame(frame)),
    };

    private IReadOnlyList<MenuEntry> CanvasMenu(double x, double y) => new MenuEntry[]
    {
        new("Add node…", () => SearchRequested?.Invoke(x, y, null)),
        new("Paste", () => Paste(x, y), HasClipboard),
        MenuEntry.Separator,
        new("Select all", SelectAll, Nodes.Count > 0),
        new("Group selected nodes in a frame", () => { var f = GroupSelection(); if (f is not null) RenameFrameRequested?.Invoke(f); }, _selected.Count > 0),
        MenuEntry.Separator,
        new("Undo", Undo, CanUndo), new("Redo", Redo, CanRedo),
        MenuEntry.Separator,
        new("Fit everything in view", () => FitRequested?.Invoke(false), Nodes.Count > 0),
        new(ShowMinimap ? "Hide minimap" : "Show minimap", () => ShowMinimap = !ShowMinimap),
        new(ShowGridLines ? "Hide grid lines" : "Show grid lines", () => ShowGridLines = !ShowGridLines),
    };

    public void RequestSaveTemplate() { if (_selected.Count > 0) SaveTemplateRequested?.Invoke(_selected.ToList()); }
}
