using System.Collections.ObjectModel;
using NodeEditor.Core.Nodes;

namespace NodeEditor.Presentation;

/// <summary>One line of the Add menu's search results: the node, and which letters of its name matched what was typed.</summary>
public sealed record MenuMatch(PaletteItem Item, IReadOnlyList<int> Positions);

/// <summary>
/// The Add menu (Shift+A, or the Add button): the node groups in a column, and when one is hovered a second column beside it with
/// that group's nodes. It is placed where it was opened; a chosen node is added at that point of the canvas.
/// Typing anything while it is open turns it into a search box (like Blender): the groups give way to a ranked, forgiving list of every
/// node that fits what was typed; Up/Down choose, Enter adds, Backspace to nothing goes back to the groups, Escape closes.
/// </summary>
public sealed class AddMenuViewModel : ObservableObject
{
    private readonly CanvasViewModel _canvas;
    private readonly PaletteViewModel _palette;
    private bool _isOpen;
    private int _activeGroup = -1, _activeItem = -1;
    private string _query = "";
    private int _selected = -1;

    public AddMenuViewModel(CanvasViewModel canvas, PaletteViewModel palette)
    {
        _canvas = canvas; _palette = palette;
    }

    public bool IsOpen { get => _isOpen; private set => Set(ref _isOpen, value); }

    /// <summary>Where the menu's top-left corner goes, in the canvas control's own coordinates.</summary>
    public double ScreenX { get; private set; }
    public double ScreenY { get; private set; }
    /// <summary>The point of the canvas the new node is placed at.</summary>
    public double CanvasX { get; private set; }
    public double CanvasY { get; private set; }

    /// <summary>The major groups, each with its nodes. "My groups" (saved selections) is one of them when there are any.</summary>
    public IReadOnlyList<PaletteGroup> Groups => _palette.Groups;

    public int ActiveGroup { get => _activeGroup; private set { if (Set(ref _activeGroup, value)) { Raise(nameof(Active)); } } }
    /// <summary>The highlighted node in the second column, or -1 while the keyboard is still in the group column.</summary>
    public int ActiveItem { get => _activeItem; private set => Set(ref _activeItem, value); }
    public PaletteGroup? Active => ActiveGroup >= 0 && ActiveGroup < Groups.Count ? Groups[ActiveGroup] : null;

    /// <summary>What has been typed. Empty means the normal group menu is showing.</summary>
    public string Query { get => _query; private set { if (Set(ref _query, value)) { Raise(nameof(IsSearching)); Rebuild(); } } }
    public bool IsSearching => _query.Length > 0;
    /// <summary>Best match first. Empty while not searching, or when nothing fits.</summary>
    public ObservableCollection<MenuMatch> Results { get; } = new();
    /// <summary>The highlighted result (what Enter adds), or -1.</summary>
    public int SelectedResult { get => _selected; set => Set(ref _selected, Results.Count == 0 ? -1 : Math.Clamp(value, 0, Results.Count - 1)); }
    public MenuMatch? Selected => _selected >= 0 && _selected < Results.Count ? Results[_selected] : null;

    /// <summary>Text typed while the menu is open: starts or continues the search. Leading spaces and control characters are ignored.</summary>
    public void Type(string text)
    {
        if (!IsOpen || string.IsNullOrEmpty(text)) return;
        var clean = new string(text.Where(c => !char.IsControl(c)).ToArray());
        if (clean.Length == 0 || (_query.Length == 0 && clean.Trim().Length == 0)) return;
        Query = (_query + clean).TrimStart();
    }

    public void Backspace() { if (_query.Length > 0) Query = _query[..^1]; }

    /// <summary>Back to the plain group menu.</summary>
    public void ClearQuery() => Query = "";

    public void MoveResult(int delta) { if (Results.Count > 0) { SelectedResult = (Math.Max(0, _selected) + delta + Results.Count) % Results.Count; } }

