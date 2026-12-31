using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

/// <summary>
/// The tagging page (PT2, PLAN-POWER-TAGGEN §1.3): a thin working page over the tagging queue. It shows the progress, edits the
/// stamp set, lists the entries with their state (open, finished, skipped) and lets the user reorder, remove and clear them;
/// "Start tagging" hands over to the gallery (<see cref="StartTagging"/>, the seam of the tagging mode). The queue work itself is
/// <see cref="TaggingQueueController"/>; this class only shows it. The header plan sets tab order in reading order.
/// </summary>
public sealed partial class TaggingPage : UserControl, IDisposable
{
    private readonly DesktopSessionHost _host;
    private readonly TaggingQueueController _queueWork;
    private readonly StackPanel _addAndHelp = HeaderGroup("TaggingAddAndHelp");
    private readonly StackPanel _actions = HeaderGroup("TaggingActions");
    private readonly TaggingHeader _header;
    private readonly StackPanel _listPresentation = HeaderGroup("TaggingListPresentation");
    private readonly Grid _listColumn = new() { Name = "TaggingListColumn" };
    private readonly Border _listInset = new() { ClipToBounds = true };
    private readonly WorkspaceBanner _error = new() { Name = "TaggingError", ShowSeverityIcon = true, IsVisible = false };
    private readonly WorkspaceEmptyState _queueWait =
        WorkspaceEmptyState.Create("TaggingQueueWait", string.Empty, iconRole: "clock");
    private readonly TextBlock _errorText = new() { Name = "TaggingErrorText", Classes = { "workspace-error" }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _errorSource = new() { Name = "TaggingErrorSource", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
    private readonly Button _retryLoad = new() { Name = "TaggingRetryLoad", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TaggingProgressDock _progress = new() { Name = "TaggingProgress",
        [!DockPanel.HorizontalSpacingProperty] = new DynamicResourceExtension("Workspace.Space.4") };
    private readonly TaggingHeaderCounter _progressText = new TaggingHeaderCounter { Name = "TaggingProgressText", Classes = { "tnum" },
        VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Left }.MetaText();
    private readonly ProgressBar _bar = new TaggingProgressTrack() { Name = "TaggingProgressBar", Minimum = 0, Maximum = 100,
        MinWidth = TaggingHeaderSettings.ProgressTrackFloor, Height = 4, MinHeight = 0, MaxHeight = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _start = new TaggingActivationButton() { Name = "TaggingStart", Classes = { "primary" },
        FontWeight = FontWeight.SemiBold, BorderThickness = default };
    private readonly ComboBox _filter = new() { Name = "TaggingFilter", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly HelpButton _help = new() { Name = "TaggingHelp", HelpKey = "help.taggingPage" };
    private readonly Grid _columnHeader = new() { Name = "TaggingColumns", ColumnDefinitions = TaggingQueueRowView.BuildColumns(true), ColumnSpacing = TaggingQueueRowView.ColumnGap, Margin = new Thickness(12, 0, 12, 0),
        // A right-click between the header words has to find the header too (it carries the column menu), so it takes a transparent fill.
        Background = Brushes.Transparent };
    private readonly Border _columnHeaderSurface = new() { Name = "TaggingColumnHeaderSurface", Classes = { "workspace-table-header" } };
    private readonly ListBox _list = new TaggingResultList() { Name = "TaggingList", Classes = { "tagging-table" }, SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock _empty = new() { Name = "TaggingEmpty" };
    private readonly WorkspaceEmptyState _emptyState = new()
        { Name = "TaggingEmptyState", Classes = { "workspace-empty-icon-state" }, IconRole = "tag", IsVisible = false };
    // Empty-state actions side by side, centred; they wrap to a second line on a narrow page instead of running off both edges (like the Media page's).
    private readonly StackPanel _emptyActions = new()
        { Name = "TaggingEmptyActions", Classes = { "workspace-empty-actions" }, Spacing = WorkspaceMetrics.Space8 };
    private readonly Button _emptyMedia = new() { Name = "TaggingEmptyMedia" };
    private readonly Button _emptyHow = new() { Name = "TaggingEmptyHow", Classes = { "link" } };
    private readonly Button _emptyReviewSkipped = new() { Name = "TaggingEmptyReviewSkipped" };
    private readonly Button _emptyShowAll = new() { Name = "TaggingEmptyShowAll" };
    private readonly Button _emptyMore = new() { Name = "TaggingEmptyMore" };
    private readonly TextBlock _status = new() { Name = "TaggingStatus", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TaggingThumbnails _thumbnails;
    private readonly IDisposable _keyContext;
    private MediaLibraryUserData? _userData;
    private bool _compactTable;
    // TQ6: the Type and Group columns stand only while the shown rows differ in them (they said the same thing on every row of a typical queue).
    private bool _showKindColumn = true, _showGroupColumn = true;
    private IReadOnlyList<TaggingQueueRow> _rows = Array.Empty<TaggingQueueRow>();
    private bool _localizing, _refreshPosted;
    private bool _keyboardStartFocus;
    private string? _startContext;
    private Action? _pendingStartReturn;

    internal TaggingPage(DesktopSessionHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _taggingThreadTitles = new(host.OpenArchiveReaderAsync);
        QueueActions = [_groupManage, _clearDone, _clear];
        SelectionActions = [_selTag, _selDone, _selStamp];
        _panelFit = ReaderSettingsPreferences.Gallery(_host.Config);
        _queueWork = new TaggingQueueController(host);
        _thumbnails = new TaggingThumbnails(_lifetime.Token, host.ProfileDirectory)
        {
            PosterCacheDirectory = System.IO.Path.Combine(host.ProfileDirectory, "cache", "video-posters-v1")
        };
        AttachBooruPreviewPolicy();
        Name = "TaggingPage";
        // Every key of the page runs in the "tagging" context, as the commands of its queue list are declared (tagging.remove, media.tile-size.*): a default
        // that a saved binding took away only elsewhere (a partial yield) stays active here (EffectiveShortcutBindings.EnterKeyContext).
        _keyContext = MeowChan.Desktop.Controls.KeyContextHost.Install(this, _ => "tagging");
        _header = BuildHeader();
        // A translated Continue button can grow inside the same walk slot.
        // The pair then takes the difference from the track without changing
        // its own desired size, so the header needs the new button width.
        _start.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged && Math.Abs(e.NewSize.Width - _startNaturalWidth) > 1)
                _header.InvalidateMetrics();
        };
        Content = BuildLayout();
        AttachedToVisualTree += (_, _) => AttachLocalPreviewPrivacy();
        DetachedFromVisualTree += (_, _) => DetachLocalPreviewPrivacy();
        _start.GotFocus += (_, e) =>
        {
            _keyboardStartFocus = e.NavigationMethod != NavigationMethod.Pointer;
            UpdateStart();
        };
        _start.LostFocus += (_, _) =>
        {
            _keyboardStartFocus = false;
            UpdateStart();
        };
        ToolTip.SetShowOnDisabled(_start, true);
        _start.Click += (_, _) => OpenActions.Start(() => StartAsync(null), "tagging.start");
        _filter.SelectionChanged += (_, _) => { if (!_localizing) { Render(); RefreshWorkView(); } };
        InitializeGrid();
        InitializeQueueDrag(_list);
        InitializeQueueDrag(_grid);
        InitializeCommands();
        InitializeColumns();
        InitializeGroups();
        InitializeStamp();
        InitializeEmptyStates();
        InitializeWorkView();
        Texts.Changed += OnLanguageChanged;
        _host.StateChanged += OnHostChanged;
        Localize();
        Render();
    }

    /// <summary>
    /// Opens the gallery over the open entries, starting where the queue's cursor stands (the shell's walk-through, PT1). The tagging
    /// mode of PT3 replaces what the shell passes here; the page only moves the cursor first when the user picked an entry.
    /// </summary>
    internal Func<TaggingWalkScope, Task>? StartTagging { get; set; }
    /// <summary>"Add…": the shell opens the media page, where a selection is added to the queue.</summary>
    internal Action? AddRequested { get; set; }
    /// <summary>The profile's tags, favourites and ratings as the media page reads them (passive, in memory); the tag counts come from it. Null: no counts.</summary>
    internal Func<MediaLibraryUserData>? ReadUserData { get; set; }
    /// <summary>
    /// The media index the media page holds in memory (null while it has not been built or read yet). Queue entries without an in-memory
    /// attachment revision key use this index. A missing or ambiguous match leaves the tag count unknown (a dash).
    /// </summary>
    internal Func<IReadOnlyList<MediaLibraryEntry>?>? ReadIndexEntries { get; set; }

    internal TagQueueSnapshot Queue => _queueWork.Queue;
    internal IReadOnlyList<TaggingQueueRow> Rows => _rows;
    internal ListBox List => _list;
    internal Button StartButton => _start;
    internal ComboBox FilterBox => _filter;
    internal TextBlock StatusText => _status;
    internal TextBlock ProgressText => _progressText;
    internal Border ErrorPanel => _error;
    internal TextBlock ErrorSourceText => _errorSource;
    internal Button RetryLoadButton => _retryLoad;
    internal bool IsBusy => _queueWork.Busy || _queueWork.Loading;

    internal TaggingQueueFilter Filter
    {
        get => _filter.SelectedIndex is >= 0 and <= (int)TaggingQueueFilter.Untagged ? (TaggingQueueFilter)_filter.SelectedIndex : TaggingQueueFilter.All;
        set => _filter.SelectedIndex = (int)value;
    }

    private TaggingHeader BuildHeader()
    {
        AutomationProperties.SetAutomationId(_bar, "TaggingProgressBar");
        DockPanel.SetDock(_progressText, Dock.Right);
        _progress.Children.Add(_progressText);
        _progress.Children.Add(_bar);
        var walk = new TaggingHeaderPair(_start, _progress, WorkspaceMetrics.Space8, 0,
            TaggingHeaderSettings.ProgressTrackFloor, firstAuto: true, secondAutoMin: true,
            secondMaxSpan: TaggingHeaderSettings.ProgressTrackMax - TaggingHeaderSettings.ProgressTrackFloor) { Name = "TaggingWalk" };
        walk.Initialize();

        _filter.SelectionBoxItemTemplate = new FuncDataTemplate<string>((value, _) =>
            new IconLabel(CommandBindings.IconFromKey("filter", deferMask: true), new TrimTipTextBlock { Text = value }));
        _group.MaxWidth = TaggingHeaderSettings.GroupMaxWidth;
        _filter.MaxWidth = TaggingHeaderSettings.FilterMaxWidth;
        var filters = new TaggingHeaderPair(_group, _filter, WorkspaceMetrics.Space8,
            TaggingHeaderSettings.GroupMinWidth, TaggingHeaderSettings.FilterMinWidth,
            firstPreferred: () => _groupNaturalWidth) { Name = "TaggingResultFilters" };
        filters.Initialize();
        return new TaggingHeader([walk, _addAndHelp, BuildStamp(), filters, _actions, BuildSelectionBar(), _listPresentation, _selMore],
            ReadHeaderMetrics, ProjectHeader, InvalidateHeaderMetrics)
        {
            Name = "TaggingHeader",
            HoldProjection = () => OpenSelectionMenu?.IsOpen == true
        };
    }

    private long _focusWalkInputRevision;

    private Grid BuildLayout()
    {
        void NoteFocusWalkInput()
        {
            if (!_rendering) ++_focusWalkInputRevision;
        }
        _list.SelectionChanged += (_, _) => NoteFocusWalkInput();
        _grid.SelectionChanged += (_, _) => NoteFocusWalkInput();
        AddHandler(PointerPressedEvent, (_, _) => NoteFocusWalkInput(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) => NoteFocusWalkInput(), RoutingStrategies.Tunnel, handledEventsToo: true);

        _error.Child = new StackPanel { [!StackPanel.SpacingProperty] = new DynamicResourceExtension("Workspace.Space.8"), Children = { _errorText, _errorSource, _retryLoad } };
        AutomationProperties.SetLiveSetting(_errorText, AutomationLiveSetting.Assertive);
        AutomationProperties.SetLiveSetting(_errorSource, AutomationLiveSetting.Polite);

        // The first row uses the shared page-title inset (LY-03).
        StackPanel header = _sectionsHeader = new() { Name = "TaggingSections",
            [!StackPanel.SpacingProperty] = new DynamicResourceExtension("Workspace.Space.16"),
            [!MarginProperty] = new DynamicResourceExtension(WorkspaceTokens.InsetPageHeading) };
        // A confirmation belongs immediately after its trigger row, before the next major section.
        StackPanel queueControls = new() { Name = "TaggingQueueControls",
            [!StackPanel.SpacingProperty] = new DynamicResourceExtension("Workspace.Space.8"),
            Children = { _header, BuildTaggingFeedback(), BuildClearConfirmation() } };
        AutomationProperties.SetAccessibilityView(header, AccessibilityView.Content);
        AutomationProperties.SetHeadingLevel(header, 1);
        header.Children.Add(queueControls);
        header.Children.Add(_error);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        _list.ItemTemplate = RowTemplate();
        _list.ContainerPrepared += (_, e) =>
        {
            TaggingQueueRow? row = e.Container.DataContext as TaggingQueueRow ?? (e.Index >= 0 && e.Index < _rows.Count ? _rows[e.Index] : null);
            if (e.Container is ListBoxItem item && row != null)
            {
                AutomationProperties.SetName(item, row.AccessibleName);
                (_, _, string? decisions) = DecisionOf(row.Item);
                string details = row.AccessibleDetails(TagCountOf(row.Item));
                AutomationProperties.SetHelpText(item, decisions == null ? details : details + " · " + decisions);
            }
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        _empty.Classes.Add(WorkspaceEmptyState.TextClass);
        _emptyState.Children.Add(_empty);
        _emptyActions.Children.Add(_emptyShowAll);
        _emptyActions.Children.Add(_emptyReviewSkipped);
        _emptyActions.Children.Add(_emptyMedia);
        _emptyActions.Children.Add(_emptyMore);
        _emptyState.Children.Add(_emptyActions);
        _emptyState.Children.Add(_emptyHow);
        _emptyHow.HorizontalAlignment = HorizontalAlignment.Center;
        Panel body = new();
        body.Children.Add(_list);
        body.Children.Add(_grid);
        Panel listArea = new() { Name = "TaggingListArea" };
        AutomationProperties.SetAutomationId(listArea, "TaggingListArea");
        AutomationProperties.SetAutomationId(_header, "TaggingHeader");
        AutomationProperties.SetAutomationId(_columnHeader, "TaggingColumns");
        _columnHeaderSurface.Child = _columnHeader;
        Grid table = new() { Name = "TaggingTable", RowDefinitions = new RowDefinitions("Auto,*"), Children = { _columnHeaderSurface } };
        Grid.SetRow(body, 1);
        table.Children.Add(body);
        Border surface = new() { Name = "TaggingListSurface", Child = table, Classes = { "workspace-section-flush" } };
        AutomationProperties.SetAutomationId(surface, "TaggingListSurface");
        _queueWait.IsVisible = false;
        listArea.Children.Add(surface);
        listArea.Children.Add(_queueWait);

        Border list = _listInset;
        list.Child = listArea;
        bool dockSizeChanged = false;
        DeferredLayoutUpdate resizeBody = new(() =>
        {
            if (_queueWork.Ended) return;
            if (dockSizeChanged)
            {
                dockSizeChanged = false;
                ApplyPanelLayout();
            }
            UpdateTableLayout(list.Bounds.Width + list.Margin.Left + list.Margin.Right);
        });
        void RequestDockLayout()
        {
            dockSizeChanged = true;
            resizeBody.Request();
        }
        SizeChanged += (_, e) => { if (e.WidthChanged || e.HeightChanged) RequestDockLayout(); };
        // A side dock narrows the header. Its resulting wrap height only matters to the bottom dock.
        header.SizeChanged += (_, e) => { if (e.HeightChanged && _panelDockState.WasOnSide != true) RequestDockLayout(); };
        list.SizeChanged += (_, e) => { if (e.WidthChanged) resizeBody.Request(); };
        Grid.SetRow(_listColumn, 1);
        _listColumn.Children.AddRange([list, _emptyState]);
        _panelBody.Children.AddRange([header, _listColumn, _panelHandle]);
        return _panelBody;
    }

    private FuncDataTemplate<TaggingQueueRow> RowTemplate()
    {
        bool kind = _showKindColumn, group = _showGroupColumn;
        return new FuncDataTemplate<TaggingQueueRow>((_, _) => new TaggingQueueRowView(_thumbnails, TagCountOf,
            ShowPreviewColumn, _compactTable, kind, group, decisionOf: DecisionOf) { LoadThreadTitle = ReadTaggingThreadTitleAsync });
    }

    /// <summary>The number of own media tags of an entry, or null when the tag store is not known (shown as a dash).</summary>
    internal int? TagCountOf(TagQueueItem item)
    {
        return _userData?.OwnTagCount(MediaTagSubjects.Of(EntryOf(item)));
    }

    private IReadOnlyList<MediaLibraryEntry>? _resolverSource;
    private TagQueueKeyResolver? _keyResolver;

    internal bool HasLegacyArchiveOccurrences => Queue.Items.Any(item =>
        item.AttachmentRevisionKey == null && item.PostId != null && item.Position != null);

    internal void ArchiveIndexChanged()
    {
        if (!_queueWork.Ended && HasLegacyArchiveOccurrences && !ReferenceEquals(_resolverSource, ReadIndexEntries?.Invoke()))
        {
            ReleaseKeyResolver();
            Render(keepScroll: true);
        }
    }

    private void ReleaseKeyResolver()
    {
        _keyResolver = null;
        _resolverSource = null;
    }

    internal void LeaveWorkspace()
    {
        CloseStamp();
        ReleaseKeyResolver();
    }

    /// <summary>The entry with the attachment revision key of its bound version: the stored one, else the media index's (never guessed).</summary>
    internal TagQueueItem Effective(TagQueueItem item)
    {
        if (item.AttachmentRevisionKey != null || item.PostId == null || item.Position == null) return item;
        IReadOnlyList<MediaLibraryEntry>? entries = ReadIndexEntries?.Invoke();
        if (entries == null) return item;
        if (!ReferenceEquals(entries, _resolverSource) || _keyResolver == null)
        {
            _keyResolver = new TagQueueKeyResolver(entries);
            _resolverSource = entries;
        }
        return _keyResolver.Resolve(item);
    }

    /// <summary>The media index entry the page uses for tags: <see cref="TagQueueItem.ToLibraryEntry"/> of <see cref="Effective"/>.</summary>
    internal MediaLibraryEntry EntryOf(TagQueueItem item) => Effective(item).ToLibraryEntry();

    /// <summary>
    /// Gives filenames and tag counts room at small widths. The row help text retains the group.
    /// </summary>
    private void UpdateTableLayout(double listWidth)
    {
        bool compact = TaggingQueueRowView.UseCompactColumns(listWidth);
        if (compact == _compactTable) return;
        _compactTable = compact;
        // Replacing ItemTemplate resets the virtualizing panel and discards the keyboard-focused ListBoxItem.
        // Only the widths change here. Existing and newly realized rows inherit the same column geometry.
        _list.SetValue(TaggingQueueRowView.CompactColumnsProperty, compact);
        LocalizeColumns();
    }

    // TQ6: a column that carries one value for every shown row is left out; it returns as soon as the rows differ again.
    private void UpdateOptionalColumns()
    {
        bool kind = _rows.Select(row => row.Item.Kind).Distinct().Skip(1).Any();
        bool group = _rows.Select(row => row.GroupName).Distinct().Skip(1).Any();
        if (kind == _showKindColumn && group == _showGroupColumn) return;
        _showKindColumn = kind;
        _showGroupColumn = group;
        _list.ItemTemplate = RowTemplate();
        LocalizeColumns();
    }

    /// <summary>Reads the queue file (the page was opened) and shows it. An unreadable file is shown as an error, never emptied.</summary>
    internal async Task ActivateAsync(Func<bool>? canFocus = null)
    {
        if (_queueWork.Ended || _queueWork.Loading) return;
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        var previousFocus = focus?.GetFocusedElement();
        bool first = !_queueWork.Loaded;
        if (first) ShowQueueLoading(true);
        Task load = _queueWork.LoadAsync();
        UpdateActions();
        await load;
        if (_queueWork.Ended) return;
        if (first) ShowQueueLoading(false);
        Show();
        Dispatcher.UIThread.Post(() =>
        {
            // A selection may exist when the page loads. A user who already focused Start still owns the next Space.
            if (canFocus?.Invoke() != false && !_clearConfirm.IsEffectivelyVisible && !IsKeyboardFocusWithin
                && (focus?.GetFocusedElement() is not { } current || ReferenceEquals(current, previousFocus)))
                FocusOnOpen();
        }, DispatcherPriority.Input);
        await AttachSuggestionAvailabilityAsync();
    }

    /// <summary>Retries the queue read without presenting a failed read as an empty queue.</summary>
    internal async Task RetryLoadAsync()
    {
        if (!_queueWork.CanReload) return;
        bool hadFocus = _retryLoad.IsFocused;
        ShowQueueLoading(true);
        _retryLoad.IsEnabled = false;
        UpdateActions();
        await _queueWork.LoadAsync();
        if (_queueWork.Ended) return;
        ShowQueueLoading(false);
        Show();
        // The banner (and with it the button that had the focus) is gone when the file could be read: the keyboard goes on to the list.
        if (!hadFocus) return;
        if (_queueWork.ErrorText == null) FocusOnOpen();
        else if (_retryLoad.IsEffectivelyEnabled) _retryLoad.Focus(); // still unreadable: the button the keyboard was on stays its place
    }

    /// <summary>Shows the host's last committed queue and, on return from the walk, any independently committed tags.</summary>
    internal void Refresh(bool refreshTags = false) =>
        OpenActions.Start(() => RefreshQueueAsync(refreshTags), "tagging.queue.refresh");

    private async Task RefreshQueueAsync(bool refreshTags)
    {
        int cursor = Queue.Cursor;
        bool changed = await _queueWork.RefreshAsync();
        if (_queueWork.Ended) return;
        if (changed) Show(keepScroll: Queue.Cursor != cursor);
        else
        {
            if (refreshTags)
            {
                MediaLibraryUserData? userData = ReadUserData?.Invoke();
                if (!ReferenceEquals(userData?.TagSnapshot, _userData?.TagSnapshot))
                {
                    _userData = userData;
                    Render(keepScroll: true);
                }
            }
            UpdateStampUndo();
            UpdateSuggestionButton(); // The display confidence threshold can change independently of the queue.
        }
    }

    private void OnHostChanged()
    {
        if (_refreshPosted || _queueWork.Ended) return;
        _refreshPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshPosted = false;
            if (IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not Window { WindowState: WindowState.Minimized })
                Refresh(refreshTags: true);
        }, DispatcherPriority.Background);
    }

    // TQ1: opening the page selects nothing (a selection raises the selection bar with its destructive "Remove"); the keyboard lands on Start,
    // the one primary action, or on the list when there is nothing to start. A row the person selected keeps its selection and focus.
    internal void FocusOnOpen()
    {
        if (_queueWork.Ended || !IsEffectivelyVisible) return;
        if (_rows.Count > 0 && ActiveList.IsEffectivelyVisible && ActiveList.SelectedIndex >= 0)
            (ActiveList.ContainerFromIndex(ActiveList.SelectedIndex) as Control ?? ActiveList).Focus();
        else if (PrimaryEmptyAction is { IsEffectivelyEnabled: true } recommendation) recommendation.Focus();
        else if (_start.IsEffectivelyEnabled) _start.Focus();
        else if (_rows.Count > 0 && ActiveList.IsEffectivelyVisible) ActiveList.Focus();
        else if (_retryLoad.IsEffectivelyVisible && _retryLoad.IsEffectivelyEnabled) _retryLoad.Focus();
        else _filter.Focus();
    }

    // A focus fallback has no effect on the result selection.
    internal bool FocusListPane(NavigationMethod method)
    {
        FocusContent(method: method);
        return ActiveList.IsKeyboardFocusWithin;
    }

    internal void FocusContent(TagQueueKey? preferred = null, NavigationMethod method = NavigationMethod.Unspecified)
    {
        if (_queueWork.Ended || !IsEffectivelyVisible) return;
        if (_rows.Count == 0 || !ActiveList.IsEffectivelyVisible)
        {
            _filter.Focus(method);
            return;
        }
        TaggingQueueRow row = _rows.FirstOrDefault(result => result.Key == preferred)
            ?? Lead ?? _rows.FirstOrDefault(result => result.Next) ?? _rows[0];
        ListBox list = ActiveList;
        if (list.ContainerFromItem(row) == null) list.UpdateLayout();
        list.ScrollIntoView(row);
        Control? target = list.ContainerFromItem(row);
        if (target == null)
        {
            list.UpdateLayout();
            target = list.ContainerFromItem(row);
        }
        (target ?? list).Focus(method);
    }

    internal Action CaptureFocusWalkReturn(Func<bool> isCurrent)
    {
        _pendingStartReturn = null;
        ListBox list = ActiveList;
        Vector? offset = QueueOffset;
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        Control? origin = focus?.GetFocusedElement() as Control;
        TagQueueKey? focusedKey = FocusedResultKey();
        HashSet<TagQueueKey> selected = SelectedKeys().ToHashSet();
        TagQueueKey? lead = Lead?.Key;
        bool CanRestore() => isCurrent() && !_queueWork.Ended && IsEffectivelyVisible;

        void RestoreSelection()
        {
            // A decision can hide a selected row during the walk and undo can make it visible again.
            if (!SelectedKeys().ToHashSet().SetEquals(_rows.Where(row => selected.Contains(row.Key)).Select(row => row.Key)))
                Render(selected.ToArray(), lead, keepScroll: true);
        }

        return () =>
        {
            if (!CanRestore()) return;
            long inputRevision = _focusWalkInputRevision;
            IInputElement? waitingFocus = focus?.GetFocusedElement();
            bool fromStart = ReferenceEquals(origin, _start);
            bool Current() => CanRestore() && inputRevision == _focusWalkInputRevision;

            OpenActions.Start(RestoreAsync, "tagging.walk.return");

            async Task RestoreAsync()
            {
                // Decisions in the walk can advance the queue revision. Restore against that refreshed
                // projection, keeping any new page input authoritative while the read and layout settle.
                await RefreshQueueAsync(refreshTags: true);
                await Dispatcher.UIThread.InvokeAsync(Restore, DispatcherPriority.Background);
            }

            void Restore()
            {
                if (!Current()) return;
                if (fromStart && focus?.GetFocusedElement() is { } current && !ReferenceEquals(current, waitingFocus)) return;
                RestoreSelection();
                if (ReferenceEquals(list, ActiveList)) RestoreQueueOffset(offset);
                if (fromStart)
                {
                    if (_start.Focus()) return;
                    // Loading or a queue command can keep Start disabled across the close. Resume after UpdateActions.
                    if (IsBusy) _pendingStartReturn = Restore;
                    else FocusContent();
                    return;
                }
                if (focusedKey is { } key && (_rows.FirstOrDefault(row => row.Key == key) ?? Lead) is { } result
                    && ActiveList.ContainerFromItem(result) is { } container && container.Focus()) return;
                if (focusedKey == null && origin is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                    && origin.FindAncestorOfType<TaggingPage>() == this && origin.Focus()) return;
                FocusContent(focusedKey);
            }
        };
    }

    private Vector? QueueOffset => (ActiveList.Scroll as ScrollViewer)?.Offset;

    private void RestoreQueueOffset(Vector? offset)
    {
        if (offset is not { } saved || !IsEffectivelyVisible) return;
        ActiveList.UpdateLayout(); // realize the current extent before restoring a possibly far-away offset
        if (ActiveList.Scroll is not ScrollViewer scroll) return;
        scroll.Offset = saved;
        ActiveList.UpdateLayout(); // materialize the row in the restored viewport before looking up its container
    }

    private TagQueueKey? FocusedResultKey() =>
        ResultItem(TopLevel.GetTopLevel(ActiveList)?.FocusManager?.GetFocusedElement())?.DataContext is TaggingQueueRow row ? row.Key : null;

    // The queue changed (loaded, refreshed or written): the list, the progress, the stamp and the view placement follow it.
    private void Show(bool keepScroll = false)
    {
        _userData = ReadUserData?.Invoke();
        ApplyTileAppearance();
        Render(keepScroll: keepScroll);
        PrepareTaggingPreviews();
        RefreshWorkView();
        ApplyPendingSelect();
    }

    // The selection that stays over a new set of rows is the shown list's (by key); a change of view hands the old list's keys over.
    private void Render(TagQueueKey[]? carry = null, TagQueueKey? carryLead = null, bool keepScroll = false)
    {
        Vector? offset = keepScroll ? QueueOffset : null;
        TagQueueSnapshot queue = _queueWork.Queue;
        bool hadResultFocus = ActiveList.IsKeyboardFocusWithin;
        bool hadSelectionFocus = _selectionBar.IsKeyboardFocusWithin || OpenSelectionMenu != null;
        CloseOpenMenus();
        TagQueueKey? focused = FocusedResultKey();
        TagQueueKey[] selected = carry ?? SelectedKeys();
        TagQueueKey? lead = carry != null ? carryLead : Lead?.Key;
        bool hadRows = _rows.Count > 0;
        _rendering = true;
        try
        {
            RenderGroups();
            CaptureScope(queue);
            _rows = TaggingQueueView.Rows(queue, Filter, _effectiveScope, _selectedGroupId, _ungroupedSelected);
            // The async gallery handoff can only narrow the open entries offered by this render.
            HashSet<TagQueueKey> openKeys = _rows.Where(row => row.Item.State == TagQueueState.Open).Select(row => row.Key).ToHashSet();
            _visibleOpenScope = item => openKeys.Contains(item.Key);
            UpdateOptionalColumns();
            // Only the shown list is bound: the other one holds no rows (no tiles or rows built behind the scenes).
            // Clear both native selection collections before replacing ItemsSource. Avalonia can retain the old
            // selected item until the new containers are materialized; adding the carried row then used to leave
            // the stale row beside it, making the counter grow every time the work view was revisited.
            ListBox hidden = _viewMode == TaggingViewMode.Grid ? _list : _grid;
            hidden.SelectedItems?.Clear();
            hidden.SelectedItem = null;
            ActiveList.SelectedItems?.Clear();
            ActiveList.SelectedItem = null;
            hidden.ItemsSource = null;
            ActiveList.ItemsSource = _rows;
            if (selected.Length > 0)
            {
                HashSet<TagQueueKey> keep = selected.ToHashSet();
                TaggingQueueRow? leadRow = lead is { } stands ? _rows.FirstOrDefault(row => row.Key == stands) : null;
                if (leadRow != null && keep.Contains(leadRow.Key)) ActiveList.SelectedItems?.Add(leadRow);
                foreach (TaggingQueueRow row in _rows.Where(row => keep.Contains(row.Key) && !ReferenceEquals(row, leadRow))) ActiveList.SelectedItems?.Add(row);
                if (leadRow != null && !keepScroll) ActiveList.ScrollIntoView(leadRow);
            }
        }
        finally { _rendering = false; }
        TaggingQueueCounts counts = TaggingQueueView.Counts(queue, _selectedGroupId, _ungroupedSelected, Scope);
        string count = TaggingQueueView.ProgressCount(counts);
        string progressName = Texts.T("tagging.page.progressName");
        _progressText.Text = Texts.T("tagging.page.progress.compact", Texts.Number(counts.Reviewed), Texts.Number(counts.Count));
        _progressText.Reserve(Texts.T("tagging.page.progress.compact", counts.Count, counts.Count));
        AutomationProperties.SetName(_progressText, progressName + " · " + count);
        string breakdown = TaggingQueueView.ProgressText(counts);
        ToolTip.SetTip(_progressText, breakdown);
        AutomationProperties.SetHelpText(_progressText, breakdown);
        _bar.Value = counts.Share * 100;
        string percent = TaggingQueueView.PercentText(counts);
        ToolTip.SetTip(_bar, percent + " · " + breakdown);
        AutomationProperties.SetName(_bar, progressName);
        AutomationProperties.SetHelpText(_bar, count + " · " + percent + " · " + breakdown);
        string filter = TaggingQueueView.FilterText(Filter);
        ToolTip.SetTip(_filter, filter);
        AutomationProperties.SetHelpText(_filter, filter);
        _header.InvalidateMetrics();
        bool empty = _rows.Count == 0;
        if (hadRows != !empty && _panelAtBottom) ApplyPanelLayout();
        _emptyState.IsVisible = empty && _queueWork.Loaded && _queueWork.ErrorText == null;
        _list.IsVisible = !empty && _viewMode == TaggingViewMode.List;
        _grid.IsVisible = !empty && _viewMode == TaggingViewMode.Grid;
        _columnHeader.IsVisible = !empty && _viewMode == TaggingViewMode.List;
        _columnHeaderSurface.IsVisible = _columnHeader.IsVisible;
        _taggingView.Refresh();
        RenderEmptyState(queue);
        RenderStamp();
        _errorText.Text = _queueWork.ErrorText;
        _errorSource.Text = _queueWork.ErrorSource;
        _errorSource.IsVisible = !string.IsNullOrEmpty(_errorSource.Text);
        _retryLoad.IsVisible = _queueWork.ErrorText != null;
        _retryLoad.IsEnabled = _queueWork.CanReload;
        UpdateActions();
        // Error visibility is work-view gated, so refresh it after the text has been replaced.
        RefreshWorkView();
        if (hadResultFocus || hadSelectionFocus && SelectedCount == 0) FocusContent(focused);
        RestoreQueueOffset(offset);
        RebindPanel();
    }

    private TagQueueKey[] SelectedKeys() => ActiveList.SelectedItems?.OfType<TaggingQueueRow>().Select(row => row.Key).ToArray() ?? Array.Empty<TagQueueKey>();

    private bool CanChange => _queueWork.CanChange;

    private Func<TagQueueItem, bool>? _visibleOpenScope;

    private bool CanStart => CanChange && StartTagging != null
        && TaggingQueueView.Resume(Queue, _selectedGroupId, _ungroupedSelected, _visibleOpenScope) != null;

    private string NoOpenInView => Texts.T(Filter == TaggingQueueFilter.Untagged && _rows.Count == 0
        ? "tagging.page.filterEmpty.untagged" : "tagging.page.start.noVisibleOpen");

    private void UpdateActions()
    {
        _startContext = TaggingQueueView.LastShown(_queueWork.Queue, _selectedGroupId, _ungroupedSelected, _visibleOpenScope)?.Description;
        UpdateStart();
        RefreshCommandStates();
        RefreshPanelActions();
        UpdateStampUndo();
        UpdateStampPinState();
        UpdateSelectionBar();
        if (!IsBusy && _pendingStartReturn is { } restore)
        {
            _pendingStartReturn = null;
            Dispatcher.UIThread.Post(restore, DispatcherPriority.Input);
        }
    }

    private void UpdateStart()
    {
        string? label = TaggingQueueView.StartLabel(_queueWork.Queue, _selectedGroupId, _ungroupedSelected, _visibleOpenScope);
        _start.IsEnabled = label != null && CanStart;
        CommandBindings.ApplyLabeled(_start, "tagging.start", label ?? Texts.T("command.tagging.start"), tip =>
        {
            if (_startContext != null) tip += " · " + _startContext;
            if (_keyboardStartFocus && _start.IsEnabled) tip += " · " + Texts.T("tagging.page.start.space");
            if (!_start.IsEnabled)
            {
                string reason = (_queueWork.ErrorText != null || IsBusy || label != null, _emptyKind) switch
                {
                    (true, _) => Texts.T("tagging.menu.reason.notReady"),
                    (false, TaggingEmptyKind.GroupEmpty) => _empty.Text ?? Texts.T("queue.empty"),
                    (false, _) when Filter != TaggingQueueFilter.All || Scope != null || _selectedGroupId != null || _ungroupedSelected => NoOpenInView,
                    _ => Texts.T(_queueWork.Queue.Count == 0 ? "queue.empty" : "queue.allDone")
                };
                tip += " · " + reason;
            }
            return tip;
        }, keyContext: "tagging", wrapLabel: true);
        if (_start.Content is IconLabel startLabel) startLabel.Label.TextTrimming = TextTrimming.None;
        _header.InvalidateMetrics();
    }

    private void ShowQueueLoading(bool loading)
    {
        _queueWait.IsVisible = loading && _rows.Count == 0;
        if (_queueWait.IsVisible) _queueWait.Sentence!.Text = Texts.T("tagging.page.loading");
        ShowStatus(loading && !_queueWait.IsVisible ? Texts.T("tagging.page.loading") : null);
    }

    private void ShowStatus(string? text)
    {
        _status.Text = text;
        _status.IsVisible = !string.IsNullOrEmpty(text);
        UpdateTaggingFeedbackVisibility();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_queueWork.Ended) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_queueWork.Ended) return;
            ShowStatus(null);
            Localize();
            Show();
        });
    }

