using System.Collections.Generic;
using System.Linq;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Stats;
using MeowChan.Http;

namespace MeowChan;

public partial class MainWindow
{
    private void InitializeHeaderStatistics()
    {
        // The header gets a recent-window scale, not a peak from the entire retained page history.
        TransferSpeedGraph.SampleIntervalMs = () => _session.IoStats.Options.SampleIntervalMs;
        TransferDiskGraph.SampleIntervalMs = () => _session.IoStats.Options.SampleIntervalMs;
        InitializeHeaderIoMenu();
    }

    private void EnsureStatisticsPage()
    {
        if (_statisticsPage != null) return;
        _statisticsPage = new StatisticsPage();
        _statisticsPage.Attach(_session.IoStats, SourceDisplayName, () => SpeedSamplingWanted && StatisticsSegmentShown);
        _statisticsPage.DiagnosticsRequested += OnStatisticsDiagnosticsRequested;
        _statusPage?.AttachStatistics(_statisticsPage); // the statistics segment of the Status page
    }

    private void OnStatisticsDiagnosticsRequested(string? sourceId, IReadOnlyList<TransferFailure> failures)
    {
        if (ShowStatus(StatusSegment.Diagnostics)) _diagnosticsPage?.ShowStatisticsFailures(sourceId, failures);
    }

    private string SourceDisplayName(string sourceId) => StatisticsSourceName(sourceId, _session.GetProviderDescriptors());

    // Post-search sources bypass the board registry. The Booru catalog also covers retained rows after a plugin is disabled.
    internal static string StatisticsSourceName(string sourceId, IReadOnlyList<ProviderDescriptor> providers)
    {
        string? name = providers.FirstOrDefault(provider => provider.SourceId == sourceId)?.DisplayName;
        return string.IsNullOrWhiteSpace(name) || name == sourceId ? BooruText.ProviderName(sourceId) : name;
    }

    /// <summary>The statistics segment of the Status page. False while the window cannot navigate (no restored session, busy editors).</summary>
    internal bool ShowStatistics()
    {
        // The shell header remains available while Gallery or the detached large Reader covers the workspace.
        // Remove that covering surface first; otherwise StatusPageHost changes underneath it and the click
        // appears to do nothing. The ordinary close path still preserves the originating context.
        if (_gallery != null) CloseGallery(restoreOrigin: false);
        if (_largeReaderOpen) CloseLargeReader(restoreOrigin: false);
        return ShowStatus(StatusSegment.Statistics);
    }

    private void ShowStatisticsPage(bool focusContent = true)
    {
        if (!SpeedSamplingWanted || _statisticsPage == null) return;
        _statisticsPage.Apply(_session.IoStats.Snapshot());
        // After layout, so the focus lands on a control that is already visible.
        if (focusContent)
            Dispatcher.UIThread.Post(() => { if (!_isClosing && StatisticsSegmentShown) _statisticsPage?.FocusContent(); }, DispatcherPriority.Input);
    }

    // The header graph leads to the statistics segment of the Status page.
    private void OnTransferSpeedClick(object? sender, RoutedEventArgs e)
    {
        if (ShowStatistics()) RecordStartupInputAccepted(WorkspacePage.Status);
    }
}
