using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

public class ReroutePresentationTests
{
    [Fact]
    public void A_line_with_reroute_points_is_drawn_through_them_and_hit_tested_along_the_whole_path()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var b = c.Add(ClipTrim, 600, 0);
        c.Wire(a.Out("clip"), b.In("clip"));
        var line = c.Connections.Single();
        Assert.Single(line.Segments);

        c.AddWaypointAt(line, 0, 300, 400);
        Assert.Equal(2, line.Segments.Count);
        Assert.Equal(300d, line.Segments[0].X2); Assert.Equal(400d, line.Segments[1].Y1);
        var mid = line.Segments[0].At(0.5);
        Assert.Same(line, c.ConnectionAt(mid.X, mid.Y));
        Assert.Equal((line, 0), c.ConnectionHit(mid.X, mid.Y)!.Value);
        Assert.Equal((line, 0), c.WaypointAt(303, 398)!.Value);
        Assert.Null(c.WaypointAt(500, 500));
    }

    [Fact]
    public void A_new_reroute_point_goes_into_the_stretch_that_was_clicked()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var b = c.Add(ClipTrim, 900, 0);
        c.Wire(a.Out("clip"), b.In("clip"));
        var line = c.Connections.Single();
        c.AddWaypointAt(line, 0, 200, 300);
        c.AddWaypointAt(line, 1, 700, 300);       // clicked on the second stretch
        c.AddWaypointAt(line, 1, 450, 350);       // between the two existing points
        Assert.Equal(new[] { 200d, 450d, 700d }, line.Waypoints.Select(w => w.X).ToArray());
    }

    [Fact]
    public void Dragging_a_reroute_point_is_one_undo_step()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var b = c.Add(ClipTrim, 600, 0);
        c.Wire(a.Out("clip"), b.In("clip"));
        var line = c.Connections.Single();
        c.AddWaypointAt(line, 0, 300, 100);
        c.BeginWaypointDrag(line, 0);
        for (var i = 1; i <= 10; i++) c.DragWaypointTo(300 + i * 10, 100 + i * 5);
        c.EndWaypointDrag();
        Assert.Equal(new Waypoint(400, 150), line.Waypoints[0]);
        c.Undo();
        Assert.Equal(new Waypoint(300, 100), line.Waypoints[0]);
    }
}

public class FramePresentationTests
{
    [Fact]
    public void Grouping_the_selection_makes_a_frame_around_it_that_drags_the_nodes_along()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 100, 100); var b = c.Add(ClipTrim, 500, 100); var far = c.Add(ClipExport, 1500, 100);
        c.SelectNodes(new[] { a.Id, b.Id });
        var frame = c.GroupSelection("Intro")!;
        Assert.Equal("Intro", frame.Title);
        Assert.True(frame.Contains(a.X + a.Width / 2, a.Y + a.Height / 2) && frame.Contains(b.X + b.Width / 2, b.Y + b.Height / 2));
        Assert.False(frame.Contains(far.X, far.Y));
        Assert.Equal(new[] { a.Id, b.Id }.OrderBy(x => x), c.NodesInside(frame).Select(n => n.Id).OrderBy(x => x));

        var hit = c.FrameHit(frame.X + 40, frame.Y + 10)!.Value;
        Assert.Equal(CanvasViewModel.FramePart.Title, hit.Part);
        Assert.Null(c.FrameHit(frame.Right - 4, frame.Bottom - 4));    // a frame that wraps nodes fits them by itself: no resize grip
        Assert.Null(c.FrameHit(frame.X + 40, frame.Y + 100));    // the body is not grabbable: it must stay free for box selection

        c.BeginFrameDrag(frame, resize: false);
        c.DragFrameBy(30, 10); c.DragFrameBy(20, 10);
        c.EndFrameDrag();
        Assert.Equal((150d, 120d), (a.X, a.Y));
        Assert.Equal(1500d, far.X);
        c.Undo();
        Assert.Equal((100d, 100d), (a.X, a.Y));
    }

    [Fact]
    public void Deleting_a_frame_keeps_its_nodes_and_resizing_works()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0);
        c.Editor.AddFrame("Manual", -20, -60, 300, 200);        // an empty frame is a plain rectangle: it can be resized by hand
        var frame = c.Frames.Single();
        var w = frame.Width;
        c.BeginFrameDrag(frame, resize: true); c.DragFrameBy(100, 50); c.EndFrameDrag();
        Assert.Equal(w + 100, frame.Width);
        c.SelectFrame(frame);
        c.DeleteSelection();
        Assert.Empty(c.Frames);
        Assert.Single(c.Nodes);
    }
}

