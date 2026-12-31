using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using NodeEditor.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// The big Trim editor: the node's ramp on a large timeline with the sound's waveform behind it, zoomable down to single frames. It edits the
/// node itself (so the Viewer and the command follow while you work). OK keeps the change as one undo step, Cancel puts the node back as it was.
/// </summary>
public sealed class TrimEditorWindow : Window
{
    private readonly TrimEditorModel _model;
    private readonly NodeViewModel _node;
    private readonly LiveWaveforms? _waves;
    private readonly TrimTimeline _timeline;
    private readonly TextBox _startBox, _endBox;
    private readonly TextBlock _keptText, _viewText, _infoText;
    private bool _finished;

    public TrimEditorModel Model => _model;
    public TrimTimeline Timeline => _timeline;

    public TrimEditorWindow(CanvasViewModel canvas, NodeViewModel node, LiveWaveforms? waves, TimecodeStyle style)
    {
        _node = node; _waves = waves;
        _model = new TrimEditorModel(canvas, node, style);
        Title = $"{node.Title} — fine adjust";
        Width = 1280; Height = 720; MinWidth = 760; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Name = "TrimEditor";

        _timeline = new TrimTimeline(_model, () => _node.Wave);
        _startBox = new TextBox { Name = "StartBox", Width = 150, FontFamily = new FontFamily("Consolas,Menlo,monospace") };
        _endBox = new TextBox { Name = "EndBox", Width = 150, FontFamily = new FontFamily("Consolas,Menlo,monospace") };
        _keptText = new TextBlock { Name = "KeptText", VerticalAlignment = VerticalAlignment.Center };
        _viewText = new TextBlock { Name = "ViewText", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
        _infoText = new TextBlock { Name = "InfoText", Opacity = 0.75, TextWrapping = TextWrapping.Wrap };

        Button Small(string text, string tip, Action click, string? name = null)
        {
            var b = new Button { Content = text, Name = name, Padding = new Thickness(9, 4), MinWidth = 34, Margin = new Thickness(0, 0, 4, 0) };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => { click(); _timeline.Focus(); Sync(); };
            return b;
        }

        Control MarkerPanel(string title, int marker, TextBox box)
        {
            var frame = _model.Fps is > 0 ? "frame" : "ms";
            var panel = new StackPanel { Spacing = 6 };
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 14 });
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            box.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(box);
            row.Children.Add(Small("−10", $"Ten {frame}s earlier (Shift+Left)", () => _model.Nudge(marker, -10), $"M{marker}Minus10"));
            row.Children.Add(Small($"−1", $"One {frame} earlier (Left)", () => _model.Nudge(marker, -1), $"M{marker}Minus1"));
            row.Children.Add(Small($"+1", $"One {frame} later (Right)", () => _model.Nudge(marker, 1), $"M{marker}Plus1"));
            row.Children.Add(Small("+10", $"Ten {frame}s later (Shift+Right)", () => _model.Nudge(marker, 10), $"M{marker}Plus10"));
            row.Children.Add(Small("Go", "Scroll the timeline to this marker", () => _timeline.CenterOn(marker == 0 ? _model.Start : _model.End), $"M{marker}Go"));
            panel.Children.Add(row);
            return panel;
        }

