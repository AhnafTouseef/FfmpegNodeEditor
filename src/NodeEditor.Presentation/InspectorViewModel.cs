using System.Collections.ObjectModel;
using System.Globalization;
using NodeEditor.Core.Documentation;
using NodeEditor.Core.Graph;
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
            try { return new Nodes.SettingsReaderProxy(_canvas.SettingsOf(_node.Node)).Text(Id) ?? ""; }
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
        return from(new DynamicChoiceContext(_canvas.SettingsOf(_node.Node), media, _canvas.Mode));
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

    /// <summary>The explanation of the entry chosen in a dropdown, so the dropdown itself teaches what each entry does.</summary>
    public Core.Documentation.DocumentationEntry? ChoiceDoc =>
        IsChoice && Definition.ChoiceGroup is { } group ? _canvas.Help.Find($"choice/{group}/{Reader.Text(Id)}") : null;
    public string ChoiceHelp => ChoiceDoc?.Quick ?? "";
    public bool HasChoiceHelp => ChoiceHelp.Length > 0;
    /// <summary>Entries with a full write-up (every Filter node entry) get an expandable explanation.</summary>
    public bool HasChoiceDetail => ChoiceDoc is { What.Length: > 0 };

    public void RefreshValue()
    {
        Raise(nameof(Text)); Raise(nameof(BoolValue)); Raise(nameof(SelectedChoice)); Raise(nameof(IsDefault));
        Raise(nameof(ChoiceDoc)); Raise(nameof(ChoiceHelp)); Raise(nameof(HasChoiceHelp)); Raise(nameof(HasChoiceDetail));
        RefreshAvailability();
    }
}

/// <summary>One socket in the panel's Node section: its name can be changed there.</summary>
public sealed class SocketEntry : ObservableObject
{
    private readonly Action<string, string> _rename;
    public SocketEntry(CanvasViewModel.PanelSocket socket, Action<string, string> rename)
    {
        PortId = socket.PortId; DefaultName = socket.DefaultName; _name = socket.Name; IsInput = socket.IsInput; TypeName = socket.TypeName;
        ColorHex = socket.ColorHex; Removable = socket.Removable; Connected = socket.Connected; _rename = rename;
    }
    private string _name;
    public string PortId { get; }
    public string DefaultName { get; }
    public bool IsInput { get; }
    public string TypeName { get; }
    public string ColorHex { get; }
    public bool Removable { get; }
    public bool Connected { get; }
    public string Side => IsInput ? "in" : "out";
    public string Detail => $"{(IsInput ? "input" : "output")}, {TypeName}" + (Name != DefaultName ? $" (originally {DefaultName})" : "") + (Connected ? ", connected" : "");
    /// <summary>The name shown on the node. Emptying it gives the socket back its own name.</summary>
    public string Name
    {
        get => _name;
        set
        {
            var text = (value ?? "").Trim();
            if (text.Length == 0) text = DefaultName;
            if (text == _name) return;
            _name = text; Raise();
            _rename(PortId, text == DefaultName ? "" : text);
        }
    }
    internal string Key => PortId + ":" + (IsInput ? "i" : "o") + ":" + Name + ":" + Connected + ":" + Removable;
}

/// <summary>
/// The properties panel for what is selected. A node has two sections: <b>Node</b> (name, colour, sockets) and <b>Settings</b> (every setting
/// of the node, the same editors the node has). A group (frame) has only the first.
/// </summary>
public sealed class InspectorViewModel : ObservableObject
{
    private readonly CanvasViewModel _canvas;
    private NodeViewModel? _subject;
    private FrameViewModel? _frame;
    private bool _nodeOpen = true, _settingsOpen = true;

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

    public NodeViewModel? Subject { get => _subject; private set { if (Set(ref _subject, value)) { Raise(nameof(HasSubject)); Raise(nameof(HasNode)); } } }
    public FrameViewModel? FrameSubject { get => _frame; private set { if (Set(ref _frame, value)) { Raise(nameof(HasSubject)); Raise(nameof(HasFrame)); } } }
    public bool HasNode => _subject is not null;
    public bool HasFrame => _frame is not null;
    public bool HasSubject => HasNode || HasFrame;
    public string Message { get; private set; } = "Select a node to see and change its settings.";

    /// <summary>The two sections can be folded; they stay as they were when another node is selected.</summary>
    public bool NodeSectionOpen { get => _nodeOpen; set => Set(ref _nodeOpen, value); }
    public bool SettingsSectionOpen { get => _settingsOpen; set => Set(ref _settingsOpen, value); }

    public string Title => HasFrame ? _frame!.Title : Subject?.Title ?? "";
    public string TypeName => HasFrame ? "Group" : Subject?.TypeName ?? "";
    public string Quick => HasFrame ? "A group (frame) draws a box around nodes that belong together. It moves with them and has a name and a colour." : Subject?.Quick ?? "";
    public DocumentationEntry? Detail => Subject?.Definition is { } d ? _canvas.Help.Find(d.DocId) : null;
    public IReadOnlyList<Diagnostic> Diagnostics => Subject?.Diagnostics ?? Array.Empty<Diagnostic>();

    /// <summary>The name of the node (empty: it shows its type) or of the group.</summary>
    public string Label
    {
        get => HasFrame ? _frame!.Title : Subject?.Node.Label ?? "";
        set
        {
            if (HasFrame) { if (_frame!.Title != value && !string.IsNullOrWhiteSpace(value)) _canvas.SetFrameTitle(_frame, value); }
            else if (Subject is not null && (Subject.Node.Label ?? "") != value) _canvas.SetLabel(Subject, value);
        }
    }

