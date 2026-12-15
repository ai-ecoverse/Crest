using System.Security.Cryptography;
using System.Text.Json.Nodes;

using CrestCore.Contracts;

namespace CrestCore.Application;

/// The session file the core owns: `session.sqlite` in the host's storage
/// directory, with the table, part names and pragmas every earlier release
/// used. Since storage version 2 each Space keeps its record and history in a
/// file of its own, a `SpaceStore` under `Spaces/`, and the session file's core
/// part names the revisions of each that belong to the session; a file an
/// earlier release wrote, which kept every Space in the core part and each
/// history in a part of its own, is read as it is and takes the new layout with
/// the next session it saves. A build that predates the layout refuses a file
/// that has it as one from a newer app.
///
/// A save writes each Space whose record or history changed into the Space's
/// file first, at a new revision, and then commits the session file's
/// transaction that names it, so the session file's commit is the one moment a
/// save takes effect: a crash before it leaves the session as it was, and the
/// revisions it wrote go once the Space's file next opens. Removing a Space
/// from the session removes its directory once the commit that removed it is
/// on disk.
///
/// One connection writes the file, one writer at a time. Accepted revisions
/// are saved behind by one worker thread, which gathers them for a moment,
/// always writes the newest one and never an older revision over a newer
/// one. Durable saves write on the caller's thread before the revision is
/// published. A journal is always written in one transaction with the newest
/// accepted session, so the journal is never ahead of the session on disk.
/// Parts whose bytes did not change are not rewritten.
///
/// Everything the file is handed to write takes the next file revision: each
/// accepted session revision and each change to this device's saved windows.
/// `PendingRevision` answers the newest one not on disk yet, and `Saved`
/// announces each newer revision up to which everything is on disk.
///
/// The writer lock is never taken while the session gate is held, and changes
/// are announced only after every storage lock is released.
internal sealed partial class SessionStorage : IDisposable {
    #region Types

    /// What the files held of a Space when the session file last committed:
    /// the revisions it names and the digests of their bytes.
    private sealed record WrittenSpace(SpaceStore.Revisions Revisions, byte[] RecordHash, byte[] HistoryHash);

    /// What a validated file held: its parts, its storage version, the session
    /// they decode to, and what each Space's file held at the revisions named.
    private sealed record Loaded(Dictionary<string, byte[]> Parts, int Version, StoredSession Session,
        IReadOnlyDictionary<Guid, (SpaceStore.Revisions Revisions, SpaceStore.Contents Contents)> Spaces);

    /// The newest value of one kind the file was handed and has not written.
    /// It supersedes every earlier one, so writing it writes them all:
    /// `Revision` is the file revision it was handed at, and `Since` the
    /// oldest file revision of its kind still unwritten.
    private sealed record Unwritten<T>(T Value, ulong Revision, ulong Since) {
        #region Actions - Revisions

        /// `value`, handed at `revision`, in place of `earlier`.
        public static Unwritten<T> Replacing(Unwritten<T>? earlier, T value, ulong revision) =>
            new(value, revision, earlier?.Since ?? revision);

        /// What stays unwritten once the value handed at `written` is on disk:
        /// nothing when that was this one, or this newer one.
        public Unwritten<T>? After(ulong written) =>
            Revision <= written ? null : this with { Since = Math.Max(Since, written + 1) };

        #endregion
    }

    #endregion

    #region Static Variables

    public const string FileName = "session.sqlite";
    private const string RecoveryFileName = "session.recovery.sqlite";
    private const string RestoreMarkerSuffix = ".restore-pending";
    /// Beside the file while the cloud transport owes a full pull: the file
    /// holds a seed that stands in for an unreadable installed session, or a
    /// restored journal that its newer cursor cannot describe. The transport
    /// removes it once it has opted in.
    private const string CloudRecoverySuffix = ".cloud-recovery";
    private const string PreservedDirectoryPrefix = "Recovery-";
    private const string TemporaryExtension = ".sqlite";
    private static readonly string[] SidecarSuffixes = ["-wal", "-shm"];
    /// The rollback journal SQLite keeps beside a checkpoint copy while it writes.
    private const string RollbackJournalSuffix = "-journal";
    private const int StorageVersion = 2;
    /// The version of a file whose core part keeps every Space and whose
    /// histories are parts beside it, as every release before Space files wrote.
    private const int SharedSpacesVersion = 1;
    /// How long the worker gathers revisions after the first unwritten one
    /// before saving the newest. A page load reports its address, title and
    /// icon in quick succession, and each would otherwise encode and commit
    /// the whole session on its own.
    private static readonly TimeSpan SaveBehindDelay = TimeSpan.FromMilliseconds(500);
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    #endregion

    #region Variables

