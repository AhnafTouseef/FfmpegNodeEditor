using NodeEditor.Media;
using System.Collections.ObjectModel;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;

namespace NodeEditor.Presentation;

public enum PortDragState { None, Source, Compatible, Incompatible }

public sealed class PortViewModel : ObservableObject
{
    private PortDragState _dragState;
    private bool _isConnected;
    private double _x, _y;

    public PortViewModel(NodeViewModel owner, PortDefinition definition, int index, bool isInput)
    {
        Owner = owner; Definition = definition; Index = index; IsInput = isInput;
    }

    public NodeViewModel Owner { get; }
    public PortDefinition Definition { get; }

    /// <summary>
    /// The dynamic add socket (DAS): a dashed, dark-grey socket under the last real one. A noodle connected to it makes a real socket there
    /// (and a new DAS appears below). It is not a real socket: it has no id in the workflow and is never listed, validated or compiled.
    /// </summary>
    public bool IsDynamicAdd { get; init; }

    /// <summary>On a DAS output (Developer mode): the stream family a new socket will belong to.</summary>
    public string? DasFamily { get; init; }

    public int Index { get; }
    public bool IsInput { get; }

    public string Id => Definition.Id;
    /// <summary>What the socket is called: the name the user gave it, or its own.</summary>
    public string Name => !IsDynamicAdd && Owner.Node.PortNames.TryGetValue(Definition.Id, out var custom) && custom.Length > 0 ? custom : Definition.DisplayName;
    /// <summary>True when the user renamed this socket.</summary>
    public bool IsRenamed => Name != Definition.DisplayName;
    public SocketType Type => Definition.Type;
    public string TypeName => Definition.Type.DisplayName;
    public bool IsOptional => Definition.Optional;
    public bool AllowsMultiple => Definition.AllowMultiple;

    /// <summary>Colour family for the socket: clip, video, audio, subtitle, data, attachment, chapters, metadata.</summary>
    public string Category => Type.Form switch
    {
        DataForm.Clip => "clip",
        DataForm.Chapters => "chapters",
        DataForm.Metadata => "metadata",
        DataForm.Any => "any",
        _ => Type.Media.Noun(),
    };

    /// <summary>Colour, shape, cardinality, name and description, from the shared socket definitions.</summary>
    public SocketAppearance Appearance => Type.Appearance;

    /// <summary>Hover text: what this socket is for, then what kind of data it carries.</summary>
    public string Tooltip { get; internal set; } = "";

    public double X { get => _x; internal set => Set(ref _x, value); }
    public double Y { get => _y; internal set => Set(ref _y, value); }

    public bool IsConnected { get => _isConnected; internal set => Set(ref _isConnected, value); }

    /// <summary>
    /// The socket of a text / number field (see <see cref="NodeEditor.Core.Nodes.SettingDefinition.Socket"/>). On an open node it sits on the
    /// left edge of its own field's row instead of in the socket rows at the top, so the two read as one control.
    /// </summary>
    public bool IsFieldSocket => IsInput && Definition.IsValue && Definition.SettingId is not null;

    /// <summary>A field socket whose field is folded away (in a closed Advanced section) and which has nothing connected: not drawn.</summary>
    internal bool FieldHidden { get; set; }

    /// <summary>False for an unconnected socket of a collapsed node, or of a folded-away field: it is not drawn and cannot be grabbed or dropped on.</summary>
    public bool IsShown => (!Owner.Collapsed || IsConnected) && !FieldHidden;

    /// <summary>The row this socket sits in. The same as <see cref="Index"/>, except on a collapsed node, which lists only connected sockets.</summary>
    public int DisplayIndex { get; internal set; }

    public PortDragState DragState { get => _dragState; internal set => Set(ref _dragState, value); }
}

public sealed class NodeViewModel : ObservableObject
{
    private bool _isSelected;
    private string _title = "";
    private double _x, _y;
    private Severity? _severity;
    private IReadOnlyList<Diagnostic> _diagnostics = Array.Empty<Diagnostic>();

    internal NodeViewModel(NodeInstance node, NodeDefinition? definition)
    {
        Node = node; Definition = definition;
    }

    public NodeInstance Node { get; }
    public NodeDefinition? Definition { get; }
    public Guid Id => Node.Id;

    /// <summary>True when this version has no definition for the node type (a file from a newer version, say). It is kept and shown, not hidden.</summary>
    public bool IsUnknown => Definition is null;

