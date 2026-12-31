using System.Globalization;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;
using NodeEditor.Core.Nodes;

namespace NodeEditor.Presentation;

public enum GraphKind { Curve, Eq, Matrix }

/// <summary>The four curves of a Curves node and how they are drawn.</summary>
public sealed record CurveState(IReadOnlyList<(double X, double Y)> Master, IReadOnlyList<(double X, double Y)> Red, IReadOnlyList<(double X, double Y)> Green,
    IReadOnlyList<(double X, double Y)> Blue, bool Pchip, string Preset, bool Enabled, string Note)
{
    public IReadOnlyList<(double X, double Y)> Of(int channel) => channel switch { 1 => Red, 2 => Green, 3 => Blue, _ => Master };
}

/// <summary>One filter band as the frequency graph needs it.</summary>
public sealed record EqState(string Kind, double Frequency, double Width, string WidthType, double Gain, bool Enabled, string Note)
{
    public bool HasGain => EqMath.HasGain(Kind);
    public double Q => EqMath.QOf(Kind, WidthType, Width, Frequency);
}

/// <summary>A Channel Remix / Channel Map as a grid (null Matrix: the text is something a grid cannot show).</summary>
public sealed record MatrixState(ChannelMatrix? Matrix, bool IsMap, int KnownInputs, bool Enabled, string Note);

/// <summary>The graphs on nodes: tone curves, frequency bands, channel grids. Reading the settings, writing them back, the big editors' request.</summary>
public sealed partial class CanvasViewModel
{
    /// <summary>Which graph the node shows, from the filter it has selected; null for none.</summary>
    public GraphKind? GraphKindOf(NodeViewModel node)
    {
        var name = _catalog.Settings(node.Node).OptionalString("filter");
        if (name is null || FilterLibrary.Find(name) is not { } spec) return null;
        if (spec.Curve is not null) return GraphKind.Curve;
        if (spec.Eq is not null) return GraphKind.Eq;
        if (spec.Matrix is not null) return GraphKind.Matrix;
        return null;
    }

    private FilterSpec? GraphSpec(NodeViewModel node) =>
        _catalog.Settings(node.Node).OptionalString("filter") is { } n ? FilterLibrary.Find(n) : null;

    private bool Driven(NodeViewModel node, params string[] ids)
    {
        if (!Workflow.IncomingTo(node.Id).Any()) return false;
        var driven = Core.Values.ValueGraph.DrivenSettings(Workflow, _catalog, node.Node);
        return ids.Any(i => driven.Contains(i));
    }

    private void PutSetting(NodeViewModel node, string id, object value)
    {
        var kind = node.Definition!.Settings.FirstOrDefault(s => s.Id == id)?.Kind;
        object stored = kind switch
        {
            SettingKind.Integer => Convert.ToInt32(Math.Round(Convert.ToDouble(value, CultureInfo.InvariantCulture))),
            SettingKind.Number => Convert.ToDouble(value, CultureInfo.InvariantCulture),
            _ => value is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : value.ToString() ?? "",
        };
        Editor.SetSetting(node.Id, id, stored);
    }

    /// <summary>Groups one drag or one editor session into one undo step.</summary>
    public IDisposable BeginGraph(NodeViewModel node) => Editor.BeginGroup("Graph");

    /// <summary>Raised when a node's graph asks for its big editor.</summary>
    public event Action<NodeViewModel>? GraphEditorRequested;
    public void RequestGraphEditor(NodeViewModel node) => GraphEditorRequested?.Invoke(node);

    // ------------------------------------------------------------ curves

    public static readonly string[] CurveChannels = { "Master", "Red", "Green", "Blue" };

    public CurveState? CurveOf(NodeViewModel node)
    {
        if (GraphSpec(node) is not { Curve: { } c } spec) return null;
        string Id(string key) => FilterLibrary.SettingId(spec.Name, key);
        var reader = _catalog.Settings(node.Node);
        var preset = reader.OptionalString(Id(c.Preset)) ?? "none";
        var pchip = reader.OptionalString(Id(c.Interp)) == "pchip";
        var lists = new List<IReadOnlyList<(double X, double Y)>>();
        foreach (var key in new[] { c.Master, c.Red, c.Green, c.Blue })
        {
            var parsed = CurveMath.Parse(reader.OptionalString(Id(key)));
            if (parsed is null) return new CurveState(CurveMath.Straight, CurveMath.Straight, CurveMath.Straight, CurveMath.Straight, pchip, preset, false,
                "One of the curves is written in a way this graph cannot read. Fix its points as x/y pairs (for example 0/0 0.5/0.6 1/1) to use the graph.");
            lists.Add(parsed);
        }
        if (Driven(node, new[] { c.Master, c.Red, c.Green, c.Blue }.Select(Id).ToArray()))
            return new CurveState(lists[0], lists[1], lists[2], lists[3], pchip, preset, false, "A socket fills in one of the curves, so the graph only shows it.");
        var note = preset != "none" ? "A preset is chosen, so FFmpeg ignores your own points. Dragging switches the preset off." : "";
        return new CurveState(lists[0], lists[1], lists[2], lists[3], pchip, preset, true, note);
    }

