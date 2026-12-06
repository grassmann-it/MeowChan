using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Http;
using MeowChan.Persistence;
using MeowChan.Rules;
using MeowChan.Storage;

namespace MeowChan.Archive;

public sealed record ArchiveHtmlExportOptions(bool IncludeMedia = true)
{
    // Older manifests may omit the media choice. New exports still default to including media.
    [JsonConstructor]
    private ArchiveHtmlExportOptions() : this(false) { }

    /// <summary>Language of generated document text (en, de, es, fr or ru, including regional tags).
    /// Unsupported or missing languages use English. Does not translate captured source content.</summary>
    public string Language { get; init; } = "en";
}
public enum ArchiveExportOmissionReason { MediaNotIncluded, ExcludedByRule, Unavailable, DifferentVersion, VerificationFailed, NoMediaIdentity }
public sealed record ArchiveExportOmission(string? PostId, string? MediaId, ArchiveExportOmissionReason Reason);
public enum ArchiveHtmlExportPhase { ReadingMedia, WritingPosts }
public sealed record ArchiveHtmlExportProgress(ArchiveHtmlExportPhase Phase, int PostsWritten, int FilesCopied);
public sealed record ArchiveHtmlExportResult(string Directory, string IndexPath, int PostCount, int FileCount,
    IReadOnlyList<ArchiveExportOmission> Omissions)
{
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public ArchiveExportMetadata? Metadata { get; init; }
    public string? BackupDirectory { get; init; }
}
internal sealed record ArchiveExportManifestProof(ProfileDirectoryIdentity Directory, string Generation);
internal sealed record ArchiveExportSnapshot(ArchivedThreadView View, IReadOnlyList<CandidateDecision> Decisions,
    IReadOnlyDictionary<string, ArchiveExportManifestProof> ExclusiveManifests);

