using System.Globalization;
using System.Text;
using NodeEditor.Core.Documentation;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using NodeEditor.Media.Capabilities;
using NodeEditor.Media.Probing;

// A small command-line host over the same engine a graphical editor will use.
// It exists to exercise the engine end to end (and to be useful on its own): every command works on
// the saved workflow file, never on hidden state.
return await Cli.RunAsync(args);

internal static class Cli
{
    private const string Usage = """
        nodeeditor - node-based FFmpeg workflows (engine host)

        Commands
          probe <media>                     Show the streams, chapters and tags FFprobe finds.
          caps                              Show what the installed FFmpeg supports.
          catalog [search]                  List the node types (the catalog is never limited by your FFmpeg).
          doc <id|search>                   Explain a node, setting, choice, socket type or concept.
          sample <out.json> <in1> [in2...]  Write an example workflow (trim each input, join, export).
          validate <workflow.json>          Check a workflow and explain every problem.
          compile <workflow.json>           Print the FFmpeg command(s) the workflow produces.
          run <workflow.json>               Compile and execute with the installed FFmpeg.

        Options (validate / compile / run)
          --mode local|export   Override the workflow's mode for this invocation (nothing is saved).
          --shell posix|cmd|powershell   Quoting style for printed commands (compile). Default: posix.
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help") { Console.WriteLine(Usage); return args.Length == 0 ? 1 : 0; }
        var rest = args.Skip(1).ToList();
        try
        {
            return args[0] switch
            {
                "probe" => await Probe(rest),
                "caps" => await Caps(),
                "catalog" => Catalog(rest),
                "doc" => Doc(rest),
                "sample" => Sample(rest),
                "validate" => await Validate(rest),
                "compile" => await Compile(rest),
                "run" => await Run(rest),
                _ => Fail($"Unknown command '{args[0]}'.\n\n{Usage}"),
            };
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or ProbeFailedException or InvalidOperationException)
        {
            return Fail(ex.Message);
        }
    }

    private static int Fail(string message) { Console.Error.WriteLine(message); return 1; }

    // ------------------------------------------------------------------ helpers

    private static string? TakeOption(List<string> args, string name)
    {
        var i = args.IndexOf(name);
        if (i < 0) return null;
        if (i + 1 >= args.Count) throw new InvalidOperationException($"{name} needs a value.");
        var v = args[i + 1];
        args.RemoveRange(i, 2);
        return v;
    }

    private static Workflow LoadWorkflow(List<string> args)
    {
        var mode = TakeOption(args, "--mode");
        if (args.Count < 1) throw new InvalidOperationException("Give the path of a workflow .json file.");
        var wf = WorkflowSerializer.FromJson(File.ReadAllText(args[0]));
        if (mode is not null)
            wf.Target.Mode = mode.ToLowerInvariant() switch
            {
                "local" => WorkflowMode.Local,
                "export" => WorkflowMode.Export,
                _ => throw new InvalidOperationException("--mode must be 'local' or 'export'."),
            };
        return wf;
    }

    /// <summary>Local mode inspects real files and the installed FFmpeg; Export mode uses neither capability data nor guesses.</summary>
    private static async Task<CompileOptions> OptionsFor(Workflow wf, bool probeInputs)
    {
        if (wf.Target.Mode != WorkflowMode.Local && !probeInputs) return new CompileOptions();
        var ffprobe = FfmpegTools.FindFfprobe();
        var media = ffprobe is null ? null : new ProbingMediaInfoProvider(new FfprobeRunner(ffprobe));
        FfmpegCapabilities? caps = null;
        if (wf.Target.Mode == WorkflowMode.Local && FfmpegTools.FindFfmpeg() is { } ffmpeg)
            caps = await FfmpegCapabilities.DetectAsync(ffmpeg);
        return new CompileOptions { Media = media, Capabilities = wf.Target.Mode == WorkflowMode.Local ? caps : null };
    }

    private static void PrintReport(ValidationReport report, NodeCatalog catalog, Workflow wf)
    {
        if (report.Items.Count == 0) { Console.WriteLine("No problems found."); return; }
        foreach (var d in report.Items.OrderByDescending(x => x.Severity))
        {
            var node = d.NodeId is { } id ? wf.Nodes.FirstOrDefault(n => n.Id == id) : null;
            var where = node is null ? "" : $" ({(catalog.Find(node.TypeId)?.DisplayName ?? node.TypeId)}{(string.IsNullOrEmpty(node.Label) ? "" : $" '{node.Label}'")})";
            Console.WriteLine($"{d.Severity.ToString().ToUpperInvariant(),-7} [{d.Code}]{where} {d.Message}");
            if (d.Hint is not null) Console.WriteLine($"        -> {d.Hint}");
            if (d.DocId is not null) Console.WriteLine($"        learn more: nodeeditor doc {d.DocId}");
        }
    }

    // ------------------------------------------------------------------ commands

    private static async Task<int> Probe(List<string> args)
    {
        if (args.Count < 1) return Fail("Give the media file to probe.");
        var ffprobe = FfmpegTools.FindFfprobe();
        if (ffprobe is null) return Fail("ffprobe was not found. Install FFmpeg or set FFPROBE_PATH.");
        var info = await new FfprobeRunner(ffprobe).ProbeAsync(args[0]);

        Console.WriteLine($"{info.Path}");
        Console.WriteLine($"  format   {info.FormatLongName ?? info.FormatName}, {(info.DurationSeconds is { } d ? d.ToString("0.###", CultureInfo.InvariantCulture) + " s" : "unknown duration")}");
        foreach (var t in info.Tags) Console.WriteLine($"  tag      {t.Key} = {t.Value}");
        foreach (var s in info.Streams) Console.WriteLine($"  stream   {s.Describe()}");
        foreach (var c in info.Chapters) Console.WriteLine($"  chapter  {c.StartSeconds:0.###} - {c.EndSeconds:0.###}  {c.Title}");
        return 0;
    }

    private static async Task<int> Caps()
    {
        var ffmpeg = FfmpegTools.FindFfmpeg();
        if (ffmpeg is null) return Fail("ffmpeg was not found. Install FFmpeg or set FFMPEG_PATH.");
        var c = await FfmpegCapabilities.DetectAsync(ffmpeg);
        Console.WriteLine($"ffmpeg {c.Version}  ({ffmpeg})");
        Console.WriteLine($"  encoders {c.Encoders.Count}, decoders {c.Decoders.Count}, muxers {c.Muxers.Count}, filters {c.Filters.Count}");
        Console.WriteLine($"  hardware acceleration: {(c.HardwareAccelerations.Count == 0 ? "none listed" : string.Join(", ", c.HardwareAccelerations.OrderBy(x => x)))}");
        var notable = new[] { "libx264", "libx265", "libvpx-vp9", "libsvtav1", "libaom-av1", "h264_nvenc", "hevc_nvenc", "aac", "libopus", "libmp3lame", "flac", "libvorbis", "ac3" };
        Console.WriteLine("  notable encoders: " + string.Join("  ", notable.Select(n => $"{n}:{(c.HasEncoder(n) ? "yes" : "no")}")));
        Console.WriteLine("The node catalog does not depend on any of this; it only decides what can run here.");
        return 0;
    }

    private static int Catalog(List<string> args)
    {
        var catalog = NodeCatalog.CreateStandard();
        if (args.Count > 0)
        {
            foreach (var d in catalog.Search(string.Join(' ', args))) Console.WriteLine($"{d.TypeId,-22} {d.DisplayName}");
            return 0;
        }
        foreach (var group in catalog.ByCategory())
        {
            Console.WriteLine(group.Key.Display());
            foreach (var d in group.OrderBy(x => x.DisplayName)) Console.WriteLine($"  {d.TypeId,-22} {d.DisplayName}");
        }
        return 0;
    }

    private static int Doc(List<string> args)
    {
        if (args.Count == 0) return Fail("Give a documentation id (such as node/clip.trim) or a word to search for.");
        var docs = DocumentationCatalog.LoadEmbedded();
        var query = string.Join(' ', args);
        var entry = docs.Find(query);
        if (entry is null)
        {
            var hits = docs.All.Where(e => e.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                                        || e.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Id).ToList();
            if (hits.Count == 1) entry = hits[0];
            else
            {
                if (hits.Count == 0) return Fail($"Nothing documented matches '{query}'.");
                foreach (var h in hits) Console.WriteLine($"{h.Id,-48} {h.Title}");
                return 0;
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine(entry.Title).AppendLine(new string('=', entry.Title.Length)).AppendLine(entry.Quick);
        void Section(string head, string? text) { if (!string.IsNullOrWhiteSpace(text)) sb.AppendLine().AppendLine(head).AppendLine("  " + text); }
        void Bullets(string head, List<string> items) { if (items.Count > 0) { sb.AppendLine().AppendLine(head); foreach (var i in items) sb.AppendLine("  - " + i); } }
        Section("What it is", entry.What); Section("Why it matters", entry.Why); Section("When to use it", entry.WhenToUse);
        Bullets("Examples", entry.Examples); Bullets("Compatibility", entry.Compatibility);
        Bullets("Performance", entry.Performance); Bullets("Limitations", entry.Limitations);
        if (entry.Technical is { } t)
        {
            sb.AppendLine().AppendLine("Technical reference");
            foreach (var o in t.FfmpegOptions) sb.AppendLine("  " + o);
            foreach (var x in t.Examples) sb.AppendLine("  e.g. " + x);
            if (t.Notes is not null) sb.AppendLine("  " + t.Notes);
        }
        if (entry.Related.Count > 0) sb.AppendLine().AppendLine("Related: " + string.Join(", ", entry.Related));
        Console.Write(sb);
        return 0;
    }

    private static int Sample(List<string> args)
    {
        if (args.Count < 2) return Fail("Usage: sample <out.json> <input1> [input2 ...]");
        var catalog = NodeCatalog.CreateStandard();
        var editor = new WorkflowEditor(new Workflow { Name = "Sample: trim, join, export" }, catalog);
        editor.Workflow.Target.Mode = WorkflowMode.Local;

        var inputs = args.Skip(1).ToList();
        var concat = editor.AddNode("clip.concat", 520, 40);
        editor.SetSetting(concat.Id, "inputCount", inputs.Count);
        var export = editor.AddNode("clip.export", 800, 40);
        editor.SetSetting(export.Id, "path", Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0])) ?? ".", "sample-output.mp4"));
        editor.SetSetting(export.Id, "overwrite", true);

        for (var i = 0; i < inputs.Count; i++)
        {
            var input = editor.AddNode("media.input", 0, i * 160);
            editor.SetSetting(input.Id, "path", Path.GetFullPath(inputs[i]));
            var trim = editor.AddNode("clip.trim", 260, i * 160);
            editor.SetSetting(trim.Id, "start", "0");
            editor.SetSetting(trim.Id, "duration", "2");
            Connect(editor, input.Id, "clip", trim.Id, "clip");
            Connect(editor, trim.Id, "clip", concat.Id, $"clip{i + 1}");
        }
        Connect(editor, concat.Id, "clip", export.Id, "clip");

        File.WriteAllText(args[0], WorkflowSerializer.ToJson(editor.Workflow));
        Console.WriteLine($"Wrote {args[0]} with {editor.Workflow.Nodes.Count} nodes. Try: nodeeditor compile {args[0]}");
        return 0;
    }

    private static void Connect(WorkflowEditor editor, Guid from, string fromPort, Guid to, string toPort)
    {
        var r = editor.TryConnect(from, fromPort, to, toPort);
        if (!r.Success) throw new InvalidOperationException(r.Problem?.ToString() ?? "Could not connect nodes.");
    }

    private static async Task<int> Validate(List<string> args)
    {
        var wf = LoadWorkflow(args);
        var catalog = NodeCatalog.CreateStandard();
        var options = await OptionsFor(wf, probeInputs: true);
        var report = WorkflowValidator.Validate(wf, new ValidationEnvironment { Catalog = catalog, Media = options.Media, Capabilities = options.Capabilities });
        Console.WriteLine($"{wf.Name}  [{wf.Target.Mode} mode, {wf.Nodes.Count} nodes, {wf.Connections.Count} connections]");
        PrintReport(report, catalog, wf);
        return report.HasErrors ? 2 : 0;
    }

    private static ShellStyle StyleFrom(string? text) => (text ?? "posix").ToLowerInvariant() switch
    {
        "posix" or "bash" or "sh" => ShellStyle.Posix,
        "cmd" or "windows" => ShellStyle.WindowsCmd,
        "powershell" or "ps" => ShellStyle.PowerShell,
        _ => throw new InvalidOperationException("--shell must be posix, cmd or powershell."),
    };

    private static async Task<(CompileResult Result, NodeCatalog Catalog, Workflow Workflow)> CompileFile(List<string> args, bool probe)
    {
        var wf = LoadWorkflow(args);
        var catalog = NodeCatalog.CreateStandard();
        var result = new FfmpegCompiler(catalog).Compile(wf, await OptionsFor(wf, probe));
        return (result, catalog, wf);
    }

    private static async Task<int> Compile(List<string> args)
    {
        var style = StyleFrom(TakeOption(args, "--shell"));
        var (result, catalog, wf) = await CompileFile(args, probe: false);
        PrintReport(result.Report, catalog, wf);
        foreach (var job in result.Jobs)
        {
            Console.WriteLine();
            Console.WriteLine($"# {job.Name}");
            Console.WriteLine(job.ToCommandLine("ffmpeg", style));
        }
        return result.Success ? 0 : 2;
    }

    private static async Task<int> Run(List<string> args)
    {
        var (result, catalog, wf) = await CompileFile(args, probe: true);
        PrintReport(result.Report, catalog, wf);
        if (!result.Success) return Fail("Nothing was run because the workflow has problems.");
        var ffmpeg = FfmpegTools.FindFfmpeg() ?? throw new InvalidOperationException("ffmpeg was not found. Install FFmpeg or set FFMPEG_PATH.");

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var latest = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        var scheduler = new JobScheduler();
        Console.WriteLine($"Running {result.Jobs.Count} job(s), up to {SchedulerOptions.DefaultParallelism()} at a time. Press Ctrl+C to stop.");
        scheduler.StateChanged += (job, state) => { if (state is JobState.Running or JobState.Succeeded or JobState.Failed) Console.WriteLine($"\n  {state.ToString().ToLowerInvariant(),-10} {job.Name}"); };
        var batch = await scheduler.RunAsync(result.Jobs, ffmpeg, (job, p) =>
        {
            latest[job.Name] = $"{p.OutputTime:hh\\:mm\\:ss\\.f}{(p.Speed is { } s ? $" {s:0.0}x" : "")}";
            Console.Write("\r  " + string.Join("  |  ", latest.OrderBy(k => k.Key).Select(k => result.Jobs.Count > 1 ? $"{k.Key}: {k.Value}" : k.Value)) + "   ");
        }, cts.Token);
        Console.WriteLine();
        if (batch.Cancelled) return Fail("Cancelled.");
        foreach (var o in batch.Outcomes)
        {
            if (o.Analysis is { } report) { Console.WriteLine(); Console.WriteLine(report); }
            else if (o.State == JobState.Succeeded && o.Job.OutputPath is not null) Console.WriteLine($"  done: {o.Job.OutputPath}");
        }
        var failed = batch.Outcomes.Where(o => o.State == JobState.Failed).ToList();
        foreach (var o in failed)
        {
            Console.Error.WriteLine($"FFmpeg failed for '{o.Job.Name}' (exit code {o.Run?.ExitCode}):");
            Console.Error.WriteLine((o.Run?.ErrorOutput ?? "").Trim());
        }
        if (failed.Count > 0) return 3;
        return 0;
    }
}
