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
        this.FindControl<ItemsControl>("CommandBlocks")!.ItemTemplate =
            new Avalonia.Controls.Templates.FuncDataTemplate<NodeEditor.Presentation.CommandBlock>((b, _) => b is null ? new Border() : new CodeBlockView(b));
        // The Add menu sits on the top layer, over the Add button itself; pressing that button while the menu is open reopens it under the button.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_vm is null || !_vm.AddMenu.IsOpen || this.FindControl<Button>("AddButton") is not { } button) return;
            var at = e.GetPosition(button);
            if (e.GetCurrentPoint(button).Properties.IsLeftButtonPressed && at.X >= 0 && at.Y >= 0 && at.X <= button.Bounds.Width && at.Y <= button.Bounds.Height)
            { e.Handled = true; OnAddClick(button, new RoutedEventArgs()); }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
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
        // Closing the window ends every program started for viewing or rendering, so nothing keeps playing or working in the background.
        Closed += (_, _) => { _vm.Preview.Dispose(); NodeEditor.Media.Probing.ChildProcesses.KillAll(); };
        AttachPreview();
        WireOverlays();
        AttachNodeControls();
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Canvas)) AttachNodeControls(); };
        _vm.RenameNodeRequested += n => Dispatcher.UIThread.Post(() => { this.FindControl<TextBox>("LabelBox")?.Focus(); });
        WireMenus();
        WirePanel();
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Preview)) AttachPreview(); };
        HookExecution();
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Execution)) HookExecution(); };
    }

    private CanvasViewModel? _rampCanvas;
    private TrimEditorWindow? _trimEditor;

    /// <summary>The big Trim editor (modal, because it edits the node as one step).</summary>
    public Task? OpenTrimEditor(NodeViewModel node)
    {
        if (_trimEditor is not null) { _trimEditor.Activate(); return null; }
        var editor = new TrimEditorWindow(_vm.Canvas, node, _vm.LiveWaveforms, _vm.Settings.TimecodeStyle);
        _trimEditor = editor;
        editor.Closed += (_, _) => _trimEditor = null;
        return editor.ShowDialog(this);
    }

    public TrimEditorWindow? TrimEditor => _trimEditor;

    private void OnRampEditorRequested(NodeViewModel node) => Dispatcher.UIThread.Post(() => OpenTrimEditor(node));

    private GraphEditorWindow? _graphEditor;

    /// <summary>The big editor for a node's curve, frequency band or channel grid (modal, one undo step).</summary>
    public Task? OpenGraphEditor(NodeViewModel node)
    {
        if (_graphEditor is not null) { _graphEditor.Activate(); return null; }
        if (node.Graph is null) return null;
        var editor = new GraphEditorWindow(_vm.Canvas, node, _vm.LiveFrames, _vm.Settings.GraphOnLeft);
        _graphEditor = editor;
        editor.Closed += (_, _) => _graphEditor = null;
        return editor.ShowDialog(this);
    }

    public GraphEditorWindow? GraphEditor => _graphEditor;

    private void OnGraphEditorRequested(NodeViewModel node) => Dispatcher.UIThread.Post(() => OpenGraphEditor(node));

    private RegionEditorWindow? _regionEditor;

    /// <summary>The big rectangle editor (modal, one undo step).</summary>
    public Task? OpenRegionEditor(NodeViewModel node)
    {
        if (_regionEditor is not null) { _regionEditor.Activate(); return null; }
        var editor = new RegionEditorWindow(_vm.Canvas, node, _vm.LiveFrames);
        _regionEditor = editor;
        editor.Closed += (_, _) => _regionEditor = null;
        return editor.ShowDialog(this);
    }

    public RegionEditorWindow? RegionEditor => _regionEditor;

    private void OnRegionEditorRequested(NodeViewModel node) => Dispatcher.UIThread.Post(() => OpenRegionEditor(node));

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
        if (_rampCanvas is not null) _rampCanvas.RampEditorRequested -= OnRampEditorRequested;
        _rampCanvas = _vm.Canvas; _rampCanvas.RampEditorRequested += OnRampEditorRequested;
        _rampCanvas.GraphEditorRequested -= OnGraphEditorRequested; _rampCanvas.GraphEditorRequested += OnGraphEditorRequested;
        _rampCanvas.RegionEditorRequested -= OnRegionEditorRequested; _rampCanvas.RegionEditorRequested += OnRegionEditorRequested;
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
                Dispatcher.UIThread.Post(() => { OpenDock(); if (this.FindControl<TabControl>("BottomTabs") is { } tabs) tabs.SelectedIndex = tabs.ItemCount - 1; });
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
        };
        if (_seekWired) return;
        _seekWired = true;
        WirePositionLabel();
        video.Clicked += () => _ = _vm.Preview.TogglePlayAsync();
        video.DoubleClicked += OpenFullScreenPreview;
        seek.AddHandler(PointerPressedEvent, (_, _) => _seekDragging = true, RoutingStrategies.Tunnel);
        seek.AddHandler(PointerReleasedEvent, async (_, _) =>
        {
            _seekDragging = false;
            if (_vm.Preview.HasMedia) await _vm.Preview.SeekFractionAsync(seek.Value);
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>The time next to the seek bar can be selected and copied, and its context menu copies it in the forms a Trim field takes.</summary>
    private void WirePositionLabel()
    {
        if (this.FindControl<SelectableTextBlock>("PositionLabel") is not { } label) return;
        async Task CopyAsync(string text) { if (Clipboard is { } clip && text.Length > 0) await clip.SetTextAsync(text); }
        MenuItem Item(string header, Func<string> text) { var m = new MenuItem { Header = header }; m.Click += async (_, _) => await CopyAsync(text()); return m; }
        var copySelection = new MenuItem { Header = "Copy selected text" };
        copySelection.Click += (_, _) => label.Copy();
        label.ContextMenu = new ContextMenu
        {
            ItemsSource = new object[]
            {
                copySelection,
                new Separator(),
                Item("Copy current time (seconds)", () => _vm.Preview.TimeText(PreviewViewModel.TimeCopy.Seconds)),
                Item("Copy current time (timecode)", () => _vm.Preview.TimeText(PreviewViewModel.TimeCopy.Timecode)),
                Item("Copy as HH:MM:SS.mmm", () => _vm.Preview.TimeText(PreviewViewModel.TimeCopy.TimecodeMilliseconds)),
                Item("Copy as HH:MM:SS:FF (frames)", () => _vm.Preview.TimeText(PreviewViewModel.TimeCopy.TimecodeFrames)),
                Item("Copy current frame number", () => _vm.Preview.TimeText(PreviewViewModel.TimeCopy.FrameNumber)),
                Item("Copy length (seconds)", () => _vm.Preview.TimeText(PreviewViewModel.TimeCopy.Duration)),
                Item("Copy time / length", () => _vm.Preview.TimeText(PreviewViewModel.TimeCopy.Both)),
            },
        };
    }

    /// <summary>
    /// Player keys, active while the picture has the keyboard (click it): Space or K play/pause, J and L jump 10 s back or forward, the arrows
    /// 1 s (Shift 10 s, Ctrl one frame), comma and period one frame, 0 or Home the start, End the end, 1–9 jump to 10–90 %, Up and Down the volume,
    /// M mutes, F opens full screen, Ctrl+C copies the current time, Ctrl+Shift+C as a timecode.
    /// </summary>
    internal async Task<bool> HandlePlayerKeyAsync(KeyEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is not VideoView) return false;
        return await PlayerKeys.HandleAsync(_vm.Preview, e, this, OpenFullScreenPreview);
    }

    private void ShowPreviewTab()
    {
        OpenDock();
        if (this.FindControl<TabControl>("BottomTabs") is { } tabs) tabs.SelectedIndex = 0;
    }

    private void OpenFullScreenPreview()
    {
        if (!_vm.Preview.HasMedia) return;
        new PreviewWindow(_vm.Preview, fullScreen: true).Show(this);
    }

    private void OnPreviewFullScreen(object? sender, RoutedEventArgs e) => OpenFullScreenPreview();

    /// <summary>True while the keyboard belongs to something that edits text: then Ctrl+A, Ctrl+Z, Delete and the like are for that text, not for the graph.</summary>
    private bool TypingInText(KeyEventArgs e) =>
        IsTextTarget(e.Source) || IsTextTarget(FocusManager?.GetFocusedElement());

    /// <summary>True for a control that takes typing (or arrow / letter keys itself), or anything inside one: a text box's inner parts count too.</summary>
    internal static bool IsTextTarget(object? target)
    {
        for (var v = target as Visual; v is not null; v = v.GetVisualParent())
            if (v is TextBox or ComboBox or Slider or NumericUpDown or SelectableTextBlock or AutoCompleteBox or RollerWheel or TimeRoller) return true;
        return false;
    }

    /// <summary>The graph's editing keys, which only apply when no text box is being typed in.</summary>
    private bool HandleGraphKey(KeyEventArgs e)
    {
        if (e.Handled || TypingInText(e)) return false;
        var m = e.KeyModifiers;
        switch (e.Key)
        {
            case Key.Z when m == KeyModifiers.Control: _vm.UndoCommand.Execute(null); break;
            case Key.Y when m == KeyModifiers.Control: _vm.RedoCommand.Execute(null); break;
            case Key.Z when m == (KeyModifiers.Control | KeyModifiers.Shift): _vm.RedoCommand.Execute(null); break;
            case Key.D when m == KeyModifiers.Control: _vm.DuplicateCommand.Execute(null); break;
            case Key.A when m == KeyModifiers.Control: _vm.SelectAllCommand.Execute(null); break;
            case Key.Delete when m == KeyModifiers.None: _vm.DeleteCommand.Execute(null); break;
            case Key.F5 when m == KeyModifiers.None: _vm.Preview.PreviewCommand.Execute(null); break;
            default: return false;
        }
        e.Handled = true;
        return true;
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (HandleGraphKey(e)) return;
        if (await HandlePlayerKeyAsync(e)) return;
        if (!e.Handled && _vm.Preview.HasMedia && !TypingInText(e))
        {
            switch (e.Key)
            {
                case Key.Space: e.Handled = true; await _vm.Preview.TogglePlayAsync(); return;
                case Key.OemComma: e.Handled = true; await _vm.Preview.StepAsync(-1); return;
                case Key.OemPeriod: e.Handled = true; await _vm.Preview.StepAsync(1); return;
            }
        }
        if (e.Key == Key.N && e.KeyModifiers == KeyModifiers.None && !e.Handled && !TypingInText(e))
        { e.Handled = true; _vm.ToggleSidebar(); return; }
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

    // ------------------------------------------------------------------ menus, side panel, command

    private void WireMenus()
    {
        var canvas = this.FindControl<NodeCanvas>("Canvas")!;
        canvas.AddMenuRequested += (screen, at) => _vm.AddMenu.Open(screen.X, screen.Y, at.X, at.Y);
        canvas.ShortcutsRequested += ShowShortcuts;
        _vm.ShowPreviewRequested += ShowPreviewTab;

        // Any press outside an open menu closes it, and a right-click closes every menu. Tunnelling, so nothing underneath reacts first.
        AddHandler(PointerPressedEvent, OnAnyPress, RoutingStrategies.Tunnel);
        // Escape and the Add menu's keys, before any control has a say.
        AddHandler(KeyDownEvent, OnMenuKey, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnMenuText, RoutingStrategies.Tunnel);
        this.FindControl<NodeCanvas>("Canvas")!.ShortcutsSuspended = () => _vm.AddMenu.IsOpen;     // while the Add menu is up, typing is for its search

        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.ModeName) && _vm.IsDeveloperMode)
                Dispatcher.UIThread.Post(() => { OpenDock(); if (this.FindControl<TabControl>("BottomTabs") is { } tabs) tabs.SelectedItem = this.FindControl<TabItem>("CommandTab"); });
        };
    }

    private static bool Inside(Control? panel, object? source)
    {
        for (var v = source as Visual; v is not null; v = v.GetVisualParent())
            if (ReferenceEquals(v, panel)) return true;
        return false;
    }

    private void OnAnyPress(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        var onSearch = Inside(this.FindControl<Border>("SearchPopup"), e.Source);
        var onPrompt = Inside(this.FindControl<Border>("PromptPopup"), e.Source);
        if (props.IsRightButtonPressed || !(onSearch || onPrompt))
        {
            // The Add menu closes itself on blank clicks (it covers the canvas); this handles the quick-add box and the rest.
            if (_vm.Search.IsOpen && !onSearch) _vm.Search.Close();
            if (props.IsRightButtonPressed && !_vm.AddMenu.IsOpen && _vm.Prompt.IsOpen && !onPrompt) _vm.Prompt.Cancel();
            if (props.IsRightButtonPressed && _vm.AddMenu.IsOpen) { _vm.AddMenu.Close(); e.Handled = true; }
        }
    }

    private void OnMenuKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (this.FindControl<NodeCanvas>("Canvas")!.ContextMenu is { IsOpen: true } cm) { cm.Close(); e.Handled = true; FocusCanvas(); return; }
            if (_vm.CloseMenus()) { e.Handled = true; FocusCanvas(); }
            return;
        }
        if (!_vm.AddMenu.IsOpen) return;
        switch (e.Key)
        {
            case Key.Down: _vm.AddMenu.MoveDown(); break;
            case Key.Up: _vm.AddMenu.MoveUp(); break;
            case Key.Right: _vm.AddMenu.MoveRight(); break;
            case Key.Left: _vm.AddMenu.MoveLeft(); break;
            case Key.Enter: _vm.AddMenu.AcceptActive(); break;
            case Key.Back: if (!_vm.AddMenu.IsSearching) return; _vm.AddMenu.Backspace(); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Anything typed while the Add menu is open goes into its search, like Blender.</summary>
    private void OnMenuText(object? sender, TextInputEventArgs e)
    {
        if (!_vm.AddMenu.IsOpen || string.IsNullOrEmpty(e.Text)) return;
        _vm.AddMenu.Type(e.Text);
        e.Handled = true;
    }

    private void OnAddClick(object? sender, RoutedEventArgs e)
    {
        var canvas = this.FindControl<NodeCanvas>("Canvas")!;
        var button = this.FindControl<Button>("AddButton")!;
        var below = button.TranslatePoint(new Point(0, button.Bounds.Height + 4), canvas) ?? new Point(8, 48);
        var centre = canvas.ViewCenter;
        _vm.AddMenu.Open(below.X, below.Y, centre.X, centre.Y);
        FocusCanvas();
    }

    private void OnSideTab(object? sender, RoutedEventArgs e) { _vm.ToggleSidebar(); FocusCanvas(); }

    private void OnShellChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm is null || sender is not ComboBox box) return;
        _vm.Execution.Shell = box.SelectedIndex switch { 1 => NodeEditor.Ffmpeg.ShellStyle.WindowsCmd, 2 => NodeEditor.Ffmpeg.ShellStyle.PowerShell, _ => NodeEditor.Ffmpeg.ShellStyle.Posix };
    }

    private async void OnCopyCommand(object? sender, RoutedEventArgs e)
    {
        var text = _vm.Execution.CommandText ?? "";
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        if (this.FindControl<TextBlock>("CopiedNote") is { } note)
        {
            note.Text = "Copied";
            await Task.Delay(1500);
            note.Text = "";
        }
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
    /// <summary>Number fields in the properties panel slide by dragging, the same as the ones on the nodes.</summary>
    private void OnInspectorFieldAttached(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (sender is TextBox { DataContext: NodeEditor.Presentation.SettingViewModel { Kind: NodeEditor.Core.Nodes.SettingKind.Integer or NodeEditor.Core.Nodes.SettingKind.Number } s } box && !box.Classes.Contains("slidable"))
        {
            box.Classes.Add("slidable");
            SettingEditors.AttachSlide(box, s);
        }
    }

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

    private ShortcutsWindow? _shortcuts;

    public void ShowShortcuts()
    {
        if (_shortcuts is not null) { _shortcuts.Activate(); return; }
        _shortcuts = new ShortcutsWindow();
        _shortcuts.Closed += (_, _) => _shortcuts = null;
        _shortcuts.Show(this);
    }

    private void OnShortcuts(object? sender, RoutedEventArgs e) => ShowShortcuts();

    private async void OnSettings(object? sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_vm.SettingsPanel);
        await dialog.ShowDialog(this);
    }

    private void OnBrowsePath(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is SettingViewModel setting) _ = BrowseAsync(setting);
    }

    /// <summary>Chooses a folder (destination settings) or a media file (everything else), from the inspector or from inside a node.</summary>
    public async Task BrowseAsync(SettingViewModel setting)
    {
        string? path;
        if (setting.IsFolder)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Destination folder", AllowMultiple = false });
            path = folders.FirstOrDefault()?.TryGetLocalPath();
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
