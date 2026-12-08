using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

/// <summary>
/// Host contracts using real controls, an owned dispatcher, and in-memory ports.
/// </summary>
[Collection("Localization")]
public sealed class BooruPageHostContractTests
{
    [Fact]
    public void TheActualViewAndAllThreePartsStayInsideThePage() => BooruComponentDispatcher.Run(() =>
    {
        RecordingPorts ports = new();
        using BooruPage page = new(ports.Services);
        BooruWorkbenchView view = Assert.IsType<BooruWorkbenchView>(page.Content);
        Assert.Same(page.View, view);
        Assert.Same(page.Model, view.Model);
        Assert.Equal("BooruPage", page.Name);
        Assert.Equal("BooruWorkbenchView", view.Name);

        Grid layout = Assert.IsType<Grid>(view.Content);
        Assert.Equal(3, layout.RowDefinitions.Count);
        Assert.Equal(3, layout.Children.Count);
        Border heading = Assert.IsType<Border>(layout.Children[0]);
        Border surface = Assert.IsType<Border>(layout.Children[1]);
        Border notes = Assert.IsType<Border>(layout.Children[2]);
        Assert.Same(view.Header, heading.Child);
        Assert.Contains(view.Tabs, view.Header.GetLogicalDescendants());
        Assert.DoesNotContain(view.Tabs, view.Body.GetLogicalDescendants());
        Assert.Contains("workspace-section-flush", surface.Classes);
        ScrollViewer scroll = Assert.IsType<ScrollViewer>(surface.Child);
        Assert.Same(view.Body, scroll.Content);
        Assert.Equal(ScrollBarVisibility.Disabled, scroll.HorizontalScrollBarVisibility);
        Assert.Equal(ScrollBarVisibility.Disabled, scroll.VerticalScrollBarVisibility);
        Assert.Same(view.Footer, notes.Child);
        Assert.Equal(0, Grid.GetRow(heading));
        Assert.Equal(1, Grid.GetRow(surface));
        Assert.Equal(2, Grid.GetRow(notes));
        AssertNoRemoteWork(ports);
        Assert.Equal(0, ports.ListReads);
    });

    [Fact]
    public void BothRealWorkbenchTabsAndTheirContentNamesArePreserved() => BooruComponentDispatcher.Run(() =>
    {
        RecordingPorts ports = new();
        using BooruPage page = new(ports.Services);
        TabControl tabs = page.View.Tabs;
        Assert.Equal(BooruWorkbenchView.TabsName, tabs.Name);
        Assert.Equal(BooruWorkbenchView.TabsName, AutomationProperties.GetAutomationId(tabs));
        // A05 exposes the search surface while the strip still has no search tabs.
        Assert.Empty(page.View.SearchTabs.Ids);
        Assert.IsType<TabItem>(tabs.SelectedItem);
        Control search = page.View.SearchContent;
        Assert.True(search.IsVisible);
        page.View.ShowWatchers();
        TabItem watchersTab = Assert.IsType<TabItem>(tabs.SelectedItem);
        Assert.Equal(BooruWorkbenchView.WatchersTabName, watchersTab.Name);
        Assert.Equal(BooruWorkbenchView.WatchersTabName, AutomationProperties.GetAutomationId(watchersTab));
        Assert.False(search.IsVisible);
        // The result slots of toolbar row 2 leave the focus and reading order with the search (booru-design-final 3.1).
        Control slots = Assert.Single(page.View.Header.GetLogicalDescendants().OfType<Control>(), control => control.Name == "BooruResultSlots");
        Assert.False(slots.IsVisible);
        string?[] names = page.View.Header.GetLogicalDescendants().Concat(page.View.Body.GetLogicalDescendants())
            .Concat(page.View.Footer.GetLogicalDescendants()).OfType<Control>().Select(control => control.Name).ToArray();
        // Actual content, not aliases to a replacement/placeholder. Dynamic result and watcher
        // cards remain the view's responsibility and are covered by the existing workbench checks.
        foreach (string name in new[] { BooruWorkbenchView.ModeName, BooruWorkbenchView.InputName,
            BooruWorkbenchView.SubmitName, BooruWorkbenchView.CancelName, BooruWorkbenchView.RetryName,
            BooruWorkbenchView.StatusName, BooruWorkbenchView.PreviousName,
            BooruWorkbenchView.NextName, BooruWorkbenchView.SearchOverflowName, BooruWorkbenchView.ResultsName,
            BooruWorkbenchView.WatchersName,
            BooruWorkbenchView.LinkNoteName, BooruWorkbenchView.InputIssueName, BooruWorkbenchView.NoticeName,
            BooruWorkbenchView.WatcherNoticeName, BooruWorkbenchView.ResetCooldownName, BooruWorkbenchView.CatalogStorageName })
            Assert.Contains(name, names);
        var input = Assert.Single(page.View.Header.GetVisualDescendants().OfType<TextBox>(),
            box => AutomationProperties.GetAutomationId(box) == BooruWorkbenchView.InputName);
        Assert.False(input.IsEffectivelyVisible);
        Assert.Contains(MeowChan.Desktop.Localization.Texts.T("booru.ui.noFilterNote"), AutomationProperties.GetHelpText(input));
        Assert.Null(ToolTip.GetTip(input));
        AssertNoRemoteWork(ports);
    });

