using System.Globalization;
using NodeEditor.Core.Sockets;

namespace NodeEditor.Core.Nodes;

/// <summary>
/// Some nodes change their sockets with one of their dropdowns (Trim has a clip, video-frame or audio-sample version; "Trim what").
/// Searching from a socket must offer such a node for every socket any of its versions can take, and the node must then be set to
/// the version that fits. A variant is the node as created plus at most one dropdown changed to a different option.
/// </summary>
public static class PortVariants
{
    public readonly record struct Variant(string? SettingId, string? Value)
    {
        public static readonly Variant Default = new(null, null);
        public bool IsDefault => SettingId is null;
    }

    /// <summary>The node as it is created first, then each other option of each fixed dropdown.</summary>
    public static IEnumerable<Variant> Of(NodeDefinition def)
    {
        yield return Variant.Default;
        foreach (var s in def.Settings)
        {
            if (s.Choices is not { Count: > 1 } choices || s.ChoicesFrom is not null) continue;
            var normal = Convert.ToString(s.Default, CultureInfo.InvariantCulture);
            foreach (var o in choices)
                if (!string.Equals(o.Value, normal, StringComparison.Ordinal)) yield return new Variant(s.Id, o.Value);
        }
    }

    /// <summary>The settings of a fresh node of this type with the variant applied.</summary>
    public static SettingsReader ReaderFor(NodeDefinition def, Variant variant)
    {
        var node = new Graph.NodeInstance { TypeId = def.TypeId };
        if (variant.SettingId is not null) node.Settings[variant.SettingId] = variant.Value;
        return SettingsReader.For(node, def);
    }

    /// <summary>The first version of the node (the usual one first) with an input that can take <paramref name="from"/>, and that input.</summary>
    public static (Variant Variant, PortDefinition Port)? FindInput(NodeDefinition def, SocketType from)
    {
        foreach (var v in Of(def))
            if (def.GetInputs(ReaderFor(def, v)).FirstOrDefault(p => SocketCompatibility.Check(from, p.Type).IsCompatible) is { } port) return (v, port);
        return null;
    }

    /// <summary>The first version of the node (the usual one first) with an output that can feed <paramref name="to"/>, and that output.</summary>
    public static (Variant Variant, PortDefinition Port)? FindOutput(NodeDefinition def, SocketType to)
    {
        foreach (var v in Of(def))
            if (def.GetOutputs(ReaderFor(def, v)).FirstOrDefault(p => SocketCompatibility.Check(p.Type, to).IsCompatible) is { } port) return (v, port);
        return null;
    }

    /// <summary>The first version with an input that takes <paramref name="from"/> and an output that feeds <paramref name="to"/> (for dropping a node on a line).</summary>
    public static (Variant Variant, PortDefinition In, PortDefinition Out)? FindBetween(NodeDefinition def, SocketType from, SocketType to)
    {
        foreach (var v in Of(def))
        {
            var reader = ReaderFor(def, v);
            var input = def.GetInputs(reader).Where(p => SocketCompatibility.Check(from, p.Type).IsCompatible).OrderBy(p => p.Type.Equals(from) ? 0 : 1).FirstOrDefault();
            var output = def.GetOutputs(reader).Where(p => SocketCompatibility.Check(p.Type, to).IsCompatible).OrderBy(p => p.Type.Equals(to) ? 0 : 1).FirstOrDefault();
            if (input is not null && output is not null) return (v, input, output);
        }
        return null;
    }
}
