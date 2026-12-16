using System.Diagnostics;
using System.Globalization;
using NodeEditor.Media;
using NodeEditor.Media.Probing;

namespace NodeEditor.Presentation.Playback;

/// <summary>One picture, valid only for the duration of the <see cref="MediaPlayerCore.FrameReady"/> callback (the buffer is reused).</summary>
public readonly record struct FrameData(byte[] Bgra, int Width, int Height, double Time);

/// <summary>What is known about one file being played.</summary>
public sealed record PlaybackSource(string Path, int Width, int Height, double Fps, double Duration, bool HasVideo, bool HasAudio);

/// <summary>
/// A small media player built on FFmpeg: it decodes pictures from a (preview) file through a pipe, paces them with a
/// clock, can seek, step frame by frame, loop, and play one or two files in lock-step (for before/after comparison).
/// Sound is played by ffplay (without a window), started and stopped together with the picture.
/// It knows nothing about any UI toolkit; frames are delivered as raw BGRA pixels.
/// </summary>
public sealed class MediaPlayerCore : IDisposable
{
    private readonly string _ffmpeg;
    private readonly string _ffprobe;
    private readonly string? _ffplay;
    private readonly object _gate = new();
    private readonly List<PlaybackSource> _sources = new();
    private readonly Stopwatch _clock = new();
    private PlaySession? _session;
    private double _basePosition;
    private bool _disposed;

    public MediaPlayerCore(string ffmpegPath, string ffprobePath, string? ffplayPath = null)
    {
        _ffmpeg = ffmpegPath; _ffprobe = ffprobePath;
        _ffplay = ffplayPath ?? FfmpegTools.FindSibling(ffmpegPath, "ffplay", "FFPLAY_PATH");
    }

    // ------------------------------------------------------------------ state

    public IReadOnlyList<PlaybackSource> Sources => _sources;
    public double Duration { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool Loop { get; set; }
    /// <summary>Largest picture width decoded for display. Smaller means lighter on the CPU.</summary>
    public int MaxWidth { get; set; } = 1280;
    /// <summary>0-100. Applies from the next start of playback.</summary>
    public int Volume { get; set; } = 100;
    public bool Muted { get; set; }
    /// <summary>Which file's sound is heard when two files are compared.</summary>
    public int AudioSlot { get; set; }
    /// <summary>How long ffplay needs before sound comes out; the picture clock starts that much later so both line up.</summary>
    public double AudioLatencySeconds { get; set; } = 0.15;
    public bool AudioAvailable => _ffplay is not null;
    /// <summary>Why sound is not played, if that is the case (for the status line).</summary>
    public string? AudioNote { get; private set; }

    public double FrameDuration => _sources.Count > 0 && _sources[0].Fps > 0 ? 1.0 / _sources[0].Fps : 1.0 / 25;

    public double Position
    {
        get
        {
            var p = IsPlaying && _clock.IsRunning ? _basePosition + _clock.Elapsed.TotalSeconds : _basePosition;
            return Math.Clamp(p, 0, Duration);
        }
    }

    /// <summary>Raised from worker threads. The frame's buffer must be copied before the callback returns.</summary>
    public event Action<int, FrameData>? FrameReady;
    public event Action<double>? PositionChanged;
    public event Action? PlayingChanged;
    public event Action? Ended;

    // ------------------------------------------------------------------ opening

    public async Task OpenAsync(IReadOnlyList<string> files)
    {
        Stop();
        _sources.Clear();
        var runner = new FfprobeRunner(_ffprobe);
        foreach (var file in files)
        {
            var info = await Task.Run(() => runner.Probe(file)).ConfigureAwait(false);
            var v = info.PrimaryVideo;
            _sources.Add(new PlaybackSource(file, v?.Width ?? 0, v?.Height ?? 0, v?.FrameRate ?? 25, info.DurationSeconds ?? 0, v is not null, info.PrimaryAudio is not null));
        }
        Duration = _sources.Count == 0 ? 0 : _sources.Max(s => s.Duration);
        _basePosition = 0;
        AudioNote = null;
        if (_sources.Any(s => s.HasAudio) && _ffplay is null)
            AudioNote = "Sound is not played because ffplay (part of FFmpeg) was not found.";
        await ShowStillAsync(0).ConfigureAwait(false);
        PositionChanged?.Invoke(0);
    }

    // ------------------------------------------------------------------ transport

    public async Task PlayAsync()
    {
        if (_sources.Count == 0) return;
        if (Position >= Duration - 0.02) _basePosition = 0;
        await StartSessionAsync(_basePosition).ConfigureAwait(false);
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (!IsPlaying) return;
            _basePosition = Position;
            StopSessionLocked();
            IsPlaying = false;
        }
        PlayingChanged?.Invoke();
    }

