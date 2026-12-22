using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using NodeEditor.Ffmpeg;
using NodeEditor.Media;
using NodeEditor.Media.Probing;

namespace NodeEditor.Presentation.Playback;

/// <summary>One picture, valid only for the duration of the <see cref="MediaPlayerCore.FrameReady"/> callback (the buffer is reused).</summary>
public readonly record struct FrameData(byte[] Bgra, int Width, int Height, double Time);

/// <summary>What is known about one thing being played (a Viewer's picture and sound).</summary>
public sealed record PlaybackSource(string Name, int Width, int Height, double Fps, double Duration, bool HasVideo, bool HasAudio);

/// <summary>
/// A live player built on FFmpeg. It never renders a file first: FFmpeg runs the graph and hands over the picture through a pipe and the
/// sound through a local socket as they are made, so the first picture shows as soon as it exists and playback never waits for the end.
/// The picture is paced by a clock; the sound goes to ffplay (without a window) through its input, so it stops the moment it is paused.
/// FFmpeg only runs ahead of the clock by a short buffer: when paused, or when nobody looks, it simply waits.
/// Closing the player (or the program, however it closes) stops every process it started.
/// Two viewers can play in step for before/after comparison. It knows nothing about any UI toolkit; frames are raw BGRA pixels.
/// </summary>
public sealed class MediaPlayerCore : IDisposable
{
    private const int FrameBuffer = 10;                 // pictures FFmpeg may be ahead of the screen
    private const double AudioAheadSeconds = 3.0;       // sound FFmpeg may be ahead of the speakers
    private const double AudioFeedAhead = 0.3;          // how far ahead of the clock sound is handed to ffplay
    private const int StartTimeoutMs = 60000;

    private static readonly Regex OutputVideo = new(@"Stream #\d+:\d+.*: Video: .*?, (\d{1,5})x(\d{1,5})", RegexOptions.Compiled);
    private static readonly Regex FpsText = new(@",\s*([\d.]+)\s+fps", RegexOptions.Compiled);

    private readonly string _ffmpeg;
    private readonly string? _ffplay;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _op = new(1, 1);
    private readonly List<PlaybackSource> _sources = new();
    private readonly List<PreviewPlan> _plans = new();
    private readonly Stopwatch _clock = new();
    private Session? _session;
    private double _basePosition;
    private int _intent;            // increases whenever play or pause is asked for, so a slow start never overrides a later request
    private int _stepSerial;
    private bool _disposed;
    private bool _volumeChanged;

    public MediaPlayerCore(string ffmpegPath, string? ffplayPath = null)
    {
        _ffmpeg = ffmpegPath;
        _ffplay = ffplayPath ?? FfmpegTools.FindSibling(ffmpegPath, "ffplay", "FFPLAY_PATH");
    }

    // ------------------------------------------------------------------ state

    public IReadOnlyList<PlaybackSource> Sources => _sources;
    /// <summary>How long the thing is, in seconds; 0 when that is not known (it plays until it ends).</summary>
    public double Duration { get; private set; }
    public bool IsPlaying { get; private set; }
    /// <summary>True while FFmpeg is still producing the first pictures (after Play, a seek, or a refresh).</summary>
    public bool IsBuffering { get; private set; }
    public bool Loop { get; set; }
    private int _volume = 100;
    /// <summary>0-100.</summary>
    public int Volume { get => _volume; set { var v = Math.Clamp(value, 0, 100); if (v == _volume) return; _volume = v; _volumeChanged = true; } }
    private bool _muted;
    public bool Muted { get => _muted; set => _muted = value; }
    /// <summary>Which viewer's sound is heard when two are compared.</summary>
    public int AudioSlot { get; set; }
    /// <summary>How long ffplay needs before sound comes out; the picture clock starts that much later so both line up.</summary>
    public double AudioLatencySeconds { get; set; } = 0.15;
    public bool AudioAvailable => _ffplay is not null;
    /// <summary>Why sound is not played, if that is the case (for the status line).</summary>
    public string? AudioNote { get; private set; }
    /// <summary>Why playback could not start or stopped, in words for the person.</summary>
    public string? Error { get; private set; }