    public string TypeId => Node.TypeId;
    /// <summary>The body colour the user chose ("#RRGGBB"), or null for the standard one. The header keeps its own colour.</summary>
    public string? BodyColor => Node.Color;
    public string Category => Definition?.Category.Display() ?? "Unknown";
    public string Title { get => _title; internal set => Set(ref _title, value); }
    public string TypeName => Definition?.DisplayName ?? Node.TypeId;
    public string Quick { get; internal set; } = "";

    public double X { get => _x; internal set { if (Set(ref _x, value)) Raise(nameof(Right)); } }
    public double Y { get => _y; internal set { if (Set(ref _y, value)) Raise(nameof(Bottom)); } }
    /// <summary>The width the user gave the node, or the standard width.</summary>
    public double StoredWidth => Node.Width is { } w ? NodeSizing.Clamp(w) : NodeSizing.Clamp(Definition?.PreferredWidth ?? NodeSizing.DefaultWidth);
    public double Width => Collapsed ? Math.Min(StoredWidth, NodeLayout.CollapsedWidth) : StoredWidth;

    /// <summary>Collapsed: only the title and the connected sockets are shown.</summary>
    public bool Collapsed => Node.Collapsed;

    /// <summary>Muted (Blender's M): the node is passed over, so what goes in comes out unchanged.</summary>
    public bool IsMuted => Node.Muted;

    /// <summary>The rows the sockets use: all of them, or only the connected ones when collapsed.</summary>
    public int PortRows => Collapsed
        ? Math.Max(Inputs.Count(p => p.IsConnected), Outputs.Count(p => p.IsConnected))
        : Math.Max(Inputs.Count(p => !p.IsFieldSocket), Outputs.Count);   // field sockets live on their fields' rows

    public double Height => Collapsed ? NodeLayout.CollapsedHeightFor(PortRows) : NodeLayout.HeightFor(PortRows, BodyHeight);

    /// <summary>Every visible setting, in definition order. The inspector shows this same list, so both always agree.</summary>
    public ObservableCollection<SettingViewModel> Settings { get; } = new();
    public IReadOnlyList<SettingViewModel> PrimarySettings { get; private set; } = Array.Empty<SettingViewModel>();
    public IReadOnlyList<SettingViewModel> AdvancedSettings { get; private set; } = Array.Empty<SettingViewModel>();
    public bool AdvancedOpen => Node.AdvancedOpen;
    internal string SettingsSignature { get; set; } = "";
    internal string SettingsStamp { get; set; } = "";

    /// <summary>The height of the settings area inside the node: ordinary settings, then a heading and (when open) the advanced ones.</summary>
    public double BodyHeight => Collapsed ? 0 : ExpandedBodyHeight;

    /// <summary>The height the settings need when shown (the properties panel shows them even while the node is collapsed).</summary>
    public double ExpandedBodyHeight =>
        TopWidgetHeight + ResultHeight + PrimarySettings.Count * NodeLayout.SettingRowHeight
        + (AdvancedSettings.Count > 0 ? NodeLayout.SectionHeight + (AdvancedOpen ? AdvancedSettings.Count * NodeLayout.SettingRowHeight : 0) : 0);

    /// <summary>"time" or "normalized" while the node shows its ramp slider; otherwise null.</summary>
    public string? RampMode { get; internal set; }
    public bool HasRamp => !Collapsed && RampMode is not null;
    /// <summary>True while the node shows the roller time picker (Make Time Code).</summary>
    public bool HasRoller => !Collapsed && Definition is NodeDef { Roller: not null };
    public double RollerHeight => HasRoller ? NodeLayout.RollerRowHeight : 0;
    /// <summary>Whatever sits above the settings (the Trim ramp, the time rollers): the settings and their field sockets start below it.</summary>
    public double TopWidgetHeight => RampHeight + RollerHeight + RegionHeight + GraphHeight;

