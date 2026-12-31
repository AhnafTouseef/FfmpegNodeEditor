using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// The tone curve of a Curves node as a graph: input brightness across, output brightness up. Click empty space to add a point, drag a point to bend
/// the curve, double-click (or right-click) a point to remove it. The tabs pick Master or one colour channel. Small in the node; the big editor shows it
/// large beside the picture. Shift while dragging moves a point only up and down; Ctrl turns the 1/4 snapping off.
/// </summary>
public sealed class CurveGraph : Control
{
    private readonly NodeViewModel _node;
    private readonly CanvasViewModel _vm;
    private readonly bool _large;
    private CurveState? _state;
    private int _channel;
    private int _drag = -1;
    private List<(double X, double Y)>? _working;
    private IDisposable? _group;
    private int _hover = -1;
    private Rect _graph;
    private Point? _pointer;

    private static readonly Color[] Colors = { Color.Parse("#E8ECF5"), Color.Parse("#FF5A5A"), Color.Parse("#4FD16A"), Color.Parse("#5C9DFF") };
    private static readonly string[] Letters = { "M", "R", "G", "B" };

    public CurveGraph(NodeViewModel node, CanvasViewModel vm, bool large)
    {
        _node = node; _vm = vm; _large = large;
        Name = large ? "CurveGraphLarge" : "CurveGraph";
        Focusable = large; ClipToBounds = true;
        if (!large) Height = NodeLayout.CurveRowHeight - 6; else MinHeight = 360;
        Refresh();
    }

    public CurveState? State => _state;
    public int Channel { get => _channel; set { _channel = Math.Clamp(value, 0, 3); InvalidateVisual(); ChannelChanged?.Invoke(); } }
    public event Action? ChannelChanged;
    public event Action? Edited;
    /// <summary>True while a window keeps one undo group open around everything done here.</summary>
    public bool Grouped { get; set; }
    public IReadOnlyList<(double X, double Y)> Points => _working ?? (IReadOnlyList<(double X, double Y)>)(_state?.Of(_channel) ?? CurveMath.Straight);

    public void Refresh()
    {
        if (_drag >= 0) return;
        _state = _vm.CurveOf(_node);
        InvalidateVisual();
    }

    private IDisposable? OpenGroup() => Grouped ? null : _vm.BeginGraph(_node);
    private Rect ExpandIcon => new(Bounds.Width - 22, 4, 16, 16);

    // ------------------------------------------------------------------ geometry

    private void Layout()
    {
        var top = 26.0; var margin = _large ? 18.0 : 10.0; var bottom = _large ? 28.0 : 22.0;
        var side = Math.Min(Bounds.Width - 2 * margin, Bounds.Height - top - bottom);
        _graph = new Rect((Bounds.Width - side) / 2, top, Math.Max(20, side), Math.Max(20, side));
    }

    private Point ToScreen((double X, double Y) p) => new(_graph.X + p.X * _graph.Width, _graph.Bottom - p.Y * _graph.Height);
    private (double X, double Y) ToValue(Point p) => (Math.Clamp((p.X - _graph.X) / _graph.Width, 0, 1), Math.Clamp((_graph.Bottom - p.Y) / _graph.Height, 0, 1));

    private Rect TabRect(int i) => new(8 + i * 30, 3, 26, 19);

