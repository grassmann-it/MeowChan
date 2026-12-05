using MeowChan.Persistence;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan.Tests;

public sealed class WorkMediaDerivationCacheTests
{
    private const string Url = "https://stub.test/g/thread/123";
    private static readonly ResourceId Resource = new("stub", "g", "123");
    private static readonly MediaProviderMetadata Provider = new("media", "original", "https://stub.test/image.bin", null, 3, null, null)
    {
        ExpectedSha1 = Convert.ToBase64String(new byte[20]),
        ProviderSizeHint = new("3", "bytes", MediaSizePrecision.Rounded)
    };

    [Fact]
    public void StatusWritesAndFreshRowReadsReuseOnlyDerivations()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore store = Open(profile.Path, lease);
        MediaWork current = Work(profile.Path);
        Assert.True(store.CommitMedia(current));
        long first = store.MediaKeyDerivations;
        Assert.Equal(2L * current.AttachmentReferences.Count, first);

        long parses = store.PayloadParses;
        for (int i = 1; i <= 8; i++)
        {
            MediaWork next = current with { Status = MediaWorkStatus.Waiting, Attempts = i, Failure = "retry" };
            Assert.True(((IConditionalWorkStateStore)store).TryCommitMedia(next, current));
            current = Assert.Single(store.LoadMedia(Url, 1));
            Assert.Equal(i, current.Attempts);
            Assert.Equal("retry", current.Failure);
        }
        Assert.True(store.PayloadParses > parses); // not the startup full-payload cache
        Assert.Equal(first, store.MediaKeyDerivations);
        Assert.Throws<InvalidDataException>(() => store.CommitMedia(current with { Attempts = -1 }));
        Assert.Throws<InvalidDataException>(() => store.CommitMedia(current with { CommittedAssetId = "invalid" }));
        Assert.Equal(first, store.MediaKeyDerivations);

        MediaProviderMetadata changedProvider = Provider with { OriginalFileName = "new.bin" };
        MediaWork changed = current with
        {
            OriginalFileName = changedProvider.OriginalFileName,
            AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(Resource, changedProvider),
            AttachmentReferences = References(3, 0, changedProvider)
        };
        Assert.True(store.CommitMedia(changed));
        Assert.Equal(2 * first, store.MediaKeyDerivations);
        Assert.Equal(changed, Assert.Single(store.LoadMedia(Url, 1)));
        Assert.Equal(2 * first, store.MediaKeyDerivations);
    }

    [Fact]
    public void WarmCacheRejectsDifferentEvidenceWithIdenticalClaimedKeys()
    {
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        WorkStateStore store = Open(profile.Path, lease);
        MediaWork valid = Work(profile.Path);
        Assert.True(store.CommitMedia(valid));
        AttachmentRevisionReference[] changed = valid.AttachmentReferences.ToArray();
        changed[1] = changed[1] with { Resource = changed[1].Resource with { Thread = "124" } };
        AttachmentRevisionReference[] changedKey = valid.AttachmentReferences.ToArray();
        changedKey[1] = changedKey[1] with { RevisionKey = changedKey[1].RevisionKey.ToUpperInvariant() };

        foreach (MediaWork invalid in new[]
        {
            valid with { OriginalFileName = "" }, // null and empty are different canonical inputs
            valid with { ExpectedMd5 = "historic raw MD5 text" },
            valid with { ExpectedSha1 = valid.ExpectedSha1 + " " }, // same bytes, different evidence text
            valid with { ProviderSizeHint = valid.ProviderSizeHint! with { RawValue = "3.0" } },
            valid with { ProviderSizeHint = valid.ProviderSizeHint! with { Precision = MediaSizePrecision.Truncated } },
            valid with { AcquisitionRevisionKey = null },
            valid with { AttachmentReferences = changed },
            valid with { AttachmentReferences = changedKey }
        })
        {
            Assert.Throws<InvalidDataException>(() => store.CommitMedia(invalid));
            Assert.Throws<InvalidDataException>(() => store.CommitMedia(invalid));
        }

        using (SqliteConnection db = new(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(profile.Path, "work-state.sqlite"), Pooling = false
        }.ToString()))
        {
            db.Open();
            using SqliteCommand command = db.CreateCommand();
            command.CommandText = "UPDATE work_media SET payload = json_set(payload, '$.providerSizeHint.rawValue', '3.0')";
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        Assert.Throws<InvalidDataException>(() => store.LoadMedia(Url, 1));
        Assert.Throws<InvalidDataException>(() => store.LoadMedia(Url, 1));
    }

    [Fact]
    public void ReferenceBudgetEvictsAnEntryEvenWhenThereAreOnlyTwoIdentities()
    {
        WorkMediaDerivationCache cache = new();
        int count = WorkMediaDerivationCache.ReferenceLimit / 2 + 1;
        MediaAttachmentReferences first = References(count, 0);
        MediaAttachmentReferences second = References(count, count);
        string key = MediaRevisionKeys.CreateAcquisitionKey(Resource, Provider);
        WorkMediaDerivationCache.Validate(Provider, key, first, cache);
        WorkMediaDerivationCache.Validate(Provider, key, first, cache);
        Assert.Equal(2L * count, cache.SuccessfulDerivations);
        WorkMediaDerivationCache.Validate(Provider, key, second, cache);
        Assert.Equal(4L * count, cache.SuccessfulDerivations);
        WorkMediaDerivationCache.Validate(Provider, key, first, cache);
        Assert.Equal(6L * count, cache.SuccessfulDerivations);
    }

    private static WorkStateStore Open(string root, ProfileLease lease)
    {
        WorkStateStore store = new(root, lease);
        store.CommitIntent(new WorkResource { Url = Url, OutputRoot = root, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        return store;
    }

    private static MediaWork Work(string root) => new()
    {
        ResourceUrl = Url, Generation = 1, MediaIdentifier = Provider.MediaId, Variant = Provider.Variant,
        DestinationPath = Path.Combine(root, "image.bin"), DownloadUrl = Provider.Url, ExpectedSize = Provider.ExpectedSize,
        ExpectedSha1 = Provider.ExpectedSha1, ProviderSizeHint = Provider.ProviderSizeHint,
        AttachmentReferences = References(3, 0), AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(Resource, Provider)
    };

    private static MediaAttachmentReferences References(int count, int start, MediaProviderMetadata? provider = null) => MediaAttachmentReferences.CopyOf(
        Enumerable.Range(start, count).Select(position => new AttachmentRevisionReference(Resource, "123", position,
            MediaRevisionKeys.CreateAttachmentKey(Resource, "123", position, provider ?? Provider))));
}
