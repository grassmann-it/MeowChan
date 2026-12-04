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
    private sealed class WatcherAccountRead(BooruAccountScope scope)
    {
        internal BooruAccountScope Scope { get; } = scope;
        internal BooruAccountStatus? Status { get; set; }
    }

    private readonly Dictionary<BooruWorkbenchServices, WatcherAccountRead> _watcherAccountReads = new();
    private CancellationTokenSource? _watcherAccountVisit;

    private BooruAccountManagement? GetWatcherAccount(BooruWorkbenchServices services) =>
        GetBooruAccounts().FirstOrDefault(account => account.Scope.PluginId == services.PluginId
            && account.Scope.SourceId == services.Search.ProviderId && account.Scope.InstanceId == services.Search.InstanceId
            && account.Descriptor.Operations.HasFlag(BooruAccountOperations.Watcher));

    private (BooruAccountScope? Scope, string? GrantProblem, string? CheckProblem) GetWatcherAccountState(BooruWorkbenchServices services)
    {
        var account = GetWatcherAccount(services);
        if (account is not { Descriptor.Access: BooruAccountAccess.Required }) return (account?.Scope, null, null);
        if (!_watcherAccountReads.TryGetValue(services, out var read) || read.Scope != account.Scope || read.Status is null)
            return (account.Scope, null, "booru.ui.watchers.loading");
        string? grantProblem = BooruWatcherPresentation.AccountProblem(read.Status, errorCode: null);
        return (account.Scope, grantProblem, grantProblem);
    }

    private void RefreshWatcherVisits()
    {
        RefreshWatcherAccountVisit();
        RefreshDownloadsWatcherVisit();
    }

    private void RefreshWatcherAccountVisit()
    {
        if (_isClosing || !(DownloadsWatcherTabShowing || _selectedPage == WorkspacePage.Booru && CanOpenBooru))
        {
            EndWatcherAccountVisit();
            return;
        }

        CancellationToken token = (_watcherAccountVisit ??= new()).Token;
        var active = _session.ActiveBooruServices;
        foreach (var services in _watcherAccountReads.Keys.Except(active).ToArray()) _watcherAccountReads.Remove(services);
        foreach (var services in active)
        {
            if (!services.SupportsWatchers || GetWatcherAccount(services) is not { Descriptor.Access: BooruAccountAccess.Required } account)
            {
                _watcherAccountReads.Remove(services);
                continue;
            }
            if (_watcherAccountReads.GetValueOrDefault(services)?.Scope == account.Scope) continue;
            WatcherAccountRead read = new(account.Scope);
            _watcherAccountReads[services] = read;
            OpenActions.Start(() => ReadWatcherAccountAsync(services, account, read, token), "booru.watcher.account");
        }
    }

    private async Task ReadWatcherAccountAsync(BooruWorkbenchServices services, BooruAccountManagement account,
        WatcherAccountRead read, CancellationToken token)
    {
        BooruAccountStatus status;
        try { status = await account.StatusAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        if (token.IsCancellationRequested || !ReferenceEquals(_watcherAccountReads.GetValueOrDefault(services), read)
            || GetWatcherAccount(services)?.Scope != account.Scope) return;
        read.Status = status;
        _booruPage?.View.RefreshWatcherPresentation();
        RenderDownloadsWatchers();
    }

    private void EndWatcherAccountVisit()
    {
        _watcherAccountReads.Clear();
        if (_watcherAccountVisit is not { } visit) return;
        _watcherAccountVisit = null;
        visit.Cancel();
        visit.Dispose();
    }
}
