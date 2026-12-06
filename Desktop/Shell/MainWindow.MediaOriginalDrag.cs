using System;
using System.IO;
using System.Linq;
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
            if ((indexed.BooruPostId != null || BooruMediaIdentity.IsProviderNamespace(indexed.Thread))
                && (indexed.BooruIdentity is not { } booruIdentity
                    || !await Task.Run(() => session.ReadLocalMediaBoundary().ReasonFor(booruIdentity) == BooruContentReason.Allowed, token))) return;
            if (!Current()) return;
            MediaOriginalDragFile? verified = null;
            bool WorkerCurrent() => !token.IsCancellationRequested && contentGeneration == GalleryContentGeneration();
            GalleryEntry? resolvedOriginal = await Task.Run(() => MediaMenuIdentity.ResolveAsync(indexed,
                session.OpenArchiveReaderAsync, session.OpenMediaManifestAsync, WorkerCurrent, token,
                session.ReadBooruCatalog, session.ReadManualImportCatalog,
                verifyOriginal: async (resolved, cancellation) =>
                {
                    verified = await MediaOriginalDragFile.VerifyAsync(resolved.Manifest, resolved.Asset, cancellation).ConfigureAwait(false);
                    return verified != null;
                }), token);
            if (!Current()) return;
            if (resolvedOriginal is not { } original || verified is not { } offer)
            {
                NotifyDragUnavailable();
                return;
            }

            IStorageProvider storageProvider = StorageProvider;
            // The Linux window's Avalonia fallback lazily chooses its provider on the UI context.
            using IStorageFile? file = OperatingSystem.IsLinux()
                ? await storageProvider.TryGetFileFromPathAsync(offer.Path)
                : await Task.Run(() => storageProvider.TryGetFileFromPathAsync(offer.Path), token);
            if (!Current()) return;
            Task<bool> RegistrationCurrent(CancellationToken cancellation) =>
                MediaOriginalDragFile.IsRegistrationCurrentAsync(session, indexed, original.Asset, cancellation);
            bool available = file?.TryGetLocalPath() == offer.Path && await Task.Run(() =>
                offer.CanHandoffAsync(original.Manifest, RegistrationCurrent, token), token);
            if (!Current()) return;
            if (!available || file == null)
            {
                NotifyDragUnavailable();
                return;
            }

            // The concrete Avalonia DataTransfer has no disposal action. Keep its lexical lifetime
            // through the drag, including a failed native dispatch before the platform acquires it.
            using DataTransfer transfer = new();
            // Avalonia can request the pathname after it takes pointer capture.
            // The receiver owns any subsequent open of the pathname.
            transfer.Add(offer.CreateHandoffItem(file, original.Manifest, () => !_isClosing
                && ReferenceEquals(session, _session) && session.State == DesktopSessionState.Ready
                && contentGeneration == GalleryContentGeneration(), RegistrationCurrent));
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
    private static readonly TimeSpan HandoffBudget = TimeSpan.FromMilliseconds(150);

    internal static bool HasIndexedOriginal(MediaLibraryEntry entry) => entry.Presence == MediaLibraryPresence.Present
        && entry.Directory != null && entry.AssetId != null && entry.Sha256 != null
        && entry.Variant == "original";

    internal static async Task<MediaOriginalDragFile?> VerifyAsync(MediaAssetSnapshot manifest, MediaAssetReference asset,
        CancellationToken token)
    {
        string path = asset.Path;
        if (asset.PreviewOnly || asset.Variant != "original" || !System.IO.Path.IsPathFullyQualified(path)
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

    internal async Task<bool> CanHandoffAsync(MediaAssetSnapshot manifest,
        Func<CancellationToken, Task<bool>> registrationCurrent, CancellationToken token)
    {
        if (token.IsCancellationRequested || !await registrationCurrent(token).ConfigureAwait(false)
            || token.IsCancellationRequested)
            return false;
        manifest.RequireReadableOriginal(Path);
        return StillNamesVerifiedFile();
    }

    internal static async Task<bool> IsRegistrationCurrentAsync(DesktopSessionHost session, MediaLibraryEntry indexed,
        MediaAssetReference asset, CancellationToken token)
    {
        if (indexed.BooruPostId != null || BooruMediaIdentity.IsProviderNamespace(indexed.Thread))
        {
            BooruCatalogSnapshot? catalog = session.ReadBooruCatalog();
            return indexed.BooruIdentity is { } identity
                && new MediaContentBoundary(session.ReadLocalMediaContentProfile().Filter, () => catalog).ReasonFor(identity) == BooruContentReason.Allowed
                && (await BooruMediaGallery.ResolveAsync(indexed, catalog, MediaAssetReader.OpenForPreviewAsync, token)
                    .ConfigureAwait(false))?.Asset == asset;
        }
        if (indexed.FolderItemId != null)
            return (await FolderSourceMediaGallery.ResolveAsync(indexed, MediaAssetReader.OpenForPreviewAsync, token)
                .ConfigureAwait(false))?.Asset == asset;
        if (indexed.ImportItemId != null)
            return (await ManualImportMediaGallery.ResolveAsync(indexed, session.ReadManualImportCatalog(),
                MediaAssetReader.OpenForPreviewAsync, token).ConfigureAwait(false))?.Asset == asset;

        string? directory = indexed.Directory;
        if (directory == null) return false;
        await using ArchiveReader reader = await session.OpenArchiveReaderAsync(token).ConfigureAwait(false);
        var summary = await reader.ReadThreadSummaryAsync(indexed.Thread, token).ConfigureAwait(false);
        if (summary?.Revision != indexed.ThreadRevision
            || !(await reader.GetMediaDirectoriesAsync(indexed.Thread, token).ConfigureAwait(false)).Contains(directory, StringComparer.Ordinal))
            return false;
        var manifest = await MediaAssetReader.OpenForPreviewAsync(directory, token).ConfigureAwait(false);
        return manifest.Status == MediaManifestStatus.Available && manifest.FindById(asset.AssetId) == asset;
    }

    internal DataTransferItem CreateHandoffItem(IStorageFile file, MediaAssetSnapshot manifest, Func<bool> scopeCurrent,
        Func<CancellationToken, Task<bool>> registrationCurrent)
    {
        MediaOriginalDragFile offer = this;
        int validating = 0;
        return DataTransferItem.Create(DataFormat.File, () =>
        {
            if (!scopeCurrent() || Interlocked.CompareExchange(ref validating, 1, 0) != 0) return null;

            // The native getter is synchronous. Bound its wait and keep at most one validation in flight
            // per offer if a volume or database stalls. Every request needs fresh evidence.
            using CancellationTokenSource deadline = new(HandoffBudget);
            CancellationToken token = deadline.Token;
            Task<bool> validation = Task.Run(async () =>
            {
                try { return await offer.CanHandoffAsync(manifest, registrationCurrent, token).ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                    or ArgumentException or NotSupportedException or Microsoft.Data.Sqlite.SqliteException
                    or InvalidOperationException or OperationCanceledException)
                {
                    return false;
                }
                finally { Volatile.Write(ref validating, 0); }
            }, CancellationToken.None);
            try
            {
                return validation.Wait(HandoffBudget, token) && validation.GetAwaiter().GetResult()
                    && !token.IsCancellationRequested && scopeCurrent() ? file : null;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        });
    }
}
