using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Media;

namespace NodeEditor.Core.Validation;

/// <summary>What a node's own validation rule can see and report.</summary>
public sealed class NodeValidationContext
{
    private readonly ValidationReport _report;

    internal NodeValidationContext(
        Workflow workflow, NodeInstance node, NodeDefinition definition,
        ValidationEnvironment environment, ValidationReport report)
    {
        Workflow = workflow; Node = node; Definition = definition;
        Environment = environment; _report = report;
        Settings = Values.ValueGraph.Reader(workflow, environment.Catalog, node);
    }

    public Workflow Workflow { get; }
    public NodeInstance Node { get; }
    public NodeDefinition Definition { get; }
    public ValidationEnvironment Environment { get; }
    public SettingsReader Settings { get; }
    public WorkflowMode Mode => Workflow.Target.Mode;

    public void Error(string code, string message, string? hint = null, string? settingId = null, string? portId = null, string? docId = null) =>
        Add(Severity.Error, code, message, hint, settingId, portId, docId);

    public void Warning(string code, string message, string? hint = null, string? settingId = null, string? portId = null, string? docId = null) =>
        Add(Severity.Warning, code, message, hint, settingId, portId, docId);

    public void Info(string code, string message, string? hint = null, string? settingId = null, string? portId = null, string? docId = null) =>
        Add(Severity.Info, code, message, hint, settingId, portId, docId);

    private void Add(Severity s, string code, string message, string? hint, string? settingId, string? portId, string? docId)
    {
        // Output nodes have a folder and a name instead of one path: point the problem at the one that is wrong.
        if (settingId == OutputPaths.PathId && Definition.FindSetting(OutputPaths.FolderId) is not null)
        {
            var folderMissing = Settings.OptionalString(OutputPaths.FolderId) is null;
            if (code == "PATH_REQUIRED")
            {
                message = folderMissing ? "No destination folder has been chosen." : "No output name has been given.";
                hint = folderMissing ? "Choose the folder the result should be saved in." : "Type a file name with its extension, such as result.mp4.";
            }
            settingId = folderMissing ? OutputPaths.FolderId : OutputPaths.NameId;
        }
        AddCore(s, code, message, hint, settingId, portId, docId);
    }

    private void AddCore(Severity s, string code, string message, string? hint, string? settingId, string? portId, string? docId) =>
        _report.Add(new Diagnostic(code, s, message, hint, Node.Id, null, portId, settingId,
            docId ?? (settingId is null ? Definition.DocId : Definition.FindSetting(settingId)?.ResolveDocId(Definition.TypeId))));

    public IReadOnlyList<Connection> Incoming(string portId) => Workflow.IncomingTo(Node.Id, portId).ToList();
    public bool IsConnected(string portId) => Workflow.IncomingTo(Node.Id, portId).Any();

    /// <summary>
    /// The probed file feeding <paramref name="portId"/>, found by walking upstream to the Media Input.
    /// Null when nothing is connected, the source is unknown, or several different files are involved.
    /// </summary>
    public MediaInfo? SourceMedia(string portId)
    {
        var found = new List<MediaInfo>();
        var seen = new HashSet<Guid>();
        var stack = new Stack<Guid>(Workflow.IncomingTo(Node.Id, portId).Select(c => c.FromNode));
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!seen.Add(id)) continue;
            var upstream = Workflow.FindNode(id);
            if (upstream is null) continue;

            if (upstream.TypeId == StandardNodeIds.MediaInput)
            {
                var path = Values.ValueGraph.Reader(Workflow, Environment.Catalog, upstream).OptionalString("path");
                var info = path is null ? null : Environment.Media?.Get(path);
                if (info is not null) found.Add(info);
                continue;
            }
            foreach (var c in Workflow.IncomingTo(id)) stack.Push(c.FromNode);
        }
        return found.Select(f => f.Path).Distinct().Count() == 1 ? found[0] : null;
    }

    // ----- target requirements -----

    /// <summary>
    /// Local mode: the installed FFmpeg must contain the encoder. Export mode: the encoder cannot be
    /// checked here, so the user is told what is being assumed (and warned if their own target
    /// assumptions say the encoder is absent).
    /// </summary>
    public void RequireEncoder(string encoder, string settingId)
    {
        if (string.IsNullOrWhiteSpace(encoder)) return;
        var isHardware = encoder.Contains("_nvenc") || encoder.Contains("_qsv") || encoder.Contains("_amf")
                         || encoder.Contains("_vaapi") || encoder.Contains("_videotoolbox");

        if (Mode == WorkflowMode.Local)
        {
            var caps = Environment.Capabilities;
            if (caps is null || caps.HasEncoder(encoder)) return;
            Error("ENCODER_UNAVAILABLE",
                $"The FFmpeg installed on this machine{(caps.Version is null ? "" : $" (version {caps.Version})")} does not include the '{encoder}' encoder.",
                "Choose another codec, install an FFmpeg build that includes it, or switch to Developer mode if it will run somewhere else.",
                settingId, docId: $"choice/{Definition.FindSetting(settingId)?.ChoiceGroup}/{encoder}");
            return;
        }

        var assumed = Workflow.Target.AssumedEncoders;
        if (assumed is not null && !assumed.Contains(encoder, StringComparer.Ordinal))
        {
            Warning("ENCODER_NOT_ON_TARGET",
                $"Your target assumptions do not list the '{encoder}' encoder, so this may fail on the machine that runs the command.",
                "Add it to the target's assumed encoders if it is available there, or pick one the target has.", settingId);
            return;
        }
        Info("ENCODER_UNVERIFIED",
            $"Developer mode: '{encoder}' cannot be checked against the machine that will run this." +
            (isHardware ? " Hardware encoders also need a matching GPU and driver there." : ""),
            null, settingId);
    }

    /// <summary>Local mode only: the installed FFmpeg must be able to write the container.</summary>
    public void RequireMuxer(string muxer, string settingId)
    {
        if (Mode != WorkflowMode.Local) return;
        var caps = Environment.Capabilities;
        if (caps is null || caps.HasMuxer(muxer)) return;
        Error("MUXER_UNAVAILABLE",
            $"The FFmpeg installed on this machine cannot write the '{muxer}' container format.",
            "Choose a different output extension, or switch to Developer mode if the command will run elsewhere.", settingId);
    }
}
