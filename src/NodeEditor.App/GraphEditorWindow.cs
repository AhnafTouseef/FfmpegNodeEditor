using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// The big editor for a node's graph. Curves: your picture with the curve applied beside the curve (the picture on the left and the curve on the right unless the
/// setting swaps them), with before / after / split, a slider for the moment shown and a picture that follows every drag. Equalizer bands: the frequency graph with the
/// three numbers. Channel grids: the grid large. One undo step; Cancel puts everything back.
/// </summary>
public sealed class GraphEditorWindow : Window
{
    private readonly CanvasViewModel _canvas;
    private readonly NodeViewModel _node;
    private readonly LiveFrames? _frames;
    private readonly GraphEditorModel _model;
    private bool _finished, _syncing;

    public GraphKind Kind { get; }
    public GraphEditorModel Model => _model;
    public CurveGraph? Curve { get; private set; }
    public FramePicture? Picture { get; private set; }
    public EqGraph? Eq { get; private set; }
    public ChannelGrid? Channels { get; private set; }
    public bool GraphIsLeft { get; }
    private TextBox? _freq, _gain, _q;
    private Slider? _time; private TextBlock? _timeText;

    public GraphEditorWindow(CanvasViewModel canvas, NodeViewModel node, LiveFrames? frames, bool graphOnLeft)
    {
        _canvas = canvas; _node = node; _frames = frames; GraphIsLeft = graphOnLeft;
        Kind = node.Graph ?? throw new InvalidOperationException("This node has no graph.");
        _model = new GraphEditorModel(canvas, node);
        Name = "GraphEditor";
        Title = node.Title + " — " + Kind switch { GraphKind.Curve => "curves", GraphKind.Eq => "frequency band", _ => "channels" };
        Width = Kind == GraphKind.Curve ? 1320 : 880; Height = Kind == GraphKind.Curve ? 820 : 640; MinWidth = 640; MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var ok = new Button { Content = "OK", Name = "OkButton", Classes = { "accent" }, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel", Name = "CancelButton", MinWidth = 90 };
        ok.Click += (_, _) => Finish(true); cancel.Click += (_, _) => Finish(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(cancel); buttons.Children.Add(ok);

        Control body = Kind switch { GraphKind.Curve => BuildCurve(), GraphKind.Eq => BuildEq(), _ => BuildGrid() };
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(16, 14, 16, 14) };
        root.Children.Add(body);
        Grid.SetRow(buttons, 1); root.Children.Add(buttons);
        Content = root;

        if (frames is not null && Kind == GraphKind.Curve) { frames.PinWithResult(node); frames.Changed += OnFrames; }
        Closed += (_, _) => { if (!_finished) { _finished = true; _model.Cancel(); } Release(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape && FocusManager?.GetFocusedElement() is not TextBox) { Finish(false); e.Handled = true; } };
        Opened += (_, _) => { OnFrames(); };
    }

    // ------------------------------------------------------------ curves

    private Control BuildCurve()
    {
        Picture = new FramePicture { MinWidth = 320, MinHeight = 320 };
        Curve = new CurveGraph(_node, _canvas, large: true) { Grouped = true };
        Curve.Edited += () => { };      // the picture follows through the node's own change notification
        var picture = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 0, 0, 0) };
        var show = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        foreach (var (text, mode, name, tip) in new[] { ("After", PictureShow.After, "ShowAfter", "The picture with your curve"), ("Before", PictureShow.Before, "ShowBefore", "The picture as it comes in"), ("Split", PictureShow.Split, "ShowSplit", "Before on the left and after on the right; drag the line") })
        {
            var b = new Button { Content = text, Name = name, Padding = new Thickness(12, 4), Margin = new Thickness(0, 0, 4, 0) };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => Picture.Show = mode;
            show.Children.Add(b);
        }
        var fit = new Button { Content = "Fit", Name = "FitPicture", Padding = new Thickness(12, 4), Margin = new Thickness(8, 0, 0, 0) };
        fit.Click += (_, _) => Picture.Fit();
        show.Children.Add(fit);
        show.Children.Add(new TextBlock { Text = "wheel: zoom · double-click: fit", Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
        picture.Children.Add(show);
        Grid.SetRow(Picture, 1); picture.Children.Add(Picture);

        var len = _canvas.InputFormat(_node)?.Duration;
        _time = new Slider { Name = "TimeSlider", Minimum = 0, Maximum = len is > 0 ? Math.Max(0.01, len.Value - 0.05) : 1, Value = _node.RegionTime, IsEnabled = len is > 0, MinWidth = 220, VerticalAlignment = VerticalAlignment.Center };
        _timeText = new TextBlock { Name = "TimeText", MinWidth = 70, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Text = Format(_node.RegionTime) };
        _time.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty && !_syncing) { _frames?.SetTime(_node, _time.Value); _timeText.Text = Format(_time.Value); } };
        var timeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        timeRow.Children.Add(new TextBlock { Text = "Look at", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        timeRow.Children.Add(_time); timeRow.Children.Add(_timeText);
        Grid.SetRow(timeRow, 2); picture.Children.Add(timeRow);

        var side = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
        side.Children.Add(new TextBlock { Text = "Click the graph to add a point, drag to bend, double-click a point to remove it. Shift: up and down only · Ctrl: no snapping · arrows nudge the point under the pointer.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 8) });
        Grid.SetRow(Curve, 1); side.Children.Add(Curve);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var resetOne = new Button { Content = "Reset this curve", Name = "ResetChannel", Padding = new Thickness(10, 4), Margin = new Thickness(0, 0, 6, 0) };
        var resetAll = new Button { Content = "Reset all", Name = "ResetAll", Padding = new Thickness(10, 4), Margin = new Thickness(0, 0, 12, 0) };
        resetOne.Click += (_, _) => Curve.ResetChannel(false); resetAll.Click += (_, _) => Curve.ResetChannel(true);
        var smooth = new ComboBox { Name = "Smoothing", MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
        smooth.Items.Add("Smooth curve (natural)"); smooth.Items.Add("Gentle curve (no overshoot)");
        smooth.SelectedIndex = Curve.State is { Pchip: true } ? 1 : 0;
        smooth.SelectionChanged += (_, _) => _canvas.SetCurveSmoothing(_node, smooth.SelectedIndex == 1);
        tools.Children.Add(resetOne); tools.Children.Add(resetAll); tools.Children.Add(smooth);
        Grid.SetRow(tools, 2); side.Children.Add(tools);

        var cols = new Grid { ColumnDefinitions = new ColumnDefinitions(GraphIsLeft ? "460,16,*" : "*,16,460") };
        var (left, right) = GraphIsLeft ? ((Control)side, (Control)picture) : (picture, side);
        cols.Children.Add(left); Grid.SetColumn(right, 2); cols.Children.Add(right);
        return cols;
    }

    private string Format(double seconds) => TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss\.ff" : @"m\:ss\.ff", CultureInfo.InvariantCulture);

    private void OnFrames()
    {
        Picture?.Set(_node.Frame, _node.OutFrame);
        Curve?.Refresh(); Eq?.Refresh(); Channels?.Refresh();
        SyncBoxes();
    }

    // ------------------------------------------------------------ equalizer

    private Control BuildEq()
    {
        Eq = new EqGraph(_node, _canvas, large: true) { Grouped = true };
        Eq.Edited += SyncBoxes;
        TextBox Box(string name) { var b = new TextBox { Name = name, Width = 90 }; b.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitBoxes(); e.Handled = true; } }; b.LostFocus += (_, _) => CommitBoxes(); return b; }
        _freq = Box("FreqBox"); _gain = Box("GainBox"); _q = Box("QBox");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(new TextBlock { Text = "Frequency (Hz)", VerticalAlignment = VerticalAlignment.Center }); row.Children.Add(_freq);
        if (Eq.State?.HasGain == true) { row.Children.Add(new TextBlock { Text = "Gain (dB)", VerticalAlignment = VerticalAlignment.Center }); row.Children.Add(_gain); }
        row.Children.Add(new TextBlock { Text = "Q (narrowness)", VerticalAlignment = VerticalAlignment.Center }); row.Children.Add(_q);
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        grid.Children.Add(new TextBlock { Text = "Drag the dot: sideways sets the frequency, up and down the gain (filters without gain: the width). Wheel: narrower or wider. Shift keeps the frequency, Ctrl rounds the gain to whole dB. The line is the filter's real response at 48 kHz.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 8) });
        Grid.SetRow(Eq, 1); grid.Children.Add(Eq);
        Grid.SetRow(row, 2); grid.Children.Add(row);
        SyncBoxes();
        return grid;
    }

    private void SyncBoxes()
    {
        if (_freq is null || Eq?.State is not { } s) return;
        _syncing = true;
        if (!_freq.IsFocused) _freq.Text = s.Frequency.ToString("0.#", CultureInfo.InvariantCulture);
        if (_gain is not null && !_gain.IsFocused) _gain.Text = s.Gain.ToString("0.#", CultureInfo.InvariantCulture);
        if (_q is not null && !_q.IsFocused) _q.Text = s.Q.ToString("0.##", CultureInfo.InvariantCulture);
        _syncing = false;
    }

    private void CommitBoxes()
    {
        if (_syncing || Eq?.State is not { Enabled: true } s) return;
        double? Num(TextBox? b) => b is not null && double.TryParse(b.Text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        var f = Num(_freq); var g = Num(_gain); var q = Num(_q);
        if (f is null && g is null && q is null) return;
        if ((f is null || Math.Abs(f.Value - s.Frequency) < 0.05) && (g is null || Math.Abs(g.Value - s.Gain) < 0.05) && (q is null || Math.Abs(q.Value - s.Q) < 0.005)) return;
        _canvas.SetEq(_node, f, s.HasGain ? g : null, q);
        Eq.Refresh(); SyncBoxes();
    }

    // ------------------------------------------------------------ channel grid

    private Control BuildGrid()
    {
        Channels = new ChannelGrid(_node, _canvas, large: true) { Grouped = true };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(new TextBlock { Text = "Each row is an output channel, each column an input channel. Click a cell to switch an input on or off for that output (Channel Map: to pick the input for the row); the mouse wheel over a cell changes its level.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 8) });
        Grid.SetRow(Channels, 1); grid.Children.Add(Channels);
        return grid;
    }

    // ------------------------------------------------------------ closing

    private void Release()
    {
        if (_frames is null || Kind != GraphKind.Curve) return;
        _frames.Changed -= OnFrames; _frames.Unpin(_node);
    }

    public void Finish(bool keep)
    {
        if (_finished) return;
        _finished = true;
        if (keep) _model.Commit(); else _model.Cancel();
        Close();
    }
}
