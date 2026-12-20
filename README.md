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

**Sockets** — every socket type has one colour and one shape, the same on every node, on both ends of a line and in the
tooltips: **circle = one item, diamond = a combined collection** (shape follows what the socket carries, never whether it
is an input or an output).

| Socket | Colour | Shape |
|---|---|---|
| Media Clip | `#A875C8` | circle |
| Video Streams (a bundle) / Single Video Stream | `#2878D0` | diamond / circle |
| Audio Streams (a bundle) / Single Audio Stream | `#24A653` | diamond / circle |
| Video Frames (collection) / Single Video Frame | `#F08A36` | diamond / circle |
| Subtitle | `#E8C33B` | circle (a bundle of tracks is a diamond) |
| Data Stream | `#9853C9` | circle (a bundle is a diamond) |
| Chapters | `#DF75A9` | diamond |
| Metadata | `#9299A3` | circle |
| Attachments | `#E6E6E6` (gets a contrasting outline) | circle (a bundle is a diamond) |
| Online Stream | `#35AFA0` | circle |
| Number | `#6C7BD9` | circle |
| Text | `#A8643C` | circle |

Two types the list did not cover get their own colours: decoded Audio Samples `#C49A6C` (diamond) and "any stream" `#B4BAC6`.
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

**Buttons** — one shared style set in `App.axaml`: standard (grey face, 5 px corners, 30 px high), **primary** (accent blue: Run, OK, Apply, Preview selected node, Ask), **flat** (toolbar buttons that show a face on hover), **danger** (Cancel, Stop rendering) and a dimmed disabled state. New windows get it automatically; use `Classes="primary"` etc.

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
fuzzy: whole words and word starts rank first, then letters in order ("ctrm" finds Trim Clip), and small typos are forgiven
("tirm", "fadee"). It looks at the node name, its keywords (typing "cut" finds Trim Clip), its group and its id, shows the matched
letters in bold and the group on the right. The quick-add popup (Space / double-click) ranks saved groups the same way.

**Collapsing nodes** — click the arrow at the left of a node's header, or press **H** with nodes selected. A collapsed node
shows only its title and the sockets that have a line on them, stacked underneath; settings are hidden. Connecting to a
collapsed node shows that socket. Collapsed state is saved with the project.

**Lines (noodles)** — left of a node are inputs, right are outputs. Drag from an **output** socket to start a line.
Pressing an unconnected **input** does nothing for now. Drag from a **connected input** to pick its line up (like
Blender): drop it on another input to move it, on empty canvas to disconnect it, press Escape to put it back — one undo
step either way. **Ctrl + right-drag** across lines cuts them.

**Catalog (69 node types, 12 categories)** — Input & Source · Stream Management · Sequential Editing · Video Processing ·
Audio Processing · Subtitle Processing · Filtering & Compositing · Encoding & Decoding · Container & Muxing · Streaming ·
Analysis & Inspection · Advanced. Highlights: trim by time or frame, concatenate with automatic format matching, change speed, transitions (crossfades),
scale / crop / fit to frame / rotate / flip / frame rate / deinterlace, colour adjust / hue / black & white, blur / sharpen /
denoise, overlay, blend, mask, text, subtitle burn-in / extract / convert / retime, audio mix / join / volume / fade /
delay / loudness normalise / frequency filter / channel layout, *clips* that carry picture and sound together, export to
video, audio, GIF, still image and HLS, streaming out to a network address, analysis nodes (volume, loudness, silence,
black borders, black frames, scene changes), and custom video / audio filter nodes for anything not covered.

**Preview** — select a node and press **Preview** (Ctrl+P): the program renders what that node produces and plays it in
the Preview tab. Play / pause (Space), frame step (`,` and `.`), seek bar, loop, mute and volume, quality
(Full / Half / Quarter / Proxy / Cached), a time range to preview, full-screen window (double-click the picture, F11),
and **before / after compare** (split with a draggable divider, or side by side). Renders are cached on disk, so
previewing an unchanged node again is instant.

**Values: String, Math and Time Convert** (Add menu → Utilities) — nodes that make plain values instead of media. The **String**
node holds a piece of text (a file name, a folder, a path, a caption). **Math** does add, subtract, multiply, divide, power,
remainder, smaller / larger, average, absolute value, negate, round (to B decimals), round down / up and square root. **Time
Convert** turns seconds, milliseconds, minutes, hours, frames or a timecode (`1:30.5`, `00:01:30:12`) into any of those; it
outputs a Number (in the chosen unit) and a Text (written out). Frames need a frame rate you give it; nothing is assumed.
Fields that can take a value show a **socket of their own** on the node, labelled like the field and marked "(optional)":
the Folder and File name of every output, the file of a Media Input / image / subtitle input, trim and fade times and
durations, frame numbers, sizes, frame rates, gain, drawtext text, stream addresses. Connect a Text or Number socket there
and the field disappears for as long as the line is connected (undo brings it back); the value is used when the command is
made, so it works in the preview, the run and the exported command alike. A number may be used where text is wanted, never
the other way round; a whole-number field refuses 2.5 and tells you to put a Math node set to Round in front. A calculation
that cannot be done (dividing by zero, a time that cannot be read) is reported on the node that failed, with the reason.

