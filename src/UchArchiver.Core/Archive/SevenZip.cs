using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UchArchiver.Core.Archive;

/// <summary>Drives 7z.exe to create FAT32-sized multi-volume archives and to verify them.</summary>
/// <param name="listFileDir">Folder for the temporary file list (default: the user's temp folder).</param>
public sealed partial class SevenZip(string exePath, string? listFileDir = null)
{
    public string ExePath { get; } = exePath;

    /// <summary>
    /// Archives <paramref name="relativePaths"/> (relative to <paramref name="sourceDir"/>) into
    /// outputDir\baseName.001, .002, ... The trailing dot on the archive name makes 7-Zip use the
    /// NNNNN.001 naming instead of NNNNN.7z.001.
    /// </summary>
    public async Task CreateAsync(string outputDir, string baseName, string sourceDir, IReadOnlyList<string> relativePaths,
        string password, long volumeBytes, int level, IProgress<int>? percent, CancellationToken ct)
    {
        var listFile = Path.Combine(listFileDir ?? Path.GetTempPath(), $"uch-list-{Guid.NewGuid():N}.txt");
        try
        {
            // 7-Zip trims whitespace from unquoted list-file lines; quoting keeps names like " lead.txt" intact
            // (Windows file names cannot contain '"').
            await File.WriteAllLinesAsync(listFile, relativePaths.Select(p => "\"" + p.Replace('/', '\\') + "\""), new UTF8Encoding(false), ct);
            string[] args =
            [
                "a", "-t7z", $"-mx={level.ToString(CultureInfo.InvariantCulture)}", "-m0=lzma2", "-mhe=on",
                $"-p{password}", $"-v{volumeBytes.ToString(CultureInfo.InvariantCulture)}b",
                "-scsUTF-8", "-sccUTF-8", "-bsp1", "-bso0", "-y",
                Path.Combine(outputDir, baseName) + ".", "@" + listFile,
            ];
            var (exit, _, stderr) = await RunAsync(args, sourceDir, percent, ct);
            if (exit != 0)
                throw new InvalidOperationException(
                    $"7-Zip failed with exit code {exit}: {stderr.Trim()}".Replace(password, "***", StringComparison.Ordinal));
        }
        finally
        {
            try { File.Delete(listFile); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Tests the archive. 7-Zip falls back to the plain split container on a wrong password and still
    /// reports success, so the inner archive type must be confirmed as 7z.
    /// </summary>
    public async Task<bool> VerifyAsync(string firstVolumePath, string password, CancellationToken ct)
    {
        var (exit, stdout, _) = await RunAsync(["t", $"-p{password}", "-sccUTF-8", "-y", firstVolumePath], null, null, ct);
        if (exit != 0) return false;
        var lines = stdout.Split('\n').Select(l => l.Trim()).ToList();
        return lines.Contains("Type = 7z") && lines.Contains("Everything is Ok");
    }

    /// <summary>
    /// Whether the archive opens with this password. Reads only its (encrypted) list of files, so it is quick for any
    /// size; a missing part also makes it fail. See <see cref="VerifyAsync"/> for the type check.
    /// </summary>
    public async Task<bool> OpensAsync(string firstVolumePath, string password, CancellationToken ct)
    {
        var (exit, stdout, _) = await RunAsync(["l", $"-p{password}", "-sccUTF-8", "-y", firstVolumePath], null, null, ct);
        return exit == 0 && stdout.Split('\n').Any(l => l.Trim() == "Type = 7z");
    }

    private async Task<(int Exit, string Stdout, string Stderr)> RunAsync(
        IEnumerable<string> args, string? workingDir, IProgress<int>? percent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (workingDir is not null) psi.WorkingDirectory = workingDir;
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start 7-Zip.");
        await using var reg = ct.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        });

        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var stdout = await ReadStdoutAsync(process.StandardOutput, percent);
        var stderr = await stderrTask;
        await process.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        return (process.ExitCode, stdout, stderr);
    }

    /// <summary>Reads stdout as a character stream: 7-Zip redraws progress with backspaces, not newlines.</summary>
    private static async Task<string> ReadStdoutAsync(StreamReader reader, IProgress<int>? percent)
    {
        var all = new StringBuilder();
        var segment = new StringBuilder();
        var buffer = new char[4096];
        int n;
        while ((n = await reader.ReadAsync(buffer, CancellationToken.None)) > 0)
        {
            all.Append(buffer, 0, n);
            if (percent is null) continue;
            for (var i = 0; i < n; i++)
            {
                var c = buffer[i];
                if (c is '\b' or '\r' or '\n')
                {
                    ReportPercent(segment, percent);
                    segment.Clear();
                }
                else
                {
                    segment.Append(c);
                }
            }
        }
        if (percent is not null) ReportPercent(segment, percent);
        return all.ToString();
    }

    private static void ReportPercent(StringBuilder segment, IProgress<int> percent)
    {
        var m = PercentRegex().Match(segment.ToString());
        if (m.Success && int.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var p) && p is >= 0 and <= 100)
            percent.Report(p);
    }

    [GeneratedRegex(@"^\s*(\d{1,3})%")]
    private static partial Regex PercentRegex();
}
