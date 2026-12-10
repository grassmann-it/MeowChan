using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
        var profileLease = window.SessionHost.ProfileLeaseForTests;
        BooruWorkspaceContent content = window.SessionHost.LocalMediaContent;
        BooruContentProfileStore profileStore = new(profileLease);
        using (var admission = profileLease.Admission.EnterOrdinaryWriter())
            content.Publish(profileStore.SaveAdmitted(rules, profileStore.Load().Revision, admission));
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
            Require(window.SessionHost.ReadLocalMediaBoundary().ReasonFor(BooruPostKey.FromLegacy(search.ProviderId, latest))
                == BooruContentReason.Allowed, "The saved watcher fixture did not satisfy the Media page's profile rules.");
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

            Find<TabControl>("InspectorPreviewTabs").SelectedItem = Find<TabItem>("InspectorInfoTab");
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
            string? waitReason = WatcherInfoText("DownloadsWatcherCheckNotice").Text;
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
                object? selected = watchers.SelectedItem;
                fixture.Clock.Advance(TimeSpan.FromMinutes(7));
                try
                {
                    fixture.Queue.RaiseLocalStatesChanged();
                    await Task.Delay(TimeSpan.FromMilliseconds(1200));
                    Require(menu.IsOpen && ReferenceEquals(cooldown.ContextMenu, menu)
                        && ReferenceEquals(watchers.ContainerFromIndex(0), cooldown)
                        && ReferenceEquals(watchers.SelectedItem, selected),
                        "The cooldown refresh changed the open row menu, its target, or the selection.");
                }
                finally { fixture.Clock.Advance(TimeSpan.FromMinutes(-7)); }
                await native.KeyAsync(MediaNativeInput.Escape);
                await Program.WaitUntilAsync(() => !menu.IsOpen && ReferenceEquals(window.FocusManager?.GetFocusedElement(), cooldown));
                Require(Find<Border>("WorkspaceInspector").IsEffectivelyVisible, "Escape closed the details along with the context menu.");
            }

            SelectFilter("Paused");
            Require(watchers.ItemCount == 1, "Paused did not isolate the second watcher.");
            watchers.SelectedIndex = 0;
            await Program.WaitUntilAsync(() => WatcherInfoText("DownloadsWatcherMetric0").Text == Texts.T("downloads.watcher.findingsCount", 10)
                && WatcherInfoText("DownloadsWatcherMetric1").Text == Texts.T("downloads.watcher.count.Local", 2)
                && WatcherInfoText("DownloadsWatcherMetric2").Text == Texts.T("downloads.watcher.count.Pending", 1));
            var report = Find<Control>("DownloadsWatcherInfoBody").GetVisualDescendants().OfType<BooruWatcherCheckReportExpander>().Single();
            Require(!Find<TextBlock>("DownloadsWatcherVisitNotice").IsEffectivelyVisible
                && report is { IsEffectivelyVisible: true, IsExpanded: false }
                && AutomationProperties.GetName(Find<TabItem>("InspectorMediaTab")) == Texts.T("downloads.watcher.findingsCount", 10)
                && Equals(watchersTab.Header, Texts.T("downloads.watcher.tabCount", 4)),
                "The checked watcher still had a first-visit notice or duplicate report, or filtering changed the tab count.");
            int priorChecks = fixture.Watchers.Checks;
            SmokeActionClick.Execute(Find<Button>("DownloadsWatcherCheck"));
            await Program.WaitUntilAsync(() => WatcherInfoText("DownloadsWatcherCheckNotice").Text?.Contains("still paused", StringComparison.Ordinal) == true);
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
                && Find<Button>("InspectorMoreActions").IsEffectivelyVisible,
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
            var findings = Find<InspectorMediaGrid>("DownloadsWatcherFindingGrid");
            await Program.WaitUntilAsync(() => findings.IsEffectivelyVisible && findings.ItemCount == 10);
            var first = ((InspectorKeyedMediaItem)findings.Items[0]!).Finding;
            Require(first.Post == BooruPostKey.FromLegacy("e926", latest) && first.State == DownloadsWatcherFindingState.Local
                && first.FoundAtUtc == fixture.Clock.GetUtcNow().AddMinutes(10)
                && search.Requests == 1, "The local view used another watch, lost its status or requested provider results.");
            ListBoxItem findingTile = await RowAsync(findings, 0);
            string label = AutomationProperties.GetName(findingTile);
            Require(label.Contains(Texts.T("downloads.watcher.finding.Local"), StringComparison.Ordinal)
                && label.Contains("#" + latest, StringComparison.Ordinal)
                && label.Contains(DisplayTime.Exact(first.FoundAtUtc), StringComparison.Ordinal)
                && Equals(label, ToolTip.GetTip(findingTile)),
                "The finding tile did not expose its localized post, time and state.");
            findingTile.Focus();
            findingTile.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.End });
            Require(findings.SelectedPost?.PostId == oldest, "The grid did not reach the oldest finding without a pager.");
            var exact = BooruPostKey.FromLegacy("e926", "940000002");
            findings.SelectPost(exact, focus: true);
            int exactIndex = findings.SelectedIndex;
            ListBoxItem remoteTile = await RowAsync(findings, exactIndex);
            remoteTile.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await Program.WaitUntilAsync(() => page.IsEffectivelyVisible && page.Model.Search.View.Status == BooruSearchStatus.Results);
            Require(search.PostReads.SequenceEqual(["940000002"]) && page.Model.Search.View.ExecutedPostIdentity == exact,
                "The exact finding did not open in the regular internal post lookup.");

            page.View.ShowWatchers(search);
            await ClickAsync(await WatcherActionAsync(BooruWorkbenchView.WatcherFindingsPrefix));
            var detailTabs = Find<TabControl>("InspectorPreviewTabs");
            var filter = Find<ComboBox>("DownloadsWatcherStateFilter");
            await Program.WaitUntilAsync(() => findings.IsEffectivelyVisible && findings.ItemCount == 10);
            filter.SelectedIndex = 1;
            await Program.WaitUntilAsync(() => findings.ItemCount == 2
                && findings.Items.OfType<InspectorKeyedMediaItem>().All(row => row.Finding.State == DownloadsWatcherFindingState.Local));
            ListBoxItem savedTile = await RowAsync(findings, 0);
            Require(savedTile.Focus(), "Could not focus the saved finding.");
            if (native is null) savedTile.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Apps });
            else await native.ShiftKeyAsync(F10);
            ContextMenu tileMenu = await OpenMenuAsync(savedTile);
            if (native is null) SmokeActionClick.Execute(Item(tileMenu, "watcher.show-media"));
            else await native.ClickAsync(Item(tileMenu, "watcher.show-media"));
            await Program.WaitUntilAsync(() => window.MediaPageForTests is { IsEffectivelyVisible: true } mediaPage
                && mediaPage.CurrentFilter().Thread == MeowChan.Gallery.BooruMediaIdentity.Thread(first.Post)
                && window.FocusManager?.GetFocusedElement() is ListBoxItem { DataContext: MediaLibraryTileRow tile } focused
                && ReferenceEquals(mediaPage.Grid.ContainerFromIndex(tile.Index), focused)
                && ReferenceEquals(mediaPage.Grid.SelectedItem, tile)
                && MediaPage.IsSavedBooruEntry(tile.Entry, first.Post)
                && focused.FindAncestorOfType<ScrollContentPresenter>() is { } viewport
                && focused.TranslatePoint(default, viewport) is { } position
                && new Rect(position, focused.Bounds.Size).Intersects(new Rect(viewport.Bounds.Size)),
                () => $"Watcher original {first.Post} did not reach its selected and visible media tile. "
                    + $"Focus={window.FocusManager?.GetFocusedElement()}, selection={window.MediaPageForTests?.Grid.SelectedIndex}.");
            Require(search.Requests == 2, "Opening the saved original contacted the provider.");

            SmokeActionClick.Execute(Find<Button>("DownloadsNavigationButton"));
            await Program.WaitUntilAsync(() => watchers.IsEffectivelyVisible && watchers.SelectedItem is not null);
            detailTabs.SelectedItem = Find<TabItem>("InspectorMediaTab");
            await Program.WaitUntilAsync(() => findings.IsEffectivelyVisible && findings.ItemCount == 10);
            findings.SelectedIndex = 1;
            Require(findings.SelectedItem is InspectorKeyedMediaItem
                { Finding.State: DownloadsWatcherFindingState.Pending }, "The pending finding was not selected for the watcher-wide action.");
            int priorProviderRequests = fixture.ProviderRequests;
            await ClickAsync(Find<Button>("DownloadsWatcherOpenLatestLocal"));
            ContentControl galleryHost = Find<ContentControl>("GalleryHost");
            await Program.WaitUntilAsync(() => galleryHost.IsEffectivelyVisible && galleryHost.Content is GalleryViewer gallery
                && gallery.CurrentEntry?.Asset.OriginalFileName == latest + ".png",
                () => $"Latest watcher original {latest}: gallery visible={galleryHost.IsEffectivelyVisible}, "
                    + $"actual file={(galleryHost.Content as GalleryViewer)?.CurrentEntry?.Asset.OriginalFileName ?? "(none)"}.");
            Require(search.Requests == 2 && fixture.ProviderRequests == priorProviderRequests,
                "The watcher-wide local shortcut contacted the provider.");
            await GalleryViewerChecksAccess.WaitForLayoutAsync(window);
            GalleryViewerChecksAccess.Click((GalleryViewer)galleryHost.Content!, "GalleryClose");
            await Program.WaitUntilAsync(() => !galleryHost.IsVisible);
            SmokeActionClick.Execute(Find<Button>("DownloadsNavigationButton"));
            await Program.WaitUntilAsync(() => watchers.IsEffectivelyVisible && watchers.SelectedItem is not null);
            SelectFilter("All");
            SmokeActionClick.Execute(Find<Button>("DownloadsWatcherPause"));
            await Program.WaitUntilAsync(() => fixture.Watchers.Calls.Contains("resume:w-target")
                && Find<Button>("DownloadsWatcherPause").Content is GalleryToolbarActionContent pause
                && pause.Text == Texts.T("booru.ui.watcher.pause"));
            SmokeActionClick.Execute(Find<Button>("DownloadsWatcherPause"));
            await Program.WaitUntilAsync(() => fixture.Watchers.Calls.Contains("pause:w-target")
                && Find<Button>("DownloadsWatcherPause").Content is GalleryToolbarActionContent resume
                && resume.Text == Texts.T("booru.ui.watcher.resume"));
            if (native is not null)
            {
                Button more = Find<Button>("InspectorMoreActions");
                Require(more.Focus(), "Could not focus the details menu button.");
                await native.KeyAsync(MediaNativeInput.Space);
                ContextMenu detailsMenu = await OpenMenuAsync(more);
                Require(Item(detailsMenu, "watch.remove").IsEnabled, "Remove was missing from the details menu.");
                await native.KeyAsync(MediaNativeInput.Escape);
                await Program.WaitUntilAsync(() => !detailsMenu.IsOpen && more.IsFocused);

                await native.KeyAsync(MediaNativeInput.Space);
                detailsMenu = await OpenMenuAsync(more);
                await native.ClickAsync(Item(detailsMenu, "watch.remove"));
                Button cancelRemoval = Find<Button>("DownloadsWatcherRemoveCancel");
                await Program.WaitUntilAsync(() => cancelRemoval.IsFocused);
                Require(!fixture.Watchers.Calls.Contains("remove:w-target"), "Remove skipped the safe confirmation.");
                await native.KeyAsync(MediaNativeInput.Space);
                await Program.WaitUntilAsync(() => !cancelRemoval.IsEffectivelyVisible && more.IsFocused);

                int removedIndex = watchers.SelectedIndex;
                ListBoxItem target = await RowAsync(watchers, removedIndex);
                object? neighbor = watchers.Items[removedIndex + 1];
                await native.RightClickAsync(target);
                ContextMenu rowMenu = await OpenMenuAsync(target);
                await native.ClickAsync(Item(rowMenu, "watch.remove"));
                await Program.WaitUntilAsync(() => cancelRemoval.IsFocused);
                await native.KeyAsync(MediaNativeInput.Space);
                await Program.WaitUntilAsync(() => !cancelRemoval.IsEffectivelyVisible && target.IsFocused);
                await native.KeyAsync(Delete);
                await Program.WaitUntilAsync(() => cancelRemoval.IsFocused);
                Require(!fixture.Watchers.Calls.Contains("remove:w-target"), "Delete skipped the safe confirmation.");
                await native.KeyAsync(MediaNativeInput.Tab);
                await Program.WaitUntilAsync(() => Find<Button>("DownloadsWatcherRemoveConfirm").IsFocused);
                await native.KeyAsync(MediaNativeInput.Space);
                await Program.WaitUntilAsync(() => Equals(watchersTab.Header, Texts.T("downloads.watcher.tabCount", 3))
                    && Equals(watchers.SelectedItem, neighbor) && watchers.ContainerFromIndex(removedIndex) is { IsFocused: true });
                Require(fixture.Watchers.Calls.Count(call => call == "remove:w-target") == 1, "The confirmed removal targeted another watcher.");
            }
            tabs.SelectedItem = Find<TabItem>("ThreadsTab");
            Require(threads.IsEffectivelyVisible && ReferenceEquals(threads.SelectedItem, rows.Threads[0]), "Returning to Threads lost its selection.");
            int priorCount = fixture.Watchers.Snapshot.Count;
            fixture.Watchers.Seed(BooruUiFixtures.Watcher("w-count", "count", clock: fixture.Clock));
            fixture.Watchers.RaiseChanged();
            await Program.WaitUntilAsync(() => Equals(watchersTab.Header, Texts.T("downloads.watcher.tabCount", priorCount + 1)));
            await fixture.Watchers.RemoveAsync("w-count", CancellationToken.None);
            fixture.Watchers.RaiseChanged();
            await Program.WaitUntilAsync(() => Equals(watchersTab.Header, Texts.T("downloads.watcher.tabCount", priorCount)));
        }
        finally
        {
            Texts.SetLanguage(language);
            window.SessionHost.BooruServices = originalService;
            reconcile.Invoke(window, null);
        }

        async Task CheckSessionPauseAsync(TabControl tabs, TabItem watchersTab, ListBox watchers, Border inspector)
        {
            object? previousTab = tabs.SelectedItem;
            bool wasSessionPaused = window.SessionHost.Projection.IsPaused;
            tabs.SelectedItem = watchersTab;
            await Program.WaitUntilAsync(() => watchers.ItemCount == 4);
            SelectFilter("Waiting");
            Require(watchers.ItemCount == 1, "The waiting watcher was missing before pausing the session.");
            watchers.SelectedIndex = 0;
            if (!inspector.IsEffectivelyVisible) SmokeActionClick.Execute(Find<Button>("DetailsToggleButton"));
            TabControl details = Find<TabControl>("InspectorPreviewTabs");
            TabItem info = Find<TabItem>("InspectorInfoTab");
            details.SelectedItem = info;
            TextBlock reason = Find<TextBlock>("DownloadsWatcherReason");
            Button check = Find<Button>("DownloadsWatcherCheck");
            string sessionPause = BooruText.CodeText(BooruCodes.SessionPaused);
            string paused = Texts.T("downloads.watcher.state.Paused");
            string waiting = Texts.T("downloads.watcher.state.Waiting");
            DateTimeOffset firstNextCheck = fixture.Watchers.Snapshot.Single(watcher => watcher.WatcherId == "w-first").NextCheckAt!.Value;
            string nextCheck = Texts.T("booru.ui.watcher.nextCheck",
                BooruText.Time(firstNextCheck, "booru.ui.watcher.notScheduled"));
            string exactCardNextCheck = Texts.T("booru.ui.watcher.nextCheck", DisplayTime.Exact(firstNextCheck));
            bool RowDisplays(string text) => watchers.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block.IsEffectivelyVisible && block.Text?.EndsWith(text, StringComparison.Ordinal) == true);
            string PauseState() => $"Host paused={window.SessionHost.Projection.IsPaused}, rows={watchers.ItemCount}, "
                + $"selected={watchers.SelectedIndex}, inspector visible={inspector.IsEffectivelyVisible}, "
                + $"reason visible={reason.IsEffectivelyVisible}, check enabled={check.IsEffectivelyEnabled}, reason={reason.Text}";
            try
            {
                await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible && reason.IsEffectivelyVisible, PauseState);
                TextBlock firstVisit = Find<TextBlock>("DownloadsWatcherVisitNotice");
                details.SelectedItem = Find<TabItem>("InspectorMediaTab");
                await Program.WaitUntilAsync(() => firstVisit.IsEffectivelyVisible
                    && firstVisit.Text == Texts.T("downloads.watcher.visit.first"));
                details.SelectedItem = info;
                await window.SessionHost.SetPausedAsync(true);
                Require(window.SessionHost.Projection.IsPaused, "The host did not publish the real pause. " + PauseState());
                await Program.WaitUntilAsync(() => watchers.ItemCount == 0 && !reason.IsEffectivelyVisible, PauseState);
                SelectFilter("Paused");
                await Program.WaitUntilAsync(() => watchers.ItemCount == 3 && watchers.SelectedIndex == 0
                    && inspector.IsEffectivelyVisible && reason.IsEffectivelyVisible
                    && reason.Text?.Contains(sessionPause, StringComparison.Ordinal) == true
                    && RowDisplays(" · " + paused) && !RowDisplays(nextCheck), PauseState);
                await Program.WaitUntilAsync(() => check.IsEffectivelyEnabled, PauseState);
                await ClickAsync(Find<Button>("DownloadsWatcherOpenBooru"));
                bool CardDisplays(string text) => window.BooruPageForTests is { IsEffectivelyVisible: true } page
                    && page.GetVisualDescendants().OfType<Border>().FirstOrDefault(card => card.Name == "BooruWatcher:w-first")
                        ?.GetVisualDescendants().OfType<TextBlock>()
                        .Any(block => block.IsEffectivelyVisible && block.Text?.Contains(text, StringComparison.Ordinal) == true) == true;
                bool CardScheduleHasExact(string text) => window.BooruPageForTests is { IsEffectivelyVisible: true } page
                    && page.GetVisualDescendants().OfType<Border>().FirstOrDefault(card => card.Name == "BooruWatcher:w-first")
                        ?.GetVisualDescendants().OfType<TextBlock>()
                        .Any(block => block.IsEffectivelyVisible
                            && AutomationProperties.GetHelpText(block)?.Contains(text, StringComparison.Ordinal) == true) == true;
                await Program.WaitUntilAsync(() => CardDisplays(Texts.T("booru.ui.watcher.status.Paused"))
                    && !CardScheduleHasExact(exactCardNextCheck)
                    && window.BooruPageForTests!.GetVisualDescendants().OfType<TextBlock>()
                        .Any(block => block.IsEffectivelyVisible && block.Text == sessionPause));
                Require(window.BooruPageForTests!.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.Name == BooruWorkbenchView.CheckPrefix + "w-first").IsEffectivelyEnabled,
                    "Session pause disabled a manual check on the Booru page.");
                await window.SessionHost.SetPausedAsync(false);
                await Program.WaitUntilAsync(() => CardDisplays(Texts.T("booru.ui.watcher.status.Active"))
                    && CardScheduleHasExact(exactCardNextCheck));
                await ClickAsync(Find<Button>("DownloadsNavigationButton"));
                SelectFilter("Waiting");
                await Program.WaitUntilAsync(() => watchers.ItemCount == 1 && watchers.SelectedIndex == 0
                    && RowDisplays(" · " + waiting) && RowDisplays(nextCheck)
                    && WatcherInfoText("DownloadsWatcherMetric4").Text == BooruText.Time(fixture.Clock.GetUtcNow().AddMinutes(12))
                    && reason.Text?.Contains(sessionPause, StringComparison.Ordinal) != true, PauseState);
                await window.SessionHost.SetPausedAsync(true);
                SelectFilter("Paused");
                await Program.WaitUntilAsync(() => watchers.ItemCount == 3);
                watchers.SelectedIndex = 1;
                await Program.WaitUntilAsync(() => inspector.IsEffectivelyVisible && reason.IsEffectivelyVisible
                    && reason.Text is { } text && text.Contains(sessionPause, StringComparison.Ordinal)
                    && text.Contains(Texts.T("downloads.watcher.pausedHelp"), StringComparison.Ordinal), PauseState);
            }
            finally
            {
                await window.SessionHost.SetPausedAsync(wasSessionPaused);
                if (inspector.IsEffectivelyVisible) SmokeActionClick.Execute(Find<Button>("InspectorCloseButton"));
                SelectFilter("All");
                watchers.SelectedIndex = -1;
                tabs.SelectedItem = previousTab;
            }
        }

        async Task<BooruWatcherCheckReportView> SeedFindingsAsync()
        {
            string profile = window.SessionHost.ProfileDirectory;
            var lease = window.SessionHost.ProfileLeaseForTests;
            BooruCatalogStore catalog = new(profile, lease);
            DateTimeOffset now = fixture.Clock.GetUtcNow();
            BooruPostClaim Claim(string id) =>
                new("e926", id, BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "s");
            for (int n = 1; n <= 10; n++)
            {
                string id = (940000000 + n).ToString(System.Globalization.CultureInfo.InvariantCulture);
                catalog.RecordObservation(Claim(id), now.AddMinutes(n), BooruFindingKind.Watcher, "w-target", query,
                    n switch
                    {
                        9 => _ => BooruOriginalIntent.Requested,
                        8 => _ => BooruOriginalIntent.Unavailable,
                        _ => null
                    });
            }
            catalog.RecordObservation(Claim("940000011"), now.AddMinutes(11), BooruFindingKind.Watcher, "w-first", query);
            catalog.RecordObservation(Claim("940000012"), now.AddMinutes(12), BooruFindingKind.Search, null, query);
            catalog.RecordObservation(Claim(staleLatest), now.AddMinutes(13), BooruFindingKind.Watcher, "w-error", "sky");
            foreach (string id in new[] { latest, saved })
            {
                BooruPostKey key = BooruPostKey.FromLegacy("e926", id);
                string directory = Path.Combine(profile, "watcher-fixture", id);
                string fileName = id + ".png";
                await BooruMediaChecks.WriteOriginalAsync(directory, fileName, BooruMediaKey.Original(key).StorageId, BooruUiFixtures.Png(10));
                string assetId = (await MediaAssetReader.OpenAsync(directory)).GetPage().Single().AssetId;
                catalog.LinkLocalAsset(key.SourceId, key.PostId, assetId, Path.Combine(directory, fileName));
            }
            BooruWatcherRecord watcher = new("w-target", "e926", query, "Paused", now)
            {
                LastCheckReport = new(now, DanbooruWatcherCheckKind.Completed,
                [
                    new(latest, DanbooruWatcherAdmissionResult.AlreadyLinked),
                    new(pending, DanbooruWatcherAdmissionResult.Queued),
                    new(unavailable, DanbooruWatcherAdmissionResult.Unavailable),
                    new(saved, DanbooruWatcherAdmissionResult.Queued)
                ])
            };
            return BooruWatcherCheckReportProjection.Read(catalog.Read(), watcher, content.Snapshot.Filter)
                ?? throw new InvalidOperationException("The selected watcher report was not projected.");
        }

        async Task CheckReportAsync(Control root, string name)
        {
            BooruWatcherCheckReportExpander? report = null;
            await Program.WaitUntilAsync(() => (report = root.GetVisualDescendants().OfType<BooruWatcherCheckReportExpander>()
                .FirstOrDefault(candidate => candidate.Name == name && candidate.IsEffectivelyVisible)) is not null,
                () => "Missing last check report " + name);
            BooruWatcherCheckReportExpander expander = report!;
            Require(!expander.IsExpanded && expander.Content is null, "A collapsed report allocated visible rows.");
            expander.IsExpanded = true;
            Require(expander.Content is StackPanel details && details.Children.OfType<TextBlock>().Skip(1)
                .Select(label => label.Text).SequenceEqual(
                [
                    ReportLabel(latest, "AlreadyLocal"),
                    ReportLabel(pending, "Queued"),
                    ReportLabel(unavailable, "OriginalUnavailable"),
                    ReportLabel(saved, "Saved")
                ]), "The watcher report did not display the observed per-post outcomes.");
            expander.IsExpanded = false;
            Require(expander.Content is null, "Collapsing the report retained the old row controls.");
        }

        static string ReportLabel(string id, string state) => Texts.T("booru.ui.watcher.checkReport.row", id,
            Texts.T("booru.ui.watcher.checkReport.state" + state));

        async Task<Button> WatcherActionAsync(string prefix)
        {
            Button? action = null;
            await Program.WaitUntilAsync(() =>
            {
                action = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button.Name == prefix + "w-target" && button.IsEffectivelyVisible);
                return action is not null;
            });
            return action!;
        }

        async Task CheckWatcherBrowserActionAsync(BooruPage page, string watcherId, bool canOpen)
        {
            Border? card = null;
            await Program.WaitUntilAsync(() => (card = page.View.GetVisualDescendants().OfType<Border>().FirstOrDefault(candidate =>
                candidate.Name == "BooruWatcher:" + watcherId && candidate.IsEffectivelyVisible)) is not null,
                () => "No visible watcher card for " + watcherId);
            Border target = card!;
            Button? open = target.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == BooruWorkbenchView.WatcherOpenPrefix + watcherId);
            Require((open is not null) == canOpen, "The watcher browser control did not match the current findings revision for " + watcherId);
            if (open is not null && WorkViewPolicy.Resolve("booru.result.open", page.View.CurrentWorkView) != Presence.Overflow)
            {
                Require(open.IsEffectivelyVisible && open.IsEffectivelyEnabled, "The watcher browser control was not available inline.");
                await ClickAsync(open);
                return;
            }
            Require(open is null || !open.IsEffectivelyVisible, "The overflow browser action was visible inline.");

            target.BringIntoView();
            if (native is null) target.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            else await native.RightClickAsync(target, new Point(12, 12));
            ContextMenu menu = await OpenMenuAsync(target);
            try
            {
                MenuItem? entry = menu.Items.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Tag, BooruWorkbenchView.MenuOpenPost));
                Require((entry is not null) == canOpen, "The watcher menu did not match the current findings revision for " + watcherId);
                if (entry is null) return;
                Require(entry.IsEffectivelyVisible && entry.IsEffectivelyEnabled, "The watcher browser entry was unavailable.");
                if (native is null) SmokeActionClick.Execute(entry);
                else await native.ClickAsync(entry);
            }
            finally { menu.Close(); }
        }

        async Task ClickAsync(Button button)
        {
            if (native is null) { SmokeActionClick.Execute(button); return; }
            button.BringIntoView();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            await native.ClickButtonAsync(button);
        }

        TextBlock WatcherInfoText(string name) => Find<Control>("DownloadsWatcherInfoBody")
            .GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == name);

        T Find<T>(string name) where T : Control => window.FindControl<T>(name) ?? throw new InvalidOperationException("Missing control " + name);
        void SelectFilter(string state)
        {
            var picker = Find<ComboBox>("DownloadsWatcherFilterPicker");
            picker.SelectedItem = picker.Items.OfType<CountedPopupOption>().Single(item => item.Label == FilterLabel(state)
                && Enumerable.Range(0, fixture.Watchers.Snapshot.Count + 1).Any(count => item.Count == count.ToString("N0", Texts.Culture)));
        }

        static string FilterLabel(string state) => Texts.T("downloads.watcher.state." + state);
    }

    private static async Task<ListBoxItem> RowAsync(ListBox list, int index)
    {
        await Program.WaitUntilAsync(() => list.ContainerFromIndex(index) is ListBoxItem { IsArrangeValid: true, IsEffectivelyVisible: true });
        return (ListBoxItem)list.ContainerFromIndex(index)!;
    }

    private static async Task<ContextMenu> OpenMenuAsync(Control origin)
    {
        await Program.WaitUntilAsync(() => origin.ContextMenu is { IsOpen: true } menu && menu.Bounds.Width > 0,
            () => "No context menu opened for " + (origin.Name ?? "the watcher row") + ".");
        return origin.ContextMenu!;
    }

    private static MenuItem Item(ContextMenu menu, string id) => menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, id));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
