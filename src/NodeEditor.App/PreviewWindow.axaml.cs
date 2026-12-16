using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using NodeEditor.Presentation.Playback;

namespace NodeEditor.App;

/// <summary>A larger or full-screen view of the preview, with the same transport controls.</summary>
public sealed partial class PreviewWindow : Window
{
    private readonly PreviewViewModel _vm;
    private bool _dragging;

    public PreviewWindow() => throw new InvalidOperationException("Use the constructor that takes the preview.");

    public PreviewWindow(PreviewViewModel vm, bool fullScreen)
    {
        Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
        _vm = vm;
        DataContext = vm;
        var video = this.FindControl<VideoView>("Video")!;
        video.Attach(vm);
        video.DoubleClicked += () => WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
        video.Clicked += () => _ = vm.TogglePlayAsync();
        if (fullScreen) WindowState = WindowState.FullScreen;

        var seek = this.FindControl<Slider>("Seek")!;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PreviewViewModel.PositionFraction) && !_dragging)
                Dispatcher.UIThread.Post(() => seek.Value = vm.PositionFraction);
        };
        seek.AddHandler(PointerPressedEvent, (_, _) => _dragging = true, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        seek.AddHandler(PointerReleasedEvent, async (_, _) => { _dragging = false; await vm.SeekFractionAsync(seek.Value); }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Opened += async (_, _) => { if (vm.HasMedia) await vm.SeekAsync(vm.Position); };   // shows the current picture right away
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Escape: Close(); e.Handled = true; break;
            case Key.Space: _ = _vm.TogglePlayAsync(); e.Handled = true; break;
            case Key.Left: _ = _vm.StepAsync(-1); e.Handled = true; break;
            case Key.Right: _ = _vm.StepAsync(1); e.Handled = true; break;
            case Key.F11: WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen; e.Handled = true; break;
        }
    }
}
