using System;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Booru;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// One post address from the Add line, finished: <see cref="Status"/> is Added or AlreadyPresent when the original is in (or
/// already in) the download queue, otherwise null; <see cref="Text"/> is the localized line for the feedback list.
/// </summary>
internal sealed record BooruAddPostOutcome(MeowChan.AdmissionStatus? Status, string Text);

/// <summary>
/// The one-shot a pasted Booru post address starts: one post read, then, if the post offers an original, the same
/// hand-over to the existing download queue as the window's "Load original" (origin one-shot, no query kept). It
/// creates no watcher and asks nothing else. Every failure becomes a sentence; nothing is thrown.
/// </summary>
internal static class BooruAddUrl
{
    internal static async Task<BooruAddPostOutcome> LoadPostAsync(BooruWorkbenchServices services, string postId, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(services);
        string Line(string text) => Texts.T("booru.ui.add.post", postId, text, services.Search.ProviderName);
        BooruAddPostOutcome Failure(string text) => new(null, Line(text));
        try
        {
            if (services.Content is { HasChoice: false })
                return Failure(BooruCodeLabel(BooruCodes.ContentBlocked));
            BooruCallResult<BooruPostView> read = await services.Search.ReadObservedPostAsync(postId, services.Queue, token).ConfigureAwait(false);
            if (read.Status != BooruCallStatus.Ok)
                return Failure(ReadFailure(read, services.Search.ProviderName));
            if (read.Value is not { } post || post.Identity != new BooruPostKey(services.Search.ProviderId, services.Search.InstanceId, postId))
                return Failure(Texts.T("booru.ui.status.failed", BooruCodeLabel("wrong_post")));
            // The content boundary comes before the original's own availability: a blocked post is not
            // reported as merely "restricted" or "no original", and it never reaches the queue.
            BooruPostView? resolved = services.Queue.ResolveContent(post);
            if (resolved is null || services.Content is { } content && (!content.HasChoice || !content.Allows(resolved)))
                return Failure(BooruCodeLabel(BooruCodes.ContentBlocked));
            if (resolved.OriginalAccess != BooruOriginalAccess.Available)
                return Failure(Texts.T(BooruText.Prefix + "load." + (resolved.OriginalAccess == BooruOriginalAccess.Restricted
                    ? BooruRowLoad.Restricted : BooruRowLoad.NoOriginal)));
            BooruLoadResult load = await services.Queue.LoadOriginalAsync(resolved, BooruLoadOrigin.OneShot, null, token).ConfigureAwait(false);
            return load.Status switch
            {
                BooruLoadStatus.Queued => new(MeowChan.AdmissionStatus.Added, Line(Texts.T(BooruText.Prefix + "load.Queued"))),
                BooruLoadStatus.AlreadyQueued => new(MeowChan.AdmissionStatus.AlreadyPresent, Line(Texts.T(BooruText.Prefix + "load.AlreadyQueued"))),
                BooruLoadStatus.AlreadyLoaded => new(MeowChan.AdmissionStatus.AlreadyPresent, Line(Texts.T(BooruText.Prefix + "load.AlreadyLoaded"))),
                BooruLoadStatus.NoOriginal => Failure(Texts.T(BooruText.Prefix + "load.NoOriginal")),
                BooruLoadStatus.Restricted => Failure(Texts.T(BooruText.Prefix + "load.Restricted")),
                BooruLoadStatus.Offline => Failure(Texts.T(BooruText.Prefix + "load.Offline")),
                BooruLoadStatus.RefusalPending => Failure(Texts.T(BooruCodes.Key(BooruCodes.RefusalPending))),
                _ => Failure(Texts.T(BooruText.Prefix + "load.Failed", BooruCodeLabel(load.Code)))
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Failure(Texts.T("booru.ui.status.failed", BooruCodeLabel("exception")));
        }
    }

    private static string ReadFailure(BooruCallResult<BooruPostView> result, string sourceName) => result.Status switch
    {
        BooruCallStatus.Offline => Texts.T("booru.ui.status.offline"),
        BooruCallStatus.RateLimited => result.RetryAt is { } until
            ? Texts.T("booru.ui.status.rateLimited", BooruText.Time(until), sourceName) : Texts.T("booru.ui.status.pauseOver"),
        BooruCallStatus.Cooldown => result.RetryAt is { } stop
            ? BooruText.Cooldown(result.Code, stop, sourceName) : Texts.T("booru.ui.status.pauseOver"),
        BooruCallStatus.Denied => Texts.T("booru.ui.status.denied"),
        BooruCallStatus.NotFound => Texts.T("booru.ui.status.notFound"),
        BooruCallStatus.Unavailable => Texts.T("booru.ui.status.unavailable"),
        _ => Texts.T("booru.ui.status.failed", BooruCodeLabel(result.Code))
    };

    private static string BooruCodeLabel(string? code) => BooruText.CodeText(code);
}
