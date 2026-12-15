using System.Globalization;
using MeowChan.Desktop;
using MeowChan.Diagnostics;
using MeowChan.PluginHost.Runtime;
using MeowChan.Testing;

namespace MeowChan.DesktopTests;

public sealed class PerformanceMinuteReportTests
{
    [Fact]
    public void OptionsParsingRespectsEnableDisableFileAndClampedInterval()
    {
        Assert.Null(PerformanceMinuteOptions.Parse(null, null, null));
        Assert.Null(PerformanceMinuteOptions.Parse("", "", ""));

        string rooted = Path.GetFullPath(Path.Combine(TemporaryWorkspacePaths.TempRoot, "perf-minutes-test.tsv"));
        Assert.Null(PerformanceMinuteOptions.Parse("0", rooted, "15"));
        Assert.Null(PerformanceMinuteOptions.Parse("false", rooted, "15"));

        PerformanceMinuteOptions? defaultEnabled = PerformanceMinuteOptions.Parse("1", null, null);
        Assert.NotNull(defaultEnabled);
        Assert.Equal(TimeSpan.FromSeconds(PerformanceMinuteOptions.DefaultIntervalSeconds), defaultEnabled.Interval);
        Assert.Null(defaultEnabled.TsvPath);

        PerformanceMinuteOptions? clampedLow = PerformanceMinuteOptions.Parse("true", "relative/ignored.tsv", "1");
        Assert.NotNull(clampedLow);
        Assert.Equal(TimeSpan.FromSeconds(PerformanceMinuteOptions.MinIntervalSeconds), clampedLow.Interval);
        Assert.Null(clampedLow.TsvPath);

        PerformanceMinuteOptions? clampedHigh = PerformanceMinuteOptions.Parse("1", rooted, "99999");
        Assert.NotNull(clampedHigh);
        Assert.Equal(TimeSpan.FromSeconds(PerformanceMinuteOptions.MaxIntervalSeconds), clampedHigh.Interval);
        Assert.Equal(rooted, clampedHigh.TsvPath);

        PerformanceMinuteOptions? fileOnly = PerformanceMinuteOptions.Parse(null, rooted, "30");
        Assert.NotNull(fileOnly);
        Assert.Equal(TimeSpan.FromSeconds(30), fileOnly.Interval);
        Assert.Equal(rooted, fileOnly.TsvPath);

        PerformanceMinuteOptions? invalidInterval = PerformanceMinuteOptions.Parse("1", null, "not-a-number");
        Assert.NotNull(invalidInterval);
        Assert.Equal(TimeSpan.FromSeconds(PerformanceMinuteOptions.DefaultIntervalSeconds), invalidInterval.Interval);
    }

    [Fact]
    public void MinuteLineUsesInvariantCultureBinaryUnitsAndKeyValueTokensAcrossAllSixDomains()
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            // Decimal commas must never leak into the machine-parseable log line.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            PerformanceMinuteDelta delta = BuildSampleDelta(isFinal: false);
            string line = PerformanceMinuteFormatter.FormatMinuteLine(in delta);

            Assert.StartsWith("PERF_MINUTE v=1 kind=minute ", line, StringComparison.Ordinal);
            Assert.DoesNotContain('\t', line);
            Assert.DoesNotContain('\n', line);
            Assert.DoesNotContain('\r', line);

            Dictionary<string, string> fields = ParseKeyValueTokens(line, expectedPrefix: "PERF_MINUTE");
            Assert.Equal("1", fields["v"]);
            Assert.Equal("minute", fields["kind"]);
            Assert.Equal("2026-12-05T12:04:00Z", fields["ts"]);
            Assert.Equal("240", fields["uptime_s"]);
            Assert.Equal("60.0", fields["elapsed_s"]);

            // Nachprüf-Bytes & Legacy-Targets
            Assert.Equal("12", fields["recheck_files"]);
            Assert.Equal("64.0MiB", fields["recheck_read"]);
            Assert.Equal("1", fields["legacy_files"]);
            Assert.Equal("3.0MiB", fields["legacy_read"]);

            // Erst-Checks
            Assert.Equal("41", fields["first_checks"]);

