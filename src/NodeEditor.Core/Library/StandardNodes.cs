using System.Text.RegularExpressions;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;
using NodeEditor.Media;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Core.Library;

/// <summary>
/// The node types shipped in this milestone: input, stream selection, decode/encode, a few
/// processing nodes, sequential editing (trim, concatenate) and outputs. The catalog grows by
/// adding definitions here; nothing else needs to change.
/// </summary>
public static class StandardNodes
{
    // ----- shared setting definitions (their documentation is written once) -----

    private static SettingDefinition VideoCodec(string id) => SettingDefinition.Choice(id, "Video codec", "libx264", "video-codec",
        ("libx264", "H.264 (libx264)"), ("libx265", "H.265 / HEVC (libx265)"), ("libvpx-vp9", "VP9 (libvpx-vp9)"),
        ("libsvtav1", "AV1 (SVT-AV1)"), ("libaom-av1", "AV1 (libaom)"),
        ("h264_nvenc", "H.264 (NVIDIA NVENC)"), ("hevc_nvenc", "H.265 (NVIDIA NVENC)")) with { DocId = "setting/shared/video-codec" };

    private static SettingDefinition Quality() => SettingDefinition.Int("quality", "Quality (CRF)", 20, 0, 63) with { DocId = "setting/shared/quality" };

    private static SettingDefinition Preset() => SettingDefinition.Choice("preset", "Encoder preset", "medium", "x26x-preset",
        ("ultrafast", "Ultrafast"), ("veryfast", "Very fast"), ("fast", "Fast"), ("medium", "Medium"), ("slow", "Slow"), ("veryslow", "Very slow"))
        with { DocId = "setting/shared/preset" };

    private static SettingDefinition PixelFormat() => SettingDefinition.Choice("pixelFormat", "Pixel format", "yuv420p", "pixel-format",
        ("yuv420p", "yuv420p (8-bit 4:2:0)"), ("yuv422p", "yuv422p (8-bit 4:2:2)"), ("yuv444p", "yuv444p (8-bit 4:4:4)"), ("yuv420p10le", "yuv420p10le (10-bit 4:2:0)"))
        with { DocId = "setting/shared/pixel-format", Advanced = true };

    private static SettingDefinition AudioCodec(string id) => SettingDefinition.Choice(id, "Audio codec", "aac", "audio-codec",
        ("aac", "AAC"), ("libopus", "Opus"), ("libmp3lame", "MP3"), ("flac", "FLAC (lossless)"),
        ("libvorbis", "Vorbis"), ("ac3", "Dolby Digital (AC-3)"), ("pcm_s16le", "PCM 16-bit (WAV)")) with { DocId = "setting/shared/audio-codec" };

    /// <summary>Audio bitrates people actually pick, as a drop-down. Anything else can still be typed through the Extra FFmpeg arguments.</summary>
    public static SettingDefinition BitrateChoice(string id, string dflt) =>
        SettingDefinition.ChoiceH(id, "Audio bitrate", dflt, "Audio",
            ("64k", "64 kbps", "Small files; fine for speech."), ("96k", "96 kbps", "Speech and low-quality music."),
            ("128k", "128 kbps", "Acceptable music quality; the streaming standard."), ("160k", "160 kbps", "Good music quality."),
            ("192k", "192 kbps", "High quality; a safe default."), ("256k", "256 kbps", "Very high quality."), ("320k", "320 kbps", "The highest MP3 quality; large files."))
        with { DocId = "setting/shared/audio-bitrate" };

    private static SettingDefinition AudioBitrate(string id) => BitrateChoice(id, "192k");

    private static SettingDefinition ExtraArgs() =>
        SettingDefinition.Text("extraArgs", "Extra FFmpeg arguments", "") with { DocId = "setting/shared/extra-args", Advanced = true };

    /// <summary>Where an output goes: the folder to save in and the file name. They are joined into the path the compiler uses.</summary>
    internal static SettingDefinition OutFolder() =>
        SettingDefinition.Folder("folder", "Folder") with { Socket = true, Help = "The folder the result is saved in. It is created when the job runs if it does not exist." };
    internal static SettingDefinition OutName(string help = "The file name without its extension, such as result. The Container choice next to it adds the extension and picks the format.") =>
        SettingDefinition.Text("name", "File name", "") with { Socket = true, Help = help };

