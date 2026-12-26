using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

// Own media tags from the gallery. The target (bound version or loose local file) is resolved once from the
// exact entry by the shared resolver and frozen in the session; gallery navigation while the panel or the dialog is
// open cannot redirect a change: the panel gets a new frozen target per shown medium.
// "Tags" opens the quick tag panel in the gallery (GalleryViewer.TagPanel.cs); the full dialog stays behind "Advanced…".
public partial class MainWindow
{
    private bool _galleryTagDialogOpen;
    private GalleryTagPanelOwner? _galleryTagPanelOwner;
    // Tags used in this window's session, for the "recently used" suggestions of the panel (kept while the panel closes and reopens).
    private TagRecentList? _quickTagRecent;
    private TagRecentList QuickTagRecent => _quickTagRecent ??= QuickTagSettings.NewRecentList(_config);
    // The one stamp set of this profile (PT5): the gallery panel and every tag popover share it, and each change is saved at once.
    // The general/ungrouped stamp stays in Config.TagStamp. A named queue walk supplies its own live stamp from tag-queue.json.
    private QuickTagStamp? _quickTagStamp;
    internal QuickTagStamp QuickTagStampSet
    {
        get
        {
            if (_quickTagStamp != null) return _quickTagStamp;
            _quickTagStamp = TaggingSettings.StampOptions(_config).CreateStamp(_config.TagStamp);
            _quickTagStamp.Changed += OnQuickTagStampChanged;
            return _quickTagStamp;
        }
    }

    // The stamp size is a setting (Config.TagStampSize, PT7): saving the settings shortens or lengthens the live stamp at once.
    private void ApplyTaggingPreferences()
    {
        if (_quickTagStamp != null) _quickTagStamp.Capacity = _config.TagStampSize;
    }

