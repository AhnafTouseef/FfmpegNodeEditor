using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Media;

namespace NodeEditor.Core.Nodes;

/// <summary>Finds the inspected file that feeds an input socket, by walking upstream to the Media Input that reads it.</summary>
public static class UpstreamMedia
{
    /// <summary>
    /// The probed file feeding <paramref name="portId"/> of <paramref name="nodeId"/>. Null when nothing is connected, the file was not
    /// inspected, or several different files are involved (then no single answer is right).
    /// </summary>
    public static MediaInfo? Find(Workflow workflow, NodeCatalog catalog, Func<string, MediaInfo?>? probe, Guid nodeId, string portId)
    {
        var found = new List<MediaInfo>();
        var seen = new HashSet<Guid>();
        var stack = new Stack<Guid>(workflow.IncomingTo(nodeId, portId).Select(c => c.FromNode));
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!seen.Add(id)) continue;
            var upstream = workflow.FindNode(id);
            if (upstream is null) continue;

            if (upstream.TypeId is StandardNodeIds.MediaInput or ExtendedNodeIds.SubtitleInput)
            {
                var path = Values.ValueGraph.Reader(workflow, catalog, upstream).OptionalString("path");
                var info = path is null ? null : probe?.Invoke(path);
                if (info is not null) found.Add(info);
                continue;
            }
            foreach (var c in workflow.IncomingTo(id)) stack.Push(c.FromNode);
        }
        return found.Select(f => f.Path).Distinct().Count() == 1 ? found[0] : null;
    }
}
