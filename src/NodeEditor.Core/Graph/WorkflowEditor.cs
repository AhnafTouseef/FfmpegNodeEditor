using NodeEditor.Media;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;

namespace NodeEditor.Core.Graph;

public sealed record ConnectResult(
    bool Success,
    Connection? Connection = null,
    Diagnostic? Problem = null,
    IReadOnlyList<Connection>? Replaced = null);

/// <summary>
/// The only way a UI (or script) should change a workflow. Every edit is undoable; connections
/// that cannot be valid are refused with a plain-language reason instead of being created.
/// </summary>
public sealed class WorkflowEditor
{
    private sealed record Step(string Name, Action Redo, Action Undo);

    private readonly NodeCatalog _catalog;
    private readonly List<Step> _undo = new();
    private readonly List<Step> _redo = new();
    private List<Step>? _group;

    public WorkflowEditor(Workflow workflow, NodeCatalog catalog)
    {
        Workflow = workflow;
        _catalog = catalog;
    }

    public Workflow Workflow { get; }
    public event Action? Changed;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    /// <summary>How many steps can be undone. A caller can note it, do something cancellable, and undo back to the mark.</summary>
    public int UndoCount => _undo.Count;
    public string? NextUndoName => _undo.Count > 0 ? _undo[^1].Name : null;
    public string? NextRedoName => _redo.Count > 0 ? _redo[^1].Name : null;

    // ---------------------------------------------------------------- undo machinery

    private void Do(string name, Action redo, Action undo)
    {
        redo();
        var step = new Step(name, redo, undo);
        if (_group is not null) _group.Add(step);
        else { _undo.Add(step); _redo.Clear(); }
        Workflow.Revision++;
        Changed?.Invoke();
    }

    /// <summary>Makes every edit until the returned scope is disposed a single undo step (e.g. a drag).</summary>
    public IDisposable BeginGroup(string name)
    {
        if (_group is not null) throw new InvalidOperationException("Edit groups cannot be nested.");
        _group = new List<Step>();
        return new GroupScope(this, name);
    }

    private sealed class GroupScope : IDisposable
    {
        private readonly WorkflowEditor _owner;
        private readonly string _name;
        public GroupScope(WorkflowEditor owner, string name) { _owner = owner; _name = name; }

        public void Dispose()
        {
            var steps = _owner._group!;
            _owner._group = null;
            if (steps.Count == 0) return;
            var snapshot = steps.ToArray();
            _owner._undo.Add(new Step(_name,
                () => { foreach (var s in snapshot) s.Redo(); },
                () => { foreach (var s in snapshot.Reverse()) s.Undo(); }));
            _owner._redo.Clear();
        }
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var step = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        step.Undo();
        _redo.Add(step);
        Workflow.Revision++;
        Changed?.Invoke();
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        var step = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        step.Redo();
        _undo.Add(step);
        Workflow.Revision++;
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- nodes

    public NodeInstance AddNode(string typeId, double x = 0, double y = 0)
    {
        var node = _catalog.CreateNode(typeId, x, y);
        Do($"Add {_catalog.Get(typeId).DisplayName}",
            () => Workflow.AddNode(node),
            () => Workflow.RemoveNode(node.Id));
        return node;
    }

    /// <summary>Deletes nodes together with every connection attached to them; undo restores both.</summary>
    public void RemoveNodes(IEnumerable<Guid> ids)
    {
        var set = ids.ToHashSet();
        var nodes = Workflow.Nodes.Where(n => set.Contains(n.Id)).ToList();
        if (nodes.Count == 0) return;

        var indexes = nodes.ToDictionary(n => n.Id, n => Workflow.IndexOfNode(n.Id));
        var attached = Workflow.Connections.Where(c => set.Contains(c.FromNode) || set.Contains(c.ToNode)).ToList();

        Do(nodes.Count == 1 ? "Delete node" : $"Delete {nodes.Count} nodes",
            () =>
            {
                foreach (var c in attached) Workflow.RemoveConnection(c.Id);
                foreach (var n in nodes) Workflow.RemoveNode(n.Id);
            },
            () =>
            {
                foreach (var n in nodes.OrderBy(n => indexes[n.Id])) Workflow.InsertNodeAt(indexes[n.Id], n);
                foreach (var c in attached.OrderBy(c => c.Order)) Workflow.AddExistingConnection(c);
            });
    }

    public void SetLabel(Guid nodeId, string? label)
    {
        var node = Require(nodeId);
        var old = node.Label;
        Do("Rename node", () => node.Label = label, () => node.Label = old);
    }

    /// <summary>Sets the body colour of a node ("#RRGGBB"), or back to the standard one with null.</summary>
    public void SetNodeColor(Guid nodeId, string? color)
    {
        var node = Require(nodeId);
        var old = node.Color; var next = NodeColors.Normalize(color);
        if (old == next) return;
        Do("Colour node", () => node.Color = next, () => node.Color = old);
    }

    /// <summary>Names a socket (an empty name gives it back its own).</summary>
    public void SetPortName(Guid nodeId, string portId, string? name)
    {
        var node = Require(nodeId);
        var text = name?.Trim();
        var had = node.PortNames.TryGetValue(portId, out var old);
        if ((had ? old : null) == (string.IsNullOrEmpty(text) ? null : text)) return;
        Do("Rename socket",
            () => { if (string.IsNullOrEmpty(text)) node.PortNames.Remove(portId); else node.PortNames[portId] = text; },
            () => { if (had) node.PortNames[portId] = old!; else node.PortNames.Remove(portId); });
    }

    /// <summary>
    /// Sets a node's width (and its left edge, when resized from the left) as one undo step. The width is limited to
    /// <see cref="NodeSizing"/>; a node dragged back to the standard width goes back to "no width stored".
    /// </summary>
    public void ResizeNode(Guid nodeId, double width, double? newX = null)
    {
        var node = Require(nodeId);
        var target = NodeSizing.ToStored(width);
        var oldWidth = node.Width; var oldX = node.X;
        var x = newX ?? node.X;
        if (target == oldWidth && Math.Abs(x - oldX) < 0.001) return;
        Do("Resize node", () => { node.Width = target; node.X = x; }, () => { node.Width = oldWidth; node.X = oldX; });
    }

