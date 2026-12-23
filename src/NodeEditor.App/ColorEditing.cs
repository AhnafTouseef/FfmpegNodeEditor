using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using NodeEditor.Core.Nodes;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>Reading and writing the colours FFmpeg settings hold (names, 0xRRGGBB, @opacity, RRGGBB), and the colour wheel popup.</summary>
public static class ColorEditing
{
    /// <summary>Understands "red", "0xFF8800", "#FF8800", "FF8800" and any of them followed by @0.5. False for text that is not a colour.</summary>
    public static bool TryParse(string? text, out Color colour, out double alpha)
    {
        colour = Colors.Black; alpha = 1;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        var at = t.IndexOf('@');
        if (at >= 0)
        {
            if (!double.TryParse(t[(at + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out alpha)) return false;
            alpha = Math.Clamp(alpha, 0, 1);
            t = t[..at];
        }
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        else if (t.StartsWith('#')) t = t[1..];
        if (t.Length is 6 or 8 && t.All(Uri.IsHexDigit))
        {
            var rgb = uint.Parse(t[..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            colour = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            if (t.Length == 8) alpha = int.Parse(t[6..], NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return true;
        }
        return Color.TryParse(t, out colour) && (colour = Color.FromRgb(colour.R, colour.G, colour.B)) == colour;
    }

    /// <summary>The text for a colour in the style the field wants: 0xRRGGBB (with @opacity when see-through), or RRGGBB.</summary>
    public static string Format(Color c, double alpha, ColorStyle style)
    {
        var hex = $"{c.R:X2}{c.G:X2}{c.B:X2}";
        if (style == ColorStyle.Hex6) return hex;
        return alpha >= 0.995 ? "0x" + hex : $"0x{hex}@{Math.Round(alpha, 2).ToString("0.##", CultureInfo.InvariantCulture)}";
    }

    public static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b)); var min = Math.Min(r, Math.Min(g, b)); var d = max - min;
        double h = 0;
        if (d > 0)
        {
            if (max == r) h = ((g - b) / d) % 6; else if (max == g) h = (b - r) / d + 2; else h = (r - g) / d + 4;
            h *= 60; if (h < 0) h += 360;
        }
        return (h, max <= 0 ? 0 : d / max, max);
    }

    public static Color FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360; s = Math.Clamp(s, 0, 1); v = Math.Clamp(v, 0, 1);
        var c = v * s; var x = c * (1 - Math.Abs(h / 60 % 2 - 1)); var m = v - c;
        (double r, double g, double b) = h switch { < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x), < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x) };
        byte B(double u) => (byte)Math.Round((u + m) * 255);
        return Color.FromRgb(B(r), B(g), B(b));
    }

    /// <summary>The colour field of a node or the properties panel: the text box, a swatch that shows the colour, and the wheel that opens from it.</summary>
    public static Control Wrap(TextBox box, SettingViewModel s, List<Action> cleanup)
    {
        var swatch = new Button
        {
            Name = "ColorSwatch", Width = SettingEditors.ControlHeight, Height = SettingEditors.ControlHeight, MinHeight = 0, Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 3, 0), CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.Parse("#6A6C78")),
        };
        ToolTip.SetTip(swatch, "Pick a colour with the colour wheel.");

        void ShowColour()
        {
            if (TryParse(s.Text, out var c, out var a)) { swatch.Background = new SolidColorBrush(c, a); swatch.Content = null; }
            else { swatch.Background = Brushes.Transparent; swatch.Content = new TextBlock { Text = "?", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; }
        }
        void OnChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(SettingViewModel.Text) or null) ShowColour(); }
        s.PropertyChanged += OnChanged;
        cleanup.Add(() => s.PropertyChanged -= OnChanged);
        ShowColour();

        IDisposable? scope = null;
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft, ShowMode = FlyoutShowMode.Standard };
        flyout.Content = BuildPicker(s);
        flyout.Opened += (_, _) => scope = s.BeginSlide();                 // everything done in the popup is one undo step
        flyout.Closed += (_, _) => { scope?.Dispose(); scope = null; ShowColour(); };
        swatch.Flyout = flyout;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(swatch);
        Grid.SetColumn(box, 1); grid.Children.Add(box);
        // the text box is first for callers that look for "the editor"; the swatch is added after it
        grid.Children.Remove(box); grid.Children.Insert(0, box);
        return grid;
    }

    private static Control BuildPicker(SettingViewModel s)
    {
        var start = TryParse(s.Text, out var c0, out var a0) ? (c0, a0) : (Colors.White, 1.0);
        var (h, sat, val) = ToHsv(start.Item1);
        var alpha = start.Item2;
        var allowAlpha = s.ColorStyle == ColorStyle.Ffmpeg;

        var wheel = new ColorWheel { Hue = h, Saturation = sat, Brightness = val, Width = 170, Height = 170, HorizontalAlignment = HorizontalAlignment.Center };
        var hex = new TextBox { MinHeight = 0, Height = 26, FontSize = 12, Padding = new Thickness(6, 0), VerticalContentAlignment = VerticalAlignment.Center, Name = "ColorHex" };
        var valueSlider = new Slider { Minimum = 0, Maximum = 1, Value = val, Height = 22, Name = "ColorValue" };
        var alphaSlider = new Slider { Minimum = 0, Maximum = 1, Value = alpha, Height = 22, Name = "ColorAlpha", IsVisible = allowAlpha };
        var busy = false;

        void Push()
        {
            var col = FromHsv(wheel.Hue, wheel.Saturation, valueSlider.Value);
            var text = Format(col, allowAlpha ? alphaSlider.Value : 1, s.ColorStyle);
            busy = true; hex.Text = text; busy = false;
            s.Text = text;
        }
        wheel.Changed += () =>
        {
            if (busy) return;
            if (valueSlider.Value < 0.05) { busy = true; valueSlider.Value = 1; wheel.Brightness = 1; busy = false; }     // picking a hue from black would give black again
            Push();
        };
        valueSlider.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty && !busy) { wheel.Brightness = valueSlider.Value; Push(); } };
        alphaSlider.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty && !busy) Push(); };
        hex.Text = Format(FromHsv(h, sat, val), alpha, s.ColorStyle);
        hex.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (TryParse(hex.Text, out var c, out var a))
            {
                var (hh, ss, vv) = ToHsv(c);
                busy = true; wheel.Hue = hh; wheel.Saturation = ss; wheel.Brightness = vv; valueSlider.Value = vv; if (allowAlpha) alphaSlider.Value = a; busy = false;
                s.Text = hex.Text!.Trim();
            }
            e.Handled = true;
        };

        var panel = new StackPanel { Spacing = 6, Width = 186, Margin = new Thickness(4) };
        panel.Children.Add(wheel);
        panel.Children.Add(new TextBlock { Text = "Brightness", FontSize = 11, Opacity = 0.75 });
        panel.Children.Add(valueSlider);
        if (allowAlpha) { panel.Children.Add(new TextBlock { Text = "Opacity", FontSize = 11, Opacity = 0.75 }); panel.Children.Add(alphaSlider); }
        panel.Children.Add(hex);
        return panel;
    }
}

