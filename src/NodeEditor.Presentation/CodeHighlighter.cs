using System.Text;
using System.Text.RegularExpressions;
using NodeEditor.Ffmpeg;

namespace NodeEditor.Presentation;

public enum CodeTokenKind { Plain, Comment, Program, Flag, Value, Number, Path, Placeholder, Filter, Key, Label, Punct }

/// <summary>A piece of command text and what it is, so the view can colour it. Joining the tokens of a text gives the text back exactly.</summary>
public readonly record struct CodeToken(CodeTokenKind Kind, string Text);

/// <summary>
/// Splits an FFmpeg command line into coloured pieces: the program, flags, numbers, paths, placeholders and, inside
/// <c>-filter_complex</c>, filter names, option names and stream labels. Pure text in, tokens out; no UI.
/// </summary>
public static class CodeHighlighter
{
    private static readonly Regex PlaceholderRx = new(@"<[A-Z][A-Z0-9_]*>", RegexOptions.Compiled);
    private static readonly Regex NumberRx = new(@"^-?\d+([.:]\d+)*(\.\d+)?[kKmMgG]?$", RegexOptions.Compiled);
    private static readonly Regex PathRx = new(@"[/\\]|\.[A-Za-z0-9]{2,5}$", RegexOptions.Compiled);
    private static readonly HashSet<string> FilterFlags = new(StringComparer.Ordinal)
        { "-filter_complex", "-lavfi", "-vf", "-af", "-filter", "-filter:v", "-filter:a", "-filter_complex_script" };

