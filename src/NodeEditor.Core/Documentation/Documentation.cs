using System.Reflection;
using System.Text.Json;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Media.Capabilities;

namespace NodeEditor.Core.Documentation;

/// <summary>Technical reference for people who want the FFmpeg specifics.</summary>
public sealed class TechnicalReference
{
    public List<string> FfmpegOptions { get; set; } = new();
    public List<string> Examples { get; set; } = new();
    public string? Notes { get; set; }
}

/// <summary>
/// One explanation, in the layers the product promises: a quick tooltip, a detailed explanation and a
/// technical reference. Everything the UI shows as help comes from entries like this, never from
/// strings scattered through the code.
/// </summary>
public sealed class DocumentationEntry
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";

    /// <summary>One or two beginner-friendly sentences, shown on hover.</summary>
    public string Quick { get; set; } = "";

    public string? What { get; set; }
    public string? Why { get; set; }
    public string? WhenToUse { get; set; }
    public List<string> Examples { get; set; } = new();
    public List<string> Limitations { get; set; } = new();
    public List<string> Compatibility { get; set; } = new();
    public List<string> Performance { get; set; } = new();

    /// <summary>Ids of related entries ("concept/...", "node/...", "choice/...").</summary>
    public List<string> Related { get; set; } = new();

    public TechnicalReference? Technical { get; set; }
}

public interface IDocumentationProvider
{
    DocumentationEntry? Find(string id);
}

/// <summary>What an explanation should be tailored to: the machine's real FFmpeg, or the assumed target.</summary>
public sealed class DocumentationContext
{
    public WorkflowMode Mode { get; init; } = WorkflowMode.Export;
    public FfmpegCapabilities? Capabilities { get; init; }
    public TargetProfile? Target { get; init; }
}

public sealed class DocumentationCatalog : IDocumentationProvider
{
    private const string ResourceName = "NodeEditor.Core.Documentation.en.json";
    private readonly Dictionary<string, DocumentationEntry> _entries;

    public DocumentationCatalog(IEnumerable<DocumentationEntry> entries) =>
        _entries = entries.ToDictionary(e => e.Id, StringComparer.Ordinal);

    public IEnumerable<DocumentationEntry> All => _entries.Values;
    public DocumentationEntry? Find(string id) => _entries.GetValueOrDefault(id);
    public bool Has(string id) => _entries.ContainsKey(id);

    private sealed class FileDto
    {
        public int Schema { get; set; }
        public List<DocumentationEntry> Entries { get; set; } = new();
    }

    public static DocumentationCatalog LoadEmbedded()
    {
        using var stream = typeof(DocumentationCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded documentation '{ResourceName}' is missing from the build.");
        var baseCatalog = Load(stream);
        var inline = InlineDocs.Build(NodeCatalog.CreateStandard(), baseCatalog.Has).ToList();
        return new DocumentationCatalog(baseCatalog.All.Concat(inline));
    }

    public static DocumentationCatalog Load(Stream json)
    {
        var dto = JsonSerializer.Deserialize<FileDto>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? throw new JsonException("The documentation file is empty.");
        return new DocumentationCatalog(dto.Entries);
    }

    /// <summary>
    /// A sentence that says whether an encoder or container named by a documentation entry
    /// is actually available, grounded in the installed FFmpeg (Local) or the author's stated target
    /// assumptions (Export). Null when nothing can honestly be said.
    /// </summary>
    public static string? AvailabilityNote(string kind, string name, DocumentationContext context)
    {
        var label = kind switch { "encoder" => "encoder", "muxer" => "container", "filter" => "filter", _ => kind };

        if (context.Mode == WorkflowMode.Local && context.Capabilities is { } caps)
        {
            var has = kind switch
            {
                "encoder" => caps.HasEncoder(name),
                "muxer" => caps.HasMuxer(name),
                "filter" => caps.HasFilter(name),
                _ => (bool?)null,
            };
            if (has is null) return null;
            var version = caps.Version is null ? "installed FFmpeg" : $"installed FFmpeg {caps.Version}";
            var hardware = kind == "encoder" && (name.Contains("_nvenc") || name.Contains("_qsv") || name.Contains("_amf") || name.Contains("_vaapi"))
                ? " Being listed only means FFmpeg was built with support; it still needs a matching GPU and driver to work."
                : "";
            return has.Value
                ? $"Your {version} includes the '{name}' {label}.{hardware}"
                : $"Your {version} does not include the '{name}' {label}.";
        }

        if (context.Mode == WorkflowMode.Export)
        {
            if (kind == "encoder" && context.Target?.AssumedEncoders is { } assumed)
                return assumed.Contains(name, StringComparer.Ordinal)
                    ? $"Your target assumptions say the '{name}' encoder is available there."
                    : $"Your target assumptions do not list the '{name}' encoder; it may be missing on the machine that runs the command.";
            return $"Developer mode: whether the '{name}' {label} exists on the machine that will run this cannot be checked from here.";
        }
        return null;
    }
}
