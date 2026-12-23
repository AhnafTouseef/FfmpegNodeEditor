using NodeEditor.Core.Nodes;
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
            ctx.Error("SETTING_INVALID", $"'{text}' is not a valid {label}.",
                "Write it as seconds (12.5), minutes:seconds (1:02.5) or hours:minutes:seconds (0:01:02.5).", id);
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
