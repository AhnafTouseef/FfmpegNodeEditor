using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// One filter band of an audio EQ node on a frequency graph (20 Hz to 20 kHz across, level in dB up): the line is the filter's real response. Drag the dot
/// sideways to move the frequency and up or down for the gain (filters without a gain: up or down changes the width). The wheel narrows or widens the band.
/// </summary>
public sealed class EqGraph : Control
{
    private readonly NodeViewModel _node;
    private readonly CanvasViewModel _vm;
    private readonly bool _large;
    private EqState? _state;
    private bool _dragging, _hover;
    private IDisposable? _group;
    private Rect _graph;
    private double _dragQ0, _dragY0;

    public EqGraph(NodeViewModel node, CanvasViewModel vm, bool large)
    {
        _node = node; _vm = vm; _large = large;
        Name = large ? "EqGraphLarge" : "EqGraph";
        Focusable = large; ClipToBounds = true;
        if (!large) Height = NodeLayout.EqRowHeight - 6; else MinHeight = 320;
        Refresh();
    }

    public EqState? State => _state;
    public bool Grouped { get; set; }
    public event Action? Edited;
    private IDisposable? OpenGroup() => Grouped ? null : _vm.BeginGraph(_node);

    public void Refresh() { if (_dragging) return; _state = _vm.EqOf(_node); InvalidateVisual(); }

    private Rect ExpandIcon => new(Bounds.Width - 22, 4, 16, 16);
    private double XOf(double hz) => _graph.X + (Math.Log10(Math.Clamp(hz, EqMath.MinHz, EqMath.MaxHz)) - Math.Log10(EqMath.MinHz)) / (Math.Log10(EqMath.MaxHz) - Math.Log10(EqMath.MinHz)) * _graph.Width;
    private double HzOf(double x) => Math.Pow(10, Math.Log10(EqMath.MinHz) + Math.Clamp((x - _graph.X) / _graph.Width, 0, 1) * (Math.Log10(EqMath.MaxHz) - Math.Log10(EqMath.MinHz)));
    private double YOf(double db) => _graph.Y + (1 - (Math.Clamp(db, -EqMath.GainRange, EqMath.GainRange) + EqMath.GainRange) / (2 * EqMath.GainRange)) * _graph.Height;
    private double DbOf(double y) => (1 - Math.Clamp((y - _graph.Y) / _graph.Height, 0, 1)) * 2 * EqMath.GainRange - EqMath.GainRange;

