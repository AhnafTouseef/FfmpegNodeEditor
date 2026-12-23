using System.Collections.ObjectModel;
using System.Globalization;
using NodeEditor.Core.Documentation;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Validation;

namespace NodeEditor.Presentation;

public sealed class ChoiceItemViewModel
{
    public required string Value { get; init; }
    public required string Label { get; init; }
    public required string Quick { get; init; }
    /// <summary>For encoders: whether the installed FFmpeg (Local) or the stated target (Export) provides it. Refreshed when capabilities change.</summary>
    public string? Availability { get; internal set; }
    public string Tooltip => Availability is null ? Quick : Quick + "\n" + Availability;
}

/// <summary>One editable setting. Bad input never reaches the workflow; it sets <see cref="Error"/> instead.</summary>
public sealed class SettingViewModel : ObservableObject
{
    private readonly CanvasViewModel _canvas;
    private readonly NodeViewModel _node;
    private string? _error;

    internal SettingViewModel(CanvasViewModel canvas, NodeViewModel node, SettingDefinition definition)
    {
        _canvas = canvas; _node = node; Definition = definition;
        Quick = canvas.Help.Quick(definition.ResolveDocId(node.TypeId), definition.DisplayName);
        DocId = definition.ResolveDocId(node.TypeId);
        if (definition.Choices is not null)
            Choices = definition.Choices.Select(c => new ChoiceItemViewModel
            {
                Value = c.Value,
                Label = c.Label,
                Quick = canvas.Help.Quick(definition.ChoiceDocId(c.Value), c.Label),
            }).ToList();
        RefreshAvailability();
    }

    public SettingDefinition Definition { get; }
    /// <summary>The node this setting belongs to.</summary>
    public NodeViewModel Owner => _node;
    public string Id => Definition.Id;
    public string Name => Definition.DisplayName;
    public SettingKind Kind => Definition.Kind;
    public string? Unit => Definition.Unit;
    public double? Min => Definition.Min;
    public double? Max => Definition.Max;
    public bool Advanced => Definition.Advanced;

    /// <summary>A node is connected to this field's socket, so the connection decides the value and the box cannot be edited.</summary>
    public bool IsDriven { get; private set; }
    public bool IsEditable => !IsDriven;

    internal void SetDriven(bool driven)
    {
        if (IsDriven == driven) return;
        IsDriven = driven; Raise(nameof(IsDriven)); Raise(nameof(IsEditable)); Raise(nameof(DrivenText));
    }

    /// <summary>What arrives through the connected socket (empty when it cannot be worked out yet).</summary>
    public string DrivenText
    {
        get
        {
            if (!IsDriven) return "";
            try { return new Nodes.SettingsReaderProxy(_canvas.Catalog.Settings(_canvas.Workflow, _node.Node)).Text(Id) ?? ""; }
            catch { return ""; }
        }
    }

    // Which editor control a view should use. Kept here (not in XAML logic) so every front end agrees.
    public bool IsBool => Kind == SettingKind.Boolean;
    public bool IsChoice => Kind == SettingKind.Choice;
    /// <summary>Gets a Browse button: a file to read, or a folder to save in.</summary>
    public bool IsPath => Kind is SettingKind.Path or SettingKind.Folder;
    public bool IsFolder => Kind == SettingKind.Folder;
    public bool IsText => !IsBool && !IsChoice;
    public string Quick { get; }
    public string DocId { get; }
    public IReadOnlyList<ChoiceItemViewModel> Choices { get; } = Array.Empty<ChoiceItemViewModel>();

    public string? Error { get => _error; private set { if (Set(ref _error, value)) Raise(nameof(HasError)); } }
    public bool HasError => _error is not null;

    private Nodes.SettingsReaderProxy Reader => new(_canvas.Catalog.Settings(_node.Node));

    public string Text
    {
        get => Reader.Text(Id);
        set
        {
            if (IsBool || IsChoice) return;   // those are edited through BoolValue / SelectedChoice
            var parsed = Parse(value, out var error);
            Error = error;
            if (error is null) Commit(parsed);
            else Raise();   // snap the box back to the last good value only when the UI re-reads it
        }
    }

    // A view may bind every editor control to every setting and merely hide the unused ones. Controls that
    // do not apply to this kind of setting can then "write back" a default (an empty combo box writes null,
    // an unchecked box writes false). These guards make such write-backs harmless.

    public bool BoolValue
    {
        get => _canvas.Catalog.Settings(_node.Node).Bool(Id);
        set { if (IsBool) Commit(value); }
    }

    public string SelectedChoice
    {
        get => Reader.Text(Id);
        set { if (IsChoice && value is not null && Choices.Any(c => c.Value == value)) Commit(value); }
    }

    /// <summary>A number field you can drag sideways to change, like Blender's: whole numbers and decimals that nothing else is driving.</summary>
    public bool IsSlidable => Kind is SettingKind.Integer or SettingKind.Number && IsEditable;

