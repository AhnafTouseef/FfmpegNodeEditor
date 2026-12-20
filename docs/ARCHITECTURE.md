# Architecture and decisions

## Modules
```
Media  <-  Core  <-  Ffmpeg  <-  Presentation  <-  App (Avalonia)
                          \-----  Cli
```
- **Media**: what files contain (streams, chapters, tags), ffprobe parsing, FFmpeg capability detection, time parsing. No knowledge of graphs.
- **Core**: everything about *editing a workflow* — socket types, workflow model, editor (undo/redo), node catalog, validation, documentation. No FFmpeg command text, no UI.
- **Presentation**: view models for a node-editor window (`CanvasViewModel`, `InspectorViewModel`, `PaletteViewModel`, `AddMenuViewModel`, `ExecutionViewModel`, `MainViewModel`) with no UI-toolkit types, so every behaviour is unit-tested. Geometry (`NodeLayout`) lives here so drawing and hit-testing cannot disagree. Probing runs in the background (`BackgroundMediaInfo`) so validation never blocks the UI thread.
- **App**: the Avalonia shell. One custom control draws the canvas; XAML defines the panels. No editing logic.
- **Ffmpeg**: one backend that turns a validated workflow into jobs, formats commands for a shell, and runs them. A different backend (another encoder, a native pipeline) would be another project beside it.

## Key decisions
**Typed sockets carry more than "video/audio".** A socket type is (form, media kind, cardinality). Forms: Clip, Encoded, Decoded, Chapters, Metadata. Connecting incompatible sockets returns a list of *specific* problems (needs decode, needs a selector, collection to single, ...) which become plain-language messages and suggested fixes. One→Many widens implicitly; Many→One always needs a selector node.

**Validation never repairs.** Unknown node types, invalid ports and unsupported features are kept in the file and reported. Switching Local↔Export therefore cannot silently lose anything.

**Only the upstream of each output is validated and compiled.** An unfinished side branch does not block a finished output; it gets a warning.

**One FFmpeg job per output node**, with a single `-filter_complex`. Tags that FFmpeg drops when a stream passes through a filter are copied back explicitly (`-map_metadata:s:X`), and because any manual `-map_metadata:s` disables FFmpeg's automatic tag copying for *all* streams, every stream is copied explicitly. Global metadata uses `-map_metadata:g` (plain `-map_metadata -1` also wipes per-stream language/title — verified empirically).

**Documentation is data.** `Documentation/en.json` is embedded and keyed by id (`node/…`, `port/…`, `setting/…`, `choice/{group}/{value}`, `socket/…`, `concept/…`). `DocumentationCoverage` derives the required ids from the catalog, so a node can't ship unexplained. Availability notes ("your FFmpeg includes libx265" / "your target assumptions don't list it") are computed from capabilities or the stated target, never hard-coded.

**Settings are loose values with a catalog-defined shape**, so unknown or future settings survive load/save.

## Execution
`CompileSession` walks the upstream of each output node and produces one `FfmpegJob` per output (a render, an analysis that writes `-f null`, or a stream). Where one output feeds several consumers the compiler inserts `split` / `asplit` itself.
`JobScheduler` runs the jobs of one workflow. Outputs of different nodes do not depend on each other, so they run side by side: at most `MaxParallelJobs` at once (default: half the cores, 1 to 4), jobs that use a hardware encoder or decoder (`*_nvenc`, `*_qsv`, `*_amf`, `*_vaapi`, `*_videotoolbox`, `-hwaccel`) share a separate `MaxHardwareJobs` limit (default 1), two jobs never write the same file at once, and a failing job does not stop the others. Locks are always taken in the order file → hardware → CPU so jobs cannot wait on each other in a circle. Streams are not counted against the CPU limit and run until cancelled; stopping one is a success. Cancelling kills every FFmpeg process tree and every waiting job.
Previews use `PreviewCompiler`: the same graph, cut at the selected node, rendered to a cached proxy file `{signature}.{quality}.mp4` (the signature is a hash of the upstream graph, so an unchanged node is a cache hit). `MediaPlayerCore` plays a rendered file: FFmpeg decodes to a raw BGRA pipe, a stopwatch is the clock, ffplay (no window) provides the sound.

## Graph editing
Reroute points are waypoints stored on the connection; they change how a line is drawn, never what is compiled. Frames are rectangles stored in the workflow; a node belongs to a frame by position, so moving a frame moves what is inside it. A *reusable group* is a snippet (nodes, internal connections, waypoints, frames) saved as JSON; inserting one assigns fresh ids. Some nodes are marked as *bridges* (frames → clip, samples → clip, clip compose): when the user connects two sockets that are incompatible only because a bridge is missing, the editor adds the bridge and connects through it, and the connection feedback says so before the mouse is released.

## Socket appearance, node settings, node width
`SocketAppearances` (Core) is the single registry of how a socket looks: key, display name, colour, shape, cardinality, tooltip text. `SocketType.Appearance` finds the entry through an ordered rule list (newest rule first), so new types need no change to nodes or to the canvas, and nothing in it takes part in `SocketCompatibility`. `NodeInstance.Width` and `AdvancedOpen` are stored in the project (omitted when default, so old files load unchanged); resizing goes through `WorkflowEditor.ResizeNode` and is one undo step. Settings shown inside a node are the same `SettingViewModel` objects the inspector uses (`NodeViewModel.Settings`), which is why the two can never disagree. The node frame, ports and connections are drawn by `NodeCanvas`; the settings controls are real Avalonia controls in `NodeControlsLayer`, one `NodeBodyView` per node, placed with the canvas's zoom and pan and clipped where a node in front covers them. `CanvasOverlay` sits above that layer and draws the drag line, selection box and minimap so they are never hidden by controls.

