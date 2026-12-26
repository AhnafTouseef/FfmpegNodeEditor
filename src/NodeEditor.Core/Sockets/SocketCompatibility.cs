using NodeEditor.Media;

namespace NodeEditor.Core.Sockets;

/// <summary>Why an output socket cannot feed an input socket. A connection can have several at once.</summary>
public enum ConnectionProblem
{
    /// <summary>The source is a collection (0..n items) but the target takes exactly one item.</summary>
    CollectionToSingle,
    /// <summary>The source is encoded (compressed) but the target works on decoded frames/samples.</summary>
    NeedsDecode,
    /// <summary>The source is decoded but the target stores/muxes encoded streams.</summary>
    NeedsEncode,
    /// <summary>A whole clip was connected where a single stream (or frames/samples) is expected.</summary>
    ClipToStream,
    /// <summary>A single stream or frames/samples were connected where a whole clip is expected.</summary>
    StreamToClip,
    /// <summary>Video into audio or vice versa.</summary>
    MediaKindMismatch,
    /// <summary>Two unrelated forms, e.g. chapters into a metadata socket.</summary>
    FormMismatch,
    /// <summary>Text was connected where a number is needed. (A number can always be used as text, never the other way round.)</summary>
    TextToNumber,
}

public sealed record CompatibilityResult(
    bool IsCompatible,
    IReadOnlyList<ConnectionProblem> Problems,
    /// <summary>True when a single item is accepted by a collection input (a one-item collection).</summary>
    bool IsImplicitWidening = false)
{
    public static readonly CompatibilityResult Ok = new(true, Array.Empty<ConnectionProblem>());
}

/// <summary>
/// The single place that decides whether an output socket may feed an input socket.
/// Connections are validated on actual data form, media kind and cardinality, never on
/// "it's a media connection".
/// </summary>
public static class SocketCompatibility
{
    public static CompatibilityResult Check(SocketType output, SocketType input)
    {
        // 0. Plain values. A number can stand in for text (it is written out); text cannot stand in for a number.
        if (output.Form is DataForm.Number or DataForm.Text or DataForm.Time || input.Form is DataForm.Number or DataForm.Text or DataForm.Time)
        {
            if (output.Form == input.Form) return CompatibilityResult.Ok;
            // A time is a number of seconds, so it can go where a number or text is wanted and a number can go where a time is wanted.
            if (output.Form is DataForm.Number or DataForm.Time && input.Form is DataForm.Number or DataForm.Time) return CompatibilityResult.Ok;
            if (output.Form is DataForm.Number or DataForm.Time && input.Form == DataForm.Text) return CompatibilityResult.Ok;
            if (output.Form == DataForm.Text && input.Form is DataForm.Number or DataForm.Time) return Fail(ConnectionProblem.TextToNumber);
            return Fail(ConnectionProblem.FormMismatch);
        }

        // 0b. A viewer takes anything that carries picture or sound, and nothing else. (Never an output.)
        if (input.Form == DataForm.Any)
            return output.Form is DataForm.Clip or DataForm.Encoded or DataForm.Decoded ? CompatibilityResult.Ok : Fail(ConnectionProblem.FormMismatch);
        if (output.Form == DataForm.Any) return Fail(ConnectionProblem.FormMismatch);

        // 1. Media kind must agree first; if it does not, nothing else is worth reporting.
        if (CarriesMediaKind(output.Form) && CarriesMediaKind(input.Form))
        {
            var kindsAgree = input.Media == MediaKind.Any || output.Media == input.Media;
            if (!kindsAgree) return Fail(ConnectionProblem.MediaKindMismatch);
        }

        var problems = new List<ConnectionProblem>();

        // 2. Form.
        if (output.Form != input.Form)
        {
            switch (output.Form, input.Form)
            {
                case (DataForm.Encoded, DataForm.Decoded): problems.Add(ConnectionProblem.NeedsDecode); break;
                case (DataForm.Decoded, DataForm.Encoded): problems.Add(ConnectionProblem.NeedsEncode); break;
                case (DataForm.Clip, DataForm.Encoded or DataForm.Decoded): problems.Add(ConnectionProblem.ClipToStream); break;
                case (DataForm.Encoded or DataForm.Decoded, DataForm.Clip): problems.Add(ConnectionProblem.StreamToClip); break;
                default: problems.Add(ConnectionProblem.FormMismatch); break;
            }
        }

        // 3. Cardinality. One -> Many is a harmless widening; Many -> One needs a selector.
        var widening = false;
        if (output.Cardinality == Cardinality.Many && input.Cardinality == Cardinality.One
            && CarriesMediaKind(output.Form) && CarriesMediaKind(input.Form))
        {
            problems.Insert(0, ConnectionProblem.CollectionToSingle);
        }
        else if (output.Cardinality == Cardinality.One && input.Cardinality == Cardinality.Many
                 && output.Form == input.Form && problems.Count == 0)
        {
            widening = true;
        }

        return problems.Count == 0
            ? new CompatibilityResult(true, Array.Empty<ConnectionProblem>(), widening)
            : new CompatibilityResult(false, problems);
    }

    private static bool CarriesMediaKind(DataForm form) => form is DataForm.Encoded or DataForm.Decoded;

    private static CompatibilityResult Fail(ConnectionProblem p) => new(false, new[] { p });
}
