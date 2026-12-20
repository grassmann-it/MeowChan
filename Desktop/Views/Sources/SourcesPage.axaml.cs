using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginSdk;
using Ursa.Controls;

namespace MeowChan;

public partial class SourcesPage : UserControl
{
    private readonly Func<DiagnosticTarget, bool>? _openWatch;
    private readonly Action<string>? _editRules;
    private readonly Action<string>? _openDiagnostics;
    private readonly Action? _addToDownloads;
    private readonly Action? _openDownloads;
    private IReadOnlyList<SourceListRow> _rows = Array.Empty<SourceListRow>();
    private sealed record SourceMediaIntegritySaveError(string PluginOwnerId, string SourceId, string Message);
    private SourceMediaIntegritySaveError? _sourceMediaIntegritySaveError;
    private PluginSelectionList SourceList => this.FindControl<PluginSelectionList>("SourceCards")!;
    private string? _selectedId;
    private bool _available;
    private bool _rulesReadable;
    private bool _pluginsReady = true;
    private bool _chanSourcesUnreadable;
    private bool _earlySourcesStateActive;
    private bool _busy;
    private bool _ended;
    private bool _showDetails;
    private bool _narrow;
    private readonly double _wideColumnSpacing;
    internal static readonly SplitSpec ListSplitSpec = new("sources.split.left", Default: PluginsPage.ListPaneWidth, Minimum: 240, Maximum: 640);
    private readonly SplitMemory _listSplit = new(ListSplitSpec);
    private readonly IDisposable _pageKeyContext;
    internal Func<IReadOnlyList<SourceMediaIntegrityPolicyView>>? GetSourceMediaIntegrityPolicies { get; set; }
    internal Func<string, string, bool, long, Task>? SetSourceMediaIntegrityPermission { get; set; }
    /// <summary>A family site's own switch (owner, source → on/off, null without one) and its setter.</summary>
    internal Func<string, string, bool?>? GetSourceSiteEnabled { get; set; }
    internal Func<string, string, bool>? IsBooruSourceActive { get; set; }
    internal Action<string>? OpenBooruWatchers { get; set; }
    internal Func<string, int?>? GetBooruWatcherCount { get; set; }
    internal Func<bool>? CanOpenBooruWatchers { get; set; }
    internal Func<string, bool, Task<bool>>? SetSourceSiteEnabled { get; set; }
    /// <summary>The "Sources page: watch rows per source" setting; read on every render so a saved change shows on the next visit.</summary>
    internal Func<int>? GetWatchPreviewRows { get; set; }
    /// <summary>External browser handoff seam (tests); defaults to <see cref="ExternalLauncher.OpenAsync"/>.</summary>
    internal Func<string, Task>? OpenExternalAddress { get; set; }
    private Action? _openMediaFolders;
    /// <summary>Opens Settings at the media folders group; set by the shell. While it is null the link in the overview stays hidden.</summary>
    internal Action? OpenMediaFolders
    {
        get => _openMediaFolders;
        set { _openMediaFolders = value; this.FindControl<Button>("SourcesMediaFoldersLink")!.IsVisible = value != null; }
    }
    private void OnMediaFoldersLinkClick(object? sender, RoutedEventArgs e) => _openMediaFolders?.Invoke();
    internal bool IsBusy => _busy || SourcePluginManagement.IsBusy;
    internal event EventHandler? BusyChanged;