    private readonly SqliteConnection connection;
    private readonly Action<Change> announce;
    private readonly Thread worker;
    /// Guards what is unwritten, the revisions handed out and the worker's
    /// wake-up; the worker waits on it.
    private readonly object queue = new();
    /// One writer at a time, and the only owner of the connection.
    private readonly Lock writing = new();
    /// The SHA-256 digest of every part the file holds, as last committed,
    /// avoiding permanent retention of multi-megabyte session and journal BLOBs.
    private readonly Dictionary<string, byte[]> writtenHashes;
    /// The raw bytes of any active login-vault deletion receipts, which stay
    /// small and are verified against SQLite before replay or completion.
    private readonly Dictionary<string, byte[]> writtenReceipts;
    private SessionState? writtenSession;
    /// The storage version the file holds: one with shared Spaces takes the
    /// Space files with the next session it saves.
    private int storedVersion;
    /// What each Space's file held when the session file last committed, and
    /// the Space files open for writing.
    private readonly Dictionary<Guid, WrittenSpace> writtenSpaces = [];
    private readonly Dictionary<Guid, SpaceStore> openSpaces;
    private NativeSyncJournal? writtenJournal;
    /// The newest accepted session revision not yet written.
    private Unwritten<(SessionState Session, ulong Revision)>? pending;
    /// The newest device records not yet written, and those the file holds,
    /// or null while the file's device store could not be read.
    private Unwritten<DeviceRecords>? pendingDevice;
    private DeviceRecords? writtenDevice;
    /// The newest session revision handed to the file or saved durably, and
    /// the newest one the file holds.
    private ulong handedRevision, writtenRevision;
    /// The newest file revision handed out, and the newest one `Saved` named.
    private ulong fileRevision, savedRevision;
    private bool pendingIsNew, stopping, closed;
    /// Whether a caller waits for what is unwritten, so the worker saves it
    /// without gathering later revisions first.
    private bool expedited;

    public string Directory { get; }

    /// What the device store held when the file was opened.
    public DeviceRecords? Device { get; }

    /// The cloud transport's state the device store held when the file was
    /// opened, or null while it held none.
    public CloudTransportRecord? CloudTransport { get; }

    /// Whether a restore or a replaced session left the cloud-recovery marker
    /// beside the file for the transport to start over from a full pull.
    public bool CloudRecoveryRequested => File.Exists(Path.Combine(Directory, FileName) + CloudRecoverySuffix);

    /// The newest file revision handed to the file and not yet on disk, or null.
    public ulong? PendingRevision {
        get {
            lock (queue) return WrittenThrough < fileRevision ? fileRevision : null;
        }
    }

    /// Whether the file holds a session.
    public bool HoldsSession {
        get {
            lock (writing) return writtenHashes.ContainsKey(StoragePart.Core.Name);
        }
    }

    /// The newest file revision up to which everything is on disk. The caller
    /// holds the queue lock.
    private ulong WrittenThrough => Math.Min(pending?.Since ?? fileRevision + 1, pendingDevice?.Since ?? fileRevision + 1) - 1;

    #endregion

    #region Constructors

    private SessionStorage(string directory, SqliteConnection connection, Loaded loaded, Dictionary<Guid, SpaceStore> spaces,
        DeviceRecords? device, CloudTransportRecord? cloudTransport, Action<Change> announce) {
        Directory = directory;
        this.connection = connection;
        var parts = loaded.Parts;
        var (session, journal) = (loaded.Session.Session, loaded.Session.Journal);
        writtenHashes = new(parts.Count, StringComparer.Ordinal);
        writtenReceipts = new(StringComparer.Ordinal);
        foreach (var (part, data) in parts) RecordWritten(part, data);
        foreach (var (spaceId, (revisions, contents)) in loaded.Spaces)
            writtenSpaces[spaceId] = new(revisions, SHA256.HashData(contents.Record), SHA256.HashData(contents.History));
        openSpaces = spaces;
        storedVersion = loaded.Version;
        writtenSession = session;
        Device = device;
        CloudTransport = cloudTransport;
        writtenDevice = device;
        writtenJournal = journal;
        this.announce = announce;
        worker = new Thread(Run) { IsBackground = true, Name = "Crest session storage" };
        worker.Start();
    }

