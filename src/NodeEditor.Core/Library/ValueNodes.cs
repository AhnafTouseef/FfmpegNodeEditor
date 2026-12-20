using System.Globalization;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Values;
using NodeEditor.Media;

namespace NodeEditor.Core.Library;

/// <summary>
/// Nodes that make plain values instead of media: a piece of text (the String node), the result of a sum, a time written another way.
/// Their Number and Text sockets plug into any field that shows a matching socket (a file name, a folder, a trim time, a size).
/// They never reach FFmpeg: whatever they produce is put into the field that receives it before the command is made.
/// </summary>
public static class ValueNodes
{
    public const string TextId = "util.text";
    public const string MathId = "util.math";
    public const string TimeId = "util.time";

    private static readonly string[] MathOperations =
    {
        "add", "subtract", "multiply", "divide", "power", "modulo", "minimum", "maximum", "average",
        "absolute", "negate", "round", "floor", "ceiling", "sqrt",
    };

    public static void Register(NodeCatalog catalog)
    {
        // ----- String -----
        catalog.Register(new NodeDef(TextId, "String", NodeCategory.Utility)
        {
            KeywordList = new[] { "text", "string", "name", "file name", "path", "folder", "caption", "constant", "value" },
            OutputPorts = new[]
            {
                new PortDefinition("text", "Text", SocketType.Text) { Help = "The text typed into this node." },
            },
            SettingList = new[]
            {
                SettingDefinition.Text("value", "Text", "") with { Help = "The text to send. Plug it into any Text socket, such as a File name, a Folder or a caption." },
            },
            ValueEvaluator = s => new Dictionary<string, object?> { ["text"] = s.String("value") },
            HelpText = new NodeHelp(
                "Holds a piece of text (a string) and sends it to the Text sockets of other nodes.",
                "A String node stores one piece of text: a file name, a folder, a caption. Its output goes to any Text socket, for example the File name or Folder on an output node, or the file on a Media Input.",
                "Typing a name once and sending it to several nodes keeps them in step, and it lets other nodes (a Math node, a Time Convert node) feed the same fields.",
                "Use it when more than one node needs the same text, or when you want a name or path to live in one clearly labelled place in the graph."),
        });

        // ----- Math -----
        catalog.Register(new NodeDef(MathId, "Math", NodeCategory.Utility)
        {
            KeywordList = new[] { "calculate", "add", "subtract", "multiply", "divide", "number", "round", "sum", "arithmetic", "percent" },
            OutputPorts = new[]
            {
                new PortDefinition("result", "Result", SocketType.Number) { Help = "The answer. Plug it into any Number socket." },
            },
            SettingList = new[]
            {
                SettingDefinition.ChoiceH("operation", "Operation", "add", "math-operation",
                    ("add", "Add", "A + B."),
                    ("subtract", "Subtract", "A - B."),
                    ("multiply", "Multiply", "A x B."),
                    ("divide", "Divide", "A / B. B cannot be 0."),
                    ("power", "Power", "A raised to the power B."),
                    ("modulo", "Remainder", "What is left over after dividing A by B. B cannot be 0."),
                    ("minimum", "Smaller of the two", "Whichever of A and B is smaller."),
                    ("maximum", "Larger of the two", "Whichever of A and B is larger."),
                    ("average", "Average", "Halfway between A and B."),
                    ("absolute", "Absolute value", "A without its minus sign. B is not used."),
                    ("negate", "Negate", "A with its sign flipped. B is not used."),
                    ("round", "Round", "A rounded to B decimal places (B = 0 gives a whole number)."),
                    ("floor", "Round down", "A rounded down to a whole number. B is not used."),
                    ("ceiling", "Round up", "A rounded up to a whole number. B is not used."),
                    ("sqrt", "Square root", "The square root of A. B is not used.")) with { Help = "What to do with A and B." },
                SettingDefinition.Number("a", "A", 0) with { Socket = true, Help = "The first number. Type it, or connect a Number socket." },
                SettingDefinition.Number("b", "B", 0) with { Socket = true, Help = "The second number. Not used by Absolute value, Negate, Round down, Round up and Square root; for Round it is the number of decimal places." },
            },
            ValueEvaluator = EvaluateMath,
            HelpText = new NodeHelp(
                "Adds, multiplies, rounds and otherwise calculates with numbers.",
                "A Math node takes two numbers, A and B, and does one operation on them. Each number can be typed in or come from another node's Number socket, so results can be chained.",
                "Times, sizes and counts often have to be worked out from each other (half a clip's length, a width plus a border). This does the arithmetic inside the graph instead of in your head.",
                "Use it to build a value from other values, or with Round when a whole-number field is fed by something that may have decimals."),
        });

        // ----- Time Convert -----
        catalog.Register(new NodeDef(TimeId, "Time Convert", NodeCategory.Utility)
        {
            KeywordList = new[] { "time", "timecode", "seconds", "milliseconds", "minutes", "hours", "frames", "convert", "duration", "hh:mm:ss" },
            OutputPorts = new[]
            {
                new PortDefinition("value", "Value", SocketType.Number) { Help = "The time as a number in the unit chosen under 'Convert to' (in seconds when that is Timecode)." },
                new PortDefinition("text", "Text", SocketType.Text) { Help = "The time written out: a number in the chosen unit, or hours:minutes:seconds for Timecode." },
            },
            SettingList = new[]
            {
                SettingDefinition.Text("value", "Time", "0") with { Socket = true, Help = "The time to convert: a number in the unit under 'Convert from', or a timecode such as 1:30.5 or 00:01:30:12. Connect a Number or Text socket to take it from another node." },
                SettingDefinition.ChoiceH("from", "Convert from", "seconds", "time-unit",
                    ("seconds", "Seconds", "The time is a number of seconds."),
                    ("milliseconds", "Milliseconds", "The time is a number of thousandths of a second."),
                    ("minutes", "Minutes", "The time is a number of minutes."),
                    ("hours", "Hours", "The time is a number of hours."),
                    ("frames", "Frames", "The time is a number of video frames. Needs a frame rate."),
                    ("timecode", "Timecode", "The time is written as hours:minutes:seconds (1:30.5), or with frames at the end (00:01:30:12, which needs a frame rate).")) with { Help = "The form the time to convert is written in." },
                SettingDefinition.ChoiceH("to", "Convert to", "timecode", "time-unit",
                    ("seconds", "Seconds", "The time is a number of seconds."),
                    ("milliseconds", "Milliseconds", "The time is a number of thousandths of a second."),
                    ("minutes", "Minutes", "The time is a number of minutes."),
                    ("hours", "Hours", "The time is a number of hours."),
                    ("frames", "Frames", "The time is a number of video frames. Needs a frame rate."),
                    ("timecode", "Timecode", "The time is written as hours:minutes:seconds (1:30.5), or with frames at the end (00:01:30:12, which needs a frame rate).")) with { Help = "The form the converted time is written in." },
                SettingDefinition.Number("fps", "Frame rate", null, 0.001, 1000) with { Socket = true, Unit = "fps", Help = "Frames per second. Only needed when converting from or to frames, or when a timecode includes frames. Nothing is assumed: leave it empty and those conversions stop with a message." },
            },
            ValueEvaluator = EvaluateTime,
            HelpText = new NodeHelp(
                "Turns a time from one form into another: seconds, minutes, hours, frames or a timecode.",
                "A Time Convert node reads a time in one form and writes it in another. 90 seconds becomes 00:01:30, 1:30 becomes 90, frame 750 at 25 fps becomes 30 seconds. It has a Number output (in the chosen unit) and a Text output (written out).",
                "Fields ask for times in different forms and people think in others. This converts without a calculator, and without guessing: a frame count needs the frame rate you give it.",
                "Use it before a Trim, Transition or any other time field, or to put a duration into a file name."),
        });
    }

