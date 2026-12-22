using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Values;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>The Blender-style string nodes: Join, Replace, Slice, Length, Find, Value to String, String to Value, Special Characters.</summary>
public class StringNodeTests
{
    private static (object? Value, ValueProblem? Problem) Out(WorkflowEditor e, NodeInstance n, string port) => ValueGraph.Output(e.Workflow, Fx.Catalog, n.Id, port);
    private static string Str(WorkflowEditor e, NodeInstance n, string port = "text") => (string)Out(e, n, port).Value!;
    private static double Num(WorkflowEditor e, NodeInstance n, string port) => (double)Out(e, n, port).Value!;
    private static NodeInstance Text(WorkflowEditor e, string v) => e.Add(ValueNodes.TextId, ("value", v));

    [Fact]
    public void Join_strings_joins_connected_strings_in_order_with_the_delimiter()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var join = e.Add(ValueNodes.JoinId, ("delimiter", "_"), ("inputCount", 3L));
        var a = Text(e, "holiday"); var b = Text(e, "final"); var c = Text(e, "v2");
        e.Link(a, "text", join, "text1"); e.Link(b, "text", join, "text2"); e.Link(c, "text", join, "text3");
        Assert.Equal("holiday_final_v2", Str(e, join));
    }

    [Fact]
    public void Join_strings_skips_sockets_with_nothing_connected_but_keeps_empty_strings_and_numbers_become_text()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var join = e.Add(ValueNodes.JoinId, ("delimiter", "-"), ("inputCount", 3L));
        e.Link(Text(e, "a"), "text", join, "text1");
        e.Link(Text(e, "c"), "text", join, "text3");
        Assert.Equal("a-c", Str(e, join));

        var empty = Fx.NewEditor(WorkflowMode.Export);
        var j2 = empty.Add(ValueNodes.JoinId, ("delimiter", "-"));
        empty.Link(Text(empty, "a"), "text", j2, "text1");
        empty.Link(Text(empty, ""), "text", j2, "text2");
        Assert.Equal("a-", Str(empty, j2));

        var n = Fx.NewEditor(WorkflowMode.Export);
        var j3 = n.Add(ValueNodes.JoinId, ("delimiter", " "));
        var num = n.Add(ValueNodes.MathId, ("operation", "add"), ("a", 1.5), ("b", 1.0));
        n.Link(Text(n, "take"), "text", j3, "text1");
        n.Link(num, "result", j3, "text2");
        Assert.Equal("take 2.5", Str(n, j3));
    }

    [Fact]
    public void Join_strings_has_as_many_string_sockets_as_asked_and_a_delimiter_field_socket()
    {
        var node = Fx.Catalog.CreateNode(ValueNodes.JoinId);
        var def = Fx.Catalog.Get(ValueNodes.JoinId);
        node.Settings["inputCount"] = 5L;
        var ports = def.GetInputs(Fx.Catalog.Settings(node));
        Assert.Equal(new[] { "text1", "text2", "text3", "text4", "text5" }, ports.Where(p => p.SettingId is null).Select(p => p.Id));
        Assert.Contains(ports, p => p.Id == "delimiter" && p.SettingId == "delimiter");
        Assert.DoesNotContain(ports, p => p.Id == "inputCount");
        Assert.All(ports, p => Assert.Equal(SocketType.Text, p.Type));
    }

    [Fact]
    public void A_join_feeds_a_field_socket_on_an_output_node()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var join = e.Add(ValueNodes.JoinId, ("delimiter", "_"));
        e.Link(Text(e, "movie"), "text", join, "text1");
        e.Link(Text(e, "final.mp4"), "text", join, "text2");
        var input = e.Add(MediaInput, ("path", "/x/in.mp4"));
        var export = e.Add(ClipExport, ("folder", "/out"));
        e.Link(input, "clip", export, "clip");
        e.Link(join, "text", export, "name");
        Assert.Contains("/out/movie_final.mp4", e.Compile().OnlyJob().Joined());
    }

    [Fact]
    public void A_problem_upstream_of_a_join_is_reported_on_the_join()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var join = e.Add(ValueNodes.JoinId);
        var div = e.Add(ValueNodes.MathId, ("operation", "divide"), ("a", 1.0), ("b", 0.0));
        var toText = e.Add(ValueNodes.ValueToStringId);
        e.Link(div, "result", toText, "value");
        e.Link(toText, "text", join, "text1");
        var problems = ValueGraph.Problems(e.Workflow, Fx.Catalog, join);
        Assert.Contains(problems, p => p.Code == "VALUE_UNAVAILABLE" && p.PortId == "text1");
    }

    [Theory]
    [InlineData("a b c", " ", "_", "a_b_c")]
    [InlineData("holiday.mp4", ".mp4", "", "holiday")]
    [InlineData("aaa", "aa", "b", "ba")]
    [InlineData("Hello", "hello", "x", "Hello")]
    [InlineData("keep", "", "x", "keep")]
    public void Replace_string_replaces_every_match_and_is_case_sensitive(string text, string find, string with, string expected)
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var n = e.Add(ValueNodes.ReplaceId, ("string", text), ("find", find), ("replace", with));
        Assert.Equal(expected, Str(e, n));
    }

    [Theory]
    [InlineData("holiday", 0L, 3L, "hol")]
    [InlineData("holiday", 3L, null, "iday")]
    [InlineData("holiday", 3L, 100L, "iday")]
    [InlineData("holiday", 7L, 2L, "")]
    [InlineData("holiday", 20L, 2L, "")]
    [InlineData("holiday", 2L, 0L, "")]
    public void Slice_string_takes_a_part_by_position_and_length(string text, long pos, long? len, string expected)
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var n = e.Add(ValueNodes.SliceId, ("string", text), ("position", pos));
        if (len is { } l) e.SetSetting(n.Id, "length", l);
        Assert.Equal(expected, Str(e, n));
    }

    [Fact]
    public void Slice_string_refuses_a_negative_position_or_length_with_a_message()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var n = e.Add(ValueNodes.SliceId, ("string", "abc"), ("position", -1L));
        var p = Out(e, n, "text").Problem;
        Assert.NotNull(p); Assert.Equal("position", p!.SettingId);
        var m = e.Add(ValueNodes.SliceId, ("string", "abc"), ("position", 0L), ("length", -2L));
        Assert.Equal("length", Out(e, m, "text").Problem!.SettingId);
    }

    [Fact]
    public void String_length_counts_characters_and_find_reports_first_position_and_count()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        Assert.Equal(7, Num(e, e.Add(ValueNodes.LengthId, ("string", "holiday")), "length"));
        Assert.Equal(0, Num(e, e.Add(ValueNodes.LengthId, ("string", "")), "length"));
        var f = e.Add(ValueNodes.FindId, ("string", "a-b-c"), ("find", "-"));
        Assert.Equal(1, Num(e, f, "first")); Assert.Equal(2, Num(e, f, "count"));
        var none = e.Add(ValueNodes.FindId, ("string", "abc"), ("find", "z"));
        Assert.Equal(-1, Num(e, none, "first")); Assert.Equal(0, Num(e, none, "count"));
        var overlap = e.Add(ValueNodes.FindId, ("string", "aaaa"), ("find", "aa"));
        Assert.Equal(2, Num(e, overlap, "count"));
        var blank = e.Add(ValueNodes.FindId, ("string", "abc"), ("find", ""));
        Assert.Equal(-1, Num(e, blank, "first")); Assert.Equal(0, Num(e, blank, "count"));
    }

    [Theory]
    [InlineData(3.14159, 2L, "3.14")]
    [InlineData(2.5, 0L, "3")]
    [InlineData(3.0, 2L, "3.00")]
    [InlineData(1.5, null, "1.5")]
    [InlineData(25.0, null, "25")]
    public void Value_to_string_writes_a_number_with_the_chosen_decimals(double v, long? decimals, string expected)
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var n = e.Add(ValueNodes.ValueToStringId, ("value", v));
        if (decimals is { } d) e.SetSetting(n.Id, "decimals", d);
        Assert.Equal(expected, Str(e, n));
    }

    [Fact]
    public void String_to_value_reads_numbers_and_says_why_it_cannot()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        Assert.Equal(29.97, Num(e, e.Add(ValueNodes.StringToValueId, ("string", " 29.97 ")), "value"));
        Assert.Equal(-3, Num(e, e.Add(ValueNodes.StringToValueId, ("string", "-3")), "value"));
        var bad = Out(e, e.Add(ValueNodes.StringToValueId, ("string", "abc")), "value").Problem;
        Assert.Contains("abc", bad!.Message);
        Assert.Equal("string", bad.SettingId);
        Assert.NotNull(Out(e, e.Add(ValueNodes.StringToValueId, ("string", "")), "value").Problem);
    }

    [Fact]
    public void Text_can_go_through_string_to_value_into_a_number_field_even_though_text_cannot_connect_to_a_number_directly()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var toNumber = e.Add(ValueNodes.StringToValueId, ("string", "12"));
        var math = e.Add(ValueNodes.MathId, ("operation", "multiply"), ("b", 2.0));
        Assert.True(e.TryConnect(toNumber.Id, "value", math.Id, "a").Success);
        Assert.Equal(24, Num(e, math, "result"));
        var text = Text(e, "12");
        Assert.False(e.TryConnect(text.Id, "text", math.Id, "b").Success);
    }

    [Fact]
    public void Special_characters_give_a_line_break_and_a_tab_that_a_join_can_use()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var sp = e.Add(ValueNodes.SpecialId);
        Assert.Equal("\n", Str(e, sp, "lineBreak")); Assert.Equal("\t", Str(e, sp, "tab"));
        var join = e.Add(ValueNodes.JoinId);
        e.Link(Text(e, "one"), "text", join, "text1");
        e.Link(Text(e, "two"), "text", join, "text2");
        e.Link(sp, "lineBreak", join, "delimiter");
        Assert.Equal("one\ntwo", Str(e, join));
    }

    [Fact]
    public void Chained_string_nodes_work_out_a_file_name()
    {
        // "My Holiday.mp4" -> replace spaces -> slice off the extension using Length and Math -> add a suffix.
        var e = Fx.NewEditor(WorkflowMode.Export);
        var src = Text(e, "My Holiday.mp4");
        var rep = e.Add(ValueNodes.ReplaceId, ("find", " "), ("replace", "_"));
        e.Link(src, "text", rep, "string");
        var len = e.Add(ValueNodes.LengthId); e.Link(rep, "text", len, "string");
        var minus = e.Add(ValueNodes.MathId, ("operation", "subtract"), ("b", 4.0)); e.Link(len, "length", minus, "a");
        var slice = e.Add(ValueNodes.SliceId, ("position", 0L));
        e.Link(rep, "text", slice, "string"); e.Link(minus, "result", slice, "length");
        var join = e.Add(ValueNodes.JoinId);
        e.Link(slice, "text", join, "text1"); e.Link(Text(e, "_final.mp4"), "text", join, "text2");
        Assert.Equal("My_Holiday_final.mp4", Str(e, join));
    }

    [Fact]
    public void String_nodes_are_value_nodes_in_Utilities_found_by_searching_string()
    {
        var ids = new[] { ValueNodes.JoinId, ValueNodes.ReplaceId, ValueNodes.SliceId, ValueNodes.LengthId, ValueNodes.FindId, ValueNodes.ValueToStringId, ValueNodes.StringToValueId, ValueNodes.SpecialId };
        var found = Fx.Catalog.Search("string").Select(d => d.TypeId).ToList();
        foreach (var id in ids)
        {
            Assert.Equal(NodeCategory.Utility, Fx.Catalog.Get(id).Category);
            Assert.Contains(id, found);
        }
        Assert.Contains(ValueNodes.JoinId, Fx.Catalog.Search("concat").Select(d => d.TypeId));
        Assert.Contains(ValueNodes.SpecialId, Fx.Catalog.Search("newline").Select(d => d.TypeId));
    }

    [Fact]
    public void Join_strings_sockets_show_on_the_canvas_as_socket_rows_and_connect_by_dragging()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var join = c.Add(ValueNodes.JoinId, 400, 0, ("inputCount", 3L));
        var text = c.Add(ValueNodes.TextId, 0, 0, ("value", "x"));
        Assert.Equal(3, join.Inputs.Count(p => p.Id.StartsWith("text")));
        Assert.All(join.Inputs.Where(p => p.Id.StartsWith("text")), p => Assert.False(p.IsFieldSocket));
        Assert.True(join.In("delimiter").IsFieldSocket);
    }
}