    /// Opens `session.sqlite` in `directory`, creating both when absent, and
    /// answers what it held in `loaded`. An existing file is validated
    /// read-only first, because a writable connection may replay or truncate a
    /// damaged WAL that recovery still needs. Throws `Rejected` naming why the
    /// file cannot be used.
    public static SessionStorage Open(string directory, Action<Change> announce, out StoredSession loaded) {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(announce);
        string path = Path.Combine(directory, FileName);
        if (File.Exists(path + RestoreMarkerSuffix)) throw new Rejected(new StorageRestoreInterrupted());
        try {
            CreateDirectory(directory);
            var beforeValidate = SnapshotFiles(path);
            var validated = File.Exists(path) ? Validate(path) : null;
            var connection = SqliteConnection.Open(path, Sqlite.OpenReadWrite | Sqlite.OpenCreate);
            try {
                int version = connection.ReadUserVersion();
                RequireVersion(version);
                bool migrated = false;
                if (!string.Equals(connection.ReadJournalMode(), "wal", StringComparison.OrdinalIgnoreCase)) {
                    connection.Execute("PRAGMA journal_mode=WAL");
                    migrated = true;
                }
                connection.Execute("PRAGMA synchronous=FULL");
                if (version == 0 || !connection.HasExpectedSchema()) {
                    connection.InTransaction(() => {
                        connection.Execute("CREATE TABLE IF NOT EXISTS checkpoint (part TEXT PRIMARY KEY, data BLOB NOT NULL)");
                        connection.CreateDeviceTables();
                        // An unversioned file that holds a session holds it as
                        // every release before the versions wrote it.
                        if (version == 0)
                            version = connection.Read(StoragePart.Core.Name) is null ? StorageVersion : SharedSpacesVersion;
                        connection.Execute($"PRAGMA user_version={version}");
                    });
                    migrated = true;
                }
                Loaded current;
                if (validated is { } earlier && !migrated && SnapshotFiles(path) == beforeValidate) {
                    current = earlier;
                } else {
                    var parts = ReadAll(connection);
                    current = validated is { } prior && prior.Version == version && SameParts(prior.Parts, parts)
                        ? prior : Decode(directory, parts, version, recovery: null);
                }
                loaded = current.Session;
                RemoveStraySpaces(directory, current.Session.Session);
                var spaces = OpenSpaces(directory, current);
                try {
                    return new(directory, connection, current, spaces, ReadDevice(connection), ReadCloudTransport(connection), announce);
                } catch {
                    foreach (var store in spaces.Values) store.Dispose();
                    throw;
                }
            } catch {
                connection.Dispose();
                throw;
            }
        } catch (StorageException error) {
            throw new Rejected(new StorageUnreadable(error.Reason));
        } catch (IOException) {
            throw new Rejected(new StorageUnreadable(StorageFailure.Unavailable));
        } catch (UnauthorizedAccessException) {
            throw new Rejected(new StorageUnreadable(StorageFailure.ReadOnly));
        }
    }

    #endregion

    #region Actions - Opening

    private static void CreateDirectory(string directory) => CreateOwnerOnlyDirectory(directory);

    /// Creates `directory` for the device's owner alone where the system lets
    /// it say so.
    internal static void CreateOwnerOnlyDirectory(string directory) {
        if (OperatingSystem.IsWindows()) System.IO.Directory.CreateDirectory(directory);
        else System.IO.Directory.CreateDirectory(directory, OwnerOnly);
    }

    /// Removes the directory of every Space under `directory` that `session`
    /// does not hold: one whose removal was committed but not finished, or one
    /// a save wrote before a session file's commit that never came.
    private static void RemoveStraySpaces(string directory, SessionState? session) {
        var kept = session?.Spaces.Select(space => space.Id).ToHashSet() ?? [];
        foreach (var spaceId in SpaceStore.Stored(directory).Where(id => !kept.Contains(id))) SpaceStore.Remove(directory, spaceId);
    }

    /// The file of each Space `loaded` names, open for writing, each holding
    /// only the revisions the session file names.
    private static Dictionary<Guid, SpaceStore> OpenSpaces(string directory, Loaded loaded) {
        var spaces = new Dictionary<Guid, SpaceStore>();
        try {
            foreach (var (spaceId, (revisions, _)) in loaded.Spaces) spaces[spaceId] = SpaceStore.Open(directory, spaceId, revisions);
            return spaces;
        } catch {
            foreach (var store in spaces.Values) store.Dispose();
            throw;
        }
    }

    /// The session `parts` hold in a file of `version`, reading each Space's
    /// file under `directory`, or its recovery copy `recovery` names. Throws
    /// `Rejected` when they do not decode.
    private static Loaded Decode(string directory, Dictionary<string, byte[]> parts, int version, Guid? recovery) {
        if (version == SharedSpacesVersion) return new(parts, version, StoredSession.Decode(parts), new Dictionary<Guid, (SpaceStore.Revisions, SpaceStore.Contents)>());
        var spaces = new Dictionary<Guid, (SpaceStore.Revisions, SpaceStore.Contents)>();
        var session = StoredSession.Decode(parts, (spaceId, revisions) => {
            var contents = SpaceStore.Read(directory, spaceId, revisions, recovery);
            spaces[spaceId] = (revisions, contents);
            return contents;
        });
        return new(parts, version, session, spaces);
    }

    private static string[] WithSidecars(string path) => [path, .. SidecarSuffixes.Select(suffix => path + suffix)];

    private static (bool Exists, long Length, long MtimeTicks, long WalLength, long WalMtimeTicks) SnapshotFiles(string path) {
        var main = new FileInfo(path);
        var wal = new FileInfo(path + SidecarSuffixes[0]);
        long walLength = wal.Exists ? wal.Length : 0;
        return (main.Exists, main.Exists ? main.Length : 0, main.Exists ? main.LastWriteTimeUtc.Ticks : 0,
            walLength, walLength > 0 ? wal.LastWriteTimeUtc.Ticks : 0);
    }

