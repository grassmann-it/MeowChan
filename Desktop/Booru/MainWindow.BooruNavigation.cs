using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

/// <summary>
/// Main-window host hooks for the lazy Booru workspace page and its presentation-only switch.
/// The page owns the existing workbench model; this file only owns composition identity,
/// navigation visibility and final lifetime.
/// </summary>
public partial class MainWindow
{
    private BooruPage? _booruPage;
    private bool _booruContentDialogOpen;

    private void RequestBooruContentChoice(Action? confirmed = null) => OpenActions.Start(async () =>
    {
        if (await RequestBooruContentChoiceAsync(this)) confirmed?.Invoke();
    }, "booru.content.choice");

    private async Task<bool> RequestBooruContentChoiceAsync(Window owner)
    {
        if (_booruContentDialogOpen || _session.BooruContent is not { } content || !owner.IsVisible) return false;
        _booruContentDialogOpen = true;
        try
        {
            DesktopSessionHost session = _session;
            bool Current(Window window) => window.IsVisible && !_isClosing && CanOpenBooru
                && ReferenceEquals(session, _session) && ReferenceEquals(session.BooruContent, content);
            BooruContentProfileSnapshot snapshot = await session.ReadBooruContentForEditAsync();
            if (!Current(owner)) return false;
            BooruContentDialog dialog = new(snapshot, session.SaveBooruContentAsync, async contentDialog =>
            {
                BooruContentProfileSnapshot latest = await session.ReadBooruContentForEditAsync();
                if (!Current(contentDialog) || latest.State != BooruContentProfileState.Ready) return false;
                var profiles = new BooruNamedContentProfileDialog(latest, session.SaveBooruContentProfilesAsync);
                return await profiles.ShowDialog<bool>(contentDialog);
            });
            return await dialog.ShowDialog<bool>(owner) && owner.IsVisible && !_isClosing && CanOpenBooru;
        }
        catch (ObjectDisposedException) when (_isClosing)
        {
            // The background read can reach the profile lease after shutdown has released it.
            return false;
        }
        finally { _booruContentDialogOpen = false; }
    }

    private async Task<BooruTagBlacklistOutcome> ConfirmAndAddTagToBlacklistAsync(
        Window owner, DesktopSessionHost session, BooruWorkspaceContent? content, string tag)
    {
        if (_booruContentDialogOpen || content is null || !owner.IsVisible || !BooruContentBlacklist.IsStandaloneTag(tag))
            return BooruTagBlacklistOutcome.Cancelled;
        _booruContentDialogOpen = true;
        try
        {
            bool Current() => owner.IsVisible && !_isClosing && CanOpenBooru
                && ReferenceEquals(session, _session) && ReferenceEquals(session.BooruContent, content);
            BooruContentProfileSnapshot latest = await session.ReadBooruContentForEditAsync();
            if (!Current()) return BooruTagBlacklistOutcome.Cancelled;
            if (latest.State != BooruContentProfileState.Ready) return BooruTagBlacklistOutcome.Failed;
            if (BooruContentBlacklist.ContainsStandaloneTag(latest.Settings.GlobalBlacklist, tag))
                return BooruTagBlacklistOutcome.AlreadyBlacklisted;

            BooruNamedContentProfile? activeProfile = latest.Profiles.FirstOrDefault(profile => profile.Id == latest.ActiveProfileId);
            string profileName = activeProfile is not null
                ? BooruNamedContentProfileDialog.DisplayName(activeProfile)
                : Texts.T("booru.content.profiles.default");
            bool confirmed = await DialogPrompt.ConfirmAsync(
                owner,
                Texts.T("booru.content.blacklistTag.title"),
                Texts.T("booru.content.blacklistTag.confirm", tag, profileName),
                Texts.T("booru.content.blacklistTag.accept"),
                Texts.T("booru.ui.cancel"),
                danger: true,
                automationId: "BooruBlacklistTagConfirm");
            if (!confirmed || !Current()) return BooruTagBlacklistOutcome.Cancelled;

            if (!BooruContentBlacklist.TryAppendStandaloneTag(latest.Settings.GlobalBlacklist, tag, out string updated))
                return BooruContentBlacklist.ContainsStandaloneTag(latest.Settings.GlobalBlacklist, tag)
                    ? BooruTagBlacklistOutcome.AlreadyBlacklisted
                    : BooruTagBlacklistOutcome.Failed;

            await session.SaveBooruContentAsync(new BooruContentEdit(latest, MaximumRating: null, GlobalBlacklist: updated));
            return BooruTagBlacklistOutcome.Added;
        }
        catch (ObjectDisposedException) when (_isClosing)
        {
            return BooruTagBlacklistOutcome.Cancelled;
        }
        catch (BooruContentRevisionException)
        {
            return BooruTagBlacklistOutcome.Changed;
        }
        catch (BooruContentRuleException)
        {
            return BooruTagBlacklistOutcome.Failed;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Serilog.Log.Warning(error, "Could not add tag to the Booru blacklist");
            return BooruTagBlacklistOutcome.Failed;
        }
        finally { _booruContentDialogOpen = false; }
    }
    private BooruSearchTabStore? _booruTabStore;
    private readonly BooruUnavailableNavigation _booruUnavailableNavigation = new();
    private bool _booruFallbackRestoreContinuation;
    private bool _booruFallbackRestoreSettled;
    private (string SourceId, BooruInputMode Mode, string Input, bool AutoSubmit)? _pendingEnabledBooruTab;

