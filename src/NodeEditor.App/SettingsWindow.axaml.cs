using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NodeEditor.Presentation;

namespace NodeEditor.App;

public sealed partial class SettingsWindow : Window
{
    public SettingsWindow() => InitializeComponent();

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
