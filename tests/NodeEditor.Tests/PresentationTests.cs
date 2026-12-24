using NodeEditor.Core.Documentation;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Validation;
using NodeEditor.Media.Capabilities;
using NodeEditor.Presentation;
using Xunit;

namespace NodeEditor.Tests;

internal static class Ui
{
    public static readonly DocumentationCatalog Docs = DocumentationCatalog.LoadEmbedded();

    public static CanvasViewModel NewCanvas(WorkflowMode mode = WorkflowMode.Export, BackgroundMediaInfo? media = null)
    {
        var wf = new Workflow();
        wf.Target.Mode = mode;
        var editor = new WorkflowEditor(wf, Fx.Catalog);
        return new CanvasViewModel(editor, Fx.Catalog, new HelpService(Docs), media ?? new BackgroundMediaInfo(null));
    }

    public static NodeViewModel Add(this CanvasViewModel c, string type, double x = 0, double y = 0, params (string, object?)[] settings)
    {
        var vm = c.AddNode(type, x, y)!;
        foreach (var (k, v) in settings) c.Editor.SetSetting(vm.Id, k, v);
        return vm;
    }

    public static PortViewModel Out(this NodeViewModel n, string id) => n.Outputs.Single(p => p.Id == id);
    public static PortViewModel In(this NodeViewModel n, string id) => n.Inputs.Single(p => p.Id == id);

    public static ConnectResult Wire(this CanvasViewModel c, PortViewModel from, PortViewModel to)
    {
        c.BeginConnection(from, from.X, from.Y);
        return c.CompleteConnection(to)!;
    }
}

public class CanvasTests
{
    [Fact]
    public void Nodes_ports_and_connections_have_consistent_geometry()
    {
        var c = Ui.NewCanvas();
        var input = c.Add("media.input", 10, 20);
        var trim = c.Add("clip.trim", 400, 60);
        Assert.True(c.Wire(input.Out("clip"), trim.In("clip")).Success);

        Assert.Equal(2, c.Nodes.Count);
        Assert.Equal(1, c.Connections.Count);

        var clipOut = input.Out("clip");
        var (ax, ay) = NodeLayout.PortAnchor(10, 20, clipOut.Index, false);
        Assert.Equal(ax, clipOut.X, 0.001);
        Assert.Equal(ay, clipOut.Y, 0.001);
        Assert.Equal(10 + NodeLayout.Width, clipOut.X, 0.001);

        var line = c.Connections[0];
        Assert.False(line.IsBroken);
        Assert.Equal(clipOut.X, line.X1, 0.001);
        Assert.Equal(clipOut.Y, line.Y1, 0.001);
        Assert.Equal(trim.In("clip").X, line.X2, 0.001);
        Assert.Equal(trim.In("clip").Y, line.Y2, 0.001);
        Assert.True(line.C1X > line.X1 && line.C2X < line.X2, "curve should leave the output rightwards and enter the input from the left");

        Assert.True(clipOut.IsConnected);
        Assert.True(trim.In("clip").IsConnected);
        Assert.Equal(1, input.Outputs.Count(p => p.IsConnected));      // only the clip socket is wired

        // Hit testing agrees with the geometry that is drawn.
        Assert.True(c.PortAt(clipOut.X + 2, clipOut.Y - 1) == clipOut);
        Assert.Null(c.PortAt(clipOut.X + 60, clipOut.Y));
        Assert.True(c.NodeAt(15, 30) == input);
    }

    [Fact]
    public void Clicking_near_a_connection_line_finds_it_and_far_away_does_not()
    {
        var c = Ui.NewCanvas();
        var a = c.Add("media.input", 0, 0);
        var t = c.Add("clip.trim", 500, 200);
        c.Wire(a.Out("clip"), t.In("clip"));
        var line = c.Connections[0];

        Assert.True(c.ConnectionAt(line.X1 + 1, line.Y1 + 1) == line);
        Assert.True(c.ConnectionAt(line.X2 - 1, line.Y2) == line);
        var midX = (line.X1 + line.X2) / 2; var midY = (line.Y1 + line.Y2) / 2;   // a symmetric S-curve passes through its midpoint
        Assert.True(c.ConnectionAt(midX, midY, 3) == line);
        Assert.Null(c.ConnectionAt(midX, midY + 80));

        c.DeleteConnection(line);
        Assert.Equal(0, c.Connections.Count);
    }