    internal BooruPage? BooruPageForTests => _booruPage;

    /// <summary>Returns the current page only for the exact service composition that created it.</summary>
    private bool EnsureBooruPage(bool openDisabledBooru = false)
    {
        if (!CanOpenBooru) return false;
        if (!HasLiveBooruWorkbench)
        {
            MountStartupPlaceholder(WorkspacePage.Booru, BooruPageHost);
            return true;
        }
        IReadOnlyList<BooruWorkbenchServices> sources = _session.ActiveBooruServices;
        IReadOnlyList<BooruDisabledSourceInfo> installedSources = _session.GetInstalledBooruWorkbenchSources();
        if (_booruPage is { } current && current.HasSources(sources) && current.HasInstalledSources(installedSources))
        {
            if (!ReferenceEquals(BooruPageHost.Content, current)) BooruPageHost.Content = current;
            return true;
        }
        if (!openDisabledBooru && sources.Count > 0 && _session.BooruContent?.HasChoice == false)
        {
            RequestBooruContentChoice(() => NavigateWorkspace(WorkspacePage.Booru));
            return false;
        }
        if ((sources.FirstOrDefault() ?? _session.DisabledBooruWorkbenchServices) is not { } services) return false;

        string pendingDraft = TakeStartupBooruDraft();
        // A provider/profile composition is a lifetime boundary, even when it exposes the
        // same provider id. Never let callbacks from the previous page reach the new one.
        DisposeBooruPage();
        DisposeStartupPlaceholder(WorkspacePage.Booru);
        BooruPage page = new(services, sources, installedSources: installedSources, watcherList: _session.GetBooruWatcherList);
        page.View.EditContent = () => RequestBooruContentChoice();
        page.View.EnableDisabledSource = EnableDisabledBooruSourceFromWorkbenchAsync;
        DesktopSessionHost session = _session;
        page.View.ResolveSourceMaturity = (pluginId, source) =>
            ReferenceEquals(_session, session) ? session.Plugins?.GetBooruSourceMaturity(pluginId, source) : null;
        page.View.SwitchContentProfile = (id, revision) =>
            ReferenceEquals(_session, session) && ReferenceEquals(_booruPage, page) && _selectedPage == WorkspacePage.Booru
                && CanOpenBooru && _profileDialog is null && !_booruContentDialogOpen
                ? session.SwitchBooruContentProfileAsync(id, revision) : Task.CompletedTask;
        page.View.AddTagToBlacklist = tag =>
            ReferenceEquals(_session, session) && ReferenceEquals(_booruPage, page) && _selectedPage == WorkspacePage.Booru
                && CanOpenBooru && _profileDialog is null && !_booruContentDialogOpen
                ? ConfirmAndAddTagToBlacklistAsync(this, session, session.BooruContent, tag)
                : Task.FromResult(BooruTagBlacklistOutcome.Cancelled);
        page.View.CanNavigateWatcher = source => ReferenceEquals(_session, session) && ReferenceEquals(_booruPage, page)
            && CanOpenBooru && _profileDialog is null && _selectedPage == WorkspacePage.Booru
            && _session.ActiveBooruServices.Any(active => ReferenceEquals(active.Search, source));
        page.View.ShowWatcherFindings = ShowDownloadsWatcherFindings;
        page.View.ResolveSearchAccount = view =>
            ReferenceEquals(_session, session) && ReferenceEquals(_booruPage, page) && CanOpenBooru && _profileDialog is null
            && session.Plugins is { } plugins && session.ActiveBooruServices is { } active && page.HasSources(active)
                ? BooruAccountManagement.ResolveForegroundScope(view, active, plugins.GetBooruAccounts())
                : null;
        page.View.OpenSearchAccount = (scope, stillRequested) =>
        {
            if (_selectedPage == WorkspacePage.Booru) OpenBooruAccount(scope, stillRequested);
        };
        page.View.ResolveWatcherAccount = GetWatcherAccountState;
        page.View.WatchersTabChanged = () =>
        {
            if (ReferenceEquals(_booruPage, page)) RefreshWatcherAccountVisit();
        };
        page.View.OpenWatcherAccount = page.View.OpenSearchAccount;
        page.View.SetWatcherSessionPaused(session.Projection.IsPaused);
        page.View.SearchTabs.ClosedTab = session.ClosedBooruSearchTab;
        page.View.AttachSearchMemory(session.GetBooruSearchMemoryStore());
        ConfigureBooruMediaLinks(page);
        ConfigureBooruViewPreferences(page);
        // The sdk-mismatch repair route (MainWindow.BooruRepair): review, confirm, restart.
        AttachBooruRepair(page, services);
        page.ApplyWorkView(ConfiguredWorkView, viewChanged: true);
        _ = page.RestoreSearchTabs(_booruTabStore ??= _session.CreateBooruSearchTabStore(), _session.Config);
        _booruPage = page;
        BooruPageHost.Content = page;
        ForwardStartupCapabilitiesTo(page);
        if (!string.IsNullOrWhiteSpace(pendingDraft) && sources.Count > 0)
        {
            OpenActions.Start(async () =>
            {
                await page.SearchTabsReady;
                if (!_isClosing && ReferenceEquals(_booruPage, page) && _selectedPage == WorkspacePage.Booru)
                    page.View.TryShowQueryInNewTab(pendingDraft, sources[0].Search, isSafebooru: false);
            }, "booru.restore-early-draft");
        }
        if (_pendingEnabledBooruTab is { } pending
            && sources.Any(active => active.Search.ProviderId == pending.SourceId))
        {
            _pendingEnabledBooruTab = null;
            OpenActions.Start(async () =>
            {
                await page.SearchTabsReady;
                if (!_isClosing && ReferenceEquals(_booruPage, page))
                    page.View.SelectEnabledSourceAfterActivation(pending.SourceId, pending.Mode, pending.Input, pending.AutoSubmit);
            }, "booru.restore-enabled-source");
        }
        return true;
    }

