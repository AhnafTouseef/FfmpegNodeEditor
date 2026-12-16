using System.Globalization;

namespace NodeEditor.Media;

/// <summary>
/// Parses and formats time positions the way people type them: <c>12</c>, <c>12.5</c>, <c>1:02</c>,
/// <c>0:01:02.250</c>. Always culture-invariant.
/// </summary>
public static class TimeSpec
{
    public static bool TryParseSeconds(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split(':');
        if (parts.Length > 3) return false;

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
}
