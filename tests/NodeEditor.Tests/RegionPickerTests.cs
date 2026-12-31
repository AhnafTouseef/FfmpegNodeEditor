using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Ffmpeg;
using NodeEditor.Media.Probing;
using NodeEditor.Presentation;
using Xunit;
using static NodeEditor.Core.Library.ExtendedNodeIds;
using static NodeEditor.Core.Library.StandardNodeIds;

namespace NodeEditor.Tests;

/// <summary>The rectangle picker: what it reads from a node's four numbers, what it writes back, and the picture it shows.</summary>
public class RegionPickerTests
{
    private static (CanvasViewModel C, NodeViewModel Node) Setup(WorkflowMode mode, string type, string? filter = null, int w = 1280, int h = 720)
    {
        var c = Ui.NewCanvas(mode);
        var src = c.Add(TestPattern, 0, 0, ("width", w), ("height", h));
        var node = c.Add(type, 300, 0, filter is null ? Array.Empty<(string, object?)>() : new (string, object?)[] { ("filter", filter) });
        c.Wire(src.Out("frames"), node.In("frames"));
        return (c, node);
    }

    private static string Text(CanvasViewModel c, NodeViewModel n, string id) => Convert.ToString(c.Workflow.Nodes.First(x => x.Id == n.Id).Settings.GetValueOrDefault(id), System.Globalization.CultureInfo.InvariantCulture) ?? "";

    [Fact]
    public void The_formula_reader_knows_iw_ih_and_arithmetic()
    {
        Assert.Equal(1280, RegionExpr.TryEval("iw", 1280, 720));
        Assert.Equal(640, RegionExpr.TryEval("iw/2", 1280, 720));
        Assert.Equal(1480, RegionExpr.TryEval("iw+200", 1280, 720));
        Assert.Equal(360, RegionExpr.TryEval("(ih-0)/2", 1280, 720));
        Assert.Equal(100, RegionExpr.TryEval("min(100,iw)", 1280, 720));
        Assert.Equal(1080, RegionExpr.TryEval("in_h*1.5", 1280, 720));
        Assert.Null(RegionExpr.TryEval("t*10", 1280, 720));                      // time-based: not something a picture can show
        Assert.Null(RegionExpr.TryEval("iw/", 1280, 720));
        Assert.True(RegionExpr.IsPlainNumber("12")); Assert.True(RegionExpr.IsPlainNumber(" -4 ")); Assert.False(RegionExpr.IsPlainNumber("iw/2"));
    }

    [Fact]
    public void Crop_reads_its_numbers_and_shows_them_inside_the_picture()
    {
        var (c, crop) = Setup(WorkflowMode.Local, VideoCrop, w: 640, h: 360);
        var s = c.RegionOf(crop)!;
        Assert.True(s.Enabled); Assert.Equal("crop", s.Kind);
        Assert.Equal((640, 360), (s.InputWidth, s.InputHeight));
        Assert.Equal((0.0, 0.0, 640.0, 360.0), (s.X, s.Y, s.Width, s.Height));      // the default 1280x720 is shown as what FFmpeg could use
    }

    [Fact]
    public void Writing_a_crop_rectangle_keeps_it_inside_and_even()
    {
        var (c, crop) = Setup(WorkflowMode.Local, VideoCrop);
        var r = c.SetRegion(crop, 101, 51, 301, 201)!.Value;
        Assert.Equal((100.0, 50.0, 300.0, 200.0), r);
        Assert.Equal("100", Text(c, crop, "x")); Assert.Equal("300", Text(c, crop, "width"));
        r = c.SetRegion(crop, -40, 700, 5000, 5000)!.Value;                          // dragged way outside
        Assert.Equal((0.0, 0.0, 1280.0, 720.0), r);
        r = c.SetRegion(crop, 1270, 710, 100, 100)!.Value;                           // pushed over the corner
        Assert.True(r.X + r.W <= 1280 && r.Y + r.H <= 720 && r.W >= 2 && r.H >= 2, $"{r}");
        Assert.True(r.X % 2 == 0 && r.Y % 2 == 0 && r.W % 2 == 0 && r.H % 2 == 0, $"even numbers: {r}");
    }

    [Fact]
    public void A_whole_drag_is_one_undo_step()
    {
        var (c, crop) = Setup(WorkflowMode.Local, VideoCrop);
        var depth = c.Editor.UndoCount;
        using (c.BeginRegion(crop)) { c.SetRegion(crop, 10, 10, 800, 400); c.SetRegion(crop, 20, 30, 700, 300); c.SetRegion(crop, 40, 60, 600, 200); }
        Assert.Equal(depth + 1, c.Editor.UndoCount);
        c.Undo();
        Assert.Equal("0", Text(c, crop, "x").Length == 0 ? "0" : Text(c, crop, "x"));
        Assert.Equal("1280", Text(c, crop, "width"));
    }

    [Fact]
    public void Delogo_and_drawbox_use_the_selected_filters_own_settings()
    {
        var (c, node) = Setup(WorkflowMode.Local, FilterLibrary.Find("delogo")!.Family, "delogo");
        var ids = c.RegionIdsOf(node)!;
        Assert.Equal("cover", ids.Kind);
        Assert.Equal(FilterLibrary.SettingId("delogo", "w"), ids.Width);
        c.SetRegion(node, 20, 30, 200, 100);
        Assert.Equal("20", Text(c, node, ids.X)); Assert.Equal("200", Text(c, node, ids.Width));
        var s = c.RegionOf(node)!;
        Assert.Equal((20.0, 30.0, 200.0, 100.0), (s.X, s.Y, s.Width, s.Height));

        var (c2, box) = Setup(WorkflowMode.Local, FilterLibrary.Find("drawbox")!.Family, "drawbox");
        Assert.Equal("box", c2.RegionIdsOf(box)!.Kind);
        c2.Editor.SetSetting(box.Id, FilterLibrary.SettingId("drawbox", "color"), "red@0.5");
        Assert.Equal("red@0.5", c2.RegionColorText(box));

        var plain = FilterLibrary.Filters.Values.First(f => f.Region is null && f.Family == FilterLibrary.Find("pad")!.Family);
        var (c3, other) = Setup(WorkflowMode.Local, plain.Family, plain.Name);
        Assert.Null(c3.RegionIdsOf(other));                                          // other filters have no picker
        Assert.False(other.HasRegion);
    }

