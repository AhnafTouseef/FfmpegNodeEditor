using NodeEditor.Core.Graph;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using Xunit;

namespace NodeEditor.Tests;

/// <summary>Switching the ffmpeg program in Settings must replace everything learned from the old one.</summary>
public class FfmpegSwitchTests
{
    private static string Fake(string folder, string name, string filters)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        var script = "#!/bin/sh\ncase \"$2\" in\n" +
                     "  -version) echo 'ffmpeg version 7.0 Copyright';;\n" +
                     "  -filters) printf 'Filters:\\n  T.. = Timeline support\\n ... = Slice threading\\n  ..C = Command support\\n  A = Audio input/output\\n  V = Video input/output\\n  N = Dynamic number and/or type of input/output\\n  | = Source or sink filter\\n" + filters + "';;\n" +
                     "esac\nexit 0\n";
        File.WriteAllText(path, script);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Fact]
    public async Task Choosing_a_newer_ffmpeg_clears_the_warning_that_the_older_one_caused()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Path.Combine(Path.GetTempPath(), "fake-ffmpeg-" + Guid.NewGuid().ToString("N"));
        var oldOne = Fake(Path.Combine(dir, "old"), "ffmpeg", " ... scale            V->V       Scale the input video size.\\n");
        var newOne = Fake(Path.Combine(dir, "new"), "ffmpeg", " ... scale            V->V       Scale the input video size.\\n T.. lut3d            V->V       Adjust colours with a 3D LUT.\\n");
        Environment.SetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA", Path.Combine(dir, "data"));
        try
        {
            var main = new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null), null, new AppSettings { FfmpegPath = oldOne });
            main.Settings.ApplyToolPaths();
            await main.DetectFfmpegAsync();
            var node = main.Canvas.Add("video.fx.color", 0, 0, ("filter", "lut3d"));
            main.Canvas.Revalidate();
            var warning = main.Canvas.Issues.First(i => i.Diagnostic.Code == "FILTER_UNAVAILABLE").Message;
            Assert.Contains(oldOne, warning);                                     // the message says which ffmpeg answered
            Assert.Contains("7.0", warning);

            main.SettingsPanel.FfmpegPath = newOne;
            await main.SettingsPanel.ApplyAsync();

            Assert.Equal(newOne, main.Execution.FfmpegPath);
            Assert.DoesNotContain(main.Canvas.Issues, i => i.Diagnostic.Code == "FILTER_UNAVAILABLE");

            main.SettingsPanel.FfmpegPath = oldOne;                             // and back again
            await main.SettingsPanel.ApplyAsync();
            Assert.Contains(main.Canvas.Issues, i => i.Diagnostic.Code == "FILTER_UNAVAILABLE");
            Assert.Contains("filters", main.SettingsPanel.Status);               // Settings says what it found

            // an ffmpeg that cannot be run must not leave the previous one's answers behind
            main.SettingsPanel.FfmpegPath = newOne;
            await main.SettingsPanel.ApplyAsync();
            Assert.DoesNotContain(main.Canvas.Issues, i => i.Diagnostic.Code == "FILTER_UNAVAILABLE");
            File.WriteAllText(newOne, "not a program");
            File.SetUnixFileMode(newOne, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await main.DetectFfmpegAsync();
            Assert.Null(main.Canvas.Capabilities);
            Assert.NotNull(main.DetectionError);
        }
        finally { Environment.SetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA", null); try { Directory.Delete(dir, true); } catch { } }
    }
}
