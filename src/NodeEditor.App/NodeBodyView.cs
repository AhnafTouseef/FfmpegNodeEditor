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
        var signature = string.Join(",", _node.PrimarySettings.Select(s => s.Id)) + "|" + string.Join(",", _node.AdvancedSettings.Select(s => s.Id)) + "|" + _node.AdvancedOpen;
        if (signature == _signature) return;
        _signature = signature;
        Detach();
        Child = Build();
    }

    public void Detach()
    {
        foreach (var undo in _cleanup) undo();
        _cleanup.Clear(); _editors.Clear();
    }

    private Control Build()
    {
        var stack = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var s in _node.PrimarySettings) stack.Children.Add(Row(s));

        if (_node.AdvancedSettings.Count > 0)
        {
            var toggle = new Button
            {
                Content = (_node.AdvancedOpen ? "▾  Advanced" : "▸  Advanced") + $"  ({_node.AdvancedSettings.Count})",
                Height = NodeLayout.SectionHeight, MinHeight = 0, Padding = new Thickness(8, 0), FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = LabelBrush, Name = "AdvancedToggle", FontWeight = FontWeight.Normal,
            };
            ToolTip.SetTip(toggle, "Settings most people never need to change.");
            toggle.Click += (_, _) => _vm.ToggleAdvanced(_node);
            stack.Children.Add(toggle);
            if (_node.AdvancedOpen) foreach (var s in _node.AdvancedSettings) stack.Children.Add(Row(s));
        }
        return stack;
    }

    private Control Row(SettingViewModel setting)
    {
        var grid = new Grid { Height = NodeLayout.SettingRowHeight, Margin = new Thickness(8, 0), ColumnDefinitions = new ColumnDefinitions("*,1.7*"), Background = Brushes.Transparent };
        ToolTip.SetTip(grid, string.IsNullOrWhiteSpace(setting.Quick) ? setting.Name : setting.Name + "\n" + setting.Quick);
        var label = new TextBlock
        {
            Text = setting.Name, FontSize = 11.5, Foreground = LabelBrush, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0), IsHitTestVisible = false,
        };
        var editor = SettingEditors.Create(setting, _browse, _cleanup);
        editor.VerticalAlignment = VerticalAlignment.Center;
        if (setting.IsBool) editor.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(editor, 1);
        grid.Children.Add(label); grid.Children.Add(editor);
        _editors[setting.Id] = editor is Grid g && g.Children.Count > 0 ? g.Children[0] as Control ?? editor : editor;
        return grid;
    }
}
