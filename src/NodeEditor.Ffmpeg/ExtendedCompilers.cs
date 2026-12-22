using System.Globalization;
using NodeEditor.Core.Library;
using NodeEditor.Media;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Ffmpeg;

/// <summary>FFmpeg translation of the nodes beyond the basic set: sources, effects, compositing, audio, subtitles, outputs, analysis.</summary>
public static class ExtendedCompilers
{
    private static string N(double v) => StandardCompilers.Num(v);

    public static void Register(CompilerRegistry r)
    {
        // sources
        r.Register(ImageInput, CompileImageInput);
        r.Register(ColorSource, c => Source(c, $"color=c={FilterText.Escape(c.Settings.String("color"))}:s={c.Settings.Int("width")}x{c.Settings.Int("height")}:r={N(c.Settings.Double("fps"))}:d={N(c.Settings.Double("duration"))}", true));
        r.Register(TestPattern, c => Source(c, $"{c.Settings.String("pattern")}=s={c.Settings.Int("width")}x{c.Settings.Int("height")}:r={N(c.Settings.Double("fps"))}:d={N(c.Settings.Double("duration"))}", true));
        r.Register(SilenceSource, c => Source(c, $"anullsrc=r={c.Settings.Int("sampleRate")}:cl={c.Settings.String("layout")}:d={N(c.Settings.Double("duration"))}", false));
        r.Register(ToneSource, c => Source(c, $"sine=frequency={N(c.Settings.Double("frequency"))}:duration={N(c.Settings.Double("duration"))}:sample_rate={c.Settings.Int("sampleRate")}", false));
        r.Register(SubtitleInput, CompileSubtitleInput);

        // bridges
        r.Register(ClipVideo, CompileClipVideo);
        r.Register(ClipAudio, CompileClipAudio);
        r.Register(ClipCompose, CompileCompose);
        r.Register(ClipReplaceAudio, CompileReplaceAudio);
        r.Register(ClipSpeed, CompileSpeed);
        r.Register(ClipTransition, CompileTransition);

        // video
        Vfx(r, VideoCrop, (c, f) =>
        {
            int w = c.Settings.Int("width"), h = c.Settings.Int("height"), x = c.Settings.Int("x"), y = c.Settings.Int("y");
            if (w <= 0 || h <= 0) throw c.Fail("The crop width and height must be larger than 0.");
            if (f.Width is { } pw && f.Height is { } ph && (x < 0 || y < 0 || x + w > pw || y + h > ph))
                throw c.Fail($"The crop area ({w}\u00d7{h} starting at {x},{y}) does not fit inside the picture ({pw}\u00d7{ph}).",
                    "Make the width and height smaller, or move the crop's left and top edges.");
            return ($"crop={w}:{h}:{x}:{y}", f with { Width = w, Height = h });
        });
        Vfx(r, VideoTransform, (c, f) => c.Settings.String("mode") switch
        {
            "cw90" => ("transpose=1", Swap(f)),
            "ccw90" => ("transpose=2", Swap(f)),
            "r180" => ("hflip,vflip", f),
            "hflip" => ("hflip", f),
            "vflip" => ("vflip", f),
            var m => throw c.Fail($"Unknown rotate/flip operation '{m}'."),
        });
        Vfx(r, VideoRotate, (c, f) =>
        {
            var rad = N(c.Settings.Double("angle") * Math.PI / 180);
            return ($"rotate=a={rad}:ow=rotw({rad}):oh=roth({rad}):c={FilterText.Escape(c.Settings.String("fill"))},crop=trunc(iw/2)*2:trunc(ih/2)*2", f with { Width = null, Height = null });
        });
        Vfx(r, VideoFps, (c, f) => ($"fps={N(c.Settings.Double("fps"))}", f with { Fps = c.Settings.Double("fps"), FpsText = N(c.Settings.Double("fps")) }));
        Vfx(r, VideoFade, (c, f) => ($"fade=t={c.Settings.String("direction")}:st={N(Secs(c, "start"))}:d={N(c.Settings.Double("duration"))}:color={FilterText.Escape(c.Settings.String("color"))}", f));
        Vfx(r, VideoFit, (c, f) =>
        {
            int w = c.Settings.Int("width"), h = c.Settings.Int("height");
            return ($"scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:color={FilterText.Escape(c.Settings.String("color"))},setsar=1",
                f with { Width = w, Height = h, SampleAspectRatio = "1:1" });
        });
        Vfx(r, VideoBlur, (c, f) => ($"gblur=sigma={N(c.Settings.Double("strength"))}", f));
        Vfx(r, VideoSharpen, (c, f) => ($"unsharp=luma_msize_x=5:luma_msize_y=5:luma_amount={N(c.Settings.Double("amount"))}", f));
        Vfx(r, VideoColor, (c, f) => ($"eq=brightness={N(c.Settings.Double("brightness"))}:contrast={N(c.Settings.Double("contrast"))}:saturation={N(c.Settings.Double("saturation"))}:gamma={N(c.Settings.Double("gamma"))}", f));
        Vfx(r, VideoHue, (c, f) => ($"hue=h={N(c.Settings.Double("degrees"))}", f));
        Vfx(r, VideoGrayscale, (c, f) => ("hue=s=0", f));
        Vfx(r, VideoDenoise, (c, f) => (c.Settings.String("strength") switch { "light" => "hqdn3d=2:1:2:3", "strong" => "hqdn3d=8:6:12:9", _ => "hqdn3d=4:3:6:4.5" }, f));
        Vfx(r, VideoDeinterlace, (c, f) => ($"yadif=mode={(c.Settings.String("mode") == "field" ? 1 : 0)}",
            c.Settings.String("mode") == "field" && f.Fps is { } fp ? f with { Fps = fp * 2, FpsText = N(fp * 2) } : f));
        Vfx(r, VideoDelay, (c, f) =>
        {
            var s = c.Settings.Double("seconds");
            var fill = c.Settings.String("fill") == "black" ? ":start_mode=add:color=black" : ":start_mode=clone";
            return ($"tpad=start_duration={N(s)}{fill}", f with { Duration = f.Duration + s });
        });
        Vfx(r, VideoCustom, (c, f) => (c.Settings.String("filter").Trim(), f with { Width = null, Height = null }));
        r.Register(VideoOverlay, CompileOverlay);
        r.Register(VideoBlend, CompileBlend);
        r.Register(VideoMask, CompileMask);
        Vfx(r, VideoText, (c, f) => (DrawText(c), f));

        // audio
        Afx(r, AudioFade, (c, f) => ($"afade=t={c.Settings.String("direction")}:st={N(Secs(c, "start"))}:d={N(c.Settings.Double("duration"))}", f));
        Afx(r, AudioDelay, (c, f) => ($"adelay=delays={N(c.Settings.Double("milliseconds"))}:all=1", f with { Duration = f.Duration + c.Settings.Double("milliseconds") / 1000 }));
        Afx(r, AudioTrim, (c, f) =>
        {
            var parts = new List<string>();
            var start = Secs(c, "start");
            if (start > 0) parts.Add($"start={N(start)}");
            double? end = TimeSpec.TryParseSeconds(c.Settings.OptionalString("end"), out var e) ? e : null;
            if (end is not null) parts.Add($"end={N(end.Value)}");
            return (parts.Count == 0 ? "anull" : $"atrim={string.Join(':', parts)},asetpts=PTS-STARTPTS", f with { Duration = end is null ? f.Duration - start : end - start });
        });
        r.Register(AudioMix, CompileMix);
        r.Register(AudioJoin, CompileAudioJoin);
        Afx(r, AudioChannels, (c, f) => c.Settings.String("mode") switch
        {
            "mono" => ("aformat=channel_layouts=mono", f with { Channels = 1 }),
            "stereo" => ("aformat=channel_layouts=stereo", f with { Channels = 2 }),
            "swap" => ("pan=stereo|c0=c1|c1=c0", f with { Channels = 2 }),
            "left" => ("pan=stereo|c0=c0|c1=c0", f with { Channels = 2 }),
            "right" => ("pan=stereo|c0=c1|c1=c1", f with { Channels = 2 }),
            var m => throw c.Fail($"Unknown channel operation '{m}'."),
        });
        Afx(r, AudioNormalize, (c, f) => ($"loudnorm=I={N(c.Settings.Double("target"))}:TP={N(c.Settings.Double("peak"))}:LRA={N(c.Settings.Double("range"))},aresample={f.SampleRate ?? 48000}", f));
        Afx(r, AudioFrequency, (c, f) => ($"{c.Settings.String("type")}=f={N(c.Settings.Double("frequency"))}", f));
        Afx(r, AudioCustom, (c, f) => (c.Settings.String("filter").Trim(), f));

        // subtitles
        r.Register(SubtitleBurn, CompileBurn);
        r.Register(SubtitleExtract, CompileExtractSubtitles);
        r.Register(EncodeSubtitle, CompileConvertSubtitles);
        r.Register(SubtitleOffset, CompileSubtitleOffset);

        // outputs
        r.Register(OutputImage, CompileImageOutput);
        r.Register(OutputAudio, CompileAudioOutput);
        r.Register(OutputGif, CompileGif);
        r.Register(OutputStream, CompileStreamOut);
        r.Register(OutputHls, CompileHls);

        // analysis
        Analysis(r, AnalyzeVolume, "volume", true, c => "volumedetect");
        Analysis(r, AnalyzeLoudness, "loudness", true, c => "ebur128=peak=true");
        Analysis(r, AnalyzeSilence, "silence", true, c => $"silencedetect=noise={N(c.Settings.Double("noise"))}dB:d={N(c.Settings.Double("minimum"))}");
        Analysis(r, AnalyzeCrop, "crop", false, c => $"cropdetect=limit={c.Settings.Int("limit")}:round=2");
        Analysis(r, AnalyzeScenes, "scenes", false, c => $"select='gt(scene,{N(c.Settings.Double("threshold"))})',showinfo");
        Analysis(r, AnalyzeBlack, "black", false, c => $"blackdetect=d={N(c.Settings.Double("minimum"))}:pix_th=0.10");
    }

