using System;
using System.Globalization;
using System.Threading.Tasks;
using MeowChan.Booru;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// Builds canonical post pages from validated post ids. A URL the provider sent with a
/// post (<see cref="BooruPostView.PostUrl"/>) cannot choose where the browser goes.
/// </summary>
internal static class BooruPostLinks
{
    internal const string MoebooruPostPath = "/post/show/";
    internal const string SafebooruPostPath = "/index.php";
    internal const string SafebooruPostQuery = "?page=post&s=view&id=";

    // Only the built-in public instances have canonical browser routes.
    internal static bool TryCanonical(BooruPostView? post, out string url) =>
        TryCanonical(post?.Identity ?? default, out url);

    internal static bool TryCanonical(BooruPostKey post, out string url)
    {
        url = Host(post.SourceId, post.InstanceId) is { } host
            && DanbooruPostReference.IsValidPostId(post.PostId) ? $"https://{host}" + (post.SourceId switch
            {
                "safebooruorg" => SafebooruPostPath + SafebooruPostQuery + post.PostId,
                "konachan" or "yandere" => MoebooruPostPath + post.PostId,
                DerpibooruRules.SourceId => DerpibooruRules.ImagePath + post.PostId,
                _ => "/posts/" + post.PostId
            }) : string.Empty;
        return url.Length > 0;
    }

    internal static string? Host(string sourceId, string instanceId = BooruPostKey.DefaultInstance) =>
        instanceId != BooruPostKey.DefaultInstance ? null : sourceId switch
        {
            DanbooruPostReference.ProviderId => DanbooruPostReference.MetadataHost,
            "e621" => "e621.net",
            "e926" => "e926.net",
            "safebooruorg" => "safebooru.org",
            "konachan" => "konachan.com",
            "yandere" => "yande.re",
            DerpibooruRules.SourceId => DerpibooruRules.Host,
            _ => null
        };

    internal static bool TryCanonical(string? postId, out string url) =>
        TryCanonical(BooruPostKey.FromLegacy(DanbooruPostReference.ProviderId, postId ?? string.Empty), out url);
}

internal static class BooruSearchLinks
{
    internal static bool CanOpen(BooruSearchView search) =>
        BooruPostLinks.Host(search.ProviderId, search.InstanceId) is not null && search.ExecutedQuery is { Length: > 0 } && search.Page > 0
        && (search.ProviderId != DerpibooruRules.SourceId || DerpibooruRules.ToWireQuery(search.ExecutedQuery) is not null);

    internal static string? ForSearch(BooruSearchView search)
    {
        if (!CanOpen(search)) return null;
        string host = BooruPostLinks.Host(search.ProviderId, search.InstanceId)!;
        string tags = Uri.EscapeDataString(search.ExecutedQuery!);
        string page = search.Page.ToString(CultureInfo.InvariantCulture);
        return search.ProviderId switch
        {
            "safebooruorg" => $"https://{host}/index.php?page=post&s=list&tags={tags}",
            "konachan" or "yandere" => $"https://{host}/post?tags={tags}&page={page}",
            DerpibooruRules.SourceId => $"https://{host}/search?q={Uri.EscapeDataString(DerpibooruRules.ToWireQuery(search.ExecutedQuery)!)}&page={page}&sf=id&sd=desc",
            _ => $"https://{host}/posts?tags={tags}&page={page}"
        };
    }
}

/// <summary>
/// What the window may do with a canonical Danbooru link. Injected through <see cref="BooruWorkbenchServices"/> so tests and
/// smokes never start a browser: <see cref="Open"/> hands the URL to the app's external launcher by default, and
/// <see cref="Copy"/> is null unless a test replaces it (the window then uses its own top-level clipboard).
/// Both run only on an explicit click.
/// </summary>
internal sealed class BooruLinkActions
{
    internal BooruLinkActions(Func<string, Task> open, Func<string, Task>? copy = null)
    {
        Open = open ?? throw new ArgumentNullException(nameof(open));
        Copy = copy;
    }

    internal Func<string, Task> Open { get; }
    internal Func<string, Task>? Copy { get; }

    /// <summary>The app's shared external launcher (default browser).</summary>
    internal static BooruLinkActions System { get; } = new(ExternalLauncher.OpenAsync);
}