    private async Task<SourceToggleResult> EnableDisabledBooruSourceFromWorkbenchAsync(
        BooruDisabledSourceInfo disabled, BooruInputMode mode, string input, bool autoSubmit)
    {
        if (_isClosing) return new SourceToggleResult(false);
        if (disabled.PluginId is not { } pluginId)
            return new SourceToggleResult(false, Texts.T("sources.inline.unavailable"));
        SourceToggleResult result = SetSourceEnabledOverrideForTests != null
            ? await SetSourceEnabledOverrideForTests(pluginId, disabled.Source.SourceId, true)
            : await _session.SetSourceEnabledAsync(pluginId, disabled.Source.SourceId, true);
        if (_isClosing || !result.Succeeded) return result;
        RefreshSourcesPage();
        if (_session.BooruContent?.HasChoice == false && !await EnsureBooruContentChoiceAsync(this))
            return result;
        _pendingEnabledBooruTab = (disabled.Source.SourceId, mode, input, autoSubmit);
        OnBooruChanged();
        if (_booruPage is { } page && _pendingEnabledBooruTab is { } stillPending
            && page.Model.Sources.Any(active => active.Search.ProviderId == stillPending.SourceId))
        {
            _pendingEnabledBooruTab = null;
            await page.SearchTabsReady;
            if (!_isClosing && ReferenceEquals(_booruPage, page))
                page.View.SelectEnabledSourceAfterActivation(stillPending.SourceId, stillPending.Mode, stillPending.Input, stillPending.AutoSubmit);
        }
        return result;
    }

    private Task FlushBooruSearchTabsAsync()
    {
        _booruPage?.FlushSearchTabs();
        return _booruTabStore?.PendingSave ?? Task.CompletedTask;
    }

    private void DisposeBooruPage()
    {
        BooruPage? page = _booruPage;
        _booruPage = null;
        if (page == null) return;
        if (ReferenceEquals(BooruPageHost.Content, page)) BooruPageHost.Content = null;
        DetachBooruRepair(page);
        page.Dispose();
    }

    private void OnBooruNavigationClick(object? sender, RoutedEventArgs e)
    {
        ToolsNavigationButton.Flyout?.Hide();
        if (NavigateWorkspace(WorkspacePage.Booru)) RecordStartupInputAccepted(WorkspacePage.Booru);
    }

