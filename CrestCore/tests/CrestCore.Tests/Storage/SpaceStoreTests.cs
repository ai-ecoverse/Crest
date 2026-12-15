using System.Text;
using System.Text.Json.Nodes;

using CrestCore.Application;
using CrestCore.Contracts;

using Xunit;

namespace CrestCore.Tests;

/// Each Space's own file: what it keeps, what a crash before the session
/// file's commit leaves, removal, and recovery.
public sealed partial class BrowserContractsTests {
    private const string SecondSpaceAddress = "https://only-in-the-second-space.example/";

    /// The saved session with a second Space whose one tab and one history
    /// entry name `SecondSpaceAddress`.
    private static (JsonObject Document, Guid First, Guid Second) SessionOfTwoSpaceFiles() {
        var document = SavedSession().Document["session"]!.AsObject();
        document.Remove("disposableSeedMarker");
        var first = document["spaces"]![0]!;
        var second = first.DeepClone().AsObject();
        var secondId = Guid.NewGuid();
        second["id"] = SwiftId(secondId);
        second["profile"]!["id"] = Guid.NewGuid().ToString().ToUpperInvariant();
        second["folders"] = new JsonArray();
        second.Remove("selectedTabID");
        var tab = first["tabs"]![0]!.DeepClone().AsObject();
        tab["id"] = SwiftId(Guid.NewGuid());
        foreach (var member in new[] { "folderID", "savedURL", "splitGroupID" }) tab.Remove(member);
        tab["placement"] = "current";
        tab["url"] = SecondSpaceAddress;
        second["tabs"] = new JsonArray(tab);
        second["history"] = new JsonArray(new JsonObject {
            ["id"] = Guid.NewGuid().ToString().ToUpperInvariant(),
            ["url"] = SecondSpaceAddress,
            ["title"] = "Second",
            ["firstVisitedAt"] = 800000000.0,
            ["lastVisitedAt"] = 800000000.0,
            ["visitCount"] = 1
        });
        document["spaces"]!.AsArray().Add(second);
        return (document, SpaceId(first), secondId);
    }

    private static string SpaceFile(StorageDirectory directory, Guid space) =>
        Path.Combine(SpaceStore.DirectoryFor(directory.Path, space), SpaceStore.FileName);

    /// Whether `file` or its WAL holds `text`.
    private static bool Holds(string file, string text) => new[] { file, file + "-wal" }.Where(File.Exists)
        .Any(path => File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0);

    /// The revisions of its record and of its history a Space's file holds.
    private static string Held(string spaceFile) {
        using var connection = SqliteConnection.Open(spaceFile, Sqlite.OpenReadOnly);
        var revisions = Enumerable.Range(1, (int)connection.NewestSpaceRevision()).ToArray();
        string Of(string part) => string.Join(",", revisions.Where(revision => connection.ReadSpacePart(part, revision) is not null));
        return $"record {Of("record")}; history {Of("history")}";
    }

    [Fact]
    public void EachSpaceKeepsItsTabsAndHistoryInAFileOfItsOwn() {
        using var directory = new StorageDirectory();
        var (document, first, second) = SessionOfTwoSpaceFiles();
        using (var app = new CrestApp(new AppConfiguration(directory.Path, DevicePlatform.Desktop))) {
            _ = DrainUntil(app, changes => changes.OfType<Saved>().Any(), app.Send(Adoption(document)));
            app.Send(Renaming(TestWorkspaces.OpenStored(app).Workspace, document, "Only the first record"));
        }

        // The edit wrote the first Space's record again, and neither its history nor the second Space.
        Assert.Equal([(first, new SpaceStore.Revisions(2, 1)), (second, new SpaceStore.Revisions(1, 1))],
            CrestCore.Application.StoredSession.References(RawPart(directory.File, "core")));
        Assert.Equal("record 2; history 1", Held(SpaceFile(directory, first)));
        Assert.Equal("Only the first record",
            StoredCore(StoredParts(directory.File))["spaces"]![0]!["tabs"]![0]!["customTitle"]!.GetValue<string>());
        // The session file and the first Space's file hold nothing of the second Space's browsing.
        Assert.True(Holds(SpaceFile(directory, second), SecondSpaceAddress));
        Assert.False(Holds(SpaceFile(directory, first), SecondSpaceAddress));
        Assert.DoesNotContain(SecondSpaceAddress, Encoding.UTF8.GetString(RawPart(directory.File, "core")), StringComparison.Ordinal);
    }

    [Fact]
    public void ASaveTheSessionFileNeverCommittedLeavesTheSessionAsItWas() {
        using var directory = new StorageDirectory();
        var (document, first, _) = SessionOfTwoSpaceFiles();
        using var crashed = new StorageDirectory();
        using (var app = new CrestApp(new AppConfiguration(directory.Path, DevicePlatform.Desktop))) {
            _ = DrainUntil(app, changes => changes.OfType<Saved>().Any(), app.Send(Adoption(document)));
            var workspace = TestWorkspaces.OpenStored(app).Workspace;
            // The first Space's file takes the edit; the session file refuses it.
            RefuseWrites(directory.File, "core");
            app.Send(Renaming(workspace, document, "Never committed"));
            _ = DrainUntil(app, changes => changes.OfType<StorageFailed>().Any());
            Assert.Equal("record 1,2; history 1", Held(SpaceFile(directory, first)));
            // What a crash now leaves on disk.
            CopyDirectory(directory.Path, crashed.Path);
            AcceptWrites(Path.Combine(crashed.Path, SessionStorage.FileName));
        }

        using var relaunched = new CrestApp(new AppConfiguration(crashed.Path, DevicePlatform.Desktop));
        var tabs = StoredDocument(relaunched)["spaces"]![0]!["tabs"]!.AsArray();
        Assert.Equal("My reading", tabs[0]!["customTitle"]!.GetValue<string>());
        // The revision no commit named went when the file opened again.
        Assert.Equal("record 1; history 1", Held(SpaceFile(crashed, first)));
    }

