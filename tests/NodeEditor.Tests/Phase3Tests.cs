using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;
using NodeEditor.Ffmpeg;
using NodeEditor.Core.Library;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>Collapsing nodes, frames that fit their nodes, Blender-style noodles, Add menu, modes, live command, folder + name outputs.</summary>
public class CollapseTests
{
    [Fact]
    public void A_collapsed_node_shows_only_its_connected_sockets_and_is_smaller()
    {
        var c = Ui.NewCanvas();
        var input = c.Add(MediaInput, 0, 0); var trim = c.Add(ClipTrim, 600, 0);
        c.Wire(input.Out("clip"), trim.In("clip"));
        var heightOpen = input.Height; var widthOpen = input.Width;
        Assert.True(input.Outputs.Count > 3);

        c.ToggleCollapse(input);
        Assert.True(input.Collapsed);
        Assert.Equal(1, input.PortRows);
        Assert.Equal(new[] { "clip" }, input.Outputs.Where(p => p.IsShown).Select(p => p.Id).ToArray());
        Assert.True(input.Height < heightOpen - 60);
        Assert.True(input.Width <= NodeLayout.CollapsedWidth && input.Width <= widthOpen);
        Assert.Equal(0, input.BodyHeight);

        // The line still ends exactly on the visible socket, and hidden sockets cannot be hit.
        var clip = input.Out("clip");
        Assert.Equal(clip.X, c.Connections.Single().X1, 0.001);
        Assert.Equal(clip.Y, c.Connections.Single().Y1, 0.001);
        var hidden = input.Outputs.First(p => !p.IsShown);
        Assert.False(ReferenceEquals(hidden, c.PortAt(hidden.X, hidden.Y)));             // hidden sockets are never picked, whatever sits at their old place
        Assert.Same(clip, c.PortAt(clip.X, clip.Y));

        c.ToggleCollapse(input);
        Assert.False(input.Collapsed);
        Assert.Equal(heightOpen, input.Height, 0.001);
    }

    [Fact]
    public void A_collapsed_node_with_nothing_connected_is_just_a_header_and_expanding_is_one_undo_step()
    {
        var c = Ui.NewCanvas();
        var trim = c.Add(ClipTrim, 0, 0);
        var open = trim.Height;
        c.ToggleCollapse(trim);
        Assert.Equal(0, trim.PortRows);
        Assert.Equal(NodeLayout.CollapsedHeightFor(0), trim.Height, 0.001);
        Assert.Equal("Collapse nodes".Length > 0, c.UndoName.Contains("ollapse"));
        c.Undo();
        Assert.False(trim.Collapsed);
        Assert.Equal(open, trim.Height, 0.001);
        c.Redo();
        Assert.True(trim.Collapsed);
    }

    [Fact]
    public void Connecting_to_a_collapsed_node_reveals_that_socket_and_the_flag_is_saved()
    {
        var c = Ui.NewCanvas();
        var input = c.Add(MediaInput, 0, 0); var trim = c.Add(ClipTrim, 600, 0);
        c.Editor.SetCollapsed(new[] { trim.Id }, true);
        Assert.False(trim.Inputs[0].IsShown);
        Assert.True(c.Wire(input.Out("clip"), trim.In("clip")).Success);
        Assert.True(trim.In("clip").IsShown);

        var json = WorkflowSerializer.ToJson(c.Workflow);
        var back = WorkflowSerializer.FromJson(json);
        Assert.True(back.Nodes.Single(n => n.Id == trim.Id).Collapsed);
        Assert.False(back.Nodes.Single(n => n.Id == input.Id).Collapsed);
        Assert.DoesNotContain("\"collapsed\": false", json);

        var copy = trim.Node.CloneWithNewId();
        Assert.True(copy.Collapsed);
    }

