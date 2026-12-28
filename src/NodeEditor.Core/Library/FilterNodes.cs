using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;
using NodeEditor.Media;

namespace NodeEditor.Core.Library;

/// <summary>
/// The Filter nodes: one node per family of FFmpeg filters, each with a "Filter" dropdown. Choosing a filter shows exactly that filter's settings,
/// each explained, with its range and what FFmpeg calls it. The nodes are generated from <see cref="FilterLibrary"/>.
/// </summary>
public static class FilterNodes
{
    public const string FilterSetting = "filter";

    public static void Register(NodeCatalog catalog)
    {
        foreach (var family in FilterLibrary.Families) catalog.Register(Build(family));
    }

    public static IEnumerable<string> NodeIds => FilterLibrary.Families.Select(f => f.Id);

    private static NodeCategory CategoryOf(FilterFamily f) => !f.IsVideo ? NodeCategory.AudioProcessing
        : f.Id is "video.fx.geo" or "video.fx.time" ? NodeCategory.VideoProcessing : NodeCategory.FilteringCompositing;

    private static NodeDef Build(FilterFamily family)
    {
        var specs = FilterLibrary.In(family).ToList();
        var settings = new List<SettingDefinition> { FilterChoice(family, specs) };
        foreach (var spec in specs)
        {
            var when = new SettingCondition(FilterSetting, spec.Name);
            foreach (var o in spec.Options.Where(o => !o.Advanced)) settings.Add(Setting(spec, o, when));
            foreach (var o in spec.Options.Where(o => o.Advanced)) settings.Add(Setting(spec, o, when));
            if (spec.Timeline)
            {
                settings.Add(SettingDefinition.Number(spec.ActiveFromId, "Only from", 0, 0, 86400) with
                {
                    Unit = "s", Advanced = true, VisibleWhen = when, DocId = "setting/shared/fx-active-from",
                    Help = "Apply the filter only from this time (seconds into the clip). 0 means from the start.",
                });
                settings.Add(SettingDefinition.Number(spec.ActiveUntilId, "Only until", 0, 0, 86400) with
                {
                    Unit = "s", Advanced = true, VisibleWhen = when, DocId = "setting/shared/fx-active-until",
                    Help = "Stop applying the filter at this time (seconds into the clip). 0 means until the end.",
                });
            }
        }
        var names = string.Join(", ", specs.Select(s => s.Name));
        var video = family.IsVideo;
        return new NodeDef(family.Id, family.Name, CategoryOf(family))
        {
            KeywordList = family.Keywords.Concat(specs.SelectMany(s => s.Keywords.Append(s.Name).Append(s.Title))).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            InputPorts = new[] { video ? FramesIn() : SamplesIn() },
            OutputPorts = new[] { video ? FramesOut() : SamplesOut() },
            SettingList = settings,
            PreferredWidthValue = 290,
            HelpText = new NodeHelp(family.Quick, family.What, family.Why, family.When)
            {
                FfmpegOptions = specs.Select(s => s.Name).ToList(),
                Notes = $"Filters in this node: {names}. Choose one in the Filter dropdown; its settings appear below. The editor writes the FFmpeg filter text for you.",
            },
            Validator = ctx => Validate(ctx, family),
        };
    }

    private static PortDefinition FramesIn() => new("frames", "Frames", SocketType.DecodedVideo, DocId: "port/shared/frames-in") { Help = "Decoded video frames to work on." };
    private static PortDefinition FramesOut() => new("frames", "Frames", SocketType.DecodedVideo, DocId: "port/shared/frames-out") { Help = "The processed video frames." };
    private static PortDefinition SamplesIn() => new("samples", "Samples", SocketType.DecodedAudio, DocId: "port/shared/samples-in") { Help = "Decoded audio samples to work on." };
    private static PortDefinition SamplesOut() => new("samples", "Samples", SocketType.DecodedAudio, DocId: "port/shared/samples-out") { Help = "The processed audio samples." };

    private static SettingDefinition FilterChoice(FilterFamily family, IReadOnlyList<FilterSpec> specs) => new(FilterSetting, "Filter", SettingKind.Choice, specs[0].Name)
    {
        ChoiceGroup = "fx-" + family.Id,
        Help = "Which FFmpeg filter this node applies. Each entry explains what it does; its settings appear below.",
        Choices = specs.Select(s => new ChoiceOption(s.Name, s.Title, s.Quick)
        {
            Detail = new ChoiceDetail(s.What, s.Why, s.When)
            {
                Example = s.Tip,
                FfmpegOptions = new[] { $"{s.Name}  ({s.FfDescription})" }.Concat(s.Options.Select(o => o.Technical(s.Name))).ToList(),
            },
        }).ToList(),
    };

    private static SettingDefinition Setting(FilterSpec spec, FilterOption o, SettingCondition when)
    {
        var id = o.SettingId(spec.Name);
        var help = o.Help;
        var detail = o.Technical(spec.Name);
        SettingDefinition s = o.Kind switch
        {
            FilterOptionKind.Int => SettingDefinition.Int(id, o.Label, o.Default is long l ? l : Convert.ToInt64(o.Default ?? 0L), o.Min, o.Max),
            FilterOptionKind.Number => SettingDefinition.Number(id, o.Label, o.Default is double d ? d : Convert.ToDouble(o.Default ?? 0.0), o.Min, o.Max),
            FilterOptionKind.Bool => SettingDefinition.Bool(id, o.Label, o.Default is true),
            FilterOptionKind.Choice => new SettingDefinition(id, o.Label, SettingKind.Choice, FilterLibrary.Text(o.Default))
            {
                ChoiceGroup = $"fx-{spec.Name}-{o.Key}",
                Choices = o.Choices.Select(c => new ChoiceOption(c.Value, c.Label, c.Help)).ToList(),
            },
            FilterOptionKind.Path => SettingDefinition.Path(id, o.Label),
            FilterOptionKind.Color => SettingDefinition.Text(id, o.Label, FilterLibrary.Text(o.Default)) with { Color = ColorStyle.Ffmpeg },
            _ => SettingDefinition.Text(id, o.Label, FilterLibrary.Text(o.Default)),
        };
        return s with { Help = Cut(help), DetailedHelp = detail, Unit = o.Unit, Advanced = o.Advanced, VisibleWhen = when };
    }

