using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;
using NodeEditor.Media;

namespace NodeEditor.Core.Library;

/// <summary>The settings, ramp slider and checks the Trim nodes (clip, video and audio) share, so all three behave the same way.</summary>
public static class TrimSettings
{
    public static readonly RampDef Ramp = new("unit", "start", "end", "duration", "startFraction", "endFraction");

    /// <param name="frames">Offer "Frame numbers" (video and clips only; sound has no frames).</param>
    /// <param name="duration">Offer a Duration as an alternative to an end time.</param>
    public static SettingDefinition[] Build(bool frames, bool duration)
    {
        var choices = new List<(string, string, string)>
        {
            ("time", "Time", "Cut at times such as 00:01:30. Works for anything."),
            ("normalized", "Normalized 0–1", "Cut at fractions of the length: 0 is the start, 1 the end, 0.5 the middle. The same node works for clips of any length."),
        };
        if (frames) choices.Add(("frames", "Frame numbers", "Cut at exact frame numbers (counting from 0). Video only; sound is cut at the matching time."));
        var list = new List<SettingDefinition>
        {
            SettingDefinition.ChoiceH("unit", "Trim by", "time", "trim-unit", choices.ToArray()) with { Help = "How the range is given: as times, as fractions of the length, or as frame numbers." },
            SettingDefinition.Time("start", "Start", "0") with { Socket = true, VisibleWhen = new SettingCondition("unit", "time"), Help = "Where the kept part begins. Accepts seconds or HH:MM:SS.mmm." },
            SettingDefinition.Time("end", "End") with { Socket = true, VisibleWhen = new SettingCondition("unit", "time"), Help = "Where the kept part ends (not included). Leave empty to keep everything to the end." },
        };
        if (duration)
            list.Add(SettingDefinition.Time("duration", "Duration") with { Socket = true, VisibleWhen = new SettingCondition("unit", "time"), Help = "How long to keep, as an alternative to an end time." });
        list.Add(SettingDefinition.Number("startFraction", "Start (0 to 1)", 0, 0, 1) with { Socket = true, VisibleWhen = new SettingCondition("unit", "normalized"), Help = "Where the kept part begins, as a fraction of the length: 0 is the very start." });
        list.Add(SettingDefinition.Number("endFraction", "End (0 to 1)", 1, 0, 1) with { Socket = true, VisibleWhen = new SettingCondition("unit", "normalized"), Help = "Where the kept part ends, as a fraction of the length: 1 is the very end." });
        if (frames)
        {
            list.Add(SettingDefinition.Int("startFrame", "Start frame", 0, 0) with { Socket = true, VisibleWhen = new SettingCondition("unit", "frames"), Help = "The first frame to keep, counting from 0." });
            list.Add(SettingDefinition.Int("endFrame", "End frame (exclusive)", null, 1) with { Socket = true, VisibleWhen = new SettingCondition("unit", "frames"), Help = "The frame after the last one to keep." });
        }
        return list.ToArray();
    }

    /// <summary>The settings of the one Trim node: "Trim what" first, then the shared ones (frame numbers are not offered for sound).</summary>
    public static SettingDefinition[] BuildUnified()
    {
        var shared = Build(frames: true, duration: true);
        var list = new List<SettingDefinition>
        {
            SettingDefinition.ChoiceH("target", "Trim what", "clip", "trim-target",
                ("clip", "Clip (picture and sound)", "Cut a whole clip: picture and sound together."),
                ("video", "Video frames", "Cut the decoded picture alone; the sockets become frames."),
                ("audio", "Audio samples", "Cut the decoded sound alone; the sockets become samples.")) with
            { Help = "What the node cuts. The input and output sockets change to match; connections that no longer fit are removed.", ChangesSockets = true },
        };
        foreach (var s in shared)
        {
            if (s.Id != "unit") { list.Add(s); continue; }
            list.Add(s with
            {
                ChoicesFrom = ctx => ctx.Settings.OptionalString("target") == "audio"
                    ? s.Choices!.Where(o => o.Value != "frames").ToList()
                    : null,
            });
        }
        return list.ToArray();
    }

    public static void ValidateUnified(NodeValidationContext ctx)
    {
        var target = ctx.Settings.OptionalString("target") ?? "clip";
        if (target == "audio" && (ctx.Settings.OptionalString("unit") ?? "time") == "frames")
        {
            ctx.Error("TRIM_FRAMES_AUDIO", "Sound has no frame numbers, so it cannot be cut by frame.", "Set 'Trim by' to Time or Normalized, or trim the video frames instead.", "unit");
            return;
        }
        Validate(ctx, frames: target != "audio", duration: true);
    }

