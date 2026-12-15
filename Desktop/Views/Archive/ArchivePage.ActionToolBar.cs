using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Threading;
using MeowChan.Desktop.Localization;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using Ursa.Controls;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public partial class ArchivePage
{
    private CommandRouter? _archiveHeaderRouter;
    private LocalPreviewPolicy? _archiveLocalPreview;
    private LocalPreviewPolicy? _readerLocalPreview;
    private IDisposable? _archivePreviewRoot;
    private IDisposable? _readerPreviewRoot;

    internal void InstallLocalPreviewPrivacy(LocalPreviewScope scope)
    {
        if (ReferenceEquals(_archiveLocalPreview?.Scope, scope)) return;
        _archivePreviewRoot?.Dispose();
        _readerPreviewRoot?.Dispose();
        _archiveLocalPreview = scope.For(LocalPreviewArea.Archive);
        _readerLocalPreview = scope.For(LocalPreviewArea.Archive, "reader");
        _archivePreviewRoot = _archiveLocalPreview.AttachTo(this);
        _readerPreviewRoot = _readerLocalPreview.AttachTo(ArchiveReaderPane);
        SidebarQuotePreview.PrivacyPolicy = _readerLocalPreview;
    }

    private void InitializeArchiveHeaderCommands()
    {
        _archiveHeaderRouter = new(this);
        _archiveHeaderRouter.RegisterOwned(new("archive.transfer-preview", this,
            () => !_ended && IsEffectivelyVisible, () => CanOpenTransferPreview,
            () => OpenActions.Start(OpenTransferPreviewAsync, "archive.transferPreview.open"), Priority: 100));
        _archiveHeaderRouter.RegisterOwned(new("archive.refresh", this, () => !_ended && !_largeReader,
            () => CanRefreshArchive, () => OpenActions.Start(RefreshArchiveAsync, "archive.refresh"),
            Priority: 100, AllowInTextInput: true));
        _archiveHeaderRouter.RegisterOwned(new("archive.post-link", this, () => !_ended && !_largeReader,
            () => CanOpenPostLink, () => OnArchivePostLinkClick(ArchivePostLinkOpen, new RoutedEventArgs()),
            Priority: 100, AllowInTextInput: true));
        AddHandler(KeyDownEvent, RouteArchiveHeaderCommand, RoutingStrategies.Bubble);
    }

    private void RouteArchiveHeaderCommand(object? sender, KeyEventArgs e) => _archiveHeaderRouter?.Route(e);

    private void EndArchiveHeaderCommands()
    {
        _archiveHeaderRouter?.Dispose();
        _archiveHeaderRouter = null;
        RemoveHandler(KeyDownEvent, RouteArchiveHeaderCommand);
    }

    private void InitializeToolbarPopupAnchor(ActionToolBar toolbar)
    {
        toolbar.TemplateApplied += (_, _) =>
        {
            if (toolbar.More is not { } more) return;
            AutomationProperties.SetAutomationId(more, toolbar.Name + "More");
            more.Click += (_, _) =>
            {
                if (PopupToggle.ConsumeActivation(more)
                    || ReferenceEquals(_readerQuickSettings?.Flyout.Target, more) && DismissReaderQuickSettings()
                    || ReferenceEquals(_readerThreadInfo?.Target, more) && DismissReaderThreadInfo())
                    more.IsChecked = false;
            };
        };
    }

    private static Control ToolbarPopupAnchor(Button opener, ActionToolBar toolbar, Control fallback)
    {
        if (opener.IsEffectivelyVisible && toolbar.IsVisualAncestorOf(opener)) return opener;
        return toolbar.More is { IsEffectivelyVisible: true } more && more.IsAttachedToVisualTree() ? more : fallback;
    }

    private void ReturnFocusFromToolbarPopup(Control anchor, ActionToolBar toolbar, Control workTarget, Action restoreFocus)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_ended || !workTarget.IsEffectivelyVisible || CommandRouter.HasOpenPopup(this)) return;
            if (TopLevel.GetTopLevel(workTarget)?.FocusManager?.GetFocusedElement() is Avalonia.Visual focused
                && focused.IsAttachedToVisualTree() && !ReferenceEquals(focused, anchor)
                && !focused.IsVisualAncestorOf(anchor) && !toolbar.IsVisualAncestorOf(focused)) return;
            restoreFocus();
        }, DispatcherPriority.Input);
    }

    // R15: "Customize toolbar…" on every bar of the page (the menu on the bar and on its "More" popup).
    private void InitializeToolbarCustomization()
    {
        // These commands construct their popups when activated.
        ActionToolBar.SetOpensFlyout(ArchiveThreadMediaMenuButton, true);
        ActionToolBar.SetOpensFlyout(ArchiveEditRatingButton, true);
        ActionToolBar.SetOpensFlyout(ArchiveMediaSelectionTag, true);
        ActionToolBar.SetOpensFlyout(ArchiveReaderPageMenu, true);
        ReaderToolbar.UseOverflowSubmenu(ArchiveReaderPageMenu, () => Texts.T("archive.header.actions"),
            () => ComposeArchivePageMenu().ComposeItems(), "archive");
        foreach (ActionToolBar toolbar in new[] { ReaderToolbar, ReaderMediaTools, ReaderMediaActions, ArchiveResultActions })
            ToolbarCustomizer.Attach(toolbar, () => ArchiveWorkView);
    }

    /// <summary>The person's toolbar layouts changed (saved, restored or loaded with the settings): every bar of the page applies them again.</summary>
    internal void ApplyToolbarLayouts()
    {
        if (_ended) return;
        _readerWorkViewGate.Reset();
        ApplyReaderWorkView();
        RefreshArchiveResultActions();
    }

    private bool ResultActionsReady => _available && !_archiveListProvisional && !_busy && !_ended && !IsFilenameSearchOpen;
    private bool CanRefreshArchive => CanRead && !_busy && !_ended && !_largeReader && !IsFilenameSearchOpen;
    private bool CanExportResults => ResultActionsReady && !_urlTextExportBusy && _openReader != null && _listTotal > 0
        && !ArchiveExportDialog.IsVisible;

    private void InitializeArchiveResultActions()
    {
        ArchiveResultActions.PrioritizedOverflow = true;
        ArchiveResultActions.UseLabelPlan(WorkViewPolicy.ArchiveResultLabels);
        Bind("ArchiveThreadColumnsButton", OnArchiveColumnsClick);
        AutomationProperties.SetAutomationId(ArchiveResultsGallery, nameof(ArchiveResultsGallery));
        Bind("ArchiveResultsGallery", OnResultsGalleryClick, () => ResultActionsReady && _listTotal > 0);
        Bind("ArchiveResultsOpenInMedia", OnResultsOpenInMediaClick, () => CanOpenResultsInMedia);
        Bind("ArchiveFavoritesOverview", OnFavoritesOverviewClick, () => ResultActionsReady);
        Bind("ArchiveResultsExport", OnResultsExportClick, () => CanExportResults);

        void Bind(string name, Action<object?, RoutedEventArgs> execute, Func<bool>? enabled = null)
        {
            Button button = Control<Button>(name);
            button.Command = new DelegateCommand(() => execute(button, new RoutedEventArgs()), enabled);
        }
    }

    // The results and Reader menus also use the existing explicit "put on bar" choices.
    private static bool PinnedToBar(string barKey, string id) =>
        ToolbarCustomization.Current.For(barKey).Choice(id)?.Placement == ToolbarPlacement.Bar;

    private bool InPageMenu(string id) => WorkViewPolicy.Resolve(id, ArchiveWorkView) == Presence.Overflow;
    private bool InResultsMenu(string id) => !PinnedToBar("ArchiveResultActions", id);

    private void ApplyArchivePageMenu()
    {
        string label = Texts.T("archive.header.actions");
        IconButtons.Apply(ArchivePageMenu, "archive", label);
        AutomationProperties.SetHelpText(ArchivePageMenu, label);
        CommandBindings.EnsureIconBeforeText(ArchiveReaderPageMenu, "archive");
        ArchiveReaderPageMenu.Content = label;
        ToolTip.SetTip(ArchiveReaderPageMenu, label);
        AutomationProperties.SetName(ArchiveReaderPageMenu, label);
        AutomationProperties.SetHelpText(ArchiveReaderPageMenu, label);
    }

    private void OnArchivePageMenuClick(object? sender, RoutedEventArgs e)
    {
        if (_ended || sender is not Button button) return;
        if (PopupToggle.ConsumeActivation(button)) return;
        if (BuildArchivePageMenu() is not { } menu) return;
        menu.Placement = PlacementMode.BottomEdgeAlignedRight;
        button.ContextMenu = menu;
        PopupToggle.Track(button, menu);
        menu.Closed += (_, _) => { if (ReferenceEquals(button.ContextMenu, menu)) button.ContextMenu = null; };
        menu.Open(button);
    }

    private Button ArchivePageMenuAnchor => ArchiveReaderPageMenu.IsEffectivelyVisible
        || ReaderToolbar.IsInOverflow(ArchiveReaderPageMenu) ? ArchiveReaderPageMenu : ArchivePageMenu;

    private Button ArchivePageMenuOrigin => ReaderToolbar.IsInOverflow(ArchiveReaderPageMenu) && ReaderToolbar.More is { } more
            ? more : ArchivePageMenuAnchor;

    private Control ArchivePageActionOrigin(Button action) => !ArchiveReaderPane.IsVisible || ActionToolBar.IsOmitted(action)
        ? ArchivePageMenuOrigin : ToolbarPopupAnchor(action, ReaderToolbar, ArchivePageMenuOrigin);

    private void CloseInactiveArchivePageMenu() =>
        (ArchiveReaderPageMenu.IsVisible ? ArchivePageMenu : ArchiveReaderPageMenu).ContextMenu?.Close();

    internal ContextMenu? BuildArchivePageMenu() => ComposeArchivePageMenu().Build();

    private ContextMenuBuilder ComposeArchivePageMenu()
    {
        ContextMenuBuilder builder = new ContextMenuBuilder().Named(Texts.T("archive.header.actions"));
        bool InMenu(string id) => !ArchiveReaderPane.IsVisible || InPageMenu("archive.header." + id);
        if (InMenu("post-link"))
            AddPageCommand(builder, "archive.post-link", () => CanOpenPostLink,
                () => OnArchivePostLinkClick(ArchivePageMenuOrigin, new RoutedEventArgs()));
        if (InMenu("transfer-preview"))
            AddPageCommand(builder, "archive.transfer-preview", () => CanOpenTransferPreview,
                () => OpenActions.Start(() => OpenTransferPreviewAsync(), "archive.transfer.preview"));
        if (InMenu("transfer-export"))
            AddPageCommand(builder, "archive.transfer-export", CanOpenTransferExport,
                () => OpenActions.Start(() => OpenTransferExportAsync(), "archive.transfer.export"));
        builder.Section();
        if (InMenu("refresh"))
            AddPageCommand(builder, "archive.refresh", () => CanRefreshArchive,
                () => OpenActions.Start(RefreshArchiveAsync, "archive.activate"));
        if (InMenu("cleanup"))
            AddPageCommand(builder, "archive.cleanup", CanOpenArchiveCleanup,
                () => OpenActions.Start(() => OpenArchiveCleanupAsync(), "archive.cleanup.open"));
        builder.Section()
            .GroupHeading("archive.view.heading", Texts.T("archive.view"))
            .Radio("archive.view", "archive.view.list", Texts.T("gallery.list"),
                _archiveLayout == "List", () => ChangeArchiveView("List"), icon: "list", showChoiceIcon: true)
            .Radio("archive.view", "archive.view.table", Texts.T("gallery.table"),
                _archiveLayout == "Table", () => ChangeArchiveView("Table"), icon: "grid", showChoiceIcon: true);
        AddThreadListSideMenu(builder);
        AddArchiveResultsActions(builder);
        if (_archiveLocalPreview is { } privacy && privacy.Scope.IsConfigured(privacy.Area))
            builder.Section().Check("mediaPrivacy.session", Texts.T("mediaPrivacy.session"), privacy.IsActive,
                () => ClosePageMenuAnd(() => privacy.Scope.ToggleSession(privacy.Area)));
        builder.Section().Item("toolbar.customize", Texts.T("toolbar.customize.menu"),
            () => ClosePageMenuAnd(() => Dispatcher.UIThread.Post(() =>
                OpenActions.Start(() => ToolbarCustomizer.OpenAsync(ReaderToolbar, ArchivePageMenuOrigin, ArchiveWorkView),
                    "archive.header.customize"), DispatcherPriority.Background)), icon: "settings");
        return builder;
    }

    private void ClosePageMenuAnd(Action invoke)
    {
        Button anchor = ArchivePageMenuAnchor;
        anchor.ContextMenu?.Close();
        if (ArchivePageMenuOrigin is ToggleButton more)
        {
            more.IsChecked = false;
            more.Focus(WorkspaceFocusInput.ForTransfer(anchor));
            // Finish the submenu click before opening a dialog or moving focus to another page.
            Dispatcher.UIThread.Post(() => { if (!_ended) invoke(); }, DispatcherPriority.Input);
            return;
        }
        invoke();
    }

    private void ChangeArchiveView(string layout) =>
        ClosePageMenuAnd(() => OpenActions.Start(() => SetArchiveViewAsync(layout), "archive.view"));

    private void AddPageCommand(ContextMenuBuilder builder, string id, Func<bool> available, Action invoke)
    {
        builder.Command(id, () => ClosePageMenuAnd(invoke), available(), available() ? null : Texts.T("archive.command.busy"),
            availableWhen: available, reasonWhen: () => available() ? null : Texts.T("archive.command.busy"));
    }

    private void AddArchiveResultsActions(ContextMenuBuilder builder)
    {
        builder.Section();
        if (InResultsMenu("archive.results.gallery"))
            AddResultsCommand(builder, "gallery.open-results", () => ResultActionsReady && _listTotal > 0,
                // The results action identifies the list when the shell restores focus, even when it is on the menu.
                () => OpenActions.Start(() => OpenResultsGalleryAsync(ArchiveResultsGallery), "archive.results.gallery"));
        if (InResultsMenu("archive.results.open-in-media"))
            AddResultsCommand(builder, "archive.open-results-in-media", () => CanOpenResultsInMedia,
                () => OpenActions.Start(() => OpenResultsInMediaAsync(), "archive.results.media"));
        if (InResultsMenu("archive.results.export"))
            AddResultsCommand(builder, "export.open-all-results-html-dialog", () => CanExportResults,
                () => OpenActions.Start(() => OpenExportForAllResultsAsync(ArchivePageMenuOrigin), "archive.results.export"),
                () => Texts.Count("export.resultsAction", _listTotal));
        if (InResultsMenu("archive.results.saved-searches"))
            AddResultsCommand(builder, "archive.saved-searches.save-current",
                () => CanOpenSavedSearches() && CanSaveCurrentSearch, () => RunSavedSearchMenu(true));
        bool saved = InResultsMenu("archive.results.saved-searches")
            || InResultsMenu("archive.results.reader-groups")
            || InResultsMenu("archive.results.favorites");
        if (saved)
        {
            builder.Section();
            builder.GroupHeading("archive.results.saved-heading", Texts.T("downloads.watcher.finding.Local"));
            if (InResultsMenu("archive.results.saved-searches"))
                AddResultsCommand(builder, "archive.saved-searches.open-manager",
                    CanOpenSavedSearches, () => RunSavedSearchMenu(false));
            if (InResultsMenu("archive.results.reader-groups"))
                AddResultsCommand(builder, "reader-groups.open-manager", () => ArchiveReaderGroups.IsEnabled,
                    () => { if (!IsFilenameSearchOpen) _ = OpenReaderGroupsRequested?.Invoke(ArchivePageMenuOrigin); });
            if (InResultsMenu("archive.results.favorites"))
                AddResultsCommand(builder, "favorites.open", () => ResultActionsReady,
                    () => OpenActions.Start(() => OpenFavoritesOverviewAsync(), "archive.favorites.open"));
        }
    }

    private void AddResultsCommand(ContextMenuBuilder builder, string id, Func<bool> available, Action invoke,
        Func<string>? label = null)
    {
        builder.Command(id, () => ClosePageMenuAnd(invoke), available(), available() ? null : Texts.T("archive.command.busy"),
            label: label?.Invoke(), availableWhen: available,
            reasonWhen: () => available() ? null : Texts.T("archive.command.busy"), labelWhen: label);
    }

    // The original action remains the semantic origin, but a closed overflow
    // has no focusable window presentation. Resolve at return time after layout
    // or mode changes, without reopening the popup or executing any action.
    internal Control? GalleryOriginFocusTarget(Control? origin)
    {
        // The round trip can reattach the reader and replace the results ItemsSource
        // in the same turn. Resolve the selected row after that layout is current.
        if (ReferenceEquals(origin, ArchiveResultsGallery)) UpdateLayout();
        if (origin != null && ArchiveMediaTab.IsSelected && (ReferenceEquals(origin, _mediaSidebar?.FrameArea)
            || ReferenceEquals(origin, VisibleMediaList) || origin.DataContext is ArchiveAssetRow))
            return SelectedMediaFocusTarget() ?? VisibleMediaList;
        return ActionOriginFocusTarget(origin);
    }

    internal Control? ActionOriginFocusTarget(Control? origin)
    {
        if (origin == null) return null;
        if (ReferenceEquals(origin, ArchivePageMenu) || ReferenceEquals(origin, ArchiveReaderPageMenu))
            return ArchivePageMenuOrigin;
        if (origin is Button pageAction && ArchivePageActions.Contains(pageAction))
            return ArchivePageActionOrigin(pageAction);
        // Resolve against item membership even when the button is parked outside the visual tree.
        if (origin is Button)
        {
            if (ArchiveResultActions.Items.Contains(origin))
                return _threadTable ? ArchiveThreadTable : ItemOrList(ArchiveThreads, ArchiveLead);
            if (ReaderToolbar.Items.Contains(origin) || ReaderMediaTools.Items.Contains(origin)
                || ReaderMediaActions.Items.Contains(origin) || ArchiveMediaFooter.IsVisualAncestorOf(origin))
            {
                if (ArchiveMediaTab.IsSelected) return SelectedMediaFocusTarget();
                ListBox list = ArchiveReferencesTab.IsSelected ? ArchiveReferences : ArchivePosts;
                return ItemOrList(list, list.SelectedItem);
            }
        }
        // Items stay logical children of their toolbar in the direct panel and in a closed popup alike.
        if (origin.GetLogicalAncestors().OfType<ActionToolBar>().FirstOrDefault() is not { } toolbar
            || !toolbar.Items.Contains(origin)) return origin;
        TopLevel? root = TopLevel.GetTopLevel(toolbar);
        if (root != null && origin.IsEffectivelyVisible
            && ReferenceEquals(TopLevel.GetTopLevel(origin), root)
            && origin.GetVisualAncestors().Contains(toolbar)) return origin;
        // A reduced origin (A19: a shortcut or the context menu ran an action the work view moved off the bar): it sits in the closed
        // "More" popup or is left out by the view ("K"). Either way focus returns to the toolbar's "More", never to the hidden control.
        Control? more = toolbar.More is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } toggle
            && root != null && ReferenceEquals(TopLevel.GetTopLevel(toggle), root) ? toggle : null;
        if (toolbar.IsInOverflow(origin)) return more;
        if (more != null) return more;
        // Left out and nothing overflows (no "More" on the bar): the first action still shown keeps the keyboard in the toolbar.
        return root == null ? origin : toolbar.Items.OfType<Control>().FirstOrDefault(item =>
            item.Focusable && item.IsEffectivelyVisible && item.IsEffectivelyEnabled && ReferenceEquals(TopLevel.GetTopLevel(item), root));
    }

    private static Control ItemOrList(ListBox list, object? item) =>
        item != null && list.ContainerFromItem(item) is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } row
            && list.IsVisualAncestorOf(row) ? row : list;

    // What each results-bar action was last presented for: its disabled reason and the language. The presentation is rewritten
    // only when that changes (shortcut changes reach it through the CommandBindings observer).
    private readonly Dictionary<string, (string? Reason, string Language)> _resultActionPresented = new(StringComparer.Ordinal);

    private bool ResultActionStale(string name, string? reason)
    {
        (string? Reason, string Language) now = (reason, Texts.Language);
        if (_resultActionPresented.TryGetValue(name, out var last) && last == now) return false;
        _resultActionPresented[name] = now;
        return true;
    }

    private void RefreshArchiveResultActions()
    {
        ActionToolBar toolbar = ArchiveResultActions;
        // R15: the person's order and label mode of this bar (before the loop: it may move the items).
        bool placementChanged = ToolbarBarPresenter.Apply(toolbar);
        foreach (object? item in toolbar.Items.Cast<object?>().ToArray())
        {
            if (item is SplitButton split)
            {
                // AP2: the saved-searches split button overflows like every other feature action (its policy row decides).
                WorkViewPresenter.ApplyToolBarItem(split, ArchiveWorkView, "archive.results.other", false, out bool splitChanged);
                placementChanged |= splitChanged;
                if (split.Name == "ArchiveSavedSearches") ApplySavedSearchSplit();
                continue;
            }
            if (item is not Button button) continue;
            // All future feature actions participate, including saved searches and
            // reader groups. Never is reserved for the compact view selection.
            // The List/Table choice is Required (never moves); items without an id use archive.results.other.
            WorkViewPresenter.ApplyToolBarItem(button, ArchiveWorkView, "archive.results.other", false, out bool buttonChanged);
            placementChanged |= buttonChanged;
            CommandBindings.Refresh(button);
            // Feature actions must refresh with the page even when they were
            // created before the current language or hosted outside MainWindow.
            string? featureId = button.Name switch
            {
                "ArchiveReaderGroups" => "reader-groups.open-manager",
                _ => null
            };
            if (featureId != null && ResultActionStale(button.Name + "#feature", null))
                CommandBindings.Apply(button, featureId, iconWithLabel: true);
            string? reason = button.Name switch
            {
                "ArchiveResultsGallery" or "ArchiveResultsExport" or "ArchiveResultsOpenInMedia" when !ResultActionsReady => Texts.T("archive.command.busy"),
                "ArchiveResultsGallery" or "ArchiveResultsExport" or "ArchiveResultsOpenInMedia" when _listTotal == 0 => Texts.T("archive.noResults"),
                "ArchiveFavoritesOverview" when !ResultActionsReady => Texts.T("archive.command.busy"),
                _ => null
            };
            // The enabled state follows every refresh (it also depends on a handoff in progress); only the presentation is cached.
            if (button.Name == "ArchiveResultsOpenInMedia") UpdateResultsOpenInMediaAction();
            if (button.Name is "ArchiveResultsGallery" or "ArchiveResultsOpenInMedia" or "ArchiveFavoritesOverview" or "ArchiveResultsExport"
                && !ResultActionStale(button.Name, reason)) continue;
            if (button.Name == "ArchiveResultsGallery")
                CommandBindings.Apply(button, "gallery.open-results", () => reason, iconWithLabel: true);
            else if (button.Name == "ArchiveResultsOpenInMedia")
                CommandBindings.Apply(button, "archive.open-results-in-media", () => reason, iconWithLabel: true);
            else if (button.Name == "ArchiveFavoritesOverview")
                CommandBindings.Apply(button, "favorites.open", () => reason, iconWithLabel: true);
            else if (button.Name == "ArchiveResultsExport")
            {
                string tip = CommandBindings.Tooltip("export.open-all-results-html-dialog", reason)
                    + " · " + Texts.T("export.resultsScope");
                ToolTip.SetTip(button, tip);
                AutomationProperties.SetHelpText(button, tip);
            }
        }
        // A-AR: the default place of the former result actions is the hits menu. A layout that explicitly puts one
        // back on the bar wins (R15); everything else is omitted from the bar and from its More.
        foreach (var (control, id) in new (Control, string)[]
        {
            (ArchiveResultsGallery, "archive.results.gallery"),
            (ArchiveResultsOpenInMedia, "archive.results.open-in-media"),
            (ArchiveFavoritesOverview, "archive.results.favorites"),
            (ArchiveResultsExport, "archive.results.export"),
            (ArchiveSavedSearches, "archive.results.saved-searches"),
            (ArchiveReaderGroups, "archive.results.reader-groups"),
        })
        {
            bool pinned = PinnedToBar("ArchiveResultActions", id);
            ActionToolBar.SetOmitted(control, !pinned);
            if (pinned) ToolBar.SetOverflowMode(control, OverflowMode.Never);
        }
        ToolBar.SetOverflowMode(ArchiveThreadColumnsButton, OverflowMode.Never);
        ActionToolBar.SetOmitted(ArchiveThreadColumnsButton, false);
        toolbar.IsVisible = !_threadStripApplied && toolbar.Items.OfType<Control>().Any(item => item.IsVisible && !ActionToolBar.IsOmitted(item));
        AutomationProperties.SetName(toolbar, Texts.T("nav.archive"));
        toolbar.RefreshOverflowLabel();
        if (placementChanged) toolbar.InvalidateMeasure();
        ApplyArchivePageActions();
    }
}
