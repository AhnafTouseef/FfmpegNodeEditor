using System.Collections.ObjectModel;
using System.Globalization;
using NodeEditor.Core.Library;
using NodeEditor.Ffmpeg;
using NodeEditor.Media.Probing;
using NodeEditor.Media;

namespace NodeEditor.Presentation.Playback;

public enum CompareMode { Split, SideBySide }

public sealed record NodeChoice(Guid Id, string Label) { public override string ToString() => Label; }

/// <summary>
/// Everything the preview panel does, without any UI toolkit. The player only ever shows what a Viewer node is looking at: it plays that
/// Viewer live (FFmpeg runs the graph and the picture and sound arrive as they are made, nothing is rendered first), keeps playing the
/// same Viewer when the graph changes, and stops completely the moment the Viewer is deleted or has nothing connected.
/// </summary>
public sealed class PreviewViewModel : ObservableObject, IDisposable
{
    private readonly CanvasViewModel _canvas;
    private readonly BackgroundMediaInfo _media;
    private readonly Func<string?> _ffmpegPath;
    private MediaPlayerCore? _player;
    private CancellationTokenSource? _refreshCts;
    private PreviewQuality _quality = PreviewQuality.Half;
    private string _status = NoViewerText;
    private bool _isPlaying, _loop, _muted, _compareEnabled, _isBuffering;
    private double _position, _duration;
    private int _volume = 100;
    private string _rangeStart = "", _rangeLength = "";
    private NodeChoice? _compareA, _compareB;
    private CompareMode _compareMode = CompareMode.Split;
    private double _split = 0.5;
    private bool _hasMedia;
    private string? _title;
    private Guid? _viewerA, _viewerB;
    private int _generation;
    private bool _disposed;
    private string? _playingKey;

    public const string NoViewerText = "Nothing to show yet. Add a Viewer node and plug a socket into it (or Ctrl+Shift+click any node): the picture and sound play here as they are made.";

    public PreviewViewModel(CanvasViewModel canvas, BackgroundMediaInfo media, Func<string?> ffmpegPath)
    {
        _canvas = canvas; _media = media; _ffmpegPath = ffmpegPath;
        PlayPauseCommand = new RelayCommand(() => _ = TogglePlayAsync());
        StepBackCommand = new RelayCommand(() => _ = StepAsync(-1));
        StepForwardCommand = new RelayCommand(() => _ = StepAsync(1));
        RewindCommand = new RelayCommand(() => _ = SeekAsync(0));
        CompareCommand = new RelayCommand(() => _ = CompareAsync());
        StopCommand = new RelayCommand(() => Clear("Stopped."));
        PreviewCommand = new RelayCommand(() => _ = PreviewNowAsync());
        _canvas.Invalidated += OnCanvasChanged;
        RefreshChoices();
    }

    public Action<Action> UiInvoke { get; set; } = a => a();
    public ObservableCollection<NodeChoice> Choices { get; } = new();
    public IReadOnlyList<PreviewQuality> Qualities { get; } = Enum.GetValues<PreviewQuality>();

    public RelayCommand PlayPauseCommand { get; }
    public RelayCommand StepBackCommand { get; }
    public RelayCommand StepForwardCommand { get; }
    public RelayCommand RewindCommand { get; }
    public RelayCommand CompareCommand { get; }
    public RelayCommand StopCommand { get; }

    /// <summary>Each new picture: slot 0 is the main (or "before") view, slot 1 the "after" view when comparing. Called from a worker thread.</summary>
    public event Action<int, FrameData>? FrameReady;
    /// <summary>The picture source changed (a Viewer was shown, or playback was cleared); size and slot count may have changed.</summary>
    public event Action? MediaChanged;

    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsBuffering { get => _isBuffering; private set => Set(ref _isBuffering, value); }
    public bool IsPlaying { get => _isPlaying; private set { if (Set(ref _isPlaying, value)) Raise(nameof(PlayLabel)); } }
    public string PlayLabel => IsPlaying ? "Pause" : "Play";
    public IReadOnlyList<CompareMode> CompareModes { get; } = Enum.GetValues<CompareMode>();
    public bool HasMedia { get => _hasMedia; private set => Set(ref _hasMedia, value); }
    public string? Title { get => _title; private set => Set(ref _title, value); }
    /// <summary>The Viewer being played (the "before" Viewer while comparing), or null when nothing is shown.</summary>
    public Guid? ViewerId => _viewerA;
    public double Position { get => _position; private set { if (Set(ref _position, value)) { Raise(nameof(PositionText)); Raise(nameof(PositionFraction)); } } }
    public double Duration { get => _duration; private set { if (Set(ref _duration, value)) { Raise(nameof(PositionText)); Raise(nameof(PositionFraction)); } } }
    public double PositionFraction => Duration > 0 ? Position / Duration : 0;
    public string PositionText => Duration > 0 ? $"{Show(Position)} / {Show(Duration)}" : Show(Position);
    public int SlotCount => HasMedia ? Player?.Sources.Count ?? 0 : 0;
    public MediaPlayerCore? Player => _player;

