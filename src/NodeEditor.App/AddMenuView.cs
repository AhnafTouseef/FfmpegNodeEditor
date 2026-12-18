using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// The Add menu, drawn over the canvas: the node groups in one column and, beside it, the nodes of the group under the pointer.
/// The control covers the whole canvas while it is open, so a click anywhere outside the two columns (and any right-click) closes it.
/// Its state lives in <see cref="AddMenuViewModel"/>; Up/Down/Left/Right/Enter/Escape are routed to that by the window.
/// </summary>
public sealed class AddMenuView : Canvas
{
    private static readonly IBrush PanelBrush = new SolidColorBrush(Color.Parse("#F01E1F25"));
    private static readonly IBrush Edge = new SolidColorBrush(Color.Parse("#5AA9FF"));
    private static readonly IBrush Hot = new SolidColorBrush(Color.Parse("#3D5AA9FF"));
    private static readonly IBrush Plain = Brushes.Transparent;
    private const double GroupWidth = 190, ItemWidth = 260, RowHeight = 26;

    private AddMenuViewModel? _vm;
    private readonly Border _groupsPanel = new() { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Edge, Background = PanelBrush, Padding = new Thickness(4), Width = GroupWidth };
    private readonly Border _itemsPanel = new() { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Edge, Background = PanelBrush, Padding = new Thickness(4), Width = ItemWidth };
    private readonly StackPanel _groupRows = new();
    private readonly StackPanel _itemRows = new();
    private readonly ScrollViewer _itemScroll;
    private readonly List<Border> _groupBorders = new();
    private readonly List<Border> _itemBorders = new();

    public AddMenuView()
    {
        Background = Brushes.Transparent;          // takes the clicks that land outside the columns
        IsVisible = false;
        _groupsPanel.Child = _groupRows;
        _itemScroll = new ScrollViewer { Content = _itemRows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _itemsPanel.Child = _itemScroll;
        Children.Add(_groupsPanel);
        Children.Add(_itemsPanel);
        _itemsPanel.IsVisible = false;
        _groupsPanel.AddHandler(PointerPressedEvent, Swallow, Avalonia.Interactivity.RoutingStrategies.Bubble);
        _itemsPanel.AddHandler(PointerPressedEvent, Swallow, Avalonia.Interactivity.RoutingStrategies.Bubble);
        DataContextChanged += (_, _) => Hook(DataContext as AddMenuViewModel);
        SizeChanged += (_, _) => { if (_vm is { IsOpen: true }) Place(); };
    }

    /// <summary>True while the menu is on screen (for tests).</summary>
    public bool IsOpen => _vm?.IsOpen == true;
    public IReadOnlyList<Border> GroupRows => _groupBorders;
    public IReadOnlyList<Border> ItemRows => _itemBorders;
    public Border GroupsPanel => _groupsPanel;
    public Border ItemsPanel => _itemsPanel;

    private void Hook(AddMenuViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null) _vm.PropertyChanged -= OnChanged;
        _vm = vm;
        if (_vm is not null) _vm.PropertyChanged += OnChanged;
        Sync();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AddMenuViewModel.IsOpen): Sync(); break;
            case nameof(AddMenuViewModel.ActiveGroup): BuildItems(); Highlight(); Place(); break;
            case nameof(AddMenuViewModel.ActiveItem): Highlight(); break;
        }
    }

    // A press inside a column belongs to the menu: the row it hit handles it, nothing else may see it.
    private static void Swallow(object? sender, PointerPressedEventArgs e) => e.Handled = true;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled) return;
        _vm?.Close();                      // blank area, left, middle or right button alike
        e.Handled = true;
    }

    private void Sync()
    {
        var open = _vm?.IsOpen == true;
        IsVisible = open;
        if (!open) return;
        BuildGroups();
        BuildItems();
        Highlight();
        Place();
    }

    private void BuildGroups()
    {
        _groupRows.Children.Clear();
        _groupBorders.Clear();
        if (_vm is null) return;
        for (var i = 0; i < _vm.Groups.Count; i++)
        {
            var index = i;
            var row = new Border { Height = RowHeight, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 0), Background = Plain };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(new TextBlock { Text = _vm.Groups[i].Name, VerticalAlignment = VerticalAlignment.Center });
            var arrow = new TextBlock { Text = "▸", Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(arrow, 1); grid.Children.Add(arrow);
            row.Child = grid;
            row.PointerEntered += (_, _) => _vm?.Hover(index);
            row.PointerPressed += (_, e) => { _vm?.Hover(index); _vm?.MoveRight(); e.Handled = true; };
            _groupRows.Children.Add(row);
            _groupBorders.Add(row);
        }
    }

    private void BuildItems()
    {
        _itemRows.Children.Clear();
        _itemBorders.Clear();
        var group = _vm?.Active;
        _itemsPanel.IsVisible = group is not null;
        if (group is null || _vm is null) return;
        _itemScroll.Offset = default;
        foreach (var item in group.Items)
        {
            var captured = item;
            var row = new Border { Height = RowHeight, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 0), Background = Plain };
            row.Child = new TextBlock { Text = item.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(row, item.Quick);
            var index = _itemBorders.Count;
            row.PointerEntered += (_, _) => { if (_vm is { } vm) vm.MoveItemTo(index); };
            row.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) _vm?.Choose(captured);
                else _vm?.Close();
                e.Handled = true;
            };
            _itemRows.Children.Add(row);
            _itemBorders.Add(row);
        }
    }

    private void Highlight()
    {
        for (var i = 0; i < _groupBorders.Count; i++) _groupBorders[i].Background = i == _vm?.ActiveGroup ? Hot : Plain;
        for (var i = 0; i < _itemBorders.Count; i++) _itemBorders[i].Background = i == _vm?.ActiveItem ? Hot : Plain;
        if (_vm is { ActiveItem: >= 0 } && _vm.ActiveItem < _itemBorders.Count) _itemBorders[_vm.ActiveItem].BringIntoView();
    }

    /// <summary>Puts the columns where the menu was opened, moved as far as needed to stay inside the canvas.</summary>
    private void Place()
    {
        if (_vm is not { IsOpen: true } || Bounds.Width <= 0) return;
        var maxH = Math.Max(120, Bounds.Height - 16);
        _groupsPanel.MaxHeight = maxH;
        _groupsPanel.Measure(Size.Infinity);
        var gh = Math.Min(_groupsPanel.DesiredSize.Height, maxH);
        var x = Math.Clamp(_vm.ScreenX, 4, Math.Max(4, Bounds.Width - GroupWidth - 4));
        var y = Math.Clamp(_vm.ScreenY, 4, Math.Max(4, Bounds.Height - gh - 4));
        SetLeft(_groupsPanel, x); SetTop(_groupsPanel, y);

        if (!_itemsPanel.IsVisible) return;
        _itemsPanel.MaxHeight = maxH;
        _itemsPanel.Measure(Size.Infinity);
        var ih = Math.Min(_itemsPanel.DesiredSize.Height, maxH);
        var rowTop = y + 4 + Math.Max(0, _vm.ActiveGroup) * RowHeight;
        var ix = x + GroupWidth - 2;
        if (ix + ItemWidth > Bounds.Width - 4) ix = Math.Max(4, x - ItemWidth + 2);      // no room on the right: open on the left
        var iy = Math.Clamp(rowTop - 4, 4, Math.Max(4, Bounds.Height - ih - 4));
        SetLeft(_itemsPanel, ix); SetTop(_itemsPanel, iy);
    }
}
