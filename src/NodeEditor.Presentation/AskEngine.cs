using System.Diagnostics;
using System.Text;
using NodeEditor.Core.Documentation;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Nodes;
using NodeEditor.Core.Sockets;
using NodeEditor.Core.Validation;
using NodeEditor.Ffmpeg;

namespace NodeEditor.Presentation;

public sealed record AskSection(string Heading, string Body);

public sealed record AskAnswer(string Title, IReadOnlyList<AskSection> Sections)
{
    public string AsText() => Title + "\n\n" + string.Join("\n\n", Sections.Select(s => s.Heading.Length == 0 ? s.Body : $"{s.Heading}\n{s.Body}"));
}

/// <summary>
/// Answers "why" and "what if" questions about the current workflow. Nothing here is invented: explanations come from
/// the documentation catalog, claims about the installed FFmpeg come from asking that FFmpeg, and "what happens if" is
/// answered by really compiling the workflow both ways and comparing the commands.
/// </summary>
public sealed class AskEngine
{
    private readonly CanvasViewModel _canvas;
    private readonly Func<string?> _ffmpegPath;

    public AskEngine(CanvasViewModel canvas, Func<string?> ffmpegPath) { _canvas = canvas; _ffmpegPath = ffmpegPath; }

    private HelpService Help => _canvas.Help;

    // ------------------------------------------------------------------ helpers

    private (NodeInstance Node, NodeDefinition Def)? Resolve(Guid nodeId)
    {
        var node = _canvas.Workflow.FindNode(nodeId);
        var def = node is null ? null : _canvas.Catalog.Find(node.TypeId);
        return node is null || def is null ? null : (node, def);
    }

    private static string DisplayValue(SettingDefinition s, object? value)
    {
        var text = value?.ToString() ?? "";
        return s.Choices?.FirstOrDefault(c => c.Value == text)?.Label ?? text;
    }

    private static string Describe(DocumentationEntry? e)
    {
        if (e is null) return "";
        var sb = new StringBuilder(e.Quick);
        if (!string.IsNullOrWhiteSpace(e.What)) sb.Append("\n").Append(e.What);
        if (!string.IsNullOrWhiteSpace(e.Why)) sb.Append("\nWhy it matters: ").Append(e.Why);
        if (!string.IsNullOrWhiteSpace(e.WhenToUse)) sb.Append("\nWhen to use it: ").Append(e.WhenToUse);
        foreach (var l in e.Limitations) sb.Append("\nLimitation: ").Append(l);
        return sb.ToString();
    }

    private string ChoiceText(SettingDefinition setting, string value)
    {
        var choice = setting.Choices?.FirstOrDefault(c => c.Value == value);
        var entry = setting.ChoiceDocId(value) is { } id ? Help.Find(id) : null;
        var text = Describe(entry);
        if (text.Length == 0) text = choice?.Help ?? "";
        return text.Length == 0 ? "No explanation is written for this option yet." : text;
    }

