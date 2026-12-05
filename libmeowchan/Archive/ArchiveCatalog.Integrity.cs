using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MeowChan.Storage;

namespace MeowChan.Archive;

public sealed partial class ArchiveCatalog
{
    internal static CapturedThreadSnapshot StampObservedAttachments(CapturedThreadSnapshot snapshot)
    {
        snapshot = ArchiveValidation.CopySnapshot(snapshot);
        return snapshot with { Posts = Array.AsReadOnly(snapshot.Posts.Select(post => post with
        {
            Attachments = post.Attachments == null ? null : Array.AsReadOnly(post.Attachments.Select(attachment =>
            {
                // An identity-free deletion marker retains the previous full attachment during merge.
                if (attachment.MediaId == null) return attachment;
                string key = MediaRevisionKeys.CreateAttachmentKey(snapshot.Id, post.PostId, attachment.Position,
                    new(attachment.MediaId, attachment.Variant, attachment.Url!, attachment.OriginalFileName,
                        attachment.ExpectedSize, attachment.ExpectedMd5, attachment.ExpectedSha256) { ExpectedSha1 = attachment.ExpectedSha1, ProviderSizeHint = attachment.ProviderSizeHint });
                if (attachment.AttachmentRevisionKey != null && attachment.AttachmentRevisionKey != key)
                    throw new ArgumentException("The captured attachment revision differs from its provider metadata.");
                return attachment with { AttachmentRevisionKey = key };
            }).ToArray())
        }).ToArray()) };
    }

    private static void ValidateCandidateIntegrity(CandidateMetadata metadata)
    {
        if (metadata.ExpectedSha256 != null && !MediaIntegrityValidation.IsSha256(metadata.ExpectedSha256))
            throw new InvalidDataException("Invalid candidate provider SHA256.");
        MediaProviderMetadata provider = new(metadata.Key.MediaId, metadata.Key.Variant, metadata.DownloadUri.AbsoluteUri,
            metadata.OriginalFileName, metadata.ExpectedSize, metadata.ExpectedMd5, metadata.ExpectedSha256) { ExpectedSha1 = metadata.ExpectedSha1, ProviderSizeHint = metadata.ProviderSizeHint };
        // Durable first-intent metadata historically preserves raw MD5 text,
        // including excluded candidates that never enter the download pipeline.
        // Validate the additive fields here; SDK/capture/store keep strict hashes.
        MediaIntegrityValidation.ValidateSha1(metadata.ExpectedSha1);
        MediaIntegrityValidation.ValidateSizeHint(metadata.ProviderSizeHint);
        string acquisition = MediaRevisionKeys.CreateAcquisitionKey(metadata.Key.Resource, provider);
        if (metadata.AcquisitionRevisionKey != null && metadata.AcquisitionRevisionKey != acquisition)
            throw new InvalidDataException("The saved acquisition revision differs from its provider metadata.");
        // CandidateMetadata freezes and checks uniqueness in its init accessor.
        foreach (AttachmentRevisionReference reference in metadata.AttachmentReferences)
            if (reference.Resource != metadata.Key.Resource
                || reference.RevisionKey != MediaRevisionKeys.CreateAttachmentKey(reference.Resource, reference.PostId, reference.Position, provider))
                throw new InvalidDataException("Invalid saved attachment acquisition references.");
        if (metadata.AttachmentReferences.Count != 0 && metadata.AcquisitionRevisionKey == null)
            throw new InvalidDataException("Attachment references require an exact acquisition revision.");
    }

    private static IReadOnlyList<AttachmentRevisionReference> ReadAttachmentReferences(string? json, ResourceId resource)
    {
        if (json == null) return Array.Empty<AttachmentRevisionReference>();
        try
        {
            AttachmentRevisionReference[] references = JsonSerializer.Deserialize<AttachmentRevisionReference[]>(json)
                ?? throw new InvalidDataException("Saved attachment references are empty.");
            for (int i = 0; i < references.Length; i++)
            {
                var reference = references[i];
                if (reference == null || reference.Resource != resource)
                    throw new InvalidDataException("Invalid saved attachment acquisition references.");
                references[i] = reference with { Resource = resource };
            }
            return references; // The candidate freezes these once, in its init accessor.
        }
        catch (JsonException error) { throw new InvalidDataException("Invalid saved attachment references.", error); }
    }
}
