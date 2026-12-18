using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Controls.Notifications;
using System.Threading.Tasks;
using System.Threading;
using System.Linq;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;

namespace MeowChan;

// The Danbooru workbench entry of the Workspace menu (command "booru.open"). InitializeBooru() runs from
// MainWindow.Navigation.cs; the entry is visible when Booru has a running source or an installed source to activate.
public partial class MainWindow
{
    private MenuItem? _booruMenu;

    private bool HasLiveBooruWorkbench => !_isClosing && _config.ShowBooruTools
        && _session.State == DesktopSessionState.Ready && _session.BooruInitialStartCompleted
        && (_session.BooruServices != null || _session.DisabledBooruWorkbenchServices != null);

    private bool CanOpenEarlyBooruPlaceholder => !_isClosing && _config.ShowBooruTools
        && (_session.State == DesktopSessionState.Starting
            || (_session.State == DesktopSessionState.Ready && !_session.BooruInitialStartCompleted))
        && (_session.Plugins != null || _session.BooruServices != null || _session.DisabledBooruWorkbenchServices != null);

    private bool CanOpenBooru => HasLiveBooruWorkbench || CanOpenEarlyBooruPlaceholder;

    private void InitializeBooru()
    {
        // Machine codes inside the page's sentences use the shared Booru message catalog.
        BooruText.CodeText = BooruCodeTexts.Localized;
        _booruMenu = CommandBindings.CreateMenuItem("booru.open", ShowBooruWorkbench, () => CanSelectPage(WorkspacePage.Booru));
        _booruMenu.IsVisible = CanOpenBooru;
        int at = _postBookmarksMenu is null ? -1 : WorkspaceMenuItem.Items.IndexOf(_postBookmarksMenu);
        WorkspaceMenuItem.Items.Insert(at >= 0 ? at + 1 : WorkspaceMenuItem.Items.Count, _booruMenu);
        // Check workbench availability when the menu opens.
        WorkspaceMenuItem.SubmenuOpened += (_, _) =>
        {
            _booruMenu.IsVisible = CanOpenBooru;
            CommandBindings.Refresh(_booruMenu);
        };
        // One quiet information notification per finished automatic check that queued new originals.
        _session.BooruWatcherQueued += OnBooruWatcherQueued;
        _session.BooruDownloadsCompleted += NotifyBackgroundBooruDownloadsCompleted;
        _session.BooruChanged += OnBooruChanged;
        InitializeBooruMedia();
        BooruPageHost.PropertyChanged += (_, e) =>
        {
            if (e.Property != Avalonia.Visual.IsVisibleProperty) return;
            if (e.NewValue is false) _booruPage?.ReleaseHiddenBitmaps();
            else if (e.NewValue is true) _booruPage?.RestoreVisibleBitmaps();
        };
        Closed += (_, _) =>
        {
            _session.BooruWatcherQueued -= OnBooruWatcherQueued;
            _session.BooruDownloadsCompleted -= NotifyBackgroundBooruDownloadsCompleted;
            _session.BooruChanged -= OnBooruChanged;
            if (!_booruAddLifetime.IsCancellationRequested) _booruAddLifetime.Cancel();
        };
    }

    internal async Task<bool> UseAsBooruSearch(string query) => (await OpenBooruSearchDraftAsync(query)).Opened;

    private async Task<(bool Opened, int? Limit)> OpenBooruSearchDraftAsync(string query, BooruWorkbenchServices? source = null, bool isSafebooru = false,
        CancellationToken? external = null)
    {
        if (external == null && CanOpenBooru && _session.BooruServices != null && _session.BooruContent?.HasChoice == false)
        {
            RequestBooruContentChoice(() => OpenActions.Start(() => OpenBooruSearchDraftAsync(query, source, isSafebooru), "booru.search.open"));
            return (true, null);
        }
        if (!CanOpenBooru || !NavigateWorkspaceCore(WorkspacePage.Booru, activateArchive: true, openDisabledBooru: false,
                rememberPage: external == null) || _booruPage is not { } page)
            return default;
        await page.SearchTabsReady.WaitAsync(external ?? default);
        return !_isClosing && _selectedPage == WorkspacePage.Booru && ReferenceEquals(_booruPage, page)
            ? OpenBooruSearchDraft(page, query, source, isSafebooru) : default;
    }

    // Source tags and addresses hand over an editable query. The user submits it from the workbench.
    private (bool Opened, int? Limit) OpenBooruSearchDraft(BooruPage page, string query, BooruWorkbenchServices? source = null, bool isSafebooru = false)
    {
        if (!page.View.TryShowQueryInNewTab(query, source?.Search, isSafebooru)) return (false, page.View.SearchTabs.Limit);
        Dispatcher.UIThread.Post(() =>
        {
            if (CanOpenBooru && _selectedPage == WorkspacePage.Booru && ReferenceEquals(_booruPage, page)
                && ReferenceEquals(_session.BooruServices, page.Services))
                page.View.FocusSearchInput();
        });
        return (true, null);
    }

    private Task<bool> EnsureBooruContentChoiceAsync(Window owner) => _session.BooruContent?.HasChoice == false
        ? RequestBooruContentChoiceAsync(owner) : Task.FromResult(CanOpenBooru);