    public PreviewQuality Quality { get => _quality; set { if (Set(ref _quality, value)) ScheduleRefresh(); } }
    public bool Loop { get => _loop; set { if (Set(ref _loop, value) && _player is not null) _player.Loop = value; } }
    public bool Muted { get => _muted; set { if (Set(ref _muted, value) && _player is not null) _player.Muted = value; } }
    public int Volume { get => _volume; set { if (Set(ref _volume, Math.Clamp(value, 0, 100)) && _player is not null) _player.Volume = _volume; } }
    public string RangeStart { get => _rangeStart; set { if (Set(ref _rangeStart, value)) ScheduleRefresh(); } }
    public string RangeLength { get => _rangeLength; set { if (Set(ref _rangeLength, value)) ScheduleRefresh(); } }

    public bool CompareEnabled { get => _compareEnabled; set => Set(ref _compareEnabled, value); }
    public NodeChoice? CompareA { get => _compareA; set => Set(ref _compareA, value); }
    public NodeChoice? CompareB { get => _compareB; set => Set(ref _compareB, value); }
    public CompareMode CompareMode { get => _compareMode; set => Set(ref _compareMode, value); }
    public double SplitFraction { get => _split; set => Set(ref _split, Math.Clamp(value, 0, 1)); }
    /// <summary>Why sound is not heard, when that is the case (no ffplay, no sound device, ffplay failed); null when all is well.</summary>
    public string? AudioNote => _player?.AudioNote;
    public bool HasAudioNote => !string.IsNullOrEmpty(AudioNote);

    private int _audioSyncMs;
    /// <summary>Fine tuning of sound against picture (milliseconds, see Settings): added to the time the picture waits for the sound.</summary>
    public int AudioSyncMs { get => _audioSyncMs; set { _audioSyncMs = value; if (_player is not null) _player.AudioLatencySeconds = Math.Max(0, MediaPlayerCore.DefaultAudioLatency + value / 1000.0); } }
    private TimecodeStyle _timecodeStyle;
    /// <summary>The global timecode style (Settings): milliseconds, or frames at the end. It changes how the position is shown and how a timecode is copied.</summary>
    public TimecodeStyle TimecodeStyle { get => _timecodeStyle; set { if (Set(ref _timecodeStyle, value)) Raise(nameof(PositionText)); } }

    private double? Fps => Player?.FrameDuration is > 0 ? 1.0 / Player.FrameDuration : null;

    private string Show(double seconds) => TimecodeStyle == TimecodeStyle.Frames && Fps is { } fps ? TimeSpec.Format(seconds, TimecodeStyle.Frames, fps) : Format(seconds);