    [Fact]
    public void The_renderer_is_told_to_redraw_for_every_visible_change()
    {
        var c = Ui.NewCanvas();
        var redraws = 0;
        c.Invalidated += () => redraws++;
        var a = c.Add("media.input", 0, 0);       Assert.True(redraws > 0);
        var n = redraws; c.Select(null);          Assert.True(redraws > n);
        n = redraws; c.BeginConnection(a.Out("clip"), 0, 0); Assert.True(redraws > n);
        n = redraws; c.UpdateConnection(5, 5, null);         Assert.True(redraws > n);
        n = redraws; c.CancelConnection();                    Assert.True(redraws > n);
        n = redraws; c.Editor.SetSetting(a.Id, "path", "x"); Assert.True(redraws > n);
    }

    [Fact]
    public void Moving_nodes_follows_the_drag_and_is_one_undo_step()
    {
        var c = Ui.NewCanvas();
        var a = c.Add("media.input", 0, 0);
        var b = c.Add("clip.trim", 300, 0);
        c.Wire(a.Out("clip"), b.In("clip"));
        c.Select(a);
        c.Select(b, additive: true);

        c.BeginMove();
        for (var i = 0; i < 10; i++) c.MoveBy(5, 3);
        c.EndMove();

        Assert.Equal(50, a.X, 0.001); Assert.Equal(30, a.Y, 0.001);
        Assert.Equal(350, b.X, 0.001);
        Assert.Equal(a.Out("clip").X, c.Connections[0].X1, 0.001);

        c.Undo();
        Assert.Equal(0, a.X, 0.001); Assert.Equal(300, b.X, 0.001);
        c.Redo();
        Assert.Equal(50, a.X, 0.001);
    }

    [Fact]
    public void A_click_without_movement_adds_no_undo_step()
    {
        var c = Ui.NewCanvas();
        var a = c.Add("media.input");
        var undoName = c.UndoName;
        c.Select(a);
        c.BeginMove(); c.EndMove();
        Assert.Equal(undoName, c.UndoName);
    }

    [Fact]
    public void Selection_supports_click_additive_rubber_band_and_select_all()
    {
        var c = Ui.NewCanvas();
        var a = c.Add("media.input", 0, 0);
        var b = c.Add("clip.trim", 500, 0);
        var d = c.Add("clip.export", 1000, 0);

        c.Select(a); Assert.Equal(1, c.SelectedNodes.Count);
        c.Select(b, additive: true); Assert.Equal(2, c.SelectedNodes.Count);
        c.Select(b, additive: true); Assert.Equal(1, c.SelectedNodes.Count);   // toggles off
        c.SelectInRect(450, -10, 1100, 50);
        Assert.False(a.IsSelected); Assert.True(b.IsSelected); Assert.True(d.IsSelected);
        c.SelectAll(); Assert.Equal(3, c.SelectedNodes.Count);
        c.ClearSelection(); Assert.Equal(0, c.SelectedNodes.Count);
    }

    [Fact]
    public void Deleting_selected_nodes_removes_their_connections_and_undo_brings_everything_back()
    {
        var c = Ui.NewCanvas();
        var a = c.Add("media.input", 0, 0);
        var b = c.Add("clip.trim", 300, 0);
        var d = c.Add("clip.export", 600, 0);
        c.Wire(a.Out("clip"), b.In("clip")); c.Wire(b.Out("clip"), d.In("clip"));

        c.Select(b); c.DeleteSelection();
        Assert.Equal(2, c.Nodes.Count); Assert.Equal(0, c.Connections.Count);
        Assert.False(a.Out("clip").IsConnected);

        c.Undo();
        Assert.Equal(3, c.Nodes.Count); Assert.Equal(2, c.Connections.Count);
        Assert.True(a.Out("clip").IsConnected);
    }

    [Fact]
    public void Duplicate_copies_nodes_and_selects_the_copies()
    {
        var c = Ui.NewCanvas();
        var a = c.Add("media.input", 0, 0, ("path", "x.mp4"));
        c.Select(a); c.DuplicateSelection();
        Assert.Equal(2, c.Nodes.Count);
        Assert.Equal(1, c.SelectedNodes.Count);
        Assert.False(c.SelectedNodes[0] == a);
        Assert.Equal("x.mp4", (string)c.SelectedNodes[0].Node.Settings["path"]!);
    }

