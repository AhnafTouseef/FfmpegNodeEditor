using Avalonia.Platform.Storage;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// Draws a <see cref="CanvasViewModel"/> and forwards pointer input to it. It contains no editing logic:
/// hit-testing, selection, moving, connecting and the explanations all come from the view model.
/// It draws its own background; headless tests confirm empty-space clicks reach it.
/// </summary>
public sealed class NodeCanvas : Control
{
    /// <summary>The path the mouse took during a cut or reroute stroke (canvas coordinates): the stroke follows the mouse, it is not a straight line.</summary>
    private readonly List<Point> _stroke = new();

    private enum Gesture { None, Pan, Move, Connect, Band, Frame, FrameResize, Waypoint, Minimap, ResizeNode, Cut, Grab, Lazy, Reroute }

    private CanvasViewModel? _vm;
    private double _scaleValue = 1;
    private Vector _offsetValue = new(40, 110);   // room under the header strip at the top left
    private double _scale { get => _scaleValue; set { _scaleValue = value; ViewChanged?.Invoke(); } }
    private Vector _offset { get => _offsetValue; set { _offsetValue = value; ViewChanged?.Invoke(); } }
    private NodeViewModel? _resizeNode;
    private CanvasViewModel.EdgeSide _resizeSide;
    private PortViewModel? _hoverPort;
    private (NodeViewModel Node, CanvasViewModel.EdgeSide Side)? _hoverEdge;
    private Gesture _gesture;
    private Point _lastCanvas, _lastScreen, _bandStart, _bandEnd, _moveStart, _pointerCanvas, _pointerScreen, _cutStart, _cutEnd;
    private bool _moved;
    private bool _detachOnMove;

    private static readonly Typeface Face = new("Segoe UI, Inter, Helvetica, Arial, sans-serif");
    private static readonly Typeface Bold = new("Segoe UI, Inter, Helvetica, Arial, sans-serif", FontStyle.Normal, FontWeight.SemiBold, FontStretch.Normal);

    public NodeCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    /// <summary>The data format the palette puts on a drag: the node type id (or "template:name").</summary>
    public const string DragFormat = "ffmpeg-node-editor/node-type";

    /// <summary>Shift+A: the window shows its Add menu here (the pointer's place in this control, and the same place on the canvas).</summary>
    public event Action<Point, Point>? AddMenuRequested;
    /// <summary>F1: the shell opens its shortcut list.</summary>
    public event Action? ShortcutsRequested;

    /// <summary>True while selected nodes are being carried with the mouse (G, or right after Shift+D).</summary>
    public bool IsGrabbing => _gesture == Gesture.Grab;

