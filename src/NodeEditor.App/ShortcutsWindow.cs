using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>The shortcut cheat sheet (F1).</summary>
public sealed class ShortcutsWindow : Window
{
    public ShortcutsWindow()
    {
        Title = "Keyboard and mouse shortcuts"; Width = 760; Height = 640; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var list = new StackPanel { Margin = new Thickness(22, 16, 22, 22), Spacing = 4 };
        foreach (var group in ShortcutCatalog.Groups)
        {
            list.Children.Add(new TextBlock { Text = group.Title, FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 14, 0, 4), Foreground = new SolidColorBrush(Color.Parse("#7DBBFF")) });
            foreach (var item in group.Items)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*"), Margin = new Thickness(0, 2) };
                var keys = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 2), CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Color.Parse("#2C2D34")), BorderBrush = new SolidColorBrush(Color.Parse("#4A4B55")), BorderThickness = new Thickness(1),
                    Child = new TextBlock { Text = item.Keys, FontFamily = new FontFamily("Consolas, Menlo, monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap },
                };
                var what = new TextBlock { Text = item.Action, TextWrapping = TextWrapping.Wrap, [Grid.ColumnProperty] = 1, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(keys); row.Children.Add(what);
                list.Children.Add(row);
            }
        }
        Content = new ScrollViewer { Content = list };
        KeyDown += (_, e) => { if (e.Key is Avalonia.Input.Key.Escape or Avalonia.Input.Key.F1) Close(); };
    }
}
