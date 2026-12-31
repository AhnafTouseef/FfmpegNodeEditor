using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// A picture of what is plugged into a node with a rectangle to drag on it (Crop, Delogo, Drawbox, Pad). It edits the node's own four number
/// settings, so everything else keeps working. Small, inside the node, it is for quick changes; the big editor (double-click, or the icon) shows
/// the same control large, with zoom, pan and a loupe for pixel-exact work.
/// Drag inside the rectangle to move it, drag a handle to resize it, drag on the picture to draw a new one. Shift keeps the proportions (a square
/// when drawing), Alt works from the middle, and edges snap to the picture's edges and middle unless Ctrl is held.
/// </summary>
public sealed class RegionPicker : Control
{
    private readonly NodeViewModel _node;
    private readonly CanvasViewModel _vm;
    private readonly bool _large;
    private RegionState? _state;
    private (double X, double Y, double W, double H) _rect;
    private Bitmap? _bitmap;
    private FrameState? _bitmapFor;
    private double _zoom = 1, _panX, _panY;
    private bool _panning; private Point _panFrom; private double _panX0, _panY0;
    private IDisposable? _group;
    private int _handle = -1;                 // bit flags while resizing: 1 left, 2 right, 4 top, 8 bottom
    private Op _op = Op.None;
    private Point _pressAt; private (double X, double Y, double W, double H) _rectAtPress; private (double X, double Y) _anchor;
    private int _hoverHandle = -1; private bool _hoverInside, _hoverIcon;
    private Point? _pointer;

    private enum Op { None, Move, Resize, Draw }

    private const int L = 1, R = 2, T = 4, B = 8;
    private static readonly IBrush Back = new SolidColorBrush(Color.Parse("#14151A"));
    private static readonly IBrush Shade = new SolidColorBrush(Color.Parse("#000000"), 0.55);
    private static readonly IBrush Faint = new SolidColorBrush(Color.Parse("#8D8F9B"));
    private static readonly IBrush Text = new SolidColorBrush(Color.Parse("#D6DEEB"));

    public RegionPicker(NodeViewModel node, CanvasViewModel vm, bool large)
    {
        _node = node; _vm = vm; _large = large;
        Name = large ? "RegionPickerLarge" : "RegionPicker";
        Focusable = large; ClipToBounds = true;
        if (!large) Height = NodeLayout.RegionRowHeight - 6;
        else MinHeight = 320;
        Refresh();
    }

    /// <summary>Keep the aspect ratio (width / height) while resizing, when set (the big editor's ratio buttons).</summary>
    public double? Ratio { get; set; }
    public RegionState? State => _state;
    public (double X, double Y, double W, double H) Rect => _rect;
    public double Zoom => _zoom;
    public event Action? RectChanged;

    public bool CanEdit => _state is { Enabled: true, InputKnown: true };

    /// <summary>Re-reads the node (when not in the middle of a drag).</summary>
    public void Refresh()
    {
        if (_op != Op.None) return;
        _state = _vm.RegionOf(_node);
        if (_state is { Enabled: true } s) _rect = (s.X, s.Y, s.Width, s.Height);
        if (_node.Frame is { Phase: FramePhase.Ready, Png: { } png } f && !ReferenceEquals(_bitmapFor, f))
        {
            try { _bitmap?.Dispose(); _bitmap = new Bitmap(new MemoryStream(png)); _bitmapFor = f; }
            catch { _bitmap = null; _bitmapFor = f; }
        }
        else if (_node.Frame is not { Phase: FramePhase.Ready }) { if (_bitmap is not null && _node.Frame is null) { _bitmap = null; _bitmapFor = null; } }
        InvalidateVisual();
    }

    public void SetRect(double x, double y, double w, double h)
    {
        if (_state is not { Enabled: true } s) return;
        using var _ = _group is null ? OpenGroup() : null;
        if (_vm.SetRegion(_node, x, y, w, h, s.InputWidth, s.InputHeight) is { } stored) { _rect = stored; RectChanged?.Invoke(); }
        InvalidateVisual();
    }

    /// <summary>True while a window keeps one undo group open around everything the picker does (the big editor), so the picker must not open its own.</summary>
    public bool Grouped { get; set; }
    private IDisposable? OpenGroup() => Grouped ? null : _vm.BeginRegion(_node);