    /// <summary>Opens or closes a node's Advanced section. A view preference: not an undo step and not a change to the document.</summary>
    /// <summary>Collapses or expands nodes (one undo step). Collapsed nodes show only their connected sockets.</summary>
    public void SetCollapsed(IEnumerable<Guid> ids, bool collapsed)
    {
        var nodes = ids.Select(Require).Where(n => n.Collapsed != collapsed).ToList();
        if (nodes.Count == 0) return;
        Do(collapsed ? "Collapse nodes" : "Expand nodes",
            () => { foreach (var n in nodes) n.Collapsed = collapsed; },
            () => { foreach (var n in nodes) n.Collapsed = !collapsed; });
    }

    /// <summary>Mutes or un-mutes nodes (one undo step). A muted node passes its input straight through.</summary>
    public void SetMuted(IEnumerable<Guid> ids, bool muted)
    {
        var nodes = ids.Select(Require).Where(n => n.Muted != muted).ToList();
        if (nodes.Count == 0) return;
        Do(muted ? "Mute nodes" : "Unmute nodes",
            () => { foreach (var n in nodes) n.Muted = muted; },
            () => { foreach (var n in nodes) n.Muted = !muted; });
    }

    public void SetAdvancedOpen(Guid nodeId, bool open)
    {
        var node = Require(nodeId);
        if (node.AdvancedOpen == open) return;
        node.AdvancedOpen = open;
        Changed?.Invoke();
    }

    public void MoveNodes(IEnumerable<Guid> ids, double dx, double dy)
    {
        var set = ids.ToHashSet();
        var nodes = Workflow.Nodes.Where(n => set.Contains(n.Id)).ToList();
        if (nodes.Count == 0 || (dx == 0 && dy == 0)) return;
        // A line whose both ends move keeps its reroute points relative to them.
        var lines = Workflow.Connections.Where(c => c.Waypoints.Count > 0 && set.Contains(c.FromNode) && set.Contains(c.ToNode)).ToList();
        void Shift(double sx, double sy)
        {
            foreach (var n in nodes) { n.X += sx; n.Y += sy; }
            foreach (var c in lines)
                for (var i = 0; i < c.Waypoints.Count; i++) c.Waypoints[i] = new Waypoint(c.Waypoints[i].X + sx, c.Waypoints[i].Y + sy);
        }
        Do("Move", () => Shift(dx, dy), () => Shift(-dx, -dy));
    }

    /// <summary>Puts nodes at exact positions as one undo step (align, distribute, tidy).</summary>
    public void ArrangeNodes(string name, IReadOnlyDictionary<Guid, (double X, double Y)> positions)
    {
        var nodes = Workflow.Nodes.Where(n => positions.ContainsKey(n.Id) && (n.X != positions[n.Id].X || n.Y != positions[n.Id].Y)).ToList();
        if (nodes.Count == 0) return;
        var before = nodes.ToDictionary(n => n.Id, n => (n.X, n.Y));
        Do(name,
            () => { foreach (var n in nodes) { n.X = positions[n.Id].X; n.Y = positions[n.Id].Y; } },
            () => { foreach (var n in nodes) { n.X = before[n.Id].X; n.Y = before[n.Id].Y; } });
    }

    /// <summary>Copies nodes and the connections between them. Connections to nodes outside the selection are not copied, unless <paramref name="keepInputLinks"/> is set: then every copy is fed by the same outputs as its original (Ctrl+Shift+D).</summary>
    public IReadOnlyList<NodeInstance> Duplicate(IEnumerable<Guid> ids, double dx = 40, double dy = 40, bool keepInputLinks = false)
    {
        var set = ids.ToHashSet();
        var originals = Workflow.Nodes.Where(n => set.Contains(n.Id)).ToList();
        var map = new Dictionary<Guid, NodeInstance>();
        foreach (var o in originals)
        {
            var copy = o.CloneWithNewId();
            copy.X += dx; copy.Y += dy;
            map[o.Id] = copy;
        }
        var internalConnections = Workflow.Connections
            .Where(c => set.Contains(c.FromNode) && set.Contains(c.ToNode))
            .OrderBy(c => c.Order)
            .Select(c => (c, newId: Guid.NewGuid()))
            .ToList();

        var inputLinks = keepInputLinks
            ? Workflow.Connections.Where(c => set.Contains(c.ToNode) && !set.Contains(c.FromNode)).OrderBy(c => c.Order).Select(c => (c, newId: Guid.NewGuid())).ToList()
            : new List<(Connection c, Guid newId)>();

        var created = new List<Connection>();
        Do(originals.Count == 1 ? "Duplicate node" : $"Duplicate {originals.Count} nodes",
            () =>
            {
                created.Clear();
                foreach (var n in map.Values) Workflow.AddNode(n);
                foreach (var (c, newId) in internalConnections)
                    {
                        var copy = Workflow.AddConnection(map[c.FromNode].Id, c.FromPort, map[c.ToNode].Id, c.ToPort, newId);
                        foreach (var w in c.Waypoints) copy.Waypoints.Add(new Waypoint(w.X + dx, w.Y + dy));
                        created.Add(copy);
                    }
                foreach (var (c, newId) in inputLinks)
                    created.Add(Workflow.AddConnection(c.FromNode, c.FromPort, map[c.ToNode].Id, c.ToPort, newId));
            },
            () =>
            {
                foreach (var c in created) Workflow.RemoveConnection(c.Id);
                foreach (var n in map.Values) Workflow.RemoveNode(n.Id);
            });
        return map.Values.ToList();
    }

    // ---------------------------------------------------------------- settings & target

    public void SetSetting(Guid nodeId, string settingId, object? value)
    {
        var node = Require(nodeId);
        var normalized = SettingValue.Normalize(value);
        var had = node.Settings.TryGetValue(settingId, out var old);
        var def = _catalog.Find(node.TypeId);
        var reshapes = def?.FindSetting(settingId)?.ChangesSockets == true;
        using var scope = reshapes && _group is null ? BeginGroup($"Change {settingId}") : null;
        Do($"Change {settingId}",
            () => node.Settings[settingId] = normalized,
            () => { if (had) node.Settings[settingId] = old; else node.Settings.Remove(settingId); });
        if (reshapes && def is not null) DropConnectionsThatNoLongerFit(node, def);
    }