public class SnapAlignTests
{
    [Fact]
    public void A_dragged_node_lines_up_with_a_nearby_node_and_shows_a_guide()
    {
        var c = Ui.NewCanvas(WorkflowMode.Local);
        var a = c.Add(MediaInput, 0, 0); var b = c.Add(ClipTrim, 400, 300);
        c.Select(b); c.BeginMove();
        c.MoveTotal(-397, -296, 7);           // 3 px off a's left edge and 4 px off its top
        Assert.Equal(a.X, b.X); Assert.Equal(a.Y, b.Y);
        Assert.Contains(c.Guides, g => g.Vertical); Assert.Contains(c.Guides, g => !g.Vertical);
        c.MoveTotal(500, 1200, 7);            // far away: no pull
        Assert.Equal((900d, 1500d), (b.X, b.Y));
        Assert.Empty(c.Guides);
        c.EndMove();
        c.Undo();
        Assert.Equal((400d, 300d), (b.X, b.Y));
    }

    [Fact]
    public void Grid_snapping_rounds_positions_when_on_and_leaves_them_alone_when_off()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0);
        c.AlignGuides = false;
        c.Select(a); c.BeginMove(); c.MoveTotal(37, 21); c.EndMove();
        Assert.Equal((37d, 21d), (a.X, a.Y));
        c.SnapToGrid = true;
        c.BeginMove(); c.MoveTotal(37, 21); c.EndMove();
        Assert.Equal((80d, 40d), (a.X, a.Y));
    }

    [Fact]
    public void Align_and_distribute_use_the_real_node_sizes_and_undo_as_one_step()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 10, 10); var b = c.Add(ClipTrim, 300, 90); var d = c.Add(ClipExport, 900, 250);
        c.SelectNodes(new[] { a.Id, b.Id, d.Id });
        c.AlignSelection(AlignMode.Left);
        Assert.All(new[] { a, b, d }, n => Assert.Equal(10d, n.X));
        c.Undo();
        Assert.Equal(300d, b.X);

        c.AlignSelection(AlignMode.Bottom);
        Assert.All(new[] { a, b, d }, n => Assert.Equal(d.Bottom, n.Bottom, 3));

        c.Undo();
        c.DistributeSelection(horizontally: true);
        var gap1 = b.X - a.Right; var gap2 = d.X - b.Right;
        Assert.Equal(gap1, gap2, 3);
        Assert.Equal(10d, a.X); Assert.Equal(900d, d.X);
    }
}

public class ClipboardAndTemplateTests
{
    private static string Temp() => Path.Combine(Path.GetTempPath(), "ffne-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Copy_and_paste_keeps_settings_and_connections_and_pastes_apart_from_the_original()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0, ("path", "/x/a.mp4")); var t = c.Add(ClipTrim, 300, 0, ("start", "5"));
        c.Wire(a.Out("clip"), t.In("clip"));
        c.SelectNodes(new[] { a.Id, t.Id });
        c.Copy();
        c.Paste();
        Assert.Equal(4, c.Nodes.Count); Assert.Equal(2, c.Connections.Count);
        Assert.Equal(2, c.SelectedNodes.Count);
        var pasted = c.SelectedNodes.First(n => n.TypeId == ClipTrim);
        Assert.NotEqual(t.Id, pasted.Id);
        Assert.Equal("5", pasted.Node.Settings["start"]?.ToString());
        Assert.True(pasted.X > t.X);
        c.Paste(1000, 800);
        Assert.Equal(6, c.Nodes.Count);
        c.Undo(); c.Undo();
        Assert.Equal(2, c.Nodes.Count);
    }

