using System.Diagnostics;

namespace UchArchiver.Core.Media;

/// <summary>Runs ffmpeg/ffprobe and returns standard output; kills the process on timeout or cancel.</summary>
public static class FfmpegRunner
{
    public static async Task<byte[]> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {exe}.");
        p.StandardInput.Close();
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        using var stdout = new MemoryStream();
        var outTask = p.StandardOutput.BaseStream.CopyToAsync(stdout, CancellationToken.None);
        var errTask = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await p.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException($"{Path.GetFileName(exe)} did not finish within {timeout.TotalSeconds:0.#} s.");
        }
        await outTask;
        var err = await errTask;
        if (p.ExitCode != 0)
        {
            var tail = err.Length > 500 ? err[^500..] : err;
            throw new InvalidOperationException($"{Path.GetFileName(exe)} failed (exit {p.ExitCode}): {tail.Trim()}");
        }
        return stdout.ToArray();
    }
}
