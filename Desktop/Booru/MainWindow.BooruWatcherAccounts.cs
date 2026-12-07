using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;

namespace MeowChan;

public partial class MainWindow
{
    // A null status represents a read in flight, shared by both watcher views.
    private readonly Dictionary<BooruAccountScope, BooruAccountStatus?> _watcherAccountReads = new();
    private CancellationTokenSource? _watcherAccountReadsLifetime;
    private WorkspacePage? _watcherAccountPage;

    private BooruAccountManagement? GetWatcherAccount(BooruWorkbenchServices services) =>
        GetBooruAccounts().FirstOrDefault(account => account.Scope.PluginId == services.PluginId
            && account.Scope.SourceId == services.Search.ProviderId && account.Scope.InstanceId == services.Search.InstanceId
            && account.Descriptor.Operations.HasFlag(BooruAccountOperations.Watcher));

    private (BooruAccountScope? Scope, string? GrantProblem, string? CheckProblem) GetWatcherAccountState(BooruWorkbenchServices services)
    {
        if (services.WatchersWithheld)
            return (null, "booru.ui.watcher.why.SourceWithheld", "booru.ui.watcher.why.SourceWithheld");
        var account = GetWatcherAccount(services);
        if (account is not { Descriptor.Access: BooruAccountAccess.Required }) return (account?.Scope, null, null);
        if (_watcherAccountReads.GetValueOrDefault(account.Scope) is not { } status)
            return (account.Scope, null, "booru.ui.watchers.loading");
        string? grantProblem = BooruWatcherPresentation.AccountProblem(status, errorCode: null);
        return (account.Scope, grantProblem, grantProblem);
    }

    private void RefreshWatcherVisits(bool coalesceDownloadsProgress = false)
    {
        RefreshWatcherAccountVisit();
        RefreshDownloadsWatcherVisit(coalesceDownloadsProgress);
    }

    private void RefreshWatcherAccountVisit()
    {
        if (_isClosing)
        {
            EndWatcherAccountVisit();
            return;
        }

        WorkspacePage? page = DownloadsWatcherTabShowing ? WorkspacePage.Downloads
            : _selectedPage == WorkspacePage.Booru && CanOpenBooru && _booruPage?.View.IsWatchersTabSelected == true
                ? WorkspacePage.Booru : null;
        bool entering = _watcherAccountPage != page;
        _watcherAccountPage = page;
        if (page is null) return;

        var accounts = _session.ActiveBooruServices.Where(services => services.SupportsWatchers)
            .Select(GetWatcherAccount).OfType<BooruAccountManagement>()
            .Where(account => account.Descriptor.Access == BooruAccountAccess.Required)
            .DistinctBy(account => account.Scope).ToArray();
        foreach (var scope in _watcherAccountReads.Keys.Except(accounts.Select(account => account.Scope)).ToArray())
            if (_watcherAccountReads[scope] is not null) _watcherAccountReads.Remove(scope);

        CancellationToken token = (_watcherAccountReadsLifetime ??= new()).Token;
        foreach (var account in accounts)
        {
            if (_watcherAccountReads.TryGetValue(account.Scope, out var status) && (status is null || !entering)) continue;
            _watcherAccountReads[account.Scope] = null;
            OpenActions.Start(() => ReadWatcherAccountAsync(account, token), "booru.watcher.account");
        }
        if (page == WorkspacePage.Booru) _booruPage?.View.RefreshWatcherPresentation();
    }

    private async Task ReadWatcherAccountAsync(BooruAccountManagement account, CancellationToken token)
    {
        BooruAccountStatus status;
        try { status = await account.StatusAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch
        {
            if (!token.IsCancellationRequested) _watcherAccountReads.Remove(account.Scope);
            throw;
        }
        if (token.IsCancellationRequested) return;
        _watcherAccountReads[account.Scope] = status;
        if (_watcherAccountPage is null) return;
        _booruPage?.View.RefreshWatcherPresentation();
        RenderDownloadsWatchers();
    }

    private void EndWatcherAccountVisit()
    {
        _watcherAccountReads.Clear();
        _watcherAccountPage = null;
        if (_watcherAccountReadsLifetime is not { } lifetime) return;
        _watcherAccountReadsLifetime = null;
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
