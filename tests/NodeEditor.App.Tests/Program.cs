using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using NodeEditor.App;

namespace NodeEditor.App.Tests;

internal static class Program
{
    public static int Main(string[] args)
    {
        var shots = args.FirstOrDefault(a => !a.StartsWith("--")) ?? Path.Combine(Path.GetTempPath(), "nodeeditor-shots");
        Directory.CreateDirectory(shots);

        AppBuilder.Configure<NodeEditor.App.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();

        Environment.SetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA", Path.Combine(Path.GetTempPath(), "ffne-test-" + Guid.NewGuid().ToString("N")));
        var failures = 0;
        var only = args.FirstOrDefault(a => a.StartsWith("--only="))?["--only=".Length..];
        bool Wanted(string name) => only is null || name.Contains(only, StringComparison.OrdinalIgnoreCase);
        if (Wanted("window")) Dispatcher.UIThread.Invoke(() => failures = WindowTests.RunAll(shots));
        if (Wanted("PreviewWindowTests")) Dispatcher.UIThread.Invoke(() => failures += PreviewWindowTests.RunAll(shots));
        if (Wanted("PanelWindowTests")) Dispatcher.UIThread.Invoke(() => failures += PanelWindowTests.RunAll(shots));
        if (Wanted("FilterNodeWindowTests")) Dispatcher.UIThread.Invoke(() => failures += FilterNodeWindowTests.RunAll(shots));
        if (Wanted("GraphUxWindowTests")) Dispatcher.UIThread.Invoke(() => failures += GraphUxWindowTests.RunAll(shots));
        if (Wanted("RunWindowTests")) Dispatcher.UIThread.Invoke(() => failures += RunWindowTests.RunAll(shots));
        if (Wanted("NodeBodyWindowTests")) Dispatcher.UIThread.Invoke(() => failures += NodeBodyWindowTests.RunAll(shots));
        if (Wanted("Phase3WindowTests")) Dispatcher.UIThread.Invoke(() => failures += Phase3WindowTests.RunAll(shots));
        if (Wanted("WranglerWindowTests")) Dispatcher.UIThread.Invoke(() => failures += WranglerWindowTests.RunAll(shots));
        if (Wanted("PlacementWindowTests")) Dispatcher.UIThread.Invoke(() => failures += PlacementWindowTests.RunAll(shots));
        if (Wanted("TrimSocketWindowTests")) Dispatcher.UIThread.Invoke(() => failures += TrimSocketWindowTests.RunAll(shots));
        if (Wanted("NoodleWindowTests")) Dispatcher.UIThread.Invoke(() => failures += NoodleWindowTests.RunAll(shots));
        if (Wanted("RollerWindowTests")) Dispatcher.UIThread.Invoke(() => failures += RollerWindowTests.RunAll(shots));
        if (Wanted("SliderWindowTests")) Dispatcher.UIThread.Invoke(() => failures += SliderWindowTests.RunAll(shots));
        if (Wanted("RegionWindowTests")) Dispatcher.UIThread.Invoke(() => failures += RegionWindowTests.RunAll(shots));
        if (Wanted("GraphWindowTests")) Dispatcher.UIThread.Invoke(() => failures += GraphWindowTests.RunAll(shots));
        return failures == 0 ? 0 : 1;
    }
}
