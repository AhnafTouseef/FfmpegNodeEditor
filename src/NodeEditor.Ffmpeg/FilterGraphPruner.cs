using System.Text.RegularExpressions;

namespace NodeEditor.Ffmpeg;

/// <summary>
/// Removes filters whose result is never used. FFmpeg refuses a filtergraph that has an output going nowhere
/// ("Filter ... has an unconnected output"), and nodes routinely leave such outputs behind: Replace Audio throws
/// away the clip's own (already trimmed or adjusted) sound, a node can be fed by a Trim whose audio is never mapped,
/// a split can lose one of its copies. A filter is kept only when something that is written to the output, or
/// another kept filter, reads what it produces.
/// </summary>
public static class FilterGraphPruner
{
    private static readonly Regex LeadingLabels = new(@"^(\[[^\[\]]+\])+", RegexOptions.Compiled);
    private static readonly Regex TrailingLabels = new(@"(\[[^\[\]]+\])+$", RegexOptions.Compiled);
    private static readonly Regex Label = new(@"\[([^\[\]]+)\]", RegexOptions.Compiled);
    private static readonly Regex SplitHead = new(@"^(?<name>a?split)(=(?<n>\d+))?$", RegexOptions.Compiled);

    /// <param name="filters">The filter chains in creation order (a chain only reads labels made before it).</param>
    /// <param name="outputArguments">The arguments after the filtergraph; any <c>[label]</c> argument (a <c>-map</c>) keeps its filter alive.</param>
    public static List<string> Prune(IEnumerable<string> filters, IEnumerable<string> outputArguments)
    {
        var list = filters.ToList();
        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in outputArguments)
            if (a.Length > 2 && a[0] == '[' && a[^1] == ']') live.Add(a[1..^1]);

        var kept = new List<string>();
        for (var i = list.Count - 1; i >= 0; i--)
        {
            var text = list[i];
            var inputs = LeadingLabels.Match(text);
            var outputs = TrailingLabels.Match(text);
            var inLabels = inputs.Success ? Labels(inputs.Value) : new List<string>();
            var outLabels = outputs.Success && outputs.Index > inputs.Length ? Labels(outputs.Value) : new List<string>();

            if (outLabels.Count == 0) { kept.Add(text); live.UnionWith(inLabels); continue; }     // a sink-like filter: leave alone
            var used = outLabels.Where(live.Contains).ToList();
            if (used.Count == 0) continue;                                                        // nothing reads it

            if (used.Count < outLabels.Count)
                text = ShrinkSplit(text, inputs.Value, outputs.Value, used) ?? text;
            kept.Add(text);
            live.UnionWith(inLabels);
        }
        kept.Reverse();
        return kept;
    }

    private static List<string> Labels(string run) => Label.Matches(run).Select(m => m.Groups[1].Value).ToList();

    /// <summary>A (a)split with unread copies becomes a smaller split, or a plain pass-through when only one copy is read.</summary>
    private static string? ShrinkSplit(string text, string inputRun, string outputRun, List<string> used)
    {
        var body = text[inputRun.Length..^outputRun.Length];
        var m = SplitHead.Match(body);
        if (!m.Success) return null;
        var audio = m.Groups["name"].Value == "asplit";
        var outs = string.Concat(used.Select(u => $"[{u}]"));
        return used.Count == 1
            ? $"{inputRun}{(audio ? "anull" : "null")}{outs}"
            : $"{inputRun}{m.Groups["name"].Value}={used.Count}{outs}";
    }
}
