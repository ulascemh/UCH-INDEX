using UchArchiver.Core.Archive;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Tests;

[Collection("SevenZip")]
public sealed class ArchiveJobTests : IDisposable
{
    private readonly TempDir _vaultDir = new();
    private readonly TempDir _src = new();
    private readonly TempDir _target = new();
    private readonly Vault _vault;
    private readonly VaultRepository _repo;
    private readonly SevenZip _zip = new(ToolPaths.SevenZipExe());
    private readonly ConsoleLog _log = new();

    public ArchiveJobTests()
    {
        _vault = Vault.Create(Path.Combine(_vaultDir.Path, "vault.db"), "pw", KdfParams.Fast);
        _repo = new VaultRepository(_vault);
    }

    public void Dispose()
    {
        _vault.Dispose();
        _vaultDir.Dispose();
        _src.Dispose();
        _target.Dispose();
    }

    private ArchiveJob Job(Func<string, long>? probe = null) => new(_vault, _repo, _zip, _log, probe);

    private ArchiveRequest Req(long volumeBytes = VolumePlanner.ChunkBytes, IReadOnlySet<string>? exclude = null) =>
        new(_src.Path, _target.Path, ArchiveType.Other, new ArchiveFields { Name = "Family photos", Tags = ["family"] },
            exclude, volumeBytes, CompressionLevel: 1);

    private bool Opens(string path, string password) => _zip.OpensAsync(path, password, CancellationToken.None).GetAwaiter().GetResult();

    private string[] TargetFiles() => Directory.GetFiles(_target.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    [Fact]
    public async Task Run_NestedFolder_CreatesVerifiedArchive_AndVaultRow()
    {
        _src.File(Path.Combine("sub", "a.txt"), "a");
        _src.File(Path.Combine("sub", "deep", "b.bin"), TempDir.Random(1000));
        _src.File(Path.Combine("Çağrı", "ş.txt"), "ş");

        var result = await Job().RunAsync(Req(), null, CancellationToken.None);

        Assert.Equal(1, result.Number);
        Assert.Equal(["00001.001"], TargetFiles());
        Assert.Equal([Path.Combine(_target.Path, "00001.001")], result.VolumePaths);
        Assert.True(await _zip.VerifyAsync(result.VolumePaths[0], result.Password, CancellationToken.None));
        var stored = Assert.Single(_repo.LoadAll());
        Assert.Equal(result.ArchiveId, stored.Id);
        Assert.Equal(["sub/a.txt", "sub/deep/b.bin", "Çağrı/ş.txt"], stored.Files.Select(f => f.File.RelativePath).Order(StringComparer.Ordinal));
        Assert.Equal(1 + 1000 + 2, stored.Record.TotalBytes);
        Assert.Equal(_target.Path, stored.Record.Root);
        Assert.Equal("Family photos", stored.Record.Fields.Name);
        Assert.Equal(result.Password, _repo.GetPassword(result.ArchiveId));
        Assert.Matches("^[0-9a-f]{64}$", result.Password);
        var listing = SevenZipTests.Run7z("l", "-slt", "-p" + result.Password, result.VolumePaths[0]);
        Assert.Contains(@"Path = Çağrı\ş.txt", listing);
        Assert.Contains(@"Path = sub\deep\b.bin", listing);
    }

    [Fact]
    public async Task Run_SmallVolumes_RecordsActualVolumeCount()
    {
        _src.File("big.bin", TempDir.Random(2_500_000));
        var result = await Job().RunAsync(Req(volumeBytes: 1024 * 1024), null, CancellationToken.None);
        Assert.Equal(["00001.001", "00001.002", "00001.003"], TargetFiles());
        Assert.Equal(3, Assert.Single(_repo.LoadAll()).Record.Volumes);
        Assert.Equal(3, result.VolumePaths.Count);
    }

    [Fact]
    public async Task Run_SecondArchive_GetsNumber2()
    {
        _src.File("a.txt", "a");
        await Job().RunAsync(Req(), null, CancellationToken.None);
        var second = await Job().RunAsync(Req(), null, CancellationToken.None);
        Assert.Equal(2, second.Number);
        Assert.Equal(["00001.001", "00002.001"], TargetFiles());
    }

    [Fact]
    public async Task Run_SameContent_SamePassword()
    {
        _src.File("a.txt", "a");
        var first = await Job().RunAsync(Req(), null, CancellationToken.None);
        var second = await Job().RunAsync(Req(), null, CancellationToken.None);
        Assert.Equal(first.Password, second.Password);
    }

    [Fact]
    public async Task Run_EmptyFolder_Throws_NoNumberReserved()
    {
        Directory.CreateDirectory(Path.Combine(_src.Path, "empty-sub"));
        await Assert.ThrowsAsync<ArgumentException>(() => Job().RunAsync(Req(), null, CancellationToken.None));
        _src.File("a.txt", "a");
        Assert.Equal(1, (await Job().RunAsync(Req(), null, CancellationToken.None)).Number);
    }

    [Fact]
    public async Task Run_InsufficientSpace_Throws_NothingWritten()
    {
        _src.File("a.txt", "a");
        await Assert.ThrowsAsync<InsufficientSpaceException>(() => Job(_ => 10).RunAsync(Req(), null, CancellationToken.None));
        Assert.Empty(TargetFiles());
        Assert.Empty(_repo.LoadAll());
    }

    [Fact]
    public async Task Run_MissingTargetRoot_Throws()
    {
        _src.File("a.txt", "a");
        var req = Req() with { TargetRoot = Path.Combine(_target.Path, "missing") };
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => Job().RunAsync(req, null, CancellationToken.None));
        Assert.Empty(_repo.LoadAll());
    }

