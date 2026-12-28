using NodeEditor.Core.Library;
using System.Collections.ObjectModel;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;
using NodeEditor.Media.Capabilities;

namespace NodeEditor.Presentation;

/// <summary>
/// Everything the node canvas shows and does, with no UI toolkit involved: nodes and connections with
/// positions, selection, moving, dragging new connections with live "can I drop here?" feedback,
/// undo/redo and live validation. A window only draws this and forwards pointer events.
/// </summary>
public sealed partial class CanvasViewModel : ObservableObject
{
    private readonly NodeCatalog _catalog;
    private readonly BackgroundMediaInfo _media;
    private readonly HashSet<Guid> _selected = new();
    private IDisposable? _moveScope;
    private ConnectionDraft? _draft;
    private string _status = "";
    private FfmpegCapabilities? _capabilities;

    public CanvasViewModel(WorkflowEditor editor, NodeCatalog catalog, HelpService help, BackgroundMediaInfo media)
    {
        Editor = editor; _catalog = catalog; Help = help; _media = media;
        help.Target = () => Workflow.Target;
        Editor.Changed += Refresh;
        _media.Updated += () => UiInvoke(() => { Refresh(); Revalidate(); MediaUpdated?.Invoke(); });   // the file's streams decide which sockets are drawn
        Refresh();
    }

    public WorkflowEditor Editor { get; }
    public Workflow Workflow => Editor.Workflow;
    public HelpService Help { get; }
    public NodeCatalog Catalog => _catalog;

    /// <summary>The shell sets this to marshal to its UI thread (background probing finishes elsewhere).</summary>
    public Action<Action> UiInvoke { get; set; } = a => a();

    public ObservableCollection<NodeViewModel> Nodes { get; } = new();
    public ObservableCollection<ConnectionViewModel> Connections { get; } = new();
    public ObservableCollection<IssueViewModel> Issues { get; } = new();
    public ValidationReport Report { get; private set; } = new();

    public event Action? SelectionChanged;
    /// <summary>Raised after the streams or length of a file became known (what Trim's times and similar numbers depend on).</summary>
    public event Action? MediaUpdated;

    /// <summary>Raised whenever anything the canvas draws has changed. A renderer just redraws.</summary>
    public event Action? Invalidated;
    private void Invalidate() => Invalidated?.Invoke();

    /// <summary>Redraw after something outside the graph changed what a node shows (an inspection result).</summary>
    public void Redraw() => Invalidate();

    public string Status { get => _status; private set => Set(ref _status, value); }
    /// <summary>The last pair of sockets the user tried to connect and was refused, so "why?" can be answered without asking again.</summary>
    public (PortViewModel From, PortViewModel To)? LastRefused { get; private set; }
    public ConnectionDraft? Draft { get => _draft; private set => Set(ref _draft, value); }

    public FfmpegCapabilities? Capabilities
    {
        get => _capabilities;
        set { _capabilities = value; Help.Capabilities = value; RefreshSettingAvailability(); Revalidate(); }
    }

    public int ErrorCount => Report.Errors.Count();
    public int WarningCount => Report.Warnings.Count();

    // ------------------------------------------------------------------ refresh

