namespace NodeEditor.Presentation;

/// <summary>
/// The frequency response of FFmpeg's biquad audio filters (equalizer, bass, treble, shelves, high and low pass, band pass and reject, all-pass),
/// drawn as a graph so a band can be dragged instead of typed. Coefficients follow the standard audio-EQ cookbook formulas FFmpeg uses.
/// </summary>
public static class EqMath
{
    public const double MinHz = 20, MaxHz = 20000, GainRange = 24;
    public const double SampleRate = 48000;

    /// <summary>Q factor from FFmpeg's width and width unit (h Hertz, k kilohertz, q Q factor, o octaves, s slope).</summary>
    public static double QOf(string kind, string? widthType, double width, double frequency)
    {
        width = Math.Max(1e-6, width); frequency = Math.Max(1, frequency);
        var w0 = 2 * Math.PI * Math.Min(frequency, SampleRate / 2 - 1) / SampleRate;
        switch (widthType)
        {
            case "h": return frequency / width;
            case "k": return frequency / (width * 1000);
            case "o": return 1 / (2 * Math.Sinh(Math.Log(2) / 2 * width * w0 / Math.Sin(w0)));
            case "s": return kind is "lowshelf" or "highshelf" ? 1 / Math.Sqrt(2 * (1 / width - 1) + 2) : 1 / Math.Max(width, 1e-3);
            default: return width;
        }
    }

    /// <summary>The width in the node's own unit that gives this Q at this frequency (the inverse of <see cref="QOf"/>).</summary>
    public static double WidthOf(string kind, string? widthType, double q, double frequency)
    {
        q = Math.Max(0.01, q); frequency = Math.Max(1, frequency);
        var w0 = 2 * Math.PI * Math.Min(frequency, SampleRate / 2 - 1) / SampleRate;
        switch (widthType)
        {
            case "h": return frequency / q;
            case "k": return frequency / q / 1000;
            case "o":
                // invert numerically: octaves shrink as Q grows
                double lo = 0.001, hi = 20;
                for (var i = 0; i < 40; i++) { var mid = (lo + hi) / 2; if (QOf(kind, "o", mid, frequency) > q) lo = mid; else hi = mid; }
                return (lo + hi) / 2;
            case "s":
                if (kind is "lowshelf" or "highshelf") { var t = 1 / (q * q); return 1 / ((t - 2) / 2 + 1); }
                return 1 / q;
            default: return q;
        }
    }

    /// <summary>Gain in dB of the filter at <paramref name="hz"/>.</summary>
    public static double ResponseDb(string kind, double frequency, double q, double gainDb, double hz)
    {
        frequency = Math.Clamp(frequency, 1, SampleRate / 2 - 1);
        var w0 = 2 * Math.PI * frequency / SampleRate;
        var cos = Math.Cos(w0); var sin = Math.Sin(w0);
        var a = Math.Pow(10, gainDb / 40);
        var alpha = sin / (2 * Math.Max(q, 1e-3));
        double b0, b1, b2, a0, a1, a2;
        switch (kind)
        {
            case "peak":
                b0 = 1 + alpha * a; b1 = -2 * cos; b2 = 1 - alpha * a; a0 = 1 + alpha / a; a1 = -2 * cos; a2 = 1 - alpha / a; break;
            case "lowshelf":
            {
                var s = 2 * Math.Sqrt(a) * alpha;
                b0 = a * ((a + 1) - (a - 1) * cos + s); b1 = 2 * a * ((a - 1) - (a + 1) * cos); b2 = a * ((a + 1) - (a - 1) * cos - s);
                a0 = (a + 1) + (a - 1) * cos + s; a1 = -2 * ((a - 1) + (a + 1) * cos); a2 = (a + 1) + (a - 1) * cos - s; break;
            }
            case "highshelf":
            {
                var s = 2 * Math.Sqrt(a) * alpha;
                b0 = a * ((a + 1) + (a - 1) * cos + s); b1 = -2 * a * ((a - 1) + (a + 1) * cos); b2 = a * ((a + 1) + (a - 1) * cos - s);
                a0 = (a + 1) - (a - 1) * cos + s; a1 = 2 * ((a - 1) - (a + 1) * cos); a2 = (a + 1) - (a - 1) * cos - s; break;
            }
            case "highpass": b0 = (1 + cos) / 2; b1 = -(1 + cos); b2 = (1 + cos) / 2; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case "lowpass": b0 = (1 - cos) / 2; b1 = 1 - cos; b2 = (1 - cos) / 2; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case "bandpass": b0 = alpha; b1 = 0; b2 = -alpha; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case "bandreject": b0 = 1; b1 = -2 * cos; b2 = 1; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            default: b0 = 1 - alpha; b1 = -2 * cos; b2 = 1 + alpha; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;     // allpass: flat in level
        }
        var w = 2 * Math.PI * Math.Clamp(hz, 1, SampleRate / 2) / SampleRate;
        double c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
        double nr = b0 + b1 * c1 + b2 * c2, ni = -(b1 * s1 + b2 * s2);
        double dr = a0 + a1 * c1 + a2 * c2, di = -(a1 * s1 + a2 * s2);
        var mag = Math.Sqrt((nr * nr + ni * ni) / Math.Max(1e-30, dr * dr + di * di));
        return 20 * Math.Log10(Math.Max(mag, 1e-6));
    }

    public static bool HasGain(string kind) => kind is "peak" or "lowshelf" or "highshelf";
}
