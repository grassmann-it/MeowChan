using System;
using System.Threading.Tasks;
using MeowChan.Desktop;

namespace MeowChan;

public sealed partial class MediaPage
{
    private bool _filterOptionsHidden;
    private bool _filterOptionsControlsPending;

    private long _sourceRevision, _validatedSourceRevision;
    internal bool SourcesOutdated => _sourceRevision != _validatedSourceRevision;

    internal void MarkParkedSourcesChanged()
    {
        if (_lifetime.IsCancellationRequested) return;
        _sourceRevision++;
        _presenting?.Cancel();
        InvalidateFilterOptions();
        if (_filterOptionsHidden) _filterOptionsControlsPending = true;
        else RefreshFilterOptionsControls();
    }

    // ThumbnailViewport releases leases held by realized tiles. The sidebar, hover and handover
    // own separate leases. A workspace switch keeps the filter catalog for this presentation too.
    internal void ReleaseHiddenState(bool deferAudioProbe, bool discardFilterOptions = true)
    {
        if (_lifetime.IsCancellationRequested) return;
        _filterAdd.Close();
        _sourceFilter.IsDropDownOpen = _boardFilter.IsDropDownOpen = false;
        if (discardFilterOptions) InvalidateFilterOptions();
        _filterOptionsHidden = true;
        InvalidateSharedMediaMenu();
        SuspendHiddenPanel();
        _ = ReleasePanelVideos();
        if (deferAudioProbe) DeferAudioProbe();
    }

    private bool DeferFilterOptionsControls()
    {
        if (!_filterOptionsHidden) return false;
        // A data or language change can invalidate the options while their controls are parked.
        _filterOptionsControlsPending = true;
        return true;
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
