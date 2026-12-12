using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

// The right-click tag popover of the media page, the reader attachments and the archive tiles (TP3). The page hands over the exact
// entry, the tile it opened on and the context of the suggestions; the shell resolves the file with the same rules as the tag
// dialog (a changed or unbound file is refused), owns the tag session and opens QuickTagPopover. "Advanced…" opens the former
// dialog for the same file; the popover's session is not reused there, the dialog reads the published tags itself.
public partial class MainWindow
{
    internal QuickTagPopover? MediaPageTagPopover { get; private set; }
    internal QuickTagPopover? ArchiveTagPopover { get; private set; }
    internal Func<GalleryEntry?, Task>? AfterMediaTagResolutionForTests { get; set; }

    /// <summary>The saved quick tag limits (TP5) and the panel's ranking adapter over <paramref name="context"/>, for every popover host.</summary>
    internal QuickTagPopoverOptions TagPopoverDefaults(TagContext context) =>
        QuickTagSettings.PopoverOptions(_config, context, QuickTagRecent, QuickTagStampSet) with
        { UnavailableDelayMs = _config.MediaUnavailableDelayMs, DelayBlockedReason = true };

    private QuickTagPopoverOptions PopoverOptions(TagContext context, Func<bool> isCurrent, bool restoreFocus, string name) => TagPopoverDefaults(context) with
    {
        ReadSourceTags = _session.ReadBooruCatalog,
        IsCurrent = isCurrent,
        RestoreFocus = restoreFocus,
        Name = name
    };

    private MediaColorLabelEditor? CreateMediaPopoverLabelEditor(MediaLibraryEntry indexed, Func<bool> scopeCurrent,
        CancellationToken token, bool showOccurrence)
    {
        if (MediaLibraryFilterEngine.AssetKey(indexed) is not { } key) return null;
        Func<bool> hostCurrent = CaptureMediaPageMenuGuard();
        bool Current() => !token.IsCancellationRequested && hostCurrent() && scopeCurrent();
        MediaColorLabelEditor editor = new("MediaTagPopoverColorLabel") { TargetName = showOccurrence ? indexed.Name ?? indexed.MediaId : null };
        bool known = false, writing = false;

        void Read()
        {
            string? color = null;
            try { color = _session.GetMediaLabel(key); known = true; }
            catch (Exception error) when (error is InvalidDataException or ObjectDisposedException) { known = false; }
            editor.Configure(() => known && Current(), known, color, WriteAsync);
        }

        async Task WriteAsync(string? color)
        {
            if (!known || writing || !Current()) return;
            writing = true;
            try
            {
                GalleryEntry? match = await MediaMenuIdentity.ResolveAsync(indexed, _session.OpenArchiveReaderAsync,
                    _session.OpenMediaManifestAsync, Current, token, _session.ReadBooruCatalog, _session.ReadManualImportCatalog,
                    decisionOnly: true);
                if (!Current()) return;
                if (match == null)
                {
                    ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Warning, operation: "media.label");
                    return;
                }
                await SetMediaLabelAsync(match, color, deferMediaPageRefresh: true, token: token);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                or Microsoft.Data.Sqlite.SqliteException)
            {
                if (Current()) ShowNotification(Texts.T("notification.error"),
                    MediaRatingText.FormatError(Texts.T("media.label.error.save"), error.Message), NotificationType.Error, operation: "media.label");
            }
            finally
            {
                writing = false;
                if (Current()) Read();
            }
        }

