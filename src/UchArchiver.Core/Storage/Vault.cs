using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using UchArchiver.Core.Crypto;

namespace UchArchiver.Core.Storage;

public sealed class WrongPasswordException() : Exception("The master password is incorrect.");

/// <summary>
/// The encrypted vault: a SQLite file whose values are individually encrypted with keys derived
/// from the master password. Only surrogate ids, duplicate fingerprints and KDF parameters are stored in plaintext.
/// </summary>
public sealed class Vault : IDisposable
{
    private const string SchemaVersion = "1";
    private const string NoteTables = """

        CREATE TABLE IF NOT EXISTS notes(archive_id INTEGER PRIMARY KEY, blob_enc BLOB NOT NULL);
        CREATE TABLE IF NOT EXISTS note_images(id INTEGER PRIMARY KEY, archive_id INTEGER NOT NULL, source_enc BLOB NOT NULL, blob_enc BLOB NOT NULL);
        CREATE INDEX IF NOT EXISTS ix_note_images_archive ON note_images(archive_id);
        """;
    private const string VerifierText = "UCH-ARCHIVER-VAULT-V1";
    private static readonly string VerifierAad = FieldCipher.Aad("meta", "verifier", 0);
    private static readonly string CounterAad = FieldCipher.Aad("meta", "counter", 0);
    private static readonly string SettingsAad = FieldCipher.Aad("meta", "settings", 0);

    private Vault(SqliteConnection connection, MasterKey key)
    {
        Connection = connection;
        Key = key;
    }

    /// <summary>The current key; replaced by <see cref="ChangePassword"/>.</summary>
    public MasterKey Key { get; private set; }
    public SqliteConnection Connection { get; }

    /// <summary>Serializes all access to the single SQLite connection (archive jobs run on worker threads).</summary>
    public object Gate { get; } = new();

    public static bool Exists(string path) => File.Exists(path);

    public static Vault Create(string path, string password, KdfParams p)
    {
        if (File.Exists(path)) throw new IOException($"A vault already exists at {path}.");
        var salt = MasterKey.NewSalt();
        var key = MasterKey.Derive(password, salt, p);
        var conn = OpenConnection(path, SqliteOpenMode.ReadWriteCreate);
        try
        {
            using var tx = conn.BeginTransaction();
            Exec(conn, tx, """
                CREATE TABLE meta(key TEXT PRIMARY KEY, value BLOB NOT NULL);
                CREATE TABLE archives(id INTEGER PRIMARY KEY, payload_enc BLOB NOT NULL, password_enc BLOB NOT NULL);
                CREATE TABLE files(id INTEGER PRIMARY KEY, archive_id INTEGER NOT NULL REFERENCES archives(id), fp BLOB NOT NULL, payload_enc BLOB NOT NULL);
                CREATE INDEX ix_files_fp ON files(fp);
                CREATE INDEX ix_files_archive ON files(archive_id);
                CREATE TABLE thumbs(id INTEGER PRIMARY KEY, file_id INTEGER NOT NULL, blob_enc BLOB NOT NULL);
                CREATE INDEX ix_thumbs_file ON thumbs(file_id);
                CREATE TABLE trees(archive_id INTEGER PRIMARY KEY, blob_enc BLOB NOT NULL);
                CREATE TABLE vocab(id INTEGER PRIMARY KEY, blob_enc BLOB NOT NULL);
                """ + NoteTables);
            var kdf = JsonSerializer.SerializeToUtf8Bytes(new KdfRecord(Convert.ToBase64String(salt), p.MemoryKiB, p.Iterations, p.Parallelism));
            SetMeta(conn, tx, "schema", System.Text.Encoding.UTF8.GetBytes(SchemaVersion));
            SetMeta(conn, tx, "kdf", kdf);
            SetMeta(conn, tx, "verifier", FieldCipher.EncryptString(key, VerifierText, VerifierAad));
            SetMeta(conn, tx, "counter", FieldCipher.EncryptString(key, "1", CounterAad));
            tx.Commit();
            return new Vault(conn, key);
        }
        catch
        {
            conn.Dispose();
            key.Dispose();
            TryDelete(path);
            throw;
        }
    }