    /// <summary>After a setting changed a node's sockets: removes lines to sockets that are gone, or whose type no longer fits the other end.</summary>
    private void DropConnectionsThatNoLongerFit(NodeInstance node, NodeDefinition def)
    {
        var settings = _catalog.Settings(Workflow, node);
        var inputs = def.GetInputs(settings); var outputs = def.GetOutputs(settings);
        foreach (var c in Workflow.Connections.Where(c => c.ToNode == node.Id || c.FromNode == node.Id).ToList())
        {
            var fromDef = Workflow.FindNode(c.FromNode) is { } fn ? _catalog.Find(fn.TypeId) : null;
            var toDef = Workflow.FindNode(c.ToNode) is { } tn ? _catalog.Find(tn.TypeId) : null;
            if (fromDef is null || toDef is null) continue;
            var from = fromDef.GetOutputs(_catalog.Settings(Workflow, Workflow.FindNode(c.FromNode)!)).FirstOrDefault(p => p.Id == c.FromPort);
            var to = toDef.GetInputs(_catalog.Settings(Workflow, Workflow.FindNode(c.ToNode)!)).FirstOrDefault(p => p.Id == c.ToPort);
            if (from is null || to is null || !SocketCompatibility.Check(to.Type, from.Type).IsCompatible) Disconnect(c.Id);
        }
    }

    /// <summary>
    /// Adds one more numbered output socket (the "+" on a Media Input in Developer mode). The new socket is the next number of its kind.
    /// Returns the new socket's id, or null when the node has no such family or is at the limit.
    /// </summary>
    public string? AddSocket(Guid nodeId, string familyPrefix)
    {
        var node = Require(nodeId);
        var def = _catalog.Find(node.TypeId);
        var family = def?.OutputFamilies.FirstOrDefault(f => f.Prefix == familyPrefix);
        if (def is null || family is null) return null;
        var reader = _catalog.Settings(node);
        var count = family.Count(reader);
        if (count >= PortFamily.Max) return null;
        var had = node.Settings.TryGetValue(family.CountSetting, out var old);
        var next = SettingValue.Normalize(count + 1);
        Do($"Add {family.DisplayName.ToLowerInvariant()} socket",
            () => node.Settings[family.CountSetting] = next,
            () => { if (had) node.Settings[family.CountSetting] = old; else node.Settings.Remove(family.CountSetting); });
        return family.IdFor(count + 1);
    }

    /// <summary>Removes the last numbered socket of a family, unless something is connected to it (then nothing changes).</summary>
    public bool RemoveSocket(Guid nodeId, string familyPrefix)
    {
        var node = Require(nodeId);
        var def = _catalog.Find(node.TypeId);
        var family = def?.OutputFamilies.FirstOrDefault(f => f.Prefix == familyPrefix);
        if (def is null || family is null) return false;
        var count = family.Count(_catalog.Settings(node));
        if (count <= 0) return false;
        if (Workflow.Connections.Any(c => c.FromNode == nodeId && c.FromPort == family.IdFor(count))) return false;
        var had = node.Settings.TryGetValue(family.CountSetting, out var old);
        var next = SettingValue.Normalize(count - 1);
        Do($"Remove {family.DisplayName.ToLowerInvariant()} socket",
            () => node.Settings[family.CountSetting] = next,
            () => { if (had) node.Settings[family.CountSetting] = old; else node.Settings.Remove(family.CountSetting); });
        return true;
    }

    // ------------------------------------------------------------------ dynamic add sockets (DAS)

    /// <summary>
    /// Makes the socket a noodle just asked for on a node with a dynamic add socket: the next number of its type (counted nodes) or of
    /// <paramref name="kind"/> (a node that takes streams of several kinds). Returns the new socket's id, or null at the limit or when the
    /// node has no DAS or does not take that kind.
    /// </summary>
    public string? AddInputSocket(Guid nodeId, MediaKind? kind = null)
    {
        var node = Require(nodeId);
        if (!PlanInputSocket(node, kind, out var newId, out var settingId, out var value, out var noun)) return null;
        SetRaw(node, settingId, value, $"Add {noun} socket");
        return newId;
    }

    private bool PlanInputSocket(NodeInstance node, MediaKind? kind, out string newId, out string settingId, out object? value, out string noun)
    {
        newId = settingId = noun = ""; value = null;
        var spec = _catalog.Find(node.TypeId)?.DynamicInput;
        if (spec is null) return false;
        var ids = spec.CurrentIds(_catalog.Settings(node));
        if (ids.Count >= spec.Max) return false;
        settingId = spec.Setting; noun = spec.Noun;
        if (spec.IsKinded)
        {
            if (kind is not { } k || !spec.Kinds!.Contains(k)) return false;
            newId = DynamicInputSpec.NextId(ids, k);
            value = string.Join(",", ids.Append(newId));
        }
        else
        {
            newId = spec.IdOf!(ids.Count + 1);
            value = SettingValue.Normalize(ids.Count + 1);
        }
        return true;
    }

    /// <summary>
    /// Connects an output to the dynamic add socket of a node: the socket the noodle asked for is made and the noodle goes into it, as one
    /// undo step. Nothing changes when the noodle does not fit.
    /// </summary>
    public ConnectResult TryConnectNewInput(Guid fromNode, string fromPort, Guid toNode)
    {
        var from = Workflow.FindNode(fromNode); var to = Workflow.FindNode(toNode);
        if (from is null || to is null) return Refuse("NODE_NOT_FOUND", "One of the nodes no longer exists.", null);
        var fromDef = _catalog.Find(from.TypeId);
        var outPort = fromDef?.FindOutput(_catalog.Settings(from), fromPort);
        if (outPort is null) return Refuse("INVALID_PORT", "No such socket.", null);
        var kind = outPort.Type is { Form: Sockets.DataForm.Encoded, Cardinality: Sockets.Cardinality.One } ? outPort.Type.Media : (MediaKind?)null;
        if (!PlanInputSocket(to, kind, out var newId, out var settingId, out var value, out _))
        {
            var spec = _catalog.Find(to.TypeId)?.DynamicInput;
            return spec is { IsKinded: true } && kind is null
                ? Refuse("INCOMPATIBLE_CONNECTION", "This socket takes a single video, audio, subtitle, data or attachment stream.", "Use a Separate Streams or Select Stream node to get a single stream.")
                : spec is null ? Refuse("INVALID_PORT", "This node has no socket to add.", null)
                : Refuse("INCOMPATIBLE_CONNECTION", $"A node cannot have more than {spec.Max} sockets.", null);
        }

        // Try the connection against the socket as it would be, without keeping anything.
        var had = to.Settings.TryGetValue(settingId, out var old);
        to.Settings[settingId] = value;
        var check = CanConnect(fromNode, fromPort, toNode, newId);
        if (had) to.Settings[settingId] = old; else to.Settings.Remove(settingId);
        if (!check.Success) return check;

        using var scope = _group is null ? BeginGroup("Connect to new socket") : null;
        AddInputSocket(toNode, kind);
        return TryConnect(fromNode, fromPort, toNode, newId);
    }