    // ------------------------------------------------------------------ colour

    /// <summary>The colour the node body or the group has, as "#RRGGBB" ("" when a node has the standard one).</summary>
    public string ColorText => HasFrame ? FrameColors.Hex(_frame!.Color) : Subject?.BodyColor ?? "";
    /// <summary>Where the colour chart starts.</summary>
    public string ColorStart => HasFrame ? FrameColors.Hex(_frame!.Color) : Subject?.BodyColor ?? CanvasViewModel.StandardBodyColor;
    public bool CanResetColor => HasNode && Subject!.BodyColor is not null;
    public string ColorCaption => HasFrame ? "Group colour" : "Body colour";

    public void SetColor(string? hex)
    {
        if (HasFrame) { if (hex is not null) _canvas.SetFrameColor(_frame!, hex); }
        else if (Subject is not null) _canvas.SetNodeColor(Subject, hex);
        Raise(nameof(ColorText)); Raise(nameof(CanResetColor));
    }

    public void ResetColor() => SetColor(null);

    // ------------------------------------------------------------------ sockets

    /// <summary>Every socket of the node (inputs, then outputs), each with a name that can be changed.</summary>
    public IReadOnlyList<SocketEntry> Sockets { get; private set; } = Array.Empty<SocketEntry>();
    public bool HasSockets => Sockets.Count > 0;
    private SocketEntry? _selectedSocket;
    public SocketEntry? SelectedSocket { get => _selectedSocket; set { if (Set(ref _selectedSocket, value)) { Raise(nameof(CanRemoveSocket)); Raise(nameof(RemoveHint)); } } }
    public bool CanRemoveSocket => SelectedSocket is { Removable: true };
    public string RemoveHint => SelectedSocket is null ? "Select a socket in the list to remove it."
        : !SelectedSocket.Removable ? "This socket comes with the node (or follows the file) and cannot be removed."
        : SelectedSocket.Connected ? "Remove this socket. Its noodle is disconnected." : "Remove this socket.";

    /// <summary>What "+" can add to this node. Empty when the node has no sockets that can grow.</summary>
    public IReadOnlyList<(string Label, Action Add)> AddOptions { get; private set; } = Array.Empty<(string, Action)>();
    public bool CanAddSocket => AddOptions.Count > 0;
    public string AddHint => AddOptions.Count == 0 ? "This node's sockets are fixed."
        : AddOptions.Count == 1 ? "Add a socket." : "Add a socket: choose which kind.";

    /// <summary>Adds a socket (the only option, or the one at <paramref name="option"/>).</summary>
    public bool AddSocket(int option = 0)
    {
        if (Subject is null || option < 0 || option >= AddOptions.Count) return false;
        AddOptions[option].Add();
        return true;
    }

    public bool RemoveSelectedSocket()
    {
        if (Subject is null || SelectedSocket is not { Removable: true } s) return false;
        _canvas.RemoveSocket(Subject, s.PortId);
        return true;
    }

    private string _socketsKey = "";

    private void RefreshSockets()
    {
        var entries = Subject is null ? new List<SocketEntry>()
            : _canvas.SocketsOf(Subject).Select(r => new SocketEntry(r, (id, name) => _canvas.SetPortName(Subject, id, name))).ToList();
        var options = Subject is null ? new List<(string, Action)>() : _canvas.AddSocketOptions(Subject).ToList();
        var key = (Subject?.Id.ToString() ?? "") + "|" + string.Join(";", entries.Select(e => e.Key)) + "|" + string.Join(";", options.Select(o => o.Item1));
        if (key == _socketsKey) return;
        _socketsKey = key;
        var keep = SelectedSocket?.PortId; var keepInput = SelectedSocket?.IsInput;
        Sockets = entries; AddOptions = options;
        Raise(nameof(Sockets)); Raise(nameof(HasSockets)); Raise(nameof(AddOptions)); Raise(nameof(CanAddSocket)); Raise(nameof(AddHint));
        SelectedSocket = entries.FirstOrDefault(e => e.PortId == keep && e.IsInput == keepInput);
    }

    private void Refresh()
    {
        var selected = _canvas.SelectedNodes;
        var subject = selected.Count == 1 ? selected[0] : null;
        var frame = selected.Count == 0 ? _canvas.SelectedFrame : null;
        Message = selected.Count switch
        {
            0 when frame is null => "Select a node to see and change its settings.",
            0 => "",
            1 => "",
            var n => $"{n} nodes selected. Select one node to edit its settings.",
        };
        Raise(nameof(Message));

        if (!ReferenceEquals(subject, Subject)) { Subject = subject; Raise(nameof(Settings)); }
        if (!ReferenceEquals(frame, FrameSubject)) FrameSubject = frame;
        Raise(nameof(Title)); Raise(nameof(TypeName)); Raise(nameof(Quick)); Raise(nameof(Detail));
        Raise(nameof(Diagnostics)); Raise(nameof(Label));
        Raise(nameof(ColorText)); Raise(nameof(ColorStart)); Raise(nameof(CanResetColor)); Raise(nameof(ColorCaption));
        _socketsKey = "\0";
        RefreshSockets();
    }
}