    private void Localize()
    {
        _localizing = true;
        try
        {
            int filter = Math.Max(0, _filter.SelectedIndex);
            _filter.ItemsSource = Enum.GetValues<TaggingQueueFilter>().Select(TaggingQueueView.FilterText).ToArray();
            _filter.SelectedIndex = filter;
            if (_sectionsHeader != null) AutomationProperties.SetName(_sectionsHeader, Texts.T("nav.tagging"));
            AutomationProperties.SetName(_filter, Texts.T("tagging.page.filter"));
            AutomationProperties.SetName(_list, Texts.T("tagging.page.listName"));
            LocalizeEmptyStates();
            _retryLoad.Content = Texts.T("action.retry");
            CommandBindings.EnsureIconBeforeText(_retryLoad, "refresh-cw");
            AutomationProperties.SetName(_retryLoad, Texts.T("action.retry"));
            LocalizeGroups();
            LocalizeColumnTrigger();
            _help.Refresh();
            LocalizeColumns();
            LocalizeCommands();
            LocalizeView();
            LocalizeStamp();
            LocalizeSelection();
            LocalizePanel();
            _stampUndo.Content = Texts.T("tags.quick.undo");
        }
        finally { _localizing = false; }
    }

    private void LocalizeColumns()
    {
        // The same helper as the rows, so header and rows stand on the same columns and the same gap (preview shown or not).
        bool showGroup = _showGroupColumn && !_compactTable;
        _columnHeader.ColumnDefinitions = TaggingQueueRowView.BuildColumns(ShowPreviewColumn, _compactTable, _showKindColumn, showGroup);
        _columnHeader.ColumnSpacing = TaggingQueueRowView.ColumnGap;
        _columnHeader.Children.Clear();
        string[] keys = { "", "tagging.page.col.preview", "tagging.page.col.kind", "tagging.page.col.name", "tagging.page.col.source", "tagging.page.col.group", "tagging.page.col.tags", "tagging.page.col.state", "archive.columns.rating" };
        for (int column = 0; column < keys.Length; column++)
        {
            // The preview column has no header word: the picture needs none, and "Preview" / "Vorschau" does not fit 56 dip (the column
            // menu keeps the word).
            // One line per header word: a narrow column trims it with the full word as the tooltip instead of breaking the word over two lines.
            TextBlock header = new TrimTipTextBlock
            {
                Text = column switch { 0 => "#", 1 => string.Empty, _ => Texts.T(keys[column]) }, Classes = { "workspace-meta" },
                TextAlignment = column is 0 or 6 ? TextAlignment.Right : TextAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = column == 0 ? TaggingQueueRowView.NumberMargin(ShowPreviewColumn, _showKindColumn)
                    : column == 6 ? TaggingQueueRowView.TagsMargin(showGroup) : default
            };
            header.IsVisible = (column != 1 || ShowPreviewColumn) && (column != 2 || _showKindColumn) && (column != 5 || showGroup);
            Grid.SetColumn(header, column);
            _columnHeader.Children.Add(header);
        }
        // The list items name themselves (number, file, state); the header row is only a visual aid.
        AutomationProperties.SetAccessibilityView(_columnHeader, AccessibilityView.Raw);
    }

