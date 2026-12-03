using System;
using System.Threading;
using MeowChan.Booru;

namespace MeowChan.Desktop.Booru;

internal sealed partial class BooruWorkspaceContent
{
    private int _previewPrivacy;
    internal bool PreviewPrivacyEnabled => Volatile.Read(ref _previewPrivacy) != 0;
    internal event Action? PreviewPresentationChanged;

    internal void SetPreviewPrivacy(bool enabled)
    {
        int value = enabled ? 1 : 0;
        if (Interlocked.Exchange(ref _previewPrivacy, value) != value)
            PreviewPresentationChanged?.Invoke();
    }

    /// <summary>Presentation policy for a preview already authorized by the caller's content boundary.</summary>
    internal BooruPreviewTreatment PreviewTreatmentForAllowed(bool sensitive)
    {
        BooruPreviewTreatment selected = sensitive && Snapshot.State == BooruContentProfileState.Ready
            ? Snapshot.Settings.SensitivePreviewTreatment : BooruPreviewTreatment.Show;
        return PreviewPrivacyEnabled && selected == BooruPreviewTreatment.Show ? BooruPreviewTreatment.Blur : selected;
    }
}
