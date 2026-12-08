using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

internal sealed record BooruAccountManagement(SourceDescription Source, BooruAccountDescriptor Descriptor,
    BooruAccountScope Scope, BooruAccountBinding Accounts, BooruHostServices Services)
{
    internal Func<Task>? RedactSavedRowsAsync { get; init; }

    // Only the active workbench source and its registered local account can supply a route.
    // Use the executed operation, not the current editable search mode.
    internal static BooruAccountScope? ResolveForegroundScope(BooruSearchView view, IReadOnlyList<BooruWorkbenchServices> activeSources,
        IReadOnlyList<BooruAccountManagement> accounts)
    {
        if (!view.RequiresAccount || activeSources.FirstOrDefault(source => source.Search.ProviderId == view.ProviderId
            && source.Search.InstanceId == view.InstanceId)?.PluginId is not { } owner) return null;

        BooruAccountOperations operation = view.IsPostResult ? BooruAccountOperations.ReadPost : BooruAccountOperations.Search;
        return accounts.FirstOrDefault(account => account.Scope.PluginId == owner && account.Scope.SourceId == view.ProviderId
            && account.Scope.InstanceId == view.InstanceId
            && account.Descriptor.Access is BooruAccountAccess.Optional or BooruAccountAccess.Required
            && account.Descriptor.Operations.HasFlag(operation))?.Scope;
    }

    internal Task<BooruAccountStatus> StatusAsync(CancellationToken token) => Accounts.GetStatusAsync(Scope, Descriptor, token);

    internal async Task<BooruAccountChange> SaveAsync(IReadOnlyDictionary<string, string> values, CancellationToken token)
    {
        BooruAccountChange change = await Accounts.SaveAsync(Scope, Descriptor, values, token).ConfigureAwait(false);
        if (RedactSavedRowsAsync is { } redact) await redact().ConfigureAwait(false);
        return change;
    }

    internal Task<BooruAccountChange> GrantAsync(BooruAccountGrant grant, CancellationToken token) =>
        Accounts.GrantAsync(Scope, Descriptor, grant, token);

    internal Task<BooruAccountTestResult> TestAsync(CancellationToken token) => Services.TestAccountAsync(Source, token);

    internal async Task<BooruAccountChange> RevokeAsync()
    {
        BooruAccountChange change = await Accounts.RevokeAsync(Scope).ConfigureAwait(false);
        if (RedactSavedRowsAsync is { } redact) await redact().ConfigureAwait(false);
        return change;
    }
}
