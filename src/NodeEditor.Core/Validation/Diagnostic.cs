using NodeEditor.Core.Nodes;
using NodeEditor.Media.Capabilities;
using NodeEditor.Media.Probing;

namespace NodeEditor.Core.Validation;

public enum Severity { Info, Warning, Error }

/// <summary>
/// One finding from validation or compilation, written for the person using the tool.
/// <see cref="Message"/> says what is wrong and why; <see cref="Hint"/> says what to do about it.
/// </summary>
public sealed record Diagnostic(
    string Code,
    Severity Severity,
    string Message,
    string? Hint = null,
    Guid? NodeId = null,
    Guid? ConnectionId = null,
    string? PortId = null,
    string? SettingId = null,
    string? DocId = null)
{
    public override string ToString() =>
        $"{Severity.ToString().ToUpperInvariant()} [{Code}] {Message}" + (Hint is null ? "" : $" {Hint}");
}

public sealed class ValidationReport
{
    private readonly List<Diagnostic> _items = new();

    public IReadOnlyList<Diagnostic> Items => _items;
    public IEnumerable<Diagnostic> Errors => _items.Where(d => d.Severity == Severity.Error);
    public IEnumerable<Diagnostic> Warnings => _items.Where(d => d.Severity == Severity.Warning);
    public bool HasErrors => _items.Any(d => d.Severity == Severity.Error);

    public void Add(Diagnostic d) => _items.Add(d);
    public IEnumerable<Diagnostic> ForNode(Guid id) => _items.Where(d => d.NodeId == id);
    public bool Has(string code) => _items.Any(d => d.Code == code);
}

/// <summary>What validation and compilation may consult. Everything optional is genuinely optional.</summary>
public sealed class ValidationEnvironment
{
    public required NodeCatalog Catalog { get; init; }

    /// <summary>Probed information about input files. Null means "nothing is known about any file".</summary>
    public IMediaInfoProvider? Media { get; init; }

    /// <summary>The local FFmpeg's abilities. Only consulted in Local mode.</summary>
    public FfmpegCapabilities? Capabilities { get; init; }
}
