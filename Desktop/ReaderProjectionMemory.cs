using System.Runtime.CompilerServices;
using MeowChan.Archive;

namespace MeowChan.Desktop;

/// <summary>Estimated bytes of an immutable thread, including post positions and attachment metadata.</summary>
internal static class ReaderProjectionMemory
{
    private static readonly ConditionalWeakTable<ArchivedThreadView, StrongBox<long>> Estimates = new();

    internal static long Estimate(ArchivedThreadView thread) =>
        Estimates.GetValue(thread, static view => new(EstimateThread(view))).Value;

    private static long EstimateThread(ArchivedThreadView thread)
    {
        long bytes = 512;
        foreach (string directory in thread.MediaDirectories) bytes += 32 + TextBytes(directory);
        foreach (CapturedPost post in thread.Posts)
        {
            bytes += 384 + TextBytes(post.PostId) + TextBytes(post.Author) + TextBytes(post.Subject) + TextBytes(post.Html);
            if (post.Attachments == null) continue;
            foreach (CapturedAttachment attachment in post.Attachments)
                bytes += 320 + TextBytes(attachment.MediaId) + TextBytes(attachment.Variant) + TextBytes(attachment.Url)
                    + TextBytes(attachment.OriginalFileName) + TextBytes(attachment.PlannedPath)
                    + TextBytes(attachment.ExpectedMd5) + TextBytes(attachment.ExpectedSha256)
                    + TextBytes(attachment.AttachmentRevisionKey);
        }
        return bytes;
    }

    private static long TextBytes(string? value) => value == null ? 0 : 24 + value.Length * 2L;
}
