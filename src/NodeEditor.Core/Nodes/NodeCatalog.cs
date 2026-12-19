using NodeEditor.Core.Graph;

namespace NodeEditor.Core.Nodes;

/// <summary>
/// The authoring catalog: every node type the application knows. It is never filtered by what the
/// local FFmpeg supports; that is a validation concern.
/// </summary>
public sealed class NodeCatalog
{
    private readonly Dictionary<string, NodeDefinition> _byId = new(StringComparer.Ordinal);

    public IEnumerable<NodeDefinition> All => _byId.Values;

    public NodeCatalog Register(NodeDefinition definition)
    {
        if (!_byId.TryAdd(definition.TypeId, definition))
            throw new InvalidOperationException($"A node type '{definition.TypeId}' is already registered.");
        return this;
    }

    public NodeDefinition? Find(string typeId) => _byId.GetValueOrDefault(typeId);

    public NodeDefinition Get(string typeId) =>
        Find(typeId) ?? throw new KeyNotFoundException($"Unknown node type '{typeId}'.");

    public IEnumerable<IGrouping<NodeCategory, NodeDefinition>> ByCategory() =>
        All.GroupBy(d => d.Category).OrderBy(g => g.Key);

    /// <summary>Every query word must appear in the node's name, type id, category or keywords.</summary>
    public IEnumerable<NodeDefinition> Search(string query)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return All.OrderBy(d => d.DisplayName);

        return All
            .Select(d => (Def: d, Haystack: string.Join(' ',
                new[] { d.DisplayName, d.TypeId, d.Category.Display() }.Concat(d.Keywords)).ToLowerInvariant()))
            .Where(x => words.All(w => x.Haystack.Contains(w.ToLowerInvariant())))
            .OrderBy(x => x.Def.DisplayName.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(x => x.Def.DisplayName)
            .Select(x => x.Def);
    }

    /// <summary>A new node of the given type with every setting at its default.</summary>
    public NodeInstance CreateNode(string typeId, double x = 0, double y = 0)
    {
        var def = Get(typeId);
        var node = new NodeInstance { TypeId = typeId, X = x, Y = y };
        foreach (var s in def.Settings) node.Settings[s.Id] = SettingValue.Normalize(s.Default);
        return node;
    }

    public SettingsReader Settings(NodeInstance node) => SettingsReader.For(node, Find(node.TypeId));

    /// <summary>The node's settings with anything connected to a Number or Text socket applied: this is what validation and compilation use.</summary>
    public SettingsReader Settings(Workflow workflow, NodeInstance node) => Values.ValueGraph.Reader(workflow, this, node);

    public static NodeCatalog CreateStandard() => Library.StandardNodes.RegisterAll(new NodeCatalog());
}
