using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace NodeEditor.Core.Library;

public enum FilterOptionKind { Int, Number, Bool, Choice, Text, Color, Path }

/// <summary>One named value of a filter option (a dropdown entry) with its explanation.</summary>
public sealed record FilterChoice(string Value, string Label, string Help);

/// <summary>One option of an FFmpeg filter as the editor shows it: what it is called, what it means, its range and starting value.</summary>
public sealed record FilterOption(
    string Key, string Ff, FilterOptionKind Kind, string Label, string Help, string? Unit, bool Advanced, bool Required,
    double? Min, double? Max, object? Default, object? FfDefault, IReadOnlyList<FilterChoice> Choices)
{
    /// <summary>The setting id on the node: filter name and option, so two filters never share a setting.</summary>
    public string SettingId(string filter) => FilterLibrary.SettingId(filter, Key);

    /// <summary>The line of technical detail shown with the setting's explanation.</summary>
    public string Technical(string filter)
    {
        var parts = new List<string> { $"FFmpeg: {filter}={Ff}" };
        if (Min is not null || Max is not null) parts.Add($"range {Fmt(Min)} to {Fmt(Max)}");
        if (FfDefault is not null && Kind is not FilterOptionKind.Path) parts.Add(FfDefault is "" ? "unset by default" : $"FFmpeg default {FilterLibrary.Text(FfDefault)}");
        return string.Join("; ", parts) + ".";
    }

    private static string Fmt(double? v) => v is null ? "no limit" : v.Value.ToString("0.######", CultureInfo.InvariantCulture);
}

/// <summary>The option keys of a filter whose four numbers are a rectangle on the picture (see <see cref="NodeEditor.Core.Nodes.RegionDef"/>).</summary>
/// <summary>The option keys of a filter whose tone curves are drawn and dragged on a graph (Curves).</summary>
public sealed record FilterCurve(string Master, string Red, string Green, string Blue, string Preset, string Interp);

/// <summary>The option keys of a filter whose bands are dragged on a frequency graph (the equalizers and tone filters). Kind is peak, lowshelf, highshelf, highpass, lowpass, bandpass or bandreject.</summary>
public sealed record FilterEq(string Kind, string Frequency, string Width, string WidthType, string Gain);

/// <summary>The option key of a filter whose text is a grid of channel mixes (Pan) or a list of channel numbers (Channel Map).</summary>
public sealed record FilterMatrix(string Kind, string Text, string Layout);

public sealed record FilterRegion(string Kind, string X, string Y, string Width, string Height);

public sealed record FilterSpec(
    string Name, string Family, string Title, string Quick, string What, string Why, string When, string? Tip, string Effect,
    IReadOnlyList<string> Keywords, bool Timeline, string FfDescription, IReadOnlyList<FilterOption> Options, FilterRegion? Region = null, FilterCurve? Curve = null, FilterEq? Eq = null, FilterMatrix? Matrix = null)
{
    public string SettingId(FilterOption o) => o.SettingId(Name);
    public string ActiveFromId => FilterLibrary.SettingId(Name, "activeFrom");
    public string ActiveUntilId => FilterLibrary.SettingId(Name, "activeUntil");
    public bool Has(string effect) => Effect.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(effect);
}

public sealed record FilterFamily(string Id, bool IsVideo, string Name, string Quick, string What, string Why, string When, IReadOnlyList<string> Keywords, IReadOnlyList<string> Filters);

/// <summary>
/// The filters the Filter nodes offer. The data (names, ranges, defaults, dropdown values and their explanations) is generated at build time from
/// the FFmpeg help plus written explanations, and every entry has been run through a real FFmpeg.
/// </summary>
public static class FilterLibrary
{
    private static readonly Lazy<Loaded> Data = new(Load);
    private sealed record Loaded(IReadOnlyList<FilterFamily> Families, IReadOnlyDictionary<string, FilterSpec> Filters, string FfmpegVersion);

    public static IReadOnlyList<FilterFamily> Families => Data.Value.Families;
    public static IReadOnlyDictionary<string, FilterSpec> Filters => Data.Value.Filters;
    /// <summary>The FFmpeg version the data was generated and verified with.</summary>
    public static string VerifiedWith => Data.Value.FfmpegVersion;

    public static FilterFamily? Family(string id) => Families.FirstOrDefault(f => f.Id == id);
    public static IEnumerable<FilterSpec> In(FilterFamily family) => family.Filters.Select(n => Filters[n]);
    public static FilterSpec? Find(string name) => Filters.TryGetValue(name, out var f) ? f : null;
    public static string SettingId(string filter, string key) => filter + "." + key;

