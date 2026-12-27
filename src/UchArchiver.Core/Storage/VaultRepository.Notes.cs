using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using UchArchiver.Core.Crypto;
using UchArchiver.Core.Model;
using UchArchiver.Core.Notes;

namespace UchArchiver.Core.Storage;

/// <summary>Markdown notes and their pictures. The text, each picture and each picture's link are encrypted separately.</summary>
public sealed partial class VaultRepository
{
    /// <summary>
    /// Stands in for notes that cannot be decrypted: an app version without notes that changes the master password
    /// leaves them behind on the old key. That must not keep the rest of the vault locked.
    /// </summary>
    public const string UnreadableNote = "*These notes could not be decrypted.*";

    /// <summary>
    /// Replaces an archive's notes. Pictures the text no longer uses are deleted, stored ones it still uses are kept
    /// unless a new version is given. Blank text removes the notes.
    /// </summary>
    public void SaveNote(long archiveId, NoteContent note)
    {
        ArgumentNullException.ThrowIfNull(note);
        lock (vault.Gate)
        {
            using var tx = Conn.BeginTransaction();
            using (var cmd = Conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT 1 FROM archives WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", archiveId);
                if (cmd.ExecuteScalar() is null) throw new KeyNotFoundException($"Archive {archiveId} not found.");
            }
            SaveNoteCore(tx, archiveId, note);
            tx.Commit();
        }
    }

    private void SaveNoteCore(SqliteTransaction tx, long archiveId, NoteContent note)
    {
        var blank = string.IsNullOrWhiteSpace(note.Markdown);
        var used = blank ? [] : NoteMarkdown.ImageSources(note.Markdown).ToHashSet(StringComparer.Ordinal);
        foreach (var (id, source) in NoteImagesCore(archiveId, tx))
            if (source is null || !used.Contains(source) || note.Images.ContainsKey(source))
                Execute(tx, "DELETE FROM note_images WHERE id = $id;", ("$id", id));

        Execute(tx, "DELETE FROM notes WHERE archive_id = $a;", ("$a", archiveId));
        if (blank) return;
        Execute(tx, "INSERT INTO notes(archive_id, blob_enc) VALUES($a, $b);", ("$a", archiveId),
            ("$b", FieldCipher.EncryptString(Key, note.Markdown, FieldCipher.Aad("notes", "blob", archiveId))));

        var imageId = NextId("note_images", tx);
        foreach (var (source, bytes) in note.Images)
        {
            if (!used.Contains(source)) continue;
            Execute(tx, "INSERT INTO note_images(id, archive_id, source_enc, blob_enc) VALUES($id, $a, $s, $b);",
                ("$id", imageId), ("$a", archiveId),
                ("$s", FieldCipher.EncryptString(Key, source, FieldCipher.Aad("note_images", "source", imageId))),
                ("$b", FieldCipher.Encrypt(Key, bytes, FieldCipher.Aad("note_images", "blob", imageId))));
            imageId++;
        }
    }

    /// <summary>The links or names of the pictures stored with an archive's notes.</summary>
    public IReadOnlyList<string> NoteImageSources(long archiveId)
    {
        lock (vault.Gate) return NoteImagesCore(archiveId, null).Where(i => i.Source is not null).Select(i => i.Source!).ToList();
    }

    /// <summary>A picture of an archive's notes, or null when it is not stored.</summary>
    public byte[]? LoadNoteImage(long archiveId, string source)
    {
        lock (vault.Gate)
        {
            foreach (var (id, stored) in NoteImagesCore(archiveId, null))
            {
                if (stored != source) continue;
                using var cmd = Conn.CreateCommand();
                cmd.CommandText = "SELECT blob_enc FROM note_images WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                return cmd.ExecuteScalar() is byte[] blob ? FieldCipher.Decrypt(Key, blob, FieldCipher.Aad("note_images", "blob", id)) : null;
            }
            return null;
        }
    }

    /// <summary>Source is null when it cannot be decrypted.</summary>
    private List<(long Id, string? Source)> NoteImagesCore(long archiveId, SqliteTransaction? tx)
    {
        var result = new List<(long, string?)>();
        using var cmd = Conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, source_enc FROM note_images WHERE archive_id = $a ORDER BY id;";
        cmd.Parameters.AddWithValue("$a", archiveId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var id = r.GetInt64(0);
            result.Add((id, TryDecryptString((byte[])r[1], FieldCipher.Aad("note_images", "source", id))));
        }
        return result;
    }

    private Dictionary<long, string> LoadNotesCore()
    {
        var notes = new Dictionary<long, string>();
        using var cmd = Conn.CreateCommand();
        cmd.CommandText = "SELECT archive_id, blob_enc FROM notes;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var id = r.GetInt64(0);
            notes[id] = TryDecryptString((byte[])r[1], FieldCipher.Aad("notes", "blob", id)) ?? UnreadableNote;
        }
        return notes;
    }

    private string? TryDecryptString(byte[] blob, string aad)
    {
        try { return FieldCipher.DecryptString(Key, blob, aad); }
        catch (CryptographicException) { return null; }
    }
}