    public async Task TogglePlayAsync() { if (IsPlaying) Pause(); else await PlayAsync().ConfigureAwait(false); }

    public async Task SeekAsync(double seconds)
    {
        if (_sources.Count == 0) return;
        seconds = Math.Clamp(seconds, 0, Math.Max(0, Duration - 0.001));
        if (IsPlaying) { await StartSessionAsync(seconds).ConfigureAwait(false); return; }
        _basePosition = seconds;
        await ShowStillAsync(seconds).ConfigureAwait(false);
        PositionChanged?.Invoke(seconds);
    }

    /// <summary>Moves by whole frames and shows that exact picture. Pauses playback first.</summary>
    public async Task StepAsync(int frames)
    {
        Pause();
        var fd = FrameDuration;
        var at = Position / fd;
        // From between two frames, stepping forward lands on the next one and stepping back on the one just before.
        var index = frames > 0 ? Math.Floor(at + 1e-6) + frames : Math.Ceiling(at - 1e-6) + frames;
        await SeekAsync(Math.Max(0, index * fd)).ConfigureAwait(false);
    }

    public void Stop()
    {
        lock (_gate) { StopSessionLocked(); IsPlaying = false; _basePosition = 0; }
    }

    // ------------------------------------------------------------------ sessions

    private async Task StartSessionAsync(double from)
    {
        PlaySession session;
        lock (_gate)
        {
            StopSessionLocked();
            _basePosition = from;
            session = new PlaySession();
            _session = session;
            IsPlaying = true;
            _clock.Reset();
        }
        PlayingChanged?.Invoke();

        for (var i = 0; i < _sources.Count; i++)
        {
            var slot = i;   // each task needs its own copy of the loop variable
            if (_sources[slot].HasVideo)
                session.Tasks.Add(Task.Run(() => FrameLoop(session, slot, from)));
        }

        var audioAudible = !Muted && _ffplay is not null && AudioSlot < _sources.Count && _sources[AudioSlot].HasAudio;
        if (audioAudible)
        {
            StartAudio(session, _sources[AudioSlot].Path, from);
            await Task.Delay(TimeSpan.FromSeconds(AudioLatencySeconds)).ConfigureAwait(false);
        }
        if (session.Cts.IsCancellationRequested) return;
        lock (_gate) { if (_session == session) _clock.Restart(); }
        session.Tasks.Add(Task.Run(() => Ticker(session)));
    }

    private void StopSessionLocked()
    {
        var s = _session;
        _session = null;
        _clock.Reset();
        if (s is null) return;
        s.Cts.Cancel();
        foreach (var p in s.Processes.ToArray()) Kill(p);
    }

