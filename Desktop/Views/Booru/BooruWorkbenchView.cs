using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;
using Serilog;
using SkiaSharp;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// Reusable Danbooru workbench content. All provider actions still go through the existing models.
/// The host supplies layout/chrome and calls ActivateAsync when first shown; detaching only suspends
/// the clock, not the model or its in-flight work. The host must Dispose when permanently done.
/// </summary>
internal sealed partial class BooruWorkbenchView : UserControl, IDisposable
{
    internal const string TabsName = "BooruTabs";
    internal const string ModeName = "BooruMode";
    internal const string InputName = "BooruInput";
    internal const string LocalTagsName = "BooruLocalTagSuggestions";
    internal const string LocalTagStatusName = "BooruLocalTagSuggestionStatus";
    internal const string LocalTagPrefix = "BooruLocalTagSuggestion:";
    internal const string SubmitName = "BooruSubmit";
    internal const string CancelName = "BooruCancel";
    internal const string RetryName = "BooruRetry";
    internal const string SearchHelpName = "BooruSearchHelp";
    internal const string StatusName = "BooruStatus";
    internal const string StatusIconName = "BooruStatusIcon";
    internal const string RestoredStateName = "BooruRestoredSearchState";
    internal const string PreviousName = "BooruPreviousPage";
    internal const string NextName = "BooruNextPage";
    internal const string ResultsName = "BooruResults";
    internal const string WatchersName = "BooruWatchers";
    internal const string RemoveNoteName = "BooruRemoveNote";
    internal const string LoadPrefix = "BooruLoad:";
    internal const string CancelLoadPrefix = "BooruCancelLoad:";
    internal const string RetryLoadPrefix = "BooruRetryLoad:";
    internal const string CheckPrefix = "BooruCheck:";
    internal const string PausePrefix = "BooruPause:";
    internal const string ResumePrefix = "BooruResume:";
    internal const string RemovePrefix = "BooruRemove:";
    internal const string RestartPrefix = "BooruRestart:";
    internal const string RemoveConfirmPrefix = "BooruRemoveConfirm:";
    internal const string RemoveCancelPrefix = "BooruRemoveCancel:";
    internal const string OpenPostPrefix = "BooruOpenPost:";
    internal const string CopyLinkPrefix = "BooruCopyLink:";
    internal const string WatcherOpenPrefix = "BooruWatcherOpen:";
    internal const string WatcherSearchPrefix = "BooruWatcherSearch:";
    internal const string WatcherFindingsPrefix = "BooruWatcherFindings:";
    internal const string WatcherCopyPrefix = "BooruWatcherCopy:";
    internal const string LinkNoteName = "BooruLinkNote";
    internal const string InputIssueName = "BooruInputIssue";
    internal const string NoticeName = "BooruNotice";
    internal const string WatcherNoticeName = "BooruWatcherNotice";
    internal const string ResetCooldownName = "BooruResetProviderCooldown";
    internal const string ResultTagPrefix = "BooruResultTag:";
    internal const string DetailsPrefix = "BooruResultDetails:";
    internal const string MoreTagsPrefix = "BooruResultMoreTags:";
    internal const string ShowInMediaPrefix = "BooruShowInMedia:";
    internal const string FindSimilarPrefix = "BooruFindSimilar:";
    internal const string WatcherShowInMediaPrefix = "BooruWatcherShowInMedia:";

    private readonly HashSet<string> _expandedTagPosts = new(StringComparer.Ordinal);

    private sealed class CachedBitmap(byte[] bytes, int maximumPixels, BooruResultRevision revision) : IDisposable
    {
        internal byte[] Bytes { get; } = bytes;
        internal int MaximumPixels { get; } = maximumPixels;
        internal BooruResultRevision Revision { get; } = revision;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal Bitmap? Bitmap { get; set; }
        internal long RejectedBitmapBytes { get; set; }
        internal BooruPreviewState State { get; set; } = BooruPreviewState.Loading;

