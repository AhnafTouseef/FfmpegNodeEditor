using System.Globalization;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Media;

namespace NodeEditor.Ffmpeg;

/// <summary>FFmpeg translation of the Filter nodes: the chosen filter plus every option that differs from FFmpeg's own default.</summary>
public static class FilterCompilers
{
    private static string N(double v) { var t = v.ToString("0.######", CultureInfo.InvariantCulture); return t == "-0" ? "0" : t; }

    public static void Register(CompilerRegistry r)
    {
        foreach (var family in FilterLibrary.Families)
        {
            if (family.IsVideo)
                ExtendedCompilers.Vfx(r, family.Id, (c, f) =>
                {
                    var spec = Pick(c, family);
                    Stretch(c, spec, f);
                    return (Chain(spec, c.Settings, f), Effect(spec, c.Settings, f));
                });
            else
                ExtendedCompilers.Afx(r, family.Id, (c, f) =>
                {
                    var spec = Pick(c, family);
                    Guard(c, spec, f);
                    return (Chain(spec, c.Settings), Effect(spec, c.Settings, f));
                });
        }
    }

    private static FilterSpec Pick(NodeCompileContext c, FilterFamily family)
    {
        var name = c.Settings.String(FilterNodes.FilterSetting);
        var spec = FilterLibrary.Find(name);
        if (spec is null || spec.Family != family.Id) throw c.Fail("No filter has been chosen.", "Open the Filter dropdown and pick one.");
        foreach (var o in spec.Options)
            if (o.Required && o.Kind is FilterOptionKind.Text or FilterOptionKind.Path or FilterOptionKind.Color && c.Settings.OptionalString(spec.SettingId(o)) is null)
                throw c.Fail($"{spec.Title} needs a value for '{o.Label}'.", o.Help);
        return spec;
    }

    /// <summary>Zoom &amp; Pan makes <c>d</c> frames from every input frame: fine for one photo, a disaster for a video. Say so with the real numbers.</summary>
    private static void Stretch(NodeCompileContext c, FilterSpec spec, ClipFormat f)
    {
        if (spec.Name == "tile") { TileSize(c, spec, f); return; }
        if (spec.Name != "zoompan") return;
        if (f.Duration is not { } seconds || seconds < 2) return;
        var d = ZoompanFrames(spec, c.Settings);
        if (d is null or <= 1) return;
        var outFps = OutFps(spec, c.Settings, f);
        var inFps = f.Fps ?? 25;
        var after = seconds * inFps * d.Value / outFps;
        c.Warn("ZOOMPAN_STRETCHES_VIDEO",
            $"Zoom & Pan makes {d} frames from every input frame, so this {Human(seconds)} video becomes about {Human(after)} long.",
            "That setting is meant for one still photo. For a video set 'Frames per input frame' to 1.");
    }

    /// <summary>The picture size Zoom &amp; Pan writes: its 's' option (FFmpeg's names included); empty means the video's own size.</summary>
    private static (int W, int H)? ZoompanSize(FilterSpec spec, SettingsReader s, ClipFormat f)
    {
        var t = s.String(spec.SettingId(spec.Options.First(o => o.Key == "s"))).Trim().ToLowerInvariant();
        if (t is "") return f.Width is { } w0 && f.Height is { } h0 ? (w0, h0) : null;
        if (t == "hd720") return (1280, 720);
        if (t == "hd1080") return (1920, 1080);
        var p = t.Split('x');
        return p.Length == 2 && int.TryParse(p[0], out var w) && int.TryParse(p[1], out var h) && w > 0 && h > 0 ? (w, h) : null;
    }

    /// <summary>Tile packs columns x rows frames into one picture: say so when that picture gets huge.</summary>
    private static void TileSize(NodeCompileContext c, FilterSpec spec, ClipFormat f)
    {
        string T(string key) => c.Settings.String(spec.SettingId(spec.Options.First(o => o.Key == key))).Trim().ToLowerInvariant();
        var g = T("layout").Split('x');
        if (g.Length != 2 || !int.TryParse(g[0], out var cols) || !int.TryParse(g[1], out var rows) || cols < 1 || rows < 1 || f.Width is not { } w || f.Height is not { } h) return;
        int.TryParse(T("margin"), out var margin); int.TryParse(T("padding"), out var pad);
        var width = cols * w + (cols - 1) * pad + 2 * margin;
        var height = rows * h + (rows - 1) * pad + 2 * margin;
        if (width <= 4096 && height <= 4096) return;
        c.Warn("TILE_PICTURE_IS_HUGE",
            $"Tile puts {cols * rows} frames of {w}x{h} into every picture, so each picture is {width}x{height}.",
            "Many encoders and players cannot handle pictures that big. Scale the video down first, or use a smaller grid.");
    }

