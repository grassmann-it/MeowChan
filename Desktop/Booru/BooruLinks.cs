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
    // Only the built-in public instances have canonical browser routes.
    internal static bool TryCanonical(BooruPostView? post, out string url)
    {
        url = post is { } && Host(post.SourceId, post.Identity.InstanceId) is { } host
            && DanbooruPostReference.IsValidPostId(post.PostId) ? $"https://{host}/posts/{post.PostId}" : string.Empty;
        return url.Length > 0;
    }

    internal static string? Host(string sourceId, string instanceId = BooruPostKey.DefaultInstance) =>
        instanceId != BooruPostKey.DefaultInstance ? null : sourceId switch
        {
            DanbooruPostReference.ProviderId => DanbooruPostReference.MetadataHost,
            "e621" => "e621.net",
            "e926" => "e926.net",
            _ => null
        };

    internal static bool TryCanonical(string? postId, out string url)
    {
        url = string.Empty;
        if (!DanbooruPostReference.TryCreateFromId(postId, out DanbooruPostReference? reference, out _) || reference is null)
            return false;
        url = reference.CanonicalUrl.AbsoluteUri;
        return true;
    }
}

internal static class BooruSearchLinks
{
    internal static bool CanOpen(BooruSearchView search) =>
        BooruPostLinks.Host(search.ProviderId, search.InstanceId) is not null && search.ExecutedQuery is { Length: > 0 } && search.Page > 0;

    internal static string? ForSearch(BooruSearchView search) => CanOpen(search)
        ? $"https://{BooruPostLinks.Host(search.ProviderId, search.InstanceId)}/posts?tags={Uri.EscapeDataString(search.ExecutedQuery!)}&page={search.Page.ToString(CultureInfo.InvariantCulture)}"
        : null;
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
