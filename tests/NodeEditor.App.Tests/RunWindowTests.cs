using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>Settings dialog and a real run from the window, including an analysis result and two outputs at once.</summary>
internal static class RunWindowTests
{
    private static int _failed, _passed;
    private static void Check(bool ok, string what) { if (ok) _passed++; else _failed++; Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}"); }
    private static void Render() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
    private static bool Until(Func<bool> c, int ms = 60000) { var sw = System.Diagnostics.Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < ms) { Render(); if (c()) return true; Thread.Sleep(25); } return c(); }

    public static int RunAll(string shots)
    {
        Console.WriteLine("Run panel and settings");
        var ffmpeg = NodeEditor.Media.Probing.FfmpegTools.FindFfmpeg();
        if (ffmpeg is null) { Console.WriteLine("  (ffmpeg not installed: skipped)"); return 0; }

        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show(); Render();
        var vm = (MainViewModel)window.DataContext!;
        Until(() => vm.Execution.FfmpegPath is not null, 20000);

        // ---- settings dialog
        var dialog = new SettingsWindow(vm.SettingsPanel);
        dialog.Show(window); Render();
        var status = dialog.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "StatusText");
        var box = dialog.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "PathBox");
        box.Text = "/definitely/not/here"; Render();
        Check(vm.SettingsPanel.FfmpegPath == "/definitely/not/here", "typing a path updates the settings");
        { var t = vm.SettingsPanel.ApplyAsync(); Until(() => t.IsCompleted, 20000); Render(); }
        Check(status.Text?.Contains("no file") == true, "a wrong path is refused with a plain message");
        box.Text = ffmpeg; Render();
        { var t = vm.SettingsPanel.ApplyAsync(); Until(() => t.IsCompleted, 20000); Render(); }
        Check(status.Text?.StartsWith("Using") == true, "a real path is accepted and reported");
        dialog.CaptureRenderedFrame()?.Save(Path.Combine(shots, "30-settings.png"));
        dialog.Close(); Render();
        Check(File.Exists(AppSettings.DefaultFile()), "settings were written to disk");

        // ---- a run with two outputs and an analysis
        var input = Path.Combine(Path.GetTempPath(), "ffne-win-" + Guid.NewGuid().ToString("N") + ".mp4");
        var psi = new System.Diagnostics.ProcessStartInfo(ffmpeg, $"-y -f lavfi -i testsrc2=size=640x360:rate=25:duration=2 -f lavfi -i sine=frequency=440:duration=2 -c:v libx264 -pix_fmt yuv420p -c:a aac -shortest \"{input}\"") { RedirectStandardError = true, UseShellExecute = false };
        System.Diagnostics.Process.Start(psi)!.WaitForExit();
        var o1 = Path.Combine(Path.GetTempPath(), "ffne-out1-" + Guid.NewGuid().ToString("N") + ".mp4");
        var o2 = Path.Combine(Path.GetTempPath(), "ffne-out2-" + Guid.NewGuid().ToString("N") + ".mp4");

        var c = vm.Canvas;
        var a = c.AddNode("media.input", 0, 40)!; c.Editor.SetSetting(a.Id, "path", input);
        var t1 = c.AddNode("clip.trim", 320, 0)!; c.Editor.SetSetting(t1.Id, "duration", 1.0);
        var t2 = c.AddNode("clip.trim", 320, 150)!; c.Editor.SetSetting(t2.Id, "start", 1.0);
        var e1 = c.AddNode("clip.export", 640, 0)!; c.Editor.SetSetting(e1.Id, "path", o1); c.Editor.SetSetting(e1.Id, "overwrite", true);
        var e2 = c.AddNode("clip.export", 640, 150)!; c.Editor.SetSetting(e2.Id, "path", o2); c.Editor.SetSetting(e2.Id, "overwrite", true);
        var au = c.AddNode("clip.audio", 320, 300)!; var vol = c.AddNode("analyze.volume", 640, 300)!;
        void Wire(NodeViewModel from, string fp, NodeViewModel to, string tp) { var f = from.Outputs.First(p => p.Id == fp); c.BeginConnection(f, f.X, f.Y); c.CompleteConnection(to.Inputs.First(p => p.Id == tp)); }
        Wire(a, "clip", t1, "clip"); Wire(t1, "clip", e1, "clip"); Wire(a, "clip", t2, "clip"); Wire(t2, "clip", e2, "clip"); Wire(a, "clip", au, "clip"); Wire(au, "samples", vol, "samples");
        vm.Canvas.IsExportMode = false;
        Render();

        var run = window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Run");
        Check(run.IsEffectivelyEnabled, "Run is available");
        vm.Execution.RunCommand.Execute(null);
        var finished = Until(() => !vm.Execution.IsRunning && vm.Execution.Outcomes.Count == 3);
        Check(finished && vm.Execution.Outcomes.All(o => o.State == NodeEditor.Ffmpeg.JobState.Succeeded), "three jobs finished: " + vm.Execution.Status);
        Check(File.Exists(o1) && File.Exists(o2), "both output files exist");
        var tabs = window.GetVisualDescendants().OfType<TabControl>().First(t => t.Name == "BottomTabs");
        Until(() => tabs.SelectedIndex == tabs.ItemCount - 1, 3000);
        Check(tabs.SelectedIndex == tabs.ItemCount - 1, "the Run log tab opens for the analysis result");
        Check(vm.Execution.LogText.Contains("Peak volume"), "the analysis is written in the log");
        Render();
        window.CaptureRenderedFrame()?.Save(Path.Combine(shots, "31-run-log.png"));
        foreach (var f in new[] { input, o1, o2 }) try { File.Delete(f); } catch { }

        // ---- unsaved changes are never thrown away silently
        var asked = new List<string>(); var reply = 2;
        window.Ask = (title, text, buttons) => { asked.Add(text); return Task.FromResult(reply); };
        var before = vm.Canvas.Nodes.Count;
        bool Confirm(string what) { var t = window.ConfirmDiscardAsync(what); Until(() => t.IsCompleted, 5000); return t.Result; }
        Check(vm.IsDirty, "the document is marked as changed");
        reply = 2; Check(!Confirm("start a new one"), "Cancel keeps the document");
        reply = -1; Check(!Confirm("start a new one"), "closing the question counts as Cancel");
        reply = 1; Check(Confirm("start a new one"), "Don't save lets go of the changes");
        Check(asked.Count == 3 && asked[0].Contains("not saved"), "the question names the document and says what is at stake");
        var saveTo = Path.Combine(Path.GetTempPath(), "ffne-save-" + Guid.NewGuid().ToString("N") + ".json");
        vm.Save(saveTo);
        asked.Clear();
        Check(!vm.IsDirty && Confirm("close") && asked.Count == 0, "a saved document needs no question");
        vm.Canvas.AddNode("video.blur", 10, 10);
        reply = 0;
        Check(Confirm("close") && !vm.IsDirty && asked.Count == 1, "Save writes the file and then lets go");
        Check(File.Exists(saveTo) && File.ReadAllText(saveTo).Contains("video.blur"), "and the file holds the latest change");
        try { File.Delete(saveTo); } catch { }

        // the window's own close button goes through the same question
        vm.Canvas.AddNode("video.blur", 5, 5);
        asked.Clear(); reply = 2;
        window.Close(); Until(() => asked.Count > 0, 5000); Render();
        Check(window.IsVisible && asked.Count == 1, "closing a window with unsaved changes asks first, and Cancel keeps it open");
        reply = 1;
        window.Close(); Until(() => !window.IsVisible, 5000);
        Check(!window.IsVisible && asked.Count == 2, "Don't save then closes it");

        Console.WriteLine($"\nRun window tests: {_passed} passed, {_failed} failed.");
        return _failed;
    }
}