    /// <summary>Writes one channel's points (0 master, 1 red, 2 green, 3 blue). A chosen preset is switched off, because FFmpeg would ignore the points otherwise.</summary>
    public void SetCurve(NodeViewModel node, int channel, IReadOnlyList<(double X, double Y)> points)
    {
        if (GraphSpec(node) is not { Curve: { } c } spec) return;
        string Id(string key) => FilterLibrary.SettingId(spec.Name, key);
        var key = channel switch { 1 => c.Red, 2 => c.Green, 3 => c.Blue, _ => c.Master };
        PutSetting(node, Id(key), CurveMath.Format(points));
        if ((_catalog.Settings(node.Node).OptionalString(Id(c.Preset)) ?? "none") != "none") PutSetting(node, Id(c.Preset), "none");
    }

    /// <summary>Natural spline (smooth, can overshoot) or pchip (never overshoots).</summary>
    public void SetCurveSmoothing(NodeViewModel node, bool gentle)
    {
        if (GraphSpec(node) is not { Curve: { } c } spec) return;
        PutSetting(node, FilterLibrary.SettingId(spec.Name, c.Interp), gentle ? "pchip" : "natural");
    }

    public void ResetCurves(NodeViewModel node, bool group = true)
    {
        if (GraphSpec(node) is not { Curve: { } c } spec) return;
        using var _ = group ? Editor.BeginGroup("Reset curves") : null;
        foreach (var key in new[] { c.Master, c.Red, c.Green, c.Blue }) PutSetting(node, FilterLibrary.SettingId(spec.Name, key), "");
        PutSetting(node, FilterLibrary.SettingId(spec.Name, c.Preset), "none");
    }

    // ------------------------------------------------------------ frequency bands

    public EqState? EqOf(NodeViewModel node)
    {
        if (GraphSpec(node) is not { Eq: { } e } spec) return null;
        string Id(string key) => FilterLibrary.SettingId(spec.Name, key);
        var reader = _catalog.Settings(node.Node);
        double Num(string key, double fallback) => key.Length == 0 ? 0 : reader.OptionalDouble(Id(key)) ?? (spec.Options.FirstOrDefault(o => o.Key == key)?.Default is { } d ? Convert.ToDouble(d, CultureInfo.InvariantCulture) : fallback);
        var freq = Num(e.Frequency, 1000); var width = Num(e.Width, 1); var gain = Num(e.Gain, 0);
        var widthType = reader.OptionalString(Id(e.WidthType)) ?? "q";
        var ids = new[] { e.Frequency, e.Width, e.Gain }.Where(k => k.Length > 0).Select(Id).ToArray();
        if (Driven(node, ids)) return new EqState(e.Kind, freq, width, widthType, gain, false, "A socket fills in one of the numbers, so the graph only shows it.");
        return new EqState(e.Kind, freq, width, widthType, gain, true, "");
    }

    /// <summary>Writes the band. Frequency and gain are in Hz and dB; <paramref name="q"/> becomes a width in the node's own unit.</summary>
    public void SetEq(NodeViewModel node, double? frequency = null, double? gain = null, double? q = null)
    {
        if (GraphSpec(node) is not { Eq: { } e } spec || EqOf(node) is not { } now) return;
        string Id(string key) => FilterLibrary.SettingId(spec.Name, key);
        var f = Math.Clamp(frequency ?? now.Frequency, EqMath.MinHz, EqMath.MaxHz);
        PutSetting(node, Id(e.Frequency), Math.Round(f, f < 100 ? 1 : 0));
        if (gain is { } g && e.Gain.Length > 0) PutSetting(node, Id(e.Gain), Math.Round(Math.Clamp(g, -EqMath.GainRange, EqMath.GainRange), 1));
        if (q is { } qq || frequency is not null && now.WidthType is "h" or "k" or "o")
        {
            var wantQ = q ?? now.Q;
            var w = EqMath.WidthOf(e.Kind, now.WidthType, Math.Clamp(wantQ, 0.1, 30), f);
            PutSetting(node, Id(e.Width), Math.Round(w, w < 10 ? 3 : 1));
        }
    }

    // ------------------------------------------------------------ channel grid

    public MatrixState? MatrixOf(NodeViewModel node)
    {
        if (GraphSpec(node) is not { Matrix: { } m } spec) return null;
        string Id(string key) => FilterLibrary.SettingId(spec.Name, key);
        var reader = _catalog.Settings(node.Node);
        var known = InputFormat(node)?.Channels ?? 0;
        var isMap = m.Kind == "map";
        if (Driven(node, new[] { m.Text, m.Layout }.Where(k => k.Length > 0).Select(Id).ToArray()))
            return new MatrixState(null, isMap, known, false, "A socket fills in the text, so the grid cannot edit it.");
        var text = reader.OptionalString(Id(m.Text));
        var parsed = isMap ? ChannelMatrix.ParseMap(text, m.Layout.Length > 0 ? reader.OptionalString(Id(m.Layout)) : null, known)
                           : ChannelMatrix.ParsePan(text, known);
        return parsed is null
            ? new MatrixState(null, isMap, known, false, isMap ? "The map uses channel names. Type channel numbers (like 1|0) to use the grid." : "These formulas are more than a grid can show. Write them like c0=0.5*c0+0.5*c1 to use the grid.")
            : new MatrixState(parsed, isMap, known, true, "");
    }

    public void SetMatrix(NodeViewModel node, ChannelMatrix matrix)
    {
        if (GraphSpec(node) is not { Matrix: { } m } spec) return;
        string Id(string key) => FilterLibrary.SettingId(spec.Name, key);
        if (matrix.IsMap)
        {
            PutSetting(node, Id(m.Text), matrix.FormatMap());
            if (m.Layout.Length > 0) PutSetting(node, Id(m.Layout), matrix.Layout);
        }
        else PutSetting(node, Id(m.Text), matrix.FormatPan());
    }
}