    [Fact]
    public void SearchFieldTooltipSpeaksOnlyForIssuesAndChangedDrafts() => BooruComponentDispatcher.Run(() =>
    {
        BooruUiHarness harness = new();
        harness.Serve();
        using BooruPage page = new(harness.Services);
        BooruSearchModel search = page.Model.Search;
        TextBox input = Assert.Single(page.View.Header.GetLogicalDescendants().OfType<TextBox>(),
            box => box.Name == BooruWorkbenchView.InputName);

        search.SetInput("cat");
        Dispatcher.UIThread.RunJobs();
        Assert.Null(ToolTip.GetTip(input));
        BooruComponentDispatcher.Wait(search.SubmitAsync());
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("cat", search.View.ExecutedQuery);
        Assert.Null(ToolTip.GetTip(input));
        string submitted = Texts.T("booru.ui.query.sent", "cat");
        Assert.Contains(submitted, AutomationProperties.GetHelpText(input));
        Assert.Contains(Texts.T("booru.ui.query.hint.tagLimit", BooruSourceTagSearch.MaximumTags),
            AutomationProperties.GetHelpText(input));

        search.SetInput("dog");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(submitted + Environment.NewLine + Texts.T("booru.ui.query.draft", "dog"), ToolTip.GetTip(input));

        search.SetInput("rating:unknown");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(BooruInputKind.Invalid, search.View.Parsed.Kind);
        Assert.Equal(BooruText.Issue(search.View.Parsed.Issue), ToolTip.GetTip(input));

        search.SetInput("cat");
        Dispatcher.UIThread.RunJobs();
        Assert.Null(ToolTip.GetTip(input));
    });

    [Fact]
    public void PageNumberSummaryDoesNotRepeatTheSubmittedQuery() => BooruComponentDispatcher.Run(() =>
    {
        BooruUiHarness harness = new();
        harness.Serve(perPage: 2);
        harness.Queue.States["101"] = BooruLocalState.Loaded;
        using BooruPage page = new(harness.Services);
        BooruSearchModel search = page.Model.Search;
        page.ShowQuery("cat");
        BooruComponentDispatcher.Wait(search.SubmitAsync());
        search.SetLoadFilter(BooruLoadFilter.Saved);
        Dispatcher.UIThread.RunJobs();

        TextBox number = Assert.Single(page.View.Header.GetLogicalDescendants().OfType<TextBox>(),
            box => box.Name == "BooruPageNumber");
        string status = BooruText.SearchStatus(search.View, paused: false);
        string summary = Texts.T("booru.ui.loadFilter.summary", 1, 2, Texts.T("booru.ui.loadFilter.saved"), 1);
        Assert.Equal(status + Environment.NewLine + summary, AutomationProperties.GetHelpText(number));
        string tooltip = Assert.IsType<string>(ToolTip.GetTip(number));
        Assert.Contains(status, tooltip);
        Assert.Contains(summary, tooltip);
        Assert.DoesNotContain(Texts.T("booru.ui.query.sent", "cat"), tooltip);
    });