    private async void OnQuickTagStampChanged()
    {
        if (_quickTagStamp == null || _isClosing) return;
        string[] names = _quickTagStamp.ToNames().ToArray();
        _config.TagStamp = names;
        try { await _session.SaveViewPreferencesAsync(config => config.TagStamp = (string[])names.Clone()); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Serilog.Log.Warning(error, "Could not save the tag stamp.");
            if (!_isClosing) ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", UserFacingError.Describe(error)),
                Avalonia.Controls.Notifications.NotificationType.Error, context: "gallery", operation: "preferences.tag-stamp");
        }
    }
    internal MediaTagDialog? GalleryMediaTagWindow { get; private set; }

    // K in the tagging mode: the walk's start choice is a direct view preference (Config.TaggingCardsDefault); the live copy changes at once.
    private void SaveTaggingCardsActive(bool active)
    {
        if (_isClosing) return;
        _config.TaggingCardsDefault = active;
        _ = SaveTaggingCardsActiveAsync(active);
    }

    private async Task SaveTaggingCardsActiveAsync(bool active)
    {
        try { await _session.SaveViewPreferencesAsync(config => config.TaggingCardsDefault = active); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_isClosing) ShowNotification(Texts.T("notification.error"), Texts.T("preferences.failed", UserFacingError.Describe(error)),
                Avalonia.Controls.Notifications.NotificationType.Error, context: "gallery", operation: "preferences.tagging-cards");
        }
    }

    private void OpenGalleryTagPanel()
    {
        if (_isClosing || _gallery == null) return;
        _gallery.ShowTagPanel(_galleryTagPanelOwner ??= new GalleryTagPanelOwner(this));
    }

    private async Task ShowGalleryTagInMediaAsync(TagId tag)
    {
        if (_isClosing) return;
        CloseGallery(restoreOrigin: false);
        if (_selectedPage == WorkspacePage.Archive) CloseLargeReader(restoreOrigin: false);
        if (!NavigateWorkspace(WorkspacePage.Media) || _mediaPage is not { } page) return;
        await page.ActivateAsync();
        if (!_isClosing && _selectedPage == WorkspacePage.Media && ReferenceEquals(page, _mediaPage))
            page.FilterToTag(tag.Value);
    }

    internal void FilterFromOwnedTag(TagId tag) => OpenActions.Start(() => ShowGalleryTagInMediaAsync(tag), "tags.filter-include");

    private ContextMenuBuilder BuildSidebarTagMenu(Control chip, string name)
    {
        PrivateTagDefinition? definition = _session.GetPublishedPrivateTagSnapshot().Snapshot?.Resolve(name, out _);
        ContextMenuBuilder menu = OwnTagChipMenu.IdentityActions(chip, name, definition?.Id, FilterFromOwnedTag);
        if (definition == null) return menu;
        QuickTagStamp stamp = QuickTagStampSet;
        bool included = stamp.Contains(definition.Name);
        string id = included ? "tags.quick.stamp.menuRemove" : "tags.quick.stamp.menuAdd";
        return menu.Section().Item(id, Texts.T(id), () =>
        {
            if (included) stamp.Remove(definition.Name);
            else stamp.Add(definition.Name);
        }, included || !stamp.IsFull, Texts.T("tags.quick.stamp.full", stamp.Capacity), icon: included ? "minus" : "plus");
    }

    // What the gallery tag panel needs from the window: the frozen targets, the list, limits and the full dialog.
    private sealed class GalleryTagPanelOwner(MainWindow window) : IGalleryTagPanelOwner, IGalleryDecisionOwner, ITaggingCardsOwner
    {
        // Favorite and rating of a medium (PT6): the same stores, queues and error paths as the toolbar star and the rating keys. A pending
        // favorite write counts as its target value. Unreadable stores answer null (the row says so); the session reads again after every
        // write, so a failure the toolbar path already reported leaves no step.
        public GalleryDecisionState? Read(GalleryEntry entry)
        {
            if (window._isClosing) return null;
            FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
            int? rating = window._session.GetMediaRating(key);
            bool favorite = window._favoriteChanges.Target(key, window._session.IsFavorite(entry));
            return new GalleryDecisionState(favorite, rating);
        }

        public Task SetFavoriteAsync(GalleryEntry entry, bool selected, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return window.SetGalleryFavoriteAsync(entry, selected);
        }

        public Task SetRatingAsync(GalleryEntry entry, int? value, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return window.SetGalleryRatingAsync(entry, value, confirmInStatusLine: false);
        }

        public IQuickTagTarget? OpenTarget(GalleryEntry entry, out string? unavailableReason)
        {
            if (window._gallery is { } viewer && viewer.TryGetTagReadBlock(entry, out unavailableReason)) return null;
            MediaTagSubject? subject = MediaTagSubjects.Of(entry, out GalleryMediaTagUnavailable reason);
            if (subject == null)
            {
                unavailableReason = MediaMenuReasons.Tags(reason, BooruMediaIdentity.IsBooruThread(entry.Key.Thread));
                return null;
            }
            PrivateTagLoadSnapshot loaded = window._session.GetPublishedPrivateTagSnapshot();
            if (loaded.State != PrivateTagLoadState.Ready || loaded.Snapshot == null)
            {
                unavailableReason = Texts.T("tags.unavailable");
                return null;
            }
            unavailableReason = null;
            MediaSelectionTagServices services = window._session.SelectionTagServices(window._session.AllowsLocalMediaSubjects);
            int galleryRequest = window._galleryRequest;
            // Non-Booru threads have no rating ceiling. The gallery identity still has to match at completion.
            Func<bool>? allows = BooruMediaIdentity.IsBooruThread(entry.Key.Thread)
                ? () => window._session.AllowsLocalMediaSubjects([subject]) : null;
            MediaTagSession.PreparedTags? prepared = window._gallery?.PreparedTagsFor(entry);
            if (!ReferenceEquals(prepared?.Snapshot, loaded.Snapshot)) prepared = null;
            return QuickTagTarget.For(new MediaTagSession(subject, services.Load,
                (name, target, token) => services.DefineAndSetMany(name, [target], null, token),
                (tag, target, assigned, token) => services.SetMany(tag, [target], assigned, null, token), prepared),
                () => CaptureCompletion(galleryRequest, entry.EntryKey, allows));
        }

        public MediaTagSubject? SubjectOf(GalleryEntry entry, out string? unavailableReason)
        {
            MediaTagSubject? subject = MediaTagSubjects.Of(entry, out GalleryMediaTagUnavailable reason);
            unavailableReason = subject == null ? MediaMenuReasons.Tags(reason, BooruMediaIdentity.IsBooruThread(entry.Key.Thread)) : null;
            return subject;
        }

        // The marked media as one selection: one admitted write for all of them, bound to the revision the panel shows (the same
        // services as "Tag the selection" on the media page).
        public IQuickTagTarget? OpenSelectionTarget(IReadOnlyList<MediaTagSubject> subjects, out string? unavailableReason,
            Func<IReadOnlyList<MediaTagSubject>, bool>? allowsWrite = null)
        {
            PrivateTagLoadSnapshot loaded = window._session.GetPublishedPrivateTagSnapshot();
            if (loaded.State != PrivateTagLoadState.Ready || loaded.Snapshot == null)
            {
                unavailableReason = Texts.T("tags.unavailable");
                return null;
            }
            unavailableReason = null;
            allowsWrite ??= window._session.AllowsLocalMediaSubjects;
            MediaSelectionTagServices services = window._session.SelectionTagServices(allowsWrite);
            MediaSelectionTagSession selection = MediaSelectionTagSession.ForSubjects(subjects, services);
            int galleryRequest = window._galleryRequest;
            return QuickTagTarget.For(selection, () =>
            {
                IReadOnlyList<MediaTagSubject> scope = selection.Subjects();
                return CaptureCompletion(galleryRequest, window._gallery?.CurrentEntry?.EntryKey, () => allowsWrite(scope));
            });
        }

        private StampCompletionCheck CaptureCompletion(int galleryRequest, GalleryEntryKey? shown, Func<bool>? allows)
        {
            // A marked target survives paging. Bind the report to the medium shown at the click as well as the frozen write scope.
            int? mediaRequest = window._gallery?.MediaRequestGeneration;
            return CheckAsync;

            async ValueTask<bool?> CheckAsync(CancellationToken token)
            {
                bool Current() => !token.IsCancellationRequested && !window._isClosing && !window._gallerySuspended
                    && galleryRequest == window._galleryRequest && mediaRequest == window._gallery?.MediaRequestGeneration
                    && shown != null && window._galleryEntries.ElementAtOrDefault(window._galleryIndex)?.EntryKey == shown;
                try
                {
                    while (Current())
                    {
                        if (allows == null) return true;
                        long generation = window.GalleryContentGeneration();
                        bool admitted = await Task.Run(allows);
                        if (Current() && generation == window.GalleryContentGeneration()) return admitted;
                    }
                    return null;
                }
                catch (ObjectDisposedException) when (!Current()) { return null; }
            }
        }

        public IReadOnlyList<GalleryEntry> Entries => window._galleryEntries;

        public GalleryTagPanelPosition? Position => window.GalleryListPosition();
        public GalleryTagPanelPosition? CounterPosition => window.CurrentGalleryPosition();

        public TagRecentList Recent => window.QuickTagRecent;
        // Legacy source seam retained for free-gallery callers: public QuickTagStamp? Stamp => window.QuickTagStampSet;
        public QuickTagStamp? Stamp => window.ActiveGalleryStamp;

        // New panels use the saved profile limits (TP5, MarkedMediaLimit included); an open panel retains its undo history and current operation.
        public QuickTagOptions Options => QuickTagSettings.SurfaceOptions(window._config);
        public TagContextOptions ContextOptions => QuickTagSettings.ContextOptions(window._config);

        public PrivateTagStoreSnapshot? ReadOwnTags() =>
            window._session.GetPublishedPrivateTagSnapshot() is { State: PrivateTagLoadState.Ready } loaded ? loaded.Snapshot : null;

        public BooruCatalogSnapshot? ReadSourceTags() => window._session.ReadBooruCatalog();

        public GalleryThreadTagModel OpenThreadTags(ResourceId thread, Func<bool> allowsWrite, CancellationToken writeToken) =>
            new(thread, window._session.GetPublishedPrivateTagSnapshot,
                (name, token) => window._session.DefineAndSetGalleryThreadTagAsync(thread, name, allowsWrite, token),
                (tag, token) => window._session.RemoveGalleryThreadTagAsync(thread, tag, allowsWrite, token), writeToken);

        public int ThreadTagCount(ResourceId thread) =>
            window._session.GetPublishedPrivateTagSnapshot().Snapshot?.TagsOf(thread).Count ?? 0;

        public void OpenAdvanced(GalleryEntry entry) =>
            _ = window.RunGalleryActionAsync(() => window.EditGalleryMediaTagsAsync(entry), entry.Key.ToString());

        // The card mode of the tagging mode (PT4): the cards and the start choice come from the settings; K saves the choice.
        public TaggingCardSettings Cards => TaggingCardSettings.FromConfig(window._config);
        public void SaveCardsActive(bool active) => window.SaveTaggingCardsActive(active);
    }

    private void RefreshGalleryMediaTags()
    {
        RefreshGalleryFilmstripFlags();
        if (!_gallerySuspended) _gallery?.RefreshMediaDetails();
    }

    private async Task<GalleryMediaDetails> ReadGalleryMediaDetailsAsync(GalleryEntry entry, CancellationToken token)
    {
        await _session.WaitForPassiveMetadataAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        int? rating = null;
        string? label = null;
        bool ratingKnown = false;
        try
        {
            rating = _session.GetMediaRating(key);
            label = _session.GetMediaLabel(key);
            ratingKnown = true;
        }
        catch (Exception error) when (error is System.IO.InvalidDataException or ObjectDisposedException or ArgumentException)
        {
            Serilog.Log.Debug(error, "Could not read gallery ratings");
        }

        token.ThrowIfCancellationRequested();
        MediaTagSubject? subject = MediaTagSubjects.Of(entry, out GalleryMediaTagUnavailable reason);
        string? tagsBlocked = subject == null ? MediaMenuReasons.Tags(reason, BooruMediaIdentity.IsBooruThread(entry.Key.Thread)) : null;
        MediaTagSession.PreparedTags? prepared = subject != null && _session.GetPublishedPrivateTagSnapshot().Snapshot is { } snapshot
            ? MediaTagSession.Prepare(subject, snapshot) : null;
        string[]? tags = prepared?.Assigned.Select(tag => tag.Name.Display).ToArray();

        token.ThrowIfCancellationRequested();
        IReadOnlyList<string>? provider = null;
        bool providerKnown = true;
        if (entry.Post == null && BooruMediaIdentity.IsBooruThread(entry.Key.Thread))
        {
            try { provider = BooruGalleryContext(entry); }
            catch (Exception error) when (error is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException)
            {
                providerKnown = false;
                Serilog.Log.Debug(error, "Could not read gallery provider metadata");
            }
        }
        return new(rating, label, ratingKnown, tags, tagsBlocked, provider, providerKnown, prepared);
    }

    private async Task EditGalleryMediaTagsAsync(GalleryEntry entry, Control? returnTo = null,
        Func<bool>? current = null, CancellationToken sidebarToken = default, bool performersOnly = false)
    {
        if (_isClosing || _galleryTagDialogOpen || sidebarToken.IsCancellationRequested || current?.Invoke() == false) return;
        MediaTagSubject? target = MediaTagSubjects.Of(entry, out _);
        if (target == null) { RefreshGalleryMediaTags(); return; }
        Control? origin = returnTo ?? FocusManager?.GetFocusedElement() as Control;
        _galleryTagDialogOpen = true;
        try
        {
            string label = entry.Asset.OriginalFileName ?? System.IO.Path.GetFileName(entry.Asset.Path);
            bool Current() => !_isClosing && !sidebarToken.IsCancellationRequested && current?.Invoke() != false;
            MediaPersonEditorRow personRow = MediaPersonEditor.RowOf(entry, target, label);
            Task ShowPerformers(Window owner) => MediaPersonEditor.ShowAsync(owner, _session, [personRow], Current, sidebarToken, showOccurrences: false);
            if (performersOnly) { await ShowPerformers(this); return; }

            MediaTagSession session = NewPopoverTagSession(target, Current, sidebarToken);
            using MediaTagDialog dialog = new(session, label, _session.ReadBooruCatalog, ShowPerformers);
            GalleryMediaTagWindow = dialog;
            Task shown = dialog.ShowDialog(this);
            using CancellationTokenRegistration registration = sidebarToken.Register(() =>
            {
                // Release the shell from the modal dialog before the new surface takes focus.
                if (Dispatcher.UIThread.CheckAccess()) dialog.CloseForLifetime();
                else Dispatcher.UIThread.Post(dialog.CloseForLifetime);
            });
            await shown;
        }
        finally
        {
            GalleryMediaTagWindow = null;
            _galleryTagDialogOpen = false;
            if (!_isClosing)
            {
                // Media tags protect threads from cleanup and appear on the archive page.
                RefreshGalleryMediaTags();
                _gallery?.ReloadTagPanel(); // the panel shows what the dialog changed
                // A19: a tags action the view keeps under More returns focus to More, not to the closed menu's hidden row.
                Control? back = _gallery?.FocusReturnTarget(origin, "media.tags.edit") ?? origin;
                if (!sidebarToken.IsCancellationRequested && current?.Invoke() != false && back?.IsEffectivelyVisible == true) back.Focus();
            }
        }
    }
}
