using NodeEditor.Core.Library;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;
using NodeEditor.Media.Capabilities;
using NodeEditor.Media.Probing;

namespace NodeEditor.Ffmpeg;

public sealed class CompileOptions
{
    /// <summary>Probed information about input files. Null = nothing known (export-style compilation).</summary>
    public IMediaInfoProvider? Media { get; init; }

    /// <summary>The local FFmpeg's abilities; consulted only in Local mode.</summary>
    public FfmpegCapabilities? Capabilities { get; init; }

    /// <summary>
    /// Compile for showing, not for running: an output whose folder or file name is still empty gets the placeholders
    /// <c>&lt;OUTPUT_FOLDER&gt;</c> / <c>&lt;OUTPUT_NAME&gt;.ext</c> so its command can already be read and copied. Jobs that used a
    /// placeholder are marked <see cref="FfmpegJob.IsDraft"/>. Running never uses this.
    /// </summary>
    public bool Draft { get; init; }
}

public sealed class CompileResult
{
    public CompileResult(IReadOnlyList<FfmpegJob> jobs, ValidationReport report, int sinkCount)
    {
        Jobs = jobs; Report = report; SinkCount = sinkCount;
    }

    public IReadOnlyList<FfmpegJob> Jobs { get; }
    public ValidationReport Report { get; }
    public int SinkCount { get; }

    /// <summary>True when the graph has outputs and every one of them compiled without errors.</summary>
    public bool Success => SinkCount > 0 && Jobs.Count == SinkCount && !Report.HasErrors;
}

/// <summary>
/// Translates a workflow into FFmpeg jobs. Each output node becomes one job; the part of the graph
/// that feeds it is validated and compiled on its own, so an unfinished side branch never blocks a
/// finished output.
/// </summary>
/// <remarks>
/// Current strategy: one FFmpeg process per output, with a single <c>-filter_complex</c>. A shared
/// upstream part is compiled into each job that needs it (decoded once per job). Sharing work across
/// outputs, intermediate files and parallel branches belongs to the later execution-planning stage.
/// </remarks>
public sealed class FfmpegCompiler
{
    private readonly NodeCatalog _catalog;
    private readonly CompilerRegistry _registry;

    public FfmpegCompiler(NodeCatalog catalog, CompilerRegistry? registry = null)
    {
        _catalog = catalog;
        _registry = registry ?? CompilerRegistry.CreateStandard();
    }

    public CompileResult Compile(Workflow workflow, CompileOptions? options = null)
    {
        options ??= new CompileOptions();
        var drafted = new HashSet<Guid>();
        if (options.Draft) workflow = DraftOf(workflow, drafted);
        var env = new ValidationEnvironment { Catalog = _catalog, Media = options.Media, Capabilities = options.Capabilities };

        var sinks = workflow.Nodes.Where(n => _catalog.Find(n.TypeId)?.IsSink == true && !n.Muted).ToList();      // a muted output writes nothing
        var all = new List<Diagnostic>();
        var jobs = new List<FfmpegJob>();

        if (sinks.Count == 0)
        {
            all.Add(new Diagnostic("NO_OUTPUT", Severity.Error,
                "This workflow has no output node, so there is nothing to compile.",
                "Add an Export Clip or Mux Streams node and connect your work to it."));
        }

        foreach (var sink in sinks)
        {
            var scope = WorkflowValidator.UpstreamOf(workflow, new[] { sink.Id });
            var report = WorkflowValidator.Validate(workflow, env, scope);
            all.AddRange(report.Items);
            if (report.HasErrors) continue;

            var session = new CompileSession(workflow, _catalog, _registry, options.Media) { Scope = scope };
            try
            {
                session.Evaluate(sink.Id);
                var job = BuildJob(sink, session);
                if (drafted.Contains(sink.Id))
                {
                    job = job.AsDraft();
                    all.Add(new Diagnostic("DRAFT_OUTPUT", Severity.Info,
                        "This output has no folder or file name yet, so the command shows <OUTPUT_FOLDER> and <OUTPUT_NAME> where they will go.",
                        "Set the Folder and File name on the output node and the placeholders become the real path.", sink.Id, null, null, "folder"));
                }
                jobs.Add(job);
                all.AddRange(session.Warnings);
            }
            catch (CompileException ex)
            {
                all.Add(new Diagnostic("COMPILE_ERROR", Severity.Error, ex.Message, ex.Hint, ex.NodeId ?? sink.Id));
            }
        }

        var merged = new ValidationReport();
        foreach (var d in all.Distinct()) merged.Add(d);
        return new CompileResult(jobs, merged, sinks.Count);
    }

