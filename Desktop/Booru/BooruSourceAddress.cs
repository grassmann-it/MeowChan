using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Booru;
using MeowChan.PluginSdk;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// A parsed user-pasted URL targeting any known installed Booru workbench source (Danbooru, Safebooru, e621, e926,
/// AIBooru, Safebooru.org, Gelbooru, Konachan, yande.re, Derpibooru, and future sources via their declared metadata host).
/// Pure text/URI reading: never contacts the network or starts a worker.
/// </summary>
internal sealed record BooruSourceAddress(
    string SourceId,
    string SourceName,
    string? PluginId,
    DanbooruAddressKind Kind,
    string? PostId,
    string Tags,
    bool IsSafebooru,
    string CanonicalText)
{
    private const int MaximumTagTextLength = DanbooruTagQuery.MaximumInputUtf16CodeUnits;

    internal string PrefilledQuery(out bool addedSafeRating)
    {
        if (SourceId == DanbooruPostReference.ProviderId)
            return new DanbooruAddress(Kind, PostId, Tags, IsSafebooru).PrefilledQuery(out addedSafeRating);
        addedSafeRating = false;
        return string.Join(' ', Tags.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    internal static bool TryParse(string? text, IEnumerable<(SourceDescription Source, string? PluginId)> knownSources,
        out BooruSourceAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4 * MaximumTagTextLength) return false;
        string value = text.Trim();
        (SourceDescription Source, string? PluginId)[] sources = knownSources as (SourceDescription, string?)[] ?? knownSources.ToArray();

        if (DanbooruAddress.TryParse(value, out DanbooruAddress? danbooru) && danbooru is not null)
        {
            (SourceDescription Source, string? PluginId) match = sources.FirstOrDefault(item =>
                item.Source.SourceId == DanbooruPostReference.ProviderId);
            if (match.Source is null) return false;
            address = new BooruSourceAddress(match.Source.SourceId, match.Source.Name, match.PluginId,
                danbooru.Kind, danbooru.PostId, danbooru.Tags, danbooru.IsSafebooru, danbooru.CanonicalText);
            return true;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
            || !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort)
            return false;

        foreach ((SourceDescription source, string? pluginId) in sources)
        {
            if (source.SourceId == DanbooruPostReference.ProviderId) continue;
            if (!MatchesSourceHost(uri.IdnHost, source)) continue;

            string path = uri.AbsolutePath;
            if (path.Length > 1 && path.EndsWith('/')) path = path[..^1];
            string canonicalBase = $"https://{uri.Host}";

            // Post URL?
            if (TryParsePostId(uri, path, source.SourceId, out string postId))
            {
                string canonical = BooruPostLinks.TryCanonical(BooruPostKey.FromLegacy(source.SourceId, postId), out string built)
                    ? built : $"{canonicalBase}{path}";
                address = new BooruSourceAddress(source.SourceId, source.Name, pluginId,
                    DanbooruAddressKind.Post, postId, string.Empty, false, canonical);
                return true;
            }

            // Search or bare site URL?
            if (TryParseSearchOrSite(uri, path, source.SourceId, out DanbooruAddressKind kind, out string tags))
            {
                string canonical = source.SourceId switch
                {
                    "safebooruorg" or "gelbooru" => $"https://{uri.Host}/index.php?page=post&s=list",
                    "konachan" or "yandere" => $"https://{uri.Host}/post",
                    DerpibooruRules.SourceId => $"https://{uri.Host}/search",
                    _ => $"https://{uri.Host}/posts"
                };
                address = new BooruSourceAddress(source.SourceId, source.Name, pluginId,
                    kind, null, tags, false, canonical);
                return true;
            }
        }
        return false;
    }

    private static bool MatchesSourceHost(string host, SourceDescription source)
    {
        if (SzurubooruSource.Host(source.SourceId) is { } selected)
            return host == selected && source.BaseUri.IdnHost == selected;
        if (source.SourceId == AIBooruSource.Id)
            return string.Equals(host, AIBooruSource.MetadataHost, StringComparison.OrdinalIgnoreCase);
        if (string.Equals(host, source.BaseUri.IdnHost, StringComparison.OrdinalIgnoreCase)) return true;
        if (BooruPostLinks.Host(source.SourceId) is { } known && string.Equals(host, known, StringComparison.OrdinalIgnoreCase))
            return true;
        if (source.SourceId == "konachan" && string.Equals(host, "konachan.net", StringComparison.OrdinalIgnoreCase))
            return true;
        return source.HttpHosts.Any(h => h.Purpose.HasFlag(HttpHostPurpose.Metadata)
            && string.Equals(host, h.Host, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryParsePostId(Uri uri, string path, string sourceId, out string postId)
    {
        postId = string.Empty;
        if (SzurubooruSource.Host(sourceId) is not null)
        {
            postId = uri.Query.Length == 0 && uri.Fragment.Length == 0
                ? SzurubooruSource.ReadPostPath(uri.AbsolutePath) ?? string.Empty : string.Empty;
            return postId.Length != 0;
        }
        if (sourceId == DerpibooruRules.SourceId)
        {
            postId = BooruPostInput.ReadDerpibooruPath(path) ?? string.Empty;
            return postId.Length != 0;
        }
        if (sourceId is "safebooruorg" or "gelbooru")
        {
            if (path == BooruPostLinks.SafebooruPostPath
                && TryReadQueryParam(uri.Query, "page", out string page) && page == "post"
                && TryReadQueryParam(uri.Query, "s", out string s) && s == "view"
                && TryReadQueryParam(uri.Query, "id", out string id) && DanbooruPostReference.IsValidPostId(id))
            {
                postId = id;
                return true;
            }
            return false;
        }
        if (sourceId is "konachan" or "yandere")
        {
            if (path.StartsWith(BooruPostLinks.MoebooruPostPath, StringComparison.Ordinal))
            {
                string id = path[BooruPostLinks.MoebooruPostPath.Length..];
                int slash = id.IndexOf('/');
                if (slash >= 0) id = id[..slash];
                if (DanbooruPostReference.IsValidPostId(id)) { postId = id; return true; }
            }
            return false;
        }
        if (path.StartsWith("/posts/", StringComparison.Ordinal))
        {
            string id = path["/posts/".Length..];
            if (id.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) id = id[..^5];
            if (DanbooruPostReference.IsValidPostId(id)) { postId = id; return true; }
        }
        return false;
    }

    private static bool TryParseSearchOrSite(Uri uri, string path, string sourceId, out DanbooruAddressKind kind, out string tags)
    {
        kind = DanbooruAddressKind.Site;
        tags = string.Empty;
        if (SzurubooruSource.Host(sourceId) is not null) return false;
        if (sourceId == DerpibooruRules.SourceId)
        {
            if (path == "/") return true;
            if (path is not ("/search" or DerpibooruRules.SearchEndpoint)
                || !TryReadQueryParam(uri.Query, "q", out string query, DerpibooruRules.MaximumWireQueryLength)
                || DerpibooruRules.FromWireQuery(query) is not { } normalized) return false;
            tags = normalized;
            kind = tags.Length == 0 ? DanbooruAddressKind.Site : DanbooruAddressKind.Search;
            return true;
        }
        if (path == "/")
        {
            if (TryReadQueryParam(uri.Query, "tags", out string rootTags) && rootTags.Length > 0)
            {
                kind = DanbooruAddressKind.Search;
                tags = rootTags;
            }
            return true;
        }
        if (sourceId is "safebooruorg" or "gelbooru")
        {
            if (path == BooruPostLinks.SafebooruPostPath
                && TryReadQueryParam(uri.Query, "page", out string page) && page is "" or "post"
                && TryReadQueryParam(uri.Query, "s", out string s) && s is "" or "list")
            {
                if (!TryReadQueryParam(uri.Query, "tags", out tags)) return false;
                kind = tags.Length == 0 ? DanbooruAddressKind.Site : DanbooruAddressKind.Search;
                return true;
            }
            return false;
        }
        if (sourceId is "konachan" or "yandere")
        {
            if (path is "/post" or "/post/index")
            {
                if (!TryReadQueryParam(uri.Query, "tags", out tags)) return false;
                kind = tags.Length == 0 ? DanbooruAddressKind.Site : DanbooruAddressKind.Search;
                return true;
            }
            return false;
        }
        if (path == "/posts")
        {
            if (!TryReadQueryParam(uri.Query, "tags", out tags)) return false;
            kind = tags.Length == 0 ? DanbooruAddressKind.Site : DanbooruAddressKind.Search;
            return true;
        }
        return false;
    }

    private static bool TryReadQueryParam(string query, string key, out string value, int maximumValueLength = MaximumTagTextLength)
    {
        value = string.Empty;
        if (query.Length <= 1) return true;
        foreach (string part in query[1..].Split('&'))
        {
            int equals = part.IndexOf('=');
            string name = equals < 0 ? part : part[..equals];
            if (!name.Equals(key, StringComparison.Ordinal)) continue;
            string raw = equals < 0 ? string.Empty : part[(equals + 1)..];
            if (raw.Length > 3 * maximumValueLength) return false;
            try { value = Uri.UnescapeDataString(raw.Replace('+', ' ')).Trim(); }
            catch (UriFormatException) { return false; }
            if (value.Length > maximumValueLength || value.Any(char.IsControl)) return false;
            return true;
        }
        return true;
    }
}
