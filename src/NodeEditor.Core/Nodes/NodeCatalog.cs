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

    /// <summary>
    /// Fuzzy search over node names, keywords, group names and ids, best match first (see <see cref="FuzzySearch"/>).
    /// An empty query returns every node by name.
    /// </summary>
    public IEnumerable<NodeDefinition> Search(string query) => SearchRanked(query).Select(r => r.Item);

    /// <summary>Like <see cref="Search"/>, with the score and the letters of the name that matched (for highlighting).</summary>
    public IReadOnlyList<FuzzyResult<NodeDefinition>> SearchRanked(string query) =>
        FuzzySearch.Rank(query, All, d => d.DisplayName, d =>
            d.Keywords.Select(k => (k, 0.75))
             .Append((d.Category.Display(), 0.5))
             .Append((d.TypeId.Replace('.', ' ').Replace('_', ' '), 0.4)));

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

    /// <summary>The settings with numbers that only the compiler knows (see <see cref="Values.ValueGraph.Reader"/>) filled in.</summary>
    public SettingsReader Settings(Workflow workflow, NodeInstance node, IReadOnlyDictionary<(Guid Node, string Port), object?> runtime) => Values.ValueGraph.Reader(workflow, this, node, runtime);

    public static NodeCatalog CreateStandard() => Library.StandardNodes.RegisterAll(new NodeCatalog());
}
