using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Graph;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>The Trim ramp follows values that arrive through sockets, and the plain Value node that feeds them.</summary>
internal static class TrimSocketWindowTests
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
        Console.WriteLine("Trim ramp follows sockets, Value node");
        c.Mode = WorkflowMode.Local; Render();

        var tone = c.AddNode("source.tone", 0, 40)!; var trim = c.AddNode("clip.trim", 560, 40)!;
        c.Editor.SetSetting(trim.Id, "target", "audio"); c.Editor.SetSetting(tone.Id, "duration", 10.0); Render();
        var from = tone.Outputs.First(p => p.Id == "samples"); c.BeginConnection(from, from.X, from.Y); c.CompleteConnection(trim.Inputs.First(p => p.Id == "samples")); Render();
        var value = c.AddNode("util.number", 200, 400)!; var make = c.AddNode("util.make_time", 200, 560)!; Render();
        Check(value.Definition!.DisplayName == "Value" && value.Outputs.Any(p => p.Id == "value"), "there is a Value node with a Number output");
        canvas.ZoomToFit(); Render();

        // ---- time mode: Start comes from a Make Time Code node
        c.Editor.SetSetting(make.Id, "seconds", 2.0); Render();
        var ramp = layer.BodyOf(trim)!.Ramp!;
        Check(ramp.State is { Enabled: true, StartLocked: false } s0 && Math.Abs(s0.Start) < 1e-6, "typed values: start marker at 0 and free");
        c.BeginConnection(make.Outputs.First(p => p.Id == "time"), 0, 0); c.CompleteConnection(trim.Inputs.First(p => p.Id == "start")); Render();
        ramp = layer.BodyOf(trim)!.Ramp!;
        Check(ramp.State is { StartLocked: true, EndLocked: false } s1 && Math.Abs(s1.Start - 0.2) < 0.005, $"a time arriving by socket moves the start marker to 2 s of 10 ({ramp.State?.Start:0.###})");
        c.Editor.SetSetting(make.Id, "seconds", 5.0); Render();
        ramp = layer.BodyOf(trim)!.Ramp!;
        Check(ramp.State is { } s2 && Math.Abs(s2.Start - 0.5) < 0.005, $"…and follows when that value changes ({ramp.State?.Start:0.###})");
        Check(ramp.State!.StartText.StartsWith("0:05"), $"the label under the bar shows it ({ramp.State.StartText})");

        // dragging the end marker still works and never writes over the socket-fed start
        var startBefore = c.Workflow.Nodes.First(n => n.Id == trim.Id).Settings.GetValueOrDefault("start");
        var endPt = ramp.TranslatePoint(new Point(ramp.MarkerX(1), 12), window)!.Value;
        var toPt = ramp.TranslatePoint(new Point(ramp.BarLeft + ramp.BarWidth * 0.8, 12), window)!.Value;
        Thread.Sleep(550);
        window.MouseDown(endPt, MouseButton.Left); window.MouseMove(new Point((endPt.X + toPt.X) / 2, endPt.Y)); window.MouseMove(toPt); Render();
        window.MouseUp(toPt, MouseButton.Left); Render();
        var endSetting = Convert.ToString(c.Workflow.Nodes.First(n => n.Id == trim.Id).Settings.GetValueOrDefault("end"), System.Globalization.CultureInfo.InvariantCulture);
        Check(double.TryParse(endSetting, System.Globalization.CultureInfo.InvariantCulture, out var es) && Math.Abs(es - 8) < 0.3, $"the free end marker can still be dragged ({endSetting})");
        Check(Equals(c.Workflow.Nodes.First(n => n.Id == trim.Id).Settings.GetValueOrDefault("start"), startBefore), "…and the start fed by the socket is left alone");

        // a press near the locked start marker cannot move it
        var startPt = ramp.TranslatePoint(new Point(ramp.MarkerX(0), 12), window)!.Value;
        var elsewhere = ramp.TranslatePoint(new Point(ramp.BarLeft + ramp.BarWidth * 0.1, 12), window)!.Value;
        Thread.Sleep(550);
        window.MouseDown(startPt, MouseButton.Left); window.MouseMove(elsewhere); window.MouseUp(elsewhere, MouseButton.Left); Render();
        ramp = layer.BodyOf(trim)!.Ramp!;
        Check(ramp.State is { } s3 && Math.Abs(s3.Start - 0.5) < 0.005, "dragging the locked start marker does nothing");

        // both sockets: nothing can be dragged
        var make2 = c.AddNode("util.make_time", 200, 700)!; c.Editor.SetSetting(make2.Id, "seconds", 9.0); Render();
        c.BeginConnection(make2.Outputs.First(p => p.Id == "time"), 0, 0); c.CompleteConnection(trim.Inputs.First(p => p.Id == "end")); Render();
        ramp = layer.BodyOf(trim)!.Ramp!;
        Check(ramp.State is { StartLocked: true, EndLocked: true, CanDrag: false } s4 && Math.Abs(s4.End - 0.9) < 0.005, "with both fed by sockets the markers show them and nothing can be dragged");

        // ---- normalized mode: Value nodes drive the fractions
        c.Editor.SetSetting(trim.Id, "unit", "normalized"); Render();
        c.Editor.SetSetting(value.Id, "value", 0.25); Render();
        c.BeginConnection(value.Outputs.First(p => p.Id == "value"), 0, 0); c.CompleteConnection(trim.Inputs.First(p => p.Id == "startFraction")); Render();
        ramp = layer.BodyOf(trim)!.Ramp!;
        Check(ramp.State is { Mode: "normalized", StartLocked: true } n1 && Math.Abs(n1.Start - 0.25) < 1e-6, $"a Value node moves the normalized start marker ({ramp.State?.Start:0.###})");
        c.Editor.SetSetting(value.Id, "value", 0.6); Render();
        ramp = layer.BodyOf(trim)!.Ramp!;
        Check(Math.Abs(ramp.State!.Start - 0.6) < 1e-6, "…and follows a new value");
        Shot(window, Path.Combine(shots, "72-trim-ramp-sockets.png"));
        c.Undo(); c.Undo(); Render();               // the value change, then the connection
        Check(layer.BodyOf(trim)!.Ramp!.State is { StartLocked: false }, "disconnecting frees the marker again");

        Console.WriteLine($"Trim socket window tests: {_passed} passed, {_failed} failed.");
        return _failed;
    }
}
