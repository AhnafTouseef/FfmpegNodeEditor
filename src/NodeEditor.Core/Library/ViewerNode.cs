using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;

namespace NodeEditor.Core.Library;

/// <summary>
/// The Viewer: plug anything that carries picture or sound into it and the Preview tab shows how things look at that point of the graph.
/// It writes no file and never becomes part of an export; it only keeps the nodes feeding it from being reported as unused.
/// </summary>
public static class ViewerNode
{
    public const string Id = "util.viewer";

    public static void Register(NodeCatalog catalog)
    {
        catalog.Register(new NodeDef(Id, "Viewer", NodeCategory.Utility)
        {
            Viewer = true,
            KeywordList = new[] { "view", "preview", "watch", "monitor", "inspect", "look", "see", "play", "backdrop" },
            InputPorts = new[]
            {
                new PortDefinition("input", "Input", SocketType.Anything, Optional: true, AllowMultiple: true)
                { Help = "Whatever you want to look at: a clip, a stream, frames or samples. Several can go in together (for example frames and samples)." },
            },
            SettingList = new[]
            {
                SettingDefinition.Bool("autoRefresh", "Update when the graph changes", false)
                    with { Help = "Render the preview again a moment after you change anything that feeds this Viewer. Off by default because every update runs FFmpeg." },
            },
            HelpText = new NodeHelp("Shows what the graph looks and sounds like at the point you plug it in.",
                "Connect any socket to the Viewer and press Preview (or Ctrl+Shift+click a node, as in Blender's Node Wrangler) to render a small copy of exactly what flows there. The picture and sound come from the same nodes the export would use, so what you see is what you get; only size and quality are reduced for speed.",
                "It lets you check each step of a long chain without building an export, and move the Viewer along the chain to find where something goes wrong.",
                "Plug it in after a filter to see its effect, or in front of it to see the original. Leave Update on for quick tweaks and off for slow chains.")
            { Limitations = new[] { "Needs Studio mode: the real files have to be on this machine.", "Writes nothing; use an output node to save a result." } },
            Validator = ctx =>
            {
                if (!ctx.IsConnected("input"))
                    ctx.Info("VIEWER_EMPTY", "Nothing is connected to this Viewer.", "Plug the socket you want to look at into its Input.");
                else if (ctx.Mode == Graph.WorkflowMode.Export)
                    ctx.Info("VIEWER_NEEDS_STUDIO", "A Viewer only works in Studio mode, where the real files are available.",
                        "Switch from Developer mode to Studio mode to preview.");
            },
        });
    }
}
