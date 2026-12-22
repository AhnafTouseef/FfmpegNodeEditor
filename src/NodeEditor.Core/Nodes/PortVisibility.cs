using NodeEditor.Core.Graph;
using NodeEditor.Media;

namespace NodeEditor.Core.Nodes;

/// <summary>
/// Which output sockets a node draws. Studio mode shows what the inspected file really contains: one socket per stream, chapters and tags
/// only when there are some. Developer mode shows what the author declared, because the file is not here to look at.
/// A socket that has a connection is always shown, so no wire is ever hidden (an older project, a file that changed).
/// </summary>
public static class PortVisibility
{
    public static IReadOnlyList<PortDefinition> Outputs(NodeDefinition def, SettingsReader settings, WorkflowMode mode, MediaInfo? info, IReadOnlyCollection<string> connectedPorts)
    {
        var studio = mode == WorkflowMode.Local;
        var connected = connectedPorts as ISet<string> ?? connectedPorts.ToHashSet();

        int Highest(PortFamily f)
        {
            var best = 0;
            foreach (var id in connected) if (f.TryParse(id, out var n)) best = Math.Max(best, n);
            return best;
        }

        int Count(PortFamily f)
        {
            if (f.OnlyWhenConnected) return Highest(f);        // older projects keep their wires; nothing new is offered
            var wanted = studio ? (info?.OfKind(f.Kind).Count() ?? 0) : f.Count(settings);
            return Math.Max(wanted, Highest(f));
        }

        bool Include(PortDefinition p)
        {
            if (connected.Contains(p.Id)) return true;
            if (p.HiddenUnlessConnected) return false;
            if (studio && p.PresentWhen is { } present) return info is not null && present(info);
            return true;
        }

        return def.ComposeOutputs(settings, Count, Include);
    }

    /// <summary>The ids of the output sockets of <paramref name="nodeId"/> that have at least one connection.</summary>
    public static HashSet<string> ConnectedOutputs(Workflow workflow, Guid nodeId) =>
        workflow.Connections.Where(c => c.FromNode == nodeId).Select(c => c.FromPort).ToHashSet();
}
