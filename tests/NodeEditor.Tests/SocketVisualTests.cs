using NodeEditor.Core.Graph;
using NodeEditor.Core.Sockets;
using NodeEditor.Media;
using NodeEditor.Presentation;
using Xunit;

namespace NodeEditor.Tests;

public class SocketAppearanceTests
{
    [Fact]
    public void Every_specified_socket_type_has_its_exact_colour_name_and_shape()
    {
        var table = new (string Key, string Name, string Hex, SocketShape Shape)[]
        {
            ("clip", "Media Clip", "#A875D0", SocketShape.Circle),
            ("video-streams", "Combined Video Streams", "#0F0C88", SocketShape.Diamond),
            ("video-stream", "Single Video Stream", "#0F0C88", SocketShape.Circle),
            ("audio-streams", "Combined Audio Streams", "#27A65B", SocketShape.Diamond),
            ("audio-stream", "Single Audio Stream", "#27A65B", SocketShape.Circle),
            ("video-frames", "Video Frames", "#13D1CA", SocketShape.Diamond),
            ("video-frame", "Single Video Frame", "#13D1CA", SocketShape.Circle),
            ("subtitle-stream", "Subtitle", "#FFCC33", SocketShape.Circle),
            ("data-stream", "Data Stream", "#5C0000", SocketShape.Circle),
            ("chapters", "Chapters", "#FF0000", SocketShape.Diamond),
            ("metadata", "Metadata", "#66612E", SocketShape.Circle),
            ("attachment", "Attachment", "#CC0033", SocketShape.Circle),
            ("online-stream", "Online Stream", "#5AA0FF", SocketShape.Circle),
        };
        foreach (var (key, name, hex, shape) in table)
        {
            var a = SocketAppearances.Find(key)!;
            Assert.NotNull(a);
            Assert.Equal(name, a.DisplayName); Assert.Equal(hex, a.ColorHex); Assert.Equal(shape, a.Shape);
            // Shape follows cardinality, never direction.
            Assert.Equal(shape == SocketShape.Diamond ? Cardinality.Many : Cardinality.One, a.Cardinality);
        }
    }

    [Fact]
    public void Types_in_the_graph_map_to_the_right_definitions()
    {
        Assert.Equal("clip", SocketType.Clip.Appearance.Key);
        Assert.Equal("video-streams", SocketType.Collection(MediaKind.Video).Appearance.Key);
        Assert.Equal("video-stream", SocketType.Stream(MediaKind.Video).Appearance.Key);
        Assert.Equal("audio-streams", SocketType.Collection(MediaKind.Audio).Appearance.Key);
        Assert.Equal("audio-stream", SocketType.Stream(MediaKind.Audio).Appearance.Key);
        Assert.Equal("video-frames", SocketType.DecodedVideo.Appearance.Key);
        Assert.Equal("chapters", SocketType.Chapters.Appearance.Key);
        Assert.Equal("metadata", SocketType.Metadata.Appearance.Key);
        Assert.Equal(SocketShape.Diamond, SocketType.Collection(MediaKind.Subtitle).Appearance.Shape);
        Assert.Equal(SocketShape.Circle, SocketType.Stream(MediaKind.Subtitle).Appearance.Shape);
        // The same colour on single and combined versions of one kind: the shape alone says one or many.
        Assert.Equal(SocketType.Stream(MediaKind.Video).Appearance.ColorHex, SocketType.Collection(MediaKind.Video).Appearance.ColorHex);
        Assert.Equal(SocketType.Stream(MediaKind.Audio).Appearance.ColorHex, SocketType.Collection(MediaKind.Audio).Appearance.ColorHex);
        Assert.Equal(SocketType.Stream(MediaKind.Subtitle).Appearance.ColorHex, SocketType.Collection(MediaKind.Subtitle).Appearance.ColorHex);
        Assert.Equal(SocketType.Stream(MediaKind.Data).Appearance.ColorHex, SocketType.Collection(MediaKind.Data).Appearance.ColorHex);
        Assert.Equal(SocketType.Stream(MediaKind.Attachment).Appearance.ColorHex, SocketType.Collection(MediaKind.Attachment).Appearance.ColorHex);
        Assert.Equal(SocketType.Clip.Appearance.DisplayName, SocketType.Clip.DisplayName);
    }