    [Fact]
    public void Dragging_a_connection_lights_up_compatible_and_incompatible_sockets_with_reasons()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);          // Developer mode: the node declares its own stream sockets
        var input = c.Add("media.input", 0, 0);
        var selectVideo = c.Add("stream.select_video", 300, 0);
        var export = c.Add("clip.export", 300, 200);

        var source = input.Out("video");
        c.BeginConnection(source, source.X, source.Y);
        Assert.Equal(PortDragState.Source, source.DragState);
        Assert.Equal(PortDragState.Compatible, selectVideo.In("collection").DragState);
        Assert.Equal(PortDragState.Incompatible, export.In("clip").DragState);
        Assert.Equal(PortDragState.Incompatible, input.Out("audio").DragState);   // outputs can't take a connection

        c.UpdateConnection(export.In("clip").X, export.In("clip").Y, export.In("clip"));
        Assert.False(c.Draft!.Feedback!.CanConnect);
        Assert.True(c.Draft.Feedback.Message.Length > 20, c.Draft.Feedback.Message);
        Assert.Contains("Export Clip", c.Status);

        c.UpdateConnection(0, 0, selectVideo.In("collection"));
        Assert.True(c.Draft.Feedback!.CanConnect);

        // Drop on the incompatible socket: nothing is created and the reason is in the status line.
        c.UpdateConnection(0, 0, export.In("clip"));
        var failed = c.CompleteConnection(export.In("clip"));
        Assert.False(failed!.Success);
        Assert.Equal(0, c.Connections.Count);
        Assert.Contains("Export Clip", c.Status);
        Assert.Null(c.Draft);
        Assert.Equal(PortDragState.None, selectVideo.In("collection").DragState);
    }

    [Fact]
    public void Only_output_sockets_start_a_connection_and_an_unconnected_input_does_nothing()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var input = c.Add("media.input", 0, 0);
        var selectAudio = c.Add("stream.select_audio", 300, 0);

        // An input with nothing on it starts nothing.
        Assert.False(c.BeginConnection(selectAudio.In("collection"), 0, 0));
        Assert.Null(c.Draft);

        // Start at the output, end at the input.
        Assert.True(c.BeginConnection(input.Out("audio"), 0, 0));
        Assert.Equal(PortDragState.Compatible, selectAudio.In("collection").DragState);
        var result = c.CompleteConnection(selectAudio.In("collection"));
        Assert.True(result!.Success);
        Assert.Equal(1, c.Connections.Count);
        Assert.True(c.Connections[0].From == input.Out("audio"));
    }

    [Fact]
    public void Connecting_to_an_occupied_single_input_says_it_replaces_and_undo_restores()
    {
        var c = Ui.NewCanvas();
        var a = c.Add("media.input", 0, 0);
        var b = c.Add("media.input", 0, 300);
        var trim = c.Add("clip.trim", 400, 0);
        c.Wire(a.Out("clip"), trim.In("clip"));

        c.BeginConnection(b.Out("clip"), 0, 0);
        c.UpdateConnection(0, 0, trim.In("clip"));
        Assert.Contains("replaces", c.Draft!.Feedback!.Hint);
        c.CompleteConnection(trim.In("clip"));
        Assert.Equal(1, c.Connections.Count);
        Assert.True(c.Connections[0].From == b.Out("clip"));

        c.Undo();
        Assert.True(c.Connections.Single().From == a.Out("clip"));
    }

    [Fact]
    public void Live_feedback_always_agrees_with_what_the_editor_would_actually_do()
    {
        var c = Ui.NewCanvas();
        var nodes = Fx.Catalog.All.Select((d, i) => c.Add(d.TypeId, i * 250, 0)).ToList();
        var outputs = nodes.SelectMany(n => n.Outputs).ToList();
        var inputs = nodes.SelectMany(n => n.Inputs).ToList();
        Assert.True(outputs.Count > 10 && inputs.Count > 10);

        var disagreements = new List<string>();
        foreach (var o in outputs)
            foreach (var i in inputs)
            {
                var predicted = c.Evaluate(o, i);
                var actual = i.IsDynamicAdd && !o.IsDynamicAdd ? c.Editor.TryConnectNewInput(o.Owner.Id, o.Id, i.Owner.Id)
                           : o.IsDynamicAdd && !i.IsDynamicAdd ? (o.DasFamily is null ? new ConnectResult(false) : c.Editor.TryConnectNewOutput(o.Owner.Id, o.DasFamily, i.Owner.Id, i.Id))
                           : o.IsDynamicAdd || i.IsDynamicAdd ? new ConnectResult(false)
                           : c.Editor.TryConnectWithBridge(o.Owner.Id, o.Id, i.Owner.Id, i.Id, out _);
                if (predicted.CanConnect != actual.Success)
                    disagreements.Add($"{o.Owner.TypeName}.{o.Id} -> {i.Owner.TypeName}.{i.Id}: predicted {predicted.CanConnect}, editor {actual.Success}");
                if (actual.Success) c.Editor.Undo();
            }
        Assert.True(disagreements.Count == 0, string.Join("\n", disagreements));
    }

    [Fact]
    public void Problems_show_on_the_node_and_in_the_issue_list_and_clear_when_fixed()
    {
        var c = Ui.NewCanvas();
        var input = c.Add("media.input", 0, 0, ("path", "in.mp4"));
        var export = c.Add("clip.export", 400, 0, ("path", "out.mp4"));

        Assert.Equal(Severity.Error, export.Severity);
        Assert.True(c.ErrorCount > 0);
        Assert.True(c.Issues.Any(i => i.NodeId == export.Id && i.NodeTitle == "Export Clip"));
        Assert.True(export.DiagnosticSummary.Length > 0);

        c.Wire(input.Out("clip"), export.In("clip"));
        Assert.True(export.Severity is null or Severity.Info, $"{export.Severity}: {export.DiagnosticSummary}");
        Assert.Equal(0, c.ErrorCount);
    }

    [Fact]
    public void Unknown_node_types_stay_visible_and_their_connections_do_not_crash_the_canvas()
    {
        var wf = new Workflow();
        var known = wf.AddNode(new NodeInstance { TypeId = "media.input", X = 0, Y = 0 });
        var future = wf.AddNode(new NodeInstance { TypeId = "video.overlay_v9", X = 300, Y = 0, Label = "My overlay" });
        wf.AddConnection(known.Id, "clip", future.Id, "base");

        var c = new CanvasViewModel(new WorkflowEditor(wf, Fx.Catalog), Fx.Catalog, new HelpService(Ui.Docs), new BackgroundMediaInfo(null));
        var vm = c.Nodes.Single(n => n.Id == future.Id);
        Assert.True(vm.IsUnknown);
        Assert.Equal("My overlay", vm.Title);
        Assert.Contains("kept", vm.Quick);
        Assert.Equal(0, vm.Inputs.Count);
        Assert.True(c.Connections.Single().IsBroken);
        Assert.Equal(2, wf.Nodes.Count);
    }

    [Fact]
    public void Concat_ports_follow_the_clip_count_setting()
    {
        var c = Ui.NewCanvas();
        var cat = c.Add("clip.concat", 0, 0);
        var before = cat.Inputs.Count(p => !p.Definition.IsValue && !p.IsDynamicAdd);
        c.Editor.SetSetting(cat.Id, "inputCount", before + 2);
        var clips = cat.Inputs.Where(p => !p.Definition.IsValue && !p.IsDynamicAdd).ToList();
        Assert.Equal(before + 2, clips.Count);
        Assert.True(cat.Height > NodeLayout.HeightFor(before));
        Assert.True(clips.Last().Y > clips.First().Y);
    }

    [Fact]
    public void Switching_mode_changes_the_target_and_nothing_else()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var a = c.Add("media.input", 0, 0, ("path", "in.mp4"));
        var e = c.Add("clip.export", 300, 0, ("path", "out.mp4"));
        c.Wire(a.Out("clip"), e.In("clip"));
        var before = WorkflowSerializer.ToJson(c.Workflow).Replace("\"local\"", "\"X\"").Replace("\"export\"", "\"X\"");

        c.Mode = WorkflowMode.Export;
        Assert.Equal(WorkflowMode.Export, c.Workflow.Target.Mode);
        var after = WorkflowSerializer.ToJson(c.Workflow).Replace("\"local\"", "\"X\"").Replace("\"export\"", "\"X\"");
        Assert.Equal(before, after);
        c.Mode = WorkflowMode.Local;
        Assert.Equal(WorkflowMode.Local, c.Workflow.Target.Mode);
    }

    [Fact]
    public void Hover_text_comes_from_the_documentation_for_nodes_and_ports()
    {
        var c = Ui.NewCanvas();
        var trim = c.Add("clip.trim");
        Assert.Contains("part of a clip", trim.Quick);
        Assert.Contains("Media Clip", trim.In("clip").Tooltip);
        Assert.Contains("cut", trim.In("clip").Tooltip);
    }

    [SkippableFact]
    public void Probing_happens_in_the_background_and_then_revalidates()
    {
        TestMedia.RequireFfmpeg();
        var multi = TestMedia.Multi();
        var media = new BackgroundMediaInfo(new NodeEditor.Media.Probing.FfprobeRunner(TestMedia.Ffprobe));
        var c = Ui.NewCanvas(WorkflowMode.Local, media);

        var input = c.Add("media.input", 0, 0, ("path", multi));
        var pick = c.Add("stream.select_audio", 300, 0, ("mode", "position"), ("value", "9"));
        Assert.Equal(new[] { "clip" }, input.Outputs.Select(p => p.Id).ToArray());          // Studio mode: nothing to show until the file is known

        media.EnsureAsync(multi).GetAwaiter().GetResult();   // what the background request does
        Assert.NotNull(media.Get(multi));
        c.Refresh();
        Assert.True(input.Outputs.Any(p => p.Id == "audio") && input.Outputs.Any(p => p.Id == "video"), "the sockets now match the file: it has picture and sound");
        c.Wire(input.Out("audio"), pick.In("collection"));
        c.Revalidate();
        Assert.True(c.Report.Items.Any(d => d.NodeId == pick.Id && d.Severity == Severity.Error),
            "selecting audio track 9 of a two-track file should be an error once the file is known:\n" + string.Join("\n", c.Report.Items));
        c.Editor.SetSetting(pick.Id, "value", "2");
        Assert.True(!c.Report.Items.Any(d => d.NodeId == pick.Id && d.Severity == Severity.Error), string.Join("\n", c.Report.Items));
    }
}

