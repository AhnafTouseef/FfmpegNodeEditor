using System.Diagnostics;

namespace NodeEditor.Ffmpeg;

/// <summary>One picture from the graph, as PNG bytes (for the rectangle picker).</summary>
public static class FrameGrab
{
    public static async Task<byte[]> ReadAsync(string ffmpeg, LiveGraph graph, double position, CancellationToken ct)
    {
        var info = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in graph.FrameArguments(position)) info.ArgumentList.Add(a);
        using var process = new Process { StartInfo = info };
        process.Start();
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        using var stop = ct.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { /* already gone */ } });
        try
        {
            using var png = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(png, ct).ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            if (png.Length < 24)
            {
                var line = (await errors.ConfigureAwait(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
                throw new InvalidOperationException(line ?? "FFmpeg could not make a picture here (the position may be past the end).");
            }
            return png.ToArray();
        }
        catch (OperationCanceledException) { try { if (!process.HasExited) process.Kill(true); } catch { } throw; }
    }

    /// <summary>The width and height written in a PNG's header, or null when the bytes are not a PNG.</summary>
    public static (int Width, int Height)? Size(byte[] png) =>
        png.Length >= 24 && png[0] == 0x89 && png[1] == 'P'
            ? (png[16] << 24 | png[17] << 16 | png[18] << 8 | png[19], png[20] << 24 | png[21] << 16 | png[22] << 8 | png[23])
            : null;
}
