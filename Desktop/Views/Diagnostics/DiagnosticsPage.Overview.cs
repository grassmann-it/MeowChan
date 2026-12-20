using System;
using System.Linq;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan;

internal sealed record DiagnosticOverviewRow(string Label, string CountLabel, int Count)
{
    public string FullText => Label + " " + CountLabel;
}

public partial class DiagnosticsPage
{
    private void RefreshDiagnosticOverview(bool hasSelection)
    {
        DataGrid grid = this.FindControl<DataGrid>("DiagnosticsGrid")!;
        grid.Columns[0].IsVisible = _visibleDiagnostics.Select(entry => entry.Category).Distinct(StringComparer.Ordinal).Count() > 1;
        // Transport history already identifies the source alongside its timestamp.
        grid.Columns[1].IsVisible = _statisticsEntries == null;
        Expander section = this.FindControl<Expander>("DiagnosticOverviewSection")!;
        ItemsControl body = this.FindControl<ItemsControl>("DiagnosticOverview")!;
        section.IsVisible = !hasSelection && _visibleDiagnostics.Count > 0;
        // Only the empty state and the split with details need the spare viewport height.
        DiagnosticsContentRoot.RowDefinitions[2].Height = section.IsVisible ? GridLength.Auto : GridLength.Star;
        SyncDiagnosticsSectionHosts();
        if (!section.IsVisible) return;

        DiagnosticOverviewRow[] rows = _visibleDiagnostics
            .GroupBy(entry => entry.NeedsStorageConfirmation
                ? (Category: string.Empty, Summary: string.Empty, StorageConfirmation: true)
                : (entry.Category, Summary: string.IsNullOrWhiteSpace(entry.Summary) ? string.Empty : entry.Summary,
                    StorageConfirmation: false))
            .Select(group =>
            {
                if (group.Key.StorageConfirmation)
                {
                    int threads = group.Select(entry => entry.Target).OfType<DiagnosticTarget>().Distinct().Count();
                    return new DiagnosticOverviewRow(Texts.T("work.confirmLocation"),
                        Texts.T("diagnostics.overviewCount", Texts.Count("diagnostics.overviewThreads", threads)), threads);
                }

                int count = group.Count();
                string summary = group.Key.Summary.Length == 0 ? Texts.T("diagnostics.overviewNoMessage") : group.Key.Summary;
                return new DiagnosticOverviewRow(group.Key.Category + " · " + summary,
                    Texts.T("diagnostics.overviewCount", count), count);
            })
            .OrderByDescending(row => row.Count).ThenBy(row => row.Label, StringComparer.CurrentCulture)
            .ToArray();
        if (body.ItemsSource is not DiagnosticOverviewRow[] previous || !previous.SequenceEqual(rows))
            body.ItemsSource = rows;
    }
}
