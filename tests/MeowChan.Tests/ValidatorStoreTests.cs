using MeowChan.Archive;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

public sealed class ValidatorStoreTests
{
    [Fact]
    public async Task CachedValidatorsRequireTheSameCapturedSnapshotWatchAndRepresentation()
    {
        using TempDirectory profile = new();
        ResourceId id = new("4chan", "g", "123");
        const string url = "https://boards.4chan.org/g/thread/123";
        const string representation = "source-build-and-settings";
        DateTimeOffset captured = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        CapturedThreadSnapshot snapshot = new(id, url, "fixture", ThreadSourceState.Active, captured, profile.Path,
            [new("123", 0, PostFieldPresence.Html, Html: "first")]);
        WatchHttpValidators validators = new("\"first\"", captured.AddSeconds(-1));

        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(profile.Path, lease);
            await archive.CaptureAsync(snapshot);
            using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
            Assert.True(await archive.WriteWatchValidatorsAdmittedAsync(admission, id, url, 1, representation,
                captured, validators, CancellationToken.None));
        }

        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(profile.Path, lease);
            var (restored, baseline) = await archive.ReadWatchValidatorsAsync(id, url, 1, representation, CancellationToken.None);
            Assert.Equal(validators, restored);
            Assert.Equal(captured, baseline);
            Assert.Null((await archive.ReadWatchValidatorsAsync(id, url, 2, representation, CancellationToken.None)).Validators);
            Assert.Null((await archive.ReadWatchValidatorsAsync(id, url, 1, "changed-settings", CancellationToken.None)).Validators);
            Assert.Null((await archive.ReadWatchValidatorsAsync(id, url + "/alias", 1, representation, CancellationToken.None)).Validators);

            await archive.SetCaptureEnabledAsync(id, false);
            Assert.Null((await archive.ReadWatchValidatorsAsync(id, url, 1, representation, CancellationToken.None)).Validators);

            await archive.SetCaptureEnabledAsync(id, true);
            await archive.CaptureAsync(snapshot with
            {
                CapturedAt = captured.AddSeconds(1),
                Posts = [snapshot.Posts[0] with { Html = "newer" }]
            });
            Assert.Null((await archive.ReadWatchValidatorsAsync(id, url, 1, representation, CancellationToken.None)).Validators);
            using ProfileAdmissionToken admission = lease.Admission.EnterStoreWriter();
            Assert.False(await archive.WriteWatchValidatorsAdmittedAsync(admission, id, url, 1, representation,
                captured, validators, CancellationToken.None));
        }
    }
}
