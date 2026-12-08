using System;

namespace MeowChan;

public partial class Config
{
    internal const int MediaPanelThumbnailWaitMsDefault = 400;
    internal const int MediaPanelThumbnailWaitMsMinimum = 0;
    internal const int MediaPanelThumbnailWaitMsMaximum = 2000;

    private int _mediaPanelThumbnailWaitMs = MediaPanelThumbnailWaitMsDefault;

    public int MediaPanelThumbnailWaitMs
    {
        get => _mediaPanelThumbnailWaitMs;
        set => _mediaPanelThumbnailWaitMs = Math.Clamp(value, MediaPanelThumbnailWaitMsMinimum, MediaPanelThumbnailWaitMsMaximum);
    }
}
