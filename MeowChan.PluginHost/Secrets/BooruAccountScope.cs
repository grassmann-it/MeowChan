using System.Security.Cryptography;
using System.Text;
using MeowChan.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Secrets;

/// <summary>Host-approved owner and destination of one account. Worker settings never supply this scope.</summary>
internal sealed record BooruAccountScope
{
    private readonly string? _endpointFingerprint;

    private BooruAccountScope(string pluginId, string executionRevision, string sourceId, string instanceId, string origin,
        string? endpointFingerprint)
    {
        PluginId = pluginId;
        ExecutionRevision = executionRevision;
        SourceId = sourceId;
        InstanceId = instanceId;
        Origin = origin;
        _endpointFingerprint = endpointFingerprint;
    }

    internal string PluginId { get; }
    internal string ExecutionRevision { get; }
    internal string SourceId { get; }
    internal string InstanceId { get; }
    internal string Origin { get; }

    internal static BooruAccountScope Create(string pluginId, string executionRevision,
        string sourceId, string instanceId, Uri canonicalOrigin, BooruSourceProfile? endpointPolicy = null)
    {
        string? origin = HttpsOrigin(canonicalOrigin);
        if (origin is null || canonicalOrigin.PathAndQuery != "/"
            || !BooruPostKey.IsToken(pluginId) || !BooruPostKey.IsToken(executionRevision)
            || !BooruPostKey.IsValidScope(sourceId, instanceId))
            throw new ArgumentException("The Booru account scope is invalid.");

        return new(pluginId, executionRevision, sourceId, instanceId, origin,
            endpointPolicy is null ? null : Convert.ToHexString(SHA256.HashData(SdkJson.Serialize(endpointPolicy))));
    }

    internal string Slot => ComputeSlot(PluginId, SourceId, InstanceId);

    internal static string LegacyDanbooruSlot { get; } =
        ComputeSlot("meowchan.official.danbooru", "danbooru", BooruPostKey.DefaultInstance);

    private static string ComputeSlot(string pluginId, string sourceId, string instanceId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', pluginId, sourceId, instanceId))));

    internal bool IsLegacyDanbooru => PluginId == "meowchan.official.danbooru"
        && SourceId == "danbooru" && InstanceId == BooruPostKey.DefaultInstance && Origin == "https://danbooru.donmai.us";

    internal bool MatchesOrigin(Uri uri) => HttpsOrigin(uri) == Origin;

    internal byte[] Fingerprint(BooruAccountDescriptor? descriptor = null)
    {
        string scope = string.Join('\0', PluginId, ExecutionRevision, SourceId, InstanceId, Origin);
        if (descriptor is not null)
            scope = string.Join('\0', scope, _endpointFingerprint,
                Convert.ToHexString(SHA256.HashData(SdkJson.Serialize(descriptor))));
        return SHA256.HashData(Encoding.UTF8.GetBytes(scope));
    }

    private static string? HttpsOrigin(Uri? uri) =>
        uri is { IsAbsoluteUri: true, IsDefaultPort: true } && uri.Scheme == Uri.UriSchemeHttps
        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.IdnHost.Length != 0
        ? Uri.UriSchemeHttps + "://" + uri.IdnHost : null;
}
