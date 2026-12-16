using System.Collections.Concurrent;
using NodeEditor.Media;
using NodeEditor.Media.Probing;

namespace NodeEditor.Presentation;

/// <summary>
/// Never blocks the UI: <see cref="Get"/> only answers from what has already been probed.
/// <see cref="Request"/> probes in the background and raises <see cref="Updated"/> so validation can re-run.
/// </summary>
public sealed class BackgroundMediaInfo : IMediaInfoProvider
{
    private FfprobeRunner? _runner;
    private readonly ConcurrentDictionary<string, MediaInfo> _known = new();
    private readonly ConcurrentDictionary<string, string> _errors = new();
    private readonly ConcurrentDictionary<string, Task> _pending = new();

    public BackgroundMediaInfo(FfprobeRunner? runner) => _runner = runner;

    /// <summary>Starts (or changes) probing when ffprobe is found or chosen after the program started. Forgets earlier failures.</summary>
    public void SetRunner(FfprobeRunner? runner)
    {
        _runner = runner;
        _errors.Clear();
        Updated?.Invoke();
    }

    public event Action? Updated;

    public MediaInfo? Get(string path) => _known.GetValueOrDefault(path);
    public string? ErrorFor(string path) => _errors.GetValueOrDefault(path);

    /// <summary>For tests and for files already probed elsewhere.</summary>
    public void Add(MediaInfo info) { _known[info.Path] = info; Updated?.Invoke(); }

    public void Request(string path) => _ = EnsureAsync(path);

    public Task EnsureAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _runner is null || _known.ContainsKey(path) || _errors.ContainsKey(path))
            return Task.CompletedTask;
        return _pending.GetOrAdd(path, p => Task.Run(async () =>
        {
            try { _known[p] = await _runner.ProbeAsync(p); }
            catch (Exception ex) { _errors[p] = ex.Message; }
            finally { _pending.TryRemove(p, out _); }
            Updated?.Invoke();
        }));
    }

    public Task EnsureAllAsync(IEnumerable<string> paths) => Task.WhenAll(paths.Distinct().Select(EnsureAsync));

    /// <summary>Forget a file (it changed on disk) so the next request probes it again.</summary>
    public void Invalidate(string path) { _known.TryRemove(path, out _); _errors.TryRemove(path, out _); }
}
