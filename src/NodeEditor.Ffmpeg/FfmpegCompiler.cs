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
                jobs.Add(BuildJob(sink, session));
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