    /// Reads and decodes an existing file through a read-only connection. A
    /// cleanly closed WAL database has no sidecar, and a read-only connection
    /// cannot recreate one, so a file without a WAL is read as immutable.
    private static Loaded? Validate(string path) {
        var read = ReadValidated(path);
        return read is { } parts ? Decode(System.IO.Path.GetDirectoryName(path)!, parts.Parts, parts.Version, recovery: null) : null;
    }

    /// The parts and storage version of an existing file, read through a
    /// read-only connection, or null for one no release versioned.
    private static (Dictionary<string, byte[]> Parts, int Version)? ReadValidated(string path) {
        bool standalone = !File.Exists(path + SidecarSuffixes[0]);
        string source = standalone ? new Uri(path).AbsoluteUri + "?immutable=1" : path;
        using var validation = SqliteConnection.Open(source, Sqlite.OpenReadOnly | Sqlite.OpenUri);
        int version = validation.ReadUserVersion();
        RequireVersion(version);
        if (version == 0) return null;
        return (ReadAll(validation), version);
    }

    private static void RequireVersion(int version) {
        if (version > StorageVersion) throw new Rejected(new StorageFromNewerApp());
        if (version < 0) throw new Rejected(new StorageUnreadable(StorageFailure.Damaged));
    }

    /// The device store, or null when it cannot be read: the session never
    /// depends on it, and the next write rewrites every part of it.
    private static DeviceRecords? ReadDevice(SqliteConnection source) {
        try {
            return source.ReadDevice();
        } catch (StorageException) {
            return null;
        }
    }

    /// The cloud transport's state, or null when the store keeps none or it
    /// cannot be read: the transport then starts over from a full pull.
    private static CloudTransportRecord? ReadCloudTransport(SqliteConnection source) {
        try {
            return source.ReadCloudTransport();
        } catch (StorageException) {
            return null;
        }
    }

    private static Dictionary<string, byte[]> ReadAll(SqliteConnection source) =>
        source.Parts().ToDictionary(part => part, part => source.Read(part)!, StringComparer.Ordinal);

    private static bool SameParts(Dictionary<string, byte[]> first, Dictionary<string, byte[]> second) =>
        first.Count == second.Count
        && first.All(part => second.TryGetValue(part.Key, out var bytes) && bytes.AsSpan().SequenceEqual(part.Value));

    #endregion

    #region Actions - Saving

    /// Hands the worker a published revision to save behind, at the next file
    /// revision. A revision no newer than one already handed or saved durably
    /// is ignored.
    public void Enqueue(SessionState session, ulong revision) {
        ArgumentNullException.ThrowIfNull(session);
        lock (queue) {
            if (stopping || revision <= handedRevision) return;
            handedRevision = revision;
            pending = Unwritten<(SessionState, ulong)>.Replacing(pending, (session, revision), ++fileRevision);
            pendingIsNew = true;
            Monitor.Pulse(queue);
        }
    }

    /// Writes `session` at `revision`, with `journal` when it changed, before
    /// returning; `encoded` holds parts already encoded for it. Throws
    /// `StorageException` and leaves the file as it was when the write fails.
    public void Save(SessionState session, ulong revision, NativeSyncJournal? journal = null,
        NativeSessionCheckpoint? encoded = null) {
        ArgumentNullException.ThrowIfNull(session);
        Announce(Write(session, revision, journal, encoded));
    }

    /// Writes `journal` before returning, in one transaction with `session`,
    /// which was accepted at `revision` and handed to no worker, or with a
    /// newer accepted session that is not on disk yet; with none when the
    /// file holds a newer one already. `encoded` holds parts already encoded
    /// for `session`. Throws `StorageException` and leaves the file as it was
    /// when the write fails.
    public void SaveAccepted(SessionState session, ulong revision, NativeSyncJournal journal, NativeSessionCheckpoint? encoded = null) {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(journal);
        Saved? saved;
        lock (writing) {
            bool superseded;
            lock (queue) superseded = revision <= writtenRevision || pending is { } next && next.Value.Revision > revision;
            saved = superseded ? Write(null, 0, journal) : Write(session, revision, journal, encoded);
        }
        Announce(saved);
    }

    /// Writes `journal` before returning, in one transaction with the newest
    /// accepted session that is not on disk yet.
    public void SaveJournal(NativeSyncJournal journal) {
        ArgumentNullException.ThrowIfNull(journal);
        Announce(Write(null, 0, journal));
    }

    /// Writes the first session into a file that holds none, with the journal
    /// that goes with it. Throws `StorageException` when the write fails.
    public void Install(SessionState session, NativeSyncJournal? journal) {
        ArgumentNullException.ThrowIfNull(session);
        lock (writing) {
            RequireOpen();
            if (writtenHashes.ContainsKey(StoragePart.Core.Name)) throw new InvalidOperationException("The file already holds a session.");
            WriteParts(session, journal);
        }
    }

    /// Hands the worker the device records to save behind, at the next file
    /// revision. The newest records replace any that are still pending.
    public void EnqueueDevice(DeviceRecords records) {
        ArgumentNullException.ThrowIfNull(records);
        lock (queue) {
            if (stopping) return;
            pendingDevice = Unwritten<DeviceRecords>.Replacing(pendingDevice, records, ++fileRevision);
            pendingIsNew = true;
            Monitor.Pulse(queue);
        }
    }

