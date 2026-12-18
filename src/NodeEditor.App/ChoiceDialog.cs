using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace NodeEditor.App;

/// <summary>A small modal question with a row of buttons. Returns the index of the button pressed, or -1 if closed with the window button.</summary>
public sealed class ChoiceDialog : Window
{
    private int _result = -1;

    private ChoiceDialog(string title, string text, string[] buttons)
    {
        Title = title; Width = 460; SizeToContent = SizeToContent.Height; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 18, 0, 0) };
        for (var i = 0; i < buttons.Length; i++)
        {
            var index = i;
            var button = new Button { Content = buttons[i], MinWidth = 90, Name = "Choice" + i };
            if (i == 0) button.Classes.Add("primary");      // the first choice is the suggested one
            button.Click += (_, _) => { _result = index; Close(); };
            row.Children.Add(button);
        }
        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children = { new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, row },
        };
    }

    public static async Task<int> AskAsync(Window owner, string title, string text, params string[] buttons)
    {
        var dialog = new ChoiceDialog(title, text, buttons);
        await dialog.ShowDialog(owner);
        return dialog._result;
    }
}