    /// <summary>Converts text typed or picked in the UI to the kind of value a setting stores.</summary>
    public static object? ParseValue(SettingDefinition s, string text) => s.Kind switch
    {
        SettingKind.Integer => long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var l) ? l : text,
        SettingKind.Number => double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : text,
        SettingKind.Boolean => string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) || text == "1",
        _ => text,
    };

    private CompileResult CompileWith(Guid nodeId, string settingId, object? value)
    {
        var copy = WorkflowSerializer.FromJson(WorkflowSerializer.ToJson(_canvas.Workflow));
        var node = copy.FindNode(nodeId);
        if (node is not null) node.Settings[settingId] = SettingValue.Normalize(value);
        return new FfmpegCompiler(_canvas.Catalog).Compile(copy, new CompileOptions { Media = _canvas.Environment.Media, Capabilities = _canvas.Environment.Capabilities });
    }

    // ------------------------------------------------------------------ why this codec

    public async Task<AskAnswer> WhyCodecAsync(Guid nodeId, string? settingId = null, CancellationToken ct = default)
    {
        if (Resolve(nodeId) is not { } r) return new AskAnswer("Why this codec?", new[] { new AskSection("", "Select a node first.") });
        var (node, def) = r;
        var setting = def.Settings.FirstOrDefault(s => settingId is not null ? s.Id == settingId : s.ChoiceGroup is { } g && g.EndsWith("codec"))
                      ?? def.Settings.FirstOrDefault(s => s.ChoiceGroup is { } g && g.EndsWith("codec"));
        var title = $"Why this codec? ({node.Label ?? def.DisplayName})";
        if (setting is null)
            return new AskAnswer(title, new[] { new AskSection("", $"{def.DisplayName} has no codec setting. Select an Encode Video, Encode Audio, Export Clip or Mux node, or one of the audio/image/stream output nodes with a codec choice.") });

        var value = _canvas.Catalog.Settings(node).String(setting.Id);
        var sections = new List<AskSection>
        {
            new($"The codec chosen: {DisplayValue(setting, value)}", ChoiceText(setting, value)),
        };

        if (Help.EncoderAvailability(value) is { } availability) sections.Add(new("Is it available?", availability));

        var report = _canvas.Report.ForNode(nodeId).ToList();
        sections.Add(new("What the checks say about this choice",
            report.Count == 0 ? "No problems are reported for this node in the current workflow."
                              : string.Join("\n", report.Select(d => $"{d.Severity}: {d.Message}" + (d.Hint is null ? "" : "  " + d.Hint)))));

        var others = setting.Choices?.Where(c => c.Value != value).ToList();
        if (others is { Count: > 0 })
            sections.Add(new("The other choices", string.Join("\n", others.Select(c => $"{c.Label}: " + FirstSentence(ChoiceText(setting, c.Value))))));

        if (await EncoderFactsAsync(value, ct) is { } facts)
            sections.Add(new("What your FFmpeg reports about this encoder", facts));
        else if (_ffmpegPath() is null)
            sections.Add(new("What your FFmpeg reports about this encoder", "FFmpeg was not found on this computer, so it could not be asked."));

        return new AskAnswer(title, sections);
    }

    private static string FirstSentence(string text)
    {
        var line = text.Split('\n')[0];
        return line;
    }

    /// <summary>Asks the installed FFmpeg about an encoder (<c>ffmpeg -h encoder=NAME</c>). Null when it cannot be asked or does not know it.</summary>
    public async Task<string?> EncoderFactsAsync(string encoder, CancellationToken ct = default)
    {
        var ffmpeg = _ffmpegPath();
        if (ffmpeg is null || encoder.Length == 0 || encoder.Any(c => !(char.IsLetterOrDigit(c) || c is '_' or '-' or '.'))) return null;
        try
        {
            var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-hide_banner", "-h", $"encoder={encoder}" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var outTask = p.StandardOutput.ReadToEndAsync(timeout.Token);
            var errTask = p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            var text = (await outTask) + (await errTask);
            var keep = new List<string>();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith("Encoder ") || line.StartsWith("General capabilities") || line.StartsWith("Threading capabilities")
                    || line.StartsWith("Supported pixel formats") || line.StartsWith("Supported sample formats") || line.StartsWith("Supported hardware")
                    || line.StartsWith("Supported framerates") || line.StartsWith("Supported channel layouts") || line.StartsWith("Supported sample rates"))
                    keep.Add(line);
                if (line.StartsWith("Codec '") && line.Contains("is not recognized")) return null;
            }
            return keep.Count == 0 ? null : string.Join("\n", keep);
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ why is this connection incompatible

    public AskAnswer WhyIncompatible(PortViewModel a, PortViewModel b)
    {
        var title = "Why is this connection incompatible?";
        if (a.IsInput == b.IsInput)
            return new AskAnswer(title, new[] { new AskSection("", a.IsInput
                ? "Both of these are inputs. A connection always runs from an output (right side of a node) to an input (left side)."
                : "Both of these are outputs. A connection always runs from an output (right side of a node) to an input (left side).") });

        var (from, to) = a.IsInput ? (b, a) : (a, b);
        var sections = new List<AskSection>();
        if (from.Owner == to.Owner)
            return new AskAnswer(title, new[] { new AskSection("", "A node cannot be connected to itself.") });

        var compat = SocketCompatibility.Check(from.Type, to.Type);
        var bridge = _canvas.Editor.FindBridge(from.Owner.Id, from.Id, to.Owner.Id, to.Id);
        var heading = $"{from.Owner.Title} · {from.Name}  →  {to.Owner.Title} · {to.Name}";

        if (compat.IsCompatible)
        {
            var feedback = _canvas.Evaluate(from, to);
            sections.Add(new(heading, feedback.CanConnect
                ? "These two can be connected." + (feedback.Hint is null ? "" : "  " + feedback.Hint)
                : feedback.Message + (feedback.Hint is null ? "" : "  " + feedback.Hint)));
        }
        else
        {
            var (message, hint) = Explanations.ForConnection(compat, from.Type, to.Type, from.Owner.Title, from.Name, to.Owner.Title, to.Name);
            sections.Add(new(heading, message));
            sections.Add(new("What to do", bridge is null ? hint
                : $"Just drag the connection onto the socket: a '{bridge.DisplayName}' node is added between them automatically. {hint}"));
        }

        sections.Add(new($"What '{from.Name}' carries", SocketText(from.Type)));
        sections.Add(new($"What '{to.Name}' expects", SocketText(to.Type)));
        return new AskAnswer(title, sections);
    }

    private string SocketText(SocketType type)
    {
        var entry = Help.Find($"socket/{type.Id}");
        return entry is null ? type.DisplayName : $"{type.DisplayName}. {Describe(entry)}";
    }

    // ------------------------------------------------------------------ difference between two options / what if

    public AskAnswer CompareOptions(Guid nodeId, string settingId, string valueA, string valueB)
    {
        if (Resolve(nodeId) is not { } r) return new AskAnswer("Difference between two options", new[] { new AskSection("", "Select a node first.") });
        var (node, def) = r;
        var setting = def.Settings.FirstOrDefault(s => s.Id == settingId);
        if (setting is null) return new AskAnswer("Difference between two options", new[] { new AskSection("", "Choose a setting first.") });

        var title = $"Difference between '{DisplayValue(setting, valueA)}' and '{DisplayValue(setting, valueB)}' ({setting.DisplayName})";
        var sections = new List<AskSection>();
        if (valueA == valueB) { sections.Add(new("", "These are the same option.")); return new AskAnswer(title, sections); }

        sections.Add(new($"A: {DisplayValue(setting, valueA)}", ChoiceText(setting, valueA)));
        sections.Add(new($"B: {DisplayValue(setting, valueB)}", ChoiceText(setting, valueB)));
        foreach (var (label, v) in new[] { ("A", valueA), ("B", valueB) })
            if (setting.ChoiceGroup is { } g && g.EndsWith("codec") && Help.EncoderAvailability(v) is { } note) sections.Add(new($"{label}: is it available?", note));

        var a = CompileWith(nodeId, settingId, ParseValue(setting, valueA));
        var b = CompileWith(nodeId, settingId, ParseValue(setting, valueB));
        sections.Add(new("What FFmpeg is asked to do differently", Delta(a, b, "A", "B")));
        return new AskAnswer(title, sections);
    }

    public AskAnswer WhatIf(Guid nodeId, string settingId, string newValueText)
    {
        var title = "What happens if I change this setting?";
        if (Resolve(nodeId) is not { } r) return new AskAnswer(title, new[] { new AskSection("", "Select a node first.") });
        var (node, def) = r;
        var setting = def.Settings.FirstOrDefault(s => s.Id == settingId);
        if (setting is null) return new AskAnswer(title, new[] { new AskSection("", "Choose a setting first.") });

        var current = _canvas.Catalog.Settings(node).Raw(settingId)?.ToString() ?? setting.Default?.ToString() ?? "";
        title = $"What happens if {setting.DisplayName} changes from '{DisplayValue(setting, current)}' to '{DisplayValue(setting, newValueText)}'? ({node.Label ?? def.DisplayName})";
        var sections = new List<AskSection>();

        var settingEntry = Help.Find(setting.ResolveDocId(node.TypeId));
        var about = Describe(settingEntry);
        if (about.Length == 0) about = setting.Help ?? "";
        if (about.Length > 0) sections.Add(new($"What '{setting.DisplayName}' does", about));
        if (setting.DetailedHelp is { Length: > 0 } detail && !about.Contains(detail)) sections.Add(new("More detail", detail));
        if (setting.Min is not null || setting.Max is not null)
            sections.Add(new("Allowed range", $"{(setting.Min is null ? "no minimum" : setting.Min.ToString())} to {(setting.Max is null ? "no maximum" : setting.Max.ToString())}{(setting.Unit is null ? "" : " " + setting.Unit)}"));
        if (setting.Choices is not null && setting.Choices.Any(c => c.Value == newValueText))
            sections.Add(new($"The new choice: {DisplayValue(setting, newValueText)}", ChoiceText(setting, newValueText)));

        var before = CompileWith(nodeId, settingId, ParseValue(setting, current));
        var after = CompileWith(nodeId, settingId, ParseValue(setting, newValueText));
        sections.Add(new("What changes in the FFmpeg command", Delta(before, after, "now", "after the change")));

        var gone = before.Report.Items.Where(d => !after.Report.Items.Any(x => x.Message == d.Message)).ToList();
        var fresh = after.Report.Items.Where(d => !before.Report.Items.Any(x => x.Message == d.Message)).ToList();
        if (gone.Count + fresh.Count > 0)
            sections.Add(new("What the checks say",
                string.Join("\n", fresh.Select(d => $"New {d.Severity}: {d.Message}").Concat(gone.Select(d => $"Resolved: {d.Message}")))));
        return new AskAnswer(title, sections);
    }

    // ------------------------------------------------------------------ command comparison

    private static string Delta(CompileResult a, CompileResult b, string nameA, string nameB)
    {
        var errA = a.Report.Errors.ToList(); var errB = b.Report.Errors.ToList();
        if (a.Jobs.Count == 0 && b.Jobs.Count == 0)
            return errA.Count + errB.Count == 0 ? "Nothing is exported yet, so there is no command to compare."
                : "No command can be built yet:\n" + string.Join("\n", errB.Concat(errA).Select(d => d.Message).Distinct());
        if (a.Jobs.Count == 0 || b.Jobs.Count == 0)
            return (a.Jobs.Count == 0 ? $"Only the {nameB} version can be built.\n" : $"Only the {nameA} version can be built.\n")
                 + string.Join("\n", (a.Jobs.Count == 0 ? errA : errB).Select(d => d.Message).Distinct());

        var lines = new List<string>();
        for (var i = 0; i < Math.Max(a.Jobs.Count, b.Jobs.Count); i++)
        {
            if (i >= a.Jobs.Count || i >= b.Jobs.Count) { lines.Add($"A different number of FFmpeg jobs is produced ({a.Jobs.Count} vs {b.Jobs.Count})."); break; }
            var hunks = CommandDiff.Compare(a.Jobs[i].Arguments, b.Jobs[i].Arguments);
            var prefix = a.Jobs.Count > 1 ? $"[{a.Jobs[i].Name}] " : "";
            foreach (var h in hunks) lines.Add(prefix + h);
        }
        return lines.Count == 0 ? $"The FFmpeg command is exactly the same in both cases: this setting does not change what FFmpeg is asked to do here." : string.Join("\n", lines);
    }
}

