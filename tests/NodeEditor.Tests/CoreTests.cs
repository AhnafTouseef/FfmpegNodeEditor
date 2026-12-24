using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;
using NodeEditor.Media;
using NodeEditor.Media.Capabilities;
using NodeEditor.Media.Probing;
using Xunit;

namespace NodeEditor.Tests;

/// <summary>Shared builders so tests read as the workflow they describe.</summary>
public static class Fx
{
    public static readonly NodeCatalog Catalog = NodeCatalog.CreateStandard();

    public static WorkflowEditor NewEditor(WorkflowMode mode = WorkflowMode.Export)
    {
        var wf = new Workflow();
        wf.Target.Mode = mode;
        return new WorkflowEditor(wf, Catalog);
    }

    public static NodeInstance Add(this WorkflowEditor e, string type, params (string Key, object? Value)[] settings)
    {
        var n = e.AddNode(type);
        foreach (var (k, v) in settings) e.SetSetting(n.Id, k, v);
        return n;
    }

    public static Connection Link(this WorkflowEditor e, NodeInstance from, string fromPort, NodeInstance to, string toPort)
    {
        GrowFor(e, from, fromPort, to, toPort);
        var r = e.TryConnect(from.Id, fromPort, to.Id, toPort);
        Assert.True(r.Success, r.Problem?.ToString());
        return r.Connection!;
    }

    /// <summary>Connecting to a socket a node does not have yet does what the dashed socket does: the socket is made first.</summary>
    private static void GrowFor(WorkflowEditor e, NodeInstance from, string fromPort, NodeInstance to, string toPort)
    {
        var def = Catalog.Find(to.TypeId);
        if (def?.DynamicInput is not { } spec) return;
        for (var guard = 0; guard < spec.Max; guard++)
        {
            if (def.GetInputs(Catalog.Settings(to)).Any(p => p.Id == toPort)) return;
            var kind = NodeEditor.Core.Nodes.DynamicInputSpec.TryParseKinded(toPort, out var k, out _) ? k : (NodeEditor.Media.MediaKind?)null;
            if (e.AddInputSocket(to.Id, kind) is null) return;
        }
    }

    public static ValidationReport Validate(this WorkflowEditor e, IMediaInfoProvider? media = null, FfmpegCapabilities? caps = null) =>
        WorkflowValidator.Validate(e.Workflow, new ValidationEnvironment { Catalog = Catalog, Media = media, Capabilities = caps });

    /// <summary>A file like the generated multi.mkv, described by hand so validation tests need no ffmpeg.</summary>
    public static MediaInfo MultiTrackInfo(string path = "/media/movie.mkv") => new()
    {
        Path = path,
        Streams = new List<StreamInfo>
        {
            new() { Index = 0, Kind = MediaKind.Video, KindIndex = 0, CodecName = "h264", Width = 1920, Height = 1080, FrameRate = 25, FrameRateText = "25/1", SampleAspectRatio = "1:1" },
            new() { Index = 1, Kind = MediaKind.Audio, KindIndex = 0, CodecName = "aac", SampleRate = 48000, Channels = 2,
                    Disposition = new StreamDisposition(new Dictionary<string, bool> { ["default"] = true }),
                    Tags = new Dictionary<string, string> { ["language"] = "eng", ["title"] = "Main" } },
            new() { Index = 2, Kind = MediaKind.Audio, KindIndex = 1, CodecName = "aac", SampleRate = 48000, Channels = 2,
                    Tags = new Dictionary<string, string> { ["language"] = "jpn", ["title"] = "Commentary" } },
            new() { Index = 3, Kind = MediaKind.Audio, KindIndex = 2, CodecName = "aac", SampleRate = 48000, Channels = 2 },
            new() { Index = 4, Kind = MediaKind.Subtitle, KindIndex = 0, CodecName = "subrip",
                    Tags = new Dictionary<string, string> { ["language"] = "eng" } },
        },
    };

    public static IMediaInfoProvider Provider(params MediaInfo[] infos)
    {
        var p = new DictionaryMediaInfoProvider();
        foreach (var i in infos) p.Add(i);
        return p;
    }
}

public class SocketTests
{
    [Fact]
    public void Identical_types_are_compatible()
    {
        Assert.True(SocketCompatibility.Check(SocketType.Clip, SocketType.Clip).IsCompatible);
        Assert.True(SocketCompatibility.Check(SocketType.DecodedVideo, SocketType.DecodedVideo).IsCompatible);
        Assert.True(SocketCompatibility.Check(SocketType.Chapters, SocketType.Chapters).IsCompatible);
    }

