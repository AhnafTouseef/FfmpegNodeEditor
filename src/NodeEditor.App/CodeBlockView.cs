using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// One code box in the command view, the way chat assistants show code: a dark rounded box with a title bar, a Copy button that copies
/// exactly this box's command, and the command itself in colour. Selecting part of the text and copying works as usual.
/// </summary>
public sealed class CodeBlockView : Border
{
    private static readonly Dictionary<CodeTokenKind, string> Palette = new()
    {
        [CodeTokenKind.Plain] = "#D6DEEB",
        [CodeTokenKind.Comment] = "#7F8A9E",
        [CodeTokenKind.Program] = "#C792EA",
        [CodeTokenKind.Flag] = "#82AAFF",
        [CodeTokenKind.Value] = "#D6DEEB",
        [CodeTokenKind.Number] = "#F78C6C",
        [CodeTokenKind.Path] = "#7FDBCA",
        [CodeTokenKind.Placeholder] = "#FFB86C",
        [CodeTokenKind.Filter] = "#ADDB67",
        [CodeTokenKind.Key] = "#FFCB6B",
        [CodeTokenKind.Label] = "#F07178",
        [CodeTokenKind.Punct] = "#6B7A90",
    };

    private readonly Button? _copy;

    public CodeBlockView(CommandBlock block)
    {
        Block = block;
        Margin = new Thickness(0, 0, 0, 10);
        CornerRadius = new CornerRadius(10);
        Background = Brush("#1B1E26");
        BorderBrush = Brush(block.IsProblem ? "#7A4A26" : "#2F3541");
        BorderThickness = new Thickness(1);
        ClipToBounds = true;

        var stack = new StackPanel();

        // ---- title bar
        var title = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = block.Title, FontWeight = FontWeight.SemiBold, Foreground = Brush("#E6EAF2") });
        if (block.Subtitle.Length > 0)
            title.Children.Add(new TextBlock { Text = block.Subtitle, FontSize = 11.5, Foreground = Brush(block.IsDraft || block.IsProblem ? "#FFB86C" : "#8C97AB"), TextTrimming = TextTrimming.CharacterEllipsis });
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Background = Brush("#232731") };
        bar.Children.Add(new Border { Padding = new Thickness(12, 7), Child = title });
        if (!block.IsProblem)
        {
            _copy = new Button
            {
                Name = "CopyBlock", Content = "Copy", Margin = new Thickness(6), Padding = new Thickness(12, 4), MinWidth = 76,
                VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            ToolTip.SetTip(_copy, "Copy only this command");
            _copy.Click += async (_, _) => await CopyAsync();
            Grid.SetColumn(_copy, 1);
            bar.Children.Add(_copy);
        }
        stack.Children.Add(bar);

        // ---- the code
        if (!block.IsProblem)
        {
            Body = new SelectableTextBlock
            {
                Name = "CodeText", TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace"),
                FontSize = 13, LineHeight = 20, Foreground = Brush(Palette[CodeTokenKind.Plain]),
            };
            foreach (var t in block.Tokens)
            {
                var run = new Run(t.Text) { Foreground = Brush(Palette[t.Kind]) };
                if (t.Kind == CodeTokenKind.Comment) run.FontStyle = FontStyle.Italic;
                if (t.Kind is CodeTokenKind.Program or CodeTokenKind.Filter) run.FontWeight = FontWeight.SemiBold;
                if (t.Kind == CodeTokenKind.Placeholder) run.Background = Brush("#3A2E1F");
                Body.Inlines!.Add(run);
            }
            stack.Children.Add(new Border { Padding = new Thickness(14, 12), Child = Body });
        }

        // ---- what to know about it
        if (block.HasNotes)
        {
            var notes = new StackPanel { Spacing = 3 };
            foreach (var n in block.Notes)
                notes.Children.Add(new TextBlock { Text = (block.IsProblem ? "•  " : "⚠  ") + n, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Brush("#FFB86C") });
            stack.Children.Add(new Border
            {
                Padding = new Thickness(14, 8), Child = notes, Background = Brush(block.IsProblem ? "#1B1E26" : "#211F1D"),
                BorderBrush = block.IsProblem ? null : Brush("#2F3541"), BorderThickness = block.IsProblem ? new Thickness(0) : new Thickness(0, 1, 0, 0),
            });
        }
        Child = stack;
    }

    public CommandBlock Block { get; }
    public SelectableTextBlock? Body { get; }
    public Button? CopyButton => _copy;

    /// <summary>Puts this box's command (and nothing else) on the clipboard and says so on the button for a moment.</summary>
    public async Task CopyAsync()
    {
        if (_copy is null) return;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(Block.Text);
        _copy.Content = "Copied ✓";
        await Task.Delay(1500);
        _copy.Content = "Copy";
    }

    private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));
}
