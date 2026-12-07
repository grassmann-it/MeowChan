using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Storage;
using MeowChan.Tests.Shared;

namespace MeowChan.DesktopSmoke;

internal static class DownloadsBooruWatcherChecks
{
    private const ulong MenuKey = 0xff67, F10 = 0xffc7, Delete = 0xffff;

    internal static async Task RunAsync(MainWindow window)
    {
        const string query = "landscape";
        const string latest = "940000010";
        const string pending = "940000009";
        const string unavailable = "940000008";
        const string saved = "940000007";
        const string oldest = "940000001";
        const string staleLatest = "940000013";
        const long currentFindingsRevision = 1;
        BooruUiHarness fixture = new();
        FakeBooruSearchPort search = new() { ProviderId = "e926", ProviderName = "e926" };
        var targetFindings = Enumerable.Range(1, 10).Select(n => BooruPostKey.FromLegacy(search.ProviderId,
            (940000000 + n).ToString(System.Globalization.CultureInfo.InvariantCulture))).ToHashSet();
        fixture.Watchers.OnOpenFinding = (watcher, post) => watcher == "w-target" && targetFindings.Contains(post);
        search.OnPost = (id, _) =>
        {
            BooruPostView post = BooruUiFixtures.Post(id, preview: false);
            return Task.FromResult(BooruCallResult<BooruPostView>.Ok(
                BooruPostView.From(post.Post with { Id = new(search.ProviderId, id), RawRating = "s" })));
        };
        BooruContentSettings rules = new(BooruPostClaimRating.General, "", []);
        BooruWorkspaceContent content = new(new(BooruContentProfileState.Ready, rules, new BooruContentFilter(1, rules)));
        BooruWorkbenchServices services = new(search, fixture.Queue, fixture.Watchers, fixture.Previews, fixture.Clock, fixture.Links.Actions)
        {
            Content = content
        };
        fixture.Watchers.FindingsRevision = currentFindingsRevision;
        fixture.Watchers.Seed(
            BooruUiFixtures.Watcher("w-first", query, clock: fixture.Clock, baseline: false) with
            { FindingsRevision = currentFindingsRevision, NextCheckAt = fixture.Clock.GetUtcNow().AddMinutes(12) },
            BooruUiFixtures.Watcher("w-target", query, BooruWatcherStatus.Paused, fixture.Clock) with
            {
                LatestPostId = latest,
                FindingsFilter = content.Snapshot.Filter,
                FindingsRevision = currentFindingsRevision
            },
            BooruUiFixtures.Watcher("w-wait", "flowers", BooruWatcherStatus.Cooldown, fixture.Clock,
                cooldownUntil: fixture.Clock.GetUtcNow().AddMinutes(6), errorCode: "provider-throttled") with
            {
                FindingsRevision = currentFindingsRevision,
                FindingsFilter = content.Snapshot.Filter,
                LastCheckedAt = fixture.Clock.GetUtcNow(),
                LastCheckReport = new(fixture.Clock.GetUtcNow().AddHours(-1), DanbooruWatcherCheckKind.Completed, [])
            },
            BooruUiFixtures.Watcher("w-error", "sky", BooruWatcherStatus.Error, fixture.Clock, errorCode: "http-network") with
            {
                LatestPostId = staleLatest,
                FindingsRevision = currentFindingsRevision - 1
            });
        var overrideField = typeof(MeowChan.Desktop.DesktopSessionHost).GetField("_booruServicesOverride", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var reconcile = typeof(MainWindow).GetMethod("OnBooruChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var originalService = (BooruWorkbenchServices?)overrideField.GetValue(window.SessionHost);
        string language = Texts.Language;
        using MediaNativeInput? native = OperatingSystem.IsLinux()
            && Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") == "1" ? new(window) : null;
        try
        {
            Texts.SetLanguage("en");
            BooruWatcherCheckReportView checkReport = await SeedFindingsAsync();
            fixture.Watchers.OnList = () => fixture.Watchers.Snapshot.Select(watcher => watcher.WatcherId == "w-target"
                ? watcher with { LastCheckReport = checkReport } : watcher).ToArray();
            window.SessionHost.BooruServices = services;
            reconcile.Invoke(window, null);
            await WorkViewCaptures.ResizeAsync(window, 1340, 850);
            TabControl tabs = Find<TabControl>("DownloadsTabs");
            TabItem watchersTab = Find<TabItem>("BooruWatchersTab");
            ListBox watchers = Find<ListBox>("DownloadsWatcherList");
            Border inspector = Find<Border>("WorkspaceInspector");
            await Program.WaitUntilAsync(() => Equals(watchersTab.Header, Texts.T("downloads.watcher.tabCount", 4)));
            Require(Equals(tabs.SelectedItem, Find<TabItem>("ThreadsTab")), "The watcher count depended on opening its tab.");
            // The synthetic rows fixture deliberately freezes host capture. Exercise the
            // real pause transition before it takes ownership of the published projection.
            await CheckSessionPauseAsync(tabs, watchersTab, watchers, inspector);

            DataGrid threads = Find<DataGrid>("ThreadsDataGrid");
            var syntheticThread = SnapshotFixtures.Thread(982000001, "982000001", "Unrelated selected thread", 0, 0, board: "wg");
            await using SyntheticShellRows rows = await SyntheticShellRows.CreateAsync(window, [syntheticThread]);
            threads.SelectedItem = rows.Threads[0];
            tabs.SelectedItem = watchersTab;
            await Program.WaitUntilAsync(() => watchers.ItemCount == 4);
            Require(Find<ComboBox>("DownloadsWatcherFilterPicker").SelectedItem is CountedPopupOption all
                    && all.Label == FilterLabel("All") && all.Count == (4).ToString("N0", Texts.Culture),
                "The default watcher filter was not All with the profile-wide count.");
            Require(!threads.IsEffectivelyVisible && ReferenceEquals(threads.SelectedItem, rows.Threads[0]), "The old thread selection was disturbed on entry.");
            Require(fixture.Watchers.Calls.All(call => call == "list") && search.Requests == 0 && fixture.ProviderRequests == 0,
                "Opening Downloads Watchers started work.");

            if (native is not null)
            {
                watchers.SelectedIndex = 0;
                await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible);
                SmokeActionClick.Execute(Find<Button>("InspectorCloseButton"));
                await Program.WaitUntilAsync(() => !inspector.IsVisible);
                ListBoxItem target = await RowAsync(watchers, 1);
                Require(watchers.SelectedIndex == 0 && !target.IsSelected, "The pointer target was already selected.");
                // Closing the inspector rearranges the list. Wait for the actual window hit route at the row's leading edge.
                Point point = default;
                await Program.WaitUntilAsync(() =>
                {
                    point = new Point(20, target.Bounds.Height / 2);
                    return target.TranslatePoint(point, window) is { } at && window.InputHitTest(at) is Visual hit
                        && hit.GetSelfAndVisualAncestors().Contains(target);
                }, () => $"Unselected watcher is not hittable after closing details: {target.Bounds}.");
                await native.RightClickAsync(target, point);
                ContextMenu menu = await OpenMenuAsync(target);
                Require(!inspector.IsVisible && watchers.SelectedIndex == 0,
                    "Right-click on an unselected row opened the wide inspector or changed selection.");
                Require(Item(menu, "booru.ui.watcher.resume").IsEnabled, "Right-click opened actions for the selected watcher instead of the paused row.");
                Require(fixture.Watchers.Calls.All(call => call == "list") && fixture.ProviderRequests == 0,
                    "Opening the watcher context menu started work.");
                await native.ClickAsync(Item(menu, "watch.check"));
                await Program.WaitUntilAsync(() => !menu.IsOpen && fixture.Watchers.Checks == 1);
                Require(fixture.Watchers.Calls.Where(call => call.StartsWith("check:", StringComparison.Ordinal)).SequenceEqual(["check:w-target"]),
                    "The native menu action checked a watcher other than the pointer target.");
            }

            SelectFilter("Waiting");
            Require(watchers.ItemCount == 1, "Waiting includes a paused or blocked watcher.");
            watchers.SelectedIndex = 0;
            if (!inspector.IsEffectivelyVisible) SmokeActionClick.Execute(Find<Button>("DetailsToggleButton"));
            await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible);
            Require(Find<TextBlock>("DownloadsWatcherReason").Text!.Contains(Texts.T("booru.ui.watcher.createHint")), "The baseline explanation is missing.");
            SelectFilter("Blocked");
            Require(watchers.ItemCount == 2, "Blocked did not include both cooldown and error.");
            watchers.SelectedIndex = 0;
            ListBoxItem cooldownRow = await RowAsync(watchers, 0);
            Require(cooldownRow.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.Text == Texts.T("downloads.watcher.retryAt", BooruText.Time(fixture.Clock.GetUtcNow().AddMinutes(6)))),
                "The earliest retry was missing or computed from another watch.");
            string? waitReason = Find<TextBlock>("DownloadsWatcherMessage").Text;
            Require(waitReason?.Contains(Texts.T("downloads.watcher.check.deferred"), StringComparison.Ordinal) == true
                && !waitReason.Contains(Texts.T("downloads.watcher.check.noNewFindings"), StringComparison.Ordinal),
                "The saved cooldown looked like the older completed check with no findings.");
            Require(!Find<Button>("DownloadsWatcherCheck").IsEnabled, "A watcher in cooldown offered to check.");
            if (native is not null)
            {
                ListBoxItem cooldown = await RowAsync(watchers, 0);
                Require(cooldown.Focus(), "Could not focus the cooldown row.");
                await native.ShiftKeyAsync(F10);
                ContextMenu menu = await OpenMenuAsync(cooldown);
                MenuItem check = Item(menu, "watch.check");
                string? reason = AutomationProperties.GetHelpText(Find<Button>("DownloadsWatcherCheck"));
                Require(!check.IsEnabled && reason is { Length: > 0 }
                    && AutomationProperties.GetHelpText(check)?.Contains(reason, StringComparison.Ordinal) == true,
                    "The disabled check in the menu differs from its inspector button.");
                fixture.Clock.Advance(TimeSpan.FromMinutes(7));
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(1200));
                    Require(menu.IsOpen && ReferenceEquals(cooldown.ContextMenu, menu), "The cooldown clock closed the open row menu.");
                }
                finally { fixture.Clock.Advance(TimeSpan.FromMinutes(-7)); }
                await native.KeyAsync(MediaNativeInput.Escape);
                await Program.WaitUntilAsync(() => !menu.IsOpen && ReferenceEquals(window.FocusManager?.GetFocusedElement(), cooldown));
                Require(Find<Border>("WorkspaceInspector").IsEffectivelyVisible, "Escape closed the details along with the context menu.");
            }

            SelectFilter("Paused");
            Require(watchers.ItemCount == 1, "Paused did not isolate the second watcher.");
            watchers.SelectedIndex = 0;
            const string findingsSummary = "2 saved · 1 queued · 7 not downloaded";
            await Program.WaitUntilAsync(() => Find<TextBlock>("DownloadsWatcherCounts").Text == findingsSummary);
            var report = Find<ContentControl>("DownloadsWatcherCheckReportHost").Content as BooruWatcherCheckReportExpander;
            Require(!Find<TextBlock>("DownloadsWatcherVisitNotice").IsEffectivelyVisible
                && report is { IsEffectivelyVisible: true, IsExpanded: false }
                && Find<TextBlock>("DownloadsWatcherFindingsHeading").Text == Texts.T("downloads.watcher.findingsCount", 10)
                && Equals(watchersTab.Header, Texts.T("downloads.watcher.tabCount", 4)),
                "The checked watcher still had a first-visit notice or duplicate report, or filtering changed the tab count.");
            int priorChecks = fixture.Watchers.Checks;
            SmokeActionClick.Execute(Find<Button>("DownloadsWatcherCheck"));
            await Program.WaitUntilAsync(() => Find<TextBlock>("DownloadsWatcherMessage").Text?.Contains("still paused", StringComparison.Ordinal) == true);
            Require(fixture.Watchers.Calls.Count(call => call == "check:w-target") == priorChecks + 1 && fixture.Watchers.Checks == priorChecks + 1,
                "The explicit check did not target exactly the paused watcher.");
            Require(watchers.ItemCount == 1 && threads.SelectedItems.Count == 1, "The one-time check changed a pause or the thread selection.");
            Control shortcutOrigin = watchers.ContainerFromIndex(0) ?? watchers;
            shortcutOrigin.Focus();
            shortcutOrigin.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F5 });
            await Program.WaitUntilAsync(() => fixture.Watchers.Calls.Count(call => call == "check:w-target") == priorChecks + 2);
            Require(threads.SelectedItem == rows.Threads[0], "The watcher shortcut changed the selected thread.");
            Program.CaptureWindow(window, "smoke-downloads-booru-watchers-wide.png");

            await WorkViewCaptures.ResizeAsync(window, 500, 640);
            Require(inspector.IsEffectivelyVisible, "The inspector disappeared in a narrow window.");
            SmokeActionClick.Execute(Find<Button>("InspectorCloseButton"));
            await Program.WaitUntilAsync(() => !inspector.IsVisible && watchers.IsKeyboardFocusWithin);
            Require(watchers.SelectedIndex == 0, "Closing details lost the original watcher selection.");
            Program.CaptureWindow(window, "smoke-downloads-booru-watchers-narrow.png");

            ToggleButton details = Find<ToggleButton>("DetailsToggleButton");
            TextBlock filterLabel = Find<TextBlock>("DownloadsWatcherFilterLabel");
            TextBlock DetailsLabel() => details.GetVisualDescendants().OfType<TextBlock>()
                .Single(label => label.IsEffectivelyVisible && label.Text == Texts.T("detail.title"));
            Require(filterLabel.IsEffectivelyVisible && filterLabel.Text == Texts.T("downloads.watcher.filter")
                && ReferenceEquals(AutomationProperties.GetLabeledBy(Find<ComboBox>("DownloadsWatcherFilterPicker")), filterLabel)
                && DetailsLabel().IsEffectivelyVisible
                && details.TranslatePoint(default, tabs) is { Y: >= -8 and <= 8 },
                "The narrow filter was unlabeled or the labeled Details button left the tabs row.");
            if (native is not null)
            {
                SelectFilter("All");
                ListBoxItem other = await RowAsync(watchers, 0);
                Require(!other.IsSelected, "The narrow pointer target was already selected.");
                await native.RightClickAsync(other, new Point(20, other.Bounds.Height / 2));
                ContextMenu pointerMenu = await OpenMenuAsync(other);
                Require(!inspector.IsVisible && !other.IsSelected && Item(pointerMenu, "booru.ui.watcher.pause").IsEnabled,
                    "Right-click on an unselected row opened narrow details or missed its watcher.");
                await native.KeyAsync(MediaNativeInput.Escape);
                await Program.WaitUntilAsync(() => !pointerMenu.IsOpen && ReferenceEquals(window.FocusManager?.GetFocusedElement(), other));
                SelectFilter("Paused");
                ListBoxItem target = await RowAsync(watchers, 0);
                Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), target), "Closing the narrow details did not focus the watcher row.");
                await native.KeyAsync(MenuKey);
                ContextMenu menu = await OpenMenuAsync(target);
                Require(!inspector.IsVisible && Item(menu, "booru.ui.watcher.resume").IsEnabled,
                    "The Menu key in narrow view did not reach the paused watcher with details closed.");
                await native.KeyAsync(MediaNativeInput.Escape);
                await Program.WaitUntilAsync(() => !menu.IsOpen && ReferenceEquals(window.FocusManager?.GetFocusedElement(), target));
                Require(!inspector.IsVisible, "Dismissing the context menu reopened narrow details.");
                await native.KeyAsync(MediaNativeInput.Enter);
                await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible && Find<Button>("DownloadsWatcherCheck").IsFocused);
                Require(DetailsLabel().TextDecorations is null or { Count: 0 }, "The Details button was underlined when open.");
                await native.KeyAsync(MediaNativeInput.Escape);
                await Program.WaitUntilAsync(() => !inspector.IsVisible && ReferenceEquals(window.FocusManager?.GetFocusedElement(), target));
                Point rowPoint = new(20, target.Bounds.Height / 2);
                await native.ClickAsync(target, rowPoint);
                Require(!inspector.IsVisible, "A single click opened narrow details.");
                await native.ClickAsync(target, rowPoint);
                await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible);
            }
            else SmokeActionClick.Execute(details);
            await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible);
            await WorkViewCaptures.ResizeAsync(window, 700, 735);
            Require(DetailsLabel().IsEffectivelyVisible && details.TranslatePoint(default, tabs) is { Y: >= -8 and <= 8 }
                && Find<Button>("DownloadsWatcherMore").IsEffectivelyVisible,
                "The Details switch or inspector actions were missing at 700 px.");
            if (native is not null)
            {
                await native.ClickAsync(details);
                await Program.WaitUntilAsync(() => !inspector.IsVisible && details.IsChecked == false);
                await native.ClickAsync(details);
                await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible && details.IsChecked == true);
            }
            await WorkViewCaptures.ResizeAsync(window, 500, 640);
            if (native is not null)
            {
                ListBoxItem target = await RowAsync(watchers, 0);
                // In the narrow layout the details overlay the right part of the list.
                await native.RightClickAsync(target, new Point(20, target.Bounds.Height / 2));
                ContextMenu menu = await OpenMenuAsync(target);
                Require(Item(menu, "downloads.watcher.openBooru").IsEnabled, "The narrow details covered the watcher row action.");
                await native.KeyAsync(MediaNativeInput.Escape);
                await Program.WaitUntilAsync(() => !menu.IsOpen && ReferenceEquals(window.FocusManager?.GetFocusedElement(), target));
                Require(inspector.IsEffectivelyVisible, "Dismissing the context menu closed narrow details.");
            }
            await ClickAsync(Find<Button>("DownloadsWatcherOpenBooru"));
            await Program.WaitUntilAsync(() => window.BooruPageForTests is { IsEffectivelyVisible: true }
                && window.FocusManager?.GetFocusedElement() is Border { Name: "BooruWatcher:w-target" });
            Require(ReferenceEquals(window.SessionHost.GetBooruWatcherList(services), window.BooruPageForTests!.Model.Watchers),
                "Downloads and the exact Booru destination use different watcher models.");
            Require(search.Requests == 0 && fixture.Queue.Loads.Count == 0, "Exact navigation started a search or transfer.");

            await WorkViewCaptures.ResizeAsync(window, 1340, 850);
            BooruPage page = window.BooruPageForTests!;
            Require(page.View.TryShowQueryInNewTab("unfinished_draft", search), "The existing draft could not be opened.");
            int draft = page.View.SearchTabs.ActiveId!.Value;
            page.View.ShowWatchers(search);
            await CheckReportAsync(page.View, "BooruWatcherCheckReport:w-target");
            await CheckWatcherBrowserActionAsync(page, "w-error", canOpen: false);
            await CheckWatcherBrowserActionAsync(page, "w-target", canOpen: true);
            await Program.WaitUntilAsync(() => fixture.Links.Opened.Count > 0, () => "The authorized e926 browser action did not run.");
            Require(fixture.Links.Opened.SequenceEqual([$"https://e926.net/posts/{latest}"]) && search.Requests == 0,
                "The browser action changed or started an internal lookup.");
            await ClickAsync(await WatcherActionAsync(BooruWorkbenchView.WatcherSearchPrefix));
            await Program.WaitUntilAsync(() => page.Model.Search.View.Status == BooruSearchStatus.Empty);
            int searchTab = page.View.SearchTabs.ActiveId!.Value;
            Require(searchTab != draft && page.View.SearchTabs.ViewOf(draft)?.Input == "unfinished_draft"
                && page.Model.Search.View.ProviderId == "e926" && page.Model.Search.View.ExecutedQuery == query
                && search.Searches.SequenceEqual([(query, 1)]), "The internal button did not open the exact search or replaced the draft.");
            page.View.ShowWatchers(search);
            await ClickAsync(await WatcherActionAsync(BooruWorkbenchView.WatcherSearchPrefix));
            Require(page.View.SearchTabs.ActiveId == searchTab && search.Requests == 1, "The same clean search was not reused.");

            page.View.ShowWatchers(search);
            await ClickAsync(await WatcherActionAsync(BooruWorkbenchView.WatcherFindingsPrefix));
            ListBox findings = Find<ListBox>("DownloadsWatcherFindingsList");
            await Program.WaitUntilAsync(() => findings.IsEffectivelyVisible && findings.ItemCount == 8);
            var first = (DownloadsWatcherFinding)findings.Items[0]!;
            Require(first.Post == BooruPostKey.FromLegacy("e926", latest) && first.State == DownloadsWatcherFindingState.Local
                && first.FoundAtUtc == fixture.Clock.GetUtcNow().AddMinutes(10)
                && Find<TextBlock>("DownloadsWatcherCounts").Text == findingsSummary
                && search.Requests == 1, "The local view used another watch, lost its status or requested provider results.");
            ListBoxItem findingRow = await RowAsync(findings, 0);
            string status = Texts.T("downloads.watcher.finding.Local");
            string findingLabel = $"{status} · #{latest}";
            string shortTime = BooruText.ShortFindingTime(first.FoundAtUtc, fixture.Clock.GetUtcNow());
            bool isNew = findingRow.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>()
                .Any(mark => mark.IsEffectivelyVisible && mark.Opacity > 0);
            string spokenStatus = isNew ? Texts.T("downloads.watcher.visit.newRow", status) : status;
            string fullLabel = $"{spokenStatus} · #{latest} · {BooruText.Time(first.FoundAtUtc)}";
            TextBlock[] findingTexts = findingRow.GetVisualDescendants().OfType<TextBlock>()
                .Where(label => label.IsEffectivelyVisible && label.TextWrapping == Avalonia.Media.TextWrapping.NoWrap).ToArray();
            Require(AutomationProperties.GetName(findingRow) == fullLabel
                && findingTexts.Any(label => label.Text == findingLabel)
                && findingTexts.Any(label => label.Text == shortTime && label.TextAlignment == Avalonia.Media.TextAlignment.Right),
                "The finding row did not present its localized post, time and state to both users and automation.");
            int catalogReads = window.SessionHost.BooruCatalogReads;
            await ClickAsync(Find<Button>("DownloadsWatcherFindingsNext"));
            Require(findings.ItemCount == 2 && ((DownloadsWatcherFinding)findings.Items[1]!).Post.PostId == oldest,
                "The next page did not include the oldest finding.");
            Require(window.SessionHost.BooruCatalogReads == catalogReads, "Paging the local list reread the catalog.");
            await ClickAsync(Find<Button>("DownloadsWatcherOpenPost"));
            await Program.WaitUntilAsync(() => page.IsEffectivelyVisible && page.Model.Search.View.Status == BooruSearchStatus.Results);
            Require(search.PostReads.SequenceEqual(["940000002"])
                && page.Model.Search.View.ExecutedPostIdentity == BooruPostKey.FromLegacy("e926", "940000002"),
                "The exact finding did not open in the regular internal post lookup.");

            page.View.ShowWatchers(search);
            await ClickAsync(await WatcherActionAsync(BooruWorkbenchView.WatcherFindingsPrefix));
            var detailTabs = Find<TabControl>("InspectorPreviewTabs");
            detailTabs.SelectedItem = Find<TabItem>("InspectorMediaTab");
            await Program.WaitUntilAsync(() => findings.ItemCount == 2
                && findings.Items.OfType<DownloadsWatcherFinding>().All(row => row.State == DownloadsWatcherFindingState.Local)
                && Find<Button>("DownloadsWatcherOpenMedia") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true });
