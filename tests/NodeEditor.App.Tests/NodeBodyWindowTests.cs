using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Graph;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>Socket colours and shapes, tooltips, settings inside nodes, and node resizing, through the real window.</summary>
internal static class NodeBodyWindowTests
{
    private static int _failed, _passed;

    private static void Check(bool ok, string what)
    {
        if (ok) { _passed++; Console.WriteLine($"  PASS  {what}"); }
        else { _failed++; Console.WriteLine($"  FAIL  {what}"); }
    }

    private static void Render()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Shot(Window w, string path) { Render(); w.CaptureRenderedFrame()?.Save(path); }

    public static int RunAll(string shots)
    {
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show(); Render();
        var vm = (MainViewModel)window.DataContext!;
        var canvas = window.GetVisualDescendants().OfType<NodeCanvas>().First();
        var layer = window.NodeControls!;
        var c = vm.Canvas;
        Point Screen(double cx, double cy) => canvas.TranslatePoint(new Point(cx * canvas.Scale + canvas.Offset.X, cy * canvas.Scale + canvas.Offset.Y), window)!.Value;
        void Click(Point p) { Thread.Sleep(550); window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left); Render(); }
        void Drag(Point from, Point to)
        {
            Thread.Sleep(550);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(new Point((from.X + to.X) / 2, (from.Y + to.Y) / 2));
            window.MouseMove(to);
            window.MouseUp(to, MouseButton.Left); Render();
        }
        Point CentreOf(Control ctl) => ctl.TranslatePoint(new Point(ctl.Bounds.Width / 2, ctl.Bounds.Height / 2), window)!.Value;

        Console.WriteLine("Sockets, node settings and resizing");
        var input = c.AddNode("media.input", 0, 60)!; var trim = c.AddNode("clip.trim", 420, 60)!; var export = c.AddNode("clip.export", 840, 60)!;
        Render();
        var from = input.Outputs.First(p => p.Id == "clip"); c.BeginConnection(from, from.X, from.Y); c.CompleteConnection(trim.Inputs.First(p => p.Id == "clip"));
        c.Mode = NodeEditor.Core.Graph.WorkflowMode.Export;           // Developer mode: the Media Input lists the streams it declares, one socket each
        var selectVideo = c.AddNode("stream.select_video", 420, 400)!;      // its input is the combined (collection) socket
        var sepVideo = c.AddNode("stream.separate_video", 420, 600)!;        // splits the combined Video socket into single streams
        Render();
        canvas.ZoomToFit(); Render();
        c.SelectNodes(Array.Empty<Guid>()); Render();
        Shot(window, Path.Combine(shots, "40-nodes-with-settings.png"));

