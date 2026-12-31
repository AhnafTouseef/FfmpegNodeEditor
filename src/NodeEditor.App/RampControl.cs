using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// The ramp slider of the Trim nodes, like the stops of Blender's colour ramp: a bar with two markers. Drag a marker (or press on the bar, which
/// moves the nearest one) to choose what is kept. Shift = fine, Ctrl = snap. A whole drag is one undo step. The same range can be typed in the fields below.
/// </summary>
public sealed class RampControl : Control
{
    private readonly NodeViewModel _node;
    private readonly CanvasViewModel _vm;
    private RampState? _state;
    private int _active = -1;           // 0 = start marker, 1 = end marker
    private int _hover = -1;
    private double _pressX, _pressValue;
    private IDisposable? _scope;
    private double _length;

    private const double Pad = 9, BarTop = 7, BaseBarHeight = 13;
    private WaveState? _wave;
    private float[]? _columns;
    private int _columnsWidth;
    private double BarHeight => BaseBarHeight + (_node.RampWave ? NodeLayout.RampWaveExtra : 0);
    private static readonly IBrush WaveDim = new SolidColorBrush(Color.Parse("#8D93A6"), 0.55);
    private static readonly IBrush WaveKept = new SolidColorBrush(Color.Parse("#BFD6FF"));
    private static readonly IBrush BarBrush = new SolidColorBrush(Color.Parse("#2B2C33"));
    private static readonly IBrush KeptBrush = new SolidColorBrush(Color.Parse("#4C8DFF"), 0.6);
    private static readonly IBrush KeptWave = new SolidColorBrush(Color.Parse("#4C8DFF"), 0.28);
    private static readonly IBrush KeptOff = new SolidColorBrush(Color.Parse("#555864"), 0.5);
    private static readonly IPen BarPen = new Pen(new SolidColorBrush(Color.Parse("#3F414C")), 1);
    private static readonly IBrush Text = new SolidColorBrush(Color.Parse("#C4C6CE"));
    private static readonly IBrush Dim = new SolidColorBrush(Color.Parse("#8D8F9B"));

    public RampControl(NodeViewModel node, CanvasViewModel vm)
    {
        _node = node; _vm = vm;
        Name = "Ramp";
        Height = node.RampHeight;
        Margin = new Thickness(NodeBodyView.FieldMargin - 6, 0, 2, 0);
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
        ClipToBounds = true;
        Refresh();
    }

    public RampState? State => _state;
    public double BarLeft => Pad;
    public double BarWidth => Math.Max(10, Bounds.Width - 2 * Pad);

    /// <summary>The x position (in this control) of a marker, 0 for the start marker and 1 for the end marker.</summary>
    public double MarkerX(int marker) => Pad + (marker == 0 ? _state?.Start ?? 0 : _state?.End ?? 1) * BarWidth;

