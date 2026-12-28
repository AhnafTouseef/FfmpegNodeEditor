namespace NodeEditor.Presentation;

/// <summary>One line of the shortcut list: the keys and what they do.</summary>
public sealed record Shortcut(string Keys, string Action);

public sealed record ShortcutGroup(string Title, IReadOnlyList<Shortcut> Items);

/// <summary>The keyboard and mouse shortcuts, as shown by F1 or the Keys button. Blender's own where Blender has them, Node Wrangler's for the rest.</summary>
public static class ShortcutCatalog
{
    public static IReadOnlyList<ShortcutGroup> Groups { get; } = new ShortcutGroup[]
    {
        new("Adding nodes", new Shortcut[]
        {
            new("Shift+A", "Add menu. Start typing to search (fuzzy: word starts, letters in order, typos)"),
            new("Space or double-click empty canvas", "Quick-add search at the pointer"),
            new("Choosing a node", "It appears under the pointer and follows it: click to put it down (over a line it is inserted into that line), Esc or right-click to cancel"),
        }),
        new("Moving and copying", new Shortcut[]
        {
            new("G", "Grab: carry the selected nodes with the mouse (click to drop, Esc or right-click to put back)"),
            new("Shift+D", "Duplicate the selection and carry the copies"),
            new("Ctrl+Shift+D", "Duplicate and carry the copies, keeping the noodles that feed the originals"),
            new("Ctrl+F", "Make a frame around the selected nodes (or an empty frame at the cursor)"),
            new("Ctrl+C / Ctrl+V", "Copy and paste nodes (with the lines between them)"),
            new("Delete or X", "Delete the selection"),
            new("Ctrl+X", "Delete and reconnect: what fed each node is joined to what it fed"),
            new("M", "Mute / unmute: the node is passed over and its input comes out unchanged"),
            new("H", "Collapse / expand (a collapsed node shows only connected sockets)"),
            new("Ctrl+Z / Ctrl+Shift+Z", "Undo / redo"),
        }),
        new("Selecting", new Shortcut[]
        {
            new("A", "Select all"), new("Alt+A", "Select none"), new("Ctrl+I", "Invert the selection"),
            new("Click, Shift+click", "Select, add to the selection"), new("Drag on empty canvas", "Box select"),
        }),
        new("Connecting (Node Wrangler)", new Shortcut[]
        {
            new("F", "Link the selected nodes left to right, using the first output that fits a free input"),
            new("Shift+F", "The same, rewiring inputs that already have a line"),
            new("Alt + right-drag", "Lazy connect: drag from one node to another"),
            new("Shift + right-drag", "Add a reroute point on every line the stroke crosses; the stroke follows your mouse (lines from one socket share one point)"),
            new("Shift + drag a reroute point", "Pull a new line out of it; drop a point next to another of the same socket to join them"),
            new("Ctrl + right-drag", "Cut: draw a path with the mouse; every line the path crosses is cut, so it can wind between lines that do not line up"),
            new("Click an output socket", "The line sticks to the cursor, no button held: click a socket (or a node, for its first fitting socket) to connect, empty canvas to let go, Esc or right-click to cancel"),
            new("Drag from an output socket", "The same, holding the button; release on a socket"),
            new("Carry a line to the edge of the canvas", "The view scrolls on its own, faster the closer to (or past) the edge, so you can reach nodes that are far away; the same while dragging a node"),
            new("Click or drag a connected input", "Lift its line off; carry it to another input, or onto empty canvas to disconnect"),
            new("Drop a node on a line", "While carrying or dragging a node that has no lines of its own, the line under it lights up; letting go connects the node on both sides"),
        }),
        new("Viewing", new Shortcut[]
        {
            new("F5  /  Preview button", "Play the Viewer again from the start with the graph as it is now (the Viewer's title bar and the Preview tab both have the button)"),
            new("Ctrl+Shift+click", "Look at a node or socket: plugs it into a Viewer (made if needed) and previews it; a number, time or text socket goes into the matching Inspect node instead. Click again for the next output"),
        }),
        new("Frames", new Shortcut[]
        {
            new("Ctrl+J or Ctrl+G", "Put the selected nodes in a frame"),
            new("Alt+P", "Take the selected nodes out of their frame"),
        }),
        new("Player (click the picture first)", new Shortcut[]
        {
            new("Space or K", "Play / pause"), new("J / L", "Back / forward 10 seconds"), new("Left / Right", "Back / forward 1 second (Shift: 10 seconds, Ctrl: one frame)"),
            new(", and .", "Back / forward one frame"), new("0 or Home / End", "Jump to the start / the end"), new("1 … 9", "Jump to 10 % … 90 % of the length"),
            new("Up / Down", "Volume up / down"), new("M", "Mute / unmute"), new("F", "Full screen on / off"),
            new("Ctrl+C", "Copy the current time in seconds (Ctrl+Shift+C: as a timecode)"),
        }),
        new("View", new Shortcut[]
        {
            new("Home", "Fit everything in the window"),
            new("Numpad . (or .)", "Fit the selection"),
            new("Mouse wheel", "Zoom in and out at the pointer"), new("Middle-drag or Alt+drag on empty canvas", "Pan the canvas"), new("Alt+drag a node", "Detach: lift the node (or selection) out of its connections and carry it; the nodes around it are rejoined. Drop it on a line to insert it there"),
            new("N", "Show / hide the side panel (not while you are typing in a box). Drag its left edge to resize it"),
            new("F1", "This list"),
        }),
    };
}
