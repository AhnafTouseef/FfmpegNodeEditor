using System.Text;
using System.Text.RegularExpressions;

namespace NodeEditor.Ffmpeg;

public enum ShellStyle
{
    /// <summary>bash / zsh / sh: single quotes.</summary>
    Posix,
    /// <summary>Windows cmd.exe: double quotes.</summary>
    WindowsCmd,
    /// <summary>PowerShell: single quotes, doubled to escape.</summary>
    PowerShell,
}

/// <summary>Turns an argument list into text a person can paste into a shell, and back.</summary>
public static class CommandLine
{
    private static readonly Regex SafePosix = new(@"^[A-Za-z0-9_@%+=:,./-]+$", RegexOptions.Compiled);
    private static readonly Regex SafeWindows = new(@"^[A-Za-z0-9_@+=:,./\\-]+$", RegexOptions.Compiled);

    public static string Format(IEnumerable<string> arguments, ShellStyle style = ShellStyle.Posix) =>
        string.Join(' ', arguments.Select(a => Quote(a, style)));

    public static string Quote(string arg, ShellStyle style)
    {
        if (arg.Length == 0) return style == ShellStyle.WindowsCmd ? "\"\"" : "''";
        switch (style)
        {
            case ShellStyle.Posix:
                return SafePosix.IsMatch(arg) ? arg : "'" + arg.Replace("'", "'\\''") + "'";
            case ShellStyle.PowerShell:
                return SafePosix.IsMatch(arg) ? arg : "'" + arg.Replace("'", "''") + "'";
            default:
                return SafeWindows.IsMatch(arg) ? arg : "\"" + arg.Replace("\"", "\\\"") + "\"";
        }
    }

    /// <summary>
    /// Splits text such as <c>-tag:v hvc1 -metadata "title=My Movie"</c> into arguments, honouring
    /// single and double quotes. Used for the "extra arguments" setting.
    /// </summary>
    public static List<string> Tokenize(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;

        var current = new StringBuilder();
        var inToken = false;
        char quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                else if (ch == '\\' && quote == '"' && i + 1 < text.Length && (text[i + 1] == '"' || text[i + 1] == '\\'))
                    current.Append(text[++i]);
                else current.Append(ch);
            }
            else if (ch is '"' or '\'') { quote = ch; inToken = true; }
            else if (char.IsWhiteSpace(ch))
            {
                if (inToken) { result.Add(current.ToString()); current.Clear(); inToken = false; }
            }
            else { current.Append(ch); inToken = true; }
        }
        if (quote != '\0') throw new FormatException("The extra arguments contain an unclosed quote.");
        if (inToken) result.Add(current.ToString());
        return result;
    }
}
