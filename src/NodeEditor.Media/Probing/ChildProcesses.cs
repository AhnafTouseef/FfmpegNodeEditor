using System.Collections.Concurrent;
using System.Diagnostics;

namespace NodeEditor.Media.Probing;

/// <summary>
/// Every long-running program the editor starts (FFmpeg renders, the live Viewer's decoder, the sound player) is remembered here, so closing
/// the editor, however it closes, never leaves one running behind. Finished programs forget themselves.
/// </summary>
public static class ChildProcesses
{
    private static readonly ConcurrentDictionary<int, Process> Running = new();
    private static int _hooked;

    /// <summary>Remembers a started process until it exits. Safe to call from any thread.</summary>
    public static void Track(Process process)
    {
        if (Interlocked.Exchange(ref _hooked, 1) == 0)
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => KillAll();
            Console.CancelKeyPress += (_, _) => KillAll();
        }
        try
        {
            Running[process.Id] = process;
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => { try { Running.TryRemove(process.Id, out _); } catch { /* disposed */ } };
        }
        catch { /* the process ended before it could be tracked */ }
    }

    /// <summary>How many tracked programs are still running.</summary>
    public static int Count => Running.Values.Count(p => { try { return !p.HasExited; } catch { return false; } });

    /// <summary>Stops one process and everything it started.</summary>
    public static void Kill(Process? process)
    {
        if (process is null) return;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already gone */ }
    }

    /// <summary>Stops everything that is still running.</summary>
    public static void KillAll()
    {
        foreach (var p in Running.Values.ToArray()) Kill(p);
        Running.Clear();
    }
}
