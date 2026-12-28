using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NodeEditor.Core.Graph;
using NodeEditor.Presentation;

namespace NodeEditor.App.Tests;

/// <summary>The Filter nodes in the editor: the dropdown swaps the settings, only the chosen filter's sockets exist, the node stays a sensible size.</summary>
internal static class FilterNodeWindowTests
{
    private static int _failed, _passed;
    private static void Check(bool ok, string what)
    {
        if (ok) { _passed++; Console.WriteLine($"  PASS  {what}"); } else { _failed++; Console.WriteLine($"  FAIL  {what}"); }
    }
    private static void Render() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }

    public static int RunAll(string shots)
    {
        var window = new MainWindow { Width = 1500, Height = 900 };
        window.Show(); Render();
        var vm = (MainViewModel)window.DataContext!;
        var canvas = window.GetVisualDescendants().OfType<NodeCanvas>().First();
        var layer = window.GetVisualDescendants().OfType<NodeControlsLayer>().First();
        var c = vm.Canvas;
        Console.WriteLine("Filter nodes");
        c.Mode = WorkflowMode.Local; Render();

        var color = c.AddNode("video.fx.color", 100, 60)!;
        var eq = c.AddNode("audio.fx.eq", 700, 60)!;
        var key = c.AddNode("video.fx.key", 1100, 60)!;
        Render();
        Check(color.Definition!.DisplayName == "Color & Tone Filter" && eq.Definition!.DisplayName == "Equalizer & Filter", "the nodes show their family names");

        var body = layer.BodyOf(color)!;
        Check(body.Editors.ContainsKey("filter"), "there is a Filter dropdown");
        Check(body.Editors.ContainsKey("curves.master") && !body.Editors.ContainsKey("colorlevels.rimin"), "the first filter (Curves) shows only the Curves settings");
        Check(color.Inputs.Any(p => p.Id == "curves.master") && !color.Inputs.Any(p => p.Id == "colorlevels.rimin"), "…and only Curves has value sockets");

        c.Editor.SetSetting(color.Id, "filter", "colorlevels"); Render();
        body = layer.BodyOf(color)!;
        Check(body.Editors.ContainsKey("colorlevels.rimin") && !body.Editors.ContainsKey("curves.master"), "choosing Levels swaps the settings");
        Check(color.Inputs.Any(p => p.Id == "colorlevels.rimin") && !color.Inputs.Any(p => p.Id == "curves.master"), "…and swaps the sockets");

        c.Editor.SetSetting(eq.Id, "filter", "equalizer"); Render();
        body = layer.BodyOf(eq)!;
        Check(body.Editors.ContainsKey("equalizer.frequency") && body.Editors.ContainsKey("equalizer.gain"), "the equalizer shows Frequency and Gain");
        Check(layer.BodyOf(eq)!.Bounds.Height < 600 && layer.BodyOf(color)!.Bounds.Height < 700, $"the nodes stay a sensible height ({layer.BodyOf(eq)!.Bounds.Height:0}, {layer.BodyOf(color)!.Bounds.Height:0})");

        c.Editor.SetSetting(key.Id, "filter", "chromakey"); Render();
        Check(layer.BodyOf(key)!.Editors.ContainsKey("chromakey.similarity"), "the key node shows its Similarity");

        // the choice entries carry their explanation
        var def = color.Definition!;
        var choice = def.Settings.First(s => s.Id == "filter").Choices!.First(x => x.Value == "curves");
        Check(choice.Detail is not null && choice.Help!.Length > 20, "each dropdown entry has full documentation");

        // the inspector explains whichever entry is selected
        c.Editor.SetSetting(color.Id, "filter", "colorlevels"); Render();
        var filterVm = color.Settings.First(s => s.Id == "filter");
        Check(filterVm.HasChoiceHelp && filterVm.HasChoiceDetail, "the inspector shows an explanation for the selected filter");
        var doc = filterVm.ChoiceDoc;
        Check(doc is { What.Length: > 30 } && doc.Technical!.FfmpegOptions.Any(o => o.Contains("colorlevels")), "…with what it does and the FFmpeg filter it maps to");
        c.Editor.SetSetting(color.Id, "filter", "curves"); filterVm.RefreshValue();
        Check(filterVm.ChoiceHelp != doc!.Quick, "…and it changes when another filter is chosen");

        canvas.ZoomToFit(); Render();
        window.CaptureRenderedFrame()?.Save(System.IO.Path.Combine(shots, "74-filter-nodes.png"));
        Console.WriteLine($"Passed: {_passed}  Failed: {_failed}");
        return _failed;
    }
}
