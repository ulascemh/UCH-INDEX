namespace UchArchiver.Core.Storage;

/// <summary>App settings stored encrypted inside the vault, so they travel with it.</summary>
public sealed record VaultSettings
{
    public IReadOnlyList<string> Roots { get; init; } = [];

    /// <summary>Folder that receives a copy of the vault after changes; null = no backup.</summary>
    public string? BackupFolder { get; init; }

    public static IReadOnlyList<string> DefaultRoots { get; } = [@"E:\", @"F:\", @"H:\", @"G:\My Drive\ARCHIVES"];

    /// <summary>Archive roots must be absolute paths and never on drive C: or D:.</summary>
    public static bool IsAllowedRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        var drive = char.ToUpperInvariant(path[0]);
        return drive is not ('C' or 'D');
    }
}