    public static string Format(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.ff", CultureInfo.InvariantCulture) : t.ToString(@"m\:ss\.ff", CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------ what the graph looks like now

    private IEnumerable<NodeViewModel> Viewers => _canvas.Nodes.Where(n => n.Definition?.IsViewer == true);

    private void RefreshChoices()
    {
        void Do()
        {
            var wanted = Viewers.Select(n => new NodeChoice(n.Id, n.Title == n.TypeName ? n.TypeName : $"{n.Title} ({n.TypeName})")).ToList();
            if (wanted.Select(w => w.Id).SequenceEqual(Choices.Select(c => c.Id)) && wanted.Select(w => w.Label).SequenceEqual(Choices.Select(c => c.Label))) return;
            Choices.Clear(); foreach (var w in wanted) Choices.Add(w);
            CompareA = Choices.FirstOrDefault(c => c.Id == CompareA?.Id);
            CompareB = Choices.FirstOrDefault(c => c.Id == CompareB?.Id);
        }
        UiInvoke(Do);
    }

    /// <summary>The graph changed: a Viewer that is gone, or has nothing plugged in, stops playing at once (and everything FFmpeg was doing for it).</summary>
    private void OnCanvasChanged()
    {
        RefreshChoices();
        if (_viewerA is null) return;
        bool Alive(Guid? id) => id is { } v && _canvas.Workflow.FindNode(v) is { } n && _canvas.Catalog.Find(n.TypeId)?.IsViewer == true;
        if (!Alive(_viewerA) || (_viewerB is not null && !Alive(_viewerB)))
        {
            UiInvoke(() => Clear("The Viewer was deleted, so playback stopped."));
            return;
        }
        if (!_canvas.Workflow.IncomingTo(_viewerA!.Value).Any())
            UiInvoke(() => Clear("Nothing is connected to the Viewer any more, so playback stopped."));
        else if (_viewerB is { } b && !_canvas.Workflow.IncomingTo(b).Any())
            UiInvoke(() => Clear("Nothing is connected to the second Viewer any more, so playback stopped."));
        else if (_canvas.Workflow.Target.Mode != NodeEditor.Core.Graph.WorkflowMode.Local)
            UiInvoke(() => Clear("Viewers only play in Studio mode, so playback stopped."));
    }

    /// <summary>Stops everything: kills FFmpeg and the sound player, empties the picture, and says why.</summary>
    public void Clear(string reason)
    {
        _generation++;
        _refreshCts?.Cancel();
        _viewerA = null; _viewerB = null;
        _player?.Stop();
        var had = HasMedia;
        HasMedia = false; IsPlaying = false; IsBuffering = false; CompareEnabled = false;
        Position = 0; Duration = 0; Title = null; _playingKey = null;
        Status = reason;
        Raise(nameof(ViewerId)); Raise(nameof(SlotCount)); { Raise(nameof(AudioNote)); Raise(nameof(HasAudioNote)); };
        if (had) MediaChanged?.Invoke();
    }

    // ------------------------------------------------------------------ viewing

    private MediaPlayerCore EnsurePlayer()
    {
        if (_player is not null) return _player;
        var ffmpeg = _ffmpegPath() ?? FfmpegTools.FindFfmpeg()!;
        var player = new MediaPlayerCore(ffmpeg) { Loop = _loop, Muted = _muted, Volume = _volume, AudioLatencySeconds = Math.Max(0, MediaPlayerCore.DefaultAudioLatency + _audioSyncMs / 1000.0) };
        player.FrameReady += (slot, f) => FrameReady?.Invoke(slot, f);
        player.PositionChanged += p => UiInvoke(() => Position = p);
        player.AudioNoteChanged += () => UiInvoke(() => { Raise(nameof(AudioNote)); Raise(nameof(HasAudioNote)); });
        player.PlayingChanged += () => UiInvoke(() => { IsPlaying = player.IsPlaying; { Raise(nameof(AudioNote)); Raise(nameof(HasAudioNote)); }; });
        player.BufferingChanged += () => UiInvoke(() => IsBuffering = player.IsBuffering);
        player.Ended += () => UiInvoke(() => { Status = "Reached the end."; });
        player.Failed += why => UiInvoke(() => { Status = "The preview stopped: " + why; });
        return _player = player;
    }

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

    private string Describe(Guid id) => _canvas.Nodes.FirstOrDefault(n => n.Id == id)?.Title ?? "Viewer";

    /// <summary>Plans one Viewer's live playback, or says why it cannot play.</summary>
    private async Task<PreviewPlan?> PlanAsync(Guid viewer, bool keepPlaying = false)
    {
        void Fail(string message) { if (keepPlaying) Status = "The view could not be updated: " + message; else this.Fail(message); }
        if (_canvas.Workflow.Target.Mode != NodeEditor.Core.Graph.WorkflowMode.Local)
        {
            Fail("Viewers need the real files, so they only play in Studio mode. Switch from Developer mode to Studio mode to view.");
            return null;
        }
        if (_canvas.Workflow.FindNode(viewer) is not { } node || _canvas.Catalog.Find(node.TypeId)?.IsViewer != true)
        {
            Fail("That is not a Viewer, so there is nothing to play. Plug the socket you want to see into a Viewer node.");
            return null;
        }
        var ffmpeg = _ffmpegPath() ?? FfmpegTools.FindFfmpeg();
        if (ffmpeg is null) { Fail("ffmpeg was not found. Install FFmpeg or set FFMPEG_PATH."); return null; }
        var range = Range();
        if (range.Problem is not null) { Fail(range.Problem); return null; }

        // make sure input files are inspected first, as a real run would
        var paths = _canvas.Workflow.Nodes.Select(n => _canvas.Catalog.Settings(_canvas.Workflow, n))
            .Select(s => s.OptionalString("path")).OfType<string>().Where(File.Exists);
        await _media.EnsureAllAsync(paths);

        var plan = PreviewCompiler.Plan(_canvas.Workflow, _canvas.Catalog, CompilerRegistry.CreateStandard(), new PreviewRequest
        {
            NodeId = viewer, Quality = _quality, Start = range.Start, Duration = range.Length,
            Media = _media, Capabilities = _canvas.Environment.Capabilities,
        });
        if (!plan.CanPlay) { Fail(plan.Problem ?? "This cannot be viewed."); return null; }
        return plan;
    }

    private void Fail(string message)
    {
        Clear(message);
    }

    /// <summary>The Preview button: plays the Viewer again from the start with the graph as it is now (also when nothing changed).</summary>
    public RelayCommand PreviewCommand { get; }

    /// <summary>Which Viewer the Preview button looks at when none is showing yet (the shell supplies the canvas's active Viewer).</summary>
    public Func<Guid?>? PickViewer { get; set; }

    /// <summary>
    /// The Preview button and F5. Starts the Viewer that is showing (or, with nothing showing, the active one on the canvas) from the beginning,
    /// re-evaluating the graph first, so a change is seen at once without waiting for the automatic update. With two Viewers compared, both restart.
    /// </summary>
    public async Task<bool> PreviewNowAsync()
    {
        if (_viewerA is not null && _viewerB is not null && CompareA is not null && CompareB is not null) return await CompareAsync();
        var id = _viewerA ?? PickViewer?.Invoke();
        if (id is null) { Status = NoViewerText; return false; }
        return await ViewAsync(id.Value);
    }

    /// <summary>Plays what a Viewer is looking at, starting now. Anything that was playing stops first.</summary>
    public async Task<bool> ViewAsync(Guid viewer)
    {
        var generation = ++_generation;
        _refreshCts?.Cancel();
        Status = "Starting…";
        var plan = await PlanAsync(viewer);
        if (plan is null || generation != _generation) return false;
        _viewerA = viewer; _viewerB = null; CompareEnabled = false;
        Title = Describe(viewer);
        return await OpenAsync(new[] { plan }, generation);
    }

    /// <summary>Plays two Viewers in step, so the effect of the work between them can be seen.</summary>
    public async Task<bool> CompareAsync()
    {
        if (CompareA is null || CompareB is null) { Status = Choices.Count < 2 ? "Comparing needs two Viewer nodes. Add a second Viewer first." : "Choose a Viewer for A (before) and a Viewer for B (after) first."; return false; }
        if (CompareA.Id == CompareB.Id) { Status = "A and B are the same Viewer; choose two different ones."; return false; }
        var generation = ++_generation;
        _refreshCts?.Cancel();
        Status = "Starting…";
        var a = await PlanAsync(CompareA.Id);
        if (a is null || generation != _generation) return false;
        var b = await PlanAsync(CompareB.Id);
        if (b is null || generation != _generation) return false;
        _viewerA = CompareA.Id; _viewerB = CompareB.Id;
        Title = $"{Describe(CompareA.Id)}  vs  {Describe(CompareB.Id)}";
        CompareEnabled = true;
        return await OpenAsync(new[] { a, b }, generation);
    }

    private static string KeyOf(IReadOnlyList<PreviewPlan> plans) =>
        string.Join("&", plans.Select(p => $"{p.Signature}|{p.EffectiveQuality}|{p.Live?.RangeStart}|{p.Live?.RangeLength}"));

    private async Task<bool> OpenAsync(IReadOnlyList<PreviewPlan> plans, int generation, bool play = true)
    {
        var ffmpeg = _ffmpegPath() ?? FfmpegTools.FindFfmpeg();
        if (ffmpeg is null) { Fail("ffmpeg was not found. Install FFmpeg or set FFMPEG_PATH."); return false; }
        var player = EnsurePlayer();
        HasMedia = false;
        var ok = await player.OpenAsync(plans);
        if (generation != _generation) return false;
        if (!ok) { Clear("The preview could not start: " + (player.Error ?? "FFmpeg did not produce a picture.")); return false; }
        Duration = player.Duration;
        Position = 0;
        _playingKey = KeyOf(plans);
        HasMedia = true;
        MediaChanged?.Invoke();
        Raise(nameof(SlotCount)); Raise(nameof(ViewerId));
        Status = plans.Count == 2 ? "Comparing A (left / before) with B (right / after)." : "Playing live: pictures and sound are made as you watch.";
        if (player.AudioNote is { } note) Status += " " + note;
        if (play) await player.PlayAsync();
        return true;
    }

    /// <summary>Evaluates the Viewer(s) again from the start after the graph or a setting changed, keeping whether it was playing.</summary>
    public async Task<bool> RefreshAsync()
    {
        if (_viewerA is not { } a || _player is null) return false;
        var generation = ++_generation;
        var plans = new List<PreviewPlan>();
        var first = await PlanAsync(a, keepPlaying: true);
        if (first is null || generation != _generation) return false;
        plans.Add(first);
        if (_viewerB is { } b)
        {
            var second = await PlanAsync(b, keepPlaying: true);
            if (second is null || generation != _generation) return false;
            plans.Add(second);
        }
        if (KeyOf(plans) == _playingKey) return true;                       // nothing that matters changed: keep playing undisturbed
        // Every change that matters starts the view again from the beginning (a node before the Viewer may have changed what the first
        // second even is, e.g. a Trim), and keeps whether it was playing or paused.
        var wasPlaying = _player.IsPlaying;
        Status = "Updating…";
        return await OpenAsync(plans, generation, wasPlaying);
    }

    private void ScheduleRefresh()
    {
        if (_viewerA is null) return;
        _refreshCts?.Cancel();
        var cts = _refreshCts = new CancellationTokenSource();
        _ = Task.Delay(300, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            UiInvoke(() => { if (!cts.IsCancellationRequested && !_disposed) _ = RefreshAsync(); });
        });
    }

