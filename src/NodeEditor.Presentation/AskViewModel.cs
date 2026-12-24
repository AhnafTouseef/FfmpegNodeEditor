using System.Collections.ObjectModel;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Graph;

namespace NodeEditor.Presentation;

public enum AskKind { WhyCodec, WhyIncompatible, CompareOptions, WhatIf }

public sealed record AskKindItem(AskKind Kind, string Label);
public sealed record SettingItem(string Id, string Name, SettingDefinition Definition);

/// <summary>The "Ask" panel: pick a question, fill in what it is about, get an answer grounded in the docs and the real FFmpeg.</summary>
public sealed class AskViewModel : ObservableObject
{
    private readonly CanvasViewModel _canvas;
    private readonly AskEngine _engine;
    private AskKindItem _kind;
    private SettingItem? _setting;
    private ChoiceOption? _optionA, _optionB, _newChoice;
    private string _newValue = "";
    private PortViewModel? _out, _in;
    private AskAnswer? _answer;
    private bool _busy;
    private CancellationTokenSource? _cts;

    public AskViewModel(CanvasViewModel canvas, Func<string?> ffmpegPath)
    {
        _canvas = canvas;
        _engine = new AskEngine(canvas, ffmpegPath);
        Kinds = new[]
        {
            new AskKindItem(AskKind.WhyCodec, "Why this codec?"),
            new AskKindItem(AskKind.WhyIncompatible, "Why is this connection incompatible?"),
            new AskKindItem(AskKind.CompareOptions, "What is the difference between these two options?"),
            new AskKindItem(AskKind.WhatIf, "What happens if I change this setting?"),
        };
        _kind = Kinds[0];
        AskCommand = new RelayCommand(() => _ = AskAsync());
        canvas.SelectionChanged += Refresh;
        canvas.Editor.Changed += Refresh;
        Refresh();
    }

    public IReadOnlyList<AskKindItem> Kinds { get; }
    public ObservableCollection<SettingItem> Settings { get; } = new();
    public ObservableCollection<ChoiceOption> Options { get; } = new();
    public ObservableCollection<PortViewModel> OutputPorts { get; } = new();
    public ObservableCollection<PortViewModel> InputPorts { get; } = new();
    public RelayCommand AskCommand { get; }

    public AskKindItem SelectedKind
    {
        get => _kind;
        set { if (value is not null && Set(ref _kind, value)) { Refresh(); Raise(nameof(ShowSetting)); Raise(nameof(ShowPorts)); Raise(nameof(ShowOptions)); Raise(nameof(ShowNewValue)); Raise(nameof(Hint)); } }
    }

    public AskKind Kind { get => _kind.Kind; set => SelectedKind = Kinds.First(k => k.Kind == value); }

    public bool ShowSetting => Kind != AskKind.WhyIncompatible;
    public bool ShowPorts => Kind == AskKind.WhyIncompatible;
    public bool ShowOptions => Kind == AskKind.CompareOptions;
    public bool ShowNewValue => Kind == AskKind.WhatIf;
    public bool IsChoiceSetting => _setting?.Definition.Choices is { Count: > 0 };

    public string TargetTitle => _canvas.SelectedNodes.FirstOrDefault()?.Title ?? "";
    public string Hint => Kind switch
    {
        AskKind.WhyCodec => "Select an encoder or export node, then ask.",
        AskKind.WhyIncompatible => "Pick the output and the input you tried to join. The last refused connection is filled in for you.",
        AskKind.CompareOptions => "Select a node, pick a setting and two of its options.",
        _ => "Select a node, pick a setting and type or choose the new value. The answer compares the real FFmpeg commands.",
    };

    public SettingItem? SelectedSetting
    {
        get => _setting;
        set { if (Set(ref _setting, value)) RefreshOptions(); }
    }

    public ChoiceOption? OptionA { get => _optionA; set => Set(ref _optionA, value); }
    public ChoiceOption? OptionB { get => _optionB; set => Set(ref _optionB, value); }
    public ChoiceOption? NewChoice { get => _newChoice; set { if (Set(ref _newChoice, value) && value is not null) _newValue = value.Value; } }
    public string NewValue { get => _newValue; set => Set(ref _newValue, value ?? ""); }
    public PortViewModel? SelectedOutput { get => _out; set => Set(ref _out, value); }
    public PortViewModel? SelectedInput { get => _in; set => Set(ref _in, value); }

    public AskAnswer? Answer { get => _answer; private set { if (Set(ref _answer, value)) { Raise(nameof(AnswerText)); Raise(nameof(HasAnswer)); } } }
    public bool HasAnswer => _answer is not null;
    public string AnswerText => _answer?.AsText() ?? "";
    public bool IsBusy { get => _busy; private set => Set(ref _busy, value); }

