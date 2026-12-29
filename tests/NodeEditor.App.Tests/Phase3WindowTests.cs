using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>Add menu, menu dismissal, collapsing, noodle detach and cut, mode dropdown, side panel, live command and folder + name, in the real window.</summary>
internal static class Phase3WindowTests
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

    private static bool Until(Func<bool> condition, int timeoutMs = 10000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs) { Render(); if (condition()) return true; Thread.Sleep(20); }
        return condition();
    }

    private static void Shot(Window w, string path) { Render(); w.CaptureRenderedFrame()?.Save(path); }

    public static int RunAll(string shots)
    {
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show(); Render();
        var vm = (MainViewModel)window.DataContext!;
        var canvas = window.GetVisualDescendants().OfType<NodeCanvas>().First();
        var menu = window.GetVisualDescendants().OfType<AddMenuView>().First();
        var c = vm.Canvas;
        Point Screen(double cx, double cy) => canvas.TranslatePoint(new Point(cx * canvas.Scale + canvas.Offset.X, cy * canvas.Scale + canvas.Offset.Y), window)!.Value;
        Point CentreOf(Control ctl) => ctl.TranslatePoint(new Point(ctl.Bounds.Width / 2, ctl.Bounds.Height / 2), window)!.Value;
        void Pause() => Thread.Sleep(550);          // two quick clicks would count as a double-click
        void Click(Point p, MouseButton b = MouseButton.Left) { Pause(); window.MouseDown(p, b); window.MouseUp(p, b); Render(); }
        void Drag(Point from, Point to)
        {
            Pause();
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(new Point((from.X + to.X) / 2, (from.Y + to.Y) / 2));
            window.MouseMove(to);
            window.MouseUp(to, MouseButton.Left); Render();
        }
        Point Blank() => canvas.TranslatePoint(new Point(canvas.Bounds.Width * 0.1, canvas.Bounds.Height * 0.85), window)!.Value;

        Console.WriteLine("Add menu, collapsing, noodles, modes and panels");

        // ---- the window itself: no palette, a mode dropdown and an Add button at the top left of the editor
        Check(window.FindControl<Border>("PalettePanel") is null, "the left palette panel is gone");
        var modeBox = window.FindControl<ComboBox>("ModeBox")!;
        var addButton = window.FindControl<Button>("AddButton")!;
        var canvasOrigin = canvas.TranslatePoint(new Point(0, 0), window)!.Value;
        var modeOrigin = modeBox.TranslatePoint(new Point(0, 0), window)!.Value;
        Check(modeOrigin.X - canvasOrigin.X < 40 && modeOrigin.Y - canvasOrigin.Y < 40, "the mode dropdown sits at the top left of the editor area");
        Check(!window.GetVisualDescendants().OfType<CheckBox>().Any(x => x.Content as string == "Export mode"), "the Export mode checkbox is gone");
        Check(!window.GetVisualDescendants().OfType<Button>().Any(x => x.Content as string == "Show command"), "the Show command button is gone");

        // ---- Shift+A opens the group menu where the pointer is
        var at = canvas.TranslatePoint(new Point(300, 60), window)!.Value;
        window.MouseMove(at); Render();
        canvas.Focus();
        window.KeyPress(Key.A, RawInputModifiers.Shift, PhysicalKey.A, "A"); Render();
        Check(vm.AddMenu.IsOpen && menu.IsOpen && menu.IsVisible, "Shift+A opens the Add menu");
        Check(menu.GroupRows.Count == vm.Palette.Groups.Count && menu.GroupRows.Count >= 8, $"it lists the major groups ({menu.GroupRows.Count})");
        Check(!menu.ItemsPanel.IsVisible, "no node list is shown until a group is hovered");
        var gp = menu.GroupsPanel.TranslatePoint(new Point(0, 0), window)!.Value;
        Check(Math.Abs(gp.X - at.X) < 24 && Math.Abs(gp.Y - at.Y) < 24, $"the menu opens at the pointer ({gp.X - at.X:0},{gp.Y - at.Y:0} off)");

        // ---- hovering a group opens the node list to its right
        window.MouseMove(CentreOf(menu.GroupRows[1])); Render();
        Check(vm.AddMenu.ActiveGroup == 1 && menu.ItemsPanel.IsVisible, "hovering a group opens a second menu");
        var gb = menu.GroupsPanel.TranslatePoint(new Point(0, 0), window)!.Value;
        var ib = menu.ItemsPanel.TranslatePoint(new Point(0, 0), window)!.Value;
        Check(ib.X >= gb.X + menu.GroupsPanel.Bounds.Width - 4, "…to the right of the groups");
        Check(menu.ItemRows.Count == vm.Palette.Groups[1].Items.Count, $"…showing every node of that group ({menu.ItemRows.Count})");
        window.MouseMove(CentreOf(menu.GroupRows[0])); Render();
        Check(vm.AddMenu.ActiveGroup == 0 && menu.ItemRows.Count == vm.Palette.Groups[0].Items.Count, "hovering another group swaps the list");
        Shot(window, Path.Combine(shots, "50-add-menu.png"));

        // ---- clicking a node adds it
        window.MouseMove(CentreOf(menu.GroupRows[1])); Render();
        var firstItem = vm.Palette.Groups[1].Items[0];
        window.MouseMove(CentreOf(menu.ItemRows[0])); Render();
        Click(CentreOf(menu.ItemRows[0]));
        Check(!vm.AddMenu.IsOpen && !menu.IsVisible && c.Nodes.Count == 1 && c.Nodes[0].TypeId == firstItem.TypeId, "clicking a node adds it and the menu goes away");

        // ---- every way of dismissing it
        void Open() { window.MouseMove(at); canvas.Focus(); window.KeyPress(Key.A, RawInputModifiers.Shift, PhysicalKey.A, "A"); Render(); }
        Open();
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        Check(!vm.AddMenu.IsOpen && !menu.IsVisible && c.Nodes.Count == 1, "Escape closes the Add menu");

        Open();
        window.MouseMove(CentreOf(menu.GroupRows[2])); Render();
        Click(Blank());
        Check(!vm.AddMenu.IsOpen && !menu.IsVisible && c.Nodes.Count == 1, "clicking a blank area closes it (and adds nothing)");

        Open();
        Click(Blank(), MouseButton.Right);
        Check(!vm.AddMenu.IsOpen && !menu.IsVisible && c.Nodes.Count == 1, "a right-click closes it");

        Open();
        var addOpen = vm.AddMenu.IsOpen;
        Click(CentreOf(addButton));
        Check(addOpen && vm.AddMenu.IsOpen && vm.AddMenu.ScreenY > 30, "the Add button opens the same menu under itself");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        Check(!vm.AddMenu.IsOpen, "…and Escape closes that one too");

        // keyboard
        Open();
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        for (var guard = 0; guard < 5 && vm.AddMenu.ActiveGroup < 1; guard++) window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        var walked = vm.AddMenu.ActiveGroup;
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Render();
        Check(walked >= 1 && vm.AddMenu.ActiveItem == 0 && menu.ItemsPanel.IsVisible, "arrow keys walk the menu");
        var wanted = vm.AddMenu.Active!.Items[0].TypeId;
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Render();
        Check(!vm.AddMenu.IsOpen && c.Nodes.Count == 2 && c.Nodes[^1].TypeId == wanted, "Enter adds the highlighted node");

        // ---- type-to-search: the menu turns into a fuzzy node search as soon as a letter is typed (Blender style)
        void TypeText(string text)
        {
            foreach (var ch in text)
            {
                var key = Enum.TryParse<Key>(char.ToUpperInvariant(ch).ToString(), out var k) ? k : Key.None;
                window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, ch.ToString());
                window.KeyTextInput(ch.ToString());
            }
            Render();
        }
        void Back() { window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null); Render(); }
        var before = c.Nodes.Count;
        Open();
        Check(!vm.AddMenu.IsSearching && menu.GroupsPanel.IsVisible && !menu.SearchPanel.IsVisible, "a freshly opened menu shows the groups, not the search");
        TypeText("trim");
        Check(vm.AddMenu.IsSearching && vm.AddMenu.Query == "trim", $"typing starts the search (query '{vm.AddMenu.Query}')");
        Check(menu.SearchPanel.IsVisible && !menu.GroupsPanel.IsVisible && !menu.ItemsPanel.IsVisible, "the search list replaces the group columns");
        Check(menu.QueryText.Contains("trim"), $"the typed text is shown ({menu.QueryText})");
        Check(menu.ResultRows.Count > 0 && vm.AddMenu.Results.Count == menu.ResultRows.Count, $"results are listed ({menu.ResultRows.Count})");
        Check(vm.AddMenu.Selected?.Item.Name == "Trim", $"'trim' puts Trim first ({vm.AddMenu.Selected?.Item.Name})");
        Check(c.Nodes.Count == before, "typing letters does not trigger canvas shortcuts (A/H/X/Space/F)");
        Shot(window, Path.Combine(shots, "47-add-menu-search.png"));
        TypeText("x");
        Check(vm.AddMenu.Query == "trimx", "more text refines the query");
        Back();
        Check(vm.AddMenu.Query == "trim", "Backspace removes the last letter");
        Back(); Back(); Back(); Back();
        Check(!vm.AddMenu.IsSearching && menu.GroupsPanel.IsVisible && !menu.SearchPanel.IsVisible, "Backspace down to nothing brings the groups back");

        TypeText("tirm");
        Check(vm.AddMenu.Selected?.Item.Name == "Trim", $"a typo ('tirm') still finds Trim ({vm.AddMenu.Selected?.Item.Name})");
        TypeText("zzzqqq");
        Check(vm.AddMenu.IsSearching && vm.AddMenu.Results.Count == 0 && menu.SearchPanel.IsVisible, "a query that matches nothing keeps the search open with an empty list");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Render();
        Check(vm.AddMenu.IsOpen && c.Nodes.Count == before, "Enter with no result adds nothing and keeps the menu open");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        Check(!vm.AddMenu.IsOpen && !menu.IsVisible && !vm.AddMenu.IsSearching, "Escape closes the search");

        Open();
        TypeText("fade");
        var second = vm.AddMenu.Results.Count > 1 ? vm.AddMenu.Results[1].Item.Name : "";
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null); Render();
        Check(second != "" && vm.AddMenu.Selected?.Item.Name == second, $"Down moves the highlight to the next result ({vm.AddMenu.Selected?.Item.Name})");
        window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null); Render();
        Check(vm.AddMenu.SelectedResult == 0, "Up moves it back");
        var chosen = vm.AddMenu.Selected!.Item;
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Render();
        Check(!vm.AddMenu.IsOpen && c.Nodes.Count == before + 1 && c.Nodes[^1].TypeId == chosen.TypeId, $"Enter adds the highlighted result ({chosen.Name})");

        Open();
        TypeText("speed");
        window.MouseMove(CentreOf(menu.ResultRows[0])); Render();
        var wantedByClick = vm.AddMenu.Selected!.Item;
        Click(CentreOf(menu.ResultRows[0]));
        window.MouseMove(Blank()); Render();            // the pointer moves on, as it would for a person
        Check(!vm.AddMenu.IsOpen && c.Nodes.Count == before + 2 && c.Nodes[^1].TypeId == wantedByClick.TypeId, $"clicking a result adds that node ({wantedByClick.Name})");

        Open(); TypeText("mux");
        Click(Blank());
        Check(!vm.AddMenu.IsOpen && !menu.IsVisible && c.Nodes.Count == before + 2, "clicking a blank area closes the search");
        Open(); TypeText("mux");
        Click(Blank(), MouseButton.Right);
        Check(!vm.AddMenu.IsOpen && !menu.IsVisible && c.Nodes.Count == before + 2, "a right-click closes the search");
        Open();
        Check(!vm.AddMenu.IsSearching && menu.GroupsPanel.IsVisible, "reopening starts with the groups again, not the old query");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        // the Add button's menu searches too
        Click(CentreOf(addButton));
        TypeText("math");
        Check(vm.AddMenu.IsSearching && vm.AddMenu.Selected?.Item.Name == "Math", $"the Add button's menu searches as well ({vm.AddMenu.Selected?.Item.Name})");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        window.MouseMove(Blank()); Render();
        canvas.Focus();

        // the quick-add search and a normal context menu go away the same ways
        c.RequestSearch(100, 100); Render();
        Check(vm.Search.IsOpen, "the quick-add search opens");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        Check(!vm.Search.IsOpen, "Escape closes the quick-add search");
        c.RequestSearch(100, 100); Render();
        Click(Blank());
        Check(!vm.Search.IsOpen, "clicking a blank area closes the quick-add search");
        c.RequestSearch(100, 100); Render();
        Click(Blank(), MouseButton.Right);
        Check(!vm.Search.IsOpen, "a right-click closes the quick-add search");

        Click(Blank(), MouseButton.Right);
        var contextOpen = canvas.ContextMenu is { IsOpen: true };
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        Check(contextOpen && canvas.ContextMenu is not { IsOpen: true }, "Escape closes a right-click menu");

        // ---- a small graph to work with
        c.SelectNodes(Array.Empty<Guid>());
        c.Editor.RemoveNodes(c.Nodes.Select(n => n.Id).ToList());
        foreach (var f in c.Frames.ToList()) c.Editor.RemoveFrame(f.Id);
        Render();
        var input = c.AddNode("media.input", 0, 40)!; var trim = c.AddNode("clip.trim", 420, 40)!; var other = c.AddNode("clip.trim", 420, 700)!; var export = c.AddNode("clip.export", 840, 40)!;
        Render();
        Connect(c, input, trim); Connect(c, trim, export);
        canvas.ZoomToFit(); Render();
        c.AlignGuides = false;

        // ---- collapsing
        var heightOpen = input.Height;
        Check(!input.Collapsed, "nodes start open");
        c.Select(input); Render();
        canvas.Focus();
        window.KeyPress(Key.H, RawInputModifiers.None, PhysicalKey.H, "h"); Render();
        Check(input.Collapsed && input.Height < heightOpen - 20, "H collapses the selected node");
        Check(input.Outputs.Count(p => p.IsShown) == 1 && input.Outputs.First(p => p.IsShown).Id == "clip", "a collapsed node shows only its connected socket");
        Shot(window, Path.Combine(shots, "51-collapsed.png"));
        window.KeyPress(Key.H, RawInputModifiers.None, PhysicalKey.H, "h"); Render();
        Check(!input.Collapsed && Math.Abs(input.Height - heightOpen) < 0.5, "H again opens it");
        var arrow = Screen(trim.X + 12, trim.Y + NodeLayout.HeaderHeight / 2);
        Click(arrow);
        Check(trim.Collapsed, "clicking the arrow in the header collapses a node");
        var trimOpenTop = trim.Y;
        Click(Screen(trim.X + 12, trim.Y + NodeLayout.HeaderHeight / 2));
        Check(!trim.Collapsed && Math.Abs(trim.Y - trimOpenTop) < 0.5, "and opens it again");
        c.Undo(); c.Undo(); Render();
        c.SelectNodes(Array.Empty<Guid>());

        // ---- a frame that follows its nodes
        c.SelectNodes(new[] { input.Id, trim.Id }); c.GroupSelection("Box"); Render();
        var frame = c.Frames.Single();
        var rightBefore = frame.Right;
        Drag(Screen(trim.X + 90, trim.Y + 12), Screen(trim.X + 90 + 100, trim.Y + 12));
        Check(frame.Right > rightBefore + 80 && frame.Right >= trim.Right, "the frame stretches while a node is dragged inside it");
        Shot(window, Path.Combine(shots, "52-frame-fit.png"));
        Drag(Screen(trim.X + 90, trim.Y + 12), Screen(trim.X + 90 + 700, trim.Y + 12 + 330));
        Check(c.Workflow.Frames.Single().Members.Contains(trim.Id), "dragging a member far away never takes it out of the frame");
        c.SelectNodes(new[] { trim.Id }); c.RemoveSelectionFromFrames(); Render();
        Check(!c.Workflow.Frames.Single().Members.Contains(trim.Id), "Alt+P (remove from frame) takes it out");
        c.Undo(); c.Undo(); Render();
        c.Undo(); Render();    // the frame and the first move
        foreach (var f in c.Frames.ToList()) c.Editor.RemoveFrame(f.Id);
        Render();
        canvas.ZoomToFit(); Render();

        // ---- noodles: only outputs start one; a connected input lets go of its line
        var lone = other.Inputs.First(p => p.Id == "clip");
        var p0 = Screen(lone.X, lone.Y);
        Pause(); window.MouseDown(p0, MouseButton.Left); window.MouseMove(new Point(p0.X - 60, p0.Y - 30)); window.MouseMove(new Point(p0.X - 80, p0.Y - 40));
        Check(c.Draft is null, "pressing an unconnected input does not start a line");
        window.MouseUp(new Point(p0.X - 80, p0.Y - 40), MouseButton.Left); Render();

        var linked = trim.Inputs.First(p => p.Id == "clip");
        var l0 = Screen(linked.X, linked.Y);
        Pause(); window.MouseDown(l0, MouseButton.Left); window.MouseMove(new Point(l0.X - 30, l0.Y + 40)); window.MouseMove(new Point(l0.X - 60, l0.Y + 80));
        Check(c.IsCarryingConnection && c.Draft?.Source == input.Outputs.First(p => p.Id == "clip") && c.Connections.Count == 1, "dragging from a connected input picks its line up");
        Shot(window, Path.Combine(shots, "53-detach.png"));
        var target = Screen(lone.X, lone.Y);
        window.MouseMove(target);
        window.MouseUp(target, MouseButton.Left); Render();
        Check(c.Connections.Count == 2 && c.Workflow.Connections.Any(k => k.ToNode == other.Id && k.FromNode == input.Id), "dropping it on another input moves the connection there");
        c.Undo(); Render();
        Check(c.Workflow.Connections.Any(k => k.ToNode == trim.Id && k.FromNode == input.Id) && c.Connections.Count == 2, "one Ctrl+Z puts it back");

        Pause(); window.MouseDown(l0, MouseButton.Left); window.MouseMove(new Point(l0.X - 30, l0.Y + 40)); window.MouseMove(new Point(l0.X - 60, l0.Y + 80));
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        window.MouseUp(new Point(l0.X - 60, l0.Y + 80), MouseButton.Left); Render();
        Check(c.Workflow.Connections.Any(k => k.ToNode == trim.Id) && c.Draft is null, "Escape while carrying a line puts it back");

        Drag(l0, new Point(l0.X - 60, l0.Y + 80));
        Check(!c.Workflow.Connections.Any(k => k.ToNode == trim.Id) && c.Connections.Count == 1, "letting go on empty canvas disconnects it");
        c.Undo(); Render();

        // the line from an output still works the usual way
        c.SelectNodes(new[] { other.Id }); Render();     // the node that was clicked last is in front, so its sockets are never hidden by another node
        var outp = other.Outputs.First(p => p.Id == "clip"); var expIn = export.Inputs.First(p => p.Id == "clip");
        Drag(Screen(outp.X, outp.Y), Screen(expIn.X, expIn.Y));
        Check(c.Workflow.Connections.Any(k => k.FromNode == other.Id), "dragging from an output to an input still connects");
        c.Undo(); Render();

        // ---- Ctrl + right-drag cuts lines
        var line = c.Connections.First(k => k.Segments.Count > 0);
        var mid = line.Segments[0].At(0.5);
        var cutFrom = Screen(mid.X, mid.Y - 40); var cutTo = Screen(mid.X, mid.Y + 40);
        var linesBefore = c.Connections.Count;
        Pause();
        window.MouseDown(cutFrom, MouseButton.Right, RawInputModifiers.Control);
        window.MouseMove(new Point(cutFrom.X, (cutFrom.Y + cutTo.Y) / 2), RawInputModifiers.Control);
        window.MouseMove(cutTo, RawInputModifiers.Control);
        Shot(window, Path.Combine(shots, "54-cutting.png"));
        window.MouseUp(cutTo, MouseButton.Right, RawInputModifiers.Control); Render();
        Check(c.Connections.Count < linesBefore, "Ctrl + right-drag across a line cuts it");
        c.Undo(); Render();
        Check(c.Connections.Count == linesBefore, "and a single undo restores it");

        // ---- mode dropdown
        Check(modeBox.SelectedItem as string == "Studio mode", "the dropdown starts in Studio mode");
        modeBox.SelectedItem = "Developer mode"; Render();
        Check(vm.IsDeveloperMode && c.Mode == NodeEditor.Core.Graph.WorkflowMode.Export, "choosing Developer mode switches the editor to it");
        var tabs = window.FindControl<TabControl>("BottomTabs")!;
        Check(Until(() => tabs.SelectedItem == window.FindControl<TabItem>("CommandTab")), "…and shows the FFmpeg command");
        modeBox.SelectedItem = "Studio mode"; Render();
        Check(!vm.IsDeveloperMode && c.Mode == NodeEditor.Core.Graph.WorkflowMode.Local, "choosing Studio mode switches back");

        // ---- the properties panel hides like Blender's N panel
        var side = window.FindControl<Border>("SidePanel")!;
        var sideTab = window.FindControl<Button>("SideTab")!;
        Check(side.IsVisible && vm.IsSidebarOpen, "the properties panel is open at first");
        canvas.Focus();
        window.KeyPress(Key.N, RawInputModifiers.None, PhysicalKey.N, "n"); Render();
        Check(!side.IsVisible && !vm.IsSidebarOpen, "N hides the panel");
        var wide = canvas.Bounds.Width;
        Check(wide > 1400, $"the editor takes the freed space ({wide:0} px wide)");
        Shot(window, Path.Combine(shots, "55-panel-hidden.png"));
        window.KeyPress(Key.N, RawInputModifiers.None, PhysicalKey.N, "n"); Render();
        Check(side.IsVisible, "N shows it again");
        Click(CentreOf(sideTab));
        Check(!side.IsVisible, "the tab on the panel's edge hides it too");
        Click(CentreOf(sideTab));
        Check(side.IsVisible, "…and shows it");

        // N typed into a text box is just text
        var label = window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "SearchBox");
        c.RequestSearch(0, 0); Render();
        label!.Focus(); Render();
        window.KeyPress(Key.N, RawInputModifiers.None, PhysicalKey.N, "n"); Render();
        Check(side.IsVisible, "typing N in a text box does not hide the panel");
        vm.CloseMenus(); Render();

        // ---- live, copyable command (in Developer mode, where the files need not exist here)
        modeBox.SelectedItem = "Developer mode"; Render();
        var blocks = window.FindControl<ItemsControl>("CommandBlocks")!;
        CodeBlockView[] Boxes() => blocks.GetVisualDescendants().OfType<CodeBlockView>().ToArray();
        string BodyText(CodeBlockView v) => v.Body is null ? "" : string.Concat(v.Body.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text));
        var exportNode = export;
        c.Editor.SetSetting(exportNode.Id, "folder", "/renders");
        c.Editor.SetSetting(exportNode.Id, "name", "first.mp4");
        c.Editor.SetSetting(input.Id, "path", "in.mp4");
        tabs.SelectedItem = window.FindControl<TabItem>("CommandTab"); Render();
        Check(Until(() => Boxes().Length == 1 && BodyText(Boxes()[0]).Contains("/renders/first.mp4")), "the command appears in its own code box by itself as the graph is edited");
        c.Editor.SetSetting(exportNode.Id, "name", "second.mp4");
        Check(Until(() => Boxes().Length == 1 && BodyText(Boxes()[0]).Contains("/renders/second.mp4") && !BodyText(Boxes()[0]).Contains("first.mp4")), "and follows every later edit");
        Check(Boxes()[0].Body!.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Foreground?.ToString()).Distinct().Count() >= 5, "the code is colour-coded (several colours in use)");
        Shot(window, Path.Combine(shots, "56-command.png"));

        // a second output node, unconfigured: it still gets a box, as a draft with placeholders, and the first box is untouched
        var secondOut = c.AddNode("clip.export", 840, 400)!;
        Connect(c, trim, secondOut);
        Check(Until(() => Boxes().Length == 2), "a second output node adds a second code box");
        var draftBox = Boxes()[1];
        Check(BodyText(draftBox).Contains("<OUTPUT_FOLDER>/<OUTPUT_NAME>.mp4"), "an output with no folder or name yet shows its command with placeholders");
        Check(draftBox.Block.IsDraft && draftBox.Block.HasNotes, "…marked as a draft, with a note about what to fill in");
        Render();
        Shot(window, Path.Combine(shots, "57-command-boxes.png"));

        // each box copies only its own command
        var clipboard = TopLevel.GetTopLevel(window)?.Clipboard;
        var copyFirst = Boxes()[0].CopyButton!;
        Click(CentreOf(copyFirst));
        Check(Until(() => (string?)copyFirst.Content == "Copied ✓", 2000), "a box's Copy button confirms the copy");
        if (clipboard is not null)
        {
            var copied = clipboard.GetTextAsync().GetAwaiter().GetResult() ?? "";
            Check(copied.Contains("/renders/second.mp4") && !copied.Contains("OUTPUT_FOLDER"), "…and only that box's command is on the clipboard");
            Click(CentreOf(Boxes()[1].CopyButton!));
            Render();
            copied = clipboard.GetTextAsync().GetAwaiter().GetResult() ?? "";
            Check(copied.Contains("<OUTPUT_FOLDER>") && !copied.Contains("second.mp4"), "the other box copies its own command, not the first one");
        }
        else Check(true, "(this headless host has no clipboard; copying was exercised up to the button)");
        var copyAll = window.FindControl<Button>("CopyCommand")!;
        Click(CentreOf(copyAll));
        var note = window.FindControl<TextBlock>("CopiedNote")!;
        Check(note.Text == "Copied" || Until(() => note.Text == "Copied", 2000), "Copy all confirms the copy");
        if (clipboard is not null)
        {
            var all = clipboard.GetTextAsync().GetAwaiter().GetResult() ?? "";
            Check(all.Contains("/renders/second.mp4") && all.Contains("<OUTPUT_FOLDER>"), "…and puts every command on the clipboard");
        }
        c.Editor.RemoveNodes(new List<Guid> { secondOut.Id }); Render();
        Check(Until(() => Boxes().Length == 1), "deleting an output node removes its box");

        modeBox.SelectedItem = "Studio mode"; Render();

        // ---- output nodes ask for a folder and a name
        c.Select(exportNode); Render();
        var body = window.NodeControls!.BodyOf(exportNode)!;
        Check(body.Editors.ContainsKey("folder") && body.Editors.ContainsKey("name") && !body.Editors.ContainsKey("path"), "the Export node has a folder and an output name, not one file path");
        var inspectorIds = vm.Inspector.Settings.Select(s => s.Id).ToList();
        Check(inspectorIds.Contains("folder") && inspectorIds.Contains("name") && !inspectorIds.Contains("path"), "the properties panel shows the same two settings");
        Check(vm.Inspector.Settings.First(s => s.Id == "folder").IsFolder, "the folder setting opens a folder chooser");
        Check(Directory.Exists(Path.GetTempPath()), "(temp folder exists)");
        c.Editor.SetSetting(exportNode.Id, "folder", "");
        Check(Until(() => c.Issues.Any(i => i.NodeId == exportNode.Id && i.Message.Contains("destination folder"))), "a missing folder is reported as a missing folder");
        c.Editor.SetSetting(exportNode.Id, "folder", "/renders");
        Shot(window, Path.Combine(shots, "57-folder-name.png"));

        // ---- Alt + drag lifts a node out of its chain
        c.Editor.RemoveNodes(c.Workflow.Nodes.Select(n => n.Id).ToList()); Render();
        var dIn = c.AddNode("media.input", 40, 120)!; var dTrim = c.AddNode("clip.trim", 400, 120)!; var dOut = c.AddNode("clip.export", 760, 120)!; Render();
        c.Editor.TryConnect(dIn.Id, "clip", dTrim.Id, "clip"); c.Editor.TryConnect(dTrim.Id, "clip", dOut.Id, "clip"); Render();
        var detachFrom = Screen(dTrim.X + 90, dTrim.Y + 12);
        Pause();
        window.MouseDown(detachFrom, MouseButton.Left, RawInputModifiers.Alt);
        window.MouseMove(new Point(detachFrom.X + 20, detachFrom.Y + 60), RawInputModifiers.Alt);
        window.MouseMove(new Point(detachFrom.X + 40, detachFrom.Y + 120), RawInputModifiers.Alt);
        window.MouseUp(new Point(detachFrom.X + 40, detachFrom.Y + 120), MouseButton.Left, RawInputModifiers.Alt); Render();
        var linksNow = c.Workflow.Connections.Where(x => x.FromNode == dIn.Id || x.ToNode == dOut.Id || x.FromNode == dTrim.Id || x.ToNode == dTrim.Id).ToList();
        Check(!linksNow.Any(x => x.FromNode == dTrim.Id || x.ToNode == dTrim.Id), "Alt+drag on a node cuts all of its connections");
        Check(linksNow.Any(x => x.FromNode == dIn.Id && x.ToNode == dOut.Id), "and the nodes around it are rejoined");
        Check(dTrim.Y > 120 + 20, "and the node was carried along with the pointer");
        c.Undo(); Render();
        Check(c.Workflow.Connections.Count(x => x.FromNode == dTrim.Id || x.ToNode == dTrim.Id) == 2 && dTrim.Y < 120 + 5, "one Undo puts the node back, links and all");
        Pause();
        window.MouseDown(detachFrom, MouseButton.Left, RawInputModifiers.Alt); window.MouseUp(detachFrom, MouseButton.Left, RawInputModifiers.Alt); Render();
        Check(c.Workflow.Connections.Count(x => x.FromNode == dTrim.Id || x.ToNode == dTrim.Id) == 2, "an Alt+click without moving cuts nothing");

        window.CloseWithoutAsking();
        CanvasLook(shots);

        Console.WriteLine($"\nPhase 3 window tests: {_passed} passed, {_failed} failed.");
        return _failed;
    }

    /// <summary>The Blender-style canvas: flat dark grey with dots, no lines unless the Settings checkbox is on.</summary>
    private static void CanvasLook(string shots)
    {
        Console.WriteLine("Canvas look");
        Environment.SetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA", Path.Combine(Path.GetTempPath(), "ne-settings-" + Environment.ProcessId));
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show(); Render();
        var vm = (MainViewModel)window.DataContext!;
        var canvas = window.GetVisualDescendants().OfType<NodeCanvas>().First();
        var at = canvas.TranslatePoint(new Point(0, 0), window)!.Value;
        Point P(double x, double y) => new(at.X + x, at.Y + y);
        double Lum(Point p) { var c = NodeBodyWindowTests.PixelColor(window.CaptureRenderedFrame()!, window, p); return c.R; }
        var o = canvas.Offset;
        var step = 20 * canvas.Scale;

        Check(!vm.Canvas.ShowGridLines && !vm.Settings.ShowGridLines, "grid lines are off by default");
        Render();
        var bg = Lum(P(o.X + step / 2, o.Y + step / 2));
        Check(Math.Abs(bg - 0x30) <= 2, $"the background is Blender's flat dark grey (R={bg})");
        var minor = Lum(P(o.X + step, o.Y));
        var major = Lum(P(o.X, o.Y));
        Check(minor > bg + 6, $"there are small dots ({minor} on {bg})");
        Check(major > minor + 10, $"every fifth dot is bigger and brighter ({major})");
        var onLine = Lum(P(o.X + step, o.Y + step / 2));
        Check(Math.Abs(onLine - bg) <= 2, "between the dots there are no lines");
        Shot(window, Path.Combine(shots, "60-dots.png"));

        // zooming far out keeps the canvas calm: the small dots fade and only the large ones are left
        for (var i = 0; i < 12; i++) { window.MouseWheel(P(300, 200), new Vector(0, -1)); Render(); }
        Check(canvas.Scale < 0.4, $"(zoomed out to {canvas.Scale:0.00})");
        var farStep = 20 * canvas.Scale * 5;
        var o2 = canvas.Offset;
        var between = Lum(P(o2.X + farStep / 2, o2.Y + farStep / 2));
        Check(Math.Abs(between - 0x30) <= 2, "zoomed far out the field stays clean");
        Shot(window, Path.Combine(shots, "61-dots-zoomed-out.png"));
        canvas.ZoomToFit(); Render();

        // Settings: the checkbox turns lines on and off at once and is remembered
        var dialog = new SettingsWindow(vm.SettingsPanel);
        dialog.Show(); Render();
        var box = dialog.FindControl<CheckBox>("GridLinesBox")!;
        Check(box.IsChecked == false, "Settings has a 'Show grid lines' checkbox, off");
        box.IsChecked = true; Render();
        Check(vm.Canvas.ShowGridLines && vm.Settings.ShowGridLines, "ticking it turns the lines on and stores the choice");
        canvas.ZoomToFit(); Render();
        o = canvas.Offset; step = 20 * canvas.Scale;
        var linePixel = Lum(P(o.X + 0.5, o.Y + step / 2));          // the major line through the origin
        Check(linePixel > 0x30 + 10, $"with lines on, a faint line runs through the dots ({linePixel})");
        Shot(window, Path.Combine(shots, "62-grid-lines.png"));
        box.IsChecked = false; Render();
        Check(!vm.Canvas.ShowGridLines, "unticking removes them again");
        var pathBox = dialog.FindControl<CheckBox>("FullPathBox")!;
        Check(pathBox.IsChecked == false && !vm.Execution.FullPathInCommands, "Settings has a 'full path in the command' checkbox, off by default");
        pathBox.IsChecked = true; Render();
        Check(vm.Settings.FullPathInCommands && vm.Execution.FullPathInCommands, "ticking it stores the choice and puts the full path in the copied command");
        pathBox.IsChecked = false; Render();
        Check(!vm.Settings.FullPathInCommands && !vm.Execution.FullPathInCommands, "unticking it goes back to plain ffmpeg");
        dialog.Close();

        // ---- one button language everywhere
        var run = window.FindControl<Button>("RunButton")!;
        var frame = window.CaptureRenderedFrame()!;
        Point Edge(Control b) => b.TranslatePoint(new Point(6, b.Bounds.Height / 2), window)!.Value;
        var runPixel = NodeBodyWindowTests.PixelColor(frame, window, Edge(run));
        Check(runPixel.B > 0xE0 && runPixel.R < 0x70, $"Run is the primary (accent) button (#{runPixel.R:X2}{runPixel.G:X2}{runPixel.B:X2})");
        var plain = window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Add ▾");
        var plainPixel = NodeBodyWindowTests.PixelColor(frame, window, Edge(plain));
        Check(Math.Abs(plainPixel.R - 0x3A) < 12 && Math.Abs(plainPixel.B - 0x45) < 12, $"a standard button has the shared grey face (#{plainPixel.R:X2}{plainPixel.G:X2}{plainPixel.B:X2})");
        var flat = window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "File ▾");
        var flatPixel = NodeBodyWindowTests.PixelColor(frame, window, Edge(flat));
        Check(flatPixel.R < 0x32, "a flat toolbar button has no face until it is pointed at");
        var cancel = window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Cancel" && b.Classes.Contains("danger"));
        Check(!cancel.IsEffectivelyEnabled && cancel.Opacity < 0.5, $"a disabled button is visibly dimmed (enabled={cancel.IsEnabled}, opacity={cancel.Opacity})");
        var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.GetType() == typeof(Button) && b.IsVisible && b.Name is not ("AdvancedToggle") && b.Parent is not null && b.GetVisualAncestors().OfType<NodeControlsLayer>().Count() == 0).ToList();
        var odd = string.Join(", ", buttons.Where(b => b.CornerRadius.TopLeft < 5 && b.Name != "SideTab").Select(b => (b.Name ?? b.Content?.ToString()) + ":" + b.CornerRadius.TopLeft));
        Check(buttons.All(b => b.CornerRadius.TopLeft >= 5 || b.Name == "SideTab"), $"every button shares the same corner radius ({buttons.Count} checked; odd: {odd})");
        window.CloseWithoutAsking();
    }

    private static void Connect(CanvasViewModel c, NodeViewModel a, NodeViewModel b)
    {
        var from = a.Outputs.First(p => p.Id == "clip");
        c.BeginConnection(from, from.X, from.Y);
        c.CompleteConnection(b.Inputs.First(p => p.Id == "clip"));
    }
}
