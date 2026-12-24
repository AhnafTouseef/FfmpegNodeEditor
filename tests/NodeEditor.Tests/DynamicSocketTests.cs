using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Media;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.ExtendedNodeIds;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>The dynamic add socket (DAS), the Combine Streams nodes, stream names beside sockets and the Select Stream value dropdown.</summary>
public class DynamicSocketTests
{
    private static IEnumerable<string> Real(NodeViewModel n) => n.Inputs.Where(p => !p.IsDynamicAdd).Select(p => p.Id);

    private static MediaInfo Film() => new()
    {
        Path = "/m/film.mkv",
        Streams = new List<StreamInfo>
        {
            new() { Index = 0, Kind = MediaKind.Video, KindIndex = 0, CodecName = "h264", Width = 1920, Height = 1080 },
            new() { Index = 1, Kind = MediaKind.Audio, KindIndex = 0, CodecName = "aac", Channels = 2, Tags = new Dictionary<string, string> { ["language"] = "eng", ["title"] = "Stereo mix" } },
            new() { Index = 2, Kind = MediaKind.Audio, KindIndex = 1, CodecName = "ac3", Channels = 6, Tags = new Dictionary<string, string> { ["language"] = "jpn" } },
            new() { Index = 3, Kind = MediaKind.Subtitle, KindIndex = 0, CodecName = "subrip", Tags = new Dictionary<string, string> { ["language"] = "eng" } },
            new() { Index = 4, Kind = MediaKind.Subtitle, KindIndex = 1, CodecName = "ass", Tags = new Dictionary<string, string> { ["language"] = "fra" } },
        },
    };

    [Fact]
    public void A_new_growing_node_has_one_socket_and_a_dashed_socket_below_it()
    {
        var c = Ui.NewCanvas();
        var join = c.Add(ValueNodes.JoinId);
        Assert.Equal(new[] { "text1" }, Real(join).Where(id => id.StartsWith("text")));
        var das = join.Inputs.Single(p => p.IsDynamicAdd);
        Assert.True(das.Y > join.In("text1").Y);                                       // under the last socket
        Assert.DoesNotContain(join.Settings, s => s.Id == "inputCount");               // no "number of strings" field any more
    }

    [Fact]
    public void Connecting_a_noodle_to_the_dashed_socket_makes_a_socket_and_a_new_dashed_one()
    {
        var c = Ui.NewCanvas();
        var join = c.Add(ValueNodes.JoinId);
        var a = c.Add(ValueNodes.TextId, 0, 0, ("value", "a")); var b = c.Add(ValueNodes.TextId, 0, 80, ("value", "b"));
        var before = join.Height;
        Assert.True(c.Wire(a.Out("text"), join.In("text1")).Success);
        Assert.True(c.Wire(b.Out("text"), join.Inputs.Single(p => p.IsDynamicAdd)).Success);
        Assert.Equal(new[] { "text1", "text2" }, Real(join).Where(id => id.StartsWith("text")));
        Assert.Single(join.Inputs, p => p.IsDynamicAdd);
        Assert.True(join.Height > before);
        Assert.Equal(2, c.Connections.Count);
    }

    [Fact]
    public void Disconnecting_keeps_the_socket_and_only_the_n_panel_removes_it()
    {
        var c = Ui.NewCanvas();
        var join = c.Add(ValueNodes.JoinId);
        var a = c.Add(ValueNodes.TextId, 0, 0, ("value", "a")); var b = c.Add(ValueNodes.TextId, 0, 80, ("value", "b")); var d = c.Add(ValueNodes.TextId, 0, 160, ("value", "d"));
        c.Wire(a.Out("text"), join.In("text1")); c.Wire(b.Out("text"), join.Inputs.Single(p => p.IsDynamicAdd)); c.Wire(d.Out("text"), join.Inputs.Single(p => p.IsDynamicAdd));
        Assert.Equal(3, Real(join).Count(id => id.StartsWith("text")));

        c.Editor.Disconnect(c.Workflow.Connections.First(x => x.ToPort == "text2").Id);
        Assert.Equal(3, Real(join).Count(id => id.StartsWith("text")));                 // disconnecting removes nothing

        var removable = c.RemovableSockets(join);
        Assert.Equal(3, removable.Count);
        c.RemoveSocket(join, "text1");                                                  // its noodle goes with it; the later sockets move up
        Assert.Equal(2, Real(join).Count(id => id.StartsWith("text")));
        Assert.DoesNotContain(c.Workflow.Connections, x => x.FromNode == a.Id);
        Assert.Contains(c.Workflow.Connections, x => x.FromNode == d.Id && x.ToPort == "text2");   // text3 became text2
        c.Editor.Undo();
        Assert.Equal(3, Real(join).Count(id => id.StartsWith("text")));                 // one undo step brings everything back
        Assert.Contains(c.Workflow.Connections, x => x.FromNode == a.Id && x.ToPort == "text1");
        Assert.Contains(c.Workflow.Connections, x => x.FromNode == d.Id && x.ToPort == "text3");
    }

