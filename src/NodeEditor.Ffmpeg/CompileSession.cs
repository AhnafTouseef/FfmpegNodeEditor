using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Media;
using NodeEditor.Media.Probing;

namespace NodeEditor.Ffmpeg;

/// <summary>A problem found while translating a node, reported to the user as a diagnostic.</summary>
public sealed class CompileException : Exception
{
    public CompileException(string message, string? hint = null, Guid? nodeId = null) : base(message)
    {
        Hint = hint; NodeId = nodeId;
    }

    public string? Hint { get; }
    public Guid? NodeId { get; set; }
}

public delegate void NodeCompiler(NodeCompileContext context);

/// <summary>Maps node type ids to the code that turns them into FFmpeg arguments. Other backends would have their own registry.</summary>
public sealed class CompilerRegistry
{
    private readonly Dictionary<string, NodeCompiler> _compilers = new(StringComparer.Ordinal);

    public CompilerRegistry Register(string typeId, NodeCompiler compiler) { _compilers[typeId] = compiler; return this; }
    public NodeCompiler? Find(string typeId) => _compilers.GetValueOrDefault(typeId);
    public IEnumerable<string> TypeIds => _compilers.Keys;

    public static CompilerRegistry CreateStandard() => StandardCompilers.RegisterAll(new CompilerRegistry());
}

/// <summary>The state of compiling one output (sink): inputs, filters and the final output arguments.</summary>
public sealed class CompileSession
{
    private readonly Dictionary<Guid, Dictionary<string, CompiledValue>> _outputs = new();
    private readonly Dictionary<string, int> _inputIndex = new(StringComparer.Ordinal);
    private readonly List<string> _inputs = new();
    private readonly List<IReadOnlyList<string>> _inputOptions = new();
    private readonly List<string> _optionsForAll = new();
    private readonly Dictionary<(Guid, string), List<CompiledValue>> _splits = new();
    private readonly Dictionary<(Guid, string), int> _claimed = new();
    private readonly List<string> _filters = new();
    private readonly HashSet<Guid> _evaluating = new();
    private int _labelCounter;

    public CompileSession(Workflow workflow, NodeCatalog catalog, CompilerRegistry compilers, IMediaInfoProvider? media)
    {
        Workflow = workflow; Catalog = catalog; Compilers = compilers; Media = media;
    }

    /// <summary>Things a node could not know (typically in Developer mode, where files are not inspected) and filled in; shown as warnings, never errors.</summary>
    public List<NodeEditor.Core.Validation.Diagnostic> Warnings { get; } = new();

    public Workflow Workflow { get; }
    public NodeCatalog Catalog { get; }
    public CompilerRegistry Compilers { get; }
    public IMediaInfoProvider? Media { get; }

    public IReadOnlyList<string> InputPaths => _inputs;
    /// <summary>Options written before each input's <c>-i</c> (e.g. <c>-loop 1 -t 5</c> for a still image).</summary>
    public IReadOnlyList<IReadOnlyList<string>> InputOptions => _inputOptions;
    /// <summary>Options that apply to every input, such as <c>-re</c> for live streaming.</summary>
    public IReadOnlyList<string> OptionsForAllInputs => _optionsForAll;

    /// <summary>The nodes that feed the output being compiled. Used to count how many consumers an output really has.</summary>
    public HashSet<Guid>? Scope { get; set; }

    public JobKind SinkKind { get; private set; } = JobKind.Render;
    public string? AnalysisKind { get; private set; }
    public IReadOnlyList<string> Filters => _filters;

    public string? SinkOutputPath { get; private set; }
    public bool SinkOverwrite { get; private set; } = true;
    public IReadOnlyList<string> SinkArguments { get; private set; } = Array.Empty<string>();

    /// <summary>The same file used twice shares one <c>-i</c>; FFmpeg decodes it once and feeds every filter that references it.</summary>
    public int RegisterInput(string path) => RegisterInput(path, Array.Empty<string>());

    /// <summary>
    /// Registers an input with options that must precede it. The same file with the same options
    /// is shared; the same file with different options (a still image's duration, a subtitle time shift) is a separate input.
    /// </summary>
    public int RegisterInput(string path, IReadOnlyList<string> options)
    {
        var key = options.Count == 0 ? path : path + "\u0001" + string.Join("\u0001", options);
        if (_inputIndex.TryGetValue(key, out var existing)) return existing;
        var index = _inputs.Count;
        _inputs.Add(path);
        _inputOptions.Add(options);
        _inputIndex[key] = index;
        return index;
    }

    public void AddOptionForAllInputs(params string[] options) => _optionsForAll.AddRange(options);

