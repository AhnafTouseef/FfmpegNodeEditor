using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// The Settings section of the properties panel: the very controls the node has (sliders, rollers, colour wheel, trim ramp, dropdowns,
/// Advanced section), built by the same code, bound to the same settings. Nothing the node offers is left out, and a change on either
/// side shows on the other at once.
/// </summary>
public sealed class PanelBodyHost : Border
{
    private CanvasViewModel? _vm;
    private NodeViewModel? _node;
    private NodeBodyView? _body;
    private Action<SettingViewModel>? _browse;
    private bool _pending;

    /// <summary>The copy of the node's controls shown now (tests look inside it).</summary>
    public NodeBodyView? Body => _body;

    public PanelBodyHost() { HorizontalAlignment = HorizontalAlignment.Stretch; }

    /// <summary>Shows the settings of <paramref name="node"/> (or nothing for null).</summary>
    public void Show(CanvasViewModel vm, NodeViewModel? node, Action<SettingViewModel> browse)
    {
        if (ReferenceEquals(node, _node) && ReferenceEquals(vm, _vm)) { Update(); return; }
        Detach();
        _vm = vm; _node = node; _browse = browse;
        if (node is null) { IsVisible = false; return; }
        _body = new NodeBodyView(node, vm, browse) { HorizontalAlignment = HorizontalAlignment.Stretch, Width = double.NaN };
        Child = _body;
        vm.Invalidated += OnInvalidated;
        Update();
    }

    private void Detach()
    {
        if (_vm is not null) _vm.Invalidated -= OnInvalidated;
        _body?.Detach();
        Child = null; _body = null; _node = null; _vm = null;
    }

    private void OnInvalidated()
    {
        if (_pending) return;
        _pending = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { _pending = false; Update(); }, Avalonia.Threading.DispatcherPriority.Render);
    }

    private void Update()
    {
        if (_body is null || _node is null) return;
        _body.Sync();
        var height = _node.ExpandedBodyHeight;
        _body.Height = height;
        IsVisible = height > 0;
    }
}
