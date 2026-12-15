using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Layout;
using MeowChan.Desktop.Commands;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ursa.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Controls.Docking;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.WorkViews;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;

namespace MeowChan;

public partial class PluginsPage : UserControl, IDisposable
{
    private PluginManagementServices? _services;
    private PluginCatalogSnapshot? _catalog;
    private readonly Dictionary<string, PluginConfigurationDraft> _drafts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PluginSettingsEditor> _editors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _actionReasons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DescriptionsItem Item, SelectableTextBlock Value)> _identityRows = new(StringComparer.Ordinal);
    private string? _selectedKey;
    // Plugin whose configuration was just saved: its status line says when the saved values apply.
    private string? _savedNoticeKey;
    private string? _renderedKey;
    internal const double NarrowPaneWidth = 900;
    internal const double ListPaneWidth = 360;
    internal const double DetailPaneMinimumWidth = 420;
    // The detail takes the width the window offers; only the reading measure inside a card decides line length, not the pane.
    internal const double DetailPaneMaxWidth = double.PositiveInfinity;
    internal static readonly SplitSpec ListSplitSpec = new("plugins.split.left", Default: ListPaneWidth, Minimum: 240, Maximum: 640);
    private readonly SplitMemory _listSplit = new(ListSplitSpec);
    private bool _narrow;
    private bool _showDetails;
    private bool _ended;
    private bool _refreshing;
    private long _refreshGeneration;
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private string? _renderedGrantsKey;
    private IReadOnlyList<PluginGrantSnapshot> _displayedGrants = Array.Empty<PluginGrantSnapshot>();
    private bool _busy;
    private PluginErrorState? _errorState;

    // Only host-owned messages carry translation keys. Worker/compiler/exception
    // text remains opaque, even when it happens to look like a translation key.
    // A failure pairs a localized sentence (what happened, what to do next) with the original
    // technical text, which is kept only as a detail (tooltip and accessible help), never as the message.
    internal sealed class PluginErrorState
    {
        private readonly object?[] _arguments;
        internal string? Key { get; }
        internal string? RawText { get; }
        internal string? Detail { get; }

        private PluginErrorState(string? key, string? rawText, object?[] arguments, string? detail = null)
        { Key = key; RawText = rawText; _arguments = (object?[])arguments.Clone(); Detail = detail; }

        internal static PluginErrorState Failure(string key, string? detail) =>
            new(key, null, Array.Empty<object?>(), string.IsNullOrWhiteSpace(detail) ? null : detail);

        internal static PluginErrorState Localized(string key, params object?[] arguments) =>
            new(key, null, arguments);
        internal static PluginErrorState Raw(string text) =>
            new(null, text, Array.Empty<object?>());
        internal string Render() => Key is null ? RawText! : RulesPluginsEarlyCatalog.T(Key, _arguments);
    }
    private string? _operationKey;
    private long _operationGeneration;
    private CancellationTokenSource? _operation;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IDisposable _keyContext;
    internal Func<PluginEditorOptions>? GetEditorOptions { get; set; }
    internal Func<PluginManagementServices?>? GetManagementServices { get; set; }
    internal Func<PluginEditorOptions, Task>? SaveEditorOptionsAsync { get; set; }
    internal Action<string>? OpenSourceWatches { get; set; }
    internal event EventHandler? BusyChanged;
    internal bool IsBusy => _busy;
    private bool _liveInventoryReady = true;
    private bool _liveInventoryStateSet;
    /// <summary>
    /// True once startup has verified the live plugin inventory (<c>PluginsReady</c>) or when this page runs standalone
    /// outside startup gating. Automatically respects <see cref="PluginSession.FencedPluginProfileStore"/> when attached.
    /// </summary>
    internal bool IsLiveInventoryReady => !_ended
        && _liveInventoryReady
        && (_services?.ProfileStore is not PluginSession.FencedPluginProfileStore fenced || fenced.IsLiveInventoryReady);

    internal void SetLiveInventoryReady(bool ready)
    {
        if (_ended) return;
        bool previous = IsLiveInventoryReady;
        _liveInventoryStateSet = true;
        _liveInventoryReady = ready;
        if (previous == IsLiveInventoryReady && ready) return;
        RenderList();
        RenderDetails();
        if (IsLiveInventoryReady && _statusTimer.IsEnabled && _services != null)
            OpenActions.Start(RefreshAsync, "plugins.catalog.inventory-ready");
    }
    internal PluginCatalogEntry? Selected => _selectedKey is { } key ? _entries.GetValueOrDefault(key) : null;
    internal PluginConfigurationDraft? CurrentDraft => _selectedKey != null ? _drafts.GetValueOrDefault(_selectedKey) : null;

    public PluginsPage()
    {
        // Every key of the plugin management runs in the "plugins" context (S3 P2-4): a default that a saved binding took away only elsewhere (a partial
        // yield) stays active here (EffectiveShortcutBindings.EnterKeyContext). Inside the Sources page this host is the nearer one and wins.
        _keyContext = MeowChan.Desktop.Controls.KeyContextHost.Install(this, _ => "plugins");
        InitializeComponent();
        InitializeSplit();
        C<Button>("PluginsAdd").Content = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = WorkspaceMetrics.Space8,
            Children = { CommandBindings.NamedIcon("plus"), _addLabel }
        };
        _discardConfirmation = CreatePluginConfirmation(C<Button>("PluginDiscard"));
        InitializePluginDetails();
        InitializePluginActions();
        WorkViewGate.Apply(C<Button>("PluginsRefresh"), _workView);
        WorkViewGate.Apply(C<Button>("PluginsFolder"), _workView);
        CommandBindings.EnsureIconBeforeText(C<Button>("PluginsMarketplace"), CommandCatalog.Get("navigation.sources").Icon);
        CommandBindings.EnsureIconBeforeText(C<Button>("PluginsLocalTagger"), CommandCatalog.Get("navigation.tagging").Icon);
        C<Grid>("PluginDetailLayout").LayoutUpdated += FitPluginDraftFooter;
        KeyDown += (_, args) =>
        {
            if (!args.Handled && !ShortcutService.IsCapturing && args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
                args.Handled = TryDismissMergedLayer();
        };
        InitializeLists();
        AttachTypeAhead();
        Texts.Changed += OnLanguageChanged;
        // Layout only: an empty status row (no text, no spinner) takes no height and no gap; it is never hidden, so the live
        // region stays in the tree and announces the next status as before.
        C<TextBlock>("PluginTestStatus").PropertyChanged += (_, args) => { if (args.Property == TextBlock.TextProperty) FitStatusRow(); };
        C<Ursa.Controls.LoadingIcon>("PluginOperationLoading").PropertyChanged += (_, args) => { if (args.Property == IsVisibleProperty) FitStatusRow(); };
        C<Button>("PluginCancel").PropertyChanged += (_, args) => { if (args.Property == IsVisibleProperty) FitStatusRow(); };
        FitStatusRow();
        _statusTimer.Tick += OnStatusTick;
        _catalogRefreshTimer.Tick += OnCatalogRefreshTick;
        Localize();
        ProjectActiveList();
    }
    internal void Attach(PluginManagementServices services)
    {
        if (_ended) return;
        bool servicesChanged = !ReferenceEquals(_services, services);
        bool catalogChanged = !ReferenceEquals(_services?.ProfileStore, services.ProfileStore)
            || !string.Equals(_services?.PluginDirectory, services.PluginDirectory, StringComparison.Ordinal);
        bool wasBusy = _busy;
        _services = services;
        if (servicesChanged)
        {
            InvalidateCatalogContext();
            CancelOperation();
            if (catalogChanged) ResetCatalog();
            else
            {
                Error(null);
                SetTestStatus(null);
                RenderDetails();
            }
            if (wasBusy) BusyChanged?.Invoke(this, EventArgs.Empty);
        }
        // P-090: file watchers belong to a shown page; an inactive page parks them and reads afresh on return.
        if (_statusTimer.IsEnabled) StartCatalogWatchers();
        else { StopCatalogWatchers(); _catalogWatchersParked = true; }
        if (servicesChanged) InvalidateCatalog();
        Button folder = C<Button>("PluginsFolder");
        ToolTip.SetTip(folder, services.PluginDirectory);
        AutomationProperties.SetHelpText(folder, services.PluginDirectory);
        C<Button>("PluginsMarketplace").IsVisible = services.Marketplace != null;
        C<Button>("PluginsLocalTagger").IsVisible = services.LocalTaggerModels != null;
    }
    private Task? _activeActivation;
    private long _activeActivationInvalidation;
    internal async Task ActivateAsync(string? sourceId = null)
    {
        if (_ended) return;
        long context = _catalogContextGeneration;
        _renderedGrantsKey = null;
        _statusTimer.Start();
        if (_catalogWatchersParked && _services != null)
        {
            // Changes while the watchers were parked went unobserved: resume watching first, then read a fresh catalog.
            _catalogWatchersParked = false;
            StartCatalogWatchers();
            Interlocked.Increment(ref _catalogInvalidation);
        }
        long currentInvalidation = Volatile.Read(ref _catalogInvalidation);
        // Coalesce concurrent/back-to-back ActivateAsync calls (e.g. navigation.plugins -> Sources then AllPlugins)
        // when no newer invalidation arrived, so the catalog scan runs once instead of twice.
        if (sourceId == null && _activeActivation is { IsCompleted: false } inflight
            && currentInvalidation == _activeActivationInvalidation)
        {
            await inflight;
            if (!_ended && context == _catalogContextGeneration) FocusListOrFilter();
            return;
        }
        Task refresh = (_catalog == null || CatalogInvalidated) ? EnsureCatalogAsync() : Task.CompletedTask;
        if (sourceId == null && !refresh.IsCompleted)
        {
            _activeActivation = refresh;
            _activeActivationInvalidation = currentInvalidation;
        }
        try
        {
            if (refresh != Task.CompletedTask) await refresh;
            else UpdateLiveStatus();
        }
        finally
        {
            if (ReferenceEquals(_activeActivation, refresh)) _activeActivation = null;
        }
        if (_ended || context != _catalogContextGeneration) return;
        if (sourceId != null)
        {
            SetFilter(SourcesPluginsFilter.Sources);
            PluginCatalogEntry? entry = _catalog?.Entries.FirstOrDefault(entry => entry.Description?.Sources.Any(source => source.SourceId == sourceId) == true);
            if (entry != null) { Select(entry.Key); FocusPluginHeading(); }
        }
        else FocusListOrFilter();
    }
    private T C<T>(string name) where T : Control => this.FindControl<T>(name)!;
    /// <summary>The content of an icon-and-text action button (a catalog icon, then the label), as "Add plugin…" in the header.</summary>
    internal static Control IconAndLabel(string icon, string label) => new StackPanel
    {
        Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
        Children = { CommandBindings.NamedIcon(icon), new TextBlock { Text = label } }
    };

    /// <summary>
    /// Focuses the selected or first list card after activation or Back, with the type filter or search as fallbacks.
    /// </summary>
    internal void FocusListOrFilter()
    {
        Button retry = C<Button>("PluginRetryServices");
        if (retry.IsEffectivelyVisible && retry.Focus()) return;
        if (SourceContent != null && Filter == SourcesPluginsFilter.Sources && FocusSourceCard?.Invoke() == true) return;
        if (PluginList.IsEffectivelyEnabled && PluginList.FocusCursor()) return;
        if (!C<ComboBox>("PluginCategory").Focus() && !C<TextBox>("PluginListSearch").Focus() && !C<Button>("PluginsMoreButton").Focus())
            C<Button>("PluginCancel").Focus();
    }
    private void FitStatusRow()
    {
        bool empty = string.IsNullOrEmpty(C<TextBlock>("PluginTestStatus").Text) && !C<Ursa.Controls.LoadingIcon>("PluginOperationLoading").IsVisible
            && !C<Button>("PluginCancel").IsVisible;
        DockPanel row = C<DockPanel>("PluginStatusRow");
        row.MaxHeight = empty ? 0 : double.PositiveInfinity;
        row.Margin = empty ? default : new Thickness(0, WorkspaceMetrics.Space8, 0, 0);
    }
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        // Invalidate consent synchronously, including same-language catalog reloads.
        Interlocked.Increment(ref _migrationCatalogEpoch);
        _migrationApproval?.Stop();
        Dispatcher.UIThread.Post(() =>
        {
            if (_ended) return;
            CloseBundledRepairPreview();
            // These transient host-owned surfaces materialize localized text. Do not leave
            // a copied-status or discard confirmation in the previous language while the
            // selected plugin/draft itself is retained.
            C<TextBlock>("PluginTechnicalCopyStatus").Text = string.Empty;
            ShowPluginIdCopyStatus(null);
            CancelDiscardConfirmation();
            // Texts.Changed also reloads catalogs without changing Texts.Language.
            // The menu contains materialized labels/reasons, so its language-code
            // guard alone cannot invalidate that old catalog snapshot.
            ClosePluginMenus();
            _listPresentations.Clear();
            _pluginRows = null;
            _pluginOverviewWorkersSignature = null;
            Localize(); RenderError(); RenderList(); RenderDetails(); RenderPluginProbeResult();
            RowStatusChanged?.Invoke(this, EventArgs.Empty);
        });
    }
    private void Localize()
    {
        Button retry = C<Button>("PluginRetryServices");
        retry.Content = Texts.T("detail.infoRetry");
        CommandBindings.EnsureIconBeforeText(retry, "refresh-cw");
        string pageName = Texts.T("nav.sources");
        C<PageHeader>("PluginsPageHeader").PageName = pageName;
        AutomationProperties.SetName(this, pageName);
        foreach ((string name, string key) in new[]
        {
            ("PluginsEmpty","plugins.empty"),
            ("PluginOverviewWorkersTitle","plugins.workerHost.title"),("PluginOverviewHint","plugins.choosePlugin"),
            ("PluginTestHint","plugins.testHint"),("PluginEditorHint","plugins.editorHint"),
            ("PluginSourceToolsHeading","plugins.sourceTools")
        }) C<TextBlock>(name).Text = name == "PluginEditorHint" ? Texts.T(key, string.Empty) : Texts.T(key);
        foreach ((string name, string key) in new[]
        {
            ("PluginsMarketplace","marketplace.title"),("PluginsLocalTagger","localTagger.title"),("PluginsRefresh","plugins.refresh"),("PluginsFolder","plugins.folder"),("PluginBack","plugins.back"),
            ("PluginsReviewRepairs","plugins.repair.review"),
            ("PluginSelectCandidate","plugins.selectCandidate"),("PluginRollback","plugins.rollback"),("PluginWatches","plugins.watches"),
            ("PluginSave","plugins.save"),("PluginDiscard","plugins.discard"),("PluginEdit","plugins.edit"),
            ("PluginDefaultEditor","plugins.defaultEditor"),("PluginBuild","plugins.build"),("PluginCancel","plugins.cancel"),
            ("PluginProbe","plugins.probe"),("PluginEditorSave","plugins.saveEditor"),
            ("PluginCopyTechnicalDetails","plugins.copyTechnicalDetails")
        })
        {
            Button button = C<Button>(name);
            if (key is "plugins.refresh" or "plugins.folder" or "plugins.back" or "plugins.save" or "plugins.discard" or "plugins.edit" or "plugins.build" or "plugins.cancel" or "plugins.probe")
                CommandBindings.ApplyLabeled(button, key, Texts.T(key), describe: null, opensMenu: key == "plugins.discard");
            else { button.Content = Texts.T(key); AutomationProperties.SetName(button, Texts.T(key)); }
        }
        // Actions that carried a word only: catalog icons before the (still string) label.
        CommandBindings.EnsureIconBeforeText(C<Button>("PluginCopyTechnicalDetails"), "copy");
        CommandBindings.EnsureIconBeforeText(C<Button>("PluginDefaultEditor"), "external-link");
        CommandBindings.EnsureIconBeforeText(C<Button>("PluginEditorSave"), "save");
        CommandBindings.EnsureIconBeforeText(C<Button>("PluginSelectCandidate"), CommandCatalog.Get("plugins.select-candidate").Icon);
        CommandBindings.EnsureIconBeforeText(C<Button>("PluginRollback"), CommandCatalog.Get("plugins.rollback").Icon);
        Button add = C<Button>("PluginsAdd");
        string addHelp = Texts.T("plugins.add.help");
        _addLabel.Text = Texts.T("plugins.add");
        AutomationProperties.SetName(add, _addLabel.Text);
        ToolTip.SetTip(add, addHelp);
        AutomationProperties.SetHelpText(add, addHelp);
        Button emptyAdd = C<Button>("PluginsEmptyAdd");
        emptyAdd.Content = IconAndLabel("plus", Texts.T("plugins.add")); AutomationProperties.SetName(emptyAdd, Texts.T("plugins.add")); ToolTip.SetTip(emptyAdd, addHelp); AutomationProperties.SetHelpText(emptyAdd, addHelp);
        AutomationProperties.SetName(C<Button>("PluginsReviewRepairs"), Texts.T("plugins.repair.review"));
        C<Button>("PluginsReviewRepairs").Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { CommandBindings.NamedIcon("check"), new TextBlock { Text = Texts.T("plugins.repair.review") } } };
        C<TextBlock>("PluginInventoryHeader").Text = Texts.T("plugins.inventoryProblems");
        AutomationProperties.SetName(PluginList, Texts.T("nav.plugins"));
        C<Expander>("PluginInfoExpander").Header = Texts.T("plugins.information");
        C<Expander>("PluginGrantExpander").Header = Texts.T("plugins.grants");
        C<Expander>("PluginDeveloperExpander").Header = Texts.T("plugins.developerDetails");
        C<Expander>("PluginEditorExpander").Header = Texts.T("plugins.editorConfiguration");
        C<TextBox>("PluginProbeUrl").PlaceholderText = Texts.T("plugins.probeUrl");
        AutomationProperties.SetName(C<TextBox>("PluginProbeUrl"), Texts.T("plugins.probeUrl"));
        AutomationProperties.SetName(C<TextBox>("PluginProbeResult"), Texts.T("plugins.probeResult"));
        string editorHint = C<TextBlock>("PluginEditorHint").Text ?? string.Empty;
        TextBox editorExecutable = C<TextBox>("PluginEditorExecutable");
        TextBox editorArguments = C<TextBox>("PluginEditorArguments");
        AutomationProperties.SetName(editorExecutable, Texts.T("plugins.editorExecutable"));
        AutomationProperties.SetHelpText(editorExecutable, editorHint);
        AutomationProperties.SetName(editorArguments, Texts.T("plugins.editorArguments"));
        AutomationProperties.SetHelpText(editorArguments, editorHint);
        SetTestStatus(_testStatusKey, _testStatusArguments);
        LocalizeListTools();
        LocalizeOpenSections();
        _refreshing = true;
        ComboBox category = C<ComboBox>("PluginCategory");
        int selected = category.SelectedIndex;
        category.ItemsSource = new[] { Texts.T("plugins.sources"), Texts.T("plugins.filters"), Texts.T("plugins.list.type.All") };
        category.SelectedIndex = selected < 0 ? (int)SourcesPluginsFilter.AllPlugins : selected;
        AutomationProperties.SetName(category, Texts.T("plugins.list.type"));
        if (_services != null)
        {
            Button folderButton = C<Button>("PluginsFolder");
            ToolTip.SetTip(folderButton, CommandBindings.Tooltip("plugins.folder") + "\n" + _services.PluginDirectory);
            AutomationProperties.SetHelpText(folderButton, _services.PluginDirectory);
        }
        _refreshing = false;
        LocalizeSplitGrip();
        FitHeaderActions();
    }
    private bool Included(PluginCatalogEntry entry) => SourcesPluginsFilterPolicy.Includes(entry, Filter);

    internal void Select(string key) => SelectCore(key, openDetails: true);
    private void SelectCore(string key, bool openDetails)
    {
        if (_ended || !_entries.ContainsKey(key)) return;
        if (_selectedKey != key) { ClosePluginActionMenu(); CancelDiscardConfirmation(); CancelOperation(); SetTestStatus(null); Error(null); }
        _selectedKey = key;
        if (Filter != SourcesPluginsFilter.Sources || _sourceList is null)
        {
            _selectionGroup = CardKey(key);
            _listSelection[Filter] = key;
        }
        _showDetails = openDetails;
        if (Filter != SourcesPluginsFilter.Sources) PluginList.SelectId(CardKey(key), reveal: true);
        RenderDetails();
        if (_narrow && openDetails) FocusPluginHeading();
    }
    private void RenderDetails()
    {
        PluginCatalogEntry? entry = Selected;
        ApplyPaneVisibility();
        UpdateListInteraction();
        if (entry == null || !C<Border>("PluginDetailCard").IsVisible)
        {
            if (entry != null) RenderLifecycle(entry, ListPresentation(entry));
            UpdateDraftState(); UpdateTestButtons(); RefreshPluginActions(); PresentationChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        PluginEntryPresentation presentation = PluginEntryPresentation.Create(entry,
            WorkersFor(entry), CurrentDraft, _catalog?.Profile.Revision, sdkMismatch: _services?.HasSdkMismatch);
        C<TextBlock>("PluginHeading").Text = presentation.Name;
        C<TextBlock>("PluginDescription").Text = PluginContentPresentation.DescribeDescription(presentation);
        C<TextBlock>("PluginDescriptionOrigin").Text = PluginContentPresentation.DescribeDescriptionOrigin(presentation.DescriptionOrigin);
        C<TextBlock>("PluginDescriptionOrigin").IsVisible = presentation.HasRetainedDescription || presentation.HasSourceClassifications;
        string? author = presentation.DescriptionMetadata?.Author;
        C<TextBlock>("PluginAuthor").Text = string.IsNullOrWhiteSpace(author) ? string.Empty : Texts.T("plugins.author", author);
        C<TextBlock>("PluginAuthor").IsVisible = !string.IsNullOrWhiteSpace(author);
        C<TextBlock>("PluginType").Text = PluginContentPresentation.DescribeType(presentation.DescriptionMetadata);
        string classifications = PluginContentPresentation.DescribeSourceClassifications(presentation);
        Border experimentalChip = C<Border>("PluginExperimentalChip");
        experimentalChip.IsVisible = presentation.HasSourceClassifications;
        WorkspaceChips.SetTone(experimentalChip, presentation.HasExperimentalSources ? ChipTone.Experimental : ChipTone.Neutral);
        experimentalChip.Classes.Set("chip-beta", !presentation.HasExperimentalSources && presentation.HasBetaSources);
        TextBlock classificationText = C<TextBlock>("PluginExperimental");
        classificationText.Text = classifications;
        AutomationProperties.SetName(classificationText, classifications);
        IReadOnlyList<string> classificationHints = SourceWording.PluginDetailHints(presentation.SourceClassifications);
        C<TextBlock>("PluginExperimentalHint").IsVisible = classificationHints.Count > 0;
        string classificationHint = string.Join("\n", classificationHints);
        C<TextBlock>("PluginExperimentalHint").Text = classificationHint;
        AutomationProperties.SetName(C<TextBlock>("PluginExperimentalHint"),
            Texts.T("plugins.classificationTitle") + ": " + classificationHint);
        C<Border>("PluginVersionChip").IsVisible = !string.IsNullOrEmpty(presentation.CandidateVersion);
        C<TextBlock>("PluginVersion").Text = presentation.CandidateVersion is { } version ? Texts.T("plugins.fileVersion", version) : string.Empty;
        string? pluginId = presentation.PluginId ?? presentation.DescriptionMetadata?.PluginId;
        C<TextBlock>("PluginCompactId").Text = pluginId == null ? string.Empty : Texts.T("plugins.pluginIdCompact", pluginId);
        _copyablePluginId = pluginId;
        C<Button>("PluginIdChip").IsVisible = pluginId != null;
        // The chip copies the full ID (its text may be trimmed); the tooltip and the accessible name say so and show the ID.
        string copyName = pluginId == null ? string.Empty : Texts.T("plugins.copyPluginId") + ": " + pluginId;
        ToolTip.SetTip(C<Button>("PluginIdChip"), copyName);
        AutomationProperties.SetName(C<Button>("PluginIdChip"), copyName);
        SourceCapabilities capabilities = presentation.Sources.Aggregate(SourceCapabilities.None, (flags, source) => flags | source.Capabilities);
        string functions = string.Join(" · ", new[] { presentation.Sources.Count > 0 ? PluginContentPresentation.DescribeCapabilities(capabilities) : string.Empty,
            string.Join(" · ", presentation.Filters.Select(filter => filter.Name)) }.Where(value => !string.IsNullOrEmpty(value)));
        C<TextBlock>("PluginCapabilities").Text = functions;
        C<TextBlock>("PluginCapabilities").IsVisible = functions.Length > 0;
        TextBlock statusLine = C<TextBlock>("PluginStatus");
        statusLine.Text = PluginContentPresentation.DescribeStatus(presentation);
        // The status card carries the primary state; show the secondary badge line only for extra states it does not name.
        statusLine.IsVisible = presentation.IsRollbackPinned || presentation.HasExplicitlyReviewedSdkTransition
            || (presentation.PendingKind != PluginPendingKind.None && !presentation.IsPendingCandidateBuild);
        RenderLifecycle(entry, presentation);
        RenderFileChoices(entry);
        C<Desktop.Controls.StatFooterRow>("PluginStats").Update(PluginCardStats.Items(presentation, GroupMembers(entry).Count(Included),
            PluginActivityTracker.IsBusy(presentation)));
        RenderPluginAccounts(entry, presentation);
        RefreshPluginAttention(entry, presentation);
        string hint = FilterStatusHint(presentation, C<TextBlock>("PluginAttention").Text, C<TextBlock>("PluginLifecycleNext").Text);
        C<TextBlock>("PluginStatusHint").Text = hint;
        C<TextBlock>("PluginStatusHint").IsVisible = hint.Length > 0;
        C<StackPanel>("PluginSourceExpander").IsVisible = entry.SourcePath != null;
        C<TextBlock>("PluginSourcePath").Text = entry.SourcePath;
        PrepareDetailSections(entry);
        UpdateDraftState(); UpdateTestButtons(); UpdateGrantActions(); RefreshWorkViewPresentation(); RefreshPluginActions();
        PresentationChanged?.Invoke(this, EventArgs.Empty);
    }
    private void UpdateDraftState()
    {
        PluginConfigurationDraft? draft = CurrentDraft;
        bool stale = draft != null && draft.ExpectedRevision != _catalog?.Profile.Revision;
        bool savedBuildDraft = Selected?.SavedBuildDraft is not null;
        if (_savedNoticeKey != _selectedKey || draft?.Dirty == true) _savedNoticeKey = null;
        C<TextBlock>("PluginDraftStatus").Text = Texts.T(stale ? "plugins.stale" : draft?.Dirty == true ? "plugins.draft"
            : savedBuildDraft ? "plugins.draftBuildLocked" : _savedNoticeKey != null ? "plugins.savedNextStart" : "plugins.settingsHint");
        C<TextBlock>("PluginDraftStatus").Classes.Set("workspace-error", stale);
        // The footer is an action surface for a real draft. Without one (or with an unchanged draft) it showed two disabled
        // buttons and "No changed draft is available." (Tom, 04.12.); it now stays out of the card entirely.
        bool hasDraft = draft?.HasDiscardableChanges == true || stale || savedBuildDraft || _savedNoticeKey == _selectedKey;
        C<Border>("PluginDraftFooter").IsVisible = hasDraft;
        TextBlock draftSummary = C<TextBlock>("PluginDraftSummary");
        draftSummary.Text = C<TextBlock>("PluginDraftStatus").Text;
        draftSummary.IsVisible = hasDraft;
        draftSummary.Classes.Set("workspace-error", stale);
        if (!IsLiveInventoryReady)
            SetAction("PluginSave", "plugins.early.waitLiveInventory", false);
        else
            SetAction("PluginSave", stale ? "plugins.stale" : "plugins.reason.unchanged", draft?.Dirty == true && !stale);
        C<Button>("PluginSave").Classes.Set("primary", IsLiveInventoryReady && draft?.Dirty == true && !stale);
        SetAction("PluginDiscard", "plugins.reason.noDraft", draft != null);
        ShowReasons("PluginDraftReasons", "PluginSave", "PluginDiscard");
        RefreshPluginActions();
        RefreshDraftListMarkers();
    }
    private void RenderInformation(PluginCatalogEntry entry)
    {
        StackPanel panel = C<StackPanel>("PluginInformation"); panel.Children.Clear();
        C<Expander>("PluginInfoExpander").IsVisible = entry.Description is { } description &&
            (description.Sources.Count > 0 || description.Filters.Count > 0 || description.Information.Count > 0);
        if (entry.Description == null) return;
        foreach (SourceDescription source in entry.Description.Sources)
            panel.Children.Add(Label(source.Name + ": " + PluginContentPresentation.DescribeCapabilities(source.Capabilities) + "\n" + string.Join(", ", source.HttpHosts.Select(host => host.Host + " (" + host.Purpose + ")"))));
        foreach (FilterDescription filter in entry.Description.Filters)
            panel.Children.Add(Label(filter.Name + ": " + filter.Description + "\n" + Texts.T("plugins.filterFormats", string.Join(", ", filter.SupportedMimeTypes))));
        foreach (InformationEntry info in entry.Description.Information)
            panel.Children.Add(Label(info.Label + ": " + (info.Kind == InformationKind.List ? string.Join(", ", info.Items ?? Array.Empty<string>()) : info.Value)
                + (info.AsOf is { } at ? "\n" + Texts.T("plugins.asOf", at.ToLocalTime(), info.SourceId ?? entry.PluginId) : string.Empty)));
    }
    private void RenderGrants(PluginCatalogEntry entry)
    {
        StackPanel panel = C<StackPanel>("PluginGrants"); panel.Children.Clear();
        _renderedGrantsKey = entry.Key;
        _displayedGrants = _catalog!.Profile.Grants.Where(grant => grant.PluginId == entry.PluginId).ToArray();
        foreach (FilterDescription filter in entry.Description?.Filters ?? Array.Empty<FilterDescription>())
            panel.Children.Add(Label(filter.Name + ": " + Texts.T("plugins.requiredAccess", filter.RequiredAccess) + "\n" + Texts.T("plugins.grantHint")));
        foreach (PluginGrantSnapshot grant in _catalog!.Profile.Grants.Where(grant => grant.PluginId == entry.PluginId))
        {
            panel.Children.Add(Label(grant.FilterKey + " · " + PluginGrantPresentation.Describe(grant,
                _services?.GetRuleScopes?.Invoke() ?? Array.Empty<MeowChan.Rules.MediaRuleScope>(), effective: false)));
            Button revoke = new() { Content = Texts.T("plugins.revoke"), Tag = grant };
            CommandBindings.ShowIconBeforeText(revoke, "x-circle");
            revoke.Click += async (_, _) => await CommandAsync((services, revision, token) => services.ProfileStore.SetGrantAsync(grant.PluginId, grant.FilterKey, grant.Scope, FilterDataAccess.None, revision, token));
            panel.Children.Add(revoke);
            panel.Children.Add(new SelectableTextBlock { Focusable = true, TextWrapping = TextWrapping.Wrap });
        }
        C<Expander>("PluginGrantExpander").IsVisible = entry.Description?.Filters.Count > 0;
    }
    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    // The draft footer stays pinned under the scrolling body (Save and Discard never scroll away). In a short card the reasons give up height first,
    // so the body keeps room for the primary actions (More included); the full reasons stay in the tooltip.
    private void FitPluginDraftFooter(object? sender, EventArgs e)
    {
        Grid layout = C<Grid>("PluginDetailLayout");
        Border footer = C<Border>("PluginDraftFooter");
        if (_ended || !footer.IsVisible || !layout.IsEffectivelyVisible || layout.Bounds.Height <= 0) return;
        SelectableTextBlock reasons = C<SelectableTextBlock>("PluginDraftReasons");
        double actionsHeight = C<WrapPanel>("PluginPrimaryActions").DesiredSize.Height;
        double rest = footer.DesiredSize.Height - reasons.DesiredSize.Height;
        double line = Math.Ceiling(reasons.FontSize * 1.5);
        double maximum = Math.Max(line, Math.Floor(layout.Bounds.Height - layout.RowSpacing - actionsHeight - rest));
        if (Math.Abs(maximum - reasons.MaxHeight) >= 0.5) reasons.MaxHeight = maximum;
        bool trimmed = reasons.DesiredSize.Height >= reasons.MaxHeight - 0.5 && !string.IsNullOrEmpty(reasons.Text);
        object? tip = trimmed ? reasons.Text : null;
        if (!Equals(ToolTip.GetTip(reasons), tip)) ToolTip.SetTip(reasons, tip);
    }

    internal void AttachSplitStore(Func<string, double?>? read, Func<string, double?, Task>? writeAsync)
    {
        _listSplit.Attach(read, writeAsync);
        if (!_ended) ApplyPluginSplitLayout();
    }

    private void ReloadSplitSize()
    {
        _listSplit.Reload();
        if (!_ended) ApplyPluginSplitLayout();
    }

    private void InitializeSplit()
    {
        SplitMemory.Bind(
            C<PanelResizeGrip>("PluginSplitGrip"),
            active: () => _listSplit,
            canPersist: CanPersistPluginSplit,
            availableMaximum: PluginSplitAvailableMax,
            invertDelta: () => FlowDirection == FlowDirection.RightToLeft,
            apply: ApplyPluginSplitLayout);
    }

    private double? PluginSplitAvailableMax()
    {
        Grid split = C<Grid>("PluginSplit");
        double width = split.Bounds.Width > 0 ? split.Bounds.Width : Bounds.Width;
        if (!double.IsFinite(width) || width <= 0) return null;
        double gap = split.ColumnSpacing > 0 ? split.ColumnSpacing : 16;
        return Math.Max(ListSplitSpec.Minimum, width - gap - DetailPaneMinimumWidth);
    }

    private bool CanPersistPluginSplit() =>
        !_ended && !_narrow && C<PanelResizeGrip>("PluginSplitGrip").IsVisible
        && PluginSplitAvailableMax() is double max && max > ListSplitSpec.Minimum;

    private void LocalizeSplitGrip() =>
        C<PanelResizeGrip>("PluginSplitGrip").SetText(Texts.T("plugins.split.resize"), Texts.T("split.resizeHorizontalHint"));

    private void ApplyPluginSplitLayout()
    {
        if (_ended) return;
        Grid split = C<Grid>("PluginSplit");
        Grid list = C<Grid>("PluginListPane");
        PanelResizeGrip grip = C<PanelResizeGrip>("PluginSplitGrip");
        bool spanAll = Grid.GetColumnSpan(list) > 1;
        bool wide = !_narrow;
        double spacing = wide ? (split.ColumnSpacing > 0 ? split.ColumnSpacing : 16) : 0;
        split.ColumnDefinitions[0].Width = new GridLength(wide ? _listSplit.Effective(PluginSplitAvailableMax()) : 0);
        split.ColumnDefinitions[1].MaxWidth = wide ? DetailPaneMaxWidth : double.PositiveInfinity;
        split.ColumnSpacing = spacing;
        bool showGrip = wide && list.IsVisible && !spanAll;
        if (showGrip) SplitMemory.PlaceInGap(grip, column: 0, row: 0, Orientation.Vertical, spacing);
        if (!showGrip && grip.IsFocused) FocusListOrFilter();
        grip.IsVisible = showGrip;
    }

    private void ApplyPaneVisibility()
    {
        bool hasSelection = Selected != null && Included(Selected);
        bool sources = SourceContent != null && Filter == SourcesPluginsFilter.Sources;
        Grid list = C<Grid>("PluginListPane");
        list.IsVisible = !sources && (!_narrow || !_showDetails || !hasSelection);
        bool showingSourcePlugin = ShowingSourcePluginDetails;
        C<ContentControl>("SourceContentHost").IsVisible = sources && (!_narrow || !showingSourcePlugin);
        Border detail = C<Border>("PluginDetailCard");
        detail.IsVisible = hasSelection && _showDetails;
        UpdateListEmptySpan();
        FitListTools();
        FitHeaderActions();
        C<Button>("PluginBack").IsVisible = detail.IsVisible && !list.IsVisible;
        if (showingSourcePlugin) CommandBindings.ApplyLabeled(C<Button>("PluginBack"), "sources.back", Texts.T("sources.backToSource"));
        else CommandBindings.ApplyLabeled(C<Button>("PluginBack"), "plugins.back", Texts.T("plugins.back"));
        if (_sourcePluginPaneVisible != showingSourcePlugin)
        {
            _sourcePluginPaneVisible = showingSourcePlugin;
            SourcePluginPaneChanged?.Invoke(this, EventArgs.Empty);
        }
        RenderError();
    }
    private void OnPageSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        bool ContainsFocus(Control pane) => focused != null &&
            (ReferenceEquals(focused, pane) || focused.GetVisualAncestors().Contains(pane));
        bool listHadFocus = ContainsFocus(C<Grid>("PluginListPane")) || _sourceList != null && ContainsFocus(_sourceList);
        bool detailsHadFocus = ContainsFocus(C<Border>("PluginDetailCard"));
        // Shared breakpoint for both list/detail surfaces.
        bool narrow = Bounds.Width <= NarrowPaneWidth;
        bool layoutChanged = narrow != _narrow;
        bool headerChanged = IsCompactHeader != IsCompactHeaderAt(e.PreviousSize.Width)
            || IsTightHeader != IsTightHeaderAt(e.PreviousSize.Width);
        ComboBox category = C<ComboBox>("PluginCategory");
        ComboBox status = C<ComboBox>("PluginListFilter");
        bool filterWasOpen = headerChanged && IsCompactHeader && (category.IsDropDownOpen || status.IsDropDownOpen);
        bool headerHadFocus = headerChanged && ContainsFocus(C<Grid>("PluginListTools"));
        if (filterWasOpen)
        {
            category.IsDropDownOpen = false;
            status.IsDropDownOpen = false;
        }
        if (layoutChanged) ClosePluginMenus();
        else if (headerChanged && _pluginSurfaceMenu?.PlacementTarget is Button { Name: "PluginsMoreButton" })
            ClosePluginSurfaceMenu();
        if (layoutChanged && narrow) _listSplit.CancelDrag();
        if (layoutChanged && narrow && listHadFocus) _showDetails = false;
        _narrow = narrow;
        C<Grid>("PluginSplit").ColumnSpacing = _narrow ? 0 : 16;
        Grid.SetColumn(C<Grid>("PluginListPane"), _narrow ? 1 : 0); ApplyPaneVisibility();
        if (layoutChanged) RefreshPluginActions();
        if (filterWasOpen || headerHadFocus && focused?.IsEffectivelyVisible != true)
            C<Button>("PluginsMoreButton").Focus(NavigationMethod.Tab);
        // Handoff is limited to focus that belonged to a pane that became unavailable.
        if ((listHadFocus || detailsHadFocus) && focused?.IsEffectivelyVisible != true)
        {
            if (C<Border>("PluginDetailCard").IsVisible)
            {
                if (_narrow) FocusPluginHeading();
                else
                {
                    C<TextBlock>("PluginHeading").Focusable = true;
                    C<TextBlock>("PluginHeading").Focus();
                }
            }
            else FocusListOrFilter();
        }
    }
    private void OnBackClick(object? sender, RoutedEventArgs e) => TryNavigateBack();

    private bool TryNavigateBack()
    {
        if (!C<Border>("PluginDetailCard").IsEffectivelyVisible || !CanUseLists()) return false;
        ClosePluginMenus();
        if (ShowingSourcePluginDetails) return ReturnToSourceOverview();
        _showDetails = false;
        _olderBuildsGroup = null;
        ApplyPaneVisibility();
        PluginList.SelectId(CardKey(Selected?.Key), reveal: true);
        FocusListOrFilter();
        return true;
    }
    private void OnCategoryChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        ClosePluginActionMenu(); ClosePluginSurfaceMenu(); CancelDiscardConfirmation(); _showDetails = false; _olderBuildsGroup = null;
        _bulkMarks.Clear();
        _pluginRows = null;
        RenderList();
        if (ActiveList == PluginList) PluginList.SelectId(CardKey(Selected?.Key));
        RenderDetails();
        if (Filter == SourcesPluginsFilter.Sources) SourceOverviewRequested?.Invoke(this, EventArgs.Empty);
    }
    private async void OnRefreshClick(object? sender, RoutedEventArgs e) => await RefreshAsync();
    private void OnRetryServicesClick(object? sender, RoutedEventArgs e) => OpenActions.Start(async () =>
    {
        if (_ended || _services != null) return;
        if (GetManagementServices?.Invoke() is { } services)
        {
            bool restoreFocus = C<Button>("PluginRetryServices").IsFocused;
            Attach(services);
            if (restoreFocus) FocusListOrFilter();
        }
        await RefreshAsync();
    }, "plugins.retry-services");
    private async void OnFolderClick(object? sender, RoutedEventArgs e)
    { try { if (_services != null) await ExternalLauncher.OpenAsync(_services.PluginDirectory); } catch (Exception error) { if (!_ended) ErrorFailure("plugins.error.folder", error); } }
    private void OnWatchesClick(object? sender, RoutedEventArgs e)
    { _ = ExecutePluginControlActionAsync("PluginWatches"); }
    private async void OnEnabledClick(object? sender, RoutedEventArgs e)
    { await ExecutePluginControlActionAsync("PluginEnabled"); }
    private async void OnSelectCandidateClick(object? sender, RoutedEventArgs e)
    { await ExecutePluginControlActionAsync("PluginSelectCandidate"); }
    private async void OnRollbackClick(object? sender, RoutedEventArgs e)
    { await ExecutePluginControlActionAsync("PluginRollback"); }
    private async Task<long?> CommandAsync(Func<PluginManagementServices, long, CancellationToken, Task<PluginProfileSnapshot>> command)
    {
        if (_ended || _busy || _services is not { } services || _catalog == null) return null;
        if (!IsLiveInventoryReady) { ErrorLocalized("plugins.early.waitLiveInventory"); return null; }
        (long generation, CancellationToken token) = BeginOperation();
        try
        {
            await command(services, _catalog.Profile.Revision, token);
            if (Current(generation)) await RefreshAsync(generation);
            else if (!_ended && ReferenceEquals(services, _services)) InvalidateCatalog();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { if (Current(generation)) ErrorFailure("plugins.error.change", exception); }
        finally { FinishOperation(generation); }
        return generation == _operationGeneration ? generation : null;
    }
    private void OnDiscardClick(object? sender, RoutedEventArgs e)
    { RequestDiscardSelectedDraft(); }
    // Existing raw callers (including field-validation and probe failures) keep
    // their original text. Null retains the existing explicit clear semantics.
    private void Error(string? text)
    {
        _errorState = text is null ? null : PluginErrorState.Raw(text);
        RenderError();
    }
    // An exception from a host operation: a localized sentence with the next step; the original text is only the detail.
    private void ErrorFailure(string key, Exception exception)
    {
        _errorState = PluginErrorState.Failure(key, exception.Message);
        RenderError();
    }
    private void ErrorFailure(string key, string? detail)
    {
        _errorState = PluginErrorState.Failure(key, detail);
        RenderError();
    }
    private void ErrorLocalized(string key, params object?[] arguments)
    {
        _errorState = PluginErrorState.Localized(key, arguments);
        RenderError();
    }
    private void RenderError()
    {
        string? text = _errorState?.Render();
        // The Sources filter can still show sources registered independently of the plugin inventory.
        bool servicesUnavailable = _services == null && _errorState?.Key == "plugins.unavailable"
            && (SourceContent == null || Filter != SourcesPluginsFilter.Sources);
        var state = C<WorkspaceEmptyState>("PluginServicesError");
        if (servicesUnavailable) state.Show(text!, C<Button>("PluginRetryServices"));
        state.IsVisible = servicesUnavailable;
        C<Grid>("PluginSplit").IsVisible = !servicesUnavailable;
        if (servicesUnavailable) text = null;
        TextBlock summary = C<TextBlock>("PluginPageError");
        summary.Text = text;
        string? detail = _errorState?.Detail;
        ToolTip.SetTip(summary, detail);
        AutomationProperties.SetHelpText(summary, detail ?? string.Empty);
        summary.Focusable = !string.IsNullOrEmpty(text);
        AutomationProperties.SetName(summary, text);
        C<MeowChan.Desktop.Controls.WorkspaceBanner>("PluginErrorBanner").IsVisible = !string.IsNullOrEmpty(text);
    }
    private (long Generation, CancellationToken Token) BeginOperation()
    {
        ClosePluginActionMenu();
        ClosePluginSurfaceMenu();
        CancelDiscardConfirmation();
        CancelOperation(); _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operationKey = _selectedKey;
        _busy = true; BusyChanged?.Invoke(this, EventArgs.Empty); Error(null); RenderDetails();
        return (_operationGeneration, _operation.Token);
    }
    private bool Current(long generation) => !_ended && generation == _operationGeneration && _operationKey == _selectedKey && _operation?.IsCancellationRequested == false;
    private void FinishOperation(long generation)
    {
        if (generation != _operationGeneration) return;
        _operation?.Dispose(); _operation = null; _operationKey = null; _busy = false;
        if (_ended) return;
        RenderDetails(); BusyChanged?.Invoke(this, EventArgs.Empty);
        ScheduleCatalogRefresh();
    }
    private void CancelOperation()
    {
        if (_testStatusKey == "plugins.probing") SetTestStatus(null);
        if (_catalogReadOperation == _operationGeneration) AbandonCatalogRead();
        ++_operationGeneration; _operation?.Cancel(); _operation?.Dispose(); _operation = null; _operationKey = null; _busy = false;
        C<Ursa.Controls.LoadingIcon>("PluginOperationLoading").IsLoading = false;
        C<Ursa.Controls.LoadingIcon>("PluginOperationLoading").IsVisible = false;
        ScheduleCatalogRefresh();
    }
    private bool _catalogWatchersParked;
    /// <summary>Plugin inventory/profile watchers currently installed (diagnostics and tests).</summary>
    internal int CatalogWatcherCount { get { lock (_catalogWatchSync) return _catalogWatchers.Count; } }

    internal void Deactivate()
    {
        _statusTimer.Stop(); _catalogRefreshTimer.Stop();
        InvalidateCatalogContext();
        StopCatalogWatchers(); // P-090
        _catalogWatchersParked = _services != null;
        CloseBundledRepairPreview(); ClosePluginActionMenu(); ClosePluginSurfaceMenu(); CancelDiscardConfirmation();
        CancelOperation();
        if (!_ended) RenderDetails();
    }
    internal void EndLifetime() => Dispose();

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing || _ended) return;
        CloseBundledRepairPreview();
        ClosePluginActionMenu();
        ClosePluginSurfaceMenu();
        CancelDiscardConfirmation();
        _ended = true;
        _listSplit.CancelDrag();
        IsEnabled = false;
        _statusTimer.Stop();
        _statusTimer.Tick -= OnStatusTick;
        _catalogRefreshTimer.Stop();
        _catalogRefreshTimer.Tick -= OnCatalogRefreshTick;
        StopCatalogWatchers();
        Texts.Changed -= OnLanguageChanged;
        _keyContext.Dispose();
        _lifetime.Cancel();
        CancelOperation();
        _lifetime.Dispose();
    }
}
