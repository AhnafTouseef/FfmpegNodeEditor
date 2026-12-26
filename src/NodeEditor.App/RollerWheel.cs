using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// One roller column: a section of a belt that turns round a cylinder. Values sit on the surface at equal angles, so the one in line faces you
/// full size and sharp, and the ones above and below tip away, shrink and fade the way they would on a real drum. Drag it to turn it, flick it
/// and it carries on turning and slows by friction, then settles exactly on a value. The motion itself is <see cref="RollerPhysics"/>.
/// Reusable for any whole-number column: set the range, whether it wraps, and how a value is written.
/// </summary>
public sealed class RollerWheel : Control
{
    private const double RowHeight = 22;                          // arc length of one value on the surface
    private const double StepAngle = Math.PI / 6.4;               // angle between two neighbouring values on the drum
    private static readonly double Radius = RowHeight / StepAngle;

    private static readonly Typeface Regular = new(FontFamily.Default, FontStyle.Normal, FontWeight.Normal);
    private static readonly Typeface Strong = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Color Dim = Color.Parse("#8E93A6"), Bright = Color.Parse("#F2F4FA"), Accent = Color.Parse("#4C8DFF");

    private bool _animating;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _last;
    private double _pressY, _lastY, _lastMove;
    private int _announced;
    private bool _userTouched;

    public RollerWheel(int minimum, int maximum, bool wrap, string format, string label)
    {
        Physics = new RollerPhysics(minimum, maximum, wrap);
        Format = format; Label = label;
        Focusable = true; ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
        Height = 96; MinWidth = 26;
        DetachedFromVisualTree += (_, _) => _animating = false;
        _announced = Physics.Value;
    }

    public RollerPhysics Physics { get; }
    public string Format { get; }
    public string Label { get; }

    /// <summary>The value in line with the middle right now (the nearest one while it is turning).</summary>
    public int Value => Physics.Value;

    /// <summary>True while the user is turning it or it is still coasting or settling from that.</summary>
    public bool IsBusy => Physics.IsDragging || (_userTouched && !Physics.IsSettled);

    /// <summary>Raised when the value in line changes (second argument false while it is still turning), and once more (true) when it has come to rest after the user turned it.</summary>
    public event Action<int, bool>? ValueChanged;

    /// <summary>Sets the value from outside (typing, a connected socket): the belt turns to it by itself, and no event is raised.</summary>
    public void Show(int value, bool animate)
    {
        if (IsBusy) return;
        if (animate && IsVisible && VisualRoot is not null) { Physics.GlideTo(value); StartTimer(); }
        else { Physics.Set(value); InvalidateVisual(); }
        _announced = Physics.Wrap ? Physics.ValueAt(Physics.Position) : Math.Clamp(value, Physics.Minimum, Physics.Maximum);
    }

    /// <summary>Keeps the belt moving: one step per frame the screen draws (so it is as smooth as the display, and still while nothing moves).</summary>
    private void StartTimer()
    {
        if (_animating) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _animating = true; _last = _clock.Elapsed.TotalSeconds;
        top.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan _)
    {
        if (!_animating) return;
        var now = _clock.Elapsed.TotalSeconds; var dt = now - _last; _last = now;
        var moving = Physics.Step(dt);
        Announce(false);
        InvalidateVisual();
        if (moving && TopLevel.GetTopLevel(this) is { } top) { top.RequestAnimationFrame(OnFrame); return; }
        _animating = false;
        Announce(true);
    }

    private void Announce(bool final)
    {
        var v = Physics.Value;
        if (_userTouched && (v != _announced)) { _announced = v; ValueChanged?.Invoke(v, false); }
        if (final && _userTouched) { _userTouched = false; ValueChanged?.Invoke(v, true); }
        else if (final) _announced = v;
    }

