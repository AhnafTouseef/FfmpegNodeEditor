using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Graph;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>A node from the Add menu follows the cursor, dropping a node on a line inserts it, and clicking a socket carries the line (Houdini style).</summary>
internal static class PlacementWindowTests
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

    private static void Shot(Window w, string path) { Render(); w.CaptureRenderedFrame()?.Save(path); }

    public static int RunAll(string shots)
    {
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show(); Render();
        var vm = (MainViewModel)window.DataContext!;
        var canvas = window.GetVisualDescendants().OfType<NodeCanvas>().First();
        var c = vm.Canvas;
        Point Screen(double cx, double cy) => canvas.TranslatePoint(new Point(cx * canvas.Scale + canvas.Offset.X, cy * canvas.Scale + canvas.Offset.Y), window)!.Value;
        void Click(Point at, MouseButton b = MouseButton.Left)
        {
            Thread.Sleep(550);                                           // quicker clicks count as double-clicks
            window.MouseDown(at, b); window.MouseUp(at, b); Render();
        }
        NodeViewModel Node(Guid id) => c.Nodes.First(n => n.Id == id);
        PortViewModel Out(Guid id, string port) => Node(id).Outputs.First(p => p.Id == port);
        PortViewModel In(Guid id, string port) => Node(id).Inputs.First(p => p.Id == port);

        Console.WriteLine("Placing nodes, dropping them on lines, click-to-carry connections");
        c.Mode = WorkflowMode.Local; c.AlignGuides = false; Render();
        var input = c.AddNode("media.input", 0, 100)!.Id;
        var export = c.AddNode("clip.export", 900, 100)!.Id;
        c.Editor.TryConnect(input, "clip", export, "clip"); Render();
        canvas.ZoomToFit(); Render();
        var trimItem = vm.Palette.Groups.SelectMany(g => g.Items).First(p => p.TypeId == "clip.trim");

        // ---- a node chosen from the Add menu appears under the cursor and follows it
        window.MouseMove(Screen(300, 420)); Render();
        vm.AddMenu.Open(300, 420, 300, 420);
        vm.AddMenu.Choose(trimItem); Render();
        var placed = c.SelectedNodes.SingleOrDefault();
        Check(canvas.IsGrabbing && placed is not null && placed.TypeId == "clip.trim", "choosing a node from the Add menu starts carrying it");
        Check(placed is not null && Math.Abs(placed.X + placed.Width / 2 - 300) < 1.5 && Math.Abs(placed.Y + NodeLayout.HeaderHeight / 2 - 420) < 1.5, "the node is centred under the cursor");
        window.MouseMove(Screen(420, 440)); Render();
        window.MouseMove(Screen(520, 460)); Render();
        Check(placed is not null && Math.Abs(placed.X + placed.Width / 2 - 520) < 1.5 && Math.Abs(placed.Y + NodeLayout.HeaderHeight / 2 - 460) < 1.5, "it follows the cursor");
        Check(c.InsertTarget is null, "away from any line nothing is highlighted for insertion");

        // ---- over the line: the line lights up; a click inserts the node into it
        var mid = c.Connections.Single().Segments[0].At(0.5);
        window.MouseMove(Screen(mid.Item1, mid.Item2 - 10)); Render();
        window.MouseMove(Screen(mid.Item1 + 2, mid.Item2 - 8)); Render();
        Check(c.InsertTarget is not null, "carrying the node over the line highlights the line");
        Shot(window, Path.Combine(shots, "53-insert-highlight.png"));
        Click(Screen(mid.Item1 + 2, mid.Item2 - 8));
        Check(!canvas.IsGrabbing && c.Nodes.Count == 3, "a click puts the node down");
        var trim = c.Nodes.First(n => n.TypeId == "clip.trim").Id;
        Check(c.Workflow.IncomingTo(trim, "clip").Any(k => k.FromNode == input) && c.Workflow.IncomingTo(export, "clip").Any(k => k.FromNode == trim) && c.Connections.Count == 2,
            "dropped on the line, the node is connected on both sides (input → Trim → Export)");
        Shot(window, Path.Combine(shots, "54-inserted.png"));
        c.Undo(); Render();
        Check(c.Nodes.Count == 2 && c.Connections.Count == 1 && c.Workflow.IncomingTo(export, "clip").Any(k => k.FromNode == input), "one undo removes the node and restores the original line");

        // ---- Esc while carrying removes the node again
        var marks = c.Editor.UndoCount;
        window.MouseMove(Screen(300, 420)); Render();
        vm.AddMenu.Open(300, 420, 300, 420); vm.AddMenu.Choose(trimItem); Render();
        Check(canvas.IsGrabbing && c.Nodes.Count == 3, "(carrying a new node)");
        canvas.Focus(); window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        Check(!canvas.IsGrabbing && c.Nodes.Count == 2 && c.Editor.UndoCount == marks, "Esc cancels: the node is gone and no undo step is left");

        // ---- an existing node dragged over a line is inserted too, only when it has no connections of its own
        var loose = c.AddNode("clip.trim", 450, 400)!.Id; Render();
        canvas.ZoomToFit(); Render();
        var from = Screen(Node(loose).X + 40, Node(loose).Y + 10);
        var mid2 = c.Connections.Single().Segments[0].At(0.5);
        Thread.Sleep(550);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(new Point(from.X, from.Y - 60)); window.MouseMove(Screen(mid2.Item1 + 20, mid2.Item2 - 5)); Render();
        window.MouseMove(Screen(mid2.Item1 + 22, mid2.Item2 - 4)); Render();
        Check(c.InsertTarget is not null, "dragging an unconnected node over a line highlights it");
        window.MouseUp(Screen(mid2.Item1 + 22, mid2.Item2 - 4), MouseButton.Left); Render();
        Check(c.Workflow.IncomingTo(loose, "clip").Any() && c.Workflow.IncomingTo(export, "clip").Any(k => k.FromNode == loose), "releasing it there inserts it");
        c.Undo(); Render();                                              // back to a loose node
        Check(!c.Workflow.IncomingTo(loose, "clip").Any(), "one undo takes the insertion back");
        c.Editor.TryConnect(input, "clip", loose, "clip"); Render();
        var link = c.Workflow.Connections.First(k => k.FromNode == input && k.ToNode == export);
        var before = c.Connections.Count;
        var spot = c.Connections.First(k => k.Id == link.Id).Segments[0].At(0.5);
        var n2 = Node(loose);
        c.SelectNodes(new[] { loose }); c.BeginMove(); c.MoveTotal(spot.Item1 - n2.X, spot.Item2 - n2.Y - 10, 0);
        Check(c.InsertTarget is null, "a node that already has connections is never inserted into a line");
        c.EndMove(); c.Undo(); Render();
        c.SelectNodes(Array.Empty<Guid>());
        c.Editor.Disconnect(c.Workflow.Connections.First(k => k.ToNode == loose).Id); Render();
        c.Editor.RemoveNodes(new[] { loose }); Render();

        // ---- click a socket: the line stays on the cursor until the next click
        var trim2 = c.AddNode("clip.trim", 450, 100)!.Id;
        c.Editor.Disconnect(c.Workflow.Connections.Single().Id); Render();
        canvas.ZoomToFit(); Render();
        window.MouseMove(Screen(0, 0)); Render();
        var o = Out(input, "clip");
        Click(Screen(o.X, o.Y));
        Check(c.Draft is not null && c.Connections.Count == 0, "clicking an output socket attaches a line to the cursor");
        window.MouseMove(Screen(o.X + 80, o.Y + 120)); Render();
        window.MouseMove(Screen(In(trim2, "clip").X - 30, In(trim2, "clip").Y + 20)); Render();
        Check(c.Draft is not null && c.Draft.CursorX > o.X + 100, "the line follows the cursor without any button held");
        Shot(window, Path.Combine(shots, "55-carried-line.png"));
        var target = In(trim2, "clip");
        window.MouseMove(Screen(target.X, target.Y)); Render();
        Check(c.Draft?.Feedback?.CanConnect == true, "over a socket that fits it says it will connect");
        Click(Screen(target.X, target.Y));
        Check(c.Draft is null && c.Connections.Count == 1, "clicking that socket connects the line");

        // click on a node body: the first fitting socket
        var o2 = Out(trim2, "clip");
        Click(Screen(o2.X, o2.Y));
        Check(c.Draft is not null, "(carrying another line)");
        var body = Node(export);
        window.MouseMove(Screen(body.X + body.Width / 2, body.Y + 60)); Render();
        Click(Screen(body.X + body.Width / 2, body.Y + 60));
        Check(c.Draft is null && c.Workflow.IncomingTo(export, "clip").Any(k => k.FromNode == trim2), "clicking a node's body joins the line to its first fitting socket");

        // a socket that cannot take the line keeps it in hand and says why
        var o3 = Out(trim2, "clip");
        Click(Screen(o3.X, o3.Y));
        window.MouseMove(Screen(o3.X + 100, o3.Y + 150)); Render();
        var other = Out(input, "clip");                                                    // another output: a line cannot end on an output
        window.MouseMove(Screen(other.X, other.Y)); Render();
        Click(Screen(other.X, other.Y));
        Check(c.Draft is not null, "a click on a socket that cannot take the line keeps the line in hand");
        canvas.Focus(); window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        Check(c.Draft is null && !canvas.IsGrabbing, "Esc lets go of a carried line");

        // right-click cancels; a connected input picked up by a click is carried and goes back on right-click
        var line = c.Connections.First(k => k.To?.Owner.Id == export);
        var exportIn = In(export, "clip");
        var count = c.Connections.Count;
        Click(Screen(exportIn.X, exportIn.Y));
        Check(c.Draft is not null && c.Connections.Count == count - 1, "clicking a connected input lifts its line onto the cursor");
        Click(Screen(exportIn.X - 100, exportIn.Y + 200), MouseButton.Right);
        Check(c.Draft is null && c.Connections.Count == count, "a right-click puts the lifted line back where it was");
        Click(Screen(exportIn.X, exportIn.Y));
        window.MouseMove(Screen(exportIn.X - 100, exportIn.Y + 200)); Render();
        Click(Screen(exportIn.X - 100, exportIn.Y + 200));
        Check(c.Draft is null && c.Connections.Count == count - 1, "a click on empty canvas lets a lifted line go (it is disconnected)");
        c.Undo(); Render();
        Check(c.Connections.Count == count, "…and one undo reconnects it");

        // dragging still works exactly as before
        var dragFrom = Out(input, "clip");
        Thread.Sleep(550);
        window.MouseDown(Screen(dragFrom.X, dragFrom.Y), MouseButton.Left);
        window.MouseMove(Screen(dragFrom.X + 60, dragFrom.Y + 60));
        window.MouseMove(Screen(In(trim2, "clip").X, In(trim2, "clip").Y)); Render();
        Check(c.Draft is not null, "(a drag is in progress)");
        window.MouseUp(Screen(In(trim2, "clip").X, In(trim2, "clip").Y), MouseButton.Left); Render();
        Check(c.Draft is null && c.Workflow.IncomingTo(trim2, "clip").Any(k => k.FromNode == input), "press, drag, release on a socket still connects");

        window.MouseMove(Screen(-400, 800)); Render();
        Console.WriteLine($"\nPlacement window tests: {_passed} passed, {_failed} failed.");
        window.CloseWithoutAsking();
        return _failed;
    }
}