    public void MoveResultTo(int index) { if (index >= 0 && index < Results.Count) SelectedResult = index; }

    private void Rebuild()
    {
        Results.Clear();
        if (_query.Length > 0)
        {
            var pool = new List<(PaletteItem Item, NodeDefinition? Def)>();
            foreach (var g in _palette.Groups)
                foreach (var item in g.Items)
                    pool.Add((item, item.TypeId.StartsWith("template:") ? null : _canvas.Catalog.Find(item.TypeId)));
            var ranked = FuzzySearch.Rank(_query, pool, x => x.Item.Name, x => x.Def is { } d
                ? d.Keywords.Select(k => (k, 0.75)).Append((d.Category.Display(), 0.5)).Append((d.TypeId.Replace('.', ' ').Replace('_', ' '), 0.4))
                : new[] { (x.Item.Quick, 0.5) });
            foreach (var r in ranked.Take(60)) Results.Add(new MenuMatch(r.Item.Item, r.NamePositions));
        }
        _selected = Results.Count == 0 ? -1 : 0;
        Raise(nameof(SelectedResult)); Raise(nameof(Selected));
    }

    public void Open(double screenX, double screenY, double canvasX, double canvasY)
    {
        _query = ""; Results.Clear(); _selected = -1; Raise(nameof(Query)); Raise(nameof(IsSearching)); Raise(nameof(Selected));
        _palette.Query = "";
        ScreenX = screenX; ScreenY = screenY; CanvasX = canvasX; CanvasY = canvasY;
        ActiveGroup = -1; ActiveItem = -1;
        Raise(nameof(Groups));
        IsOpen = true;
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false; ActiveGroup = -1; ActiveItem = -1;
        if (_query.Length > 0) { _query = ""; Results.Clear(); _selected = -1; Raise(nameof(Query)); Raise(nameof(IsSearching)); }
    }

    /// <summary>Hovering a group shows its nodes.</summary>
    public void Hover(int group) { if (group != ActiveGroup) { ActiveGroup = group; ActiveItem = -1; } }

    /// <summary>Pointer over a node of the open group.</summary>
    public void MoveItemTo(int item) { if (Active is { } g && item >= 0 && item < g.Items.Count) ActiveItem = item; }

    // Keyboard: Up/Down walk the current column, Right goes into the nodes, Left back to the groups, Enter chooses.
    public void MoveDown() { if (IsSearching) MoveResult(1); else Step(1); }
    public void MoveUp() { if (IsSearching) MoveResult(-1); else Step(-1); }

    private void Step(int d)
    {
        if (Groups.Count == 0) return;
        if (ActiveItem >= 0 && Active is { } g) ActiveItem = (ActiveItem + d + g.Items.Count) % g.Items.Count;
        else { ActiveGroup = ActiveGroup < 0 ? (d > 0 ? 0 : Groups.Count - 1) : (ActiveGroup + d + Groups.Count) % Groups.Count; ActiveItem = -1; }
    }

    public void MoveRight() { if (!IsSearching && Active is { Items.Count: > 0 }) ActiveItem = 0; }
    public void MoveLeft() { if (!IsSearching) ActiveItem = -1; }

    public void AcceptActive()
    {
        if (IsSearching) { if (Selected is { } m) Choose(m.Item); return; }
        if (Active is { } g && ActiveItem >= 0 && ActiveItem < g.Items.Count) Choose(g.Items[ActiveItem]);
        else MoveRight();
    }

    /// <summary>Adds the chosen node (or saved group) at the place the menu was opened, and closes the menu.</summary>
    public void Choose(PaletteItem item)
    {
        Close();
        if (item.TypeId.StartsWith("template:")) _canvas.InsertTemplate(item.TypeId["template:".Length..], CanvasX - NodeLayout.Width / 2, CanvasY - 20);
        else _canvas.AddNodeForPlacement(item.TypeId, CanvasX - NodeLayout.Width / 2, CanvasY - NodeLayout.HeaderHeight / 2);
    }
}
