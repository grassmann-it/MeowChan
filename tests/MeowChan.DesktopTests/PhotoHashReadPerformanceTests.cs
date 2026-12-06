using System.Diagnostics;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Performance;
using MeowChan.Gallery;
using Xunit.Abstractions;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class PhotoHashReadPerformanceTests(ITestOutputHelper output)
{
    [PhotoHashPerfFact]
    public void MeasuresColdWarmAndConcurrentIndexerOnALargeLocalLibrary() =>
        BooruComponentDispatcher.Run(async () =>
        {
            const int photos = 10_000;
            using TempDirectory profile = new();
            using TempDirectory source = new();
            new Config
            {
                DownloadPath = Path.Combine(profile.Path, "downloads"), SaveUrlsOnExit = false, BackgroundProfileEnabled = true,
                PhotoHashEnabled = true, PhotoHashStartupSeconds = 0, PhotoHashDistance = 8, PhotoHashCpuPercent = 100,
                ImportMaxFilesPerBatch = photos
            }.SaveConfig(profile.Path);
            await using DesktopSessionHost host = PhotoHashSessionTests.Open(profile.Path);
            host.SetWindowHiddenInTray(true);
            CancellationToken token = BooruComponentDispatcher.Cancellation;
            var entries = await PhotoHashSessionTests.ImportPhotosAsync(host, source.Path, photos, token);
            host.FolderHashingPaused = true;
            host.SetWindowHiddenInTray(false);

            long mediaBytes = 0;
            int builds = 0;
            host.PhotoReadReservedForTests = bytes => Interlocked.Add(ref mediaBytes, bytes);
            host.PhotoSnapshotBuildingForTests = () => Interlocked.Increment(ref builds);
            TaskCompletionSource pass = new(TaskCreationOptions.RunContinuationsAsynchronously);
            host.PhotoBackgroundPassFinishedForTests = () => pass.TrySetResult();
            List<double> uiGaps = [];
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            long tick = Stopwatch.GetTimestamp();
            timer.Tick += (_, _) =>
            {
                uiGaps.Add(Math.Max(0, Stopwatch.GetElapsedTime(tick).TotalMilliseconds - timer.Interval.TotalMilliseconds));
                tick = Stopwatch.GetTimestamp();
            };
            timer.Start();
            try
            {
                await Measure("cold-session", () => SearchSeries(count: 1));
                await SearchSeries(count: 8); // Ensure only known sources are used in the warm/mixed phases.
                await Measure("warm", () => SearchSeries(count: 64));
                await Measure("with-indexer", async () =>
                {
                    host.FolderHashingPaused = false;
                    List<(double Milliseconds, int Indexed)> samples = [];
                    do
                    {
                        samples.AddRange(await SearchSeries(count: 8));
                        if (!pass.Task.IsCompleted) await Task.Delay(100, token);
                    } while (!pass.Task.IsCompleted);
                    samples.AddRange(await SearchSeries(count: 1));
                    Assert.Equal(photos - 1, samples[^1].Indexed);
                    return samples;
                });
            }
            finally { timer.Stop(); }

            async Task<List<(double Milliseconds, int Indexed)>> SearchSeries(int count)
            {
                List<(double, int)> samples = new(count);
                for (int i = 0; i < count; i++)
                {
                    long start = Stopwatch.GetTimestamp();
                    var result = await host.FindSimilarPhotosAsync(entries[i % 8], token);
                    samples.Add((Stopwatch.GetElapsedTime(start).TotalMilliseconds, result.IndexedCount));
                    Assert.True(result.Status is PhotoHashSearchStatus.Indexing or PhotoHashSearchStatus.Ready);
                    Assert.Equal(photos - 1, result.EligibleCount);
                }
                return samples;
            }

            async Task Measure(string phase, Func<Task<List<(double Milliseconds, int Indexed)>>> action)
            {
                uiGaps.Clear();
                tick = Stopwatch.GetTimestamp();
                var osStart = ProcessDiskReadProbe.Capture();
                long mediaStart = Interlocked.Read(ref mediaBytes);
                int buildsStart = Volatile.Read(ref builds);
                var samples = await action();
                var disk = ProcessDiskReadProbe.Capture()?.Since(osStart);
                var ordered = samples.Select(sample => sample.Milliseconds).Order().ToArray();
                output.WriteLine($"pHash {phase}: n={ordered.Length} p50_ms={Percentile(50):F2} p95_ms={Percentile(95):F2} "
                    + $"max_ms={ordered[^1]:F2} media_read_reserved_bytes={Interlocked.Read(ref mediaBytes) - mediaStart} "
                    + $"os_read_bytes={disk?.Bytes} os_read_source={disk?.SourceId} ui_samples={uiGaps.Count} "
                    + $"ui_max_timer_excess_ms={uiGaps.DefaultIfEmpty().Max():F2} builds={Volatile.Read(ref builds) - buildsStart} "
                    + $"indexed={samples[0].Indexed}->{samples[^1].Indexed}/{photos - 1}");
                double Percentile(int percentile) => ordered[(int)Math.Ceiling(ordered.Length * percentile / 100d) - 1];
            }
        }, timeout: TimeSpan.FromMinutes(10));
}

internal sealed class PhotoHashPerfFactAttribute : FactAttribute
{
    public PhotoHashPerfFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("MEOWCHAN_PHASH_PERF") != "1")
            Skip = "Set MEOWCHAN_PHASH_PERF=1 for the 10,000-photo temporary-profile measurement.";
    }
}
