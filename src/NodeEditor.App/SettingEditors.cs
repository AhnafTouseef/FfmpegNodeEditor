using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NodeEditor.Core.Nodes;
using NodeEditor.Presentation;

namespace NodeEditor.App;

/// <summary>
/// Builds the editor control for one setting. The controls bind to the very same <see cref="SettingViewModel"/> the inspector
/// panel uses, so a change made in a node shows in the panel and the other way round, with no second copy of any value.
/// </summary>
public static class SettingEditors
{
    public const double ControlHeight = 24;
    private static readonly IBrush Normal = new SolidColorBrush(Color.Parse("#4A4B55"));
    private static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#E5484D"));

    /// <summary>Creates the editor for a setting. <paramref name="browse"/> is called when a path setting's button is pressed.</summary>
    public static Control Create(SettingViewModel setting, Action<SettingViewModel>? browse, List<Action> cleanup)
    {
        if (setting.IsBool) return CreateBool(setting);
        if (setting.IsChoice) return CreateChoice(setting);
        return CreateText(setting, browse, cleanup);
    }

    private static Control CreateBool(SettingViewModel s)
    {
        var box = new CheckBox { MinHeight = 0, Height = ControlHeight, Padding = new Thickness(4, 0, 0, 0), Content = "", VerticalAlignment = VerticalAlignment.Center, DataContext = s };
        box.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(SettingViewModel.BoolValue)) { Mode = BindingMode.TwoWay });
        ToolTip.SetTip(box, s.Quick);
        return box;
    }

    private static Control CreateChoice(SettingViewModel s)
    {
        var combo = new ComboBox
        {
            MinHeight = 0, Height = ControlHeight, Padding = new Thickness(6, 0, 4, 0), FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            ItemsSource = s.Choices, DataContext = s,
            SelectedValueBinding = new Binding(nameof(ChoiceItemViewModel.Value)),
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<ChoiceItemViewModel>((c, _) =>
            {
                var t = new TextBlock { Text = c?.Label, FontSize = 12 };
                ToolTip.SetTip(t, c?.Tooltip);
                return t;
            }),
        };
        combo.Bind(SelectingItemsControl.SelectedValueProperty, new Binding(nameof(SettingViewModel.SelectedChoice)) { Mode = BindingMode.TwoWay });
        ToolTip.SetTip(combo, s.Quick);
        return combo;
    }

    private static Control CreateText(SettingViewModel s, Action<SettingViewModel>? browse, List<Action> cleanup)
    {
        var box = new TextBox
        {
            MinHeight = 0, Height = ControlHeight, Padding = new Thickness(6, 0), FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch,
            DataContext = s, BorderBrush = Normal,
        };
        box.Bind(TextBox.TextProperty, new Binding(nameof(SettingViewModel.Text)) { Mode = BindingMode.OneWay });
        if (!string.IsNullOrEmpty(s.Unit) && s.Unit.Length <= 6)
            box.InnerRightContent = new TextBlock { Text = s.Unit, FontSize = 11, Opacity = 0.6, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        box.GotFocus += (_, _) => box.Tag = box.Text ?? "";
        box.LostFocus += (_, _) => Commit(box, s);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(box, s); e.Handled = true; }
            else if (e.Key == Key.Escape) { box.Text = s.Text; box.Tag = box.Text; s.RefreshValue(); e.Handled = true; }
        };
        ToolTip.SetTip(box, s.Quick);
        if (s.Kind is SettingKind.Integer or SettingKind.Number) AttachSlide(box, s);

        void ShowError() { box.BorderBrush = s.HasError ? Bad : Normal; ToolTip.SetTip(box, s.HasError ? s.Error : s.Quick); }
        void OnChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(SettingViewModel.Error) or nameof(SettingViewModel.HasError)) ShowError(); }
        s.PropertyChanged += OnChanged;
        cleanup.Add(() => s.PropertyChanged -= OnChanged);
        ShowError();

        if (s.ColorStyle != ColorStyle.None) return ColorEditing.Wrap(box, s, cleanup);
        if (!s.IsPath || browse is null) return box;
        var button = new Button { Content = "…", Width = ControlHeight, Height = ControlHeight, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(3, 0, 0, 0), FontSize = 12 };
        ToolTip.SetTip(button, "Browse…");
        button.Click += (_, _) => browse(s);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(box);
        Grid.SetColumn(button, 1); grid.Children.Add(button);
        return grid;
    }

    /// <summary>
    /// Blender-style number fields: press and drag sideways to change the value (Shift = fine, Ctrl = steps), click without moving to type.
    /// A whole drag is one undo step, and the value (and so the Viewer) updates as you drag.
    /// </summary>
    public static void AttachSlide(TextBox box, SettingViewModel s)
    {
        const double Threshold = 3;
        IDisposable? scope = null;
        var pressed = false; var sliding = false; double startX = 0, startValue = 0;
        box.Cursor = new Cursor(StandardCursorType.SizeWestEast);
        ToolTip.SetTip(box, s.Quick + "\nDrag left or right to change the value (Shift: slower, Ctrl: steps). Click to type.");
        box.AddHandler(InputElement.PointerPressedEvent, (object? _, PointerPressedEventArgs e) =>
        {
            if (box.IsFocused || !e.GetCurrentPoint(box).Properties.IsLeftButtonPressed || !s.IsSlidable) return;
            pressed = true; sliding = false;
            startX = e.GetPosition(box).X; startValue = s.CurrentNumber;
            e.Pointer.Capture(box);
            e.Handled = true;                        // not a text click yet
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        box.AddHandler(InputElement.PointerMovedEvent, (object? _, PointerEventArgs e) =>
        {
            if (!pressed) return;
            var dx = e.GetPosition(box).X - startX;
            if (!sliding)
            {
                if (Math.Abs(dx) < Threshold) return;
                sliding = true; scope = s.BeginSlide(); box.Cursor = new Cursor(StandardCursorType.SizeWestEast);
            }
            s.SlideTo(startValue, dx, e.KeyModifiers.HasFlag(KeyModifiers.Shift), e.KeyModifiers.HasFlag(KeyModifiers.Control));
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        box.AddHandler(InputElement.PointerReleasedEvent, (object? _, PointerReleasedEventArgs e) =>
        {
            if (!pressed) return;
            pressed = false;
            e.Pointer.Capture(null);
            scope?.Dispose(); scope = null;
            if (!sliding) { box.Focus(); box.SelectAll(); }          // a plain click: type the value
            sliding = false;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        box.PointerCaptureLost += (_, _) => { if (pressed) { pressed = false; sliding = false; scope?.Dispose(); scope = null; } };
    }

    private static void Commit(TextBox box, SettingViewModel setting)
    {
        var original = box.Tag as string;
        // Keep the "last committed" text, so typing again after Enter (focus never left) still commits.
        box.Tag = box.Text ?? "";
        if (original is not null && (box.Text ?? "") != original) setting.Text = box.Text ?? "";
    }
}
