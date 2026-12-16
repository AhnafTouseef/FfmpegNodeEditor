using System.Globalization;
using System.Text.RegularExpressions;

namespace NodeEditor.Ffmpeg;

/// <summary>What an analysis node found, in words, plus the raw numbers for programs that want them.</summary>
public sealed record AnalysisReport(string Kind, string Title, IReadOnlyList<string> Lines, IReadOnlyDictionary<string, string> Values)
{
    public override string ToString() => Title + Environment.NewLine + string.Join(Environment.NewLine, Lines.Select(l => "  " + l));
}

public static class AnalysisParser
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static AnalysisReport Parse(string kind, string log) => kind switch
    {
        "volume" => Volume(log),
        "loudness" => Loudness(log),
        "silence" => Silence(log),
        "crop" => Crop(log),
        "scenes" => Scenes(log),
        "black" => Black(log),
        _ => new AnalysisReport(kind, "Analysis", new[] { "No parser for this analysis." }, new Dictionary<string, string>()),
    };

    private static string? Last(string log, string pattern)
    {
        var m = Regex.Matches(log, pattern, RegexOptions.Multiline);
        return m.Count == 0 ? null : m[^1].Groups[1].Value;
    }

    private static AnalysisReport Volume(string log)
    {
        var mean = Last(log, @"mean_volume:\s*(-?[\d.]+|-inf)\s*dB");
        var max = Last(log, @"max_volume:\s*(-?[\d.]+|-inf)\s*dB");
        var values = new Dictionary<string, string>();
        var lines = new List<string>();
        if (mean is null || max is null)
        {
            lines.Add("No volume could be measured (the audio may be empty).");
            return new AnalysisReport("volume", "Volume", lines, values);
        }
        values["mean_volume_db"] = mean; values["max_volume_db"] = max;
        lines.Add($"Average volume: {mean} dB");
        lines.Add($"Peak volume: {max} dB");
        if (double.TryParse(max, NumberStyles.Float, Inv, out var peak))
            lines.Add(peak >= -0.1 ? "The peak is at the maximum: there is no headroom and louder gain will clip."
                : $"Headroom: {(-peak).ToString("0.#", Inv)} dB can be added before the peak reaches 0 dB.");
        return new AnalysisReport("volume", "Volume", lines, values);
    }

    private static AnalysisReport Loudness(string log)
    {
        var i = Last(log, @"\bI:\s+(-?[\d.]+)\s+LUFS");
        var lra = Last(log, @"\bLRA:\s+([\d.]+)\s+LU\b");
        var peak = Last(log, @"\bPeak:\s+(-?[\d.]+)\s+dBFS");
        var values = new Dictionary<string, string>();
        var lines = new List<string>();
        if (i is null) { lines.Add("No loudness could be measured."); return new AnalysisReport("loudness", "Loudness", lines, values); }
        values["integrated_lufs"] = i;
        lines.Add($"Integrated loudness: {i} LUFS");
        if (lra is not null) { values["range_lu"] = lra; lines.Add($"Loudness range: {lra} LU"); }
        if (peak is not null) { values["true_peak_dbfs"] = peak; lines.Add($"True peak: {peak} dBFS"); }
        return new AnalysisReport("loudness", "Loudness (EBU R128)", lines, values);
    }

    private static AnalysisReport Silence(string log)
    {
        var starts = Regex.Matches(log, @"silence_start:\s*(-?[\d.]+)").Select(m => m.Groups[1].Value).ToList();
        var ends = Regex.Matches(log, @"silence_end:\s*(-?[\d.]+)\s*\|\s*silence_duration:\s*([\d.]+)").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
        var lines = new List<string>();
        var values = new Dictionary<string, string> { ["count"] = starts.Count.ToString(Inv) };
        if (starts.Count == 0) lines.Add("No silence was found.");
        for (var k = 0; k < starts.Count; k++)
            lines.Add(k < ends.Count
                ? $"Silence from {starts[k]} s to {ends[k].Item1} s ({ends[k].Item2} s)"
                : $"Silence from {starts[k]} s to the end");
        return new AnalysisReport("silence", "Silence", lines, values);
    }

    private static AnalysisReport Crop(string log)
    {
        var crop = Last(log, @"crop=(\d+:\d+:\d+:\d+)");
        var values = new Dictionary<string, string>();
        if (crop is null) return new AnalysisReport("crop", "Black borders", new[] { "No picture area could be detected." }, values);
        var p = crop.Split(':');
        values["crop"] = crop; values["width"] = p[0]; values["height"] = p[1]; values["x"] = p[2]; values["y"] = p[3];
        return new AnalysisReport("crop", "Black borders", new[]
        {
            $"Picture area: {p[0]} x {p[1]} pixels, starting {p[2]} px from the left and {p[3]} px from the top.",
            $"Use these values in a Crop node (width {p[0]}, height {p[1]}, X {p[2]}, Y {p[3]}).",
        }, values);
    }

    private static AnalysisReport Scenes(string log)
    {
        var times = Regex.Matches(log, @"pts_time:\s*([\d.]+)").Select(m => m.Groups[1].Value).ToList();
        var values = new Dictionary<string, string> { ["count"] = times.Count.ToString(Inv), ["times"] = string.Join(",", times) };
        var lines = new List<string> { times.Count == 0 ? "No scene changes were found." : $"{times.Count} scene change(s):" };
        lines.AddRange(times.Select(t => $"at {t} s"));
        return new AnalysisReport("scenes", "Scene changes", lines, values);
    }

    private static AnalysisReport Black(string log)
    {
        var found = Regex.Matches(log, @"black_start:\s*([\d.]+)\s+black_end:\s*([\d.]+)\s+black_duration:\s*([\d.]+)")
            .Select(m => $"Black from {m.Groups[1].Value} s to {m.Groups[2].Value} s ({m.Groups[3].Value} s)").ToList();
        if (found.Count == 0) found.Add("No black frames were found.");
        return new AnalysisReport("black", "Black frames", found, new Dictionary<string, string> { ["count"] = Regex.Matches(log, "black_start").Count.ToString(Inv) });
    }
}
