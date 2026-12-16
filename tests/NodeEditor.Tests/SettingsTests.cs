using NodeEditor.Core.Documentation;
using NodeEditor.Core.Nodes;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using Xunit;

namespace NodeEditor.Tests;

public class SettingsTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "ffne-settings-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public void Settings_round_trip_and_a_damaged_file_gives_defaults()
    {
        var file = TempFile();
        new AppSettings { FfmpegPath = "/x/ffmpeg", MaxParallelJobs = 3, MaxHardwareJobs = 2, ShowMinimap = false, SnapToGrid = true }.Save(file);
        var back = AppSettings.Load(file);
        Assert.Equal("/x/ffmpeg", back.FfmpegPath);
        Assert.Equal(3, back.MaxParallelJobs); Assert.Equal(2, back.MaxHardwareJobs);
        Assert.False(back.ShowMinimap); Assert.True(back.SnapToGrid);

        File.WriteAllText(file, "{ this is not json");
        var broken = AppSettings.Load(file);
        Assert.Equal("", broken.FfmpegPath);
        Assert.True(broken.ShowMinimap);
        Assert.Equal(broken.MaxParallelJobs, 0);
        Assert.Equal(SchedulerOptionsAuto(), broken.ToSchedulerOptions().MaxParallelJobs);
    }

    private static int SchedulerOptionsAuto() => NodeEditor.Ffmpeg.SchedulerOptions.DefaultParallelism();

    [Fact]
    public void Saving_to_an_unwritable_place_reports_false_instead_of_throwing()
    {
        Assert.False(new AppSettings().Save("/proc/definitely/not/writable/settings.json"));
    }

    [Fact]
    public void A_chosen_ffmpeg_is_found_first_and_its_siblings_come_with_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ffne-tools-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var ext = OperatingSystem.IsWindows() ? ".exe" : "";
        foreach (var n in new[] { "ffmpeg", "ffprobe", "ffplay" }) File.WriteAllText(Path.Combine(dir, n + ext), "");
        try
        {
            new AppSettings { FfmpegPath = Path.Combine(dir, "ffmpeg" + ext) }.ApplyToolPaths();
            Assert.Equal(Path.Combine(dir, "ffmpeg" + ext), FfmpegTools.FindFfmpeg());
            Assert.Equal(Path.Combine(dir, "ffprobe" + ext), FfmpegTools.FindFfprobe());
            Assert.Equal(Path.Combine(dir, "ffplay" + ext), FfmpegTools.FindFfplay());
        }
        finally
        {
            new AppSettings().ApplyToolPaths();     // forget the choice for the other tests
            Directory.Delete(dir, true);
        }
        Assert.NotEqual(Path.Combine(dir, "ffmpeg" + ext), FfmpegTools.FindFfmpeg());
    }

    [Fact]
    public void The_settings_dialog_refuses_a_missing_file_and_leaves_things_as_they_were()
    {
        var file = TempFile();
        var main = new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null), null, new AppSettings());
        main.SettingsPanel.FfmpegPath = "/no/such/ffmpeg";
        main.SettingsPanel.ApplyAsync().GetAwaiter().GetResult();
        Assert.Contains("no file", main.SettingsPanel.Status);
        Assert.Equal("", main.Settings.FfmpegPath);
        Assert.False(File.Exists(file));
    }

    [SkippableFact]
    public void The_settings_dialog_applies_a_real_ffmpeg_and_the_job_limits()
    {
        TestMedia.RequireFfmpeg();
        var main = new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null), null, new AppSettings());
        main.SettingsPanel.FfmpegPath = TestMedia.Ffmpeg!;
        main.SettingsPanel.MaxParallelJobs = 2; main.SettingsPanel.MaxHardwareJobs = 1;
        main.SettingsPanel.ApplyAsync().GetAwaiter().GetResult();
        try
        {
            Assert.Equal(TestMedia.Ffmpeg, main.Execution.FfmpegPath);
            Assert.Equal(2, main.Execution.Scheduler.MaxParallelJobs);
            Assert.Contains("Using", main.SettingsPanel.Status);
            Assert.Equal(TestMedia.Ffmpeg, main.Settings.FfmpegPath);
        }
        finally { new AppSettings().ApplyToolPaths(); }
    }

    [Fact]
    public void Canvas_toggles_are_remembered()
    {
        var env = Environment.GetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA");
        var dir = Path.Combine(Path.GetTempPath(), "ffne-toggle-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA", dir);
        try
        {
            var settings = new AppSettings();
            var main = new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null), new TemplateLibrary(Path.Combine(dir, "groups")), settings);
            main.Canvas.ShowMinimap = false; main.Canvas.SnapToGrid = true; main.Canvas.AlignGuides = false;
            var saved = AppSettings.Load();
            Assert.False(saved.ShowMinimap); Assert.True(saved.SnapToGrid); Assert.False(saved.AlignGuides);

            // a new window starts the way the last one ended, and also after New / Open
            var again = new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null), new TemplateLibrary(Path.Combine(dir, "groups")), AppSettings.Load());
            Assert.False(again.Canvas.ShowMinimap); Assert.True(again.Canvas.SnapToGrid);
            again.New();
            Assert.True(again.Canvas.SnapToGrid);
        }
        finally { Environment.SetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA", env); }
    }
}
