using System.Text.Json;

namespace NodeEditor.Core.Graph;

/// <summary>
/// Where the workflow is meant to run. The two modes share one graph model; they differ only in
/// validation, authoring guidance and execution policy. Switching never removes anything.
/// </summary>
public enum WorkflowMode
{
    /// <summary>Runs on this machine: the installed FFmpeg and the real input files are inspected.</summary>
    Local,
    /// <summary>Generates commands for another or unknown machine: local capabilities are not assumed.</summary>
    Export,
}

/// <summary>Mode plus the assumptions the author makes about the machine that will run the commands.</summary>
public sealed class TargetProfile
{
    public WorkflowMode Mode { get; set; } = WorkflowMode.Local;

    /// <summary>FFmpeg version the author expects on the target machine, e.g. "6.1". Informational.</summary>
    public string? AssumedFfmpegVersion { get; set; }

    /// <summary>
    /// Encoders the author knows the target has. Null means "unknown": nothing is assumed either way.
    /// When set, using an encoder that is not listed produces a warning (never a silent change).
    /// </summary>
    public List<string>? AssumedEncoders { get; set; }

    public TargetProfile Clone() => new()
    {
        Mode = Mode,
        AssumedFfmpegVersion = AssumedFfmpegVersion,
        AssumedEncoders = AssumedEncoders is null ? null : new List<string>(AssumedEncoders),
    };
}

/// <summary>One node in the graph. Holds only data: its type id, settings and where it sits on the canvas.</summary>
/// <summary>How wide a node may be. The standard width is what every node had before widths could be changed.</summary>
public static class NodeSizing
{
    public const double DefaultWidth = 220;
    public const double MinWidth = 170;
    public const double MaxWidth = 640;

    public static double Clamp(double width) => double.IsNaN(width) ? DefaultWidth : Math.Clamp(width, MinWidth, MaxWidth);

    /// <summary>The width to store: null when it is the standard width, so untouched nodes save exactly what they always did.</summary>
    public static double? ToStored(double width) => Math.Abs(Clamp(width) - DefaultWidth) < 0.5 ? null : Math.Round(Clamp(width), 1);
}

public sealed class NodeInstance
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string TypeId { get; init; } = "";
    public string? Label { get; set; }

    // Layout is persisted with the document but has no meaning for validation or compilation.
    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>A width the user chose, or null for the standard width. Layout only; never read by validation or compilation.</summary>
    public double? Width { get; set; }

    /// <summary>Whether the node's "Advanced" section is open in the editor. Layout only.</summary>
    public bool AdvancedOpen { get; set; }

    /// <summary>Collapsed nodes show only their title and the sockets that have a connection. Layout only.</summary>
    public bool Collapsed { get; set; }

    /// <summary>
    /// A muted node is passed over (Blender's M): what goes into it comes out unchanged on the output of the same type, and its own
    /// settings are not checked. A muted output node writes nothing.
    /// </summary>
    public bool Muted { get; set; }

    /// <summary>The node's body colour as "#RRGGBB", or null for the standard one. The header keeps its own colour. Layout only.</summary>
    public string? Color { get; set; }

    /// <summary>Names the user gave to sockets, by socket id; a socket not listed keeps its own name. Layout only.</summary>
    public Dictionary<string, string> PortNames { get; init; } = new();

    /// <summary>Setting values keyed by setting id. Values are normalised: string, long, double, bool or null.</summary>
    public Dictionary<string, object?> Settings { get; init; } = new();

    public NodeInstance CloneWithNewId() => new()
    {
        TypeId = TypeId,
        Label = Label,
        X = X,
        Y = Y,
        Width = Width,
        AdvancedOpen = AdvancedOpen,
        Collapsed = Collapsed,
        Muted = Muted,
        Color = Color,
        PortNames = new Dictionary<string, string>(PortNames),
        Settings = new Dictionary<string, object?>(Settings),
    };
}

/// <summary>A point a connection line is routed through (a reroute point). Purely visual: it never changes what the graph means.</summary>
public readonly record struct Waypoint(double X, double Y);

