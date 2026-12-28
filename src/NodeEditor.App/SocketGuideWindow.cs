using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NodeEditor.Core.Sockets;

namespace NodeEditor.App;

/// <summary>A small picture of one socket exactly as the canvas draws it (same colour, shape and rim).</summary>
public sealed class SocketSwatch : Control
{
    private readonly SocketAppearance _appearance;
    private readonly bool _pill, _dashed;
    public SocketSwatch(SocketAppearance? appearance, bool pill = false, bool dashed = false)
    {
        _appearance = appearance ?? SocketAppearances.All[0]; _pill = pill; _dashed = dashed;
        Width = 28; Height = 24;
    }

    public override void Render(DrawingContext ctx)
    {
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        if (_dashed)
        {
            ctx.DrawEllipse(new SolidColorBrush(Color.Parse("#3A3B42")), new Pen(new SolidColorBrush(Color.Parse("#8D8F9B")), 1.5, DashStyle.Dash), c, 6, 6);
            return;
        }
        var a = _appearance;
        var fill = new SolidColorBrush(Color.Parse(a.ColorHex));
        var rim = a.NeedsOutline ? Color.Parse("#6F727E") : a.IsDark ? Color.Parse("#9AA0B4") : Color.Parse("#0F1013");
        var pen = new Pen(new SolidColorBrush(rim), 1.25);
        if (_pill) ctx.DrawRectangle(fill, pen, new Rect(c.X - 4, c.Y - 9, 8, 18), 4, 4);
        else NodeCanvas.DrawSocketShape(ctx, c, NodeEditor.Presentation.NodeLayout.PortRadius, a.Shape, fill, pen);
    }
}

/// <summary>The chart that says what every socket colour and shape means (the counterpart of the shortcut sheet).</summary>
public sealed class SocketGuideWindow : Window
{
    public SocketGuideWindow()
    {
        Title = "What the sockets mean"; Width = 720; Height = 660; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var list = new StackPanel { Margin = new Thickness(22, 16, 22, 22), Spacing = 4 };
        TextBlock Heading(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 14, 0, 4), Foreground = new SolidColorBrush(Color.Parse("#7DBBFF")) };
        Grid Row(Control swatch, string name, string what)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("40,210,*"), Margin = new Thickness(0, 3) };
            swatch.VerticalAlignment = VerticalAlignment.Top; swatch.Margin = new Thickness(0, 0, 0, 0);
            row.Children.Add(swatch);
            var n = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 8, 0), [Grid.ColumnProperty] = 1 };
            var w = new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0), [Grid.ColumnProperty] = 2 };
            row.Children.Add(n); row.Children.Add(w);
            return row;
        }

        list.Children.Add(Heading("Shape says how much travels"));
        var circle = SocketAppearances.All.First(a => a.Shape == SocketShape.Circle);
        var diamond = SocketAppearances.All.First(a => a.Shape == SocketShape.Diamond);
        list.Children.Add(Row(new SocketSwatch(circle), "Circle", "One item: a single stream, frame, number or clip."));
        list.Children.Add(Row(new SocketSwatch(diamond), "Diamond", "A collection: several items travelling together (all the video streams of a clip, say)."));
        list.Children.Add(Row(new SocketSwatch(circle, pill: true), "Vertical pill", "An input that takes several noodles at once; they fan out along it in the order they were connected."));
        list.Children.Add(Row(new SocketSwatch(null, dashed: true), "Dashed socket", "Connect a noodle here and a new socket is made for it, with a fresh dashed one below."));

        list.Children.Add(Heading("Colour says what kind of data"));
        foreach (var a in SocketAppearances.All.OrderBy(a => a.DisplayName, StringComparer.Ordinal))
            list.Children.Add(Row(new SocketSwatch(a), a.DisplayName + $"   {a.ColorHex}", a.CardinalityText + ". " + a.Description));

        list.Children.Add(Heading("Noodles"));
        list.Children.Add(Row(new Border { Width = 24, Height = 3, Background = new SolidColorBrush(Color.Parse("#4CC38A")), CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2, 10, 0, 0) },
            "Green while dragging", "This socket will accept the noodle if you let go here."));
        list.Children.Add(Row(new Border { Width = 24, Height = 3, Background = new SolidColorBrush(Color.Parse("#E5484D")), CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2, 10, 0, 0) },
            "Red", "A noodle with a problem, or a drop that will not work. The sentence at the bottom says why."));
        Content = new ScrollViewer { Content = list };
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Close(); };
    }
}