    [Fact]
    public void H_style_toggle_flips_a_mixed_selection_together()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(ClipTrim, 0, 0); var b = c.Add(ClipTrim, 300, 0);
        c.Editor.SetCollapsed(new[] { a.Id }, true);
        c.SelectNodes(new[] { a.Id, b.Id });
        c.ToggleCollapseSelection();
        Assert.True(a.Collapsed && b.Collapsed);            // not everything was collapsed, so the first press collapses all
        c.ToggleCollapseSelection();
        Assert.False(a.Collapsed || b.Collapsed);
        c.Undo();
        Assert.True(a.Collapsed && b.Collapsed);            // one press, one undo step
    }

    [Fact]
    public void The_arrow_in_the_header_finds_its_node_and_a_collapsed_node_has_no_resize_edge()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(ClipTrim, 100, 100);
        Assert.Same(a, c.CollapseArrowAt(a.X + 12, a.Y + NodeLayout.HeaderHeight / 2));
        Assert.Null(c.CollapseArrowAt(a.X + 120, a.Y + NodeLayout.HeaderHeight / 2));
        Assert.True(c.EdgeAt(a.Right, a.Y + 10, 6).HasValue);
        c.ToggleCollapse(a);
        Assert.False(c.EdgeAt(a.Right, a.Y + 10, 6).HasValue);
    }
}

public class FrameFitTests
{
    private static (CanvasViewModel c, NodeViewModel a, NodeViewModel b, FrameViewModel frame) Grouped()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 100, 100); var b = c.Add(ClipTrim, 500, 140);
        c.SelectNodes(new[] { a.Id, b.Id });
        var frame = c.GroupSelection("Intro")!;
        return (c, a, b, frame);
    }

    [Fact]
    public void A_group_frame_is_the_bounding_box_of_its_nodes_plus_padding()
    {
        var (c, a, b, f) = Grouped();
        Assert.True(f.HasMembers);
        Assert.Equal(Math.Min(a.X, b.X) - FrameViewModel.Padding, f.X, 0.5);
        Assert.Equal(Math.Max(a.Right, b.Right) + FrameViewModel.Padding, f.Right, 0.5);
        Assert.Equal(Math.Max(a.Bottom, b.Bottom) + FrameViewModel.Padding, f.Bottom, 0.5);
        Assert.True(f.Y < Math.Min(a.Y, b.Y) - FrameViewModel.Padding + 0.5);      // room for the title on top
        Assert.False(f.InGrip(f.Right - 3, f.Bottom - 3));
    }

    [Fact]
    public void The_frame_follows_a_member_that_moves_and_shrinks_back_when_it_returns()
    {
        var (c, a, b, f) = Grouped();
        var right0 = f.Right;
        c.Editor.MoveNodes(new[] { b.Id }, 120, 0);
        c.Refresh();
        Assert.Equal(b.Right + FrameViewModel.Padding, f.Right, 0.5);
        Assert.True(f.Right > right0);
        c.Editor.MoveNodes(new[] { b.Id }, -120, 0);
        c.Refresh();
        Assert.Equal(right0, f.Right, 0.5);
    }

    [Fact]
    public void A_frame_follows_a_collapsing_member()
    {
        var (c, a, b, f) = Grouped();
        var bottom0 = f.Bottom;
        c.ToggleCollapse(a);                         // a Media Input is much taller than a Trim node
        Assert.True(a.Height < 150);
        Assert.True(f.Bottom < bottom0);
        Assert.Equal(Math.Max(a.Bottom, b.Bottom) + FrameViewModel.Padding, f.Bottom, 0.5);
    }

    [Fact]
    public void Dragging_a_node_into_a_frame_joins_it_and_dragging_it_out_leaves()
    {
        var (c, a, b, f) = Grouped();
        var extra = c.Add(ClipTrim, 1500, 100);
        c.Select(extra);
        c.BeginMove();
        c.MoveBy(-(extra.X - (f.X + 60)), -(extra.Y - (f.Y + 40)));     // centre now inside the frame
        c.EndMove();
        Assert.Contains(extra.Id, c.Workflow.Frames.Single().Members);
        Assert.True(f.Contains(extra.X + 5, extra.Y + 5));

        c.Select(extra);
        c.BeginMove();
        c.MoveBy(2000, 600);                                            // far away
        c.EndMove();
        Assert.DoesNotContain(extra.Id, c.Workflow.Frames.Single().Members);
        Assert.True(f.Right < extra.X);                                  // the frame has not been stretched to chase it
    }

    [Fact]
    public void A_node_that_only_shifts_inside_its_frame_stays_a_member()
    {
        var (c, a, b, f) = Grouped();
        c.Select(b);
        c.BeginMove();
        c.MoveBy(30, 10);
        c.EndMove();
        Assert.Contains(b.Id, c.Workflow.Frames.Single().Members);
    }

    [Fact]
    public void Moving_the_frame_moves_its_nodes_and_one_undo_puts_everything_back()
    {
        var (c, a, b, f) = Grouped();
        var (ax, ay, fx) = (a.X, a.Y, f.X);
        c.BeginFrameDrag(f, false);
        c.DragFrameBy(90, 40);
        c.EndFrameDrag();
        Assert.Equal(ax + 90, a.X, 0.5);
        Assert.Equal(fx + 90, f.X, 0.5);
        c.Undo();
        Assert.Equal(ax, a.X, 0.5); Assert.Equal(ay, a.Y, 0.5);
    }

    [Fact]
    public void Membership_is_saved_loaded_copied_and_can_be_released_or_removed()
    {
        var (c, a, b, f) = Grouped();
        var json = WorkflowSerializer.ToJson(c.Workflow);
        var back = WorkflowSerializer.FromJson(json);
        Assert.Equal(new[] { a.Id, b.Id }.OrderBy(x => x), back.Frames.Single().Members.OrderBy(x => x));

        c.Select(b);
        c.RemoveSelectionFromFrames();
        Assert.Equal(new[] { a.Id }, c.Workflow.Frames.Single().Members.ToArray());
        c.Undo();
        Assert.Equal(2, c.Workflow.Frames.Single().Members.Count);

        c.ReleaseFrame(f);
        Assert.Empty(c.Workflow.Frames.Single().Members);
        Assert.False(f.HasMembers);
    }

    [Fact]
    public void A_project_saved_before_frames_had_members_gets_them_from_where_the_nodes_sit()
    {
        var wf = new Workflow();
        var editor = new WorkflowEditor(wf, Fx.Catalog);
        var inside = editor.AddNode(ClipTrim, 120, 120); var outside = editor.AddNode(ClipTrim, 2000, 2000);
        editor.AddFrame("Old", 50, 50, 600, 400);
        var json = WorkflowSerializer.ToJson(wf);
        // Make it look like an old file: drop the members field.
        var doc = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        foreach (var fr in doc["frames"]!.AsArray()) fr!.AsObject().Remove("members");
        var back = WorkflowSerializer.FromJson(doc.ToJsonString());
        Assert.Equal(new[] { inside.Id }, back.Frames.Single().Members.ToArray());
    }
}