    /// <summary>
    /// Reconciles a late composition/availability callback on the UI thread. Availability can
    /// change independently of the presentation switch; no source, watcher or download state is
    /// changed here.
    /// </summary>
    private void OnBooruChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnBooruChanged);
            return;
        }
        if (_isClosing) return;

        _settingsEditor?.SetBooruTabSources(_session.ActiveBooruServices.Select(source => source.Search));
        if (_booruPage is { } page
            && (!page.HasSources(_session.ActiveBooruServices)
                || !page.HasInstalledSources(_session.GetInstalledBooruWorkbenchSources())))
            DisposeBooruPage();
        if (_selectedPage == WorkspacePage.Booru && HasLiveBooruWorkbench)
        {
            _booruUnavailableNavigation.Clear();
            if (EnsureBooruPage())
            {
                BooruPageHost.IsVisible = true;
                _ = _booruPage?.ActivateAsync();
                RecordLivePromoted("booru");
            }
        }
        else if (_selectedPage == WorkspacePage.Booru)
        {
            if (!CanOpenBooru)
            {
                // Dispose the unavailable composition immediately, but do not bypass the shell's
                // admission/restore gates for the fallback. A blocked route remains pending and is
                // completed from the normal busy/restore transitions below.
                RequestBooruUnavailableFallback();
            }
        }
        RefreshWatcherVisits();
        SyncBooruNavigation();
        UpdateInteractionState();
        TryCompleteBooruUnavailableFallback();
    }

    /// <summary>
    /// Refreshes the Booru entries that depend on <c>Config.ShowBooruTools</c> ("Show Booru actions" in Settings › Appearance › Footer; the check
    /// box that used to stand in the footer and its twin in the ⋯ menu are gone, F1): the Danbooru tools entry of the ⋯ menu and the Booru entry of More.
    /// Nothing else is changed.
    /// </summary>
    private void RefreshBooruToolsPresentation()
    {
        if (_booruMenu != null) _booruMenu.IsVisible = CanOpenBooru;
        if (!CanOpenBooru) BooruMoreMenuItem.IsVisible = false;
        SyncBooruNavigation();
    }

    /// <summary>
    /// The footer's Booru button and the Booru entry of More follow <see cref="CanOpenBooru"/> (Booru composed or revoked, "Show Booru actions", session
    /// state). Runs the footer refresh when that value differs from the one the last refresh used, so the button appears or goes away at once instead of
    /// at the next resize or page change. Cheap when nothing changed; does nothing before the first footer refresh (the constructor builds it).
    /// </summary>
    private void SyncBooruNavigation()
    {
        if (_booruNavigationAvailable is not { } built || built == CanOpenBooru || _isClosing) return;
        UpdatePageNavigation();
    }

    private void RequestBooruUnavailableFallback()
    {
        if (_isClosing || _selectedPage != WorkspacePage.Booru || CanOpenBooru) return;
        // The disposed page must not remain the visible body while the ordinary route is gated.
        _booruPage?.View.DismissTileHoverPreview();
        if (BooruPageHost.Content is StartupPagePlaceholder) BooruPageHost.Content = null;
        DisposeStartupPlaceholder(WorkspacePage.Booru);
        BooruPageHost.IsVisible = false;
        _booruUnavailableNavigation.Request();
        TryCompleteBooruUnavailableFallback();
    }

    private void TryCompleteBooruUnavailableFallback()
    {
        if (!_booruUnavailableNavigation.IsPending || _isClosing || _selectedPage != WorkspacePage.Booru
            || CanOpenBooru) return;
        if (_booruUnavailableNavigation.TryComplete(() => NavigateWorkspace(WorkspacePage.Downloads))) return;
        if (!_restoreCompleted && !_booruFallbackRestoreContinuation && !_booruFallbackRestoreSettled)
        {
            _booruFallbackRestoreContinuation = true;
            // The restore task is assigned at the end of the constructor. Post once so an early
            // composition callback cannot observe that field before its assignment.
            Dispatcher.UIThread.Post(() => _ = CompleteBooruUnavailableFallbackAfterRestoreAsync());
        }
    }

    private async Task CompleteBooruUnavailableFallbackAfterRestoreAsync()
    {
        try { await _restoreTask.ConfigureAwait(false); }
        catch { /* The normal navigation gate remains closed after a failed restore. */ }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                _booruFallbackRestoreContinuation = false;
                _booruFallbackRestoreSettled = true;
                if (!_isClosing) TryCompleteBooruUnavailableFallback();
            });
        }
    }
}

internal sealed class BooruUnavailableNavigation
{
    internal bool IsPending { get; private set; }

    internal void Request() => IsPending = true;

    internal void Clear() => IsPending = false;

    internal bool TryComplete(Func<bool> navigate)
    {
        ArgumentNullException.ThrowIfNull(navigate);
        if (!IsPending || !navigate()) return false;
        IsPending = false;
        return true;
    }
}
