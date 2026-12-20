using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Updates;
using MeowChan.Desktop.WorkViews;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsWatcherPolishTests
{
    [Theory]
    [InlineData(320, "de")]
    [InlineData(320, "en")]
    [InlineData(560, "de")]
    [InlineData(560, "en")]
    [InlineData(880, "de")]
    [InlineData(880, "en")]
    public void DetailsBoundsStayFixedThroughCheckAndDownload(int dockWidth, string language) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        try { await CheckWatcherBoundsAsync(dockWidth, language); }
        finally { Texts.SetLanguage(previousLanguage); }
    });

    private static async Task CheckWatcherBoundsAsync(int dockWidth, string language)
    {
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "media"), FirstRunSetupVersion = 1, WorkspaceMode = "Advanced",
            ShowBooruTools = true, AutomaticUpdateChecks = false, DownloadsInspectorDockWidth = dockWidth, Language = language,
            WindowWidth = dockWidth == 880 ? 904 : 1720, WindowHeight = 850,
            ThreadPreviewPlacement = dockWidth == 880 ? ThreadPreviewPlacement.Bottom : ThreadPreviewPlacement.Right
        }.SaveConfig(profile.Path);
        await using DesktopSessionHost session = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        BooruUiHarness harness = new();
        DateTimeOffset now = harness.Clock.GetUtcNow();
        const string query = "sunset_over_a_wide_mountain_landscape_with_clouds_and_a_reflection_in_the_lake_surrounded_by_old_pine_trees"
            + " -domestic_dog_with_a_red_collar_running_along_the_shore_of_a_mountain_lake rating:g";
        BooruWatcherView active = BooruUiFixtures.Watcher("w-layout", query, clock: harness.Clock);
        harness.Watchers.Seed(active);
        session.BooruServices = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { Content = ReadyContent() };
        await using MainWindow window = new(session) { Width = dockWidth == 880 ? 904 : 1720, Height = 850, Classes = { MotionPolicy.OffClass } };
        await ShowAndRestoreAsync(window);
        Assert.Equal(dockWidth == 880 ? 904 : 1720, window.ClientSize.Width, precision: 0);
        Texts.SetLanguage(language);

        string source = harness.Search.ProviderId;
        BooruPostKey retryKey = new(source, harness.Search.InstanceId, "193");
        harness.Watchers.OnOpenFinding = (watcherId, post) => watcherId == active.WatcherId && post == retryKey;
        await session.RecordBooruWatcherVisitAsync(new(source, harness.Search.InstanceId, active.WatcherId), []);
        BooruCatalogStore catalog = new(profile.Path, session.ProfileLeaseForTests);
        for (int id = 1; id <= 191; id++)
        {
            Observe(id);
            if (id <= 137) Save(id);
            else catalog.SetOriginalIntent(source, id.ToString(), BooruOriginalIntent.Requested);
        }
        Observe(192);
        Observe(193);
        catalog.SetOriginalIntent(source, "193", BooruOriginalIntent.Cancelled);
        Observe(194);
        catalog.LinkLocalAsset(source, "194", "missing", Path.Combine(profile.Path, "missing.png"));

        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        ListBox watchers = Find<ListBox>("DownloadsWatcherList");
        var findings = Find<InspectorMediaGrid>("DownloadsWatcherFindingGrid");
        TabControl details = Find<TabControl>("InspectorPreviewTabs");
        TabItem info = Find<TabItem>("InspectorInfoTab");
        TabItem results = Find<TabItem>("InspectorMediaTab");
        TextBlock status = Find<ThreadStatus>("InspectorThreadStatus").LabelControl;
        Button check = Find<Button>("DownloadsWatcherCheck");
        SelectableTextBlock title = Find<SelectableTextBlock>("InspectorTitle");

        Find<TabControl>("DownloadsTabs").SelectedItem = Find<TabItem>("BooruWatchersTab");
        await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 1, "the watcher row");
        window.UpdateLayout();
        ContextGestures.KeyStroke(Assert.IsType<ListBoxItem>(watchers.ContainerFromIndex(0)), Key.Enter, PhysicalKey.Enter);
        details.SelectedItem = info;
        await BooruTestSupport.WaitAsync(() => check.IsEffectivelyEnabled && Find<Panel>("DownloadsWatcherInfoMetrics").IsEffectivelyVisible,
            "the shared watcher header and Info metrics");
        await BooruTestSupport.WaitAsync(() => Find<Button>("DownloadsWatcherOpenLatestLocal").IsEnabled
            && !Find<ProgressBar>("InspectorProgressBar").IsIndeterminate, "the available latest saved file");
        var lead = Find<StackPanel>("DownloadsWatcherInfoLead");
        var facts = Find<StackPanel>("DownloadsWatcherInfoFacts");
        var sections = Find<Grid>("DownloadsWatcherInfoSections");
        await BooruTestSupport.WaitAsync(() =>
        {
            window.UpdateLayout();
            return facts.Bounds.Width > 0 && Grid.GetColumn(facts) == (dockWidth == 880 ? 1 : 0);
        }, "the arranged watcher Info sections");
        ScrollViewer watcherInfo = Find<ScrollViewer>("DownloadsWatcherInspector");
        Assert.Equal(ScrollBarVisibility.Visible, watcherInfo.VerticalScrollBarVisibility);
        Assert.False(watcherInfo.AllowAutoHide);
        ScrollBar scrollbar = Assert.Single(watcherInfo.GetVisualDescendants().OfType<ScrollBar>(),
            bar => bar.Orientation == Orientation.Vertical && bar.IsEffectivelyVisible);
        Assert.True(scrollbar.Bounds.Width > 0);
        Control inspectorLayout = Find<Control>("InspectorLayout");
        Rect progress = BoundsIn(Find<ProgressBar>("InspectorProgressBar"), inspectorLayout);
        Rect tabRow = BoundsIn(Find<Border>("InspectorPreviewHeader"), inspectorLayout);
        Assert.Equal(progress.Bottom, tabRow.Top, 0);
        Assert.Equal(language == "de" ? "Details schließen" : "Close details",
            AutomationProperties.GetName(Find<Button>("InspectorCloseButton")));
        Panel metrics = Find<Panel>("DownloadsWatcherInfoMetrics");
        DownloadWindowFixture.AssertInspectorJumpFocus(window, Assert.IsType<Button>(metrics.Children[0]));
        Rect leadBounds = BoundsIn(lead, sections);
        Rect factBounds = BoundsIn(facts, sections);
        if (dockWidth == 880)
        {
            Assert.Equal(leadBounds.Top, factBounds.Top, 0);
            Assert.Equal(16, factBounds.Left - leadBounds.Right, 0);
        }
        else
        {
            Assert.Equal(leadBounds.Left, factBounds.Left, 0);
            Assert.Equal(12, factBounds.Top - leadBounds.Bottom, 0);
        }
        foreach (var fact in facts.Children.OfType<Grid>().Where(grid => grid.IsVisible && grid.Classes.Contains("inspector-info-fact")))
        {
            var label = Assert.IsType<TextBlock>(fact.Children[0]);
            var value = Assert.Single(fact.GetVisualDescendants().OfType<SelectableTextBlock>());
            if (Grid.GetRow(fact.Children[1]) == 0)
                Assert.InRange(Math.Abs(BoundsIn(label, fact).Center.Y - BoundsIn(value, fact).Center.Y), 0, 1);
        }
        Button copyQuery = Assert.Single(facts.GetVisualDescendants().OfType<Button>(), button => button.Name == "DownloadsWatcherCopyQuery");
        Assert.True(copyQuery.IsEffectivelyEnabled && copyQuery.Focus());
        Assert.Equal(Texts.T("downloads.watcher.details.copyQuery"), AutomationProperties.GetName(copyQuery));
        Assert.True(BoundsIn(copyQuery, sections).Right <= sections.Bounds.Width + 1);
        Assert.Same(info, details.SelectedItem);
        Assert.False(findings.IsEffectivelyVisible);
        ContextGestures.Click(results);
        ToggleButton newFindings = Find<ToggleButton>("DownloadsWatcherNewFindings");
        TextBlock newFindingsCount = Find<TextBlock>("DownloadsWatcherNewFindingsText");
        try
        {
            await BooruTestSupport.WaitAsync(() => findings.IsEffectivelyVisible && findings.ItemCount == 194
                && newFindings.IsEffectivelyVisible && newFindingsCount.Text == Texts.T("downloads.watcher.visit.onlyNew", 194),
                "all virtualized findings and the new-findings count");
        }
        catch (TimeoutException error)
        {
            throw new InvalidOperationException($"Results visible={findings.IsEffectivelyVisible}, rows={findings.ItemCount}, "
                + $"count visible={newFindings.IsEffectivelyVisible}, label={newFindingsCount.Text}", error);
        }
        window.UpdateLayout();
        Assert.InRange(Find<Control>("InspectorLayout").Bounds.Width, dockWidth - 1, dockWidth + 1);
        Assert.Equal(query + Environment.NewLine + ToolTip.GetTip(Find<TextBlock>("InspectorSource")), ToolTip.GetTip(title));
        Assert.Equal(TextTrimming.CharacterEllipsis, title.TextTrimming);
        if (dockWidth == 880) Assert.Equal(0, Grid.GetRow(Find<Control>("InspectorActionRow")));
        else Assert.Equal(1, Grid.GetRow(Find<Control>("InspectorActionRow")));
        Assert.Equal(info.Bounds.Width, results.Bounds.Width, 0);
        Assert.Contains(Texts.T("downloads.watcher.count.Local", 137),
            Assert.IsType<string>(ToolTip.GetTip(Find<Control>("InspectorCondensedStatistics"))));
        Assert.Contains(Texts.T("downloads.watcher.count.Pending", 54),
            Assert.IsType<string>(ToolTip.GetTip(Find<Control>("InspectorCondensedStatistics"))));

        if (dockWidth == 560)
        {
            GridRowNavigationAssertions.CrossFirstRow(findings, window);
            int rowStart = Assert.IsType<MediaTilePanel>(findings.ItemsPanelRoot).Columns;
            GridRowNavigationAssertions.Press(window, PhysicalKey.ArrowRight, RawInputModifiers.Control);
            Assert.Equal(rowStart - 1, findings.SelectedIndex);
            Assert.Same(Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(rowStart)), window.FocusManager!.GetFocusedElement());
            GridRowNavigationAssertions.Press(window, PhysicalKey.ArrowLeft);
            Assert.Equal(rowStart - 1, findings.SelectedIndex);
            Assert.Same(Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(rowStart - 1)), window.FocusManager!.GetFocusedElement());
        }

        var retry = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(1));
        Assert.Equal(retryKey, Assert.IsType<InspectorKeyedMediaItem>(retry.DataContext).Key);
        ContextGestures.ShiftF10(retry);
        ContextMenu menu = Assert.IsType<ContextMenu>(retry.ContextMenu);
        ContextGestures.Click(Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "watch.retry-media")));
        await BooruTestSupport.WaitAsync(() => harness.Queue.Retries.Count == 1, "retry of the cancelled original");
        Assert.Equal(retryKey.PostId, Assert.Single(harness.Queue.Retries));

        int pendingIndex = Enumerable.Range(0, findings.ItemCount)
            .Single(index => findings.Items[index] is InspectorKeyedMediaItem { Key.PostId: "181" });
        findings.ScrollIntoView(findings.ItemCount - 1);
        ContextGestures.Settle(window);
        Assert.True(findings.FirstKeyedIndex > pendingIndex + 1);
        BooruPostKey target = BooruPostKey.FromLegacy(source, "180");
        findings.SelectPost(target, focus: true);
        await BooruTestSupport.WaitAsync(() => findings.SelectedPost == target && findings.FirstKeyedIndex > 0
            && findings.ContainerFromIndex(findings.SelectedIndex) is ListBoxItem { IsFocused: true } focused
            && PopupContentAssertions.VisibleBounds(focused, window).Height > 0,
            "keyboard focus on post 180 and a viewport away from the top");
        var chosen = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(findings.SelectedIndex));
        Assert.IsType<MediaTilePanel>(findings.ItemsPanelRoot).RestoreAnchor(pendingIndex, 0);
        ContextGestures.Settle(window);
        Assert.Same(chosen, window.FocusManager?.GetFocusedElement());
        var pending = findings.Items.OfType<InspectorKeyedMediaItem>().Single(item => item.Key.PostId == "181");
        var pendingContainer = findings.ContainerFromIndex(Array.IndexOf(findings.Items.OfType<InspectorKeyedMediaItem>().ToArray(), pending));
        Assert.NotNull(pendingContainer);
        int anchorIndex = findings.FirstKeyedIndex;
        var anchor = Assert.IsType<InspectorKeyedMediaItem>(findings.Items[anchorIndex]);
        var anchorContainer = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(anchorIndex));
        double anchorPixel = BoundsIn(anchorContainer, findings).Top;
        object? itemsSource = findings.ItemsSource;
        string[] names = ["InspectorTitleRow", "InspectorActionRow", "InspectorPreviewHeader", "DownloadsWatcherResultsBody", "DownloadsWatcherFindingGrid"];
        Rect[] initial = Measure();

        harness.Watchers.OnList = () => [active with { Status = BooruWatcherStatus.Checking, NextCheckAt = null }];
        ContextGestures.KeyStroke(chosen, Key.F5, PhysicalKey.F5);
        await BooruTestSupport.WaitAsync(() => status.Text == Texts.T("downloads.watcher.state.Checking"), "watcher checking");
        Assert.Equal("check:" + active.WatcherId, Assert.Single(harness.Watchers.Calls.Where(call => call.StartsWith("check:", StringComparison.Ordinal))));
        Assert.False(check.IsEnabled);
        AssertBounds(initial, Measure(), names);
        harness.Watchers.OnList = () => [active with { FindingsRevision = harness.Watchers.FindingsRevision }];
        await session.GetBooruWatcherList(session.BooruServices!).RefreshAsync();
        await BooruTestSupport.WaitAsync(() => status.Text == Texts.T("downloads.watcher.state.Waiting"), "watcher active again");

        using ManualResetEventSlim releaseRead = new();
        var enteredRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Queue.BeforeFindingOutcomes = () =>
        {
            enteredRead.TrySetResult();
            if (!releaseRead.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Watcher projection was not released.");
        };
        try
        {
            Save(181);
            harness.Watchers.RaiseFindingsChanged(BooruPostKey.FromLegacy(source, "181"));
            for (int id = 195; id <= 197; id++)
            {
                Observe(id);
                harness.Watchers.RaiseFindingsChanged(BooruPostKey.FromLegacy(source, id.ToString()));
            }
            harness.Queue.RaiseLocalStatesChanged();
            await enteredRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(194, findings.ItemCount);
            AssertStable();
        }
        finally
        {
            harness.Queue.BeforeFindingOutcomes = null;
            releaseRead.Set();
        }

        await BooruTestSupport.WaitAsync(() => findings.ItemCount == 197
            && pending.Finding.State == DownloadsWatcherFindingState.Local
            && Find<Button>("DownloadsWatcherNewArrivals").IsEffectivelyVisible, "updated grid and arrival pill");
        AssertStable();
        int updatedPending = Array.IndexOf(findings.Items.OfType<InspectorKeyedMediaItem>().ToArray(), pending);
        Assert.Same(pendingContainer, findings.ContainerFromIndex(updatedPending));
        Assert.Equal("↑ " + Texts.T("downloads.watcher.visit.onlyNew", 3), Find<Button>("DownloadsWatcherNewArrivals").Content);
        int updatedAnchor = Array.IndexOf(findings.Items.OfType<InspectorKeyedMediaItem>().ToArray(), anchor);
        Assert.InRange(BoundsIn(Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(updatedAnchor)), findings).Top,
            anchorPixel - .6, anchorPixel + .6);

        catalog.RecordObservation(new(source, "180", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit),
            now.AddHours(1), BooruFindingKind.Watcher, active.WatcherId, active.Query);
        harness.Watchers.RaiseFindingsChanged(BooruPostKey.FromLegacy(source, "180"), contentChanged: true);
        await BooruTestSupport.WaitAsync(() => findings.ItemCount == 196, "only the reclassified post was withdrawn");
        Assert.DoesNotContain(findings.Items.OfType<InspectorKeyedMediaItem>(), item => item.Key.PostId == "180");
        Assert.Equal("179", findings.SelectedPost?.PostId);
        Assert.True(findings.IsKeyboardFocusWithin);

        ContextGestures.KeyStroke((Control)window.FocusManager!.GetFocusedElement()!, Key.End, PhysicalKey.End);
        Assert.Equal("1", findings.SelectedPost?.PostId);
        Assert.True(findings.RealizedPosts.Count() < findings.ItemCount);

        Rect[] Measure() => names.Select(name => BoundsIn(Find<Control>(name), window)).ToArray();
        void AssertStable()
        {
            Assert.Same(itemsSource, findings.ItemsSource);
            Assert.Equal("180", findings.SelectedPost?.PostId);
            Assert.Same(chosen, window.FocusManager?.GetFocusedElement());
            AssertBounds(initial, Measure(), names);
            Assert.Equal(Texts.T("downloads.watcher.state.Waiting"), status.Text);
        }

        void Observe(int id) => catalog.RecordObservation(new(source, id.ToString(), BooruPostClaimPresence.Rating,
            Rating: BooruPostClaimRating.General), now.AddMinutes(id), BooruFindingKind.Watcher, active.WatcherId, active.Query);

        void Save(int id)
        {
            string path = Path.Combine(profile.Path, id + ".png");
            File.WriteAllBytes(path, BooruUiFixtures.Png(1));
            catalog.LinkLocalAsset(source, id.ToString(), "asset-" + id, path);
        }
    }

    [Fact]
    public void ThreadHeaderKeepsActionsAndTabsFixedThroughCheckAndDownload() => DownloadWindowFixture.Run(fixture =>
    {
        DesktopThreadEntry entry = DownloadWindowFixture.Thread(1);
        entry = entry with { Snapshot = entry.Snapshot with
        {
            Work = new ThreadWorkSnapshot(entry.Snapshot.Url, WorkIntent.Watching, ThreadSourceStateValue.Active, null, false, [])
        } };
        fixture.ShowThreads([entry], 1);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.SelectInspectorTab("InspectorPostTab");
        fixture.Layout();
        string[] names =
        [
            "InspectorActionRow",
            "InspectorReadPosts", "InspectorCheckButton", "InspectorFolderAction",
            "InspectorBrowserAction", "InspectorMoreActions", "InspectorProgressBar",
            "InspectorPreviewHeader", "InspectorInfoTab", "InspectorPostTab", "InspectorMediaSettings"
        ];
        Control[] controls = names.Select(fixture.Find<Control>).ToArray();
        Rect[] Measure() => controls.Select(control => BoundsIn(control, fixture.Window)).ToArray();
        Rect[] initial = Measure();
        Control title = fixture.Find<Control>("InspectorThreadTitleLink");
        Rect initialTitle = BoundsIn(title, fixture.Window);
        ThreadStatus status = fixture.Find<ThreadStatus>("InspectorThreadStatus");
        Button button = status.MenuButton;
        TextBlock label = status.LabelControl;
        double initialWidth = AssertStatus();
        Control actionRow = fixture.Find<Control>("InspectorActionRow");
        Control headerButtons = fixture.Find<Control>("InspectorHeaderButtons");
        Assert.True(BoundsIn(headerButtons, fixture.Window).Inflate(.5).Contains(BoundsIn(controls[1], fixture.Window)));
        Assert.All(controls.Skip(2).Take(4), action =>
            Assert.True(BoundsIn(actionRow, fixture.Window).Inflate(.5).Contains(BoundsIn(action, fixture.Window)),
                $"{action.Name} is outside the {actionRow.Bounds.Width:0.#} DIP action row."));
        string? initialStatus = label.Text;
        Assert.Equal(Texts.T("reader.status.watching"), initialStatus);
        string? initialProgress = fixture.Find<TextBlock>("InspectorProgress").Text;

        fixture.ShowThreads([entry with
        {
            Snapshot = entry.Snapshot with
            {
                Activity = ThreadActivity.Checking,
                Work = null,
                Title = string.Join(" ", Enumerable.Repeat("Long thread title", 10))
            }
        }]);
        Assert.False(fixture.Find<Button>("InspectorCheckButton").IsEnabled);
        Assert.NotEqual(initialStatus, label.Text);
        Assert.Equal(Texts.T("reader.status.checking"), label.Text);
        AssertBounds(initial, Measure(), names);
        AssertStatus();

        fixture.ShowThreads([entry with
        {
            Snapshot = entry.Snapshot with { Activity = ThreadActivity.Downloading, Work = null, KnownMedia = 2, CompletedMedia = 1 }
        }], 1);
        Assert.Equal(Texts.T("reader.status.saving", 1, 2), label.Text);
        Assert.NotEqual(initialProgress, fixture.Find<TextBlock>("InspectorProgress").Text);
        AssertBounds(initial, Measure(), names);
        Assert.NotEqual(initialWidth, AssertStatus());

        fixture.ShowThreads([entry], 1);
        Assert.Equal(initialStatus, label.Text);
        AssertBounds(initial, Measure(), names);
        Assert.Equal(initialWidth, AssertStatus());
        Assert.Equal(initialTitle, BoundsIn(title, fixture.Window));
        return Task.CompletedTask;

        double AssertStatus()
        {
            Assert.True(button.Bounds.Height >= 28);
            if (label.IsEffectivelyVisible)
            {
                Assert.True(button.Bounds.Width > label.TextLayout.Width);
                Assert.False(Assert.Single(label.TextLayout.TextLines).HasCollapsed);
            }
            else
            {
                Assert.Equal(ThreadStatusKind.Watching, status.Presentation?.Kind);
                Assert.StartsWith(label.Text!, Assert.IsType<string>(ToolTip.GetTip(button)));
            }
            Control origin = fixture.Find<InlineLinkRow>("InspectorOriginLinks");
            if (!origin.IsEffectivelyVisible) origin = fixture.Find<TextBlock>("InspectorSource");
            Rect source = BoundsIn(origin, fixture.Window);
            Rect badge = BoundsIn(button, fixture.Window);
            Rect titleBounds = BoundsIn(title, fixture.Window);
            Assert.Equal(initialTitle.Position, titleBounds.Position);
            Assert.Equal(initialTitle.Height, titleBounds.Height);
            Assert.InRange(Math.Abs(source.Center.Y - titleBounds.Center.Y), 0, 1);
            Assert.True(source.Left >= titleBounds.Right);
            Assert.InRange(Math.Abs(source.Center.Y - badge.Center.Y), 0, 1);
            Assert.InRange(badge.Left - source.Right, 0, 8);
            if (label.IsEffectivelyVisible)
                Assert.InRange(Math.Abs(BoundsIn(label, fixture.Window).Center.Y - badge.Center.Y), 0, 1);
            return button.Bounds.Width;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedStatusBadgesCenterTheirLabelsInBothThemes(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Border[] pills =
        [
            new() { Classes = { "workspace-status-chip", "workspace-status-warning" }, Child = new SelectableTextBlock { Text = "Watching" } },
            new() { Classes = { "workspace-status", "status-pill" }, Child = new TextBlock { Text = "Checking" } },
            WorkspaceChips.CreateBadge("StatusBadge", "Downloading", compact: true)
        ];
        StackPanel content = new();
        foreach (Border pill in pills)
        {
            pill.Width = 160;
            content.Children.Add(pill);
        }
        Window window = new() { RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light, Content = content };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            foreach (Border pill in pills)
                AssertCenteredStatusText(pill, Assert.IsAssignableFrom<TextBlock>(pill.Child));
        }
        finally { window.Close(); }
    });

    private static void AssertCenteredStatusText(Border pill, TextBlock label)
    {
        Assert.Equal(pill.Padding.Left, pill.Padding.Right);
        Assert.Equal(TextAlignment.Center, label.TextAlignment);
        var typeface = new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch);
        double capCenter = label.TranslatePoint(default, pill)!.Value.Y + label.TextLayout.Baseline
            + Math.Min(0, label.Bounds.Height - label.TextLayout.Height) / 2
            - TitleBarMonitorPanel.CapHeight(typeface, label.FontSize) / 2;
        Assert.InRange(capCenter - pill.Bounds.Height / 2, -.5, .5);
    }

    private static Rect BoundsIn(Control control, MainWindow window)
    {
        Assert.True(control.IsEffectivelyVisible, control.Name);
        Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0, $"{control.Name}: {control.Bounds}");
        return new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
    }

    private static void AssertBounds(Rect[] expected, Rect[] actual, string[] names)
    {
        for (int i = 0; i < names.Length; i++)
        {
            (Rect before, Rect after) = (expected[i], actual[i]);
            Assert.True(Math.Abs(before.X - after.X) <= .5 && Math.Abs(before.Y - after.Y) <= .5
                && Math.Abs(before.Width - after.Width) <= .5 && Math.Abs(before.Height - after.Height) <= .5,
                $"{names[i]} moved from {before} to {after}.");
        }
    }

    [Fact]
    public void FindingTilesExposeTheirStatePostAndTimestampAcrossLanguages() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string previousLanguage = Texts.Language;
            Texts.Initialize();
            Texts.SetLanguage("en");
            try
            {
                using TempDirectory profile = new();
                SaveTestConfig(profile.Path);
                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
                BooruUiHarness harness = new();
                DateTimeOffset now = harness.Clock.GetUtcNow();
                FakeBooruSearchPort search = new() { ProviderId = "e926", ProviderName = "e926" };
                BooruWorkspaceContent content = ReadyContent();
                harness.Watchers.Seed(BooruUiFixtures.Watcher("w", "landscape", BooruWatcherStatus.Paused, harness.Clock));
                session.BooruServices = new(search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { Content = content };

                await using MainWindow window = new(session) { Width = 1340, Height = 850, Classes = { MotionPolicy.OffClass } };
                await ShowAndRestoreAsync(window);

                string presentPath = Path.Combine(profile.Path, "940000010.png");
                File.WriteAllBytes(presentPath, [1]);
                BooruCatalogStore catalog = new(profile.Path, session.ProfileLeaseForTests);
                BooruPostClaim claim = new("e926", "940000010", BooruPostClaimPresence.Rating,
                    Rating: BooruPostClaimRating.General, RawRating: "s");

                catalog.RecordObservation(claim with { PostId = "940000010" }, now.AddMinutes(10), BooruFindingKind.Watcher, "w", "landscape");
                catalog.LinkLocalAsset("e926", "940000010", "asset-10", presentPath);
                catalog.RecordObservation(claim with { PostId = "940000009" }, now.AddMinutes(9), BooruFindingKind.Watcher, "w", "landscape",
                    _ => BooruOriginalIntent.Requested);
                catalog.RecordObservation(claim with { PostId = "940000008" }, now.AddMinutes(8), BooruFindingKind.Watcher, "w", "landscape");
                catalog.RecordObservation(claim with { PostId = "940000007" }, now.AddMinutes(7), BooruFindingKind.Watcher, "w", "landscape",
                    _ => BooruOriginalIntent.Cancelled);
                catalog.RecordObservation(claim with { PostId = "940000006" }, now.AddDays(-2), BooruFindingKind.Watcher, "w", "landscape");
                catalog.LinkLocalAsset("e926", "940000006", "asset-6", Path.Combine(profile.Path, "missing.png"));

                window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
                ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
                ListBox findings = window.FindControl<ListBox>("DownloadsWatcherFindingGrid")!;
                Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
                await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 1, "seeded watcher");
                watchers.SelectedIndex = 0;
                window.FindControl<TabControl>("InspectorPreviewTabs")!.SelectedItem = window.FindControl<TabItem>("InspectorMediaTab")!;
                await BooruTestSupport.WaitAsync(() => findings.IsEffectivelyVisible && findings.ItemCount == 5
                    && Enumerable.Range(0, 5).All(i => findings.ContainerFromIndex(i) is ListBoxItem),
                    "realized finding rows");

                (string PostId, DownloadsWatcherFindingState State, DateTimeOffset FoundAt)[] expected =
                [
                    ("940000010", DownloadsWatcherFindingState.Local, now.AddMinutes(10)),
                    ("940000009", DownloadsWatcherFindingState.Pending, now.AddMinutes(9)),
                    ("940000008", DownloadsWatcherFindingState.Found, now.AddMinutes(8)),
                    ("940000007", DownloadsWatcherFindingState.Cancelled, now.AddMinutes(7)),
                    ("940000006", DownloadsWatcherFindingState.LocalUnavailable, now.AddDays(-2))
                ];

                foreach (string language in new[] { "en", "de", "ru" })
                {
                    Texts.SetLanguage(language);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    await BooruTestSupport.WaitAsync(() => AutomationProperties.GetName(findings.ContainerFromIndex(0)!)
                        ?.Contains(Texts.T("downloads.watcher.finding.Local"), StringComparison.Ordinal) == true, language);
                    Assert.InRange(inspector.Bounds.Width, 479, 481);
                    for (int index = 0; index < expected.Length; index++)
                    {
                        ListBoxItem container = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(index));
                        var tile = Assert.IsType<InspectorKeyedMediaItem>(findings.Items[index]);
                        Assert.Equal(expected[index].PostId, tile.Key.PostId);
                        Assert.Equal(expected[index].State, tile.Finding.State);
                        string name = AutomationProperties.GetName(container);
                        Assert.Contains(Texts.T("downloads.watcher.finding." + expected[index].State), name);
                        Assert.Contains("#" + expected[index].PostId, name);
                        Assert.Contains(DisplayTime.Exact(expected[index].FoundAt), name);
                        Assert.Equal(name, ToolTip.GetTip(container));
                        Assert.Contains(container.GetVisualDescendants().OfType<MediaBadgeView>(),
                            badge => badge.Name == "InspectorMediaFindingBadge" && badge.State.Finding is not null);
                        Assert.InRange(container.Bounds.Width, container.Bounds.Height - 1, container.Bounds.Height + 1);
                    }
                }
            }
            finally
            {
                Texts.Initialize();
                Texts.SetLanguage(previousLanguage);
            }
        });

    [Fact]
    public void NewFindingDotUsesWorkspaceAccentInLightAndDarkAndCollapsesWhenNoFindingsAreNew() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string previousLanguage = Texts.Language;
            Texts.Initialize();
            Texts.SetLanguage("en");
            try
            {
                using TempDirectory profile = new();
                SaveTestConfig(profile.Path);
                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
                BooruUiHarness harness = new();
                DateTimeOffset now = harness.Clock.GetUtcNow();
                FakeBooruSearchPort search = new() { ProviderId = "e926", ProviderName = "e926" };
                BooruWorkspaceContent content = ReadyContent();
                harness.Watchers.Seed(
                    BooruUiFixtures.Watcher("w-new", "sky", BooruWatcherStatus.Active, harness.Clock),
                    BooruUiFixtures.Watcher("w-seen", "clouds", BooruWatcherStatus.Active, harness.Clock));
                session.BooruServices = new(search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock) { Content = content };

                await using MainWindow window = new(session) { Width = 1340, Height = 850, Classes = { MotionPolicy.OffClass } };
                await ShowAndRestoreAsync(window);

                BooruWatcherVisitKey newKey = new("e926", BooruPostKey.DefaultInstance, "w-new");
                BooruWatcherVisitKey seenKey = new("e926", BooruPostKey.DefaultInstance, "w-seen");
                await session.RecordBooruWatcherVisitAsync(newKey, ["101"]);
                await session.RecordBooruWatcherVisitAsync(seenKey, ["201"]);

                BooruCatalogStore catalog = new(profile.Path, session.ProfileLeaseForTests);
                BooruPostClaim claim = new("e926", "101", BooruPostClaimPresence.Rating,
                    Rating: BooruPostClaimRating.General, RawRating: "s");
                catalog.RecordObservation(claim with { PostId = "101" }, now.AddMinutes(1), BooruFindingKind.Watcher, "w-new", "sky");
                catalog.RecordObservation(claim with { PostId = "102" }, now.AddMinutes(2), BooruFindingKind.Watcher, "w-new", "sky");
                catalog.RecordObservation(claim with { PostId = "201" }, now.AddMinutes(1), BooruFindingKind.Watcher, "w-seen", "clouds");

                window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
                ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
                ListBox findings = window.FindControl<ListBox>("DownloadsWatcherFindingGrid")!;
                ToggleButton onlyNew = window.FindControl<ToggleButton>("DownloadsWatcherNewFindings")!;
                await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 2, "two watchers");

                watchers.SelectedIndex = 0;
                window.FindControl<TabControl>("InspectorPreviewTabs")!.SelectedItem = window.FindControl<TabItem>("InspectorMediaTab")!;
                await BooruTestSupport.WaitAsync(() => onlyNew.IsEffectivelyVisible && findings.ItemCount == 2
                    && findings.ContainerFromIndex(0) is ListBoxItem first
                    && findings.ContainerFromIndex(1) is ListBoxItem
                    && NewMark(first).IsVisible,
                    "new finding accent dot");
                window.UpdateLayout();

                ListBoxItem newRowContainer = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(0));
                ListBoxItem oldRowContainer = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(1));
                Avalonia.Controls.Shapes.Ellipse newMark = NewMark(newRowContainer);
                Avalonia.Controls.Shapes.Ellipse oldMark = NewMark(oldRowContainer);
                Assert.True(newMark.IsVisible);
                Assert.False(oldMark.IsVisible);
                Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(newMark));
                Assert.Equal(AutomationProperties.GetName(newRowContainer), ToolTip.GetTip(newRowContainer));
                Assert.Contains(Texts.T("downloads.watcher.visit.newRow",
                    $"{Texts.T("downloads.watcher.finding.Found")} · #102 · {DisplayTime.Exact(now.AddMinutes(2))}"),
                    AutomationProperties.GetName(newRowContainer));

                Color darkAccent = ApplyThemeAndReadBrush(window, ThemeVariant.Dark, "Workspace.Accent");
                var dot = newMark;
                Assert.Equal(darkAccent, Assert.IsAssignableFrom<ISolidColorBrush>(dot.Fill).Color);

                Color lightAccent = ApplyThemeAndReadBrush(window, ThemeVariant.Light, "Workspace.Accent");
                Assert.Equal(lightAccent, Assert.IsAssignableFrom<ISolidColorBrush>(dot.Fill).Color);
                Assert.NotEqual(darkAccent, lightAccent);

                ContentControl filterIcon = window.FindControl<ContentControl>("DownloadsWatcherNewFindingsIcon")!;
                Assert.False(onlyNew.IsChecked ?? false);
                Assert.Equal("filter", MenuIcons.KeyOf(Assert.IsAssignableFrom<Control>(filterIcon.Content)));
                Click(window, onlyNew);
                Assert.True(onlyNew.IsChecked);
                Assert.Equal("check", MenuIcons.KeyOf(Assert.IsAssignableFrom<Control>(filterIcon.Content)));
                Assert.Single(findings.Items);
                Assert.True(onlyNew.Focus(NavigationMethod.Tab));
                Press(window, Key.Enter, PhysicalKey.Enter);
                Assert.False(onlyNew.IsChecked ?? false);
                Assert.Equal("filter", MenuIcons.KeyOf(Assert.IsAssignableFrom<Control>(filterIcon.Content)));
                Assert.Equal(2, findings.ItemCount);

                watchers.SelectedIndex = 1;
                await BooruTestSupport.WaitAsync(() => onlyNew.IsEffectivelyVisible && findings.ItemCount == 1
                    && findings.ContainerFromIndex(0) is ListBoxItem seen
                    && !NewMark(seen).IsVisible,
                    "collapsed new-finding column when no findings are new");
                window.UpdateLayout();

                Assert.False(NewMark(Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(0))).IsVisible);
                static Avalonia.Controls.Shapes.Ellipse NewMark(Control tile) =>
                    tile.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single(dot => dot.Name == "InspectorMediaTileNew");
            }
            finally
            {
                Texts.Initialize();
                Texts.SetLanguage(previousLanguage);
            }
        });

    [Fact]
    public void WatcherStatusUsesTheSharedHeaderAndSemanticTonesInLightAndDark() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string previousLanguage = Texts.Language;
            Texts.Initialize();
            Texts.SetLanguage("en");
            try
            {
                using TempDirectory profile = new();
                SaveTestConfig(profile.Path);
                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
                BooruUiHarness harness = new();
                harness.Watchers.Seed(
                    BooruUiFixtures.Watcher("w-wait", "sky", BooruWatcherStatus.Active, harness.Clock),
                    BooruUiFixtures.Watcher("w-paused", "landscape", BooruWatcherStatus.Paused, harness.Clock),
                    BooruUiFixtures.Watcher("w-blocked", "clouds", BooruWatcherStatus.Error, harness.Clock, errorCode: "http-network"));
                session.BooruServices = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
                {
                    Content = ReadyContent()
                };

                await using MainWindow window = new(session) { Width = 1340, Height = 850, Classes = { MotionPolicy.OffClass } };
                await ShowAndRestoreAsync(window);

                window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
                ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
                ThreadStatus headerStatus = window.FindControl<ThreadStatus>("InspectorThreadStatus")!;
                Button button = headerStatus.MenuButton;
                TextBlock status = headerStatus.LabelControl;
                SelectableTextBlock query = window.FindControl<SelectableTextBlock>("InspectorTitle")!;
                await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 3, "three watchers");

                (int Index, string Query, DownloadsWatcherFilter Filter, string ToneClass, string ToneToken)[] cases =
                [
                    (0, "sky", DownloadsWatcherFilter.Waiting, "tone-active", "Workspace.Text"),
                    (1, "landscape", DownloadsWatcherFilter.Paused, "tone-warning", "Workspace.Warning"),
                    (2, "clouds", DownloadsWatcherFilter.Blocked, "tone-error", "Workspace.Error")
                ];

                foreach (ThemeVariant variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
                {
                    ApplyTheme(window, variant);
                    foreach (var item in cases)
                    {
                        watchers.SelectedIndex = item.Index;
                        await BooruTestSupport.WaitAsync(() => query.Text == item.Query && status.IsEffectivelyVisible,
                            $"selected watcher {item.Query}");
                        window.UpdateLayout();

                        string expectedText = Texts.T("downloads.watcher.state." + item.Filter);
                        Assert.Equal(expectedText, status.Text);
                        Assert.DoesNotContain("●", status.Text);
                        Assert.Contains(expectedText, AutomationProperties.GetName(button));
                        Assert.Contains("thread-status", button.Classes);
                        Assert.Contains(item.ToneClass, button.Classes);

                        Color expectedTone = ReadBrushColor(window, item.ToneToken);
                        Assert.Equal(expectedTone, Assert.IsAssignableFrom<ISolidColorBrush>(status.Foreground).Color);
                        if (item.Filter is DownloadsWatcherFilter.Paused or DownloadsWatcherFilter.Blocked)
                        {
                            button.Classes.Add("popup-open");
                            Assert.Equal(expectedTone, Assert.IsAssignableFrom<ISolidColorBrush>(button.BorderBrush).Color);
                            button.Classes.Remove("popup-open");
                        }
                        Assert.True(button.Bounds.Height >= 28);
                    }
                }
            }
            finally
            {
                Texts.Initialize();
                Texts.SetLanguage(previousLanguage);
            }
        });

    [Fact]
    public void WatcherSetupRetainsItsAnchorAndTheCountedFilterUsesTheRemainingSpace() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string previousLanguage = Texts.Language;
            Texts.Initialize();
            Texts.SetLanguage("en");
            try
            {
                using TempDirectory profile = new();
                SaveTestConfig(profile.Path);
                await using DesktopSessionHost session = new(profile.Path, [],
                    updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
                BooruUiHarness harness = new();
                BooruWorkspaceContent content = ReadyContent();
                BooruWorkbenchServices services = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
                {
                    Content = content
                };
                session.BooruServices = services;

                await using MainWindow window = new(session) { Width = 1340, Height = 850, Classes = { MotionPolicy.OffClass } };
                await ShowAndRestoreAsync(window);

                window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
                ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
                TextBlock listState = window.FindControl<TextBlock>("DownloadsWatcherListState")!;
                WorkspaceEmptyState empty = window.FindControl<WorkspaceEmptyState>("DownloadsWatchersEmptyState")!;
                Button browse = window.FindControl<Button>("DownloadsWatcherBrowse")!;
                Grid tabsHeader = window.FindControl<Grid>("DownloadsTabsHeaderGrid")!;
                TabControl tabs = window.FindControl<TabControl>("DownloadsTabs")!;
                StackPanel listHeader = window.FindControl<StackPanel>("DownloadsWatcherListHeader")!;
                Grid filters = window.FindControl<Grid>("DownloadsWatcherFilterBar")!;
                ComboBox filterPicker = window.FindControl<ComboBox>("DownloadsWatcherFilterPicker")!;

                await BooruTestSupport.WaitAsync(() => empty.IsVisible && empty.Sentence!.Text == Texts.T("downloads.watcher.empty"),
                    "empty watcher list state");
                Assert.False(listState.IsVisible);
                Assert.Equal(Texts.T("emptyState.watchers.title"), empty.Title);
                Assert.Equal(48d, Assert.Single(empty.Children.OfType<Border>(), element => element.Classes.Contains("workspace-empty-icon")).Width);
                Assert.Contains(WorkspaceEmptyState.TextClass, empty.Sentence!.Classes);
                Assert.Equal(HorizontalAlignment.Center, empty.Sentence.HorizontalAlignment);
                Assert.Equal(TextAlignment.Center, empty.Sentence.TextAlignment);
                Assert.Same(tabsHeader, browse.Parent);
                Assert.False(listHeader.IsVisible);
                Assert.False(filters.IsVisible);
                Assert.True(double.IsPositiveInfinity(browse.MaxWidth));
                BooruReviewTestPlatform.Resize(window, 1340);
                window.UpdateLayout();
                Rect setupAnchor = BoundsIn(browse, tabsHeader);
                CheckSetupLayout();

                BooruReviewTestPlatform.Resize(window, 500);
                Assert.Equal(160, browse.MaxWidth);
                CheckSetupLayout();

                BooruReviewTestPlatform.Resize(window, 1340);
                Assert.True(double.IsPositiveInfinity(browse.MaxWidth));

                BooruWatcherView active = BooruUiFixtures.Watcher("w-1", "sky", BooruWatcherStatus.Active, harness.Clock);
                BooruWatcherView paused = BooruUiFixtures.Watcher("w-2", "landscape", BooruWatcherStatus.Paused, harness.Clock);
                BooruWatcherListModel model = session.GetBooruWatcherList(services);
                Assert.True(browse.Focus(NavigationMethod.Tab));
                harness.Watchers.Seed(active);
                await model.RefreshAsync();
                await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 1, "one watcher loaded");
                Assert.False(filters.IsVisible);
                Assert.True(browse.IsFocused);

                harness.Watchers.Seed(paused);
                await model.RefreshAsync();
                await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 2, "two watchers loaded");
                window.UpdateLayout();
                Assert.True(filters.IsVisible);
                Assert.True(browse.IsFocused);
                Assert.True(listHeader.IsVisible);
                Assert.Equal(setupAnchor, BoundsIn(browse, tabsHeader));
                CheckSetupLayout();
                Assert.False(listState.IsVisible);
                Assert.False(empty.IsVisible);
                Assert.DoesNotContain(WorkspaceEmptyState.TextClass, listState.Classes);

                BooruReviewTestPlatform.Resize(window, 500);
                Assert.True(browse.IsFocused);
                Assert.Equal(160, browse.MaxWidth);
                CheckSetupLayout();
                ComboBox workViews = window.FindControl<ComboBox>("WorkspaceModeComboBox")!;
                workViews.SelectedItem = workViews.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "Simple"));
                await BooruTestSupport.WaitAsync(() => window.WorkViews.Current == WorkView.Simple, "Simple work view");
                window.UpdateLayout();
                CheckSetupLayout();
                BooruReviewTestPlatform.Resize(window, 1340);
                Assert.True(filterPicker.Focus(NavigationMethod.Tab));

                void CheckSetupLayout()
                {
                    window.UpdateLayout();
                    Rect setup = BoundsIn(browse, tabsHeader);
                    Rect tabStrip = BoundsIn(tabs, tabsHeader);
                    Assert.True(browse.IsEffectivelyVisible && setup.Width > 0);
                    Assert.InRange(Math.Abs(setup.Center.Y - tabStrip.Center.Y), 0, 1);
                    Assert.InRange(setup.Left, tabStrip.Right - 1, tabsHeader.Bounds.Width);
                    Assert.InRange(setup.Right, tabsHeader.Bounds.Width - 1, tabsHeader.Bounds.Width + 1);
                    if (filterPicker.IsEffectivelyVisible)
                    {
                        Assert.True(BoundsIn(filterPicker, window).Top >= BoundsIn(browse, window).Bottom);
                        Assert.InRange(Math.Abs(BoundsIn(filterPicker, filters).Right - filters.Bounds.Width), 0, 1);
                    }
                    List<VisualClipGuard.Finding> clips = [];
                    VisualClipGuard.Inspect(window, clip =>
                    {
                        if (clip.Path.Contains("/DownloadsTabsHeaderGrid/", StringComparison.Ordinal)) clips.Add(clip);
                    });
                    Assert.Empty(clips);
                }

                SelectFilter(filterPicker, DownloadsWatcherFilter.Blocked, 0);
                await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 0 && empty.Sentence!.Text == Texts.T("downloads.watcher.filteredEmpty"),
                    "filtered empty watcher list state");
                Assert.True(empty.IsVisible);
                Assert.False(listState.IsVisible);
                Assert.Equal(Texts.T("emptyState.filtered.title"), empty.Title);
                Assert.Contains(WorkspaceEmptyState.TextClass, empty.Sentence!.Classes);

                harness.Watchers.OnList = () => throw new BooruPortException(BooruCodes.SourceUnavailable);
                await model.RefreshAsync();
                string loadFailed = Texts.T("booru.ui.watchers.loadFailed", BooruText.CodeText(BooruCodes.SourceUnavailable));
                await BooruTestSupport.WaitAsync(() => listState.IsVisible
                    && listState.Text!.Contains(loadFailed, StringComparison.Ordinal),
                    "watcher load error");
                SelectFilter(filterPicker, DownloadsWatcherFilter.Waiting, 0);
                await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 0 && listState.IsVisible
                    && listState.Text!.Contains(loadFailed, StringComparison.Ordinal),
                    "watcher load error with empty filtered list");
                Assert.False(empty.IsVisible);
                Assert.DoesNotContain(WorkspaceEmptyState.TextClass, listState.Classes);

                harness.Watchers.OnList = null;
                await model.RefreshAsync();
                BooruContentSettings missingSettings = new(null, string.Empty, []);
                content.Publish(new(BooruContentProfileState.Missing, missingSettings, new(2, missingSettings)));
                await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 0 && listState.IsVisible
                    && listState.Text!.Contains(Texts.T("booru.content.prompt"), StringComparison.Ordinal),
                    "content choice prompt with empty filtered list");
                Assert.False(empty.IsVisible);
                Assert.DoesNotContain(WorkspaceEmptyState.TextClass, listState.Classes);
            }
            finally
            {
                Texts.Initialize();
                Texts.SetLanguage(previousLanguage);
            }
        });

    [Fact]
    public void WatcherColumnsSortWithoutLosingSelectionAndDetailsCanOpenEmpty() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            SaveTestConfig(profile.Path);
            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
            BooruUiHarness harness = new();
            harness.Watchers.Seed(BooruUiFixtures.Watcher("w-1", "sky", BooruWatcherStatus.Active, harness.Clock),
                BooruUiFixtures.Watcher("w-2", "landscape", BooruWatcherStatus.Cooldown, harness.Clock, harness.Clock.GetUtcNow().AddMinutes(6)));
            session.BooruServices = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
            {
                Content = ReadyContent()
            };
            await using MainWindow window = new(session) { Width = 1340, Height = 850, Classes = { MotionPolicy.OffClass } };
            await ShowAndRestoreAsync(window);
            window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
            ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
            await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 2, "two watchers");
            window.UpdateLayout();

            Assert.Null(watchers.SelectedItem);
            Assert.True(window.FindControl<Button>("DownloadsColumnsButton")!.IsEffectivelyVisible);
            var view = window.DownloadsView.Model;
            Assert.False(view.Find("DownloadsWatcherList.Query")!.Enabled);
            foreach (string column in new[] { "Source", "Status", "Next" })
                Assert.True(view.Find("DownloadsWatcherList." + column) is { Enabled: true, Checked: true });
            Assert.True(view.Reset.Enabled);
            var details = window.FindControl<ToggleButton>("DetailsToggleButton")!;
            Assert.True(details.IsEffectivelyVisible);
            Click(window, details);
            window.UpdateLayout();
            Assert.True(window.FindControl<WorkspaceEmptyState>("InspectorEmptyState")!.IsEffectivelyVisible);
            Assert.Null(watchers.SelectedItem);

            Grid header = window.FindControl<Grid>("DownloadsWatcherColumns")!;
            Assert.Equal(4, header.Children.Count);
            var first = Assert.IsType<ListBoxItem>(watchers.ContainerFromIndex(0));
            Assert.StartsWith("sky", AutomationProperties.GetName(first));
            var cells = first.GetVisualDescendants().OfType<TextBlock>().ToArray();
            Assert.Equal(4, cells.Length);
            for (int i = 0; i < cells.Length; i++)
                Assert.InRange(Math.Abs(BoundsIn(cells[i], (Visual)window).Left - BoundsIn(header.Children[i], (Visual)window).Left), 0, 1);
            watchers.SelectedIndex = 0;
            Click(window, header.Children[0]);
            window.UpdateLayout();
            Assert.Equal(1, watchers.SelectedIndex);
            Assert.StartsWith("landscape", AutomationProperties.GetName(Assert.IsType<ListBoxItem>(watchers.ContainerFromIndex(0))));
            Click(window, header.Children[0]);
            Assert.Equal(0, watchers.SelectedIndex);
            watchers.SelectedIndex = 1;
            window.FindControl<TabControl>("InspectorPreviewTabs")!.SelectedItem = window.FindControl<TabItem>("InspectorInfoTab");
            window.UpdateLayout();
            string retry = Texts.T("downloads.watcher.retryAt", BooruText.Time(harness.Clock.GetUtcNow().AddMinutes(6)));
            Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && text.Text?.Contains(retry, StringComparison.Ordinal) == true);
            Assert.False(window.FindControl<Grid>("DownloadsWatcherNextCheck")!.IsVisible);
            Assert.Equal(Texts.T("downloads.watcher.state.Blocked"), window.FindControl<ThreadStatus>("InspectorThreadStatus")!.Label);
        });

    [Fact]
    public void WatcherRowKeepsItsMenuAndDetailsOnlyOffersTheRemainingActions() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            SaveTestConfig(profile.Path);
            await using DesktopSessionHost session = new(profile.Path, [],
                updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
            BooruUiHarness harness = new();
            harness.Watchers.Seed(BooruUiFixtures.Watcher("w-1", "sky", BooruWatcherStatus.Active, harness.Clock),
                BooruUiFixtures.Watcher("w-2", "landscape", BooruWatcherStatus.Paused, harness.Clock));
            session.BooruServices = new(harness.Search, harness.Queue, harness.Watchers, harness.Previews, harness.Clock)
            {
                Content = ReadyContent()
            };
            await using MainWindow window = new(session) { Width = 1340, Height = 850, Classes = { MotionPolicy.OffClass } };
            await ShowAndRestoreAsync(window);
            window.FindControl<TabControl>("DownloadsTabs")!.SelectedItem = window.FindControl<TabItem>("BooruWatchersTab")!;
            ListBox watchers = window.FindControl<ListBox>("DownloadsWatcherList")!;
            await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 2, "two watchers");
            window.UpdateLayout();

            ListBoxItem row = Assert.IsType<ListBoxItem>(watchers.ContainerFromIndex(0));
            Assert.True(row.Focus(NavigationMethod.Tab));
            Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
            ContextMenu rowMenu = Assert.IsType<ContextMenu>(row.ContextMenu);
            Assert.Contains(rowMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "watch.check"));
            Assert.Contains(rowMenu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "watch.remove"));
            rowMenu.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(row.Focus(NavigationMethod.Tab));
            Press(window, Key.Enter, PhysicalKey.Enter);
            Button check = window.FindControl<Button>("DownloadsWatcherCheck")!;
            await BooruTestSupport.WaitAsync(() => check.IsFocused, "Enter to move from the row to its details");
            Button latest = window.FindControl<Button>("DownloadsWatcherOpenLatestLocal")!;
            string noLatest = Texts.T("downloads.watcher.noLatestLocal");
            await BooruTestSupport.WaitAsync(() => !latest.IsEnabled && Equals(ToolTip.GetTip(latest), noLatest),
                "loaded findings disable opening the latest saved file");
            Assert.True(ToolTip.GetShowOnDisabled(latest));

            ContextGestures.ShiftF10(row);
            rowMenu = Assert.IsType<ContextMenu>(row.ContextMenu);
            CheckLatestDisabled(rowMenu);
            rowMenu.Close();

            Button more = window.FindControl<Button>("InspectorMoreActions")!;
            Click(window, more);
            ContextMenu menu = Assert.IsType<ContextMenu>(more.ContextMenu);
            CheckLatestDisabled(menu);
            string[] actions = menu.Items.OfType<MenuItem>().Select(item => (string)item.Tag!).ToArray();
            Assert.Contains("downloads.watcher.pauseForOneHour", actions);
            Assert.Contains("downloads.watcher.pauseUntilTomorrow", actions);
            Assert.DoesNotContain("watcher.copy-query", actions);
            Assert.Equal("watch.remove", actions[^1]);
            menu.Close();
            var previewTabs = window.FindControl<TabControl>("InspectorPreviewTabs")!;
            previewTabs.SelectedItem = window.FindControl<TabItem>("InspectorMediaTab");
            Click(window, more);
            menu = Assert.IsType<ContextMenu>(more.ContextMenu);
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "watcher.copy-query") && item.IsEnabled);
            watchers.SelectedIndex = 1;
            Assert.False(menu.IsOpen);
            BooruReviewTestPlatform.Resize(window, 550);
            Assert.True(more.Focus(NavigationMethod.Tab));
            Press(window, Key.Enter, PhysicalKey.Enter);
            ContextMenu pausedMenu = Assert.IsType<ContextMenu>(more.ContextMenu);
            Assert.Equal("watch.remove", pausedMenu.Items.OfType<MenuItem>().Last().Tag);

            void CheckLatestDisabled(ContextMenu current)
            {
                var item = Assert.Single(current.Items.OfType<MenuItem>(),
                    item => Equals(item.Tag, "downloads.watcher.openLatestLocal"));
                Assert.False(item.IsEnabled);
                Assert.Equal(Texts.T("downloads.watcher.openLatestLocal") + " · " + noLatest, ToolTip.GetTip(item));
                Assert.True(ToolTip.GetShowOnDisabled(item));
            }
        });

    private static Rect BoundsIn(Control control, Visual ancestor) =>
        new(control.TranslatePoint(default, ancestor)!.Value, control.Bounds.Size);

    private static void Click(Window window, Control control)
    {
        window.UpdateLayout();
        Point point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static void Press(TopLevel top, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        top.KeyPress(key, modifiers, physicalKey, null);
        top.KeyRelease(key, modifiers, physicalKey, null);
    }

    private static void SelectFilter(ComboBox filterPicker, DownloadsWatcherFilter filter, int count)
    {
        string label = Texts.T("downloads.watcher.state." + filter);
        filterPicker.SelectedItem = Assert.Single(filterPicker.Items.OfType<CountedPopupOption>(),
            item => item.Label == label && item.Count == count.ToString("N0", Texts.Culture));
    }

    private static void SaveTestConfig(string profilePath) =>
        new Config
        {
            DownloadPath = Path.Combine(profilePath, "media"),
            FirstRunSetupVersion = 1,
            WorkspaceMode = "Advanced",
            ShowBooruTools = true,
            AutomaticUpdateChecks = false
        }.SaveConfig(profilePath);

    private static BooruWorkspaceContent ReadyContent()
    {
        BooruContentSettings settings = new(BooruPostClaimRating.General, string.Empty, []);
        return new(new(BooruContentProfileState.Ready, settings, new(1, settings)));
    }

    private static async Task ShowAndRestoreAsync(MainWindow window)
    {
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask;
    }

    private static void ApplyTheme(MainWindow window, ThemeVariant variant)
    {
        Application.Current!.RequestedThemeVariant = variant;
        window.RequestedThemeVariant = variant;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static Color ReadBrushColor(MainWindow window, string resourceKey)
    {
        Assert.True(window.TryFindResource(resourceKey, window.ActualThemeVariant, out object? resource),
            $"Missing theme resource {resourceKey} for {window.ActualThemeVariant}.");
        return Assert.IsAssignableFrom<ISolidColorBrush>(resource).Color;
    }

    private static Color ApplyThemeAndReadBrush(MainWindow window, ThemeVariant variant, string resourceKey)
    {
        ApplyTheme(window, variant);
        return ReadBrushColor(window, resourceKey);
    }
}