    // ============================================================ helpers

    private static double Secs(NodeCompileContext c, string id) =>
        TimeSpec.TryParseSeconds(c.Settings.OptionalString(id) ?? "0", out var s) ? s : 0;

    private static ClipFormat Swap(ClipFormat f) => f with { Width = f.Height, Height = f.Width };

    private static ClipFormat Blank() => new(null, null, null, null, null, null, null);

    private static void Vfx(CompilerRegistry r, string id, Func<NodeCompileContext, ClipFormat, (string Filter, ClipFormat Format)> build) =>
        r.Register(id, c =>
        {
            var frames = c.Require<DecodedValue>("frames");
            var (filter, format) = build(c, frames.Format ?? Blank());
            var label = c.Session.NewLabel("v");
            c.Session.AddFilter($"{frames.Ref.AsFilterInput}{filter}[{label}]");
            c.SetOutput("frames", new DecodedValue(frames.Ref.Derive(label), MediaKind.Video, format));
        });

    private static void Afx(CompilerRegistry r, string id, Func<NodeCompileContext, ClipFormat, (string Filter, ClipFormat Format)> build) =>
        r.Register(id, c =>
        {
            var samples = c.Require<DecodedValue>("samples");
            var (filter, format) = build(c, samples.Format ?? Blank());
            var label = c.Session.NewLabel("a");
            c.Session.AddFilter($"{samples.Ref.AsFilterInput}{filter}[{label}]");
            c.SetOutput("samples", new DecodedValue(samples.Ref.Derive(label), MediaKind.Audio, format));
        });