    // ------------------------------------------------------------------ pointer and keys

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        e.Pointer.Capture(this);
        _userTouched = true;
        _pressY = _lastY = e.GetPosition(this).Y; _lastMove = _clock.Elapsed.TotalSeconds;
        Physics.BeginDrag();
        _animating = false;
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!Physics.IsDragging) return;
        var y = e.GetPosition(this).Y; var now = _clock.Elapsed.TotalSeconds;
        Physics.DragBy(-(y - _lastY) / RowHeight, now - _lastMove);
        _lastY = y; _lastMove = now;
        Announce(false);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!Physics.IsDragging) return;
        e.Pointer.Capture(null);
        // Time passed since the last movement counts: holding still before letting go is "put down", not "throw".
        var idle = _clock.Elapsed.TotalSeconds - _lastMove;
        if (idle > 0.06) Physics.DragBy(0, idle);                // a short lag between the last movement and letting go is still part of the flick
        Physics.Release();
        StartTimer();
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Math.Abs(e.Delta.Y) < 0.01) return;
        _userTouched = true;
        Physics.NudgeBy(e.Delta.Y > 0 ? -1 : 1);
        StartTimer();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.Key switch { Key.Up => 1, Key.Down => -1, Key.PageUp => 10, Key.PageDown => -10, _ => 0 };
        if (step == 0) return;
        _userTouched = true;
        Physics.NudgeBy(-step);      // "up" moves to the smaller value, as on a belt that is turned upwards
        StartTimer();
        e.Handled = true;
    }

    // ------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width; var h = Bounds.Height; var cy = h / 2;
        ctx.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));      // the whole column takes the pointer
        var focus = IsFocused;

        // What faces you: two hairlines, no box.
        var line = new Pen(new SolidColorBrush(Accent, focus ? 0.75 : 0.38), 1);
        ctx.DrawLine(line, new Point(4, cy - RowHeight / 2), new Point(w - 4, cy - RowHeight / 2));
        ctx.DrawLine(line, new Point(4, cy + RowHeight / 2), new Point(w - 4, cy + RowHeight / 2));

        var pos = Physics.Position;
        var from = (int)Math.Floor(pos) - 4;
        // The belt's ridges, following the curve of the drum on both sides.
        for (var i = from; i <= from + 9; i++)
        {
            var th = (i + 0.5 - pos) * StepAngle;
            if (Math.Abs(th) >= Math.PI / 2 - 0.05) continue;
            var c = Math.Cos(th); var y = cy + Radius * Math.Sin(th);
            var pen = new Pen(new SolidColorBrush(Dim, 0.5 * c * c), 1);
            var len = 2 + 3.5 * c;
            ctx.DrawLine(pen, new Point(1, y), new Point(1 + len, y));
            ctx.DrawLine(pen, new Point(w - 1 - len, y), new Point(w - 1, y));
        }

        for (var i = from; i <= from + 9; i++)
        {
            if (!Physics.Wrap && (i < Physics.Minimum || i > Physics.Maximum)) continue;
            var d = i - pos; var th = d * StepAngle;
            if (Math.Abs(th) >= Math.PI / 2 - 0.04) continue;
            var c = Math.Cos(th); var y = cy + Radius * Math.Sin(th);
            var near = Math.Clamp(1 - Math.Abs(d), 0, 1);
            var colour = Blend(Dim, Bright, near * near);
            var text = new FormattedText(Physics.ValueAt(i).ToString(Format, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, near > 0.5 ? Strong : Regular, 15.5, new SolidColorBrush(colour, Math.Pow(c, 2.2)));
            // Seen on a drum: squashed in height by cos(angle), a little narrower, centred on its place on the curve.
            var m = Matrix.CreateScale(0.8 + 0.2 * c, Math.Max(0.02, c)) * Matrix.CreateTranslation(w / 2, y);
            using (ctx.PushTransform(m)) ctx.DrawText(text, new Point(-text.Width / 2, -text.Height / 2));
        }
    }

    private static Color Blend(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
