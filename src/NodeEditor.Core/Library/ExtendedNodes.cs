using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;
using NodeEditor.Media;

namespace NodeEditor.Core.Library;

public static class ExtendedNodeIds
{
    // sources
    public const string ImageInput = "image.input";
    public const string ColorSource = "source.color";
    public const string TestPattern = "source.testpattern";
    public const string SilenceSource = "source.silence";
    public const string ToneSource = "source.tone";
    public const string SubtitleInput = "subtitle.input";
    // clip <-> frames/samples
    public const string ClipVideo = "clip.video";
    public const string ClipAudio = "clip.audio";
    public const string ClipCompose = "clip.compose";
    public const string ClipFromStreams = "clip.from_streams";
    public const string CombineVideo = "stream.combine_video";
    public const string CombineAudio = "stream.combine_audio";
    public const string CombineSubtitle = "stream.combine_subtitle";
    public const string CombineData = "stream.combine_data";
    public const string CombineAttachments = "stream.combine_attachments";
    public const string ClipReplaceAudio = "clip.replace_audio";
    public const string ClipSpeed = "clip.speed";
    public const string ClipTransition = "clip.transition";
    // video
    public const string VideoTrim = "video.trim";
    public const string VideoCrop = "video.crop";
    public const string VideoTransform = "video.transform";
    public const string VideoRotate = "video.rotate";
    public const string VideoFps = "video.fps";
    public const string VideoFade = "video.fade";
    public const string VideoFit = "video.fit";
    public const string VideoBlur = "video.blur";
    public const string VideoSharpen = "video.sharpen";
    public const string VideoColor = "video.color";
    public const string VideoHue = "video.hue";
    public const string VideoGrayscale = "video.grayscale";
    public const string VideoDenoise = "video.denoise";
    public const string VideoDeinterlace = "video.deinterlace";
    public const string VideoDelay = "video.delay";
    public const string VideoOverlay = "video.overlay";
    public const string VideoBlend = "video.blend";
    public const string VideoMask = "video.mask";
    public const string VideoText = "video.text";
    public const string VideoCustom = "video.custom";
    // audio
    public const string AudioFade = "audio.fade";
    public const string AudioDelay = "audio.delay";
    public const string AudioTrim = "audio.trim";
    public const string AudioMix = "audio.mix";
    public const string AudioJoin = "audio.join";
    public const string AudioChannels = "audio.channels";
    public const string AudioNormalize = "audio.normalize";
    public const string AudioFrequency = "audio.frequency";
    public const string AudioCustom = "audio.custom";
    // subtitles
    public const string SubtitleBurn = "subtitle.burn";
    public const string SubtitleExtract = "subtitle.extract";
    public const string SubtitleOffset = "subtitle.offset";
    public const string EncodeSubtitle = "encode.subtitle";
    // outputs
    public const string OutputImage = "output.image";
    public const string OutputAudio = "output.audio";
    public const string OutputGif = "output.gif";
    public const string OutputStream = "output.stream";
    public const string OutputHls = "output.hls";
    // analysis
    public const string AnalyzeVolume = "analyze.volume";
    public const string AnalyzeLoudness = "analyze.loudness";
    public const string AnalyzeSilence = "analyze.silence";
    public const string AnalyzeCrop = "analyze.crop";
    public const string AnalyzeScenes = "analyze.scenes";
    public const string AnalyzeBlack = "analyze.black";

    /// <summary>The nodes that end a branch with a measurement instead of a file.</summary>
    public static readonly string[] AnalysisNodes = { AnalyzeVolume, AnalyzeLoudness, AnalyzeSilence, AnalyzeCrop, AnalyzeScenes, AnalyzeBlack };
}

/// <summary>
/// Everything beyond the first milestone: sources, compositing, audio and subtitle work, extra
/// outputs, streaming and analysis. Each definition carries its own help text, which becomes its documentation.
/// </summary>
public static class ExtendedNodes
{
    /// <summary>The growing stream sockets of Combine Streams into Clip.</summary>
    public static readonly DynamicInputSpec ClipStreamSockets = new()
    {
        Setting = "sockets", Max = 24, Noun = "stream", DefaultList = "video1,audio1",
        Kinds = new[] { MediaKind.Video, MediaKind.Audio, MediaKind.Subtitle, MediaKind.Data, MediaKind.Attachment },
    };

    // ---------- shared ports ----------
    private static PortDefinition FramesIn(string id = "frames", string name = "Frames", string? help = null) =>
        new(id, name, SocketType.DecodedVideo, DocId: help is null ? "port/shared/frames-in" : null)
        { Help = help ?? "Decoded video frames to work on." };

    private static PortDefinition FramesOut(string id = "frames", string name = "Frames", string? help = null) =>
        new(id, name, SocketType.DecodedVideo, DocId: help is null ? "port/shared/frames-out" : null)
        { Help = help ?? "The processed video frames." };

    private static PortDefinition SamplesIn(string id = "samples", string name = "Samples", string? help = null) =>
        new(id, name, SocketType.DecodedAudio, DocId: help is null ? "port/shared/samples-in" : null)
        { Help = help ?? "Decoded audio samples to work on." };

    private static PortDefinition SamplesOut(string id = "samples", string name = "Samples", string? help = null) =>
        new(id, name, SocketType.DecodedAudio, DocId: help is null ? "port/shared/samples-out" : null)
        { Help = help ?? "The processed audio samples." };

    private static PortDefinition ClipIn(string id = "clip", string name = "Clip", string? help = null, bool optional = false) =>
        new(id, name, SocketType.Clip, Optional: optional, DocId: help is null ? "port/shared/clip-in" : null)
        { Help = help ?? "A clip: picture and sound together." };

    private static PortDefinition ClipOut(string id = "clip", string name = "Clip", string? help = null) =>
        new(id, name, SocketType.Clip, DocId: help is null ? "port/shared/clip-out" : null)
        { Help = help ?? "The resulting clip." };

    // ---------- shared settings ----------
    private static SettingDefinition StartAt(string id = "start", string name = "Starts at") =>
        SettingDefinition.Time(id, name, "0") with { Socket = true, DocId = "setting/shared/time-start", Help = "When it begins, in seconds or minutes:seconds (1:30.5).", Unit = "time" };

    private static SettingDefinition Duration(string id = "duration", string name = "Duration", double dflt = 1) =>
        SettingDefinition.Number(id, name, dflt, 0.01, 86400) with { Socket = true, DocId = "setting/shared/duration-seconds", Help = "How long it lasts, in seconds.", Unit = "s" };

    private static SettingDefinition Width(double dflt = 1280) => SettingDefinition.Int("width", "Width", (long)dflt, 1, 16384) with
    { Socket = true, DocId = "setting/shared/width", Help = "Width in pixels.", Unit = "px" };

    private static SettingDefinition Height(double dflt = 720) => SettingDefinition.Int("height", "Height", (long)dflt, 1, 16384) with
    { Socket = true, DocId = "setting/shared/height", Help = "Height in pixels.", Unit = "px" };

    private static SettingDefinition Fps(double dflt = 30) => SettingDefinition.Number("fps", "Frame rate", dflt, 1, 1000) with
    { Socket = true, DocId = "setting/shared/fps", Help = "Frames per second.", Unit = "fps" };

    private static SettingDefinition ColorText(string id, string name, string dflt, string help) =>
        SettingDefinition.Text(id, name, dflt) with { DocId = "setting/shared/color", Help = help, Color = ColorStyle.Ffmpeg };

    private static SettingDefinition Opacity(double dflt = 1) => SettingDefinition.Number("opacity", "Opacity", dflt, 0, 1) with
    { Help = "0 is invisible, 1 is fully opaque." };

    private static SettingDefinition SampleRate(long dflt = 48000) => SettingDefinition.Int("sampleRate", "Sample rate", dflt, 8000, 384000) with
    { DocId = "setting/shared/sample-rate", Help = "Audio samples per second. 48000 is standard for video, 44100 for music.", Unit = "Hz" };

    private static SettingDefinition Filter(string id, string name, string dflt, string help) =>
        SettingDefinition.Text(id, name, dflt) with { Help = help };

    private static SettingDefinition OutName(string help) => StandardNodes.OutName(help);

    private static SettingDefinition OverwriteS() => SettingDefinition.Bool("overwrite", "Overwrite existing file", true) with
    { DocId = "setting/shared/overwrite", Help = "Replace the output file if it exists. Off makes FFmpeg refuse instead." };

    private static SettingDefinition ExtraS() => SettingDefinition.Text("extraArgs", "Extra FFmpeg arguments", "") with
    { DocId = "setting/shared/extra-args", Advanced = true, Help = "Advanced: extra options added to the command as written. Not checked by the editor." };

    /// <summary>The way back from Separate Streams: single streams gathered into one combined socket, one node per kind.</summary>
    private static void RegisterCombiners(NodeCatalog c)
    {
        foreach (var (id, name, kind) in new[]
        {
            (ExtendedNodeIds.CombineVideo, "Combine Video Streams", MediaKind.Video),
            (ExtendedNodeIds.CombineAudio, "Combine Audio Streams", MediaKind.Audio),
            (ExtendedNodeIds.CombineSubtitle, "Combine Subtitle Streams", MediaKind.Subtitle),
            (ExtendedNodeIds.CombineData, "Combine Data Streams", MediaKind.Data),
            (ExtendedNodeIds.CombineAttachments, "Combine Attachments", MediaKind.Attachment),
        })
        {
            var noun = kind.Noun();
            var plural = kind == MediaKind.Attachment ? "attachments" : $"{noun} streams";
            var single = kind == MediaKind.Attachment ? "attachment" : $"{noun} stream";
            var title = DynamicInputSpec.TitleOf(kind);
            c.Register(new NodeDef(id, name, NodeCategory.StreamManagement)
            {
                KeywordList = new[] { "combine", "merge", "gather", "collect", "bundle", "join", "streams", noun },
                DynamicSpec = new DynamicInputSpec { Setting = "inputCount", Max = 32, IdOf = i => $"stream{i}", SocketType = SocketType.Stream(kind), Noun = single },
                DynamicInputs = s => Enumerable.Range(1, Math.Clamp(s.Int("inputCount"), 0, 32))
                    .Select(i => new PortDefinition($"stream{i}", $"{title} {i}", SocketType.Stream(kind), Optional: true, DocId: $"port/{id}/in/stream")
                    { Help = $"One {single} to add to the combined {plural}." }).ToList(),
                OutputPorts = new[]
                {
                    new PortDefinition("streams", char.ToUpperInvariant(plural[0]) + plural[1..], SocketType.Collection(kind), DocId: $"port/{id}/out/streams")
                    { Help = $"All the connected {plural}, in socket order, as one combined socket." },
                },
                SettingList = new[]
                {
                    SettingDefinition.Int("inputCount", $"Number of {plural}", 1, 0, 32) with { Hidden = true, Help = "How many sockets the node has. Changed by connecting to the dashed socket and by the N panel." },
                },
                HelpText = new NodeHelp($"Gathers single {plural} into one combined socket.",
                    $"The opposite of Separate {char.ToUpperInvariant(plural[0])}{plural[1..]}: every {single} you connect is added to one bundle, in socket order, so a single wire carries them to a Mux Streams node, a Select Stream node or another Separate node. The streams may come from different files.",
                    $"Several {plural} from different inputs usually have to be written together; the bundle keeps them in one place and one order.",
                    $"Connect a {single} to the first socket, then to the dashed socket underneath to add another one. The N panel removes sockets.")
                { Limitations = new[] { "The streams are gathered, not joined end to end: for that, use Concatenate Clips on whole clips.", "At least one stream must be connected." } },
                Validator = ctx =>
                {
                    if (!Enumerable.Range(1, 32).Any(i => ctx.IsConnected($"stream{i}")))
                        ctx.Error("NOTHING_CONNECTED", $"Connect at least one {single}.", "The dashed socket at the bottom adds another one.", "stream1");
                },
            });
        }
    }

    public static void Register(NodeCatalog catalog)
    {
        RegisterCombiners(catalog);
        RegisterSources(catalog);
        RegisterBridges(catalog);
        RegisterVideo(catalog);
        RegisterCompositing(catalog);
        RegisterAudio(catalog);
        RegisterSubtitles(catalog);
        RegisterOutputs(catalog);
        RegisterAnalysis(catalog);
        RegisterAdvanced(catalog);
    }

