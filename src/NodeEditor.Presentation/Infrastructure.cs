using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace NodeEditor.Presentation;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null) { _execute = execute; _canExecute = canExecute; }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;
    public void Execute(object? parameter) { if (CanExecute(parameter)) _execute(); }
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Layout rules shared by the canvas, hit-testing and connection drawing, so they can never disagree.</summary>
public static class NodeLayout
{
    /// <summary>The standard width. A node may be wider or narrower (see <see cref="NodeEditor.Core.Graph.NodeSizing"/>).</summary>
    public const double Width = NodeEditor.Core.Graph.NodeSizing.DefaultWidth;
    public const double MinWidth = NodeEditor.Core.Graph.NodeSizing.MinWidth;
    public const double MaxWidth = NodeEditor.Core.Graph.NodeSizing.MaxWidth;
    public const double HeaderHeight = 28;
    public const double RowHeight = 22;
    public const double BottomPadding = 8;
    /// <summary>Drawn size of a socket (the circle's radius; a diamond's half-diagonal is a little larger).</summary>
    public const double PortRadius = 6.5;
    /// <summary>A socket that takes several noodles (Viewer, Mux) is a vertical pill this wide and tall instead of a circle.</summary>
    public const double PillWidth = 13, PillHeight = 22;
    /// <summary>Where along a pill the <paramref name="index"/>th of <paramref name="count"/> noodles ends, as an offset from the socket's centre.</summary>
    public static double PillOffset(int index, int count)
    {
        if (count <= 1) return 0;
        var span = Math.Min(PillHeight - 10, 4.0 * (count - 1));
        return -span / 2 + span * index / (count - 1);
    }
    /// <summary>How far from a socket's centre a press still grabs it.</summary>
    public const double PortHitRadius = 13;
    /// <summary>The height of one setting inside a node, and of the "Advanced" heading.</summary>
    public const double SettingRowHeight = 28;
    public const double SectionHeight = 24;
    /// <summary>The height of the ramp slider row (Trim nodes).</summary>
    public const double RampRowHeight = 54;
    /// <summary>The height of the roller time picker (Make Time Code): the timestamp field, the four rollers and their labels.</summary>
    public const double RollerRowHeight = 150;
    /// <summary>The height of the picture with a draggable rectangle (Crop, Delogo, Drawbox, Pad).</summary>
    public const double RegionRowHeight = 176;
    public const double CurveRowHeight = 206;
    public const double EqRowHeight = 168;
    public const double MatrixRowHeight = 150;
    /// <summary>How much taller the ramp row is when it draws a waveform.</summary>
    public const double RampWaveExtra = 36;
    /// <summary>The result box of an inspection node: a heading, then one row per line (at most <see cref="MaxResultLines"/>).</summary>
    public const double ResultHeaderHeight = 24, ResultLineHeight = 17, ResultPadding = 10;
    public const int MaxResultLines = 8;
    public static double ResultHeightFor(int lines) => ResultHeaderHeight + lines * ResultLineHeight + ResultPadding;
    public const double BodyGap = 4;
    /// <summary>How close to a node's left or right edge a press starts a resize (canvas units, before zoom).</summary>
    public const double EdgeGrab = 5;

    /// <summary>How wide a collapsed node is at most (it keeps a narrower width of its own if it has one).</summary>
    public const double CollapsedWidth = 190;
    /// <summary>The width of the collapse arrow at the left end of a node's title bar.</summary>
    public const double ArrowWidth = 20;

    public static double HeightFor(int rows, double bodyHeight = 0) =>
        HeaderHeight + Math.Max(rows, 1) * RowHeight + (bodyHeight > 0 ? BodyGap + bodyHeight : 0) + BottomPadding;

    /// <summary>A collapsed node: the title bar plus one row for each connected socket, nothing when none is connected.</summary>
    public static double CollapsedHeightFor(int rows) => HeaderHeight + rows * RowHeight + (rows > 0 ? BottomPadding : 6);

    /// <summary>The top of the settings area of a node whose ports use <paramref name="rows"/> rows.</summary>
    public static double BodyTop(double nodeY, int rows) => nodeY + HeaderHeight + Math.Max(rows, 1) * RowHeight + BodyGap;

    public static (double X, double Y) PortAnchor(double nodeX, double nodeY, int index, bool isInput, double width = Width) =>
        (isInput ? nodeX : nodeX + width, nodeY + HeaderHeight + index * RowHeight + RowHeight / 2);

    /// <summary>
    /// How far a noodle's handle reaches out of a socket, for sockets <paramref name="dx"/> apart horizontally (negative: the target is behind).
    /// Forward it is half the gap, so the two handles never cross and the curve stays inside the gap however tight it is (with no gap it is a straight line,
    /// never a hook). Behind, the noodle has to turn round, so the handles reach out a little further, but only as far as the distance warrants.
    /// </summary>
    public static double HandleReach(double dx) => dx >= 0 ? dx * 0.5 : Math.Min(-dx * 0.75, 160);

    /// <summary>The two bezier control points for a connection from an output anchor to an input anchor.</summary>
    public static ((double X, double Y) C1, (double X, double Y) C2) Curve(double x1, double y1, double x2, double y2)
    {
        var reach = HandleReach(x2 - x1);
        return ((x1 + reach, y1), (x2 - reach, y2));
    }

    /// <summary>
    /// The curves of a connection from an output anchor to an input anchor through its reroute points.
    /// A reroute point behaves like a socket moved out of the node: the noodle arrives at it as it would at an input
    /// and leaves it as it would leave an output. Each stretch depends only on its two ends, so noodles from one socket that
    /// share their first reroute points follow exactly the same curves up to the last shared point, then spread out from it.
    /// </summary>
    public static IReadOnlyList<CurveSegment> Route(double x1, double y1, IReadOnlyList<NodeEditor.Core.Graph.Waypoint> via, double x2, double y2)
    {
        var points = new List<(double X, double Y)>(via.Count + 2) { (x1, y1) };
        points.AddRange(via.Select(w => (w.X, w.Y)));
        points.Add((x2, y2));
        var segments = new List<CurveSegment>(points.Count - 1);
        for (var i = 0; i < points.Count - 1; i++)
        {
            var (a, b) = (points[i], points[i + 1]);
            var (c1, c2) = Curve(a.X, a.Y, b.X, b.Y);
            segments.Add(new CurveSegment(a.X, a.Y, c1.X, c1.Y, c2.X, c2.Y, b.X, b.Y));
        }
        return segments;
    }
}
