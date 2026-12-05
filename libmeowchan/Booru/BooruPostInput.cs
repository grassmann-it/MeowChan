using System;

namespace MeowChan.Booru;

/// <summary>Reads the post field for a single source, without making a provider request.</summary>
internal static class BooruPostInput
{
    internal const string MoebooruPostPath = "/post/show/";
    internal const string DapiPostPath = "/index.php";
    internal const string DapiPostQuery = "?page=post&s=view&id=";

    internal static string? Host(string sourceId) => sourceId switch
    {
        DanbooruPostReference.ProviderId => DanbooruPostReference.MetadataHost,
        AIBooruSource.Id => AIBooruSource.MetadataHost,
        "e621" => "e621.net",
        "e926" => "e926.net",
        "safebooruorg" => "safebooru.org",
        "gelbooru" => "gelbooru.com",
        "konachan" => "konachan.com",
        "yandere" => "yande.re",
        DerpibooruRules.SourceId => DerpibooruRules.Host,
        _ => SzurubooruSource.Host(sourceId)
    };

    internal static string? CanonicalUrl(string sourceId, string postId) =>
        Host(sourceId) is { } host && DanbooruPostReference.IsValidPostId(postId)
            ? $"https://{host}" + (sourceId switch
            {
                "safebooruorg" or "gelbooru" => DapiPostPath + DapiPostQuery + postId,
                "konachan" or "yandere" => MoebooruPostPath + postId,
                DerpibooruRules.SourceId => DerpibooruRules.ImagePath + postId,
                _ when SzurubooruSource.Host(sourceId) is not null => SzurubooruSource.PostPath + postId,
                _ => "/posts/" + postId
            })
            : null;

    internal static string? ReadId(string sourceId, string text)
    {
        if (sourceId == DanbooruPostReference.ProviderId)
            return DanbooruPostReference.TryParseUserInput(text, out var reference, out _) ? reference!.PostId : null;

        string id = text.Trim();
        if (Host(sourceId) is { } host && Uri.TryCreate(id, UriKind.Absolute, out Uri? uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && (uri.IdnHost == host || sourceId == "konachan" && uri.IdnHost == "konachan.net")
            && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0)
        {
            if (sourceId == DerpibooruRules.SourceId && ReadDerpibooruPath(uri.AbsolutePath.TrimEnd('/')) is { } imageId)
                id = imageId;
            else if (SzurubooruSource.Host(sourceId) is not null)
                return uri.Query.Length == 0 ? SzurubooruSource.ReadPostPath(uri.AbsolutePath) : null;
            else if ((sourceId is "safebooruorg" or "gelbooru") && uri.AbsolutePath == DapiPostPath
                && ReadDapiPostId(uri.Query) is { } dapiId)
                id = dapiId;
            else if (uri.Query.Length == 0 && sourceId != DerpibooruRules.SourceId)
            {
                const string prefix = "/posts/";
                if ((sourceId is "konachan" or "yandere") && uri.AbsolutePath.StartsWith(MoebooruPostPath, StringComparison.Ordinal))
                {
                    id = uri.AbsolutePath[MoebooruPostPath.Length..].TrimEnd('/');
                    int slash = id.IndexOf('/');
                    if (slash >= 0) id = id[..slash];
                }
                else if (uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
                {
                    id = uri.AbsolutePath[prefix.Length..];
                    if (id.EndsWith('/')) id = id[..^1];
                    if (id.EndsWith(".json", StringComparison.Ordinal)) id = id[..^5];
                }
            }
        }
        if (id.StartsWith('#')) id = id[1..];
        return DanbooruPostReference.IsValidPostId(id) ? id : null;
    }

    private static string? ReadDapiPostId(string query)
    {
        if (query.Length <= 1 || query[0] != '?') return null;
        string? page = null, s = null, id = null;
        foreach (string part in query[1..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string key = part[..eq];
            string value = part[(eq + 1)..];
            if (key == "page") page = value;
            else if (key == "s") s = value;
            else if (key == "id") id = value;
        }
        return page == "post" && s == "view" && id is not null ? id : null;
    }

    internal static string? ReadDerpibooruPath(string path)
    {
        if (path.Length <= 1 || path[0] != '/') return null;
        string id = path.StartsWith(DerpibooruRules.ImagePath, StringComparison.Ordinal) ? path[DerpibooruRules.ImagePath.Length..]
            : path.StartsWith(DerpibooruRules.PostEndpoint, StringComparison.Ordinal) ? path[DerpibooruRules.PostEndpoint.Length..]
            : path[1..];
        return DerpibooruRules.ValidId(id) ? id : null;
    }
}