    [Fact]
    public void A_saved_group_is_kept_on_disk_listed_in_the_palette_and_can_be_inserted()
    {
        var dir = Temp();
        var templates = new TemplateLibrary(dir);
        Assert.Contains(templates.Items, t => t.IsBuiltIn);
        var c = Ui.NewCanvas(); c.Templates = templates;
        var a = c.Add(MediaInput, 0, 0, ("path", "/x/a.mp4")); var t = c.Add(ClipTrim, 300, 0);
        c.Wire(a.Out("clip"), t.In("clip"));
        c.SelectNodes(new[] { a.Id, t.Id });
        Assert.True(c.SaveSelectionAsTemplate("Intro: trimmed"));
        Assert.True(File.Exists(Path.Combine(dir, TemplateLibrary.SafeFileName("Intro: trimmed") + ".json")));

        var reopened = new TemplateLibrary(dir);
        Assert.Contains(reopened.Items, i => i.Name == "Intro: trimmed");
        var palette = new PaletteViewModel(Fx.Catalog, new HelpService(Ui.Docs), reopened);
        Assert.Contains("My groups", palette.Groups.Select(g => g.Name));
        Assert.Contains(palette.Groups.First(g => g.Name == "My groups").Items, i => i.TypeId.StartsWith("template:") && i.Name.StartsWith("Intro"));
        palette.Query = "watermark";
        Assert.Contains(palette.Groups.SelectMany(g => g.Items), i => i.TypeId == "template:Logo watermark");

        var other = Ui.NewCanvas(); other.Templates = reopened;
        Assert.True(other.InsertTemplate(reopened.Items.First(i => !i.IsBuiltIn).Name, 50, 50));
        Assert.Equal(2, other.Nodes.Count); Assert.Single(other.Connections);

        Assert.True(reopened.Delete(reopened.Items.First(i => !i.IsBuiltIn).Name));
        Assert.DoesNotContain(reopened.Items, i => !i.IsBuiltIn);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void A_damaged_group_file_is_skipped_not_fatal()
    {
        var dir = Temp(); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "broken.json"), "{ not json");
        var templates = new TemplateLibrary(dir);
        Assert.DoesNotContain(templates.Items, i => i.Name == "broken");
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Prompt_accepts_text_and_ignores_blank_input()
    {
        var p = new PromptViewModel(); string? got = null;
        p.Open("Name", "x", t => got = t); p.Text = "   "; p.Accept();
        Assert.Null(got); Assert.False(p.IsOpen);
        p.Open("Name", "x", t => got = t); p.Text = " Hello "; p.Accept();
        Assert.Equal("Hello", got);
    }
}

public class SearchAndMenuTests
{
    private static (CanvasViewModel C, NodeSearchViewModel S) Setup()
    {
        var c = Ui.NewCanvas();
        c.Templates = new TemplateLibrary(Path.Combine(Path.GetTempPath(), "ffne-" + Guid.NewGuid().ToString("N")));
        return (c, new NodeSearchViewModel(c, new HelpService(Ui.Docs), c.Templates));
    }

    [Fact]
    public void Typing_finds_nodes_by_name_and_keyword_and_Enter_adds_the_chosen_one_where_it_was_opened()
    {
        var (c, s) = Setup();
        s.Open(500, 300);
        s.Query = "blur";
        Assert.Equal("Blur", s.Results[0].Name);
        var node = s.Accept()!;
        Assert.Equal(VideoBlur, node.TypeId);
        Assert.Equal((500d, 300d), (node.X, node.Y));
        Assert.False(s.IsOpen);
    }

    [Fact]
    public void Arrow_keys_move_the_selection_and_wrap()
    {
        var (_, s) = Setup();
        s.Open(0, 0); s.Query = "fade";
        Assert.True(s.Results.Count >= 2);
        Assert.Equal(0, s.SelectedIndex);
        s.Move(-1); Assert.Equal(s.Results.Count - 1, s.SelectedIndex);
        s.Move(1); Assert.Equal(0, s.SelectedIndex);
    }

