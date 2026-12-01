using MeowChan.PluginSdk;

namespace MeowChan.PluginHost.Http;

/// <summary>Short-lived, bounded guest metadata cache. Access is serialized by the provider send gate.</summary>
internal sealed class DerpibooruHttpCache
{
    private const int MaximumEntries = 8;
    private const int MaximumEntryBytes = 512 * 1024;
    private readonly Dictionary<Uri, (HostHttpResponse Response, DateTimeOffset Expires)> _entries = [];

    internal HostHttpResponse? Read(Uri url, DateTimeOffset now)
    {
        if (!_entries.TryGetValue(url, out var entry)) return null;
        if (entry.Expires > now) return Copy(entry.Response);
        _entries.Remove(url);
        return null;
    }

    internal void Remember(HostHttpResponse response, DateTimeOffset expires, DateTimeOffset now)
    {
        if (expires <= now || response.Body.Length is 0 or > MaximumEntryBytes) return;
        if (_entries.Count == MaximumEntries) _entries.Remove(_entries.Keys.First());
        _entries[response.FinalUri] = (Copy(response), expires);
    }

    private static HostHttpResponse Copy(HostHttpResponse response) => response with
    {
        Body = (byte[])response.Body.Clone(),
        Headers = new Dictionary<string, string>(response.Headers, StringComparer.OrdinalIgnoreCase)
    };

    // Missing freshness information requires a fresh request. The local cap can only shorten server freshness.
    // These are private, in-process caches. A response varying by anything beyond the fixed Accept headers
    // is ineligible for reuse.
    internal static DateTimeOffset FreshUntil(HttpResponseMessage response, DateTimeOffset now)
    {
        var control = response.Headers.CacheControl;
        if (control is { NoCache: true } or { NoStore: true } || response.Headers.Contains("Set-Cookie")
            || response.Headers.Vary.Any(name => !name.Equals("Accept", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase))) return default;

        DateTimeOffset issued = response.Headers.Date ?? now;
        TimeSpan apparentAge = now > issued ? now - issued : TimeSpan.Zero;
        TimeSpan age = response.Headers.Age is { } reported && reported > apparentAge ? reported : apparentAge;
        TimeSpan freshness = control?.MaxAge ?? (response.Content.Headers.Expires is { } expires
            ? expires - issued : TimeSpan.Zero);
        if (freshness <= age) return default;
        TimeSpan remaining = freshness - age;
        TimeSpan cap = TimeSpan.FromMinutes(10);
        return BooruHostHttp.AddSaturating(now, remaining < cap ? remaining : cap);
    }
}