    public static Vault Open(string path, string password)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Vault not found.", path);
        var conn = OpenConnection(path, SqliteOpenMode.ReadWrite);
        MasterKey? key = null;
        try
        {
            var kdf = JsonSerializer.Deserialize<KdfRecord>(GetMeta(conn, "kdf"))
                      ?? throw new InvalidDataException("Vault KDF parameters are missing.");
            key = MasterKey.Derive(password, Convert.FromBase64String(kdf.Salt), new KdfParams(kdf.Mem, kdf.Iter, kdf.Par));
            try
            {
                if (FieldCipher.DecryptString(key, GetMeta(conn, "verifier"), VerifierAad) != VerifierText)
                    throw new WrongPasswordException();
            }
            catch (CryptographicException)
            {
                throw new WrongPasswordException();
            }
            using (var cmd = conn.CreateCommand())
            {
                // Added after the first release: vaults created earlier get it on open.
                cmd.CommandText = "CREATE INDEX IF NOT EXISTS ix_thumbs_file ON thumbs(file_id);" + NoteTables;
                cmd.ExecuteNonQuery();
            }
            return new Vault(conn, key);
        }
        catch
        {
            key?.Dispose();
            conn.Dispose();
            throw;
        }
    }

    /// <summary>Reserves the next global archive number and commits the increment immediately.</summary>
    public int ReserveArchiveNumber()
    {
        lock (Gate) return ReserveArchiveNumberCore();
    }

    private int ReserveArchiveNumberCore()
    {
        using var tx = Connection.BeginTransaction();
        var next = int.Parse(FieldCipher.DecryptString(Key, GetMeta(Connection, "counter", tx), CounterAad), CultureInfo.InvariantCulture);
        if (next > Archive.ArchiveName.Max)
            throw new InvalidOperationException("All archive numbers up to 99999 are used.");
        SetMeta(Connection, tx, "counter", FieldCipher.EncryptString(Key, (next + 1).ToString(CultureInfo.InvariantCulture), CounterAad));
        tx.Commit();
        return next;
    }

    /// <summary>Settings saved in the vault, or null if never saved.</summary>
    public VaultSettings? LoadSettings()
    {
        lock (Gate) return LoadSettingsCore();
    }

    private VaultSettings? LoadSettingsCore()
    {
        using var cmd = Connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = 'settings';";
        if (cmd.ExecuteScalar() is not byte[] blob) return null;
        return JsonSerializer.Deserialize<VaultSettings>(FieldCipher.Decrypt(Key, blob, SettingsAad));
    }

    public void SaveSettings(VaultSettings settings)
    {
        lock (Gate)
        {
            using var tx = Connection.BeginTransaction();
            SetMeta(Connection, tx, "settings", FieldCipher.Encrypt(Key, JsonSerializer.SerializeToUtf8Bytes(settings), SettingsAad));
            tx.Commit();
        }
    }

    /// <summary>Moves the counter forward to at least <paramref name="next"/> (never backwards).</summary>
    public void EnsureNextArchiveNumberAtLeast(int next)
    {
        lock (Gate)
        {
            using var tx = Connection.BeginTransaction();
            var current = int.Parse(FieldCipher.DecryptString(Key, GetMeta(Connection, "counter", tx), CounterAad), CultureInfo.InvariantCulture);
            if (next > current)
                SetMeta(Connection, tx, "counter", FieldCipher.EncryptString(Key, next.ToString(CultureInfo.InvariantCulture), CounterAad));
            tx.Commit();
        }
    }

    /// <summary>
    /// Writes a consistent copy of the vault (still encrypted with the same master password) to
    /// <paramref name="file"/>, replacing any previous copy only once the new one is complete.
    /// </summary>
    public void BackupTo(string file)
    {
        var tmp = file + ".tmp";
        lock (Gate)
        {
            if (File.Exists(tmp)) File.Delete(tmp);
            using (var dest = OpenConnection(tmp, SqliteOpenMode.ReadWriteCreate))
                Connection.BackupDatabase(dest);
        }
        File.Move(tmp, file, overwrite: true);
    }

    /// <summary>
    /// Changes the master password: re-encrypts every encrypted value with a key derived from the new password
    /// (new salt) and recomputes duplicate fingerprints, all in one transaction. On any failure nothing changes.
    /// </summary>
    /// <exception cref="WrongPasswordException">The current password is wrong.</exception>
    public void ChangePassword(string currentPassword, string newPassword, KdfParams p)
    {
        lock (Gate)
        {
            var kdf = JsonSerializer.Deserialize<KdfRecord>(GetMeta(Connection, "kdf"))
                      ?? throw new InvalidDataException("Vault KDF parameters are missing.");
            using (var check = MasterKey.Derive(currentPassword, Convert.FromBase64String(kdf.Salt), new KdfParams(kdf.Mem, kdf.Iter, kdf.Par)))
            {
                if (!check.EncKey.SequenceEqual(Key.EncKey)) throw new WrongPasswordException();
            }

            var salt = MasterKey.NewSalt();
            var newKey = MasterKey.Derive(newPassword, salt, p);
            try
            {
                using var tx = Connection.BeginTransaction();
                foreach (var (metaKey, aad) in new[] { ("verifier", VerifierAad), ("counter", CounterAad), ("settings", SettingsAad) })
                {
                    using var cmd = Connection.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT value FROM meta WHERE key = $k;";
                    cmd.Parameters.AddWithValue("$k", metaKey);
                    if (cmd.ExecuteScalar() is byte[] blob)
                        SetMeta(Connection, tx, metaKey, FieldCipher.Encrypt(newKey, FieldCipher.Decrypt(Key, blob, aad), aad));
                }
                Reencrypt(tx, newKey, "archives", "id", "payload_enc", "payload");
                Reencrypt(tx, newKey, "archives", "id", "password_enc", "password");
                Reencrypt(tx, newKey, "files", "id", "payload_enc", "payload", plain =>
                {
                    var sha3 = JsonDocument.Parse(plain).RootElement.GetProperty("Sha3").GetBytesFromBase64();
                    return ("fp", Keyed.Fingerprint(newKey, sha3));
                });
                Reencrypt(tx, newKey, "thumbs", "id", "blob_enc", "blob");
                Reencrypt(tx, newKey, "trees", "archive_id", "blob_enc", "blob");
                Reencrypt(tx, newKey, "vocab", "id", "blob_enc", "blob");
                // Notes already left behind on an older key (see VaultRepository.UnreadableNote) stay as they are.
                Reencrypt(tx, newKey, "notes", "archive_id", "blob_enc", "blob", skipUnreadable: true);
                Reencrypt(tx, newKey, "note_images", "id", "source_enc", "source", skipUnreadable: true);
                Reencrypt(tx, newKey, "note_images", "id", "blob_enc", "blob", skipUnreadable: true);
                SetMeta(Connection, tx, "kdf",
                    JsonSerializer.SerializeToUtf8Bytes(new KdfRecord(Convert.ToBase64String(salt), p.MemoryKiB, p.Iterations, p.Parallelism)));
                tx.Commit();
            }
            catch
            {
                newKey.Dispose();
                throw;
            }
            var old = Key;
            Key = newKey;
            old.Dispose();
        }
    }

    /// <summary>A re-encryption batch stops growing once it holds this many bytes (pictures are megabytes each).</summary>
    internal long ReencryptBatchBytes { get; set; } = 64 * 1024 * 1024;

    /// <summary>Re-encrypts one column of every row; <paramref name="extra"/> may also rewrite another column from the plaintext.</summary>
    private void Reencrypt(SqliteTransaction tx, MasterKey newKey, string table, string idColumn, string column, string aadColumn,
        Func<byte[], (string Column, byte[] Value)>? extra = null, bool skipUnreadable = false)
    {
        // In id-ordered batches: thumbnails can make a table far larger than memory should hold at once.
        const int batchSize = 500;
        var last = long.MinValue;
        while (true)
        {
            var rows = new List<(long Id, byte[] Blob)>(batchSize);
            using (var read = Connection.CreateCommand())
            {
                read.Transaction = tx;
                read.CommandText = $"SELECT {idColumn}, {column} FROM {table} WHERE {idColumn} > $last ORDER BY {idColumn} LIMIT {batchSize};";
                read.Parameters.AddWithValue("$last", last);
                using var r = read.ExecuteReader();
                var bytes = 0L;
                while (bytes < ReencryptBatchBytes && r.Read())
                {
                    var blob = (byte[])r[1];
                    rows.Add((r.GetInt64(0), blob));
                    bytes += blob.Length;
                }
            }
            if (rows.Count == 0) return;
            last = rows[^1].Id;
            ReencryptRows(tx, newKey, table, idColumn, column, aadColumn, extra, rows, skipUnreadable);
        }
    }

    private void ReencryptRows(SqliteTransaction tx, MasterKey newKey, string table, string idColumn, string column, string aadColumn,
        Func<byte[], (string Column, byte[] Value)>? extra, List<(long Id, byte[] Blob)> rows, bool skipUnreadable)
    {
        foreach (var (id, blob) in rows)
        {
            var aad = FieldCipher.Aad(table, aadColumn, id);
            byte[] plain;
            try { plain = FieldCipher.Decrypt(Key, blob, aad); }
            catch (CryptographicException) when (skipUnreadable) { continue; }
            using var write = Connection.CreateCommand();
            write.Transaction = tx;
            var set = $"{column} = $v";
            write.Parameters.AddWithValue("$v", FieldCipher.Encrypt(newKey, plain, aad));
            if (extra is not null)
            {
                var (extraColumn, extraValue) = extra(plain);
                set += $", {extraColumn} = $x";
                write.Parameters.AddWithValue("$x", extraValue);
            }
            write.CommandText = $"UPDATE {table} SET {set} WHERE {idColumn} = $id;";
            write.Parameters.AddWithValue("$id", id);
            write.ExecuteNonQuery();
        }
    }

    internal void SetNextArchiveNumber(int next)
    {
        using var tx = Connection.BeginTransaction();
        SetMeta(Connection, tx, "counter", FieldCipher.EncryptString(Key, next.ToString(CultureInfo.InvariantCulture), CounterAad));
        tx.Commit();
    }

    public void Dispose()
    {
        Connection.Dispose();
        Key.Dispose();
    }

    private static SqliteConnection OpenConnection(string path, SqliteOpenMode mode)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false }.ToString();
        var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    private static void Exec(SqliteConnection c, SqliteTransaction tx, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static void SetMeta(SqliteConnection c, SqliteTransaction tx, string key, byte[] value)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO meta(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    private static byte[] GetMeta(SqliteConnection c, string key, SqliteTransaction? tx = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT value FROM meta WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as byte[] ?? throw new InvalidDataException($"Vault is missing '{key}'.");
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { }
    }

    private sealed record KdfRecord(string Salt, int Mem, int Iter, int Par);
}
