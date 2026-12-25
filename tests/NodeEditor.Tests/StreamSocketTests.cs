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
    private static NodeDefinition SepAudio => Fx.Catalog.Get(SeparateAudio);
    private static string[] Ids(IEnumerable<PortDefinition> ports) => ports.Select(p => p.Id).ToArray();
    private static string[] Shown(NodeDefinition def, NodeInstance n, WorkflowMode mode, MediaInfo? info, params string[] connected) =>
        Ids(PortVisibility.Outputs(def, Fx.Catalog.Settings(n), mode, info, new HashSet<string>(connected)));

    // ------------------------------------------------------------------ Media Input: combined streams

    [Fact]
    public void Studio_mode_shows_one_combined_socket_per_kind_the_file_has()
    {
        var n = Fx.Catalog.CreateNode(MediaInput, 0, 0);
        Assert.Equal(new[] { "clip", "video", "audio", "subtitle" }, Shown(Def, n, WorkflowMode.Local, Film()));      // no chapters, no tags, no data: nothing to show
        Assert.Equal(new[] { "clip", "video", "audio", "chapters", "metadata" }, Shown(Def, n, WorkflowMode.Local, Film(audio: 3, subs: 0, chapters: true, tags: true)));
    }

    [Fact]
    public void Studio_mode_shows_only_the_clip_until_the_file_is_known()
    {
        var n = Fx.Catalog.CreateNode(MediaInput, 0, 0);
        Assert.Equal(new[] { "clip" }, Shown(Def, n, WorkflowMode.Local, null));
    }

    [Fact]
    public void Developer_mode_shows_every_combined_socket_and_never_the_old_counts()
    {
        var n = Fx.Catalog.CreateNode(MediaInput, 0, 0);
        Assert.Equal(new[] { "clip", "video", "audio", "subtitle", "data", "attachments", "chapters", "metadata" }, Shown(Def, n, WorkflowMode.Export, Film()));
        Assert.Contains(Def.Settings, s => s.Id == "audioCount" && s.Hidden);
    }

    [Fact]
    public void Media_Input_does_not_split_its_streams_any_more_and_offers_no_plus()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var n = c.Add(MediaInput, 100, 100);
        Assert.DoesNotContain(n.Outputs, p => p.IsDynamicAdd);                            // no dashed socket either
        Assert.Empty(c.RemovableSockets(n));
        Assert.Equal(new[] { "clip", "video", "audio", "subtitle", "data", "attachments", "chapters", "metadata" }, n.Outputs.Select(p => p.Id).ToArray());
        Assert.All(n.Outputs.Where(p => p.Id != "clip" && p.Id != "chapters" && p.Id != "metadata"), p => Assert.Equal(NodeEditor.Core.Sockets.Cardinality.Many, p.Type.Cardinality));
    }

    [Fact]
    public void A_wire_on_an_older_numbered_socket_is_never_hidden_and_the_socket_still_resolves()
    {
        var n = Fx.Catalog.CreateNode(MediaInput, 0, 0);
        var ids = Shown(Def, n, WorkflowMode.Local, Film(), "audio2", "audio");
        Assert.Contains("audio2", ids);
        Assert.Contains("audio", ids);
        Assert.DoesNotContain("video1", ids);                                              // nothing else of the old layout comes back
        var r = Fx.Catalog.Settings(n);
        Assert.Equal("Audio 3", Def.FindOutput(r, "audio3")!.DisplayName);
        Assert.Equal(NodeEditor.Core.Sockets.SocketType.Stream(MediaKind.Audio), Def.FindOutput(r, "audio3")!.Type);
        foreach (var bad in new[] { "audio0", "audio65", "audio01", "audiox", "audio-1", "audio1.5", "" }) Assert.Null(Def.FindOutput(r, bad));
    }

    // ------------------------------------------------------------------ Separate Streams

    [Fact]
    public void A_separator_shows_exactly_the_streams_of_the_file_in_studio_mode()
    {
        var n = Fx.Catalog.CreateNode(SeparateAudio, 0, 0);
        Assert.Equal(new[] { "stream1", "stream2" }, Shown(SepAudio, n, WorkflowMode.Local, Film()));
        Assert.Equal(new[] { "stream1", "stream2", "stream3" }, Shown(SepAudio, n, WorkflowMode.Local, Film(audio: 3)));
        Assert.Equal(new[] { "stream1" }, Shown(Fx.Catalog.Get(SeparateSubtitle), Fx.Catalog.CreateNode(SeparateSubtitle, 0, 0), WorkflowMode.Local, Film()));
        Assert.Empty(Shown(Fx.Catalog.Get(SeparateAttachments), Fx.Catalog.CreateNode(SeparateAttachments, 0, 0), WorkflowMode.Local, Film()));
        Assert.Equal("Audio 2", SepAudio.FindOutput(Fx.Catalog.Settings(n), "stream2")!.DisplayName);
    }

    [Fact]
    public void In_developer_mode_a_separator_shows_what_the_author_declared()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var sep = e.Add(SeparateAudio);
        Assert.Equal(new[] { "stream1" }, Ids(SepAudio.GetOutputs(Fx.Catalog.Settings(sep))));
        Assert.Equal("stream2", e.AddSocket(sep.Id, "stream"));
        Assert.Equal("stream3", e.AddSocket(sep.Id, "stream"));
        Assert.Equal(new[] { "stream1", "stream2", "stream3" }, Shown(SepAudio, sep, WorkflowMode.Export, Film(audio: 1)));       // the file is ignored: the author decides
        Assert.True(e.RemoveSocket(sep.Id, "stream"));
        Assert.Equal(2, SepAudio.OutputFamilies[0].Count(Fx.Catalog.Settings(sep)));
        e.Undo();
        Assert.Equal(3, SepAudio.OutputFamilies[0].Count(Fx.Catalog.Settings(sep)));
        Assert.Null(e.AddSocket(sep.Id, "nothing"));
    }

    [Fact]
    public void A_wired_socket_cannot_be_removed_and_the_limit_holds()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/a.mkv"));
        var sep = e.Add(SeparateAudio);
        var mux = e.Add(OutputMux, ("path", "/x/out.mkv"));
        e.Link(input, "audio", sep, "streams");
        e.AddSocket(sep.Id, "stream"); e.AddSocket(sep.Id, "stream");
        e.Link(sep, "stream3", mux, "streams");
        Assert.False(e.RemoveSocket(sep.Id, "stream"));                                   // stream3 has a wire
        var data = e.Add(SeparateData);
        for (var i = 1; i < PortFamily.Max; i++) Assert.Equal("stream" + (i + 1), e.AddSocket(data.Id, "stream"));
        Assert.Null(e.AddSocket(data.Id, "stream"));
    }

    [Fact]
    public void The_canvas_offers_a_dashed_socket_on_a_separator_only_in_developer_mode()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var n = c.Add(SeparateAudio, 100, 100);
        Assert.DoesNotContain(n.Outputs, p => p.IsDynamicAdd);
        c.Mode = WorkflowMode.Export;
        Assert.True(n.Outputs[^1].IsDynamicAdd);
        Assert.Equal(new[] { "stream1" }, n.Outputs.Where(p => !p.IsDynamicAdd).Select(p => p.Id).ToArray());   // one socket and a DAS
        c.Mode = WorkflowMode.Local;
        Assert.DoesNotContain(n.Outputs, p => p.IsDynamicAdd);
    }

    [Fact]
    public void In_studio_mode_a_separator_follows_the_file_that_feeds_it_and_keeps_wires()
    {
        var media = new BackgroundMediaInfo(null);
        var c = Ui.NewCanvas(WorkflowMode.Local, media);
        var input = c.Add(MediaInput, 0, 0, ("path", "/m/film.mkv"));
        var sep = c.Add(SeparateAudio, 300, 0);
        media.Add(Film());                                                                // the probe finishes
        Assert.Equal(new[] { "clip", "video", "audio", "subtitle" }, input.Outputs.Select(p => p.Id).ToArray());
        Assert.True(c.Wire(input.Out("audio"), sep.In("streams")).Success);
        Assert.Equal(new[] { "stream1", "stream2" }, sep.Outputs.Select(p => p.Id).ToArray());

        // the separator's own sockets are single streams, so they go to a mux
        var mux = c.Add(OutputMux, 600, 200);
        Assert.True(c.Wire(sep.Out("stream2"), mux.In("streams")).Success);
        media.Add(Film(audio: 1));                                                        // the file is replaced by one with a single audio stream
        Assert.Contains(sep.Outputs, p => p.Id == "stream2");                             // the wired socket stays, so the wire is not lost
        Assert.DoesNotContain(sep.Outputs, p => p.Id == "stream3");
        Assert.Contains(c.Report.Items, d => d.Code == "STREAM_SOCKET_MISSING" && d.NodeId == sep.Id);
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
        var sep = e.Add(SeparateAudio);
        e.AddSocket(sep.Id, "stream"); e.AddSocket(sep.Id, "stream");
        var back = WorkflowSerializer.FromJson(WorkflowSerializer.ToJson(e.Workflow));
        Assert.Equal(3, SepAudio.OutputFamilies[0].Count(Fx.Catalog.Settings(back.Nodes.Single(n => n.TypeId == SeparateAudio))));
    }

    // ------------------------------------------------------------------ compiling

    [Fact]
    public void A_separator_socket_maps_exactly_the_stream_it_stands_for()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);        // the file is described to the compiler; it need not exist on this machine
        var input = e.Add(MediaInput, ("path", "/m/film.mkv"));
        var video = e.Add(SeparateVideo); var audio = e.Add(SeparateAudio); var subs = e.Add(SeparateSubtitle);
        var mux = e.Add(OutputMux, ("path", "/m/out.mkv"));
        e.Link(input, "video", video, "streams"); e.Link(input, "audio", audio, "streams"); e.Link(input, "subtitle", subs, "streams");
        e.AddSocket(audio.Id, "stream");
        e.Link(video, "stream1", mux, "streams"); e.Link(audio, "stream2", mux, "streams"); e.Link(subs, "stream1", mux, "streams");
        var job = e.Compile(Fx.Provider(Film())).OnlyJob();
        Assert.Contains("-map 0:0 -map 0:2 -map 0:3", job.Joined());
    }

    [Fact]
    public void Older_numbered_sockets_on_media_input_still_map_exactly()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/m/film.mkv"));
        var mux = e.Add(OutputMux, ("path", "/m/out.mkv"));
        e.Link(input, "video1", mux, "streams"); e.Link(input, "audio2", mux, "streams"); e.Link(input, "subtitle1", mux, "streams");
        Assert.Contains("-map 0:0 -map 0:2 -map 0:3", e.Compile(Fx.Provider(Film())).OnlyJob().Joined());
    }

    [Fact]
    public void Without_the_file_a_separator_socket_means_the_nth_stream_of_its_kind()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/x/in.mkv"));
        var video = e.Add(SeparateVideo); var audio = e.Add(SeparateAudio);
        e.AddSocket(audio.Id, "stream");
        var mux = e.Add(OutputMux, ("path", "/x/out.mkv"));
        e.Link(input, "video", video, "streams"); e.Link(input, "audio", audio, "streams");
        e.Link(video, "stream1", mux, "streams"); e.Link(audio, "stream2", mux, "streams");
        Assert.Contains("-map 0:v:0 -map 0:a:1", e.Compile().OnlyJob().Joined());
    }

    [Fact]
    public void A_wire_on_a_separator_socket_the_file_does_not_have_is_an_error_not_a_silent_wrong_map()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var input = e.Add(MediaInput, ("path", "/m/film.mkv"));
        var audio = e.Add(SeparateAudio);
        var mux = e.Add(OutputMux, ("path", "/m/out.mkv"));
        e.Link(input, "audio", audio, "streams");
        e.AddSocket(audio.Id, "stream"); e.AddSocket(audio.Id, "stream");
        e.Link(audio, "stream3", mux, "streams");
        var provider = Fx.Provider(Film());
        Assert.True(e.Validate(provider).Has("STREAM_SOCKET_MISSING"));
        Assert.False(e.Compile(provider).Success);
    }

    [Fact]
    public void A_separator_with_nothing_connected_says_so_instead_of_guessing()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var audio = e.Add(SeparateAudio);
        var mux = e.Add(OutputMux, ("path", "/x/out.mkv"));
        e.Link(audio, "stream1", mux, "streams");
        Assert.False(e.Compile().Success);
    }

    [Fact]
    public void Copying_every_stream_needs_one_wire_per_kind_not_one_per_track()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/m/film.mkv"));
        var mux = e.Add(OutputMux, ("path", "/m/out.mkv"));
        e.Link(input, "video", mux, "streams"); e.Link(input, "audio", mux, "streams"); e.Link(input, "subtitle", mux, "streams");
        var job = e.Compile(Fx.Provider(Film())).OnlyJob();
        Assert.Contains("-c copy", job.Joined());
        Assert.Contains("-map 0:0", job.Joined()); Assert.Contains("-map 0:1", job.Joined()); Assert.Contains("-map 0:2", job.Joined()); Assert.Contains("-map 0:3", job.Joined());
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
    public void The_subtitle_file_input_has_one_combined_socket_like_media_input()
    {
        var def = Fx.Catalog.Get(SubtitleInput);
        var n = Fx.Catalog.CreateNode(SubtitleInput, 0, 0);
        var info = new MediaInfo { Path = "/s/a.srt", Streams = new List<StreamInfo> { new() { Index = 0, Kind = MediaKind.Subtitle, KindIndex = 0, CodecName = "subrip" } } };
        Assert.Equal(new[] { "subtitle" }, Shown(def, n, WorkflowMode.Local, info));
        Assert.Equal(new[] { "subtitle" }, Shown(def, n, WorkflowMode.Export, null));
    }

    [Fact]
    public void Decoded_video_from_a_separated_stream_carries_the_files_frame_rate_to_later_nodes()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "/m/film.mkv"));
        var video = e.Add(SeparateVideo);
        var dec = e.Add(DecodeVideo);
        var compose = e.Add(ClipCompose);
        var speed = e.Add(ExtendedNodeIds.ClipSpeed, ("factor", 2.0));
        var export = e.Add(ClipExport, ("path", "/m/out.mp4"));
        e.Link(input, "video", video, "streams"); e.Link(video, "stream1", dec, "stream");
        e.Link(dec, "frames", compose, "frames"); e.Link(compose, "clip", speed, "clip"); e.Link(speed, "clip", export, "clip");
        var joined = e.Compile(Fx.Provider(Film())).OnlyJob().Joined();
        Assert.Contains("fps=24", joined);          // Change Speed re-times to the source rate, which it only knows if Decode Video passed it on
        Assert.DoesNotContain("<FPS>", joined);
    }
}