    private static void Source(NodeCompileContext c, string filter, bool video)
    {
        var label = c.Session.NewLabel(video ? "v" : "a");
        c.Session.AddFilter($"{filter}[{label}]");
        var duration = c.Settings.Double("duration");
        var format = video
            ? new ClipFormat(c.Settings.Int("width"), c.Settings.Int("height"), c.Settings.Double("fps"), N(c.Settings.Double("fps")), "1:1", null, null, duration)
            : new ClipFormat(null, null, null, null, null, c.Settings.Int("sampleRate"), c.Settings.String("layout") == "mono" ? 1 : 2, duration);
        c.SetOutput(video ? "frames" : "samples", new DecodedValue(new MediaRef(label, true), video ? MediaKind.Video : MediaKind.Audio, format));
    }

    // ============================================================ sources

    private static void CompileImageInput(NodeCompileContext c)
    {
        var path = c.Settings.String("path");
        var fps = c.Settings.Double("fps");
        var duration = c.Settings.Double("duration");
        var index = c.Session.RegisterInput(path, new[] { "-loop", "1", "-framerate", N(fps), "-t", N(duration) });
        var info = c.Probe(path);
        var v = info?.PrimaryVideo;
        var w = v?.Width; var h = v?.Height;      // unknown without the file: never guessed
        c.SetOutput("clip", new ClipValue(new MediaRef($"{index}:v:0", false), null,
            new ClipFormat(w, h, fps, N(fps), "1:1", null, null, duration)));
    }

    private static void CompileSubtitleInput(NodeCompileContext c)
    {
        var path = c.Settings.String("path");
        var index = c.Session.RegisterInput(path);
        var info = c.Probe(path);
        c.SetOutput("subtitle", new StreamCollectionValue(index, MediaKind.Subtitle, info?.OfKind(MediaKind.Subtitle).ToList()));
        StandardCompilers.EmitStreamSockets(c, index, info);
    }

    // ============================================================ bridges

    private static void CompileClipVideo(NodeCompileContext c)
    {
        var clip = c.Require<ClipValue>("clip");
        if (clip.Video is null) throw c.Fail("This clip has no video.", "Connect a clip that contains a picture, or use Clip Audio Samples for its sound.");
        c.SetOutput("frames", new DecodedValue(clip.Video, MediaKind.Video, clip.Format));
    }

    private static void CompileClipAudio(NodeCompileContext c)
    {
        var clip = c.Require<ClipValue>("clip");
        if (clip.Audio is null) throw c.Fail("This clip has no audio.", "Connect a clip that has sound, or generate some with a Silence or Tone node.");
        c.SetOutput("samples", new DecodedValue(clip.Audio, MediaKind.Audio, clip.Format));
    }

    private static void CompileCompose(NodeCompileContext c)
    {
        var frames = c.Input("frames") as DecodedValue;
        var samples = c.Input("samples") as DecodedValue;
        if (frames is null && samples is null) throw c.Fail("Nothing is connected to this node.", "Connect video frames, audio samples or both.");
        var vf = frames?.Format; var af = samples?.Format;
        var format = new ClipFormat(vf?.Width, vf?.Height, vf?.Fps, vf?.FpsText, vf?.SampleAspectRatio ?? (frames is null ? null : "1:1"),
            af?.SampleRate, af?.Channels, vf?.Duration ?? af?.Duration);
        c.SetOutput("clip", new ClipValue(frames?.Ref, samples?.Ref, format));
    }

    private static void CompileReplaceAudio(NodeCompileContext c)
    {
        var clip = c.Require<ClipValue>("clip");
        var samples = c.Require<DecodedValue>("samples");
        if (clip.Video is null) throw c.Fail("The clip has no video, so there is no picture to keep.", "Use the new audio on its own with Export Audio.");
        var audio = samples.Ref;
        // Sound and picture rarely have the same length. Unless told otherwise the sound is made exactly as long as the
        // picture: cut where the picture ends, or padded with silence. This needs the picture's length, so it is skipped when unknown.
        if (c.Settings.String("fit") == "picture" && clip.Format.Duration is { } length && length > 0)
        {
            var known = samples.Format?.Duration;
            var chain = new List<string>();
            if (known is null || known < length - 0.001) chain.Add($"apad=whole_dur={N(length)}");
            if (known is null || known > length + 0.001) chain.Add($"atrim=end={N(length)}");
            if (chain.Count > 0)
            {
                var label = c.Session.NewLabel("a");
                c.Session.AddFilter($"{audio.AsFilterInput}{string.Join(',', chain)}[{label}]");
                audio = audio.Derive(label);
            }
        }
        c.SetOutput("clip", new ClipValue(clip.Video, audio,
            clip.Format with { SampleRate = samples.Format?.SampleRate, Channels = samples.Format?.Channels }));
    }

