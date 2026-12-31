using NodeEditor.Core.Documentation;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Media.Capabilities;
using NodeEditor.Media.Probing;

namespace NodeEditor.Presentation;

/// <summary>The whole window: one document with its canvas, inspector, palette and run panel.</summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly NodeCatalog _catalog;
    private readonly DocumentationCatalog _docs;
    private readonly BackgroundMediaInfo _media;
    private long _savedRevision;
    private string? _filePath;
    private CanvasViewModel _canvas = null!;
    private InspectorViewModel _inspector = null!;
    private ExecutionViewModel _execution = null!;
    private FfmpegCapabilities? _capabilities;
    private Playback.PreviewViewModel _preview = null!;

    public MainViewModel(NodeCatalog catalog, DocumentationCatalog docs, BackgroundMediaInfo media, TemplateLibrary? templates = null, AppSettings? settings = null)
    {
        _catalog = catalog; _docs = docs; _media = media;
        Settings = settings ?? AppSettings.Load();
        SettingsPanel = new SettingsViewModel(this);
        Help = new HelpService(docs);
        Templates = templates ?? new TemplateLibrary();
        Palette = new PaletteViewModel(catalog, Help, Templates);
        Prompt = new PromptViewModel();
        UndoCommand = new RelayCommand(() => Canvas.Undo(), () => Canvas.CanUndo);
        RedoCommand = new RelayCommand(() => Canvas.Redo(), () => Canvas.CanRedo);
        DeleteCommand = new RelayCommand(() => Canvas.DeleteSelection());
        DuplicateCommand = new RelayCommand(() => Canvas.DuplicateSelection());
        SelectAllCommand = new RelayCommand(() => Canvas.SelectAll());
        Attach(new Workflow());
    }

    /// <summary>Builds the real thing: embedded docs, standard catalog, ffprobe if installed.</summary>
    public static MainViewModel CreateDefault()
    {
        var settings = AppSettings.Load();
        settings.ApplyToolPaths();
        var ffprobe = FfmpegTools.FindFfprobe();
        var media = new BackgroundMediaInfo(ffprobe is null ? null : new FfprobeRunner(ffprobe));
        return new MainViewModel(NodeCatalog.CreateStandard(), DocumentationCatalog.LoadEmbedded(), media, null, settings);
    }

    /// <summary>What is kept between sessions.</summary>
    public AppSettings Settings { get; }
    /// <summary>The settings dialog's state.</summary>
    public SettingsViewModel SettingsPanel { get; }

    public HelpService Help { get; }
    public PaletteViewModel Palette { get; }
    public TemplateLibrary Templates { get; }
    public PromptViewModel Prompt { get; }
    private AddMenuViewModel _addMenu = null!;
    /// <summary>The cascading Add menu (Shift+A) for the current document.</summary>
    public AddMenuViewModel AddMenu { get => _addMenu; private set => Set(ref _addMenu, value); }
    private NodeSearchViewModel _search = null!;
    /// <summary>The quick "add a node" popup for the current document.</summary>
    public NodeSearchViewModel Search { get => _search; private set => Set(ref _search, value); }
    private AskViewModel _ask = null!;
    /// <summary>The "Ask" help panel for the current document.</summary>
    public AskViewModel Ask { get => _ask; private set => Set(ref _ask, value); }
    /// <summary>Raised when the canvas asks for the label box of a node to be focused (the Rename… menu entry).</summary>
    public event Action<NodeViewModel>? RenameNodeRequested;

    /// <summary>Asks the window to bring the Preview tab forward (a Viewer was just shown).</summary>
    public event Action? ShowPreviewRequested;

    private HashSet<Guid> _viewerFeeds = new();
    private CancellationTokenSource? _viewerRefresh;

    /// <summary>
    /// A Viewer set to "Update when the graph changes" starts again a moment after the last edit (keeping its place and whether it was
    /// playing), so you can tweak a value and watch the result. Debounced; only outside Developer mode.
    /// </summary>
    private void ScheduleViewerRefresh(CanvasViewModel canvas)
    {
        _viewerRefresh?.Cancel();
        if (Preview.ViewerId is not { } id || canvas.Mode != Core.Graph.WorkflowMode.Local) return;
        var viewer = canvas.Workflow.FindNode(id);
        if (viewer is null || !canvas.Catalog.Settings(canvas.Workflow, viewer).Bool("autoRefresh")) return;
        var cts = _viewerRefresh = new CancellationTokenSource();
        _ = Task.Delay(250, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            UiInvoke(() => { if (!cts.IsCancellationRequested && Preview.ViewerId == id) _ = Preview.RefreshAsync(); });
        });
    }
    /// <summary>The connections that end in a Viewer (their ids).</summary>
    private static HashSet<Guid> ViewerFeeds(CanvasViewModel canvas) =>
        canvas.Workflow.Connections
            .Where(c => canvas.Workflow.FindNode(c.ToNode) is { } n && canvas.Catalog.Find(n.TypeId)?.IsViewer == true)
            .Select(c => c.Id).ToHashSet();

    /// <summary>Plugging something into a Viewer shows it at once, however the wire was made (no special click needed).</summary>
    private void StartViewerOnNewConnection(CanvasViewModel canvas)
    {
        var now = ViewerFeeds(canvas);
        var added = now.Except(_viewerFeeds).ToList();
        _viewerFeeds = now;
        if (added.Count == 0 || canvas.Mode != Core.Graph.WorkflowMode.Local) return;
        var viewerId = canvas.Workflow.Connections.Where(c => added.Contains(c.Id)).Select(c => c.ToNode).Last();
        if (Preview.ViewerId == viewerId) return;                               // already showing it: the refresh below updates it
        UiInvoke(() => { ShowPreviewRequested?.Invoke(); _ = Preview.ViewAsync(viewerId); });
    }

    public BackgroundMediaInfo Media => _media;

    public CanvasViewModel Canvas { get => _canvas; private set => Set(ref _canvas, value); }
    public InspectorViewModel Inspector { get => _inspector; private set => Set(ref _inspector, value); }
    public ExecutionViewModel Execution { get => _execution; private set => Set(ref _execution, value); }
    public Playback.PreviewViewModel Preview { get => _preview; private set => Set(ref _preview, value); }
    public Action<Action> UiInvoke { get; set; } = a => a();

    /// <summary>Keeps the result inside every inspection node up to date (Studio mode).</summary>
    public LiveAnalysis LiveAnalysis { get; private set; } = null!;
    public LiveWaveforms LiveWaveforms { get; private set; } = null!;
    public LiveFrames LiveFrames { get; private set; } = null!;

    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand SelectAllCommand { get; }

    private string _message = "";
    /// <summary>A line for the status bar from the shell (file errors and the like).</summary>
    public string Message { get => _message; set => Set(ref _message, value); }

    // ------------------------------------------------------------------ editor mode and side panel

    public const string StudioMode = "Studio mode", DeveloperMode = "Developer mode";
    public IReadOnlyList<string> ModeNames { get; } = new[] { StudioMode, DeveloperMode };

    /// <summary>
    /// Studio mode works with files on this computer: they are inspected, previews play and Run is available. Developer mode
    /// writes commands for another machine and checks nothing locally (what used to be the Export mode checkbox).
    /// </summary>
    public string ModeName
    {
        get => Canvas.Mode == WorkflowMode.Export ? DeveloperMode : StudioMode;
        set { if (value is StudioMode or DeveloperMode) Canvas.Mode = value == DeveloperMode ? WorkflowMode.Export : WorkflowMode.Local; Raise(); Raise(nameof(IsDeveloperMode)); }
    }
    public bool IsDeveloperMode => Canvas.Mode == WorkflowMode.Export;
    public string StudioHelp => "Studio mode: works with the files on this computer. They are inspected, previews play, and Run renders here.";
    public string DeveloperHelp => "Developer mode: write the FFmpeg command for another machine. Nothing is checked against this computer, and Run is off.";

    /// <summary>The properties panel on the right (like Blender's N panel). Remembered between sessions.</summary>
    public bool IsSidebarOpen
    {
        get => Settings.ShowSidebar;
        set { if (Settings.ShowSidebar != value) { Settings.ShowSidebar = value; Settings.Save(); Raise(); Raise(nameof(SidebarGlyph)); } }
    }

    /// <summary>The arrow on the panel's edge tab: points where the panel will go.</summary>
    public string SidebarGlyph => IsSidebarOpen ? "▸" : "◂";

    public void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;

    public double SidebarWidth
    {
        get => Math.Clamp(Settings.SidebarWidth, 240, 900);
        set { value = Math.Clamp(value, 240, 900); if (Math.Abs(Settings.SidebarWidth - value) > 0.5) { Settings.SidebarWidth = value; Settings.Save(); Raise(); } }
    }

    /// <summary>The bottom panel: closed by default, opened by clicking one of its tabs or by anything that has something to show there.</summary>
    public bool IsDockOpen
    {
        get => Settings.DockOpen;
        set { if (Settings.DockOpen != value) { Settings.DockOpen = value; Settings.Save(); Raise(); } }
    }
    public double DockHeight
    {
        get => Math.Clamp(Settings.DockHeight, 120, 900);
        set { value = Math.Clamp(value, 120, 900); if (Math.Abs(Settings.DockHeight - value) > 0.5) { Settings.DockHeight = value; Settings.Save(); Raise(); } }
    }

    /// <summary>
    /// Closes whatever menu or popup is open (the Add menu, the quick-add search, a rename prompt). Returns true if something was open,
    /// so Escape and clicks on empty space can tell whether they have done their job.
    /// </summary>
    public bool CloseMenus()
    {
        var any = AddMenu.IsOpen || Search.IsOpen || Prompt.IsOpen;
        AddMenu.Close();
        if (Search.IsOpen) Search.Close();
        if (Prompt.IsOpen) Prompt.Cancel();
        return any;
    }

    public string ModeHelp => Help.Quick("concept/workflow-modes", "Studio or Developer mode");

    public string? FilePath { get => _filePath; private set { if (Set(ref _filePath, value)) Raise(nameof(WindowTitle)); } }
    public bool IsDirty => Canvas.Workflow.Revision != _savedRevision;
    public string DocumentName => FilePath is null ? Canvas.Workflow.Name : Path.GetFileNameWithoutExtension(FilePath);
    public string WindowTitle => $"{(IsDirty ? "• " : "")}{DocumentName} — FFmpeg Node Editor";

    /// <summary>Detect the installed FFmpeg once, off the UI thread, then let every panel use the result.</summary>
    public async Task DetectFfmpegAsync()
    {
        // Everything learned from an earlier ffmpeg is dropped first, so a failed switch can never leave the old answers in place.
        var ffmpeg = FfmpegTools.FindFfmpeg();
        var ffprobe = FfmpegTools.FindFfprobe();
        _media.SetRunner(ffprobe is null ? null : new FfprobeRunner(ffprobe));
        if (ffmpeg is null)
        {
            _capabilities = null; Canvas.Capabilities = null; Execution.FfmpegPath = null; DetectionError = null;
            return;
        }
        try
        {
            var found = await FfmpegCapabilities.DetectAsync(ffmpeg);
            DetectionError = found.Filters.Count == 0 ? $"{found.Describe()} did not list any filters, so it may not be a normal ffmpeg." : null;
            _capabilities = found;
        }
        catch (Exception ex)
        {
            _capabilities = null;
            DetectionError = $"Could not run {ffmpeg}: {ex.Message}";
        }
        Canvas.Capabilities = _capabilities;
        Execution.FfmpegPath = ffmpeg;
    }

    /// <summary>Why the chosen ffmpeg could not be inspected (null when it could).</summary>
    public string? DetectionError { get; private set; }

    // ------------------------------------------------------------------ documents

    public void New() { Attach(new Workflow()); FilePath = null; }

    public void Open(string path)
    {
        var wf = WorkflowSerializer.FromJson(File.ReadAllText(path));
        OutputPaths.MigrateLegacy(wf, _catalog);          // old projects: one file path becomes folder + name
        Attach(wf);
        FilePath = path;
    }

    public void Save(string? path = null)
    {
        path ??= FilePath ?? throw new InvalidOperationException("This workflow has not been saved yet; give a file path.");
        if (FilePath is null || path != FilePath) Canvas.Workflow.Name = Path.GetFileNameWithoutExtension(path);
        var json = WorkflowSerializer.ToJson(Canvas.Workflow);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);            // never leave a half-written project behind
        File.Move(temp, path, overwrite: true);
        FilePath = path;
        _savedRevision = Canvas.Workflow.Revision;
        Raise(nameof(IsDirty)); Raise(nameof(WindowTitle)); Raise(nameof(DocumentName));
    }

    private void Attach(Workflow workflow)
    {
        var editor = new WorkflowEditor(workflow, _catalog);
        var canvas = new CanvasViewModel(editor, _catalog, Help, _media) { Capabilities = _capabilities, Templates = Templates };
        if (_canvas is not null) canvas.UiInvoke = _canvas.UiInvoke;
        Canvas = canvas;
        Raise(nameof(ModeName)); Raise(nameof(IsDeveloperMode));
        canvas.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(CanvasViewModel.Mode) or nameof(CanvasViewModel.IsExportMode)) { Raise(nameof(ModeName)); Raise(nameof(IsDeveloperMode)); } };
        Inspector = new InspectorViewModel(canvas);
        var oldPreview = _preview;
        Execution = new ExecutionViewModel(canvas, _media) { FfmpegPath = _execution?.FfmpegPath, Scheduler = Settings.ToSchedulerOptions() };
        canvas.ShowGridLines = Settings.ShowGridLines; canvas.ShowMinimap = Settings.ShowMinimap; canvas.SnapToGrid = Settings.SnapToGrid; canvas.AlignGuides = Settings.AlignGuides;
        canvas.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(CanvasViewModel.ShowMinimap): Settings.ShowMinimap = canvas.ShowMinimap; break;
                case nameof(CanvasViewModel.ShowGridLines): Settings.ShowGridLines = canvas.ShowGridLines; break;
                case nameof(CanvasViewModel.SnapToGrid): Settings.SnapToGrid = canvas.SnapToGrid; break;
                case nameof(CanvasViewModel.AlignGuides): Settings.AlignGuides = canvas.AlignGuides; break;
                default: return;
            }
            Settings.Save();
        };
        Execution.FullPathInCommands = Settings.FullPathInCommands;
        Preview = new Playback.PreviewViewModel(canvas, _media, () => Execution.FfmpegPath) { UiInvoke = a => UiInvoke(a), TimecodeStyle = Settings.TimecodeStyle, AudioSyncMs = Settings.AudioSyncMs, PickViewer = () => canvas.ActiveViewer?.Id };
        oldPreview?.Dispose();
        var oldAnalysis = LiveAnalysis;
        LiveAnalysis = new LiveAnalysis(canvas, _media, () => Execution.FfmpegPath) { UiInvoke = a => UiInvoke(a) };
        oldAnalysis?.Dispose();
        var oldWaves = LiveWaveforms;
        LiveWaveforms = new LiveWaveforms(canvas, _media, () => Execution.FfmpegPath) { UiInvoke = a => UiInvoke(a) };
        oldWaves?.Dispose();
        var oldFrames = LiveFrames;
        LiveFrames = new LiveFrames(canvas, _media, () => Execution.FfmpegPath) { UiInvoke = a => UiInvoke(a) };
        oldFrames?.Dispose();
        Search = new NodeSearchViewModel(canvas, Help, Templates);
        AddMenu = new AddMenuViewModel(canvas, Palette);
        Ask = new AskViewModel(canvas, () => Execution.FfmpegPath);
        canvas.ViewerShown += id => { ShowPreviewRequested?.Invoke(); _ = Preview.ViewAsync(id); };
        _viewerFeeds = ViewerFeeds(canvas);
        canvas.RenameNodeRequested += n => RenameNodeRequested?.Invoke(n);
        canvas.RenameFrameRequested += f => Prompt.Open("Group name", f.Title, text => canvas.SetFrameTitle(f, text));
        canvas.SaveTemplateRequested += ids =>
            Prompt.Open("Name for this reusable group", "My group", name => { if (canvas.SaveSelectionAsTemplate(name)) Message = $"Saved the group '{name}'. Find it under My groups."; });
        _savedRevision = workflow.Revision;
        LiveAnalysis.Schedule();                          // inspection nodes in a project that was just opened measure themselves
        LiveWaveforms.Schedule();
        LiveFrames.Schedule();

        canvas.MediaUpdated += () => LiveAnalysis.RefreshValueInspectors();          // a length that just became known fills in Trim's times
        canvas.Editor.Changed += () =>
        {
            StartViewerOnNewConnection(canvas);
            ScheduleViewerRefresh(canvas);
            LiveAnalysis.Schedule();
            LiveWaveforms.Schedule();
            LiveFrames.Schedule();
            UndoCommand.RaiseCanExecuteChanged(); RedoCommand.RaiseCanExecuteChanged();
            Raise(nameof(IsDirty)); Raise(nameof(WindowTitle));
        };
        UndoCommand.RaiseCanExecuteChanged(); RedoCommand.RaiseCanExecuteChanged();
        Raise(nameof(IsDirty)); Raise(nameof(WindowTitle)); Raise(nameof(DocumentName));
    }
}