    [Fact]
    public void A_noodle_that_does_not_fit_makes_no_socket()
    {
        var c = Ui.NewCanvas();
        var join = c.Add(ValueNodes.JoinId);
        var input = c.Add(MediaInput, 0, 0, ("path", "/x/a.mkv"));
        var result = c.Wire(input.Out("clip"), join.Inputs.Single(p => p.IsDynamicAdd));
        Assert.False(result.Success);
        Assert.Single(Real(join).Where(id => id.StartsWith("text")));
    }

    [Fact]
    public void Combine_streams_into_clip_takes_every_kind_of_stream_through_one_dashed_socket()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var combine = c.Add(ClipFromStreams);
        Assert.Equal(new[] { "video1", "audio1", "chapters", "metadata" }, Real(combine).ToArray());
        var das = () => combine.Inputs.Single(p => p.IsDynamicAdd);
        Assert.True(das().Y > combine.In("audio1").Y && das().Y < combine.In("chapters").Y);   // right after the last stream socket

        var input = c.Add(MediaInput, 0, 0, ("path", "/x/a.mkv"));
        var subs = c.Add(SeparateSubtitle, 200, 0); var audio = c.Add(SeparateAudio, 200, 100);
        c.Wire(input.Out("subtitle"), subs.In("streams")); c.Wire(input.Out("audio"), audio.In("streams"));
        Assert.True(c.Wire(subs.Out("stream1"), das()).Success);
        Assert.True(c.Wire(audio.Out("stream1"), das()).Success);
        Assert.Equal(new[] { "video1", "audio1", "subtitle1", "audio2", "chapters", "metadata" }, Real(combine).ToArray());
    }

    [Fact]
    public void An_old_project_with_the_fixed_video_and_audio_sockets_is_moved_to_the_numbered_ones()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var sepV = e.Add(SeparateVideo);
        var combine = e.Add(ClipFromStreams);
        e.Link(input, "video", sepV, "streams");
        e.Workflow.AddConnection(sepV.Id, "stream1", combine.Id, "video");                  // as an old file stored it
        var loaded = WorkflowSerializer.FromJson(WorkflowSerializer.ToJson(e.Workflow));
        OutputPaths.MigrateLegacy(loaded, Fx.Catalog);
        Assert.Contains(loaded.Connections, c => c.ToPort == "video1");
        Assert.DoesNotContain(loaded.Connections, c => c.ToPort == "video");
    }

    [Fact]
    public void Combine_streams_into_clip_carries_extra_streams_to_the_export()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "in.mkv"));
        var sepV = e.Add(SeparateVideo); var sepA = e.Add(SeparateAudio); var sepS = e.Add(SeparateSubtitle);
        var combine = e.Add(ClipFromStreams);
        var export = e.Add(ClipExport, ("path", "/o/out.mkv"));
        e.Link(input, "video", sepV, "streams"); e.Link(input, "audio", sepA, "streams"); e.Link(input, "subtitle", sepS, "streams");
        e.Link(sepV, "stream1", combine, "video1"); e.Link(sepA, "stream1", combine, "audio1"); e.Link(sepS, "stream1", combine, "subtitle1");
        e.Link(combine, "clip", export, "clip");
        var result = e.Compile();
        Assert.DoesNotContain(result.Report.Items, d => d.Severity == NodeEditor.Core.Validation.Severity.Error);
        var line = result.OnlyJob().Joined();
        Assert.Contains("-map 0:s", line);
        Assert.Contains("-c:s:0 copy", line);
    }

    [Fact]
    public void Combine_nodes_gather_single_streams_into_one_combined_socket_for_a_mux()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "in.mkv"));
        var other = e.Add(MediaInput, ("path", "dub.mka"));
        var sep1 = e.Add(SeparateAudio); var sep2 = e.Add(SeparateAudio);
        var combine = e.Add(CombineAudio);
        var mux = e.Add(OutputMux, ("path", "/o/out.mkv"));
        e.Link(input, "audio", sep1, "streams"); e.Link(other, "audio", sep2, "streams");
        e.Link(sep1, "stream1", combine, "stream1"); e.Link(sep2, "stream1", combine, "stream2");
        e.Link(combine, "streams", mux, "streams");
        var result = e.Compile();
        Assert.DoesNotContain(result.Report.Items, d => d.Severity == NodeEditor.Core.Validation.Severity.Error);
        var line = result.OnlyJob().Joined();
        Assert.Contains("-map 0:a:0", line);
        Assert.Contains("-map 1:a:0", line);

        var empty = Fx.NewEditor(WorkflowMode.Export);
        var lone = empty.Add(CombineSubtitle);
        Assert.Contains(empty.Validate().Items, d => d.Code == "NOTHING_CONNECTED");
        foreach (var id in new[] { CombineVideo, CombineAudio, CombineSubtitle, CombineData, CombineAttachments })
            Assert.NotNull(Fx.Catalog.Find(id));
    }

    [Fact]
    public void In_developer_mode_the_separator_has_its_own_dashed_output()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var sep = c.Add(SeparateAudio, 0, 0);
        var mux = c.Add(OutputMux, 400, 0, ("path", "/x/o.mkv"));
        Assert.Equal(new[] { "stream1" }, sep.Outputs.Where(p => !p.IsDynamicAdd).Select(p => p.Id).ToArray());
        var das = sep.Outputs.Single(p => p.IsDynamicAdd);
        Assert.True(c.Wire(das, mux.In("streams")).Success);
        Assert.Equal(new[] { "stream1", "stream2" }, sep.Outputs.Where(p => !p.IsDynamicAdd).Select(p => p.Id).ToArray());
        Assert.Single(sep.Outputs, p => p.IsDynamicAdd);
        Assert.Contains(c.Workflow.Connections, x => x.FromPort == "stream2");
        c.RemoveSocket(sep, "stream2");
        Assert.Empty(c.Workflow.Connections);
        Assert.Equal(1, c.RemovableSockets(sep).Count);
    }

    [Fact]
    public void Studio_mode_names_stream_sockets_after_the_streams()
    {
        var media = new BackgroundMediaInfo(null);
        var c = Ui.NewCanvas(WorkflowMode.Local, media);
        var input = c.Add(MediaInput, 0, 0, ("path", "/m/film.mkv"));
        var sep = c.Add(SeparateAudio, 300, 0);
        media.Add(Film());
        c.Wire(input.Out("audio"), sep.In("streams"));
        var names = sep.Outputs.Select(p => p.Definition.DisplayName).ToArray();
        Assert.Equal(2, names.Length);
        Assert.Contains("English", names[0]); Assert.Contains("Stereo mix", names[0]); Assert.Contains("aac", names[0]);
        Assert.Contains("Japanese", names[1]); Assert.Contains("5.1", names[1]);
        Assert.DoesNotContain("Audio 1", names[0]);
    }

    [Fact]
    public void Select_stream_value_is_a_dropdown_that_follows_select_by()
    {
        var media = new BackgroundMediaInfo(null);
        var c = Ui.NewCanvas(WorkflowMode.Local, media);
        var input = c.Add(MediaInput, 0, 0, ("path", "/m/film.mkv"));
        var select = c.Add(SelectAudio, 300, 0);
        media.Add(Film());
        c.Wire(input.Out("audio"), select.In("collection"));
        var value = select.Settings.Single(s => s.Id == "value");
        Assert.True(value.IsChoice);
        Assert.Equal(new[] { "1", "2" }, value.Choices.Select(x => x.Value).ToArray());                         // by track number
        Assert.Contains("English", value.Choices[0].Label);

        select.Settings.Single(s => s.Id == "mode").SelectedChoice = "language";
        Assert.True(value.IsChoice);
        Assert.Equal(new[] { "eng", "jpn" }, value.Choices.Select(x => x.Value).ToArray());                    // by language: the languages the file has
        Assert.Equal("eng", c.Catalog.Settings(select.Node).String("value"));                                // and the value moved to a valid one

        select.Settings.Single(s => s.Id == "mode").SelectedChoice = "index";
        Assert.Equal(new[] { "1", "2" }, value.Choices.Select(x => x.Value).ToArray());                         // stream indices of the audio streams
        select.Settings.Single(s => s.Id == "mode").SelectedChoice = "title";
        Assert.Equal(new[] { "Stereo mix" }, value.Choices.Select(x => x.Value).ToArray());
        select.Settings.Single(s => s.Id == "mode").SelectedChoice = "default";
        Assert.False(value.IsChoice);                                                                           // nothing to choose: an ordinary box
    }

    [Fact]
    public void Without_a_file_to_inspect_select_by_language_still_offers_common_languages()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var select = c.Add(SelectAudio, 0, 0, ("mode", "language"), ("value", "eng"));
        var value = select.Settings.Single(s => s.Id == "value");
        Assert.True(value.IsChoice);
        Assert.Contains(value.Choices, x => x.Value == "jpn");
        c.Editor.SetSetting(select.Id, "mode", "position");
        Assert.False(value.IsChoice);                                                                           // a track number needs a file to list
    }
}