    /// <summary>
    /// The numbers that only compiling can tell (the Trim node's Start time and End time), for every such socket that has a noodle on it:
    /// what the editor shows in the fields, sliders and inspection nodes they feed. A node that cannot be worked out yet (nothing connected,
    /// a length that is not known in Developer mode) simply has no entry; nothing is guessed.
    /// </summary>
    public IReadOnlyDictionary<(Guid Node, string Port), object?> RuntimeNumbers(Workflow workflow, CompileOptions? options = null)
    {
        options ??= new CompileOptions();
        var result = new Dictionary<(Guid Node, string Port), object?>();
        var wanted = new HashSet<(Guid Node, string Port)>();
        foreach (var c in workflow.Connections)
        {
            var from = workflow.FindNode(c.FromNode);
            var def = from is null ? null : _catalog.Find(from.TypeId);
            if (from is null || def is null || def.IsValueNode) continue;
            if (def.GetOutputs(SettingsReader.For(from, def)).FirstOrDefault(p => p.Id == c.FromPort) is { IsValue: true })
                wanted.Add((c.FromNode, c.FromPort));
        }
        if (wanted.Count == 0) return result;
        var session = new CompileSession(workflow, _catalog, _registry, options.Media);
        foreach (var (node, port) in wanted)
        {
            try
            {
                if (session.Evaluate(node).TryGetValue(port, out var value) && value is NumberValue n) result[(node, port)] = n.Value;
            }
            catch (CompileException) { }          // not workable yet: the node that needs it says why when it is compiled
        }
        return result;
    }

    /// <summary>
    /// A copy of the workflow in which every output that has no folder or file name gets placeholders for them. The original is untouched,
    /// so nothing that is run or saved can ever contain a placeholder.
    /// </summary>
    private Workflow DraftOf(Workflow source, HashSet<Guid> drafted)
    {
        var copy = Snippets.Extract(source, source.Nodes.Select(n => n.Id), source.Name);
        copy.Target = source.Target;
        foreach (var node in copy.Nodes)
        {
            var def = _catalog.Find(node.TypeId);
            if (def is null || !def.IsSink || node.Muted) continue;
            if (def.FindSetting(OutputPaths.FolderId) is null || def.FindSetting(OutputPaths.NameId) is null) continue;
            var reader = SettingsReader.For(node, def);
            if (reader.OptionalString(OutputPaths.PathId) is not null) continue;      // a complete destination: nothing to stand in for
            if (reader.OptionalString(OutputPaths.FolderId) is null) node.Settings[OutputPaths.FolderId] = "<OUTPUT_FOLDER>";
            if (reader.OptionalString(OutputPaths.NameId) is null) node.Settings[OutputPaths.NameId] = "<OUTPUT_NAME>" + (def.FindSetting(OutputPaths.ContainerId) is null ? DefaultExtension(node.TypeId) : "");
            drafted.Add(node.Id);
        }
        return copy;
    }

    private static string DefaultExtension(string typeId) => typeId switch
    {
        ExtendedNodeIds.OutputImage => ".png",
        ExtendedNodeIds.OutputAudio => ".m4a",
        ExtendedNodeIds.OutputGif => ".gif",
        ExtendedNodeIds.OutputHls => ".m3u8",
        ExtendedNodeIds.SubtitleExtract => ".srt",
        _ => ".mp4",
    };

    private FfmpegJob BuildJob(NodeInstance sink, CompileSession session)
    {
        var args = new List<string> { session.SinkOverwrite ? "-y" : "-n" };
        for (var i = 0; i < session.InputPaths.Count; i++)
        {
            args.AddRange(session.OptionsForAllInputs);
            args.AddRange(session.InputOptions[i]);
            args.Add("-i"); args.Add(session.InputPaths[i]);
        }

        string? graph = null;
        var filters = FilterGraphPruner.Prune(session.Filters, session.SinkArguments);
        if (filters.Count > 0)
        {
            graph = string.Join(';', filters);
            args.Add("-filter_complex"); args.Add(graph);
        }
        args.AddRange(session.SinkArguments);

        var def = _catalog.Get(sink.TypeId);
        return new FfmpegJob
        {
            SinkNodeId = sink.Id,
            Kind = session.SinkKind,
            AnalysisKind = session.AnalysisKind,
            Name = string.IsNullOrWhiteSpace(sink.Label) ? def.DisplayName : sink.Label!,
            OutputPath = session.SinkOutputPath,
            InputPaths = session.InputPaths.ToList(),
            FilterGraph = graph,
            Arguments = args,
        };
    }
}
