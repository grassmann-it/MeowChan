using System;
using MeowChan.Desktop.Controls;

namespace MeowChan;

public partial class MainWindow
{
    internal LocalPreviewScope LocalMediaPreviewPrivacy { get; } = new();
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213",
        Justification = "DisposeLocalMediaPreviewPrivacy disposes the attachment on window close or constructor failure.")]
    private IDisposable? _inspectorPrivacyRoot;

    private void InitializeLocalMediaPreviewPrivacy()
    {
        LocalMediaPreviewPrivacy.Apply(_config);
        LocalMediaPreviewPrivacy.TrackInput(this);
        Closed += OnLocalMediaPreviewPrivacyClosed;
    }

    private void OnLocalMediaPreviewPrivacyClosed(object? sender, EventArgs e) => DisposeLocalMediaPreviewPrivacy();

    private void DisposeLocalMediaPreviewPrivacy()
    {
        Closed -= OnLocalMediaPreviewPrivacyClosed;
        _inspectorPrivacyRoot?.Dispose();
        _inspectorPrivacyRoot = null;
        LocalMediaPreviewPrivacy.Dispose();
    }
}