    /// <summary>The file format of an output, chosen from a list instead of typed after the name.</summary>
    internal static SettingDefinition OutContainer(string group, string dflt, params (string Value, string Label, string Help)[] options) =>
        SettingDefinition.ChoiceH("container", "Container", dflt, group, options) with { Help = "The file format the result is written as. It becomes the file's extension." };

    private static readonly (string, string, string)[] VideoContainers =
    {
        ("mp4", "MP4", "Plays almost everywhere: phones, browsers, TVs. The usual choice."),
        ("mkv", "MKV (Matroska)", "Holds nearly any codec, many audio tracks and subtitles."),
        ("mov", "MOV (QuickTime)", "Apple and editing-software friendly."),
        ("webm", "WebM", "For the web: VP8/VP9/AV1 video with Opus or Vorbis audio."),
        ("avi", "AVI", "Old format, widely readable."),
        ("ts", "TS (MPEG transport stream)", "Broadcast and streaming segments."),
    };
    internal static (string, string, string)[] VideoContainerChoices => VideoContainers;
    private static SettingDefinition Overwrite() => SettingDefinition.Bool("overwrite", "Overwrite existing file", true) with { DocId = "setting/shared/overwrite" };
    private static SettingDefinition FastStart() => SettingDefinition.Bool("faststart", "Fast start (MP4/MOV)", true) with { DocId = "setting/shared/faststart", Advanced = true };

    private static readonly Regex BitrateRegex = new(@"^\d+(\.\d+)?[kKmM]?$", RegexOptions.Compiled);

