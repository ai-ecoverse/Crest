using System.Text;
using System.Text.Json.Nodes;

using CrestCore.Application;
using CrestCore.Contracts;

using Xunit;

namespace CrestCore.Tests;

/// The Space of the account the device's management enrolled: it stays on the
/// device, in its own file, and apart from every other Space.
public sealed partial class BrowserContractsTests {
    private const string WorkAddress = "https://intranet.work.example/";

    [Fact]
    public void TheManagedSpaceKeepsWhatItBrowsesInItsOwnFileAndApartFromEveryOtherSpace() {
        using var directory = new StorageDirectory();
        var (document, first, _) = SessionOfTwoSpaceFiles();
        var work = Guid.NewGuid();
        using (var app = new CrestApp(new AppConfiguration(directory.Path, DevicePlatform.Desktop))) {
            var answered = app.Send(Adoption(document));
            var (workspace, opened) = TestWorkspaces.OpenStored(app);
            app.StoredSync!.Flush();
            _ = DrainLaunch(app, [.. answered, .. opened]);

            app.Send(new CreateManagedSpace(workspace, work));
            Assert.IsType<ManagedSpaceExists>(Assert.Throws<Rejected>(() => app.Send(new CreateManagedSpace(workspace, Guid.NewGuid()))).Rejection);
            var space = app.Workspace(workspace).Current.KnownSpace(work);
            Assert.Equal(("Work", true, false), (space.Settings.Name, space.IsManaged, space.Settings.CredentialPreferences.IsEnabled));
            var window = Guid.NewGuid();
            app.Send(new OpenWindow(window, workspace, Saved: false, null, null, [], RestoresTabs: true));
            var tab = Guid.NewGuid();
            app.Send(new OpenTab(workspace, window, work, tab, new TabContent(WorkAddress, null, "Intranet"), TabPlacement.Current, null, false));

            // Nothing moves into the work Space or out of it, and it joins no group.
            Assert.IsType<ManagedSpaceKeepsApart>(Assert.Throws<Rejected>(() =>
                app.Send(new MoveTabToSpace(workspace, window, work, tab, first, null, null, null))).Rejection);
            var personal = app.Workspace(workspace).Current.KnownSpace(first).Tabs[0].Id;
            Assert.IsType<ManagedSpaceKeepsApart>(Assert.Throws<Rejected>(() =>
                app.Send(new MoveTabToSpace(workspace, window, first, personal, work, null, null, null))).Rejection);
            Assert.IsType<ManagedSpaceKeepsApart>(Assert.Throws<Rejected>(() =>
                app.Send(new JoinSpace(workspace, work, first))).Rejection);
            Assert.IsType<ManagedSpaceKeepsApart>(Assert.Throws<Rejected>(() =>
                app.Send(new JoinSpace(workspace, first, work))).Rejection);

            // An edit of another Space stages, and the journal never learns of the work Space.
            app.Send(Renaming(workspace, document, "Staged"));
            app.StoredSync!.Flush();
            var journal = Encoding.UTF8.GetString(app.StoredSync.Snapshot.Read());
            Assert.Contains("Staged", journal, StringComparison.Ordinal);
            Assert.DoesNotContain(work.ToString("D"), journal, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(WorkAddress, journal, StringComparison.Ordinal);
        }

        // Of every file the core keeps, only the work Space's own holds what it browsed.
        var workDirectory = SpaceStore.DirectoryFor(directory.Path, work);
        var holding = Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories)
            .Where(file => File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.UTF8.GetBytes(WorkAddress)) >= 0).ToArray();
        Assert.NotEmpty(holding);
        Assert.All(holding, file => Assert.StartsWith(workDirectory + Path.DirectorySeparatorChar, file, StringComparison.Ordinal));
        using var relaunched = new CrestApp(new AppConfiguration(directory.Path, DevicePlatform.Desktop));
        Assert.True(StoredSession(relaunched).Current.KnownSpace(work).IsManaged);
    }

    [Fact]
    public void SharedRecordsNeverHoldTheManagedSpaceAndLeaveItWhereTheDeviceKeepsIt() {
        var (personal, work, other) = (Fixed(3_000), Fixed(3_001), Fixed(3_002));
        var managed = SpaceOf(work, Fixed(3_091), "Work", tabs: [TabOf(Fixed(3_011), url: WorkAddress)]);
        managed["managed"] = true;
        var local = SessionOf(SpaceOf(personal, Fixed(3_090), "Personal", tabs: [TabOf(Fixed(3_010))]), managed,
            SpaceOf(other, Fixed(3_092), "Other", tabs: [TabOf(Fixed(3_012))]));
        var journal = new JournalUnderTest(Fixed(3_099));
        journal.Stage(local, at: 300);

        Assert.Equal([personal, other], journal.Values(SyncRecordKind.Space).Select(value => StoredSessionCodec.Identity(value["id"])).Order());
        Assert.DoesNotContain(WorkAddress, Encoding.UTF8.GetString(journal.Journal.Read()), StringComparison.Ordinal);
        var materialized = journal.Materialize(local);
        Assert.Equal([personal, work, other], Ids(materialized["spaces"]));
        Assert.True(materialized["spaces"]![1]!["managed"]!.GetValue<bool>());
        Assert.Equal(WorkAddress, materialized["spaces"]![1]!["tabs"]![0]!["url"]!.GetValue<string>());
    }
}