    public double FrameDuration => _sources.Count > 0 && _sources[0].Fps > 0 ? 1.0 / _sources[0].Fps : 1.0 / 25;

    /// <summary>The seconds of video and sound being played right now (0 at the start of the part being viewed).</summary>
    public double Position
    {
        get
        {
            var p = IsPlaying && _clock.IsRunning ? _basePosition + _clock.Elapsed.TotalSeconds : _basePosition;
            return Duration > 0 ? Math.Clamp(p, 0, Duration) : Math.Max(0, p);
        }
    }

    /// <summary>True while any program started for playback is still running.</summary>
    public bool HasRunningProcesses
    {
        get
        {
            lock (_gate)
            {
                var s = _session;
                if (s is null) return false;
                Process[] all;
                lock (s.Processes) all = s.Processes.ToArray();
                return all.Any(p => { try { return !p.HasExited; } catch { return false; } });
            }
        }
    }

    /// <summary>Raised from worker threads. The frame's buffer must be copied before the callback returns.</summary>
    public event Action<int, FrameData>? FrameReady;
    public event Action<double>? PositionChanged;
    public event Action? PlayingChanged;
    public event Action? BufferingChanged;
    public event Action? Ended;
    public event Action<string>? Failed;

    // ------------------------------------------------------------------ opening

    /// <summary>Gets ready to play these plans and shows the first picture (paused). Nothing is rendered ahead.</summary>
    public async Task<bool> OpenAsync(IReadOnlyList<PreviewPlan> plans)
    {
        await _op.WaitAsync().ConfigureAwait(false);
        try
        {
            KillSession();
            lock (_gate) { IsPlaying = false; _basePosition = 0; _clock.Reset(); _intent++; }
            _plans.Clear(); _plans.AddRange(plans);
            _sources.Clear();
            foreach (var p in plans)
                _sources.Add(new PlaybackSource("", 0, 0, 25, p.Duration ?? 0, p.HasVideo, p.HasAudio));
            Duration = plans.Count == 0 ? 0 : plans.Max(p => p.Duration ?? 0);
            AudioNote = null; Error = null;
            if (_sources.Any(s => s.HasAudio) && _ffplay is null)
                AudioNote = "Sound is not played because ffplay (part of FFmpeg) was not found.";
            var ok = await StartSessionAsync(0).ConfigureAwait(false);
            PositionChanged?.Invoke(0);
            return ok;
        }
        finally { _op.Release(); }
    }

    // ------------------------------------------------------------------ transport

    public async Task PlayAsync()
    {
        await _op.WaitAsync().ConfigureAwait(false);
        try { await PlayLockedAsync().ConfigureAwait(false); }
        finally { _op.Release(); }
    }

    private async Task PlayLockedAsync()
    {
        if (_plans.Count == 0 || _disposed) return;
        int intent;
        lock (_gate)
        {
            if (IsPlaying) return;
            intent = ++_intent;
        }
        var atEnd = Duration > 0 && _basePosition >= Duration - 0.02;
        if (_session is null || _session.Finished || atEnd)
        {
            if (atEnd) _basePosition = 0;
            if (!await StartSessionAsync(_basePosition).ConfigureAwait(false)) return;
        }
        await BeginPlayingAsync(intent).ConfigureAwait(false);
    }

    /// <summary>Marks playback as running, lets the sound start, then starts the clock so picture and sound begin together.</summary>
    private async Task BeginPlayingAsync(int intent)
    {
        Session? session;
        lock (_gate)
        {
            if (_intent != intent) return;
            session = _session;
            if (session is null) return;
            IsPlaying = true;
        }
        PlayingChanged?.Invoke();
        if (AudioIsAudible(session)) await Task.Delay(TimeSpan.FromSeconds(AudioLatencySeconds)).ConfigureAwait(false);
        lock (_gate)
        {
            if (_intent != intent || _session != session) return;
            _clock.Restart();
        }
    }