    [Fact]
    public void Colours_are_unique_per_kind_so_neighbouring_sockets_can_be_told_apart()
    {
        var kinds = new[] { SocketAppearances.MediaClip, SocketAppearances.CombinedVideo, SocketAppearances.CombinedAudio,
            SocketAppearances.VideoFrames, SocketAppearances.Subtitle, SocketAppearances.DataStream, SocketAppearances.Chapters,
            SocketAppearances.Metadata, SocketAppearances.Attachments, SocketAppearances.OnlineStream };
        Assert.Equal(kinds.Length, kinds.Distinct().Count());
    }

    [Fact]
    public void Only_the_palest_colour_asks_for_an_outline_and_tooltips_name_type_and_cardinality()
    {
        Assert.True(SocketAppearances.Find("any-stream")!.NeedsOutline);
        Assert.False(SocketAppearances.Find("attachment")!.NeedsOutline);
        Assert.True(SocketAppearances.Find("video-stream")!.IsDark);          // deep navy and dark red get a pale rim instead
        Assert.True(SocketAppearances.Find("data-stream")!.IsDark);
        Assert.False(SocketAppearances.Find("clip")!.IsDark);
        Assert.False(SocketAppearances.Find("clip")!.NeedsOutline);
        var tip = SocketAppearances.Find("video-streams")!.Tooltip;
        Assert.Contains("Combined Video Streams", tip); Assert.Contains("Collection", tip);
        Assert.Contains("Individual", SocketAppearances.Find("video-stream")!.Tooltip);
    }

    [Fact]
    public void New_types_and_rules_can_be_added_without_touching_a_node_and_removed_again()
    {
        try
        {
            SocketAppearances.Register(new SocketAppearance("test-type", "Test Type", "#123456", SocketShape.Diamond, Cardinality.Many, "x"));
            SocketAppearances.AddRule(t => t.Form == DataForm.Chapters, "test-type");
            Assert.Equal("Test Type", SocketType.Chapters.DisplayName);
        }
        finally { SocketAppearances.ResetRules(); }
        Assert.Equal("Chapters", SocketType.Chapters.DisplayName);
    }

    [Fact]
    public void The_colours_do_not_change_which_connections_are_allowed()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var input = c.Add("media.input", 0, 0); var trim = c.Add("clip.trim", 500, 0);
        Assert.True(c.Wire(input.Out("clip"), trim.In("clip")).Success);
        var export = c.Add("clip.export", 1000, 0);
        // A single video stream still cannot feed a clip input.
        Assert.False(c.Wire(input.Out("video"), export.In("clip")).Success);
    }

    [Fact]
    public void A_line_takes_the_colour_of_the_sockets_it_joins()
    {
        var c = Ui.NewCanvas();
        var a = c.Add("media.input", 0, 0); var b = c.Add("clip.trim", 500, 0);
        c.Wire(a.Out("clip"), b.In("clip"));
        Assert.Equal(SocketAppearances.MediaClip, c.Connections.Single().Appearance.ColorHex);
    }
}

