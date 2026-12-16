using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;

namespace NodeEditor.Core.Library;

public sealed record TemplateInfo(string Name, string Description, Workflow Workflow);

/// <summary>
/// Ready-made groups shown under "My groups" next to the ones the user saves. Each one is an ordinary
/// snippet: a few nodes, already wired, with the open ends left for the user to connect.
/// </summary>
public static class BuiltInTemplates
{
    public static IReadOnlyList<TemplateInfo> All()
    {
        var catalog = NodeCatalog.CreateStandard();
        return new[] { Watermark(catalog), FadeInAndOut(catalog), TitleText(catalog) };
    }

    private sealed class Builder
    {
        private readonly NodeCatalog _catalog;
        public Workflow Workflow { get; }
        public Builder(NodeCatalog catalog, string name) { _catalog = catalog; Workflow = new Workflow { Name = name }; }

        public NodeInstance Node(string type, double x, double y, params (string Key, object Value)[] settings)
        {
            var node = _catalog.CreateNode(type, x, y);
            foreach (var (k, v) in settings) node.Settings[k] = SettingValue.Normalize(v);
            return Workflow.AddNode(node);
        }

        public void Link(NodeInstance from, string fromPort, NodeInstance to, string toPort) =>
            Workflow.AddConnection(from.Id, fromPort, to.Id, toPort);

        public Builder Frame(string title, string color, double x, double y, double w, double h)
        {
            Workflow.AddFrame(new FrameBox { Title = title, Color = color, X = x, Y = y, Width = w, Height = h });
            return this;
        }
    }

    private static TemplateInfo Watermark(NodeCatalog catalog)
    {
        var b = new Builder(catalog, "Logo watermark").Frame("Logo watermark: connect a clip to both 'Clip' inputs and choose the logo file", "orange", 0, 0, 1000, 330);
        var picture = b.Node(ExtendedNodeIds.ClipVideo, 30, 50);
        var sound = b.Node(ExtendedNodeIds.ClipAudio, 30, 190);
        var logo = b.Node(ExtendedNodeIds.ImageInput, 30, 330);
        var logoFrames = b.Node(ExtendedNodeIds.ClipVideo, 290, 330);
        var overlay = b.Node(ExtendedNodeIds.VideoOverlay, 560, 60);
        var compose = b.Node(ExtendedNodeIds.ClipCompose, 790, 120);
        b.Link(picture, "frames", overlay, "base");
        b.Link(logo, "clip", logoFrames, "clip");
        b.Link(logoFrames, "frames", overlay, "overlay");
        b.Link(overlay, "frames", compose, "frames");
        b.Link(sound, "samples", compose, "samples");
        b.Workflow.Frames[0].Height = 520;
        return new TemplateInfo("Logo watermark", "Puts a still image (a logo) on top of the picture and keeps the sound. Connect your clip to the two 'Clip' inputs and choose the image file.", b.Workflow);
    }

    private static TemplateInfo FadeInAndOut(NodeCatalog catalog)
    {
        var b = new Builder(catalog, "Fade in and out").Frame("Fade in and out: connect a clip to both 'Clip' inputs", "purple", 0, 0, 1260, 360);
        var picture = b.Node(ExtendedNodeIds.ClipVideo, 30, 50);
        var videoIn = b.Node(ExtendedNodeIds.VideoFade, 290, 50, ("direction", "in"), ("duration", 1.0));
        var videoOut = b.Node(ExtendedNodeIds.VideoFade, 540, 50, ("direction", "out"), ("duration", 1.0));
        var sound = b.Node(ExtendedNodeIds.ClipAudio, 30, 220);
        var audioIn = b.Node(ExtendedNodeIds.AudioFade, 290, 220, ("direction", "in"), ("duration", 1.0));
        var audioOut = b.Node(ExtendedNodeIds.AudioFade, 540, 220, ("direction", "out"), ("duration", 1.0));
        var compose = b.Node(ExtendedNodeIds.ClipCompose, 820, 130);
        b.Link(picture, "frames", videoIn, "frames"); b.Link(videoIn, "frames", videoOut, "frames"); b.Link(videoOut, "frames", compose, "frames");
        b.Link(sound, "samples", audioIn, "samples"); b.Link(audioIn, "samples", audioOut, "samples"); b.Link(audioOut, "samples", compose, "samples");
        return new TemplateInfo("Fade in and out", "Fades the picture and the sound in at the start and out at the end. Set the 'Starts at' time of each fade-out to suit your clip.", b.Workflow);
    }

    private static TemplateInfo TitleText(NodeCatalog catalog)
    {
        var b = new Builder(catalog, "Title text").Frame("Title text: connect a clip to both 'Clip' inputs", "green", 0, 0, 800, 360);
        var picture = b.Node(ExtendedNodeIds.ClipVideo, 30, 50);
        var text = b.Node(ExtendedNodeIds.VideoText, 290, 50, ("text", "My title"), ("end", "4"));
        var sound = b.Node(ExtendedNodeIds.ClipAudio, 30, 220);
        var compose = b.Node(ExtendedNodeIds.ClipCompose, 560, 130);
        b.Link(picture, "frames", text, "frames"); b.Link(text, "frames", compose, "frames"); b.Link(sound, "samples", compose, "samples");
        return new TemplateInfo("Title text", "Shows a title near the bottom of the picture for the first four seconds. Edit the words, the position and the times on the Text node.", b.Workflow);
    }
}