    private static void CompileSpeed(NodeCompileContext c)
    {
        var clip = c.Require<ClipValue>("clip");
        var factor = c.Settings.Double("factor");
        MediaRef? video = clip.Video, audio = clip.Audio;
        if (video is not null)
        {
            var label = c.Session.NewLabel("v");
            var fps = clip.Format.FpsText is { } ft ? $",fps={ft}" : "";
            c.Session.AddFilter($"{video.AsFilterInput}setpts=PTS/{N(factor)}{fps}[{label}]");
            video = video.Derive(label);
        }
        if (audio is not null)
        {
            var chain = new List<string>();
            var rest = factor;
            while (rest > 2) { chain.Add("atempo=2"); rest /= 2; }
            while (rest < 0.5) { chain.Add("atempo=0.5"); rest /= 0.5; }
            chain.Add($"atempo={N(rest)}");
            var label = c.Session.NewLabel("a");
            c.Session.AddFilter($"{audio.AsFilterInput}{string.Join(',', chain)}[{label}]");
            audio = audio.Derive(label);
        }
        c.SetOutput("clip", new ClipValue(video, audio, clip.Format with { Duration = clip.Format.Duration / factor }));
    }

    private static MediaRef NormalizeVideo(NodeCompileContext c, MediaRef v, string w, string h, string fps)
    {
        var label = c.Session.NewLabel("v");
        c.Session.AddFilter($"{v.AsFilterInput}scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fps},format=yuv420p[{label}]");
        return v.Derive(label);
    }

    private static MediaRef NormalizeAudio(NodeCompileContext c, MediaRef a, int rate, string layout)
    {
        var label = c.Session.NewLabel("a");
        c.Session.AddFilter($"{a.AsFilterInput}aformat=sample_fmts=fltp:sample_rates={rate}:channel_layouts={layout}[{label}]");
        return a.Derive(label);
    }

    private static void CompileTransition(NodeCompileContext c)
    {
        var a = c.Require<ClipValue>("first");
        var b = c.Require<ClipValue>("second");
        if (a.Video is null || b.Video is null)
            throw c.Fail("A transition needs video in both clips.", "Use Audio Fade or Audio Mix to blend sound-only clips.");
        if ((a.Audio is null) != (b.Audio is null))
            throw c.Fail("One clip has sound and the other does not, so the sound cannot be cross-faded.",
                "Give the silent clip an audio track (Silence node, then Replace Audio), or remove the sound from both.");

        var duration = c.Settings.Double("duration");
        double? offset = TimeSpec.TryParseSeconds(c.Settings.OptionalString("offset"), out var o) ? o : null;
        offset ??= a.Format.Duration is { } ad ? ad - duration : null;
        string offsetText;
        if (offset is null)
        {
            // Not inspected (Developer mode): leave a clearly named placeholder in the code for the pipeline to fill in.
            offsetText = $"<FIRST_CLIP_SECONDS-{N(duration)}>";
            c.Warn("TRANSITION_OFFSET_PLACEHOLDER", "The first clip's length is not known here, so the start of the transition is written as a placeholder in the code.",
                $"Replace {offsetText} with the first clip's length minus the transition length, or enter 'Starts at' on the Transition node.");
        }
        else offsetText = N(offset.Value);
        if (offset < 0)
            throw c.Fail($"The transition ({N(duration)}s) is longer than the first clip ({N(a.Format.Duration ?? 0)}s).", "Shorten the transition or start it later.");
        if (b.Format.Duration is { } bd && duration > bd)
            throw c.Fail($"The transition ({N(duration)}s) is longer than the second clip ({N(bd)}s).", "Shorten the transition.");

        var wSetting = c.Settings.Int("width"); var hSetting = c.Settings.Int("height"); var fpsSetting = c.Settings.Double("fps");
        var wOpt = wSetting > 0 ? wSetting : a.Format.Width;
        var hOpt = hSetting > 0 ? hSetting : a.Format.Height;
        var fpsTextOpt = fpsSetting > 0 ? N(fpsSetting) : a.Format.FpsText;
        // Nothing is invented for a file that was not inspected: the code gets named placeholders for the pipeline to fill in.
        var wText = wOpt?.ToString() ?? "<WIDTH>"; var hText = hOpt?.ToString() ?? "<HEIGHT>"; var fpsText = fpsTextOpt ?? "<FPS>";
        if (wOpt is null || hOpt is null || fpsTextOpt is null)
            c.Warn("TRANSITION_TARGET_PLACEHOLDER", "The clips' size or frame rate is not known here, so the code contains <WIDTH>, <HEIGHT> and <FPS> placeholders.",
                "Replace them with the format your pipeline uses, or set the width, height and frame rate on this node (Advanced).");
        var va = NormalizeVideo(c, a.Video, wText, hText, fpsText);
        var vb = NormalizeVideo(c, b.Video, wText, hText, fpsText);
        var outV = a.Video.Derive(c.Session.NewLabel("v"));
        c.Session.AddFilter($"{va.AsFilterInput}{vb.AsFilterInput}xfade=transition={c.Settings.String("transition")}:duration={N(duration)}:offset={offsetText}[{outV.Pad}]");

        MediaRef? outA = null;
        if (a.Audio is not null && b.Audio is not null)
        {
            var rate = a.Format.SampleRate ?? 48000;
            var layout = a.Format.Channels == 1 ? "mono" : "stereo";
            var aa = NormalizeAudio(c, a.Audio, rate, layout);
            var ab = NormalizeAudio(c, b.Audio, rate, layout);
            outA = a.Audio.Derive(c.Session.NewLabel("a"));
            c.Session.AddFilter($"{aa.AsFilterInput}{ab.AsFilterInput}acrossfade=d={N(duration)}[{outA.Pad}]");
        }

        double? total = a.Format.Duration is { } d1 && b.Format.Duration is { } d2 ? d1 + d2 - duration : null;
        c.SetOutput("clip", new ClipValue(outV, outA, new ClipFormat(wOpt, hOpt, fpsSetting > 0 ? fpsSetting : a.Format.Fps, fpsTextOpt, "1:1",
            outA is null ? null : a.Format.SampleRate ?? 48000, outA is null ? null : (a.Format.Channels == 1 ? 1 : 2), total)));
    }