    // ------------------------------------------------------------------ transport

    public async Task TogglePlayAsync() { if (_player is not null && HasMedia) await _player.TogglePlayAsync(); }
    public async Task StepAsync(int frames) { if (_player is null || !HasMedia) return; await _player.StepAsync(frames); UiInvoke(() => Position = _player.Position); }
    public async Task SeekAsync(double seconds) { if (_player is null || !HasMedia) return; await _player.SeekAsync(seconds); UiInvoke(() => Position = _player.Position); }
    public Task SeekFractionAsync(double fraction) => SeekAsync(fraction * Duration);

    /// <summary>Jumps forwards or backwards by <paramref name="seconds"/>, staying inside the picture's length.</summary>
    public Task SeekByAsync(double seconds) =>
        SeekAsync(Math.Clamp(Position + seconds, 0, Duration > 0 ? Duration : double.MaxValue));

    public Task SeekToEndAsync() => Duration > 0 ? SeekAsync(Math.Max(0, Duration - FrameSeconds)) : Task.CompletedTask;

    /// <summary>How long one frame lasts, from the frame rate of what is playing (25 fps when that is not known).</summary>
    public double FrameSeconds => Player?.FrameDuration ?? 1.0 / 25;

    /// <summary>Volume up or down by a step, clamped to 0–100; moving it up from silence also un-mutes.</summary>
    public void AdjustVolume(int delta) { Volume += delta; if (delta > 0 && Muted) Muted = false; }

