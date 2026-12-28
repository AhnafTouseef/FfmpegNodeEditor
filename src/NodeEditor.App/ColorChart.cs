using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace NodeEditor.App;

/// <summary>
/// The full colour chart: a wheel for hue and saturation, a brightness slider and an exact "#RRGGBB" box. Every colour can be reached;
/// nothing is limited to a few ready-made swatches. <see cref="Changed"/> fires with "#RRGGBB" while the colour is being chosen.
/// </summary>
public sealed class ColorChart : StackPanel
{
    private readonly ColorWheel _wheel;
    private readonly Slider _value;
    private readonly TextBox _hex;
    private readonly Border _preview;
    private bool _busy;

    public event Action<string>? Changed;
    public event Action? ResetRequested;

    public ColorChart(string startHex, bool canReset)
    {
        Spacing = 6; Width = 212; Margin = new Thickness(4);
        var start = ColorEditing.TryParse(startHex, out var c0, out var _a0) ? c0 : Colors.Gray;
        var (h, s, v) = ColorEditing.ToHsv(c0);
        _wheel = new ColorWheel { Hue = h, Saturation = s, Brightness = v, Width = 196, Height = 196, HorizontalAlignment = HorizontalAlignment.Center };
        _value = new Slider { Minimum = 0, Maximum = 1, Value = v, Height = 22, Name = "ColorValue" };
        _hex = new TextBox { MinHeight = 0, Height = 26, FontSize = 12, Padding = new Thickness(6, 0), VerticalContentAlignment = VerticalAlignment.Center, Name = "ColorHex", Text = Hex(start) };
        _preview = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.Parse("#6A6C78")), Background = new SolidColorBrush(start) };

        _wheel.Changed += () =>
        {
            if (_busy) return;
            if (_value.Value < 0.05) { _busy = true; _value.Value = 1; _wheel.Brightness = 1; _busy = false; }     // a hue picked from black would give black again
            Push();
        };
        _value.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty && !_busy) { _wheel.Brightness = _value.Value; Push(); } };
        _hex.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (ColorEditing.TryParse(_hex.Text, out var c, out var _a)) Set(c, raise: true);
            e.Handled = true;
        };

        Children.Add(_wheel);
        Children.Add(new TextBlock { Text = "Brightness", FontSize = 11, Opacity = 0.75 });
        Children.Add(_value);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        _preview.Margin = new Thickness(0, 0, 6, 0);
        row.Children.Add(_preview);
        Grid.SetColumn(_hex, 1); row.Children.Add(_hex);
        Children.Add(row);
        if (canReset)
        {
            var reset = new Button { Content = "Back to the standard colour", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Name = "ColorReset" };
            reset.Click += (_, _) => ResetRequested?.Invoke();
            Children.Add(reset);
        }
    }

    public string Current => _hex.Text ?? "#808080";

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private void Push()
    {
        var c = ColorEditing.FromHsv(_wheel.Hue, _wheel.Saturation, _value.Value);
        _busy = true; _hex.Text = Hex(c); _preview.Background = new SolidColorBrush(c); _busy = false;
        Changed?.Invoke(Hex(c));
    }

    /// <summary>Sets the colour from outside (the hex box, tests).</summary>
    public void Set(Color c, bool raise)
    {
        var (h, s, v) = ColorEditing.ToHsv(c);
        _busy = true; _wheel.Hue = h; _wheel.Saturation = s; _wheel.Brightness = v; _value.Value = v; _hex.Text = Hex(c); _preview.Background = new SolidColorBrush(c); _busy = false;
        if (raise) Changed?.Invoke(Hex(c));
    }
}