    // ------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#14151A")), null, new Rect(Bounds.Size), 4, 4);
        Layout();
        var s = _state;
        for (var i = 0; i < 4; i++)
        {
            var r = TabRect(i);
            var on = i == _channel;
            ctx.DrawRectangle(on ? new SolidColorBrush(Colors[i], 0.25) : null, new Pen(new SolidColorBrush(Colors[i], on ? 1 : 0.45), 1), r, 4, 4);
            Text(ctx, Letters[i], r.X + 8, r.Y + 2, Colors[i], 12);
        }
        if (!_large && s is not null)
        {
            var icon = ExpandIcon;
            var pen = new Pen(Brushes.Gray, 1.4);
            ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#101114"), 0.6), null, icon, 3, 3);
            ctx.DrawLine(pen, new Point(icon.Right - 3, icon.Y + 3), new Point(icon.Right - 8, icon.Y + 3)); ctx.DrawLine(pen, new Point(icon.Right - 3, icon.Y + 3), new Point(icon.Right - 3, icon.Y + 8));
            ctx.DrawLine(pen, new Point(icon.Right - 3, icon.Y + 3), new Point(icon.X + 5, icon.Bottom - 5));
            ctx.DrawLine(pen, new Point(icon.X + 3, icon.Bottom - 3), new Point(icon.X + 8, icon.Bottom - 3)); ctx.DrawLine(pen, new Point(icon.X + 3, icon.Bottom - 3), new Point(icon.X + 3, icon.Bottom - 8));
        }
        ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#1D1F26")), new Pen(new SolidColorBrush(Color.Parse("#FFFFFF"), 0.2), 1), _graph);
        var grid = new Pen(new SolidColorBrush(Color.Parse("#FFFFFF"), 0.09), 1);
        for (var i = 1; i < 4; i++)
        {
            ctx.DrawLine(grid, new Point(_graph.X + _graph.Width * i / 4, _graph.Y), new Point(_graph.X + _graph.Width * i / 4, _graph.Bottom));
            ctx.DrawLine(grid, new Point(_graph.X, _graph.Y + _graph.Height * i / 4), new Point(_graph.Right, _graph.Y + _graph.Height * i / 4));
        }
        ctx.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#FFFFFF"), 0.2), 1, DashStyle.Dash), new Point(_graph.X, _graph.Bottom), new Point(_graph.Right, _graph.Y));
        if (s is null) return;

