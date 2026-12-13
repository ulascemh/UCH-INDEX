namespace UchArchiver.Core.Storage;

/// <summary>App settings stored encrypted inside the vault, so they travel with it.</summary>
public sealed record VaultSettings
{
    public IReadOnlyList<string> Roots { get; init; } = [];

    /// <summary>Folder that receives a copy of the vault after changes; null = no backup.</summary>
    public string? BackupFolder { get; init; }

    public static IReadOnlyList<string> DefaultRoots { get; } = [@"E:\", @"F:\", @"H:\", @"G:\My Drive\ARCHIVES"];

    /// <summary>
    /// Archive roots must be absolute drive-letter paths (no network or device paths) and never on drive C: or D:.
    /// </summary>
    public static bool IsAllowedRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 3) return false;
        if (!char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/')) return false;
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        return char.ToUpperInvariant(full[0]) is not ('C' or 'D');
    }
}