    [Fact]
    public void A_single_stream_is_accepted_by_a_collection_input()
    {
        var r = SocketCompatibility.Check(SocketType.Stream(MediaKind.Audio), SocketType.Collection(MediaKind.Any));
        Assert.True(r.IsCompatible);
        Assert.True(r.IsImplicitWidening);
    }

    [Fact]
    public void A_collection_never_feeds_a_single_stream_input_even_if_it_has_one_item()
    {
        var r = SocketCompatibility.Check(SocketType.Collection(MediaKind.Audio), SocketType.Stream(MediaKind.Audio));
        Assert.False(r.IsCompatible);
        Assert.Equal(new[] { ConnectionProblem.CollectionToSingle }, r.Problems);
    }

    [Fact]
    public void Collection_into_decoded_reports_both_selector_and_decode_problems()
    {
        var r = SocketCompatibility.Check(SocketType.Collection(MediaKind.Audio), SocketType.DecodedAudio);
        Assert.Equal(new[] { ConnectionProblem.CollectionToSingle, ConnectionProblem.NeedsDecode }, r.Problems);
    }

    [Fact]
    public void Encoded_and_decoded_are_different_types()
    {
        Assert.Equal(new[] { ConnectionProblem.NeedsDecode },
            SocketCompatibility.Check(SocketType.Stream(MediaKind.Video), SocketType.DecodedVideo).Problems);
        Assert.Equal(new[] { ConnectionProblem.NeedsEncode },
            SocketCompatibility.Check(SocketType.DecodedVideo, SocketType.Stream(MediaKind.Video)).Problems);
    }

    [Fact]
    public void Clips_and_streams_do_not_mix()
    {
        Assert.Equal(new[] { ConnectionProblem.ClipToStream },
            SocketCompatibility.Check(SocketType.Clip, SocketType.Stream(MediaKind.Video)).Problems);
        Assert.Equal(new[] { ConnectionProblem.StreamToClip },
            SocketCompatibility.Check(SocketType.DecodedAudio, SocketType.Clip).Problems);
    }

    [Fact]
    public void Media_kinds_must_agree_but_Any_accepts_everything()
    {
        Assert.Equal(new[] { ConnectionProblem.MediaKindMismatch },
            SocketCompatibility.Check(SocketType.DecodedVideo, SocketType.DecodedAudio).Problems);
        foreach (var kind in new[] { MediaKind.Video, MediaKind.Audio, MediaKind.Subtitle, MediaKind.Data, MediaKind.Attachment })
            Assert.True(SocketCompatibility.Check(SocketType.Collection(kind), SocketType.Collection(MediaKind.Any)).IsCompatible);
    }

    [Fact]
    public void Chapters_and_metadata_are_unrelated()
    {
        Assert.Equal(new[] { ConnectionProblem.FormMismatch },
            SocketCompatibility.Check(SocketType.Chapters, SocketType.Metadata).Problems);
    }

    [Fact]
    public void The_audio_volume_example_from_the_brief_is_explained_in_plain_language()
    {
        var compat = SocketCompatibility.Check(SocketType.Collection(MediaKind.Audio), SocketType.DecodedAudio);
        var (message, hint) = Explanations.ForConnection(compat, SocketType.Collection(MediaKind.Audio), SocketType.DecodedAudio,
            "Media Input", "Audio streams", "Audio Volume", "Samples", knownStreamCount: 3);
        Assert.Contains("one decoded audio stream at a time", message);
        Assert.Contains("3 audio tracks", message);
        Assert.Contains("Select Audio Stream", hint);
        Assert.Contains("Decode Audio", hint);
    }
}

public class EditorTests
{
    [Fact]
    public void New_nodes_carry_every_setting_default()
    {
        var node = Fx.Catalog.CreateNode(StandardNodeIds.ClipExport);
        Assert.Equal("libx264", node.Settings["videoCodec"]);
        Assert.Equal(20L, node.Settings["quality"]);
        Assert.Equal(true, node.Settings["overwrite"]);
    }

    [Fact]
    public void Incompatible_connections_are_refused_with_an_explanation_and_leave_the_graph_unchanged()
    {
        var e = Fx.NewEditor();
        var input = e.Add(StandardNodeIds.MediaInput);
        var volume = e.Add(StandardNodeIds.AudioVolume);

        var r = e.TryConnect(input.Id, "audio", volume.Id, "samples");

        Assert.False(r.Success);
        Assert.Equal("INCOMPATIBLE_CONNECTION", r.Problem!.Code);
        Assert.Contains("Select Audio Stream", r.Problem.Hint);
        Assert.Empty(e.Workflow.Connections);
    }

