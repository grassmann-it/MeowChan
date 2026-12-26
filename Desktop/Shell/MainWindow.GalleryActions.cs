using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Favorites;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public partial class MainWindow
{
    private readonly GalleryFavoriteCommandQueue<FavoriteAssetKey> _favoriteChanges = new();
    internal MediaContentBoundary ReadLocalGalleryBoundary() => _session.ReadLocalMediaBoundary();

    private long _galleryContentGeneration;
    private GalleryContentSnapshot? _galleryContent;

    internal sealed record GalleryContentSnapshot(long Generation, MediaContentBoundary? Boundary)
    {
        internal bool Allows(GalleryEntry entry) => Boundary?.Allows(entry.Key.Thread) != false;

        internal static async Task<GalleryContentSnapshot?> ReadAsync(Func<long> generation, Func<MediaContentBoundary?> read,
            Func<bool>? current)
        {
            while (current?.Invoke() != false)
            {
                long expected = generation();
                MediaContentBoundary? boundary = await Task.Run(read);
                if (current?.Invoke() == false) return null;
                if (expected == generation()) return new(expected, boundary);
            }
            return null;
        }
    }

    private long GalleryContentGeneration() => Volatile.Read(ref _galleryContentGeneration);

    private Task<GalleryContentSnapshot?> LoadGalleryContentAsync(Func<bool>? current) =>
        GalleryContentSnapshot.ReadAsync(GalleryContentGeneration, () =>
        {
            BooruContentFilter? filter = _session.ReadLocalMediaContentProfile().Filter;
            BooruCatalogSnapshot? catalog = _session.ReadBooruCatalog();
            return new MediaContentBoundary(filter, () => catalog);
        }, current);

    private bool AllowsLocalGalleryEntry(GalleryEntry entry) => !BooruMediaIdentity.IsBooruThread(entry.Key.Thread)
        || Volatile.Read(ref _galleryContent) is { } snapshot
        && snapshot.Generation == GalleryContentGeneration() && snapshot.Allows(entry);

    // The tag store calls this on its command worker immediately before the batch write.
    private bool AllowsLocalGalleryStampWrite(IReadOnlyList<GalleryEntry> entries)
    {
        if (!entries.Any(entry => BooruMediaIdentity.IsBooruThread(entry.Key.Thread))) return true;
        MediaContentBoundary boundary = ReadLocalGalleryBoundary();
        return entries.All(entry => boundary.Allows(entry.Key.Thread));
    }

    private async Task<bool> RefreshLocalGalleryContentBoundaryAsync()
    {
        if (_gallery is not { AllowsMedia: not null } viewer) return false;
        if (_galleryContent?.Generation == GalleryContentGeneration()) return false;
        GalleryEntry? unconfirmed = viewer.CurrentEntry is { } current && !AllowsLocalGalleryEntry(current) ? current : null;
        bool withheldImage = unconfirmed is not null && viewer.WithholdImageForContentRefresh();
        GalleryEntry? parked = withheldImage ? null : unconfirmed;
        bool reopenTagPanel = parked is not null && viewer.IsTagPanelOpen;
        if (parked is not null)
        {
            viewer.CloseTagPanel();
            CancelGalleryPreload();
            OpenActions.Start(() => viewer.SetMediaUnavailable("content-boundary"), "gallery.withdraw-content");
        }
        else viewer.UpdateSpreadStage();
        viewer.Filmstrip.RefreshPreviewTreatment();
        bool Current() => !_isClosing && ReferenceEquals(_gallery, viewer);
        GalleryContentSnapshot? snapshot = await LoadGalleryContentAsync(Current);
        if (!Current() || snapshot is null) return true;
        if (_galleryContent?.Generation == snapshot.Generation) return false;
        Volatile.Write(ref _galleryContent, snapshot);
        viewer.InvalidateMediaMenu();
        viewer.ApplyChrome();
        // Tag surfaces opened under the previous boundary are closed before the gallery filters its entries.
        CloseMediaTagSurfaces();
        viewer.Filmstrip.RefreshPreviewTreatment();
        bool removed = snapshot.Boundary is { } boundary && _galleryEntries.Any(entry => !boundary.Allows(entry.Key.Thread));
        if (removed)
        {
            RefreshGalleryWithEntries(viewer, _galleryEntries.Where(snapshot.Allows).ToList());
            if (!Current()) return true;
        }
        if (parked is not null && viewer.CurrentEntry?.EntryKey == parked.EntryKey && _galleryCancellation is { } cancellation)
        {
            await viewer.ShowAsync(parked, cancellation.Token);
            if (reopenTagPanel && Current() && viewer.CurrentEntry?.EntryKey == parked.EntryKey && AllowsLocalGalleryEntry(parked))
                OpenGalleryTagPanel();
        }
        else viewer.UpdateSpreadStage();
        if (withheldImage && Current() && snapshot.Generation == GalleryContentGeneration())
            viewer.RevealImageAfterContentRefresh();
        return removed;
    }

    private void RefreshGalleryWithEntries(GalleryViewer viewer, List<GalleryEntry> entries)
    {
        int index = entries.FindIndex(entry => entry.EntryKey == viewer.CurrentEntry?.EntryKey);
        if (index < 0)
        {
            CloseGallery();
            return;
        }

        CancelGalleryPreload();
        _galleryEntries = entries;
        _galleryIndex = index;
        _galleryThreadPositions = viewer.ThreadPositions = null;
        bool reopenTagPanel = viewer.IsTaggingMode && viewer.IsTagPanelOpen;
        EndGalleryTagging(persist: true);
        viewer.RefreshEntries(entries[index], entries, ++_galleryAssociationsRevision);
        if (reopenTagPanel) OpenGalleryTagPanel();
        UpdateGalleryScope();
        UpdateGalleryPosition();
        StartGalleryPreload(viewer);
    }

    private void WireGalleryActions()
    {
        if (_gallery == null) return;
        _gallery.RatingSetRequested += (entry, value) => OpenActions.Start(() => SetGalleryRatingAsync(entry, value), "gallery.rating");
        _gallery.LabelSetRequested += (entry, color) => OpenActions.Start(() => SetGalleryLabelAsync(entry, color), "gallery.label");
        _gallery.FavoriteToggleRequested += entry => _ = RunGalleryActionAsync(() => ToggleGalleryFavoriteAsync(entry), entry.Key.ToString());
        _gallery.RateAndTagTileRequested += (entry, anchor) => _ = RunGalleryActionAsync(() => OpenGalleryTileRateAndTagAsync(entry, anchor), entry.Key.ToString());
        _gallery.FavoriteSetRequested += (entry, selected) => _ = RunGalleryActionAsync(() => SetGalleryFavoriteAsync(entry, selected), entry.Key.ToString());
        _gallery.ImportSidecarRequested += entry => OpenActions.Start(
            () => RunGalleryActionAsync(() => OpenGallerySidecarImportAsync(entry)), "gallery.importSidecar");
        _gallery.ExportOriginalRequested += entry => _ = RunGalleryActionAsync(() => ArchivePage.OpenOriginalExportAsync(
            new[] { FavoriteExportAsset.From(entry.Key.Thread, entry.Manifest, entry.Asset) }, _gallery), entry.Key.ToString());
        _gallery.ShowInFolderRequested += ShowMediaFolder;
        _gallery.CopyPathRequested += entry => _ = RunGalleryActionAsync(() => CopyMediaPathAsync(entry), entry.Key.ToString());
        _gallery.CopyFileRequested += entry => OpenActions.Start(() => RunGalleryActionAsync(() => CopyMediaFileAsync(entry), entry.Key.ToString()), "media.copy-file");
        _gallery.OpenExternalRequested += entry => _ = RunGalleryActionAsync(() => OpenMediaFileExternallyAsync(entry), entry.Key.ToString());
        _gallery.DetailsRequested += entry => _ = RunGalleryActionAsync(() => ShowGalleryDetailsAsync(entry), entry.Key.ToString());
        _gallery.TagsRequested += entry => _ = RunGalleryActionAsync(() => { OpenGalleryTagPanel(); return Task.CompletedTask; }, entry.Key.ToString());
        _gallery.MediaTagFilterRequested += FilterFromOwnedTag;
        _gallery.QueueRequested += entry => _ = RunGalleryActionAsync(() => AddGalleryEntryToTagQueueAsync(entry), entry.Key.ToString());
        // The gallery menu's provider post actions and its summary of unavailable actions, like the media page's.
        _gallery.ProviderPostUrl = GalleryProviderPostUrl;
        _gallery.ReadMediaMenuFavorite = entry => _session.FavoritesUnreadable ? null : EffectiveArchiveFavorite(entry);
        _gallery.ProviderPostOpenRequested += entry => _ = RunGalleryActionAsync(() => OpenGalleryProviderPostAsync(entry), entry.Key.ToString());
        _gallery.ProviderPostCopyRequested += entry => _ = RunGalleryActionAsync(() => CopyGalleryProviderPostAsync(entry), entry.Key.ToString());
        _gallery.MenuExplanationRequested += text => ShowNotification(Texts.T("archive.command.unavailable"), text,
            NotificationType.Information, operation: "gallery.menu");
        // The gallery uses the reader's editor, anchored at the medium's menu origin.
        _gallery.PostBookmarkRequested += (entry, origin) =>
        {
            if (entry.Post is { } post) _ = RunGalleryActionAsync(() => EditPostBookmarkAsync(new MeowChan.Persistence.PostBookmarkKey(entry.Key.Thread, post.PostId), origin),
                entry.Key.ToString());
        };
        _gallery.FindSimilarPhotosRequested += OpenSimilarPhotos;
        var trashViewer = _gallery;
        trashViewer.ConfigureMoveToTrash((entry, current) => TrashGalleryMediaAsync(trashViewer, entry, current));
        _gallery.SaveFrameRequested += (entry, request) => _ = RunGalleryActionAsync(() => SaveGalleryFrameAsync(entry, request), entry.Key.ToString());
        // L repeats the shown video: a short status says what the key did ("Repeat on / off", or that a running slideshow decides).
        _gallery.VideoLoopKeyed += (result, reason) => ShowNotification(
            result switch
            {
                VideoLoopKeyResult.On => Texts.T("gallery.video.loopOn"),
                VideoLoopKeyResult.Off => Texts.T("gallery.video.loopOff"),
                _ => reason ?? Texts.T("gallery.video.loopOff")
            }, string.Empty, NotificationType.Information, operation: "video.loop");
    }

    // Test seam: the folder the person would pick for saved frames (null: the picker was cancelled).
    internal Func<Task<string?>>? GalleryFramePickerForTests { get; set; }

    /// <summary>
    /// The folder a saved video frame goes to: the dedicated frames folder chosen earlier (when it still exists and is not
    /// the archive export folder), else the one the person picks now, which is then remembered. Null when nothing was
    /// chosen; <paramref name="cancelled"/> tells a refusal from a picker that failed.
    /// </summary>
    internal async Task<(string? Directory, bool Cancelled)> ResolveGalleryFrameDirectoryAsync()
    {
        string remembered = _config.GalleryFrameDirectory;
        if (GalleryFrameFile.IsDedicatedFolder(remembered, _config.LastExportDirectory)
            && await Task.Run(() => Directory.Exists(remembered))) return (remembered, false);
        string? chosen;
        if (GalleryFramePickerForTests is { } seam) chosen = await seam();
        else
        {
            LocalFolderPickResult result = await LocalFolderPicker.PickAsync(StorageProvider, Texts.T("gallery.frame.pickFolder"));
            if (result.Status == LocalFolderPickStatus.Cancelled) return (null, true);
            chosen = result.Status == LocalFolderPickStatus.Selected ? result.Path : null;
        }
        if (string.IsNullOrWhiteSpace(chosen)) return (null, GalleryFramePickerForTests != null);
        // A folder picked here is used now; it is remembered only when it is not the export folder.
        if (GalleryFrameFile.IsDedicatedFolder(chosen, _config.LastExportDirectory))
        {
            try
            {
                await _session.SaveViewPreferencesAsync(current => current.GalleryFrameDirectory = chosen);
                _settingsEditor?.RefreshConfirmedSettings([SettingsFieldId.GalleryFrameDirectory]);
            }
            catch (Exception error) when (error is not OutOfMemoryException) { /* The frame is still saved; the folder is asked again next time. */ }
        }
        return (chosen, false);
    }

    private async Task SaveGalleryFrameAsync(GalleryEntry entry, int request)
    {
        if (_gallery is not { } gallery) return;
        long generation = GalleryContentGeneration();
        bool Allowed() => !_isClosing && ReferenceEquals(_gallery, gallery)
            && generation == GalleryContentGeneration() && AllowsLocalGalleryEntry(entry);
        if (!Allowed()) return;
        (string? directory, bool cancelled) = await ResolveGalleryFrameDirectoryAsync();
        if (cancelled || !Allowed()) return;
        string? path = directory == null ? null : await gallery.SaveVideoFrameAsync(entry, request, directory, Allowed);
        if (_isClosing) return;
        if (path != null) ShowNotification(Texts.T("gallery.frame.saved"), path, NotificationType.Success, operation: "video.snapshot");
        else ShowNotification(Texts.T("notification.error"), Texts.T("gallery.frame.failed"), NotificationType.Warning, operation: "video.snapshot");
    }

    // Test seam: no program is ever started; the path that would have been handed to the desktop is passed instead.
    internal Func<string, Task>? OpenFileForTests { get; set; }

    private void ShowMediaFolder(GalleryEntry entry)
    {
        if (_session.AllowsLocalMediaThread(entry.Key.Thread) && Path.GetDirectoryName(entry.Asset.Path) is { } directory)
            OpenDirectory(directory, null, () => _session.AllowsLocalMediaThread(entry.Key.Thread));
    }

    private Task CopyMediaPathAsync(GalleryEntry entry) => _session.AllowsLocalMediaThread(entry.Key.Thread)
        ? CopyFilePathAsync(entry.Asset.Path) : Task.CompletedTask;

    // Copy the saved local file's path as plain text.
    private async Task CopyFilePathAsync(string path)
    {
        try
        {
            if (CopyTextForTests is { } seam) await seam(path);
            else if (Clipboard is { } clipboard) await clipboard.SetTextAsync(path);
            else throw new InvalidOperationException("The clipboard is unavailable.");
            ShowNotification(Texts.T("media.copyPath.done"), path, NotificationType.Success, operation: "media.copy-path");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { ShowNotification(Texts.T("notification.error"), Texts.T("media.copyPath.failed"), NotificationType.Warning, operation: "media.copy-path"); }
    }

    // Copies the saved original as a file reference (not a decoded bitmap), so a file manager can paste it.
    private async Task CopyMediaFileAsync(GalleryEntry entry)
    {
        bool Allowed() => !_isClosing && _session.AllowsLocalMediaThread(entry.Key.Thread);
        if (!Allowed()) return;
        try
        {
            // Verify the saved original before touching the clipboard: no preview, no unrecorded file.
            await using Stream verified = await Task.Run(() => entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId, CancellationToken.None));
            if (CopyFileForTests is { } seam)
            {
                if (BeforeCopyFileForTests is { } beforeCopy) await beforeCopy();
                if (!Allowed()) return;
                await seam(entry.Asset.Path);
            }
            else
            {
#pragma warning disable CA2000 // The clipboard owns the storage item after SetFileAsync succeeds.
                IStorageFile? file = OperatingSystem.IsLinux()
                    ? await StorageProvider.TryGetFileFromPathAsync(entry.Asset.Path)
                    : await Task.Run(() => StorageProvider.TryGetFileFromPathAsync(entry.Asset.Path));
#pragma warning restore CA2000
                try
                {
                    if (!Allowed()) return;
                    if (file == null || Clipboard is not { } clipboard)
                        throw new InvalidOperationException("File clipboard unavailable.");
                    await clipboard.SetFileAsync(file);
                    file = null; // Ownership passed to the clipboard.
                }
                finally { file?.Dispose(); }
            }
            ShowNotification(Texts.T("media.copyFile.done"),
                MediaFileActions.FileName(entry.Asset.OriginalFileName, entry.Asset.Path) ?? entry.Asset.Path,
                NotificationType.Success, operation: "media.copy-file");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { ShowNotification(Texts.T("notification.error"), Texts.T("media.copyFile.failed"), NotificationType.Warning, operation: "media.copy-file"); }
    }

    // Recheck the resolved local file at activation, including from menus opened before the file disappeared.
    private async Task OpenMediaFileExternallyAsync(GalleryEntry entry)
    {
        if (!_session.AllowsLocalMediaThread(entry.Key.Thread)) return;
        string path = entry.Asset.Path;
        if (MediaFileActions.DefaultProgramBlockedReason(path) is { } reason)
        {
            ShowNotification(Texts.T("notification.error"), reason, NotificationType.Warning, operation: "media.open-external");
            return;
        }
        try
        {
            await using var original = await entry.Manifest.OpenVerifiedReadAsync(entry.Asset.AssetId);
            Storage.LegacyTrashMediaAccess.RequireAvailable(_session.ProfileDirectory, path);
            if (!_session.AllowsLocalMediaThread(entry.Key.Thread)) return;
            await (OpenFileForTests?.Invoke(path) ?? ExternalLauncher.OpenAsync(path));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { ShowNotification(Texts.T("notification.error"), Texts.T("location.openFailed"), NotificationType.Warning, operation: "media.open-external"); }
    }

    internal Uri? GalleryProviderPostUrl(GalleryEntry entry)
    {
        if (!_session.AllowsLocalMediaThread(entry.Key.Thread)) return null;
        if (!BooruMediaIdentity.TryGetPostKey(entry.Key.Thread, out var identity))
            return PostMenuText.Link(entry) is { } link ? new Uri(link) : null;
        BooruPostRecord? record = null;
        try { record = _session.ReadBooruCatalog()?.VisiblePost(identity); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException) { }
        return record is null ? null : BooruMediaIdentity.PostUrl(identity, record.Post.PostUrl);
    }

    // The exact entry the menu was opened on; a failure is said in words and changes nothing.
    private async Task OpenGalleryProviderPostAsync(GalleryEntry entry)
    {
        if (GalleryProviderPostUrl(entry) is not { } url) return;
        try { await (OpenProviderPageForTests?.Invoke(url) ?? ExternalLauncher.OpenAsync(url.AbsoluteUri)); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { ShowNotification(Texts.T("notification.error"), Texts.T("booru.media.openFailed"), NotificationType.Warning, operation: "gallery.provider-post"); }
    }

    private async Task CopyGalleryProviderPostAsync(GalleryEntry entry)
    {
        if (GalleryProviderPostUrl(entry) is not { } url) return;
        try
        {
            if (CopyProviderPageForTests != null) await CopyProviderPageForTests(url);
            else if (CopyTextForTests != null) await CopyTextForTests(url.AbsoluteUri);
            else if (Clipboard is { } clipboard) await clipboard.SetTextAsync(url.AbsoluteUri);
            else throw new InvalidOperationException("The clipboard is unavailable.");
            ShowNotification(Texts.T("booru.media.copied"), url.AbsoluteUri, NotificationType.Success, operation: "gallery.provider-post");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { ShowNotification(Texts.T("notification.error"), Texts.T("booru.media.copyFailed"), NotificationType.Warning, operation: "gallery.provider-post"); }
    }

    private async Task RunGalleryActionAsync(Func<Task> command, string? context = null)
    {
        try { await command(); }
        catch (OperationCanceledException) when (_isClosing) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (!_isClosing) ShowNotification(Texts.T("notification.error"), Texts.T("gallery.actionFailed", error.Message), NotificationType.Error, context: context, operation: "gallery.action"); }
    }

    private Task ToggleGalleryFavoriteAsync(GalleryEntry entry)
    {
        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        return SetGalleryFavoriteAsync(entry, !_favoriteChanges.Target(key, _session.IsFavorite(entry)));
    }

    // The archive's favourite value once a pending write lands: the pending target, else the saved state.
    private bool EffectiveArchiveFavorite(GalleryEntry entry) =>
        _favoriteChanges.Target(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset), _session.IsFavorite(entry));

    // The archive's explicit favourite write. A write that is pending (the gallery's, the Media page's) owns the persistence: this only updates its target.
    private async Task SetArchiveFavoriteAsync(GalleryEntry entry, bool selected)
    {
        if (_favoriteChanges.IsPending(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset))) await SetGalleryFavoriteAsync(entry, selected);
        else await _session.SetFavoriteAsync(entry, selected);
        RefreshGalleryFavorite();
    }

    private async Task SetGalleryFavoriteAsync(GalleryEntry entry, bool selected)
    {
        if (_isClosing) return; // New UI intents stop; already accepted sequences still drain.
        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        if (_favoriteChanges.IsPending(key))
        {
            // The original operation owns persistence, diagnostics and the session
            // admission lease. Repeats only update its desired value and await it.
            try { await _favoriteChanges.SetAsync(key, selected,
                _ => throw new InvalidOperationException("Pending favorite lost its owner."), () => { }); }
            catch (Exception error) when (error is not OutOfMemoryException) { }
            return;
        }
        long revision = _galleryAssociationsRevision;
        _archivePage?.ClearFavoriteError(key);
        // Hold one existing bounded session slot through ALL latest-intent writes.
        // BeginShutdown can cancel the engine immediately without losing an already
        // accepted M -> U queued behind the first persisted write.
        // The admission itself can be refused (the bounded slots are all taken); it belongs inside the same error handling.
        try
        {
            using var sequence = _session.AdmitFavoriteSequence(entry);
            await _favoriteChanges.SetAsync(key, selected,
                async desired => { await sequence.SetAsync(desired); }, RefreshGalleryFavorite);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Operation-owned: exactly once, even after navigation/gallery close.
            string context = entry.Key.Thread.Source + "/" + entry.Key.Thread.Board + "/"
                + entry.Key.Thread.Thread + "/" + entry.Asset.AssetId + "@" + revision;
            _feedback.Record(FeedbackCategory.Error, "gallery.favorite", context,
                error.Message, faultKey: "gallery.favorite");
            // A refused admission wrote nothing: say so in words the user can act on (the diagnostics line above is the raw cause).
            if (error is DesktopSessionBusyException && !_isClosing)
                ShowNotification(Texts.T("notification.error"), Texts.T("gallery.favorite.busy"), NotificationType.Warning,
                    context: entry.Key.ToString(), operation: "gallery.favorite.busy");
        }
    }

    private void RefreshGalleryFavorite()
    {
        RefreshInspectorMediaFavorites();
        RefreshGalleryFilmstripFlags();
        _archivePage?.RefreshArchiveFavoriteControls();
        if (_gallery != null && _galleryIndex >= 0 && _galleryIndex < _galleryEntries.Count)
        {
            GalleryEntry current = _galleryEntries[_galleryIndex];
            _gallery.SetFavorite(_session.IsFavorite(current),
                _favoriteChanges.IsPending(FavoriteAssetKey.From(current.Key.Thread, current.Asset)));
            // Persistence failures are recorded by their operation owner, not by the
            // currently displayed entry (which may have changed while saving).
        }
    }

    private async Task ShowGalleryDetailsAsync(GalleryEntry entry)
    {
        var origin = FocusManager?.GetFocusedElement() as Control;
        if (BooruMediaIdentity.TryGetPostKey(entry.Key.Thread, out var booruPost))
        {
            await ShowBooruMediaDetailsAsync(entry, booruPost, origin);
            return;
        }
        // Modals plan MD2: a read-only modal details dialog on the prompt step. The title stands in the title bar only,
        // and a lone Close button is left out: × at the top right and Escape close it.
        Window dialog = DialogWindow.Create(CommandCatalog.Label("thread.details"), DialogSize.S, modal: true, heightToContent: true);
        dialog.Name = "GalleryDetailsDialog";
        IReadOnlyList<DialogSections.FactGroup> details = ArchivePage.MediaDetailsGroups(
            entry.Key.Thread, entry.Asset, entry.AttachmentResolution?.Binding, entry.Post?.PostId);
        DialogWindow.Frame(dialog, DialogFrame.Build(header: null, DialogFrame.Body(ArchivePage.DetailsCard(details)), footer: null), modal: true);
        DialogEscape.Attach(dialog);
        await dialog.ShowDialog(this);
        if (origin?.IsEffectivelyVisible == true) origin.Focus();
    }
}

public partial class MainWindow
{
    internal BooruMediaDetailsDialog? BooruDetailsWindow { get; private set; }
    // Test seams: no browser is ever started and the clipboard is only touched when the shell has one.
    internal Func<Uri, Task>? OpenProviderPageForTests { get; set; }
    internal Func<Uri, Task>? CopyProviderPageForTests { get; set; }
    internal Func<string, Task>? CopyTextForTests { get; set; }
    internal Func<Task>? BeforeCopyFileForTests { get; set; }
    internal Func<string, Task>? CopyFileForTests { get; set; }

    // Context lines of the gallery panel for a downloaded provider medium: source, post and the provider's own rating.
    private IReadOnlyList<string>? BooruGalleryContext(GalleryEntry entry)
    {
        if (!BooruMediaIdentity.TryGetPostKey(entry.Key.Thread, out var identity) || !_session.AllowsLocalMediaThread(entry.Key.Thread)) return null;
        List<string> lines = new() { BooruText.SavedPostLabel(identity) };
        var catalog = _session.ReadBooruCatalog() ?? throw new InvalidDataException("The saved provider metadata could not be read.");
        if (BooruMediaProjection.Find(catalog, identity) is { } details)
        {
            lines.Add(Texts.T("booru.rating.badge", details.RatingKnown ? BooruMessages.Rating(details.Rating) : Texts.T("booru.field.absent")));
            if (details.Tags.Count > 0) lines.Add(Texts.Count("booru.media.gallery.tags", details.Tags.Count));
        }
        return lines;
    }

    // The same details for a downloaded provider medium from the media page and from the gallery. Local data only.
    private async Task ShowBooruMediaDetailsAsync(GalleryEntry entry, BooruPostKey identity, Control? origin)
    {
        bool Allowed() => !_isClosing && BooruMediaIdentity.TryGetPostKey(entry.Key.Thread, out var actual)
            && actual == identity && _session.AllowsLocalMediaThread(entry.Key.Thread);
        long generation = GalleryContentGeneration();
        if (!Allowed()) return;
        // Keep the destination chosen at open time. An installed-only source that finishes
        // starting while the dialog is open needs a fresh dialog and the active content choice.
        BooruWorkbenchServices? openedServices = CanOpenBooru ? _session.ActiveBooruServices.FirstOrDefault(services =>
            services.Search.ProviderId == identity.SourceId && services.Search.InstanceId == identity.InstanceId) : null;
        BooruDisabledSourceInfo? disabledServices = openedServices is null ? FindDisabledBooruSource(identity) : null;
        BooruMediaDetails? details = null;
        // Off the UI thread: a cold catalog cache parses the whole file once.
        try { if (await Task.Run(_session.ReadBooruCatalog) is { } catalog) details = BooruMediaProjection.Find(catalog, identity, localFilePresent: true); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { }
        if (!Allowed() || generation != GalleryContentGeneration()) return;
        string[] file =
        {
            entry.Asset.OriginalFileName ?? entry.Asset.RequestedFileName,
            MediaProvenanceText.LocalSize(entry.Asset.Length),
            "SHA-256: " + entry.Asset.Sha256
        };
        string provider = BooruText.ProviderDisplayName(identity, openedServices?.Search.ProviderName ?? disabledServices?.Source.Name);
        bool PromotionAllowed() => Allowed() && generation == GalleryContentGeneration();
        MediaTagSubject? subject = MediaTagSubjects.Of(entry);
        async Task<Func<CancellationToken, Task>?> Promote(Window owner, IReadOnlyList<BooruPostClaimTag> tags, CancellationToken token)
        {
            if (subject is null || !PromotionAllowed() || tags.Count == 0) return null;
            PrivateTagStoreSnapshot snapshot = _session.GetPublishedPrivateTagSnapshot().Snapshot
                ?? throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
            var inputs = tags.Select(tag => new TagRuleInput(tag.Name, subject,
                new TagRuleOrigin.Booru(tag.Category, DesktopSessionHost.HasExplicitBooruGeneral(identity)))).ToArray();
            TagRulePreview preview = await _session.PreviewTagPromotionAsync(inputs, snapshot.Revision, PromotionAllowed, token);
            if (!PromotionAllowed() || !owner.IsVisible || !await TagPromotionDialog.ConfirmAsync(owner, preview, snapshot,
                row => ($"{provider} · {identity.InstanceId}", row.Input.OriginalName + " · "
                    + BooruMessages.TagCategory(((TagRuleOrigin.Booru)row.Input.Origin).Category)), token)) return null;
            var result = await _session.ApplyTagPromotionAsync(preview, PromotionAllowed, token);
            return result.Undo is { } undo ? async ct => { await _session.UndoTagPromotionAsync(undo, PromotionAllowed, ct); } : null;
        }
        BooruMediaDetailsDialog dialog = new(identity.PostId, file, details,
            url => OpenProviderPageForTests?.Invoke(url) ?? ExternalLauncher.OpenAsync(url.AbsoluteUri),
            async url =>
            {
                if (CopyProviderPageForTests is { } seam) { await seam(url); return; }
                if (Clipboard == null) throw new InvalidOperationException("Clipboard is unavailable.");
                await Clipboard.SetTextAsync(url.AbsoluteUri);
            },
            async text =>
            {
                if (CopyTextForTests is { } seam) { await seam(text); return; }
                if (Clipboard == null) throw new InvalidOperationException("Clipboard is unavailable.");
                await Clipboard.SetTextAsync(text);
            },
            openedServices is not null ? query => UseAsBooruSearchForDialog(query, openedServices)
                : disabledServices is not null ? query => UseAsDisabledBooruSearchForDialog(query, identity, disabledServices)
                : null,
            openedServices is not null ? () => IsBooruSearchAvailable(openedServices)
                : disabledServices is not null ? () => disabledServices.Matches(FindDisabledBooruSource(identity))
                : null,
            async owner =>
            {
                if (disabledServices is null)
                {
                    if (!await EnsureBooruContentChoiceAsync(owner)) return false;
                }
                else if (!disabledServices.Matches(FindDisabledBooruSource(identity))) return false;
                if (!EnsureBooruPage(openDisabledBooru: disabledServices is not null) || _booruPage is not { } page) return false;
                await page.SearchTabsReady;
                return !_isClosing && ReferenceEquals(_booruPage, page) && owner.IsVisible;
             }, provider, Allowed, subject is null ? null : Promote);
        BooruDetailsWindow = dialog;
        try { await dialog.ShowDialog(this); }
        finally
        {
            BooruDetailsWindow = null;
            if (!_isClosing && origin?.IsEffectivelyVisible == true) origin.Focus();
        }
    }

    /// <summary>
    /// Live presentation/lifetime gate for a source-tag query opened from local media. The
    /// service reference is deliberately part of the gate: <see cref="UseAsBooruSearch"/>
    /// would otherwise resolve the current page and could feed a stale dialog into a new
    /// profile/plugin composition.
    /// </summary>
    private bool IsBooruSearchAvailable(BooruWorkbenchServices openedServices) =>
        !_isClosing && CanOpenBooru && _session.ActiveBooruServices.Contains(openedServices);

    private (bool Opened, int? Limit) UseAsBooruSearchForDialog(string query, BooruWorkbenchServices openedServices)
    {
        if (!IsBooruSearchAvailable(openedServices) || !EnsureBooruPage()) return default;
        if (!IsBooruSearchAvailable(openedServices) || _booruPage is not { } page
            || !page.Model.Sources.Contains(openedServices)) return default;

        return OpenMediaBooruSearchDraft(page, query, openedServices);
    }

    private (bool Opened, int? Limit) UseAsDisabledBooruSearchForDialog(string query, BooruPostKey identity, BooruDisabledSourceInfo disabled)
    {
        if (!_restoreCompleted || WorkspaceCommandBusy || _booruPage is not { } page
            || !page.HasSources(_session.ActiveBooruServices) || !disabled.Matches(FindDisabledBooruSource(identity))) return default;
        if (!page.View.TryShowDisabledSourceInNewTab(disabled, query, BooruInputMode.Tags, autoSubmitOnEnable: false))
            return (false, page.View.SearchTabs.CanAdd ? null : page.View.SearchTabs.Limit);
        if (!NavigateWorkspace(WorkspacePage.Booru)) return default;
        if (_gallery != null) CloseGallery(restoreOrigin: false);
        if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
        return (true, null);
    }

    private BooruDisabledSourceInfo? FindDisabledBooruSource(BooruPostKey identity) =>
        !_isClosing && CanOpenBooru
            ? BooruWorkbenchModel.FindInstalledInactiveSource(identity.SourceId, identity.InstanceId,
                _session.ActiveBooruServices, _session.GetInstalledBooruWorkbenchSources())
            : null;
}
