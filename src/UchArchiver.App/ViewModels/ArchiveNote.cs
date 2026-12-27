namespace UchArchiver.App.ViewModels;

/// <summary>Notes to show. LoadImage returns the stored picture for a link or name used in the text, or null.</summary>
public sealed record ArchiveNote(string Markdown, Func<string, byte[]?> LoadImage);
