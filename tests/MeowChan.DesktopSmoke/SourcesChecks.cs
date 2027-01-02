using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using NotificationCard = Avalonia.Controls.Notifications.NotificationCard;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.WorkViews;
using MeowChan.Http;
using Ursa.Controls;
using SourceMaturity = MeowChan.PluginSdk.SourceMaturity;
using SourceWording = MeowChan.Desktop.Plugins.SourceWording;
using SourceWordingMaintenance = MeowChan.Desktop.Plugins.SourceWordingMaintenance;
using SourceWordingMaturity = MeowChan.Desktop.Plugins.SourceWordingMaturity;
using SourceWordingClassification = MeowChan.Desktop.Plugins.SourceWordingClassification;

namespace MeowChan.DesktopSmoke;

internal static class SourcesChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        // Dismiss earlier deliberate preference-failure fixtures before this page's visual checks.
        foreach (NotificationCard notification in window.GetVisualDescendants().OfType<NotificationCard>().ToArray())
            notification.Close();
        await Program.WaitUntilAsync(() => !window.GetVisualDescendants().OfType<NotificationCard>()
            .Any(notification => notification.IsEffectivelyVisible));
        Config initial = Config.LoadConfig();
        double width = window.Width;
        double height = window.Height;
        await SmokeNavigation.GoToAsync(window, MainWindow.WorkspacePage.Sources);
        using MediaNativeInput native = new(window);
        ContentControl host = window.FindControl<ContentControl>("SourcesPageHost")!;
        object? previous = host.Content;
        if (previous is SourcesPage livePage)
        {
            Texts.SetLanguage("en");
            await CheckMergedCommandRoutesAsync(window, livePage);
            await Program.WaitUntilAsync(() => SmokeNavigation.IsEnabled(window, MainWindow.WorkspacePage.Sources) && !window.SessionRowsApplying);
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Sources);
            // Navigation may defer the page refresh until the current row frame is complete.
            await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Sources
                && !window.SessionRowsApplying && MergedSourcesSmoke.SourceList(livePage).Matches.Count > 0);
            IReadOnlyList<ProviderDescriptor> descriptors = window.SessionHost.GetProviderDescriptors();
            var pluginEntries = livePage.PluginManagement.CatalogEntries;
            var registered = SourcesSnapshot.From(descriptors, window.SessionHost.GetView(), window.SessionHost.GetSourceMediaIntegrityPolicies());
            IReadOnlyList<SourceListRow> rows = SourceListRows.Merge(registered, pluginEntries, livePage.IsBooruSourceActive);
            SourceListRow selectedRow = rows.First(row => row.IsActive);
            var selectedSource = CanonicalSourceIdentities(descriptors, pluginEntries).Single(row => row.Id == selectedRow.Id);
            MergedSourcesSmoke.OpenSourceRow(livePage, selectedRow.Id);
            var selectedData = MergedSourcesSmoke.SourceList(livePage).Current;
            string expectedStatus = ExpectedSourceRowStatus(livePage, selectedRow);
            Require(selectedData?.Name == selectedSource.Name && selectedData.Active && selectedData.Status == expectedStatus
                && livePage.FindControl<TextBlock>("SourceIdentity")!.Text == Texts.T("sources.identity", selectedSource.Id, selectedSource.Address),
                "The displayed source lost its name, status or canonical address.");
            Require(selectedSource.Id != "e926" || selectedSource.Address == "https://e926.net/" && selectedRow.Plugin?.PluginId == "meowchan.official.e621",
                "The e926 source lost its own canonical address or bundled plugin association.");
            Dictionary<string, PluginListRow> displayedRows = MergedSourcesSmoke.SourceList(livePage).Matches
                .ToDictionary(row => row.Id, StringComparer.Ordinal);
            foreach (SourceListRow row in rows)
            {
                string expectedRowStatus = ExpectedSourceRowStatus(livePage, row);
                displayedRows.TryGetValue(row.Id, out PluginListRow? displayed);
                Require(displayed != null && displayed.Status == expectedRowStatus && displayed.Active == row.IsActive,
                    $"The productive Sources row '{row.Id}' did not match its expected status or active state: actual='{displayed?.Status}', expected='{expectedRowStatus}'.");
            }
            livePage.FindControl<Button>("SourceRulesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Console.WriteLine("SMOKE productive source rules: selected=" + selectedSource.Id
                + "; actual=" + window.RulesPage.SelectedScopeChoice?.Scope + ".");
            Require(window.SelectedPage == MainWindow.WorkspacePage.Rules
                && window.RulesPage.SelectedScopeChoice?.Scope == MeowChan.Rules.MediaRuleScope.ForSource(selectedSource.Id),
                "The productive Sources page did not open the shared canonical source rule editor.");
            SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Sources);
            await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Sources
                && !window.SessionRowsApplying && livePage.IsEffectivelyVisible);
            if (rows.FirstOrDefault(row => row.IsBooruOnly) is { } booru)
            {
                MergedSourcesSmoke.OpenSourceRow(livePage, booru.Id);
                Require(MergedSourcesSmoke.SourceList(livePage).Current?.Id == booru.Id,
                    "The menu exclusion check did not select the Booru source.");
                ContextMenu booruMenu = await OpenSourceMoreAsync(livePage, native, booru.Id, booru.Plugin);
                try
                {
                    Require(!booruMenu.Items.OfType<MenuItem>().Any(item => CommandBindings.ActionId(item) == "input.focus-url"),
                        "The Booru source offered the Chan add-in-Downloads action.");
                }
                finally { booruMenu.Close(); }
                // Closing the native popup posts focus restoration to the
                // dispatcher. Finish it before reusing the same More button.
                await Program.WaitUntilAsync(() => !booruMenu.IsOpen && livePage.PluginManagement.PluginActionMenu == null
                    && native.OwnerHasInputFocus());
                await Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Background);
            }
            SourceListRow chan = rows.First(row => row.IsActive && !row.IsBooruOnly);
            MergedSourcesSmoke.OpenSourceRow(livePage, chan.Id);
            Require(MergedSourcesSmoke.SourceList(livePage).Current?.Id == chan.Id,
                "The Downloads hand-off check did not select the Chan source.");
            await InvokeDownloadsHandoffAsync(livePage, native, chan.Id, chan.Plugin);
            TextBox downloadsInput = window.FindControl<TextBox>("UrlInput")!;
            await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Downloads && downloadsInput.IsFocused);
            Require(string.IsNullOrEmpty(downloadsInput.Text),
                "The Sources hand-off prefilled the Downloads field; a base URL would not be a valid thread link.");
            const string rejectedUrl = "https://unknown.invalid/g/thread/123";
            downloadsInput.Text = rejectedUrl;
            Button add = window.FindControl<Button>("AddUrlButton")!;
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Button status = DownloadsFeedbackChecks.Status(window);
            await Program.WaitUntilAsync(() => add.IsEffectivelyEnabled && status.IsEffectivelyVisible && status.Focusable);
            Require(!window.AdmissionFlyoutForTests.IsOpen, "The Downloads report opened without a user action.");
            TextBox report = DownloadsFeedbackChecks.Report(await DownloadsFeedbackChecks.OpenReportAsync(window));
            Require(report.Text == Texts.T("admission.unsupported") + " · " + rejectedUrl && downloadsInput.Text == rejectedUrl,
                "The Downloads field did not use the shared admission/reporting path for a link entered after the Sources hand-off: report=\"" + report.Text + "\" input=\"" + downloadsInput.Text + "\".");
            DownloadsFeedbackChecks.Press(report, Key.Escape);
            Require(!window.AdmissionFlyoutForTests.IsOpen && status.IsEffectivelyVisible && status.IsKeyboardFocusWithin,
                "Closing the Downloads report did not return focus to the rejection status.");
            DownloadsFeedbackChecks.Press(status, Key.Escape);
            Require(!status.IsEffectivelyVisible && downloadsInput.IsFocused && downloadsInput.Text == rejectedUrl,
                "Dismissing the rejection status did not return focus to the Downloads URL field with its draft intact.");
            downloadsInput.Text = string.Empty;
        }
        string? editedSource = null, diagnosticsSource = null;
        int handoffs = 0, showAll = 0;
        SourcesPage page = new SourcesPage(_ => false, source => editedSource = source, source => diagnosticsSource = source, () => handoffs++, () => showAll++);
        host.Content = page;
        DesktopThreadEntry thread = SnapshotFixtures.Thread(991, "123", "Source fixture") with
        {
            Snapshot = SnapshotFixtures.Thread(991, "123", "Source fixture").Snapshot with
            {
                LastCheckFailure = new FailureInfo(FailureKind.Http, "Fixture thread unavailable", System.Net.HttpStatusCode.NotFound),
                RequestProgress = new RequestPolicyProgress(RequestPolicyPhase.Cooldown, TimeSpan.FromSeconds(25), 2)
            }
        };
        DesktopSessionView view = new DesktopSessionView([thread], [], [], DesktopSessionState.Ready, null);
        ProviderDescriptor[] providers =
        [
            new ProviderDescriptor("4chan", "4chan", new Uri("https://boards.4chan.org/"),
                ProviderCapabilities.ThreadWatch | ProviderCapabilities.BoardCatalog | ProviderCapabilities.PostCapture
                | ProviderCapabilities.OriginalMedia, Array.AsReadOnly(new[] { "boards.4chan.org", "boards.4channel.org" }), null, true),
            new ProviderDescriptor("thread-only", "Thread-only fixture", new Uri("https://fixture.invalid/"),
                ProviderCapabilities.ThreadWatch, Array.AsReadOnly(new[] { "fixture.invalid" }), "fixture-version", false)
        ];
        try
        {
            foreach (string mode in new[] { "Simple", "Barebones", "Advanced" })
            {
                await PresentationChecks.SwitchModeAsync(window, mode);
                page.ApplyWorkView(WorkViewSetting.Parse(mode), viewChanged: true);
                window.Width = mode == "Barebones" ? 640 : 760;
                window.Height = mode == "Barebones" ? 480 : 560;
                SmokeNavigation.GoTo(window, MainWindow.WorkspacePage.Sources);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                await Program.WaitUntilAsync(() => page.Bounds.Width > 0 && page.Bounds.Width <= 760
                        && page.FindControl<Grid>("SourcesSplit")!.ColumnDefinitions[0].ActualWidth < 1
                        && page.FindControl<Grid>("SourcesSplit")!.ColumnSpacing == 0);
                foreach (string language in new[] { "en", "de" })
                {
                    Texts.SetLanguage(language);
                    page.Refresh(providers, view, true);
                    await CheckSourceListKeyboardAsync(page);
                    var sourceList = MergedSourcesSmoke.SourceList(page);
                    string firstId = sourceList.Matches.First(row => row.Name == "4chan").Id;
                    Require(page.FindControl<Grid>("SourcesListPane")!.IsVisible
                        && !page.FindControl<Border>("SourceDetailsPanel")!.IsVisible, "Narrow Sources did not start in the list.");
                    MergedSourcesSmoke.OpenSourceRow(page, firstId);
                    await Program.WaitUntilAsync(() => page.FindControl<TextBlock>("SourceHeading")!.IsFocused);
                    Require(!page.FindControl<Grid>("SourcesListPane")!.IsVisible, "Narrow activation kept the list visible.");
                    Button back = page.FindControl<Button>("SourceBackButton")!;
                    back.BringIntoView();
                    await Program.WaitUntilAsync(() => back.Content is IconLabel face && IsRendered(face.Icon) && IsRendered(face.Label));
                    RequireIconLabel(back, Texts.T("command.sources.back"));
                    Require(back.Content is IconLabel { Icon: Border { OpacityMask: Avalonia.Media.ImageBrush { Source: not null } } icon }
                        && MenuIcons.KeyOf(icon) == "arrow-left",
                        "The rendered Sources back button lost its back arrow.");
                    await native.ClickButtonAsync(back);
                    await Program.WaitUntilAsync(() => sourceList.IsEffectivelyVisible && sourceList.Realized(firstId)?.IsFocused == true
                        && !page.FindControl<Border>("SourceDetailsPanel")!.IsEffectivelyVisible);
                    MergedSourcesSmoke.OpenSourceRow(page, firstId);
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    Require(window.SelectedPage == MainWindow.WorkspacePage.Sources, "Sources navigation did not retain its page.");
                    Require(!page.FindControl<TextBlock>("SourceWatchSummary")!.IsVisible
                        && page.FindControl<StatFooterRow>("SourceStats")!.Segments.Any(item => item.Id == "threads" && item.ValueText == "1"),
                        "Sources must show active watch counts once in the statistics row.");
                    Require(page.FindControl<TextBlock>("SourceCaptureAvailability")!.Text == Texts.T("sources.captureAvailable"),
                        "Capture support and initialized session availability were not shown.");
                    RequireIconLabel(page.FindControl<Button>("SourceWebsiteButton")!, Texts.T("sources.website"));
                    Require(ToolTip.GetTip(page.FindControl<Button>("SourceWebsiteButton")!)?.ToString()?.Contains("https://boards.4chan.org/") == true,
                        "The website button lost the address as its tooltip.");
                    RequireIconLabel(page.FindControl<Button>("SourceRulesButton")!, Texts.T("sources.rules"));
                    RequireIconLabel(page.FindControl<Button>("SourceDiagnosticsButton")!, Texts.T("sources.diagnostics"));
                    RequireIconLabel(page.FindControl<Button>("SourceOpenWatchButton")!, Texts.T("diagnostics.openWatch"));
                    page.FindControl<ScrollViewer>("SourcesScroll")!.ScrollToHome();
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    Program.CaptureWindow(window, $"smoke-sources-{mode.ToLowerInvariant()}-{language}.png");
                    if (mode == "Simple") await CaptureBothThemesAsync(window, $"smoke-sources-{mode.ToLowerInvariant()}-{language}");
                    page.FindControl<Button>("SourceRulesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(editedSource == "4chan", "Source rules targeted a display label instead of canonical source identity.");
                    page.FindControl<Button>("SourceDiagnosticsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(diagnosticsSource == "4chan", "The Diagnostics button did not pass the canonical source id to Status › Diagnostics.");
                    int handoffsBefore = handoffs;
                    await InvokeDownloadsHandoffAsync(page, native, firstId);
                    Require(handoffs == handoffsBefore + 1, "The Chan menu action did not hand over to Downloads exactly once.");
                    page.Refresh(providers, view, true);
                    ListBox watches = page.FindControl<ListBox>("SourceWatchesList")!;
                    watches.BringIntoView();
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    SourceWatchRow watchRow = watches.ItemsSource!.Cast<SourceWatchRow>().Single();
                    watches.SelectedItem = watchRow;
                    // One watch is two lines: its title, then the status with the current request pause. No grid, no second copy.
                    await Program.WaitUntilAsync(() => watches.ContainerFromItem(watchRow) is ListBoxItem { IsEffectivelyVisible: true } item
                        && item.GetVisualDescendants().OfType<TextBlock>().Select(line => line.Text)
                            .SequenceEqual(new[] { watchRow.Resource, watchRow.Status }));
                    TextBlock[] lines = watches.GetVisualDescendants().OfType<TextBlock>().ToArray();
                    string?[] watchLines = lines.Select(text => text.Text).ToArray();
                    Require(watchLines.Length == 2 && watchLines[0] == thread.Snapshot.Title && watchLines[0] == watchRow.Resource
                        && watchLines[1] == watchRow.Status && watchLines[1]!.Contains("25"),
                        $"Expected the watch title and cooldown, got {string.Join(" / ", watchLines)}.");
                    Require(watchRow.Address == thread.Snapshot.Url && ToolTip.GetTip(lines[0])?.ToString() == watchRow.Address,
                        $"The address was lost: row={watchRow.Address}, tip={ToolTip.GetTip(lines[0])}.");
                    // The merged Plugins page also owns tables. Only one watch list may
                    // present these rows and the overview must be hidden in detail mode.
                    Border details = page.FindControl<Border>("SourceDetailsPanel")!;
                    Border overview = page.FindControl<Border>("SourceOverviewPanel")!;
                    Require(details.IsEffectivelyVisible && !overview.IsVisible
                        && details.GetVisualDescendants().OfType<ListBox>().Single(box => box.ItemsSource is IEnumerable<SourceWatchRow>) == watches
                        && !page.GetVisualDescendants().OfType<DataGrid>().Any(grid => grid.ItemsSource is IEnumerable<SourceWatchRow>)
                        && !details.GetVisualDescendants().OfType<DataGrid>().Any(grid => grid.IsEffectivelyVisible),
                        $"Unexpected watch table or duplicate preview: details={details.IsEffectivelyVisible}, overview={overview.IsVisible}.");
                    Require(!page.FindControl<Button>("SourceAllWatchesButton")!.IsVisible,
                        "A single watch offered a \"show all\" link although nothing is beyond the preview.");
                    page.FindControl<Button>("SourceOpenWatchButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(!string.IsNullOrWhiteSpace(page.FindControl<TextBlock>("SourcesActionError")!.Text), "Stale watch action was silently accepted.");
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    Button openWatch = page.FindControl<Button>("SourceOpenWatchButton")!;
                    openWatch.BringIntoView();
                    await Program.WaitUntilAsync(() => Fits(window, openWatch));
                    Program.CaptureWindow(window, $"smoke-sources-details-{mode.ToLowerInvariant()}-{language}.png");
                    if (mode == "Simple") await CaptureBothThemesAsync(window, $"smoke-sources-details-{mode.ToLowerInvariant()}-{language}");
                    page.Refresh(providers, view with { Threads = [] }, true);
                    Require(!page.FindControl<Button>("SourceOpenWatchButton")!.IsEnabled, "Removed watch left navigation enabled.");
                }
            }
            Require(handoffs == 6, "Opening or refreshing Sources handed over to Downloads without choosing its menu action.");
            await CheckNavigationAsync(window, wide: false);
            // Native Windows desktops can be narrower than the requested 1280 DIP.
            // Exercise wide navigation only where the actual working area permits it.
            Avalonia.Platform.Screen screen = window.Screens.ScreenFromWindow(window)
                ?? throw new InvalidOperationException("Sources navigation has no screen.");
            double frameWidth = Math.Max(0, (window.FrameSize?.Width ?? window.ClientSize.Width) - window.ClientSize.Width);
            double targetWidth = Math.Min(1280, Math.Floor(screen.WorkingArea.Width / window.RenderScaling - frameWidth));
            window.Width = targetWidth;
            await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - targetWidth) <= 1);
            await Program.WaitUntilAsync(() => page.Bounds.Width >= 760
                && page.FindControl<Grid>("SourcesSplit")!.ColumnDefinitions.Count == 2);
            var currentList = MergedSourcesSmoke.SourceList(page);
            const string selectedSource = "thread-only";
            MergedSourcesSmoke.OpenSourceRow(page, selectedSource);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            currentList.FocusId(selectedSource);
            page.Refresh(providers, view, true);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(currentList.Realized(selectedSource)?.IsFocused == true, "A passive Sources refresh replaced the focused source control.");
            Require(page.FindControl<TextBlock>("SourceHeading")!.Text == "Thread-only fixture"
                && page.FindControl<TextBlock>("SourceCaptureAvailability")!.Text == Texts.T("sources.captureUnavailable")
                && page.FindControl<TextBlock>("SourceVersion")!.Text!.Contains("fixture-version"),
                "Thread-only provider selection or optional descriptor details were lost after refresh.");
            await CaptureWideAsync(window, page, providers, view, targetWidth);
            if (page.Bounds.Width >= 886)
            {
                page.SelectSource(selectedSource);
                await Program.WaitUntilAsync(() => page.FindControl<TextBlock>("SourceHeading")!.IsFocused);
                window.Width = 760;
                await Program.WaitUntilAsync(() => page.FindControl<Border>("SourceDetailsPanel")!.IsEffectivelyVisible && !currentList.IsEffectivelyVisible,
                    () => DescribeResponsiveFocus(page));
                page.FindControl<Button>("SourceBackButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Program.WaitUntilAsync(() => currentList.Realized(selectedSource)?.IsFocused == true);
                window.Width = targetWidth;
                await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - targetWidth) <= 1);
            }
            await CheckNavigationAsync(window, wide: targetWidth >= 1120);
            await CheckWatchPreviewAsync(page, providers, view, () => showAll);
            await CheckBadgesAsync(window, page, view, targetWidth);
            page.Refresh([], view, true);
            Require(page.FindControl<TextBlock>("SourcesEmpty")!.IsVisible && !page.FindControl<Border>("SourceDetailsPanel")!.IsVisible,
                "Empty provider registry did not show its genuine empty state.");
        }
        finally
        {
            page.EndLifetime(); host.Content = previous;
            Texts.SetLanguage(initial.Language);
            await PresentationChecks.SwitchModeAsync(window, initial.WorkspaceMode);
            window.Width = width; window.Height = height;
            window.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Console.WriteLine("SMOKE sources: passive capabilities, current cooldowns, exact watch actions, the Downloads hand-off and compact EN/DE views passed.");
    }

    private static async Task<ContextMenu> OpenSourceMoreAsync(SourcesPage page, MediaNativeInput native,
        string sourceId, PluginCatalogEntry? plugin)
    {
        Button more = page.FindControl<Button>(plugin != null ? "SourcePluginMore" : "SourcesMoreButton")!;
        string? pluginKey = plugin == null ? null : page.PluginManagement.RepresentativeOrSelf(plugin).Key;
        var sourceList = MergedSourcesSmoke.SourceList(page);
        Window window = (Window)TopLevel.GetTopLevel(page)!;
        await Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Background);
        more.BringIntoView();
        await Program.WaitUntilAsync(() => sourceList.Current?.Id == sourceId && IsRendered(more)
            && more.IsArrangeValid && more.IsEffectivelyEnabled && Fits(window, more) && MediaInteractionSmokeHelpers.IsPointerTargetReady(more),
            () => $"The selected source {sourceList.Current?.Id} did not offer {more.Name} for {sourceId}; bounds={more.Bounds}.");
        Require(!page.FindControl<Button>("SourceAddToDownloadsButton")!.IsEffectivelyVisible,
            "The add-in-Downloads action was also shown outside the source menu.");
        ContextMenu? opened = null;
        using IDisposable observe = MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((menu, args) =>
        {
            if (ReferenceEquals(args.Source, menu)
                && (ReferenceEquals(menu.PlacementTarget, more) || menu.GetLogicalAncestors().Contains(more)))
                opened = menu;
        });
        List<string> buttonState = [];
        void RecordButtonState(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == Button.IsPressedProperty || args.Property == InputElement.IsFocusedProperty)
                buttonState.Add($"{args.Property.Name}={args.NewValue}");
        }
        more.PropertyChanged += RecordButtonState;
        try { await native.ClickButtonAsync(more); }
        finally
        {
            more.PropertyChanged -= RecordButtonState;
            Console.WriteLine($"SMOKE sources gesture {more.Name}: {string.Join(", ", buttonState)}");
        }
        await Program.WaitUntilAsync(() => opened?.IsOpen == true && sourceList.Current?.Id == sourceId
            && (pluginKey == null || ReferenceEquals(page.PluginManagement.PluginActionMenu, opened)
                && page.PluginManagement.PluginActionMenuTargetKey == pluginKey),
            () => $"{more.Name} did not open the menu for {sourceId}/{pluginKey}; actual plugin={page.PluginManagement.PluginActionMenuTargetKey}.");
        Console.WriteLine($"SMOKE sources menu: button={more.Name}; source={sourceId}; plugin={page.PluginManagement.PluginActionMenuTargetKey}; open=True.");
        return opened!;
    }

    private static async Task InvokeDownloadsHandoffAsync(SourcesPage page, MediaNativeInput native,
        string sourceId, PluginCatalogEntry? plugin = null)
    {
        ContextMenu menu = await OpenSourceMoreAsync(page, native, sourceId, plugin);
        try
        {
            MenuItem action = menu.Items.OfType<MenuItem>().Single(item => CommandBindings.ActionId(item) == "input.focus-url");
            string? label = action.Header is TextBlock text ? text.Text : action.Header as string;
            Require(action.IsEffectivelyEnabled && action.Icon is Control && label == Texts.T("sources.addInDownloads")
                && AutomationProperties.GetName(action) == label,
                "The Chan menu action lost its icon, localized label, accessible name or availability.");
            await Program.WaitUntilAsync(() => menu.IsOpen && action.IsAttachedToVisualTree() && action.IsArrangeValid
                && TopLevel.GetTopLevel(action) is { IsVisible: true },
                () => $"Downloads action did not attach for {sourceId}. Menu open={menu.IsOpen}.");
            action.BringIntoView();
            await Program.WaitUntilAsync(() => menu.IsOpen && MergedSourcesSmoke.SourceList(page).Current?.Id == sourceId
                && MediaInteractionSmokeHelpers.IsPointerTargetReady(action),
                () => $"Downloads action was not reachable for {sourceId}. Menu open={menu.IsOpen}.");
            await native.ClickAsync(action);
            await Program.WaitUntilAsync(() => !menu.IsOpen, () => "The Chan menu stayed open after the Downloads action.");
        }
        finally { menu.Close(); }
    }

    private static IEnumerable<(string Id, string Name, string Address)> CanonicalSourceIdentities(
        IReadOnlyList<ProviderDescriptor> providers, IReadOnlyList<PluginCatalogEntry> pluginEntries)
    {
        // Resolve build precedence before reading IDs and URLs from the original descriptors.
        var selectedBuilds = pluginEntries.Where(entry => entry.Description != null)
            .GroupBy(entry => entry.PluginId ?? entry.Key, StringComparer.Ordinal)
            .Select(group => group.OrderBy(entry => entry.CandidateId != null && entry.CandidateId == entry.Activation?.SelectedCandidateId ? 0
                    : entry.CandidateId != null && entry.CandidateId == entry.Activation?.Active?.CandidateId ? 1 : 2)
                .ThenBy(entry => entry.Key, StringComparer.Ordinal).First());
        var providerIds = providers.Select(provider => provider.SourceId).ToHashSet(StringComparer.Ordinal);
        var pluginSources = selectedBuilds
            .SelectMany(entry => entry.Description!.Sources.Select(source => (Entry: entry, Source: source)))
            .Where(item => !providerIds.Contains(item.Source.SourceId))
            .GroupBy(item => item.Source.SourceId, StringComparer.Ordinal)
            .Select(group => group.OrderBy(item => item.Entry.PluginId, StringComparer.Ordinal)
                .ThenBy(item => item.Entry.Key, StringComparer.Ordinal).First().Source);

        return providers.Select(provider => (provider.SourceId, provider.DisplayName, provider.BaseUri.AbsoluteUri))
            .Concat(pluginSources.Select(source => (source.SourceId, source.Name, source.BaseUri.AbsoluteUri)));
    }

    private static async Task CheckMergedCommandRoutesAsync(MainWindow window, SourcesPage page)
    {
        var original = window.SessionHost.Config.ShortcutBindings;
        Button origin = window.FindControl<Button>("DownloadsNavigationButton")!;
        try
        {
            // Disposable routing snapshot only: no preference save or hidden Plugins button.
            ShortcutService.Publish(original.Set("navigation.plugins", new[] { ShortcutGesture.Parse("Ctrl+Shift+F11") }));
            origin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            origin.Focus();
            var compatibility = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = origin,
                Key = Key.F11, KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift };
            origin.RaiseEvent(compatibility);
            await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Sources
                && page.PluginManagement.Filter == SourcesPluginsFilter.AllPlugins);
            Require(compatibility.Handled && ReferenceEquals(window.FindControl<ContentControl>("SourcesPageHost")!.Content, page),
                "The saved navigation.plugins shortcut did not reach All plugins in the real merged host.");
            Require(MainPageOrder.Digit("navigation.status") == FooterNavigationChecks.ExpectedDigit(window, "navigation.status") && MainPageOrder.Digit("navigation.plugins") == null,
                "Removing Plugins displaced Status+7 or gave the compatibility route a digit slot.");
            // Default main-page digits come only from MainPageOrder, not from the page's ordinal position.
            ShortcutPlatform platform = OperatingSystem.IsMacOS() ? ShortcutPlatform.MacOS
                : OperatingSystem.IsWindows() ? ShortcutPlatform.Windows : ShortcutPlatform.Linux;
            KeyGesture sourceGesture = ShortcutGesture.Parse(MainPageOrder.DefaultShortcut("navigation.sources")).Resolve(platform);
            origin.Focus();
            var source = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = origin,
                Key = sourceGesture.Key, KeyModifiers = sourceGesture.KeyModifiers };
            origin.RaiseEvent(source);
            await Program.WaitUntilAsync(() => window.SelectedPage == MainWindow.WorkspacePage.Sources
                && page.PluginManagement.Filter == SourcesPluginsFilter.Sources);
            Require(source.Handled && window.FindControl<ContentControl>("PluginsPageHost") == null,
                "The normal Sources command did not restore the Sources dropdown in the merged workspace.");
        }
        finally { ShortcutService.Publish(original); }
    }

    private static string DescribeResponsiveFocus(SourcesPage page)
    {
        Button back = page.FindControl<Button>("SourceBackButton")!;
        Control? focused = TopLevel.GetTopLevel(page)?.FocusManager?.GetFocusedElement() as Control;
        Grid split = page.FindControl<Grid>("SourcesSplit")!;
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            page = page.Bounds.ToString(),
            pageVisible = page.IsEffectivelyVisible,
            listVisible = page.FindControl<Grid>("SourcesListPane")!.IsVisible,
            detailsVisible = page.FindControl<Border>("SourceDetailsPanel")!.IsVisible,
            backVisible = back.IsVisible,
            backEffectivelyVisible = back.IsEffectivelyVisible,
            backEnabled = back.IsEffectivelyEnabled,
            backFocused = back.IsFocused,
            backKeyboardFocusWithin = back.IsKeyboardFocusWithin,
            backBounds = back.Bounds.ToString(),
            focused = focused == null ? null : (focused.Name ?? focused.GetType().Name),
            focusedType = focused?.GetType().FullName,
            selectedFocused = MergedSourcesSmoke.SourceList(page).GetRealizedContainers().OfType<ListBoxItem>().Any(item => item.IsSelected && item.IsFocused),
            firstColumn = split.ColumnDefinitions[0].ActualWidth,
            spacing = split.ColumnSpacing
        });
    }

    private static async Task CheckSourceListKeyboardAsync(SourcesPage page)
    {
        PluginSelectionList list = MergedSourcesSmoke.SourceList(page);
        Require(list.Matches.Count == 2, "The source keyboard fixture requires both actual source rows.");
        if (page.FindControl<Border>("SourceDetailsPanel")!.IsVisible && page.FindControl<Button>("SourceBackButton")!.IsVisible)
            page.FindControl<Button>("SourceBackButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach ((Key key, int index) in new[] { (Key.Home, 0), (Key.Down, 1), (Key.Up, 0), (Key.End, list.ItemCount - 1), (Key.Home, 0) })
        {
            list.Focus();
            var input = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = list, Key = key };
            list.RaiseEvent(input);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(input.Handled && list.SelectedIndex == index && list.ContainerFromIndex(index) is ListBoxItem row && row.IsFocused
                && page.FindControl<Grid>("SourcesListPane")!.IsEffectivelyVisible,
                "Source list keyboard navigation lost row selection/focus or opened narrow details for " + key);
        }
    }

    // Light and dark captures of the same state; the page itself has no theme-specific logic, so this is evidence only.
    private static async Task CaptureBothThemesAsync(MainWindow window, string name)
    {
        ThemeVariant? original = Application.Current!.RequestedThemeVariant;
        try
        {
            foreach ((ThemeVariant variant, string suffix) in new[] { (ThemeVariant.Dark, "dark"), (ThemeVariant.Light, "light") })
            {
                Application.Current.RequestedThemeVariant = variant;
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                await Program.WaitUntilAsync(() => window.ActualThemeVariant == variant);
                Program.CaptureWindow(window, $"{name}-{suffix}.png");
            }
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = original;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
    }

    // The wide two-pane layout (1440 x 920 where the screen allows it) in both themes and both languages, then the former size again.
    private static async Task CaptureWideAsync(MainWindow window, SourcesPage page, ProviderDescriptor[] providers,
        DesktopSessionView view, double restoreWidth)
    {
        double restoreHeight = window.Height;
        string language = Texts.Language;
        Exception? failureBeforeCleanup = null;
        try
        {
            window.Width = 1440; window.Height = 920;
            await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - 1440) <= 1 && Math.Abs(window.Bounds.Height - 920) <= 1);
            foreach (string wideLanguage in new[] { "en", "de" })
            {
                Texts.SetLanguage(wideLanguage);
                page.Refresh(providers, view, true);
                MergedSourcesSmoke.OpenSourceRow(page, providers[0].SourceId);
                page.FindControl<ScrollViewer>("SourcesScroll")!.ScrollToHome();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                await CaptureBothThemesAsync(window, $"smoke-sources-wide-{wideLanguage}");
            }
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                Texts.SetLanguage(language);
                window.Width = restoreWidth; window.Height = restoreHeight;
                await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - restoreWidth) <= 1);
                page.Refresh(providers, view, true);
                page.SelectSource("thread-only");
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in SourcesChecks: " + exception));
        }
    }
    // Maturity order, chips only for deviations, the selection bar instead of a text marker, the complete meta line and the
    // Beta/Experimental notes; at 1440 x 920 in both themes and both languages.
    private static async Task CheckBadgesAsync(MainWindow window, SourcesPage page, DesktopSessionView view, double restoreWidth)
    {
        static ProviderDescriptor Provider(string id, string name) => new(id, name, new Uri("https://" + id + ".invalid/"),
            ProviderCapabilities.ThreadWatch | ProviderCapabilities.BoardCatalog, [id + ".invalid"], "fixture", true);
        static SourceMediaIntegrityPolicyView Policy(string id, string name, SourceWordingMaintenance maintenance,
            SourceWordingMaturity maturity, bool active) => new(new("profile", "owner." + id, id, false, 1), false, active,
            SourceMaturity.Unspecified, new SourceWordingClassification(id, name, maintenance, maturity));
        ProviderDescriptor[] providers =
        [
            Provider("zeta", "Zeta stable"), Provider("alpha", "Alpha experimental"), Provider("beta", "Beta preview"),
            Provider("mid", "Mid plain"), Provider("third", "Third stable")
        ];
        SourceMediaIntegrityPolicyView[] policies =
        [
            Policy("zeta", "Zeta stable", SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Stable, true),
            Policy("alpha", "Alpha experimental", SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Experimental, true),
            Policy("mid", "Mid plain", SourceWordingMaintenance.Unknown, SourceWordingMaturity.Unclassified, false),
            Policy("third", "Third stable", SourceWordingMaintenance.ThirdParty, SourceWordingMaturity.Stable, true),
            Policy("beta", "Beta preview", SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Beta, true)
        ];
        Func<IReadOnlyList<SourceMediaIntegrityPolicyView>>? original = page.GetSourceMediaIntegrityPolicies;
        string language = Texts.Language;
        double restoreHeight = window.Height;
        PluginSelectionList cards = MergedSourcesSmoke.SourceList(page);
        Exception? failureBeforeCleanup = null;
        try
        {
            page.GetSourceMediaIntegrityPolicies = () => policies;
            window.Width = 1440; window.Height = 920;
            await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - 1440) <= 1 && Math.Abs(window.Bounds.Height - 920) <= 1);
            foreach (string badgeLanguage in new[] { "en", "de" })
            {
                Texts.SetLanguage(badgeLanguage);
                page.Refresh(providers, view, true);
                var ordered = cards.Matches.ToArray();
                Require(ordered.Select(row => row.Name).SequenceEqual(["Alpha experimental", "Beta preview", "Mid plain", "Third stable", "Zeta stable"]),
                    "The Chans group was not ordered by label.");
                Require(!ordered[0].Warning && ordered[0].Active && ordered[0].Status == ExpectedMaturityRowStatus(SourceWordingMaturity.Experimental)
                    && !ordered[1].Warning && ordered[1].Active && ordered[1].Status == ExpectedMaturityRowStatus(SourceWordingMaturity.Beta)
                    && !ordered[2].Warning && ordered[2].Status == string.Empty && !ordered[2].Active
                    && !ordered[3].Warning && ordered[3].Active && ordered[3].Status == string.Empty
                    && !ordered[4].Warning && ordered[4].Active && ordered[4].Status == string.Empty,
                    "Experimental, Beta, Stable or inactive source rows did not match their displayed status.");
                MergedSourcesSmoke.OpenSourceRow(page, "zeta");
                Require(page.FindControl<TextBlock>("SourceMeta")!.Text == SourceWording.DescribeMeta(SourceWording.Badges(policies[0].Classification, true, false))
                    && !page.FindControl<TextBlock>("SourceExperimental")!.IsVisible, "The stable source detail lost its classification.");
                MergedSourcesSmoke.OpenSourceRow(page, "beta");
                string expectedBetaMeta = Texts.T("sources.metaLine",
                    Texts.T("sources.badge.type.plugin"),
                    Texts.T("sources.badge.maintenance.meowchan"),
                    Texts.T("sources.maturity.beta"),
                    Texts.T("sources.badge.status.active"));
                Require(cards.Current?.Id == "beta"
                    && page.FindControl<TextBlock>("SourceMeta")!.Text == expectedBetaMeta
                    && page.FindControl<TextBlock>("SourceExperimental")!.IsVisible
                    && page.FindControl<TextBlock>("SourceExperimental")!.Text == Texts.T("sources.betaNote"),
                    "The beta source lost selection, classification or its explanatory detail.");
                MergedSourcesSmoke.OpenSourceRow(page, "alpha");
                page.FindControl<ScrollViewer>("SourcesScroll")!.ScrollToHome();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Require(cards.Current?.Id == "alpha" && page.FindControl<TextBlock>("SourceExperimental")!.IsVisible
                    && page.FindControl<TextBlock>("SourceExperimental")!.Text == Texts.T("sources.experimentalNote"),
                    "The experimental source lost selection or its explanatory detail.");
                await CaptureBothThemesAsync(window, $"smoke-sources-badges-{badgeLanguage}");
                page.Refresh(providers, view, true);
                Require(cards.Matches.SequenceEqual(ordered) && cards.Current?.Id == "alpha", "Passive refresh changed the rows or selection.");
                policies[2] = Policy("mid", "Mid plain", SourceWordingMaintenance.MeowChan, SourceWordingMaturity.Stable, true);
                page.Refresh(providers, view, true);
                Require(cards.Matches[2].Id == "mid" && cards.Matches[2].Active && cards.Matches[2].Status == string.Empty,
                    "A source state update moved the row or kept a stale status.");
                policies[2] = Policy("mid", "Mid plain", SourceWordingMaintenance.Unknown, SourceWordingMaturity.Unclassified, false);
            }
            // Verify localized Beta/Experimental/control row statuses in a bundled pack whose Beta word differs from English ("Bêta").
            Texts.SetLanguage("fr");
            page.Refresh(providers, view, true);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            string expectedFrenchBeta = ExpectedMaturityRowStatus(SourceWordingMaturity.Beta);
            string expectedFrenchExperimental = ExpectedMaturityRowStatus(SourceWordingMaturity.Experimental);
            Require(expectedFrenchBeta != "Beta" && expectedFrenchBeta != "sources.maturity.beta",
                $"French localization for sources.maturity.beta did not resolve to a localized label: '{expectedFrenchBeta}'.");
            var frenchRows = cards.Matches.ToArray();
            Require(frenchRows.Length == 5
                && frenchRows[0].Id == "alpha" && frenchRows[0].Status == expectedFrenchExperimental
                && frenchRows[1].Id == "beta" && frenchRows[1].Status == expectedFrenchBeta
                && frenchRows[2].Id == "mid" && frenchRows[2].Status == string.Empty
                && frenchRows[3].Id == "third" && frenchRows[3].Status == string.Empty
                && frenchRows[4].Id == "zeta" && frenchRows[4].Status == string.Empty,
                "Localized Beta, Experimental or control source rows did not match their expected status labels.");
            MergedSourcesSmoke.OpenSourceRow(page, "beta");
            Require(cards.Current?.Id == "beta"
                && page.FindControl<TextBlock>("SourceExperimental")!.IsVisible
                && page.FindControl<TextBlock>("SourceExperimental")!.Text == Texts.T("sources.betaNote"),
                "The French Beta source did not display its localized explanatory detail.");
            // Capture just above the shared Sources/Plugins breakpoint with two panes and the narrowest list column.
            double width = PluginsPage.NarrowPaneWidth + 6;
            window.Width += width - page.Bounds.Width;
            await Program.WaitUntilAsync(() => Math.Abs(page.Bounds.Width - width) <= 1.5);
            foreach (string narrowLanguage in new[] { "en", "de" })
            {
                Texts.SetLanguage(narrowLanguage);
                page.Refresh(providers, view, true);
                page.SelectSource("alpha");
                page.FindControl<ScrollViewer>("SourcesScroll")!.ScrollToHome();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Require(page.FindControl<Border>("SourceDetailsPanel")!.IsEffectivelyVisible && page.FindControl<Grid>("SourcesListPane")!.IsEffectivelyVisible,
                    $"At {width} DIP the Sources page was not in its two-pane layout.");
                await CaptureBothThemesAsync(window, $"smoke-sources-two-pane-{narrowLanguage}");
            }
        }
        catch (Exception thrown) { failureBeforeCleanup = thrown; throw; }
        finally
        {
            await SmokeCleanup.RunAsync(failureBeforeCleanup, async () =>
            {
                page.GetSourceMediaIntegrityPolicies = original;
                Texts.SetLanguage(language);
                window.Width = restoreWidth; window.Height = restoreHeight;
                await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - restoreWidth) <= 1);
            }, exception => Console.Error.WriteLine("SMOKE cleanup failed in SourcesChecks: " + exception));
        }
    }
    // The preview length is the "Sources page: watch rows per source" setting: three rows minimum, the rest one link away under Downloads.
    private static async Task CheckWatchPreviewAsync(SourcesPage page, ProviderDescriptor[] providers, DesktopSessionView view, Func<int> showAllClicks)
    {
        DesktopThreadEntry[] threads = Enumerable.Range(0, 5)
            .Select(index => SnapshotFixtures.Thread(1100 + index, (200 + index).ToString(), "Preview fixture " + index)).ToArray();
        DesktopSessionView many = view with { Threads = threads };
        Func<int>? original = page.GetWatchPreviewRows;
        ListBox list = page.FindControl<ListBox>("SourceWatchesList")!;
        Button all = page.FindControl<Button>("SourceAllWatchesButton")!;
        try
        {
            page.SelectSource("4chan");
            foreach ((int setting, int shown, bool link) in new[] { (3, 3, true), (4, 4, true), (5, 5, false), (200, 5, false), (1, 3, true) })
            {
                page.GetWatchPreviewRows = () => setting;
                page.Refresh(providers, many, true);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Require(list.ItemsSource!.Cast<SourceWatchRow>().Count() == shown && all.IsVisible == link,
                    $"Watch preview setting {setting} showed {list.ItemsSource!.Cast<SourceWatchRow>().Count()} rows (expected {shown}, link {link}).");
                if (link) RequireIconLabel(all, Texts.T("sources.showAll", 5));
            }
            page.GetWatchPreviewRows = () => 3;
            page.Refresh(providers, many, true);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            int before = showAllClicks();
            all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(showAllClicks() == before + 1, "The show-all link did not hand over to Downloads exactly once.");
        }
        finally
        {
            page.GetWatchPreviewRows = original;
            page.Refresh(providers, view, true);
        }
    }
    private static async Task CheckNavigationAsync(MainWindow window, bool wide)
    {
        Button sources = window.FindControl<Button>("SourcesNavigationButton")!;
        Button tools = window.FindControl<Button>("ToolsNavigationButton")!;
        Require(window.SessionHost.Config.WorkspaceMode == "Advanced" && window.Bounds.Width > 0
            && (window.Bounds.Width >= 1120) == wide,
            $"Sources navigation did not reach the requested Advanced geometry: wide={wide}; mode={window.SessionHost.Config.WorkspaceMode}; width={window.Bounds.Width}.");
        window.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(window.SelectedPage == MainWindow.WorkspacePage.Downloads, "Sources navigation fixture did not leave the Sources page.");
        // Label measurement decides which optional destinations fit. The same
        // destination must have exactly one footer route at either width.
        MenuFlyout flyout = tools.Flyout as MenuFlyout
            ?? throw new InvalidOperationException("Tools has no productive menu.");
        MenuItem item = flyout.Items.OfType<MenuItem>().Single(item => item.Tag as string == "nav.sources");
        Require(item.IsVisible == !sources.IsVisible, "Sources is duplicated or absent between the footer and Tools.");
        bool direct = sources.IsVisible;
        if (direct)
        {
            Require(Fits(window, sources) && sources.IsEffectivelyEnabled, "Wide Sources navigation is outside the usable window.");
            sources.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        else
        {
            Require(Fits(window, tools) && tools.IsEffectivelyEnabled, "Tools navigation is outside the usable window or disabled.");
            flyout.ShowAt(tools);
            await Program.WaitUntilAsync(() => flyout.IsOpen && item.IsEffectivelyVisible && item.Bounds.Width > 0);
            Require(item.IsEffectivelyEnabled, "Compact Sources menu action is disabled.");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Program.WaitUntilAsync(() => !flyout.IsOpen);
        }
        Require(window.SelectedPage == MainWindow.WorkspacePage.Sources && sources.Classes.Contains("selected")
            && tools.Classes.Contains("selected") == !direct,
            "The available Advanced navigation did not open and select the productive Sources page.");
        Console.WriteLine($"SMOKE sources navigation: {(direct ? "direct button" : "Tools menu")}; actual-width={window.Bounds.Width}; working-area={window.Screens.ScreenFromWindow(window)?.WorkingArea}.");
    }
    private static void RequireIconLabel(Button button, string expected)
    {
        Require(button.Content is IconLabel face && MenuIcons.KeyOf(face.Icon) is { Length: > 0 }
            && face.Text == expected && AutomationProperties.GetName(button) == expected,
            $"{button.Name} lost its icon or translated action label.");
    }

    private static bool IsRendered(Control control) => control.IsAttachedToVisualTree() && control.IsEffectivelyVisible
        && control.Bounds.Width > 0 && control.Bounds.Height > 0;

    private static bool Fits(Window window, Control control)
    {
        Point? point = control.TranslatePoint(new Point(0, 0), window);
        return control.IsEffectivelyVisible && control.Bounds.Width > 0 && point.HasValue && point.Value.X >= 0 && point.Value.Y >= 0
            && point.Value.X + control.Bounds.Width <= window.Bounds.Width + 1 && point.Value.Y + control.Bounds.Height <= window.Bounds.Height + 1;
    }
    private static string ExpectedSourceRowStatus(SourcesPage page, SourceListRow row)
    {
        if (row.Plugin is { } plugin
            && page.PluginManagement.SourcePluginRowStatus(plugin, out _, out _, out _, out _) is { } pluginStatus)
            return pluginStatus;
        if (row.Ambiguous)
            return Texts.T("plugins.problem");
        return ExpectedMaturityRowStatus(row.Classification?.Maturity);
    }

    private static string ExpectedMaturityRowStatus(SourceWordingMaturity? maturity) => maturity switch
    {
        SourceWordingMaturity.Experimental => Texts.T("sources.maturity.experimental"),
        SourceWordingMaturity.Beta => Texts.T("sources.maturity.beta"),
        _ => string.Empty
    };

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
