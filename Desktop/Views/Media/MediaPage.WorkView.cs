using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    private WorkView _workView = WorkView.Advanced;
    private bool _workViewRegistered, _openingHeaderMenu;
    private readonly Dictionary<MenuItem, Control> _selectionMenuSources = new();
    private readonly Button _more = new()
    {
        Name = "MediaMore",
        VerticalAlignment = VerticalAlignment.Center, IsVisible = false, Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight }
    };
    private readonly Button _selMore = new()
    {
        Name = "MediaSelectionMore",
        VerticalAlignment = VerticalAlignment.Center, IsVisible = false, Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight }
    };
    // The fields of the filter surface that a view may hold back, opened by this toggle until the view changes (R13: nothing is saved).
    private readonly ToggleButton _moreFilters = new() { Name = "MediaMoreFilters", IsVisible = false, Classes = { "bar-flat", "toolbar-toggle" } };

    /// <summary>The view this page last applied (Advanced until the shell applies the window's view).</summary>
    internal WorkView CurrentWorkView => _workView;

    internal bool HasFooterNavigation { get; init; }

    /// <summary>Applies <paramref name="view"/>; <paramref name="viewChanged"/> also closes what the user opened for the previous view.</summary>
    internal void ApplyWorkView(WorkView view, bool viewChanged)
    {
        if (_lifetime.IsCancellationRequested) return;
        bool wasEnabled = PanelEnabled;
        _workView = view;
        if (wasEnabled != PanelEnabled)
        {
            SyncPanelToggle();
            ApplyLayoutPlan();
        }
        if (viewChanged) _moreFilters.IsChecked = false;
        RefreshWorkView();
    }

    private void RegisterWorkViewIds()
    {
        WorkViewElement.SetId(_nameFilter, "media.search");
        WorkViewElement.SetId(_filters, "media.filter.toggle");
        WorkViewElement.SetId(_sort, "media.sort");
        WorkViewElement.SetId(_more, "media.toolbar.more");
        AutomationProperties.SetAutomationId(_more, _more.Name);
        WorkViewElement.SetId(_focus, "media.toolbar.focus");
        WorkViewElement.SetId(_refresh, "media.toolbar.refresh");
        WorkViewElement.SetId(_managedImages, "media.toolbar.managed-images");
        WorkViewElement.SetId(_openTrash, "media.toolbar.trash");
        WorkViewElement.SetId(_shuffle, "media.toolbar.shuffle");
        WorkViewElement.SetId(_missing, "media.filter.missing"); // a filter since S3: a field of the section and a chip of the active filters
        WorkViewElement.SetId(_exportAll, "media.toolbar.export-all");
        IconButtons.Record(_exportAll, CommandCatalog.Get("media.export-original").Icon);
        WorkViewElement.SetId(_sizeOverviewTool, "media.toolbar.size-overview");
        IconButtons.Record(_sizeOverviewTool, "hard-drive");
        _sizeOverviewTool.Click += (_, _) => ShowSizeOverview();
        WorkViewElement.SetId(_collections, "media.toolbar.collections");
        _collections.Click += (_, _) => RequestCollections();
        WorkViewElement.SetId(_albums, "media.toolbar.albums");
        _albums.Click += (_, _) => RequestAlbums(fromSelection: false);
        WorkViewElement.SetId(_booruOpen, "media.toolbar.booru");
        _booruOpen.Click += (_, _) => InvokeBooruOverflow();
        WorkViewElement.SetId(_booruMode, "media.toolbar.tag-list"); // MP4 (the "Booru mode" switch, since MP5 "Tag list")
        WorkViewElement.SetId(_layoutButton, "media.toolbar.layout");
        WorkViewElement.SetId(_panelToggle, "media.toolbar.panel"); // S-4: direct media-sidebar affordance beside Layout
        WorkViewElement.SetId(_queueWalk, "media.toolbar.queue-walk"); // MP3
        WorkViewElement.SetId(_taggingPageOpen, "media.toolbar.tagging-page");
        WorkViewElement.SetId(_queueAll, "media.toolbar.queue-all"); // QW-A #10: "Add all shown to the tagging queue…" was only in the chip menu and the context menus
        WorkViewElement.SetId(_mediaFolders, "media.toolbar.folders"); // QW-A #1
        _mediaFolders.Click += (_, _) => { if (!_lifetime.IsCancellationRequested) OpenMediaFoldersRequested?.Invoke(); };
        WireQueueTools();
        WorkViewElement.SetId(_kindFilter, "media.filter.kind");
        WorkViewElement.SetId(_favoritesOnly, "media.filter.favorites");
        WorkViewElement.SetId(_sourceFilter, "media.filter.source");
        WorkViewElement.SetId(_boardFilter, "media.filter.board");
        WorkViewElement.SetId(_minRating, "media.filter.rating");
        WorkViewElement.SetId(_labelFilter, "media.filter.label");
        // S7: one picker adds a tag as included or excluded, so the two former include/exclude rows are this one.
        WorkViewElement.SetId(_tagAdd, "media.filter.tags");
        WorkViewElement.SetId(_orientationFilter, "media.filter.orientation");
        WorkViewElement.SetId(_soundFilter, "media.filter.sound");
        WorkViewElement.SetId(_withoutMediaTags, "media.filter.without-media-tags");
        WorkViewElement.SetId(_tagMode, "media.filter.tag-mode");
        WorkViewElement.SetId(_moreFilters, "media.filter.more");
        WorkViewElement.SetId(_filterAdd, "media.filter.add"); // M2: "+ Filter" behind the chips, shown with the row
        WorkViewElement.SetId(_untaggedLink, "media.status.untagged");
        WorkViewElement.SetId(_selectionText, "media.selection.status");
        WorkViewElement.SetId(_selTrash, "media.selection.trash");
        WorkViewElement.SetId(_selGallery, "media.selection.gallery");
        WorkViewElement.SetId(_selSimilar, "media.selection.similar");
        WorkViewElement.SetId(_selCompare, CompareAction);
        WorkViewElement.SetId(_selClear, "media.selection.clear");
        WorkViewElement.SetId(_selMore, "media.selection.more");
        AutomationProperties.SetAutomationId(_selMore, _selMore.Name);
        WorkViewElement.SetId(_selTag, "media.selection.tag");
        WorkViewElement.SetId(_selAddToAlbum, "media.selection.album-add");
        _selAddToAlbum.Click += (_, _) => RequestAlbums(fromSelection: true);
        WorkViewElement.SetId(_checkCollection, "media.selection.collection-check");
        WorkViewElement.SetId(_selCopyTable, "media.selection.copy-table");
        WorkViewElement.SetId(_selExport, "media.selection.export");
        WorkViewElement.SetId(_selContactSheet, "media.selection.contact-sheet");
        WorkViewElement.SetId(_selInvert, "media.selection.invert");
        WorkViewElement.SetId(_selQueue, "media.selection.queue");
        WorkViewElement.SetId(_selStamp, "media.selection.stamp");
        WorkViewElement.SetId(_tagAllMatches, "media.toolbar.tag-all");
        WorkViewElement.SetId(_stampAllMatches, "media.toolbar.stamp-all");
        foreach (Control tool in CustomizableHeaderTools())
            ActionToolBar.SetGroup(tool, HeaderMoreGroup(tool));

        var headerMenu = (MenuFlyout)_more.Flyout!;
        MenuFlyoutContent.PopulateOnOpening(headerMenu, () =>
        {
            _openingHeaderMenu = true;
            try
            {
                UpdateMediaStampBar();
                RefreshWorkView();
                FillMore(headerMenu, HeaderOverflow());
            }
            finally { _openingHeaderMenu = false; }
        });
        headerMenu.Closed += (_, _) => ScheduleHeaderFit();
        _more.GotFocus += (_, e) => { if (ReferenceEquals(e.Source, _more)) _headerResizeFocus = null; };
        var selectionMenu = (MenuFlyout)_selMore.Flyout!;
        MenuFlyoutContent.PopulateOnOpening(selectionMenu, () => FillMore(selectionMenu, _selectionOverflow));
        selectionMenu.Closed += (_, _) => QueueSelectionFit();
        _moreFilters.IsCheckedChanged += (_, _) => { if (!_localizing) RefreshWorkView(); };
        // The drawn "more" icon in the one icon-only square button (P6); the count in the name is set by UpdateMore.
        WorkViewMoreSurface.Apply(_more, Texts.T("workview.more"));
        WorkViewMoreSurface.Apply(_selMore, Texts.T("workview.more"));
        // The "⋯" buttons show their open state like every other button that owns a popup; they stay on the keyboard path.
        foreach (Button more in new[] { _more, _selMore })
        {
            PopupToggle.BindFlyout(more, more.Flyout!);
            more.Focusable = true;
        }
        _workViewRegistered = true;
    }

    private void LocalizeWorkView()
    {
        _moreFilters.Content = Texts.T("workview.moreFilters");
        CommandBindings.EnsureIconBeforeText(_moreFilters, "filter");
        LocalizeBooruOverflow();
        LocalizeCollections();
        LocalizeAlbumActions();
        RefreshWorkView(); // UpdateMore sets name and tooltip of both "More" buttons in the current language.
    }

    // ---- Presence ----

    // Which filter fields hold a value other than the default: a view never hides them (R6).
    private bool FieldActive(Control field) => WorkViewElement.GetId(field) switch
    {
        "media.filter.kind" => HasField(MediaFilterField.Type),
        "media.filter.source" => HasField(MediaFilterField.Source) || HasField(MediaFilterField.SourceKind),
        "media.filter.board" => HasField(MediaFilterField.Board),
        "media.filter.rating" => HasField(MediaFilterField.Rating),
        "media.filter.label" => HasField(MediaFilterField.Label),
        "media.filter.tags" => HasField(MediaFilterField.Tag),
        "media.filter.orientation" => HasField(MediaFilterField.Orientation),
        "media.filter.sound" => HasField(MediaFilterField.Sound),
        "media.filter.without-media-tags" => HasField(MediaFilterField.Untagged),
        "media.filter.tag-mode" => TagModeNeeded,
        "media.filter.missing" => HasField(MediaFilterField.Missing),
        _ => false
    };

    private IEnumerable<Control> FilterFields() => new Control[]
    {
        _kindFilter, _favoritesOnly, _sourceFilter, _boardFilter, _minRating, _labelFilter, _tagAdd,
        _soundFilter, _orientationFilter, _withoutMediaTags, _tagMode, _missing
    };

    // M5: the "all | any" switch matters from two included tags on (and while it is set to "any", so it can be set back).
    private bool TagModeNeeded => TagTerms(false).Count() > 1 || _tagMode.SelectedIndex > 0;

    private void RefreshWorkView()
    {
        if (!_workViewRegistered || _lifetime.IsCancellationRequested) return;
        WorkView view = _workView;
        if (!_openingHeaderMenu && (_more.Flyout?.IsOpen != true || _toolbarWidth != _fittedToolbarWidth))
            RefreshHeaderWorkView(view);
        // Filter fields.
        bool opened = _moreFilters.IsChecked == true, held = false;
        foreach (Control field in FilterFields())
        {
            WorkViewGate.Apply(field, view, stateVisible: field != _tagMode || TagModeNeeded, nonDefaultState: opened || FieldActive(field));
            held |= WorkViewGate.HiddenByView(field);
        }
        _moreFilters.IsVisible = held || opened;
        WorkViewGate.Apply(_filterAdd, view, stateVisible: ShowFilterAdd);
        AutomationProperties.SetName(_moreFilters, Texts.T("workview.moreFilters"));
        // UpdateUntaggedLink owns the link's state; the view only re-applies what the page last asked for.
        WorkViewGate.Apply(_untaggedLink, view, WorkViewElement.GetStateVisible(_untaggedLink));
        SetSelectionAvailability(_selTag, TagServices != null);
        SetSelectionAvailability(_selExport, ExportOriginals != null);
        SetSelectionAvailability(_selContactSheet, true);
        SetSelectionAvailability(_selCopyTable, true);
        SetSelectionAvailability(_selInvert, true);
        SetSelectionAvailability(_selQueue, AddToTagQueue != null);
        SetSelectionAvailability(_selGallery, OpenGallery != null);
        SetSelectionAvailability(_selTrash, _moveTrash != null);
        SetSelectionAvailability(_selSimilar, FindSimilarPhotosRequested != null && _grid.Selection.Count == 1);
        SetSelectionAvailability(_selCompare, ResolveComparisonAsync != null && _grid.Selection.Count == 2);
        SetSelectionAvailability(_selStamp, TagServices != null && _stampHasTags);
        SetSelectionAvailability(_selAddToAlbum, _albumStore != null);
        _selAddToAlbum.IsEnabled = CanCaptureAlbumSelection;
        SetSelectionAvailability(_checkCollection, _collectionStore != null);
        _checkCollection.IsEnabled = CanCaptureAlbumSelection;
        QueueSelectionFit();
    }

    private void RefreshHeaderWorkView(WorkView view)
    {
        _fittedToolbarWidth = _toolbarWidth;
        _toolbarLevel = MediaToolbarLayout.For(_toolbarWidth);
        Control? headerFocus = HeaderFocusedAction();
        NavigationMethod headerFocusMethod = WorkspaceFocusInput.ForTransfer(
            TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control);
        // Header: the page's own state decides whether a tool applies at all; the view decides where it sits.
        WorkViewGate.Apply(_nameFilter, view);
        WorkViewGate.Apply(_filters, view);
        WorkViewGate.Apply(_sort, view);
        WorkViewGate.Apply(_focus, view, stateVisible: CanToggleFocusMode);
        WorkViewGate.Apply(_refresh, view);
        // An empty library keeps the way to the managed images on the row: the page menu is all that is left beside it.
        WorkViewGate.Apply(_managedImages, view, stateVisible: _openManagedImages != null, nonDefaultState: !_headerBody.IsVisible);
        WorkViewGate.Apply(_openTrash, view, stateVisible: _showTrash != null);
        WorkViewGate.Apply(_shuffle, view, stateVisible: _headerBody.IsVisible && _scopedAlbum is null && Sort == MediaLibrarySort.Random);
        WorkViewGate.Apply(_exportAll, view);
        WorkViewGate.Apply(_sizeOverviewTool, view);
        WorkViewGate.Apply(_collections, view, stateVisible: _collectionStore is not null);
        WorkViewGate.Apply(_albums, view, stateVisible: _albumStore is not null);
        WorkViewGate.Apply(_booruOpen, view, stateVisible: !HasFooterNavigation && _canOpenBooru?.Invoke() == true);
        // An empty library has no raster and no panels to switch; the row keeps the page menu only.
        _booruMode.IsVisible = _headerBody.IsVisible;
        _sidebarToggles.IsVisible = _headerBody.IsVisible;
        WorkViewGate.Apply(_layoutButton, view, stateVisible: _headerBody.IsVisible);
        _panelToggle.IsVisible = _headerBody.IsVisible && CanTogglePanel;
        WorkViewGate.Apply(_queueWalk, view, stateVisible: OpenTagQueueWalk != null);
        WorkViewGate.Apply(_taggingPageOpen, view, stateVisible: !HasFooterNavigation && OpenTaggingPage != null);
        WorkViewGate.Apply(_queueAll, view, stateVisible: AddToTagQueue != null);
        WorkViewGate.Apply(_tagAllMatches, view, stateVisible: TagServices != null);
        WorkViewGate.Apply(_stampAllMatches, view, stateVisible: TagServices != null);
        WorkViewGate.Apply(_mediaFolders, view, stateVisible: OpenMediaFoldersRequested != null);
        if (!_headerBody.IsVisible || _toolbarLevel != MediaToolbarLayout.Level.Wide) _shuffle.IsVisible = false;
        _sortDirection.IsVisible = !_shuffle.IsVisible;
        FitViewTools();
        FitTitleActions();
        List<Control> headerItems = HeaderOverflow();
        UpdateMore(_more, headerItems);
        RestoreHeaderFocus(headerFocus, headerItems, headerFocusMethod);
    }

    private Button[]? _pageHeaderTools;
    private Button[] PageHeaderTools() => _pageHeaderTools ??=
    [
        _collections, _albums, _queueWalk, _taggingPageOpen, _booruOpen,
        _tagAllMatches, _stampAllMatches, _queueAll, _exportAll,
        _refresh, _managedImages, _openTrash, _mediaFolders, _sizeOverviewTool, _focus
    ];

    private Control[] CustomizableHeaderTools() => [.. PageHeaderTools(), _layoutButton, _shuffle];

    internal void ApplyToolbarLayouts() => RefreshWorkView();

    private List<Control> HeaderOverflow() => CustomizableHeaderTools().Append(_sort)
        .Where(control => control == _sort ? _headerBody.IsVisible && _toolbarOrder is { IsVisible: false } : WorkViewGate.HiddenByView(control))
        .OrderBy(HeaderMoreGroup).ThenBy(control => ToolbarCustomization.OrderOf(WorkViewElement.GetId(control)!)).ToList();

    private bool HasHeaderOverflow => HasLocalPreviewSessionItem || HeaderOverflow().Count > 0;

    private void UpdateMore(Button more, List<Control> items)
    {
        bool privacy = ReferenceEquals(more, _more) && HasLocalPreviewSessionItem;
        int count = items.Count + (privacy ? 1 : 0);
        more.IsVisible = count > 0;
        if (!privacy && items is [Button single] && WorkViewElement.GetId(single) is { } id
            && !ToolbarCustomization.IsForcedMenu(ToolbarCustomization.Current, id)
            && (ReferenceEquals(more, _selMore) || WorkViewPolicy.OnSurface(WorkViewPolicy.Resolve(id, _workView))))
        {
            string? command = SelectionOrPageCommand(single, WorkViewPolicy.Get(id));
            string? action = AutomationProperties.GetName(single) ?? single.Content as string;
            if (!string.IsNullOrEmpty(action))
            {
                string icon = OverflowIconOf(single) ?? (command != null ? CommandCatalog.Get(command).Icon : WorkspaceIcons.ChevronDown);
                WorkViewMoreSurface.ApplyActionIcon(more, icon, action, ToolTip.GetTip(single) as string);
                AutomationProperties.SetHelpText(more, action);
                return;
            }
        }
        string label = more == _selMore ? Texts.T("media.selection.menu") : Texts.T("workview.pageActions", _mediaTitleBar.PageName);
        string name = count > 0 ? label + " · " + Texts.Count("workview.moreCount", count) : label;
        WorkViewMoreSurface.Apply(more, name);
        ToolTip.SetTip(more, label);
        AutomationProperties.SetHelpText(more, more == _more && _selectionShown && _stampScope.Text is { Length: > 0 } scope
            ? name + " · " + scope : name);
    }

    private static int HeaderMoreGroup(Control control) => WorkViewElement.GetId(control) switch
    {
        "media.toolbar.collections" or "media.toolbar.albums" or "media.toolbar.queue-walk"
            or "media.toolbar.tagging-page" or "media.toolbar.booru" => 0,
        "media.toolbar.tag-all" or "media.toolbar.stamp-all" or "media.toolbar.export-all" or "media.toolbar.queue-all" => 1,
        "media.sort" or "media.toolbar.layout" or "media.toolbar.focus" or "media.toolbar.shuffle" => 3,
        _ => 2
    };

    private static string? BulkToolbarLabelKey(string id) => id switch
    {
        "media.toolbar.tag-all" => "media.toolbar.allMatches.tag",
        "media.toolbar.stamp-all" => "media.toolbar.allMatches.stamp",
        "media.toolbar.export-all" => "media.toolbar.allMatches.export",
        "media.toolbar.queue-all" => "media.toolbar.allMatches.queue",
        _ => null
    };

    // The entries forward to the moved control itself: label, enabled state and disabled reason are mirrored when the menu opens,
    // there is no second feature logic (the button, the check box or the catalog command stays the executor).
    private void FillMore(MenuFlyout flyout, List<Control> items)
    {
        flyout.Items.Clear();
        bool groupHeader = ReferenceEquals(flyout, _more.Flyout);
        if (groupHeader && CreateLocalPreviewSessionItem() is { } privacy)
        {
            flyout.Items.Add(privacy);
            if (items.Count > 0) flyout.Items.Add(new Separator());
        }
        Dictionary<MenuItem, Control> sources = groupHeader ? _headerMenuSources : _selectionMenuSources;
        sources.Clear();
        void AddItem(MenuItem item, Control source)
        {
            sources.Add(item, source);
            flyout.Items.Add(item);
        }
        int previousGroup = -1;
        foreach (Control control in items)
        {
            int group = groupHeader ? HeaderMoreGroup(control) : SelectionMoreGroup(control);
            if (group != previousGroup)
            {
                if (previousGroup >= 0) flyout.Items.Add(new Separator());
                string? section = groupHeader ? group switch
                {
                    1 => _stampScope.Text,
                    3 => Texts.T("media.toolbar.viewMenu"),
                    _ => null
                } : null;
                if (!string.IsNullOrEmpty(section))
                    flyout.Items.Add(new MenuItem { Name = "MediaMenuSection", Header = section, IsEnabled = false, Focusable = false });
            }
            previousGroup = group;
            string id = WorkViewElement.GetId(control)!;
            WorkViewEntry entry = WorkViewPolicy.Get(id);
            string? bulkLabelKey = groupHeader ? BulkToolbarLabelKey(id) : null;
            // A customized View button opens the same flyout from the overflow action.
            if (ReferenceEquals(control, _layoutButton)) { AddItem(LayoutSubmenu(), control); continue; }
            if (control == _sort) { AddItem(SortSubmenu(), control); continue; }
            if (control is Button button && SelectionOrPageCommand(control, entry) is { } commandId)
            {
                string Label() => bulkLabelKey != null ? Texts.T(bulkLabelKey)
                    : button.Content as string ?? AutomationProperties.GetName(button) ?? CommandCatalog.Label(commandId);
                MenuItem commandItem = CommandBindings.CreateMenuItem(commandId, () => WorkViewActionStateGuard.Invoke(button),
                    () => WorkViewActionStateGuard.CanInvoke(button),
                    () => button.IsEnabled ? null : button.Tag as string ?? ToolTip.GetTip(button) as string,
                    Label, showShortcut: true, keyContext: "media");
                IdentifyOverflowItem(commandItem, button);
                if (control == _tagAllMatches || control == _stampAllMatches)
                    CopyOverflowTip(commandItem, button);
                AddItem(commandItem, control);
                continue;
            }
            MenuItem item = new()
            {
                Header = bulkLabelKey != null ? Texts.T(bulkLabelKey)
                    : control is ContentControl { Content: string text } ? text : AutomationProperties.GetName(control),
                Tag = id,
                IsEnabled = WorkViewActionStateGuard.CanInvoke(control),
                Command = new DelegateCommand(() => WorkViewActionStateGuard.Invoke(control), () => WorkViewActionStateGuard.CanInvoke(control))
            };
            // A check box and a switch (the Booru mode, MP4) keep their state as a checked entry.
            if (control is ToggleButton check)
            {
                item.ToggleType = MenuItemToggleType.CheckBox;
                item.IsChecked = check.IsChecked == true;
            }
            IdentifyOverflowItem(item, control);
            CopyOverflowTip(item, control);
            if (ReferenceEquals(control, _collections))
            {
                item.Name = "MediaCollectionsOverflow";
                AutomationProperties.SetAutomationId(item, item.Name);
            }
            if (control is Button tool && OverflowIconOf(tool) is { } icon)
                item.Icon = CommandBindings.NamedIcon(icon);
            AutomationProperties.SetName(item, item.Header as string);
            AddItem(item, control);
        }
    }

    private static void CopyOverflowTip(MenuItem item, Control source)
    {
        if (ToolTip.GetTip(source) is string tip && tip.Length > 0)
        {
            ToolTip.SetTip(item, tip);
            ToolTip.SetShowOnDisabled(item, true);
            AutomationProperties.SetHelpText(item, tip);
        }
    }

    private static void IdentifyOverflowItem(MenuItem item, Control source)
    {
        item.Name = source.Name;
        AutomationProperties.SetAutomationId(item, item.Name);
    }

    private string? SelectionOrPageCommand(Control control, WorkViewEntry entry)
    {
        if (control == _selQueue) return "media.queue.add";
        if (control == _selTag) return "media.tags.edit";
        return entry.CommandId;
    }

    private static string? OverflowIconOf(Button button)
    {
        object? icon = button.Content is MediaToolbarLabels.SidebarContent content ? content.Icon : button.Content;
        return IconButtons.KeyOf(button) ?? MenuIcons.KeyOf(icon as Control) ?? WorkspaceIcons.FeatherKeyOf(icon);
    }

    /// <summary>The overflow entries the header's More holds right now (tests and smokes).</summary>
    internal IReadOnlyList<string> HeaderMoreIds => HeaderOverflow().Select(control => WorkViewElement.GetId(control)!).ToArray();

    /// <summary>The overflow entries of the selection bar's More right now (tests and smokes).</summary>
    internal IReadOnlyList<string> SelectionMoreIds => _selectionOverflow.Select(control => WorkViewElement.GetId(control)!).ToArray();
}
