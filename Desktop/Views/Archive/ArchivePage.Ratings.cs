using MeowChan.Desktop.WorkViews;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Favorites;

namespace MeowChan;
public partial class ArchivePage
{
    internal Func<FavoriteAssetKey, int?>? GetMediaRating { get; set; }
    private int _mediaRatingFilter;
    private string? _mediaRatingError;
    private long _mediaRatingRevision;
    private static ArchiveRatingSnapshot ReadMediaRatings(MediaViewInput input, CancellationToken token)
    {
        if (input.Thread == null || input.ReadRating == null || input.Rows.Count == 0) return ArchiveRatingSnapshot.Empty;
        Dictionary<ArchiveAssetRow, int> values = new(ReferenceEqualityComparer.Instance);
        try
        {
            foreach (ArchiveAssetRow row in input.Rows)
            {
                token.ThrowIfCancellationRequested();
                if (input.ReadRating(FavoriteAssetKey.From(input.Thread, row.Asset)) is int rating) values.Add(row, rating);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
        {
            return new(ArchiveRatingSnapshot.Empty.Values, error.Message);
        }
        return new(values, null);
    }

    private void PublishMediaRatings(ArchiveRatingSnapshot ratings)
    {
        if (_assets is ArchiveAssetInventory inventory)
        {
            ArchiveRatingSnapshot previous = inventory.Ratings.Snapshot;
            if (!ReferenceEquals(previous, ratings))
            {
                inventory.Ratings.Snapshot = ratings;
                foreach (DataGridRow container in ArchiveMediaGrid.GetVisualDescendants().OfType<DataGridRow>())
                    if (container.DataContext is ArchiveAssetRow row && (previous.Error != ratings.Error || previous.For(row) != ratings.For(row)))
                        row.NotifyRatingChanged();
            }
        }
        else foreach (ArchiveAssetRow row in _assets) row.UpdateRating(ratings.For(row), ratings.Error != null);
        _mediaRatingError = ratings.Error;
        ComboBox filter = ArchiveRatingFilter;
        filter.IsEnabled = _mediaRatingError == null && GetMediaRating != null;
        ArchiveRatingStatus.Text = _mediaRatingError;
        WorkViewGate.Apply(ArchiveRatingStatus, ArchiveWorkView, _mediaRatingError != null); // an error: Required in every view
    }
    internal void RefreshMediaRatings()
    {
        if (_ended) return;
        ++_mediaRatingRevision;
        RequestMediaView();
    }

    private void CompleteMediaRatingRefresh(bool selectionRemoved)
    {
        if (selectionRemoved)
        {
            // The files the filter no longer shows dropped out of the selection with the re-render; the others stay selected.
            Message(MediaRatingText.LocalizedFilterNoLongerMatches);
            ArchiveRatingFilter.Focus();
        }
        RefreshMediaSidebarDecisions();
        foreach (ArchiveMediaTileView tile in this.GetVisualDescendants().OfType<ArchiveMediaTileView>()) tile.RefreshRating();
    }
    private void OnMediaRatingFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedIndex: >= 0 } combo || combo.SelectedIndex == _mediaRatingFilter) return;
        _mediaRatingFilter = combo.SelectedIndex;
        if (this.FindControl<DataGrid>("ArchiveMediaGrid") != null) RequestMediaView();
    }
    // The button is "Rate and tag" (Tom's decision of 15.11.: no rating menu): the popover with the stars on top and the tag field under them, for the
    // selected file of the list. A button the toolbar keeps under "More" is no anchor while that menu is closed: the popover then opens on "More" (A19),
    // and on the media list when "More" is not shown either.
    private void OnEditMediaRatingClick(object? sender, RoutedEventArgs e)
    {
        if (!MediaSelectionReady || !ArchiveEditRatingButton.IsEnabled) return;
        CloseMediaSelectionOverflow();
        FocusSelectedMedia();
        OpenActions.Start(() => OpenRateAndTagForFocusAsync(initialFocus: QuickTagInitialFocus.TagInput, ArchiveEditRatingButton), "media.rating.edit");
    }
    /// <summary>The control the "Rate and tag" popover opens on for <paramref name="button"/>: the button, "More" when the toolbar reduced it, the media list otherwise.</summary>
    internal Control RatingMenuAnchor(Control button)
    {
        ActionToolBar bar = ReaderMediaActions;
        if (!bar.ReducedItems.Contains(button) && button.IsEffectivelyVisible) return button;
        if (bar.More is { IsEffectivelyVisible: true } more) return more;
        return _mediaTiles ? ArchiveMediaTiles : ArchiveMediaGrid;
    }
    private void UpdateMediaRatingAction()
    {
        if (this.FindControl<Button>("ArchiveEditRatingButton") is Button edit)
            edit.IsEnabled = MediaSelectionReady && _selectedThread != null && SelectedMediaRow() is ArchiveAssetRow row
                && (_mediaRatingError == null && SetMediaRatingAsync != null && CanChangeMediaRating?.Invoke(FavoriteAssetKey.From(_selectedThread, row.Asset)) == true
                    || TagPopoverAsync != null || EditArchiveMediaTagsAsync != null);
    }
    private void LocalizeMediaRatings()
    {
        MeowChan.Desktop.Commands.CommandBindings.Apply(ArchiveEditRatingButton, "media.rating.edit");
        ComboBox filter = ArchiveRatingFilter;
        filter.ItemsSource = new[] { MediaRatingText.LocalizedFilterAll, MediaRatingText.LocalizedValue(null) }
            .Concat(Enumerable.Range(1, 5).Select(value => MediaRatingText.LocalizedFilterAtLeast(value))).ToArray();
        filter.SelectedIndex = _mediaRatingFilter;
        Avalonia.Automation.AutomationProperties.SetName(filter, MediaRatingText.LocalizedFilterLabel);
        ArchiveMediaGrid.Columns[3].Header = MediaRatingText.LocalizedLabel;
    }
}