    [Fact]
    public void ASpaceRemovedFromTheSessionTakesItsDirectoryWithIt() {
        using var directory = new StorageDirectory();
        var (document, _, second) = SessionOfTwoSpaceFiles();
        using var app = new CrestApp(new AppConfiguration(directory.Path, DevicePlatform.Desktop));
        _ = DrainUntil(app, changes => changes.OfType<Saved>().Any(), app.Send(Adoption(document)));
        var workspace = TestWorkspaces.OpenStored(app).Workspace;
        var profile = Guid.Parse(document["spaces"]![1]!["profile"]!["id"]!.GetValue<string>());
        Assert.True(Directory.Exists(SpaceStore.DirectoryFor(directory.Path, second)));

        var operation = Guid.NewGuid();
        app.Send(new BeginDeletingSpace(workspace, Guid.NewGuid(), second, operation));
        app.Send(new DeleteProfileData(Guid.NewGuid(), profile, Ephemeral: false));
        app.Send(new FinishDeletingSpace(workspace, Guid.NewGuid(), second, operation));

        Assert.False(Directory.Exists(SpaceStore.DirectoryFor(directory.Path, second)));
        Assert.Single(StoredCore(StoredParts(directory.File))["spaces"]!.AsArray());
    }

    [Fact]
    public void ARestoreBringsBackEachSpaceAsTheCheckpointKeptItAndLeavesOutOneRemovedSince() {
        using var directory = new StorageDirectory();
        var configuration = new AppConfiguration(directory.Path, DevicePlatform.Desktop);
        var (document, first, second) = SessionOfTwoSpaceFiles();
        document["spaces"]![1]!["tabs"]![0]!["customTitle"] = "Third";
        var third = document["spaces"]![1]!.DeepClone().AsObject();
        var thirdId = Guid.NewGuid();
        third["id"] = SwiftId(thirdId);
        third["profile"]!["id"] = Guid.NewGuid().ToString().ToUpperInvariant();
        third["tabs"]![0]!["id"] = SwiftId(Guid.NewGuid());
        third["history"]![0]!["id"] = Guid.NewGuid().ToString().ToUpperInvariant();
        document["spaces"]!.AsArray().Add(third);
        using (var app = new CrestApp(configuration)) {
            var answered = app.Send(Adoption(document));
            var (_, opened) = TestWorkspaces.OpenStored(app);
            app.StoredSync!.Flush();
            _ = DrainLaunch(app, [.. answered, .. opened]);
        }

        // The launch keeps the checkpoint; then the third Space goes and the first one's tab is renamed.
        using (var app = new CrestApp(configuration)) {
            var (workspace, opened) = TestWorkspaces.OpenStored(app);
            app.StoredSync!.Flush();
            var profile = Guid.Parse(third["profile"]!["id"]!.GetValue<string>());
            var operation = Guid.NewGuid();
            app.Send(new BeginDeletingSpace(workspace, Guid.NewGuid(), thirdId, operation));
            app.Send(new DeleteProfileData(Guid.NewGuid(), profile, Ephemeral: false));
            app.Send(new FinishDeletingSpace(workspace, Guid.NewGuid(), thirdId, operation));
            app.Send(Renaming(workspace, document, "After the checkpoint"));
        }
        File.WriteAllBytes(directory.File, "not a session"u8.ToArray());
        File.Delete(directory.File + "-wal");
        Assert.Equal((CoreStatus.Ok, (Rejection?)null), AppClient.Restore(configuration));

        using var restored = new CrestApp(configuration);
        var spaces = StoredDocument(restored)["spaces"]!.AsArray();
        Assert.Equal([first, second], spaces.Select(space => SpaceId(space!)));
        Assert.Equal("My reading", spaces[0]!["tabs"]![0]!["customTitle"]!.GetValue<string>());
        Assert.Equal(SecondSpaceAddress, spaces[1]!["tabs"]![0]!["url"]!.GetValue<string>());
        // Each Space's live file was preserved inside its own directory.
        Assert.Single(Directory.GetDirectories(SpaceStore.DirectoryFor(directory.Path, first), "Recovery-*"));
    }

    private static byte[] RawPart(string file, string part) {
        using var connection = SqliteConnection.Open(file, Sqlite.OpenReadOnly);
        return connection.Read(part)!;
    }

    private static void CopyDirectory(string source, string destination) {
        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(directory.Replace(source, destination, StringComparison.Ordinal));
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(source, destination, StringComparison.Ordinal), overwrite: true);
    }
}
