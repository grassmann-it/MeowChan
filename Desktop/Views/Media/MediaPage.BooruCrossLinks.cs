using MeowChan.Desktop;
using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

/// <summary>
/// Local-only bridge between the Danbooru workbench and the media library. The thread identity is part of
/// every lookup so a post number that merely occurs in another file name can never select the wrong tile.
/// </summary>
public sealed partial class MediaPage
{
    /// <summary>Exact saved-post identity used by the host and by the cross-link tests.</summary>
    internal static bool IsSavedBooruEntry(MediaLibraryEntry entry, string postId) =>
        IsSavedBooruEntry(entry, BooruPostKey.FromLegacy(BooruMediaIdentity.Source, postId));

    internal static bool IsSavedBooruEntry(MediaLibraryEntry entry, BooruPostKey identity) =>
        entry.Presence == MediaLibraryPresence.Present
        && entry.BooruIdentity == identity
        && entry.AssetId is { Length: > 0 }
        && entry.MediaId == BooruMediaKey.Original(identity).StorageId
        && entry.Variant == "original";

    internal enum BooruOriginalAvailability { Present, Missing, Unavailable }

    // A partial index may prove presence, never absence. Shared by admission and its pure contracts.
    internal static BooruOriginalAvailability SavedBooruOriginalAvailability(MediaLibrarySnapshot? snapshot, string postId)
        => SavedBooruOriginalAvailability(snapshot, BooruPostKey.FromLegacy(BooruMediaIdentity.Source, postId));

    internal static BooruOriginalAvailability SavedBooruOriginalAvailability(MediaLibrarySnapshot? snapshot, BooruPostKey identity)
    {
        if (snapshot == null) return BooruOriginalAvailability.Unavailable;
        if (snapshot.Entries.Any(entry => IsSavedBooruEntry(entry, identity))) return BooruOriginalAvailability.Present;
        return snapshot.Complete ? BooruOriginalAvailability.Missing : BooruOriginalAvailability.Unavailable;
    }

    /// <summary>
    /// Explicit reset-navigation to a local Danbooru original: only source and exact post/thread remain active.
    /// No catalog/provider request is made here; the host has already admitted the local post.
    /// </summary>
    internal Task<bool> ShowBooruPostAsync(string postId, Func<bool>? stillRequested = null, Action? cancelNotice = null) =>
        ShowBooruPostAsync(BooruPostKey.FromLegacy(BooruMediaIdentity.Source, postId), stillRequested, cancelNotice);

    internal async Task<bool> ShowBooruPostAsync(BooruPostKey identity, Func<bool>? stillRequested = null, Action? cancelNotice = null)
    {
        string postId = identity.PostId;
        bool Cancelled() { cancelNotice?.Invoke(); return false; }
        bool Failed()
        {
            ShowSelectionNote(Texts.T("booru.crossLinks.navigationFailed", postId));
            throw new InvalidOperationException("The local media index or exact media focus is unavailable.");
        }
        if (stillRequested?.Invoke() == false || _lifetime.IsCancellationRequested || !IsEffectivelyVisible) return Cancelled();
        ResourceId thread = BooruMediaIdentity.Thread(identity);
        if (!BooruMediaIdentity.IsBooruThread(thread)) return false;
        object run = new();
        _returnRun = run;
        Func<bool> interaction = CaptureBooruHandoffInteraction();
        bool Current() => ReferenceEquals(_returnRun, run) && interaction()
            && IsEffectivelyVisible && (stillRequested?.Invoke() ?? true);
        try
        {
            return await LandAsync().ConfigureAwait(true);
        }
        catch (Exception error) when (error is not OutOfMemoryException && !Current())
        {
            return Cancelled();
        }

        async Task<bool> LandAsync()
        {
            bool filtersApplied = false;
            while (Current())
            {
                Task build = BuildTask;
                bool alreadyPresent = !IndexActionsBlocked
                    && SavedBooruOriginalAvailability(_snapshot, identity) == BooruOriginalAvailability.Present;
                if (!alreadyPresent)
                {
                    await build.ConfigureAwait(true);
                    if (!Current()) break;
                    if (!ReferenceEquals(build, BuildTask) || _building != null) continue;
                }

                string missing = Texts.T("booru.crossLinks.missingLocal", postId);
                BooruOriginalAvailability available = SavedBooruOriginalAvailability(_snapshot, identity);
                if (available == BooruOriginalAvailability.Unavailable) return Failed();
                if (available == BooruOriginalAvailability.Missing)
                {
                    ShowSelectionNote(missing);
                    return false;
                }

                // Reset the transient query once. A replacement build presents the same exact thread.
                if (!filtersApplied)
                {
                    if (!ApplyBooruNavigationFilters(thread)) return Failed();
                    filtersApplied = true;
                    RenderTagOptions();
                    PresentEditedFilters();
                }

                Task present = PresentTask;
                int expected = PresentCount + (_presentPending ? 1 : 0);
                Func<bool> context = CaptureNavigationContext(run, awaitingPresent: true);
                bool Replaced() => !ReferenceEquals(build, BuildTask) || !ReferenceEquals(present, PresentTask)
                    || PresentCount > expected;
                if (!await AwaitPresentationAsync()) return false;
                if (Replaced()) continue;
                if (!context()) return Failed();

                ExactEntryFocusResult focused = await FocusExactEntryAsync(entry => IsSavedBooruEntry(entry, identity),
                    missing, run, stillRequested).ConfigureAwait(true);
                if (Current() && Replaced()) continue;
                if (!Current() || focused == ExactEntryFocusResult.Cancelled) return Cancelled();
                if (focused == ExactEntryFocusResult.Failed) return Failed();
                if (focused == ExactEntryFocusResult.Missing) return false;
                return SelectFocusedExactEntry(entry => IsSavedBooruEntry(entry, identity)) || Failed();
            }
            return Cancelled();
        }

        async Task<bool> AwaitPresentationAsync()
        {
            await PresentTask.ConfigureAwait(true);
            if (!Current()) return Cancelled();
            return true;
        }
    }

    // One atomic edit: no intermediate unfiltered presentation and no events with a half-reset query.
    private bool ApplyBooruNavigationFilters(ResourceId thread)
    {
        bool localizing = _localizing;
        _localizing = true;
        try
        {
            if (_snapshot?.Entries.Any(entry => entry.Thread.Source == thread.Source) != true) return false;
            // Replace the single source of truth first. Rendering any options against the old terms can
            // leave the source set to Danbooru but its board list/summary still tied to the previous source.
            SetAlbumScope(null);
            _terms.Clear();
            _terms.Add(MediaFilterTerm.InThread(thread));
            _terms.Add(MediaFilterTerm.Source(thread.Source));
            _threadTitle = null;
            _nameFilter.SetTextSilently(string.Empty);
            _textScope = MediaTextFields.All;
            _tagMode.SelectedIndex = 0;
            ClearQueryHint();
            SyncFilterControls();
            return true;
        }
        finally { _localizing = localizing; }
    }
}