    public void Refresh()
    {
        if (_active >= 0) return;               // the drag is changing it: do not fight it
        var s = _vm.RampOf(_node);
        if (!Equals(s, _state)) { _state = s; InvalidateVisual(); }
        if (!ReferenceEquals(_wave, _node.Wave)) { _wave = _node.Wave; _columns = null; InvalidateVisual(); }
        ToolTip.SetTip(this, s is null ? null :
            s.Enabled && (s.StartLocked || s.EndLocked) ? (s.CanDrag ? "A marker shown in amber is fed by a socket and follows it; the other can be dragged." : "Both markers are fed by sockets and follow them. Disconnect a socket to drag its marker.")
            : s.Enabled ? "Drag the two markers to choose the part to keep (Shift: slower, Ctrl: snap). The values can also be typed below. Double-click, or the icon at the bottom right, opens the big editor for frame-exact work."
                      : "This needs the length of what is plugged in, which is not known here. Type the times below, or use Normalized (0 to 1).");
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));      // so the whole row takes the mouse
        if (_state is not { } s) return;
        var w = BarWidth;
        var bar = new Rect(Pad, BarTop, w, BarHeight);
        ctx.DrawRectangle(BarBrush, BarPen, bar, 3, 3);
        var x0 = Pad + s.Start * w; var x1 = Pad + s.End * w;
        var drewWave = _node.RampWave && DrawWave(ctx, s, bar, x0, x1);
        if (x1 > x0) ctx.DrawRectangle(drewWave ? (s.Enabled ? KeptWave : KeptOff) : (s.Enabled ? KeptBrush : KeptOff), null, new Rect(x0, BarTop + 1, x1 - x0, BarHeight - 2));
        for (var i = 0; i < 2; i++)
        {
            var x = i == 0 ? x0 : x1;
            var locked = i == 0 ? s.StartLocked : s.EndLocked;
            var on = s.Enabled && !locked && (_active == i || (_active < 0 && _hover == i));
            IBrush brush = on ? Brushes.White : new SolidColorBrush(Color.Parse(!s.Enabled ? "#6E707B" : locked ? "#E5A24D" : "#DADCE3"));   // amber: fed by a socket
            ctx.DrawRectangle(brush, null, new Rect(x - 1, BarTop - 4, 2, BarHeight + 8));
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                var down = i == 0;                       // start: a flag pointing right; end: pointing left
                g.BeginFigure(new Point(x, BarTop - 4), true);
                g.LineTo(new Point(x + (down ? 6 : -6), BarTop - 4 + 3.5));
                g.LineTo(new Point(x, BarTop - 4 + 7));
                g.EndFigure(true);
            }
            ctx.DrawGeometry(brush, null, tri);
        }
        var y1 = BarTop + BarHeight + 8; var y2 = y1 + 14;
        Draw(ctx, s.StartText, Text, Pad, y1, TextAlignment.Left, w);
        Draw(ctx, s.EndText, Text, Pad, y1, TextAlignment.Right, w);
        Draw(ctx, s.Summary, Dim, Pad + 22, y2, TextAlignment.Center, w - 44);
        if (CanOpenEditor)
        {
            var r = ExpandIcon;                                           // the big editor, one click away (double-clicking the bar does the same)
            var pen = new Pen(_hover == 2 ? Brushes.White : Dim, 1.4);
            ctx.DrawLine(pen, new Point(r.Right - 1, r.Y + 1), new Point(r.Right - 6, r.Y + 1)); ctx.DrawLine(pen, new Point(r.Right - 1, r.Y + 1), new Point(r.Right - 1, r.Y + 6));
            ctx.DrawLine(pen, new Point(r.Right - 1, r.Y + 1), new Point(r.Right - 8, r.Y + 8));
            ctx.DrawLine(pen, new Point(r.X + 1, r.Bottom - 1), new Point(r.X + 6, r.Bottom - 1)); ctx.DrawLine(pen, new Point(r.X + 1, r.Bottom - 1), new Point(r.X + 1, r.Bottom - 6));
            ctx.DrawLine(pen, new Point(r.X + 1, r.Bottom - 1), new Point(r.X + 8, r.Bottom - 8));
        }
    }

    /// <summary>The big editor needs the length of what is plugged in.</summary>
    public bool CanOpenEditor => _state is { Enabled: true, Length: > 0 };

    /// <summary>Where the expand icon is, under the bar at the right.</summary>
    public Rect ExpandIcon => new(Bounds.Width - Pad - 14, BarTop + BarHeight + 8 + 15, 14, 14);

    /// <summary>Draws the sound's peaks inside the bar (mirrored around its middle): dim everywhere, bright inside the kept part. False when there is nothing to draw (a note is shown instead).</summary>
    private bool DrawWave(DrawingContext ctx, RampState s, Rect bar, double x0, double x1)
    {
        if (_wave is not { Phase: WavePhase.Ready, Wave: { } wave })
        {
            var note = _wave?.Message ?? "";
            if (note.Length > 0) Draw(ctx, note, Dim, bar.X + 6, bar.Y + bar.Height / 2 - 7, TextAlignment.Center, bar.Width - 12);
            return false;
        }
        var width = (int)Math.Max(1, bar.Width);
        var total = s.Length ?? wave.Seconds;
        if (_columns is null || _columnsWidth != width) { _columns = wave.Columns(width, total); _columnsWidth = width; }
        var scale = wave.Loudest > 0.001f ? 1f / wave.Loudest : 1f;
        var mid = bar.Y + bar.Height / 2;
        var half = bar.Height / 2 - 2;
        void Strokes(IBrush brush, double from, double to)
        {
            for (var i = Math.Max(0, (int)Math.Floor(from - bar.X)); i < Math.Min(_columns.Length, (int)Math.Ceiling(to - bar.X)); i++)
            {
                var h = Math.Max(0.5, _columns[i] * scale * half);
                ctx.DrawRectangle(brush, null, new Rect(bar.X + i, mid - h, 1, h * 2));
            }
        }
        Strokes(WaveDim, bar.X, bar.Right);
        Strokes(WaveKept, x0, x1);
        return true;
    }

    private static void Draw(DrawingContext ctx, string text, IBrush brush, double x, double y, TextAlignment align, double width)
    {
        var t = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10.5, brush)
        { TextAlignment = align, MaxTextWidth = width, MaxTextHeight = 14, Trimming = TextTrimming.CharacterEllipsis };
        ctx.DrawText(t, new Point(x, y));
    }

    private double FractionAt(double x) => Math.Clamp((x - Pad) / BarWidth, 0, 1);

    private int NearestMarker(double f)
    {
        if (_state is not { } s) return 0;
        if (s.StartLocked) return 1;
        if (s.EndLocked) return 0;
        if (f <= s.Start) return 0;
        if (f >= s.End) return 1;
        return Math.Abs(f - s.Start) <= Math.Abs(f - s.End) ? 0 : 1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (CanOpenEditor && (e.ClickCount == 2 || ExpandIcon.Inflate(3).Contains(e.GetPosition(this))))
        {
            e.Handled = true;
            _vm.RequestRampEditor(_node);
            return;
        }
        if (_state is not { CanDrag: true } s) return;
        var x = e.GetPosition(this).X;
        _active = NearestMarker(FractionAt(x));
        _length = s.Length ?? 0;
        _scope = _vm.BeginRamp(_node);
        e.Pointer.Capture(this);
        // pressing away from the marker moves it there; pressing on it just picks it up
        var f = FractionAt(x);
        _pressX = x; _pressValue = f;
        Apply(_active, f);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var x = e.GetPosition(this).X;
        if (_active < 0)
        {
            var overIcon = CanOpenEditor && ExpandIcon.Inflate(3).Contains(e.GetPosition(this));
            if (overIcon != (_hover == 2)) { _hover = overIcon ? 2 : -1; InvalidateVisual(); }
            if (overIcon) return;
            if (_state is not { CanDrag: true } s) return;
            var near = !s.StartLocked && Math.Abs(x - MarkerX(0)) <= 8 ? 0 : !s.EndLocked && Math.Abs(x - MarkerX(1)) <= 8 ? 1 : -1;
            if (near != _hover) { _hover = near; InvalidateVisual(); }
            return;
        }
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var value = _pressValue + (x - _pressX) / BarWidth * (shift ? 0.1 : 1);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            value = _length > 0 && _state?.Mode == "time" ? Math.Round(value * _length) / _length : Math.Round(value * 20) / 20;
        Apply(_active, Math.Clamp(value, 0, 1));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_active < 0) return;
        _active = -1;
        e.Pointer.Capture(null);
        _scope?.Dispose(); _scope = null;
        Refresh();
        e.Handled = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover != -1) { _hover = -1; InvalidateVisual(); }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_active >= 0) { _active = -1; _scope?.Dispose(); _scope = null; Refresh(); }
    }

    /// <summary>Moves one marker (never past the other) and writes the range to the node.</summary>
    public void Apply(int marker, double f)
    {
        if (_state is not { } s) return;
        if (marker == 0 ? s.StartLocked : s.EndLocked) return;
        const double Gap = 0.002;
        double a = s.Start, b = s.End;
        if (marker == 0) a = Math.Min(f, b - Gap); else b = Math.Max(f, a + Gap);
        a = Math.Max(0, a); b = Math.Min(1, b);
        _state = s with { Start = a, End = b };
        _vm.SetRamp(_node, a, b);
        // the texts under the bar follow while dragging
        var fresh = _vm.RampOf(_node);
        if (fresh is not null) _state = fresh with { Start = a, End = b };
        InvalidateVisual();
    }
}
