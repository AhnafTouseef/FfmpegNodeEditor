using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using NodeEditor.Presentation.Playback;

namespace NodeEditor.App;

/// <summary>
/// Shows the pictures the player delivers. One picture is shown to fit; two pictures (comparison) are shown either as
/// a movable split (left half "before", right half "after") or side by side.
/// </summary>
public sealed class VideoView : Control
{
    private readonly WriteableBitmap?[] _bitmaps = new WriteableBitmap?[2];
    private PreviewViewModel? _vm;
    private int _repaintPending;
    private bool _draggingSplit;

    public event Action? DoubleClicked;
    public event Action? Clicked;

    public VideoView() { Focusable = true; }

    public bool HasPicture => _bitmaps[0] is not null;
    public bool HasSecondPicture => _bitmaps[1] is not null;

    public void Attach(PreviewViewModel vm)
    {
        if (_vm is not null)
        {
            _vm.FrameReady -= OnFrame; _vm.MediaChanged -= OnMediaChanged; _vm.PropertyChanged -= OnVmChanged;
        }
        _vm = vm;
        vm.FrameReady += OnFrame; vm.MediaChanged += OnMediaChanged; vm.PropertyChanged += OnVmChanged;
    }

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PreviewViewModel.CompareMode) or nameof(PreviewViewModel.SplitFraction) or nameof(PreviewViewModel.SlotCount))
            Dispatcher.UIThread.Post(InvalidateVisual);
    }

    private void OnMediaChanged()
    {
        Dispatcher.UIThread.Post(() => { _bitmaps[0] = null; _bitmaps[1] = null; InvalidateVisual(); });
    }

    // Called from the player's worker thread.
    private void OnFrame(int slot, FrameData f)
    {
        if (slot is < 0 or > 1) return;
        var bmp = _bitmaps[slot];
        if (bmp is null || bmp.PixelSize.Width != f.Width || bmp.PixelSize.Height != f.Height)
        {
            bmp = new WriteableBitmap(new PixelSize(f.Width, f.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            _bitmaps[slot] = bmp;
        }
        using (var fb = bmp.Lock())
        {
            var rowBytes = f.Width * 4;
            if (fb.RowBytes == rowBytes) Marshal.Copy(f.Bgra, 0, fb.Address, rowBytes * f.Height);
            else for (var y = 0; y < f.Height; y++) Marshal.Copy(f.Bgra, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
        }
        if (Interlocked.Exchange(ref _repaintPending, 1) == 0)
            Dispatcher.UIThread.Post(() => { Interlocked.Exchange(ref _repaintPending, 0); InvalidateVisual(); }, DispatcherPriority.Render);
    }

    private static Rect Fit(Size source, Rect cell)
    {
        if (source.Width <= 0 || source.Height <= 0) return cell;
        var scale = Math.Min(cell.Width / source.Width, cell.Height / source.Height);
        var w = source.Width * scale; var h = source.Height * scale;
        return new Rect(cell.X + (cell.Width - w) / 2, cell.Y + (cell.Height - h) / 2, w, h);
    }

    private Rect ImageRect()
    {
        var first = _bitmaps[0];
        var bounds = new Rect(Bounds.Size);
        if (first is null) return bounds;
        if (_vm is { CompareMode: CompareMode.SideBySide } && _bitmaps[1] is not null)
            return Fit(new Size(first.PixelSize.Width * 2, first.PixelSize.Height), bounds);
        return Fit(new Size(first.PixelSize.Width, first.PixelSize.Height), bounds);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Black, bounds);
        var a = _bitmaps[0]; var b = _bitmaps[1];
        if (a is null)
        {
            DrawLabel(context, "Nothing playing. Plug a socket into a Viewer node (Ctrl+Shift+click a node does it).", bounds.Center, 0.6);
            return;
        }

        if (b is null)
        {
            var dest = Fit(new Size(a.PixelSize.Width, a.PixelSize.Height), bounds);
            context.DrawImage(a, new Rect(a.Size), dest);
            return;
        }

        if (_vm?.CompareMode == CompareMode.SideBySide)
        {
            var left = new Rect(bounds.X, bounds.Y, bounds.Width / 2 - 1, bounds.Height);
            var right = new Rect(bounds.X + bounds.Width / 2 + 1, bounds.Y, bounds.Width / 2 - 1, bounds.Height);
            var da = Fit(new Size(a.PixelSize.Width, a.PixelSize.Height), left);
            var db = Fit(new Size(b.PixelSize.Width, b.PixelSize.Height), right);
            context.DrawImage(a, new Rect(a.Size), da);
            context.DrawImage(b, new Rect(b.Size), db);
            DrawLabel(context, "A  before", new Point(da.X + 40, da.Y + 14), 0.9);
            DrawLabel(context, "B  after", new Point(db.X + 36, db.Y + 14), 0.9);
        }
        else
        {
            var dest = Fit(new Size(a.PixelSize.Width, a.PixelSize.Height), bounds);
            var splitX = dest.X + dest.Width * (_vm?.SplitFraction ?? 0.5);
            context.DrawImage(a, new Rect(a.Size), dest);
            using (context.PushClip(new Rect(splitX, dest.Y, Math.Max(0, dest.Right - splitX), dest.Height)))
                context.DrawImage(b, new Rect(b.Size), dest);
            context.DrawLine(new Pen(Brushes.White, 2), new Point(splitX, dest.Y), new Point(splitX, dest.Bottom));
            context.DrawEllipse(Brushes.White, null, new Point(splitX, dest.Center.Y), 9, 9);
            DrawLabel(context, "A  before", new Point(dest.X + 44, dest.Y + 14), 0.9);
            DrawLabel(context, "B  after", new Point(dest.Right - 40, dest.Y + 14), 0.9);
        }
    }

    private static void DrawLabel(DrawingContext context, string text, Point center, double opacity)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 13, Brushes.White);
        var origin = new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2);
        var pad = new Rect(origin.X - 6, origin.Y - 2, ft.Width + 12, ft.Height + 4);
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(120 * opacity), 0, 0, 0)), null, pad, 4, 4);
        context.DrawText(ft, origin);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();                       // the player's keys (J K L, arrows, 0-9, M, F…) work while the picture has the keyboard
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) { DoubleClicked?.Invoke(); return; }
        if (_vm is { CompareMode: CompareMode.Split } && _bitmaps[1] is not null)
        {
            _draggingSplit = true; e.Pointer.Capture(this); MoveSplit(e.GetPosition(this));
            return;
        }
        Clicked?.Invoke();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_draggingSplit) MoveSplit(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_draggingSplit) { _draggingSplit = false; e.Pointer.Capture(null); }
    }

    private void MoveSplit(Point p)
    {
        if (_vm is null) return;
        var rect = ImageRect();
        if (rect.Width > 0) _vm.SplitFraction = (p.X - rect.X) / rect.Width;
    }
}