public class NoodleTests
{
    [Fact]
    public void Only_an_output_can_start_a_new_connection()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var b = c.Add(ClipTrim, 600, 0);
        Assert.False(c.BeginConnection(b.In("clip"), 0, 0));
        Assert.Null(c.Draft);
        Assert.True(c.BeginConnection(a.Out("clip"), 0, 0));
        Assert.True(c.CompleteConnection(b.In("clip"))!.Success);
    }

    [Fact]
    public void Dragging_from_a_connected_input_picks_the_line_up_and_dropping_on_another_input_moves_it()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var t1 = c.Add(ClipTrim, 600, 0); var t2 = c.Add(ClipTrim, 600, 300);
        c.Wire(a.Out("clip"), t1.In("clip"));
        Assert.True(c.BeginConnection(t1.In("clip"), t1.In("clip").X, t1.In("clip").Y));
        Assert.True(c.IsCarryingConnection);
        Assert.Same(a.Out("clip"), c.Draft!.Source);          // the line is now being dragged from its output
        Assert.Empty(c.Connections);
        Assert.True(c.CompleteConnection(t2.In("clip"))!.Success);
        Assert.Single(c.Connections);
        Assert.Equal(t2.Id, c.Workflow.Connections.Single().ToNode);

        c.Undo();                                              // the whole pick-up-and-move is one step
        Assert.Equal(t1.Id, c.Workflow.Connections.Single().ToNode);
    }

    [Fact]
    public void Letting_go_on_empty_canvas_disconnects_and_it_undoes()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var t1 = c.Add(ClipTrim, 600, 0);
        c.Wire(a.Out("clip"), t1.In("clip"));
        c.BeginConnection(t1.In("clip"), 0, 0);
        c.CompleteConnection(null);
        Assert.Empty(c.Connections);
        Assert.False(c.IsCarryingConnection);
        c.Undo();
        Assert.Single(c.Connections);
    }

    [Fact]
    public void Dropping_on_a_socket_that_refuses_puts_the_line_back_and_Escape_does_too()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var t1 = c.Add(ClipTrim, 600, 0); var t2 = c.Add(ClipTrim, 600, 300);
        c.Wire(a.Out("clip"), t1.In("clip"));
        var undoName = c.UndoName;

        c.BeginConnection(t1.In("clip"), 0, 0);
        c.CompleteConnection(t2.Out("clip"));                  // an output: not allowed here
        Assert.Equal(t1.Id, c.Workflow.Connections.Single().ToNode);

        c.BeginConnection(t1.In("clip"), 0, 0);
        Assert.Empty(c.Connections);
        c.AbortConnection();
        Assert.Equal(t1.Id, c.Workflow.Connections.Single().ToNode);
        Assert.Null(c.Draft);
        Assert.Equal(undoName, c.UndoName);                    // nothing extra was left on the undo stack
    }

    [Fact]
    public void Dragging_a_line_across_other_lines_cuts_them_in_one_undo_step()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var t1 = c.Add(ClipTrim, 700, 0); var t2 = c.Add(ClipTrim, 700, 600);
        Assert.True(c.Wire(a.Out("clip"), t1.In("clip")).Success);
        Assert.True(c.Wire(a.Out("clip"), t2.In("clip")).Success);
        Assert.Equal(2, c.Connections.Count);
        var line = c.Connections.First(x => x.Y2 < 300);
        var mid = line.Segments[0].At(0.5);
        Assert.Equal(0, c.CutConnections(mid.X, mid.Y - 900, mid.X + 400, mid.Y - 850));      // misses everything
        Assert.Equal(1, c.CutConnections(mid.X, mid.Y - 40, mid.X, mid.Y + 40));              // crosses only the upper line
        Assert.Single(c.Connections);
        c.Undo();
        Assert.Equal(2, c.Connections.Count);
    }
}

