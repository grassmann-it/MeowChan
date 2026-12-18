using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

// P-043: only a visible reader polls, and a poll reads only the thread revision by primary key.
public partial class ReaderAndRasterDeltaTests
{
    private static readonly ResourceId ReaderLiveThread = new("4chan", "g", "43000");

    [Fact]
    public void ReaderTimerFollowsItsWindowAttachment() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ArchivePage page = new();
        DispatcherTimer timer = ReaderTimer(page);
        Window window = new() { Content = page };
        try
        {
            Assert.False(timer.IsEnabled);
            window.Show();
            Assert.True(timer.IsEnabled);
            window.Hide();
            Assert.False(timer.IsEnabled);
            window.Show();
            Assert.True(timer.IsEnabled);
            window.Content = null;
            Assert.False(timer.IsEnabled);
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }
    });

    [Fact]
    public void ReaderPollsOnlyTheRevisionWhileVisibleAndNothingWhileMinimizedOrInTheTray()
    {
        using TempDirectory profile = new();
        ReaderLiveRun(profile.Path, (page, window, catalog) =>
        {
            ReaderLiveCapture(catalog, ReaderLiveSnapshot(profile.Path, 3));
            BooruComponentDispatcher.Wait(page.LoadThreadAsync(ReaderLiveThread));
            Assert.Equal(3, page.CurrentThread?.PostCount);

            // Visible with a stable revision: one primary-key probe per poll, no full read (no COUNT, no posts).
            ReaderLiveCounters before = ReaderLiveCounters.Of(page);
            for (int i = 0; i < 10; i++) BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            ReaderLiveCounters stable = ReaderLiveCounters.Of(page);
            Assert.Equal(before.Probes + 10, stable.Probes);
            Assert.Equal(before.Polls + 10, stable.Polls);
            Assert.Equal(before.Reads, stable.Reads);
            Assert.False(page.HasPendingReaderUpdate);

            // Minimised: thirty two-second ticks (60 s) poll nothing, even though the catalog changes meanwhile.
            window.WindowState = WindowState.Minimized;
            ReaderLiveCapture(catalog, ReaderLiveSnapshot(profile.Path, 4));
            for (int i = 0; i < 30; i++) BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            ReaderLiveCounters minimized = ReaderLiveCounters.Of(page);
            Assert.Equal(stable.Probes, minimized.Probes);
            Assert.Equal(stable.Polls, minimized.Polls);
            Assert.Equal(stable.Reads, minimized.Reads);
            Assert.Equal(stable.HiddenSkips + 30, minimized.HiddenSkips);

            // Restoring catches up once: the changed revision starts exactly one full read; the snapshot stays frozen.
            window.WindowState = WindowState.Normal;
            BooruComponentDispatcher.Wait(page.ReaderVisibilityCatchUpTask);
            ReaderLiveCounters restored = ReaderLiveCounters.Of(page);
            Assert.Equal(minimized.Probes + 1, restored.Probes);
            Assert.Equal(minimized.Reads + 1, restored.Reads);
            Assert.True(page.HasPendingReaderUpdate);
            Assert.Equal(3, page.CurrentThread?.PostCount);

            for (int i = 0; i < 5; i++) BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            ReaderLiveCounters settled = ReaderLiveCounters.Of(page);
            Assert.Equal(restored.Probes + 5, settled.Probes);
            Assert.Equal(restored.Reads, settled.Reads);
            Assert.True(page.HasPendingReaderUpdate);

            // Hidden in the tray: no polls either; showing again probes once and, at a stable revision, reads nothing.
            window.Hide();
            for (int i = 0; i < 30; i++) BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            ReaderLiveCounters tray = ReaderLiveCounters.Of(page);
            Assert.Equal(settled.Probes, tray.Probes);
            Assert.Equal(settled.Reads, tray.Reads);
            Assert.Equal(settled.HiddenSkips + 30, tray.HiddenSkips);
            window.Show();
            BooruComponentDispatcher.Wait(page.ReaderVisibilityCatchUpTask);
            ReaderLiveCounters shown = ReaderLiveCounters.Of(page);
            Assert.Equal(tray.Probes + 1, shown.Probes);
            Assert.Equal(tray.Reads, shown.Reads);
            Assert.True(page.HasPendingReaderUpdate);
        });
    }

    [Fact]
    public void ReaderRevisionChangeKeepsEditsDeletionsFollowAnchorAndADeletedOrReopenedThread()
    {
        using TempDirectory profile = new();
        ReaderLiveRun(profile.Path, (page, window, catalog) =>
        {
            ReaderLiveCapture(catalog, ReaderLiveSnapshot(profile.Path, 4));
            BooruComponentDispatcher.Wait(page.LoadThreadAsync(ReaderLiveThread));
            BooruComponentDispatcher.Wait(page.FocusPostAsync("43001"));
            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
            Assert.Equal("43001", (posts.SelectedItem as ArchivePostRow)?.Id);

            // An edit at constant count is only visible in the posts: the changed revision reads them once.
            CapturedThreadSnapshot edited = ReaderLiveSnapshot(profile.Path, 4) with
            {
                Posts = ReaderLiveSnapshot(profile.Path, 4).Posts.Select(post => post.PostId == "43000" ? post with { Html = "<p>Observed edit</p>" } : post).ToArray()
            };
            ReaderLiveCapture(catalog, edited);
            ReaderLiveCounters before = ReaderLiveCounters.Of(page);
            BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            Assert.Equal(before.Reads + 1, ReaderLiveCounters.Of(page).Reads);
            Assert.True(page.HasPendingReaderUpdate);
            BooruComponentDispatcher.Wait(page.ShowReaderUpdatesAsync());
            Assert.Contains("Observed edit", page.CurrentThread!.Posts[page.CurrentThread.FindPostIndex("43000")].Html!, StringComparison.Ordinal);
            Assert.Equal("43001", (posts.SelectedItem as ArchivePostRow)?.Id);
            Assert.False(page.HasPendingReaderUpdate);
            Assert.Equal(0, page.ReaderUpdateTargetLookups);

            // The shown revision is the inspected one: polling it again reads nothing.
            before = ReaderLiveCounters.Of(page);
            BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            Assert.Equal(before.Reads, ReaderLiveCounters.Of(page).Reads);

            // A new post together with a deleted one: both arrive with the refresh, the anchor stays.
            CapturedThreadSnapshot deleted = ReaderLiveSnapshot(profile.Path, 5) with
            {
                Posts = ReaderLiveSnapshot(profile.Path, 5).Posts.Select(post => post.PostId switch
                {
                    "43000" => post with { Html = "<p>Observed edit</p>" },
                    "43002" => post with { IsDeleted = true },
                    _ => post
                }).ToArray()
            };
            ReaderLiveCapture(catalog, deleted);
            BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            Assert.True(page.HasPendingReaderUpdate);
            Assert.Equal(4, page.CurrentThread!.PostCount);
            BooruComponentDispatcher.Wait(page.ShowReaderUpdatesAsync());
            Assert.Equal(5, page.CurrentThread!.PostCount);
            Assert.True(page.CurrentThread.Posts[page.CurrentThread.FindPostIndex("43002")].IsDeleted);

            // Follow on: a changed revision is applied without a click.
            BooruComponentDispatcher.Wait(page.SetFollowLiveAsync(true));
            Assert.True(page.FollowLive);
            ReaderLiveCapture(catalog, ReaderLiveSnapshot(profile.Path, 6) with { Posts = ReaderLiveSnapshot(profile.Path, 6).Posts.Select(post => post.PostId == "43002" ? post with { IsDeleted = true } : post).ToArray() });
            BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            Assert.Equal(6, page.CurrentThread!.PostCount);
            Assert.False(page.HasPendingReaderUpdate);
            BooruReviewTestPlatform.Resize(window, 906);
            ContextGestures.Settle(window);
            var heart = page.FindControl<ArchiveThreadFavoriteButton>("ArchiveReaderTitleFavorite")!;
            var title = page.FindControl<TrimTipTextBlock>("ArchiveReaderTitle")!;
            Assert.False(page.IsLargeReader);
            Assert.True(heart.IsEffectivelyVisible);
            Assert.Equal(24, heart.Bounds.Width, precision: 1);
            Assert.InRange(title.Bounds.Left - heart.Bounds.Right, 3, 5);
            BooruReviewTestPlatform.Resize(window, 1500);
            ContextGestures.Settle(window);

            // Follow off: the next change is only offered.
            BooruComponentDispatcher.Wait(page.SetFollowLiveAsync(false));
            ReaderLiveCapture(catalog, ReaderLiveSnapshot(profile.Path, 7));
            BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            Assert.Equal(6, page.CurrentThread!.PostCount);
            Assert.True(page.HasPendingReaderUpdate);

            // Turning follow on immediately applies the offered revision.
            BooruComponentDispatcher.Wait(page.SetFollowLiveAsync(true));
            Assert.Equal(7, page.CurrentThread!.PostCount);
            Assert.False(page.HasPendingReaderUpdate);

            // A deleted thread stops following and retains the last displayed snapshot.
            BooruComponentDispatcher.Wait(catalog.DeleteThreadsAsync(new[] { ReaderLiveThread }));
            BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            Assert.False(page.HasPendingReaderUpdate);
            Assert.False(page.FollowLive);
            Assert.Equal(7, page.CurrentThread!.PostCount);
            before = ReaderLiveCounters.Of(page);
            for (int i = 0; i < 5; i++) BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            Assert.Equal(before.Probes + 5, ReaderLiveCounters.Of(page).Probes);
            Assert.Equal(before.Reads, ReaderLiveCounters.Of(page).Reads);

            // The thread returns: whatever its new revision, it is read once; reopening it makes that revision the inspected one.
            ReaderLiveCapture(catalog, ReaderLiveSnapshot(profile.Path, 3));
            BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            Assert.Equal(before.Reads + 1, ReaderLiveCounters.Of(page).Reads);
            BooruComponentDispatcher.Wait(page.LoadThreadAsync(ReaderLiveThread));
            Assert.Equal(3, page.CurrentThread?.PostCount);
            before = ReaderLiveCounters.Of(page);
            BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            Assert.Equal(before.Probes + 1, ReaderLiveCounters.Of(page).Probes);
            Assert.Equal(before.Reads, ReaderLiveCounters.Of(page).Reads);
        });
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(false, false, 2)]
    [InlineData(true, false, 2)]
    [InlineData(false, true, 2)]
    public void ReaderLiveUpdateReusesPreparedTargetsOnlyForTheComparedSnapshots(bool follow, bool replaceDisplayed, int added)
    {
        using TempDirectory profile = new();
        ReaderLiveRun(profile.Path, (page, _, catalog) =>
        {
            const int oldCount = 300;
            ReaderLiveCapture(catalog, ReaderLiveSnapshot(profile.Path, oldCount));
            BooruComponentDispatcher.Wait(page.LoadThreadAsync(ReaderLiveThread));
            ArchivedThreadView displayed = page.CurrentThread!;
            var before = ReaderLiveCounters.Of(page);
            ReaderLiveCapture(catalog, ReaderLiveSnapshot(profile.Path, oldCount + added));
            BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            Assert.True(page.HasPendingReaderUpdate);
            Assert.Same(displayed, page.CurrentThread);

            if (replaceDisplayed)
            {
                // Simulate replacing just the displayed reference between comparison and adoption.
                // Here the new comparison baseline already contains the first of the offered posts.
                CapturedPost[] replacement = ReaderLiveSnapshot(profile.Path, oldCount + 1).Posts.ToArray();
                typeof(ArchivePage).GetField("_thread", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(page, new ArchivedThreadView(displayed.Summary with { PostCount = replacement.Length }, replacement));
            }
            if (follow) BooruComponentDispatcher.Wait(page.SetFollowLiveAsync(true));
            else BooruComponentDispatcher.Wait(page.ShowReaderUpdatesAsync());

            ArchivedThreadView current = page.CurrentThread!;
            Assert.Equal(oldCount + added, current.PostCount);
            Assert.Equal(before.Reads + 1, page.ReaderThreadReads);
            Assert.Equal(replaceDisplayed ? 302 : 0, page.ReaderUpdateTargetLookups);
            Assert.Equal(follow || replaceDisplayed ? "43301" : "43300", page.CurrentReaderPostId);
            Assert.False(page.HasPendingReaderUpdate);
            Assert.Equal("43300", ReaderThreadChanges.NewPostForRefresh(displayed, current, latest: false, out int baselineLookups));
            Assert.Equal(301, baselineLookups);
        });
    }

    [Fact]
    public void ReaderLiveUpdateCannotRestoreItsTargetAfterNavigationCancelsTheAdoption()
    {
        using TempDirectory profile = new();
        ReaderLiveRun(profile.Path, (page, window, catalog) =>
        {
            ResourceId nextId = new("4chan", "g", "53000");
            CapturedThreadSnapshot before = ReaderLiveSnapshot(profile.Path, 4);
            ReaderLiveCapture(catalog, before);
            ReaderLiveCapture(catalog, before with
            {
                Id = nextId, Url = "https://boards.4chan.org/g/thread/53000",
                Posts = [new("53000", 0, PostFieldPresence.Html, Html: "<p>Other thread</p>")]
            });
            BooruComponentDispatcher.Wait(page.LoadThreadAsync(ReaderLiveThread));
            BooruComponentDispatcher.Wait(page.FocusPostAsync("43001"));
            ReaderLiveCapture(catalog, ReaderLiveSnapshot(profile.Path, 5));
            BooruComponentDispatcher.Wait(page.CheckReaderUpdatesAsync());
            Assert.True(page.HasPendingReaderUpdate);

            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            page.BeforePassiveReaderContentAsync = () => { entered.TrySetResult(); return release.Task; };
            Task following = page.SetFollowLiveAsync(true);
            try
            {
                BooruComponentDispatcher.Wait(entered.Task);
                BooruComponentDispatcher.Wait(page.LoadThreadAsync(nextId));
                BooruComponentDispatcher.Wait(page.FocusPostAsync("53000"));
                var focus = window.FocusManager?.GetFocusedElement();
                var anchor = page.CurrentReaderAnchor;
                Assert.Equal("53000", anchor?.PostId);
                release.TrySetResult();
                BooruComponentDispatcher.Wait(following);
                Assert.Equal(nextId, page.CurrentThread!.Summary.Id);
                Assert.Equal("53000", page.CurrentReaderPostId);
                Assert.Equal(anchor, page.CurrentReaderAnchor);
                Assert.Same(focus, window.FocusManager?.GetFocusedElement());
                Assert.False(page.HasPendingReaderUpdate);
                Assert.Equal(0, page.ReaderUpdateTargetLookups);
            }
            finally { release.TrySetResult(); }
        });
    }

    private readonly record struct ReaderLiveCounters(long Polls, long Probes, long Reads, long HiddenSkips)
    {
        internal static ReaderLiveCounters Of(ArchivePage page) =>
            new(page.ReaderSummaryChecks, page.ReaderRevisionProbes, page.ReaderThreadReads, page.ReaderHiddenSkips);
    }

    private static CapturedThreadSnapshot ReaderLiveSnapshot(string profile, int count) => new(ReaderLiveThread,
        "https://boards.4chan.org/g/thread/43000", "Reader live delta", ThreadSourceState.Active, DateTimeOffset.UtcNow,
        Path.Combine(profile, "uncreated-media"), Enumerable.Range(43000, count).Select((post, index) => new CapturedPost(
            post.ToString(System.Globalization.CultureInfo.InvariantCulture), index, PostFieldPresence.All,
            Html: "<p>Saved post " + post + "</p>")).ToArray());

    private static void ReaderLiveCapture(ArchiveCatalog catalog, CapturedThreadSnapshot snapshot) =>
        BooruComponentDispatcher.Wait(catalog.CaptureAsync(snapshot));

    private static DispatcherTimer ReaderTimer(ArchivePage page) =>
        (DispatcherTimer)typeof(ArchivePage).GetField("_readerUpdateTimer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;

    // A shown window hosting the embedded reader; the test owns the clock (the two-second timer is stopped).
    private static void ReaderLiveRun(string profile, Action<ArchivePage, Window, ArchiveCatalog> test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable scope = AvaloniaLocator.EnterScope();
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(new DeadAffordanceGuard.RecordingCursorFactory());
        using ProfileLease lease = ProfileLease.Acquire(profile);
        ArchiveCatalog catalog = BooruComponentDispatcher.Wait(ArchiveCatalog.OpenAsync(profile, lease));
        ArchivePage page = new(token => ArchiveReader.OpenAsync(profile, token), (_, _) => Task.CompletedTask, _ => { })
        { CanFollowLive = _ => true };
        Window window = new() { Width = 1500, Height = 900, Content = page };
        try
        {
            page.IsReadable = true;
            page.IsAvailable = true;
            window.Show();
            ReaderTimer(page).Stop();
            test(page, window, catalog);
        }
        finally
        {
            page.EndLifetime();
            BooruComponentDispatcher.Wait(page.MediaLoadTask);
            BooruComponentDispatcher.Wait(page.ReaderVisibilityCatchUpTask);
            window.Close();
            BooruComponentDispatcher.Wait(catalog.DisposeAsync().AsTask());
        }
    });
}