    public static NodeCatalog RegisterAll(NodeCatalog catalog)
    {
        // ===== Input & source =====
        catalog.Register(new NodeDef(MediaInput, "Media Input", NodeCategory.InputSource)
        {
            KeywordList = new[] { "file", "open", "import", "source", "video", "audio" },
            OutputPorts = new[]
            {
                new PortDefinition("clip", "Clip", SocketType.Clip),
                // The streams travel together, one combined (diamond) socket per kind. A Separate Streams node splits one into single streams
                // when that is needed, so changing only the picture never means wiring every track by hand.
                // Studio mode draws a socket only for what the file has; Developer mode draws them all.
                new PortDefinition("video", "Video streams", SocketType.Collection(MediaKind.Video)) { PresentWhen = i => i.OfKind(MediaKind.Video).Any() },
                new PortDefinition("audio", "Audio streams", SocketType.Collection(MediaKind.Audio)) { PresentWhen = i => i.OfKind(MediaKind.Audio).Any() },
                new PortDefinition("subtitle", "Subtitle streams", SocketType.Collection(MediaKind.Subtitle)) { PresentWhen = i => i.OfKind(MediaKind.Subtitle).Any() },
                new PortDefinition("data", "Data streams", SocketType.Collection(MediaKind.Data)) { PresentWhen = i => i.OfKind(MediaKind.Data).Any() },
                new PortDefinition("attachments", "Attachments", SocketType.Collection(MediaKind.Attachment)) { PresentWhen = i => i.OfKind(MediaKind.Attachment).Any() },
                new PortDefinition("chapters", "Chapters", SocketType.Chapters) { PresentWhen = i => i.Chapters.Count > 0 },
                new PortDefinition("metadata", "Metadata", SocketType.Metadata) { PresentWhen = i => i.Tags.Count > 0 || i.Streams.Any(x => x.Tags.Count > 0) },
            },
            Families = new[]
            {
                new PortFamily("video", "Video", MediaKind.Video, "videoCount", "port/media.input/out/video-track", 1) { LegacyFlag = "assumeVideo", InsertAfter = "clip", OnlyWhenConnected = true,
                    Help = "One video stream of the file." },
                new PortFamily("audio", "Audio", MediaKind.Audio, "audioCount", "port/media.input/out/audio-track", 1) { LegacyFlag = "assumeAudio", InsertAfter = "clip", OnlyWhenConnected = true,
                    Help = "One audio stream of the file." },
                new PortFamily("subtitle", "Subtitle", MediaKind.Subtitle, "subtitleCount", "port/media.input/out/subtitle-track") { InsertAfter = "clip", OnlyWhenConnected = true,
                    Help = "One subtitle track of the file." },
                new PortFamily("data", "Data", MediaKind.Data, "dataCount", "port/media.input/out/data-track") { InsertAfter = "clip", OnlyWhenConnected = true,
                    Help = "One data track of the file (timecode, telemetry)." },
                new PortFamily("attachment", "Attachment", MediaKind.Attachment, "attachmentCount", "port/media.input/out/attachment-track") { InsertAfter = "clip", OnlyWhenConnected = true,
                    Help = "One file attached to the container (a font, cover art)." },
            },
            SettingList = new[]
            {
                SettingDefinition.Path("path", "File") with { Socket = true },
                CountSetting("videoCount", 1), CountSetting("audioCount", 1), CountSetting("subtitleCount", 0),
                CountSetting("dataCount", 0), CountSetting("attachmentCount", 0),
            },
            Validator = ValidateMediaInput,
        });

        // ===== Stream management: one selector per media kind =====
        catalog.Register(MakeSelector(SelectVideo, "Select Video Stream", MediaKind.Video));
        catalog.Register(MakeSelector(SelectAudio, "Select Audio Stream", MediaKind.Audio));
        catalog.Register(MakeSelector(SelectSubtitle, "Select Subtitle Stream", MediaKind.Subtitle));

        // ===== Stream management: one separator per media kind (a combined bundle -> numbered single streams) =====
        catalog.Register(MakeSeparator(SeparateVideo, "Separate Video Streams", MediaKind.Video));
        catalog.Register(MakeSeparator(SeparateAudio, "Separate Audio Streams", MediaKind.Audio));
        catalog.Register(MakeSeparator(SeparateSubtitle, "Separate Subtitle Streams", MediaKind.Subtitle));
        catalog.Register(MakeSeparator(SeparateData, "Separate Data Streams", MediaKind.Data));
        catalog.Register(MakeSeparator(SeparateAttachments, "Separate Attachments", MediaKind.Attachment));

        // ===== Encoding & decoding =====
        catalog.Register(new NodeDef(DecodeVideo, "Decode Video", NodeCategory.EncodingDecoding)
        {
            KeywordList = new[] { "decode", "frames", "raw", "uncompress" },
            InputPorts = new[] { new PortDefinition("stream", "Video stream", SocketType.Stream(MediaKind.Video)) },
            OutputPorts = new[] { new PortDefinition("frames", "Frames", SocketType.DecodedVideo) },
        });
        catalog.Register(new NodeDef(DecodeAudio, "Decode Audio", NodeCategory.EncodingDecoding)
        {
            KeywordList = new[] { "decode", "samples", "raw", "pcm", "uncompress" },
            InputPorts = new[] { new PortDefinition("stream", "Audio stream", SocketType.Stream(MediaKind.Audio)) },
            OutputPorts = new[] { new PortDefinition("samples", "Samples", SocketType.DecodedAudio) },
        });
        catalog.Register(new NodeDef(EncodeVideo, "Encode Video", NodeCategory.EncodingDecoding)
        {
            KeywordList = new[] { "encode", "codec", "h264", "h265", "hevc", "av1", "vp9", "crf", "compress" },
            InputPorts = new[] { new PortDefinition("frames", "Frames", SocketType.DecodedVideo) },
            OutputPorts = new[] { new PortDefinition("stream", "Video stream", SocketType.Stream(MediaKind.Video)) },
            SettingList = new[] { VideoCodec("codec"), Quality(), Preset(), PixelFormat(), ExtraArgs() },
            Validator = ctx => ValidateVideoEncoding(ctx, "codec"),
        });
        catalog.Register(new NodeDef(EncodeAudio, "Encode Audio", NodeCategory.EncodingDecoding)
        {
            KeywordList = new[] { "encode", "codec", "aac", "opus", "mp3", "flac", "bitrate", "compress" },
            InputPorts = new[] { new PortDefinition("samples", "Samples", SocketType.DecodedAudio) },
            OutputPorts = new[] { new PortDefinition("stream", "Audio stream", SocketType.Stream(MediaKind.Audio)) },
            SettingList = new[] { AudioCodec("codec"), AudioBitrate("bitrate"), ExtraArgs() },
            Validator = ctx => ValidateAudioEncoding(ctx, "codec", "bitrate"),
        });

        // ===== Video / audio processing (decoded data) =====
        catalog.Register(new NodeDef(VideoScale, "Scale Video", NodeCategory.VideoProcessing)
        {
            KeywordList = new[] { "resize", "resolution", "size", "scale", "720p", "1080p" },
            InputPorts = new[] { new PortDefinition("frames", "Frames", SocketType.DecodedVideo) },
            OutputPorts = new[] { new PortDefinition("frames", "Frames", SocketType.DecodedVideo) },
            SettingList = new[]
            {
                SettingDefinition.Int("width", "Width", 1280, -2, 16384) with { Unit = "px" },
                SettingDefinition.Int("height", "Height", -2, -2, 16384) with { Unit = "px" },
                SettingDefinition.Choice("algorithm", "Scaling algorithm", "bicubic", "scale-algorithm",
                    ("bicubic", "Bicubic"), ("bilinear", "Bilinear"), ("lanczos", "Lanczos"), ("neighbor", "Nearest neighbour")) with { Advanced = true },
            },
            Validator = ValidateScale,
        });
        catalog.Register(new NodeDef(AudioVolume, "Audio Volume", NodeCategory.AudioProcessing)
        {
            KeywordList = new[] { "gain", "loudness", "louder", "quieter", "db", "amplify" },
            InputPorts = new[] { new PortDefinition("samples", "Samples", SocketType.DecodedAudio) },
            OutputPorts = new[] { new PortDefinition("samples", "Samples", SocketType.DecodedAudio) },
            SettingList = new[]
            {
                SettingDefinition.Number("gain", "Gain", 0) with { Socket = true },
                SettingDefinition.Choice("unit", "Unit", "db", "volume-unit", ("db", "Decibels (dB)"), ("linear", "Multiplier")),
            },
            Validator = ctx =>
            {
                if (ctx.Settings.String("unit") == "linear" && ctx.Settings.Double("gain") < 0)
                    ctx.Error("SETTING_INVALID", "A volume multiplier cannot be negative.",
                        "Use 1 for unchanged, 0.5 for half as loud, 2 for twice as loud.", "gain");
            },
        });

        // ===== Sequential editing on whole clips =====
        catalog.Register(new NodeDef(ClipTrim, "Trim", NodeCategory.ClipEditing)
        {
            KeywordList = new[] { "cut", "crop time", "start", "end", "duration", "select portion", "in out", "normalized", "ramp", "frames", "samples", "trim video", "trim audio", "waveform" },
            InputPorts = new[] { TrimSockets.Input("clip") },
            OutputPorts = TrimSockets.Outputs("clip"),
            DynamicInputs = s => new[] { TrimSockets.Input(s.OptionalString("target") ?? "clip") },
            DynamicOutputs = s => TrimSockets.Outputs(s.OptionalString("target") ?? "clip"),
            SettingList = TrimSettings.BuildUnified(),
            Ramp = TrimSettings.Ramp,
            Validator = TrimSettings.ValidateUnified,
            HelpText = new NodeHelp("Keeps only a section: of a whole clip, of the picture alone, or of the sound alone.",
                "Choose what to trim with 'Trim what': Clip (picture and sound together), Video frames (the sockets change to decoded frames) or Audio samples. " +
                "Give the range as times, as fractions of the length (0 to 1, Normalized) or as frame numbers (not for sound). Drag the markers on the ramp, " +
                "or on the waveform for sound, to set it by eye. The part before the start and after the end is dropped and the kept part starts at time 0. " +
                "The Start time and End time outputs give the range in seconds, so other nodes can use it (in Normalized mode they need the length, which Studio mode reads from the file).",
                "Every cut starts with a Trim, and picture and sound sometimes need different ranges: one node covers all three cases without changing nodes.",
                "Use Clip right after a Media Input. Use Video frames or Audio samples after Decode Video / Decode Audio when only one of them should be shorter."),
        });
        catalog.Register(new NodeDef(ClipConcat, "Concatenate Clips", NodeCategory.ClipEditing)
        {
            KeywordList = new[] { "join", "append", "sequence", "merge", "combine", "one after another" },
            DynamicSpec = new DynamicInputSpec { Setting = "inputCount", Max = 32, IdOf = i => $"clip{i}", SocketType = SocketType.Clip, Noun = "clip" },
            DynamicInputs = s => Enumerable.Range(1, Math.Clamp(s.Int("inputCount"), 0, 32))
                .Select(i => new PortDefinition($"clip{i}", $"Clip {i}", SocketType.Clip, Optional: true, DocId: "port/clip.concat/in/clip"))
                .ToList(),
            OutputPorts = new[] { new PortDefinition("clip", "Clip", SocketType.Clip) },
            SettingList = new[]
            {
                SettingDefinition.Int("inputCount", "Number of clips", 1, 0, 32) with { Hidden = true },
                SettingDefinition.Bool("normalize", "Match clips to a common format", true),
                SettingDefinition.Int("width", "Target width (0 = first clip)", 0, 0, 16384) with { Advanced = true, Unit = "px" },
                SettingDefinition.Int("height", "Target height (0 = first clip)", 0, 0, 16384) with { Advanced = true, Unit = "px" },
                SettingDefinition.Number("fps", "Target frame rate (0 = first clip)", 0, 0, 1000) with { Advanced = true, Unit = "fps" },
                SettingDefinition.Int("sampleRate", "Target sample rate (0 = first clip)", 0, 0, 384000) with { Advanced = true, Unit = "Hz" },
            },
            Validator = ValidateConcat,
        });

        // ===== Outputs =====
        catalog.Register(new NodeDef(ClipExport, "Export Clip", NodeCategory.ContainerMuxing)
        {
            Sink = true,
            KeywordList = new[] { "output", "render", "save", "write", "encode", "file" },
            InputPorts = new[] { new PortDefinition("clip", "Clip", SocketType.Clip) },
            SettingList = new[]
            {
                OutFolder(), OutName(), OutContainer("container-video", "mp4", VideoContainers), Overwrite(),
                VideoCodec("videoCodec"), Quality(), Preset(), PixelFormat(),
                AudioCodec("audioCodec"), AudioBitrate("audioBitrate"),
                FastStart(), ExtraArgs(),
            },
            Validator = ValidateExport,
        });
        catalog.Register(new NodeDef(OutputMux, "Mux Streams", NodeCategory.ContainerMuxing)
        {
            Sink = true,
            KeywordList = new[] { "output", "remux", "container", "save", "write", "copy", "combine streams" },
            InputPorts = new[]
            {
                new PortDefinition("streams", "Streams", SocketType.Collection(MediaKind.Any), AllowMultiple: true),
                new PortDefinition("chapters", "Chapters", SocketType.Chapters, Optional: true),
                new PortDefinition("metadata", "Metadata", SocketType.Metadata, Optional: true),
            },
            SettingList = new[]
            {
                OutFolder(), OutName(),
                OutContainer("container-mux", "mp4", VideoContainers.Concat(new[]
                {
                    ("mka", "MKA (Matroska audio)", "Audio only, any codec."), ("m4a", "M4A (audio)", "Audio only, AAC family."),
                }).ToArray()),
                Overwrite(), FastStart(), ExtraArgs(),
            },
            Validator = ValidateMux,
        });

        ExtendedNodes.Register(catalog);
        FilterNodes.Register(catalog);
        ValueNodes.Register(catalog);
        InspectorNodes.Register(catalog);
        ViewerNode.Register(catalog);
        return catalog;
    }

