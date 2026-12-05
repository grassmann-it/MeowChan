using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MeowChan.Storage;

namespace MeowChan.Archive;

internal static class ArchiveValidation
{
    internal static void ValidatePage(int offset, int limit)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (limit < 1 || limit > 500) throw new ArgumentOutOfRangeException(nameof(limit));
    }

    internal static void ValidateId(ResourceId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        ValidateIdentifier(id.Source, nameof(id.Source));
        ValidateIdentifier(id.Board, nameof(id.Board));
        ValidateIdentifier(id.Thread, nameof(id.Thread));
    }

    private static void ValidateIdentifier(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || value.Any(char.IsControl))
            throw new ArgumentException("An archive identity must be non-empty and contain no control characters.", name);
    }

    internal static void ValidateRegistration(ArchiveThreadRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ValidateId(registration.Id);
        ValidateUrl(registration.Url);
        ArgumentNullException.ThrowIfNull(registration.Title);
        ValidatePath(registration.MediaDirectory);
        if (!Enum.IsDefined(registration.SourceState)) throw new ArgumentOutOfRangeException(nameof(registration.SourceState));
    }

    internal static CapturedThreadSnapshot CopySnapshot(CapturedThreadSnapshot snapshot, bool stampObserved = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidateRegistration(new ArchiveThreadRegistration(snapshot.Id, snapshot.Url, snapshot.Title,
            snapshot.MediaDirectory, true, snapshot.SourceState));
        ArgumentNullException.ThrowIfNull(snapshot.Posts);
        HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
        List<CapturedPost> posts = new(snapshot.Posts.Count);
        foreach (CapturedPost post in snapshot.Posts)
        {
            ArgumentNullException.ThrowIfNull(post);
            ValidateIdentifier(post.PostId, nameof(post.PostId));
            if (!ids.Add(post.PostId)) throw new ArgumentException("A captured snapshot contains duplicate post identities.");
            if (post.Ordinal < 0 || (post.Fields & ~PostFieldPresence.All) != 0)
                throw new ArgumentException("A captured post contains invalid ordering or presence flags.");
            // Copy caller-owned collections before checking them. Only these checked elements are published.
            var attachments = post.Attachments?.ToArray();
            HashSet<int>? positions = attachments is { Length: > 1 } ? new() : null;
            bool stamp = stampObserved && post.Fields.HasFlag(PostFieldPresence.Attachments);
            for (int i = 0; attachments != null && i < attachments.Length; i++)
            {
                CapturedAttachment attachment = attachments[i];
                ArgumentNullException.ThrowIfNull(attachment);
                if (attachment.Position < 0 || positions?.Add(attachment.Position) == false)
                    throw new ArgumentException("Attachment positions must be nonnegative and unique per post.");
                if (attachment.MediaId == null)
                {
                    if (!attachment.IsDeleted) throw new ArgumentException("Only a deletion marker may omit its media identity.");
                }
                else ValidateIdentifier(attachment.MediaId, nameof(attachment.MediaId));
                ValidateIdentifier(attachment.Variant, nameof(attachment.Variant));
                if (attachment.Url != null) ValidateUrl(attachment.Url);
                if (attachment.PlannedPath != null) ValidatePath(attachment.PlannedPath);
                MediaIntegrityValidation.ValidateSha1(attachment.ExpectedSha1);
                MediaIntegrityValidation.ValidateSizeHint(attachment.ProviderSizeHint);
                if (attachment.ExpectedSize < 0) throw new ArgumentOutOfRangeException(nameof(attachment.ExpectedSize));
                if (attachment.Width is <= 0 || attachment.Height is <= 0)
                    throw new ArgumentOutOfRangeException(nameof(attachment), "Attachment dimensions must be positive when supplied.");
                if (attachment.ExpectedSha256 != null && (attachment.ExpectedSha256.Length != 64
                    || attachment.ExpectedSha256.Any(character => !Uri.IsHexDigit(character))))
                    throw new ArgumentException("ExpectedSha256 must contain a hexadecimal SHA256 checksum.");
                if (attachment.AttachmentRevisionKey != null || stamp && attachment.MediaId != null)
                {
                    if (attachment.MediaId == null)
                        throw new ArgumentException("A deletion marker without a media identity cannot have a revision.");
                    string key = MediaRevisionKeys.CreateAttachmentKey(snapshot.Id, post.PostId, attachment.Position,
                        new(attachment.MediaId, attachment.Variant, attachment.Url!, attachment.OriginalFileName,
                            attachment.ExpectedSize, attachment.ExpectedMd5, attachment.ExpectedSha256)
                            { ExpectedSha1 = attachment.ExpectedSha1, ProviderSizeHint = attachment.ProviderSizeHint });
                    if (attachment.AttachmentRevisionKey == null)
                        attachments[i] = attachment with { AttachmentRevisionKey = key };
                    else if (attachment.AttachmentRevisionKey != key)
                        throw new ArgumentException("The captured attachment revision differs from its provider metadata.");
                }
                if (attachment.ExpectedMd5 != null)
                {
                    try
                    {
                        if (Convert.FromBase64String(attachment.ExpectedMd5).Length != 16)
                            throw new ArgumentException("ExpectedMd5 must contain a base64 MD5 checksum.");
                    }
                    catch (FormatException exception) { throw new ArgumentException("ExpectedMd5 must contain a base64 MD5 checksum.", exception); }
                }
            }
            posts.Add(ArchiveCaptureMerge.WithFrozenAttachments(post, attachments == null ? null : Array.AsReadOnly(attachments)));
        }
        return snapshot with { Posts = Array.AsReadOnly(posts.ToArray()) };
    }

    private static void ValidatePath(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!Path.IsPathFullyQualified(value)) throw new ArgumentException("Archive media paths must be absolute.");
        _ = Path.GetFullPath(value);
    }

    private static void ValidateUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("An archive source URL must be an absolute HTTP or HTTPS URL.");
    }
}
