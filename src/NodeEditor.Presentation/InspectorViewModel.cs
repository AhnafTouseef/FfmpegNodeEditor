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
            _fixedChoices = definition.Choices.Select(c => new ChoiceItemViewModel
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
    public bool IsChoice => Kind == SettingKind.Choice || _dynamicChoices is not null;
    /// <summary>Gets a Browse button: a file to read, or a folder to save in.</summary>
    public bool IsPath => Kind is SettingKind.Path or SettingKind.Folder;
    public bool IsFolder => Kind == SettingKind.Folder;
    public bool IsText => !IsBool && !IsChoice;
    public string Quick { get; }
    public string DocId { get; }
    private readonly IReadOnlyList<ChoiceItemViewModel> _fixedChoices = Array.Empty<ChoiceItemViewModel>();
    private IReadOnlyList<ChoiceItemViewModel>? _dynamicChoices;
    private string _dynamicKey = "";
    public IReadOnlyList<ChoiceItemViewModel> Choices => _dynamicChoices ?? _fixedChoices;

    /// <summary>Changes whenever the field turns into a dropdown, back into a text box, or gets other options: the node's controls are rebuilt then.</summary>
    public string ChoiceKey => _dynamicKey;

    /// <summary>The options a field that can become a dropdown offers right now (null: it stays a text box).</summary>
    internal IReadOnlyList<ChoiceOption>? ComputeDynamicChoices()
    {
        if (Definition.ChoicesFrom is not { } from) return null;
        var media = Definition.ChoicesPort is { } port ? _canvas.InspectedInput(_node, port) : null;
        return from(new DynamicChoiceContext(_canvas.Catalog.Settings(_canvas.Workflow, _node.Node), media, _canvas.Mode));
    }

    /// <summary>Works out the dropdown options again. Returns true when the field changed shape, so the node's controls must be rebuilt.</summary>
    internal bool RefreshDynamicChoices()
    {
        if (Definition.ChoicesFrom is null) return false;
        var options = ComputeDynamicChoices();
        var current = Reader.Text(Id);
        string key;
        List<ChoiceItemViewModel>? items = null;
        if (options is null) key = "";
        else
        {
            items = options.Select(c => new ChoiceItemViewModel { Value = c.Value, Label = c.Label, Quick = c.Help ?? c.Label }).ToList();
            // A value that is not among the options (typed earlier, or the file changed) stays visible instead of silently looking empty.
            if (current.Length > 0 && items.All(c => c.Value != current))
                items.Insert(0, new ChoiceItemViewModel { Value = current, Label = $"{current}  (not in this file)", Quick = "This value does not match anything in the connected file." });
            key = string.Join("\u001f", items.Select(c => c.Value + "\u001e" + c.Label));
        }
        if (key == _dynamicKey) return false;
        _dynamicKey = key;
        _dynamicChoices = items;
        Raise(nameof(IsChoice)); Raise(nameof(IsText)); Raise(nameof(Choices)); Raise(nameof(SelectedChoice)); Raise(nameof(ChoiceKey));
        return true;
    }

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
            if (error is null && Id == OutputPaths.NameId && parsed is string typed && MoveExtensionToContainer(typed)) return;
            if (error is null) Commit(parsed);
            else Raise();   // snap the box back to the last good value only when the UI re-reads it
        }
    }

    // A view may bind every editor control to every setting and merely hide the unused ones. Controls that
    // do not apply to this kind of setting can then "write back" a default (an empty combo box writes null,
    // an unchecked box writes false). These guards make such write-backs harmless.

    /// <summary>
    /// An output's file name was typed with an extension (result.mkv): the extension belongs in the Container dropdown, so the name keeps
    /// only "result" and the container becomes mkv, as one undo step. Returns false when the name has no known extension.
    /// </summary>
    private bool MoveExtensionToContainer(string typed)
    {
        var def = _node.Definition.FindSetting(OutputPaths.ContainerId);
        if (def?.Choices is not { Count: > 0 } choices) return false;
        var (bare, container) = OutputPaths.Resolve(typed, null, choices.Select(o => o.Value), "");
        if (container.Length == 0 || bare == typed.Trim()) return false;
        using (_canvas.Editor.BeginGroup("File name"))
        {
            _canvas.Editor.SetSetting(_node.Id, OutputPaths.ContainerId, container);
            Commit(bare);
        }
        return true;
    }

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

    /// <summary>What one press of the small arrow buttons adds: 1 for whole numbers, otherwise a tenth, a hundredth… depending on the size of the value.</summary>
    public double StepSize(double value)
    {
        if (Kind == SettingKind.Integer) return 1;
        if (Min is { } lo && Max is { } hi && hi > lo && hi - lo <= 2) return 0.01;
        var a = Math.Abs(value);
        return a < 1 ? 0.01 : a < 10 ? 0.1 : a < 100 ? 1 : 10;
    }

    /// <summary>The arrow buttons: one step up (+1) or down (-1). Shift makes the step ten times smaller, Ctrl ten times bigger. Stays inside Min and Max.</summary>
    public void StepBy(int direction, bool fine = false, bool coarse = false)
    {
        if (!IsSlidable) return;
        var now = CurrentNumber;
        var step = StepSize(now) * (fine ? 0.1 : 1) * (coarse ? 10 : 1);
        var value = Math.Round(now + direction * step, 6);
        if (Min is { } lo) value = Math.Max(lo, value);
        if (Max is { } hi) value = Math.Min(hi, value);
        Error = null;
        if (Kind == SettingKind.Integer) Commit((long)Math.Round(value, MidpointRounding.AwayFromZero));
        else Commit(Math.Round(value, 4));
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
        if (Definition.ResetsOnChange is { } dependent && _node.Settings.FirstOrDefault(x => x.Id == dependent) is { } sibling)
        {
            // The dependent field's old value fitted the old choice; it becomes the first thing the new choice offers.
            using var group = _canvas.Editor.BeginGroup(Name);
            _canvas.Editor.SetSetting(_node.Id, Id, value);
            var first = sibling.ComputeDynamicChoices()?.FirstOrDefault()?.Value;
            if (first is not null) _canvas.Editor.SetSetting(_node.Id, dependent, first);
            return;
        }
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
            foreach (var c in Choices.Where(x => x.Value != "auto")) c.Availability = _canvas.Help.EncoderAvailability(c.Value);
    }

    public void RefreshValue()
    {
        Raise(nameof(Text)); Raise(nameof(BoolValue)); Raise(nameof(SelectedChoice)); Raise(nameof(IsDefault));
        RefreshAvailability();
    }
}

