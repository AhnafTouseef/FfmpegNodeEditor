using System.Collections.ObjectModel;
using System.Globalization;
using NodeEditor.Core.Library;
using NodeEditor.Ffmpeg;
using NodeEditor.Media.Probing;

namespace NodeEditor.Presentation.Playback;

public enum CompareMode { Split, SideBySide }

public sealed record NodeChoice(Guid Id, string Label) { public override string ToString() => Label; }

/// <summary>
/// Everything the preview panel does, without any UI toolkit: renders a preview of a node (or of two nodes for
/// before/after comparison) through the real compiler, hands it to the player, and exposes transport commands and state.
/// </summary>
public sealed class PreviewViewModel : ObservableObject, IDisposable
{
    private readonly CanvasViewModel _canvas;
    private readonly BackgroundMediaInfo _media;
    private readonly Func<string?> _ffmpegPath;
    private MediaPlayerCore? _player;
    private CancellationTokenSource? _renderCts;
    private PreviewQuality _quality = PreviewQuality.Half;
    private string _status = "Select a node and press Preview to see what it produces.";
    private bool _isRendering, _isPlaying, _loop, _muted, _compareEnabled;
    private double _position, _duration;
    private int _volume = 100;
    private string _rangeStart = "", _rangeLength = "";
    private NodeChoice? _compareA, _compareB;
    private CompareMode _compareMode = CompareMode.Split;
    private double _split = 0.5;
    private bool _hasMedia;
    private string? _title;

    public PreviewViewModel(CanvasViewModel canvas, BackgroundMediaInfo media, Func<string?> ffmpegPath)
    {
        _canvas = canvas; _media = media; _ffmpegPath = ffmpegPath;
        CacheDirectory = Path.Combine(Path.GetTempPath(), "FfmpegNodeEditor", "preview");
        PlayPauseCommand = new RelayCommand(() => _ = TogglePlayAsync());
        StepBackCommand = new RelayCommand(() => _ = StepAsync(-1));
        StepForwardCommand = new RelayCommand(() => _ = StepAsync(1));
        RewindCommand = new RelayCommand(() => _ = SeekAsync(0));
        PreviewSelectedCommand = new RelayCommand(() => _ = PreviewSelectedAsync());
        CompareCommand = new RelayCommand(() => _ = CompareAsync());
        CancelRenderCommand = new RelayCommand(() => _renderCts?.Cancel());
        ClearCacheCommand = new RelayCommand(ClearCache);
        _canvas.Invalidated += RefreshChoices;
        RefreshChoices();
    }

    public string CacheDirectory { get; set; }
    public Action<Action> UiInvoke { get; set; } = a => a();
    public ObservableCollection<NodeChoice> Choices { get; } = new();
    public IReadOnlyList<PreviewQuality> Qualities { get; } = Enum.GetValues<PreviewQuality>();

    public RelayCommand PlayPauseCommand { get; }
    public RelayCommand StepBackCommand { get; }
    public RelayCommand StepForwardCommand { get; }
    public RelayCommand RewindCommand { get; }
    public RelayCommand PreviewSelectedCommand { get; }
    public RelayCommand CompareCommand { get; }
    public RelayCommand CancelRenderCommand { get; }
    public RelayCommand ClearCacheCommand { get; }

    /// <summary>Each new picture: slot 0 is the main (or "before") view, slot 1 the "after" view when comparing. Called from a worker thread.</summary>
    public event Action<int, FrameData>? FrameReady;
    /// <summary>A new preview file was opened (size and slot count may have changed).</summary>
    public event Action? MediaChanged;

    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsRendering { get => _isRendering; private set => Set(ref _isRendering, value); }
    public bool IsPlaying { get => _isPlaying; private set { if (Set(ref _isPlaying, value)) Raise(nameof(PlayLabel)); } }
    public string PlayLabel => IsPlaying ? "Pause" : "Play";
    public IReadOnlyList<CompareMode> CompareModes { get; } = Enum.GetValues<CompareMode>();
    public bool HasMedia { get => _hasMedia; private set => Set(ref _hasMedia, value); }
    public string? Title { get => _title; private set => Set(ref _title, value); }
    public double Position { get => _position; private set { if (Set(ref _position, value)) { Raise(nameof(PositionText)); Raise(nameof(PositionFraction)); } } }
    public double Duration { get => _duration; private set { if (Set(ref _duration, value)) { Raise(nameof(PositionText)); Raise(nameof(PositionFraction)); } } }
    public double PositionFraction => Duration > 0 ? Position / Duration : 0;
    public string PositionText => $"{Format(Position)} / {Format(Duration)}";
    public int SlotCount => Player?.Sources.Count ?? 0;
    public MediaPlayerCore? Player => _player;

    public PreviewQuality Quality { get => _quality; set => Set(ref _quality, value); }
    public bool Loop { get => _loop; set { if (Set(ref _loop, value) && _player is not null) _player.Loop = value; } }
    public bool Muted { get => _muted; set { if (Set(ref _muted, value) && _player is not null) _player.Muted = value; } }
    public int Volume { get => _volume; set { if (Set(ref _volume, Math.Clamp(value, 0, 100)) && _player is not null) _player.Volume = _volume; } }
    public string RangeStart { get => _rangeStart; set => Set(ref _rangeStart, value); }
    public string RangeLength { get => _rangeLength; set => Set(ref _rangeLength, value); }

