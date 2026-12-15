using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Http;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadStatusFilterTests
{
    private static readonly FailureInfo SampleFailure = new(FailureKind.Network, "Connection failed");

    [Fact]
    public void ThreadRowPrecomputesActiveWaitingProblemAndHistoricalFlags()
    {
        using ThreadRow downloading = new(ThreadEntry(1, activity: ThreadActivity.Downloading, downloads: new DownloadCounts(2, 1)));
        Assert.False(downloading.HasProblem);
        Assert.False(downloading.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Active, DownloadSearch.StatusOf(downloading));

        ThreadWorkSnapshot watchingWork = CreateWork("https://fixture.invalid/g/thread/2", WorkIntent.Watching,
            CreateMedia("https://fixture.invalid/g/thread/2", "1", MediaWorkStatus.Succeeded));
        using ThreadRow watching = new(ThreadEntry(2, activity: ThreadActivity.Finished, work: watchingWork));
        Assert.False(watching.HasProblem);
        Assert.False(watching.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Active, DownloadSearch.StatusOf(watching));

        ThreadWorkSnapshot waitingWork = CreateWork("https://fixture.invalid/g/thread/3", WorkIntent.Watching,
            CreateMedia("https://fixture.invalid/g/thread/3", "1", MediaWorkStatus.Waiting));
        using ThreadRow waitingMedia = new(ThreadEntry(3, activity: ThreadActivity.Finished, work: waitingWork));
        Assert.Equal(WorkStatusSeverity.Waiting, waitingMedia.WorkSeverity);
        Assert.True(waitingMedia.IsWaitingOnly);
        Assert.False(waitingMedia.HasProblem);
        Assert.True(waitingMedia.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Waiting, DownloadSearch.StatusOf(waitingMedia));

        using ThreadRow queuedOnly = new(ThreadEntry(4, activity: ThreadActivity.Finished, downloads: new DownloadCounts(3, 0)));
        Assert.False(queuedOnly.HasProblem);
        Assert.True(queuedOnly.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Waiting, DownloadSearch.StatusOf(queuedOnly));

        using ThreadRow cooldown = new(ThreadEntry(5, activity: ThreadActivity.Finished,
            requestProgress: new RequestPolicyProgress(RequestPolicyPhase.Cooldown, TimeSpan.FromSeconds(15), 1)));
        Assert.False(cooldown.HasProblem);
        Assert.True(cooldown.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Waiting, DownloadSearch.StatusOf(cooldown));

        using ThreadRow waitingForAdmission = new(ThreadEntry(6, activity: ThreadActivity.Finished,
            requestProgress: new RequestPolicyProgress(RequestPolicyPhase.WaitingForAdmission, null, 1)));
        Assert.False(waitingForAdmission.HasProblem);
        Assert.True(waitingForAdmission.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Waiting, DownloadSearch.StatusOf(waitingForAdmission));

        using ThreadRow pending = new(ThreadEntry(7, activity: ThreadActivity.Pending));
        Assert.False(pending.HasProblem);
        Assert.True(pending.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Waiting, DownloadSearch.StatusOf(pending));

        using ThreadRow checkFailure = new(ThreadEntry(8, activity: ThreadActivity.Finished, lastCheckFailure: SampleFailure));
        Assert.True(checkFailure.HasProblem);
        Assert.False(checkFailure.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Problems, DownloadSearch.StatusOf(checkFailure));

        using ThreadRow captureFailure = new(ThreadEntry(9, activity: ThreadActivity.Finished,
            content: new ThreadContentStatus(true, null, SampleFailure, null, 0)));
        Assert.True(captureFailure.HasProblem);
        Assert.False(captureFailure.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Problems, DownloadSearch.StatusOf(captureFailure));

        using ThreadRow selectionFailure = new(ThreadEntry(10, activity: ThreadActivity.Finished,
            content: new ThreadContentStatus(true, null, null, SampleFailure, 0)));
        Assert.True(selectionFailure.HasProblem);
        Assert.False(selectionFailure.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Problems, DownloadSearch.StatusOf(selectionFailure));

        ThreadWorkSnapshot interventionWork = CreateWork("https://fixture.invalid/g/thread/11", WorkIntent.Watching,
            CreateMedia("https://fixture.invalid/g/thread/11", "1", MediaWorkStatus.NeedsIntervention));
        using ThreadRow intervention = new(ThreadEntry(11, activity: ThreadActivity.Finished, work: interventionWork));
        Assert.True(intervention.NeedsIntervention);
        Assert.True(intervention.HasProblem);
        Assert.False(intervention.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Problems, DownloadSearch.StatusOf(intervention));

        ThreadWorkSnapshot locationWork = CreateWork("https://fixture.invalid/g/thread/12", WorkIntent.Watching,
            CreateMedia("https://fixture.invalid/g/thread/12", "1", MediaWorkStatus.Ready, targetVolume: null));
        using ThreadRow locationConfirmation = new(ThreadEntry(12, activity: ThreadActivity.Finished, work: locationWork));
        Assert.True(locationConfirmation.NeedsLocationConfirmation);
        Assert.True(locationConfirmation.HasProblem);
        Assert.False(locationConfirmation.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Problems, DownloadSearch.StatusOf(locationConfirmation));

        ThreadWorkSnapshot expiredWork = CreateWork("https://fixture.invalid/g/thread/13", WorkIntent.Watching,
            CreateMedia("https://fixture.invalid/g/thread/13", "1", MediaWorkStatus.Expired));
        using ThreadRow expired = new(ThreadEntry(13, activity: ThreadActivity.Finished, work: expiredWork));
        Assert.Equal(WorkStatusSeverity.Attention, expired.WorkSeverity);
        Assert.True(expired.HasProblem);
        Assert.False(expired.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Problems, DownloadSearch.StatusOf(expired));

        using ThreadRow sourceUnavailable = new(ThreadEntry(14, activity: ThreadActivity.SourceUnavailable));
        Assert.True(sourceUnavailable.HasProblem);
        Assert.False(sourceUnavailable.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Problems, DownloadSearch.StatusOf(sourceUnavailable));

        using ThreadRow historical = ThreadRow.CreateHistorical(
            new StartupPreviewRow(false, "fixture", "g", "Cached thread", 5, 3, "https://fixture.invalid/g/thread/99", "99"), 0);
        Assert.True(historical.IsHistorical);
        Assert.False(historical.HasProblem);
        Assert.False(historical.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Active, DownloadSearch.StatusOf(historical));
    }

    [Fact]
    public void BoardRowPrecomputesActiveWaitingAndProblemFlags()
    {
        using BoardRow monitoring = new(BoardEntry(1, "g"));
        Assert.False(monitoring.HasProblem);
        Assert.False(monitoring.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Active, DownloadSearch.StatusOf(monitoring));

        using BoardRow cooldown = new(BoardEntry(2, "sci",
            requestProgress: new RequestPolicyProgress(RequestPolicyPhase.Cooldown, TimeSpan.FromSeconds(30), 1)));
        Assert.False(cooldown.HasProblem);
        Assert.True(cooldown.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Waiting, DownloadSearch.StatusOf(cooldown));

        using BoardRow admission = new(BoardEntry(3, "diy",
            requestProgress: new RequestPolicyProgress(RequestPolicyPhase.WaitingForAdmission, null, 1)));
        Assert.False(admission.HasProblem);
        Assert.True(admission.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Waiting, DownloadSearch.StatusOf(admission));

        using BoardRow failed = new(BoardEntry(4, "g",
            requestProgress: new RequestPolicyProgress(RequestPolicyPhase.Cooldown, TimeSpan.FromSeconds(10), 2),
            lastCheckFailure: SampleFailure));
        Assert.True(failed.HasProblem);
        Assert.False(failed.IsWaitingStatus);
        Assert.Equal(DownloadStatusFilter.Problems, DownloadSearch.StatusOf(failed));
    }

    [Fact]
    public void QueryCombinesStatusAndTextFilterAndCountsMatchFilteredRowsExactly()
    {
        string previous = Texts.Language;
        Texts.SetLanguage("en");
        try
        {
            using ThreadRow threadActiveG = new(ThreadEntry(1, board: "g", title: "Alpha active", activity: ThreadActivity.Downloading, downloads: new DownloadCounts(0, 1)));
            using ThreadRow threadWatchingSci = new(ThreadEntry(2, board: "sci", title: "Beta idle", activity: ThreadActivity.Finished));
            using ThreadRow threadWaitingG = new(ThreadEntry(3, board: "g", title: "Gamma wait", activity: ThreadActivity.Pending));
            using ThreadRow threadProblemG = new(ThreadEntry(4, board: "g", title: "Delta issue", activity: ThreadActivity.Finished, lastCheckFailure: SampleFailure));
            using ThreadRow threadProblemSci = new(ThreadEntry(5, board: "sci", title: "Epsilon offline", activity: ThreadActivity.SourceUnavailable));
            ThreadRow[] threads = [threadActiveG, threadWatchingSci, threadWaitingG, threadProblemG, threadProblemSci];

            using BoardRow boardActiveG = new(BoardEntry(10, "g", "Technology"));
            using BoardRow boardWaitingSci = new(BoardEntry(11, "sci", "Science",
                requestProgress: new RequestPolicyProgress(RequestPolicyPhase.Cooldown, TimeSpan.FromSeconds(5), 1)));
            using BoardRow boardProblemG = new(BoardEntry(12, "g", "Technology mirror", lastCheckFailure: SampleFailure));
            BoardRow[] boards = [boardActiveG, boardWaitingSci, boardProblemG];

            var threadCounts = DownloadSearch.CountByStatus(threads);
            Assert.Equal((5, 2, 1, 2), threadCounts);
            Assert.Equal(threadCounts.All, threadCounts.Active + threadCounts.Waiting + threadCounts.Problems);

            foreach (DownloadStatusFilter filter in Enum.GetValues<DownloadStatusFilter>())
            {
                int expected = filter switch
                {
                    DownloadStatusFilter.All => threadCounts.All,
                    DownloadStatusFilter.Active => threadCounts.Active,
                    DownloadStatusFilter.Waiting => threadCounts.Waiting,
                    DownloadStatusFilter.Problems => threadCounts.Problems,
                    _ => throw new InvalidOperationException()
                };
                DownloadSearch.Query statusOnly = new("", filter);
                Assert.Equal(filter, statusOnly.Status);
                Assert.Equal(expected, threads.Count(row => statusOnly.Matches(row)));
            }

            DownloadSearch.Query combinedThreads = new("g", DownloadStatusFilter.Problems);
            Assert.Equal([threadProblemG], threads.Where(row => combinedThreads.Matches(row)).ToArray());

            var boardCounts = DownloadSearch.CountByStatus(boards);
            Assert.Equal((3, 1, 1, 1), boardCounts);
            Assert.Equal(boardCounts.All, boardCounts.Active + boardCounts.Waiting + boardCounts.Problems);
            Assert.Equal(boardCounts.Problems, boards.Count(row => new DownloadSearch.Query("", DownloadStatusFilter.Problems).Matches(row)));

            DownloadSearch.Query combinedBoards = new("g", DownloadStatusFilter.Problems);
            Assert.Equal([boardProblemG], boards.Where(row => combinedBoards.Matches(row)).ToArray());

            DownloadSearch.Query textOnly = new("g");
            Assert.Equal(DownloadStatusFilter.All, textOnly.Status);
            Assert.Equal(DownloadStatusFilter.All, default(DownloadSearch.Query).Status);
            Assert.Equal([threadActiveG, threadWaitingG, threadProblemG], threads.Where(row => textOnly.Matches(row)).ToArray());
        }
        finally
        {
            Texts.SetLanguage(previous);
        }
    }

    [Fact]
    public void StatusFilterRowsFilterCombineCopyAndResetInMainWindow() =>
        DownloadWindowFixture.Run(async fixture =>
        {
            MainWindow window = fixture.Window;
            Button filter = fixture.Find<Button>("DownloadFilterButton");
            RadioButton allRow = fixture.Find<RadioButton>("DownloadStatusFilterAll");
            RadioButton activeRow = fixture.Find<RadioButton>("DownloadStatusFilterActive");
            RadioButton waitingRow = fixture.Find<RadioButton>("DownloadStatusFilterWaiting");
            RadioButton problemsRow = fixture.Find<RadioButton>("DownloadStatusFilterProblems");
            Control searchBar = fixture.Find<Control>("DownloadSearchBar");
            Button copy = fixture.Find<Button>("CopyListUrlsButton");
            TabControl tabs = fixture.Find<TabControl>("DownloadsTabs");

            // Empty session hides the status filter button.
            fixture.ShowRows([], []);
            Assert.False(filter.IsVisible);

            DesktopThreadEntry[] threads =
            [
                ThreadEntry(1, board: "g", title: "Alpha active", activity: ThreadActivity.Downloading, downloads: new DownloadCounts(0, 1)),
                ThreadEntry(2, board: "g", title: "Beta waiting", activity: ThreadActivity.Pending),
                ThreadEntry(3, board: "g", title: "Alpha broken", activity: ThreadActivity.Finished, lastCheckFailure: SampleFailure),
                ThreadEntry(4, board: "sci", title: "Gamma broken", activity: ThreadActivity.SourceUnavailable)
            ];
            DesktopBoardEntry[] boards =
            [
                BoardEntry(10, "g", "Technology"),
                BoardEntry(11, "sci", "Science", lastCheckFailure: SampleFailure)
            ];
            fixture.ShowRows(threads, boards);

            Assert.True(filter.IsVisible);
            Assert.False(searchBar.IsVisible);
            Assert.Equal(DownloadStatusFilter.All, window.DownloadStatusFilter);
            Assert.False(window.HasActiveDownloadFilter);
            Assert.True(allRow.IsChecked);
            Assert.False(activeRow.IsChecked);
            Assert.False(waitingRow.IsChecked);
            Assert.False(problemsRow.IsChecked);
            AssertOption(allRow, "downloads.statusFilter.all", 4);
            AssertOption(activeRow, "downloads.statusFilter.active", 1);
            AssertOption(waitingRow, "downloads.statusFilter.waiting", 1);
            AssertOption(problemsRow, "downloads.statusFilter.problems", 2);

            Assert.True(filter.Focus(NavigationMethod.Tab));
            Assert.Same(filter, window.FocusManager!.GetFocusedElement());
            Click(fixture, filter);
            await BooruTestSupport.WaitAsync(() => filter.Flyout?.IsOpen == true && allRow.IsFocused,
                "the Downloads filter popup to focus its checked All row");
            RadioButton[] rows = [allRow, activeRow, waitingRow, problemsRow];
            double previousY = -1;
            double? countRight = null;
            foreach (RadioButton row in rows)
            {
                double y = row.TranslatePoint(default, TopLevel.GetTopLevel(row)!)!.Value.Y;
                Assert.True(y > previousY);
                previousY = y;
                TextBlock figure = Assert.Single(row.GetVisualDescendants().OfType<TextBlock>(), text => text.Classes.Contains("tnum"));
                double right = figure.TranslatePoint(new Point(figure.Bounds.Width, 0), TopLevel.GetTopLevel(row)!)!.Value.X;
                if (countRight is { } expectedRight) Assert.Equal(expectedRight, right, 1);
                countRight = right;
            }

            // Clicking Problems filters to the exact problem rows without opening the text search bar.
            Click(fixture, problemsRow);
            string expectedProblemsLabel = Texts.T("downloads.statusFilter.chip", Texts.T("downloads.statusFilter.problems"), 2);
            string expectedProblemsCopy = Texts.T("downloads.copyResultUrls", 2);
            await WaitUntilAsync(() => window.VisibleThreads.Count == 2 && window.VisibleBoards.Count == 1
                && AutomationProperties.GetName(problemsRow) == expectedProblemsLabel
                && AutomationProperties.GetName(copy) == expectedProblemsCopy && filter.Flyout?.IsOpen == false);
            fixture.Layout();

            Assert.Equal(DownloadStatusFilter.Problems, window.DownloadStatusFilter);
            Assert.True(window.HasActiveDownloadFilter);
            Assert.False(searchBar.IsVisible);
            Assert.True(problemsRow.IsChecked);
            Assert.False(allRow.IsChecked);
            Assert.Equal([3L, 4L], window.VisibleThreads.Select(row => row.WatchId).ToArray());
            Assert.Equal(expectedProblemsCopy, AutomationProperties.GetName(copy));

            // Clicking the already active row keeps it selected.
            Click(fixture, filter);
            Click(fixture, problemsRow);
            Assert.Equal(DownloadStatusFilter.Problems, window.DownloadStatusFilter);
            Assert.True(problemsRow.IsChecked);
            Assert.Equal(2, window.VisibleThreads.Count);

            // Combining with text search produces the exact intersection and scopes Copy URLs.
            window.FocusDownloadSearch();
            TextBox search = fixture.Find<TextBox>("DownloadSearchInput");
            await BooruTestSupport.WaitAsync(() => search.IsKeyboardFocusWithin, "the Downloads search field to own text input");
            search.Text = "Alpha";
            string filteredCopyLabel = Texts.T("downloads.copyResultUrls", 1);
            await WaitUntilAsync(() => window.VisibleThreads.Count == 1 && window.VisibleBoards.Count == 0
                && AutomationProperties.GetName(copy) == filteredCopyLabel);
            fixture.Layout();

            Assert.Equal([3L], window.VisibleThreads.Select(row => row.WatchId).ToArray());
            await window.Clipboard!.SetTextAsync("");
            ActionToolBar toolbar = fixture.Find<ActionToolBar>("WorkspaceListActions");
            if (toolbar.OverflowHost?.Children.Contains(copy) == true)
            {
                ToggleButton more = Assert.IsAssignableFrom<ToggleButton>(toolbar.More);
                Click(fixture, more);
            }
            Click(fixture, copy);
            TextBlock copied = fixture.Find<TextBlock>("CopyListUrlsStatus");
            await BooruTestSupport.WaitAsync(() => copied.IsEffectivelyVisible && copied.Text == Texts.T("downloads.listUrlsCopied", 1),
                "Copy URLs to confirm it copied one filtered URL");
            Assert.Equal(threads[2].Snapshot.Url, await window.Clipboard.TryGetTextAsync());

            // Switching to Boards updates the row counts for the Boards tab; Booru Watchers hides the filter button.
            tabs.SelectedItem = fixture.Find<TabItem>("BoardsTab");
            fixture.Layout();
            Assert.True(filter.IsVisible);
            AssertOption(allRow, "downloads.statusFilter.all", 2);
            AssertOption(activeRow, "downloads.statusFilter.active", 1);
            AssertOption(waitingRow, "downloads.statusFilter.waiting", 0);
            AssertOption(problemsRow, "downloads.statusFilter.problems", 1);

            window.SessionHost.Config.ShowBooruTools = true;
            fixture.CallWindow("RefreshWorkspace");
            tabs.SelectedItem = fixture.Find<TabItem>("BooruWatchersTab");
            fixture.Layout();
            Assert.False(filter.IsVisible);

            // Empty-state reset restores All when a status filter yields 0 hits in both tabs.
            tabs.SelectedItem = fixture.Find<TabItem>("ThreadsTab");
            fixture.Layout();
            fixture.Find<TextBox>("DownloadSearchInput").Text = "";
            if (fixture.Find<ToggleButton>("DownloadSearchButton").IsChecked == true)
                Click(fixture, fixture.Find<ToggleButton>("DownloadSearchButton"));
            fixture.ShowRows([ThreadEntry(20, board: "g", title: "Healthy", activity: ThreadActivity.Finished)], []);
            Click(fixture, filter);
            Click(fixture, waitingRow);
            Button emptyReset = fixture.Find<Button>("ThreadsEmptySearchButton");
            string resetLabel = Texts.T("downloads.statusFilter.reset");
            await WaitUntilAsync(() => window.DownloadStatusFilter == DownloadStatusFilter.Waiting
                && window.VisibleThreads.Count == 0 && emptyReset.IsVisible && Equals(emptyReset.Content, resetLabel));
            fixture.Layout();

            Assert.False(searchBar.IsVisible);
            Assert.Equal(Texts.T("emptyState.downloads.searchDescription"), fixture.Find<TextBlock>("ThreadsEmptyState").Text);
            Assert.False(fixture.Find<Button>("ThreadsEmptyImportButton").IsVisible);
            Assert.Equal(resetLabel, emptyReset.Content);

            Click(fixture, emptyReset);
            await WaitUntilAsync(() => window.DownloadStatusFilter == DownloadStatusFilter.All
                && window.VisibleThreads.Count == 1 && !emptyReset.IsVisible);
            fixture.Layout();

            Assert.False(searchBar.IsVisible);
            Assert.False(window.HasActiveDownloadFilter);
            Assert.True(allRow.IsChecked);
            Assert.False(waitingRow.IsChecked);
            Assert.False(emptyReset.IsVisible);
            Assert.False(fixture.Find<Border>("DownloadFilterBadge").IsVisible);
        }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));

    [Fact]
    public void StatusFilterLocalizationKeysExistInBuiltInsAndAllBundledLanguagePacks()
    {
        string[] keys =
        [
            "downloads.statusFilter.all",
            "downloads.statusFilter.active",
            "downloads.statusFilter.waiting",
            "downloads.statusFilter.problems",
            "downloads.statusFilter.chip",
            "downloads.statusFilter.reset"
        ];
        string previous = Texts.Language;
        try
        {
            Texts.Initialize();
            Assert.Empty(Texts.Warnings);
            Assert.Equal(10, Texts.BundledPackCodes().Count);

            foreach (string key in keys)
            {
                Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? en) && !string.IsNullOrWhiteSpace(en), "Missing EN: " + key);
                Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? de) && !string.IsNullOrWhiteSpace(de), "Missing DE: " + key);
            }

            foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
            {
                Texts.SetLanguage(code);
                Assert.Equal(code, Texts.Language);
                foreach (string key in keys)
                {
                    string? own = Texts.Own(key);
                    Assert.False(string.IsNullOrWhiteSpace(own), $"Missing {code}/{key}");
                    Assert.NotEqual(key, own);
                    if (key != "downloads.statusFilter.chip" && code != "en")
                        Assert.NotEqual(BuiltInCatalog.English[key], own);
                }

                string chip = Texts.T("downloads.statusFilter.chip", Texts.T("downloads.statusFilter.problems"), 3);
                Assert.Contains(Texts.T("downloads.statusFilter.problems"), chip, StringComparison.Ordinal);
                Assert.Contains("3", chip, StringComparison.Ordinal);
                Assert.DoesNotContain("{0}", chip, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", chip, StringComparison.Ordinal);
            }
        }
        finally
        {
            Texts.SetLanguage(previous);
        }
    }

    private static DesktopThreadEntry ThreadEntry(long id, string board = "g", string? title = null,
        ThreadActivity activity = ThreadActivity.Finished, RequestPolicyProgress? requestProgress = null,
        FailureInfo? lastCheckFailure = null, DownloadCounts downloads = default,
        ThreadContentStatus? content = null, ThreadWorkSnapshot? work = null)
    {
        string url = $"https://fixture.invalid/{board}/thread/{id}";
        ThreadSnapshot snapshot = new(new ResourceId("fixture", board, id.ToString()), url, title ?? $"Thread {id}",
            "/never/read", activity, ThreadSourceState.Active, requestProgress, 0, 0,
            new ReadOnlyDictionary<string, FailureInfo>(new Dictionary<string, FailureInfo>()), lastCheckFailure, downloads)
        {
            Content = content,
            Work = work
        };
        return new DesktopThreadEntry(id, snapshot, "Fixture", board);
    }

    private static DesktopBoardEntry BoardEntry(long id, string board, string name = "Board",
        RequestPolicyProgress? requestProgress = null, FailureInfo? lastCheckFailure = null) =>
        new(id, new BoardSnapshot(new ResourceId("fixture", board), $"https://fixture.invalid/{board}/", name,
            "/never/read", requestProgress, lastCheckFailure), "Fixture", name);

    private static ThreadWorkSnapshot CreateWork(string url, WorkIntent intent, params MediaWork[] media) =>
        new(url, intent, ThreadSourceStateValue.Active, null, false, media);

    private static MediaWork CreateMedia(string url, string id, MediaWorkStatus status, string? targetVolume = "fixture:known") => new()
    {
        ResourceUrl = url,
        Generation = 1,
        MediaIdentifier = id,
        DestinationPath = $"/never/read/{id}.jpg",
        TargetVolume = targetVolume,
        DownloadUrl = $"https://fixture.invalid/media/{id}.jpg",
        Status = status
    };

    private static void AssertOption(RadioButton row, string labelKey, int count)
    {
        string label = Texts.T(labelKey);
        CountedPopupOption option = Assert.IsType<CountedPopupOption>(row.Content);
        Assert.Equal(label, option.Label);
        Assert.Equal(count.ToString("N0", Texts.Culture), option.Count);
        Assert.Equal(Texts.T("downloads.statusFilter.chip", label, count), AutomationProperties.GetName(row));
    }

    private static void Click(DownloadWindowFixture fixture, Control control)
    {
        Assert.True(control.IsEffectivelyVisible);
        TopLevel root = TopLevel.GetTopLevel(control)!;
        Point point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, root)!.Value;
        root.MouseDown(point, MouseButton.Left);
        root.MouseUp(point, MouseButton.Left);
        fixture.Layout();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, deadline.Token);
    }
}
