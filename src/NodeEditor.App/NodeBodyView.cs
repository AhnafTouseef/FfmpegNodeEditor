using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>The settings of one node, as editors inside the node: ordinary ones first, then an expandable Advanced section.</summary>
public sealed class NodeBodyView : Border
{
    private readonly NodeViewModel _node;
    private readonly CanvasViewModel _vm;
    private readonly Action<SettingViewModel> _browse;
    private readonly List<Action> _cleanup = new();
    private string _signature = "\0";

    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.Parse("#C4C6CE"));

    public NodeBodyView(NodeViewModel node, CanvasViewModel vm, Action<SettingViewModel> browse)
    {
        _node = node; _vm = vm; _browse = browse;
        DataContext = node;
        HorizontalAlignment = HorizontalAlignment.Left; VerticalAlignment = VerticalAlignment.Top;   // never centred in a stale slot
        // A press or a keyboard focus anywhere in the controls makes this the selected node, so the panel shows it too.
        AddHandler(PointerPressedEvent, (_, _) => SelectNode(), RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, _) => SelectNode(), RoutingStrategies.Tunnel);
    }

    public NodeViewModel Node => _node;

    /// <summary>Every setting editor in the node, by setting id (tests and the focus logic use this).</summary>
    public IReadOnlyDictionary<string, Control> Editors => _editors;
    private readonly Dictionary<string, Control> _editors = new();

    private void SelectNode()
    {
        if (_node.IsSelected && _vm.SelectedNodes.Count == 1) return;
        _vm.Select(_node);
    }

    /// <summary>Rebuilds the controls when the list of settings or the Advanced section changed.</summary>
    public void Sync()
    {
        string Key(SettingViewModel s) => (s.IsDriven ? s.Id + "=" + s.DrivenText : s.Id) + (s.ChoiceKey.Length > 0 ? "?" + s.ChoiceKey : "");     // a field fed by a socket shows what arrives
        var signature = _node.HasRoller + "|" + string.Join(",", _node.PrimarySettings.Select(Key)) + "|" + string.Join(",", _node.AdvancedSettings.Select(Key)) + "|" + _node.AdvancedOpen + "|" + _node.RampMode + "|" + _node.RampWave + "|" + _node.Region?.Kind + "|" + _node.HasRegion + "|" + _node.Graph + "|" + ResultKey();
        if (signature == _signature) { _ramp?.Refresh(); RefreshRoller(); _region?.Refresh(); _curve?.Refresh(); _eq?.Refresh(); _channels?.Refresh(); return; }
        _signature = signature;
        Detach();
        Child = Build();
    }

    public void Detach()
    {
        foreach (var undo in _cleanup) undo();
        _cleanup.Clear(); _editors.Clear(); _ramp = null; _roller = null; _region = null; _curve = null; _eq = null; _channels = null;
    }

    private TimeRoller? _roller;
    /// <summary>The roller time picker of a Make Time Code node (null on other nodes).</summary>
    public TimeRoller? Roller => _roller;
    private double _rollerSeen = double.NaN;
    private bool _rollerCommitting;           // while the picker writes its parts, the node must not push half-written values back into it

    private TimeRoller BuildRoller()
    {
        var def = ((NodeEditor.Core.Nodes.NodeDef)_node.Definition!).Roller!;
        var roller = new TimeRoller { Height = NodeLayout.RollerRowHeight, Margin = new Thickness(FieldMargin - 4, 2, 6, 0), VerticalAlignment = VerticalAlignment.Top };
        _rollerSeen = double.NaN;
        roller.TimeChanged += (seconds, final) =>
        {
            if (!final) return;                         // while it is turning only the picker moves; the node takes the decided time
            var (h, m, s, ms) = TimeRoller.Split(seconds);
            var reader = _vm.Catalog.Settings(_node.Node);
            _rollerCommitting = true;
            try
            {
                using var group = _vm.Editor.BeginGroup("Set time");
                void Put(string id, double v) { if (Math.Abs((reader.OptionalDouble(id) ?? 0) - v) > 1e-9) _vm.Editor.SetSetting(_node.Id, id, v); }
                Put(def.Hours, h); Put(def.Minutes, m); Put(def.Seconds, s); Put(def.Milliseconds, ms); Put(def.Frames, 0);
            }
            finally { _rollerCommitting = false; }
            _rollerSeen = seconds;
        };
        _roller = roller;
        RefreshRoller(first: true);
        return roller;
    }

    /// <summary>Makes the rollers show what the node holds now (typed values, or what arrives on its sockets).</summary>
    public void RefreshRoller(bool first = false)
    {
        if (_roller is null || _rollerCommitting || _node.Definition is not NodeEditor.Core.Nodes.NodeDef { Roller: { } def }) return;
        var reader = _vm.SettingsOf(_node.Node);
        var fps = reader.OptionalDouble(def.Fps) is > 0 ? reader.OptionalDouble(def.Fps) : null;
        var frames = reader.OptionalDouble(def.Frames) ?? 0;
        var t = (reader.OptionalDouble(def.Hours) ?? 0) * 3600 + (reader.OptionalDouble(def.Minutes) ?? 0) * 60 + (reader.OptionalDouble(def.Seconds) ?? 0)
                + (reader.OptionalDouble(def.Milliseconds) ?? 0) / 1000 + (fps is { } f ? frames / f : 0);
        _roller.Fps = fps;
        var driven = new[] { def.Hours, def.Minutes, def.Seconds, def.Milliseconds, def.Frames }.Any(id => _node.Settings.FirstOrDefault(s => s.Id == id)?.IsDriven == true);
        _roller.SetInteractive(!driven);
        if (first || Math.Abs(t - _rollerSeen) > 1e-9 || double.IsNaN(_rollerSeen)) { _roller.Show(t, !first); _rollerSeen = t; }
    }

    private RampControl? _ramp;
    private RegionPicker? _region;
    private CurveGraph? _curve;
    private EqGraph? _eq;
    private ChannelGrid? _channels;
    public CurveGraph? Curve => _curve;
    public EqGraph? Eq => _eq;
    public ChannelGrid? Channels => _channels;
    /// <summary>The picture with a rectangle on it (Crop, Delogo, Drawbox, Pad; null on other nodes).</summary>
    public RegionPicker? Region => _region;
    public RampControl? Ramp => _ramp;

    private string ResultKey() => !_node.HasResult ? "" : _node.Analysis is { } a ? a.Phase + a.Title + string.Join("\n", a.Lines.Take(NodeLayout.MaxResultLines)) : "none";

    /// <summary>The box at the bottom of an inspection node: what was found, or why nothing is shown yet.</summary>
    private Control ResultPanel()
    {
        var a = _node.Analysis;
        var phase = a?.Phase ?? AnalysisPhase.Waiting;
        var accent = phase switch { AnalysisPhase.Ready => "#4CC38A", AnalysisPhase.Measuring => "#E5C07B", AnalysisPhase.Failed => "#F07178", _ => "#8D8F9B" };
        var lines = a?.Lines ?? new[] { "Connect something to measure." };
        var panel = new StackPanel { Spacing = 0 };
        panel.Children.Add(new TextBlock
        {
            Name = "ResultTitle", Text = (phase == AnalysisPhase.Measuring ? "⏳ " : phase == AnalysisPhase.Ready ? "● " : "○ ") + (a?.Title ?? "Result"),
            FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse(accent)), Height = NodeLayout.ResultHeaderHeight,
            VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 5, 0, 0),
        });
        foreach (var line in lines.Take(NodeLayout.MaxResultLines))
            panel.Children.Add(new TextBlock
            {
                Text = line, FontSize = 11.5, Height = NodeLayout.ResultLineHeight, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Color.Parse(phase == AnalysisPhase.Measuring ? "#8D8F9B" : "#D6DEEB")),
            });
        var box = new Border
        {
            Name = "AnalysisResult", Margin = new Thickness(FieldMargin - 4, 0, 6, 0), Padding = new Thickness(8, 0, 6, 0), Height = _node.ResultHeight - 4,
            CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Color.Parse("#1B1E26")), BorderBrush = new SolidColorBrush(Color.Parse("#2F3541")),
            BorderThickness = new Thickness(1), Child = panel, VerticalAlignment = VerticalAlignment.Top,
        };
        ToolTip.SetTip(box, "What this node measured. It updates by itself a moment after you change the graph.");
        return new Border { Height = _node.ResultHeight, Padding = new Thickness(0, 2, 0, 0), Child = box };
    }

    private Control Build()
    {
        var stack = new StackPanel { Orientation = Orientation.Vertical };
        if (_node.HasRamp) { _ramp = new RampControl(_node, _vm); stack.Children.Add(_ramp); }
        if (_node.HasRegion) { _region = new RegionPicker(_node, _vm, large: false) { Margin = new Thickness(FieldMargin - 4, 2, 6, 4) }; stack.Children.Add(_region); }
        if (_node.HasGraph)
        {
            var margin = new Thickness(FieldMargin - 4, 2, 6, 4);
            switch (_node.Graph)
            {
                case GraphKind.Curve: _curve = new CurveGraph(_node, _vm, large: false) { Margin = margin }; stack.Children.Add(_curve); break;
                case GraphKind.Eq: _eq = new EqGraph(_node, _vm, large: false) { Margin = margin }; stack.Children.Add(_eq); break;
                default: _channels = new ChannelGrid(_node, _vm, large: false) { Margin = margin }; stack.Children.Add(_channels); break;
            }
        }
        if (_node.HasRoller) { _roller = BuildRoller(); stack.Children.Add(_roller); }
        foreach (var s in _node.PrimarySettings) stack.Children.Add(Row(s));

        if (_node.AdvancedSettings.Count > 0)
        {
            var toggle = new Button
            {
                Content = (_node.AdvancedOpen ? "▾  Advanced" : "▸  Advanced") + $"  ({_node.AdvancedSettings.Count})",
                Height = NodeLayout.SectionHeight, MinHeight = 0, Padding = new Thickness(FieldMargin, 0, 8, 0), FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = LabelBrush, Name = "AdvancedToggle", FontWeight = FontWeight.Normal,
            };
            ToolTip.SetTip(toggle, "Settings most people never need to change.");
            toggle.Click += (_, _) => _vm.ToggleAdvanced(_node);
            stack.Children.Add(toggle);
            if (_node.AdvancedOpen) foreach (var s in _node.AdvancedSettings) stack.Children.Add(Row(s));
        }
        if (_node.HasResult) stack.Children.Add(ResultPanel());
        return stack;
    }

    /// <summary>Distance from the node's left edge to a row's label: room for the field's socket, which sits on the edge.</summary>
    public const double FieldMargin = 15;

    /// <summary>What stands in for a field's box while its socket has a line on it: the value that arrives, read-only.</summary>
    private static Control DrivenBox(SettingViewModel setting)
    {
        var value = setting.DrivenText;
        var text = new TextBlock
        {
            Text = value.Length > 0 ? value : "connected", FontSize = 12, FontStyle = FontStyle.Italic, VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.Parse(value.Length > 0 ? "#B9BBC6" : "#8D8F9B")), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 6, 0),
        };
        var box = new Border
        {
            Name = "DrivenField", Height = SettingEditors.ControlHeight, CornerRadius = new CornerRadius(3), Child = text,
            Background = new SolidColorBrush(Color.Parse("#25262C")), BorderBrush = new SolidColorBrush(Color.Parse("#3A3B45")), BorderThickness = new Thickness(1),
        };
        ToolTip.SetTip(box, "Filled in by the socket on the left: what is connected there decides this value. Disconnect it to type here again.");
        return box;
    }

    private Control Row(SettingViewModel setting)
    {
        // The left margin leaves the socket on the node's edge (and its grab area) clear of the row.
        var grid = new Grid { Height = NodeLayout.SettingRowHeight, Margin = new Thickness(FieldMargin, 0, 8, 0), ColumnDefinitions = new ColumnDefinitions("*,1.7*"), Background = Brushes.Transparent };
        ToolTip.SetTip(grid, string.IsNullOrWhiteSpace(setting.Quick) ? setting.Name : setting.Name + "\n" + setting.Quick);
        var label = new TextBlock
        {
            Text = setting.Name, FontSize = 11.5, Foreground = LabelBrush, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0), IsHitTestVisible = false,
        };
        var editor = setting.IsDriven ? DrivenBox(setting) : SettingEditors.Create(setting, _browse, _cleanup);
        editor.VerticalAlignment = VerticalAlignment.Center;
        if (setting.IsBool && !setting.IsDriven) editor.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(editor, 1);
        grid.Children.Add(label); grid.Children.Add(editor);
        _editors[setting.Id] = editor is Grid g && g.Children.Count > 0 ? g.Children[0] as Control ?? editor : editor;
        return grid;
    }
}
