namespace NodeEditor.Presentation;

/// <summary>
/// One code box: the command for one output node. <see cref="IsDraft"/> means it still has placeholders for the folder and file name;
/// <see cref="IsProblem"/> means the output cannot be built yet, and <see cref="Notes"/> then lists what to fix.
/// </summary>
public sealed record CommandBlock(
    Guid NodeId,
    string Title,
    string Subtitle,
    string Text,
    bool IsDraft,
    bool IsProblem,
    IReadOnlyList<string> Notes,
    IReadOnlyList<CodeToken> Tokens)
{
    public bool HasNotes => Notes.Count > 0;

    /// <summary>Same output node and same content, so a view showing it need not be rebuilt.</summary>
    public bool SameAs(CommandBlock other) =>
        NodeId == other.NodeId && Title == other.Title && Subtitle == other.Subtitle && Text == other.Text
        && IsDraft == other.IsDraft && IsProblem == other.IsProblem && Notes.SequenceEqual(other.Notes);
}
