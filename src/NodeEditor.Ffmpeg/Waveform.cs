using System.Diagnostics;
using System.Globalization;

namespace NodeEditor.Ffmpeg;

/// <summary>
/// The loudness of a sound over time, small enough to draw: the highest level in each 5 milliseconds (0 = silence, 1 = the loudest possible).
/// It is read by decoding the sound to a quiet 8 kHz mono stream and keeping the peaks, so it is quick even for long files.
/// </summary>
public sealed class Waveform
{
    public const int SampleRate = 8000;
    public const int PeaksPerSecond = 200;
    private const int BlockSamples = SampleRate / PeaksPerSecond;

    public Waveform(float[] peaks) { Peaks = peaks; }

    public float[] Peaks { get; }

    /// <summary>How long the sound is, as found by reading all of it.</summary>
    public double Seconds => Peaks.Length / (double)PeaksPerSecond;

    /// <summary>The highest peak (what the picture is scaled to so a quiet recording is still readable).</summary>
    public float Loudest => Peaks.Length == 0 ? 0 : Peaks.Max();

    /// <summary>Reads 16-bit little-endian mono samples until the stream ends and keeps the peak of every block.</summary>
    public static Waveform FromPcm(Stream pcm, CancellationToken ct = default)
    {
        var peaks = new List<float>();
        var buffer = new byte[BlockSamples * 2 * 64];
        var carry = 0;
        var blockMax = 0;
        var inBlock = 0;
        int read;
        while ((read = pcm.Read(buffer, carry, buffer.Length - carry)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            var bytes = carry + read;
            var usable = bytes & ~1;
            for (var i = 0; i < usable; i += 2)
            {
                var v = Math.Abs((int)(short)(buffer[i] | (buffer[i + 1] << 8)));
                if (v > blockMax) blockMax = v;
                if (++inBlock == BlockSamples) { peaks.Add(Math.Min(1f, blockMax / 32768f)); blockMax = 0; inBlock = 0; }
            }
            carry = bytes - usable;
            if (carry > 0) buffer[0] = buffer[usable];
        }
        if (inBlock > 0) peaks.Add(Math.Min(1f, blockMax / 32768f));
        return new Waveform(peaks.ToArray());
    }

    /// <summary>The peaks for a picture <paramref name="columns"/> wide that stands for <paramref name="totalSeconds"/>: the highest peak under each column.</summary>
    public float[] Columns(int columns, double totalSeconds)
    {
        var result = new float[Math.Max(1, columns)];
        if (Peaks.Length == 0 || totalSeconds <= 0) return result;
        var perColumn = totalSeconds * PeaksPerSecond / result.Length;
        for (var c = 0; c < result.Length; c++)
        {
            var from = (int)Math.Floor(c * perColumn);
            var to = Math.Max(from + 1, (int)Math.Ceiling((c + 1) * perColumn));
            if (from >= Peaks.Length) break;
            var top = 0f;
            for (var i = from; i < Math.Min(to, Peaks.Length); i++) if (Peaks[i] > top) top = Peaks[i];
            result[c] = top;
        }
        return result;
    }

    /// <summary>The peaks for a picture <paramref name="columns"/> wide that shows the part of the sound from <paramref name="from"/> to <paramref name="to"/> seconds (zoomed in or out): the highest peak under each column.</summary>
    public float[] Range(int columns, double from, double to)
    {
        var result = new float[Math.Max(1, columns)];
        if (Peaks.Length == 0 || to <= from) return result;
        var perColumn = (to - from) * PeaksPerSecond / result.Length;
        var first = from * PeaksPerSecond;
        for (var c = 0; c < result.Length; c++)
        {
            var a = (int)Math.Floor(first + c * perColumn);
            var b = Math.Max(a + 1, (int)Math.Ceiling(first + (c + 1) * perColumn));
            if (b <= 0) continue;
            if (a >= Peaks.Length) break;
            var top = 0f;
            for (var i = Math.Max(0, a); i < Math.Min(b, Peaks.Length); i++) if (Peaks[i] > top) top = Peaks[i];
            result[c] = top;
        }
        return result;
    }

    /// <summary>Runs FFmpeg for the sound of <paramref name="graph"/> and reads its waveform. Cancelling stops FFmpeg.</summary>
    public static async Task<Waveform> ReadAsync(string ffmpeg, LiveGraph graph, CancellationToken ct)
    {
        var info = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in graph.WaveformArguments()) info.ArgumentList.Add(a);
        using var process = new Process { StartInfo = info };
        process.Start();
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        using var stop = ct.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { /* already gone */ } });
        try
        {
            var wave = await Task.Run(() => FromPcm(process.StandardOutput.BaseStream, ct), ct).ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            if (process.ExitCode != 0 && wave.Peaks.Length == 0)
            {
                var line = (await errors.ConfigureAwait(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
                throw new InvalidOperationException(line ?? "FFmpeg could not read the sound.");
            }
            return wave;
        }
        catch (OperationCanceledException) { try { if (!process.HasExited) process.Kill(true); } catch { } throw; }
    }
}