    private static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* already gone */ }
    }

    private void StartAudio(PlaySession session, string file, double from)
    {
        try
        {
            var psi = new ProcessStartInfo(_ffplay!)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true,
            };
            foreach (var a in new[] { "-nodisp", "-autoexit", "-nostats", "-hide_banner", "-loglevel", "error", "-vn",
                "-ss", from.ToString("0.###", CultureInfo.InvariantCulture), "-volume", Math.Clamp(Volume, 0, 100).ToString(CultureInfo.InvariantCulture), "-i", file })
                psi.ArgumentList.Add(a);
            var process = Process.Start(psi)!;
            process.StandardInput.Close();
            session.Processes.Add(process);
            // drain output so the process never blocks on a full pipe
            _ = Task.Run(async () => { try { await process.StandardError.ReadToEndAsync().ConfigureAwait(false); } catch { } });
            _ = Task.Run(async () =>
            {
                try
                {
                    await process.WaitForExitAsync().ConfigureAwait(false);
                    if (!session.Cts.IsCancellationRequested && process.ExitCode != 0)
                        AudioNote = "Sound could not be played (no audio device, or ffplay failed to start).";
                }
                catch { }
            });
        }
        catch (Exception ex)
        {
            AudioNote = "Sound could not be started: " + ex.Message;
        }
    }

    private void Ticker(PlaySession session)
    {
        var ct = session.Cts.Token;
        while (!ct.IsCancellationRequested)
        {
            Thread.Sleep(25);
            if (ct.IsCancellationRequested) return;
            var pos = Position;
            PositionChanged?.Invoke(pos);
            if (pos >= Duration - 0.001)
            {
                if (Loop) { _ = StartSessionAsync(0); }
                else
                {
                    lock (_gate) { if (_session != session) return; _basePosition = Duration; StopSessionLocked(); IsPlaying = false; }
                    PlayingChanged?.Invoke();
                    Ended?.Invoke();
                }
                return;
            }
        }
    }

    private (int W, int H) DisplaySize(PlaybackSource s)
    {
        var w = Math.Min(s.Width, MaxWidth);
        w -= w % 2;
        var h = (int)Math.Round(s.Height * (double)w / Math.Max(1, s.Width));
        h -= h % 2;
        return (Math.Max(2, w), Math.Max(2, h));
    }

    private ProcessStartInfo DecodeInfo(PlaybackSource s, double from, bool single)
    {
        var (w, h) = DisplaySize(s);
        var psi = new ProcessStartInfo(_ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        var args = new List<string> { "-nostdin", "-hide_banner", "-loglevel", "error", "-ss", from.ToString("0.####", CultureInfo.InvariantCulture), "-i", s.Path,
            "-an", "-sn", "-vf", $"scale={w}:{h}:flags=fast_bilinear", "-pix_fmt", "bgra" };
        if (single) args.AddRange(new[] { "-frames:v", "1" });
        args.AddRange(new[] { "-f", "rawvideo", "pipe:1" });
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private void FrameLoop(PlaySession session, int slot, double from)
    {
        var source = _sources[slot];
        var (w, h) = DisplaySize(source);
        var buffer = new byte[w * h * 4];
        Process process;
        try
        {
            process = Process.Start(DecodeInfo(source, from, false))!;
            process.StandardInput.Close();
            session.Processes.Add(process);
            _ = Task.Run(async () => { try { await process.StandardError.ReadToEndAsync().ConfigureAwait(false); } catch { } });
        }
        catch { return; }

        var stream = process.StandardOutput.BaseStream;
        var fps = source.Fps > 0 ? source.Fps : 25;
        var ct = session.Cts.Token;
        for (long k = 0; !ct.IsCancellationRequested; k++)
        {
            if (!ReadFrame(stream, buffer)) return;
            var due = from + k / fps;
            // wait for the clock (it starts a moment after the decoder, when sound is on)
            while (!ct.IsCancellationRequested && (!_clock.IsRunning || Position < due))
            {
                if (_clock.IsRunning && due - Position > 0.02) Thread.Sleep(Math.Min(15, (int)((due - Position) * 1000) - 5));
                else Thread.Sleep(1);
            }
            if (ct.IsCancellationRequested) return;
            if (Position - due > 2.0 / fps) continue;                 // running late: drop this picture
            FrameReady?.Invoke(slot, new FrameData(buffer, w, h, due));
        }
    }

    private static bool ReadFrame(Stream stream, byte[] buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer, read, buffer.Length - read);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    /// <summary>Decodes and shows the single picture at <paramref name="time"/> for every source (used when paused, seeking, stepping).</summary>
    private async Task ShowStillAsync(double time)
    {
        for (var slot = 0; slot < _sources.Count; slot++)
        {
            var source = _sources[slot];
            if (!source.HasVideo) continue;
            var (w, h) = DisplaySize(source);
            var buffer = new byte[w * h * 4];
            try
            {
                using var process = Process.Start(DecodeInfo(source, Math.Max(0, time + 0.0005), true))!;
                process.StandardInput.Close();
                var err = process.StandardError.ReadToEndAsync();
                var ok = await Task.Run(() => ReadFrame(process.StandardOutput.BaseStream, buffer)).ConfigureAwait(false);
                await process.WaitForExitAsync().ConfigureAwait(false);
                await err.ConfigureAwait(false);
                if (ok) FrameReady?.Invoke(slot, new FrameData(buffer, w, h, time));
            }
            catch { /* a failed still leaves the previous picture */ }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private sealed class PlaySession
    {
        public CancellationTokenSource Cts { get; } = new();
        public List<Process> Processes { get; } = new();
        public List<Task> Tasks { get; } = new();
    }
}
