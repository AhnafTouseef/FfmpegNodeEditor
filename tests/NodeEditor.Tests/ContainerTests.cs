using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Ffmpeg;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>Output nodes pick their file format from a Container dropdown instead of typing an extension after the name.</summary>
public class ContainerTests
{
    private static string PathOf(WorkflowEditor e, NodeInstance n) => Fx.Catalog.Settings(e.Workflow, n).String("path");

    [Fact]
    public void Every_output_node_has_a_container_dropdown_with_a_sensible_default()
    {
        var expected = new Dictionary<string, string>
        {
            [ClipExport] = "mp4", [OutputMux] = "mp4", [ExtendedNodeIds.OutputAudio] = "mp3", [ExtendedNodeIds.OutputImage] = "png",
            [ExtendedNodeIds.SubtitleExtract] = "srt", [ExtendedNodeIds.OutputGif] = "gif", [ExtendedNodeIds.OutputHls] = "m3u8",
        };
        foreach (var (type, dflt) in expected)
        {
            var def = Fx.Catalog.Get(type);
            var setting = def.FindSetting("container");
            Assert.True(setting is { Kind: SettingKind.Choice }, $"{type} has a Container choice");
            Assert.Equal(dflt, setting!.Default?.ToString());
            Assert.Contains(setting.Choices!, o => o.Value == dflt);
        }
        Assert.True(Fx.Catalog.Get(ClipExport).FindSetting("container")!.Choices!.Count >= 5);
        Assert.Contains(Fx.Catalog.Get(ExtendedNodeIds.OutputAudio).FindSetting("container")!.Choices!, o => o.Value == "m4a");
    }

    [Fact]
    public void The_container_is_the_extension_of_the_file_that_is_written()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var export = e.Add(ClipExport, ("folder", "/r"), ("name", "movie"));
        Assert.Equal("/r/movie.mp4", PathOf(e, export));
        e.SetSetting(export.Id, "container", "mkv");
        Assert.Equal("/r/movie.mkv", PathOf(e, export));
        var audio = e.Add(ExtendedNodeIds.OutputAudio, ("folder", "/r"), ("name", "song"));
        Assert.Equal("/r/song.mp3", PathOf(e, audio));                  // audio defaults to mp3
    }

    [Fact]
    public void An_extension_typed_in_the_name_keeps_meaning_the_same_file()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var old = e.Add(ClipExport, ("folder", "/r"), ("name", "clip.mkv"));         // as saved by an earlier version: no container stored
        old.Settings.Remove("container");
        Assert.Equal("/r/clip.mkv", PathOf(e, old));
        var typedOnFresh = e.Add(ClipExport, ("folder", "/r"), ("name", "b.webm"));
        Assert.Equal("/r/b.webm", PathOf(e, typedOnFresh));
        Assert.Equal("/r/v1.2.mp4", PathOf(e, e.Add(ClipExport, ("folder", "/r"), ("name", "v1.2"))));   // ".2" is not a container: it is part of the name
    }

    [Fact]
    public void Opening_an_old_project_moves_the_extension_from_the_name_to_the_dropdown()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var a = e.Add(ClipExport, ("folder", "/r"), ("name", "clip.mkv")); a.Settings.Remove("container");
        var b = e.Add(ExtendedNodeIds.OutputAudio, ("folder", "/r"), ("name", "song.flac")); b.Settings.Remove("container");
        var c = e.Add(ClipExport, ("folder", "/r"), ("name", "plain")); c.Settings.Remove("container");
        OutputPaths.MigrateLegacy(e.Workflow, Fx.Catalog);
        Assert.Equal("clip", a.Settings["name"]); Assert.Equal("mkv", a.Settings["container"]);
        Assert.Equal("song", b.Settings["name"]); Assert.Equal("flac", b.Settings["container"]);
        Assert.False(c.Settings.ContainsKey("container"));                           // no extension typed: the default applies
        Assert.Equal("/r/clip.mkv", PathOf(e, a));
    }

    [Fact]
    public void Typing_an_extension_in_the_editor_moves_it_into_the_dropdown_in_one_undo_step()
    {
        var c = Ui.NewCanvas(WorkflowMode.Export);
        var export = c.Add(ClipExport, 0, 0, ("folder", "/r"));
        var name = export.Settings.First(s => s.Id == "name");
        var undo = c.Editor.UndoCount;
        name.Text = "holiday.mov";
        Assert.Equal("holiday", c.Workflow.FindNode(export.Id)!.Settings["name"]);
        Assert.Equal("mov", c.Workflow.FindNode(export.Id)!.Settings["container"]);
        Assert.Equal(undo + 1, c.Editor.UndoCount);
        c.Undo();
        Assert.True(string.IsNullOrEmpty(c.Workflow.FindNode(export.Id)!.Settings.GetValueOrDefault("name") as string));
    }

    [Fact]
    public void Audio_export_uses_the_codec_that_belongs_with_the_container()
    {
        var expected = new[] { ("mp3", "libmp3lame"), ("m4a", "aac"), ("flac", "flac"), ("wav", "pcm_s16le"), ("opus", "libopus"), ("ogg", "libvorbis") };
        foreach (var (container, codec) in expected)
        {
            var e = Fx.NewEditor(WorkflowMode.Export);
            var tone = e.Add(ExtendedNodeIds.ToneSource);
            var audio = e.Add(ExtendedNodeIds.OutputAudio, ("folder", "/r"), ("name", "x"), ("container", container));
            e.Link(tone, "samples", audio, "samples");
            var result = e.Compile(Fx.Provider());
            Assert.True(result.Success, container + ": " + string.Join("; ", result.Report.Errors.Select(d => d.Message)));
            var line = result.OnlyJob().ToCommandLine("ffmpeg", ShellStyle.Posix);
            Assert.Contains($"-c:a {codec}", line.Replace("-c:a:0", "-c:a"));
            Assert.Contains($"/r/x.{container}", line);
        }
    }

    [Fact]
    public void Choosing_a_codec_the_container_cannot_hold_is_still_an_error()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var tone = e.Add(ExtendedNodeIds.ToneSource);
        var audio = e.Add(ExtendedNodeIds.OutputAudio, ("folder", "/r"), ("name", "x"), ("container", "mp3"), ("codec", "flac"));
        e.Link(tone, "samples", audio, "samples");
        Assert.Contains(e.Compile(Fx.Provider()).Report.Errors, d => d.Code == "CONTAINER_CODEC_MISMATCH");
    }

    [Fact]
    public void A_draft_output_with_a_container_shows_the_placeholder_name_plus_the_container()
    {
        var e = Fx.NewEditor(WorkflowMode.Export);
        var input = e.Add(MediaInput, ("path", "in.mp4"));
        var export = e.Add(ClipExport, ("container", "mkv"));
        e.Link(input, "clip", export, "clip");
        var result = new FfmpegCompiler(Fx.Catalog).Compile(e.Workflow, new CompileOptions { Draft = true });
        Assert.True(Assert.Single(result.Jobs).OutputPath!.EndsWith("<OUTPUT_FOLDER>/<OUTPUT_NAME>.mkv"));
    }
}