    /// <summary>The settings that hold the rectangle while the node shows a picture to drag it on (Crop, Delogo, Drawbox, Pad); otherwise null.</summary>
    public RegionIds? Region { get; internal set; }
    public bool HasRegion => !Collapsed && Region is not null;
    public double RegionHeight => HasRegion ? NodeLayout.RegionRowHeight : 0;
    /// <summary>Which graph (tone curves, frequency band, channel grid) the node shows for the filter it has selected; null when none.</summary>
    public GraphKind? Graph { get; internal set; }
    public bool HasGraph => !Collapsed && Graph is not null;
    public double GraphHeight => !HasGraph ? 0 : Graph switch { GraphKind.Curve => NodeLayout.CurveRowHeight, GraphKind.Eq => NodeLayout.EqRowHeight, _ => NodeLayout.MatrixRowHeight };
    /// <summary>The picture the node produces, at the same time as <see cref="Frame"/> (only while a big editor with a live preview is open).</summary>
    public FrameState? OutFrame { get; private set; }
    internal void SetOutFrame(FrameState? state)
    {
        if (Equals(OutFrame, state)) return;
        OutFrame = state;
        Raise(nameof(OutFrame));
    }
    /// <summary>The picture of what is plugged into the node, at the time chosen for it (or why there is none).</summary>
    public FrameState? Frame { get; private set; }
    /// <summary>The time, in seconds into what is plugged in, whose picture the node shows. Not saved.</summary>
    public double RegionTime { get; internal set; }

    internal void SetFrame(FrameState? state)
    {
        if (Equals(Frame, state)) return;
        Frame = state;
        Raise(nameof(Frame));
    }
    public double RampHeight => HasRamp ? NodeLayout.RampRowHeight + (RampWave ? NodeLayout.RampWaveExtra : 0) : 0;

    /// <summary>True while the ramp is taller because it draws the sound's waveform (Trim of a clip or of audio samples).</summary>
    public bool RampWave { get; internal set; }
    /// <summary>The waveform of what is plugged into a Trim node (or why there is none yet).</summary>
    public WaveState? Wave { get; private set; }

    internal void SetWave(WaveState? state)
    {
        if (Equals(Wave, state)) return;
        Wave = state;
        Raise(nameof(Wave));
    }

    /// <summary>Inspection nodes (Measure Volume, Detect Silence…) show what they found inside the node.</summary>
    public bool IsInspection => IsValueInspection || Definition?.Category == NodeCategory.Analysis && Definition.IsSink;
    /// <summary>Inspect Number / Time / Text: worked out from the values themselves, at once, without FFmpeg.</summary>
    public bool IsValueInspection => Definition?.IsValueInspector == true;
    public AnalysisState? Analysis { get; private set; }
    public bool HasResult => !Collapsed && IsInspection;
    public double ResultHeight => HasResult ? NodeLayout.ResultHeightFor(ResultLineCount) : 0;
    public int ResultLineCount => Math.Clamp(Analysis?.Lines.Count ?? 1, 1, NodeLayout.MaxResultLines);

    internal void SetAnalysis(AnalysisState state)
    {
        var before = ResultHeight;
        Analysis = state;
        Raise(nameof(Analysis));
        if (Math.Abs(before - ResultHeight) > 0.01) RaiseSizeChanged();
    }

    public double BodyTop => NodeLayout.BodyTop(Y, PortRows);

    internal void SetSettings(IReadOnlyList<SettingViewModel> visible)
    {
        Settings.Clear();
        foreach (var s in visible) Settings.Add(s);
        PrimarySettings = visible.Where(s => !s.Advanced).ToList();
        AdvancedSettings = visible.Where(s => s.Advanced).ToList();
        Raise(nameof(PrimarySettings)); Raise(nameof(AdvancedSettings)); Raise(nameof(BodyHeight)); Raise(nameof(Height)); Raise(nameof(Bottom));
    }

    internal void RaiseSizeChanged()
    {
        Raise(nameof(Width)); Raise(nameof(Collapsed)); Raise(nameof(IsMuted)); Raise(nameof(Right)); Raise(nameof(AdvancedOpen)); Raise(nameof(BodyHeight)); Raise(nameof(BodyTop));
        Raise(nameof(Height)); Raise(nameof(Bottom));
    }
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public IReadOnlyList<PortViewModel> Inputs { get; internal set; } = Array.Empty<PortViewModel>();
    public IReadOnlyList<PortViewModel> Outputs { get; internal set; } = Array.Empty<PortViewModel>();
    internal string PortSignature { get; set; } = "";

    public bool IsSelected { get => _isSelected; internal set => Set(ref _isSelected, value); }

    /// <summary>The worst problem on this node: Error, Warning, Info or null when it is fine.</summary>
    public Severity? Severity { get => _severity; internal set => Set(ref _severity, value); }

    public IReadOnlyList<Diagnostic> Diagnostics
    {
        get => _diagnostics;
        internal set { _diagnostics = value; Raise(); Raise(nameof(DiagnosticSummary)); }
    }

    public string DiagnosticSummary => string.Join("\n", _diagnostics.Select(d => d.Message));