    [Fact]
    public void Connecting_to_an_occupied_single_input_replaces_the_old_connection_and_undo_restores_it()
    {
        var e = Fx.NewEditor();
        var a = e.Add(StandardNodeIds.MediaInput);
        var b = e.Add(StandardNodeIds.MediaInput);
        var trim = e.Add(StandardNodeIds.ClipTrim);

        e.Link(a, "clip", trim, "clip");
        e.Link(b, "clip", trim, "clip");
        Assert.Equal(b.Id, Assert.Single(e.Workflow.Connections).FromNode);

        e.Undo();
        Assert.Equal(a.Id, Assert.Single(e.Workflow.Connections).FromNode);
        e.Redo();
        Assert.Equal(b.Id, Assert.Single(e.Workflow.Connections).FromNode);
    }

    [Fact]
    public void Multi_connection_inputs_keep_every_connection_in_order()
    {
        var e = Fx.NewEditor();
        var input = e.Add(StandardNodeIds.MediaInput);
        var selA = e.Add(StandardNodeIds.SelectAudio);
        var mux = e.Add(StandardNodeIds.OutputMux);

        e.Link(input, "video", mux, "streams");
        e.Link(selA, "stream", mux, "streams");

        var ports = e.Workflow.IncomingTo(mux.Id, "streams").Select(c => c.FromPort).ToList();
        Assert.Equal(new[] { "video", "stream" }, ports);
    }

    [Fact]
    public void Loops_are_refused()
    {
        var e = Fx.NewEditor();
        var t1 = e.Add(StandardNodeIds.ClipTrim);
        var t2 = e.Add(StandardNodeIds.ClipTrim);
        e.Link(t1, "clip", t2, "clip");

        var r = e.TryConnect(t2.Id, "clip", t1.Id, "clip");
        Assert.False(r.Success);
        Assert.Equal("CYCLE", r.Problem!.Code);
    }

    [Fact]
    public void Deleting_a_node_removes_its_connections_and_undo_restores_node_position_in_list_and_connections()
    {
        var e = Fx.NewEditor();
        var input = e.Add(StandardNodeIds.MediaInput);
        var trim = e.Add(StandardNodeIds.ClipTrim);
        var export = e.Add(StandardNodeIds.ClipExport);
        e.Link(input, "clip", trim, "clip");
        e.Link(trim, "clip", export, "clip");

        e.RemoveNodes(new[] { trim.Id });
        Assert.Equal(2, e.Workflow.Nodes.Count);
        Assert.Empty(e.Workflow.Connections);

        e.Undo();
        Assert.Equal(new[] { input.Id, trim.Id, export.Id }, e.Workflow.Nodes.Select(n => n.Id));
        Assert.Equal(2, e.Workflow.Connections.Count);
    }

    [Fact]
    public void Duplicate_copies_nodes_settings_and_the_connections_between_them_only()
    {
        var e = Fx.NewEditor();
        var input = e.Add(StandardNodeIds.MediaInput, ("path", "x.mp4"));
        var trim = e.Add(StandardNodeIds.ClipTrim, ("start", "5"));
        e.Link(input, "clip", trim, "clip");

        var copies = e.Duplicate(new[] { input.Id, trim.Id });

        Assert.Equal(2, copies.Count);
        Assert.Equal(4, e.Workflow.Nodes.Count);
        Assert.Equal(2, e.Workflow.Connections.Count);
        var copiedTrim = copies.Single(c => c.TypeId == StandardNodeIds.ClipTrim);
        Assert.Equal("5", copiedTrim.Settings["start"]);
        Assert.NotEqual(trim.Id, copiedTrim.Id);

        e.Undo();
        Assert.Equal(2, e.Workflow.Nodes.Count);
        Assert.Equal(1, e.Workflow.Connections.Count);
    }

    [Fact]
    public void A_group_of_edits_is_one_undo_step()
    {
        var e = Fx.NewEditor();
        var n = e.Add(StandardNodeIds.MediaInput);
        using (e.BeginGroup("Drag"))
        {
            e.MoveNodes(new[] { n.Id }, 10, 0);
            e.MoveNodes(new[] { n.Id }, 10, 5);
        }
        Assert.Equal(20, n.X);
        e.Undo();
        Assert.Equal(0, n.X);
        Assert.Equal(0, n.Y);
        e.Redo();
        Assert.Equal(20, n.X);
    }

