using System.Collections.ObjectModel;
using NodeEditor.Core.Graph;
using NodeEditor.Core.Library;

namespace NodeEditor.Presentation;

public sealed record TemplateEntry(string Name, string Description, bool IsBuiltIn, Func<Workflow> Load);

/// <summary>
/// The reusable groups: a few built-in ones plus whatever the user saved. A saved group is a small JSON file
/// in the user's application-data folder, so it survives restarts and can be copied to another machine.
/// </summary>
public sealed class TemplateLibrary : ObservableObject
{
    private IReadOnlyList<TemplateInfo>? _builtIn;

    public TemplateLibrary(string? directory = null)
    {
        // FFMPEG_NODE_EDITOR_DATA lets a portable install (or a test) keep its saved groups somewhere of its own.
        var root = Environment.GetEnvironmentVariable("FFMPEG_NODE_EDITOR_DATA");
        Directory = directory ?? (string.IsNullOrWhiteSpace(root)
            ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FfmpegNodeEditor", "groups")
            : System.IO.Path.Combine(root, "groups"));
        Reload();
    }

    public string Directory { get; }
    public ObservableCollection<TemplateEntry> Items { get; } = new();
    public event Action? Changed;

    public static string SafeFileName(string name)
    {
        var bad = System.IO.Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().Trim('.');
        return clean.Length == 0 ? "Group" : clean.Length > 80 ? clean[..80] : clean;
    }

    public void Reload()
    {
        Items.Clear();
        _builtIn ??= BuiltInTemplates.All();
        foreach (var t in _builtIn) { var wf = t.Workflow; Items.Add(new TemplateEntry(t.Name, t.Description, true, () => wf)); }

        if (System.IO.Directory.Exists(Directory))
            foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var path = file;
                try
                {
                    // Validate now so a damaged file is skipped instead of failing later when inserted.
                    var snippet = Snippets.FromJson(File.ReadAllText(path));
                    var name = string.IsNullOrWhiteSpace(snippet.Name) || snippet.Name == "Snippet" ? System.IO.Path.GetFileNameWithoutExtension(path) : snippet.Name;
                    Items.Add(new TemplateEntry(name, $"{snippet.Nodes.Count} node(s), saved by you.", false, () => Snippets.FromJson(File.ReadAllText(path))));
                }
                catch { /* not a group file */ }
            }
        Changed?.Invoke();
    }

    public TemplateEntry? Find(string name) =>
        Items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));

    public void Save(string name, Workflow snippet)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = System.IO.Path.Combine(Directory, SafeFileName(name) + ".json");
        snippet.Name = name;
        File.WriteAllText(path, Snippets.ToJson(snippet));
        Reload();
    }

    public bool Delete(string name)
    {
        var entry = Find(name);
        if (entry is null || entry.IsBuiltIn) return false;
        var path = System.IO.Path.Combine(Directory, SafeFileName(name) + ".json");
        if (File.Exists(path)) File.Delete(path);
        Reload();
        return true;
    }
}

/// <summary>A one-line text prompt the shell shows as a small popup (rename a group, name a saved group).</summary>
public sealed class PromptViewModel : ObservableObject
{
    private bool _isOpen;
    private string _caption = "";
    private string _text = "";
    private Action<string>? _accept;

    public bool IsOpen { get => _isOpen; private set => Set(ref _isOpen, value); }
    public string Caption { get => _caption; private set => Set(ref _caption, value); }
    public string Text { get => _text; set => Set(ref _text, value ?? ""); }

    public void Open(string caption, string initial, Action<string> accept)
    {
        Caption = caption; Text = initial; _accept = accept; IsOpen = true;
    }

    public void Accept()
    {
        if (!IsOpen) return;
        var text = Text.Trim(); var accept = _accept;
        Cancel();
        if (text.Length > 0) accept?.Invoke(text);
    }

    public void Cancel() { IsOpen = false; _accept = null; }
}