    /// <summary>How a time is written when it is copied.</summary>
    public enum TimeCopy { Seconds, Timecode, TimecodeMilliseconds, TimecodeFrames, FrameNumber, Duration, Both }

    /// <summary>The current time (or the length) written for pasting into a field of a Trim node or anywhere else.</summary>
    public string TimeText(TimeCopy kind) => kind switch
    {
        TimeCopy.Seconds => Position.ToString("0.###", CultureInfo.InvariantCulture),
        TimeCopy.Timecode => TimecodeStyle == TimecodeStyle.Frames && Fps is { } f ? TimeSpec.Format(Position, TimecodeStyle.Frames, f) : Timecode(Position),
        TimeCopy.TimecodeMilliseconds => Timecode(Position),
        TimeCopy.TimecodeFrames => TimeSpec.Format(Position, TimecodeStyle.Frames, Fps ?? 25),
        TimeCopy.FrameNumber => Math.Round(Position / FrameSeconds).ToString("0", CultureInfo.InvariantCulture),
        TimeCopy.Duration => Duration.ToString("0.###", CultureInfo.InvariantCulture),
        _ => PositionText,
    };

    /// <summary>HH:MM:SS.mmm, which every time field of the editor accepts.</summary>
    public static string Timecode(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}";
    }
    public void Pause() => _player?.Pause();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _canvas.Invalidated -= OnCanvasChanged;
        _refreshCts?.Cancel();
        _generation++;
        _player?.Dispose();
    }
}