**Help** — every node, setting, option and socket type has a quick, a detailed and a technical explanation
(hover, or *Learn more* in the inspector). Errors say what is wrong and how to fix it. The **Ask** tab answers
*Why this codec?*, *Why is this connection incompatible?*, *What is the difference between these two options?* and
*What happens if I change this setting?* — the last one by actually compiling the graph both ways and showing the
difference between the two commands; the codec answer also reports what your installed FFmpeg says about the encoder.

**Running** — the **FFmpeg command** tab is always up to date: it is rebuilt a moment after every edit, its text can be selected, and **Copy command** puts all of it on the clipboard. **Run** executes the command(s). Each output node is one FFmpeg job.
Independent outputs run side by side (the number is in Settings; GPU encoders are limited separately), a failing output
does not stop the others, **Cancel** stops everything, analysis results appear in the Run log, and streaming outputs run
until you press Cancel. Progress is shown per job.

**Two modes, one graph** — the dropdown at the top left of the editor: **Studio mode** inspects real files and your FFmpeg;
**Developer mode** produces commands for another machine and checks nothing locally (and shows the command tab). Switching
never changes the graph.

**One socket per stream** — a Media Input (and a Subtitle File Input) has a Media Clip socket plus one numbered socket per
stream: Video 1, Audio 1, Audio 2, Subtitle 1, Data 1, Attachment 1 … In **Studio mode** it shows exactly the streams the
inspected file has (plus Chapters and Metadata when the file has them); until the file has been inspected only the Media
Clip socket shows. In **Developer mode**, where files are not inspected, the node shows the streams you declared and a
**+ Add socket** row under them (right-click the node → Sockets to remove one; a wired socket is never removed or hidden).
Nothing about a file is assumed: no width, height, frame rate or sample rate is invented. Nodes that need them (Concat
with "match clips", Transition) take explicit values or stop with a clear message; key-frame spacing falls back to a
time schedule when the frame rate is unknown. Older projects with the combined Video/Audio sockets load and compile
unchanged (those sockets show while wired).

**Properties panel** — the panel on the right works like Blender's N panel: **N** (or the small tab on its edge) hides and
shows it, and the choice is remembered.

**Output location** — output nodes ask for a **Folder** (with a Browse button that opens a folder chooser) and a **File name**;
the program joins them. A full path typed into the name is used as it is. The folder is created when you run if it does not
exist. Projects saved with a single file path open with it split into folder and name.

**Files** — Ctrl+N / O / S (Shift+S for Save as). Workflows are JSON (schema-versioned; unknown nodes and settings are
kept, never dropped). You are asked before unsaved changes are thrown away.

## Keyboard

| Key | Does |
|---|---|
| Space | on the canvas: quick-add popup; when a preview is loaded and focus is not in a box: play / pause |
| Ctrl+P | preview the selected node |
| `,` / `.` | previous / next frame |
| F, Home | fit everything in view |
| Ctrl+G | frame around the selection |
| Ctrl+D / C / X / V | duplicate, copy, cut, paste |
| Shift+A | Add menu |
| H | collapse / expand selected nodes |
| N | show / hide the properties panel |
| A, Alt+A | select all, deselect all |
| Shift+D, X, Delete | duplicate, delete |
| Ctrl + right-drag | cut lines |
| Esc | close any menu; put back a line being carried |
| Ctrl+A, Delete | select all, delete |
| Ctrl+Z, Ctrl+Y | undo, redo |
| Ctrl+N / O / S | new, open, save |
| F11, Esc | preview window full screen, close |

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
- sound: ffplay is started and stopped correctly, but nothing was heard. The picture clock is delayed by an estimated
  `AudioLatencySeconds = 0.15` so sound and picture line up; the right value depends on the sound device;
- the properties panel is docked beside the editor (it hides completely), not drawn over the node area as Blender's is;
- mapping assumption: Studio mode = the old Local mode, Developer mode = the old Export mode;
- hardware encoding: NVENC is the only hardware encoder offered in the Encode Video node (other encoders can be used through the extra-arguments box or a custom node); its commands are generated and the GPU limit is tested with stand-ins only, never on a GPU;
- Windows itself: the code is cross-platform and the paths and command styles are tested, but it was built on Linux.

Known limits: final exports are always rendered (only previews are cached); an export node's trim still decodes from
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
