using MeowChan.Booru;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Sources.Booru;

internal enum BooruAccountTestState { Failed, Verified, Reachable, Rejected, Throttled, Unavailable }
internal enum BooruAccountProof { Reachability, DanbooruProfile, DerpibooruFilters }
internal readonly record struct BooruAccountTestResult(BooruAccountTestState State, DateTimeOffset? RetryAt = null);

// Held only by the host. The response is reduced to a status before leaving the transport.
internal sealed record BooruAccountProbe(HostHttpRequest Request, BooruAccountProof Proof)
{
    internal BooruAccountTestState State { get; set; }

    internal static BooruAccountProbe? Create(SourceDescription source, BooruAccountScope scope)
    {
        var search = new BooruSearchRequest(source.SourceId, "meowchan_account_test", 1, 1);
        bool derpibooru = scope.PluginId == DerpibooruRules.PluginId && BooruEndpointPolicy.IsDerpibooru(source)
            && scope.Origin == "https://" + DerpibooruRules.Host;
        BooruAccountProof proof = scope.IsLegacyDanbooru ? BooruAccountProof.DanbooruProfile
            : derpibooru ? BooruAccountProof.DerpibooruFilters : BooruAccountProof.Reachability;
        Uri? url = scope.IsLegacyDanbooru ? new Uri(scope.Origin + "/profile.json")
            : derpibooru ? new Uri(scope.Origin + DerpibooruRules.AccountEndpoint + "?page=1&per_page=1")
            : BooruEndpointPolicy.CreateCanonicalUri(source, search);
        return url is null || !scope.MatchesOrigin(url) ? null : new(
            new HostHttpRequest(source.SourceId, HostHttpMethod.Get, url,
                new Dictionary<string, string> { ["Accept"] = "application/json" }),
            proof);
    }
}