    public bool CompareEnabled { get => _compareEnabled; set => Set(ref _compareEnabled, value); }
    public NodeChoice? CompareA { get => _compareA; set => Set(ref _compareA, value); }
    public NodeChoice? CompareB { get => _compareB; set => Set(ref _compareB, value); }
    public CompareMode CompareMode { get => _compareMode; set => Set(ref _compareMode, value); }
    public double SplitFraction { get => _split; set => Set(ref _split, Math.Clamp(value, 0, 1)); }
    public string? AudioNote => _player?.AudioNote;

    public static string Format(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.ff", CultureInfo.InvariantCulture) : t.ToString(@"m\:ss\.ff", CultureInfo.InvariantCulture);
    }

    private void RefreshChoices()
    {
        void Do()
        {
            var wanted = _canvas.Nodes.Where(n => n.Definition is not null)
                .Select(n => new NodeChoice(n.Id, n.Title == n.TypeName ? n.TypeName : $"{n.Title} ({n.TypeName})")).ToList();
            if (wanted.Select(w => w.Id).SequenceEqual(Choices.Select(c => c.Id)) && wanted.Select(w => w.Label).SequenceEqual(Choices.Select(c => c.Label))) return;
            Choices.Clear(); foreach (var w in wanted) Choices.Add(w);
            CompareA = Choices.FirstOrDefault(c => c.Id == CompareA?.Id);
            CompareB = Choices.FirstOrDefault(c => c.Id == CompareB?.Id);
        }
        UiInvoke(Do);
    }

    // ------------------------------------------------------------------ preview

    /// <summary>What "Preview" shows when nothing special is chosen: the selected node, or the first output node.</summary>
    public Guid? DefaultTarget()
    {
        if (_canvas.SelectedNodes.FirstOrDefault() is { } selected) return selected.Id;
        var sink = _canvas.Nodes.FirstOrDefault(n => n.Definition?.IsSink == true && n.Definition.TypeId is not ("analyze.volume" or "analyze.loudness" or "analyze.silence" or "analyze.crop" or "analyze.scenes" or "analyze.black"));
        return sink?.Id ?? _canvas.Nodes.FirstOrDefault()?.Id;
    }

    public Task PreviewSelectedAsync() =>
        DefaultTarget() is { } id ? PreviewAsync(id) : Task.Run(() => Status = "Add a node first.");

    private (double? Start, double? Length, string? Problem) Range()
    {
        double? Parse(string text, string what, out string? problem)
        {
            problem = null;
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (NodeEditor.Media.TimeSpec.TryParseSeconds(text, out var v) && v >= 0) return v;
            problem = $"'{text}' is not a valid {what}. Write seconds (12.5) or minutes:seconds (1:02.5).";
            return null;
        }
        var s = Parse(_rangeStart, "start time", out var p1);
        var l = Parse(_rangeLength, "length", out var p2);
        return (s, l, p1 ?? p2);
    }

    private PreviewRequest Request(Guid node, (double? Start, double? Length, string? Problem) range) => new()
    {
        NodeId = node, Quality = _quality, Start = range.Start, Duration = range.Length,
        CacheDirectory = CacheDirectory, Media = _media, Capabilities = _canvas.Environment.Capabilities,
    };

    private string Describe(Guid id) => _canvas.Nodes.FirstOrDefault(n => n.Id == id)?.Title ?? "node";

    /// <summary>Renders (or finds in the cache) a preview of one node and plays it from the start.</summary>
    public async Task<bool> PreviewAsync(Guid node)
    {
        var path = await PrepareAsync(node);
        if (path is null) return false;
        Title = Describe(node);
        return await OpenAsync(new[] { path.Value.Path }, path.Value.Plan);
    }

    /// <summary>Renders two nodes and plays them in step, so the effect of the work between them can be seen.</summary>
    public async Task<bool> CompareAsync()
    {
        if (CompareA is null || CompareB is null) { Status = "Choose a node for A (before) and a node for B (after) first."; return false; }
        if (CompareA.Id == CompareB.Id) { Status = "A and B are the same node; choose two different ones."; return false; }
        var a = await PrepareAsync(CompareA.Id);
        if (a is null) return false;
        var b = await PrepareAsync(CompareB.Id);
        if (b is null) return false;
        Title = $"{Describe(CompareA.Id)}  vs  {Describe(CompareB.Id)}";
        CompareEnabled = true;
        return await OpenAsync(new[] { a.Value.Path, b.Value.Path }, b.Value.Plan);
    }

