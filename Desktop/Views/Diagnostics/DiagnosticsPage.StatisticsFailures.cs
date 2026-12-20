using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Http;

namespace MeowChan;

public partial class DiagnosticsPage
{
    private IReadOnlyList<TransferFailure>? _statisticsFailures;
    private DiagnosticEntry[]? _statisticsEntries;
    private bool _statisticsProblemsCollapsed;
    private IReadOnlyList<DiagnosticEntry> FilterableEntries => _statisticsEntries ?? _entries;

    internal void ShowStatisticsFailures(string? sourceId, IReadOnlyList<TransferFailure> failures)
    {
        if (_ended || failures.Count == 0) return;
        _statisticsFailures = failures;
        _statisticsProblemsCollapsed = false;
        LocalizeStatisticsFailures();
        ResetDiagnosticFilters(sourceId, problemsOnly: true);
    }

    internal void LeaveStatisticsFailures()
    {
        if (_ended || _statisticsFailures == null) return;
        ClearDiagnosticFilters();
    }

    private void LocalizeStatisticsFailures()
    {
        _statisticsEntries = _statisticsFailures?.Reverse().Select(failure =>
        {
            string category = Texts.T("diagnostics.request");
            string summary = failure.Kind switch
            {
                TransferFailureKind.HttpStatus => FormattableString.Invariant($"HTTP {(int?)failure.Status}"),
                TransferFailureKind.ResponseBody => Texts.T("diagnostics.transport.responseReadFailed"),
                _ => Texts.T("diagnostics.transport.requestFailed")
            };
            DateTimeOffset local = failure.At.ToLocalTime();
            return new DiagnosticEntry(FormattableString.Invariant($"transport:{failure.Source}:{failure.Number}"),
                category, failure.Source + " · " + local.ToString("T", Texts.Culture), summary,
                failure.Source + " · " + local.ToString("G", Texts.Culture) + Environment.NewLine + summary, null)
            { Kind = DiagnosticKind.TransportFailure, TransportSourceId = failure.Source };
        }).ToArray();
        DiagnosticGrid.Columns[2].Header = Texts.T(_statisticsEntries == null ? "diagnostics.resource" : "stats.col.source");
    }
}
