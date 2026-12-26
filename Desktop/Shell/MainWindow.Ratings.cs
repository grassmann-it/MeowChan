using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Controls;
using MeowChan.Favorites;
using MeowChan.Gallery;

namespace MeowChan;
public partial class MainWindow
{
    private readonly HashSet<FavoriteAssetKey> _ratingChanges = new();
    private readonly Dictionary<FavoriteAssetKey, string> _ratingErrors = new();
    private bool _ratingManagerOpen;
    private Action? _refreshRatingsManagerBoundary;
    private Task SetMediaRatingAsync(FavoriteAssetKey key, int? value) =>
        SetMediaRatingAsync(key, value, confirmInStatusLine: true);

    private async Task SetMediaRatingAsync(FavoriteAssetKey key, int? value, bool confirmInStatusLine)
    {
        if (!_ratingChanges.Add(key)) return;
        _ratingErrors.Remove(key); RefreshGalleryRating();
        try
        {
            await _session.SetMediaRatingAsync(key, value);
            if (_isClosing) return;
            _archivePage?.RefreshMediaRatings();
            RefreshGalleryRating();
            if (confirmInStatusLine) ConfirmGalleryRatingSaved(key);
        }
        catch (Exception error) { _ratingErrors[key] = error.Message; throw; }
        finally { _ratingChanges.Remove(key); if (!_isClosing) RefreshGalleryRating(); }
    }
    // The colour label of a medium (keys 6 to 9): written like a rating, then the gallery's info line and the media page's tiles follow.
    private Task SetMediaLabelAsync(GalleryEntry entry, string? color, bool deferMediaPageRefresh = false,
        System.Threading.CancellationToken token = default) =>
        SetMediaLabelAsync(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset), color, deferMediaPageRefresh, token);

    private async Task SetMediaLabelAsync(FavoriteAssetKey key, string? color, bool deferMediaPageRefresh = false,
        System.Threading.CancellationToken token = default) =>
        await SetMediaLabelCoreAsync(key, color, deferMediaPageRefresh, token);

    // False only when the write failed (the error is already shown); an unchanged label or a closing window is no failure.
    private async Task<bool> SetMediaLabelCoreAsync(FavoriteAssetKey key, string? color, bool deferMediaPageRefresh = false,
        System.Threading.CancellationToken token = default)
    {
        if (_isClosing) return true;
        try
        {
            var commit = await _session.SetMediaLabelAsync(key, color, token);
            if (_isClosing || !commit.Changed) return true;
            RefreshGalleryRating();
            // Refreshing sidebar metadata can end a live editor's write lifetime.
            void RefreshLabel()
            {
                if (_isClosing) return;
                RefreshInspectorTags();
                _archivePage?.RefreshMediaSidebarDecisions();
                RefreshMediaPageUserData();
            }
            if (deferMediaPageRefresh && QuickTagPopover.Current is { } popover)
                popover.WhenClosed(RefreshLabel);
            else RefreshLabel();
            return true;
        }
        catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
        {
            if (!_isClosing) ShowNotification(Texts.T("notification.error"), MediaRatingText.FormatError(Texts.T("media.label.error.save"), error.Message),
                NotificationType.Error, operation: "media.label");
            return false;
        }
    }
    private Task SetGalleryLabelAsync(GalleryEntry entry, string? color) => SetMediaLabelAsync(entry, color);
    private async Task SetGalleryRatingAsync(GalleryEntry entry, int? value, bool confirmInStatusLine = true)
    {
        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        try { await SetMediaRatingAsync(key, value, confirmInStatusLine); }
        catch (Exception)
        {
            if (_gallery != null && _galleryIndex >= 0 && _galleryIndex < _galleryEntries.Count
                && FavoriteAssetKey.From(_galleryEntries[_galleryIndex].Key.Thread, _galleryEntries[_galleryIndex].Asset) == key)
                RefreshGalleryRating();
        }
    }
    private void ConfirmGalleryRatingSaved(FavoriteAssetKey key)
    {
        if (_gallery == null || _galleryIndex < 0 || _galleryIndex >= _galleryEntries.Count) return;
        GalleryEntry entry = _galleryEntries[_galleryIndex];
        if (FavoriteAssetKey.From(entry.Key.Thread, entry.Asset) == key) _gallery.ConfirmRatingSaved();
    }
    private void RefreshGalleryRating()
    {
        RefreshGalleryFilmstripFlags(); // the filmstrip's flags follow a favourite or rating the gallery just changed
        _gallery?.RefreshGalleryRatingWrite();
        if (!_gallerySuspended) _gallery?.RefreshMediaDetails();
    }

    private (bool Pending, string? WriteError) GalleryRatingWriteState(GalleryEntry entry)
    {
        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        return (_ratingChanges.Contains(key), _ratingErrors.GetValueOrDefault(key));
    }
    // The media page's rating menu (the stars, "Remove rating" and R): the dialog used to show a failed write, so it is a notification now.
    private async Task RateMediaPageEntryAsync(GalleryEntry entry, int? value)
    {
        if (_isClosing) return;
        try { await SetMediaRatingAsync(FavoriteAssetKey.From(entry.Key.Thread, entry.Asset), value); }
        catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
        {
            if (!_isClosing) ShowNotification(Texts.T("notification.error"), MediaRatingText.FormatError(MediaRatingText.Catalog("media.rating.error.save"), error.Message),
                NotificationType.Error, operation: "media.rating");
        }
    }
    private async Task ManageMediaRatingsAsync(Window owner)
    {
        if (_isClosing || _ratingManagerOpen) return;
        _ratingManagerOpen = true;
        Control? origin = owner.FocusManager?.GetFocusedElement() as Control;
        try
        {
            using MediaRatingsManagerDialog dialog = new(_session);
            _refreshRatingsManagerBoundary = dialog.RefreshContentBoundary;
            try { await dialog.ShowDialog(owner); }
            finally { _refreshRatingsManagerBoundary = null; }
        }
        finally
        {
            _ratingManagerOpen = false;
            if (!_isClosing)
            {
                _archivePage?.RefreshMediaRatings();
                RefreshGalleryRating();
                RefreshMediaPageUserData();
                if (origin?.IsEffectivelyVisible == true) origin.Focus();
            }
        }
    }
}