    // =====================================================================================
    // Definitions that need a little code
    // =====================================================================================

    /// <summary>How many sockets of one kind a node declares in Developer mode. Never shown as a field: the "+" on the node changes it.</summary>
    internal static SettingDefinition CountSetting(string id, int defaultCount) =>
        SettingDefinition.Int(id, id, defaultCount, 0, PortFamily.Max) with { Hidden = true };

    /// <summary>
    /// Splits one combined stream socket into single streams, one socket each. Studio mode shows exactly as many as the file that fed it
    /// has; Developer mode shows the number the author declared, with a "+" to add more.
    /// </summary>
    private static NodeDef MakeSeparator(string typeId, string name, MediaKind kind)
    {
        var noun = kind.Noun();
        var plural = kind == MediaKind.Attachment ? "attachments" : $"{noun} streams";
        var single = kind == MediaKind.Attachment ? "Attachment" : $"{char.ToUpperInvariant(noun[0])}{noun[1..]}";
        return new NodeDef(typeId, name, NodeCategory.StreamManagement)
        {
            KeywordList = new[] { "split", "separate", "break", "unpack", "tracks", "streams", noun },
            SplitsInput = "streams",
            InputPorts = new[]
            {
                new PortDefinition("streams", char.ToUpperInvariant(plural[0]) + plural[1..], SocketType.Collection(kind), DocId: $"port/{typeId}/in/streams")
                { Help = $"The combined {plural} to split, from a Media Input." },
            },
            Families = new[]
            {
                new PortFamily("stream", single, kind, "streamCount", $"port/{typeId}/out/stream", 1)
                { Help = $"One {noun} of the file, in the order the file lists them." },
            },
            SettingList = new[] { CountSetting("streamCount", 1) },
            HelpText = new NodeHelp($"Splits the combined {plural} into one socket per stream.",
                $"A Media Input hands every {noun} over together on one socket so a change that treats them all alike needs one wire. This node unpacks that bundle into single streams, in the order the file lists them.",
                "Most edits never need it. Use it when tracks must be treated differently: decode just one audio track, or give each language its own encoder.",
                "Studio mode shows exactly as many sockets as the file has. In Developer mode, where the file is not here to inspect, the \"+\" on the node declares how many to expect.")
            { Limitations = new[] { "A socket beyond the number of streams the file really has is reported as an error once the file is inspected." } },
            Validator = ctx => ValidateStreamSockets(ctx, ctx.SourceMedia("streams")),
        };
    }