/// <summary>Exports a consistent local catalog read to a new independent offline thread folder.
/// Never fetches, repairs media, reevaluates rules, or overwrites an existing export.</summary>
public static class ArchiveHtmlExporter
{
    public static async Task<ArchiveHtmlExportResult> ExportAsync(ArchiveReader reader, ResourceId thread,
        string destinationDirectory, ArchiveHtmlExportOptions? options = null,
        IProgress<ArchiveHtmlExportProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));
        string? parent = Path.GetDirectoryName(destination);
        if (parent == null || !Directory.Exists(parent)) throw new DirectoryNotFoundException("The export parent directory must exist.");
        using ArchiveExportTargetLease targetLease = ArchiveExportTargetLease.Acquire(destination);
        ArchiveExportReplacement.Recover(destination);
        if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("The export destination already exists; choose a new folder.");
        ArchiveExportSnapshot snapshot = await reader.ReadExportAsync(thread, cancellationToken, options?.IncludeMedia != false).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("The thread is not in the local archive.");
        return await Task.Run(() => WriteAsync(snapshot, destination, options ?? new ArchiveHtmlExportOptions(), progress, cancellationToken, null),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Explicitly replaces a previously inspected export. Expected identity must match at commit.
    /// Omitting options retains the existing export's media and language choices.</summary>
    public static async Task<ArchiveHtmlExportResult> UpdateAsync(ArchiveReader reader, ResourceId thread,
        string destinationDirectory, Guid expectedExportId, int expectedGeneration,
        ArchiveHtmlExportOptions? options = null, bool confirmPreserveBackup = false,
        IProgress<ArchiveHtmlExportProgress>? progress = null, CancellationToken cancellationToken = default,
        string? expectedObservedFingerprint = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (expectedExportId == Guid.Empty || expectedGeneration < 1) throw new ArgumentException("An expected export identity is required.");
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));
        using ArchiveExportTargetLease targetLease = ArchiveExportTargetLease.Acquire(destination);
        ArchiveExportReplacement.Recover(destination);
        ArchiveExportInspection existing = await ArchiveExportMetadataFile.InspectAsync(destination, thread, cancellationToken).ConfigureAwait(false);
        if (existing.Metadata.ExportId != expectedExportId || existing.Metadata.Generation != expectedGeneration)
            throw new IOException("The selected export changed; inspect it again before updating.");
        if (expectedObservedFingerprint != null && existing.ObservedFingerprint != expectedObservedFingerprint)
            throw new IOException("The selected export contents changed; inspect them again before updating.");
        options ??= existing.Metadata.Options;
        ArchiveExportSnapshot snapshot = await reader.ReadExportAsync(thread, cancellationToken, options.IncludeMedia).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("The thread is not in the local archive.");
        string profile = Path.GetDirectoryName(reader.DatabasePath)!;
        if (IsSameOrAncestor(destination, profile) || IsSameOrAncestor(profile, destination) || snapshot.View.MediaDirectories.Where(media =>
            !Path.GetFullPath(media).Equals(Path.GetFullPath(profile), OperatingSystem.IsWindows() ?
                StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).Any(media =>
            IsSameOrAncestor(destination, media) || IsSameOrAncestor(media, destination)))
            throw new InvalidDataException("An export cannot replace its profile or source media directory.");
        return await WriteAsync(snapshot, destination, options, progress, cancellationToken,
            new ArchiveExportUpdate(existing, confirmPreserveBackup)).ConfigureAwait(false);
    }

    internal static bool IsSameOrAncestor(string possibleAncestor, string protectedPath)
    {
        string first = Path.TrimEndingDirectorySeparator(Path.GetFullPath(possibleAncestor));
        string second = Path.TrimEndingDirectorySeparator(Path.GetFullPath(protectedPath));
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return first.Equals(second, comparison) || second.StartsWith(first + Path.DirectorySeparatorChar, comparison);
    }

    public static Task<ArchiveExportInspection> InspectAsync(string destinationDirectory, ResourceId thread,
        CancellationToken cancellationToken = default) => ArchiveExportMetadataFile.InspectAsync(destinationDirectory, thread, cancellationToken);

    private static async Task<ArchiveHtmlExportResult> WriteAsync(ArchiveExportSnapshot snapshot, string destination,
        ArchiveHtmlExportOptions options, IProgress<ArchiveHtmlExportProgress>? progress, CancellationToken token,
        ArchiveExportUpdate? update)
    {
        string stage = Path.Combine(Path.GetDirectoryName(destination)!, ".meowchan-export-" + Guid.NewGuid().ToString("N"));
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(stage);
        try
        {
            ArchiveHtmlExportResult rendered = await RenderAsync(snapshot, stage, "index.html", "", "media/",
                new HashSet<string>(StringComparer.Ordinal), null, options, progress, token).ConfigureAwait(false);
            ArchivedThreadView view = snapshot.View;
            List<string> warnings = rendered.Warnings.ToList();
            await File.WriteAllTextAsync(Path.Combine(stage, "style.css"), Css, new UTF8Encoding(false), token).ConfigureAwait(false);
            await HtmlExportChrome.WriteCatsAsync(stage, token).ConfigureAwait(false);
            ArchiveExportMetadata metadata = await ArchiveExportMetadataFile.CreateAsync(stage, view, options,
                update?.Existing.Metadata.ExportId ?? Guid.NewGuid(),
                (update?.Existing.Metadata.Generation ?? 0) + 1, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string? backup = null;
            string? publicationWarning = null;
            if (update == null)
                Directory.Move(stage, destination);
            else
            {
                ArchiveExportPublication publication = await ArchiveExportReplacement.PublishAsync(stage, destination, update, metadata, token).ConfigureAwait(false);
                backup = publication.BackupDirectory;
                publicationWarning = publication.Warning;
            }
            if (publicationWarning != null) warnings.Add(publicationWarning);
            return new ArchiveHtmlExportResult(destination, Path.Combine(destination, "index.html"), rendered.PostCount, rendered.FileCount,
                rendered.Omissions) { Warnings = Array.AsReadOnly(warnings.Distinct().ToArray()),
                    Metadata = metadata, BackupDirectory = backup };
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
    }
    internal static async Task<ArchiveHtmlExportResult> RenderAsync(ArchiveExportSnapshot snapshot, string stage,
        string pagePath, string rootPrefix, string mediaPrefix, HashSet<string> copied,
        Func<ArchiveQuote, string?>? quoteResolver, ArchiveHtmlExportOptions options,
        IProgress<ArchiveHtmlExportProgress>? progress, CancellationToken token)
    {
        ArchivedThreadView view = snapshot.View;
        HtmlExportLocalization text = new(options.Language);
        Dictionary<(string, string), CandidateDecision> decisions = snapshot.Decisions.ToDictionary(
            decision => (decision.Metadata.Key.MediaId, decision.Metadata.Key.Variant));
        List<(MediaAssetSnapshot Manifest, MediaAssetReference Asset)> assets = new();
        var assetOwners = new Dictionary<MediaAssetSnapshot, ILookup<string, MediaAttachmentBinding>>();
        var exclusive = new Dictionary<MediaAssetSnapshot, ProfileDirectoryIdentity>();
        List<string> warnings = new();
        if (options.IncludeMedia)
        {
            progress?.Report(new ArchiveHtmlExportProgress(ArchiveHtmlExportPhase.ReadingMedia, 0, 0));
            foreach (string directory in view.MediaDirectories)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    (MediaAssetSnapshot manifest, ProfileDirectoryIdentity? identity) = await OpenManifestAsync(directory).ConfigureAwait(false);
                    if (manifest.Warning != null) warnings.Add(manifest.Warning);
                    if (manifest.Status == MediaManifestStatus.Missing) warnings.Add("A saved media manifest is unavailable.");
                    if (manifest.Count == 0) continue;
                    assetOwners.Add(manifest, manifest.AttachmentBindings.Values.ToLookup(binding => binding.AssetId, StringComparer.Ordinal));
                    if (identity != null) exclusive.Add(manifest, identity);
                    for (int offset = 0; offset < manifest.Count; offset += 500)
                        assets.AddRange(manifest.GetPage(offset, 500).Select(asset => (manifest, asset)));
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
                { warnings.Add("A saved media directory could not be read."); }
            }
        }
        var assetsByKey = assets.ToLookup(pair => (pair.Asset.MediaIdentifier, pair.Asset.Variant));
        List<ArchiveExportOmission> omissions = new();
        var verified = new HashSet<(MediaAssetSnapshot Manifest, string AssetId)>();
        HashSet<string> capturedIds = view.Posts.Select(post => post.PostId).ToHashSet(StringComparer.Ordinal);
        int files = 0;
        int posts = 0;
        int shown = 0;
        string exportedAt = DateTimeOffset.UtcNow.ToString("u", CultureInfo.InvariantCulture);
        Directory.CreateDirectory(Path.Combine(stage, "media"));
        await using FileStream output = new(Path.Combine(stage, pagePath), FileMode.CreateNew, FileAccess.Write, FileShare.None,
            81920, FileOptions.Asynchronous);
        await using StreamWriter html = new(output, new UTF8Encoding(false));
        await html.WriteLineAsync("<!doctype html><html lang=\"" + text.Language + "\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta http-equiv=\"Content-Security-Policy\" content=\"" + ContentSecurityPolicy + "\"><title>" + Encode(view.Summary.Title) + "</title><link rel=\"stylesheet\" href=\"" + Encode(rootPrefix + "style.css") + "\"></head><body>" + HtmlExportChrome.ThemeInputs(text) + HtmlExportChrome.AboutInput(text) + "<div class=\"page\"><header class=\"top\"><div class=\"bar\"><div class=\"heading\"><h1>" + Encode(view.Summary.Title) + "</h1><p class=\"source\">" + Encode(view.Summary.Id.Source + " /" + view.Summary.Id.Board + "/ " + view.Summary.Id.Thread) + "</p></div><div class=\"controls\">" + HtmlExportChrome.ThemeSwitch(text) + HtmlExportChrome.AboutButton(text) + "</div></div><p class=\"meta\">"
            + text.Html(HtmlExportText.LastCapture, view.Summary.LastCapturedAt?.ToString("u", CultureInfo.InvariantCulture) ?? text.Get(HtmlExportText.NoPosts))
            + "</p><p class=\"meta\">" + text.Html(HtmlExportText.Retention) + " "
            + text.Html(quoteResolver == null ? HtmlExportText.ExternalThreads : HtmlExportText.UncapturedReferences) + "</p></header><main>");
        if (quoteResolver != null) await html.WriteLineAsync("<nav><a href=\"../index.html\">" + text.Html(HtmlExportText.CollectionStart) + "</a></nav>");
        // Like the reader: the opening post is the thread number on 4chan/8kun, else the first captured post.
        string? openingPost = view.Summary.Id.Thread is { } threadNumber && view.FindPostIndex(threadNumber) >= 0 ? threadNumber
            : view.Summary.Id.Source is "4chan" or "8kun" || view.PostCount == 0 ? null : view.Posts[0].PostId;
        foreach (CapturedPost post in view.Posts)
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<ArchiveQuote> quotes = ArchiveQuoteParser.Parse(view.Summary.Id, view.Summary.Url, post);
            // Same-thread references to posts that were never captured are struck through in the text, like in the reader.
            HashSet<string> dead = quotes.Where(quote => quote.Target is { } target && target.Thread == view.Summary.Id && !capturedIds.Contains(target.PostId))
                .Select(quote => quote.Label).ToHashSet(StringComparer.Ordinal);
            (string bodyText, IReadOnlyList<ArchiveTextMark> bodyMarks) = ArchiveText.PlainTextWithMarks(post.Html);
            // One header line like the reader card: Subject · Name · Date · No. (the number is the post's own anchor).
            await html.WriteLineAsync("<article id=\"" + PostAnchor(post.PostId) + "\"" + (post.PostId == openingPost ? " class=\"op\"" : "") + "><h2 class=\"post-head\">"
                + Part("subject", post.Subject) + Part("author", post.Author) + Part("date", post.PostedAt?.ToString("u", CultureInfo.InvariantCulture))
                + "<a class=\"no\" href=\"#" + PostAnchor(post.PostId) + "\">" + text.Html(HtmlExportText.PostNumber, post.PostId) + "</a>"
                + (post.IsDeleted ? " <span class=\"removed\">" + text.Html(HtmlExportText.Removed) + "</span>" : "") + "</h2>");
            // File line and thumbnail first, floated beside the text as on the imageboards; several files form a row above it.
            IReadOnlyList<CapturedAttachment> attachments = post.Attachments ?? Array.Empty<CapturedAttachment>();
            if (attachments.Count != 0)
            {
                await html.WriteLineAsync(attachments.Count == 1 ? "<div class=\"files\">" : "<div class=\"files multi\">");
                foreach (CapturedAttachment attachment in attachments)
                    await AttachmentAsync(post.PostId, attachment).ConfigureAwait(false);
                await html.WriteLineAsync("</div>");
            }
            await html.WriteLineAsync("<div class=\"body\">" + BodyHtml(bodyText, bodyMarks, dead, "(" + text.Get(HtmlExportText.PostNotCaptured) + ")") + "</div>");
            foreach (ArchiveQuote quote in quotes)
            {
                string? quotePath = quoteResolver == null
                    ? quote.Target?.Thread == view.Summary.Id && capturedIds.Contains(quote.Target.PostId) ? "#" + PostAnchor(quote.Target.PostId) : null
                    : quoteResolver(quote);
                if (quotePath != null) await html.WriteLineAsync("<a class=\"quote\" href=\"" + Encode(quotePath) + "\">" + Encode(quote.Label) + "</a>");
                else await html.WriteLineAsync("<span class=\"omission\">" + Encode(quote.Label) + " — "
                    + text.Html(quote.IsExternal ? HtmlExportText.ExternalReference : quote.Target?.Thread == view.Summary.Id ? HtmlExportText.PostNotCaptured : quote.Target != null ? HtmlExportText.OtherThread : HtmlExportText.UnresolvedReference) + "</span>");
            }
            await html.WriteLineAsync("</article>");
            posts++;
            if (posts == 1 || posts % 25 == 0 || posts == view.PostCount)
                progress?.Report(new ArchiveHtmlExportProgress(ArchiveHtmlExportPhase.WritingPosts, posts, files));
        }
        // Old/media-only threads remain useful as a local gallery, without inventing posts.
        if (view.PostCount == 0)
        {
            await html.WriteLineAsync("<article id=\"saved-media\"><h2>" + text.Html(HtmlExportText.SavedMedia) + "</h2><p>" + text.Html(HtmlExportText.GalleryDescription) + "</p>");
            if (!options.IncludeMedia) await html.WriteLineAsync("<p class=\"omission\">" + text.Html(HtmlExportText.GalleryOmitted) + "</p>");
            await html.WriteLineAsync("<div class=\"files multi\">");
            bool skippedUnrelatedMedia = false;
            foreach (var (manifest, asset) in assets)
            {
                token.ThrowIfCancellationRequested();
                if (!asset.IsCurrent || asset.Variant != "original") continue;
                IEnumerable<MediaAttachmentBinding> bindings = assetOwners[manifest][asset.AssetId];
                MediaAttachmentBinding? selectedBinding = bindings.Where(binding => binding.Reference.Resource == view.Summary.Id)
                    .OrderBy(binding => string.IsNullOrWhiteSpace(binding.Provider.OriginalFileName))
                    .ThenBy(binding => binding.Reference.RevisionKey, StringComparer.Ordinal).FirstOrDefault();
                if (selectedBinding == null && (bindings.Any() || !exclusive.ContainsKey(manifest)))
                {
                    skippedUnrelatedMedia = true;
                    continue;
                }
                // A later commit from another thread can replace the display name on a shared asset.
                string? originalFileName = selectedBinding == null ? asset.OriginalFileName : selectedBinding.Provider.OriginalFileName;
                await AttachmentAsync(null, new CapturedAttachment(0, asset.MediaIdentifier, asset.Variant,
                    OriginalFileName: string.IsNullOrWhiteSpace(originalFileName) ? null : originalFileName), (manifest, asset)).ConfigureAwait(false);
            }
            if (skippedUnrelatedMedia) warnings.Add("Media with no verifiable link to this thread were left out.");
            await html.WriteLineAsync("</div></article>");
        }
        await html.WriteLineAsync("</main><footer><h2>" + text.Html(HtmlExportText.ExportResult) + "</h2><p>" + text.Html(HtmlExportText.ResultCounts, posts, files, omissions.Count) + "</p>");
        await WriteOmissionsAsync(html, text, omissions.Select(item => (item.Reason, "", (string?)null, item.PostId)), token).ConfigureAwait(false);
        foreach (string warning in warnings.Distinct()) await html.WriteLineAsync("<p class=\"omission\">" + text.WarningHtml(warning) + "</p>");
        await html.WriteLineAsync("<p>" + text.Html(HtmlExportText.VerifiedOffline) + "</p></footer>");
        // About: only what the exporter already knows, every value encoded like post content.
        DateTimeOffset[] postedAt = view.Posts.Where(post => post.PostedAt != null).Select(post => post.PostedAt!.Value).ToArray();
        await html.WriteLineAsync(HtmlExportChrome.About(text, rootPrefix, new (HtmlExportText, string?)[]
        {
            (HtmlExportText.AboutSource, view.Summary.Id.Source + " /" + view.Summary.Id.Board + "/"),
            (HtmlExportText.AboutThreadNumber, view.Summary.Id.Thread),
            (HtmlExportText.AboutThreadTitle, view.Summary.Title),
            (HtmlExportText.AboutPosts, posts.ToString(CultureInfo.InvariantCulture)),
            (HtmlExportText.AboutMedia, shown.ToString(CultureInfo.InvariantCulture)),
            (HtmlExportText.AboutFirstPost, postedAt.Length == 0 ? null : postedAt.Min().ToString("u", CultureInfo.InvariantCulture)),
            (HtmlExportText.AboutLastPost, postedAt.Length == 0 ? null : postedAt.Max().ToString("u", CultureInfo.InvariantCulture)),
            (HtmlExportText.AboutLastCapture, view.Summary.LastCapturedAt?.ToString("u", CultureInfo.InvariantCulture)),
            (HtmlExportText.AboutExported, exportedAt),
        }));
        await html.WriteLineAsync("</div></body></html>");
        await html.FlushAsync(token).ConfigureAwait(false);
        await html.DisposeAsync().ConfigureAwait(false);
        await output.DisposeAsync().ConfigureAwait(false);

        return new ArchiveHtmlExportResult(stage, Path.Combine(stage, pagePath), posts, files,
            Array.AsReadOnly(omissions.ToArray())) { Warnings = warnings.Distinct().ToArray() };

        async Task<(MediaAssetSnapshot Manifest, ProfileDirectoryIdentity? Exclusive)> OpenManifestAsync(string directory)
        {
            if (snapshot.ExclusiveManifests.TryGetValue(directory, out ArchiveExportManifestProof? proof))
            {
                string path = Path.GetFullPath(directory);
                if (VirtualMediaManifests.TryOpen(path, token, out Task<MediaAssetSnapshot> virtualManifest))
                    return ((await virtualManifest.ConfigureAwait(false)).ForProfile(snapshot.View.ProfileDirectory), null);
                try
                {
                    using var root = proof.Directory.OpenMatchingDirectory(path);
                    MediaAssetSnapshot physical = await MediaAssetReader.OpenInDirectoryAsync(path, root, token).ConfigureAwait(false);
                    // A matching directory key alone cannot authorize later manifest contents.
                    return (physical.ForProfile(snapshot.View.ProfileDirectory), physical.Generation == proof.Generation ? proof.Directory : null);
                }
                catch (Exception error) when (ArchiveReader.IsExportDirectoryProofFailure(error))
                { /* Losing the optional proof does not disqualify an explicit attachment binding. */ }
            }
            return (await MediaAssetReader.OpenAsync(directory, snapshot.View.ProfileDirectory, token, presentation: false).ConfigureAwait(false), null);
        }

        async Task AttachmentAsync(string? postId, CapturedAttachment attachment,
            (MediaAssetSnapshot Manifest, MediaAssetReference Asset)? mediaOnly = null)
        {
            ArchiveExportOmissionReason? reason = null;
            (MediaAssetSnapshot Manifest, MediaAssetReference Asset)? chosen = null;
            MediaAttachmentBinding? provenance = null;
            if (!options.IncludeMedia) reason = ArchiveExportOmissionReason.MediaNotIncluded;
            else if (attachment.MediaId == null) reason = ArchiveExportOmissionReason.NoMediaIdentity;
            else
            {
                var mediaKey = (attachment.MediaId, attachment.Variant);
                if (decisions.TryGetValue(mediaKey, out CandidateDecision? decision)
                    && decision.Selection.Outcome == MediaSelectionOutcome.Excluded) reason = ArchiveExportOmissionReason.ExcludedByRule;
                else if (postId == null) chosen = mediaOnly;
                else if (attachment.AttachmentRevisionKey == null)
                    chosen = ResolveLegacy(assetsByKey[mediaKey], postId, attachment);
                else if (MediaAttachmentResolver.Resolve(assetOwners.Keys, view.Summary.Id, postId, attachment) is { } resolved)
                {
                    chosen = (resolved.Snapshot, resolved.Asset);
                    provenance = resolved.Binding;
                }
                if (chosen == null && reason == null) reason = assetsByKey.Contains(mediaKey)
                    ? ArchiveExportOmissionReason.DifferentVersion : ArchiveExportOmissionReason.Unavailable;
            }
            string? relative = null;
            if (chosen is (MediaAssetSnapshot manifest, MediaAssetReference asset))
            {
                string extension = SafeExtension(asset.Path);
                string name = asset.Sha256.ToLowerInvariant() + extension;
                if (!verified.Contains((manifest, asset.AssetId)))
                {
                    Stream? source = null;
                    try
                    {
                        source = await (exclusive.TryGetValue(manifest, out ProfileDirectoryIdentity? identity)
                            ? manifest.OpenVerifiedReadInDirectoryAsync(asset.AssetId, identity, token)
                            : manifest.OpenVerifiedReadAsync(asset.AssetId, token)).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
                    { reason = ArchiveExportOmissionReason.Unavailable; }
                    catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
                    { /* The attachment is reported as unverified below. */ }
                    if (source == null) reason ??= ArchiveExportOmissionReason.VerificationFailed;
                    else
                    {
                        string copyPath = Path.Combine(stage, "media", name + ".pending-" + Guid.NewGuid().ToString("N"));
                        bool matches;
                        await using (source)
                        await using (FileStream target = new(copyPath, FileMode.CreateNew, FileAccess.ReadWrite,
                            FileShare.None, 81920, FileOptions.Asynchronous))
                        {
                            await CopyExportFileAsync(source, target, token).ConfigureAwait(false);
                            target.Position = 0;
                            byte[] digest = await ArchiveExportMetadataFile.HashFileAsync(target, token).ConfigureAwait(false);
                            matches = target.Length == asset.Length && Convert.ToHexString(digest).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase);
                        }
                        if (!matches)
                        {
                            File.Delete(copyPath);
                            reason = ArchiveExportOmissionReason.VerificationFailed;
                        }
                        else
                        {
                            relative = mediaPrefix + name;
                            verified.Add((manifest, asset.AssetId));
                            if (copied.Add(name))
                            {
                                File.Move(copyPath, Path.Combine(stage, "media", name));
                                files++;
                            }
                            else File.Delete(copyPath);
                        }
                    }
                }
                else relative = mediaPrefix + name;
            }
            string label = Encode(attachment.OriginalFileName ?? attachment.MediaId ?? text.Get(HtmlExportText.DeletedAttachment));
            if (reason != null)
            {
                omissions.Add(new ArchiveExportOmission(postId, attachment.MediaId, reason.Value));
                await html.WriteLineAsync("<p class=\"omission\">" + label + " — " + text.Html(text.Omission(reason.Value)) + "</p>");
            }
            else if (relative != null)
            {
                // File line (name and saved size) above the thumbnail, like the reader; the thumbnail opens the full file.
                string extension = Path.GetExtension(relative);
                bool image = extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp";
                bool video = extension is ".webm" or ".mp4";
                shown++;
                string size = chosen is { } sized ? " <span class=\"size\">" + text.Html(HtmlExportText.SavedFile, sized.Asset.Length) + "</span>" : "";
                await html.WriteLineAsync("<figure class=\"" + (video ? "file video" : "file") + "\"><figcaption>"
                    + (image ? "<span class=\"name\">" + label + "</span>" : "<a class=\"name\" href=\"" + relative + "\" download>" + label + "</a>") + size + "</figcaption>");
                if (image)
                    await html.WriteLineAsync("<a class=\"thumb\" href=\"" + relative + "\"><img loading=\"lazy\" src=\"" + relative + "\" alt=\"" + label + "\"></a>");
                else if (video)
                    await html.WriteLineAsync("<video controls preload=\"metadata\" src=\"" + relative + "\"></video>");
                if (chosen != null && provenance != null)
                {
                    if (provenance.Acceptance.Kind == MediaAcceptanceKind.PassiveImport)
                        await html.WriteLineAsync("<p class=\"meta\">" + text.Html(HtmlExportText.Imported) + "</p>");
                    if (provenance.Acceptance.Kind == MediaAcceptanceKind.ExplicitProviderMismatch)
                        await html.WriteLineAsync("<p class=\"meta\">" + text.Html(HtmlExportText.Mismatch) + "</p>");
                    string unspecified = text.Get(HtmlExportText.Unspecified);
                    await html.WriteLineAsync("<details><summary>" + text.Html(HtmlExportText.SourceInfo) + "</summary><p>"
                        + text.Html(HtmlExportText.Size, provenance.Provider.ExpectedSize?.ToString(CultureInfo.InvariantCulture) ?? unspecified)
                        + "<br>MD5: " + Encode(provenance.Provider.ExpectedMd5 ?? unspecified)
                        + "<br>SHA-1: " + Encode(provenance.Provider.ExpectedSha1 ?? unspecified)
                        + (provenance.Provider.ProviderSizeHint is { } hint ? "<br>"
                            + text.Html(HtmlExportText.SizeHint, hint.RawValue, hint.UnitLabel, hint.Precision.ToString()) : "")
                        + "<br>" + text.Html(HtmlExportText.SavedSha1, provenance.Actual.Sha1 ?? unspecified)
                        + "<br>SHA-256: " + Encode(provenance.Provider.ExpectedSha256 ?? unspecified) + "</p></details>");
                }
                await html.WriteLineAsync("</figure>");
            }
        }

        (MediaAssetSnapshot Manifest, MediaAssetReference Asset)? ResolveLegacy(
            IEnumerable<(MediaAssetSnapshot Manifest, MediaAssetReference Asset)> candidates, string postId, CapturedAttachment attachment)
        {
            (MediaAssetSnapshot Manifest, MediaAssetReference Asset)? match = null;
            foreach (var (manifest, asset) in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (!MediaAttachmentResolver.LegacyMatches(attachment, asset)) continue;
                // A captured SHA-256 identifies the bytes even if only another thread bound the asset.
                if (attachment.ExpectedSha256 == null && !BelongsToSelection(manifest, asset, postId, attachment)) continue;
                if (match is { } previous && (previous.Asset.AssetId != asset.AssetId
                    || previous.Asset.Length != asset.Length || previous.Asset.Sha256 != asset.Sha256)) return null;
                match ??= (manifest, asset);
            }
            return match;
        }

        bool BelongsToSelection(MediaAssetSnapshot manifest, MediaAssetReference asset,
            string postId, CapturedAttachment attachment)
        {
            IEnumerable<MediaAttachmentBinding> bindings = assetOwners[manifest][asset.AssetId];
            bool boundHere = false;
            foreach (MediaAttachmentBinding binding in bindings)
            {
                if (binding.Reference.Resource != view.Summary.Id) continue;
                boundHere = true;
                if (binding.Reference.PostId == postId && binding.Reference.Position == attachment.Position
                    && (attachment.Url == null || attachment.Url == binding.Provider.Url)) return true;
            }
            bool unbound = !bindings.Any();
            if (unbound && exclusive.ContainsKey(manifest)) return true;
            // A legacy post slot can identify the bytes in a shared directory by a matching digest or source URL.
            return (unbound || boundHere) && (attachment.ExpectedMd5 != null
                || attachment.ExpectedSha1 != null
                || attachment.Url != null && attachment.Url == asset.SourceUrl);
        }
    }

    internal static async Task WriteOmissionsAsync(StreamWriter html, HtmlExportLocalization text,
        IEnumerable<(ArchiveExportOmissionReason Reason, string Page, string? ThreadLabel, string? PostId)> omissions,
        CancellationToken token)
    {
        var groups = omissions.GroupBy(item => item.Reason).OrderBy(group => group.Key).ToArray();
        if (groups.Length == 0) return;
        await html.WriteLineAsync("<details class=\"attachment-omissions\"><summary>" + text.Html(HtmlExportText.AttachmentOmissions) + "</summary><ul>");
        foreach (var group in groups)
        {
            token.ThrowIfCancellationRequested();
            await html.WriteLineAsync("<li>" + text.Html(text.Omission(group.Key)) + " (" + group.Count().ToString(CultureInfo.InvariantCulture) + ")");
            await html.WriteLineAsync("<ul>");
            foreach (var target in group.Distinct())
            {
                token.ThrowIfCancellationRequested();
                string label = target.PostId is { } post ? text.Html(HtmlExportText.PostNumber, post) : text.Html(HtmlExportText.SavedMedia);
                if (target.ThreadLabel is { } thread) label = Encode(thread) + " · " + label;
                string href = target.Page + (target.PostId is { } id ? "#" + PostAnchor(id) : "#saved-media");
                await html.WriteLineAsync("<li><a href=\"" + Encode(href) + "\">" + label + "</a></li>");
            }
            await html.WriteLineAsync("</ul></li>");
        }
        await html.WriteLineAsync("</ul></details>");
    }
    // One encoded header part followed by a space, or nothing when the post has no such field.
    private static string Part(string name, string? value) => string.IsNullOrWhiteSpace(value) ? ""
        : "<span class=\"" + name + "\">" + Encode(value) + "</span> ";
    internal const string ContentSecurityPolicy = "default-src 'none'; style-src 'self'; img-src 'self'; media-src 'self'; base-uri 'none'; form-action 'none'";
    internal static string Encode(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);
    // The body is the plain text in styled spans (greentext, spoilers, code, external links, struck-through dead
    // references); every character stays encoded text and the spans cover it exactly once.
    internal static string BodyHtml(string plain, IReadOnlyList<ArchiveTextMark>? marks = null,
        IReadOnlySet<string>? deadReferences = null, string? deadNote = null)
    {
        StringBuilder body = new(plain.Length + 32);
        foreach (ArchiveTextRun run in ArchiveBodyRuns.Split(plain, marks))
        {
            string slice = plain.Substring(run.Start, run.Length);
            if (run.Style == ArchiveTextStyle.None) { AppendReferences(body, slice, deadReferences, deadNote); continue; }
            // The line break stays outside the spans.
            string core = slice.TrimEnd('\n');
            string breaks = slice[core.Length..];
            List<string> classes = new();
            if ((run.Style & ArchiveTextStyle.Spoiler) != 0) classes.Add("spoiler\" tabindex=\"0");
            if ((run.Style & ArchiveTextStyle.Code) != 0) classes.Add("code");
            if ((run.Style & ArchiveTextStyle.Link) != 0) classes.Add("link");
            if ((run.Style & ArchiveTextStyle.Greentext) != 0) classes.Add("greentext");
            foreach (string name in classes) body.Append("<span class=\"").Append(name).Append("\">");
            AppendReferences(body, core, deadReferences, deadNote);
            for (int index = 0; index < classes.Count; index++) body.Append("</span>");
            body.Append(breaks);
        }
        return body.ToString();
    }

    private static void AppendReferences(StringBuilder body, string text, IReadOnlySet<string>? dead, string? note)
    {
        int written = 0;
        if (dead is { Count: > 0 })
            for (int index = 0; index + 1 < text.Length; index++)
            {
                if (text[index] != '>' || text[index + 1] != '>' || index > 0 && text[index - 1] == '>') continue;
                string? label = dead.Where(candidate => text.AsSpan(index).StartsWith(candidate, StringComparison.Ordinal)
                    && !(index + candidate.Length < text.Length && char.IsLetterOrDigit(text[index + candidate.Length])))
                    .OrderByDescending(candidate => candidate.Length).FirstOrDefault();
                if (label == null) continue;
                body.Append(Encode(text[written..index])).Append("<s class=\"dead\">").Append(Encode(label)).Append("</s>");
                if (!string.IsNullOrEmpty(note)) body.Append(" <span class=\"note\">").Append(Encode(note)).Append("</span>");
                written = index + label.Length;
                index = written - 1;
            }
        body.Append(Encode(text[written..]));
    }
    private static async Task CopyExportFileAsync(Stream source, FileStream target, CancellationToken token)
    {
        const int bufferSize = 64 * 1024;
        SourceCounters? counters = source is FileStream ? TransferMeter.For(TransferMeter.LocalKey) : null;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = await source.ReadAsync(buffer.AsMemory(0, bufferSize), token).ConfigureAwait(false);
                if (read == 0) break;
                if (counters != null) Interlocked.Add(ref counters.DiskRead, read);
                await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    internal static string PostAnchor(string id) => "p-" + Convert.ToHexString(Encoding.UTF8.GetBytes(id)).ToLowerInvariant();
    private static string SafeExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    { ".png" => ".png", ".jpg" => ".jpg", ".jpeg" => ".jpeg", ".gif" => ".gif", ".webp" => ".webp", ".bmp" => ".bmp", ".webm" => ".webm", ".mp4" => ".mp4", _ => ".bin" };
    // Calm offline version of the reader cards (design language D3, reader study 2026-11-13). Every colour is a fixed copy
    // of a Desktop/WorkspaceStyles.axaml token (named in the comment); there is no build-time coupling. Local fonts only:
    // Noto Sans (the reader's body font) and Inter (the UI font) are used when installed, never downloaded, so the sheet
    // has no url(), @import or @font-face. Reply posts are boxes that fit their content up to a maximum width; the opening
    // post sits directly on the page. Dark is the default, the light palette follows a light system scheme; print is light.
    // The manual theme switch (HtmlExportChrome) needs no script: the radio inputs precede .page, so "#theme-dark:checked~.page"
    // re-declares the palette. The palette therefore lives on .page, not :root; each palette is written twice (system and manual).
    internal const string Css = """
        /* MeowChan HTML export. Colours: Desktop/WorkspaceStyles.axaml (Dark and Light theme dictionaries). */
        :root{color-scheme:dark light}
        html{background:#121416}
        .page,#theme-dark:checked~.page{color-scheme:dark;
        --bg:#121416;/* Workspace.Background */--panel:#1b1e22;/* Workspace.Panel */--raised:#24282d;/* Workspace.Raised */
        --border:#2d3239;/* Workspace.Border */--card:#20242a;/* Workspace.Card */--edge:#5a636e;/* Workspace.CardEdge */
        --text:#eef1f4;/* Workspace.Text */--muted:#a4adb8;/* Workspace.Muted */--accent:#6aa7ff;/* Workspace.Accent */
        --accent-surface:#25344a;/* Workspace.AccentSurface */--hover:#30363e;/* Workspace.Hover */
        --greentext:#9ccb6a;/* Workspace.ReaderGreentext */--code:#171a1e;/* Workspace.ReaderCodeSurface */
        --spoiler:#333a42;/* Workspace.ReaderSpoiler */--warning:#e8be72;/* Workspace.Warning */
        --scrim:rgba(0,0,0,.4);/* Workspace.Scrim #66000000 */--shadow:0 4px 16px rgba(0,0,0,.4);/* Workspace.Shadow.Overlay */
        --ui:Inter,ui-sans-serif,system-ui,-apple-system,"Segoe UI",Roboto,"Helvetica Neue",Arial,sans-serif;
        --read:"Noto Sans",ui-sans-serif,system-ui,-apple-system,"Segoe UI",Roboto,"Helvetica Neue",Arial,sans-serif;
        --mono:ui-monospace,"SF Mono",Menlo,Consolas,"Liberation Mono",monospace}
        @media (prefers-color-scheme:light){html{background:#e3dfd8}.page{color-scheme:light;
        --bg:#e3dfd8;/* Workspace.Background */--panel:#efece6;/* Workspace.Panel */--raised:#dbd5cb;/* Workspace.Raised */
        --border:#948a7d;/* Workspace.Border */--card:#faf7f1;/* Workspace.Card */--edge:#726858;/* Workspace.CardEdge */
        --text:#1a1a1a;/* Workspace.Text */--muted:#575148;/* Workspace.Muted */--accent:#803b06;/* Workspace.Accent */
        --accent-surface:#e7d4be;/* Workspace.AccentSurface */--hover:#d2cabe;/* Workspace.Hover */
        --greentext:#386217;/* Workspace.ReaderGreentext */--code:#ece7dd;/* Workspace.ReaderCodeSurface */
        --spoiler:#d3cdc2;/* Workspace.ReaderSpoiler */--warning:#795100;/* Workspace.Warning */
        --scrim:rgba(0,0,0,.2);/* Workspace.Scrim #33000000 */--shadow:0 4px 16px rgba(0,0,0,.15)/* Workspace.Shadow.Overlay */}}
        #theme-light:checked~.page{color-scheme:light;
        --bg:#e3dfd8;/* Workspace.Background */--panel:#efece6;/* Workspace.Panel */--raised:#dbd5cb;/* Workspace.Raised */
        --border:#948a7d;/* Workspace.Border */--card:#faf7f1;/* Workspace.Card */--edge:#726858;/* Workspace.CardEdge */
        --text:#1a1a1a;/* Workspace.Text */--muted:#575148;/* Workspace.Muted */--accent:#803b06;/* Workspace.Accent */
        --accent-surface:#e7d4be;/* Workspace.AccentSurface */--hover:#d2cabe;/* Workspace.Hover */
        --greentext:#386217;/* Workspace.ReaderGreentext */--code:#ece7dd;/* Workspace.ReaderCodeSurface */
        --spoiler:#d3cdc2;/* Workspace.ReaderSpoiler */--warning:#795100;/* Workspace.Warning */
        --scrim:rgba(0,0,0,.2);/* Workspace.Scrim #33000000 */--shadow:0 4px 16px rgba(0,0,0,.15)/* Workspace.Shadow.Overlay */}
        body{margin:0}
        .page{min-height:100vh;box-sizing:border-box;background:var(--bg);color:var(--text);font:15px/1.5 var(--ui);-webkit-text-size-adjust:100%;text-size-adjust:100%}
        .page>*{max-width:72rem;margin-left:auto;margin-right:auto}
        .page{padding:24px 16px 48px}
        h1,h2{overflow-wrap:anywhere;line-height:1.3}
        a{color:var(--accent);overflow-wrap:anywhere}
        :focus-visible{outline:2px solid var(--accent);outline-offset:2px}
        .meta{color:var(--muted);font-size:.8125rem}
        .toggle{position:fixed;top:0;left:0;width:1px;height:1px;margin:0;opacity:0;pointer-events:none}
        .controls{display:flex;flex-wrap:wrap;align-items:center;gap:8px}
        .switch{display:inline-flex;align-items:center;gap:8px;font-size:.8125rem}
        .switch-name{color:var(--muted)}
        .segments{display:inline-flex;background:var(--raised);border:1px solid var(--edge);border-radius:5px;overflow:hidden}
        .segments label{padding:3px 10px;line-height:1.5;color:var(--text);cursor:pointer;user-select:none;-webkit-user-select:none}
        .segments label+label{border-left:1px solid var(--edge)}
        .segments label:hover{background:var(--hover)}
        #theme-system:checked~.page label[for=theme-system],#theme-light:checked~.page label[for=theme-light],#theme-dark:checked~.page label[for=theme-dark]{background:var(--accent-surface);box-shadow:inset 0 -2px 0 var(--accent);font-weight:600}
        #theme-system:focus-visible~.page label[for=theme-system],#theme-light:focus-visible~.page label[for=theme-light],#theme-dark:focus-visible~.page label[for=theme-dark]{outline:2px solid var(--accent);outline-offset:-2px}
        .button{display:inline-block;padding:3px 12px;font-size:.8125rem;line-height:1.5;color:var(--text);background:var(--raised);border:1px solid var(--edge);border-radius:5px;cursor:pointer;user-select:none;-webkit-user-select:none}
        .button:hover{background:var(--hover)}
        #about-open:focus-visible:not(:checked)~.page .about-button,#about-open:focus-visible:checked~.page .about-close{outline:2px solid var(--accent);outline-offset:2px}
        .about-layer{display:none;position:fixed;top:0;right:0;bottom:0;left:0;z-index:10;align-items:center;justify-content:center;padding:16px;box-sizing:border-box}
        #about-open:checked~.page .about-layer{display:flex}
        .scrim{position:absolute;top:0;right:0;bottom:0;left:0;background:var(--scrim);cursor:pointer}
        .about{position:relative;box-sizing:border-box;width:100%;max-width:28rem;max-height:100%;overflow:auto;background:var(--panel);border:1px solid var(--edge);border-radius:8px;box-shadow:var(--shadow);padding:20px}
        .about h2{font-size:1rem;font-weight:600;margin:0 0 12px}
        .about dl{display:grid;grid-template-columns:auto minmax(0,1fr);gap:4px 12px;margin:0;font-size:.875rem}
        .about dt{color:var(--muted)}
        .about dd{margin:0;overflow-wrap:anywhere}
        .about .made{margin:16px 0 0;font-size:.875rem}
        .cats{display:block;width:240px;max-width:100%;height:auto;margin:16px auto 8px}
        .about .credit{margin:8px 0 0;font-size:.75rem;color:var(--muted)}
        .about-actions{margin:16px 0 0;text-align:right}
        header.top,footer{background:var(--panel);border:1px solid var(--border);border-radius:8px;padding:16px 20px}
        header.top{margin-bottom:24px}
        header.top p{margin:4px 0 0}
        .bar{display:flex;flex-wrap:wrap;align-items:flex-start;justify-content:space-between;gap:12px 24px}
        .heading{min-width:0;flex:1 1 20rem}
        h1{font-size:1.25rem;font-weight:600;margin:0}
        .source{color:var(--muted);font-weight:600}
        main{display:flex;flex-direction:column;align-items:flex-start;gap:8px}
        main>nav{margin-bottom:8px;font-size:.875rem}
        article{box-sizing:border-box;max-width:min(100%,52rem);min-width:0;display:flow-root;background:var(--card);border:1px solid var(--edge);border-radius:5px;padding:10px 12px 12px}
        article.op{align-self:stretch;max-width:100%;background:transparent;border-color:transparent;margin-bottom:8px}
        article>h2{font-size:1rem;font-weight:600;margin:0 0 6px}
        article>p{margin:4px 0 0}
        .posts{font-size:.875rem;line-height:1.7}
        h2.post-head{display:flex;flex-wrap:wrap;align-items:baseline;gap:2px 8px;font-size:.8125rem;font-weight:400;color:var(--muted)}
        .post-head .subject{font-size:.9375rem;font-weight:600;color:var(--text)}
        .post-head .no{color:var(--muted);text-decoration:none}
        .post-head .no:hover{color:var(--accent);text-decoration:underline}
        .removed{color:var(--warning)}
        .body{font:1rem/1.45 var(--read);white-space:pre-wrap;overflow-wrap:anywhere;display:flow-root}
        .greentext{color:var(--greentext)}
        .link{color:var(--accent);text-decoration:underline}
        .code{font-family:var(--mono);font-size:.9em;background:var(--code);border-radius:3px;padding:0 .2em}
        .dead{color:var(--muted)}
        .note{color:var(--muted);font-style:italic}
        .spoiler{background:var(--spoiler);color:var(--spoiler);border-radius:3px;cursor:pointer}
        .spoiler *{color:inherit}
        .spoiler:hover,.spoiler:focus{color:var(--text)}
        .quote,.omission{display:block;margin:6px 0 0;font-size:.875rem}
        article>.quote{display:flow-root;width:fit-content}
        .quote{text-decoration:none}
        .quote:hover{text-decoration:underline}
        .omission{color:var(--warning)}
        .files{float:left;max-width:100%;margin:2px 16px 8px 0}
        .files.multi{float:none;display:flex;flex-wrap:wrap;gap:8px 16px;margin-right:0}
        .file{margin:0;max-width:260px}
        .file.video{max-width:480px}
        .file figcaption{font-size:.8125rem;color:var(--muted);overflow-wrap:anywhere;margin-bottom:4px}
        .file .name{color:var(--text)}
        .file a.name{color:var(--accent)}
        .thumb{display:inline-block;max-width:100%}
        .file img{display:block;max-width:100%;max-height:250px;width:auto;height:auto;border-radius:5px}
        .file video{display:block;max-width:100%;max-height:360px;border-radius:5px}
        .file .meta{margin:4px 0 0}
        .file details{font-size:.8125rem;color:var(--muted);margin-top:4px}
        footer{margin-top:24px;font-size:.875rem;color:var(--muted)}
        footer h2{font-size:.9375rem;font-weight:600;color:var(--text);margin:0 0 4px}
        footer p{margin:4px 0 0}
        .attachment-omissions{margin:8px 0;overflow-wrap:anywhere}
        .attachment-omissions summary{cursor:pointer;color:var(--accent)}
        @media (max-width:560px){.page{padding:12px 12px 32px}header.top,footer{padding:12px 14px}.files{float:none;margin-right:0}article{max-width:100%}}
        @media print{
        /* Print is always the light palette on white paper, whatever the screen theme. */
        :root{color-scheme:light}
        .page,#theme-light:checked~.page,#theme-dark:checked~.page{color-scheme:light;--bg:#fff;--panel:#fff;--card:#fff;--edge:#a89f92;--border:#a89f92;--text:#000;--muted:#575148;--accent:#803b06;
        --greentext:#386217;--code:#ece7dd;--spoiler:#ece7dd;--warning:#795100;padding:0;min-height:0;font-size:11pt}
        html{background:#fff}
        .page>*{max-width:none}
        .controls,.about-layer,#about-open:checked~.page .about-layer{display:none}
        article{break-inside:avoid-page}
        .post-head,.file{break-inside:avoid}
        .spoiler{color:inherit}
        a{text-decoration:none}}
        """;
}