            // Capture-Bytes
            Assert.Equal("18", fields["captures"]);
            Assert.Equal("1.5MiB", fields["capture_read"]);
            Assert.Equal("512KiB", fields["capture_write"]);

            // Downloads & TransferMeter
            Assert.Equal("25", fields["dl_done"]);
            Assert.Equal("22", fields["dl_ok"]);
            Assert.Equal("1", fields["dl_fail"]);
            Assert.Equal("2", fields["dl_reused"]);
            Assert.Equal("128.0MiB", fields["dl_bytes"]);
            Assert.Equal("4", fields["dl_active"]);
            Assert.Equal("12", fields["dl_pending"]);
            Assert.Equal("1", fields["dl_wait"]);
            Assert.Equal("130.0MiB", fields["net_down"]);
            Assert.Equal("128KiB", fields["net_up"]);
            Assert.Equal("128.0MiB", fields["disk_write"]);
            Assert.Equal("67.0MiB", fields["disk_read"]);
            Assert.Equal("60", fields["http_req"]);
            Assert.Equal("2", fields["http_err"]);

            // GC/Heap & Process
            Assert.Equal("412.0MiB", fields["gc_heap"]);
            Assert.Equal("512.0MiB", fields["gc_committed"]);
            Assert.Equal("320.5MiB", fields["gc_live"]);
            Assert.Equal("96.0MiB", fields["gc_alloc"]);
            Assert.Equal("24.0MiB", fields["gc_frag"]);
            Assert.Equal("64.0MiB", fields["gc_loh"]);
            Assert.Equal("40", fields["gc_g0"]);
            Assert.Equal("8", fields["gc_g1"]);
            Assert.Equal("1", fields["gc_g2"]);
            Assert.Equal("14", fields["gc_pause_ms"]);
            Assert.Equal("1", fields["trim_runs"]);
            Assert.Equal("2", fields["trim_post"]);
            Assert.Equal("952.0MiB", fields["proc_rss"]);
            Assert.Equal("15.0", fields["proc_cpu_pct"]);
            Assert.Equal("36", fields["proc_threads"]);
            Assert.Equal("12", fields["tp_threads"]);
            Assert.Equal("3", fields["tp_queue"]);

            // Plugin-Worker (CPU decrease after worker restart clamps to 0)
            Assert.Equal("2", fields["workers"]);
            Assert.Equal("4", fields["worker_slots"]);
            Assert.Equal("220.0MiB", fields["worker_rss"]);
            Assert.Equal("0", fields["worker_cpu_ms"]);
            Assert.Equal("2.0MiB", fields["worker_temp"]);
            Assert.Equal("45", fields["worker_calls"]);
            Assert.Equal("1", fields["worker_err"]);
            Assert.Equal("1", fields["worker_starts"]);

