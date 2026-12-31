using System.Globalization;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Media;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Ffmpeg;

/// <summary>How each standard node becomes FFmpeg arguments, filters and stream maps.</summary>
public static class StandardCompilers
{
    public static CompilerRegistry RegisterAll(CompilerRegistry r)
    {
        r.Register(MediaInput, CompileMediaInput);
        r.Register(SelectVideo, c => CompileSelector(c));
        foreach (var id in new[] { SeparateVideo, SeparateAudio, SeparateSubtitle, SeparateData, SeparateAttachments })
            r.Register(id, CompileSeparator);
        r.Register(SelectAudio, c => CompileSelector(c));
        r.Register(SelectSubtitle, c => CompileSelector(c));
        r.Register(DecodeVideo, c => CompileDecode(c, MediaKind.Video, "frames"));
        r.Register(DecodeAudio, c => CompileDecode(c, MediaKind.Audio, "samples"));
        r.Register(VideoScale, CompileScale);
        r.Register(AudioVolume, CompileVolume);
        r.Register(EncodeVideo, CompileEncodeVideo);
        r.Register(EncodeAudio, CompileEncodeAudio);
        r.Register(ClipTrim, CompileTrimUnified);
        r.Register(ExtendedNodeIds.ClipFromStreams, CompileClipFromStreams);
        foreach (var id in new[] { ExtendedNodeIds.CombineVideo, ExtendedNodeIds.CombineAudio, ExtendedNodeIds.CombineSubtitle, ExtendedNodeIds.CombineData, ExtendedNodeIds.CombineAttachments })
            r.Register(id, CompileCombiner);
        r.Register(ClipConcat, CompileConcat);
        r.Register(ClipExport, CompileExport);
        r.Register(OutputMux, CompileMux);
        ExtendedCompilers.Register(r);
        FilterCompilers.Register(r);
        // Value nodes (Text, Math, Time Convert) make no media: what they produce is put into the fields that receive it before compiling.
        foreach (var id in ValueNodes.AllIds.Concat(InspectorNodes.AllIds).Append(ViewerNode.Id)) r.Register(id, _ => { });      // the Viewer is only ever previewed
        return r;
    }