    public void FitView() { _zoom = 1; _panX = _panY = 0; InvalidateVisual(); }

    // ------------------------------------------------------------------ geometry

    private (double Left, double Top, double Right, double Bottom) World()
    {
        var s = _state!;
        var (iw, ih) = (s.InputWidth!.Value, s.InputHeight!.Value);
        if (s.Kind != "pad") return (0, 0, iw, ih);
        return (Math.Min(0, _rect.X), Math.Min(0, _rect.Y), Math.Max(iw, _rect.X + _rect.W), Math.Max(ih, _rect.Y + _rect.H));
    }

    private double Scale()
    {
        var w = World(); var margin = _large ? 36.0 : 14.0;
        var fit = Math.Min((Bounds.Width - 2 * margin) / Math.Max(1, w.Right - w.Left), (Bounds.Height - 2 * margin) / Math.Max(1, w.Bottom - w.Top));
        return Math.Max(0.0001, fit * _zoom);
    }

    private Point Origin()
    {
        var w = World(); var s = Scale();
        var cx = (w.Left + w.Right) / 2; var cy = (w.Top + w.Bottom) / 2;
        return new Point(Bounds.Width / 2 - cx * s + _panX, Bounds.Height / 2 - cy * s + _panY);
    }

    public Point ToScreen(double x, double y) { var o = Origin(); var s = Scale(); return new Point(o.X + x * s, o.Y + y * s); }
    public Point ToPicture(Point p) { var o = Origin(); var s = Scale(); return new Point((p.X - o.X) / s, (p.Y - o.Y) / s); }
    private Rect ScreenRect((double X, double Y, double W, double H) r)
    {
        var a = ToScreen(r.X, r.Y); var b = ToScreen(r.X + r.W, r.Y + r.H);
        return new Rect(a, b);
    }

    private Rect ExpandIcon => new(Bounds.Width - 22, 6, 16, 16);

    // ------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        ctx.DrawRectangle(Back, null, new Rect(Bounds.Size), 4, 4);
        var s = _state;
        if (s is null) return;
        if (!s.InputKnown) { Say(ctx, s.Note, Bounds.Height / 2 - 14); return; }
        var (iw, ih) = (s.InputWidth!.Value, s.InputHeight!.Value);
        var pic = ScreenRect((0, 0, iw, ih));

