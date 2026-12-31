using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// The big rectangle editor: the picture of what is plugged into a Crop, Delogo, Drawbox or Pad node, large, with zoom, pan and a loupe for
/// pixel-exact work, ratio buttons, nudging, the four numbers beside it and a time slider to look at another moment. It edits the node itself;
/// OK keeps everything as one undo step, Cancel puts the numbers back as they were.
/// </summary>
public sealed class RegionEditorWindow : Window
{
    private readonly CanvasViewModel _canvas;
    private readonly NodeViewModel _node;
    private readonly LiveFrames? _frames;
    private readonly RegionEditorModel _model;
    private readonly RegionPicker _picker;
    private readonly TextBox _x, _y, _w, _h;
    private readonly TextBlock _info, _zoomText, _timeText;
    private readonly Slider _time;
    private bool _finished, _syncing;

    public RegionEditorModel Model => _model;
    public RegionPicker Picker => _picker;

    public RegionEditorWindow(CanvasViewModel canvas, NodeViewModel node, LiveFrames? frames)
    {
        _canvas = canvas; _node = node; _frames = frames;
        _model = new RegionEditorModel(canvas, node);
        Title = $"{node.Title} — pick on the picture";
        Width = 1240; Height = 820; MinWidth = 760; MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Name = "RegionEditor";

        _picker = new RegionPicker(node, canvas, large: true) { Grouped = true };
        _picker.RectChanged += Sync;
        var mono = new FontFamily("Consolas,Menlo,monospace");
        TextBox Box(string name) { var b = new TextBox { Name = name, Width = 84, FontFamily = mono }; b.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } }; b.LostFocus += (_, _) => Commit(); return b; }
        _x = Box("XBox"); _y = Box("YBox"); _w = Box("WBox"); _h = Box("HBox");
        _info = new TextBlock { Name = "InfoText", Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
        _zoomText = new TextBlock { Name = "ZoomText", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        _timeText = new TextBlock { Name = "TimeText", Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };

        Button Small(string text, string tip, Action click, string? name = null)
        {
            var b = new Button { Content = text, Name = name, Padding = new Thickness(9, 4), MinWidth = 34, Margin = new Thickness(0, 0, 4, 0) };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => { click(); _picker.Focus(); Sync(); };
            return b;
        }

        var kind = _canvas.RegionOf(node)?.Kind ?? "crop";
        var label = kind switch { "pad" => "Canvas (around the picture)", "cover" => "Covered area", "box" => "Box", _ => "Kept area" };
        var fields = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        fields.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        foreach (var (name, box) in new[] { (kind == "pad" ? "left" : "x", _x), (kind == "pad" ? "top" : "y", _y), ("width", _w), ("height", _h) })
        {
            fields.Children.Add(new TextBlock { Text = name, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
            fields.Children.Add(box);
        }

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        tools.Children.Add(Small("Fit view", "Show the whole picture (F)", () => _picker.FitView(), "FitView"));
        tools.Children.Add(Small("−", "Zoom out (wheel)", () => ZoomBy(-1), "ZoomOut"));
        tools.Children.Add(Small("+", "Zoom in (wheel)", () => ZoomBy(1), "ZoomIn"));
        tools.Children.Add(new Border { Width = 1, Background = Brushes.Gray, Opacity = 0.4, Margin = new Thickness(6, 2, 10, 2) });
        tools.Children.Add(new TextBlock { Text = "Shape", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        foreach (var (text, ratio) in new (string, double?)[] { ("Free", null), ("16:9", 16.0 / 9), ("9:16", 9.0 / 16), ("1:1", 1), ("4:3", 4.0 / 3), ("21:9", 21.0 / 9) })
            tools.Children.Add(Small(text, ratio is null ? "Draw any shape" : $"Make the rectangle {text} and keep it that shape while you drag", () => { _picker.Ratio = ratio; if (ratio is { } r) _picker.ApplyRatio(r); }, "Ratio" + text.Replace(":", "x")));
        tools.Children.Add(new Border { Width = 1, Background = Brushes.Gray, Opacity = 0.4, Margin = new Thickness(6, 2, 10, 2) });
        tools.Children.Add(Small("Centre", "Put the rectangle in the middle of the picture (C)", () => _picker.Centre(true, true), "Centre"));
        tools.Children.Add(Small("Whole picture", "The rectangle covers the whole picture again (double-click)", () => _picker.WholePicture(), "Whole"));
        tools.Children.Add(_zoomText);

        // The moment to look at
        var len = _canvas.InputFormat(node)?.Duration;
        _time = new Slider { Name = "TimeSlider", Minimum = 0, Maximum = len is > 0 ? Math.Max(0.01, len.Value - 0.05) : 1, Value = node.RegionTime, MinWidth = 260, IsEnabled = len is > 0, VerticalAlignment = VerticalAlignment.Center };
        _time.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty || _syncing) return;
            _frames?.SetTime(_node, _time.Value); _timeText.Text = FormatTime(_time.Value);
        };
        var timeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        timeRow.Children.Add(new TextBlock { Text = "Look at", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        timeRow.Children.Add(_time); timeRow.Children.Add(_timeText);
        timeRow.Children.Add(new TextBlock { Text = len is > 0 ? "  Only the picture changes; the node does not depend on this moment." : "  The length is not known here, so only the first moment is shown.", Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center });
        _timeText.Text = FormatTime(node.RegionTime);

        var ok = new Button { Content = "OK", Name = "OkButton", Classes = { "accent" }, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel", Name = "CancelButton", MinWidth = 90 };
        ok.Click += (_, _) => Finish(true);
        cancel.Click += (_, _) => Finish(false);
        _info.Text = kind switch
        {
            "pad" => "Drag the rectangle to place the picture inside the canvas, or its edges to make the canvas bigger. The canvas always holds the whole picture. ",
            "cover" => "Drag over the logo to cover it. ",
            "box" => "Drag to draw the box. ",
            _ => "Drag on the picture to draw the part to keep; drag inside to move it, drag a handle to resize. ",
        } + "Wheel: zoom · middle-drag: pan · Shift: keep the shape · Alt: from the middle · Ctrl: no snapping · arrows nudge (Shift: ten, Ctrl: resize) · double-click: whole picture · Esc cancels.";
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 10, 0, 0) };
        footer.Children.Add(_info);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(cancel); buttons.Children.Add(ok);
        Grid.SetColumn(buttons, 1); footer.Children.Add(buttons);

        var bottom = new StackPanel();
        bottom.Children.Add(fields); bottom.Children.Add(timeRow);
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(18, 14, 18, 14) };
        root.Children.Add(tools);
        Grid.SetRow(_picker, 1); root.Children.Add(_picker);
        bottom.Margin = new Thickness(0, 10, 0, 0);
        Grid.SetRow(bottom, 2); root.Children.Add(bottom);
        Grid.SetRow(footer, 3); root.Children.Add(footer);
        Content = root;

        _frames?.Pin(node);
        if (_frames is not null) _frames.Changed += OnFrame;
        Opened += (_, _) => { FitToScreen(); _picker.Focus(); Sync(); };
        Closed += (_, _) => { if (!_finished) { _finished = true; _model.Cancel(); } Release(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !(FocusManager?.GetFocusedElement() is TextBox)) { Finish(false); e.Handled = true; } };
        Sync();
    }

    private string FormatTime(double seconds) => TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss\.ff" : @"m\:ss\.ff", CultureInfo.InvariantCulture);

    private void ZoomBy(int direction)
    {
        var p = _picker.Bounds.Center;
        var args = new Avalonia.Input.PointerWheelEventArgs(_picker, new Pointer(0, PointerType.Mouse, true), _picker, p, 0, new PointerPointProperties(), KeyModifiers.None, new Vector(0, direction));
        _picker.RaiseEvent(args);
    }

    private void FitToScreen()
    {
        if (Screens.ScreenFromWindow(this) is not { } screen) return;
        var area = screen.WorkingArea; var scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
        MaxHeight = Math.Max(MinHeight, area.Height / scale - 40);
        MaxWidth = Math.Max(MinWidth, area.Width / scale - 40);
        if (Height > MaxHeight) Height = MaxHeight;
        if (Width > MaxWidth) Width = MaxWidth;
    }

    private void OnFrame() { _picker.Refresh(); }

    /// <summary>The boxes follow the rectangle.</summary>
    private void Sync()
    {
        _syncing = true;
        try
        {
            var enabled = _picker.CanEdit;
            foreach (var b in new[] { _x, _y, _w, _h }) b.IsEnabled = enabled;
            if (!enabled) { foreach (var b in new[] { _x, _y, _w, _h }) b.Text = ""; return; }
            var r = _picker.Rect;
            if (!_x.IsFocused) _x.Text = r.X.ToString("0", CultureInfo.InvariantCulture);
            if (!_y.IsFocused) _y.Text = r.Y.ToString("0", CultureInfo.InvariantCulture);
            if (!_w.IsFocused) _w.Text = r.W.ToString("0", CultureInfo.InvariantCulture);
            if (!_h.IsFocused) _h.Text = r.H.ToString("0", CultureInfo.InvariantCulture);
            _zoomText.Text = $"zoom {_picker.Zoom * 100:0}%";
        }
        finally { _syncing = false; }
    }

    private void Commit()
    {
        if (_syncing || !_picker.CanEdit) return;
        double Num(TextBox b, double fallback) => double.TryParse(b.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        var r = _picker.Rect;
        var (x, y, w, h) = (Num(_x, r.X), Num(_y, r.Y), Num(_w, r.W), Num(_h, r.H));
        if (Math.Abs(x - r.X) < 0.5 && Math.Abs(y - r.Y) < 0.5 && Math.Abs(w - r.W) < 0.5 && Math.Abs(h - r.H) < 0.5) return;
        _picker.SetRect(x, y, w, h);
        _syncing = false; Sync();
    }

    private void Release()
    {
        if (_frames is null) return;
        _frames.Changed -= OnFrame; _frames.Unpin(_node);
        _picker.RectChanged -= Sync;
    }

    public void Finish(bool keep)
    {
        if (_finished) return;
        _finished = true;
        if (keep) _model.Commit(); else _model.Cancel();
        Close();
    }
}