/// <summary>A round hue/saturation picker: the angle is the hue, the distance from the centre the saturation. Brightness darkens it.</summary>
public sealed class ColorWheel : Control
{
    private static WriteableBitmap? _bitmap;
    private const int Pixels = 170;
    private bool _dragging;
    private double _hue, _sat, _val = 1;

    public event Action? Changed;
    public double Hue { get => _hue; set { _hue = value; InvalidateVisual(); } }
    public double Saturation { get => _sat; set { _sat = value; InvalidateVisual(); } }
    public double Brightness { get => _val; set { _val = value; InvalidateVisual(); } }

    public ColorWheel() { Cursor = new Cursor(StandardCursorType.Cross); Name = "ColorWheel"; }

    private static WriteableBitmap Wheel()
    {
        if (_bitmap is not null) return _bitmap;
        var bmp = new WriteableBitmap(new PixelSize(Pixels, Pixels), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bmp.Lock())
        {
            var r = Pixels / 2.0;
            var row = new int[Pixels];
            for (var y = 0; y < Pixels; y++)
            {
                for (var x = 0; x < Pixels; x++)
                {
                    double dx = x + 0.5 - r, dy = y + 0.5 - r;
                    var d = Math.Sqrt(dx * dx + dy * dy);
                    if (d > r) { row[x] = 0; continue; }
                    var hue = Math.Atan2(dy, dx) * 180 / Math.PI; if (hue < 0) hue += 360;
                    var col = ColorEditing.FromHsv(hue, d / r, 1);
                    var cover = Math.Clamp(r - d, 0, 1);        // soft rim
                    row[x] = unchecked((int)(((uint)(cover * 255) << 24) | ((uint)(col.R * cover) << 16) | ((uint)(col.G * cover) << 8) | (uint)(col.B * cover)));
                }
                System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + y * fb.RowBytes, Pixels);
            }
        }
        return _bitmap = bmp;
    }

    public override void Render(DrawingContext ctx)
    {
        var rect = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var side = Math.Min(rect.Width, rect.Height);
        var box = new Rect((rect.Width - side) / 2, (rect.Height - side) / 2, side, side);
        ctx.DrawImage(Wheel(), new Rect(0, 0, Pixels, Pixels), box);
        if (_val < 1) ctx.DrawEllipse(new SolidColorBrush(Colors.Black, (1 - _val) * 0.8), null, box.Center, side / 2, side / 2);
        var radius = side / 2;
        var a = _hue * Math.PI / 180;
        var p = new Point(box.Center.X + Math.Cos(a) * _sat * radius, box.Center.Y + Math.Sin(a) * _sat * radius);
        ctx.DrawEllipse(null, new Pen(Brushes.Black, 3), p, 6, 6);
        ctx.DrawEllipse(null, new Pen(Brushes.White, 1.5), p, 6, 6);
    }

    private void Pick(Point at)
    {
        var side = Math.Min(Bounds.Width, Bounds.Height);
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double dx = at.X - c.X, dy = at.Y - c.Y;
        var hue = Math.Atan2(dy, dx) * 180 / Math.PI; if (hue < 0) hue += 360;
        _hue = hue; _sat = Math.Clamp(Math.Sqrt(dx * dx + dy * dy) / (side / 2), 0, 1);
        InvalidateVisual(); Changed?.Invoke();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = true; e.Pointer.Capture(this); Pick(e.GetPosition(this)); e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); if (_dragging) { Pick(e.GetPosition(this)); e.Handled = true; } }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); if (_dragging) { _dragging = false; e.Pointer.Capture(null); e.Handled = true; } }
}
