using System.Reflection;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Boards.FourChan;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Diagnostics;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;
using Pointer = Avalonia.Input.Pointer;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsSelectionMenuTests
{
    private static readonly string[] CheckCommands = ["watch.check", "watch.retry-media"];
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [Fact]
    public void LeadGettersMaterializeEachSelectionOnce() => RunWithGrid(fixture =>
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var thread = Thread(1);
        var board = new DesktopBoardEntry(3, new BoardSnapshot(new("offline", "a"),
            "https://downloads.invalid/a/", "Board", "", null, null), "Offline fixture", "/a/");
        fixture.ShowRows([thread, Thread(2)], [board]);
        fixture.Select(1, 2);
        var boards = fixture.Find<DataGrid>("BoardsDataGrid");
        boards.SelectedItem = Assert.Single(boards.ItemsSource!.Cast<BoardRow>());

        Check<ThreadRow>("Thread", fixture.Threads.SelectedItems.Cast<ThreadRow>().First(), 2);
        Check<BoardRow>("Board", (BoardRow)boards.SelectedItem!, 3);
        return Task.CompletedTask;

        void Check<T>(string kind, T first, long leadId) where T : class
        {
            Type windowType = typeof(MainWindow);
            var selection = windowType.GetMethod("Selected" + kind + "s", members)!
                .CreateDelegate<Func<T[]>>(fixture.Window);
            var lead = windowType.GetProperty("Lead" + kind, members)!.GetMethod!
                .CreateDelegate<Func<T?>>(fixture.Window);
            var id = windowType.GetField("_" + kind.ToLowerInvariant() + "LeadId", members)!;
            T[] current = selection();
            Assert.NotEmpty(current);
            long oneSelection = Allocated(selection);
            id.SetValue(fixture.Window, leadId);
            Assert.Same(current[^1], lead());
            long hit = Allocated(lead);
            id.SetValue(fixture.Window, -1L);
            Assert.Same(first, lead());
            long fallback = Allocated(lead);
            Assert.True(hit < 2 * oneSelection && fallback < 2 * oneSelection,
                $"{kind}, bytes per call: selection {oneSelection}, lead hit {hit}, fallback {fallback}.");
        }

        static long Allocated<T>(Func<T> read)
        {
            for (int i = 0; i < 32; i++) read();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 128; i++) read();
            return (GC.GetAllocatedBytesForCurrentThread() - before) / 128;
        }
    });

    [Fact]
    public void LeadFollowsTheAppliedSearchAndIsUnavailableDuringReconciliation() => RunWithGrid(async fixture =>
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var lead = typeof(MainWindow).GetProperty("LeadThread", members)!.GetMethod!
            .CreateDelegate<Func<ThreadRow?>>(fixture.Window);
        var leadId = typeof(MainWindow).GetField("_threadLeadId", members)!;
        var applying = typeof(MainWindow).GetField("_sessionRowsApplying", members)!;
        fixture.ShowThreads([Thread(1), Thread(2)]);
        fixture.Select(1, 2);
        leadId.SetValue(fixture.Window, 2L);
        Assert.Equal(2L, lead()?.WatchId);

        fixture.Window.FocusDownloadSearch();
        fixture.Find<TextBox>("DownloadSearchInput").Text = "Thread 1";
        await BooruTestSupport.WaitAsync(() => fixture.Window.VisibleThreads.Count == 1
            && !(bool)applying.GetValue(fixture.Window)!, "the filtered selection");
        leadId.SetValue(fixture.Window, 2L);
        Assert.Equal(1L, lead()?.WatchId);
        applying.SetValue(fixture.Window, true);
        try { Assert.Null(lead()); }
        finally { applying.SetValue(fixture.Window, false); }
    });

    [Fact]
    public void DownloadRowMenuKeepsItsSectionsAndDirectCommands() => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1)], 1);
        fixture.Select(1);
        ContextMenu menu = OpenMenu(fixture, keyboard: true);
        Assert.Equal(new[]
        {
            "thread.read", "gallery.open", "thread.details", "thread.show-in-media", "|",
            "export.open-html-dialog", "selection.copy-links", "location.open-folder", "location.open-source", "|",
            "watch.check", "watch.retry-media", "rules.edit-scope", "|", "watch.remove"
        }, menu.Items.Where(row => row is not MenuItem { Tag: "storage.confirm" or "priority.menuHigh" or "priority.menuNormal" })
            .Select(row => row is MenuItem item ? (string)item.Tag! : "|"));
        Assert.All(menu.Items.OfType<MenuItem>(), row => Assert.Empty(row.Items));
        Assert.Contains("danger", FindItem(menu, "watch.remove").Classes);
        menu.Close();
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothGesturesShowTheExecutableSubsetOfTheSelection(bool keyboard) => RunWithGrid(fixture =>
    {
        foreach ((int eligible, int selected) in new[] { (0, 9), (1, 9), (9, 9), (1, 1) })
        {
            long[] ids = Enumerable.Range(1, selected).Select(id => (long)id).ToArray();
            fixture.ShowThreads(ids.Select(id => Thread(id, status: id <= eligible
                ? MediaWorkStatus.NeedsIntervention : MediaWorkStatus.Excluded)).ToArray(), ids.Take(eligible).ToArray());
            fixture.Select(ids);
            ContextMenu menu = OpenMenu(fixture, keyboard);
            foreach (string command in CheckCommands)
            {
                MenuItem item = FindItem(menu, command);
                string label = CommandCatalog.Label(command);
                if (selected > 1) label += $" ({eligible} of {selected})";
                Assert.Equal(label, item.Header);
                Assert.Equal(label, AutomationProperties.GetName(item));
                Assert.Equal(eligible > 0, item.Command!.CanExecute(null));
                if (eligible == 0) Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(item)));
            }
            menu.Close();
            fixture.Layout();
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void ActivationSkipsRemovedAndNewlyIneligibleTargetsAndNeverAddsNewOnes(bool keyboard, bool retry) => RunWithGrid(async fixture =>
    {
        // The menu revalidates the targets of an ordinary retry on an already confirmed volume.
        DesktopThreadEntry Row(long id, bool eligible) =>
            Thread(id, directory: Path.Combine(fixture.Window.SessionHost.Config.DownloadPath, "thread-" + id),
                status: eligible ? MediaWorkStatus.NeedsIntervention : MediaWorkStatus.Excluded, targetVolume: "fixture-volume");

        long[] ids = Enumerable.Range(1, 10).Select(id => (long)id).ToArray();
        fixture.ShowThreads(ids.Select(id => Row(id, id <= 3)).ToArray(), 1, 2, 3);
        fixture.Select(ids[..9]);
        MenuItem action = FindItem(OpenMenu(fixture, keyboard), retry ? "watch.retry-media" : "watch.check");
        Assert.EndsWith("(3 of 9)", (string)action.Header!);

        // Remove the menu lead, revoke another target's eligibility, and make two other rows
        // eligible, including one that was outside the selection when the menu opened.
        fixture.ShowThreads(ids[1..].Select(id => Row(id, id is 2 or 4 or 10)).ToArray(), 2, 4, 10);
        fixture.Select(ids[1..]);

        using PerformanceDiagnostics.DiagnosticRun trace = PerformanceDiagnostics.BeginRun("downloads-menu", "fixture", "offline-rows");
        Assert.True(action.Command!.CanExecute(null));
        action.Command.Execute(null);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        while (fixture.WindowField<bool>("_selectionCommandRunning")) await Task.Delay(10, deadline.Token);
        string?[] accepted = trace.Snapshot().Events
            .Where(entry => entry.Phase == "host.command.admission" && entry.Outcome == "accepted")
            .Select(entry => entry.Watch).ToArray();
        string expected = retry ? "2" : new DiagnosticTarget(DiagnosticTargetKind.Thread, 2).ToString();
        Assert.Equal(new[] { expected }, accepted);
    });

    [Fact]
    public void TheCheckMenuEntryExplainsTheGlobalPause() => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1)], 1);
        fixture.Select(1);
        fixture.SetSessionPaused(true);
        ContextMenu menu = OpenMenu(fixture, keyboard: true);
        MenuItem check = FindItem(menu, "watch.check");
        Assert.False(check.Command!.CanExecute(null));
        Assert.Contains(Texts.T("check.paused"), AutomationProperties.GetHelpText(check));
        menu.Close();

        fixture.SetSessionPaused(false);
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        menu = OpenMenu(fixture, keyboard: true);
        check = FindItem(menu, "watch.check");
        Assert.False(check.Command!.CanExecute(null));
        Assert.Contains(Texts.T("menu.unavailable.nothingToCheck"), AutomationProperties.GetHelpText(check));
        menu.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public void DownloadMenuRefreshReachesCheckAndRetryAfterLanguageChange() => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1), Thread(2)], 1);
        fixture.Select(1, 2);
        ContextMenu menu = OpenMenu(fixture, keyboard: true);
        MenuItem check = FindItem(menu, "watch.check");
        var retry = FindItem(menu, "watch.retry-media");
        Assert.Equal("Check now (1 of 2)", check.Header);
        Assert.StartsWith(CommandCatalog.Label("watch.retry-media"), Assert.IsType<string>(retry.Header));
        Texts.SetLanguage("de");
        fixture.Layout();
        Assert.Equal("Jetzt prüfen (1 von 2)", check.Header);
        Assert.StartsWith(CommandCatalog.Label("watch.retry-media"), Assert.IsType<string>(retry.Header));
        menu.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public void RightClickOpensTheMenuAfterAnInterveningRowProjection() => RunWithGrid(async fixture =>
    {
        fixture.ShowThreads([Thread(1), Thread(2)]);
        fixture.Select(1, 2);
        MainWindow window = fixture.Window;
        DataGrid grid = fixture.Threads;
        RightPressRow(window, grid, window.UrlList.Single(row => row.WatchId == 2));

        // Force a refresh to begin between the routed press and the deferred menu callback.
        BeginRows(fixture, window.SessionHost.Projection);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.SessionRowsApplying);
        ContextMenu menu = grid.ContextMenu!;
        Assert.False(menu.IsOpen);
        FinishRows(fixture);

        await BooruTestSupport.WaitAsync(() => menu.IsOpen, "the selected rows' context menu");
        Assert.Equal(new long[] { 1, 2 }, window.SelectedThreadsForTests().Select(thread => thread.WatchId).Order());
        Assert.False(FindItem(menu, "thread.read").IsEnabled);
        menu.Close();
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void FocusLossDiscardsThePendingRightClickAcrossAProjection(bool deactivateWindow, bool returnFocus) => RunWithGrid(async fixture =>
    {
        fixture.ShowThreads([Thread(1), Thread(2)]);
        fixture.Select(1, 2);
        MainWindow window = fixture.Window;
        DataGrid grid = fixture.Threads;
        ThreadRow target = window.UrlList.Single(row => row.WatchId == 2);
        ContextMenu menu = grid.ContextMenu!;
        int openings = 0;
        menu.Opened += (_, _) => ++openings;

        RightPressRow(window, grid, target);
        Assert.True(grid.IsKeyboardFocusWithin);
        InputElement origin = Assert.IsAssignableFrom<InputElement>(window.FocusManager!.GetFocusedElement());
        BeginRows(fixture, window.SessionHost.Projection);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.SessionRowsApplying);
        Assert.False(menu.IsOpen);

        if (deactivateWindow)
        {
            Assert.True(window.IsActive);
            window.PlatformImpl!.Deactivated?.Invoke();
            Assert.False(window.IsActive);
        }
        else
        {
            Assert.True(fixture.Find<TextBox>("UrlInput").Focus());
            Assert.False(grid.IsKeyboardFocusWithin);
        }

        // Keep the row visible so an obsolete request could still reselect it.
        grid.SelectedItems.Remove(target);
        if (deactivateWindow)
        {
            window.PlatformImpl!.Activated?.Invoke();
            Assert.True(window.IsActive);
        }
        if (returnFocus)
        {
            if (!origin.IsFocused) Assert.True(origin.Focus());
            Assert.Same(origin, window.FocusManager!.GetFocusedElement());
            Assert.True(grid.IsKeyboardFocusWithin);
        }
        Assert.True(window.SessionRowsApplying);
        FinishRows(fixture);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

        Assert.Contains(target, grid.ItemsSource!.Cast<ThreadRow>());
        Assert.Equal(new long[] { 1 }, window.SelectedThreadsForTests().Select(row => row.WatchId));
        Assert.False(menu.IsOpen);
        Assert.Equal(0, openings);

        RightPressRow(window, grid, target);
        await BooruTestSupport.WaitAsync(() => menu.IsOpen, "a fresh right-click's context menu");
        Assert.Equal(new long[] { 2 }, window.SelectedThreadsForTests().Select(row => row.WatchId));
        Assert.Equal(1, openings);
        menu.Close();
    });

    private static void RightPressRow(MainWindow window, DataGrid grid, ThreadRow target)
    {
        DataGridRow row = Assert.Single(grid.GetVisualDescendants().OfType<DataGridRow>(),
            candidate => candidate.IsEffectivelyVisible && ReferenceEquals(candidate.DataContext, target));

        // Route from the realized row to control dispatch ordering. The selection smoke covers hit testing.
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        PointerPointProperties properties = new(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed);
        Point point = row.TranslatePoint(default, window)!.Value;
        PointerPressedEventArgs press = new(row, pointer, window, point, 0, properties, KeyModifiers.None);
        row.RaiseEvent(press);
        Assert.True(press.Handled);
    }

    [Fact]
    public void RightClickOnBlankGridSpaceClosesTheMenuAndPreservesTheSelection() => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1), Thread(2)]);
        fixture.Select(1, 2);
        MainWindow window = fixture.Window;
        DataGrid grid = FindByAutomationId<DataGrid>(window, "ThreadsDataGrid");
        Point blank = grid.TranslatePoint(new Point(grid.Bounds.Width - 24, grid.Bounds.Height / 2), window)!.Value;
        InputElement hit = Assert.IsAssignableFrom<InputElement>(window.InputHitTest(blank));
        Assert.Contains(grid, hit.GetSelfAndVisualAncestors());
        Assert.DoesNotContain(hit.GetSelfAndVisualAncestors(), visual => visual is DataGridRow);

        ContextMenu menu = OpenMenu(fixture, keyboard: true);
        MenuItem copy = Assert.Single(menu.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetAutomationId(item) == "selection.copy-links");
        Assert.True(copy.Command?.CanExecute(copy.CommandParameter));

        // Route the press from the verified grid target. The headless popup's
        // light-dismiss layer otherwise receives the press before the grid.
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        PointerPointProperties properties = new(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed);
        hit.RaiseEvent(new PointerPressedEventArgs(hit, pointer, window, blank, 0, properties, KeyModifiers.None));
        fixture.Layout();

        Assert.False(menu.IsOpen);
        Assert.Equal(new long[] { 1, 2 }, window.SelectedThreadsForTests().Select(row => row.WatchId).Order());
        return Task.CompletedTask;
    });

    [Fact]
    public void DeleteAfterBatchExportRemovesTheOriginalSelectionAcrossProjections()
        => BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable testPlatform = BooruReviewTestPlatform.Enter();
            Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
            using TempDirectory profile = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "Downloads"), FirstRunSetupVersion = 1,
                WorkspaceMode = "Advanced", Language = "en", WindowWidth = 1240, WindowHeight = 900,
                DownloadsPaused = true, SaveUrlsOnExit = false
            }.SaveConfig(profile.Path);
            string[] urls = Enumerable.Range(1000, 5).Select(WatchUrl).ToArray();
            string[] files = await SeedArchiveAsync(profile.Path, urls);
            using OfflineTransport transport = new();
            using HttpClient client = new(transport, disposeHandler: false);
            await using DesktopSessionHost host = new(profile.Path, [new FourChanImageBoard(client)],
                updateSessionFactory: (path, config) => new UpdateSession(path, config, disableEnvironment: () => "1"));
            await using MainWindow window = new(host) { Classes = { MotionPolicy.OffClass } };
            DownloadWindowFixture fixture = new(window, host);
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await window.StartupTimingRestoreTask.WaitAsync(Deadline);
            Assert.True(host.IsPaused);

            List<long> added = [];
            foreach (string url in urls)
                added.Add(Assert.IsType<long>((await host.AddAsync(url).WaitAsync(Deadline)).WatchId));
            RefreshRows(fixture);
            Assert.Equal(added.Order(), window.VisibleThreads.Select(row => row.WatchId).Order());
            FieldInfo shortcutSnapshot = typeof(ShortcutService).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic)!;
            shortcutSnapshot.SetValue(null, EffectiveShortcutBindings.Build(platform: ShortcutPlatform.MacOS));
            Assert.True(MainWindow.DownloadsMatches(new KeyEventArgs { Key = Key.Delete }, "watch.remove"));
            Assert.True(MainWindow.DownloadsMatches(new KeyEventArgs { Key = Key.Back, KeyModifiers = KeyModifiers.Meta }, "watch.remove"));
            shortcutSnapshot.SetValue(null, EffectiveShortcutBindings.Build(platform: ShortcutPlatform.Windows));

            DataGrid grid = FindByAutomationId<DataGrid>(window, "ThreadsDataGrid");
            Assert.True(grid.Focus());
            Assert.True(Press(grid, Key.A, KeyModifiers.Control));
            Assert.Equal(added.Order(), window.SelectedThreadsForTests().Select(row => row.WatchId).Order());
            Assert.True(Press(grid, Key.E, KeyModifiers.Control));
            Assert.Equal(MainWindow.WorkspacePage.Archive, window.SelectedPage);
            fixture.Layout();
            Button close = FindByAutomationId<Button>(window.ArchivePage, "ArchiveExportClose");
            await BooruTestSupport.WaitAsync(() => close.IsEffectivelyVisible && close.IsEnabled, "export close button");
            FindByAutomationId<Expander>(window.ArchivePage, "ArchiveExportScopeDetails").IsExpanded = true;
            fixture.Layout();
            TextBlock summary = FindByAutomationId<TextBlock>(window.ArchivePage, "ArchiveExportSummary");
            Assert.Equal(urls.Length + 1, summary.Text!.Split('\n').Length);
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Downloads
                && !window.SessionRowsApplying && ReferenceEquals(grid, window.FocusManager!.GetFocusedElement()),
                "restored Downloads grid focus and completed rows");
            long[] frozen = window.SelectedThreadsForTests().Select(row => row.WatchId).ToArray();
            Assert.Equal(added.Order(), frozen.Order());

            // The normal capture worker keeps publishing and executing host commands. Drive only the
            // shell's application of those frames, with the Delete continuation held between steps.
            fixture.WindowField<CoalescedUiUpdate>("_sessionRefresh").Dispose();
            using PerformanceDiagnostics.DiagnosticRun trace = PerformanceDiagnostics.BeginRun("downloads-delete", "fixture", "paused-watches", countEveryEvent: true);
            long sixth = await DeleteAcrossFramesAsync(fixture, grid, frozen);
            await BooruTestSupport.WaitAsync(() => !fixture.WindowField<bool>("_selectionCommandRunning"), "selection command completion");
            DesktopSessionProjection final = await host.CaptureProjectionAsync().WaitAsync(Deadline);
            RefreshRows(fixture);

            PerformanceEvent[] events = trace.Snapshot().Events;
            string CommandsFor(long id)
            {
                PerformanceEvent[] admissions = events.Where(entry => entry.Phase == "host.command.admission"
                    && entry.Watch == id.ToString()).ToArray();
                return string.Join(",", admissions.Select(entry => entry.Outcome + "/" + string.Join(",",
                    events.Where(end => end.Request == entry.Request && end.Phase == "host.command" && end.Outcome == "end")
                        .Select(end => end.Outcome))));
            }
            string Describe(IEnumerable<long> session, IEnumerable<long> visible, Func<long, string> commands) =>
                $"Frozen [{string.Join(",", frozen)}], host admission/completion [{string.Join(", ", frozen.Append(sixth)
                    .Select(id => $"{id}={commands(id)}"))}], session [{string.Join(",", session.Order())}], visible [{string.Join(",", visible.Order())}]";
            string expected = Describe([sixth], [sixth], id => id == sixth ? "" : "accepted/end");
            string actual = Describe(final.View.Threads.Select(row => row.WatchId), grid.ItemsSource.Cast<ThreadRow>().Select(row => row.WatchId), CommandsFor);
            if (actual != expected) Assert.Fail($"Expected {expected}{Environment.NewLine}Actual {actual}");

            await using (ArchiveReader reader = await host.OpenArchiveReaderAsync(CancellationToken.None))
            {
                ResourceId[] expectedArchiveIds = urls.Append(WatchUrl(1005))
                    .Select(url => new ResourceId("4chan", "g", url.Split('/')[^1])).ToArray();
                IReadOnlyList<ResourceId> archiveIds = await reader.SelectThreadIdsAsync(new ArchiveThreadQuery(), CancellationToken.None);
                Assert.True(archiveIds.OrderBy(id => id.Thread, StringComparer.Ordinal).SequenceEqual(expectedArchiveIds),
                    $"Expected archive threads 4chan/g/1000–1005. Found [{string.Join(", ", archiveIds.Select(id => $"{id.Source}/{id.Board}/{id.Thread}"))}].");
            }
            Assert.All(files, file => Assert.Equal("saved media", File.ReadAllText(file)));

            FeedbackToastContent undo = Assert.Single(window.GetVisualDescendants().OfType<FeedbackToastContent>(),
                toast => toast.ActionButton is { } action
                    && ControlAutomationPeer.CreatePeerForElement(action)?.GetAutomationId() == "FeedbackToastActionButton"
                    && AutomationProperties.GetName(action) == Texts.T("watch.undo"));
            Assert.Equal(Texts.T("watch.removed", urls.Length), undo.Message);
            await undo.RunActionAsync().WaitAsync(Deadline);
            DesktopSessionProjection restored = await host.CaptureProjectionAsync().WaitAsync(Deadline);
            Assert.True(Press(FindByAutomationId<TextBox>(window, "UrlInput"), Key.F6, KeyModifiers.None));
            fixture.Layout();
            var flyout = window.AdmissionFlyoutForTests;
            Assert.True(flyout.IsOpen);
            TextBox report = FindByAutomationId<TextBox>((Control)flyout.Content!, "admission.results");
            string[] reportLines = report.Text!.Split(["\r\n", "\n"], StringSplitOptions.None);
            Assert.Equal(urls.Select(url => $"{Texts.T("admission.added")} · {url}").Order(), reportLines.Order());
            Assert.Equal(urls.Append(WatchUrl(1005)).Order(), restored.View.Threads.Select(row => row.Snapshot.Url).Order());
            Assert.Equal(sixth, Assert.Single(restored.View.Threads, row => row.Snapshot.Url == WatchUrl(1005)).WatchId);
        });

    private static async Task<long> DeleteAcrossFramesAsync(DownloadWindowFixture fixture, DataGrid grid, long[] frozen)
    {
        DesktopSessionHost host = fixture.Window.SessionHost;
        var commands = (SemaphoreSlim)typeof(DesktopSessionHost).GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
        using SelectionContinuations continuations = new();
        Assert.True(await commands.WaitAsync(Deadline));
        try { continuations.Run(() => Assert.True(Press(grid, Key.Delete, KeyModifiers.None))); }
        finally { commands.Release(); }

        Action firstRemoval = await continuations.NextAsync();
        DesktopSessionProjection firstFrame = host.Projection;
        Assert.Equal(frozen[1..].Order(), firstFrame.View.Threads.Select(row => row.WatchId).Order());
        Assert.True(await commands.WaitAsync(Deadline));
        try
        {
            continuations.Run(firstRemoval);
            BeginRows(fixture, firstFrame);
        }
        finally { commands.Release(); }

        continuations.Run(await continuations.NextAsync());
        Assert.Equal(frozen[2..].Order(), host.Projection.View.Threads.Select(row => row.WatchId).Order());
        Task firstApplied = fixture.WindowField<TaskCompletionSource>("_sessionRowsApplied").Task;
        Assert.False(firstApplied.IsCompleted);
        long sixth = Assert.IsType<long>((await host.AddAsync(WatchUrl(1005)).WaitAsync(Deadline)).WatchId);
        DesktopSessionProjection secondFrame = host.Projection;
        FinishRows(fixture);
        Assert.True(firstApplied.IsCompletedSuccessfully);
        BeginRows(fixture, secondFrame);
        Assert.True(fixture.Window.SessionRowsApplying);
        continuations.Run(await continuations.NextAsync());
        FinishRows(fixture);
        return sixth;
    }

    private static void BeginRows(DownloadWindowFixture fixture, DesktopSessionProjection projection) =>
        typeof(MainWindow).GetMethod("BeginSessionRows", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(fixture.Window, [projection]);

    private static void FinishRows(DownloadWindowFixture fixture)
    {
        fixture.CallWindow("ContinueSessionRows");
        fixture.Layout();
        Assert.False(fixture.Window.SessionRowsApplying);
    }

    private static void RefreshRows(DownloadWindowFixture fixture)
    {
        fixture.CallWindow("RefreshSession");
        fixture.Layout();
        Assert.False(fixture.Window.SessionRowsApplying);
    }

    private static async Task<string[]> SeedArchiveAsync(string profile, string[] urls)
    {
        using ProfileLease lease = ProfileLease.Acquire(profile);
        await using ArchiveCatalog catalog = await ArchiveCatalog.OpenAsync(profile, lease);
        List<string> files = [];
        foreach (string url in urls)
        {
            string thread = url.Split('/')[^1];
            string directory = Path.Combine(profile, "Downloads", thread);
            Directory.CreateDirectory(directory);
            string file = Path.Combine(directory, "reader.png");
            await File.WriteAllTextAsync(file, "saved media");
            files.Add(file);
            await catalog.CaptureAsync(new CapturedThreadSnapshot(new ResourceId("4chan", "g", thread), url,
                "Selection fixture " + thread, ThreadSourceState.Archived, DateTimeOffset.UtcNow, directory,
                [new CapturedPost(thread, 0, PostFieldPresence.All, Html: "Saved post")]));
        }
        return files.ToArray();
    }

    private static string WatchUrl(int thread) => "https://boards.4chan.org/g/thread/" + thread;

    private static T FindByAutomationId<T>(Control root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(),
            control => ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId() == id);

    private static bool Press(Control grid, Key key, KeyModifiers modifiers)
    {
        KeyEventArgs input = new() { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };
        grid.RaiseEvent(input);
        return input.Handled;
    }

    private sealed class SelectionContinuations : SynchronizationContext, IDisposable
    {
        private readonly Channel<Action> _pending = Channel.CreateUnbounded<Action>();

        public override void Post(SendOrPostCallback callback, object? state)
        {
            void Resume() => Run(() => callback(state));
            if (!_pending.Writer.TryWrite(Resume)) Dispatcher.UIThread.Post(Resume);
        }

        internal void Run(Action action)
        {
            SynchronizationContext? previous = Current;
            SetSynchronizationContext(this);
            try { action(); }
            finally { SetSynchronizationContext(previous); }
        }

        internal Task<Action> NextAsync() => _pending.Reader.ReadAsync().AsTask().WaitAsync(Deadline);

        public void Dispose()
        {
            _pending.Writer.TryComplete();
            while (_pending.Reader.TryRead(out Action? resume)) Dispatcher.UIThread.Post(resume);
        }
    }

    private sealed class OfflineTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Paused selection fixture requested network access.");
    }

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));

    private static ContextMenu OpenMenu(DownloadWindowFixture fixture, bool keyboard)
    {
        MainWindow window = fixture.Window;
        DataGrid grid = fixture.Threads;
        Assert.True(grid.Focus());
        if (keyboard)
        {
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        }
        else
        {
            object item = grid.SelectedItems[0]!;
            grid.ScrollIntoView(item, null);
            fixture.Layout();
            DataGridRow row = Assert.Single(grid.GetVisualDescendants().OfType<DataGridRow>(),
                candidate => ReferenceEquals(candidate.DataContext, item) && candidate.IsEffectivelyVisible && candidate.Bounds.Height > 0);
            Point point = row.TranslatePoint(new Point(20, row.Bounds.Height / 2), window)!.Value;
            Visual? hit = window.InputHitTest(point) as Visual;
            Assert.Same(row, hit?.GetSelfAndVisualAncestors().OfType<DataGridRow>().FirstOrDefault());
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
        }
        fixture.Layout();
        ContextMenu menu = grid.ContextMenu!;
        Assert.True(menu.IsOpen);
        return menu;
    }

    private static MenuItem FindItem(ContextMenu menu, string command) =>
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, command));
}