    private void Refresh()
    {
        var node = _canvas.SelectedNodes.FirstOrDefault();
        Raise(nameof(TargetTitle));

        var settings = (node?.Definition?.Settings ?? Array.Empty<SettingDefinition>())
            .Where(s => !(s.ExportOnly && _canvas.Mode == WorkflowMode.Local))
            .Where(s => Kind switch
            {
                AskKind.WhyCodec => s.ChoiceGroup is { } g && g.EndsWith("codec"),
                AskKind.CompareOptions => s.Choices is { Count: > 1 },
                _ => s.Kind is not (SettingKind.Path or SettingKind.Folder),
            })
            .Select(s => new SettingItem(s.Id, s.DisplayName, s)).ToList();
        if (!settings.Select(s => s.Id).SequenceEqual(Settings.Select(s => s.Id)))
        {
            Settings.Clear(); foreach (var s in settings) Settings.Add(s);
        }
        var keep = Settings.FirstOrDefault(s => s.Id == _setting?.Id) ?? Settings.FirstOrDefault();
        if (!ReferenceEquals(keep, _setting)) { _setting = keep; Raise(nameof(SelectedSetting)); RefreshOptions(); }

        RefreshPorts();
    }

    private void RefreshOptions()
    {
        Options.Clear();
        foreach (var c in _setting?.Definition.Choices ?? Array.Empty<ChoiceOption>()) Options.Add(c);
        _optionA = Options.FirstOrDefault(); _optionB = Options.Skip(1).FirstOrDefault();
        _newChoice = Options.FirstOrDefault();
        Raise(nameof(OptionA)); Raise(nameof(OptionB)); Raise(nameof(NewChoice)); Raise(nameof(IsChoiceSetting));
        if (_setting is not null && _canvas.SelectedNodes.FirstOrDefault() is { } n)
        {
            var current = _canvas.Catalog.Settings(n.Node).Raw(_setting.Id)?.ToString() ?? "";
            _newValue = current; Raise(nameof(NewValue));
            if (Options.FirstOrDefault(o => o.Value == current) is { } cur) { _optionA = cur; _newChoice = cur; Raise(nameof(OptionA)); Raise(nameof(NewChoice)); }
            if (_optionB is null || _optionB.Value == _optionA?.Value) { _optionB = Options.FirstOrDefault(o => o.Value != _optionA?.Value); Raise(nameof(OptionB)); }
        }
    }

    private void RefreshPorts()
    {
        var outs = _canvas.Nodes.SelectMany(n => n.Outputs).Where(p => !p.IsDynamicAdd).ToList();
        var ins = _canvas.Nodes.SelectMany(n => n.Inputs).Where(p => !p.IsDynamicAdd).ToList();
        if (!outs.SequenceEqual(OutputPorts)) { OutputPorts.Clear(); foreach (var p in outs) OutputPorts.Add(p); }
        if (!ins.SequenceEqual(InputPorts)) { InputPorts.Clear(); foreach (var p in ins) InputPorts.Add(p); }
        if (_canvas.LastRefused is { } last && (_out is null || !OutputPorts.Contains(_out)))
        {
            _out = OutputPorts.Contains(last.From) ? last.From : null; _in = InputPorts.Contains(last.To) ? last.To : null;
        }
        if (_out is not null && !OutputPorts.Contains(_out)) _out = null;
        if (_in is not null && !InputPorts.Contains(_in)) _in = null;
        Raise(nameof(SelectedOutput)); Raise(nameof(SelectedInput));
    }

    /// <summary>Jumps to the "why incompatible" question for the connection that was just refused.</summary>
    public void ExplainLastRefusal()
    {
        if (_canvas.LastRefused is not { } last) return;
        Kind = AskKind.WhyIncompatible;
        RefreshPorts();
        _out = last.From; _in = last.To;
        Raise(nameof(SelectedOutput)); Raise(nameof(SelectedInput));
    }

    public async Task<AskAnswer> AskAsync()
    {
        _cts?.Cancel(); _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsBusy = true;
        try
        {
            var node = _canvas.SelectedNodes.FirstOrDefault();
            AskAnswer answer;
            switch (Kind)
            {
                case AskKind.WhyCodec:
                    answer = node is null ? NeedNode() : await _engine.WhyCodecAsync(node.Id, _setting?.Id, ct);
                    break;
                case AskKind.WhyIncompatible:
                    answer = _out is null || _in is null
                        ? new AskAnswer("Why is this connection incompatible?", new[] { new AskSection("", "Pick an output and an input first.") })
                        : _engine.WhyIncompatible(_out, _in);
                    break;
                case AskKind.CompareOptions:
                    answer = node is null || _setting is null || _optionA is null || _optionB is null ? NeedNode()
                        : await Task.Run(() => _engine.CompareOptions(node.Id, _setting.Id, _optionA.Value, _optionB.Value), ct);
                    break;
                default:
                    answer = node is null || _setting is null ? NeedNode()
                        : await Task.Run(() => _engine.WhatIf(node.Id, _setting.Id, IsChoiceSetting && _newChoice is not null ? _newChoice.Value : _newValue), ct);
                    break;
            }
            Answer = answer;
            return answer;
        }
        finally { IsBusy = false; }
    }

    private static AskAnswer NeedNode() => new("Ask", new[] { new AskSection("", "Select a node on the canvas and choose a setting first.") });
}