    [Fact]
    public async Task Run_ExistingVolumeOnTarget_SkipsNumber_ExistingFileUntouched()
    {
        _src.File("a.txt", "a");
        var existing = _target.File("00001.001", "do not touch");
        var result = await Job().RunAsync(Req(), null, CancellationToken.None);
        Assert.Equal(2, result.Number);
        Assert.Equal("do not touch", File.ReadAllText(existing));
        Assert.Equal(["00001.001", "00002.001"], TargetFiles());
    }

    [Fact]
    public async Task Run_Cancelled_DeletesPartialVolumes_NoVaultRow()
    {
        _src.File("big.bin", TempDir.Random(40_000_000));
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<JobProgress>(p =>
        {
            if (p.Stage == "Compressing" && Directory.GetFiles(_target.Path).Length > 0) cts.Cancel();
        });
        var watcher = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested && Directory.GetFiles(_target.Path).Length == 0) await Task.Delay(10);
            cts.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Job().RunAsync(Req(volumeBytes: 1024 * 1024) with { CompressionLevel = 9 }, progress, cts.Token));
        await watcher;
        Assert.Empty(TargetFiles());
        Assert.Empty(_repo.LoadAll());
    }

    [Fact]
    public async Task Run_LogNeverContainsPassword()
    {
        _src.File("a.txt", "a");
        var result = await Job().RunAsync(Req(), null, CancellationToken.None);
        Assert.NotEmpty(_log.Snapshot());
        Assert.All(_log.Snapshot(), e => Assert.DoesNotContain(result.Password, e.Message));
    }

    [Fact]
    public async Task Run_ExcludedFiles_NotInArchive_NorVault()
    {
        _src.File("keep.txt", "k");
        _src.File(Path.Combine("sub", "drop.txt"), "d");
        var result = await Job().RunAsync(Req(exclude: new HashSet<string> { "sub/drop.txt" }), null, CancellationToken.None);
        Assert.Equal(["keep.txt"], Assert.Single(_repo.LoadAll()).Files.Select(f => f.File.RelativePath));
        var listing = SevenZipTests.Run7z("l", "-slt", "-p" + result.Password, result.VolumePaths[0]);
        Assert.DoesNotContain("drop.txt", listing);
    }

    [Fact]
    public async Task Run_ReportsStagesInOrder()
    {
        _src.File("a.txt", "a");
        var stages = new List<string>();
        await Job().RunAsync(Req(), new SyncProgress<JobProgress>(p => { lock (stages) if (stages.LastOrDefault() != p.Stage) stages.Add(p.Stage); }), CancellationToken.None);
        Assert.Equal(["Hashing", "Compressing", "Verifying", "Saving"], stages);
    }

    [Fact]
    public async Task Run_HandlerThrowsAfterCommit_KeepsArchive()
    {
        _src.File("a.txt", "a");
        var progress = new SyncProgress<JobProgress>(p =>
        {
            if (p.Stage == "Saving" && p.Percent == 100) throw new InvalidOperationException("UI handler failure");
        });
        var result = await Job().RunAsync(Req(), progress, CancellationToken.None);
        Assert.Equal(["00001.001"], TargetFiles());
        Assert.Equal(result.ArchiveId, Assert.Single(_repo.LoadAll()).Id);
    }

    [Fact]
    public async Task Run_EmptySubfolders_PreservedInArchive_AndRecorded()
    {
        _src.File("a.txt", "a");
        Directory.CreateDirectory(Path.Combine(_src.Path, "logs"));
        Directory.CreateDirectory(Path.Combine(_src.Path, "x", "y"));
        var result = await Job().RunAsync(Req(), null, CancellationToken.None);
        var listing = SevenZipTests.Run7z("l", "-slt", "-p" + result.Password, result.VolumePaths[0]);
        Assert.Contains("Path = logs\r\n", listing.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        Assert.Contains("Path = x\\y", listing);
        Assert.Equal(["logs", "x/y"], Assert.Single(_repo.LoadAll()).Record.EmptyDirectories);
    }

    [Fact]
    public async Task Run_LeadingSpaceFileName_Archived()
    {
        _src.File(" lead.txt", "l");
        _src.File(Path.Combine(" sp dir", "in", " z.txt"), "z");
        var result = await Job().RunAsync(Req(), null, CancellationToken.None);
        var listing = SevenZipTests.Run7z("l", "-slt", "-p" + result.Password, result.VolumePaths[0]);
        Assert.Contains("Path =  lead.txt", listing);
        Assert.Contains(@"Path =  sp dir\in\ z.txt", listing);
    }

    [Fact]
    public async Task Run_SkipsNumbersUsedOnAnyKnownRoot()
    {
        using var other = new TempDir();
        other.File("00001.001", "old");
        other.File("00005.001", "old");
        other.File("00005.002", "old");
        _src.File("a.txt", "a");
        var result = await Job().RunAsync(Req() with { KnownRoots = [other.Path, _target.Path] }, null, CancellationToken.None);
        Assert.Equal(2, result.Number);
        Assert.Equal(["00002.001"], TargetFiles());
        var next = await Job().RunAsync(Req() with { KnownRoots = [other.Path, _target.Path] }, null, CancellationToken.None);
        Assert.Equal(3, next.Number);
    }

    [Fact]
    public async Task Run_FillsTheGapOfARemovedArchive()
    {
        _src.File("a.txt", "a");
        await Job().RunAsync(Req(), null, CancellationToken.None);
        var second = await Job().RunAsync(Req(), null, CancellationToken.None);
        await Job().RunAsync(Req(), null, CancellationToken.None);
        File.Delete(second.VolumePaths[0]);
        // Deleted in File Explorer, but still in the vault: not free yet.
        Assert.Equal(4, (await Job().RunAsync(Req(), null, CancellationToken.None)).Number);
        new ArchiveNumbers(_repo, _log, Opens).Remove(second.ArchiveId, [_target.Path]);
        Assert.Equal(2, (await Job().RunAsync(Req(), null, CancellationToken.None)).Number);
        Assert.Equal(5, (await Job().RunAsync(Req(), null, CancellationToken.None)).Number);
    }

    [Fact]
    public async Task Run_LocationNotConnected_ContinuesAfterTheHighestEverSeen()
    {
        _src.File("a.txt", "a");
        _target.File("00005.001", "old");
        _vault.EnsureNextArchiveNumberAtLeast(9);
        var offline = Path.Combine(Path.GetTempPath(), "uch-offline-" + Guid.NewGuid());
        Assert.Equal(9, (await Job().RunAsync(Req() with { KnownRoots = [offline] }, null, CancellationToken.None)).Number);
        Assert.Equal(10, (await Job().RunAsync(Req() with { KnownRoots = [offline] }, null, CancellationToken.None)).Number);
        Assert.Equal(1, (await Job().RunAsync(Req(), null, CancellationToken.None)).Number);
    }

    [Fact]
    public async Task ChangeNumber_SplitArchive_StillOpensWithItsPassword()
    {
        _src.File("big.bin", TempDir.Random(2_500_000));
        var result = await Job().RunAsync(Req(volumeBytes: 1024 * 1024), null, CancellationToken.None);
        Assert.False(Opens(result.VolumePaths[0], "wrong"));
        File.Move(result.VolumePaths[1], result.VolumePaths[1] + "x");
        Assert.False(Opens(result.VolumePaths[0], result.Password));
        File.Move(result.VolumePaths[1] + "x", result.VolumePaths[1]);
        new ArchiveNumbers(_repo, _log, Opens).Change(result.ArchiveId, 42, [_target.Path]);
        Assert.Equal(["00042.001", "00042.002", "00042.003"], TargetFiles());
        Assert.True(await _zip.VerifyAsync(Path.Combine(_target.Path, "00042.001"), _repo.GetPassword(result.ArchiveId), CancellationToken.None));
        Assert.Equal(1, (await Job().RunAsync(Req(), null, CancellationToken.None)).Number);
    }

    [Fact]
    public async Task Run_StoresFileTags_PasswordIsTheSameWithoutThem()
    {
        _src.File(Path.Combine("sub", "a.txt"), "a");
        _src.File("b.txt", "b");
        var plain = await Job().RunAsync(Req(), null, CancellationToken.None);
        var tagged = await Job().RunAsync(Req() with
        {
            FileTags = new Dictionary<string, IReadOnlyList<string>> { ["sub/a.txt"] = ["photoset"], ["gone.txt"] = ["x"] },
        }, null, CancellationToken.None);
        Assert.Equal(plain.Password, tagged.Password);
        var files = _repo.LoadAll()[1].Files.ToDictionary(f => f.File.RelativePath, f => f.File.Tags);
        Assert.Equal(["photoset"], files["sub/a.txt"]);
        Assert.Empty(files["b.txt"]);
    }

    [Fact]
    public async Task Run_Cancelled_DoesNotUseUpTheNumber()
    {
        _src.File("a.txt", "a");
        using var cts = new CancellationTokenSource();
        var cancel = new SyncProgress<JobProgress>(p => { if (p.Stage == "Verifying") cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Job().RunAsync(Req(), cancel, cts.Token));
        Assert.Equal(1, (await Job().RunAsync(Req(), null, CancellationToken.None)).Number);
    }

    [Fact]
    public async Task Run_UnavailableKnownRoot_LogsWarning()
    {
        _src.File("a.txt", "a");
        var offline = Path.Combine(Path.GetTempPath(), "uch-offline-" + Guid.NewGuid());
        await Job().RunAsync(Req() with { KnownRoots = [offline] }, null, CancellationToken.None);
        Assert.Contains(_log.Snapshot(), e => e.Level == LogLevel.Warn && e.Message.Contains(offline) && e.Message.Contains("not available"));
    }

    private async Task<string> ArchiveCopyOfAsync(string content)
    {
        using var other = new TempDir();
        other.File("orig.bin", content);
        var req = Req() with { SourceFolder = other.Path };
        await Job().RunAsync(req, null, CancellationToken.None);
        return content;
    }

    [Fact]
    public async Task Scan_ResourceWithoutCheck_NoDuplicates()
    {
        await ArchiveCopyOfAsync("same");
        _src.File("dup.bin", "same");
        _src.File("new.bin", "new");
        var scan = await Job().ScanAsync(Req() with { Type = ArchiveType.Resource }, null, CancellationToken.None);
        Assert.Equal(2, scan.Files.Count);
        Assert.Empty(scan.Duplicates);
    }

    [Fact]
    public async Task Scan_ResourceWithCheck_FindsDuplicates()
    {
        await ArchiveCopyOfAsync("same");
        _src.File("dup.bin", "same");
        _src.File("new.bin", "new");
        var scan = await Job().ScanAsync(Req() with { Type = ArchiveType.Resource, CheckDuplicates = true }, null, CancellationToken.None);
        var dup = Assert.Single(scan.Duplicates);
        Assert.Equal("dup.bin", dup.File.RelativePath);
        Assert.Equal([1], dup.ArchiveNumbers);
    }

    [Fact]
    public async Task Run_WithScan_DoesNotRehash_AndRespectsExclusions()
    {
        _src.File("dup.bin", "same");
        _src.File("new.bin", "new");
        var scan = await Job().ScanAsync(Req(), null, CancellationToken.None);
        var stages = new List<string>();
        var result = await Job().RunAsync(Req(exclude: new HashSet<string> { "dup.bin" }),
            new SyncProgress<JobProgress>(p => stages.Add(p.Stage)), CancellationToken.None, scan);
        Assert.DoesNotContain("Hashing", stages);
        var stored = Assert.Single(_repo.LoadAll());
        Assert.Equal(["new.bin"], stored.Files.Select(f => f.File.RelativePath));
        var listing = SevenZipTests.Run7z("l", "-slt", "-p" + result.Password, result.VolumePaths[0]);
        Assert.DoesNotContain("dup.bin", listing);
    }

    [Fact]
    public async Task Run_WithStaleScan_Refuses()
    {
        _src.File("a.bin", "a");
        var gone = _src.File("b.bin", "b");
        var scan = await Job().ScanAsync(Req(), null, CancellationToken.None);
        File.Delete(gone);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Job().RunAsync(Req(), null, CancellationToken.None, scan));
        Assert.Equal("The folder changed since it was scanned. Please try again.", ex.Message);
        Assert.Empty(TargetFiles());
        Assert.Empty(_repo.LoadAll());
    }

    [Fact]
    public async Task Run_AllExcluded_Refuses()
    {
        _src.File("a.bin", "a");
        var scan = await Job().ScanAsync(Req(), null, CancellationToken.None);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Job().RunAsync(Req(exclude: new HashSet<string> { "a.bin" }), null, CancellationToken.None, scan));
        Assert.Equal("Every file in this folder is already archived.", ex.Message);
        Assert.Empty(TargetFiles());
    }
}