    // =====================================================================================
    private static void RegisterSources(NodeCatalog c)
    {
        c.Register(new NodeDef(ExtendedNodeIds.ImageInput, "Image Input", NodeCategory.InputSource)
        {
            KeywordList = new[] { "picture", "png", "jpg", "logo", "still", "photo", "watermark", "slide" },
            OutputPorts = new[] { ClipOut("clip", "Clip", "The image as a silent video clip that lasts for the chosen duration.") with { DocId = "port/image.input/out/clip" } },
            SettingList = new[]
            {
                SettingDefinition.Path("path", "Image file") with { Socket = true, Help = "A PNG, JPG, WebP, BMP or other still image." },
                Duration("duration", "Duration", 5) with { Help = "How long the image should last as a clip. For a logo overlay, make it at least as long as the video it sits on." },
                Fps(30) with { Help = "Frame rate of the clip made from the image." },
            },
            HelpText = new NodeHelp(
                "Turns a still image into a clip so it can be overlaid, used as a title card or joined into a slideshow.",
                "The image is read once and repeated for the chosen duration at the chosen frame rate. It has no sound.",
                "Pictures are not video, so they need a duration before they can take part in a timeline. This node supplies it.",
                "Use it for logos and watermarks (then Clip Video Frames, then Overlay), title slides, or photos in a sequence.")
            { FfmpegOptions = new[] { "-loop 1 -framerate FPS -t DURATION -i image" } },
            Validator = ctx =>
            {
                var path = ctx.Settings.OptionalString("path");
                if (path is null) { ctx.Error("PATH_REQUIRED", "No image file has been chosen.", "Select the picture this node should read.", "path"); return; }
                if (ctx.Mode == WorkflowMode.Local && !File.Exists(path))
                    ctx.Error("INPUT_FILE_MISSING", $"The file '{path}' does not exist on this machine.", "Choose an existing image.", "path");
            },
        });

        c.Register(new NodeDef(ExtendedNodeIds.ColorSource, "Color Source", NodeCategory.InputSource)
        {
            KeywordList = new[] { "solid", "background", "blank", "black", "canvas", "generate" },
            OutputPorts = new[] { FramesOut("frames", "Frames", "A video made of one solid color.") with { DocId = "port/source.color/out/frames" } },
            SettingList = new[]
            {
                ColorText("color", "Color", "black", "A color name (black, red, white) or hex such as 0x1E90FF."),
                Width(1920), Height(1080), Fps(30), Duration("duration", "Duration", 5),
            },
            HelpText = new NodeHelp("Generates a solid-color video, handy as a background or a black gap.",
                "Creates frames of one color at the size, frame rate and length you choose. Nothing is read from a file.",
                "Backgrounds for text and overlays, black leaders and gaps, and placeholders while you build a workflow.",
                "Put text on it for a title card, or use it as the base layer under picture-in-picture."),
            Validator = ctx => ValidatePositiveSize(ctx),
        });

        c.Register(new NodeDef(ExtendedNodeIds.TestPattern, "Test Pattern", NodeCategory.InputSource)
        {
            KeywordList = new[] { "bars", "testsrc", "calibration", "generate", "pattern", "smpte" },
            OutputPorts = new[] { FramesOut("frames", "Frames", "A generated test picture.") with { DocId = "port/source.testpattern/out/frames" } },
            SettingList = new[]
            {
                SettingDefinition.ChoiceH("pattern", "Pattern", "testsrc2", "test-pattern",
                    ("testsrc2", "Test chart with timer", "A colourful chart with a moving gradient and a running clock; good for checking sync and playback."),
                    ("smptebars", "SMPTE colour bars", "The classic broadcast colour bars."),
                    ("rgbtestsrc", "RGB test pattern", "Red, green and blue patches to check channel order."),
                    ("yuvtestsrc", "YUV test pattern", "A YUV gradient chart for checking chroma handling"))
                    with { Help = "Which generated picture to produce." },
                Width(1280), Height(720), Fps(30), Duration("duration", "Duration", 5),
            },
            HelpText = new NodeHelp("Generates a standard test picture for trying a workflow without any media.",
                "FFmpeg builds the picture itself, so no input file is needed.",
                "It lets you check overlays, transitions and encoders quickly, and verify audio/video sync with the moving timer.",
                "Use it to experiment, to build a sync test, or as a stand-in while the real footage is not at hand."),
            Validator = ctx => ValidatePositiveSize(ctx),
        });

        c.Register(new NodeDef(ExtendedNodeIds.SilenceSource, "Silence", NodeCategory.InputSource)
        {
            KeywordList = new[] { "mute", "quiet", "blank audio", "generate", "gap" },
            OutputPorts = new[] { SamplesOut("samples", "Samples", "Audio that is completely silent.") with { DocId = "port/source.silence/out/samples" } },
            SettingList = new[]
            {
                Duration("duration", "Duration", 5), SampleRate(),
                SettingDefinition.ChoiceH("layout", "Channels", "stereo", "channel-layout",
                    ("mono", "Mono", "One channel."), ("stereo", "Stereo", "Left and right channels."))
                    with { Help = "Number of audio channels." },
            },
            HelpText = new NodeHelp("Generates silent audio of a chosen length.",
                "Produces samples with no sound for the given duration, sample rate and channel layout.",
                "Joining clips requires every clip to have audio; a silent clip fills the gap for a picture-only source. It is also useful as the base of a mix.",
                "Add a silent track to a video with no audio, or pad a gap in an audio edit."),
        });

        c.Register(new NodeDef(ExtendedNodeIds.ToneSource, "Tone Generator", NodeCategory.InputSource)
        {
            KeywordList = new[] { "sine", "beep", "frequency", "sound", "generate", "test tone" },
            OutputPorts = new[] { SamplesOut("samples", "Samples", "A steady sine tone.") with { DocId = "port/source.tone/out/samples" } },
            SettingList = new[]
            {
                SettingDefinition.Number("frequency", "Frequency", 440, 20, 20000) with { Unit = "Hz", Help = "Pitch of the tone. 440 Hz is the musical note A, 1000 Hz is the usual test tone." },
                Duration("duration", "Duration", 5), SampleRate(),
            },
            HelpText = new NodeHelp("Generates a sine tone of a chosen pitch and length.",
                "A mathematically pure sine wave at the given frequency.",
                "Useful for sync beeps, level checks and testing mix and fade nodes without needing a recording.",
                "Use it to check that audio reaches the output, or to build a sync-test file with the Test Pattern."),
        });

        c.Register(new NodeDef(ExtendedNodeIds.SubtitleInput, "Subtitle File Input", NodeCategory.InputSource)
        {
            KeywordList = new[] { "srt", "ass", "vtt", "captions", "subs", "external subtitles", "sidecar" },
            OutputPorts = new[] { new PortDefinition("subtitle", "Subtitle streams", SocketType.Collection(MediaKind.Subtitle), DocId: "port/subtitle.input/out/subtitle")
                { Help = "The subtitle tracks found in the file, combined into one socket (like Media Input). Use Separate Subtitle Streams to split them.", PresentWhen = i => i.OfKind(MediaKind.Subtitle).Any() } },
            Families = new[]
            {
                new PortFamily("subtitle", "Subtitle", MediaKind.Subtitle, "subtitleCount", "port/subtitle.input/out/subtitle-track", 1)
                    { Help = "One subtitle track of the file (an .srt has exactly one). Only shown in projects that already use it.", OnlyWhenConnected = true },
            },
            SettingList = new[] { SettingDefinition.Path("path", "Subtitle file") with { Socket = true, Help = "An .srt, .ass, .ssa or .vtt file." }, StandardNodes.CountSetting("subtitleCount", 1) },
            HelpText = new NodeHelp("Reads a separate subtitle file so it can be burned into the picture, converted or muxed into a video.",
                "Works like Media Input but for a subtitle-only file. The subtitle tracks come out together on one socket; a Separate Subtitle Streams node splits them if needed.",
                "Many subtitles come as separate .srt or .ass files. This brings them into the same graph as everything else.",
                "Use it when you have subtitles from a different source than the video."),
            Validator = ctx =>
            {
                var path = ctx.Settings.OptionalString("path");
                if (path is null) { ctx.Error("PATH_REQUIRED", "No subtitle file has been chosen.", "Select an .srt, .ass or .vtt file.", "path"); return; }
                StandardNodes.ValidateStreamSockets(ctx, ctx.Environment.Media?.Get(path));
                if (ctx.Mode == WorkflowMode.Local && !File.Exists(path))
                    ctx.Error("INPUT_FILE_MISSING", $"The file '{path}' does not exist on this machine.", "Choose an existing subtitle file.", "path");
            },
        });
    }

    private static void ValidatePositiveSize(NodeValidationContext ctx)
    {
        if (ctx.Settings.Int("width") < 1 || ctx.Settings.Int("height") < 1)
            ctx.Error("SETTING_INVALID", "Width and height must be at least 1.", null, "width");
    }

