using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;
using NodeEditor.Core.Values;
using NodeEditor.Media;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>Number and Text sockets, the Text / Math / Time Convert nodes, and fields that take their value from a socket.</summary>
public class ValueNodeTests
{
    private static NodeInstance Text(WorkflowEditor e, string value) => e.Add(ValueNodes.TextId, ("value", value));
    private static NodeInstance Math(WorkflowEditor e, string op, double a, double b = 0) => e.Add(ValueNodes.MathId, ("operation", op), ("a", a), ("b", b));

    private static (WorkflowEditor e, NodeInstance export) Pipeline()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/in.mp4"));
        var export = e.Add(ClipExport);
        e.Link(input, "clip", export, "clip");
        return (e, export);
    }

    // ------------------------------------------------------------------ the socket types

    [Fact]
    public void Number_and_text_sockets_have_their_own_colours_and_are_circles()
    {
        Assert.Equal("number", SocketType.Number.Appearance.Key);
        Assert.Equal("text", SocketType.Text.Appearance.Key);
        Assert.Equal(SocketShape.Circle, SocketType.Number.Appearance.Shape);
        Assert.Equal(SocketShape.Circle, SocketType.Text.Appearance.Shape);
        // No other socket kind may use either colour, so a value socket is never mistaken for a media one.
        var others = SocketAppearances.All.Where(a => a.Key is not ("number" or "text")).Select(a => a.ColorHex).ToList();
        Assert.DoesNotContain(SocketAppearances.NumberValue, others);
        Assert.DoesNotContain(SocketAppearances.TextValue, others);
        Assert.NotEqual(SocketAppearances.NumberValue, SocketAppearances.TextValue);
    }

    [Fact]
    public void A_number_may_be_used_as_text_but_text_is_not_a_number_and_media_is_neither()
    {
        Assert.True(SocketCompatibility.Check(SocketType.Number, SocketType.Number).IsCompatible);
        Assert.True(SocketCompatibility.Check(SocketType.Text, SocketType.Text).IsCompatible);
        Assert.True(SocketCompatibility.Check(SocketType.Number, SocketType.Text).IsCompatible);
        var back = SocketCompatibility.Check(SocketType.Text, SocketType.Number);
        Assert.False(back.IsCompatible);
        Assert.Equal(new[] { ConnectionProblem.TextToNumber }, back.Problems);
        Assert.False(SocketCompatibility.Check(SocketType.Clip, SocketType.Text).IsCompatible);
        Assert.False(SocketCompatibility.Check(SocketType.Text, SocketType.Clip).IsCompatible);
        Assert.False(SocketCompatibility.Check(SocketType.Stream(MediaKind.Video), SocketType.Number).IsCompatible);
        Assert.False(SocketCompatibility.Check(SocketType.Number, SocketType.Collection(MediaKind.Audio)).IsCompatible);
    }

    [Fact]
    public void The_explanation_of_a_wrong_value_connection_says_what_to_do()
    {
        var r = SocketCompatibility.Check(SocketType.Text, SocketType.Number);
        var (msg, hint) = Explanations.ForConnection(r, SocketType.Text, SocketType.Number, "Text", "Text", "Math", "A");
        Assert.Contains("needs a number", msg);
        Assert.Contains("Math", hint);
        var (msg2, hint2) = Explanations.ForConnection(SocketCompatibility.Check(SocketType.Clip, SocketType.Text), SocketType.Clip, SocketType.Text, "Media Input", "Clip", "Export", "File name");
        Assert.Contains("plain value", msg2);
        Assert.Contains("String, Math, Time Convert", hint2);
    }

    // ------------------------------------------------------------------ fields that take a socket

    [Fact]
    public void Chosen_fields_get_a_socket_of_the_right_type_and_only_while_they_apply()
    {
        var export = Fx.Catalog.CreateNode(ClipExport);
        var ports = Fx.Catalog.Get(ClipExport).GetInputs(Fx.Catalog.Settings(export));
        Assert.Equal(SocketType.Text, ports.Single(p => p.Id == "folder").Type);
        Assert.Equal(SocketType.Text, ports.Single(p => p.Id == "name").Type);
        Assert.Equal("folder", ports.Single(p => p.Id == "folder").SettingId);
        Assert.All(ports.Where(p => p.SettingId is not null), p => Assert.True(p.Optional));

        var trim = Fx.Catalog.CreateNode(ClipTrim);
        var def = Fx.Catalog.Get(ClipTrim);
        Assert.Equal(new[] { "clip", "start", "end", "duration" }, def.GetInputs(Fx.Catalog.Settings(trim)).Select(p => p.Id).ToArray());
        trim.Settings["unit"] = "frames";
        var frames = def.GetInputs(Fx.Catalog.Settings(trim));
        Assert.Equal(new[] { "clip", "startFrame", "endFrame" }, frames.Select(p => p.Id).ToArray());
        Assert.Equal(SocketType.Number, frames.Single(p => p.Id == "startFrame").Type);
        Assert.Equal(SocketType.Time, def.GetInputs(Fx.Catalog.Settings(Fx.Catalog.CreateNode(ClipTrim))).Single(p => p.Id == "start").Type);   // times take Time sockets (and numbers as seconds)
    }

    [Fact]
    public void No_field_socket_ever_shares_an_id_with_a_regular_input()
    {
        foreach (var def in Fx.Catalog.All)
        {
            var node = Fx.Catalog.CreateNode(def.TypeId);
            var ids = def.GetInputs(Fx.Catalog.Settings(node)).Select(p => p.Id).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
            foreach (var s in def.Settings.Where(s => s.Socket))
                Assert.True(s.Kind is not (SettingKind.Boolean or SettingKind.Choice), $"{def.TypeId}.{s.Id} cannot take a socket");
        }
    }

    [Fact]
    public void A_text_node_fills_in_the_file_name_and_folder_of_an_output()
    {
        var (e, export) = Pipeline();
        var folder = Text(e, "/videos/final"); var name = Text(e, "episode-01.mp4");
        e.Link(folder, "text", export, "folder"); e.Link(name, "text", export, "name");
        var job = e.Compile().OnlyJob();
        Assert.Equal("/videos/final/episode-01.mp4", job.OutputPath);
        Assert.Equal("/videos/final/episode-01.mp4", job.Arguments.Last());
        Assert.Equal("", (string)(export.Settings["name"] ?? ""));          // the project itself keeps what was typed; the socket only overrides it
    }

    [Fact]
    public void Without_a_connection_the_typed_value_is_used_and_a_connection_wins_over_it()
    {
        var (e, export) = Pipeline();
        e.SetSetting(export.Id, "folder", "/typed"); e.SetSetting(export.Id, "name", "typed.mp4");
        Assert.Equal("/typed/typed.mp4", e.Compile().OnlyJob().OutputPath);
        var name = Text(e, "from-socket.mp4");
        var link = e.Link(name, "text", export, "name");
        Assert.Equal("/typed/from-socket.mp4", e.Compile().OnlyJob().OutputPath);
        e.Undo();                                                                   // un-connect
        Assert.Equal("/typed/typed.mp4", e.Compile().OnlyJob().OutputPath);
        Assert.NotNull(link);
    }

    [Fact]
    public void A_number_can_name_a_file_and_is_written_without_a_trailing_zero()
    {
        var (e, export) = Pipeline();
        e.SetSetting(export.Id, "folder", "/out");
        var m = Math(e, "add", 3, 4);
        e.Link(m, "result", export, "name");
        Assert.Equal("7", ValueGraph.Reader(e.Workflow, Fx.Catalog, export).String("name"));
        e.SetSetting(m.Id, "operation", "divide"); e.SetSetting(m.Id, "b", 8);          // 3 / 8 = 0.375
        Assert.Equal("0.375", ValueGraph.Reader(e.Workflow, Fx.Catalog, export).String("name"));
    }

    [Fact]
    public void A_math_result_feeds_a_trim_time()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/in.mp4"));
        var trim = e.Add(ClipTrim, ("start", "0"), ("duration", "5"));
        var export = e.Add(ClipExport, ("path", "/x/out.mp4"));
        e.Link(input, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");
        var m = Math(e, "multiply", 30, 2);
        e.Link(m, "result", trim, "start");
        var job = e.Compile().OnlyJob();
        Assert.Contains("trim=start=60", job.FilterGraph!);
        Assert.DoesNotContain("trim=start=0", job.FilterGraph!);
    }

    [Fact]
    public void A_connected_value_also_reaches_the_input_file_so_it_can_be_inspected()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput);
        var path = Text(e, "/media/clip.mkv");
        e.Link(path, "text", input, "path");
        var export = e.Add(ClipExport, ("path", "/x/out.mp4"));
        e.Link(input, "clip", export, "clip");
        Assert.Equal(new[] { "/media/clip.mkv" }, e.Compile().OnlyJob().InputPaths.ToArray());
    }

    [Fact]
    public void Value_nodes_chain_and_the_whole_graph_survives_saving()
    {
        var (e, export) = Pipeline();
        e.SetSetting(export.Id, "folder", "/out");
        var m = Math(e, "add", 1, 1);
        var t = e.Add(ValueNodes.TimeId, ("value", "0"), ("from", "seconds"), ("to", "seconds"));
        e.Link(m, "result", t, "value");                      // Number into the Time field (Text socket)
        e.Link(t, "text", export, "name");
        Assert.Equal("2", ValueGraph.Reader(e.Workflow, Fx.Catalog, export).String("name"));

        var again = WorkflowSerializer.FromJson(WorkflowSerializer.ToJson(e.Workflow));
        Assert.Equal(e.Workflow.Connections.Count, again.Connections.Count);
        var exportAgain = again.Nodes.Single(n => n.TypeId == ClipExport);
        Assert.Equal("2", ValueGraph.Reader(again, Fx.Catalog, exportAgain).String("name"));
        Assert.Equal("/out/2", NodeEditor.Core.Nodes.OutputPaths.Combine("/out", ValueGraph.Reader(again, Fx.Catalog, exportAgain).String("name")));
    }

    [Fact]
    public void A_whole_number_field_refuses_a_fraction_and_says_how_to_fix_it()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/in.mp4"));
        var trim = e.Add(ClipTrim, ("unit", "frames"), ("startFrame", 1), ("endFrame", 100));
        e.Link(input, "clip", trim, "clip");
        var half = Math(e, "divide", 5, 2);
        e.Link(half, "result", trim, "startFrame");
        var bad = e.Validate().Items.Single(d => d.Code == "VALUE_DOES_NOT_FIT");
        Assert.Equal(trim.Id, bad.NodeId);
        Assert.Equal("startFrame", bad.SettingId);
        Assert.Contains("2.5", bad.Message);
        Assert.Contains("Round", bad.Hint);

        e.SetSetting(half.Id, "operation", "round"); e.SetSetting(half.Id, "a", 2.5); e.SetSetting(half.Id, "b", 0);
        Assert.DoesNotContain(e.Validate().Items, d => d.Code == "VALUE_DOES_NOT_FIT");
        Assert.Equal(3L, ValueGraph.Reader(e.Workflow, Fx.Catalog, trim).OptionalLong("startFrame"));       // 2.5 rounds away from zero
    }

    // ------------------------------------------------------------------ Math

    [Theory]
    [InlineData("add", 2, 3, 5)]
    [InlineData("subtract", 2, 3, -1)]
    [InlineData("multiply", 4, 2.5, 10)]
    [InlineData("divide", 9, 2, 4.5)]
    [InlineData("power", 2, 10, 1024)]
    [InlineData("modulo", 10, 4, 2)]
    [InlineData("minimum", 4, 9, 4)]
    [InlineData("maximum", 4, 9, 9)]
    [InlineData("average", 4, 9, 6.5)]
    [InlineData("absolute", -7, 0, 7)]
    [InlineData("negate", 7, 0, -7)]
    [InlineData("round", 2.346, 2, 2.35)]
    [InlineData("round", 2.5, 0, 3)]
    [InlineData("floor", 2.9, 0, 2)]
    [InlineData("ceiling", 2.1, 0, 3)]
    [InlineData("sqrt", 81, 0, 9)]
    public void Math_does_each_operation(string op, double a, double b, double expected)
    {
        var e = Fx.NewEditor();
        var m = Math(e, op, a, b);
        var (value, problem) = ValueGraph.Output(e.Workflow, Fx.Catalog, m.Id, "result");
        Assert.Null(problem);
        Assert.Equal(expected, (double)value!, 1e-9);
    }

    [Theory]
    [InlineData("divide", 1, 0, "divide by zero")]
    [InlineData("modulo", 1, 0, "dividing by zero")]
    [InlineData("sqrt", -4, 0, "negative")]
    [InlineData("round", 1.5, -1, "decimal places")]
    [InlineData("power", 10, 1000, "not a usable number")]
    public void Math_says_why_it_cannot_answer(string op, double a, double b, string phrase)
    {
        var e = Fx.NewEditor();
        var m = Math(e, op, a, b);
        var problem = ValueGraph.Output(e.Workflow, Fx.Catalog, m.Id, "result").Problem;
        Assert.NotNull(problem);
        Assert.Contains(phrase, problem!.Message);
        var diag = e.Validate().Items.Single(d => d.NodeId == m.Id && d.Severity == Severity.Error);
        Assert.Contains(phrase, diag.Message);
    }

    [Fact]
    public void An_error_in_a_value_node_blocks_the_output_it_feeds_and_is_reported_on_the_failing_node_once()
    {
        var (e, export) = Pipeline();
        var bad = Math(e, "divide", 1, 0);
        e.Link(bad, "result", export, "name");
        var r = e.Compile();
        Assert.False(r.Success);
        Assert.Single(r.Report.Items, d => d.NodeId == bad.Id && d.Severity == Severity.Error);
        Assert.Contains(r.Report.Items, d => d.NodeId == export.Id && d.Code == "VALUE_UNAVAILABLE");
    }

    // ------------------------------------------------------------------ Time Convert

    private static (object? value, string? text, ValueProblem? problem) Convert(string value, string from, string to, double? fps = null)
    {
        var e = Fx.NewEditor();
        var t = e.Add(ValueNodes.TimeId, ("value", value), ("from", from), ("to", to));
        if (fps is not null) e.SetSetting(t.Id, "fps", fps);
        var (v, p) = ValueGraph.Output(e.Workflow, Fx.Catalog, t.Id, "value");
        var text = ValueGraph.Output(e.Workflow, Fx.Catalog, t.Id, "text").Value as string;
        return (v, text, p);
    }

    [Theory]
    [InlineData("90", "seconds", "timecode", "00:01:30")]
    [InlineData("90.5", "seconds", "timecode", "00:01:30.5")]
    [InlineData("3725.25", "seconds", "timecode", "01:02:05.25")]
    [InlineData("1:30", "timecode", "seconds", "90")]
    [InlineData("01:02:05.5", "timecode", "milliseconds", "3725500")]
    [InlineData("2", "minutes", "seconds", "120")]
    [InlineData("1.5", "hours", "minutes", "90")]
    [InlineData("1500", "milliseconds", "seconds", "1.5")]
    [InlineData("0", "seconds", "timecode", "00:00:00")]
    public void Time_converts_between_units_without_needing_a_frame_rate(string value, string from, string to, string expected)
    {
        var (_, text, problem) = Convert(value, from, to);
        Assert.Null(problem);
        Assert.Equal(expected, text);
    }

    [Fact]
    public void The_number_output_is_in_the_target_unit_and_seconds_for_a_timecode()
    {
        Assert.Equal(1.5, (double)Convert("90", "seconds", "minutes").value!, 1e-9);
        Assert.Equal(90.0, (double)Convert("90", "seconds", "timecode").value!, 1e-9);
    }

    [Fact]
    public void Frames_need_a_frame_rate_and_nothing_is_assumed()
    {
        var (_, _, problem) = Convert("750", "frames", "seconds");
        Assert.NotNull(problem);
        Assert.Contains("needs a frame rate", problem!.Message);
        Assert.Equal("fps", problem.SettingId);
        Assert.NotNull(Convert("30", "seconds", "frames").problem);
        Assert.NotNull(Convert("00:00:01:12", "timecode", "seconds").problem);

        Assert.Equal("30", Convert("750", "frames", "seconds", 25).text);
        Assert.Equal("750", Convert("30", "seconds", "frames", 25).text);
        Assert.Equal("00:00:01.5", Convert("00:00:01:12", "timecode", "timecode", 24).text);
    }

    [Theory]
    [InlineData("abc", "seconds", "cannot be read")]
    [InlineData("1:2:3:4:5", "timecode", "cannot be read")]
    [InlineData("-5", "seconds", "negative")]
    [InlineData("", "seconds", "no time")]
    public void Unreadable_times_are_explained(string value, string from, string phrase)
    {
        var (_, _, problem) = Convert(value, from, "seconds");
        Assert.NotNull(problem);
        Assert.Contains(phrase, problem!.Message);
        Assert.Equal("value", problem.SettingId);
    }

    [Fact]
    public void Time_convert_feeds_a_time_field_with_text_the_compiler_understands()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/in.mp4"));
        var trim = e.Add(ClipTrim);
        var export = e.Add(ClipExport, ("path", "/x/out.mp4"));
        e.Link(input, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");
        var t = e.Add(ValueNodes.TimeId, ("value", "1:30"), ("from", "timecode"), ("to", "seconds"));
        e.Link(t, "value", trim, "start");
        Assert.Contains("trim=start=90", e.Compile().OnlyJob().FilterGraph!);
    }

    // ------------------------------------------------------------------ text node, graph hygiene

    [Fact]
    public void A_value_node_that_is_not_connected_to_an_output_is_only_a_warning_and_never_stops_a_compile()
    {
        var (e, export) = Pipeline();
        e.SetSetting(export.Id, "path", "/x/out.mp4");
        var lonely = Text(e, "unused");
        var r = e.Compile();
        Assert.True(r.Success);
        Assert.Contains(e.Validate().Items, d => d.Code == "UNUSED_NODE" && d.NodeId == lonely.Id);
    }

    [Fact]
    public void The_wrong_kind_of_value_cannot_be_connected()
    {
        var (e, export) = Pipeline();
        var t = Text(e, "x");
        var trim = e.Add(ClipTrim, ("unit", "frames"));
        var r = e.TryConnect(t.Id, "text", trim.Id, "startFrame");
        Assert.False(r.Success);
        var input = e.Workflow.Nodes.First(n => n.TypeId == MediaInput);
        Assert.False(e.TryConnect(input.Id, "clip", export.Id, "name").Success);
    }

    [Fact]
    public void Value_nodes_live_under_Utilities_and_are_documented()
    {
        foreach (var id in ValueNodes.AllIds)
        {
            var def = Fx.Catalog.Get(id);
            Assert.Equal(NodeCategory.Utility, def.Category);
            Assert.True(def.IsValueNode);
            Assert.Empty(def.GetInputs(Fx.Catalog.Settings(Fx.Catalog.CreateNode(id))).Where(p => !p.IsValue));
        }
        Assert.Equal("Utilities", NodeCategory.Utility.Display());
        Assert.Empty(NodeEditor.Core.Documentation.DocumentationCoverage.Problems(Fx.Catalog, Ui.Docs));
    }

    // ------------------------------------------------------------------ on the canvas

    [Fact]
    public void A_field_socket_sits_on_its_own_fields_row_and_the_field_shows_what_arrives_while_connected()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var export = c.Add(ClipExport, 600, 0);
        var text = c.Add(ValueNodes.TextId, 0, 0, ("value", "movie.mp4"));
        var name = export.In("name");
        Assert.True(name.IsFieldSocket);
        Assert.Contains(export.Settings, s => s.Id == "name");

        // The socket is on the left edge, level with the middle of its field's row; it is not one of the socket rows at the top.
        var row = export.PrimarySettings.ToList().FindIndex(s => s.Id == "name");
        Assert.True(row >= 0);
        Assert.Equal(export.X, name.X);
        Assert.Equal(export.BodyTop + row * NodeLayout.SettingRowHeight + NodeLayout.SettingRowHeight / 2, name.Y, 0.001);
        Assert.Equal(1, export.PortRows);                                                         // only the Clip input uses a socket row
        Assert.True(name.Y > export.BodyTop);

        var folder = export.In("folder");
        Assert.True(folder.Y < name.Y);                                                           // each field has its own, in the same order as the fields

        var result = c.Wire(text.Out("text"), name);
        Assert.True(result.Success);
        var field = export.Settings.First(s => s.Id == "name");                                   // the field stays where it is…
        Assert.True(field.IsDriven);
        Assert.Equal("movie.mp4", field.DrivenText);                                              // …and shows the value coming in
        Assert.False(export.Settings.First(s => s.Id == "folder").IsDriven);
        Assert.Equal(export.BodyTop + row * NodeLayout.SettingRowHeight + NodeLayout.SettingRowHeight / 2, name.Y, 0.001);
        Assert.Contains("fill in the field next to it", name.Tooltip);
        Assert.True(name.IsConnected);

        c.Undo();
        Assert.False(export.Settings.First(s => s.Id == "name").IsDriven);
        Assert.False(name.IsConnected);
    }

    [Fact]
    public void A_field_socket_of_a_collapsed_node_is_listed_with_its_label_and_one_in_a_closed_Advanced_section_is_hidden_until_connected()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var export = c.Add(ClipExport, 600, 0);
        var text = c.Add(ValueNodes.TextId, 0, 0, ("value", "x"));
        c.Wire(text.Out("text"), export.In("name"));
        if (!export.Collapsed) c.ToggleCollapse(export);
        Assert.Equal(1, export.PortRows);                                                         // the one connected socket
        Assert.True(export.In("name").IsShown && !export.In("folder").IsShown);
        Assert.Equal(export.Y + NodeLayout.HeaderHeight + NodeLayout.RowHeight / 2, export.In("name").Y, 0.001);
        if (export.Collapsed) c.ToggleCollapse(export);

        var advanced = export.AdvancedSettings.FirstOrDefault(s => export.Inputs.Any(p => p.Id == s.Id && p.IsFieldSocket));
        if (advanced is not null)
        {
            Assert.False(export.AdvancedOpen);
            Assert.False(export.In(advanced.Id).IsShown);                                         // folded away with its field
            c.ToggleAdvanced(export);
            Assert.True(export.In(advanced.Id).IsShown);
        }
    }

    [Fact]
    public void Value_sockets_are_drawn_with_their_own_look_and_a_number_cannot_take_text()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var math = c.Add(ValueNodes.MathId, 0, 0);
        var text = c.Add(ValueNodes.TextId, 0, 200);
        Assert.Equal(SocketAppearances.NumberValue, math.Out("result").Appearance.ColorHex);
        Assert.Equal(SocketAppearances.TextValue, text.Out("text").Appearance.ColorHex);
        var refused = c.Wire(text.Out("text"), math.In("a"));
        Assert.False(refused.Success);
        Assert.Contains("needs a number", refused.Problem?.Message ?? "");
        Assert.True(c.Wire(math.Out("result"), c.Add(ValueNodes.TimeId, 300, 0).In("value")).Success);       // a number may go where text is wanted
    }

    [Fact]
    public void The_Add_menu_lists_the_value_nodes_under_Utilities()
    {
        var group = Fx.Catalog.ByCategory().Single(g => g.Key == NodeCategory.Utility);
        Assert.Equal(new[] { "Find in String", "Join Strings", "Make Time Code", "Math", "Replace String", "Slice String", "Special Characters", "String", "String Length", "String to Value", "Time Convert", "Time Parts", "Timecode Math", "Value", "Value to String", "Viewer" },
            group.Select(d => d.DisplayName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Contains(ValueNodes.TextId, Fx.Catalog.Search("string").Select(d => d.TypeId));
        Assert.Contains(ValueNodes.TimeId, Fx.Catalog.Search("timecode").Select(d => d.TypeId));
    }
}
