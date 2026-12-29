using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Ffmpeg;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>The command view: one code box per output, colour tokens, and drafts for outputs that are not finished.</summary>
public class CodeViewTests
{
    private static string Joined(IEnumerable<CodeToken> t) => string.Concat(t.Select(x => x.Text));

    [Fact]
    public void Tokens_join_back_into_the_exact_text_for_every_shell()
    {
        var samples = new[]
        {
            "# Export Clip\nffmpeg -y -i in.mp4 -filter_complex '[0:v]trim=start=1:end=3,setpts=PTS-STARTPTS[v1];[v1]scale=1280:-2[out]' -map '[out]' -c:v libx264 -crf 20 /r/out.mp4",
            "ffmpeg -n -i \"C:\\clips\\in.mp4\" -vf \"drawtext=text='it''s':x=10\" <OUTPUT_FOLDER>/<OUTPUT_NAME>.mp4",
            "ffmpeg -i 'it'\\''s a file.mp4' -af 'volume=0.5' out.wav\n\n# trailing comment",
        };
        foreach (var style in new[] { ShellStyle.Posix, ShellStyle.WindowsCmd, ShellStyle.PowerShell })
            foreach (var text in samples)
                Assert.Equal(text, Joined(CodeHighlighter.Tokenize(text, style)));
    }

    [Fact]
    public void Commands_are_coloured_by_what_each_part_is()
    {
        var t = CodeHighlighter.Tokenize("ffmpeg -y -i in.mp4 -filter_complex '[0:v]trim=start=1:end=3,setpts=PTS-STARTPTS[v1]' -crf 20 -c:v libx264 <OUTPUT_FOLDER>/<OUTPUT_NAME>.mp4");
        bool Has(CodeTokenKind k, string text) => t.Any(x => x.Kind == k && x.Text == text);
        Assert.True(Has(CodeTokenKind.Program, "ffmpeg"));
        Assert.True(Has(CodeTokenKind.Flag, "-y"));
        Assert.True(Has(CodeTokenKind.Flag, "-filter_complex"));
        Assert.True(Has(CodeTokenKind.Path, "in.mp4"));
        Assert.True(Has(CodeTokenKind.Label, "[0:v]"));
        Assert.True(Has(CodeTokenKind.Filter, "trim"));
        Assert.True(Has(CodeTokenKind.Filter, "setpts"));
        Assert.True(Has(CodeTokenKind.Key, "start"));
        Assert.True(Has(CodeTokenKind.Key, "end"));
        Assert.True(Has(CodeTokenKind.Number, "3"));
        Assert.True(Has(CodeTokenKind.Value, "PTS-STARTPTS"));
        Assert.True(Has(CodeTokenKind.Label, "[v1]"));
        Assert.True(Has(CodeTokenKind.Number, "20"));
        Assert.True(Has(CodeTokenKind.Value, "libx264"));
        Assert.True(Has(CodeTokenKind.Placeholder, "<OUTPUT_FOLDER>"));
        Assert.True(Has(CodeTokenKind.Placeholder, "<OUTPUT_NAME>"));
        Assert.True(CodeHighlighter.Tokenize("# a note").All(x => x.Kind == CodeTokenKind.Comment));
    }

    private static ExecutionViewModel Exec(CanvasViewModel c) => new(c, new BackgroundMediaInfo(null));

    [Fact]
    public void The_copied_command_runs_the_same_ffmpeg_the_app_uses_in_studio_mode_and_plain_ffmpeg_in_developer_mode()
    {
        TestMedia.RequireFfmpeg();
        var studio = Ui.NewCanvas(WorkflowMode.Local);
        var input = studio.Add(MediaInput, 0, 0, ("path", TestMedia.A()));
        var export = studio.Add(ClipExport, 600, 0, ("path", TestMedia.Path_("out-copy.mp4")));
        studio.Wire(input.Out("clip"), export.In("clip"));
        var media = new BackgroundMediaInfo(new FfprobeRunner(TestMedia.Ffprobe!));
        media.EnsureAsync(TestMedia.A()).GetAwaiter().GetResult();
        var exec = new ExecutionViewModel(studio, media); exec.Shell = ShellStyle.Posix;
        exec.FfmpegPath = "/opt/new ffmpeg/bin/ffmpeg";
        exec.Compile();
        Assert.StartsWith("ffmpeg ", Assert.Single(exec.Blocks).Text);        // off by default: plain ffmpeg
        exec.FullPathInCommands = true;
        Assert.StartsWith("'/opt/new ffmpeg/bin/ffmpeg' ", Assert.Single(exec.Blocks).Text);

        exec.Shell = ShellStyle.PowerShell; exec.Compile();
        Assert.StartsWith("& '/opt/new ffmpeg/bin/ffmpeg' ", Assert.Single(exec.Blocks).Text);

        exec.FullPathInCommands = false;                                   // the Settings checkbox: plain ffmpeg again, at once
        Assert.StartsWith("ffmpeg ", Assert.Single(exec.Blocks).Text);
        exec.FullPathInCommands = true;
        Assert.StartsWith("& '/opt/new ffmpeg/bin/ffmpeg' ", Assert.Single(exec.Blocks).Text);

        exec.FfmpegPath = null; exec.Compile();
        Assert.StartsWith("ffmpeg ", Assert.Single(exec.Blocks).Text);

        var dev = Ui.NewCanvas(WorkflowMode.Export);
        var i2 = dev.Add(MediaInput, 0, 0, ("path", "in.mp4")); var e2 = dev.Add(ClipExport, 600, 0, ("path", "out.mp4"));
        dev.Wire(i2.Out("clip"), e2.In("clip"));
        var ex2 = Exec(dev); ex2.FfmpegPath = "/opt/new/ffmpeg"; ex2.Compile();
        Assert.StartsWith("ffmpeg ", Assert.Single(ex2.Blocks).Text);   // an exported command never carries this machine's paths
    }

