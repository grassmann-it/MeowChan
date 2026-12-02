using System;
using System.Linq;

namespace MeowChan.Booru;

internal static class SzurubooruSource
{
    private const string Prefix = "szurubooru.";
    internal const string PostPath = "/post/";

    // The local template binds one SourceId to one exact origin. The host can reconstruct
    // a canonical link from that identity without using a URL supplied in the API response.
    internal static string? Host(string sourceId)
    {
        if (sourceId is null || sourceId.Length > 128 || !sourceId.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        string host = sourceId[Prefix.Length..];
        return host.Contains('.') && !host.EndsWith('.')
            && host.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character is '.' or '-')
            && Uri.CheckHostName(host) == UriHostNameType.Dns ? host : null;
    }

    internal static string? ReadPostPath(string path)
    {
        if (path.StartsWith("/api" + PostPath, StringComparison.Ordinal)) path = path[4..];
        if (!path.StartsWith(PostPath, StringComparison.Ordinal)) return null;
        string id = path[PostPath.Length..];
        if (id.EndsWith('/')) id = id[..^1];
        return DanbooruPostReference.IsValidPostId(id) ? id : null;
    }
}