/// <summary>
/// A titled, coloured rectangle drawn behind nodes to group them. A frame that has member nodes is always the bounding box of
/// its members (plus padding), so it grows and shrinks as they move; a frame with no members is a plain rectangle that can be
/// resized by hand. Moving a frame moves its members.
/// </summary>
public sealed class FrameBox
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; set; } = "Group";
    /// <summary>A colour name from <see cref="FrameColors"/>.</summary>
    public string Color { get; set; } = "blue";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 400;
    public double Height { get; set; } = 240;

    /// <summary>The nodes this frame wraps. Empty means a manual rectangle.</summary>
    public List<Guid> Members { get; init; } = new();

    public FrameBox Clone() => new() { Id = Guid.NewGuid(), Title = Title, Color = Color, X = X, Y = Y, Width = Width, Height = Height, Members = new List<Guid>(Members) };
    public bool ContainsPoint(double x, double y) => x >= X && x <= X + Width && y >= Y && y <= Y + Height;
}

/// <summary>The colours a node body or a group can have: any "#RRGGBB" from the colour chart.</summary>
public static class NodeColors
{
    /// <summary>The colour written as "#RRGGBB" (upper case), or null when the text is not a colour of that form ("#RGB" is accepted too).</summary>
    public static string? Normalize(string? text)
    {
        if (text is null) return null;
        var t = text.Trim();
        if (t.Length == 4 && t[0] == '#') t = "#" + string.Concat(t.Skip(1).Select(c => new string(c, 2)));
        if (t.Length != 7 || t[0] != '#') return null;
        for (var i = 1; i < 7; i++) if (!Uri.IsHexDigit(t[i])) return null;
        return t.ToUpperInvariant();
    }
}

public static class FrameColors
{
    public static readonly IReadOnlyList<string> Names = new[] { "blue", "green", "orange", "purple", "red", "gray" };
    /// <summary>The colour of a group as "#RRGGBB": a named colour, or the one the colour chart made.</summary>
    public static string Hex(string? name) => name switch
    {
        "green" => "#4FD18B", "orange" => "#FF9F43", "purple" => "#B28DFF", "red" => "#E5484D", "gray" => "#9AA5B1", "blue" => "#4DA3FF",
        _ => NodeColors.Normalize(name) ?? "#4DA3FF",
    };

    /// <summary>A known colour name, or any "#RRGGBB" the colour chart made; anything else becomes blue.</summary>
    public static string Normalize(string? name) =>
        Names.Contains(name ?? "") ? name! : NodeColors.Normalize(name) ?? "blue";
}

public sealed class Connection
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid FromNode { get; init; }
    public string FromPort { get; init; } = "";
    public Guid ToNode { get; init; }
    public string ToPort { get; init; } = "";

    /// <summary>Creation order. Inputs that accept several connections consume them in this order.</summary>
    public int Order { get; init; }

    /// <summary>Reroute points, in order from the output end to the input end.</summary>
    public List<Waypoint> Waypoints { get; init; } = new();
}

/// <summary>
/// The workflow graph: nodes, connections and the target profile. It knows nothing about the UI,
/// about FFmpeg command syntax, or about what any node type means.
/// </summary>
public sealed class Workflow
{
    private readonly List<NodeInstance> _nodes = new();
    private readonly List<Connection> _connections = new();
    private readonly List<FrameBox> _frames = new();
    private int _nextOrder;

    public string Name { get; set; } = "Untitled workflow";
    public TargetProfile Target { get; set; } = new();

    public IReadOnlyList<NodeInstance> Nodes => _nodes;
    public IReadOnlyList<Connection> Connections => _connections;
    public IReadOnlyList<FrameBox> Frames => _frames;

    public FrameBox? FindFrame(Guid id) => _frames.FirstOrDefault(f => f.Id == id);
    public FrameBox AddFrame(FrameBox frame) { _frames.Add(frame); return frame; }
    public bool RemoveFrame(Guid id) => _frames.RemoveAll(f => f.Id == id) > 0;
    internal void InsertFrameAt(int index, FrameBox frame) => _frames.Insert(Math.Clamp(index, 0, _frames.Count), frame);
    public int IndexOfFrame(Guid id) => _frames.FindIndex(f => f.Id == id);