    // ============================================================ compositing

    private static void CompileOverlay(NodeCompileContext c)
    {
        var baseV = c.Require<DecodedValue>("base");
        var over = c.Require<DecodedValue>("overlay");

        var pre = new List<string>();
        var scaleWidth = c.Settings.Int("scaleWidth");
        if (scaleWidth > 0) pre.Add($"scale={scaleWidth}:-2");
        var opacity = c.Settings.Double("opacity");
        if (opacity < 1) pre.Add($"format=rgba,colorchannelmixer=aa={N(opacity)}");
        var start = Secs(c, "start");
        double? end = TimeSpec.TryParseSeconds(c.Settings.OptionalString("end"), out var e) ? e : null;
        if (start > 0) pre.Add($"setpts=PTS-STARTPTS+{N(start)}/TB");

        var overRef = over.Ref;
        if (pre.Count > 0)
        {
            var label = c.Session.NewLabel("v");
            c.Session.AddFilter($"{over.Ref.AsFilterInput}{string.Join(',', pre)}[{label}]");
            overRef = over.Ref.Derive(label);
        }

        var m = c.Settings.Int("margin").ToString(CultureInfo.InvariantCulture);
        var (x, y) = c.Settings.String("position") switch
        {
            "topleft" => (m, m),
            "top" => ("(W-w)/2", m),
            "topright" => ($"W-w-{m}", m),
            "left" => (m, "(H-h)/2"),
            "center" => ("(W-w)/2", "(H-h)/2"),
            "right" => ($"W-w-{m}", "(H-h)/2"),
            "bottomleft" => (m, $"H-h-{m}"),
            "bottom" => ("(W-w)/2", $"H-h-{m}"),
            "bottomright" => ($"W-w-{m}", $"H-h-{m}"),
            _ => (c.Settings.String("x"), c.Settings.String("y")),
        };

        string? enable = null;
        if (start > 0 && end is not null) enable = $"between(t,{N(start)},{N(end.Value)})";
        else if (start > 0) enable = $"gte(t,{N(start)})";
        else if (end is not null) enable = $"lte(t,{N(end.Value)})";

        var outLabel = c.Session.NewLabel("v");
        c.Session.AddFilter($"{baseV.Ref.AsFilterInput}{overRef.AsFilterInput}overlay=x={FilterText.Escape(x)}:y={FilterText.Escape(y)}:eof_action=pass" +
                            (enable is null ? "" : $":enable={FilterText.Expression(enable)}") + $"[{outLabel}]");
        c.SetOutput("frames", new DecodedValue(baseV.Ref.Derive(outLabel), MediaKind.Video, baseV.Format));
    }

    /// <summary>
    /// Makes <paramref name="subject"/> the same size as <paramref name="reference"/>. When both sizes are known a plain
    /// scale is enough; when the reference's size is not known (Developer mode) FFmpeg itself is told to use the
    /// reference's size with scale2ref, so the graph works for any two files. Returns the references to use afterwards.
    /// </summary>
    private static (MediaRef Subject, MediaRef Reference) MatchSize(NodeCompileContext c, DecodedValue reference, DecodedValue subject)
    {
        if (reference.Format?.Width is { } w && reference.Format.Height is { } h)
        {
            if (subject.Format?.Width == w && subject.Format?.Height == h) return (subject.Ref, reference.Ref);
            var l = c.Session.NewLabel("v");
            c.Session.AddFilter($"{subject.Ref.AsFilterInput}scale={w}:{h}[{l}]");
            return (subject.Ref.Derive(l), reference.Ref);
        }
        var scaled = c.Session.NewLabel("v");
        var kept = c.Session.NewLabel("v");
        c.Session.AddFilter($"{subject.Ref.AsFilterInput}{reference.Ref.AsFilterInput}scale2ref[{scaled}][{kept}]");
        return (subject.Ref.Derive(scaled), reference.Ref.Derive(kept));
    }

    private static void CompileBlend(NodeCompileContext c)
    {
        var bottom = c.Require<DecodedValue>("bottom");
        var top = c.Require<DecodedValue>("top");
        var (topRef, bottomRef) = MatchSize(c, bottom, top);
        var label = c.Session.NewLabel("v");
        c.Session.AddFilter($"{bottomRef.AsFilterInput}{topRef.AsFilterInput}blend=all_mode={c.Settings.String("mode")}:all_opacity={N(c.Settings.Double("opacity"))}[{label}]");
        c.SetOutput("frames", new DecodedValue(bottom.Ref.Derive(label), MediaKind.Video, bottom.Format));
    }

    private static void CompileMask(NodeCompileContext c)
    {
        var frames = c.Require<DecodedValue>("frames");
        var mask = c.Require<DecodedValue>("mask");
        var (sized, framesRef) = MatchSize(c, frames, mask);
        var maskFilters = new List<string> { "format=gray" };
        if (c.Settings.Bool("invert")) maskFilters.Add("negate");
        var m = c.Session.NewLabel("v");
        c.Session.AddFilter($"{sized.AsFilterInput}{string.Join(',', maskFilters)}[{m}]");
        var maskRef = sized.Derive(m);
        var f = c.Session.NewLabel("v");
        c.Session.AddFilter($"{framesRef.AsFilterInput}format=rgba[{f}]");
        var o = c.Session.NewLabel("v");
        c.Session.AddFilter($"[{f}]{maskRef.AsFilterInput}alphamerge[{o}]");
        c.SetOutput("frames", new DecodedValue(frames.Ref.Derive(o), MediaKind.Video, frames.Format));
    }

