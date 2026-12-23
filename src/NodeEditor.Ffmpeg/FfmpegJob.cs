namespace NodeEditor.Ffmpeg;

public enum JobKind
{
    /// <summary>Writes a file.</summary>
    Render,
    /// <summary>Reads the media and reports measurements; writes nothing (<c>-f null</c>).</summary>
    Analysis,
    /// <summary>Sends the result to a network address and keeps running until stopped or the input ends.</summary>
    Stream,
}

/// <summary>One FFmpeg invocation produced from the graph: everything after the executable name.</summary>
public sealed class FfmpegJob
{
    public required Guid SinkNodeId { get; init; }
    public JobKind Kind { get; init; } = JobKind.Render;
    /// <summary>For analysis jobs: which parser understands the output (volume, loudness, silence, crop, scenes, black).</summary>
    public string? AnalysisKind { get; init; }
    public required string Name { get; init; }
    public string? OutputPath { get; init; }
    public required IReadOnlyList<string> InputPaths { get; init; }

    /// <summary>The <c>-filter_complex</c> graph, or null when the job needs no filtering.</summary>
    public string? FilterGraph { get; init; }

    public required IReadOnlyList<string> Arguments { get; init; }

    /// <summary>True when the command contains placeholders such as &lt;OUTPUT_FOLDER&gt; because the output node is not finished. Never run these.</summary>
    public bool IsDraft { get; init; }

    public FfmpegJob AsDraft() => new()
    {
        SinkNodeId = SinkNodeId, Kind = Kind, AnalysisKind = AnalysisKind, Name = Name, OutputPath = OutputPath,
        InputPaths = InputPaths, FilterGraph = FilterGraph, Arguments = Arguments, IsDraft = true,
    };

    public string ToCommandLine(string executable = "ffmpeg", ShellStyle style = ShellStyle.Posix) =>
        CommandLine.Format(new[] { executable }.Concat(Arguments), style);
}
