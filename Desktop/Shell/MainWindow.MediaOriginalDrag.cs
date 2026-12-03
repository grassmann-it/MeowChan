using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private bool _outgoingMediaDrag;

    private async Task StartMediaOriginalDragAsync(MediaLibraryEntry indexed, PointerPressedEventArgs press,
        Func<bool> gestureCurrent, CancellationToken token)
    {
        Func<bool> hostCurrent = CaptureMediaPageMenuGuard();
        DesktopSessionHost session = _session;
        long contentGeneration = GalleryContentGeneration();
        bool Current() => !token.IsCancellationRequested && ReferenceEquals(session, _session)
            && session.State == DesktopSessionState.Ready && contentGeneration == GalleryContentGeneration()
            && IsActive && hostCurrent() && gestureCurrent();
        if (!Current() || _outgoingMediaDrag) return;
        if (!MediaOriginalDragFile.HasIndexedOriginal(indexed))
        {
            NotifyDragUnavailable();
            return;
        }

        try
        {
            MediaOriginalDragFile? verified = null;
            bool WorkerCurrent() => !token.IsCancellationRequested && contentGeneration == GalleryContentGeneration();
            GalleryEntry? original = await Task.Run(() => MediaMenuIdentity.ResolveAsync(indexed,
                session.OpenArchiveReaderAsync, session.OpenMediaManifestAsync, WorkerCurrent, token,
                session.ReadBooruCatalog, session.ReadManualImportCatalog,
                verifyOriginal: async (resolved, cancellation) =>
                {
                    verified = await MediaOriginalDragFile.VerifyAsync(resolved.Manifest, resolved.Asset, cancellation).ConfigureAwait(false);
                    return verified != null;
                }), token);
            if (!Current()) return;
            if (original == null || verified is not { } offer)
            {
                NotifyDragUnavailable();
                return;
            }

            IStorageProvider provider = StorageProvider;
            // The Linux window's Avalonia fallback lazily chooses its provider on the UI context.
            using IStorageFile? file = OperatingSystem.IsLinux()
                ? await provider.TryGetFileFromPathAsync(offer.Path)
                : await Task.Run(() => provider.TryGetFileFromPathAsync(offer.Path), token);
            if (!Current()) return;
            bool available = file?.TryGetLocalPath() == offer.Path && await Task.Run(() =>
            {
                // Re-read the current local ceiling, claim and reservation after the asynchronous storage lookup.
                if (indexed.BooruPostId != null)
                {
                    BooruCatalogSnapshot? catalog = session.ReadBooruCatalog();
                    if (indexed.BooruIdentity is not { } identity || catalog?.TryGetPost(identity) is not { } post
                        || post.LocalAssetId != indexed.AssetId
                        || !string.Equals(BooruMediaProjection.DirectoryOf(post), indexed.Directory, StringComparison.Ordinal)
                        || MediaContentBoundary.RatingFilter(session.ReadLocalMediaContentProfile()) is not { } filter
                        || new MediaContentBoundary(filter, () => catalog).ReasonFor(identity) != BooruContentReason.Allowed)
                        return false;
                }
                original.Manifest.RequireReadableOriginal(offer.Path);
                return offer.StillNamesVerifiedFile();
            }, token);
            if (!Current()) return;
            if (!available || file == null)
            {
                NotifyDragUnavailable();
                return;
            }

            // The concrete Avalonia DataTransfer has no disposal action. Keep its lexical lifetime
            // through the drag, including a failed native dispatch before the platform acquires it.
            using DataTransfer transfer = new();
            // Native file formats carry a pathname and the receiver owns its subsequent open.
            // Some backends request the value after the pointer has left this window.
            transfer.Add(DataTransferItem.Create(DataFormat.File, () => !_isClosing
                && ReferenceEquals(session, _session) && contentGeneration == GalleryContentGeneration() ? file : null));
            _outgoingMediaDrag = true;
            try { await DragDrop.DoDragDropAsync(press, transfer, DragDropEffects.Copy); }
            finally { _outgoingMediaDrag = false; }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (Current()) NotifyDragUnavailable();
        }
    }

    private void NotifyDragUnavailable() => ShowNotification(Texts.T("notification.error"),
        Texts.T("media.drag.originalUnavailable"), NotificationType.Warning, operation: "media.drag.original");
}

internal readonly record struct MediaOriginalDragFile(string Path, RegularProfileFileIdentity Identity)
{
    internal static bool HasIndexedOriginal(MediaLibraryEntry entry) => entry.Presence == MediaLibraryPresence.Present
        && entry.Directory != null && entry.AssetId != null && entry.Sha256 != null
        && entry.Variant == "original";

    internal static async Task<MediaOriginalDragFile?> VerifyAsync(MediaAssetSnapshot manifest, MediaAssetReference asset,
        CancellationToken token)
    {
        string path = asset.Path;
        if (asset.Variant != "original" || !System.IO.Path.IsPathFullyQualified(path)
            || manifest.FindById(asset.AssetId) != asset
            || RegularProfileFile.TryGetIdentity(path) is not { } before)
            return null;
        await using Stream verified = await manifest.OpenVerifiedReadAsync(asset.AssetId, token).ConfigureAwait(false);
        if (verified is not FileStream file || RegularProfileFile.TryGetIdentity(file) != before
            || RegularProfileFile.TryGetIdentity(path) != before)
            return null;
        return new MediaOriginalDragFile(path, before);
    }

    internal bool StillNamesVerifiedFile() => RegularProfileFile.TryGetIdentity(Path) == Identity;
}
