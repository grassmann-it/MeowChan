using System;
using System.Threading.Tasks;
using MeowChan.Desktop;

namespace MeowChan;

public sealed partial class MediaPage
{
    private bool _filterOptionsHidden;

    // ThumbnailViewport releases leases held by realized tiles. The sidebar, hover and handover
    // own separate leases. Keep the published rows, selection and sort indexes across both kinds of hide.
    internal void ReleaseHiddenState(bool deferAudioProbe)
    {
        if (_lifetime.IsCancellationRequested) return;
        _filterOptionsHidden = true;
        _filterAdd.Close();
        _sourceFilter.IsDropDownOpen = _boardFilter.IsDropDownOpen = false;
        InvalidateFilterOptions();
        InvalidateSharedMediaMenu();
        SuspendHiddenPanel();
        _ = ReleasePanelVideos();
        if (deferAudioProbe) DeferAudioProbe();
    }

    private async Task RestoreFilterOptionsAsync()
    {
        Lazy<FilterOptions>? work = CaptureFilterOptions(_presentIndex);
        if (work == null) return;
        try
        {
            FilterOptions options = await Task.Run(() => work.Value, _lifetime);
            if (!_lifetime.IsCancellationRequested) PublishFilterOptions(work, options);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "media.present"))
        {
            if (ReferenceEquals(_filterOptionsWork, work)) _filterOptionsWork = null;
        }
    }
}