    private (double Hz, double Db) Handle()
    {
        var s = _state!;
        return (s.Frequency, s.HasGain ? s.Gain : EqMath.ResponseDb(s.Kind, s.Frequency, s.Q, s.Gain, s.Frequency));
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#14151A")), null, new Rect(Bounds.Size), 4, 4);
        _graph = new Rect(_large ? 44 : 30, 10, Math.Max(20, Bounds.Width - (_large ? 60 : 42)), Math.Max(20, Bounds.Height - (_large ? 56 : 44)));
        ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#1D1F26")), new Pen(new SolidColorBrush(Color.Parse("#FFFFFF"), 0.2), 1), _graph);
        var grid = new Pen(new SolidColorBrush(Color.Parse("#FFFFFF"), 0.08), 1);
        var label = new SolidColorBrush(Color.Parse("#8D8F9B"));
        foreach (var hz in new double[] { 50, 100, 200, 500, 1000, 2000, 5000, 10000 })
        {
            var x = XOf(hz);
            ctx.DrawLine(grid, new Point(x, _graph.Y), new Point(x, _graph.Bottom));
            var t = new FormattedText(hz >= 1000 ? $"{hz / 1000:0.#}k" : $"{hz:0}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, label);
            ctx.DrawText(t, new Point(x - t.Width / 2, _graph.Bottom + 3));
        }
        foreach (var db in new double[] { -18, -12, -6, 0, 6, 12, 18 })
        {
            var y = YOf(db);
            ctx.DrawLine(db == 0 ? new Pen(new SolidColorBrush(Color.Parse("#FFFFFF"), 0.3), 1) : grid, new Point(_graph.X, y), new Point(_graph.Right, y));
            var t = new FormattedText($"{db:+0;-0;0}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, label);
            ctx.DrawText(t, new Point(_graph.X - t.Width - 4, y - t.Height / 2));
        }
        if (_state is not { } s) return;
        var geo = new StreamGeometry();
        var steps = 160;
        using (var g = geo.Open())
        {
            for (var i = 0; i <= steps; i++)
            {
                var hz = Math.Pow(10, Math.Log10(EqMath.MinHz) + i / (double)steps * (Math.Log10(EqMath.MaxHz) - Math.Log10(EqMath.MinHz)));
                var db = EqMath.ResponseDb(s.Kind, s.Frequency, s.Q, s.Gain, hz);
                var pt = new Point(XOf(hz), YOf(db));
                if (i == 0) g.BeginFigure(pt, false); else g.LineTo(pt);
            }
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#F5A25D")), _large ? 2.4 : 2), geo);
        var (fh, fd) = Handle();
        var hp = new Point(XOf(fh), YOf(fd));
        ctx.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#F5A25D"), 0.4), 1, DashStyle.Dash), new Point(hp.X, _graph.Y), new Point(hp.X, _graph.Bottom));
        ctx.DrawEllipse(_dragging || _hover ? Brushes.White : new SolidColorBrush(Color.Parse("#14151A")), new Pen(new SolidColorBrush(Color.Parse("#F5A25D")), 2), hp, _large ? 7 : 6, _large ? 7 : 6);

        if (!_large)
        {
            var icon = ExpandIcon; var pen = new Pen(Brushes.Gray, 1.4);
            ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#101114"), 0.6), null, icon, 3, 3);
            ctx.DrawLine(pen, new Point(icon.Right - 3, icon.Y + 3), new Point(icon.Right - 8, icon.Y + 3)); ctx.DrawLine(pen, new Point(icon.Right - 3, icon.Y + 3), new Point(icon.Right - 3, icon.Y + 8));
            ctx.DrawLine(pen, new Point(icon.Right - 3, icon.Y + 3), new Point(icon.X + 5, icon.Bottom - 5));
            ctx.DrawLine(pen, new Point(icon.X + 3, icon.Bottom - 3), new Point(icon.X + 8, icon.Bottom - 3)); ctx.DrawLine(pen, new Point(icon.X + 3, icon.Bottom - 3), new Point(icon.X + 3, icon.Bottom - 8));
        }
        var text = !s.Enabled ? s.Note : (s.HasGain ? $"{s.Frequency:0} Hz · {s.Gain:+0.0;-0.0;0} dB · Q {s.Q:0.##}" : $"{s.Frequency:0} Hz · Q {s.Q:0.##}") + (_large ? "   (wheel: width · drag: frequency and " + (s.HasGain ? "gain" : "width") + ")" : "");
        var tt = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, _large ? 12 : 10.5,
            new SolidColorBrush(s.Enabled ? Color.Parse("#B7BDCB") : Color.Parse("#FFB454"))) { MaxTextWidth = Math.Max(20, Bounds.Width - 16), MaxTextHeight = 30 };
        ctx.DrawText(tt, new Point(8, Bounds.Height - (_large ? 22 : 18)));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_large) Focus();
        var p = e.GetPosition(this);
        if (!_large && _state is not null && ExpandIcon.Inflate(3).Contains(p)) { _vm.RequestGraphEditor(_node); e.Handled = true; return; }
        if (_state is not { Enabled: true } s) return;
        if (e.ClickCount == 2 && !_large) { _vm.RequestGraphEditor(_node); e.Handled = true; return; }
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !_graph.Inflate(10).Contains(p)) return;
        _group = OpenGroup();
        _dragging = true; _dragQ0 = s.Q; _dragY0 = p.Y;
        e.Pointer.Capture(this); e.Handled = true;
        Drag(p, e.KeyModifiers);
    }

    private void Drag(Point p, KeyModifiers keys)
    {
        var s = _state!;
        var hz = HzOf(p.X);
        if (keys.HasFlag(KeyModifiers.Shift)) hz = s.Frequency;
        if (s.HasGain) _vm.SetEq(_node, frequency: hz, gain: keys.HasFlag(KeyModifiers.Control) ? Math.Round(DbOf(p.Y)) : DbOf(p.Y));
        else
        {
            // no gain: height sets the width. Up = narrower, over three decades of Q across the graph
            var q = Math.Clamp(_dragQ0 * Math.Pow(10, (_dragY0 - p.Y) / _graph.Height * 2), 0.1, 30);
            _vm.SetEq(_node, frequency: hz, q: q);
        }
        _state = _vm.EqOf(_node);
        Edited?.Invoke();
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_dragging) { Drag(p, e.KeyModifiers); return; }
        if (_state is { Enabled: true })
        {
            var (fh, fd) = Handle();
            var near = Math.Abs(p.X - XOf(fh)) < 12 && Math.Abs(p.Y - YOf(fd)) < 12;
            if (near != _hover) { _hover = near; InvalidateVisual(); }
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false; _group?.Dispose(); _group = null; e.Pointer.Capture(null); Refresh();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_state is not { Enabled: true } s) return;
        using var g = OpenGroup();
        _vm.SetEq(_node, q: Math.Clamp(s.Q * Math.Pow(1.15, e.Delta.Y), 0.1, 30));
        _state = _vm.EqOf(_node); Edited?.Invoke(); InvalidateVisual(); e.Handled = true;
    }
}