    [Fact]
    public void Switching_mode_never_changes_nodes_settings_or_connections()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var input = e.Add(StandardNodeIds.MediaInput, ("path", "x.mp4"));
        var export = e.Add(StandardNodeIds.ClipExport, ("path", "out.mkv"), ("videoCodec", "libsvtav1"));
        e.Link(input, "clip", export, "clip");
        var before = WorkflowSerializer.ToJson(e.Workflow).Replace("\"local\"", "\"MODE\"");

        e.SetMode(WorkflowMode.Export);
        var after = WorkflowSerializer.ToJson(e.Workflow).Replace("\"export\"", "\"MODE\"");

        Assert.Equal(before, after);
        e.Undo();
        Assert.Equal(WorkflowMode.Local, e.Workflow.Target.Mode);
    }

    [Fact]
    public void Concat_inputs_follow_the_clip_count_and_lowering_it_keeps_the_connection_but_reports_it()
    {
        var e = Fx.NewEditor();
        var input = e.Add(StandardNodeIds.MediaInput, ("path", "x.mp4"));
        var concat = e.Add(StandardNodeIds.ClipConcat, ("inputCount", 3));
        Assert.Equal(3, Fx.Catalog.Get(StandardNodeIds.ClipConcat).GetInputs(Fx.Catalog.Settings(concat)).Count(p => !p.IsValue));

        e.Link(input, "clip", concat, "clip3");
        e.SetSetting(concat.Id, "inputCount", 2);

        Assert.Equal(1, e.Workflow.Connections.Count);               // nothing silently dropped
        var report = e.Validate();
        Assert.Contains(report.Items, d => d.Code == "INVALID_PORT" && d.NodeId == concat.Id);
    }
}

public class SerializerTests
{
    [Fact]
    public void Workflows_round_trip_including_connection_order_and_target()
    {
        var e = Fx.NewEditor();
        e.Workflow.Name = "Demo";
        e.Workflow.Target.AssumedEncoders = new List<string> { "libx264" };
        var a = e.Add(StandardNodeIds.MediaInput, ("path", "a.mp4"));
        var sel = e.Add(StandardNodeIds.SelectAudio, ("mode", "language"), ("value", "eng"));
        var mux = e.Add(StandardNodeIds.OutputMux, ("path", "o.mkv"));
        e.Link(a, "audio", sel, "collection");
        e.Link(sel, "stream", mux, "streams");
        e.Link(a, "video", mux, "streams");

        var json = WorkflowSerializer.ToJson(e.Workflow);
        var loaded = WorkflowSerializer.FromJson(json);

        Assert.Equal("Demo", loaded.Name);
        Assert.Equal(new[] { "libx264" }, loaded.Target.AssumedEncoders!);
        Assert.Equal(3, loaded.Nodes.Count);
        Assert.Equal("language", loaded.Nodes[1].Settings["mode"]);
        Assert.Equal(new[] { "stream", "video" }, loaded.IncomingTo(mux.Id, "streams").Select(c => c.FromPort));
        Assert.Equal(json, WorkflowSerializer.ToJson(loaded));
    }

    [Fact]
    public void Unknown_node_types_and_settings_are_kept_and_reported_never_dropped()
    {
        const string json = """
        { "schema": 1, "name": "From the future", "target": { "mode": "export" },
          "nodes": [ { "id": "11111111-1111-1111-1111-111111111111", "type": "video.hologram", "x": 5, "y": 6,
                       "settings": { "intensity": 0.75, "mode": "wow", "enabled": true, "count": 3 } } ],
          "connections": [] }
        """;
        var wf = WorkflowSerializer.FromJson(json);
        var node = Assert.Single(wf.Nodes);
        Assert.Equal("video.hologram", node.TypeId);
        Assert.Equal(0.75, node.Settings["intensity"]);
        Assert.Equal(3L, node.Settings["count"]);
        Assert.Equal(true, node.Settings["enabled"]);

        var report = WorkflowValidator.Validate(wf, new ValidationEnvironment { Catalog = Fx.Catalog });
        Assert.Contains(report.Items, d => d.Code == "UNKNOWN_NODE_TYPE");

        var again = WorkflowSerializer.FromJson(WorkflowSerializer.ToJson(wf));
        Assert.Equal(0.75, again.Nodes[0].Settings["intensity"]);
    }

