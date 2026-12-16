using System.Text;

namespace NodeEditor.Ffmpeg;

/// <summary>
/// Escaping for text that goes into a filtergraph. FFmpeg reads a filter option value twice: once when it
/// splits the graph into filters (special characters: <c>\ ' [ ] , ;</c>) and once when it splits a filter's
/// options (special characters: <c>\ ' :</c>). A value therefore has to be escaped for the options level first
/// and then for the graph level.
/// </summary>
public static class FilterText
{
    public static string Escape(string value) => Level2(Level1(value));

    private static string Level1(string s) => Prefix(s, "\\':");
    private static string Level2(string s) => Prefix(s, "\\'[],;");

    private static string Prefix(string s, string special)
    {
        var sb = new StringBuilder(s.Length + 8);
        foreach (var ch in s)
        {
            if (special.Contains(ch)) sb.Append('\\');
            sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>A file path as an option value (Windows drive colons and backslashes included).</summary>
    public static string Path(string path) => Escape(path.Replace('\\', '/'));

    /// <summary>An expression such as <c>between(t,2,5)</c> inside an <c>enable=</c> option.</summary>
    public static string Expression(string expression) => Escape(expression);
}
