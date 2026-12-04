using System.Threading;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Gallery;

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
            _queueWork.RefreshContent();
            Render(keepScroll: true);
            _thumbnails.RefreshPreviewPresentation();
            if (_panelRow is not { } row || !IsPanelShown) return;
            MediaLibraryEntry entry = EntryOf(row.Item);
            if (entry.BooruPostId == null && !BooruMediaIdentity.IsBooruThread(entry.Thread)) return;
            _panelMediaKey = null; // Retire the existing decode and any in-flight offer even if the post did not change.
            SetPanelTarget(row);
        }
    }
}