    [Fact]
    public void TheDialogUsesTheSameHeaderAndRestorationDisablesBothHostsParts() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        BooruUiHarness harness = new();
        using BooruWorkbenchModel model = new(harness.Services);
        using BooruWorkbenchWindow window = new(model, ownsModel: false);
        BooruWorkbenchView view = Assert.Single(window.GetLogicalDescendants().OfType<BooruWorkbenchView>());
        TextBox input = Assert.Single(view.Header.GetLogicalDescendants().OfType<TextBox>(),
            control => control.Name == BooruWorkbenchView.InputName);
        Assert.Contains(view.Tabs, view.Header.GetLogicalDescendants());
        Assert.DoesNotContain(input, view.Body.GetLogicalDescendants());
        // The dialog host gets the same two chrome rows: the navigation is part of the header, the body starts with the results.
        Button previous = Assert.Single(view.Header.GetLogicalDescendants().OfType<Button>(),
            control => control.Name == BooruWorkbenchView.PreviousName);
        Assert.DoesNotContain(previous, view.Body.GetLogicalDescendants());
        Control pageStepper = Assert.Single(view.Header.GetLogicalDescendants().OfType<Control>(),
            control => control.Name == "BooruPageStepper");
        Control itemStepper = Assert.Single(view.Header.GetLogicalDescendants().OfType<Control>(),
            control => control.Name == "BooruItemStepper");
        Control refresh = Assert.Single(view.Header.GetLogicalDescendants().OfType<Control>(),
            control => control.Name == "BooruRefresh");
        Assert.Same(pageStepper.Parent, itemStepper.Parent);
        Assert.Contains(previous, pageStepper.GetLogicalDescendants());
        Assert.DoesNotContain(refresh, pageStepper.GetLogicalDescendants());

        view.SetSearchTabsRestoring(true);
        Assert.False(input.IsEffectivelyEnabled);
        Assert.False(view.Tabs.IsEffectivelyEnabled);
        Assert.False(view.Body.IsEnabled);
        view.SetSearchTabsRestoring(false);
        Assert.True(input.IsEffectivelyEnabled);
        Assert.True(view.Tabs.IsEffectivelyEnabled);
        Assert.True(view.Body.IsEnabled);

