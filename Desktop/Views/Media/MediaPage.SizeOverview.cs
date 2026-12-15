using System.Collections.Generic;
using Avalonia.Controls;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly Button _sizeOverviewTool = new() { Name = "MediaFormatsAndSizes" };
    // These are the admitted occurrences before tile grouping. A displayed tile can also hold
    // occurrences that failed the current filter, and ShownEntries contains only representatives.
    private IReadOnlyList<MediaLibraryEntry> _sizeMatches = [];
    private bool _sizeIncludesMissing;
    internal MediaSizeOverviewWindow? SizeOverviewWindow { get; private set; }

    internal void ShowSizeOverview()
    {
        if (_lifetime.IsCancellationRequested || !IsEffectivelyVisible) return;
        if (SizeOverviewWindow is { } existing) { existing.Activate(); return; }
        MediaSizeOverviewWindow window = new();
        SizeOverviewWindow = window;
        window.Closed += (_, _) => SizeOverviewWindow = null;
        UpdateSizeOverview();
        if (_owner != null) window.Show(_owner); else window.Show();
    }

    internal void CloseSizeOverview() => SizeOverviewWindow?.Close();

    private void InvalidateSizeOverview() => SizeOverviewWindow?.SetMatches(null, _sizeIncludesMissing, "media.sizes.wait");

    private void UpdateSizeOverview()
    {
        if (SizeOverviewWindow is not { } window) return;
        bool ready = _snapshot != null && MatchProjectionReady && !_failed;
        string? note = ready ? (_snapshot!.Complete ? null : "media.incomplete")
            : _failed ? "media.failed" : _filterFailed ? "media.sizes.unavailable" : "media.sizes.wait";
        window.SetMatches(ready ? _sizeMatches : null, _sizeIncludesMissing, note);
    }
}
