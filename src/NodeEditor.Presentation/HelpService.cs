using NodeEditor.Core.Documentation;
using NodeEditor.Core.Graph;
using NodeEditor.Media.Capabilities;

namespace NodeEditor.Presentation;

/// <summary>One place the UI asks "what do I show when the user hovers or presses F1 on this?".</summary>
public sealed class HelpService
{
    private readonly DocumentationCatalog _docs;
    public HelpService(DocumentationCatalog docs) => _docs = docs;

    public FfmpegCapabilities? Capabilities { get; set; }
    public Func<TargetProfile?> Target { get; set; } = () => null;

    public DocumentationEntry? Find(string? id) => id is null ? null : _docs.Find(id);

    /// <summary>The hover text. Never empty: an undocumented id says so instead of showing nothing.</summary>
    public string Quick(string? id, string fallbackTitle = "")
    {
        var entry = Find(id);
        if (entry is not null) return entry.Quick;
        return string.IsNullOrEmpty(fallbackTitle) ? "No explanation is available for this yet." : fallbackTitle;
    }

    /// <summary>For choices that name an encoder: whether it exists locally (Local mode) or in the stated target (Export mode).</summary>
    public string? EncoderAvailability(string encoderName)
    {
        var target = Target();
        var context = new DocumentationContext
        {
            Mode = target?.Mode ?? WorkflowMode.Local,
            Capabilities = Capabilities,
            Target = target,
        };
        return DocumentationCatalog.AvailabilityNote("encoder", encoderName, context);
    }
}
