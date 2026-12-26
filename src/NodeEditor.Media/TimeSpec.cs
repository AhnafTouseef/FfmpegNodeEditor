using System.Globalization;

namespace NodeEditor.Media;

/// <summary>How a time is written out: with milliseconds (<c>00:01:02.250</c>) or with frames at the end (<c>00:01:02:06</c>, which needs a frame rate).</summary>
public enum TimecodeStyle { Milliseconds, Frames }

/// <summary>
/// Parses and formats time positions the way people type them: <c>12</c>, <c>12.5</c>, <c>1:02</c>,
/// <c>0:01:02.250</c>, and with a frame rate also <c>0:01:02:06</c> (the last number is frames). Always culture-invariant.
/// </summary>
public static class TimeSpec
{
    public static bool TryParseSeconds(string? text, out double seconds) => TryParseSeconds(text, null, out seconds);

    /// <summary>
    /// Like <see cref="TryParseSeconds(string?, out double)"/>, and a fourth part is read as frames when <paramref name="fps"/> is known
    /// (<c>1:02:03:12</c> is 1 h 2 min 3 s and 12 frames). Without a frame rate a four-part time cannot be read.
    /// </summary>
    public static bool TryParseSeconds(string? text, double? fps, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split(':');
        if (parts.Length > 4) return false;
        if (parts.Length == 4)
        {
            if (fps is not > 0) return false;
            if (!int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var frames)) return false;
            if (!TryParseSeconds(string.Join(':', parts[..3]), null, out var whole)) return false;
            seconds = whole + frames / fps.Value;
            return true;
        }

        double total = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var isLast = i == parts.Length - 1;
            var style = isLast ? NumberStyles.Float : NumberStyles.None; // only seconds may have a fraction
            if (!double.TryParse(parts[i], style, CultureInfo.InvariantCulture, out var value)) return false;
            if (value < 0 || double.IsNaN(value) || double.IsInfinity(value)) return false;
            total = total * 60 + value;
        }
        seconds = total;
        return true;
    }

    /// <summary>Formats seconds for use inside an FFmpeg filter argument, e.g. <c>12.5</c>.</summary>
    public static string ToFilterNumber(double seconds)
        => seconds.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>
    /// Writes a time as hours:minutes:seconds. <see cref="TimecodeStyle.Milliseconds"/> gives <c>01:02:03.250</c>; <see cref="TimecodeStyle.Frames"/>
    /// gives <c>01:02:03:06</c> when a frame rate is known (and falls back to milliseconds when it is not).
    /// </summary>
    public static string Format(double seconds, TimecodeStyle style = TimecodeStyle.Milliseconds, double? fps = null)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds)) seconds = 0;
        var negative = seconds < 0; seconds = Math.Abs(seconds);
        string text;
        if (style == TimecodeStyle.Frames && fps is > 0)
        {
            var total = (long)Math.Round(seconds * fps.Value);
            var frameRate = Math.Max(1, (long)Math.Round(fps.Value));
            var frames = total % frameRate; var wholeSeconds = total / frameRate;
            text = $"{wholeSeconds / 3600:00}:{wholeSeconds / 60 % 60:00}:{wholeSeconds % 60:00}:{frames:00}";
        }
        else
        {
            var ms = (long)Math.Round(seconds * 1000);
            text = $"{ms / 3_600_000:00}:{ms / 60_000 % 60:00}:{ms / 1000 % 60:00}.{ms % 1000:000}";
        }
        return negative ? "-" + text : text;
    }
}
