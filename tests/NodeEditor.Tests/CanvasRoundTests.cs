using NodeEditor.Core.Library;
using NodeEditor.Presentation;
using Xunit;

namespace NodeEditor.Tests;

/// <summary>Duplicate with links, frames, drag-and-drop import: the canvas behaviours of this round.</summary>
public class CanvasRoundTests
{
    [Fact]
    public void Duplicate_with_links_keeps_the_noodles_going_into_the_copy_and_plain_duplicate_does_not()
    {
        var c = Ui.NewCanvas();
        var input = c.Add("media.input", 10, 20);
        var trim = c.Add("clip.trim", 400, 60);
        Assert.True(c.Wire(input.Out("clip"), trim.In("clip")).Success);

        c.SelectNodes(new[] { trim.Id });
        c.DuplicateSelection(40, keepInputLinks: true);
        Assert.Equal(3, c.Nodes.Count);
        Assert.Equal(2, c.Connections.Count);          // the copy is fed by the same Media Input

        c.Undo();
        Assert.Equal(1, c.Connections.Count);
        c.SelectNodes(new[] { trim.Id });
        c.DuplicateSelection(40, keepInputLinks: false);
        Assert.Equal(3, c.Nodes.Count);
        Assert.Equal(1, c.Connections.Count);          // a plain duplicate starts unplugged
    }

    [Fact]
    public void Creating_a_frame_with_nothing_selected_makes_an_empty_frame_and_with_a_selection_wraps_it()
    {
        var c = Ui.NewCanvas();
        var a = c.Add("media.input", 10, 20);
        c.SelectNodes(Array.Empty<Guid>());
        var frame = c.CreateFrame(300, 300);
        Assert.NotNull(frame);
        Assert.Single(c.Frames);
        Assert.Empty(c.Workflow.Frames.Single().Members);

        c.SelectNodes(new[] { a.Id });
        c.CreateFrame(0, 0, "Wrapped");
        Assert.Equal(2, c.Frames.Count);
        Assert.Contains(a.Id, c.Workflow.Frames.Last().Members);
    }

    [Fact]
    public void Dropped_files_become_the_right_input_nodes_in_one_undo_step()
    {
        var c = Ui.NewCanvas();
        var added = c.ImportFiles(new[] { "/m/film.mkv", "/m/pic.png", "/m/subs.srt" }, 100, 100);
        Assert.Equal(3, added.Count);
        Assert.Equal(new[] { StandardNodeIds.MediaInput, ExtendedNodeIds.ImageInput, ExtendedNodeIds.SubtitleInput }, added.Select(n => n.TypeId).ToArray());
        Assert.Equal("/m/film.mkv", c.Workflow.Nodes.First(n => n.Id == added[0].Id).Settings["path"].ToString());
        Assert.True(added[1].Y > added[0].Y, "they are stacked, not piled up");
        c.Undo();
        Assert.Empty(c.Nodes);
    }

    [Fact]
    public void A_frame_member_stays_in_its_frame_until_it_is_removed_on_purpose()
    {
        var c = Ui.NewCanvas();
        var a = c.Add("media.input", 10, 20);
        c.SelectNodes(new[] { a.Id });
        c.GroupSelection("Box");
        Assert.Contains(a.Id, c.Workflow.Frames.Single().Members);
        c.BeginMove(); c.MoveBy(2000, 2000); c.EndMove();
        Assert.Contains(a.Id, c.Workflow.Frames.Single().Members);
        c.SelectNodes(new[] { a.Id });
        c.RemoveSelectionFromFrames();
        Assert.DoesNotContain(a.Id, c.Workflow.Frames.Single().Members);
    }

    [Fact]
    public void Detaching_a_node_from_the_middle_of_a_chain_rejoins_its_neighbours_in_one_undo_step()
    {
        var c = Ui.NewCanvas();
        var input = c.Add("media.input", 10, 20);
        var trim = c.Add("clip.trim", 400, 60);
        var export = c.Add("clip.export", 800, 60);
        Assert.True(c.Wire(input.Out("clip"), trim.In("clip")).Success);
        Assert.True(c.Wire(trim.Out("clip"), export.In("clip")).Success);

        c.Select(trim);
        Assert.Equal(2, c.DetachSelection());
        Assert.Single(c.Connections);
        Assert.Equal(input.Id, c.Connections[0].Connection.FromNode);      // Media Input now feeds the export directly
        Assert.Equal(export.Id, c.Connections[0].Connection.ToNode);

        c.Undo();
        Assert.Equal(2, c.Connections.Count);
        Assert.Contains(c.Connections, x => x.Connection.FromNode == input.Id && x.Connection.ToNode == trim.Id);
    }

    [Fact]
    public void Detaching_two_linked_nodes_keeps_the_line_between_them()
    {
        var c = Ui.NewCanvas();
        var input = c.Add("media.input", 10, 20);
        var trim = c.Add("clip.trim", 400, 60);
        var speed = c.Add("clip.speed", 800, 60);
        Assert.True(c.Wire(input.Out("clip"), trim.In("clip")).Success);
        Assert.True(c.Wire(trim.Out("clip"), speed.In("clip")).Success);
        c.SelectNodes(new[] { trim.Id, speed.Id });
        Assert.Equal(1, c.DetachSelection());
        Assert.Single(c.Connections);
        Assert.Equal(trim.Id, c.Connections[0].Connection.FromNode);
    }
}
