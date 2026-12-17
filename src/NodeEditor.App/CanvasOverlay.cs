using Avalonia.Controls;
using Avalonia.Media;

namespace NodeEditor.App;

/// <summary>
/// Sits above the node controls and draws what must never be hidden by them: the line being dragged and its explanation,
/// alignment guides, the selection box and the minimap. It takes no input.
/// </summary>
public sealed class CanvasOverlay : Control
{
    private readonly NodeCanvas _canvas;

    public CanvasOverlay(NodeCanvas canvas)
    {
        _canvas = canvas;
        IsHitTestVisible = false;
        ClipToBounds = true;
        canvas.Overlay = this;
    }

    public override void Render(DrawingContext context) => _canvas.RenderOverlay(context);
}