public class OutputFolderTests
{
    [Fact]
    public void Folder_and_name_are_joined_with_one_separator_and_a_full_path_in_the_name_wins()
    {
        Assert.Equal("/out/clip.mp4", OutputPaths.Combine("/out", "clip.mp4"));
        Assert.Equal("/out/clip.mp4", OutputPaths.Combine("/out/", "clip.mp4"));
        Assert.Equal(@"C:\Videos\clip.mp4", OutputPaths.Combine(@"C:\Videos", "clip.mp4"));
        Assert.Equal(@"C:\Videos\clip.mp4", OutputPaths.Combine(@"C:\Videos\", "clip.mp4"));
        Assert.Equal("/elsewhere/x.mp4", OutputPaths.Combine("/out", "/elsewhere/x.mp4"));
        Assert.Equal("", OutputPaths.Combine("/out", ""));
        Assert.Equal("", OutputPaths.Combine("", "clip.mp4"));
        Assert.Equal(("/a/b", "c.mp4"), OutputPaths.Split("/a/b/c.mp4"));
        Assert.Equal((@"C:\a", "c.mp4"), OutputPaths.Split(@"C:\a\c.mp4"));
        Assert.Equal(("", "c.mp4"), OutputPaths.Split("c.mp4"));
    }

    [Fact]
    public void The_export_node_has_a_folder_and_a_name_and_no_single_path_setting()
    {
        var def = Fx.Catalog.Find(ClipExport)!;
        Assert.Contains(def.Settings, s => s.Id == "folder" && s.Kind == SettingKind.Folder);
        Assert.Contains(def.Settings, s => s.Id == "name");
        Assert.DoesNotContain(def.Settings, s => s.Id == "path");
    }

    [Fact]
    public void The_command_uses_folder_plus_name()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var i = c.Add(MediaInput, 0, 0, ("path", "in.mp4")); var e = c.Add(ClipExport, 600, 0, ("folder", "/renders"), ("name", "final.mp4"));
        c.Wire(i.Out("clip"), e.In("clip"));
        var exec = new ExecutionViewModel(c, new BackgroundMediaInfo(null));
        var result = exec.Compile();
        Assert.True(result.Success, string.Join("; ", result.Report.Errors.Select(d => d.Message)));
        Assert.Contains("/renders/final.mp4", exec.CommandText);
    }

    [Fact]
    public void An_old_project_with_one_full_path_still_compiles_and_shows_the_folder_and_name_split_out()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var i = c.Add(MediaInput, 0, 0, ("path", "in.mp4"));
        var e = c.Add(ClipExport, 600, 0, ("path", "/old/place/result.mp4"));     // as an old file stored it
        c.Wire(i.Out("clip"), e.In("clip"));
        var settings = SettingsReader.For(e.Node, Fx.Catalog.Find(ClipExport));
        Assert.Equal("/old/place/result.mp4", settings.String("path"));
        Assert.Equal("/old/place", settings.String("folder"));
        Assert.Equal("result.mp4", settings.String("name"));
        var exec = new ExecutionViewModel(c, new BackgroundMediaInfo(null));
        Assert.Contains("/old/place/result.mp4", exec.Compile().Jobs.Single().ToCommandLine("ffmpeg", ShellStyle.Posix));
    }

