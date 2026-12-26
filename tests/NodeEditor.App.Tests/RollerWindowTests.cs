using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Graph;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>The roller time picker of Make Time Code, the new socket palette on screen, and the Inspect nodes.</summary>
internal static class RollerWindowTests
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

    private static bool Until(Func<bool> condition, int timeoutMs = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs) { Render(); if (condition()) return true; Thread.Sleep(16); }
        return condition();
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

        Console.WriteLine("Make Time Code: roller picker");
        c.Mode = WorkflowMode.Local; Render();
        var make = c.AddNode("util.make_time", 80, 60)!;
        var inspectTime = c.AddNode("analysis.inspect_time", 520, 60)!;
        var inspectNumber = c.AddNode("analysis.inspect_number", 520, 330)!;
        var math = c.AddNode("util.math", 80, 460)!;
        Render();
        c.BeginConnection(make.Outputs.First(p => p.Id == "time"), 0, 0); c.CompleteConnection(inspectTime.Inputs.First(p => p.Id == "value")); Render();
        canvas.ZoomToFit(); Render();

        var body = layer.BodyOf(make)!;
        var roller = body.Roller;
        Check(roller is not null, "Make Time Code shows the roller picker inside the node");
        Check(make.Definition!.DisplayName == "Make Time Code", "the node is called Make Time Code");
        Check(make.Height > NodeLayout.RollerRowHeight, $"the node is tall enough for it ({make.Height:0} px)");
        if (roller is null) { Console.WriteLine($"Roller window tests: {_passed} passed, {_failed} failed."); return _failed; }
        Check(roller.Field.Text == "00:00:00.000", "the timestamp field starts at 00:00:00.000");
        var wheels = new[] { roller.Hours, roller.Minutes, roller.SecondsWheel, roller.Milliseconds };
        Check(wheels.All(w => w.Bounds.Height > 80), "four slim rollers (hours, minutes, seconds, milliseconds)");
        Check(wheels.Select(w => w.Bounds.Width).Max() < 70, $"…each one slim ({wheels[0].Bounds.Width:0} px wide)");

        // ---- from the settings to the picker
        c.Editor.SetSetting(make.Id, "minutes", 1.0); c.Editor.SetSetting(make.Id, "seconds", 30.0); c.Editor.SetSetting(make.Id, "milliseconds", 500.0); Render();
        Check(Until(() => roller.Field.Text == "00:01:30.500"), $"values set elsewhere show in the field ({roller.Field.Text})");
        Check(Until(() => roller.Minutes.Value == 1 && roller.SecondsWheel.Value == 30 && roller.Milliseconds.Value == 500 && !roller.Minutes.Physics.IsDragging), "…and the rollers turn to them by themselves");
        Check(Until(() => roller.Minutes.Physics.IsSettled && roller.SecondsWheel.Physics.IsSettled && roller.Milliseconds.Physics.IsSettled), "…and come to rest exactly in line");

        // ---- dragging a roller turns it, the field follows, and the node takes the decided time
        var undo = c.Editor.UndoCount;
        var scale = (roller.Minutes.TranslatePoint(new Point(0, roller.Minutes.Bounds.Height), window)!.Value.Y - roller.Minutes.TranslatePoint(new Point(0, 0), window)!.Value.Y) / roller.Minutes.Bounds.Height;     // the canvas may be zoomed
        var p0 = CentreOf(roller.Minutes);
        window.MouseDown(p0, MouseButton.Left);
        for (var i = 1; i <= 6; i++) { window.MouseMove(new Point(p0.X, p0.Y - 11 * i * scale)); Thread.Sleep(30); Render(); }   // 66 px up: three values on
        Check(roller.Minutes.Physics.IsDragging && Math.Abs(roller.Minutes.Physics.Position - 4) < 0.2, $"the roller follows the pointer ({roller.Minutes.Physics.Position:0.00})");
        Check(roller.Field.Text.StartsWith("00:04:30"), $"…and the field follows it while it turns ({roller.Field.Text})");
        Check(c.Workflow.FindNode(make.Id)!.Settings["minutes"] is double d0 && d0 == 1, "…while the node itself still holds the old time until the roller is let go");
        Thread.Sleep(220);
        window.MouseUp(new Point(p0.X, p0.Y - 66 * scale), MouseButton.Left);
        Check(Until(() => roller.Minutes.Physics.IsSettled && Convert.ToDouble(c.Workflow.FindNode(make.Id)!.Settings["minutes"]) == 4), "let go slowly it settles on the value and the node takes it");
        Check(roller.Field.Text == "00:04:30.500", $"the field reads {roller.Field.Text}");
        Check(c.Editor.UndoCount == undo + 1, "the whole turn is one undo step");
        c.Undo(); Render();
        Check(Until(() => roller.Field.Text == "00:01:30.500"), "and undo puts the time back, field and rollers");

        // ---- a flick keeps turning on its own, each roller with its own momentum
        Check(Until(() => wheels.All(w => w.Physics.IsSettled)), "all four rollers are at rest before the flick");
        var minutesBefore = roller.Minutes.Value;
        var secondsPos = roller.SecondsWheel.Physics.Position;
        window.MouseMove(new Point(5, 5)); Render();          // the pointer leaves: a tooltip left over from the last roller must not sit in the way
        var ps = CentreOf(roller.SecondsWheel);
        window.MouseDown(ps, MouseButton.Left);
        for (var i = 1; i <= 4; i++) { window.MouseMove(new Point(ps.X, ps.Y - 14 * i * scale)); Thread.Sleep(8); }
        window.MouseUp(new Point(ps.X, ps.Y - 56 * scale), MouseButton.Left);
        var atRelease = roller.SecondsWheel.Physics.Position;
        Check(roller.SecondsWheel.Physics.Velocity > 20, $"a quick flick leaves speed in the roller ({roller.SecondsWheel.Physics.Velocity:0} values/s)");
        Thread.Sleep(150); Render();
        Check(roller.SecondsWheel.Physics.Position > atRelease + 1, "after letting go it carries on turning");
        Check(roller.Minutes.Value == minutesBefore && roller.Minutes.Physics.IsSettled && roller.Milliseconds.Physics.IsSettled, "…while the other rollers stay where they are");
        var v1 = roller.SecondsWheel.Physics.Velocity;
        Thread.Sleep(200); Render();
        Check(Math.Abs(roller.SecondsWheel.Physics.Velocity) < Math.Abs(v1) || roller.SecondsWheel.Physics.IsSettled, "…and friction slows it down");
        Check(Until(() => roller.SecondsWheel.Physics.IsSettled), "it comes to rest");
        Check(roller.SecondsWheel.Physics.Position > secondsPos + 6, $"…well past where it was let go ({secondsPos:0} -> {roller.SecondsWheel.Physics.Position:0})");
        Check(Until(() => Convert.ToDouble(c.Workflow.FindNode(make.Id)!.Settings["seconds"]) == roller.SecondsWheel.Value), $"…and the node takes the value it stopped on ({roller.SecondsWheel.Value})");
        Shot(window, Path.Combine(shots, "70-roller-picker.png"));
        window.MouseMove(new Point(5, 5)); c.Select(make); Render(); canvas.ZoomToFit(selectionOnly: true); Render();
        for (var i = 0; i < 6 && canvas.Scale > 1.7; i++) { canvas.ZoomAt(new Point(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2), -1); Render(); }
        Shot(window, Path.Combine(shots, "70b-roller-closeup.png"));
        canvas.ZoomToFit(); Render();

        // ---- typing and pasting
        c.Editor.SetSetting(make.Id, "minutes", 1.0); c.Editor.SetSetting(make.Id, "seconds", 30.0); Render();
        Until(() => roller.Field.Text == "00:01:30.500");
        roller.Field.Focus(); Render();
        roller.Field.Text = "00:02:15.250";          // typing and pasting both arrive as a text change
        Check(Until(() => roller.Minutes.Value == 2 && roller.SecondsWheel.Value == 15 && roller.Milliseconds.Value == 250), "typing a time spins the rollers to it");
        Check(Convert.ToDouble(c.Workflow.FindNode(make.Id)!.Settings["minutes"]) == 1, "…and the node waits until Enter");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Render();
        Check(Until(() => Convert.ToDouble(c.Workflow.FindNode(make.Id)!.Settings["minutes"]) == 2 && Convert.ToDouble(c.Workflow.FindNode(make.Id)!.Settings["seconds"]) == 15
                          && Convert.ToDouble(c.Workflow.FindNode(make.Id)!.Settings["milliseconds"]) == 250), "Enter keeps it: the node now holds 2 min 15 s 250 ms");
        roller.Field.Focus(); roller.Field.Text = "not a time"; Render();
        Check(roller.Field.BorderBrush is not null, "text that is not a time is marked");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Render();
        Check(Until(() => roller.Field.Text == "00:02:15.250"), "Escape puts the last good time back");
        roller.Field.Focus(); roller.Field.Text = "90"; Render();
        Check(Until(() => roller.Minutes.Value == 1 && roller.SecondsWheel.Value == 30 && roller.Milliseconds.Value == 0), "plain seconds are read too (90 = 00:01:30.000)");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Render();
        // frames, with a frame rate
        c.Editor.SetSetting(make.Id, "fps", 25.0); Render();
        roller.Field.Focus(); roller.Field.Text = "00:00:01:12"; Render();
        Check(Until(() => roller.SecondsWheel.Value == 1 && roller.Milliseconds.Value == 480), "with a frame rate, HH:MM:SS:FF is read too (1 s 12 frames at 25 fps = 1.48 s)");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Render();
        Check(Until(() => Convert.ToDouble(c.Workflow.FindNode(make.Id)!.Settings["milliseconds"]) == 480 && Convert.ToDouble(c.Workflow.FindNode(make.Id)!.Settings["frames"]) == 0), "…and written back as seconds and milliseconds");

        // ---- the picker edits the same value the sockets and the panel use
        var settingVm = make.Settings.First(s => s.Id == "minutes");
        c.Editor.SetSetting(make.Id, "minutes", 7.0); Render();
        Until(() => roller.Minutes.Value == 7, 3000);
        Check(Until(() => roller.Minutes.Value == 7), "a change made in the panel (or by undo) turns the rollers");
        c.Editor.SetSetting(make.Id, "minutes", 0.0); Render();

        // ---- a connected socket decides: the picker is held still
        var plus = c.AddNode("util.math", 80, 700)!; Render();
        c.Editor.SetSetting(make.Id, "format", "milliseconds");
        var resultPort = plus.Outputs.First(p => p.Id == "result");
        c.BeginConnection(resultPort, resultPort.X, resultPort.Y); c.CompleteConnection(make.Inputs.First(p => p.Id == "hours")); Render();
        Check(Until(() => !body.Roller!.IsHitTestVisible), "while a socket feeds a part of the time, the rollers are held still");
        c.Undo(); Render();
        Check(Until(() => body.Roller!.IsHitTestVisible), "…and turn again once it is disconnected");

        // ---- inspect nodes, live
        Check(Until(() => inspectTime.Analysis is { Phase: AnalysisPhase.Ready } a && a.Lines[0].StartsWith("Seconds:")), $"Inspect Time shows the time at once ({inspectTime.Analysis?.Lines.FirstOrDefault()})");
        c.Editor.SetSetting(make.Id, "minutes", 3.0); c.Editor.SetSetting(make.Id, "seconds", 0.0); c.Editor.SetSetting(make.Id, "milliseconds", 0.0); Render();
        Check(Until(() => inspectTime.Analysis!.Lines[0] == "Seconds: 180"), "…and follows a change straight away, with no Run");
        Check(inspectTime.HasResult && inspectTime.ResultHeight > 60, "the result box is part of the node");
        c.BeginConnection(make.Outputs.First(p => p.Id == "time"), 0, 0); c.CompleteConnection(inspectNumber.Inputs.First(p => p.Id == "value")); Render();
        Check(Until(() => inspectNumber.Analysis?.Lines.FirstOrDefault() == "Value: 180"), "Inspect Number shows a Time as seconds");
        c.Undo(); c.Undo(); Render();
        canvas.ZoomToFit(); Render();
        Shot(window, Path.Combine(shots, "71-inspect-nodes.png"));

        Console.WriteLine($"Roller window tests: {_passed} passed, {_failed} failed.");
        return _failed;
    }
}