    private (bool Opened, int? Limit) OpenMediaBooruSearchDraft(BooruPage page, string query, BooruWorkbenchServices source)
    {
        if (!_restoreCompleted || WorkspaceCommandBusy) return default;
        var result = OpenBooruSearchDraft(page, query, source);
        if (!result.Opened) return result;
        if (!NavigateWorkspace(WorkspacePage.Booru)) return default;
        if (_gallery != null) CloseGallery(restoreOrigin: false);
        if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
        return result;
    }

    // Uses the shell's ordinary notification path, so the user's "information notifications" setting applies.
    // Failures, cooldowns and checks that found nothing never come here, and a check started on the page reports there.
    private void OnBooruWatcherQueued(BooruWatcherCheckNotice notice)
    {
        if (notice.Queued <= 0) return;
        ShowBooruWatcherQueued(notice);
    }

    internal void ShowBooruWatcherQueued(BooruWatcherCheckNotice notice) =>
        ShowNotification(Texts.T("booru.ui.notify.queued.title"), Texts.T("booru.ui.notify.queued", notice.Query, notice.Queued),
            NotificationType.Success, context: notice.WatcherId, operation: "booru.watcher.queued");

    private async Task ShowBooruSourceWatchersAsync(string sourceId)
    {
        if (!await EnsureBooruContentChoiceAsync(this) || _selectedPage != WorkspacePage.Sources
            || !NavigateWorkspace(WorkspacePage.Booru) || _booruPage is not { } page) return;
        await page.SearchTabsReady;
        if (_isClosing || _selectedPage != WorkspacePage.Booru || !ReferenceEquals(_booruPage, page)
            || page.Model.Sources.FirstOrDefault(source => source.Search.ProviderId == sourceId) is not { } source) return;
        page.View.ShowWatchers(source.Search);
    }

    private void ShowBooruWorkbench()
    {
        if (CanSelectPage(WorkspacePage.Booru) && NavigateWorkspace(WorkspacePage.Booru))
            RecordStartupInputAccepted(WorkspacePage.Booru);
    }

    internal (string SourceName, bool IsDisabled)? ResolveBooruLinkForReader(System.Uri uri)
    {
        if (!_restoreCompleted || _isClosing || !_config.ShowBooruTools) return null;
        BooruSourceAddress? parsed = _session.TryParseInstalledBooruAddress(uri.AbsoluteUri);
        if (parsed is null) return null;
        if (_session.ActiveBooruServices.Any(source => source.Search.ProviderId == parsed.SourceId))
            return (parsed.SourceName, false);
        return _session.GetInstalledBooruWorkbenchSources().Any(source => source.Source.SourceId == parsed.SourceId && source.IsDisabled)
            ? (parsed.SourceName, true) : null;
    }

    internal async Task<bool> OpenBooruLinkFromReaderAsync(System.Uri uri)
    {
        if (!_restoreCompleted || _isClosing || !_config.ShowBooruTools) return false;
        BooruSourceAddress? parsed = _session.TryParseInstalledBooruAddress(uri.AbsoluteUri);
        if (parsed is null) return false;
        BooruInputMode mode = parsed.Kind == MeowChan.Booru.DanbooruAddressKind.Post ? BooruInputMode.Post : BooruInputMode.Tags;
        string input = parsed.Kind == MeowChan.Booru.DanbooruAddressKind.Post
            ? parsed.PostId ?? string.Empty
            : parsed.PrefilledQuery(out _);

        if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
        if (_gallery != null) CloseGallery(restoreOrigin: false);

        BooruWorkbenchServices? active = _session.ActiveBooruServices.FirstOrDefault(source =>
            source.Search.ProviderId == parsed.SourceId);
        if (active is not null)
        {
            if (!await EnsureBooruContentChoiceAsync(this) || !NavigateWorkspace(WorkspacePage.Booru)
                || _booruPage is not { } activePage) return false;
            await activePage.SearchTabsReady;
            if (_isClosing || _selectedPage != WorkspacePage.Booru || !ReferenceEquals(_booruPage, activePage)) return false;
            if (!activePage.View.TryShowQueryInNewTab(input, active.Search, parsed.IsSafebooru)) return false;
            if (mode == BooruInputMode.Post)
            {
                activePage.Model.Search.SetMode(BooruInputMode.Post);
                activePage.Model.Search.SetInput(input);
            }
            activePage.View.FocusSearchInput();
            return true;
        }

        BooruDisabledSourceInfo? disabled = _session.GetInstalledBooruWorkbenchSources()
            .FirstOrDefault(source => source.Source.SourceId == parsed.SourceId && source.IsDisabled);
        if (disabled is null) return false;

        if (!NavigateWorkspaceCore(WorkspacePage.Booru, activateArchive: true, openDisabledBooru: true)
            || _booruPage is not { } page) return false;
        await page.SearchTabsReady;
        if (_isClosing || _selectedPage != WorkspacePage.Booru || !ReferenceEquals(_booruPage, page)) return false;
        return page.View.TryShowDisabledSourceInNewTab(disabled, input, mode);
    }
}