    [Fact]
    public void Opening_an_old_project_splits_its_path_into_folder_and_name()
    {
        var wf = new Workflow();
        var editor = new WorkflowEditor(wf, Fx.Catalog);
        var e = editor.AddNode(ClipExport, 0, 0);
        wf.Nodes.Single().Settings.Remove("folder"); wf.Nodes.Single().Settings.Remove("name");
        wf.Nodes.Single().Settings["path"] = "/old/place/result.mp4";
        var file = Path.Combine(Path.GetTempPath(), "legacy-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, WorkflowSerializer.ToJson(wf));
        Environment.SetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA", Path.Combine(Path.GetTempPath(), "ne-settings-" + Environment.ProcessId));
        var main = new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null), null, new AppSettings());
        main.Open(file);
        var node = main.Canvas.Workflow.Nodes.Single();
        Assert.Equal("/old/place", (string)node.Settings["folder"]!);
        Assert.Equal("result.mp4", (string)node.Settings["name"]!);
        Assert.False(node.Settings.ContainsKey("path"));
        File.Delete(file);
    }

    [Fact]
    public void Missing_pieces_are_reported_against_the_folder_or_the_name()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var i = c.Add(MediaInput, 0, 0, ("path", "in.mp4"));
        var e = c.Add(ClipExport, 600, 0);
        c.Wire(i.Out("clip"), e.In("clip"));
        var problems = c.Issues.Where(x => x.NodeId == e.Id).Select(x => x.Message).ToList();
        Assert.Contains(problems, m => m.Contains("destination folder"));
        c.Editor.SetSetting(e.Id, "folder", "/renders");
        problems = c.Issues.Where(x => x.NodeId == e.Id).Select(x => x.Message).ToList();
        Assert.DoesNotContain(problems, m => m.Contains("destination folder"));
        Assert.Contains(problems, m => m.Contains("output name"));
    }

    [Fact]
    public void Inspector_and_ask_panel_treat_the_folder_as_a_path_setting()
    {
        var main = new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null), null, new AppSettings());
        var e = main.Canvas.Add(ClipExport);
        main.Canvas.Select(e);
        var folder = main.Inspector.Settings.Single(s => s.Id == "folder");
        Assert.True(folder.IsPath); Assert.True(folder.IsFolder);
        Assert.False(main.Inspector.Settings.Single(s => s.Id == "name").IsFolder);
    }
}

public class ModesAndPanelTests
{
    private static MainViewModel NewMain()
    {
        Environment.SetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA", Path.Combine(Path.GetTempPath(), "ne-settings-" + Environment.ProcessId));
        return new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null), null, new AppSettings());
    }

    [Fact]
    public void The_mode_dropdown_has_two_entries_that_map_to_the_two_workflow_modes()
    {
        var main = NewMain();
        Assert.Equal(new[] { "Studio mode", "Developer mode" }, main.ModeNames.ToArray());
        main.ModeName = MainViewModel.DeveloperMode;
        Assert.Equal(WorkflowMode.Export, main.Canvas.Mode);
        Assert.True(main.IsDeveloperMode);
        main.ModeName = MainViewModel.StudioMode;
        Assert.Equal(WorkflowMode.Local, main.Canvas.Mode);
        main.Canvas.Mode = WorkflowMode.Export;
        Assert.Equal(MainViewModel.DeveloperMode, main.ModeName);     // the dropdown follows when something else changes the mode
    }

    [Fact]
    public void The_side_panel_toggles_and_the_glyph_points_where_it_will_go()
    {
        var main = NewMain();
        Assert.True(main.IsSidebarOpen);
        Assert.Equal("▸", main.SidebarGlyph);
        var raised = new List<string?>();
        main.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        main.ToggleSidebar();
        Assert.False(main.IsSidebarOpen);
        Assert.Equal("◂", main.SidebarGlyph);
        Assert.Contains(nameof(MainViewModel.IsSidebarOpen), raised);
        Assert.Contains(nameof(MainViewModel.SidebarGlyph), raised);
        main.ToggleSidebar();
        Assert.True(main.IsSidebarOpen);
    }

    [Fact]
    public void Grid_lines_are_off_by_default_remembered_when_switched_on_and_driven_from_the_settings_dialog()
    {
        var main = NewMain();
        Assert.False(main.Canvas.ShowGridLines);
        Assert.False(main.Settings.ShowGridLines);
        var raised = 0;
        main.Canvas.Invalidated += () => raised++;
        main.SettingsPanel.ShowGridLines = true;
        Assert.True(main.Canvas.ShowGridLines);
        Assert.True(main.Settings.ShowGridLines);
        Assert.True(raised > 0);                                 // the canvas redraws
        Assert.Equal(CanvasViewModel.DotSpacing, main.Canvas.GridSize);
        main.SettingsPanel.ShowGridLines = false;
        Assert.False(main.Settings.ShowGridLines);
    }

    [Fact]
    public void Escape_style_closing_closes_every_menu_and_says_whether_it_did_anything()
    {
        var main = NewMain();
        Assert.False(main.CloseMenus());
        main.AddMenu.Open(10, 10, 5, 5);
        Assert.True(main.AddMenu.IsOpen);
        Assert.True(main.CloseMenus());
        Assert.False(main.AddMenu.IsOpen);
        Assert.False(main.CloseMenus());

        main.Canvas.RequestSearch(0, 0);
        Assert.True(main.Search.IsOpen);
        Assert.True(main.CloseMenus());
        Assert.False(main.Search.IsOpen);
    }
}

