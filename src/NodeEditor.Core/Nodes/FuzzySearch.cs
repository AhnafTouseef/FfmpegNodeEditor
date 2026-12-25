namespace NodeEditor.Core.Nodes;

/// <summary>One thing that matched a search, with how well and which letters of its name to highlight.</summary>
public sealed record FuzzyResult<T>(T Item, double Score, IReadOnlyList<int> NamePositions);

/// <summary>
/// Forgiving search for the Add menu. Each word you type has to match something about the node, and it can match in several
/// ways, best first: the whole name, the start of the name, the start of a word in the name (<c>cl</c> finds "Export Clip"),
/// anywhere inside, letters in order with gaps and a bonus for word starts and runs (<c>cnct</c> finds "Concat",
/// <c>mpx</c> finds "Math Express..."), and a typo or two (<c>tirm</c> finds "Trim", <c>convrt</c> finds "Convert").
/// A match in the name beats one in a keyword, which beats the group name, which beats the technical id.
/// </summary>
public static class FuzzySearch
{
    private readonly record struct WordHit(double Score, int[] Positions);

    /// <summary>Everything that matches <paramref name="query"/>, best first. An empty query returns everything by name.</summary>
    public static IReadOnlyList<FuzzyResult<T>> Rank<T>(string query, IEnumerable<T> items, Func<T, string> name,
        Func<T, IEnumerable<(string Text, double Weight)>> otherFields)
    {
        var words = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()).ToArray();
        if (words.Length == 0)
            return items.OrderBy(name, StringComparer.OrdinalIgnoreCase).Select(i => new FuzzyResult<T>(i, 0, Array.Empty<int>())).ToList();

        var results = new List<FuzzyResult<T>>();
        foreach (var item in items)
        {
            var title = name(item);
            var others = otherFields(item).ToList();
            double total = 0;
            var positions = new SortedSet<int>();
            var allInName = true;
            var ok = true;
            foreach (var word in words)
            {
                var inName = MatchWord(word, title);
                double best = inName?.Score ?? double.NegativeInfinity;
                if (inName is { } hit) foreach (var p in hit.Positions) positions.Add(p);
                else allInName = false;
                foreach (var (text, weight) in others)
                    if (MatchWord(word, text) is { } h && h.Score * weight > best) best = h.Score * weight;
                if (double.IsNegativeInfinity(best)) { ok = false; break; }
                total += best;
            }
            if (!ok) continue;
            if (allInName) total += 60;
            total -= title.Length * 0.25;                       // among equals, the shorter name is the closer one
            results.Add(new FuzzyResult<T>(item, total, positions.ToArray()));
        }
        return results.OrderByDescending(r => r.Score).ThenBy(r => name(r.Item), StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>How well one lower-case word matches a piece of text, or null.</summary>
    private static WordHit? MatchWord(string word, string text)
    {
        if (word.Length == 0 || text.Length == 0) return null;
        var lower = text.ToLowerInvariant();
        if (lower.Length != text.Length) return null;           // exotic case mappings: skip rather than mis-highlight
        var starts = TokenStarts(text);
        WordHit? best = null;
        void Offer(double score, int[] pos) { if (best is null || score > best.Value.Score) best = new WordHit(score, pos); }

        if (lower == word) return new WordHit(1000, Range(0, word.Length));
        if (lower.StartsWith(word, StringComparison.Ordinal)) Offer(900 - (lower.Length - word.Length) * 0.5, Range(0, word.Length));

        for (var t = 0; t < starts.Count; t++)
        {
            var s = starts[t];
            if (string.CompareOrdinal(lower, s, word, 0, word.Length) == 0 && s + word.Length <= lower.Length)
                Offer(800 - t * 12, Range(s, word.Length));
        }

        var idx = lower.IndexOf(word, StringComparison.Ordinal);
        if (idx >= 0) Offer(600 - idx, Range(idx, word.Length));

        if (word.Length >= 3 && Subsequence(word, lower, text) is { } sub) Offer(sub.Score, sub.Positions);

        if (word.Length >= 4)
        {
            var allowed = word.Length >= 8 ? 2 : 1;
            for (var t = 0; t < starts.Count; t++)
            {
                var s = starts[t];
                var end = t + 1 < starts.Count ? starts[t + 1] : lower.Length;
                var token = lower[s..end].TrimEnd(' ', '.', '_', '-');
                if (token.Length < 3) continue;
                var d = Distance(word, token);
                if (d <= allowed) Offer(420 - d * 80, Range(s, Math.Min(token.Length, word.Length)));
                else if (token.Length > word.Length && Distance(word, token[..word.Length]) <= allowed) Offer(360 - allowed * 40, Range(s, word.Length));
            }
        }
        return best;
    }

    private static int[] Range(int start, int length) => Enumerable.Range(start, length).ToArray();

    /// <summary>Where each word of the text starts: the first letter, after a space, dot, dash or underscore, and at a lower→upper or letter→digit change.</summary>
    private static List<int> TokenStarts(string text)
    {
        var starts = new List<int>();
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsLetterOrDigit(text[i])) continue;
            if (i == 0 || !char.IsLetterOrDigit(text[i - 1])
                || (char.IsUpper(text[i]) && char.IsLower(text[i - 1]))
                || (char.IsDigit(text[i]) != char.IsDigit(text[i - 1]))) starts.Add(i);
        }
        return starts;
    }

    /// <summary>The query's letters in order inside the text, choosing the arrangement with the most word starts and unbroken runs.</summary>
    private static WordHit? Subsequence(string word, string lower, string original)
    {
        int m = word.Length, n = lower.Length;
        if (m > n) return null;
        var start = new bool[n];
        foreach (var s in TokenStarts(original)) start[s] = true;
        const int None = int.MinValue / 2;
        var score = new int[m, n]; var from = new int[m, n];
        for (var i = 0; i < m; i++)
            for (var j = 0; j < n; j++)
            {
                score[i, j] = None; from[i, j] = -1;
                if (lower[j] != word[i] || j < i) continue;
                var here = 10 + (start[j] ? 25 : 0);
                if (i == 0) { score[i, j] = here - Math.Min(j, 10); continue; }
                var bestPrev = None; var bp = -1;
                for (var k = i - 1; k < j; k++)
                {
                    if (score[i - 1, k] == None) continue;
                    var gap = j - k - 1;
                    var s = score[i - 1, k] + (gap == 0 ? 20 : -Math.Min(gap, 8) * 2);
                    if (s > bestPrev) { bestPrev = s; bp = k; }
                }
                if (bp >= 0) { score[i, j] = bestPrev + here; from[i, j] = bp; }
            }
        var endJ = -1; var top = None;
        for (var j = 0; j < n; j++) if (score[m - 1, j] > top) { top = score[m - 1, j]; endJ = j; }
        if (endJ < 0) return null;
        var pos = new int[m];
        for (int i = m - 1, j = endJ; i >= 0; j = from[i, j], i--) pos[i] = j;
        var span = pos[^1] - pos[0] + 1;
        if (span > m * 2 + 2) return null;                       // too spread out to be what was meant
        return new WordHit(Math.Min(560, 150 + top), pos);
    }

    /// <summary>Optimal string alignment distance: insert, delete, replace, or swap two neighbours (a typo like "tirm").</summary>
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }
}
