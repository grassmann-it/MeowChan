using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using MeowChan.Http;

namespace MeowChan.DesktopSmoke;

internal static class StatusSourceCaptures
{
    internal static async Task RunAsync(MainWindow window)
    {
        string? output = Environment.GetEnvironmentVariable("MEOWCHAN_STATUS_SOURCE_CAPTURES");
        if (output != null) Directory.CreateDirectory(output);
        (string Key, int Errors, long Bytes)[] active =
        [
            ("4chan", 2, 719 * 1024 * 1024),
            ("2ch", 0, 248 * 1024 * 1024),
            ("e926", 4, 647 * 1024),
            ("danbooru", 1, 171 * 1024),
            ("fixture-unavailable", 3, 0)
        ];
        using FailedTransport failed = new();
        using MeteringHandler metering = new(failed);
        using HttpMessageInvoker transport = new(metering, disposeHandler: false);
        foreach (var source in active)
        {
            SourceCounters counters = TransferMeter.For(source.Key);
            if (source.Key == "fixture-unavailable")
                Interlocked.Add(ref counters.Errors, source.Errors);
            else
                await RecordHttpFailuresAsync(transport, source.Key, source.Errors);
            Interlocked.Add(ref counters.NetDown, source.Bytes);
            Interlocked.Add(ref counters.DiskWritten, source.Bytes / 2);
            Interlocked.Add(ref counters.DiskRead, source.Bytes * 3);
            Interlocked.Add(ref counters.Requests, source.Bytes / 1024 / 1024);
        }

        string[] idleSources = ["8kun", "albooru", "bbwchan", "derpibooru", "e621", "endchan",
            "konachan", "lolibooru", "realbooru", "safebooru", "xbooru", "yandere"];
        IoStatsSnapshot sampled = window.SessionHost.IoStats.Snapshot();
        var snapshot = new IoStatsSnapshot
        {
            Today = sampled.Today, SessionStart = sampled.SessionStart, RetentionDays = sampled.RetentionDays,
            HasFreshSample = sampled.HasFreshSample, Rate = sampled.Rate, Activity = sampled.Activity, Series = sampled.Series,
            Sources = [.. sampled.Sources, .. idleSources.Select(key => new IoSourceStats(key, default, default, default, default))],
            Total = sampled.Total, SessionFailures = sampled.SessionFailures
        };

        // CI needs just one width. The capture run also exercises the wider window and records both states.
        (int Width, int Height)[] sizes = output == null ? [(1380, 860)] : [(1380, 860), (1920, 1040)];
        foreach ((int width, int height) in sizes)
        {
            window.Width = width;
            window.Height = height;
            Require(window.ShowStatistics(), "Could not open statistics.");
            var page = (StatisticsPage)window.StatisticsPageHost.Content!;
            await Program.WaitUntilAsync(() => Math.Abs(window.ClientSize.Width - width) <= 1
                && Math.Abs(window.ClientSize.Height - height) <= 1
                && page.RowsGrid.IsEffectivelyVisible && page.Rows.Any(row => row.Key == "e926" && row.Errors == "4"));
            page.Apply(snapshot);
            window.UpdateLayout();

            ScrollViewer scroll = page.FindControl<ScrollViewer>("StatisticsScroll")!;
            ToggleButton inactive = page.FindControl<ToggleButton>("InactiveSourcesToggle")!;
            IEnumerable<StatisticsRow> visible = page.RowsGrid.ItemsSource!.Cast<StatisticsRow>();
            Require(inactive.IsEffectivelyVisible && inactive.IsChecked != true
                && !visible.Any(row => idleSources.Contains(row.Key)) && visible.Last().IsTotal,
                "Idle rows did not start collapsed above the total.");
            Require(page.RowsGrid.Columns.Sum(column => column.ActualWidth) >= page.RowsGrid.Bounds.Width - 4,
                "The source columns leave unused width.");
            Require(page.RowsGrid.Columns.All(column => column.Header is TextBlock header
                && Equals(ToolTip.GetTip(header), header.Text) && header.Bounds.Height >= header.DesiredSize.Height - 1),
                "A column header was clipped or lacks its full label.");
            if (output != null)
            {
                scroll.ScrollToEnd();
                Program.CaptureWindow(window, $"D12-nachher-{width}.png", output);
            }
            inactive.IsChecked = true;
            Require(visible.Count(row => idleSources.Contains(row.Key)) == idleSources.Length && visible.Last().IsTotal,
                "Opening the idle rows lost sources or the total.");
            if (output != null)
            {
                window.UpdateLayout();
                scroll.ScrollToEnd();
                Program.CaptureWindow(window, $"D12-nachher-inaktiv-offen-{width}.png", output);
            }
            inactive.IsChecked = false;
            Require(!visible.Any(row => idleSources.Contains(row.Key)), "Idle rows did not collapse again.");
            Require(page.Rows.Single(row => row.Key == "fixture-unavailable") is { ErrorDisplay: "3", CanOpenDiagnostics: false }
                && page.Rows.Single(row => row.Key == "2ch").ErrorDisplay.Length == 0
                && !page.Rows.Last().CanOpenDiagnostics,
                "Zero or incompletely recorded errors did not use the expected plain display.");

            foreach (string key in new[] { "4chan", "e926" })
            {
                if (!window.StatisticsSegmentShown) Require(window.ShowStatistics(), "Could not return to statistics.");
                StatisticsRow row = page.Rows.Single(item => item.Key == key);
                Button? link = null;
                await Program.WaitUntilAsync(() =>
                {
                    window.UpdateLayout();
                    link = page.RowsGrid.GetVisualDescendants().OfType<Button>().FirstOrDefault(candidate =>
                        candidate.Classes.Contains("stats-error-link") && ReferenceEquals(candidate.DataContext, row)
                            && candidate.IsEffectivelyVisible);
                    return link != null;
                });
                SmokeActionClick.Execute(link!);
                await Program.WaitUntilAsync(() => window.DiagnosticsSegmentShown);
                var diagnostics = (DiagnosticsPage)window.DiagnosticsPageHost.Content!;
                DiagnosticEntry[] hits = diagnostics.FindControl<DataGrid>("DiagnosticsGrid")!.ItemsSource!.Cast<DiagnosticEntry>().ToArray();
                Require(diagnostics.SourceFilter == key && diagnostics.ProblemsOnly
                    && hits.Length == int.Parse(row.Errors, Texts.Culture)
                    && hits.All(hit => hit.SourceId == key && hit.Target == null && hit.Summary == "HTTP 503"),
                    $"{key}: {row.Errors} errors in Statistics, {hits.Length} hits in Diagnostics.");
                Console.WriteLine($"SMOKE status {width}: {key} {row.Errors} errors, {hits.Length} diagnostic hits.");
                if (output != null) Program.CaptureWindow(window, $"D13-nachher-{key}-{width}.png", output);
                diagnostics.FindControl<TextBox>("DiagnosticTextFilter")!.Text = "unmatched previous query";
                diagnostics.FindControl<CheckBox>("DiagnosticIncludeWaiting")!.IsChecked = true;
            }
        }
    }

    internal static async Task RecordHttpFailuresAsync(HttpMessageInvoker transport, string key, int count)
    {
        for (int i = 0; i < count; i++)
        {
            using HttpRequestMessage request = new(HttpMethod.Get, "https://fixture.invalid/");
            request.Options.Set(MeteringHandler.SourceKey, key);
            using HttpResponseMessage response = await transport.SendAsync(request, CancellationToken.None);
        }
    }

    internal sealed class FailedTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