public class InspectorTests
{
    [Fact]
    public void Settings_appear_and_disappear_with_the_choices_that_control_them()
    {
        var c = Ui.NewCanvas();
        var trim = c.Add("clip.trim");
        var inspector = new InspectorViewModel(c);

        c.ClearSelection();
        Assert.Equal("Select a node to see and change its settings.", inspector.Message);
        c.Select(trim);
        Assert.True(inspector.HasSubject);
        var ids = inspector.Settings.Select(s => s.Id).ToList();
        Assert.Contains("start", ids); Assert.DoesNotContain("startFrame", ids);

        c.Editor.SetSetting(trim.Id, "unit", "frames");
        ids = inspector.Settings.Select(s => s.Id).ToList();
        Assert.Contains("startFrame", ids); Assert.DoesNotContain("start", ids);
    }

    [Fact]
    public void Typing_a_value_changes_the_workflow_once_and_bad_input_is_refused_with_a_reason()
    {
        var c = Ui.NewCanvas();
        var scale = c.Add("video.scale");
        var inspector = new InspectorViewModel(c);
        c.Select(scale);
        var width = inspector.Settings.Single(s => s.Id == "width");

        width.Text = "1280";
        Assert.Equal(1280L, Convert.ToInt64(scale.Node.Settings["width"]));
        var undo = c.UndoName;
        width.Text = "1280";                       // same value: no new undo step
        Assert.Equal(undo, c.UndoName);

        width.Text = "wide";
        Assert.True(width.HasError);
        Assert.Contains("whole number", width.Error);
        Assert.True(width.IsText && !width.IsBool && !width.IsChoice);
        Assert.Equal(1280L, Convert.ToInt64(scale.Node.Settings["width"]));
        width.Text = "640";
        Assert.False(width.HasError);

        width.Text = "";                           // clearing a number means "use the default", never "nothing"
        Assert.False(width.HasError);
        Assert.True(width.IsDefault);
        width.Text = "640";

        width.Reset();
        Assert.True(width.IsDefault);
        c.Undo();
        Assert.Equal("640", width.Text);
    }

