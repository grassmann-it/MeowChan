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

            long mediaBytes = 0, indexerFinishedAt = 0;
            int builds = 0;
            TaskCompletionSource firstIndexerRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource pass = new(TaskCreationOptions.RunContinuationsAsynchronously);
            host.PhotoReadReservedForTests = bytes => Interlocked.Add(ref mediaBytes, bytes);
            host.PhotoSnapshotBuildingForTests = () => Interlocked.Increment(ref builds);
            host.PhotoBackgroundPassFinishedForTests = () =>
            {
                Interlocked.CompareExchange(ref indexerFinishedAt, Stopwatch.GetTimestamp(), 0);
                pass.TrySetResult();
            };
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
                await Measure("cold-session", () => SearchSeries(count: 1, sourceCount: 1));
                await SearchSeries(count: 8, sourceCount: 8);
                await Measure("warm-partial", () => SearchSeries(count: 64, sourceCount: 8));

                // Start sampling when the indexer first reserves a read. Use a fixed
                // number of lookups so a baseline that preempts the pass can still finish.
                host.PhotoReadReservedForTests = bytes =>
                {
                    Interlocked.Add(ref mediaBytes, bytes);
                    firstIndexerRead.TrySetResult();
                };
                long indexingStart = Stopwatch.GetTimestamp();
                await Measure("with-indexer", async () =>
                {
                    host.FolderHashingPaused = false;
                    await firstIndexerRead.Task.WaitAsync(token);
                    return await SearchSeries(count: 64, sourceCount: 8, spaceRequests: true);
                });
                await Measure("indexer-drain", async () =>
                {
                    await pass.Task.WaitAsync(token);
                    return await SearchSeries(count: 1, sourceCount: 1, fullyIndexed: true);
                });
                output.WriteLine($"pHash indexer: elapsed_ms={Stopwatch.GetElapsedTime(indexingStart, Interlocked.Read(ref indexerFinishedAt)).TotalMilliseconds:F2}");

                host.FolderHashingPaused = true;
                // Visit 64 distinct, widely spaced sources twice, overflowing the eight-entry
                // rank cache even though the hash store and rank projection are already warm.
                await Measure("warm-full-rotating", () => SearchSeries(count: 128, sourceCount: 64, fullyIndexed: true));
            }
            finally { timer.Stop(); }

            async Task<List<(double Milliseconds, int Indexed)>> SearchSeries(int count, int sourceCount,
                bool fullyIndexed = false, bool spaceRequests = false)
            {
                List<(double, int)> samples = new(count);
                for (int i = 0; i < count; i++)
                {
                    int sourceIndex = i % sourceCount * 137 % photos;
                    long start = Stopwatch.GetTimestamp();
                    var result = await host.FindSimilarPhotosAsync(entries[sourceIndex], token);
                    samples.Add((Stopwatch.GetElapsedTime(start).TotalMilliseconds, result.IndexedCount));
                    Assert.True(result.Status is PhotoHashSearchStatus.Indexing or PhotoHashSearchStatus.Ready);
                    Assert.Equal(photos - 1, result.EligibleCount);
                    if (fullyIndexed)
                    {
                        Assert.Equal(PhotoHashSearchStatus.Ready, result.Status);
                        Assert.Equal(photos - 1, result.IndexedCount);
                    }
                    if (spaceRequests && i + 1 < count) await Task.Delay(100, token);
                }
                return samples;
            }

            async Task Measure(string phase, Func<Task<List<(double Milliseconds, int Indexed)>>> action)
            {
                uiGaps.Clear();
                long phaseStart = tick = Stopwatch.GetTimestamp();
                var osStart = ProcessDiskReadProbe.Capture();
                long mediaStart = Interlocked.Read(ref mediaBytes);
                int buildsStart = Volatile.Read(ref builds);
                var samples = await action();
                double phaseMilliseconds = Stopwatch.GetElapsedTime(phaseStart).TotalMilliseconds;
                var disk = ProcessDiskReadProbe.Capture()?.Since(osStart);
                var ordered = samples.Select(sample => sample.Milliseconds).Order().ToArray();
                output.WriteLine($"pHash {phase}: elapsed_ms={phaseMilliseconds:F2} n={ordered.Length} p50_ms={Percentile(50):F2} p95_ms={Percentile(95):F2} "
                    + $"max_ms={ordered[^1]:F2} media_read_reserved_bytes={Interlocked.Read(ref mediaBytes) - mediaStart} "
                    + $"os_read_bytes={disk?.Bytes} os_read_source={disk?.SourceId} ui_samples={uiGaps.Count} "
                    + $"ui_max_timer_excess_ms={uiGaps.DefaultIfEmpty().Max():F2} ui_stalls_over_16ms={uiGaps.Count(gap => gap > 16)} "
                    + $"builds={Volatile.Read(ref builds) - buildsStart} "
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