    /// <summary>The same for a numbered output (Developer mode): the noodle leaves from a new socket made for it.</summary>
    public ConnectResult TryConnectNewOutput(Guid fromNode, string familyPrefix, Guid toNode, string toPort)
    {
        var from = Workflow.FindNode(fromNode);
        var family = from is null ? null : _catalog.Find(from.TypeId)?.OutputFamilies.FirstOrDefault(f => f.Prefix == familyPrefix && !f.OnlyWhenConnected);
        if (from is null || family is null) return Refuse("INVALID_PORT", "This node has no socket to add.", null);
        var count = family.Count(_catalog.Settings(from));
        if (count >= PortFamily.Max) return Refuse("INVALID_PORT", $"A node cannot have more than {PortFamily.Max} sockets.", null);

        var had = from.Settings.TryGetValue(family.CountSetting, out var old);
        from.Settings[family.CountSetting] = SettingValue.Normalize(count + 1);
        var check = CanConnect(fromNode, family.IdFor(count + 1), toNode, toPort);
        if (had) from.Settings[family.CountSetting] = old; else from.Settings.Remove(family.CountSetting);
        if (!check.Success) return check;

        using var scope = _group is null ? BeginGroup("Connect from new socket") : null;
        AddSocket(fromNode, familyPrefix);
        return TryConnect(fromNode, family.IdFor(count + 1), toNode, toPort);
    }

    private void SetRaw(NodeInstance node, string settingId, object? value, string name)
    {
        var had = node.Settings.TryGetValue(settingId, out var old);
        Do(name, () => node.Settings[settingId] = value, () => { if (had) node.Settings[settingId] = old; else node.Settings.Remove(settingId); });
    }