    [Fact]
    public void Files_from_a_newer_schema_are_refused_instead_of_misread()
    {
        Assert.Throws<System.Text.Json.JsonException>(() => WorkflowSerializer.FromJson("{ \"schema\": 99 }"));
    }
}

public class ValidatorTests
{
    private static (WorkflowEditor E, NodeInstance Input, NodeInstance Export) Simple(WorkflowMode mode = WorkflowMode.Export, string output = "out.mp4")
    {
        var e = Fx.NewEditor(mode);
        var input = e.Add(StandardNodeIds.MediaInput, ("path", "in.mp4"));
        var export = e.Add(StandardNodeIds.ClipExport, ("path", output));
        e.Link(input, "clip", export, "clip");
        return (e, input, export);
    }

    [Fact]
    public void A_complete_export_workflow_has_no_errors()
    {
        var (e, _, _) = Simple();
        Assert.False(e.Validate().HasErrors);
    }

    [Fact]
    public void Unconnected_required_inputs_and_missing_paths_are_errors()
    {
        var e = Fx.NewEditor();
        e.Add(StandardNodeIds.ClipExport);
        var report = e.Validate();
        Assert.True(report.Has("MISSING_INPUT"));
        Assert.True(report.Has("PATH_REQUIRED"));
    }

    [Fact]
    public void Local_mode_requires_the_input_file_to_exist_but_export_mode_does_not()
    {
        var (local, _, _) = Simple(WorkflowMode.Local);
        Assert.True(local.Validate().Has("INPUT_FILE_MISSING"));

        var (export, _, _) = Simple(WorkflowMode.Export);
        var report = export.Validate();
        Assert.False(report.Has("INPUT_FILE_MISSING"));
        Assert.True(report.Has("STREAMS_ASSUMED"));
    }

    [Fact]
    public void Unused_nodes_are_warned_about()
    {
        var (e, _, _) = Simple();
        e.Add(StandardNodeIds.ClipTrim);
        Assert.Contains(e.Validate().Warnings, d => d.Code == "UNUSED_NODE");
    }

    [Fact]
    public void A_workflow_without_an_output_says_so()
    {
        var e = Fx.NewEditor();
        e.Add(StandardNodeIds.MediaInput, ("path", "x.mp4"));
        Assert.True(e.Validate().Has("NO_OUTPUT"));
    }

    [Fact]
    public void Loops_in_a_hand_edited_file_are_detected()
    {
        var wf = new Workflow();
        var a = Fx.Catalog.CreateNode(StandardNodeIds.ClipTrim);
        var b = Fx.Catalog.CreateNode(StandardNodeIds.ClipTrim);
        wf.AddNode(a); wf.AddNode(b);
        wf.AddConnection(a.Id, "clip", b.Id, "clip");
        wf.AddConnection(b.Id, "clip", a.Id, "clip");

        var report = WorkflowValidator.Validate(wf, new ValidationEnvironment { Catalog = Fx.Catalog });
        Assert.True(report.Has("CYCLE"));
    }

    [Fact]
    public void Incompatible_connections_in_a_loaded_file_are_reported_not_removed()
    {
        var wf = new Workflow();
        var input = Fx.Catalog.CreateNode(StandardNodeIds.MediaInput);
        var vol = Fx.Catalog.CreateNode(StandardNodeIds.AudioVolume);
        wf.AddNode(input); wf.AddNode(vol);
        wf.AddConnection(input.Id, "audio", vol.Id, "samples");

        var info = Fx.MultiTrackInfo("/m/x.mkv");
        input.Settings["path"] = "/m/x.mkv";
        var report = WorkflowValidator.Validate(wf, new ValidationEnvironment { Catalog = Fx.Catalog, Media = Fx.Provider(info) });

        var d = Assert.Single(report.Items, x => x.Code == "INCOMPATIBLE_CONNECTION");
        Assert.Contains("3 audio tracks", d.Message);          // real count from the probed file
        Assert.Equal(1, wf.Connections.Count);
    }

