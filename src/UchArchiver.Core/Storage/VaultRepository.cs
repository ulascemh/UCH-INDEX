using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Model;

namespace UchArchiver.Core.Storage;

/// <summary>Reads and writes encrypted archive, file and vocabulary rows.</summary>
public sealed class VaultRepository(Vault vault)
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private SqliteConnection Conn => vault.Connection;
    private MasterKey Key => vault.Key;

    /// <summary>Stores an archive, its files and any new vocabulary in one transaction. Returns the archive id.</summary>
    public long AddArchive(ArchiveRecord rec, IReadOnlyList<HashedFile> files, string password)
    {
        lock (vault.Gate) return AddArchiveCore(rec, files, password);
    }

    private long AddArchiveCore(ArchiveRecord rec, IReadOnlyList<HashedFile> files, string password)
    {
        ArgumentNullException.ThrowIfNull(rec);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(password);

        var existingVocab = LoadVocabCore()
            .Select(v => VocabKey(v.Kind, v.Value))
            .ToHashSet();

        using var tx = Conn.BeginTransaction();
        var archiveId = NextId("archives", tx);
        Insert(tx, "INSERT INTO archives(id, payload_enc, password_enc) VALUES($id, $p, $pw);",
            ("$id", archiveId),
            ("$p", FieldCipher.Encrypt(Key, JsonSerializer.SerializeToUtf8Bytes(rec, Json), FieldCipher.Aad("archives", "payload", archiveId))),
            ("$pw", FieldCipher.EncryptString(Key, password, FieldCipher.Aad("archives", "password", archiveId))));

        var fileId = NextId("files", tx);
        foreach (var f in files)
        {
            ArgumentNullException.ThrowIfNull(f.Sha3, nameof(HashedFile.Sha3));
            Insert(tx, "INSERT INTO files(id, archive_id, fp, payload_enc) VALUES($id, $a, $fp, $p);",
                ("$id", fileId), ("$a", archiveId),
                ("$fp", Keyed.Fingerprint(Key, f.Sha3)),
                ("$p", FieldCipher.Encrypt(Key, JsonSerializer.SerializeToUtf8Bytes(f, Json), FieldCipher.Aad("files", "payload", fileId))));
            fileId++;
        }

        var vocabId = NextId("vocab", tx);
        foreach (var v in VocabFrom(rec.Fields))
        {
            if (!existingVocab.Add(VocabKey(v.Kind, v.Value))) continue;
            Insert(tx, "INSERT INTO vocab(id, blob_enc) VALUES($id, $b);",
                ("$id", vocabId),
                ("$b", FieldCipher.Encrypt(Key, JsonSerializer.SerializeToUtf8Bytes(v, Json), FieldCipher.Aad("vocab", "blob", vocabId))));
            vocabId++;
        }

        tx.Commit();
        return archiveId;
    }

    public IReadOnlyList<StoredArchive> LoadAll()
    {
        lock (vault.Gate) return LoadAllCore();
    }

    private IReadOnlyList<StoredArchive> LoadAllCore()
    {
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
                list.Add(new StoredFile(id, file));
            }
        }

        var result = new List<StoredArchive>();
        using (var cmd = Conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, payload_enc FROM archives ORDER BY id;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetInt64(0);
                var rec = Deserialize<ArchiveRecord>((byte[])r[1], FieldCipher.Aad("archives", "payload", id));
                result.Add(new StoredArchive(id, rec, files.TryGetValue(id, out var fl) ? fl : []));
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

    private void Insert(SqliteTransaction tx, string sql, params (string Name, object Value)[] args)
    {
        using var cmd = Conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        cmd.ExecuteNonQuery();
    }
}