    private static double? ZoompanFrames(FilterSpec spec, SettingsReader s) =>
        double.TryParse(s.String(spec.SettingId(spec.Options.First(o => o.Key == "d"))).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>The frame rate Zoom &amp; Pan writes: its option, or, when left empty, the video's own (FFmpeg would say 25 whatever the video is).</summary>
    private static double OutFps(FilterSpec spec, SettingsReader s, ClipFormat f) =>
        double.TryParse(s.String(spec.SettingId(spec.Options.First(o => o.Key == "fps"))).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : f.Fps ?? 25;

    private static string Human(double seconds) =>
        seconds < 90 ? $"{N(Math.Round(seconds))} second" + (Math.Round(seconds) == 1 ? "" : "s")
        : seconds < 5400 ? $"{N(Math.Round(seconds / 60, 1))} minute" + (Math.Round(seconds / 60, 1) == 1 ? "" : "s")
        : $"{N(Math.Round(seconds / 3600, 1))} hours";

    /// <summary>Seconds the echoes ring on after the sound ends: the longest of the delays (milliseconds, separated by |).</summary>
    private static double EchoTail(FilterSpec spec, SettingsReader s) =>
        s.String(spec.SettingId(spec.Options.First(o => o.Key == "delays"))).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0).DefaultIfEmpty(0).Max() / 1000;

    /// <summary>Mistakes FFmpeg only reports as "invalid argument": the editor knows the clip's channel count, so it can say what is wrong.</summary>
    private static void Guard(NodeCompileContext c, FilterSpec spec, ClipFormat f)
    {
        string T(string key) => c.Settings.String(spec.SettingId(spec.Options.First(o => o.Key == key))).Trim();
        switch (spec.Name)
        {
            case "aecho" when EchoTail(spec, c.Settings) is > 0 and var tail:
                c.Warn("AECHO_ADDS_TAIL", $"Echo keeps ringing after the sound ends, so this audio becomes {N(tail)} second{(tail == 1 ? "" : "s")} longer (its longest delay).",
                    "If the audio goes with a video, cut it back to the picture's length afterwards with a Trim.");
                break;
            case "virtualbass" when f.Channels is { } ch && ch != 3:
                c.Warn("VIRTUALBASS_ADDS_CHANNEL", $"Virtual Bass always outputs 3 channels (left, right and a bass channel), so this {ch}-channel audio comes out as 3.",
                    "Add Channel Remix (pan) after it to get back to stereo.");
                break;
            case "asetrate" when f.SampleRate is { } old && int.TryParse(T("sample_rate"), out var now) && now > 0 && now != old:
                var faster = (double)now / old;
                c.Warn("ASETRATE_CHANGES_SPEED", $"Set Sample Rate relabels {old} Hz audio as {now} Hz without resampling, so it plays {N(Math.Round(Math.Abs(faster - 1) * 100, 1))}% {(faster > 1 ? "faster" : "slower")} and its pitch shifts.",
                    "That is how it changes pitch. To keep the speed, follow it with Tempo (atempo) set to 1 divided by that factor; to only change the sample rate, use Resample.");
                break;
        }
        if (spec.Name != "channelmap" || f.Channels is not { } channels) return;
        var map = c.Settings.String(spec.SettingId(spec.Options.First(o => o.Key == "map")));
        foreach (var entry in map.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var from = entry.Split('-')[0];
            if (int.TryParse(from, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index >= channels)
                throw c.Fail($"The channel map uses input channel {index}, but this audio has only {channels} channel{(channels == 1 ? "" : "s")} (numbered from 0).",
                    channels == 1 ? "Mono audio has just channel 0. Use the Channel Remix filter (pan) to make it stereo." : $"Use channel numbers 0 to {channels - 1}.");
        }
    }

    /// <summary>The filter text for a video of known format: Zoom &amp; Pan's empty size and frame rate mean "like the video", which FFmpeg itself would not do (hd720 at 25 fps).</summary>
    public static string Chain(FilterSpec spec, SettingsReader s, ClipFormat f)
    {
        var chain = Chain(spec, s);
        if (spec.Name != "zoompan") return chain;
        var extra = new List<string>();
        if (s.String(spec.SettingId(spec.Options.First(o => o.Key == "s"))).Trim().Length == 0 && f.Width is { } w && f.Height is { } h && (w != 1280 || h != 720)) extra.Add($"s={w}x{h}");
        if (s.String(spec.SettingId(spec.Options.First(o => o.Key == "fps"))).Trim().Length == 0 && f.Fps is { } fps && Math.Abs(fps - 25) > 1e-6) extra.Add($"fps={f.FpsText ?? N(fps)}");
        if (extra.Count == 0) return chain;
        return chain.Contains('=') ? chain + ":" + string.Join(":", extra) : chain + "=" + string.Join(":", extra);
    }

    /// <summary>The filter text: <c>name</c> or <c>name=option=value:option=value</c>, with only the options that change something.</summary>
    public static string Chain(FilterSpec spec, SettingsReader s)
    {
        var parts = new List<string>();
        foreach (var o in spec.Options)
        {
            var id = spec.SettingId(o);
            switch (o.Kind)
            {
                case FilterOptionKind.Int:
                {
                    var v = s.OptionalLong(id) ?? Convert.ToInt64(o.Default ?? 0L);
                    if (o.Required || !SameNumber(v, o.FfDefault)) parts.Add($"{o.Ff}={v.ToString(CultureInfo.InvariantCulture)}");
                    break;
                }
                case FilterOptionKind.Number:
                {
                    var v = s.OptionalDouble(id) ?? Convert.ToDouble(o.Default ?? 0.0);
                    if (o.Required || !SameNumber(v, o.FfDefault)) parts.Add($"{o.Ff}={N(v)}");
                    break;
                }
                case FilterOptionKind.Bool:
                {
                    var v = s.Bool(id);
                    if (o.Required || v != (o.FfDefault is true)) parts.Add($"{o.Ff}={(v ? "1" : "0")}");
                    break;
                }
                default:
                {
                    var v = s.String(id).Trim();
                    if (v.Length == 0) break;
                    if (o.Required || !string.Equals(v, FilterLibrary.Text(o.FfDefault), StringComparison.Ordinal))
                        parts.Add($"{o.Ff}={(o.Kind == FilterOptionKind.Path ? FilterText.Path(v) : FilterText.Escape(v))}");
                    break;
                }
            }
        }
        if (spec.Name == "geq" && parts.Any(p => p.StartsWith("red_expr=") || p.StartsWith("green_expr=") || p.StartsWith("blue_expr=")))
            parts.RemoveAll(p => p.StartsWith("lum_expr=") && s.String(spec.SettingId(spec.Options.First(o => o.Key == "lum_expr"))) == "lum(X,Y)");
        if (spec.Timeline)
        {
            var from = s.Double(spec.ActiveFromId);
            var until = s.Double(spec.ActiveUntilId);
            if (until > 0 && until > from) parts.Add("enable=" + FilterText.Expression($"between(t,{N(from)},{N(until)})"));
            else if (from > 0) parts.Add("enable=" + FilterText.Expression($"gte(t,{N(from)})"));
        }
        return parts.Count == 0 ? spec.Name : spec.Name + "=" + string.Join(":", parts);
    }

    private static bool SameNumber(double v, object? ffDefault) =>
        ffDefault switch { long l => Math.Abs(v - l) < 2e-5, double d => Math.Abs(v - d) < 2e-5, _ => false };

    /// <summary>What the filter does to the clip's known format (size, frame rate, length, sample rate, channels).</summary>
    private static ClipFormat Effect(FilterSpec spec, SettingsReader s, ClipFormat f)
    {
        var before = f;
        double D(string key) => s.Double(spec.SettingId(spec.Options.First(o => o.Key == key)));
        string T(string key) => s.String(spec.SettingId(spec.Options.First(o => o.Key == key))).Trim();
        foreach (var token in spec.Effect.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            f = token switch
            {
                "size" => f with { Width = null, Height = null },
                "fps" => f with { Fps = null, FpsText = null },
                "duration" => f with { Duration = null },
                "channels" => f with { Channels = null },
                _ => f,
            };
        switch (spec.Name)
        {
            case "atempo" or "rubberband":
                var tempo = D("tempo");
                f = f with { Duration = tempo > 0 && f.Duration is { } d ? d / tempo : null };
                break;
            case "asetrate":
                var rate = s.Int(spec.SettingId(spec.Options.First(o => o.Key == "sample_rate")));
                f = f with { Duration = f.SampleRate is { } old && rate > 0 && f.Duration is { } dd ? dd * old / rate : null, SampleRate = rate > 0 ? rate : null };
                break;
            case "aecho":
                f = f with { Duration = f.Duration is { } ed ? ed + EchoTail(spec, s) : null };
                break;
            case "virtualbass":
                f = f with { Channels = 3 };
                break;
            case "aresample":
                if (s.Int(spec.SettingId(spec.Options.First(o => o.Key == "sample_rate"))) is > 0 and var to) f = f with { SampleRate = to };
                break;
            case "aformat":
                f = f with { SampleRate = SingleNumber(T("sample_rates")) ?? f.SampleRate, Channels = ChannelsOf(T("channel_layouts")) ?? f.Channels };
                break;
            case "pan":
                f = f with { Channels = ChannelsOf(T("args").Split('|')[0]) };
                break;
            case "channelmap":
                f = f with { Channels = ChannelsOf(T("channel_layout")) };
                break;
            case "framestep":                                       // every step-th frame stays: the rate drops, the length does not
                var step = D("step");
                f = step >= 1 && before.Fps is { } fp ? f with { Fps = fp / step, FpsText = N(fp / step) } : f;
                break;
            case "telecine":                                        // the pattern digits are fields per frame: 23 makes 5 fields from 2 frames, so 24 fps becomes 30
                var digits = T("pattern").Where(char.IsDigit).Select(ch => ch - '0').ToArray();
                f = digits.Length > 0 && digits.Sum() > 0 && before.Fps is { } tf
                    ? f with { Fps = tf * digits.Sum() / 2.0 / digits.Length, FpsText = N(tf * digits.Sum() / 2.0 / digits.Length) } : f;
                break;
            case "mpdecimate":                                      // drops near-duplicate frames: the real rate varies, so the nominal one stays
                f = f with { Fps = before.Fps, FpsText = before.FpsText };
                break;
            case "tpad":                                            // padding in seconds wins over padding in frames; stop=-1 never ends
            {
                double Pad(string frames, string seconds) => D(seconds) > 0 ? D(seconds) : D(frames) <= 0 ? 0 : D(frames) / (before.Fps ?? double.NaN);
                var (pre, post) = (Pad("start", "start_duration"), Pad("stop", "stop_duration"));
                f = before.Duration is { } td && D("stop") >= 0 && !double.IsNaN(pre) && !double.IsNaN(post) ? f with { Duration = td + pre + post } : f;
                break;
            }
            case "loop":                                            // 'size' frames from 'start' repeat 'loop' more times; -1 repeats forever
                f = before.Duration is { } ld && before.Fps is { } lf && D("loop") >= 0 && D("size") >= 0
                    ? f with { Duration = ld + D("loop") * Math.Min(D("size"), ld * lf) / lf } : f;
                break;
            case "aloop":
                f = before.Duration is { } ad && before.SampleRate is { } ar && D("loop") >= 0 && D("size") >= 0
                    ? f with { Duration = ad + D("loop") * Math.Min(D("size"), ad * ar) / ar } : f;
                break;
            case "apad":                                            // whole_dur makes the audio at least that long; pad_dur adds that much silence
                f = before.Duration is { } pd
                    ? f with { Duration = D("whole_dur") > 0 ? Math.Max(pd, D("whole_dur")) : pd + Math.Max(0, D("pad_dur")) } : f;
                break;
            case "minterpolate" or "zoompan":
                var text = T("fps");
                f = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var nf) ? f with { Fps = nf, FpsText = N(nf) } : f;
                if (spec.Name == "zoompan")
                {
                    f = ZoompanSize(spec, s, before) is var (zw, zh) ? f with { Width = zw, Height = zh } : f with { Width = null, Height = null };
                    if (text.Length == 0 && before.Fps is { } same) f = f with { Fps = same, FpsText = before.FpsText ?? N(same) };      // empty: the video's own rate
                }
                if (spec.Name == "zoompan" && ZoompanFrames(spec, s) is { } per && per >= 1 && before.Duration is { } len && before.Fps is { } inRate)
                    f = f with { Duration = len * inRate * per / OutFps(spec, s, before) };      // every input frame becomes 'per' frames
                break;
        }
        return f;
    }

    private static int? SingleNumber(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static int? ChannelsOf(string layout) => layout.Trim() switch { "mono" => 1, "stereo" => 2, "2.1" or "3.0" => 3, "quad" or "4.0" => 4, "5.0" => 5, "5.1" => 6, "7.1" => 8, _ => null };
}
