using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using NodeEditor.Ffmpeg;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// The big timeline of the Trim editor: a ruler, the sound's waveform and the two markers, zoomable down to single frames, with an overview strip
/// of the whole clip underneath. Wheel zooms around the pointer, Shift+wheel (or middle-drag) scrolls. Drag a marker (it lands on whole frames, hold Alt for
/// free movement), or press anywhere to bring the nearest marker there. The arrow keys nudge the selected marker one frame (Shift: ten, Ctrl: a second).
/// </summary>
public sealed class TrimTimeline : Control
{
    private readonly TrimEditorModel _m;
    private readonly Func<WaveState?> _wave;
    private double _viewStart, _viewSpan;
    private int _selected, _drag = -1, _hover = -1;
    private bool _panning, _overviewDrag;
    private double _panX, _panStart;
    private double? _cursorTime;
    private (object? Wave, int Width, double From, double To, float[] Data)? _columns;
    private (object? Wave, int Width, float[] Data)? _overview;

    private const double Pad = 14, RulerHeight = 26, OverviewHeight = 46, Gap = 12;
    private static readonly IBrush Back = new SolidColorBrush(Color.Parse("#1B1C21"));
    private static readonly IBrush Ruler = new SolidColorBrush(Color.Parse("#25262D"));
    private static readonly IBrush Dim = new SolidColorBrush(Color.Parse("#8D93A6"), 0.5);
    private static readonly IBrush Kept = new SolidColorBrush(Color.Parse("#BFD6FF"));
    private static readonly IBrush KeptTint = new SolidColorBrush(Color.Parse("#4C8DFF"), 0.18);
    private static readonly IBrush Shade = new SolidColorBrush(Color.Parse("#000000"), 0.38);
    private static readonly IBrush Text = new SolidColorBrush(Color.Parse("#C4C6CE"));
    private static readonly IBrush Faint = new SolidColorBrush(Color.Parse("#8D8F9B"));
    private static readonly IBrush Marker = new SolidColorBrush(Color.Parse("#DADCE3"));
    private static readonly IBrush Locked = new SolidColorBrush(Color.Parse("#E5A24D"));
    private static readonly IBrush Chosen = new SolidColorBrush(Color.Parse("#FFFFFF"));
    private static readonly IPen Major = new Pen(new SolidColorBrush(Color.Parse("#5A5C68")), 1);
    private static readonly IPen Minor = new Pen(new SolidColorBrush(Color.Parse("#3A3C46")), 1);
    private static readonly IPen FrameLine = new Pen(new SolidColorBrush(Color.Parse("#FFFFFF"), 0.07), 1);
    private static readonly IPen HoverPen = new Pen(new SolidColorBrush(Color.Parse("#FFFFFF"), 0.35), 1, DashStyle.Dash);
    private static readonly IPen ViewPen = new Pen(new SolidColorBrush(Color.Parse("#7DBBFF")), 1.5);

    public TrimTimeline(TrimEditorModel model, Func<WaveState?> wave)
    {
        _m = model; _wave = wave;
        Name = "TrimTimeline";
        Focusable = true; ClipToBounds = true; MinHeight = 260;
        Cursor = new Cursor(StandardCursorType.Arrow);
        _viewStart = 0; _viewSpan = Math.Max(0.001, model.Length);
        model.Updated += InvalidateVisual;
    }

    public double ViewStart => _viewStart;
    public double ViewSpan => _viewSpan;
    public int SelectedMarker { get => _selected; set { _selected = value; InvalidateVisual(); } }
    private double Total => Math.Max(0.001, _m.Length);
    private double MinSpan => Math.Min(Total, Math.Max(5 * _m.FrameLength, 0.2));
    private double Left => Pad;
    private double Width => Math.Max(10, Bounds.Width - 2 * Pad);
    private double MainTop => RulerHeight;
    private double MainBottom => Math.Max(MainTop + 60, Bounds.Height - OverviewHeight - Gap - 4);
    private double OverviewTop => MainBottom + Gap;

    public double TimeToX(double t) => Left + (t - _viewStart) / _viewSpan * Width;
    public double XToTime(double x) => _viewStart + (x - Left) / Width * _viewSpan;
    private double OverviewX(double t) => Left + t / Total * Width;

    // ------------------------------------------------------------------ view

    public void SetView(double start, double span)
    {
        span = Math.Clamp(span, MinSpan, Total);
        _viewSpan = span;
        _viewStart = Math.Clamp(start, 0, Math.Max(0, Total - span));
        InvalidateVisual();
    }

    public void FitAll() => SetView(0, Total);

