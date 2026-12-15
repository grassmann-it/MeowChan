using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class BooruWatcherVisitStoreTests
{
    private static readonly BooruWatcherVisitKey Watcher = new("e926", "fixture", "w-original");

    [Fact]
    public void ExistingVersionOneJournalRetainsWorkAndDistinguishesAnEmptyVisit()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore before = new(profile.Path, lease);
        WorkResource resource = before.CommitIntent(new()
        {
            Url = "https://stub.test/g/thread/42", OutputRoot = profile.Path, Generation = 1,
            Intent = WorkIntent.Watching, IsThread = true
        });
        ExecuteSql(profile.Path, "DROP TABLE booru_watcher_visit_posts; DROP TABLE booru_watcher_visits;");

        WorkStateStore after = new(profile.Path, lease);
        Assert.Equal(resource, Assert.Single(after.LoadResources()));
        BooruWatcherVisitBaseline first = after.ReadBooruWatcherVisit(Watcher, CancellationToken.None);
        Assert.False(first.HasVisited);
        Assert.Empty(first.PostIds);

        Record(after, lease, Watcher);
        BooruWatcherVisitBaseline established = after.ReadBooruWatcherVisit(Watcher, CancellationToken.None);
        Assert.True(established.HasVisited);
        Assert.Empty(established.PostIds);
    }

    [Fact]
    public void ExactScopedIdentitiesAccumulateAndSurviveReopening()
    {
        using TempDirectory profile = new();
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            WorkStateStore store = new(profile.Path, lease);
            Record(store, lease, Watcher, "opaque-A", "opaque-a", "0007");
            Record(store, lease, Watcher, "0007", "7");
            // A stale subset admitted later must not replace a more complete publication.
            Record(store, lease, Watcher, "opaque-A");
        }

        using ProfileLease reopened = ProfileLease.Acquire(profile.Path);
        WorkStateStore history = new(profile.Path, reopened);
        BooruWatcherVisitBaseline actual = history.ReadBooruWatcherVisit(Watcher, CancellationToken.None);
        Assert.True(actual.HasVisited);
        Assert.True(actual.PostIds.SetEquals(["opaque-A", "opaque-a", "0007", "7"]));
        Assert.False(history.ReadBooruWatcherVisit(Watcher with { InstanceId = "other" }, CancellationToken.None).HasVisited);
        Assert.False(history.ReadBooruWatcherVisit(Watcher with { SourceId = "gelbooru" }, CancellationToken.None).HasVisited);
        Assert.False(history.ReadBooruWatcherVisit(Watcher with { WatcherId = "w-replacement" }, CancellationToken.None).HasVisited);

        using TempDirectory otherProfile = new();
        using ProfileLease otherLease = ProfileLease.Acquire(otherProfile.Path);
        WorkStateStore otherHistory = new(otherProfile.Path, otherLease);
        Assert.False(otherHistory.ReadBooruWatcherVisit(Watcher, CancellationToken.None).HasVisited);
    }

    [Fact]
    public void PublicationRequiresAStillAdmittedWriterFromTheSameProfile()
    {
        using TempDirectory profile = new();
        using TempDirectory otherProfile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        using ProfileLease otherLease = ProfileLease.Acquire(otherProfile.Path);
        WorkStateStore store = new(profile.Path, lease);
        lease.Admission.CompleteStartup();
        using ProfileAdmissionToken foreign = otherLease.Admission.EnterStartupWriter();
        Assert.Throws<InvalidOperationException>(() => store.RecordBooruWatcherVisitAdmitted(Watcher, ["foreign"], foreign));
        using ProfileAdmissionToken released = lease.Admission.EnterOrdinaryWriter();
        released.Dispose();
        Assert.Throws<InvalidOperationException>(() => store.RecordBooruWatcherVisitAdmitted(Watcher, ["released"], released));
        Assert.False(store.ReadBooruWatcherVisit(Watcher, CancellationToken.None).HasVisited);
    }

    [Fact]
    public void AnInvalidPublicationRollsBackAndAnInvalidSavedRowDoesNotInventAFirstVisit()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore store = new(profile.Path, lease);
        Assert.Throws<InvalidDataException>(() => Record(store, lease, Watcher, "valid", "bad id"));
        Assert.False(store.ReadBooruWatcherVisit(Watcher, CancellationToken.None).HasVisited);
        Record(store, lease, Watcher, "original");
        Assert.Throws<InvalidDataException>(() => Record(store, lease, Watcher, "new", "bad id"));
        Assert.Equal("original", Assert.Single(store.ReadBooruWatcherVisit(Watcher, CancellationToken.None).PostIds));

        ExecuteSql(profile.Path, """
            INSERT INTO booru_watcher_visit_posts(source_id,instance_id,watcher_id,post_id)
            VALUES('e926','fixture','w-original',hex(zeroblob(600)));
            """);
        Assert.Throws<InvalidDataException>(() => store.ReadBooruWatcherVisit(Watcher, CancellationToken.None));
        ExecuteSql(profile.Path, "DELETE FROM booru_watcher_visit_posts WHERE length(post_id)>512;");
        Assert.Equal("original", Assert.Single(store.ReadBooruWatcherVisit(Watcher, CancellationToken.None).PostIds));
    }

    private static void Record(WorkStateStore store, ProfileLease lease, BooruWatcherVisitKey watcher, params string[] postIds)
    {
        using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
        store.RecordBooruWatcherVisitAdmitted(watcher, postIds, admission);
    }

    private static void ExecuteSql(string profile, string query)
    {
        using SqliteConnection database = new(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(profile, "work-state.sqlite"), Mode = SqliteOpenMode.ReadWrite, Pooling = false
        }.ToString());
        database.Open();
        using SqliteCommand command = database.CreateCommand();
        command.CommandText = query;
        command.ExecuteNonQuery();
    }
}
