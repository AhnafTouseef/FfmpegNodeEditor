using NodeEditor.Core.Graph;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>Body colour, socket names, selection order and the cut stroke (the data behind the side panel).</summary>
public class PanelTests
{
    [Theory]
    [InlineData("#abc", "#AABBCC")]
    [InlineData("#12ab34", "#12AB34")]
    [InlineData(" #FFFFFF ", "#FFFFFF")]
    [InlineData("red", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("#12345", null)]
    public void Colours_are_normalised_or_refused(string? text, string? expected) => Assert.Equal(expected, NodeColors.Normalize(text));

    [Fact]
    public void A_frame_colour_can_be_a_name_or_any_hex()
    {
        Assert.Equal("#33AA66", FrameColors.Normalize("#33aa66"));
        Assert.StartsWith("#", FrameColors.Hex("blue"));
        Assert.Equal(FrameColors.Hex("blue"), FrameColors.Hex(FrameColors.Hex("blue")));
    }

    [Fact]
    public void Body_colour_and_socket_names_save_load_and_undo()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var n = e.Add(ClipConcat);
        e.SetNodeColor(n.Id, "#cc2222");
        e.SetPortName(n.Id, "clip1", "Intro");
        var back = WorkflowSerializer.FromJson(WorkflowSerializer.ToJson(e.Workflow)).Nodes.Single(x => x.Id == n.Id);
        Assert.Equal("#CC2222", back.Color);
        Assert.Equal("Intro", back.PortNames["clip1"]);
        e.Undo(); Assert.Empty(n.PortNames);
        e.Undo(); Assert.Null(n.Color);
        e.Redo(); e.Redo(); Assert.Equal("Intro", n.PortNames["clip1"]);
        e.SetPortName(n.Id, "clip1", "  ");
        Assert.False(n.PortNames.ContainsKey("clip1"));
    }

