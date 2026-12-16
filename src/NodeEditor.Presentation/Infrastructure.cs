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
    public const double Width = 220;
    public const double HeaderHeight = 28;
    public const double RowHeight = 22;
    public const double BottomPadding = 8;
    public const double PortRadius = 6;

    public static double HeightFor(int rows) => HeaderHeight + Math.Max(rows, 1) * RowHeight + BottomPadding;

    public static (double X, double Y) PortAnchor(double nodeX, double nodeY, int index, bool isInput) =>
        (isInput ? nodeX : nodeX + Width, nodeY + HeaderHeight + index * RowHeight + RowHeight / 2);

    /// <summary>The two bezier control points for a connection from an output anchor to an input anchor.</summary>
    public static ((double X, double Y) C1, (double X, double Y) C2) Curve(double x1, double y1, double x2, double y2)
    {
        var reach = Math.Max(48, Math.Abs(x2 - x1) * 0.5);
        return ((x1 + reach, y1), (x2 - reach, y2));
    }

    /// <summary>
    /// The curves of a connection from an output anchor to an input anchor through its reroute points.
    /// Without reroute points this is the single curve <see cref="Curve"/> describes.
    /// </summary>
    public static IReadOnlyList<CurveSegment> Route(double x1, double y1, IReadOnlyList<NodeEditor.Core.Graph.Waypoint> via, double x2, double y2)
    {
        if (via.Count == 0)
        {
            var (c1, c2) = Curve(x1, y1, x2, y2);
            return new[] { new CurveSegment(x1, y1, c1.X, c1.Y, c2.X, c2.Y, x2, y2) };
        }

        var points = new List<(double X, double Y)> { (x1, y1) };
        points.AddRange(via.Select(w => (w.X, w.Y)));
        points.Add((x2, y2));

        // Tangent at each point: horizontal at the two sockets, smooth through the reroute points.
        (double X, double Y) Tangent(int i)
        {
            if (i == 0) return (Math.Max(48, Math.Abs(points[1].X - points[0].X) * 0.5), 0);
            if (i == points.Count - 1) return (Math.Max(48, Math.Abs(points[i].X - points[i - 1].X) * 0.5), 0);
            return ((points[i + 1].X - points[i - 1].X) * 0.25, (points[i + 1].Y - points[i - 1].Y) * 0.25);
        }

        var segments = new List<CurveSegment>();
        for (var i = 0; i < points.Count - 1; i++)
        {
            var (ta, tb) = (Tangent(i), Tangent(i + 1));
            var (a, b) = (points[i], points[i + 1]);
            segments.Add(new CurveSegment(a.X, a.Y, a.X + ta.X, a.Y + ta.Y, b.X - tb.X, b.Y - tb.Y, b.X, b.Y));
        }
        return segments;
    }
}
