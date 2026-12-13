using UchArchiver.Core.Crypto;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;

namespace UchArchiver.App.Services;

/// <summary>The unlocked vault and everything derived from it for the lifetime of the app.</summary>
public sealed class AppSession(string baseDir, ConsoleLog log) : IDisposable
{
    private Vault? _vault;
    private VaultRepository? _repo;
    private FileLogSink? _fileLog;

    public string BaseDir { get; } = baseDir;
    public ConsoleLog Log { get; } = log;
    public string VaultPath => Path.Combine(BaseDir, "vault.db");
    public bool VaultExists => Vault.Exists(VaultPath);
    public bool IsUnlocked => _vault is not null;

    public Vault Vault => _vault ?? throw new InvalidOperationException("The vault is locked.");
    public VaultRepository Repo => _repo ?? throw new InvalidOperationException("The vault is locked.");
    public MemoryIndex Index { get; private set; } = MemoryIndex.Build([], []);
    public IReadOnlyList<StoredArchive> Archives { get; private set; } = [];
    public VaultSettings Settings { get; private set; } = new() { Roots = VaultSettings.DefaultRoots };

    public void CreateVault(string password, KdfParams? p = null)
    {
        StartFileLog();
        Attach(Vault.Create(VaultPath, password, p ?? KdfParams.Default));
        Log.Info($"Vault created at {VaultPath}");
    }

    public void Unlock(string password)
    {
        StartFileLog();
        Attach(Vault.Open(VaultPath, password));
        Log.Info($"Vault unlocked: {Archives.Count:N0} archive(s)");
    }

    public void SaveSettings(VaultSettings settings)
    {
        Vault.SaveSettings(settings);
        Settings = settings;
        Log.Info("Settings saved");
    }

    /// <summary>Changes the master password (re-encrypts the vault). Throws WrongPasswordException for a wrong current password.</summary>
    public void ChangePassword(string current, string next, KdfParams? p = null)
    {
        Vault.ChangePassword(current, next, p ?? KdfParams.Default);
        Log.Info("Master password changed");
    }

    /// <summary>Reloads archives, vocabulary and settings from the vault and rebuilds the search index.</summary>
    public void Reload()
    {
        Archives = Repo.LoadAll();
        Index = MemoryIndex.Build(Archives, Repo.LoadVocab());
        Settings = Vault.LoadSettings() ?? new VaultSettings { Roots = VaultSettings.DefaultRoots };
    }

    private void Attach(Vault vault)
    {
        _vault = vault;
        _repo = new VaultRepository(vault);
        Reload();
    }

    private void StartFileLog() => _fileLog ??= new FileLogSink(Log, Path.Combine(BaseDir, "logs"));

    public void Dispose()
    {
        _vault?.Dispose();
        _vault = null;
        _repo = null;
        _fileLog?.Dispose();
    }
}
