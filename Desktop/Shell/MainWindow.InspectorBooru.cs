using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    internal readonly record struct InspectorBooruStamp(BooruContentProfileSnapshot Profile, bool Privacy,
        long ProfileWrite, long Rating, long Observations, long ObservationSignal, long ExternalRevision);

    internal sealed class InspectorBooruDecision(ResourceId thread, InspectorBooruStamp stamp)
    {
        internal ResourceId Thread { get; } = thread;
        internal InspectorBooruStamp Stamp { get; } = stamp;
        internal BooruPreviewTreatment? Treatment { get; set; }
        internal BooruPreviewTreatment For(ResourceId current, InspectorBooruStamp revision) =>
            current == Thread && revision == Stamp ? Treatment ?? BooruPreviewTreatment.Hide : BooruPreviewTreatment.Hide;
    }

    private BooruWorkspaceContent _inspectorBooruContent = null!;
    private volatile InspectorBooruDecision? _inspectorBooruDecision;
    private CancellationTokenSource? _inspectorBooruRead;
    private long _inspectorObservationGeneration;
    private int _inspectorObservationRefreshPending;

    private InspectorBooruStamp CaptureInspectorBooruStamp()
    {
        var content = _inspectorBooruContent;
        var catalog = _session.LocalMediaCatalog;
        return new(content.Snapshot, content.PreviewPrivacyEnabled, _session.InspectorProfileGeneration,
            catalog?.LocalRatingRevision ?? 0, catalog?.ObservationsInProgressRevision ?? 0,
            Interlocked.Read(ref _inspectorObservationGeneration),
            _session.PhotoHashContentGeneration);
    }

    private BooruPreviewTreatment InspectorBooruTreatment(ResourceId thread)
    {
        if (!BooruMediaIdentity.IsProviderNamespace(thread)) return BooruPreviewTreatment.Show;
        if (_inspectorBooruDecision is not { } decision || !_session.InspectorProfileHeld)
            return BooruPreviewTreatment.Hide;
        return decision.For(thread, CaptureInspectorBooruStamp());
    }

    private bool PrepareInspectorBooruDecision(ResourceId thread)
    {
        if (!BooruMediaIdentity.IsProviderNamespace(thread)) return true;

        InspectorBooruStamp stamp = CaptureInspectorBooruStamp();
        if (_inspectorBooruDecision is { } current && current.Thread == thread && current.Stamp == stamp)
            return current.Treatment.HasValue;

        CancelInspectorBooruDecision();
        ClearInspectorMedia();
        ClearInspectorPosts();
        SetInspectorPostNotice("detail.postsLoading");
        SetInspectorMediaNotice("detail.previewLoading");
        InspectorBooruDecision decision = new(thread, stamp);
        _inspectorBooruDecision = decision;
        _inspectorBooruRead = new CancellationTokenSource();
        CancellationToken token = _inspectorBooruRead.Token;
        OpenActions.Start(() => ResolveInspectorBooruAsync(decision, token), "inspector.content-boundary");
        return false;
    }

    private async Task ResolveInspectorBooruAsync(InspectorBooruDecision decision, CancellationToken token)
    {
        BooruPreviewTreatment treatment = BooruPreviewTreatment.Hide;
        try
        {
            treatment = await Task.Run(() => _session.ReadInspectorBooruTreatment(decision.Thread,
                decision.Stamp.Profile, decision.Stamp.Privacy, token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ObjectDisposedException)
        {
            Serilog.Log.Debug("Could not check the Inspector content boundary ({FailureType}).", error.GetType().Name);
        }

        if (token.IsCancellationRequested || !ReferenceEquals(decision, _inspectorBooruDecision)
            || _inspectorSelectionThread != decision.Thread || !CanShowInspectorPreviews()) return;
        if (decision.Stamp == CaptureInspectorBooruStamp()) decision.Treatment = treatment;
        RefreshWorkspaceInspector();
    }

    private void CancelInspectorBooruDecision()
    {
        _inspectorBooruDecision = null;
        _inspectorBooruRead?.Cancel();
        _inspectorBooruRead?.Dispose();
        _inspectorBooruRead = null;
    }

    private void OnInspectorBooruObservationChanged()
    {
        Interlocked.Increment(ref _inspectorObservationGeneration);
        if (Interlocked.Exchange(ref _inspectorObservationRefreshPending, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _inspectorObservationRefreshPending, 0);
            if (_isClosing) return;
            _archivePage?.RevokeReaderHoverContent();
            RefreshBooruDialogPreviews();
            if (DownloadsWatcherTabShowing)
            {
                RenderDownloadsWatcherInspector();
                OnDownloadsWatcherChanged();
            }
            else if (_inspectorBooruDecision is not null) RefreshInspectorContentBoundary();
        }, DispatcherPriority.Send);
    }
}
