using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public partial class MainWindow
{
    // Feature registrations are installed after both this router and their page/owner exist.
    private readonly System.Collections.Generic.List<IDisposable> _archiveCommandRegistrations = new(); // released with the window (MainWindow.Disposal)
    private CommandRouter? _shortcutRouter;
    private void InitializeShortcutRouting()
    {
        _shortcutRouter ??= new CommandRouter(this);
        bool BooruPageActive() => !_isClosing && _selectedPage == WorkspacePage.Booru && _gallery == null && !_largeReaderOpen && CanOpenBooru
            && _booruPage?.HasSources(_session.ActiveBooruServices) == true;
        _shortcutRouter.RegisterOwned(new CommandRegistration(BooruWorkbenchView.ReopenSearchTabCommand, BooruPageHost,
            BooruPageActive, () => _booruPage?.View.CanReopenSearchTab == true, () => _booruPage?.View.ReopenSearchTab(),
            Priority: 100, AllowInTextInput: true));
        _shortcutRouter.RegisterOwned(new CommandRegistration(BooruWorkbenchView.NewSearchTabCommand, BooruPageHost,
            BooruPageActive, () => _booruPage?.View.CanOpenNewSearchTab == true, () => _booruPage?.View.OpenNewSearchTab(),
            Priority: 100, AllowInTextInput: true));
        _shortcutRouter.RegisterOwned(new CommandRegistration(BooruWorkbenchView.CloseSearchTabCommand, BooruPageHost,
            BooruPageActive, () => _booruPage?.View.CanCloseActiveTab == true, () => _ = _booruPage?.View.CloseActiveTab(),
            Priority: 100, AllowInTextInput: true));
        _shortcutRouter.RegisterOwned(new CommandRegistration(BooruWorkbenchView.PreviousSearchTabCommand, BooruPageHost,
            BooruPageActive, () => _booruPage?.View.CanSwitchSearchTab == true, () => _ = _booruPage?.View.SelectAdjacentTab(-1),
            Priority: 100, AllowInTextInput: true));
        _shortcutRouter.RegisterOwned(new CommandRegistration(BooruWorkbenchView.NextSearchTabCommand, BooruPageHost,
            BooruPageActive, () => _booruPage?.View.CanSwitchSearchTab == true, () => _ = _booruPage?.View.SelectAdjacentTab(1),
            Priority: 100, AllowInTextInput: true));
        _shortcutRouter.RegisterOwned(new CommandRegistration(PhotoSimilarityMenu.CommandId, BooruPageHost,
            () => !_isClosing && _selectedPage == WorkspacePage.Booru && _gallery == null && !_largeReaderOpen && CanOpenBooru
                && _booruPage?.HasSources(_session.ActiveBooruServices) == true,
            () => _booruPage?.View.CanFindSimilarCursor() == true, () => _booruPage?.View.TryFindSimilarCursor(),
            Priority: 100));
        foreach (string id in MediaPanelKeys.PlacementCommandIds)
        {
            if (DownloadsPlacementFor(id) == null) continue;
            _shortcutRouter.RegisterOwned(new CommandRegistration(id, WorkspaceInspector, () => CanUseDownloadsDockLayout,
                () => CanRunDownloadsDockPlacement(id), () => TryRunDownloadsDockPlacement(id),
                () => DownloadsDockPlacementDisabledReason(id), Priority: 100));
        }
        ShortcutService.Changed += OnShortcutsChanged;
    }

    private void RegisterSettingsCommands()
    {
        if (_shortcutRouter == null || _settingsEditor is not { } settings) return;
        bool SettingsActive() => _selectedPage == WorkspacePage.Settings && !_largeReaderOpen
            && (_gallery == null || _readerSettingsVisit != null && _gallerySuspended);
        _shortcutRouter.RegisterOwned(new CommandRegistration("sections.open-navigation", settings, SettingsActive,
            () => settings.CanOpenSectionNavigation, settings.ToggleSectionNavigation, Priority: 100));
        _shortcutRouter.RegisterOwned(new CommandRegistration("sections.go-to", settings, SettingsActive,
            () => settings.SelectedSectionId is string id && settings.CanGoToSection(id),
            () => { if (settings.SelectedSectionId is string id) settings.GoToSection(id); }, Priority: 100));
        _shortcutRouter.RegisterOwned(new CommandRegistration("input.focus-settings-search", settings,
            SettingsActive, () => true, settings.FocusSearch, Priority: 100, AllowInTextInput: true));
        _shortcutRouter.RegisterOwned(new CommandRegistration(SettingsEditor.MoreActionsCommandId, settings,
            SettingsActive, () => settings.IsEditable, settings.ToggleSettingsMore, Priority: 100));
    }

    private void RegisterPluginCommands()
    {
        if (_shortcutRouter == null) return;
        PluginsPage? VisiblePlugins() => (SourcesPageHost.Content as SourcesPage)?.PluginManagement is { IsEffectivelyVisible: true } page
            ? page : null;
        foreach (string id in PluginsPage.PluginActionCommandIds)
            _shortcutRouter.RegisterOwned(new CommandRegistration(id, SourcesPageHost,
                () => _selectedPage == WorkspacePage.Sources && !_largeReaderOpen && _gallery == null && VisiblePlugins() != null,
                () => VisiblePlugins()?.CanExecutePluginAction(id) == true,
                () => _ = VisiblePlugins()?.ExecutePluginShortcutAsync(id),
                () => VisiblePlugins()?.PluginActionDisabledReason(id), Priority: 100));
    }

    private bool _archiveTagAndFilterCommandsRegistered;

    // Tags and the archive filter surface act on a target that exists several times (list rows, reader thread,
    // tiles, gallery): each is resolved when the key is pressed, not taken from a visible button.
    private void RegisterTagAndFilterCommands()
    {
        if (_shortcutRouter == null) return;
        RegisterArchiveTagAndFilterCommands();
        RegisterMediaPageCommands();
    }

    private void RegisterArchiveTagAndFilterCommands()
    {
        if (_shortcutRouter == null || _archivePage is not { } archive || _archiveTagAndFilterCommandsRegistered) return;
        _archiveTagAndFilterCommandsRegistered = true;
        bool ArchiveActive() => _selectedPage == WorkspacePage.Archive && _gallery == null;
        _shortcutRouter.RegisterOwned(new CommandRegistration("thread.tags", archive, ArchiveActive,
            () => archive.ThreadTagsShortcutTarget != null, archive.OpenThreadTagsByShortcut, Priority: 100));
        _shortcutRouter.RegisterOwned(new CommandRegistration("archive.filters-toggle", archive,
            () => ArchiveActive() && !_largeReaderOpen, () => !archive.IsReaderDialogOpen,
            archive.ToggleFilterSurfaceByShortcut, Priority: 100, AllowInTextInput: true));
        // The reader toolbar's thread list switch has no default gesture; a gesture the user gives it runs here.
        _archiveCommandRegistrations.Add(_shortcutRouter.Register(new CommandRegistration("archive.thread-list.toggle", archive,
            () => ArchiveActive() && !_largeReaderOpen, () => !archive.IsReaderDialogOpen && archive.CanToggleThreadList,
            archive.ToggleThreadListByShortcut, Priority: 100)));
        // Following live and showing the new posts belong to the open thread, in the embedded and in the large reader.
        if (archive.FindControl<Control>("ArchiveReaderPane") is { } readerPane)
        {
            bool ReaderShown() => GalleryAllowsReader && !HasBlockingPageDecision()
                && (_largeReaderOpen || _selectedPage == WorkspacePage.Archive);
            _shortcutRouter.RegisterOwned(new CommandRegistration("archive.thread-list.toggle", readerPane,
                () => ReaderShown() && _largeReaderOpen, () => !archive.IsReaderDialogOpen && archive.CanToggleThreadList,
                archive.ToggleThreadListByShortcut, Priority: 100));
            _shortcutRouter.RegisterOwned(new CommandRegistration("archive.filters-toggle", archive.ThreadListFocusScope,
                () => ReaderShown() && _largeReaderOpen && archive.IsThreadListVisible, () => !archive.IsReaderDialogOpen,
                archive.ToggleFilterSurfaceByShortcut, Priority: 100, AllowInTextInput: true));
            // The thread's tags (Primary+T) in the large reader: it can be open over any page (Downloads, Media, the gallery's thread), where the archive's
            // own registration above has an invisible owner and an inactive page; the pane is the owner that is always on the screen with it.
            _shortcutRouter.RegisterOwned(new CommandRegistration("thread.tags", readerPane, () => ReaderShown() && _largeReaderOpen,
                () => archive.ThreadTagsShortcutTarget != null, archive.OpenThreadTagsByShortcut, Priority: 100));
            _shortcutRouter.RegisterOwned(new CommandRegistration("watch.follow-live", readerPane, ReaderShown,
                () => archive.CanToggleFollowLiveByShortcut, archive.ToggleFollowLiveByShortcut, Priority: 100));
            _shortcutRouter.RegisterOwned(new CommandRegistration("reader.show-new-posts", readerPane, ReaderShown,
                () => archive.CanShowNewPostsByShortcut, () => _ = archive.ShowReaderUpdatesAsync(), Priority: 100));
            // R8: the media sidebar switch works in both readers and switches the sidebar of the view it is used in (the archive view shows it
            // with "Always"); its steps act wherever it is shown (CanStepMediaSidebar).
            _shortcutRouter.RegisterOwned(new CommandRegistration("reader.sidebar.toggle", readerPane, ReaderShown,
                () => archive.CanToggleMediaSidebar, archive.ToggleMediaSidebar, Priority: 100));
            _shortcutRouter.RegisterOwned(new CommandRegistration("reader.sidebar.previous-media", readerPane, ReaderShown,
                () => archive.CanStepMediaSidebar(-1), () => archive.StepMediaSidebar(-1), Priority: 100));
            _shortcutRouter.RegisterOwned(new CommandRegistration("reader.sidebar.next-media", readerPane, ReaderShown,
                () => archive.CanStepMediaSidebar(1), () => archive.StepMediaSidebar(1), Priority: 100));
            _shortcutRouter.RegisterOwned(new CommandRegistration(PhotoSimilarityMenu.CommandId, readerPane, ReaderShown,
                () => archive.CanFindSimilarCurrentMedium(), archive.FindSimilarCurrentMedium, Priority: 100));
        }
    }

    private void RegisterMediaPageCommands()
    {
        if (_shortcutRouter == null || _mediaPage is not { } media || _mediaCommandsRegistered) return;
        _mediaCommandsRegistered = true;
        bool MediaActive() => _selectedPage == WorkspacePage.Media && !_largeReaderOpen && _gallery == null;
        _shortcutRouter.RegisterOwned(new CommandRegistration("media.sort", media, MediaActive,
            () => media.CanSort, media.OpenSortByShortcut, Priority: 100));
        _shortcutRouter.RegisterOwned(new CommandRegistration("media.shuffle", media, MediaActive,
            () => media.CanShuffle, media.ShuffleByShortcut, Priority: 100));
        _shortcutRouter.RegisterOwned(new CommandRegistration("media.tags.edit", media,
            () => _selectedPage == WorkspacePage.Media && !_largeReaderOpen && _gallery == null,
            () => media.SelectedTiles.Count > 0, () => _ = media.EditTagsByShortcutAsync(), Priority: 100));
        // The focus mode (M4): Shift+F is a typed capital in a text field, so the router leaves it to the field (no AllowInTextInput).
        _shortcutRouter.RegisterOwned(new CommandRegistration(MediaFocusMode.CommandId, media,
            () => _selectedPage == WorkspacePage.Media && !_largeReaderOpen && _gallery == null,
            () => media.CanToggleFocusMode, media.ToggleFocusModeByShortcut, Priority: 100));
        // The media panel's switch (S-4): Primary+Shift+M, as the reader's media sidebar; the choice is the Layout menu row's (saved).
        _shortcutRouter.RegisterOwned(new CommandRegistration(MeowChan.Desktop.MediaPanelKeys.ToggleCommandId, media,
            () => _selectedPage == WorkspacePage.Media && !_largeReaderOpen && _gallery == null,
            () => media.CanTogglePanel, media.TogglePanelByShortcut, Priority: 100));
        foreach (string placementCommandId in MeowChan.Desktop.MediaPanelKeys.PlacementCommandIds)
        {
            string id = placementCommandId;
            _shortcutRouter.RegisterOwned(new CommandRegistration(id, media,
                () => _selectedPage == WorkspacePage.Media && !_largeReaderOpen && _gallery == null,
                () => media.CanRunPanelPlacementCommand(id),
                () => { media.TryRunPanelPlacementCommand(id); },
                () => media.PanelPlacementDisabledReason(id), Priority: 100));
        }
        _shortcutRouter.RegisterOwned(new CommandRegistration(PhotoSimilarityMenu.CommandId, media,
            () => _selectedPage == WorkspacePage.Media && !_largeReaderOpen && _gallery == null,
            () => media.CanFindSimilarByShortcut, media.TryFindSimilarByShortcut, Priority: 100));
    }

    private void RegisterRuleTemplateCommands()
    {
        if (_shortcutRouter == null || _rulesPage == null) return;
        foreach (string suffix in new[] { "create", "edit", "delete", "preview", "apply", "undo-apply" })
        {
            string id = "rules.template-" + suffix;
            _shortcutRouter.RegisterOwned(new CommandRegistration(id, _rulesPage,
                () => _selectedPage == WorkspacePage.Rules && !_largeReaderOpen && _gallery == null,
                () => _rulesPage.CanExecuteTemplateCommand(id),
                () => _ = _rulesPage.ExecuteTemplateCommandAsync(id), Priority: 100));
        }
    }

    /// <summary>
    /// A key the person assigned to a command that only lives in the ⋯ menu or in the window frame (About, Quit, Check for updates, the full
    /// reading history, Danbooru, Maximize, Close, Show MeowChan): none of them has a button on the page, so neither the router nor the visible
    /// actions ever found them and the key did nothing. The menu entries are the executors: the entry that carries the command (visible, or kept
    /// off the screen by the work view like any reduced action) is pressed exactly as a click would; the window commands call what the caption
    /// buttons call. Commands with an explicit registration (import, continue reading, profiles, the view switch) keep their own route.
    /// </summary>
    private bool TryRunUnroutedShellCommand(KeyEventArgs e)
    {
        if (CommandBindings.Matches(e, "window.maximize")) { e.Handled = true; ToggleWindowMaximized(); return true; }
        if (CommandBindings.Matches(e, "window.close"))
        {
            if (_selectedPage == WorkspacePage.Booru && _gallery == null && !_largeReaderOpen
                && _booruPage?.View.TryCloseActiveTab(e) == true) return true;
            e.Handled = true;
            Close();
            return true;
        }
        if (CommandBindings.Matches(e, "app.show")) { e.Handled = true; RestoreWindow(); return true; }
        MenuItem[] hits = WorkspaceMenuItem.GetLogicalDescendants().OfType<MenuItem>()
            .Where(item => item.ItemCount == 0 && (item.IsVisible || WorkViewGate.HiddenByView(item))
                && CommandBindings.ActionId(item) is { } id && IsUnroutedShellCommand(id)
                && !CommandRouter.HasExplicitRegistration(id, this) && CommandBindings.Matches(e, id))
            .ToArray();
        if (hits.Length == 0) return false;
        e.Handled = true;
        // Several entries for one gesture are ambiguous (the bindings table reports such a pair); a disabled one swallows the key like a disabled button.
        if (hits.Length == 1) WorkViewActionStateGuard.Invoke(hits[0]);
        return true;
    }

    /// <summary>
    /// Whether <see cref="TryRunUnroutedShellCommand"/> may press the menu entry of <paramref name="id"/>. It runs in the window's tunnel, before the
    /// gallery, the reader and every page, so only a command of the shell itself qualifies: one whose execution context is "shell", which the conflict
    /// check compares with every page (S3 P2-2: "Change theme" had the context "settings", so a key the check accepted, F, toggled the theme in the
    /// gallery and swallowed its favourite key). Settings and the URL field are left to the shell key handler's own branches after the power block,
    /// which close the gallery and the large reader first; their menu entry would open the page behind the overlay (S3 P1-1).
    /// </summary>
    internal static bool IsUnroutedShellCommand(string id) =>
        id is not ("navigation.settings" or "input.focus-url" or CommandPaletteId)
        && EffectiveShortcutBindings.ExecutionContexts(id).Contains("shell", StringComparer.Ordinal);

    /// <summary>The main-page command the key is a gesture of (the footer order of <see cref="MainPageOrder.CommandIds"/>), or null. Danbooru counts
    /// only while it can open. The shell key handler runs the page it names, the tagging page included (built when first opened).</summary>
    internal static string? ShellPageCommand(KeyEventArgs e, bool canOpenBooru) =>
        MainPageOrder.CommandIds.FirstOrDefault(id => (id != "navigation.booru" || canOpenBooru) && CommandBindings.Matches(e, id));

    /// <summary>
    /// The execution context of the window's own routes (the router's registrations and the visible actions) for <paramref name="e"/>. They run in the
    /// window's bubble handler, after every page's <see cref="MeowChan.Desktop.Controls.KeyContextHost"/> scope has closed; asked without a context, a
    /// default that a saved binding took away in another context only (a saved reader command on Primary+T against "Thread tags", which also runs in the
    /// archive) counted as yielded everywhere (S3 P2-5). The context the innermost page host resolved for this key comes first; a key from outside every
    /// page (header, footer, the window itself) runs in the context of what the window shows.
    /// </summary>
    private string? ShellKeyContext(KeyEventArgs e) => ShellKeyContext(MeowChan.Desktop.Controls.KeyContextHost.ContextOf(e), _selectedPage,
        _largeReaderOpen, _gallery != null && !_gallerySuspended,
        // The saved segment is read lazily once (CurrentStatusSegment): only while the Status page shows, never as a side effect of an early key.
        _selectedPage == WorkspacePage.Status ? CurrentStatusSegment : StatusSegment.Statistics);

    internal static string? ShellKeyContext(string? resolved, WorkspacePage page, bool largeReaderOpen, bool galleryActive, StatusSegment segment)
    {
        if (resolved != null) return resolved;
        if (galleryActive) return "gallery";
        if (largeReaderOpen) return "reader";
        return page switch
        {
            WorkspacePage.Downloads => "downloads",
            WorkspacePage.Archive => "archive",
            WorkspacePage.Media => "media",
            WorkspacePage.Tagging => "tagging",
            WorkspacePage.Booru => "booru",
            WorkspacePage.Rules => "rules",
            WorkspacePage.Sources => "sources",
            WorkspacePage.Status => segment switch
            {
                StatusSegment.Diagnostics => "diagnostics",
                StatusSegment.Performance => "performance",
                _ => "statistics"
            },
            WorkspacePage.Settings => "settings",
            _ => null
        };
    }

    private void DisposeShortcutRouting()
    {
        ShortcutService.Changed -= OnShortcutsChanged;
        _shortcutRouter?.Dispose(); _shortcutRouter = null;
    }
    private void OnShortcutsChanged()
    {
        LegacyCommandAdapters.Register(this);
        RefreshShellCommands();
        RefreshInspectorSplitRateAndTag();
        if (_workspaceInitialized) UpdatePauseControls(_restoreCompleted && !WorkspaceEditorBusy);
        // Rebuild an already visible help panel from the same committed snapshot.
        if (ShellHelpOverlay.IsVisible)
        { DismissShellHelp(); ShowShellHelp(); }
    }
    private bool HasBlockingPageDecision() =>
        _selectedPage == WorkspacePage.Rules && _rulesPage?.IsRuleConfirmationOpen == true
        || _selectedPage == WorkspacePage.Sources && _pluginsPage?.IsDiscardConfirmationOpen == true;
    /// <summary>Whether an open gallery overlay (help, post panel, favourite question) keeps the workspace shortcuts away: only while the gallery is
    /// the active surface. A suspended gallery keeps its overlay state (the post panel stays open behind the large reader) but owns no key.</summary>
    internal static bool GalleryOwnsShortcutRouting(bool overlayOpen, bool suspended) => overlayOpen && !suspended;

    /// <summary>Whether the gallery blocks the shell's power commands (page navigation and the like): its help or favourite question owns the keys
    /// while it is the active surface; its side panel does not, and a suspended gallery never does.</summary>
    internal static bool GalleryBlocksShellPowerCommands(bool blocksUnfocusedHostKeys, bool suspended) => blocksUnfocusedHostKeys && !suspended;

    private bool RouteWorkspaceShortcut(KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || !IsEnabled || _isClosing || HasVisibleShellDialog()
            || HasBlockingPageDecision() || _archivePage?.IsReaderDialogOpen == true
            || ShellHelpOverlay.IsVisible) return false;
        if (QuickTagPopover.Current is { } popover && (popover.HasKeyScope(this) || popover.OwnsKeySource(e.Source))) return false;
        if (!CommandRouter.IsRoutingContextActive(this, e.Source)) return false;
        // The routes below are synchronous: the scope covers them and ends with this call (the gallery enters its own context inside).
        if (ShellKeyContext(e) is not { } context) return RouteWorkspaceShortcutInContext(e);
        using (EffectiveShortcutBindings.EnterKeyContext(context)) return RouteWorkspaceShortcutInContext(e);
    }

    private readonly HeldKeyLatch _mediaFullscreenKey = new();

    // Resolve the local alias separately from the global F11 and macOS shell bindings.
    private bool TryMediaFullscreen(KeyEventArgs e)
    {
        if (e.Key != Key.F || e.KeyModifiers != KeyModifiers.None || !CommandBindings.Matches(e, "window.fullscreen")
            || TextComposition.IsComposing(e.Source)) return false;
        e.Handled = true;
        _mediaFullscreenKey.Observe(this);
        if (!_mediaFullscreenKey.IsRepeat(e.Key)) ToggleFullscreen();
        return true;
    }

    private bool RouteWorkspaceShortcutInContext(KeyEventArgs e)
    {
        // An open gallery panel keeps the workspace shortcuts away, but not the gallery's own keys while nothing has the focus.
        // A suspended gallery (the large reader is open over it) is hidden and owns no key: its panel or help state must not refuse the reader's routes.
        if (_gallery is { } openGallery && GalleryOwnsShortcutRouting(openGallery.IsOverlayOpen, _gallerySuspended))
            return !openGallery.BlocksUnfocusedHostKeys && openGallery.RouteUnfocusedHostShortcut(e);
        if (_shortcutRouter?.Route(e) == true) return true;
        // Gallery's tunnel handler owns its native-control and effective-gesture
        // policy. Only a genuine unfocused Window input may enter that same policy
        // here; focused controls and foreign native roots are never retried.
        if (_gallery != null && !_gallerySuspended) return _gallery.RouteUnfocusedHostShortcut(e);
        if (!CanExecuteShellPowerCommand(e.Source, e.Key)) return false;
        if (_selectedPage == WorkspacePage.Downloads && CommandBindings.Matches(e, "watch.copy-all-links"))
        {
            if (!CanCopyListUrls || CopyListUrlsButton.Command?.CanExecute(CopyListUrlsButton.CommandParameter) != true) return false;
            e.Handled = true;
            CommandBindings.InvokeAction(CopyListUrlsButton);
            return true;
        }
        if (_largeReaderOpen && _archivePage?.FindControl<Control>("ArchiveReaderPane") is Control pane)
        {
            // The reader's tunnel handler exclusively owns these navigation
            // commands, including its native-control exclusions. Retrying an
            // unhandled gesture via the visible buttons bypasses that policy.
            if (ShortcutService.Current.Matches(e, "reader.previous-post")
                || ShortcutService.Current.Matches(e, "reader.next-post")
                || ShortcutService.Current.Matches(e, "reader.previous-thread")
                || ShortcutService.Current.Matches(e, "reader.next-thread")) return false;
            return CommandBindings.RouteVisibleActions(pane, e);
        }
        return CommandBindings.RouteVisibleActions(this, e);
    }
}
