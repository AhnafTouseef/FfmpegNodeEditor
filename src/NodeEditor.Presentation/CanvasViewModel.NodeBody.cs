using System.Globalization;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;

namespace NodeEditor.Presentation;

/// <summary>Settings inside nodes, and changing a node's width.</summary>
public sealed partial class CanvasViewModel
{
    private IDisposable? _resizeScope;

    public enum EdgeSide { Left, Right }

    // ------------------------------------------------------------------ settings shown in the node

    /// <summary>
    /// Keeps <see cref="NodeViewModel.Settings"/> in step with the document: the settings that apply right now (some depend on
    /// others), the same objects the inspector uses, each reading its value from the node itself.
    /// </summary>
    private void RefreshNodeSettings(NodeViewModel vm)
    {
        if (vm.Definition is null) { if (vm.Settings.Count > 0) vm.SetSettings(Array.Empty<SettingViewModel>()); return; }

        var reader = _catalog.Settings(vm.Node);
        string? rampMode;
        if (vm.Definition is NodeDef { Ramp: { } r2 })
        {
            var mode = reader.OptionalString(r2.UnitSetting) ?? "time";
            rampMode = mode is "time" or "normalized" ? mode : null;
        }
        else rampMode = null;
        var rampWave = rampMode is not null && reader.OptionalString("target") is not "video";      // frames have no sound to draw
        var region = RegionIdsOf(vm);
        var regionChanged = region != vm.Region;
        vm.Region = region;
        var graph = GraphKindOf(vm);
        var graphChanged = graph != vm.Graph;
        vm.Graph = graph;
        if (regionChanged && region is null && graph is null) { vm.SetFrame(null); vm.SetOutFrame(null); }
        var rampChanged = rampMode != vm.RampMode || rampWave != vm.RampWave || regionChanged || graphChanged;
        vm.RampMode = rampMode;
        vm.RampWave = rampWave;
        var driven = Workflow.IncomingTo(vm.Id).Any() ? Core.Values.ValueGraph.DrivenSettings(Workflow, _catalog, vm.Node) : null;
        var visible = vm.Definition.Settings.Where(s => SettingApplies(s, reader, Mode)).ToList();   // a field filled in by a socket stays, showing what arrives
        var signature = string.Join(",", visible.Select(s => s.Id));
        if (rampChanged && signature == vm.SettingsSignature) vm.RaiseSizeChanged();
        if (signature != vm.SettingsSignature)
        {
            var existing = vm.Settings.ToDictionary(s => s.Id);
            vm.SetSettings(visible.Select(s => existing.TryGetValue(s.Id, out var keep) ? keep : new SettingViewModel(this, vm, s)).ToList());
            vm.SettingsSignature = signature;
        }

        foreach (var s in vm.Settings) s.SetDriven(driven?.Contains(s.Id) == true);
        foreach (var s in vm.Settings) if (s.RefreshDynamicChoices()) vm.RaiseSizeChanged();     // a field that became a dropdown (or back) is rebuilt

        // Tell the editors to re-read only when something about this node's values actually changed.
        var stamp = string.Join("|", vm.Node.Settings.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Key + "=" + Convert.ToString(kv.Value, CultureInfo.InvariantCulture)));
        if (stamp != vm.SettingsStamp)
        {
            vm.SettingsStamp = stamp;
            foreach (var s in vm.Settings) s.RefreshValue();
        }
    }

    /// <summary>The inspected file behind one input of a node (found through any nodes in between), or null when there is none or it was not inspected.</summary>
    internal NodeEditor.Media.MediaInfo? InspectedInput(NodeViewModel node, string portId) =>
        UpstreamMedia.Find(Workflow, _catalog, p => _media.Get(p), node.Id, portId);

    private static bool SettingApplies(SettingDefinition setting, SettingsReader reader, WorkflowMode mode)
    {
        if (setting.Hidden) return false;
        if (setting.ExportOnly && mode == WorkflowMode.Local) return false;
        return setting.AppliesTo(reader);
    }

    private void RefreshSettingAvailability()
    {
        foreach (var n in Nodes) foreach (var s in n.Settings) s.RefreshAvailability();
    }

    /// <summary>Opens or closes the Advanced section of a node.</summary>
    public void ToggleAdvanced(NodeViewModel node) => Editor.SetAdvancedOpen(node.Id, !node.AdvancedOpen);

    // ------------------------------------------------------------------ width

    /// <summary>The node whose left or right edge is under a canvas point (and not a socket), if any.</summary>
    public (NodeViewModel Node, EdgeSide Side)? EdgeAt(double x, double y, double grab = NodeLayout.EdgeGrab)
    {
        if (PortAt(x, y) is not null) return null;
        for (var i = Nodes.Count - 1; i >= 0; i--)
        {
            var n = Nodes[i];
            if (n.Collapsed) { if (n.Contains(x, y)) return null; continue; }       // collapsed nodes have no width to drag
            if (y < n.Y + 4 || y > n.Bottom - 4) continue;
            if (Math.Abs(x - n.Right) <= grab) return (n, EdgeSide.Right);
            if (Math.Abs(x - n.X) <= grab) return (n, EdgeSide.Left);
            if (n.Contains(x, y)) return null;      // the node in front owns this point
        }
        return null;
    }

    /// <summary>Starts a width change. The whole drag becomes one undo step.</summary>
    public void BeginResize() { EndMove(); _resizeScope ??= Editor.BeginGroup("Resize node"); }

    /// <summary>
    /// Sets the width while the edge is dragged. Dragging the right edge keeps the left edge in place; dragging the left edge
    /// keeps the right edge in place. Connections follow because sockets are placed from the width.
    /// </summary>
    public void ResizeTo(NodeViewModel node, EdgeSide side, double pointerX)
    {
        var right = node.Right;
        var left = node.X;
        double width;
        double? newX = null;
        if (side == EdgeSide.Right) width = NodeSizing.Clamp(pointerX - left);
        else
        {
            width = NodeSizing.Clamp(right - pointerX);
            newX = right - width;
        }
        BeginResize();
        Editor.ResizeNode(node.Id, width, newX);
    }

    public void EndResize() { _resizeScope?.Dispose(); _resizeScope = null; }

    /// <summary>Puts a node back to the standard width.</summary>
    public void ResetWidth(NodeViewModel node) => Editor.ResizeNode(node.Id, node.Definition?.PreferredWidth ?? NodeSizing.DefaultWidth);
}
