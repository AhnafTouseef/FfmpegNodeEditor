using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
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

    public static int RunAll(string shots)
    {
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show();
        Render();
        var vm = (MainViewModel)window.DataContext!;
        Await(vm.DetectFfmpegAsync());
        var preview = vm.Preview;
        var video = window.GetVisualDescendants().OfType<VideoView>().First(v => v.Name == "Video");

        Console.WriteLine("Preview panel");
        Check(window.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "Preview"), "toolbar has a Preview button");
        Check(window.GetVisualDescendants().OfType<TabItem>().Any(t => t.Header as string == "Preview"), "bottom area has a Preview tab");

        // Build: test chart -> blur
        var chart = vm.Canvas.AddNode("source.testpattern", 0, 40)!;
        var blur = vm.Canvas.AddNode("video.blur", 330, 40)!;
        vm.Canvas.Editor.SetSetting(chart.Id, "width", "320");
        vm.Canvas.Editor.SetSetting(chart.Id, "height", "180");
        vm.Canvas.Editor.SetSetting(chart.Id, "fps", "25");
        vm.Canvas.Editor.SetSetting(chart.Id, "duration", "2");
        vm.Canvas.Editor.SetSetting(blur.Id, "strength", "12");
        var link = vm.Canvas.Editor.TryConnect(chart.Id, "frames", blur.Id, "frames");
        Check(link.Success, "test chart connected to blur");
        Render();

        // Select the chart and press the toolbar button.
        preview.Quality = PreviewQuality.Full;
        vm.Canvas.Select(chart); Render();
        var button = window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Preview");
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var ready = Until(() => preview.HasMedia && !preview.IsRendering);
        Check(ready, $"clicking Preview renders and opens the result ({preview.Status})");
        Until(() => video.HasPicture, 10000);
        Check(video.HasPicture, "the first picture reaches the video view");
        Check(preview.Duration is > 1.5 and < 2.5, $"duration is read from the render ({preview.Duration:0.00}s)");
        Check(window.GetVisualDescendants().OfType<TabControl>().First(t => t.Name == "BottomTabs").SelectedIndex == 0, "Preview tab is shown");
        Shot(window, Path.Combine(shots, "10-preview-single.png"));

        // A new preview starts playing by itself.
        Check(Until(() => preview.IsPlaying || preview.Position > 0.05, 8000), "a finished render starts playing by itself");
        Await(Task.Run(() => preview.Pause()));
        Until(() => !preview.IsPlaying, 5000);
        Await(preview.SeekAsync(0.2));

        // Play: position must advance, pictures must keep coming.
        var p0 = preview.Position;
        Await(preview.TogglePlayAsync());
        Check(Until(() => preview.IsPlaying, 5000), "play starts");
        Check(Until(() => preview.Position > p0 + 0.3, 8000), $"position advances while playing ({preview.Position:0.00}s)");
        Check(window.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "Pause"), "play button turns into Pause");
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Until(() => !preview.IsPlaying, 5000);
        Check(!preview.IsPlaying, "Space bar pauses");

        // Step and seek.
        Await(preview.SeekAsync(0.2));
        var before = preview.Position;
        window.KeyPress(Key.OemPeriod, RawInputModifiers.None, PhysicalKey.Period, ".");
        Until(() => preview.Position > before + 0.01, 5000);
        Check(Math.Abs(preview.Position - 0.24) < 0.005, $"'.' steps exactly one frame forward ({before:0.000} -> {preview.Position:0.000}s)");
        window.KeyPress(Key.OemComma, RawInputModifiers.None, PhysicalKey.Comma, ",");
        Until(() => preview.Position < 0.23, 5000);
        Check(Math.Abs(preview.Position - 0.20) < 0.005, $"',' steps one frame back ({preview.Position:0.000}s)");
        Await(preview.SeekFractionAsync(0.5));
        Check(Math.Abs(preview.Position - preview.Duration / 2) < 0.1, $"seeking to the middle works ({preview.Position:0.00}s)");

        // Compare chart against blur, split view.
        preview.CompareA = preview.Choices.First(c => c.Id == chart.Id);
        preview.CompareB = preview.Choices.First(c => c.Id == blur.Id);
        preview.CompareMode = CompareMode.Split;
        Await(Task.Run(async () => await preview.CompareAsync()));
        Until(() => !preview.IsRendering && preview.SlotCount == 2, 60000);
        Check(preview.SlotCount == 2, $"compare opens two sources ({preview.Status})");
        Await(preview.SeekAsync(0.4));
        Check(Until(() => video.HasSecondPicture, 10000), "both pictures of the comparison reach the video view");
        Render();
        var shotSplit = Path.Combine(shots, "11-preview-split.png");
        Shot(window, shotSplit);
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
        full.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Check(!full.IsVisible, "Escape closes the preview window");

        // Quality choice changes the rendered size.
        preview.Quality = PreviewQuality.Quarter;
        preview.CompareMode = CompareMode.Split;
        vm.Canvas.Select(blur); Render();
        Await(Task.Run(async () => await preview.PreviewAsync(blur.Id)));
        Until(() => !preview.IsRendering, 60000);
        var size = preview.Player!.Sources[0];
        Check(size.Width == 80 && size.Height is >= 44 and <= 46, $"quarter quality plays at {size.Width}x{size.Height}");

        // Clearing the cache leaves nothing behind.
        preview.Pause();
        preview.ClearCache();
        Check(!Directory.Exists(preview.CacheDirectory) || !Directory.EnumerateFiles(preview.CacheDirectory).Any(), "clearing the cache removes rendered previews");

        Console.WriteLine($"\nPreview window tests: {_passed} passed, {_failed} failed.");
        preview.Dispose();
        window.CloseWithoutAsking();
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
