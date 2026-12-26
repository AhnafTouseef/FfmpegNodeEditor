using System.Globalization;
using System.Text;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Media;

namespace NodeEditor.Core.Library;

/// <summary>
/// Inspection nodes for plain data: Inspect Number, Inspect Time and Inspect Text. Plug a value into one and it lists what that value is,
/// right inside the node, the moment the graph changes (no Run, no FFmpeg, in either mode). They write nothing and pass nothing on, so they
/// can be left on a graph as a window onto any socket.
/// </summary>
public static class InspectorNodes
{
    public const string NumberId = "analysis.inspect_number";
    public const string TimeId = "analysis.inspect_time";
    public const string TextId = "analysis.inspect_text";
    public static readonly string[] AllIds = { NumberId, TimeId, TextId };

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Register(NodeCatalog catalog)
    {
        const string fpsHelp = "Frames per second, used to show the time as frames. Leave empty and the frame lines are left out: nothing is assumed.";

        catalog.Register(new NodeDef(NumberId, "Inspect Number", NodeCategory.Analysis)
        {
            KeywordList = new[] { "inspect", "number", "value", "show", "display", "debug", "read", "look", "analyse", "analyze", "watch", "peek" },
            InputPorts = new[]
            {
                new PortDefinition("value", "Number", SocketType.Number, Optional: true) { Help = "The number to look at. A Time can be plugged in too and is read in seconds." },
            },
            Inspector = InspectNumber,
            HelpText = new NodeHelp("Shows what a number is, inside the node: its value, rounding, sign and the same amount as a time.",
                "Plug any Number (or Time) socket into the node and it lists the exact value, the nearest whole number, whether it is whole, its sign, scientific form and what it would be as a time. It updates by itself as soon as anything feeding it changes. It writes nothing and has no outputs.",
                "A chain of Math nodes is hard to trust when you cannot see the middle. This puts a window on any number socket, so you can see the real value instead of guessing.",
                "Plug it next to a Math or Time Parts output to check a calculation, or onto a Trim's Start time to see which second it picked."),
        });

        catalog.Register(new NodeDef(TimeId, "Inspect Time", NodeCategory.Analysis)
        {
            KeywordList = new[] { "inspect", "time", "timecode", "show", "display", "debug", "duration", "frames", "hh:mm:ss", "look", "analyse", "analyze", "watch", "peek" },
            InputPorts = new[]
            {
                new PortDefinition("value", "Time", SocketType.Time, Optional: true) { Help = "The time to look at. A plain Number can be plugged in too and is read in seconds." },
            },
            SettingList = new[]
            {
                SettingDefinition.Number("fps", "Frame rate", null, 0.001, 1000) with { Socket = true, Unit = "fps", Help = fpsHelp },
            },
            Inspector = InspectTime,
            HelpText = new NodeHelp("Shows a time in every form, inside the node: seconds, both timecodes, its parts and totals.",
                "Plug any Time socket into the node and it lists the time in seconds, as HH:MM:SS.mmm, as HH:MM:SS:FF (when you give a frame rate), split into hours, minutes, seconds and milliseconds, and as a total of milliseconds, minutes and frames. It updates by itself and writes nothing.",
                "Times travel as seconds but people read timecodes. This shows both, so you can check what a Trim, a Timecode Math or a Make Time Code node really produced.",
                "Plug it onto a Trim's Start time or Timecode Math's result; type the clip's frame rate to see frame numbers too."),
        });

        catalog.Register(new NodeDef(TextId, "Inspect Text", NodeCategory.Analysis)
        {
            KeywordList = new[] { "inspect", "text", "string", "show", "display", "debug", "characters", "length", "words", "lines", "look", "analyse", "analyze", "watch", "peek" },
            InputPorts = new[]
            {
                new PortDefinition("value", "Text", SocketType.Text, Optional: true) { Help = "The text to look at. A Number or Time can be plugged in too and is read as its written form." },
            },
            Inspector = InspectText,
            HelpText = new NodeHelp("Shows what a piece of text is, inside the node: the text itself, its length, words, lines and whether it reads as a number or a time.",
                "Plug any Text socket into the node and it shows the text (visible spaces and line breaks marked), the number of characters, words, lines and UTF-8 bytes, whether it has spaces at either end, and whether it can be read as a number or as a time. It updates by itself and writes nothing.",
                "A file name that does not work is often one invisible space or a stray line break. This makes them visible, and shows what String nodes really produced.",
                "Plug it after Join Strings or Replace to check a name before it reaches an output node."),
        });
    }