public class AddMenuTests
{
    private static MainViewModel NewMain() => new(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null), null, new AppSettings());

    [Fact]
    public void The_menu_lists_the_major_groups_and_hovering_one_shows_its_nodes()
    {
        var main = NewMain();
        var menu = main.AddMenu;
        menu.Open(100, 120, 400, 300);
        Assert.True(menu.IsOpen);
        Assert.True(menu.Groups.Count >= 8);
        Assert.Equal(main.Palette.Groups.Count, menu.Groups.Count);
        Assert.Null(menu.Active);
        menu.Hover(2);
        Assert.Same(menu.Groups[2], menu.Active);
        Assert.True(menu.Active!.Items.Count > 0);
        menu.Hover(0);
        Assert.Same(menu.Groups[0], menu.Active);
    }

    [Fact]
    public void Choosing_a_node_adds_it_where_the_menu_was_opened_and_closes_the_menu()
    {
        var main = NewMain();
        main.AddMenu.Open(100, 120, 400, 300);
        var item = main.Palette.Groups.SelectMany(g => g.Items).First(i => i.TypeId == ClipTrim);
        main.AddMenu.Choose(item);
        Assert.False(main.AddMenu.IsOpen);
        var node = main.Canvas.Nodes.Single();
        Assert.Equal(ClipTrim, node.TypeId);
        Assert.InRange(node.X + node.Width / 2, 399, 401);
        Assert.InRange(node.Y, 280, 320);
    }

    [Fact]
    public void The_keyboard_walks_groups_then_nodes_and_Enter_adds()
    {
        var main = NewMain();
        var menu = main.AddMenu;
        menu.Open(0, 0, 0, 0);
        menu.MoveDown();                                   // first group
        Assert.Equal(0, menu.ActiveGroup);
        menu.MoveDown();
        Assert.Equal(1, menu.ActiveGroup);
        menu.MoveRight();                                  // into its nodes
        Assert.Equal(0, menu.ActiveItem);
        menu.MoveDown();
        Assert.Equal(1, menu.ActiveItem);
        menu.MoveLeft();
        Assert.Equal(-1, menu.ActiveItem);
        menu.MoveRight(); menu.MoveDown();
        var expected = menu.Active!.Items[1];
        menu.AcceptActive();
        Assert.False(menu.IsOpen);
        Assert.Equal(expected.TypeId, main.Canvas.Nodes.Single().TypeId);
    }

    [Fact]
    public void A_saved_group_is_added_with_its_wiring_and_frame()
    {
        var main = NewMain();
        main.AddMenu.Open(0, 0, 100, 100);
        var tpl = main.Palette.Groups.SelectMany(g => g.Items).First(i => i.TypeId.StartsWith("template:"));
        main.AddMenu.Choose(tpl);
        Assert.True(main.Canvas.Nodes.Count >= 2);
        Assert.NotEmpty(main.Canvas.Frames);
    }

    [Fact]
    public void Opening_the_menu_clears_any_search_text_left_in_the_palette()
    {
        var main = NewMain();
        main.Palette.Query = "blur";
        main.AddMenu.Open(0, 0, 0, 0);
        Assert.Equal("", main.Palette.Query);
        Assert.Equal(main.Palette.Groups.Count, main.AddMenu.Groups.Count);
    }
}