    private static string DrawText(NodeCompileContext c)
    {
        var parts = new List<string>
        {
            $"text={FilterText.Escape(c.Settings.String("text"))}",
            "expansion=none",
            $"fontsize={c.Settings.Int("fontSize")}",
            $"fontcolor={FilterText.Escape(c.Settings.String("color"))}",
            $"x={FilterText.Escape(c.Settings.String("x"))}",
            $"y={FilterText.Escape(c.Settings.String("y"))}",
        };
        if (c.Settings.OptionalString("fontFile") is { } font) parts.Add($"fontfile={FilterText.Path(font)}");
        if (c.Settings.Bool("box")) { parts.Add("box=1"); parts.Add($"boxcolor={FilterText.Escape(c.Settings.String("boxColor"))}"); parts.Add("boxborderw=12"); }
        var start = Secs(c, "start");
        double? end = TimeSpec.TryParseSeconds(c.Settings.OptionalString("end"), out var e) ? e : null;
        string? enable = start > 0 && end is not null ? $"between(t,{N(start)},{N(end.Value)})"
            : start > 0 ? $"gte(t,{N(start)})" : end is not null ? $"lte(t,{N(end.Value)})" : null;
        if (enable is not null) parts.Add($"enable={FilterText.Expression(enable)}");
        return "drawtext=" + string.Join(':', parts);
    }

    // ============================================================ audio

    private static void CompileMix(NodeCompileContext c)
    {
        var n = c.Settings.Int("inputCount");
        var inputs = Enumerable.Range(1, n).Select(i => c.Require<DecodedValue>($"samples{i}")).ToList();
        var opts = new List<string> { $"inputs={n}", $"duration={c.Settings.String("duration")}" };
        if (c.Settings.OptionalString("weights") is { } w) opts.Add($"weights='{string.Join(' ', w.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}'");
        if (!c.Settings.Bool("normalize")) opts.Add("normalize=0");
        var label = c.Session.NewLabel("a");
        c.Session.AddFilter($"{string.Concat(inputs.Select(i => i.Ref.AsFilterInput))}amix={string.Join(':', opts)}[{label}]");

        var durations = inputs.Select(i => i.Format?.Duration).ToList();
        double? total = durations.All(d => d is not null)
            ? c.Settings.String("duration") switch { "shortest" => durations.Min(), "first" => durations[0], _ => durations.Max() }
            : null;
        c.SetOutput("samples", new DecodedValue(inputs[0].Ref.Derive(label), MediaKind.Audio,
            (inputs[0].Format ?? Blank()) with { Duration = total }));
    }

    private static void CompileAudioJoin(NodeCompileContext c)
    {
        var n = c.Settings.Int("inputCount");
        var inputs = Enumerable.Range(1, n).Select(i => c.Require<DecodedValue>($"samples{i}")).ToList();
        var rate = c.Settings.Int("sampleRate");
        var pads = new System.Text.StringBuilder();
        foreach (var i in inputs)
            pads.Append(NormalizeAudio(c, i.Ref, rate, "stereo").AsFilterInput);
        var label = c.Session.NewLabel("a");
        c.Session.AddFilter($"{pads}concat=n={n}:v=0:a=1[{label}]");
        double? total = inputs.All(i => i.Format?.Duration is not null) ? inputs.Sum(i => i.Format!.Duration!.Value) : null;
        c.SetOutput("samples", new DecodedValue(inputs[0].Ref.Derive(label), MediaKind.Audio,
            new ClipFormat(null, null, null, null, null, rate, 2, total)));
    }

    // ============================================================ subtitles

    private static string StyleOf(NodeCompileContext c)
    {
        static string Bgr(string rgb)
        {
            rgb = rgb.TrimStart('#');
            return $"&H{rgb[4..6]}{rgb[2..4]}{rgb[0..2]}&";
        }
        var parts = new List<string>();
        if (c.Settings.OptionalString("fontName") is { } fn) parts.Add($"FontName={fn.Replace(",", " ")}");
        parts.Add($"FontSize={c.Settings.Int("fontSize")}");
        parts.Add($"PrimaryColour={Bgr(c.Settings.String("primaryColor"))}");
        parts.Add($"OutlineColour={Bgr(c.Settings.String("outlineColor"))}");
        parts.Add($"Outline={N(c.Settings.Double("outline"))}");
        parts.Add($"Alignment={c.Settings.String("alignment")}");
        parts.Add($"MarginV={c.Settings.Int("marginV")}");
        return string.Join(',', parts);
    }

    /// <summary>Which input file a stream specifier points into, and the subtitle track's position among that file's subtitle tracks.</summary>
    private static (int Input, string Path, int Ordinal, StreamInfo? Info) ResolveSubtitle(NodeCompileContext c, EncodedStreamValue s)
    {
        var pad = s.Source.Pad;
        var colon = pad.IndexOf(':');
        if (colon < 0 || !int.TryParse(pad[..colon], out var input))
            throw c.Fail("This subtitle stream cannot be traced back to its file.");
        var path = c.Session.InputPaths[input];
        var rest = pad[(colon + 1)..];
        var subs = c.Probe(path)?.OfKind(MediaKind.Subtitle).ToList();

        if (int.TryParse(rest, out var abs))
        {
            var ordinal = subs?.FindIndex(x => x.Index == abs) ?? -1;
            if (ordinal < 0) throw c.Fail("The position of this subtitle track among the file's subtitle tracks is not known.",
                "Make the input file available so it can be inspected, or select the track by track number.");
            return (input, path, ordinal, subs![ordinal]);
        }
        if (rest.StartsWith("s:", StringComparison.Ordinal) && int.TryParse(rest[2..], out var ord))
            return (input, path, ord, subs is not null && ord < subs.Count ? subs[ord] : null);
        throw c.Fail("Burning subtitles needs to know the track's position, which a language or title selection does not give when the file is not inspected.",
            "Select the subtitle track by track number, or make the input file available so it can be inspected.");
    }

