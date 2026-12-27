using System.Globalization;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;

namespace NodeEditor.Core.Values;

/// <summary>Why a value could not be worked out, tied to the node (and field) it should be shown on.</summary>
public sealed record ValueProblem(Guid NodeId, string Code, string Message, string? Hint = null, string? SettingId = null, string? PortId = null);

/// <summary>
/// Works out the plain values (numbers and text) that flow through Number and Text sockets. Value nodes compute them from their own
/// settings, and a field that has a socket connected takes the value from there instead of what was typed.
/// Nothing here knows about FFmpeg or about the screen: validation, compilation and the editor all ask the same questions.
/// </summary>
public static class ValueGraph
{
    /// <summary>The node's settings as they are right now: what is typed, except where a Number or Text socket has a value connected.</summary>
    public static SettingsReader Reader(Workflow workflow, NodeCatalog catalog, NodeInstance node, IReadOnlyDictionary<(Guid Node, string Port), object?>? runtime = null)
    {
        var def = catalog.Find(node.TypeId);
        if (def is null || !workflow.IncomingTo(node.Id).Any()) return SettingsReader.For(node, def);
        var overrides = new Evaluator(workflow, catalog, runtime).Overrides(node, def, null);
        if (overrides.Count == 0) return SettingsReader.For(node, def);
        var merged = new Dictionary<string, object?>(node.Settings);
        foreach (var (id, value) in overrides) merged[id] = value;
        return new SettingsReader(merged, def.Settings);
    }

    /// <summary>The fields of this node that currently take their value from a connected socket.</summary>
    public static IReadOnlySet<string> DrivenSettings(Workflow workflow, NodeCatalog catalog, NodeInstance node)
    {
        var def = catalog.Find(node.TypeId);
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (def is null) return result;
        foreach (var port in def.GetInputs(SettingsReader.For(node, def)))
            if (port.SettingId is not null && workflow.IncomingTo(node.Id, port.Id).Any()) result.Add(port.SettingId);
        return result;
    }

    /// <summary>What a value node produces on one output, or the reason it cannot.</summary>
    public static (object? Value, ValueProblem? Problem) Output(Workflow workflow, NodeCatalog catalog, Guid nodeId, string portId)
    {
        var node = workflow.FindNode(nodeId);
        if (node is null) return (null, null);
        var evaluator = new Evaluator(workflow, catalog);
        var result = evaluator.Eval(node);
        if (result.Problem is not null) return (null, result.Problem);
        return (result.Values is not null && result.Values.TryGetValue(portId, out var v) ? v : null, null);
    }

    /// <summary>Every value problem that belongs to this node: its own calculation, and values arriving at its fields that do not fit.</summary>
    public static IReadOnlyList<ValueProblem> Problems(Workflow workflow, NodeCatalog catalog, NodeInstance node, IReadOnlyDictionary<(Guid Node, string Port), object?>? runtime = null)
    {
        var def = catalog.Find(node.TypeId);
        if (def is null) return Array.Empty<ValueProblem>();
        var problems = new List<ValueProblem>();
        var evaluator = new Evaluator(workflow, catalog, runtime);
        evaluator.Overrides(node, def, problems);
        if (def.IsValueNode && evaluator.Eval(node).Problem is { } own && own.NodeId == node.Id && !problems.Contains(own)) problems.Add(own);
        return problems;
    }

    /// <summary>Formats a number the way it is written into a text field: no exponent, no trailing zeros.</summary>
    public static string NumberText(double value) =>
        value.ToString("0.##########", CultureInfo.InvariantCulture);

    private sealed record Result(IReadOnlyDictionary<string, object?>? Values, ValueProblem? Problem);

    private sealed class Evaluator
    {
        private readonly Workflow _wf;
        private readonly NodeCatalog _catalog;
        private readonly Dictionary<Guid, Result> _memo = new();
        private readonly HashSet<Guid> _active = new();
        private readonly IReadOnlyDictionary<(Guid Node, string Port), object?>? _runtime;

        /// <param name="runtime">Numbers that only the compiler can know (the Trim node's start and end time), keyed by the output they come from.</param>
        public Evaluator(Workflow wf, NodeCatalog catalog, IReadOnlyDictionary<(Guid Node, string Port), object?>? runtime = null) { _wf = wf; _catalog = catalog; _runtime = runtime; }

