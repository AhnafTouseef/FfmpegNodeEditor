using System.Globalization;
using NodeEditor.Core.Nodes;

namespace NodeEditor.Presentation.Nodes;

/// <summary>Formatting and comparison of setting values so "5", 5 and 5.0 are recognised as the same value.</summary>
internal readonly struct SettingsReaderProxy
{
    private readonly SettingsReader _reader;
    public SettingsReaderProxy(SettingsReader reader) => _reader = reader;

    public string Text(string id) => _reader.String(id);
    public string TextOf(object? value) => value switch
    {
        null => "",
        string s => s,
        bool b => b ? "true" : "false",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        var o => Convert.ToString(o, CultureInfo.InvariantCulture) ?? "",
    };

    public static object? Canon(object? v) => v switch
    {
        null => "",
        long l => (double)l,
        int i => (double)i,
        float f => (double)f,
        string s when s.Length == 0 => "",
        var o => o,
    };
}
