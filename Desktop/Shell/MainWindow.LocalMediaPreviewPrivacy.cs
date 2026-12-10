using System;
using MeowChan.Desktop.Controls;

namespace MeowChan;

public partial class MainWindow
{
    internal LocalPreviewScope LocalMediaPreviewPrivacy { get; } = new();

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
        LocalMediaPreviewPrivacy.Dispose();
    }
}