    internal static string Num(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    // ====================================================================== input

    private static void CompileMediaInput(NodeCompileContext c)
    {
        var path = c.Settings.String("path");
        var index = c.Session.RegisterInput(path);
        var info = c.Probe(path);

        MediaRef? video, audio;
        ClipFormat format;
        if (info is not null)
        {
            var v = info.PrimaryVideo;
            var a = info.PrimaryAudio;
            video = v is null ? null : new MediaRef($"{index}:{v.Index}", false);
            audio = a is null ? null : new MediaRef($"{index}:{a.Index}", false);
            format = new ClipFormat(v?.Width, v?.Height, v?.FrameRate, v?.FrameRateText,
                v?.SampleAspectRatio, a?.SampleRate, a?.Channels, info.DurationSeconds);
        }
        else
        {
            // Developer mode without the file: only which streams exist is declared (the sockets on the node). Size, frame rate and
            // sample rate stay unknown on purpose, so nothing guessed is ever written into a command; nodes that need them say so.
            var families = c.Definition.OutputFamilies;
            var hasV = families.FirstOrDefault(f => f.Kind == MediaKind.Video)?.Count(c.Settings) > 0;
            var hasA = families.FirstOrDefault(f => f.Kind == MediaKind.Audio)?.Count(c.Settings) > 0;
            video = hasV ? new MediaRef($"{index}:v:0", false, null, true) : null;
            audio = hasA ? new MediaRef($"{index}:a:0", false, null, true) : null;
            format = new ClipFormat(null, null, null, null, null, null, null);
        }

        c.SetOutput("clip", new ClipValue(video, audio, format));
        EmitStreamSockets(c, index, info);
        c.SetOutput("video", new StreamCollectionValue(index, MediaKind.Video, info?.OfKind(MediaKind.Video).ToList()) { ContainerDuration = info?.DurationSeconds });
        c.SetOutput("audio", new StreamCollectionValue(index, MediaKind.Audio, info?.OfKind(MediaKind.Audio).ToList()) { ContainerDuration = info?.DurationSeconds });
        c.SetOutput("subtitle", new StreamCollectionValue(index, MediaKind.Subtitle, info?.OfKind(MediaKind.Subtitle).ToList()) { ContainerDuration = info?.DurationSeconds });
        c.SetOutput("data", new StreamCollectionValue(index, MediaKind.Data, info?.OfKind(MediaKind.Data).ToList()) { ContainerDuration = info?.DurationSeconds });
        c.SetOutput("attachments", new StreamCollectionValue(index, MediaKind.Attachment, info?.OfKind(MediaKind.Attachment).ToList()) { ContainerDuration = info?.DurationSeconds });
        c.SetOutput("chapters", new ChaptersValue(index));
        c.SetOutput("metadata", new MetadataValue(index));
    }

    /// <summary>
    /// One value per numbered stream socket. With the file inspected they point at its real streams (and a socket past the last one
    /// produces nothing, which validation reports). Without it, every number up to the limit points at "the Nth stream of that kind".
    /// </summary>
    internal static void EmitStreamSockets(NodeCompileContext c, int inputIndex, MediaInfo? info)
    {
        foreach (var f in c.Definition.OutputFamilies)
        {
            if (info is not null)
            {
                var streams = info.OfKind(f.Kind).ToList();
                for (var i = 0; i < streams.Count && i < PortFamily.Max; i++)
                    c.SetOutput(f.IdFor(i + 1), new EncodedStreamValue(new MediaRef($"{inputIndex}:{streams[i].Index}", false), f.Kind, null, streams[i].CodecName) { Info = streams[i], ContainerDuration = info.DurationSeconds });
            }
            else
            {
                for (var i = 1; i <= PortFamily.Max; i++)
                    c.SetOutput(f.IdFor(i), new EncodedStreamValue(new MediaRef($"{inputIndex}:{f.Kind.Letter()}:{i - 1}", false), f.Kind, null));
            }
        }
    }

    // ====================================================================== stream selection / decode

    private static void CompileSelector(NodeCompileContext c)
    {
        var collection = c.Require<StreamCollectionValue>("collection");
        var mode = c.Settings.String("mode");
        var value = c.Settings.String("value");

        if (collection.Members is { } members)
        {
            if (mode != StreamSelector.Position)
                throw c.Fail("Streams gathered by a Combine Streams node can only be picked by their position.", "Set 'Select by' to track number.");
            if (!int.TryParse(value, out var n) || n < 1 || n > members.Count)
                throw c.Fail($"There is no stream number {value}; the combined socket holds {members.Count}.");
            c.SetOutput("stream", members[n - 1]);
            return;
        }

        string spec; string? codec = null; StreamInfo? chosenInfo = null;
        if (collection.Known is not null)
        {
            var chosen = StreamSelector.Resolve(collection.Known, mode, value, out var problem)
                         ?? throw c.Fail(problem ?? "No stream matches this selection.");
            spec = $"{collection.InputIndex}:{chosen.Index}";
            codec = chosen.CodecName; chosenInfo = chosen;
        }
        else
        {
            var symbolic = StreamSelector.SymbolicSpecifier(collection.Kind, mode, value, out var problem)
                           ?? throw c.Fail(problem ?? "This selection cannot be used without inspecting the file.");
            spec = $"{collection.InputIndex}:{symbolic}";
        }
        c.SetOutput("stream", new EncodedStreamValue(new MediaRef(spec, false), collection.Kind, null, codec) { Info = chosenInfo, ContainerDuration = collection.ContainerDuration });
    }

    /// <summary>One value per numbered socket: the Nth stream of the bundle. With the file inspected they are its real streams.</summary>
    private static void CompileSeparator(NodeCompileContext c)
    {
        var bundle = c.Require<StreamCollectionValue>("streams");
        var family = c.Definition.OutputFamilies[0];
        if (bundle.Members is { } members)
        {
            for (var i = 0; i < members.Count && i < PortFamily.Max; i++) c.SetOutput(family.IdFor(i + 1), members[i]);
        }
        else if (bundle.Known is { } known)
        {
            for (var i = 0; i < known.Count && i < PortFamily.Max; i++)
                c.SetOutput(family.IdFor(i + 1), new EncodedStreamValue(new MediaRef($"{bundle.InputIndex}:{known[i].Index}", false), bundle.Kind, null, known[i].CodecName) { Info = known[i], ContainerDuration = bundle.ContainerDuration });
        }
        else
        {
            for (var i = 1; i <= PortFamily.Max; i++)
                c.SetOutput(family.IdFor(i), new EncodedStreamValue(new MediaRef($"{bundle.InputIndex}:{bundle.Kind.Letter()}:{i - 1}", false), bundle.Kind, null));
        }
    }

    private static void CompileDecode(NodeCompileContext c, MediaKind kind, string outputPort)
    {
        var stream = c.Require<EncodedStreamValue>("stream");
        if (stream.Encoder is not null)
            throw c.Fail(
                "This stream comes out of an Encode node, so it would have to be decoded again from a temporary file.",
                "Connect the Decode node to the original input stream instead, or filter the frames before encoding. Chaining through an intermediate file needs multi-step execution, which is not implemented yet.");
        c.SetOutput(outputPort, new DecodedValue(stream.Source, kind, stream.DecodedFormat()));
    }

    // ====================================================================== processing

    private static void CompileScale(NodeCompileContext c)
    {
        var frames = c.Require<DecodedValue>("frames");
        var label = c.Session.NewLabel("v");
        var algorithm = c.Settings.String("algorithm");
        c.Session.AddFilter(
            $"{frames.Ref.AsFilterInput}scale={c.Settings.Int("width")}:{c.Settings.Int("height")}:flags={algorithm}[{label}]");
        var w = c.Settings.Int("width"); var h = c.Settings.Int("height");
        var f = frames.Format;
        int? nw = w > 0 ? w : null, nh = h > 0 ? h : null;
        if (f?.Width is { } fw && f.Height is { } fh)
        {
            if (nw is null && nh is not null) nw = (int)Math.Round(fw * (double)nh.Value / fh / 2) * 2;
            if (nh is null && nw is not null) nh = (int)Math.Round(fh * (double)nw.Value / fw / 2) * 2;
        }
        c.SetOutput("frames", new DecodedValue(frames.Ref.Derive(label), MediaKind.Video,
            f is null ? null : f with { Width = nw, Height = nh }));
    }

    private static void CompileVolume(NodeCompileContext c)
    {
        var samples = c.Require<DecodedValue>("samples");
        var label = c.Session.NewLabel("a");
        var gain = Num(c.Settings.Double("gain"));
        var amount = c.Settings.String("unit") == "db" ? $"{gain}dB" : gain;
        c.Session.AddFilter($"{samples.Ref.AsFilterInput}volume={amount}[{label}]");
        c.SetOutput("samples", new DecodedValue(samples.Ref.Derive(label), MediaKind.Audio, samples.Format));
    }

    private static void CompileEncodeVideo(NodeCompileContext c)
    {
        var frames = c.Require<DecodedValue>("frames");
        var spec = EncoderArgs.Video(
            c.Settings.String("codec"), c.Settings.Int("quality"),
            c.Settings.OptionalString("preset"), c.Settings.OptionalString("pixelFormat"),
            SafeTokens(c, c.Settings.String("extraArgs")));
        c.SetOutput("stream", new EncodedStreamValue(frames.Ref, MediaKind.Video, spec));
    }

    private static void CompileEncodeAudio(NodeCompileContext c)
    {
        var samples = c.Require<DecodedValue>("samples");
        var spec = EncoderArgs.Audio(
            c.Settings.String("codec"), c.Settings.OptionalString("bitrate"),
            SafeTokens(c, c.Settings.String("extraArgs")));
        c.SetOutput("stream", new EncodedStreamValue(samples.Ref, MediaKind.Audio, spec));
    }

    private static List<string> SafeTokens(NodeCompileContext c, string text)
    {
        try { return CommandLine.Tokenize(text); }
        catch (FormatException ex) { throw c.Fail(ex.Message, "Close the quote or remove it."); }
    }

    // ====================================================================== trim

    /// <summary>The part a Trim node keeps, in seconds (texts are what goes into the command; they are placeholders when the length is not known).</summary>
    internal readonly record struct TrimWindow(string? StartText, string? EndText, double? Start, double? End, bool Whole, bool Placeholder, string? DurationText = null);

    /// <summary>Works out the range a Trim node keeps from its settings, for a thing that is <paramref name="length"/> seconds long (null when not known).</summary>
    internal static TrimWindow ResolveTrim(NodeCompileContext c, double? length, double? fps = null)
    {
        var unit = c.Settings.OptionalString("unit") ?? "time";
        if (unit == "normalized")
        {
            var f0 = Math.Clamp(c.Settings.OptionalDouble("startFraction") ?? 0, 0, 1);
            var f1 = Math.Clamp(c.Settings.OptionalDouble("endFraction") ?? 1, 0, 1);
            if (f0 <= 0 && f1 >= 1) return new(null, null, 0, null, true, false);
            if (length is { } len && len > 0)
                return new(f0 > 0 ? Num(f0 * len) : null, f1 < 1 ? Num(f1 * len) : null, f0 * len, f1 < 1 ? f1 * len : null, false, false);
            // The length is not known (Developer mode without the file): the code gets a clearly named placeholder, nothing is guessed.
            var startText = f0 > 0 ? $"<CLIP_SECONDS*{Num(f0)}>" : null;
            var endText = f1 < 1 ? $"<CLIP_SECONDS*{Num(f1)}>" : null;
            c.Warn("TRIM_LENGTH_PLACEHOLDER", "The length is not known here, so a trim given as fractions is written with <CLIP_SECONDS*fraction> placeholders in the code.",
                "Replace <CLIP_SECONDS> with the length in seconds, or switch to Time, or work in Studio mode where the file can be inspected.");
            return new(startText, endText, null, null, false, true);
        }
        double ParseTime(string id, string? text)
        {
            if (TimeSpec.TryParseSeconds(text, fps, out var t)) return t;
            if (text is not null && text.Count(ch => ch == ':') == 3)
                throw c.Fail($"'{text}' ends in frames, but the frame rate of the input is not known.",
                    "Write the time without frames (00:01:02.5), or work in Studio mode so the frame rate can be read from the file.");
            return 0;
        }
        var start = ParseTime("start", c.Settings.OptionalString("start") ?? "0");
        double? end = c.Settings.OptionalString("end") is { } et && TimeSpec.TryParseSeconds(et, fps, out var e) ? e : (c.Settings.OptionalString("end") is { } et2 ? ParseTime("end", et2) : null);
        double? duration = c.Settings.OptionalString("duration") is { } dt && TimeSpec.TryParseSeconds(dt, fps, out var d) ? d : (c.Settings.OptionalString("duration") is { } dt2 ? ParseTime("duration", dt2) : null);
        if (start == 0 && end is null && duration is null) return new(null, null, 0, null, true, false);
        var to = duration is not null ? start + duration : end;
        return new(start > 0 ? Num(start) : null, duration is null && end is { } t ? Num(t) : null, start, to, false, false, duration is { } dd ? Num(dd) : null);
    }

    private static string TrimArguments(TrimWindow w)
    {
        var parts = new List<string>();
        if (w.StartText is not null) parts.Add($"start={w.StartText}");
        if (w.EndText is not null) parts.Add($"end={w.EndText}");
        if (w.DurationText is not null) parts.Add($"duration={w.DurationText}");
        return string.Join(':', parts);
    }

    /// <summary>The length left after a trim, when everything needed is known.</summary>
    private static double? TrimmedLength(TrimWindow w, double? length)
    {
        if (w.Whole) return length;
        if (w.Placeholder) return null;
        var from = w.Start ?? 0;
        var to = w.End ?? length;
        if (to is null) return null;
        return Math.Max(0, Math.Min(to.Value, length ?? to.Value) - from);
    }

    /// <summary>What a trim saw arriving: how long it is and its frame rate, when known.</summary>
    internal readonly record struct TrimInput(double? Length, double? Fps);

    /// <summary>The one Trim node: cuts a clip, the decoded frames or the decoded samples (Trim what), and reports the kept range in seconds.</summary>
    private static void CompileTrimUnified(NodeCompileContext c)
    {
        var target = c.Settings.OptionalString("target") ?? "clip";
        var seen = target switch { "video" => CompileTrimVideo(c), "audio" => CompileTrimAudio(c), _ => CompileTrim(c) };

        double? start = null, end = null;
        if (c.Settings.OptionalString("unit") == "frames" && target != "audio")
        {
            if (seen.Fps is { } fps && fps > 0)
            {
                start = c.Settings.Int("startFrame") / fps;
                end = c.Settings.OptionalInt("endFrame") is { } ef ? ef / fps : seen.Length;
            }
        }
        else
        {
            var window = ResolveTrim(c, seen.Length, seen.Fps);
            if (window.Whole) { start = 0; end = seen.Length; }
            else if (!window.Placeholder) { start = window.Start ?? 0; end = window.End ?? seen.Length; }
        }
        if (start is { } s) c.SetOutput("startTime", new NumberValue(Math.Round(s, 6)));
        if (end is { } e) c.SetOutput("endTime", new NumberValue(Math.Round(e, 6)));
    }

    private static TrimInput CompileTrim(NodeCompileContext c)
    {
        var clip = c.Require<ClipValue>("clip");
        var seen = new TrimInput(clip.Format.Duration, clip.Format.Fps);

        string? videoArgs, audioArgs;
        double? newDuration;
        if (c.Settings.String("unit") == "frames")
        {
            var start = c.Settings.Int("startFrame");
            var end = c.Settings.OptionalInt("endFrame");
            if (start == 0 && end is null) { c.SetOutput("clip", clip); return seen; }

            var vParts = new List<string>();
            if (start > 0) vParts.Add($"start_frame={start}");
            if (end is { } e) vParts.Add($"end_frame={e}");
            videoArgs = string.Join(':', vParts);

            audioArgs = null;
            if (clip.Audio is not null)
            {
                // Audio has no frames; convert frame numbers to seconds with the clip's frame rate.
                var fps = clip.Format.Fps ?? throw c.Fail(
                    "Trimming by frame number needs the clip's frame rate, which is not known.",
                    "Trim by time instead, or switch to Studio mode so the file can be inspected.");
                var aParts = new List<string>();
                if (start > 0) aParts.Add($"start={Num(start / fps)}");
                if (end is { } e2) aParts.Add($"end={Num(e2 / fps)}");
                audioArgs = string.Join(':', aParts);
            }
            // the frame numbers give the length when the rate (and the full length, for an open end) are known
            newDuration = clip.Format.Fps is { } rate && rate > 0 && (end is not null || clip.Format.Duration is not null)
                ? Math.Max(0, ((end is { } last ? Math.Min(last, clip.Format.Duration is { } whole ? whole * rate : last) : clip.Format.Duration!.Value * rate) - start) / rate)
                : null;
        }
        else
        {
            var window = ResolveTrim(c, clip.Format.Duration, clip.Format.Fps);
            if (window.Whole) { c.SetOutput("clip", clip); return seen; }
            videoArgs = audioArgs = TrimArguments(window);
            newDuration = TrimmedLength(window, clip.Format.Duration);
        }

        MediaRef? video = clip.Video, audio = clip.Audio;
        if (video is not null)
        {
            var label = c.Session.NewLabel("v");
            c.Session.AddFilter($"{video.AsFilterInput}trim={videoArgs},setpts=PTS-STARTPTS[{label}]");
            video = video.Derive(label);
        }
        if (audio is not null && !string.IsNullOrEmpty(audioArgs))
        {
            var label = c.Session.NewLabel("a");
            c.Session.AddFilter($"{audio.AsFilterInput}atrim={audioArgs},asetpts=PTS-STARTPTS[{label}]");
            audio = audio.Derive(label);
        }
        c.SetOutput("clip", new ClipValue(video, audio, clip.Format with { Duration = newDuration }));
        return seen;
    }

    /// <summary>Trim of video frames: the same cut as for a clip, on the decoded frames alone.</summary>
    internal static TrimInput CompileTrimVideo(NodeCompileContext c)
    {
        var frames = c.Require<DecodedValue>("frames");
        var seen = new TrimInput(frames.Format?.Duration, frames.Format?.Fps);
        string args; double? length;
        if (c.Settings.String("unit") == "frames")
        {
            var start = c.Settings.Int("startFrame");
            var end = c.Settings.OptionalInt("endFrame");
            if (start == 0 && end is null) { c.SetOutput("frames", frames); return seen; }
            var parts = new List<string>();
            if (start > 0) parts.Add($"start_frame={start}");
            if (end is { } e) parts.Add($"end_frame={e}");
            args = string.Join(':', parts); length = null;
        }
        else
        {
            var window = ResolveTrim(c, frames.Format?.Duration, frames.Format?.Fps);
            if (window.Whole) { c.SetOutput("frames", frames); return seen; }
            args = TrimArguments(window); length = TrimmedLength(window, frames.Format?.Duration);
        }
        var label = c.Session.NewLabel("v");
        c.Session.AddFilter($"{frames.Ref.AsFilterInput}trim={args},setpts=PTS-STARTPTS[{label}]");
        c.SetOutput("frames", new DecodedValue(frames.Ref.Derive(label), MediaKind.Video, frames.Format is null ? null : frames.Format with { Duration = length }));
        return seen;
    }

    /// <summary>Trim of audio samples: the same cut as for a clip, on the decoded samples alone.</summary>
    internal static TrimInput CompileTrimAudio(NodeCompileContext c)
    {
        var samples = c.Require<DecodedValue>("samples");
        var seen = new TrimInput(samples.Format?.Duration, null);
        var window = ResolveTrim(c, samples.Format?.Duration);
        if (window.Whole) { c.SetOutput("samples", samples); return seen; }
        var label = c.Session.NewLabel("a");
        c.Session.AddFilter($"{samples.Ref.AsFilterInput}atrim={TrimArguments(window)},asetpts=PTS-STARTPTS[{label}]");
        c.SetOutput("samples", new DecodedValue(samples.Ref.Derive(label), MediaKind.Audio,
            samples.Format is null ? null : samples.Format with { Duration = TrimmedLength(window, samples.Format.Duration) }));
        return seen;
    }

    /// <summary>Combine Video/Audio/Subtitle/... Streams: the connected single streams become one combined socket, in socket order.</summary>
    private static void CompileCombiner(NodeCompileContext c)
    {
        var kind = c.Definition.GetOutputs(c.Settings)[0].Type.Media;
        var members = new List<EncodedStreamValue>();
        for (var i = 1; i <= 32; i++)
        {
            if (!c.IsConnected($"stream{i}")) continue;
            members.Add(c.Require<EncodedStreamValue>($"stream{i}"));
        }
        if (members.Count == 0) throw c.Fail("Nothing is connected to this node.", "Connect at least one stream.");
        c.SetOutput("streams", new StreamCollectionValue(-1, kind, null) { Members = members });
    }

    /// <summary>Combine Streams into Clip: single streams of any kind become a clip again.</summary>
    internal static void CompileClipFromStreams(NodeCompileContext c)
    {
        var spec = NodeEditor.Core.Library.ExtendedNodes.ClipStreamSockets;
        var connected = spec.Ids(c.Settings).Where(c.IsConnected).Select(id => (Id: id, Stream: c.Require<EncodedStreamValue>(id))).ToList();
        if (connected.Count == 0) throw c.Fail("Nothing is connected to this node.", "Connect at least one stream.");

        var video = connected.FirstOrDefault(x => x.Stream.Kind == MediaKind.Video).Stream;
        var audio = connected.FirstOrDefault(x => x.Stream.Kind == MediaKind.Audio).Stream;
        foreach (var s in new[] { video, audio })
            if (s?.Encoder is not null)
                throw c.Fail("The first video and audio streams come out of an Encode node, so they cannot be turned back into a clip without writing a temporary file.",
                    "Connect the original stream (from Separate Streams or Select Stream) instead.");

        StreamInfo? Find(EncodedStreamValue? s, MediaKind kind, out MediaInfo? whole)
        {
            whole = null;
            if (s is null || s.Source.IsFilterOutput) return null;
            var parts = s.Source.Pad.Split(':');
            if (parts.Length < 2 || !int.TryParse(parts[0], out var input) || input < 0 || input >= c.Session.InputPaths.Count) return null;
            whole = c.Probe(c.Session.InputPaths[input]);
            if (whole is null) return null;
            if (int.TryParse(parts[1], out var index)) return whole.Streams.FirstOrDefault(x => x.Index == index);
            var nth = parts.Length > 2 && int.TryParse(parts[2], out var n) ? n : 0;
            return whole.OfKind(kind).Skip(nth).FirstOrDefault();
        }

        var v = Find(video, MediaKind.Video, out var vInfo);
        var a = Find(audio, MediaKind.Audio, out var aInfo);
        var length = new[] { vInfo?.DurationSeconds, aInfo?.DurationSeconds }.Where(d => d is > 0).Select(d => d!.Value).DefaultIfEmpty().Max();
        var format = new ClipFormat(v?.Width, v?.Height, v?.FrameRate, v?.FrameRateText, v?.SampleAspectRatio, a?.SampleRate, a?.Channels, length > 0 ? length : null);

        var extras = connected.Select(x => x.Stream).Where(s => !ReferenceEquals(s, video) && !ReferenceEquals(s, audio)).ToList();
        var chapters = c.Input("chapters") as ChaptersValue;
        var metadata = c.Input("metadata") as MetadataValue;
        var clip = new ClipValue(video?.Source, audio?.Source, format);
        if (extras.Count > 0 || chapters is not null || metadata is not null) clip = clip with { Extras = new ClipExtras(extras, chapters, metadata) };
        c.SetOutput("clip", clip);
    }

    // ====================================================================== concat

    private static void CompileConcat(NodeCompileContext c)
    {
        // Only the connected sockets take part: a socket the user added and then disconnected is simply skipped.
        var clips = Enumerable.Range(1, 32).Where(i => c.IsConnected($"clip{i}")).Select(i => c.Require<ClipValue>($"clip{i}")).ToList();
        var count = clips.Count;

        var anyVideo = clips.Any(x => x.Video is not null);
        var anyAudio = clips.Any(x => x.Audio is not null);
        if (!anyVideo && !anyAudio)
            throw c.Fail("None of the clips has any video or audio to join.");
        for (var i = 0; i < clips.Count; i++)
        {
            if (anyVideo && clips[i].Video is null)
                throw c.Fail($"Clip {i + 1} has no video, but other clips do. Concatenation needs every clip to have the same kinds of streams.",
                    "Remove the clip, or use clips that all contain video.");
            if (anyAudio && clips[i].Audio is null)
                throw c.Fail($"Clip {i + 1} has no audio, but other clips do. Concatenation needs every clip to have the same kinds of streams.",
                    "Use clips that all contain audio, or generate silence for the missing one (a node for that is planned).");
        }

        // The common format every segment is converted to (unless it already matches).
        var first = clips[0].Format;
        var normalize = c.Settings.Bool("normalize");
        var wSetting = c.Settings.Int("width"); var hSetting = c.Settings.Int("height"); var fpsSetting = c.Settings.Double("fps");
        var width = wSetting > 0 ? wSetting : first.Width ?? 0;
        var height = hSetting > 0 ? hSetting : first.Height ?? 0;
        var fps = fpsSetting > 0 ? fpsSetting : first.Fps ?? 0;
        var fpsText = fpsSetting > 0 ? Num(fpsSetting) : first.FpsText ?? "";
        // Nothing is invented for a file that was not inspected (Developer mode): the code gets named placeholders to fill in.
        var unknownTarget = anyVideo && normalize && (width <= 0 || height <= 0 || fps <= 0);
        var widthText = width > 0 ? width.ToString() : "<WIDTH>";
        var heightText = height > 0 ? height.ToString() : "<HEIGHT>";
        if (fps <= 0) fpsText = "<FPS>";
        if (unknownTarget)
            c.Warn("CONCAT_TARGET_PLACEHOLDER", "The clips' size or frame rate is not known here, so the code contains <WIDTH>, <HEIGHT> and <FPS> placeholders.",
                "Replace them with the format your pipeline uses, or set the target width, height and frame rate on this node (Advanced).");
        var sampleRate = c.Settings.Int("sampleRate") > 0 ? c.Settings.Int("sampleRate") : first.SampleRate ?? 48000;   // a conversion target, applied to every clip
        var channels = first.Channels is 1 or 6 ? first.Channels!.Value : 2;
        var layout = channels switch { 1 => "mono", 6 => "5.1", _ => "stereo" };

        var pads = new System.Text.StringBuilder();
        foreach (var clip in clips)
        {
            if (anyVideo)
            {
                var v = clip.Video!;
                if (normalize && (unknownTarget || !VideoMatches(clip.Format, width, height, fps)))
                {
                    var label = c.Session.NewLabel("v");
                    c.Session.AddFilter(
                        $"{v.AsFilterInput}scale={widthText}:{heightText}:force_original_aspect_ratio=decrease," +
                        $"pad={widthText}:{heightText}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fpsText}[{label}]");
                    v = v.Derive(label);
                }
                pads.Append(v.AsFilterInput);
            }
            if (anyAudio)
            {
                var a = clip.Audio!;
                if (normalize && !(clip.Format.SampleRate == sampleRate && clip.Format.Channels == channels))
                {
                    var label = c.Session.NewLabel("a");
                    c.Session.AddFilter(
                        $"{a.AsFilterInput}aformat=sample_fmts=fltp:sample_rates={sampleRate}:channel_layouts={layout}[{label}]");
                    a = a.Derive(label);
                }
                pads.Append(a.AsFilterInput);
            }
        }

        MediaRef? outV = null, outA = null;
        var outputs = new System.Text.StringBuilder();
        if (anyVideo) { outV = clips[0].Video!.Derive(c.Session.NewLabel("v")); outputs.Append(outV.AsFilterInput); }
        if (anyAudio) { outA = clips[0].Audio!.Derive(c.Session.NewLabel("a")); outputs.Append(outA.AsFilterInput); }

        c.Session.AddFilter($"{pads}concat=n={count}:v={(anyVideo ? 1 : 0)}:a={(anyAudio ? 1 : 0)}{outputs}");
        c.SetOutput("clip", new ClipValue(outV, outA,
            new ClipFormat(anyVideo && width > 0 ? width : null, anyVideo && height > 0 ? height : null, anyVideo && fps > 0 ? fps : null, anyVideo && fps > 0 ? fpsText : null,
                anyVideo ? "1:1" : null, anyAudio ? sampleRate : null, anyAudio ? channels : null,
                clips.All(x => x.Format.Duration is not null) ? clips.Sum(x => x.Format.Duration!.Value) : null)));
    }

    private static bool VideoMatches(ClipFormat f, int width, int height, double fps) =>
        f.Width == width && f.Height == height && f.SampleAspectRatio == "1:1"
        && f.Fps is { } actual && Math.Abs(actual - fps) < 0.001;

    // ====================================================================== outputs

    private static void CompileExport(NodeCompileContext c)
    {
        var clip = c.Require<ClipValue>("clip");
        var path = c.Settings.String("path");
        var container = ContainerRules.ForPath(path);

        if (container is { AudioOnly: true } && clip.Video is not null)
            throw c.Fail($"{container.DisplayName} files hold audio only, but this clip contains video.",
                "Export to a video container such as .mp4 or .mkv.");

        var args = new List<string>();
        var extension = ContainerRules.ExtensionOf(path);

        if (clip.Video is not null) { args.Add("-map"); args.Add(clip.Video.AsMapArgument); }
        if (clip.Audio is not null) { args.Add("-map"); args.Add(clip.Audio.AsMapArgument); }

        var extra = SafeTokens(c, c.Settings.String("extraArgs"));

        if (clip.Video is not null)
        {
            var spec = EncoderArgs.Video(c.Settings.String("videoCodec"), c.Settings.Int("quality"),
                c.Settings.OptionalString("preset"), c.Settings.OptionalString("pixelFormat"), Array.Empty<string>());
            args.AddRange(EncoderArgs.Emit(EncoderArgs.ForContainer(spec, extension), 0));
        }
        if (clip.Audio is not null)
        {
            var spec = EncoderArgs.Audio(c.Settings.String("audioCodec"), c.Settings.OptionalString("audioBitrate"), Array.Empty<string>());
            args.AddRange(EncoderArgs.Emit(spec, 0));
        }

        var outputStreams = new List<(MediaRef, MediaKind, int, bool)>();
        if (clip.Video is not null) outputStreams.Add((clip.Video, MediaKind.Video, 0, true));
        if (clip.Audio is not null) outputStreams.Add((clip.Audio, MediaKind.Audio, 0, true));

        // Streams that travel with the clip (made by Combine Streams into Clip): copied as they are, or written with their own encoder.
        if (clip.Extras is { } extras)
        {
            var perKind = new Dictionary<MediaKind, int> { [MediaKind.Video] = clip.Video is null ? 0 : 1, [MediaKind.Audio] = clip.Audio is null ? 0 : 1 };
            foreach (var stream in extras.Streams)
            {
                perKind.TryGetValue(stream.Kind, out var index);
                if (stream.Kind == MediaKind.Subtitle && container is not null)
                {
                    var codec = stream.Encoder is null ? stream.KnownCodec : stream.Encoder.Options.FirstOrDefault(kv => kv.Key == "c").Value;
                    if (ContainerRules.SubtitleProblem(container, codec) is { } problem)
                        throw c.Fail(problem, "Put a Convert Subtitles node before Combine Streams into Clip, or change the output file extension.");
                }
                args.Add("-map"); args.Add(stream.Source.AsMapArgument);
                if (stream.Encoder is null) { args.Add($"-c:{stream.Kind.Letter()}:{index}"); args.Add("copy"); }
                else { args.AddRange(EncoderArgs.Emit(EncoderArgs.ForContainer(stream.Encoder, extension), index)); args.AddRange(stream.Encoder.ExtraArguments); }
                outputStreams.Add((stream.Source, stream.Kind, index, true));
                perKind[stream.Kind] = index + 1;
            }
            if (extras.Chapters is { } ch) { args.Add("-map_chapters"); args.Add(ch.InputIndex.ToString(CultureInfo.InvariantCulture)); }
            if (extras.Metadata is { } md) { args.Add("-map_metadata:g"); args.Add(md.InputIndex.ToString(CultureInfo.InvariantCulture)); }
        }
        args.AddRange(EncoderArgs.StreamMetadata(outputStreams)!);

        if (c.Settings.Bool("faststart") && container is { SupportsFastStart: true })
        {
            args.Add("-movflags"); args.Add("+faststart");
        }

        args.AddRange(extra);
        args.Add(path);
        c.Session.SetSink(path, c.Settings.Bool("overwrite"), args);
    }

    private static void CompileMux(NodeCompileContext c)
    {
        var path = c.Settings.String("path");
        var container = ContainerRules.ForPath(path);
        var extension = ContainerRules.ExtensionOf(path);

        // Expand everything connected to 'streams' into individual output streams, in connection order.
        var items = new List<(EncodedStreamValue Stream, bool UnknownCount)>();
        foreach (var value in c.Inputs("streams"))
        {
            switch (value)
            {
                case EncodedStreamValue s:
                    items.Add((s, false));
                    break;
                case StreamCollectionValue { Members: { } members }:
                    foreach (var m in members) items.Add((m, false));
                    break;
                case StreamCollectionValue { Known: { } known } coll:
                    foreach (var s in known)
                        items.Add((new EncodedStreamValue(new MediaRef($"{coll.InputIndex}:{s.Index}", false), coll.Kind, null, s.CodecName) { Info = s, ContainerDuration = coll.ContainerDuration }, false));
                    break;
                case StreamCollectionValue coll:
                    // File not inspected: map every stream of that kind; how many there are is unknown.
                    items.Add((new EncodedStreamValue(new MediaRef($"{coll.InputIndex}:{coll.Kind.Letter()}", false), coll.Kind, null), true));
                    break;
                default:
                    throw c.Fail("Only streams can be connected to the 'Streams' input of a Mux node.");
            }
        }
        if (items.Count == 0) throw c.Fail("Nothing is connected to the Mux node's 'Streams' input.");

        if (container is not null)
            foreach (var (stream, _) in items.Where(i => i.Stream.Kind == MediaKind.Subtitle))
            {
                var codec = stream.Encoder is null ? stream.KnownCodec : stream.Encoder.Options.FirstOrDefault(kv => kv.Key == "c").Value;
                if (ContainerRules.SubtitleProblem(container, codec) is { } problem)
                    throw c.Fail(problem, "Put a Convert Subtitles node before the Mux and pick a format this file type accepts, or change the output file extension.");
            }

        var maps = new List<string>();
        var encoders = new List<string>();
        var anyCopy = false;
        var perKind = new Dictionary<MediaKind, int>();
        var unknownKinds = new HashSet<MediaKind>();
        var outputStreams = new List<(MediaRef, MediaKind, int, bool)>();

        foreach (var (stream, unknown) in items)
        {
            maps.Add("-map"); maps.Add(stream.Source.AsMapArgument);
            perKind.TryGetValue(stream.Kind, out var index);

            if (stream.Encoder is null) anyCopy = true;
            else
            {
                if (unknownKinds.Contains(stream.Kind))
                    throw c.Fail($"An un-inspected {stream.Kind.Noun()} stream collection comes before an encoded {stream.Kind.Noun()} stream, so the encoded stream's position in the output is unknown.",
                        $"Connect the encoded {stream.Kind.Noun()} stream before the collection, or make the input file available so it can be inspected.");
                encoders.AddRange(EncoderArgs.Emit(EncoderArgs.ForContainer(stream.Encoder, extension), index));
                encoders.AddRange(stream.Encoder.ExtraArguments);
            }

            outputStreams.Add((stream.Source, stream.Kind, index, !unknown && !unknownKinds.Contains(stream.Kind)));
            if (unknown) unknownKinds.Add(stream.Kind);
            perKind[stream.Kind] = index + 1;
        }

        var metadata = EncoderArgs.StreamMetadata(outputStreams)
            ?? throw c.Fail("A stream that goes through a filter is combined with an un-inspected stream collection, so the output position of each stream (needed to keep its language and title) is unknown.",
                "Make the input file available so it can be inspected, or pick individual streams with Select Stream nodes instead of connecting the whole collection.");

        var args = new List<string>(maps);
        if (anyCopy) { args.Add("-c"); args.Add("copy"); }   // base rule; the more specific encoder options below override it
        args.AddRange(encoders);
        args.AddRange(metadata);

        // What is not connected is not carried over. Connect chapters/metadata to keep them.
        // ":g" limits -map_metadata to the file's global tags. Without it, "-map_metadata -1" would
        // also strip every stream's language and title, which are stream-level metadata.
        args.Add("-map_chapters");
        args.Add(c.Input("chapters") is ChaptersValue ch ? ch.InputIndex.ToString(CultureInfo.InvariantCulture) : "-1");
        args.Add("-map_metadata:g");
        args.Add(c.Input("metadata") is MetadataValue md ? md.InputIndex.ToString(CultureInfo.InvariantCulture) : "-1");

        if (c.Settings.Bool("faststart") && container is { SupportsFastStart: true })
        {
            args.Add("-movflags"); args.Add("+faststart");
        }

        args.AddRange(SafeTokens(c, c.Settings.String("extraArgs")));
        args.Add(path);
        c.Session.SetSink(path, c.Settings.Bool("overwrite"), args);
    }
}
