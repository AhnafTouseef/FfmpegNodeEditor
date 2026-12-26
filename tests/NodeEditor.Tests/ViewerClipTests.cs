using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Ffmpeg;
using Xunit;
using static NodeEditor.Core.Library.StandardNodeIds;
using static NodeEditor.Core.Library.ExtendedNodeIds;

namespace NodeEditor.Tests;

public class ViewerClipTests
{
    private static PreviewPlan Plan(WorkflowEditor e, NodeInstance viewer) =>
        PreviewCompiler.Plan(e.Workflow, NodeCatalog.CreateStandard(), CompilerRegistry.CreateStandard(), new PreviewRequest { NodeId = viewer.Id, Quality = PreviewQuality.Half, Media = TestMedia.Provider() });

    [SkippableFact]
    public void A_clip_socket_plugged_into_a_viewer_brings_picture_and_sound_but_single_streams_only_their_own()
    {
        TestMedia.RequireFfmpeg();
        var cat = NodeCatalog.CreateStandard();
        var probe = Fx.NewEditor(WorkflowMode.Local);
        var node = probe.Add(MediaInput, ("path", TestMedia.A()));
        var ports = cat.Get(MediaInput).GetOutputs(cat.Settings(probe.Workflow, node)).ToList();
                foreach (var port in ports)
        {
            var e = Fx.NewEditor(WorkflowMode.Local);
            var src = e.Add(MediaInput, ("path", TestMedia.A()));
            var viewer = e.Add(ViewerNode.Id);
            try { e.Link(src, port.Id, viewer, "input"); } catch (Exception) { continue; }
            var plan = Plan(e, viewer);
            if (port.Id == "clip") Assert.True(plan.HasVideo && plan.HasAudio, "clip: " + plan.Problem);
            if (port.Id is "video" or "video1") Assert.True(plan.HasVideo && !plan.HasAudio);
            if (port.Id is "audio" or "audio1") Assert.True(plan.HasAudio && !plan.HasVideo);
        }
    }

    [SkippableFact]
    public void Clip_nodes_between_input_and_viewer_keep_the_sound()
    {
        TestMedia.RequireFfmpeg();
        var cat = NodeCatalog.CreateStandard();
        foreach (var def in cat.All.Where(d => !d.IsViewer && d.TypeId != ClipConcat))
        {
            var probe = Fx.NewEditor(WorkflowMode.Local);
            var n = probe.Add(def.TypeId);
            var settings = cat.Settings(probe.Workflow, n);
            var ins = def.GetInputs(settings).Where(p => !p.IsValue).ToList();
            var outs = def.GetOutputs(settings).Where(p => p.Type.Form == DataForm.Clip).ToList();
            if (outs.Count == 0 || ins.Count != 1 || ins[0].Type.Form != DataForm.Clip) continue;
            var e = Fx.NewEditor(WorkflowMode.Local);
            var src = e.Add(MediaInput, ("path", TestMedia.A()));
            var mid = e.Add(def.TypeId);
            var viewer = e.Add(ViewerNode.Id);
            try { e.Link(src, "clip", mid, ins[0].Id); e.Link(mid, outs[0].Id, viewer, "input"); } catch (Exception) { continue; }
            var plan = Plan(e, viewer);
            Assert.True(plan.HasVideo && plan.HasAudio, $"{def.TypeId}: {plan.Problem}");
        }
    }

    [SkippableFact]
    public void Concatenate_and_Combine_Streams_keep_the_sound_in_a_viewer()
    {
        TestMedia.RequireFfmpeg();
        {
            var e = Fx.NewEditor(WorkflowMode.Local);
            var a = e.Add(MediaInput, ("path", TestMedia.A())); var b = e.Add(MediaInput, ("path", TestMedia.B()));
            var cat = e.Add(ClipConcat); var viewer = e.Add(ViewerNode.Id);
            e.Link(a, "clip", cat, "clip1"); e.Link(b, "clip", cat, "clip2"); e.Link(cat, "clip", viewer, "input");
            var plan = Plan(e, viewer);
            Assert.True(plan.HasVideo && plan.HasAudio, "concat: " + plan.Problem);
        }
        {
            var e = Fx.NewEditor(WorkflowMode.Local);
            var a = e.Add(MediaInput, ("path", TestMedia.A()));
            var comb = e.Add(ClipFromStreams); var viewer = e.Add(ViewerNode.Id);
            e.Link(a, "video1", comb, "video1"); e.Link(a, "audio1", comb, "audio1"); e.Link(comb, "clip", viewer, "input");
            var plan = Plan(e, viewer);
            Assert.True(plan.HasVideo && plan.HasAudio, "combine: " + plan.Problem);
        }
    }
}
