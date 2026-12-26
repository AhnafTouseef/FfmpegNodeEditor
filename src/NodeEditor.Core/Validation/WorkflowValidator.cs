using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Media;

namespace NodeEditor.Core.Validation;

/// <summary>
/// Checks a workflow without changing it. Nothing is ever repaired or removed: every problem is
/// reported with an explanation, including graphs loaded from files that use unknown node types.
/// </summary>
public static class WorkflowValidator
{
    /// <summary>
    /// Validates the whole workflow, or only the nodes in <paramref name="scope"/> (and the
    /// connections between them). Compilation uses the scope form so an unfinished side branch
    /// does not block exporting a finished one.
    /// </summary>
    public static ValidationReport Validate(Workflow wf, ValidationEnvironment env, IReadOnlySet<Guid>? scope = null)
    {
        var report = new ValidationReport();
        var nodes = wf.Nodes.Where(n => scope is null || scope.Contains(n.Id)).ToList();

        if (wf.Target.Mode == WorkflowMode.Local && env.Capabilities is null)
            report.Add(new Diagnostic("CAPABILITIES_UNKNOWN", Severity.Info,
                "Studio mode, but the installed FFmpeg has not been inspected, so codecs, filters and containers are not checked against it.",
                "Detect FFmpeg's capabilities to enable those checks."));

        var defs = new Dictionary<Guid, NodeDefinition>();
        var inputs = new Dictionary<Guid, IReadOnlyList<PortDefinition>>();
        var outputs = new Dictionary<Guid, IReadOnlyList<PortDefinition>>();
        var readers = new Dictionary<Guid, SettingsReader>();

        foreach (var node in nodes)
        {
            var def = env.Catalog.Find(node.TypeId);
            if (def is null)
            {
                report.Add(new Diagnostic("UNKNOWN_NODE_TYPE", Severity.Error,
                    $"This workflow contains a node of type '{node.TypeId}', which this version does not know.",
                    "The node and its settings are kept in the file untouched. It may come from a newer version or a plugin that is not installed.",
                    node.Id));
                continue;
            }
            defs[node.Id] = def;
            var reader = Values.ValueGraph.Reader(wf, env.Catalog, node);
            inputs[node.Id] = def.GetInputs(reader);
            outputs[node.Id] = def.GetOutputs(reader);
            readers[node.Id] = reader;
        }

        string NameOf(NodeInstance n) =>
            !string.IsNullOrWhiteSpace(n.Label) ? n.Label! : defs.TryGetValue(n.Id, out var d) ? d.DisplayName : n.TypeId;

        // ----- connections -----
        var inScope = nodes.Select(n => n.Id).ToHashSet();
        foreach (var c in wf.Connections)
        {
            if (!inScope.Contains(c.ToNode)) continue;
            var from = wf.FindNode(c.FromNode);
            var to = wf.FindNode(c.ToNode);
            if (from is null || to is null)
            {
                report.Add(new Diagnostic("DANGLING_CONNECTION", Severity.Error,
                    "A connection points at a node that no longer exists.",
                    "Remove the connection and reconnect the node.", to?.Id, c.Id));
                continue;
            }
            if (!defs.ContainsKey(from.Id) || !defs.ContainsKey(to.Id)) continue; // unknown type already reported

            var outPort = defs[from.Id].FindOutput(readers.TryGetValue(from.Id, out var fr) ? fr : Values.ValueGraph.Reader(wf, env.Catalog, from), c.FromPort);
            var inPort = inputs[to.Id].FirstOrDefault(p => p.Id == c.ToPort);
            if (outPort is null)
            {
                report.Add(new Diagnostic("INVALID_PORT", Severity.Error,
                    $"{NameOf(from)} has no output called '{c.FromPort}'.",
                    "A setting change may have removed this socket. Reconnect to an existing one.", to.Id, c.Id));
                continue;
            }
            if (inPort is null)
            {
                report.Add(new Diagnostic("INVALID_PORT", Severity.Error,
                    $"{NameOf(to)} has no input called '{c.ToPort}'.",
                    "A setting change (such as fewer clips on a Concatenate node) may have removed this socket. The connection was kept so nothing is lost silently; move it or remove it.",
                    to.Id, c.Id, c.ToPort));
                continue;
            }

            var compat = SocketCompatibility.Check(outPort.Type, inPort.Type);
            if (!compat.IsCompatible)
            {
                int? known = null;
                if (outPort.Type.Form == DataForm.Encoded && outPort.Type.Cardinality == Cardinality.Many)
                    known = KnownCount(wf, env, from, outPort);

                var (msg, hint) = Explanations.ForConnection(compat, outPort.Type, inPort.Type,
                    NameOf(from), outPort.DisplayName, NameOf(to), inPort.DisplayName, known);
                report.Add(new Diagnostic("INCOMPATIBLE_CONNECTION", Severity.Error, msg, hint,
                    to.Id, c.Id, c.ToPort, null, $"socket/{outPort.Type.Id}"));
            }
        }

        // ----- per node: multiplicity, required inputs, node rules -----
        foreach (var node in nodes)
        {
            if (!defs.TryGetValue(node.Id, out var def)) continue;

            foreach (var port in inputs[node.Id])
            {
                var count = wf.IncomingTo(node.Id, port.Id).Count();
                if (count > 1 && !port.AllowMultiple)
                    report.Add(new Diagnostic("TOO_MANY_CONNECTIONS", Severity.Error,
                        $"'{port.DisplayName}' on {NameOf(node)} accepts one connection, but {count} are attached.",
                        "Remove the extra connections, or merge the sources with a node designed for that.",
                        node.Id, null, port.Id, null, port.ResolveDocId(node.TypeId, true)));

                if (count == 0 && !port.Optional && !node.Muted)
                    report.Add(new Diagnostic("MISSING_INPUT", Severity.Error,
                        $"'{port.DisplayName}' on {NameOf(node)} is not connected.",
                        $"Connect {Article(port.Type.DisplayName)} to it.",
                        node.Id, null, port.Id, null, port.ResolveDocId(node.TypeId, true)));
            }

            if (node.Muted) continue;                                  // a muted node is passed over: its own settings do not matter

            foreach (var vp in Values.ValueGraph.Problems(wf, env.Catalog, node))
                report.Add(new Diagnostic(vp.Code, Severity.Error, vp.Message, vp.Hint, node.Id, null, vp.PortId, vp.SettingId,
                    vp.SettingId is null ? def.DocId : def.FindSetting(vp.SettingId)?.ResolveDocId(def.TypeId) ?? def.DocId));

            def.Validate(new NodeValidationContext(wf, node, def, env, report));
        }

        DetectCycles(wf, nodes, report, NameOf);
        if (scope is null) ReportUnused(wf, nodes, defs, report, NameOf);
        return report;
    }

