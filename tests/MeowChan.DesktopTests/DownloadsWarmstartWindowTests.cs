using System.Diagnostics;
using System.Reflection;
using MeowChan.Desktop;
using MeowChan.Desktop.Warmstart;
using Serilog;
using Serilog.Events;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsWarmstartWindowTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LateHitLeavesAnActiveLiveSearchIntactAndIsRetiredAtFrameEnd(bool ready) => Run(fixture =>
    {
        MainWindow window = fixture.Window;
        DesktopSessionHost host = window.SessionHost;
        DesktopThreadEntry[] entries = Enumerable.Range(1, 130)
            .Select(id => Thread(id) with { WorkGeneration = 3 }).ToArray();
        DesktopSessionProjection frame = host.Projection with { Version = host.Projection.Version + 1,
            View = host.Projection.View with
            {
                State = ready ? DesktopSessionState.Ready : DesktopSessionState.Starting,
                Threads = entries
            } };

        AtFirstFrame(fixture, () =>
        {
            Publish(fixture, frame);
            AdvanceWhile(fixture, () => window.VisibleThreads.Count == 0);
            Assert.True(window.SessionRowsApplying);
            ThreadRow[] liveSource = window.UrlList.ToArray();
            ThreadRow[] partialResults = window.VisibleThreads.ToArray();
            Assert.InRange(partialResults.Length, 1, entries.Length - 1);

            DownloadsWarmstartSnapshot hit = PublishHit(host, entries[0]);
            fixture.CallWindow("RefreshSession");
            Assert.Same(hit, host.StartupDownloadsWarmstart);
            Assert.Equal(partialResults, window.VisibleThreads.ToArray());
            Assert.Equal(liveSource, window.UrlList.ToArray());

            AdvanceWhile(fixture, () => window.SessionRowsApplying);
            Assert.Null(host.StartupDownloadsWarmstart);
            Assert.Equal(liveSource, window.VisibleThreads.ToArray());
            Assert.Equal(liveSource, window.UrlList.ToArray());
            Assert.All(window.VisibleThreads, row => Assert.False(row.IsHistorical));
            fixture.CallWindow("RefreshSession");
            Assert.Equal(liveSource, window.VisibleThreads.ToArray());
        });
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FourthAttemptBindsAtASafeBoundaryAndPromotesTheSameRow(bool staleFrameInProgress) => Run(fixture =>
    {
        MainWindow window = fixture.Window;
        DesktopSessionHost host = window.SessionHost;
        DesktopThreadEntry entry = Thread(1) with { WorkGeneration = 3 };
        DesktopSessionProjection ready = host.Projection with { Version = host.Projection.Version + 2,
            View = host.Projection.View with { Threads = [entry] } };

        AtFirstFrame(fixture, () =>
        {
            List<LogEvent> decisions = [];
            SetField(host, "_downloadsWarmstartDiagnostics",
                new DownloadsWarmstartDiagnostics(new Capture(decisions), Stopwatch.GetTimestamp()));
            SetField(host, "_downloadsWarmstartReadAttempts", 4L);
            if (staleFrameInProgress)
            {
                Publish(fixture, ready with { Version = ready.Version - 1, View = ready.View with { Threads = [] },
                    CaptureError = "fixture capture error" });
                Assert.True(window.SessionRowsApplying);
            }
            else SetField(host, "_published", ready);

            DownloadsWarmstartSnapshot hit = PublishHit(host, entry);
            fixture.CallWindow(staleFrameInProgress ? "RefreshSession" : "UpdateInteractionState");
            if (staleFrameInProgress)
            {
                Assert.Empty(window.VisibleThreads);
                Assert.Empty(decisions);
                Assert.Same(hit, host.StartupDownloadsWarmstart);
                AdvanceWhile(fixture, () => window.SessionRowsApplying);
            }
            ThreadRow cached = Assert.Single(window.VisibleThreads);
            Assert.True(cached.IsHistorical);

            Publish(fixture, ready);
            AdvanceWhile(fixture, () => window.SessionRowsApplying);
            Assert.Same(cached, Assert.Single(window.VisibleThreads));
            Assert.Same(cached, Assert.Single(window.UrlList));
            Assert.False(cached.IsHistorical);
            Assert.Null(host.StartupDownloadsWarmstart);
            Assert.Contains("attempt 4", Assert.Single(decisions).RenderMessage());
            Assert.StartsWith("Downloads warm start: bound", decisions[0].RenderMessage());
        });
        return Task.CompletedTask;
    });

    private static void AtFirstFrame(DownloadWindowFixture fixture, Action exercise)
    {
        fixture.Layout();
        Assert.False(fixture.Window.SessionRowsApplying);
        Assert.Empty(fixture.Window.VisibleThreads);
        // Recreate the first-frame flags after the fixture's real empty startup. Own the slice
        // ticket so the test can deliver the hit between calls into the production row pump.
        SetField(fixture.Window, "_startupPreviewRetired", false);
        SetField(fixture.Window, "_liveDownloadsDisplayed", false);
        SetField(fixture.Window, "_rowSlicePosted", true);
        try { exercise(); }
        finally
        {
            SetField(fixture.Window, "_rowSlicePosted", false);
            fixture.CallWindow("PostSessionRowSlice");
        }
    }

    private static void AdvanceWhile(DownloadWindowFixture fixture, Func<bool> pending)
    {
        for (int slice = 0; slice < 512 && pending(); slice++) fixture.CallWindow("ContinueSessionRows");
        Assert.False(pending());
    }

    private static void Publish(DownloadWindowFixture fixture, DesktopSessionProjection projection)
    {
        SetField(fixture.Window.SessionHost, "_published", projection);
        fixture.CallWindow("RefreshSession");
    }

    private static DownloadsWarmstartSnapshot PublishHit(DesktopSessionHost host, DesktopThreadEntry entry)
    {
        DownloadsWarmstartSnapshot snapshot = new(DownloadsWarmstartView.Default,
            [new(DownloadsWarmstartSection.Key(entry), entry.WorkGeneration, "Cached thread", entry.HostName,
                entry.BoardName, null, DateTimeOffset.UtcNow, 0, 0, false)], []);
        SetField(host, "_startupDownloadsWarmstart", snapshot);
        return snapshot;
    }

    private static void SetField(object owner, string name, object value) =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(owner, value);

    private sealed class Capture(List<LogEvent> events) : ILogger
    {
        public void Write(LogEvent logEvent) => events.Add(logEvent);
    }
}
