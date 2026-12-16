using System.Globalization;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;

namespace NodeEditor.Core.Nodes;

public enum NodeCategory
{
    InputSource,
    StreamManagement,
    ClipEditing,
    VideoProcessing,
    AudioProcessing,
    SubtitleProcessing,
    ImageProcessing,
    FilteringCompositing,
    EncodingDecoding,
    ContainerMuxing,
    Streaming,
    Analysis,
    Advanced,
}

public static class NodeCategoryNames
{
    public static string Display(this NodeCategory c) => c switch
    {
        NodeCategory.InputSource => "Input & Source",
        NodeCategory.StreamManagement => "Stream Management",
        NodeCategory.ClipEditing => "Sequential Editing",
        NodeCategory.VideoProcessing => "Video Processing",
        NodeCategory.AudioProcessing => "Audio Processing",
        NodeCategory.SubtitleProcessing => "Subtitle Processing",
        NodeCategory.ImageProcessing => "Image Processing",
        NodeCategory.FilteringCompositing => "Filtering & Compositing",
        NodeCategory.EncodingDecoding => "Encoding & Decoding",
        NodeCategory.ContainerMuxing => "Container & Muxing",
        NodeCategory.Streaming => "Streaming",
        NodeCategory.Analysis => "Analysis & Inspection",
        NodeCategory.Advanced => "Advanced",
        _ => c.ToString(),
    };
}

/// <summary>An input or output socket on a node type.</summary>
/// <param name="AllowMultiple">Only meaningful on inputs: several connections feed the same socket, consumed in connection order.</param>
/// <param name="DocId">Overrides the conventional documentation id (shared by nodes that expose the same socket).</param>
public sealed record PortDefinition(
    string Id,
    string DisplayName,
    SocketType Type,
    bool Optional = false,
    bool AllowMultiple = false,
    string? DocId = null)
{
    /// <summary>Quick help shown on hover. Used to build this port's documentation entry when none is written separately.</summary>
    public string? Help { get; init; }

    public string ResolveDocId(string nodeTypeId, bool isInput) =>
        DocId ?? $"port/{nodeTypeId}/{(isInput ? "in" : "out")}/{Id}";
}

public enum SettingKind { Text, Path, Integer, Number, Boolean, Choice, Time }

public sealed record ChoiceOption(string Value, string Label, string? Help = null);

/// <summary>Show the setting only while another setting has a given value (UI hint, never affects validity by itself).</summary>
public sealed record SettingCondition(string SettingId, object Value);

public sealed record SettingDefinition(string Id, string DisplayName, SettingKind Kind, object? Default)
{
    public IReadOnlyList<ChoiceOption>? Choices { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public string? Unit { get; init; }
    public bool Advanced { get; init; }
    /// <summary>Groups related choices (e.g. "video-codec") so their explanations are written once and shared.</summary>
    public string? ChoiceGroup { get; init; }
    public string? DocId { get; init; }
    public SettingCondition? VisibleWhen { get; init; }
    /// <summary>Quick help for this setting; becomes its documentation entry unless one is written separately.</summary>
    public string? Help { get; init; }
    public string? DetailedHelp { get; init; }

    public string ResolveDocId(string nodeTypeId) => DocId ?? $"setting/{nodeTypeId}/{Id}";

    public string? ChoiceDocId(string value) => ChoiceGroup is null ? null : $"choice/{ChoiceGroup}/{value}";

    public static SettingDefinition Text(string id, string name, string? dflt = "") => new(id, name, SettingKind.Text, dflt);
    public static SettingDefinition Path(string id, string name) => new(id, name, SettingKind.Path, "");
    public static SettingDefinition Time(string id, string name, string? dflt = null) => new(id, name, SettingKind.Time, dflt);
    public static SettingDefinition Bool(string id, string name, bool dflt) => new(id, name, SettingKind.Boolean, dflt);
    public static SettingDefinition Int(string id, string name, long? dflt, double? min = null, double? max = null) =>
        new(id, name, SettingKind.Integer, dflt) { Min = min, Max = max };
    public static SettingDefinition Number(string id, string name, double? dflt, double? min = null, double? max = null) =>
        new(id, name, SettingKind.Number, dflt) { Min = min, Max = max };
    /// <summary>A choice whose options each carry their own one-line explanation.</summary>
    public static SettingDefinition ChoiceH(string id, string name, string dflt, string group, params (string Value, string Label, string Help)[] options) =>
        new(id, name, SettingKind.Choice, dflt)
        {
            ChoiceGroup = group,
            Choices = options.Select(o => new ChoiceOption(o.Value, o.Label, o.Help)).ToList(),
        };

    public static SettingDefinition Choice(string id, string name, string dflt, string group, params (string Value, string Label)[] options) =>
        new(id, name, SettingKind.Choice, dflt)
        {
            ChoiceGroup = group,
            Choices = options.Select(o => new ChoiceOption(o.Value, o.Label)).ToList(),
        };
}

/// <summary>Help text a node definition carries itself; turned into its documentation entry by <c>InlineDocs</c>.</summary>
public sealed record NodeHelp(string Quick, string What, string Why, string WhenToUse)
{
    public IReadOnlyList<string> Limitations { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> FfmpegOptions { get; init; } = Array.Empty<string>();
    public string? Notes { get; init; }
}

/// <summary>
/// Reads a node's settings with the definition's defaults as fallback, so graphs saved by an older
/// version (missing newer settings) keep working.
/// </summary>
public sealed class SettingsReader
{
    private readonly IReadOnlyDictionary<string, object?> _values;
    private readonly IReadOnlyDictionary<string, SettingDefinition> _defs;