public class LiveCommandTests
{
    [Fact]
    public void The_command_text_follows_every_edit_without_pressing_anything()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        c.UiInvoke = a => _ui.Enqueue(a);                    // like the real window: the work lands on the "UI thread" (this one), never beside an edit
        var exec = new ExecutionViewModel(c, new BackgroundMediaInfo(null)) { LiveDelayMs = 0 };
        Pump();
        Assert.Contains("Add an output node", exec.CommandText);

        var i = c.Add(MediaInput, 0, 0, ("path", "in.mp4"));
        var e = c.Add(ClipExport, 600, 0, ("folder", "/r"), ("name", "a.mp4"));
        c.Wire(i.Out("clip"), e.In("clip"));
        Until(() => exec.CommandText.Contains("/r/a.mp4"));
        Assert.Contains("ffmpeg", exec.CommandText);

        c.Editor.SetSetting(e.Id, "name", "b.mp4");
        Until(() => exec.CommandText.Contains("/r/b.mp4"));
        Assert.DoesNotContain("/r/a.mp4", exec.CommandText);

        c.Editor.SetSetting(e.Id, "name", "");
        Until(() => !exec.CommandText.Contains("/r/b.mp4"));
        Assert.True(exec.CommandText.Contains("output name"), exec.CommandText);
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _ui = new();
    private void Pump() { while (_ui.TryDequeue(out var a)) a(); }

    private void Until(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        Pump();
        while (!done() && DateTime.UtcNow < until) { Thread.Sleep(10); Pump(); }
        Assert.True(done());
    }
}

/// <summary>Settings that only make sense in Developer (Export) mode must not appear in Studio mode.</summary>
public class ExportOnlySettingTests
{
    private static readonly string[] Assumed = { "assumeVideo", "assumeAudio", "assumeWidth", "assumeHeight", "assumeFps", "assumeSampleRate" };

    [Fact]
    public void Media_input_hides_its_assumed_values_in_studio_mode_and_shows_them_in_developer_mode()
    {
        var c = Ui.NewCanvas();
        c.Mode = WorkflowMode.Local;
        var input = c.Add(MediaInput, 0, 0, ("path", "in.mp4"));
        Assert.Equal(new[] { "path" }, input.Settings.Select(s => s.Id).ToArray());
        Assert.Empty(input.AdvancedSettings);                        // so no empty "Advanced" section either

        c.Mode = WorkflowMode.Export;
        Assert.Equal(6, input.AdvancedSettings.Count);
        foreach (var id in Assumed) Assert.True(input.Settings.Any(s => s.Id == id), id);

        c.Mode = WorkflowMode.Local;
        Assert.Empty(input.AdvancedSettings);
    }

    [Fact]
    public void Values_typed_in_developer_mode_survive_a_trip_through_studio_mode()
    {
        var c = Ui.NewCanvas();
        c.Mode = WorkflowMode.Export;
        var input = c.Add(MediaInput, 0, 0, ("path", "in.mp4"), ("assumeWidth", 1280), ("assumeHeight", 720));
        c.Mode = WorkflowMode.Local;
        c.Mode = WorkflowMode.Export;
        var w = input.Settings.First(s => s.Id == "assumeWidth");
        Assert.Equal("1280", Convert.ToString(c.Workflow.Nodes.First(n => n.Id == input.Id).Settings["assumeWidth"], System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotNull(w);
    }

    [Fact]
    public void Image_input_hides_its_assumed_size_in_studio_mode()
    {
        var c = Ui.NewCanvas();
        c.Mode = WorkflowMode.Local;
        var image = c.Add(ExtendedNodeIds.ImageInput, 0, 0, ("path", "logo.png"));
        Assert.DoesNotContain(image.Settings, s => s.Id is "assumeWidth" or "assumeHeight");
        c.Mode = WorkflowMode.Export;
        Assert.Contains(image.Settings, s => s.Id == "assumeWidth");
        Assert.Contains(image.Settings, s => s.Id == "assumeHeight");
    }
}
