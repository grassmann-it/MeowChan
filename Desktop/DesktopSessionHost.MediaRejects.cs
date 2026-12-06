using System;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Favorites;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal readonly record struct MediaRejectCommit(bool Changed, long Revision);

internal sealed partial class DesktopSessionHost
{
    private MediaRejectSnapshot? _mediaRejects;

    /// <summary>Null until a successful load or write; revision and membership come from the same published index.</summary>
    internal long? MediaRejectRevision => Volatile.Read(ref _mediaRejects)?.Revision;

    /// <summary>Load once off the UI thread, before filtering/binding. Unreadable data faults; it is not an empty list.</summary>
    internal Task<long> LoadMediaRejectsAsync(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _mediaRejects) is { } loaded) return Task.FromResult(loaded.Revision);
        return Task.Run(() => _profileLease.RunExclusive(() =>
        {
            token.ThrowIfCancellationRequested();
            MediaRejectSnapshot snapshot = _mediaRejects ?? new MediaRejectStore(_profileLease).Read();
            Volatile.Write(ref _mediaRejects, snapshot);
            return snapshot.Revision;
        }), token);
    }

    // Callers reuse their current presentation boundary and invalidate on its existing content-change path.
    // Do not expose a global list or count: both would bypass the presentation boundary for hidden posts.
    internal bool IsMediaRejected(GalleryEntry entry, MediaContentBoundary boundary) =>
        MediaRejectStore.KeyOf(entry) is { } key && Volatile.Read(ref _mediaRejects)?.Contains(key) == true
            && boundary.Allows(key.Thread);

    // Astra review UIX-13: for a media page query this is the one place an occurrence's identity is projected (once per ask). The page's
    // badge query (MediaPage.IsEntryRejected) hands the entry over without a key of its own, and asks only at a bind or when a mark,
    // its revision or the content boundary changed.
    internal bool IsMediaRejected(MediaLibraryEntry entry, MediaContentBoundary boundary) =>
        MediaRejectStore.KeyOf(entry) is { } key && Volatile.Read(ref _mediaRejects)?.Contains(key) == true
            && boundary.Allows(entry);

    internal Task<MediaRejectCommit> SetMediaRejectedAsync(GalleryEntry entry, bool marked, CancellationToken token = default) =>
        SetMediaRejectedAsync(MediaRejectStore.KeyOf(entry), marked, token);

    internal Task<MediaRejectCommit> SetMediaRejectedAsync(MediaLibraryEntry entry, bool marked, CancellationToken token = default) =>
        SetMediaRejectedAsync(MediaRejectStore.KeyOf(entry), marked, token);

    private Task<MediaRejectCommit> SetMediaRejectedAsync(FavoriteAssetKey? key, bool marked, CancellationToken token)
    {
        if (key == null) return Task.FromException<MediaRejectCommit>(new ArgumentException("A deletion mark needs a stable original identity."));
        return RunInteractiveWithAdmissionAsync(nameof(SetMediaRejectedAsync), key.ToString(), async admission =>
        {
            await _commands.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureReady();
                return _profileLease.RunExclusive(() =>
                {
                    token.ThrowIfCancellationRequested();
                    if (!AllowsLocalMediaThread(key.Thread))
                        throw new InvalidOperationException("The medium is outside the current content boundary.");
                    var (snapshot, changed) = new MediaRejectStore(_profileLease).SetAdmitted(key, marked, admission, token);
                    Volatile.Write(ref _mediaRejects, snapshot);
                    return new MediaRejectCommit(changed, snapshot.Revision);
                });
            }
            finally { _commands.Release(); }
        }, captureAfter: false);
    }
}