## Help
Documentation is data keyed by id, and most of it now sits next to the definition it describes (`NodeHelp`, `Help`, `ChoiceH`) and is merged with `Documentation/en.json` at load. `AskEngine` answers questions from that data plus the live compile: "what happens if I change this" compiles the graph with and without the change and shows a `CommandDiff`; "why this codec" adds what `ffmpeg -h encoder=NAME` reports on the installed build.

## Settings
`AppSettings` (JSON in `%APPDATA%/FfmpegNodeEditor/settings.json`, or `$FFMPEG_NODE_EDITOR_DATA`): FFmpeg path, job limits, canvas toggles. A missing or damaged file means defaults. `FfmpegTools.Choose` makes the chosen path win over environment variables and `PATH`.

## Not done, on purpose
- **Input-side seeking** for trims (`-ss` before `-i`) would make cutting from the middle of a long file faster. It changes timestamps when one input feeds several cuts, so exports still use the always-correct `trim` filter.
- **Caching of final exports.** Previews are cached; an export always renders, because skipping it based on a file already being there can silently give stale output.
- **Several documents at once** and **plug-in nodes**.

## UI framework
**Avalonia** (decided): cross-platform, same C#/XAML. The window is a thin shell over `NodeEditor.Presentation`, so a different front end (or a web UI) would reuse everything except `NodeEditor.App`.

Known gaps in the window: no multi-line editor for extra arguments, one document at a time, and nothing has been seen on a real display yet.

## Phase 3 notes (menus, collapse, frames, noodles, outputs)

- **Collapse** is `NodeInstance.Collapsed` (saved). `NodeViewModel` derives width, height and per-port `DisplayIndex`/`IsShown` from it; connections are refreshed *after* the connected flags so hidden sockets never get a line.
- **Frames** carry `Members`. `CanvasViewModel.RefitFrames` computes each frame as the bounding box of its members plus `FrameViewModel.Padding` on every refresh (derived, not an undo step). Membership changes only at the end of a real move (`AssignFrameMembership`) and is one undo step. Old projects: members are the nodes lying inside the saved rectangle.
- **Connections**: `BeginConnection` accepts outputs, and connected inputs (it removes the last incoming line inside an undo group and carries it); `CompleteConnection` moves, removes or restores it. Escape calls `AbortConnection`. `CutConnections` samples each line's Bézier segments.
- **Menus**: `AddMenuViewModel` holds state; `AddMenuView` (App) draws it over the canvas and closes itself on blank or right clicks; the window handles Escape and outside-presses for the quick-add search. `MainViewModel.CloseMenus` is the single "close everything" entry. Typing while the Add menu is open feeds `AddMenuViewModel.Type` (window-level text-input tunnel handler; the canvas ignores its shortcuts while `ShortcutsSuspended`). Ranking lives in `Core/Nodes/FuzzySearch.cs` (word-exact > prefix > word-start > substring > in-order letters > one/two-typo edit distance; name > keywords > group > id) and is shared by `NodeCatalog.Search`, the Add menu and the quick-add popup.
- **Outputs**: sinks have `folder` (kind `Folder`) and `name`. `SettingsReader` still answers `path` (= `OutputPaths.Combine`) so compilers are unchanged; `OutputPaths.MigrateLegacy` converts old projects on open.
- **Live command**: `ExecutionViewModel` recompiles 120 ms after the last edit and writes `CommandText`.

**Port families.** A node can declare `PortFamily` groups (Video n, Audio n, …). The counts live in hidden node settings; `PortVisibility.Outputs` decides what is drawn (Studio: the probed file, Developer: the declared counts, wired sockets always kept) and `NodeDefinition.FindOutput` resolves any numbered id 1..64 so a saved wire never dangles. `WorkflowEditor.AddSocket/RemoveSocket` change the counts undoably. Compilers emit one `-map` per numbered socket (real stream index when probed, symbolic otherwise). No media fact is hard-coded anywhere: unknown values stay null until a probe or an explicit setting supplies them.

**Value sockets.** `SocketType.Number` / `SocketType.Text` carry plain values (a Number may be used as Text, not the reverse). A setting marked `Socket = true` also offers an input port with the same id (`PortDefinition.SettingId`; only while the field applies, so frame fields do not add sockets while trimming by time). `ValueGraph` (Core) evaluates value nodes (`NodeDefinition.EvaluateValues`) and overlays what is connected onto a node's settings; `NodeCatalog.Settings(workflow, node)` returns that overlay and is what validation (`NodeValidationContext`, `WorkflowValidator`), compilation (`NodeCompileContext`) and the canvas use, so the FFmpeg backend never sees a value socket. Problems (divide by zero, unreadable time, a fraction for a whole-number field) are `ValueProblem`s turned into diagnostics on the node that caused them. Value nodes register no-op compilers.