        // the other channels, faint, then the chosen one
        for (var c = 0; c < 4; c++)
            if (c != _channel && !IsStraight(s.Of(c))) Line(ctx, s.Of(c), s.Pchip, new Pen(new SolidColorBrush(Colors[c], 0.35), 1.2));
        Line(ctx, Points, s.Pchip, new Pen(new SolidColorBrush(Colors[_channel]), _large ? 2.4 : 2));
        var pts = Points;
        for (var i = 0; i < pts.Count; i++)
        {
            var p = ToScreen(pts[i]);
            var active = i == _drag || i == _hover;
            var radius = _large ? 6.0 : 5.0;
            ctx.DrawEllipse(active ? Brushes.White : new SolidColorBrush(Color.Parse("#14151A")), new Pen(new SolidColorBrush(Colors[_channel]), 2), p, radius, radius);
        }
        string readout;
        if (!s.Enabled) readout = s.Note;
        else if (_drag >= 0 || _hover >= 0)
        {
            var q = pts[_drag >= 0 ? _drag : _hover];
            readout = $"in {q.X:0.000} ({q.X * 255:0}) → out {q.Y:0.000} ({q.Y * 255:0})";
        }
        else readout = s.Note.Length > 0 ? s.Note : _large ? "Click to add a point, drag to bend, double-click a point to remove it." : "click: add · drag: bend · 2×click: remove";
        var t = new FormattedText(readout, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, _large ? 12 : 10.5,
            new SolidColorBrush(s.Enabled ? Color.Parse("#B7BDCB") : Color.Parse("#FFB454"))) { MaxTextWidth = Math.Max(20, Bounds.Width - 16), MaxTextHeight = 30 };
        ctx.DrawText(t, new Point(8, Bounds.Height - (_large ? 26 : 20)));
    }

    private static bool IsStraight(IReadOnlyList<(double X, double Y)> p) => p.Count == 2 && p[0] == (0, 0) && p[1] == (1, 1);

    private void Line(DrawingContext ctx, IReadOnlyList<(double X, double Y)> points, bool pchip, Pen pen)
    {
        var samples = CurveMath.Sample(points, 128, pchip);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(ToScreen((0, samples[0])), false);
            for (var i = 1; i < samples.Length; i++) g.LineTo(ToScreen((i / (double)(samples.Length - 1), samples[i])));
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, geo);
    }

    private static void Text(DrawingContext ctx, string text, double x, double y, Color color, double size)
    {
        var t = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, size, new SolidColorBrush(color));
        ctx.DrawText(t, new Point(x, y));
    }

    // ------------------------------------------------------------------ pointer

    private int PointAt(Point p)
    {
        var pts = Points; var reach = _large ? 11.0 : 10.0;
        var best = -1; var bestDist = reach;
        for (var i = 0; i < pts.Count; i++)
        {
            var s = ToScreen(pts[i]); var d = Math.Sqrt((s.X - p.X) * (s.X - p.X) + (s.Y - p.Y) * (s.Y - p.Y));
            if (d <= bestDist) { best = i; bestDist = d; }
        }
        return best;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_large) Focus();
        var p = e.GetPosition(this);
        Layout();
        for (var i = 0; i < 4; i++) if (TabRect(i).Contains(p)) { Channel = i; e.Handled = true; return; }
        if (!_large && _state is not null && ExpandIcon.Inflate(3).Contains(p)) { _vm.RequestGraphEditor(_node); e.Handled = true; return; }
        if (_state is not { Enabled: true } s) { if (e.ClickCount == 2 && !_large) _vm.RequestGraphEditor(_node); return; }
        var props = e.GetCurrentPoint(this).Properties;
        var hit = PointAt(p);
        if (props.IsRightButtonPressed || (e.ClickCount == 2 && hit >= 0))
        {
            if (hit >= 0 && Points.Count > 2)
            {
                using var g = OpenGroup();
                var list = Points.ToList(); list.RemoveAt(hit);
                Write(list);
            }
            e.Handled = true; return;
        }
        if (e.ClickCount == 2 && hit < 0 && !_large) { _vm.RequestGraphEditor(_node); e.Handled = true; return; }
        if (!props.IsLeftButtonPressed) return;
        if (!_graph.Inflate(12).Contains(p)) return;
        _group = OpenGroup();
        _working = Points.ToList();
        if (hit < 0)
        {
            var v = ToValue(p);
            var onCurve = CurveMath.At(_working, v.X, s.Pchip);
            _working.Add((v.X, Math.Abs(onCurve - v.Y) < 0.001 ? onCurve : v.Y)); _working = _working.OrderBy(q => q.X).ToList();
            hit = _working.FindIndex(q => q.X == v.X);
        }
        _drag = hit;
        e.Pointer.Capture(this); e.Handled = true; InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this); _pointer = p;
        if (_drag < 0 || _working is null)
        {
            var h = _state is { Enabled: true } ? PointAt(p) : -1;
            if (h != _hover) { _hover = h; InvalidateVisual(); }
            return;
        }
        var v = ToValue(p);
        var snap = !e.KeyModifiers.HasFlag(KeyModifiers.Control);
        double Snap(double x) { if (!snap) return x; var r = Math.Round(x * 4) / 4; return Math.Abs(x - r) < 0.012 ? r : x; }
        var (x0, y0) = _working[_drag];
        var x = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? x0 : Snap(v.X);
        var y = Snap(v.Y);
        var lo = _drag > 0 ? _working[_drag - 1].X + 0.004 : 0; var hi = _drag < _working.Count - 1 ? _working[_drag + 1].X - 0.004 : 1;
        x = Math.Clamp(x, lo, Math.Max(lo, hi));
        _working[_drag] = (x, Math.Clamp(y, 0, 1));
        Write(_working);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag < 0) return;
        _drag = -1; _working = null;
        _group?.Dispose(); _group = null;
        e.Pointer.Capture(null);
        Refresh();
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); if (_drag < 0) { _hover = -1; _pointer = null; InvalidateVisual(); } }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!_large || _state is not { Enabled: true } || _hover < 0) return;
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.05 : 0.005;
        var (dx, dy) = e.Key switch { Key.Left => (-step, 0.0), Key.Right => (step, 0.0), Key.Up => (0.0, step), Key.Down => (0.0, -step), _ => (0.0, 0.0) };
        if (dx == 0 && dy == 0) return;
        var list = Points.ToList(); var q = list[_hover];
        var lo = _hover > 0 ? list[_hover - 1].X + 0.004 : 0; var hi = _hover < list.Count - 1 ? list[_hover + 1].X - 0.004 : 1;
        list[_hover] = (Math.Clamp(q.X + dx, lo, Math.Max(lo, hi)), Math.Clamp(q.Y + dy, 0, 1));
        using var g = OpenGroup();
        Write(list); Refresh(); e.Handled = true;
    }

    private void Write(IReadOnlyList<(double X, double Y)> points)
    {
        _vm.SetCurve(_node, _channel, points);
        Edited?.Invoke();
    }

    /// <summary>Puts the chosen channel (or all) back on the straight line.</summary>
    public void ResetChannel(bool all)
    {
        using var g = OpenGroup();
        if (all) _vm.ResetCurves(_node, group: false); else _vm.SetCurve(_node, _channel, CurveMath.Straight);
        Refresh(); Edited?.Invoke();
    }
}