    [Fact]
    public void Trim_settings_are_checked_with_explanations()
    {
        var e = Fx.NewEditor();
        var trim = e.Add(StandardNodeIds.ClipTrim, ("start", "10"), ("end", "5"));
        Assert.True(e.Validate().Has("TRIM_RANGE"));

        e.SetSetting(trim.Id, "end", "20");
        e.SetSetting(trim.Id, "duration", "3");
        Assert.True(e.Validate().Has("TRIM_CONFLICT"));

        e.SetSetting(trim.Id, "duration", "");
        e.SetSetting(trim.Id, "end", "abc");
        Assert.True(e.Validate().Items.Any(d => d.Code == "SETTING_INVALID" && d.SettingId == "end"));

        e.SetSetting(trim.Id, "end", "1:30.5");
        Assert.False(e.Validate().Items.Any(d => d.NodeId == trim.Id && d.Severity == Severity.Error && d.Code != "MISSING_INPUT"));
    }

    [Fact]
    public void Stream_selection_is_checked_against_the_real_streams_and_lists_what_exists()
    {
        var e = Fx.NewEditor(WorkflowMode.Local);
        var info = Fx.MultiTrackInfo("/m/movie.mkv");
        var input = e.Add(StandardNodeIds.MediaInput, ("path", "/m/movie.mkv"));
        var sel = e.Add(StandardNodeIds.SelectAudio, ("mode", "language"), ("value", "fra"));
        e.Link(input, "audio", sel, "collection");

        var report = e.Validate(Fx.Provider(info));
        var d = report.Items.First(x => x.Code == "STREAM_NOT_FOUND");
        Assert.Contains("'fra'", d.Message);
        Assert.Contains("jpn", d.Message);
        Assert.Contains("Commentary", d.Message);

        e.SetSetting(sel.Id, "value", "jpn");
        Assert.False(e.Validate(Fx.Provider(info)).Has("STREAM_NOT_FOUND"));
    }

    [Fact]
    public void Default_track_selection_needs_the_file_inspected()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(StandardNodeIds.MediaInput, ("path", "/elsewhere/x.mkv"));
        var sel = e.Add(StandardNodeIds.SelectAudio, ("mode", "default"));
        e.Link(input, "audio", sel, "collection");
        Assert.True(e.Validate().Has("SELECTOR_NEEDS_MEDIA_INFO"));
    }

    [Fact]
    public void Local_mode_checks_encoders_against_the_installed_ffmpeg_and_export_mode_only_informs()
    {
        var caps = new FfmpegCapabilities
        {
            Version = "6.1.1",
            Encoders = new HashSet<string> { "libx264", "aac" },
            Muxers = new HashSet<string> { "mp4", "matroska" },
        };

        var (local, _, export) = Simple(WorkflowMode.Local);
        local.SetSetting(export.Id, "videoCodec", "libx265");
        var report = local.Validate(Fx.Provider(), caps);
        var err = report.Errors.First(d => d.Code == "ENCODER_UNAVAILABLE");
        Assert.Contains("libx265", err.Message);
        Assert.Contains("6.1.1", err.Message);

        local.SetMode(WorkflowMode.Export);
        var exportReport = local.Validate(Fx.Provider(), caps);
        Assert.False(exportReport.Has("ENCODER_UNAVAILABLE"));
        Assert.True(exportReport.Has("ENCODER_UNVERIFIED"));
    }

    [Fact]
    public void Export_mode_warns_when_the_authors_own_target_assumptions_exclude_the_encoder()
    {
        var (e, _, export) = Simple(WorkflowMode.Export);
        e.Workflow.Target.AssumedEncoders = new List<string> { "libx264" };
        e.SetSetting(export.Id, "videoCodec", "libsvtav1");
        Assert.Contains(e.Validate().Warnings, d => d.Code == "ENCODER_NOT_ON_TARGET");
    }

    [Fact]
    public void Container_and_codec_combinations_ffmpeg_rejects_are_errors()
    {
        var (e, _, export) = Simple(WorkflowMode.Export, "out.webm");
        var report = e.Validate();
        Assert.Contains(report.Errors, d => d.Code == "CONTAINER_CODEC_MISMATCH" && d.SettingId == "videoCodec");
        Assert.Contains(report.Errors, d => d.Code == "CONTAINER_CODEC_MISMATCH" && d.SettingId == "audioCodec");

        e.SetSetting(export.Id, "videoCodec", "libvpx-vp9");
        e.SetSetting(export.Id, "audioCodec", "libopus");
        Assert.False(e.Validate().Has("CONTAINER_CODEC_MISMATCH"));
    }

    [Fact]
    public void Output_paths_need_an_extension()
    {
        var (e, _, _) = Simple(WorkflowMode.Export, "out");
        Assert.True(e.Validate().Has("EXTENSION_REQUIRED"));
    }

    [Fact]
    public void Scale_and_quality_ranges_are_validated()
    {
        var e = Fx.NewEditor();
        e.Add(StandardNodeIds.VideoScale, ("width", 0));
        Assert.True(e.Validate().Has("SETTING_INVALID"));

        var e2 = Fx.NewEditor();
        e2.Add(StandardNodeIds.EncodeVideo, ("quality", 60));
        Assert.True(e2.Validate().Errors.Any(d => d.SettingId == "quality"));
    }
}