public class NodeWidthAndSettingsTests
{
    [Fact]
    public void Resizing_is_clamped_undoable_as_one_step_and_changes_the_port_positions()
    {
        var c = Ui.NewCanvas();
        var n = c.Add("clip.trim", 100, 100);
        var before = n.Out("clip").X;
        Assert.Equal(NodeLayout.Width, n.Width);

        c.BeginResize();
        c.ResizeTo(n, CanvasViewModel.EdgeSide.Right, n.X + 300);
        c.ResizeTo(n, CanvasViewModel.EdgeSide.Right, n.X + 360);
        c.EndResize();
        Assert.Equal(360d, n.Width, 0.5);
        Assert.Equal(before + 140, n.Out("clip").X, 0.5);

        c.BeginResize(); c.ResizeTo(n, CanvasViewModel.EdgeSide.Right, n.X + 5000); c.EndResize();
        Assert.Equal(NodeSizing.MaxWidth, n.Width);
        c.BeginResize(); c.ResizeTo(n, CanvasViewModel.EdgeSide.Right, n.X + 5); c.EndResize();
        Assert.Equal(NodeSizing.MinWidth, n.Width);

        c.Undo(); Assert.Equal(NodeSizing.MaxWidth, n.Width);
        c.Undo(); Assert.Equal(360d, n.Width, 0.5);
        c.Undo(); Assert.Equal(NodeLayout.Width, n.Width);
    }

    [Fact]
    public void Dragging_the_left_edge_keeps_the_right_edge_where_it_is()
    {
        var c = Ui.NewCanvas();
        var n = c.Add("clip.trim", 500, 100);
        var right = n.X + n.Width;
        c.BeginResize(); c.ResizeTo(n, CanvasViewModel.EdgeSide.Left, 400); c.EndResize();
        Assert.Equal(right, n.X + n.Width, 0.5);
        Assert.True(n.Width > NodeLayout.Width);
    }

    [Fact]
    public void Width_and_the_open_Advanced_section_are_saved_and_old_files_still_load()
    {
        var c = Ui.NewCanvas();
        var n = c.Add("media.input", 0, 0);
        c.Editor.ResizeNode(n.Id, 333);
        c.Editor.SetAdvancedOpen(n.Id, true);
        var plain = c.Add("clip.trim", 600, 0);
        var json = WorkflowSerializer.ToJson(c.Workflow);
        Assert.Contains("333", json);

        var back = WorkflowSerializer.FromJson(json);
        var loaded = back.Nodes.Single(x => x.Id == n.Id);
        Assert.Equal(333d, loaded.Width!.Value, 0.01); Assert.True(loaded.AdvancedOpen);
        Assert.Null(back.Nodes.Single(x => x.Id == plain.Id).Width);

        // A file from before this feature has neither field.
        var old = System.Text.RegularExpressions.Regex.Replace(json, "\"(width|advancedOpen)\"\\s*:\\s*[^,}\\r\\n]+,?", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var legacy = WorkflowSerializer.FromJson(old);
        Assert.All(legacy.Nodes, x => { Assert.Null(x.Width); Assert.False(x.AdvancedOpen); });
    }

    [Fact]
    public void A_node_and_the_properties_panel_edit_the_same_setting_objects()
    {
        var c = Ui.NewCanvas();
        var n = c.Add("clip.trim", 0, 0);
        var inspector = new InspectorViewModel(c);
        c.Select(n);
        Assert.NotEmpty(n.Settings);
        Assert.Same(n.Settings, inspector.Settings);

        var text = n.Settings.First(s => s.IsText);
        text.Text = "12";
        var stored = c.Workflow.Nodes.Single(x => x.Id == n.Id).Settings[text.Id];
        Assert.Equal("12", Convert.ToString(stored, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("12", inspector.Settings.First(s => s.Id == text.Id).Text);

        // And the other way round: a change made elsewhere (undo) shows up in the node's editors.
        c.Undo();
        Assert.NotEqual("12", n.Settings.First(s => s.Id == text.Id).Text);
    }

    [Fact]
    public void Node_height_grows_with_its_settings_and_the_Advanced_section()
    {
        var c = Ui.NewCanvas();
        var n = c.Add("clip.export", 0, 0);
        Assert.True(n.Settings.Count > 0);
        var closed = n.Height; Assert.True(closed > NodeLayout.HeaderHeight + n.PortRows * NodeLayout.RowHeight);
        c.ToggleAdvanced(n);
        Assert.True(n.AdvancedOpen); Assert.True(n.Height > closed);
        c.ToggleAdvanced(n); Assert.Equal(closed, n.Height, 0.01);
    }
}