    [Fact]
    public void An_output_with_no_folder_or_name_still_shows_its_command_as_a_draft_and_never_runs()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var input = c.Add(MediaInput, 0, 0, ("path", "in.mp4"));
        var export = c.Add(ClipExport, 600, 0);
        c.Wire(input.Out("clip"), export.In("clip"));
        var exec = Exec(c);
        exec.Compile();

        var block = Assert.Single(exec.Blocks);
        Assert.True(block.IsDraft); Assert.False(block.IsProblem);
        Assert.Contains("<OUTPUT_FOLDER>/<OUTPUT_NAME>.mp4", block.Text);
        Assert.True(block.HasNotes);
        Assert.Contains(block.Tokens, x => x.Kind == CodeTokenKind.Placeholder);

        Assert.False(exec.LastCompile!.Success);                       // what Run uses is the strict compile: it still stops
        Assert.DoesNotContain(exec.LastCompile.Jobs, j => j.IsDraft);
        Assert.Contains("problem", exec.Status);
        Assert.False(exec.RunAsync().GetAwaiter().GetResult());        // and pressing Run does nothing
        // the person's graph was never touched
        Assert.True(string.IsNullOrEmpty(c.Workflow.FindNode(export.Id)!.Settings.GetValueOrDefault("folder") as string));
    }

    [Fact]
    public void Each_output_node_gets_its_own_box_and_a_broken_one_does_not_hide_the_others()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var input = c.Add(MediaInput, 0, 0, ("path", "in.mp4"));
        var a = c.Add(ClipExport, 600, 0, ("folder", "/r"), ("name", "a.mp4"));
        var b = c.Add(ClipExport, 600, 200, ("folder", "/r"), ("name", "b.mkv"));
        var broken = c.Add(ClipExport, 600, 400, ("folder", "/r"), ("name", "b3.mp4"), ("quality", 999));
        foreach (var e in new[] { a, b, broken }) c.Wire(input.Out("clip"), e.In("clip"));
        var exec = Exec(c);
        exec.Compile();

        Assert.Equal(3, exec.Blocks.Count);
        Assert.Contains("/r/a.mp4", exec.Blocks[0].Text);
        Assert.Contains("/r/b.mkv", exec.Blocks[1].Text);
        Assert.DoesNotContain("b.mkv", exec.Blocks[0].Text);           // a box holds only its own command
        Assert.True(exec.Blocks[2].IsProblem);
        Assert.Contains(exec.Blocks[2].Notes, n => n.Contains("Quality"));
        Assert.Equal("", exec.Blocks[2].Text);
    }

    [Fact]
    public void Boxes_follow_the_shell_and_keep_their_identity_when_nothing_changed()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var input = c.Add(MediaInput, 0, 0, ("path", "my clip.mp4"));
        var export = c.Add(ClipExport, 600, 0, ("folder", "/r"), ("name", "a.mp4"));
        c.Wire(input.Out("clip"), export.In("clip"));
        var exec = Exec(c);
        exec.Compile();
        var first = exec.Blocks[0];
        exec.Compile();
        Assert.Same(first, exec.Blocks[0]);                            // unchanged content: the same box stays, so text selection is not lost

        Assert.Contains("'my clip.mp4'", first.Text);
        exec.Shell = ShellStyle.WindowsCmd;
        Assert.Contains("\"my clip.mp4\"", exec.Blocks[0].Text);
        Assert.False(ReferenceEquals(first, exec.Blocks[0]));
    }

    [Fact]
    public void Draft_compile_gives_placeholders_for_a_mux_output_too()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var mux = e.Add(OutputMux);
        e.Link(input, "video", mux, "streams");
        var result = new FfmpegCompiler(Fx.Catalog).Compile(e.Workflow, new CompileOptions { Draft = true });
        var job = Assert.Single(result.Jobs);
        Assert.True(job.IsDraft);
        Assert.True(job.OutputPath!.EndsWith("<OUTPUT_FOLDER>/<OUTPUT_NAME>.mp4"), job.OutputPath);
    }
}