    /// Writes the cloud transport's state, when `record` holds one, and the
    /// change of its server fields, with `adoption`'s marker when it is one,
    /// in one transaction before returning. Throws `StorageException` and
    /// leaves the file as it was when the write fails.
    public void SaveCloudTransport(CloudTransportRecord? record, CloudFieldWrite? fields, DeviceAdoption? adoption) {
        lock (writing) {
            RequireOpen();
            connection.InTransaction(() => {
                if (record is not null) connection.WriteCloudTransport(record);
                if (fields is not null) connection.WriteCloudFields(fields.Clearing, fields.Updated, fields.Removed);
                if (adoption is not null) connection.MarkAdopted(adoption);
            });
        }
    }

    /// The server fields the device store keeps of `names`. Throws
    /// `StorageException` when they cannot be read.
    public IReadOnlyList<CloudRecordFields> CloudFields(IReadOnlyList<string> names) {
        ArgumentNullException.ThrowIfNull(names);
        lock (writing) {
            RequireOpen();
            return connection.ReadCloudFields(names);
        }
    }

    /// Writes the device records before returning, in place of every record
    /// handed to the worker before them: the caller reads and saves them under
    /// the device lock, so they are the newest. Throws `StorageException` and
    /// leaves the file as it was when the write fails.
    public void SaveDevice(DeviceRecords records) {
        ArgumentNullException.ThrowIfNull(records);
        Saved? saved;
        lock (writing) {
            RequireOpen();
            connection.InTransaction(() => connection.WriteDevice(records, writtenDevice));
            writtenDevice = records;
            lock (queue) {
                pendingDevice = null;
                saved = Advance();
            }
        }
        Announce(saved);
    }

    /// Has the worker save what is unwritten now instead of after its delay,
    /// for a caller about to wait until it is on disk. That includes what a
    /// failed write left unwritten, which nothing else would retry until the
    /// next edit; the retry's `Saved` or `StorageFailed` releases the caller.
    public void Expedite() {
        lock (queue) {
            if (pending is null && pendingDevice is null) return;
            pendingIsNew = true;
            expedited = true;
            Monitor.Pulse(queue);
        }
    }

    private void Run() {
        while (true) {
            lock (queue) {
                while (!pendingIsNew && !stopping) Monitor.Wait(queue);
                if (!pendingIsNew) return;
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (!stopping && !expedited && SaveBehindDelay - waited.Elapsed is { Ticks: > 0 } remaining) Monitor.Wait(queue, remaining);
                pendingIsNew = false;
                expedited = false;
            }
            Announce(WriteBehindBatch());
        }
    }

    /// Saves the newest pending session revision and device records together in
    /// one SQLite transaction so a navigation pays one `F_FULLFSYNC` instead of
    /// two. A failure is published, and both stay pending for the next attempt.
    private Change? WriteBehindBatch() {
        try {
            lock (writing) {
                RequireOpen();
                Unwritten<(SessionState Session, ulong Revision)>? owedSession = null;
                Unwritten<DeviceRecords>? owedDevice = null;
                lock (queue) {
                    if (pending is { } next && next.Value.Revision > writtenRevision) owedSession = next;
                    owedDevice = pendingDevice;
                }
                if (owedSession is null && owedDevice is null) return null;
                SessionState? session = owedSession?.Value.Session;
                DeviceRecords? records = owedDevice?.Value;
                bool writesDevice = records is not null && !records.Equals(writtenDevice);
                WriteParts(session, journal: null, encoded: null, device: writesDevice ? records : null);
                if (owedSession is not null) writtenRevision = owedSession.Value.Revision;
                if (records is not null) writtenDevice = records;
                lock (queue) {
                    if (owedSession is not null) pending = pending?.After(owedSession.Revision);
                    if (owedDevice is not null) pendingDevice = pendingDevice?.After(owedDevice.Revision);
                    return Advance();
                }
            }
        } catch (Exception error) {
            return new StorageFailed(error is StorageException storage ? storage.Reason : StorageFailure.Unavailable);
        }
    }

    /// Writes one transaction under the writer lock: `session` or, without
    /// one, the newest pending revision, and `journal`. A durable `session`
    /// takes the next file revision once it is written. Answers `Saved` when
    /// the file now holds a newer file revision.
    private Saved? Write(SessionState? session, ulong revision, NativeSyncJournal? journal,
        NativeSessionCheckpoint? encoded = null) {
        lock (writing) {
            RequireOpen();
            Unwritten<(SessionState Session, ulong Revision)>? owed = null;
            if (session is null) {
                lock (queue) {
                    if (pending is { } next && next.Value.Revision > writtenRevision) {
                        owed = next;
                        (session, revision) = next.Value;
                    }
                }
            } else if (revision <= writtenRevision) {
                throw new InvalidOperationException("A durable save must be newer than the file.");
            }
            if (session is null && journal is null) return null;
            WriteParts(session, journal, encoded);
            if (session is null) return null;
            writtenRevision = revision;
            lock (queue) {
                if (owed is not null) {
                    pending = pending?.After(owed.Revision);
                } else {
                    handedRevision = Math.Max(handedRevision, revision);
                    fileRevision++;
                    if (pending is { } superseded && superseded.Value.Revision <= revision) pending = null;
                }
                return Advance();
            }
        }
    }