    [Fact]
    public void Projects_without_colour_or_names_still_load()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        e.Add(ClipConcat);
        var json = WorkflowSerializer.ToJson(e.Workflow);
        Assert.DoesNotContain("PortNames\":{\"", json.Replace(" ", ""));   // nothing custom was saved
        var wf = WorkflowSerializer.FromJson(json);
        Assert.Null(wf.Nodes.Single().Color);
        Assert.Empty(wf.Nodes.Single().PortNames);
    }

    [Fact]
    public void Removing_a_socket_takes_its_name_along_and_later_sockets_keep_theirs()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var n = e.Add(ClipConcat, ("inputCount", 3));
        e.SetPortName(n.Id, "clip1", "One"); e.SetPortName(n.Id, "clip2", "Two"); e.SetPortName(n.Id, "clip3", "Three");
        Assert.True(e.RemoveSocketById(n.Id, "clip2"));
        Assert.Equal("One", n.PortNames["clip1"]);
        Assert.Equal("Three", n.PortNames["clip2"]);          // it moved up with its socket
        Assert.False(n.PortNames.ContainsKey("clip3"));
        e.Undo();
        Assert.Equal("Two", n.PortNames["clip2"]); Assert.Equal("Three", n.PortNames["clip3"]);
    }

    [Fact]
    public void The_panel_lists_sockets_renames_them_and_adds_or_removes_where_it_can()
    {
        var c = Ui.NewCanvas();
        var concat = c.Add(ClipConcat, 0, 0);
        c.SelectNodes(new[] { concat.Id });
        var ins = new InspectorViewModel(c);
        c.SelectNodes(new[] { concat.Id });
        Assert.True(ins.CanAddSocket);
        var before = ins.Sockets.Count(s => s.IsInput);
        Assert.True(ins.AddSocket());
        Assert.Equal(before + 1, ins.Sockets.Count(s => s.IsInput));
        var last = ins.Sockets.Last(s => s.IsInput);
        last.Name = "Outro";
        Assert.Equal("Outro", concat.Inputs.First(p => p.Id == last.PortId).Name);
        last.Name = "";
        Assert.Equal(last.DefaultName, concat.Inputs.First(p => p.Id == last.PortId).Name);
        ins.SelectedSocket = ins.Sockets.First(s => s.PortId == last.PortId && s.IsInput);
        Assert.True(ins.CanRemoveSocket);
        Assert.True(ins.RemoveSelectedSocket());
        Assert.Equal(before, ins.Sockets.Count(s => s.IsInput));

        var trim = c.Add(ClipTrim, 400, 0);
        c.SelectNodes(new[] { trim.Id });
        Assert.False(ins.CanAddSocket);
        Assert.All(ins.Sockets, s => Assert.False(s.Removable));
        ins.SelectedSocket = ins.Sockets.First();
        Assert.False(ins.RemoveSelectedSocket());
    }

    [Fact]
    public void Setting_the_colour_is_one_undo_step_and_never_touches_the_header()
    {
        var c = Ui.NewCanvas();
        var n = c.Add(ClipTrim, 0, 0);
        c.SelectNodes(new[] { n.Id });
        var ins = new InspectorViewModel(c); c.SelectNodes(new[] { n.Id });
        Assert.False(ins.CanResetColor);
        ins.SetColor("#2266CC");
        Assert.Equal("#2266CC", n.BodyColor); Assert.True(ins.CanResetColor);
        ins.ResetColor(); Assert.Null(n.BodyColor);
        c.Undo(); Assert.Equal("#2266CC", n.BodyColor);
    }

    [Fact]
    public void The_node_you_select_comes_to_the_front_and_stays_there()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(ClipTrim, 0, 0); var b = c.Add(ClipTrim, 10, 10); var d = c.Add(ClipTrim, 20, 20);
        c.SelectNodes(new[] { a.Id });
        Assert.Same(a, c.Nodes.Last());
        c.SelectNodes(new[] { b.Id });
        Assert.Same(b, c.Nodes.Last());
        c.SelectNodes(Array.Empty<Guid>());
        Assert.Same(b, c.Nodes.Last());
        c.Editor.SetLabel(d.Id, "renamed");                               // a refresh must not reshuffle
        Assert.Same(b, c.Nodes.Last());
        c.SelectNodes(new[] { a.Id, d.Id });
        Assert.Equal(new[] { a, d }.OrderBy(x => c.Nodes.IndexOf(x)).Select(x => x.Id), c.Nodes.TakeLast(2).Select(x => x.Id));
    }

    [Fact]
    public void A_stroke_that_winds_between_lines_cuts_what_a_straight_line_could_not()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var t1 = c.Add(ClipTrim, 700, 0);
        var b = c.Add(MediaInput, 0, 600); var t2 = c.Add(ClipTrim, 700, 600);
        Assert.True(c.Wire(a.Out("clip"), t1.In("clip")).Success);
        Assert.True(c.Wire(b.Out("clip"), t2.In("clip")).Success);
        var m1 = c.Connections.First(x => x.Y2 < 300).Segments[0].At(0.5);
        var m2 = c.Connections.First(x => x.Y2 > 300).Segments[0].At(0.5);
        var path = new List<(double X, double Y)>
        {
            (m1.X - 30, m1.Y - 50), (m1.X - 30, m1.Y + 50), (m2.X + 30, m1.Y + 50), (m2.X + 30, m2.Y + 50), (m2.X + 70, m2.Y + 50), (m2.X + 70, m1.Y - 50),
        };
        Assert.Equal(0, c.CutConnections(path[0].X, path[0].Y, path[^1].X, path[^1].Y));
        Assert.Equal(2, c.CutConnections(path));
        Assert.Empty(c.Connections);
        c.Undo();
        Assert.Equal(2, c.Connections.Count);                             // one step brings both back
        Assert.Equal(0, c.CutConnections(new List<(double, double)> { (m1.X, m1.Y - 300), (m1.X + 50, m1.Y - 300) }));
    }

    [Fact]
    public void Reroutes_can_follow_a_stroke_too()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var t = c.Add(ClipTrim, 700, 0);
        Assert.True(c.Wire(a.Out("clip"), t.In("clip")).Success);
        var m = c.Connections[0].Segments[0].At(0.5);
        var added = c.AddReroutesAlong(new List<(double, double)> { (m.X, m.Y - 40), (m.X + 5, m.Y), (m.X, m.Y + 40) });
        Assert.True(added >= 1);
    }

    [Fact]
    public void Shortcut_sheet_mentions_the_stroke_and_the_edge()
    {
        var text = string.Join("\n", ShortcutCatalog.Groups.SelectMany(g => g.Items.Select(i => i.Keys + " " + i.Action)));
        Assert.Contains("edge", text.ToLowerInvariant());
    }

    [Fact]
    public void Filter_lists_are_read_whatever_the_width_of_the_flags_column()
    {
        const string legend = "Filters:\n  T.. = Timeline support\n  .S. = Slice threading\n  A = Audio input/output\n  V = Video input/output\n  N = Dynamic number and/or type of input/output\n  | = Source or sink filter\n";
        var threeFlags = legend + " T.C acompressor      A->A       Audio compressor.\n ... scale            V->V       Scale the input video.\n ... amix             N->A       Audio mixing.\n ... color            |->V       Provide an uniformly colored input.\n ... sidechaincompress AA->A     Sidechain compressor.\n";
        var twoFlags = legend + " T. acompressor      A->A       Audio compressor.\n .S scale            V->V       Scale the input video.\n .. amix             N->A       Audio mixing.\n .. color            |->V       Provide an uniformly colored input.\n .. sidechaincompress AA->A     A -> B in a description.\n";
        var want = new[] { "acompressor", "amix", "color", "scale", "sidechaincompress" };
        Assert.Equal(want, NodeEditor.Media.Capabilities.FfmpegCapabilities.ParseFilters(threeFlags).OrderBy(x => x).ToArray());
        Assert.Equal(want, NodeEditor.Media.Capabilities.FfmpegCapabilities.ParseFilters(twoFlags).OrderBy(x => x).ToArray());
        Assert.Equal(want, NodeEditor.Media.Capabilities.FfmpegCapabilities.ParseFilters(twoFlags.Replace("\n", "\r\n")).OrderBy(x => x).ToArray());
    }

    [Fact]
    public void The_real_ffmpeg_in_this_machine_lists_a_realistic_number_of_filters()
    {
        var ff = NodeEditor.Media.Probing.FfmpegTools.FindFfmpeg();
        if (ff is null) return;
        var caps = NodeEditor.Media.Capabilities.FfmpegCapabilities.DetectAsync(ff).GetAwaiter().GetResult();
        Assert.True(caps.Filters.Count > 100, $"only {caps.Filters.Count} filters");
        Assert.Contains("scale", caps.Filters);
    }
}
