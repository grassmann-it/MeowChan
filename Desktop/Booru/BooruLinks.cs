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
    internal const string MoebooruPostPath = BooruPostInput.MoebooruPostPath;
    internal const string SafebooruPostPath = BooruPostInput.DapiPostPath;

    // Build browser routes only for sources with a known post path and a bound host.
    internal static bool TryCanonical(BooruPostView? post, out string url) =>
        TryCanonical(post?.Identity ?? default, out url);

    internal static bool TryCanonical(BooruPostKey post, out string url)
    {
        url = post.InstanceId == BooruPostKey.DefaultInstance
            ? BooruPostInput.CanonicalUrl(post.SourceId, post.PostId) ?? string.Empty : string.Empty;
        return url.Length > 0;
    }

    internal static string? Host(string sourceId, string instanceId = BooruPostKey.DefaultInstance) =>
        instanceId == BooruPostKey.DefaultInstance ? BooruPostInput.Host(sourceId) : null;

    internal static bool TryCanonical(string? postId, out string url) =>
        TryCanonical(BooruPostKey.FromLegacy(DanbooruPostReference.ProviderId, postId ?? string.Empty), out url);
}

internal static class BooruSearchLinks
{
    private const string DerpibooruSearchPrefix = DerpibooruRules.Origin + "search?q=";
    private const string DerpibooruPageParameter = "&page=";

    internal static bool CanOpen(BooruSearchView search) =>
        BooruPostLinks.Host(search.ProviderId, search.InstanceId) is not null && search.Page > 0 && BrowserQuery(search) is not null;

    private static string? BrowserQuery(BooruSearchView search) =>
        search.ExecutedQuery is not { Length: > 0 } query ? null : search.ProviderId switch
        {
            AIBooruSource.Id when search.AIBooruGeneralOnly => AIBooruSource.RestrictToGeneral(query),
            DerpibooruRules.SourceId => DerpibooruRules.ToWireQuery(query),
            _ when SzurubooruSource.Host(search.ProviderId) is not null => null,
            _ => query
        };

    internal static string? ForSearch(BooruSearchView search)
    {
        if (search.Page <= 0 || BooruPostLinks.Host(search.ProviderId, search.InstanceId) is not { } host
            || BrowserQuery(search) is not { } query) return null;
        string tags = Uri.EscapeDataString(query);
        string page = search.Page.ToString(CultureInfo.InvariantCulture);
        return search.ProviderId switch
        {
            "safebooruorg" => $"https://{host}/index.php?page=post&s=list&tags={tags}",
            "gelbooru" => $"https://{host}/index.php?page=post&s=list&tags={tags}&pid={(search.Page - 1).ToString(CultureInfo.InvariantCulture)}",
            "konachan" or "yandere" => $"https://{host}/post?tags={tags}&page={page}",
            DerpibooruRules.SourceId => DerpibooruSearchLink(tags, page),
            _ => $"https://{host}/posts?tags={tags}&page={page}"
        };
    }

    // System.Uri can reject a query that mixes escaped Unicode with escaped delimiters.
    // Recover it only if the provider accepts the query and the generator reproduces the original text.
    internal static bool IsGeneratedDerpibooruSearch(string url)
    {
        if (!url.StartsWith(DerpibooruSearchPrefix, StringComparison.Ordinal)) return false;
        int pageParameter = url.IndexOf(DerpibooruPageParameter, DerpibooruSearchPrefix.Length, StringComparison.Ordinal);
        int escapedLength = pageParameter - DerpibooruSearchPrefix.Length;
        if (escapedLength is <= 0 or > 3 * DerpibooruRules.MaximumWireQueryLength) return false;

        int pageStart = pageParameter + DerpibooruPageParameter.Length;
        int pageEnd = url.IndexOf('&', pageStart);
        if (pageEnd < 0 || !int.TryParse(url.AsSpan(pageStart, pageEnd - pageStart), NumberStyles.None,
            CultureInfo.InvariantCulture, out int page) || page <= 0) return false;

        string wireQuery = Uri.UnescapeDataString(url.Substring(DerpibooruSearchPrefix.Length, escapedLength));
        return DerpibooruRules.FromWireQuery(wireQuery) is { Length: > 0 } canonical
            && DerpibooruRules.ToWireQuery(canonical) is { } generated
            && DerpibooruSearchLink(Uri.EscapeDataString(generated), page.ToString(CultureInfo.InvariantCulture)) == url;
    }

    private static string DerpibooruSearchLink(string escapedQuery, string page) =>
        $"{DerpibooruSearchPrefix}{escapedQuery}{DerpibooruPageParameter}{page}&sf=id&sd=desc";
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
