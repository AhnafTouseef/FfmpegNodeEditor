# FFmpeg Node Editor

A node-based media editor for FFmpeg, built on **.NET 8** with an **Avalonia** window. You build a graph of
nodes (inputs, cuts, filters, audio, subtitles, encoders, outputs, analysis), the program checks it as you work,
shows you the exact FFmpeg command it stands for, previews any node, and runs it.

## Start it

You need the **.NET 8 SDK**, and **FFmpeg** (ffmpeg, ffprobe, ffplay).

| System | Command |
|---|---|
| Windows | double-click `run.bat` (build a copy to keep with `build.bat`) |
| Linux / macOS | `./run.sh` |

The first start restores the Avalonia packages. If you have them in a folder, put it next to `run.bat` and name it
`packages-offline`; the scripts use it automatically.

FFmpeg is found in this order: the path you pick in **Settings**, the `FFMPEG_PATH` variable, next to the program
(`ffmpeg.exe`, or `ffmpeg\bin`, or `tools`), then `PATH`. ffprobe and ffplay are taken from the same folder.
Without FFmpeg the editor still opens and builds graphs and shows commands (Developer mode); it just cannot inspect,
preview or run.

## What is in the window

**Canvas** — pan (middle-drag or Alt-drag), zoom to the cursor with the wheel, box select (drag on empty canvas),
multi-select, duplicate (Ctrl+D), copy / cut / paste (Ctrl+C/X/V), delete, undo / redo (Ctrl+Z / Ctrl+Y).
Drag from a socket to connect; the socket under the cursor lights up green (will connect) or dims (will not) and
a sentence says why. Drop a line on empty canvas to get a list of nodes that can take it, already wired.
A connection that only needs a bridge node (frames → clip) gets it added for you.

