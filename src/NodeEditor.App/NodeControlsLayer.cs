using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// The settings inside every node: one <see cref="NodeBodyView"/> per node, placed over the canvas with the same zoom and pan
/// so each sits exactly in its node. Empty areas of this layer do not take clicks, so the canvas under it works as before.
/// </summary>
public sealed class NodeControlsLayer : Panel
{
    private readonly NodeCanvas _canvas;
    private readonly CanvasViewModel _vm;
    private readonly Dictionary<NodeViewModel, NodeBodyView> _bodies = new();
    private readonly Action<SettingViewModel> _browse;
    private bool _pending;

    public NodeControlsLayer(NodeCanvas canvas, CanvasViewModel vm, Action<SettingViewModel> browse)
    {
        _canvas = canvas; _vm = vm; _browse = browse;
        ClipToBounds = true;
        canvas.ViewChanged += Reposition;
        // While something is carried with the pointer, the boxes inside nodes must not catch it: moves and clicks go to the canvas.
        canvas.CarryingChanged += carrying => IsHitTestVisible = !carrying;
        vm.Invalidated += OnInvalidated;
        vm.Nodes.CollectionChanged += (_, _) => Rebuild();
        // Wheel over a node's controls still zooms the graph; the controls themselves never use the wheel.
        AddHandler(PointerWheelChangedEvent, OnWheel, Avalonia.Interactivity.RoutingStrategies.Bubble);
        Rebuild();
    }

    /// <summary>The control group of a node (for tests and for focusing).</summary>
    public NodeBodyView? BodyOf(NodeViewModel node) => _bodies.GetValueOrDefault(node);
    public IReadOnlyCollection<NodeBodyView> Bodies => _bodies.Values;

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Handled) return;
        _canvas.ZoomAt(e.GetPosition(_canvas), e.Delta.Y);
        e.Handled = true;
    }

    private void OnInvalidated()
    {
        // Heights and widths change through the view model; coalesce into one update per UI turn.
        if (_pending) return;
        _pending = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { _pending = false; Reposition(); }, Avalonia.Threading.DispatcherPriority.Render);
    }

    private void Rebuild()
    {
        foreach (var gone in _bodies.Keys.Except(_vm.Nodes).ToList())
        {
            Children.Remove(_bodies[gone]); _bodies[gone].Detach(); _bodies.Remove(gone);
        }
        foreach (var node in _vm.Nodes)
        {
            if (_bodies.ContainsKey(node)) continue;
            var body = new NodeBodyView(node, _vm, _browse);
            _bodies[node] = body;
            Children.Add(body);
        }
        Reposition();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e) { base.OnSizeChanged(e); Reposition(); }

    /// <summary>Moves every group of controls to its node under the canvas's current zoom and pan.</summary>
    public void Reposition()
    {
        var s = _canvas.Scale; var o = _canvas.Offset;
        var nodes = _vm.Nodes;
        for (var i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            if (!_bodies.TryGetValue(n, out var body)) continue;
            body.Sync();
            var visible = n.BodyHeight > 0;
            body.IsVisible = visible;
            if (!visible) continue;

            body.Width = n.Width; body.Height = n.BodyHeight;
            body.InvalidateMeasure();
            body.RenderTransformOrigin = RelativePoint.TopLeft;
            body.RenderTransform = new MatrixTransform(new Matrix(s, 0, 0, s, o.X + n.X * s, o.Y + n.BodyTop * s));
            body.ZIndex = i;

            // A node drawn in front of this one hides the part of its controls it covers.
            var mine = new Rect(n.X, n.BodyTop, n.Width, n.BodyHeight);
            var covers = new List<Rect>();
            for (var j = i + 1; j < nodes.Count; j++)
            {
                var other = new Rect(nodes[j].X, nodes[j].Y, nodes[j].Width, nodes[j].Height);
                var hit = mine.Intersect(other);
                if (hit.Width > 0 && hit.Height > 0) covers.Add(hit.Translate(new Vector(-mine.X, -mine.Y)));
            }
            body.Clip = covers.Count == 0 ? null
                : new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, mine.Width, mine.Height)),
                    new GeometryGroup { FillRule = FillRule.NonZero, Children = new GeometryCollection(covers.Select(r => (Geometry)new RectangleGeometry(r))) });
        }

        // The minimap is drawn on the overlay above this layer; keep controls out from under it.
        Clip = _canvas.MinimapBounds is { } map && Bounds.Width > 0
            ? new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(Bounds.Size)), new RectangleGeometry(map))
            : null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var c in Children)
            if (c is NodeBodyView b) b.Measure(new Size(Finite(b.Width), Finite(b.Height)));
        return new Size(Finite(availableSize.Width), Finite(availableSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var c in Children)
            if (c is NodeBodyView b) b.Arrange(new Rect(0, 0, Finite(b.Width), Finite(b.Height)));
        return finalSize;
    }

    private static double Finite(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : v;
}