    public SettingsReader(IReadOnlyDictionary<string, object?> values, IEnumerable<SettingDefinition>? definitions)
    {
        _values = values;
        _defs = (definitions ?? Enumerable.Empty<SettingDefinition>()).ToDictionary(d => d.Id);
    }

    public static SettingsReader For(NodeInstance node, NodeDefinition? def) => new(node.Settings, def?.Settings);

    public bool IsSet(string id) => _values.TryGetValue(id, out var v) && v is not null && v is not "";

    public object? Raw(string id)
    {
        if (_values.TryGetValue(id, out var v)) return v;
        return _defs.TryGetValue(id, out var d) ? d.Default : null;
    }

    public string String(string id) => Raw(id) switch
    {
        null => "",
        string s => s,
        bool b => b ? "true" : "false",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        var o => Convert.ToString(o, CultureInfo.InvariantCulture) ?? "",
    };

    public string? OptionalString(string id)
    {
        var s = String(id);
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    public double? OptionalDouble(string id) => Raw(id) switch
    {
        null => null,
        long l => l,
        double d => d,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    public double Double(string id) => OptionalDouble(id) ?? 0;

    public long? OptionalLong(string id) => Raw(id) switch
    {
        null => null,
        long l => l,
        double d when d == Math.Floor(d) => (long)d,
        string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) => l,
        _ => null,
    };

    public int? OptionalInt(string id) => OptionalLong(id) is { } l ? (int)Math.Clamp(l, int.MinValue, int.MaxValue) : null;
    public int Int(string id) => OptionalInt(id) ?? 0;

    public bool Bool(string id) => Raw(id) switch
    {
        bool b => b,
        string s => s.Equals("true", StringComparison.OrdinalIgnoreCase),
        long l => l != 0,
        _ => false,
    };
}

/// <summary>
/// Describes a node type: its sockets, settings and validation rules. It deliberately knows nothing
/// about how the node executes; each backend (FFmpeg today) supplies that separately.
/// </summary>
public abstract class NodeDefinition
{
    public abstract string TypeId { get; }
    public abstract string DisplayName { get; }
    public abstract NodeCategory Category { get; }

    public virtual string DocId => $"node/{TypeId}";
    public virtual IReadOnlyList<string> Keywords => Array.Empty<string>();
    public virtual NodeHelp? Help => null;
    public virtual IReadOnlyList<SettingDefinition> Settings => Array.Empty<SettingDefinition>();

    /// <summary>Input sockets. May depend on settings (e.g. a concatenate node with N inputs).</summary>
    public abstract IReadOnlyList<PortDefinition> GetInputs(SettingsReader settings);
    public abstract IReadOnlyList<PortDefinition> GetOutputs(SettingsReader settings);

    /// <summary>A sink produces an output file; every sink becomes at least one execution job.</summary>
    public virtual bool IsSink => false;

    /// <summary>
    /// A bridge converts one kind of data to another without changing it (a clip into its frames, say).
    /// The editor may insert one by itself when the user connects two sockets that only differ by that conversion.
    /// </summary>
    public virtual bool IsBridge => false;

    /// <summary>Node-specific rules: setting ranges, target requirements, stream availability.</summary>
    public virtual void Validate(NodeValidationContext context) { }

    public SettingDefinition? FindSetting(string id) => Settings.FirstOrDefault(s => s.Id == id);
}

/// <summary>The common, data-driven way to declare a node type.</summary>
public sealed class NodeDef : NodeDefinition
{
    private readonly string _typeId;
    private readonly string _displayName;
    private readonly NodeCategory _category;

    public NodeDef(string typeId, string displayName, NodeCategory category)
    {
        _typeId = typeId; _displayName = displayName; _category = category;
    }

    public override string TypeId => _typeId;
    public override string DisplayName => _displayName;
    public override NodeCategory Category => _category;

    public IReadOnlyList<PortDefinition> InputPorts { get; init; } = Array.Empty<PortDefinition>();
    public IReadOnlyList<PortDefinition> OutputPorts { get; init; } = Array.Empty<PortDefinition>();
    public Func<SettingsReader, IReadOnlyList<PortDefinition>>? DynamicInputs { get; init; }
    public IReadOnlyList<SettingDefinition> SettingList { get; init; } = Array.Empty<SettingDefinition>();
    public IReadOnlyList<string> KeywordList { get; init; } = Array.Empty<string>();
    public Action<NodeValidationContext>? Validator { get; init; }
    public bool Sink { get; init; }
    public bool Bridge { get; init; }
    public NodeHelp? HelpText { get; init; }

    public override NodeHelp? Help => HelpText;
    public override IReadOnlyList<SettingDefinition> Settings => SettingList;
    public override IReadOnlyList<string> Keywords => KeywordList;
    public override bool IsSink => Sink;
    public override bool IsBridge => Bridge;

    public override IReadOnlyList<PortDefinition> GetInputs(SettingsReader settings) =>
        DynamicInputs?.Invoke(settings) ?? InputPorts;

    public override IReadOnlyList<PortDefinition> GetOutputs(SettingsReader settings) => OutputPorts;

    public override void Validate(NodeValidationContext context) => Validator?.Invoke(context);
}
