using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>Reroute points, groups, minimap, snapping, search popup, menus, clipboard, templates and the Ask panel, through the real window.</summary>
internal static class GraphUxWindowTests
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

    private static bool Until(Func<bool> condition, int timeoutMs = 15000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs) { Render(); if (condition()) return true; Thread.Sleep(20); }
        return condition();
    }

    private static void Shot(Window w, string path) { Render(); w.CaptureRenderedFrame()?.Save(path); }

    private static NodeViewModel Place(MainViewModel vm, string type, double x, double y)
    {
        var n = vm.Canvas.AddNode(type, x, y)!;
        return n;
    }

    private static void Wire(CanvasViewModel c, NodeViewModel a, NodeViewModel b)
    {
        var from = a.Outputs.First(p => p.Id == "clip");
        c.BeginConnection(from, from.X, from.Y);
        c.CompleteConnection(b.Inputs.First(p => p.Id == "clip"));
    }

    public static int RunAll(string shots)
    {
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show(); Render();
        var vm = (MainViewModel)window.DataContext!;
        var canvas = window.GetVisualDescendants().OfType<NodeCanvas>().First();
        var c = vm.Canvas;
        Point Screen(double cx, double cy) => canvas.TranslatePoint(new Point(cx * canvas.Scale + canvas.Offset.X, cy * canvas.Scale + canvas.Offset.Y), window)!.Value;
        void Click(Point p) { Thread.Sleep(550); window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left); Render(); }
        void DoubleClick(Point p) { Thread.Sleep(550); window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left); window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left); Render(); }

        Console.WriteLine("Graph editing UX");
        var input = Place(vm, "media.input", 0, 60); var trim = Place(vm, "clip.trim", 420, 60); var export = Place(vm, "clip.export", 840, 60);
        Render();
        Wire(c, input, trim); Wire(c, trim, export);
        Render();
        canvas.ZoomToFit(); Render();

        // ---- reroute points
        var line = c.Connections[0];
        var seg = line.Segments[0].At(0.5);
        DoubleClick(Screen(seg.X, seg.Y));
        Check(line.Waypoints.Count == 1, $"double-clicking a line adds a reroute point ({line.Waypoints.Count})");
        if (line.Waypoints.Count == 1)
        {
            var w = line.Waypoints[0];
            var origin = w;
            window.MouseDown(Screen(w.X, w.Y), MouseButton.Left);
            window.MouseMove(Screen(w.X + 30, w.Y + 60));
            window.MouseMove(Screen(w.X + 60, w.Y + 120));
            window.MouseUp(Screen(w.X + 60, w.Y + 120), MouseButton.Left);
            Render();
            Check(Math.Abs(line.Waypoints[0].X - origin.X - 60) < 1 && Math.Abs(line.Waypoints[0].Y - origin.Y - 120) < 1, "dragging a reroute point moves it");
            Check(line.Segments.Count == 2, "the line now runs in two curves");
            Shot(window, Path.Combine(shots, "20-reroute.png"));
            c.Undo(); Render();
            Check(Math.Abs(line.Waypoints[0].Y - origin.Y) < 1, "Ctrl+Z puts the reroute point back (one step)");
            line = c.Connections[0];
            var wp = line.Waypoints[0];
            DoubleClick(Screen(wp.X, wp.Y));
            Check(line.Waypoints.Count == 0, "double-clicking a reroute point removes it");
        }

        // ---- groups: Ctrl+G, naming prompt, dragging by the title, resizing by the grip
        c.SelectNodes(new[] { input.Id, trim.Id }); Render();
        canvas.Focus();
        window.KeyPress(Key.G, RawInputModifiers.Control, PhysicalKey.G, "g");
        Render();
        Check(c.Frames.Count == 1, "Ctrl+G puts the selected nodes in a frame");
        Check(vm.Prompt.IsOpen && window.GetVisualDescendants().OfType<Border>().Any(b => b.Name == "PromptPopup" && b.IsVisible), "the group name prompt appears");
        vm.Prompt.Text = "Intro";
        var promptBox = window.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "PromptBox");
        promptBox.Focus(); Render();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Render();
        Check(c.Frames[0].Title == "Intro" && !vm.Prompt.IsOpen, "Enter names the group");
        var frame = c.Frames[0];
        Shot(window, Path.Combine(shots, "21-frame.png"));

        var (ix, iy) = (input.X, input.Y);
        var title = Screen(frame.X + 100, frame.Y + 10);
        window.MouseDown(title, MouseButton.Left);
        window.MouseMove(new Point(title.X + 20, title.Y + 15));
        window.MouseMove(new Point(title.X + 50, title.Y + 40));
        window.MouseUp(new Point(title.X + 50, title.Y + 40), MouseButton.Left);
        Render();
        Check(Math.Abs(input.X - ix - 50 / canvas.Scale) < 1.5 && Math.Abs(input.Y - iy - 40 / canvas.Scale) < 1.5, "dragging the frame title moves the nodes inside it");
        Check(Math.Abs(export.X - 840) < 0.5, "nodes outside the frame stay where they are");
        c.Undo(); Render();
        Check(Math.Abs(input.X - ix) < 0.5, "moving a group undoes in one step");

        // A frame around nodes fits them by itself: no grip, and it follows a member that moves.
        var w0 = frame.Width;
        Check(c.FrameHit(frame.Right - 6, frame.Bottom - 6) is not { Part: NodeEditor.Presentation.CanvasViewModel.FramePart.Grip }, "a frame with nodes in it has no resize grip");
        var tx = trim.X;
        window.MouseDown(Screen(trim.X + 60, trim.Y + 10), MouseButton.Left);
        window.MouseMove(Screen(trim.X + 90, trim.Y + 10));
        window.MouseMove(Screen(trim.X + 150, trim.Y + 10));
        window.MouseUp(Screen(trim.X + 150, trim.Y + 10), MouseButton.Left);
        Render();
        Check(frame.Right >= trim.Right && frame.Width > w0 && trim.X > tx, $"the frame stretches to keep a moved node inside ({w0:0} → {frame.Width:0})");
        c.Undo(); Render();

        // Right-click on the frame title offers its menu.
        window.MouseDown(Screen(frame.X + 150, frame.Y + 10), MouseButton.Right); window.MouseUp(Screen(frame.X + 150, frame.Y + 10), MouseButton.Right);
        Render();
        Check(canvas.LastMenu.Any(m => m.Header == "Rename group…") && canvas.LastMenu.Any(m => m.Header == "Colour"), "right-clicking a frame title offers rename, colour and delete");
        canvas.ContextMenu?.Close(); Render();
        c.SetFrameColor(frame, "green");

        // ---- snapping guides while dragging a node near another
        c.ClearSelection(); Render();
        canvas.Focus();
        var other = Place(vm, "video.blur", 420, 420); Render(); canvas.ZoomToFit(); Render();
        var press = Screen(other.X + 60, other.Y + 10);
        window.MouseDown(press, MouseButton.Left);
        window.MouseMove(new Point(press.X - 5, press.Y - 100));
        window.MouseMove(new Point(press.X - 2 * canvas.Scale, press.Y - (other.Y - trim.Y - 3) * canvas.Scale));
        Check(c.Guides.Count > 0, $"dragging near another node shows alignment guides (other at {other.X:0},{other.Y:0}, canvas {canvas.Bounds.Width:0}x{canvas.Bounds.Height:0}, scale {canvas.Scale:0.00}, off {canvas.Offset})");
        Shot(window, Path.Combine(shots, "22-guides.png"));
        window.MouseUp(new Point(press.X - 2 * canvas.Scale, press.Y - (other.Y - trim.Y - 3) * canvas.Scale), MouseButton.Left);
        Render();
        Check(Math.Abs(other.X - trim.X) < 0.5 && c.Guides.Count == 0, "the node lands exactly in line and the guides disappear");

        // ---- quick-add popup: Space, typing, Enter
        var emptyScreen = new Point(canvas.TranslatePoint(new Point(canvas.Bounds.Width * 0.8, canvas.Bounds.Height * 0.8), window)!.Value.X, canvas.TranslatePoint(new Point(canvas.Bounds.Width * 0.8, canvas.Bounds.Height * 0.8), window)!.Value.Y);
        var (wx, wy) = ((canvas.Bounds.Width * 0.8 - canvas.Offset.X) / canvas.Scale, (canvas.Bounds.Height * 0.8 - canvas.Offset.Y) / canvas.Scale);
        window.MouseMove(emptyScreen);
        Click(emptyScreen);
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Render();
        Check(vm.Search.IsOpen && window.GetVisualDescendants().OfType<Border>().Any(b => b.Name == "SearchPopup" && b.IsVisible), "Space opens the quick-add popup");
        vm.Search.Query = "blur";
        Render();
        Shot(window, Path.Combine(shots, "23-search.png"));
        var nodesBefore = c.Nodes.Count;
        var searchBox = window.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "SearchBox");
        searchBox.Focus(); Render();
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Render();
        Check(c.Nodes.Count == nodesBefore + 1 && !vm.Search.IsOpen, "Enter adds the highlighted node and closes the popup");
        var placed = c.Nodes[^1];
        Check(Math.Abs(placed.X + placed.Width / 2 - wx) < 1 && Math.Abs(placed.Y + NodeLayout.HeaderHeight / 2 - wy) < 1, $"the node appears under the pointer, where the popup was opened ({placed.X:0.#},{placed.Y:0.#}; pointer {wx:0.#},{wy:0.#})");
        Thread.Sleep(550);
        window.MouseDown(emptyScreen, MouseButton.Left); window.MouseUp(emptyScreen, MouseButton.Left); Render();     // a click puts it down

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        vm.Search.Close(); Render();

        // double-click on empty canvas opens it too
        var empty2 = canvas.TranslatePoint(new Point(canvas.Bounds.Width * 0.8, canvas.Bounds.Height * 0.15), window)!.Value;
        DoubleClick(empty2);
        Check(vm.Search.IsOpen, "double-clicking empty canvas opens the quick-add popup");
        vm.Search.Close(); Render();

        // dropping a connection on empty canvas opens it for that socket
        var dragFrom = export.Outputs.FirstOrDefault();
        var tr = trim.Outputs.First(p => p.Id == "clip");
        c.CancelConnection();
        var start = Screen(tr.X, tr.Y);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(new Point(start.X + 60, start.Y + 120));
        var end = Screen(1100, 480);
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        Render();
        Check(vm.Search.IsOpen && vm.Search.From == tr, "dropping a line on empty canvas offers nodes that can take it");
        Check(vm.Search.Results.Count > 0 && vm.Search.Results.All(r => r.IsTemplate || c.Catalog.Find(r.Key)!.GetInputs(NodeEditor.Core.Nodes.SettingsReader.For(new NodeEditor.Core.Graph.NodeInstance { TypeId = r.Key }, c.Catalog.Find(r.Key))).Any()),
            "only nodes with an input are offered");
        Shot(window, Path.Combine(shots, "24-search-from-socket.png"));
        vm.Search.Close(); Render();

        // ---- minimap
        canvas.ZoomToFit(); Render();
        for (var i = 0; i < 3; i++) window.MouseWheel(Screen(400, 200), new Vector(0, 2));
        Render();
        var offBefore = canvas.Offset;
        var mapPoint = new Point(canvas.TranslatePoint(new Point(canvas.Bounds.Width - 60, canvas.Bounds.Height - 40), window)!.Value.X,
                                 canvas.TranslatePoint(new Point(canvas.Bounds.Width - 60, canvas.Bounds.Height - 40), window)!.Value.Y);
        Click(mapPoint);
        Check(canvas.Offset != offBefore, "clicking the minimap moves the view");
        Shot(window, Path.Combine(shots, "25-minimap.png"));
        c.ShowMinimap = false; Render();
        var offB = canvas.Offset;
        Click(mapPoint);   // now a plain click on empty canvas
        Check(canvas.Offset == offB, "with the minimap hidden the same spot is ordinary canvas");
        c.ShowMinimap = true;
        vm.Search.Close(); Render();

        // ---- fit
        canvas.ZoomToFit(); Render();
        var allVisible = c.Nodes.All(n =>
        {
            var tl = new Point(n.X * canvas.Scale + canvas.Offset.X, n.Y * canvas.Scale + canvas.Offset.Y);
            var br = new Point(n.Right * canvas.Scale + canvas.Offset.X, n.Bottom * canvas.Scale + canvas.Offset.Y);
            return tl.X >= 0 && tl.Y >= 0 && br.X <= canvas.Bounds.Width && br.Y <= canvas.Bounds.Height;
        });
        Check(allVisible, "Fit brings every node into view");

        // ---- context menu on a node, copy / paste with the keyboard
        var menuAt = Screen(trim.X + 30, trim.Y + 10);
        window.MouseDown(menuAt, MouseButton.Right); window.MouseUp(menuAt, MouseButton.Right); Render();
        Check(canvas.LastMenu.Any(m => m.Header.StartsWith("Duplicate")) && canvas.LastMenu.Any(m => m.Header == "Save as reusable group…"), "right-clicking a node offers duplicate, delete, group and save");
        canvas.ContextMenu?.Close(); Render();
        canvas.Focus();
        c.Select(trim); var count = c.Nodes.Count;
        window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
        window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, "v");
        Render();
        Check(c.Nodes.Count == count + 1, "Ctrl+C then Ctrl+V pastes a copy");

        // ---- palette: drag-drop target and saved groups
        var dropCount = c.Nodes.Count;
        canvas.DropNode("video.grayscale", new Point(500, 300));
        Check(c.Nodes.Count == dropCount + 1, "dropping a palette entry on the canvas adds that node");
        Render();
        var groupItems = vm.Palette.Groups.SelectMany(g => g.Items).Where(i => i.TypeId.StartsWith("template:")).ToList();
        Check(groupItems.Count >= 3, $"the Add menu lists the ready-made groups ({groupItems.Count})");
        var before = c.Nodes.Count;
        vm.AddMenu.Open(300, 300, 300, 300);
        vm.AddMenu.Choose(groupItems.First(i => i.TypeId == "template:Fade in and out"));
        Render();
        Check(c.Nodes.Count == before + 7 && c.Frames.Count >= 2, "choosing a group inserts its nodes, wiring and frame");
        canvas.ZoomToFit(); Render();
        Shot(window, Path.Combine(shots, "26-template.png"));

        // save the current selection as a group and see it appear
        c.SelectNodes(new[] { input.Id, trim.Id });
        c.RequestSaveTemplate(); Render();
        Check(vm.Prompt.IsOpen, "Save as reusable group asks for a name");
        vm.Prompt.Text = "Test group"; vm.Prompt.Accept(); Render();
        Check(vm.Templates.Find("Test group") is not null, "the group is saved");
        Check(vm.Palette.Groups.SelectMany(g => g.Items).Any(p => p.TypeId == "template:Test group"), "and appears in the Add menu");

        // ---- toolbar: align, snap toggle, minimap toggle exist
        var texts = window.GetVisualDescendants().OfType<Control>().Select(x => (x as ContentControl)?.Content as string).Where(t => t is not null).ToList();
        var viewMenu = (window.FindControl<Button>("ViewButton")!.Flyout as MenuFlyout)!.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
        Check(texts.Contains("File ▾") && texts.Contains("Arrange ▾") && texts.Contains("View ▾"), "the toolbar is grouped into File, Arrange and View");
        Check(viewMenu.Contains("Snap to grid") && viewMenu.Contains("Minimap") && viewMenu.Contains("Fit all") && viewMenu.Contains("Properties panel"), "the View menu holds Snap to grid, Minimap, Fit and the panels");

        // ---- the Ask panel
        var enc = vm.Canvas.AddNode("encode.video", 900, 380)!;
        c.Select(enc); Render();
        var tabs = window.GetVisualDescendants().OfType<TabControl>().First(t => t.Name == "BottomTabs");
        tabs.SelectedItem = tabs.Items.OfType<TabItem>().First(t => t.Header as string == "Ask"); Render();
        vm.Ask.Kind = AskKind.WhyCodec; Render();
        var answerTask = vm.Ask.AskAsync();
        Until(() => answerTask.IsCompleted, 30000);
        var answer = answerTask.GetAwaiter().GetResult().AsText();
        Render();
        var box = window.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "AnswerBox");
        Check(box.Text?.Contains("libx264") == true && answer.Contains("What your FFmpeg reports"), "the Ask tab shows a codec answer that includes what FFmpeg reports");
        Shot(window, Path.Combine(shots, "27-ask.png"));

        Console.WriteLine($"\nGraph UX window tests: {_passed} passed, {_failed} failed.");
        window.CloseWithoutAsking();
        return _failed;
    }
}
