using System.Text;
using MeowChan.Archive;
using MeowChan.Diagnostics;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.Tests;

[Collection("PerformanceDiagnostics")]
public sealed class PerformanceWorkCountersTests
{
    [Fact]
    public void SharedCountersStayInactiveByDefaultAndBeginIfActiveDoesNotAllocateWhenInactive()
    {
        Assert.False(PerformanceWorkCounters.IsSharedActive);

        using (PerformanceReadScope.BeginIfActive())
            PerformanceReadScope.Add(4096);
        long observedBytes = 0;
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 1000; index++)
        {
            using PerformanceReadScope scope = PerformanceReadScope.BeginIfActive();
            PerformanceReadScope.Add(4096);
            observedBytes += scope.Bytes;
        }
        long allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(allocatedBefore, allocatedAfter);
        Assert.Equal(0, observedBytes);

        using (IDisposable first = PerformanceWorkCounters.ActivateShared())
        {
            Assert.True(PerformanceWorkCounters.IsSharedActive);
            using (IDisposable second = PerformanceWorkCounters.ActivateShared())
            {
                Assert.True(PerformanceWorkCounters.IsSharedActive);
                second.Dispose();
                second.Dispose(); // idempotent dispose must not over-decrement
                Assert.True(PerformanceWorkCounters.IsSharedActive);
            }
            Assert.True(PerformanceWorkCounters.IsSharedActive);
            first.Dispose();
            first.Dispose();
        }
        Assert.False(PerformanceWorkCounters.IsSharedActive);
    }

    [Fact]
    public void EachDomainCountsTotalsAndMinuteDeltaClampsNegativeInputs()
    {
        PerformanceWorkCounters counters = new();
        PerformanceWorkTotals start = counters.Read();
        Assert.Equal(default(PerformanceWorkTotals), start);

        counters.AddRecheck(3L << 20);
        counters.AddRecheck(0); // a recheck that never read still counts as one finished recheck
        counters.AddLegacyTarget(5L << 20);
        counters.AddFirstCheck();
        counters.AddFirstCheck();
        counters.AddCapture(1_200, 400);
        counters.AddDownload(succeeded: true, failed: false, reused: false, bytes: 10L << 20);
        counters.AddDownload(succeeded: true, failed: false, reused: true, bytes: 0);
        counters.AddDownload(succeeded: false, failed: true, reused: false, bytes: -5);
        counters.AddPluginCall(failed: false);
        counters.AddPluginCall(failed: true);
        counters.AddPluginWorkerStart();

        PerformanceWorkTotals first = counters.Read();
        Assert.Equal(new PerformanceWorkTotals(
            RecheckFiles: 2,
            RecheckBytes: 3L << 20,
            LegacyTargetFiles: 1,
            LegacyTargetBytes: 5L << 20,
            FirstChecks: 2,
            Captures: 1,
            CaptureReadBytes: 1_200,
            CaptureWrittenBytes: 400,
            DownloadJobs: 3,
            DownloadSucceeded: 2,
            DownloadFailed: 1,
            DownloadReused: 1,
            DownloadBytes: 10L << 20,
            PluginCalls: 2,
            PluginCallErrors: 1,
            PluginWorkerStarts: 1), first);

        counters.AddRecheck(-7);
        counters.AddCapture(-10, 250);
        counters.AddPluginCall(failed: false);
        PerformanceWorkTotals second = counters.Read();
        PerformanceWorkTotals delta = second.Since(first);
        Assert.Equal(new PerformanceWorkTotals(
            RecheckFiles: 1,
            RecheckBytes: 0,
            LegacyTargetFiles: 0,
            LegacyTargetBytes: 0,
            FirstChecks: 0,
            Captures: 1,
            CaptureReadBytes: 0,
            CaptureWrittenBytes: 250,
            DownloadJobs: 0,
            DownloadSucceeded: 0,
            DownloadFailed: 0,
            DownloadReused: 0,
            DownloadBytes: 0,
            PluginCalls: 1,
            PluginCallErrors: 0,
            PluginWorkerStarts: 0), delta);
        Assert.Equal(second, second.Since(start));
    }

    [Fact]
    public async Task PerformanceReadScopeAccumulatesAcrossAsyncFlowAndNestedScopes()
    {
        using PerformanceReadScope outer = PerformanceReadScope.Begin();
        PerformanceReadScope.Add(1024);
        await Task.Yield();
        PerformanceReadScope.Add(2048);
        PerformanceReadScope.Add(-512); // ignored

        using (PerformanceReadScope inner = PerformanceReadScope.Begin())
        {
            PerformanceReadScope.Add(4096);
            await Task.Yield();
            Assert.Equal(4096, inner.Bytes);
            inner.Dispose();
            inner.Dispose(); // idempotent: propagates to outer once
        }

        Assert.Equal(1024 + 2048 + 4096, outer.Bytes);
    }

    [Fact]
    public async Task ArchiveCatalogCaptureCountsReadAndWrittenBytesOnlyWhenSharedCountersAreActive()
    {
        using TempDirectory directory = new();
        using ProfileLease lease = ProfileLease.Acquire(directory.Path);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(directory.Path, lease);
        ResourceId threadId = new("4chan", "g", "98765");
        DateTimeOffset now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        CapturedPost firstPost = new("1", 1, PostFieldPresence.All, Subject: "hello", Author: "anon", Html: "äöü body text");
        CapturedPost secondPost = new("2", 2, PostFieldPresence.All, Author: "reply", Html: "second post content");

        PerformanceWorkTotals baseline = PerformanceWorkCounters.Shared.Read();
        await catalog.CaptureAsync(new CapturedThreadSnapshot(threadId, "https://boards.4chan.org/g/thread/98765",
            "hello", ThreadSourceState.Active, now, Path.Combine(directory.Path, "media"), [firstPost]));
        // Inactive: nothing recorded into shared counters.
        Assert.Equal(baseline, PerformanceWorkCounters.Shared.Read());

        long expectedFirstBytes = Encoding.UTF8.GetByteCount("hello") + Encoding.UTF8.GetByteCount("anon")
            + Encoding.UTF8.GetByteCount("äöü body text");
        long expectedSecondBytes = Encoding.UTF8.GetByteCount("reply") + Encoding.UTF8.GetByteCount("second post content");

        using (PerformanceWorkCounters.ActivateShared())
        {
            await catalog.CaptureAsync(new CapturedThreadSnapshot(threadId, "https://boards.4chan.org/g/thread/98765",
                "hello", ThreadSourceState.Active, now.AddSeconds(1), Path.Combine(directory.Path, "media"), [firstPost, secondPost]));
        }

        // CaptureDelta skips unchanged posts without reading them back from SQLite, so only the new post is written.
        PerformanceWorkTotals delta = PerformanceWorkCounters.Shared.Read().Since(baseline);
        Assert.Equal(1, delta.Captures);
        Assert.Equal(0, delta.CaptureReadBytes);
        Assert.Equal(expectedSecondBytes, delta.CaptureWrittenBytes);

        // Modifying an existing post forces a SQLite read of the prior post plus a write of the merged post,
        // while the unchanged second post is still skipped.
        CapturedPost updatedFirstPost = new("1", 1, PostFieldPresence.All, Subject: "hello", Author: "anon", Html: "äöü updated body text");
        long expectedUpdatedFirstBytes = Encoding.UTF8.GetByteCount("hello") + Encoding.UTF8.GetByteCount("anon")
            + Encoding.UTF8.GetByteCount("äöü updated body text");
        PerformanceWorkTotals beforeUpdate = PerformanceWorkCounters.Shared.Read();
        using (PerformanceWorkCounters.ActivateShared())
        {
            await catalog.CaptureAsync(new CapturedThreadSnapshot(threadId, "https://boards.4chan.org/g/thread/98765",
                "hello", ThreadSourceState.Active, now.AddSeconds(2), Path.Combine(directory.Path, "media"), [updatedFirstPost, secondPost]));
        }

        PerformanceWorkTotals updateDelta = PerformanceWorkCounters.Shared.Read().Since(beforeUpdate);
        Assert.Equal(1, updateDelta.Captures);
        Assert.Equal(expectedFirstBytes, updateDelta.CaptureReadBytes);
        Assert.Equal(expectedUpdatedFirstBytes, updateDelta.CaptureWrittenBytes);
    }
}