    /// `Saved` for the newest file revision up to which everything is on
    /// disk, when `Saved` has not named it yet. The caller holds the queue lock.
    private Saved? Advance() {
        var through = WrittenThrough;
        if (through <= savedRevision) return null;
        savedRevision = through;
        return new Saved(checked((long)through));
    }

    /// Writes every part of `session`, `journal`, and optional `device` records
    /// whose bytes changed: the records and histories of the Spaces that
    /// changed into their own files first, then the rest in one transaction of
    /// the session file, which commits them. A file of shared Spaces takes the
    /// Space files with the first session it saves. The caller holds the
    /// writer lock.
    private void WriteParts(SessionState? session, NativeSyncJournal? journal, NativeSessionCheckpoint? encoded = null,
        DeviceRecords? device = null) {
        var puts = new List<(string Part, byte[] Data)>();
        var removals = new List<string>();
        var spaceWrites = new List<(Guid SpaceId, WrittenSpace Written)>();
        var removedSpaces = new List<Guid>();
        bool migrates = false;
        if (session is not null) {
            var checkpoint = encoded ?? new NativeSessionCheckpoint(session);
            var previous = writtenSession?.Spaces.ToDictionary(space => space.Id) ?? [];
            var references = new List<JsonObject>(session.Spaces.Count);
            foreach (var space in session.Spaces) {
                var written = writtenSpaces.GetValueOrDefault(space.Id);
                previous.TryGetValue(space.Id, out var earlier);
                var revisions = written?.Revisions;
                if (written is null || !ReferenceEquals(earlier, space)) {
                    var record = checkpoint.SpaceRecord(space.Id);
                    var recordHash = SHA256.HashData(record);
                    bool recordChanged = written is null || !written.RecordHash.AsSpan().SequenceEqual(recordHash);
                    // History that is the same list the file already holds needs no encoding.
                    byte[]? history = written is not null && earlier is not null && ReferenceEquals(earlier.History, space.History)
                        ? null : checkpoint.History(space.Id);
                    var historyHash = history is null ? written!.HistoryHash : SHA256.HashData(history);
                    bool historyChanged = written is null || !written.HistoryHash.AsSpan().SequenceEqual(historyHash);
                    if (recordChanged || historyChanged) {
                        revisions = SpaceStoreFor(space.Id)
                            .Write(recordChanged ? record : null, historyChanged ? history : null, revisions);
                        spaceWrites.Add((space.Id, new(revisions.Value, recordHash, historyHash)));
                    }
                }
                references.Add(SpaceStore.Reference(space.Id, revisions!.Value));
            }
            AddIfChanged(puts, StoragePart.Core, checkpoint.StoredCore(references));
            var kept = session.Spaces.Select(space => space.Id).ToHashSet();
            removedSpaces.AddRange(writtenSpaces.Keys.Where(spaceId => !kept.Contains(spaceId)));
            // Histories are parts of their own only in a file of shared Spaces.
            removals.AddRange(writtenHashes.Keys.Where(name => new StoragePart(name).IsHistory));
            migrates = storedVersion < StorageVersion;
            WriteVaultDeletionReceipts(session, puts, removals);
        }
        if (journal is not null && !ReferenceEquals(journal, writtenJournal)) AddIfChanged(puts, StoragePart.Journal, journal.Read());
        if (puts.Count > 0 || removals.Count > 0 || device is not null || migrates) {
            connection.InTransaction(() => {
                foreach (var (part, data) in puts) connection.Write(part, data);
                foreach (var part in removals) connection.Remove(part);
                if (device is not null) connection.WriteDevice(device, writtenDevice);
                if (migrates) connection.Execute($"PRAGMA user_version={StorageVersion}");
            });
            foreach (var (part, data) in puts) RecordWritten(part, data);
            foreach (var part in removals) RemoveWritten(part);
            if (migrates) storedVersion = StorageVersion;
        }
        foreach (var (spaceId, written) in spaceWrites) {
            writtenSpaces[spaceId] = written;
            openSpaces[spaceId].Keep(written.Revisions);
        }
        foreach (var spaceId in removedSpaces) {
            writtenSpaces.Remove(spaceId);
            if (openSpaces.Remove(spaceId, out var store)) store.Dispose();
            SpaceStore.Remove(Directory, spaceId);
        }
        if (session is not null) {
            ForgetCompletedVaultDeletions(session);
            writtenSession = session;
        }
        if (journal is not null) writtenJournal = journal;
    }