    private static readonly HashSet<string> ImageSubtitleCodecs = new(StringComparer.OrdinalIgnoreCase)
    { "dvd_subtitle", "hdmv_pgs_subtitle", "dvb_subtitle", "xsub", "dvb_teletext" };

    private static void CompileBurn(NodeCompileContext c)
    {
        var frames = c.Require<DecodedValue>("frames");
        var sub = c.Require<EncodedStreamValue>("subtitle");
        var (input, path, ordinal, info) = ResolveSubtitle(c, sub);
        var label = c.Session.NewLabel("v");

        if (info?.CodecName is { } codec && ImageSubtitleCodecs.Contains(codec))
        {
            c.Session.AddFilter($"{frames.Ref.AsFilterInput}[{sub.Source.Pad}]overlay=eof_action=pass[{label}]");
        }
        else
        {
            var style = c.Settings.Bool("overrideStyle") ? $":force_style={FilterText.Escape(StyleOf(c))}" : "";
            c.Session.AddFilter($"{frames.Ref.AsFilterInput}subtitles=filename={FilterText.Path(path)}:si={ordinal}{style}[{label}]");
        }
        c.SetOutput("frames", new DecodedValue(frames.Ref.Derive(label), MediaKind.Video, frames.Format));
    }

    private static void CompileExtractSubtitles(NodeCompileContext c)
    {
        var s = c.Require<EncodedStreamValue>("subtitle");
        var path = c.Settings.String("path");
        var codec = ContainerRules.ExtensionOf(path) switch { "ass" or "ssa" => "ass", "vtt" => "webvtt", _ => "srt" };
        c.Session.SetSink(path, c.Settings.Bool("overwrite"),
            new[] { "-map", s.Source.AsMapArgument, "-c:s", codec, path });
    }

    private static void CompileConvertSubtitles(NodeCompileContext c)
    {
        var s = c.Require<EncodedStreamValue>("stream");
        var codec = c.Settings.String("codec");
        c.SetOutput("stream", new EncodedStreamValue(s.Source, MediaKind.Subtitle,
            codec == "copy" ? null : new EncoderSpec(MediaKind.Subtitle, new[] { new KeyValuePair<string, string>("c", codec) }, Array.Empty<string>()),
            codec == "copy" ? s.KnownCodec : null));
    }

    private static void CompileSubtitleOffset(NodeCompileContext c)
    {
        var s = c.Require<EncodedStreamValue>("stream");
        var seconds = c.Settings.Double("seconds");
        if (Math.Abs(seconds) < 1e-9) { c.SetOutput("stream", s); return; }
        var pad = s.Source.Pad;
        var colon = pad.IndexOf(':');
        if (s.Source.IsFilterOutput || colon < 0 || !int.TryParse(pad[..colon], out var input))
            throw c.Fail("The timing of this subtitle stream cannot be shifted.");
        var options = c.Session.InputOptions[input].Concat(new[] { "-itsoffset", N(seconds) }).ToList();
        var shifted = c.Session.RegisterInput(c.Session.InputPaths[input], options);
        c.SetOutput("stream", new EncodedStreamValue(new MediaRef($"{shifted}:{pad[(colon + 1)..]}", false), MediaKind.Subtitle, s.Encoder, s.KnownCodec));
    }

    // ============================================================ outputs

    private static void CompileImageOutput(NodeCompileContext c)
    {
        var frames = c.Require<DecodedValue>("frames");
        var path = c.Settings.String("path");
        var src = frames.Ref;
        var args = new List<string>();
        if (c.Settings.String("mode") == "interval")
        {
            var l = c.Session.NewLabel("v");
            // A picture at 0 s, then one every N seconds. (The fps filter would give nothing for a clip shorter than N seconds.)
            c.Session.AddFilter($"{src.AsFilterInput}select={FilterText.Expression($"isnan(prev_selected_t)+gte(t-prev_selected_t,{N(c.Settings.Double("interval"))})")}[{l}]");
            src = src.Derive(l);
            args.AddRange(new[] { "-fps_mode", "vfr" });
        }
        else
        {
            var t = Secs(c, "time");
            if (t > 0)
            {
                var l = c.Session.NewLabel("v");
                c.Session.AddFilter($"{src.AsFilterInput}trim=start={N(t)},setpts=PTS-STARTPTS[{l}]");
                src = src.Derive(l);
            }
            args.AddRange(new[] { "-frames:v", "1", "-update", "1" });
        }
        var ext = ContainerRules.ExtensionOf(path);
        var mapped = new List<string> { "-map", src.AsMapArgument };
        mapped.AddRange(args);
        if (ext is "jpg" or "jpeg") { mapped.Add("-q:v"); mapped.Add(c.Settings.Int("quality").ToString(CultureInfo.InvariantCulture)); }
        mapped.Add(path);
        c.Session.SetSink(path, c.Settings.Bool("overwrite"), mapped);
    }

