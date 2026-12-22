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
        Dispatcher.UIThread.Invoke(() => failures = WindowTests.RunAll(shots));
        Dispatcher.UIThread.Invoke(() => failures += PreviewWindowTests.RunAll(shots));
        Dispatcher.UIThread.Invoke(() => failures += GraphUxWindowTests.RunAll(shots));
        Dispatcher.UIThread.Invoke(() => failures += RunWindowTests.RunAll(shots));
        Dispatcher.UIThread.Invoke(() => failures += NodeBodyWindowTests.RunAll(shots));
        Dispatcher.UIThread.Invoke(() => failures += Phase3WindowTests.RunAll(shots));
        Dispatcher.UIThread.Invoke(() => failures += WranglerWindowTests.RunAll(shots));
        Dispatcher.UIThread.Invoke(() => failures += PlacementWindowTests.RunAll(shots));
        return failures == 0 ? 0 : 1;
    }
}
