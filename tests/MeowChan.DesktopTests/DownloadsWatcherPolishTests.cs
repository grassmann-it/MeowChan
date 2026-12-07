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
using MeowChan.Persistence;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsWatcherPolishTests
{
    [Fact]
    public void FindingRowsKeepEightDipIconGapRightAlignedUntrimmedTimeAndRefreshPendingIconAcrossLanguages() =>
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
                ListBox findings = window.FindControl<ListBox>("DownloadsWatcherFindingsList")!;
                Border inspector = window.FindControl<Border>("WorkspaceInspector")!;
                await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 1, "seeded watcher");
                watchers.SelectedIndex = 0;
                window.FindControl<TabControl>("InspectorPreviewTabs")!.SelectedItem = window.FindControl<TabItem>("InspectorPostTab")!;
                await BooruTestSupport.WaitAsync(() => findings.IsEffectivelyVisible && findings.ItemCount == 5
                    && Enumerable.Range(0, 5).All(i => findings.ContainerFromIndex(i) is ListBoxItem),
                    "realized finding rows");

                (string PostId, DownloadsWatcherFindingState State, string Icon, DateTimeOffset FoundAt)[] expected =
                [
                    ("940000010", DownloadsWatcherFindingState.Local, WorkspaceIcons.Check, now.AddMinutes(10)),
                    ("940000009", DownloadsWatcherFindingState.Pending, WorkspaceIcons.Refresh, now.AddMinutes(9)),
                    ("940000008", DownloadsWatcherFindingState.Found, WorkspaceIcons.ArrowDown, now.AddMinutes(8)),
                    ("940000007", DownloadsWatcherFindingState.Cancelled, WorkspaceIcons.Close, now.AddMinutes(7)),
                    ("940000006", DownloadsWatcherFindingState.LocalUnavailable, WorkspaceIcons.SeverityWarning, now.AddDays(-2))
                ];

                foreach (string language in new[] { "en", "de", "ru" })
                {
                    Texts.SetLanguage(language);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    string firstExpectedSummary = $"{Texts.T("downloads.watcher.finding.Local")} · #940000010";
                    await BooruTestSupport.WaitAsync(() =>
                        Enumerable.Range(0, expected.Length).All(i => findings.ContainerFromIndex(i) is ListBoxItem)
                        && findings.ContainerFromIndex(0) is ListBoxItem item
                        && item.GetVisualDescendants().OfType<Grid>().SingleOrDefault() is { } g
                        && g.Children.OfType<TextBlock>().FirstOrDefault()?.Text == firstExpectedSummary,
                        $"localized findings for {language}");
                    window.UpdateLayout();

                    Assert.InRange(inspector.Bounds.Width, 319, 321);

                    double? alignedRightInList = null;
                    for (int index = 0; index < expected.Length; index++)
                    {
                        ListBoxItem container = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(index));
                        Grid row = Assert.Single(container.GetVisualDescendants().OfType<Grid>());
                        Avalonia.Controls.Shapes.Ellipse mark = Assert.Single(row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>());
                        Avalonia.Controls.Shapes.Path icon = Assert.Single(row.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>());
                        TextBlock[] texts = row.Children.OfType<TextBlock>().ToArray();
                        Assert.Equal(2, texts.Length);
                        TextBlock summary = texts[0];
                        TextBlock time = texts[1];

                        Assert.False(mark.IsVisible);
                        Point iconLeft = icon.TranslatePoint(default, row)!.Value;
                        Assert.InRange(iconLeft.X, -0.5, 0.5);

                        Assert.Equal(expected[index].Icon, WorkspaceIcons.KeyOf(icon));
                        Assert.NotEqual(WorkspaceIcons.More, WorkspaceIcons.KeyOf(icon));
                        Assert.DoesNotContain(WorkspaceIcons.SmallClass, icon.Classes);

                        Assert.Equal(WorkspaceMetrics.Space8, row.ColumnSpacing);
                        Assert.Equal(new Thickness(WorkspaceMetrics.Space4, 2), row.Margin);
                        Point iconRight = icon.TranslatePoint(new Point(icon.Bounds.Width, 0), row)!.Value;
                        Point summaryLeft = summary.TranslatePoint(default, row)!.Value;
                        Assert.InRange(summaryLeft.X - iconRight.X, WorkspaceMetrics.Space8 - 0.5, WorkspaceMetrics.Space8 + 0.5);

                        string statusLabel = Texts.T("downloads.watcher.finding." + expected[index].State);
                        string expectedSummary = $"{statusLabel} · #{expected[index].PostId}";
                        string expectedShortTime = BooruText.ShortFindingTime(expected[index].FoundAt, now);
                        string expectedFullText = $"{statusLabel} · #{expected[index].PostId} · {BooruText.Time(expected[index].FoundAt)}";

                        Assert.Equal(expectedSummary, summary.Text);
                        Assert.Equal(TextTrimming.CharacterEllipsis, summary.TextTrimming);
                        Assert.Contains("tnum", summary.Classes);

                        Assert.Equal(expectedShortTime, time.Text);
                        Assert.Contains("workspace-meta", time.Classes);
                        Assert.Contains("tnum", time.Classes);
                        Assert.Equal(VerticalAlignment.Center, time.VerticalAlignment);
                        Assert.Equal(TextWrapping.NoWrap, time.TextWrapping);
                        Assert.InRange(time.TextLayout.WidthIncludingTrailingWhitespace, 1, time.Bounds.Width + 1);
                        Assert.False(Assert.Single(time.TextLayout.TextLines).HasCollapsed);

                        Point timeRightInRow = time.TranslatePoint(new Point(time.Bounds.Width, 0), row)!.Value;
                        Assert.InRange(timeRightInRow.X, row.Bounds.Width - 1, row.Bounds.Width + 1);
                        Point timeRightInList = time.TranslatePoint(new Point(time.Bounds.Width, 0), findings)!.Value;
                        alignedRightInList ??= timeRightInList.X;
                        Assert.InRange(timeRightInList.X, alignedRightInList.Value - 1, alignedRightInList.Value + 1);

                        Assert.Equal(expectedFullText, ToolTip.GetTip(row));
                        Assert.Equal(expectedFullText, AutomationProperties.GetName(container));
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
                ListBox findings = window.FindControl<ListBox>("DownloadsWatcherFindingsList")!;
                ToggleButton onlyNew = window.FindControl<ToggleButton>("DownloadsWatcherNewFindings")!;
                await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 2, "two watchers");

                watchers.SelectedIndex = 0;
                window.FindControl<TabControl>("InspectorPreviewTabs")!.SelectedItem = window.FindControl<TabItem>("InspectorPostTab")!;
                await BooruTestSupport.WaitAsync(() => onlyNew.IsEffectivelyVisible && findings.ItemCount == 2
                    && findings.ContainerFromIndex(0) is ListBoxItem first
                    && findings.ContainerFromIndex(1) is ListBoxItem
                    && first.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().SingleOrDefault() is { IsVisible: true, Opacity: 1 },
                    "new finding accent dot");
                window.UpdateLayout();

                ListBoxItem newRowContainer = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(0));
                ListBoxItem oldRowContainer = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(1));
                Grid newRow = Assert.Single(newRowContainer.GetVisualDescendants().OfType<Grid>());
                Grid oldRow = Assert.Single(oldRowContainer.GetVisualDescendants().OfType<Grid>());
                Avalonia.Controls.Shapes.Ellipse newMark = Assert.Single(newRow.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>());
                Avalonia.Controls.Shapes.Ellipse oldMark = Assert.Single(oldRow.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>());
                Avalonia.Controls.Shapes.Path newIcon = Assert.Single(newRow.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>());
                Avalonia.Controls.Shapes.Path oldIcon = Assert.Single(oldRow.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>());

                Assert.Equal(6, newMark.Width);
                Assert.Equal(6, newMark.Height);
                Assert.True(newMark.IsVisible);
                Assert.Equal(1, newMark.Opacity);
                Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(newMark));
                Assert.True(oldMark.IsVisible);
                Assert.Equal(0, oldMark.Opacity);

                double newIconX = newIcon.TranslatePoint(default, newRow)!.Value.X;
                double oldIconX = oldIcon.TranslatePoint(default, oldRow)!.Value.X;
                Assert.True(newIconX > 6);
                Assert.InRange(oldIconX, newIconX - 0.5, newIconX + 0.5);

                string newLabel = Texts.T("downloads.watcher.visit.newRow", Texts.T("downloads.watcher.finding.Found"));
                Assert.StartsWith(newLabel, Assert.IsType<string>(ToolTip.GetTip(newRow)));
                Assert.StartsWith(newLabel, AutomationProperties.GetName(newRowContainer));

                Color darkAccent = ApplyThemeAndReadBrush(window, ThemeVariant.Dark, "Workspace.Accent");
                Assert.Equal(darkAccent, Assert.IsAssignableFrom<ISolidColorBrush>(newMark.Fill).Color);

                Color lightAccent = ApplyThemeAndReadBrush(window, ThemeVariant.Light, "Workspace.Accent");
                Assert.Equal(lightAccent, Assert.IsAssignableFrom<ISolidColorBrush>(newMark.Fill).Color);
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
                    && seen.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().SingleOrDefault() is { IsVisible: false },
                    "collapsed new-finding column when no findings are new");
                window.UpdateLayout();

                ListBoxItem seenContainer = Assert.IsType<ListBoxItem>(findings.ContainerFromIndex(0));
                Grid seenRow = Assert.Single(seenContainer.GetVisualDescendants().OfType<Grid>());
                Avalonia.Controls.Shapes.Path seenIcon = Assert.Single(seenRow.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>());
                Assert.InRange(seenIcon.TranslatePoint(default, seenRow)!.Value.X, -0.5, 0.5);
            }
            finally
            {
                Texts.Initialize();
                Texts.SetLanguage(previousLanguage);
            }
        });

    [Fact]
    public void WatcherStatusChipOmitsUnicodeDotAndMatchesInspectorStatusChipInLightAndDark() =>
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
                Border chip = window.FindControl<Border>("DownloadsWatcherStatusChip")!;
                TextBlock status = window.FindControl<TextBlock>("DownloadsWatcherStatus")!;
                Border inspectorChip = window.FindControl<Border>("InspectorStatusChip")!;
                SelectableTextBlock query = window.FindControl<SelectableTextBlock>("DownloadsWatcherQuery")!;
                await BooruTestSupport.WaitAsync(() => watchers.ItemCount == 3, "three watchers");

                (int Index, string Query, DownloadsWatcherFilter Filter, string ToneClass, string ToneToken)[] cases =
                [
                    (0, "sky", DownloadsWatcherFilter.Waiting, "workspace-status-active", "Workspace.Accent"),
                    (1, "landscape", DownloadsWatcherFilter.Paused, "workspace-status-warning", "Workspace.Warning"),
                    (2, "clouds", DownloadsWatcherFilter.Blocked, "workspace-status-error", "Workspace.Error")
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
                        Assert.Equal(expectedText, AutomationProperties.GetName(status));

                        Assert.Contains("workspace-status-chip", chip.Classes);
                        Assert.Contains("workspace-status-chip", inspectorChip.Classes);
                        Assert.Contains(item.ToneClass, chip.Classes);
                        Assert.Equal(inspectorChip.Padding, chip.Padding);
                        Assert.Equal(inspectorChip.BorderThickness, chip.BorderThickness);
                        Assert.Equal(inspectorChip.CornerRadius, chip.CornerRadius);

                        Color expectedTone = ReadBrushColor(window, item.ToneToken);
                        Assert.Equal(expectedTone, Assert.IsAssignableFrom<ISolidColorBrush>(status.Foreground).Color);
                        Assert.Equal(expectedTone, Assert.IsAssignableFrom<ISolidColorBrush>(chip.BorderBrush).Color);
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
                Grid listActions = window.FindControl<Grid>("DownloadsWatcherListActions")!;
                Grid filters = window.FindControl<Grid>("DownloadsWatcherFilterBar")!;
                ComboBox filterPicker = window.FindControl<ComboBox>("DownloadsWatcherFilterPicker")!;

                await BooruTestSupport.WaitAsync(() => empty.IsVisible && empty.Sentence!.Text == Texts.T("downloads.watcher.empty"),
                    "empty watcher list state");
                Assert.False(listState.IsVisible);
                Assert.Equal(Texts.T("emptyState.watchers.title"), empty.Title);
                Assert.NotNull(empty.Mascot);
                Assert.Contains(WorkspaceEmptyState.TextClass, empty.Sentence!.Classes);
                Assert.Equal(HorizontalAlignment.Center, empty.Sentence.HorizontalAlignment);
                Assert.Equal(TextAlignment.Center, empty.Sentence.TextAlignment);
                Assert.Same(listActions, browse.Parent);
                Assert.False(filters.IsVisible);
                Assert.True(double.IsPositiveInfinity(browse.MaxWidth));
                window.UpdateLayout();
                Point setupAnchor = browse.TranslatePoint(default, listActions)!.Value;

                BooruReviewTestPlatform.Resize(window, 500);
                Assert.Same(listActions, browse.Parent);
                Assert.Equal(160, browse.MaxWidth);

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
                Assert.Same(listActions, browse.Parent);
                Assert.Equal(setupAnchor, browse.TranslatePoint(default, listActions)!.Value);
                Assert.False(listState.IsVisible);
                Assert.False(empty.IsVisible);
                Assert.DoesNotContain(WorkspaceEmptyState.TextClass, listState.Classes);

                BooruReviewTestPlatform.Resize(window, 500);
                Assert.True(browse.IsFocused);
                Assert.Equal(160, browse.MaxWidth);
                Assert.InRange(BoundsIn(filterPicker, listActions).Right, 1, BoundsIn(browse, listActions).Left);
                ComboBox workViews = window.FindControl<ComboBox>("WorkspaceModeComboBox")!;
                workViews.SelectedItem = workViews.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "Simple"));
                await BooruTestSupport.WaitAsync(() => window.WorkViews.Current == WorkView.Simple, "Simple work view");
                window.UpdateLayout();
                Assert.Same(listActions, browse.Parent);
                Assert.InRange(BoundsIn(filterPicker, listActions).Right, 1, BoundsIn(browse, listActions).Left);
                BooruReviewTestPlatform.Resize(window, 1340);
                Assert.True(filterPicker.Focus(NavigationMethod.Tab));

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

            Button more = window.FindControl<Button>("DownloadsWatcherMore")!;
            Click(window, more);
            ContextMenu menu = Assert.IsType<ContextMenu>(more.ContextMenu);
            Assert.Equal(new[] { "downloads.watcher.pauseForOneHour", "downloads.watcher.pauseUntilTomorrow", "watch.remove" },
                menu.Items.OfType<MenuItem>().Select(item => (string)item.Tag!));
            watchers.SelectedIndex = 1;
            Assert.False(menu.IsOpen);
            BooruReviewTestPlatform.Resize(window, 550);
            Assert.True(more.Focus(NavigationMethod.Tab));
            Press(window, Key.Enter, PhysicalKey.Enter);
            ContextMenu pausedMenu = Assert.IsType<ContextMenu>(more.ContextMenu);
            Assert.Equal("watch.remove", Assert.IsType<MenuItem>(Assert.Single(pausedMenu.Items)).Tag);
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