    // ------------------------------------------------------------------ the reports

    private static InspectReport Waiting(string what) => new($"Nothing to show", new[] { $"Plug {what} into the socket." });

    public static InspectReport InspectNumber(SettingsReader s)
    {
        if (s.Raw("value") is null) return Waiting("a Number");
        var v = s.OptionalDouble("value") ?? 0;
        var lines = new List<string>
        {
            $"Value: {Plain(v)}",
            $"Rounded: {Math.Round(v, MidpointRounding.AwayFromZero):0}   (down {Math.Floor(v):0}, up {Math.Ceiling(v):0})",
            $"Whole number: {(Math.Abs(v - Math.Round(v)) < 1e-9 ? "yes" : "no")}",
            $"Sign: {(v > 0 ? "positive" : v < 0 ? "negative" : "zero")}",
            $"Scientific: {v.ToString("0.#####E+0", Inv)}",
            $"Percent: {(v * 100).ToString("0.######", Inv)} %",
        };
        lines.Add(v >= 0 ? $"As a time: {TimeSpec.Format(v)}" : "As a time: (negative: none)");
        return new InspectReport("Number", lines);
    }

    public static InspectReport InspectTime(SettingsReader s)
    {
        if (s.Raw("value") is null) return Waiting("a Time");
        var t = s.OptionalDouble("value") ?? 0;
        var fps = s.OptionalDouble("fps") is > 0 ? s.OptionalDouble("fps") : null;
        var neg = t < 0; var a = Math.Abs(t);
        var ms = (long)Math.Round(a * 1000);
        var lines = new List<string>
        {
            $"Seconds: {Plain(t)}",
            $"HH:MM:SS.mmm: {TimeSpec.Format(t)}",
            fps is { } f ? $"HH:MM:SS:FF: {TimeSpec.Format(t, TimecodeStyle.Frames, f)}  (at {Plain(f)} fps)" : "HH:MM:SS:FF: needs a frame rate",
            $"Parts: {(neg ? "-" : "")}{ms / 3_600_000} h  {ms / 60_000 % 60} min  {ms / 1000 % 60} s  {ms % 1000} ms",
            $"Total: {(neg ? "-" : "")}{ms} ms   {(t / 60).ToString("0.####", Inv)} min   {(t / 3600).ToString("0.######", Inv)} h",
        };
        if (fps is { } fr) lines.Add($"Frames: {Math.Round(t * fr):0} in total");
        return new InspectReport("Time", lines);
    }

    public static InspectReport InspectText(SettingsReader s)
    {
        if (s.Raw("value") is null) return Waiting("a Text");
        var text = s.String("value");
        var shown = text.Replace("\r\n", "\u21B5").Replace("\n", "\u21B5").Replace("\t", "\u2192").Replace(' ', '\u00B7');
        if (shown.Length > 120) shown = shown[..120] + "\u2026";
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var lineCount = text.Length == 0 ? 0 : text.Split('\n').Length;
        var isNumber = double.TryParse(text.Trim(), NumberStyles.Float, Inv, out var number);
        var isTime = TimeSpec.TryParseSeconds(text.Trim(), out var time);
        var edges = text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]));
        var lines = new List<string>
        {
            text.Length == 0 ? "Text: (empty)" : $"Text: \u201C{shown}\u201D",
            $"Characters: {new StringInfo(text).LengthInTextElements}   Bytes (UTF-8): {Encoding.UTF8.GetByteCount(text)}",
            $"Words: {words}   Lines: {lineCount}",
            $"Space at an end: {(edges ? "yes (marked \u00B7 above)" : "no")}",
            $"Reads as a number: {(isNumber ? "yes, " + Plain(number) : "no")}",
            $"Reads as a time: {(isTime ? "yes, " + TimeSpec.Format(time) : "no")}",
        };
        return new InspectReport("Text", lines);
    }

    private static string Plain(double v) => v.ToString("0.##########", Inv);
}