    /// <summary>The window closes: the page stops following the host and the language.</summary>
    internal void End() => Dispose();

    /// <summary>Releases the key-context lease, menus and cancellation lifetime owned by this page.</summary>
    public void Dispose()
    {
        if (_queueWork.Ended) return;
        LeaveWorkspace();
        _pendingStartReturn = null;
        _queueWork.End();
        if (_suggestionAvailability != null) _suggestionAvailability.Changed -= OnSuggestionAvailabilityChanged;
        DetachLocalPreviewPrivacy();
        DetachBooruPreviewPolicy();
        _keyContext.Dispose();
        EndTagging();
        // The page owns the follow delay; an in-flight load disposes its own source.
        _panelFollowDelay?.Cancel();
        _panelFollowDelay?.Dispose();
        _panelFollowDelay = null;
        CancelPanelLoadSource();
        _panelPointerFocus?.Dispose();
        StopPanel();
        _menuHost?.Dispose();
        _gridMenuHost?.Dispose();
        _tagDialog?.Dispose();
        _tagDialog = null;
        EndColumns();
        PopupToggle.Close(_emptyMore);
        _selectionMenuHost?.Dispose();
        _groupManageHost?.Dispose();
        _lifetime.Cancel();
        _boundaryLifetime?.Dispose();
        _boundaryLifetime = null;
        _lifetime.Dispose();
        Texts.Changed -= OnLanguageChanged;
        _host.StateChanged -= OnHostChanged;
        ToolbarCustomization.Changed -= OnToolbarCustomizationChanged;
        if (_sharedStamp != null) _sharedStamp.Changed -= OnSharedStampChanged;
    }

    private sealed class TaggingProgressDock : DockPanel
    {
        protected override Type StyleKeyOverride => typeof(DockPanel);

        protected override Size MeasureOverride(Size availableSize)
        {
            Size desired = base.MeasureOverride(availableSize);
            // A remeasure can change the count's width while the dock's arranged bounds stay the same.
            InvalidateArrange();
            return desired;
        }
    }

    private sealed class TaggingProgressTrack : ProgressBar
    {
        protected override Type StyleKeyOverride => typeof(ProgressBar);

        // Semi sizes the indicator from the last arranged width. Keep the
        // track's requested width independent of that drawing and of its value.
        protected override Size MeasureOverride(Size availableSize) =>
            base.MeasureOverride(new Size(MinWidth, availableSize.Height));
    }
}
