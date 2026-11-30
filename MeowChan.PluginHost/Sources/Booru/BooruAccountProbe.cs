using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Sources.Booru;

internal enum BooruAccountTestState { Failed, Verified, Reachable, Rejected, Throttled, Unavailable }
internal readonly record struct BooruAccountTestResult(BooruAccountTestState State, DateTimeOffset? RetryAt = null);

// Held only by the host. The response is reduced to a status before leaving the transport.
internal sealed record BooruAccountProbe(HostHttpRequest Request, bool VerifyDanbooru)
{
    internal BooruAccountTestState State { get; set; }

    internal static BooruAccountProbe? Create(SourceDescription source, BooruAccountScope scope)
    {
        var search = new BooruSearchRequest(source.SourceId, "meowchan_account_test", 1, 1);
        Uri? url = scope.IsLegacyDanbooru ? new Uri(scope.Origin + "/profile.json")
            : BooruEndpointPolicy.CreateCanonicalUri(source, search);
        return url is null || !scope.MatchesOrigin(url) ? null : new(
            new HostHttpRequest(source.SourceId, HostHttpMethod.Get, url,
                new Dictionary<string, string> { ["Accept"] = "application/json" }),
            scope.IsLegacyDanbooru);
    }
}
