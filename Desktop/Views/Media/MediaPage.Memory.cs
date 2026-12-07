namespace MeowChan;

public sealed partial class MediaPage
{
    // ThumbnailViewport releases leases held by realized tiles. The sidebar, hover and handover
    // own separate leases. Keep the published rows, selection and sort indexes across both kinds of hide.
    internal void ReleaseHiddenState(bool deferAudioProbe)
    {
        if (_lifetime.IsCancellationRequested) return;
        SuspendHiddenPanel();
        _ = ReleasePanelVideos();
        if (deferAudioProbe) DeferAudioProbe();
    }
}