**Properties panel (N)** — select a node and the panel on the right shows two collapsible sections. *Node*: its name,
its **body colour** (a full colour wheel with a brightness slider and a hex box; the header keeps its colour; "back to the
standard colour" resets it), and a list of every socket with an editable name and **+ / −** buttons where the node can grow
or shrink (Concatenate, Mix, Stream inputs…; the buttons are greyed out for nodes whose sockets are fixed). Renamed sockets
show the new name on the node and are saved with the project. *Settings*: an exact second copy of the node's own body, so
every setting including the ramp, rollers, colour wheels, curves and sockets-as-fields is there and stays in step with the
node. A selected frame shows only the Node section (name and colour). Drag the thin bar between the canvas and the panel to
resize it; the width is remembered. **N never fires while you type** in a text box, dropdown, roller or number field.

**Bottom panel** — Preview, Ask, Problems, FFmpeg command and Run log live in a panel that is a thin strip until
something needs it (a Viewer starts, an error is clicked, Developer mode shows the command) and can be pulled taller or
closed with the arrow; its state is remembered. All Preview controls sit in one row under the picture.

**Toolbar** — File ▾ (new / open / save / save as), undo / redo, Arrange ▾, View ▾ (snap to grid, minimap, properties panel,
bottom panel, fit all / selection, socket chart, shortcuts), and Run / Cancel as the only strong buttons.
The **Sockets** button (next to Keys) opens a chart of what every socket shape and colour means.

**Selecting and noodles** — a selected node comes to the front and stays there. While you pull a noodle (or carry a node)
the canvas scrolls when you reach its edge, faster the nearer you are, like Blender. Ctrl+right-drag cuts and
Shift+Ctrl+right-drag adds reroutes along the **path your mouse draws** (a dashed freehand line), so one stroke can wind
between noodles that do not line up; a cut is one undo step.

**Sockets** — every socket type has one colour and one shape, the same on every node, on both ends of a line and in the
tooltips: **circle = one item, diamond = a combined collection** (shape follows what the socket carries, never whether it
is an input or an output).

| Socket | Colour | Shape |
|---|---|---|
| Media Clip | `#A875D0` | circle |
| Video Streams (a bundle) / Single Video Stream | `#0F0C88` | diamond / circle |
| Audio Streams (a bundle) / Single Audio Stream | `#27A65B` | diamond / circle |
| Video Frames (collection) / Single Video Frame | `#13D1CA` | diamond / circle |
| Audio Samples (decoded sound) | `#35E635` | diamond |
| Subtitle | `#FFCC33` | circle (a bundle of tracks is a diamond) |
| Chapters | `#FF0000` | diamond |
| Number | `#FF6600` | circle |
| Text (strings) | `#FF99FF` | circle |
| Metadata | `#66612E` | circle |
| Data Stream | `#5C0000` | circle (a bundle is a diamond) |
| Attachments | `#CC0033` | circle (a bundle is a diamond) |
| Time / Time code | `#008383` | circle |
| Any stream | `#E5E7EB` (gets a contrasting outline) | circle |

Online Stream, which the palette did not list, is `#5AA0FF`. Very dark colours (the navy video and the deep red data
sockets) get a pale rim so they do not sink into the node.
The existing decoded video and audio sockets carry every frame/sample in order, so they are drawn as Video Frames /
Audio Samples diamonds. All of it is defined in one place, `src/NodeEditor.Core/Sockets/SocketAppearance.cs`
(name, colour, shape, cardinality, tooltip); a new type is one `Register` call plus one `AddRule`. Colour and shape never
change which connections are allowed. Connection lines take the colour of their sockets; with something selected, its
lines are drawn bold and bright and the rest are dimmed. Hover a socket for its type and whether it is a collection.

**Settings inside nodes** — each node shows its own settings (dropdowns, numbers, text, checkboxes, file pickers); less
common ones are under an **Advanced** expander that remembers whether it is open. The Properties panel is still there and
edits the very same values: a change in either shows in the other at once, and undo/redo updates both.
Press Enter or leave a box to apply it, Escape to put the old value back. The mouse wheel over a node still zooms the graph.

**Resizing nodes** — drag the left or right edge of a node (the cursor changes; double-click an edge to go back to the
standard width). Width is limited to 170–640, sockets and lines follow, it works at every zoom, it is one undo step, and
it is saved with the project (old projects open at the standard width).

**Canvas look** — flat dark grey with Blender-style dots: small dots every 20 units, a bigger one every fifth, fading as you zoom out. No lines by default; **Settings → Canvas → Show grid lines** (or the canvas right-click menu) draws faint lines through the dots, and the choice is remembered. Snap to grid uses the same 20-unit spacing.

**Buttons** — one shared style set in `App.axaml`: standard (grey face, 5 px corners, 30 px high), **primary** (accent blue: Run, OK, Apply, Ask), **flat** (toolbar buttons that show a face on hover), **danger** (Cancel, Stop viewing) and a dimmed disabled state. New windows get it automatically; use `Classes="primary"` etc.

**Organising** — double-click a line to add a *reroute point* (drag it, double-click to remove); *frames* group nodes
under a title and colour (Ctrl+G, drag by the title). A frame that holds nodes **fits them by itself** (bounding box of its nodes plus a margin) and follows them as they move, collapse or resize; drag a node into a frame to put it in, drag it out to take it out (or use *Take out of its frame* in the node's menu, *Release the nodes* on the frame). A frame with nothing in it is a plain rectangle you resize by its corner; alignment guides while dragging; optional
grid snapping; Arrange ▾ aligns and distributes the selection; **Fit** (F / Home); minimap with click-to-jump.
Select nodes and *Save as reusable group* to keep them in **My groups** in the palette (stored in
`%APPDATA%\FfmpegNodeEditor\groups`); three ready-made groups ship with it (logo watermark, fade in/out, title text).

**Adding nodes** — there is no side palette. Press **Shift+A** over the canvas (or the **Add ▾** button at the top left):
a menu lists the major groups, and hovering a group opens a second menu to its right with all of its nodes. Click a node
to add it where the menu opened; arrow keys and Enter work too. **Escape, a right-click, or a click on empty canvas
closes any menu** (Add menu, quick-add search, right-click menus). **Space** or a double-click on empty canvas still opens
the quick-add search. Right-click a node, line, frame or empty canvas for its menu.

**Searching for a node** — with the Add menu open, just start typing (as in Blender): the group columns turn into a ranked list and
the keyboard shortcuts (A, H, X, Space…) stay out of the way. **Up/Down** move the highlight, **Enter** or a click adds the node,
**Backspace** deletes a letter (all of them brings the groups back), **Esc**, a right-click or a click outside closes it. The search is
fuzzy: whole words and word starts rank first, then letters in order ("trm" finds Trim), and small typos are forgiven
("tirm", "fadee"). It looks at the node name, its keywords (typing "cut" finds Trim), its group and its id, shows the matched
letters in bold and the group on the right. The quick-add popup (Space / double-click) ranks saved groups the same way.

**Collapsing nodes** — click the arrow at the left of a node's header, or press **H** with nodes selected. A collapsed node
shows only its title and the sockets that have a line on them, stacked underneath; settings are hidden. Connecting to a
collapsed node shows that socket. Collapsed state is saved with the project.

**Lines (noodles)** — left of a node are inputs, right are outputs. Lines start from an **output** socket and can be made
two ways, Houdini style or Blender style:
- **Click** the socket (press and release without moving): the line sticks to the cursor with no button held. Click a socket
  to connect (compatible sockets light up green, others dim and say why when you point at them), or click a node's body to
  join its first fitting socket. A click on empty canvas lets go (it offers nodes that fit, when the line has travelled),
  **Esc** or a right-click cancels.
- **Drag** from the socket and release on a socket, as before.
A **connected input** picks its line up the same two ways (click or drag): carry it to another input to move it, to empty canvas
to disconnect it, or cancel to put it back — one undo step either way. Pressing an unconnected input does nothing.
**Ctrl + right-drag** across lines cuts them.

**New nodes follow the cursor** — a node chosen from the Add menu or the quick-add search appears under the pointer and moves with
it until you click to put it down (**Esc** or a right-click removes it again). Adding and placing is one undo step.

**Drop a node on a line** — while a node that has no lines of its own is being carried or dragged, a line passing through it lights
up; letting go inserts the node into that line, joined to the first socket that fits on each side. Move and insert are one undo step.

**Catalog (69 node types, 12 categories)** — Input & Source · Stream Management · Sequential Editing · Video Processing ·
Audio Processing · Subtitle Processing · Filtering & Compositing · Encoding & Decoding · Container & Muxing · Streaming ·
Analysis & Inspection · Advanced. Highlights: trim by time or frame, concatenate with automatic format matching, change speed, transitions (crossfades),
scale / crop / fit to frame / rotate / flip / frame rate / deinterlace, colour adjust / hue / black & white, blur / sharpen /
denoise, overlay, blend, mask, text, subtitle burn-in / extract / convert / retime, audio mix / join / volume / fade /
delay / loudness normalise / frequency filter / channel layout, *clips* that carry picture and sound together, export to
video, audio, GIF, still image and HLS, streaming out to a network address, analysis nodes (volume, loudness, silence,
black borders, black frames, scene changes), and custom video / audio filter nodes for anything not covered.

**Preview (live, Viewer only)** — the Preview tab plays whatever a **Viewer** node is looking at, and nothing else: there is no
"preview this node" button. FFmpeg runs the graph while you watch and hands the picture and sound to the player as they are made,
so the first picture shows at once, even for an hour-long source; nothing is rendered or cached first. Play / pause (Space; the
pictures already decoded stay put, so playing again carries on instantly), frame step (`,` and `.`), seek bar (a jump restarts FFmpeg
at that time), loop, mute and volume, quality (Full / Half / Quarter / Proxy), a time range, full-screen window (double-click the
picture, F11), and **before / after compare** of two Viewers (split with a draggable divider, or side by side).
**Deleting a Viewer, unplugging it, or switching to Developer mode stops playback and ends FFmpeg and the sound player; so does
closing the program** (every FFmpeg / ffplay the editor starts is tracked and ended on exit, and if the program is killed they end by
themselves because their input pipe closes).

**Values: String, Math, Time Convert and the string tools** (Add menu → Utilities) — nodes that make plain values instead of media. The **String**
node holds a piece of text (a file name, a folder, a path, a caption). The string tools follow Blender's set: **Join Strings** (any
number of String sockets plus a delimiter), **Replace String**, **Slice String** (position and length), **String Length**,
**Find in String** (first position and count), **Value to String** (with decimals), **String to Value** and **Special Characters**
(line break and tab, e.g. as a Join delimiter). **Math** does add, subtract, multiply, divide, power,
remainder, smaller / larger, average, absolute value, negate, round (to B decimals), round down / up and square root. **Time
Convert** turns seconds, milliseconds, minutes, hours, frames or a timecode (`1:30.5`, `00:01:30:12`) into any of those; it
outputs a Number (in the chosen unit) and a Text (written out). Frames need a frame rate you give it; nothing is assumed.
Fields that can take a value have their **socket on the field itself**: it sits on the node's left edge, level with the box it
fills in, so the two read as one control (a collapsed node lists a connected one as an ordinary labelled socket row; one in a
closed Advanced section appears when connected, pointing at the Advanced heading). That covers the Folder and File name of every
output, the file of a Media Input / image / subtitle input, trim and fade times and durations, frame numbers, sizes, frame
rates, gain, drawtext text, stream addresses. Connect a Text or Number socket there and the box stays in its row but becomes a
read-only field showing the value that arrives (disconnect to type again; the side panel says the same); the value is used when the command is
made, so it works in the preview, the run and the exported command alike. A number may be used where text is wanted, never
the other way round; a whole-number field refuses 2.5 and tells you to put a Math node set to Round in front. A calculation
that cannot be done (dividing by zero, a time that cannot be read) is reported on the node that failed, with the reason.

**Help** — every node, setting, option and socket type has a quick, a detailed and a technical explanation
(hover, or *Learn more* in the inspector). Errors say what is wrong and how to fix it. The **Ask** tab answers
*Why this codec?*, *Why is this connection incompatible?*, *What is the difference between these two options?* and
*What happens if I change this setting?* — the last one by actually compiling the graph both ways and showing the
difference between the two commands; the codec answer also reports what your installed FFmpeg says about the encoder.

**Running** — the **FFmpeg command** tab is always up to date: it is rebuilt a moment after every edit and shows **one colour-coded code box per output node**, each with its own **Copy** button (it copies only that command). **Copy all** copies every box, and the dropdown picks how quotes are written (Linux/macOS, Windows cmd, PowerShell). An output that has no folder or file name yet still shows its command, as a *draft* with `<OUTPUT_FOLDER>` and `<OUTPUT_NAME>` placeholders and a note; an output that cannot be built shows what to fix instead. Run never uses a draft. **Run** executes the command(s). Each output node is one FFmpeg job.
Independent outputs run side by side (the number is in Settings; GPU encoders are limited separately), a failing output
does not stop the others, **Cancel** stops everything, the inspection nodes (Measure Volume, Measure Loudness, Detect Silence, Detect Black Borders, Detect Scene Changes, Detect Black Frames) write no file: pressing Run reads the input once and the result appears in the Run log tab, and streaming outputs run
until you press Cancel. Progress is shown per job.

**Two modes, one graph** — the dropdown at the top left of the editor: **Studio mode** inspects real files and your FFmpeg;
**Developer mode** produces commands for another machine and checks nothing locally (and shows the command tab). Switching
never changes the graph.

**Combined streams, separated when you want** — a Media Input (and a Subtitle File Input) has a Media Clip socket plus one
*combined* socket per kind of stream: Video, Audio, Subtitles, Data, Attachments (and Chapters / Metadata). A combined
socket carries every stream of that kind, so to change only the video you wire Video through your nodes and leave the rest
alone. When you do need single streams, put a **Separate Video / Audio / Subtitle / Data / Attachment Streams** node on the
combined socket: in **Studio mode** it shows exactly as many sockets as the inspected file has streams of that kind; in
**Developer mode**, where files are not inspected, it shows the number you declared and a **+ Add socket** row (right-click →
remove). Until a file has been inspected, Studio mode shows only the Media Clip socket. Nothing about a file is assumed: no
width, height, frame rate or sample rate is invented. Older projects that wired numbered sockets (Video 1, Audio 2 …) load
and compile unchanged; those sockets show while wired.

**Viewer** — a Viewer node (Utility) takes a clip, an encoded stream or decoded frames / samples from any point of the
graph and shows it in the Preview tab. **Ctrl+Shift+click** a node (or one of its output sockets) and a Viewer is made beside
it, plugged in and shown; Ctrl+Shift+click another node to move the same Viewer there (click the same node again to step
through its outputs). The Viewer's "Update when the graph changes" setting (on by default) restarts the live preview after each edit,
keeping your place and whether it was playing. Sockets that take several noodles (the Viewer's Input, Mux's Streams) are drawn as
**vertical pills**, and their noodles fan out along the pill in the order they were connected. Viewing needs Studio mode (it plays
real files).
On a number, time or text socket the same shortcut plugs it into an Inspect Number / Inspect Time / Inspect Text node (made beside
the node if needed, and reused like the Viewer), so the value shows at once. A Trim's Start time and End time show their real
values there and in any field they feed.

**Mute** — **M** passes a node over: its first compatible input comes out of each output, validation skips it, and a muted
output node writes nothing. Muted nodes are drawn dashed with "(muted)" in the title.

**Properties panel** — the panel on the right works like Blender's N panel: **N** (or the small tab on its edge) hides and
shows it, and the choice is remembered.

**Output location** — output nodes ask for a **Folder** (with a Browse button that opens a folder chooser) and a **File name**;
the program joins them. A full path typed into the name is used as it is. The folder is created when you run if it does not
exist. Projects saved with a single file path open with it split into folder and name.

**Files** — Ctrl+N / O / S (Shift+S for Save as). Workflows are JSON (schema-versioned; unknown nodes and settings are
kept, never dropped). You are asked before unsaved changes are thrown away.

**Newer additions** — Number fields slide like Blender (drag sideways on a number, Shift = fine, Ctrl = snap; a click still types). **Trim** is one node for everything you can cut: its *Trim what* dropdown picks a clip, decoded video frames or decoded audio samples (the sockets change to match; old projects with Trim Clip / Video / Audio open as this node). It has a ramp slider with two flags and two methods, *Time* and *Normalized 0–1* (frames also for clips and video). For clips and sound the ramp draws the **waveform** of what is plugged in (Studio mode), so you can drop the flags on a pause or a beat. The node's **Start time** and **End time** outputs carry the numbers it cut at (also in Normalized mode, where they are worked out from the real length) and can feed any other node's number field. Decoded video and audio now carry their length and frame rate, so trimming them by Normalized or frames works. Double-click the ramp (or its corner icon) for a **big editor**: a zoomable timeline with the waveform at 5 ms, frame-exact markers, typed times and ±1 / ±10 frame buttons; OK is one undo step, Cancel puts everything back. **Crop, Delogo, Drawbox and Pad** show a **picture of what is plugged in with a rectangle to drag** (move, resize, draw; Shift keeps the shape, Alt works from the middle); double-click it for a big editor with wheel zoom, a loupe, 16:9 / 9:16 / 1:1 / 4:3 / 21:9 buttons, arrow-key nudging and a slider to look at another moment. The numbers below stay the real values (a formula such as `iw/2` is shown dashed and becomes plain numbers when you drag). Every filter now passes the frame rate, length, size, sample rate and channels on to the next node, so a Trim later in the chain still knows the timeline. **Combine Streams** puts separated video and audio back into a clip. Colour fields have a swatch that opens a colour wheel. Ctrl+A, Ctrl+Z, Delete and friends belong to a text box while you type in it, and to the graph otherwise. The Viewer keeps playing while you edit (the new picture is swapped in without stopping) and plays again from the start once it has ended. **Curves** shows the curve (tabs for all colours, red, green, blue) and, in its big editor, the picture beside it with the effect applied live (After / Before / Split); the picture is on the left and the curve on the right unless you switch it in Settings → Big editors. **Equalizer and the other tone filters** show their real frequency response with a dot to drag (frequency across, gain up, wheel for Q), and **Pan / Channel Map** show a grid of output by input channels with quick buttons (Left ×2, Swap, Mono, Right ×2, Reset).

**New in this round** — *Dynamic add socket (DAS)*: nodes that take any number of inputs (Join Strings, Concatenate
Clips, Audio Mix, Join Audio, the Combine nodes) start with one socket and a dark grey dashed socket below it. Drop a
noodle on the dashed socket and it becomes a real socket and a new dashed one appears. Disconnecting never removes a
socket; the properties panel (N) has a *Sockets* list where Remove deletes one (and its noodle). Developer mode does the
same for numbered outputs. *Combine Streams* nodes (video / audio / subtitle / data / attachments) gather single streams,
possibly from different files, into one combined socket (the inverse of Separate Streams; use Concatenate Clips to join
in time). *Combine Streams into Clip* has a socket for every kind of stream a file can hold, plus chapters and metadata.
*Live analysis*: Measure Volume, Detect Silence and the other inspection nodes show their result inside the node and
re-measure by themselves a moment after a change (Studio mode, input must be connected). *Containers* are a separate
dropdown on every export node (default MP4 for video, MP3 for audio). *Stream names*: in Studio mode Separate Streams
labels its sockets with language, title and codec. *Select Stream* adapts its value box to "Select by" (dropdown from the
probed file). Audio bitrate is a dropdown. Dropping files on the canvas creates input nodes. Alt+drag on a node lifts it out of its connections (the nodes around it are rejoined) and
carries it; drop it on a line to insert it elsewhere. A node dropped into a line pushes the nodes after it right (and
the ones before it left) so it has room (auto-offset); one Undo takes the insert and the push back together. Frame members only leave a
frame with Alt+P. The Viewer starts again from the beginning after every change and plays sound through a WAV stream.

**Value node and the Trim sliders** — *Value* holds one number (type it or drag it) and sends it to any Number socket, for example
the Start / End (0 to 1) of a Trim. The Trim's slider follows every value that arrives through a socket: a marker fed by a socket
moves with it, is drawn amber and is locked; the other marker can still be dragged.

**Make Time Code and the Inspect nodes** — *Make Time Code* (the old Make Time) has a timestamp field above four slim
rollers: hours, minutes, seconds, milliseconds. Each roller is a section of a belt turning round a drum: the value in line
faces you sharp, the ones above and below tip away, shrink and fade. Drag to turn it, flick it and it keeps turning,
slowing by friction, then settles exactly on a value; every roller has its own momentum. Scroll over a roller or use the
arrow keys for single steps. Type or paste into the field (`00:01:30.500`, `1:30`, `90`, or `00:01:30:12` with a frame
rate) and the rollers spin to it; roll and the field follows. The picker edits the node's real settings (hours, minutes,
seconds, milliseconds, which are still in the panel and, under Advanced, have their sockets), is one undo step per turn,
and is held still while a socket feeds a part of the time. *Inspect Number*, *Inspect Time* and *Inspect Text* (Analysis
group) show what arrives on their socket inside the node as it changes, with no Run and no FFmpeg, in either mode.

