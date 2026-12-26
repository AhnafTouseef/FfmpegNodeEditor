using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NodeEditor.Media;

namespace NodeEditor.App;

/// <summary>
/// A time picker made of a timestamp field and four rollers (hours, minutes, seconds, milliseconds). Typing or pasting a time, and turning a
/// roller, edit the same single value (<see cref="Seconds"/>) in both directions: the field follows the rollers while they turn, and the rollers
/// spin to a time typed into the field. Reusable: nothing here knows about nodes.
/// </summary>
public sealed class TimeRoller : Grid
{
    private readonly TextBox _field;
    private readonly RollerWheel _h, _m, _s, _ms;
    private double _seconds;
    private bool _writingText;
    private bool _fieldDirty;
    private string _written = "";

    public TimeRoller()
    {
        Name = "TimeRoller";
        RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
        ColumnDefinitions = new ColumnDefinitions("*,7,*,7,*,7,*");

        _field = new TextBox
        {
            Name = "TimeField", Text = "00:00:00.000", Height = 24, MinHeight = 0, Padding = new Thickness(6, 0), FontSize = 12.5,
            TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace"),
            Margin = new Thickness(0, 0, 0, 6),
        };
        ToolTip.SetTip(_field, "The time as text. Type or paste 00:01:30.500, 1:30 or 90 (with a frame rate also 00:01:30:12); the rollers follow. Enter to keep.");
        SetRow(_field, 0); SetColumnSpan(_field, 7); Children.Add(_field);

        _h = new RollerWheel(0, 999, false, "00", "h");
        _m = new RollerWheel(0, 59, true, "00", "min");
        _s = new RollerWheel(0, 59, true, "00", "s");
        _ms = new RollerWheel(0, 999, true, "000", "ms") { };
        _ms.Physics.Friction = 2.3; _ms.Physics.SnapSpeed = 6; _ms.Physics.MaxSpeed = 420;       // a thousand values: it must be able to travel
        var wheels = new[] { _h, _m, _s, _ms };
        for (var i = 0; i < 4; i++)
        {
            var w = wheels[i]; SetRow(w, 1); SetColumn(w, i * 2); Children.Add(w);
            ToolTip.SetTip(w, $"{new[] { "Hours", "Minutes", "Seconds", "Milliseconds" }[i]}: drag, flick, scroll or use the arrow keys. Each roller turns on its own.");
            var which = i;
            w.ValueChanged += (_, final) => OnWheel(final);
            var label = new TextBlock { Text = w.Label, FontSize = 9.5, Foreground = new SolidColorBrush(Color.Parse("#7C8092")), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) };
            SetRow(label, 2); SetColumn(label, i * 2); Children.Add(label);
        }
        foreach (var (col, glyph) in new[] { (1, ":"), (3, ":"), (5, ".") })
        {
            var g = new TextBlock { Text = glyph, FontSize = 14, Foreground = new SolidColorBrush(Color.Parse("#6E7285")), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            SetRow(g, 1); SetColumn(g, col); Children.Add(g);
        }

        _field.TextChanged += (_, _) => OnFieldText();
        _field.LostFocus += (_, _) => CommitField();
        _field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitField(); e.Handled = true; } else if (e.Key == Key.Escape) { RevertField(); e.Handled = true; } };
    }

    /// <summary>The frame rate used to read a typed HH:MM:SS:FF; null when it is not known (then only seconds and milliseconds are read).</summary>
    public double? Fps { get; set; }

    /// <summary>The time, in seconds. Setting it from code moves the rollers and the field (no event).</summary>
    public double Seconds
    {
        get => _seconds;
    }

    public TextBox Field => _field;
    public RollerWheel Hours => _h;
    public RollerWheel Minutes => _m;
    public RollerWheel SecondsWheel => _s;
    public RollerWheel Milliseconds => _ms;

    /// <summary>True while the user is rolling a column or has the field in hand: outside changes wait.</summary>
    public bool IsBusy => _h.IsBusy || _m.IsBusy || _s.IsBusy || _ms.IsBusy || (_field.IsFocused && _fieldDirty);

    /// <summary>Raised when the user changes the time: second argument false while it is still changing (rolling, typing), true when it is decided (rollers at rest, Enter, leaving the field).</summary>
    public event Action<double, bool>? TimeChanged;

    /// <summary>Whether the user can change it (false while a socket decides the value).</summary>
    public void SetInteractive(bool on)
    {
        IsHitTestVisible = on; Opacity = on ? 1 : 0.5;
        ToolTip.SetTip(this, on ? null : "A socket is deciding part of this time, so it cannot be changed here. Disconnect it to turn the rollers again.");
    }

    public static (long Hours, int Minutes, int Seconds, int Milliseconds) Split(double seconds)
    {
        var ms = (long)Math.Round(Math.Max(0, seconds) * 1000);
        return (Math.Min(ms / 3_600_000, 999), (int)(ms / 60_000 % 60), (int)(ms / 1000 % 60), (int)(ms % 1000));
    }

    /// <summary>Shows a time that came from outside (the node's settings). Ignored while the user is in the middle of changing it.</summary>
    public void Show(double seconds, bool animate)
    {
        if (IsBusy) return;
        seconds = Math.Max(0, seconds);
        _seconds = seconds;
        WriteText();
        var (h, m, s, ms) = Split(seconds);
        _h.Show((int)h, animate); _m.Show(m, animate); _s.Show(s, animate); _ms.Show(ms, animate);
    }

    private static string Text(double seconds) => TimeSpec.Format(Math.Max(0, seconds));

    private void WriteText()
    {
        _writingText = true;
        try { _written = Text(_seconds); _field.Text = _written; _fieldDirty = false; _field.Classes.Remove("bad"); _field.BorderBrush = null; }
        finally { _writingText = false; }
    }

    private void OnWheel(bool final)
    {
        _seconds = _h.Value * 3600.0 + _m.Value * 60 + _s.Value + _ms.Value / 1000.0;
        if (!_field.IsFocused) WriteText();
        TimeChanged?.Invoke(_seconds, final && !_h.IsBusy && !_m.IsBusy && !_s.IsBusy && !_ms.IsBusy);
    }

    private void OnFieldText()
    {
        if (_writingText || _field.Text == _written) return;          // the text this control wrote itself (it can arrive a moment late)
        _fieldDirty = true;
        if (TimeSpec.TryParseSeconds(_field.Text?.Trim(), Fps, out var t) && t >= 0)
        {
            _field.BorderBrush = null;
            _seconds = Math.Round(t, 3);
            var (h, m, s, ms) = Split(_seconds);
            _h.Show((int)h, true); _m.Show(m, true); _s.Show(s, true); _ms.Show(ms, true);       // the rollers spin to it
            TimeChanged?.Invoke(_seconds, false);
        }
        else _field.BorderBrush = new SolidColorBrush(Color.Parse("#F07178"));
    }

    private void CommitField()
    {
        if (!_fieldDirty) return;
        if (TimeSpec.TryParseSeconds(_field.Text?.Trim(), Fps, out var t) && t >= 0)
        {
            _seconds = Math.Round(t, 3);
            WriteText();
            TimeChanged?.Invoke(_seconds, true);
        }
        else RevertField();
    }

    private void RevertField() { WriteText(); var (h, m, s, ms) = Split(_seconds); _h.Show((int)h, true); _m.Show(m, true); _s.Show(s, true); _ms.Show(ms, true); }
}
