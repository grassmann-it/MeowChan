using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Linq.Expressions;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using MeowChan.Archive;
using MeowChan.Boards.Base;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Sources;
using MeowChan.PluginSdk;
using MeowChan.Rules;
using MeowChan.Storage;

namespace MeowChan.SourceAdapter.Tests;

[CollectionDefinition("PerformanceDiagnostics", DisableParallelization = true)]
public sealed class PerformanceDiagnosticsCollection { }

// Real Registry -> PluginSourceThread -> linked source lifetime -> Catalog.
// Only the worker result is synthetic. No copied admission or provider implementation.
// Reflection observes/calls existing internal seams; no new friend-assembly grant.
[Collection("PerformanceDiagnostics")]
public sealed partial class PluginSourceContentAdmissionTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static readonly ResourceId Id = new("4chan", "g", "123");
    private const string Url = "https://boards.4chan.org/g/thread/123";
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnchangedPluginThreadDoesNoDurableMediaWork(bool notModified)
    {
        ReadGate first = new("same", false, "777", "778");
        ReadGate second = new("same", false, "777", "778") { NotModified = notModified };
        ReadGate added = new("same", false, "777", "778", "779");
        ReadGate afterAddition = new("same", false, "777", "778", "779") { NotModified = notModified };
        await using Fixture f = await Fixture.OpenAsync(true, first, second, added, afterAddition);
        await f.Content.Rules.SaveAsync([]);
        f.ServeMedia = true;
        WorkStateStore store = new(f.Lease.ProfileDirectory, f.Lease);
        BaseThread thread = await AddAsync(f.NewRegistry(workStore: store));
        DownloadQueue queue = Assert.Single(f.Queues);
        using (Completion settled = new(thread))
        {
            first.Release.TrySetResult();
            await settled.Task.WaitAsync(Deadline);
        }
        await thread.StopMonitoringAsync().WaitAsync(Deadline);
        await queue.WaitForIdleAsync().WaitAsync(Deadline);
        long generation = Assert.Single(store.LoadResources()).Generation;
        typeof(DownloadQueue).GetProperty("CompletedMediaVerificationsPerMinute", Hidden)!.SetValue(queue, 600);
        // Manual checks use a stopped monitor. Exercise the receipt path with inactive verification enabled.
        typeof(DownloadQueue).GetProperty("CheckInactiveMediaOnlyOnChange", Hidden)!.SetValue(queue, false);
        AssertCompleted("777", "778");
        SeedCurrentReceipts();
        await AssertNoMediaWorkAsync(second, expectedReads: 2);
        await CheckAsync(added);
        AssertCompleted("777", "778", "779");
        SeedCurrentReceipts();
        await AssertNoMediaWorkAsync(afterAddition, expectedReads: 4);

        void SeedCurrentReceipts()
        {
            foreach (MediaWork row in store.LoadMedia(Url, generation))
                SeedMeasuredReceipt(store, row, DateTimeOffset.UtcNow);
        }

        void AssertCompleted(params string[] ids)
        {
            Assert.Null(thread.LastCheckFailure);
            var rows = store.LoadMedia(Url, generation);
            Assert.Equal(ids.Length, rows.Count);
            Assert.Equal(ids, rows.Select(row => row.MediaIdentifier).OrderBy(id => id).ToArray());
            Assert.All(rows, row => Assert.Equal(MediaWorkStatus.Succeeded, row.Status));
            Assert.Equal(ids.Length, f.HttpRequests);
        }

        async Task CheckAsync(ReadGate gate)
        {
            Task check = thread.checkThreadAsync(queue);
            await gate.Entered.Task.WaitAsync(Deadline);
            await queue.WaitForIdleAsync().WaitAsync(Deadline);
            gate.Release.TrySetResult();
            await check.WaitAsync(Deadline);
            await queue.WaitForIdleAsync().WaitAsync(Deadline);
            Assert.Null(thread.LastCheckFailure);
        }

        async Task AssertNoMediaWorkAsync(ReadGate gate, int expectedReads)
        {
            IReadOnlyList<MediaWork> before = store.LoadMedia(Url, generation);
            bool canProve = before.All(CanProveReceipt);
            int previousHttpRequests = f.HttpRequests;
            Type diagnostics = typeof(Registry).Assembly.GetType("MeowChan.Diagnostics.PerformanceDiagnostics", throwOnError: true)!;
            using IDisposable run = (IDisposable)diagnostics.GetMethod("BeginRun", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, ["unchanged-thread", "", "", 1024, true])!;
            await CheckAsync(gate);
            if (!canProve) await WaitForHashesAsync(queue, run, before.Count);
            Assert.Equal(expectedReads, f.Reads);
            Assert.Equal(previousHttpRequests, f.HttpRequests);
            object snapshot = Call(run, "Snapshot")!;
            Assert.Equal(0L, Property(snapshot, "Dropped"));
            var counts = ((IEnumerable)Property(snapshot, "Events")!).Cast<object>()
                .ToLookup(item => (string)Property(item, "Phase")!);
            int writes = counts["work.conditional"].Count(item => Equals(Property(item, "Outcome"), "begin"));
            int workers = counts["queue.worker"].Count(item => Equals(Property(item, "Outcome"), "begin"));
            int hashes = counts["media.file.hash"].Count();
            int manifests = counts["media.manifest.parse"].Count();
            int selections = counts["thread.media.select"].Count();
            output.WriteLine($"HTTP {(notModified ? 304 : 200)}: writes={writes}, hashes={hashes}, workers={workers}, manifests={manifests}, selections={selections}");
            if (canProve)
                Assert.Equal((0, 0, 0, 0, notModified ? 1 : 2), (writes, hashes, workers, manifests, selections));
            else
            {
                Assert.All(store.LoadMedia(Url, generation), row => Assert.Null(Property(row, "VerificationReceipt")));
                Assert.Equal((0, before.Count, before.Count, notModified ? 1 : 2), (writes, hashes, workers, selections));
                Assert.Equal(before.Count, manifests);
            }
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("missingExpired")]
    [InlineData("replaced")]
    [InlineData("equalBytesNewIdentity")]
    [InlineData("expired")]
    [InlineData("manifestRevision")]
    [InlineData("destinationPending")]
    [InlineData("destinationPendingWithCurrentReceipt")]
    public async Task UnchangedPluginThreadRechecksInvalidCompletionReceipts(string change)
    {
        ReadGate first = new("same"), second = new("same") { NotModified = true };
        ReadGate afterRepair = new("same") { NotModified = true };
        await using Fixture f = await Fixture.OpenAsync(true, first, second, afterRepair);
        await f.Content.Rules.SaveAsync([]);
        f.ServeMedia = true;
        ManualClock clock = new();
        WorkStateStore store = new(f.Lease.ProfileDirectory, f.Lease);
        BaseThread thread = await AddAsync(f.NewRegistry(workStore: store, clock: clock));
        DownloadQueue queue = Assert.Single(f.Queues);
        // This test drives a stopped watch manually to exercise the original receipt/repair path.
        typeof(DownloadQueue).GetProperty("CheckInactiveMediaOnlyOnChange", Hidden)!.SetValue(queue, false);
        using (Completion settled = new(thread))
        {
            first.Release.TrySetResult();
            await settled.Task.WaitAsync(Deadline);
        }
        await thread.StopMonitoringAsync().WaitAsync(Deadline);
        await queue.WaitForIdleAsync().WaitAsync(Deadline);
        long generation = Assert.Single(store.LoadResources()).Generation;
        MediaWork before = Assert.Single(store.LoadMedia(Url, generation));
        Assert.Equal(MediaWorkStatus.Succeeded, before.Status);
        string path = before.DestinationPath;
        Assert.Equal(MeowChan.Tests.ChanImageFixture.Png, await File.ReadAllBytesAsync(path));
        Assert.Equal(1, f.HttpRequests);

        before = SeedMeasuredReceipt(store, before, clock.GetUtcNow());
        bool canProve = CanProveReceipt(before);
        bool repairs = change is "missing" or "missingExpired" or "replaced";
        bool usesCurrentReceipt = canProve && change == "destinationPendingWithCurrentReceipt";
        if (change is "expired" or "missingExpired" or "destinationPending") clock.Advance(TimeSpan.FromHours(72));
        if (change is "missing" or "missingExpired") File.Delete(path);
        else if (change == "manifestRevision")
            await File.AppendAllTextAsync(Path.Combine(Path.GetDirectoryName(path)!, ".meowchan-manifest.json"), "\n");
        else if (change is "destinationPending" or "destinationPendingWithCurrentReceipt")
        {
            string otherDestination = path + ".other";
            File.Copy(path, otherDestination);
            thread.MarkMediaAsDownloaded(before.MediaIdentifier, otherDestination);
            thread.MarkMediaPending(before.MediaIdentifier, path);
            Assert.True(thread.IsMediaDownloaded(before.MediaIdentifier));
            Assert.False(IsExactDestinationDownloaded(thread, before));
        }
        else if (change != "expired")
        {
            string replacement = path + ".replacement";
            await File.WriteAllBytesAsync(replacement, change == "replaced" ? CorruptPng() : MeowChan.Tests.ChanImageFixture.Png);
            File.SetLastWriteTimeUtc(replacement, File.GetLastWriteTimeUtc(path));
            File.Move(replacement, path, overwrite: true);
        }
        clock.Advance(TimeSpan.FromTicks(1));
        if (change == "missingExpired")
        {
            // Hold the background rate gate closed. Repair should still run at the current clock time.
            typeof(DownloadQueue).GetField("_lastCompletedMediaVerification", Hidden)!.SetValue(queue, clock.GetTimestamp());
        }
        object? beforeReceipt = Property(before, "VerificationReceipt");
        Assert.Equal(canProve, beforeReceipt != null);
        if (beforeReceipt != null)
            AssertReceiptMatch(before, change is "expired" or "destinationPending" or "destinationPendingWithCurrentReceipt");

        using IDisposable run = BeginDiagnostics("verify-receipt");
        second.Release.TrySetResult();
        await thread.checkThreadAsync(queue).WaitAsync(Deadline);
        Assert.Equal(2, f.Reads);
        if (repairs)
            await WaitForMediaAsync(store, generation, rows => f.HttpRequests == 2
                && Assert.Single(rows).Status == MediaWorkStatus.Succeeded && File.Exists(path));
        else if (canProve && !usesCurrentReceipt)
            await WaitForMediaAsync(store, generation, rows =>
                Property(Assert.Single(rows), "VerificationReceipt") is { } receipt && !Equals(receipt, beforeReceipt));
        else if (!usesCurrentReceipt)
            await WaitForHashesAsync(queue, run, 1);
        await queue.WaitForIdleAsync().WaitAsync(Deadline);
        Assert.Null(thread.LastCheckFailure);
        MediaWork after = Assert.Single(store.LoadMedia(Url, generation));
        WriteCheckEvidence(run, after);
        Assert.True(after.Status == MediaWorkStatus.Succeeded, $"The original check ended with {after.Status}. {after.Failure}");
        Assert.Equal(path, after.DestinationPath);
        Assert.True(IsExactDestinationDownloaded(thread, after));
        Assert.Equal(canProve && !repairs, Property(after, "VerificationReceipt") != null);
        Assert.Equal(before.CommittedAssetId, after.CommittedAssetId);
        Assert.Equal(MeowChan.Tests.ChanImageFixture.Png, await File.ReadAllBytesAsync(path));
        Assert.Equal(repairs ? 2 : 1, f.HttpRequests);
        if (change == "replaced")
            Assert.Equal(CorruptPng(), await File.ReadAllBytesAsync(
                Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".corrupt-*"))));
        if (usesCurrentReceipt)
        {
            Assert.Equal(beforeReceipt, Property(after, "VerificationReceipt"));
            Assert.DoesNotContain(DiagnosticEvents(run), item => Equals(Property(item, "Phase"), "media.file.hash"));
        }
        else if (change is not ("missing" or "missingExpired"))
            Assert.Contains(DiagnosticEvents(run), item => Equals(Property(item, "Phase"), "media.file.hash"));

        if (repairs && canProve)
        {
            // Transfers publish the verified bytes. The next background check measures the final file version.
            int hashesBeforeRenewal = DiagnosticEvents(run).Count(item => Equals(Property(item, "Phase"), "media.file.hash"));
            AdvanceVerificationSlot(queue, clock);
            afterRepair.Release.TrySetResult();
            await thread.checkThreadAsync(queue).WaitAsync(Deadline);
            await WaitForHashesAsync(queue, run, hashesBeforeRenewal + 1);
            await WaitForMediaAsync(store, generation, rows =>
                Property(Assert.Single(rows), "VerificationReceipt") is { } receipt && !Equals(receipt, beforeReceipt));
            AssertReceiptMatch(Assert.Single(store.LoadMedia(Url, generation)), true);
            Assert.Equal(3, f.Reads);
            Assert.Equal(2, f.HttpRequests);
        }
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("replace")]
    [InlineData("rewrite")]
    public async Task RestartUsesOnlyCurrentJournalReceiptAndExplicitArchiveCheckStillVerifiesBytes(string mutation)
    {
        ReadGate first = new("same"), restored = new("same") { NotModified = true };
        await using Fixture f = await Fixture.OpenAsync(true, first, restored);
        await f.Content.Rules.SaveAsync([]);
        f.ServeMedia = true;
        ManualClock clock = new();
        SessionStore session = new(f.Lease.ProfileDirectory, f.Lease);
        WorkStateStore store = new(f.Lease.ProfileDirectory, f.Lease);
        Registry original = f.NewRegistry(session: session, workStore: store, clock: clock);
        await original.RestoreAsync().WaitAsync(Deadline);
        BaseThread thread = await AddAsync(original);
        using (Completion settled = new(thread))
        {
            first.Release.TrySetResult();
            await settled.Task.WaitAsync(Deadline);
        }
        await Assert.Single(f.Queues).WaitForIdleAsync().WaitAsync(Deadline);
        long generation = Assert.Single(store.LoadResources()).Generation;
        MediaWork before = Assert.Single(store.LoadMedia(Url, generation));
        before = SeedMeasuredReceipt(store, before, clock.GetUtcNow());
        bool canProve = CanProveReceipt(before);
        Assert.Equal(canProve, Property(before, "VerificationReceipt") != null);
        await original.StopAsync().WaitAsync(Deadline);
        string path = before.DestinationPath;
        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        if (mutation == "replace")
        {
            await File.WriteAllBytesAsync(path + ".replacement", CorruptPng());
            File.SetLastWriteTimeUtc(path + ".replacement", timestamp);
            File.Move(path + ".replacement", path, overwrite: true);
        }
        if (mutation == "rewrite")
        {
            await File.WriteAllBytesAsync(path, CorruptPng());
            File.SetLastWriteTimeUtc(path, timestamp);
        }
        if (canProve) AssertReceiptMatch(before, mutation == "unchanged");

        clock.Advance(TimeSpan.FromHours(71));
        WorkStateStore reopened = new(f.Lease.ProfileDirectory, f.Lease);
        using IDisposable run = BeginDiagnostics("restarted-receipt");
        Registry successor = f.NewRegistry(session: session, workStore: reopened, clock: clock);
        await successor.RestoreAsync().WaitAsync(Deadline);
        await restored.Entered.Task.WaitAsync(Deadline);
        MediaWork restarted = Assert.Single(reopened.LoadMedia(Url, generation));
        Assert.Equal(path, restarted.DestinationPath);
        Assert.Equal(MediaWorkStatus.Succeeded, restarted.Status);
        BaseThread reopenedThread = Assert.IsAssignableFrom<BaseThread>(Assert.Single(successor.Threads));
        using (Completion settled = new(reopenedThread))
        {
            restored.Release.TrySetResult();
            await settled.Task.WaitAsync(Deadline);
        }
        if (!canProve || mutation != "unchanged") await WaitForHashesAsync(f.Queues[1], run, 1);
        await f.Queues[1].WaitForIdleAsync().WaitAsync(Deadline);
        await reopenedThread.StopMonitoringAsync().WaitAsync(Deadline);
        Assert.Null(reopenedThread.LastCheckFailure);
        Assert.Equal(2, f.Reads);
        Assert.Equal(mutation == "unchanged" ? 1 : 2, f.HttpRequests);
        MediaWork after = Assert.Single(reopened.LoadMedia(Url, generation));
        WriteCheckEvidence(run, after);
        Assert.True(after.Status == MediaWorkStatus.Succeeded, $"The offline journal check ended with {after.Status}. {after.Failure}");
        Assert.Equal(path, after.DestinationPath);
        Assert.True(IsExactDestinationDownloaded(reopenedThread, after));
        Assert.Equal(before.CommittedAssetId, after.CommittedAssetId);
        Assert.Equal(MeowChan.Tests.ChanImageFixture.Png, await File.ReadAllBytesAsync(path));
        if (mutation == "unchanged")
        {
            Assert.Equal(before, after);
            if (canProve) Assert.DoesNotContain(DiagnosticEvents(run), item => Equals(Property(item, "Phase"), "media.file.hash")
                || Equals(Property(item, "Phase"), "queue.worker"));
        }
        else
        {
            string backup = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".corrupt-*"));
            Assert.Equal(CorruptPng(), await File.ReadAllBytesAsync(backup));
        }
        Assert.Equal(0, ((IDictionary)Field(f.Queues[1], "_scheduled")).Count);

        await File.WriteAllBytesAsync(before.DestinationPath, CorruptPng());
        await using ArchiveReader reader = await f.Content.OpenReaderAsync().WaitAsync(Deadline);
        Type checker = typeof(Registry).Assembly.GetType("MeowChan.Archive.ArchiveLocalFileCheck", throwOnError: true)!;
        Task check = (Task)checker.GetMethod("RunAsync", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [reader, Id, Array.Empty<ThreadWorkSnapshot>(), null, CancellationToken.None,
                null, null, (Func<string, CancellationToken, IReadOnlyList<MediaWork>>)((url, _) => reopened.LoadMedia(url, generation))])!;
        await check.WaitAsync(Deadline);
        Assert.Equal(1L, Property(Property(check, "Result")!, "Damaged"));
    }

    private static bool IsExactDestinationDownloaded(BaseThread thread, MediaWork row) => Assert.IsType<bool>(typeof(BaseThread)
        .GetMethod("IsMediaDownloaded", Hidden, [typeof(string), typeof(string), typeof(string)])!
        .Invoke(thread, [row.MediaIdentifier, row.Variant, row.DestinationPath]));

    private void AssertReceiptMatch(MediaWork row, bool expected)
    {
        object receipt = Property(row, "VerificationReceipt") ?? throw new InvalidOperationException("The journal receipt is missing.");
        object stamp = Property(receipt, "Stamp")!;
        bool matches = Assert.IsType<bool>(stamp.GetType().GetMethod("Matches", Hidden, Type.EmptyTypes)!.Invoke(stamp, null));
        string path = row.DestinationPath;
        string manifest = Path.Combine(Path.GetDirectoryName(path)!, ".meowchan-manifest.json");
        output.WriteLine($"Journal receipt. Matches: {matches}; expected: {expected}.");
        output.WriteLine($"Original: saved {Property(stamp, "File")}; current {ReadReceiptFile(path)}.");
        output.WriteLine($"Manifest: saved {Property(stamp, "Manifest")}; current {ReadReceiptFile(manifest)}.");
        Assert.Equal(expected, matches);
    }

    private void WriteCheckEvidence(IDisposable run, MediaWork row)
    {
        var counts = DiagnosticEvents(run).ToLookup(item => (string)Property(item, "Phase")!);
        output.WriteLine($"Unchanged response: hashes={counts["media.file.hash"].Count()}, journal={row.Status}, path={row.DestinationPath}");
        foreach (object failure in counts["media.original.replace"])
        {
            uint hresult = unchecked((uint)(long)Property(failure, "Value")!);
            output.WriteLine((hresult & 0xFFFF0000) == 0x80070000
                ? $"File.Replace failed with Win32 error {hresult & 0xFFFF} (HRESULT 0x{hresult:X8})."
                : $"File.Replace failed with HRESULT 0x{hresult:X8}.");
        }
    }

    [Fact]
    public async Task LegacyCompletionsAcquireReceiptsOneAtATimeAfterRestart()
    {
        ReadGate first = new("same", false, "777", "778"), restored = new("same") { NotModified = true };
        await using Fixture f = await Fixture.OpenAsync(true, first, restored);
        await f.Content.Rules.SaveAsync([]);
        f.ServeMedia = true;
        ManualClock clock = new();
        SessionStore session = new(f.Lease.ProfileDirectory, f.Lease);
        WorkStateStore store = new(f.Lease.ProfileDirectory, f.Lease);
        Registry original = f.NewRegistry(session: session, workStore: store, clock: clock);
        await original.RestoreAsync().WaitAsync(Deadline);
        BaseThread thread = await AddAsync(original);
        using (Completion settled = new(thread))
        {
            first.Release.TrySetResult();
            await settled.Task.WaitAsync(Deadline);
        }
        await Assert.Single(f.Queues).WaitForIdleAsync().WaitAsync(Deadline);
        await original.StopAsync().WaitAsync(Deadline);
        long generation = Assert.Single(store.LoadResources()).Generation;
        IReadOnlyList<MediaWork> rows = store.LoadMedia(Url, generation);
        Assert.Equal(2, rows.Count);
        bool canProve = rows.All(CanProveReceipt);
        foreach (MediaWork row in rows)
        {
            Assert.Equal(MediaWorkStatus.Succeeded, row.Status);
            typeof(MediaWork).GetProperty("VerificationReceipt", Hidden)!.SetValue(row, null);
            Assert.True(store.CommitMedia(row));
        }

        WorkStateStore reopened = new(f.Lease.ProfileDirectory, f.Lease);
        using IDisposable run = BeginDiagnostics("legacy-receipt-ramp");
        Registry successor = f.NewRegistry(session: session, workStore: reopened, clock: clock);
        DownloadQueue queue = f.Queues[1];
        typeof(DownloadQueue).GetProperty("CompletedMediaVerificationsPerMinute", Hidden)!.SetValue(queue, 120);
        await successor.RestoreAsync().WaitAsync(Deadline);
        await restored.Entered.Task.WaitAsync(Deadline);
        if (OperatingSystem.IsLinux() && canProve)
        {
            await WaitForMediaAsync(reopened, generation, media =>
                media.Any(row => Property(row, "VerificationReceipt") is { } receipt && Property(receipt, "ProvisionalUntil") != null));
            // The first bootstrap reads the manifest and consumes a storage slot even without hashing an original.
            AdvanceVerificationSlot(queue, clock);
            var bootstrapped = await WaitForMediaAsync(reopened, generation, media =>
                media.All(row => Property(row, "VerificationReceipt") is { } receipt && Property(receipt, "ProvisionalUntil") != null));
            Assert.DoesNotContain(DiagnosticEvents(run), item => Equals(Property(item, "Phase"), "media.file.hash"));
            DateTimeOffset[] due = bootstrapped.Select(row =>
                Assert.IsType<DateTimeOffset>(Property(Property(row, "VerificationReceipt")!, "ProvisionalUntil"))).Order().ToArray();
            Assert.True(due[0] < due[1]);
            clock.Advance(due[0] - clock.GetUtcNow());
            WakeStorageLane(queue);
            await WaitForHashesAsync(queue, run, 1);
            await WaitForMediaAsync(reopened, generation, media =>
                media.Count(row => Property(row, "VerificationReceipt") is { } receipt && Property(receipt, "ProvisionalUntil") == null) == 1);
            Assert.Single(DiagnosticEvents(run).Where(item => Equals(Property(item, "Phase"), "media.file.hash")));
            clock.Advance(due[1] - clock.GetUtcNow() + TimeSpan.FromMilliseconds(500));
            WakeStorageLane(queue);
        }
        else
        {
            restored.Release.TrySetResult();
            await WaitForHashesAsync(queue, run, 1);
            // Transfer idle can precede the verification lane's journal update. Keep the
            // second slot closed until the first receipt has actually been committed.
            if (canProve)
                await WaitForMediaAsync(reopened, generation, media => ReceiptCount(media) > 0);
            Assert.Single(DiagnosticEvents(run), item => Equals(Property(item, "Phase"), "media.file.hash"));
            Assert.Equal(canProve ? 1 : 0, ReceiptCount(reopened.LoadMedia(Url, generation)));
            clock.Advance(TimeSpan.FromMilliseconds(500));
            WakeStorageLane(queue);
        }
        await WaitForHashesAsync(queue, run, 2);
        if (canProve)
            await WaitForMediaAsync(reopened, generation, media =>
                media.All(row => Property(row, "VerificationReceipt") is { } receipt && Property(receipt, "ProvisionalUntil") == null));
        restored.Release.TrySetResult();
        await queue.WaitForIdleAsync().WaitAsync(Deadline);
        Assert.Equal(2, DiagnosticEvents(run).Count(item => Equals(Property(item, "Phase"), "media.file.hash")));
        Assert.Equal(canProve ? 2 : 0, ReceiptCount(reopened.LoadMedia(Url, generation)));
        Assert.Equal(2, f.HttpRequests);
    }

    // Windows test volumes must provide USN evidence. Elsewhere, the file and manifest must
    // expose native versions before a restart can trust a receipt without hashing again.
    private static bool CanProveReceipt(MediaWork row) =>
        OperatingSystem.IsWindows() || HasNativeFileVersions(row.DestinationPath);

    // New journalled downloads do not reread their bytes in the transfer slot solely to stamp a receipt.
    // These fixtures exercise a subsequent check of already verified bytes, with actual file and manifest identities.
    private static MediaWork SeedMeasuredReceipt(WorkStateStore store, MediaWork row, DateTimeOffset verifiedAt,
        DateTimeOffset? provisionalUntil = null)
    {
        if (!CanProveReceipt(row)) return row;
        string path = row.DestinationPath;
        object? file = ReadReceiptFile(path);
        object? manifest = ReadReceiptFile(Path.Combine(Path.GetDirectoryName(path)!, ".meowchan-manifest.json"));
        Assert.True(file != null, "The original must expose a native file version on the test volume.");
        Assert.True(manifest != null, "The manifest must expose a native file version on the test volume.");
        const BindingFlags constructor = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var assembly = typeof(MediaStore).Assembly;
        object stamp = Activator.CreateInstance(assembly.GetType("MeowChan.Storage.VerifiedOriginalStamp", throwOnError: true)!,
            constructor, null, [path, file, manifest, row.CommittedAssetId, false], null)!;
        Assert.True(Assert.IsType<bool>(stamp.GetType().GetMethod("Matches", Hidden, Type.EmptyTypes)!.Invoke(stamp, null)));
        object receipt = Activator.CreateInstance(assembly.GetType("MeowChan.Storage.VerifiedMediaReceipt", throwOnError: true)!,
            constructor, null, [stamp, Property(row, "TargetVolume"), verifiedAt, provisionalUntil], null)!;
        typeof(MediaWork).GetProperty("VerificationReceipt", Hidden)!.SetValue(row, receipt);
        Assert.True(store.CommitMedia(row));
        return row;
    }

    private static void WakeStorageLane(DownloadQueue queue)
    {
        lock (Field(queue, "_stateLock"))
            Assert.IsType<TaskCompletionSource>(Field(queue, "_wakeStorageLane")).TrySetResult();
    }

    private static void AdvanceVerificationSlot(DownloadQueue queue, ManualClock clock)
    {
        TimeSpan delay = Assert.IsType<TimeSpan>(Property(queue, "CompletedMediaVerificationDelay"));
        if (delay > TimeSpan.Zero) clock.Advance(delay);
        WakeStorageLane(queue);
    }

    private static async Task WaitForHashesAsync(DownloadQueue queue, IDisposable run, int count)
    {
        using CancellationTokenSource deadline = new(Deadline);
        while (DiagnosticEvents(run).Count(item => Equals(Property(item, "Phase"), "media.file.hash")) < count)
            await Task.Delay(10, deadline.Token);
        await queue.WaitForIdleAsync().WaitAsync(deadline.Token);
    }

    private static int ReceiptCount(IEnumerable<MediaWork> media) =>
        media.Count(item => Property(item, "VerificationReceipt") != null);

    private static async Task<IReadOnlyList<MediaWork>> WaitForMediaAsync(WorkStateStore store,
        long generation, Func<IReadOnlyList<MediaWork>, bool> condition)
    {
        using CancellationTokenSource deadline = new(Deadline);
        // A receipt-only journal update need not change the queue presentation.
        while (true)
        {
            IReadOnlyList<MediaWork> rows = store.LoadMedia(Url, generation);
            if (condition(rows)) return rows;
            await Task.Delay(10, deadline.Token);
        }
    }

    private static IEnumerable<object> DiagnosticEvents(IDisposable run) =>
        ((IEnumerable)Property(Call(run, "Snapshot")!, "Events")!).Cast<object>();

    private static IDisposable BeginDiagnostics(string name) =>
        (IDisposable)typeof(Registry).Assembly.GetType("MeowChan.Diagnostics.PerformanceDiagnostics", throwOnError: true)!
            .GetMethod("BeginRun", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [name, "", "", 1024, true])!;

    private sealed class ManualClock : TimeProvider
    {
        private long _elapsed;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _elapsed);
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());
        internal void Advance(TimeSpan elapsed) => Interlocked.Add(ref _elapsed, elapsed.Ticks);
    }

    [Fact]
    public async Task SwitchAfterPluginSnapshotPathsArePreparedKeepsKnownPathAndBindsNewAttachmentToNewRoot()
    {
        ReadGate first = new("first"), next = new("next", false, "777", "778");
        await using Fixture f = await Fixture.OpenAsync(true, first, next);
        Registry registry = f.NewRegistry();
        BaseThread thread = await AddAsync(registry);
        string oldDirectory = thread.DownloadDirectory;
        using (Completion settled = new(thread))
        {
            first.Release.TrySetResult();
            await settled.Task.WaitAsync(Deadline);
        }
        CandidateDecision accepted = Assert.Single(await f.Content.Catalog.GetDecisionsAsync(Id));
        Assert.Equal(Path.Combine(oldDirectory, "777.png"), accepted.Metadata.DestinationPath);

        TaskCompletionSource prepared = Signal(), release = Signal();
        SetAdmissionHook(registry, token =>
        {
            prepared.TrySetResult();
            return release.Task.WaitAsync(token);
        });
        string newRoot = Path.Combine(f.Lease.ProfileDirectory, "new-root");
        Task recheck = thread.checkThreadAsync(Assert.Single(f.Queues));
        try
        {
            await next.Entered.Task.WaitAsync(Deadline);
            next.Release.TrySetResult();
            await prepared.Task.WaitAsync(Deadline);
            Assert.Single(await f.Content.Catalog.GetDecisionsAsync(Id));
            await registry.ApplyOptionsAsync(new SessionOptions { DownloadPath = newRoot, RecheckInterval = TimeSpan.FromHours(1) },
                persistSession: false).WaitAsync(Deadline);
        }
        finally
        {
            next.Release.TrySetResult();
            release.TrySetResult();
            await recheck.WaitAsync(Deadline);
        }

        string newDirectory = Path.Combine(newRoot, "4chan", "g", "123");
        IReadOnlyList<CandidateDecision> decisions = await f.Content.Catalog.GetDecisionsAsync(Id);
        Assert.Equal(accepted.Metadata.DestinationPath, decisions.Single(decision => decision.Metadata.Key.MediaId == "777").Metadata.DestinationPath);
        Assert.Equal(Path.Combine(newDirectory, "778.png"), decisions.Single(decision => decision.Metadata.Key.MediaId == "778").Metadata.DestinationPath);
        CapturedPost captured = Assert.Single((await f.ReadAsync()).GetPosts());
        Assert.Equal(new[] { Path.Combine(oldDirectory, "777.png"), Path.Combine(newDirectory, "778.png") },
            captured.Attachments!.Select(attachment => attachment.PlannedPath));
        Assert.Equal(0, f.HttpRequests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PluginFirstDurableWriteHoldsSettingsCommitUntilItsPathIsAccepted(bool captureEnabled)
    {
        ReadGate first = new("first"), next = new("first", false, "777", "778");
        await using Fixture f = await Fixture.OpenAsync(captureEnabled, first, next);
        Registry registry = f.NewRegistry();
        BaseThread thread = await AddAsync(registry);
        using (Completion settled = new(thread))
        {
            first.Release.TrySetResult();
            await settled.Task.WaitAsync(Deadline);
        }
        await thread.StopMonitoringAsync().WaitAsync(Deadline);

        TaskCompletionSource writeStarted = Signal();
        using ManualResetEventSlim releaseWrite = new();
        SetHook(f.Content.Catalog, "BeforeWriteDispatchForTests", _ =>
        {
            if (writeStarted.TrySetResult() && !releaseWrite.Wait(Deadline))
                throw new TimeoutException("The first durable write was not released.");
        });
        Task check = thread.checkThreadAsync(Assert.Single(f.Queues));
        Task? change = null;
        bool confirmed = false;
        try
        {
            await next.Entered.Task.WaitAsync(Deadline);
            next.Release.TrySetResult();
            await writeStarted.Task.WaitAsync(Deadline);
            Assert.Single(await f.Content.Catalog.GetDecisionsAsync(Id));
            change = registry.ApplyOptionsAsync(new SessionOptions
            {
                DownloadPath = Path.Combine(f.Lease.ProfileDirectory, "new-root"), RecheckInterval = TimeSpan.FromHours(1)
            }, persistSession: false, commitSettings: () => confirmed = true);
            Assert.False(change.IsCompleted);
            Assert.False(confirmed);
        }
        finally
        {
            next.Release.TrySetResult();
            releaseWrite.Set();
            await check.WaitAsync(Deadline);
            if (change != null) await change.WaitAsync(Deadline);
            SetHook(f.Content.Catalog, "BeforeWriteDispatchForTests", null);
        }

        Assert.True(confirmed);
        string expected = Path.Combine(thread.DownloadDirectory, "778.png");
        Assert.Equal(expected, (await f.Content.Catalog.GetDecisionsAsync(Id))
            .Single(decision => decision.Metadata.Key.MediaId == "778").Metadata.DestinationPath);
        if (captureEnabled)
            Assert.Equal(expected, Assert.Single((await f.ReadAsync()).GetPosts()).Attachments![1].PlannedPath);
        Assert.Equal(0, f.HttpRequests);
    }

    private static void SetAdmissionHook(Registry registry, Func<CancellationToken, Task> hook) =>
        typeof(Registry).GetProperty("BeforeChanMediaAdmission", Hidden)!.SetValue(registry, hook);

    [Fact]
    public async Task RestoredPluginWatchReadsSourceWhileHistoricalManifestIsLocked()
    {
        ReadGate response = new("restored", false, "778");
        await using Fixture f = await Fixture.OpenAsync(true, response);
        string oldRoot = Path.Combine(f.Lease.ProfileDirectory, "old-root");
        string newRoot = Path.Combine(f.Lease.ProfileDirectory, "new-root");
        string oldDirectory = StorageLayout.GetThreadDirectory(oldRoot, Id.Source, Id.Board, "123");
        Directory.CreateDirectory(oldDirectory);
        string manifest = Path.Combine(oldDirectory, ".meowchan-manifest.json");
        await File.WriteAllTextAsync(manifest, """{"Version":1,"Entries":{}}""");
        await f.Content.Catalog.RegisterThreadAsync(new(Id, Url, "Fixture", oldDirectory, true));
        SessionStore session = new(f.Lease.ProfileDirectory, f.Lease);
        await session.SaveAsync(new SessionSnapshot { ThreadUrls = [Url], DownloadDirectories = { [Url] = oldRoot } });

        using FileStream locked = new(manifest, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await Assert.ThrowsAnyAsync<IOException>(() => MediaAssetReader.OpenAsync(oldDirectory));
        Registry registry = f.NewRegistry(newRoot, session);
        await registry.RestoreAsync().WaitAsync(Deadline);
        await response.Entered.Task.WaitAsync(Deadline);
        BaseThread thread = Assert.IsAssignableFrom<BaseThread>(Assert.Single(registry.Threads));
        Assert.Equal(oldDirectory, thread.DownloadDirectory);
        using Completion settled = new(thread);
        response.Release.TrySetResult();
        await settled.Task.WaitAsync(Deadline);

        string expected = Path.Combine(StorageLayout.GetThreadDirectory(newRoot, Id.Source, Id.Board, "123"), "778.png");
        Assert.Equal(expected, Assert.Single(await f.Content.Catalog.GetDecisionsAsync(Id)).Metadata.DestinationPath);
        CapturedPost post = Assert.Single((await f.ReadAsync()).GetPosts());
        Assert.Equal(expected, Assert.Single(post.Attachments!).PlannedPath);
        Assert.Equal(1, f.Reads);
        Assert.Equal(0, f.HttpRequests);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task AcceptedPluginResultCommitsWithOriginalOwnerBehindExclusiveThenRegistryDrains(
        bool captureEnabled, bool notFound)
    {
        ReadGate response = new(notFound ? "not-found" : "accepted", notFound);
        await using Fixture f = await Fixture.OpenAsync(captureEnabled, response);
        Registry registry = f.NewRegistry();
        BaseThread thread = await AddAsync(registry);
        await response.Entered.Task.WaitAsync(Deadline);
        object accepted = Assert.Single(Active(f.Admission));
        Assert.Equal("Ordinary", Property(accepted, "Kind")!.ToString());
        Assert.NotEqual(MonitorToken(thread), response.Token); // real linked worker CT, not monitor CT
        Assert.False(response.Token.IsCancellationRequested);
        Assert.True(response.Operation!.Generation > 0);

        using CancellationTokenSource abandon = new();
        Task pending = ReserveExclusive(f.Admission, abandon.Token);
        ConcurrentQueue<object> dispatches = new(), commits = new();
        TaskCompletionSource committed = Signal();
        using ManualResetEventSlim releaseCommit = new();
        SetHook(f.Content.Catalog, "BeforeWriteDispatchForTests", token => dispatches.Enqueue(token));
        SetHook(f.Content.Catalog, "AfterWriteCommitForTests", token =>
        {
            commits.Enqueue(token);
            if (commits.Count == 1)
            {
                committed.TrySetResult();
                if (!releaseCommit.Wait(Deadline)) throw new TimeoutException("Plugin commit tail was not released.");
            }
        });
        using Completion settled = new(thread);
        try
        {
            Assert.False(pending.IsCompleted);
            // A separate compatible call cannot sneak into the accepted generation.
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await thread.SetCaptureEnabledAsync(!captureEnabled));
            Assert.Empty(dispatches);
            response.Release.TrySetResult();
            await committed.Task.WaitAsync(Deadline); // pre-fix: re-admission fails, this watchdog expires
            Assert.False(pending.IsCompleted);
            Assert.Same(accepted, Assert.Single(Active(f.Admission)));
            Assert.All(commits, token => Assert.Same(accepted, token));
            releaseCommit.Set();
            await settled.Task.WaitAsync(Deadline);
            await registry.StopAsync().WaitAsync(Deadline); // real counted monitor/queue/epoch drain
            Assert.Null(thread.LastCheckFailure);
            Assert.NotEmpty(commits);
            Assert.Equal(dispatches.Count, commits.Count);
            Assert.All(dispatches, token => Assert.Same(accepted, token));
            Assert.All(commits, token => Assert.Same(accepted, token));
            if (!notFound) Assert.True(commits.Count >= 2); // content/title and real durable media selection
            using IDisposable exclusive = await ExclusiveResult(pending);
            Assert.Equal("Exclusive", Property(exclusive, "Kind")!.ToString());
            Assert.Same(exclusive, Assert.Single(Active(f.Admission)));
            Assert.DoesNotContain(accepted, Active(f.Admission));
            ArchivedThreadView stored = await f.ReadAsync();
            Assert.Equal(captureEnabled, stored.Summary.CaptureEnabled);
            if (notFound)
            {
                Assert.Equal(ThreadSourceState.NotFound, stored.Summary.SourceState);
                Assert.Equal(0, stored.PostCount);
            }
            else
            {
                Assert.Equal("accepted", stored.Summary.Title);
                Assert.Equal(captureEnabled ? 1 : 0, stored.PostCount);
                Assert.Equal(captureEnabled, stored.Summary.LastCapturedAt.HasValue);
                if (captureEnabled) Assert.Equal("accepted body", Assert.Single(stored.GetPosts()).Html);
                var decision = Assert.Single(await f.Content.Catalog.GetDecisionsAsync(Id));
                Assert.Equal(MediaSelectionOutcome.Excluded, decision.Selection.Outcome);
            }
            Assert.Equal(1, f.Reads);
            Assert.Equal(0, f.HttpRequests);
        }
        finally
        {
            releaseCommit.Set(); response.Release.TrySetResult(); abandon.Cancel();
            await registry.StopAsync().WaitAsync(Deadline);
            await ReleaseReservation(pending);
            SetHook(f.Content.Catalog, "BeforeWriteDispatchForTests", null);
            SetHook(f.Content.Catalog, "AfterWriteCommitForTests", null);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledOrDisabledLatePluginResultCannotCommitOrAttachSuccessor(bool disableSource)
    {
        ReadGate old = new("stale"), next = new("successor");
        await using Fixture f = await Fixture.OpenAsync(true, old, next);
        Registry first = f.NewRegistry();
        BaseThread oldThread = await AddAsync(first);
        await old.Entered.Task.WaitAsync(Deadline);
        object firstOwner = Assert.Single(Active(f.Admission));
        ConcurrentQueue<object> commits = new();
        SetHook(f.Content.Catalog, "AfterWriteCommitForTests", token => commits.Enqueue(token));
        using CancellationTokenSource abandon = new();
        Task pending = ReserveExclusive(f.Admission, abandon.Token);
        Task? stopping = null;
        try
        {
            Assert.False(pending.IsCompleted);
            if (disableSource)
            {
                f.Source.SetEnabled(false);
                Assert.True(old.Token.IsCancellationRequested);
                f.Source.SetEnabled(true); // replacement lifetime must not rehabilitate the old result
            }
            stopping = first.StopAsync();
            await old.Cancelled.Task.WaitAsync(Deadline);
            Assert.True(old.Token.IsCancellationRequested);
            Assert.False(stopping.IsCompleted); // worker deliberately ignores cancellation until Release
            Assert.False(pending.IsCompleted);
            Assert.Same(firstOwner, Assert.Single(Active(f.Admission)));
            old.Release.TrySetResult();
            await stopping.WaitAsync(Deadline);
            using (IDisposable exclusive = await ExclusiveResult(pending))
                Assert.Same(exclusive, Assert.Single(Active(f.Admission)));
            Assert.Empty(commits);
            ArchivedThreadView before = await f.ReadAsync();
            Assert.Equal(0, before.PostCount);
            Assert.NotEqual("stale", before.Summary.Title);

            // New real Registry + monitor generation over the SAME runtime/profile/source.
            // Preparation writes happen before the second worker gate, not under the assertion hook.
            SetHook(f.Content.Catalog, "AfterWriteCommitForTests", null);
            Registry successor = f.NewRegistry();
            BaseThread nextThread = await AddAsync(successor);
            await next.Entered.Task.WaitAsync(Deadline);
            object nextOwner = Assert.Single(Active(f.Admission));
            Assert.NotSame(firstOwner, nextOwner);
            Assert.False(next.Token.IsCancellationRequested);
            Assert.NotEqual(old.Token, next.Token);
            SetHook(f.Content.Catalog, "AfterWriteCommitForTests", token => commits.Enqueue(token));
            Task nextPending = ReserveExclusive(f.Admission, abandon.Token);
            using Completion settled = new(nextThread);
            try
            {
                // Retained old callback token is rejected at the real PluginSourceThread read gate.
                // It cannot acquire a worker, a fresh admission, or the successor's authority.
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    oldThread.checkThreadAsync(f.Queues[0], old.Token).WaitAsync(Deadline));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    nextThread.checkThreadAsync(f.Queues[1], old.Token).WaitAsync(Deadline));
                Assert.Equal(2, f.Reads);
                Assert.Empty(commits);
                Assert.False(nextPending.IsCompleted);
                Assert.Same(nextOwner, Assert.Single(Active(f.Admission)));
                next.Release.TrySetResult();
                await settled.Task.WaitAsync(Deadline);
                await successor.StopAsync().WaitAsync(Deadline);
                Assert.Null(nextThread.LastCheckFailure);
                Assert.NotEmpty(commits);
                Assert.All(commits, token => Assert.Same(nextOwner, token));
                using IDisposable exclusive = await ExclusiveResult(nextPending);
                ArchivedThreadView stored = await f.ReadAsync();
                Assert.Equal("successor", stored.Summary.Title);
                Assert.Equal("successor body", Assert.Single(stored.GetPosts()).Html);
                Assert.Equal(0, f.HttpRequests);
            }
            finally
            {
                next.Release.TrySetResult(); abandon.Cancel();
                await successor.StopAsync().WaitAsync(Deadline);
                await ReleaseReservation(nextPending);
            }
        }
        finally
        {
            old.Release.TrySetResult(); next.Release.TrySetResult(); abandon.Cancel();
            if (stopping != null) await stopping.WaitAsync(Deadline);
            await first.StopAsync().WaitAsync(Deadline);
            await ReleaseReservation(pending);
            SetHook(f.Content.Catalog, "AfterWriteCommitForTests", null);
        }
    }

    private static async Task<BaseThread> AddAsync(Registry registry)
    {
        AdmissionResult added = await registry.AddAsync(Url).WaitAsync(Deadline);
        Assert.Equal(AdmissionStatus.Added, added.Status);
        BaseThread thread = Assert.IsAssignableFrom<BaseThread>(added.Thread);
        Assert.Equal("MeowChan.PluginHost.Sources.PluginSourceThread", thread.GetType().FullName);
        return thread;
    }

    private sealed class ReadGate(string title, bool notFound = false, params string[] media)
    {
        internal bool NotModified { get; init; }
        internal TaskCompletionSource Entered { get; } = Signal();
        internal TaskCompletionSource Release { get; } = Signal();
        internal TaskCompletionSource Cancelled { get; } = Signal();
        internal CancellationToken Token { get; private set; }
        internal PluginOperationContext? Operation { get; private set; }
        internal async Task<ThreadReadResult> ReadAsync(ThreadReadRequest request, PluginOperationContext operation, CancellationToken token)
        {
            Token = token;
            Operation = operation;
            using CancellationTokenRegistration registration = token.Register(() => Cancelled.TrySetResult());
            Entered.TrySetResult();
            await Release.Task.WaitAsync(Deadline, CancellationToken.None); // adversarial result ignores cancellation, bounded watchdog
            if (notFound) return new ThreadNotFound(request.Thread);
            if (NotModified) return new ThreadUnchanged(request.Thread, request.Validators!);
            string[] ids = media.Length == 0 ? ["777"] : media;
            return new MeowChan.PluginSdk.ThreadSnapshot(new SourceThreadSnapshot(request.Thread,
                new Uri(Url), title, SourceThreadState.Active,
                [new SourcePost("123", 0, SourceFieldPresence.Text | SourceFieldPresence.Attachments,
                    Text: title + " body", TextFormat: SourceTextFormat.PlainText,
                    Attachments: ids.Select((id, position) => new SourceAttachment(position, id,
                        Url: new Uri($"https://i.4cdn.org/g/{id}.png"), OriginalFileName: id + ".png", Extension: ".png")).ToArray())],
                new SourceValidators(EntityTag: "\"fixture\"")));
        }
    }

    // Event-driven completion, not timing/polling. On failure also complete so assertions
    // report LastCheckFailure rather than hanging until a later periodic check.
    private sealed class Completion : IDisposable
    {
        private readonly BaseThread _thread;
        private readonly TaskCompletionSource _done = Signal();
        internal Task Task => _done.Task;
        internal Completion(BaseThread thread) { _thread = thread; thread.PropertyChanged += Changed; }
        private void Changed(object? sender, PropertyChangedEventArgs args)
        {
            if (_thread.Activity is ThreadActivity.Finished or ThreadActivity.NotFound or ThreadActivity.Error
                || _thread.LastCheckFailure != null) _done.TrySetResult();
        }
        public void Dispose() => _thread.PropertyChanged -= Changed;
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SourceAdapterTests.TemporaryProfile _profile = new();
        private readonly DenyHttp _deny = new();
        private readonly HttpClient _http;
        private readonly SourceAdapterTests.TestWorker _worker;
        private readonly ReadGate[] _responses;
        private readonly List<Registry> _registries = new();
        private int _reads;
        internal int Reads => Volatile.Read(ref _reads);
        internal int HttpRequests => Volatile.Read(ref _deny.Requests);
        internal bool ServeMedia { set => _deny.ServeMedia = value; }
        internal ProfileLease Lease { get; }
        internal object Admission => Property(Lease, "Admission")!;
        internal ThreadContentRuntime Content { get; }
        internal PluginSourceImageBoard Source { get; }
        internal List<DownloadQueue> Queues { get; } = new();
        private Fixture(ReadGate[] responses)
        {
            _responses = responses;
            Lease = ProfileLease.Acquire(_profile.Path);
            Content = new(_profile.Path, Lease);
            _http = new HttpClient(_deny, disposeHandler: false);
            _worker = new((request, operation, token) =>
            {
                int index = Interlocked.Increment(ref _reads) - 1;
                if (index >= responses.Length) throw new InvalidOperationException("Unexpected worker recheck.");
                return responses[index].ReadAsync(request, operation, token);
            });
            Source = new(_worker.Description, "4chan", _ => Task.FromResult<IPluginWorkerClient>(_worker), _http);
        }
        internal static async Task<Fixture> OpenAsync(bool captureEnabled, params ReadGate[] responses)
        {
            Fixture f = new(responses);
            try
            {
                await f.Content.InitializeAsync().WaitAsync(Deadline);
                await f.Content.Rules.SaveAsync([new MediaRule(MediaRuleScope.Global,
                    types: new MediaTypeSelection(MediaTypeSelectionMode.Selected))]).WaitAsync(Deadline);
                if (!captureEnabled)
                    await f.Content.Catalog.RegisterThreadAsync(new ArchiveThreadRegistration(Id, Url, "",
                        f._profile.Path, false)).WaitAsync(Deadline);
                Call(f.Admission, "CompleteStartup");
                return f;
            }
            catch { await f.DisposeAsync(); throw; }
        }
        internal Registry NewRegistry(string? outputRoot = null, ISessionStore? session = null, IWorkStateStore? workStore = null,
            TimeProvider? clock = null)
        {
            DownloadQueue queue = new(1, 1048576, timeProvider: clock);
            Queues.Add(queue);
            // Deliberately runtime-only: exercises BoundProfileLease's real runtime fallback.
            Registry registry = new([Source], queue, outputRoot ?? _profile.Path, TimeSpan.FromHours(1), 3600,
                session, contentRuntime: Content, workStore: workStore);
            _registries.Add(registry);
            return registry;
        }
        internal async Task<ArchivedThreadView> ReadAsync()
        {
            await using ArchiveReader reader = await Content.OpenReaderAsync().WaitAsync(Deadline);
            return Assert.IsType<ArchivedThreadView>(await reader.ReadThreadAsync(Id).WaitAsync(Deadline));
        }
        public async ValueTask DisposeAsync()
        {
            foreach (ReadGate gate in _responses) gate.Release.TrySetResult();
            foreach (Registry registry in _registries) await registry.DisposeAsync().AsTask().WaitAsync(Deadline);
            foreach (DownloadQueue queue in Queues) await queue.StopAllAsync().WaitAsync(Deadline);
            Source.Dispose();
            await _worker.DisposeAsync();
            _http.Dispose();
            _deny.Dispose();
            await Content.DisposeAsync(); Lease.Dispose(); _profile.Dispose();
        }
    }

    private sealed class DenyHttp : HttpMessageHandler
    {
        internal int Requests;
        internal bool ServeMedia;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Requests);
            if (ServeMedia)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(MeowChan.Tests.ChanImageFixture.Png) });
            throw new InvalidOperationException("Plugin admission regression must never send HTTP.");
        }
    }

    private static byte[] CorruptPng() => MeowChan.Tests.ChanImageFixture.Png.Reverse().ToArray();
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static object? Property(object owner, string name) => owner.GetType().GetProperty(name, Hidden)!.GetValue(owner);
    private static object Field(object owner, string name) => owner.GetType().GetField(name, Hidden)!.GetValue(owner)!;
    private static object? Call(object owner, string name, params object?[] arguments)
    {
        try { return owner.GetType().GetMethod(name, Hidden)!.Invoke(owner, arguments); }
        catch (TargetInvocationException error) when (error.InnerException != null)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }
    private static object[] Active(object admission)
    {
        lock (Field(admission, "_sync")) return ((IEnumerable)Field(admission, "_active")).Cast<object>().ToArray();
    }
    private static CancellationToken MonitorToken(BaseThread thread) =>
        ((CancellationTokenSource)typeof(BaseThread).GetField("_monitoringCancellation", Hidden)!.GetValue(thread)!).Token;
    private static Task ReserveExclusive(object admission, CancellationToken token)
        => (Task)Call(Call(admission, "EnterExclusiveAsync", token)!, "AsTask")!;
    private static async Task<IDisposable> ExclusiveResult(Task task)
    {
        await task.WaitAsync(Deadline);
        return Assert.IsAssignableFrom<IDisposable>(Property(task, "Result"));
    }
    private static async Task ReleaseReservation(Task task)
    {
        try { (await ExclusiveResult(task)).Dispose(); }
        catch (OperationCanceledException) { }
    }
    private static void SetHook(ArchiveCatalog catalog, string name, Action<object>? callback)
    {
        PropertyInfo property = typeof(ArchiveCatalog).GetProperty(name, Hidden)!;
        if (callback == null) { property.SetValue(catalog, null); return; }
        ParameterExpression token = Expression.Parameter(property.PropertyType.GenericTypeArguments[0], "token");
        Delegate hook = Expression.Lambda(property.PropertyType,
            Expression.Invoke(Expression.Constant(callback), Expression.Convert(token, typeof(object))), token).Compile();
        property.SetValue(catalog, hook);
    }
}
