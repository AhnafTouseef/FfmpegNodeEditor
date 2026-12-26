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
    public const string NumberId = "util.number";
    public const string MathId = "util.math";
    public const string TimeId = "util.time";
    public const string TimePartsId = "util.time_parts";
    public const string MakeTimeId = "util.make_time";
    public const string TimecodeMathId = "util.timecode_math";
    public const string JoinId = "util.join_strings";
    public const string ReplaceId = "util.replace_string";
    public const string SliceId = "util.slice_string";
    public const string LengthId = "util.string_length";
    public const string FindId = "util.find_in_string";
    public const string ValueToStringId = "util.value_to_string";
    public const string StringToValueId = "util.string_to_value";
    public const string SpecialId = "util.special_characters";

    /// <summary>Every node that makes or changes plain values (the compiler ignores them all: their results are put into fields first).</summary>
    public static readonly string[] AllIds = { TextId, NumberId, MathId, TimeId, TimePartsId, MakeTimeId, TimecodeMathId, JoinId, ReplaceId, SliceId, LengthId, FindId, ValueToStringId, StringToValueId, SpecialId };

    private static readonly string[] MathOperations =
    {
        "add", "subtract", "multiply", "divide", "power", "modulo", "minimum", "maximum", "average",
        "absolute", "negate", "round", "floor", "ceiling", "sqrt",
    };

    public static void Register(NodeCatalog catalog)
    {
        RegisterStringNodes(catalog);
        RegisterTimeNodes(catalog);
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

        // ----- Value (a plain number) -----
        catalog.Register(new NodeDef(NumberId, "Value", NodeCategory.Utility)
        {
            KeywordList = new[] { "number", "value", "constant", "float", "fraction", "slider", "normalized", "factor", "amount", "scalar" },
            OutputPorts = new[]
            {
                new PortDefinition("value", "Value", SocketType.Number) { Help = "The number typed into this node. Plug it into any Number socket." },
            },
            SettingList = new[]
            {
                SettingDefinition.Number("value", "Value", 0) with { Help = "The number to send. Type it or drag it sideways. Plug the output into any Number socket, such as a Trim's 0 to 1 start and end, a volume or a size." },
            },
            ValueEvaluator = s => new Dictionary<string, object?> { ["value"] = s.Double("value") },
            HelpText = new NodeHelp(
                "Holds one number and sends it to the Number sockets of other nodes.",
                "A Value node stores a single number: a fraction such as 0.25, a volume, a width, a count. Its output goes to any Number socket, for example the Start (0 to 1) and End (0 to 1) of a Trim node, whose slider markers then follow it.",
                "One number that feeds several nodes keeps them in step, and changing it once changes them all. It also gives a Math node or any other number-making node something to start from.",
                "Use it whenever the same number is needed in more than one place, or when you want an important number to sit in one clearly labelled box in the graph."),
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
            InputPorts = new[]
            {
                new PortDefinition("time", "Time", SocketType.Time, Optional: true) { Help = "A time to convert. When something is connected here it is used instead of the typed Time field and 'Convert from' is ignored." },
            },
            OutputPorts = new[]
            {
                new PortDefinition("time", "Time", SocketType.Time) { Help = "The time as a Time value (in seconds underneath). Plug it into any Time field, such as a Trim start." },
                new PortDefinition("value", "Value", SocketType.Number) { Help = "The time as a number in the unit chosen under 'Convert to' (in seconds when that is a timecode)." },
                new PortDefinition("text", "Text", SocketType.Text) { Help = "The time written out: a number in the chosen unit, or a timecode." },
            },
            SettingList = new[]
            {
                SettingDefinition.Text("value", "Time", "0") with { Socket = true, Help = "The time to convert: a number in the unit under 'Convert from', or a timecode such as 1:30.5 or 00:01:30:12. Connect a Number or Text socket to take it from another node, or a Time socket to the Time input above." },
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
                    ("timecode", "Timecode", "The time is written as hours:minutes:seconds, short (00:01:30 or 00:01:30.5)."),
                    ("timecode_ms", "Timecode HH:MM:SS.mmm", "Always hours:minutes:seconds.milliseconds (00:01:30.500)."),
                    ("timecode_frames", "Timecode HH:MM:SS:FF", "Hours:minutes:seconds:frames (00:01:30:12). Needs a frame rate.")) with { Help = "The form the converted time is written in." },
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



    // ------------------------------------------------------------------ Time nodes (Time Parts, Make Time, Timecode Math)

    private static readonly (string Value, string Label, string Help)[] FormatChoices =
    {
        ("milliseconds", "HH:MM:SS.mmm", "Hours:minutes:seconds.milliseconds (00:01:30.500)."),
        ("frames", "HH:MM:SS:FF", "Hours:minutes:seconds:frames (00:01:30:12). Needs a frame rate."),
    };

    private static double ReadTime(SettingsReader s, string id, double? fps, string label)
    {
        var text = (s.OptionalString(id) ?? "0").Trim();
        if (text.Length == 0) text = "0";
        if (TimeSpec.TryParseSeconds(text, fps, out var seconds)) return seconds;
        if (text.Count(c => c == ':') == 3 && fps is not > 0)
            throw new ValueException($"'{text}' ends in frames, but no frame rate was given.", "Type the frame rate in the Frame rate field, or write the time without frames.", "fps");
        throw new ValueException($"'{text}' cannot be read as a time ({label}).", "Use seconds (90), hours:minutes:seconds (0:01:30.5) or, with a frame rate, hours:minutes:seconds:frames (00:01:30:12).", id);
    }

    private static string WriteTime(double seconds, string format, double? fps)
    {
        if (format == "frames")
        {
            if (fps is not > 0) throw new ValueException("A timecode with frames needs a frame rate, and none was given.", "Type the frame rate in the Frame rate field, or choose HH:MM:SS.mmm.", "fps");
            return TimeSpec.Format(seconds, TimecodeStyle.Frames, fps);
        }
        return TimeSpec.Format(seconds);
    }

    private static void RegisterTimeNodes(NodeCatalog catalog)
    {
        const string fpsHelp = "Frames per second. Only needed for frames: reading or writing HH:MM:SS:FF, snapping to a frame, or the frame outputs. Nothing is assumed: leave it empty and those parts stop with a message.";

        // ----- Time Parts -----
        catalog.Register(new NodeDef(TimePartsId, "Time Parts", NodeCategory.Utility)
        {
            KeywordList = new[] { "time", "hours", "minutes", "seconds", "milliseconds", "frames", "split", "separate", "parts", "timecode", "break down", "hh:mm:ss" },
            OutputPorts = new[]
            {
                new PortDefinition("hours", "Hours", SocketType.Number) { Help = "The whole hours of the time." },
                new PortDefinition("minutes", "Minutes", SocketType.Number) { Help = "The minutes left after the hours (0 to 59)." },
                new PortDefinition("seconds", "Seconds", SocketType.Number) { Help = "The whole seconds left after the minutes (0 to 59)." },
                new PortDefinition("milliseconds", "Milliseconds", SocketType.Number) { Help = "The thousandths of a second left after the whole seconds (0 to 999)." },
                new PortDefinition("frames", "Frames", SocketType.Number) { Help = "The frames left after the whole seconds. Needs a frame rate; without one this gives nothing." },
                new PortDefinition("totalSeconds", "Total seconds", SocketType.Number) { Help = "The whole time as seconds (decimals included)." },
                new PortDefinition("totalMilliseconds", "Total milliseconds", SocketType.Number) { Help = "The whole time as milliseconds." },
                new PortDefinition("totalFrames", "Total frames", SocketType.Number) { Help = "The whole time as a number of frames. Needs a frame rate; without one this gives nothing." },
            },
            SettingList = new[]
            {
                SettingDefinition.Time("time", "Time", "0") with { Socket = true, Help = "The time to take apart: seconds, hours:minutes:seconds (0:01:30.5), or with a frame rate hours:minutes:seconds:frames. Connect a Time socket to take it from another node." },
                SettingDefinition.Number("fps", "Frame rate", null, 0.001, 1000) with { Socket = true, Unit = "fps", Help = fpsHelp },
            },
            ValueEvaluator = s =>
            {
                var fps = s.OptionalDouble("fps") is > 0 ? s.OptionalDouble("fps") : null;
                var t = ReadTime(s, "time", fps, "Time");
                var ms = (long)Math.Round(t * 1000);
                var result = new Dictionary<string, object?>
                {
                    ["hours"] = (double)(ms / 3_600_000), ["minutes"] = (double)(ms / 60_000 % 60), ["seconds"] = (double)(ms / 1000 % 60), ["milliseconds"] = (double)(ms % 1000),
                    ["totalSeconds"] = t, ["totalMilliseconds"] = (double)ms,
                };
                if (fps is { } f)
                {
                    var total = Math.Round(t * f);
                    result["totalFrames"] = total;
                    result["frames"] = total - Math.Floor(Math.Round(t * 1000) / 1000) * Math.Round(f);      // frames after the whole seconds
                }
                return result;
            },
            HelpText = new NodeHelp(
                "Takes a time apart into hours, minutes, seconds, milliseconds and frames.",
                "A Time Parts node reads one time and gives each piece on its own Number socket (1:02:03.250 becomes 1, 2, 3 and 250), and also the whole time as total seconds, milliseconds or frames. The frame outputs need a frame rate.",
                "Names, captions and calculations often need just one piece of a time, or the time in one single unit.",
                "Use it to put the minutes into a file name, to count frames for a Trim, or to do arithmetic on one part of a time."),
        });

        // ----- Make Time -----
        catalog.Register(new NodeDef(MakeTimeId, "Make Time Code", NodeCategory.Utility)
        {
            Roller = new RollerDef("hours", "minutes", "seconds", "milliseconds", "frames", "fps"),
            KeywordList = new[] { "make time", "time code", "roller", "wheel", "picker", "time", "build", "combine", "compose", "hours", "minutes", "seconds", "frames", "timecode", "from numbers" },
            OutputPorts = new[]
            {
                new PortDefinition("time", "Time", SocketType.Time) { Help = "The time made from the parts. Plug it into any Time field." },
                new PortDefinition("text", "Text", SocketType.Text) { Help = "The time written out in the chosen timecode form." },
            },
            SettingList = new[]
            {
                SettingDefinition.Number("hours", "Hours", 0, 0) with { Socket = true, Advanced = true, Help = "Hours." },
                SettingDefinition.Number("minutes", "Minutes", 0, 0) with { Socket = true, Advanced = true, Help = "Minutes (more than 59 is fine: they add up)." },
                SettingDefinition.Number("seconds", "Seconds", 0, 0) with { Socket = true, Advanced = true, Help = "Seconds (decimals are fine)." },
                SettingDefinition.Number("milliseconds", "Milliseconds", 0, 0) with { Socket = true, Advanced = true, Help = "Thousandths of a second." },
                SettingDefinition.Number("frames", "Frames", 0, 0) with { Socket = true, Advanced = true, Help = "Frames. Needs a frame rate when it is not 0." },
                SettingDefinition.Number("fps", "Frame rate", null, 0.001, 1000) with { Socket = true, Unit = "fps", Help = fpsHelp },
                SettingDefinition.ChoiceH("format", "Write as", "milliseconds", "timecode-format", FormatChoices) with { Help = "How the Text output is written." },
            },
            ValueEvaluator = s =>
            {
                var fps = s.OptionalDouble("fps") is > 0 ? s.OptionalDouble("fps") : null;
                var frames = s.Double("frames");
                if (frames != 0 && fps is null) throw new ValueException("Frames need a frame rate, and none was given.", "Type the frame rate in the Frame rate field, or set Frames to 0.", "fps");
                var t = s.Double("hours") * 3600 + s.Double("minutes") * 60 + s.Double("seconds") + s.Double("milliseconds") / 1000 + (fps is { } f ? frames / f : 0);
                if (t < 0) throw new ValueException("A time cannot be negative.", "Use parts that add up to 0 or more.");
                return new Dictionary<string, object?> { ["time"] = t, ["text"] = WriteTime(t, s.String("format"), fps) };
            },
            HelpText = new NodeHelp(
                "Builds a time code from hours, minutes, seconds and milliseconds, with four rollers you spin or type into.",
                "Make Time Code shows four slim rollers (hours, minutes, seconds, milliseconds) and a timestamp field above them. Drag a roller, flick it and let it coast, scroll over it, or type or paste a time like 00:01:30.500 (or 00:01:30:12 with a frame rate) into the field: they all edit the same time. The parts can also come from Number sockets (open Advanced). The result leaves as a Time and as text in the chosen timecode form.",
                "Times usually arrive in pieces (a counter, a typed hour and minute). This puts them together without working it out by hand.",
                "Use it with Time Parts to change one part of a time, or to turn counters from Math nodes into a Time for a Trim."),
        });

        // ----- Timecode Math -----
        catalog.Register(new NodeDef(TimecodeMathId, "Timecode Math", NodeCategory.Utility)
        {
            KeywordList = new[] { "time", "timecode", "add time", "subtract time", "offset", "difference", "duration", "frame", "snap", "calculate", "math", "hh:mm:ss" },
            OutputPorts = new[]
            {
                new PortDefinition("time", "Time", SocketType.Time) { Help = "The answer as a Time. Plug it into any Time field." },
                new PortDefinition("text", "Text", SocketType.Text) { Help = "The answer written as a timecode in the chosen form." },
                new PortDefinition("frames", "Frames", SocketType.Number) { Help = "The answer as a number of frames. Needs a frame rate; without one this gives nothing." },
            },
            SettingList = new[]
            {
                SettingDefinition.ChoiceH("operation", "Operation", "add", "timecode-operation",
                    ("add", "Add", "A + B."),
                    ("subtract", "Subtract", "A - B. The answer cannot be below 0."),
                    ("difference", "Difference", "The gap between A and B, whichever is later."),
                    ("minimum", "Earlier of the two", "Whichever of A and B comes first."),
                    ("maximum", "Later of the two", "Whichever of A and B comes later."),
                    ("average", "Halfway", "The middle of A and B."),
                    ("multiply", "Multiply", "A x B, where B is a plain number (2 = twice as long)."),
                    ("divide", "Divide", "A / B, where B is a plain number (2 = half as long). B cannot be 0."),
                    ("snap", "Snap to nearest frame", "A moved to the nearest frame. Needs a frame rate; B is not used."),
                    ("floor", "Snap to frame before", "A moved back to the frame before it. Needs a frame rate; B is not used."),
                    ("ceiling", "Snap to frame after", "A moved forward to the frame after it. Needs a frame rate; B is not used.")) with { Help = "What to do with A and B." },
                SettingDefinition.Time("a", "A", "0") with { Socket = true, Help = "The first time: seconds, hours:minutes:seconds, or with a frame rate hours:minutes:seconds:frames. Connect a Time socket to take it from another node." },
                SettingDefinition.Time("b", "B", "0") with { Socket = true, Help = "The second time. For Multiply and Divide this is a plain number (2 = twice); the snap operations do not use it." },
                SettingDefinition.Number("fps", "Frame rate", null, 0.001, 1000) with { Socket = true, Unit = "fps", Help = fpsHelp },
                SettingDefinition.ChoiceH("format", "Write as", "milliseconds", "timecode-format", FormatChoices) with { Help = "How the Text output is written." },
            },
            ValueEvaluator = EvaluateTimecodeMath,
            HelpText = new NodeHelp(
                "Adds, subtracts and compares times and timecodes, down to the frame.",
                "A Timecode Math node takes two times, A and B, and does one operation on them: add them, find the gap, pick the earlier, scale one by a number, or snap one to a frame boundary. Times can be typed as seconds or as a timecode (00:01:30.500, or 00:01:30:12 with a frame rate), or come from Time sockets, and the answer leaves on a Time socket, as text and as frames.",
                "Ordinary Math works on plain numbers; times need their own rules (60 seconds to a minute, frames, never negative). This keeps time arithmetic readable and frame-exact.",
                "Use it to cut 2 seconds before a marker, to find how long a section is (End minus Start), to line a time up with a frame, or to double a duration."),
        });
    }

    private static IReadOnlyDictionary<string, object?> EvaluateTimecodeMath(SettingsReader s)
    {
        var fps = s.OptionalDouble("fps") is > 0 ? s.OptionalDouble("fps") : null;
        var op = s.String("operation");
        var a = ReadTime(s, "a", fps, "A");
        double NeedFrames()
            => fps ?? throw new ValueException("Snapping to a frame needs a frame rate, and none was given.", "Type the frame rate in the Frame rate field, or connect a Number socket to it.", "fps");
        double r;
        switch (op)
        {
            case "add": r = a + ReadTime(s, "b", fps, "B"); break;
            case "subtract":
                r = a - ReadTime(s, "b", fps, "B");
                if (r < 0) throw new ValueException("The answer would be below 0 (B is later than A).", "Use Difference for the gap between two times, or swap A and B.", "b");
                break;
            case "difference": r = Math.Abs(a - ReadTime(s, "b", fps, "B")); break;
            case "minimum": r = Math.Min(a, ReadTime(s, "b", fps, "B")); break;
            case "maximum": r = Math.Max(a, ReadTime(s, "b", fps, "B")); break;
            case "average": r = (a + ReadTime(s, "b", fps, "B")) / 2; break;
            case "multiply": r = a * PlainNumber(s); break;
            case "divide":
                var d = PlainNumber(s);
                if (d == 0) throw new ValueException("Cannot divide a time by zero.", "Change B to something other than 0.", "b");
                r = a / d; break;
            case "snap": r = Math.Round(a * NeedFrames()) / fps!.Value; break;
            case "floor": r = Math.Floor(a * NeedFrames() + 1e-9) / fps!.Value; break;
            case "ceiling": r = Math.Ceiling(a * NeedFrames() - 1e-9) / fps!.Value; break;
            default: throw new ValueException($"'{op}' is not an operation this node knows.", null, "operation");
        }
        if (double.IsNaN(r) || double.IsInfinity(r) || r < 0) throw new ValueException("The answer is not a usable time (it is below 0 or too large).", "Try different times.");
        var result = new Dictionary<string, object?> { ["time"] = r, ["text"] = WriteTime(r, s.String("format"), fps) };
        if (fps is { } f) result["frames"] = Math.Round(r * f);
        return result;
    }

    /// <summary>B as a plain number, for Multiply and Divide (written like a time field: 2, or 2.5).</summary>
    private static double PlainNumber(SettingsReader s)
    {
        var text = (s.OptionalString("b") ?? "0").Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && !double.IsNaN(n) && !double.IsInfinity(n)) return n;
        throw new ValueException($"'{text}' is not a number, which Multiply and Divide need in B.", "Type a plain number such as 2 or 0.5.", "b");
    }

    // ------------------------------------------------------------------ String operations (the set Blender's Utilities > Text offers)

    private const int MaxJoin = 32;

    private static void RegisterStringNodes(NodeCatalog catalog)
    {
        const string stringHelp = "The text to work on. Type it, or connect a Text socket.";

        // ----- Join Strings -----
        catalog.Register(new NodeDef(JoinId, "Join Strings", NodeCategory.Utility)
        {
            KeywordList = new[] { "concat", "concatenate", "append", "combine", "merge", "text", "string", "join", "add", "file name" },
            DynamicSpec = new DynamicInputSpec { Setting = "inputCount", Max = MaxJoin, IdOf = i => $"text{i}", SocketType = SocketType.Text, Noun = "string" },
            DynamicInputs = s => Enumerable.Range(1, Math.Clamp(s.Int("inputCount"), 0, MaxJoin))
                .Select(i => new PortDefinition($"text{i}", $"String {i}", SocketType.Text, Optional: true, DocId: "port/util.join_strings/in/string")
                    { Help = "One piece of text to join. Connect a Text socket; a socket with nothing connected adds nothing." })
                .ToList(),
            OutputPorts = new[]
            {
                new PortDefinition("text", "String", SocketType.Text) { Help = "All the connected strings, one after another, with the delimiter between them." },
            },
            SettingList = new[]
            {
                SettingDefinition.Text("delimiter", "Delimiter", "") with { Socket = true, Help = "What goes between the strings (a space, an underscore, a dash). Leave it empty to run them together." },
                SettingDefinition.Int("inputCount", "Number of strings", 1, 0, MaxJoin) with { Hidden = true, Help = "How many String sockets the node has. Changed by connecting to the dashed socket and by the N panel." },
            },
            ValueEvaluator = s =>
            {
                var parts = new List<string>();
                for (var i = 1; i <= Math.Clamp(s.Int("inputCount"), 0, MaxJoin); i++)
                    if (s.Raw($"text{i}") is string piece) parts.Add(piece);
                return new Dictionary<string, object?> { ["text"] = string.Join(s.String("delimiter"), parts) };
            },
            HelpText = new NodeHelp(
                "Joins several strings into one, with an optional delimiter between them.",
                "A Join Strings node takes the strings connected to its String sockets, in order, and sends them out as one string. The Delimiter goes between every two of them. Connect a string to the dashed socket at the bottom to add another; the N panel removes sockets.",
                "File names, folders and captions are often built from parts (a folder, a project name, a number). This builds them inside the graph, so changing one part changes every result.",
                "Use it to make a file name from a project name and a time, a path from a folder and a name, or a caption from several values (turn numbers into text with Value to String first)."),
        });

        // ----- Replace String -----
        catalog.Register(new NodeDef(ReplaceId, "Replace String", NodeCategory.Utility)
        {
            KeywordList = new[] { "replace", "substitute", "swap", "find and replace", "remove", "text", "string", "rename" },
            OutputPorts = new[] { new PortDefinition("text", "String", SocketType.Text) { Help = "The text with every match replaced." } },
            SettingList = new[]
            {
                SettingDefinition.Text("string", "String", "") with { Socket = true, Help = stringHelp },
                SettingDefinition.Text("find", "Find", "") with { Socket = true, Help = "The piece of text to look for. Capital and small letters count as different. If it is empty nothing is replaced." },
                SettingDefinition.Text("replace", "Replace", "") with { Socket = true, Help = "What to put in its place. Leave it empty to delete every match." },
            },
            ValueEvaluator = s =>
            {
                var text = s.String("string"); var find = s.String("find");
                return new Dictionary<string, object?> { ["text"] = find.Length == 0 ? text : text.Replace(find, s.String("replace"), StringComparison.Ordinal) };
            },
            HelpText = new NodeHelp(
                "Replaces every occurrence of one piece of text with another.",
                "A Replace String node looks through the String for the text in Find and puts the text in Replace in its place, everywhere it appears. With Replace left empty the matches are deleted.",
                "Names often need tidying: spaces turned into underscores, an extension swapped, a word taken out. This does it without retyping.",
                "Use it to clean a name before it goes into an output node, or to turn one name into a related one (holiday.mp4 into holiday_final.mp4)."),
        });

        // ----- Slice String -----
        catalog.Register(new NodeDef(SliceId, "Slice String", NodeCategory.Utility)
        {
            KeywordList = new[] { "slice", "substring", "cut", "trim", "left", "right", "mid", "part", "extract", "text", "string" },
            OutputPorts = new[] { new PortDefinition("text", "String", SocketType.Text) { Help = "The part that was cut out." } },
            SettingList = new[]
            {
                SettingDefinition.Text("string", "String", "") with { Socket = true, Help = stringHelp },
                SettingDefinition.Int("position", "Position", 0, 0, null) with { Socket = true, Help = "Where the part starts, counting letters from 0 (0 is the first letter)." },
                SettingDefinition.Int("length", "Length", null, 0, null) with { Socket = true, Help = "How many letters to take. Leave it empty to take everything from Position to the end." },
            },
            ValueEvaluator = s =>
            {
                var text = s.String("string");
                var pos = s.OptionalDouble("position") ?? 0;
                if (pos < 0 || pos != Math.Floor(pos)) throw new ValueException("Position must be a whole number, 0 or more.", "Position 0 is the first letter.", "position");
                var len = s.OptionalDouble("length");
                if (len is < 0 || (len is { } l0 && l0 != Math.Floor(l0))) throw new ValueException("Length must be a whole number, 0 or more.", null, "length");
                if (pos >= text.Length) return new Dictionary<string, object?> { ["text"] = "" };
                var start = (int)pos;
                var take = len is { } l ? (int)Math.Min(l, text.Length - start) : text.Length - start;
                return new Dictionary<string, object?> { ["text"] = text.Substring(start, take) };
            },
            HelpText = new NodeHelp(
                "Cuts a part out of a string, by position and length.",
                "A Slice String node starts at Position (counting from 0) and takes Length letters. With Length empty it takes everything to the end. A Position past the end gives an empty string.",
                "Sometimes only part of a name matters: the first four letters, everything after a prefix. This takes exactly that part.",
                "Use it to drop a prefix, to shorten a name, or (with String Length) to cut off the last few letters, such as an extension."),
        });

        // ----- String Length -----
        catalog.Register(new NodeDef(LengthId, "String Length", NodeCategory.Utility)
        {
            KeywordList = new[] { "length", "count", "characters", "letters", "size", "text", "string" },
            OutputPorts = new[] { new PortDefinition("length", "Length", SocketType.Number) { Help = "How many characters the string has (spaces count)." } },
            SettingList = new[] { SettingDefinition.Text("string", "String", "") with { Socket = true, Help = stringHelp } },
            ValueEvaluator = s => new Dictionary<string, object?> { ["length"] = (double)new System.Globalization.StringInfo(s.String("string")).LengthInTextElements },
            HelpText = new NodeHelp(
                "Counts the characters in a string.",
                "A String Length node counts every character of the String, spaces included, and sends the count out as a number.",
                "A count lets other nodes make decisions about text: where to cut it, how much is left after a prefix.",
                "Use it with Slice String and Math to cut text relative to its end, or to check how long a name is."),
        });

        // ----- Find in String -----
        catalog.Register(new NodeDef(FindId, "Find in String", NodeCategory.Utility)
        {
            KeywordList = new[] { "find", "search", "index", "position", "occurrences", "contains", "count", "text", "string" },
            OutputPorts = new[]
            {
                new PortDefinition("first", "First Found", SocketType.Number) { Help = "Where the first match starts, counting from 0. -1 when the text is not found." },
                new PortDefinition("count", "Count", SocketType.Number) { Help = "How many times the text appears (matches do not overlap). 0 when it is not found." },
            },
            SettingList = new[]
            {
                SettingDefinition.Text("string", "String", "") with { Socket = true, Help = stringHelp },
                SettingDefinition.Text("find", "Find", "") with { Socket = true, Help = "The piece of text to look for. Capital and small letters count as different. If it is empty nothing is found." },
            },
            ValueEvaluator = s =>
            {
                var text = s.String("string"); var find = s.String("find");
                double first = -1, count = 0;
                if (find.Length > 0)
                {
                    first = text.IndexOf(find, StringComparison.Ordinal);
                    for (var i = text.IndexOf(find, StringComparison.Ordinal); i >= 0; i = text.IndexOf(find, i + find.Length, StringComparison.Ordinal)) count++;
                }
                return new Dictionary<string, object?> { ["first"] = first, ["count"] = count };
            },
            HelpText = new NodeHelp(
                "Finds where a piece of text appears in a string, and how often.",
                "A Find in String node searches the String for the text in Find. First Found is the position of the first match (counting from 0, or -1 if there is none) and Count is how many times it appears.",
                "Knowing where something is lets Slice String cut around it, and a count tells you whether it is there at all.",
                "Use it to split a name at a dash or a dot: find the position, then slice before and after it."),
        });

        // ----- Value to String -----
        catalog.Register(new NodeDef(ValueToStringId, "Value to String", NodeCategory.Utility)
        {
            KeywordList = new[] { "number to text", "to string", "format", "decimals", "convert", "value", "number", "text", "string" },
            OutputPorts = new[] { new PortDefinition("text", "String", SocketType.Text) { Help = "The number written as text." } },
            SettingList = new[]
            {
                SettingDefinition.Number("value", "Value", 0) with { Socket = true, Help = "The number to write out. Type it, or connect a Number socket." },
                SettingDefinition.Int("decimals", "Decimals", null, 0, 15) with { Socket = true, Help = "How many digits to show after the decimal point (0 gives a whole number). Leave it empty to show the number as it is, without extra zeros." },
            },
            ValueEvaluator = s =>
            {
                var value = s.Double("value");
                var decimals = s.OptionalDouble("decimals");
                if (decimals is { } d && (d < 0 || d > 15 || d != Math.Floor(d))) throw new ValueException("Decimals must be a whole number from 0 to 15.", null, "decimals");
                var text = decimals is { } n ? Math.Round(value, (int)n, MidpointRounding.AwayFromZero).ToString("F" + (int)n, System.Globalization.CultureInfo.InvariantCulture) : ValueGraph.NumberText(value);
                return new Dictionary<string, object?> { ["text"] = text };
            },
            HelpText = new NodeHelp(
                "Writes a number out as text.",
                "A Value to String node turns a number into a string. Decimals sets how many digits follow the decimal point (2 turns 3.14159 into 3.14, 0 gives 3); left empty the number is written as it is.",
                "Number sockets and Text sockets do not connect to each other. This is the bridge when a number has to become part of a name or a caption.",
                "Use it before Join Strings to put a number (a count, a duration, a bitrate) into a file name."),
        });

        // ----- String to Value -----
        catalog.Register(new NodeDef(StringToValueId, "String to Value", NodeCategory.Utility)
        {
            KeywordList = new[] { "text to number", "to value", "parse", "number", "convert", "value", "text", "string" },
            OutputPorts = new[] { new PortDefinition("value", "Value", SocketType.Number) { Help = "The number that was read from the string." } },
            SettingList = new[] { SettingDefinition.Text("string", "String", "") with { Socket = true, Help = "Text that holds a number, such as 25 or 29.97. Spaces around it are ignored." } },
            ValueEvaluator = s =>
            {
                var text = s.String("string").Trim();
                if (text.Length == 0) throw new ValueException("There is no number to read: the string is empty.", "Type a number in the String field, or connect a Text socket.", "string");
                if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) || double.IsNaN(n) || double.IsInfinity(n))
                    throw new ValueException($"'{text}' cannot be read as a number.", "Use digits with an optional decimal point and minus sign, such as 25 or -3.5.", "string");
                return new Dictionary<string, object?> { ["value"] = n };
            },
            HelpText = new NodeHelp(
                "Reads a number out of a string.",
                "A String to Value node reads the String as a number (25, 29.97, -3.5) and sends it out through a Number socket. If the text is not a number it stops with a message that says so.",
                "Numbers that arrive as text (typed into a name, or built by Replace String) cannot go into a Number field until they are read.",
                "Use it to feed a number held in text into a Math node or any Number field."),
        });

        // ----- Special Characters -----
        catalog.Register(new NodeDef(SpecialId, "Special Characters", NodeCategory.Utility)
        {
            KeywordList = new[] { "line break", "newline", "tab", "enter", "return", "special", "characters", "text", "string" },
            OutputPorts = new[]
            {
                new PortDefinition("lineBreak", "Line Break", SocketType.Text) { Help = "A line break (the Enter key)." },
                new PortDefinition("tab", "Tab", SocketType.Text) { Help = "A tab character." },
            },
            ValueEvaluator = _ => new Dictionary<string, object?> { ["lineBreak"] = "\n", ["tab"] = "\t" },
            HelpText = new NodeHelp(
                "Supplies characters that cannot be typed into a field: a line break and a tab.",
                "A Special Characters node has two outputs: Line Break and Tab. Each sends that one character, which Join Strings and Replace String can use like any other text.",
                "Text fields hold one line, so there is no way to type a line break into them. This provides one.",
                "Use it as the Delimiter of Join Strings to put each piece on its own line, or in Replace String to turn line breaks into spaces."),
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
        var fromTime = s.Raw("time") is double connectedTime ? connectedTime : (double?)null;
        var text = s.String("value").Trim();
        var from = s.String("from"); var to = s.String("to");
        var fps = s.OptionalDouble("fps");
        double NeedFps(string why) => fps is > 0 ? fps.Value
            : throw new ValueException($"{why} needs a frame rate, and none was given.", "Type the frame rate in the Frame rate field, or connect a Number socket to it.", "fps");

        if (fromTime is null && text.Length == 0) throw new ValueException("There is no time to convert.", "Type a time in the Time field.", "value");

        double seconds;
        if (fromTime is { } given) seconds = given;
        else switch (from)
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
            case "timecode_ms": value = seconds; written = TimeSpec.Format(seconds); break;
            case "timecode_frames": value = seconds; written = TimeSpec.Format(seconds, TimecodeStyle.Frames, NeedFps("A timecode with frames")); break;
            default: throw new ValueException($"'{to}' is not a time unit this node knows.", null, "to");
        }
        return new Dictionary<string, object?> { ["time"] = seconds, ["value"] = value, ["text"] = written };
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