/// <summary>Settings, label, help and problems for the single selected node.</summary>
/// <summary>One removable (added) socket in the N panel's Sockets list.</summary>
public sealed class SocketItem
{
    private readonly Action _remove;
    public SocketItem(string portId, string name, string detail, bool isInput, Action remove) { PortId = portId; Name = name; Detail = detail; IsInput = isInput; _remove = remove; }
    public string PortId { get; }
    public string Name { get; }
    public string Detail { get; }
    public bool IsInput { get; }
    public void Remove() => _remove();
}

public sealed class InspectorViewModel : ObservableObject
{
    private readonly CanvasViewModel _canvas;
    private NodeViewModel? _subject;

    public InspectorViewModel(CanvasViewModel canvas)
    {
        _canvas = canvas;
        canvas.SelectionChanged += Refresh;
        canvas.Invalidated += RefreshSockets;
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

    /// <summary>The sockets of the selected node that can be removed (the ones the dynamic add socket made, and Developer mode's numbered outputs).</summary>
    public IReadOnlyList<SocketItem> Sockets { get; private set; } = Array.Empty<SocketItem>();
    public bool HasSockets => Sockets.Count > 0;
    private string _socketsKey = "";

    private void RefreshSockets()
    {
        var list = Subject is null ? new List<SocketItem>()
            : _canvas.RemovableSockets(Subject).Select(r => new SocketItem(r.PortId, r.Name, (r.IsInput ? "input" : "output") + (r.Connected ? ", connected: removing it disconnects the noodle" : ""),
                r.IsInput, () => _canvas.RemoveSocket(Subject, r.PortId))).ToList();
        var key = (Subject?.Id.ToString() ?? "") + "|" + string.Join(";", list.Select(i => i.PortId + ":" + i.Name + ":" + i.Detail));
        if (key == _socketsKey) return;
        _socketsKey = key;
        Sockets = list;
        Raise(nameof(Sockets)); Raise(nameof(HasSockets));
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
        RefreshSockets();
    }
}
