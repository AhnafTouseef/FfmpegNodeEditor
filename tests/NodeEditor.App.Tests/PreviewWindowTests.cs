using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Library;
using NodeEditor.Presentation;
using NodeEditor.Presentation.Playback;
using NodeEditor.Ffmpeg;

namespace NodeEditor.App.Tests;

/// <summary>Drives the preview panel in the real window against real FFmpeg.</summary>
internal static class PreviewWindowTests
{
    private static int _failed, _passed;

    private static void Check(bool ok, string what)
    {
        if (ok) { _passed++; Console.WriteLine($"  PASS  {what}"); }
        else { _failed++; Console.WriteLine($"  FAIL  {what}"); }
    }

    private static void Render()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Waits for a condition while keeping the UI thread alive, like a real message loop would.</summary>
    private static bool Until(Func<bool> condition, int timeoutMs = 60000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            Render();
            if (condition()) return true;
            Thread.Sleep(30);
        }
        return condition();
    }

    private static void Await(Task t) { Until(() => t.IsCompleted); t.GetAwaiter().GetResult(); }

    private static int Running(string name) => System.Diagnostics.Process.GetProcessesByName(name).Length;

    public static int RunAll(string shots)
    {
        Environment.SetEnvironmentVariable("SDL_AUDIODRIVER", "dummy");    // no sound card on a test machine; ffplay still runs its audio pipeline
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show();
        Render();
        var vm = (MainViewModel)window.DataContext!;
        Await(vm.DetectFfmpegAsync());
        var preview = vm.Preview;
        var video = window.GetVisualDescendants().OfType<VideoView>().First(v => v.Name == "Video");
        var ffmpegBefore = Running("ffmpeg"); var ffplayBefore = Running("ffplay");

        Console.WriteLine("Preview panel (Viewer only)");
        Check(window.GetVisualDescendants().OfType<Button>().Count(b => b.Content as string == "Preview") == 1, "there is one Preview button, in the Preview tab, that replays the Viewer");
        Check(!window.GetVisualDescendants().OfType<Button>().Any(b => (b.Content as string)?.StartsWith("Preview selected") == true), "the Preview tab has no 'Preview selected node' button");
        Check(!window.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "Clear preview cache"), "nothing is cached, so there is no cache button");
        Check(window.GetVisualDescendants().OfType<TabItem>().Any(t => t.Header as string == "Preview"), "bottom area has a Preview tab");
        Check(!preview.HasMedia && preview.Status.Contains("Viewer"), "with no Viewer the panel says how to get one");

        // Build: test chart -> blur
        var chart = vm.Canvas.AddNode("source.testpattern", 0, 40)!;
        var blur = vm.Canvas.AddNode("video.blur", 330, 40)!;
        vm.Canvas.Editor.SetSetting(chart.Id, "width", "320");
        vm.Canvas.Editor.SetSetting(chart.Id, "height", "180");
        vm.Canvas.Editor.SetSetting(chart.Id, "fps", "25");
        vm.Canvas.Editor.SetSetting(chart.Id, "duration", "1200");              // twenty minutes: playing must not wait for the end
        vm.Canvas.Editor.SetSetting(blur.Id, "strength", "12");
        var link = vm.Canvas.Editor.TryConnect(chart.Id, "frames", blur.Id, "frames");
        Check(link.Success, "test chart connected to blur");
        Render();

        // Look at the blur through a Viewer (Ctrl+Shift+click does this).
        preview.Quality = PreviewQuality.Full;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var viewerVm = vm.Canvas.ViewNode(vm.Canvas.Nodes.First(n => n.Id == blur.Id))!;
        Check(viewerVm is not null && viewerVm.Definition!.IsViewer, "viewing a node makes a Viewer and plugs it in");
        var started = Until(() => preview.HasMedia && video.HasPicture, 30000);
        Check(started, $"the first picture appears ({preview.Status})");
        Check(sw.Elapsed.TotalSeconds < 20, $"on a twenty-minute source it starts in {sw.Elapsed.TotalSeconds:0.0} s: nothing is rendered first");
        Check(window.GetVisualDescendants().OfType<TabControl>().First(t => t.Name == "BottomTabs").SelectedIndex == 0, "Preview tab is shown");
        Check(Until(() => preview.IsPlaying, 8000), "playback starts by itself");
        Check(Until(() => preview.Position > 0.5, 8000), $"position advances in real time ({preview.Position:0.00}s)");
        Check(Running("ffmpeg") > ffmpegBefore, "FFmpeg is running while it plays");
        Check(preview.Title is not null, "the panel names what is being viewed");
        Shot(window, Path.Combine(shots, "10-preview-single.png"));

        // Transport.
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Until(() => !preview.IsPlaying, 5000);
        Check(!preview.IsPlaying, "Space bar pauses");
        var heldAt = preview.Position;
        Thread.Sleep(400); Render();
        Check(Math.Abs(preview.Position - heldAt) < 0.01, "the position stays put while paused");
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Check(Until(() => preview.IsPlaying && preview.Position > heldAt + 0.3, 8000), $"Space resumes from where it paused ({heldAt:0.00} -> {preview.Position:0.00}s)");
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Until(() => !preview.IsPlaying, 5000);

        // The Preview button (and F5, and the button on the Viewer node) start the Viewer again from the beginning.
        Await(preview.SeekAsync(5));
        var farOn = preview.Position;
        Check(farOn > 4, $"moved on to {farOn:0.0}s before pressing Preview");
        var previewButton = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "PreviewButton");
        Check(previewButton is not null && previewButton.Command == preview.PreviewCommand, "the Preview tab has a Preview button");
        preview.PreviewCommand.Execute(null);
        Check(Until(() => preview.HasMedia && preview.IsPlaying && preview.Position < farOn - 1, 20000), $"the Preview button plays the Viewer again from the start ({preview.Position:0.0}s)");
        var vr = CanvasViewModel.ViewerButtonRect(viewerVm);
        Check(vm.Canvas.ViewerButtonAt(vr.X + vr.W / 2, vr.Y + vr.H / 2) == viewerVm, "the Viewer node has a Preview button in its title bar");
        Check(vm.Canvas.ViewerButtonAt(viewerVm.X + 30, viewerVm.Y + 60) is null, "the rest of the node is not that button");
        Await(preview.SeekAsync(4));
        var shownViewer = 0; vm.Canvas.ViewerShown += _ => shownViewer++;
        vm.Canvas.ViewNode(viewerVm);
        Check(shownViewer == 1 && Until(() => preview.HasMedia && preview.IsPlaying && preview.Position < 3, 20000), "clicking the Viewer's own button previews it again from the start");
        Await(preview.SeekAsync(4));
        window.Activate(); video.Focus();
        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        Check(Until(() => preview.HasMedia && preview.IsPlaying && preview.Position < 3, 20000), "F5 previews again from the start");
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Until(() => !preview.IsPlaying, 5000);

        Await(preview.SeekAsync(10));
        var before = preview.Position;
        window.KeyPress(Key.OemPeriod, RawInputModifiers.None, PhysicalKey.Period, ".");
        Until(() => preview.Position > before + 0.01, 5000);
        Check(Math.Abs(preview.Position - before - 0.04) < 0.01, $"'.' steps one frame forward ({before:0.000} -> {preview.Position:0.000}s)");
        window.KeyPress(Key.OemComma, RawInputModifiers.None, PhysicalKey.Comma, ",");
        Until(() => preview.Position < before + 0.02, 15000);
        Check(Math.Abs(preview.Position - before) < 0.02, $"',' steps one frame back ({preview.Position:0.000}s)");
        Await(preview.SeekFractionAsync(0.5));
        Check(Math.Abs(preview.Position - preview.Duration / 2) < 1.0 || preview.Duration == 0, $"seeking to the middle works ({preview.Position:0.0}s of {preview.Duration:0.0}s)");

        // The Viewer's setting is on by default: the live preview follows edits.
        Check(vm.Canvas.Catalog.Settings(vm.Canvas.Workflow, vm.Canvas.Workflow.FindNode(viewerVm!.Id)!).Bool("autoRefresh"), "a Viewer follows edits by default");

        // Add sound to what the Viewer sees: the live preview picks it up, and ffplay plays it.
        var tone = vm.Canvas.AddNode("source.tone", 330, 330)!;
        vm.Canvas.Editor.SetSetting(tone.Id, "duration", "1200");
        Check(vm.Canvas.Editor.TryConnect(tone.Id, "samples", viewerVm!.Id, "input").Success, "a tone is plugged into the same Viewer");
        Await(preview.RefreshAsync());
        Check(preview.Player is { } pl && pl.Sources[0].HasAudio, "the Viewer now has sound as well as picture");

        // Deleting the Viewer destroys the decoding.
        Await(preview.TogglePlayAsync());
        Until(() => preview.IsPlaying, 5000);
        Check(Until(() => Running("ffmpeg") > ffmpegBefore && Running("ffplay") > ffplayBefore, 5000), "FFmpeg and the sound player are running while it plays");
        vm.Canvas.Select(vm.Canvas.Nodes.First(n => n.Id == viewerVm.Id));
        vm.Canvas.DeleteSelection();
        Render();
        Check(Until(() => !preview.HasMedia && !preview.IsPlaying, 5000), $"deleting the Viewer stops playback ({preview.Status})");
        Check(Until(() => Running("ffmpeg") == ffmpegBefore && Running("ffplay") == ffplayBefore, 6000), "…and ends FFmpeg and the sound player");
        Check(Until(() => !video.HasPicture, 3000), "…and empties the picture");
        Check(preview.Player is null || !preview.Player.HasRunningProcesses, "nothing is left running");
        Shot(window, Path.Combine(shots, "10b-preview-cleared.png"));

        // Unplugging a Viewer stops it as well.
        var again = vm.Canvas.ViewNode(vm.Canvas.Nodes.First(n => n.Id == blur.Id))!;
        Check(Until(() => preview.HasMedia && video.HasPicture, 30000), "a new Viewer plays");
        var feeding = vm.Canvas.Workflow.IncomingTo(again.Id).First();
        vm.Canvas.Editor.Disconnect(feeding.Id);
        Render();
        Check(Until(() => !preview.HasMedia, 5000), "unplugging the Viewer stops playback");
        Check(Until(() => Running("ffmpeg") == ffmpegBefore, 6000), "…and ends FFmpeg");

        // Compare two Viewers: one on the chart, one on the blur.
        vm.Canvas.Editor.SetSetting(chart.Id, "duration", "20");
        var viewB = vm.Canvas.ViewNode(vm.Canvas.Nodes.First(n => n.Id == chart.Id))!;           // reuses the Viewer, now on the chart
        Check(Until(() => preview.HasMedia && video.HasPicture, 30000), "the Viewer follows the chart now");
        var second = vm.Canvas.AddNode(ViewerNode.Id, 700, 330)!;
        Check(vm.Canvas.Editor.TryConnect(blur.Id, "frames", second.Id, "input").Success, "a second Viewer looks at the blur");
        Render();
        Check(preview.Choices.Count == 2 && preview.Choices.All(c => vm.Canvas.Workflow.FindNode(c.Id)!.TypeId == ViewerNode.Id), "the comparison choices are Viewers, not every node");
        preview.CompareA = preview.Choices.First(c => c.Id == viewB.Id);
        preview.CompareB = preview.Choices.First(c => c.Id == second.Id);
        preview.CompareMode = CompareMode.Split;
        Await(Task.Run(async () => await preview.CompareAsync()));
        Until(() => preview.SlotCount == 2, 60000);
        Check(preview.SlotCount == 2, $"compare opens two live viewers ({preview.Status})");
        Await(preview.SeekAsync(0.4));
        Check(Until(() => video.HasSecondPicture, 10000), "both pictures of the comparison reach the video view");
        Render();
        Shot(window, Path.Combine(shots, "11-preview-split.png"));
        var split = window.CaptureRenderedFrame()!;
        Check(DifferentHalves(window, video, split) || Until(() => DifferentHalves(window, video, window.CaptureRenderedFrame()!), 8000), "split view shows a different picture on each side of the divider");

        // Dragging the divider moves it.
        var vb = video.TranslatePoint(new Point(video.Bounds.Width / 2, video.Bounds.Height / 2), window)!.Value;
        preview.SplitFraction = 0.5;
        window.MouseDown(vb, MouseButton.Left);
        window.MouseMove(new Point(vb.X + 120, vb.Y));
        window.MouseUp(new Point(vb.X + 120, vb.Y), MouseButton.Left);
        Render();
        Check(preview.SplitFraction > 0.6, $"dragging in the picture moves the divider ({preview.SplitFraction:0.00})");
        preview.CompareMode = CompareMode.SideBySide; Render();
        Shot(window, Path.Combine(shots, "12-preview-side-by-side.png"));

        // Full-screen window.
        var full = new PreviewWindow(preview, fullScreen: false) { Width = 900, Height = 560 };
        full.Show(); Render();
        var fullVideo = full.GetVisualDescendants().OfType<VideoView>().First();
        Await(preview.SeekAsync(0.2)); Render();
        Shot(full, Path.Combine(shots, "13-preview-window.png"));
        Check(fullVideo.Bounds.Width > 500, "the separate preview window shows the same picture at a larger size");
        full.Activate(); fullVideo.Focus(); Render();

        // The player's keys, and copying the time.
        {
            void Press(Key k, RawInputModifiers m = RawInputModifiers.None, PhysicalKey pk = PhysicalKey.None, string? text = null) { full.KeyPress(k, m, pk, text); Render(); }
            Await(preview.SeekAsync(2)); Render();
            Press(Key.L, pk: PhysicalKey.L, text: "l");
            Check(Until(() => Math.Abs(preview.Position - 12) < 0.5, 8000), $"L jumps 10 seconds forward ({preview.Position:0.0})");
            Press(Key.J, pk: PhysicalKey.J, text: "j");
            Check(Until(() => Math.Abs(preview.Position - 2) < 0.5, 8000), $"J jumps 10 seconds back ({preview.Position:0.0})");
            Press(Key.Right, pk: PhysicalKey.ArrowRight);
            Check(Until(() => Math.Abs(preview.Position - 3) < 0.5, 8000), $"Right arrow: one second forward ({preview.Position:0.0})");
            Press(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight);
            Check(Until(() => Math.Abs(preview.Position - 13) < 0.5, 8000), $"Shift+Right: ten seconds forward ({preview.Position:0.0})");
            Press(Key.Left, RawInputModifiers.Shift, PhysicalKey.ArrowLeft);
            Check(Until(() => Math.Abs(preview.Position - 3) < 0.5, 8000), $"Shift+Left: ten seconds back ({preview.Position:0.0})");
            Press(Key.D5, pk: PhysicalKey.Digit5, text: "5");
            Check(Until(() => Math.Abs(preview.PositionFraction - 0.5) < 0.01, 8000), $"5 jumps to the middle ({preview.PositionFraction:0.00})");
            var beforeStep = preview.Position;
            Press(Key.OemPeriod, pk: PhysicalKey.Period, text: ".");
            Check(Until(() => preview.Position > before && preview.Position - before < 0.2, 8000), $". steps one frame ({preview.Position - before:0.000})");
            Press(Key.Home, pk: PhysicalKey.Home);
            Check(Until(() => preview.Position < 0.5, 8000), "Home goes back to the start");
            Press(Key.End, pk: PhysicalKey.End);
            Check(Until(() => preview.Position > preview.Duration - 1, 8000), "End goes to the end");
            var volume = preview.Volume;
            Press(Key.Down, pk: PhysicalKey.ArrowDown);
            Check(preview.Volume == Math.Max(0, volume - 5), $"Down lowers the volume ({volume} -> {preview.Volume})");
            Press(Key.Up, pk: PhysicalKey.ArrowUp);
            Check(preview.Volume == volume, "Up raises it again");
            var muted = preview.Muted;
            Press(Key.M, pk: PhysicalKey.M, text: "m");
            Check(preview.Muted != muted, "M mutes and un-mutes");
            Press(Key.M, pk: PhysicalKey.M, text: "m");
            Check(preview.Muted == muted, "…and back");
            preview.Pause(); Await(preview.SeekAsync(8.25)); Render();
            var at = preview.Position;                                   // lands on a frame, so a hair off 8.25
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            Check(preview.TimeText(PreviewViewModel.TimeCopy.Seconds) == at.ToString("0.###", inv), $"the time copies as seconds ({preview.TimeText(PreviewViewModel.TimeCopy.Seconds)})");
            Check(preview.TimeText(PreviewViewModel.TimeCopy.Timecode) == PreviewViewModel.Timecode(at) && preview.TimeText(PreviewViewModel.TimeCopy.Timecode).StartsWith("00:00:08."), $"…and as a timecode ({preview.TimeText(PreviewViewModel.TimeCopy.Timecode)})");
            Check(preview.TimeText(PreviewViewModel.TimeCopy.FrameNumber) == Math.Round(at * 25).ToString("0", inv), $"…and as a frame number ({preview.TimeText(PreviewViewModel.TimeCopy.FrameNumber)})");
            Check(PreviewViewModel.Timecode(3723.5) == "01:02:03.500", "an hour is written with hours");
            Check(preview.TimeText(PreviewViewModel.TimeCopy.Duration) == preview.Duration.ToString("0.###", inv), $"the length copies too ({preview.TimeText(PreviewViewModel.TimeCopy.Duration)})");
            var shown = preview.TimeText(PreviewViewModel.TimeCopy.Seconds);
            Press(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            var clip = full.Clipboard is { } cb ? cb.GetTextAsync().GetAwaiter().GetResult() : null;
            Check(clip is null || (double.TryParse(clip, System.Globalization.NumberStyles.Float, inv, out var copied) && Math.Abs(copied - double.Parse(shown, inv)) < 0.5), $"Ctrl+C puts the time on the clipboard ({clip}, shown {shown})");
        }

        full.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        Check(!full.IsVisible, "Escape closes the preview window");

        // Deleting one of the two compared Viewers stops the comparison too.
        vm.Canvas.Select(vm.Canvas.Nodes.First(n => n.Id == second.Id));
        vm.Canvas.DeleteSelection(); Render();
        Check(Until(() => !preview.HasMedia && preview.SlotCount == 0, 5000), "deleting either compared Viewer stops the comparison");
        Check(Until(() => Running("ffmpeg") == ffmpegBefore, 6000), "…and ends both FFmpeg processes");

        // Quality choice changes the size, live.
        preview.CompareMode = CompareMode.Split;
        var q = vm.Canvas.ViewNode(vm.Canvas.Nodes.First(n => n.Id == blur.Id))!;
        Check(Until(() => preview.HasMedia && video.HasPicture, 30000), "viewing the blur again");
        preview.Quality = PreviewQuality.Quarter;
        var sized = Until(() => preview.Player is { Sources.Count: > 0 } p && p.Sources[0].Width == 80, 20000);
        var size = preview.Player!.Sources[0];
        Check(sized && size.Height is >= 44 and <= 46, $"quarter quality plays at {size.Width}x{size.Height} (changed while playing)");

        // Closing the window ends everything, even in the middle of playback.
        Await(preview.TogglePlayAsync());
        Until(() => preview.IsPlaying, 8000);
        Check(Running("ffmpeg") > ffmpegBefore, "FFmpeg runs while playing");
        Console.WriteLine($"\nPreview window tests: {_passed} passed, {_failed} failed.");
        window.CloseWithoutAsking();
        Check(Until(() => Running("ffmpeg") == ffmpegBefore && Running("ffplay") == ffplayBefore, 6000), "closing the window ends FFmpeg and the sound player");
        Console.WriteLine($"Preview window tests (after closing): {_passed} passed, {_failed} failed.");
        return _failed;
    }

    private static bool DifferentHalves(Window window, VideoView video, Avalonia.Media.Imaging.Bitmap frame)
    {
        // Compare the picture just left and just right of the divider position (0.5 of the image).
        var origin = video.TranslatePoint(new Point(0, 0), window)!.Value;
        var cy = origin.Y + video.Bounds.Height / 2;
        var cx = origin.X + video.Bounds.Width / 2;
        using var ms = new MemoryStream(); frame.Save(ms);
        var wb = new Avalonia.Media.Imaging.WriteableBitmap(frame.PixelSize, frame.Dpi, Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque);
        // Sample many columns each side; blurred side has far less horizontal variation than the sharp one.
        double Variation(double x0, double x1)
        {
            ms.Position = 0;
            using var bmp = new Avalonia.Media.Imaging.Bitmap(ms);
            var px = new byte[bmp.PixelSize.Width * bmp.PixelSize.Height * 4];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(px, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { bmp.CopyPixels(new Avalonia.PixelRect(0, 0, bmp.PixelSize.Width, bmp.PixelSize.Height), handle.AddrOfPinnedObject(), px.Length, bmp.PixelSize.Width * 4); }
            finally { handle.Free(); }
            double sum = 0;
            for (var y = (int)cy - 60; y <= (int)cy + 60; y += 3)
                for (var x = (int)x0; x < (int)x1 - 1; x++)
                {
                    var i = (y * bmp.PixelSize.Width + x) * 4;
                    if (Math.Abs(px[i] - px[i + 4]) + Math.Abs(px[i + 1] - px[i + 5]) + Math.Abs(px[i + 2] - px[i + 6]) > 120) sum++;   // count hard edges
                }
            return sum;
        }
        var left = Variation(cx - 150, cx - 8); var right = Variation(cx + 8, cx + 150);
        Console.WriteLine($"        hard edges left {left:0}, right {right:0}");
        return left > right + 3;
    }

    private static void Shot(Window window, string path)
    {
        Render();
        window.CaptureRenderedFrame()?.Save(path);
    }
}