    [Fact]
    public void Controls_that_do_not_apply_to_a_setting_cannot_write_to_it()
    {
        // Regression: a view binding every control to every setting let hidden combo boxes and check boxes
        // write null/false over real values (Quality became 0, Audio bitrate became empty) on selection.
        var c = Ui.NewCanvas();
        var export = c.Add("clip.export");
        var inspector = new InspectorViewModel(c);
        c.Select(export);
        var undo = c.UndoName;

        var quality = inspector.Settings.Single(s => s.Id == "quality");
        var bitrate = inspector.Settings.Single(s => s.Id == "audioBitrate");
        var codec = inspector.Settings.Single(s => s.Id == "videoCodec");

        quality.SelectedChoice = null!; quality.SelectedChoice = "x"; quality.BoolValue = false; quality.BoolValue = true;
        bitrate.SelectedChoice = null!; bitrate.BoolValue = true;
        codec.SelectedChoice = null!;            // an empty combo box
        codec.SelectedChoice = "not-a-codec";    // a value that is not one of the choices
        codec.BoolValue = true;

        Assert.Equal("20", quality.Text);
        Assert.Equal("192k", bitrate.Text);
        Assert.Equal("libx264", codec.SelectedChoice);
        Assert.Equal(undo, c.UndoName);

        codec.SelectedChoice = "libx265";       // a genuine choice still works
        Assert.Equal("libx265", codec.SelectedChoice);
    }

