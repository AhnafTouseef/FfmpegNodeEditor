using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;

namespace NodeEditor.Presentation;

public sealed partial class CanvasViewModel
{
    /// <summary>The colour a node body has when nobody chose one (what the colour chart starts from).</summary>
    public const string StandardBodyColor = "#3A3B42";

    public void SetNodeColor(NodeViewModel node, string? color) => Editor.SetNodeColor(node.Id, color);

    public void SetPortName(NodeViewModel node, string portId, string? name) => Editor.SetPortName(node.Id, portId, name);

    /// <summary>One socket in the properties panel's list.</summary>
    public sealed record PanelSocket(string PortId, string DefaultName, string Name, bool IsInput, string TypeName, string ColorHex, bool Removable, bool Connected);

    /// <summary>Every socket the node shows (not the dashed add socket, and not the sockets that sit on a field: those belong to the field), inputs first.</summary>
    public IReadOnlyList<PanelSocket> SocketsOf(NodeViewModel node)
    {
        var removable = RemovableSockets(node);
        IEnumerable<PanelSocket> Rows(IEnumerable<PortViewModel> ports) => ports
            .Where(p => !p.IsDynamicAdd && !p.IsFieldSocket)
            .Select(p => new PanelSocket(p.Id, p.Definition.DisplayName, p.Name, p.IsInput, p.TypeName, p.Appearance.ColorHex,
                removable.Any(r => r.PortId == p.Id && r.IsInput == p.IsInput), p.IsConnected));
        return Rows(node.Inputs).Concat(Rows(node.Outputs)).ToList();
    }

    /// <summary>What "+" can add to this node: one entry for a node that grows one kind of socket, one per kind for a node that takes several.</summary>
    public IReadOnlyList<(string Label, Action Add)> AddSocketOptions(NodeViewModel node)
    {
        var list = new List<(string, Action)>();
        if (node.Definition is not { } def) return list;
        var settings = _catalog.Settings(node.Node);
        if (def.DynamicInput is { } spec && spec.CurrentIds(settings).Count < spec.Max)
        {
            if (spec.IsKinded)
                foreach (var kind in spec.Kinds!)
                {
                    var k = kind;
                    list.Add(($"{DynamicInputSpec.TitleOf(k)} stream", () => Editor.AddInputSocket(node.Id, k)));
                }
            else list.Add(($"Add {spec.Noun}", () => Editor.AddInputSocket(node.Id)));
        }
        if (Mode == WorkflowMode.Export)
            foreach (var family in def.OutputFamilies.Where(f => !f.OnlyWhenConnected && f.Count(settings) < PortFamily.Max))
            {
                var f = family;
                list.Add(($"{f.DisplayName} output", () => Editor.AddSocket(node.Id, f.Prefix)));
            }
        return list;
    }
}