    [Fact]
    public void Pad_shows_the_canvas_around_the_picture_and_may_start_outside_it()
    {
        var (c, pad) = Setup(WorkflowMode.Local, FilterLibrary.Find("pad")!.Family, "pad");
        var ids = c.RegionIdsOf(pad)!;
        c.Editor.SetSetting(pad.Id, ids.Width, "iw+200"); c.Editor.SetSetting(pad.Id, ids.Height, "ih"); c.Editor.SetSetting(pad.Id, ids.X, "100"); c.Editor.SetSetting(pad.Id, ids.Y, "0");
        var s = c.RegionOf(pad)!;
        Assert.True(s.Enabled && s.HasFormula);                                      // a formula the picker can read: it is shown, and dragging will replace it
        Assert.Equal((-100.0, 0.0, 1480.0, 720.0), (s.X, s.Y, s.Width, s.Height));
        var r = c.SetRegion(pad, -50, -20, 100, 100)!.Value;                         // too small to hold the picture: grows to hold it
        Assert.True(r.X <= 0 && r.Y <= 0 && r.X + r.W >= 1280 && r.Y + r.H >= 720, $"{r}");
        Assert.True(r.W % 2 == 0 && r.H % 2 == 0, $"even canvas {r}");
        Assert.Equal("50", Text(c, pad, ids.X));                                     // FFmpeg's x is where the picture sits in the canvas
        Assert.True(RegionExpr.IsPlainNumber(Text(c, pad, ids.Width)));
        Assert.False(c.RegionOf(pad)!.HasFormula);
    }

    [Fact]
    public void Unknown_size_and_unknown_formulas_disable_the_picker_and_say_why()
    {
        var devCanvas = Ui.NewCanvas(WorkflowMode.Export);                           // a file input has no size until a file is chosen
        var devSrc = devCanvas.Add(MediaInput); var devVideo = devCanvas.Add(ClipVideo); var devCrop = devCanvas.Add(VideoCrop);
        devCanvas.Wire(devSrc.Out("clip"), devVideo.In("clip")); devCanvas.Wire(devVideo.Out("frames"), devCrop.In("frames"));
        var s = devCanvas.RegionOf(devCrop)!;
        Assert.False(s.Enabled); Assert.False(s.InputKnown);
        Assert.Contains("Developer mode", s.Note);

        var (c, pad) = Setup(WorkflowMode.Local, FilterLibrary.Find("pad")!.Family, "pad");
        c.Editor.SetSetting(pad.Id, c.RegionIdsOf(pad)!.Width, "iw+t*10");
        var u = c.RegionOf(pad)!;
        Assert.False(u.Enabled); Assert.True(u.InputKnown);
        Assert.Contains("formula", u.Note);

        var lonely = Ui.NewCanvas(WorkflowMode.Local);
        var crop = lonely.Add(VideoCrop);
        Assert.Contains("Connect a video", lonely.RegionOf(crop)!.Note);
    }

    [Fact]
    public void The_picture_comes_from_ffmpeg_at_the_node_s_input_size()
    {
        TestMedia.RequireFfmpeg();
        var media = new BackgroundMediaInfo(new FfprobeRunner(TestMedia.Ffprobe!));
        var c = Ui.NewCanvas(WorkflowMode.Local, media);
        var src = c.Add(MediaInput, 0, 0, ("path", TestMedia.A()));
        var v = c.Add(ClipVideo, 200, 0);
        var scale = c.Add(VideoScale, 400, 0, ("width", 640), ("height", 360));
        var crop = c.Add(VideoCrop, 600, 0);
        c.Wire(src.Out("clip"), v.In("clip")); c.Wire(v.Out("frames"), scale.In("frames")); c.Wire(scale.Out("frames"), crop.In("frames"));
        using var live = new LiveFrames(c, media, () => TestMedia.Ffmpeg) { DebounceMilliseconds = 10 };
        live.RefreshAsync().GetAwaiter().GetResult();
        Assert.True(crop.Frame is { Phase: FramePhase.Ready }, crop.Frame?.Message);
        Assert.Equal((640, 360), (crop.Frame!.Width, crop.Frame.Height));            // the picture the Crop receives, after the Scale before it
        var s = c.RegionOf(crop)!;
        Assert.Equal((640, 360), (s.InputWidth, s.InputHeight));

        live.SetTime(crop, 2.0);                                                     // the change schedules its own refresh; wait for that one
        for (var i = 0; i < 100 && !(crop.Frame is { Time: > 1.9 }); i++) Thread.Sleep(100);
        Assert.True(crop.Frame is { Phase: FramePhase.Ready } f && Math.Abs(f.Time - 2.0) < 1e-6, $"another moment gives another picture: {crop.Frame?.Phase} t={crop.Frame?.Time} {crop.Frame?.Message} regionTime={crop.RegionTime} length={c.InputFormat(crop)?.Duration}");
    }
}