    // =====================================================================================
    private static void RegisterBridges(NodeCatalog c)
    {
        c.Register(new NodeDef(ExtendedNodeIds.ClipVideo, "Clip Video Frames", NodeCategory.StreamManagement)
        {
            Bridge = true,
            KeywordList = new[] { "split", "extract video", "picture", "frames", "bridge", "decode" },
            InputPorts = new[] { ClipIn("clip", "Clip", "The clip whose picture you want to edit.") with { DocId = "port/clip.video/in/clip" } },
            OutputPorts = new[] { FramesOut("frames", "Frames", "The clip's video as editable frames.") with { DocId = "port/clip.video/out/frames" } },
            HelpText = new NodeHelp("Takes the picture out of a clip so video effects can be applied to it.",
                "A clip carries picture and sound together. Effects such as crop, overlay and text only work on the picture, so this node hands over just the frames.",
                "It keeps the sound path separate and untouched; combine them again afterwards with Clip From Frames and Samples.",
                "Place it right after a Media Input or after Trim/Concatenate whenever you want to apply a video effect.")
            { Limitations = new[] { "Fails if the clip has no video." } },
        });
        c.Register(new NodeDef(ExtendedNodeIds.ClipAudio, "Clip Audio Samples", NodeCategory.StreamManagement)
        {
            Bridge = true,
            KeywordList = new[] { "split", "extract audio", "sound", "samples", "bridge", "decode" },
            InputPorts = new[] { ClipIn("clip", "Clip", "The clip whose sound you want to edit.") with { DocId = "port/clip.audio/in/clip" } },
            OutputPorts = new[] { SamplesOut("samples", "Samples", "The clip's audio as editable samples.") with { DocId = "port/clip.audio/out/samples" } },
            HelpText = new NodeHelp("Takes the sound out of a clip so audio effects can be applied to it.",
                "Audio effects (volume, fade, mix, channels) work on raw samples. This node hands over the clip's audio only.",
                "It separates sound from picture so each can be edited on its own path.",
                "Place it after a Media Input whenever you want to adjust, mix or replace the audio.")
            { Limitations = new[] { "Fails if the clip has no audio." } },
        });
        c.Register(new NodeDef(ExtendedNodeIds.ClipFromStreams, "Combine Streams into Clip", NodeCategory.StreamManagement)
        {
            Bridge = true,
            KeywordList = new[] { "combine", "merge", "back to clip", "join picture and sound", "bridge", "assemble", "streams to clip", "mux", "subtitle", "attachment", "chapters" },
            DynamicSpec = ClipStreamSockets,
            DynamicInputs = s => ClipStreamSockets.KindedPorts(s)
                .Concat(new[]
                {
                    new PortDefinition("chapters", "Chapters", SocketType.Chapters, Optional: true) { Help = "The chapter list to keep, from a Media Input (optional)." },
                    new PortDefinition("metadata", "Metadata", SocketType.Metadata, Optional: true) { Help = "The file's title, artist and other tags to keep, from a Media Input (optional)." },
                }).ToList(),
            OutputPorts = new[] { ClipOut("clip", "Clip", "A clip made of the connected streams.") with { DocId = "port/clip.from_streams/out/clip" } },
            SettingList = new[]
            {
                SettingDefinition.Text("sockets", "Stream sockets", "video1,audio1") with { Hidden = true, Help = "The stream sockets of the node, in order. Changed by connecting to the dashed socket and by the N panel." },
            },
            HelpText = new NodeHelp("Puts separated streams back together into a clip.",
                "Takes single streams (the sockets Separate Streams or Select Stream give): video, audio, subtitle, data and attachment, plus chapters and metadata, and makes a clip of them. The first video and the first audio stream are the clip's picture and sound, so Trim Clip, Concatenate and the other clip nodes can work on them again. Every further stream travels with the clip to Export Clip, which copies it into the file.",
                "Splitting a file into streams is a way out of the clip; this is the way back in, with every kind of stream a video file can hold.",
                "Start with one video and one audio socket. Connect a stream to the dashed socket at the bottom to add another one of any kind; the N panel removes sockets.")
            { Limitations = new[] { "At least one stream must be connected.", "The first video and first audio stream must be the original streams (not the output of an Encode node).",
                "Extra audio, video, subtitle, data and attachment streams are only carried to Export Clip: clip nodes that change the picture or sound (Trim, Concatenate...) leave them out." } },
            Validator = ctx =>
            {
                var any = ClipStreamSockets.Ids(ctx.Settings).Any(ctx.IsConnected);
                if (!any)
                    ctx.Error("NOTHING_CONNECTED", "Connect at least one stream.", "Connect a stream to a socket; the dashed socket at the bottom adds another one.", portId: ClipStreamSockets.Ids(ctx.Settings).FirstOrDefault());
            },
        });
        c.Register(new NodeDef(ExtendedNodeIds.ClipCompose, "Clip From Frames and Samples", NodeCategory.StreamManagement)
        {
            Bridge = true,
            KeywordList = new[] { "combine", "merge", "join picture and sound", "bridge", "assemble" },
            InputPorts = new[]
            {
                FramesIn("frames", "Frames", "The picture of the new clip (optional).") with { Optional = true },
                SamplesIn("samples", "Samples", "The sound of the new clip (optional).") with { Optional = true },
            },
            OutputPorts = new[] { ClipOut("clip", "Clip", "A clip made of the connected picture and sound.") with { DocId = "port/clip.compose/out/clip" } },
            HelpText = new NodeHelp("Assembles edited frames and samples back into a clip for export.",
                "Gives picture and/or sound a common wrapper (a clip) so the Export node can write them.",
                "Effects work on frames and samples, outputs work on clips; this is the way back.",
                "Place it just before Export Clip after your video and audio effects.")
            { Limitations = new[] { "At least one of Frames or Samples must be connected." } },
            Validator = ctx =>
            {
                if (!ctx.IsConnected("frames") && !ctx.IsConnected("samples"))
                    ctx.Error("NOTHING_CONNECTED", "Connect video frames, audio samples or both.", null, portId: "frames");
            },
        });
        c.Register(new NodeDef(ExtendedNodeIds.ClipReplaceAudio, "Replace Audio", NodeCategory.StreamManagement)
        {
            KeywordList = new[] { "swap audio", "dub", "music", "voiceover", "soundtrack", "audio replacement" },
            InputPorts = new[]
            {
                ClipIn("clip", "Clip", "The clip whose picture is kept.") with { DocId = "port/clip.replace_audio/in/clip" },
                SamplesIn("samples", "New audio", "The sound that replaces the clip's own audio.") with { DocId = "port/clip.replace_audio/in/samples" },
            },
            OutputPorts = new[] { ClipOut("clip", "Clip", "The clip with its audio replaced.") with { DocId = "port/clip.replace_audio/out/clip" } },
            SettingList = new[]
            {
                SettingDefinition.ChoiceH("fit", "Length", "picture", "audio-fit",
                    ("picture", "Match the picture", "The new audio is cut off where the picture ends, or followed by silence if it is shorter."),
                    ("asis", "Leave as it is", "The new audio keeps its own length, even if that is longer or shorter than the picture."))
                    with { Help = "What to do when the new audio and the picture are not the same length. Needs the clip's length to be known (Studio mode)." },
            },
            HelpText = new NodeHelp("Keeps a clip's picture and swaps its sound for other audio.",
                "The original audio is dropped and the connected samples become the clip's sound.",
                "Replacing a soundtrack, adding a voice-over or music over silent footage is a very common edit.",
                "Use it with Audio Mix to combine the new audio with the original before replacing."),
        });
        c.Register(new NodeDef(ExtendedNodeIds.ClipSpeed, "Change Speed", NodeCategory.ClipEditing)
        {
            KeywordList = new[] { "slow motion", "fast forward", "timelapse", "tempo", "faster", "slower", "retime" },
            InputPorts = new[] { ClipIn("clip", "Clip", "The clip to speed up or slow down.") with { DocId = "port/clip.speed/in/clip" } },
            OutputPorts = new[] { ClipOut("clip", "Clip", "The retimed clip.") with { DocId = "port/clip.speed/out/clip" } },
            SettingList = new[]
            {
                SettingDefinition.Number("factor", "Speed", 2, 0.1, 16) with { Unit = "x", Help = "2 plays twice as fast, 0.5 plays at half speed. Sound is changed in step and keeps its pitch." },
            },
            HelpText = new NodeHelp("Plays a clip faster or slower, picture and sound together.",
                "Picture timestamps are scaled by the factor and the sound is time-stretched with atempo, so pitch stays natural.",
                "Keeping picture and sound in sync while retiming needs both changed together, which is why it works on a whole clip.",
                "Use it for timelapses, slow motion or fitting a clip to a time slot.")
            { Limitations = new[] { "Slow motion does not invent new frames; it repeats them. Use a frame interpolation filter in a Custom Filter node for smoother results." },
              FfmpegOptions = new[] { "setpts=PTS/FACTOR", "atempo=FACTOR" } },
            Validator = ctx =>
            {
                var f = ctx.Settings.Double("factor");
                if (f is < 0.1 or > 16) ctx.Error("SETTING_INVALID", "Speed must be between 0.1 and 16.", null, "factor");
            },
        });
        c.Register(new NodeDef(ExtendedNodeIds.ClipTransition, "Transition", NodeCategory.ClipEditing)
        {
            KeywordList = new[] { "crossfade", "dissolve", "wipe", "slide", "xfade", "fade between", "between clips" },
            InputPorts = new[]
            {
                ClipIn("first", "First clip", "The clip that plays first and fades out.") with { DocId = "port/clip.transition/in/first" },
                ClipIn("second", "Second clip", "The clip that fades in after the transition.") with { DocId = "port/clip.transition/in/second" },
            },
            OutputPorts = new[] { ClipOut("clip", "Clip", "Both clips joined with the transition between them.") with { DocId = "port/clip.transition/out/clip" } },
            SettingList = new[]
            {
                SettingDefinition.ChoiceH("transition", "Style", "fade", "transition-style",
                    ("fade", "Cross-fade", "The first picture dissolves into the second."),
                    ("fadeblack", "Fade through black", "Fades to black, then up into the next clip."),
                    ("fadewhite", "Fade through white", "Fades to white, then into the next clip."),
                    ("dissolve", "Dissolve", "A grainier, pixel-wise dissolve."),
                    ("wipeleft", "Wipe left", "The second clip is revealed from right to left."),
                    ("wiperight", "Wipe right", "The second clip is revealed from left to right."),
                    ("wipeup", "Wipe up", "The second clip is revealed from bottom to top."),
                    ("wipedown", "Wipe down", "The second clip is revealed from top to bottom."),
                    ("slideleft", "Slide left", "The second clip pushes the first out to the left."),
                    ("slideright", "Slide right", "The second clip pushes the first out to the right."),
                    ("circleopen", "Circle open", "The second clip opens as a growing circle."),
                    ("circleclose", "Circle close", "The first clip closes into a shrinking circle."),
                    ("pixelize", "Pixelize", "Both pictures break into growing pixels and swap."),
                    ("radial", "Radial", "A clock-hand sweep reveals the second clip.")) with { Help = "The visual effect used to change from the first clip to the second." },
                Duration("duration", "Transition length", 1) with { Help = "How long the two clips overlap while the effect plays." },
                SettingDefinition.Time("offset", "Starts at") with { Socket = true, Help = "Time in the first clip at which the transition begins. Leave empty to start it so that it ends exactly when the first clip ends.", Unit = "time" },
                SettingDefinition.Int("width", "Width (0 = first clip)", 0, 0, 16384) with { Advanced = true, Unit = "px", Help = "Both clips are converted to this size. 0 uses the first clip's size, which is only known when the file can be inspected (Studio mode); in Developer mode set it here." },
                SettingDefinition.Int("height", "Height (0 = first clip)", 0, 0, 16384) with { Advanced = true, Unit = "px", Help = "Both clips are converted to this height. 0 uses the first clip's height." },
                SettingDefinition.Number("fps", "Frame rate (0 = first clip)", 0, 0, 1000) with { Advanced = true, Unit = "fps", Help = "Both clips are converted to this frame rate. 0 uses the first clip's." },
            },
            HelpText = new NodeHelp("Joins two clips with a visual transition (cross-fade, wipe, slide...) instead of a hard cut.",
                "For the transition length both clips overlap; the effect blends their pictures (xfade) and cross-fades their sound (acrossfade). The second clip is matched to the first clip's size and frame rate first.",
                "A plain Concatenate cuts instantly. A transition softens or stylises the change, and the result is shorter than the two clips added together by the transition length.",
                "Use it between scenes; pair with Trim to choose the exact material on each side.")
            { Limitations = new[] { "Both clips need video. If both have audio it is cross-faded; if only one has audio the transition is video-only for that part and the audio is kept as is.",
                                    "The first clip's duration must be known (or the start time given) to place the transition." },
              FfmpegOptions = new[] { "xfade=transition=fade:duration=1:offset=4", "acrossfade=d=1" } },
            Validator = ctx =>
            {
                var text = ctx.Settings.OptionalString("offset");
                if (text is null) return;
                if (!TimeSpec.TryParseSeconds(text, out var off))
                    ctx.Error("SETTING_INVALID", $"'{text}' is not a valid time.", "Write it as seconds (4.5) or minutes:seconds (0:04.5).", "offset");
                else if (off < 0) ctx.Error("SETTING_INVALID", "The start time cannot be negative.", null, "offset");
            },
        });
    }

    // =====================================================================================
    private static NodeDef Fx(string id, string name, NodeCategory cat, string[] keys, NodeHelp help, params SettingDefinition[] settings) => new(id, name, cat)
    {
        KeywordList = keys, InputPorts = new[] { FramesIn() }, OutputPorts = new[] { FramesOut() }, SettingList = settings, HelpText = help,
    };

    private static NodeDef AFx(string id, string name, string[] keys, NodeHelp help, params SettingDefinition[] settings) => new(id, name, NodeCategory.AudioProcessing)
    {
        KeywordList = keys, InputPorts = new[] { SamplesIn() }, OutputPorts = new[] { SamplesOut() }, SettingList = settings, HelpText = help,
    };