    public void Refresh()
    {
        _runtime = null;                                   // the numbers only compiling can tell are worked out again when next needed
        var desired = new List<NodeViewModel>();
        var existing = Nodes.ToDictionary(n => n.Id);
        foreach (var node in Workflow.Nodes)
        {
            if (!existing.TryGetValue(node.Id, out var vm))
            {
                vm = new NodeViewModel(node, _catalog.Find(node.TypeId));
            }
            vm.Title = string.IsNullOrWhiteSpace(node.Label) ? vm.TypeName : node.Label!;
            vm.Quick = vm.Definition is null
                ? $"This workflow uses a node type ('{node.TypeId}') this version doesn't know. It is kept as it is and will be saved unchanged."
                : Help.Quick(vm.Definition.DocId, vm.Definition.DisplayName);
            RebuildPortsIfNeeded(vm);
            RefreshNodeSettings(vm);
            desired.Add(vm);
        }
        // The stacking order lives in this list (later = in front). It is not the document's order: nodes already here keep their place, new ones go in front.
        var place = Nodes.Select((n, i) => (n.Id, i)).ToDictionary(t => t.Id, t => t.i);
        desired = desired.OrderBy(n => place.TryGetValue(n.Id, out var i) ? i : int.MaxValue).ToList();
        Sync(Nodes, desired);

        _selected.RemoveWhere(id => desired.All(n => n.Id != id));
        foreach (var n in desired) n.IsSelected = _selected.Contains(n.Id);

        foreach (var n in desired) n.RefreshGeometry();
        RefreshConnections(desired);
        SyncFrames();

        RequestProbes();
        Revalidate();
        Raise(nameof(CanUndo)); Raise(nameof(CanRedo));
        Raise(nameof(UndoName)); Raise(nameof(RedoName));
        SelectionChanged?.Invoke();
        if (Draft is not null) UpdatePortStates();
        Invalidate();
    }

    private IReadOnlyDictionary<(Guid Node, string Port), object?>? _runtime;

    /// <summary>
    /// The numbers only the compiler can know (a Trim's Start time and End time) for every socket of that kind that has a noodle on it,
    /// worked out from the files inspected so far. Cheap when no such noodle exists; recomputed after every change.
    /// </summary>
    public IReadOnlyDictionary<(Guid Node, string Port), object?> RuntimeNumbers
    {
        get
        {
            if (_runtime is not null) return _runtime;
            try { return _runtime = new Ffmpeg.FfmpegCompiler(_catalog).RuntimeNumbers(Workflow, new Ffmpeg.CompileOptions { Media = _media, Capabilities = Environment.Capabilities }); }
            catch { return _runtime = new Dictionary<(Guid Node, string Port), object?>(); }
        }
    }

    /// <summary>The node's settings as they are now: what is typed, except where a socket brings a value (including a Trim's times).</summary>
    public Core.Nodes.SettingsReader SettingsOf(NodeInstance node) =>
        Workflow.IncomingTo(node.Id).Any() ? _catalog.Settings(Workflow, node, RuntimeNumbers) : _catalog.Settings(Workflow, node);

    /// <summary>The id of the dynamic add socket's stand-in port. No workflow connection ever uses it.</summary>
    internal const string DasId = "\u0001add";

