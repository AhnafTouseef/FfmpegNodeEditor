using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Graph;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>Noodle shapes at tight positions, and reroute points that act as moved-out sockets (screenshot for the eye).</summary>
internal static class NoodleWindowTests
{
    private static int _failed, _passed;
    private static void Check(bool ok, string what) { if (ok) { _passed++; Console.WriteLine($"  PASS  {what}"); } else { _failed++; Console.WriteLine($"  FAIL  {what}"); } }
    private static void Render() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }

    public static int RunAll(string shots)
    {
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show(); Render();
        var vm = (MainViewModel)window.DataContext!;
        var canvas = window.GetVisualDescendants().OfType<NodeCanvas>().First();
        var c = vm.Canvas;
        Console.WriteLine("Noodle shapes");
        c.Mode = WorkflowMode.Local; Render();

        void Link(NodeViewModel a, string pa, NodeViewModel b, string pb)
        { var from = a.Outputs.First(p => p.Id == pa); c.BeginConnection(from, from.X, from.Y); c.CompleteConnection(b.Inputs.First(p => p.Id == pb)); Render(); }

        // tight: targets just to the right, directly below, and slightly behind
        var src = c.AddNode("source.tone", 0, 0)!;
        var t1 = c.AddNode("clip.trim", 300, 20)!; var t2 = c.AddNode("clip.trim", 270, 260)!; var t3 = c.AddNode("clip.trim", 120, 500)!;
        c.Editor.SetSetting(t1.Id, "target", "audio"); c.Editor.SetSetting(t2.Id, "target", "audio"); c.Editor.SetSetting(t3.Id, "target", "audio"); Render();
        Link(src, "samples", t1, "samples"); Link(src, "samples", t2, "samples"); Link(src, "samples", t3, "samples");
        foreach (var line in c.Connections)
        {
            var s = line.Segments[0];
            double lo = double.MaxValue, hi = double.MinValue;
            for (var i = 0; i <= 100; i++) { var px = s.At(i / 100.0).X; lo = Math.Min(lo, px); hi = Math.Max(hi, px); }
            var forward = s.X2 >= s.X1;
            Check(forward ? lo >= s.X1 - 0.01 && hi <= s.X2 + 0.01 : hi - s.X1 <= 160.01 && s.X2 - lo <= 160.01, $"a tight noodle stays tidy (x {lo:0}..{hi:0} between {s.X1:0} and {s.X2:0})");
        }

        // a shared reroute point: one noodle to it, then spreading out
        var src2 = c.AddNode("source.tone", 0, 800)!;
        var u1 = c.AddNode("clip.trim", 700, 600)!; var u2 = c.AddNode("clip.trim", 700, 1000)!; var u3 = c.AddNode("clip.trim", 700, 1400)!;
        foreach (var u in new[] { u1, u2, u3 }) c.Editor.SetSetting(u.Id, "target", "audio");
        Render();
        Link(src2, "samples", u1, "samples"); Link(src2, "samples", u2, "samples"); Link(src2, "samples", u3, "samples");
        var ox = src2.Outputs.First(p => p.Id == "samples").X + 120;
        c.AddReroutesAlong(ox, -3000, ox, 3000); Render();
        var lines = c.Connections.Where(l => l.From?.Owner == src2).ToList();
        Check(lines.Count == 3 && lines.All(l => l.Segments.Count == 2), $"the stroke made one reroute point on the {lines.Count} noodles");
        Check(lines.All(l => l.Segments[0].Equals(lines[0].Segments[0])), "all noodles from the socket run as one up to the reroute point");
        Check(lines.Select(l => l.Segments[1]).Distinct().Count() == lines.Count, "…and leave it separately, like from an output socket");
        canvas.ZoomToFit(); Render();
        window.CaptureRenderedFrame()?.Save(Path.Combine(shots, "73-noodles-reroute.png"));
        Console.WriteLine($"Noodle window tests: {_passed} passed, {_failed} failed.");
        return _failed;
    }
}