        Read();
        return editor;
    }

    private async Task OpenMediaLibraryTagPopoverAsync(MediaLibraryEntry indexed, Control anchor, TagContext context, Func<bool> presentationCurrent,
        RateAndTagRequest request)
    {
        Func<bool> hostCurrent = CaptureMediaPageMenuGuard();
        bool Current() => hostCurrent() && presentationCurrent();
        if (!Current() || _mediaTagDialogOpen) return;
        // Sidebar requests can be replaced while resolving. Only the one that reaches the UI owns the open flag.
        bool sidebar = request.SidebarToken.CanBeCanceled;
        Func<bool> personScope = _mediaPage!.CaptureMediaPersonScope(trackSelection: !sidebar);
        bool PersonCurrent() => hostCurrent() && personScope() && (!sidebar || Current());
        using CancellationTokenSource? popoverWrites = sidebar ? new() : null;
        using CancellationTokenSource labelLifetime = CancellationTokenSource.CreateLinkedTokenSource(request.SidebarToken);
        bool ownsDialog = !sidebar;
        if (ownsDialog) _mediaTagDialogOpen = true;
        Control? origin = FocusManager?.GetFocusedElement() as Control;
        NavigationMethod openMethod = WorkspaceFocusInput.ForTransfer(origin);
        QuickTagPopoverCloseReason reason = QuickTagPopoverCloseReason.Stale;
        GalleryEntry? match = null;
        MediaTagSession? session = null;
        QuickTagPopoverDecision? decision = null;
        // The open flag and the popover property end with the popover itself, not with this method's continuation: R pressed right after Esc ran before
        // the continuation and found the flag still set, so the second R did nothing (audit 16.11.2026).
        QuickTagPopover? shown = null;
        bool released = false;
        void Release()
        {
            if (released) return;
            released = true;
            if (shown != null && ReferenceEquals(MediaPageTagPopover, shown)) MediaPageTagPopover = null;
            if (ownsDialog) _mediaTagDialogOpen = false;
        }
        try
        {
            match = await MediaMenuIdentity.ResolveAsync(indexed, _session.OpenArchiveReaderAsync, _session.OpenMediaManifestAsync, Current,
                request.SidebarToken, _session.ReadBooruCatalog, _session.ReadManualImportCatalog);
            if (AfterMediaTagResolutionForTests is { } afterResolve) await afterResolve(match);
            if (!Current() || sidebar && _mediaTagDialogOpen) return;
            if (match == null)
            {
                ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Warning, operation: "media.tags");
                return;
            }
            ownsDialog = _mediaTagDialogOpen = true;
            GalleryMediaTagUnavailable unavailable = GalleryMediaTagUnavailable.InvalidIdentity;
            MediaTagSubject? target = request.TagsBlocked == null ? MediaTagSubjects.Of(match, out unavailable) : null;
            string label = match.Asset.OriginalFileName ?? Path.GetFileName(match.Asset.Path);
            decision = DecisionFor(new[] { match }, request.InitialFocus);
            // The popover gives the keyboard back at once (↑/↓ and R work right after Esc); the page places it again after it rebuilt its tiles.
            Func<bool>? labelCurrent = request.ColorLabelCurrent;
            bool EditorCurrent() => Current() && labelCurrent?.Invoke() == true;
            QuickTagPopoverOptions options = PopoverOptions(context, labelCurrent != null ? EditorCurrent : sidebar ? Current : hostCurrent,
                restoreFocus: true, "MediaTagPopover") with
            {
                Decision = decision, TooltipKeyContext = "media", FocusFallback = request.FocusFallback, OpenMethod = openMethod,
                PerformersAvailable = target != null, MetadataLifetime = request.SidebarToken, DockHeader = request.DockHeader,
                ReadTargetAsync = target == null ? null : async token =>
                {
                    await _session.WaitForPassiveMetadataAsync(token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    session = NewPopoverTagSession(target, Current, request.SidebarToken);
                    return QuickTagTarget.For(session);
                },
                ColorLabelEditor = labelCurrent == null ? null
                    : CreateMediaPopoverLabelEditor(indexed, labelCurrent, labelLifetime.Token, showOccurrence: false)
            };
            using QuickTagSession? quickSession = target == null ? null : options.NewSession(new GalleryTagUnavailableTarget(null));
            QuickTagPopover popover;
            if (quickSession == null)
            {
                // A medium that cannot be tagged (a Danbooru medium, no bound version) can still be rated: the stars and the reason as text.
                popover = QuickTagPopover.OpenBlocked(anchor, label, request.TagsBlocked
                    ?? MediaMenuReasons.Tags(unavailable, BooruMediaIdentity.IsBooruThread(match.Key.Thread)), options);
            }
            else
            {
                popover = QuickTagPopover.Open(anchor, quickSession, label, options);
            }
            origin = popover.Origin ?? origin;
            shown = popover;
            MediaPageTagPopover = popover;
            if (popoverWrites != null && popover.Surface is { } surface)
            {
                surface.WriteToken = popoverWrites.Token;
                popover.WhenClosed(popoverWrites.Cancel);
            }
            popover.WhenClosed(labelLifetime.Cancel);
            popover.WhenClosed(Release);
            reason = await popover.Result;
        }
        catch (OperationCanceledException) when (request.SidebarToken.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            if (Current()) ShowNotification(Texts.T("notification.error"), Texts.T("media.galleryFailed"), NotificationType.Error,
                operation: "media.tags");
        }
        finally
        {
            Release();
            // The page rebuilds its tiles after a change; it places the focus again (a tile that is gone gives it to the grid). A popover opened again in the
            // meantime (R right after Esc) keeps the focus.
            if (reason is not (QuickTagPopoverCloseReason.Advanced or QuickTagPopoverCloseReason.Performers) && !_isClosing)
            {
                bool changed = session?.Changed == true || decision?.HasChanged?.Invoke() == true;
                // A sidebar button survives the grid rebuild. The popover already returned focus to that button.
                Func<bool> restoreMenuFocus = sidebar ? static () => false : presentationCurrent;
                // The rebuild would detach the new popover's anchor: it waits until that one closed.
                if (changed && QuickTagPopover.Current is { } next) next.WhenClosed(() => { if (!_isClosing) RefreshMediaPageAfterMenuAction(origin, hostCurrent, restoreMenuFocus); });
                else if (changed) RefreshMediaPageAfterMenuAction(origin, hostCurrent, restoreMenuFocus);
                else if (!sidebar && QuickTagPopover.Current == null)
                    _mediaPage?.RestoreMediaMenuActionFocus(origin, () => hostCurrent() && QuickTagPopover.Current == null && !OwnedWindows.Any(window => window.IsVisible));
            }
        }
        if ((reason is QuickTagPopoverCloseReason.Advanced or QuickTagPopoverCloseReason.Performers) && !_isClosing && match != null)
        {
            bool performersOnly = reason == QuickTagPopoverCloseReason.Performers;
            if (performersOnly && !Current()) return;
            await EditMediaLibraryTagsForMenuAsync(indexed, sidebar ? Current : performersOnly ? PersonCurrent : () => true,
                match, origin, request.SidebarToken, performersOnly, PersonCurrent);
        }
    }

    private async Task OpenArchiveMediaTagPopoverAsync(GalleryEntry entry, Control anchor, TagContext context, Func<bool> isCurrent,
        RateAndTagRequest request)
    {
        if (_isClosing || _galleryTagDialogOpen || !isCurrent()) return;
        GalleryMediaTagUnavailable unavailable = GalleryMediaTagUnavailable.InvalidIdentity;
        MediaTagSubject? target = request.TagsBlocked == null ? MediaTagSubjects.Of(entry, out unavailable) : null;
        string label = entry.Asset.OriginalFileName ?? Path.GetFileName(entry.Asset.Path);
        QuickTagPopoverDecision? decision = DecisionFor(new[] { entry }, request.InitialFocus);
        MediaColorLabelEditor? colorLabel = request.ColorLabelCurrent is { } labelCurrent
            ? CreateArchivePopoverLabelEditor(entry, labelCurrent, request.SidebarToken) : null;
        string keyContext = request.SidebarToken.CanBeCanceled || colorLabel == null ? "reader" : "media";
        if (target == null)
        {
            // Not taggable (a Danbooru medium, a file shared by several posts): the stars stay, the reason is said as text.
            QuickTagPopover.OpenBlocked(anchor, label, request.TagsBlocked
                ?? MediaMenuReasons.Tags(unavailable, BooruMediaIdentity.IsBooruThread(entry.Key.Thread)),
                new QuickTagPopoverOptions { IsCurrent = isCurrent, Decision = decision, ColorLabelEditor = colorLabel,
                    TooltipKeyContext = keyContext, FocusFallback = request.FocusFallback, Placement = request.Placement, Step = request.Step, DockHeader = request.DockHeader, DockArea = request.DockArea,
                    FocusAfterAnchorShortcut = request.FocusAfterAnchorShortcut, MetadataLifetime = request.SidebarToken,
                    UnavailableDelayMs = _config.MediaUnavailableDelayMs, DelayBlockedReason = true });
            return;
        }
        _galleryTagDialogOpen = true;
        QuickTagPopoverCloseReason reason = QuickTagPopoverCloseReason.Stale;
        Control? origin = null;
        // As on the media page: the flag ends with the popover (R right after Esc or × opens it again), never with this method's continuation.
        QuickTagPopover? shown = null;
        bool released = false;
        void Release()
        {
            if (released) return;
            released = true;
            if (shown == null || ReferenceEquals(ArchiveTagPopover, shown)) ArchiveTagPopover = null;
            _galleryTagDialogOpen = false;
        }
        try
        {
            QuickTagPopoverOptions options = PopoverOptions(context, isCurrent, restoreFocus: true, "ArchiveTagPopover") with
            {
                Decision = decision, ColorLabelEditor = colorLabel, TooltipKeyContext = keyContext,
                FocusFallback = request.FocusFallback, Placement = request.Placement, PerformersAvailable = true, Step = request.Step,
                DockHeader = request.DockHeader, DockArea = request.DockArea, FocusAfterAnchorShortcut = request.FocusAfterAnchorShortcut,
                MetadataLifetime = request.SidebarToken,
                ReadTargetAsync = async token =>
                {
                    await _session.WaitForPassiveMetadataAsync(token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return QuickTagTarget.For(NewPopoverTagSession(target, isCurrent, request.SidebarToken));
                }
            };
            using QuickTagSession quickSession = options.NewSession(new GalleryTagUnavailableTarget(null));
            QuickTagPopover popover = QuickTagPopover.Open(anchor, quickSession, label, options);
            origin = popover.Origin;
            shown = popover;
            ArchiveTagPopover = popover;
            popover.WhenClosed(Release);
            reason = await popover.Result;
        }
        finally { Release(); }
        if ((reason is QuickTagPopoverCloseReason.Advanced or QuickTagPopoverCloseReason.Performers) && !_isClosing && isCurrent())
            await EditGalleryMediaTagsAsync(entry, origin, isCurrent, request.SidebarToken, reason == QuickTagPopoverCloseReason.Performers);
        if (!_isClosing && request.DockArea != null && isCurrent()) RefreshInspectorTags();
    }

    private MediaColorLabelEditor CreateArchivePopoverLabelEditor(GalleryEntry entry, Func<bool> current, CancellationToken token)
    {
        var editor = new MediaColorLabelEditor("ArchiveTagPopoverColorLabel");
        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        bool writing = false;
        Refresh();
        return editor;

        void Refresh()
        {
            try { editor.Configure(current, true, _session.GetMediaLabel(key), WriteAsync); }
            catch (Exception error) when (error is InvalidDataException or ObjectDisposedException or ArgumentException)
            { editor.Configure(current, false, null, null); }
        }

        async Task WriteAsync(string? value)
        {
            if (writing || !current()) return;
            writing = true;
            try { await SetMediaLabelAsync(key, value, deferMediaPageRefresh: true, token: token); }
            finally
            {
                writing = false;
                if (current() && editor.IsAttachedToVisualTree()) Refresh();
            }
        }
    }

    private MediaTagSession NewPopoverTagSession(MediaTagSubject target, Func<bool> current, CancellationToken sidebarToken)
    {
        // The popover writes through the same admitted services as the dialogs: the content boundary is checked
        // under the profile lease immediately before the tag write, so an open popover cannot outlive a tightening.
        MediaSelectionTagServices services = _session.SelectionTagServices(_session.AllowsLocalMediaSubjects);
        if (!sidebarToken.CanBeCanceled)
            return new(target, services.Load,
                (name, subject, token) => services.DefineAndSetMany(name, [subject], null, token),
                (tag, subject, assigned, token) => services.SetMany(tag, [subject], assigned, null, token));

        async Task<PrivateTagCommit> WriteAsync(CancellationToken token, Func<CancellationToken, Task<PrivateTagCommit>> write)
        {
            if (!current()) throw new OperationCanceledException();
            using CancellationTokenSource writeLifetime = CancellationTokenSource.CreateLinkedTokenSource(token, sidebarToken);
            return await write(writeLifetime.Token);
        }
        return new(target, services.Load,
            (name, subject, token) => WriteAsync(token, ct => services.DefineAndSetMany(name, [subject], null, ct)),
            (tag, subject, assigned, token) => WriteAsync(token, ct => services.SetMany(tag, [subject], assigned, null, ct)));
    }

    /// <summary>Closes tag surfaces that were opened for a medium whose content boundary may have changed.</summary>
    private void CloseMediaTagSurfaces()
    {
        MediaPageTagPopover?.Close(QuickTagPopoverCloseReason.Stale);
        ArchiveTagPopover?.Close(QuickTagPopoverCloseReason.Stale);
        MediaPageTagWindow?.CloseForLifetime();
        GalleryMediaTagWindow?.CloseForLifetime();
    }

    // The popover of a filmstrip tile's "Rate and tag…" in the gallery: the same popover as the archive's, on the filmstrip, for that tile's medium.
    private Task OpenGalleryTileRateAndTagAsync(GalleryEntry entry, Control anchor)
    {
        if (_isClosing || _gallery == null) return Task.CompletedTask;
        GalleryViewer gallery = _gallery;
        int mediaRequest = gallery.MediaRequestGeneration;
        TagContext context = QuickTagPopoverContext.ContextOf(entry, _galleryEntries, null);
        string? blocked = MediaTagSubjects.Of(entry, out GalleryMediaTagUnavailable reason) == null
            ? MediaMenuReasons.Tags(reason, BooruMediaIdentity.IsBooruThread(entry.Key.Thread)) : null;
        // Closed with the focus gone (the filmstrip tile was rebuilt): the gallery's picture takes it, as after its other popups.
        bool FocusGallery(NavigationMethod method)
        {
            if (_isClosing || !ReferenceEquals(_gallery, gallery)) return false;
            if (WorkspaceFocusInput.IsKeyboard(method)) gallery.FocusGallerySurface();
            else gallery.ReclaimGallerySurface();
            return true;
        }
        return OpenArchiveMediaTagPopoverAsync(entry, anchor, context,
            () => !_isClosing && !_gallerySuspended && ReferenceEquals(_gallery, gallery) && gallery.MediaRequestGeneration == mediaRequest,
            new RateAndTagRequest(TagsBlocked: blocked, FocusFallback: FocusGallery));
    }

    // ---- favourite and rating row of the popovers --------------------------------------------------------------------------------

    /// <summary>
    /// The favourite and stars row of a "Rate and tag" popover over these media (review 15.11.): one decision session over the frozen list, the
    /// same stores and favourites call as the toolbar star and the gallery's rows. The session is disposed with the popover. A rating the popover
    /// writes does not rebuild the pages under it (that would drop its anchor); <see cref="QuickTagPopoverDecision.Release"/> refreshes the archive and
    /// gallery after it closed, and the media page does so through <see cref="QuickTagPopoverDecision.HasChanged"/>.
    /// </summary>
    internal QuickTagPopoverDecision? DecisionFor(IReadOnlyList<GalleryEntry> targets, QuickTagInitialFocus initialFocus)
    {
        if (_isClosing || targets.Count == 0) return null;
        GalleryEntry[] frozen = targets.ToArray();
        return new ArchivePopoverDecision(this, frozen, initialFocus);
    }

    private sealed record ArchivePopoverDecision : QuickTagPopoverDecision, IDisposable
    {
        private readonly MainWindow _window;
        private readonly PopoverDecisionOwner _owner;
        private readonly GalleryDecisionSession _session;

        [SetsRequiredMembers]
        internal ArchivePopoverDecision(MainWindow window, GalleryEntry[] targets, QuickTagInitialFocus initialFocus)
        {
            _window = window;
            _owner = new(window);
            _session = new(_owner);
            View = () => _session.View(targets);
            ReadViewAsync = async token =>
            {
                await window._session.WaitForPassiveMetadataAsync(token).ConfigureAwait(false);
                return _session.View(targets, token);
            };
            UnavailableDelayMs = window._config.MediaUnavailableDelayMs;
            SetRating = value => _session.SetRatingAsync(targets, value);
            SetFavorite = selected => _session.SetFavoriteAsync(targets, selected);
            InitialFocus = initialFocus;
            HasChanged = () => _owner.Changed;
            Release = Dispose;
        }

        public void Dispose()
        {
            _session.Dispose();
            if (!_owner.Changed || _window._isClosing) return;
            _window._archivePage?.RefreshMediaRatings();
            _window.RefreshGalleryRating();
        }
    }

    /// <summary>
    /// The row for a media page selection: the rating of every selected medium by its identity, no favourite button (the page has no favourites call
    /// for several media). Media without a hashed identity are skipped; none readable shows the row as unavailable.
    /// </summary>
    internal QuickTagPopoverDecision? DecisionForMediaEntries(IReadOnlyList<MediaLibraryEntry> entries, QuickTagInitialFocus initialFocus) =>
        DecisionForMediaEntries(entries, initialFocus, default);

    internal QuickTagPopoverDecision? DecisionForMediaEntries(IReadOnlyList<MediaLibraryEntry> entries, QuickTagInitialFocus initialFocus,
        CancellationToken token)
    {
        if (_isClosing) return null;
        FavoriteAssetKey[] keys = entries.Where(entry => entry.Sha256 != null && entry.MediaId != null)
            .Select(entry => new FavoriteAssetKey(entry.Thread, entry.MediaId!, entry.Variant, entry.Sha256!.ToLowerInvariant())).Distinct().ToArray();
        bool changed = false;
        GalleryDecisionView View(CancellationToken cancellation)
        {
            if (_isClosing || keys.Length == 0) return GalleryDecisionView.Unavailable;
            try
            {
                int?[] values = new int?[keys.Length];
                for (int i = 0; i < keys.Length; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    values[i] = _session.GetMediaRating(keys[i]);
                }
                bool mixed = values.Distinct().Count() > 1;
                return new GalleryDecisionView(keys.Length, GalleryDecisionCoverage.None, mixed ? null : values[0], mixed, true);
            }
            catch (Exception error) when (error is InvalidDataException or ObjectDisposedException or ArgumentException) { return GalleryDecisionView.Unavailable; }
        }
        async Task SetRating(int? value)
        {
            foreach (FavoriteAssetKey key in keys)
            {
                if (token.IsCancellationRequested) break;
                if (_isClosing || !_ratingChanges.Add(key)) continue;
                try
                {
                    changed |= (await _session.SetMediaRatingAsync(key, value, token)).Changed;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
                {
                    if (!_isClosing) ShowNotification(Texts.T("notification.error"), MediaRatingText.FormatError(MediaRatingText.Catalog("media.rating.error.save"), error.Message),
                        NotificationType.Error, operation: "media.rating");
                    break;
                }
                finally { _ratingChanges.Remove(key); }
            }
        }
        return new QuickTagPopoverDecision
        {
            View = () => View(default), SetRating = SetRating, InitialFocus = initialFocus, HasChanged = () => changed,
            UnavailableDelayMs = _config.MediaUnavailableDelayMs,
            ReadViewAsync = async cancellation =>
            {
                await _session.WaitForPassiveMetadataAsync(cancellation).ConfigureAwait(false);
                return View(cancellation);
            }
        };
    }

    // What a popover's decision session reads and writes: the gallery panel's reads, the favourites call of the toolbar star, and the rating write
    // without the page refresh (a failed write is a notification; the session reads again to see what was stored).
    private sealed class PopoverDecisionOwner(MainWindow window) : IGalleryDecisionOwner
    {
        internal bool Changed { get; private set; }

        public GalleryDecisionState? Read(GalleryEntry entry)
        {
            if (window._isClosing) return null;
            FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
            return new GalleryDecisionState(window._favoriteChanges.Target(key, window._session.IsFavorite(entry)), window._session.GetMediaRating(key));
        }

        public async Task SetFavoriteAsync(GalleryEntry entry, bool selected, CancellationToken token)
        {
            await window.SetGalleryFavoriteAsync(entry, selected);
            Changed = true;
        }

        public async Task SetRatingAsync(GalleryEntry entry, int? value, CancellationToken token)
        {
            FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
            if (window._isClosing || !window._ratingChanges.Add(key)) return;
            try
            {
                await window._session.SetMediaRatingAsync(key, value, token);
                Changed = true;
            }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            {
                if (!window._isClosing) window.ShowNotification(Texts.T("notification.error"),
                    MediaRatingText.FormatError(MediaRatingText.Catalog("media.rating.error.save"), error.Message), NotificationType.Error, operation: "media.rating");
            }
            finally { window._ratingChanges.Remove(key); }
        }
    }
}
