using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NodeEditor.Presentation;
using NodeEditor.Presentation.Playback;

namespace NodeEditor.App;

public sealed partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    private static readonly FilePickerFileType WorkflowFiles = new("Node workflow") { Patterns = new[] { "*.json" } };

    public MainWindow()
    {
        InitializeComponent();
        Ask = (title, text, buttons) => ChoiceDialog.AskAsync(this, title, text, buttons);
        _vm = MainViewModel.CreateDefault();
        _vm.UiInvoke = a => Dispatcher.UIThread.Post(a);          // players and renders finish on other threads
        _vm.Canvas.UiInvoke = _vm.UiInvoke;                       // background probing too
        DataContext = _vm;
        Closing += async (_, e) =>
        {
            if (_closeConfirmed || !_vm.IsDirty) return;
            e.Cancel = true;                                   // decide first, close afterwards
            if (await ConfirmDiscardAsync("close")) { _closeConfirmed = true; Close(); }
        };
        Opened += async (_, _) => await _vm.DetectFfmpegAsync();
        AttachPreview();
        WireOverlays();
        AttachNodeControls();
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Canvas)) AttachNodeControls(); };
        _vm.RenameNodeRequested += n => Dispatcher.UIThread.Post(() => { this.FindControl<TextBox>("LabelBox")?.Focus(); });
        var palette = this.FindControl<Border>("PalettePanel")!;
        palette.AddHandler(PointerPressedEvent, OnPalettePressed, RoutingStrategies.Tunnel);
        palette.AddHandler(PointerMovedEvent, OnPaletteMoved, RoutingStrategies.Tunnel);
        palette.AddHandler(PointerReleasedEvent, (_, _) => _dragCandidate = null, RoutingStrategies.Tunnel);
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Preview)) AttachPreview(); };
        HookExecution();
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Execution)) HookExecution(); };
    }

    private ExecutionViewModel? _hookedExecution;
    private NodeControlsLayer? _nodeControls;
    private CanvasOverlay? _canvasOverlay;

    /// <summary>The settings inside the nodes, and the layer above them for drag lines and the minimap. Rebuilt when another project is opened.</summary>
    public NodeControlsLayer? NodeControls => _nodeControls;

    private void AttachNodeControls()
    {
        var canvas = this.FindControl<NodeCanvas>("Canvas")!;
        var host = (Panel)canvas.Parent!;
        if (_nodeControls is not null) { foreach (var b in _nodeControls.Bodies) b.Detach(); host.Children.Remove(_nodeControls); }
        if (_canvasOverlay is not null) host.Children.Remove(_canvasOverlay);
        var at = host.Children.IndexOf(canvas) + 1;
        _nodeControls = new NodeControlsLayer(canvas, _vm.Canvas, s => _ = BrowseAsync(s));
        _canvasOverlay = new CanvasOverlay(canvas);
        host.Children.Insert(at, _nodeControls);
        host.Children.Insert(at + 1, _canvasOverlay);
    }

    /// <summary>When a run produces an analysis result, show the Run log tab where it is written.</summary>
    private void HookExecution()
    {
        if (ReferenceEquals(_hookedExecution, _vm.Execution)) return;
        _hookedExecution = _vm.Execution;
        _vm.Execution.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExecutionViewModel.LastAnalysis) && _vm.Execution.LastAnalysis is not null)
                Dispatcher.UIThread.Post(() => { if (this.FindControl<TabControl>("BottomTabs") is { } tabs) tabs.SelectedIndex = tabs.ItemCount - 1; });
        };
    }

    private bool _seekDragging;
    private bool _seekWired;
    private PreviewViewModel? _attachedPreview;

    private void AttachPreview()
    {
        var preview = _vm.Preview;
        if (ReferenceEquals(preview, _attachedPreview)) return;
        _attachedPreview = preview;
        var video = this.FindControl<VideoView>("Video")!;
        video.Attach(preview);
        var seek = this.FindControl<Slider>("SeekBar")!;
        preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PreviewViewModel.PositionFraction) && !_seekDragging)
                Dispatcher.UIThread.Post(() => seek.Value = preview.PositionFraction);
            if (e.PropertyName == nameof(PreviewViewModel.IsRendering) && preview.IsRendering)
                Dispatcher.UIThread.Post(ShowPreviewTab);
        };
        if (_seekWired) return;
        _seekWired = true;
        video.Clicked += () => _ = _vm.Preview.TogglePlayAsync();
        video.DoubleClicked += OpenFullScreenPreview;
        seek.AddHandler(PointerPressedEvent, (_, _) => _seekDragging = true, RoutingStrategies.Tunnel);
        seek.AddHandler(PointerReleasedEvent, async (_, _) =>
        {
            _seekDragging = false;
            if (_vm.Preview.HasMedia) await _vm.Preview.SeekFractionAsync(seek.Value);
        }, RoutingStrategies.Tunnel);
    }

    private void ShowPreviewTab()
    {
        if (this.FindControl<TabControl>("BottomTabs") is { } tabs) tabs.SelectedIndex = 0;
    }

    private async void OnPreviewClick(object? sender, RoutedEventArgs e)
    {
        ShowPreviewTab();
        await _vm.Preview.PreviewSelectedAsync();
    }

    private void OpenFullScreenPreview()
    {
        if (!_vm.Preview.HasMedia) return;
        new PreviewWindow(_vm.Preview, fullScreen: true).Show(this);
    }

    private void OnPreviewFullScreen(object? sender, RoutedEventArgs e) => OpenFullScreenPreview();

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && _vm.Preview.HasMedia && e.Source is not (TextBox or ComboBox or Slider))
        {
            switch (e.Key)
            {
                case Key.Space: e.Handled = true; await _vm.Preview.TogglePlayAsync(); return;
                case Key.OemComma: e.Handled = true; await _vm.Preview.StepAsync(-1); return;
                case Key.OemPeriod: e.Handled = true; await _vm.Preview.StepAsync(1); return;
            }
        }
        if (e.Key == Key.N && e.KeyModifiers == KeyModifiers.Control) { e.Handled = true; OnNew(null, new RoutedEventArgs()); return; }
        if (e.Key == Key.O && e.KeyModifiers == KeyModifiers.Control) { e.Handled = true; OnOpen(null, new RoutedEventArgs()); return; }
        if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { e.Handled = true; await SaveAsync(forcePicker: e.KeyModifiers.HasFlag(KeyModifiers.Shift)); }
    }

    private void InitializeComponent() => Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);

    // ------------------------------------------------------------------ files

    /// <summary>How questions are put to the person. Replaced by tests.</summary>
    public Func<string, string, string[], Task<int>> Ask { get; set; } = null!;

    private bool _closeConfirmed;

    /// <summary>Closes without the unsaved-changes question (for tests and for after the question was answered).</summary>
    public void CloseWithoutAsking() { _closeConfirmed = true; Close(); }

    /// <summary>True when it is fine to throw away the current document: it is saved, or the person said so.</summary>
    public async Task<bool> ConfirmDiscardAsync(string action)
    {
        if (!_vm.IsDirty) return true;
        var answer = await Ask("Unsaved changes", $"'{_vm.DocumentName}' has changes that are not saved. Save them before you {action}?", new[] { "Save", "Don't save", "Cancel" });
        if (answer == 1) return true;
        if (answer != 0) return false;
        await SaveAsync(forcePicker: false);
        return !_vm.IsDirty;       // the save picker was cancelled or saving failed: stay where we are
    }

    private async void OnNew(object? sender, RoutedEventArgs e)
    {
        if (await ConfirmDiscardAsync("start a new one")) _vm.New();
    }

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardAsync("open another")) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open workflow", AllowMultiple = false, FileTypeFilter = new[] { WorkflowFiles },
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        try { _vm.Open(path); _vm.Message = ""; }
        catch (Exception ex) { _vm.Message = $"Could not open that file: {ex.Message}"; }
    }

    private async void OnSave(object? sender, RoutedEventArgs e) => await SaveAsync(forcePicker: false);
    private async void OnSaveAs(object? sender, RoutedEventArgs e) => await SaveAsync(forcePicker: true);

    private async Task SaveAsync(bool forcePicker)
    {
        try
        {
            var path = _vm.FilePath;
            if (path is null || forcePicker)
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save workflow", SuggestedFileName = _vm.DocumentName, DefaultExtension = "json",
                    FileTypeChoices = new[] { WorkflowFiles },
                });
                path = file?.TryGetLocalPath();
                if (path is null) return;
            }
            _vm.Save(path);
            _vm.Message = "Saved.";
        }
        catch (Exception ex) { _vm.Message = $"Could not save: {ex.Message}"; }
    }

    // ------------------------------------------------------------------ palette and issues

    private void OnPaletteItemClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not PaletteItem item) return;
        var centre = this.FindControl<NodeCanvas>("Canvas")!.ViewCenter;
        // Stagger so repeated clicks don't stack nodes exactly on top of each other.
        var offset = (_vm.Canvas.Nodes.Count % 8) * 24;
        if (item.TypeId.StartsWith("template:")) _vm.Canvas.InsertTemplate(item.TypeId["template:".Length..], centre.X - 110 + offset, centre.Y - 80 + offset);
        else _vm.Canvas.AddNode(item.TypeId, centre.X - 110 + offset, centre.Y - 40 + offset);
    }

    // ---- dragging from the palette onto the canvas

    private PaletteItem? _dragCandidate;
    private Point _dragStart;

    private static PaletteItem? PaletteItemAt(object? source)
    {
        for (var v = source as Visual; v is not null; v = v.GetVisualParent())
            if (v is Button { DataContext: PaletteItem item }) return item;
        return null;
    }

    private void OnPalettePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragCandidate = PaletteItemAt(e.Source);
        _dragStart = e.GetPosition(this);
    }

    private async void OnPaletteMoved(object? sender, PointerEventArgs e)
    {
        if (_dragCandidate is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var d = e.GetPosition(this) - _dragStart;
        if (Math.Abs(d.X) + Math.Abs(d.Y) < 8) return;
        var item = _dragCandidate; _dragCandidate = null;
        var data = new DataObject();
        data.Set(NodeCanvas.DragFormat, item.TypeId);
        await DragDrop.DoDragDrop(e, data, DragDropEffects.Copy);
    }

    // ---- toolbar: arrange, fit

    private void OnAlign(object? sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.Tag is string tag && Enum.TryParse<AlignMode>(tag, out var mode)) _vm.Canvas.AlignSelection(mode);
    }

    private void OnDistribute(object? sender, RoutedEventArgs e) => _vm.Canvas.DistributeSelection((sender as MenuItem)?.Tag as string == "H");

    private void OnGroupSelection(object? sender, RoutedEventArgs e)
    {
        if (_vm.Canvas.GroupSelection() is { } frame) _vm.Canvas.RequestRename(frame);
    }

    private void OnSaveGroup(object? sender, RoutedEventArgs e) => _vm.Canvas.RequestSaveTemplate();
    private void OnFit(object? sender, RoutedEventArgs e) => this.FindControl<NodeCanvas>("Canvas")!.ZoomToFit(_vm.Canvas.SelectedNodes.Count > 0);

    // ---- quick-add search and the one-line prompt

    private NodeSearchViewModel? _wiredSearch;

    private void WireOverlays()
    {
        void Hook()
        {
            if (ReferenceEquals(_wiredSearch, _vm.Search)) return;
            _wiredSearch = _vm.Search;
            _vm.Search.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(NodeSearchViewModel.IsOpen) && _vm.Search.IsOpen)
                    Dispatcher.UIThread.Post(() => { var box = this.FindControl<TextBox>("SearchBox"); box?.Focus(); box?.SelectAll(); }, DispatcherPriority.Input);
            };
        }
        Hook();
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Search)) Hook(); };
        _vm.Prompt.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PromptViewModel.IsOpen) && _vm.Prompt.IsOpen)
                Dispatcher.UIThread.Post(() => { var box = this.FindControl<TextBox>("PromptBox"); box?.Focus(); box?.SelectAll(); }, DispatcherPriority.Input);
        };
        this.FindControl<TextBox>("SearchBox")!.KeyDown += OnSearchKeyDown;
        this.FindControl<TextBox>("PromptBox")!.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { _vm.Prompt.Accept(); e.Handled = true; }
            else if (e.Key == Key.Escape) { _vm.Prompt.Cancel(); e.Handled = true; }
        };
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: _vm.Search.Move(1); e.Handled = true; break;
            case Key.Up: _vm.Search.Move(-1); e.Handled = true; break;
            case Key.Enter: _vm.Search.Accept(); FocusCanvas(); e.Handled = true; break;
            case Key.Escape: _vm.Search.Close(); FocusCanvas(); e.Handled = true; break;
        }
    }

    private void OnSearchDoubleTapped(object? sender, TappedEventArgs e) { _vm.Search.Accept(); FocusCanvas(); }
    private void OnPromptOk(object? sender, RoutedEventArgs e) { _vm.Prompt.Accept(); FocusCanvas(); }
    private void OnPromptCancel(object? sender, RoutedEventArgs e) { _vm.Prompt.Cancel(); FocusCanvas(); }
    private void FocusCanvas() => this.FindControl<NodeCanvas>("Canvas")?.Focus();

    private void OnIssueDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as ListBox)?.SelectedItem is not IssueViewModel { NodeId: { } id }) return;
        _vm.Canvas.Select(_vm.Canvas.Nodes.FirstOrDefault(n => n.Id == id));
    }

    // ------------------------------------------------------------------ inspector

    // A text box commits only if the user changed it while it had focus. Without this, a box that is created
    // or removed while the inspector rebuilds could write its (still empty) text over a real value.
    private void OnSettingFocus(object? sender, GotFocusEventArgs e)
    {
        if (sender is TextBox box) box.Tag = box.Text ?? "";
    }

    private void OnSettingCommit(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: SettingViewModel setting } box) return;
        var original = box.Tag as string;
        box.Tag = null;
        if (original is not null && (box.Text ?? "") != original)
            setting.Text = box.Text ?? "";
    }

    private void OnSettingKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        OnSettingCommit(sender, e);
        e.Handled = true;
    }

    private async void OnSettings(object? sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_vm.SettingsPanel);
        await dialog.ShowDialog(this);
    }

    private void OnBrowsePath(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is SettingViewModel setting) _ = BrowseAsync(setting);
    }

    /// <summary>Chooses a file for a path setting, from the inspector or from inside a node.</summary>
    public async Task BrowseAsync(SettingViewModel setting)
    {
        var isOutput = setting.Id == "path" && setting.Owner.Definition is { IsSink: true };
        string? path;
        if (isOutput)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Output file" });
            path = file?.TryGetLocalPath();
        }
        else
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose a media file", AllowMultiple = false });
            path = files.FirstOrDefault()?.TryGetLocalPath();
        }
        if (path is not null) setting.Text = path;
    }

    private void OnLabelFocus(object? sender, GotFocusEventArgs e)
    {
        if (sender is TextBox box) box.Tag = box.Text ?? "";
    }

    private void OnLabelCommit(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box) return;
        var original = box.Tag as string;
        box.Tag = null;
        if (original is not null && (box.Text ?? "") != original) _vm.Inspector.Label = box.Text ?? "";
    }

    private void OnLabelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        OnLabelCommit(sender, e);
        e.Handled = true;
    }
}
