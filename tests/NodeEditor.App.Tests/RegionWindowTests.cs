using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>The rectangle picker on Crop, Delogo, Drawbox and Pad nodes, and the big editor.</summary>
internal static class RegionWindowTests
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

    private static T Find<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().First(x => x.Name == name);
    private static void Shot(Window w, string path) { Render(); w.CaptureRenderedFrame()?.Save(path); }
    private static string Setting(CanvasViewModel c, NodeViewModel n, string id) => Convert.ToString(c.Workflow.Nodes.First(x => x.Id == n.Id).Settings.GetValueOrDefault(id), System.Globalization.CultureInfo.InvariantCulture) ?? "";

    public static int RunAll(string shots)
    {
        _passed = _failed = 0;
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show(); Render();
        var vm = (MainViewModel)window.DataContext!;
        var canvas = window.GetVisualDescendants().OfType<NodeCanvas>().First();
        var layer = window.GetVisualDescendants().OfType<NodeControlsLayer>().First();
        var c = vm.Canvas;

        Console.WriteLine("Rectangle picker");
        c.Mode = WorkflowMode.Local; Render();
        var src = c.AddNode("source.testpattern", 0, 40)!; var crop = c.AddNode("video.crop", 420, 40)!;
        var from = src.Outputs.First(p => p.Id == "frames"); c.BeginConnection(from, from.X, from.Y); c.CompleteConnection(crop.Inputs.First(p => p.Id == "frames"));
        Render(); canvas.ZoomToFit(); Render();

        Check(crop.HasRegion && crop.RegionHeight > 100, "a Crop node reserves a picture row");
        var body = layer.BodyOf(crop)!;
        var picker = body.Region;
        Check(picker is not null, "the node body shows the picker");
        for (var i = 0; i < 100 && crop.Frame is not { Phase: FramePhase.Ready }; i++) { Thread.Sleep(150); Render(); }
        Check(crop.Frame is { Phase: FramePhase.Ready, Width: 1280, Height: 720 }, $"the picture of what is plugged in arrives ({crop.Frame?.Phase} {crop.Frame?.Message})");
        if (picker is null) return 1;
        Render();
        Check(picker.State is { Enabled: true } && picker.Rect.W == 1280, "it starts on the whole picture");
        Shot(window, Path.Combine(shots, "60-region-crop-node.png"));

        Point Screen(RegionPicker p, double x, double y) => p.TranslatePoint(p.ToScreen(x, y), window)!.Value;

        // drag the bottom-right handle inward
        var undo = c.Editor.UndoCount;
        var corner = Screen(picker, 1280, 720); var target = Screen(picker, 900, 500);
        window.MouseMove(corner); Render();
        window.MouseDown(corner, MouseButton.Left); window.MouseMove(new Point((corner.X + target.X) / 2, (corner.Y + target.Y) / 2)); window.MouseMove(target); Render();
        var during = (Setting(c, crop, "width"), Setting(c, crop, "height"));
        window.MouseUp(target, MouseButton.Left); Render();
        var w1 = int.Parse(Setting(c, crop, "width")); var h1 = int.Parse(Setting(c, crop, "height"));
        Check(Math.Abs(w1 - 900) < 40 && Math.Abs(h1 - 500) < 40 && w1 % 2 == 0 && h1 % 2 == 0, $"dragging the corner handle sets the size (about 900×500: {w1}×{h1})");
        Check(during.Item1 != "1280", "the node follows while dragging");
        Check(c.Editor.UndoCount == undo + 1, $"the whole drag is one undo step ({c.Editor.UndoCount - undo})");
        Shot(window, Path.Combine(shots, "61-region-after-drag.png"));

        // drag the middle to move
        var mid = Screen(picker, w1 / 2.0, h1 / 2.0); var moved = new Point(mid.X + 30, mid.Y + 12);
        window.MouseDown(mid, MouseButton.Left); window.MouseMove(new Point(mid.X + 10, mid.Y + 4)); window.MouseMove(moved); Render();
        window.MouseUp(moved, MouseButton.Left); Render();
        var x2 = int.Parse(Setting(c, crop, "x")); var y2 = int.Parse(Setting(c, crop, "y"));
        Check(x2 > 0 && y2 > 0 && int.Parse(Setting(c, crop, "width")) == w1, $"dragging inside moves it without resizing ({x2}, {y2})");
        c.Undo(); Render();
        Check(Setting(c, crop, "x") is "0" or "", "one undo puts the move back");

        // typed numbers show on the picture
        c.Editor.SetSetting(crop.Id, "x", 100); c.Editor.SetSetting(crop.Id, "y", 50); c.Editor.SetSetting(crop.Id, "width", 600); c.Editor.SetSetting(crop.Id, "height", 300); Render();
        Check(body.Region!.Rect is { X: 100, Y: 50, W: 600, H: 300 }, "typing the numbers moves the rectangle on the picture");

        // ---- the big editor
        var depth = c.Editor.UndoCount;
        var expand = Screen(picker, 0, 0);                    // any point on the picture; double-click opens
        var inside = Screen(picker, 400, 200);
        window.MouseMove(inside); Render();
        window.MouseDown(inside, MouseButton.Left); window.MouseUp(inside, MouseButton.Left); window.MouseDown(inside, MouseButton.Left); window.MouseUp(inside, MouseButton.Left); Render();
        for (var i = 0; i < 30 && window.RegionEditor is null; i++) Render();
        var editor = window.RegionEditor;
        Check(editor is not null, "double-clicking the picture opens the big editor");
        if (editor is not null)
        {
            for (var i = 0; i < 100 && editor.Picker.State is not { InputKnown: true }; i++) Render();
            for (var i = 0; i < 40; i++) { Thread.Sleep(50); Render(); }
            var big = editor.Picker;
            Check(big.State is { Enabled: true } && big.Rect.W == 600, "the big editor shows the same rectangle");
            Check(Find<TextBox>(editor, "WBox").Text == "600" && Find<TextBox>(editor, "XBox").Text == "100", "the four numbers are in the boxes");
            Shot(editor, Path.Combine(shots, "62-region-editor.png"));

            // ratio button
            Find<Button>(editor, "Ratio1x1").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Render();
            Check(big.Rect.W == big.Rect.H, $"the 1:1 button makes it square ({big.Rect.W}×{big.Rect.H})");
            // typed number
            var wbox = Find<TextBox>(editor, "WBox"); wbox.Text = "400";
            wbox.Focus(); Render();
            editor.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Render();
            Check(big.Rect.W == 400, $"typing a width in the editor changes the rectangle ({big.Rect.W})");
            // zoom with the wheel keeps working and the loupe path draws
            var centre = big.TranslatePoint(new Point(big.Bounds.Width / 2, big.Bounds.Height / 2), editor)!.Value;
            editor.MouseWheel(centre, new Vector(0, 3)); Render();
            Check(big.Zoom > 1.5, $"the wheel zooms ({big.Zoom:0.##}×)");
            // arrow nudge
            var xBefore = big.Rect.X;
            big.Focus(); editor.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null); Render();
            Check(Math.Abs(big.Rect.X - (xBefore + 10)) < 2.1, $"Shift+arrow nudges ten pixels ({xBefore} → {big.Rect.X})");
            // Cancel restores
            Find<Button>(editor, "CancelButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Render();
            Check(window.RegionEditor is null, "Cancel closes the editor");
            Check(c.Editor.UndoCount == depth && Setting(c, crop, "width") == "600" && Setting(c, crop, "x") == "100", $"Cancel puts the numbers back as they were ({Setting(c, crop, "x")} {Setting(c, crop, "width")})");

            // OK keeps everything as one step
            window.OpenRegionEditor(crop); Render();
            var e2 = window.RegionEditor!;
            for (var i = 0; i < 20; i++) { Thread.Sleep(50); Render(); }
            e2.Picker.SetRect(10, 10, 300, 200); e2.Picker.SetRect(20, 30, 320, 180); e2.Picker.ApplyRatio(16.0 / 9);
            Find<Button>(e2, "OkButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Render();
            Check(window.RegionEditor is null && c.Editor.UndoCount == depth + 1, $"OK keeps the whole session as one undo step ({c.Editor.UndoCount - depth})");
            c.Undo(); Render();
            Check(Setting(c, crop, "width") == "600", "one undo takes the session back");
        }

        // ---- the other kinds
        var fx = c.AddNode("video.fx.geo", 420, 380)!;
        c.Editor.SetSetting(fx.Id, "filter", "delogo"); Render();
        var from2 = src.Outputs.First(p => p.Id == "frames"); c.BeginConnection(from2, from2.X, from2.Y); c.CompleteConnection(fx.Inputs.First(p => p.Id == "frames")); Render();
        Check(fx.HasRegion && layer.BodyOf(fx)!.Region is { } dl && dl.State?.Kind == "cover", "choosing Delogo gives the node a picture with a covered area");
        c.Editor.SetSetting(fx.Id, "filter", "hflip"); Render();
        Check(!fx.HasRegion && layer.BodyOf(fx)!.Region is null && fx.Frame is null, "switching to a filter without a rectangle takes the picture away");
        c.Editor.SetSetting(fx.Id, "filter", "pad"); Render();
        for (var i = 0; i < 60 && fx.Frame is not { Phase: FramePhase.Ready }; i++) { Thread.Sleep(150); Render(); }
        Check(layer.BodyOf(fx)!.Region?.State is { Kind: "pad", Enabled: true }, "Pad shows the canvas around the picture");
        Shot(window, Path.Combine(shots, "63-region-pad.png"));

        // ---- Developer mode
        c.Mode = WorkflowMode.Export; Render();
        var devSrc = c.AddNode("media.input", 0, 700)!; var devVideo = c.AddNode("clip.video", 200, 700)!; var devCrop = c.AddNode("video.crop", 420, 700)!;
        c.BeginConnection(devSrc.Outputs.First(p => p.Id == "clip"), 0, 0); c.CompleteConnection(devVideo.Inputs.First(p => p.Id == "clip"));
        c.BeginConnection(devVideo.Outputs.First(p => p.Id == "frames"), 0, 0); c.CompleteConnection(devCrop.Inputs.First(p => p.Id == "frames")); Render();
        var dev = layer.BodyOf(devCrop)?.Region;
        Check(dev?.State is { Enabled: false } s && s.Note.Contains("Developer mode"), $"in Developer mode the picker is disabled and says why ({dev?.State?.Note})");

        Console.WriteLine($"Region window tests: {_passed} passed, {_failed} failed");
        window.CloseWithoutAsking();
        return _failed == 0 ? 0 : 1;
    }
}
