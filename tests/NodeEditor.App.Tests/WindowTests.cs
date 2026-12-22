using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Graph;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

internal static class WindowTests
{
    private static int _failed, _passed;

    private static void Check(bool ok, string what)
    {
        if (ok) { _passed++; Console.WriteLine($"  PASS  {what}"); }
        else { _failed++; Console.WriteLine($"  FAIL  {what}"); }
    }

    public static int RunAll(string shots)
    {
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show();
        var vm = (MainViewModel)window.DataContext!;
        var canvas = window.FindControl<NodeCanvas>("Canvas")!;

        Render();
        Shot(window, Path.Combine(shots, "01-empty.png"));
        Check(canvas.Bounds.Width > 400 && canvas.Bounds.Height > 300, $"canvas gets real size ({canvas.Bounds.Width:0}x{canvas.Bounds.Height:0})");

        // --- Build a graph through the Add menu, like a user (the left-hand palette no longer exists).
        Check(window.FindControl<Border>("PalettePanel") is null, "the left palette panel is gone");
        foreach (var typeId in new[] { "media.input", "clip.trim", "clip.export" })
        {
            Render();
            var item = vm.Palette.Groups.SelectMany(g => g.Items).First(p => p.TypeId == typeId);
            vm.AddMenu.Open(200, 200, 100, 100);
            vm.AddMenu.Choose(item);
            Render();
            window.MouseMove(new Point(500, 300)); Render();                       // the new node follows the pointer…
            Thread.Sleep(550);
            window.MouseDown(new Point(500, 300), MouseButton.Left); window.MouseUp(new Point(500, 300), MouseButton.Left); Render();   // …until a click puts it down
        }
        Render();
        Check(vm.Canvas.Nodes.Count == 3, "choosing entries from the Add menu adds nodes");

        // Spread them out so the wiring is easy to see.
        PlaceNode(vm, "media.input", 0, 40); PlaceNode(vm, "clip.trim", 330, 40); PlaceNode(vm, "clip.export", 660, 40);
        Render();

        var input = vm.Canvas.Nodes.First(n => n.TypeId == "media.input");
        var trim = vm.Canvas.Nodes.First(n => n.TypeId == "clip.trim");
        var export = vm.Canvas.Nodes.First(n => n.TypeId == "clip.export");

        // --- Real pointer drag from a socket to a socket.
        Point Screen(double cx, double cy) => canvas.TranslatePoint(new Point(cx * Scale(canvas) + Offset(canvas).X, cy * Scale(canvas) + Offset(canvas).Y), window)!.Value;

        var from = input.Outputs.First(p => p.Id == "clip"); var to = trim.Inputs.First(p => p.Id == "clip");
        window.MouseDown(Screen(from.X, from.Y), MouseButton.Left);
        window.MouseMove(Screen(from.X + 40, from.Y + 20));
        Check(vm.Canvas.Draft is not null, "pressing on a socket starts a connection drag");
        window.MouseMove(Screen(to.X, to.Y));
        Check(vm.Canvas.Draft?.Feedback?.CanConnect == true, "hovering a compatible socket says it will connect");
        Shot(window, Path.Combine(shots, "02-dragging.png"));
        window.MouseUp(Screen(to.X, to.Y), MouseButton.Left);
        Render();
        Check(vm.Canvas.Connections.Count == 1 && vm.Canvas.Draft is null, "releasing on the socket creates the connection");

        var from2 = trim.Outputs.First(p => p.Id == "clip"); var to2 = export.Inputs.First(p => p.Id == "clip");
        window.MouseDown(Screen(from2.X, from2.Y), MouseButton.Left);
        window.MouseMove(Screen(to2.X, to2.Y));
        window.MouseUp(Screen(to2.X, to2.Y), MouseButton.Left);
        Render();
        Check(vm.Canvas.Connections.Count == 2, "second connection made with the mouse");

        // --- Incompatible drop explains itself.
        vm.Canvas.Mode = NodeEditor.Core.Graph.WorkflowMode.Export; Render();      // Developer mode lists the Media Input's stream sockets
        var video = input.Outputs.First(p => p.Id == "video"); var clipIn = export.Inputs.First(p => p.Id == "clip");
        window.MouseDown(Screen(video.X, video.Y), MouseButton.Left);
        window.MouseMove(Screen(clipIn.X, clipIn.Y));
        Check(vm.Canvas.Draft?.Feedback?.CanConnect == false, "hovering an incompatible socket says it won't connect");
        Render();
        Shot(window, Path.Combine(shots, "03-incompatible.png"));
        window.MouseUp(Screen(clipIn.X, clipIn.Y), MouseButton.Left);
        Check(vm.Canvas.Connections.Count == 2, "dropping on an incompatible socket changes nothing");

        // --- Click and drag a node (empty-space hit testing works because clicks reach the canvas).
        vm.Canvas.AlignGuides = false;   // exact distances here; guides and snapping have their own tests
        var before = (trim.X, trim.Y);
        window.MouseDown(Screen(before.X + 60, before.Y + 10), MouseButton.Left);
        window.MouseMove(Screen(before.X + 90, before.Y + 50));
        window.MouseMove(Screen(before.X + 120, before.Y + 90));
        window.MouseUp(Screen(before.X + 120, before.Y + 90), MouseButton.Left);
        Render();
        Check(trim.IsSelected && Math.Abs(trim.X - before.X - 60) < 1 && Math.Abs(trim.Y - before.Y - 80) < 1, $"dragging a node by its header moves it ({trim.X - before.X:0},{trim.Y - before.Y:0})");
        vm.Canvas.AlignGuides = true;

        // --- Keyboard: Ctrl+Z undoes the move as one step.
        window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
        Render();
        Check(Math.Abs(trim.X - before.X) < 1 && Math.Abs(trim.Y - before.Y) < 1, "Ctrl+Z undoes the whole drag");

        // --- Inspector shows the selected node's settings and help.
        vm.Canvas.Select(trim);
        Render();
        var textBlocks = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Check(textBlocks.Contains("Trim Clip"), "inspector shows the selected node's name");
        Check(textBlocks.Any(t => t.Contains("part of a clip")), "inspector shows the node's quick explanation");
        Check(textBlocks.Contains("Start"), "inspector lists its settings");

        // --- Selecting nodes must never change their settings (a spurious text-box commit once wiped defaults).
        var undoBefore = vm.Canvas.UndoName;
        vm.Canvas.Select(export); Render();
        vm.Canvas.Select(input); Render();
        vm.Canvas.Select(export); Render();
        var quality = vm.Canvas.Catalog.Settings(export.Node).Int("quality");
        Check(quality == 20, $"export quality default survives selection changes (is {quality})");
        Check(vm.Canvas.Catalog.Settings(export.Node).String("audioBitrate") == "192k", "audio bitrate default survives selection changes");
        Check(vm.Canvas.UndoName == undoBefore, "selecting nodes adds no undo steps");

        // --- Typing into a settings box and pressing Enter commits exactly that edit.
        var qualityBox = window.GetVisualDescendants().OfType<TextBox>().First(t => t.DataContext is SettingViewModel { Id: "quality" } && t.IsVisible);
        Check(qualityBox.Text == "20", $"quality box shows the default ({qualityBox.Text})");
        qualityBox.Focus(); Render();
        qualityBox.Text = "30";
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Render();
        Check(vm.Canvas.Catalog.Settings(export.Node).Int("quality") == 30, "Enter in a settings box commits the typed value");
        qualityBox.Focus(); qualityBox.Text = "abc";
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Render();
        Check(vm.Canvas.Catalog.Settings(export.Node).Int("quality") == 30, "an invalid value is refused and the old one kept");
        vm.Canvas.Undo(); Render();
        Check(vm.Canvas.Catalog.Settings(export.Node).Int("quality") == 20, "Ctrl+Z-style undo restores the default");
        Shot(window, Path.Combine(shots, "05-inspector.png"));
        vm.Canvas.Select(trim);
        // --- Rubber band, then Delete via the keyboard.
        window.MouseDown(Screen(-30, 0), MouseButton.Left);
        window.MouseMove(Screen(1000, 400));
        window.MouseUp(Screen(1000, 400), MouseButton.Left);
        Render();
        Check(vm.Canvas.SelectedNodes.Count == 3, "dragging on empty space box-selects every node it covers");
        vm.Canvas.Select(export);
        window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        Render();
        Check(vm.Canvas.Nodes.Count == 2, "Delete removes the selected node");
        window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
        Render();
        Check(vm.Canvas.Nodes.Count == 3, "Ctrl+Z brings it back");

        // --- Right-click a line offers a menu; its "Delete connection" entry deletes it.
        var line = vm.Canvas.Connections[0];
        var mid = Screen((line.X1 + line.X2) / 2, (line.Y1 + line.Y2) / 2);
        window.MouseDown(mid, MouseButton.Right); window.MouseUp(mid, MouseButton.Right);
        Render();
        Check(canvas.LastMenu.Any(m => m.Header == "Delete connection") && canvas.LastMenu.Any(m => m.Header == "Add reroute point here"), "right-clicking a line offers delete and reroute entries");
        canvas.LastMenu.First(m => m.Header == "Delete connection").Invoke!();
        canvas.ContextMenu?.Close();
        Render();
        Check(vm.Canvas.Connections.Count == 1, "the menu's Delete connection removes the line");
        window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
        Render();

        // --- Wheel zoom keeps the point under the cursor fixed.
        var anchor = Screen(300, 100);
        var anchorCanvasBefore = ToCanvas(canvas, window, anchor);
        window.MouseWheel(anchor, new Vector(0, 3));
        Render();
        var anchorCanvasAfter = ToCanvas(canvas, window, anchor);
        Check(Scale(canvas) > 1.2 && Math.Abs(anchorCanvasBefore.X - anchorCanvasAfter.X) < 0.5, $"mouse wheel zooms around the cursor (scale {Scale(canvas):0.00})");
        window.MouseWheel(anchor, new Vector(0, -3)); Render();

        // --- Problems appear in the list and on the node.
        Check(vm.Canvas.Issues.Count > 0, "problems list is populated (input path is empty)");
        Shot(window, Path.Combine(shots, "04-working.png"));

        // --- The screenshot is not blank.
        var frame = window.CaptureRenderedFrame();
        Check(frame is not null && DistinctColours(frame) > 25, "rendered frame has real content");

        Console.WriteLine($"\nWindow tests: {_passed} passed, {_failed} failed. Screenshots in {shots}");
        window.CloseWithoutAsking();
        return _failed;
    }

    // ---- helpers

    private static void Render()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Shot(Window window, string path)
    {
        Render();
        window.CaptureRenderedFrame()?.Save(path);
    }

    private static void PlaceNode(MainViewModel vm, string typeId, double x, double y)
    {
        var node = vm.Canvas.Nodes.First(n => n.TypeId == typeId);
        vm.Canvas.Editor.MoveNodes(new[] { node.Id }, x - node.X, y - node.Y);
    }

    private static double Scale(NodeCanvas c) => c.Scale;
    private static Vector Offset(NodeCanvas c) => c.Offset;

    private static Point ToCanvas(NodeCanvas c, Window w, Point windowPoint)
    {
        var local = w.TranslatePoint(windowPoint, c)!.Value;
        return new Point((local.X - Offset(c).X) / Scale(c), (local.Y - Offset(c).Y) / Scale(c));
    }

    private static int DistinctColours(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms);
        var bytes = ms.ToArray();
        return bytes.Distinct().Count();
    }
}
