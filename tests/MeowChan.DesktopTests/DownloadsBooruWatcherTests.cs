using System.Collections;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;
using MeowChan.Secrets;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsBooruWatcherTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SegmentCountsVisitEachRawFindingOnceAndKeepTheSelectedSpecialCountBeforeWithdrawals()
    {
        const string source = "danbooru";
        DownloadsWatcherFinding[] findings = Enumerable.Range(1, 500)
            .Select(id => new DownloadsWatcherFinding(BooruPostKey.FromLegacy(source, id.ToString()), Now,
                (DownloadsWatcherFindingState)((id - 1) % 5))).ToArray();
        CountingFindings rows = new(findings);
        HashSet<BooruPostKey> withdrawn = [findings[0].Post, findings[1].Post, findings[3].Post];
        Span<int> counts = stackalloc int[7];

        Assert.Equal(100, MainWindow.CountWatcherFindings(rows, withdrawn, MainWindow.FindingFilter.Found, counts));
        Assert.Equal(500, rows.Reads);
        Assert.Equal(new[] { 497, 99, 99, 299, 99, 100, 100 }, counts.ToArray());

        Assert.Null(MainWindow.CountWatcherFindings(null, withdrawn, MainWindow.FindingFilter.Found, counts));
        Assert.Equal(0, MainWindow.CountWatcherFindings([], withdrawn, MainWindow.FindingFilter.Other, counts));
        Assert.All(counts.ToArray(), count => Assert.Equal(0, count));
        Assert.Equal(0, MainWindow.CountWatcherFindings([findings[4] with { State = (DownloadsWatcherFindingState)99 }],
            withdrawn, MainWindow.FindingFilter.Other, counts));
        Assert.Equal(new[] { 1, 0, 0, 1, 0, 0, 0 }, counts.ToArray());
    }

    private sealed class CountingFindings(DownloadsWatcherFinding[] rows) : IReadOnlyList<DownloadsWatcherFinding>
    {
        public int Reads { get; private set; }
        public int Count => rows.Length;
        public DownloadsWatcherFinding this[int index]
        {
            get
            {
                Reads++;
                return rows[index];
            }
        }

        public IEnumerator<DownloadsWatcherFinding> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void FilterDistinguishesUserPauseCheckRetryAndBlocking()
    {
        BooruWatcherView active = new("w", "sky", BooruWatcherStatus.Active, Now);
        DownloadsWatcherFilter Classify(BooruWatcherStatus status, DateTimeOffset? retry = null,
            bool missingGrant = false) =>
            DownloadsWatcherProjection.State(active with { Status = status }, retry, missingGrant);

        Assert.Equal(DownloadsWatcherFilter.Waiting, Classify(BooruWatcherStatus.Active));
        Assert.Equal(DownloadsWatcherFilter.Waiting, Classify(BooruWatcherStatus.Cooldown));
        Assert.Equal(DownloadsWatcherFilter.Checking, Classify(BooruWatcherStatus.Checking));
        Assert.Equal(DownloadsWatcherFilter.Paused, Classify(BooruWatcherStatus.Paused, Now.AddMinutes(2), missingGrant: true));
        Assert.Equal(DownloadsWatcherFilter.Blocked, Classify(BooruWatcherStatus.Cooldown, Now.AddMinutes(2)));
        Assert.Equal(DownloadsWatcherFilter.Blocked, Classify(BooruWatcherStatus.Error));
        Assert.Equal(DownloadsWatcherFilter.Blocked, Classify(BooruWatcherStatus.Active, missingGrant: true));
    }

    [Fact]
    public void SchedulerProjectionPreservesRetryAndBlocksAPausedCooldownWithoutClearingItsPause()
    {
        BooruUiHarness harness = new();
        DateTimeOffset now = harness.Clock.GetUtcNow();
        DateTimeOffset retry = now.AddMinutes(5);
        DanbooruWatcherStatus status = new("w", "sky", DanbooruWatcherState.Cooldown, DanbooruWatcherState.Paused,
            DanbooruWatcherActivity.Paused, now, now, null, retry, "provider-throttled", true, false, false, 0, null);
        BooruWatcherView watcher = BooruSchedulerWatcherPort.View(status, retry, stored: null);
        harness.Watchers.Seed(watcher);
        using BooruWatcherListModel model = new(harness.Watchers, harness.Clock);

        Assert.Equal(DownloadsWatcherFilter.Paused, DownloadsWatcherProjection.State(watcher, retry, false));
        Assert.Equal(retry, DownloadsWatcherProjection.RetryAt(watcher, now));
        Assert.Equal(BooruWatcherBlock.CoolingDown, model.CheckBlock(new(watcher)));
        harness.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(DownloadsWatcherProjection.RetryAt(watcher, harness.Clock.GetUtcNow()));
        Assert.Equal(BooruWatcherBlock.None, model.CheckBlock(new(watcher)));
        Assert.Equal(BooruWatcherStatus.Paused, watcher.Status);
        Assert.Empty(harness.Watchers.Calls);
    }

    [Fact]
    public void TimedPauseRetainsTheWatcherErrorThroughExpiry()
    {
        Assert.True(DanbooruWatcher.TryCreate("w-timed-error", "cat", Now, out DanbooruWatcher? active, out _));
        DanbooruWatcher checking = active! with { State = DanbooruWatcherState.Checking };
        DanbooruWatcher error = DanbooruWatcher.ApplyError(checking, "http-network", Now).Watcher;
        DateTimeOffset until = Now.AddHours(1);
        DanbooruWatcher paused = DanbooruWatcher.Pause(error, until).Watcher;
        Assert.Equal(until, paused.PauseUntilUtc);
        Assert.Equal(DanbooruWatcherState.Error, paused.State);
        Assert.Equal("http-network", paused.ErrorCode);

        DanbooruWatcher expired = DanbooruWatcher.ResumeExpiredPause(paused, until);
        Assert.Null(expired.PauseUntilUtc);
        Assert.Equal(DanbooruWatcherState.Error, expired.State);
        Assert.Equal("http-network", expired.ErrorCode);
    }

    [Fact]
    public void AnUnavailableSourceReportsItsRuntimeRetryAndItsStoredAutomaticDueTime()
    {
        DateTimeOffset retry = Now.AddMinutes(3);
        DanbooruWatcherCheckSummary check = new(DanbooruWatcherCheckKind.SourceUnavailable, Now, Now,
            0, 0, 0, 0, 0, 0, 0, "worker_unavailable", retry);
        DanbooruWatcherStatus status = new("w", "sky", DanbooruWatcherState.Active, DanbooruWatcherState.Active,
            DanbooruWatcherActivity.Scheduled, Now, Now, Now.AddHours(1), null, null, true, false, false, 0, check);
        BooruWatcherView watcher = BooruSchedulerWatcherPort.View(status, null, stored: null);

        Assert.Equal(retry, DownloadsWatcherProjection.RetryAt(watcher, Now));
        Assert.Equal(Now.AddHours(1), watcher.NextCheckAt);
        Assert.Null(DownloadsWatcherProjection.RetryAt(watcher, retry));
        Assert.Equal(BooruWatcherStatus.Checking, BooruSchedulerWatcherPort.View(status with
        { Activity = DanbooruWatcherActivity.QueuedForCheck }, null, stored: null).Status);
    }

    [Fact]
    public void AForegroundApprovalAloneDoesNotUnlockGelbooruWatchers()
    {
        BooruAccountStatus foreground = new(BooruAccountState.Ready, BooruAccountGrant.Foreground, false);
        string? Problem(BooruAccountStatus? status, string? failure = null) => BooruWatcherPresentation.AccountProblem(status, failure);
        Assert.Equal("downloads.watcher.accountRequired", Problem(foreground));
        Assert.Equal("downloads.watcher.accountRequired", Problem(null, "account_required"));
        Assert.Null(Problem(foreground with { Grants = BooruAccountGrant.Watcher }));
        Assert.Null(Problem(foreground with { Grants = BooruAccountGrant.Watcher | BooruAccountGrant.Foreground }));
        Assert.Equal("booru.accounts.locked", Problem(foreground with { State = BooruAccountState.StoreLocked, Grants = BooruAccountGrant.Watcher }));
        Assert.Equal("booru.accounts.rejected", Problem(foreground with { Grants = BooruAccountGrant.Watcher }, "http-403"));
    }

    [Fact]
    public void FindsByExactWatcherAndPostScopeAndCountsAnOriginalOnlyAfterTheLocalLink()
    {
        using TempDirectory directory = new();
        string original = Path.Combine(directory.Path, "present.png");
        File.WriteAllBytes(original, [1]);
        var first = new DownloadsWatcherKey("e926", BooruPostKey.DefaultInstance, "w1");
        var second = first with { WatcherId = "w2" };
        var foreign = first with { SourceId = "aibooru" };
        var otherInstance = first with { InstanceId = "other" };
        BooruPostRecord linked = Post(first, "7", BooruOriginalIntent.Linked, "asset-a", "w1", "w2") with { LocalPath = original };
        BooruPostRecord pending = Post(first, "8", BooruOriginalIntent.Requested, null, "w1") with { OriginalAwaitingAdmission = true };
        pending = pending with { Findings = [pending.Findings[0] with { FoundAtUtc = Now.AddMinutes(2) },
            new("other-watch", BooruFindingKind.Watcher, "w2", "same query", Now.AddMinutes(8))] };
        BooruPostRecord searchOnly = Post(first, "12", BooruOriginalIntent.None, null, "w1");
        searchOnly = searchOnly with { Findings = [searchOnly.Findings[0] with { Kind = BooruFindingKind.Search }] };
        BooruCatalogSnapshot catalog = new(2, [linked, pending,
            Post(first, "9", BooruOriginalIntent.Cancelled, null, "w1"),
            Post(first, "10", BooruOriginalIntent.None, null, "w1"),
            Post(first, "11", BooruOriginalIntent.Linked, "stale", "w1") with { LocalPath = Path.Combine(directory.Path, "missing.png") },
            Post(foreign, "7", BooruOriginalIntent.Linked, "asset-b", "w1"),
            Post(otherInstance, "7", BooruOriginalIntent.Linked, "asset-c", "w1"),
            Post(first, "13", BooruOriginalIntent.Linked, "asset-d", "w3"), searchOnly], []);

        DownloadsWatcherFindings details = DownloadsWatcherProjection.Findings(catalog, first)!;
        Assert.Equal((5, 1, 1, 1, 1, 1), (details.Hits, details.Count(DownloadsWatcherFindingState.Pending),
            details.Count(DownloadsWatcherFindingState.Cancelled), details.Count(DownloadsWatcherFindingState.Local),
            details.Count(DownloadsWatcherFindingState.LocalUnavailable), details.Count(DownloadsWatcherFindingState.Found)));
        Assert.Equal(new DownloadsWatcherFinding(pending.Identity, Now.AddMinutes(2), DownloadsWatcherFindingState.Pending), details.Rows[0]);
        Assert.Equal(new[] { "8", "10", "11", "7", "9" }, details.Rows.Select(row => row.Post.PostId));
        Assert.Equal(linked.Identity, Assert.Single(details.Rows, row => row.State == DownloadsWatcherFindingState.Local).Post);
        Assert.Equal("11", Assert.Single(details.Rows, row => row.State == DownloadsWatcherFindingState.LocalUnavailable).Post.PostId);
        Assert.Equal(Now.AddMinutes(8), DownloadsWatcherProjection.Findings(catalog, second)!.Rows[0].FoundAtUtc);
        Assert.Equal("aibooru", Assert.Single(DownloadsWatcherProjection.Findings(catalog, foreign)!.Rows).Post.SourceId);
        Assert.Equal("other", Assert.Single(DownloadsWatcherProjection.Findings(catalog, otherInstance)!.Rows).Post.InstanceId);
        File.Delete(original);
        Assert.Equal(0, DownloadsWatcherProjection.Findings(catalog, first)!.Count(DownloadsWatcherFindingState.Local));
        Assert.Null(DownloadsWatcherProjection.Findings(null, first));
    }

    [Fact]
    public void LatestLocalCopySkipsMissingAndHiddenOriginalsAndUsesExactWatcherScope()
    {
        using TempDirectory directory = new();
        var watcher = new DownloadsWatcherKey("danbooru", BooruPostKey.DefaultInstance, "w1");
        BooruPostRecord Original(DownloadsWatcherKey scope, string postId, int minute, bool exists = true)
        {
            string path = Path.Combine(directory.Path, postId + ".png");
            if (exists) File.WriteAllBytes(path, [1]);
            BooruPostRecord post = Post(scope, postId, BooruOriginalIntent.Linked, "asset-" + postId, scope.WatcherId);
            return post with
            {
                LocalPath = path,
                Post = post.Post with { Fields = BooruPostClaimPresence.Rating, Rating = BooruPostClaimRating.General },
                Findings = [post.Findings[0] with { FoundAtUtc = Now.AddMinutes(minute) }]
            };
        }

        BooruPostRecord older = Original(watcher, "10", 1);
        BooruPostRecord latest = Original(watcher, "11", 2);
        BooruPostRecord hidden = Original(watcher, "12", 3);
        hidden = hidden with { Post = hidden.Post with
            { Fields = BooruPostClaimPresence.Rating, Rating = BooruPostClaimRating.Explicit } };
        BooruPostRecord missing = Original(watcher, "13", 4, exists: false);
        BooruPostRecord unrelated = Original(watcher with { WatcherId = "w2" }, "14", 5);
        BooruPostRecord reserved = Original(watcher, "15", 6);
        var reservations = new MeowChan.Storage.LegacyTrashReservations();
        reservations.Add(directory.Path, "15.png", "");
        var catalog = new BooruCatalogSnapshot(1, [older, latest, hidden, missing, unrelated, reserved], []);
        var filter = new BooruContentFilter(1, new(BooruPostClaimRating.General, string.Empty, []));

        DownloadsWatcherFinding? LatestLocal() =>
            DownloadsWatcherProjection.Findings(catalog, watcher, filter, reserved: reservations)!.LatestLocal;

        Assert.Equal(latest.Identity, LatestLocal()?.Post);
        File.Delete(latest.LocalPath!);
        Assert.Equal(older.Identity, LatestLocal()?.Post);
        File.Delete(older.LocalPath!);
        Assert.Null(LatestLocal());
    }

    [Fact]
    public void DetailsRespectTheCurrentProfileContentRule()
    {
        var watcher = new DownloadsWatcherKey("danbooru", BooruPostKey.DefaultInstance, "w1");
        BooruPostRecord linked = Post(watcher, "7", BooruOriginalIntent.Linked, "asset-a", "w1");
        linked = linked with { Post = linked.Post with { Fields = BooruPostClaimPresence.Rating, Rating = BooruPostClaimRating.Explicit } };
        BooruCatalogSnapshot catalog = new(1, [linked], []);
        var filter = new BooruContentFilter(1, new(BooruPostClaimRating.General, string.Empty, []));
        DownloadsWatcherFindings details = DownloadsWatcherProjection.Findings(catalog, watcher, filter)!;
        Assert.Equal(0, details.Hits);
        Assert.Empty(details.Rows);
    }

    [Fact]
    public void ProblemsTabKeepsFindingsSelectedAndBulkRetryEnqueuesOnlyFailedOriginals() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false, Language = "en", ThreadPreviewPlacement = ThreadPreviewPlacement.Right,
            DownloadsInspectorDockWidth = 520
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        BooruUiHarness harness = new();
        harness.Watchers.Seed(BooruUiFixtures.Watcher("w", "sky", clock: harness.Clock));
        harness.Watchers.OnOpenFinding = (id, post) => id == "w" && post.PostId is "41" or "42";
        FakeBooruSearchPort search = new() { ProviderId = "e926", InstanceId = "fixture-instance" };
        BooruContentSettings rules = new(BooruPostClaimRating.General, string.Empty, []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new(1, rules)));
        session.BooruServices = new(search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { Content = content };
        await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;

        BooruCatalogStore catalog = new(profile.Path, session.ProfileLeaseForTests);
        BooruPostClaim post = new(search.ProviderId, "41", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General,
            RawRating: "s", InstanceId: search.InstanceId);
        Record("41", BooruOriginalIntent.None);
        Record("42", BooruOriginalIntent.None);
        Record("43", BooruOriginalIntent.Cancelled);
        for (int id = 44; id <= 180; id++)
        {
            string postId = id.ToString();
            string path = Path.Combine(profile.Path, postId + ".png");
            File.WriteAllBytes(path, BooruUiFixtures.Png(1));
            Record(postId, BooruOriginalIntent.None);
            using var admission = session.ProfileLeaseForTests.Admission.EnterStoreWriter();
            catalog.LinkLocalAssetAdmitted(new BooruPostKey(search.ProviderId, search.InstanceId, postId), "asset-" + postId, path, admission);
        }
        for (int id = 181; id <= 231; id++) Record(id.ToString(), BooruOriginalIntent.Requested);
        window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab");
        ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
        TabControl tabs = window.FindControl<TabControl>("InspectorPreviewTabs")!;
        TabItem findingsTab = window.FindControl<TabItem>("InspectorMediaTab")!;
        TabItem problemsTab = window.FindControl<TabItem>("InspectorProblemsTab")!;
        ListBox findings = window.FindControl<ListBox>("DownloadsWatcherFindingGrid")!;
        await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 1, "watcher list");
        watchers.SelectedIndex = 0;
        tabs.SelectedItem = findingsTab;
        await BooruTestSupport.WaitAsync(() => findings.ItemCount == 191, "clean findings");
        Assert.False(problemsTab.IsEffectivelyVisible);

        SetIntent("41", BooruOriginalIntent.NotAdmitted);
        SetIntent("42", BooruOriginalIntent.NotAdmitted);
        harness.Queue.RaiseLocalStatesChanged();
        await BooruTestSupport.WaitAsync(() => problemsTab.IsEffectivelyVisible, "problems from the failed findings");
        Assert.Equal(Texts.T("detail.problemsTab", 2), AutomationProperties.GetName(problemsTab));
        Assert.Equal("2", window.FindControl<TextBlock>("InspectorProblemsTabCount")!.Text);
        window.UpdateLayout();
        Assert.InRange(window.FindControl<Control>("InspectorLayout")!.Bounds.Width, 519, 521);
        Assert.Null(window.FindControl<Control>("InspectorProblemsChip"));
        TextBlock progress = window.FindControl<TextBlock>("InspectorCondensedStatistics")!;
        Assert.True(progress.IsEffectivelyVisible);
        Assert.Equal("137/191", progress.Text);
        Assert.False(Assert.Single(progress.TextLayout.TextLines).HasCollapsed);
        Assert.Same(findingsTab, tabs.SelectedItem);

        harness.Queue.OnRetry = id =>
        {
            SetIntent(id, BooruOriginalIntent.Requested);
            harness.Queue.RaiseLocalStatesChanged();
            return Task.FromResult(new BooruLoadResult(BooruLoadStatus.Queued));
        };
        ContextGestures.KeyStroke(findingsTab, Key.Left, PhysicalKey.ArrowLeft);
        window.UpdateLayout();
        Assert.Same(problemsTab, tabs.SelectedItem);
        Assert.True(problemsTab.IsFocused);
        Button retry = window.FindControl<Button>("InspectorMediaRetryButton")!;
        Assert.True(retry.IsEffectivelyVisible && retry.IsEnabled);
        ListBox problems = window.FindControl<ListBox>("InspectorProblemList")!;
        Assert.Equal(3, problems.ItemCount);
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !problemsTab.IsEffectivelyVisible && harness.Queue.Retries.Count == 2,
            "both retries admitted and the problems tab removed");
        Assert.Equal(new[] { "41", "42" }, harness.Queue.Retries.Order(StringComparer.Ordinal));
        Assert.Same(window.FindControl<TabItem>("InspectorInfoTab"), tabs.SelectedItem);

        void Record(string id, BooruOriginalIntent intent) => catalog.RecordObservation(post with { PostId = id },
            Now, BooruFindingKind.Watcher, "w", "sky", _ => intent);
        void SetIntent(string id, BooruOriginalIntent intent) =>
            catalog.SetOriginalIntent(new BooruPostKey(search.ProviderId, search.InstanceId, id), intent);
    });

    [Fact]
    public void ReenteringTheWatcherTabDoesNotInvalidateItsOwnBlockedScan() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        BooruUiHarness harness = new();
        harness.Watchers.Seed(BooruUiFixtures.Watcher("one", "sky", clock: harness.Clock),
            BooruUiFixtures.Watcher("two", "landscape", clock: harness.Clock));
        BooruContentSettings settings = new(BooruPostClaimRating.General, string.Empty, []);
        session.BooruServices = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
        {
            Content = new(new(BooruContentProfileState.Ready, settings, new(1, settings)))
        };
        await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;

        TabControl tabs = window.FindControl<TabControl>("DownloadsTabs")!;
        TabItem watcherTab = window.FindControl<TabItem>("BooruWatchersTab")!;
        object threads = tabs.SelectedItem!;
        ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
        var reading = typeof(MainWindow).GetField("_readingDownloadsWatcherDetails", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var details = typeof(MainWindow).GetField("_downloadsWatcherDetails", BindingFlags.Instance | BindingFlags.NonPublic)!;
        bool IsReading() => (bool)reading.GetValue(window)!;
        int scans = 0;
        window.BeforeDownloadsWatcherScanForTests = () => Interlocked.Increment(ref scans);
        tabs.SelectedItem = watcherTab;
        await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 2, "the watcher rows");
        Assert.Null(watchers.SelectedItem);
        Assert.Equal(0, Volatile.Read(ref scans));
        watchers.SelectedIndex = 0;
        await BooruTestSupport.WaitAsync(() => Volatile.Read(ref scans) > 0 && !IsReading(), "the initial selection scan");
        object selected = watchers.SelectedItem!;
        tabs.SelectedItem = threads;
        Volatile.Write(ref scans, 0);

        using ManualResetEventSlim release = new();
        try
        {
            window.BeforeDownloadsWatcherScanForTests = () =>
            {
                if (Interlocked.Increment(ref scans) == 1 && !release.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("The test did not release the watcher scan.");
            };
            tabs.SelectedItem = watcherTab;
            await BooruTestSupport.WaitAsync(() => Volatile.Read(ref scans) > 0, "the retained selection scan");
            Assert.Same(selected, watchers.SelectedItem);
            Assert.True(IsReading());
            release.Set();
            await BooruTestSupport.WaitAsync(() => !IsReading(), "the completed reentry scan");
            Assert.Equal(1, Volatile.Read(ref scans));
            // The new selection reads this change before the coalesced list update runs.
            harness.Queue.RaiseLocalStatesChanged();
            watchers.SelectedIndex = 1;
            await BooruTestSupport.WaitAsync(() => Volatile.Read(ref scans) > 1 && !IsReading()
                && details.GetValue(window) != null, "the published details of the new selection");
            Assert.Equal(2, Volatile.Read(ref scans));

            harness.Queue.RaiseLocalStatesChanged();
            await BooruTestSupport.WaitAsync(() => Volatile.Read(ref scans) > 2 && !IsReading(), "a subsequent local change");
            Assert.Equal(3, Volatile.Read(ref scans));
        }
        finally
        {
            release.Set();
            window.BeforeDownloadsWatcherScanForTests = null;
        }
    });

    [Fact]
    public void OpenFindingsRefreshOnRuleChangeAndClearWhenTheirSourceIsReplaced() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        BooruUiHarness harness = new();
        harness.Watchers.Seed(BooruUiFixtures.Watcher("w", "sky", clock: harness.Clock),
            BooruUiFixtures.Watcher("w-other", "landscape", clock: harness.Clock));
        FakeBooruSearchPort search = new() { ProviderId = "e926", InstanceId = "fixture-instance" };
        BooruContentProfileSnapshot Rules(BooruPostClaimRating maximum, int revision)
        {
            BooruContentSettings settings = new(maximum, string.Empty, []);
            return new(BooruContentProfileState.Ready, settings, new(revision, settings));
        }
        BooruWorkspaceContent content = new(Rules(BooruPostClaimRating.Questionable, 1));
        session.BooruServices = new(search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { Content = content };
        await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;

        BooruCatalogStore catalog = new(profile.Path, session.ProfileLeaseForTests);
        BooruPostClaim allowed = new(search.ProviderId, "41", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General,
            RawRating: "s", InstanceId: search.InstanceId);
        catalog.RecordObservation(allowed, Now, BooruFindingKind.Watcher, "w", "sky");
        catalog.RecordObservation(allowed with { PostId = "42", Rating = BooruPostClaimRating.Questionable, RawRating = "q" },
            Now.AddMinutes(1), BooruFindingKind.Watcher, "w", "sky");
        catalog.RecordObservation(allowed with { PostId = "43", InstanceId = BooruPostKey.DefaultInstance },
            Now.AddMinutes(2), BooruFindingKind.Watcher, "w", "sky");
        catalog.RecordObservation(allowed with { PostId = "44" }, Now.AddMinutes(3),
            BooruFindingKind.Watcher, "w-other", "landscape");

        window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
        ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
        ListBox findings = window.FindControl<ListBox>("DownloadsWatcherFindingGrid")!;
        FieldInfo revisionField = typeof(MainWindow).GetField("_downloadsWatcherNavigationRevision", BindingFlags.Instance | BindingFlags.NonPublic)!;
        long NavigationRevision() => (long)revisionField.GetValue(window)!;
        await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 2, "the scoped e926 watchers");
        watchers.SelectedIndex = 1;
        window.FindControl<TabControl>("InspectorPreviewTabs")!.SelectedItem = window.FindControl<TabItem>("InspectorMediaTab")!;
        await BooruTestSupport.WaitAsync(() => findings.SelectedItem is InspectorKeyedMediaItem
            { Key.PostId: "44" }, "the other watcher's detail projection");
        long otherWatcherRevision = NavigationRevision();
        watchers.SelectedIndex = 0;
        long requestedWatcherRevision = NavigationRevision();
        Assert.NotEqual(otherWatcherRevision, requestedWatcherRevision);
        await BooruTestSupport.WaitAsync(() => findings.ItemCount == 2, "both visible findings of the exact instance");
        Assert.Equal("42", Assert.IsType<InspectorKeyedMediaItem>(findings.SelectedItem).Key.PostId);
        Assert.Equal(requestedWatcherRevision, NavigationRevision());
        window.UpdateLayout();
        ListBoxItem olderFinding = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(1));
        olderFinding.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Assert.Equal("41", Assert.IsType<InspectorKeyedMediaItem>(findings.SelectedItem).Key.PostId);
        Assert.NotEqual(requestedWatcherRevision, NavigationRevision());
        Assert.Equal(0, search.Requests);

        content.Publish(Rules(BooruPostClaimRating.General, 2));
        await BooruTestSupport.WaitAsync(() => findings.ItemCount == 1, "the open list narrowed by the new rules");
        Assert.Equal("41", Assert.IsType<InspectorKeyedMediaItem>(findings.SelectedItem).Key.PostId);
        Assert.Single(findings.Items.OfType<InspectorKeyedMediaItem>(), item => item.Finding.State == DownloadsWatcherFindingState.Found);

        session.BooruServices = new BooruUiHarness().Services;
        typeof(MainWindow).GetMethod("OnBooruChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
        await BooruTestSupport.WaitAsync(() => findings.ItemCount == 0 && !findings.IsEffectivelyVisible, "source replacement cleared the detail");
        olderFinding.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Assert.Equal(0, search.Requests);
        Assert.Empty(harness.Queue.Loads);
    });

    [Theory]
    [InlineData(null)]
    [InlineData("pause")]
    [InlineData("other watcher")]
    public void LocalFindingsRememberTheVisibleSnapshotAcrossVisits(string? focusDuringArrival) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        BooruWatcherVisitKey watcher = new("e926", "fixture-instance", "w-original");
        const string otherWatcher = "w-other";
        IInputElement? arrivalFocus = null;

        await OpenVisitAsync(Rules(null, 0), async (window, session, catalog, content, harness) =>
        {
            for (int id = 10; id < 20; id++)
                Observe(catalog, watcher, id.ToString(System.Globalization.CultureInfo.InvariantCulture), Now.AddMinutes(id));
            Observe(catalog, watcher, "90", Now, BooruPostClaimRating.Questionable);
            harness.Queue.RaiseLocalStatesChanged();
            TabControl tabs = window.FindControl<TabControl>("InspectorPreviewTabs")!;
            TabItem info = window.FindControl<TabItem>("InspectorInfoTab")!;
            TabItem findingsTab = window.FindControl<TabItem>("InspectorMediaTab")!;
            tabs.SelectedItem = findingsTab;
            ListBox findingGrid = window.FindControl<ListBox>("DownloadsWatcherFindingGrid")!;
            WorkspaceEmptyState empty = window.FindControl<WorkspaceEmptyState>("DownloadsWatcherFindingsEmpty")!;
            TextBlock notice = window.FindControl<TextBlock>("DownloadsWatcherVisitNotice")!;
            await BooruTestSupport.WaitAsync(() => ReferenceEquals(tabs.SelectedItem, findingsTab)
                && empty.IsEffectivelyVisible && findingGrid.ItemCount == 0
                && empty.Sentence?.Text?.StartsWith(Texts.T("downloads.watcher.noFindings"), StringComparison.Ordinal) == true,
                "unconfirmed rules produced no available findings");
            Assert.False(notice.IsEffectivelyVisible);
            Assert.False(History(session, watcher).HasVisited);
            window.Width = 1920;
            await BooruTestSupport.WaitAsync(() => window.FindControl<Grid>("InspectorLayout")!.Bounds.Width >= 560,
                "a wide inspector without findings");
            Assert.True(window.FindControl<ComboBox>("DownloadsWatcherStateFilter")!.IsEffectivelyVisible);
            Assert.False(window.FindControl<Panel>("DownloadsWatcherStateFilterHost")!.Children.OfType<WorkspaceSegments>().Single().IsVisible);
            window.Width = 1440;

            tabs.SelectedItem = info;
            await BooruTestSupport.WaitAsync(() => window.FindControl<ScrollViewer>("DownloadsWatcherInspector")!.IsEffectivelyVisible,
                "the Info tab before closing and reopening the inspector");
            window.FindControl<Button>("InspectorCloseButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            int priorReads = session.BooruCatalogReads;
            content.Publish(Rules(BooruPostClaimRating.General, 1));
            await BooruTestSupport.WaitAsync(() => session.BooruCatalogReads > priorReads, "closed inspector refreshed its data");
            Assert.False(History(session, watcher).HasVisited);
            ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
            window.UpdateLayout();
            ListBoxItem selected = Assert.IsType<ListBoxItem>(watchers.ContainerFromIndex(watchers.SelectedIndex));
            Assert.True(selected.Focus(NavigationMethod.Tab));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            await BooruTestSupport.WaitAsync(() => window.FindControl<Button>("DownloadsWatcherCheck")!.IsFocused,
                "Enter on the watcher row opened details and moved focus into the inspector");
            Assert.False(History(session, watcher).HasVisited);
            tabs.SelectedItem = findingsTab;
            await BooruTestSupport.WaitAsync(() => History(session, watcher).PostIds.Count == 10,
                "the first visible findings count persisted the whole allowed snapshot");
            Assert.False(notice.IsEffectivelyVisible);
            Assert.False(window.FindControl<ToggleButton>("DownloadsWatcherNewFindings")!.IsEffectivelyVisible);
            Assert.Equal(10, findingGrid.ItemCount);
            Assert.Contains("10", History(session, watcher).PostIds);
            Assert.DoesNotContain("90", History(session, watcher).PostIds);

            Observe(catalog, watcher, "8", Now.AddYears(-1));
            Observe(catalog, watcher, "11", Now.AddYears(1));
            harness.Queue.RaiseLocalStatesChanged();
            await BooruTestSupport.WaitAsync(() => findingGrid.ItemCount == 11,
                "the first visit followed a live arrival while remaining neutral");
            Assert.DoesNotContain("8", History(session, watcher).PostIds);
        });

        await OpenVisitAsync(Rules(BooruPostClaimRating.General, 1), async (window, session, catalog, content, harness) =>
        {
            ToggleButton onlyNew = window.FindControl<ToggleButton>("DownloadsWatcherNewFindings")!;
            TextBlock label = window.FindControl<TextBlock>("DownloadsWatcherNewFindingsText")!;
            ListBox findings = window.FindControl<ListBox>("DownloadsWatcherFindingGrid")!;
            await BooruTestSupport.WaitAsync(() => onlyNew.IsEffectivelyVisible
                && label.Text == Texts.T("downloads.watcher.visit.onlyNew", 1) && findings.ItemCount == 11,
                "only the newly observed opaque post is new after reopening");
            Assert.Equal(label.Text, AutomationProperties.GetName(onlyNew));
            Assert.Equal(Texts.T("downloads.watcher.visit.onlyNewHint"), AutomationProperties.GetHelpText(onlyNew));
            if (focusDuringArrival is not null)
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Assert.NotNull(arrivalFocus);
                Assert.Same(arrivalFocus, window.FocusManager?.GetFocusedElement());
            }
            else
                await BooruTestSupport.WaitAsync(() => onlyNew.IsFocused, "the route from Booru focused the new-findings filter");
            Assert.False(onlyNew.IsChecked ?? false);
            Assert.Equal("8", Assert.IsType<InspectorKeyedMediaItem>(findings.Items[0]).Key.PostId);
            Assert.Contains(findings.Items.Cast<InspectorKeyedMediaItem>(), row => row.Key.PostId == "10");
            var stateFilter = window.FindControl<SelectingItemsControl>("DownloadsWatcherStateFilter")!;
            var all = Assert.IsType<CountedPopupOption>(stateFilter.Items[(int)MainWindow.FindingFilter.All]);
            var other = Assert.IsType<CountedPopupOption>(stateFilter.Items[(int)MainWindow.FindingFilter.Other]);
            string total = 11.ToString("N0", Texts.Culture);
            Assert.Equal(total, all.Count);
            Assert.Equal(total, other.Count);

            onlyNew.IsChecked = true;
            onlyNew.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            DownloadsWatcherFinding added = Assert.Single(findings.Items.Cast<InspectorKeyedMediaItem>()).Finding;
            Assert.Equal(("8", DownloadsWatcherFindingState.Found), (added.Post.PostId, added.State));
            Assert.Equal(total, all.Count);
            Assert.Equal(total, other.Count);
            await BooruTestSupport.WaitAsync(() => History(session, watcher).PostIds.Contains("8"), "new finding committed");
            Assert.DoesNotContain("90", History(session, watcher).PostIds);

            content.Publish(Rules(BooruPostClaimRating.Questionable, 2));
            await BooruTestSupport.WaitAsync(() => findings.ItemCount == 2 && History(session, watcher).PostIds.Contains("90"),
                "previously filtered finding becomes available under the new rule");
            Assert.Equal(Texts.T("downloads.watcher.visit.onlyNew", 2), label.Text);

            BooruWatcherVisitKey replacement = watcher with { WatcherId = "w-replacement" };
            if (focusDuringArrival == "other watcher")
                await harness.Watchers.RemoveAsync(otherWatcher, CancellationToken.None);
            await harness.Watchers.RemoveAsync(watcher.WatcherId, CancellationToken.None);
            harness.Watchers.Seed(BooruUiFixtures.Watcher(replacement.WatcherId, "sky", clock: harness.Clock));
            Observe(catalog, replacement, "8", Now);
            harness.Watchers.RaiseChanged();
            ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
            await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 1 && watchers.SelectedItem is null,
                "the removed watcher is no longer selected");
            Assert.False(History(session, replacement).HasVisited);
            watchers.SelectedIndex = 0;
            TextBlock notice = window.FindControl<TextBlock>("DownloadsWatcherVisitNotice")!;
            await BooruTestSupport.WaitAsync(() => History(session, replacement).HasVisited,
                "a replacement watcher of the same search starts its own visit history");
            Assert.False(notice.IsEffectivelyVisible);
            Assert.Equal("8", Assert.Single(History(session, replacement).PostIds));
        }, routeFromBooru: true);

        async Task OpenVisitAsync(BooruContentProfileSnapshot initial,
            Func<MainWindow, DesktopSessionHost, BooruCatalogStore, BooruWorkspaceContent, BooruUiHarness, Task> scenario,
            bool routeFromBooru = false)
        {
            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
            BooruUiHarness harness = new();
            harness.Watchers.Seed(BooruUiFixtures.Watcher(watcher.WatcherId, "sky", clock: harness.Clock));
            bool otherRow = routeFromBooru && focusDuringArrival == "other watcher";
            if (otherRow)
                harness.Watchers.Seed(BooruUiFixtures.Watcher(otherWatcher, "clouds", clock: harness.Clock));
            BooruWorkspaceContent content = new(initial);
            FakeBooruSearchPort search = new() { ProviderId = watcher.SourceId, InstanceId = watcher.InstanceId };
            session.BooruServices = new(search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { Content = content };
            await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;
            window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
            ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
            await BooruTestSupport.WaitAsync(() => watchers.ItemCount == (otherRow ? 2 : 1), "the scoped watchers are available");
            BooruCatalogStore catalog = new(profile.Path, session.ProfileLeaseForTests);
            Assert.False(History(session, watcher).PostIds.Contains("8"));
            if (routeFromBooru)
            {
                window.FindControl<Button>("BooruNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => window.BooruPageForTests is { IsEffectivelyVisible: true }, "opened Booru");
                BooruPage page = window.BooruPageForTests!;
                await page.SearchTabsReady;
                Assert.True(await page.View.ShowWatcherAsync(search, watcher.WatcherId, () => true));
                Button showFindings = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == BooruWorkbenchView.WatcherFindingsPrefix + watcher.WatcherId);
                showFindings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (focusDuringArrival is not null)
                {
                    window.UpdateLayout();
                    Control focus = otherRow
                        ? Assert.IsType<ListBoxItem>(watchers.ContainerFromIndex(1 - watchers.SelectedIndex))
                        : window.FindControl<Button>("DownloadsWatcherPause")!;
                    object? selected = watchers.SelectedItem;
                    Assert.True(focus.Focus(NavigationMethod.Unspecified));
                    Assert.Same(selected, watchers.SelectedItem);
                    arrivalFocus = focus;
                }
            }
            else watchers.SelectedIndex = 0;
            await scenario(window, session, catalog, content, harness);
        }

        static BooruWatcherVisitBaseline History(DesktopSessionHost session, BooruWatcherVisitKey key) =>
            session.ReadBooruWatcherVisit(key, CancellationToken.None)!;

        static BooruContentProfileSnapshot Rules(BooruPostClaimRating? maximum, int revision)
        {
            BooruContentSettings settings = new(maximum, string.Empty, []);
            return new(maximum is null ? BooruContentProfileState.Missing : BooruContentProfileState.Ready, settings, new(revision, settings));
        }

        static void Observe(BooruCatalogStore catalog, BooruWatcherVisitKey key, string postId, DateTimeOffset at,
            BooruPostClaimRating rating = BooruPostClaimRating.General) =>
            catalog.RecordObservation(new(key.SourceId, postId, BooruPostClaimPresence.Rating, Rating: rating,
                InstanceId: key.InstanceId), at, BooruFindingKind.Watcher, key.WatcherId, "sky");
    });

    [Fact]
    public void ReclassifiedPendingFindingsRetireOpenInspectorRowsAndWatcherLinks() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        const string watcherId = "w-cat";
        using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
        {
            lease.Admission.CompleteStartup();
            using ProfileAdmissionToken writer = lease.Admission.EnterStoreWriter();
            new BooruContentProfileStore(lease).SaveAdmitted(new(BooruPostClaimRating.General, "", []), 0, writer);
            Assert.True(DanbooruWatcher.TryCreate(watcherId, "cat", Now, out DanbooruWatcher? watcher, out _));
            new BooruCatalogStore(profile.Path, lease).UpsertWatcher(DanbooruWatcherRecordMapper.ToRecord(
                DanbooruWatcher.Pause(watcher!).Watcher));
        }

        using DanbooruStub stub = new();
        using DanbooruTestBinding fixture = new(stub);
        BooruProviderBinding binding = new(fixture.Source, fixture.Services, fixture.Transport, fixture.Policy,
            fixture.Binding.GetWorkerAsync, fixture.Binding.IsEnabled) { PluginId = "meowchan.official.danbooru" };
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"))
        {
            BooruBindingForTests = () => binding
        };
        await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
        await BooruTestSupport.WaitAsync(() => session.BooruComposition is { } source && source.WatcherHost.Recovery.IsCompleted,
            "Booru watcher startup");
        BooruSessionComposition composition = Assert.IsType<BooruSessionComposition>(session.BooruComposition);
        BooruWorkspaceContent content = Assert.IsType<BooruWorkspaceContent>(session.BooruContent);
        BooruContentProfileSnapshot before = content.Snapshot;
        // A second store on the same lease writes the durable observations the open surfaces will read.
        BooruCatalogStore catalog = new(profile.Path, session.ProfileLeaseForTests);
        BooruPostClaim general = new("danbooru", "41", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g");
        foreach (string id in new[] { "40", "41", "42", "43" })
            catalog.RecordObservation(general with { PostId = id }, Now.AddSeconds(int.Parse(id)), BooruFindingKind.Watcher, watcherId, "cat",
                _ => BooruOriginalIntent.Requested);

        window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
        ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
        ListBox findings = window.FindControl<ListBox>("DownloadsWatcherFindingGrid")!;
        await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 1, "the paused watcher");
        watchers.SelectedIndex = 0;
        window.FindControl<TabControl>("InspectorPreviewTabs")!.SelectedItem = window.FindControl<TabItem>("InspectorMediaTab")!;
        await BooruTestSupport.WaitAsync(() => findings.ItemCount == 4 && findings.ContainerFromIndex(0) is { IsEffectivelyVisible: true },
            "the four pending findings and the first inspector tile");
        Assert.Equal("43", Assert.IsType<InspectorKeyedMediaItem>(findings.SelectedItem).Key.PostId);
        Assert.True(Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(0)).Focus(NavigationMethod.Tab));

        await ReclassifyAsync("43");
        await BooruTestSupport.WaitAsync(() => findings.ItemCount == 3 && findings.ContainerFromIndex(0) is { IsKeyboardFocusWithin: true },
            "the inspector to drop the newly blocked finding and focus the nearest tile");
        Assert.Equal(new[] { "42", "41", "40" }, findings.Items.Cast<InspectorKeyedMediaItem>().Select(row => row.Key.PostId));
        Assert.Equal("42", Assert.IsType<InspectorKeyedMediaItem>(findings.SelectedItem).Key.PostId);
        Assert.All(findings.Items.OfType<InspectorKeyedMediaItem>(), item => Assert.Equal(DownloadsWatcherFindingState.Pending, item.Finding.State));

        Button openBooru = window.FindControl<Button>("DownloadsWatcherOpenBooru")!;
        Assert.Equal(Texts.T("downloads.watcher.openBooru"), Assert.IsType<GalleryToolbarActionContent>(openBooru.Content).Text);
        Button downloadsCheck = window.FindControl<Button>("DownloadsWatcherCheck")!;
        Assert.Equal(Texts.T("booru.ui.watcher.checkNow"), Assert.IsType<GalleryToolbarActionContent>(downloadsCheck.Content).Text);
        ContextGestures.Click(openBooru);
        await BooruTestSupport.WaitAsync(() => window.BooruPageForTests is { IsEffectivelyVisible: true } booru
            && booru.Model.Watchers.View.Rows.Any(row => row.Watcher.LatestPostId == "42"), "the scoped watcher card and its latest finding");
        ContextGestures.Settle(window);
        BooruPage page = Assert.IsType<BooruPage>(window.BooruPageForTests);
        Button CardAction(string prefix) => Assert.Single(page.GetVisualDescendants().OfType<Button>(),
            button => button.Name == prefix + watcherId && button.IsEffectivelyVisible);
        TextBlock? LatestFinding(string id) => page.GetVisualDescendants().OfType<TextBlock>()
            .SingleOrDefault(item => item.IsEffectivelyVisible && item.Text == Texts.T("booru.ui.watcher.latest", id));
        Border WatcherCard() => Assert.Single(page.GetVisualDescendants().OfType<Border>(),
            card => card.Name == "BooruWatcher:" + watcherId && card.IsEffectivelyVisible);
        Assert.Equal(Texts.T("downloads.watcher.runSearch"), CardAction(BooruWorkbenchView.WatcherSearchPrefix).Content);
        Assert.NotEqual(Assert.IsType<GalleryToolbarActionContent>(openBooru.Content).Text, CardAction(BooruWorkbenchView.WatcherSearchPrefix).Content);
        Assert.Equal(Texts.T("downloads.watcher.viewFindings"), CardAction(BooruWorkbenchView.WatcherFindingsPrefix).Content);
        TextBlock footer = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(),
            item => item.Name == BooruWorkbenchView.LinkNoteName);
        ContextMenu actions = OpenBooruWatcherCardMenu(page, watcherId);
        MenuItem booruCheck = WatcherMenuItem(actions, BooruWorkbenchView.MenuCheck);
        string checkText = Assert.IsType<GalleryToolbarActionContent>(downloadsCheck.Content).Text;
        Assert.Equal(checkText, booruCheck.Header);
        Assert.Equal(checkText, AutomationProperties.GetName(booruCheck));
        MenuItem copy = WatcherMenuItem(actions, BooruWorkbenchView.MenuCopyLink);
        ContextGestures.Click(copy);
        await BooruTestSupport.WaitAsync(() => footer.IsEffectivelyVisible, "the copy confirmation");
        Assert.Equal("https://danbooru.donmai.us/posts/42", await window.Clipboard!.TryGetTextAsync());
        Assert.Equal(Texts.T("booru.media.copied"), footer.Text);

        actions = OpenBooruWatcherCardMenu(page, watcherId);
        MenuItem retiredCopy = WatcherMenuItem(actions, BooruWorkbenchView.MenuCopyLink);
        var oldCopyCommand = Assert.IsAssignableFrom<System.Windows.Input.ICommand>(retiredCopy.Command);
        Assert.True(oldCopyCommand.CanExecute(retiredCopy.CommandParameter));
        Assert.True(retiredCopy.Focus(NavigationMethod.Tab));
        Border oldCard = WatcherCard();
        bool closedBeforeDetach = false;
        actions.Closed += (_, _) =>
        {
            closedBeforeDetach = oldCard.Parent is Panel panel && panel.Children.Contains(oldCard) && oldCard.IsAttachedToVisualTree();
            // A queued notification can reach the renderer while the old popup is closing.
            page.View.RefreshWatcherPresentation();
            BooruComponentDispatcher.DrainJobs(DispatcherPriority.Send);
        };
        await ReclassifyAsync("42");
        await BooruTestSupport.WaitAsync(() => !actions.IsOpen && LatestFinding("41") is not null && WatcherCard().IsKeyboardFocusWithin,
            "the old popup to close, the new finding to publish and focus to return to the watcher card");
        Assert.True(closedBeforeDetach);
        Assert.False(oldCard.IsAttachedToVisualTree());
        Assert.False(oldCopyCommand.CanExecute(retiredCopy.CommandParameter));
        BooruWatcherView refreshed = Assert.Single(page.Model.Watchers.View.Rows).Watcher;
        Assert.Equal((2, "41"), (refreshed.HitCount, refreshed.LatestPostId));
        Assert.Null(LatestFinding("42"));
        Assert.DoesNotContain("42", footer.Text!);
        Assert.Same(before, content.Snapshot);
        actions = OpenBooruWatcherCardMenu(page, watcherId);
        ContextGestures.Click(WatcherMenuItem(actions, BooruWorkbenchView.MenuCopyLink));
        await BooruCompositionHostTests.WaitAsync(
            async () => await window.Clipboard!.TryGetTextAsync() == "https://danbooru.donmai.us/posts/41",
            "the copy of the new latest finding");

        Assert.True(Assert.IsType<TextBlock>(LatestFinding("41")).Focus(NavigationMethod.Tab));
        await ReclassifyAsync("41");
        await BooruTestSupport.WaitAsync(() => LatestFinding("40") is not null && CardAction(BooruWorkbenchView.WatcherSearchPrefix).IsFocused,
            "the card to show the last allowed finding and focus its search action after losing the focused link");
        Assert.Null(LatestFinding("41"));

        BooruContentSettings stricter = before.Settings with { GlobalBlacklist = "rating:g" };
        content.Publish(new(BooruContentProfileState.Ready, stricter, new(before.Revision + 1, stricter)));
        await BooruTestSupport.WaitAsync(() => !page.GetVisualDescendants().OfType<Button>()
            .Any(button => button.Name == BooruWorkbenchView.WatcherCopyPrefix + watcherId), "content rules to retire the remaining action");
        actions = OpenBooruWatcherCardMenu(page, watcherId, useContextMenu: true);
        Assert.DoesNotContain(actions.Items.OfType<MenuItem>(), item => Equals(item.Tag, BooruWorkbenchView.MenuCopyLink));
        actions.Close();
        Assert.Equal(Texts.T("booru.media.copied"), footer.Text);
        Assert.Empty(stub.Requests);

        async Task ReclassifyAsync(string id)
        {
            BooruPostClaim explicitRating = general with { PostId = id, Rating = BooruPostClaimRating.Explicit, RawRating = "e" };
            Assert.True(await Task.Run(() => composition.Originals.ObserveContentAsync(
                explicitRating, BooruObservationClock.Next(), CancellationToken.None)));
        }
    });

    private static ContextMenu OpenBooruWatcherCardMenu(BooruPage page, string watcherId, bool useContextMenu = false)
    {
        TopLevel root = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(page));
        Button? trigger = null;
        // A findings refresh replaces the card. Resolve the trigger after UI jobs and layout have run.
        BooruComponentDispatcher.WaitUntil(() =>
        {
            ContextGestures.Settle(root);
            trigger = page.GetVisualDescendants().OfType<Button>().SingleOrDefault(
                candidate => candidate.Name == "BooruWatcherActions:" + watcherId && candidate.IsEffectivelyVisible);
            if (trigger is null) return false;
            trigger.BringIntoView();
            root.UpdateLayout();
            return ReferenceEquals(TopLevel.GetTopLevel(trigger), root) && trigger.Bounds.Width > 0 && trigger.Bounds.Height > 0;
        }, "the current watcher menu button to be arranged");
        Button current = Assert.IsType<Button>(trigger);
        Border card = Assert.Single(current.GetVisualAncestors().OfType<Border>(),
            candidate => candidate.Name == "BooruWatcher:" + watcherId && candidate.IsEffectivelyVisible);
        // The card context menu lists every available action. More can be empty if all remaining actions fit.
        if (useContextMenu) ContextGestures.RightClick(card);
        else ContextGestures.Click(current);
        ContextMenu menu = Assert.IsType<ContextMenu>(card.ContextMenu);
        Assert.True(menu.IsOpen);
        PopupContentAssertions.Rendered(menu, "Booru watcher actions");
        return menu;
    }

    private static MenuItem WatcherMenuItem(ContextMenu menu, string id) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, id));

    [Fact]
    public async Task ClosingAndReopeningAWorkbenchKeepsTheProfileOwnedWatcherModel()
    {
        BooruUiHarness first = new();
        BooruUiHarness second = new();
        first.Watchers.Seed(BooruUiFixtures.Watcher("same-id", "first profile"));
        second.Watchers.Seed(BooruUiFixtures.Watcher("same-id", "second profile"));
        using BooruWatcherListModel firstList = new(first.Watchers, first.Clock);
        using BooruWatcherListModel secondList = new(second.Watchers, second.Clock);
        using (var workbench = new BooruWorkbenchModel(first.Services, watcherList: _ => firstList))
            Assert.Same(firstList, workbench.Watchers);
        using var reopened = new BooruWorkbenchModel(first.Services, watcherList: _ => firstList);
        using var otherProfile = new BooruWorkbenchModel(second.Services, watcherList: _ => secondList);
        await reopened.InitializeAsync();
        await otherProfile.InitializeAsync();

        Assert.Equal("first profile", Assert.Single(reopened.Watchers.View.Rows).Watcher.Query);
        Assert.Equal("second profile", Assert.Single(otherProfile.Watchers.View.Rows).Watcher.Query);
        Assert.NotSame(reopened.Watchers, otherProfile.Watchers);
    }

    [Fact]
    public void WorkbenchFocusesTheExactWatcherAndDiscardsARetiredNavigation() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness fixture = new();
        fixture.Watchers.Seed(BooruUiFixtures.Watcher("w-first", "same query"), BooruUiFixtures.Watcher("w-target", "same query"));
        BooruUiHarness other = new();
        other.Watchers.Seed(BooruUiFixtures.Watcher("w-target", "other instance"));
        var otherInstance = new FakeBooruSearchPort { InstanceId = "other", ProviderName = "Other Danbooru" };
        var otherService = new BooruWorkbenchServices(otherInstance, other.Queue, other.Watchers, other.Previews, other.Clock);
        using BooruPage page = new(fixture.Services, [fixture.Services, otherService]);
        Window owner = new() { Content = page, Width = 900, Height = 650 };
        try
        {
            owner.Show();
            await page.ActivateAsync();
            owner.UpdateLayout();
            Assert.True(await page.View.ShowWatcherAsync(otherInstance, "w-target", () => true));
            Assert.Equal("other instance", AutomationProperties.GetName(Assert.IsType<Border>(owner.FocusManager!.GetFocusedElement())));
            Assert.True(await page.View.ShowWatcherAsync(fixture.Search, "w-target", () => true));
            Border target = Assert.IsType<Border>(owner.FocusManager.GetFocusedElement());
            Assert.Equal("BooruWatcher:w-target", target.Name);
            Assert.Equal("same query", AutomationProperties.GetName(target));
            bool current = true;
            Task<bool> stale = page.View.ShowWatcherAsync(fixture.Search, "w-first", () => current);
            current = false;
            Assert.False(await stale);
            Assert.NotEqual("BooruWatcher:w-first", (owner.FocusManager.GetFocusedElement() as Control)?.Name);
            Assert.Equal(0, fixture.ProviderRequests);
            Assert.Equal(0, otherInstance.Requests);
        }
        finally { owner.Close(); }
    });

    [Theory]
    [InlineData(null, nameof(BooruContentProfileState.Missing))]
    [InlineData("{", nameof(BooruContentProfileState.Unreadable))]
    [InlineData("""{"schemaVersion":99}""", nameof(BooruContentProfileState.Unsupported))]
    public void LegacyProfileWithoutContentChoiceShowsStoredWatchersAndStartsAfterConfirmation(string? contentJson, string expectedState) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage("en");
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
                ShowBooruTools = true, AutomaticUpdateChecks = false
            }.SaveConfig(profile.Path);
            if (contentJson is not null)
                await File.WriteAllTextAsync(Path.Combine(profile.Path, BooruContentProfileStore.FileName), contentJson);

            // Seed a real 1.1.x-style booru-catalog.json before startup: Active, Paused, and crash-left Checking watchers.
            using (ProfileLease seedLease = ProfileLease.Acquire(profile.Path))
            {
                seedLease.Admission.CompleteStartup();
                BooruCatalogStore catalog = new(profile.Path, seedLease);
                Assert.True(DanbooruWatcher.TryCreate("w-active", "landscape", Now, out DanbooruWatcher? active, out _));
                Assert.True(DanbooruWatcher.TryCreate("w-paused", "sky", Now.AddMinutes(1), out DanbooruWatcher? paused, out _));
                paused = DanbooruWatcher.Pause(paused!).Watcher;
                Assert.True(DanbooruWatcher.TryCreate("w-crashed", "clouds", Now.AddMinutes(2), out DanbooruWatcher? crashed, out _));
                DanbooruWatcherTransition crashedBegin = DanbooruWatcher.BeginCheck(DanbooruWatcher.Pause(crashed!).Watcher, Now, manual: true);
                Assert.True(crashedBegin.Accepted);
                BooruWatcherRecord crashedRecord = DanbooruWatcherRecordMapper.ToRecord(crashedBegin.Watcher);
                BooruWatcherRecord activeRecord = DanbooruWatcherRecordMapper.ToRecord(active!) with
                {
                    LastCheckedAtUtc = DateTimeOffset.UtcNow,
                    BaselineEstablished = true,
                    HighWaterMark = "102"
                };
                catalog.UpsertWatcher(activeRecord);
                catalog.UpsertWatcher(DanbooruWatcherRecordMapper.ToRecord(paused));
                catalog.UpsertWatcher(crashedRecord);

                BooruPostClaim generalPost = new("danbooru", "101", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g");
                BooruPostClaim explicitPost = new("danbooru", "102", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit, RawRating: "e");
                catalog.RecordObservation(generalPost, Now, BooruFindingKind.Watcher, "w-active", "landscape", _ => BooruOriginalIntent.Requested);
                string original = Path.Combine(profile.Path, "media", "101.png");
                Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                File.WriteAllBytes(original, [1]);
                catalog.LinkLocalAsset("danbooru", "101", "asset-g", original);
                catalog.RecordObservation(explicitPost, Now, BooruFindingKind.Watcher, "w-active", "landscape", _ => BooruOriginalIntent.Requested);
                catalog.LinkLocalAsset("danbooru", "102", "asset-e", Path.Combine(profile.Path, "media", "102.png"));
            }

            using DanbooruStub stub = new();
            using DanbooruTestBinding danbooru = new(stub);
            BooruProviderBinding pluginBinding = new(danbooru.Source, danbooru.Services, danbooru.Transport, danbooru.Policy,
                danbooru.Binding.GetWorkerAsync, danbooru.Binding.IsEnabled)
            {
                PluginId = "meowchan.official.danbooru"
            };
            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"))
            {
                BooruBindingForTests = () => pluginBinding,
                BooruSchedulerOptionsForTests = new DanbooruWatcherSchedulerOptions
                {
                    Interval = TimeSpan.FromHours(1),
                    CheckStartSpacing = TimeSpan.Zero
                }
            };
            await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask;
            await BooruTestSupport.WaitAsync(() => session.BooruComposition is not null, "production Booru composition");

            BooruSessionComposition composition = Assert.IsType<BooruSessionComposition>(session.BooruComposition);
            BooruWorkspaceContent content = Assert.IsType<BooruWorkspaceContent>(session.BooruContent);
            Assert.Equal(expectedState, content.Snapshot.State.ToString());
            Assert.False(content.HasChoice);
            Assert.False(composition.WatcherHost.Scheduler.IsLoaded);
            Assert.False(composition.WatcherHost.Scheduler.GetSnapshot().Running);

            TabControl tabs = window.FindControl<TabControl>("DownloadsTabs")!;
            tabs.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
            ListBox list = window.FindControl<ListBox>("DownloadsWatcherList")!;
            TextBlock stateText = window.FindControl<TextBlock>("DownloadsWatcherListState")!;
            Button contentRules = window.FindControl<Button>("DownloadsWatcherContentRules")!;
            Button browse = window.FindControl<Button>("DownloadsWatcherBrowse")!;
            Button check = window.FindControl<Button>("DownloadsWatcherCheck")!;
            Button pause = window.FindControl<Button>("DownloadsWatcherPause")!;
            Button openBooru = window.FindControl<Button>("DownloadsWatcherOpenBooru")!;
            Button openMedia = window.FindControl<Button>("DownloadsWatcherOpenLatestLocal")!;
            TextBlock reason = window.FindControl<TextBlock>("DownloadsWatcherReason")!;
            ListBox findingGrid = window.FindControl<ListBox>("DownloadsWatcherFindingGrid")!;

            await BooruTestSupport.WaitAsync(() => list.ItemCount == 3, "all three stored watchers from booru-catalog.json");
            string expectedNotice = contentJson is null
                ? Texts.T("booru.content.prompt")
                : Texts.T("booru.content.readError", BooruContentProfileStore.FileName);
            Assert.Contains(expectedNotice, stateText.Text);
            Assert.DoesNotContain(Texts.T("downloads.watcher.empty"), stateText.Text);
            Assert.True(contentRules.IsVisible && contentRules.IsEnabled);
            Assert.True(browse.IsVisible);

            // Crash-left Checking watcher must recover in-memory to Paused, never appear as Checking before start.
            var filter = window.FindControl<ComboBox>("DownloadsWatcherFilterPicker")!;
            foreach ((DownloadsWatcherFilter state, int count) in new[]
            {
                (DownloadsWatcherFilter.Checking, 0), (DownloadsWatcherFilter.Paused, 2),
                (DownloadsWatcherFilter.Blocked, 1), (DownloadsWatcherFilter.All, 3)
            })
            {
                filter.SelectedItem = Assert.Single(filter.Items.OfType<CountedPopupOption>(),
                    item => item.Label == Texts.T("downloads.watcher.state." + state) && item.Count == count.ToString("N0", Texts.Culture));
                Assert.Equal(count, list.ItemCount);
            }

            list.SelectedIndex = 0;
            OpenWatcherInfo(window);
            await BooruTestSupport.WaitAsync(() => WatcherInfoText(window, "DownloadsWatcherMetric0")?.Text == Texts.T("downloads.watcher.findingsCount", 0),
                "the visible findings total for the stored watcher");
            Assert.Contains(expectedNotice, reason.Text);
            Assert.False(check.IsEnabled);
            Assert.False(pause.IsEnabled);
            Assert.True(openBooru.IsEnabled);
            Assert.True(openMedia.IsVisible);
            Assert.False(openMedia.IsEnabled);

            // Shortcut check must stay blocked while content choice is unconfirmed.
            Control origin = list.ContainerFromIndex(0) ?? list;
            origin.Focus();
            origin.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F5 });
            Assert.False(composition.WatcherHost.Scheduler.IsLoaded);
            Assert.Empty(stub.Requests);
            Assert.Equal(0, danbooru.Worker.SearchCalls);

            // Clicking Content rules opens BooruContentDialog.
            contentRules.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => window.OwnedWindows.OfType<BooruContentDialog>().Any(dialog => dialog.IsVisible),
                "the Booru content rules dialog");
            BooruContentDialog dialog = Assert.Single(window.OwnedWindows.OfType<BooruContentDialog>());
            Button confirm = ById<Button>(dialog, "BooruContentConfirm");
            if (contentJson is null)
            {
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => !dialog.IsVisible && content.HasChoice
                    && composition.WatcherHost.Scheduler.IsLoaded && composition.WatcherHost.Scheduler.GetSnapshot().Running,
                    "watcher scheduler start after content confirmation");
                window.FindControl<TabControl>("InspectorPreviewTabs")!.SelectedItem = window.FindControl<TabItem>("InspectorMediaTab")!;
                await BooruTestSupport.WaitAsync(() => !contentRules.IsVisible && check.IsEnabled && pause.IsEnabled
                    && openMedia.IsEnabled && findingGrid.Items.OfType<InspectorKeyedMediaItem>().Count(item => item.Finding.State == DownloadsWatcherFindingState.Local) == 1,
                    "live watcher actions and General-only findings after content confirmation");
                Assert.Equal(3, list.ItemCount);
            }
            else
            {
                Assert.False(confirm.IsVisible);
                ById<Button>(dialog, "BooruContentCancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => !dialog.IsVisible, "closing read-only content dialog");
                Assert.False(content.HasChoice);
                Assert.False(composition.WatcherHost.Scheduler.IsLoaded);
                Assert.Equal(3, list.ItemCount);
            }
        });

    [Fact]
    public async Task UnreadableCatalogStillReportsFaultBeforeContentChoice()
    {
        using TempDirectory profile = new();
        await File.WriteAllTextAsync(Path.Combine(profile.Path, BooruCatalogStore.FileName), "{ not json");
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        BooruCatalogStore catalog = new(profile.Path, lease);
        BooruWorkspaceContent content = BooruWorkspaceContent.ForProfile(lease);
        Assert.False(content.HasChoice);
        using DanbooruStub stub = new();
        using DanbooruTestBinding danbooru = new(stub);
        BooruProviderBinding pluginBinding = new(danbooru.Source, danbooru.Services, danbooru.Transport, danbooru.Policy,
            danbooru.Binding.GetWorkerAsync, danbooru.Binding.IsEnabled)
        {
            PluginId = "meowchan.official.danbooru"
        };
        await using var queue = new MeowChan.Downloader.DownloadQueue(1, 1L << 30);
        BooruProducerLifecycle producers = new(lease.Admission);
        producers.Open();
        await using BooruSessionComposition composition = BooruSessionComposition.Create(
            pluginBinding, queue, catalog, () => null, producers, content: content);
        await composition.StartAsync(CancellationToken.None);
        Assert.False(composition.WatcherHost.Scheduler.IsLoaded);
        BooruPortException fault = await Assert.ThrowsAsync<BooruPortException>(
            () => composition.Services.Watchers.ListAsync(CancellationToken.None));
        Assert.Equal(BooruCodes.CatalogUnreadable, fault.Code);
    }

    [Theory]
    [InlineData(nameof(DanbooruWatcherCheckKind.Completed), "downloads.watcher.check.noNewFindings")]
    [InlineData(nameof(DanbooruWatcherCheckKind.Deferred), "downloads.watcher.check.deferred")]
    [InlineData(nameof(DanbooruWatcherCheckKind.PartialBudgetLimited), null)]
    [InlineData(nameof(DanbooruWatcherCheckKind.BaselineEstablished), null)]
    [InlineData(nameof(DanbooruWatcherCheckKind.Cancelled), null)]
    [InlineData(nameof(DanbooruWatcherCheckKind.SourceUnavailable), null)]
    [InlineData(nameof(DanbooruWatcherCheckKind.Failed), null)]
    public void EmptyCheckReportsKeepTheirOutcomeAfterRestart(string kindName, string? expected)
    {
        DanbooruWatcherCheckKind kind = Enum.Parse<DanbooruWatcherCheckKind>(kindName);
        BooruWatcherView watcher = new("w", "sky", BooruWatcherStatus.Active, Now);
        BooruWatcherCheckReportView report = new(Now, kind, []);
        Assert.Equal(expected, DownloadsWatcherProjection.CheckNotice(watcher, report, Now));
        Assert.Null(DownloadsWatcherProjection.CheckNotice(watcher, null, Now));

        DanbooruWatcherCheckSummary current = new(kind, Now, Now, 1, 0, 0, 0, 0, 0, 0);
        Assert.Equal(expected, DownloadsWatcherProjection.CheckNotice(watcher with { LastCheck = current }, null, Now));
    }

    [Fact]
    public void CurrentCheckSupersedesAnOlderEmptyReportAndVisibleFindingsPreventEmptyNotice()
    {
        BooruWatcherView watcher = new("w", "sky", BooruWatcherStatus.Active, Now);
        BooruWatcherCheckReportView empty = new(Now, DanbooruWatcherCheckKind.Completed, []);
        DanbooruWatcherCheckSummary deferred = new(DanbooruWatcherCheckKind.Deferred, Now, Now.AddMinutes(1),
            1, 0, 0, 0, 0, 0, 0);
        Assert.Equal("downloads.watcher.check.deferred",
            DownloadsWatcherProjection.CheckNotice(watcher with { LastCheck = deferred }, empty, Now));

        BooruWatcherView restarted = watcher with
        {
            Status = BooruWatcherStatus.Cooldown,
            LastCheckedAt = Now.AddMinutes(1),
            CooldownUntil = Now.AddMinutes(6),
            ErrorCode = "provider-throttled"
        };
        Assert.Equal("downloads.watcher.check.deferred", DownloadsWatcherProjection.CheckNotice(restarted, empty, Now.AddMinutes(2)));
        Assert.Equal("downloads.watcher.check.noNewFindings", DownloadsWatcherProjection.CheckNotice(restarted, empty, Now.AddMinutes(7)));

        BooruWatcherCheckReportView pending = empty with
        {
            Rows = [new("123", BooruWatcherCheckRowState.Queued)]
        };
        Assert.Null(DownloadsWatcherProjection.CheckNotice(watcher, pending, Now));
    }

    [Fact]
    public void HiddenPostsFromAutomaticCheckAreExcludedFromDetailCheckNotice() => BooruComponentDispatcher.Run(async () =>
    {
        DanbooruWatcherCheckSummary allHidden = new(DanbooruWatcherCheckKind.Completed, Now, Now,
            1, 3, 0, 0, 0, 0, 0, Manual: false) { HiddenCount = 3 };
        DanbooruWatcherCheckSummary mixed = new(DanbooruWatcherCheckKind.Completed, Now, Now,
            1, 5, 3, 0, 0, 0, 0, Manual: false) { HiddenCount = 2 };
        Assert.Equal(0, DownloadsWatcherProjection.VisibleNewPosts(allHidden));
        Assert.Equal(3, DownloadsWatcherProjection.VisibleNewPosts(mixed));

        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        BooruUiHarness harness = new();
        harness.Watchers.Seed(
            BooruUiFixtures.Watcher("w-hidden", "cat", clock: harness.Clock) with { LastCheck = allHidden },
            BooruUiFixtures.Watcher("w-mixed", "dog", clock: harness.Clock) with { LastCheck = mixed });
        session.BooruServices = harness.Services;
        await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;

        window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
        ListBox list = window.FindControl<ListBox>("DownloadsWatcherList")!;
        await BooruTestSupport.WaitAsync(() => list.ItemCount == 2, "seeded watchers");

        list.SelectedIndex = 0;
        OpenWatcherInfo(window);
        await BooruTestSupport.WaitAsync(() => WatcherInfoText(window, "DownloadsWatcherCheckNotice") is not null
            && WatcherInfoText(window, "DownloadsWatcherMetric0")?.Text == Texts.T("downloads.watcher.findingsCount", 0),
            "finding totals and the last check result");
        Assert.Equal(Texts.T("downloads.watcher.check.noNewFindings"), WatcherInfoText(window, "DownloadsWatcherCheckNotice")?.Text);

        list.SelectedIndex = 1;
        await BooruTestSupport.WaitAsync(() => WatcherInfoText(window, "DownloadsWatcherCheckNumbers") is { Text: { } numbers }
            && numbers.Contains(Texts.T("downloads.watcher.details.new") + " 3", StringComparison.Ordinal)
            && numbers.Contains(Texts.T("downloads.watcher.details.queued") + " 3", StringComparison.Ordinal)
            && WatcherInfoText(window, "DownloadsWatcherMetric0")?.Text == Texts.T("downloads.watcher.findingsCount", 0),
            "finding totals remain separate from the visible-only check result");
    });

    [Fact]
    public void AWithheldSourceKeepsItsWatcherBlockedWithTheReasonAndRefusesEveryCommand() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));

        BooruUiHarness harness = new();
        harness.Watchers.IsWithheld = true;
        harness.Watchers.Seed(BooruUiFixtures.Watcher("w-gel", "scenery", BooruWatcherStatus.Active, harness.Clock));
        session.BooruServices = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
        {
            PluginId = "meowchan.official.gelbooru02", WatchersWithheld = true
        };
        await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;

        window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
        ListBox list = window.FindControl<ListBox>("DownloadsWatcherList")!;
        await BooruTestSupport.WaitAsync(() => list.ItemCount == 1, "the stored watcher of the withheld source stays listed");
        list.SelectedIndex = 0;
        await BooruTestSupport.WaitAsync(() => window.FindControl<ScrollViewer>("DownloadsWatcherInspector")!.IsVisible, "inspector");
        TextBlock reason = window.FindControl<TextBlock>("DownloadsWatcherReason")!;
        string why = Texts.T("booru.ui.watcher.why.SourceWithheld");
        await BooruTestSupport.WaitAsync(() => reason.Text!.Contains(why, StringComparison.Ordinal), "the withheld reason");
        ThreadStatus headerStatus = window.FindControl<ThreadStatus>("InspectorThreadStatus")!;
        TextBlock status = headerStatus.LabelControl;
        Assert.Contains("tone-error", headerStatus.MenuButton.Classes);
        Assert.DoesNotContain("workspace-status-chip", window.FindControl<Border>("DownloadsWatcherReasonBlock")!.Classes);
        Assert.True(status.IsEffectivelyVisible);
        Assert.Contains(Texts.T("downloads.watcher.state.Blocked"), status.Text);
        Assert.DoesNotContain(Texts.T("downloads.watcher.state.Waiting"), status.Text);

        Button check = window.FindControl<Button>("DownloadsWatcherCheck")!;
        Assert.False(check.IsEnabled);
        Control origin = list.ContainerFromIndex(0) ?? list;
        origin.Focus();
        origin.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F5 });
        Dispatcher.UIThread.RunJobs();
        // Nothing but the stored list was ever read: no check, pause, resume or removal reached the scheduler.
        Assert.All(harness.Watchers.Calls, call => Assert.Equal("list", call));
        Assert.Equal(0, harness.Watchers.Checks);
        Assert.Single(harness.Watchers.Snapshot);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RequiredAccountStatusControlsWatcherChecksAcrossViews(bool grantWatcher, bool booruPage) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));

        const string watcherId = "w-account";
        const string checkCall = "check:" + watcherId;
        const string pauseHelp = "Watchers do not check automatically while the session is paused.";
        string blocked = Texts.T("downloads.watcher.state.Blocked");
        BooruUiHarness harness = new();
        harness.Watchers.Seed(BooruUiFixtures.Watcher(watcherId, "gel",
            grantWatcher ? BooruWatcherStatus.Paused : BooruWatcherStatus.Active, harness.Clock));
        FakeBooruSearchPort search = new() { ProviderId = "gelbooru", ProviderName = "Gelbooru" };
        BooruWorkbenchServices services = new(search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
        {
            PluginId = "meowchan.official.gelbooru"
        };
        session.BooruServices = services;

        BooruAccountDescriptor descriptor = new(
            BooruAccountAccess.Required,
            BooruAccountScheme.Query,
            [new BooruAccountField("api_key", BooruAccountFieldKind.ApiKey, "API key", Required: true, QueryParameter: "api_key")],
            BooruAccountOperations.Search | BooruAccountOperations.Watcher);
        SourceDescription sourceDesc = new(
            services.Search.ProviderId, services.Search.ProviderName, new Uri("https://gelbooru.com/"),
            SourceCapabilities.PostSearch, Array.Empty<UrlRoute>(), Array.Empty<HttpHostDeclaration>(),
            new SettingsSchema("1", Array.Empty<SettingDefinition>()))
        {
            Account = descriptor
        };
        BooruAccountScope scope = BooruAccountScope.Create(services.PluginId!, "rev1",
            services.Search.ProviderId, services.Search.InstanceId, new Uri("https://gelbooru.com/"));

        using BlockingSecretStore secretStore = new();
        secretStore.Release();
        BooruAccountBinding binding = new(session.ProfileLeaseForTests, secretStore);
        BooruAccountManagement management = new(sourceDesc, descriptor, scope, binding, null!);
        BooruAccountManagement sibling = management with
        {
            Scope = BooruAccountScope.Create(services.PluginId!, "rev1", services.Search.ProviderId, "other", new Uri("https://other.invalid/"))
        };

        await using MainWindow window = new(session)
        {
            Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass },
            BooruAccountsForTests = () => [sibling, management]
        };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
        if (!grantWatcher) await session.SetPausedAsync(true);

        Assert.Equal(BooruAccountState.Saved,
            (await binding.SaveAsync(scope, descriptor, new Dictionary<string, string> { ["api_key"] = "token" })).State);
        Assert.Equal(BooruAccountState.Ready,
            (await binding.GrantAsync(scope, descriptor,
                grantWatcher ? BooruAccountGrant.Watcher : BooruAccountGrant.Foreground)).State);
        int readsBeforeVisit = secretStore.ReadCalls;
        secretStore.Block();

        if (booruPage)
        {
            Button booruNavigation = window.FindControl<Button>("BooruNavigationButton")!;
            Press(booruNavigation);
            BooruPage page = Assert.IsType<BooruPage>(window.BooruPageForTests);
            await page.ActivateAsync();
            Assert.True(await page.View.ShowWatcherAsync(services.Search, watcherId, () => true));
            Button CardButton(string prefix) => Assert.Single(page.GetVisualDescendants().OfType<Button>(), b => b.Name == prefix + watcherId);
            if (grantWatcher)
                Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(),
                    button => button.Name == BooruWorkbenchView.WatcherAccountPrefix + watcherId);
            Button CheckButton() => CardButton(BooruWorkbenchView.CheckPrefix);
            string? CardStatus() => page.GetVisualDescendants().OfType<Border>().Single(card => card.Name == "BooruWatcher:" + watcherId)
                .GetVisualDescendants().OfType<Border>().Single(badge => badge.Classes.Contains("workspace-status"))
                .Child is TextBlock label ? label.Text : null;
            Assert.False(CheckButton().IsEffectivelyEnabled);
            Assert.Equal(Texts.T("booru.ui.watchers.loading"), ToolTip.GetTip(CheckButton()));
            AssertCheckBlocked(Texts.T("booru.ui.watchers.loading"));

            if (grantWatcher)
            {
                await BooruTestSupport.WaitAsync(() => secretStore.ReadCalls > readsBeforeVisit, "Booru account read in flight");
                var (list, downloadCheck) = await OpenDownloadsWatchersAsync();
                Assert.False(downloadCheck.IsEffectivelyEnabled);
                secretStore.Release();
                await BooruTestSupport.WaitAsync(() => downloadCheck.IsEffectivelyEnabled, "Downloads using the pending Booru account read");
                Assert.Equal(readsBeforeVisit + 1, secretStore.ReadCalls);

                secretStore.Locked = true;
                Press(booruNavigation);
                await BooruTestSupport.WaitAsync(() => Equals(ToolTip.GetTip(CheckButton()), Texts.T("booru.accounts.locked")),
                    "Booru re-reading the locked account on entry");
                Assert.False(CheckButton().IsEffectivelyEnabled);
                AssertCheckBlocked(Texts.T("booru.accounts.locked"));
                Assert.Equal(readsBeforeVisit + 2, secretStore.ReadCalls);

                secretStore.Locked = false;
                secretStore.Block();
                Press(window.FindControl<Button>("DownloadsNavigationButton")!);
                Assert.False(downloadCheck.IsEffectivelyEnabled);
                secretStore.Release();
                await BooruTestSupport.WaitAsync(() => list.IsEffectivelyVisible && downloadCheck.IsEffectivelyEnabled,
                    "Downloads re-reading the unlocked account on entry");
                Assert.Equal(readsBeforeVisit + 3, secretStore.ReadCalls);
                Press(booruNavigation);
            }
            else
            {
                secretStore.Release();
                string problem = Texts.T("downloads.watcher.accountRequired");
                await BooruTestSupport.WaitAsync(() => Equals(ToolTip.GetTip(CheckButton()), problem), "watcher approval tooltip");
                Assert.Equal(Texts.T("downloads.watcher.account"),
                    CardButton(BooruWorkbenchView.WatcherAccountPrefix).Content);
                Assert.True(CardButton(BooruWorkbenchView.WatcherAccountPrefix).IsEffectivelyVisible);
                ContextMenu overflow = OpenBooruWatcherCardMenu(page, watcherId);
                Assert.DoesNotContain(overflow.Items.OfType<MenuItem>(), item => Equals(item.Tag, "booru.accounts.title"));
                overflow.Close();
                Assert.False(CheckButton().IsEffectivelyEnabled);
                Assert.Equal(blocked, CardStatus());
                TextBlock banner = Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(), text => text.Name == "BooruWatcherSessionPause");
                Assert.True(banner.IsEffectivelyVisible);
                Assert.Equal(pauseHelp, banner.Text);
                Assert.Equal(problem, AutomationProperties.GetHelpText(CheckButton()));
                Assert.DoesNotContain(checkCall, harness.Watchers.Calls);
                AssertCheckBlocked(problem);

                BooruWatcherListModel watcherList = page.Model.WatchersFor(services.Search).List;
                harness.Watchers.OnList = () => throw new BooruPortException(BooruCodes.SourceUnavailable);
                await watcherList.RefreshAsync();
                await BooruTestSupport.WaitAsync(() => page.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible
                    && text.Text == Texts.T("booru.ui.watchers.loadFailed", BooruText.CodeText(BooruCodes.SourceUnavailable))), "failed reload shown above the retained watcher card");
                Press(CardButton(BooruWorkbenchView.WatcherAccountPrefix));
                ContentControl settings = window.FindControl<ContentControl>("SettingsPageHost")!;
                await BooruTestSupport.WaitAsync(() => settings.IsEffectivelyVisible, "Settings opened from the watcher card");
                ComboBox? picker = null;
                await BooruTestSupport.WaitAsync(() =>
                {
                    picker = settings.GetVisualDescendants().OfType<ComboBox>()
                        .SingleOrDefault(control => AutomationProperties.GetAutomationId(control) == "BooruAccountSource");
                    return picker is { IsEffectivelyVisible: true }
                        && picker.SelectedItem?.ToString()?.EndsWith(" · gelbooru.com", StringComparison.Ordinal) == true;
                }, "the exact instance selected in Booru Accounts");
                await BooruTestSupport.WaitAsync(() => ReferenceEquals(window.FocusManager?.GetFocusedElement(), picker),
                    "focus on the Booru account picker");
                Button grant = Assert.Single(settings.GetVisualDescendants().OfType<Button>(),
                    b => AutomationProperties.GetAutomationId(b) == "BooruAccountGrantWatcher");
                await BooruTestSupport.WaitAsync(() => grant.IsEffectivelyVisible && grant.IsEffectivelyEnabled, "watcher grant in Settings");

                Press(grant);
                static bool IsConsent(Window dialog) => AutomationProperties.GetAutomationId(dialog) == "BooruAccountConsent";
                await BooruTestSupport.WaitAsync(() => window.OwnedWindows.Any(IsConsent), "watcher grant consent dialog");
                Window consent = Assert.Single(window.OwnedWindows, IsConsent);
                Button allow = ById<Button>(consent, "BooruAccountConsent.accept");
                Press(allow);
                await BooruTestSupport.WaitAsync(() => picker!.IsEffectivelyEnabled && !grant.IsEffectivelyEnabled,
                    "watcher grant reflected in Settings after confirmation");
                harness.Watchers.OnList = null;
                await watcherList.RefreshAsync();
                Press(booruNavigation);
            }
            await BooruTestSupport.WaitAsync(() => CheckButton().IsEffectivelyEnabled, "Booru Check once unlocked");
            Assert.Equal(Texts.T("booru.ui.watcher.status.Paused"), CardStatus());
            ContextMenu menu = OpenBooruWatcherCardMenu(page, watcherId);
            MenuItem checkItem = WatcherMenuItem(menu, BooruWorkbenchView.MenuCheck);
            Assert.True(checkItem.IsEffectivelyEnabled);
            ContextGestures.Click(checkItem);
            await BooruTestSupport.WaitAsync(() => harness.Watchers.Calls.Contains(checkCall), "manual check through the Booru card");
            Assert.Equal(checkCall, Assert.Single(harness.Watchers.Calls.Where(call => call.StartsWith("check:", StringComparison.Ordinal))));
            return;

            void AssertCheckBlocked(string reason)
            {
                ContextMenu blockedMenu = OpenBooruWatcherCardMenu(page, watcherId);
                MenuItem item = WatcherMenuItem(blockedMenu, BooruWorkbenchView.MenuCheck);
                Assert.False(item.IsEffectivelyEnabled);
                Assert.Equal(reason, AutomationProperties.GetHelpText(item));
                ContextGestures.Click(item);
                Assert.DoesNotContain(harness.Watchers.Calls, call => call.StartsWith("check:", StringComparison.Ordinal));
                blockedMenu.Close();
            }
        }

        var (downloadsList, check) = await OpenDownloadsWatchersAsync();
        TextBlock reason = window.FindControl<TextBlock>("DownloadsWatcherReason")!;

        // A pending account read blocks manual checks, including the row keyboard shortcut.
        Assert.False(check.IsEnabled);
        window.UpdateLayout();
        Assert.True(Assert.IsType<ListBoxItem>(downloadsList.ContainerFromIndex(0)).Focus());
        PressKey(window, PhysicalKey.F5);
        Assert.DoesNotContain(checkCall, harness.Watchers.Calls);

        secretStore.Release();
        if (grantWatcher)
        {
            await BooruTestSupport.WaitAsync(() => check.IsEnabled, "Check once unlocked after Watcher grant confirmed");
            Assert.True(Assert.IsType<ListBoxItem>(downloadsList.ContainerFromIndex(0)).Focus());
            PressKey(window, PhysicalKey.F5);
            await BooruTestSupport.WaitAsync(() => harness.Watchers.Calls.Contains(checkCall), "manual check via the Downloads shortcut");
            Assert.Single(harness.Watchers.Calls, call => call == checkCall);
        }
        else
        {
            await BooruTestSupport.WaitAsync(() => reason.Text!.Contains(Texts.T("downloads.watcher.accountRequired"), StringComparison.Ordinal),
                "missing watcher grant explanation after StatusAsync completes");
            Panel metrics = window.FindControl<Panel>("DownloadsWatcherInfoMetrics")!;
            await BooruTestSupport.WaitAsync(() => metrics.IsEffectivelyVisible, "the offline findings counts");
            Assert.All(metrics.Children.OfType<Button>(), jump => Assert.False(jump.IsEffectivelyEnabled));
            Button queryCopy = Assert.Single(window.FindControl<Control>("DownloadsWatcherInfoFacts")!
                .GetVisualDescendants().OfType<Button>(), button => button.Name == "DownloadsWatcherCopyQuery");
            Assert.False(queryCopy.IsEffectivelyEnabled);
            Assert.False(check.IsEnabled);
            Assert.Contains(blocked, AutomationProperties.GetName(window.FindControl<ThreadStatus>("InspectorThreadStatus")!.MenuButton));
            Assert.Contains(pauseHelp, reason.Text!, StringComparison.Ordinal);
            Assert.DoesNotContain(checkCall, harness.Watchers.Calls);
        }

        async Task<(ListBox List, Button Check)> OpenDownloadsWatchersAsync()
        {
            if (booruPage) Press(window.FindControl<Button>("DownloadsNavigationButton")!);
            window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
            ListBox list = window.FindControl<ListBox>("DownloadsWatcherList")!;
            await BooruTestSupport.WaitAsync(() => list.ItemCount == 1, "required-account watcher in Downloads");
            list.SelectedIndex = 0;
            await BooruTestSupport.WaitAsync(() => window.FindControl<ScrollViewer>("DownloadsWatcherInspector")!.IsEffectivelyVisible, "inspector");
            return (list, window.FindControl<Button>("DownloadsWatcherCheck")!);
        }

        static void Press(Button button)
        {
            Window target = Assert.IsAssignableFrom<Window>(TopLevel.GetTopLevel(button));
            target.UpdateLayout();
            Assert.True(button.Focus());
            PressKey(target, PhysicalKey.Space);
        }

        static void PressKey(Window target, PhysicalKey key)
        {
            target.KeyPressQwerty(key, RawInputModifiers.None);
            target.KeyReleaseQwerty(key, RawInputModifiers.None);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WatcherSetupFromEmptyAndPopulatedDownloadsReturnsToTheExistingSearch(bool openSearchTab) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        BooruUiHarness harness = new();
        session.BooruServices = harness.Services;
        await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;

        TabControl tabs = window.FindControl<TabControl>("DownloadsTabs")!;
        TabItem watchersTab = window.FindControl<TabItem>("BooruWatchersTab")!;
        tabs.SelectedItem = watchersTab;
        Button setup = window.FindControl<Button>("DownloadsWatcherBrowse")!;
        WorkspaceEmptyState empty = window.FindControl<WorkspaceEmptyState>("DownloadsWatchersEmptyState")!;
        await BooruTestSupport.WaitAsync(() => empty.IsVisible && empty.Sentence!.Text == Texts.T("downloads.watcher.empty"), "empty watcher guidance");
        Assert.True(setup.IsEffectivelyVisible);
        Assert.Equal(Texts.T("downloads.watcher.setup"), setup.Content);
        setup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(SearchFocused, "search focus from empty Downloads");

        BooruPage page = Assert.IsType<BooruPage>(window.BooruPageForTests);
        Assert.Null(page.View.SearchTabs.ActiveId);
        Assert.Empty(page.View.SearchTabs.Ids);
        int? searchTab = null;
        if (openSearchTab)
        {
            Button add = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                button => button.Name == BooruWorkbenchView.NewSearchTabName);
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(SearchFocused, "focus in the newly opened search tab");
            searchTab = Assert.Single(page.View.SearchTabs.Ids);
            Assert.Equal(searchTab, page.View.SearchTabs.ActiveId);
        }
        int[] tabsBefore = page.View.SearchTabs.Ids.ToArray();
        TextBox input = Assert.IsAssignableFrom<TextBox>(window.FocusManager?.GetFocusedElement());
        input.Text = "existing draft";
        Assert.Equal("existing draft", page.Model.Search.View.Input);
        harness.Watchers.Seed(BooruUiFixtures.Watcher("w-active", "cat", clock: harness.Clock));
        await page.Model.Watchers.RefreshAsync();
        Assert.True(await page.View.ShowWatcherAsync(harness.Search, "w-active", () => true));
        Assert.Equal(Texts.T("booru.ui.watcher.checkNow"),
            Assert.Single(page.GetVisualDescendants().OfType<Button>(), button => button.Name == BooruWorkbenchView.CheckPrefix + "w-active").Content);

        Button showFindings = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
            button => button.Name == BooruWorkbenchView.WatcherFindingsPrefix + "w-active");
        showFindings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ListBox list = window.FindControl<ListBox>("DownloadsWatcherList")!;
        await BooruTestSupport.WaitAsync(() => list.ItemCount == 1 && setup.IsEffectivelyVisible, "setup beside an existing watcher");
        var findingGrid = window.FindControl<InspectorMediaGrid>("DownloadsWatcherFindingGrid")!;
        await BooruTestSupport.WaitAsync(() => findingGrid.IsEffectivelyVisible && findingGrid.ItemCount == 0
            && AutomationProperties.GetName(window.FindControl<TabItem>("InspectorMediaTab")!) == Texts.T("downloads.watcher.findingsCount", 0),
            "empty findings loaded");
        Control query = window.FindControl<Control>("InspectorTitle")!;
        await BooruTestSupport.WaitAsync(() => query.IsKeyboardFocusWithin || list.IsKeyboardFocusWithin,
            "focus on the watcher query or list after the empty findings layout");
        Assert.False(window.FindControl<ToggleButton>("DownloadsWatcherNewFindings")!.IsEffectivelyVisible);
        Assert.Equal(Texts.T("booru.ui.watcher.checkNow"), Assert.IsType<GalleryToolbarActionContent>(window.FindControl<Button>("DownloadsWatcherCheck")!.Content).Text);
        setup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(SearchFocused, "search focus from populated Downloads");
        Assert.Equal(searchTab, page.View.SearchTabs.ActiveId);
        Assert.Equal(tabsBefore, page.View.SearchTabs.Ids.ToArray());
        TextBox focused = Assert.IsAssignableFrom<TextBox>(window.FocusManager?.GetFocusedElement());
        Assert.Equal("existing draft", focused.Text);
        Assert.Equal("existing draft", page.Model.Search.View.Input);
        Assert.Equal(0, harness.ProviderRequests);

        bool SearchFocused() => window.FocusManager?.GetFocusedElement() is Control { Name: BooruWorkbenchView.InputName };
    });

    [Fact]
    public void WatcherRowMenuKeepsItsPointerTargetAndRejectsRetiredActions() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        BooruUiHarness harness = new();
        harness.Watchers.Seed(
            BooruUiFixtures.Watcher("w-first", "same query", clock: harness.Clock),
            BooruUiFixtures.Watcher("w-target", "same query", BooruWatcherStatus.Paused, harness.Clock));
        session.BooruServices = harness.Services;
        await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;

        window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
        ListBox list = window.FindControl<ListBox>("DownloadsWatcherList")!;
        await BooruTestSupport.WaitAsync(() => list.ItemCount == 2, "watcher rows");
        list.SelectedIndex = 0;
        ContextGestures.Settle(window);
        ListBoxItem second = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1));
        Assert.False(second.IsSelected);
        ContextMenu menu = RightClickRow(1);
        var oldResume = Command(menu, "booru.ui.watcher.resume");
        Command(menu, "watch.check").Execute(null);
        Assert.Equal(["check:w-target"], MutationCalls());

        BooruWatcherListModel model = session.GetBooruWatcherList(harness.Services);
        await harness.Watchers.ResumeAsync("w-target", CancellationToken.None);
        await model.RefreshAsync();
        oldResume.Execute(null);
        Assert.Equal(["check:w-target", "resume:w-target"], MutationCalls());
        await BooruTestSupport.WaitAsync(() => !menu.IsOpen, "menu closed after watcher status change");

        menu = RightClickRow(1);
        var removedCheck = Command(menu, "watch.check");
        await harness.Watchers.RemoveAsync("w-target", CancellationToken.None);
        await model.RefreshAsync();
        removedCheck.Execute(null);
        Assert.Equal(["check:w-target", "resume:w-target", "remove:w-target"], MutationCalls());
        await BooruTestSupport.WaitAsync(() => list.ItemCount == 1, "removed watcher disappeared");

        menu = RightClickRow(0);
        var retiredCheck = Command(menu, "watch.check");
        BooruUiHarness replacement = new();
        replacement.Watchers.Seed(BooruUiFixtures.Watcher("w-first", "same query", clock: replacement.Clock));
        session.BooruServices = replacement.Services;
        retiredCheck.Execute(null);
        Assert.Equal(["check:w-target", "resume:w-target", "remove:w-target"], MutationCalls());
        Assert.Empty(replacement.Watchers.Calls);

        ContextMenu RightClickRow(int index)
        {
            ContextGestures.Settle(window);
            ListBoxItem row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index));
            ContextGestures.RightClick(row);
            ContextMenu opened = Assert.IsType<ContextMenu>(row.ContextMenu);
            Assert.True(opened.IsOpen);
            return opened;
        }

        static System.Windows.Input.ICommand Command(ContextMenu open, string id)
        {
            MenuItem item = Assert.Single(open.Items.OfType<MenuItem>(), item => Equals(item.Tag, id));
            Assert.True(item.IsEnabled);
            return Assert.IsAssignableFrom<System.Windows.Input.ICommand>(item.Command);
        }

        string[] MutationCalls() => harness.Watchers.Calls.Where(call => call != "list").ToArray();
    });

    [Fact]
    public void WatcherRowMenuPausesOnlyItsTargetUntilTheChosenDeadline() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        BooruUiHarness harness = new();
        harness.Watchers.Seed(BooruUiFixtures.Watcher("w-first", "cat", clock: harness.Clock),
            BooruUiFixtures.Watcher("w-target", "dog", clock: harness.Clock));
        session.BooruServices = harness.Services;
        await using MainWindow window = new(session) { Width = 1440, Height = 850, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;

        window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
        ListBox list = window.FindControl<ListBox>("DownloadsWatcherList")!;
        await BooruTestSupport.WaitAsync(() => list.ItemCount == 2, "watcher rows");
        list.SelectedIndex = 0;
        const string hour = "downloads.watcher.pauseForOneHour";
        const string tomorrow = "downloads.watcher.pauseUntilTomorrow";
        const string resume = "booru.ui.watcher.resume";
        DateTimeOffset now = harness.Clock.GetUtcNow();

        await PauseAndResumeAsync(hour, now.AddHours(1));
        await PauseAndResumeAsync(tomorrow, DanbooruWatcherSchedule.StartOfTomorrowUtc(now, harness.Clock.LocalTimeZone));
        Assert.Equal(["pause-hour:w-target", "resume:w-target", "pause-tomorrow:w-target", "resume:w-target"],
            harness.Watchers.Calls.Where(call => call != "list"));
        Assert.Equal(0, harness.ProviderRequests);

        async Task PauseAndResumeAsync(string key, DateTimeOffset deadline)
        {
            ContextMenu menu = RightClickTarget();
            Assert.True(Item(menu, "booru.ui.watcher.pause").IsEnabled);
            Assert.True(Item(menu, hour).IsEnabled);
            Assert.True(Item(menu, tomorrow).IsEnabled);
            Item(menu, key).Command!.Execute(null);
            await BooruTestSupport.WaitAsync(() => !menu.IsOpen, "watcher row updated after pause");
            Assert.Equal(0, list.SelectedIndex);
            Assert.Null(harness.Watchers.Snapshot.Single(watcher => watcher.WatcherId == "w-first").PauseUntilUtc);
            Assert.Equal(deadline, harness.Watchers.Snapshot.Single(watcher => watcher.WatcherId == "w-target").PauseUntilUtc);
            string pauseLabel = Texts.T("downloads.watcher.pausedUntil", BooruText.Time(deadline));
            await BooruTestSupport.WaitAsync(() => list.ContainerFromIndex(1) is ListBoxItem row
                && row.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == pauseLabel), "pause deadline visible");

            menu = RightClickTarget();
            MenuItem resumeItem = Item(menu, resume);
            Assert.True(resumeItem.IsEnabled);
            resumeItem.Command!.Execute(null);
            await BooruTestSupport.WaitAsync(() => !menu.IsOpen, "watcher row updated after resume");
            Assert.Null(harness.Watchers.Snapshot.Single(watcher => watcher.WatcherId == "w-target").PauseUntilUtc);
        }

        ContextMenu RightClickTarget()
        {
            ContextGestures.Settle(window);
            ListBoxItem row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1));
            ContextGestures.RightClick(row);
            ContextMenu menu = Assert.IsType<ContextMenu>(row.ContextMenu);
            Assert.True(menu.IsOpen);
            return menu;
        }

        static MenuItem Item(ContextMenu menu, string id) =>
            Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, id));
    });

    [Fact]
    public void WatcherKeyboardOpensDetailsAndConfirmsRemovalFromTheFocusedRow() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        BooruUiHarness harness = new();
        harness.Watchers.Seed(
            BooruUiFixtures.Watcher("w-first", "cat", clock: harness.Clock),
            BooruUiFixtures.Watcher("w-second", "dog", clock: harness.Clock));
        session.BooruServices = harness.Services;
        await using MainWindow window = new(session) { Width = 500, Height = 640, Classes = { MotionPolicy.OffClass } };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;

        TabItem watcherTab = window.FindControl<TabItem>("BooruWatchersTab")!;
        window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = watcherTab;
        ListBox list = window.FindControl<ListBox>("DownloadsWatcherList")!;
        Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
        Button close = window.FindControl<Button>("InspectorCloseButton")!;
        TextBlock query = window.FindControl<TextBlock>("InspectorTitle")!;
        Button check = window.FindControl<Button>("DownloadsWatcherCheck")!;
        await BooruTestSupport.WaitAsync(() => list.ItemCount == 2 && list.ContainerFromIndex(0) is ListBoxItem
            && list.ContainerFromIndex(1) is ListBoxItem, "realized watcher rows");

        list.SelectedIndex = 0;
        if (!inspector.IsVisible)
        {
            Assert.True(window.FindControl<ToggleButton>("DetailsToggleButton")!.Focus());
            Press(PhysicalKey.Space);
        }
        await BooruTestSupport.WaitAsync(() => inspector.IsEffectivelyVisible && check.IsAttachedToVisualTree()
            && check.IsEffectivelyVisible && query.Text == "cat", "narrow inspector opened");

        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !inspector.IsVisible && list.ContainerFromIndex(0) is ListBoxItem first
            && ReferenceEquals(window.FocusManager?.GetFocusedElement(), first), "inspector closed and focus returned to row");
        ListBoxItem firstRow = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        Assert.Equal(0, list.SelectedIndex);

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Shift);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
        Assert.False(inspector.IsVisible);
        Assert.Equal(0, list.SelectedIndex);
        Assert.Same(firstRow, window.FocusManager?.GetFocusedElement());

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await BooruTestSupport.WaitAsync(() => inspector.IsEffectivelyVisible && query.Text == "cat", "Enter reopened details");
        Assert.Same(check, window.FocusManager?.GetFocusedElement());

        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BooruTestSupport.WaitAsync(() => !inspector.IsVisible, "inspector closed again");
        ListBoxItem second = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1));
        Assert.True(second.Focus());
        Assert.Equal(0, list.SelectedIndex);
        Assert.Same(second, window.FocusManager?.GetFocusedElement());

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await BooruTestSupport.WaitAsync(() => inspector.IsEffectivelyVisible && list.SelectedIndex == 1 && query.Text == "dog",
            "Enter on focused unselected row opened its details");
        Assert.Same(check, window.FocusManager?.GetFocusedElement());

        Press(PhysicalKey.Escape);
        await BooruTestSupport.WaitAsync(() => !inspector.IsVisible && second.IsFocused, "Escape focused the selected watcher");
        Press(PhysicalKey.Delete);
        Button cancel = window.FindControl<Button>("DownloadsWatcherRemoveCancel")!;
        await BooruTestSupport.WaitAsync(() => cancel.IsFocused, "Delete opened the shared confirmation on its safe action");
        Assert.DoesNotContain("remove:w-second", harness.Watchers.Calls);
        Press(PhysicalKey.Tab);
        Assert.True(window.FindControl<Button>("DownloadsWatcherRemoveConfirm")!.IsFocused);
        Press(PhysicalKey.Space);
        await BooruTestSupport.WaitAsync(() => list.ItemCount == 1 && list.SelectedIndex == 0
            && list.ContainerFromIndex(0) is { IsFocused: true }
            && Equals(watcherTab.Header, Texts.T("downloads.watcher.tabCount", 1)), "confirmed removal focused the remaining watcher");
        Assert.Equal("w-first", Assert.Single(harness.Watchers.Snapshot).WatcherId);
        Assert.False(window.FindControl<ComboBox>("DownloadsWatcherFilterPicker")!.IsEffectivelyVisible);
        Assert.True(window.FindControl<Button>("DownloadsWatcherBrowse")!.IsEffectivelyVisible);

        void Press(PhysicalKey key)
        {
            window.KeyPressQwerty(key, RawInputModifiers.None);
            window.KeyReleaseQwerty(key, RawInputModifiers.None);
        }
    });

    private static T ById<T>(Control root, string id) where T : Control => root.GetVisualDescendants().OfType<T>()
        .First(control => AutomationProperties.GetAutomationId(control) == id);

    private sealed class BlockingSecretStore : IBooruSecretStore, IDisposable
    {
        private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);
        private readonly ManualResetEventSlim _gate = new(initialState: false);
        private int _readCalls;

        public int ReadCalls => Volatile.Read(ref _readCalls);
        public bool Locked { get; set; }

        public void Block() => _gate.Reset();
        public void Release() => _gate.Set();

        public SecretStoreStatus Write(string target, byte[] secret, CancellationToken cancellationToken)
        {
            _gate.Wait(cancellationToken);
            lock (_values) _values[target] = secret.ToArray();
            return SecretStoreStatus.Available;
        }

        public SecretStoreRead Read(string target, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _readCalls);
            _gate.Wait(cancellationToken);
            if (Locked) return new SecretStoreRead(SecretStoreStatus.Locked);
            lock (_values)
                return _values.TryGetValue(target, out byte[]? bytes)
                    ? new SecretStoreRead(SecretStoreStatus.Available, bytes.ToArray())
                    : new SecretStoreRead(SecretStoreStatus.Missing);
        }

        public SecretStoreStatus Delete(string target, CancellationToken cancellationToken)
        {
            _gate.Wait(cancellationToken);
            lock (_values) _values.Remove(target);
            return SecretStoreStatus.Available;
        }

        public void Dispose()
        {
            _gate.Set();
            _gate.Dispose();
        }
    }

    private static BooruPostRecord Post(DownloadsWatcherKey scope, string id, BooruOriginalIntent intent, string? asset, params string[] watchers) =>
        new(scope.SourceId, id, new BooruPostClaim(scope.SourceId, id, BooruPostClaimPresence.None, InstanceId: scope.InstanceId),
            Now, Now, asset, Findings: watchers.Select(watcher => new BooruFinding(id + watcher,
                BooruFindingKind.Watcher, watcher, "same query", Now)).ToArray(), OriginalIntent: intent, InstanceId: scope.InstanceId);
    private static void OpenWatcherInfo(MainWindow window) =>
        window.FindControl<TabControl>("InspectorPreviewTabs")!.SelectedItem = window.FindControl<TabItem>("InspectorInfoTab")!;

    private static TextBlock? WatcherInfoText(MainWindow window, string name) =>
        window.FindControl<Control>("DownloadsWatcherInfoBody")!.GetVisualDescendants().OfType<TextBlock>()
            .SingleOrDefault(block => block.Name == name && block.IsEffectivelyVisible);

}