public class ProbeAndCapabilityTests
{
    [Fact]
    public void Ffprobe_json_is_parsed_into_streams_tags_dispositions_and_chapters()
    {
        const string json = """
        { "streams": [
            { "index": 0, "codec_type": "video", "codec_name": "h264", "width": 1920, "height": 1080, "pix_fmt": "yuv420p",
              "sample_aspect_ratio": "1:1", "avg_frame_rate": "30000/1001", "r_frame_rate": "30000/1001",
              "disposition": { "default": 1, "attached_pic": 0 } },
            { "index": 1, "codec_type": "audio", "codec_name": "aac", "sample_rate": "48000", "channels": 6,
              "channel_layout": "5.1", "bit_rate": "384000", "tags": { "LANGUAGE": "eng", "title": "Main" },
              "disposition": { "default": 1 } },
            { "index": 2, "codec_type": "audio", "codec_name": "ac3", "sample_rate": "48000", "channels": 2,
              "tags": { "language": "jpn" }, "disposition": { "default": 0 } },
            { "index": 3, "codec_type": "video", "codec_name": "mjpeg", "avg_frame_rate": "0/0", "disposition": { "attached_pic": 1 } }
          ],
          "chapters": [ { "id": 1, "start_time": "0.000000", "end_time": "60.5", "tags": { "title": "Intro" } } ],
          "format": { "filename": "x.mkv", "format_name": "matroska,webm", "duration": "120.25", "bit_rate": "5000000", "size": "75000000",
                      "tags": { "title": "Movie" } } }
        """;
        var info = FfprobeParser.Parse(json);

        Assert.Equal(4, info.Streams.Count);
        var video = info.PrimaryVideo!;
        Assert.Equal(0, video.Index);
        Assert.Equal("30000/1001", video.FrameRateText);
        Assert.Equal(29.97, video.FrameRate!.Value, 0.001);

        var audio = info.OfKind(MediaKind.Audio).ToList();
        Assert.Equal("eng", audio[0].Language);          // tag keys are case-insensitive
        Assert.Equal("Main", audio[0].Title);
        Assert.Equal(6, audio[0].Channels);
        Assert.Equal(384000L, audio[0].BitRate);
        Assert.True(audio[0].Disposition.Default);
        Assert.False(audio[1].Disposition.Default);
        Assert.Equal(new[] { 0, 1 }, audio.Select(a => a.KindIndex));

        var cover = info.Streams[3];
        Assert.True(cover.Disposition.AttachedPicture);
        Assert.Null(cover.FrameRate);                    // "0/0" is not a frame rate
        Assert.Equal(0, info.PrimaryVideo!.Index);       // cover art is never the primary video

        Assert.Equal(120.25, info.DurationSeconds!.Value, 0.0001);
        Assert.Equal("Intro", Assert.Single(info.Chapters).Title);
        Assert.Equal("Movie", info.Tags["title"]);
    }

    [Fact]
    public void Time_text_is_parsed_the_way_people_type_it()
    {
        Assert.True(TimeSpec.TryParseSeconds("12.5", out var a)); Assert.Equal(12.5, a, 0.0001);
        Assert.True(TimeSpec.TryParseSeconds("1:02", out var b)); Assert.Equal(62.0, b, 0.0001);
        Assert.True(TimeSpec.TryParseSeconds("0:01:02.250", out var c)); Assert.Equal(62.25, c, 0.0001);
        Assert.False(TimeSpec.TryParseSeconds("", out _));
        Assert.False(TimeSpec.TryParseSeconds("abc", out _));
        Assert.False(TimeSpec.TryParseSeconds("-3", out _));
        Assert.False(TimeSpec.TryParseSeconds("1.5:20", out _));   // only seconds may have a fraction
        Assert.False(TimeSpec.TryParseSeconds("1:2:3:4", out _));
    }