    /// <summary>Shows the kept part with a little room round it.</summary>
    public void ZoomToKept()
    {
        var room = Math.Max(_m.Kept * 0.1, MinSpan * 0.2);
        SetView(_m.Start - room, _m.Kept + 2 * room);
    }

    /// <summary>Centres the view on a time, at the given width (the current one when null).</summary>
    public void CenterOn(double time, double? span = null)
    {
        var s = span ?? _viewSpan;
        SetView(time - Math.Clamp(s, MinSpan, Total) / 2, s);
    }

    public void ZoomAt(double time, double factor)
    {
        var span = Math.Clamp(_viewSpan * factor, MinSpan, Total);
        var f = _viewSpan <= 0 ? 0.5 : (time - _viewStart) / _viewSpan;
        SetView(time - f * span, span);
    }

    // ------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        var size = Bounds.Size;
        ctx.DrawRectangle(Back, null, new Rect(size));
        var top = MainTop; var bottom = MainBottom; var h = bottom - top;
        var wave = _wave();
        var ready = wave is { Phase: WavePhase.Ready, Wave: not null } ? wave.Wave : null;

        // ruler
        ctx.DrawRectangle(Ruler, null, new Rect(0, 0, size.Width, RulerHeight));
        DrawTicks(ctx, top, bottom);

        // sound
        var x0 = Math.Clamp(TimeToX(_m.Start), Left, Left + Width); var x1 = Math.Clamp(TimeToX(_m.End), Left, Left + Width);
        if (ready is not null) DrawWave(ctx, ready, top, h, x0, x1);
        else if (wave is not null)
            Draw(ctx, wave.Phase == WavePhase.Reading ? "Reading the sound…" : wave.Message.Length > 0 ? wave.Message : "No sound to draw.", Faint, Left, top + h / 2 - 8, TextAlignment.Center, Width, 13);
        if (x1 > x0) ctx.DrawRectangle(KeptTint, null, new Rect(x0, top, x1 - x0, h));
        if (x0 > Left) ctx.DrawRectangle(Shade, null, new Rect(Left, top, x0 - Left, h));
        if (x1 < Left + Width) ctx.DrawRectangle(Shade, null, new Rect(x1, top, Left + Width - x1, h));

        // markers
        for (var i = 0; i < 2; i++)
        {
            var t = i == 0 ? _m.Start : _m.End;
            if (t < _viewStart - _viewSpan * 0.001 || t > _viewStart + _viewSpan * 1.001) continue;
            var x = TimeToX(t);
            var locked = i == 0 ? _m.StartLocked : _m.EndLocked;
            IBrush brush = locked ? Locked : (_selected == i || _drag == i || _hover == i) ? Chosen : Marker;
            ctx.DrawRectangle(brush, null, new Rect(x - 1, top - 6, 2, h + 12));
            var flag = new StreamGeometry();
            using (var g = flag.Open())
            {
                var dir = i == 0 ? 1 : -1;
                g.BeginFigure(new Point(x, top - 6), true); g.LineTo(new Point(x + dir * 13, top - 6)); g.LineTo(new Point(x, top + 8)); g.EndFigure(true);
            }
            ctx.DrawGeometry(brush, null, flag);
            var label = _m.Format(t);
            var tw = 8.0 + label.Length * 6.6;
            var lx = i == 0 ? Math.Min(x + 2, size.Width - tw - 2) : Math.Max(x - tw - 2, 2);
            ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#101114"), 0.85), null, new Rect(lx, bottom - 20, tw, 17), 3, 3);
            Draw(ctx, label, brush, lx + 4, bottom - 18, TextAlignment.Left, tw, 11);
        }

        // pointer
        if (_cursorTime is { } c && c >= _viewStart && c <= _viewStart + _viewSpan)
        {
            var x = TimeToX(c);
            ctx.DrawLine(HoverPen, new Point(x, RulerHeight), new Point(x, bottom));
            var label = _m.Fps is > 0 ? $"{_m.Format(c)}  ·  frame {_m.FrameOf(c)}" : _m.Format(c);
            var tw = 12.0 + label.Length * 6.4;
            var lx = Math.Clamp(x + 6, 2, size.Width - tw - 2);
            ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#101114"), 0.9), null, new Rect(lx, 3, tw, 19), 3, 3);
            Draw(ctx, label, Text, lx + 6, 5, TextAlignment.Left, tw, 11.5);
        }

