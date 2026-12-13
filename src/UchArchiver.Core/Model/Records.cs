namespace UchArchiver.Core.Model;

/// <summary>A hashed source file. RelativePath uses '/' separators and is relative to the source root.</summary>
public sealed record HashedFile(string RelativePath, long Size, byte[] Sha3);

/// <summary>Folder hashing progress.</summary>
public sealed record HashProgress(int FilesDone, int FilesTotal, long BytesDone, long BytesTotal);