        public Result Eval(NodeInstance node)
        {
            if (_memo.TryGetValue(node.Id, out var done)) return done;
            var def = _catalog.Find(node.TypeId);
            if (def is null || !def.IsValueNode) return _memo[node.Id] = new Result(null, null);
            if (!_active.Add(node.Id))
                return new Result(null, new ValueProblem(node.Id, "VALUE_LOOP", "These value nodes feed each other in a loop, so none of them can be worked out.", "Break the loop by removing one connection."));

            Result result;
            try
            {
                var local = new List<ValueProblem>();
                var overrides = Overrides(node, def, local);
                var merged = new Dictionary<string, object?>(node.Settings);
                foreach (var (id, value) in overrides) merged[id] = value;
                var reader = new SettingsReader(merged, def.Settings);
                result = local.Count > 0
                    ? new Result(null, local[0])
                    : new Result(def.EvaluateValues(reader), null);
            }
            catch (ValueException ex)
            {
                result = new Result(null, new ValueProblem(node.Id, "VALUE_ERROR", ex.Message, ex.Hint, ex.SettingId));
            }
            finally { _active.Remove(node.Id); }
            return _memo[node.Id] = result;
        }

        /// <summary>The values that connected sockets give to this node's fields. Problems with them are added to <paramref name="problems"/> when asked for.</summary>
        public Dictionary<string, object?> Overrides(NodeInstance node, NodeDefinition def, List<ValueProblem>? problems)
        {
            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var port in def.GetInputs(SettingsReader.For(node, def)))
            {
                if (port.SettingId is null && !port.IsValue) continue;
                var c = _wf.IncomingTo(node.Id, port.Id).FirstOrDefault();
                if (c is null) continue;
                var from = _wf.FindNode(c.FromNode);
                if (from is null) continue;
                var upstream = Eval(from);
                if (upstream.Values is null && _runtime is not null && _runtime.TryGetValue((c.FromNode, c.FromPort), out var known) && known is not null)
                    upstream = new Result(new Dictionary<string, object?> { [c.FromPort] = known }, null);
                if (upstream.Problem is not null)
                {
                    // Reported on the node that failed; this node simply cannot use the value yet.
                    problems?.Add(new ValueProblem(node.Id, "VALUE_UNAVAILABLE", $"'{port.DisplayName}' is waiting for a value that could not be worked out: {upstream.Problem.Message}",
                        "Fix the node it comes from first.", port.SettingId, port.Id));
                    continue;
                }
                if (upstream.Values is null || !upstream.Values.TryGetValue(c.FromPort, out var value) || value is null) continue;

                if (port.SettingId is null)
                {
                    // A socket with no field of its own (the strings a Join Strings node joins): the value is handed over under the socket's id.
                    result[port.Id] = port.Type.Form is DataForm.Number or DataForm.Time
                        ? (value is double dn ? dn : double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0)
                        : value is double dt ? NumberText(dt) : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                    continue;
                }
                var setting = def.FindSetting(port.SettingId);
                if (setting is null) continue;
                if (TryFit(setting, value, out var fitted, out var why)) result[port.SettingId] = fitted;
                else problems?.Add(new ValueProblem(node.Id, "VALUE_DOES_NOT_FIT", $"'{port.DisplayName}' on this node was given {why}", WholeHint(setting), port.SettingId, port.Id));
            }
            return result;
        }

        private static string? WholeHint(SettingDefinition s) => s.Kind == SettingKind.Integer ? "Put a Math node set to Round in between to make it a whole number." : null;

        private static bool TryFit(SettingDefinition setting, object value, out object? fitted, out string why)
        {
            fitted = null; why = "";
            switch (setting.Kind)
            {
                case SettingKind.Integer:
                    if (value is double d)
                    {
                        if (double.IsNaN(d) || double.IsInfinity(d) || Math.Abs(d - Math.Round(d)) > 1e-9) { why = $"{NumberText(d)}, but this field needs a whole number."; return false; }
                        fitted = (long)Math.Round(d); return true;
                    }
                    if (value is string si && long.TryParse(si.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) { fitted = l; return true; }
                    why = "text, but this field needs a whole number."; return false;
                case SettingKind.Number:
                    if (value is double n) { fitted = n; return true; }
                    if (value is string sn && double.TryParse(sn.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var nd)) { fitted = nd; return true; }
                    why = "text, but this field needs a number."; return false;
                default:
                    fitted = value is double x ? NumberText(x) : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                    return true;
            }
        }
    }
}