    private static void RegisterVideo(NodeCatalog c)
    {
        c.Register(new NodeDef(ExtendedNodeIds.VideoTrim, "Trim Video", NodeCategory.VideoProcessing)
        {
            KeywordList = new[] { "cut", "start", "end", "section", "portion", "in out", "normalized", "ramp", "frames" },
            InputPorts = new[] { FramesIn() }, OutputPorts = new[] { FramesOut() },
            SettingList = TrimSettings.Build(frames: true, duration: true),
            Ramp = TrimSettings.Ramp,
            Validator = ctx => TrimSettings.Validate(ctx, frames: true, duration: true),
            HelpText = new NodeHelp("Keeps only a section of the picture, without touching the sound.", "Frames before the start and after the end are dropped; the kept part starts at time 0. Give the range as times, as fractions of the length (0 to 1) or as frame numbers, by typing, by sockets, or by dragging the markers on the ramp.",
                "Picture and sound are separate streams here, so each can be cut on its own: a different range for the video, or only the video shortened.", "Use it after Decode Video or Clip Video Frames; for picture and sound together, use Trim Clip."),
        });
        c.Register(Fx(ExtendedNodeIds.VideoCrop, "Crop", NodeCategory.VideoProcessing, new[] { "cut out", "region", "trim picture", "remove borders", "zoom" },
            new NodeHelp("Keeps only a rectangular part of the picture.",
                "The area starting at X, Y with the given width and height is kept; everything else is cut away. The frame becomes that size.",
                "Removes black bars, focuses on a subject, or turns a wide shot into a vertical one.",
                "Use it to remove borders (measure them with Detect Black Borders), to reframe, or before Scale to zoom in."),
            SettingDefinition.Int("x", "Left (X)", 0, 0, 16384) with { Unit = "px", Help = "Distance from the left edge to the start of the kept area." },
            SettingDefinition.Int("y", "Top (Y)", 0, 0, 16384) with { Unit = "px", Help = "Distance from the top edge to the start of the kept area." },
            Width(1280) with { Help = "Width of the kept area in pixels." }, Height(720) with { Help = "Height of the kept area in pixels." }));

        c.Register(Fx(ExtendedNodeIds.VideoTransform, "Rotate / Flip", NodeCategory.VideoProcessing, new[] { "rotate", "mirror", "flip", "turn", "portrait", "transpose" },
            new NodeHelp("Turns the picture by a quarter turn or mirrors it.",
                "Quarter turns swap width and height; flips mirror the picture horizontally or vertically.",
                "Phone footage often arrives sideways, and mirror flips fix selfie-camera video.",
                "Use it for exact 90/180 degree turns. For any other angle use Rotate (Free Angle)."),
            SettingDefinition.ChoiceH("mode", "Operation", "cw90", "transform-mode",
                ("cw90", "Rotate 90° clockwise", "A quarter turn to the right."),
                ("ccw90", "Rotate 90° counter-clockwise", "A quarter turn to the left."),
                ("r180", "Rotate 180°", "Upside down."),
                ("hflip", "Mirror horizontally", "Left and right swapped."),
                ("vflip", "Flip vertically", "Top and bottom swapped.")) with { Help = "What to do with the picture." }));

        c.Register(Fx(ExtendedNodeIds.VideoRotate, "Rotate (Free Angle)", NodeCategory.VideoProcessing, new[] { "tilt", "straighten", "angle", "degrees", "level horizon" },
            new NodeHelp("Rotates the picture by any angle and fills the corners with a color.",
                "The picture is turned around its center. The frame grows so that nothing is cut off, and the new corners are filled.",
                "Straightening a tilted horizon or giving a picture a deliberate tilt.",
                "Use it for fine angles; use Rotate / Flip for exact quarter turns, which are lossless and faster."),
            SettingDefinition.Number("angle", "Angle", 0, -360, 360) with { Unit = "degrees", Help = "Positive angles turn clockwise." },
            ColorText("fill", "Fill color", "black", "Color for the corners that appear after rotating.")));

        c.Register(Fx(ExtendedNodeIds.VideoFps, "Frame Rate", NodeCategory.VideoProcessing, new[] { "fps", "framerate", "24", "30", "60", "convert frame rate" },
            new NodeHelp("Changes how many frames per second the video has.",
                "Frames are duplicated or dropped so that exactly the chosen number of frames play each second. The duration is unchanged.",
                "Platforms and devices expect particular frame rates, and joining clips of different rates needs them to match.",
                "Use it to match 24, 25, 30 or 60 fps targets. It does not blend frames, so fast motion can look slightly jerky when converting between rates."),
            Fps(30)));

        c.Register(Fx(ExtendedNodeIds.VideoFade, "Fade Video", NodeCategory.VideoProcessing, new[] { "fade in", "fade out", "dip to black", "appear", "disappear" },
            new NodeHelp("Fades the picture in from, or out to, a color.",
                "Between the start time and start+duration the picture's brightness ramps between the color and the normal picture.",
                "Fade-ins and fade-outs make a cut feel intentional at the start and end of a video.",
                "Use a fade-in at time 0 and a fade-out near the end (use the clip's duration minus the fade length as start)."),
            SettingDefinition.ChoiceH("direction", "Direction", "in", "fade-direction", ("in", "Fade in", "From the color up to the picture."), ("out", "Fade out", "From the picture down to the color.")) with { Help = "Whether the picture appears or disappears." },
            StartAt("start", "Starts at"), Duration("duration", "Fade length", 1),
            ColorText("color", "Fade color", "black", "The color faded from or to, such as black or white.")));

        c.Register(Fx(ExtendedNodeIds.VideoFit, "Fit to Frame", NodeCategory.VideoProcessing, new[] { "letterbox", "pillarbox", "pad", "aspect", "bars", "resize with borders", "fit" },
            new NodeHelp("Scales the picture to fit inside a frame of a given size, adding bars where needed.",
                "The picture is scaled to the largest size that fits without distortion, then centred on a canvas of the target size filled with the bar color.",
                "Joining or compositing clips of different shapes (16:9 vs 9:16) needs a common frame, and stretching would distort faces.",
                "Use it to make a 4:3 clip fit a 16:9 timeline, or a landscape clip fit a vertical canvas."),
            Width(1920), Height(1080), ColorText("color", "Bar color", "black", "Color of the bars added around the picture.")));

        c.Register(Fx(ExtendedNodeIds.VideoBlur, "Blur", NodeCategory.FilteringCompositing, new[] { "gaussian", "soften", "defocus", "privacy", "background" },
            new NodeHelp("Softens the picture with a Gaussian blur.", "Each pixel is averaged with its neighbors; the strength is the blur radius (sigma).",
                "Hides details, softens backgrounds behind overlays, or creates a dreamy look.", "Use small values (1-5) to soften, larger ones to hide things."),
            SettingDefinition.Number("strength", "Strength (sigma)", 5, 0.1, 100) with { Help = "Blur radius. Larger blurs more." }));

        c.Register(Fx(ExtendedNodeIds.VideoSharpen, "Sharpen", NodeCategory.FilteringCompositing, new[] { "unsharp", "crisp", "detail", "clarity" },
            new NodeHelp("Increases edge contrast so the picture looks crisper.", "An unsharp mask exaggerates the difference between each pixel and its blurred surroundings.",
                "Footage that is slightly soft (after scaling up, for example) looks sharper.", "Use gentle values (0.5-1.5); strong values add halos and noise."),
            SettingDefinition.Number("amount", "Amount", 1, 0, 5) with { Help = "How strong the sharpening is. 0 does nothing." }));

        c.Register(Fx(ExtendedNodeIds.VideoColor, "Color Adjust", NodeCategory.FilteringCompositing, new[] { "brightness", "contrast", "saturation", "gamma", "grade", "exposure", "eq" },
            new NodeHelp("Adjusts brightness, contrast, saturation and gamma.", "Four independent controls on the picture's tone and color (the eq filter).",
                "The quickest way to fix footage that is too dark, flat or washed-out.", "Small changes go a long way: try brightness ±0.1, contrast 1.1, saturation 1.2."),
            SettingDefinition.Number("brightness", "Brightness", 0, -1, 1) with { Help = "Added to every pixel. 0 is unchanged, positive brightens." },
            SettingDefinition.Number("contrast", "Contrast", 1, 0, 4) with { Help = "1 is unchanged; higher makes darks darker and lights lighter." },
            SettingDefinition.Number("saturation", "Saturation", 1, 0, 3) with { Help = "0 is black and white, 1 is unchanged, 2 is vivid." },
            SettingDefinition.Number("gamma", "Gamma", 1, 0.1, 10) with { Help = "Midtone brightness; above 1 brightens the shadows." }));

        c.Register(Fx(ExtendedNodeIds.VideoHue, "Hue Shift", NodeCategory.FilteringCompositing, new[] { "color shift", "tint", "rotate colors" },
            new NodeHelp("Rotates all colors around the color wheel.", "The hue angle of each pixel is shifted by the given number of degrees.",
                "Creative color looks, or matching two clips whose color cast differs.", "Use it for stylised looks; for corrections prefer Color Adjust."),
            SettingDefinition.Number("degrees", "Shift", 0, -180, 180) with { Unit = "degrees", Help = "How far to turn the hue. 180 turns every color into its opposite." }));

        c.Register(Fx(ExtendedNodeIds.VideoGrayscale, "Black & White", NodeCategory.FilteringCompositing, new[] { "grayscale", "greyscale", "monochrome", "desaturate" },
            new NodeHelp("Removes all color from the picture.", "Saturation is set to zero; brightness is untouched.",
                "A quick monochrome look, or a mask source for effects.", "Use it for a stylised look or before Apply Mask to build a luma mask.")));

        c.Register(Fx(ExtendedNodeIds.VideoDenoise, "Denoise", NodeCategory.FilteringCompositing, new[] { "noise", "grain", "clean", "hqdn3d" },
            new NodeHelp("Reduces grain and sensor noise.", "A spatial and temporal smoothing filter (hqdn3d) averages pixels that are probably noise and leaves real edges.",
                "Low-light footage is noisy, and noise also wastes bits when compressing.", "Use light for a clean source, strong for very noisy footage; too much looks waxy."),
            SettingDefinition.ChoiceH("strength", "Strength", "medium", "denoise-strength",
                ("light", "Light", "Gentle cleanup; keeps fine detail."), ("medium", "Medium", "A balanced default."), ("strong", "Strong", "Heavy cleanup; can smear detail.")) with { Help = "How aggressively noise is removed." }));

        c.Register(Fx(ExtendedNodeIds.VideoDeinterlace, "Deinterlace", NodeCategory.VideoProcessing, new[] { "interlaced", "yadif", "tv", "combing", "dvd" },
            new NodeHelp("Removes the comb-like lines found in interlaced video.", "Interlaced video stores two half-pictures (fields) per frame; yadif rebuilds full frames from them.",
                "Old TV, DVD and some camera footage looks combed on moving edges on modern screens.", "Use it only on interlaced sources; on progressive video it only costs quality."),
            SettingDefinition.ChoiceH("mode", "Output", "frame", "deinterlace-mode",
                ("frame", "One frame per frame", "Keeps the original frame rate."), ("field", "One frame per field", "Doubles the frame rate for smoother motion.")) with { Help = "Whether to keep or double the frame rate." }));

        c.Register(Fx(ExtendedNodeIds.VideoDelay, "Delay Video", NodeCategory.ClipEditing, new[] { "offset", "hold first frame", "start later", "lead in", "pad start", "timing" },
            new NodeHelp("Shifts the picture later in time by adding material at the start.", "The first moment of the video is held (or replaced by a color) for the chosen time, and everything else starts later.",
                "To bring picture and sound in sync, give a clip a lead-in, or make an element appear later in a composite.", "Pair with Audio Delay to move a whole clip; for overlays you can also use the overlay's own start and end time."),
            Duration("seconds", "Delay", 1) with { Help = "How much later the picture starts, in seconds." },
            SettingDefinition.ChoiceH("fill", "Fill with", "clone", "delay-fill",
                ("clone", "First frame held", "The first picture stays on screen until the video starts."), ("black", "Black", "Black frames are shown until the video starts.")) with { Help = "What is shown during the delay." }));
    }