        if (s.Kind == "pad" && s.Enabled)
        {
            var canvas = ScreenRect(_rect);
            ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#2A3550")), null, canvas);
        }
        if (_bitmap is not null) ctx.DrawImage(_bitmap, new Rect(_bitmap.Size), pic);
        else
        {
            ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#2B2D36")), null, pic);
            var note = _node.Frame is { Message.Length: > 0 } fr ? fr.Message : "Getting a picture…";
            Say(ctx, note, pic.Center.Y - 8, pic.X, pic.Width);
        }
        ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Color.Parse("#FFFFFF"), 0.25), 1), pic);

        if (s.Enabled && _rect.W > 0 && _rect.H > 0) DrawRect(ctx, s, pic);
        if (!s.Enabled && s.Note.Length > 0) Say(ctx, s.Note, Bounds.Height - 22);

        if (!_large && _node.Frame is not null)
        {
            var icon = ExpandIcon;
            var pen = new Pen(_hoverIcon ? Brushes.White : Faint, 1.4);
            ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#101114"), 0.6), null, icon, 3, 3);
            ctx.DrawLine(pen, new Point(icon.Right - 3, icon.Y + 3), new Point(icon.Right - 8, icon.Y + 3)); ctx.DrawLine(pen, new Point(icon.Right - 3, icon.Y + 3), new Point(icon.Right - 3, icon.Y + 8));
            ctx.DrawLine(pen, new Point(icon.Right - 3, icon.Y + 3), new Point(icon.X + 5, icon.Bottom - 5));
            ctx.DrawLine(pen, new Point(icon.X + 3, icon.Bottom - 3), new Point(icon.X + 8, icon.Bottom - 3)); ctx.DrawLine(pen, new Point(icon.X + 3, icon.Bottom - 3), new Point(icon.X + 3, icon.Bottom - 8));
        }
        var label = s.Enabled ? $"x {_rect.X:0}  y {_rect.Y:0}   {_rect.W:0}×{_rect.H:0}" + (s.HasFormula ? "   (formula)" : "") : $"{iw}×{ih}";
        DrawLabel(ctx, label, 6, Bounds.Height - 20);
        if (_large && _op != Op.None && _bitmap is not null && _pointer is { } p) Loupe(ctx, p, iw, ih);
    }

    private void DrawRect(DrawingContext ctx, RegionState s, Rect pic)
    {
        var r = ScreenRect(_rect);
        var accent = s.Kind switch { "cover" => Color.Parse("#FFB454"), "box" => BoxColor(), "pad" => Color.Parse("#7DBBFF"), _ => Color.Parse("#FFFFFF") };
        var pen = new Pen(new SolidColorBrush(accent), 1.6, s.HasFormula ? DashStyle.Dash : null);
        switch (s.Kind)
        {
            case "crop":
                var clip = r.Intersect(pic);
                ctx.DrawRectangle(Shade, null, new Rect(pic.X, pic.Y, pic.Width, Math.Max(0, clip.Y - pic.Y)));
                ctx.DrawRectangle(Shade, null, new Rect(pic.X, clip.Bottom, pic.Width, Math.Max(0, pic.Bottom - clip.Bottom)));
                ctx.DrawRectangle(Shade, null, new Rect(pic.X, clip.Y, Math.Max(0, clip.X - pic.X), clip.Height));
                ctx.DrawRectangle(Shade, null, new Rect(clip.Right, clip.Y, Math.Max(0, pic.Right - clip.Right), clip.Height));
                if (_large || _op != Op.None)
                {
                    var thirds = new Pen(new SolidColorBrush(Color.Parse("#FFFFFF"), 0.3), 1);
                    for (var i = 1; i < 3; i++)
                    {
                        ctx.DrawLine(thirds, new Point(r.X + r.Width * i / 3, r.Y), new Point(r.X + r.Width * i / 3, r.Bottom));
                        ctx.DrawLine(thirds, new Point(r.X, r.Y + r.Height * i / 3), new Point(r.Right, r.Y + r.Height * i / 3));
                    }
                }
                break;
            case "cover":
                ctx.DrawRectangle(new SolidColorBrush(accent, 0.16), null, r);
                using (ctx.PushClip(r))
                {
                    var hatch = new Pen(new SolidColorBrush(accent, 0.45), 1);
                    for (var x = r.X - r.Height; x < r.Right; x += 9) ctx.DrawLine(hatch, new Point(x, r.Bottom), new Point(x + r.Height, r.Y));
                }
                break;
            case "box":
                ctx.DrawRectangle(new SolidColorBrush(accent, 0.12), null, r);
                break;
            case "pad":
                ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Color.Parse("#FFFFFF"), 0.3), 1, DashStyle.Dot), pic);
                break;
        }
        ctx.DrawRectangle(null, pen, r);
        if (_state is { Enabled: true })
            foreach (var (flags, pt) in Handles(r))
            {
                var size = _large ? 9 : 7;
                var active = flags == _handle || flags == _hoverHandle;
                ctx.DrawRectangle(active ? Brushes.White : new SolidColorBrush(Color.Parse("#E8ECF5")), new Pen(Brushes.Black, 1), new Rect(pt.X - size / 2.0, pt.Y - size / 2.0, size, size), 1.5, 1.5);
            }
    }

    private Color BoxColor()
    {
        var text = _vm.RegionColorText(_node);
        return text is not null && Color.TryParse(text.Split('@')[0].Trim(), out var c) ? c : Color.Parse("#FF5A5A");
    }

    private static IEnumerable<(int Flags, Point P)> Handles(Rect r)
    {
        var (mx, my) = (r.X + r.Width / 2, r.Y + r.Height / 2);
        yield return (L | T, new Point(r.X, r.Y)); yield return (T, new Point(mx, r.Y)); yield return (R | T, new Point(r.Right, r.Y));
        yield return (L, new Point(r.X, my)); yield return (R, new Point(r.Right, my));
        yield return (L | B, new Point(r.X, r.Bottom)); yield return (B, new Point(mx, r.Bottom)); yield return (R | B, new Point(r.Right, r.Bottom));
    }

    private void Loupe(DrawingContext ctx, Point p, int iw, int ih)
    {
        var at = ToPicture(p);
        const double size = 132, area = 17;
        var box = new Rect(Bounds.Width - size - 12, 12, size, size);
        var src = new Rect(Math.Clamp(at.X - area / 2, 0, Math.Max(0, iw - area)) * _bitmap!.PixelSize.Width / iw, Math.Clamp(at.Y - area / 2, 0, Math.Max(0, ih - area)) * _bitmap.PixelSize.Height / ih,
            area * _bitmap.PixelSize.Width / iw, area * _bitmap.PixelSize.Height / ih);
        ctx.DrawRectangle(Brushes.Black, null, box.Inflate(2));
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None })) ctx.DrawImage(_bitmap, src, box);
        var cross = new Pen(new SolidColorBrush(Color.Parse("#FF3B6B")), 1);
        ctx.DrawLine(cross, new Point(box.Center.X, box.Y), new Point(box.Center.X, box.Bottom)); ctx.DrawLine(cross, new Point(box.X, box.Center.Y), new Point(box.Right, box.Center.Y));
        ctx.DrawRectangle(null, new Pen(Brushes.White, 1), box);
        DrawLabel(ctx, $"{at.X:0}, {at.Y:0}", box.X, box.Bottom + 4);
    }

    private static void DrawLabel(DrawingContext ctx, string text, double x, double y)
    {
        var t = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Text);
        ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#101114"), 0.8), null, new Rect(x - 3, y - 1, t.Width + 8, t.Height + 3), 3, 3);
        ctx.DrawText(t, new Point(x + 1, y));
    }

    private void Say(DrawingContext ctx, string text, double y, double x = 0, double? width = null)
    {
        var t = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Faint)
        { TextAlignment = TextAlignment.Center, MaxTextWidth = Math.Max(20, (width ?? Bounds.Width) - 20), MaxTextHeight = 80 };
        ctx.DrawText(t, new Point(x + 10, y));
    }

    // ------------------------------------------------------------------ pointer

    private int HandleAt(Point p)
    {
        if (_state is not { Enabled: true } || _rect.W <= 0) return -1;
        var r = ScreenRect(_rect);
        var reach = _large ? 9.0 : 8.0;
        foreach (var (flags, pt) in Handles(r)) if (Math.Abs(p.X - pt.X) <= reach && Math.Abs(p.Y - pt.Y) <= reach) return flags;
        return -1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_large) Focus();
        var p = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;
        if (_large && (props.IsMiddleButtonPressed || props.IsRightButtonPressed))
        {
            _panning = true; _panFrom = p; _panX0 = _panX; _panY0 = _panY; e.Pointer.Capture(this); e.Handled = true; return;
        }
        if (!props.IsLeftButtonPressed || _state is not { InputKnown: true } s) return;
        if (!_large && (ExpandIcon.Inflate(3).Contains(p) || e.ClickCount == 2) && _node.Frame is not null)
        {
            e.Handled = true; _vm.RequestRegionEditor(_node); return;
        }
        if (_large && e.ClickCount == 2 && s.Enabled) { WholePicture(); e.Handled = true; return; }
        if (!s.Enabled) return;
        _pressAt = p; _rectAtPress = _rect; _pointer = p;
        var handle = HandleAt(p);
        var pic = ToPicture(p);
        if (handle > 0) { _op = Op.Resize; _handle = handle; }
        else if (_rect.W > 0 && ScreenRect(_rect).Contains(p)) _op = Op.Move;
        else if (s.Kind != "pad" && ScreenRect((0, 0, s.InputWidth!.Value, s.InputHeight!.Value)).Contains(p)) { _op = Op.Draw; _anchor = (pic.X, pic.Y); }
        else return;
        _group = OpenGroup();
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        _pointer = p;
        if (_panning) { _panX = _panX0 + (p.X - _panFrom.X); _panY = _panY0 + (p.Y - _panFrom.Y); InvalidateVisual(); return; }
        if (_op == Op.None)
        {
            var handle = _state is { Enabled: true } ? HandleAt(p) : -1;
            var inside = handle < 0 && _state is { Enabled: true } && _rect.W > 0 && ScreenRect(_rect).Contains(p);
            var icon = !_large && ExpandIcon.Inflate(3).Contains(p) && _node.Frame is not null;
            if (handle != _hoverHandle || inside != _hoverInside || icon != _hoverIcon)
            {
                (_hoverHandle, _hoverInside, _hoverIcon) = (handle, inside, icon);
                Cursor = new Cursor(icon ? StandardCursorType.Hand : handle switch
                {
                    L or R => StandardCursorType.SizeWestEast, T or B => StandardCursorType.SizeNorthSouth, L | T or R | B => StandardCursorType.TopLeftCorner,
                    R | T or L | B => StandardCursorType.TopRightCorner, _ => inside ? StandardCursorType.SizeAll : StandardCursorType.Cross,
                });
                InvalidateVisual();
            }
            return;
        }
        var s = _state!;
        var scale = Scale();
        var dx = (p.X - _pressAt.X) / scale; var dy = (p.Y - _pressAt.Y) / scale;
        var (iw, ih) = (s.InputWidth!.Value, s.InputHeight!.Value);
        var snap = !e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var near = 6 / scale;
        double Snap(double v, params double[] targets)
        {
            if (!snap) return v;
            foreach (var t in targets) if (Math.Abs(v - t) <= near) return t;
            return v;
        }
        var r0 = _rectAtPress;
        double x, y, w, h;
        if (_op == Op.Move)
        {
            x = r0.X + dx; y = r0.Y + dy; w = r0.W; h = r0.H;
            if (snap)
            {
                var sx = new[] { 0.0, iw / 2.0, (double)iw }; var sy = new[] { 0.0, ih / 2.0, (double)ih };
                x = Nearest(x, x + w, x + w / 2, sx, near, x, w); y = Nearest(y, y + h, y + h / 2, sy, near, y, h);
            }
        }
        else
        {
            double l, t, rr, b;
            if (_op == Op.Draw)
            {
                var pic = ToPicture(p);
                var ax = _anchor.X; var ay = _anchor.Y;
                var px = Math.Clamp(Snap(pic.X, 0, iw, iw / 2.0), 0, iw); var py = Math.Clamp(Snap(pic.Y, 0, ih, ih / 2.0), 0, ih);
                var wdt = px - ax; var hgt = py - ay;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Ratio is not null)
                {
                    var ratio = Ratio ?? 1;
                    var size = Math.Max(Math.Abs(wdt), Math.Abs(hgt) * ratio);
                    wdt = Math.Sign(wdt == 0 ? 1 : wdt) * size; hgt = Math.Sign(hgt == 0 ? 1 : hgt) * size / ratio;
                }
                if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) { l = ax - Math.Abs(wdt); rr = ax + Math.Abs(wdt); t = ay - Math.Abs(hgt); b = ay + Math.Abs(hgt); }
                else { l = Math.Min(ax, ax + wdt); rr = Math.Max(ax, ax + wdt); t = Math.Min(ay, ay + hgt); b = Math.Max(ay, ay + hgt); }
            }
            else
            {
                (l, t, rr, b) = (r0.X, r0.Y, r0.X + r0.W, r0.Y + r0.H);
                var fromMiddle = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
                if ((_handle & L) != 0) { l = Snap(l + dx, 0, iw / 2.0); if (fromMiddle) rr = r0.X + r0.W - (l - r0.X); }
                if ((_handle & R) != 0) { rr = Snap(rr + dx, iw, iw / 2.0); if (fromMiddle) l = r0.X - (rr - (r0.X + r0.W)); }
                if ((_handle & T) != 0) { t = Snap(t + dy, 0, ih / 2.0); if (fromMiddle) b = r0.Y + r0.H - (t - r0.Y); }
                if ((_handle & B) != 0) { b = Snap(b + dy, ih, ih / 2.0); if (fromMiddle) t = r0.Y - (b - (r0.Y + r0.H)); }
                var ratio = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? r0.W / Math.Max(1, r0.H) : Ratio;
                if (ratio is { } k && k > 0)
                {
                    var wNow = rr - l; var hNow = b - t;
                    var horizontal = (_handle & (L | R)) != 0; var vertical = (_handle & (T | B)) != 0;
                    if (horizontal && !vertical) { var nh = wNow / k; var mid = (t + b) / 2; t = mid - nh / 2; b = mid + nh / 2; }
                    else if (vertical && !horizontal) { var nw = hNow * k; var mid = (l + rr) / 2; l = mid - nw / 2; rr = mid + nw / 2; }
                    else
                    {
                        var nh = Math.Max(wNow / k, 1);
                        if ((_handle & T) != 0) t = b - nh; else b = t + nh;
                    }
                }
                if (rr < l) (l, rr) = (rr, l);
                if (b < t) (t, b) = (b, t);
            }
            x = l; y = t; w = Math.Max(2, rr - l); h = Math.Max(2, b - t);
        }
        if (s.Kind == "pad")
        {
            // the canvas always holds the whole picture
            if (_op == Op.Move) { x = Math.Clamp(x, iw - w, 0); y = Math.Clamp(y, ih - h, 0); }
            else { var r = Math.Max(x + w, iw); var bt = Math.Max(y + h, ih); x = Math.Min(x, 0); y = Math.Min(y, 0); w = r - x; h = bt - y; }
        }
        SetRect(x, y, w, h);
    }

    /// <summary>The position that puts the first of the near edges (start, end or middle) exactly on a target, when one is close.</summary>
    private static double Nearest(double start, double end, double mid, double[] targets, double near, double current, double size)
    {
        foreach (var t in targets)
        {
            if (Math.Abs(start - t) <= near) return t;
            if (Math.Abs(end - t) <= near) return t - size;
            if (Math.Abs(mid - t) <= near) return t - size / 2;
        }
        return current;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _panning = false;
        if (_op != Op.None)
        {
            _op = Op.None; _handle = -1;
            _group?.Dispose(); _group = null;
            e.Pointer.Capture(null);
            Refresh();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_op != Op.None) return;
        _hoverHandle = -1; _hoverInside = false; _hoverIcon = false; _pointer = null; InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!_large || _state is not { InputKnown: true }) return;
        var p = e.GetPosition(this);
        var before = ToPicture(p);
        _zoom = Math.Clamp(_zoom * Math.Pow(1.25, e.Delta.Y), 0.2, 64);
        var after = ToScreen(before.X, before.Y);                       // keep the picture point under the pointer where it was
        _panX += p.X - after.X; _panY += p.Y - after.Y;
        InvalidateVisual();
        e.Handled = true;
    }

    // ------------------------------------------------------------------ keys and shortcuts

    public void WholePicture()
    {
        if (_state is not { Enabled: true } s) return;
        using var group = OpenGroup();
        SetRect(0, 0, s.InputWidth!.Value, s.InputHeight!.Value);
    }

    /// <summary>Centres the rectangle on the picture, along one or both directions.</summary>
    public void Centre(bool horizontal, bool vertical)
    {
        if (_state is not { Enabled: true } s) return;
        var (iw, ih) = (s.InputWidth!.Value, s.InputHeight!.Value);
        var x = horizontal ? (iw - _rect.W) / 2 : _rect.X;
        var y = vertical ? (ih - _rect.H) / 2 : _rect.Y;
        if (s.Kind == "pad") { x = horizontal ? -(_rect.W - iw) / 2 : _rect.X; y = vertical ? -(_rect.H - ih) / 2 : _rect.Y; }
        using var group = OpenGroup();
        SetRect(x, y, _rect.W, _rect.H);
    }

    /// <summary>Makes the rectangle this shape (width / height), keeping its centre, as large as fits.</summary>
    public void ApplyRatio(double ratio)
    {
        if (_state is not { Enabled: true } s || ratio <= 0) return;
        var (iw, ih) = (s.InputWidth!.Value, s.InputHeight!.Value);
        var (cx, cy) = (_rect.X + _rect.W / 2, _rect.Y + _rect.H / 2);
        var w = _rect.W; var h = w / ratio;
        if (s.Kind != "pad") { if (h > ih) { h = ih; w = h * ratio; } if (w > iw) { w = iw; h = w / ratio; } }
        using var group = OpenGroup();
        SetRect(cx - w / 2, cy - h / 2, w, h);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!_large || _state is not { Enabled: true }) return;
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        var grow = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var (dx, dy) = e.Key switch { Key.Left => (-step, 0), Key.Right => (step, 0), Key.Up => (0, -step), Key.Down => (0, step), _ => (0, 0) };
        if (dx != 0 || dy != 0)
        {
            using var group = OpenGroup();
            if (grow) SetRect(_rect.X, _rect.Y, _rect.W + dx, _rect.H + dy); else SetRect(_rect.X + dx, _rect.Y + dy, _rect.W, _rect.H);
            e.Handled = true;
        }
        else if (e.Key == Key.F) { FitView(); e.Handled = true; }
        else if (e.Key == Key.C) { Centre(true, true); e.Handled = true; }
    }
}
