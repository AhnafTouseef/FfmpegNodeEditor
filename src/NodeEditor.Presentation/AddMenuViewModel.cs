namespace NodeEditor.Presentation;

/// <summary>
/// The Add menu (Shift+A, or the Add button): the node groups in a column, and when one is hovered a second column beside it with
/// that group's nodes. It is placed where it was opened; a chosen node is added at that point of the canvas.
/// </summary>
public sealed class AddMenuViewModel : ObservableObject
{
    private readonly CanvasViewModel _canvas;
    private readonly PaletteViewModel _palette;
    private bool _isOpen;
    private int _activeGroup = -1, _activeItem = -1;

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

    public void Open(double screenX, double screenY, double canvasX, double canvasY)
    {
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
    }

    /// <summary>Hovering a group shows its nodes.</summary>
    public void Hover(int group) { if (group != ActiveGroup) { ActiveGroup = group; ActiveItem = -1; } }

    /// <summary>Pointer over a node of the open group.</summary>
    public void MoveItemTo(int item) { if (Active is { } g && item >= 0 && item < g.Items.Count) ActiveItem = item; }

    // Keyboard: Up/Down walk the current column, Right goes into the nodes, Left back to the groups, Enter chooses.
    public void MoveDown() => Step(1);
    public void MoveUp() => Step(-1);

    private void Step(int d)
    {
        if (Groups.Count == 0) return;
        if (ActiveItem >= 0 && Active is { } g) ActiveItem = (ActiveItem + d + g.Items.Count) % g.Items.Count;
        else { ActiveGroup = ActiveGroup < 0 ? (d > 0 ? 0 : Groups.Count - 1) : (ActiveGroup + d + Groups.Count) % Groups.Count; ActiveItem = -1; }
    }

    public void MoveRight() { if (Active is { Items.Count: > 0 }) ActiveItem = 0; }
    public void MoveLeft() => ActiveItem = -1;

    public void AcceptActive()
    {
        if (Active is { } g && ActiveItem >= 0 && ActiveItem < g.Items.Count) Choose(g.Items[ActiveItem]);
        else MoveRight();
    }

    /// <summary>Adds the chosen node (or saved group) at the place the menu was opened, and closes the menu.</summary>
    public void Choose(PaletteItem item)
    {
        Close();
        if (item.TypeId.StartsWith("template:")) _canvas.InsertTemplate(item.TypeId["template:".Length..], CanvasX - NodeLayout.Width / 2, CanvasY - 20);
        else _canvas.AddNode(item.TypeId, CanvasX - NodeLayout.Width / 2, CanvasY - NodeLayout.HeaderHeight / 2);
    }
}