    // =====================================================================================
    private static void RegisterCompositing(NodeCatalog c)
    {
        var positions = new (string, string, string)[]
        {
            ("topleft", "Top left", "Placed in the top-left corner, inset by the margin."),
            ("top", "Top center", "Placed at the top, centred horizontally."),
            ("topright", "Top right", "Placed in the top-right corner."),
            ("left", "Middle left", "Centred vertically on the left."),
            ("center", "Center", "Exactly in the middle."),
            ("right", "Middle right", "Centred vertically on the right."),
            ("bottomleft", "Bottom left", "Placed in the bottom-left corner."),
            ("bottom", "Bottom center", "Placed at the bottom, centred horizontally."),
            ("bottomright", "Bottom right", "Placed in the bottom-right corner."),
            ("custom", "Custom X / Y", "Use the X and Y values below."),
        };

        c.Register(new NodeDef(ExtendedNodeIds.VideoOverlay, "Overlay", NodeCategory.FilteringCompositing)
        {
            KeywordList = new[] { "composite", "picture in picture", "pip", "logo", "watermark", "layer", "stack", "place", "position" },
            InputPorts = new[]
            {
                FramesIn("base", "Base", "The background layer, drawn first.") with { DocId = "port/video.overlay/in/base" },
                FramesIn("overlay", "Overlay", "The layer placed on top of the base.") with { DocId = "port/video.overlay/in/overlay" },
            },
            OutputPorts = new[] { FramesOut() },
            SettingList = new[]
            {
                SettingDefinition.ChoiceH("position", "Position", "topright", "overlay-position", positions) with { Help = "Where the overlay sits on the base." },
                SettingDefinition.Int("margin", "Margin", 20, 0, 4096) with { Unit = "px", Help = "Distance from the edges for corner and edge positions." },
                SettingDefinition.Text("x", "X", "0") with { Help = "Custom position from the left. A number of pixels or an expression such as (W-w)/2.", VisibleWhen = new SettingCondition("position", "custom") },
                SettingDefinition.Text("y", "Y", "0") with { Help = "Custom position from the top. A number of pixels or an expression such as (H-h)/2.", VisibleWhen = new SettingCondition("position", "custom") },
                SettingDefinition.Int("scaleWidth", "Overlay width (0 = original)", 0, 0, 16384) with { Unit = "px", Help = "Resizes the overlay to this width, keeping its shape. 0 keeps its own size." },
                Opacity(1) with { Help = "0 is invisible, 1 is fully opaque. Works with overlays that have no transparency, too." },
                StartAt("start", "Appears at") with { Help = "When the overlay appears, in seconds. The overlay clip itself is shifted to begin then." },
                SettingDefinition.Time("end", "Disappears at") with { Socket = true, Help = "When the overlay disappears. Leave empty to keep it until the overlay clip ends.", Unit = "time" },
            },
            HelpText = new NodeHelp("Places one video or image on top of another: logos, watermarks, picture-in-picture and layered edits.",
                "The overlay is optionally resized and made semi-transparent, then drawn onto the base at the chosen position during the chosen time range. Transparent parts of PNG logos stay transparent.",
                "Layering is the heart of compositing. Position, size, opacity and timing are all controllable here, so no separate nodes are needed for a typical watermark or PiP.",
                "Use it for logos (Image Input), picture-in-picture (a second clip), and elements that appear or disappear at set times.")
            { Limitations = new[] { "The overlay starts from its own first frame at the Appears-at time. An image used as overlay should last at least until the time it is meant to disappear." },
              FfmpegOptions = new[] { "overlay=x=..:y=..:enable='between(t,a,b)':eof_action=pass", "colorchannelmixer=aa=OPACITY" } },
            Validator = ctx =>
            {
                CheckTime(ctx, "start"); CheckTime(ctx, "end");
                var s = TimeSpec.TryParseSeconds(ctx.Settings.OptionalString("start") ?? "0", out var a) ? a : 0;
                if (TimeSpec.TryParseSeconds(ctx.Settings.OptionalString("end"), out var b) && b <= s)
                    ctx.Error("TRIM_RANGE", "The overlay must disappear after it appears.", "Set 'Disappears at' later than 'Appears at', or clear it.", "end");
            },
        });

        var modes = new[] { "multiply", "screen", "overlay", "softlight", "hardlight", "difference", "addition", "darken", "lighten", "average", "dodge", "burn" };
        var modeHelp = new Dictionary<string, (string, string)>
        {
            ["multiply"] = ("Multiply", "Darkens: colors are multiplied, so white leaves the base unchanged and black stays black."),
            ["screen"] = ("Screen", "Lightens: the opposite of multiply; black leaves the base unchanged."),
            ["overlay"] = ("Overlay", "Increases contrast: darks get darker and lights lighter, guided by the base."),
            ["softlight"] = ("Soft light", "A gentle contrast boost, like shining a diffuse light."),
            ["hardlight"] = ("Hard light", "A strong contrast effect guided by the top layer."),
            ["difference"] = ("Difference", "Shows how much the two pictures differ; identical areas turn black."),
            ["addition"] = ("Add", "Adds the two pictures together, brightening everything."),
            ["darken"] = ("Darken", "Keeps the darker of the two at every pixel."),
            ["lighten"] = ("Lighten", "Keeps the lighter of the two at every pixel."),
            ["average"] = ("Average", "The mean of the two pictures."),
            ["dodge"] = ("Color dodge", "Brightens the base depending on the top layer; glowing effects."),
            ["burn"] = ("Color burn", "Darkens the base depending on the top layer; rich deep tones."),
        };
        c.Register(new NodeDef(ExtendedNodeIds.VideoBlend, "Blend", NodeCategory.FilteringCompositing)
        {
            KeywordList = new[] { "blend mode", "multiply", "screen", "photoshop", "mix layers", "composite", "double exposure" },
            InputPorts = new[]
            {
                FramesIn("bottom", "Bottom", "The base layer.") with { DocId = "port/video.blend/in/bottom" },
                FramesIn("top", "Top", "The layer blended onto the bottom one; resized to match it.") with { DocId = "port/video.blend/in/top" },
            },
            OutputPorts = new[] { FramesOut() },
            SettingList = new[]
            {
                SettingDefinition.ChoiceH("mode", "Blend mode", "screen", "blend-mode", modes.Select(m => (m, modeHelp[m].Item1, modeHelp[m].Item2)).ToArray()) with { Help = "How the two layers' colors are combined." },
                Opacity(1) with { Help = "How strongly the blended result replaces the bottom layer. 0 shows only the bottom." },
            },
            HelpText = new NodeHelp("Combines two pictures with a blend mode such as multiply, screen or difference.",
                "Each pixel of the two layers is combined by a mathematical rule (the mode) instead of the top simply covering the bottom.",
                "Blend modes create light leaks, textures, double exposures and diagnostic comparisons that a plain overlay cannot.",
                "Use Screen for light effects on black backgrounds, Multiply for textures, Difference to compare two versions of a video.")
            { Limitations = new[] { "The top layer is scaled to the bottom layer's size when both sizes are known." } },
        });

        c.Register(new NodeDef(ExtendedNodeIds.VideoMask, "Apply Mask", NodeCategory.FilteringCompositing)
        {
            KeywordList = new[] { "alpha", "matte", "transparency", "cutout", "luma", "alphamerge", "shape" },
            InputPorts = new[]
            {
                FramesIn("frames", "Frames", "The picture that gets the transparency.") with { DocId = "port/video.mask/in/frames" },
                FramesIn("mask", "Mask", "A picture whose brightness becomes transparency: white is kept, black disappears.") with { DocId = "port/video.mask/in/mask" },
            },
            OutputPorts = new[] { FramesOut("frames", "Frames", "The picture with transparent parts, ready to be overlaid.") with { DocId = "port/video.mask/out/frames" } },
            SettingList = new[] { SettingDefinition.Bool("invert", "Invert mask", false) with { Help = "Swap what is kept and what disappears." } },
            HelpText = new NodeHelp("Makes parts of a picture transparent using a second picture as a stencil.",
                "The mask's brightness becomes the alpha channel: white areas stay visible, black areas become see-through.",
                "Masks let you cut shapes out of a layer (circles, gradients, logos) so the layers below show through.",
                "Build a mask from a Black & White version of any picture, or a Color Source with a Blur; then overlay the result.")
            { Limitations = new[] { "The result has an alpha channel. Overlay keeps it; encoding straight to H.264 drops it." } },
        });

        c.Register(Fx(ExtendedNodeIds.VideoText, "Text", NodeCategory.FilteringCompositing, new[] { "title", "caption", "drawtext", "lower third", "label", "watermark text", "words" },
            new NodeHelp("Draws text onto the picture, optionally only during a time range.",
                "The text is rendered with a font file or the system's default font, in the size, color and position you choose, with an optional box behind it.",
                "Titles, captions, lower thirds and burned-in labels are the most common text needs in video.",
                "Use it for titles over a Color Source, or for labels that appear and disappear (set Appears at / Disappears at).")
            { Limitations = new[] { "Without a font file FFmpeg uses the system's default font, which needs fontconfig; on Windows choose a .ttf file.",
                                    "Text is positioned with FFmpeg expressions: w, h are the picture's size and text_w, text_h the text's." },
              FfmpegOptions = new[] { "drawtext=text='...':fontsize=48:fontcolor=white:x=..:y=..:enable='between(t,a,b)'" } },
            SettingDefinition.Text("text", "Text", "Your text here") with { Socket = true, Help = "What to write. Any characters are fine; quotes and colons are handled for you." },
            SettingDefinition.Path("fontFile", "Font file") with { Socket = true, Help = "A .ttf or .otf file. Leave empty for the system default (needs fontconfig).", Advanced = false },
            SettingDefinition.Int("fontSize", "Size", 48, 4, 1000) with { Unit = "px", Help = "Height of the letters in pixels." },
            ColorText("color", "Color", "white", "Text color: a name (white, yellow) or hex such as 0xFFCC00."),
            SettingDefinition.Text("x", "X", "(w-text_w)/2") with { Help = "Horizontal position. A number, or an expression: (w-text_w)/2 centres the text." },
            SettingDefinition.Text("y", "Y", "h-text_h-60") with { Help = "Vertical position. A number, or an expression: h-text_h-60 sits 60 pixels above the bottom." },
            SettingDefinition.Bool("box", "Background box", true) with { Help = "Draws a semi-transparent box behind the text so it stays readable." },
            ColorText("boxColor", "Box color", "black@0.5", "Color of the box. Add @0.5 for 50% transparency.") with { VisibleWhen = new SettingCondition("box", true) },
            StartAt("start", "Appears at") with { Help = "When the text appears, in seconds." },
            SettingDefinition.Time("end", "Disappears at") with { Socket = true, Help = "When the text disappears. Leave empty to keep it to the end.", Unit = "time" }));

        c.Register(new NodeDef(ExtendedNodeIds.VideoCustom, "Custom Video Filter", NodeCategory.Advanced)
        {
            KeywordList = new[] { "filter", "ffmpeg", "vf", "expert", "raw", "vignette", "lut", "advanced" },
            InputPorts = new[] { FramesIn() }, OutputPorts = new[] { FramesOut() },
            SettingList = new[] { Filter("filter", "Filter", "vignette", "An FFmpeg video filter chain, for example vignette=PI/4 or eq=gamma=1.2,hue=s=0.8. Separate several filters with commas.") },
            HelpText = new NodeHelp("Applies any FFmpeg video filter that has no node of its own.",
                "The text is inserted into the filter graph as written, between the node before and the node after.",
                "FFmpeg has hundreds of filters. This keeps them all reachable without waiting for a dedicated node.",
                "Use it for effects such as vignette, lut3d, noise, tblend or interpolation (minterpolate), when you know the filter.")
            { Limitations = new[] { "The text is not understood by the editor; mistakes only show when FFmpeg runs. A single chain only (no [labels] or semicolons)." } },
            Validator = ctx => ValidateCustomFilter(ctx),
        });
    }

    private static void CheckTime(NodeValidationContext ctx, string id)
    {
        var text = ctx.Settings.OptionalString(id);
        if (text is not null && !TimeSpec.TryParseSeconds(text, out _))
            ctx.Error("SETTING_INVALID", $"'{text}' is not a valid time.", "Write it as seconds (12.5) or minutes:seconds (1:02.5).", id);
    }

    private static void ValidateCustomFilter(NodeValidationContext ctx)
    {
        var text = ctx.Settings.OptionalString("filter");
        if (text is null) { ctx.Error("SETTING_INVALID", "Enter an FFmpeg filter.", "For example vignette=PI/4.", "filter"); return; }
        if (text.Contains(';') || text.Contains('[') || text.Contains(']'))
        {
            ctx.Error("SETTING_INVALID", "Use a single filter chain without [labels] or semicolons.", "Several filters can be separated with commas; use several nodes for branching graphs.", "filter");
            return;
        }
        ctx.Warning("CUSTOM_FILTER_UNCHECKED", "Custom filters are passed to FFmpeg unchanged; the editor cannot check their arguments.", null, "filter");
        if (ctx.Mode == WorkflowMode.Local && ctx.Environment.Capabilities is { } caps)
        {
            foreach (var part in SplitTopLevel(text))
            {
                var name = part.Split('=')[0].Trim();
                if (name.Length > 0 && !caps.HasFilter(name))
                    ctx.Error("FILTER_UNAVAILABLE", $"The FFmpeg installed on this machine does not have a filter called '{name}'.",
                        "Check the spelling, or install an FFmpeg build that includes it.", "filter");
            }
        }
    }

    public static IEnumerable<string> SplitTopLevel(string chain)
    {
        var depth = 0; var quote = false; var start = 0;
        for (var i = 0; i < chain.Length; i++)
        {
            var ch = chain[i];
            if (ch == '\\') { i++; continue; }
            if (ch == '\'') quote = !quote;
            else if (!quote && ch == '(') depth++;
            else if (!quote && ch == ')') depth--;
            else if (!quote && depth == 0 && ch == ',') { yield return chain[start..i]; start = i + 1; }
        }
        yield return chain[start..];
    }