    /// <summary>Stops the picture and the sound at once. The pictures already decoded stay where they are, so playing again carries on from here.</summary>
    public void Pause()
    {
        Session? session;
        lock (_gate)
        {
            _intent++;
            if (!IsPlaying) return;
            _basePosition = Position;
            _clock.Reset();
            IsPlaying = false;
            session = _session;
        }
        if (session is not null) StopSound(session);
        PlayingChanged?.Invoke();
    }

    public async Task TogglePlayAsync() { if (IsPlaying) Pause(); else await PlayAsync().ConfigureAwait(false); }

    public async Task SeekAsync(double seconds)
    {
        await _op.WaitAsync().ConfigureAwait(false);
        try { await SeekLockedAsync(seconds).ConfigureAwait(false); }
        finally { _op.Release(); }
    }

    private async Task SeekLockedAsync(double seconds)
    {
        if (_plans.Count == 0 || _disposed) return;
        seconds = Math.Clamp(seconds, 0, Duration > 0 ? Math.Max(0, Duration - 0.001) : double.MaxValue);
        var wasPlaying = IsPlaying;
        Pause();
        if (!await StartSessionAsync(seconds).ConfigureAwait(false)) return;
        PositionChanged?.Invoke(seconds);
        if (wasPlaying)
        {
            int intent;
            lock (_gate) intent = ++_intent;
            await BeginPlayingAsync(intent).ConfigureAwait(false);
        }
    }