    [Fact]
    public void Choices_carry_help_and_encoder_availability_follows_the_mode_and_capabilities()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var export = c.Add("clip.export");
        var inspector = new InspectorViewModel(c);
        c.Select(export);
        c.Capabilities = new FfmpegCapabilities { Version = "6.1", Encoders = new HashSet<string> { "libx264" } };
        c.Editor.SetSetting(export.Id, "path", "o.mp4");   // forces an in-place refresh

        var codec = inspector.Settings.Single(s => s.Id == "videoCodec" || s.Definition.ChoiceGroup == "video-codec");
        var h264 = codec.Choices.Single(x => x.Value == "libx264");
        var h265 = codec.Choices.Single(x => x.Value == "libx265");
        Assert.Contains("compatible", h264.Quick);
        Assert.Contains("includes the 'libx264'", h264.Tooltip);
        Assert.Contains("does not include the 'libx265'", h265.Tooltip);

        c.Mode = WorkflowMode.Export;
        c.Editor.SetSetting(export.Id, "path", "p.mp4");
        Assert.Contains("cannot be checked", codec.Choices.Single(x => x.Value == "libx264").Tooltip);
    }

    [Fact]
    public void Several_selected_nodes_show_a_message_and_labels_can_be_renamed()
    {
        var c = Ui.NewCanvas();
        var a = c.Add("media.input"); var b = c.Add("clip.trim");
        var inspector = new InspectorViewModel(c);
        c.SelectAll();
        Assert.False(inspector.HasSubject);
        Assert.Contains("2 nodes selected", inspector.Message);

        c.Select(b);
        inspector.Label = "Intro cut";
        Assert.Equal("Intro cut", b.Title);
        inspector.Label = "";
        Assert.Equal("Trim Clip", b.Title);
    }
}

public class PaletteAndDocumentTests
{
    [Fact]
    public void The_palette_lists_every_node_and_searches_by_name_keyword_and_category()
    {
        var palette = new PaletteViewModel(Fx.Catalog, new HelpService(Ui.Docs));
        Assert.Equal(Fx.Catalog.All.Count(), palette.MatchCount);
        Assert.True(palette.Groups.Count >= 5);

        palette.Query = "trim";
        Assert.Equal("clip.trim", palette.Groups.SelectMany(g => g.Items).First().TypeId);
        Assert.True(palette.Groups.SelectMany(g => g.Items).All(i => i.Quick.Length > 10));

        palette.Query = "zzzz-nothing";
        Assert.Equal(0, palette.MatchCount);
        palette.Query = "";
        Assert.Equal(Fx.Catalog.All.Count(), palette.MatchCount);
    }