    /// <summary>Quick help is a tooltip: the first sentences, short enough to read at a glance.</summary>
    private static string Cut(string help) => help.Length <= 200 ? help : help[..help[..200].LastIndexOf(' ')].TrimEnd(',', ' ', ';') + "…";

    // ---------------------------------------------------------------------------------- validation

    private static void Validate(NodeValidationContext ctx, FilterFamily family)
    {
        var name = ctx.Settings.String(FilterSetting);
        var spec = FilterLibrary.Find(name);
        if (spec is null || spec.Family != family.Id)
        {
            ctx.Error("SETTING_INVALID", "Choose a filter.", "Open the Filter dropdown and pick one.", FilterSetting);
            return;
        }
        if (ctx.Mode == WorkflowMode.Local && ctx.Environment.Capabilities is { } caps && !caps.HasFilter(spec.Name))
            ctx.Error("FILTER_UNAVAILABLE", $"{caps.Describe()} does not have the '{spec.Name}' filter.",
                "Install an FFmpeg build that includes it (a full build, or one with the library the filter needs), or pick another filter.", FilterSetting);
        foreach (var o in spec.Options)
        {
            var id = o.SettingId(spec.Name);
            if (ctx.IsConnected(id)) continue;
            switch (o.Kind)
            {
                case FilterOptionKind.Int or FilterOptionKind.Number:
                    var v = ctx.Settings.Double(id);
                    if (o.Min is { } lo && v < lo - 1e-9 || o.Max is { } hi && v > hi + 1e-9)
                        ctx.Error("SETTING_RANGE", $"{o.Label} must be between {Num(o.Min)} and {Num(o.Max)}.", $"{spec.Title} accepts {Num(o.Min)} to {Num(o.Max)} for this setting.", id);
                    break;
                case FilterOptionKind.Text or FilterOptionKind.Color or FilterOptionKind.Path when o.Required && ctx.Settings.OptionalString(id) is null:
                    ctx.Error("SETTING_REQUIRED", $"{spec.Title} needs a value for '{o.Label}'.", o.Help, id);
                    break;
                case FilterOptionKind.Path when ctx.Mode == WorkflowMode.Local && ctx.Settings.OptionalString(id) is { } path && !File.Exists(path):
                    ctx.Error("FILE_NOT_FOUND", $"The file for '{o.Label}' was not found: {path}", "Choose an existing file.", id);
                    break;
            }
        }
        FilterRules.Check(ctx, spec);
    }

    private static string Num(double? v) => v is null ? "no limit" : v.Value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Rules between the settings of one filter that FFmpeg only reports when it runs.</summary>
public static class FilterRules
{
    public static void Check(NodeValidationContext ctx, FilterSpec spec)
    {
        string Id(string key) => FilterLibrary.SettingId(spec.Name, key);
        switch (spec.Name)
        {
            case "apad" when ctx.Settings.Double(Id("pad_dur")) <= 0 && ctx.Settings.Double(Id("whole_dur")) <= 0:
                ctx.Error("SETTING_INVALID", "Set how much silence to add.", "Fill in 'Add duration' or 'Total duration'. With neither, FFmpeg would add silence forever.", Id("pad_dur"));
                break;
            case "geq":
                bool Any(params string[] keys) => keys.Any(k => ctx.Settings.OptionalString(Id(k)) is not null);
                var rgb = Any("red_expr", "green_expr", "blue_expr");
                var yuv = Any("cb_expr", "cr_expr") || (Any("lum_expr") && !(rgb && ctx.Settings.String(Id("lum_expr")) == "lum(X,Y)"));
                if (!rgb && !yuv) ctx.Error("SETTING_INVALID", "Write at least one formula.", "For example, Brightness: lum(X,Y)*1.2.", Id("lum_expr"));
                else if (rgb && yuv) ctx.Error("SETTING_INVALID", "Use either the brightness/color-difference formulas or the red/green/blue formulas, not both.", "Clear the formulas of one group.", Id("lum_expr"));
                else if (rgb && !(Any("red_expr") && Any("green_expr") && Any("blue_expr"))) ctx.Error("SETTING_INVALID", "Write all three of the red, green and blue formulas.", "For example r(X,Y), g(X,Y), b(X,Y) leave the picture unchanged.", Id("red_expr"));
                break;
            case "pan":
                if (!ctx.Settings.String(Id("args")).Contains('|') && !ctx.Settings.String(Id("args")).Contains('=') && ctx.Settings.OptionalString(Id("args")) is not null)
                    ctx.Warning("FILTER_ARGS_CHECK", "Remix formulas look like stereo|c0=c0|c1=c1.", "Start with the output layout, then one formula per output channel, separated by |.", Id("args"));
                break;
        }
    }
}
