using System.Globalization;
using NodeEditor.Core.Graph;
using NodeEditor.Media;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;

namespace NodeEditor.Core.Nodes;

/// <summary>
/// A ramp slider: a bar with two draggable markers (like the stops of Blender's colour ramp) that edits a range. In the mode named by
/// <paramref name="UnitSetting"/> = "time" the markers set <paramref name="TimeStart"/> and <paramref name="TimeEnd"/> (seconds along the bar);
/// in "normalized" they set <paramref name="FractionStart"/> and <paramref name="FractionEnd"/> (0 to 1). In any other mode no ramp is shown.
/// </summary>
/// <summary>
/// Tells a node to draw a picture of what is plugged in with a draggable rectangle above its other settings. The four settings named
/// hold the rectangle (left, top, width, height in pixels of that picture): the rectangle only edits them, so saved files, sockets and the command
/// keep working as before. <see cref="Kind"/> says what the rectangle means: <c>crop</c> (the kept part), <c>cover</c> (a part that is hidden or
/// blurred), <c>box</c> (a box drawn on the picture) or <c>pad</c> (a canvas around the picture that may reach past its edges).
/// </summary>
public sealed record RegionDef(string Kind, string X, string Y, string Width, string Height);

public sealed record RampDef(string UnitSetting, string TimeStart, string TimeEnd, string? TimeDuration, string FractionStart, string FractionEnd);

/// <summary>What an inspector node shows inside itself: a heading and up to eight lines.</summary>
public sealed record InspectReport(string Title, IReadOnlyList<string> Lines);

/// <summary>
/// Tells a node to draw its roller picker (four independently spinning columns and a timestamp field) above its other settings. The four
/// settings named are the real values: the picker only edits them, so sockets, saved files and the inspector keep working as before.
/// </summary>
public sealed record RollerDef(string Hours, string Minutes, string Seconds, string Milliseconds, string Frames, string Fps);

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
    Utility,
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
        NodeCategory.Utility => "Utilities",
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

    /// <summary>An older, combined socket kept so projects that use it still load and compile. It is only drawn while something is connected to it.</summary>
    public bool HiddenUnlessConnected { get; init; }

    /// <summary>Studio mode: show this socket only when the inspected file has what it carries (chapters, tags). Developer mode always shows it.</summary>
    public Func<MediaInfo, bool>? PresentWhen { get; init; }

    /// <summary>The setting this socket can fill in. A value connected here replaces what is typed in that field.</summary>
    public string? SettingId { get; init; }

    /// <summary>True for a Number or Text socket: it carries a plain value, not media, and the FFmpeg backend never sees it.</summary>
    public bool IsValue => Type.Form is DataForm.Number or DataForm.Text or DataForm.Time;

    public string ResolveDocId(string nodeTypeId, bool isInput) =>
        DocId ?? $"port/{nodeTypeId}/{(isInput ? "in" : "out")}/{Id}";
}

/// <summary>
/// A numbered row of output sockets, one per stream: Video 1, Audio 1, Audio 2 ... In Studio mode a node shows exactly as many as the
/// inspected file has; in Developer mode the author chooses how many (the "+" on the node), because the file is not here to look at.
/// </summary>
public sealed record PortFamily(string Prefix, string DisplayName, MediaKind Kind, string CountSetting, string DocId, int DefaultCount = 0)
{
    /// <summary>No node can ask for more than this many sockets of one kind.</summary>
    public const int Max = 64;

    /// <summary>Settings saved by older versions: a Media Input's "assume it has audio" being false meant no audio socket.</summary>
    public string? LegacyFlag { get; init; }
    /// <summary>
    /// The sockets are not offered any more (no "+", none drawn from the file), but a project that already connected one keeps working.
    /// Media Input works like this now: it hands over combined streams and a Separate Streams node splits them.
    /// </summary>
    public bool OnlyWhenConnected { get; init; }
    /// <summary>The socket after which the family is listed.</summary>
    public string InsertAfter { get; init; } = "";
    public string? Help { get; init; }

