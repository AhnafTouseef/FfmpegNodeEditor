using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>The properties panel (sections, colour chart, socket list, width), the bottom dock and the toolbar menus.</summary>
public sealed partial class MainWindow
{
    /// <summary>The height of the bottom panel when it is closed: just its tabs.</summary>
    public const double DockClosedHeight = 38;

    private void WirePanel()
    {
        BuildToolbarMenus();
        WireSidebar();
        WireDock();
        WireInspectorPanel();
    }

    // ------------------------------------------------------------------ the right panel: width

    private void WireSidebar()
    {
        var grid = this.FindControl<Grid>("MainGrid")!;
        var gap = grid.ColumnDefinitions[1]; var side = grid.ColumnDefinitions[2];
        void Apply()
        {
            var open = _vm.IsSidebarOpen;
            gap.Width = open ? GridLength.Auto : new GridLength(0);
            side.MinWidth = open ? 240 : 0;
            side.Width = open ? new GridLength(_vm.SidebarWidth) : new GridLength(0);
        }
        Apply();
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(MainViewModel.IsSidebarOpen) or nameof(MainViewModel.SidebarWidth)) Apply(); };
        this.FindControl<GridSplitter>("SideSplitter")!.DragCompleted += (_, _) =>
        {
            if (side.ActualWidth > 0) _vm.SidebarWidth = side.ActualWidth;
            side.Width = new GridLength(_vm.SidebarWidth);
        };
    }

    // ------------------------------------------------------------------ the bottom panel: closed until it has something to show

    private void WireDock()
    {
        var editor = this.FindControl<Grid>("EditorGrid")!;
        var row = editor.RowDefinitions[2]; var gap = editor.RowDefinitions[1];
        var toggle = this.FindControl<Button>("DockToggle")!;
        var splitter = this.FindControl<GridSplitter>("DockSplitter")!;
        void Apply()
        {
            var open = _vm.IsDockOpen;
            gap.Height = open ? GridLength.Auto : new GridLength(0);
            splitter.IsVisible = open;
            row.MinHeight = open ? 120 : DockClosedHeight;
            row.Height = new GridLength(open ? _vm.DockHeight : DockClosedHeight);
            row.MaxHeight = open ? double.PositiveInfinity : DockClosedHeight;
            toggle.Content = open ? "▾" : "▴";
            // closed: only the tab strip shows, never the top edge of the page underneath
            var tabs0 = this.FindControl<TabControl>("BottomTabs")!;
            foreach (var host in tabs0.GetVisualDescendants().OfType<ContentPresenter>().Where(x => x.Name == "PART_SelectedContentHost")) host.IsVisible = open;
        }
        this.FindControl<TabControl>("BottomTabs")!.TemplateApplied += (_, _) => Apply();
        Apply();
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(MainViewModel.IsDockOpen) or nameof(MainViewModel.DockHeight)) Apply(); };
        toggle.Click += (_, _) => { _vm.IsDockOpen = !_vm.IsDockOpen; };
        splitter.DragCompleted += (_, _) => { if (row.ActualHeight > 0) _vm.DockHeight = row.ActualHeight; };
        // Clicking a tab while the panel is closed opens it.
        this.FindControl<TabControl>("BottomTabs")!.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_vm.IsDockOpen) return;
            for (var v = e.Source as Visual; v is not null; v = v.GetVisualParent()) if (v is TabItem) { _vm.IsDockOpen = true; return; }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Opens the bottom panel (something has arrived for it).</summary>
    public void OpenDock() => _vm.IsDockOpen = true;

    private void OnErrorsClick(object? sender, PointerPressedEventArgs e)
    {
        OpenDock();
        this.FindControl<TabControl>("BottomTabs")!.SelectedItem = this.FindControl<TabItem>("ProblemsTab");
    }

    // ------------------------------------------------------------------ toolbar menus

    private static MenuItem Item(string header, Action click, string? gesture = null, bool? check = null)
    {
        var item = new MenuItem { Header = header, InputGesture = gesture is null ? null : KeyGesture.Parse(gesture) };
        if (check is { } on) { item.ToggleType = MenuItemToggleType.CheckBox; item.IsChecked = on; }
        item.Click += (_, _) => click();
        return item;
    }

    private void BuildToolbarMenus()
    {
        var file = new MenuFlyout();
        file.Items.Add(Item("New", () => OnNew(null, new RoutedEventArgs()), "Ctrl+N"));
        file.Items.Add(Item("Open…", () => OnOpen(null, new RoutedEventArgs()), "Ctrl+O"));
        file.Items.Add(new Separator());
        file.Items.Add(Item("Save", () => OnSave(null, new RoutedEventArgs()), "Ctrl+S"));
        file.Items.Add(Item("Save as…", () => OnSaveAs(null, new RoutedEventArgs()), "Ctrl+Shift+S"));
        this.FindControl<Button>("FileButton")!.Flyout = file;

        var view = new MenuFlyout();
        MenuItem snap = null!, mini = null!, side = null!, dock = null!;
        snap = Item("Snap to grid", () => _vm.Canvas.SnapToGrid = !_vm.Canvas.SnapToGrid, check: _vm.Canvas.SnapToGrid);
        mini = Item("Minimap", () => _vm.Canvas.ShowMinimap = !_vm.Canvas.ShowMinimap, check: _vm.Canvas.ShowMinimap);
        side = Item("Properties panel", () => _vm.ToggleSidebar(), "N", _vm.IsSidebarOpen);
        dock = Item("Bottom panel (preview, problems, command, log)", () => _vm.IsDockOpen = !_vm.IsDockOpen, check: _vm.IsDockOpen);
        view.Items.Add(snap); view.Items.Add(mini); view.Items.Add(new Separator());
        view.Items.Add(side); view.Items.Add(dock); view.Items.Add(new Separator());
        view.Items.Add(Item("Fit all", () => OnFit(null, new RoutedEventArgs())));
        view.Items.Add(Item("Fit selection", () => this.FindControl<NodeCanvas>("Canvas")!.ZoomToFit(true)));
        view.Items.Add(new Separator());
        view.Items.Add(Item("What the sockets mean", () => ShowSocketGuide()));
        view.Items.Add(Item("Keyboard and mouse shortcuts", () => ShowShortcuts(), "F1"));
        view.Opening += (_, _) =>
        {
            snap.IsChecked = _vm.Canvas.SnapToGrid; mini.IsChecked = _vm.Canvas.ShowMinimap;
            side.IsChecked = _vm.IsSidebarOpen; dock.IsChecked = _vm.IsDockOpen;
        };
        this.FindControl<Button>("ViewButton")!.Flyout = view;
    }

    private SocketGuideWindow? _socketGuide;

    public void ShowSocketGuide()
    {
        if (_socketGuide is not null) { _socketGuide.Activate(); return; }
        _socketGuide = new SocketGuideWindow();
        _socketGuide.Closed += (_, _) => _socketGuide = null;
        _socketGuide.Show(this);
    }

    private void OnSocketGuide(object? sender, RoutedEventArgs e) => ShowSocketGuide();

    // ------------------------------------------------------------------ the node / group panel

    private InspectorViewModel? _wiredInspector;
    private IDisposable? _colorScope;

    private void WireInspectorPanel()
    {
        void Hook()
        {
            if (ReferenceEquals(_wiredInspector, _vm.Inspector)) return;
            _wiredInspector = _vm.Inspector;
            _vm.Inspector.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(InspectorViewModel.Subject) or null) ShowPanelBody();
                if (e.PropertyName is nameof(InspectorViewModel.ColorStart) or nameof(InspectorViewModel.ColorText) or null) UpdateColorButton();
            };
            ShowPanelBody(); UpdateColorButton();
        }
        Hook();
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Inspector)) Hook(); };
        this.FindControl<Button>("ColorButton")!.Click += OnColorButton;
    }

    /// <summary>The Settings section: the controls of the selected node, built again for the panel.</summary>
    private void ShowPanelBody()
    {
        if (this.FindControl<PanelBodyHost>("PanelBody") is { } host) host.Show(_vm.Canvas, _vm.Inspector.Subject, s => _ = BrowseAsync(s));
    }

    private void UpdateColorButton()
    {
        if (this.FindControl<Button>("ColorButton") is not { } button) return;
        button.Background = ColorEditing.TryParse(_vm.Inspector.ColorStart, out var c, out var _a) ? new SolidColorBrush(c) : Brushes.Gray;
        if (this.FindControl<TextBlock>("ColorLabel") is { } label)
            label.Text = _vm.Inspector.HasNode && _vm.Inspector.ColorText.Length == 0 ? "standard" : _vm.Inspector.ColorText;
    }

    /// <summary>Opens the colour chart for the selected node's body (or the selected group). Dragging in it changes the colour live; closing it ends one undo step.</summary>
    private void OnColorButton(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || !_vm.Inspector.HasSubject) return;
        var inspector = _vm.Inspector;
        var chart = new ColorChart(inspector.ColorStart, inspector.HasNode);
        var flyout = new Flyout { Content = chart, Placement = PlacementMode.LeftEdgeAlignedTop };
        chart.Changed += hex => inspector.SetColor(hex);
        chart.ResetRequested += () => { inspector.ResetColor(); flyout.Hide(); };
        flyout.Opened += (_, _) => _colorScope = _vm.Canvas.Editor.BeginGroup(inspector.HasNode ? "Colour node" : "Colour group");
        flyout.Closed += (_, _) => { _colorScope?.Dispose(); _colorScope = null; FocusCanvas(); };
        flyout.ShowAt(button);
    }

    // ---- sockets list

    private void OnSocketNameFocus(object? sender, GotFocusEventArgs e)
    {
        if (sender is not TextBox { DataContext: SocketEntry entry } box) return;
        box.Tag = box.Text ?? "";
        _vm.Inspector.SelectedSocket = entry;
    }

    private void OnSocketNameCommit(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: SocketEntry entry } box) return;
        var original = box.Tag as string;
        box.Tag = null;
        if (original is not null && (box.Text ?? "") != original) entry.Name = box.Text ?? "";
    }

    private void OnSocketNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && sender is TextBox { DataContext: SocketEntry entry } cancel) { cancel.Text = entry.Name; cancel.Tag = null; FocusCanvas(); e.Handled = true; return; }
        if (e.Key != Key.Enter) return;
        OnSocketNameCommit(sender, e);
        e.Handled = true;
    }

    private void OnAddSocket(object? sender, RoutedEventArgs e)
    {
        var inspector = _vm.Inspector;
        if (inspector.AddOptions.Count == 0 || sender is not Control anchor) return;
        if (inspector.AddOptions.Count == 1) { inspector.AddSocket(0); return; }
        var menu = new MenuFlyout();
        for (var i = 0; i < inspector.AddOptions.Count; i++)
        {
            var index = i;
            menu.Items.Add(Item(inspector.AddOptions[i].Label, () => inspector.AddSocket(index)));
        }
        menu.ShowAt(anchor);
    }

    private void OnRemoveSocket(object? sender, RoutedEventArgs e) => _vm.Inspector.RemoveSelectedSocket();
}