    private static NodeDef MakeSelector(string typeId, string name, MediaKind kind) => new(typeId, name, NodeCategory.StreamManagement)
    {
        KeywordList = new[] { "pick", "choose", "track", "language", "stream", kind.Noun() },
        InputPorts = new[]
        {
            new PortDefinition("collection", $"{char.ToUpperInvariant(kind.Noun()[0])}{kind.Noun()[1..]} streams",
                SocketType.Collection(kind), DocId: "port/stream.select/in/collection"),
        },
        OutputPorts = new[]
        {
            new PortDefinition("stream", $"{char.ToUpperInvariant(kind.Noun()[0])}{kind.Noun()[1..]} stream",
                SocketType.Stream(kind), DocId: "port/stream.select/out/stream"),
        },
        SettingList = new[]
        {
            SettingDefinition.Choice("mode", "Select by", StreamSelector.Position, "stream-select-mode",
                (StreamSelector.Position, "Track number"), (StreamSelector.Index, "Stream index"),
                (StreamSelector.Language, "Language"), (StreamSelector.Title, "Title"), (StreamSelector.Default, "Default flag"))
                with { DocId = "setting/stream.select/mode", ResetsOnChange = "value" },
            SettingDefinition.Text("value", "Value", "1") with { DocId = "setting/stream.select/value", ChoicesPort = "collection", ChoicesFrom = ctx => SelectorChoices(ctx, kind) },
        },
        Validator = ctx => ValidateSelector(ctx, kind),
    };

