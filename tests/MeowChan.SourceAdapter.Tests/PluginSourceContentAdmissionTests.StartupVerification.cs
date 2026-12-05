using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.SourceAdapter.Tests;

public sealed partial class PluginSourceContentAdmissionTests
{
    [Fact]
    public async Task ExpiredReceiptRenewsFromLocalBytesOnTheFirstWatchPassBeforeMetadataReturns()
    {
        ReadGate initial = new("same"), afterRestart = new("same") { NotModified = true };
        await using Fixture fixture = await Fixture.OpenAsync(true, initial, afterRestart);
        await fixture.Content.Rules.SaveAsync([]);
        fixture.ServeMedia = true;
        ManualClock clock = new();
        SessionStore session = new(fixture.Lease.ProfileDirectory, fixture.Lease);
        WorkStateStore store = new(fixture.Lease.ProfileDirectory, fixture.Lease);
        var original = fixture.NewRegistry(session: session, workStore: store, clock: clock);
        await original.RestoreAsync().WaitAsync(Deadline);
        BaseThread thread = await AddAsync(original);
        using (Completion settled = new(thread))
        {
            initial.Release.TrySetResult();
            await settled.Task.WaitAsync(Deadline);
        }
        await Assert.Single(fixture.Queues).WaitForIdleAsync().WaitAsync(Deadline);
        long generation = Assert.Single(store.LoadResources()).Generation;
        MediaWork before = Assert.Single(store.LoadMedia(Url, generation));
        object? oldReceipt = Property(before, "VerificationReceipt");
        Assert.NotNull(oldReceipt);
        await original.StopAsync().WaitAsync(Deadline);

        clock.Advance(TimeSpan.FromHours(72));
        WorkStateStore reopened = new(fixture.Lease.ProfileDirectory, fixture.Lease);
        using IDisposable run = BeginDiagnostics("expired-receipt-on-restart");
        var restored = fixture.NewRegistry(session: session, workStore: reopened, clock: clock);
        DownloadQueue queue = fixture.Queues[1];
        await restored.RestoreAsync().WaitAsync(Deadline);
        await afterRestart.Entered.Task.WaitAsync(Deadline);
        var renewed = await WaitForMediaAsync(queue, reopened, generation, rows =>
            Property(Assert.Single(rows), "VerificationReceipt") is { } receipt && !Equals(receipt, oldReceipt));
        await queue.WaitForIdleAsync().WaitAsync(Deadline);

        MediaWork after = Assert.Single(renewed);
        Assert.Equal(MediaWorkStatus.Succeeded, after.Status);
        Assert.Equal(before.CommittedAssetId, after.CommittedAssetId);
        Assert.Equal(clock.GetUtcNow(), Assert.IsType<DateTimeOffset>(Property(Property(after, "VerificationReceipt")!, "VerifiedAt")));
        Assert.Equal(1, fixture.HttpRequests);
        Assert.False(afterRestart.Release.Task.IsCompleted);
        Assert.Single(DiagnosticEvents(run).Where(item => Equals(Property(item, "Phase"), "media.file.hash")));
        afterRestart.Release.TrySetResult(); // Unblock the held metadata read before disposal.
    }
}
