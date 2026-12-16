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
    public string Id => Definition.Id;
    public string Name => Definition.DisplayName;
    public SettingKind Kind => Definition.Kind;
    public string? Unit => Definition.Unit;
    public double? Min => Definition.Min;
    public double? Max => Definition.Max;
    public bool Advanced => Definition.Advanced;

    // Which editor control a view should use. Kept here (not in XAML logic) so every front end agrees.
    public bool IsBool => Kind == SettingKind.Boolean;
    public bool IsChoice => Kind == SettingKind.Choice;
    public bool IsPath => Kind == SettingKind.Path;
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

    internal void RefreshValue()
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
    private string _signature = "";

    public InspectorViewModel(CanvasViewModel canvas)
    {
        _canvas = canvas;
        canvas.SelectionChanged += Refresh;
        Refresh();
    }

    public ObservableCollection<SettingViewModel> Settings { get; } = new();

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

        if (!ReferenceEquals(subject, Subject)) { Subject = subject; _signature = ""; }
        Raise(nameof(Title)); Raise(nameof(TypeName)); Raise(nameof(Quick)); Raise(nameof(Detail));
        Raise(nameof(Diagnostics)); Raise(nameof(Label));

        if (subject?.Definition is null) { Settings.Clear(); _signature = ""; return; }

        var reader = _canvas.Catalog.Settings(subject.Node);
        var visible = subject.Definition.Settings.Where(s => IsVisible(s, reader)).ToList();
        var signature = subject.Id + ":" + string.Join(",", visible.Select(s => s.Id));
        if (signature != _signature)
        {
            _signature = signature;
            Settings.Clear();
            foreach (var s in visible) Settings.Add(new SettingViewModel(_canvas, subject, s));
        }
        else
        {
            foreach (var s in Settings) s.RefreshValue();
        }
    }

    private static bool IsVisible(SettingDefinition setting, SettingsReader reader)
    {
        if (setting.VisibleWhen is not { } when) return true;
        var expected = when.Value switch { bool b => b ? "true" : "false", var o => Convert.ToString(o, CultureInfo.InvariantCulture) ?? "" };
        return string.Equals(reader.String(when.SettingId), expected, StringComparison.Ordinal);
    }
}
