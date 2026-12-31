using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using NodeEditor.Presentation;

namespace NodeEditor.App;

public enum PictureShow { After, Before, Split }

/// <summary>A still picture that fits its box: wheel zooms, middle-drag pans, double-click fits again. Can show the picture before and after an effect, or both split by a line you drag.</summary>
public sealed class FramePicture : Control
{
    private Bitmap? _before, _after;
    private FrameState? _beforeFor, _afterFor;
    private double _zoom = 1, _panX, _panY, _split = 0.5;
    private bool _panning, _draggingSplit; private Point _from; private double _px, _py;
    private string _noteBefore = "", _noteAfter = "";

    public FramePicture() { ClipToBounds = true; Name = "FramePicture"; }

    public PictureShow Show { get => _show; set { _show = value; InvalidateVisual(); } }
    private PictureShow _show = PictureShow.After;
    public double SplitAt => _split;
    public double Zoom => _zoom;
    public bool HasAfter => _after is not null;
    public bool HasBefore => _before is not null;
    public string Note => _noteAfter;

    public void Set(FrameState? before, FrameState? after)
    {
        Take(before, ref _before, ref _beforeFor, ref _noteBefore);
        Take(after, ref _after, ref _afterFor, ref _noteAfter);
        InvalidateVisual();
    }

    private static void Take(FrameState? state, ref Bitmap? bitmap, ref FrameState? marker, ref string note)
    {
        note = state switch { null => "", { Phase: FramePhase.Reading } => "Getting a picture…", { Phase: FramePhase.Message } s => s.Message, _ => "" };
        if (state is { Phase: FramePhase.Ready, Png: { } png } && !ReferenceEquals(marker, state))
        {
            try { bitmap?.Dispose(); bitmap = new Bitmap(new MemoryStream(png)); } catch { bitmap = null; }
            marker = state;
        }
        else if (state is null or { Phase: FramePhase.Message }) { bitmap = null; marker = null; }
        // while a new picture is being made the old one stays
    }

    public void Fit() { _zoom = 1; _panX = _panY = 0; InvalidateVisual(); }

    private Rect Area()
    {
        var bmp = _after ?? _before;
        if (bmp is null) return default;
        var margin = 8.0;
        var fit = Math.Min((Bounds.Width - 2 * margin) / bmp.Size.Width, (Bounds.Height - 2 * margin) / bmp.Size.Height);
        var scale = Math.Max(0.0001, fit * _zoom);
        var w = bmp.Size.Width * scale; var h = bmp.Size.Height * scale;
        return new Rect((Bounds.Width - w) / 2 + _panX, (Bounds.Height - h) / 2 + _panY, w, h);
    }

    public override void Render(DrawingContext ctx)
    {
        ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#101114")), null, new Rect(Bounds.Size), 4, 4);
        var area = Area();
        var font = Typeface.Default;
        if (area.Width <= 0)
        {
            var text = _noteAfter.Length > 0 ? _noteAfter : _noteBefore.Length > 0 ? _noteBefore : "No picture yet.";
            var t = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, font, 13, new SolidColorBrush(Color.Parse("#8D8F9B")))
            { TextAlignment = TextAlignment.Center, MaxTextWidth = Math.Max(20, Bounds.Width - 40) };
            ctx.DrawText(t, new Point(20, Bounds.Height / 2 - 10));
            return;
        }
        void Draw(Bitmap? bmp, Rect clip)
        {
            if (bmp is null) return;
            using (ctx.PushClip(clip)) ctx.DrawImage(bmp, new Rect(bmp.Size), area);
        }
        var before = _before ?? _after; var after = _after ?? _before;
        switch (_show)
        {
            case PictureShow.Before: Draw(before, new Rect(Bounds.Size)); break;
            case PictureShow.After: Draw(after, new Rect(Bounds.Size)); break;
            default:
                var x = area.X + area.Width * _split;
                Draw(before, new Rect(0, 0, x, Bounds.Height)); Draw(after, new Rect(x, 0, Math.Max(0, Bounds.Width - x), Bounds.Height));
                ctx.DrawLine(new Pen(Brushes.White, 1.5), new Point(x, area.Y), new Point(x, area.Bottom));
                ctx.DrawEllipse(new SolidColorBrush(Color.Parse("#14151A")), new Pen(Brushes.White, 1.5), new Point(x, area.Center.Y), 8, 8);
                break;
        }
        void Tag(string label, double x)
        {
            var t = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, font, 12, Brushes.White);
            ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#101114"), 0.75), null, new Rect(x, 8, t.Width + 12, t.Height + 6), 4, 4);
            ctx.DrawText(t, new Point(x + 6, 11));
        }
        if (_show == PictureShow.Split) { Tag("Before", 10); Tag("After", Bounds.Width - 70); }
        else Tag(_show == PictureShow.Before ? "Before" : "After", 10);
        if (_noteAfter.Length > 0 && _show != PictureShow.Before)
        {
            var t = new FormattedText(_noteAfter, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, font, 11.5, new SolidColorBrush(Color.Parse("#FFB454")));
            ctx.DrawText(t, new Point(10, Bounds.Height - 22));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this); var props = e.GetCurrentPoint(this).Properties;
        if (e.ClickCount == 2) { Fit(); return; }
        if (props.IsMiddleButtonPressed || props.IsRightButtonPressed) { _panning = true; _from = p; _px = _panX; _py = _panY; e.Pointer.Capture(this); return; }
        if (props.IsLeftButtonPressed && _show == PictureShow.Split) { _draggingSplit = true; e.Pointer.Capture(this); Move(p); }
        else if (props.IsLeftButtonPressed && _zoom > 1) { _panning = true; _from = p; _px = _panX; _py = _panY; e.Pointer.Capture(this); }
    }

    private void Move(Point p) { var a = Area(); if (a.Width > 0) { _split = Math.Clamp((p.X - a.X) / a.Width, 0, 1); InvalidateVisual(); } }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_draggingSplit) Move(p);
        else if (_panning) { _panX = _px + p.X - _from.X; _panY = _py + p.Y - _from.Y; InvalidateVisual(); }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); _panning = _draggingSplit = false; e.Pointer.Capture(null); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var p = e.GetPosition(this); var a = Area();
        if (a.Width <= 0) return;
        var rel = new Point((p.X - a.X) / a.Width, (p.Y - a.Y) / a.Height);
        _zoom = Math.Clamp(_zoom * Math.Pow(1.25, e.Delta.Y), 1, 32);
        var b = Area();
        _panX += p.X - (b.X + rel.X * b.Width); _panY += p.Y - (b.Y + rel.Y * b.Height);
        if (_zoom <= 1.0001) { _panX = _panY = 0; }
        InvalidateVisual(); e.Handled = true;
    }
}
