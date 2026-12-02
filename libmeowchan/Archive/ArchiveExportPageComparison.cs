using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MeowChan.Archive;

internal static class ArchiveExportPageComparison
{
    private static readonly Regex PostArticle = new(
        @"^<article id=""(?<id>p-[0-9a-f]*)""(?: class=""op"")?><h2 class=""post-head"">",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MediaLink = new(
        @"<a class=""(?:thumb|name)"" href=""(?<prefix>\.\./)?(?<path>media/[0-9a-f]{64}\.[a-z0-9]+)""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // Both formats pool equal bytes under one path. Only the rendered page
    // records how many attachments link to that path in each post or gallery.
    internal static async Task<bool> RequiresBackupAsync(string previousRoot, IReadOnlyList<ArchiveExportFile> previousFiles,
        string nextRoot, IReadOnlyList<ArchiveExportFile> nextFiles,
        IEnumerable<(string Path, int? PreviousPosts, int? NextPosts)> pages, string rootPrefix, CancellationToken token)
    {
        var previousMedia = MediaPaths(previousFiles);
        if (previousMedia.Count == 0) return false;
        var nextMedia = MediaPaths(nextFiles);
        var previousInventory = previousFiles.ToDictionary(file => file.Path, StringComparer.Ordinal);
        var nextInventory = nextFiles.ToDictionary(file => file.Path, StringComparer.Ordinal);
        foreach (var (path, previousPosts, nextPosts) in pages)
        {
            var before = await ReadLinksAsync(previousRoot, previousInventory.GetValueOrDefault(path),
                previousPosts, previousMedia, rootPrefix, token).ConfigureAwait(false);
            if (before == null) return true;
            if (before.Count == 0) continue;
            var after = await ReadLinksAsync(nextRoot, nextInventory.GetValueOrDefault(path),
                nextPosts, nextMedia, rootPrefix, token).ConfigureAwait(false);
            if (after == null || before.Any(link => after.GetValueOrDefault(link.Key) < link.Value)) return true;
        }
        return false;
    }

    private static HashSet<string> MediaPaths(IReadOnlyList<ArchiveExportFile> files) =>
        files.Where(file => file.Path.StartsWith("media/", StringComparison.Ordinal))
            .Select(file => file.Path).ToHashSet(StringComparer.Ordinal);

    private static async Task<Dictionary<(string Article, string Media), int>?> ReadLinksAsync(string root,
        ArchiveExportFile? page, int? expectedPosts, HashSet<string> media, string rootPrefix, CancellationToken token)
    {
        if (page == null || expectedPosts is not >= 0) return null;
        try
        {
            string path = Path.Combine(root, page.Path.Replace('/', Path.DirectorySeparatorChar));
            ArchiveExportMetadataFile.RejectLinks(path);
            await using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
            if (input.Length != page.Length) return null;
            using SHA256 digest = SHA256.Create();
            // Hash the same bytes whose links are compared, against the inspected/staged receipt.
            using CryptoStream verified = new(input, digest, CryptoStreamMode.Read, leaveOpen: true);
            using StreamReader reader = new(verified, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
            var links = new Dictionary<(string Article, string Media), int>();
            HashSet<string> articles = new(StringComparer.Ordinal);
            string? article = null;
            bool inFigure = false, figureHasLink = false;
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("<article", StringComparison.Ordinal))
                {
                    if (article != null) return null;
                    if (expectedPosts == 0)
                    {
                        // The 1.1.3 renderer emitted the gallery without an anchor.
                        if (!line.StartsWith("<article><h2>", StringComparison.Ordinal) &&
                            !line.StartsWith("<article id=\"saved-media\"><h2>", StringComparison.Ordinal)) return null;
                        article = "saved-media";
                    }
                    else
                    {
                        Match start = PostArticle.Match(line);
                        if (!start.Success) return null;
                        article = start.Groups["id"].Value;
                    }
                    if (!articles.Add(article)) return null;
                }
                if (line.StartsWith("<figure", StringComparison.Ordinal))
                {
                    if (article == null || inFigure) return null;
                    inFigure = true;
                    figureHasLink = false;
                }
                foreach (Match match in MediaLink.Matches(line))
                {
                    string relative = match.Groups["path"].Value;
                    if (article == null || !inFigure || figureHasLink ||
                        match.Groups["prefix"].Value != rootPrefix || !media.Contains(relative)) return null;
                    var key = (article, relative);
                    links[key] = links.GetValueOrDefault(key) + 1;
                    figureHasLink = true;
                }
                if (line == "</figure>")
                {
                    if (!inFigure || !figureHasLink) return null;
                    inFigure = false;
                }
                if (line.EndsWith("</article>", StringComparison.Ordinal))
                {
                    if (article == null || inFigure) return null;
                    article = null;
                }
            }
            return article == null && articles.Count == Math.Max(1, expectedPosts.Value) && digest.Hash is { } hash &&
                Convert.ToHexString(hash).Equals(page.Sha256, StringComparison.OrdinalIgnoreCase) ? links : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }
}
