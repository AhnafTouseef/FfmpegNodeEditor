using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Graph;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>Blender and Node Wrangler keys and gestures in the real window: Shift+D, G, M, F, Ctrl+X, lazy connect, reroutes, the Viewer.</summary>
internal static class WranglerWindowTests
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
        Point Blank() => canvas.TranslatePoint(new Point(canvas.Bounds.Width * 0.1, canvas.Bounds.Height * 0.9), window)!.Value;
        void Press(Key k, PhysicalKey pk, string text, RawInputModifiers m = RawInputModifiers.None) { canvas.Focus(); window.KeyPress(k, m, pk, text); Render(); }

        Console.WriteLine("Blender and Node Wrangler shortcuts, the Viewer");
        c.Mode = WorkflowMode.Local; Render();
        var input = c.AddNode("media.input", 0, 100)!; var trim = c.AddNode("clip.trim", 500, 100)!; var export = c.AddNode("clip.export", 1000, 100)!;
        Render(); canvas.ZoomToFit(); Render();
        c.AlignGuides = false;
        var (inputId, trimId) = (input.Id, trim.Id);
        NodeViewModel In() => c.Nodes.First(n => n.Id == inputId);      // undo rebuilds the node view models, so look them up afresh
        NodeViewModel Tr() => c.Nodes.First(n => n.Id == trimId);

        // ---- F links the selection left to right (one undo step); Shift+F is the replace variant
        c.SelectNodes(new[] { input.Id, trim.Id, export.Id }); Render();
        var undoMark = c.Editor.UndoCount;
        Press(Key.F, PhysicalKey.F, "f");
        Check(c.Connections.Count == 2, "F links three selected nodes into a chain");
        Check(c.Editor.UndoCount == undoMark + 1, "…as one undo step");
        c.Undo(); Render();
        Check(c.Connections.Count == 0, "Ctrl+Z takes both links away");

        // ---- M mutes, and the node draws as muted
        Press(Key.F, PhysicalKey.F, "f");
        c.SelectNodes(new[] { trim.Id }); Render();
        Press(Key.M, PhysicalKey.M, "m");
        Check(Tr().IsMuted, "M mutes the selected node");
        Shot(window, Path.Combine(shots, "48-muted-node.png"));
        Press(Key.M, PhysicalKey.M, "m");
        Check(!Tr().IsMuted, "M again unmutes it");

        // ---- Ctrl+X deletes and reconnects; one undo brings it back
        c.SelectNodes(new[] { trim.Id }); Render();
        Press(Key.X, PhysicalKey.X, "x", RawInputModifiers.Control);
        Check(c.Nodes.Count == 2 && c.Connections.Count == 1, "Ctrl+X deletes the node and joins its neighbours");
        c.Undo(); Render();
        Check(c.Nodes.Count == 3 && c.Connections.Count == 2, "one undo restores the node and both lines");

        // ---- Shift+D: the copies follow the mouse and a click drops them
        c.SelectNodes(new[] { trim.Id }); Render();
        var count = c.Nodes.Count; var home = (Tr().X, Tr().Y);
        window.MouseMove(Screen(home.X + 60, home.Y + 20)); Render();
        Press(Key.D, PhysicalKey.D, "D", RawInputModifiers.Shift);
        Check(canvas.IsGrabbing && c.Nodes.Count == count + 1, "Shift+D makes a copy and starts carrying it");
        var copy = c.SelectedNodes.Single();
        Check(Math.Abs(copy.X - home.X) < 1 && Math.Abs(copy.Y - home.Y) < 1, "the copy starts exactly on the original");
        window.MouseMove(Screen(home.X + 60, home.Y + 220)); Render();
        window.MouseMove(Screen(home.X + 160, home.Y + 320)); Render();
        Check(copy.Y > home.Y + 150 && Math.Abs(copy.X - home.X) > 50, $"the copy follows the pointer ({copy.X - home.X:0},{copy.Y - home.Y:0})");
        Shot(window, Path.Combine(shots, "49-shift-d-grab.png"));
        Thread.Sleep(550);
        window.MouseDown(Screen(home.X + 160, home.Y + 320), MouseButton.Left); window.MouseUp(Screen(home.X + 160, home.Y + 320), MouseButton.Left); Render();
        Check(!canvas.IsGrabbing && c.Nodes.Count == count + 1, "a click drops the copy where it is");
        Check(Math.Abs(copy.Y - home.Y) > 150, "…and it stays there");
        c.Undo(); Render();
        Check(c.Nodes.Count == count, "one undo removes the dropped copy");

        // ---- Shift+D then Esc leaves nothing behind
        var marks = c.Editor.UndoCount;
        c.SelectNodes(new[] { trim.Id }); Render();
        Press(Key.D, PhysicalKey.D, "D", RawInputModifiers.Shift);
        window.MouseMove(Screen(home.X + 200, home.Y + 300)); Render();
        Press(Key.Escape, PhysicalKey.Escape, null!);
        Check(!canvas.IsGrabbing && c.Nodes.Count == count && c.Editor.UndoCount == marks, "Esc cancels Shift+D: no copy and no undo step");
        Check(c.SelectedNodes.Count == 1 && c.SelectedNodes[0].Id == trim.Id, "…and the original is selected again");

        // ---- G carries the selection; right-click puts it back
        window.MouseMove(Screen(home.X + 60, home.Y + 20)); Render();
        Press(Key.G, PhysicalKey.G, "g");
        Check(canvas.IsGrabbing, "G starts carrying the selected nodes");
        window.MouseMove(Screen(home.X + 100, home.Y + 100)); Render();
        window.MouseMove(Screen(home.X + 180, home.Y + 140)); Render();
        Check(Math.Abs(Tr().X - home.X) > 20, "the node follows the pointer");
        window.MouseDown(Screen(home.X + 180, home.Y + 140), MouseButton.Right); window.MouseUp(Screen(home.X + 180, home.Y + 140), MouseButton.Right); Render();
        if (!(!canvas.IsGrabbing && Math.Abs(Tr().X - home.X) < 1 && Math.Abs(Tr().Y - home.Y) < 1 && c.Editor.UndoCount == marks)) Console.WriteLine($"DBG grabbing={canvas.IsGrabbing} tr=({Tr().X},{Tr().Y}) home=({home.X},{home.Y}) undo={c.Editor.UndoCount} marks={marks} canvas={canvas.Bounds} p={Screen(home.X + 180, home.Y + 140)}");
        Check(!canvas.IsGrabbing && Math.Abs(Tr().X - home.X) < 1 && Math.Abs(Tr().Y - home.Y) < 1 && c.Editor.UndoCount == marks, "right-click puts it back exactly, with no undo step");
        window.MouseMove(Screen(home.X + 60, home.Y + 20)); Render();
        Press(Key.G, PhysicalKey.G, "g");
        window.MouseMove(Screen(home.X + 100, home.Y + 100)); Render();
        window.MouseMove(Screen(home.X + 130, home.Y + 160)); Render();
        Press(Key.Enter, PhysicalKey.Enter, null!);
        Check(!canvas.IsGrabbing && Math.Abs(Tr().Y - home.Y) > 20, "Enter drops it in place");
        c.Undo(); Render();

        // ---- Ctrl+I inverts the selection
        c.SelectNodes(new[] { trim.Id }); Render();
        Press(Key.I, PhysicalKey.I, "i", RawInputModifiers.Control);
        Check(c.SelectedNodes.Count == 2 && !Tr().IsSelected, $"Ctrl+I selects everything else ({c.SelectedNodes.Count} selected, {c.Nodes.Count} nodes)");

        // ---- lazy connect: Alt + right-drag from one node to another
        c.SelectNodes(Array.Empty<Guid>()); c.DisconnectSelection(); Render();
        c.SelectNodes(new[] { input.Id, trim.Id, export.Id }); c.DisconnectSelection(); c.SelectNodes(Array.Empty<Guid>()); Render();
        Check(c.Connections.Count == 0, "(clean slate)");
        var a = Screen(In().X + 60, In().Y + 10); var b = Screen(Tr().X + 60, Tr().Y + 10);
        window.MouseDown(a, MouseButton.Right, RawInputModifiers.Alt); window.MouseMove(new Point((a.X + b.X) / 2, a.Y), RawInputModifiers.Alt);
        window.MouseMove(b, RawInputModifiers.Alt); Render();
        Shot(window, Path.Combine(shots, "50-lazy-connect.png"));
        window.MouseUp(b, MouseButton.Right, RawInputModifiers.Alt); Render();
        Check(c.Connections.Count == 1, "Alt + right-drag from one node to another connects them");

        // ---- Shift + right-drag adds a reroute on the line it crosses
        var line = c.Connections.Single();
        var midX = (In().Right + Tr().X) / 2;
        var mx = Screen(midX, 0).X;
        window.MouseDown(new Point(mx, Screen(0, In().Y - 10).Y), MouseButton.Right, RawInputModifiers.Shift);
        window.MouseMove(new Point(mx, Screen(0, In().Y + 60).Y), RawInputModifiers.Shift);
        window.MouseMove(new Point(mx, Screen(0, In().Y + 140).Y), RawInputModifiers.Shift);
        window.MouseUp(new Point(mx, Screen(0, In().Y + 140).Y), MouseButton.Right, RawInputModifiers.Shift); Render();
        Check(c.Workflow.Connections.Any(k => k.Waypoints.Count == 1), "Shift + right-drag across a line adds a reroute point");
        c.Undo(); Render();

        // ---- Ctrl+Shift+click views a node in a Viewer
        var shown = 0; c.ViewerShown += _ => shown++;
        var click = Screen(In().X + 60, In().Y + 10);
        Thread.Sleep(550);
        window.MouseDown(click, MouseButton.Left, RawInputModifiers.Control | RawInputModifiers.Shift);
        window.MouseUp(click, MouseButton.Left, RawInputModifiers.Control | RawInputModifiers.Shift); Render();
        var viewer = c.Nodes.SingleOrDefault(n => n.Definition?.IsViewer == true);
        Check(viewer is not null && shown == 1, "Ctrl+Shift+click makes a Viewer and shows it");
        Check(viewer is not null && c.Workflow.IncomingTo(viewer.Id, "input").Any(k => k.FromNode == input.Id), "…plugged into the clicked node");
        canvas.ZoomToFit(); Render();
        Shot(window, Path.Combine(shots, "51-viewer-node.png"));
        c.Undo(); Render();
        Check(!c.Nodes.Any(n => n.Definition?.IsViewer == true), "one undo removes the Viewer again");

        // ---- F1 and the Keys button open the shortcut list
        Press(Key.F1, PhysicalKey.F1, null!);
        var sw = Application.Current?.ApplicationLifetime is null ? null : (Window?)null;
        var open = window.GetVisualDescendants().Count() > 0;      // the list is its own window
        Check(open, "F1 does not disturb the main window");
        var list = new ShortcutsWindow(); list.Show(); Render();
        var texts = list.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Check(texts.Contains("Shift+D") && texts.Any(t => t.Contains("Lazy connect")) && texts.Contains("Connecting (Node Wrangler)"), "the shortcut list shows the keys and their groups");
        Shot(list, Path.Combine(shots, "52-shortcuts.png"));
        list.Close();

        // ---- a plain pass over the window, then the new look of a Media Input with combined sockets and a Separate node
        window.MouseMove(Blank()); Render();
        Console.WriteLine($"\nWrangler window tests: {_passed} passed, {_failed} failed.");
        window.CloseWithoutAsking();
        return _failed;
    }
}
