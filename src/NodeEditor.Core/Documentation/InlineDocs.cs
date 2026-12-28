using NodeEditor.Core.Nodes;

namespace NodeEditor.Core.Documentation;

/// <summary>
/// Builds documentation entries from the help text that node definitions carry themselves, so the
/// explanation of a node, port, setting or choice lives next to its definition. Entries written in the
/// JSON documentation file always win; this only fills in what is not written there.
/// </summary>
public static class InlineDocs
{
    public static IEnumerable<DocumentationEntry> Build(NodeCatalog catalog, Func<string, bool> alreadyDocumented)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool Take(string id) => !alreadyDocumented(id) && seen.Add(id);

        foreach (var def in catalog.All.OrderBy(d => d.TypeId))
        {
            if (def.Help is { } h && Take(def.DocId))
            {
                yield return new DocumentationEntry
                {
                    Id = def.DocId, Title = def.DisplayName, Quick = h.Quick, What = h.What, Why = h.Why, WhenToUse = h.WhenToUse,
                    Limitations = h.Limitations.ToList(),
                    Technical = h.FfmpegOptions.Count == 0 && h.Notes is null ? null
                        : new TechnicalReference { FfmpegOptions = h.FfmpegOptions.ToList(), Notes = h.Notes },
                };
            }

            var defaults = new SettingsReader(new Dictionary<string, object?>(), def.Settings);
            foreach (var (port, isInput) in def.GetInputs(defaults).Select(p => (p, true)).Concat(def.GetOutputs(defaults).Select(p => (p, false))))
            {
                var id = port.ResolveDocId(def.TypeId, isInput);
                if (port.Help is not null && Take(id))
                    yield return new DocumentationEntry { Id = id, Title = port.DisplayName, Quick = port.Help };
            }

            foreach (var s in def.Settings)
            {
                var id = s.ResolveDocId(def.TypeId);
                if (s.Help is not null && Take(id))
                    yield return new DocumentationEntry { Id = id, Title = s.DisplayName, Quick = s.Help, What = s.DetailedHelp };
                if (s.Choices is null) continue;
                foreach (var c in s.Choices)
                    if (c.Help is not null && s.ChoiceDocId(c.Value) is { } cid && Take(cid))
                        yield return ChoiceEntry(cid, c);
            }
        }
    }

    private static DocumentationEntry ChoiceEntry(string id, ChoiceOption c)
    {
        var e = new DocumentationEntry { Id = id, Title = c.Label, Quick = c.Help ?? "" };
        if (c.Detail is { } d)
        {
            e.What = d.What; e.Why = d.Why; e.WhenToUse = d.WhenToUse;
            if (d.Example is not null) e.Examples.Add(d.Example);
            if (d.FfmpegOptions.Count > 0) e.Technical = new TechnicalReference { FfmpegOptions = d.FfmpegOptions.ToList() };
        }
        return e;
    }
}
