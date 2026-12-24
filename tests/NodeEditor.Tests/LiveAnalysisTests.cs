using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

public class LiveAnalysisTests
{
    private static (CanvasViewModel C, NodeViewModel Node, LiveAnalysis Live) Setup(WorkflowMode mode, bool connect = true)
    {
        var media = new BackgroundMediaInfo(TestMedia.Ffprobe is null ? null : new FfprobeRunner(TestMedia.Ffprobe));
        var c = Ui.NewCanvas(mode, media);
        var src = c.Add(MediaInput, 0, 0, ("path", TestMedia.A()));
        var node = c.Add(AnalyzeVolume, 400, 0);
        if (connect)
        {
            var audio = c.Add(ClipAudio, 200, 0);
            c.Wire(src.Out("clip"), audio.In("clip"));
            c.Wire(audio.Out("samples"), node.In("samples"));
        }
        return (c, node, new LiveAnalysis(c, media, () => TestMedia.Ffmpeg) { DebounceMilliseconds = 10 });
    }

    [SkippableFact]
    public async Task A_connected_inspection_node_measures_itself_without_a_run()
    {
        TestMedia.RequireFfmpeg();
        var (c, node, live) = Setup(WorkflowMode.Local);
        Assert.True(node.IsInspection);
        Assert.Null(node.Analysis);
        await live.RefreshAsync();
        Assert.Equal(AnalysisPhase.Ready, node.Analysis!.Phase);
        Assert.True(node.Analysis.Lines.Count > 0, "result lines");
        Assert.True(node.HasResult);
        Assert.True(node.BodyHeight >= NodeLayout.ResultHeightFor(node.Analysis.Lines.Count));
    }

    [SkippableFact]
    public async Task An_unconnected_inspection_node_says_what_it_waits_for()
    {
        TestMedia.RequireFfmpeg();
        var (_, node, live) = Setup(WorkflowMode.Local, connect: false);
        await live.RefreshAsync();
        Assert.Equal(AnalysisPhase.Waiting, node.Analysis!.Phase);
    }

    [SkippableFact]
    public async Task An_unchanged_command_is_not_measured_again()
    {
        TestMedia.RequireFfmpeg();
        var (_, node, live) = Setup(WorkflowMode.Local);
        await live.RefreshAsync();
        var first = node.Analysis;
        var changes = 0; live.ResultsChanged += () => changes++;
        await live.RefreshAsync();
        Assert.Equal(0, changes);
        Assert.Same(first, node.Analysis);
    }

    [SkippableFact]
    public async Task Developer_mode_shows_that_results_need_studio_mode()
    {
        TestMedia.RequireFfmpeg();
        var (_, node, live) = Setup(WorkflowMode.Export);
        await live.RefreshAsync();
        Assert.Equal(AnalysisPhase.Unavailable, node.Analysis!.Phase);
    }

    [SkippableFact]
    public async Task Changing_the_graph_remeasures_after_a_pause()
    {
        TestMedia.RequireFfmpeg();
        var (c, node, live) = Setup(WorkflowMode.Local);
        var done = new TaskCompletionSource();
        live.ResultsChanged += () => { if (node.Analysis?.Phase == AnalysisPhase.Ready) done.TrySetResult(); };
        live.Schedule();
        Assert.True(await Task.WhenAny(done.Task, Task.Delay(20000)) == done.Task, "scheduled measure finished");
    }
}