    public static List<CodeToken> Tokenize(string text, ShellStyle style = ShellStyle.Posix)
    {
        var tokens = new List<CodeToken>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) tokens.Add(new CodeToken(CodeTokenKind.Plain, "\n"));
            var line = lines[i];
            if (line.TrimStart().StartsWith('#')) { if (line.Length > 0) tokens.Add(new CodeToken(CodeTokenKind.Comment, line)); }
            else Command(line, style, tokens);
        }
        return tokens;
    }

    // ---- one command line: split into words (keeping their quotes and the spaces between), then colour each word

    private static void Command(string line, ShellStyle style, List<CodeToken> output)
    {
        var words = Split(line, style);
        var first = true;
        string? previous = null;
        foreach (var (isSpace, raw) in words)
        {
            if (isSpace) { output.Add(new CodeToken(CodeTokenKind.Plain, raw)); continue; }
            if (first) { Emit(output, CodeTokenKind.Program, raw); first = false; previous = raw; continue; }
            if (previous is not null && FilterFlags.Contains(previous)) FilterGraph(raw, output);
            else Word(raw, output);
            previous = Unquote(raw);
        }
    }

    private static List<(bool Space, string Raw)> Split(string line, ShellStyle style)
    {
        var result = new List<(bool, string)>();
        var current = new StringBuilder();
        char quote = '\0';
        void Flush(bool space) { if (current.Length > 0) { result.Add((space, current.ToString())); current.Clear(); } }
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quote != '\0')
            {
                current.Append(ch);
                if (ch == quote) quote = '\0';
                continue;
            }
            if (ch is '\'' or '"') { if (current.Length > 0 && char.IsWhiteSpace(current[0])) Flush(true); quote = ch; current.Append(ch); continue; }
            if (style == ShellStyle.Posix && ch == '\\' && i + 1 < line.Length && line[i + 1] == '\'')
            {
                if (current.Length > 0 && char.IsWhiteSpace(current[0])) Flush(true);
                current.Append(ch).Append(line[++i]);                              // the \' of '\'' stays inside the word
                continue;
            }
            var space = char.IsWhiteSpace(ch);
            if (current.Length > 0 && char.IsWhiteSpace(current[0]) != space) Flush(char.IsWhiteSpace(current[0]));
            current.Append(ch);
        }
        Flush(current.Length > 0 && char.IsWhiteSpace(current[0]));
        return result;
    }

    private static string Unquote(string raw) =>
        raw.Length >= 2 && raw[0] is '\'' or '"' && raw[^1] == raw[0] ? raw[1..^1] : raw;

    private static void Word(string raw, List<CodeToken> output)
    {
        var inner = Unquote(raw);
        var quoted = inner.Length != raw.Length;
        CodeTokenKind kind;
        if (!quoted && inner.StartsWith('-') && inner.Length > 1 && !char.IsDigit(inner[1]) && inner[1] != '.') kind = CodeTokenKind.Flag;
        else if (NumberRx.IsMatch(inner)) kind = CodeTokenKind.Number;
        else if (inner.StartsWith('[') && inner.EndsWith(']')) kind = CodeTokenKind.Label;
        else if (PathRx.IsMatch(inner) || PlaceholderRx.IsMatch(inner)) kind = CodeTokenKind.Path;
        else kind = CodeTokenKind.Value;

        if (quoted) output.Add(new CodeToken(CodeTokenKind.Punct, raw[..1]));
        Emit(output, kind, inner);
        if (quoted) output.Add(new CodeToken(CodeTokenKind.Punct, raw[^1..]));
    }

    /// <summary>Adds <paramref name="text"/> as one token, except that &lt;PLACEHOLDERS&gt; inside it become their own tokens.</summary>
    private static void Emit(List<CodeToken> output, CodeTokenKind kind, string text)
    {
        var at = 0;
        foreach (Match m in PlaceholderRx.Matches(text))
        {
            if (m.Index > at) output.Add(new CodeToken(kind, text[at..m.Index]));
            output.Add(new CodeToken(CodeTokenKind.Placeholder, m.Value));
            at = m.Index + m.Length;
        }
        if (at < text.Length) output.Add(new CodeToken(kind, text[at..]));
    }

    // ---- a filter graph:  [0:v]trim=start=1:end=3,setpts=PTS-STARTPTS[v1];[v1]scale=1280:-2[out]

    private static void FilterGraph(string raw, List<CodeToken> output)
    {
        var inner = Unquote(raw);
        var quoted = inner.Length != raw.Length;
        if (quoted) output.Add(new CodeToken(CodeTokenKind.Punct, raw[..1]));

        var i = 0;
        var atStart = true;          // the next identifier is a filter name
        var literal = false;         // inside a '…' quoted option value (filter-level quotes)
        void Add(CodeTokenKind k, string t) { if (t.Length > 0) output.Add(new CodeToken(k, t)); }

        while (i < inner.Length)
        {
            var ch = inner[i];
            if (literal)
            {
                var j = i;
                while (j < inner.Length && inner[j] != '\'') { if (inner[j] == '\\' && j + 1 < inner.Length) j++; j++; }
                Add(CodeTokenKind.Value, inner[i..Math.Min(j, inner.Length)]);
                i = Math.Min(j, inner.Length);
                if (i < inner.Length) { Add(CodeTokenKind.Punct, "'"); i++; }
                literal = false;
                continue;
            }
            if (ch == '[')
            {
                var j = inner.IndexOf(']', i);
                if (j < 0) j = inner.Length - 1;
                Add(CodeTokenKind.Label, inner[i..(j + 1)]);
                i = j + 1;
                continue;
            }
            if (ch is ';' or ',') { Add(CodeTokenKind.Punct, ch.ToString()); atStart = true; i++; continue; }
            if (ch is ':' or '=') { Add(CodeTokenKind.Punct, ch.ToString()); i++; continue; }
            if (ch == '\'') { Add(CodeTokenKind.Punct, "'"); i++; literal = true; continue; }
            if (ch == '\\' && i + 1 < inner.Length) { Add(CodeTokenKind.Value, inner.Substring(i, 2)); i += 2; continue; }
            if (char.IsWhiteSpace(ch)) { Add(CodeTokenKind.Plain, ch.ToString()); i++; continue; }

            // a run of ordinary characters
            var k2 = i;
            while (k2 < inner.Length && inner[k2] is not ('[' or ';' or ',' or ':' or '=' or '\'' or '\\') && !char.IsWhiteSpace(inner[k2])) k2++;
            var run = inner[i..k2];
            i = k2;
            var nextIsEquals = i < inner.Length && inner[i] == '=';
            if (atStart) { Add(CodeTokenKind.Filter, run); atStart = false; }
            else if (nextIsEquals) Add(CodeTokenKind.Key, run);
            else if (NumberRx.IsMatch(run)) Add(CodeTokenKind.Number, run);
            else Emit(output, CodeTokenKind.Value, run);
        }
        if (quoted) output.Add(new CodeToken(CodeTokenKind.Punct, raw[^1..]));
    }
}
