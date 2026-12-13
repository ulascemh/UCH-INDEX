using System.Diagnostics;
using System.Text;
using UchArchiver.Core.Archive;

namespace UchArchiver.Core.Tests;

[Collection("SevenZip")]
public class SevenZipTests
{
    private const string Pw = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly SevenZip Zip = new(ToolPaths.SevenZipExe());

    private static string[] Names(string dir) =>
        Directory.GetFiles(dir).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    /// <summary>Runs 7z directly and returns stdout (UTF-8).</summary>
    internal static string Run7z(params string[] args)
    {
        var psi = new ProcessStartInfo(ToolPaths.SevenZipExe())
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8, CreateNoWindow = true,
        };
        psi.ArgumentList.Add(args[0]);
        psi.ArgumentList.Add("-sccUTF-8");
        foreach (var a in args.Skip(1)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        return stdout;
    }

    [Fact]
    public void ToolPaths_ResolvesBundled7z() => Assert.True(File.Exists(ToolPaths.SevenZipExe()));

    [Fact]
    public void ToolPaths_Missing_ThrowsWithPath()
    {
        var ex = Assert.Throws<FileNotFoundException>(() => ToolPaths.SevenZipExe(Path.GetTempPath()));
        Assert.Contains("7z.exe", ex.Message);
    }

    [Fact]
    public async Task Create_SmallFolder_ProducesSingle001()
    {
        using var src = new TempDir();
        using var outDir = new TempDir();
        src.File("a.txt", "hello");
        await Zip.CreateAsync(outDir.Path, "00001", src.Path, ["a.txt"], Pw, 4294967295, 1, null, CancellationToken.None);
        Assert.Equal(["00001.001"], Names(outDir.Path));
    }

    [Fact]
    public async Task Create_WithSmallVolumes_Produces001_002_003()
    {
        using var src = new TempDir();
        using var outDir = new TempDir();
        src.File("big.bin", TempDir.Random(2_500_000));
        await Zip.CreateAsync(outDir.Path, "00012", src.Path, ["big.bin"], Pw, 1024 * 1024, 1, null, CancellationToken.None);
        Assert.Equal(["00012.001", "00012.002", "00012.003"], Names(outDir.Path));
    }

    [Fact]
    public async Task Verify_CorrectPassword_True()
    {
        using var src = new TempDir();
        using var outDir = new TempDir();
        src.File("big.bin", TempDir.Random(2_500_000));
        await Zip.CreateAsync(outDir.Path, "00012", src.Path, ["big.bin"], Pw, 1024 * 1024, 1, null, CancellationToken.None);
        Assert.True(await Zip.VerifyAsync(Path.Combine(outDir.Path, "00012.001"), Pw, CancellationToken.None));
    }

    [Fact]
    public async Task Verify_WrongPassword_False()
    {
        using var src = new TempDir();
        using var outDir = new TempDir();
        src.File("big.bin", TempDir.Random(2_500_000));
        await Zip.CreateAsync(outDir.Path, "00012", src.Path, ["big.bin"], Pw, 1024 * 1024, 1, null, CancellationToken.None);
        Assert.False(await Zip.VerifyAsync(Path.Combine(outDir.Path, "00012.001"), "wrong", CancellationToken.None));
    }

    [Fact]
    public async Task Verify_SingleVolume_WrongPassword_False()
    {
        using var src = new TempDir();
        using var outDir = new TempDir();
        src.File("a.txt", "hello");
        await Zip.CreateAsync(outDir.Path, "00001", src.Path, ["a.txt"], Pw, 4294967295, 1, null, CancellationToken.None);
        var first = Path.Combine(outDir.Path, "00001.001");
        Assert.True(await Zip.VerifyAsync(first, Pw, CancellationToken.None));
        Assert.False(await Zip.VerifyAsync(first, "wrong", CancellationToken.None));
    }

    [Fact]
    public async Task Create_UnicodeAndSpaces_RoundTrip()
    {
        using var src = new TempDir();
        using var outDir = new TempDir();
        var rel = Path.Combine("Çağrı müzik", "şarkı 1.txt");
        src.File(rel, "s");
        await Zip.CreateAsync(outDir.Path, "00002", src.Path, ["Çağrı müzik/şarkı 1.txt"], Pw, 4294967295, 1, null, CancellationToken.None);
        var listing = Run7z("l", "-slt", "-p" + Pw, Path.Combine(outDir.Path, "00002.001"));
        Assert.Contains(@"Path = Çağrı müzik\şarkı 1.txt", listing);
    }

    [Fact]
    public async Task Create_HeadersEncrypted()
    {
        using var src = new TempDir();
        using var outDir = new TempDir();
        src.File("secret-name.txt", "s");
        await Zip.CreateAsync(outDir.Path, "00003", src.Path, ["secret-name.txt"], Pw, 4294967295, 1, null, CancellationToken.None);
        var listing = Run7z("l", "-slt", "-pwrong", Path.Combine(outDir.Path, "00003.001"));
        Assert.DoesNotContain("secret-name", listing);
    }

    [Fact]
    public async Task Create_ReportsProgress()
    {
        using var src = new TempDir();
        using var outDir = new TempDir();
        src.File("big.bin", TempDir.Random(8_000_000));
        var values = new List<int>();
        await Zip.CreateAsync(outDir.Path, "00004", src.Path, ["big.bin"], Pw, 4294967295, 5,
            new SyncProgress<int>(v => { lock (values) values.Add(v); }), CancellationToken.None);
        Assert.NotEmpty(values);
        Assert.All(values, v => Assert.InRange(v, 0, 100));
    }

    [Fact]
    public async Task Create_Cancelled_Throws()
    {
        using var src = new TempDir();
        using var outDir = new TempDir();
        src.File("big.bin", TempDir.Random(64_000_000));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Zip.CreateAsync(outDir.Path, "00005", src.Path, ["big.bin"], Pw, 4294967295, 9, null, cts.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Create_MissingSourceFile_ThrowsWithoutPassword()
    {
        using var src = new TempDir();
        using var outDir = new TempDir();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Zip.CreateAsync(outDir.Path, "00006", src.Path, ["does-not-exist.txt"], Pw, 4294967295, 1, null, CancellationToken.None));
        Assert.DoesNotContain(Pw, ex.Message);
        Assert.Contains("7-Zip", ex.Message);
    }

    [Fact]
    public async Task Create_DeletesTempListFile()
    {
        using var src = new TempDir();
        using var outDir = new TempDir();
        using var listDir = new TempDir();
        src.File("a.txt", "a");
        // A private list-file folder: other test processes create list files in %TEMP% concurrently.
        var zip = new SevenZip(ToolPaths.SevenZipExe(), listDir.Path);
        await zip.CreateAsync(outDir.Path, "00007", src.Path, ["a.txt"], Pw, 4294967295, 1, null, CancellationToken.None);
        Assert.Empty(Directory.GetFiles(listDir.Path));
    }
}
