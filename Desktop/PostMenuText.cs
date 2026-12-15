using System;
using System.Linq;
using MeowChan.Archive;

namespace MeowChan.Desktop;

/// <summary>What the reader's post menu copies. Local text only; the link exists only where the source's address scheme is known.</summary>
internal static class PostMenuText
{
    /// <summary>The post as it is quoted in the sources: <c>&gt;&gt;123</c>.</summary>
    internal static string Number(string postId) => ">>" + postId;

    /// <summary>The visible text of the post, preceded by its subject when it has one.</summary>
    internal static string Text(ArchivePostRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return string.IsNullOrWhiteSpace(row.Subject) ? row.Body : row.Subject.Trim() + Environment.NewLine + row.Body;
    }

    internal static bool HasKnownAnchor(ResourceId thread) => thread.Source is "4chan" or "8kun" or "endchan";

    internal static string? Link(Gallery.GalleryEntry entry) => entry.Post is { } post
        ? Link(entry.Key.Thread, entry.ThreadUrl, post.PostId) : null;

    /// <summary>Builds a post address for sources with a known anchor format.</summary>
    internal static string? Link(ResourceId thread, string? threadUrl, string postId)
    {
        if (string.IsNullOrEmpty(postId) || !postId.All(char.IsAsciiDigit)
            || !Uri.TryCreate(threadUrl, UriKind.Absolute, out Uri? url) || url.Scheme is not ("http" or "https")) return null;

        string? anchor = thread.Source switch
        {
            "4chan" when url.Host is "boards.4chan.org" or "boards.4channel.org" => "p" + postId,
            "8kun" when url.Host is "8kun.top" or "www.8kun.top" => postId,
            "endchan" when url.Host is "endchan.net" or "endchan.org" => postId,
            _ => null
        };
        return anchor == null ? null : new UriBuilder(url) { Query = string.Empty, Fragment = anchor }.Uri.AbsoluteUri;
    }
}
