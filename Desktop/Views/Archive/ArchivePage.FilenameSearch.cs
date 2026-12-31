using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    // One reservation owns opening, the native modal, its real session drain and result navigation.
    // Cancellation invalidates permission immediately, but never releases a still-draining owner.
    private sealed class FilenameSearchOwner(Window window, Control surface, CancellationToken lifetime)
    {
        internal readonly Window Window = window;
        internal readonly Control Surface = surface;
        internal readonly CancellationTokenSource Cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        internal FilenameSearchDialog? Dialog;
    }
    private FilenameSearchOwner? _filenameSearchOwner;
    internal bool IsFilenameSearchOpen => _filenameSearchOwner != null;
    internal FilenameSearchDialog? FilenameSearchWindow => _filenameSearchOwner?.Dialog;
    internal Task FilenameSearchTask { get; private set; } = Task.CompletedTask;
    // Instance-only native-show boundary agreed with the host test authors. Production always
    // shows this real dialog; neither navigation nor the real session drain is replaceable.
    internal Func<FilenameSearchDialog, Window, Task<ArchiveFilenameHit?>>? FilenameSearchShowForTests { get; set; }

    private bool CanOpenFilenameSearch => !_ended && !_obscuredByGallery && _available && !_busy && _openReader != null
        && !IsReaderDialogOpen && !_savedSearchDialogOpen && !_transferPreviewOpening && _transferPreviewDialog == null
        && !_exportRunning && !_exportLoading && !_exportPicking && !_exportPickerOpen && !_exportResolving;

    // Page-level eligibility of the file name scope (both search fields share it); host smokes wait on it.
    internal bool FilenameSearchEligibleForTests => CanOpenFilenameSearch;

    private void UpdateFilenameSearchActions()
    {
        // AP2: the file name search has no own toolbar entry any more; the scope chip of the
        // archive field and of the reader find bar opens it (UpdateUnifiedSearch owns their state).
        UpdateUnifiedSearch();
        if (IsFilenameSearchOpen) CloseReaderBookmarks(restoreFocus: false);
        RefreshPostBookmarksButton();
    }

    // query: the text of the scoped search field. A non-empty query is searched as soon as the dialog opens;
    // null or empty opens the dialog idle, exactly like the former toolbar entry.
    internal Task OpenFilenameSearchAsync(Control? origin = null, string? query = null)
    {
        if (!CanOpenFilenameSearch) return Task.CompletedTask;
        Control surface = _largeReader ? ArchiveReaderPane : this;
        Window? window = (origin == null ? null : TopLevel.GetTopLevel(origin) as Window)
            ?? TopLevel.GetTopLevel(surface) as Window;
        if (window is not { IsVisible: true } || window.OwnedWindows.Any(child => child.IsVisible)
            || !surface.IsEffectivelyVisible
            || !ReferenceEquals(TopLevel.GetTopLevel(surface), window)) return Task.CompletedTask;
        CancelPendingGalleryOpen();
        var operation = new FilenameSearchOwner(window, surface, _lifetime.Token);
        _filenameSearchOwner = operation; // Synchronous, including before any injected Show await.
        _mediaSidebar?.InvalidateTagEditor();
        // A text find in the open thread is closed as before; the reader bar in the File name scope stays
        // open with its draft, so the search can be refined after a cancelled dialog (AP2).
        if (ReaderScope == MeowChan.Desktop.Controls.SearchScope.Text) CloseThreadFind();
        ++_readerFocusRequest;
        ++_readerInteractionRevision;
        CancelReaderMediaActivation();
        CancelReferences();
        UpdateActions();
        return FilenameSearchTask = RunFilenameSearchAsync(operation, query);
    }

    private bool FilenameSearchMayReturn(FilenameSearchOwner operation) =>
        ReferenceEquals(_filenameSearchOwner, operation) && !operation.Cancellation.IsCancellationRequested
        && !_ended && _available && !_savedSearchDialogOpen && operation.Window.IsVisible
        && !operation.Window.OwnedWindows.Any(child => child.IsVisible) && operation.Surface.IsEffectivelyVisible
        && ReferenceEquals(TopLevel.GetTopLevel(operation.Surface), operation.Window);

    private void InvalidateFilenameSearch()
    {
        if (_filenameSearchOwner is not { } operation) return;
        operation.Cancellation.Cancel();
        if (operation.Dialog is { } dialog)
        {
            // The operation's finally owns the actual join. Closing alone is not a drain.
            _ = dialog.TerminateAsync();
            if (dialog.IsVisible) dialog.Close();
        }
    }

    private async Task RunFilenameSearchAsync(FilenameSearchOwner operation, string? query)
    {
        Window window = operation.Window;
        Visual[] ancestors = operation.Surface.GetSelfAndVisualAncestors().ToArray();
        void Closing(object? sender, WindowClosingEventArgs e) => InvalidateFilenameSearch();
        void Detached(object? sender, VisualTreeAttachmentEventArgs e) => InvalidateFilenameSearch();
        void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty && !operation.Surface.IsEffectivelyVisible)
                InvalidateFilenameSearch();
        }
        window.Closing += Closing;
        operation.Surface.DetachedFromVisualTree += Detached;
        foreach (Visual ancestor in ancestors) ancestor.PropertyChanged += VisibilityChanged;
        try
        {
            if (!FilenameSearchMayReturn(operation)) return;
            var dialog = new FilenameSearchDialog(_openReader!, query, FilenameSearchPageSize,
                ReadFilenamePreviewsAsync, _ => CanShowArchiveDialogMedia,
                _thumbnailGate, ArchiveDialogFit?.Invoke(), ArchiveDialogVideo,
                (hit, token) => ReadArchiveDialogTitleAsync(hit.Thread, hit.CatalogThreadRevision, token));
            dialog.Stage.IsFavorite = EffectiveArchiveFavorite ?? IsArchiveFavorite;
            dialog.Stage.SetFavoriteAsync = SetArchiveFavoriteAsync;
            dialog.Stage.ToggleFavoriteAsync = ToggleArchiveFavoriteAsync;
            if (GetMediaRating is { } readRating)
                dialog.Stage.ReadRating = entry => readRating(MeowChan.Favorites.FavoriteAssetKey.From(entry.Key.Thread, entry.Asset));
            if (SetMediaRatingAsync is { } writeRating)
                dialog.Stage.WriteRatingAsync = (entry, rating) =>
                {
                    var key = MeowChan.Favorites.FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
                    return CanChangeMediaRating?.Invoke(key) == true && FilenameSearchMayReturn(operation)
                        ? writeRating(key, rating) : Task.CompletedTask;
                };
            dialog.Stage.EnableDecisions();
            using IDisposable? privacy = _archiveLocalPreview?.AttachTo(dialog);
            _postFilter.Changed += OnPreviewRulesChanged;
            _readerView.Changed += OnPreviewRulesChanged;
            void OnPreviewRulesChanged(object? sender, EventArgs e) => dialog.RefreshPreviewRules();
            operation.Dialog = dialog;
            ArchiveFilenameHit? selected;
            try
            {
                selected = FilenameSearchShowForTests is { } show
                    ? await show(dialog, window) : await dialog.ShowDialog<ArchiveFilenameHit?>(window);
            }
            finally
            {
                _postFilter.Changed -= OnPreviewRulesChanged;
                _readerView.Changed -= OnPreviewRulesChanged;
                await dialog.TerminateAsync();
                // Also covers a failed native Show; never release reservation before session drain.
                if (dialog.IsVisible) dialog.Close();
            }
            if (selected == null || !FilenameSearchMayReturn(operation)) return;
            await NavigateFilenameHitAsync(operation, selected);
        }
        catch (OperationCanceledException) when (operation.Cancellation.IsCancellationRequested) { }
        catch (Exception)
        {
            if (FilenameSearchMayReturn(operation)) Message(FilenameSearchCatalog.T("filename.search.failed"), true);
        }
        finally
        {
            window.Closing -= Closing;
            operation.Surface.DetachedFromVisualTree -= Detached;
            foreach (Visual ancestor in ancestors) ancestor.PropertyChanged -= VisibilityChanged;
            if (ReferenceEquals(_filenameSearchOwner, operation)) _filenameSearchOwner = null;
            operation.Cancellation.Dispose();
            if (!_ended) UpdateActions();
            // No delayed focus restoration: native modal ownership handles normal close, while
            // cancellation, workspace replacement and explicit navigation never focus an old origin.
        }
    }

    internal void RefreshArchiveDialogPreviewRules()
    {
        RefreshFavoritePreviewRules();
        FilenameSearchWindow?.RefreshPreviewRules();
    }

    private Task<GalleryEntry?[]> ReadFilenamePreviewsAsync(ImmutableArray<ArchiveFilenameHit> hits, CancellationToken token)
    {
        // Capture presentation rules on the UI thread, before catalog and manifest reads.
        if (!CanShowArchiveDialogMedia) return Task.FromResult(new GalleryEntry?[hits.Length]);
        var groups = hits.Select((hit, index) => (Hit: hit, Index: index)).GroupBy(row => row.Hit.Thread).ToArray();
        CompiledPostFilters filters = _postFilter.Filters;
        Func<ResourceId, bool>? allowsContent = SnapshotArchiveDialogContent?.Invoke();
        return Task.Run(async () =>
        {
            GalleryEntry?[] previews = new GalleryEntry?[hits.Length];
            if (groups.Length == 0) return previews;
            await using ArchiveReader reader = await _openReader!(token).ConfigureAwait(false);
            foreach (var group in groups)
            {
                token.ThrowIfCancellationRequested();
                if (allowsContent?.Invoke(group.Key) == false) continue;
                try
                {
                    if (await reader.ReadThreadAsync(group.Key, token).ConfigureAwait(false) is not { } thread
                        || thread.MediaDirectories.Count == 0) continue;
                    ReaderPostVerdict[]? verdicts = filters.AppliesTo(group.Key)
                        ? InspectorPostProjection.Classify(thread, filters, token) : null;
                    InspectorManifestSet manifests = await InspectorThreadReads.ReadManifestSetAsync(
                        thread.MediaDirectories, thread.ProfileDirectory, (directory, _, ct) => _openMedia(directory, ct), token)
                        .ConfigureAwait(false);
                    MediaAttachmentResolver.SnapshotSet resolver = new(manifests.Manifests, token);
                    foreach (var (hit, index) in group)
                    {
                        token.ThrowIfCancellationRequested();
                        int postIndex = thread.FindPostIndex(hit.Post);
                        if (!InspectorPostProjection.IsShown(verdicts, postIndex)) continue;
                        CapturedPost post = thread.Posts[postIndex];
                        CapturedAttachment? attachment = MatchFilenameAttachment(hit, post);
                        if (attachment == null || resolver.Resolve(hit.Thread, hit.Post, attachment) is not { } match
                            || !File.Exists(match.Asset.Path)) continue;
                        previews[index] = new GalleryEntry(new(hit.Thread, match.Snapshot.Directory, match.Asset.AssetId),
                            match.Snapshot, match.Asset, post, attachment, !match.Asset.IsCurrent, false)
                        {
                            AttachmentResolution = match, ThreadUrl = thread.Summary.Url
                        };
                    }
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                    or Microsoft.Data.Sqlite.SqliteException)
                {
                    Serilog.Log.Debug("Could not read one filename result's local media ({FailureType}).", error.GetType().Name);
                }
            }
            return previews;
        }, token);
    }

    internal static CapturedAttachment? MatchFilenameAttachment(ArchiveFilenameHit hit, CapturedPost post) =>
        post.PostId != hit.Post ? null : post.Attachments?.FirstOrDefault(attachment => attachment.Position == hit.Position
            && attachment.Variant == hit.Variant && attachment.OriginalFileName == hit.OriginalName
            && attachment.AttachmentRevisionKey == hit.AttachmentRevisionKey);

    private async Task NavigateFilenameHitAsync(FilenameSearchOwner operation, ArchiveFilenameHit hit)
    {
        ArchivedThreadView? view;
        await using (ArchiveReader reader = await _openReader!(operation.Cancellation.Token))
            view = await reader.ReadThreadAsync(hit.Thread, operation.Cancellation.Token);
        if (!FilenameSearchMayReturn(operation)) return;
        int index = ResolveFilenameHitPostIndex(view, hit);
        if (index < 0)
        {
            Message(Texts.T("readerGroups.unavailableLocally"), true);
            return; // No first-post fallback, selection mutation, gallery, or path/URL reconstruction.
        }
        await LoadThreadAsync(hit.Thread, true, view, null, operation);
        await AwaitProjectionAsync();
        if (FilenameSearchMayReturn(operation) && ReferenceEquals(_thread, view)) ShowPost(hit.Post, operation);
    }

    // One production validator, also exercised with real catalog snapshots by navigation tests.
    internal static int ResolveFilenameHitPostIndex(ArchivedThreadView? view, ArchiveFilenameHit? hit)
    {
        if (view == null || hit == null || view.Summary.Id != hit.Thread
            || view.Summary.Revision != hit.CatalogThreadRevision) return -1;
        int index = view.FindPostIndex(hit.Post);
        if (index < 0) return -1;
        CapturedPost post = view.GetPosts(index, 1).Single();
        // Deleted retained observations remain navigable, but never silently substitute a
        // different revision, attachment, source/board/thread, position, or deletion state.
        return post.IsDeleted == hit.PostIsDeleted
            && post.Attachments?.Any(attachment => attachment.Position == hit.Position
                && attachment.Variant == hit.Variant && attachment.OriginalFileName == hit.OriginalName
                && attachment.AttachmentRevisionKey == hit.AttachmentRevisionKey
                && attachment.IsDeleted == hit.AttachmentIsDeleted) == true ? index : -1;
    }

}
