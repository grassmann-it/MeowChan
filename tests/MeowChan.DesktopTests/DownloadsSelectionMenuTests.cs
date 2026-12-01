using System.Reflection;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
        long[] ids = Enumerable.Range(1, 10).Select(id => (long)id).ToArray();
        fixture.ShowThreads(ids.Select(id => Thread(id, status: id <= 3
            ? MediaWorkStatus.NeedsIntervention : MediaWorkStatus.Excluded)).ToArray(), 1, 2, 3);
        fixture.Select(ids[..9]);
        MenuItem action = FindItem(OpenMenu(fixture, keyboard), retry ? "watch.retry-media" : "watch.check");
        Assert.EndsWith("(3 of 9)", (string)action.Header!);

        // Remove the menu lead, revoke another target's eligibility, and make two other rows
        // eligible, including one that was outside the selection when the menu opened.
        fixture.ShowThreads(ids[1..].Select(id => Thread(id, status: id is 2 or 4 or 10
            ? MediaWorkStatus.NeedsIntervention : MediaWorkStatus.Excluded)).ToArray(), 2, 4, 10);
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
    public void TheOpenMenuRelocalizesTheFrozenCount() => RunWithGrid(fixture =>
    {
        fixture.ShowThreads([Thread(1), Thread(2)], 1);
        fixture.Select(1, 2);
        ContextMenu menu = OpenMenu(fixture, keyboard: true);
        MenuItem check = FindItem(menu, "watch.check");
        Assert.Equal("Check now (1 of 2)", check.Header);
        Texts.SetLanguage("de");
        fixture.Layout();
        Assert.Equal("Jetzt prüfen (1 von 2)", check.Header);
        menu.Close();
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RightClickAcrossRowProjectionRespectsFocus(bool moveFocus, bool returnFocus) => RunWithGrid(async fixture =>
    {
        fixture.ShowThreads([Thread(1), Thread(2)]);
        fixture.Select(1, 2);
        MainWindow window = fixture.Window;
        DataGrid grid = fixture.Threads;
        ThreadRow target = Assert.Single(grid.SelectedItems.OfType<ThreadRow>(), item => item.WatchId == 2);
        (Point point, InputElement hit) = HitThreadCell(fixture, target);

        // Route the gesture through the hit cell and hold the row frame between press and release.
        using Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        PointerPointProperties properties = new(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed);
        PointerPressedEventArgs press = new(hit, pointer, window, point, 0, properties, KeyModifiers.None);
        hit.RaiseEvent(press);
        Assert.True(press.Handled);
        var focus = window.FocusManager!;
        InputElement origin = Assert.IsAssignableFrom<InputElement>(focus.GetFocusedElement());
        Assert.True(grid.IsKeyboardFocusWithin);

        BeginRows(fixture, window.SessionHost.Projection);
        hit.RaiseEvent(new PointerReleasedEventArgs(hit, pointer, window, point, 1,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.RightButtonReleased), KeyModifiers.None, MouseButton.Right));
        pointer.Capture(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.SessionRowsApplying);
        Assert.Same(origin, focus.GetFocusedElement());
        ContextMenu menu = grid.ContextMenu!;
        Assert.False(menu.IsOpen);

        if (moveFocus)
        {
            TextBox input = fixture.Find<TextBox>("UrlInput");
            Point inputPoint = input.TranslatePoint(new Point(20, input.Bounds.Height / 2), window)!.Value;
            window.MouseDown(inputPoint, MouseButton.Left);
            window.MouseUp(inputPoint, MouseButton.Left);
            Assert.Same(input, focus.GetFocusedElement());
            Assert.True(window.SessionRowsApplying);
            // Keep the clicked row in the grid, but exercise the pending menu's late-selection branch.
            grid.SelectedItems.Remove(target);
            if (returnFocus)
            {
                Assert.True(origin.Focus(NavigationMethod.Tab));
                Assert.Same(origin, focus.GetFocusedElement());
            }
        }

        FinishRows(fixture);
        if (moveFocus)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.True(grid.IsEffectivelyVisible);
            Assert.Contains(target, grid.ItemsSource.Cast<ThreadRow>());
            Assert.False(menu.IsOpen);
            Assert.Equal(1L, Assert.Single(window.SelectedThreadsForTests()).WatchId);
            return;
        }
        await BooruTestSupport.WaitAsync(() => menu.IsOpen, "the selected rows' context menu");
        Assert.Equal(new long[] { 1, 2 }, window.SelectedThreadsForTests().Select(thread => thread.WatchId).Order());
        Assert.False(FindItem(menu, "thread.read").IsEnabled);
        menu.Close();
    });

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
            using HttpClient client = new(new OfflineTransport());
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
            using PerformanceDiagnostics.DiagnosticRun trace = PerformanceDiagnostics.BeginRun("downloads-delete", "fixture", "paused-watches");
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

    private static (Point Point, InputElement Hit) HitThreadCell(DownloadWindowFixture fixture, ThreadRow target)
    {
        MainWindow window = fixture.Window;
        DataGrid grid = fixture.Threads;
        grid.ScrollIntoView(target, null);
        fixture.Layout();

        DataGridRowsPresenter? presenter = grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        Rect viewport = WindowBounds(presenter).Intersect(WindowBounds(grid)).Intersect(new Rect(window.ClientSize));
        DataGridRow[] rows = grid.GetVisualDescendants().OfType<DataGridRow>()
            .Where(row => ReferenceEquals(row.DataContext, target) && row.IsEffectivelyVisible).ToArray();
        Assert.True(rows.Length == 1, $"Watch {target.WatchId} has {rows.Length} visible row containers. "
            + $"Grid={WindowBounds(grid)}, rows viewport={viewport}, client={window.ClientSize}.");
        DataGridRow row = rows[0];
        DataGridCell[] cells = row.GetVisualDescendants().OfType<DataGridCell>().ToArray();
        DataGridCell? cell = cells.FirstOrDefault(candidate => candidate is
            { IsEffectivelyVisible: true, IsArrangeValid: true, Bounds.Width: > 10, Bounds.Height: > 0 });
        Rect cellBounds = WindowBounds(cell);
        Rect visibleCell = cellBounds.Intersect(viewport);
        foreach (Visual ancestor in cell?.GetVisualAncestors() ?? [])
            if (ancestor.ClipToBounds) visibleCell = visibleCell.Intersect(WindowBounds(ancestor));

        string geometry = $"Watch {target.WatchId}, row={WindowBounds(row)}, cell={cellBounds}, visible cell={visibleCell}, "
            + $"grid={WindowBounds(grid)}, rows viewport={viewport}, client={window.ClientSize}.";
        Assert.True(visibleCell is { Width: > 0, Height: > 0 },
            $"No visible arranged cell at gesture entry. {geometry} Realized cells=["
            + string.Join(" | ", cells.Select(c => $"bounds={c.Bounds}, visible={c.IsEffectivelyVisible}, arranged={c.IsArrangeValid}")) + "].");

        // Choose the point from layout before checking the route, so an overlay fails at gesture entry.
        Point point = new(visibleCell.X + Math.Min(20, visibleCell.Width / 2), visibleCell.Center.Y);
        InputElement? hit = window.InputHitTest(point) as InputElement;
        Visual[] route = hit?.GetSelfAndVisualAncestors().ToArray() ?? [];
        DataGridRow? hitRow = route.OfType<DataGridRow>().FirstOrDefault();
        string hitRoute = string.Join(" -> ", route.Select(visual =>
            visual is Control { Name: { Length: > 0 } name } ? $"{visual.GetType().Name}#{name}" : visual.GetType().Name));
        Assert.True(hit != null && ReferenceEquals(route.OfType<DataGridCell>().FirstOrDefault(), cell)
            && ReferenceEquals(hitRow, row),
            $"Right-click at {point} did not reach the expected cell and row. {geometry} "
            + $"Hit watch={(hitRow?.DataContext as ThreadRow)?.WatchId}, hit route=[{hitRoute}].");
        return (point, hit!);

        Rect WindowBounds(Visual? visual) => visual != null && visual.TranslatePoint(default, window) is Point origin
            ? new Rect(origin, visual.Bounds.Size) : default;
    }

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