    private async Task<(string Path, PreviewPlan Plan)?> PrepareAsync(Guid node)
    {
        if (_canvas.Workflow.Target.Mode != NodeEditor.Core.Graph.WorkflowMode.Local)
        {
            Status = "Previews need the real files, so they only work in Studio mode. Switch from Developer mode to Studio mode to preview.";
            return null;
        }
        var ffmpeg = _ffmpegPath() ?? FfmpegTools.FindFfmpeg();
        if (ffmpeg is null) { Status = "ffmpeg was not found. Install FFmpeg or set FFMPEG_PATH."; return null; }
        var range = Range();
        if (range.Problem is not null) { Status = range.Problem; return null; }

        // make sure input files are inspected first, as a real run would
        var paths = _canvas.Workflow.Nodes.Select(n => _canvas.Catalog.Settings(_canvas.Workflow, n))
            .Select(s => s.OptionalString("path")).OfType<string>().Where(File.Exists);
        await _media.EnsureAllAsync(paths);

        var plan = PreviewCompiler.Plan(_canvas.Workflow, _canvas.Catalog, CompilerRegistry.CreateStandard(), Request(node, range));
        if (!plan.CanPlay) { Status = plan.Problem ?? "This cannot be previewed."; return null; }
        if (plan.IsCached) return (plan.FinalPath!, plan);

        IsRendering = true;
        _renderCts = new CancellationTokenSource();
        Status = $"Rendering {plan.EffectiveQuality.ToString().ToLowerInvariant()} preview of {Describe(node)}...";
        try
        {
            var progress = new Progress<JobProgress>(p => UiInvoke(() =>
                Status = $"Rendering preview of {Describe(node)}: {p.OutputTime:mm\\:ss}{(plan.Duration is { } d ? $" of {Format(d)}" : "")}"));
            var result = await PreviewRenderer.RenderAsync(plan, ffmpeg, progress, _renderCts.Token);
            if (!result.Success)
            {
                Status = result.Error == "Cancelled." ? "Preview cancelled." : "The preview could not be rendered: " + FirstLine(result.Error);
                return null;
            }
            return (result.Path!, plan);
        }
        finally { IsRendering = false; _renderCts?.Dispose(); _renderCts = null; }
    }

    private static string FirstLine(string? text) => (text ?? "").Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "unknown error";

    private async Task<bool> OpenAsync(IReadOnlyList<string> files, PreviewPlan plan)
    {
        var ffmpeg = _ffmpegPath() ?? FfmpegTools.FindFfmpeg()!;
        var ffprobe = FfmpegTools.FindSibling(ffmpeg, "ffprobe", "FFPROBE_PATH");
        if (ffprobe is null) { Status = "ffprobe was not found; it is needed to play previews."; return false; }

        _player?.Dispose();
        var player = new MediaPlayerCore(ffmpeg, ffprobe) { Loop = _loop, Muted = _muted, Volume = _volume };
        player.FrameReady += (slot, f) => FrameReady?.Invoke(slot, f);
        player.PositionChanged += p => UiInvoke(() => Position = p);
        player.PlayingChanged += () => UiInvoke(() => { IsPlaying = player.IsPlaying; Raise(nameof(AudioNote)); });
        player.Ended += () => UiInvoke(() => { Status = "Reached the end."; });
        _player = player;
        await player.OpenAsync(files);
        Duration = player.Duration;
        Position = 0;
        HasMedia = true;
        MediaChanged?.Invoke();
        Raise(nameof(SlotCount));
        Status = files.Count == 2 ? "Comparing A (left / before) with B (right / after)."
            : $"{plan.EffectiveQuality} preview ready" + (plan.IsCached ? " (from cache)." : ".");
        if (player.AudioNote is { } note) Status += " " + note;
        await player.PlayAsync();
        return true;
    }

    // ------------------------------------------------------------------ transport

    public async Task TogglePlayAsync() { if (_player is not null) await _player.TogglePlayAsync(); }
    public async Task StepAsync(int frames) { if (_player is null) return; await _player.StepAsync(frames); UiInvoke(() => Position = _player.Position); }
    public async Task SeekAsync(double seconds) { if (_player is null) return; await _player.SeekAsync(seconds); UiInvoke(() => Position = _player.Position); }
    public Task SeekFractionAsync(double fraction) => SeekAsync(fraction * Duration);
    public void Pause() => _player?.Pause();

    public void ClearCache()
    {
        try
        {
            if (!Directory.Exists(CacheDirectory)) return;
            var count = 0;
            foreach (var f in Directory.GetFiles(CacheDirectory)) { try { File.Delete(f); count++; } catch { /* in use */ } }
            Status = $"Removed {count} cached preview file(s).";
        }
        catch (Exception ex) { Status = "The preview cache could not be cleared: " + ex.Message; }
    }

    /// <summary>Removes previews nobody has opened for a week, so the cache does not grow forever.</summary>
    public void TrimCache(TimeSpan maxAge)
    {
        try
        {
            if (!Directory.Exists(CacheDirectory)) return;
            foreach (var f in Directory.GetFiles(CacheDirectory))
                if (DateTime.UtcNow - File.GetLastAccessTimeUtc(f) > maxAge) { try { File.Delete(f); } catch { } }
        }
        catch { /* the cache is only an optimisation */ }
    }

    public void Dispose()
    {
        _canvas.Invalidated -= RefreshChoices;
        _renderCts?.Cancel();
        _player?.Dispose();
    }
}
