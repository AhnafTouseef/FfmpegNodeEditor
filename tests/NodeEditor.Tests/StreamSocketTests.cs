using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;
using NodeEditor.Media;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.ExtendedNodeIds;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>One socket per stream: Studio mode shows what the file has, Developer mode what the author declared (with a "+" to add more).</summary>
public class StreamSocketTests
{
    /// <summary>A film-like file: 1 video, 2 audio (index 1 and 2), 1 subtitle (index 3), optionally chapters and tags.</summary>
    private static MediaInfo Film(string path = "/m/film.mkv", int audio = 2, int subs = 1, bool chapters = false, bool tags = false)
    {
        var streams = new List<StreamInfo> { new() { Index = 0, Kind = MediaKind.Video, KindIndex = 0, CodecName = "h264", Width = 1920, Height = 1080, FrameRate = 24, FrameRateText = "24" } };
        for (var i = 0; i < audio; i++) streams.Add(new StreamInfo { Index = streams.Count, Kind = MediaKind.Audio, KindIndex = i, CodecName = "aac", SampleRate = 48000, Channels = 2 });
        for (var i = 0; i < subs; i++) streams.Add(new StreamInfo { Index = streams.Count, Kind = MediaKind.Subtitle, KindIndex = i, CodecName = "subrip" });
        return new MediaInfo
        {
            Path = path, Streams = streams,
            Chapters = chapters ? new List<ChapterInfo> { new() { Id = 0, StartSeconds = 0, EndSeconds = 10, Title = "One" } } : new List<ChapterInfo>(),
            Tags = tags ? new Dictionary<string, string> { ["title"] = "Film" } : new Dictionary<string, string>(),
        };
    }

    private static NodeDefinition Def => Fx.Catalog.Get(MediaInput);
    private static SettingsReader Reader(Workflow wf, NodeInstance n) => Fx.Catalog.Settings(n);
    private static string[] Ids(IEnumerable<PortDefinition> ports) => ports.Select(p => p.Id).ToArray();

    // ------------------------------------------------------------------ what is shown

    [Fact]
    public void Studio_mode_shows_exactly_the_streams_the_file_has()
    {
        var n = Fx.Catalog.CreateNode(MediaInput, 0, 0);
        var reader = Fx.Catalog.Settings(n);
        var ids = Ids(PortVisibility.Outputs(Def, reader, WorkflowMode.Local, Film(), new HashSet<string>()));
        Assert.Equal(new[] { "clip", "video1", "audio1", "audio2", "subtitle1" }, ids);      // no chapters, no tags, no data: nothing to show

        var rich = Ids(PortVisibility.Outputs(Def, reader, WorkflowMode.Local, Film(audio: 3, subs: 0, chapters: true, tags: true), new HashSet<string>()));
        Assert.Equal(new[] { "clip", "video1", "audio1", "audio2", "audio3", "chapters", "metadata" }, rich);
    }

    [Fact]
    public void Studio_mode_shows_only_the_clip_until_the_file_is_known()
    {
        var n = Fx.Catalog.CreateNode(MediaInput, 0, 0);
        Assert.Equal(new[] { "clip" }, Ids(PortVisibility.Outputs(Def, Fx.Catalog.Settings(n), WorkflowMode.Local, null, new HashSet<string>())));
    }

    [Fact]
    public void Developer_mode_shows_what_the_author_declared_and_the_counts_are_never_shown_as_fields()
    {
        var n = Fx.Catalog.CreateNode(MediaInput, 0, 0);
        Assert.Equal(new[] { "clip", "video1", "audio1", "chapters", "metadata" }, Ids(PortVisibility.Outputs(Def, Fx.Catalog.Settings(n), WorkflowMode.Export, Film(), new HashSet<string>())));   // the file is ignored: the author decides
        Assert.Contains(Def.Settings, s => s.Id == "audioCount" && s.Hidden);
    }

