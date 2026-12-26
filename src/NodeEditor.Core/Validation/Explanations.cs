using NodeEditor.Core.Sockets;
using NodeEditor.Media;

namespace NodeEditor.Core.Validation;

/// <summary>
/// Turns socket-compatibility findings into explanations a beginner can act on. All wording for
/// connection problems lives here so it can be reviewed, translated and tested in one place.
/// </summary>
public static class Explanations
{
    public static (string Message, string Hint) ForConnection(
        CompatibilityResult result,
        SocketType from, SocketType to,
        string fromNode, string fromPort,
        string toNode, string toPort,
        int? knownStreamCount = null)
    {
        var problems = result.Problems;
        var noun = (from.Media == MediaKind.None ? to.Media : from.Media).Noun();
        var decodedThing = to.Media == MediaKind.Audio ? "samples" : "frames";

        if (problems.Contains(ConnectionProblem.TextToNumber))
            return (
                $"'{toPort}' on {toNode} needs {(to.Form == DataForm.Time ? "a time" : "a number")}, but '{fromPort}' on {fromNode} is text.",
                "Text can be used wherever text is wanted, but this field needs " + (to.Form == DataForm.Time ? "a time. Use a Time Convert node (Convert from: Timecode) to read the text as a time." : "a number. Use a Math node or a Time Convert node to make one."));

        if (from.Form is DataForm.Number or DataForm.Text or DataForm.Time || to.Form is DataForm.Number or DataForm.Text or DataForm.Time)
            return (
                $"'{fromPort}' on {fromNode} ({from.DisplayName}) cannot be connected to '{toPort}' on {toNode} ({to.DisplayName}); one carries media and the other a plain value.",
                to.Form is DataForm.Number or DataForm.Text or DataForm.Time
                    ? "Number, Time and Text sockets take values from the String, Math, Time Convert and Timecode Math nodes, not from media."
                    : $"Connect something that produces {Article(to.DisplayName)}.");

        if (problems.Contains(ConnectionProblem.MediaKindMismatch))
            return (
                $"'{fromPort}' on {fromNode} carries {from.Media.Noun()}, but '{toPort}' on {toNode} expects {to.Media.Noun()}.",
                $"Connect an output that carries {to.Media.Noun()} to this socket.");

        if (problems.Contains(ConnectionProblem.CollectionToSingle))
        {
            var count = knownStreamCount is { } n
                ? $" containing {n} {noun} track{(n == 1 ? "" : "s")}"
                : $" that can contain several {noun} tracks";
            var needsDecode = problems.Contains(ConnectionProblem.NeedsDecode);
            var what = needsDecode ? $"one decoded {noun} stream" : $"one {noun} stream";
            var message =
                $"'{toPort}' on {toNode} processes {what} at a time, but '{fromPort}' on {fromNode} is a collection{count}.";
            var hint = $"Add a Select {Cap(noun)} Stream node to choose one track first" +
                       (needsDecode ? $", then a Decode {Cap(noun)} node to turn it into {decodedThing}." : ".");
            return (message, hint);
        }

        if (problems.Contains(ConnectionProblem.NeedsDecode))
            return (
                $"'{fromPort}' on {fromNode} carries encoded (compressed) {noun}, but {toNode} works on decoded {decodedThing}.",
                $"Insert a Decode {Cap(noun)} node between them. Filters and edits need raw {decodedThing}; compressed data can only be copied.");

        if (problems.Contains(ConnectionProblem.NeedsEncode))
            return (
                $"'{fromPort}' on {fromNode} carries decoded {(noun == "audio" ? "samples" : "frames")}, but '{toPort}' on {toNode} expects encoded {noun} streams.",
                $"Insert an Encode {Cap(noun)} node first. Raw data is far too large to store, so it must be compressed with a codec.");

        if (problems.Contains(ConnectionProblem.ClipToStream))
            return (
                $"'{fromPort}' on {fromNode} is a whole media clip (all of its streams plus timing), but '{toPort}' on {toNode} needs {Article(to.DisplayName)}.",
                "Take streams from the Media Input's stream outputs instead, or send the clip to a node that accepts clips, such as Trim, Concatenate Clips or Export Clip.");

        if (problems.Contains(ConnectionProblem.StreamToClip))
            return (
                $"'{fromPort}' on {fromNode} is {Article(from.DisplayName)}, but '{toPort}' on {toNode} needs a whole media clip.",
                "Connect the Clip output of a Media Input (or of another clip node such as Trim) instead.");

        return (
            $"'{fromPort}' on {fromNode} ({from.DisplayName}) cannot be connected to '{toPort}' on {toNode} ({to.DisplayName}); they are different kinds of data.",
            $"Connect something that produces {Article(to.DisplayName)}.");
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static string Article(string name) =>
        (name.Length > 0 && "AEIOUaeiou".Contains(name[0]) ? "an " : "a ") + name;
}
