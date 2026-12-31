using System.Globalization;

namespace NodeEditor.Presentation;

/// <summary>
/// Tone curves as FFmpeg's <c>curves</c> filter reads them: points written <c>x/y</c> and separated by spaces, both between 0 and 1, joined by a smooth
/// curve (natural cubic spline, or the gentler monotonic "pchip"), held flat before the first point and after the last.
/// </summary>
public static class CurveMath
{
    public static readonly (double X, double Y)[] Straight = { (0, 0), (1, 1) };

    /// <summary>The points in the text, sorted by x; the straight line when the text is empty; null when the text is not a list of x/y pairs.</summary>
    public static List<(double X, double Y)>? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Straight.ToList();
        var points = new List<(double X, double Y)>();
        foreach (var part in text.Split(new[] { ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var halves = part.Split('/');
            if (halves.Length != 2 || !double.TryParse(halves[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !double.TryParse(halves[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                || x is < 0 or > 1 || y is < 0 or > 1 || double.IsNaN(x) || double.IsNaN(y)) return null;
            points.Add((x, y));
        }
        return points.OrderBy(p => p.X).ToList();
    }

    /// <summary>The text for the points: empty for the straight line (what FFmpeg does without it), otherwise <c>x/y</c> pairs with at most four decimals.</summary>
    public static string Format(IReadOnlyList<(double X, double Y)> points)
    {
        var rounded = points.OrderBy(p => p.X).Select(p => (X: Math.Round(Math.Clamp(p.X, 0, 1), 4), Y: Math.Round(Math.Clamp(p.Y, 0, 1), 4))).ToList();
        if (rounded.Count == 2 && rounded[0] == (0, 0) && rounded[1] == (1, 1)) return "";
        return string.Join(" ", rounded.Select(p => p.X.ToString("0.####", CultureInfo.InvariantCulture) + "/" + p.Y.ToString("0.####", CultureInfo.InvariantCulture)));
    }

    /// <summary>The curve's output (0..1) at <paramref name="x"/>.</summary>
    public static double At(IReadOnlyList<(double X, double Y)> points, double x, bool pchip = false)
    {
        if (points.Count == 0) return x;
        if (points.Count == 1) return Math.Clamp(points[0].Y, 0, 1);
        return Math.Clamp(Evaluator(points, pchip)(x), 0, 1);
    }

    /// <summary>The curve sampled at <paramref name="count"/> evenly spaced x values from 0 to 1 (for drawing).</summary>
    public static double[] Sample(IReadOnlyList<(double X, double Y)> points, int count, bool pchip = false)
    {
        var result = new double[count];
        if (points.Count == 0) { for (var i = 0; i < count; i++) result[i] = i / (double)(count - 1); return result; }
        if (points.Count == 1) { Array.Fill(result, Math.Clamp(points[0].Y, 0, 1)); return result; }
        var f = Evaluator(points, pchip);
        for (var i = 0; i < count; i++) result[i] = Math.Clamp(f(i / (double)(count - 1)), 0, 1);
        return result;
    }

    private static Func<double, double> Evaluator(IReadOnlyList<(double X, double Y)> pts, bool pchip)
    {
        var n = pts.Count;
        var xs = pts.Select(p => p.X).ToArray(); var ys = pts.Select(p => p.Y).ToArray();
        // equal x values would divide by zero: nudge them apart the way a user dragging past a neighbour would never see
        for (var i = 1; i < n; i++) if (xs[i] <= xs[i - 1]) xs[i] = xs[i - 1] + 1e-6;
        if (n == 2) return x => x <= xs[0] ? ys[0] : x >= xs[1] ? ys[1] : ys[0] + (ys[1] - ys[0]) * (x - xs[0]) / (xs[1] - xs[0]);
        var slopes = pchip ? PchipSlopes(xs, ys) : null;
        var second = pchip ? null : NaturalSecondDerivatives(xs, ys);
        return x =>
        {
            if (x <= xs[0]) return ys[0];
            if (x >= xs[n - 1]) return ys[n - 1];
            var i = Array.FindLastIndex(xs, v => v <= x);
            if (i >= n - 1) i = n - 2;
            var h = xs[i + 1] - xs[i];
            if (pchip)
            {
                var t = (x - xs[i]) / h;
                var t2 = t * t; var t3 = t2 * t;
                return (2 * t3 - 3 * t2 + 1) * ys[i] + (t3 - 2 * t2 + t) * h * slopes![i] + (-2 * t3 + 3 * t2) * ys[i + 1] + (t3 - t2) * h * slopes[i + 1];
            }
            var a = (xs[i + 1] - x) / h; var b = (x - xs[i]) / h;
            return a * ys[i] + b * ys[i + 1] + ((a * a * a - a) * second![i] + (b * b * b - b) * second[i + 1]) * h * h / 6;
        };
    }

    private static double[] NaturalSecondDerivatives(double[] x, double[] y)
    {
        var n = x.Length; var y2 = new double[n]; var u = new double[n];
        for (var i = 1; i < n - 1; i++)
        {
            var sig = (x[i] - x[i - 1]) / (x[i + 1] - x[i - 1]);
            var p = sig * y2[i - 1] + 2;
            y2[i] = (sig - 1) / p;
            var d = (y[i + 1] - y[i]) / (x[i + 1] - x[i]) - (y[i] - y[i - 1]) / (x[i] - x[i - 1]);
            u[i] = (6 * d / (x[i + 1] - x[i - 1]) - sig * u[i - 1]) / p;
        }
        for (var k = n - 2; k >= 0; k--) y2[k] = y2[k] * y2[k + 1] + u[k];
        return y2;
    }

    private static double[] PchipSlopes(double[] x, double[] y)
    {
        var n = x.Length; var d = new double[n]; var delta = new double[n - 1]; var h = new double[n - 1];
        for (var i = 0; i < n - 1; i++) { h[i] = x[i + 1] - x[i]; delta[i] = (y[i + 1] - y[i]) / h[i]; }
        for (var i = 1; i < n - 1; i++)
        {
            if (delta[i - 1] * delta[i] <= 0) d[i] = 0;
            else
            {
                var w1 = 2 * h[i] + h[i - 1]; var w2 = h[i] + 2 * h[i - 1];
                d[i] = (w1 + w2) / (w1 / delta[i - 1] + w2 / delta[i]);
            }
        }
        d[0] = EndSlope(h[0], h[1], delta[0], delta[1]); d[n - 1] = EndSlope(h[n - 2], h[n - 3], delta[n - 2], delta[n - 3]);
        return d;
    }

    private static double EndSlope(double h0, double h1, double d0, double d1)
    {
        var s = ((2 * h0 + h1) * d0 - h0 * d1) / (h0 + h1);
        if (Math.Sign(s) != Math.Sign(d0)) return 0;
        if (Math.Sign(d0) != Math.Sign(d1) && Math.Abs(s) > 3 * Math.Abs(d0)) return 3 * d0;
        return s;
    }
}
