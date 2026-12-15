using System;
using System.Collections.Generic;
using System.Threading;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.Storage;

namespace MeowChan.Boards.Base;

public abstract partial class BaseThread
{
    private sealed class FinalMediaGroup
    {
        internal readonly List<AttachmentRevisionReference> References = new();
        internal MediaAttachmentReferences? FrozenReferences;
        internal string? AcquisitionKey;
    }

    // One restore call owns the groups. References can occur on a later post, including an
    // occurrence with no destination of its own. Only raw provider metadata identifies a group.
    internal void RestoreFinalMedia(CapturedThreadSnapshot snapshot, Dictionary<string, DownloadItem> media,
        bool tupleKeys, CancellationToken token)
    {
        Dictionary<MediaProviderMetadata, FinalMediaGroup> groups = new();
        foreach (CapturedPost post in snapshot.Posts)
        {
            token.ThrowIfCancellationRequested();
            foreach (CapturedAttachment attachment in post.Attachments ?? Array.Empty<CapturedAttachment>())
            {
                if (attachment.MediaId == null || attachment.Url == null || attachment.AttachmentRevisionKey == null) continue;
                MediaProviderMetadata provider = FinalProvider(attachment);
                if (!groups.TryGetValue(provider, out var group)) groups.Add(provider, group = new());
                group.References.Add(new(snapshot.Id, post.PostId, attachment.Position, attachment.AttachmentRevisionKey));
            }
        }

        foreach (CapturedPost post in snapshot.Posts)
        {
            token.ThrowIfCancellationRequested();
            foreach (CapturedAttachment attachment in post.Attachments ?? Array.Empty<CapturedAttachment>())
            {
                if (attachment.MediaId == null || attachment.Url == null || ArchivesOnce && attachment.IsDeleted) continue;
                if (attachment.PlannedPath == null)
                {
                    if (ArchivesOnce) ReportRejectedMedia(attachment.MediaId, attachment.Variant, null,
                        "The frozen attachment does not have a usable destination.");
                    continue;
                }
                MediaProviderMetadata provider = FinalProvider(attachment);
                if (!groups.TryGetValue(provider, out var group)) groups.Add(provider, group = new());
                DownloadItem candidate = new(new Uri(provider.Url), attachment.PlannedPath, Board.ImageBoard, this,
                    provider.MediaId, provider.ExpectedSize, provider.ExpectedMd5, provider.OriginalFileName, null, provider.Variant)
                {
                    ContentProfileLease = _content?.ProfileLease,
                    ExpectedSha256 = provider.ExpectedSha256, ExpectedSha1 = provider.ExpectedSha1, ProviderSizeHint = provider.ProviderSizeHint,
                    AcquisitionRevisionKey = group.AcquisitionKey ??= MediaRevisionKeys.CreateAcquisitionKey(snapshot.Id, provider),
                    AttachmentReferences = group.FrozenReferences ??= MediaAttachmentReferences.CopyOf(group.References)
                };
                string key = tupleKeys || provider.Variant != "original" ? MediaKey(provider.MediaId, provider.Variant) : provider.MediaId;
                if (ArchivesOnce && LatestMediaObservationWins) media[key] = candidate;
                else media.TryAdd(key, candidate);
            }
        }
    }

    private static MediaProviderMetadata FinalProvider(CapturedAttachment attachment) =>
        new(attachment.MediaId!, attachment.Variant, attachment.Url!, attachment.OriginalFileName,
            attachment.ExpectedSize, attachment.ExpectedMd5, attachment.ExpectedSha256)
        { ExpectedSha1 = attachment.ExpectedSha1, ProviderSizeHint = attachment.ProviderSizeHint };
}
