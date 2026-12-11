using System.Threading;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    private void InitializeLocalBooruPreviewPresentation()
    {
        BooruWorkspaceContent content = _inspectorBooruContent = _session.LocalMediaContent;
        _session.PhotoHashContentChanged += OnInspectorBooruObservationChanged;
        var catalog = _session.LocalMediaCatalog;
        content.Changed += OnLocalMediaContentChanged;
        content.PreviewPresentationChanged += OnLocalBooruPreviewPresentationChanged;
        if (catalog is not null)
        {
            catalog.LocalRatingChanged += OnLocalMediaRatingChanged;
            catalog.ObservedPageStarted += OnInspectorBooruObservationChanged;
            catalog.ObservedPageFinished += OnInspectorBooruObservationChanged;
        }
        Closed += (_, _) =>
        {
            _session.PhotoHashContentChanged -= OnInspectorBooruObservationChanged;
            content.Changed -= OnLocalMediaContentChanged;
            content.PreviewPresentationChanged -= OnLocalBooruPreviewPresentationChanged;
            if (catalog is not null)
            {
                catalog.LocalRatingChanged -= OnLocalMediaRatingChanged;
                catalog.ObservedPageStarted -= OnInspectorBooruObservationChanged;
                catalog.ObservedPageFinished -= OnInspectorBooruObservationChanged;
            }
        };
        RefreshLocalBooruPreviews();
    }

    private int _booruPreviewRefreshPending;

    private void OnLocalBooruPreviewPresentationChanged()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            Interlocked.Exchange(ref _booruPreviewRefreshPending, 0);
            RefreshLocalBooruPreviews();
            return;
        }
        if (Interlocked.Exchange(ref _booruPreviewRefreshPending, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _booruPreviewRefreshPending, 0);
            RefreshLocalBooruPreviews();
        }, DispatcherPriority.Send);
    }

    private void RefreshLocalBooruPreviews()
    {
        if (_isClosing) return;
        LocalBooruPreviewPolicy policy = _session.CreateLocalBooruPreviewPolicy();
        if (_inspectorSelectionThread is { } thread && BooruMediaIdentity.IsProviderNamespace(thread))
        {
            InspectorMediaGrid.DismissLargePreview();
            RefreshInspectorContentBoundary();
        }
        if (DownloadsWatcherTabShowing)
        {
            DownloadsWatcherFindingGrid.DismissLargePreview();
            RenderDownloadsWatcherInspector();
        }
        _archivePage?.RevokeReaderHoverContent();
        _archivePage?.RefreshArchiveDialogPreviewRules();
        _mediaPage?.SetBooruPreviewPolicy(policy);
        if (InspectorMediaStage is { } stage) ConfigureInspectorStageBackdrop(stage);
        SetBooruFilmstripPreviewPolicy(policy);
        RefreshSimilarPhotosPreviewPresentation();
        RefreshBooruDialogPreviews();
    }

    private void RefreshBooruDialogPreviews()
    {
        _legacyTrashDialog?.RefreshBooruPreviewPrivacy();
        _archivePage?.RefreshBooruConflictPreview();
    }

    private void SetBooruFilmstripPreviewPolicy(LocalBooruPreviewPolicy policy)
    {
        if (_gallery is not { } gallery) return;
        BooruPreviewTreatment Treatment(GalleryEntry entry) =>
            BooruMediaIdentity.TryGetPostKey(entry.Key.Thread, out BooruPostKey post)
                ? policy.For(post) : BooruPreviewTreatment.Show;
        gallery.Filmstrip.PreviewTreatment = Treatment;
        gallery.Filmstrip.RefreshPreviewTreatment();
        if (gallery.ProtectWatcherPreviews) gallery.SetWatcherPreviewPolicy(Treatment);
        gallery.RefreshBackdropPrivacy();
    }
}