**Time** — Time is its own socket type (teal `#008383`), not a Number: every time field (Trim start / end / duration, fades,
overlays, transitions, …) takes one, and Trim's Start / End outputs are Time sockets that now carry the real values. A Time
or Number can be plugged into a Time field (seconds); Text cannot (use *Time Convert*). Nodes: **Time Convert** (any form →
seconds, minutes, hours, text, `HH:MM:SS.mmm` or `HH:MM:SS:FF`), **Time Parts** (hours, minutes, seconds, milliseconds,
frames, totals), **Make Time** (from parts), **Timecode Math** (add, subtract, difference, min, max, average, multiply,
divide, snap / floor / ceiling to a frame, in either timecode format). `HH:MM:SS:FF` (frames at the end) is accepted
everywhere a time is typed; frames are read at the clip's frame rate (Trim) or the node's *Frame rate* field. Settings →
*Timecodes with frames* switches the player's time display and the "copy time" menu to that form.

**Player sound** — Settings → *Sound delay (ms)* fine-tunes sound against picture on your computer (raise it if the sound
comes after the picture).

**Filter nodes** — twelve nodes (six video, six audio) with a **Filter** dropdown: Color & Tone, Sharpness & Noise,
Geometry, Style & Effects, Key & Isolate, Time & Frames; Dynamics, Equalizer & Filter, Audio Effects, Cleanup,
Speed & Pitch, Channels. 125 FFmpeg filters in all. Choose a filter and the node shows exactly its settings, each with
its real range and unit and a plain-language explanation; every dropdown value inside (blend modes, curve presets,
scaling algorithms…) is explained too, in the tooltip, under the dropdown in the inspector and in an "Explain this
choice" panel that also shows the FFmpeg text it produces. Settings that differ from FFmpeg's defaults are the only ones
written to the command. The list was generated from, and checked against, the real FFmpeg. A filter your
FFmpeg build lacks gives a clear message. The Custom Video / Audio Filter nodes remain for anything else.