    [Fact]
    public void Save_and_open_round_trip_with_dirty_tracking_and_no_leftover_temp_file()
    {
        var main = new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null));
        Assert.False(main.IsDirty);
        var a = main.Canvas.Add("media.input", 5, 6, ("path", "in.mp4"));
        var e = main.Canvas.Add("clip.export", 300, 6, ("path", "out.mp4"));
        main.Canvas.Wire(a.Out("clip"), e.In("clip"));
        Assert.True(main.IsDirty);
        Assert.Contains("•", main.WindowTitle);

        var dir = Path.Combine(Path.GetTempPath(), "ne-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "project.json");
            main.Save(file);
            Assert.False(main.IsDirty);
            Assert.True(File.Exists(file));
            Assert.False(File.Exists(file + ".tmp"));
            Assert.Equal("project", main.DocumentName);

            main.New();
            Assert.Equal(0, main.Canvas.Nodes.Count);

            main.Open(file);
            Assert.Equal(2, main.Canvas.Nodes.Count);
            Assert.Equal(1, main.Canvas.Connections.Count);
            Assert.False(main.IsDirty);
            Assert.Equal(5, main.Canvas.Nodes[0].X, 0.001);

            main.Canvas.Add("clip.trim");
            Assert.True(main.IsDirty);
            Assert.True(main.UndoCommand.CanExecute(null));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Compile_shows_the_command_in_both_modes_and_running_is_refused_in_export_mode()
    {
        var main = new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null));
        main.Canvas.Mode = WorkflowMode.Export;
        var a = main.Canvas.Add("media.input", 0, 0, ("path", "/data/in.mp4"));
        var t = main.Canvas.Add("clip.trim", 300, 0, ("start", "1"), ("end", "3"));
        var e = main.Canvas.Add("clip.export", 600, 0, ("path", "/data/out.mp4"));
        main.Canvas.Wire(a.Out("clip"), t.In("clip")); main.Canvas.Wire(t.Out("clip"), e.In("clip"));

        var result = main.Execution.Compile();
        Assert.True(result.Success, string.Join("\n", result.Report.Items));
        Assert.Contains("trim=start=1:end=3", main.Execution.CommandText);
        Assert.Contains("/data/out.mp4", main.Execution.CommandText);

        var ran = main.Execution.RunAsync().GetAwaiter().GetResult();
        Assert.False(ran);
        Assert.Contains("Developer mode", main.Execution.Status);
    }

    [Fact]
    public void Without_an_output_node_the_run_panel_says_what_to_add()
    {
        var main = new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null));
        main.Canvas.Add("media.input");
        main.Execution.Compile();
        Assert.Contains("output node", main.Execution.Status);
    }

    [SkippableFact]
    public void Running_from_the_run_panel_probes_inputs_compiles_and_writes_the_file()
    {
        TestMedia.RequireFfmpeg();
        var input = TestMedia.A();
        var output = Path.Combine(TestMedia.WorkDir, "ui-run-" + Guid.NewGuid().ToString("N") + ".mp4");

        var media = new BackgroundMediaInfo(new NodeEditor.Media.Probing.FfprobeRunner(TestMedia.Ffprobe));
        var main = new MainViewModel(Fx.Catalog, Ui.Docs, media);
        main.Canvas.Mode = WorkflowMode.Local;
        var a = main.Canvas.Add("media.input", 0, 0, ("path", input));
        var t = main.Canvas.Add("clip.trim", 300, 0, ("start", "0"), ("duration", "1"));
        var e = main.Canvas.Add("clip.export", 600, 0, ("path", output), ("overwrite", true));
        main.Canvas.Wire(a.Out("clip"), t.In("clip")); main.Canvas.Wire(t.Out("clip"), e.In("clip"));
        main.Execution.FfmpegPath = TestMedia.Ffmpeg;

        var ok = main.Execution.RunAsync().GetAwaiter().GetResult();
        Assert.True(ok, main.Execution.Status + "\n" + main.Execution.Log);
        Assert.Equal("Done.", main.Execution.Status);
        var info = TestMedia.Probe(output);
        Assert.Equal(1.0, info.DurationSeconds ?? 0, 0.15);
        Assert.False(main.Execution.IsRunning);
    }
}

public class RunPanelBatchTests
{
    [SkippableFact]
    public void Several_outputs_and_an_analysis_run_together_from_the_run_panel()
    {
        TestMedia.RequireFfmpeg();
        var input = TestMedia.A();
        var o1 = Path.Combine(TestMedia.WorkDir, "batch1-" + Guid.NewGuid().ToString("N") + ".mp4");
        var o2 = Path.Combine(TestMedia.WorkDir, "batch2-" + Guid.NewGuid().ToString("N") + ".mkv");
        var media = new BackgroundMediaInfo(new NodeEditor.Media.Probing.FfprobeRunner(TestMedia.Ffprobe));
        var main = new MainViewModel(Fx.Catalog, Ui.Docs, media);
        main.Canvas.Mode = WorkflowMode.Local;
        var a = main.Canvas.Add("media.input", 0, 0, ("path", input));
        var t1 = main.Canvas.Add("clip.trim", 300, 0, ("start", "0"), ("duration", "1"));
        var t2 = main.Canvas.Add("clip.trim", 300, 200, ("start", "1"), ("duration", "1"));
        var e1 = main.Canvas.Add("clip.export", 600, 0, ("path", o1), ("overwrite", true));
        var e2 = main.Canvas.Add("clip.export", 600, 200, ("path", o2), ("overwrite", true));
        main.Canvas.Wire(a.Out("clip"), t1.In("clip")); main.Canvas.Wire(t1.Out("clip"), e1.In("clip"));
        main.Canvas.Wire(a.Out("clip"), t2.In("clip")); main.Canvas.Wire(t2.Out("clip"), e2.In("clip"));
        var sel = main.Canvas.Add("clip.audio", 300, 400);
        var vol = main.Canvas.Add("analyze.volume", 600, 400);
        main.Canvas.Wire(a.Out("clip"), sel.In("clip"));
        main.Canvas.Wire(sel.Out("samples"), vol.In("samples"));
        main.Execution.FfmpegPath = TestMedia.Ffmpeg;

        var ok = main.Execution.RunAsync().GetAwaiter().GetResult();
        Assert.True(ok, main.Execution.Status + "\n" + main.Execution.Log);
        Assert.Equal(3, main.Execution.Outcomes.Count);
        Assert.All(main.Execution.Outcomes, o => Assert.Equal(NodeEditor.Ffmpeg.JobState.Succeeded, o.State));
        Assert.Equal(1.0, TestMedia.Probe(o1).DurationSeconds ?? 0, 0.15);
        Assert.Equal(1.0, TestMedia.Probe(o2).DurationSeconds ?? 0, 0.15);
        Assert.NotNull(main.Execution.LastAnalysis);
        Assert.Contains("Peak volume", main.Execution.LogText);
        Assert.Contains("analysis", main.Execution.Status);
    }