    [Fact]
    public void Opened_from_a_dragged_socket_it_offers_only_nodes_that_fit_and_connects_the_new_node()
    {
        var (c, s) = Setup();
        var src = c.Add(MediaInput, 0, 0, ("path", "/x/a.mp4"));
        // Dropping a clip line on empty canvas
        PortViewModel? requested = null;
        c.SearchRequested += (x, y, from) => { requested = from; s.Open(x, y, from); };
        var clip = src.Out("clip");
        c.BeginConnection(clip, clip.X, clip.Y);
        c.UpdateConnection(900, 500, null);
        c.CompleteConnection(null);
        Assert.Same(clip, requested);
        Assert.True(s.IsOpen);
        Assert.All(s.Results.Where(r => !r.IsTemplate), r => Assert.NotNull(c.Catalog.Find(r.Key)));
        Assert.DoesNotContain(s.Results, r => r.Key == MediaInput);          // a source has no input to feed
        s.Query = "trim";
        var node = s.Accept()!;
        Assert.Equal(1, c.Connections.Count);
        Assert.Equal(src.Id, c.Connections[0].Connection.FromNode);
        Assert.Equal(node.Id, c.Connections[0].Connection.ToNode);
    }

    [Fact]
    public void A_click_on_a_socket_without_a_real_drag_does_not_open_the_popup()
    {
        var (c, s) = Setup();
        var src = c.Add(MediaInput, 0, 0);
        var opened = false; c.SearchRequested += (_, _, _) => opened = true;
        var p = src.Out("clip");
        c.BeginConnection(p, p.X, p.Y); c.UpdateConnection(p.X + 3, p.Y + 2, null); c.CompleteConnection(null);
        Assert.False(opened);
    }

    [Fact]
    public void Dropping_a_clip_on_a_frames_socket_connects_through_a_bridge_and_says_so_while_hovering()
    {
        var c = Ui.NewCanvas();
        var photo = c.Add(ImageInput, 0, 0); var blur = c.Add(VideoBlur, 400, 0);
        var hover = c.Evaluate(photo.Out("clip"), blur.In("frames"));
        Assert.True(hover.CanConnect);
        Assert.Contains("Clip Video Frames", hover.Hint);
        var r = c.Wire(photo.Out("clip"), blur.In("frames"));
        Assert.True(r.Success);
        Assert.Equal(3, c.Nodes.Count); Assert.Equal(2, c.Connections.Count);
        Assert.Contains("added", c.Status);
        c.Undo();
        Assert.Equal(2, c.Nodes.Count);
    }

