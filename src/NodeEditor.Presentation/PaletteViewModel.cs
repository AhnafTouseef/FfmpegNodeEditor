using System.Collections.ObjectModel;
using NodeEditor.Core.Nodes;

namespace NodeEditor.Presentation;

public sealed record PaletteItem(string TypeId, string Name, string Category, string Quick);

public sealed class PaletteGroup
{
    public PaletteGroup(string name, IEnumerable<PaletteItem> items) { Name = name; Items = items.ToList(); }
    public string Name { get; }
    public IReadOnlyList<PaletteItem> Items { get; }
}

/// <summary>The searchable list of every node type. It never depends on the installed FFmpeg.</summary>
public sealed class PaletteViewModel : ObservableObject
{
    private readonly NodeCatalog _catalog;
    private readonly HelpService _help;
    private string _query = "";

    private readonly TemplateLibrary? _templates;

    public PaletteViewModel(NodeCatalog catalog, HelpService help, TemplateLibrary? templates = null)
    {
        _catalog = catalog; _help = help; _templates = templates;
        if (templates is not null) templates.Changed += Rebuild;
        Rebuild();
    }

    public ObservableCollection<PaletteGroup> Groups { get; } = new();

    public string Query { get => _query; set { if (Set(ref _query, value ?? "")) Rebuild(); } }

    public int MatchCount => Groups.Sum(g => g.Items.Count);

    private void Rebuild()
    {
        Groups.Clear();
        if (_templates is not null)
        {
            var q = _query.Trim();
            var groups = _templates.Items
                .Where(t => q.Length == 0 || t.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || t.Description.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Select(t => new PaletteItem("template:" + t.Name, t.Name, "My groups", t.Description)).ToList();
            if (groups.Count > 0) Groups.Add(new PaletteGroup("My groups", groups));
        }
        var found = _catalog.Search(_query).ToList();
        foreach (var g in found.GroupBy(d => d.Category).OrderBy(g => g.Key))
            Groups.Add(new PaletteGroup(g.Key.Display(),
                g.Select(d => new PaletteItem(d.TypeId, d.DisplayName, d.Category.Display(), _help.Quick(d.DocId, d.DisplayName)))));
        Raise(nameof(MatchCount));
    }
}