    /// <summary>
    /// Removes one socket the user added (from the node's N panel): its noodle is disconnected, and the sockets after it move up one place
    /// with their noodles (a node's sockets are numbered). One undo step. Works for a DAS input and for a numbered output (Developer mode).
    /// </summary>
    public bool RemoveSocketById(Guid nodeId, string portId)
    {
        var node = Require(nodeId);
        var def = _catalog.Find(node.TypeId);
        if (def is null) return false;
        var reader = _catalog.Settings(node);

        var rename = new Dictionary<string, string>();
        bool inputSide;
        string settingId; object? value; string label;

        if (def.DynamicInput is { } spec && spec.CurrentIds(reader).Contains(portId))
        {
            inputSide = true; settingId = spec.Setting;
            var ids = spec.CurrentIds(reader).ToList();
            if (spec.IsKinded)
            {
                TryParseKindedOrFail(portId, out var kind, out var number);
                foreach (var id in ids)
                    if (DynamicInputSpec.TryParseKinded(id, out var k, out var n) && k == kind && n > number)
                        rename[id] = DynamicInputSpec.PrefixOf(k) + (n - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var left = ids.Where(i => i != portId).Select(i => rename.GetValueOrDefault(i, i)).ToList();
                value = left.Count == 0 ? DynamicInputSpec.EmptyList : string.Join(",", left);
            }
            else
            {
                var at = ids.IndexOf(portId);
                for (var j = at + 1; j < ids.Count; j++) rename[ids[j]] = ids[j - 1];
                value = SettingValue.Normalize(ids.Count - 1);
            }
            label = $"Remove {spec.Noun} socket";
        }
        else if (def.OutputFamilies.FirstOrDefault(f => !f.OnlyWhenConnected && f.TryParse(portId, out _)) is { } family)
        {
            inputSide = false; settingId = family.CountSetting;
            family.TryParse(portId, out var number);
            var count = family.Count(reader);
            if (number > count) return false;
            for (var j = number + 1; j <= count; j++) rename[family.IdFor(j)] = family.IdFor(j - 1);
            value = SettingValue.Normalize(count - 1);
            label = $"Remove {family.DisplayName.ToLowerInvariant()} socket";
        }
        else return false;

        bool Touches(Connection c) => inputSide ? c.ToNode == nodeId : c.FromNode == nodeId;
        string PortOf(Connection c) => inputSide ? c.ToPort : c.FromPort;
        var dropped = Workflow.Connections.Where(c => Touches(c) && PortOf(c) == portId).ToList();
        var moved = Workflow.Connections.Where(c => Touches(c) && rename.ContainsKey(PortOf(c))).ToList();
        var replacements = moved.Select(c => new Connection
        {
            Id = c.Id, FromNode = c.FromNode, ToNode = c.ToNode, Order = c.Order, Waypoints = c.Waypoints,
            FromPort = inputSide ? c.FromPort : rename[c.FromPort], ToPort = inputSide ? rename[c.ToPort] : c.ToPort,
        }).ToList();

        var had = node.Settings.TryGetValue(settingId, out var old);
        var namesBefore = new Dictionary<string, string>(node.PortNames);
        var namesAfter = new Dictionary<string, string>();
        foreach (var kv in namesBefore)
        {
            if (kv.Key == portId) continue;                                   // the removed socket's name goes with it
            namesAfter[rename.TryGetValue(kv.Key, out var moved2) ? moved2 : kv.Key] = kv.Value;
        }
        void SetNames(Dictionary<string, string> names) { node.PortNames.Clear(); foreach (var kv in names) node.PortNames[kv.Key] = kv.Value; }
        Do(label,
            () =>
            {
                foreach (var c in dropped.Concat(moved)) Workflow.RemoveConnection(c.Id);
                foreach (var c in replacements) Workflow.AddExistingConnection(c);
                node.Settings[settingId] = value;
                SetNames(namesAfter);
            },
            () =>
            {
                foreach (var c in replacements) Workflow.RemoveConnection(c.Id);
                foreach (var c in dropped.Concat(moved).OrderBy(c => c.Order)) Workflow.AddExistingConnection(c);
                if (had) node.Settings[settingId] = old; else node.Settings.Remove(settingId);
                SetNames(namesBefore);
            });
        return true;
    }

    private static void TryParseKindedOrFail(string id, out MediaKind kind, out int number)
    {
        if (!DynamicInputSpec.TryParseKinded(id, out kind, out number)) throw new ArgumentException($"'{id}' is not a stream socket id.", nameof(id));
    }

    // ------------------------------------------------------------------ Blender / Node Wrangler style linking

    /// <summary>
    /// Connects <paramref name="from"/> to <paramref name="to"/> the way Node Wrangler's "Make Links" does: the first output of
    /// <paramref name="from"/> that can feed an input of <paramref name="to"/>. An input that already has a wire is skipped unless
    /// <paramref name="replace"/> is set. One undo step. Returns the new connection, or null when nothing fits.
    /// </summary>
    public Connection? LinkNodes(Guid from, Guid to, bool replace = false)
    {
        var a = Require(from); var b = Require(to);
        if (from == to) return null;
        var aDef = _catalog.Find(a.TypeId); var bDef = _catalog.Find(b.TypeId);
        if (aDef is null || bDef is null) return null;
        var outputs = aDef.GetOutputs(_catalog.Settings(a)).Where(p => !p.IsValue).ToList();
        var inputs = bDef.GetInputs(_catalog.Settings(b)).Where(p => !p.IsValue).ToList();
        foreach (var o in outputs)
            foreach (var i in inputs)
            {
                if (!SocketCompatibility.Check(o.Type, i.Type).IsCompatible) continue;
                var taken = Workflow.IncomingTo(to, i.Id).Any();
                if (taken && !i.AllowMultiple && !replace) continue;
                if (Workflow.IncomingTo(to, i.Id).Any(c => c.FromNode == from && c.FromPort == o.Id)) continue;
                var result = TryConnect(from, o.Id, to, i.Id);
                if (result.Success) return result.Connection;
            }
        return null;
    }

    /// <summary>
    /// Deletes nodes and joins what fed each one to what it fed (Blender's Ctrl+X, "delete with reconnect"): every output takes over the
    /// first connected input of a compatible type. One undo step. Returns how many wires were rejoined.
    /// </summary>
    public int RemoveNodesReconnecting(IEnumerable<Guid> ids)
    {
        var list = ids.Distinct().Where(id => Workflow.FindNode(id) is not null).ToList();
        if (list.Count == 0) return 0;
        var joined = 0;
        using (BeginGroup(list.Count == 1 ? "Delete and reconnect" : "Delete nodes and reconnect"))
        {
            foreach (var id in list)
            {
                var node = Workflow.FindNode(id);
                var def = node is null ? null : _catalog.Find(node.TypeId);
                if (node is null || def is null) continue;
                var settings = _catalog.Settings(node);
                var inputs = def.GetInputs(settings).Where(p => !p.IsValue && Workflow.IncomingTo(id, p.Id).Any()).ToList();
                foreach (var output in def.GetOutputs(settings).Where(p => !p.IsValue))
                {
                    var source = inputs.FirstOrDefault(i => SocketCompatibility.Check(i.Type, output.Type).IsCompatible);
                    var feed = source is null ? null : Workflow.IncomingTo(id, source.Id).OrderBy(c => c.Order).FirstOrDefault();
                    if (feed is null) continue;
                    foreach (var outgoing in Workflow.Connections.Where(c => c.FromNode == id && c.FromPort == output.Id).OrderBy(c => c.Order).ToList())
                        if (TryConnect(feed.FromNode, feed.FromPort, outgoing.ToNode, outgoing.ToPort).Success) joined++;
                }
                RemoveNodes(new[] { id });
            }
        }
        return joined;
    }

    /// <summary>
    /// Alt + drag: takes the nodes out of the graph without deleting them. Every line between a node of the set and a node outside it
    /// is cut; where a node sat in a chain, what fed it is rejoined to what it fed (as Ctrl+X does), so pulling a node out of the
    /// middle leaves the rest connected. Lines between nodes of the set stay. One undo step (or part of the surrounding group).
    /// Returns how many lines were cut.
    /// </summary>
    public int DetachNodes(IEnumerable<Guid> ids)
    {
        var set = ids.Distinct().Where(id => Workflow.FindNode(id) is not null).ToHashSet();
        if (set.Count == 0) return 0;
        var boundary = Workflow.Connections.Where(c => set.Contains(c.FromNode) != set.Contains(c.ToNode)).ToList();
        if (boundary.Count == 0) return 0;
        using var scope = _group is null ? BeginGroup(set.Count == 1 ? "Detach node" : "Detach nodes") : null;
        var bridges = new List<(Guid FromNode, string FromPort, Guid ToNode, string ToPort)>();
        foreach (var id in set)
        {
            var node = Workflow.FindNode(id);
            var def = node is null ? null : _catalog.Find(node.TypeId);
            if (node is null || def is null) continue;
            var settings = _catalog.Settings(node);
            foreach (var output in def.GetOutputs(settings).Where(p => !p.IsValue))
            {
                var outgoing = boundary.Where(c => c.FromNode == id && c.FromPort == output.Id).OrderBy(c => c.Order).ToList();
                if (outgoing.Count == 0) continue;
                var feeds = def.GetInputs(settings).Where(p => !p.IsValue && SocketCompatibility.Check(p.Type, output.Type).IsCompatible)
                    .SelectMany(p => boundary.Where(c => c.ToNode == id && c.ToPort == p.Id).OrderBy(c => c.Order)).ToList();
                if (feeds.Count == 0) continue;
                var feed = feeds[0];
                foreach (var o in outgoing) bridges.Add((feed.FromNode, feed.FromPort, o.ToNode, o.ToPort));
            }
        }
        foreach (var c in boundary) Disconnect(c.Id);
        foreach (var b in bridges) TryConnect(b.FromNode, b.FromPort, b.ToNode, b.ToPort);
        return boundary.Count;
    }

    /// <summary>
    /// Drops a node onto a line: the line is replaced by <paramref name="inPort"/> taking what fed it and <paramref name="outPort"/>
    /// feeding what it fed. One undo step (or part of the surrounding group). Returns false and changes nothing if either side is refused.
    /// </summary>
    public bool InsertNodeOnConnection(Guid nodeId, Guid connectionId, string inPort, string outPort)
    {
        var c = Workflow.Connections.FirstOrDefault(x => x.Id == connectionId);
        if (c is null || Workflow.FindNode(nodeId) is null || c.FromNode == nodeId || c.ToNode == nodeId) return false;
        var (fn, fp, tn, tp) = (c.FromNode, c.FromPort, c.ToNode, c.ToPort);
        using var scope = _group is null ? BeginGroup("Insert node on line") : null;
        Disconnect(c.Id);
        var first = TryConnect(fn, fp, nodeId, inPort);
        if (first.Success)
        {
            if (TryConnect(nodeId, outPort, tn, tp).Success) return true;
            foreach (var w in Workflow.IncomingTo(nodeId, inPort).ToList()) Disconnect(w.Id);
        }
        TryConnect(fn, fp, tn, tp);                 // put the original line back
        return false;
    }

    /// <summary>Switches Local/Export. Only the target changes: no node, setting or connection is touched.</summary>
    public void SetTarget(TargetProfile target)
    {
        var old = Workflow.Target;
        var next = target.Clone();
        Do("Change target", () => Workflow.Target = next, () => Workflow.Target = old);
    }

    public void SetMode(WorkflowMode mode)
    {
        var next = Workflow.Target.Clone();
        next.Mode = mode;
        SetTarget(next);
    }

    // ---------------------------------------------------------------- connections

    public ConnectResult TryConnect(Guid fromNode, string fromPort, Guid toNode, string toPort)
    {
        var from = Workflow.FindNode(fromNode);
        var to = Workflow.FindNode(toNode);
        if (from is null || to is null)
            return Refuse("NODE_NOT_FOUND", "One of the nodes no longer exists.", null);

        var fromDef = _catalog.Find(from.TypeId);
        var toDef = _catalog.Find(to.TypeId);
        if (fromDef is null || toDef is null)
            return Refuse("UNKNOWN_NODE_TYPE", "Cannot connect a node whose type is not known to this version.", null);

        var outPort = fromDef.FindOutput(_catalog.Settings(from), fromPort);
        var inPort = toDef.GetInputs(_catalog.Settings(to)).FirstOrDefault(p => p.Id == toPort);
        if (outPort is null) return Refuse("INVALID_PORT", $"{fromDef.DisplayName} has no output '{fromPort}'.", null);
        if (inPort is null) return Refuse("INVALID_PORT", $"{toDef.DisplayName} has no input '{toPort}'.", null);

        var compat = SocketCompatibility.Check(outPort.Type, inPort.Type);
        if (!compat.IsCompatible)
        {
            var (msg, hint) = Explanations.ForConnection(compat, outPort.Type, inPort.Type,
                from.Label ?? fromDef.DisplayName, outPort.DisplayName,
                to.Label ?? toDef.DisplayName, inPort.DisplayName);
            return Refuse("INCOMPATIBLE_CONNECTION", msg, hint, $"socket/{outPort.Type.Id}");
        }

        if (Workflow.IncomingTo(toNode, toPort).Any(c => c.FromNode == fromNode && c.FromPort == fromPort))
            return Refuse("ALREADY_CONNECTED", "These two sockets are already connected.", null);

        if (Workflow.WouldCreateCycle(fromNode, toNode))
            return Refuse("CYCLE", "That connection would make the workflow loop back on itself.",
                "A workflow must flow in one direction, from inputs to outputs.");

        // A single-connection input is rewired: the old connection is replaced, and undo brings it back.
        var replaced = inPort.AllowMultiple
            ? new List<Connection>()
            : Workflow.IncomingTo(toNode, toPort).ToList();

        var connectionId = Guid.NewGuid();
        Connection? created = null;
        Do("Connect",
            () =>
            {
                foreach (var r in replaced) Workflow.RemoveConnection(r.Id);
                created = Workflow.AddConnection(fromNode, fromPort, toNode, toPort, connectionId);
            },
            () =>
            {
                Workflow.RemoveConnection(connectionId);
                foreach (var r in replaced.OrderBy(r => r.Order)) Workflow.AddExistingConnection(r);
            });
        return new ConnectResult(true, created, null, replaced);
    }

    public void Disconnect(Guid connectionId)
    {
        var c = Workflow.FindConnection(connectionId);
        if (c is null) return;
        Do("Disconnect", () => Workflow.RemoveConnection(c.Id), () => Workflow.AddExistingConnection(c));
    }

    // ---------------------------------------------------------------- reroute points

    public void AddWaypoint(Guid connectionId, int index, double x, double y)
    {
        var c = Workflow.FindConnection(connectionId) ?? throw new KeyNotFoundException("No such connection.");
        var at = Math.Clamp(index, 0, c.Waypoints.Count);
        Do("Add reroute point", () => c.Waypoints.Insert(at, new Waypoint(x, y)), () => c.Waypoints.RemoveAt(at));
    }

    public void MoveWaypoint(Guid connectionId, int index, double x, double y)
    {
        var c = Workflow.FindConnection(connectionId) ?? throw new KeyNotFoundException("No such connection.");
        if (index < 0 || index >= c.Waypoints.Count) return;
        var old = c.Waypoints[index];
        if (old.X == x && old.Y == y) return;
        Do("Move reroute point", () => c.Waypoints[index] = new Waypoint(x, y), () => c.Waypoints[index] = old);
    }

    public void RemoveWaypoint(Guid connectionId, int index)
    {
        var c = Workflow.FindConnection(connectionId);
        if (c is null || index < 0 || index >= c.Waypoints.Count) return;
        var old = c.Waypoints[index];
        Do("Remove reroute point", () => c.Waypoints.RemoveAt(index), () => c.Waypoints.Insert(index, old));
    }

    /// <summary>
    /// The lines that go through the same reroute point as <paramref name="connectionId"/>'s point number <paramref name="index"/>: lines out of the same
    /// socket whose route is identical up to and including that point. They are one reroute (it is drawn once, moved together and removed together).
    /// The line asked about is always first.
    /// </summary>
    public IReadOnlyList<Connection> LinesSharingWaypoint(Guid connectionId, int index)
    {
        var line = Workflow.Connections.FirstOrDefault(x => x.Id == connectionId);
        if (line is null || index < 0 || index >= line.Waypoints.Count) return Array.Empty<Connection>();
        var result = new List<Connection> { line };
        foreach (var other in Workflow.Connections)
        {
            if (other.Id == line.Id || other.FromNode != line.FromNode || other.FromPort != line.FromPort || other.Waypoints.Count <= index) continue;
            var same = true;
            for (var i = 0; i <= index && same; i++) same = other.Waypoints[i] == line.Waypoints[i];
            if (same) result.Add(other);
        }
        return result;
    }

    /// <summary>Replaces a line's reroute points (one undo step).</summary>
    public void SetWaypoints(Guid connectionId, IReadOnlyList<Waypoint> points)
    {
        var c = Workflow.Connections.FirstOrDefault(x => x.Id == connectionId);
        if (c is null) return;
        var old = c.Waypoints.ToList(); var next = points.ToList();
        Do("Set reroute points", () => { c.Waypoints.Clear(); c.Waypoints.AddRange(next); }, () => { c.Waypoints.Clear(); c.Waypoints.AddRange(old); });
    }

    public void ClearWaypoints(Guid connectionId)
    {
        var c = Workflow.FindConnection(connectionId);
        if (c is null || c.Waypoints.Count == 0) return;
        var old = c.Waypoints.ToList();
        Do("Remove reroute points", () => c.Waypoints.Clear(), () => { c.Waypoints.Clear(); c.Waypoints.AddRange(old); });
    }

    // ---------------------------------------------------------------- frames (groups)

    public FrameBox AddFrame(string title, double x, double y, double width, double height, string color = "blue")
    {
        var frame = new FrameBox { Title = title, X = x, Y = y, Width = Math.Max(40, width), Height = Math.Max(40, height), Color = FrameColors.Normalize(color) };
        var index = Workflow.Frames.Count;
        Do("Add group", () => Workflow.InsertFrameAt(index, frame), () => Workflow.RemoveFrame(frame.Id));
        return frame;
    }

    public void RemoveFrame(Guid id)
    {
        var f = Workflow.FindFrame(id);
        if (f is null) return;
        var index = Workflow.IndexOfFrame(id);
        Do("Remove group", () => Workflow.RemoveFrame(id), () => Workflow.InsertFrameAt(index, f));
    }

    /// <summary>Moves a frame together with the given nodes (and the reroute points between them).</summary>
    public void MoveFrame(Guid id, double dx, double dy, IEnumerable<Guid> nodesInside)
    {
        var f = Workflow.FindFrame(id);
        if (f is null || (dx == 0 && dy == 0)) return;
        var ids = nodesInside.ToList();
        using var scope = _group is null ? BeginGroup("Move group") : null;
        Do("Move group frame", () => { f.X += dx; f.Y += dy; }, () => { f.X -= dx; f.Y -= dy; });
        if (ids.Count > 0) MoveNodes(ids, dx, dy);
    }

    public void ResizeFrame(Guid id, double width, double height)
    {
        var f = Workflow.FindFrame(id);
        if (f is null) return;
        double w = Math.Max(40, width), h = Math.Max(40, height), ow = f.Width, oh = f.Height;
        if (w == ow && h == oh) return;
        Do("Resize group", () => { f.Width = w; f.Height = h; }, () => { f.Width = ow; f.Height = oh; });
    }

    /// <summary>
    /// Makes these nodes the members of a frame (or of no frame when <paramref name="frameId"/> is null). A node is in one frame
    /// at most, so it is taken out of any other. One undo step.
    /// </summary>
    public void SetFrameMembership(IEnumerable<Guid> nodeIds, Guid? frameId)
    {
        var ids = nodeIds.ToHashSet();
        var before = Workflow.Frames.ToDictionary(f => f.Id, f => f.Members.ToList());
        var after = Workflow.Frames.ToDictionary(f => f.Id, f => f.Members.Where(m => !ids.Contains(m)).ToList());
        if (frameId is { } target && after.ContainsKey(target)) after[target].AddRange(ids.Where(i => !after[target].Contains(i)));
        if (before.All(kv => kv.Value.SequenceEqual(after[kv.Key]))) return;
        void Apply(Dictionary<Guid, List<Guid>> state)
        {
            foreach (var f in Workflow.Frames) { f.Members.Clear(); if (state.TryGetValue(f.Id, out var m)) f.Members.AddRange(m); }
        }
        Do("Change group members", () => Apply(after), () => Apply(before));
    }

    /// <summary>Takes every member out of a frame, leaving a plain rectangle of the same size.</summary>
    public void ReleaseFrameMembers(Guid frameId)
    {
        var f = Workflow.FindFrame(frameId);
        if (f is null || f.Members.Count == 0) return;
        var old = f.Members.ToList();
        Do("Release group members", () => f.Members.Clear(), () => { f.Members.Clear(); f.Members.AddRange(old); });
    }

    public void SetFrameTitle(Guid id, string title)
    {
        var f = Workflow.FindFrame(id);
        if (f is null) return;
        var old = f.Title;
        Do("Rename group", () => f.Title = title, () => f.Title = old);
    }

    public void SetFrameColor(Guid id, string color)
    {
        var f = Workflow.FindFrame(id);
        if (f is null) return;
        var old = f.Color; var next = FrameColors.Normalize(color);
        Do("Colour group", () => f.Color = next, () => f.Color = old);
    }

    // ---------------------------------------------------------------- snippets (templates, clipboard)

    /// <summary>
    /// Adds a copy of a snippet with its top-left corner at (x, y): new ids everywhere, connections, reroute points and frames kept.
    /// Returns the new nodes. One undo step.
    /// </summary>
    public IReadOnlyList<NodeInstance> InsertSnippet(Workflow snippet, double x, double y, string name = "Insert group")
    {
        var (left, top) = Snippets.TopLeft(snippet);
        double dx = x - left, dy = y - top;
        var map = new Dictionary<Guid, NodeInstance>();
        foreach (var n in snippet.Nodes)
        {
            var copy = n.CloneWithNewId();
            copy.X = n.X + dx; copy.Y = n.Y + dy;
            map[n.Id] = copy;
        }
        var lines = snippet.Connections.Where(c => map.ContainsKey(c.FromNode) && map.ContainsKey(c.ToNode)).OrderBy(c => c.Order).Select(c => (c, id: Guid.NewGuid())).ToList();
        var frames = snippet.Frames.Select(f =>
        {
            var copy = f.Clone(); copy.X += dx; copy.Y += dy;
            copy.Members.Clear();
            foreach (var id in f.Members) if (map.TryGetValue(id, out var made)) copy.Members.Add(made.Id);
            return copy;
        }).ToList();
        var made = new List<Connection>();
        Do(name,
            () =>
            {
                made.Clear();
                foreach (var f in frames) Workflow.AddFrame(f);
                foreach (var n in map.Values) Workflow.AddNode(n);
                foreach (var (c, id) in lines)
                {
                    var created = Workflow.AddConnection(map[c.FromNode].Id, c.FromPort, map[c.ToNode].Id, c.ToPort, id);
                    foreach (var w in c.Waypoints) created.Waypoints.Add(new Waypoint(w.X + dx, w.Y + dy));
                    made.Add(created);
                }
            },
            () =>
            {
                foreach (var c in made) Workflow.RemoveConnection(c.Id);
                foreach (var n in map.Values) Workflow.RemoveNode(n.Id);
                foreach (var f in frames) Workflow.RemoveFrame(f.Id);
            });
        return map.Values.ToList();
    }

    // ---------------------------------------------------------------- bridges

    /// <summary>
    /// Like <see cref="TryConnect"/>, but when the two sockets differ only by a conversion that a bridge node performs
    /// (a clip into frames, frames into a clip's picture) the bridge is added between them. Everything is one undo step.
    /// <see cref="ConnectResult.Replaced"/> is unchanged; <paramref name="bridge"/> is the node that was added, if any.
    /// </summary>
    public ConnectResult TryConnectWithBridge(Guid fromNode, string fromPort, Guid toNode, string toPort, out NodeInstance? bridge)
    {
        bridge = null;
        var direct = CanConnect(fromNode, fromPort, toNode, toPort);
        if (direct.Success) return TryConnect(fromNode, fromPort, toNode, toPort);

        var from = Workflow.FindNode(fromNode); var to = Workflow.FindNode(toNode);
        var fromDef = from is null ? null : _catalog.Find(from.TypeId);
        var toDef = to is null ? null : _catalog.Find(to.TypeId);
        var outPort = fromDef?.FindOutput(_catalog.Settings(from!), fromPort);
        var inPort = toDef?.GetInputs(_catalog.Settings(to!)).FirstOrDefault(p => p.Id == toPort);
        if (from is null || to is null || outPort is null || inPort is null || Workflow.WouldCreateCycle(fromNode, toNode)) return direct;

        foreach (var (candidate, bIn, bOut) in BridgeCandidates(outPort, inPort))
        {
            NodeInstance? added = null;
            ConnectResult? last = null;
            using (var scope = _group is null ? BeginGroup($"Connect through {candidate.DisplayName}") : null)
            {
                var midX = (from.X + to.X) / 2; var midY = (from.Y + to.Y) / 2;
                added = AddNode(candidate.TypeId, midX, midY);
                var first = TryConnect(fromNode, fromPort, added.Id, bIn.Id);
                last = first.Success ? TryConnect(added.Id, bOut.Id, toNode, toPort) : first;
            }
            if (last is { Success: true }) { bridge = added; return last; }
            Undo();   // the group collapsed into a single step; take it back
            _redo.Clear();
        }
        return direct;
    }

    private IEnumerable<(NodeDefinition Def, PortDefinition In, PortDefinition Out)> BridgeCandidates(PortDefinition outPort, PortDefinition inPort)
    {
        foreach (var candidate in _catalog.All.Where(d => d.IsBridge).OrderBy(d => d.DisplayName))
        {
            var cs = SettingsReader.For(new NodeInstance { TypeId = candidate.TypeId }, candidate);
            var bIn = candidate.GetInputs(cs).FirstOrDefault(p => SocketCompatibility.Check(outPort.Type, p.Type).IsCompatible);
            var bOut = candidate.GetOutputs(cs).FirstOrDefault(p => SocketCompatibility.Check(p.Type, inPort.Type).IsCompatible);
            if (bIn is not null && bOut is not null) yield return (candidate, bIn, bOut);
        }
    }

    /// <summary>The bridge node type that would be inserted to connect these two sockets, or null when they connect directly or no bridge helps.</summary>
    public NodeDefinition? FindBridge(Guid fromNode, string fromPort, Guid toNode, string toPort)
    {
        if (CanConnect(fromNode, fromPort, toNode, toPort).Success) return null;
        var from = Workflow.FindNode(fromNode); var to = Workflow.FindNode(toNode);
        if (from is null || to is null || Workflow.WouldCreateCycle(fromNode, toNode)) return null;
        var fromDef = _catalog.Find(from.TypeId); var toDef = _catalog.Find(to.TypeId);
        var outPort = fromDef?.FindOutput(_catalog.Settings(from), fromPort);
        var inPort = toDef?.GetInputs(_catalog.Settings(to)).FirstOrDefault(p => p.Id == toPort);
        if (outPort is null || inPort is null) return null;
        foreach (var (def, _, _) in BridgeCandidates(outPort, inPort)) return def;
        return null;
    }

    /// <summary>Whether two sockets could be connected directly, without changing anything.</summary>
    public ConnectResult CanConnect(Guid fromNode, string fromPort, Guid toNode, string toPort)
    {
        var from = Workflow.FindNode(fromNode); var to = Workflow.FindNode(toNode);
        if (from is null || to is null) return Refuse("NODE_NOT_FOUND", "One of the nodes no longer exists.", null);
        var fromDef = _catalog.Find(from.TypeId); var toDef = _catalog.Find(to.TypeId);
        if (fromDef is null || toDef is null) return Refuse("UNKNOWN_NODE_TYPE", "Unknown node type.", null);
        var outPort = fromDef.FindOutput(_catalog.Settings(from), fromPort);
        var inPort = toDef.GetInputs(_catalog.Settings(to)).FirstOrDefault(p => p.Id == toPort);
        if (outPort is null || inPort is null) return Refuse("INVALID_PORT", "No such socket.", null);
        var compat = SocketCompatibility.Check(outPort.Type, inPort.Type);
        if (!compat.IsCompatible)
        {
            var (msg, hint) = Explanations.ForConnection(compat, outPort.Type, inPort.Type,
                from.Label ?? fromDef.DisplayName, outPort.DisplayName, to.Label ?? toDef.DisplayName, inPort.DisplayName);
            return Refuse("INCOMPATIBLE_CONNECTION", msg, hint, $"socket/{outPort.Type.Id}");
        }
        if (Workflow.WouldCreateCycle(fromNode, toNode)) return Refuse("CYCLE", "That connection would make the workflow loop back on itself.", null);
        return new ConnectResult(true);
    }

    // ---------------------------------------------------------------- helpers

    private NodeInstance Require(Guid id) =>
        Workflow.FindNode(id) ?? throw new KeyNotFoundException($"No node with id {id}.");

    private static ConnectResult Refuse(string code, string message, string? hint, string? docId = null) =>
        new(false, null, new Diagnostic(code, Severity.Error, message, hint, DocId: docId));
}
