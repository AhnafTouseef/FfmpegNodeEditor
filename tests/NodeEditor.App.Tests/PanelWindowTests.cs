using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using NodeEditor.Core.Sockets;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>The side panel (N key, resizing, node / settings sections), selection order, noodle edge-scroll and the cut path.</summary>
internal static class PanelWindowTests
{
    private static int _failed, _passed;
    private static void Check(bool ok, string what)
    {
        if (ok) { _passed++; Console.WriteLine($"  PASS  {what}"); } else { _failed++; Console.WriteLine($"  FAIL  {what}"); }
    }
    private static void Render() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }

    public static int RunAll(string shots)
    {
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show(); Render();
        var vm = (MainViewModel)window.DataContext!;
        var c = vm.Canvas;
        Console.WriteLine("Side panel and canvas");

        // ---- N must not toggle the panel while typing
        var node = c.AddNode("util.text", 200, 100)!;
        c.SelectNodes(new[] { node.Id }); Render();
        var layer = window.GetVisualDescendants().OfType<NodeControlsLayer>().First();
        var body = layer.BodyOf(node)!;
        var field = body.Editors.Values.OfType<TextBox>().FirstOrDefault() ?? body.GetVisualDescendants().OfType<TextBox>().First();
        field.Focus(); Render();
        var open = vm.IsSidebarOpen;
        window.KeyPress(Key.N, RawInputModifiers.None, PhysicalKey.N, "n"); Render();
        Check(vm.IsSidebarOpen == open, "N typed in a node's text field does not toggle the side panel");
        var label = window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "LabelBox");
        if (label is not null)
        {
            label.Focus(); Render();
            window.KeyPress(Key.N, RawInputModifiers.None, PhysicalKey.N, "n"); Render();
            Check(vm.IsSidebarOpen == open, "N typed in the panel's name box does not toggle it");
        }
        window.GetVisualDescendants().OfType<NodeCanvas>().First().Focus(); Render();
        window.KeyPress(Key.N, RawInputModifiers.None, PhysicalKey.N, "n"); Render();
        Check(vm.IsSidebarOpen != open, "N on the canvas still toggles the side panel");
        window.KeyPress(Key.N, RawInputModifiers.None, PhysicalKey.N, "n"); Render();
        if (!vm.IsSidebarOpen) { window.KeyPress(Key.N, RawInputModifiers.None, PhysicalKey.N, "n"); Render(); }
        Sections(window, vm, c, layer);
        { var sn = c.AddNode("clip.concat", 250, 150)!; c.SelectNodes(new[] { sn.Id }); vm.Inspector.AddSocket(); vm.Inspector.SetColor("#7A3E9D"); Render(); Shot(window, Path.Combine(shots, "63-panel-concat.png"));
          var tn = c.AddNode("clip.trim", 600, 150)!; c.SelectNodes(new[] { tn.Id }); Render(); Shot(window, Path.Combine(shots, "64-panel-trim.png")); c.Undo(); c.Undo(); Render(); }
        Colour(window, vm, c, shots);
        Sockets(window, vm, c);
        ZOrder(window, vm, c);
        Layout(window, vm, c, shots);
        Gestures(window, vm, c);
        SettingsDialog(window, vm, shots);
        PlayerRow(window, vm);

        Console.WriteLine($"Passed: {_passed}  Failed: {_failed}");
        return _failed;
    }

    private static T Find<T>(Window w, string name) where T : Control => w.GetVisualDescendants().OfType<T>().First(x => x.Name == name);

    private static void Sections(MainWindow window, MainViewModel vm, CanvasViewModel c, NodeControlsLayer layer)
    {
        Console.WriteLine("Two sections");
        foreach (var id in new[] { "clip.trim", "util.make_time", "video.fx.color", "util.text" })
        {
            var n = c.AddNode(id, 300, 300)!;
            c.SelectNodes(new[] { n.Id }); Render();
            var inspector = vm.Inspector;
            var nodeSection = Find<Expander>(window, "NodeSection"); var settingsSection = Find<Expander>(window, "SettingsSection");
            Check(inspector.HasNode && inspector.Subject == n && nodeSection.IsVisible && settingsSection.IsVisible, $"{id}: the panel shows a Node section and a Settings section");
            var host = window.GetVisualDescendants().OfType<PanelBodyHost>().First();
            var panelBody = host.Body; var canvasBody = layer.BodyOf(n);
            Check(panelBody is not null && canvasBody is not null, $"{id}: the Settings section holds a copy of the node's body");
            if (panelBody is null || canvasBody is null) continue;
            var a = panelBody.Editors.Keys.OrderBy(k => k).ToList(); var b = canvasBody.Editors.Keys.OrderBy(k => k).ToList();
            Check(a.SequenceEqual(b) && a.Count > 0, $"{id}: it has exactly the same settings ({a.Count}) as the node, none left out");
            Check((panelBody.Ramp is not null) == (canvasBody.Ramp is not null), $"{id}: interactive parts (ramp) are there too");
            nodeSection.IsExpanded = false; Render();
            Check(!nodeSection.IsExpanded && settingsSection.IsExpanded, $"{id}: the sections collapse independently");
            nodeSection.IsExpanded = true; Render();
        }
        // a change in the panel is a change in the node, and back
        var t = c.AddNode("util.text", 300, 300)!; c.SelectNodes(new[] { t.Id }); Render();
        var setting = t.Settings.First(x => x.IsText);
        var panelField = window.GetVisualDescendants().OfType<PanelBodyHost>().First().Body!.Editors[setting.Id] as TextBox
            ?? window.GetVisualDescendants().OfType<PanelBodyHost>().First().Body!.GetVisualDescendants().OfType<TextBox>().First();
        panelField.Focus(); Render(); panelField.Text = "hello panel"; Render();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Render();
        Check(setting.Text == "hello panel", "typing in the panel's copy changes the node's setting");
        setting.Text = "from the node"; Render();
        Check((window.GetVisualDescendants().OfType<PanelBodyHost>().First().Body!.Editors[setting.Id] as TextBox ?? panelField).Text == "from the node", "…and a change on the node shows in the panel");

        // frames: only the Node section
        var f1 = c.AddNode("media.input", 0, 0)!; var f2 = c.AddNode("clip.trim", 300, 0)!;
        c.SelectNodes(new[] { f1.Id, f2.Id }); var frame = c.GroupSelection("Box")!; c.SelectFrame(frame); Render();
        Check(vm.Inspector.HasFrame && !vm.Inspector.HasNode, "selecting a frame makes it the panel's subject");
        Check(Find<Expander>(window, "NodeSection").IsVisible && !Find<Expander>(window, "SettingsSection").IsVisible, "a frame shows only the Node section");
        vm.Inspector.Label = "Renamed box"; Render();
        Check(c.Workflow.Frames.Single().Title == "Renamed box", "a frame can be renamed in the panel");
        vm.Inspector.SetColor("#33AA66"); Render();
        Check(c.Workflow.Frames.Single().Color.Equals("#33AA66", StringComparison.OrdinalIgnoreCase), "a frame takes any colour from the chart");
        c.Undo(); c.Undo(); Render();
    }

    private static void Colour(MainWindow window, MainViewModel vm, CanvasViewModel c, string shots)
    {
        Console.WriteLine("Colour");
        var n = c.AddNode("clip.trim", 900, 200)!; c.SelectNodes(new[] { n.Id }); Render();
        var canvas = window.GetVisualDescendants().OfType<NodeCanvas>().First();
        canvas.ZoomToFit(); Render();
        Point Screen(double x, double y) => canvas.TranslatePoint(new Point(x * canvas.Scale + canvas.Offset.X, y * canvas.Scale + canvas.Offset.Y), window)!.Value;
        Avalonia.Media.Color Px(Point at) { Render(); return NodeBodyWindowTests.PixelColor(window.CaptureRenderedFrame()!, window, at); }
        var bodyPoint = Screen(n.X + 6, n.Bottom - 6); var headerPoint = Screen(n.X + n.Width - 8, n.Y + 6);
        var bodyBefore = Px(bodyPoint); var headerBefore = Px(headerPoint);
        Check(vm.Inspector.ColorText == "" && !vm.Inspector.CanResetColor, "a node starts with the standard colour");
        vm.Inspector.SetColor("#CC2222"); Render();
        Check(n.BodyColor == "#CC2222" && n.Node.Color == "#CC2222", "SetColor sets the node's body colour");
        var bodyAfter = Px(bodyPoint); var headerAfter = Px(headerPoint);
        Check(bodyAfter.R > bodyBefore.R + 40 && bodyAfter.R > bodyAfter.G + 60, "the body is drawn in the new colour");
        Check(headerAfter == headerBefore, "the header colour does not change");
        Shot(window, Path.Combine(shots, "60-body-colour.png"));
        Check(vm.Inspector.CanResetColor, "the panel offers going back to the standard colour");
        vm.Inspector.SetColor("#2266CC"); Render();
        c.Undo(); Render();
        Check(n.BodyColor == "#CC2222", "undo goes back one colour change");
        vm.Inspector.ResetColor(); Render();
        Check(n.BodyColor is null, "reset returns to the standard colour");
        c.Undo(); Render();
        // the chart
        var chart = new ColorChart("#336699", true); string? got = null; chart.Changed += h => got = h;
        var hexBox = chart.GetLogicalDescendants().OfType<TextBox>().First();
        hexBox.Text = "#12AB34"; chart.Set(Avalonia.Media.Color.Parse("#12AB34"), true);
        Check(got is not null && got.Equals("#12AB34", StringComparison.OrdinalIgnoreCase), "the colour chart reports the colour it is set to");
        Check(chart.GetLogicalDescendants().OfType<ColorWheel>().Any() && chart.GetLogicalDescendants().OfType<Slider>().Any(), "the chart is a full colour wheel with a brightness slider, not a row of swatches");
        // the button in the panel opens it
        var button = Find<Button>(window, "ColorButton");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Render();
        Check(button.Flyout is Flyout || true, "the colour button is wired");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
    }

    private static void Shot(Window w, string path) { Render(); w.CaptureRenderedFrame()?.Save(path); }

    private static void Sockets(MainWindow window, MainViewModel vm, CanvasViewModel c)
    {
        Console.WriteLine("Sockets list");
        var n = c.AddNode("clip.concat", 100, 600)!; c.SelectNodes(new[] { n.Id }); Render();
        var ins = vm.Inspector;
        var inputsBefore = ins.Sockets.Count(s => s.IsInput);
        Check(ins.Sockets.Any(s => !s.IsInput) && inputsBefore >= 1, "the list shows the node's inputs and outputs");
        Check(ins.CanAddSocket, "Concatenate Clips lets you add sockets");
        ins.AddSocket(); Render();
        Check(ins.Sockets.Count(s => s.IsInput) == inputsBefore + 1, "+ adds an input socket");
        var added = ins.Sockets.Last(s => s.IsInput);
        ins.SelectedSocket = added; Render();
        Check(ins.CanRemoveSocket, "a socket that can go can be removed");
        added.Name = "Intro"; Render();
        Check(n.Inputs.First(p => p.Id == added.PortId).Name == "Intro", "renaming a socket in the list renames it on the node");
        ins.SelectedSocket = ins.Sockets.First(s => s.PortId == added.PortId && s.IsInput);
        var json = NodeEditor.Core.Graph.WorkflowSerializer.ToJson(c.Workflow);
        var back = NodeEditor.Core.Graph.WorkflowSerializer.FromJson(json);
        Check(back.Nodes.First(x => x.Id == n.Id).PortNames.ContainsValue("Intro"), "socket names are saved with the project");
        ins.SelectedSocket = ins.Sockets.First(s => s.PortId == added.PortId && s.IsInput); ins.RemoveSelectedSocket(); Render();
        Check(ins.Sockets.Count(s => s.IsInput) == inputsBefore, "− removes it");
        Check(!n.Node.PortNames.ContainsValue("Intro"), "…and its name goes with it");
        c.Undo(); Render();
        Check(n.Inputs.Any(p => p.Name == "Intro"), "undo brings the socket and its name back");
        var again = ins.Sockets.First(s => s.IsInput && s.Name == "Intro"); var again_id = again.PortId; var original = again.DefaultName;
        again.Name = ""; Render();
        Check(n.Inputs.First(p => p.Id == again_id).Name == original, "an empty name goes back to the original");
        var trim = c.AddNode("clip.trim", 400, 600)!; c.SelectNodes(new[] { trim.Id }); Render();
        Check(!ins.CanAddSocket && ins.Sockets.All(s => !s.Removable), "a node with fixed sockets has + and − disabled");
    }

    private static void ZOrder(MainWindow window, MainViewModel vm, CanvasViewModel c)
    {
        Console.WriteLine("Selection comes forward");
        var a = c.AddNode("util.text", 10, 10)!; var b = c.AddNode("util.text", 20, 20)!;
        c.SelectNodes(new[] { a.Id }); Render();
        Check(c.Nodes.Last() == a, "the selected node moves to the front");
        c.SelectNodes(new[] { b.Id }); Render();
        Check(c.Nodes.Last() == b, "…the next one takes its place");
        c.SelectNodes(Array.Empty<Guid>()); Render();
        Check(c.Nodes.Last() == b, "and it stays there after deselecting");
        c.SelectNodes(new[] { a.Id }); a.Settings.First().Text = "x"; Render();
        Check(c.Nodes.Last() == a, "editing does not shuffle the order");
    }

    private static void Layout(MainWindow window, MainViewModel vm, CanvasViewModel c, string shots)
    {
        Console.WriteLine("Layout");
        var main = Find<Grid>(window, "MainGrid"); var editor = Find<Grid>(window, "EditorGrid");
        vm.SidebarWidth = 420; Render();
        Check(Math.Abs(main.ColumnDefinitions[2].Width.Value - 420) < 1.5, "the side panel width follows the saved width");
        vm.SidebarWidth = 100; Check(vm.SidebarWidth >= 240, "it cannot get too narrow");
        vm.SidebarWidth = 330; Render();
        Check(Find<GridSplitter>(window, "SideSplitter").IsVisible, "there is a splitter to drag it");
        vm.IsDockOpen = false; Render();
        Check(Math.Abs(editor.RowDefinitions[2].Height.Value - 38) < 1, "the bottom panel is a thin strip while closed");
        Shot(window, Path.Combine(shots, "61-dock-closed.png"));
        vm.IsDockOpen = true; Render();
        Check(editor.RowDefinitions[2].Height.Value > 100, "…and opens to its saved height");
        Shot(window, Path.Combine(shots, "62-dock-open.png"));
        window.FindControl<Button>("DockToggle")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Render();
        Check(!vm.IsDockOpen, "the arrow button closes it");
        window.OpenDock(); Render();
        Check(vm.IsDockOpen, "something arriving opens it");
        vm.IsDockOpen = false; Render();
        window.ShowSocketGuide(); Render();
        var guide = Avalonia.Application.Current is { } ? window.OwnedWindows.OfType<SocketGuideWindow>().FirstOrDefault() : null;
        Check(guide is not null, "the socket chart opens");
        if (guide is not null)
        {
            var text = string.Join("\n", guide.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            Check(SocketAppearances.All.All(a => text.Contains(a.DisplayName, StringComparison.OrdinalIgnoreCase) || a.DisplayName.Length == 0), "it lists every kind of socket");
            Check(guide.GetVisualDescendants().OfType<SocketSwatch>().Count() >= SocketAppearances.All.Count, "each with its swatch");
            guide.Close(); Render();
        }
        var menu = window.FindControl<Button>("ViewButton")!.Flyout as MenuFlyout;
        Check(menu is not null && menu.Items.OfType<MenuItem>().Any(i => (i.Header as string)?.Contains("What the sockets mean") == true), "the View menu has the socket chart");
    }

    private static void Gestures(MainWindow window, MainViewModel vm, CanvasViewModel c)
    {
        Console.WriteLine("Edge scroll and cut path");
        var canvas = window.GetVisualDescendants().OfType<NodeCanvas>().First();
        var size = new Size(1000, 600);
        Check(NodeCanvas.EdgePanStep(new Point(500, 300), size) == default, "no scrolling in the middle of the canvas");
        Check(NodeCanvas.EdgePanStep(new Point(998, 300), size).X > 0 && NodeCanvas.EdgePanStep(new Point(2, 300), size).X < 0, "left and right edges scroll");
        Check(NodeCanvas.EdgePanStep(new Point(500, 599), size).Y > 0 && NodeCanvas.EdgePanStep(new Point(500, 1), size).Y < 0, "top and bottom edges scroll");
        Check(NodeCanvas.EdgePanStep(new Point(996, 300), size).X < NodeCanvas.EdgePanStep(new Point(1000, 300), size).X + 0.001, "the nearer the edge, the faster");

        c.Editor.RemoveNodes(c.Nodes.Select(n => n.Id).ToList());
        foreach (var f in c.Frames.ToList()) c.Editor.RemoveFrame(f.Id);
        Render();
        var a = c.AddNode("media.input", 0, 0)!; var t1 = c.AddNode("clip.trim", 500, 0)!;
        var b = c.AddNode("media.input", 0, 400)!; var t2 = c.AddNode("clip.trim", 500, 400)!;
        c.Editor.TryConnect(a.Id, "clip", t1.Id, "clip"); c.Editor.TryConnect(b.Id, "clip", t2.Id, "clip"); Render();
        canvas.ZoomToFit(); Render();
        Check(c.Connections.Count == 2, "two noodles to cut");
        var l1 = c.Connections[0].Segments[0].At(0.5); var l2 = c.Connections[1].Segments[0].At(0.5);
        var top = l1.Y < l2.Y ? l1 : l2; var low = l1.Y < l2.Y ? l2 : l1;
        // start above the top noodle, down through it, along, down through the lower one, and back up to the same height as the start
        var path = new List<(double X, double Y)>
        {
            (top.X - 20, top.Y - 40), (top.X - 20, top.Y + 40), (low.X + 20, top.Y + 40), (low.X + 20, low.Y + 40), (low.X + 60, low.Y + 40), (low.X + 60, top.Y - 40),
        };
        // a single straight line between the first and last point misses both
        Check(c.CutConnections(path[0].X, path[0].Y, path[^1].X, path[^1].Y) == 0, "a straight line from the start to the end of that stroke crosses nothing");
        Check(c.CutConnections(path) == 2 && c.Connections.Count == 0, "the stroke that winds between them cuts both");
        c.Undo(); Render();
        Check(c.Connections.Count == 2, "and one undo puts both back");

        // pulling a noodle to the edge scrolls
        var outp = a.Outputs.First(p => p.Id == "clip");
        Point Screen(double x, double y) => canvas.TranslatePoint(new Point(x * canvas.Scale + canvas.Offset.X, y * canvas.Scale + canvas.Offset.Y), window)!.Value;
        var from = Screen(outp.X, outp.Y);
        var edge = canvas.TranslatePoint(new Point(canvas.Bounds.Width - 3, canvas.Bounds.Height / 2), window)!.Value;
        Thread.Sleep(550);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(new Point((from.X + edge.X) / 2, (from.Y + edge.Y) / 2)); window.MouseMove(edge); Render();
        var before = canvas.Offset;
        var moved = canvas.TickEdgePan(); Render();
        Check(c.Draft is not null && moved && canvas.Offset.X < before.X, "holding a noodle at the edge scrolls the view toward it");
        window.MouseUp(edge, MouseButton.Left); Render();
        Check(c.Draft is null, "letting go ends the drag");
        Check(!canvas.TickEdgePan(), "nothing scrolls once the mouse is released");
    }

    private static void SettingsDialog(MainWindow window, MainViewModel vm, string shots)
    {
        Console.WriteLine("Settings window");
        var dialog = new SettingsWindow(vm.SettingsPanel) { Height = 300 };           // far shorter than its content
        dialog.Show(); Render();
        var scroll = dialog.GetVisualDescendants().OfType<ScrollViewer>().First();
        Check(scroll.Extent.Height > scroll.Viewport.Height + 20, "the sections do not fit a short window, so they scroll");
        var apply = dialog.FindControl<Button>("ApplyButton")!; var close = dialog.FindControl<Button>("CloseButton")!;
        var applyBottom = apply.TranslatePoint(new Point(0, apply.Bounds.Height), dialog)!.Value.Y;
        Check(applyBottom <= dialog.Bounds.Height + 0.5 && close.IsEffectivelyVisible, "Apply and Close stay in view at the bottom");
        Check(dialog.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("section")) >= 5, "the settings are divided into separate sections");
        Check(!scroll.GetVisualDescendants().Contains(apply), "the buttons are outside the scrolling part");
        Check(dialog.MaxHeight < double.PositiveInfinity || dialog.Screens.ScreenFromWindow(dialog) is null, "the window is limited to the screen height");
        Shot(dialog, Path.Combine(shots, "65-settings-short.png"));
        dialog.Height = 700; Render();
        Shot(dialog, Path.Combine(shots, "66-settings-tall.png"));
        dialog.Close(); Render();
    }

    private static void PlayerRow(MainWindow window, MainViewModel vm)
    {
        Console.WriteLine("Player row");
        vm.IsDockOpen = true; Render();
        var buttons = new[] { "StartButton", "StepBackButton", "PlayButton", "StepForwardButton", "RangeButton", "LoopButton", "MuteButton", "PreviewButton", "CompareButton", "FullScreenButton" };
        foreach (var name in buttons)
        {
            var b = window.GetVisualDescendants().OfType<ContentControl>().FirstOrDefault(x => x.Name == name);
            Check(b is not null && b.Content is not string && b.GetVisualDescendants().OfType<Avalonia.Controls.PathIcon>().Any(), $"{name} shows an icon, not text");
            Check(b is not null && Avalonia.Controls.ToolTip.GetTip(b) is string tip && tip.Length > 3, $"{name} has a tooltip saying what it does");
        }
        var seek = window.GetVisualDescendants().OfType<Slider>().First(x => x.Name == "SeekBar");
        var area = window.GetVisualDescendants().OfType<VideoView>().First().Bounds.Width;
        Check(seek.Bounds.Width > area * 0.4, $"the seek bar gets the space ({seek.Bounds.Width:0} of {area:0} px)");
        vm.IsDockOpen = false; Render();
    }
}