    internal void RefreshGeometry()
    {
        X = Node.X; Y = Node.Y;
        var shownIn = 0; var shownOut = 0; var rowIn = 0;
        foreach (var p in Inputs.Concat(Outputs))
        {
            p.FieldHidden = false;
            if (p.IsFieldSocket && !Collapsed)
            {
                // On the row of its own field: the same height as the box it fills in.
                p.DisplayIndex = -1;
                p.X = X;
                if (FieldRowCentre(p) is { } fy) p.Y = fy;
                else
                {
                    // Folded away in a closed Advanced section: a connected one points at the "Advanced" heading, an empty one is not drawn.
                    p.Y = BodyTop + TopWidgetHeight + PrimarySettings.Count * NodeLayout.SettingRowHeight + NodeLayout.SectionHeight / 2;
                    p.FieldHidden = !p.IsConnected;
                }
                continue;
            }
            // A collapsed node stacks its connected sockets under the title, in their usual order.
            p.DisplayIndex = !Collapsed ? (p.IsInput ? rowIn++ : p.Index) : p.IsInput ? (p.IsConnected ? shownIn++ : 0) : (p.IsConnected ? shownOut++ : 0);
            var (px, py) = NodeLayout.PortAnchor(X, Y, p.DisplayIndex, p.IsInput, Width);
            p.X = px; p.Y = py;
        }
        RaiseSizeChanged();
    }

    /// <summary>The vertical centre of the row showing a field socket's field, or null when that field is not on show (folded into a closed Advanced section, or not applicable).</summary>
    private double? FieldRowCentre(PortViewModel p)
    {
        var primary = PrimarySettings.ToList();
        var at = primary.FindIndex(s => s.Id == p.Id);
        var rowHeight = NodeLayout.SettingRowHeight;
        if (at >= 0) return BodyTop + TopWidgetHeight + at * rowHeight + rowHeight / 2;
        var adv = AdvancedSettings.ToList().FindIndex(s => s.Id == p.Id);
        if (adv >= 0 && AdvancedOpen) return BodyTop + TopWidgetHeight + primary.Count * rowHeight + NodeLayout.SectionHeight + adv * rowHeight + rowHeight / 2;
        return null;
    }

    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
}

/// <summary>One cubic piece of a connection line.</summary>
public readonly record struct CurveSegment(double X1, double Y1, double C1X, double C1Y, double C2X, double C2Y, double X2, double Y2)
{
    public (double X, double Y) At(double t)
    {
        var u = 1 - t;
        return (u * u * u * X1 + 3 * u * u * t * C1X + 3 * u * t * t * C2X + t * t * t * X2,
                u * u * u * Y1 + 3 * u * u * t * C1Y + 3 * u * t * t * C2Y + t * t * t * Y2);
    }
}

public sealed class ConnectionViewModel : ObservableObject
{
    private double _x1, _y1, _x2, _y2, _c1x, _c1y, _c2x, _c2y;
    private bool _isBroken;
    private Severity? _severity;
    private IReadOnlyList<CurveSegment> _segments = Array.Empty<CurveSegment>();

    internal ConnectionViewModel(Connection connection) => Connection = connection;

    public Connection Connection { get; }
    public Guid Id => Connection.Id;
    public PortViewModel? From { get; internal set; }
    public PortViewModel? To { get; internal set; }

    /// <summary>One end refers to a port that does not exist (unknown node type, a removed dynamic input). Kept and drawn dashed.</summary>
    public bool IsBroken { get => _isBroken; internal set => Set(ref _isBroken, value); }
    public Severity? Severity { get => _severity; internal set => Set(ref _severity, value); }
    public string Category => From?.Category ?? To?.Category ?? "clip";

    /// <summary>The line takes the colour and name of the type it carries, the same as the sockets at its ends.</summary>
    public SocketAppearance Appearance => (From ?? To)?.Appearance ?? SocketAppearances.Find("clip")!;

    public double X1 { get => _x1; internal set => Set(ref _x1, value); }
    public double Y1 { get => _y1; internal set => Set(ref _y1, value); }
    public double X2 { get => _x2; internal set => Set(ref _x2, value); }
    public double Y2 { get => _y2; internal set => Set(ref _y2, value); }
    public double C1X { get => _c1x; internal set => Set(ref _c1x, value); }
    public double C1Y { get => _c1y; internal set => Set(ref _c1y, value); }
    public double C2X { get => _c2x; internal set => Set(ref _c2x, value); }
    public double C2Y { get => _c2y; internal set => Set(ref _c2y, value); }