        public void Dispose()
        {
            Cancellation.Cancel();
            Cancellation.Dispose();
            if (Bitmap is { } bitmap)
            {
                PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.BooruGrid);
                bitmap.Dispose();
            }
        }
    }

    private sealed class SavedTileOriginal(int maximumPixels, int maximumWidth, BooruResultRevision revision) : IDisposable
    {
        internal int MaximumPixels { get; } = maximumPixels;
        internal int MaximumWidth { get; } = maximumWidth;
        internal BooruResultRevision Revision { get; } = revision;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal Bitmap? Bitmap { get; set; }
        internal long RejectedBitmapBytes { get; set; }
        internal BooruPreviewState State { get; set; } = BooruPreviewState.Loading;

        public void Dispose()
        {
            Cancellation.Cancel();
            Cancellation.Dispose();
            if (Bitmap is { } bitmap)
            {
                PreviewPixelBudget.Shared.Withdraw(bitmap, PreviewOwner.BooruGrid);
                bitmap.Dispose();
            }
        }
    }

    private readonly record struct ThumbnailTarget(int Edge, bool Crop);

    private sealed class ResultPreview(Border frame, Image image, BooruPreviewPresentation presentation, Panel placeholderHost,
        TileLoadingSkeleton skeleton, TextBlock placeholder, ThumbnailTarget target)
    {
        internal Border Frame { get; } = frame;
        internal Image Image { get; } = image;
        internal BooruPreviewPresentation Presentation { get; } = presentation;
        internal Panel PlaceholderHost { get; } = placeholderHost;
        internal TileLoadingSkeleton Skeleton { get; } = skeleton;
        internal TextBlock Placeholder { get; } = placeholder;
        internal ThumbnailTarget Target { get; set; } = target;
        internal BooruResultRowView? Row { get; set; }
        internal bool IsInViewport { get; set; }
        internal Action<BooruPreviewTreatment>? TreatmentChanged { get; set; }

        internal void SetTreatment(BooruPreviewTreatment treatment, bool resetReveal = false)
        {
            Presentation.SetTreatment(treatment, resetReveal);
            TreatmentChanged?.Invoke(treatment);
        }
    }

    private readonly BooruWorkbenchModel _model;
    private readonly bool _ownsModel;
    private readonly bool _workspaceHeader;
    private readonly Dictionary<(BooruPostKey Post, ThumbnailTarget Target), CachedBitmap> _bitmaps = new();
    private readonly Dictionary<(BooruPostKey Post, ThumbnailTarget Target), SavedTileOriginal> _savedTileOriginals = new();
    private readonly Dictionary<BooruPostKey, ResultPreview> _resultPreviews = new();
    private Func<BooruPostKey, BooruGallerySampleLimits, CancellationToken, Task<Bitmap?>>? _decodeSavedOriginal;
    private (int Bytes, int MaximumPixels, int MaximumWidth)? _renderedGridDisplayLimits;
    private bool _bitmapsHidden;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly IDisposable _keyContextHost;

    private readonly TextBlock _title = new() { Classes = { "page-title" }, TextWrapping = TextWrapping.Wrap };
    private readonly HelpButton _searchHelp = new() { Name = SearchHelpName };
    private readonly TabControl _tabs = new() { Name = TabsName, Classes = { "booru-tabs" } };
    private readonly TabItem _watchersTab = new() { Name = WatchersTabName };
    private readonly ComboBox _mode = new() { Name = ModeName, MinWidth = 136 };
    // SearchBox keeps the draft live. Only the search commands submit it.
    private readonly SearchBox _input = new() { Name = InputName, AcceptsReturn = false };
    private readonly BooruLocalTagSuggestions _localTags = new();
    private readonly Func<BooruCatalogSnapshot?>? _readLocalTagCatalog;
    private readonly Popup _localTagPopup = new() { Placement = PlacementMode.BottomEdgeAlignedLeft, ShouldUseOverlayLayer = true };
    private readonly TextBlock _localTagTitle = new() { Classes = { "workspace-meta" } };
    private readonly TextBlock _localTagStatus = new()
    {
        Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false, Focusable = false,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
    };
    private readonly StackPanel _localTagRows = new();
    private LocalTagDraft? _localTagDraft;
    private bool _localTagRefreshQueued;
    private bool _localTagLoading;
    private BooruCatalogStore? _localTagStore;
    private int _localTagSelection = -1;
    private readonly Button _submit = new() { Name = SubmitName };
    private readonly Button _cancel = new() { Name = CancelName, IsVisible = false };
    // Keep the error visible in the status area and associated with the field through its help text.
    private readonly TextBlock _inputIssue = new() { Name = InputIssueName, Classes = { "workspace-error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Border _statusHost = new() { Name = StatusName };
    private readonly IconGlyph _statusIcon = new()
    {
        Name = StatusIconName,
        SlotSize = WorkspaceMetrics.IconNormal,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, WorkspaceMetrics.Space2, 0, 0)
    };
    private readonly TextBlock _statusText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _retry = new() { Name = RetryName, Classes = { "stretch-action" } };
    private readonly WorkspaceEmptyState _statusStack = new()
    {
        Name = "BooruSearchStatusState", HasInlineIcon = true, HorizontalAlignment = HorizontalAlignment.Stretch,
        Spacing = WorkspaceTokens.Space(8), Margin = new Thickness(0)
    };
    private readonly WorkspaceEmptyState _searchWaitState =
        WorkspaceEmptyState.Create("BooruSearchWaitState", string.Empty, iconRole: "clock");
    private BooruNoticeKind? _statusIconTone;
    private WorkspaceEmptyState _restoredState = null!;
    private readonly Border _noticeHost = new();
    internal const string NoticeBandName = "BooruNoticeBand";
    internal const string PausedNoticeName = "BooruPausedNotice";
    private readonly StackPanel _noticeBand = new() { Name = NoticeBandName, Spacing = 4, IsVisible = false };
    internal const string StateHostName = "BooruStateHost";
    private readonly ScrollViewer _stateScroll = new()
    {
        Name = "BooruStateScroll",
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        IsVisible = false
    };
    private readonly StackPanel _stateHost = new()
    {
        Name = StateHostName, Spacing = 8, MaxWidth = 560, Margin = new Thickness(24),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    private void UpdateStateScroll()
    {
        bool shown = false;
        foreach (Control child in _stateHost.Children) shown |= child.IsVisible;
        _stateScroll.IsVisible = shown;
        _stateHost.MaxWidth = _newTabState.IsVisible ? 920 : 560;
    }
    private readonly Border _pausedHost = new() { IsVisible = false };
    private readonly TextBlock _pausedText = new() { TextWrapping = TextWrapping.Wrap };
    private object? _toastedNotice;
    private (string PostId, BooruRowLoad Load, string? Code, BooruResultRevision Revision)? _toastedLoad;

    /// <summary>The host's information toast (title-less message); a confirmation of the page goes out through it, not into a line.</summary>
    internal Action<string>? ShowInfoNotice { get; set; }

    /// <summary>The band takes room only while one of its lines is shown, and then keeps 8 DIP from the results.</summary>
    private void UpdateNoticeBand()
    {
        bool shown = false;
        foreach (Control line in _noticeBand.Children) shown |= line.IsVisible;
        _noticeBand.IsVisible = shown;
        _noticeBand.Margin = new Thickness(0, shown ? 8 : 0, 0, 0);
    }
    private readonly TextBlock _noticeText = new() { Name = NoticeName, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _results = new() { Name = ResultsName, Spacing = WorkspaceTokens.Space(8) };
    private readonly TextBlock _watchersIntro = new()
    {
        Classes = { "workspace-help" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _watcherNoticeHost = new();
    private readonly TextBlock _watcherNoticeText = new()
    {
        Name = WatcherNoticeName, Opacity = 0, Height = 0, IsHitTestVisible = false, IsVisible = false
    };
    private readonly TextBlock _watcherListNotice = new() { TextWrapping = TextWrapping.Wrap };
    private readonly WorkspaceEmptyState _watchersEmpty = new() { Name = "BooruWatchersEmptyState", IsVisible = false };
    private readonly TextBlock _watchersState = new() { Classes = { WorkspaceEmptyState.TextClass } };
    private readonly Button _watchersReload = new() { Classes = { "primary" } };
    private readonly Button _resetCooldown = new()
    {
        Name = ResetCooldownName, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly StackPanel _watchers = new() { Name = WatchersName, Spacing = WorkspaceTokens.Space(8) };
    private readonly TextBlock _linkNote = new() { Name = LinkNoteName, Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };

    private (string Key, string Argument, bool Problem)? _linkNoteState;
    private ResultLinkScope? _linkNoteScope;
    private Func<bool>? _watcherLinkNoteCurrent;
    private (string Language, BooruSearchStatus Status, int Page, string? PostId, BooruListLayoutSettings List,
        int TagsShown, int HiddenTagTooltipLimit, int DecodeEdge, int PreviewBytes, int PreviewPixels)? _resultsLayout;
    private ImmutableArray<BooruResultRowView> _renderedRows;
    private BooruResultRevision _renderedResultRevision;
    private bool _renderedMediaEvidenceCurrent;
    private readonly HashSet<BooruPostKey> _visiblePreviewAttempts = new();
    // Repeat the newest status in the persistent notice lines (live regions).
    private BooruLiveMirror<(BooruRowLoad, string?)?> _loadMirror = new();
    private readonly BooruLiveMirror<BooruNotice> _watcherMirror = new(ReferenceEqualityComparer.Instance);
    private string? _confirmingId;
    // A focused control that a running command disabled; focus returns to it once it is enabled again.
    private (Panel Panel, string Name, int Card, NavigationMethod Method)? _pendingFocus;
    private string? _watchersKey;
    private (long Revision, BooruContentFilter? Filter) _renderedWatcherFindings;
    private BooruWorkbenchModel.WatcherBinding? _checkReportBinding;
    private Dictionary<string, BooruWatcherCheckReportExpander> _watcherCheckReports = new(StringComparer.Ordinal);
    // The relative times of the shown watcher cards ("next check: in 6 h", cooldown); the clock refreshes their text once a minute.
    private readonly List<Action<DateTimeOffset>> _watcherRelativeTimes = new();
    private long _watcherTimesMinute;
    private Func<BooruPostKey, Func<bool>, Task<bool>>? _showInMedia;
    private Func<BooruPostKey, bool>? _isPostSavedInMedia;
    private Func<BooruPostKey, Func<bool>, Task<bool>>? _findSimilar;
    private Func<BooruPostKey, (bool Available, string? Reason)>? _canFindSimilar;
    private bool _paused;
    private string _cooling = string.Empty;
    private bool _applying;
    private bool _rendering;
    private bool? _renderAfterCurrent;
    private bool _renderQueued;
    private bool _closed;
    private long _linkActionRevision;

    private bool _attached;
    private bool _activated;
    private Task? _initialization;

    internal BooruWorkbenchView(BooruWorkbenchServices services) : this(new BooruWorkbenchModel(services), ownsModel: true) { }

    /// <param name="buildLayout">
    /// Optional host frame factory, called once with the still-unparented Header, Body and Footer.
    /// The returned control becomes this UserControl's Content, so the view stays in the visual tree
    /// (focus, clipboard and attach/detach work in either host). The footer contains notes only.
    /// </param>
    internal BooruWorkbenchView(BooruWorkbenchModel model, bool ownsModel,
        Func<Control, Control, Control, Control>? buildLayout = null, Func<BooruCatalogSnapshot?>? readLocalTagCatalog = null,
        bool workspaceHeader = false)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _ownsModel = ownsModel;
        _workspaceHeader = workspaceHeader;
        _readLocalTagCatalog = readLocalTagCatalog;
        Name = "BooruWorkbenchView";
        AutomationProperties.SetAutomationId(_input, InputName);
        AutomationProperties.SetAutomationId(_submit, SubmitName);
        AutomationProperties.SetAutomationId(_cancel, CancelName);
        AutomationProperties.SetAutomationId(_retry, RetryName);
        AutomationProperties.SetAutomationId(_more, "BooruMore");
        // Every key of the workbench, on the Danbooru page and in its window, runs in the "booru" context (S3 P2-4): a default that a saved binding took
        // away only elsewhere (a partial yield) stays active here (EffectiveShortcutBindings.EnterKeyContext).
        _keyContextHost = MeowChan.Desktop.Controls.KeyContextHost.Install(this, _ => "booru");
        Header = BuildHeader(workspaceHeader);
        _watchersContent = BuildWatchersTab();
        _watchersContent.IsVisible = false;
        SearchContent = BuildSearchTab();
        Body = BuildBody();
        InitializeSearchTabs();
        Footer = BuildFooter();
        Content = buildLayout is null ? BuildLayout(Header, Body, Footer) : buildLayout(Header, Body, Footer);

        _model.Search.Changed += OnModelChanged;
        _model.WatchersChanged += OnModelChanged;
        Texts.Changed += OnTextsChanged;
        ShortcutService.Changed += OnModelChanged;
        _clock.Tick += OnClockTick;
        RegisterWorkViewIds();
        InitializeHitList();
        InitializePreviewPrivacy();
        Render(force: true);
    }

    internal Control Header { get; }
    internal Control Body { get; }
    internal Control Footer { get; }
    internal TabControl Tabs => _tabs;
    internal Control SearchContent { get; }
    internal string TitleText { get; private set; } = string.Empty;
    internal event Action? ChromeChanged;
    internal bool IsModeDropDownOpen => _mode.IsDropDownOpen || _sourcePicker.IsDropDownOpen;

    // An unframed embedded host gets the same content, without dialog/window chrome or a Close action.
    private static Control BuildLayout(Control header, Control body, Control footer)
    {
        Grid layout = new() { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        layout.Children.Add(header);
        ScrollViewer scroll = new()
        {
            Name = "BooruWorkbenchScroll", Content = body,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 1); layout.Children.Add(scroll);
        Grid.SetRow(footer, 2); layout.Children.Add(footer);
        return layout;
    }

    /// <summary>
    /// First-show hook (UI thread). Reads the stored watcher list once, focuses the query, and enables
    /// the render-only clock while attached.
    /// </summary>
    internal Task ActivateAsync()
    {
        if (_closed) return Task.CompletedTask;
        _activated = true;
        if (_attached)
        {
            _clock.Start();
            Render(force: false);
        }
        FocusSearchInput();
        return _initialization ??= _model.InitializeAsync();
    }

    internal void FocusSearchInput()
    {
        if (!_closed) _input.Focus();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_closed || _attached) return;
        _attached = true;
        SetSuggestionStore(LocalTagSession?.LocalMediaCatalog);
        foreach (var source in _model.Sources) source.Queue.LocalStatesChanged += OnSuggestionEvidenceChanged;
        LayoutUpdated += OnListLayoutUpdated;
        LayoutUpdated += OnClockLayoutUpdated;
        AttachGridPreviewLayout();
        // Keep subscriptions through transient detaches: late results remain in the model and are
        // rendered here too, even if their queued notification ran while no host was attached.
        Render(force: true);
        if (_activated) _clock.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachSuggestionEvents();
        DismissSearchPopups();
        _clock.Stop();
        _clockParked = false;
        LayoutUpdated -= OnClockLayoutUpdated;
        DismissResultViewer();
        LayoutUpdated -= OnListLayoutUpdated;
        DetachGridPreviewLayout();
        base.OnDetachedFromVisualTree(e);
    }

    internal BooruWorkbenchModel Model => _model;

    // The shell owns navigation; this callback never selects or authorizes a build itself.
    internal Func<Task>? ReviewCurrentBuild { get; set; }

    /// <summary>Host navigation to the local media entry of an already saved post. The callback never performs provider I/O.</summary>
    internal Func<BooruPostKey, Func<bool>, Task<bool>>? ShowInMedia
    {
        get => _showInMedia;
        set
        {
            _showInMedia = value;
            // Replacing the host callback retires a pending navigation even when the host has not
            // disposed the view yet (for example during a profile/service handover).
            Interlocked.Increment(ref _linkActionRevision);
            Render(force: true);
        }
    }

    /// <summary>E2: how many source tag chips a result shows before "+N more" (the setting, read at each render); the default without a host.</summary>
    internal Func<int>? ResultTagsShown { get; set; }
    private Config? _listProfile;
    private BooruListLayoutSettings ListLayout => _listProfile?.BooruListLayout ?? BooruListLayoutSettings.Default;
    private int HiddenTagTooltipLimit => _listProfile?.BooruHiddenTagTooltipLimit ?? Config.BooruHiddenTagTooltipLimitDefault;

    internal void ApplyListProfile(Config config)
    {
        _listProfile = config;
        if (MediaSidebarSettings is null)
        {
            ApplySidebarSectionPreferences(config);
        }
        foreach (SearchTabControl tab in _searchItems.Values) ApplyTabWidth(tab.Item);
        ApplyTabWidth(_watchersTab);
    }

    private int TagsShown() => Math.Clamp(ResultTagsShown?.Invoke() ?? _listProfile?.BooruResultTagsShown ?? MeowChan.Config.BooruResultTagsShownDefault,
        MeowChan.Config.BooruResultTagsShownMinimum, MeowChan.Config.BooruResultTagsShownMaximum);

    /// <summary>Passive local predicate for a saved post with the given source and instance.</summary>
    internal Func<BooruPostKey, bool>? IsPostSavedInMedia
    {
        get => _isPostSavedInMedia;
        set { _isPostSavedInMedia = value; Render(force: true); }
    }

    /// <summary>Opens local similarity results for an already saved provider post. Never performs provider I/O.</summary>
    internal Func<BooruPostKey, Func<bool>, Task<bool>>? FindSimilar
    {
        get => _findSimilar;
        set
        {
            _findSimilar = value;
            Interlocked.Increment(ref _linkActionRevision);
            Render(force: true);
        }
    }

    /// <summary>Passive local eligibility probe for similarity search on a saved provider post.</summary>
    internal Func<BooruPostKey, (bool Available, string? Reason)>? CanFindSimilar
    {
        get => _canFindSimilar;
        set { _canFindSimilar = value; Render(force: true); }
    }

    /// <summary>
    /// Puts a query into the active search tab and brings it forward. The field itself is set (not only the
    /// model), because a field that has not been laid out yet would otherwise report its initial empty text back and erase the
    /// query. Nothing is requested.
    /// </summary>
    internal void ShowQuery(string query)
    {
        if (_closed) return;
        _tabs.SelectedItem = ActiveSearchItem;
        _model.Search.SetMode(BooruInputMode.Tags);
        _input.Text = query;
        _model.Search.SetInput(query);
        _input.Focus();
        _input.CaretIndex = query.Length;
    }

    // ---- construction ------------------------------------------------------------------------------

    internal Action? EditContent { get; set; }
    internal Func<IBooruSearchPort, bool>? CanNavigateWatcher { get; set; }
    internal Func<IBooruSearchPort, string, bool>? ShowWatcherFindings { get; set; }

    private Control BuildHeader(bool workspaceHeader)
    {
        _searchHelp.Source = () => IsWatchersTabSelected ? BuildWatcherHelp() : BuildSearchHelp(_model.Search.View);
        // The button activates the watcher tab, also when it is already open; closing is the tab's ×.
        _openWatchers.Click += (_, _) =>
        {
            if (!ReferenceEquals(_tabs.SelectedItem, _watchersTab)) ShowWatchers();
        };
        _tabLimitHost.Child = _tabLimitText;
        AutomationProperties.SetLiveSetting(_tabLimitText, AutomationLiveSetting.Polite);
        _title.Height = 0;
        _title.Opacity = 0;
        _title.IsHitTestVisible = false;
        AutomationProperties.SetHeadingLevel(_title, 1);
        AutomationProperties.SetAccessibilityView(_title, AccessibilityView.Content);
        if (workspaceHeader) AutomationProperties.SetName(this, Texts.T("nav.booru"));

        AutomationProperties.SetAutomationId(_localTagStatus, LocalTagStatusName);
        AutomationProperties.SetLiveSetting(_localTagStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_inputIssue, AutomationLiveSetting.Polite);
        return BuildToolbarHeader();
    }

    private Control BuildBody() => new Grid
    {
        [!Panel.BackgroundProperty] = new DynamicResourceExtension("Workspace.Panel"),
        Children = { SearchContent, _watchersContent }
    };

    private Control BuildFooter()
    {
        AutomationProperties.SetAutomationId(_linkNote, LinkNoteName);
        AutomationProperties.SetLiveSetting(_linkNote, AutomationLiveSetting.Polite);
        return new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = WorkspaceTokens.Space(4), Children = { _tabLimitHost, _linkNote } };
    }

    private Control BuildSearchTab()
    {
        AutomationProperties.SetAutomationId(_input, InputName);
        AutomationProperties.SetAutomationId(_submit, SubmitName);
        AutomationProperties.SetAutomationId(_mode, ModeName);
        _mode.SelectionChanged += (_, _) =>
        {
            if (_applying || _mode.SelectedItem is not ComboBoxItem { Tag: BooruInputMode mode }) return;
            DismissActionMenus();
            _model.Search.SetMode(mode);
        };
        // SearchBox raises this synchronously, so closing can capture the latest keystroke.
        _input.QueryChanged += (_, _) =>
        {
            if (_applying) return;
            DismissActionMenus();
            _model.Search.SetInput(_input.Text);
            QueueLocalTags();
        };
        _input.LostFocus += (_, _) => DismissLocalTags();
        _input.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.CaretIndexProperty && change.Property != TextBox.SelectionStartProperty
                && change.Property != TextBox.SelectionEndProperty) return;
            if (_localTagDraft is { } draft && !AtDraftEnd(draft.Text)) DismissLocalTags();
        };
        _input.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.Handled || ShortcutServiceCapturing() || !IsCurrentSearchSurface()) return;
            if (_input.IsComposing && e.Key == Key.Enter) return;
            if (HandleLocalTagKey(e)) { e.Handled = true; return; }
            EffectiveShortcutBindings bindings = ShortcutService.Current;
            bool alternate = MatchesSearchShortcut(e, AlternateSubmitCommand, bindings);
            if (!alternate && !MatchesSearchShortcut(e, SubmitCommand, bindings)) return;
            DismissLocalTags();
            e.Handled = true;
            await SubmitSearchAsync(alternate);
        }, RoutingStrategies.Tunnel);
        CommandBindings.EnsureIconBeforeText(_retry, CardMenuIcons.Retry);
        _submit.Click += async (_, _) =>
        {
            DismissLocalTags();
            await SubmitSearchAsync();
        };
        _cancel.Click += (_, _) => { if (IsCurrentSearchSurface()) _model.Search.Cancel(); };
        _retry.Click += async (_, _) => await RetrySearchAsync();

        Grid.SetColumn(_statusText, 1);
        Grid statusMessage = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = WorkspaceTokens.Space(8),
            Children = { _statusIcon, _statusText }
        };
        _statusStack.Children.Add(statusMessage);
        _statusStack.Children.Add(_retry);
        _searchWaitState.IsVisible = false;
        WireSearchAccount(_statusStack);
        // The repair route's actions sit under the status text, left-aligned like "Create watcher"; they never stretch across the box.
        WireRepair(_searchRepair, _statusStack);
        _statusHost.Child = _statusStack;
        AutomationProperties.SetLiveSetting(_statusText, AutomationLiveSetting.Polite);

        InitializePager();

        _noticeHost.Child = _noticeText;
        AutomationProperties.SetLiveSetting(_noticeText, AutomationLiveSetting.Polite);

        BuildResultSlots();
        // The notice band sits below the results and takes space while a notice, bulk progress or the privacy hint is visible.
        _pausedHost.Child = _pausedText;
        AutomationProperties.SetAutomationId(_pausedText, PausedNoticeName);
        AutomationProperties.SetLiveSetting(_pausedText, AutomationLiveSetting.Polite);
        _noticeBand.Children.AddRange([_inputIssue, _noticeHost, _pausedHost, BuildBulkStatus(), _previewPrivacyHint]);
        // The states of the search (a new tab, an error, a disabled source or a plugin repair) stand centred in the results area;
        // toolbar row 2 keeps its slots meanwhile. Wrapping in a vertical ScrollViewer preserves centering when content fits
        // and prevents clipping when many sources are listed in a short or narrow window.
        _stateHost.Children.AddRange([BuildDisabledSourcePanel(), _statusHost, _searchWaitState, BuildNewTabState(), BuildRestoredSearchState()]);
        AutomationProperties.SetAutomationId(_stateHost, _stateHost.Name);
        foreach (Control stateChild in _stateHost.Children)
            stateChild.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) UpdateStateScroll(); };
        _stateScroll.Content = _stateHost;
        UpdateStateScroll();
        foreach (Control line in _noticeBand.Children)
            line.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) UpdateNoticeBand(); };
        AutomationProperties.SetAutomationId(_noticeBand, _noticeBand.Name);
        Grid.SetIsSharedSizeScope(_results, true);
        AutomationProperties.SetAutomationId(_resultScroll, _resultScroll.Name);
        _resultScroll.Content = _results;
        Grid hits = new() { RowDefinitions = new RowDefinitions("*,Auto"), Children = { _resultScroll, BuildEmptySearchResults(), _stateScroll } };
        Grid.SetRow(_noticeBand, 1);
        hits.Children.Add(_noticeBand);
        UpdateNoticeBand();
        // The result tools live in row 2 of the toolbar now: the hits and the Details panel start right under it.
        Grid layout = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,0,0"),
            RowDefinitions = new RowDefinitions("*"),
            Children = { hits }
        };
        InstallMediaSidebar(layout, hits);
        return layout;
    }

    private sealed record LocalTagDraft(string Text, int PrefixStart, int Limit, int? TabId, BooruLocalTagSuggestions.Scope Scope);

    private Popup BuildLocalTagPopup()
    {
        _localTagPopup.PlacementTarget = _input;
        // Keyboard-selected suggestion rows carry Button.primary (accent fill): keep the right-aligned count readable in Light, Dark and High Contrast.
        _localTagRows.Styles.Add(new Style(selector => selector.OfType<Button>().Class("primary").Descendant().OfType<TextBlock>().Class("workspace-meta"))
        {
            Setters = { new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("Workspace.OnAccent")) }
        });
        Border surface = new()
        {
            Padding = new Thickness(8),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("AutoCompleteBoxPopupBackground"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("AutoCompleteBoxPopupBorderBrush"),
            [!Border.BorderThicknessProperty] = new DynamicResourceExtension("AutoCompleteBoxPopupBorderThickness"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("AutoCompleteBoxPopupCornerRadius"),
            [!Border.BoxShadowProperty] = new DynamicResourceExtension("AutoCompleteBoxPopupBoxShadow"),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { _localTagTitle, new ScrollViewer { MaxHeight = 240, Content = _localTagRows } }
            }
        };
        AutomationProperties.SetAutomationId(surface, LocalTagsName);
        _localTagPopup.Child = surface;
        return _localTagPopup;
    }

    private DesktopSessionHost? LocalTagSession => (TopLevel.GetTopLevel(this) as MainWindow)?.SessionHost;

    private bool AtDraftEnd(string text) => _input.CaretIndex == text.Length && _input.SelectionStart == _input.SelectionEnd;

    private LocalTagDraft? ReadLocalTagDraft(BooruSearchView view)
    {
        int limit = LocalTagSession?.Config.BooruLocalTagSuggestionCount
            ?? _listProfile?.BooruLocalTagSuggestionCount ?? Config.BooruLocalTagSuggestionDefault;
        if (_closed || !_input.IsKeyboardFocusWithin || !_input.IsEffectivelyVisible || _input.IsComposing
            || view.Mode != BooruInputMode.Tags || view.Parsed.Kind == BooruInputKind.Post || limit <= 0
            || _input.Text is not { Length: > 0 } text || !AtDraftEnd(text)) return null;
        int start = BooruLocalTagSuggestions.PrefixStart(text);
        if (start == text.Length || text.AsSpan(start).Contains(':')) return null;

        BooruWorkbenchServices? source = _model.Sources.FirstOrDefault(source =>
            source.Search.ProviderId == view.ProviderId && source.Search.InstanceId == view.InstanceId);
        return source is null ? null : new LocalTagDraft(text, start, limit, SearchTabs.ActiveId,
            new(view.ProviderId, view.InstanceId, source.Source?.BooruProfile, source.Content?.Snapshot.Filter));
    }

    private void OnSuggestionEvidenceChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_closed && _attached && _localTagDraft != null) QueueLocalTags();
    }, DispatcherPriority.Send);

    private void SetSuggestionStore(BooruCatalogStore? store)
    {
        if (ReferenceEquals(_localTagStore, store)) return;
        if (_localTagStore is { } previous)
        {
            previous.LocalRatingChanged -= OnSuggestionEvidenceChanged;
            previous.ObservedPageStarted -= OnSuggestionEvidenceChanged;
        }
        _localTagStore = store;
        if (store is not null)
        {
            store.LocalRatingChanged += OnSuggestionEvidenceChanged;
            store.ObservedPageStarted += OnSuggestionEvidenceChanged;
        }
    }

    private void DetachSuggestionEvents()
    {
        if (!_attached) return;
        _attached = false;
        SetSuggestionStore(null);
        foreach (var source in _model.Sources) source.Queue.LocalStatesChanged -= OnSuggestionEvidenceChanged;
    }

    private void QueueLocalTags()
    {
        DismissLocalTags();
        if (_localTagRefreshQueued) return;
        _localTagRefreshQueued = true;
        // Text changes can precede the caret update inside TextBox.
        Dispatcher.UIThread.Post(() =>
        {
            _localTagRefreshQueued = false;
            if (_closed) return;
            Func<BooruCatalogSnapshot?>? read = _readLocalTagCatalog;
            if (read is null && LocalTagSession is { } session) read = session.ReadBooruCatalog;
            if (read is null || ReadLocalTagDraft(_model.Search.View) is not { } draft) return;
            _localTagDraft = draft;
            if (!_localTagLoading) OpenActions.Start(() => LoadLocalTagsAsync(read), "booru.local-tags.suggest");
        }, DispatcherPriority.Input);
    }

    private async Task LoadLocalTagsAsync(Func<BooruCatalogSnapshot?> read)
    {
        _localTagLoading = true;
        try
        {
            // Coalesce edits made during a catalog read. Only the latest draft may publish rows.
            while (_localTagDraft is { } draft)
            {
                BooruCatalogSnapshot? catalog = null;
                BooruLocalTagSuggestions.Suggestion[] tags = await _localTags.FindAsync(() => catalog = read(), draft.Scope,
                    draft.Text[draft.PrefixStart..], draft.Limit);
                if (!ReferenceEquals(draft, _localTagDraft)) continue;
                if (tags.Length == 0 || draft != ReadLocalTagDraft(_model.Search.View)) DismissLocalTags();
                else
                {
                    if (_attached && catalog?.SourceStore is { } store) SetSuggestionStore(store);
                    // This is the exact snapshot read by the worker. Validate its live revisions here,
                    // after the await, without issuing a second catalog read on the dispatcher.
                    if (!_localTags.IsCurrent(catalog)) QueueLocalTags();
                    else ShowLocalTags(draft, tags);
                }
                break;
            }
        }
        finally { _localTagLoading = false; }
    }

    private void ShowLocalTags(LocalTagDraft draft, BooruLocalTagSuggestions.Suggestion[] tags)
    {
        string title = Texts.T("booru.suggest.local");
        _localTagTitle.Text = title;
        AutomationProperties.SetName(_localTagPopup.Child!, title);
        foreach (BooruLocalTagSuggestions.Suggestion tag in tags)
        {
            string count = Texts.T("booru.suggest.posts", tag.Posts);
            Button row = new()
            {
                Focusable = false,
                IsTabStop = false,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new DockPanel
                {
                    Children =
                    {
                        new TextBlock { Text = count, Classes = { "workspace-meta", "tnum" }, [DockPanel.DockProperty] = Dock.Right },
                        WorkspaceChips.CreateSourceTag(tag.Name, tag.Category, compact: true)
                    }
                }
            };
            AutomationProperties.SetAutomationId(row, LocalTagPrefix + tag.Name);
            string label = string.Join(", ", tag.Name, BooruText.TagCategory((BooruTagCategory)tag.Category), count);
            AutomationProperties.SetName(row, label);
            ToolTip.SetTip(row, label);
            row.Click += (_, _) => CompleteLocalTag(draft, tag.Name);
            _localTagRows.Children.Add(row);
        }
        _localTagPopup.Child!.Width = _input.Bounds.Width;
        _localTagPopup.IsOpen = true;
    }

    private bool HandleLocalTagKey(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || _input.IsComposing || _localTagDraft is not { } draft) return false;
        if (draft != ReadLocalTagDraft(_model.Search.View)) { DismissLocalTags(); return false; }
        if (e.Key == Key.Escape) { DismissLocalTags(); return true; }
        if (!_localTagPopup.IsOpen) return false;
        if (e.Key is Key.Down or Key.Up)
        {
            int last = _localTagRows.Children.Count - 1;
            if (_localTagSelection >= 0) _localTagRows.Children[_localTagSelection].Classes.Remove("primary");
            // Up from the first row returns to the raw text (no selection) instead of sticking on row 0.
            _localTagSelection = e.Key == Key.Down ? Math.Min(_localTagSelection + 1, last)
                : _localTagSelection < 0 ? last : _localTagSelection - 1;
            if (_localTagSelection >= 0)
            {
                Control selected = _localTagRows.Children[_localTagSelection];
                selected.Classes.Add("primary");
                selected.BringIntoView();
                _localTagStatus.Text = AutomationProperties.GetName(selected);
            }
            else _localTagStatus.Text = draft.Text;
            return true;
        }
        // Tab and Enter take a suggestion only after the user actively chose one; otherwise Tab moves on normally.
        if (e.Key is Key.Tab or Key.Enter && _localTagSelection >= 0)
        {
            CommandBindings.InvokeAction(_localTagRows.Children[_localTagSelection]);
            return true;
        }
        return false;
    }

    private void CompleteLocalTag(LocalTagDraft draft, string tag)
    {
        if (!ReferenceEquals(draft, _localTagDraft) || draft != ReadLocalTagDraft(_model.Search.View)) return;
        var latest = _readLocalTagCatalog != null ? _readLocalTagCatalog() : LocalTagSession?.ReadBooruCatalog();
        if (!_localTags.IsCurrent(latest)) { QueueLocalTags(); return; }
        DismissLocalTags();
        string text = draft.Text[..draft.PrefixStart] + tag;
        _input.SetTextSilently(text);
        _input.CaretIndex = text.Length;
        _model.Search.SetInput(text);
    }

    private void DismissLocalTags()
    {
        _localTagDraft = null;
        _localTagSelection = -1;
        _localTagPopup.IsOpen = false;
        _localTagRows.Children.Clear();
        _localTagStatus.Text = null;
    }

    internal const string CatalogStorageName = "BooruCatalogStorage";
    internal const string WatcherAccountPrefix = "BooruWatcherAccount:";
    private bool _watcherSessionPaused;
    private BooruAccountScope? _renderedWatcherAccountScope;
    private readonly TextBlock _watcherSessionPause = new()
    {
        Name = "BooruWatcherSessionPause",
        Classes = { "workspace-meta" },
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false
    };

    internal Func<BooruWorkbenchServices, (BooruAccountScope? Scope, string? GrantProblem, string? CheckProblem)>? ResolveWatcherAccount { get; set; }
    internal Action<BooruAccountScope, Func<bool>>? OpenWatcherAccount { get; set; }

    internal void RefreshWatcherPresentation() => OnModelChanged();

    internal void SetWatcherSessionPaused(bool paused)
    {
        if (_watcherSessionPaused == paused) return;
        _watcherSessionPaused = paused;
        RefreshWatcherPresentation();
    }

    // Shown from 75 % of the configured catalog limit on (S2); the text names the setting that raises it.
    private readonly Border _storageHost = new() { Name = CatalogStorageName, IsVisible = false };
    private readonly TextBlock _storageText = new() { TextWrapping = TextWrapping.Wrap };

    private Control BuildWatchersTab()
    {
        _storageHost.Child = _storageText;
        AutomationProperties.SetLiveSetting(_storageText, AutomationLiveSetting.Polite);
        _watcherNoticeHost.Child = _watcherListNotice;
        AutomationProperties.SetAccessibilityView(_watcherListNotice, AccessibilityView.Raw);
        AutomationProperties.SetLiveSetting(_watcherNoticeText, AutomationLiveSetting.Polite);
        CommandBindings.EnsureIconBeforeText(_watchersReload, CardMenuIcons.Retry);
        CommandBindings.EnsureIconBeforeText(_resetCooldown, "skip-forward", wrapLabel: true);
        _resetCooldown[!MaxWidthProperty] = new DynamicResourceExtension("Workspace.Form.ValueColumn");
        _watchersReload.HorizontalAlignment = HorizontalAlignment.Center;
        ToolTip.SetShowOnDisabled(_resetCooldown, true);
        ViewportToolTip.OpenAbove(_resetCooldown);
        _watchersReload.Click += async (_, _) =>
        {
            if (_watchersReload.IsFocused) _watchersTab.Focus(WorkspaceFocusInput.ForTransfer(_watchersReload));
            await DisplayedWatchers.RefreshAsync();
        };
        _resetCooldown.Click += async (_, _) => await DisplayedWatchers.ResetProviderCooldownAsync();
        Grid header = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceTokens.Space(16),
            Children = { _watchersIntro, _resetCooldown }
        };
        Grid.SetColumn(_resetCooldown, 1);
        StackPanel tab = new() { Spacing = WorkspaceTokens.Space(8) };
        if (!_workspaceHeader) tab.Margin = new Thickness(0, WorkspaceTokens.Space(12), 0, 0);
        tab.Children.Add(header);
        // The same repair route as on the Search tab: watcher checks fail the same way while the build mismatches.
        tab.Children.Add(BuildWatcherRepair());
        tab.Children.Add(_watcherNoticeHost);
        tab.Children.Add(_watcherSessionPause);
        tab.Children.Add(_storageHost);
        var scroll = new ScrollViewer
        {
            Content = _watchers, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        _watchersEmpty.Children.Add(_watchersState);
        _watchersEmpty.Children.Add(_watchersReload);
        var viewport = new Panel { Children = { scroll, _watchersEmpty } };
        Grid.SetRow(viewport, 1);
        return new Grid
        {
            RowDefinitions = new("Auto,*"),
            RowSpacing = WorkspaceTokens.Space(8),
            Children = { tab, viewport, _watcherNoticeText }
        };
    }

    private static bool ShortcutServiceCapturing() => MeowChan.Desktop.Commands.ShortcutService.IsCapturing;

    // ---- events ---------------------------------------------------------------------------------------

    private void OnModelChanged()
    {
        if (_closed) return;
        lock (this)
        {
            if (_renderQueued) return;
            _renderQueued = true;
        }
        // Model notifications can arrive from background requests. Queue on this view's dispatcher.
        Dispatcher.Post(() =>
        {
            lock (this) _renderQueued = false;
            if (!_closed) Render(force: false);
        }, DispatcherPriority.Send);
    }

    private void OnTextsChanged(object? sender, EventArgs e) => Dispatcher.Post(() =>
    {
        if (_closed) return;
        DismissSearchPopups();
        foreach (SearchTabControl tab in _searchItems.Values) tab.CloseMenu();
        Render(force: true);
    });

    /// <summary>A pause or cooldown that ran out only re-renders the controls; it never sends anything.</summary>
    // P-090: the clock only renders cooldown and pause changes someone can see. A hidden page (another workspace page,
    // the tray or a minimized window) parks it at the next tick instead of waking every second; the first layout pass
    // after the page is shown again restarts it and catches up once.
    private bool _clockParked;

    /// <summary>Clock ticks that compared watcher state (diagnostics and tests). Parked ticks do not count.</summary>
    internal int ClockWorkTicks { get; private set; }

    internal bool ClockRunning => _clock.IsEnabled;

    private bool ClockSurfaceShown => IsEffectivelyVisible
        && TopLevel.GetTopLevel(this) is { IsVisible: true } top && top is not Window { WindowState: WindowState.Minimized };

    private void OnClockLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_clockParked || _closed || !_attached || !_activated || !ClockSurfaceShown) return;
        _clockParked = false;
        _clock.Start();
        OnClockTick(null, EventArgs.Empty);
    }

    private void OnClockTick(object? sender, EventArgs e)
    {
        if (_closed) return;
        if (!ClockSurfaceShown)
        {
            _clock.Stop();
            _clockParked = true;
            return;
        }
        ClockWorkTicks++;
        BooruWatcherListModel watchers = DisplayedWatchers;
        bool paused = _model.Search.IsPaused;
        string cooling = string.Join('|', watchers.View.Rows.Where(row => watchers.ActiveCooldown(row.Watcher) is not null).Select(row => row.WatcherId));
        if (paused != _paused || cooling != _cooling) Render(force: true);
        // Relative times age with the clock: refresh only their text once a minute, so focus and expanded reports stay put.
        DateTimeOffset now = _model.Services.Clock.GetUtcNow();
        long minute = now.Ticks / TimeSpan.TicksPerMinute;
        if (minute == _watcherTimesMinute) return;
        _watcherTimesMinute = minute;
        foreach (Action<DateTimeOffset> refresh in _watcherRelativeTimes) refresh(now);
    }

    /// <summary>Clears only the draft field; never submits, retries or cancels a running search.</summary>
    internal bool TryClearQuery()
    {
        if (_closed || !_input.HasText) return false;
        _input.ClearAndFocus();
        _model.Search.SetInput(_input.Text);
        return true;
    }

    /// <summary>The safe Escape answer while the watcher tab has an open removal question.</summary>
    internal bool TryCancelRemoval()
    {
        if (_closed || !ReferenceEquals(_tabs.SelectedItem, _watchersTab)
            || DisplayedWatchers.View.Rows.FirstOrDefault(row => row.ConfirmingRemoval) is not { } asking) return false;
        DisplayedWatchers.CancelRemoval(asking.WatcherId);
        return true;
    }

    // ---- render ---------------------------------------------------------------------------------------

    private void Render(bool force)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Post(() => Render(force), DispatcherPriority.Send);
            return;
        }
        if (_closed) return;
        // Closing a popup or moving focus can run another notification during a tree change.
        if (_rendering)
        {
            _renderAfterCurrent = force || _renderAfterCurrent == true;
            return;
        }
        _rendering = true;
        bool wasApplying = _applying;
        _applying = true;
        try
        {
            BooruSearchView search = _model.Search.View;
            BooruWorkbenchModel.WatcherBinding watcherBinding = DisplayedWatcherBinding;
            BooruWatcherListView watchers = watcherBinding.List.View;
            RenderChrome();
            RenderSearch(search, force);
            RenderWatchers(watcherBinding, watchers, force);
            RenderSearchTabs(search, watchers);
            QueueTabScroll(search);
            RefreshWorkViewPresentation();
        }
        finally
        {
            _applying = wasApplying;
            _rendering = false;
            if (_renderAfterCurrent is { } pendingForce)
            {
                _renderAfterCurrent = null;
                Dispatcher.Post(() => Render(pendingForce), DispatcherPriority.Send);
            }
        }
    }

    private void RenderChrome()
    {
        // The title names the binding the shown tab uses (the same one the watcher intro names) and follows a source switch on
        // the next render; without a usable active source it shows the neutral page name instead of a raw id or hard-coded provider.
        bool watchersShown = ReferenceEquals(_tabs.SelectedItem, _watchersTab);
        BooruSearchView titleView = _model.Search.View;
        string pageName = Texts.T("nav.booru");
        TitleText = BooruWorkbenchModel.TitleSourceName(watchersShown, DisplayedWatcherBinding.Source.ProviderName,
            titleView.ProviderName, _model.Search.IsBound(titleView)) ?? pageName;
        _title.Text = pageName;
        AutomationProperties.SetName(this, pageName);
        AutomationProperties.SetName(_tabs, Texts.T("booru.tabs.searchTabs"));
        RenderPreviewPrivacyButton();
        if ((_linkNoteScope is { } scope && !IsCurrentResultLink(scope)) || _watcherLinkNoteCurrent?.Invoke() == false)
        {
            _linkNoteScope = null;
            _watcherLinkNoteCurrent = null;
            _linkNoteState = null;
        }
        _linkNote.IsVisible = _linkNoteState is not null;
        Footer.IsVisible = _linkNote.IsVisible || _tabLimitHost.IsVisible;
        _linkNote.Text = _linkNoteState is { } note ? Texts.T(note.Key, note.Argument) : string.Empty;
        _linkNote.Classes.Set("workspace-error", _linkNoteState is { Problem: true });
        ChromeChanged?.Invoke();
    }

    private void RenderSearch(BooruSearchView view, bool force)
    {
        BooruSearchModel model = _model.Search;
        bool paused = model.IsPaused;
        _paused = paused;

        // The closed combo caches its selected label, so replace its items when their translations change.
        string tagsLabel = Texts.T("booru.ui.mode.tags");
        string postLabel = Texts.T("booru.ui.mode.post");
        if (_mode.ItemsSource is not ComboBoxItem[] modes || modes[0].Content as string != tagsLabel || modes[1].Content as string != postLabel)
        {
            modes = [new ComboBoxItem { Tag = BooruInputMode.Tags, Content = tagsLabel },
                     new ComboBoxItem { Tag = BooruInputMode.Post, Content = postLabel }];
            _mode.ItemsSource = modes;
            // A long translation ("Ссылка или ID публикации") that the narrow toolbar squeezes ends in an ellipsis instead of being cut mid-letter;
            // the open list and the tooltip carry the full text.
            _mode.SelectionBoxItemTemplate = new FuncDataTemplate<object>((value, _) => new TrimTipTextBlock
            {
                Text = (value as ComboBoxItem)?.Content as string ?? value?.ToString(), VerticalAlignment = VerticalAlignment.Center
            });
        }
        ComboBoxItem selected = modes[view.Mode == BooruInputMode.Post ? 1 : 0];
        if (!ReferenceEquals(_mode.SelectedItem, selected)) _mode.SelectedItem = selected;
        AutomationProperties.SetName(_mode, Texts.T("booru.ui.mode.label"));
        ToolTip.SetTip(_mode, selected.Content as string);
        RenderSourcePicker(view);
        if (_input.Text != view.Input) _input.Text = view.Input;
        if (_localTagDraft is { } draft && draft != ReadLocalTagDraft(view)) DismissLocalTags();
        _input.PlaceholderText = Texts.T(view.Mode == BooruInputMode.Post ? "booru.ui.input.placeholder.post" : "booru.ui.input.placeholder.tags");
        AutomationProperties.SetName(_input, Texts.T("booru.ui.input.label"));
        bool invalid = view.Parsed.Kind == BooruInputKind.Invalid;
        _input.Classes.Set("workspace-invalid", invalid);
        string issue = invalid ? BooruText.Issue(view.Parsed.Issue) : string.Empty;
        _inputIssue.Text = issue;
        _inputIssue.IsVisible = invalid && !IsWatchersTabSelected;

        RenderSearchActions(view);
        RenderSearchToolbar(view);
        string cancel = Texts.T("booru.ui.cancel");
        SetSearchCaption(_cancelLabel, cancel);
        AutomationProperties.SetName(_cancel, cancel);
        ToolTip.SetTip(_cancel, cancel);
        _submit.Classes.Set("primary", view.ExecutedQuery is null && view.ExecutedPostId is null && view.Status == BooruSearchStatus.Idle);

        string? executedSearch = ExecutedSearchText(view);
        string? draftSearch = DraftSearchText(view);
        string help = string.Join(Environment.NewLine, new[]
        {
            issue, executedSearch, draftSearch,
            view.Mode == BooruInputMode.Tags ? QueryHint(view) : null,
            view.HasContentRules ? null : Texts.T("booru.ui.noFilterNote")
        }.Where(text => !string.IsNullOrEmpty(text)));
        string? draftComparison = executedSearch is not null && draftSearch is not null
            ? executedSearch + Environment.NewLine + draftSearch : null;
        ToolTip.SetTip(_input, invalid ? issue : draftComparison);
        AutomationProperties.SetHelpText(_input, help);
        _searchHelp.Refresh();

        if (_renderedResultRevision != view.ResultRevision) _loadMirror = new();
        _loadMirror.Update(view.Rows.Select(row => (row.Post.PostId,
            row.Load == BooruRowLoad.Idle ? default((BooruRowLoad, string?)?) : (row.Load, row.LoadCode))), view.Notice);

        // Errors interrupt (as the dialog error strips do); progress and limits wait their turn. A running build that cannot
        // bind to this SDK replaces the plain failure (and the idle prompt) with its repair route; a confirmed repair is calm.
        RenderDisabledSourcePanel(view);
        bool repairShown = BooruText.SearchShowsRepair(view, _repair);
        bool startingSource = !repairShown && view.Status == BooruSearchStatus.Unavailable
            && _model.FindStartingSource(view.ProviderId, view.InstanceId) is not null;
        BooruNoticeKind tone = repairShown ? RepairTone() : startingSource ? BooruNoticeKind.Info : ToneOf(view.Status);
        AutomationProperties.SetLiveSetting(_statusText, tone == BooruNoticeKind.Error ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        _statusText.Text = repairShown ? BooruText.RepairStatus(_repair, _model.Search.View.ProviderName)
            : startingSource ? Texts.T("booru.startingSource.state")
            : BooruText.SearchStatus(view, paused);
        ImmutableArray<BooruResultRowView> shown = view.VisibleRows;
        if (_pendingTabScroll is { Position.Cursor: { } cursor } pending && pending.Revision == view.ResultRevision
            && shown.Any(row => row.Post.PostId == cursor))
            _cursorPostId = cursor;
        if (_sidebarPageEntry is { } entry && entry.Revision == view.ResultRevision && entry.Page == view.Page
            && _resultView != BooruResultView.Gallery && !shown.IsEmpty)
        {
            _sidebarPageEntry = null;
            _cursorPostId = (entry.FromEnd ? shown[^1] : shown[0]).Post.PostId;
        }
        RenderResultSelection(view);
        if (view.HiddenCount > 0)
        {
            string hidden = Texts.T("booru.content.hidden", view.HiddenCount);
            _statusText.Text = view.Rows.IsEmpty ? hidden : _statusText.Text + Environment.NewLine + hidden;
        }
        if (LoadFilterSummary(view, shown.Length) is { } summary)
            _statusText.Text += Environment.NewLine + summary;
        AutomationProperties.SetName(_statusText, _statusText.Text);
        ApplyTone(_statusHost, tone);
        ApplyStatusIcon(tone);
        bool restoredSearch = view.Status == BooruSearchStatus.Idle && view.NeedsLoad;
        _retry.Content = Texts.T(restoredSearch ? "booru.ui.search" : view.IsPostResult ? "action.retry" : "booru.ui.status.retry");
        AutomationProperties.SetName(_retry, (string)_retry.Content);
        string retryIcon = restoredSearch ? "search" : CardMenuIcons.Retry;
        if (IconButtons.KeyOf(_retry) != retryIcon) CommandBindings.ShowIconBeforeText(_retry, retryIcon);
        // Searching again before the restart fails the same way, so the repair route replaces retry.
        _retry.IsVisible = view.CanRetry && !repairShown;
        _retry.IsEnabled = !paused;
        RenderSearchAccount(view);
        RenderRepairControls(_searchRepair, repairShown);

        int decodeEdge = _resultView == BooruResultView.List ? ListDecodeEdge : 0;
        BooruGallerySampleLimits previews = ReadGallerySampleSettings();
        // The layout key governs thumbnail rebuilding. Both gallery hosts refresh their own display limits.
        bool hasThumbnails = _resultView != BooruResultView.Gallery;
        var layout = (Texts.Language, view.Status, view.Page, view.ExecutedPostId, ListLayout, TagsShown(),
            HiddenTagTooltipLimit, decodeEdge, hasThumbnails ? previews.Bytes : 0, hasThumbnails ? previews.MaximumPixels : 0);
        bool mediaEvidenceCurrent = model.ResultMediaEvidenceCurrent(view);
        bool mediaActionsChanged = _renderedMediaEvidenceCurrent != mediaEvidenceCurrent
            && shown.Any(row => row.Load == BooruRowLoad.AlreadyLoaded);
        _renderedMediaEvidenceCurrent = mediaEvidenceCurrent;
        bool rebuild = force || layout != _resultsLayout || _renderedResultRevision != view.ResultRevision || mediaActionsChanged;
        if (!rebuild && ResultActionsChanged(shown)) rebuild = !TryUpdateResultStatuses(shown);
        if (rebuild)
        {
            CloseObjectMenus();
            _resultsLayout = layout;
            _renderedListDecodeEdge = decodeEdge;
            _expandedTagPosts.IntersectWith(view.Rows.Select(row => row.Post.PostId));
            _resultWorkViewButtons.Clear();
            _resultStatuses.Clear();
            DisposeResultTagMenus();
            ClearResultPreviewSources();
            _resultPreviews.Clear();
            if (_renderedResultRevision != view.ResultRevision || !hasThumbnails) _visiblePreviewAttempts.Clear();
            else _visiblePreviewAttempts.IntersectWith(shown.Select(row => row.Post.Identity));
            RebuildResults(view with { Rows = shown }, preserveFocus: _renderedResultRevision == view.ResultRevision);
            _renderedResultRevision = view.ResultRevision;
            PruneBitmaps();
            _renderedRows = default;
        }
        bool displayLimitsChanged = _renderedGridDisplayLimits != previews.DisplayLimits;
        _renderedGridDisplayLimits = previews.DisplayLimits;
        if (_renderedRows != shown)
        {
            _renderedRows = shown;
            foreach (BooruResultRowView row in shown)
                if (_resultPreviews.TryGetValue(row.Post.Identity, out ResultPreview? preview)) UpdatePreview(row, preview, previews);
            if (!rebuild && _resultView == BooruResultView.Gallery && !shown.IsEmpty) ShowInGallery(view);
        }
        if (!rebuild && displayLimitsChanged && _resultView == BooruResultView.Grid && _tileSize == MediaTileSize.Large)
            RefreshSavedTileOriginalsForLimits(previews);
        RenderPager(view);
        RenderGalleryActions(view);
        RenderResultViewBar(view);
        SyncToolbarTrailingSlots();
        RenderTagDraft(view);
        RenderMediaSidebar(view);
        RenderSearchNotice(view, shown);
    }

    /// <summary>
    /// The active post's load result is a confirmation: it goes out once as a toast, while its state stays in the Details panel's "Original"
    /// fact, the hit's line and the stage download's tooltip. A tab notice of kind info is a toast too; a warning or an error stays in the
    /// notice band until it is gone.
    /// </summary>
    private void RenderSearchNotice(BooruSearchView view, ImmutableArray<BooruResultRowView> shown)
    {
        string? activePostId = _resultView == BooruResultView.Gallery ? _gallery.CurrentPostId : _cursorPostId;
        BooruResultRowView? loadRow = _renderedResultRevision == view.ResultRevision
            && _loadMirror.RowId is { } mirrored && mirrored == activePostId
            ? shown.FirstOrDefault(row => row.Post.PostId == mirrored) : null;
        if (loadRow is not null && BooruText.Load(loadRow) is { } loadText
            && LoadTone(loadRow.Load) is BooruNoticeKind.Success or BooruNoticeKind.Info)
        {
            var load = (loadRow.Post.PostId, loadRow.Load, loadRow.LoadCode, view.ResultRevision);
            if (_toastedLoad != load)
            {
                _toastedLoad = load;
                ShowInfoNotice?.Invoke(Texts.T("booru.ui.post.title", loadRow.Post.PostId) + ": " + loadText);
            }
        }
        BooruNotice? notice = view.Notice;
        bool band = notice is { Kind: BooruNoticeKind.Warning or BooruNoticeKind.Error };
        if (notice is { Kind: BooruNoticeKind.Info or BooruNoticeKind.Success } && !ReferenceEquals(notice, _toastedNotice))
        {
            _toastedNotice = notice;
            ShowInfoNotice?.Invoke(BooruText.Notice(notice));
        }
        _noticeText.Text = band ? BooruText.Notice(notice!) : string.Empty;
        if (band) ApplyTone(_noticeHost, notice!.Kind);
        WorkViewElement.SetStateVisible(_noticeHost, band);
        if (_workViewRegistered && !_applying) WorkViewGate.Apply(_noticeHost, _workView, band);
    }

    private bool ResultActionsChanged(ImmutableArray<BooruResultRowView> rows)
    {
        if (_renderedRows == rows) return false;
        if (_renderedRows.IsDefault || _renderedRows.Length != rows.Length) return true;
        for (int i = 0; i < rows.Length; i++)
        {
            BooruResultRowView previous = _renderedRows[i], current = rows[i];
            if (!ReferenceEquals(previous.Post, current.Post) || previous.Media != current.Media || ResultStatusChanged(previous, current))
                return true;
        }
        return false;
    }

    private void RenderWatchers(BooruWorkbenchModel.WatcherBinding binding, BooruWatcherListView view, bool force)
    {
        BooruWatcherListModel model = binding.List;
        string provider = binding.Source.ProviderName;
        var account = ResolveWatcherAccount?.Invoke(binding.Services) ?? default;
        _watcherSessionPause.IsVisible = _watcherSessionPaused && !view.Rows.IsEmpty;
        if (_watcherSessionPause.IsVisible) _watcherSessionPause.Text = BooruText.CodeText(BooruCodes.SessionPaused);
        _watchersIntro.Text = Texts.T("booru.ui.watchers.intro", provider);
        RenderWatcherRepair();
        _watcherMirror.Update(view.Rows.Select(row => (row.WatcherId, row.Message)), view.Notice);
        if (_watcherMirror.RowId is { } mirrored && view.Rows.FirstOrDefault(row => row.WatcherId == mirrored) is { } messageRow)
        {
            // While the row's next command runs it has no message; the line keeps the previous one instead of flashing.
            if (messageRow.Message is { } message)
            {
                AutomationProperties.SetLiveSetting(_watcherNoticeText, message.Kind == BooruNoticeKind.Error
                    ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
                _watcherNoticeText.Text = messageRow.Watcher.Query + ": " + BooruText.Notice(message);
            }
            _watcherNoticeText.IsVisible = true;
            _watcherNoticeHost.IsVisible = false;
        }
        else
        {
            if (view.Notice is { } notice)
            {
                AutomationProperties.SetLiveSetting(_watcherNoticeText, notice.Kind == BooruNoticeKind.Error
                    ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
                _watcherListNotice.Text = _watcherNoticeText.Text = BooruText.Notice(notice);
                ApplyTone(_watcherNoticeHost, notice.Kind);
            }
            _watcherNoticeText.IsVisible = _watcherNoticeHost.IsVisible = view.Notice is not null;
        }
        if (view.Storage is { NearLimit: true } storage)
        {
            _storageText.Text = Texts.T("booru.ui.watchers.catalogSize", Size(storage.DocumentBytes), Size(storage.LimitBytes),
                storage.Percent, storage.PostCount, Texts.T("settings.storageLimits"), Texts.T("budgets.booruCatalog"), provider);
            ApplyTone(_storageHost, BooruNoticeKind.Warning);
        }
        bool storageVisible = view.Storage is { NearLimit: true };
        WorkViewGate.Apply(_storageHost, _workView, storageVisible, _catalogUsageRevealed);
        _watchersEmpty.IsVisible = view.Status != BooruWatcherListStatus.Ready;
        _watchersState.Text = view.Status switch
        {
            BooruWatcherListStatus.Loading => Texts.T("booru.ui.watchers.loading"),
            BooruWatcherListStatus.Empty => Texts.T("booru.ui.watchers.emptySearchHint",
                Texts.T("booru.toolbar.filter"), Texts.T("booru.toolbar.watchSearch")),
            BooruWatcherListStatus.Failed => Texts.T("booru.ui.watchers.loadFailed", BooruText.CodeText(view.Code)),
            _ => string.Empty
        };
        _watchersEmpty.IconRole = view.Status == BooruWatcherListStatus.Loading ? "clock" : "eye";
        _watchersEmpty.IsError = view.Status == BooruWatcherListStatus.Failed;
        _watchersEmpty.Title = view.Status == BooruWatcherListStatus.Empty ? Texts.T("emptyState.watchers.title") : null;
        _watchersEmpty.RefreshAutomation();
        _watchersState.Classes.Set("workspace-error", view.Status == BooruWatcherListStatus.Failed);
        AutomationProperties.SetLiveSetting(_watchersState, view.Status == BooruWatcherListStatus.Failed
            ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_watchers, Texts.T("downloads.watcher.tab"));
        string resetLabel = Texts.T("booru.ui.watchers.resetCooldown", provider);
        _resetCooldown.Content = resetLabel;
        _resetCooldown.IsEnabled = !view.Resetting && (view.Status is BooruWatcherListStatus.Ready or BooruWatcherListStatus.Empty);
        string resetHelp = _resetCooldown.IsEnabled ? Texts.T("booru.ui.watchers.resetCooldownHint", provider)
            : view.Resetting ? Texts.T("menu.unavailable.busy") : _watchersState.Text ?? string.Empty;
        AutomationProperties.SetName(_resetCooldown, resetLabel);
        AutomationProperties.SetHelpText(_resetCooldown, resetHelp);
        ToolTip.SetTip(_resetCooldown, resetHelp);
        _watchersReload.Content = Texts.T("booru.ui.watchers.retry");
        _watchersReload.IsVisible = view.Status == BooruWatcherListStatus.Failed;

        _cooling = string.Join('|', view.Rows.Where(row => model.ActiveCooldown(row.Watcher) is not null).Select(row => row.WatcherId));
        var findings = (Revision: model.FindingsRevision, Filter: binding.Content?.Snapshot.Filter);
        bool HasCurrentFindings(BooruWatcherView watcher) => watcher.FindingsRevision == findings.Revision
            && ReferenceEquals(watcher.FindingsFilter, findings.Filter);
        string key = string.Join('\n', Texts.Language, binding.Source.ProviderId,
            binding.Source.InstanceId, _cooling, _watcherSessionPaused, account.GrantProblem, account.CheckProblem, string.Join('|',
            view.Rows.Select(row => string.Join(',', row.WatcherId, row.Watcher, HasCurrentFindings(row.Watcher),
                row.Busy, row.ConfirmingRemoval,
                row.Message?.Key, row.Message is { } message
                ? string.Join(',', message.Args.Select(arg => arg?.ToString())) : string.Empty))));
        // Opening the removal question moves focus to its safe answer; closing it returns focus to "Remove".
        string? confirming = view.Rows.FirstOrDefault(row => row.ConfirmingRemoval)?.WatcherId;
        string? moveTo = null;
        if (!string.Equals(confirming, _confirmingId, StringComparison.Ordinal))
        {
            moveTo = confirming is not null ? RemoveCancelPrefix + confirming : RemovePrefix + _confirmingId;
            _confirmingId = confirming;
        }
        if (force || key != _watchersKey || _renderedWatcherFindings != findings
            || _renderedWatcherAccountScope != account.Scope || !ReferenceEquals(_checkReportBinding, binding))
        {
            if (ReferenceEquals(_tabs.SelectedItem, _watchersTab))
            {
                PopupToggle.Close(_more);
                foreach (Button action in _watcherWorkViewActions) ToolTip.SetIsOpen(action, false);
            }
            _watcherWorkViewActions.Clear();
            Dictionary<string, BooruWatcherCheckReportExpander> previousReports = _watcherCheckReports;
            bool sameBinding = ReferenceEquals(_checkReportBinding, binding);
            _watcherCheckReports = new(StringComparer.Ordinal);
            _watcherRelativeTimes.Clear();
            _watcherTimesMinute = _model.Services.Clock.GetUtcNow().Ticks / TimeSpan.TicksPerMinute;
            List<Control> cards = NumberHits(view.Rows.Select(row => CreateWatcherCard(binding, row, account, HasCurrentFindings(row.Watcher),
                sameBinding && previousReports.TryGetValue(row.WatcherId, out var report) && report.IsExpanded)).ToList());
            // A card menu can already have returned focus to the tab when Remove runs.
            // The new question still owns the next focus, including for a pointer opening.
            int questionCard = moveTo != null && confirming != null && _watchers.IsEffectivelyVisible
                ? cards.FindIndex(card => card.Name == "BooruWatcher:" + confirming) : -1;
            RebuildPanel(_watchers, () => cards, moveTo, () => _watchersTab, waitWhileDisabled: true,
                closeChildMenus: true, questionCard: questionCard);
            _watchersKey = key;
            _renderedWatcherFindings = findings;
            _renderedWatcherAccountScope = account.Scope;
            _checkReportBinding = binding;
        }
        foreach (BooruWatcherRowView row in view.Rows)
            if (_watcherCheckReports.TryGetValue(row.WatcherId, out var report))
                report.Update(row.Watcher, binding.List, binding.Content);
    }

    /// <summary>
    /// Replaces the children while keeping keyboard focus inside the panel when it was there: on <paramref name="moveTo"/>
    /// when given, else on the same named control (or its pause/resume counterpart) when it survives enabled. A surviving but
    /// disabled one is waited for when <paramref name="waitWhileDisabled"/> (a running command), otherwise, and when the
    /// control is gone, focus goes to the first enabled button of the same card or its nearest neighbour, then to
    /// <paramref name="fallback"/>. When <paramref name="closeChildMenus"/> is set, a focused popup transfers focus from its origin.
    /// Without a fallback a vanished control leaves focus where the platform puts it.
    /// </summary>
    private void RebuildPanel(Panel panel, Func<List<Control>> build, string? moveTo = null, Func<Control?>? fallback = null,
        bool waitWhileDisabled = false, bool preserveFocus = true, BooruResultRevision? resultRevision = null, bool closeChildMenus = false,
        int questionCard = -1)
    {
        var focusManager = TopLevel.GetTopLevel(this)?.FocusManager;
        Visual? focused = preserveFocus ? focusManager?.GetFocusedElement() as Visual : null;
        NavigationMethod method = WorkspaceFocusInput.ForTransfer(focused as Control);
        if (closeChildMenus) focused = CloseChildMenus(panel, focused);
        int card = -1;
        if (focused is not null)
            for (int index = 0; index < panel.Children.Count; index++)
                if (ReferenceEquals(panel.Children[index], focused) || panel.Children[index].IsVisualAncestorOf(focused)) { card = index; break; }
        string? focusedName = card >= 0 && focused is Control { Name: { } name } ? name : null;
        string? hitName = resultRevision != null ? focused?.GetSelfAndVisualAncestors().OfType<Border>()
            .FirstOrDefault(hit => hit.Name?.StartsWith("BooruResult:", StringComparison.Ordinal) == true)?.Name : null;
        if (_pendingFocus is { } pending && ReferenceEquals(pending.Panel, panel))
        {
            _pendingFocus = null;
            // Focus that fell out of the window when its button was disabled comes back; focus the user moved elsewhere stays.
            if (card < 0 && (focused is null || ReferenceEquals(focused, TopLevel.GetTopLevel(this))))
            {
                card = pending.Card;
                focusedName = pending.Name;
                method = pending.Method;
            }
        }
        panel.Children.Clear();
        foreach (Control child in build()) panel.Children.Add(child);
        if (questionCard >= 0) card = questionCard;
        if (card < 0) return;
        IInputElement? focusAfterRebuild = focusManager?.GetFocusedElement();
        Dispatcher.Post(() =>
        {
            if (_closed || !ReferenceEquals(focusAfterRebuild, focusManager?.GetFocusedElement())
                && !(questionCard >= 0 && ReferenceEquals(focusManager?.GetFocusedElement(), _watchersTab))) return;
            if (resultRevision is { } revision && (_model.Search.View.ResultRevision != revision || !IsSearchItem(_tabs.SelectedItem))) return;
            Control? target = Enabled(panel, moveTo) ?? Enabled(panel, focusedName) ?? Enabled(panel, Counterpart(focusedName))
                ?? Enabled(panel, hitName);
            if (target is null && waitWhileDisabled && focusedName is not null
                && panel.GetVisualDescendants().OfType<Control>().Any(control => control.Name == focusedName
                    && control.IsEffectivelyVisible && !control.IsEffectivelyEnabled))
            {
                _pendingFocus = (panel, focusedName, card, method);
                return;
            }
            if (target is null && fallback is not null)
            {
                if (panel.Children.Count > 0)
                {
                    var buttons = panel.Children[Math.Min(card, panel.Children.Count - 1)].GetVisualDescendants().OfType<Button>()
                        .Where(button => button.IsEffectivelyEnabled && button.IsEffectivelyVisible && button.Focusable);
                    if (ReferenceEquals(panel, _watchers))
                        target = buttons.FirstOrDefault(button => button.Name?.StartsWith(WatcherSearchPrefix, StringComparison.Ordinal) == true);
                    target ??= buttons.FirstOrDefault();
                }
                target ??= fallback();
            }
            if (resultRevision != null) target?.BringIntoView();
            target?.Focus(method);
        }, DispatcherPriority.Loaded);
    }

    private static Visual? CloseChildMenus(Panel panel, Visual? focused)
    {
        // An open popup still inherits from its origin. Close it while that origin is parented.
        foreach (Control origin in panel.GetVisualDescendants().OfType<Control>().Where(control => control.ContextMenu is { IsOpen: true }).ToArray())
        {
            if (ContextMenuHost.InstalledOn(origin) is not { OpenMenu: { } menu } host) continue;
            if (focused is not null && (ReferenceEquals(focused, menu) || menu.IsVisualAncestorOf(focused))) focused = origin;
            host.Close();
        }
        return focused;
    }

    private static Control? Enabled(Panel panel, string? name) => name is null ? null
        : panel.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == name
            && control.IsEffectivelyEnabled && control.IsEffectivelyVisible && control.Focusable);

    private static string? Counterpart(string? name) =>
        name is null ? null
        : name.StartsWith(PausePrefix, StringComparison.Ordinal) ? ResumePrefix + name[PausePrefix.Length..]
        : name.StartsWith(ResumePrefix, StringComparison.Ordinal) ? PausePrefix + name[ResumePrefix.Length..]
        : null;

    private static BooruNoticeKind LoadTone(BooruRowLoad load) => load switch
    {
        BooruRowLoad.Queued or BooruRowLoad.AlreadyQueued or BooruRowLoad.AlreadyLoaded => BooruNoticeKind.Success,
        BooruRowLoad.Handing => BooruNoticeKind.Info,
        BooruRowLoad.Failed or BooruRowLoad.DownloadFailed or BooruRowLoad.LinkFailed or BooruRowLoad.RefusalPending
            => BooruNoticeKind.Error,
        _ => BooruNoticeKind.Warning
    };

    private static BooruNoticeKind ToneOf(BooruSearchStatus status) => status switch
    {
        BooruSearchStatus.Denied or BooruSearchStatus.Failed or BooruSearchStatus.Unavailable => BooruNoticeKind.Error,
        BooruSearchStatus.RateLimited or BooruSearchStatus.Cooldown or BooruSearchStatus.Offline
            or BooruSearchStatus.NotFound or BooruSearchStatus.InvalidInput => BooruNoticeKind.Warning,
        _ => BooruNoticeKind.Info
    };

    private static void ApplyTone(Border host, BooruNoticeKind kind)
    {
        host.Classes.Set("workspace-status", kind is BooruNoticeKind.Info or BooruNoticeKind.Success);
        host.Classes.Set("workspace-status-success", kind == BooruNoticeKind.Success);
        host.Classes.Set("workspace-warning", kind == BooruNoticeKind.Warning);
        host.Classes.Set("workspace-error", kind == BooruNoticeKind.Error);
    }

    private void ApplyStatusIcon(BooruNoticeKind kind)
    {
        if (_statusIconTone == kind) return;
        _statusIconTone = kind;
        (string role, string brush) = kind switch
        {
            BooruNoticeKind.Error => (WorkspaceIcons.SeverityError, "Workspace.Error"),
            BooruNoticeKind.Warning => (WorkspaceIcons.SeverityWarning, "Workspace.Warning"),
            BooruNoticeKind.Success => (WorkspaceIcons.SeveritySuccess, "Workspace.Success"),
            _ => (WorkspaceIcons.SeverityInfo, "Workspace.Accent")
        };
        _statusIcon.Role = role;
        _statusIcon[!IconGlyph.ForegroundProperty] = new DynamicResourceExtension(brush);
    }

    // ---- result cards ----------------------------------------------------------------------------------

    private Button CreateShowInMediaAction(string name, string accessibleName, BooruPostKey identity, Func<bool> isCurrent,
        Func<Task<bool>> authorize)
    {
        Button show = new() { Name = name, Content = Texts.T("booru.ui.result.showInMedia") };
        CommandBindings.EnsureIconBeforeText(show, CommandCatalog.Get("thread.show-in-media").Icon);
        show.Classes.Add("ghost");
        AutomationProperties.SetName(show, accessibleName);
        ToolTip.SetTip(show, accessibleName);
        AutomationProperties.SetAutomationId(show, name);
        show.Click += async (_, _) =>
        {
            if (await authorize()) await ShowInMediaAsync(identity, isCurrent);
        };
        return show;
    }

    private async Task ShowInMediaAsync(BooruPostKey identity, Func<bool> isCurrent, ResultLinkScope? scope = null)
    {
        if (!isCurrent()) return;
        if (_showInMedia is not { } navigate || !TryBeginLinkAction(out long revision)) return;
        Func<bool>? watcherCurrent = scope is null ? isCurrent : null;
        try
        {
            if (!await navigate(identity, isCurrent))
                SetLinkNote(("booru.crossLinks.missingLocal", identity.PostId, true), revision, scope, watcherCurrent);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning(exception, "Could not show a Booru post in local media");
            SetLinkNote(("booru.crossLinks.navigationFailed", identity.PostId, true), revision, scope, watcherCurrent);
        }
    }

    private async Task FindSimilarAsync(BooruPostKey identity, Func<bool> isCurrent, ResultLinkScope? scope = null)
    {
        if (!isCurrent()) return;
        if (_findSimilar is not { } find || !TryBeginLinkAction(out long revision)) return;
        Func<bool>? watcherCurrent = scope is null ? isCurrent : null;
        try
        {
            if (!await find(identity, isCurrent))
                SetLinkNote(("booru.crossLinks.missingLocal", identity.PostId, true), revision, scope, watcherCurrent);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning(exception, "Could not open local similarity results for a Booru post");
            SetLinkNote(("booru.crossLinks.navigationFailed", identity.PostId, true), revision, scope, watcherCurrent);
        }
    }

    /// <summary>"Open in browser" and "Copy link" for one canonical post URL; nothing else is ever opened or copied.</summary>
    private Control CreateLinkActions(string openName, string copyName, string url, string openAccessibleName, string copyAccessibleName,
        string provider, Func<Task<bool>> authorize)
    {
        Button open = new() { Name = openName, Content = Texts.T("booru.ui.post.open") };
        open.Classes.Add("ghost");
        CommandBindings.ShowIconBeforeText(open, "external-link");
        RegisterWorkViewAction(open, "booru.result.open", _watcherWorkViewActions);
        AutomationProperties.SetName(open, openAccessibleName);
        ToolTip.SetTip(open, Texts.T("booru.ui.post.openTip", url, provider));
        open.Click += async (_, _) =>
        {
            if (await authorize()) await OpenLinkAsync(url);
        };
        Button copy = new() { Name = copyName, Content = Texts.T("booru.ui.post.copy") };
        copy.Classes.Add("ghost");
        CommandBindings.ShowIconBeforeText(copy, "copy");
        RegisterWorkViewAction(copy, "booru.result.copy-link", _watcherWorkViewActions);
        AutomationProperties.SetName(copy, copyAccessibleName);
        ToolTip.SetTip(copy, url);
        copy.Click += async (_, _) =>
        {
            if (await authorize()) await CopyLinkAsync(url, includeUrlInConfirmation: false);
        };
        return new WrapPanel { Classes = { "workspace-toolbar" }, Children = { open, copy } };
    }

    private async Task OpenLinkAsync(string url, BooruResultTarget? target = null,
        string failureKey = "booru.ui.link.openFailed")
    {
        // Canonical URLs are built locally from post ids, tag names or executed searches. Show launcher failures without logging the URL.
        if (target is not null && _model.Search.ResultRow(target) is null) return;
        if (!TryBeginLinkAction(out long revision)) return;
        ResultLinkScope? scope = CaptureResultLink(target);
        try
        {
            await _model.Services.Links.Open(url);
            SetLinkNote(null, revision, scope);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning("Could not open a Danbooru page in the browser ({FailureType})", exception.GetType().Name);
            SetLinkNote((failureKey, string.Empty, true), revision, scope);
        }
    }

    private Task CopyLinkAsync(string url, BooruResultTarget? target = null, bool includeUrlInConfirmation = true) =>
        CopyBooruTextAsync(url, target,
            includeUrlInConfirmation ? ("booru.ui.link.copied", url, false) : ("booru.media.copied", string.Empty, false),
            "booru.ui.link.copyFailed");

    private async Task CopyBooruTextAsync(string text, BooruResultTarget? target,
        (string Key, string Argument, bool Problem) confirmation, string failureKey)
    {
        if (target is not null && _model.Search.ResultRow(target) is null) return;
        if (!TryBeginLinkAction(out long revision)) return;
        ResultLinkScope? scope = CaptureResultLink(target);
        try
        {
            if (_model.Services.Links.Copy is { } copy) await copy(text);
            else if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
            else throw new InvalidOperationException("The clipboard is unavailable.");
            SetLinkNote(confirmation, revision, scope);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning("Could not copy Booru text ({FailureType})", exception.GetType().Name);
            SetLinkNote((failureKey, string.Empty, true), revision, scope);
        }
    }

    private bool TryBeginLinkAction(out long revision)
    {
        if (_closed)
        {
            revision = 0;
            return false;
        }
        revision = Interlocked.Increment(ref _linkActionRevision);
        return true;
    }

    private bool IsCurrentLinkAction(long revision) =>
        !_closed && Volatile.Read(ref _linkActionRevision) == revision;

    /// <summary>
    /// Retires only the current host navigation's notice continuation. User takeover is not a
    /// missing original, and an old cancellation must never invalidate a newer link action.
    /// </summary>
    internal Action CaptureLinkActionCancellation()
    {
        long revision = Volatile.Read(ref _linkActionRevision);
        return () => Interlocked.CompareExchange(ref _linkActionRevision, unchecked(revision + 1), revision);
    }

    private void SetLinkNote((string Key, string Argument, bool Problem)? state, long revision, ResultLinkScope? scope = null,
        Func<bool>? watcherCurrent = null)
    {
        if (!IsCurrentLinkAction(revision) || (scope is { } bound && !IsCurrentResultLink(bound))
            || watcherCurrent?.Invoke() == false) return;
        _linkNoteState = state;
        _linkNoteScope = state != null ? scope : null;
        _watcherLinkNoteCurrent = state != null ? watcherCurrent : null;
        bool wasApplying = _applying;
        _applying = true;
        try { RenderChrome(); }
        finally { _applying = wasApplying; }
    }

    internal Func<BooruPostKey, BooruGallerySampleLimits, CancellationToken, Task<Bitmap?>>? DecodeSavedOriginal
    {
        get => _decodeSavedOriginal;
        set
        {
            _decodeSavedOriginal = value;
            _gallery.DecodeSavedOriginal = value;
            _mediaSidebar.DecodeSavedOriginal = value;
        }
    }

    private Border CreatePreview(BooruResultRevision revision, BooruResultRowView row, double size, int decodeEdge,
        Stretch? tileStretch = null)
    {
        Border frame = new()
        {
            Name = "BooruPreviewFrame:" + row.Post.PostId,
            Width = size, Height = size, ClipToBounds = true,
            VerticalAlignment = tileStretch.HasValue ? VerticalAlignment.Stretch : VerticalAlignment.Top,
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control")
        };
        AutomationProperties.SetAutomationId(frame, frame.Name);
        Image image = tileStretch is { } stretch
            ? new() { Stretch = stretch, StretchDirection = StretchDirection.Both }
            : new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        if (!tileStretch.HasValue)
        {
            image.HorizontalAlignment = HorizontalAlignment.Center;
            image.VerticalAlignment = VerticalAlignment.Center;
        }
        AutomationProperties.SetAutomationId(image, "BooruPreview:" + row.Post.PostId);
        AutomationProperties.SetAccessibilityView(image, AccessibilityView.Raw);
        TextBlock placeholder = new()
        {
            Classes = { "workspace-meta" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8)
        };
        AutomationProperties.SetAccessibilityView(placeholder, AccessibilityView.Raw);
        // booru-design-final 3.4: a masked tile or row shows only the eye badge; its sentence is the tooltip and the name.
        BooruPreviewPresentation presentation = new(image, () =>
            _resultPreviews.TryGetValue(row.Post.Identity, out ResultPreview? current) && current.Row is { } bound
            && PreviewTreatment(bound.Post) != BooruPreviewTreatment.Hide, hint: BooruPreviewHint.Badge)
        {
            RevealScope = _previewReveals
        };
        TileLoadingSkeleton skeleton = new();
        Panel placeholderHost = new() { Children = { skeleton, placeholder } };
        ResultPreview preview = new(frame, image, presentation, placeholderHost, skeleton, placeholder,
            new ThumbnailTarget(decodeEdge, tileStretch == Stretch.UniformToFill));
        presentation.SetResultTreatment(revision, row.Post.Identity, PreviewTreatment(row.Post));
        _resultPreviews.Add(row.Post.Identity, preview);
        ThumbnailViewport.Track(frame, visible =>
        {
            if (preview.IsInViewport == visible) return;
            preview.IsInViewport = visible;
            if (visible)
            {
                if (preview.Row is { } currentRow) RecordSavedTabVisibility(currentRow, preview.Image.Source is not null);
                ResumeResultPreview(preview);
            }
            else if (_resultPreviews.TryGetValue(row.Post.Identity, out ResultPreview? current) && current == preview)
            {
                _visiblePreviewAttempts.Remove(row.Post.Identity);
                if (CancelPendingSavedTileOriginal(row.Post.Identity, preview.Target)
                    && preview.Image.Source is null && preview.Row is { } currentRow)
                    ShowPreview(preview, null, ProviderPreviewState(currentRow, preview.Target, ReadGallerySampleSettings()));
            }
        }, resumeAfterInput: true);
        // A rebuilt frame starts without a viewport. Keep the attempt until layout proves it left the viewport.
        frame.EffectiveViewportChanged += (_, e) =>
        {
            if (!new Rect(frame.Bounds.Size).Intersects(e.EffectiveViewport)
                && _resultPreviews.TryGetValue(row.Post.Identity, out ResultPreview? current) && current == preview)
                _visiblePreviewAttempts.Remove(row.Post.Identity);
        };
        return frame;
    }

    private bool AcceptVisiblePreview(BooruResultRevision revision, BooruResultRowView row) =>
        row.Preview is BooruPreviewState.Loading or BooruPreviewState.Ready
        || _model.Search.RequestVisiblePreview(revision, row.Post.Identity);

    private void RequestResultPreview(BooruResultRowView row)
    {
        if (!_visiblePreviewAttempts.Contains(row.Post.Identity) && PreviewTreatment(row.Post) != BooruPreviewTreatment.Hide
            && AcceptVisiblePreview(_renderedResultRevision, row))
            _visiblePreviewAttempts.Add(row.Post.Identity);
    }

    private void ResumeResultPreview(ResultPreview preview)
    {
        if (_bitmapsHidden || !IsCurrentSearchSurface() || preview.Row is not { } row
            || !_resultPreviews.TryGetValue(row.Post.Identity, out ResultPreview? current) || current != preview) return;
        RequestResultPreview(row);
        var key = (row.Post.Identity, preview.Target);
        BooruGallerySampleLimits limits = ReadGallerySampleSettings();
        if (_bitmaps.TryGetValue(key, out CachedBitmap? cached) && cached.State == BooruPreviewState.Pending
            && PreviewBudgetHasRoom(cached.RejectedBitmapBytes))
        {
            _bitmaps.Remove(key);
            cached.Dispose();
            preview.Row = null;
            UpdatePreview(row, preview, limits);
            return;
        }
        BooruPreviewState originalState = TryStartSavedTileOriginal(row, preview, limits);
        if (preview.Image.Source is null && originalState != BooruPreviewState.Ready)
            ShowPreview(preview, null, CombineNoBitmapPreviewState(ProviderPreviewState(row, preview.Target, limits), originalState));
    }

    private static bool PreviewBudgetHasRoom(long bytes) =>
        bytes <= Config.MediaDecoderOptions.Current.ActivePreviewMiB * 1048576L - PreviewPixelBudget.Shared.PreviewBytes;

    private bool CanUseSavedTileOriginal(BooruResultRowView row) =>
        _decodeSavedOriginal is not null
        && _resultView == BooruResultView.Grid
        && _tileSize == MediaTileSize.Large
        && row.Load == BooruRowLoad.AlreadyLoaded
        && BooruMediaSidebar.IsSavedImageOriginal(row.Post)
        && _model.Search.IsMediaAllowed(row.Post)
        && PreviewTreatment(row.Post) != BooruPreviewTreatment.Hide;

    internal static int SavedTileOriginalEdge(BooruPostView post, int edge, bool crop, int maximumWidth)
    {
        int targetWidth = edge;
        if (post.Original is { Width: > 0 and var width, Height: > 0 and var height })
        {
            PixelSize sized = ThumbnailDecodeSize(new PixelSize(width, height), edge, crop);
            targetWidth = Math.Max(sized.Width, sized.Height);
        }
        return Math.Clamp(targetWidth, 1, Math.Max(1, maximumWidth));
    }

    private bool CancelPendingSavedTileOriginal(BooruPostKey post, ThumbnailTarget target)
    {
        var key = (post, target);
        if (_savedTileOriginals.TryGetValue(key, out SavedTileOriginal? entry) && entry.Bitmap is null)
        {
            _savedTileOriginals.Remove(key);
            entry.Dispose();
            return true;
        }
        return false;
    }

    private static BooruPreviewState CombineNoBitmapPreviewState(BooruPreviewState providerState, BooruPreviewState originalState) =>
        originalState == BooruPreviewState.Loading || providerState == BooruPreviewState.Loading
            ? BooruPreviewState.Loading
            : providerState is BooruPreviewState.ByteLimit or BooruPreviewState.PixelLimit
                ? providerState
                : originalState == BooruPreviewState.Pending
                    ? BooruPreviewState.Pending
                    : providerState == BooruPreviewState.Ready
                        ? originalState == BooruPreviewState.None ? BooruPreviewState.None : originalState
                        : providerState;

    private BooruPreviewState ProviderPreviewState(BooruResultRowView row, ThumbnailTarget target, BooruGallerySampleLimits limits)
    {
        if (target.Edge <= 0) return BooruPreviewState.Loading;
        if (row.Preview != BooruPreviewState.Ready) return row.Preview;
        if (row.PreviewBytes is not { Length: > 0 } bytes) return BooruPreviewState.None;
        if (bytes.Length > limits.Bytes) return BooruPreviewState.ByteLimit;
        if (_bitmaps.TryGetValue((row.Post.Identity, target), out CachedBitmap? cached)
            && ReferenceEquals(cached.Bytes, bytes) && cached.MaximumPixels == limits.MaximumPixels)
            return cached.State;
        return BooruPreviewState.Pending;
    }

    private BooruPreviewState CurrentSavedTileOriginalState((BooruPostKey Post, ThumbnailTarget Target) key, BooruResultRowView row,
        BooruGallerySampleLimits limits)
    {
        if (!CanUseSavedTileOriginal(row) || !_savedTileOriginals.TryGetValue(key, out SavedTileOriginal? entry))
            return BooruPreviewState.None;
        int targetWidth = SavedTileOriginalEdge(row.Post, key.Target.Edge, key.Target.Crop, limits.MaximumWidth);
        if (entry.MaximumPixels != limits.MaximumPixels || entry.MaximumWidth != targetWidth)
            return BooruPreviewState.None;
        if (entry.State == BooruPreviewState.Loading && entry.Revision != _renderedResultRevision)
            return BooruPreviewState.None;
        return entry.Bitmap is not null ? BooruPreviewState.Ready : entry.State;
    }

    private void ReleaseSavedTileOriginalsAndRebind()
    {
        if (_savedTileOriginals.Count == 0) return;
        BooruGallerySampleLimits limits = ReadGallerySampleSettings();
        foreach (var (key, entry) in _savedTileOriginals.ToArray())
        {
            _savedTileOriginals.Remove(key);
            bool hadBitmap = entry.Bitmap is not null
                && _resultPreviews.TryGetValue(key.Post, out ResultPreview? preview)
                && ReferenceEquals(preview.Image.Source, entry.Bitmap);
            if (hadBitmap) _resultPreviews[key.Post].Image.Source = null;
            entry.Dispose();
            if (hadBitmap && _resultPreviews.TryGetValue(key.Post, out ResultPreview? live)
                && live.Target.Edge > 0 && live.Row is { } row)
                BindPreviewBitmap(row, live, limits);
        }
    }

    private void RefreshSavedTileOriginalsForLimits(BooruGallerySampleLimits limits)
    {
        if (_closed || _bitmapsHidden || _resultView != BooruResultView.Grid || _tileSize != MediaTileSize.Large) return;
        if (_gridPreviewLayout is { } gridLayout)
            _gridPreviewLayout = (gridLayout.Width, gridLayout.Columns, gridLayout.Rows, gridLayout.Scale,
                gridLayout.BudgetMiB, gridLayout.Size, gridLayout.Fit, limits.MaximumWidth);
        foreach (var (post, preview) in _resultPreviews)
        {
            if (preview.Target.Edge <= 0 || preview.Row is not { } row || !CanUseSavedTileOriginal(row)) continue;
            var key = (post, preview.Target);
            int targetWidth = SavedTileOriginalEdge(row.Post, key.Target.Edge, key.Target.Crop, limits.MaximumWidth);
            bool hasEntry = _savedTileOriginals.TryGetValue(key, out SavedTileOriginal? existing);
            if (hasEntry && existing!.MaximumPixels == limits.MaximumPixels && existing.MaximumWidth == targetWidth)
                continue;
            if (hasEntry && existing is not null)
            {
                bool wasShown = existing.Bitmap is not null && ReferenceEquals(preview.Image.Source, existing.Bitmap);
                _savedTileOriginals.Remove(key);
                if (wasShown)
                {
                    if (_bitmaps.TryGetValue(key, out CachedBitmap? fallback) && fallback.Bitmap is not null)
                        ShowPreview(preview, fallback.Bitmap, fallback.State);
                    else
                        ShowPreview(preview, null, BooruPreviewState.Loading);
                }
                existing.Dispose();
                if (wasShown && preview.Image.Source is null && row.Preview == BooruPreviewState.Ready && row.PreviewBytes is { Length: > 0 })
                    BindPreviewBitmap(row, preview, limits);
            }
            if (preview.IsInViewport)
            {
                BooruPreviewState originalState = TryStartSavedTileOriginal(row, preview, limits);
                if (preview.Image.Source is null && originalState != BooruPreviewState.Ready)
                    ShowPreview(preview, null, CombineNoBitmapPreviewState(
                        ProviderPreviewState(row, preview.Target, limits), originalState));
            }
            else if (preview.Image.Source is null)
            {
                ShowPreview(preview, null, ProviderPreviewState(row, preview.Target, limits));
            }
        }
    }

    private BooruPreviewState TryStartSavedTileOriginal(BooruResultRowView row, ResultPreview preview, BooruGallerySampleLimits limits)
    {
        if (_closed || _bitmapsHidden || _decodeSavedOriginal is not { } decode
            || !preview.IsInViewport || preview.Target.Edge <= 0 || !CanUseSavedTileOriginal(row)) return BooruPreviewState.None;
        var key = (Post: row.Post.Identity, preview.Target);
        int targetWidth = SavedTileOriginalEdge(row.Post, key.Target.Edge, key.Target.Crop, limits.MaximumWidth);
        if (_savedTileOriginals.TryGetValue(key, out SavedTileOriginal? cached)
            && cached.MaximumPixels == limits.MaximumPixels
            && cached.MaximumWidth == targetWidth
            && (cached.State != BooruPreviewState.Loading || cached.Revision == _renderedResultRevision)
            && (cached.State != BooruPreviewState.Pending || !PreviewBudgetHasRoom(cached.RejectedBitmapBytes)))
        {
            if (cached.Bitmap is not null)
            {
                ShowPreview(preview, cached.Bitmap, BooruPreviewState.Ready);
                return BooruPreviewState.Ready;
            }
            return cached.State;
        }
        if (cached is not null)
        {
            if (ReferenceEquals(preview.Image.Source, cached.Bitmap))
                ShowPreview(preview, null, BooruPreviewState.Loading);
            _savedTileOriginals.Remove(key);
            cached.Dispose();
        }
        BooruResultRevision revision = _renderedResultRevision;
        SavedTileOriginal pending = _savedTileOriginals[key] = new(limits.MaximumPixels, targetWidth, revision);
        BooruGallerySampleLimits originalLimits = limits with { MaximumWidth = targetWidth };
        CancellationToken token = pending.Cancellation.Token;
        OpenActions.Start(async () =>
        {
            Bitmap? bitmap = null;
            try
            {
                bitmap = await decode(key.Post, originalLimits, token);
                if (bitmap == null)
                {
                    if (!token.IsCancellationRequested && !_closed
                        && _savedTileOriginals.TryGetValue(key, out SavedTileOriginal? failed) && failed == pending)
                    {
                        pending.State = BooruPreviewState.Unavailable;
                        if (_resultPreviews.TryGetValue(key.Post, out ResultPreview? fallback) && fallback.Target == key.Target
                            && fallback.Image.Source is null && fallback.Row is { } fallbackRow)
                            ShowPreview(fallback, null, CombineNoBitmapPreviewState(
                                ProviderPreviewState(fallbackRow, key.Target, ReadGallerySampleSettings()), pending.State));
                    }
                    return;
                }
                if (token.IsCancellationRequested || _closed || _bitmapsHidden
                    || _resultView != BooruResultView.Grid || _tileSize != MediaTileSize.Large
                    || _model.Search.View.ResultRevision != revision
                    || !_savedTileOriginals.TryGetValue(key, out SavedTileOriginal? current) || current != pending
                    || !_resultPreviews.TryGetValue(key.Post, out ResultPreview? live) || live.Target != key.Target
                    || !live.IsInViewport || live.Row is not { Load: BooruRowLoad.AlreadyLoaded } latest
                    || !_model.Search.IsMediaAllowed(latest.Post)) return;
                BooruGallerySampleLimits currentLimits = ReadGallerySampleSettings();
                int expectedWidth = SavedTileOriginalEdge(latest.Post, key.Target.Edge, key.Target.Crop, currentLimits.MaximumWidth);
                if (currentLimits.MaximumPixels != pending.MaximumPixels || expectedWidth != pending.MaximumWidth)
                {
                    _savedTileOriginals.Remove(key);
                    pending.Dispose();
                    BooruPreviewState replacementState = TryStartSavedTileOriginal(latest, live, currentLimits);
                    if (live.Image.Source is null && replacementState != BooruPreviewState.Ready)
                        ShowPreview(live, null, CombineNoBitmapPreviewState(
                            ProviderPreviewState(latest, key.Target, currentLimits), replacementState));
                    return;
                }
                BooruPreviewTreatment currentTreatment = PreviewTreatment(latest.Post);
                live.SetTreatment(currentTreatment);
                if (currentTreatment == BooruPreviewTreatment.Hide)
                {
                    WithdrawResultPreview(live);
                    return;
                }
                long bitmapBytes = MediaTileThumbnails.BitmapBytes(bitmap);
                bool accepted = PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.BooruGrid, direct: true);
                if (!accepted && _bitmaps.TryGetValue(key, out CachedBitmap? existingPreview) && existingPreview.Bitmap is { } oldBitmap)
                {
                    long oldBytes = MediaTileThumbnails.BitmapBytes(oldBitmap);
                    if (bitmapBytes - oldBytes <= Config.MediaDecoderOptions.Current.ActivePreviewMiB * 1048576L - PreviewPixelBudget.Shared.PreviewBytes)
                    {
                        _bitmaps.Remove(key);
                        live.Image.Source = null;
                        existingPreview.Dispose();
                        accepted = PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.BooruGrid, direct: true);
                    }
                }
                if (!accepted)
                {
                    pending.RejectedBitmapBytes = bitmapBytes;
                    pending.State = BooruPreviewState.Pending;
                    if (live.Image.Source is null)
                        ShowPreview(live, null, CombineNoBitmapPreviewState(
                            ProviderPreviewState(latest, key.Target, ReadGallerySampleSettings()), pending.State));
                    return;
                }
                pending.Bitmap = bitmap;
                pending.State = BooruPreviewState.Ready;
                ShowPreview(live, bitmap, BooruPreviewState.Ready);
                bitmap = null;
                if (_bitmaps.Remove(key, out CachedBitmap? obsoletePreview)) obsoletePreview.Dispose();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally { bitmap?.Dispose(); }
        }, "booru.grid.saved-original");
        return BooruPreviewState.Loading;
    }

    private void UpdatePreview(BooruResultRowView row, ResultPreview preview, BooruGallerySampleLimits limits, bool resetReveal = false)
    {
        using var bind = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.Bind);
        BooruResultRowView? previous = preview.Row;
        preview.Row = row;
        BooruPreviewTreatment treatment = PreviewTreatment(row.Post);
        bool postChanged = !ReferenceEquals(previous?.Post, row.Post);
        if (postChanged || treatment != BooruPreviewTreatment.Show) _tileHoverPreview.Clear(preview.Frame);
        preview.SetTreatment(treatment, resetReveal: postChanged || resetReveal);
        if (treatment == BooruPreviewTreatment.Hide)
        {
            WithdrawResultPreview(preview);
            return;
        }
        if (preview.IsInViewport && !_bitmapsHidden && IsCurrentSearchSurface()) RequestResultPreview(row);
        if (previous is not null && previous.Preview == row.Preview && ReferenceEquals(previous.PreviewBytes, row.PreviewBytes)
            && previous.Load == row.Load) return;
        BindPreviewBitmap(row, preview, limits);
    }

    private void BindPreviewBitmap(BooruResultRowView row, ResultPreview preview, BooruGallerySampleLimits limits)
    {
        var key = (Post: row.Post.Identity, preview.Target);
        if (_bitmapsHidden)
        {
            preview.Row = null;
            ShowPreview(preview, null, row.Preview);
            if (_bitmaps.Remove(key, out CachedBitmap? hiddenCached)) hiddenCached.Dispose();
            if (_savedTileOriginals.Remove(key, out SavedTileOriginal? hiddenOriginal)) hiddenOriginal.Dispose();
            return;
        }
        if (!_model.Search.IsMediaAllowed(row.Post))
        {
            ShowPreview(preview, null, row.Preview == BooruPreviewState.Ready ? BooruPreviewState.None : row.Preview);
            if (_bitmaps.Remove(key, out CachedBitmap? removed)) removed.Dispose();
            if (_savedTileOriginals.Remove(key, out SavedTileOriginal? removedOriginal)) removedOriginal.Dispose();
            return;
        }
        bool useSavedOriginal = CanUseSavedTileOriginal(row);
        if (!useSavedOriginal && _savedTileOriginals.Remove(key, out SavedTileOriginal? staleOriginal))
        {
            if (ReferenceEquals(preview.Image.Source, staleOriginal.Bitmap)) preview.Image.Source = null;
            staleOriginal.Dispose();
        }
        if (key.Target.Edge == 0)
        {
            // Grid thumbnails wait for the first arranged image frame.
            ShowPreview(preview, null, BooruPreviewState.Loading);
            return;
        }
        if (useSavedOriginal && _savedTileOriginals.TryGetValue(key, out SavedTileOriginal? savedOriginal)
            && savedOriginal.Bitmap is not null
            && savedOriginal.MaximumPixels == limits.MaximumPixels
            && savedOriginal.MaximumWidth == SavedTileOriginalEdge(row.Post, key.Target.Edge, key.Target.Crop, limits.MaximumWidth))
        {
            ScrollWorkProbe.Count(ScrollWorkProbe.Phase.ThumbnailCacheHit);
            ShowPreview(preview, savedOriginal.Bitmap, BooruPreviewState.Ready);
            return;
        }
        if (row.Preview != BooruPreviewState.Ready || row.PreviewBytes is not { Length: > 0 } bytes)
        {
            _bitmaps.Remove(key, out CachedBitmap? removed);
            using (removed)
            {
                BooruPreviewState providerState = row.Preview == BooruPreviewState.Ready ? BooruPreviewState.None : row.Preview;
                BooruPreviewState originalState = useSavedOriginal && preview.IsInViewport
                    ? TryStartSavedTileOriginal(row, preview, limits) : BooruPreviewState.None;
                if (originalState != BooruPreviewState.Ready)
                    ShowPreview(preview, null, CombineNoBitmapPreviewState(providerState, originalState));
            }
            return;
        }
        if (bytes.Length > limits.Bytes)
        {
            _bitmaps.Remove(key, out CachedBitmap? removed);
            using (removed)
            {
                BooruPreviewState originalState = useSavedOriginal && preview.IsInViewport
                    ? TryStartSavedTileOriginal(row, preview, limits) : BooruPreviewState.None;
                if (originalState != BooruPreviewState.Ready)
                    ShowPreview(preview, null, CombineNoBitmapPreviewState(BooruPreviewState.ByteLimit, originalState));
            }
            return;
        }

        if (_bitmaps.TryGetValue(key, out CachedBitmap? cached) && ReferenceEquals(cached.Bytes, bytes)
            && cached.MaximumPixels == limits.MaximumPixels
            && (cached.State != BooruPreviewState.Loading || cached.Revision == _renderedResultRevision)
            && (cached.State != BooruPreviewState.Pending || !preview.IsInViewport || !PreviewBudgetHasRoom(cached.RejectedBitmapBytes)))
        {
            if (cached.Bitmap is not null) ScrollWorkProbe.Count(ScrollWorkProbe.Phase.ThumbnailCacheHit);
            BooruPreviewState originalState = useSavedOriginal ? TryStartSavedTileOriginal(row, preview, limits) : BooruPreviewState.None;
            if (originalState != BooruPreviewState.Ready)
                ShowPreview(preview, cached.Bitmap, cached.Bitmap is not null
                    ? cached.State : CombineNoBitmapPreviewState(cached.State, originalState));
            return;
        }

        using var request = ScrollWorkProbe.Measure(ScrollWorkProbe.Phase.ThumbnailRequest);
        ShowPreview(preview, null, BooruPreviewState.Loading);
        cached?.Dispose();
        BooruResultRevision revision = _renderedResultRevision;
        CachedBitmap pending = _bitmaps[key] = new(bytes, limits.MaximumPixels, revision);
        CancellationToken token = pending.Cancellation.Token;
        OpenActions.Start(() => BooruPreviewWork.RunAsync(Dispatcher,
            () => DecodeThumbnailForTests is { } decode
                ? decode(key.Post, key.Target.Edge, key.Target.Crop, () => DecodeThumbnail(bytes, key.Target, limits.MaximumPixels), token)
                : DecodeThumbnail(bytes, key.Target, limits.MaximumPixels),
            decoded =>
            {
                if (_closed || _bitmapsHidden || _model.Search.View.ResultRevision != revision
                    || !_bitmaps.TryGetValue(key, out CachedBitmap? current) || current != pending
                    || (_savedTileOriginals.TryGetValue(key, out SavedTileOriginal? adopted) && adopted.Bitmap is not null)
                    || !_resultPreviews.TryGetValue(key.Post, out ResultPreview? live) || live.Target != key.Target
                    || live.Row is not { } latest || !ReferenceEquals(latest.PreviewBytes, bytes)) return false;
                BooruPreviewTreatment currentTreatment = PreviewTreatment(latest.Post);
                live.SetTreatment(currentTreatment);
                if (currentTreatment == BooruPreviewTreatment.Hide)
                {
                    WithdrawResultPreview(live);
                    return false;
                }
                bool accepted = decoded.Bitmap is { } bitmap && PreviewPixelBudget.Shared.TryShow(bitmap, PreviewOwner.BooruGrid, direct: true);
                pending.Bitmap = accepted ? decoded.Bitmap : null;
                if (!accepted && decoded.Bitmap is { } rejected)
                    pending.RejectedBitmapBytes = MediaTileThumbnails.BitmapBytes(rejected);
                if (decoded.Bitmap is null && !decoded.PixelLimit)
                    _model.Search.ReportPreviewDecodeFailure(revision, key.Post, bytes);
                pending.State = accepted ? BooruPreviewState.Ready : decoded.PixelLimit ? BooruPreviewState.PixelLimit
                    : decoded.Bitmap is null ? BooruPreviewState.Unavailable : BooruPreviewState.Pending;
                BooruPreviewState displayState = pending.Bitmap is not null ? pending.State
                    : CombineNoBitmapPreviewState(pending.State, CurrentSavedTileOriginalState(key, latest, ReadGallerySampleSettings()));
                ShowPreview(live, pending.Bitmap, displayState);
                return accepted;
            }, decoded => decoded.Bitmap?.Dispose(), token), "booru.thumbnail.decode");
        if (useSavedOriginal) TryStartSavedTileOriginal(row, preview, limits);
    }

    private void ShowPreview(ResultPreview preview, Bitmap? bitmap, BooruPreviewState state)
    {
        if (!ReferenceEquals(preview.Image.Source, bitmap)) _tileHoverPreview.Clear(preview.Frame);
        preview.Frame.Classes.Set("workspace-thumb-placeholder", bitmap is null);
        if (preview.Target.Edge > 0)
        {
            if (bitmap is null) preview.Frame.ClearValue(Border.BackgroundProperty);
            else preview.Frame[!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        }
        preview.Image.Source = bitmap;
        preview.Skeleton.IsLoading = bitmap is null && state == BooruPreviewState.Loading;
        preview.Placeholder.Text = bitmap is not null ? null : BooruText.PreviewPlaceholder(state);
        preview.Frame.Child = bitmap is null && preview.Presentation.Treatment != BooruPreviewTreatment.Hide
            ? preview.PlaceholderHost : preview.Presentation;
        if (preview.IsInViewport && preview.Row is { } row) RecordSavedTabVisibility(row, bitmap is not null);
    }

    private void WithdrawResultPreview(ResultPreview preview)
    {
        if (preview.Row is not { } row) return;
        _visiblePreviewAttempts.Remove(row.Post.Identity);
        preview.Row = null; // A later allowance must rebind the preview even when its encoded bytes are unchanged.
        ShowPreview(preview, null, BooruPreviewState.None);
        var key = (row.Post.Identity, preview.Target);
        if (_bitmaps.Remove(key, out CachedBitmap? cached)) cached.Dispose();
        if (_savedTileOriginals.Remove(key, out SavedTileOriginal? savedOriginal)) savedOriginal.Dispose();
    }

    private void ClearResultPreviewSources()
    {
        _tileHoverPreview.Clear();
        foreach (ResultPreview preview in _resultPreviews.Values)
        {
            preview.Image.Source = null;
            preview.SetTreatment(BooruPreviewTreatment.Hide, resetReveal: true);
        }
    }

    /// <summary>
    /// Marks media type and withdrawal status on the result preview. The grid supplies a separate layer so its marks
    /// follow the same privacy treatment as its caption.
    /// </summary>
    private static Control WithPreviewCorners(Control preview, BooruPostView post, double size, Panel? overlay = null)
    {
        string? kind = BooruText.PreviewKind(post);
        string? withdrawn = post.IsDeleted ? Texts.T("booru.post.deleted") : post.IsBanned ? Texts.T("booru.post.banned") : null;
        if (kind == null && withdrawn == null) return preview;
        Panel corners = overlay ?? new() { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Top, Children = { preview } };
        Border badge = WorkspaceChips.CreateCornerBadge("BooruResultKind:" + post.PostId,
            overlay is null ? HorizontalAlignment.Right : HorizontalAlignment.Left, VerticalAlignment.Top);
        badge.Margin = overlay is null ? new Thickness(0, 4, 4, 0) : new Thickness(4, 4, 0, 0);
        badge.IsVisible = kind != null;
        ((TextBlock)badge.Child!).Text = kind;
        corners.Children.Add(badge);
        Border mark = WorkspaceChips.CreateCornerMark("BooruResultWithdrawn:" + post.PostId, HorizontalAlignment.Left,
            overlay is null ? VerticalAlignment.Bottom : VerticalAlignment.Top);
        mark.Margin = overlay is null
            ? new Thickness(WorkspaceMetrics.Space4, 0, 0, WorkspaceMetrics.Space4)
            : new Thickness(WorkspaceMetrics.Space4, kind is null ? WorkspaceMetrics.Space4 : WorkspaceMetrics.Space24 + WorkspaceMetrics.Space4, 0, 0);
        WorkspaceChips.SetCornerMark(mark, withdrawn == null ? null : WorkspaceChips.MarkWithdrawn, withdrawn);
        corners.Children.Add(mark);
        return corners;
    }

    private static string Size(long bytes) => SizeText.Format(bytes);

    private static (Bitmap? Bitmap, bool PixelLimit) DecodeThumbnail(byte[] bytes, ThumbnailTarget target, int maximumPixels)
    {
        try
        {
            using MemoryStream stream = new(bytes, writable: false);
            using SKManagedStream managedStream = new(stream, disposeManagedStream: false);
            using SKCodec? codec = SKCodec.Create(managedStream);
            if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0) return default;
            if ((long)codec.Info.Width * codec.Info.Height > maximumPixels) return (null, true);
            PixelSize display = ImageOrientation.DisplaySize(codec);
            return (ImageOrientation.DecodeScaled(codec, ThumbnailDecodeSize(display, target.Edge, target.Crop)), false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException) { return default; }
    }

    internal static PixelSize ThumbnailDecodeSize(PixelSize image, int edge, bool crop)
    {
        int longest = Math.Max(image.Width, image.Height);
        int shortest = Math.Min(image.Width, image.Height);
        // Keep the entire bitmap for the hover preview. Give common crop ratios enough
        // pixels to fill the slot while bounding the extra pixels for panoramas.
        double scale = Math.Min(1d, crop ? Math.Min((double)edge / shortest, 2d * edge / longest) : (double)edge / longest);
        return new PixelSize(Math.Max(1, (int)Math.Ceiling(image.Width * scale)), Math.Max(1, (int)Math.Ceiling(image.Height * scale)));
    }

    private void PruneBitmaps()
    {
        foreach (var key in _bitmaps.Keys.Where(key => !_resultPreviews.TryGetValue(key.Post, out ResultPreview? preview)
            || preview.Target != key.Target && (preview.Target.Edge != 0 || preview.Target.Crop != key.Target.Crop
                || _bitmaps[key].State != BooruPreviewState.Pending)).ToArray())
        {
            CachedBitmap obsolete = _bitmaps[key];
            _bitmaps.Remove(key);
            if (obsolete.Bitmap is not null && _resultPreviews.TryGetValue(key.Post, out ResultPreview? preview)
                && ReferenceEquals(preview.Image.Source, obsolete.Bitmap))
                preview.Image.Source = null;
            obsolete.Dispose();
        }
        bool keepSavedOriginals = _resultView == BooruResultView.Grid && _tileSize == MediaTileSize.Large
            && _decodeSavedOriginal is not null;
        foreach (var key in _savedTileOriginals.Keys.Where(key => !keepSavedOriginals
            || !_resultPreviews.TryGetValue(key.Post, out ResultPreview? preview)
            || preview.Row is { Load: not BooruRowLoad.AlreadyLoaded }
            || (preview.Target != key.Target && (preview.Target.Edge != 0 || preview.Target.Crop != key.Target.Crop
                || _savedTileOriginals[key].State != BooruPreviewState.Pending))).ToArray())
        {
            SavedTileOriginal obsolete = _savedTileOriginals[key];
            _savedTileOriginals.Remove(key);
            if (obsolete.Bitmap is not null && _resultPreviews.TryGetValue(key.Post, out ResultPreview? preview)
                && ReferenceEquals(preview.Image.Source, obsolete.Bitmap))
                preview.Image.Source = null;
            obsolete.Dispose();
        }
    }

    internal int DecodedBitmapCountForTests =>
        _bitmaps.Count + _savedTileOriginals.Values.Count(entry => entry.Bitmap is not null);
    internal bool BitmapsHiddenForTests => _bitmapsHidden;
    internal BooruMediaSidebar MediaSidebarForTests => _mediaSidebar;
    internal Func<BooruPostKey, int, bool, Func<(Bitmap? Bitmap, bool PixelLimit)>, CancellationToken, (Bitmap? Bitmap, bool PixelLimit)>? DecodeThumbnailForTests { get; set; }
    internal void ForceRebuildForTests() => Render(force: true);

    /// <summary>
    /// Releases all decoded result thumbnails, inline gallery bitmaps and sidebar preview bitmaps while
    /// the Booru page or main window is hidden. Keeps search rows and their active encoded preview bytes.
    /// </summary>
    internal void ReleaseHiddenBitmaps()
    {
        if (_closed || _bitmapsHidden) return;
        _bitmapsHidden = true;
        _resultViewer?.SuspendPlayback(true);
        _visiblePreviewAttempts.Clear();
        _tileHoverPreview.Clear();
        foreach (ResultPreview preview in _resultPreviews.Values)
        {
            preview.Skeleton.IsLoading = false;
            preview.Image.Source = null;
            preview.Row = null;
            preview.Frame.Child = preview.PlaceholderHost;
            preview.Frame.Classes.Set("workspace-thumb-placeholder", true);
        }
        foreach (CachedBitmap cached in _bitmaps.Values) cached.Dispose();
        _bitmaps.Clear();
        foreach (SavedTileOriginal saved in _savedTileOriginals.Values) saved.Dispose();
        _savedTileOriginals.Clear();
        _gallery.ReleaseHiddenPictures();
        _mediaSidebar.ReleaseHiddenPicture();
        _sidebarPreviewTarget = _galleryPreviewTarget = null;
        _model.Search.ReleaseParkedPreviews();
        _sidebarContent = null;
    }

    /// <summary>Re-decodes retained previews and resumes visible preview requests after memory release.</summary>
    internal void RestoreVisibleBitmaps()
    {
        if (_closed || !_bitmapsHidden) return;
        _bitmapsHidden = false;
        _resultViewer?.SuspendPlayback(false);
        BooruSearchView view = _model.Search.View;
        if (_renderedResultRevision != view.ResultRevision)
        {
            Render(force: false);
            _gallery.RestoreHiddenPictures();
            return;
        }
        ImmutableArray<BooruResultRowView> shown = view.VisibleRows;
        BooruGallerySampleLimits limits = ReadGallerySampleSettings();
        _renderedGridDisplayLimits = limits.DisplayLimits;
        foreach (BooruResultRowView row in shown)
            if (_resultPreviews.TryGetValue(row.Post.Identity, out ResultPreview? preview))
                UpdatePreview(row, preview, limits);
        if (_resultView == BooruResultView.Gallery && !shown.IsEmpty)
        {
            RebuildGallery(view);
            _gallery.RestoreHiddenPictures();
        }
        RenderMediaSidebar(view);
    }

    // ---- watcher cards ------------------------------------------------------------------------------------

    private static bool WatcherFindingsCurrent(BooruWorkbenchModel.WatcherBinding binding, BooruWatcherView watcher) =>
        watcher.FindingsRevision == binding.List.FindingsRevision
        && ReferenceEquals(watcher.FindingsFilter, binding.Content?.Snapshot.Filter);

    private Control CreateWatcherCard(BooruWorkbenchModel.WatcherBinding binding, BooruWatcherRowView row,
        (BooruAccountScope? Scope, string? GrantProblem, string? CheckProblem) account, bool findingsCurrent, bool checkReportExpanded)
    {
        BooruWatcherListModel model = binding.List;
        BooruWatcherView watcher = row.Watcher;
        DateTimeOffset? cooling = model.ActiveCooldown(watcher);
        // The query line names the card; the border itself carries no name, so the query is read once.
        Border card = new() { Name = "BooruWatcher:" + watcher.WatcherId };
        card.Classes.Add("workspace-card");
        StackPanel panel = new() { Spacing = WorkspaceTokens.Space(8) };

        Grid head = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceTokens.Space(8) };
        head.Children.Add(new SelectableTextBlock
        {
            Text = watcher.Query, Classes = { "mono", "card-title" }, TextWrapping = TextWrapping.Wrap
        });
        bool accountBlocked = BooruWatcherPresentation.AccountProblem(watcher, account.GrantProblem) is not null;
        BooruWatcherStatus status = BooruWatcherPresentation.Status(watcher.Status, accountBlocked, _watcherSessionPaused);
        Border chip = new()
        {
            Child = new TextBlock { Text = status == BooruWatcherStatus.Error && accountBlocked
                ? Texts.T("downloads.watcher.state.Blocked") : BooruText.WatcherStatus(status, cooling is not null) },
            VerticalAlignment = VerticalAlignment.Top
        };
        chip.Classes.Add("workspace-status");
        chip.Classes.Add("status-pill");
        switch (status)
        {
            case BooruWatcherStatus.Active or BooruWatcherStatus.Checking:
                chip.Classes.Add("status-watching");
                chip.Classes.Add("workspace-status-active");
                break;
            case BooruWatcherStatus.Paused:
                chip.Classes.Add("status-paused");
                chip.Classes.Add("workspace-status-warning");
                break;
            case BooruWatcherStatus.Cooldown:
                if (cooling is not null)
                {
                    chip.Classes.Add("status-paused");
                    chip.Classes.Add("workspace-status-warning");
                }
                else
                {
                    chip.Classes.Add("status-watching");
                    chip.Classes.Add("workspace-status-active");
                }
                break;
            case BooruWatcherStatus.Error:
                chip.Classes.Add("status-error");
                chip.Classes.Add("workspace-status-error");
                break;
            default:
                chip.Classes.Add("workspace-status-none");
                break;
        }
        Grid.SetColumn(chip, 1);
        head.Children.Add(chip);
        panel.Children.Add(head);

        DateTimeOffset now = _model.Services.Clock.GetUtcNow();
        TextBlock schedule = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" } };
        bool showNext = !_watcherSessionPaused && (status != BooruWatcherStatus.Error || !accountBlocked);
        void ShowSchedule(DateTimeOffset at) => schedule.Text = FormatWatcherSchedule(watcher, showNext, at);
        ShowSchedule(now);
        _watcherRelativeTimes.Add(ShowSchedule);
        if (watcher.LastCheckedAt is not null || watcher.NextCheckAt is not null || watcher.PauseUntilUtc is not null)
        {
            // The exact times also for keyboard and screen reader: the line itself is no focus stop.
            string exact = WatcherSchedule(watcher, showNext, DisplayTime.Exact, DisplayTime.Exact);
            ToolTip.SetTip(ViewportToolTip.OpenAbove(schedule), exact);
            AutomationProperties.SetHelpText(schedule, exact);
        }
        panel.Children.Add(schedule);
        BooruWatcherCheckReportExpander checkReport = new()
        {
            Name = "BooruWatcherCheckReport:" + watcher.WatcherId, IsExpanded = checkReportExpanded
        };
        _watcherCheckReports.Add(watcher.WatcherId, checkReport);
        panel.Children.Add(checkReport);
        if (findingsCurrent)
            panel.Children.Add(new TextBlock
            {
                Text = Texts.T("booru.ui.watcher.hits", watcher.HitCount, watcher.LocalLinkCount), Classes = { "workspace-meta" }
            });
        if (findingsCurrent && watcher.HiddenCount > 0)
            panel.Children.Add(new TextBlock { Text = Texts.T("booru.content.hidden", watcher.HiddenCount),
                Classes = { "workspace-meta" } });
        if (findingsCurrent && watcher.LatestPostId is { } latest)
        {
            TextBlock latestFinding = new()
            {
                Name = $"BooruWatcherLatest:{watcher.WatcherId}:{latest}",
                Text = Texts.T("booru.ui.watcher.latest", latest),
                Classes = { "workspace-meta" }, Focusable = true,
                [!Control.FocusAdornerProperty] = new DynamicResourceExtension("Workspace.InsetViewportFocusAdorner")
            };
            panel.Children.Add(latestFinding);
            BooruPostKey identity = new(binding.Source.ProviderId, binding.Source.InstanceId, latest);
            bool CurrentFinding() => !_closed && card.IsAttachedToVisualTree() && IsEffectivelyVisible && ReferenceEquals(_tabs.SelectedItem, _watchersTab)
                && ReferenceEquals(DisplayedWatcherBinding, binding) && WatcherFindingsCurrent(binding, watcher)
                && CanNavigateWatcher?.Invoke(binding.Source) != false
                && model.View is { Status: BooruWatcherListStatus.Ready } current
                && current.Rows.Any(item => item.WatcherId == watcher.WatcherId && item.Watcher.LatestPostId == latest);
            async Task<bool> AuthorizeFindingAsync() =>
                CurrentFinding() && await model.CanOpenFindingAsync(watcher.WatcherId, identity) && CurrentFinding();
            bool MayOpenFinding() => CurrentFinding() && !model.SourceWithheld;
            async Task OpenFindingGalleryAsync()
            {
                if (!MayOpenFinding() || !await AuthorizeFindingAsync()) return;
                long revision = model.FindingsRevision;
                await OpenExactInputAsync(binding.Source, BooruInputMode.Post, latest,
                    () => !_closed && model.FindingsRevision == revision && !model.SourceWithheld);
            }
            bool HasSavedOriginal() => watcher.LatestPostSaved ?? _isPostSavedInMedia?.Invoke(identity) ?? false;
            string? findingUrl = BooruPostLinks.TryCanonical(identity, out string address) ? address : null;
            ContextMenuHost.InstallForMedia(latestFinding, () =>
            {
                var shell = TopLevel.GetTopLevel(latestFinding) as MainWindow;
                bool pending = shell != null && MayOpenFinding() && HasSavedOriginal();
                ContextMenu Build(GalleryEntry? entry, bool resolving, ContextMenu? existing = null)
                {
                    Dictionary<MediaMenuAction, Func<Task>> handlers = new();
                    if (entry != null) shell!.AddResolvedMediaActions(handlers, entry, latestFinding, MayOpenFinding);
                    if (MayOpenFinding()) handlers[MediaMenuAction.Open] = OpenFindingGalleryAsync;
                    if (findingUrl is { } url)
                    {
                        handlers[MediaMenuAction.OpenProviderPost] = async () => { if (await AuthorizeFindingAsync()) await OpenLinkAsync(url); };
                        handlers[MediaMenuAction.CopyProviderPost] = async () => { if (await AuthorizeFindingAsync()) await CopyLinkAsync(url); };
                    }
                    var target = entry != null ? MediaMenuTarget.Of(entry)
                        : new MediaMenuTarget(BooruMediaIdentity.Thread(identity), null, null, latest, null, null, null, null);
                    return MediaSurfaceMenu.Build(MediaMenuSurface.Watcher, target, CurrentFinding, handlers,
                        present: MediaFileActions.IsPresent(entry), hasProviderPost: findingUrl != null,
                        configure: facts => (entry != null ? shell!.ResolvedMediaMenuFacts(facts, entry) : facts) with
                        {
                            GalleryUsesRemotePreview = MayOpenFinding(),
                            FileUnavailableReason = resolving ? Texts.T("reader.sidebar.loading") : null
                        }, existingMenu: existing, showLocalRows: pending);
                }
                ContextMenu menu = Build(null, pending);
                if (pending)
                    MediaSurfaceMenu.ResolveWhenOpened(menu, MayOpenFinding, async token =>
                        await AuthorizeFindingAsync() ? await shell!.ResolveBooruMenuOriginalAsync(identity, token) : null,
                        entry => Build(entry, resolving: false, existing: menu));
                return menu;
            });
            latestFinding.DoubleTapped += (_, e) =>
            {
                e.Handled = true;
                OpenActions.Start(OpenFindingGalleryAsync, "booru.watcher.gallery");
            };
            latestFinding.KeyDown += (_, e) =>
            {
                if (!ItemActivation.IsPrimaryKey(e)) return;
                e.Handled = true;
                OpenActions.Start(OpenFindingGalleryAsync, "booru.watcher.gallery");
            };
            if (ShowWatcherFindings is null && _showInMedia != null
                && HasSavedOriginal())
                panel.Children.Add(CreateShowInMediaAction(WatcherShowInMediaPrefix + watcher.WatcherId,
                    Texts.T("booru.ui.watcher.showInMediaFor", latest, watcher.Query), identity,
                    CurrentFinding, AuthorizeFindingAsync));
            if (findingUrl is { } latestUrl)
                panel.Children.Add(CreateLinkActions(WatcherOpenPrefix + watcher.WatcherId, WatcherCopyPrefix + watcher.WatcherId, latestUrl,
                    Texts.T("booru.ui.watcher.latestOpenFor", latest, watcher.Query),
                    Texts.T("booru.ui.watcher.latestCopyFor", latest, watcher.Query), binding.Source.ProviderName, AuthorizeFindingAsync));
        }
        if (!watcher.BaselineEstablished)
            panel.Children.Add(new TextBlock { Text = Texts.T("booru.ui.watcher.baseline"), Classes = { "workspace-help" } });
        if (watcher.BudgetLimited)
            panel.Children.Add(new TextBlock { Text = Texts.T("booru.ui.watcher.budget"), Classes = { "workspace-help" } });
        if (cooling is { } until)
        {
            TextBlock cooldown = new()
            {
                Text = Texts.T("booru.ui.watcher.cooldown", DisplayTime.Compact(until, now)),
                TextWrapping = TextWrapping.Wrap, Classes = { "workspace-warning" }
            };
            _watcherRelativeTimes.Add(at => cooldown.Text = Texts.T("booru.ui.watcher.cooldown", DisplayTime.Compact(until, at)));
            string exactCooldown = Texts.T("booru.ui.watcher.cooldown", DisplayTime.Exact(until));
            ToolTip.SetTip(ViewportToolTip.OpenAbove(cooldown), exactCooldown);
            AutomationProperties.SetHelpText(cooldown, exactCooldown);
            panel.Children.Add(cooldown);
        }
        if (model.SourceWithheld)
            panel.Children.Add(new TextBlock { Text = BooruText.WatcherBlock(BooruWatcherBlock.SourceWithheld, null),
                TextWrapping = TextWrapping.Wrap, Classes = { "workspace-warning" } });
        if (watcher.Status == BooruWatcherStatus.Error)
            panel.Children.Add(new TextBlock { Text = Texts.T("booru.ui.watcher.error", BooruText.CodeText(watcher.ErrorCode)), Classes = { "workspace-error" } });
        if (row.Message is { } message)
        {
            TextBlock text = new() { Text = BooruText.Notice(message), TextWrapping = TextWrapping.Wrap };
            text.Classes.Add(message.Kind switch
            {
                BooruNoticeKind.Success => "workspace-status-success",
                BooruNoticeKind.Warning => "workspace-warning",
                BooruNoticeKind.Error => "workspace-error",
                _ => "workspace-meta"
            });
            // Announced through the persistent watcher notice line (_watcherNoticeText); this rebuilt line would stay silent.
            panel.Children.Add(text);
        }

        WrapPanel actions = new() { Classes = { "workspace-toolbar" } };
        bool CurrentTarget(BooruWatcherListView current) => !_closed && IsWatchersTabSelected
            && ReferenceEquals(DisplayedWatcherBinding, binding)
            && current.Rows.Any(item => item.WatcherId == watcher.WatcherId && item.Watcher.Query == watcher.Query);
        bool Current() => card.IsAttachedToVisualTree() && IsEffectivelyVisible
            && model.View is { Status: BooruWatcherListStatus.Ready } current && CurrentTarget(current);
        bool CanNavigate() => CanNavigateWatcher?.Invoke(binding.Source) ?? true;
        void ReportUnavailable()
        {
            if (TryBeginLinkAction(out long revision)) SetLinkNote(("booru.ui.status.unavailable", string.Empty, true), revision);
        }
        Button openSearch = WatcherButton(WatcherSearchPrefix + watcher.WatcherId, "downloads.watcher.runSearch",
            "downloads.watcher.runSearchFor", watcher.Query, BooruWatcherBlock.None, null, async () =>
            {
                if (!Current()) return;
                if (CanNavigate()) await OpenExactInputAsync(binding.Source, BooruInputMode.Tags, watcher.Query);
                else ReportUnavailable();
            }, "search");
        actions.Children.Add(openSearch);
        if (ShowWatcherFindings is { } showFindings)
            actions.Children.Add(WatcherButton(WatcherFindingsPrefix + watcher.WatcherId, "downloads.watcher.viewFindings",
                "downloads.watcher.viewFindingsFor", watcher.Query, BooruWatcherBlock.None, null, () =>
                {
                    if (Current() && (!CanNavigate() || !showFindings(binding.Source, watcher.WatcherId))) ReportUnavailable();
                    return Task.CompletedTask;
                }, "list"));
        BooruWatcherBlock checkBlock = model.CheckBlock(row);
        Button check = WatcherButton(CheckPrefix + watcher.WatcherId, "booru.ui.watcher.checkNow", BooruText.WatcherCheckName(watcher),
            watcher.Query, checkBlock, cooling, async () =>
            {
                if (Current() && ResolveWatcherAccount?.Invoke(binding.Services).CheckProblem is null)
                    await model.CheckNowAsync(watcher.WatcherId);
            }, CommandCatalog.Get("watch.check").Icon,
            unavailableReason: account.CheckProblem is null ? null : Texts.T(account.CheckProblem));
        RegisterWorkViewAction(check, "booru.watcher.check-now", _watcherWorkViewActions);
        actions.Children.Add(check);
        if (accountBlocked && account.Scope is { } scope && OpenWatcherAccount is { } openAccount)
        {
            bool StillRequested() => CurrentTarget(model.View) && ResolveWatcherAccount?.Invoke(binding.Services).Scope == scope;
            actions.Children.Add(WatcherButton(WatcherAccountPrefix + watcher.WatcherId, "downloads.watcher.account",
                "plugins.list.accountFor", binding.Source.ProviderName, BooruWatcherBlock.None, null, () =>
                {
                    if (IsEffectivelyVisible && CanNavigate() && StillRequested()) openAccount(scope, StillRequested);
                    return Task.CompletedTask;
                }, "settings"));
        }
        if (watcher.Status == BooruWatcherStatus.Paused)
        {
            Button resume = WatcherButton(ResumePrefix + watcher.WatcherId,
                "booru.ui.watcher.resume", "booru.ui.watcher.resumeFor",
                watcher.Query, model.ResumeBlock(row), cooling,
                async () => { if (Current()) await model.ResumeAsync(watcher.WatcherId); }, CardMenuIcons.Resume);
            RegisterWorkViewAction(resume, "booru.watcher.pause", _watcherWorkViewActions);
            actions.Children.Add(resume);
        }
        else
        {
            Button pause = WatcherButton(PausePrefix + watcher.WatcherId, "booru.ui.watcher.pause", "booru.ui.watcher.pauseFor",
                watcher.Query, model.PauseBlock(row), cooling,
                async () => { if (Current()) await model.PauseAsync(watcher.WatcherId); }, CardMenuIcons.Pause);
            RegisterWorkViewAction(pause, "booru.watcher.pause", _watcherWorkViewActions);
            actions.Children.Add(pause);
        }
        string removeIcon = CommandCatalog.Get("watch.remove").Icon;
        Button remove = WatcherButton(RemovePrefix + watcher.WatcherId, "command.watch.remove", "booru.ui.watcher.removeFor",
            watcher.Query, model.RemoveBlock(row), cooling,
            () => { if (Current()) model.RequestRemoval(watcher.WatcherId); return Task.CompletedTask; }, removeIcon);
        AutomationProperties.SetName(remove, CommandCatalog.Label("watch.remove") + " · " + watcher.Query);
        RegisterWorkViewAction(remove, "booru.watcher.remove", _watcherWorkViewActions);
        actions.Children.Add(remove);
        if (BooruWatcherListModel.CanRestartFromNow(watcher))
        {
            Button restart = WatcherButton(RestartPrefix + watcher.WatcherId, "booru.ui.watcher.restart", "booru.ui.watcher.restartFor",
                watcher.Query, model.RestartBlock(row), cooling,
                async () => { if (Current()) await model.RestartFromNowAsync(watcher.WatcherId); }, CardMenuIcons.Restart);
            RegisterWorkViewAction(restart, "booru.watcher.restart", _watcherWorkViewActions);
            actions.Children.Add(restart);
        }
        Button watcherMenu = new() { Name = "BooruWatcherActions:" + watcher.WatcherId };
        string watcherMenuName = Texts.T("plugins.actions") + " · " + watcher.Query;
        IconButtons.Apply(watcherMenu, "more-horizontal", watcherMenuName);
        actions.Children.Add(watcherMenu);
        panel.Children.Add(actions);

        if (row.ConfirmingRemoval)
        {
            Border confirm = new();
            confirm.Classes.Add("workspace-warning");
            StackPanel confirmPanel = new() { Spacing = WorkspaceTokens.Space(8) };
            confirmPanel.Children.Add(new TextBlock { Text = Texts.T("booru.ui.watcher.removeAsk", watcher.Query), TextWrapping = TextWrapping.Wrap });
            confirmPanel.Children.Add(new TextBlock
            {
                Name = RemoveNoteName,
                Text = Texts.T("booru.ui.watchers.removeNote"),
                TextWrapping = TextWrapping.Wrap
            });
            WrapPanel confirmActions = new() { Classes = { "workspace-toolbar" } };
            // Safe answer first; it also gets the focus when the question opens (RenderWatchers).
            string removeHelp = Texts.T("booru.ui.watcher.removeAsk", watcher.Query) + " " + Texts.T("booru.ui.watchers.removeNote");
            Button no = new() { Name = RemoveCancelPrefix + watcher.WatcherId, Content = Texts.T("booru.ui.cancel") };
            CommandBindings.EnsureIconBeforeText(no, "x");
            AutomationProperties.SetHelpText(no, removeHelp);
            no.Click += (_, _) => model.CancelRemoval(watcher.WatcherId);
            Button yes = new() { Name = RemoveConfirmPrefix + watcher.WatcherId, Content = CommandCatalog.Label("watch.remove") };
            CommandBindings.EnsureIconBeforeText(yes, removeIcon);
            yes.Classes.Add("danger");
            AutomationProperties.SetName(yes, Texts.T("booru.ui.watcher.removeFor", watcher.Query));
            AutomationProperties.SetHelpText(yes, removeHelp);
            yes.IsEnabled = model.RemoveBlock(row) == BooruWatcherBlock.None;
            yes.Click += async (_, _) =>
            {
                if (Current()) await model.ConfirmRemovalAsync(watcher.WatcherId);
            };
            foreach (Control action in DialogFooter.Order(yes, [no])) confirmActions.Children.Add(action);
            confirmPanel.Children.Add(confirmActions);
            confirm.Child = confirmPanel;
            panel.Children.Add(confirm);
        }
        card.Child = panel;
        bool MenuCurrent() => Current() && (!findingsCurrent || WatcherFindingsCurrent(binding, watcher));
        AttachCardMenu(card, watcherMenu, fromTrigger =>
            MenuCurrent() ? ComposeWatcherMenu(card, watcher.WatcherId, watcherMenuName, MenuCurrent, fromTrigger) : null);
        ConfigureWatcherCard(card, watcher.Query, () =>
        {
            if (!Current()) return;
            if (CanNavigate()) TryPrepareExactInput(binding.Source, BooruInputMode.Tags, watcher.Query);
            else ReportUnavailable();
        });
        return card;
    }

    internal static string FormatWatcherSchedule(BooruWatcherView watcher, bool showNext, DateTimeOffset now) =>
        WatcherSchedule(watcher, showNext, value => WatcherListTime(value, now), value => DisplayTime.Compact(value, now),
            value => WatcherListTime(NextCheckShown(value, now), now, roundHours: watcher.Status == BooruWatcherStatus.Active));

    private static string WatcherSchedule(BooruWatcherView watcher, bool showNext, Func<DateTimeOffset, string> formatCheck,
        Func<DateTimeOffset, string> formatUntil, Func<DateTimeOffset, string>? formatNext = null)
    {
        string last = watcher.LastCheckedAt is { } checkedAt ? formatCheck(checkedAt) : Texts.T("booru.ui.watcher.never");
        string lastCheck = Texts.T("booru.ui.watcher.lastCheck", last);
        if (watcher.PauseUntilUtc is { } pausedUntil)
            return lastCheck + " · " + Texts.T("downloads.watcher.pausedUntil", formatUntil(pausedUntil));
        if (!showNext) return lastCheck;
        string next = watcher.Status == BooruWatcherStatus.Paused ? Texts.T("booru.ui.watcher.pausedNext")
            : watcher.NextCheckAt is { } nextAt ? (formatNext ?? formatCheck)(nextAt) : Texts.T("booru.ui.watcher.notScheduled");
        return lastCheck + " · " + Texts.T("booru.ui.watcher.nextCheck", next);
    }

    /// <summary>A next check that is already due is shown as "in 1 min", never as a past time ("next check: 3 min ago").</summary>
    internal static DateTimeOffset NextCheckShown(DateTimeOffset nextAt, DateTimeOffset now) =>
        nextAt <= now ? now + TimeSpan.FromMinutes(1) : nextAt;

    private static string WatcherListTime(DateTimeOffset value, DateTimeOffset now, bool roundHours = false)
    {
        TimeSpan remaining = value - now;
        if (remaining.Duration() >= TimeSpan.FromDays(1))
        {
            DateTimeOffset local = value.ToLocalTime();
            string pattern = local.Year == now.ToLocalTime().Year
                ? DisplayTime.MonthDayPattern(Texts.Culture) : DisplayTime.DatePattern(Texts.Culture);
            return local.ToString(pattern, Texts.Culture);
        }
        if (remaining <= TimeSpan.Zero) return DisplayTime.List(value, now);
        (long amount, string unitKey) = ReaderDateText.DurationParts(remaining);
        // Round approximate future hours so a six-hour cadence does not read as five hours just after a check.
        if (roundHours && remaining.TotalHours >= 1)
            amount = (long)Math.Round(remaining.TotalHours, MidpointRounding.AwayFromZero);
        return Texts.T("booru.watcher.time.future", Texts.T(unitKey, Math.Max(1L, amount)));
    }

    private static Button WatcherButton(string name, string labelKey, string nameKey, string query, BooruWatcherBlock block,
        DateTimeOffset? cooling, Func<Task> action, string icon, string? unavailableReason = null)
    {
        string? why = unavailableReason ?? (block == BooruWatcherBlock.None ? null : BooruText.WatcherBlock(block, cooling));
        Button button = new() { Name = name, Content = Texts.T(labelKey), IsEnabled = why is null };
        CommandBindings.EnsureIconBeforeText(button, icon, wrapLabel: true);
        string accessible = Texts.T(nameKey, query);
        AutomationProperties.SetAutomationId(button, name);
        AutomationProperties.SetName(button, accessible);
        ToolTip.SetTip(button, why ?? accessible);
        ToolTip.SetShowOnDisabled(button, true);
        if (why is not null) AutomationProperties.SetHelpText(button, why);
        button.Click += async (_, _) => await action();
        return button;
    }

    // ---- lifetime ----------------------------------------------------------------------------------------------

    /// <summary>Drops derived local-tag indexes, popups and unshown decoded bitmaps while hidden in the tray.</summary>
    internal void ReleaseHiddenState()
    {
        if (_closed) return;
        DismissLocalTags();
        _localTags.Clear();
        _tileHoverPreview.Clear();
        PruneBitmaps();
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        DetachSuggestionEvents();
        DisposePreviewPrivacy();
        CancelTabDrag();
        CloseSearchMemory();
        DismissSearchPopups();
        _pageMenu.Dispose();
        _galleryMenu.Dispose();
        _selectionMenu.Dispose();
        _previousPageMenu?.Dispose();
        _inlineToolbarFocus?.Dispose();
        DismissResultViewer();
        _gallery.Dispose();
        DisposeMediaSidebar();
        DismissTileHoverPreview();
        _hoverPlayback?.Dispose();
        Interlocked.Increment(ref _linkActionRevision);
        _clock.Stop();
        _clock.Tick -= OnClockTick;
        LayoutUpdated -= OnClockLayoutUpdated;
        DetachGridPreviewLayout();
        _keyContextHost.Dispose();
        DisposeResultTagMenus();
        foreach (SearchTabControl tab in _searchItems.Values) tab.Dispose();
        _model.Search.EnsureSearchTab = null;
        ChromeChanged = null;
        ReviewCurrentBuild = null;
        ReviewUnavailableReason = null;
        OpenPluginDetails = null;
        Texts.Changed -= OnTextsChanged;
        ShortcutService.Changed -= OnModelChanged;
        _model.Search.Changed -= OnModelChanged;
        _model.WatchersChanged -= OnModelChanged;
        _tileHoverPreview.Configure(false);
        ClearResultPreviewSources();
        foreach (CachedBitmap cached in _bitmaps.Values) cached.Dispose();
        foreach (SavedTileOriginal saved in _savedTileOriginals.Values) saved.Dispose();
        _resultPreviews.Clear();
        _resultStatuses.Clear();
        _bitmaps.Clear();
        _savedTileOriginals.Clear();
        if (_ownsModel) _model.Dispose();
    }
}