    [Fact]
    public void Menus_offer_the_right_things_for_a_node_a_line_a_frame_and_empty_canvas()
    {
        var c = Ui.NewCanvas();
        c.Templates = new TemplateLibrary(Path.Combine(Path.GetTempPath(), "ffne-" + Guid.NewGuid().ToString("N")));
        var a = c.Add(MediaInput, 0, 0); var b = c.Add(ClipTrim, 600, 0);
        c.Wire(a.Out("clip"), b.In("clip"));

        var nodeMenu = c.BuildMenu(a.X + 20, a.Y + 10);
        Assert.DoesNotContain(nodeMenu, m => m.Header == "Preview this node");
        Assert.Contains(nodeMenu, m => m.Header.StartsWith("View in a Viewer"));
        Assert.Contains(nodeMenu, m => m.Header == "Delete");
        Assert.False(nodeMenu.First(m => m.Header == "Align").IsEnabled);          // one node: nothing to align to
        Assert.True(a.IsSelected);                                                // the right-clicked node became the selection

        var line = c.Connections.Single();
        var p = line.Segments[0].At(0.5);
        var lineMenu = c.BuildMenu(p.X, p.Y);
        Assert.Contains(lineMenu, m => m.Header == "Delete connection");
        lineMenu.First(m => m.Header == "Add reroute point here").Invoke!();
        Assert.Single(line.Waypoints);
        Assert.True(c.BuildMenu(line.Waypoints[0].X, line.Waypoints[0].Y).First(m => m.Header == "Remove reroute points").IsEnabled);

        var canvasMenu = c.BuildMenu(3000, 3000);
        Assert.Contains(canvasMenu, m => m.Header == "Add node…");
        Assert.False(canvasMenu.First(m => m.Header == "Paste").IsEnabled);
        c.SelectNodes(new[] { a.Id }); c.Copy();
        Assert.True(c.BuildMenu(3000, 3000).First(m => m.Header == "Paste").IsEnabled);

        c.SelectNodes(new[] { a.Id, b.Id });
        var frame = c.GroupSelection()!;
        var frameMenu = c.BuildMenu(frame.X + 30, frame.Y + 8);
        Assert.Contains(frameMenu, m => m.Header == "Rename group…");
        Assert.Equal(6, frameMenu.First(m => m.Header == "Colour").Children!.Count);
        frameMenu.First(m => m.Header == "Colour").Children!.First(m => m.Header == "Green").Invoke!();
        Assert.Equal("green", frame.Color);
        frameMenu.First(m => m.Header.StartsWith("Delete group")).Invoke!();
        Assert.Empty(c.Frames);
    }

    [Fact]
    public void Menu_actions_raise_the_requests_the_shell_listens_for()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0);
        NodeViewModel? renamed = null; double sx = 0, sy = 0;
        c.RenameNodeRequested += n => renamed = n; c.SearchRequested += (x, y, _) => { sx = x; sy = y; };
        var menu = c.BuildMenu(a.X + 10, a.Y + 10);
        Assert.DoesNotContain(menu, m => m.Header == "Preview this node");              // the player only ever plays a Viewer
        menu.First(m => m.Header == "Rename…").Invoke!();
        Assert.Same(a, renamed);
        c.BuildMenu(2000, 2000).First(m => m.Header == "Add node…").Invoke!();
        Assert.Equal((2000d, 2000d), (sx, sy));
    }

    [Fact]
    public void Disconnect_everything_removes_all_lines_of_the_selection_in_one_step()
    {
        var c = Ui.NewCanvas();
        var a = c.Add(MediaInput, 0, 0); var t = c.Add(ClipTrim, 300, 0); var x = c.Add(ClipExport, 600, 0);
        c.Wire(a.Out("clip"), t.In("clip")); c.Wire(t.Out("clip"), x.In("clip"));
        c.Select(t);
        c.DisconnectSelection();
        Assert.Empty(c.Connections);
        c.Undo();
        Assert.Equal(2, c.Connections.Count);
    }
}

public class AskTests
{
    private static (CanvasViewModel C, AskViewModel A) Setup(out NodeViewModel export)
    {
        var c = Ui.NewCanvas();
        var src = c.Add(MediaInput, 0, 0, ("path", "/x/a.mp4"));
        var enc = c.Add(EncodeVideo, 300, 0);
        export = enc;
        var ffmpeg = FfmpegTools.FindFfmpeg();
        return (c, new AskViewModel(c, () => ffmpeg));
    }

    [Fact]
    public async Task Why_this_codec_explains_the_choice_and_asks_the_real_ffmpeg_about_it()
    {
        var (c, ask) = Setup(out var enc);
        c.Select(enc);
        ask.Kind = AskKind.WhyCodec;
        Assert.Equal("codec", ask.SelectedSetting?.Id);
        var answer = await ask.AskAsync();
        var text = answer.AsText();
        Assert.Contains("libx264", text);
        Assert.Contains("H.264", text);
        if (FfmpegTools.FindFfmpeg() is not null)
        {
            Assert.Contains("What your FFmpeg reports", text);
            Assert.Contains("pixel formats", text);
        }
        Assert.Contains("The other choices", text);
    }

