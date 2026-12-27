using System.Text.Json;
using Microsoft.Data.Sqlite;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Model;

namespace UchArchiver.Core.Storage;

/// <summary>Tags of single files. They are part of the file's encrypted entry.</summary>
public sealed partial class VaultRepository
{
    /// <summary>Replaces the tags of the given files (by relative path); other files keep theirs.</summary>
    public void SaveFileTags(long archiveId, IReadOnlyDictionary<string, IReadOnlyList<string>> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        lock (vault.Gate)
        {
            _ = LoadRecordCore(archiveId);
            var files = new List<(long Id, HashedFile File)>();
            using (var cmd = Conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id, payload_enc FROM files WHERE archive_id = $a;";
                cmd.Parameters.AddWithValue("$a", archiveId);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetInt64(0);
                    var file = Deserialize<HashedFile>((byte[])r[1], FieldCipher.Aad("files", "payload", id));
                    if (tags.TryGetValue(file.RelativePath, out var t)) files.Add((id, file with { Tags = t }));
                }
            }
            var known = VocabKeysCore();

            using var tx = Conn.BeginTransaction();
            foreach (var (id, file) in files)
                Execute(tx, "UPDATE files SET payload_enc = $p WHERE id = $id;", ("$id", id),
                    ("$p", FieldCipher.Encrypt(Key, JsonSerializer.SerializeToUtf8Bytes(file, Json), FieldCipher.Aad("files", "payload", id))));
            AddVocabCore(tx, known, VocabFrom(files.Select(f => f.File)));
            tx.Commit();
        }
    }

    private static IEnumerable<VocabEntry> VocabFrom(IEnumerable<HashedFile> files) =>
        files.SelectMany(f => f.Tags).Select(t => new VocabEntry(VocabKinds.Tag, t.Trim())).Where(v => v.Value.Length > 0);

    private HashSet<string> VocabKeysCore() => LoadVocabCore().Select(v => VocabKey(v.Kind, v.Value)).ToHashSet();

    /// <summary>Stores the entries whose key is not in <paramref name="known"/> yet.</summary>
    private void AddVocabCore(SqliteTransaction tx, HashSet<string> known, IEnumerable<VocabEntry> entries)
    {
        var vocabId = NextId("vocab", tx);
        foreach (var v in entries)
        {
            if (!known.Add(VocabKey(v.Kind, v.Value))) continue;
            Execute(tx, "INSERT INTO vocab(id, blob_enc) VALUES($id, $b);",
                ("$id", vocabId),
                ("$b", FieldCipher.Encrypt(Key, JsonSerializer.SerializeToUtf8Bytes(v, Json), FieldCipher.Aad("vocab", "blob", vocabId))));
            vocabId++;
        }
    }
}
