using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NodeEditor.Presentation;

namespace NodeEditor.App;

public sealed partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        Opened += (_, _) => FitToScreen();
    }

    /// <summary>Never taller or wider than the screen it is on; the content scrolls instead.</summary>
    private void FitToScreen()
    {
        if (Screens.ScreenFromWindow(this) is not { } screen) return;
        var area = screen.WorkingArea; var scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
        MaxHeight = Math.Max(MinHeight, area.Height / scale - 40);
        MaxWidth = Math.Max(MinWidth, area.Width / scale - 40);
        if (Height > MaxHeight) Height = MaxHeight;
        if (Width > MaxWidth) Width = MaxWidth;
        Position = new Avalonia.PixelPoint(Math.Max(area.X, Position.X), Math.Max(area.Y, Position.Y));
    }

    public SettingsWindow(SettingsViewModel vm) : this() => DataContext = vm;

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose the ffmpeg program", AllowMultiple = false });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path && DataContext is SettingsViewModel vm)
        {
            vm.FfmpegPath = path;
            await vm.ApplyAsync();
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
