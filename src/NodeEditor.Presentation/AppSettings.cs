using System.Text.Json;
using NodeEditor.Ffmpeg;
using NodeEditor.Media.Probing;

namespace NodeEditor.Presentation;

/// <summary>Choices that outlive a session: where FFmpeg is, how many jobs may run together, and the canvas toggles.</summary>
public sealed class AppSettings
{
    /// <summary>The ffmpeg executable the user picked. Empty means "find it" (next to the program, then PATH).</summary>
    public string FfmpegPath { get; set; } = "";
    /// <summary>0 means decide from the number of processor cores.</summary>
    public int MaxParallelJobs { get; set; }
    public int MaxHardwareJobs { get; set; } = 1;
    public bool ShowMinimap { get; set; } = true;
    public bool SnapToGrid { get; set; }
    /// <summary>Lines on top of the dotted background (off by default, like Blender).</summary>
    public bool ShowGridLines { get; set; }
    /// <summary>Whether the command you copy in Studio mode starts with the full path of the chosen ffmpeg (on) or just "ffmpeg" (off, the default).</summary>
    public bool FullPathInCommands { get; set; }
    /// <summary>In the big editors that show a picture next to a graph (Curves), the graph is on the left and the picture on the right. Off (default): picture left, graph right, under the right hand.</summary>
    public bool GraphOnLeft { get; set; }
    public bool AlignGuides { get; set; } = true;
    /// <summary>Whether the properties panel on the right is shown (N toggles it).</summary>
    public bool ShowSidebar { get; set; } = true;
    /// <summary>Width of the properties panel after the person dragged its edge.</summary>
    public double SidebarWidth { get; set; } = 330;
    /// <summary>Whether the bottom panel (preview, problems, command, log) is open. It starts closed so the canvas gets the room.</summary>
    public bool DockOpen { get; set; }
    public double DockHeight { get; set; } = 340;
    public string LastFolder { get; set; } = "";
    /// <summary>How the player writes times and copies timecodes: with milliseconds (00:01:02.250) or with frames at the end (00:01:02:06).</summary>
    /// <summary>Fine tuning of sound against picture in the player, in milliseconds: more when the sound comes late, less (negative) when it comes early.</summary>
    public int AudioSyncMs { get; set; }
    public NodeEditor.Media.TimecodeStyle TimecodeStyle { get; set; } = NodeEditor.Media.TimecodeStyle.Milliseconds;

    public static string DataFolder()
    {
        var root = Environment.GetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA");
        return string.IsNullOrWhiteSpace(root)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FfmpegNodeEditor")
            : root;
    }

    public static string DefaultFile() => Path.Combine(DataFolder(), "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Reads the settings file; a missing or damaged file gives the defaults rather than an error.</summary>
    public static AppSettings Load(string? file = null)
    {
        try
        {
            file ??= DefaultFile();
            if (File.Exists(file)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file)) ?? new AppSettings();
        }
        catch { /* a broken settings file must never stop the program starting */ }
        return new AppSettings();
    }

    /// <summary>Writes through a temporary file so a crash cannot leave half a file. Returns false (never throws) when the folder is not writable.</summary>
    public bool Save(string? file = null)
    {
        try
        {
            file ??= DefaultFile();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch { return false; }
    }

    public SchedulerOptions ToSchedulerOptions() => new()
    {
        MaxParallelJobs = MaxParallelJobs > 0 ? MaxParallelJobs : SchedulerOptions.DefaultParallelism(),
        MaxHardwareJobs = Math.Max(1, MaxHardwareJobs),
    };

    /// <summary>Tells the tool finder about a chosen ffmpeg and the ffprobe / ffplay beside it.</summary>
    public void ApplyToolPaths()
    {
        FfmpegTools.Choose("ffmpeg", string.IsNullOrWhiteSpace(FfmpegPath) ? null : FfmpegPath);
        if (!string.IsNullOrWhiteSpace(FfmpegPath) && File.Exists(FfmpegPath))
        {
            var dir = Path.GetDirectoryName(FfmpegPath)!;
            var ext = Path.GetExtension(FfmpegPath);
            FfmpegTools.Choose("ffprobe", Path.Combine(dir, "ffprobe" + ext));
            FfmpegTools.Choose("ffplay", Path.Combine(dir, "ffplay" + ext));
        }
        else { FfmpegTools.Choose("ffprobe", null); FfmpegTools.Choose("ffplay", null); }
    }
}
