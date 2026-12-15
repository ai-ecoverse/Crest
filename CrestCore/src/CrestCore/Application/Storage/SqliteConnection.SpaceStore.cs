using CrestCore.Contracts;

namespace CrestCore.Application;

internal sealed partial class SqliteConnection {
    #region Actions - Space store

    /// Creates a Space store's one table, `space_part(part, revision, data)`,
    /// where each part of the Space is kept at the revisions written of it.
    internal void CreateSpaceStore(int version) => Execute($"""
        CREATE TABLE IF NOT EXISTS space_part (part TEXT NOT NULL, revision INTEGER NOT NULL, data BLOB NOT NULL,
            PRIMARY KEY (part, revision));
        PRAGMA user_version = {version};
        """);

    /// The bytes of `part` at `revision`, or null when the store does not hold them.
    internal byte[]? ReadSpacePart(string part, long revision) => Query("SELECT data FROM space_part WHERE part=? AND revision=?",
        statement => {
            Bind(statement, 1, part);
            Checked(Sqlite.sqlite3_bind_int64(statement, 2, revision));
            int result = Sqlite.sqlite3_step(statement);
            if (result == Sqlite.Done) return null;
            if (result != Sqlite.Row) throw Failure(result);
            var data = Sqlite.ColumnBlob(statement, 0);
            return data.Length is > 0 and <= MaximumPartBytes
                ? data : throw new StorageException(StorageFailure.Damaged, $"The stored Space part {part} is empty or too large.");
        });

    /// The newest revision the store holds of any part, or 0 when it holds none.
    internal long NewestSpaceRevision() => Query("SELECT coalesce(max(revision), 0) FROM space_part", statement => {
        if (Sqlite.sqlite3_step(statement) != Sqlite.Row) throw Failure(Sqlite.sqlite3_extended_errcode(handle));
        return Sqlite.sqlite3_column_int64(statement, 0);
    });

    internal void WriteSpacePart(string part, long revision, byte[] data) {
        if (data.Length is 0 or > MaximumPartBytes)
            throw new StorageException(StorageFailure.Unavailable, $"The Space part {part} is empty or too large to store.");
        Insert("INSERT INTO space_part(part,revision,data) VALUES(?,?,?)", statement => {
            Bind(statement, 1, part);
            Checked(Sqlite.sqlite3_bind_int64(statement, 2, revision));
            Checked(Sqlite.BindBlob(statement, 3, data));
        });
    }

    /// Removes every revision of `part` but `kept`.
    internal void KeepOnlySpacePart(string part, long kept) => Insert("DELETE FROM space_part WHERE part=? AND revision<>?", statement => {
        Bind(statement, 1, part);
        Checked(Sqlite.sqlite3_bind_int64(statement, 2, kept));
    });

    #endregion
}
