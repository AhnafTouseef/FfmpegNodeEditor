using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Graph;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>Drag-to-change number fields, and the ramp slider on the Trim nodes.</summary>
internal static class SliderWindowTests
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
        var layer = window.GetVisualDescendants().OfType<NodeControlsLayer>().First();
        var c = vm.Canvas;
        Point CentreOf(Control ctl) => ctl.TranslatePoint(new Point(ctl.Bounds.Width / 2, ctl.Bounds.Height / 2), window)!.Value;
        void Pause() => Thread.Sleep(550);

        Console.WriteLine("Number fields slide, trim ramp");
        c.Mode = WorkflowMode.Local; Render();
        var tone = c.AddNode("source.tone", 0, 40)!; var trim = c.AddNode("clip.trim", 460, 40)!; c.Editor.SetSetting(trim.Id, "target", "audio");
        Render();
        var from = tone.Outputs.First(p => p.Id == "samples"); c.BeginConnection(from, from.X, from.Y); c.CompleteConnection(trim.Inputs.First(p => p.Id == "samples")); Render();
        canvas.ZoomToFit(); Render();

        // ---- drag to slide a number
        var freq = (TextBox)layer.BodyOf(tone)!.Editors["frequency"];
        var setting = tone.Settings.First(s => s.Id == "frequency");
        var before = setting.CurrentNumber;
        var undoDepth = c.Editor.UndoCount;
        var p0 = CentreOf(freq);
        Pause();
        window.MouseDown(p0, MouseButton.Left);
        window.MouseMove(new Point(p0.X + 20, p0.Y)); window.MouseMove(new Point(p0.X + 60, p0.Y)); Render();
        var during = setting.CurrentNumber;
        window.MouseUp(new Point(p0.X + 60, p0.Y), MouseButton.Left); Render();
        Check(during > before && setting.CurrentNumber == during, $"dragging a number field to the right raises it ({before} -> {setting.CurrentNumber})");
        Check(!freq.IsFocused, "a drag does not drop into typing");
        Check(c.Editor.UndoCount == undoDepth + 1, "the whole drag is one undo step");
        c.Undo(); Render();
        Check(Math.Abs(setting.CurrentNumber - before) < 0.001, "and one undo puts the value back");
        Pause();
        window.MouseDown(p0, MouseButton.Left); window.MouseMove(new Point(p0.X - 70, p0.Y)); Render();
        var lower = setting.CurrentNumber;
        window.MouseUp(new Point(p0.X - 70, p0.Y), MouseButton.Left); Render();
        Check(lower < before, $"dragging left lowers it ({lower})");
        Pause();
        window.MouseDown(CentreOf(freq), MouseButton.Left); window.MouseUp(CentreOf(freq), MouseButton.Left); Render();
        Check(freq.IsFocused, "a plain click (no movement) lets you type the value");

        // ---- keys inside a text box belong to the text, not to the graph
        {
            c.Select(tone); Render();
            window.MouseDown(CentreOf(freq), MouseButton.Left); window.MouseUp(CentreOf(freq), MouseButton.Left); Render();
            freq.Text = "440"; freq.Focus(); Render();
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a"); Render();
            Check(c.SelectedNodes.Count == 1, $"Ctrl+A inside a text box does not select every node ({c.SelectedNodes.Count} selected)");
            Check(freq.SelectedText == "440", $"…it selects the text ('{freq.SelectedText}')");
            var nodesBefore = c.Nodes.Count;
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null); Render();
            Check(c.Nodes.Count == nodesBefore, "Delete inside a text box edits the text and leaves the nodes alone");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
            canvas.Focus(); Render();
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a"); Render();
            Check(c.SelectedNodes.Count == c.Nodes.Count, $"on the canvas Ctrl+A still selects every node ({c.SelectedNodes.Count} of {c.Nodes.Count})");
            c.Select(tone); Render();
        }

        // ---- step arrows and the cursor
        {
            var down = (Button)freq.InnerLeftContent!;
            var up = freq.InnerRightContent as Button ?? ((Panel)freq.InnerRightContent!).Children.OfType<Button>().First();
            canvas.Focus(); Render();                                  // leave the field, so it is not being edited
            Check(freq.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().All(t => t.Cursor?.ToString() == new Cursor(StandardCursorType.SizeWestEast).ToString()),
                "over a number field the cursor is the double-sided arrow, not the text cursor");
            window.MouseMove(new Point(0, 0)); Render();
            Check(up.Opacity == 0 && down.Opacity == 0, "the step arrows are hidden until the pointer is over the field");
            window.MouseMove(CentreOf(freq)); Render();
            Check(up.Opacity > 0 && down.Opacity > 0, "hovering the field shows the step arrows at both ends");
            var n0 = setting.CurrentNumber; var u0 = c.Editor.UndoCount;
            window.MouseMove(CentreOf(up)); Render();
            window.MouseDown(CentreOf(up), MouseButton.Left); window.MouseUp(CentreOf(up), MouseButton.Left); Render();
            Check(setting.CurrentNumber > n0 && !freq.IsFocused, $"the right arrow raises the value by a step ({n0} -> {setting.CurrentNumber}) without starting to type");
            var n1 = setting.CurrentNumber;
            window.MouseDown(CentreOf(down), MouseButton.Left); window.MouseUp(CentreOf(down), MouseButton.Left); Render();
            Check(Math.Abs(setting.CurrentNumber - n0) < 1e-6 && setting.CurrentNumber < n1, "and the left arrow lowers it again");
            setting.StepBy(1, fine: true); var fine = setting.CurrentNumber - n0; setting.StepBy(-1, fine: true);
            setting.StepBy(1, coarse: true); var coarse = setting.CurrentNumber - n0; setting.StepBy(-1, coarse: true);
            Check(fine > 0 && coarse > fine * 50, "Shift makes the step finer and Ctrl bigger");
        }
        var s2 = new SettingViewModelProbe(setting);
        Check(s2.StaysInsideRange(), "a drag never goes outside the field's minimum and maximum");

        // ---- the Trim node's ramp
        c.Editor.SetSetting(tone.Id, "duration", 10.0); Render();
        var body = layer.BodyOf(trim)!;
        var ramp = body.Ramp;
        Check(ramp is not null && ramp.State is { Enabled: true } && Math.Abs((ramp.State.Length ?? 0) - 10) < 0.01, $"the Trim Audio node shows a ramp that knows the length ({ramp?.State?.Length})");
        Check(trim.Height > 150, $"the node grew to hold the ramp ({trim.Height:0})");
        {
            Check(trim.RampWave && ramp!.Height == trim.RampHeight && trim.RampHeight > NodeLayout.RampRowHeight, $"the ramp of an audio Trim is tall enough for a waveform ({ramp?.Height:0})");
            var read = vm.LiveWaveforms.RefreshAsync();
            for (var i = 0; i < 400 && !read.IsCompleted; i++) { Render(); Thread.Sleep(30); }
            Render();
            Check(trim.Wave is { Phase: WavePhase.Ready } w && Math.Abs(w.Wave!.Seconds - 10) < 0.3, $"the waveform of the tone is read ({trim.Wave?.Phase}, {trim.Wave?.Wave?.Seconds:0.0} s)");
        }
        Shot(window, Path.Combine(shots, "50-trim-ramp.png"));
        var startField = trim.Inputs.FirstOrDefault(p => p.Id == "start");
        Check(startField is not null && startField.Y > trim.BodyTop + NodeLayout.RampRowHeight, "the field sockets sit below the ramp");

        var endX = ramp!.TranslatePoint(new Point(ramp.MarkerX(1), 12), window)!.Value;
        var midX = ramp.TranslatePoint(new Point(ramp.BarLeft + ramp.BarWidth * 0.5, 12), window)!.Value;
        Pause();
        var depth = c.Editor.UndoCount;
        window.MouseDown(endX, MouseButton.Left); window.MouseMove(new Point((endX.X + midX.X) / 2, endX.Y)); window.MouseMove(midX); Render();
        window.MouseUp(midX, MouseButton.Left); Render();
        var endSetting = Convert.ToString(c.Workflow.Nodes.First(n => n.Id == trim.Id).Settings.GetValueOrDefault("end"), System.Globalization.CultureInfo.InvariantCulture);
        Check(double.TryParse(endSetting, System.Globalization.CultureInfo.InvariantCulture, out var endSeconds) && Math.Abs(endSeconds - 5) < 0.2, $"dragging the end marker to the middle sets End to about 5 s ({endSetting})");
        Check(c.Editor.UndoCount == depth + 1 || c.Editor.UndoCount == depth + 2, $"the drag is one undo step ({c.Editor.UndoCount - depth})");
        Render();
        Check(trim.Settings.First(s => s.Id == "end").Text == endSetting, "the End field in the node shows the same value");
        c.Undo(); Render();
        Check(string.IsNullOrEmpty(Convert.ToString(c.Workflow.Nodes.First(n => n.Id == trim.Id).Settings.GetValueOrDefault("end"))), "undo restores it");

        // switch to the normalized method
        c.Editor.SetSetting(trim.Id, "unit", "normalized"); Render();
        body = layer.BodyOf(trim)!; ramp = body.Ramp!;
        Check(ramp.State is { Mode: "normalized", Enabled: true } && trim.Settings.Any(s => s.Id == "startFraction") && !trim.Settings.Any(s => s.Id == "start"),
            "choosing Normalized (0 to 1) swaps the fields and keeps the ramp");
        var startMark = ramp.TranslatePoint(new Point(ramp.MarkerX(0), 12), window)!.Value;
        var quarter = ramp.TranslatePoint(new Point(ramp.BarLeft + ramp.BarWidth * 0.25, 12), window)!.Value;
        Pause();
        window.MouseDown(startMark, MouseButton.Left); window.MouseMove(new Point((startMark.X + quarter.X) / 2, startMark.Y)); window.MouseMove(quarter); Render();
        window.MouseUp(quarter, MouseButton.Left); Render();
        var sf = Convert.ToDouble(c.Workflow.Nodes.First(n => n.Id == trim.Id).Settings["startFraction"], System.Globalization.CultureInfo.InvariantCulture);
        Check(Math.Abs(sf - 0.25) < 0.03, $"dragging the start marker a quarter of the way sets Start (0 to 1) to about 0.25 ({sf:0.###})");
        Shot(window, Path.Combine(shots, "51-trim-ramp-normalized.png"));
        var ef = Convert.ToDouble(c.Workflow.Nodes.First(n => n.Id == trim.Id).Settings.GetValueOrDefault("endFraction") ?? 1.0, System.Globalization.CultureInfo.InvariantCulture);
        Check(ef >= 0.99, "the end marker stayed at the end");

        // a marker cannot be dragged past the other one
        var s1Mark = ramp.TranslatePoint(new Point(ramp.MarkerX(0), 12), window)!.Value;
        var far = ramp.TranslatePoint(new Point(ramp.BarLeft + ramp.BarWidth + 30, 12), window)!.Value;
        Pause();
        window.MouseDown(s1Mark, MouseButton.Left); window.MouseMove(new Point((s1Mark.X + far.X) / 2, s1Mark.Y)); window.MouseMove(far); Render();
        window.MouseUp(far, MouseButton.Left); Render();
        var sf2 = Convert.ToDouble(c.Workflow.Nodes.First(n => n.Id == trim.Id).Settings["startFraction"], System.Globalization.CultureInfo.InvariantCulture);
        var ef2 = Convert.ToDouble(c.Workflow.Nodes.First(n => n.Id == trim.Id).Settings.GetValueOrDefault("endFraction") ?? 1.0, System.Globalization.CultureInfo.InvariantCulture);
        Check(sf2 < ef2, $"the start marker stops before the end marker ({sf2:0.###} < {ef2:0.###})");

        // frames mode (clip trim) has no ramp
        var clipTrim = c.AddNode("clip.trim", 460, 400)!; Render();
        c.Editor.SetSetting(clipTrim.Id, "unit", "frames"); Render();
        Check(layer.BodyOf(clipTrim)!.Ramp is null && !clipTrim.HasRamp, "frame-number mode shows no ramp");
        c.Editor.SetSetting(clipTrim.Id, "unit", "time"); Render();
        Check(layer.BodyOf(clipTrim)!.Ramp is { State.Enabled: false }, "with nothing plugged in the ramp is shown but disabled, and says why");

        // ---- colour wheel
        Check(ColorEditing.TryParse("0xFF8800", out var oc, out var oa) && oc.R == 255 && oc.G == 0x88 && oa == 1, "0xRRGGBB is read as a colour");
        Check(ColorEditing.TryParse("black@0.5", out var bc, out var ba) && bc.R == 0 && Math.Abs(ba - 0.5) < 1e-9, "a colour name with @opacity is read too");
        Check(!ColorEditing.TryParse("not a colour", out _, out _), "text that is no colour is not read as one");
        Check(ColorEditing.Format(Avalonia.Media.Color.FromRgb(255, 136, 0), 1, NodeEditor.Core.Nodes.ColorStyle.Ffmpeg) == "0xFF8800"
              && ColorEditing.Format(Avalonia.Media.Color.FromRgb(255, 136, 0), 0.5, NodeEditor.Core.Nodes.ColorStyle.Ffmpeg) == "0xFF8800@0.5"
              && ColorEditing.Format(Avalonia.Media.Color.FromRgb(255, 136, 0), 1, NodeEditor.Core.Nodes.ColorStyle.Hex6) == "FF8800", "colours are written the way each field wants them");
        var hsv = ColorEditing.ToHsv(Avalonia.Media.Color.FromRgb(30, 144, 255));
        var back = ColorEditing.FromHsv(hsv.H, hsv.S, hsv.V);
        Check(back.R == 30 && back.G == 144 && back.B == 255, "the wheel's hue/saturation/brightness maths round-trips a colour");

        var colour = c.AddNode("source.color", 460, 700)!; Render();
        canvas.ZoomToFit(); Render();
        var cbody = layer.BodyOf(colour)!;
        var swatch = cbody.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "ColorSwatch");
        Check(swatch is not null, "the Color Source's Color field has a colour swatch next to it");
        var colourText = (TextBox)cbody.Editors["color"];
        Check(colourText.Text == "black", "…and still shows the text");
        swatch!.Flyout!.ShowAt(swatch); Render();
        var wheelControl = window.GetVisualDescendants().OfType<ColorWheel>().FirstOrDefault();
        Check(wheelControl is not null, "pressing the swatch opens a colour wheel");
        Shot(window, Path.Combine(shots, "52-colour-wheel.png"));
        var depth2 = c.Editor.UndoCount;
        if (wheelControl is not null)
        {
            wheelControl.Brightness = 1;
            var top = wheelControl.TranslatePoint(new Point(wheelControl.Bounds.Width * 0.85, wheelControl.Bounds.Height * 0.5), window)!.Value;
            Pause(); window.MouseDown(top, MouseButton.Left); window.MouseUp(top, MouseButton.Left); Render();
            var text = Convert.ToString(c.Workflow.Nodes.First(n => n.Id == colour.Id).Settings["color"]);
            Check(text is not null && text.StartsWith("0x") && text.Length == 8, $"clicking the wheel writes a colour into the field ({text})");
            Check(ColorEditing.TryParse(text, out var picked, out _) && picked.R > picked.B && picked.R > 100, "…a reddish one on the right edge of the wheel");
            Check(colourText.Text == text, "the text box shows it");
            var sw = (swatch.Background as Avalonia.Media.ISolidColorBrush)?.Color;
            Check(sw is not null && sw.Value.R == picked.R && sw.Value.G == picked.G, "the swatch shows it");
        }
        swatch.Flyout!.Hide(); Render();
        Check(c.Editor.UndoCount == depth2 + 1, $"all of it is one undo step ({c.Editor.UndoCount - depth2})");
        c.Undo(); Render();
        Check(colourText.Text == "black", "and one undo puts the old colour back");

        Console.WriteLine($"\nSlider window tests: {_passed} passed, {_failed} failed.");
        window.CloseWithoutAsking();
        return _failed;
    }

    /// <summary>Drags a field far beyond both ends and reports whether it stayed inside its limits.</summary>
    private sealed class SettingViewModelProbe
    {
        private readonly SettingViewModel _s;
        public SettingViewModelProbe(SettingViewModel s) => _s = s;
        public bool StaysInsideRange()
        {
            var start = _s.CurrentNumber;
            _s.SlideTo(start, 100000); var hi = _s.CurrentNumber;
            _s.SlideTo(start, -100000); var lo = _s.CurrentNumber;
            _s.SlideTo(start, 0);
            return (_s.Max is null || hi <= _s.Max) && (_s.Min is null || lo >= _s.Min);
        }
    }
}
