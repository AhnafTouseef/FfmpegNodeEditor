using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// Channel Remix (pan) and Channel Map as a grid. Rows are the output channels, columns the input channels. Remix: click a cell to switch the input on (1) or off (0),
/// mouse wheel over a cell changes its level. Map: click a cell to take that input for the row. Quick buttons below set the usual mixes.
/// </summary>
public sealed class ChannelGrid : Control
{
    private readonly NodeViewModel _node;
    private readonly CanvasViewModel _vm;
    private readonly bool _large;
    private MatrixState? _state;
    private (int Row, int Col) _hover = (-1, -1);
    private int _hoverButton = -1;
    private Rect _grid;
    private double _cell;

    private static readonly (string Label, string Hint)[] PanQuick =
    {
        ("Left ×2", "The left channel plays in both ears"), ("Swap", "Swap left and right"), ("Mono", "Mix both sides into one channel"), ("Right ×2", "The right channel plays in both ears"), ("Reset", "Each side stays where it is"),
    };

    public ChannelGrid(NodeViewModel node, CanvasViewModel vm, bool large)
    {
        _node = node; _vm = vm; _large = large;
        Name = large ? "ChannelGridLarge" : "ChannelGrid";
        ClipToBounds = true; Focusable = large;
        if (!large) Height = NodeLayout.MatrixRowHeight - 6; else MinHeight = 300;
        Refresh();
    }

    public MatrixState? State => _state;
    public bool Grouped { get; set; }
    public event Action? Edited;
    private IDisposable? OpenGroup() => Grouped ? null : _vm.BeginGraph(_node);
    public void Refresh() { _state = _vm.MatrixOf(_node); InvalidateVisual(); }

    private static string NameOf(int index, int count) => (count, index) switch
    {
        (1, _) => "M", (2, 0) => "L", (2, 1) => "R", (6, 0) => "FL", (6, 1) => "FR", (6, 2) => "C", (6, 3) => "LFE", (6, 4) => "BL", (6, 5) => "BR", _ => "c" + index,
    };

    private Rect Button(int i) { var w = Math.Min(86.0, (Bounds.Width - 16) / PanQuick.Length - 4); return new Rect(8 + i * (w + 4), Bounds.Height - 24, w, 20); }

