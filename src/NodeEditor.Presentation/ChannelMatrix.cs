using System.Globalization;

namespace NodeEditor.Presentation;

/// <summary>
/// The text of FFmpeg's <c>pan</c> filter ("stereo|c0=c0|c1=0.5*c0+0.5*c1") or <c>channelmap</c> map ("1|0") as a grid: one row per output channel, one
/// column per input channel, each cell a gain (pan) or one chosen input per row (channel map). Names such as FL or FR are not a grid, so they are not read.
/// </summary>
public sealed class ChannelMatrix
{
    public string Layout { get; set; } = "stereo";
    public int Inputs { get; set; }
    /// <summary>Gains: Cells[output][input]. For a channel map each row has exactly one 1.</summary>
    public double[][] Cells { get; set; } = Array.Empty<double[]>();
    public int Outputs => Cells.Length;
    public bool IsMap { get; init; }

    public static readonly (string Name, int Channels)[] Layouts =
    {
        ("mono", 1), ("stereo", 2), ("2.1", 3), ("3.0", 3), ("quad", 4), ("4.0", 4), ("5.0", 5), ("5.1", 6), ("6.1", 7), ("7.1", 8),
    };

    public static int ChannelsOf(string layout) => Layouts.Where(l => l.Name == layout).Select(l => l.Channels).FirstOrDefault();
    public static string LayoutFor(int channels) => Layouts.FirstOrDefault(l => l.Channels == channels).Name ?? "stereo";

    public static ChannelMatrix New(int outputs, int inputs, bool map)
    {
        var m = new ChannelMatrix { Inputs = inputs, IsMap = map, Layout = LayoutFor(outputs), Cells = new double[outputs][] };
        for (var o = 0; o < outputs; o++) { m.Cells[o] = new double[inputs]; if (o < inputs) m.Cells[o][o] = 1; }
        return m;
    }

    /// <summary>Reads a pan argument text; null when it is not a plain list of channel mixes.</summary>
    public static ChannelMatrix? ParsePan(string? text, int inputs)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('|');
        var layout = parts[0].Trim();
        var outputs = ChannelsOf(layout);
        if (outputs == 0 || parts.Length - 1 != outputs) return null;
        var cells = new double[outputs][];
        var maxIn = Math.Max(1, inputs);
        var rows = new List<Dictionary<int, double>>();
        for (var o = 0; o < outputs; o++)
        {
            var row = parts[o + 1].Trim();
            var eq = row.IndexOf('=');
            if (eq < 0 || row[..eq].Trim() != "c" + o) return null;              // the rows must be c0, c1… in order
            var gains = new Dictionary<int, double>();
            if (!ParseSum(row[(eq + 1)..], gains)) return null;
            rows.Add(gains);
            foreach (var k in gains.Keys) maxIn = Math.Max(maxIn, k + 1);
        }
        for (var o = 0; o < outputs; o++)
        {
            cells[o] = new double[maxIn];
            foreach (var (k, g) in rows[o]) cells[o][k] = g;
        }
        return new ChannelMatrix { Layout = layout, Inputs = maxIn, Cells = cells };
    }

    private static bool ParseSum(string text, Dictionary<int, double> gains)
    {
        var s = text.Replace(" ", "");
        if (s.Length == 0) return false;
        var i = 0; var sign = 1.0;
        while (i < s.Length)
        {
            if (s[i] == '+') { sign = 1; i++; } else if (s[i] == '-') { sign = -1; i++; }
            var end = i;
            while (end < s.Length && s[end] != '+' && s[end] != '-') end++;
            var term = s[i..end];
            if (term.Length == 0) return false;
            double gain = 1; int channel;
            var star = term.IndexOf('*');
            string chText;
            if (star >= 0)
            {
                // coefficient*cN  or  cN*coefficient
                var left = term[..star]; var right = term[(star + 1)..];
                if (left.StartsWith('c') && double.TryParse(right, NumberStyles.Float, CultureInfo.InvariantCulture, out gain)) chText = left;
                else if (right.StartsWith('c') && double.TryParse(left, NumberStyles.Float, CultureInfo.InvariantCulture, out gain)) chText = right;
                else return false;
            }
            else if (term.StartsWith('c')) chText = term;
            else if (double.TryParse(term, NumberStyles.Float, CultureInfo.InvariantCulture, out var zero) && zero == 0) { i = end; sign = 1; continue; }
            else return false;
            if (!chText.StartsWith('c') || !int.TryParse(chText.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out channel)) return false;
            gains[channel] = gains.GetValueOrDefault(channel) + sign * gain;
            i = end; sign = 1;
        }
        return true;
    }

    /// <summary>The pan argument text for this grid.</summary>
    public string FormatPan()
    {
        var rows = new List<string>();
        for (var o = 0; o < Outputs; o++)
        {
            var terms = new List<string>();
            for (var i = 0; i < Cells[o].Length; i++)
            {
                var g = Math.Round(Cells[o][i], 3);
                if (g == 0) continue;
                var body = g == 1 ? "c" + i : g == -1 ? "-c" + i : G(g) + "*c" + i;
                terms.Add(body);
            }
            var sum = terms.Count == 0 ? "0*c0" : string.Join("+", terms).Replace("+-", "-");
            rows.Add($"c{o}={sum}");
        }
        return Layout + "|" + string.Join("|", rows);
    }

    private static string G(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Reads a channel map ("1|0"): one input number per output; null when it holds channel names.</summary>
    public static ChannelMatrix? ParseMap(string? text, string? layout, int inputs)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('|').Select(p => p.Trim()).ToList();
        var chosen = new List<int>();
        foreach (var p in parts) { if (!int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return null; chosen.Add(n); }
        var width = Math.Max(Math.Max(1, inputs), chosen.Max() + 1);
        var m = new ChannelMatrix { IsMap = true, Inputs = width, Layout = string.IsNullOrWhiteSpace(layout) ? LayoutFor(chosen.Count) : layout.Trim(), Cells = new double[chosen.Count][] };
        for (var o = 0; o < chosen.Count; o++) { m.Cells[o] = new double[width]; m.Cells[o][chosen[o]] = 1; }
        return m;
    }

    public string FormatMap() => string.Join("|", Cells.Select(r => Math.Max(0, Array.IndexOf(r, r.Max())).ToString(CultureInfo.InvariantCulture)));

    /// <summary>Switches one cell. For a channel map the row picks exactly this input.</summary>
    public void Toggle(int output, int input)
    {
        if (IsMap) { Array.Clear(Cells[output]); Cells[output][input] = 1; return; }
        Cells[output][input] = Cells[output][input] == 0 ? 1 : 0;
    }

    public void SetGain(int output, int input, double gain) { if (!IsMap) Cells[output][input] = Math.Round(Math.Clamp(gain, -4, 4), 3); }

    public void Resize(int outputs, int inputs)
    {
        var cells = new double[outputs][];
        for (var o = 0; o < outputs; o++)
        {
            cells[o] = new double[inputs];
            if (o < Cells.Length) Array.Copy(Cells[o], cells[o], Math.Min(inputs, Cells[o].Length));
            else if (o < inputs) cells[o][o] = 1;
            if (IsMap && cells[o].All(v => v == 0)) cells[o][Math.Min(o, inputs - 1)] = 1;
        }
        Cells = cells; Inputs = inputs; Layout = LayoutFor(outputs);
    }
}