        view.ShowWatchers();
        Assert.False(input.IsEffectivelyVisible);
        Assert.False(view.SearchContent.IsVisible);
        Assert.Contains(model.Services.Search.ProviderName, window.Title);
        Assert.Empty(harness.Search.Searches);
    });

    [Fact]
    public void ServiceIdentityIsFixedAndTheViewHookExposesTheOwnedModel() => BooruComponentDispatcher.Run(() =>
    {
        RecordingPorts ports = new();
        using BooruPage page = new(ports.Services);
        Assert.Same(ports.Services, page.Services);
        Assert.Same(page.Services, page.View.Model.Services);
        Assert.Same(page.Model.Search, page.View.Model.Search);
        foreach (string property in new[] { nameof(BooruPage.Services), nameof(BooruPage.View), nameof(BooruPage.Model) })
            Assert.Null(typeof(BooruPage).GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic)!.GetSetMethod(true));
        Assert.Throws<ArgumentNullException>(() => new BooruPage(null!));
    });

    [Fact]
    public void CooldownResetSitsBesideTheWatcherHelpAndPauseKeepsItsFrame() => BooruComponentDispatcher.Run(() =>
    {
        BooruUiHarness harness = new();
        harness.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: harness.Clock));
        using BooruPage page = new(harness.Services);
        BooruComponentDispatcher.Wait(page.ActivateAsync());
        page.View.ShowWatchers();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Control[] controls = page.View.Body.GetLogicalDescendants().OfType<Control>().ToArray();
        Button reset = Assert.Single(controls.OfType<Button>(), button => button.Name == BooruWorkbenchView.ResetCooldownName);
        Grid header = Assert.IsType<Grid>(reset.Parent);
        Assert.Contains(header.Children, child => child is TextBlock && child.Classes.Contains("workspace-help"));
        Assert.Equal(1, Grid.GetColumn(reset));
        Assert.Equal(HorizontalAlignment.Right, reset.HorizontalAlignment);
        Assert.DoesNotContain("primary", reset.Classes);
        Assert.True(ToolTip.GetShowOnDisabled(reset));

        Button pause = Assert.Single(controls.OfType<Button>(), button => button.Name == BooruWorkbenchView.PausePrefix + "w1");
        Assert.DoesNotContain("ghost", pause.Classes);
    });

    [Fact]
    public void TheLibraryPreservationNoteOnlyAppearsDuringRemovalConfirmation() => BooruComponentDispatcher.Run(() =>
    {
        BooruUiHarness harness = new();
        harness.Watchers.Seed(BooruUiFixtures.Watcher("w1", "cat", clock: harness.Clock));
        using BooruPage page = new(harness.Services);
        BooruComponentDispatcher.Wait(page.ActivateAsync());
        page.View.ShowWatchers();
        Assert.Empty(RemovalNotes());

        page.Model.Watchers.RequestRemoval("w1");
        TextBlock note = Assert.Single(RemovalNotes());
        Assert.Equal(MeowChan.Desktop.Localization.Texts.T("booru.ui.watchers.removeNote"), note.Text);

        page.Model.Watchers.CancelRemoval("w1");
        Assert.Empty(RemovalNotes());

        TextBlock[] RemovalNotes()
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            return page.View.Body.GetLogicalDescendants().OfType<TextBlock>()
                .Where(control => control.Name == BooruWorkbenchView.RemoveNoteName).ToArray();
        }
    });

    [Fact]
    public void TheWatcherScheduleShowsRelativeChecksAndExactTimesInItsTooltip() => BooruComponentDispatcher.Run(() =>
    {
        BooruUiHarness harness = new();
        BooruWatcherView watcher = BooruUiFixtures.Watcher("w1", "cat", clock: harness.Clock);
        harness.Watchers.Seed(watcher);
        using BooruPage page = new(harness.Services);
        BooruComponentDispatcher.Wait(page.ActivateAsync());
        page.View.ShowWatchers();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        string lastCheck = Texts.T("booru.ui.watcher.lastCheck", Texts.T("reader.date.ago", Texts.T("reader.date.unit.min", 20)));
        string nextCheck = Texts.T("booru.ui.watcher.nextCheck", Texts.T("booru.watcher.time.future", Texts.T("reader.date.unit.min", 40)));
        TextBlock schedule = Assert.Single(page.View.Body.GetLogicalDescendants().OfType<TextBlock>(),
            block => block.Text?.StartsWith(lastCheck, StringComparison.Ordinal) == true);
        Assert.Equal(lastCheck + " · " + nextCheck, schedule.Text);
        Assert.Equal(Texts.T("booru.ui.watcher.lastCheck", DisplayTime.Exact(watcher.LastCheckedAt!.Value)) + " · "
            + Texts.T("booru.ui.watcher.nextCheck", DisplayTime.Exact(watcher.NextCheckAt!.Value)), ToolTip.GetTip(schedule));
    });

    [Fact]
    public void QueryHandoffTagAdditionAndClearOnlyEditTheRealDraft() => BooruComponentDispatcher.Run(() =>
    {
        RecordingPorts ports = new();
        using BooruPage page = new(ports.Services);
        TabControl tabs = page.View.Tabs;
        Assert.Empty(page.View.SearchTabs.Ids);
        TabItem start = Assert.IsType<TabItem>(tabs.SelectedItem);
        page.View.ShowWatchers();
        page.ShowQuery("cat");
        Assert.Same(start, tabs.SelectedItem);
        Assert.Equal(BooruInputMode.Tags, page.Model.Search.View.Mode);
        Assert.Equal("cat", page.Model.Search.View.Input);
        page.AddTagToSearch("sky");
        Assert.Equal("cat sky", page.Model.Search.View.Input);
        Assert.True(page.TryClearQuery());
        Assert.Equal(string.Empty, page.Model.Search.View.Input);
        Assert.False(page.TryClearQuery());
        Assert.Equal(BooruSearchStatus.Idle, page.Model.Search.View.Status);
        Assert.Null(page.Model.Search.View.ExecutedQuery);
        Assert.Equal(0, ports.ListReads);
        AssertNoRemoteWork(ports);
    });

    [Fact]
    public void RepeatedActivationSharesOneLocalInitializationAndNeverSearches() => BooruComponentDispatcher.Run(async () =>
    {
        TaskCompletionSource<IReadOnlyList<BooruWatcherView>> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RecordingPorts ports = new() { ListResult = release.Task };
        using BooruPage page = new(ports.Services);
        Task first = page.ActivateAsync();
        try
        {
            Assert.Same(first, page.ActivateAsync());
            Assert.Equal(1, ports.ListReads);
            Assert.False(first.IsCompleted);
            AssertNoRemoteWork(ports);
        }
        finally { release.TrySetResult(Array.Empty<BooruWatcherView>()); }
        await first;
        Assert.Same(first, page.ActivateAsync());
        Assert.Equal(1, ports.ListReads);
        Assert.Equal(1, ports.CatalogReads);
        Assert.Equal(BooruWatcherListStatus.Empty, page.Model.Watchers.View.Status);
        AssertNoRemoteWork(ports);
    });

    [Fact]
    public void EndLifetimeAndRepeatedDisposeReleaseEachPortSubscriptionOnce() => BooruComponentDispatcher.Run(async () =>
    {
        RecordingPorts ports = new();
        using BooruPage page = new(ports.Services);
        page.ShowQuery("cat");
        Assert.Equal(1, ports.QueueAdds);
        Assert.Equal(1, ports.WatcherAdds);
        page.EndLifetime();
        page.Dispose();
        page.EndLifetime();
        Assert.Equal(1, ports.QueueRemoves);
        Assert.Equal(1, ports.WatcherRemoves);
        Assert.Equal(0, ports.QueueSubscribers);
        Assert.Equal(0, ports.WatcherSubscribers);
        ports.RaiseLocalChanges();
        ports.RaiseWatcherChanges();
        await page.ActivateAsync();
        page.ShowQuery("dog");
        page.AddTagToSearch("sky");
        Assert.False(page.TryClearQuery());
        Assert.False(page.Model.Search.CanSubmit);
        Assert.Equal("cat", page.Model.Search.View.Input);
        Assert.Equal(0, ports.ListReads);
        AssertNoRemoteWork(ports);
    });

    [Fact]
    public void ParentReplacementUsesNewServicesEvenForTheSameProvider() => BooruComponentDispatcher.Run(async () =>
    {
        RecordingPorts oldPorts = new(), newPorts = new();
        using BooruPage oldPage = new(oldPorts.Services);
        oldPage.ShowQuery("old_profile");
        // This models the required parent hook; the page does not subscribe to a global session.
        oldPage.Dispose();
        using BooruPage replacement = new(newPorts.Services);
        Assert.Equal(oldPage.Model.Search.View.ProviderId, replacement.Model.Search.View.ProviderId);
        Assert.NotSame(oldPage.Model, replacement.Model);
        Assert.NotSame(oldPage.View, replacement.View);
        Assert.NotSame(oldPage.Services, replacement.Services);
        Assert.Same(newPorts.Services, replacement.Services);
        Assert.Equal(string.Empty, replacement.Model.Search.View.Input);
        oldPorts.RaiseLocalChanges();
        oldPorts.RaiseWatcherChanges();
        await replacement.ActivateAsync();
        Assert.Equal(0, oldPorts.ListReads);
        Assert.Equal(1, newPorts.ListReads);
        Assert.Equal(0, oldPorts.QueueSubscribers);
        Assert.Equal(0, oldPorts.WatcherSubscribers);
        Assert.Equal(1, newPorts.QueueSubscribers);
        Assert.Equal(1, newPorts.WatcherSubscribers);
        AssertNoRemoteWork(oldPorts);
        AssertNoRemoteWork(newPorts);
    });

    [Fact]
    public void DisposalCancelsPendingLocalInitializationAndRejectsItsLateRows() => BooruComponentDispatcher.Run(async () =>
    {
        TaskCompletionSource<IReadOnlyList<BooruWatcherView>> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RecordingPorts ports = new() { ListResult = release.Task };
        using BooruPage page = new(ports.Services);
        Task pending = page.ActivateAsync();
        page.Dispose();
        try
        {
            Assert.True(ports.ListToken.IsCancellationRequested);
            Assert.Equal(0, ports.WatcherSubscribers);
        }
        finally { release.TrySetResult(new[] { BooruUiFixtures.Watcher("late", "cat") }); }
        await pending; // The fixture deliberately completes despite cancellation.
        Assert.Empty(page.Model.Watchers.View.Rows);
        await page.ActivateAsync();
        Assert.Equal(1, ports.ListReads);
        AssertNoRemoteWork(ports);
    });

    [Fact]
    public void DisposalCancelsAnExplicitSearchAndRejectsItsLateResult() => BooruComponentDispatcher.Run(async () =>
    {
        TaskCompletionSource<BooruCallResult<BooruResultPage>> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RecordingPorts ports = new() { SearchResult = release.Task };
        using BooruPage page = new(ports.Services);
        page.ShowQuery("cat");
        Task pending = page.Model.Search.SubmitAsync(); // Explicit user intent, not activation.
        page.Dispose();
        try { Assert.True(ports.SearchToken.IsCancellationRequested); }
        finally
        {
            release.TrySetResult(BooruCallResult<BooruResultPage>.Ok(
                BooruUiFixtures.Page("cat", 1, true, BooruUiFixtures.Post("42", preview: false))));
        }
        await pending;
        Assert.Equal(1, ports.SearchReads);
        Assert.Empty(page.Model.Search.View.Rows);
        Assert.False(page.Model.Search.CanSubmit);
        Assert.Equal(0, ports.PreviewReads);
        Assert.Equal(0, ports.LocalStateReads);
        Assert.Equal(0, ports.QueueLoads);
    });

    [Fact]
    public void EscapeElsewhereDoesNotClearTheDraftOrBecomeACloseAction() => BooruComponentDispatcher.Run(() =>
    {
        RecordingPorts ports = new();
        using BooruPage page = new(ports.Services);
        page.ShowQuery("cat");
        KeyEventArgs escape = Escape();
        page.RaiseEvent(escape);
        Assert.False(escape.Handled);
        Assert.Equal("cat", page.Model.Search.View.Input);
        Assert.True(page.TryClearQuery());
        KeyEventArgs empty = Escape();
        page.RaiseEvent(empty);
        Assert.False(empty.Handled);
        Assert.Same(page.View, page.Content);
        AssertNoRemoteWork(ports);
    });

    [Fact]
    public void EscapeCancelsOnlyAnOpenRemovalQuestionOnTheWatcherTab() => BooruComponentDispatcher.Run(async () =>
    {
        RecordingPorts ports = new()
        {
            ListResult = Task.FromResult<IReadOnlyList<BooruWatcherView>>(new[] { BooruUiFixtures.Watcher("w1", "cat") })
        };
        using BooruPage page = new(ports.Services);
        await page.ActivateAsync();
        page.View.ShowWatchers();
        page.Model.Watchers.RequestRemoval("w1");
        Assert.True(Assert.Single(page.Model.Watchers.View.Rows).ConfirmingRemoval);
        KeyEventArgs modified = Escape(KeyModifiers.Shift);
        page.RaiseEvent(modified);
        Assert.False(modified.Handled);
        Assert.True(Assert.Single(page.Model.Watchers.View.Rows).ConfirmingRemoval);
        KeyEventArgs escape = Escape();
        page.RaiseEvent(escape);
        Assert.True(escape.Handled);
        Assert.False(Assert.Single(page.Model.Watchers.View.Rows).ConfirmingRemoval);
        AssertNoRemoteWork(ports);
    });

    [Fact]
    public void StaticHostDeclarationKeepsActivationExplicitAndLifetimeFinalNotDetachDriven()
    {
        // Source/API assertion only: not evidence of native layout, focus, bitmap or timer behavior.
        string source = PageSource();
        Assert.Contains("Content = _view;", source);
        Assert.Contains("new BooruWorkbenchView(model, ownsModel: true, buildLayout: BuildPageLayout, workspaceHeader: true)", source);
        Assert.Contains("_disposed ? Task.CompletedTask : _view.ActivateAsync()", source);
        Assert.Contains("if (_disposed) return;", source);
        Assert.Contains("KeyDown -= OnKeyDown;", source);
        Assert.Equal(1, source.Split("_view.Dispose();", StringSplitOptions.None).Length - 1);
        Assert.Contains("_view.ReleaseHiddenBitmaps();", source);
        Assert.Contains("_view.RestoreVisibleBitmaps();", source);
        foreach (string forbidden in new[] { "WindowChrome.", "DialogFrame.", "DialogFit.", "Close();", "CloseButton", "BackButton",
            "OnAttachedToVisualTree", "OnDetachedFromVisualTree", "AttachedToVisualTree +=", "DetachedFromVisualTree +=",
            "SubmitAsync(", "RefreshAsync(", "CheckNowAsync(", "RetryAsync(", "SourceAdmission", "ShowBooruTools",
            "Texts.Changed", "DispatcherTimer", "Avalonia.Media.Imaging", "new Bitmap", "WriteableBitmap", "Bitmap?", "Bitmap ",
            "new BooruWorkbenchWindow" })
            Assert.DoesNotContain(forbidden, source);
    }

    private static KeyEventArgs Escape(KeyModifiers modifiers = KeyModifiers.None) =>
        new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, KeyModifiers = modifiers };

    private static void AssertNoRemoteWork(RecordingPorts ports)
    {
        Assert.Equal(0, ports.SearchReads);
        Assert.Equal(0, ports.PostReads);
        Assert.Equal(0, ports.QueueLoads);
        Assert.Equal(0, ports.LocalStateReads);
        Assert.Equal(0, ports.PreviewReads);
        Assert.Equal(0, ports.WatcherCommands);
    }

    private static string PageSource([CallerFilePath] string path = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../../Desktop/Views/Booru/BooruPage.cs")));

    /// <summary>Real port implementations with subscription counters; no uninitialized object or dynamic mock.</summary>
    private sealed class RecordingPorts : IBooruSearchPort, IBooruQueuePort, IBooruWatcherPort, IBooruPreviewPort
    {
        private Action? _localChanged, _watchersChanged;
        internal RecordingPorts() => Services = new(this, this, this, this, new BooruManualClock());
        internal BooruWorkbenchServices Services { get; }
        public string ProviderId => "danbooru";
        public string ProviderName => "Danbooru";
        internal int QueueAdds, QueueRemoves, WatcherAdds, WatcherRemoves;
        internal int SearchReads, PostReads, QueueLoads, LocalStateReads, PreviewReads, ListReads, CatalogReads, WatcherCommands;
        internal int QueueSubscribers => _localChanged?.GetInvocationList().Length ?? 0;
        internal int WatcherSubscribers => _watchersChanged?.GetInvocationList().Length ?? 0;
        internal CancellationToken ListToken, SearchToken;
        internal Task<IReadOnlyList<BooruWatcherView>>? ListResult { get; init; }
        internal Task<BooruCallResult<BooruResultPage>>? SearchResult { get; init; }

        public event Action? LocalStatesChanged
        {
            add { QueueAdds++; _localChanged += value; }
            remove { QueueRemoves++; _localChanged -= value; }
        }
        public event Action? Changed
        {
            add { WatcherAdds++; _watchersChanged += value; }
            remove { WatcherRemoves++; _watchersChanged -= value; }
        }
        internal void RaiseLocalChanges() => _localChanged?.Invoke();
        internal void RaiseWatcherChanges() => _watchersChanged?.Invoke();
        public Task<IReadOnlyList<BooruWatcherView>> ListAsync(CancellationToken cancellationToken)
        {
            ListReads++; ListToken = cancellationToken;
            return ListResult ?? Task.FromResult<IReadOnlyList<BooruWatcherView>>(Array.Empty<BooruWatcherView>());
        }
        public Task<BooruCatalogUsageView?> GetCatalogUsageAsync(CancellationToken cancellationToken)
        {
            CatalogReads++;
            return Task.FromResult<BooruCatalogUsageView?>(null);
        }
        public Task<BooruCallResult<BooruResultPage>> SearchAsync(string canonicalQuery, int page, int limit, CancellationToken cancellationToken)
        {
            SearchReads++; SearchToken = cancellationToken;
            return SearchResult ?? throw new InvalidOperationException("No search was expected.");
        }
        public Task<BooruCallResult<BooruPostView>> ReadPostAsync(string postId, CancellationToken cancellationToken)
        {
            PostReads++; throw new InvalidOperationException("No post read was expected.");
        }
        public Task<BooruLoadResult> LoadOriginalAsync(BooruPostView post, BooruLoadOrigin origin, CancellationToken cancellationToken)
        {
            QueueLoads++; throw new InvalidOperationException("No queue admission was expected.");
        }
        public Task<IReadOnlyDictionary<string, BooruLocalState>> GetLocalStatesAsync(IReadOnlyList<string> postIds, CancellationToken cancellationToken)
        {
            LocalStateReads++; throw new InvalidOperationException("No local-state follow-up was expected.");
        }
        public Task<byte[]?> LoadPreviewAsync(BooruPostView post, CancellationToken cancellationToken)
        {
            PreviewReads++; throw new InvalidOperationException("No preview was expected.");
        }
        public Task<BooruWatcherCommandResult> CreateAsync(string canonicalQuery, CancellationToken cancellationToken) => UnexpectedWatcherCommand();
        public Task<BooruWatcherCommandResult> CheckNowAsync(string watcherId, CancellationToken cancellationToken) => UnexpectedWatcherCommand();
        public Task<BooruWatcherCommandResult> PauseAsync(string watcherId, CancellationToken cancellationToken) => UnexpectedWatcherCommand();
        public Task<BooruWatcherCommandResult> ResumeAsync(string watcherId, CancellationToken cancellationToken) => UnexpectedWatcherCommand();
        public Task<BooruWatcherCommandResult> RemoveAsync(string watcherId, CancellationToken cancellationToken) => UnexpectedWatcherCommand();
        public Task<BooruWatcherCommandResult> RestartFromNowAsync(string watcherId, CancellationToken cancellationToken) => UnexpectedWatcherCommand();
        public Task<BooruWatcherCommandResult> ResetProviderCooldownAsync(CancellationToken cancellationToken) => UnexpectedWatcherCommand();
        private Task<BooruWatcherCommandResult> UnexpectedWatcherCommand()
        {
            WatcherCommands++; throw new InvalidOperationException("No watcher command was expected.");
        }
    }
}