        DrawOverview(ctx, ready, wave);
    }

    private void DrawTicks(DrawingContext ctx, double top, double bottom)
    {
        var frame = _m.FrameLength;
        var pixelsPerSecond = Width / _viewSpan;
        // the first step whose labels do not touch
        var steps = new List<double>();
        if (_m.Fps is > 0) { foreach (var f in new[] { 1, 2, 5, 10 }) steps.Add(f * frame); }
        steps.AddRange(new[] { 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600, 7200 });
        var step = steps.Where(s => s >= frame * 0.99 || _m.Fps is null).OrderBy(s => s).FirstOrDefault(s => s * pixelsPerSecond >= 110);
        if (step <= 0) step = 7200;
        var minor = step / (step >= 1 ? 5 : step <= frame * 1.01 ? 1 : 5);
        if (minor * pixelsPerSecond < 6) minor = step;
        var first = Math.Floor(_viewStart / minor) * minor;
        for (var t = first; t <= _viewStart + _viewSpan + minor; t += minor)
        {
            if (t < -1e-9 || t > Total + 1e-9) continue;
            var x = TimeToX(t);
            if (x < Left - 1 || x > Left + Width + 1) continue;
            var isMajor = Math.Abs(t / step - Math.Round(t / step)) < 1e-6;
            ctx.DrawLine(isMajor ? Major : Minor, new Point(x, RulerHeight - (isMajor ? 10 : 5)), new Point(x, RulerHeight));
            if (isMajor) { ctx.DrawLine(Minor, new Point(x, RulerHeight), new Point(x, bottom)); Draw(ctx, _m.Format(t), Faint, x + 3, 3, TextAlignment.Left, 120, 10.5); }
        }
        if (_m.Fps is > 0 && frame * pixelsPerSecond >= 7)           // zoomed in to single frames: every frame boundary
        {
            var f0 = Math.Max(0, (int)Math.Floor(_viewStart / frame));
            for (var f = f0; f * frame <= _viewStart + _viewSpan + frame && f * frame <= Total + 1e-9; f++)
            {
                var x = TimeToX(f * frame);
                if (x >= Left && x <= Left + Width) ctx.DrawLine(FrameLine, new Point(x, top), new Point(x, bottom));
            }
        }
    }

    private void DrawWave(DrawingContext ctx, Waveform wave, double top, double h, double x0, double x1)
    {
        var width = (int)Math.Max(1, Width);
        if (_columns is not { } c || !ReferenceEquals(c.Wave, wave) || c.Width != width || Math.Abs(c.From - _viewStart) > 1e-9 || Math.Abs(c.To - (_viewStart + _viewSpan)) > 1e-9)
        {
            _columns = (wave, width, _viewStart, _viewStart + _viewSpan, wave.Range(width, _viewStart, _viewStart + _viewSpan));
            c = _columns.Value;
        }
        var scale = wave.Loudest > 0.001f ? 1f / wave.Loudest : 1f;
        var mid = top + h / 2; var half = h / 2 - 22;
        for (var i = 0; i < c.Data.Length; i++)
        {
            var x = Left + i;
            var amp = Math.Max(0.5, c.Data[i] * scale * half);
            ctx.DrawRectangle(x >= x0 && x < x1 ? Kept : Dim, null, new Rect(x, mid - amp, 1, amp * 2));
        }
        ctx.DrawLine(Minor, new Point(Left, mid), new Point(Left + Width, mid));
    }

    private void DrawOverview(DrawingContext ctx, Waveform? ready, WaveState? wave)
    {
        var top = OverviewTop; var h = OverviewHeight;
        ctx.DrawRectangle(Ruler, null, new Rect(Left, top, Width, h), 3, 3);
        if (ready is not null)
        {
            var width = (int)Math.Max(1, Width);
            if (_overview is not { } o || !ReferenceEquals(o.Wave, ready) || o.Width != width) { _overview = (ready, width, ready.Columns(width, Total)); o = _overview.Value; }
            var scale = ready.Loudest > 0.001f ? 1f / ready.Loudest : 1f;
            for (var i = 0; i < o.Data.Length; i++)
            {
                var a = Math.Max(0.5, o.Data[i] * scale * (h / 2 - 3));
                ctx.DrawRectangle(Dim, null, new Rect(Left + i, top + h / 2 - a, 1, a * 2));
            }
        }
        var k0 = OverviewX(_m.Start); var k1 = OverviewX(_m.End);
        if (k1 > k0) ctx.DrawRectangle(KeptTint, null, new Rect(k0, top, k1 - k0, h));
        foreach (var x in new[] { k0, k1 }) ctx.DrawLine(new Pen(Marker, 1), new Point(x, top), new Point(x, top + h));
        var vx0 = OverviewX(_viewStart); var vx1 = OverviewX(_viewStart + _viewSpan);
        ctx.DrawRectangle(null, ViewPen, new Rect(vx0, top + 1, Math.Max(3, vx1 - vx0), h - 2), 2, 2);
    }

    private static void Draw(DrawingContext ctx, string text, IBrush brush, double x, double y, TextAlignment align, double width, double size)
    {
        var t = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, size, brush)
        { TextAlignment = align, MaxTextWidth = Math.Max(1, width), MaxTextHeight = size + 6, Trimming = TextTrimming.CharacterEllipsis };
        ctx.DrawText(t, new Point(x, y));
    }

    // ------------------------------------------------------------------ pointer and keys

    private int MarkerNear(double x)
    {
        var best = -1; var bestDistance = 10.0;
        for (var i = 0; i < 2; i++)
        {
            if (i == 0 ? _m.StartLocked : _m.EndLocked) continue;
            var d = Math.Abs(x - TimeToX(i == 0 ? _m.Start : _m.End));
            if (d <= bestDistance) { best = i; bestDistance = d; }
        }
        return best;
    }

    private int NearestMarker(double t)
    {
        if (_m.StartLocked) return 1;
        if (_m.EndLocked) return 0;
        if (t <= _m.Start) return 0;
        if (t >= _m.End) return 1;
        return Math.Abs(t - _m.Start) <= Math.Abs(t - _m.End) ? 0 : 1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var p = e.GetCurrentPoint(this);
        var pos = e.GetPosition(this);
        if (p.Properties.IsMiddleButtonPressed || p.Properties.IsRightButtonPressed)
        {
            _panning = true; _panX = pos.X; _panStart = _viewStart; e.Pointer.Capture(this); e.Handled = true; return;
        }
        if (!p.Properties.IsLeftButtonPressed) return;
        if (pos.Y >= OverviewTop - 4)
        {
            _overviewDrag = true; e.Pointer.Capture(this);
            CenterOn((pos.X - Left) / Width * Total); e.Handled = true; return;
        }
        if (!_m.CanEdit) return;
        var near = MarkerNear(pos.X);
        _drag = near >= 0 ? near : NearestMarker(XToTime(pos.X));
        _selected = _drag;
        e.Pointer.Capture(this);
        if (near < 0) _m.SetMarker(_drag, XToTime(pos.X), !e.KeyModifiers.HasFlag(KeyModifiers.Alt));
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        _cursorTime = pos.Y < OverviewTop - 4 && pos.X >= Left && pos.X <= Left + Width ? Math.Clamp(XToTime(pos.X), 0, Total) : null;
        if (_panning) { SetView(_panStart - (pos.X - _panX) / Width * _viewSpan, _viewSpan); return; }
        if (_overviewDrag) { CenterOn((pos.X - Left) / Width * Total); return; }
        if (_drag >= 0)
        {
            var t = XToTime(pos.X);
            _m.SetMarker(_drag, t, !e.KeyModifiers.HasFlag(KeyModifiers.Alt));
            var edge = 28.0;                                         // pushing a marker against the edge scrolls the view
            if (pos.X > Left + Width - edge) SetView(_viewStart + _viewSpan * 0.02, _viewSpan);
            else if (pos.X < Left + edge) SetView(_viewStart - _viewSpan * 0.02, _viewSpan);
            return;
        }
        var hover = _m.CanEdit ? MarkerNear(pos.X) : -1;
        if (hover != _hover) { _hover = hover; Cursor = new Cursor(hover >= 0 ? StandardCursorType.SizeWestEast : StandardCursorType.Arrow); }
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _cursorTime = null; _hover = -1; InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _drag = -1; _panning = false; _overviewDrag = false;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var pos = e.GetPosition(this);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y))
        {
            var d = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
            SetView(_viewStart - d * _viewSpan * 0.1, _viewSpan);
        }
        else ZoomAt(XToTime(pos.X), Math.Pow(1.25, -e.Delta.Y));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Control) ? (int)Math.Max(1, Math.Round(_m.Fps ?? 25)) : e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left: _m.Nudge(_selected, -step); KeepVisible(); break;
            case Key.Right: _m.Nudge(_selected, step); KeepVisible(); break;
            case Key.D1 or Key.NumPad1: _selected = 0; break;
            case Key.D2 or Key.NumPad2: _selected = 1; break;
            case Key.Tab: _selected = 1 - _selected; break;
            case Key.OemPlus or Key.Add: ZoomAt(_viewStart + _viewSpan / 2, 0.8); break;
            case Key.OemMinus or Key.Subtract: ZoomAt(_viewStart + _viewSpan / 2, 1.25); break;
            case Key.F: FitAll(); break;
            case Key.K: ZoomToKept(); break;
            case Key.Home: CenterOn(_selected == 0 ? _m.Start : _m.End); break;
            default: return;
        }
        InvalidateVisual();
        e.Handled = true;
    }

    private void KeepVisible()
    {
        var t = _selected == 0 ? _m.Start : _m.End;
        if (t < _viewStart || t > _viewStart + _viewSpan) CenterOn(t);
    }
}
