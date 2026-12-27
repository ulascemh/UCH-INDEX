using UchArchiver.Core.Archive;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Tests;

[Collection("SevenZip")]
public sealed class ArchiveJobMediaTests : IDisposable, IClassFixture<MediaFixture>
{
    private readonly MediaFixture _media;
    private readonly TempDir _vaultDir = new();
    private readonly TempDir _src = new();
    private readonly TempDir _target = new();
    private readonly Vault _vault;
    private readonly VaultRepository _repo;
    private readonly ConsoleLog _log = new();

    public ArchiveJobMediaTests(MediaFixture media)
    {
        _media = media;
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

    private Task<ArchiveResult> Run(ArchiveType type) =>
        new ArchiveJob(_vault, _repo, new SevenZip(ToolPaths.SevenZipExe()), _log)
            .RunAsync(new ArchiveRequest(_src.Path, _target.Path, type, new ArchiveFields { Tags = ["t"] }, CompressionLevel: 1),
                null, CancellationToken.None);

    [Fact]
    public async Task Video_StoresInfoAndSheet()
    {
        File.Copy(_media.Clip, Path.Combine(_src.Path, "clip.mp4"));
        _src.File("notes.txt", "n");
        await Run(ArchiveType.Video);
        var files = Assert.Single(_repo.LoadAll()).Files.ToDictionary(f => f.File.RelativePath);
        var clip = files["clip.mp4"];
        Assert.Equal(320, clip.File.Video!.Width);
        Assert.Equal(240, clip.File.Video.Height);
        Assert.True(clip.HasThumbnail);
        Assert.Equal(0xD8, _repo.LoadThumbnail(clip.Id)![1]);
        Assert.Null(files["notes.txt"].File.Video);
        Assert.False(files["notes.txt"].HasThumbnail);
    }

    [Fact]
    public async Task Video_CorruptFile_StillArchives_WithWarning()
    {
        _src.File("bad.mp4", "not a video");
        await Run(ArchiveType.Video);
        var file = Assert.Single(Assert.Single(_repo.LoadAll()).Files);
        Assert.Null(file.File.Video);
        Assert.False(file.HasThumbnail);
        Assert.Contains(_log.Snapshot(), e => e.Level == LogLevel.Warn && e.Message.Contains("bad.mp4"));
    }

    [Fact]
    public async Task Manga_CoverExcludedFromArchive_StoredAsThumbnail()
    {
        _src.File("v1.cbz", TempDir.Random(500));
        File.Copy(_media.Cover, Path.Combine(_src.Path, "v1.png"));
        var result = await Run(ArchiveType.Manga);
        var file = Assert.Single(Assert.Single(_repo.LoadAll()).Files);
        Assert.Equal("v1.cbz", file.File.RelativePath);
        Assert.True(file.HasThumbnail);
        Assert.Equal((800, 1200), MediaFixture.Size(_src.File("stored.jpg", _repo.LoadImage(file.Id)!)));
        var listing = SevenZipTests.Run7z("l", "-slt", "-p" + result.Password, result.VolumePaths[0]);
        Assert.DoesNotContain("v1.png", listing);
    }

    [Fact]
    public async Task Scan_Manga_ExcludesCovers_ReportsThem()
    {
        _src.File("v1.cbz", "z");
        _src.File("v1.jpg", "i");
        var scan = await new ArchiveJob(_vault, _repo, new SevenZip(ToolPaths.SevenZipExe()), _log)
            .ScanAsync(new ArchiveRequest(_src.Path, _target.Path, ArchiveType.Manga, new ArchiveFields()), null, CancellationToken.None);
        Assert.Equal(["v1.cbz"], scan.Files.Select(f => f.RelativePath));
        Assert.Equal("v1.jpg", scan.Covers["v1.cbz"]);
    }

    [Fact]
    public async Task Manga_CoverThumbnailFails_CoverKeptInArchive()
    {
        _src.File("v1.cbz", TempDir.Random(500));
        _src.File("v1.jpg", "not an image");
        var result = await Run(ArchiveType.Manga);
        var files = Assert.Single(_repo.LoadAll()).Files;
        Assert.Equal(["v1.cbz", "v1.jpg"], files.Select(f => f.File.RelativePath).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(files, f => f.HasThumbnail);
        var listing = SevenZipTests.Run7z("l", "-slt", "-p" + result.Password, result.VolumePaths[0]);
        Assert.Contains("v1.jpg", listing);
        Assert.Contains(_log.Snapshot(), e => e.Level == LogLevel.Warn && e.Message.Contains("v1.jpg") && e.Message.Contains("kept in the archive"));
    }
}