        _startBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitBox(0); e.Handled = true; } };
        _endBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitBox(1); e.Handled = true; } };
        _startBox.LostFocus += (_, _) => CommitBox(0);
        _endBox.LostFocus += (_, _) => CommitBox(1);

        var zoom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        zoom.Children.Add(Small("Fit all", "Show the whole clip (F)", () => _timeline.FitAll(), "FitAll"));
        zoom.Children.Add(Small("Kept part", "Zoom to the part that is kept (K)", () => _timeline.ZoomToKept(), "ZoomKept"));
        zoom.Children.Add(Small("−", "Zoom out (−, or the wheel)", () => _timeline.ZoomAt(_timeline.ViewStart + _timeline.ViewSpan / 2, 1.25), "ZoomOut"));
        zoom.Children.Add(Small("+", "Zoom in (+, or the wheel)", () => _timeline.ZoomAt(_timeline.ViewStart + _timeline.ViewSpan / 2, 0.8), "ZoomIn"));
        zoom.Children.Add(Small("Keep all", "Keep the whole clip again", () => _model.Reset(), "KeepAll"));
        zoom.Children.Add(_viewText);

        var markers = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto"), Margin = new Thickness(0, 10, 0, 6) };
        var startPanel = MarkerPanel("Start (first kept moment)", 0, _startBox);
        var endPanel = MarkerPanel("End (last kept moment)", 1, _endBox);
        Grid.SetColumn(endPanel, 1);
        var kept = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0), MinWidth = 190 };
        kept.Children.Add(new TextBlock { Text = "Kept", FontWeight = FontWeight.SemiBold, FontSize = 14 });
        kept.Children.Add(_keptText);
        Grid.SetColumn(kept, 2);
        markers.Children.Add(startPanel); markers.Children.Add(endPanel); markers.Children.Add(kept);

        var ok = new Button { Content = "OK", Name = "OkButton", Classes = { "accent" }, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel", Name = "CancelButton", MinWidth = 90 };
        ok.Click += (_, _) => Finish(true);
        cancel.Click += (_, _) => Finish(false);
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 8, 0, 0) };
        _infoText.Text = "Wheel: zoom around the pointer · Shift+wheel or middle-drag: scroll · drag a marker or click to bring the nearest one there (it lands on whole frames, hold Alt for free movement) · ← → nudge the selected marker one frame (Shift: ten, Ctrl: a second) · 1 / 2 pick a marker · Esc cancels.";
        footer.Children.Add(_infoText);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        buttons.Children.Add(cancel); buttons.Children.Add(ok);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"), Margin = new Thickness(18, 14, 18, 14) };
        var header = new TextBlock { Name = "HeaderText", FontSize = 13, Opacity = 0.8, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
        header.Text = _model.Length > 0
            ? $"Length {_model.Format(_model.Length)}" + (_model.Fps is > 0 ? $" at {_model.Fps:0.###} frames per second" : "") + (_model.Style == TimecodeStyle.Frames && _model.Fps is > 0 ? " (HH:MM:SS:FF)" : "")
            : "The length of what is plugged in is not known here, so nothing can be adjusted. Type the times on the node, or use Normalized.";
        root.Children.Add(header);
        Grid.SetRow(zoom, 1); root.Children.Add(zoom);
        Grid.SetRow(_timeline, 2); root.Children.Add(_timeline);
        Grid.SetRow(markers, 3); root.Children.Add(markers);
        Grid.SetRow(footer, 4); root.Children.Add(footer);
        Content = root;

        _model.Updated += Sync;
        if (_waves is not null) { _waves.Changed += OnWave; _waves.Pin(node); }
        Opened += (_, _) => { FitToScreen(); _timeline.ZoomToKept(); if (_model.Kept >= _model.Length * 0.98) _timeline.FitAll(); _timeline.Focus(); Sync(); };
        Closed += (_, _) => { if (!_finished) { _finished = true; _model.Cancel(); } Release(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !(FocusManager?.GetFocusedElement() is TextBox)) { Finish(false); e.Handled = true; } };
        Sync();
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

    private void OnWave() { _timeline.InvalidateVisual(); }

    private void Release()
    {
        if (_waves is null) return;
        _waves.Changed -= OnWave; _waves.Unpin(_node);
        _model.Updated -= Sync;
    }

    public void Finish(bool keep)
    {
        if (_finished) return;
        _finished = true;
        if (keep) _model.Commit(); else _model.Cancel();
        Close();
    }

    private void CommitBox(int marker)
    {
        var box = marker == 0 ? _startBox : _endBox;
        if (!_model.TypeMarker(marker, box.Text)) { Sync(); return; }
        Sync();
    }

    private void Sync()
    {
        if (!_startBox.IsFocused) _startBox.Text = _model.Format(_model.Start);
        if (!_endBox.IsFocused) _endBox.Text = _model.Format(_model.End);
        _startBox.IsEnabled = _model.CanEdit && !_model.StartLocked;
        _endBox.IsEnabled = _model.CanEdit && !_model.EndLocked;
        var frames = _model.Fps is > 0 ? $"  ({Math.Round(_model.Kept * _model.Fps.Value):0} frames)" : "";
        _keptText.Text = $"{_model.Format(_model.Kept)}{frames}";
        _viewText.Text = $"   Showing {_model.Format(_timeline.ViewSpan)} of {_model.Format(_model.Length)}";
        _timeline.InvalidateVisual();
    }
}
