using System.Collections.Concurrent;

namespace NodeEditor.Media.Probing;

/// <summary>
/// Supplies probed media information to validation and compilation. Returns null when nothing is
/// known about a path (for example, an export-mode graph that refers to files on another machine).
/// </summary>
public interface IMediaInfoProvider
{
    MediaInfo? Get(string path);
}

/// <summary>Fixed, in-memory provider. Useful for tests and for UIs that probe asynchronously up front.</summary>
public sealed class DictionaryMediaInfoProvider : IMediaInfoProvider
{
    private readonly Dictionary<string, MediaInfo> _items = new(StringComparer.Ordinal);

    public DictionaryMediaInfoProvider Add(MediaInfo info) { _items[info.Path] = info; return this; }
    public MediaInfo? Get(string path) => _items.TryGetValue(path, out var v) ? v : null;
}

/// <summary>
/// Probes files on demand with FFprobe and caches by (path, size, last write time). A file that
/// cannot be probed yields null and the reason is available through <see cref="LastError"/>.
/// </summary>
public sealed class ProbingMediaInfoProvider : IMediaInfoProvider
{
    private readonly FfprobeRunner _runner;
    private readonly ConcurrentDictionary<string, (long Size, DateTime Stamp, MediaInfo? Info)> _cache = new();
    private readonly ConcurrentDictionary<string, string> _errors = new();

    public ProbingMediaInfoProvider(FfprobeRunner runner) => _runner = runner;

    public string? LastError(string path) => _errors.TryGetValue(path, out var e) ? e : null;

    public MediaInfo? Get(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        var fi = new FileInfo(path);
        if (_cache.TryGetValue(path, out var hit) && hit.Size == fi.Length && hit.Stamp == fi.LastWriteTimeUtc)
            return hit.Info;

        MediaInfo? info = null;
        try
        {
            info = _runner.Probe(path);
            _errors.TryRemove(path, out _);
        }
        catch (Exception ex)
        {
            _errors[path] = ex.Message;
        }
        _cache[path] = (fi.Length, fi.LastWriteTimeUtc, info);
        return info;
    }
}
