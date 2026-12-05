using System.Text.Json;
using MeowChan.Persistence;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

// An owner check of a media admission or media commit reads generation and intent in place. The final snapshot text
// of a finished thread is not copied and parsed once per medium. Damaged or unexpected rows keep the strict full read.
public sealed class WorkOwnerReadTests
{
    private const string Url = "https://stub.test/g/thread/123";

    [Fact]
    public void MediaCommitsAndOwnerChecksDoNotMaterializeTheFinalSnapshot()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        work.CommitIntent(Watch(profile.Path, 1));
        MediaWork media = Media(profile.Path, "a");
        Assert.True(work.CommitMedia(media));
        // A finished thread: its row now carries a large final snapshot text.
        Assert.NotNull(work.CommitEnd(Url, 1, ThreadSourceStateValue.NotFound, DateTimeOffset.UtcNow,
            JsonSerializer.Serialize(new string('x', 300_000))));

        long parses = work.PayloadParses, facts = work.OwnerFactReads;
        WorkStateAccess access = WorkStateAccess.For(work);
        Assert.Equal((WorkOwner?)new WorkOwner(1, WorkIntent.Watching), access.FindOwner(Url));
        Assert.True(work.CommitMedia(media with { Attempts = 1 }));
        Assert.True(((IConditionalWorkStateStore)work).TryCommitMedia(media with { Attempts = 2 }, media with { Attempts = 1 }));

        Assert.Equal(3, work.OwnerFactReads - facts);
        // Only the expected media row of the conditional write was parsed; the watch row never was.
        Assert.Equal(1, work.PayloadParses - parses);
        Assert.Equal(2, Assert.Single(work.LoadMedia(Url, 1)).Attempts);
        // The durable row itself is untouched by the narrow read.
        Assert.Equal(300_002, Assert.Single(work.LoadResources()).FinalSnapshotJson!.Length);
    }

    [Fact]
    public void OwnerFactsKeepTheGenerationAndSuppressionRules()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        WorkStateAccess access = WorkStateAccess.For(work);
        Assert.Null(access.FindOwner(Url));
        Assert.False(work.CommitMedia(Media(profile.Path, "a")));

        work.CommitIntent(Watch(profile.Path, 2));
        Assert.Equal((WorkOwner?)new WorkOwner(2, WorkIntent.Watching), access.FindOwner(Url));
        // A row of generation 1 cannot be written under the generation 2 owner.
        Assert.False(work.CommitMedia(Media(profile.Path, "a")));
        Assert.True(work.CommitMedia(Media(profile.Path, "a") with { Generation = 2 }));

        work.CommitIntent(Watch(profile.Path, 3) with { Intent = WorkIntent.Suppressed });
        Assert.Equal((WorkOwner?)new WorkOwner(3, WorkIntent.Suppressed), access.FindOwner(Url));
        Assert.False(work.CommitMedia(Media(profile.Path, "a") with { Generation = 3 }));
        Assert.False(((IConditionalWorkStateStore)work).TryCommitMedia(Media(profile.Path, "b") with { Generation = 3 }, null));
    }

    [Theory]
    [InlineData("json")]
    [InlineData("intent")]
    [InlineData("key")]
    [InlineData("root")]
    [InlineData("generation")]
    [InlineData("required")]
    public void DamagedOrUnexpectedOwnerRowsStillFailTheStrictRead(string corruption)
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        WorkResource watch = work.CommitIntent(Watch(profile.Path, 1));
        string payload = corruption switch
        {
            "json" => "{\"url\":",
            "intent" => Serialize(watch with { Intent = (WorkIntent)99 }),
            "key" => Serialize(watch with { Url = "https://stub.test/g/thread/999" }),
            "root" => Serialize(watch with { OutputRoot = "relative" }),
            "generation" => Serialize(watch with { Generation = 0 }),
            _ => "{\"url\":" + JsonSerializer.Serialize(Url) + ",\"outputRoot\":" + JsonSerializer.Serialize(profile.Path)
                + ",\"generation\":1,\"intent\":0}"
        };
        SetPayload(profile.Path, payload);

        long facts = work.OwnerFactReads;
        Assert.ThrowsAny<Exception>(() => WorkStateAccess.For(work).FindOwner(Url));
        Assert.ThrowsAny<Exception>(() => work.CommitMedia(Media(profile.Path, "a")));
        Assert.Equal(0, work.OwnerFactReads - facts);
        Assert.Empty(work.LoadMedia(Url, 1));
    }

    [Fact]
    public void RowWithOtherPropertyCasingIsAnsweredByTheFullRead()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore work = new(profile.Path, lease);
        WorkResource watch = work.CommitIntent(Watch(profile.Path, 1));
        // The reader accepts any property casing; the in-place read only knows the written one and steps aside.
        SetPayload(profile.Path, JsonSerializer.Serialize(watch));

        long facts = work.OwnerFactReads;
        Assert.Equal((WorkOwner?)new WorkOwner(1, WorkIntent.Watching), WorkStateAccess.For(work).FindOwner(Url));
        Assert.True(work.CommitMedia(Media(profile.Path, "a")));
        Assert.Equal(0, work.OwnerFactReads - facts);
    }

    private static WorkResource Watch(string root, long generation) => new()
    { Url = Url, OutputRoot = root, Generation = generation, Intent = WorkIntent.Watching, IsThread = true };

    private static MediaWork Media(string root, string id) => new()
    {
        ResourceUrl = Url, Generation = 1, MediaIdentifier = id, DestinationPath = Path.Combine(root, "media", id + ".png"),
        DownloadUrl = $"https://stub.test/{id}.png", Status = MediaWorkStatus.Waiting
    };

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static void SetPayload(string directory, string payload)
    {
        using SqliteConnection db = new(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(directory, "work-state.sqlite"), Pooling = false }.ToString());
        db.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "UPDATE work_resources SET payload=$payload WHERE url=$url";
        command.Parameters.AddWithValue("$payload", payload);
        command.Parameters.AddWithValue("$url", Url);
        Assert.Equal(1, command.ExecuteNonQuery());
    }
}
