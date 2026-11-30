using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

internal sealed record BooruAccountManagement(SourceDescription Source, BooruAccountDescriptor Descriptor,
    BooruAccountScope Scope, BooruAccountBinding Accounts, BooruHostServices Services)
{
    internal Task<BooruAccountStatus> StatusAsync(CancellationToken token) => Accounts.GetStatusAsync(Scope, Descriptor, token);

    internal Task<BooruAccountChange> SaveAsync(IReadOnlyDictionary<string, string> values, CancellationToken token) =>
        Accounts.SaveAsync(Scope, Descriptor, values, token);

    internal Task<BooruAccountChange> GrantAsync(BooruAccountGrant grant, CancellationToken token) =>
        Accounts.GrantAsync(Scope, Descriptor, grant, token);

    internal Task<BooruAccountTestResult> TestAsync(CancellationToken token) => Services.TestAccountAsync(Source, token);

    internal Task<BooruAccountChange> RevokeAsync() => Accounts.RevokeAsync(Scope);
}