    public static void Validate(NodeValidationContext ctx, bool frames, bool duration)
    {
        var unit = ctx.Settings.OptionalString("unit") ?? "time";
        if (unit == "frames" && frames)
        {
            var start = ctx.Settings.Int("startFrame");
            var end = ctx.Settings.OptionalInt("endFrame");
            if (end is { } e && e <= start)
                ctx.Error("TRIM_RANGE", $"The end frame ({e}) must be after the start frame ({start}).",
                    "Set an end frame larger than the start frame, or clear it to keep everything to the end.", "endFrame");
            return;
        }
        if (unit == "normalized")
        {
            var a = ctx.Settings.OptionalDouble("startFraction") ?? 0;
            var b = ctx.Settings.OptionalDouble("endFraction") ?? 1;
            if (a is < 0 or > 1) ctx.Error("SETTING_INVALID", $"The start ({a:0.###}) must be between 0 and 1.", "0 is the start of the clip, 1 is the end.", "startFraction");
            else if (b is < 0 or > 1) ctx.Error("SETTING_INVALID", $"The end ({b:0.###}) must be between 0 and 1.", "0 is the start of the clip, 1 is the end.", "endFraction");
            else if (b <= a) ctx.Error("TRIM_RANGE", $"The end ({b:0.###}) must be after the start ({a:0.###}).", "Move the end marker to the right of the start marker.", "endFraction");
            return;
        }

        double? Parse(string id, string label)
        {
            var text = ctx.Settings.OptionalString(id);
            if (text is null) return null;
            if (TimeSpec.TryParseSeconds(text, out var s)) return s;
            if (TimeSpec.TryParseSeconds(text, 1000, out _)) return null;               // hours:minutes:seconds:frames: read against the input's frame rate when the node is compiled
            ctx.Error("SETTING_INVALID", $"'{text}' is not a valid {label}.",
                "Write it as seconds (12.5), minutes:seconds (1:02.5), hours:minutes:seconds (0:01:02.5) or with frames at the end (0:01:02:12).", id);
            return null;
        }

        var startS = Parse("start", "start time") ?? 0;
        var endS = Parse("end", "end time");
        var durS = duration ? Parse("duration", "duration") : null;

        if (endS is not null && durS is not null)
            ctx.Error("TRIM_CONFLICT", "Both an end time and a duration are set, which can disagree.", "Use either End or Duration, and clear the other.", "duration");
        else if (endS is { } e2 && e2 <= startS)
            ctx.Error("TRIM_RANGE", $"The end time ({e2:0.###}s) must be after the start time ({startS:0.###}s).",
                "Set an end time later than the start, or clear it to keep everything to the end.", "end");
        else if (durS is { } d && d <= 0)
            ctx.Error("TRIM_RANGE", "The duration must be longer than 0 seconds.", null, "duration");
    }
}

/// <summary>The sockets of the Trim node for each thing it can trim.</summary>
public static class TrimSockets
{
    public static PortDefinition Input(string target) => target switch
    {
        "video" => new PortDefinition("frames", "Frames", SocketType.DecodedVideo) { Help = "The decoded picture to cut." },
        "audio" => new PortDefinition("samples", "Samples", SocketType.DecodedAudio) { Help = "The decoded sound to cut." },
        _ => new PortDefinition("clip", "Clip", SocketType.Clip) { Help = "The clip to cut." },
    };

    public static IReadOnlyList<PortDefinition> Outputs(string target)
    {
        var main = target switch
        {
            "video" => new PortDefinition("frames", "Frames", SocketType.DecodedVideo) { Help = "The kept frames; they start at time 0." },
            "audio" => new PortDefinition("samples", "Samples", SocketType.DecodedAudio) { Help = "The kept sound; it starts at time 0." },
            _ => new PortDefinition("clip", "Clip", SocketType.Clip) { Help = "The kept part; it starts at time 0." },
        };
        return new[]
        {
            main,
            new PortDefinition("startTime", "Start time", SocketType.Time) { Help = "Where the kept part begins in the input, in seconds. In Normalized mode this is the fraction times the length." },
            new PortDefinition("endTime", "End time", SocketType.Time) { Help = "Where the kept part ends in the input, in seconds (the full length when nothing is cut off the end)." },
        };
    }
}