    // ------------------------------------------------------------------ Math

    private static IReadOnlyDictionary<string, object?> EvaluateMath(SettingsReader s)
    {
        var a = s.Double("a"); var b = s.Double("b");
        var op = s.String("operation");
        double r;
        switch (op)
        {
            case "add": r = a + b; break;
            case "subtract": r = a - b; break;
            case "multiply": r = a * b; break;
            case "divide":
                if (b == 0) throw new ValueException("Cannot divide by zero.", "Change B to something other than 0.", "b");
                r = a / b; break;
            case "power": r = Math.Pow(a, b); break;
            case "modulo":
                if (b == 0) throw new ValueException("Cannot find a remainder after dividing by zero.", "Change B to something other than 0.", "b");
                r = a % b; break;
            case "minimum": r = Math.Min(a, b); break;
            case "maximum": r = Math.Max(a, b); break;
            case "average": r = (a + b) / 2; break;
            case "absolute": r = Math.Abs(a); break;
            case "negate": r = -a; break;
            case "round":
                if (b < 0 || b > 15 || b != Math.Floor(b)) throw new ValueException("Round needs a whole number of decimal places between 0 and 15 in B.", null, "b");
                r = Math.Round(a, (int)b, MidpointRounding.AwayFromZero); break;
            case "floor": r = Math.Floor(a); break;
            case "ceiling": r = Math.Ceiling(a); break;
            case "sqrt":
                if (a < 0) throw new ValueException("Cannot take the square root of a negative number.", "Change A to 0 or more.", "a");
                r = Math.Sqrt(a); break;
            default: throw new ValueException($"'{op}' is not an operation this Math node knows.");
        }
        if (double.IsNaN(r) || double.IsInfinity(r))
            throw new ValueException("The answer is not a usable number (it is too large, or does not exist).", "Try smaller numbers.");
        return new Dictionary<string, object?> { ["result"] = r };
    }

