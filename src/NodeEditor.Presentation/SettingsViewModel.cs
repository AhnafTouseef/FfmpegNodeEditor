using NodeEditor.Media.Probing;

namespace NodeEditor.Presentation;

/// <summary>The Settings dialog: where FFmpeg is and how many jobs may run together.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string _ffmpegPath;
    private int _parallel;
    private int _hardware;
    private string _status = "";

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        _ffmpegPath = main.Settings.FfmpegPath;
        _parallel = main.Settings.MaxParallelJobs;
        _hardware = main.Settings.MaxHardwareJobs;
        ApplyCommand = new RelayCommand(() => _ = ApplyAsync());
        AutoDetectCommand = new RelayCommand(() => { FfmpegPath = ""; _ = ApplyAsync(); });
        Status = Describe(FfmpegTools.FindFfmpeg());
    }

    public RelayCommand ApplyCommand { get; }
    public RelayCommand AutoDetectCommand { get; }

    /// <summary>Empty means "look next to the program, then on PATH".</summary>
    public string FfmpegPath { get => _ffmpegPath; set => Set(ref _ffmpegPath, value ?? ""); }
    /// <summary>0 means automatic.</summary>
    public int MaxParallelJobs { get => _parallel; set => Set(ref _parallel, Math.Clamp(value, 0, 16)); }
    public int MaxHardwareJobs { get => _hardware; set => Set(ref _hardware, Math.Clamp(value, 1, 8)); }
    /// <summary>Grid lines over the dotted canvas. Takes effect at once (and is remembered), no Apply needed.</summary>
    public bool ShowGridLines { get => _main.Canvas.ShowGridLines; set { if (_main.Canvas.ShowGridLines != value) { _main.Canvas.ShowGridLines = value; Raise(); } } }
    /// <summary>Start the copied command with the full path of the chosen ffmpeg (Studio mode). Applies at once and is remembered.</summary>
    public bool FullPathInCommands
    {
        get => _main.Settings.FullPathInCommands;
        set
        {
            if (_main.Settings.FullPathInCommands == value) return;
            _main.Settings.FullPathInCommands = value; _main.Settings.Save();
            _main.Execution.FullPathInCommands = value;
            Raise();
        }
    }
    /// <summary>Which side the graph is on in the big editors with a picture beside it. Remembered; the next editor you open uses it.</summary>
    public bool GraphOnLeft
    {
        get => _main.Settings.GraphOnLeft;
        set { if (_main.Settings.GraphOnLeft == value) return; _main.Settings.GraphOnLeft = value; _main.Settings.Save(); Raise(); }
    }
    /// <summary>Write timecodes with frames at the end (00:01:02:06) instead of milliseconds (00:01:02.250) in the player and when copying times. Applies at once and is remembered.</summary>
    public bool TimecodeWithFrames
    {
        get => _main.Settings.TimecodeStyle == NodeEditor.Media.TimecodeStyle.Frames;
        set
        {
            var style = value ? NodeEditor.Media.TimecodeStyle.Frames : NodeEditor.Media.TimecodeStyle.Milliseconds;
            if (_main.Settings.TimecodeStyle == style) return;
            _main.Settings.TimecodeStyle = style; _main.Settings.Save();
            _main.Preview.TimecodeStyle = style;
            Raise();
        }
    }
    /// <summary>
    /// Sound against picture, in milliseconds. If the sound comes after the picture on this computer, raise it until they match (the picture then
    /// waits that much longer for the sound to start); if it comes before, go negative. Applies at once and is remembered.
    /// </summary>
    public int AudioSyncMs
    {
        get => _main.Settings.AudioSyncMs;
        set
        {
            var v = Math.Clamp(value, -500, 3000);
            if (_main.Settings.AudioSyncMs == v) return;
            _main.Settings.AudioSyncMs = v; _main.Settings.Save();
            _main.Preview.AudioSyncMs = v;
            Raise();
        }
    }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string AutoParallelHint => $"Automatic on this computer: {NodeEditor.Ffmpeg.SchedulerOptions.DefaultParallelism()}";

    private static string Describe(string? path) =>
        path is null ? "FFmpeg was not found. Pick ffmpeg (ffmpeg.exe on Windows), or put it on PATH."
                     : $"Using {path}";

    public async Task ApplyAsync()
    {
        var path = FfmpegPath.Trim().Trim('"');
        if (path.Length > 0 && !File.Exists(path))
        {
            Status = $"There is no file at '{path}'. Nothing was changed.";
            return;
        }
        var s = _main.Settings;
        s.FfmpegPath = path; s.MaxParallelJobs = MaxParallelJobs; s.MaxHardwareJobs = MaxHardwareJobs;
        s.ApplyToolPaths();
        _main.Execution.Scheduler = s.ToSchedulerOptions();
        var saved = s.Save();
        await _main.DetectFfmpegAsync();
        var found = FfmpegTools.FindFfmpeg();
        var caps = _main.Canvas.Capabilities;
        Status = Describe(found)
                 + (caps is null ? "" : $"\nIt is FFmpeg {caps.Version ?? "(unknown version)"} with {caps.Filters.Count} filters, {caps.Encoders.Count} encoders and {caps.Muxers.Count} containers.")
                 + (_main.DetectionError is { } err ? "\n" + err : "")
                 + (found is not null && FfmpegTools.FindFfprobe() is { } probe && Path.GetDirectoryName(probe) != Path.GetDirectoryName(found) ? $"\nNote: ffprobe comes from a different folder ({probe}), not from beside this ffmpeg." : "")
                 + (found is not null && FfmpegTools.FindFfprobe() is null ? "\nffprobe was not found, so files cannot be inspected." : "")
                 + (saved ? "" : "\nThe settings could not be saved to disk.");
        _main.Message = found is null ? "FFmpeg not found." : "Settings applied.";
    }
}