    /// <summary>The FFmpeg-facing text of a stored default.</summary>
    public static string Text(object? v) => v switch
    {
        null => "",
        bool b => b ? "true" : "false",
        double d => d.ToString("0.######", CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        var o => Convert.ToString(o, CultureInfo.InvariantCulture) ?? "",
    };

    private static Loaded Load()
    {
        using var stream = typeof(FilterLibrary).Assembly.GetManifestResourceStream("NodeEditor.Core.Library.filters.json")
                           ?? throw new InvalidOperationException("The filter data is missing from the program.");
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        var filters = new Dictionary<string, FilterSpec>(StringComparer.Ordinal);
        foreach (var f in root.GetProperty("filters").EnumerateArray())
        {
            var spec = ReadFilter(f);
            filters[spec.Name] = spec;
        }
        var families = root.GetProperty("families").EnumerateArray().Select(f => new FilterFamily(
            S(f, "id"), S(f, "kind") == "video", S(f, "name"), S(f, "quick"), S(f, "what"), S(f, "why"), S(f, "when"), Strings(f, "keywords"), Strings(f, "filters"))).ToList();
        return new Loaded(families, filters, S(root, "ffmpegVersion"));
    }

    private static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static string? SN(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static IReadOnlyList<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : Array.Empty<string>();
    private static double? D(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static FilterSpec ReadFilter(JsonElement f) => new(
        S(f, "name"), S(f, "family"), S(f, "title"), S(f, "quick"), S(f, "what"), S(f, "why"), S(f, "when"), SN(f, "tip"), S(f, "effect"),
        Strings(f, "keywords"), f.TryGetProperty("timeline", out var t) && t.ValueKind == JsonValueKind.True, S(f, "ffDescription"),
        f.GetProperty("options").EnumerateArray().Select(ReadOption).ToList(),
        f.TryGetProperty("region", out var r) && r.ValueKind == JsonValueKind.Object ? new FilterRegion(S(r, "kind"), S(r, "x"), S(r, "y"), S(r, "width"), S(r, "height")) : null,
        f.TryGetProperty("curve", out var cv) && cv.ValueKind == JsonValueKind.Object ? new FilterCurve(S(cv, "master"), S(cv, "red"), S(cv, "green"), S(cv, "blue"), S(cv, "preset"), S(cv, "interp")) : null,
        f.TryGetProperty("eq", out var eq) && eq.ValueKind == JsonValueKind.Object ? new FilterEq(S(eq, "kind"), S(eq, "frequency"), S(eq, "width"), S(eq, "widthType"), S(eq, "gain")) : null,
        f.TryGetProperty("matrix", out var mx) && mx.ValueKind == JsonValueKind.Object ? new FilterMatrix(S(mx, "kind"), S(mx, "text"), S(mx, "layout")) : null);

    private static FilterOption ReadOption(JsonElement o)
    {
        var kind = S(o, "kind") switch
        {
            "int" => FilterOptionKind.Int, "number" => FilterOptionKind.Number, "bool" => FilterOptionKind.Bool, "choice" => FilterOptionKind.Choice,
            "color" => FilterOptionKind.Color, "path" => FilterOptionKind.Path, _ => FilterOptionKind.Text,
        };
        object? Value(string name)
        {
            if (!o.TryGetProperty(name, out var v)) return null;
            return v.ValueKind switch
            {
                JsonValueKind.Number when kind is FilterOptionKind.Choice or FilterOptionKind.Text or FilterOptionKind.Color or FilterOptionKind.Path =>
                    v.GetDouble().ToString("0.######", CultureInfo.InvariantCulture),
                JsonValueKind.Number => kind == FilterOptionKind.Int ? (object)(long)Math.Round(v.GetDouble()) : v.GetDouble(),
                JsonValueKind.True => true, JsonValueKind.False => false,
                JsonValueKind.String => v.GetString(),
                _ => null,
            };
        }
        var choices = o.TryGetProperty("choices", out var c) && c.ValueKind == JsonValueKind.Array
            ? c.EnumerateArray().Select(x => new FilterChoice(S(x, "value"), S(x, "label"), S(x, "help"))).ToList()
            : new List<FilterChoice>();
        return new FilterOption(S(o, "key"), S(o, "ff"), kind, S(o, "label"), S(o, "help"), SN(o, "unit"),
            o.TryGetProperty("advanced", out var a) && a.ValueKind == JsonValueKind.True,
            o.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True,
            D(o, "min"), D(o, "max"), Value("default"), Value("ffDefault"), choices);
    }
}