    /// <summary>
    /// The value field of Select Stream follows "Select by": the tracks of the file with their names, the stream indices, the languages the
    /// file has, or its titles. Without an inspected file only the languages can be offered (a list of common ones). Null: keep a text box.
    /// </summary>
    internal static IReadOnlyList<ChoiceOption>? SelectorChoices(DynamicChoiceContext ctx, MediaKind kind)
    {
        var mode = ctx.Settings.String("mode");
        var streams = ctx.Media?.OfKind(kind).ToList();
        switch (mode)
        {
            case StreamSelector.Position when streams is { Count: > 0 }:
                return streams.Select((s, i) => new ChoiceOption((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), $"{i + 1} · {StreamLabels.Label(s)}")).ToList();
            case StreamSelector.Index when streams is { Count: > 0 }:
                return streams.Select(s => new ChoiceOption(s.Index.ToString(System.Globalization.CultureInfo.InvariantCulture), $"{s.Index} · {StreamLabels.Label(s)}")).ToList();
            case StreamSelector.Language when streams is { Count: > 0 }:
                return streams.Where(s => !string.IsNullOrWhiteSpace(s.Language)).Select(s => s.Language!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(code => new ChoiceOption(code, StreamLabels.LanguageName(code) is { } n && n != code ? $"{n} ({code})" : code)).ToList()
                    is { Count: > 0 } found ? found : null;
            case StreamSelector.Language:
                return StreamLabels.CommonLanguages.Select(c => new ChoiceOption(c.Code, $"{c.Name} ({c.Code})")).ToList();
            case StreamSelector.Title when streams is { Count: > 0 }:
                return streams.Where(s => !string.IsNullOrWhiteSpace(s.Title)).Select(s => s.Title!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(t => new ChoiceOption(t, t)).ToList() is { Count: > 0 } titles ? titles : null;
            default:
                return null;
        }
    }

    private static void ValidateMediaInput(NodeValidationContext ctx)
    {
        var path = ctx.Settings.OptionalString("path");
        if (path is null)
        {
            ctx.Error("PATH_REQUIRED", "No file has been chosen for this Media Input.",
                "Select the media file this node should read.", "path");
            return;
        }

        var info = ctx.Environment.Media?.Get(path);
        ValidateStreamSockets(ctx, info);
        if (ctx.Mode == WorkflowMode.Local)
        {
            if (!File.Exists(path))
            {
                ctx.Error("INPUT_FILE_MISSING", $"The file '{path}' does not exist on this machine.",
                    "Choose an existing file, or switch to Developer mode if it will run on another machine.", "path");
                return;
            }
            if (ctx.Environment.Media is not null && info is null)
                ctx.Error("PROBE_FAILED", $"FFprobe could not read '{path}', so its streams are unknown.",
                    "Check that the file is a valid media file and not damaged or still being written.", "path");
            else if (ctx.Environment.Media is null)
                ctx.Info("PROBE_UNAVAILABLE", "This file has not been inspected, so stream details are unknown.",
                    "Run FFprobe on it to validate stream selections.", "path");
            return;
        }

        if (info is null)
            ctx.Info("STREAMS_ASSUMED",
                $"Developer mode: '{path}' was not inspected. Which streams it has, and its size, frame rate and sample rate, are unknown here.",
                "A Separate Streams node splits a kind into single streams; use its \"+\" to declare how many the file will have. Nodes that need the size or frame rate ask for it where it is used.", "path");
    }

    /// <summary>
    /// A numbered stream socket that something is connected to, on a file that does not have that many streams of the kind.
    /// Only checked once the file has been inspected; without it there is nothing to compare with.
    /// </summary>
    internal static void ValidateStreamSockets(NodeValidationContext ctx, MediaInfo? info)
    {
        if (info is null) return;
        foreach (var c in ctx.Workflow.Connections.Where(c => c.FromNode == ctx.Node.Id))
            foreach (var family in ctx.Definition.OutputFamilies)
                if (family.TryParse(c.FromPort, out var number) && number > info.OfKind(family.Kind).Count())
                {
                    var have = info.OfKind(family.Kind).Count();
                    ctx.Error("STREAM_SOCKET_MISSING",
                        $"{family.NameFor(number)} is connected, but this file has {(have == 0 ? "no" : "only " + have)} {family.Kind.Noun()} stream{(have == 1 ? "" : "s")}.",
                        "Reconnect the wire to a socket the file has, or choose a different file.", portId: c.FromPort);
                }
    }

    private static void ValidateSelector(NodeValidationContext ctx, MediaKind kind)
    {
        var mode = ctx.Settings.String("mode");
        var value = ctx.Settings.String("value");
        var media = ctx.SourceMedia("collection");

        if (media is not null)
        {
            var candidates = media.OfKind(kind).ToList();
            if (StreamSelector.Resolve(candidates, mode, value, out var problem) is null)
            {
                var available = candidates.Count == 0
                    ? $"The file has no {kind.Noun()} streams."
                    : "Available: " + string.Join("; ", candidates.Select(s => s.Describe())) + ".";
                ctx.Error("STREAM_NOT_FOUND", $"{problem} {available}",
                    "Change the selection, or connect a different file.", "value");
            }
            return;
        }

        if (StreamSelector.SymbolicSpecifier(kind, mode, value, out var symbolicProblem) is null)
            ctx.Error(mode == StreamSelector.Default ? "SELECTOR_NEEDS_MEDIA_INFO" : "SETTING_INVALID",
                symbolicProblem ?? "This selection is not valid.",
                mode == StreamSelector.Default
                    ? "Select by track number, stream index, language or title instead, or make the file available so it can be inspected."
                    : "Correct the value.", "value");
    }

    private static void ValidateScale(NodeValidationContext ctx)
    {
        int w = ctx.Settings.Int("width"), h = ctx.Settings.Int("height");
        if (w == 0 || h == 0)
            ctx.Error("SETTING_INVALID", "Width and height cannot be 0.",
                "Use a positive size, or -2 to keep the aspect ratio automatically.", w == 0 ? "width" : "height");
        else if (w < 0 && h < 0)
            ctx.Error("SETTING_INVALID", "Width and height cannot both be automatic.",
                "Give one of them a real size and leave the other at -2.", "width");
    }

    private static void ValidateConcat(NodeValidationContext ctx)
    {
        var connected = Enumerable.Range(1, 32).Count(i => ctx.IsConnected($"clip{i}"));
        if (connected < 2)
            ctx.Error("NOTHING_CONNECTED", "Concatenate needs at least two clips.", "Connect clips to the sockets; the dashed socket at the bottom adds another.", "clip1");

        int w = ctx.Settings.Int("width"), h = ctx.Settings.Int("height");
        if ((w > 0) != (h > 0))
            ctx.Error("SETTING_INVALID", "Set both the target width and height, or leave both at 0 to follow the first clip.", null, w > 0 ? "height" : "width");
    }

    private static void ValidateOutputPath(NodeValidationContext ctx, out ContainerInfo? container)
    {
        container = null;
        var path = ctx.Settings.OptionalString("path");
        if (path is null)
        {
            ctx.Error("PATH_REQUIRED", "No output file has been chosen.", "Choose where the result should be written.", "path");
            return;
        }
        var ext = ContainerRules.ExtensionOf(path);
        if (ext is null)
        {
            ctx.Error("EXTENSION_REQUIRED", $"'{path}' has no file extension.",
                "FFmpeg picks the container format from the extension. Use something like .mp4, .mkv or .webm.", "path");
            return;
        }
        container = ContainerRules.ForPath(path);
        if (container is null)
        {
            ctx.Warning("CONTAINER_UNKNOWN", $"'.{ext}' is not a container this tool knows, so codec compatibility cannot be checked.",
                "FFmpeg will still choose a muxer from the extension.", "path");
            return;
        }
        ctx.RequireMuxer(container.Muxer, "path");
    }

    private static void ValidateVideoEncoding(NodeValidationContext ctx, string codecId, string qualityId = "quality")
    {
        var codec = ctx.Settings.String(codecId);
        ctx.RequireEncoder(codec, codecId);

        var q = ctx.Settings.Int(qualityId);
        if (EncoderRules.QualityRange(codec) is { } range && (q < range.Min || q > range.Max))
            ctx.Error("SETTING_INVALID", $"Quality {q} is outside the {range.Min}-{range.Max} range that {codec} accepts.",
                "Lower numbers mean higher quality and bigger files. Around 18-23 is a common range for H.264/H.265.", qualityId);

        if (!EncoderRules.UsesNamedPreset(codec) && ctx.Definition.FindSetting("preset") is not null)
            ctx.Info("PRESET_IGNORED", $"The encoder preset only applies to libx264 and libx265; '{codec}' ignores it.", null, "preset");
    }

    private static void ValidateAudioEncoding(NodeValidationContext ctx, string codecId, string bitrateId)
    {
        var codec = ctx.Settings.String(codecId);
        ctx.RequireEncoder(codec, codecId);

        var bitrate = ctx.Settings.OptionalString(bitrateId);
        if (EncoderRules.IsLossyAudio(codec) && bitrate is not null && !BitrateRegex.IsMatch(bitrate))
            ctx.Error("SETTING_INVALID", $"'{bitrate}' is not a valid bitrate.",
                "Write a number with an optional k or M suffix, for example 128k or 0.5M.", bitrateId);
    }

    private static void ValidateExport(NodeValidationContext ctx)
    {
        ValidateOutputPath(ctx, out var container);
        ValidateVideoEncoding(ctx, "videoCodec");
        ValidateAudioEncoding(ctx, "audioCodec", "audioBitrate");

        if (container is null) return;
        foreach (var p in ContainerRules.VideoCodecProblems(container, ctx.Settings.String("videoCodec")))
            if (!container.AudioOnly)
                ctx.Error("CONTAINER_CODEC_MISMATCH", p, "Pick a codec the container supports, or change the output file extension (for example to .mkv, which accepts almost anything).", "videoCodec");
        foreach (var p in ContainerRules.AudioCodecProblems(container, ctx.Settings.String("audioCodec")))
            ctx.Error("CONTAINER_CODEC_MISMATCH", p, "Pick a codec the container supports, or change the output file extension.", "audioCodec");
    }

    private static void ValidateMux(NodeValidationContext ctx)
    {
        ValidateOutputPath(ctx, out _);
    }
}
