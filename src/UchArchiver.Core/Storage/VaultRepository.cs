using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Model;

namespace UchArchiver.Core.Storage;

/// <summary>Reads and writes encrypted archive, file and vocabulary rows.</summary>
public sealed partial class VaultRepository(Vault vault)
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private SqliteConnection Conn => vault.Connection;
    private MasterKey Key => vault.Key;

    /// <summary>
    /// Stores an archive, its files, their thumbnails and full pictures (keyed by relative path) and any new
    /// vocabulary in one transaction. Returns the archive id. A file's first row in thumbs is its thumbnail; the
    /// full picture, if any, is the row after it.
    /// </summary>
    public long AddArchive(ArchiveRecord rec, IReadOnlyList<HashedFile> files, string password,
        IReadOnlyDictionary<string, byte[]>? thumbnails = null, IReadOnlyDictionary<string, byte[]>? images = null,
        NoteContent? note = null)
    {
        lock (vault.Gate) return AddArchiveCore(rec, files, password, thumbnails, images, note);
    }

    private long AddArchiveCore(ArchiveRecord rec, IReadOnlyList<HashedFile> files, string password,
        IReadOnlyDictionary<string, byte[]>? thumbnails, IReadOnlyDictionary<string, byte[]>? images, NoteContent? note)
    {
        ArgumentNullException.ThrowIfNull(rec);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(password);

        ThrowIfNumberTaken(rec.Number, exceptId: null);

        var existingVocab = LoadVocabCore()
            .Select(v => VocabKey(v.Kind, v.Value))
            .ToHashSet();

        using var tx = Conn.BeginTransaction();
        var archiveId = NextId("archives", tx);
        Execute(tx, "INSERT INTO archives(id, payload_enc, password_enc) VALUES($id, $p, $pw);",
            ("$id", archiveId),
            ("$p", FieldCipher.Encrypt(Key, JsonSerializer.SerializeToUtf8Bytes(rec, Json), FieldCipher.Aad("archives", "payload", archiveId))),
            ("$pw", FieldCipher.EncryptString(Key, password, FieldCipher.Aad("archives", "password", archiveId))));

        var fileId = NextId("files", tx);
        var thumbId = NextId("thumbs", tx);
        foreach (var f in files)
        {
            // The thumbnail first: readers rely on the order.
            foreach (var pictures in new[] { thumbnails, images })
            {
                if (pictures is null || !pictures.TryGetValue(f.RelativePath, out var thumb)) continue;
                Execute(tx, "INSERT INTO thumbs(id, file_id, blob_enc) VALUES($id, $f, $b);",
                    ("$id", thumbId), ("$f", fileId),
                    ("$b", FieldCipher.Encrypt(Key, thumb, FieldCipher.Aad("thumbs", "blob", thumbId))));
                thumbId++;
            }
            ArgumentNullException.ThrowIfNull(f.Sha3, nameof(HashedFile.Sha3));
            Execute(tx, "INSERT INTO files(id, archive_id, fp, payload_enc) VALUES($id, $a, $fp, $p);",
                ("$id", fileId), ("$a", archiveId),
                ("$fp", Keyed.Fingerprint(Key, f.Sha3)),
                ("$p", FieldCipher.Encrypt(Key, JsonSerializer.SerializeToUtf8Bytes(f, Json), FieldCipher.Aad("files", "payload", fileId))));
            fileId++;
        }

        var vocabId = NextId("vocab", tx);
        foreach (var v in VocabFrom(rec.Fields))
        {
            if (!existingVocab.Add(VocabKey(v.Kind, v.Value))) continue;
            Execute(tx, "INSERT INTO vocab(id, blob_enc) VALUES($id, $b);",
                ("$id", vocabId),
                ("$b", FieldCipher.Encrypt(Key, JsonSerializer.SerializeToUtf8Bytes(v, Json), FieldCipher.Aad("vocab", "blob", vocabId))));
            vocabId++;
        }

        if (note is not null) SaveNoteCore(tx, archiveId, note);

        tx.Commit();
        return archiveId;
    }

    public IReadOnlyList<StoredArchive> LoadAll()
    {
        lock (vault.Gate) return LoadAllCore();
    }

    private IReadOnlyList<StoredArchive> LoadAllCore()
    {
        var withThumb = new HashSet<long>();
        using (var cmd = Conn.CreateCommand())
        {
            cmd.CommandText = "SELECT file_id FROM thumbs;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) withThumb.Add(r.GetInt64(0));
        }

        var files = new Dictionary<long, List<StoredFile>>();
        using (var cmd = Conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, archive_id, payload_enc FROM files ORDER BY id;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetInt64(0);
                var file = Deserialize<HashedFile>((byte[])r[2], FieldCipher.Aad("files", "payload", id));
                var archiveId = r.GetInt64(1);
                if (!files.TryGetValue(archiveId, out var list)) files[archiveId] = list = [];
                list.Add(new StoredFile(id, file) { HasThumbnail = withThumb.Contains(id) });
            }
        }

        var notes = LoadNotesCore();
        var result = new List<StoredArchive>();
        using (var cmd = Conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, payload_enc FROM archives ORDER BY id;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetInt64(0);
                var rec = Deserialize<ArchiveRecord>((byte[])r[1], FieldCipher.Aad("archives", "payload", id));
                result.Add(new StoredArchive(id, rec, files.TryGetValue(id, out var fl) ? fl : [])
                {
                    Note = notes.GetValueOrDefault(id),
                });
            }
        }
        return result;
    }

    public string GetPassword(long archiveId)
    {
        lock (vault.Gate) return GetPasswordCore(archiveId);
    }

    private string GetPasswordCore(long archiveId)
    {
        using var cmd = Conn.CreateCommand();
        cmd.CommandText = "SELECT password_enc FROM archives WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", archiveId);
        var blob = cmd.ExecuteScalar() as byte[] ?? throw new KeyNotFoundException($"Archive {archiveId} not found.");
        return FieldCipher.DecryptString(Key, blob, FieldCipher.Aad("archives", "password", archiveId));
    }

    /// <summary>The thumbnail stored for a file, or null.</summary>
    public byte[]? LoadThumbnail(long fileId) => LoadPicture(fileId, "ASC");

    /// <summary>The best picture stored for a file (only the thumbnail in older archives), or null.</summary>
    public byte[]? LoadImage(long fileId) => LoadPicture(fileId, "DESC");

    private byte[]? LoadPicture(long fileId, string order)
    {
        lock (vault.Gate)
        {
            using var cmd = Conn.CreateCommand();
            cmd.CommandText = $"SELECT id, blob_enc FROM thumbs WHERE file_id = $f ORDER BY id {order} LIMIT 1;";
            cmd.Parameters.AddWithValue("$f", fileId);
            using var r = cmd.ExecuteReader();
            return r.Read() ? FieldCipher.Decrypt(Key, (byte[])r[1], FieldCipher.Aad("thumbs", "blob", r.GetInt64(0))) : null;
        }
    }

    /// <summary>Files that are already stored in some archive, with those archives' numbers (ascending).</summary>
    public IReadOnlyList<DuplicateFile> FindDuplicates(IReadOnlyList<HashedFile> files)
    {
        lock (vault.Gate)
        {
            var numbers = new Dictionary<long, int>();
            var result = new List<DuplicateFile>();
            foreach (var f in files)
            {
                var ids = FindArchiveIdsContainingCore(f.Sha3);
                if (ids.Count == 0) continue;
                var nums = ids.Select(id => numbers.TryGetValue(id, out var n) ? n : numbers[id] = ArchiveNumberCore(id))
                    .Order().ToList();
                result.Add(new DuplicateFile(f, nums));
            }
            return result;
        }
    }

    private int ArchiveNumberCore(long archiveId) => LoadRecordCore(archiveId).Number;

    /// <summary>One archive without its files.</summary>
    public ArchiveRecord LoadRecord(long archiveId)
    {
        lock (vault.Gate) return LoadRecordCore(archiveId);
    }

    private ArchiveRecord LoadRecordCore(long archiveId)
    {
        using var cmd = Conn.CreateCommand();
        cmd.CommandText = "SELECT payload_enc FROM archives WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", archiveId);
        var blob = cmd.ExecuteScalar() as byte[] ?? throw new KeyNotFoundException($"Archive {archiveId} not found.");
        return Deserialize<ArchiveRecord>(blob, FieldCipher.Aad("archives", "payload", archiveId));
    }

    /// <summary>All archives without their files: much faster than <see cref="LoadAll"/>.</summary>
    public IReadOnlyList<(long Id, ArchiveRecord Record)> LoadRecords()
    {
        lock (vault.Gate) return LoadRecordsCore();
    }

    private List<(long Id, ArchiveRecord Record)> LoadRecordsCore()
    {
        using var cmd = Conn.CreateCommand();
        cmd.CommandText = "SELECT id, payload_enc FROM archives ORDER BY id;";
        using var r = cmd.ExecuteReader();
        var list = new List<(long, ArchiveRecord)>();
        while (r.Read())
        {
            var id = r.GetInt64(0);
            list.Add((id, Deserialize<ArchiveRecord>((byte[])r[1], FieldCipher.Aad("archives", "payload", id))));
        }
        return list;
    }

    /// <summary>Deletes an archive's entry with its files, pictures and notes.</summary>
    public void RemoveArchive(long archiveId)
    {
        lock (vault.Gate)
        {
            using var tx = Conn.BeginTransaction();
            Execute(tx, "DELETE FROM thumbs WHERE file_id IN (SELECT id FROM files WHERE archive_id = $a);", ("$a", archiveId));
            foreach (var table in new[] { "files", "trees", "notes", "note_images" })
                Execute(tx, $"DELETE FROM {table} WHERE archive_id = $a;", ("$a", archiveId));
            Execute(tx, "DELETE FROM archives WHERE id = $a;", ("$a", archiveId));
            tx.Commit();
        }
    }

    private void ThrowIfNumberTaken(int number, long? exceptId)
    {
        if (LoadRecordsCore().Any(r => r.Id != exceptId && r.Record.Number == number))
            throw new InvalidOperationException($"Archive number {number:D5} is already used in the vault.");
    }

    /// <summary>Records another number for an archive.</summary>
    /// <exception cref="InvalidOperationException">Another archive in the vault has this number.</exception>
    public void SetArchiveNumber(long archiveId, int number)
    {
        lock (vault.Gate)
        {
            ThrowIfNumberTaken(number, archiveId);
            var record = LoadRecordCore(archiveId) with { Number = number };
            using var tx = Conn.BeginTransaction();
            Execute(tx, "UPDATE archives SET payload_enc = $p WHERE id = $id;", ("$id", archiveId),
                ("$p", FieldCipher.Encrypt(Key, JsonSerializer.SerializeToUtf8Bytes(record, Json), FieldCipher.Aad("archives", "payload", archiveId))));
            tx.Commit();
        }
    }

    public IReadOnlyList<long> FindArchiveIdsContaining(byte[] fileSha3)
    {
        lock (vault.Gate) return FindArchiveIdsContainingCore(fileSha3);
    }

    private IReadOnlyList<long> FindArchiveIdsContainingCore(byte[] fileSha3)
    {
        using var cmd = Conn.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT archive_id FROM files WHERE fp = $fp ORDER BY archive_id;";
        cmd.Parameters.AddWithValue("$fp", Keyed.Fingerprint(Key, fileSha3));
        using var r = cmd.ExecuteReader();
        var ids = new List<long>();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    public IReadOnlyList<VocabEntry> LoadVocab()
    {
        lock (vault.Gate) return LoadVocabCore();
    }

    private IReadOnlyList<VocabEntry> LoadVocabCore()
    {
        using var cmd = Conn.CreateCommand();
        cmd.CommandText = "SELECT id, blob_enc FROM vocab ORDER BY id;";
        using var r = cmd.ExecuteReader();
        var list = new List<VocabEntry>();
        while (r.Read())
            list.Add(Deserialize<VocabEntry>((byte[])r[1], FieldCipher.Aad("vocab", "blob", r.GetInt64(0))));
        return list;
    }

    private static IEnumerable<VocabEntry> VocabFrom(ArchiveFields f)
    {
        IEnumerable<VocabEntry> all =
        [
            .. f.Actors.Select(a => new VocabEntry(VocabKinds.Actor, a)),
            .. f.Tags.Select(t => new VocabEntry(VocabKinds.Tag, t)),
            new(VocabKinds.Studio, f.Studio ?? ""),
            new(VocabKinds.Artist, f.Artist ?? ""),
            new(VocabKinds.Category, f.Category ?? ""),
        ];
        return all.Select(v => v with { Value = v.Value.Trim() }).Where(v => v.Value.Length > 0);
    }

    private static string VocabKey(string kind, string value) => kind + "\0" + value.Trim().ToLowerInvariant();

    private T Deserialize<T>(byte[] blob, string aad) =>
        JsonSerializer.Deserialize<T>(FieldCipher.Decrypt(Key, blob, aad), Json)
        ?? throw new InvalidDataException("Vault row is empty.");

    private long NextId(string table, SqliteTransaction tx)
    {
        using var cmd = Conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT COALESCE(MAX(id), 0) + 1 FROM {table};";
        return (long)cmd.ExecuteScalar()!;
    }

    private void Execute(SqliteTransaction tx, string sql, params (string Name, object Value)[] args)
    {
        using var cmd = Conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        cmd.ExecuteNonQuery();
    }
}