    /// <summary>The set of nodes that feed (directly or indirectly) the given nodes, including them.</summary>
    public static HashSet<Guid> UpstreamOf(Workflow wf, IEnumerable<Guid> roots)
    {
        var seen = new HashSet<Guid>();
        var stack = new Stack<Guid>(roots);
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!seen.Add(id)) continue;
            foreach (var c in wf.IncomingTo(id)) stack.Push(c.FromNode);
        }
        return seen;
    }

    private static int? KnownCount(Workflow wf, ValidationEnvironment env, NodeInstance from, PortDefinition outPort)
    {
        if (from.TypeId != Library.StandardNodeIds.MediaInput) return null;
        var path = Values.ValueGraph.Reader(wf, env.Catalog, from).OptionalString("path");
        var info = path is null ? null : env.Media?.Get(path);
        return info?.OfKind(outPort.Type.Media).Count();
    }

    private static void DetectCycles(Workflow wf, List<NodeInstance> nodes, ValidationReport report, Func<NodeInstance, string> name)
    {
        var ids = nodes.Select(n => n.Id).ToHashSet();
        var indegree = nodes.ToDictionary(n => n.Id, _ => 0);
        var edges = wf.Connections.Where(c => ids.Contains(c.FromNode) && ids.Contains(c.ToNode)).ToList();
        foreach (var e in edges) indegree[e.ToNode]++;

        var queue = new Queue<Guid>(indegree.Where(kv => kv.Value == 0).Select(kv => kv.Key));
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            foreach (var e in edges.Where(e => e.FromNode == id))
                if (--indegree[e.ToNode] == 0) queue.Enqueue(e.ToNode);
        }

        var stuck = nodes.Where(n => indegree[n.Id] > 0).ToList();
        if (stuck.Count > 0)
            report.Add(new Diagnostic("CYCLE", Severity.Error,
                $"These nodes feed into each other in a loop: {string.Join(", ", stuck.Select(name))}.",
                "A workflow must flow in one direction, from inputs to outputs. Remove one of the connections that closes the loop.",
                stuck[0].Id));
    }

    private static void ReportUnused(Workflow wf, List<NodeInstance> nodes, Dictionary<Guid, NodeDefinition> defs,
        ValidationReport report, Func<NodeInstance, string> name)
    {
        if (nodes.Count == 0) return;
        var sinks = nodes.Where(n => defs.TryGetValue(n.Id, out var d) && d.IsSink).Select(n => n.Id).ToList();
        if (sinks.Count == 0)
        {
            report.Add(new Diagnostic("NO_OUTPUT", Severity.Info,
                "This workflow has no output node, so nothing will be produced.",
                "Add an Export Clip or Mux Streams node to write a file."));
            return;
        }
        var viewers = nodes.Where(n => defs.TryGetValue(n.Id, out var d) && (d.IsViewer || d.IsValueInspector)).Select(n => n.Id);
        var used = UpstreamOf(wf, sinks.Concat(viewers).ToList());          // what a Viewer looks at is being used, even if it is never exported
        foreach (var n in nodes.Where(n => defs.ContainsKey(n.Id) && !used.Contains(n.Id)))
            report.Add(new Diagnostic("UNUSED_NODE", Severity.Warning,
                $"{name(n)} does not feed any output, so it has no effect.",
                "Connect it towards an output node, or delete it.", n.Id));
    }

    private static string Article(string name) =>
        (name.Length > 0 && "AEIOUaeiou".Contains(name[0]) ? "an " : "a ") + name;
}