    public string IdFor(int number) => Prefix + number.ToString(CultureInfo.InvariantCulture);
    public string NameFor(int number) => $"{DisplayName} {number}";
    public SocketType Type => SocketType.Stream(Kind);

    /// <summary>True for "audio2" style ids (a number from 1 to <see cref="Max"/> after the prefix).</summary>
    public bool TryParse(string id, out int number)
    {
        number = 0;
        if (!id.StartsWith(Prefix, StringComparison.Ordinal) || id.Length == Prefix.Length) return false;
        var tail = id.AsSpan(Prefix.Length);
        foreach (var ch in tail) if (ch is < '0' or > '9') return false;
        if (!int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out number)) return false;
        return number is >= 1 and <= Max && IdFor(number) == id;
    }

    public PortDefinition Port(int number) => new(IdFor(number), NameFor(number), Type, DocId: DocId) { Help = Help };

    /// <summary>How many sockets the author declared (Developer mode). Projects saved before the counts existed keep what they had.</summary>
    public int Count(SettingsReader settings)
    {
        if (!settings.HasValue(CountSetting))
            return LegacyFlag is not null && settings.HasValue(LegacyFlag) && !settings.Bool(LegacyFlag) ? 0 : DefaultCount;
        return Math.Clamp(settings.Int(CountSetting), 0, Max);
    }
}

/// <summary>A value node cannot work something out (divide by zero, a time it cannot read). The message is shown to the user as it is.</summary>
public sealed class ValueException : Exception
{
    public ValueException(string message, string? hint = null, string? settingId = null) : base(message) { Hint = hint; SettingId = settingId; }
    public string? Hint { get; }
    public string? SettingId { get; }
}

public enum SettingKind { Text, Path, Integer, Number, Boolean, Choice, Time, Folder }

/// <summary>How a setting that holds a colour is written, which decides what the colour picker puts into the field.</summary>
public enum ColorStyle
{
    /// <summary>Not a colour.</summary>
    None,
    /// <summary>FFmpeg colours: a name (red), or 0xRRGGBB, optionally followed by @opacity (0xFF0000@0.5).</summary>
    Ffmpeg,
    /// <summary>Exactly six hex digits (RRGGBB), as subtitle styles want them.</summary>
    Hex6,
}

public sealed record ChoiceOption(string Value, string Label, string? Help = null)
{
    /// <summary>Full documentation for this entry (a filter in a filter dropdown, say). Becomes the entry's What / Why / When / example text.</summary>
    public ChoiceDetail? Detail { get; init; }
}

/// <summary>The long form of a dropdown entry's documentation.</summary>
public sealed record ChoiceDetail(string What, string Why, string WhenToUse)
{
    public string? Example { get; init; }
    /// <summary>The FFmpeg names behind the entry, for people who want to see what is really being run.</summary>
    public IReadOnlyList<string> FfmpegOptions { get; init; } = Array.Empty<string>();
}

/// <summary>What a setting's dynamic options may depend on: the node's settings and the inspected file (null when it is unknown, as in Developer mode).</summary>
public sealed record DynamicChoiceContext(SettingsReader Settings, NodeEditor.Media.MediaInfo? Media, WorkflowMode Mode);

/// <summary>Show the setting only while another setting has a given value (UI hint, never affects validity by itself).</summary>
public sealed record SettingCondition(string SettingId, object Value);

