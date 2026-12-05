using System.Text.Json;
using MeowChan.Downloader;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class StartupJournalRestoreOptimizationTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static string ThreadUrl(int id) => $"https://stub.test/g/thread/{id}";

    [Fact]
    public void PruneSupersededMediaFastPathSkipsFinalSnapshotDeserializationWhenNothingIsSuperseded()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        string url = ThreadUrl(101);
        work.CommitIntent(new WorkResource
        {
            Url = url,
            OutputRoot = profile.Path,
            Generation = 1,
            Intent = WorkIntent.Watching,
            IsThread = true
        });
        Assert.True(work.CommitMedia(new MediaWork
        {
            ResourceUrl = url,
            Generation = 1,
            MediaIdentifier = "a",
            DestinationPath = Path.Combine(profile.Path, "a.png"),
            TargetVolume = "vol-1",
            DownloadUrl = "https://stub.test/a.png",
            Status = MediaWorkStatus.Succeeded
        }));
        Assert.NotNull(work.CommitEnd(url, 1, ThreadSourceStateValue.Archived, DateTimeOffset.UtcNow,
            JsonSerializer.Serialize(new string('s', 250_000))));

        long parsesBefore = work.PayloadParses;
        long factsBefore = work.OwnerFactReads;

        WorkJournalPrune prune = work.PruneSupersededMedia(admission: null);

        Assert.Equal(new WorkJournalPrune(0, null), prune);
        Assert.Equal(0, work.PayloadParses - parsesBefore);
        Assert.Equal(1, work.OwnerFactReads - factsBefore);
        Assert.Empty(Directory.EnumerateFiles(profile.Path, "work-state.before-prune*"));
    }

    [Fact]
    public async Task CleanStandaloneStartupLoadsEachThreadsMediaRowsOnceWithoutRedundantRebind()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        int[] threadIds = [201, 202, 203];
        foreach (int id in threadIds)
        {
            string url = ThreadUrl(id);
            work.CommitIntent(new WorkResource
            {
                Url = url,
                OutputRoot = profile.Path,
                Generation = 1,
                Intent = WorkIntent.Watching,
                IsThread = true
            });
            for (int media = 0; media < 3; media++)
            {
                Assert.True(work.CommitMedia(new MediaWork
                {
                    ResourceUrl = url,
                    Generation = 1,
                    MediaIdentifier = $"{id}-{media}",
                    DestinationPath = Path.Combine(profile.Path, $"{id}-{media}.png"),
                    TargetVolume = "vol-1",
                    DownloadUrl = $"https://stub.test/{id}-{media}.png",
                    Status = MediaWorkStatus.Succeeded
                }));
            }
        }

        using StubImageBoard provider = new();
        await using DownloadQueue queue = new(1, 1024 * 1024);
        await queue.SetPausedAsync(true);
        await using Registry registry = new([provider], queue, profile.Path, TimeSpan.FromHours(1), 3600,
            workStore: work, persistSession: true);

        WorkStoreQueryCounts before = work.QueryCounts;
        await registry.StartAsync(lease).WaitAsync(Deadline);
        WorkStoreQueryCounts after = work.QueryCounts;

        Assert.Equal(threadIds.Length, registry.Threads.Count);
        // Previously startup read work_media up to 4x per thread (cache build, BindWork, activation cache rebuild,
        // RevalidateProfileWork). A clean startup reads each thread's media rows once.
        Assert.Equal(threadIds.Length, after.MediaBatchReads - before.MediaBatchReads);
        Assert.All(registry.GetWorkSnapshots(), snapshot => Assert.Equal(3, snapshot.Media.Count));

        await registry.StopAsync().WaitAsync(Deadline);
    }

    [Fact]
    public async Task ExternalJournalWriteBetweenRestoreAndActivationTriggersFullReload()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        string url = ThreadUrl(301);
        work.CommitIntent(new WorkResource
        {
            Url = url,
            OutputRoot = profile.Path,
            Generation = 1,
            Intent = WorkIntent.Watching,
            IsThread = true
        });
        MediaWork initial = new()
        {
            ResourceUrl = url,
            Generation = 1,
            MediaIdentifier = "m1",
            DestinationPath = Path.Combine(profile.Path, "m1.png"),
            TargetVolume = "vol-1",
            DownloadUrl = "https://stub.test/m1.png",
            Status = MediaWorkStatus.Succeeded
        };
        Assert.True(work.CommitMedia(initial));

        using StubImageBoard provider = new();
        await using DownloadQueue queue = new(1, 1024 * 1024);
        await queue.SetPausedAsync(true);
        await using Registry registry = new([provider], queue, profile.Path, TimeSpan.FromHours(1), 3600,
            workStore: work, persistSession: true);

        registry.BeforeStandaloneStartupActivationForTests = () =>
        {
            MediaWork injected = initial with
            {
                MediaIdentifier = "m2",
                DestinationPath = Path.Combine(profile.Path, "m2.png"),
                DownloadUrl = "https://stub.test/m2.png"
            };
            using SqliteConnection external = new(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(profile.Path, "work-state.sqlite"),
                Pooling = false
            }.ToString());
            external.Open();
            using SqliteCommand insert = external.CreateCommand();
            insert.CommandText = "INSERT INTO work_media(resource_url,generation,media_id,variant,target,payload) VALUES($url,$gen,$id,$variant,$target,$payload)";
            insert.Parameters.AddWithValue("$url", injected.ResourceUrl);
            insert.Parameters.AddWithValue("$gen", injected.Generation);
            insert.Parameters.AddWithValue("$id", injected.MediaIdentifier);
            insert.Parameters.AddWithValue("$variant", injected.Variant);
            insert.Parameters.AddWithValue("$target", injected.DestinationPath);
            insert.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(injected, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            insert.ExecuteNonQuery();
            return Task.CompletedTask;
        };

        WorkStoreQueryCounts before = work.QueryCounts;
        await registry.StartAsync(lease).WaitAsync(Deadline);
        WorkStoreQueryCounts after = work.QueryCounts;

        // Activation detected the external PRAGMA data_version advance and reloaded both the work cache and queue.
        Assert.True(after.MediaBatchReads - before.MediaBatchReads >= 3);
        ThreadWorkSnapshot snapshot = Assert.Single(registry.GetWorkSnapshots());
        Assert.Equal(2, snapshot.Media.Count);
        Assert.Contains(snapshot.Media, row => row.MediaIdentifier == "m2");

        await registry.StopAsync().WaitAsync(Deadline);
    }
}