    /// <summary>Starts the same graph again from the current position (after the graph or the settings changed), keeping play or pause as it was.</summary>
    public async Task<bool> RestartAsync(IReadOnlyList<PreviewPlan>? plans = null)
    {
        await _op.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return false;
            var wasPlaying = IsPlaying;
            var at = Position;
            Pause();
            if (plans is not null)
            {
                _plans.Clear(); _plans.AddRange(plans);
                _sources.Clear();
                foreach (var p in plans) _sources.Add(new PlaybackSource("", 0, 0, 25, p.Duration ?? 0, p.HasVideo, p.HasAudio));
                Duration = plans.Count == 0 ? 0 : plans.Max(p => p.Duration ?? 0);
                if (Duration > 0) at = Math.Min(at, Math.Max(0, Duration - 0.05));
            }
            if (_plans.Count == 0) return false;
            if (!await StartSessionAsync(at).ConfigureAwait(false)) return false;
            if (wasPlaying)
            {
                int intent;
                lock (_gate) intent = ++_intent;
                await BeginPlayingAsync(intent).ConfigureAwait(false);
            }
            return true;
        }
        finally { _op.Release(); }
    }

    /// <summary>Moves by whole frames and shows that exact picture. Pauses playback first.</summary>
    public async Task StepAsync(int frames)
    {
        Pause();
        if (frames == 0) return;
        Session? session;
        lock (_gate) session = _session;
        if (frames > 0 && session is { Finished: false } && !session.AllVideoDone)
        {
            // The next pictures are already on their way: just show them.
            lock (_gate) _stepSerial += frames;
            return;
        }
        var fd = FrameDuration;
        await SeekAsync(Math.Max(0, Position + frames * fd)).ConfigureAwait(false);
    }

    public void Stop()
    {
        KillSession();
        lock (_gate) { IsPlaying = false; _basePosition = 0; _clock.Reset(); _intent++; }
    }

    // ------------------------------------------------------------------ sessions

    private bool AudioIsAudible(Session s) =>
        !Muted && _ffplay is not null && s.AudioSlot >= 0;

    /// <summary>Kills what was running and starts FFmpeg for every plan at <paramref name="from"/>, waiting for the first pictures (and sound). Leaves the player paused.</summary>
    private async Task<bool> StartSessionAsync(double from)
    {
        KillSession();
        lock (_gate) { _basePosition = from; _clock.Reset(); IsPlaying = false; _stepSerial = 0; }
        SetBuffering(true);
        Error = null;
        var session = new Session { From = from, AudioSlot = AudioSlot < _plans.Count && _plans[AudioSlot].HasAudio ? AudioSlot : -1 };
        lock (_gate) _session = session;
        try
        {
            for (var slot = 0; slot < _plans.Count; slot++) StartPipeline(session, slot);
            for (var slot = 0; slot < _plans.Count; slot++)
            {
                var pipe = session.Pipes[slot];
                if (pipe.Plan.HasVideo)
                {
                    session.Tasks.Add(Task.Factory.StartNew(() => VideoReader(session, pipe), TaskCreationOptions.LongRunning));
                    session.Tasks.Add(Task.Factory.StartNew(() => FrameLoop(session, pipe), TaskCreationOptions.LongRunning));
                }
            }
            if (session.AudioSlot >= 0)
            {
                var pipe = session.Pipes[session.AudioSlot];
                session.Tasks.Add(Task.Factory.StartNew(() => AudioReader(session, pipe), TaskCreationOptions.LongRunning));
                session.Tasks.Add(Task.Factory.StartNew(() => AudioFeeder(session), TaskCreationOptions.LongRunning));
            }
            session.Tasks.Add(Task.Factory.StartNew(() => Ticker(session), TaskCreationOptions.LongRunning));

            var failure = await WaitUntilReadyAsync(session).ConfigureAwait(false);
            if (failure is not null)
            {
                Error = failure;
                KillSession();
                Failed?.Invoke(failure);
                return false;
            }
            return !session.Cts.IsCancellationRequested;
        }
        catch (Exception ex)
        {
            Error = "Playback could not start: " + ex.Message;
            KillSession();
            Failed?.Invoke(Error);
            return false;
        }
        finally { SetBuffering(false); }
    }

    private void SetBuffering(bool value)
    {
        if (IsBuffering == value) return;
        IsBuffering = value;
        BufferingChanged?.Invoke();
    }

    /// <summary>Waits until every viewer has its first picture (and the sound has a little buffered). Returns the reason when that cannot happen.</summary>
    private async Task<string?> WaitUntilReadyAsync(Session session)
    {
        var sw = Stopwatch.StartNew();
        while (!session.Cts.IsCancellationRequested)
        {
            var ready = true;
            foreach (var pipe in session.Pipes)
            {
                if (pipe.Failure is { } why) return why;
                if (pipe.Plan.HasVideo && !pipe.FirstFrameShown)
                {
                    if (pipe.VideoEnded && pipe.ProcessExited) return pipe.FailureText("FFmpeg finished without producing a picture.");
                    ready = false;
                }
            }
            if (session.AudioSlot >= 0 && !session.AudioReady && !session.AudioEnded) ready = false;
            if (ready) return null;
            if (sw.ElapsedMilliseconds > StartTimeoutMs)
                return session.Pipes.Select(p => p.FailureText(null)).FirstOrDefault(t => t is not null) ?? "FFmpeg took too long to produce the first picture.";
            await Task.Delay(10).ConfigureAwait(false);
        }
        return null;
    }

    private void KillSession()
    {
        Session? s;
        lock (_gate) { s = _session; _session = null; }
        if (s is null) return;
        s.Cts.Cancel();
        Process[] running;
        lock (s.Processes) running = s.Processes.ToArray();
        foreach (var p in running) ChildProcesses.Kill(p);
        foreach (var p in s.Pipes) { try { p.Listener?.Stop(); } catch { } try { p.Frames?.CompleteAdding(); } catch { } }
    }

    private void StopSound(Session s)
    {
        Process? ffplay;
        lock (s.AudioLock) { ffplay = s.Ffplay; s.Ffplay = null; }
        ChildProcesses.Kill(ffplay);
    }

    private void StartPipeline(Session session, int slot)
    {
        var plan = _plans[slot];
        var pipe = new Pipeline { Slot = slot, Plan = plan };
        session.Pipes.Add(pipe);
        string? url = null;
        if (slot == session.AudioSlot)
        {
            pipe.Listener = new TcpListener(IPAddress.Loopback, 0);
            pipe.Listener.Start(1);
            url = $"tcp://127.0.0.1:{((IPEndPoint)pipe.Listener.LocalEndpoint).Port}";
        }
        var psi = new ProcessStartInfo(_ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in plan.Live!.Arguments(session.From, url)) psi.ArgumentList.Add(a);
        var process = new Process { StartInfo = psi };
        process.Start();
        ChildProcesses.Track(process);
        process.StandardInput.Close();
        pipe.Process = process;
        lock (session.Processes) session.Processes.Add(process);
        session.Tasks.Add(Task.Factory.StartNew(() => ReadErrors(session, pipe), TaskCreationOptions.LongRunning));
    }

    // ------------------------------------------------------------------ FFmpeg's messages: size and speed of the picture

    private void ReadErrors(Session session, Pipeline pipe)
    {
        var inOutput = false;
        try
        {
            string? line;
            while ((line = pipe.Process.StandardError.ReadLine()) is not null)
            {
                lock (pipe.Tail)
                {
                    pipe.Tail.Add(line);
                    if (pipe.Tail.Count > 40) pipe.Tail.RemoveAt(0);
                }
                if (line.StartsWith("Output #", StringComparison.Ordinal)) { inOutput = true; continue; }
                if (line.StartsWith("Input #", StringComparison.Ordinal)) { inOutput = false; continue; }
                if (!inOutput || pipe.Dims.Task.IsCompleted || !line.Contains("Video:", StringComparison.Ordinal)) continue;
                var size = OutputVideo.Match(line);
                if (!size.Success) continue;
                var fps = FpsText.Match(line);
                var rate = fps.Success && double.TryParse(fps.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f > 0 ? f : 25;
                pipe.Dims.TrySetResult((int.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture), rate));
            }
        }
        catch { /* the process was killed */ }
        finally
        {
            pipe.ProcessExited = true;
            if (!pipe.Dims.Task.IsCompleted && pipe.Plan.HasVideo)
            {
                if (!session.Cts.IsCancellationRequested) pipe.Failure = pipe.FailureText("FFmpeg stopped before it produced a picture.");
                pipe.Dims.TrySetCanceled();
            }
        }
    }

    // ------------------------------------------------------------------ picture

    private void VideoReader(Session session, Pipeline pipe)
    {
        var ct = session.Cts.Token;
        try
        {
            (int W, int H, double Fps) dims;
            try { dims = pipe.Dims.Task.WaitAsync(ct).GetAwaiter().GetResult(); }
            catch { pipe.VideoEnded = true; return; }
            pipe.Width = dims.W; pipe.Height = dims.H; pipe.Fps = dims.Fps;
            lock (_gate)
                if (pipe.Slot < _sources.Count)
                    _sources[pipe.Slot] = _sources[pipe.Slot] with { Width = dims.W, Height = dims.H, Fps = dims.Fps };
            var size = dims.W * dims.H * 4;
            var frames = new BlockingCollection<byte[]>(FrameBuffer);
            var free = new BlockingCollection<byte[]>();
            for (var i = 0; i < FrameBuffer + 3; i++) free.Add(new byte[size]);
            pipe.Frames = frames; pipe.Free = free;
            pipe.FramesReady.Set();

            var stream = pipe.Process.StandardOutput.BaseStream;
            while (!ct.IsCancellationRequested)
            {
                var buffer = free.Take(ct);
                if (!ReadFully(stream, buffer, size)) break;
                frames.Add(buffer, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        catch (IOException) { }
        finally
        {
            pipe.VideoEnded = true;
            try { pipe.Frames?.CompleteAdding(); } catch { }
            pipe.FramesReady.Set();
        }
    }

    private static bool ReadFully(Stream stream, byte[] buffer, int count)
    {
        var read = 0;
        while (read < count)
        {
            var n = stream.Read(buffer, read, count - read);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    /// <summary>Shows each picture when the clock reaches it. The first picture of a session shows at once, so a seek or a pause shows the exact frame.</summary>
    private void FrameLoop(Session session, Pipeline pipe)
    {
        var ct = session.Cts.Token;
        try
        {
            pipe.FramesReady.Wait(ct);
            if (pipe.Frames is null) return;                      // FFmpeg ended before a picture was made
            var seenSteps = 0;
            long k = 0;
            while (!ct.IsCancellationRequested)
            {
                byte[]? buffer;
                try
                {
                    if (!pipe.Frames.TryTake(out buffer, 100, ct))
                    {
                        if (pipe.Frames.IsCompleted) break;
                        continue;
                    }
                }
                catch (InvalidOperationException) { break; }
                var fps = pipe.Fps > 0 ? pipe.Fps : 25;
                var due = session.From + k / fps;
                var deliver = true;
                var steppedNow = false;
                if (k > 0)
                {
                    // wait for the clock, or for a "next frame" request while paused
                    while (!ct.IsCancellationRequested)
                    {
                        bool stepped;
                        lock (_gate) { stepped = !IsPlaying && _stepSerial > seenSteps; if (stepped) seenSteps++; }
                        if (stepped) { lock (_gate) _basePosition = due; steppedNow = true; break; }
                        if (IsPlaying && _clock.IsRunning)
                        {
                            var wait = due - Position;
                            if (wait <= 0) break;
                            if (wait > 0.02) Thread.Sleep(Math.Min(15, (int)(wait * 1000) - 5)); else Thread.Sleep(1);
                        }
                        else Thread.Sleep(5);
                    }
                    if (ct.IsCancellationRequested) break;
                    if (IsPlaying && Position - due > 2.0 / fps) deliver = false;      // running late: drop this picture
                }
                if (deliver) FrameReady?.Invoke(pipe.Slot, new FrameData(buffer, pipe.Width, pipe.Height, due));
                pipe.FirstFrameShown = true;
                pipe.Free?.Add(buffer);
                k++;
                if (k == 1 || steppedNow) PositionChanged?.Invoke(Position);
                if (pipe.Frames.IsCompleted && pipe.Frames.Count == 0) break;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            pipe.Finished = !ct.IsCancellationRequested;
            if (pipe.Finished && !pipe.FirstFrameShown) pipe.VideoEnded = true;
        }
    }

    // ------------------------------------------------------------------ sound

    private void AudioReader(Session session, Pipeline pipe)
    {
        var ct = session.Cts.Token;
        try
        {
            var accept = pipe.Listener!.AcceptTcpClientAsync(ct).AsTask();
            while (!accept.IsCompleted)
            {
                if (ct.IsCancellationRequested) return;
                if (pipe.ProcessExited && !accept.IsCompleted) { session.AudioEnded = true; return; }
                Thread.Sleep(10);
            }
            using var client = accept.GetAwaiter().GetResult();
            var stream = client.GetStream();
            var buffer = new byte[LiveGraph.AudioBytesPerSecond / 50];       // 20 ms of sound
            double time = session.From;
            while (!ct.IsCancellationRequested)
            {
                // stay a few seconds ahead of the speakers, no more: FFmpeg then waits instead of racing to the end
                while (!ct.IsCancellationRequested && session.BufferedEnd - Position > AudioAheadSeconds) Thread.Sleep(10);
                var n = stream.Read(buffer, 0, buffer.Length);
                if (n <= 0) break;
                var data = new byte[n];
                Buffer.BlockCopy(buffer, 0, data, 0, n);
                lock (session.AudioLock)
                {
                    session.Chunks.Add(new AudioChunk(time, data));
                    time += (double)n / LiveGraph.AudioBytesPerSecond;
                    session.BufferedEnd = time;
                    if (time - session.From >= 0.25) session.AudioReady = true;
                    // forget what has been heard long ago
                    var keepFrom = Position - 1.5;
                    var drop = 0;
                    while (drop < session.Chunks.Count - 1 && session.Chunks[drop].Time + 0.02 < keepFrom) drop++;
                    if (drop > 0) { session.Chunks.RemoveRange(0, drop); session.FeedIndex = Math.Max(0, session.FeedIndex - drop); }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
        catch (SocketException) { }
        finally
        {
            session.AudioEnded = true;
            session.AudioReady = true;
        }
    }

    /// <summary>Hands sound to ffplay a little ahead of the clock, while playing. Pausing kills ffplay; playing again starts it at the right spot.</summary>
    private void AudioFeeder(Session session)
    {
        var ct = session.Cts.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!IsPlaying || Muted || _ffplay is null) { StopSound(session); Thread.Sleep(15); continue; }
                if (_volumeChanged) { _volumeChanged = false; StopSound(session); }
                Process? ffplay;
                lock (session.AudioLock) ffplay = session.Ffplay;
                if (ffplay is null || ffplay.HasExited)
                {
                    ffplay = StartFfplay(session);
                    if (ffplay is null) { Thread.Sleep(200); continue; }
                    lock (session.AudioLock)
                    {
                        session.Ffplay = ffplay;
                        var at = Position;
                        session.FeedIndex = Math.Max(0, session.Chunks.FindIndex(c => c.Time + (double)c.Data.Length / LiveGraph.AudioBytesPerSecond > at));
                        if (session.FeedIndex == 0 && session.Chunks.Count > 0 && session.Chunks[0].Time > at + 0.5) session.FeedIndex = 0;
                    }
                }
                AudioChunk? chunk = null;
                lock (session.AudioLock)
                    if (session.FeedIndex >= 0 && session.FeedIndex < session.Chunks.Count) chunk = session.Chunks[session.FeedIndex];
                if (chunk is null) { Thread.Sleep(5); continue; }
                if (chunk.Time - Position > AudioFeedAhead) { Thread.Sleep(10); continue; }
                try
                {
                    var input = ffplay.StandardInput.BaseStream;
                    input.Write(chunk.Data, 0, chunk.Data.Length);
                    input.Flush();
                    lock (session.AudioLock) session.FeedIndex++;
                }
                catch (IOException) { StopSound(session); AudioNote = "Sound stopped (the sound player closed)."; Thread.Sleep(100); }
                catch (ObjectDisposedException) { Thread.Sleep(20); }
                catch (InvalidOperationException) { Thread.Sleep(20); }
            }
        }
        catch (OperationCanceledException) { }
        finally { StopSound(session); }
    }

    private Process? StartFfplay(Session session)
    {
        try
        {
            var psi = new ProcessStartInfo(_ffplay!)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true,
            };
            foreach (var a in new[] { "-nodisp", "-autoexit", "-nostats", "-hide_banner", "-loglevel", "error", "-f", "s16le",
                "-ar", LiveGraph.SampleRate.ToString(CultureInfo.InvariantCulture), "-ac", LiveGraph.Channels.ToString(CultureInfo.InvariantCulture),
                "-volume", Math.Clamp(Volume, 0, 100).ToString(CultureInfo.InvariantCulture), "-i", "pipe:0" })
                psi.ArgumentList.Add(a);
            var process = Process.Start(psi)!;
            ChildProcesses.Track(process);
            lock (session.Processes) session.Processes.Add(process);
            // drain output so the process never blocks on a full pipe
            _ = Task.Run(async () => { try { await process.StandardError.ReadToEndAsync().ConfigureAwait(false); } catch { } });
            _ = Task.Run(async () =>
            {
                try
                {
                    await process.WaitForExitAsync().ConfigureAwait(false);
                    if (!session.Cts.IsCancellationRequested && IsPlaying && process.ExitCode != 0)
                        AudioNote = "Sound could not be played (no audio device, or ffplay failed to start).";
                }
                catch { }
            });
            return process;
        }
        catch (Exception ex)
        {
            AudioNote = "Sound could not be started: " + ex.Message;
            return null;
        }
    }

    // ------------------------------------------------------------------ position and the end

    private void Ticker(Session session)
    {
        var ct = session.Cts.Token;
        while (!ct.IsCancellationRequested)
        {
            Thread.Sleep(25);
            if (ct.IsCancellationRequested) return;
            if (!IsPlaying || !_clock.IsRunning) continue;
            var pos = Position;
            PositionChanged?.Invoke(pos);
            var atDuration = Duration > 0 && pos >= Duration - 0.001;
            var videoDone = session.AllVideoDone;
            var soundOnlyDone = !session.HasVideo && session.AudioEnded && pos >= session.BufferedEnd - 0.02;
            if (atDuration || videoDone || soundOnlyDone)
            {
                _ = EndedAsync(session, pos);
                return;
            }
        }
    }

    private async Task EndedAsync(Session session, double position)
    {
        await _op.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_gate) { if (_session != session || _disposed) return; }
            if (Loop)
            {
                lock (_gate) { IsPlaying = false; _clock.Reset(); }
                if (!await StartSessionAsync(0).ConfigureAwait(false)) return;
                int intent;
                lock (_gate) intent = ++_intent;
                await BeginPlayingAsync(intent).ConfigureAwait(false);
                return;
            }
            lock (_gate) { _basePosition = Duration > 0 ? Duration : position; IsPlaying = false; _clock.Reset(); _intent++; }
            session.Finished = true;
            KillSession();                                             // nothing keeps running once it has ended
            PlayingChanged?.Invoke();
            PositionChanged?.Invoke(_basePosition);
            Ended?.Invoke();
        }
        finally { _op.Release(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    // ------------------------------------------------------------------ bookkeeping

    private sealed record AudioChunk(double Time, byte[] Data);

    private sealed class Pipeline
    {
        public int Slot;
        public PreviewPlan Plan = null!;
        public Process Process = null!;
        public TcpListener? Listener;
        public readonly TaskCompletionSource<(int W, int H, double Fps)> Dims = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly ManualResetEventSlim FramesReady = new(false);
        public BlockingCollection<byte[]>? Frames;
        public BlockingCollection<byte[]>? Free;
        public int Width, Height;
        public double Fps = 25;
        public volatile bool VideoEnded, Finished, FirstFrameShown, ProcessExited;
        public volatile string? Failure;
        public readonly List<string> Tail = new();

        /// <summary>The last useful line FFmpeg said, with a fallback sentence in front of it when given.</summary>
        public string? FailureText(string? fallback)
        {
            string last;
            lock (Tail)
                last = Tail.LastOrDefault(l => l.Trim().Length > 0 && !l.StartsWith("Output #", StringComparison.Ordinal) && !l.TrimStart().StartsWith("Stream #", StringComparison.Ordinal)) ?? "";
            if (fallback is null) return ProcessExited ? last.Trim() : null;
            return last.Length == 0 ? fallback : fallback + " " + last.Trim();
        }
    }

    private sealed class Session
    {
        public CancellationTokenSource Cts { get; } = new();
        public double From;
        public int AudioSlot = -1;
        public List<Process> Processes { get; } = new();
        public List<Pipeline> Pipes { get; } = new();
        public List<Task> Tasks { get; } = new();
        public readonly object AudioLock = new();
        public List<AudioChunk> Chunks { get; } = new();
        public int FeedIndex;
        public double BufferedEnd;
        public Process? Ffplay;
        public volatile bool AudioReady, AudioEnded, Finished;
        public bool HasVideo => Pipes.Any(p => p.Plan.HasVideo);
        /// <summary>Every viewer's last picture has been shown.</summary>
        public bool AllVideoDone => HasVideo && Pipes.Where(p => p.Plan.HasVideo).All(p => p.Finished);
    }
}