    /// The Space's file, open for writing, made for a Space the file does not
    /// hold yet.
    private SpaceStore SpaceStoreFor(Guid spaceId) {
        if (openSpaces.TryGetValue(spaceId, out var store)) return store;
        store = SpaceStore.Open(Directory, spaceId, writtenSpaces.GetValueOrDefault(spaceId)?.Revisions);
        openSpaces[spaceId] = store;
        return store;
    }

    private void AddIfChanged(List<(string Part, byte[] Data)> puts, StoragePart part, byte[] data) {
        var digest = SHA256.HashData(data);
        if (!writtenHashes.TryGetValue(part.Name, out var current) || !current.AsSpan().SequenceEqual(digest)) puts.Add((part.Name, data));
    }

    private void RecordWritten(string part, byte[] data) {
        writtenHashes[part] = SHA256.HashData(data);
        if (VaultDeletionReceipt.Decode(part, data) is not null) writtenReceipts[part] = data;
        else writtenReceipts.Remove(part);
    }

    private void RemoveWritten(string part) {
        writtenHashes.Remove(part);
        writtenReceipts.Remove(part);
    }

    private void RequireOpen() {
        if (closed) throw new StorageException(StorageFailure.Unavailable, "The session file is closed.");
    }

    private void Announce(Change? change) {
        if (change is not null) announce(change);
    }

    #endregion

    #region Actions - Recovery

    /// Preserves the file as it is now, WAL included, as the standalone
    /// recovery checkpoint, when it holds both a session and a journal, with a
    /// recovery copy of each Space's file beside it that the checkpoint names.
    /// The checkpoint replaces the one before it in one move, after its Spaces'
    /// copies are in place, so the last one in place always finds its copies.
    /// Recovery restores it after a launch that cannot read the file.
    public void SaveRecoveryCheckpoint() {
        lock (writing) {
            RequireOpen();
            if (!writtenHashes.ContainsKey(StoragePart.Core.Name) || !writtenHashes.ContainsKey(StoragePart.Journal.Name)) return;
            var recovery = Guid.NewGuid();
            var spaces = storedVersion == StorageVersion ? writtenSpaces.Keys.ToArray() : [];
            foreach (var spaceId in spaces) SpaceStoreFor(spaceId).SaveRecoveryCopy(Directory, recovery);
            string temporary = Path.Combine(Directory, Guid.NewGuid().ToString("D").ToUpperInvariant() + TemporaryExtension);
            string sourcePath = Path.Combine(Directory, FileName);
            var wal = new FileInfo(sourcePath + SidecarSuffixes[0]);
            try {
                // When the database has no uncheckpointed WAL frames (the normal
                // cleanly-closed launch state), a direct file copy avoids
                // SQLite's page-by-page backup and its extra fsync.
                if (!wal.Exists || wal.Length == 0) File.Copy(sourcePath, temporary, overwrite: true);
                else connection.Backup(temporary);
                if (storedVersion == StorageVersion) {
                    using var copy = SqliteConnection.Open(temporary, Sqlite.OpenReadWrite);
                    copy.Write(StoragePart.Recovery.Name, recovery.ToByteArray());
                }
                File.Move(temporary, Path.Combine(Directory, RecoveryFileName), overwrite: true);
            } finally {
                foreach (var file in SidecarSuffixes.Select(suffix => temporary + suffix).Prepend(temporary)) File.Delete(file);
            }
            foreach (var spaceId in spaces) SpaceStore.RemoveRecoveryCopies(Directory, spaceId, kept: recovery);
        }
    }

    /// Leaves the cloud-recovery marker beside the file, before the seed that
    /// stands in for an unreadable installed session is written.
    public void RequestCloudRecovery() => RequestCloudRecovery(Path.Combine(Directory, FileName));