    private static void CompileAudioOutput(NodeCompileContext c)
    {
        var samples = c.Require<DecodedValue>("samples");
        var path = c.Settings.String("path");
        var spec = EncoderArgs.Audio(c.Settings.String("codec"), c.Settings.OptionalString("bitrate"), Array.Empty<string>());
        var args = new List<string> { "-map", samples.Ref.AsMapArgument };
        args.AddRange(EncoderArgs.Emit(spec, 0));
        args.Add("-vn");
        args.Add(path);
        c.Session.SetSink(path, c.Settings.Bool("overwrite"), args);
    }

    private static void CompileGif(NodeCompileContext c)
    {
        var frames = c.Require<DecodedValue>("frames");
        var path = c.Settings.String("path");
        var s0 = c.Session.NewLabel("v"); var s1 = c.Session.NewLabel("v"); var pal = c.Session.NewLabel("v"); var o = c.Session.NewLabel("v");
        c.Session.AddFilter($"{frames.Ref.AsFilterInput}fps={N(c.Settings.Double("fps"))},scale={c.Settings.Int("width")}:-1:flags=lanczos,split[{s0}][{s1}]");
        c.Session.AddFilter($"[{s0}]palettegen[{pal}]");
        c.Session.AddFilter($"[{s1}][{pal}]paletteuse[{o}]");
        c.Session.SetSink(path, c.Settings.Bool("overwrite"),
            new[] { "-map", $"[{o}]", "-loop", c.Settings.Bool("loop") ? "0" : "-1", path });
    }

    /// <summary>
    /// A key frame every N seconds. With a known frame rate that is a group-of-pictures length (-g); without one nothing is guessed:
    /// FFmpeg is asked to force a key frame on a time schedule instead, which needs no frame rate.
    /// </summary>
    private static string[] KeyframeArguments(ClipValue clip, int seconds) =>
        clip.Format.Fps is { } fps
            ? new[] { "-g", Math.Max(1, (int)Math.Round(fps * seconds)).ToString(CultureInfo.InvariantCulture) }
            : new[] { "-force_key_frames", $"expr:gte(t,n_forced*{seconds.ToString(CultureInfo.InvariantCulture)})" };

    private static void CompileStreamOut(NodeCompileContext c)
    {
        var clip = c.Require<ClipValue>("clip");
        var url = c.Settings.String("url");
        var scheme = ExtendedNodes.StreamScheme(url) ?? throw c.Fail("The stream address has no supported protocol.");
        var kbps = c.Settings.Double("videoBitrate");
        var keyframes = KeyframeArguments(clip, c.Settings.Int("keyframeSeconds"));

        var args = new List<string>();
        if (clip.Video is not null) { args.Add("-map"); args.Add(clip.Video.AsMapArgument); }
        if (clip.Audio is not null) { args.Add("-map"); args.Add(clip.Audio.AsMapArgument); }
        if (clip.Video is not null)
            args.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-tune", "zerolatency", "-pix_fmt", "yuv420p",
                "-b:v", $"{N(kbps)}k", "-maxrate", $"{N(kbps)}k", "-bufsize", $"{N(kbps * 2)}k" }.Concat(keyframes));
        if (clip.Audio is not null)
            args.AddRange(new[] { "-c:a", "aac", "-b:a", c.Settings.String("audioBitrate"), "-ar", "44100" });
        args.AddRange(SafeTokens(c, c.Settings.String("extraArgs")));
        args.Add("-f");
        args.Add(scheme switch { "rtmp" or "rtmps" => "flv", "rtp" => "rtp_mpegts", "rtsp" => "rtsp", _ => "mpegts" });
        args.Add(url);
        if (c.Settings.Bool("realtime")) c.Session.AddOptionForAllInputs("-re");
        c.Session.SetStream(url, args);
    }

    private static List<string> SafeTokens(NodeCompileContext c, string text)
    {
        try { return CommandLine.Tokenize(text); }
        catch (FormatException ex) { throw c.Fail(ex.Message, "Close the quote or remove it."); }
    }

    private static void CompileHls(NodeCompileContext c)
    {
        var clip = c.Require<ClipValue>("clip");
        var path = c.Settings.String("path");
        var args = new List<string>();
        if (clip.Video is not null) { args.Add("-map"); args.Add(clip.Video.AsMapArgument); }
        if (clip.Audio is not null) { args.Add("-map"); args.Add(clip.Audio.AsMapArgument); }
        if (clip.Video is not null)
            args.AddRange(new[] { "-c:v", "libx264", "-crf", c.Settings.Int("quality").ToString(CultureInfo.InvariantCulture), "-preset", "veryfast", "-pix_fmt", "yuv420p"
                }.Concat(KeyframeArguments(clip, c.Settings.Int("segmentSeconds"))).Concat(new[] { "-sc_threshold", "0" }));
        if (clip.Audio is not null) args.AddRange(new[] { "-c:a", "aac", "-b:a", "128k" });
        args.AddRange(new[] { "-f", "hls", "-hls_time", c.Settings.Int("segmentSeconds").ToString(CultureInfo.InvariantCulture), "-hls_playlist_type", "vod", path });
        c.Session.SetSink(path, c.Settings.Bool("overwrite"), args);
    }

    // ============================================================ analysis

    private static void Analysis(CompilerRegistry r, string id, string kind, bool audio, Func<NodeCompileContext, string> filter) =>
        r.Register(id, c =>
        {
            var input = c.Require<DecodedValue>(audio ? "samples" : "frames");
            var label = c.Session.NewLabel(audio ? "a" : "v");
            c.Session.AddFilter($"{input.Ref.AsFilterInput}{filter(c)}[{label}]");
            c.Session.SetAnalysis(kind, new[] { "-map", $"[{label}]", "-f", "null", "-" });
        });
}