    [Fact]
    public async Task Why_this_codec_on_a_node_without_a_codec_says_so()
    {
        var (c, ask) = Setup(out _);
        var trim = c.Add(ClipTrim, 600, 0); c.Select(trim);
        ask.Kind = AskKind.WhyCodec;
        var text = (await ask.AskAsync()).AsText();
        Assert.Contains("no codec setting", text);
    }

    [Fact]
    public void Why_incompatible_explains_the_mismatch_and_names_the_fix()
    {
        var c = Ui.NewCanvas();
        var tone = c.Add(ToneSource, 0, 0); var blur = c.Add(VideoBlur, 400, 0);
        var ask = new AskViewModel(c, () => null);
        ask.Kind = AskKind.WhyIncompatible;
        ask.SelectedOutput = ask.OutputPorts.First(p => p.Owner == tone);
        ask.SelectedInput = ask.InputPorts.First(p => p.Owner == blur);
        var text = ask.AskAsync().GetAwaiter().GetResult().AsText();
        Assert.Contains("audio", text.ToLowerInvariant());
        Assert.Contains("video", text.ToLowerInvariant());
        Assert.Contains("What to do", text);
    }

    [Fact]
    public void Why_incompatible_mentions_the_automatic_bridge_when_there_is_one()
    {
        var c = Ui.NewCanvas();
        var photo = c.Add(ImageInput, 0, 0); var blur = c.Add(VideoBlur, 400, 0);
        var ask = new AskViewModel(c, () => null) { Kind = AskKind.WhyIncompatible };
        ask.SelectedOutput = ask.OutputPorts.First(p => p.Owner == photo && p.Id == "clip");
        ask.SelectedInput = ask.InputPorts.First(p => p.Owner == blur);
        var text = ask.AskAsync().GetAwaiter().GetResult().AsText();
        Assert.Contains("Clip Video Frames", text);
    }

    [Fact]
    public void The_last_refused_connection_is_offered_without_asking_again()
    {
        var c = Ui.NewCanvas();
        var tone = c.Add(ToneSource, 0, 0); var blur = c.Add(VideoBlur, 400, 0);
        var ask = new AskViewModel(c, () => null);
        var r = c.Wire(tone.Out("samples"), blur.In("frames"));
        Assert.False(r.Success);
        ask.ExplainLastRefusal();
        Assert.Equal(AskKind.WhyIncompatible, ask.Kind);
        Assert.Same(tone, ask.SelectedOutput!.Owner); Assert.Same(blur, ask.SelectedInput!.Owner);
    }

    [Fact]
    public async Task What_if_compares_the_real_commands_before_and_after()
    {
        var c = Ui.NewCanvas();
        var src = c.Add(MediaInput, 0, 0, ("path", "/x/a.mp4")); var enc = c.Add(EncodeVideo, 300, 0);
        var exp = c.Add(OutputMux, 600, 0, ("path", "/x/o.mp4"));
        c.Wire(src.Out("clip"), c.Add(ClipVideo, 150, 150).In("clip"));
        c.Select(enc);
        var ask = new AskViewModel(c, () => null) { Kind = AskKind.WhatIf };
        ask.SelectedSetting = ask.Settings.First(s => s.Id == "quality");
        ask.NewValue = "35";
        var answer = await ask.AskAsync();
        Assert.Contains("What 'Quality (CRF)' does", answer.AsText());
        Assert.Contains("What changes in the FFmpeg command", answer.AsText());
    }

    [Fact]
    public void Command_diff_reports_only_what_changed()
    {
        var a = new[] { "-i", "in.mp4", "-c:v", "libx264", "-crf", "20", "out.mp4" };
        var b = new[] { "-i", "in.mp4", "-c:v", "libx264", "-crf", "35", "out.mp4" };
        var diff = CommandDiff.Compare(a, b);
        Assert.Single(diff);
        Assert.Contains("-crf 20", diff[0]); Assert.Contains("-crf 35", diff[0]);
        Assert.Empty(CommandDiff.Compare(a, a));
        Assert.Contains("added", CommandDiff.Compare(a, a.Concat(new[] { "-y" }).ToArray()).Single());
    }
}