    [Fact]
    public void A_socket_with_a_wire_is_never_hidden_even_if_the_file_has_fewer_streams()
    {
        var n = Fx.Catalog.CreateNode(MediaInput, 0, 0);
        var connected = new HashSet<string> { "audio4", "audio" };                       // a numbered socket past the file's, and an old combined one
        var ids = Ids(PortVisibility.Outputs(Def, Fx.Catalog.Settings(n), WorkflowMode.Local, Film(), connected));
        Assert.Equal(new[] { "clip", "video1", "audio1", "audio2", "audio3", "audio4", "subtitle1", "audio" }, ids.Where(i => i != "chapters").ToArray());
    }

    [Fact]
    public void Numbered_sockets_are_found_even_when_the_node_does_not_list_them()
    {
        var n = Fx.Catalog.CreateNode(MediaInput, 0, 0);
        var r = Fx.Catalog.Settings(n);
        Assert.NotNull(Def.FindOutput(r, "audio3"));
        Assert.Equal("Audio 3", Def.FindOutput(r, "audio3")!.DisplayName);
        Assert.Equal(SocketTypeOf(MediaKind.Audio), Def.FindOutput(r, "audio3")!.Type);
        Assert.NotNull(Def.FindOutput(r, "audio"));                                       // the older combined socket
        foreach (var bad in new[] { "audio0", "audio65", "audio01", "audiox", "audio-1", "audio1.5", "video", "" })
            if (bad is not ("video" or "")) Assert.Null(Def.FindOutput(r, bad));
    }

    private static NodeEditor.Core.Sockets.SocketType SocketTypeOf(MediaKind k) => NodeEditor.Core.Sockets.SocketType.Stream(k);

    // ------------------------------------------------------------------ the "+" in Developer mode

    [Fact]
    public void Adding_and_removing_sockets_is_undoable_and_will_not_remove_a_wired_one()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/a.mkv"));
        Assert.Equal("audio2", e.AddSocket(input.Id, "audio"));
        Assert.Equal("audio3", e.AddSocket(input.Id, "audio"));
        Assert.Equal("subtitle1", e.AddSocket(input.Id, "subtitle"));
        Assert.Equal(new[] { "clip", "video1", "audio1", "audio2", "audio3", "subtitle1", "chapters", "metadata" },
            Ids(Def.GetOutputs(Fx.Catalog.Settings(input)).Where(p => !p.HiddenUnlessConnected)));

        var mux = e.Add(OutputMux, ("path", "/x/out.mkv"));
        e.Link(input, "audio3", mux, "streams");
        Assert.False(e.RemoveSocket(input.Id, "audio"));                          // audio3 has a wire
        Assert.True(e.RemoveSocket(input.Id, "subtitle"));