    public SourcesPage()
    {
        // Every key of the page runs in the "sources" context (S3 P2-4), the plugin management inside it in "plugins" (its own host, nearer the key): a
        // default that a saved binding took away only elsewhere (a partial yield) stays active here (EffectiveShortcutBindings.EnterKeyContext).
        _pageKeyContext = MeowChan.Desktop.Controls.KeyContextHost.Install(this, _ => "sources");
        InitializeComponent(); InitializeContextMenus(); InitializeMergedSources(); InstallWatchEnter();
        this.FindControl<ListBox>("SourceWatchesList")!.ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is SourceWatchRow watch)
                AutomationProperties.SetName(e.Container, watch.Resource + " · " + watch.Status);
        };
        WorkViewMoreSurface.PrepareKeyboardToggle(SourcesMoreButton);
        _wideColumnSpacing = this.FindControl<Grid>("SourcesSplit")!.ColumnSpacing;
        InitializeSplit();
        LocalizeSplitGrip();
        AddHandler(GotFocusEvent, (_, _) =>
        {
            if (!_applyingSourceFocus) ++_focusRequest;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        // A pointer gesture owns its target from press through release. A queued
        // detail handoff can otherwise clear a pressed button before its Click.
        AddHandler(PointerPressedEvent, (_, _) => ++_focusRequest, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <param name="openDiagnostics">Opens Status › Diagnostics with the source filter preset to the canonical id of the source.</param>
    /// <param name="addToDownloads">Goes to Downloads and focuses its URL field; the Sources page itself admits nothing.</param>
    /// <param name="openDownloads">Goes to Downloads for the watches beyond the preview. Downloads has no per-source filter, so none is applied.</param>
    internal SourcesPage(Func<DiagnosticTarget, bool> openWatch, Action<string> editRules,
        Action<string> openDiagnostics, Action addToDownloads, Action openDownloads) : this()
    {
        _openWatch = openWatch;
        _editRules = editRules;
        _openDiagnostics = openDiagnostics;
        _addToDownloads = addToDownloads;
        _openDownloads = openDownloads;
    }

    private bool _restoringDownloads;

    internal void Refresh(IReadOnlyList<ProviderDescriptor> providers, DesktopSessionView view, bool available)
    {
        if (_ended) return;
        _available = available;
        _restoringDownloads = view.State == DesktopSessionState.Starting;
        if (available)
        {
            _rulesReadable = true;
            _pluginsReady = true;
            SourcePluginManagement.SetLiveInventoryReady(true);
        }
        _registeredRows = SourcesSnapshot.From(providers, view, GetSourceMediaIntegrityPolicies?.Invoke());
        RefreshSourceRows();
    }

    /// <summary>
    /// Updates early startup readiness for Sources and its embedded Plugins view. When <c>chan-sources.json</c>
    /// is unreadable, switches remain fail-closed with an explicit error notice instead of showing an empty state.
    /// </summary>
    internal void SetEarlySourcesState(bool rulesReadable, bool pluginsReady, bool sessionReady, bool chanSourcesUnreadable)
    {
        if (_ended) return;
        _earlySourcesStateActive = true;
        _rulesReadable = rulesReadable || sessionReady;
        _pluginsReady = pluginsReady || sessionReady;
        _available = sessionReady;
        _chanSourcesUnreadable = chanSourcesUnreadable;
        SourcePluginManagement.SetLiveInventoryReady(_pluginsReady);
        if (_chanSourcesUnreadable)
            SetActionError(RulesPluginsEarlyCatalog.T("plugins.early.chanSourcesUnreadable"));
        PresentSourceRows();
        RenderDetails();
    }

    private void RefreshSourceRows()
    {
        if (_ended) return;
        _rows = SourceListRows.Merge(_registeredRows, SourcePluginManagement.CatalogEntries, IsBooruSourceActive);
        if (_selectedId != null && !_rows.Any(row => row.Id == _selectedId)) SetSelectedSource(_rows.FirstOrDefault()?.Id);
        PresentSourceRows();
        RenderDetails();
    }

    internal Action? OpenStartupStatus { get; set; }
    private void OnSourcesStartupStatusClick(object? sender, RoutedEventArgs e) => OpenStartupStatus?.Invoke();

    private void PresentSourceRows()
    {
        bool empty = _rows.Count == 0;
        Grid.SetColumnSpan(this.FindControl<Grid>("SourcesListPane")!, empty && !_narrow ? 2 : 1);
        this.FindControl<TextBlock>("SourcesEmpty")!.Text = _chanSourcesUnreadable
            ? RulesPluginsEarlyCatalog.T("plugins.early.chanSourcesUnreadable")
            : _earlySourcesStateActive && !_pluginsReady
                ? RulesPluginsEarlyCatalog.T("plugins.early.sourcesLoading")
                : Texts.T(SourcePluginManagement.HasPluginInventory && SourcePluginManagement.CatalogEntries.Count == 0
                    ? "plugins.noPlugins" : "sources.empty");
        SourceList.IsVisible = !empty;
        var emptyState = this.FindControl<Desktop.Controls.WorkspaceEmptyState>("SourcesEmptyState")!;
        emptyState.IsError = _chanSourcesUnreadable;
        emptyState.IconRole = _earlySourcesStateActive && !_pluginsReady ? "clock" : "list";
        emptyState.IsVisible = empty;
        Button status = this.FindControl<Button>("SourcesStartupStatus")!;
        status.IsVisible = empty && _earlySourcesStateActive && !_pluginsReady && OpenStartupStatus != null;
        this.FindControl<Button>("SourcesEmptyAdd")!.IsVisible = !status.IsVisible;
        if (status.IsVisible) StartupPagePlaceholder.ApplyStatusButtonText(status);
        _sourceListRows = _rows.OrderBy(row => row.Name, StringComparer.Create(Texts.Culture, ignoreCase: true))
            .ThenBy(row => row.Id, StringComparer.Ordinal).Select(CreateListRow).ToArray();
        SourcePluginManagement.PresentSourceRows(_sourceListRows);
        ApplySourcesSplitLayout();
        LocalizeSplitGrip();
    }

    private PluginListRow CreateListRow(SourceListRow row)
    {
        var entry = row.Plugin;
        bool dirty = false, repair = false;
        string? details = null;
        string? status = row.Ambiguous ? Texts.T("plugins.problem") : null;
        bool problem = row.Ambiguous;
        if (entry != null)
        {
            status = SourcePluginManagement.SourcePluginRowStatus(entry, out dirty, out repair, out details, out bool pluginProblem) ?? status;
            problem |= pluginProblem;
        }
        var warning = row.Badges.Where(badge => badge.Deviates && badge.Kind != SourceBadgeKind.Status)
            .OrderByDescending(badge => badge.Warning).FirstOrDefault();
        bool? site = entry?.PluginId is { } owner ? GetSourceSiteEnabled?.Invoke(owner, row.Id) : null;
        bool? enabled = entry?.Activation is { } activation ? activation.Enabled && (site ?? true) : null;
        string? help = entry?.Activation?.Enabled == false && site.HasValue
            ? Texts.T("plugins.list.family", entry.Name) : entry?.Activation == null ? Texts.T("plugins.reason.noActivation") : null;
        bool chan = row.Descriptor.Capabilities is { } caps && (caps & (ProviderCapabilities.ThreadWatch | ProviderCapabilities.BoardCatalog)) != 0;
        PluginListGroup group = row.SupportsPostSearch ? PluginListGroup.Boorus : chan ? PluginListGroup.Chans : PluginListGroup.Other;
        string activationText = Texts.T(row.IsActive ? "plugins.list.filter.Active" : "plugins.list.filter.Inactive");
        return new(row.Id, row.Id, group, row.Name,
            string.Join(' ', new[] { row.Id, row.Name, row.Address, entry?.Name, entry?.PluginId }.Concat(row.Descriptor.SupportedHosts)),
            status ?? SourceWording.RowStatusText(row.Classification),
            row.IsActive, problem, row.AccountAccess == BooruAccountAccess.Required, enabled, help,
            Details: details ?? (warning != null ? activationText + " · " + warning.ChipText : null),
            Warning: problem, Dirty: dirty, CanToggle: entry != null || row.Ambiguous, Repair: repair);
    }

    private void SetSelectedSource(string? sourceId)
    {
        if (_selectedId == sourceId) return;
        SetActionError(string.Empty);
        _selectedId = sourceId;
        SourceList.SelectId(sourceId, reveal: true);
    }

    private SourceListRow? Selected => _rows.FirstOrDefault(row => row.Id == _selectedId);
    private void RenderDetails()
    {
        RenderOperationFeedback();
        SourceListRow? row = Selected;
        Border details = this.FindControl<Border>("SourceDetailsPanel")!;
        Grid list = this.FindControl<Grid>("SourcesListPane")!;
        Button back = this.FindControl<Button>("SourceBackButton")!;
        Button overview = this.FindControl<Button>("SourceShowOverview")!;
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        bool ContainsFocus(Control container) => focused != null
            && (ReferenceEquals(focused, container) || focused.GetVisualAncestors().Contains(container));
        bool listHadFocus = ContainsFocus(list);
        bool detailsHadFocus = ContainsFocus(details);
        bool navigationHadFocus = ContainsFocus(back) || ContainsFocus(overview);
        bool pluginDetails = SourcePluginManagement.ShowingSourcePluginDetails;
        details.IsVisible = row != null && _showDetails && !pluginDetails;
        list.IsVisible = !_narrow || (!details.IsVisible && !pluginDetails);
        back.IsVisible = details.IsVisible && !list.IsVisible;
        overview.IsVisible = details.IsVisible && list.IsVisible;
        overview.IsEnabled = !IsBusy;
        SourcePluginManagement.SetSourceListHidden(back.IsVisible);
        RenderSourceOverview();
        ApplySourcesSplitLayout();
        LocalizeSplitGrip();
        if (listHadFocus && !list.IsVisible)
            FocusSourceControlAfterLayout(back);
        else if (detailsHadFocus && !details.IsVisible && !pluginDetails)
            SourcePluginManagement.FocusListOrFilter();
        else if (navigationHadFocus && focused?.IsEffectivelyVisible == false && details.IsVisible)
            FocusSourceControlAfterLayout(this.FindControl<TextBlock>("SourceHeading")!);
        foreach (Control control in this.GetLogicalDescendants().OfType<Control>())
        {
            if (control.Tag is not string key || !control.Classes.Contains("localized")) continue;
            if (control is TextBlock text) text.Text = Texts.T(key);
            if (control is Button button && !button.Classes.Contains("command-icon")) button.Content = Texts.T(key);
        }
        CommandBindings.ApplyLabeled(back, "sources.back", CommandCatalog.Label("sources.back"));
        string overviewLabel = Texts.T("sources.overview.title");
        overview.Content = overviewLabel;
        CommandBindings.EnsureIconBeforeText(overview, "list");
        AutomationProperties.SetName(overview, overviewLabel);
        string overviewTip = IsBusy ? overviewLabel + "\n" + Texts.T("menu.unavailable.busy") : overviewLabel;
        ToolTip.SetShowOnDisabled(overview, true);
        ToolTip.SetTip(overview, overviewTip);
        AutomationProperties.SetHelpText(overview, overviewTip);
        CommandBindings.ApplyLabeled(this.FindControl<Button>("SourceRulesButton")!, "rules.edit-scope", Texts.T("sources.rules"));
        CommandBindings.ApplyLabeled(this.FindControl<Button>("SourceDiagnosticsButton")!, "navigation.diagnostics", Texts.T("sources.diagnostics"));
        Button addToDownloads = this.FindControl<Button>("SourceAddToDownloadsButton")!;
        // The explanation belongs to the hover, not to a sentence on the page; the shortcut stays visible.
        CommandBindings.ApplyLabeled(addToDownloads, "input.focus-url", Texts.T("sources.addInDownloads"),
            tip => tip + "\n" + Texts.T("sources.addInDownloadsHint"));
        string addToDownloadsTip = ToolTip.GetTip(addToDownloads) as string ?? Texts.T("sources.addInDownloadsHint");
        AutomationProperties.SetHelpText(addToDownloads, addToDownloadsTip);
        AutomationProperties.SetName(this.FindControl<Button>("SourcesMediaFoldersLink")!, Texts.T("sources.mediaFoldersLink"));
        UpdateSourceAddButton(this.FindControl<Button>("SourcesEmptyAdd")!);
        if (row == null || !details.IsVisible) { RefreshWatchSelection(); return; }
        this.FindControl<TextBlock>("SourceHeading")!.Text = row.Name;
        RenderSourceAttention(row);
        RenderSourcePluginBlock();
        RenderSourceMediaIntegrity(row);
        RenderSourceAccount(row);
        this.FindControl<TextBlock>("SourceIdentity")!.Text = Texts.T("sources.identity", row.Id, row.Address);
        Button website = this.FindControl<Button>("SourceWebsiteButton")!;
        // The address is in the card and under "Technical details"; the label stays one short verb phrase, the address is the hover and the help text.
        string address = row.Address;
        CommandBindings.ApplyLabeled(website, "location.open-source", Texts.T("sources.website"),
            tip => tip + "\n" + address);
        website.IsEnabled = !IsBusy;
        this.FindControl<TextBlock>("SourceHosts")!.Text = Texts.T("sources.hosts", row.Descriptor.SupportedHosts.Count > 0
            ? string.Join(", ", row.Descriptor.SupportedHosts) : Texts.T("sources.unspecified"));
        this.FindControl<TextBlock>("SourceVersion")!.Text = Texts.T("sources.version", row.Descriptor.AdapterVersion ?? Texts.T("sources.unspecified"));
        this.FindControl<Expander>("AdapterDetails")!.Header = Texts.T("sources.details");
        RenderCapabilityCards(row);
        SourceCaptureAvailability.IsVisible = !row.IsBooruOnly;
        SourceCaptureAvailability.Text = Texts.T(row.Descriptor.CaptureAvailable
            ? "sources.captureAvailable" : "sources.captureUnavailable");
        TextBlock watchSummary = this.FindControl<TextBlock>("SourceWatchSummary")!;
        bool loadingWatches = _restoringDownloads && row.IsActive && !row.IsBooruOnly;
        watchSummary.Text = loadingWatches ? Texts.T("reader.sidebar.loading") : row.Summary;
        watchSummary.IsVisible = loadingWatches || row.Stats == null;
        RenderWatchHeading(row);
        SourceStats.IsVisible = !loadingWatches && row.Stats != null;
        if (SourceStats.IsVisible && row.Stats is { } stats) SourceStats.Update(SourceStatFooter.Items(stats));
        ListBox watchList = this.FindControl<ListBox>("SourceWatchesList")!;
        int previewRows = Math.Clamp(GetWatchPreviewRows?.Invoke() ?? Config.SourcesWatchPreviewRowsDefault,
            Config.SourcesWatchPreviewRowsMinimum, Config.SourcesWatchPreviewRowsMaximum);
        IReadOnlyList<SourceWatchRow> shownWatches = row.Watches.Count <= previewRows ? row.Watches : row.Watches.Take(previewRows).ToArray();
        if (watchList.ItemsSource is not IReadOnlyList<SourceWatchRow> displayed || !displayed.SequenceEqual(shownWatches))
        {
            DiagnosticTarget? selected = (watchList.SelectedItem as SourceWatchRow)?.Target;
            watchList.ItemsSource = shownWatches;
            watchList.SelectedItem = shownWatches.FirstOrDefault(watch => watch.Target == selected);
        }
        watchList.IsVisible = shownWatches.Count > 0;
        SourceAddToDownloadsButton.IsVisible = SourceOpenWatchButton.IsVisible = !row.IsBooruOnly;
        SourceBooruWatchersButton.IsVisible = row.IsBooruOnly && row.IsActive && row.SupportsBooruWatchers;
        bool booruWatchersEnabled = _available && !IsBusy && CanOpenBooruWatchers?.Invoke() == true;
        SourceBooruWatchersButton.IsEnabled = booruWatchersEnabled;
        ToolTip.SetShowOnDisabled(SourceBooruWatchersButton, true);
        string? booruWatchersUnavailable = booruWatchersEnabled ? null : Texts.T(IsBusy ? "menu.unavailable.busy" : "menu.unavailable.target");
        CommandBindings.ApplyLabeled(SourceBooruWatchersButton, "navigation.booru", Texts.T("sources.booruWatchers"),
            tip => booruWatchersUnavailable is null ? tip : tip + "\n" + booruWatchersUnavailable);
        Button allWatches = this.FindControl<Button>("SourceAllWatchesButton")!;
        allWatches.IsVisible = row.Watches.Count > shownWatches.Count;
        CommandBindings.ApplyLabeled(allWatches, "navigation.downloads", Texts.T("sources.showAll", row.Watches.Count));
        allWatches.IsEnabled = _available && !IsBusy && _openDownloads != null;
        this.FindControl<Button>("SourceRulesButton")!.IsEnabled = (_available || _rulesReadable) && !IsBusy;
        foreach (string name in new[] { "SourceDiagnosticsButton", "SourceAddToDownloadsButton" })
            this.FindControl<Button>(name)!.IsEnabled = _available && !IsBusy;
        RefreshWatchSelection();
        RefreshWorkViewPresentation();
    }

    internal void RefreshWatcherCounts()
    {
        if (_ended) return;
        if (Selected is { } row && this.FindControl<Border>("SourceDetailsPanel")!.IsVisible)
            RenderWatchHeading(row);
        else RenderSourceOverview();
    }

    private void RenderWatchHeading(SourceListRow row)
    {
        var heading = this.FindControl<TextBlock>("SourceWatchesHeading")!;
        if (!row.SupportsPostSearch)
        {
            heading.Text = Texts.T("sources.watches");
            return;
        }
        int? watchers = !_restoringDownloads && row.IsActive && row.SupportsBooruWatchers
            ? GetBooruWatcherCount?.Invoke(row.Id) : null;
        if (!_restoringDownloads && row.Stats == null && row.Summary == Texts.T("sources.noObservation"))
            this.FindControl<TextBlock>("SourceWatchSummary")!.IsVisible = watchers is null or 0;
        string searches = !row.SupportsBooruWatchers ? Texts.T("sources.postSearch")
            : watchers is int count ? Texts.Count("downloads.watcher.tabCount", count) : Texts.T("downloads.watcher.tab");
        heading.Text = row.IsBooruOnly ? searches : Texts.T("sources.watches") + " · " + searches;
    }

    private static readonly (ProviderCapabilities Capability, string Label)[] CapabilityLabels =
    [
        (ProviderCapabilities.ThreadWatch, "sources.threads"),
        (ProviderCapabilities.BoardCatalog, "sources.catalog"),
        (ProviderCapabilities.PostCapture, "sources.capture"),
        (ProviderCapabilities.OriginalMedia, "sources.originals"),
        (ProviderCapabilities.Previews, "sources.previews")
    ];

    private (ProviderCapabilities? Capabilities, bool BooruOnly, bool PostSearch) _renderedCapabilities;
    private List<(string Label, string Value)> _renderedCapabilityTexts = new();

    private void RenderCapabilityCards(SourceListRow row)
    {
        UniformGrid cards = this.FindControl<UniformGrid>("CapabilityCards")!;
        var capabilities = (row.Descriptor.Capabilities, row.IsBooruOnly, row.SupportsPostSearch);
        var texts = new List<(string Label, string Value)>(CapabilityLabels.Length + 1);
        foreach ((ProviderCapabilities capability, string label) in CapabilityLabels)
        {
            if (row.IsBooruOnly && capability is ProviderCapabilities.ThreadWatch or ProviderCapabilities.BoardCatalog
                or ProviderCapabilities.PostCapture) continue;
            string state = row.Descriptor.Capabilities is not ProviderCapabilities supported ? "sources.unspecified"
                : supported.HasFlag(capability) ? "sources.supported" : "sources.unsupported";
            texts.Add((Texts.T(label), Texts.T(state)));
        }
        if (row.SupportsPostSearch) texts.Add((Texts.T("sources.postSearch"), Texts.T("sources.supported")));

        if (cards.Children.Count == texts.Count && capabilities == _renderedCapabilities
            && texts.SequenceEqual(_renderedCapabilityTexts)) return;

        cards.Children.Clear();
        foreach ((string label, string value) in texts)
        {
            StackPanel labels = new() { Spacing = WorkspaceMetrics.Space4 };
            labels.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-field-label" } });
            labels.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" } });
            cards.Children.Add(new Border
            {
                Child = labels,
                [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Card"),
                BorderThickness = new Thickness(0),
                [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control"),
                Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8)
            });
        }
        cards.Columns = cards.Children.Count;
        _renderedCapabilities = capabilities;
        _renderedCapabilityTexts = texts;
    }

    private void RenderSourceMediaIntegrity(SourceListRow row)
    {
        SourceMediaIntegrityPolicyView? policy = row.MediaIntegrityPolicy;
        TextBlock classificationText = this.FindControl<TextBlock>("SourceExperimental")!;
        // The meta line is always complete; the note below explains Beta and Experimental sources only.
        TextBlock metaText = this.FindControl<TextBlock>("SourceMeta")!;
        metaText.Text = SourceWording.DescribeMeta(row.Badges);
        if (row.Ambiguous) metaText.Text += " · " + Texts.T("plugins.list.ambiguous");
        AutomationProperties.SetName(metaText, metaText.Text);
        string classification = SourceWording.DetailNote(row.Classification);
        classificationText.IsVisible = classification.Length > 0;
        classificationText.Text = classification;
        AutomationProperties.SetName(classificationText, classification);
        this.FindControl<StackPanel>("SourceMediaIntegrityPanel")!.IsVisible = policy != null
            && !ExperimentalSourceActivationPolicy.IsStrictExperimentalSource(policy.Snapshot.PluginOwnerId, policy.Snapshot.SourceId);
        RenderSourceMediaIntegrityError(policy);
        TextBlock retryHint = this.FindControl<TextBlock>("SourceMediaIntegrityRetryHint")!;
        retryHint.IsVisible = policy is { IsActive: true, IsGranted: true };
        retryHint.Text = Texts.T("sources.providerMismatchRetryHint");
        if (policy == null) return;
        this.FindControl<TextBlock>("SourceMediaIntegrityExplanation")!.Text = Texts.T("sources.providerMismatchExplanation");
        string label = Texts.T("sources.allowProviderMismatch");
        this.FindControl<TextBlock>("SourceAllowProviderMismatchLabel")!.Text = label;
        CheckBox permission = this.FindControl<CheckBox>("SourceAllowProviderMismatch")!;
        AutomationProperties.SetName(permission, label);
        permission.IsChecked = policy.IsGranted;
        permission.IsEnabled = _available && _pluginsReady && !IsBusy && SetSourceMediaIntegrityPermission != null && (policy.IsActive || policy.IsGranted);
        TextBlock timing = this.FindControl<TextBlock>("SourceMediaIntegrityTiming")!;
        timing.Text = Texts.T("sources.providerMismatchImmediate");
        timing.IsVisible = policy.IsActive;
        AutomationProperties.SetHelpText(permission, policy.IsActive ? timing.Text : null);
        this.FindControl<TextBlock>("SourceMediaIntegrityScope")!.Text = Texts.T("sources.providerMismatchScope", row.Name);
        this.FindControl<TextBlock>("SourceMediaIntegrityStatus")!.Text = Texts.T(!policy.IsActive
            ? "sources.providerMismatchInactive" : policy.IsGranted ? "sources.providerMismatchAllowed" : "sources.providerMismatchStrict");
    }

    private async void OnSourceMediaPermissionClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || !_available || IsBusy || SetSourceMediaIntegrityPermission is not { } save ||
            Selected?.MediaIntegrityPolicy is not { } policy) return;
        // Capture the authority, revision and intent before any await or selection refresh.
        string ownerId = policy.Snapshot.PluginOwnerId;
        string sourceId = policy.Snapshot.SourceId;
        long revision = policy.Snapshot.Revision;
        bool allow = this.FindControl<CheckBox>("SourceAllowProviderMismatch")!.IsChecked == true;
        _sourceMediaIntegritySaveError = null;
        SourceMediaIntegritySaveError? saveError = null;
        _busy = true; BusyChanged?.Invoke(this, EventArgs.Empty); RenderDetails();
        try { await save(ownerId, sourceId, allow, revision); }
        catch (Exception error)
        {
            if (!_ended && Selected?.Id == sourceId && Selected.MediaIntegrityPolicy?.Snapshot.PluginOwnerId == ownerId)
                _sourceMediaIntegritySaveError = saveError = new(ownerId, sourceId, error.Message);
        }
        finally
        {
            _busy = false;
            if (!_ended)
            {
                if (GetSourceMediaIntegrityPolicies?.Invoke() is { } current)
                    _rows = _rows.Select(row => row with { MediaIntegrityPolicy = SourcesSnapshot.FindPolicy(row.Id, current) }).ToArray();
                BusyChanged?.Invoke(this, EventArgs.Empty); RenderDetails();
                if (saveError != null) RevealSourceMediaIntegrityErrorAfterLayout(saveError);
            }
        }
    }

    private void RenderSourceMediaIntegrityError(SourceMediaIntegrityPolicyView? policy)
    {
        SourceMediaIntegritySaveError? error = _sourceMediaIntegritySaveError;
        bool belongsToSelection = error != null && policy is { } selected
            && selected.Snapshot.PluginOwnerId == error.PluginOwnerId && selected.Snapshot.SourceId == error.SourceId;
        if (!belongsToSelection) _sourceMediaIntegritySaveError = null;
        this.FindControl<MeowChan.Desktop.Controls.WorkspaceBanner>("SourceMediaIntegrityErrorBanner")!.IsVisible = belongsToSelection;
        this.FindControl<TextBlock>("SourceMediaIntegrityError")!.Text = belongsToSelection
            ? Texts.T("sources.providerMismatchSaveFailed", error!.Message) : string.Empty;
    }

    private void RevealSourceMediaIntegrityErrorAfterLayout(SourceMediaIntegritySaveError expected)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_ended || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) == null ||
                !ReferenceEquals(_sourceMediaIntegritySaveError, expected) || Selected?.MediaIntegrityPolicy is not { } policy ||
                policy.Snapshot.PluginOwnerId != expected.PluginOwnerId || policy.Snapshot.SourceId != expected.SourceId) return;
            MeowChan.Desktop.Controls.WorkspaceBanner banner = this.FindControl<MeowChan.Desktop.Controls.WorkspaceBanner>("SourceMediaIntegrityErrorBanner")!;
            if (banner.IsEffectivelyVisible) banner.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private const int SourceFocusMaxPasses = 3;
    private int _focusRequest;
    private bool _applyingSourceFocus;
    // The one place that moves keyboard focus for the handoff; tests replace it, because a page without a TopLevel cannot take focus.
    internal Func<Control, bool> FocusControl { get; set; } = static control => control.Focus();
    private void FocusSourceControlAfterLayout(Control target)
    {
        int request = ++_focusRequest;
        void FocusWhenReady(int pass)
        {
            if (_ended || request != _focusRequest || !IsEffectivelyVisible) return;
            if (SettleSourceFocus(target, pass)) return;
            Dispatcher.UIThread.Post(() => FocusWhenReady(pass + 1), DispatcherPriority.Background);
        }
        Dispatcher.UIThread.Post(() => FocusWhenReady(0), DispatcherPriority.Loaded);
    }

    /// <summary>One pass of the handoff. Returns true when it is finished (focus settled, or the final pass has run and fell back).</summary>
    internal bool SettleSourceFocus(Control target, int pass)
    {
        // SizeChanged can run before the new visibility/column state has been arranged. Force
        // the owning page through that layout pass before deciding that the target is not reachable.
        UpdateLayout();
        if (target.IsEffectivelyVisible && target.IsEffectivelyEnabled)
        {
            // BringIntoView may itself queue a native/layout update. Focus once before it and
            // once on the next bounded pass so Linux, ARM and Windows agree on the settled target.
            _applyingSourceFocus = true;
            try
            {
                target.BringIntoView();
                FocusControl(target);
            }
            finally { _applyingSourceFocus = false; }
            if (pass > 0 && target.IsFocused) return true;
        }
        if (pass + 1 < SourceFocusMaxPasses) return false;
        FocusFirstReachableControl(target, pass + 1);
        return true;
    }

    // The target never became reachable: leave focus on a control the user can see and use instead of on a hidden one or on nothing.
    private void FocusFirstReachableControl(Control missed, int passes)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control current && IsReachableInPage(current)) return;
        Control? fallback = FirstReachableControl(this, missed);
        Serilog.Log.Warning("The Sources focus handoff to {Target} gave up after {Passes} passes; focusing {Fallback} instead.",
            missed.Name ?? missed.GetType().Name, passes, fallback?.Name ?? fallback?.GetType().Name ?? "nothing (no reachable control)");
        if (fallback == null) return;
        _applyingSourceFocus = true;
        try { FocusControl(fallback); }
        finally { _applyingSourceFocus = false; }
    }

    private bool IsReachableInPage(Control control) =>
        control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Focusable && control.IsTabStop && this.IsVisualAncestorOf(control);

    /// <summary>First control in document order that is visible, enabled and focusable; hidden or disabled subtrees are skipped. Walks the logical tree, which exists before templates are applied.</summary>
    internal static Control? FirstReachableControl(Control root, Control? exclude = null)
    {
        foreach (ILogical child in root.GetLogicalChildren())
        {
            if (child is not Control control) continue;
            if (!control.IsVisible || !control.IsEnabled) continue;
            if (control.Focusable && control.IsTabStop && !ReferenceEquals(control, exclude)) return control;
            if (FirstReachableControl(control, exclude) is { } nested) return nested;
        }
        return null;
    }

    private SourceWatchRow? SelectedWatch => this.FindControl<ListBox>("SourceWatchesList")!.SelectedItem as SourceWatchRow;
    private void OnWatchSelectionChanged(object? sender, SelectionChangedEventArgs e) => RefreshWatchSelection();
    private void RefreshWatchSelection()
    {
        Button openWatch = this.FindControl<Button>("SourceOpenWatchButton")!;
        bool enabled = _available && !IsBusy && SelectedWatch != null;
        openWatch.IsEnabled = enabled;
        ToolTip.SetShowOnDisabled(openWatch, true);
        string? unavailable = enabled ? null : Texts.T(IsBusy ? "menu.unavailable.busy" : "menu.unavailable.target");
        CommandBindings.ApplyLabeled(openWatch, "watch.show-in-downloads", Texts.T("diagnostics.openWatch"),
            tip => unavailable is null ? tip : tip + "\n" + unavailable);
    }
    // Double click and Enter on a selected row are the same action as the button below the list.
    // Interaction audit: only a double click on a row counts (not on empty list space below the rows).
    private void OnWatchDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Avalonia.Visual list && MeowChan.Desktop.Controls.ItemActivation.IsItemDoubleClick(e, list) && SelectedWatch != null)
        { e.Handled = true; OnOpenWatchClick(sender, e); }
    }
    private void OnWatchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || SelectedWatch == null) return;
        e.Handled = true;
        OnOpenWatchClick(sender, e);
    }
    private void UpdateSourceAddButton(Button emptyAdd)
    {
        string emptyAddHelp = SourcePluginManagement.IsLiveInventoryReady
            ? Texts.T("plugins.add.help")
            : RulesPluginsEarlyCatalog.T("plugins.early.waitLiveInventory");
        emptyAdd.Content = PluginsPage.IconAndLabel("plus", Texts.T("plugins.add"));
        emptyAdd.IsEnabled = SourcePluginManagement.IsLiveInventoryReady && !IsBusy;
        ToolTip.SetShowOnDisabled(emptyAdd, true);
        AutomationProperties.SetName(emptyAdd, Texts.T("plugins.add")); ToolTip.SetTip(emptyAdd, emptyAddHelp); AutomationProperties.SetHelpText(emptyAdd, emptyAddHelp);
    }

    private async void OnSourcesEmptyAddClick(object? sender, RoutedEventArgs e) { if (!IsBusy) await SourcePluginManagement.AddPluginAsync(); }
    private void OnBooruWatchersClick(object? sender, RoutedEventArgs e)
    {
        if (!_ended && _available && !IsBusy && Selected is { IsBooruOnly: true, IsActive: true, SupportsBooruWatchers: true } row
            && CanOpenBooruWatchers?.Invoke() == true) OpenBooruWatchers?.Invoke(row.Id);
    }

    private void OnAllWatchesClick(object? sender, RoutedEventArgs e) { if (_available && !IsBusy) _openDownloads?.Invoke(); }
    private void OnPluginClick(object? sender, RoutedEventArgs e)
    {
        if (!IsBusy && Selected?.Plugin is { } plugin)
        {
            string key = SourcePluginManagement.Selected is { } selected && selected.PluginId == plugin.PluginId ? selected.Key : plugin.Key;
            SourcePluginManagement.SelectSourcePlugin(key, details: true);
        }
    }
    internal void SelectSource(string sourceId)
    {
        if (IsBusy || SourcePluginManagement.IsDiscardConfirmationOpen || !_rows.Any(row => row.Id == sourceId)) return;
        SourcePluginManagement.SetFilter(SourcesPluginsFilter.Sources);
        SetSelectedSource(sourceId);
        if (!SourceList.Matches.Any(row => row.Id == sourceId)) SourcePluginManagement.ResetListFilters();
        SourceList.SelectId(sourceId, reveal: true);
        _showDetails = true;
        RenderDetails();
        FocusSourceControlAfterLayout(this.FindControl<TextBlock>("SourceHeading")!);
    }
    private void OnRulesClick(object? sender, RoutedEventArgs e) { if ((_available || _rulesReadable) && !IsBusy && Selected is SourceListRow row) _editRules?.Invoke(row.Id); }
    internal void AttachSplitStore(Func<string, double?>? read, Func<string, double?, Task>? writeAsync)
    {
        _listSplit.Attach(read, writeAsync);
        if (!_ended) ApplySourcesSplitLayout();
    }

    private void ReloadSplitSize()
    {
        _listSplit.Reload();
        if (!_ended) ApplySourcesSplitLayout();
    }

    private void InitializeSplit()
    {
        SplitMemory.Bind(
            this.FindControl<PanelResizeGrip>("SourcesSplitGrip")!,
            active: () => _listSplit,
            canPersist: CanPersistSourcesSplit,
            availableMaximum: SourcesSplitAvailableMax,
            invertDelta: () => FlowDirection == FlowDirection.RightToLeft,
            apply: ApplySourcesSplitLayout);
    }

    private double? SourcesSplitAvailableMax()
    {
        Grid split = this.FindControl<Grid>("SourcesSplit")!;
        double width = split.Bounds.Width > 0 ? split.Bounds.Width : Bounds.Width;
        if (!double.IsFinite(width) || width <= 0) return null;
        return Math.Max(ListSplitSpec.Minimum, width - _wideColumnSpacing - PluginsPage.DetailPaneMinimumWidth);
    }

    private bool CanPersistSourcesSplit() =>
        !_ended && !_narrow && this.FindControl<PanelResizeGrip>("SourcesSplitGrip")!.IsVisible
        && SourcesSplitAvailableMax() is double max && max > ListSplitSpec.Minimum;

    private void LocalizeSplitGrip() =>
        this.FindControl<PanelResizeGrip>("SourcesSplitGrip")!.SetText(Texts.T("sources.split.resize"), Texts.T("split.resizeHorizontalHint"));

    private void ApplySourcesSplitLayout()
    {
        if (_ended) return;
        Grid split = this.FindControl<Grid>("SourcesSplit")!;
        Grid list = this.FindControl<Grid>("SourcesListPane")!;
        PanelResizeGrip grip = this.FindControl<PanelResizeGrip>("SourcesSplitGrip")!;
        bool wide = !_narrow;
        bool pluginDetails = SourcePluginManagement.ShowingSourcePluginDetails;
        bool spanAll = Grid.GetColumnSpan(list) > 1;
        split.ColumnDefinitions[0].Width = new GridLength(wide ? _listSplit.Effective(SourcesSplitAvailableMax()) : 0);
        split.ColumnDefinitions[1].MaxWidth = wide ? PluginsPage.DetailPaneMaxWidth : double.PositiveInfinity;
        split.ColumnSpacing = wide ? _wideColumnSpacing : 0;
        bool showGrip = wide && list.IsVisible && !spanAll && !pluginDetails && _rows.Count > 0;
        if (showGrip) SplitMemory.PlaceInGap(grip, column: 0, row: 1, Orientation.Vertical, _wideColumnSpacing);
        if (!showGrip && grip.IsFocused) SourcePluginManagement.FocusListOrFilter();
        grip.IsVisible = showGrip;
    }

    private void OnPageSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        bool ContainsFocus(Control container) => focused != null
            && (ReferenceEquals(focused, container) || focused.GetVisualAncestors().Contains(container));
        Grid list = this.FindControl<Grid>("SourcesListPane")!;
        Border details = this.FindControl<Border>("SourceDetailsPanel")!;
        bool listHadFocus = ContainsFocus(list);
        bool detailsHadFocus = ContainsFocus(details);
        bool narrow = Bounds.Width <= PluginsPage.NarrowPaneWidth;
        if (_narrow == narrow)
        {
            if (!narrow) ApplySourcesSplitLayout();
            return;
        }
        if (narrow) _listSplit.CancelDrag();
        // A focus request queued by the preceding wide layout must not win over the
        // control that owns focus at this breakpoint transition.
        ++_focusRequest;
        if (narrow && listHadFocus) _showDetails = false;
        _narrow = narrow;
        Grid split = this.FindControl<Grid>("SourcesSplit")!;
        // Preserve the track collection while SizeChanged runs inside layout.
        split.RowSpacing = narrow ? 8 : 0;
        Grid.SetColumn(list, narrow ? 1 : 0);
        Grid.SetColumnSpan(list, !narrow && _rows.Count == 0 ? 2 : 1);
        Grid.SetRow(this.FindControl<Border>("SourceOverviewPanel")!, narrow ? 0 : 1);
        this.FindControl<ToggleButton>("SourceOverviewDisclosure")!.IsChecked = false;
        ApplySourcesSplitLayout();
        RenderDetails();
        // RenderDetails schedules the same handoff for ordinary visibility changes;
        // keep this explicit breakpoint path based on the actual FocusManager owner
        // rather than a transient IsKeyboardFocusWithin value during SizeChanged.
        if (narrow && listHadFocus && _showDetails)
            FocusSourceControlAfterLayout(this.FindControl<Button>("SourceBackButton")!);
        else if (narrow && detailsHadFocus && !details.IsVisible)
            SourceList.FocusCursor();
    }
    private void OnBackClick(object? sender, RoutedEventArgs e) => TryReturnToSourceList();

    private bool TryReturnToSourceList()
    {
        if (!this.FindControl<Button>("SourceBackButton")!.IsEffectivelyVisible) return false;
        ShowSourceOverview();
        return true;
    }

    private void OnShowSourceOverviewClick(object? sender, RoutedEventArgs e)
    {
        if (!_ended && !IsBusy && !SourcePluginManagement.IsDiscardConfirmationOpen) ShowSourceOverview();
    }

    private void ShowSourceOverview()
    {
        _showDetails = false;
        SourceList.SelectId(_selectedId, reveal: true);
        RenderDetails();
        SourcePluginManagement.FocusListOrFilter();
    }
    private async void OnWebsiteClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || IsBusy || Selected is not SourceListRow row) return;
        try { await (OpenExternalAddress ?? ExternalLauncher.OpenAsync)(row.Address); }
        catch (Exception exception)
        {
            Serilog.Log.Warning(exception, "Could not open the source address for {SourceId}.", row.Id);
            if (!_ended && _selectedId == row.Id) SetActionError(Texts.T("sources.openFailed"));
        }
    }
    private void OnDiagnosticsClick(object? sender, RoutedEventArgs e) { if (_available && !IsBusy && Selected is SourceListRow row) _openDiagnostics?.Invoke(row.Id); }
    private void OnOpenWatchClick(object? sender, RoutedEventArgs e)
    {
        if (!_available || IsBusy || SelectedWatch == null) return;
        if (_openWatch?.Invoke(SelectedWatch.Target) != true)
            SetActionError(Texts.T("diagnostics.removed"));
    }
    private void OnAddToDownloadsClick(object? sender, RoutedEventArgs e) { if (_available && !IsBusy) _addToDownloads?.Invoke(); }
    internal void EndLifetime()
    {
        _listSplit.CancelDrag();
        _pageKeyContext.Dispose();
        _ended = true; _available = false; BusyChanged = null; SourcePluginManagement.EndLifetime();
    }
}