    /// <summary>The line as one or more curves: a single curve without reroute points, one per stretch with them.</summary>
    public IReadOnlyList<CurveSegment> Segments => _segments;
    public IReadOnlyList<Waypoint> Waypoints => Connection.Waypoints;

    internal void SetEndpoints(double x1, double y1, double x2, double y2)
    {
        X1 = x1; Y1 = y1; X2 = x2; Y2 = y2;
        _segments = NodeLayout.Route(x1, y1, Connection.Waypoints, x2, y2);
        var first = _segments[0];                                  // the handles of the stretch that leaves the output
        C1X = first.C1X; C1Y = first.C1Y; C2X = first.C2X; C2Y = first.C2Y;
    }
}

public sealed class FrameViewModel : ObservableObject
{
    private string _title = "";
    private string _color = "blue";
    private double _x, _y, _w, _h;
    private bool _isSelected;

    internal FrameViewModel(FrameBox frame) => Frame = frame;

    public FrameBox Frame { get; }
    public Guid Id => Frame.Id;
    public string Title { get => _title; internal set => Set(ref _title, value); }
    public string Color { get => _color; internal set => Set(ref _color, value); }
    public double X { get => _x; internal set => Set(ref _x, value); }
    public double Y { get => _y; internal set => Set(ref _y, value); }
    public double Width { get => _w; internal set => Set(ref _w, value); }
    public double Height { get => _h; internal set => Set(ref _h, value); }
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool IsSelected { get => _isSelected; internal set => Set(ref _isSelected, value); }

    public const double TitleHeight = 28;
    public const double GripSize = 18;
    /// <summary>Space between the nodes a frame wraps and its edge.</summary>
    public const double Padding = 18;

    public bool InTitle(double x, double y) => x >= X && x <= Right && y >= Y && y <= Y + TitleHeight;
    /// <summary>A frame that wraps nodes fits them by itself and has no resize grip; an empty one can be resized by hand.</summary>
    public bool HasMembers => Frame.Members.Count > 0;
    public bool InGrip(double x, double y) => !HasMembers && x >= Right - GripSize && x <= Right && y >= Bottom - GripSize && y <= Bottom;
    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;

    internal void Sync()
    {
        Title = Frame.Title; Color = Frame.Color; X = Frame.X; Y = Frame.Y; Width = Frame.Width; Height = Frame.Height;
        Raise(nameof(Right)); Raise(nameof(Bottom));
    }
}

/// <summary>One entry of a context menu, described without any UI toolkit.</summary>
public sealed class MenuEntry
{
    public MenuEntry(string header, Action? invoke = null, bool enabled = true, IReadOnlyList<MenuEntry>? children = null)
    { Header = header; Invoke = invoke; IsEnabled = enabled; Children = children; }

    public string Header { get; }
    public Action? Invoke { get; }
    public bool IsEnabled { get; }
    public IReadOnlyList<MenuEntry>? Children { get; }
    public bool IsSeparator => Header == "-";
    public static MenuEntry Separator { get; } = new("-");
}

/// <summary>One line in the problems panel.</summary>
public sealed class IssueViewModel
{
    public required Diagnostic Diagnostic { get; init; }
    public Guid? NodeId => Diagnostic.NodeId;
    public required string NodeTitle { get; init; }
    public Severity Severity => Diagnostic.Severity;
    public string Message => Diagnostic.Message;
    public string? Hint => Diagnostic.Hint;
    public string? DocId => Diagnostic.DocId;
}

/// <summary>What a drag would do if released on the hovered socket.</summary>
public sealed record DropFeedback(bool CanConnect, string Message, string? Hint = null);

/// <summary>The line being dragged out of a socket.</summary>
public sealed class ConnectionDraft : ObservableObject
{
    private double _cursorX, _cursorY;
    private PortViewModel? _hover;
    private DropFeedback? _feedback;

    internal ConnectionDraft(PortViewModel source) => Source = source;
    public PortViewModel Source { get; }
    /// <summary>When the line is pulled from a reroute point: the points it already passes (the new line shares them).</summary>
    public IReadOnlyList<NodeEditor.Core.Graph.Waypoint>? Via { get; internal init; }
    public double CursorX { get => _cursorX; internal set => Set(ref _cursorX, value); }
    public double CursorY { get => _cursorY; internal set => Set(ref _cursorY, value); }
    public PortViewModel? Hover { get => _hover; internal set => Set(ref _hover, value); }
    public DropFeedback? Feedback { get => _feedback; internal set => Set(ref _feedback, value); }
}