    [SkippableFact]
    public void One_broken_output_is_reported_and_the_other_still_finishes()
    {
        TestMedia.RequireFfmpeg();
        var input = TestMedia.A();
        var good = Path.Combine(TestMedia.WorkDir, "good-" + Guid.NewGuid().ToString("N") + ".mp4");
        var blocker = Path.Combine(TestMedia.WorkDir, "not-a-folder-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(blocker, "a file where a folder would have to be");
        var bad = Path.Combine(blocker, "inside", "bad.mp4");      // a folder cannot be made under a file
        var media = new BackgroundMediaInfo(new NodeEditor.Media.Probing.FfprobeRunner(TestMedia.Ffprobe));
        var main = new MainViewModel(Fx.Catalog, Ui.Docs, media);
        main.Canvas.Mode = WorkflowMode.Local;
        var a = main.Canvas.Add("media.input", 0, 0, ("path", input));
        var t = main.Canvas.Add("clip.trim", 300, 0, ("start", "0"), ("duration", "1"));
        var e1 = main.Canvas.Add("clip.export", 600, 0, ("path", good), ("overwrite", true));
        var e2 = main.Canvas.Add("clip.export", 600, 200, ("path", bad), ("overwrite", true));
        main.Canvas.Wire(a.Out("clip"), t.In("clip")); main.Canvas.Wire(t.Out("clip"), e1.In("clip")); main.Canvas.Wire(t.Out("clip"), e2.In("clip"));
        main.Execution.FfmpegPath = TestMedia.Ffmpeg;

        var ok = main.Execution.RunAsync().GetAwaiter().GetResult();
        Assert.False(ok);
        Assert.True(File.Exists(good));
        Assert.Contains("failed", main.Execution.Status + main.Execution.LogText);
        Assert.Equal(1, main.Execution.Outcomes.Count(o => o.State == NodeEditor.Ffmpeg.JobState.Failed));
    }
}

public class ShellContractTests
{
    [Fact]
    public void Everything_a_window_binds_to_exists_with_the_expected_help()
    {
        var main = new MainViewModel(Fx.Catalog, Ui.Docs, new BackgroundMediaInfo(null));
        Assert.Contains("Export builds commands", main.ModeHelp);
        main.Canvas.IsExportMode = true;
        Assert.Equal(WorkflowMode.Export, main.Canvas.Mode);
        main.Canvas.IsExportMode = false;
        Assert.Equal(WorkflowMode.Local, main.Canvas.Mode);

        main.Canvas.Mode = WorkflowMode.Export;   // Local mode would insist the input file exists
        var seen = new List<string>();
        main.Execution.PropertyChanged += (_, e) => seen.Add(e.PropertyName ?? "");
        var a = main.Canvas.Add("media.input", 0, 0, ("path", "in.mp4"));
        var e = main.Canvas.Add("clip.export", 300, 0, ("path", "out.mp4"));
        main.Canvas.Wire(a.Out("clip"), e.In("clip"));
        main.Execution.Compile();
        Assert.Contains("CommandText", seen);
        Assert.Contains("Status", seen);
    }
}
