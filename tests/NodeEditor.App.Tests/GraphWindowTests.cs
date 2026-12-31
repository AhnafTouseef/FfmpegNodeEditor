using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Graph;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>Curve, frequency band and channel grid editors on nodes, and the big editor with the picture beside the curve.</summary>
internal static class GraphWindowTests
{
    private static int _failed, _passed;

    private static void Check(bool ok, string what)
    {
        if (ok) { _passed++; Console.WriteLine($"  PASS  {what}"); }
        else { _failed++; Console.WriteLine($"  FAIL  {what}"); }
    }

    private static void Render() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
    private static T Find<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().First(x => x.Name == name);
    private static void Shot(Window w, string path) { Render(); w.CaptureRenderedFrame()?.Save(path); }
    private static string Setting(CanvasViewModel c, NodeViewModel n, string id) => Convert.ToString(c.Workflow.Nodes.First(x => x.Id == n.Id).Settings.GetValueOrDefault(id), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    private static void Click(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    public static int RunAll(string shots)
    {
        _passed = _failed = 0;
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show(); Render();
        var vm = (MainViewModel)window.DataContext!;
        var canvas = window.GetVisualDescendants().OfType<NodeCanvas>().First();
        var layer = window.GetVisualDescendants().OfType<NodeControlsLayer>().First();
        var c = vm.Canvas;
        c.Mode = WorkflowMode.Local; Render();

        Console.WriteLine("Graph editors");
        var src = c.AddNode("source.testpattern", 0, 40)!; var curves = c.AddNode("video.fx.color", 420, 40)!;
        void Link(NodeViewModel a, string from, NodeViewModel b, string to) { var p = a.Outputs.First(x => x.Id == from); c.BeginConnection(p, p.X, p.Y); c.CompleteConnection(b.Inputs.First(x => x.Id == to)); }
        Link(src, "frames", curves, "frames");
        c.Editor.SetSetting(curves.Id, "filter", "curves"); Render(); canvas.ZoomToFit(); Render();
        var master = "curves.master";

        Check(curves.Graph == GraphKind.Curve && curves.HasGraph, "choosing Curves gives the node a curve graph");
        var body = layer.BodyOf(curves)!;
        var graph = body.Curve;
        Check(graph is not null && graph.Bounds.Height > 150, "the graph is in the node body");
        if (graph is null) return 1;
        Shot(window, Path.Combine(shots, "70-curve-node.png"));

        Point Pt(CurveGraph g, double x, double y)
        {
            var m = typeof(CurveGraph).GetMethod("ToScreen", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var p = (Point)m.Invoke(g, new object[] { (x, y) })!;
            return g.TranslatePoint(p, window)!.Value;
        }
        // click on the curve to add a point, drag it
        var undo = c.Editor.UndoCount;
        var start = Pt(graph, 0.5, 0.5); var end = Pt(graph, 0.5, 0.7);
        window.MouseMove(start); Render();
        window.MouseDown(start, MouseButton.Left); window.MouseMove(new Point(start.X, (start.Y + end.Y) / 2)); window.MouseMove(end); Render();
        var live = Setting(c, curves, master);
        window.MouseUp(end, MouseButton.Left); Render();
        var written = Setting(c, curves, master);
        Check(written.Split(' ').Length == 3 && written.Contains("0.5/0.7") && live == written, $"clicking the curve adds a point and dragging it bends it ({written})");
        Check(c.Editor.UndoCount == undo + 1, $"the whole drag is one undo step ({c.Editor.UndoCount - undo})");
        // double-click removes
        var dot = Pt(graph, 0.5, 0.7);
        window.MouseDown(dot, MouseButton.Left); window.MouseUp(dot, MouseButton.Left); window.MouseDown(dot, MouseButton.Left); window.MouseUp(dot, MouseButton.Left); Render();
        Check(Setting(c, curves, master) == "", $"double-clicking a point removes it again ({Setting(c, curves, master)})");
        // channel tab
        var tabBlue = graph.TranslatePoint(new Point(8 + 3 * 30 + 12, 12), window)!.Value;
        window.MouseDown(tabBlue, MouseButton.Left); window.MouseUp(tabBlue, MouseButton.Left); Render();
        Check(graph.Channel == 3, "the B tab picks the blue curve");
        var s1 = Pt(graph, 0.0, 0.0); var s2 = Pt(graph, 0.0, 0.2);
        window.MouseDown(s1, MouseButton.Left); window.MouseMove(s2); window.MouseUp(s2, MouseButton.Left); Render();
        Check(Setting(c, curves, "curves.blue").StartsWith("0/0.2") && Setting(c, curves, master) == "", $"dragging the first point lifts the blue only ({Setting(c, curves, "curves.blue")})");
        graph.Channel = 0;
        c.ResetCurves(curves); Render();

        // ---- the big editor: picture left, curve right
        for (var i = 0; i < 20; i++) { Thread.Sleep(50); Render(); }
        var depth = c.Editor.UndoCount;
        window.OpenGraphEditor(curves); Render();
        var editor = window.GraphEditor;
        Check(editor is not null && editor.Curve is not null && editor.Picture is not null, "the big editor opens with a curve and a picture");
        if (editor is null) return 1;
        for (var i = 0; i < 100 && !(editor.Picture!.HasAfter && editor.Picture.HasBefore); i++) { Thread.Sleep(150); Render(); }
        Check(editor.Picture!.HasAfter && editor.Picture.HasBefore, "it shows the picture before and after");
        var pic = editor.Picture.TranslatePoint(new Point(0, 0), editor)!.Value; var cur = editor.Curve!.TranslatePoint(new Point(0, 0), editor)!.Value;
        Check(pic.X < cur.X && !editor.GraphIsLeft, $"by default the picture is on the left and the curve on the right ({pic.X:0} < {cur.X:0})");
        Shot(editor, Path.Combine(shots, "71-curve-editor.png"));

        var big = editor.Curve;
        var before = editor.Picture.HasAfter;
        var g0 = Pt2(big, editor, 0.0, 0.0); var g1 = Pt2(big, editor, 0.0, 0.5);
        editor.MouseDown(g0, MouseButton.Left); editor.MouseMove(g1); editor.MouseUp(g1, MouseButton.Left); Render();
        Check(Setting(c, curves, master).StartsWith("0/0.5"), $"dragging in the big graph edits the node ({Setting(c, curves, master)})");
        // the picture after follows
        var pngBefore = curves.OutFrame?.Png;
        var changed = false;
        for (var i = 0; i < 120 && !changed; i++) { Thread.Sleep(100); Render(); changed = curves.OutFrame is { Phase: FramePhase.Ready, Png: { } p } && pngBefore is not null && !p.AsSpan().SequenceEqual(pngBefore); }
        Check(changed, "the picture on the left follows the curve");
        Shot(editor, Path.Combine(shots, "72-curve-editor-dragged.png"));
        Check(c.Editor.UndoCount == depth, "nothing is on the undo stack until OK (one group is open)");
        Click(Find<Button>(editor, "CancelButton")); Render();
        Check(window.GraphEditor is null && Setting(c, curves, master) == "" && c.Editor.UndoCount == depth, "Cancel puts the curve back");
        Check(curves.OutFrame is null, "closing the editor drops the extra picture");

        window.OpenGraphEditor(curves); Render();
        var e2 = window.GraphEditor!;
        e2.Curve!.Channel = 1;
        var h0 = Pt2(e2.Curve, e2, 1.0, 1.0); var h1 = Pt2(e2.Curve, e2, 1.0, 0.8);
        e2.MouseDown(h0, MouseButton.Left); e2.MouseMove(h1); e2.MouseUp(h1, MouseButton.Left); Render();
        Click(Find<Button>(e2, "OkButton")); Render();
        Check(window.GraphEditor is null && c.Editor.UndoCount == depth + 1 && Setting(c, curves, "curves.red").EndsWith("1/0.8"), "OK keeps it as one undo step");
        c.Undo(); Render();
        Check(Setting(c, curves, "curves.red") == "", "one undo takes it back");

        // ---- the setting swaps the sides
        vm.Settings.GraphOnLeft = true;
        window.OpenGraphEditor(curves); Render();
        var e3 = window.GraphEditor!;
        var pic3 = e3.Picture!.TranslatePoint(new Point(0, 0), e3)!.Value; var cur3 = e3.Curve!.TranslatePoint(new Point(0, 0), e3)!.Value;
        Check(e3.GraphIsLeft && cur3.X < pic3.X, "with the setting on, the curve is on the left and the picture on the right");
        Shot(e3, Path.Combine(shots, "73-curve-editor-swapped.png"));
        e3.Finish(false); Render();
        vm.Settings.GraphOnLeft = false;
        var dialog = new SettingsWindow(vm.SettingsPanel); dialog.Show(); Render();
        var swap = dialog.FindControl<CheckBox>("GraphOnLeftBox")!;
        Check(swap.IsChecked == false, "Settings has the 'graph on the left' checkbox, off by default");
        swap.IsChecked = true; Render();
        Check(vm.Settings.GraphOnLeft, "ticking it stores the choice");
        swap.IsChecked = false; Render(); dialog.Close();
        Check(!vm.Settings.GraphOnLeft, "unticking it brings the default back");

        // ---- equalizer band
        var eqNode = c.AddNode("audio.fx.eq", 1000, 40)!;
        var tone = c.AddNode("source.tone", 700, 40)!;
        Link(tone, "samples", eqNode, "samples");
        c.Editor.SetSetting(eqNode.Id, "filter", "equalizer"); Render(); canvas.ZoomToFit(); Render();
        var eq = layer.BodyOf(eqNode)?.Eq;
        Check(eqNode.Graph == GraphKind.Eq && eq is not null, "an Equalizer node shows its frequency graph");
        if (eq is not null)
        {
            Shot(window, Path.Combine(shots, "74-eq-node.png"));
            var hx = Hz(eq, window, 1000, 0);
            window.MouseMove(hx); Render();
            var to = Hz(eq, window, 4000, 9);
            window.MouseDown(hx, MouseButton.Left); window.MouseMove(new Point((hx.X + to.X) / 2, (hx.Y + to.Y) / 2)); window.MouseMove(to); window.MouseUp(to, MouseButton.Left); Render();
            var f = double.Parse(Setting(c, eqNode, "equalizer.frequency"), System.Globalization.CultureInfo.InvariantCulture);
            var gdb = double.Parse(Setting(c, eqNode, "equalizer.gain"), System.Globalization.CultureInfo.InvariantCulture);
            Check(Math.Abs(f - 4000) < 400 && Math.Abs(gdb - 9) < 2, $"dragging the dot sets frequency and gain ({f:0} Hz, {gdb:0.0} dB)");
            var q0 = eq.State!.Q;
            window.MouseWheel(to, new Vector(0, 3)); Render();
            Check(eq.State!.Q > q0 * 1.3, $"the wheel narrows the band ({q0:0.##} → {eq.State!.Q:0.##})");
            window.OpenGraphEditor(eqNode); Render();
            var ee = window.GraphEditor!;
            Check(ee.Kind == GraphKind.Eq && Find<TextBox>(ee, "FreqBox").Text is { Length: > 0 }, "double-clicking opens the big band editor with the numbers");
            var fb = Find<TextBox>(ee, "FreqBox"); fb.Text = "500"; fb.Focus(); Render();
            ee.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Render();
            Check(Setting(c, eqNode, "equalizer.frequency") == "500", "a typed frequency moves the band");
            Shot(ee, Path.Combine(shots, "75-eq-editor.png"));
            ee.Finish(false); Render();
            Check(Setting(c, eqNode, "equalizer.frequency") != "500", "Cancel puts the band back");
        }

        // ---- channel grid
        var panNode = c.AddNode("audio.fx.chan", 1000, 700)!;
        Link(tone, "samples", panNode, "samples");
        c.Editor.SetSetting(panNode.Id, "filter", "pan"); Render(); canvas.ZoomToFit(); Render();
        var grid = layer.BodyOf(panNode)?.Channels;
        Check(panNode.Graph == GraphKind.Matrix && grid is not null, "a Channel Remix node shows its grid");
        if (grid is not null)
        {
            Render();
            Check(grid.State is { Enabled: true, Matrix: { Outputs: 2 } }, $"the grid reads the default text ({grid.State?.Note})");
            var pan = "pan.args";
            Check(Setting(c, panNode, pan) == "stereo|c0=c0|c1=c1", "the default is the straight two-channel remix");
            var gm = typeof(ChannelGrid);
            Point Cell(int r, int col)
            {
                var gr = (Rect)gm.GetField("_grid", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(grid)!;
                var cell = (double)gm.GetField("_cell", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(grid)!;
                return grid.TranslatePoint(new Point(gr.X + (col + 0.5) * cell, gr.Y + (r + 0.5) * cell), window)!.Value;
            }
            undo = c.Editor.UndoCount;
            var click = Cell(1, 0);
            window.MouseDown(click, MouseButton.Left); window.MouseUp(click, MouseButton.Left); Render();
            Check(Setting(c, panNode, pan) == "stereo|c0=c0|c1=c0+c1", $"clicking a cell switches that input on for the output ({Setting(c, panNode, pan)})");
            click = Cell(1, 1);
            window.MouseDown(click, MouseButton.Left); window.MouseUp(click, MouseButton.Left); Render();
            Check(Setting(c, panNode, pan) == "stereo|c0=c0|c1=c0", $"and clicking again switches it off ({Setting(c, panNode, pan)})");
            Check(c.Editor.UndoCount == undo + 2, "each click is one undo step");
            window.MouseMove(Cell(0, 1)); Render(); for (var i = 0; i < 3; i++) { window.MouseWheel(Cell(0, 1), new Vector(0, 1)); Render(); }
            Check(Setting(c, panNode, pan).StartsWith("stereo|c0=c0+0.3*c1") , $"the wheel over a cell sets a level ({Setting(c, panNode, pan)})");
            Shot(window, Path.Combine(shots, "76-channel-grid.png"));
            var swapRect = (Rect)typeof(ChannelGrid).GetMethod("Button", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(grid, new object[] { 1 })!;
            var sw = grid.TranslatePoint(swapRect.Center, window)!.Value;
            window.MouseDown(sw, MouseButton.Left); window.MouseUp(sw, MouseButton.Left); Render();
            Check(Setting(c, panNode, pan) == "stereo|c0=c1|c1=c0", $"the Swap button writes the swap ({Setting(c, panNode, pan)})");
        }
        Console.WriteLine($"Graph window tests: {_passed} passed, {_failed} failed");
        window.CloseWithoutAsking();
        return _failed == 0 ? 0 : 1;
    }

    private static Point Pt2(CurveGraph g, Window w, double x, double y)
    {
        var m = typeof(CurveGraph).GetMethod("ToScreen", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return g.TranslatePoint((Point)m.Invoke(g, new object[] { (x, y) })!, w)!.Value;
    }

    private static Point Hz(EqGraph g, Window w, double hz, double db)
    {
        var x = (double)typeof(EqGraph).GetMethod("XOf", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, new object[] { hz })!;
        var y = (double)typeof(EqGraph).GetMethod("YOf", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, new object[] { db })!;
        return g.TranslatePoint(new Point(x, y), w)!.Value;
    }
}