    /// <summary>Incremented on every structural or setting change made through the editor.</summary>
    public long Revision { get; internal set; }

    public NodeInstance? FindNode(Guid id) => _nodes.FirstOrDefault(n => n.Id == id);
    public Connection? FindConnection(Guid id) => _connections.FirstOrDefault(c => c.Id == id);

    public IEnumerable<Connection> IncomingTo(Guid node) => _connections.Where(c => c.ToNode == node);
    public IEnumerable<Connection> IncomingTo(Guid node, string port) =>
        _connections.Where(c => c.ToNode == node && c.ToPort == port).OrderBy(c => c.Order);
    public IEnumerable<Connection> OutgoingFrom(Guid node) => _connections.Where(c => c.FromNode == node);

    public NodeInstance AddNode(NodeInstance node)
    {
        if (_nodes.Any(n => n.Id == node.Id)) throw new InvalidOperationException("A node with this id already exists.");
        _nodes.Add(node);
        return node;
    }

    public bool RemoveNode(Guid id) => _nodes.RemoveAll(n => n.Id == id) > 0;

    /// <summary>Gives a node a different type but keeps everything else: id (so connections and frames still point at it), place, size, label, settings.</summary>
    public bool ReplaceNodeType(Guid id, string newTypeId, Action<NodeInstance>? adjust = null)
    {
        var index = _nodes.FindIndex(n => n.Id == id);
        if (index < 0) return false;
        var old = _nodes[index];
        var copy = new NodeInstance
        {
            Id = old.Id, TypeId = newTypeId, Label = old.Label, X = old.X, Y = old.Y, Width = old.Width, AdvancedOpen = old.AdvancedOpen,
            Collapsed = old.Collapsed, Muted = old.Muted, Color = old.Color, PortNames = new Dictionary<string, string>(old.PortNames),
            Settings = new Dictionary<string, object?>(old.Settings),
        };
        adjust?.Invoke(copy);
        _nodes[index] = copy;
        return true;
    }

    internal void InsertNodeAt(int index, NodeInstance node) =>
        _nodes.Insert(Math.Clamp(index, 0, _nodes.Count), node);

    public int IndexOfNode(Guid id) => _nodes.FindIndex(n => n.Id == id);

    public Connection AddConnection(Guid fromNode, string fromPort, Guid toNode, string toPort, Guid? id = null, int? order = null)
    {
        var c = new Connection
        {
            Id = id ?? Guid.NewGuid(),
            FromNode = fromNode,
            FromPort = fromPort,
            ToNode = toNode,
            ToPort = toPort,
            Order = order ?? _nextOrder,
        };
        _nextOrder = Math.Max(_nextOrder, c.Order) + 1;
        _connections.Add(c);
        return c;
    }

    internal void AddExistingConnection(Connection c)
    {
        _connections.Add(c);
        _nextOrder = Math.Max(_nextOrder, c.Order + 1);
    }

    public bool RemoveConnection(Guid id) => _connections.RemoveAll(c => c.Id == id) > 0;

    /// <summary>True when connecting <paramref name="from"/> to <paramref name="to"/> would create a cycle.</summary>
    public bool WouldCreateCycle(Guid from, Guid to)
    {
        if (from == to) return true;
        var seen = new HashSet<Guid>();
        var stack = new Stack<Guid>();
        stack.Push(to);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current == from) return true;
            if (!seen.Add(current)) continue;
            foreach (var c in OutgoingFrom(current)) stack.Push(c.ToNode);
        }
        return false;
    }
}

/// <summary>Normalises setting values so a graph behaves the same whether built in code or loaded from JSON.</summary>
public static class SettingValue
{
    public static object? Normalize(object? value) => value switch
    {
        null => null,
        string or bool or long or double => value,
        int i => (long)i,
        short s => (long)s,
        float f => (double)f,
        decimal d => (double)d,
        JsonElement el => FromJson(el),
        _ => value.ToString(),
    };

    private static object? FromJson(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => el.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        // Both branches must be boxed explicitly: a bare `cond ? long : double` has type double and would turn every integer into a float.
        JsonValueKind.Number => el.TryGetInt64(out var l) ? (object)l : el.GetDouble(),
        _ => el.GetRawText(),
    };
}
