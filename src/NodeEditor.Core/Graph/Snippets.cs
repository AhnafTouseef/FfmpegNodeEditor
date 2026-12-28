namespace NodeEditor.Core.Graph;

/// <summary>
/// A reusable piece of a workflow: some nodes, the connections between them, and any frames around them.
/// It is stored as an ordinary workflow document, so the same file format serves saved groups, the
/// clipboard and the built-in templates.
/// </summary>
public static class Snippets
{
    /// <summary>Copies the chosen nodes, the connections among them (with their reroute points) and the frames made entirely of them.</summary>
    public static Workflow Extract(Workflow source, IEnumerable<Guid> nodeIds, string? name = null)
    {
        var set = nodeIds.ToHashSet();
        var snippet = new Workflow { Name = name ?? "Snippet" };
        foreach (var n in source.Nodes.Where(n => set.Contains(n.Id)))
            snippet.AddNode(new NodeInstance { Id = n.Id, TypeId = n.TypeId, Label = n.Label, X = n.X, Y = n.Y, Width = n.Width, AdvancedOpen = n.AdvancedOpen, Collapsed = n.Collapsed, Muted = n.Muted, Color = n.Color, PortNames = new Dictionary<string, string>(n.PortNames), Settings = new Dictionary<string, object?>(n.Settings) });
        foreach (var c in source.Connections.Where(c => set.Contains(c.FromNode) && set.Contains(c.ToNode)).OrderBy(c => c.Order))
            snippet.AddExistingConnection(new Connection
            {
                Id = c.Id, FromNode = c.FromNode, FromPort = c.FromPort, ToNode = c.ToNode, ToPort = c.ToPort,
                Order = c.Order, Waypoints = new List<Waypoint>(c.Waypoints),
            });
        foreach (var f in source.Frames)
        {
            var inside = f.Members.Count > 0 ? f.Members : source.Nodes.Where(n => f.ContainsPoint(n.X, n.Y)).Select(n => n.Id).ToList();
            if (inside.Count > 0 && inside.All(set.Contains))
            {
                var copy = new FrameBox { Id = f.Id, Title = f.Title, Color = f.Color, X = f.X, Y = f.Y, Width = f.Width, Height = f.Height };
                copy.Members.AddRange(inside);
                snippet.AddFrame(copy);
            }
        }
        return snippet;
    }

    public static string ToJson(Workflow snippet) => WorkflowSerializer.ToJson(snippet);
    public static Workflow FromJson(string json) => WorkflowSerializer.FromJson(json);

    /// <summary>The top-left corner of everything in the snippet (nodes and frames).</summary>
    public static (double X, double Y) TopLeft(Workflow snippet)
    {
        var xs = snippet.Nodes.Select(n => n.X).Concat(snippet.Frames.Select(f => f.X)).ToList();
        var ys = snippet.Nodes.Select(n => n.Y).Concat(snippet.Frames.Select(f => f.Y)).ToList();
        return xs.Count == 0 ? (0, 0) : (xs.Min(), ys.Min());
    }
}