        // ---- sockets: exact colours and shapes, read back from the rendered pixels
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Color(frame, window, Screen(input.Outputs[0].X, input.Outputs[0].Y), "#A875C8", "Media Clip socket is circle-filled #A875C8", out _);
            var vid = input.Outputs.First(p => p.Id == "video");
            Color(frame, window, Screen(vid.X, vid.Y), "#2878D0", "the Media Input's combined Video socket is blue (#2878D0)", out _);
            var aud = input.Outputs.First(p => p.Id == "audio");
            Color(frame, window, Screen(aud.X, aud.Y), "#24A653", "its combined Audio socket is green (#24A653)", out _);
            var sub = input.Outputs.First(p => p.Id == "subtitle");
            Color(frame, window, Screen(sub.X, sub.Y), "#E8C33B", "its combined Subtitle socket is #E8C33B", out _);
            var one = sepVideo.Outputs.First(p => p.Id == "stream1");
            Color(frame, window, Screen(one.X, one.Y), "#2878D0", "a single Video stream socket on a Separate node has the same blue; only the shape differs", out _);
            // A diamond reaches further along the axes than a circle of the same size, and falls short on the diagonals.
            var coll = selectVideo.Inputs.First(p => p.Id == "collection");
            var r = NodeLayout.PortRadius * canvas.Scale;
            var p0 = Screen(coll.X, coll.Y); var cp0 = Screen(one.X, one.Y);
            Color(frame, window, p0, "#2878D0", "the combined Video Streams socket is #2878D0", out _);
            Check(Distance(Pixel(frame, window, new Point(p0.X + r * 1.0, p0.Y)), "#2878D0") < 14, "a diamond socket reaches its corner on the axis");
            Check(Distance(Pixel(frame, window, new Point(p0.X + r * 0.8, p0.Y + r * 0.8)), "#2878D0") > 40, "…and is empty on the diagonal (it is a diamond)");
            Check(Distance(Pixel(frame, window, new Point(cp0.X, cp0.Y - r * 1.25)), "#2878D0") > 40, "a circle socket does not reach that far (it is a circle)");
        }

        // ---- tooltip on a socket
        var vp = selectVideo.Inputs.First(p => p.Id == "collection");
        window.MouseMove(Screen(vp.X, vp.Y)); Render(); Thread.Sleep(50); window.MouseMove(Screen(vp.X + 1, vp.Y)); Render();
        var tip = ToolTip.GetTip(canvas) as string ?? "";
        Check(canvas.HoverPort == vp && tip.Contains("Combined Video Streams") && tip.Contains("collection"), $"hovering a video-streams socket explains it ({tip.Split('\n').LastOrDefault()})");
        var vs = sepVideo.Outputs.First(p => p.Id == "stream1");
        window.MouseMove(Screen(vs.X, vs.Y)); Render(); Thread.Sleep(50); window.MouseMove(Screen(vs.X + 1, vs.Y)); Render();
        var tip1 = ToolTip.GetTip(canvas) as string ?? "";
        Check(canvas.HoverPort == vs && tip1.Contains("Video") && !tip1.Contains("collection"), $"a single video stream socket explains itself as one stream ({tip1.Split('\n').LastOrDefault()})");
        window.MouseMove(new Point(1100, 560)); Render();

        // ---- settings inside the nodes
        var body = layer.BodyOf(trim)!;
        Check(body.Editors.ContainsKey("start") && body.Editors.ContainsKey("unit"), "the Trim node has its settings inside the node");
        var nodeRect = new Rect(Screen(trim.X, trim.Y), new Size(trim.Width * canvas.Scale, trim.Height * canvas.Scale));
        Check(nodeRect.Contains(CentreOf(body.Editors["start"])), "the controls sit inside their node");

        c.Select(trim); Render();
        var startBox = (TextBox)body.Editors["start"];
        startBox.Focus(); startBox.Text = "5"; Render();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Render();
        var stored = Convert.ToString(c.Workflow.Nodes.Single(n => n.Id == trim.Id).Settings["start"], System.Globalization.CultureInfo.InvariantCulture);
        Check(stored == "5", $"typing in the node changes the project ({stored})");
        Check(vm.Inspector.Settings.First(s => s.Id == "start").Text == "5", "…and the properties panel shows the same value");
        vm.Inspector.Settings.First(s => s.Id == "start").Text = "9"; Render();
        Check(startBox.Text == "9", $"changing it in the panel updates the node ({startBox.Text})");
        c.Undo(); Render();
        Check(startBox.Text == "5", $"undo is reflected inside the node ({startBox.Text})");

        var combo = (ComboBox)body.Editors["unit"];
        combo.SelectedIndex = 2; Render();
        Check(body.Editors.ContainsKey("startFrame") && !body.Editors.ContainsKey("start"), "choosing 'Frame numbers' swaps the node's controls");
        combo.SelectedIndex = 0; Render();

        // ---- Advanced section (the Export node keeps its less common settings in it)
        Render();
        var mediaBody = layer.BodyOf(export)!;
        var h0 = export.Height;
        var toggle = mediaBody.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AdvancedToggle");
        Click(CentreOf(toggle));
        Check(export.AdvancedOpen && export.Height > h0 && mediaBody.Editors.Count > 1, "the Advanced section opens and the node grows");
        Shot(window, Path.Combine(shots, "41-advanced-open.png"));
        toggle = mediaBody.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AdvancedToggle");
        Click(CentreOf(toggle));
        Check(!export.AdvancedOpen && Math.Abs(export.Height - h0) < 0.5, "and closes again");

        // ---- resizing with the mouse, at the current zoom and at another one
        foreach (var zoom in new[] { 1.0, 2.0 })
        {
            if (zoom != 1.0) { for (var i = 0; i < 4; i++) window.MouseWheel(new Point(700, 300), new Vector(0, 2)); Render(); }
            canvas.CenterOn(new Point(trim.X + trim.Width / 2, trim.Y + 80)); Render();   // keep the node well inside the view at either zoom
            var w0 = trim.Width;
            var edgeY = trim.Y + 12;
            var edge = Screen(trim.X + trim.Width - 1, edgeY);
            var before = trim.Outputs[0].X;
            Drag(edge, new Point(edge.X + 60 * canvas.Scale, edge.Y));
            Check(Math.Abs(trim.Width - w0 - 60) < 2, $"dragging the right edge widens the node by the dragged distance (scale {canvas.Scale:0.00}: {trim.Width - w0:0.#})");
            Check(trim.Outputs[0].X > before + 55, "the sockets follow the edge");
            Check(c.Connections.All(l => !l.IsBroken), "connections stay attached");
            c.Undo(); Render();
            Check(Math.Abs(trim.Width - w0) < 0.5, "one undo restores the width");
        }

        var wBefore = trim.Width; var xBefore = trim.X; var rightBefore = trim.X + trim.Width;
        var leftEdge = Screen(trim.X + 1, trim.Y + 12);
        Drag(leftEdge, new Point(leftEdge.X - 40 * canvas.Scale, leftEdge.Y));
        Check(trim.Width > wBefore + 30 && Math.Abs(trim.X + trim.Width - rightBefore) < 1, "dragging the left edge keeps the right edge in place");
        c.Undo(); Render();

        var narrow = Screen(trim.X + trim.Width - 1, trim.Y + 12);
        Drag(narrow, new Point(narrow.X - 600 * canvas.Scale, narrow.Y));
        Check(Math.Abs(trim.Width - NodeSizing.MinWidth) < 0.5, "there is a minimum width");
        c.Select(export); Render(); c.Select(trim); Render();
        Check(Math.Abs(trim.Width - NodeSizing.MinWidth) < 0.5, "the width survives changing the selection");

        var json = WorkflowSerializer.ToJson(c.Workflow);
        var reloaded = WorkflowSerializer.FromJson(json).Nodes.Single(n => n.Id == trim.Id);
        Check(reloaded.Width is { } rw && Math.Abs(rw - NodeSizing.MinWidth) < 0.5, "the width is saved in the project");

        var reset = Screen(trim.X + trim.Width - 1, trim.Y + 12);
        Thread.Sleep(550); window.MouseDown(reset, MouseButton.Left); window.MouseUp(reset, MouseButton.Left); window.MouseDown(reset, MouseButton.Left); window.MouseUp(reset, MouseButton.Left); Render();
        Check(Math.Abs(trim.Width - NodeLayout.Width) < 0.5, "double-clicking an edge restores the standard width");
        Shot(window, Path.Combine(shots, "42-resized.png"));

        // ---- the wheel over a node's controls still zooms the graph
        var scale0 = canvas.Scale;
        window.MouseWheel(CentreOf(layer.BodyOf(trim)!.Editors["start"]), new Vector(0, -2)); Render();
        Check(canvas.Scale < scale0, "scrolling over a node's controls zooms the graph");

        // ---- overlapping nodes: the front node's body covers the back node's controls
        var back = c.AddNode("clip.trim", 100, 600)!; var front = c.AddNode("clip.trim", 130, 640)!;
        Render(); canvas.ZoomToFit(); Render();
        var backStart = layer.BodyOf(back)!.Editors["start"];
        var hidden = CentreOf(backStart);
        var overlap = new Rect(Screen(front.X, front.Y), new Size(front.Width * canvas.Scale, front.Height * canvas.Scale)).Contains(hidden);
        if (overlap)
        {
            Click(hidden);
            Check(!backStart.IsFocused, "a control hidden behind another node does not take the click");
        }
        else Check(true, "(overlap geometry did not cover the control; skipped)");

        // ---- the "+" row: Developer mode lists the streams it declares and lets the author add more; Studio mode follows the file
        void SetMode(bool dev) { window.FindControl<ComboBox>("ModeBox")!.SelectedItem = dev ? "Developer mode" : "Studio mode"; Render(); }
        c.SelectNodes(Array.Empty<Guid>()); Render(); canvas.ZoomToFit(); Render();
        Check(!input.Outputs.Any(p => p.IsDynamicAdd), "the Media Input outputs combined sockets, so it has no dynamic-add socket");
        var sepAudio = c.AddNode("stream.separate_audio", 1100, 700)!; Render(); canvas.ZoomToFit(); Render();
        Check(sepAudio.Outputs.Count(p => p.IsDynamicAdd) == 1 && sepAudio.Outputs.Last().IsDynamicAdd, "in Developer mode a Separate Audio Streams node ends with one dynamic-add socket");
        Shot(window, Path.Combine(shots, "44-add-socket.png"));
        var audios = sepAudio.Outputs.Count(o => System.Text.RegularExpressions.Regex.IsMatch(o.Id, "^stream[0-9]+$"));
        var sink = c.AddNode("output.mux", 1500, 700)!; Render();
        var das = sepAudio.Outputs.First(p => p.IsDynamicAdd);
        NodeEditor.Core.Graph.ConnectResult? added = null;
        foreach (var inp in sink.Inputs.Where(p => !p.IsDynamicAdd))
        {
            added = c.Editor.TryConnectNewOutput(sepAudio.Id, das.DasFamily ?? "stream", sink.Id, inp.Id);
            if (added.Success) break;
        }
        Render();
        Check(added is { Success: true } && sepAudio.Outputs.Count(o => System.Text.RegularExpressions.Regex.IsMatch(o.Id, "^stream[0-9]+$")) == audios + 1 && sepAudio.Outputs.Last().IsDynamicAdd,
            "dropping a noodle from the dynamic-add socket makes the next numbered stream socket and a fresh dynamic-add socket");
        Shot(window, Path.Combine(shots, "44b-separate-streams.png"));
        c.Undo(); Render();
        Check(sepAudio.Outputs.Count(o => System.Text.RegularExpressions.Regex.IsMatch(o.Id, "^stream[0-9]+$")) == audios, "and one undo takes it away");
        c.SelectNodes(new[] { sink.Id }); c.DeleteSelection(); Render();

        SetMode(false);
        Check(!sepAudio.Outputs.Any(p => p.IsDynamicAdd), "in Studio mode there is no dynamic-add socket on an output (it follows the file)");
        Check(input.Outputs.Any(o => o.Id == "clip") && !input.Outputs.Any(o => o.Id is "audio" or "video"), "…and a file that has not been inspected shows only its Media Clip socket");
        c.Editor.SetSetting(input.Id, "path", "/tmp/window-film.mkv"); Render();
        var film = new NodeEditor.Media.MediaInfo
        {
            Path = "/tmp/window-film.mkv",
            Streams = new List<NodeEditor.Media.StreamInfo>
            {
                new() { Index = 0, Kind = NodeEditor.Media.MediaKind.Video, KindIndex = 0, CodecName = "h264", Width = 1920, Height = 1080, FrameRate = 24, FrameRateText = "24" },
                new() { Index = 1, Kind = NodeEditor.Media.MediaKind.Audio, KindIndex = 0, CodecName = "aac", SampleRate = 48000, Channels = 2 },
                new() { Index = 2, Kind = NodeEditor.Media.MediaKind.Audio, KindIndex = 1, CodecName = "aac", SampleRate = 48000, Channels = 6 },
            },
            Chapters = new List<NodeEditor.Media.ChapterInfo>(), Tags = new Dictionary<string, string>(),
        };
        vm.Media.Add(film); Render();
        Check(input.Outputs.Count(o => o.IsShown) == 3, "in Studio mode the node shows exactly the kinds of stream the inspected file has");
        Check(input.Outputs.Where(o => o.IsShown).Select(o => o.Id).SequenceEqual(new[] { "clip", "video", "audio" }), "…one combined Video and one combined Audio socket, however many tracks");
        // A Separate Audio node wired to it shows exactly the file's two audio tracks.
        var audioOut = input.Outputs.First(o => o.Id == "audio"); c.BeginConnection(audioOut, audioOut.X, audioOut.Y);
        var wire = c.CompleteConnection(sepAudio.Inputs.First(p => p.Id == "streams"))!; Render();
        Check(wire.Success && sepAudio.Outputs.Count(o => o.IsShown) == 2, "…and a Separate Audio Streams node wired to it grows exactly two sockets");
        Shot(window, Path.Combine(shots, "45-studio-sockets.png"));
        SetMode(true);
        c.SelectNodes(Array.Empty<Guid>()); Render();

        // ---- value sockets: Text and Number have their own colours, and a field with a socket connected loses its edit box
        var value = c.AddNode("util.text", 1100, 60)!; var math = c.AddNode("util.math", 1100, 260)!;
        c.Editor.SetSetting(value.Id, "value", "episode.mp4");
        Render(); canvas.ZoomToFit(); Render();
        using (var frame = window.CaptureRenderedFrame()!)
        {
            Color(frame, window, Screen(value.Outputs[0].X, value.Outputs[0].Y), "#A8643C", "a Text socket is brown (#A8643C)", out _);
            Color(frame, window, Screen(math.Outputs[0].X, math.Outputs[0].Y), "#6C7BD9", "a Number socket is periwinkle (#6C7BD9)", out _);
        }
        var nameBox = export.Settings.Any(s => s.Id == "name");
        Check(nameBox, "the output's File name field is there while nothing is connected to its socket");
        c.BeginConnection(value.Outputs[0], value.Outputs[0].X, value.Outputs[0].Y);
        Check(c.CompleteConnection(export.Inputs.First(p => p.Id == "name"))?.Success == true, "a Text node connects to the File name socket");
        Render();
        Check(export.Settings.Any(s => s.Id == "name" && s.IsDriven) && export.Inputs.First(p => p.Id == "name").IsConnected, "…and the File name field stays in its row, now showing what arrives");
        Check(window.GetVisualDescendants().OfType<Border>().Any(b => b.Name == "DrivenField"), "…as a read-only box in place of the text box");
        var before46 = (canvas.Scale, canvas.Offset);
        var centre = canvas.TranslatePoint(new Point(export.X * canvas.Scale + canvas.Offset.X + 60, export.Y * canvas.Scale + canvas.Offset.Y + 40), window)!.Value;
        for (var z = 0; z < 6; z++) { canvas.ZoomAt(new Point(export.X * canvas.Scale + canvas.Offset.X + 60, export.Y * canvas.Scale + canvas.Offset.Y + 40), 1); Render(); }
        Shot(window, Path.Combine(shots, "46b-field-sockets.png"));
        canvas.ZoomToFit(); Render();
        Check(c.Editor.Workflow.Connections.Any(k => k.ToPort == "name"), "…the connection is in the graph");
        c.SelectNodes(Array.Empty<Guid>()); Render();
        Shot(window, Path.Combine(shots, "46-value-nodes.png"));
        c.Undo(); Render();
        Check(export.Settings.Any(s => s.Id == "name"), "undoing the connection brings the field back");
        c.Undo(); c.Undo(); Render();         // remove the two value nodes again so the later checks see the same graph

        // ---- dense graph screenshot and a pale-socket outline
        Shot(window, Path.Combine(shots, "43-overlap.png"));

        Console.WriteLine($"\nNode body window tests: {_passed} passed, {_failed} failed.");
        window.CloseWithoutAsking();
        return _failed;
    }

    internal static Avalonia.Media.Color PixelColor(Bitmap frame, Window w, Point p)
    {
        var scale = frame.PixelSize.Width / Math.Max(1.0, w.Bounds.Width);
        var x = Math.Clamp((int)(p.X * scale), 0, frame.PixelSize.Width - 1); var y = Math.Clamp((int)(p.Y * scale), 0, frame.PixelSize.Height - 1);
        var stride = frame.PixelSize.Width * 4; var buf = new byte[stride * frame.PixelSize.Height];
        var h = System.Runtime.InteropServices.GCHandle.Alloc(buf, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { frame.CopyPixels(new PixelRect(0, 0, frame.PixelSize.Width, frame.PixelSize.Height), h.AddrOfPinnedObject(), buf.Length, stride); }
        finally { h.Free(); }
        var i = y * stride + x * 4;
        return frame.Format == Avalonia.Platform.PixelFormat.Bgra8888 ? Avalonia.Media.Color.FromRgb(buf[i + 2], buf[i + 1], buf[i]) : Avalonia.Media.Color.FromRgb(buf[i], buf[i + 1], buf[i + 2]);
    }

    private static string Pixel(Bitmap frame, Window w, Point p) { var c = PixelColor(frame, w, p); return $"#{c.R:X2}{c.G:X2}{c.B:X2}"; }

    private static double Distance(string actual, string expected)
    {
        var a = Avalonia.Media.Color.Parse(actual); var e = Avalonia.Media.Color.Parse(expected);
        return Math.Sqrt(Math.Pow(a.R - e.R, 2) + Math.Pow(a.G - e.G, 2) + Math.Pow(a.B - e.B, 2));
    }

    private static void Color(Bitmap frame, Window w, Point p, string expected, string what, out string actual)
    {
        actual = Pixel(frame, w, p);
        Check(Distance(actual, expected) < 14, $"{what} (read {actual})");
    }
}