    /// Removes the cloud-recovery marker once the transport's state starts
    /// over. A marker that cannot be removed is honoured again next launch,
    /// which pulls everything again and changes nothing else.
    public void ConsumeCloudRecovery() {
        try {
            File.Delete(Path.Combine(Directory, FileName) + CloudRecoverySuffix);
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    private static void RequestCloudRecovery(string path) => File.WriteAllBytes(path + CloudRecoverySuffix, []);

    /// Replaces the file in `directory` with its recovery checkpoint while no
    /// core has it open. The checkpoint is validated read-only first, and the
    /// file is touched only once a copy of it with every part decoded is ready:
    /// that copy's journal gets a new device identity, so it never reissues a
    /// version it issued after the checkpoint. A Space removed since the
    /// checkpoint took its recovery copy with it, so the copy leaves it out.
    /// The file and its sidecars are preserved in a `Recovery-` directory
    /// beside it, and each Space's in one inside the Space's own directory, and
    /// the restore marker names the file's until every copy is in place, so an
    /// interrupted restore refuses the directory instead of starting a fresh
    /// session. The cloud-recovery marker stays for the transport. Throws
    /// `Rejected`.
    public static void Restore(string directory) {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string path = Path.Combine(directory, FileName);
        string checkpoint = Path.Combine(directory, RecoveryFileName);
        string candidate = Path.Combine(directory, Guid.NewGuid().ToString("D").ToUpperInvariant() + TemporaryExtension);
        try {
            if (!File.Exists(checkpoint)) throw new Rejected(new RecoveryCheckpointUnusable(StorageFailure.Unavailable));
            var restorable = Restorable(directory, checkpoint);
            File.Copy(checkpoint, candidate);
            using (var copy = SqliteConnection.Open(candidate, Sqlite.OpenReadWrite)) {
                copy.InTransaction(() => {
                    copy.Write(StoragePart.Journal.Name, restorable.Journal.Recovered(Guid.NewGuid()).Read());
                    if (restorable.Core is { } core) copy.Write(StoragePart.Core.Name, core);
                    copy.Remove(StoragePart.Recovery.Name);
                });
            }
            string preserved = Path.Combine(directory, PreservedDirectoryPrefix + Guid.NewGuid().ToString("D").ToUpperInvariant());
            CreateDirectory(preserved);
            foreach (var file in WithSidecars(path).Where(File.Exists))
                File.Copy(file, Path.Combine(preserved, Path.GetFileName(file)));
            File.WriteAllText(path + RestoreMarkerSuffix, preserved);
            RequestCloudRecovery(path);
            if (restorable.Recovery is { } recovery)
                foreach (var spaceId in restorable.Spaces) SpaceStore.Restore(directory, spaceId, recovery);
            foreach (var sidecar in WithSidecars(path).Skip(1)) File.Delete(sidecar);
            File.Move(candidate, path, overwrite: true);
            File.Delete(path + RestoreMarkerSuffix);
        } catch (StorageException error) {
            throw new Rejected(new RecoveryCheckpointUnusable(error.Reason));
        } catch (IOException) {
            throw new Rejected(new RecoveryCheckpointUnusable(StorageFailure.Unavailable));
        } catch (UnauthorizedAccessException) {
            throw new Rejected(new RecoveryCheckpointUnusable(StorageFailure.ReadOnly));
        } finally {
            foreach (var file in WithSidecars(candidate).Append(candidate + RollbackJournalSuffix)) File.Delete(file);
        }
    }

    /// What restoring `checkpoint` needs: its journal, the identity of its
    /// Spaces' recovery copies and the Spaces that still have one, and, when
    /// it names a Space without one, its core part leaving that Space out.
    /// Only a checkpoint this build could have written whose every part
    /// decodes, with at least one Space, is restorable.
    private static (NativeSyncJournal Journal, Guid? Recovery, IReadOnlyList<Guid> Spaces, byte[]? Core) Restorable(string directory,
        string checkpoint) {
        try {
            if (ReadValidated(checkpoint) is { } read) {
                var (parts, version) = read;
                if (version == SharedSpacesVersion) {
                    if (Decode(directory, parts, version, recovery: null).Session is { Session: not null, Journal: { } shared })
                        return (shared, null, [], null);
                } else if (parts.TryGetValue(StoragePart.Recovery.Name, out var identity) && identity.Length == 16
                    && parts.TryGetValue(StoragePart.Core.Name, out var core)) {
                    var recovery = new Guid(identity);
                    var references = StoredSession.References(core);
                    var kept = references.Where(reference => SpaceStore.HasRecoveryCopy(directory, reference.SpaceId, recovery))
                        .Select(reference => reference.SpaceId).ToArray();
                    byte[]? restoredCore = kept.Length == references.Count ? null : Without(core, kept);
                    if (restoredCore is not null) parts[StoragePart.Core.Name] = restoredCore;
                    if (kept.Length > 0 && Decode(directory, parts, version, recovery).Session is { Session: not null, Journal: { } journal })
                        return (journal, recovery, kept, restoredCore);
                }
            }
        } catch (Rejected) {
            // A checkpoint no build could have written is as unusable as a damaged one.
        }
        throw new Rejected(new RecoveryCheckpointUnusable(StorageFailure.Damaged));
    }

    /// `core` naming only the Spaces `kept` holds.
    private static byte[] Without(byte[] core, IReadOnlyCollection<Guid> kept) {
        var document = JsonNode.Parse(core, documentOptions: JsonDepth.Session.Options)!.AsObject();
        var references = document[StoredSessionCodec.Key.Spaces]!.AsArray();
        document[StoredSessionCodec.Key.Spaces] = new JsonArray([.. references
            .Where(reference => kept.Contains(SpaceStore.Referenced(reference).SpaceId)).Select(reference => reference!.DeepClone())]);
        return System.Text.Encoding.UTF8.GetBytes(document.ToJsonString());
    }

    #endregion

    #region Actions - Lifetime

    /// Saves any revision still pending, then closes the file.
    public void Dispose() {
        lock (queue) {
            if (stopping) return;
            stopping = true;
            Monitor.Pulse(queue);
        }
        worker.Join();
        Announce(WriteBehindBatch());
        lock (writing) {
            closed = true;
            connection.Dispose();
            foreach (var store in openSpaces.Values) store.Dispose();
            openSpaces.Clear();
        }
    }

    #endregion
}