    /// <summary>Starts carrying the selected nodes with the pointer, as Blender's G does. A click puts them down; Esc or a right-click puts them back.</summary>
    // The pointer's place in the window, tracked even while a menu covers the canvas, so a node chosen from a menu can appear under it.
    private Point? _windowPointer;
    private TopLevel? _trackedTop;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _trackedTop = TopLevel.GetTopLevel(this);
        _trackedTop?.AddHandler(PointerMovedEvent, TrackWindowPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _trackedTop?.RemoveHandler(PointerMovedEvent, TrackWindowPointer);
        _trackedTop = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void TrackWindowPointer(object? sender, PointerEventArgs e) { if (_trackedTop is not null) _windowPointer = e.GetPosition(_trackedTop); }

    /// <summary>A node was just chosen from a menu: it is centred under the pointer and carried with it until a click puts it down (Esc or right-click removes it).</summary>
    private void BeginPlacement(NodeViewModel node, int undoMark)
    {
        if (_vm is null) return;
        if (_gesture != Gesture.None) { _vm.EndMove(); return; }
        Point at = _pointerCanvas;
        if (_windowPointer is { } w && _trackedTop is not null && _trackedTop.TranslatePoint(w, this) is { } local && new Rect(Bounds.Size).Contains(local)) at = ToCanvas(local);
        double dx = at.X - node.Width / 2 - node.X, dy = at.Y - NodeLayout.HeaderHeight / 2 - node.Y;
        _grabUndoMark = undoMark; _grabSelection = new();
        _gesture = Gesture.Grab; _moved = true; _pointerCanvas = at;
        _moveStart = new Point(at.X - dx, at.Y - dy);
        _vm.MoveTotal(dx, dy, 0);
        Focus(); Redraw();
    }

    // Houdini-style connecting: a click on a socket (press and release without moving) leaves the line on the cursor until the next click.
    private bool _connectSticky, _connectMoved;
    private Point _connectDown;

    private void EndConnectGesture()
    {
        _gesture = Gesture.None; _connectSticky = false;
        _connectPointer?.Capture(null); _connectPointer = null;
        Redraw();
    }

    private IPointer? _connectPointer;

    private int _grabUndoMark;
    private List<Guid> _grabSelection = new();

    /// <summary>G: carries the selected nodes with the mouse. A click puts them down; Esc or a right-click puts them back as if nothing happened.</summary>
    public void StartGrab(bool duplicateFirst = false, bool keepInputLinks = false)
    {
        if (_vm is null || _vm.SelectedNodes.Count == 0 || _gesture != Gesture.None) return;
        _grabUndoMark = _vm.Editor.UndoCount;
        _grabSelection = _vm.SelectedNodes.Select(n => n.Id).ToList();
        if (duplicateFirst) _vm.BeginDuplicateMove(keepInputLinks);           // the copies start exactly on the originals, as in Blender
        else _vm.BeginMove();
        _gesture = Gesture.Grab; _moveStart = _pointerCanvas; _moved = true;
        Redraw();
    }

    private void EndGrab(bool keep)
    {
        if (_vm is null || _gesture != Gesture.Grab) return;
        if (!keep) _vm.CancelInsertTarget();
        _vm.EndMove();
        _gesture = Gesture.None;
        if (!keep)
        {
            // Cancelled: undo back to where it started, so no step is left behind and a Shift+D copy disappears too.
            while (_vm.Editor.UndoCount > _grabUndoMark) _vm.Editor.Undo();
            _vm.SelectNodes(_grabSelection);
        }
        Redraw();
    }

    /// <summary>The pointer's last place in this control, for opening menus where the person is looking.</summary>
    public Point PointerScreen => _pointerScreen;

    /// <summary>Raised whenever zoom or pan changes, so controls drawn on top of the canvas can follow at once.</summary>
    public event Action? ViewChanged;

    /// <summary>The layer drawn above the node controls (drag line, guides, minimap). Without one the canvas draws these itself.</summary>
    public CanvasOverlay? Overlay { get; set; }

    public double Scale => _scale;
    public Vector Offset => _offset;

    /// <summary>The last context menu that was shown (also lets tests look at it without a real popup).</summary>
    public IReadOnlyList<MenuEntry> LastMenu { get; private set; } = Array.Empty<MenuEntry>();

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DragFormat) || e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.Data.Get(DragFormat) is string id) DropNode(id, e.GetPosition(this));
        else if (e.Data.GetFiles() is { } files)
        {
            // Files from the file manager: each becomes the right input node, filled in, at the drop point.
            var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
            if (paths.Count > 0) DropFiles(paths, e.GetPosition(this));
        }
        e.Handled = true;
    }

    /// <summary>Imports media files dropped at a screen position (see <see cref="CanvasViewModel.ImportFiles"/>).</summary>
    public void DropFiles(IReadOnlyList<string> paths, Point screen)
    {
        if (_vm is null) return;
        var p = ToCanvas(screen);
        _vm.ImportFiles(paths, p.X - NodeLayout.Width / 2, p.Y - NodeLayout.HeaderHeight / 2);
    }

    /// <summary>Adds a node type (or a saved group) so it is centred on a screen position. Used by dropping from the palette.</summary>
    public void DropNode(string typeId, Point screen)
    {
        if (_vm is null) return;
        var p = ToCanvas(screen);
        if (typeId.StartsWith("template:")) _vm.InsertTemplate(typeId["template:".Length..], p.X - NodeLayout.Width / 2, p.Y - 20);
        else _vm.AddNode(typeId, p.X - NodeLayout.Width / 2, p.Y - NodeLayout.HeaderHeight / 2);
    }

    // ------------------------------------------------------------------ view control

    public void CenterOn(Point canvasPoint)
    {
        _offset = new Vector(Bounds.Width / 2 - canvasPoint.X * _scale, Bounds.Height / 2 - canvasPoint.Y * _scale);
        Redraw();
    }

    private Rect? ContentBounds(bool selectionOnly)
    {
        if (_vm is null) return null;
        var rects = new List<Rect>();
        if (selectionOnly)
        {
            rects.AddRange(_vm.SelectedNodes.Select(n => new Rect(n.X, n.Y, n.Width, n.Height)));
            if (_vm.SelectedFrame is { } sf) rects.Add(new Rect(sf.X, sf.Y, sf.Width, sf.Height));
        }
        else
        {
            rects.AddRange(_vm.Nodes.Select(n => new Rect(n.X, n.Y, n.Width, n.Height)));
            rects.AddRange(_vm.Frames.Select(f => new Rect(f.X, f.Y, f.Width, f.Height)));
        }
        if (rects.Count == 0) return null;
        return rects.Aggregate((a, b) => a.Union(b));
    }

    /// <summary>Zooms and pans so everything (or only the selection) fits in the window.</summary>
    public void ZoomToFit(bool selectionOnly = false)
    {
        var box = ContentBounds(selectionOnly) ?? (selectionOnly ? ContentBounds(false) : null);
        if (box is not { } b || Bounds.Width < 10 || Bounds.Height < 10) return;
        const double margin = 70;
        const double topInset = 56;      // the mode/Add header lies over the top left of the canvas
        _scale = Math.Clamp(Math.Min((Bounds.Width - margin) / Math.Max(b.Width, 1), (Bounds.Height - margin - topInset) / Math.Max(b.Height, 1)), 0.25, 1.5);
        _offset = new Vector(Math.Round(Bounds.Width / 2 - b.Center.X * _scale), Math.Round(topInset + (Bounds.Height - topInset) / 2 - b.Center.Y * _scale));   // whole pixels keep lines and sockets crisp
        Redraw();
    }

    // ------------------------------------------------------------------ view model wiring

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) { _vm.Invalidated -= Redraw; _vm.FitRequested -= ZoomToFit; _vm.PlacementRequested -= BeginPlacement; }
        _vm = DataContext as CanvasViewModel;
        if (_vm is not null) { _vm.Invalidated += Redraw; _vm.FitRequested += ZoomToFit; _vm.PlacementRequested += BeginPlacement; }
        Redraw();
    }

    /// <summary>Where the middle of the visible area is, in canvas coordinates (new nodes appear here).</summary>
    public Point ViewCenter => ToCanvas(new Point(Bounds.Width / 2, Bounds.Height / 2));

    private Point ToCanvas(Point screen) => new((screen.X - _offset.X) / _scale, (screen.Y - _offset.Y) / _scale);

    /// <summary>Redraws the canvas and the overlay above it.</summary>
    public void Redraw()
    {
        InvalidateVisual(); Overlay?.InvalidateVisual();
        var carrying = IsCarrying;
        if (carrying != _wasCarrying) { _wasCarrying = carrying; CarryingChanged?.Invoke(carrying); }
    }

    /// <summary>Something is being carried with the pointer (nodes after G / Shift+D / Add, or a line after a click on a socket).</summary>
    public bool IsCarrying => _gesture == Gesture.Grab || (_gesture == Gesture.Connect && _connectSticky);
    private bool _wasCarrying;

    /// <summary>Raised when carrying starts or stops, so the node controls can let the pointer through to the canvas meanwhile.</summary>
    public event Action<bool>? CarryingChanged;

    // ------------------------------------------------------------------ colours

    /// <summary>A socket type's colour, from the shared definitions.</summary>
    private static Color SocketColor(SocketAppearance a) => Color.Parse(a.ColorHex);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static readonly Color NodeBackground = Color.Parse("#3A3B42");

    private static readonly Color Error = Color.Parse("#E5484D");
    private static readonly Color Warning = Color.Parse("#F5A524");
    private static readonly Color Good = Color.Parse("#46D369");
    // Blender's node editor: flat dark grey with a field of small dots.
    private static readonly IBrush Backdrop = new SolidColorBrush(Color.Parse("#303030"));
    private static readonly Color BackdropColour = Color.Parse("#303030");

    private static FormattedText Text(string text, double size, IBrush brush, bool bold = false) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? Bold : Face, size, brush);

    // ------------------------------------------------------------------ rendering

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Backdrop, null, new Rect(Bounds.Size));
        DrawGrid(context);
        if (_vm is null) return;

        using (context.PushTransform(Matrix.CreateScale(_scale, _scale) * Matrix.CreateTranslation(_offset.X, _offset.Y)))
        {
            foreach (var f in _vm.Frames) DrawFrame(context, f);
            foreach (var c in _vm.Connections) DrawConnection(context, c);
            foreach (var n in _vm.Nodes) DrawNode(context, n);
            foreach (var c in _vm.Connections) DrawWaypoints(context, c);
        }
        if (Overlay is null) RenderOverlay(context);
    }

    /// <summary>What is drawn above the node controls: alignment guides, the line being dragged, the selection box, the minimap.</summary>
    public void RenderOverlay(DrawingContext context)
    {
        if (_vm is null) return;
        using (context.PushTransform(Matrix.CreateScale(_scale, _scale) * Matrix.CreateTranslation(_offset.X, _offset.Y)))
        {
            DrawGuides(context);
            DrawDraft(context);
            if (_gesture is Gesture.Cut or Gesture.Reroute)
                DrawStroke(context, new Pen(new SolidColorBrush(Color.Parse(_gesture == Gesture.Cut ? "#FF6B6B" : "#5AA9FF")), 2 / _scale, DashStyle.Dash, PenLineCap.Round));
            else if (_gesture == Gesture.Lazy)
            {
                var from = _vm.NodeAt(_cutStart.X, _cutStart.Y); var over = _vm.NodeAt(_cutEnd.X, _cutEnd.Y);
                var ok = from is not null && over is not null && !ReferenceEquals(from, over);
                context.DrawLine(new Pen(new SolidColorBrush(ok ? Good : Color.Parse("#9DA0AC")), 2.5 / _scale, DashStyle.Dash, PenLineCap.Round), _cutStart, _cutEnd);
                if (over is not null && from is not null && !ReferenceEquals(from, over))
                    context.DrawRectangle(null, new Pen(new SolidColorBrush(Good), 2 / _scale), new Rect(over.X - 3, over.Y - 3, over.Width + 6, over.Height + 6), 9, 9);
            }
            if (_gesture == Gesture.Band)
                context.DrawRectangle(new SolidColorBrush(Color.FromArgb(30, 90, 169, 255)), new Pen(new SolidColorBrush(Color.Parse("#5AA9FF")), 1 / _scale),
                    new Rect(new Point(Math.Min(_bandStart.X, _bandEnd.X), Math.Min(_bandStart.Y, _bandEnd.Y)),
                             new Point(Math.Max(_bandStart.X, _bandEnd.X), Math.Max(_bandStart.Y, _bandEnd.Y))));   // dragging left or up gives a negative size; draw it the right way round
        }
        if (_vm.ShowMinimap) DrawMinimap(context);
    }

    /// <summary>The minimap's rectangle in this control's coordinates, or null when it is hidden. Node controls stay clear of it.</summary>
    public Rect? MinimapBounds => _vm is { ShowMinimap: true } ? MapRect : null;

    private static Color FrameColor(string name) => Color.Parse(NodeEditor.Core.Graph.FrameColors.Hex(name));

    private void DrawFrame(DrawingContext context, FrameViewModel f)
    {
        var c = FrameColor(f.Color);
        var body = new Rect(f.X, f.Y, f.Width, f.Height);
        var border = new Pen(new SolidColorBrush(f.IsSelected ? Colors.White : Color.FromArgb(150, c.R, c.G, c.B)), f.IsSelected ? 2.5 : 1.5);
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(26, c.R, c.G, c.B)), border, body, 10, 10);
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(85, c.R, c.G, c.B)), null, new Rect(f.X + 1, f.Y + 1, f.Width - 2, FrameViewModel.TitleHeight - 1), 9, 9);
        var title = Text(f.Title, 13, Brushes.White, bold: true);
        title.MaxTextWidth = Math.Max(20, f.Width - 24); title.MaxLineCount = 1; title.Trimming = TextTrimming.CharacterEllipsis;
        context.DrawText(title, new Point(f.X + 12, f.Y + 5));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(f.Right - 4, f.Bottom - 16), true);
            ctx.LineTo(new Point(f.Right - 4, f.Bottom - 4)); ctx.LineTo(new Point(f.Right - 16, f.Bottom - 4));
            ctx.EndFigure(true);
        }
        context.DrawGeometry(new SolidColorBrush(Color.FromArgb(170, c.R, c.G, c.B)), null, g);
    }

    private void DrawWaypoints(DrawingContext context, ConnectionViewModel c)
    {
        if (c.Waypoints.Count == 0) return;
        var colour = c.Severity == Severity.Error ? Error : c.Severity == Severity.Warning ? Warning : SocketColor(c.Appearance);
        foreach (var w in c.Waypoints)
            context.DrawEllipse(new SolidColorBrush(BackdropColour), new Pen(new SolidColorBrush(colour), 2.5), new Point(w.X, w.Y), 5.5, 5.5);
    }

    private void DrawGuides(DrawingContext context)
    {
        if (_vm is null || _vm.Guides.Count == 0) return;
        var pen = new Pen(new SolidColorBrush(Color.Parse("#FF5CA8")), 1 / _scale, DashStyle.Dash);
        foreach (var g in _vm.Guides)
            context.DrawLine(pen, g.Vertical ? new Point(g.Position, g.From) : new Point(g.From, g.Position),
                                  g.Vertical ? new Point(g.Position, g.To) : new Point(g.To, g.Position));
    }

    // ---- minimap

    private const double MapW = 210, MapH = 140, MapMargin = 12;
    private Rect MapRect => new(Bounds.Width - MapW - MapMargin, Bounds.Height - MapH - MapMargin, MapW, MapH);

    /// <summary>The canvas area the minimap shows: all content plus the current view, with a little room.</summary>
    private Rect MapWorld()
    {
        var view = new Rect(ToCanvas(new Point(0, 0)), ToCanvas(new Point(Bounds.Width, Bounds.Height)));
        var all = ContentBounds(false);
        var world = all is { } a ? a.Union(view) : view;
        return world.Inflate(40);
    }

    private (double Scale, Point Origin) MapTransform(Rect world)
    {
        var map = MapRect;
        var s = Math.Min(map.Width / world.Width, map.Height / world.Height);
        return (s, new Point(map.X + (map.Width - world.Width * s) / 2 - world.X * s, map.Y + (map.Height - world.Height * s) / 2 - world.Y * s));
    }

    private void DrawMinimap(DrawingContext context)
    {
        if (_vm is null) return;
        var map = MapRect;
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(215, 18, 19, 23)), new Pen(new SolidColorBrush(Color.Parse("#4A4B55")), 1), map, 6, 6);
        using var clip = context.PushClip(map);
        var world = MapWorld(); var (s, o) = MapTransform(world);
        Rect Map(double x, double y, double w, double h) => new(o.X + x * s, o.Y + y * s, Math.Max(2, w * s), Math.Max(2, h * s));
        foreach (var f in _vm.Frames)
        {
            var c = FrameColor(f.Color);
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(50, c.R, c.G, c.B)), new Pen(new SolidColorBrush(Color.FromArgb(140, c.R, c.G, c.B)), 1), Map(f.X, f.Y, f.Width, f.Height));
        }
        foreach (var n in _vm.Nodes)
            context.DrawRectangle(new SolidColorBrush(n.IsSelected ? Color.Parse("#5AA9FF") : Color.Parse("#8A8C98")), null, Map(n.X, n.Y, n.Width, n.Height), 1, 1);
        var view = new Rect(ToCanvas(new Point(0, 0)), ToCanvas(new Point(Bounds.Width, Bounds.Height)));
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)), new Pen(Brushes.White, 1.2), Map(view.X, view.Y, view.Width, view.Height));
    }

    private void MinimapTo(Point screen)
    {
        var world = MapWorld(); var (s, o) = MapTransform(world);
        CenterOn(new Point((screen.X - o.X) / s, (screen.Y - o.Y) / s));
    }

    /// <summary>
    /// Blender-style background: small dots every 20 canvas units with a slightly bigger, brighter dot every fifth one.
    /// Zooming out fades the small dots away and promotes the large ones, zooming in keeps them in step with the nodes.
    /// Faint lines through the dots are drawn only when the user switched them on.
    /// </summary>
    private void DrawGrid(DrawingContext context)
    {
        var worldStep = CanvasViewModel.DotSpacing;
        var step = worldStep * _scale;
        while (step < 12) { step *= 5; worldStep *= 5; }          // far out: only what used to be the large dots remain
        var fade = Math.Clamp((step - 12) / 14, 0, 1);              // minor dots fade in between 12 and 26 px
        var major = step * 5;
        var firstX = (int)Math.Floor(-_offset.X / step); var firstY = (int)Math.Floor(-_offset.Y / step);

        if (_vm?.ShowGridLines == true)
        {
            var minorLine = new Pen(new SolidColorBrush(Color.FromArgb((byte)(16 * fade), 255, 255, 255)), 1);
            var majorLine = new Pen(new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), 1);
            for (var i = firstX; ; i++)
            {
                var x = Math.Round(_offset.X + i * step) + 0.5;
                if (x > Bounds.Width) break;
                context.DrawLine(Mod(i, 5) == 0 ? majorLine : minorLine, new Point(x, 0), new Point(x, Bounds.Height));
            }
            for (var j = firstY; ; j++)
            {
                var y = Math.Round(_offset.Y + j * step) + 0.5;
                if (y > Bounds.Height) break;
                context.DrawLine(Mod(j, 5) == 0 ? majorLine : minorLine, new Point(0, y), new Point(Bounds.Width, y));
            }
        }

        var small = new StreamGeometry(); var large = new StreamGeometry();
        using (var gs = small.Open())
        using (var gl = large.Open())
        {
            for (var i = firstX; ; i++)
            {
                var x = Math.Round(_offset.X + i * step);
                if (x > Bounds.Width + 2) break;
                for (var j = firstY; ; j++)
                {
                    var y = Math.Round(_offset.Y + j * step);
                    if (y > Bounds.Height + 2) break;
                    if (Mod(i, 5) == 0 && Mod(j, 5) == 0) Square(gl, x, y, 1.5);
                    else if (fade > 0) Square(gs, x, y, 1);
                }
            }
        }
        context.DrawGeometry(new SolidColorBrush(Color.FromArgb((byte)(46 * fade), 255, 255, 255)), null, small);
        context.DrawGeometry(new SolidColorBrush(Color.FromArgb(78, 255, 255, 255)), null, large);
        _ = major;
    }

    private static int Mod(int v, int m) => ((v % m) + m) % m;

    private static void Square(StreamGeometryContext g, double x, double y, double r)
    {
        g.BeginFigure(new Point(x - r, y - r), true);
        g.LineTo(new Point(x + r, y - r)); g.LineTo(new Point(x + r, y + r)); g.LineTo(new Point(x - r, y + r));
        g.EndFigure(true);
    }

    private static void DrawCurve(DrawingContext context, Pen pen, double x1, double y1, double c1x, double c1y, double c2x, double c2y, double x2, double y2)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(x1, y1), false);
            g.CubicBezierTo(new Point(c1x, c1y), new Point(c2x, c2y), new Point(x2, y2));
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
    }

    private void DrawConnection(DrawingContext context, ConnectionViewModel c)
    {
        var colour = c.Severity == Severity.Error ? Error : c.Severity == Severity.Warning ? Warning : SocketColor(c.Appearance);
        // Lines that touch a selected node stand out; with a selection, the rest recede a little (dense graphs stay readable).
        var anySelected = _vm!.SelectedNodes.Count > 0;
        var active = c.From?.Owner.IsSelected == true || c.To?.Owner.IsSelected == true;
        var width = active ? 3.6 : 2.4;
        if (anySelected && !active) colour = Mix(colour, BackdropColour, 0.35);
        if (active)
            foreach (var seg in c.Segments)
                DrawCurve(context, new Pen(new SolidColorBrush(Color.FromRgb(20, 21, 25)), width + 3, null, PenLineCap.Round), seg.X1, seg.Y1, seg.C1X, seg.C1Y, seg.C2X, seg.C2Y, seg.X2, seg.Y2);
        if (_vm.InsertTarget is { } target && target.Id == c.Id)
        {
            // a node is being carried over this line: dropping it here will put the node into the line
            var glow = new Pen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), width + 6, null, PenLineCap.Round);
            foreach (var seg in c.Segments) DrawCurve(context, glow, seg.X1, seg.Y1, seg.C1X, seg.C1Y, seg.C2X, seg.C2Y, seg.X2, seg.Y2);
            width += 1.5;
        }
        var pen = new Pen(new SolidColorBrush(colour), width, c.IsBroken ? DashStyle.Dash : null, PenLineCap.Round);
        foreach (var seg in c.Segments) DrawCurve(context, pen, seg.X1, seg.Y1, seg.C1X, seg.C1Y, seg.C2X, seg.C2Y, seg.X2, seg.Y2);
    }

    private void DrawNode(DrawingContext context, NodeViewModel n)
    {
        var body = new Rect(n.X, n.Y, n.Width, n.Height);
        var border = n.IsSelected ? Color.Parse("#5AA9FF")
                   : n.Severity == Severity.Error ? Error
                   : n.Severity == Severity.Warning ? Warning
                   : Color.Parse("#4A4B55");
        var thickness = n.IsSelected ? 2.5 : 1.5;

        var viewer = n.Definition?.IsViewer == true;
        var fill = n.IsUnknown ? Color.Parse("#3A2E2E") : n.BodyColor is { } custom ? Color.Parse(custom) : NodeBackground;
        context.DrawRectangle(new SolidColorBrush(fill),
            new Pen(new SolidColorBrush(border), thickness, n.IsUnknown || n.IsMuted ? DashStyle.Dash : null), body, 7, 7);
        context.DrawRectangle(new SolidColorBrush(Color.Parse(viewer ? "#244049" : "#2C2D34")), null, new Rect(n.X + 1, n.Y + 1, n.Width - 2, NodeLayout.HeaderHeight - 2), 6, 6);
        if (viewer)
        {
            // the Preview button: an eye and a label; a click plays this Viewer again from the start with the graph as it is now
            var br = CanvasViewModel.ViewerButtonRect(n);
            var rect = new Rect(br.X, br.Y, br.W, br.H);
            var active = _vm.ActiveViewer?.Id == n.Id;
            context.DrawRectangle(new SolidColorBrush(Color.Parse(active ? "#2E6272" : "#2F4F5A")), new Pen(new SolidColorBrush(Color.Parse("#7FD3E6")), 1), rect, 9, 9);
            var eye = new Point(rect.X + 12, rect.Y + rect.Height / 2);
            var pen = new Pen(new SolidColorBrush(Color.Parse("#BDEBF5")), 1.3);
            context.DrawEllipse(null, pen, eye, 6, 3.5);
            context.DrawEllipse(new SolidColorBrush(Color.Parse("#BDEBF5")), null, eye, 1.8, 1.8);
            context.DrawText(Text("Preview", 11, new SolidColorBrush(Color.Parse("#DDF6FB")), bold: false), new Point(rect.X + 22, rect.Y + 1.5));
        }

        // The collapse arrow: points down when the node is open, right when it is collapsed.
        {
            var cx = n.X + 12; var cy = n.Y + NodeLayout.HeaderHeight / 2;
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                if (n.Collapsed) { g.BeginFigure(new Point(cx - 2.5, cy - 4.5), true); g.LineTo(new Point(cx + 3.5, cy)); g.LineTo(new Point(cx - 2.5, cy + 4.5)); }
                else { g.BeginFigure(new Point(cx - 4.5, cy - 2.5), true); g.LineTo(new Point(cx + 4.5, cy - 2.5)); g.LineTo(new Point(cx, cy + 3.5)); }
                g.EndFigure(true);
            }
            context.DrawGeometry(new SolidColorBrush(Color.Parse("#B8BAC4")), null, tri);
        }
        var title = Text(n.Title + (n.IsMuted ? "  (muted)" : ""), 13, n.IsMuted ? new SolidColorBrush(Color.Parse("#9A9CA8")) : Brushes.White, bold: true);
        title.MaxTextWidth = Math.Max(20, n.Width - (viewer ? 64 + (int)CanvasViewModel.ViewerButtonWidth : 64)); title.MaxLineCount = 1; title.Trimming = TextTrimming.CharacterEllipsis;
        context.DrawText(title, new Point(n.X + 24, n.Y + 6));

        if (n.Severity is Severity.Error or Severity.Warning)
        {
            var badge = n.Severity == Severity.Error ? Error : Warning;
            var centre = new Point(n.Right - 16, n.Y + NodeLayout.HeaderHeight / 2);
            context.DrawEllipse(new SolidColorBrush(badge), null, centre, 8, 8);
            context.DrawText(Text("!", 12, Brushes.Black, bold: true), new Point(centre.X - 2.5, centre.Y - 8));
        }

        if (n.BodyHeight > 0)
        {
            var top = n.BodyTop;
            context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#3A3B45")), 1), new Point(n.X + 8, top - 2), new Point(n.Right - 8, top - 2));
        }

        foreach (var p in n.Inputs) if (p.IsShown) DrawPort(context, p, n);
        foreach (var p in n.Outputs) if (p.IsShown) DrawPort(context, p, n);
        if (n.IsMuted) DrawMutedLinks(context, n);

        // Resize grips: shown on the selected node and on the edge being hovered.
        foreach (var side in new[] { CanvasViewModel.EdgeSide.Left, CanvasViewModel.EdgeSide.Right })
        {
            var hot = _hoverEdge is { } h && ReferenceEquals(h.Node, n) && h.Side == side || _resizeNode == n && _resizeSide == side;
            if (n.Collapsed || (!hot && !n.IsSelected)) continue;
            var x = side == CanvasViewModel.EdgeSide.Left ? n.X : n.Right;
            var brush = new SolidColorBrush(hot ? Color.Parse("#8CC4FF") : Color.Parse("#5AA9FF"));
            context.DrawRectangle(brush, null, new Rect(x - 2, n.Bottom - 22, 4, 14), 2, 2);
        }
    }

    /// <summary>A muted node passes its input straight through: red lines inside it show which input each output now repeats (as in Blender).</summary>
    private void DrawMutedLinks(DrawingContext context, NodeViewModel n)
    {
        var pen = new Pen(new SolidColorBrush(Color.Parse("#E5484D")), 2, null, PenLineCap.Round);
        foreach (var o in n.Outputs.Where(o => o.IsShown))
        {
            var from = n.Inputs.FirstOrDefault(i => i.IsShown && i.IsConnected && !i.Definition.IsValue && SocketCompatibility.Check(i.Type, o.Type).IsCompatible);
            if (from is null) continue;
            var (c1, c2) = NodeLayout.Curve(from.X, from.Y, o.X, o.Y);
            DrawCurve(context, pen, from.X, from.Y, c1.X, c1.Y, c2.X, c2.Y, o.X, o.Y);
        }
    }

    /// <summary>The solid-filled marker for a socket: a circle for one item, a diamond for a collection.</summary>
    internal static void DrawSocketShape(DrawingContext context, Point centre, double radius, SocketShape shape, IBrush fill, IPen? pen)
    {
        if (shape == SocketShape.Circle) { context.DrawEllipse(fill, pen, centre, radius, radius); return; }
        var r = radius * 1.38;                       // a diamond's half-diagonal, sized to look as large as the circle
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(centre.X, centre.Y - r), true);
            ctx.LineTo(new Point(centre.X + r, centre.Y));
            ctx.LineTo(new Point(centre.X, centre.Y + r));
            ctx.LineTo(new Point(centre.X - r, centre.Y));
            ctx.EndFigure(true);
        }
        context.DrawGeometry(fill, pen, g);
    }

    private static void DrawRing(DrawingContext context, Point centre, double radius, bool pill, IPen pen)
    {
        if (!pill) { context.DrawEllipse(null, pen, centre, radius, radius); return; }
        var w = NodeLayout.PillWidth + (radius - NodeLayout.PortRadius) * 2; var h = NodeLayout.PillHeight + (radius - NodeLayout.PortRadius) * 2;
        context.DrawRectangle(null, pen, new Rect(centre.X - w / 2, centre.Y - h / 2, w, h), w / 2, w / 2);
    }

    /// <summary>The dynamic add socket: dark grey with a dashed outline. A noodle dropped on it makes a real socket there.</summary>
    private void DrawDynamicAdd(DrawingContext context, PortViewModel p)
    {
        var dim = p.DragState == PortDragState.Incompatible;
        var hover = ReferenceEquals(_hoverPort, p);
        var compatible = p.DragState == PortDragState.Compatible;
        var centre = new Point(p.X, p.Y);
        var radius = NodeLayout.PortRadius + (compatible || hover ? 1.5 : 0);
        if (compatible) context.DrawEllipse(null, new Pen(new SolidColorBrush(Good), 2), centre, radius + 5, radius + 5);
        var fill = Color.Parse(dim ? "#2B2C33" : hover || compatible ? "#4A4D59" : "#3B3D47");
        var line = Color.Parse(dim ? "#4A4C56" : compatible ? "#6CD28B" : hover ? "#D5D6DC" : "#9A9DAA");
        var pen = new Pen(new SolidColorBrush(line), 1.5, new DashStyle(new double[] { 2.2, 1.8 }, 0));
        context.DrawEllipse(new SolidColorBrush(fill), pen, centre, radius, radius);
    }


    private void DrawPort(DrawingContext context, PortViewModel p, NodeViewModel owner)
    {
        if (p.IsDynamicAdd) { DrawDynamicAdd(context, p); return; }
        var a = p.Appearance;
        var colour = SocketColor(a);
        var dim = p.DragState == PortDragState.Incompatible;
        var hover = ReferenceEquals(_hoverPort, p);
        if (dim) colour = Mix(colour, NodeBackground, 0.68);      // still a solid fill, just quieter

        var centre = new Point(p.X, p.Y);
        var radius = NodeLayout.PortRadius + (p.DragState == PortDragState.Compatible || hover ? 1.5 : 0);

        var pill = p.IsInput && p.AllowsMultiple;          // takes several noodles: a vertical pill, like Blender's multi-input sockets
        if (p.DragState == PortDragState.Compatible)
            DrawRing(context, centre, radius + 5, pill, new Pen(new SolidColorBrush(Good), 2));
        if (p.DragState == PortDragState.Source)
            DrawRing(context, centre, radius + 5, pill, new Pen(Brushes.White, 2));

        // Outline: dark when free, light when connected; the pale types get a visible grey / blue one so they never vanish.
        var light = a.NeedsOutline;
        var dark = a.IsDark;                       // deep navy / dark red sockets get a pale rim so they never sink into the node
        var outline = p.IsConnected ? (light ? Color.Parse("#5AA9FF") : Color.Parse("#F4F5F8"))
                                    : (light ? Color.Parse("#6F727E") : dark ? Color.Parse("#9AA0B4") : Color.Parse("#0F1013"));
        var outlinePen = new Pen(new SolidColorBrush(outline), p.IsConnected ? 2 : 1.25);
        if (pill)
        {
            var w = NodeLayout.PillWidth + (radius - NodeLayout.PortRadius) * 2; var h = NodeLayout.PillHeight + (radius - NodeLayout.PortRadius) * 2;
            context.DrawRectangle(new SolidColorBrush(colour), outlinePen, new Rect(centre.X - w / 2, centre.Y - h / 2, w, h), w / 2, w / 2);
        }
        else DrawSocketShape(context, centre, radius, a.Shape, new SolidColorBrush(colour), outlinePen);

        if (p.IsFieldSocket && !owner.Collapsed) return;      // its field's own label sits beside it, inside the node
        var both = owner.Collapsed ? owner.Inputs.Any(q => q.IsShown && q.DisplayIndex == p.DisplayIndex) && owner.Outputs.Any(q => q.IsShown && q.DisplayIndex == p.DisplayIndex)
                                   : owner.Inputs.Count > p.Index && owner.Outputs.Count > p.Index;
        var label = Text(p.Name + (p.IsOptional ? " (optional)" : ""), 11.5,
            new SolidColorBrush(dim ? Color.Parse("#6A6B73") : Color.Parse("#D5D6DC")));
        label.MaxTextWidth = Math.Max(24, both ? (owner.Width - 40) / 2 : owner.Width - 32);
        label.MaxLineCount = 1; label.Trimming = TextTrimming.CharacterEllipsis;
        var y = p.Y - label.Height / 2;
        context.DrawText(label, new Point(p.IsInput ? p.X + 13 : p.X - 13 - label.Width, y));
    }

    /// <summary>The stroke drawn as the path the mouse took.</summary>
    private void DrawStroke(DrawingContext context, IPen pen)
    {
        if (_stroke.Count < 2) { context.DrawLine(pen, _cutStart, _cutEnd); return; }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(_stroke[0], false);
            for (var i = 1; i < _stroke.Count; i++) ctx.LineTo(_stroke[i]);
            ctx.EndFigure(false);
        }
        context.DrawGeometry(null, pen, g);
    }

    private void DrawDraft(DrawingContext context)
    {
        if (_vm?.Draft is not { } d) return;
        var colour = d.Feedback is null ? Colors.White : d.Feedback.CanConnect ? Good : Error;
        var pen = new Pen(new SolidColorBrush(colour), 2.5, DashStyle.Dash, PenLineCap.Round);

        // The line always runs output -> input visually, whichever end the drag started from.
        double x1 = d.Source.X, y1 = d.Source.Y, x2 = d.Hover?.X ?? d.CursorX, y2 = d.Hover?.Y ?? d.CursorY;
        if (d.Source.IsInput) (x1, y1, x2, y2) = (x2, y2, x1, y1);
        if (d.Via is { Count: > 0 } via && !d.Source.IsInput)
        {
            foreach (var seg in NodeLayout.Route(x1, y1, via, x2, y2)) DrawCurve(context, pen, seg.X1, seg.Y1, seg.C1X, seg.C1Y, seg.C2X, seg.C2Y, seg.X2, seg.Y2);
        }
        else
        {
            var (c1, c2) = NodeLayout.Curve(x1, y1, x2, y2);
            DrawCurve(context, pen, x1, y1, c1.X, c1.Y, c2.X, c2.Y, x2, y2);
        }

        if (d.Feedback is { } f)
        {
            var text = Text(f.Message + (f.Hint is null ? "" : "\n" + f.Hint), 12, Brushes.White);
            text.MaxTextWidth = 340;
            var origin = new Point(d.CursorX + 16, d.CursorY + 16);
            var viewRight = (Bounds.Width - _offset.X) / _scale - 12;   // keep the explanation inside the visible canvas
            var viewBottom = (Bounds.Height - _offset.Y) / _scale - 12;
            if (origin.X + text.Width + 6 > viewRight) origin = origin.WithX(d.CursorX - 16 - text.Width - 6);
            if (origin.Y + text.Height + 4 > viewBottom) origin = origin.WithY(d.CursorY - 16 - text.Height - 4);
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(235, 20, 21, 26)), new Pen(new SolidColorBrush(colour), 1.5),
                new Rect(origin.X - 6, origin.Y - 4, text.Width + 12, text.Height + 8), 5, 5);
            context.DrawText(text, origin);
        }
    }

    // ------------------------------------------------------------------ input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_vm is null) return;
        Focus();

        var point = e.GetCurrentPoint(this);
        var screen = point.Position;
        var p = ToCanvas(screen);
        _pointerCanvas = p;
        var kind = point.Properties.PointerUpdateKind;
        var extend = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var reach = 8 / _scale;

        if (_gesture == Gesture.Grab)
        {
            // While nodes are being carried a click puts them down and a right-click puts them back.
            if (kind == PointerUpdateKind.LeftButtonPressed) EndGrab(true);
            else if (kind == PointerUpdateKind.RightButtonPressed) EndGrab(false);
            e.Handled = true;
            return;
        }

        if (_gesture == Gesture.Connect && _connectSticky)
        {
            // A line is stuck to the cursor: a click on a socket (or on a node: its first fitting socket) joins it, a click on
            // empty canvas lets it go, a right-click puts it back, and a socket it cannot join keeps it in hand with the reason shown.
            e.Handled = true;
            if (kind == PointerUpdateKind.RightButtonPressed) { _vm.AbortConnection(); EndConnectGesture(); }
            else if (kind == PointerUpdateKind.LeftButtonPressed)
            {
                var source = _vm.Draft?.Source;
                var target = _vm.PortAt(p.X, p.Y) ?? (source is null ? null : _vm.ConnectTargetOnNode(source, p.X, p.Y));
                if (target is not null && source is not null && target != source && !_vm.Evaluate(source, target).CanConnect)
                    _vm.UpdateConnection(p.X, p.Y, target);
                else { _vm.CompleteConnection(target); EndConnectGesture(); }
            }
            return;
        }

        if (kind == PointerUpdateKind.LeftButtonPressed && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            // Node Wrangler's Preview Node: Ctrl+Shift+click a node (or one of its sockets) to look at it in a Viewer.
            if (_vm.PortAt(p.X, p.Y) is { IsInput: false } outPort) _vm.ViewNode(outPort.Owner, outPort);
            else if (_vm.NodeAt(p.X, p.Y) is { } viewed) _vm.ViewNode(viewed);
            e.Handled = true;
            return;
        }

        if (kind == PointerUpdateKind.LeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Alt) && !e.KeyModifiers.HasFlag(KeyModifiers.Control)
            && _vm.PortAt(p.X, p.Y) is null && _vm.NodeAt(p.X, p.Y) is { } detachNode)
        {
            // Alt + drag on a node: carry it out of its connections (Blender's detach). Nothing is cut until the pointer really moves.
            if (!detachNode.IsSelected) _vm.Select(detachNode);
            _vm.BeginMove();
            _gesture = Gesture.Move; _lastCanvas = _moveStart = p; _moved = false; _detachOnMove = true;
        }
        else if (kind == PointerUpdateKind.MiddleButtonPressed || (kind == PointerUpdateKind.LeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Alt)))
        {
            _gesture = Gesture.Pan; _lastScreen = screen;
        }
        else if (kind == PointerUpdateKind.LeftButtonPressed)
        {
            if (_vm.ShowMinimap && MapRect.Contains(screen))
            {
                _gesture = Gesture.Minimap; MinimapTo(screen);
            }
            else if (e.ClickCount == 2 && HandleDoubleClick(p, reach))
            {
                e.Handled = true;
                return;
            }
            else if (_vm.ViewerButtonAt(p.X, p.Y) is { } previewNode)
            {
                _vm.ViewNode(previewNode);
                e.Handled = true;
                return;
            }
            else if (_vm.CollapseArrowAt(p.X, p.Y) is { } arrowNode)
            {
                _vm.ToggleCollapse(arrowNode);
                e.Handled = true;
                return;
            }
            else if (_vm.PortAt(p.X, p.Y) is { } port && _vm.BeginConnection(port, p.X, p.Y))
            {
                // Only an output starts a line; a connected input lifts its line off (Blender behaviour).
                // Drag it to a socket, or just click: the line then stays on the cursor until the next click.
                _gesture = Gesture.Connect; _connectSticky = false; _connectMoved = false; _connectDown = p; _connectPointer = e.Pointer;
            }
            else if (_vm.WaypointAt(p.X, p.Y) is { } wp)
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _vm.BeginConnectionFromWaypoint(wp.Connection, wp.Index, p.X, p.Y))
                {
                    // Shift + drag on a reroute point pulls a new line out of it (it keeps the same route up to the point).
                    _gesture = Gesture.Connect; _connectSticky = false; _connectMoved = false; _connectDown = p; _connectPointer = e.Pointer;
                }
                else
                {
                    _vm.BeginWaypointDrag(wp.Connection, wp.Index);
                    _gesture = Gesture.Waypoint;
                }
            }
            else if (_vm.EdgeAt(p.X, p.Y, Math.Max(NodeLayout.EdgeGrab, 6 / _scale)) is { } edge)
            {
                if (!edge.Node.IsSelected) _vm.Select(edge.Node);
                _resizeNode = edge.Node; _resizeSide = edge.Side; _gesture = Gesture.ResizeNode;
            }
            else if (_vm.NodeAt(p.X, p.Y) is { } node)
            {
                if (extend) _vm.Select(node, additive: true);
                else if (!node.IsSelected) _vm.Select(node);
                _vm.BeginMove();
                _gesture = Gesture.Move; _lastCanvas = _moveStart = p; _moved = false;
            }
            else if (_vm.FrameHit(p.X, p.Y) is { } hit)
            {
                _vm.BeginFrameDrag(hit.Frame, hit.Part == CanvasViewModel.FramePart.Grip);
                _gesture = hit.Part == CanvasViewModel.FramePart.Grip ? Gesture.FrameResize : Gesture.Frame;
                _lastCanvas = p;
            }
            else
            {
                if (!extend) _vm.ClearSelection();
                _gesture = Gesture.Band; _bandStart = _bandEnd = p;
            }
        }
        else if (kind == PointerUpdateKind.RightButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            // Alt + right-drag from one node to another connects them (Node Wrangler's lazy connect); Alt+Shift rewires a taken input.
            _gesture = Gesture.Lazy; _cutStart = _cutEnd = p;
        }
        else if (kind == PointerUpdateKind.RightButtonPressed && e.KeyModifiers == KeyModifiers.Shift)
        {
            // Shift + right-drag puts a reroute point on every line the stroke crosses.
            _gesture = Gesture.Reroute; _cutStart = _cutEnd = p; _stroke.Clear(); _stroke.Add(p);
        }
        else if (kind == PointerUpdateKind.RightButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            // Ctrl + right-drag cuts every line the stroke crosses: the stroke follows the mouse, so it can wind between lines that do not line up.
            _gesture = Gesture.Cut; _cutStart = _cutEnd = p; _stroke.Clear(); _stroke.Add(p);
        }
        else if (kind == PointerUpdateKind.RightButtonPressed)
        {
            ShowMenu(screen);
            e.Handled = true;
            return;
        }
        else return;

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    /// <summary>Double-click: remove a reroute point, add one on a line, rename a group, or open the quick-add popup on empty canvas.</summary>
    private bool HandleDoubleClick(Point p, double reach)
    {
        if (_vm is null) return false;
        if (_vm.PortAt(p.X, p.Y) is not null) return false;
        if (_vm.WaypointAt(p.X, p.Y) is { } wp) { _vm.RemoveWaypoint(wp.Connection, wp.Index); return true; }
        if (_vm.EdgeAt(p.X, p.Y, Math.Max(NodeLayout.EdgeGrab, 6 / _scale)) is { } edge) { _vm.ResetWidth(edge.Node); return true; }
        if (_vm.NodeAt(p.X, p.Y) is not null) return false;
        if (_vm.ConnectionHit(p.X, p.Y, reach) is { } line) { _vm.AddWaypointAt(line.Connection, line.Segment, p.X, p.Y); return true; }
        if (_vm.FrameHit(p.X, p.Y) is { Part: CanvasViewModel.FramePart.Title } fh) { _vm.RequestRename(fh.Frame); return true; }
        _vm.ClearSelection();
        _vm.RequestSearch(p.X, p.Y);
        return true;
    }

    /// <summary>Shows what a right-click at a screen position offers.</summary>
    public void ShowMenu(Point screen)
    {
        if (_vm is null) return;
        var p = ToCanvas(screen);
        OpenMenu(screen, _vm.BuildMenu(p.X, p.Y, 8 / _scale));
    }

    private void OpenMenu(Point screen, IReadOnlyList<MenuEntry> entries)
    {
        LastMenu = entries;
        var menu = new ContextMenu { ItemsSource = ToItems(entries) };
        ContextMenu = menu;
        menu.Open(this);
    }

    private static List<Control> ToItems(IReadOnlyList<MenuEntry> entries)
    {
        var items = new List<Control>();
        foreach (var entry in entries)
        {
            if (entry.IsSeparator) { items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = entry.Header, IsEnabled = entry.IsEnabled };
            if (entry.Children is { Count: > 0 }) item.ItemsSource = ToItems(entry.Children);
            else if (entry.Invoke is { } invoke) item.Click += (_, _) => invoke();
            items.Add(item);
        }
        return items;
    }

    // ---- edge scrolling: pulling a noodle (or a node) to the edge of the work area scrolls the view, so far-away nodes can be reached

    private const double EdgeMargin = 44, EdgeStep = 20;
    private Avalonia.Threading.DispatcherTimer? _edgeTimer;

    private static double EdgeRamp(double pos, double length)
    {
        if (pos < EdgeMargin) return -Math.Min(1.6, (EdgeMargin - pos) / EdgeMargin);
        if (pos > length - EdgeMargin) return Math.Min(1.6, (pos - (length - EdgeMargin)) / EdgeMargin);
        return 0;
    }

    /// <summary>How far the view scrolls per tick (screen pixels) when the pointer is at <paramref name="screen"/>: nothing in the middle, faster the closer to (or beyond) an edge.</summary>
    public static Vector EdgePanStep(Point screen, Size size) => new(EdgeRamp(screen.X, size.Width) * EdgeStep, EdgeRamp(screen.Y, size.Height) * EdgeStep);

    /// <summary>One step of edge scrolling for the gesture in progress. Returns true if the view moved. (A timer calls this while a noodle or node is being dragged.)</summary>
    public bool TickEdgePan()
    {
        if (_vm is null || Bounds.Width < 2 || Bounds.Height < 2) return false;
        if (!(_gesture == Gesture.Connect || (_gesture == Gesture.Move && _moved))) return false;
        var step = EdgePanStep(_pointerScreen, Bounds.Size);
        if (step == default) return false;
        _offset -= step;                                           // the view goes toward the edge, so the content goes the other way
        var p = ToCanvas(_pointerScreen); _pointerCanvas = p;
        if (_gesture == Gesture.Connect) _vm.UpdateConnection(p.X, p.Y, _vm.PortAt(p.X, p.Y));
        else _vm.MoveTotal(p.X - _moveStart.X, p.Y - _moveStart.Y, 7 / _scale);
        Redraw();
        return true;
    }

    private void StartEdgeTimer()
    {
        if (_edgeTimer is not null) return;
        _edgeTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _edgeTimer.Tick += (_, _) =>
        {
            if (!(_gesture == Gesture.Connect || (_gesture == Gesture.Move && _moved))) { _edgeTimer?.Stop(); _edgeTimer = null; return; }
            TickEdgePan();
        };
        _edgeTimer.Start();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_vm is null) return;
        var screen = e.GetPosition(this);
        var p = ToCanvas(screen);
        _pointerCanvas = p; _pointerScreen = screen;
        if (_gesture == Gesture.Connect || (_gesture == Gesture.Move && _moved)) StartEdgeTimer();

        switch (_gesture)
        {
            case Gesture.Pan:
                _offset += screen - _lastScreen; _lastScreen = screen;
                Redraw();
                break;
            case Gesture.Minimap:
                MinimapTo(screen);
                break;
            case Gesture.Move:
                if (!_moved && (Math.Abs(p.X - _moveStart.X) + Math.Abs(p.Y - _moveStart.Y)) * _scale < 3) break;   // a click is not a drag
                if (!_moved && _detachOnMove) { _detachOnMove = false; _vm.DetachSelection(); }
                _moved = true;
                _vm.MoveTotal(p.X - _moveStart.X, p.Y - _moveStart.Y, 7 / _scale);
                break;
            case Gesture.Frame:
            case Gesture.FrameResize:
                _vm.DragFrameBy(p.X - _lastCanvas.X, p.Y - _lastCanvas.Y);
                _lastCanvas = p;
                break;
            case Gesture.Waypoint:
                _vm.DragWaypointTo(p.X, p.Y);
                break;
            case Gesture.ResizeNode:
                if (_resizeNode is not null) _vm.ResizeTo(_resizeNode, _resizeSide, p.X);
                break;
            case Gesture.Connect:
                if (ToolTip.GetTip(this) is not null) { ToolTip.SetIsOpen(this, false); ToolTip.SetTip(this, null); _hoverPort = null; }   // no tips while a noodle is carried: they would cover the notes
                if (!_connectMoved && (Math.Abs(p.X - _connectDown.X) + Math.Abs(p.Y - _connectDown.Y)) * _scale > 5) _connectMoved = true;
                _vm.UpdateConnection(p.X, p.Y, _vm.PortAt(p.X, p.Y));
                break;
            case Gesture.Band:
                _bandEnd = p;
                Redraw();
                break;
            case Gesture.Cut:
            case Gesture.Reroute:
                _cutEnd = p;
                if (_stroke.Count == 0 || Math.Sqrt(Math.Pow(p.X - _stroke[^1].X, 2) + Math.Pow(p.Y - _stroke[^1].Y, 2)) * _scale >= 2.5) _stroke.Add(p);     // a point every few pixels is plenty to follow the hand
                Redraw();
                break;
            case Gesture.Lazy:
                _cutEnd = p;
                Redraw();
                break;
            case Gesture.Grab:
                _vm.MoveTotal(p.X - _moveStart.X, p.Y - _moveStart.Y, 7 / _scale);
                break;
            default:
                UpdateHoverHelp(p);
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_vm is null || _gesture == Gesture.None || _gesture == Gesture.Grab) return;
        var p = ToCanvas(e.GetPosition(this));
        var extend = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (_gesture == Gesture.Connect && (_connectSticky || !_connectMoved))
        {
            // Press and release on the same socket is a click: keep the line on the cursor. (The release that follows the
            // click which finishes a carried line arrives with no gesture and returns above.)
            _connectSticky = true;
            _vm.UpdateConnection(p.X, p.Y, null);
            return;
        }

        switch (_gesture)
        {
            case Gesture.Move: _detachOnMove = false; _vm.EndMove(); break;
            case Gesture.Frame:
            case Gesture.FrameResize: _vm.EndFrameDrag(); break;
            case Gesture.Waypoint: _vm.EndWaypointDrag(); break;
            case Gesture.ResizeNode: _vm.EndResize(); _resizeNode = null; break;
            case Gesture.Connect: _vm.CompleteConnection(_vm.PortAt(p.X, p.Y)); break;
            case Gesture.Band: _vm.SelectInRect(_bandStart.X, _bandStart.Y, _bandEnd.X, _bandEnd.Y, extend); break;
            case Gesture.Cut: _cutEnd = p; _stroke.Add(p); _vm.CutConnections(_stroke.Select(q => (q.X, q.Y)).ToList()); _stroke.Clear(); break;
            case Gesture.Reroute: _cutEnd = p; _stroke.Add(p); _vm.AddReroutesAlong(_stroke.Select(q => (q.X, q.Y)).ToList()); _stroke.Clear(); break;
            case Gesture.Lazy:
                _cutEnd = p;
                if (_vm.NodeAt(_cutStart.X, _cutStart.Y) is { } lazyFrom && _vm.NodeAt(p.X, p.Y) is { } lazyTo)
                    _vm.LazyConnect(lazyFrom, lazyTo, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                break;
            case Gesture.Grab: return;         // a grab ends on the next click, not on a button release
        }
        _gesture = Gesture.None;
        e.Pointer.Capture(null);
        Redraw();
    }

    /// <summary>Asked before any single-key shortcut (A, H, X, Space, F…): true while something else, such as the Add menu's search, is taking the typing.</summary>
    public Func<bool>? ShortcutsSuspended { get; set; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_vm is null || e.Handled) return;
        if (ShortcutsSuspended?.Invoke() == true && e.Key != Key.Escape) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key)
        {
            case Key.Escape when _gesture == Gesture.Grab: EndGrab(false); e.Handled = true; break;
            case Key.Enter when _gesture == Gesture.Grab: EndGrab(true); e.Handled = true; break;
            case Key.Escape when _gesture == Gesture.Connect:
                _vm.AbortConnection(); EndConnectGesture(); e.Handled = true; break;
            case Key.A when e.KeyModifiers == KeyModifiers.Shift:
                AddMenuRequested?.Invoke(_pointerScreen, _pointerCanvas); e.Handled = true; break;
            case Key.A when e.KeyModifiers == KeyModifiers.None: _vm.SelectAll(); e.Handled = true; break;
            case Key.A when e.KeyModifiers == KeyModifiers.Alt: _vm.ClearSelection(); e.Handled = true; break;
            case Key.H when e.KeyModifiers == KeyModifiers.None: _vm.ToggleCollapseSelection(); e.Handled = true; break;
            case Key.D when e.KeyModifiers == KeyModifiers.Shift: StartGrab(duplicateFirst: true); e.Handled = true; break;
            case Key.D when e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift): StartGrab(duplicateFirst: true, keepInputLinks: true); e.Handled = true; break;
            case Key.F when e.KeyModifiers == KeyModifiers.Control: { var f = _vm.CreateFrame(_pointerCanvas.X, _pointerCanvas.Y); if (f is not null) _vm.RequestRename(f); e.Handled = true; break; }
            case Key.G when e.KeyModifiers == KeyModifiers.None: StartGrab(); e.Handled = true; break;
            case Key.M when e.KeyModifiers == KeyModifiers.None: _vm.ToggleMuteSelection(); e.Handled = true; break;
            case Key.F when e.KeyModifiers == KeyModifiers.None: _vm.LinkSelection(false); e.Handled = true; break;
            case Key.F when e.KeyModifiers == KeyModifiers.Shift: _vm.LinkSelection(true); e.Handled = true; break;
            case Key.I when ctrl && e.KeyModifiers == KeyModifiers.Control: _vm.InvertSelection(); e.Handled = true; break;
            case Key.J when ctrl && e.KeyModifiers == KeyModifiers.Control: { var f = _vm.GroupSelection(); if (f is not null) _vm.RequestRename(f); e.Handled = true; break; }
            case Key.P when e.KeyModifiers == KeyModifiers.Alt: _vm.RemoveSelectionFromFrames(); e.Handled = true; break;
            case Key.F1 when e.KeyModifiers == KeyModifiers.None: ShortcutsRequested?.Invoke(); e.Handled = true; break;
            case Key.Delete when e.KeyModifiers == KeyModifiers.None: _vm.DeleteSelection(); e.Handled = true; break;
            case Key.X when e.KeyModifiers == KeyModifiers.None: _vm.DeleteSelection(); e.Handled = true; break;
            case Key.Space when e.KeyModifiers == KeyModifiers.None:
                _vm.RequestSearch(_pointerCanvas.X, _pointerCanvas.Y); e.Handled = true; break;
            case Key.Decimal or Key.OemPeriod when e.KeyModifiers == KeyModifiers.None: ZoomToFit(_vm.SelectedNodes.Count > 0); e.Handled = true; break;
            case Key.Home: ZoomToFit(false); e.Handled = true; break;
            case Key.C when ctrl: _vm.Copy(); e.Handled = true; break;
            case Key.X when ctrl && e.KeyModifiers == KeyModifiers.Control: _vm.DeleteSelectionReconnecting(); e.Handled = true; break;
            case Key.V when ctrl: _vm.Paste(); e.Handled = true; break;
            case Key.G when ctrl: { var f = _vm.GroupSelection(); if (f is not null) _vm.RequestRename(f); e.Handled = true; break; }
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ZoomAt(e.GetPosition(this), e.Delta.Y);
        e.Handled = true;
    }

    /// <summary>Zooms around a point of this control (the point under the cursor stays where it is).</summary>
    public void ZoomAt(Point screen, double wheelDelta)
    {
        var before = ToCanvas(screen);
        _scale = Math.Clamp(_scale * Math.Pow(1.1, Math.Clamp(wheelDelta, -3, 3)), 0.25, 2.5);   // proportional, so touchpads scroll smoothly
        _offset = new Vector(screen.X - before.X * _scale, screen.Y - before.Y * _scale);
        Redraw();
    }

    /// <summary>Hovering a socket explains it (its type, and whether it carries one item or a collection); hovering a node explains it and lists its problems.</summary>
    private void UpdateHoverHelp(Point canvasPoint)
    {
        string? tip = null;
        var port = _vm?.PortAt(canvasPoint.X, canvasPoint.Y);
        var edge = port is null ? _vm?.EdgeAt(canvasPoint.X, canvasPoint.Y, Math.Max(NodeLayout.EdgeGrab, 6 / _scale)) : null;
        if (port is not null) tip = port.Tooltip;
        else if (edge is { } e) tip = "Drag to change this node's width. Double-click to reset it.";
        else if (_vm?.NodeAt(canvasPoint.X, canvasPoint.Y) is { } node)
            tip = node.Quick + (node.Diagnostics.Count > 0 ? "\n\n" + node.DiagnosticSummary : "");
        ToolTip.SetTip(this, tip);

        var changed = !ReferenceEquals(_hoverPort, port) || !Equals(_hoverEdge, edge);
        _hoverPort = port; _hoverEdge = edge;
        Cursor = edge is not null ? new Cursor(StandardCursorType.SizeWestEast) : null;
        if (changed) Redraw();
    }

    /// <summary>The socket the pointer is over (what the hover tooltip describes), for tests and for the highlight.</summary>
    public PortViewModel? HoverPort => _hoverPort;
}