public sealed record SettingDefinition(string Id, string DisplayName, SettingKind Kind, object? Default)
{
    public IReadOnlyList<ChoiceOption>? Choices { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public string? Unit { get; init; }
    public bool Advanced { get; init; }
    /// <summary>When not None the field holds a colour and gets a swatch that opens a colour wheel.</summary>
    public ColorStyle Color { get; init; }
    /// <summary>Kept in the project but never shown as a field (a socket count the "+" on the node changes, say).</summary>
    public bool Hidden { get; init; }
    /// <summary>
    /// The field also appears as a socket on the node (a Text socket for text, folders, paths and times; a Number socket for numbers), so another
    /// node can supply the value. While something is connected, the field itself is hidden.
    /// </summary>
    public bool Socket
    {
        // Every text, path, folder, time and number field can be driven by another node, so no field is the odd one out.
        // A field that decides how many sockets the node has (a "number of inputs") cannot be: it would change its own sockets.
        get => _socket ?? (!Hidden && Kind is SettingKind.Text or SettingKind.Path or SettingKind.Folder or SettingKind.Time or SettingKind.Integer or SettingKind.Number
                           && !Id.EndsWith("Count", StringComparison.Ordinal));
        init => _socket = value;
    }
    private readonly bool? _socket;
    /// <summary>Only meaningful in Developer (Export) mode, where files are not inspected; hidden in Studio mode. Saved values are kept.</summary>
    public bool ExportOnly { get; init; }
    /// <summary>Groups related choices (e.g. "video-codec") so their explanations are written once and shared.</summary>
    public string? ChoiceGroup { get; init; }
    public string? DocId { get; init; }
    public SettingCondition? VisibleWhen { get; init; }
    /// <summary>Quick help for this setting; becomes its documentation entry unless one is written separately.</summary>
    public string? Help { get; init; }
    public string? DetailedHelp { get; init; }

    /// <summary>
    /// A text field that turns into a dropdown when the options can be worked out: from the node's other settings and the inspected file
    /// behind the input named by <see cref="ChoicesPort"/>. Returning null leaves it an ordinary text field (nothing to offer yet).
    /// </summary>
    public Func<DynamicChoiceContext, IReadOnlyList<ChoiceOption>?>? ChoicesFrom { get; init; }
    /// <summary>The input whose upstream file <see cref="ChoicesFrom"/> looks at.</summary>
    public string? ChoicesPort { get; init; }
    /// <summary>True when changing this setting changes which sockets the node has (Trim's "Trim what"): connections that no longer fit are removed with the change, as one undo step.</summary>
    public bool ChangesSockets { get; init; }
    /// <summary>When this setting changes, the setting with this id is set to its first dynamic option (a value that fitted the old choice rarely fits the new one).</summary>
    public string? ResetsOnChange { get; init; }

    public string ResolveDocId(string nodeTypeId) => DocId ?? $"setting/{nodeTypeId}/{Id}";

    /// <summary>False while this field is hidden by another setting's value (the frame fields while trimming by time, say).</summary>
    public bool AppliesTo(SettingsReader reader)
    {
        if (VisibleWhen is not { } when) return true;
        var expected = when.Value switch { bool b => b ? "true" : "false", var o => Convert.ToString(o, CultureInfo.InvariantCulture) ?? "" };
        return string.Equals(reader.String(when.SettingId), expected, StringComparison.Ordinal);
    }

    /// <summary>The socket this field offers, or null when it is not meant to take a value from another node.</summary>
    public PortDefinition? ValuePort(string nodeTypeId) => !Socket || Hidden || Kind is SettingKind.Boolean or SettingKind.Choice ? null
        : new PortDefinition(Id, DisplayName, Kind is SettingKind.Integer or SettingKind.Number ? SocketType.Number : Kind is SettingKind.Time ? SocketType.Time : SocketType.Text, Optional: true, DocId: ResolveDocId(nodeTypeId))
        { SettingId = Id };      // no Help of its own: it shares the field's explanation (same DocId)

    public string? ChoiceDocId(string value) => ChoiceGroup is null ? null : $"choice/{ChoiceGroup}/{value}";

    public static SettingDefinition Text(string id, string name, string? dflt = "") => new(id, name, SettingKind.Text, dflt);
    public static SettingDefinition Path(string id, string name) => new(id, name, SettingKind.Path, "");
    public static SettingDefinition Folder(string id, string name) => new(id, name, SettingKind.Folder, "");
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

/// <summary>An output file is a destination folder plus a file name, joined here. Nodes and the compiler only ever see the joined path.</summary>
public static class OutputPaths
{
    public const string PathId = "path", FolderId = "folder", NameId = "name", ContainerId = "container";

    /// <summary>
    /// Splits a typed file name and the chosen container into the name (no extension) and the container to use. An extension typed in the
    /// name that is one of the known containers is respected (so projects saved before the dropdown existed, and graphs built in code,
    /// keep the file they always meant); the editor moves such an extension into the dropdown as soon as it is typed.
    /// </summary>
    public static (string Name, string Container) Resolve(string? typedName, string? chosen, IEnumerable<string> known, string fallback)
    {
        var name = (typedName ?? "").Trim();
        var knownSet = new HashSet<string>(known, StringComparer.OrdinalIgnoreCase);
        var slash = name.LastIndexOfAny(new[] { '/', '\\' });
        var dot = name.LastIndexOf('.');
        var ext = dot > slash + 1 && dot < name.Length - 1 ? name[(dot + 1)..] : null;
        if (ext is not null && knownSet.Contains(ext)) return (name[..dot], ext.ToLowerInvariant());
        return (name, string.IsNullOrWhiteSpace(chosen) ? fallback : chosen.Trim().ToLowerInvariant());
    }

    public static string Combine(string? folder, string? name)
    {
        folder = (folder ?? "").Trim(); name = (name ?? "").Trim();
        if (name.Length == 0) return "";
        if (IsRooted(name)) return name;                         // a full path typed into the name wins; nothing is doubled up
        if (folder.Length == 0) return "";
        var sep = folder.Contains('\\') && !folder.Contains('/') ? '\\' : '/';
        return folder.TrimEnd('/', '\\') + sep + name.TrimStart('/', '\\');
    }

    /// <summary>Splits a full path at its last separator (either kind), for projects saved with a single path.</summary>
    public static (string Folder, string Name) Split(string path)
    {
        var i = path.LastIndexOfAny(new[] { '/', '\\' });
        if (i < 0) return ("", path);
        var folder = path[..i];
        if (folder.Length == 0 || (folder.Length == 2 && folder[1] == ':')) folder = path[..(i + 1)];     // "/" and "C:\"
        return (folder, path[(i + 1)..]);
    }

    /// <summary>
    /// Projects saved before outputs had a folder and a name keep one "path" setting. This writes it as folder + name once, when the
    /// project is opened, so editing either part afterwards behaves normally. Returns how many nodes were converted.
    /// </summary>
    public static int MigrateLegacy(NodeEditor.Core.Graph.Workflow workflow, NodeCatalog catalog)
    {
        var converted = 0;
        foreach (var node in workflow.Nodes)
        {
            var def = catalog.Find(node.TypeId);
            if (def is null || def.FindSetting(FolderId) is null || def.FindSetting(NameId) is null) continue;
            if (!node.Settings.TryGetValue(PathId, out var raw) || raw is not string { Length: > 0 } path) continue;
            var hasNew = (node.Settings.TryGetValue(FolderId, out var f) && f is string { Length: > 0 }) || (node.Settings.TryGetValue(NameId, out var n) && n is string { Length: > 0 });
            if (!hasNew)
            {
                var (folder, name) = Split(path);
                node.Settings[FolderId] = folder; node.Settings[NameId] = name;
                converted++;
            }
            node.Settings.Remove(PathId);
        }
        // Outputs that have a Container dropdown: a project saved before it existed carries the extension in the name; move it over.
        foreach (var node in workflow.Nodes)
        {
            var def = catalog.Find(node.TypeId);
            if (def?.FindSetting(ContainerId) is not { Choices: { Count: > 0 } choices } cdef || def.FindSetting(NameId) is null) continue;
            if (node.Settings.TryGetValue(ContainerId, out var have) && have is string { Length: > 0 }) continue;
            if (!node.Settings.TryGetValue(NameId, out var rawName) || rawName is not string { Length: > 0 } typed) continue;
            var (bare, container) = Resolve(typed, null, choices.Select(o => o.Value), Convert.ToString(cdef.Default, System.Globalization.CultureInfo.InvariantCulture) ?? "");
            if (bare == typed.Trim()) continue;                  // no known extension in the name: the default container applies
            node.Settings[NameId] = bare; node.Settings[ContainerId] = container;
            converted++;
        }
        // Trim Video and Trim Audio became one Trim node with a "Trim what" dropdown; the sockets keep their ids, so connections carry over.
        foreach (var (oldType, target) in new[] { ("video.trim", "video"), ("audio.trim", "audio") })
            foreach (var node in workflow.Nodes.Where(n => n.TypeId == oldType).ToList())
            {
                workflow.ReplaceNodeType(node.Id, "clip.trim", n => n.Settings["target"] = target);
                converted++;
            }
        // Combine Streams into Clip used to have fixed "video" and "audio" sockets; they are now the numbered video1 and audio1.
        foreach (var node in workflow.Nodes)
        {
            if (catalog.Find(node.TypeId)?.DynamicInput is not { IsKinded: true }) continue;
            foreach (var old in workflow.Connections.Where(c => c.ToNode == node.Id && c.ToPort is "video" or "audio").ToList())
            {
                workflow.RemoveConnection(old.Id);
                workflow.AddExistingConnection(new NodeEditor.Core.Graph.Connection
                {
                    Id = old.Id, FromNode = old.FromNode, FromPort = old.FromPort, ToNode = old.ToNode, ToPort = old.ToPort + "1", Order = old.Order, Waypoints = old.Waypoints,
                });
                converted++;
            }
        }
        return converted;
    }

    private static bool IsRooted(string p) => p.StartsWith('/') || p.StartsWith('\\') || (p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/'));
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
        // Output nodes keep a destination folder and a file name; the full file path other code asks for ("path") is made from them.
        if (id == OutputPaths.PathId && _defs.ContainsKey(OutputPaths.FolderId) && _defs.ContainsKey(OutputPaths.NameId))
        {
            if (!IsSetRaw(OutputPaths.FolderId) && !IsSetRaw(OutputPaths.NameId) && _values.TryGetValue(OutputPaths.PathId, out var legacy) && legacy is string { Length: > 0 })
                return legacy;                                   // a project saved before the split: still means the same file
            var name = String(OutputPaths.NameId);
            if (_defs.TryGetValue(OutputPaths.ContainerId, out var cdef) && cdef.Choices is { Count: > 0 } && name.Trim().Length > 0)
            {
                var chosen = IsSetRaw(OutputPaths.ContainerId) ? String(OutputPaths.ContainerId) : null;
                var (bare, container) = OutputPaths.Resolve(name, chosen, cdef.Choices.Select(o => o.Value), Convert.ToString(cdef.Default, CultureInfo.InvariantCulture) ?? "");
                name = bare + "." + container;
            }
            var combined = OutputPaths.Combine(String(OutputPaths.FolderId), name);
            return combined.Length == 0 ? null : combined;
        }
        if ((id == OutputPaths.FolderId || id == OutputPaths.NameId) && !IsSetRaw(id)
            && _defs.ContainsKey(OutputPaths.FolderId) && _defs.ContainsKey(OutputPaths.NameId)
            && _values.TryGetValue(OutputPaths.PathId, out var old) && old is string { Length: > 0 } oldPath)
        {
            var (folder, name) = OutputPaths.Split(oldPath);
            return id == OutputPaths.FolderId ? folder : name;
        }
        if (_values.TryGetValue(id, out var v)) return v;
        return _defs.TryGetValue(id, out var d) ? d.Default : null;
    }

    /// <summary>True when the project itself stores a value (not just the definition's default).</summary>
    public bool HasValue(string id) => IsSetRaw(id);

    private bool IsSetRaw(string id) => _values.TryGetValue(id, out var v) && v is not null && v is not "";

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

    /// <summary>Width a new node of this type starts with, when the standard width is too narrow for its labels. Null means the standard width.</summary>
    public virtual double? PreferredWidth => null;

    /// <summary>Input sockets. May depend on settings (e.g. a concatenate node with N inputs).</summary>
    public abstract IReadOnlyList<PortDefinition> GetInputs(SettingsReader settings);
    public abstract IReadOnlyList<PortDefinition> GetOutputs(SettingsReader settings);

    /// <summary>Numbered per-stream output sockets (empty for most nodes).</summary>
    public virtual IReadOnlyList<PortFamily> OutputFamilies => Array.Empty<PortFamily>();

    /// <summary>Set on nodes whose inputs grow through a dynamic add socket (DAS); null for all others.</summary>
    public virtual DynamicInputSpec? DynamicInput => null;

    /// <summary>
    /// Finds an output by id. A numbered socket the node does not currently list (a project saved with three audio sockets,
    /// opened where the node lists one) is still found, so its connection keeps working.
    /// </summary>
    public PortDefinition? FindOutput(SettingsReader settings, string id)
    {
        var found = GetOutputs(settings).FirstOrDefault(p => p.Id == id);
        if (found is not null) return found;
        foreach (var family in OutputFamilies)
            if (family.TryParse(id, out var n)) return family.Port(n);
        return null;
    }

    /// <summary>The outputs with a chosen number of sockets per family and a filter on the fixed ones. Most nodes ignore both.</summary>
    public virtual IReadOnlyList<PortDefinition> ComposeOutputs(SettingsReader settings, Func<PortFamily, int> countOf, Func<PortDefinition, bool> include) =>
        GetOutputs(settings).Where(include).ToList();

    /// <summary>
    /// Value nodes (Text, Math, Time Convert) produce plain numbers and text instead of media. Given their own settings (already filled in from
    /// anything connected to their sockets) they return one value per output socket, or throw <see cref="ValueException"/> with an explanation.
    /// Null for every node that works on media.
    /// </summary>
    public virtual IReadOnlyDictionary<string, object?>? EvaluateValues(SettingsReader settings) => null;

    /// <summary>
    /// Inspectors (Inspect Number / Time / Text) show a value that arrives on their socket, as lines inside the node. They are worked out at once
    /// from the values themselves (no FFmpeg, any mode), write nothing and are never an execution job, but what feeds them counts as used.
    /// </summary>
    public virtual bool IsValueInspector => false;

    /// <summary>The lines an inspector shows for the value that arrives (null when the node is not an inspector).</summary>
    public virtual InspectReport? Inspect(SettingsReader settings) => null;

    /// <summary>True for nodes that only compute values.</summary>
    public bool IsValueNode => this is NodeDef { ValueEvaluator: not null };

    /// <summary>The input sockets that fill in settings (see <see cref="SettingDefinition.Socket"/>), after the node's own inputs.</summary>
    protected IEnumerable<PortDefinition> SettingSockets(IEnumerable<PortDefinition> own, SettingsReader settings)
    {
        var taken = own.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var s in Settings)
            if (s.AppliesTo(settings) && s.ValuePort(TypeId) is { } port && !taken.Contains(port.Id)) yield return port;
    }

    /// <summary>A sink produces an output file; every sink becomes at least one execution job.</summary>
    public virtual bool IsSink => false;

    /// <summary>
    /// A viewer shows what flows into it in the Preview tab and writes nothing: it is never an execution job, but it keeps the nodes
    /// feeding it from being reported as unused.
    /// </summary>
    public virtual bool IsViewer => false;

    /// <summary>
    /// For a node that splits a combined stream bundle into numbered sockets: the input that carries the bundle. The number of sockets
    /// in Studio mode is then the number of streams of the file that bundle came from. Null for every other node.
    /// </summary>
    public virtual string? CountsFromInput => null;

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
    public IReadOnlyList<PortFamily> Families { get; init; } = Array.Empty<PortFamily>();
    public Func<SettingsReader, IReadOnlyList<PortDefinition>>? DynamicInputs { get; init; }
    /// <summary>For nodes whose output sockets follow a setting (the Trim node's "Trim what"). Used in place of <see cref="OutputPorts"/> when set.</summary>
    public Func<SettingsReader, IReadOnlyList<PortDefinition>>? DynamicOutputs { get; init; }
    /// <summary>Marks the node as growing through a DAS (see <see cref="DynamicInputSpec"/>); <see cref="DynamicInputs"/> still builds the sockets.</summary>
    public DynamicInputSpec? DynamicSpec { get; init; }
    public IReadOnlyList<SettingDefinition> SettingList { get; init; } = Array.Empty<SettingDefinition>();
    public IReadOnlyList<string> KeywordList { get; init; } = Array.Empty<string>();
    public Action<NodeValidationContext>? Validator { get; init; }
    /// <summary>Set on value nodes: computes their output values from their settings.</summary>
    public Func<SettingsReader, IReadOnlyDictionary<string, object?>>? ValueEvaluator { get; init; }
    public bool Sink { get; init; }
    public bool Viewer { get; init; }
    /// <summary>Set on inspector nodes: builds what they show from the value that arrives.</summary>
    public Func<SettingsReader, InspectReport>? Inspector { get; init; }
    /// <summary>When set, the node shows the roller time picker (see <see cref="RollerDef"/>).</summary>
    public RollerDef? Roller { get; init; }
    public string? SplitsInput { get; init; }
    public bool Bridge { get; init; }
    /// <summary>When set, the node shows a ramp slider (two markers on a bar) that edits the settings it names, above its other settings.</summary>
    public RampDef? Ramp { get; init; }
    /// <summary>Shows a picture with a rectangle for four number settings.</summary>
    public RegionDef? Region { get; init; }
    public NodeHelp? HelpText { get; init; }

    public override NodeHelp? Help => HelpText;
    public override IReadOnlyList<SettingDefinition> Settings => SettingList;
    public double? PreferredWidthValue { get; init; }
    public override double? PreferredWidth => PreferredWidthValue;
    public override IReadOnlyList<string> Keywords => KeywordList;
    public override bool IsSink => Sink;
    public override bool IsViewer => Viewer;
    public override bool IsValueInspector => Inspector is not null;
    public override InspectReport? Inspect(SettingsReader settings) => Inspector?.Invoke(settings);
    public override string? CountsFromInput => SplitsInput;
    public override bool IsBridge => Bridge;

    public override IReadOnlyList<PortDefinition> GetInputs(SettingsReader settings)
    {
        var own = DynamicInputs?.Invoke(settings) ?? InputPorts;
        var sockets = SettingSockets(own, settings).ToList();
        return sockets.Count == 0 ? own : own.Concat(sockets).ToList();
    }

    public override IReadOnlyDictionary<string, object?>? EvaluateValues(SettingsReader settings) => ValueEvaluator?.Invoke(settings);

    public override IReadOnlyList<PortDefinition> GetOutputs(SettingsReader settings) =>
        DynamicOutputs is { } dyn ? dyn(settings) : Families.Count == 0 ? OutputPorts : ComposeOutputs(settings, f => f.Count(settings), _ => true);

    public override IReadOnlyList<PortFamily> OutputFamilies => Families;
    public override DynamicInputSpec? DynamicInput => DynamicSpec;

    public override IReadOnlyList<PortDefinition> ComposeOutputs(SettingsReader settings, Func<PortFamily, int> countOf, Func<PortDefinition, bool> include)
    {
        if (DynamicOutputs is { } dyn) return dyn(settings).Where(include).ToList();      // sockets that follow a setting (Trim)
        var list = new List<PortDefinition>();
        void AddFamilies(string after)
        {
            foreach (var f in Families.Where(f => f.InsertAfter == after))
                for (var i = 1; i <= Math.Clamp(countOf(f), 0, PortFamily.Max); i++) list.Add(f.Port(i));
        }
        AddFamilies("");
        foreach (var p in OutputPorts.Where(p => !p.HiddenUnlessConnected))
        {
            if (include(p)) list.Add(p);
            AddFamilies(p.Id);
        }
        foreach (var p in OutputPorts.Where(p => p.HiddenUnlessConnected && include(p))) list.Add(p);
        return list;
    }

    public override void Validate(NodeValidationContext context) => Validator?.Invoke(context);
}
