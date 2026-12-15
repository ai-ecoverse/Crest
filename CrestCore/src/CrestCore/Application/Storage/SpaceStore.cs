using System.Text.Json.Nodes;

using CrestCore.Contracts;

namespace CrestCore.Application;

/// One Space's own file, `Spaces/<ID>/space.sqlite` beside the session file:
/// the Space's record without its history, and its history, each kept at the
/// revisions written of it. The session file names the revision of each part
/// that belongs to the session it holds, so a Space's file is written first and
/// the session file's transaction commits it; a revision the session file does
/// not name is left over from a write that never committed, or from one a
/// newer commit replaced, and goes when the session file next opens or commits. A
/// Space's directory holds everything the core keeps of the Space, its recovery
/// copies and preserved files included, so the platform can hand the directory
/// to whoever owns the Space's data and remove the Space by removing it.
///
/// Not thread-safe: the session file's writer serializes every call.
internal sealed class SpaceStore : IDisposable {
    #region Types

    /// The revisions of a Space's record and history the session file names.
    public readonly record struct Revisions(long Record, long History);

    /// A Space's record and history as its file holds them.
    public sealed record Contents(byte[] Record, byte[] History);

    #endregion

    #region Static Variables

    public const string DirectoryName = "Spaces";
    public const string FileName = "space.sqlite";
    private const string RecoveryPrefix = "recovery-";
    private const string PreservedDirectoryPrefix = "Recovery-";
    private const string RecordPart = "record";
    private const string HistoryPart = "history";
    private const int StoreVersion = 1;
    private static readonly string[] SidecarSuffixes = ["-wal", "-shm"];

    /// Where the session file's core part keeps the revisions of a Space.
    private const string StoreKey = "store";
    private const string RecordKey = "record";
    private const string HistoryKey = "history";

    #endregion

    #region Variables

    private readonly SqliteConnection connection;
    /// The next revision a write takes: newer than any the file holds,
    /// including those of writes that never committed.
    private long nextRevision;

    public Guid SpaceId { get; }

    #endregion

    #region Constructors

    private SpaceStore(Guid spaceId, SqliteConnection connection, long nextRevision) {
        SpaceId = spaceId;
        this.connection = connection;
        this.nextRevision = nextRevision;
    }

    /// Opens the Space's file under `root`, creating its directory and file
    /// when absent, and keeps only `kept` of what it holds when given. Throws
    /// `StorageException` when the file cannot be used.
    public static SpaceStore Open(string root, Guid spaceId, Revisions? kept) {
        var directory = DirectoryFor(root, spaceId);
        SessionStorage.CreateOwnerOnlyDirectory(Path.Combine(root, DirectoryName));
        SessionStorage.CreateOwnerOnlyDirectory(directory);
        var connection = SqliteConnection.Open(Path.Combine(directory, FileName), Sqlite.OpenReadWrite | Sqlite.OpenCreate);
        try {
            int version = connection.ReadUserVersion();
            if (version > StoreVersion) throw new StorageException(StorageFailure.Damaged, "The Space file is newer than this build.");
            if (!string.Equals(connection.ReadJournalMode(), "wal", StringComparison.OrdinalIgnoreCase))
                connection.Execute("PRAGMA journal_mode=WAL");
            connection.Execute("PRAGMA synchronous=FULL");
            connection.CreateSpaceStore(StoreVersion);
            if (kept is { } revisions) {
                connection.InTransaction(() => {
                    connection.KeepOnlySpacePart(RecordPart, revisions.Record);
                    connection.KeepOnlySpacePart(HistoryPart, revisions.History);
                });
            }
            return new(spaceId, connection, connection.NewestSpaceRevision() + 1);
        } catch {
            connection.Dispose();
            throw;
        }
    }

    #endregion

    #region Actions - Layout

    /// The directory that holds everything the core keeps of a Space.
    public static string DirectoryFor(string root, Guid spaceId) =>
        Path.Combine(root, DirectoryName, spaceId.ToString("D").ToUpperInvariant());

    /// The Spaces whose directories are under `root`.
    public static IReadOnlyList<Guid> Stored(string root) {
        var spaces = Path.Combine(root, DirectoryName);
        if (!Directory.Exists(spaces)) return [];
        return [.. Directory.EnumerateDirectories(spaces)
            .Select(directory => Guid.TryParse(Path.GetFileName(directory), out var id) ? id : (Guid?)null)
            .OfType<Guid>()];
    }