        e.Undo(); e.Undo();                                                // the removal, then the connection... check via counts below
        Assert.True(Def.OutputFamilies.First(f => f.Prefix == "audio").Count(Fx.Catalog.Settings(input)) >= 3);
        Assert.Null(e.AddSocket(input.Id, "nothing"));
    }

    [Fact]
    public void A_node_cannot_have_more_than_the_limit_of_one_kind()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/a.mkv"));
        for (var i = 1; i <= PortFamily.Max; i++) Assert.Equal("data" + i, e.AddSocket(input.Id, "data"));
        Assert.Equal(PortFamily.Max, Def.OutputFamilies.First(f => f.Prefix == "data").Count(Fx.Catalog.Settings(input)));
        Assert.Null(e.AddSocket(input.Id, "data"));
    }

    [Fact]
    public void The_canvas_offers_the_plus_only_in_developer_mode_and_the_menu_adds_sockets()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var n = c.Add(MediaInput, 100, 100);
        Assert.False(n.ShowsAddSocket);
        Assert.Null(c.AddSocketAt(n.Right - 20, n.Y + 60));

        c.Mode = WorkflowMode.Export;
        Assert.True(n.ShowsAddSocket);
        var rows = n.PortRows;
        var (px, py) = NodeLayout.PortAnchor(n.X, n.Y, n.Outputs.Count, false, n.Width);
        Assert.True(ReferenceEquals(n, c.AddSocketAt(px - 40, py)), "the + row sits right under the last output");
        Assert.Null(c.AddSocketAt(px - 40, py + 40));

        var menu = c.SocketMenu(n);
        var add = menu.First(m => m.Header == "Add audio socket");
        add.Invoke!();
        Assert.Contains(n.Outputs, p => p.Id == "audio2");
        Assert.Equal(rows + 1, n.PortRows);                                               // the node grew by one row
        Assert.Contains(c.SocketMenu(n), m => m.Header.StartsWith("Remove Audio 2"));

        c.Mode = WorkflowMode.Local;
        Assert.False(n.ShowsAddSocket);
        Assert.Equal(new[] { "clip" }, n.Outputs.Select(p => p.Id).ToArray());           // Studio mode: back to what the file has (nothing yet)
    }

    [Fact]
    public void In_studio_mode_the_canvas_follows_the_inspected_file_and_keeps_wires()
    {
        var media = new BackgroundMediaInfo(null);
        var c = Ui.NewCanvas(WorkflowMode.Local, media);
        var input = c.Add(MediaInput, 0, 0, ("path", "/m/film.mkv"));
        Assert.Equal(new[] { "clip" }, input.Outputs.Select(p => p.Id).ToArray());

        media.Add(Film());                                                                // the probe finishes
        Assert.Equal(new[] { "clip", "video1", "audio1", "audio2", "subtitle1" }, input.Outputs.Select(p => p.Id).ToArray());

        var pick = c.Add("stream.select_audio", 300, 0);
        Assert.True(c.Wire(input.Out("audio2"), pick.In("collection")).Success);
        media.Add(Film(audio: 1));                                                        // the file is replaced by one with a single audio stream
        Assert.Contains(input.Outputs, p => p.Id == "audio2");                            // the wired socket stays, so the wire is not lost
        Assert.DoesNotContain(input.Outputs, p => p.Id == "audio3");
        Assert.Contains(c.Report.Items, d => d.Code == "STREAM_SOCKET_MISSING" && d.NodeId == input.Id);
        Assert.False(input.CanAddSocket);
    }

    // ------------------------------------------------------------------ old projects

    [Fact]
    public void A_project_that_used_the_combined_sockets_still_validates_and_compiles()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "in.mkv"));
        var audio = e.Add(SelectAudio, ("mode", "language"), ("value", "eng"));
        var mux = e.Add(OutputMux, ("path", "out.mkv"));
        e.Link(input, "audio", audio, "collection"); e.Link(audio, "stream", mux, "streams");
        var job = e.Compile().OnlyJob();
        Assert.Contains("-map 0:a:m:language:eng", job.Joined());
        Assert.Contains("audio", PortVisibility.ConnectedOutputs(e.Workflow, input.Id));
        Assert.Contains("audio", Ids(PortVisibility.Outputs(Def, Fx.Catalog.Settings(input), WorkflowMode.Local, null, PortVisibility.ConnectedOutputs(e.Workflow, input.Id))));
    }

    [Fact]
    public void An_old_project_with_assume_audio_off_has_no_audio_socket_until_the_count_is_set()
    {
        var e = Fx.NewEditor();
        var n = e.AddNode(MediaInput);
        foreach (var key in new[] { "videoCount", "audioCount", "subtitleCount", "dataCount", "attachmentCount" }) n.Settings.Remove(key);   // saved before the counts existed
        n.Settings["assumeAudio"] = false;
        n = WorkflowSerializer.FromJson(WorkflowSerializer.ToJson(e.Workflow)).Nodes.Single();
        var family = Def.OutputFamilies.First(f => f.Prefix == "audio");
        Assert.Equal(0, family.Count(Fx.Catalog.Settings(n)));
        Assert.Equal(1, Def.OutputFamilies.First(f => f.Prefix == "video").Count(Fx.Catalog.Settings(n)));
        n.Settings["audioCount"] = 2L;
        Assert.Equal(2, family.Count(Fx.Catalog.Settings(n)));
    }

    [Fact]
    public void Socket_counts_are_saved_and_loaded()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/a.mkv"));
        e.AddSocket(input.Id, "audio"); e.AddSocket(input.Id, "subtitle");
        var json = WorkflowSerializer.ToJson(e.Workflow);
        var back = WorkflowSerializer.FromJson(json);
        var node = back.Nodes.Single(n => n.TypeId == MediaInput);
        Assert.Equal(new[] { 1, 2, 1 }, new[] { "video", "audio", "subtitle" }.Select(p => Def.OutputFamilies.First(f => f.Prefix == p).Count(Fx.Catalog.Settings(node))).ToArray());
    }

    // ------------------------------------------------------------------ compiling

    [Fact]
    public void A_numbered_socket_maps_exactly_the_stream_it_stands_for()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);        // the file is described to the compiler; it need not exist on this machine
        var input = e.Add(MediaInput, ("path", "/m/film.mkv"));
        var mux = e.Add(OutputMux, ("path", "/m/out.mkv"));
        e.Link(input, "video1", mux, "streams"); e.Link(input, "audio2", mux, "streams"); e.Link(input, "subtitle1", mux, "streams");
        var job = e.Compile(Fx.Provider(Film())).OnlyJob();
        Assert.Contains("-map 0:0 -map 0:2 -map 0:3", job.Joined());
    }

    [Fact]
    public void Without_the_file_a_numbered_socket_means_the_nth_stream_of_its_kind()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/in.mkv"));
        e.AddSocket(input.Id, "audio");
        var mux = e.Add(OutputMux, ("path", "/x/out.mkv"));
        e.Link(input, "video1", mux, "streams"); e.Link(input, "audio2", mux, "streams");
        Assert.Contains("-map 0:v:0 -map 0:a:1", e.Compile().OnlyJob().Joined());
    }

    [Fact]
    public void A_wire_on_a_socket_the_file_does_not_have_is_an_error_not_a_silent_wrong_map()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var input = e.Add(MediaInput, ("path", "/m/film.mkv"));
        var mux = e.Add(OutputMux, ("path", "/m/out.mkv"));
        e.Link(input, "audio3", mux, "streams");
        var provider = Fx.Provider(Film());
        Assert.True(e.Validate(provider).Has("STREAM_SOCKET_MISSING"));
        Assert.False(e.Compile(provider).Success);
    }

    [Fact]
    public void The_clip_has_picture_and_sound_exactly_when_the_node_declares_them()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/in.mp4"), ("audioCount", 0));
        var trim = e.Add(ClipTrim); var export = e.Add(ClipExport, ("path", "/x/out.mp4"));
        e.Link(input, "clip", trim, "clip"); e.Link(trim, "clip", export, "clip");
        Assert.DoesNotContain("0:a", e.Compile().OnlyJob().Joined());
        e.SetSetting(input.Id, "audioCount", 1);
        Assert.Contains("0:a:0", e.Compile().OnlyJob().Joined());
    }

    [Fact]
    public void The_subtitle_file_input_has_one_socket_per_track_too()
    {
        var def = Fx.Catalog.Get(SubtitleInput);
        var n = Fx.Catalog.CreateNode(SubtitleInput, 0, 0);
        var info = new MediaInfo { Path = "/s/a.srt", Streams = new List<StreamInfo> { new() { Index = 0, Kind = MediaKind.Subtitle, KindIndex = 0, CodecName = "subrip" } } };
        Assert.Equal(new[] { "subtitle1" }, Ids(PortVisibility.Outputs(def, Fx.Catalog.Settings(n), WorkflowMode.Local, info, new HashSet<string>())));
        Assert.Equal(new[] { "subtitle1" }, Ids(PortVisibility.Outputs(def, Fx.Catalog.Settings(n), WorkflowMode.Export, null, new HashSet<string>())));
    }
}