    private void RebuildPortsIfNeeded(NodeViewModel vm)
    {
        if (vm.Definition is null) return;
        var settings = _catalog.Settings(Workflow, vm.Node);          // what is connected to a field's socket counts as its value
        var inputs = vm.Definition.GetInputs(settings);
        // Which output sockets are drawn: what the inspected file has (Studio mode) or what the author declared (Developer mode).
        var path = settings.OptionalString("path");
        // A Separate Streams node counts the streams of whichever file its bundle came from; a source counts its own.
        var info = vm.Definition.CountsFromInput is { } bundle
            ? UpstreamMedia.Find(Workflow, _catalog, p => _media.Get(p), vm.Id, bundle)
            : path is null ? null : _media.Get(path);
        var outputs = PortVisibility.Outputs(vm.Definition, settings, Mode, info, PortVisibility.ConnectedOutputs(Workflow, vm.Id));
        // Dynamic add sockets: one under the last grown input, and (Developer mode) one under the numbered stream outputs.
        var spec = vm.Definition.DynamicInput;
        var inputDas = spec is not null && spec.CurrentIds(settings).Count < spec.Max
            ? new PortDefinition(DasId, "", spec.DasType, Optional: true) { Help = "Dynamic socket." } : null;
        var outputFamily = Mode == WorkflowMode.Export
            ? vm.Definition.OutputFamilies.FirstOrDefault(f => !f.OnlyWhenConnected && f.Count(settings) < PortFamily.Max) : null;
        var outputDas = outputFamily is null ? null : new PortDefinition(DasId, "", outputFamily.Port(outputFamily.Count(settings) + 1).Type, Optional: true) { Help = "Dynamic socket." };
        var inputList = inputs.ToList();
        var dasAt = inputList.Count;
        if (spec is not null && inputDas is not null)
        {
            var grown = spec.CurrentIds(settings).ToHashSet();
            dasAt = inputList.FindLastIndex(p => grown.Contains(p.Id)) + 1;
            inputList.Insert(dasAt, inputDas);
        }
        var outputList = outputs.ToList();
        if (outputDas is not null) outputList.Add(outputDas);
        var signature = string.Join(";", inputList.Select(p => $"i:{p.Id}:{p.Type.Id}:{p.DisplayName}"))
                      + "|" + string.Join(";", outputList.Select(p => $"o:{p.Id}:{p.Type.Id}:{p.DisplayName}"));
        if (signature == vm.PortSignature) return;

        string Tip(PortDefinition p, bool isInput)
        {
            var quick = Help.Quick(p.ResolveDocId(vm.TypeId, isInput), p.DisplayName);
            var a = p.Type.Appearance;
            if (p.IsValue)
                return $"{quick}\n{a.DisplayName} socket" + (p.SettingId is null ? "" : ": connect a node here to fill in the field next to it; the field then shows what arrives") + (p.Optional && p.SettingId is null ? " (optional)" : "");
            var extra = p.Optional ? " (optional)" : "";
            return $"{quick}\n{a.DisplayName}: {(a.Cardinality == NodeEditor.Core.Sockets.Cardinality.Many ? "a collection (combined)" : "an individual item")}{extra}";
        }

        const string DasTip = "Dynamic socket (dashed): connect a noodle here and a new socket is made for it, with a new dashed socket below.\nSockets are removed from the N panel; disconnecting a noodle keeps its socket.";
        vm.Inputs = inputList.Select((p, i) => new PortViewModel(vm, p, i, true) { Tooltip = p.Id == DasId ? DasTip : Tip(p, true), IsDynamicAdd = p.Id == DasId }).ToList();
        vm.Outputs = outputList.Select((p, i) => new PortViewModel(vm, p, i, false)
            { Tooltip = p.Id == DasId ? DasTip : Tip(p, false), IsDynamicAdd = p.Id == DasId, DasFamily = p.Id == DasId ? outputFamily?.Prefix : null }).ToList();
        vm.PortSignature = signature;
    }