    /// <summary>The number in the field now (or the default when it is empty or not a number).</summary>
    public double CurrentNumber
    {
        get
        {
            if (double.TryParse(Reader.Text(Id), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return v;
            return Definition.Default is { } d && double.TryParse(Convert.ToString(d, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var dv) ? dv : 0;
        }
    }

    /// <summary>How much the value changes per pixel of sideways movement: scaled to the range when there is a sensible one, else to the size of the value.</summary>
    public double SlideSpeed(double start)
    {
        double perPixel;
        if (Min is { } lo && Max is { } hi && hi > lo && hi - lo <= 1000) perPixel = (hi - lo) / 300.0;
        else perPixel = Math.Clamp(Math.Abs(start) * 0.01, 0.01, 100);
        return Kind == SettingKind.Integer ? Math.Max(perPixel, 0.125) : perPixel;
    }

    /// <summary>Everything changed until the scope is disposed is one undo step (the whole drag).</summary>
    public IDisposable BeginSlide() => _canvas.Editor.BeginGroup($"Drag {Name}");

    /// <summary>
    /// Sets the value for a drag that began at <paramref name="start"/> and has moved <paramref name="pixels"/> to the right (negative: left).
    /// <paramref name="fine"/> (Shift) moves ten times slower; <paramref name="snap"/> (Ctrl) steps in whole units. Stays inside Min and Max.
    /// </summary>
    public void SlideTo(double start, double pixels, bool fine = false, bool snap = false)
    {
        if (!IsSlidable) return;
        var value = start + pixels * SlideSpeed(start) * (fine ? 0.1 : 1);
        if (snap) value = Kind == SettingKind.Integer ? Math.Round(value / 5) * 5 : Math.Abs(start) < 10 ? Math.Round(value * 10) / 10 : Math.Round(value);
        if (Min is { } lo) value = Math.Max(lo, value);
        if (Max is { } hi) value = Math.Min(hi, value);
        Error = null;
        if (Kind == SettingKind.Integer) Commit((long)Math.Round(value, MidpointRounding.AwayFromZero));
        else Commit(Math.Round(value, 4));
    }

    /// <summary>How this field's colour is written, or None when it is not a colour field.</summary>
    public ColorStyle ColorStyle => Definition.Color;

    public bool IsDefault => Reader.Text(Id) == Reader.TextOf(Definition.Default);

    public void Reset() { Error = null; Commit(Definition.Default); }

    private void Commit(object? value)
    {
        var current = _canvas.Catalog.Settings(_node.Node).Raw(Id);
        if (Equals(Nodes.SettingsReaderProxy.Canon(current), Nodes.SettingsReaderProxy.Canon(value))) return;
        _canvas.Editor.SetSetting(_node.Id, Id, value);
    }

    private object? Parse(string text, out string? error)
    {
        error = null;
        switch (Definition.Kind)
        {
            case SettingKind.Integer:
                if (string.IsNullOrWhiteSpace(text)) return Definition.Default;   // empty means "use the default"
                if (long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return l;
                error = "Enter a whole number, such as 1280.";
                return null;
            case SettingKind.Number:
                if (string.IsNullOrWhiteSpace(text)) return Definition.Default;
                if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
                error = "Enter a number, such as 0.5.";
                return null;
            case SettingKind.Boolean:
                if (bool.TryParse(text.Trim(), out var b)) return b;
                error = "Enter true or false.";
                return null;
            default:
                return text;
        }
    }

    internal void RefreshAvailability()
    {
        if (Definition.ChoiceGroup is "video-codec" or "audio-codec")
            foreach (var c in Choices) c.Availability = _canvas.Help.EncoderAvailability(c.Value);
    }

    public void RefreshValue()
    {
        Raise(nameof(Text)); Raise(nameof(BoolValue)); Raise(nameof(SelectedChoice)); Raise(nameof(IsDefault));
        RefreshAvailability();
    }
}

/// <summary>Settings, label, help and problems for the single selected node.</summary>
public sealed class InspectorViewModel : ObservableObject
{
    private readonly CanvasViewModel _canvas;
    private NodeViewModel? _subject;

    public InspectorViewModel(CanvasViewModel canvas)
    {
        _canvas = canvas;
        canvas.SelectionChanged += Refresh;
        Refresh();
    }

    private static readonly ObservableCollection<SettingViewModel> NoSettings = new();

    /// <summary>The selected node's own setting objects: the node and this panel edit the very same ones.</summary>
    public ObservableCollection<SettingViewModel> Settings => Subject?.Settings ?? NoSettings;

    public NodeViewModel? Subject { get => _subject; private set { if (Set(ref _subject, value)) Raise(nameof(HasSubject)); } }
    public bool HasSubject => _subject is not null;
    public string Message { get; private set; } = "Select a node to see and change its settings.";

    public string Title => Subject?.Title ?? "";
    public string TypeName => Subject?.TypeName ?? "";
    public string Quick => Subject?.Quick ?? "";
    public DocumentationEntry? Detail => Subject?.Definition is { } d ? _canvas.Help.Find(d.DocId) : null;
    public IReadOnlyList<Diagnostic> Diagnostics => Subject?.Diagnostics ?? Array.Empty<Diagnostic>();

    public string Label
    {
        get => Subject?.Node.Label ?? "";
        set { if (Subject is not null && (Subject.Node.Label ?? "") != value) _canvas.SetLabel(Subject, value); }
    }

    private void Refresh()
    {
        var selected = _canvas.SelectedNodes;
        var subject = selected.Count == 1 ? selected[0] : null;
        Message = selected.Count switch
        {
            0 => "Select a node to see and change its settings.",
            1 => "",
            var n => $"{n} nodes selected. Select one node to edit its settings.",
        };
        Raise(nameof(Message));

        if (!ReferenceEquals(subject, Subject)) { Subject = subject; Raise(nameof(Settings)); }
        Raise(nameof(Title)); Raise(nameof(TypeName)); Raise(nameof(Quick)); Raise(nameof(Detail));
        Raise(nameof(Diagnostics)); Raise(nameof(Label));
    }
}