    /// Removes the Space's directory and everything in it. A directory that
    /// cannot go now goes when the session file next opens.
    public static void Remove(string root, Guid spaceId) {
        try {
            var directory = DirectoryFor(root, spaceId);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    #endregion

    #region Actions - Core part

    /// The Space as the session file's core part names it: its identity and
    /// the revisions of its file that belong to the session.
    public static JsonObject Reference(Guid spaceId, Revisions revisions) => new() {
        [StoredSessionCodec.Key.Id] = StoredSessionCodec.WrappedIdentity(spaceId),
        [StoreKey] = new JsonObject { [RecordKey] = revisions.Record, [HistoryKey] = revisions.History }
    };

    /// The Space and revisions a reference in the core part names. Throws
    /// `StorageException` when it names none.
    public static (Guid SpaceId, Revisions Revisions) Referenced(JsonNode? node) {
        try {
            var value = node!.AsObject();
            var store = value[StoreKey]!.AsObject();
            return (StoredSessionCodec.Identity(value[StoredSessionCodec.Key.Id]),
                new(store[RecordKey]!.GetValue<long>(), store[HistoryKey]!.GetValue<long>()));
        } catch (Exception error) when (StoredSession.IsUndecodable(error)) {
            throw new StorageException(StorageFailure.Damaged, "A Space reference does not decode.");
        }
    }

    #endregion

    #region Actions - Reading

    /// What the Space's file holds at `revisions`, read through a read-only
    /// connection, from its live file or from the recovery copy `recovery`
    /// names. Throws `StorageException` when the file or a revision is missing.
    public static Contents Read(string root, Guid spaceId, Revisions revisions, Guid? recovery = null) {
        var path = Path.Combine(DirectoryFor(root, spaceId), recovery is { } copy ? RecoveryFileName(copy) : FileName);
        if (!File.Exists(path)) throw new StorageException(StorageFailure.Damaged, "A Space's file is missing.");
        // A cleanly closed WAL database has no sidecar, and a read-only
        // connection cannot recreate one, so such a file is read as immutable.
        bool standalone = !File.Exists(path + SidecarSuffixes[0]);
        string source = standalone ? new Uri(path).AbsoluteUri + "?immutable=1" : path;
        using var reading = SqliteConnection.Open(source, Sqlite.OpenReadOnly | Sqlite.OpenUri);
        if (reading.ReadUserVersion() > StoreVersion) throw new StorageException(StorageFailure.Damaged, "The Space file is newer than this build.");
        var record = reading.ReadSpacePart(RecordPart, revisions.Record);
        var history = reading.ReadSpacePart(HistoryPart, revisions.History);
        if (record is null || history is null) throw new StorageException(StorageFailure.Damaged, "A Space's file misses a revision.");
        return new(record, history);
    }

    /// Whether the Space has the recovery copy `recovery` names.
    public static bool HasRecoveryCopy(string root, Guid spaceId, Guid recovery) =>
        File.Exists(Path.Combine(DirectoryFor(root, spaceId), RecoveryFileName(recovery)));

    #endregion

    #region Actions - Writing

    /// Writes `record` and `history`, whichever is given, at a new revision in
    /// one transaction, and answers the revisions of the Space once the
    /// session file commits them; `current` names those it holds now.
    public Revisions Write(byte[]? record, byte[]? history, Revisions? current) {
        long revision = nextRevision++;
        connection.InTransaction(() => {
            if (record is not null) connection.WriteSpacePart(RecordPart, revision, record);
            if (history is not null) connection.WriteSpacePart(HistoryPart, revision, history);
        });
        return new(record is null ? current!.Value.Record : revision, history is null ? current!.Value.History : revision);
    }

    /// Forgets every revision but `revisions`, once the session file names
    /// them. One that cannot go now goes when the store next opens.
    public void Keep(Revisions revisions) {
        try {
            connection.InTransaction(() => {
                connection.KeepOnlySpacePart(RecordPart, revisions.Record);
                connection.KeepOnlySpacePart(HistoryPart, revisions.History);
            });
        } catch (StorageException) {
        }
    }

    #endregion

    #region Actions - Recovery

    private static string RecoveryFileName(Guid recovery) => RecoveryPrefix + recovery.ToString("D").ToUpperInvariant() + ".sqlite";

    /// Copies the file as it is now, WAL included, as the recovery copy
    /// `recovery` names, beside it.
    public void SaveRecoveryCopy(string root, Guid recovery) {
        var directory = DirectoryFor(root, SpaceId);
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("D").ToUpperInvariant() + ".sqlite");
        try {
            connection.Backup(temporary);
            File.Move(temporary, Path.Combine(directory, RecoveryFileName(recovery)), overwrite: true);
        } finally {
            foreach (var file in SidecarSuffixes.Select(suffix => temporary + suffix).Prepend(temporary)) File.Delete(file);
        }
    }

    /// Removes every recovery copy of the Space under `root` but `kept`.
    public static void RemoveRecoveryCopies(string root, Guid spaceId, Guid? kept) {
        var directory = DirectoryFor(root, spaceId);
        if (!Directory.Exists(directory)) return;
        var keptName = kept is { } copy ? RecoveryFileName(copy) : null;
        foreach (var file in Directory.EnumerateFiles(directory, RecoveryPrefix + "*")) {
            if (Path.GetFileName(file) == keptName) continue;
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// Replaces the Space's live file with the recovery copy `recovery` names,
    /// while no core has it open, after preserving the live file and its
    /// sidecars in a `Recovery-` directory inside the Space's own.
    public static void Restore(string root, Guid spaceId, Guid recovery) {
        var directory = DirectoryFor(root, spaceId);
        var live = Path.Combine(directory, FileName);
        var files = SidecarSuffixes.Select(suffix => live + suffix).Prepend(live).Where(File.Exists).ToArray();
        if (files.Length > 0) {
            var preserved = Path.Combine(directory, PreservedDirectoryPrefix + Guid.NewGuid().ToString("D").ToUpperInvariant());
            SessionStorage.CreateOwnerOnlyDirectory(preserved);
            foreach (var file in files) File.Copy(file, Path.Combine(preserved, Path.GetFileName(file)));
        }
        var candidate = Path.Combine(directory, Guid.NewGuid().ToString("D").ToUpperInvariant() + ".sqlite");
        try {
            File.Copy(Path.Combine(directory, RecoveryFileName(recovery)), candidate);
            foreach (var sidecar in SidecarSuffixes.Select(suffix => live + suffix)) File.Delete(sidecar);
            File.Move(candidate, live, overwrite: true);
        } finally {
            File.Delete(candidate);
        }
    }

    #endregion

    #region Actions - Lifetime

    public void Dispose() => connection.Dispose();

    #endregion
}