## Keyboard

Press **F1** (or the **Keys** button) for this list inside the program.

| Key | Does |
|---|---|
| Shift+A | Add menu; type to search (fuzzy). The chosen node follows the cursor until you click |
| Space | on the canvas: quick-add popup; when a Viewer is playing and focus is not in a box: play / pause |
| G | grab: carry the selected nodes with the mouse; click or Enter drops, Esc or right-click puts back |
| Shift+D | duplicate and carry the copies (Esc removes them again) |
| Ctrl+Shift+D | the same, and the copies keep the noodles that fed the originals |
| Ctrl+F | frame the selection; with nothing selected, an empty frame at the cursor (drag nodes into it while carrying them) |
| Ctrl+C / V | copy, paste |
| Delete, X | delete |
| Ctrl+X | delete and reconnect: what fed the node is joined to what it fed |
| M | mute / unmute |
| H | collapse / expand |
| A, Alt+A, Ctrl+I | select all, none, invert |
| F, Shift+F | link the selected nodes left to right (Shift+F rewires inputs that already have a line) |
| Alt + right-drag | lazy connect: drag from one node to another (Alt+Shift replaces) |
| Shift + right-drag | add a reroute point on every line the stroke crosses (lines out of one socket share one point) |
| Shift + drag a reroute point | pull a new line out of it (it keeps the same route); drop a point next to another of the same socket to join them |
| F5 | play the Viewer again from the start (also the Preview button in the Preview tab and in the Viewer's title bar) |
| Ctrl + right-drag | cut lines |
| Ctrl+Shift+click | look at a node or socket: a Viewer for pictures and sound, the matching Inspect node for a number, time or text socket |
| Ctrl+J, Ctrl+G, Alt+P | frame the selection, take it out of its frame |
| Home, Numpad . (or `.`) | fit everything, fit the selection |
| N | show / hide the properties panel |
| `,` / `.` | previous / next frame of the Viewer |
| Ctrl+Z, Ctrl+Y | undo, redo |
| Ctrl+N / O / S | new, open, save |
| F11, Esc | preview window full screen, close |

Note: F is now "link" as in Node Wrangler; fitting the selection moved to Numpad `.`. Ctrl+X is delete-and-reconnect, so
cut remains in the right-click menu.

## Command line

```
dotnet build
CLI="dotnet src/NodeEditor.Cli/bin/Debug/net8.0/NodeEditor.Cli.dll"
$CLI probe clip.mp4                     # what is inside a file
$CLI sample wf.json a.mp4 b.mp4         # trim each input to 2 s, join, export
$CLI validate wf.json                   # explain any problems
$CLI compile wf.json --shell powershell # show the FFmpeg command
$CLI run wf.json                        # execute it (independent outputs in parallel)
$CLI doc libx265                        # built-in help; also: doc crf, doc node/clip.trim
$CLI catalog                            # all node types
$CLI caps                               # what your FFmpeg supports
```
Add `--mode export` to validate / compile / run to see Export-mode behaviour without editing the file.

## Tests

```
test.bat                                              # Windows: engine tests, then window tests
dotnet run --project tests/NodeEditor.Tests            # engine + view models + real FFmpeg runs (no NuGet needed)
dotnet run --project tests/NodeEditor.Tests -- Trim    # filter by name
dotnet run --project tests/NodeEditor.App.Tests -- ./screenshots   # drives the real window headlessly, saves screenshots
```
Tests that need FFmpeg skip themselves if it is not installed. The engine tests use a small in-repo xunit-compatible
harness (`tests/NodeEditor.Tests/Harness`) because they were written where NuGet was unreachable; they use the normal
`[Fact]` / `Assert.*` API and can move to real xunit by swapping the harness for the packages.

## What has and has not been verified

Verified by automated tests against a real FFmpeg 6.1 (and, for the socket look, by reading colours and shapes back from rendered pixels): compile output and the files it produces (durations, streams,
pixel colours at given times, loudness, subtitles, chapters, metadata), every node's documentation, validation,
undo / redo, the whole canvas and window behaviour with simulated mouse and keyboard, preview rendering / frame
stepping / split compare, parallel jobs, cancellation, failure isolation, settings persistence.

**Not verified** (there was no display, sound card or GPU where this was built):
- how it looks and feels on a real screen (headless screenshots were checked, a real monitor was not);
- sound: ffplay is started and stopped correctly, and its start-up delay was measured (real-time fed sound used to start about 0.75 s late until the probing options were switched off), but nothing was heard. The picture clock is delayed by an estimated
  `AudioLatencySeconds = 0.15` so sound and picture line up; the right value depends on the sound device;
- the properties panel is docked beside the editor (it hides completely), not drawn over the node area as Blender's is;
- mapping assumption: Studio mode = the old Local mode, Developer mode = the old Export mode;
- hardware encoding: NVENC is the only hardware encoder offered in the Encode Video node (other encoders can be used through the extra-arguments box or a custom node); its commands are generated and the GPU limit is tested with stand-ins only, never on a GPU;
- Windows itself: the code is cross-platform and the paths and command styles are tested, but it was built on Linux.

Known limits: previews are live and never cached, so seeking far into a long file takes a moment (FFmpeg decodes up to that point); an export node's trim still decodes from
the start of the file (correct, just slower than input-side seeking); one window / one document at a time.

## Layout
```
src/NodeEditor.Media         media model, ffprobe, capability detection             (no dependencies)
src/NodeEditor.Core          sockets, graph, editor, node catalog, validation, docs (-> Media)
src/NodeEditor.Ffmpeg        compiler, command formatting, job runner, scheduler   (-> Core, Media)
src/NodeEditor.Presentation  view models and playback, no UI toolkit               (-> Core, Media, Ffmpeg)
src/NodeEditor.App           the Avalonia window (not in the .sln: it needs NuGet)
src/NodeEditor.Cli           command-line host
tests/NodeEditor.Tests       engine / view-model tests
tests/NodeEditor.App.Tests   headless window tests
docs/ARCHITECTURE.md         decisions and how the pieces fit
```

## Adding a node
1. Define it in `Core/Library/StandardNodes.cs` or `ExtendedNodes.cs`: ports, settings, validation, and its help text
   (`NodeHelp`, `Help`, `ChoiceH` sit right next to the definition).
2. Add its compiler in `Ffmpeg/StandardCompilers.cs` or `ExtendedCompilers.cs`.
3. Run the tests: the documentation-coverage test fails until every node, port, setting, choice and socket it introduces is explained.


## Player keys

Click the picture in the Preview tab (or open the preview window) and the player answers the usual media keys: **Space / K** play and pause,
**J / L** ten seconds back / forward, **Left / Right** one second (Shift ten seconds, Ctrl one frame), **, / .** one frame, **0 or Home** the start,
**End** the end, **1 … 9** jump to 10 % … 90 % of the length, **Up / Down** volume, **M** mute, **F** full screen. **Ctrl+C** copies the current time in
seconds and **Ctrl+Shift+C** as a timecode. The time shown next to the position slider can be selected, and its right-click menu copies the time as
seconds, timecode, frame number, the length, or time and length, ready to paste into a Trim field. There is no playback-speed key because the player has no speed control.