    private void RefreshConnections(List<NodeViewModel> nodes)
    {
        var byId = nodes.ToDictionary(n => n.Id);
        var existing = Connections.ToDictionary(c => c.Id);
        var desired = new List<ConnectionViewModel>();

        foreach (var n in nodes)
            foreach (var p in n.Inputs.Concat(n.Outputs)) p.IsConnected = false;

        var lines = new List<ConnectionViewModel>();
        foreach (var c in Workflow.Connections)
        {
            if (!existing.TryGetValue(c.Id, out var vm)) vm = new ConnectionViewModel(c);
            vm.From = byId.GetValueOrDefault(c.FromNode)?.Outputs.FirstOrDefault(p => p.Id == c.FromPort);
            vm.To = byId.GetValueOrDefault(c.ToNode)?.Inputs.FirstOrDefault(p => p.Id == c.ToPort);
            vm.IsBroken = vm.From is null || vm.To is null;
            if (vm.From is not null) vm.From.IsConnected = true;
            if (vm.To is not null) vm.To.IsConnected = true;
            lines.Add(vm);
        }

        // Which sockets are connected decides where a collapsed node puts them, so geometry is settled before the lines are drawn.
        foreach (var n in nodes) n.RefreshGeometry();
        RefitFrames();

        // Several noodles into one pill socket fan out along it, in the order they were connected.
        var fan = lines.Where(l => l.To is { AllowsMultiple: true }).GroupBy(l => l.To!).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var vm in lines)
        {
            var a = vm.From ?? vm.To;
            var b = vm.To ?? vm.From;
            if (a is not null && b is not null)
            {
                var endY = b.Y;
                if (vm.To is { AllowsMultiple: true } pill && vm.From is not null && fan.TryGetValue(pill, out var group))
                    endY += NodeLayout.PillOffset(group.IndexOf(vm), group.Count);
                vm.SetEndpoints(a.X, a.Y, b.X, endY);
            }
            desired.Add(vm);
        }
        Sync(Connections, desired);
    }

    private static void Sync<T>(ObservableCollection<T> target, List<T> desired) where T : class
    {
        for (var i = target.Count - 1; i >= 0; i--)
            if (!desired.Contains(target[i])) target.RemoveAt(i);
        for (var i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i])) continue;
            var at = target.IndexOf(desired[i]);
            if (at >= 0) target.Move(at, i); else target.Insert(i, desired[i]);
        }
    }

    private void RequestProbes()
    {
        foreach (var n in Workflow.Nodes.Where(n => n.TypeId == "media.input"))
        {
            var path = _catalog.Settings(Workflow, n).OptionalString("path");
            if (path is not null && File.Exists(path)) _media.Request(path);
        }
    }

    // ------------------------------------------------------------------ validation

    public ValidationEnvironment Environment => new()
    {
        Catalog = _catalog,
        Media = _media,
        Capabilities = Workflow.Target.Mode == WorkflowMode.Local ? _capabilities : null,
    };

    public void Revalidate()
    {
        Report = WorkflowValidator.Validate(Workflow, Environment);

        foreach (var n in Nodes)
        {
            var items = Report.ForNode(n.Id).OrderByDescending(d => d.Severity).ToList();
            n.Diagnostics = items;
            n.Severity = items.Count == 0 ? null : items.Max(d => d.Severity);
        }
        foreach (var c in Connections)
        {
            var items = Report.Items.Where(d => d.ConnectionId == c.Id).ToList();
            c.Severity = items.Count == 0 ? null : items.Max(d => d.Severity);
        }

        Issues.Clear();
        foreach (var d in Report.Items.OrderByDescending(d => d.Severity))
            Issues.Add(new IssueViewModel
            {
                Diagnostic = d,
                NodeTitle = d.NodeId is { } id ? Nodes.FirstOrDefault(n => n.Id == id)?.Title ?? "" : "",
            });
        Raise(nameof(ErrorCount)); Raise(nameof(WarningCount)); Raise(nameof(Report));
        Invalidate();
    }

    // ------------------------------------------------------------------ selection

    public IReadOnlyList<NodeViewModel> SelectedNodes => Nodes.Where(n => n.IsSelected).ToList();
    public IReadOnlyCollection<Guid> SelectedIds => _selected;

    public void Select(NodeViewModel? node, bool additive = false)
    {
        if (!additive) _selected.Clear();
        if (node is not null)
        {
            if (additive && !_selected.Add(node.Id)) _selected.Remove(node.Id);
            else _selected.Add(node.Id);
        }
        ApplySelection();
    }

    public void SelectAll() { _selected.Clear(); foreach (var n in Nodes) _selected.Add(n.Id); ApplySelection(); }
    public void ClearSelection() { _selected.Clear(); ApplySelection(); }

    /// <summary>Rubber-band selection: every node that overlaps the rectangle.</summary>
    public void SelectInRect(double x1, double y1, double x2, double y2, bool additive = false)
    {
        double l = Math.Min(x1, x2), r = Math.Max(x1, x2), t = Math.Min(y1, y2), b = Math.Max(y1, y2);
        if (!additive) _selected.Clear();
        foreach (var n in Nodes)
            if (n.X <= r && n.Right >= l && n.Y <= b && n.Bottom >= t) _selected.Add(n.Id);
        ApplySelection();
    }

    /// <summary>Puts the selected nodes in front of all others (keeping their order among themselves). It stays that way until another node is selected.</summary>
    private void BringSelectionToFront()
    {
        if (_selected.Count == 0 || Nodes.Count < 2) return;
        var chosen = Nodes.Where(n => _selected.Contains(n.Id)).ToList();
        var tail = Nodes.Skip(Nodes.Count - chosen.Count).ToList();
        if (chosen.SequenceEqual(tail)) return;
        foreach (var n in chosen) Nodes.Move(Nodes.IndexOf(n), Nodes.Count - 1);
    }

    private void ApplySelection()
    {
        if (_selected.Count > 0) ClearFrameSelection();
        BringSelectionToFront();
        foreach (var n in Nodes) n.IsSelected = _selected.Contains(n.Id);
        SelectionChanged?.Invoke();
        Invalidate();
    }

    /// <summary>The node under a canvas point, topmost first (later nodes draw on top).</summary>
    public NodeViewModel? NodeAt(double x, double y) => Nodes.LastOrDefault(n => n.Contains(x, y));

    /// <summary>The socket under a canvas point, within a comfortable grab radius.</summary>
    public PortViewModel? PortAt(double x, double y, double radius = NodeLayout.PortHitRadius)
    {
        PortViewModel? best = null; var bestDistance = double.MaxValue;
        for (var i = 0; i < Nodes.Count; i++)
        {
            var n = Nodes[i];
            foreach (var p in n.Inputs.Concat(n.Outputs))
            {
                if (!p.IsShown) continue;
                // a socket lying under a node that is in front of its own node cannot be grabbed
                var hidden = false;
                for (var j = i + 1; j < Nodes.Count && !hidden; j++) hidden = Nodes[j].Contains(p.X, p.Y);
                if (hidden) continue;
                // a pill socket is a short vertical bar: distance is measured to the bar, not to its middle
                var along = p.IsInput && p.AllowsMultiple ? Math.Max(0, Math.Abs(p.Y - y) - (NodeLayout.PillHeight / 2 - NodeLayout.PortRadius)) : Math.Abs(p.Y - y);
                var d = Math.Sqrt((p.X - x) * (p.X - x) + along * along);
                if (d <= radius && d < bestDistance) { best = p; bestDistance = d; }
            }
        }
        return best;
    }

    /// <summary>The connection line passing within <paramref name="tolerance"/> of a canvas point (for click-to-delete and highlighting).</summary>
    public ConnectionViewModel? ConnectionAt(double x, double y, double tolerance = 6) => ConnectionHit(x, y, tolerance)?.Connection;

    /// <summary>The line near a point, and which of its curves (0 = the first stretch after the output) is nearest.</summary>
    public (ConnectionViewModel Connection, int Segment)? ConnectionHit(double x, double y, double tolerance = 6)
    {
        (ConnectionViewModel, int)? best = null; var bestDistance = tolerance;
        foreach (var c in Connections)
        {
            if (c.IsBroken) continue;
            for (var s = 0; s < c.Segments.Count; s++)
            {
                var seg = c.Segments[s];
                double px = seg.X1, py = seg.Y1;
                for (var i = 1; i <= 24; i++)
                {
                    var (qx, qy) = seg.At(i / 24.0);
                    var d = DistanceToSegment(x, y, px, py, qx, qy);
                    if (d <= bestDistance) { best = (c, s); bestDistance = d; }
                    px = qx; py = qy;
                }
            }
        }
        return best;
    }

    private static double DistanceToSegment(double x, double y, double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        var len2 = dx * dx + dy * dy;
        var t = len2 == 0 ? 0 : Math.Clamp(((x - x1) * dx + (y - y1) * dy) / len2, 0, 1);
        double cx = x1 + t * dx, cy = y1 + t * dy;
        return Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
    }

    // ------------------------------------------------------------------ editing

    public bool CanUndo => Editor.CanUndo;
    public bool CanRedo => Editor.CanRedo;
    public string? UndoName => Editor.NextUndoName;
    public string? RedoName => Editor.NextRedoName;

    public NodeViewModel? AddNode(string typeId, double x, double y)
    {
        var node = Editor.AddNode(typeId, x, y);
        var vm = Nodes.FirstOrDefault(n => n.Id == node.Id);
        Select(vm);
        return vm;
    }

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff" };
    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase) { ".srt", ".ass", ".ssa", ".vtt" };

    /// <summary>Which input node a dropped file belongs to: a picture, a subtitle file, or (anything else) a media file.</summary>
    public static string InputNodeFor(string path)
    {
        var ext = System.IO.Path.GetExtension(path);
        return ImageExtensions.Contains(ext) ? ExtendedNodeIds.ImageInput : SubtitleExtensions.Contains(ext) ? ExtendedNodeIds.SubtitleInput : StandardNodeIds.MediaInput;
    }

    /// <summary>Drag and drop: one input node per file, filled in with its path and stacked downwards from the drop point, as one undo step. The new nodes are selected.</summary>
    public IReadOnlyList<NodeViewModel> ImportFiles(IEnumerable<string> paths, double x, double y)
    {
        var added = new List<NodeViewModel>();
        using (Editor.BeginGroup("Import media"))
            foreach (var path in paths)
            {
                var node = Editor.AddNode(InputNodeFor(path), x, y);
                Editor.SetSetting(node.Id, "path", path);
                var vm = Nodes.FirstOrDefault(n => n.Id == node.Id);
                if (vm is null) continue;
                added.Add(vm);
                y += vm.Height + 30;
            }
        SelectNodes(added.Select(n => n.Id).ToList());
        return added;
    }

    public void DeleteSelection()
    {
        if (_selected.Count == 0 && SelectedFrame is { } frame) { DeleteFrame(frame); return; }
        if (_selected.Count == 0) return;
        Editor.RemoveNodes(_selected.ToList());
    }

    public void DeleteConnection(ConnectionViewModel connection) => Editor.Disconnect(connection.Id);

    public void DuplicateSelection(double offset = 40, bool keepInputLinks = false)
    {
        if (_selected.Count == 0) return;
        var copies = Editor.Duplicate(_selected.ToList(), offset, offset, keepInputLinks);
        _selected.Clear();
        foreach (var c in copies) _selected.Add(c.Id);
        ApplySelection();
    }

    public void Undo() { EndMove(); EndResize(); CancelConnection(); Editor.Undo(); }
    public void Redo() { EndMove(); EndResize(); CancelConnection(); Editor.Redo(); }

    // Moving: a whole drag is one undo step.

    /// <summary>Shift+D: copies the selection (exactly on top of it) and starts moving the copies, all as one undo step.</summary>
    public void BeginDuplicateMove(bool keepInputLinks = false)
    {
        if (_selected.Count == 0) return;
        _moveScope ??= Editor.BeginGroup("Duplicate nodes");
        DuplicateSelection(0, keepInputLinks);
        BeginMove();
    }

    public void BeginMove() { _moveScope ??= Editor.BeginGroup("Move nodes"); CaptureMoveOrigin(); CaptureFrameRects(); }
    public void MoveBy(double dx, double dy) { if (_selected.Count > 0) Editor.MoveNodes(_selected.ToList(), dx, dy); }
    public void EndMove() { if (_moveScope is not null && _moveOrigin is not null) { ApplyInsertTarget(); AssignFrameMembership(); } _moveFrameRects.Clear(); _moveScope?.Dispose(); _moveScope = null; _moveOrigin = null; if (_guides.Count > 0) { _guides.Clear(); Invalidate(); } }

    public void SetLabel(NodeViewModel node, string? label) => Editor.SetLabel(node.Id, string.IsNullOrWhiteSpace(label) ? null : label);

    // ------------------------------------------------------------------ connecting

    public DropFeedback Evaluate(PortViewModel a, PortViewModel b)
    {
        if (a.IsInput == b.IsInput)
            return new(false, a.IsInput ? "Both are inputs." : "Both are outputs.", "Drag from an output to an input.");

        var (from, to) = a.IsInput ? (b, a) : (a, b);
        if (from.Owner == to.Owner)
            return new(false, "A node can't be connected to itself.");

        if (from.IsDynamicAdd && to.IsDynamicAdd)
            return new(false, "Both are dynamic add sockets.", "Connect a real socket to the dashed one.");
        var compat = SocketCompatibility.Check(from.Type, to.Type);
        if (!compat.IsCompatible)
        {
            if (!from.IsDynamicAdd && !to.IsDynamicAdd && Editor.FindBridge(from.Owner.Id, from.Id, to.Owner.Id, to.Id) is { } bridge)
                return new(true, $"{from.Owner.Title} · {from.Name}  →  {to.Owner.Title} · {to.Name}",
                    $"A '{bridge.DisplayName}' node will be added between them to convert the data.");
            var (message, hint) = Explanations.ForConnection(compat, from.Type, to.Type,
                from.Owner.Title, from.Name, to.Owner.Title, to.Name);
            return new(false, message, hint);
        }

        var incoming = to.IsDynamicAdd ? new List<Connection>() : Workflow.IncomingTo(to.Owner.Id, to.Id).ToList();
        if (incoming.Any(c => c.FromNode == from.Owner.Id && c.FromPort == from.Id))
            return new(false, "These two sockets are already connected.");
        if (Workflow.WouldCreateCycle(from.Owner.Id, to.Owner.Id))
            return new(false, "That connection would make the workflow loop back on itself.",
                "A workflow must flow in one direction, from inputs to outputs.");

        var message2 = $"{from.Owner.Title} · {from.Name}  →  {to.Owner.Title} · {to.Name}";
        string? note = null;
        if (compat.IsImplicitWidening) note = "A single item is accepted as a collection of one.";
        if (!to.AllowsMultiple && incoming.Count > 0)
            note = (note is null ? "" : note + " ") + "This replaces the connection already on that input.";
        return new(true, message2, note);
    }

    /// <summary>
    /// Starts dragging a line. Only an output (right-hand) socket starts a new one. An input that already has a connection
    /// picks that connection up instead, like Blender: the line comes off the input and stays attached to its output until it is
    /// dropped on another input (moved), on empty canvas (removed) or cancelled with Escape (put back). Returns false when
    /// nothing was started: an unconnected input does nothing.
    /// </summary>
    public bool BeginConnection(PortViewModel source, double cursorX, double cursorY)
    {
        EndMove();
        if (source.IsInput)
        {
            var carried = Workflow.IncomingTo(source.Owner.Id, source.Id).OrderBy(c => c.Order).LastOrDefault();
            if (carried is null) return false;
            var origin = Nodes.FirstOrDefault(n => n.Id == carried.FromNode)?.Outputs.FirstOrDefault(p => p.Id == carried.FromPort);
            if (origin is null) return false;
            _detachScope = Editor.BeginGroup("Move connection");
            _detached = true; CarriedFrom = source;
            Editor.Disconnect(carried.Id);
            Draft = new ConnectionDraft(origin) { CursorX = cursorX, CursorY = cursorY };
            UpdatePortStates();
            return true;
        }
        Draft = new ConnectionDraft(source) { CursorX = cursorX, CursorY = cursorY };
        UpdatePortStates();
        return true;
    }

    /// <summary>
    /// Pulls a new line out of a reroute point (Shift + drag on it): the line starts at the output the reroute's line comes from and passes the
    /// same reroute points up to this one, so the new line and the old one share it. Drop it on an input to connect.
    /// </summary>
    public bool BeginConnectionFromWaypoint(ConnectionViewModel line, int index, double cursorX, double cursorY)
    {
        EndMove();
        if (index < 0 || index >= line.Waypoints.Count) return false;
        var origin = Nodes.FirstOrDefault(n => n.Id == line.Connection.FromNode)?.Outputs.FirstOrDefault(p => p.Id == line.Connection.FromPort);
        if (origin is null) return false;
        Draft = new ConnectionDraft(origin) { CursorX = cursorX, CursorY = cursorY, Via = line.Waypoints.Take(index + 1).ToList() };
        UpdatePortStates();
        return true;
    }

    /// <summary>Call as the pointer moves. <paramref name="hover"/> is the socket under it, if any.</summary>
    public void UpdateConnection(double cursorX, double cursorY, PortViewModel? hover)
    {
        if (Draft is null) return;
        Draft.CursorX = cursorX; Draft.CursorY = cursorY;
        Draft.Hover = hover is not null && hover != Draft.Source ? hover : null;
        Draft.Feedback = Draft.Hover is null ? null : Evaluate(Draft.Source, Draft.Hover);
        Status = Draft.Feedback is { } f ? f.Message + (f.Hint is null ? "" : "  " + f.Hint) : "";
        Invalidate();
    }

    /// <summary>Release the pointer. Returns the result, or null when nothing was dropped on a socket.</summary>
    public ConnectResult? CompleteConnection(PortViewModel? target)
    {
        var draft = Draft;
        var scope = _detachScope; var detached = _detached;
        _detachScope = null; _detached = false; CarriedFrom = null;
        CancelConnection();
        ConnectResult? result = null;
        var restore = false;
        var viaScope = draft?.Via is not null && target is not null ? Editor.BeginGroup("Connect from reroute point") : null;
        try
        {
            if (draft is not null && target is null)
            {
                if (detached) { Status = "Disconnected."; return null; }       // let go on empty canvas: the line is gone
                // Dropped on empty canvas after a real drag: offer nodes that can take the socket.
                var moved = Math.Abs(draft.CursorX - draft.Source.X) + Math.Abs(draft.CursorY - draft.Source.Y);
                if (moved > 30) SearchRequested?.Invoke(draft.CursorX, draft.CursorY, draft.Source);
                return null;
            }
            if (draft is null || target is null || target == draft.Source) { restore = detached; return null; }

            var feedback = Evaluate(draft.Source, target);
            if (target.IsInput == draft.Source.IsInput)
            {
                Status = feedback.Message + (feedback.Hint is null ? "" : "  " + feedback.Hint);
                restore = detached;
                return null;
            }
            var (from, to) = (draft.Source, target);
            if (!feedback.CanConnect) LastRefused = (from, to);
            NodeInstance? bridge = null;
            if (to.IsDynamicAdd) result = Editor.TryConnectNewInput(from.Owner.Id, from.Id, to.Owner.Id);
            else if (from.IsDynamicAdd && from.DasFamily is { } family) result = Editor.TryConnectNewOutput(from.Owner.Id, family, to.Owner.Id, to.Id);
            else result = Editor.TryConnectWithBridge(from.Owner.Id, from.Id, to.Owner.Id, to.Id, out bridge);
            Status = result.Success
                ? feedback.Message + (bridge is null ? "" : $"  (added '{Catalog.Find(bridge.TypeId)?.DisplayName}' between them)")
                : result.Problem is { } p ? p.Message + (p.Hint is null ? "" : "  " + p.Hint) : "Could not connect.";
            restore = detached && !result.Success;           // a refused drop puts the picked-up line back
            if (result.Success && draft.Via is { } via && result.Connection is { } made && Workflow.Connections.Any(c => c.Id == made.Id)) Editor.SetWaypoints(made.Id, via);
            return result;
        }
        finally
        {
            viaScope?.Dispose();
            scope?.Dispose();
            if (restore) Editor.Undo();
        }
    }

    public void CancelConnection()
    {
        if (Draft is not null) Status = "";
        Draft = null;
        foreach (var n in Nodes)
            foreach (var p in n.Inputs.Concat(n.Outputs)) p.DragState = PortDragState.None;
        Invalidate();
    }

    private void UpdatePortStates()
    {
        if (Draft is null) return;
        foreach (var n in Nodes)
            foreach (var p in n.Inputs.Concat(n.Outputs))
                p.DragState = p == Draft.Source ? PortDragState.Source
                            : p.IsInput == Draft.Source.IsInput ? PortDragState.Incompatible
                            : Evaluate(Draft.Source, p).CanConnect ? PortDragState.Compatible : PortDragState.Incompatible;
        Invalidate();
    }

    // ------------------------------------------------------------------ mode

    /// <summary>A checkbox-friendly view of <see cref="Mode"/>.</summary>
    public bool IsExportMode
    {
        get => Mode == WorkflowMode.Export;
        set => Mode = value ? WorkflowMode.Export : WorkflowMode.Local;
    }

    public WorkflowMode Mode
    {
        get => Workflow.Target.Mode;
        set { if (value != Workflow.Target.Mode) Editor.SetMode(value); Raise(); Raise(nameof(IsExportMode)); Revalidate(); }
    }
}