            // PerformanceDiagnostics summary
            Assert.Equal("105", fields["diag_events"]);
            Assert.Equal("12/18.0ms", fields["diag_proj"]);
            Assert.Equal("3/4.5ms", fields["diag_work_cache"]);
            Assert.Equal("48/22.5ms", fields["diag_work_sql"]);
            Assert.Equal("25/410.0ms", fields["diag_queue"]);
            Assert.Equal("13", fields["diag_hashes"]);
            Assert.Equal("4", fields["diag_manifests"]);
            Assert.Equal("queue.worker:410.0ms,work.conditional:22.5ms,host.projection.capture:18.0ms", fields["diag_top"]);
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    [Fact]
    public void SessionLineFormatsCumulativeTotalsInBinaryUnitsIndependentOfCulture()
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            PerformanceMinuteReading start = new(
                TimestampUtc: new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero),
                Uptime: TimeSpan.FromSeconds(10),
                Work: default,
                Transfer: default,
                Queue: new QueueOccupancyReading(0, 0, 0, 0, 0),
                Runtime: new GcAndProcessReading(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 10, 4, 0),
                Workers: default);
            PerformanceMinuteReading end = new(
                TimestampUtc: new DateTimeOffset(2026, 12, 5, 12, 10, 0, TimeSpan.Zero),
                Uptime: TimeSpan.FromSeconds(610),
                Work: new PerformanceWorkTotals(120, 5L << 30, 2, 6L << 20, 288, 900, 3L << 30, 128L << 20,
                    80, 75, 2, 3, 2L << 30, 500, 4, 2),
                Transfer: new TransferMeterTotals(2L << 30, 1L << 20, 2L << 30, 5L << 30, 1200, 5),
                Queue: new QueueOccupancyReading(0, 0, 0, 2L << 30, 80),
                Runtime: new GcAndProcessReading(0, 0, 0, 1L << 30, 0, 0, 300, 40, 5, 120, 2, 4, 0, 45_000, 32, 8, 0),
                Workers: new PluginWorkerResourceSample(2, 4, 200L << 20, 5000, 0));
            PerformancePhaseSnapshot totals = new(Frequency: 1000, TotalEvents: 4000, OverflowEvents: 0,
                Phases: [new PerformancePhaseTotal("queue.worker", 80, 1200, 50, 0)]);

            string line = PerformanceMinuteFormatter.FormatSessionLine(start, end, totals);
            Dictionary<string, string> fields = ParseKeyValueTokens(line, expectedPrefix: "PERF_SESSION");
            Assert.Equal("610", fields["uptime_s"]);
            Assert.Equal("600.0", fields["elapsed_s"]);
            Assert.Equal("5.0GiB", fields["recheck_read"]);
            Assert.Equal("3.0GiB", fields["capture_read"]);
            Assert.Equal("128.0MiB", fields["capture_write"]);
            Assert.Equal("2.0GiB", fields["dl_bytes"]);
            Assert.Equal("1.0GiB", fields["gc_alloc"]);
            Assert.Equal("4000", fields["diag_events"]);
            Assert.Equal("queue.worker:1200.0ms", fields["diag_top"]);
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    [Fact]
    public void TsvFormatAndFileWriterWriteMatchingColumnsOnceAndRejectRelativePaths()
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-perf-minute-tsv-");
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            string[] headerColumns = PerformanceMinuteFormatter.TsvHeader.Split('\t');
            PerformanceMinuteDelta minute = BuildSampleDelta(isFinal: false);
            PerformanceMinuteDelta final = BuildSampleDelta(isFinal: true);
            string row1 = PerformanceMinuteFormatter.FormatTsvRow(in minute);
            string row2 = PerformanceMinuteFormatter.FormatTsvRow(in final);

            Assert.Equal(PerformanceMinuteFormatter.TsvColumns, headerColumns.Length);
            Assert.Equal(headerColumns.Length, row1.Split('\t').Length);
            Assert.Equal(headerColumns.Length, row2.Split('\t').Length);

            string tsvPath = Path.Combine(root, "sub", "minutes.tsv");
            Assert.True(PerformanceMinuteFileWriter.TryAppendTsvRow(tsvPath, row1, out Exception? err1));
            Assert.Null(err1);
            Assert.True(PerformanceMinuteFileWriter.TryAppendTsvRow(tsvPath, row2, out Exception? err2));
            Assert.Null(err2);

            string[] lines = File.ReadAllLines(tsvPath);
            Assert.Equal(3, lines.Length);
            Assert.Equal(PerformanceMinuteFormatter.TsvHeader, lines[0]);
            Assert.Equal(row1, lines[1]);
            Assert.Equal(row2, lines[2]);

            string[] row1Cols = lines[1].Split('\t');
            Assert.Equal("12:04:00", row1Cols[0]);
            Assert.Equal("240", row1Cols[1]);
            Assert.Equal("minute", row1Cols[2]);
            Assert.Equal("60.0", row1Cols[3]);
            Assert.Equal("12", row1Cols[4]);
            Assert.Equal("64", row1Cols[5]); // 64.0 MiB formatted as invariant "64"
            Assert.Equal(new[] { "", "", "" }, row1Cols[^6..^3]);
            Assert.Equal(new[] { "0", "0", "" }, row1Cols[^3..]);

            Assert.False(PerformanceMinuteFileWriter.TryAppendTsvRow("relative/minutes.tsv", row1, out Exception? relError));
            Assert.NotNull(relError);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("\n", 63)]
    [InlineData("\r\n", 63)]
    [InlineData("\n", 66)]
    [InlineData("\r\n", 66)]
    [InlineData("\n", 78)]
    [InlineData("\r\n", 78)]
    public void TsvUpgradePreservesLegacyBytesAndContinuesInOneSchemaFile(string newline, int oldColumns)
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-perf-minute-upgrade-");
        try
        {
            string path = Path.Combine(root, "minutes.tsv");
            string nextPath = Path.Combine(root, $"minutes.schema-{PerformanceMinuteFormatter.TsvColumns}.tsv");
            string legacyHeader = oldColumns switch
            {
                63 => PerformanceMinuteFormatter.LegacyTsvHeader,
                66 => PerformanceMinuteFormatter.PreviousTsvHeader,
                _ => PerformanceMinuteFormatter.MediaReadTsvHeader
            };
            PerformanceMinuteDelta minute = BuildSampleDelta(isFinal: false);
            PerformanceMinuteDelta final = BuildSampleDelta(isFinal: true);
            string row1 = PerformanceMinuteFormatter.FormatTsvRow(in minute);
            string row2 = PerformanceMinuteFormatter.FormatTsvRow(in final);
            string[] columns = row1.Split('\t');
            string legacyRow = string.Join('\t', oldColumns == 66
                ? columns[..63].Concat(columns[^6..^3]) : columns[..oldColumns]);
            byte[] legacy = System.Text.Encoding.UTF8.GetBytes(legacyHeader + newline + legacyRow + newline);
            File.WriteAllBytes(path, legacy);

            Assert.True(PerformanceMinuteFileWriter.TryAppendTsvRow(path, row1, out Exception? firstError), firstError?.Message);
            Assert.True(PerformanceMinuteFileWriter.TryAppendTsvRow(path, row2, out Exception? secondError), secondError?.Message);
            Assert.Equal(legacy, File.ReadAllBytes(path));
            Assert.Equal(new[] { PerformanceMinuteFormatter.TsvHeader, row1, row2 }, File.ReadAllLines(nextPath));
            Assert.Equal(2, Directory.GetFiles(root).Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TsvWriterRejectsUnknownSchemaAtConfiguredOrUpgradePath(bool atUpgradePath)
    {
        string root = TemporaryWorkspacePaths.CreateDirectory("meowchan-perf-minute-schema-");
        try
        {
            string path = Path.Combine(root, "minutes.tsv");
            string nextPath = Path.Combine(root, $"minutes.schema-{PerformanceMinuteFormatter.TsvColumns}.tsv");
            string legacyHeader = string.Join('\t', PerformanceMinuteFormatter.TsvHeader.Split('\t')[..63]);
            // Same column count as the legacy file, but not the exact supported legacy schema.
            string unknown = "time" + legacyHeader["zeit".Length..] + "\n";
            string invalidPath = atUpgradePath ? nextPath : path;
            if (atUpgradePath) File.WriteAllText(path, legacyHeader + "\n");
            File.WriteAllText(invalidPath, unknown);
            PerformanceMinuteDelta minute = BuildSampleDelta(isFinal: false);

            Assert.False(PerformanceMinuteFileWriter.TryAppendTsvRow(path, PerformanceMinuteFormatter.FormatTsvRow(in minute), out Exception? error));
            Assert.IsType<IOException>(error);
            Assert.Equal(unknown, File.ReadAllText(invalidPath));
            if (atUpgradePath) Assert.Equal(legacyHeader + "\n", File.ReadAllText(path));
            else Assert.False(File.Exists(nextPath));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void PhaseSummaryHandlesEmptyCountOnlyAndSanitizedPhaseNames()
    {
        PerformancePhaseSummary empty = PerformancePhaseSummary.FromSnapshot(new PerformancePhaseSnapshot(1000, 0, 0, []));
        Assert.Equal("none", empty.TopPhases);

        PerformancePhaseSummary countOnly = PerformancePhaseSummary.FromSnapshot(new PerformancePhaseSnapshot(1000, 15, 0,
        [
            new PerformancePhaseTotal("media.file.hash", 10, 0, 0, 0),
            new PerformancePhaseTotal("bad phase=name\t!", 5, 0, 0, 0)
        ]));
        Assert.Equal(10, countOnly.FileHashes);
        Assert.Equal("media.file.hash:10x,bad_phase_name__:5x", countOnly.TopPhases);
    }

    private static PerformanceMinuteDelta BuildSampleDelta(bool isFinal)
    {
        DateTimeOffset startTs = new(2026, 12, 5, 12, 3, 0, TimeSpan.Zero);
        DateTimeOffset endTs = new(2026, 12, 5, 12, 4, 0, TimeSpan.Zero);

        PerformanceMinuteReading previous = new(
            TimestampUtc: startTs,
            Uptime: TimeSpan.FromMilliseconds(180_700),
            Work: new PerformanceWorkTotals(10, 100L << 20, 0, 0, 200, 100, 10L << 20, 1L << 20,
                50, 48, 1, 1, 200L << 20, 100, 0, 2),
            Transfer: new TransferMeterTotals(200L << 20, 1L << 20, 200L << 20, 100L << 20, 100, 1),
            Queue: new QueueOccupancyReading(1, 0, 0, 200L << 20, 50),
            Runtime: new GcAndProcessReading(400L << 20, 500L << 20, 300L << 20, 500L << 20, 20L << 20, 60L << 20,
                100, 20, 4, 50, 1, 1, 900L << 20, 10_000, 34, 10, 0),
            Workers: new PluginWorkerResourceSample(2, 4, 210L << 20, 9_000, 1L << 20));

        PerformanceMinuteReading current = new(
            TimestampUtc: endTs,
            Uptime: TimeSpan.FromMilliseconds(240_700),
            Work: new PerformanceWorkTotals(22, 164L << 20, 1, 3L << 20, 241, 118, (10L << 20) + 1_572_864, (1L << 20) + (512L << 10),
                75, 70, 2, 3, 328L << 20, 145, 1, 3),
            Transfer: new TransferMeterTotals(330L << 20, (1L << 20) + (128L << 10), 328L << 20, 167L << 20, 160, 3),
            Queue: new QueueOccupancyReading(4, 12, 1, 328L << 20, 75),
            Runtime: new GcAndProcessReading(412L << 20, 512L << 20, (320L << 20) + (512L << 10), 596L << 20, 24L << 20, 64L << 20,
                140, 28, 5, 64, 2, 3, 952L << 20, 19_000, 36, 12, 3),
            // Lower cumulative worker CPU simulates a worker restart; delta must clamp to 0.
            Workers: new PluginWorkerResourceSample(2, 4, 220L << 20, 4_000, 2L << 20));

        // Frequency 10,000 ticks/sec => 10 ticks = 1 ms.
        PerformancePhaseSnapshot phaseDelta = new(Frequency: 10_000, TotalEvents: 105, OverflowEvents: 0, Phases:
        [
            new PerformancePhaseTotal("host.projection.capture", 12, 180, 30, 0),
            new PerformancePhaseTotal("registry.work-cache", 3, 45, 20, 0),
            new PerformancePhaseTotal("work.sql", 20, 0, 0, 20),
            new PerformancePhaseTotal("work.conditional", 28, 225, 40, 0),
            new PerformancePhaseTotal("queue.worker", 25, 4100, 500, 0),
            new PerformancePhaseTotal("media.file.hash", 13, 0, 0, 0),
            new PerformancePhaseTotal("media.manifest.parse", 3, 0, 0, 1200),
            new PerformancePhaseTotal("media.manifest.write", 1, 0, 0, 400)
        ]);

        return PerformanceMinuteDelta.Between(previous, current, phaseDelta, isFinal);
    }

    private static Dictionary<string, string> ParseKeyValueTokens(string line, string expectedPrefix)
    {
        string[] tokens = line.Split(' ');
        Assert.Equal(expectedPrefix, tokens[0]);
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        for (int index = 1; index < tokens.Length; index++)
        {
            string[] pair = tokens[index].Split('=');
            Assert.Equal(2, pair.Length);
            Assert.False(string.IsNullOrEmpty(pair[0]));
            Assert.False(string.IsNullOrEmpty(pair[1]));
            result.Add(pair[0], pair[1]);
        }
        return result;
    }
}