    public void SetAnalysis(string analysisKind, IReadOnlyList<string> arguments)
    {
        SinkKind = JobKind.Analysis; AnalysisKind = analysisKind; SinkOutputPath = null; SinkArguments = arguments;
    }

    public void SetStream(string url, IReadOnlyList<string> arguments)
    {
        SinkKind = JobKind.Stream; SinkOutputPath = url; SinkArguments = arguments;
    }

    /// <summary>
    /// FFmpeg lets a filter output feed only one consumer. When a node's output is wired to several
    /// nodes, it is split once and each connection receives its own copy.
    /// </summary>
    internal CompiledValue Claim(Connection c, CompiledValue value)
    {
        if (value is not (ClipValue or DecodedValue)) return value;
        var key = (c.FromNode, c.FromPort);
        var fan = Workflow.Connections.Count(x => x.FromNode == c.FromNode && x.FromPort == c.FromPort
                                                  && (Scope is null || Scope.Contains(x.ToNode)));
        if (fan <= 1) return value;

        if (!_splits.TryGetValue(key, out var copies))
        {
            copies = Enumerable.Range(0, fan).Select(_ => value).ToList();
            MediaRef[]? SplitRef(MediaRef? r, bool audio)
            {
                if (r is null || !r.IsFilterOutput) return null;
                var labels = Enumerable.Range(0, fan).Select(_ => NewLabel(audio ? "a" : "v")).ToArray();
                AddFilter($"{r.AsFilterInput}{(audio ? "asplit" : "split")}={fan}{string.Concat(labels.Select(l => $"[{l}]"))}");
                return labels.Select(l => new MediaRef(l, true, r.Origin)).ToArray();
            }

            switch (value)
            {
                case ClipValue clip:
                    var vs = SplitRef(clip.Video, false);
                    var asp = SplitRef(clip.Audio, true);
                    for (var i = 0; i < fan; i++)
                        copies[i] = clip with { Video = vs?[i] ?? clip.Video, Audio = asp?[i] ?? clip.Audio };
                    break;
                case DecodedValue d:
                    var parts = SplitRef(d.Ref, d.Kind == MediaKind.Audio);
                    for (var i = 0; i < fan; i++)
                        copies[i] = parts is null ? d : d with { Ref = parts[i] };
                    break;
            }
            _splits[key] = copies;
            _claimed[key] = 0;
        }
        var next = _claimed[key]++;
        return copies[Math.Min(next, copies.Count - 1)];
    }

    public string NewLabel(string prefix) => $"{prefix}{++_labelCounter}";
    public void AddFilter(string filter) => _filters.Add(filter);

    public void SetSink(string outputPath, bool overwrite, IReadOnlyList<string> arguments)
    {
        SinkOutputPath = outputPath; SinkOverwrite = overwrite; SinkArguments = arguments;
    }

    /// <summary>
    /// What a muted node does: every output takes what arrives on the first connected input of a compatible type (a clip stays a clip,
    /// frames stay frames). An output nothing can stand in for produces nothing, so whatever needed it says so.
    /// </summary>
    private static void PassThrough(NodeCompileContext c)
    {
        var inputs = c.Definition.GetInputs(c.Settings).Where(p => !p.IsValue && c.IsConnected(p.Id)).ToList();
        foreach (var output in c.Definition.GetOutputs(c.Settings).Where(p => !p.IsValue))
        {
            var source = inputs.FirstOrDefault(i => NodeEditor.Core.Sockets.SocketCompatibility.Check(i.Type, output.Type).IsCompatible);
            if (source is null) continue;
            var value = c.Inputs(source.Id).FirstOrDefault();
            if (value is not null) c.SetOutput(output.Id, value);
        }
    }

    public IReadOnlyDictionary<string, CompiledValue> Evaluate(Guid nodeId)
    {
        if (_outputs.TryGetValue(nodeId, out var done)) return done;
        if (!_evaluating.Add(nodeId))
            throw new CompileException("The workflow loops back on itself.", null, nodeId);

        var node = Workflow.FindNode(nodeId) ?? throw new CompileException("A connection points at a node that does not exist.");
        var def = Catalog.Get(node.TypeId);
        var compiler = Compilers.Find(node.TypeId)
            ?? throw new CompileException($"The FFmpeg backend has no implementation for '{def.DisplayName}' yet.", null, nodeId);

        var context = new NodeCompileContext(this, node, def);
        try
        {
            if (node.Muted && !def.IsSink) PassThrough(context);
            else compiler(context);
        }
        catch (CompileException ex)
        {
            ex.NodeId ??= nodeId;
            throw;
        }
        _evaluating.Remove(nodeId);
        _outputs[nodeId] = context.Outputs;
        return context.Outputs;
    }
}

