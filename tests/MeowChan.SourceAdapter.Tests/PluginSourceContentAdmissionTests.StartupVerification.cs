using System.Reflection;
using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.SourceAdapter.Tests;

public sealed partial class PluginSourceContentAdmissionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupVerifiesLocalBytesBeforeMetadataReturnsWhenReceiptIsMissingOrExpired(bool removeReceipt)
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
        Assert.Equal(MediaWorkStatus.Succeeded, before.Status);
        Assert.NotNull(before.CommittedAssetId);
        string path = before.DestinationPath;
        bool hasNativeProof = CanProveReceipt(before);
        before = SeedMeasuredReceipt(store, before, clock.GetUtcNow(),
            OperatingSystem.IsLinux() ? clock.GetUtcNow().AddHours(24) : null);
        object? oldReceipt = Property(before, "VerificationReceipt");
        Assert.Equal(hasNativeProof, oldReceipt != null);
        await original.StopAsync().WaitAsync(Deadline);
        if (removeReceipt)
        {
            typeof(MediaWork).GetProperty("VerificationReceipt", Hidden)!.SetValue(before, null);
            Assert.True(store.CommitMedia(before));
            Assert.Null(Property(Assert.Single(store.LoadMedia(Url, generation)), "VerificationReceipt"));
        }

        clock.Advance(TimeSpan.FromHours(72));
        WorkStateStore reopened = new(fixture.Lease.ProfileDirectory, fixture.Lease);
        Assert.Equal(removeReceipt ? null : oldReceipt,
            Property(Assert.Single(reopened.LoadMedia(Url, generation)), "VerificationReceipt"));
        using IDisposable run = BeginDiagnostics("expired-receipt-on-restart");
        var restored = fixture.NewRegistry(session: session, workStore: reopened, clock: clock);
        DownloadQueue queue = fixture.Queues[1];
        await restored.RestoreAsync().WaitAsync(Deadline);
        await afterRestart.Entered.Task.WaitAsync(Deadline);
        if (OperatingSystem.IsLinux() && hasNativeProof && removeReceipt)
        {
            var bootstrapped = await WaitForMediaAsync(reopened, generation, rows =>
                Property(Assert.Single(rows), "VerificationReceipt") is { } receipt && Property(receipt, "ProvisionalUntil") != null);
            object provisional = Property(Assert.Single(bootstrapped), "VerificationReceipt")!;
            DateTimeOffset due = Assert.IsType<DateTimeOffset>(Property(provisional, "ProvisionalUntil"));
            Assert.DoesNotContain(DiagnosticEvents(run), item => Equals(Property(item, "Phase"), "media.file.hash"));
            clock.Advance(due - clock.GetUtcNow());
            WakeStorageLane(queue);
        }
        await WaitForHashesAsync(queue, run, 1);
        if (hasNativeProof)
            await WaitForMediaAsync(reopened, generation, rows =>
                Property(Assert.Single(rows), "VerificationReceipt") is { } current
                && Property(current, "ProvisionalUntil") == null && !Equals(current, oldReceipt));

        MediaWork after = Assert.Single(reopened.LoadMedia(Url, generation));
        Assert.Equal(MediaWorkStatus.Succeeded, after.Status);
        Assert.Equal(before.CommittedAssetId, after.CommittedAssetId);
        Assert.Equal(MeowChan.Tests.ChanImageFixture.Png, await File.ReadAllBytesAsync(path));
        object? receipt = Property(after, "VerificationReceipt");
        if (hasNativeProof)
        {
            Assert.NotNull(receipt);
            Assert.NotEqual(oldReceipt, receipt);
            Assert.Equal(clock.GetUtcNow(), Assert.IsType<DateTimeOffset>(Property(receipt, "VerifiedAt")));
        }
        else Assert.Null(receipt);
        Assert.Equal(1, fixture.HttpRequests);
        Assert.False(afterRestart.Release.Task.IsCompleted);
        Assert.Single(DiagnosticEvents(run).Where(item => Equals(Property(item, "Phase"), "media.file.hash")));
        afterRestart.Release.TrySetResult(); // Unblock the held metadata read before disposal.
    }

    private static bool HasNativeFileVersions(string original)
    {
        // Probe support independently of the receipt created by the queue. Windows alone does not imply USN support.
        object? file = ReadReceiptFile(original);
        object? manifest = ReadReceiptFile(Path.Combine(Path.GetDirectoryName(original)!, ".meowchan-manifest.json"));
        return file != null && manifest != null
            && Equals(Property(file, "ChangeJournal"), Property(manifest, "ChangeJournal"))
            && Equals(Property(file, "Device"), Property(manifest, "Device"));
    }

    private static object? ReadReceiptFile(string path) =>
        typeof(MediaStore).Assembly.GetType("MeowChan.Storage.MediaReceiptFile", throwOnError: true)!
            .GetMethod("Read", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [path]);

}
