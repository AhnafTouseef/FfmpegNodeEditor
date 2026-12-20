using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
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
    private const double GroupWidth = 190, ItemWidth = 260, RowHeight = 26, HintHeight = 24, SearchWidth = 420;
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#7DBBFF"));
    private static readonly IBrush Dim = new SolidColorBrush(Color.Parse("#99FFFFFF"));

    private AddMenuViewModel? _vm;
    private readonly Border _groupsPanel = new() { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Edge, Background = PanelBrush, Padding = new Thickness(4), Width = GroupWidth };
    private readonly Border _itemsPanel = new() { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Edge, Background = PanelBrush, Padding = new Thickness(4), Width = ItemWidth };
    private readonly StackPanel _groupRows = new();
    private readonly StackPanel _itemRows = new();
    private readonly ScrollViewer _itemScroll;
    private readonly List<Border> _groupBorders = new();
    private readonly List<Border> _itemBorders = new();

    // The search view: a box that shows what is being typed, and the ranked list under it.
    private readonly Border _searchPanel = new() { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Edge, Background = PanelBrush, Padding = new Thickness(4), Width = SearchWidth, IsVisible = false };
    private readonly TextBlock _queryText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _resultRows = new();
    private readonly ScrollViewer _resultScroll;
    private readonly List<Border> _resultBorders = new();

    public AddMenuView()
    {
        Background = Brushes.Transparent;          // takes the clicks that land outside the columns
        IsVisible = false;
        var hint = new TextBlock { Text = "Type to search", Opacity = 0.55, FontStyle = FontStyle.Italic, Margin = new Thickness(8, 0, 8, 0), Height = HintHeight, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 4, 0, 0) };
        _groupsPanel.Child = new StackPanel { Children = { hint, _groupRows } };
        var box = new Border { Height = 30, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 0), Margin = new Thickness(0, 0, 0, 4), Background = new SolidColorBrush(Color.Parse("#33000000")), BorderBrush = Accent, BorderThickness = new Thickness(1) };
        var boxRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        boxRow.Children.Add(new TextBlock { Text = "Search", Foreground = Dim, VerticalAlignment = VerticalAlignment.Center });
        boxRow.Children.Add(_queryText);
        box.Child = boxRow;
        _resultScroll = new ScrollViewer { Content = _resultRows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 380 };
        _searchPanel.Child = new StackPanel { Children = { box, _resultScroll } };
        _searchPanel.AddHandler(PointerPressedEvent, Swallow, Avalonia.Interactivity.RoutingStrategies.Bubble);
        Children.Add(_searchPanel);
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
    /// <summary>The search view (for tests): the panel, the rows of results, and the text typed so far.</summary>
    public Border SearchPanel => _searchPanel;
    public IReadOnlyList<Border> ResultRows => _resultBorders;
    public string QueryText => _vm?.Query ?? "";

    private void Hook(AddMenuViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null) { _vm.PropertyChanged -= OnChanged; _vm.Results.CollectionChanged -= OnResultsChanged; }
        _vm = vm;
        if (_vm is not null) { _vm.PropertyChanged += OnChanged; _vm.Results.CollectionChanged += OnResultsChanged; }
        Sync();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AddMenuViewModel.IsOpen): Sync(); break;
            case nameof(AddMenuViewModel.ActiveGroup): BuildItems(); Highlight(); Place(); break;
            case nameof(AddMenuViewModel.ActiveItem): Highlight(); break;
            case nameof(AddMenuViewModel.Query): _queryText.Inlines = QueryInlines(); break;
            case nameof(AddMenuViewModel.IsSearching): ShowMode(); Place(); break;
            case nameof(AddMenuViewModel.SelectedResult): Highlight(); break;
        }
    }

    private void OnResultsChanged(object? sender, NotifyCollectionChangedEventArgs e) { BuildResults(); Highlight(); Place(); }

    /// <summary>The typed text, then a caret.</summary>
    private InlineCollection QueryInlines() =>
        new() { new Avalonia.Controls.Documents.Run(_vm?.Query ?? ""), new Avalonia.Controls.Documents.Run("▏") { Foreground = Accent } };

    /// <summary>Shows either the group columns or the search list.</summary>
    private void ShowMode()
    {
        var searching = _vm?.IsSearching == true;
        _searchPanel.IsVisible = searching;
        _groupsPanel.IsVisible = !searching;
        _itemsPanel.IsVisible = !searching && _vm?.Active is not null;
    }

    private void BuildResults()
    {
        foreach (var old in _resultBorders) ToolTip.SetIsOpen(old, false);   // a tip must not outlive its row
        _resultRows.Children.Clear();
        _resultBorders.Clear();
        _queryText.Inlines = QueryInlines();
        if (_vm is null || !_vm.IsSearching) return;
        _resultScroll.Offset = default;
        if (_vm.Results.Count == 0)
        {
            _resultRows.Children.Add(new TextBlock { Text = $"Nothing matches \"{_vm.Query}\"", Opacity = 0.6, Margin = new Thickness(8, 6) });
            return;
        }
        for (var i = 0; i < _vm.Results.Count; i++)
        {
            var match = _vm.Results[i]; var index = i;
            var row = new Border { Height = RowHeight, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 0), Background = Plain };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Inlines = HighlightedName(match) };
            var where = new TextBlock { Text = match.Item.Category, Foreground = Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            Grid.SetColumn(where, 1);
            grid.Children.Add(name); grid.Children.Add(where);
            row.Child = grid;
            ToolTip.SetTip(row, match.Item.Quick);
            row.PointerEntered += (_, _) => _vm?.MoveResultTo(index);
            row.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) _vm?.Choose(match.Item);
                else _vm?.Close();
                e.Handled = true;
            };
            _resultRows.Children.Add(row);
            _resultBorders.Add(row);
        }
    }

    /// <summary>The node's name with the letters that matched what was typed in the accent colour and bold.</summary>
    private static InlineCollection HighlightedName(MenuMatch match)
    {
        var inlines = new InlineCollection();
        var name = match.Item.Name;
        var hit = match.Positions.ToHashSet();
        for (var i = 0; i < name.Length;)
        {
            var on = hit.Contains(i);
            var j = i;
            while (j < name.Length && hit.Contains(j) == on) j++;
            var run = new Avalonia.Controls.Documents.Run(name[i..j]);
            if (on) { run.Foreground = Accent; run.FontWeight = FontWeight.Bold; }
            inlines.Add(run);
            i = j;
        }
        return inlines;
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
        BuildResults();
        ShowMode();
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
        foreach (var old in _itemBorders) ToolTip.SetIsOpen(old, false);
        _itemRows.Children.Clear();
        _itemBorders.Clear();
        var group = _vm?.Active;
        _itemsPanel.IsVisible = group is not null && _vm?.IsSearching != true;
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
        for (var i = 0; i < _resultBorders.Count; i++) _resultBorders[i].Background = i == _vm?.SelectedResult ? Hot : Plain;
        if (_vm is { SelectedResult: >= 0 } && _vm.SelectedResult < _resultBorders.Count) _resultBorders[_vm.SelectedResult].BringIntoView();
    }

    /// <summary>Puts the columns where the menu was opened, moved as far as needed to stay inside the canvas.</summary>
    private void Place()
    {
        if (_vm is not { IsOpen: true } || Bounds.Width <= 0) return;
        var maxH = Math.Max(120, Bounds.Height - 16);
        if (_vm.IsSearching)
        {
            _searchPanel.Measure(Size.Infinity);
            var sh = Math.Min(_searchPanel.DesiredSize.Height, maxH);
            SetLeft(_searchPanel, Math.Clamp(_vm.ScreenX, 4, Math.Max(4, Bounds.Width - SearchWidth - 4)));
            SetTop(_searchPanel, Math.Clamp(_vm.ScreenY, 4, Math.Max(4, Bounds.Height - sh - 4)));
            return;
        }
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
        var rowTop = y + 4 + HintHeight + Math.Max(0, _vm.ActiveGroup) * RowHeight;
        var ix = x + GroupWidth - 2;
        if (ix + ItemWidth > Bounds.Width - 4) ix = Math.Max(4, x - ItemWidth + 2);      // no room on the right: open on the left
        var iy = Math.Clamp(rowTop - 4, 4, Math.Max(4, Bounds.Height - ih - 4));
        SetLeft(_itemsPanel, ix); SetTop(_itemsPanel, iy);
    }
}