    [Fact]
    public void Capability_listings_are_parsed()
    {
        const string encoders = """
        Encoders:
         V..... = Video
         A..... = Audio
         ------
         V....D libx264              libx264 H.264 / AVC / MPEG-4 AVC / MPEG-4 part 10 (codec h264)
         V....D h264_nvenc           NVIDIA NVENC H.264 encoder (codec h264)
         A....D aac                  AAC (Advanced Audio Coding)
         S..... srt                  SubRip subtitle (codec subrip)
        """;
        var set = FfmpegCapabilities.ParseCodecList(encoders);
        Assert.Equal(new[] { "aac", "h264_nvenc", "libx264", "srt" }, set.OrderBy(x => x).ToList());

        const string muxers = """
        File formats:
         D. = Demuxing supported
         .E = Muxing supported
         --
          E mp4             MP4 (MPEG-4 Part 14)
         D  matroska,webm   Matroska / WebM
         DE mov             QuickTime / MOV
        """;
        Assert.Equal(new[] { "mov", "mp4" }, FfmpegCapabilities.ParseMuxers(muxers).OrderBy(x => x).ToList());

        const string filters = """
        Filters:
          T.. = Timeline support
          .S. = Slice threading
          ..C = Command support
          A = Audio input/output
         ... acopy             A->A       Copy the input audio unchanged to the output.
         T.C volume            A->A       Change input volume.
         ... scale             V->V       Scale the input video size.
        """;
        Assert.Equal(new[] { "acopy", "scale", "volume" }, FfmpegCapabilities.ParseFilters(filters).OrderBy(x => x).ToList());

        Assert.Equal(new[] { "cuda", "vaapi" }, FfmpegCapabilities.ParseHwAccels("Hardware acceleration methods:\ncuda\nvaapi\n\n").OrderBy(x => x).ToList());
        Assert.Equal("6.1.1-3ubuntu5", FfmpegCapabilities.ParseVersion("ffmpeg version 6.1.1-3ubuntu5 Copyright (c) 2000-2023"));
        Assert.Equal(6, FfmpegCapabilities.ParseMajor("6.1.1-3ubuntu5"));
        Assert.Equal(7, FfmpegCapabilities.ParseMajor("n7.0"));
        Assert.Null(FfmpegCapabilities.ParseMajor("N-117392-gabc"));
    }

    [SkippableFact]
    public void Real_ffprobe_output_of_a_multi_track_file_is_understood()
    {
        TestMedia.RequireFfmpeg();
        var info = TestMedia.Probe(TestMedia.Multi());

        Assert.Equal(1, info.OfKind(MediaKind.Video).Count());
        var audio = info.OfKind(MediaKind.Audio).ToList();
        Assert.Equal(2, audio.Count);
        Assert.Equal("eng", audio[0].Language);
        Assert.Equal("Main", audio[0].Title);
        Assert.Equal("jpn", audio[1].Language);
        Assert.Equal("Commentary", audio[1].Title);
        Assert.True(audio[0].Disposition.Default);
        Assert.False(audio[1].Disposition.Default);
        Assert.Equal("eng", Assert.Single(info.OfKind(MediaKind.Subtitle)).Language);
        Assert.Equal(2, info.Chapters.Count);
        Assert.Equal("One", info.Chapters[0].Title);
        Assert.Equal(3.0, info.DurationSeconds!.Value, 0.3);
    }

    [SkippableFact]
    public void Real_ffmpeg_capabilities_are_detected()
    {
        TestMedia.RequireFfmpeg();
        var caps = FfmpegCapabilities.DetectAsync(TestMedia.Ffmpeg!).GetAwaiter().GetResult();
        Assert.NotNull(caps.Version);
        Assert.True(caps.HasEncoder("aac"));
        Assert.True(caps.HasMuxer("mp4"));
        Assert.True(caps.HasFilter("scale"));
        Assert.True(caps.HasDecoder("h264"));
    }

    [SkippableFact]
    public void Probing_provider_caches_and_reports_unreadable_files_as_unknown()
    {
        TestMedia.RequireFfmpeg();
        var provider = new ProbingMediaInfoProvider(new FfprobeRunner(TestMedia.Ffprobe));
        var path = TestMedia.A();
        Assert.True(ReferenceEquals(provider.Get(path), provider.Get(path)));

        var junk = TestMedia.Path_("junk.mp4");
        File.WriteAllText(junk, "this is not media");
        Assert.Null(provider.Get(junk));
        Assert.NotNull(provider.LastError(junk));
        Assert.Null(provider.Get(TestMedia.Path_("does-not-exist.mp4")));
    }
}
