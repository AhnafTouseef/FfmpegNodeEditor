using System.Globalization;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;

namespace NodeEditor.Presentation;

/// <summary>The four settings that hold a node's rectangle and what the rectangle means (see <see cref="RegionDef"/>).</summary>
public sealed record RegionIds(string Kind, string X, string Y, string Width, string Height)
{
    public IEnumerable<string> All => new[] { X, Y, Width, Height };
}

/// <summary>
/// A node's rectangle as the picker needs it: where it is on the picture of what is plugged in (the picture's own pixels), whether it can be
/// dragged, and a sentence for when it cannot. For <c>pad</c> the rectangle is the canvas around the picture, so it can start left of or above 0.
/// </summary>
public sealed record RegionState(
    string Kind, int? InputWidth, int? InputHeight, double X, double Y, double Width, double Height,
    bool Enabled, bool HasFormula, string Note)
{
    public bool InputKnown => InputWidth is > 0 && InputHeight is > 0;
}

/// <summary>The picture and its rectangle on the node: reading the four numbers (formulas included), writing them back, the big editor's request.</summary>
public sealed partial class CanvasViewModel
{
    /// <summary>Which settings hold the node's rectangle: from the node itself (Crop) or from the filter it has selected (Delogo, Drawbox, Pad).</summary>
    public RegionIds? RegionIdsOf(NodeViewModel node)
    {
        if (node.Definition is not NodeDef def) return null;
        if (def.Region is { } r) return new RegionIds(r.Kind, r.X, r.Y, r.Width, r.Height);
        var name = _catalog.Settings(node.Node).OptionalString("filter");
        if (name is null || FilterLibrary.Find(name) is not { Region: { } fr } spec) return null;
        string Id(string key) => FilterLibrary.SettingId(spec.Name, key);
        return new RegionIds(fr.Kind, Id(fr.X), Id(fr.Y), Id(fr.Width), Id(fr.Height));
    }

    /// <summary>The rectangle of a node that shows a picker, or null.</summary>
    public RegionState? RegionOf(NodeViewModel node)
    {
        if (RegionIdsOf(node) is not { } ids) return null;
        var reader = _catalog.Settings(node.Node);
        var format = InputFormat(node);
        var (iw, ih) = (format?.Width, format?.Height);
        if (iw is not > 0 || ih is not > 0)
            return new RegionState(ids.Kind, null, null, 0, 0, 0, 0, false, false, Mode == WorkflowMode.Local
                ? "Connect a video to pick on its picture."
                : "The picture size is not known in Developer mode. Type the numbers below.");

        var driven = Workflow.IncomingTo(node.Id).Any() ? Core.Values.ValueGraph.DrivenSettings(Workflow, _catalog, node.Node) : null;
        if (ids.All.Any(i => driven?.Contains(i) == true))
            return new RegionState(ids.Kind, iw, ih, 0, 0, 0, 0, false, false, "A socket fills in one of the numbers, so the picture only shows it.");

        var formula = false;
        double? Read(string id, double fallback)
        {
            var text = reader.OptionalString(id);
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            if (!RegionExpr.IsPlainNumber(text)) formula = true;
            return RegionExpr.TryEval(text, iw.Value, ih.Value);
        }
        var x = Read(ids.X, 0); var y = Read(ids.Y, 0);
        var w = Read(ids.Width, ids.Kind == "pad" ? iw.Value : 0); var h = Read(ids.Height, ids.Kind == "pad" ? ih.Value : 0);
        if (x is null || y is null || w is null || h is null)
            return new RegionState(ids.Kind, iw, ih, 0, 0, 0, 0, false, true, "One of the numbers is a formula this picker does not know. Type plain numbers to use the picture.");
        if (ids.Kind == "pad") (x, y) = (-x, -y);
        else
        {
            // shown inside the picture, as FFmpeg would use it (a Crop left at 1280x720 on a smaller picture)
            w = Math.Clamp(w.Value, 0, iw.Value); h = Math.Clamp(h.Value, 0, ih.Value);
            x = Math.Clamp(x.Value, 0, iw.Value - w.Value); y = Math.Clamp(y.Value, 0, ih.Value - h.Value);
        }
        return new RegionState(ids.Kind, iw, ih, x.Value, y.Value, w.Value, h.Value, true, formula,
            formula ? "A number here is a formula; dragging replaces it with plain numbers." : "");
    }

    /// <summary>The text of the node's colour setting (Drawbox), so the picker can draw the box in it; null when the node has none.</summary>
    public string? RegionColorText(NodeViewModel node)
    {
        var name = _catalog.Settings(node.Node).OptionalString("filter");
        return name is null || FilterLibrary.Find(name) is not { } spec ? null : _catalog.Settings(node.Node).OptionalString(FilterLibrary.SettingId(spec.Name, "color"));
    }

    /// <summary>Raised when a node's picture asks for the big editor (its expand icon or a double-click).</summary>
    public event Action<NodeViewModel>? RegionEditorRequested;

    public void RequestRegionEditor(NodeViewModel node) => RegionEditorRequested?.Invoke(node);

    /// <summary>Groups everything done in one drag or one editor session into one undo step.</summary>
    public IDisposable BeginRegion(NodeViewModel node) => Editor.BeginGroup("Picture rectangle");

    /// <summary>
    /// Writes a rectangle (in the picture's own pixels) into the node's four settings as whole numbers, keeping it inside what the node allows:
    /// inside the picture for crop, cover and box (and at least 2 pixels, even numbers where FFmpeg needs them), around the picture for pad.
    /// Returns the rectangle that was actually stored.
    /// </summary>
    public (double X, double Y, double W, double H)? SetRegion(NodeViewModel node, double x, double y, double w, double h, int? inputWidth = null, int? inputHeight = null)
    {
        if (RegionIdsOf(node) is not { } ids) return null;
        if (inputWidth is not > 0 || inputHeight is not > 0)
        {
            if (InputFormat(node) is not { Width: > 0, Height: > 0 } f) return null;
            (inputWidth, inputHeight) = (f.Width, f.Height);
        }
        var iw = inputWidth.Value; var ih = inputHeight.Value;
        int Round(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);
        int rx, ry, rw, rh;
        if (ids.Kind == "pad")
        {
            rx = Round(Math.Min(0, x)); ry = Round(Math.Min(0, y));                       // the canvas always holds the whole picture
            rw = Math.Max(iw - rx, Round(w)); rh = Math.Max(ih - ry, Round(h));
            rw += rw % 2; rh += rh % 2;                                                    // yuv420 wants an even canvas
        }
        else
        {
            rw = Math.Clamp(Round(w), 2, iw); rh = Math.Clamp(Round(h), 2, ih);
            rx = Math.Clamp(Round(x), 0, iw - rw); ry = Math.Clamp(Round(y), 0, ih - rh);
            if (ids.Kind == "crop") { rw -= rw % 2; rh -= rh % 2; rx -= rx % 2; ry -= ry % 2; }
        }
        void Put(string id, int v)
        {
            var integer = node.Definition!.Settings.FirstOrDefault(s => s.Id == id)?.Kind == SettingKind.Integer;
            Editor.SetSetting(node.Id, id, integer ? v : v.ToString(CultureInfo.InvariantCulture));
        }
        if (ids.Kind == "pad") { Put(ids.Width, rw); Put(ids.Height, rh); Put(ids.X, -rx); Put(ids.Y, -ry); }
        else { Put(ids.X, rx); Put(ids.Y, ry); Put(ids.Width, rw); Put(ids.Height, rh); }
        return (rx, ry, rw, rh);
    }
}