    // ------------------------------------------------------------------ Time Convert

    private static IReadOnlyDictionary<string, object?> EvaluateTime(SettingsReader s)
    {
        var text = s.String("value").Trim();
        var from = s.String("from"); var to = s.String("to");
        var fps = s.OptionalDouble("fps");
        double NeedFps(string why) => fps is > 0 ? fps.Value
            : throw new ValueException($"{why} needs a frame rate, and none was given.", "Type the frame rate in the Frame rate field, or connect a Number socket to it.", "fps");

        if (text.Length == 0) throw new ValueException("There is no time to convert.", "Type a time in the Time field.", "value");

        double seconds;
        switch (from)
        {
            case "timecode":
                var parts = text.Split(':');
                if (parts.Length == 4)
                {
                    if (!int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var frames)
                        || !TimeSpec.TryParseSeconds(string.Join(':', parts[..3]), out var whole))
                        throw Unreadable(text);
                    seconds = whole + frames / NeedFps("A timecode with frames");
                }
                else if (!TimeSpec.TryParseSeconds(text, out seconds)) throw Unreadable(text);
                break;
            default:
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || double.IsNaN(n) || double.IsInfinity(n)) throw Unreadable(text);
                seconds = from switch
                {
                    "seconds" => n,
                    "milliseconds" => n / 1000,
                    "minutes" => n * 60,
                    "hours" => n * 3600,
                    "frames" => n / NeedFps("Converting from frames"),
                    _ => throw new ValueException($"'{from}' is not a time unit this node knows.", null, "from"),
                };
                break;
        }
        if (seconds < 0) throw new ValueException("A time cannot be negative.", "Use a time of 0 or more.", "value");

        double value;
        string written;
        switch (to)
        {
            case "seconds": value = seconds; written = ValueGraph.NumberText(value); break;
            case "milliseconds": value = seconds * 1000; written = ValueGraph.NumberText(value); break;
            case "minutes": value = seconds / 60; written = ValueGraph.NumberText(value); break;
            case "hours": value = seconds / 3600; written = ValueGraph.NumberText(value); break;
            case "frames": value = Math.Round(seconds * NeedFps("Converting to frames")); written = ValueGraph.NumberText(value); break;
            case "timecode": value = seconds; written = Timecode(seconds); break;
            default: throw new ValueException($"'{to}' is not a time unit this node knows.", null, "to");
        }
        return new Dictionary<string, object?> { ["value"] = value, ["text"] = written };
    }

    private static ValueException Unreadable(string text) =>
        new($"'{text}' cannot be read as a time.", "Use a number (90), or hours:minutes:seconds (1:30.5), matching what is chosen under 'Convert from'.", "value");

    /// <summary>Hours:minutes:seconds, with milliseconds only when there are some (00:01:30 or 00:01:30.5).</summary>
    public static string Timecode(double seconds)
    {
        var ms = (long)Math.Round(seconds * 1000);
        var h = ms / 3_600_000; ms %= 3_600_000;
        var m = ms / 60_000; ms %= 60_000;
        var sec = ms / 1000; ms %= 1000;
        var text = $"{h:00}:{m:00}:{sec:00}";
        return ms == 0 ? text : text + "." + ms.ToString("000", CultureInfo.InvariantCulture).TrimEnd('0');
    }
}