/// <summary>What a node's compiler can read (settings, upstream values) and write (output values, filters).</summary>
public sealed class NodeCompileContext
{
    internal NodeCompileContext(CompileSession session, NodeInstance node, NodeDefinition definition)
    {
        Session = session; Node = node; Definition = definition;
        Settings = ReadSettings(session, node);
    }

    /// <summary>
    /// The node's settings. Number fields fed by a node that only the compiler can evaluate (the Trim node's times) are filled in here,
    /// after that node has been compiled; if such a number cannot be known the node says so instead of silently using what was typed.
    /// </summary>
    private static SettingsReader ReadSettings(CompileSession session, NodeInstance node)
    {
        List<(Guid Node, string Port)>? needed = null;
        var seen = new HashSet<Guid>();
        void Collect(Guid nodeId)
        {
            if (!seen.Add(nodeId)) return;
            foreach (var c in session.Workflow.IncomingTo(nodeId))
            {
                var from = session.Workflow.FindNode(c.FromNode);
                var def = from is null ? null : session.Catalog.Find(from.TypeId);
                if (def is null) continue;
                if (def.IsValueNode) { Collect(c.FromNode); continue; }                      // Math, Time Convert...: look at what feeds them too
                if (def.GetOutputs(SettingsReader.For(from!, def)).FirstOrDefault(p => p.Id == c.FromPort) is not { IsValue: true }) continue;
                (needed ??= new()).Add((c.FromNode, c.FromPort));
            }
        }
        Collect(node.Id);
        if (needed is null) return session.Catalog.Settings(session.Workflow, node);

        var runtime = new Dictionary<(Guid Node, string Port), object?>();
        foreach (var (fromId, port) in needed)
        {
            var outputs = session.Evaluate(fromId);
            if (outputs.TryGetValue(port, out var value) && value is NumberValue number) runtime[(fromId, port)] = number.Value;
            else
            {
                var sourceName = session.Workflow.FindNode(fromId) is { } f ? session.Catalog.Get(f.TypeId).DisplayName : "another node";
                throw new CompileException(
                    $"A number from {sourceName} is needed here, but it cannot be worked out yet.",
                    "Times as fractions need the length of the media: switch to Studio mode so the file can be inspected, or give the times directly.", node.Id);
            }
        }
        return session.Catalog.Settings(session.Workflow, node, runtime);
    }

    public CompileSession Session { get; }
    public NodeInstance Node { get; }
    public NodeDefinition Definition { get; }
    public SettingsReader Settings { get; }
    internal Dictionary<string, CompiledValue> Outputs { get; } = new();

    public string NodeName => string.IsNullOrWhiteSpace(Node.Label) ? Definition.DisplayName : Node.Label!;

    public MediaInfo? Probe(string path) => Session.Media?.Get(path);

    public bool IsConnected(string portId) => Session.Workflow.IncomingTo(Node.Id, portId).Any();

    /// <summary>The value on a single-connection input, or null when nothing is connected.</summary>
    public CompiledValue? Input(string portId)
    {
        var connections = Session.Workflow.IncomingTo(Node.Id, portId).ToList();
        if (connections.Count == 0) return null;
        if (connections.Count > 1)
            throw new CompileException($"'{portId}' on {NodeName} has several connections but accepts one.");
        return Fetch(connections[0]);
    }

    /// <summary>Every value on an input that accepts several connections, in connection order.</summary>
    public IReadOnlyList<CompiledValue> Inputs(string portId) =>
        Session.Workflow.IncomingTo(Node.Id, portId).Select(Fetch).ToList();

    public T Require<T>(string portId) where T : CompiledValue =>
        Input(portId) as T
        ?? throw new CompileException($"'{portId}' on {NodeName} is not connected to something this node can use.");

    private CompiledValue Fetch(Connection c)
    {
        var outputs = Session.Evaluate(c.FromNode);
        return outputs.TryGetValue(c.FromPort, out var v)
            ? Session.Claim(c, v)
            : throw new CompileException($"The node feeding {NodeName} did not produce '{c.FromPort}'.");
    }

    public void SetOutput(string portId, CompiledValue value) => Outputs[portId] = value;

    public CompileException Fail(string message, string? hint = null) => new(message, hint, Node.Id);

    /// <summary>Reports something the output relies on that could not be known. The code is still produced.</summary>
    public void Warn(string code, string message, string? hint = null) =>
        Session.Warnings.Add(new NodeEditor.Core.Validation.Diagnostic(code, NodeEditor.Core.Validation.Severity.Warning, message, hint, Node.Id));
}
