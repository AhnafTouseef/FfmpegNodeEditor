using System.Collections.ObjectModel;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;

namespace NodeEditor.Presentation;

public sealed record SearchResult(string Key, string Name, string Category, string Quick, bool IsTemplate);

/// <summary>
/// The quick "add a node" popup: type a few letters, press Enter. Opened with Space or a double-click on empty
/// canvas, or by dropping a connection on empty canvas, in which case only nodes that can take that connection are
/// offered and the new node is connected automatically.
/// </summary>
public sealed class NodeSearchViewModel : ObservableObject
{
    private readonly CanvasViewModel _canvas;
    private readonly HelpService _help;
    private readonly TemplateLibrary _templates;
    private bool _isOpen;
    private string _query = "";
    private int _selectedIndex;
    private string _caption = "Add a node";

    public NodeSearchViewModel(CanvasViewModel canvas, HelpService help, TemplateLibrary templates)
    {
        _canvas = canvas; _help = help; _templates = templates;
        canvas.SearchRequested += Open;
    }

    public ObservableCollection<SearchResult> Results { get; } = new();
    public double X { get; private set; }
    public double Y { get; private set; }
    public PortViewModel? From { get; private set; }

    public bool IsOpen { get => _isOpen; private set => Set(ref _isOpen, value); }
    public string Caption { get => _caption; private set => Set(ref _caption, value); }
    public string Query { get => _query; set { if (Set(ref _query, value ?? "")) { Rebuild(); } } }
    public int SelectedIndex { get => _selectedIndex; set => Set(ref _selectedIndex, Results.Count == 0 ? -1 : Math.Clamp(value, 0, Results.Count - 1)); }
    public SearchResult? Selected => SelectedIndex >= 0 && SelectedIndex < Results.Count ? Results[SelectedIndex] : null;

    public void Open(double canvasX, double canvasY, PortViewModel? from = null)
    {
        X = canvasX; Y = canvasY; From = from;
        Caption = from is null ? "Add a node" : from.IsInput
            ? $"Add a node that feeds '{from.Owner.Title} · {from.Name}'"
            : $"Add a node that takes '{from.Owner.Title} · {from.Name}'";
        _query = ""; Raise(nameof(Query));
        Rebuild();
        IsOpen = true;
    }

    public void Close() { IsOpen = false; From = null; }

    public void Move(int delta) => SelectedIndex = Results.Count == 0 ? -1 : (SelectedIndex + delta + Results.Count) % Results.Count;

    /// <summary>The version of a node type (with the socket and the dropdown choice it needs) that can take (or feed) the socket the popup was opened from.</summary>
    private static PortVariants.Variant? MatchingVariant(NodeDefinition def, PortViewModel from) =>
        from.IsInput ? PortVariants.FindOutput(def, from.Type)?.Variant : PortVariants.FindInput(def, from.Type)?.Variant;

    private void Rebuild()
    {
        Results.Clear();
        foreach (var d in _canvas.Catalog.Search(_query))
        {
            if (From is not null && MatchingVariant(d, From) is null) continue;
            Results.Add(new SearchResult(d.TypeId, d.DisplayName, d.Category.Display(), _help.Quick(d.DocId, d.DisplayName), false));
            if (Results.Count >= 40) break;
        }
        if (From is null)
        {
            foreach (var t in FuzzySearch.Rank(_query, _templates.Items, t => t.Name, t => new[] { (t.Description, 0.5) }).Take(6).Reverse())
                Results.Insert(0, new SearchResult("template:" + t.Item.Name, t.Item.Name, "Group", t.Item.Description, true));
        }
        _selectedIndex = Results.Count == 0 ? -1 : 0;
        Raise(nameof(SelectedIndex)); Raise(nameof(Selected));
    }

    /// <summary>Adds what is selected at the position the popup was opened at. Returns the new node (null for a group or when nothing is selected).</summary>
    public NodeViewModel? Accept()
    {
        var pick = Selected;
        var (x, y, from) = (X, Y, From);
        Close();
        if (pick is null) return null;

        if (pick.IsTemplate)
        {
            _canvas.InsertTemplate(pick.Key["template:".Length..], x, y);
            return null;
        }

        // A node that feeds an input goes to the left of the drop point, one that takes an output to the right.
        // A node whose sockets depend on a dropdown (Trim: clip, video frames or audio samples) is set to the version that fits.
        if (from is null) return _canvas.AddNodeForPlacement(pick.Key, x, y);
        NodeViewModel? node;
        using (_canvas.Editor.BeginGroup("Add node"))
        {
            node = _canvas.AddNode(pick.Key, from.IsInput ? x - NodeLayout.Width - 30 : x, y);
            if (node is null) return null;
            if (node.Definition is { } def && MatchingVariant(def, from) is { IsDefault: false } variant)
                _canvas.Editor.SetSetting(node.Id, variant.SettingId!, variant.Value);
        }

        // Connect to the first socket that fits; a node dropped on the input side is placed left of the point.
        var port = (from.IsInput ? node.Outputs : node.Inputs).FirstOrDefault(p => !p.IsDynamicAdd && (from.IsInput
            ? SocketCompatibility.Check(p.Type, from.Type).IsCompatible
            : SocketCompatibility.Check(from.Type, p.Type).IsCompatible));
        if (port is not null)
        {
            var (a, b) = from.IsInput ? (port, from) : (from, port);
            _canvas.Editor.TryConnect(a.Owner.Id, a.Id, b.Owner.Id, b.Id);
        }
        return node;
    }
}