/// <summary>Compares two FFmpeg argument lists and describes only what differs.</summary>
public static class CommandDiff
{
    public static IReadOnlyList<string> Compare(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var result = new List<string>();
        // Longest common subsequence of tokens.
        var n = a.Count; var m = b.Count;
        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        int x = 0, y = 0;
        var removed = new List<string>(); var added = new List<string>();
        string? context = null;
        void Flush()
        {
            if (removed.Count == 0 && added.Count == 0) return;
            if (removed.Count == 1 && added.Count == 1 && removed[0].Length > 60 && added[0].Length > 60)
                result.AddRange(GraphDiff(removed[0], added[0]));
            else
            {
                var left = string.Join(" ", (context is null || removed.Count == 0 ? Array.Empty<string>() : new[] { context }).Concat(removed));
                var right = string.Join(" ", (context is null || added.Count == 0 ? Array.Empty<string>() : new[] { context }).Concat(added));
                result.Add(removed.Count == 0 ? $"added:   {right}" : added.Count == 0 ? $"removed: {left}" : $"changed: {left}   →   {right}");
            }
            removed.Clear(); added.Clear();
        }
        while (x < n || y < m)
        {
            if (x < n && y < m && a[x] == b[y]) { Flush(); context = a[x]; x++; y++; }
            else if (y < m && (x == n || lcs[x, y + 1] >= lcs[x + 1, y])) added.Add(b[y++]);
            else removed.Add(a[x++]);
        }
        Flush();
        return result;
    }

    private static IEnumerable<string> GraphDiff(string a, string b)
    {
        var left = a.Split(';'); var right = b.Split(';');
        var removed = left.Except(right).ToList(); var added = right.Except(left).ToList();
        if (removed.Count == 0 && added.Count == 0) yield break;
        for (var i = 0; i < Math.Max(removed.Count, added.Count); i++)
        {
            var r = i < removed.Count ? removed[i] : null; var d = i < added.Count ? added[i] : null;
            if (r is not null && d is not null) yield return $"filter changed: {r}   →   {d}";
            else if (r is not null) yield return $"filter removed: {r}";
            else yield return $"filter added: {d}";
        }
    }
}