    // =====================================================================================
    private static void RegisterAudio(NodeCatalog c)
    {
        c.Register(AFx(ExtendedNodeIds.AudioFade, "Fade Audio", new[] { "fade in", "fade out", "swell", "duck", "crossfade" },
            new NodeHelp("Fades the sound in from, or out to, silence.", "The volume ramps between silence and normal over the chosen time.",
                "Sudden starts and stops of sound are jarring; fades smooth them and avoid clicks.", "Fade in at 0 and fade out near the end; match the picture's fade for a clean result."),
            SettingDefinition.ChoiceH("direction", "Direction", "in", "fade-direction", ("in", "Fade in", "From silence up to full volume."), ("out", "Fade out", "From full volume down to silence.")) with { Help = "Whether the sound appears or disappears." },
            StartAt("start", "Starts at"), Duration("duration", "Fade length", 2)));

        c.Register(AFx(ExtendedNodeIds.AudioDelay, "Delay Audio", new[] { "offset", "sync", "lip sync", "shift later", "late" },
            new NodeHelp("Moves the sound later in time by inserting silence at the start.", "Every channel is delayed by the same number of milliseconds.",
                "Fixes sound that plays too early compared with the picture, or lets music begin after a title.", "To move sound earlier, trim its start with Trim Audio instead."),
            SettingDefinition.Number("milliseconds", "Delay", 500, 0, 3600000) with { Unit = "ms", Help = "How much later the sound starts, in milliseconds (1000 = one second)." }));

        c.Register(new NodeDef(ExtendedNodeIds.AudioTrim, "Trim Audio", NodeCategory.AudioProcessing)
        {
            KeywordList = new[] { "cut", "start", "end", "section", "portion", "in out", "normalized", "ramp" },
            InputPorts = new[] { SamplesIn() }, OutputPorts = new[] { SamplesOut() },
            SettingList = TrimSettings.Build(frames: false, duration: true),
            Ramp = TrimSettings.Ramp,
            Validator = ctx => TrimSettings.Validate(ctx, frames: false, duration: true),
            HelpText = new NodeHelp("Keeps only a section of the audio.", "Samples before the start and after the end are dropped; the kept part starts at time 0. Give the range as times or as fractions of the length (0 to 1), by typing, by sockets, or by dragging the markers on the ramp.",
                "Audio edits often need an exact range, or you need to cut the sound on its own path without touching the picture.", "Use it on the sound of a clip, on music and on voice-over; for picture and sound together, use Trim Clip."),
        });

        c.Register(new NodeDef(ExtendedNodeIds.AudioMix, "Audio Mix", NodeCategory.AudioProcessing)
        {
            KeywordList = new[] { "mix", "combine", "layer", "music and voice", "amix", "sum", "overlay audio", "multiple sources" },
            DynamicSpec = new DynamicInputSpec { Setting = "inputCount", Max = 16, IdOf = i => $"samples{i}", SocketType = SocketType.DecodedAudio, Noun = "audio" },
            DynamicInputs = s => Enumerable.Range(1, Math.Clamp(s.Int("inputCount"), 0, 16))
                .Select(i => SamplesIn($"samples{i}", $"Audio {i}", "One of the sounds that are mixed together.") with { Optional = true, DocId = "port/audio.mix/in/samples" }).ToList(),
            OutputPorts = new[] { SamplesOut("samples", "Mix", "All inputs played at the same time as one sound.") with { DocId = "port/audio.mix/out/samples" } },
            SettingList = new[]
            {
                SettingDefinition.Int("inputCount", "Number of inputs", 1, 0, 16) with { Hidden = true, Help = "How many sounds are mixed. The node gets one input for each." },
                SettingDefinition.Text("weights", "Volume of each input", "") with { Help = "Optional relative volumes, one per input, e.g. 1 0.3 for voice at full and music at 30%. Empty means equal." },
                SettingDefinition.ChoiceH("duration", "Length", "longest", "mix-duration",
                    ("longest", "Longest input", "The mix lasts until the last input ends; shorter ones go silent."),
                    ("shortest", "Shortest input", "The mix stops as soon as any input ends."),
                    ("first", "First input", "The mix is as long as the first input.")) with { Help = "How long the mixed sound lasts." },
                SettingDefinition.Bool("normalize", "Lower volume to avoid clipping", true) with { Help = "FFmpeg's default scales every input by 1/N so the sum cannot clip. Turn off to keep each input's own volume (loud mixes may distort)." },
            },
            HelpText = new NodeHelp("Plays several sounds at once: voice over music, multiple microphones, sound effects.",
                "The inputs are summed sample by sample, each at its own weight. Different sample rates and channel layouts are converted automatically.",
                "Real projects layer dialog, music and effects. A mixer lets you balance them with per-input volume.",
                "Use weights to put music well below speech; add Audio Delay to start a track later; add Fade Audio for smooth entries.")
            { Limitations = new[] { "With normalisation on, every input is quieter by the number of inputs; compensate with Audio Volume or turn it off." },
              FfmpegOptions = new[] { "amix=inputs=N:duration=longest:weights='1 0.5':normalize=0" } },
            Validator = ctx =>
            {
                var n = Enumerable.Range(1, 16).Count(i => ctx.IsConnected($"samples{i}"));
                if (n < 1) ctx.Error("NOTHING_CONNECTED", "Connect at least one sound to mix.", "The dashed socket at the bottom adds another input.", "samples1");
                var w = ctx.Settings.OptionalString("weights");
                if (w is null || n < 1) return;
                var parts = w.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Any(p => !double.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)))
                    ctx.Error("SETTING_INVALID", "Volumes must be numbers separated by spaces.", "Example for two inputs: 1 0.4", "weights");
                else if (parts.Length != n)
                    ctx.Error("SETTING_INVALID", $"There are {n} inputs but {parts.Length} volumes.", "Give one volume per input, or clear the field.", "weights");
            },
        });

        c.Register(new NodeDef(ExtendedNodeIds.AudioJoin, "Join Audio", NodeCategory.AudioProcessing)
        {
            KeywordList = new[] { "concatenate audio", "append", "sequence", "one after another", "playlist", "combine tracks" },
            DynamicSpec = new DynamicInputSpec { Setting = "inputCount", Max = 32, IdOf = i => $"samples{i}", SocketType = SocketType.DecodedAudio, Noun = "audio" },
            DynamicInputs = s => Enumerable.Range(1, Math.Clamp(s.Int("inputCount"), 0, 32))
                .Select(i => SamplesIn($"samples{i}", $"Audio {i}", "One of the sounds that are played one after another.") with { Optional = true, DocId = "port/audio.join/in/samples" }).ToList(),
            OutputPorts = new[] { SamplesOut("samples", "Joined", "The sounds one after another.") with { DocId = "port/audio.join/out/samples" } },
            SettingList = new[]
            {
                SettingDefinition.Int("inputCount", "Number of inputs", 1, 0, 32) with { Hidden = true, Help = "How many sounds are joined." },
                SampleRate(48000),
            },
            HelpText = new NodeHelp("Plays audio pieces one after another.", "The inputs are converted to one sample rate and stereo, then placed end to end.",
                "Voice-over takes, music segments and sound-effect sequences are built by joining audio without any picture.", "Use it for audio-only projects; for clips with picture use Concatenate Clips."),
            Validator = ctx =>
            {
                if (!Enumerable.Range(1, 32).Any(i => ctx.IsConnected($"samples{i}")))
                    ctx.Error("NOTHING_CONNECTED", "Connect at least one sound to join.", "The dashed socket at the bottom adds another input.", "samples1");
            },
        });

        c.Register(AFx(ExtendedNodeIds.AudioChannels, "Channel Layout", new[] { "mono", "stereo", "swap channels", "left", "right", "downmix", "pan" },
            new NodeHelp("Changes or rearranges the audio channels.", "Converts between mono and stereo, swaps left and right, or sends one side to both ears.",
                "Many recordings have voice on one channel only, or arrive as mono when stereo is wanted.", "Use 'Left to both' when only the left microphone is good; use Mono for voice-only podcasts."),
            SettingDefinition.ChoiceH("mode", "Operation", "stereo", "channel-mode",
                ("mono", "Mix down to mono", "Left and right are averaged into a single channel."),
                ("stereo", "Make stereo", "Mono becomes two identical channels; stereo is unchanged."),
                ("swap", "Swap left and right", "The two channels trade places."),
                ("left", "Left channel to both", "Only the left channel is kept, played on both sides."),
                ("right", "Right channel to both", "Only the right channel is kept, played on both sides.")) with { Help = "What to do with the channels." }));

        c.Register(AFx(ExtendedNodeIds.AudioNormalize, "Normalize Loudness", new[] { "loudnorm", "lufs", "level", "even out", "volume match", "ebu r128" },
            new NodeHelp("Evens out loudness to a standard target (EBU R128).", "The loudnorm filter measures the audio and adjusts the gain to reach the target integrated loudness without exceeding the peak limit.",
                "Different sources have very different volumes; platforms like YouTube and broadcasters expect a consistent loudness.", "Use -16 LUFS for streaming and podcasts, -23 LUFS for European broadcast."),
            SettingDefinition.Number("target", "Target loudness", -16, -70, -5) with { Unit = "LUFS", Help = "Average loudness to aim for. Lower is quieter." },
            SettingDefinition.Number("peak", "Peak limit", -1.5, -9, 0) with { Unit = "dBTP", Help = "The highest true peak allowed after adjustment." },
            SettingDefinition.Number("range", "Loudness range", 11, 1, 50) with { Unit = "LU", Help = "How much variation between quiet and loud parts is kept." }));

        c.Register(AFx(ExtendedNodeIds.AudioFrequency, "Frequency Filter", new[] { "highpass", "lowpass", "rumble", "hiss", "eq", "cut bass", "cut treble" },
            new NodeHelp("Removes very low or very high frequencies.", "A high-pass keeps sounds above the cutoff; a low-pass keeps sounds below it.",
                "Cutting low rumble or high hiss makes voices clearer and music cleaner.", "Use a high-pass around 80-120 Hz on speech to remove rumble and wind; a low-pass around 8000 Hz to soften hiss."),
            SettingDefinition.ChoiceH("type", "Filter", "highpass", "frequency-filter",
                ("highpass", "High-pass (cut lows)", "Removes bass and rumble below the cutoff."), ("lowpass", "Low-pass (cut highs)", "Removes treble and hiss above the cutoff.")) with { Help = "Which end of the spectrum is removed." },
            SettingDefinition.Number("frequency", "Cutoff", 100, 10, 22000) with { Unit = "Hz", Help = "The frequency where the filter starts to cut." }));

        c.Register(new NodeDef(ExtendedNodeIds.AudioCustom, "Custom Audio Filter", NodeCategory.Advanced)
        {
            KeywordList = new[] { "filter", "ffmpeg", "af", "expert", "raw", "compressor", "echo", "advanced" },
            InputPorts = new[] { SamplesIn() }, OutputPorts = new[] { SamplesOut() },
            SettingList = new[] { Filter("filter", "Filter", "acompressor", "An FFmpeg audio filter chain, for example acompressor or aecho=0.8:0.9:500:0.3. Separate several filters with commas.") },
            HelpText = new NodeHelp("Applies any FFmpeg audio filter that has no node of its own.", "The text is inserted into the filter graph as written.",
                "FFmpeg has a large audio toolbox (compressors, echo, equalizers). This keeps all of it reachable.", "Use it for acompressor, aecho, equalizer, afftdn (noise reduction) and similar when you know the filter.")
            { Limitations = new[] { "The text is not understood by the editor; mistakes only show when FFmpeg runs. A single chain only." } },
            Validator = ctx => ValidateCustomFilter(ctx),
        });
    }

    // =====================================================================================
    private static void RegisterSubtitles(NodeCatalog c)
    {
        var align = new (string, string, string)[]
        {
            ("2", "Bottom center", "The usual place for subtitles."), ("1", "Bottom left", "Along the bottom, aligned left."), ("3", "Bottom right", "Along the bottom, aligned right."),
            ("8", "Top center", "Along the top, centred."), ("5", "Middle left", "Middle of the picture, left."), ("6", "Middle center", "Middle of the picture, centred."),
        };
        c.Register(new NodeDef(ExtendedNodeIds.SubtitleBurn, "Burn Subtitles", NodeCategory.SubtitleProcessing)
        {
            KeywordList = new[] { "hardcode", "hardsub", "captions", "render subtitles", "ass", "srt", "style" },
            InputPorts = new[]
            {
                FramesIn("frames", "Frames", "The picture the subtitles are drawn on.") with { DocId = "port/subtitle.burn/in/frames" },
                new PortDefinition("subtitle", "Subtitle stream", SocketType.Stream(MediaKind.Subtitle), DocId: "port/subtitle.burn/in/subtitle") { Help = "The subtitle track to draw (from a Select Subtitle Stream node)." },
            },
            OutputPorts = new[] { FramesOut("frames", "Frames", "The picture with the subtitles drawn into it.") with { DocId = "port/subtitle.burn/out/frames" } },
            SettingList = new[]
            {
                SettingDefinition.Text("fontName", "Font name", "") with { Help = "The font's family name, such as Arial. Leave empty for the subtitle's own or the default font." },
                SettingDefinition.Int("fontSize", "Font size", 24, 6, 200) with { Help = "Size of the letters (in the subtitle's own coordinate system; 24 is a good starting point)." },
                ColorText("primaryColor", "Text color", "FFFFFF", "Text color as six hex digits (RRGGBB), e.g. FFFFFF for white, FFFF00 for yellow.") with { Color = ColorStyle.Hex6 },
                ColorText("outlineColor", "Outline color", "000000", "Outline color as six hex digits (RRGGBB).") with { Color = ColorStyle.Hex6 },
                SettingDefinition.Number("outline", "Outline width", 2, 0, 10) with { Help = "Thickness of the dark edge that keeps text readable. 0 is none." },
                SettingDefinition.ChoiceH("alignment", "Position", "2", "subtitle-alignment", align) with { Help = "Where on the picture the text sits." },
                SettingDefinition.Int("marginV", "Vertical margin", 20, 0, 500) with { Help = "Distance from the top or bottom edge." },
                SettingDefinition.Bool("overrideStyle", "Apply this style", true) with { Help = "Off keeps the style stored in the subtitle track (useful for designed .ass subtitles)." },
            },
            HelpText = new NodeHelp("Draws subtitles permanently into the picture.",
                "Text subtitles are rendered with libass using your style; picture-based subtitles (DVD, Blu-ray) are overlaid as images.",
                "Burned-in subtitles show on every player and platform, including ones that cannot display subtitle tracks.",
                "Use it for social media uploads and platforms without subtitle support; to keep subtitles switchable, mux them as a track instead.")
            { Limitations = new[] { "Needs an FFmpeg built with libass for text subtitles.", "Selecting by language or title only works when the file has been inspected, because the position among subtitle tracks must be known." },
              FfmpegOptions = new[] { "subtitles=file:si=N:force_style='FontSize=24,...'" } },
            Validator = ctx =>
            {
                if (ctx.Mode == WorkflowMode.Local && ctx.Environment.Capabilities is { } caps && !caps.HasFilter("subtitles"))
                    ctx.Error("FILTER_UNAVAILABLE", "The FFmpeg installed on this machine has no 'subtitles' filter (it was built without libass).",
                        "Install an FFmpeg build that includes libass (most full builds do).");
                foreach (var id in new[] { "primaryColor", "outlineColor" })
                {
                    var v = ctx.Settings.OptionalString(id);
                    if (v is not null && !System.Text.RegularExpressions.Regex.IsMatch(v, "^#?[0-9a-fA-F]{6}$"))
                        ctx.Error("SETTING_INVALID", $"'{v}' is not a color. Use six hex digits such as FFFFFF.", null, id);
                }
            },
        });

        c.Register(new NodeDef(ExtendedNodeIds.SubtitleExtract, "Extract Subtitles", NodeCategory.SubtitleProcessing)
        {
            Sink = true,
            KeywordList = new[] { "save subtitles", "export subtitles", "srt", "ass", "vtt", "rip", "convert" },
            InputPorts = new[] { new PortDefinition("subtitle", "Subtitle stream", SocketType.Stream(MediaKind.Subtitle), DocId: "port/subtitle.extract/in/subtitle") { Help = "The subtitle track to save." } },
            SettingList = new[]
            {
                StandardNodes.OutFolder(), OutName("File name for the subtitles, without the extension."),
                StandardNodes.OutContainer("container-subtitle", "srt",
                    ("srt", "SRT (SubRip)", "The simplest and most widely supported text subtitles."), ("ass", "ASS (Advanced SubStation)", "Keeps styling, positions and fonts."),
                    ("vtt", "VTT (WebVTT)", "For web players and HTML5 video.")),
                OverwriteS(),
            },
            HelpText = new NodeHelp("Saves a subtitle track to its own file and converts it to the format of the file extension.",
                "Reads the chosen track and writes it as SubRip (.srt), Advanced SubStation (.ass) or WebVTT (.vtt).",
                "Subtitles inside a video are not editable or shareable. A separate file can be translated, corrected or used elsewhere.",
                "Use it to rescue subtitles from a movie or to convert .srt to .vtt for web players.")
            { Limitations = new[] { "Picture-based subtitles (DVD/Blu-ray) cannot be converted to text; that needs OCR, which FFmpeg does not do." } },
            Validator = ctx =>
            {
                var path = ctx.Settings.OptionalString("path");
                if (path is null) { ctx.Error("PATH_REQUIRED", "No output file has been chosen.", "Choose where the subtitles should be saved.", "path"); return; }
                if (ContainerRules.ExtensionOf(path) is not ("srt" or "ass" or "ssa" or "vtt"))
                    ctx.Error("EXTENSION_REQUIRED", $"'{path}' must end in .srt, .ass, .ssa or .vtt.", "The extension decides the subtitle format.", "path");
            },
        });

        c.Register(new NodeDef(ExtendedNodeIds.EncodeSubtitle, "Convert Subtitles", NodeCategory.EncodingDecoding)
        {
            KeywordList = new[] { "mov_text", "srt", "ass", "webvtt", "convert", "codec", "subtitle format" },
            InputPorts = new[] { new PortDefinition("stream", "Subtitle stream", SocketType.Stream(MediaKind.Subtitle), DocId: "port/encode.subtitle/in/stream") { Help = "The subtitle track to convert." } },
            OutputPorts = new[] { new PortDefinition("stream", "Subtitle stream", SocketType.Stream(MediaKind.Subtitle), DocId: "port/encode.subtitle/out/stream") { Help = "The converted track, ready for a Mux node." } },
            SettingList = new[]
            {
                SettingDefinition.ChoiceH("codec", "Format", "mov_text", "subtitle-codec",
                    ("copy", "Keep as is", "No conversion; the track is copied unchanged."),
                    ("mov_text", "MP4 text (mov_text)", "The only text subtitle format MP4 and MOV accept."),
                    ("srt", "SubRip (srt)", "Plain text with timing; works in MKV and as sidecar files."),
                    ("ass", "Advanced SubStation (ass)", "Styled subtitles with fonts, colors and positions; works in MKV."),
                    ("webvtt", "WebVTT", "Subtitles for web video; works in WebM and as .vtt files.")) with { Help = "The subtitle format written into the output." },
            },
            HelpText = new NodeHelp("Converts a subtitle track to the format the output file needs.",
                "Text subtitles are re-encoded from their current format to the chosen one.",
                "MP4 only accepts mov_text, MKV accepts SRT and ASS, WebM wants WebVTT; the wrong one makes FFmpeg fail.",
                "Place it between a Select Subtitle Stream and a Mux Streams node when the formats differ.")
            { Limitations = new[] { "Conversion between text formats can lose styling (ASS to SRT drops fonts and colors).", "Picture-based subtitles cannot be converted to text." } },
        });

        c.Register(new NodeDef(ExtendedNodeIds.SubtitleOffset, "Shift Subtitle Timing", NodeCategory.SubtitleProcessing)
        {
            KeywordList = new[] { "sync", "delay", "advance", "offset", "timing", "late subtitles" },
            InputPorts = new[] { new PortDefinition("stream", "Subtitle stream", SocketType.Stream(MediaKind.Subtitle), DocId: "port/subtitle.offset/in/stream") { Help = "The subtitle track to move in time." } },
            OutputPorts = new[] { new PortDefinition("stream", "Subtitle stream", SocketType.Stream(MediaKind.Subtitle), DocId: "port/subtitle.offset/out/stream") { Help = "The same track, shifted in time." } },
            SettingList = new[] { SettingDefinition.Number("seconds", "Shift", 0, -3600, 3600) with { Unit = "s", Help = "Positive makes subtitles appear later, negative earlier." } },
            HelpText = new NodeHelp("Moves all subtitles earlier or later to fix sync.",
                "Every subtitle's timestamps are shifted by the same amount when the stream is read.",
                "Subtitles from another release often drift by a fixed amount against your video.",
                "Use a positive shift when subtitles show too early, negative when too late.")
            { Limitations = new[] { "Only a constant shift is possible; subtitles that drift progressively need re-timing in a subtitle editor." } },
        });
    }

    // =====================================================================================
    private static void RegisterOutputs(NodeCatalog c)
    {
        c.Register(new NodeDef(ExtendedNodeIds.OutputImage, "Export Image", NodeCategory.ContainerMuxing)
        {
            Sink = true,
            KeywordList = new[] { "thumbnail", "screenshot", "still", "frame", "png", "jpg", "poster", "snapshot", "image sequence" },
            InputPorts = new[] { FramesIn("frames", "Frames", "The video to take pictures from.") with { DocId = "port/output.image/in/frames" } },
            SettingList = new[]
            {
                StandardNodes.OutFolder(), OutName("File name for the image, without the extension. For a sequence include %04d in the name, e.g. frame_%04d."),
                StandardNodes.OutContainer("container-image", "png",
                    ("png", "PNG", "Lossless, supports transparency."), ("jpg", "JPG", "Small files, no transparency."), ("webp", "WebP", "Small files, modern browsers."),
                    ("bmp", "BMP", "Uncompressed."), ("tiff", "TIFF", "Lossless, for print and editing.")),
                OverwriteS(),
                SettingDefinition.ChoiceH("mode", "Take", "single", "image-mode",
                    ("single", "One frame", "A single picture at the chosen time."),
                    ("interval", "One frame every N seconds", "A numbered sequence of pictures.")) with { Help = "One picture or a sequence." },
                SettingDefinition.Time("time", "At time", "0") with { Socket = true, Help = "Which moment to capture.", VisibleWhen = new SettingCondition("mode", "single"), Unit = "time" },
                SettingDefinition.Number("interval", "Every", 5, 0.04, 3600) with { Unit = "s", Help = "Seconds between pictures.", VisibleWhen = new SettingCondition("mode", "interval") },
                SettingDefinition.Int("quality", "JPEG quality (2 best - 31 worst)", 3, 2, 31) with { Help = "Only for .jpg files: lower numbers are better and bigger.", Advanced = true },
            },
            HelpText = new NodeHelp("Saves one picture, or a numbered series, from the video.",
                "Frames are encoded as PNG, JPG or another image format chosen by the file extension.",
                "Thumbnails, posters and contact sheets come from video frames.",
                "Use it for a cover image (one frame) or storyboard images (every N seconds).")
            { Limitations = new[] { "Sequence names must contain a counter such as %04d." } },
            Validator = ctx =>
            {
                var path = ctx.Settings.OptionalString("path");
                if (path is null) { ctx.Error("PATH_REQUIRED", "No output file has been chosen.", "Choose where the image should be written.", "path"); return; }
                if (ContainerRules.ExtensionOf(path) is not ("png" or "jpg" or "jpeg" or "bmp" or "tif" or "tiff" or "webp"))
                    ctx.Error("EXTENSION_REQUIRED", $"'{path}' must end in .png, .jpg, .bmp, .tif or .webp.", null, "path");
                if (ctx.Settings.String("mode") == "interval" && !path.Contains('%'))
                    ctx.Error("SETTING_INVALID", "A sequence needs a counter in the file name.", "Name it like frame_%04d.png.", "path");
                CheckTime(ctx, "time");
            },
        });

        c.Register(new NodeDef(ExtendedNodeIds.OutputAudio, "Export Audio", NodeCategory.ContainerMuxing)
        {
            Sink = true,
            KeywordList = new[] { "mp3", "wav", "flac", "m4a", "opus", "music", "podcast", "audio only", "save sound" },
            InputPorts = new[] { SamplesIn("samples", "Samples", "The sound to write.") with { DocId = "port/output.audio/in/samples" } },
            SettingList = new[]
            {
                StandardNodes.OutFolder(), OutName("File name for the audio file, without the extension."),
                StandardNodes.OutContainer("container-audio", "mp3",
                    ("mp3", "MP3", "Plays everywhere. The usual choice for music and podcasts."), ("m4a", "M4A (AAC)", "Better quality than MP3 at the same size; Apple friendly."),
                    ("wav", "WAV", "Uncompressed, large."), ("flac", "FLAC", "Lossless compression."), ("opus", "Opus", "Best quality at low bitrates."),
                    ("ogg", "OGG (Vorbis)", "Open format."), ("ac3", "AC-3 (Dolby Digital)", "Surround-capable consumer format.")),
                OverwriteS(),
                SettingDefinition.ChoiceH("codec", "Audio codec", "auto", "audio-codec",
                    ("auto", "Automatic", "The codec that goes with the container: MP3 for .mp3, AAC for .m4a, FLAC for .flac and so on."),
                    ("aac", "AAC", "The safe, widely supported choice."), ("libopus", "Opus", "Best quality at low bitrates."), ("libmp3lame", "MP3", "Plays everywhere, older technology."),
                    ("flac", "FLAC (lossless)", "Perfect copy, large files."), ("libvorbis", "Vorbis", "Open format in Ogg containers."), ("ac3", "Dolby Digital (AC-3)", "Surround-capable consumer format."),
                    ("pcm_s16le", "PCM 16-bit (WAV)", "Uncompressed audio.")) with { DocId = "setting/shared/audio-codec", Help = "How audio is compressed." },
                StandardNodes.BitrateChoice("bitrate", "192k") with { Help = "Bits per second for audio, such as 128k or 192k. Ignored by lossless codecs." },
            },
            HelpText = new NodeHelp("Writes audio only: a music file, podcast episode or the soundtrack of a video.",
                "The connected samples are encoded with the chosen codec and written to an audio file.",
                "Extracting or producing audio does not need a video container.",
                "Use it for MP3/M4A/WAV exports; the format must fit the codec (MP3 needs MP3, FLAC needs FLAC)."),
            Validator = ctx =>
            {
                var path = ctx.Settings.OptionalString("path");
                if (path is null) { ctx.Error("PATH_REQUIRED", "No output file has been chosen.", "Choose where the audio should be written.", "path"); return; }
                var container = ContainerRules.ForPath(path);
                if (container is null && ContainerRules.ExtensionOf(path) is not ("ogg" or "oga" or "mka" or "ac3"))
                    ctx.Warning("CONTAINER_UNKNOWN", $"'{path}' is not an audio format this tool knows.", null, "path");
                var codec = ContainerRules.ResolveAudioCodec(ctx.Settings.String("codec"), path);
                ctx.RequireEncoder(codec, "codec");
                if (container is not null)
                    foreach (var p in ContainerRules.AudioCodecProblems(container, codec))
                        ctx.Error("CONTAINER_CODEC_MISMATCH", p, "Pick a codec the file type supports, or change the extension.", "codec");
            },
        });

        c.Register(new NodeDef(ExtendedNodeIds.OutputGif, "Export GIF", NodeCategory.ContainerMuxing)
        {
            Sink = true,
            KeywordList = new[] { "animated", "meme", "loop", "gif", "short clip" },
            InputPorts = new[] { FramesIn("frames", "Frames", "The video to turn into an animation.") with { DocId = "port/output.gif/in/frames" } },
            SettingList = new[]
            {
                StandardNodes.OutFolder(), OutName("File name for the GIF, without the extension."), StandardNodes.OutContainer("container-gif", "gif", ("gif", "GIF", "Animated picture.")), OverwriteS(),
                SettingDefinition.Int("width", "Width", 480, 16, 4096) with { Unit = "px", Help = "GIFs get large quickly; 320-480 is typical. Height follows the aspect ratio." },
                Fps(12) with { Help = "Frames per second. 10-15 keeps files small." },
                SettingDefinition.Bool("loop", "Loop forever", true) with { Help = "Replays endlessly. Off plays once." },
            },
            HelpText = new NodeHelp("Writes the video as an animated GIF with a custom palette.",
                "A 256-color palette is computed from the picture first (palettegen), then applied with dithering (paletteuse), which looks far better than FFmpeg's default.",
                "GIF is a universal format for short loops in chats and forums.",
                "Use it for clips of a few seconds; keep width and frame rate low or files grow huge.")
            { Limitations = new[] { "GIF has no audio and only 256 colors." } },
            Validator = ctx =>
            {
                var path = ctx.Settings.OptionalString("path");
                if (path is null) ctx.Error("PATH_REQUIRED", "No output file has been chosen.", null, "path");
                else if (ContainerRules.ExtensionOf(path) != "gif") ctx.Error("EXTENSION_REQUIRED", "The file name must end in .gif.", null, "path");
            },
        });

        c.Register(new NodeDef(ExtendedNodeIds.OutputStream, "Stream Out", NodeCategory.Streaming)
        {
            Sink = true,
            KeywordList = new[] { "rtmp", "srt", "udp", "live", "broadcast", "twitch", "youtube live", "network", "rtp", "send" },
            InputPorts = new[] { ClipIn("clip", "Clip", "What to send over the network.") with { DocId = "port/output.stream/in/clip" } },
            SettingList = new[]
            {
                SettingDefinition.Text("url", "Address", "rtmp://localhost/live/stream") with { Socket = true, Help = "Where to send: rtmp://..., rtmps://..., srt://..., udp://..., rtp://... or rtsp://..." },
                SettingDefinition.Number("videoBitrate", "Video bitrate", 3000, 100, 100000) with { Unit = "kbit/s", Help = "Streaming uses a fixed bitrate so the connection is not overloaded." },
                StandardNodes.BitrateChoice("audioBitrate", "128k") with { Help = "Bits per second for audio, such as 128k." },
                SettingDefinition.Int("keyframeSeconds", "Keyframe every", 2, 1, 10) with { Unit = "s", Help = "Streaming services usually require a keyframe every 2 seconds." },
                SettingDefinition.Bool("realtime", "Send at normal speed", true) with { Help = "Reads the media at playback speed instead of as fast as possible; needed for files, not for live inputs." },
                ExtraS(),
            },
            HelpText = new NodeHelp("Sends the clip live to a streaming server or network address.",
                "The result is encoded for low latency (H.264 + AAC) and sent in the right container for the protocol: FLV for RTMP, MPEG-TS for SRT, UDP and RTP.",
                "Live streaming has different needs from exporting a file: a steady bitrate, frequent keyframes and real-time pacing.",
                "Use it to publish to Twitch, YouTube Live or a local media server. The job keeps running until it is cancelled or the source ends.")
            { Limitations = new[] { "The stream goes out as long as the job runs; use Cancel to stop it.", "The server's address and key must be correct; the editor cannot verify them." },
              FfmpegOptions = new[] { "-re", "-c:v libx264 -preset veryfast -tune zerolatency", "-f flv rtmp://..." } },
            Validator = ctx =>
            {
                var url = ctx.Settings.OptionalString("url");
                if (url is null) { ctx.Error("PATH_REQUIRED", "No stream address has been entered.", "Enter an address such as rtmp://server/app/key.", "url"); return; }
                if (StreamScheme(url) is null)
                    ctx.Error("SETTING_INVALID", $"'{url}' does not start with a supported protocol.", "Use rtmp://, rtmps://, srt://, udp://, rtp:// or rtsp://.", "url");
                ctx.RequireEncoder("libx264", "url");
                if (ctx.Settings.OptionalString("audioBitrate") is { } b && !System.Text.RegularExpressions.Regex.IsMatch(b, @"^\d+(\.\d+)?[kKmM]?$"))
                    ctx.Error("SETTING_INVALID", $"'{b}' is not a valid bitrate.", "Write for example 128k.", "audioBitrate");
            },
        });

        c.Register(new NodeDef(ExtendedNodeIds.OutputHls, "Export HLS", NodeCategory.Streaming)
        {
            Sink = true,
            KeywordList = new[] { "m3u8", "adaptive", "web streaming", "segments", "apple", "vod" },
            InputPorts = new[] { ClipIn("clip", "Clip", "What to package for web streaming.") with { DocId = "port/output.hls/in/clip" } },
            SettingList = new[]
            {
                StandardNodes.OutFolder(), OutName("Playlist file name, without the extension. Segment files are written next to it."), StandardNodes.OutContainer("container-hls", "m3u8", ("m3u8", "M3U8 playlist", "HTTP Live Streaming playlist.")), OverwriteS(),
                SettingDefinition.Int("segmentSeconds", "Segment length", 4, 1, 30) with { Unit = "s", Help = "Duration of each piece. 4-6 seconds is typical." },
                SettingDefinition.Int("quality", "Quality (CRF)", 23, 0, 51) with { Help = "Lower is better quality and bigger files." },
            },
            HelpText = new NodeHelp("Packages the clip as an HLS playlist (.m3u8) with small segment files for web and mobile players.",
                "The video is encoded as H.264/AAC and cut into short .ts segments listed by a playlist.",
                "Browsers and phones stream HLS from any web server without special streaming software.",
                "Use it to publish a video on your website; upload the playlist and segments together."),
            Validator = ctx =>
            {
                var path = ctx.Settings.OptionalString("path");
                if (path is null) ctx.Error("PATH_REQUIRED", "No playlist file has been chosen.", null, "path");
                else if (ContainerRules.ExtensionOf(path) != "m3u8") ctx.Error("EXTENSION_REQUIRED", "The playlist must end in .m3u8.", null, "path");
                ctx.RequireEncoder("libx264", "path");
            },
        });
    }

    public static string? StreamScheme(string url)
    {
        var i = url.IndexOf("://", StringComparison.Ordinal);
        if (i <= 0) return null;
        var scheme = url[..i].ToLowerInvariant();
        return scheme is "rtmp" or "rtmps" or "srt" or "udp" or "rtp" or "rtsp" ? scheme : null;
    }

    // =====================================================================================
    private static void RegisterAnalysis(NodeCatalog c)
    {
        NodeDef Analysis(string id, string name, string[] keys, bool audio, NodeHelp help, params SettingDefinition[] settings) => new(id, name, NodeCategory.Analysis)
        {
            Sink = true, KeywordList = keys, SettingList = settings,
            // Every inspection node works the same way, so say it on all of them: nothing happens until Run, and the answer lands in the Run log.
            HelpText = help with { What = help.What + " Nothing is written and there is nothing to run: the result appears inside the node and updates by itself a moment after you change the graph (Studio mode)." },
            InputPorts = new[] { audio ? SamplesIn("samples", "Samples", "The audio to measure.") with { DocId = "port/shared/analyze-audio-in" }
                                       : FramesIn("frames", "Frames", "The video to measure.") with { DocId = "port/shared/analyze-video-in" } },
        };

        c.Register(Analysis(ExtendedNodeIds.AnalyzeVolume, "Measure Volume", new[] { "peak", "mean", "histogram", "level", "volumedetect", "clipping" }, true,
            new NodeHelp("Reports the average and peak volume of the audio.", "The audio is analysed without writing a file; the mean and maximum levels (in dB) and a histogram are reported.",
                "Knowing how loud and how close to clipping a track is tells you how much gain you can add.", "Run it before Audio Volume to decide the gain; a max near 0 dB means there is no headroom.")
            { Limitations = new[] { "Measuring reads the whole input, so long files take a while." } }));

        c.Register(Analysis(ExtendedNodeIds.AnalyzeLoudness, "Measure Loudness", new[] { "lufs", "ebu r128", "loudness range", "true peak", "broadcast", "ebur128" }, true,
            new NodeHelp("Reports integrated loudness (LUFS), loudness range and true peak, following EBU R128.", "The ebur128 filter measures perceived loudness over the whole file.",
                "Platforms and broadcasters publish loudness targets; this tells you whether you meet them.", "Run it before and after Normalize Loudness to check the result.")));

        c.Register(Analysis(ExtendedNodeIds.AnalyzeSilence, "Detect Silence", new[] { "quiet", "gaps", "silencedetect", "pauses", "dead air" }, true,
            new NodeHelp("Finds the quiet passages of the audio and reports when they start and end.", "A silencedetect filter flags any stretch below the noise threshold that lasts at least the minimum duration.",
                "Locating pauses and dead air helps with cutting and chaptering.", "Use the reported times as Trim Clip boundaries.")
            , SettingDefinition.Number("noise", "Silence threshold", -50, -90, -10) with { Unit = "dB", Help = "Anything quieter than this counts as silence." },
              SettingDefinition.Number("minimum", "Shortest silence", 0.5, 0.05, 60) with { Unit = "s", Help = "Quiet stretches shorter than this are ignored." }));

        c.Register(Analysis(ExtendedNodeIds.AnalyzeCrop, "Detect Black Borders", new[] { "cropdetect", "letterbox", "bars", "auto crop", "borders" }, false,
            new NodeHelp("Finds the picture area inside black bars and reports the crop that removes them.", "cropdetect looks at many frames and reports the largest area where something other than black is visible.",
                "Videos with letterbox bars waste space; the crop values feed directly into a Crop node.", "Run it on a clip, then copy the reported width, height, X and Y into Crop.")
            , SettingDefinition.Int("limit", "Black threshold", 24, 0, 255) with { Help = "How dark a pixel must be to count as black (0-255). Raise it for noisy bars." }));

        c.Register(Analysis(ExtendedNodeIds.AnalyzeScenes, "Detect Scene Changes", new[] { "cuts", "scene", "shot", "select", "chapters", "boundaries" }, false,
            new NodeHelp("Lists the times at which the picture changes scene.", "Each frame is compared with the previous one; a difference above the threshold marks a cut.",
                "Finding cuts automatically speeds up splitting long recordings and making chapters.", "Use the times as Trim Clip boundaries. Raise the threshold if too many cuts are found.")
            { Limitations = new[] { "Gradual fades and fast motion can be reported as cuts or missed." } }
            , SettingDefinition.Number("threshold", "Sensitivity threshold", 0.4, 0.05, 1) with { Help = "How different two frames must be (0-1) to count as a cut. Lower finds more." }));

        c.Register(Analysis(ExtendedNodeIds.AnalyzeBlack, "Detect Black Frames", new[] { "blackdetect", "black screen", "fade to black", "blank" }, false,
            new NodeHelp("Finds stretches where the picture is black.", "blackdetect reports each period in which nearly all pixels are black for at least the minimum duration.",
                "Black gaps indicate transitions, errors in a recording or places to cut.", "Run it to check that a render has no accidental black gaps.")
            , SettingDefinition.Number("minimum", "Shortest black period", 0.5, 0.04, 60) with { Unit = "s", Help = "Shorter black periods are ignored." }));
    }

    private static void RegisterAdvanced(NodeCatalog c)
    {
        // Custom filter nodes are registered with their media family (video/audio); this hook is reserved for future advanced nodes.
    }
}
