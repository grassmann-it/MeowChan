using System.Threading;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class TaggingPage
{
    private LocalBooruPreviewPolicy? _booruPreviewPolicy;
    private long _booruPreviewRevision, _booruPreviewAppliedRevision;

    private void AttachBooruPreviewPolicy()
    {
        _booruPreviewPolicy = _host.CreateLocalBooruPreviewPolicy();
        _thumbnails.PreviewTreatment = TaggingPreviewTreatment;
        _host.LocalMediaContent.PreviewPresentationChanged += OnBooruPreviewChanged;
        if (_host.LocalMediaCatalog is { } catalog) catalog.LocalRatingChanged += OnBooruPreviewChanged;
    }

    private void DetachBooruPreviewPolicy()
    {
        _host.LocalMediaContent.PreviewPresentationChanged -= OnBooruPreviewChanged;
        if (_host.LocalMediaCatalog is { } catalog) catalog.LocalRatingChanged -= OnBooruPreviewChanged;
    }

    private BooruPreviewTreatment TaggingPreviewTreatment(TagQueueItem item)
    {
        if (item.BooruPost == null)
            return BooruMediaIdentity.IsBooruThread(item.Thread) ? BooruPreviewTreatment.Hide : BooruPreviewTreatment.Show;
        return TaggingPreviewTreatment(item.ToLibraryEntry());
    }

    private BooruPreviewTreatment TaggingPreviewTreatment(MediaLibraryEntry entry)
    {
        if (entry.BooruIdentity is not { } identity)
            return entry.BooruPostId != null || BooruMediaIdentity.IsBooruThread(entry.Thread)
                ? BooruPreviewTreatment.Hide : BooruPreviewTreatment.Show;
        if (Volatile.Read(ref _booruPreviewRevision) != Volatile.Read(ref _booruPreviewAppliedRevision))
            return BooruPreviewTreatment.Hide;
        return Volatile.Read(ref _booruPreviewPolicy)?.For(identity) ?? BooruPreviewTreatment.Hide;
    }

    private void OnBooruPreviewChanged()
    {
        long revision = Interlocked.Increment(ref _booruPreviewRevision);
        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply, DispatcherPriority.Send);

        void Apply()
        {
            if (_queueWork.Ended || revision != Volatile.Read(ref _booruPreviewRevision)) return;
            Volatile.Write(ref _booruPreviewPolicy, _host.CreateLocalBooruPreviewPolicy());
            Volatile.Write(ref _booruPreviewAppliedRevision, revision);
            // Popovers, dialogs, menus and the suggestion list were opened under the old boundary. They show names, tags
            // and model suggestions and can write; none of them may outlive a change that can block their medium.
            CloseBoundarySurfaces();
            _queueWork.RefreshContent();
            Render(keepScroll: true);
            UpdateSuggestionButton();
            _thumbnails.RefreshPreviewPresentation();
            if (_panelRow is not { } row || !IsPanelShown) return;
            MediaLibraryEntry entry = EntryOf(row.Item);
            if (entry.BooruPostId == null && !BooruMediaIdentity.IsBooruThread(entry.Thread)) return;
            // A busy tag editor suspends the panel's own follow. The sidebar must still drop facts of a removed or blocked row.
            if (RowForPanel(row.Key) is not { } current || !RowsAllowed([current]))
            {
                SetPanelTarget(null);
                return;
            }
            _panelMediaKey = null; // Retire the existing decode and any in-flight offer even if the post did not change.
            SetPanelTarget(current);
        }
    }

    private void CloseBoundarySurfaces()
    {
        _tagPopover?.Close(QuickTagPopoverCloseReason.Stale);
        _tagDialog?.CloseForLifetime();
        _boundaryLifetime?.Cancel();
        _panelPictureMenu?.Close();
        ActiveMenuHost?.Close();
        _selectionMenuHost?.Close();
        _suggestionsDialog?.Close();
        _taggingPanel?.InvalidateTagEditor();
    }

    // Cancelled on every boundary change: the performer editor and other surfaces bound to it close with it.
    private CancellationTokenSource? _boundaryLifetime;

    private CancellationToken BoundaryToken()
    {
        if (_boundaryLifetime is not { IsCancellationRequested: false } current)
        {
            _boundaryLifetime?.Dispose();
            _boundaryLifetime = current = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        }
        return current.Token;
    }
}