    public override void Render(DrawingContext ctx)
    {
        ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#14151A")), null, new Rect(Bounds.Size), 4, 4);
        var muted = new SolidColorBrush(Color.Parse("#8D8F9B"));
        void Say(string text, double x, double y, IBrush? brush = null, double size = 11)
            => ctx.DrawText(new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, size, brush ?? muted), new Point(x, y));
        if (_state?.Matrix is not { } m)
        {
            Say(_state?.Note ?? "Connect audio to see its channels.", 10, 12, new SolidColorBrush(Color.Parse("#FFB454")), 11.5);
            return;
        }
        var rows = m.Outputs; var cols = m.Inputs;
        var labelW = 34.0; var top = 30.0; var bottom = m.IsMap ? 8.0 : 30.0;
        _cell = Math.Clamp(Math.Min((Bounds.Width - labelW - 14) / cols, (Bounds.Height - top - bottom) / rows), 18, _large ? 64 : 34);
        _grid = new Rect(labelW + 6, top, _cell * cols, _cell * rows);
        for (var c = 0; c < cols; c++) Say(NameOf(c, cols), _grid.X + c * _cell + _cell / 2 - 6, 11, null, _large ? 12 : 11);
        for (var r = 0; r < rows; r++)
        {
            Say(NameOf(r, rows), 10, _grid.Y + r * _cell + _cell / 2 - 7, null, _large ? 12 : 11);
            for (var c = 0; c < cols; c++)
            {
                var cell = new Rect(_grid.X + c * _cell + 1.5, _grid.Y + r * _cell + 1.5, _cell - 3, _cell - 3);
                var g = m.Cells[r][c];
                var on = Math.Abs(g) > 1e-9;
                var hover = _hover == (r, c);
                ctx.DrawRectangle(on ? new SolidColorBrush(Color.Parse(g < 0 ? "#B05A5A" : "#3E7FD0"), Math.Clamp(0.35 + Math.Abs(g) * 0.5, 0.35, 1)) : new SolidColorBrush(Color.Parse("#1F2128")),
                    new Pen(hover ? Brushes.White : new SolidColorBrush(Color.Parse("#FFFFFF"), 0.15), 1), cell, 4, 4);
                if (on) Say(m.IsMap ? "●" : (Math.Abs(g - 1) < 1e-9 ? "1" : g.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)), cell.X + cell.Width / 2 - (m.IsMap ? 4 : 8), cell.Y + cell.Height / 2 - 8, Brushes.White, 12);
            }
        }
        if (!m.IsMap && !_large || !m.IsMap && _large)
            for (var i = 0; i < PanQuick.Length; i++)
            {
                var b = Button(i);
                ctx.DrawRectangle(new SolidColorBrush(Color.Parse(_hoverButton == i ? "#33373F" : "#23262D")), new Pen(muted, 1), b, 4, 4);
                Say(PanQuick[i].Label, b.X + 5, b.Y + 3, null, 10);
            }
        var tip = _state.KnownInputs > 0 ? $"{cols} in → {rows} out" : $"{cols} in → {rows} out (input count not known here)";
        Say(tip, Bounds.Width - 150, 6, null, 10.5);
    }

    private (int Row, int Col) CellAt(Point p)
    {
        if (_state?.Matrix is not { } m || !_grid.Contains(p)) return (-1, -1);
        return ((int)((p.Y - _grid.Y) / _cell), (int)((p.X - _grid.X) / _cell));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        if (_state is not { Enabled: true, Matrix: { } m }) return;
        if (!m.IsMap)
            for (var i = 0; i < PanQuick.Length; i++)
                if (Button(i).Contains(p)) { Quick(i, m); e.Handled = true; return; }
        var (r, c) = CellAt(p);
        if (r < 0 || c < 0 || r >= m.Outputs || c >= m.Inputs) return;
        using var g = OpenGroup();
        m.Toggle(r, c);
        Write(m); e.Handled = true;
    }

    private void Quick(int index, ChannelMatrix m)
    {
        var inputs = Math.Max(2, m.Inputs);
        ChannelMatrix n;
        switch (index)
        {
            case 0: n = ChannelMatrix.New(2, inputs, false); n.Cells[0] = new double[inputs]; n.Cells[1] = new double[inputs]; n.Cells[0][0] = 1; n.Cells[1][0] = 1; break;
            case 1: n = ChannelMatrix.New(2, inputs, false); n.Cells[0] = new double[inputs]; n.Cells[1] = new double[inputs]; n.Cells[0][1] = 1; n.Cells[1][0] = 1; break;
            case 2: n = ChannelMatrix.New(1, inputs, false); n.Cells[0] = new double[inputs]; n.Cells[0][0] = 0.5; n.Cells[0][1] = 0.5; break;
            case 3: n = ChannelMatrix.New(2, inputs, false); n.Cells[0] = new double[inputs]; n.Cells[1] = new double[inputs]; n.Cells[0][1] = 1; n.Cells[1][1] = 1; break;
            default: n = ChannelMatrix.New(2, inputs, false); break;
        }
        using var g = OpenGroup();
        Write(n);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        var cell = CellAt(p);
        var button = -1;
        if (_state?.Matrix is { IsMap: false }) for (var i = 0; i < PanQuick.Length; i++) if (Button(i).Contains(p)) button = i;
        if (cell != _hover || button != _hoverButton)
        {
            _hover = cell; _hoverButton = button; InvalidateVisual();
            ToolTip.SetTip(this, button >= 0 ? PanQuick[button].Hint : null);
        }
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _hover = (-1, -1); _hoverButton = -1; InvalidateVisual(); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_state is not { Enabled: true, Matrix: { IsMap: false } m } || _hover.Row < 0 || _hover.Row >= m.Outputs || _hover.Col >= m.Inputs) return;
        using var g = OpenGroup();
        m.SetGain(_hover.Row, _hover.Col, m.Cells[_hover.Row][_hover.Col] + Math.Sign(e.Delta.Y) * 0.1);
        Write(m); e.Handled = true;
    }

    private void Write(ChannelMatrix m)
    {
        _vm.SetMatrix(_node, m);
        _state = _vm.MatrixOf(_node);
        Edited?.Invoke();
        InvalidateVisual();
    }
}
