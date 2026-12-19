using NodeEditor.Core.Nodes;

namespace NodeEditor.Core.Documentation;

/// <summary>How much an entry must contain to count as documented.</summary>
public enum DocLevel
{
    /// <summary>Quick tooltip only (ports, settings, choices, sockets).</summary>
    Quick,
    /// <summary>Quick + what + why + when to use (nodes and concepts).</summary>
    Full,
}

public sealed record RequiredDoc(string Id, DocLevel Level, string Describes);

/// <summary>
/// Works out which documentation entries the node catalog implies, so "everything is explained"
/// is enforced rather than hoped for: a new node, socket, setting or choice without an entry fails the check.
/// </summary>
public static class DocumentationCoverage
{
    public static IEnumerable<RequiredDoc> Required(NodeCatalog catalog)
    {
        var seen = new HashSet<string>();
        IEnumerable<RequiredDoc> Once(RequiredDoc d) => seen.Add(d.Id) ? new[] { d } : Array.Empty<RequiredDoc>();

        foreach (var def in catalog.All.OrderBy(d => d.TypeId))
        {
            foreach (var d in Once(new RequiredDoc(def.DocId, DocLevel.Full, $"node {def.DisplayName}"))) yield return d;

            // Dynamic nodes (e.g. Concatenate) expose different ports per setting value; the conventional
            // default settings are enough because dynamic ports share one documentation id.
            var defaults = new SettingsReader(new Dictionary<string, object?>(), def.Settings);

            foreach (var port in def.GetInputs(defaults))
            {
                foreach (var d in Once(new RequiredDoc(port.ResolveDocId(def.TypeId, true), DocLevel.Quick, $"input '{port.DisplayName}' of {def.DisplayName}"))) yield return d;
                foreach (var d in Once(new RequiredDoc($"socket/{port.Type.Id}", DocLevel.Quick, $"socket type {port.Type.DisplayName}"))) yield return d;
            }
            foreach (var port in def.GetOutputs(defaults))
            {
                foreach (var d in Once(new RequiredDoc(port.ResolveDocId(def.TypeId, false), DocLevel.Quick, $"output '{port.DisplayName}' of {def.DisplayName}"))) yield return d;
                foreach (var d in Once(new RequiredDoc($"socket/{port.Type.Id}", DocLevel.Quick, $"socket type {port.Type.DisplayName}"))) yield return d;
            }

            foreach (var family in def.OutputFamilies)
                foreach (var d in Once(new RequiredDoc(family.DocId, DocLevel.Quick, $"numbered {family.DisplayName} sockets of {def.DisplayName}"))) yield return d;

            foreach (var setting in def.Settings.Where(s => !s.Hidden))
            {
                foreach (var d in Once(new RequiredDoc(setting.ResolveDocId(def.TypeId), DocLevel.Quick, $"setting '{setting.DisplayName}' of {def.DisplayName}"))) yield return d;
                if (setting.Choices is null) continue;
                foreach (var choice in setting.Choices)
                    if (setting.ChoiceDocId(choice.Value) is { } id)
                        foreach (var d in Once(new RequiredDoc(id, DocLevel.Quick, $"choice '{choice.Label}' of {setting.DisplayName}"))) yield return d;
            }
        }
    }

    public static IReadOnlyList<string> Problems(NodeCatalog catalog, IDocumentationProvider docs)
    {
        var problems = new List<string>();
        foreach (var req in Required(catalog))
        {
            var entry = docs.Find(req.Id);
            if (entry is null) { problems.Add($"missing: {req.Id}   ({req.Describes})"); continue; }
            if (string.IsNullOrWhiteSpace(entry.Quick)) problems.Add($"no quick text: {req.Id}");
            if (req.Level == DocLevel.Full)
            {
                if (string.IsNullOrWhiteSpace(entry.What)) problems.Add($"no 'what': {req.Id}");
                if (string.IsNullOrWhiteSpace(entry.Why)) problems.Add($"no 'why': {req.Id}");
                if (string.IsNullOrWhiteSpace(entry.WhenToUse)) problems.Add($"no 'when to use': {req.Id}");
            }
        }
        return problems;
    }
}
