using System.Globalization;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;

namespace NodeEditor.Presentation;

/// <summary>What a ramp slider shows: where the two markers are (0 to 1 along the bar) and the words under it.</summary>
public sealed record RampState(string Mode, double Start, double End, double? Length, bool Enabled, string StartText, string EndText, string Summary, bool StartLocked = false, bool EndLocked = false)
{
    /// <summary>True when at least one marker can be dragged (a marker fed by a socket follows that value and cannot).</summary>
    public bool CanDrag => Enabled && !(StartLocked && EndLocked);
}

/// <summary>The ramp slider of the Trim nodes: reading the range from the node's settings and writing it back.</summary>
public sealed partial class CanvasViewModel
{
    private static readonly Lazy<CompilerRegistry> LengthRegistry = new(() => StandardCompilers.RegisterAll(new CompilerRegistry()));

    /// <summary>
    /// What is known (size, frame rate, length, sample rate, channels) about the thing plugged into the node's first connected input, as the
    /// graph would produce it at that point, after every node upstream has had its say. Null when nothing is plugged in or it cannot be told yet.
    /// </summary>
    public ClipFormat? InputFormat(NodeViewModel node)
    {
        if (node.Definition is null) return null;
        var link = Workflow.IncomingTo(node.Id).FirstOrDefault(c => node.Definition.GetInputs(_catalog.Settings(node.Node)).Any(p => p.Id == c.ToPort && !p.IsValue));
        if (link is null) return null;
        try
        {
            var scope = WorkflowValidator.UpstreamOf(Workflow, new[] { link.FromNode });
            var session = new CompileSession(Workflow, _catalog, LengthRegistry.Value, _media) { Scope = scope };
            var outputs = session.Evaluate(link.FromNode);
            if (!outputs.TryGetValue(link.FromPort, out var value)) return null;
            return value switch { ClipValue c => c.Format, DecodedValue d => d.Format, _ => null };
        }
        catch { return null; }
    }

    /// <summary>How long (seconds) the thing plugged into the node's first connected input is, when that is known (Studio mode with the file inspected).</summary>
    public double? InputLength(NodeViewModel node) => InputFormat(node)?.Duration is > 0 and var length ? length : null;

    /// <summary>The ids of the ramp's settings that arrive through a socket right now, and so cannot be dragged.</summary>
    private (bool Start, bool End) LockedMarkers(NodeViewModel node, RampDef ramp, string mode)
    {
        if (Workflow.IncomingTo(node.Id).Any() is false) return (false, false);
        var driven = Core.Values.ValueGraph.DrivenSettings(Workflow, _catalog, node.Node);
        return mode == "normalized"
            ? (driven.Contains(ramp.FractionStart), driven.Contains(ramp.FractionEnd))
            : (driven.Contains(ramp.TimeStart), driven.Contains(ramp.TimeEnd) || (ramp.TimeDuration is { } d && driven.Contains(d)));
    }

    /// <summary>The ramp of a node (its two markers and what to write under them), or null when the node has no ramp in its current mode. Values that arrive through a socket are used, so the markers follow them.</summary>
    public RampState? RampOf(NodeViewModel node)
    {
        if (node.Definition is not NodeDef { Ramp: { } ramp } || node.RampMode is not { } mode) return null;
        var reader = SettingsOf(node.Node);          // with whatever the sockets bring in
        var (lockStart, lockEnd) = LockedMarkers(node, ramp, mode);
        if (mode == "normalized")
        {
            var a = Math.Clamp(reader.OptionalDouble(ramp.FractionStart) ?? 0, 0, 1);
            var b = Math.Clamp(reader.OptionalDouble(ramp.FractionEnd) ?? 1, 0, 1);
            var len = InputLength(node);
            string At(double f) => len is { } l ? $"{f:0.###}  ({Clock(f * l)})" : $"{f:0.###}";
            var kept = len is { } l2 ? $"keeps {Clock((b - a) * l2)}" : $"keeps {(b - a) * 100:0.#}%";
            return new RampState(mode, a, Math.Max(a, b), len, true, At(a), At(b), kept, lockStart, lockEnd);
        }
        var length = InputLength(node);
        double Parse(string id, double fallback) => TimeSpec.TryParseSeconds(reader.OptionalString(id), out var s) ? s : fallback;
        var start = Parse(ramp.TimeStart, 0);
        double? end = TimeSpec.TryParseSeconds(reader.OptionalString(ramp.TimeEnd), out var e) ? e : null;
        if (end is null && ramp.TimeDuration is { } dur && TimeSpec.TryParseSeconds(reader.OptionalString(dur), out var d)) end = start + d;
        if (length is not { } total)
            return new RampState(mode, 0, 1, null, false, Clock(start), end is { } e1 ? Clock(e1) : "end", "length not known: type the times, or use Normalized", lockStart, lockEnd);
        var to = Math.Min(end ?? total, total);
        return new RampState(mode, Math.Clamp(start / total, 0, 1), Math.Clamp(to / total, 0, 1), total, true, Clock(start), Clock(to), $"keeps {Clock(Math.Max(0, to - start))} of {Clock(total)}", lockStart, lockEnd);
    }

    /// <summary>Sets the kept range from the two marker positions (0 to 1 along the bar). Call inside <see cref="BeginRamp"/> while dragging so the whole drag is one undo step.</summary>
    public void SetRamp(NodeViewModel node, double start01, double end01)
    {
        if (node.Definition is not NodeDef { Ramp: { } ramp } || node.RampMode is not { } mode) return;
        start01 = Math.Clamp(start01, 0, 1); end01 = Math.Clamp(end01, start01, 1);
        var (lockStart, lockEnd) = LockedMarkers(node, ramp, mode);       // a marker fed by a socket is never written over
        if (mode == "normalized")
        {
            if (!lockStart) Editor.SetSetting(node.Id, ramp.FractionStart, Math.Round(start01, 4));
            if (!lockEnd) Editor.SetSetting(node.Id, ramp.FractionEnd, Math.Round(end01, 4));
            return;
        }
        if (InputLength(node) is not { } length) return;
        string Seconds(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);
        if (!lockStart) Editor.SetSetting(node.Id, ramp.TimeStart, start01 <= 0.0005 ? "0" : Seconds(start01 * length));
        if (lockEnd) return;
        Editor.SetSetting(node.Id, ramp.TimeEnd, end01 >= 0.9995 ? null : Seconds(end01 * length));
        if (ramp.TimeDuration is { } dur) Editor.SetSetting(node.Id, dur, null);     // an end and a duration would disagree
    }

    /// <summary>Raised when a Trim node's ramp asks for the big editor (its expand icon or a double-click); the window opens it.</summary>
    public event Action<NodeViewModel>? RampEditorRequested;

    public void RequestRampEditor(NodeViewModel node) => RampEditorRequested?.Invoke(node);

    public IDisposable BeginRamp(NodeViewModel node) => Editor.BeginGroup("Trim range");

    /// <summary>Minutes and seconds, such as 1:05.3 (or 1:02:05 for long things).</summary>
    public static string Clock(double seconds)
    {
        seconds = Math.Max(0, seconds);
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds + t.Milliseconds / 1000.0:00.0}";
    }
}
