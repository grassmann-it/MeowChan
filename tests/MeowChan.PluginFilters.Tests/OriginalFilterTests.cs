using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeowChan;
using MeowChan.Archive;
using MeowChan.Downloader;
using MeowChan.ExamplePlugins;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.PluginHost.Contracts;
using MeowChan.PluginFilters.Fixture;
using System.Diagnostics;
using MeowChan.PluginHost.Filters;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginSdk;
using MeowChan.Rules;
using MeowChan.Storage;
using MeowChan.Tests;
using Xunit.Abstractions;

namespace MeowChan.PluginFilters.Tests;

public sealed class OriginalFilterTests(ITestOutputHelper output)
{
    // Exercise the acquisition/stage/IPC/worker/catalog boundary, not just direct plugin parsers.
    [Theory]
    [InlineData("files", true)] [InlineData("files", false)]
    [InlineData("hashes", true)] [InlineData("hashes", false)]
    [InlineData("format", true)] [InlineData("format", false)]
    [InlineData("metadata", true)] [InlineData("metadata", false)]
    public async Task WaveFiltersUseVerifiedStageAndPersistTheirDecision(string kind, bool matches)
    {
        byte[] bytes = Png(8, 4);
        string assembly = kind switch {
            "files" => typeof(FileRulesFilter).Assembly.Location,
            "hashes" => typeof(HashBlocklistFilter).Assembly.Location,
            "format" => typeof(AnimationFormatFilter).Assembly.Location,
            _ => typeof(PngMetadataFilter).Assembly.Location
        };
        Dictionary<string, string> values = kind switch {
            "files" => new() { ["minimumBytes"] = matches ? bytes.Length.ToString() : (bytes.Length + 1).ToString(),
                ["nameMode"] = "exact", ["nameText"] = "original.png" },
            "hashes" => new() { ["blockedSha256"] = matches ? new string('0', 64) + "\n" + new string('1', 64)
                : new string('0', 64) + "\n" + Convert.ToHexString(SHA256.HashData(bytes)) },
            "format" => new() { ["format"] = matches ? "png" : "jpeg", ["animation"] = "static" },
            _ => new() { ["field"] = "parameters", ["presence"] = matches ? "absent" : "present" }
        };
        await using Harness h = await Harness.StartAsync(bytes, filterAssembly: assembly);
        DownloadItem item = await h.ItemAsync(values);
        string? expectedReason = kind switch { "files" => "below_minimum_bytes", "hashes" => "sha256_blocked",
            "format" => "format_mismatch", _ => "metadata_absent" };
        if (matches)
        {
            await h.RunAsync(item);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(item.DestinationPath));
            Assert.NotNull(await new MediaStore().TryRestoreAsync(item, CancellationToken.None));
        }
        else
        {
            MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
            Assert.True(error.IsNoMatch); Assert.Equal(expectedReason, error.ReasonCode);
            Assert.False(File.Exists(item.DestinationPath));
        }
        Assert.Equal(1, h.Transfers);
        Assert.Equal(kind is "format" or "metadata", h.ImageReads > 0);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
        CandidateDecision decision = Assert.Single(await h.Content.Catalog.GetDecisionsAsync(h.Resource));
        Assert.Equal(matches ? MediaSelectionOutcome.Selected : MediaSelectionOutcome.Excluded, decision.Selection.Outcome);
        await using ArchiveReader reader = await h.Content.OpenReaderAsync();
        Assert.Equal(1, (await reader.ReadThreadAsync(h.Resource))!.PostCount);
        MediaRuleStore reopened = new(h.Root.Path, h.Profile); await reopened.LoadAsync();
        Assert.Equal(values.OrderBy(pair => pair.Key), reopened.Resolve(h.Resource).ImageFilter.Parameters.OrderBy(pair => pair.Key));
    }

    [Theory]
    [InlineData("gif", true)] [InlineData("gif", false)]
    [InlineData("webp", true)] [InlineData("webp", false)]
    public async Task ActualGifAndWebpReachTheRealFormatWorkerDespitePngFilename(string format, bool matches)
    {
        byte[] bytes = WaveContainer(format);
        await using Harness h = await Harness.StartAsync(bytes, filterAssembly: typeof(AnimationFormatFilter).Assembly.Location);
        DownloadItem item = await h.ItemAsync(new() { ["format"] = format, ["animation"] = matches ? "animated" : "static" });
        if (matches)
        {
            await h.RunAsync(item);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(item.DestinationPath));
        }
        else
        {
            MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
            Assert.True(error.IsNoMatch); Assert.Equal("animation_mismatch", error.ReasonCode);
            Assert.False(File.Exists(item.DestinationPath));
        }
        Assert.Equal(1, h.Transfers); Assert.True(h.ImageReads > 0);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
        Assert.Equal(matches ? MediaSelectionOutcome.Selected : MediaSelectionOutcome.Excluded,
            Assert.Single(await h.Content.Catalog.GetDecisionsAsync(h.Resource)).Selection.Outcome);
    }

    [Theory]
    [InlineData("gif")] [InlineData("webp")]
    public async Task TruncatedAnimationIsTechnicalOmissionAfterActualWorkerRead(string format)
    {
        byte[] bytes = WaveContainer(format);
        // GIF trailer is missing; WebP retains its declared length via padding but its final
        // ANMF subchunk no longer fits. Both still have readable one-pixel canvas headers.
        if (format == "gif") bytes = bytes[..^1];
        else bytes[^7] = 255;
        await using Harness h = await Harness.StartAsync(bytes, filterAssembly: typeof(AnimationFormatFilter).Assembly.Location);
        DownloadItem item = await h.ItemAsync(new() { ["format"] = format, ["animation"] = "animated" });
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.False(error.IsNoMatch); Assert.True(h.ImageReads > 0);
        Assert.False(File.Exists(item.DestinationPath)); Assert.Equal(1, h.Transfers);
        Assert.Equal(MediaSelectionOutcome.TechnicalOmission,
            Assert.Single(await h.Content.Catalog.GetDecisionsAsync(h.Resource)).Selection.Outcome);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
    }

    [Theory]
    [InlineData("gif")] [InlineData("webp")]
    public async Task NewContainerPixelBudgetsStillRejectBeforeWorkerAssetRead(string format)
    {
        byte[] bytes = WaveContainer(format);
        if (format == "gif") { bytes[6] = 255; bytes[7] = 255; bytes[8] = 255; bytes[9] = 255; }
        else { bytes[24] = 255; bytes[25] = 255; bytes[26] = 255; bytes[27] = 255; bytes[28] = 255; bytes[29] = 255; }
        await using Harness h = await Harness.StartAsync(bytes, filterAssembly: typeof(AnimationFormatFilter).Assembly.Location);
        DownloadItem item = await h.ItemAsync(new() { ["format"] = format, ["animation"] = "animated" });
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.False(error.IsNoMatch); Assert.Equal("filter_image_pixel_limit", error.ReasonCode);
        Assert.Equal(0, h.ImageReads); Assert.False(File.Exists(item.DestinationPath));
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
    }

    [Theory]
    [InlineData("gif")] [InlineData("webp")]
    public async Task RevisionChangeDuringNewContainerReadNeverCommits(string format)
    {
        await using Harness h = await Harness.StartAsync(WaveContainer(format), filterAssembly: typeof(AnimationFormatFilter).Assembly.Location);
        DownloadItem item = await h.ItemAsync(new() { ["format"] = format, ["animation"] = "animated" });
        h.OnRead = () => h.Current = false;
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.False(error.IsNoMatch); Assert.True(h.ImageReads > 0);
        Assert.False(File.Exists(item.DestinationPath)); Assert.Equal(1, h.Transfers);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task StageSha1RemainsStrictEvenWithExplicitSizeMd5Permission(bool validSha1)
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4), filterAssembly: typeof(FileRulesFilter).Assembly.Location);
        StageIntegrityPolicy consent = new(h.Root.Path);
        string sha1 = Convert.ToBase64String(validSha1 ? SHA1.HashData(h.Bytes) : new byte[20]);
        DownloadItem item = await h.ItemAsync(new(), sha1, mismatch: true, integrityPolicy: consent);
        if (validSha1)
        {
            await h.RunAsync(item);
            Assert.Equal(h.Bytes, await File.ReadAllBytesAsync(item.DestinationPath));
            Assert.NotNull(await new MediaStore().TryRestoreAsync(item, CancellationToken.None));
        }
        else
        {
            MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
            Assert.False(error.IsNoMatch); Assert.Equal("filter_original_integrity", error.ReasonCode);
            Assert.False(File.Exists(item.DestinationPath));
            Assert.Equal(MediaSelectionOutcome.TechnicalOmission,
                Assert.Single(await h.Content.Catalog.GetDecisionsAsync(h.Resource)).Selection.Outcome);
        }
        Assert.Equal(1, h.Transfers); Assert.Equal(0, h.ImageReads);
        Assert.Equal(validSha1 ? 1 : 0, h.Evaluations);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
    }

    [Theory]
    [InlineData("missing-name", "original_name_unavailable")]
    [InlineData("unsupported-png", "unsupported_format")]
    [InlineData("broken-png", "invalid_png_structure")]
    public async Task TechnicalFilterOutcomesNeverBecomeIntentionalNoMatch(string kind, string reason)
    {
        byte[] bytes = kind == "unsupported-png" ? WaveContainer("gif") : Png(8, 4);
        if (kind == "broken-png") bytes[29] ^= 1; // Bad IHDR CRC, with a readable host canvas header.
        string assembly = kind == "missing-name" ? typeof(FileRulesFilter).Assembly.Location : typeof(PngMetadataFilter).Assembly.Location;
        await using Harness h = await Harness.StartAsync(bytes, filterAssembly: assembly);
        DownloadItem item = await h.ItemAsync(kind == "missing-name"
            ? new() { ["nameMode"] = "contains", ["nameText"] = "file" } : new(), originalName: null);
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.False(error.IsNoMatch); Assert.Equal(reason, error.ReasonCode);
        Assert.Equal(1, h.Transfers); Assert.Equal(1, h.Evaluations);
        Assert.False(File.Exists(item.DestinationPath));
        Assert.Equal(MediaSelectionOutcome.TechnicalOmission,
            Assert.Single(await h.Content.Catalog.GetDecisionsAsync(h.Resource)).Selection.Outcome);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
    }

    private sealed class StageIntegrityPolicy(string profile) : ISourceMediaIntegrityPolicy
    {
        private readonly SourceMediaIntegrityPolicySnapshot snapshot = new(profile, "fixture.source.stub", "stub", true, 1);
        public SourceMediaIntegrityPolicySnapshot GetSnapshot() => snapshot;
        public async ValueTask<MediaAcceptanceLease> AcquireAcceptanceLeaseAsync(long expectedRevision, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Assert.Equal(snapshot.Revision, expectedRevision);
            await Task.CompletedTask;
            return new StageAcceptanceLease(snapshot);
        }
        private sealed class StageAcceptanceLease(SourceMediaIntegrityPolicySnapshot value) : MediaAcceptanceLease(value)
        { public override ValueTask DisposeAsync() => ValueTask.CompletedTask; }
    }

    private static byte[] WaveContainer(string format)
    {
        if (format == "gif")
        {
            List<byte> gif = [.. Encoding.ASCII.GetBytes("GIF89a"), 1, 0, 1, 0, 128, 0, 0, 0, 0, 0, 255, 255, 255];
            for (int i = 0; i < 2; i++) gif.AddRange(new byte[] { 44, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 68, 1, 0 });
            gif.Add(59); return gif.ToArray();
        }
        byte[] Riff(string name, byte[] payload)
        {
            byte[] length = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)payload.Length);
            return Encoding.ASCII.GetBytes(name).Concat(length).Concat(payload)
                .Concat(payload.Length % 2 == 0 ? Array.Empty<byte>() : new byte[] { 0 }).ToArray();
        }
        List<byte> chunks = [.. Riff("VP8X", [2, 0, 0, 0, 0, 0, 0, 0, 0, 0]), .. Riff("ANIM", new byte[6])];
        for (int i = 0; i < 2; i++) chunks.AddRange(Riff("ANMF", new byte[16].Concat(Riff("VP8L", [47, 0, 0, 0, 0])).ToArray()));
        byte[] size = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(chunks.Count + 4));
        return Encoding.ASCII.GetBytes("RIFF").Concat(size).Concat(Encoding.ASCII.GetBytes("WEBP")).Concat(chunks).ToArray();
    }

    [Fact]
    public async Task RealWorkerMatchCommitsOneTransferSameBytesAndRestoresOffline()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new() { ["minimumWidth"] = "8", ["orientation"] = "landscape" });
        await h.RunAsync(item);
        Assert.Equal(1, h.Transfers);
        Assert.True(h.ImageReads > 0);
        Assert.Equal(h.Bytes, await File.ReadAllBytesAsync(item.DestinationPath));
        Assert.True(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
        MediaCommitResult? restored = await new MediaStore().TryRestoreAsync(item, CancellationToken.None);
        Assert.NotNull(restored);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(h.Bytes)), restored.Sha256, ignoreCase: true);
        await h.RunAsync(item);
        Assert.Equal(1, h.Transfers);
        await using ArchiveReader offline = await h.Content.OpenReaderAsync();
        Assert.Equal(1, (await offline.ReadThreadAsync(h.Resource))!.PostCount);
        Assert.Equal(MediaSelectionOutcome.Selected, (await h.Content.Catalog.GetDecisionsAsync(h.Resource)).Single().Selection.Outcome);
    }

    [Theory]
    [InlineData("minimumWidth", "9", "below_minimum_dimensions")]
    [InlineData("orientation", "portrait", "orientation_mismatch")]
    [InlineData("aspectRatio", "1", "aspect_ratio_mismatch")]
    public async Task RealWorkerNoMatchRetainsCaptureAndDurableDecisionWithoutFile(string key, string value, string reason)
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new() { [key] = value });
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.True(error.IsNoMatch); Assert.Equal(reason, error.ReasonCode);
        Assert.False(File.Exists(item.DestinationPath)); Assert.Equal(0, item.Thread.DownloadedMediaCount);
        await using ArchiveReader reader = await h.Content.OpenReaderAsync();
        Assert.Equal(1, (await reader.ReadThreadAsync(h.Resource))!.PostCount);
        CandidateDecision saved = (await h.Content.Catalog.GetDecisionsAsync(h.Resource)).Single();
        Assert.Equal(MediaSelectionOutcome.Excluded, saved.Selection.Outcome);
        Assert.Equal(reason, saved.Selection.FilterReason);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
    }

    [Fact]
    public async Task RevocationDuringActualChunkReadInvalidatesResultAndToken()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new());
        h.OnRead = () => h.Current = false;
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.False(error.IsNoMatch);
        Assert.False(File.Exists(item.DestinationPath));
        Assert.True(h.ImageReads > 0);
        Assert.Equal(MediaSelectionOutcome.TechnicalOmission, (await h.Content.Catalog.GetDecisionsAsync(h.Resource)).Single().Selection.Outcome);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Stage.ReadImageAsync(ImageDimensionsFilter.PluginId, h.LastToken!, 0, 1, h.Operation!, CancellationToken.None));
    }

    [Fact]
    public async Task MetadataDenialAndKnownByteLimitNeverRequestAnOriginal()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4), new FilterStageOptions { MaximumImageBytes = 16 });
        DownloadItem item = await h.ItemAsync(new());
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.Equal("filter_image_byte_limit", error.ReasonCode); Assert.Equal(0, h.Transfers);
        MediaSelectionResult textOnly = new MediaRuleResolver(new("text-only", new[] {
            new MediaRule(MediaRuleScope.Global, types: new MediaTypeSelection(MediaTypeSelectionMode.Selected, Array.Empty<string>())) {
                ImageFilter = new(MediaImageFilterMode.Plugin, ImageDimensionsFilter.PluginId, ImageDimensionsFilter.FilterKey) }
        })).Evaluate(h.Resource, ".png", h.Bytes.Length);
        Assert.Equal(MediaSelectionOutcome.Excluded, textOnly.Outcome);
    }

    [Fact]
    public async Task PixelLimitAndMalformedHeadersAreTechnicalOmissionsBeforeWorker()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4), new FilterStageOptions { MaximumDecodedPixels = 16 });
        DownloadItem item = await h.ItemAsync(new());
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.Equal("filter_image_pixel_limit", error.ReasonCode); Assert.Equal(0, h.ImageReads);
        Assert.False(File.Exists(item.DestinationPath));
        await using Harness notMedia = await Harness.StartAsync(new byte[] {1,2,3,4,5});
        await Assert.ThrowsAsync<InvalidDataException>(async () => await notMedia.RunAsync(await notMedia.ItemAsync(new())));
        Assert.Equal(0, notMedia.ImageReads);
        // A PNG signature passes the transport check but has no valid image header.
        await using Harness broken = await Harness.StartAsync(Png(8, 4)[..8]);
        MediaFilterOmissionException badHeader = await Assert.ThrowsAsync<MediaFilterOmissionException>(async () => await broken.RunAsync(await broken.ItemAsync(new())));
        Assert.Equal("filter_image_header", badHeader.ReasonCode); Assert.False(badHeader.IsNoMatch);
    }

    [Fact]
    public async Task StoreRechecksBindingAfterCopyBeforePublishingAndLeavesExistingAsset()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new());
        byte[] foreign = Encoding.UTF8.GetBytes("existing foreign media");
        Directory.CreateDirectory(Path.GetDirectoryName(item.DestinationPath)!);
        await File.WriteAllBytesAsync(item.DestinationPath, foreign);
        h.OnResult = () => h.Current = false;
        await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.Equal(foreign, await File.ReadAllBytesAsync(item.DestinationPath));
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
    }

    [Fact]
    public async Task RestartCleansOnlyJournalOwnedUncommittedStages()
    {
        using TempDirectory root = new(); using ProfileLease profile = ProfileLease.Acquire(root.Path);
        string stages = Path.Combine(root.Path, "filter-stages"); Directory.CreateDirectory(stages);
        string id = Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(Path.Combine(stages, "stage-" + id + ".json"), JsonSerializer.Serialize(new {
            Owner = "MeowChan original filter stage v1", Id = id, Resource = "x", MediaId = "x", PluginId = "x", ExecutionRevision = "1", ConfigurationRevision = "1", GrantRevision = "1", Generation = 1, RuleRevision = "1", Sha256 = "ignored", Size = 4
        }));
        await File.WriteAllTextAsync(Path.Combine(stages, "stage-" + id + ".bytes"), "part");
        string foreign = Path.Combine(stages, "foreign.bytes"); await File.WriteAllTextAsync(foreign, "keep");
        string archived = Path.Combine(root.Path, "saved.png"); await File.WriteAllBytesAsync(archived, Png(2, 2));
        await using FilterStageCoordinator coordinator = new(root.Path, profile);
        Assert.Equal(1, coordinator.Snapshot.RecoveredStages); Assert.True(File.Exists(foreign)); Assert.True(File.Exists(archived));
        Assert.False(File.Exists(Path.Combine(stages, "stage-" + id + ".bytes")));
    }

    [Fact]
    public async Task RuleSettingsRoundTripPreservesPerRuleParametersAndScope()
    {
        using TempDirectory root = new(); using ProfileLease lease = ProfileLease.Acquire(root.Path);
        MediaRuleStore store = new(root.Path, lease); await store.LoadAsync();
        await store.SaveAsync(new[] { new MediaRule(MediaRuleScope.ForBoard("stub", "g")) {
            ImageFilter = new(MediaImageFilterMode.Plugin, ImageDimensionsFilter.PluginId, "dimensions", parameters: new Dictionary<string,string> { ["minimumWidth"] = "700" }) } });
        MediaRuleStore restored = new(root.Path, lease); await restored.LoadAsync();
        EffectiveMediaRule effective = restored.Resolve(new ResourceId("stub", "g", "1"));
        Assert.Equal("700", effective.ImageFilter.Parameters["minimumWidth"]);
        Assert.Equal(MediaRuleScope.ForBoard("stub", "g"), effective.ImageFilterOrigin!.Scope);
    }

    [Fact]
    public async Task BundledResourceHelperConsumesTheSameBytesThroughRealWorker()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4), resourceFilter: true);
        DownloadItem item = await h.ItemAsync(new());
        await h.RunAsync(item);
        Assert.Equal(1, h.Transfers); Assert.Equal(h.Bytes, await File.ReadAllBytesAsync(item.DestinationPath));
        string workers = Path.Combine(h.Root.Path, "workers"), stages = Path.Combine(h.Root.Path, "filter-stages");
        string[] Files(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
        object Receipt(string path)
        {
            string relative = Path.GetRelativePath(h.Root.Path, path);
            try { return new { path = relative, bytes = new FileInfo(path).Length,
                sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) }; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { return new { path = relative, receipt_error = error.Message }; }
        }
        void Record(string boundary, TimeSpan elapsed, string[] workerFiles, string[] stageFiles) => output.WriteLine("FILTER-TEMPORARY " + JsonSerializer.Serialize(new
        {
            boundary, profile = h.Root.Path, cached_worker_bytes = h.Manager.GetTemporaryBytes(),
            elapsed_ms = elapsed.TotalMilliseconds, cache_deadline_ms = TestWait.Timeout.TotalMilliseconds,
            worker_files = workerFiles.Select(Receipt).ToArray(), stage_files = stageFiles.Select(Receipt).ToArray(), stage = h.Stage.Snapshot,
            worker = h.Worker.Snapshot
        }));

        // EvaluateAsync's finally deletes the helper copies before the worker replies.
        // Real files must be gone now; do not turn physical cleanup into an eventual gate.
        string[] workerFilesAfterRun = Files(workers), stageFilesAfterRun = Files(stages);
        Record("run-completed-before-cache-wait", TimeSpan.Zero, workerFilesAfterRun, stageFilesAfterRun);
        Assert.Empty(workerFilesAfterRun);
        Assert.Empty(stageFilesAfterRun);

        // GetTemporaryBytes exposes the last bounded one-second scan, not a fresh
        // directory read (PluginHost README). Only this sampled statistic may settle.
        Stopwatch elapsed = Stopwatch.StartNew();
        while (h.Manager.GetTemporaryBytes() != 0 && elapsed.Elapsed < TestWait.Timeout)
            await Task.Delay(5);
        string[] workerFilesAfterWait = Files(workers), stageFilesAfterWait = Files(stages);
        Record("cache-wait-finished", elapsed.Elapsed, workerFilesAfterWait, stageFilesAfterWait);
        Assert.Empty(workerFilesAfterWait);
        Assert.Empty(stageFilesAfterWait);
        Assert.Equal(0, h.Manager.GetTemporaryBytes());
    }

    [Fact]
    public async Task ResourceHelperTimeoutKillsOwnDescendantsAndCleansBothCopies()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4), resourceFilter: true,
            workerOptions: new PluginWorkerOptions { OperationTimeout = TimeSpan.FromSeconds(2), CancellationGrace = TimeSpan.FromMilliseconds(250) });
        DownloadItem item = await h.ItemAsync(new() { ["mode"] = "hang" });
        Task run = h.RunAsync(item);
        string workers = Path.Combine(h.Root.Path, "workers"); string? pidFile = null;
        await TestWait.UntilAsync(() => (pidFile = Directory.GetFiles(workers, "helper-pids", SearchOption.AllDirectories).FirstOrDefault()) != null);
        int[] pids = (await File.ReadAllTextAsync(pidFile!)).Split(',').Select(int.Parse).ToArray();
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => run);
        Assert.False(error.IsNoMatch); Assert.False(File.Exists(item.DestinationPath));
        await TestWait.UntilAsync(() => pids.All(pid => !Alive(pid)));
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "workers"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task WorkerCrashLeavesTechnicalDecisionAndNoPublishedBytes()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4), resourceFilter: true);
        DownloadItem item = await h.ItemAsync(new() { ["mode"] = "crash" });
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.False(error.IsNoMatch); Assert.False(File.Exists(item.DestinationPath));
        Assert.Equal(MediaSelectionOutcome.TechnicalOmission, (await h.Content.Catalog.GetDecisionsAsync(h.Resource)).Single().Selection.Outcome);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
    }

    [Fact]
    public async Task WorkerCopiesCountAgainstTheSharedTemporaryBudget()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4), new FilterStageOptions { MaximumImageBytes = 1024, MaximumTemporaryBytes = 16384 },
            resourceFilter: true, workerOptions: new PluginWorkerOptions { MaximumTemporaryBytes = 16384, OperationTimeout = TimeSpan.FromSeconds(5) });
        DownloadItem item = await h.ItemAsync(new() { ["mode"] = "temp" });
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.False(error.IsNoMatch); Assert.Equal("temporary-limit", error.ReasonCode);
        Assert.False(File.Exists(item.DestinationPath)); Assert.Equal(0, h.Manager.GetTemporaryBytes());
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public async Task StagingDirectoryScansAreIndependentOfAcceptedReadCount(int bytesPerRead)
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        h.ContentFactory = bytes => new StreamContent(new TrickleStream(bytes, bytesPerRead));
        DownloadItem item = await h.ItemAsync(new());
        long before = h.Stage.DirectoryScanCount;
        await h.RunAsync(item);
        long scans = h.Stage.DirectoryScanCount - before;
        int reads = (h.Bytes.Length + bytesPerRead - 1) / bytesPerRead;
        Assert.True(File.Exists(item.DestinationPath));
        // Admission, pre-publication and cleanup are the only inventories, regardless
        // of source reads and worker asset reads. Snapshot also stays entirely in memory.
        Assert.Equal(3, scans);
        for (int i = 0; i < reads; i++) Assert.Equal(0, h.Stage.Snapshot.StagedBytes);
        Assert.Equal(before + scans, h.Stage.DirectoryScanCount);
    }

    [Fact]
    public async Task TrickledReadsStillEnforceTheTemporaryBudget()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4), new FilterStageOptions { MaximumImageBytes = 1024, MaximumTemporaryBytes = 1024 });
        h.ContentFactory = bytes => new StreamContent(new TrickleStream(bytes, 3));
        DownloadItem item = await h.ItemAsync(new());
        // Pre-fill the stage directory so the very next accepted read exceeds the shared limit.
        await File.WriteAllBytesAsync(Path.Combine(h.Root.Path, "filter-stages", "unrelated.bin"), new byte[1024]);
        MediaFilterOmissionException error = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.False(error.IsNoMatch); Assert.Equal("filter_temp_limit", error.ReasonCode);
        Assert.False(File.Exists(item.DestinationPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShortReadAuthorizationAndSourceFailureCannotLeaveUnchargedPayload(bool failSource)
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        h.ContentFactory = bytes => new StreamContent(new TrickleStream(bytes, 1, position => {
            if (position != 4) return;
            if (failSource) throw new IOException("deterministic source read failure");
            h.Current = false;
        }));
        DownloadItem item = await h.ItemAsync(new());
        MediaFilterOmissionException failure = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.Equal(failSource ? "filter_stage_io" : "filter_binding_changed", failure.ReasonCode);
        Assert.Equal(0, h.Evaluations); Assert.False(File.Exists(item.DestinationPath));
        Assert.Equal(0, h.Stage.Snapshot.StagedBytes);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
    }

    [Fact]
    public async Task SuccessfulFilterStillCannotPublishWithoutCapacityForItsTargetCopy()
    {
        byte[] bytes = Png(8, 4).Concat(new byte[8192]).ToArray();
        await using Harness h = await Harness.StartAsync(bytes,
            new FilterStageOptions { MaximumImageBytes = 12000, MaximumTemporaryBytes = 16000 });
        DownloadItem item = await h.ItemAsync(new());
        MediaFilterOmissionException failure = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.Equal("filter_temp_limit", failure.ReasonCode); Assert.Equal(1, h.Evaluations);
        Assert.False(File.Exists(item.DestinationPath)); Assert.Equal(0, h.Stage.Snapshot.StagedBytes);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
    }

    [Fact]
    public async Task JournalsAndTheirReplacementCountBeforeTargetCopyIsCreated()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new());
        long beforeCopy = 0;
        h.OnResult = () => {
            string directory = Path.Combine(h.Root.Path, "filter-stages");
            long actual = Directory.GetFiles(directory).Sum(path => new FileInfo(path).Length);
            beforeCopy = h.Stage.Snapshot.StagedBytes;
            Assert.Equal(actual, beforeCopy); Assert.True(beforeCopy > h.Bytes.Length);
        };
        await h.RunAsync(item);
        Assert.True(beforeCopy > 0); Assert.Equal(0, h.Stage.Snapshot.StagedBytes);
    }

    [Fact]
    public async Task FailedPendingJournalDeletionKeepsRecoveryJournalAndBlocksAdmission()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new());
        string? pending = null;
        h.OnResult = () => {
            string journal = Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages"), "*.json").Single();
            pending = journal + ".next";
            Directory.CreateDirectory(pending); File.WriteAllText(Path.Combine(pending, "keep"), "x");
        };
        MediaFilterOmissionException failure = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.Equal("filter_stage_cleanup_io", failure.ReasonCode);
        Assert.False(File.Exists(item.DestinationPath)); Assert.NotNull(pending);
        Assert.True(File.Exists(pending![..^5])); Assert.False(h.Stage.BudgetIsCurrent);
        Assert.True(h.Stage.Snapshot.StagedBytes > 0);
        h.OnResult = null;
        MediaFilterOmissionException admission = await Assert.ThrowsAsync<MediaFilterOmissionException>(async () => {
            await using IOriginalMediaFilterLease lease = await item.Filter!.AcquireAsync(item, CancellationToken.None);
        });
        Assert.Equal("filter_temp_limit", admission.ReasonCode);
    }

    [Fact]
    public async Task RecoveryPreservesAndChargesAJournalWhoseTargetCannotBeRecovered()
    {
        using TempDirectory root = new(); using ProfileLease profile = ProfileLease.Acquire(root.Path);
        string directory = Path.Combine(root.Path, "filter-stages"); Directory.CreateDirectory(directory);
        string id = Guid.NewGuid().ToString("N"), journal = Path.Combine(directory, "stage-" + id + ".json");
        string foreign = Path.Combine(root.Path, "foreign.bin"); await File.WriteAllBytesAsync(foreign, new byte[100]);
        await File.WriteAllTextAsync(journal, JsonSerializer.Serialize(new {
            Owner = "MeowChan original filter stage v1", Id = id, Resource = "x", MediaId = "x", PluginId = "x", ExecutionRevision = "1",
            ConfigurationRevision = "1", GrantRevision = "1", Generation = 1, RuleRevision = "1", Sha256 = "ignored", Size = 100,
            Destination = Path.Combine(root.Path, "destination.png"), TargetTemporary = foreign
        }));
        await using FilterStageCoordinator coordinator = new(root.Path, profile);
        Assert.Equal(0, coordinator.Snapshot.RecoveredStages);
        Assert.True(coordinator.Snapshot.StagedBytes > new FilterStageOptions().MaximumTemporaryBytes);
        Assert.True(File.Exists(journal)); Assert.Equal(100, new FileInfo(foreign).Length);
    }

    [Theory]
    [InlineData(1022)]
    [InlineData(1023)]
    public async Task EveryOwnCreateRespectsThe1024FileCapIncludingPendingJournal(int existing)
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new());
        string directory = Path.Combine(h.Root.Path, "filter-stages");
        for (int i = 0; i < existing; i++) await File.WriteAllBytesAsync(Path.Combine(directory, "foreign-" + i), []);
        List<int> counts = [];
        h.Stage.FileCreatedForTest = () => {
            int count = Directory.GetFiles(directory).Length;
            counts.Add(count); Assert.InRange(count, 0, 1024);
        };
        var failure = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.Equal("filter_temp_limit", failure.ReasonCode); Assert.NotEmpty(counts);
        Assert.Contains(1024, counts); Assert.Equal(existing, Directory.GetFiles(directory).Length);
        Assert.Equal(0, h.Evaluations); Assert.False(File.Exists(item.DestinationPath));
    }

    [Fact]
    public async Task HeldTargetCopyCannotHideRetainedBytesFromASecondActiveStage()
    {
        byte[] bytes = Png(8, 4).Concat(new byte[32768]).ToArray();
        await using Harness h = await Harness.StartAsync(bytes,
            new FilterStageOptions { MaximumImageBytes = 65536, MaximumTemporaryBytes = 131072 },
            workerOptions: new PluginWorkerOptions { MaximumTemporaryBytes = 131072, WorkspaceByteQuota = 4096 });
        DownloadItem item = await h.ItemAsync(new());
        string foreign = Path.Combine(h.Root.Path, "filter-stages", "retained.bin");
        await File.WriteAllBytesAsync(foreign, new byte[8192]);
        await using IOriginalMediaFilterLease first = await item.Filter!.AcquireAsync(item, CancellationToken.None);
        await using IOriginalMediaFilterLease second = await item.Filter.AcquireAsync(item, CancellationToken.None);
        TaskCompletionSource sourceHeld = new(TaskCreationOptions.RunContinuationsAsynchronously), sourceResume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource copyHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim copyResume = new();
        using HeldPayloadStream source = new(bytes, sourceHeld, sourceResume);
        MediaStore store = new((from, to, overwrite) => {
            if (!overwrite && from.EndsWith(".part", StringComparison.Ordinal))
            {
                copyHeld.TrySetResult();
                if (!copyResume.Wait(TimeSpan.FromSeconds(10))) throw new IOException("Held target copy was not released.");
            }
            File.Move(from, to, overwrite);
        });
        Task<MediaCommitResult> secondRun = second.CommitAsync(item, source, new MediaStore(), (_, _) => Task.CompletedTask, CancellationToken.None);
        Task<MediaCommitResult>? firstRun = null;
        try
        {
            await sourceHeld.Task.WaitAsync(TimeSpan.FromSeconds(5));
            firstRun = Task.Run(async () =>
            {
                using MemoryStream firstSource = new(bytes);
                return await first.CommitAsync(item, firstSource, store, (_, _) => Task.CompletedTask, CancellationToken.None);
            });
            await copyHeld.Task.WaitAsync(TimeSpan.FromSeconds(5));
            long charge = h.Manager.TemporaryBudget.Total;
            long files = Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")).Sum(path => new FileInfo(path).Length);
            // Includes both stages, both journals, the retained file, the full target
            // copy outside filter-stages, and the accepted worker workspace quota.
            Assert.True(h.Stage.Snapshot.StagedBytes >= files + bytes.Length);
            Assert.Equal(h.Stage.Snapshot.StagedBytes + 4096, charge);
            h.Manager.TemporaryBudget.Limit(charge);
            sourceResume.TrySetResult();
            MediaFilterOmissionException denied = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => secondRun);
            Assert.Equal("filter_temp_limit", denied.ReasonCode);
            Assert.Equal(charge, h.Manager.TemporaryBudget.Total);
            Assert.False(File.Exists(item.DestinationPath));
            copyResume.Set(); await firstRun.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(item.DestinationPath));
            Assert.Equal(8192, new FileInfo(foreign).Length);
        }
        finally
        {
            sourceResume.TrySetResult(); copyResume.Set();
            if (firstRun != null) { try { await firstRun.WaitAsync(TimeSpan.FromSeconds(10)); } catch (Exception) { } }
            try { await secondRun.WaitAsync(TimeSpan.FromSeconds(10)); } catch (Exception) { }
        }
    }

    private sealed class HeldPayloadStream(byte[] bytes, TaskCompletionSource held, TaskCompletionSource resume) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position >= 1024) { held.TrySetResult(); await resume.Task.WaitAsync(token); }
            return await base.ReadAsync(buffer[..Math.Min(1024, buffer.Length)], token);
        }
    }

    private sealed class TrickleStream(byte[] bytes, int maximum, Action<int>? beforeRead = null) : Stream
    {
        private int _position;
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => bytes.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            beforeRead?.Invoke(_position);
            int count = Math.Min(Math.Min(buffer.Length, maximum), bytes.Length - _position);
            bytes.AsSpan(_position, count).CopyTo(buffer); _position += count; return count;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task TwoCheckSlotsHaveCancellableAdmissionAndDoNotStopNormalOriginals()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new());
        await using IOriginalMediaFilterLease first = await item.Filter!.AcquireAsync(item, CancellationToken.None);
        await using IOriginalMediaFilterLease second = await item.Filter.AcquireAsync(item, CancellationToken.None);
        using CancellationTokenSource cancelled = new();
        Task<IOriginalMediaFilterLease> waiting = item.Filter.AcquireAsync(item, cancelled.Token);
        Assert.Equal(2, h.Stage.Snapshot.ActiveChecks); Assert.Equal(1, h.Stage.Snapshot.WaitingChecks);
        DownloadItem ordinary = new(item.DownloadUri, item.DestinationPath + ".normal", item.ImageBoard, item.Thread, "normal", item.ExpectedSize, item.ExpectedMd5);
        await h.RunAsync(ordinary); Assert.True(File.Exists(ordinary.DestinationPath));
        cancelled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(0, h.Stage.Snapshot.WaitingChecks);
    }

    [Theory]
    [InlineData("rule")]
    [InlineData("watch")]
    public async Task RevisionChangeAfterRealResultNeverPublishes(string changed)
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new());
        if (changed == "rule") h.BeforeResult = async () => { await h.Content.Rules.SaveAsync(Array.Empty<MediaRule>()); };
        else h.OnResult = () => h.Current = false;
        await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item));
        Assert.False(File.Exists(item.DestinationPath));
    }

    [Fact]
    public async Task TokenRejectsWrongPluginOperationOversizedChunksAndEscapedOffsets()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new());
        h.CheckReadAuthorization = true;
        await h.RunAsync(item);
        Assert.True(h.ImageReads > 0);
    }

    [Theory]
    [InlineData("crash-before-commit", 91)]
    [InlineData("crash-store-copy", 92)]
    public async Task HostProcessCrashAfterWorkerResultRecoversRealStageUnderNewProfileLease(string mode, int exitCode)
    {
        using TempDirectory probe = new(); string marker = Path.Combine(probe.Path, "state.json");
        string executable = Path.Combine(AppContext.BaseDirectory, "MeowChan.PluginFilters.Tests" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        using Process child = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = false, ArgumentList = { mode, marker } })!;
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(exitCode, child.ExitCode);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(marker));
        string root = document.RootElement.GetProperty("Root").GetString()!, destination = document.RootElement.GetProperty("Destination").GetString()!;
        int worker = document.RootElement.GetProperty("Worker").GetInt32();
        try
        {
            await TestWait.UntilAsync(() => !Alive(worker));
            Assert.False(File.Exists(destination));
            Assert.Single(Directory.GetFiles(Path.Combine(root, "filter-stages"), "*.bytes"));
            if (mode == "crash-store-copy") Assert.Single(Directory.GetFiles(Path.GetDirectoryName(destination)!, ".meowchan-media-*.part"));
            using ProfileLease lease = ProfileLease.Acquire(root);
            await using FilterStageCoordinator restarted = new(root, lease);
            Assert.Equal(1, restarted.Snapshot.RecoveredStages);
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "filter-stages"), "*.bytes"));
            if (Directory.Exists(Path.GetDirectoryName(destination)!)) Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(destination)!, ".meowchan-media-*.part"));
            // Child crashed via Environment.Exit while ArchiveCatalog held an active WAL session;
            // recover the inherited WAL under the new lease before opening the passive read-only ArchiveReader.
            await using (ArchiveCatalog recovered = await ArchiveCatalog.OpenAsync(root, lease)) { }
            await using ArchiveReader reader = await ArchiveReader.OpenAsync(root);
            Assert.Equal(1, (await reader.ReadThreadAsync(new("stub", "g", "123")))!.PostCount);
        }
        finally { Directory.Delete(root, true); }
    }

    internal static async Task CrashProbeAsync(string mode, string marker)
    {
        Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new());
        await File.WriteAllTextAsync(marker, JsonSerializer.Serialize(new { Root = h.Root.Path, Destination = item.DestinationPath, Worker = h.Worker.Snapshot.ProcessId }));
        if (mode == "crash-before-commit") h.OnResult = () => Environment.Exit(91);
        await h.RunAsync(item, mode == "crash-store-copy" ? new MediaStore((_, _, _) => Environment.Exit(92)) : null);
        throw new InvalidOperationException("The crash fixture did not reach the worker result boundary.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOmissionPersistenceAlwaysReleasesAdmissionSlot(bool cancelled)
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4), new FilterStageOptions { MaximumImageBytes = 16 });
        DownloadItem item = await h.ItemAsync(new());
        CandidateDecision decision = (await h.Content.Catalog.GetDecisionsAsync(h.Resource)).Single();
        item.Filter = ((IOriginalMediaFilterFactory)h.Stage).Create(item, decision, () => true,
            (_, _, _, _) => Task.FromException(cancelled ? new OperationCanceledException("fixture cancelled write") : new IOException("fixture failed decision write")));
        if (cancelled) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => item.Filter.AcquireAsync(item, CancellationToken.None));
        else await Assert.ThrowsAsync<IOException>(() => item.Filter.AcquireAsync(item, CancellationToken.None));
        Assert.Equal(0, h.Stage.Snapshot.ActiveChecks); Assert.True(item.Filter.CanStart);
    }

    [Fact]
    public async Task RecoveryDoesNotOpenUnixFifosAndRecoversAtomicPendingJournal()
    {
        if (OperatingSystem.IsWindows()) return;
        using TempDirectory root = new(); using ProfileLease profile = ProfileLease.Acquire(root.Path);
        string stages = Path.Combine(root.Path, "filter-stages"); Directory.CreateDirectory(stages);
        string fifo = Path.Combine(stages, "stage-" + Guid.NewGuid().ToString("N") + ".json");
        Assert.Equal(0, MkFifo(fifo, 384));
        string id = Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(Path.Combine(stages, "stage-" + id + ".json.next"), JsonSerializer.Serialize(new { Owner = "MeowChan original filter stage v1", Id = id }));
        FilterStageCoordinator stage = await Task.Run(() => new FilterStageCoordinator(root.Path, profile)).WaitAsync(TimeSpan.FromSeconds(30));
        await using (stage) { Assert.Equal(1, stage.Snapshot.RecoveredStages); Assert.True(File.Exists(fifo)); }
    }

    [Fact]
    public async Task VariantManifestsKeepRawIdsAndRestoreCollidingPairsIndependently()
    {
        using TempDirectory root = new(); using StubImageBoard board = new(); ProbeThread thread = new(board.Board, new("https://stub.test/g/thread/123"));
        string firstPath = StorageLayout.GetMediaPath(root.Path, "stub", "g", "123", "x--preview", ".png", "original");
        string secondPath = StorageLayout.GetMediaPath(root.Path, "stub", "g", "123", "x", ".png", "preview");
        Assert.NotEqual(firstPath, secondPath); Assert.Equal(StorageLayout.GetMediaPath(root.Path, "stub", "g", "123", "x--preview", ".png"), firstPath);
        DownloadItem first = new(new("https://stub.test/a"), firstPath, board, thread, "x--preview", null, null, null, null, "original");
        DownloadItem second = new(new("https://stub.test/b"), secondPath, board, thread, "x", null, null, null, null, "preview");
        MediaStore store = new();
        using (MemoryStream firstSource = new(new byte[] {1,2}))
            await store.CommitAsync(first, firstSource, CancellationToken.None);
        using (MemoryStream secondSource = new(new byte[] {3,4}))
            await store.CommitAsync(second, secondSource, CancellationToken.None);
        MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(Path.GetDirectoryName(firstPath)!);
        Assert.Contains(snapshot.GetPage(0, 10), asset => asset.MediaIdentifier == "x--preview" && asset.Variant == "original");
        Assert.Contains(snapshot.GetPage(0, 10), asset => asset.MediaIdentifier == "x" && asset.Variant == "preview");
        Assert.NotNull(await new MediaStore().TryRestoreAsync(first, CancellationToken.None));
        Assert.NotNull(await new MediaStore().TryRestoreAsync(second, CancellationToken.None));
        Assert.Equal(new byte[] {1,2}, await File.ReadAllBytesAsync(firstPath)); Assert.Equal(new byte[] {3,4}, await File.ReadAllBytesAsync(secondPath));
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MkFifo(string path, uint mode);

    [Fact]
    public async Task ContentQueueNoMatchIsNotDownloadedAndNeverAutomaticallyRetriedAfterRestore()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new() { ["orientation"] = "portrait" });
        await h.Content.BindAsync(h.Thread, h.Root.Path, restored: false);
        WorkStateStore work = new(h.Root.Path, h.Profile);
        await using DownloadQueue queue = new(2, long.MaxValue); queue.ConfigureWorkState(work);
        await using Registry registry = new(Array.Empty<IImageBoard>(), queue, h.Root.Path, TimeSpan.FromMinutes(1), 60,
            persistSession: false, contentRuntime: h.Content, workStore: work);
        // Start the actual queue/runtime composition before any profile-bound producer work.
        // Seed the intent afterwards: this test owns the explicit thread/queue schedule, not a Registry watch.
        await registry.StartAsync(h.Profile);
        WorkResource resource = work.CommitIntent(new() { Url = h.Thread.Url, OutputRoot = h.Root.Path, Generation = 1, Intent = WorkIntent.Watching, IsThread = true });
        queue.BindWork(h.Thread, resource);
        try
        {
            await h.Thread.CaptureAndEnqueueAsync(queue, item);
            await queue.WaitForIdleAsync();
            Assert.Equal(MediaWorkStatus.Excluded, work.LoadMedia(resource.Url, 1).Single().Status);
            Assert.Equal(0, h.Thread.DownloadedMediaCount); Assert.Equal(ThreadActivity.Finished, h.Thread.Activity);
            Assert.Equal(0, queue.RequestMediaRetry(h.Thread));
            await h.Thread.CaptureAndEnqueueAsync(queue, item); await queue.WaitForIdleAsync();
            Assert.Equal(1, h.Transfers);
        }
        finally { await queue.StopAllAsync(); await registry.StopAsync(); }
        ContentThread restored = new(h.Thread.Board, h.Thread.ThreadUri);
        await h.Content.BindAsync(restored, h.Root.Path, restored: true);
        await using DownloadQueue restarted = new(2, long.MaxValue); restarted.ConfigureWorkState(new WorkStateStore(h.Root.Path, h.Profile)); restarted.BindWork(restored, resource);
        try { Assert.Empty(restored.MediaFailures); Assert.Equal(0, restarted.RequestMediaRetry(restored)); await restarted.WaitForIdleAsync(); Assert.Equal(1, h.Transfers); }
        finally { await restarted.StopAllAsync(); }
    }

    [Fact]
    public async Task TechnicalFilterRetryAfterSourceEndIsOneRepairWithOriginalDeadline()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new());
        await h.Content.BindAsync(h.Thread, h.Root.Path, restored: false);
        WorkStateStore work = new(h.Root.Path, h.Profile); DateTimeOffset end = DateTimeOffset.UtcNow.AddHours(-2);
        await using DownloadQueue queue = new(2, long.MaxValue); queue.ConfigureWorkState(work);
        await using Registry registry = new(Array.Empty<IImageBoard>(), queue, h.Root.Path, TimeSpan.FromMinutes(1), 60,
            persistSession: false, contentRuntime: h.Content, workStore: work);
        // Finish real startup before installing the archived repair intent; do not activate a Registry watch.
        await registry.StartAsync(h.Profile);
        WorkResource resource = work.CommitIntent(new() { Url = h.Thread.Url, OutputRoot = h.Root.Path, Generation = 1, Intent = WorkIntent.Repairing, IsThread = true, Source = ThreadSourceStateValue.Archived, EndObservedAt = end });
        h.Thread.RestoreDurableState(resource);
        queue.BindWork(h.Thread, resource);
        try
        {
            h.Current = false;
            await h.Thread.CaptureAndEnqueueAsync(queue, item); await queue.WaitForIdleAsync();
            Assert.Equal(MediaWorkStatus.NeedsIntervention, work.LoadMedia(resource.Url, 1).Single().Status); Assert.Equal(0, h.Transfers);
            h.Current = true;
            await h.Thread.CaptureAndEnqueueAsync(queue, item); await queue.WaitForIdleAsync(); Assert.Equal(0, h.Transfers);
            Assert.Equal(1, queue.RequestMediaRetry(h.Thread));
            await TestWait.UntilAsync(() => work.LoadMedia(resource.Url, 1).Single().Status == MediaWorkStatus.Succeeded);
            await queue.WaitForIdleAsync(); Assert.Equal(1, h.Transfers); Assert.Equal(end, work.LoadResources().Single().EndObservedAt);
            Assert.Equal(ThreadSourceState.Archived, h.Thread.SourceState); Assert.Equal(1, h.Thread.DownloadedMediaCount);
            Assert.Equal(MediaSelectionOutcome.Selected, (await h.Content.Catalog.GetDecisionsAsync(h.Resource)).Single().Selection.Outcome);
        }
        finally { await queue.StopAllAsync(); await registry.StopAsync(); }
    }

    private sealed class ContentThread(IBoard board, Uri uri) : ProbeThread(board, uri)
    {
        public override bool SupportsContent => true;
        internal async Task CaptureAndEnqueueAsync(DownloadQueue queue, DownloadItem item)
        {
            await CaptureContentAsync(new(new ResourceId(Board.ImageBoard.Name, Board.BoardCode, ThreadId), Url, "Captured",
                SourceState, DateTimeOffset.UtcNow, Path.GetDirectoryName(item.DestinationPath)!,
                new[] { new CapturedPost("123", 0, PostFieldPresence.All, Html: "Actual capture", Attachments: new[] {
                    new CapturedAttachment(0, item.MediaIdentifier, item.Variant, item.DownloadUri.AbsoluteUri, item.OriginalFileName, item.DestinationPath, item.ExpectedSize, item.ExpectedMd5) }) }), CancellationToken.None);
            await EnqueueKnownMediaAsync(queue, new Dictionary<string, DownloadItem> { [JsonSerializer.Serialize(new[] {item.MediaIdentifier,item.Variant})] = item }, CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("landscape.jpg", "landscape", true)]
    [InlineData("portrait.jpg", "landscape", false)]
    [InlineData("portrait.jpg", "portrait", true)]
    public async Task ActualJpegHeadersDriveTheIndependentWorker(string image, string orientation, bool match)
    {
        await using Harness h = await Harness.StartAsync(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", image)));
        DownloadItem item = await h.ItemAsync(new() { ["orientation"] = orientation });
        if (match) { await h.RunAsync(item); Assert.Equal(h.Bytes, await File.ReadAllBytesAsync(item.DestinationPath)); }
        else Assert.True((await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item))).IsNoMatch);
        Assert.True(h.ImageReads > 1);
    }

    [Fact]
    public async Task StoreIoFailureIsNeverReportedAsStoredAndDoesNotEraseExistingMedia()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4)); DownloadItem item = await h.ItemAsync(new());
        Directory.CreateDirectory(Path.GetDirectoryName(item.DestinationPath)!);
        string old = Path.Combine(Path.GetDirectoryName(item.DestinationPath)!, "existing.png"); await File.WriteAllTextAsync(old, "keep");
        await Assert.ThrowsAsync<IOException>(() => h.RunAsync(item, new MediaStore((_, _, _) => throw new IOException("fixture store publication denied"))));
        Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier)); Assert.False(File.Exists(item.DestinationPath));
        Assert.Equal("keep", await File.ReadAllTextAsync(old));
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root.Path, "filter-stages")));
    }

    [Fact]
    public async Task TargetReplacementDirectoryRetainsJournalPromiseAndBlocksAdmission()
    {
        await using Harness h = await Harness.StartAsync(Png(8, 4));
        DownloadItem item = await h.ItemAsync(new());
        string? target = null;
        MediaStore store = new((from, to, overwrite) => {
            if (!overwrite && from.EndsWith(".part", StringComparison.Ordinal))
            {
                // The store has closed/flushed its real copy. Replace that exact,
                // valid owned name with a directory; File.Exists now returns false.
                Assert.Equal(h.Bytes, File.ReadAllBytes(from));
                target = from;
                File.Delete(from); Directory.CreateDirectory(from);
                File.WriteAllBytes(Path.Combine(from, "keep.bin"), h.Bytes);
                throw new IOException("deterministic target replacement before publication");
            }
            File.Move(from, to, overwrite);
        });
        MediaFilterOmissionException failure = await Assert.ThrowsAsync<MediaFilterOmissionException>(() => h.RunAsync(item, store));
        Assert.Equal("filter_stage_cleanup_io", failure.ReasonCode);
        Assert.NotNull(target); Assert.True(Directory.Exists(target));
        Assert.Equal(h.Bytes, await File.ReadAllBytesAsync(Path.Combine(target!, "keep.bin")));
        Assert.False(File.Exists(item.DestinationPath)); Assert.False(item.Thread.IsMediaDownloaded(item.MediaIdentifier));
        string stages = Path.Combine(h.Root.Path, "filter-stages");
        string journal = Assert.Single(Directory.GetFiles(stages, "*.json"));
        using JsonDocument record = JsonDocument.Parse(await File.ReadAllBytesAsync(journal));
        Assert.Equal(target, record.RootElement.GetProperty("TargetTemporary").GetString());
        Assert.Equal(item.DestinationPath, record.RootElement.GetProperty("Destination").GetString());
        Assert.Equal(h.Bytes.Length, record.RootElement.GetProperty("Size").GetInt64());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(h.Bytes)).ToLowerInvariant(), record.RootElement.GetProperty("Sha256").GetString());
        Assert.True(h.Stage.Snapshot.StagedBytes >= h.Bytes.Length + new FileInfo(journal).Length);
        Assert.False(h.Stage.BudgetIsCurrent); Assert.Equal(0, h.Stage.Snapshot.ActiveChecks);
        MediaFilterOmissionException admission = await Assert.ThrowsAsync<MediaFilterOmissionException>(async () => {
            await using IOriginalMediaFilterLease lease = await item.Filter!.AcquireAsync(item, CancellationToken.None);
        });
        Assert.Equal("filter_temp_limit", admission.ReasonCode);
        Assert.True(File.Exists(journal)); Assert.True(Directory.Exists(target));
        Assert.Equal(h.Bytes, await File.ReadAllBytesAsync(Path.Combine(target!, "keep.bin")));
    }

    [Fact]
    public async Task StartupRecoveryPreservesValidJournalAndOwnedTargetDirectory()
    {
        using TempDirectory root = new(); using ProfileLease profile = ProfileLease.Acquire(root.Path);
        string stages = Path.Combine(root.Path, "filter-stages"); Directory.CreateDirectory(stages);
        string destination = Path.Combine(root.Path, "media", "destination.png");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string target = Path.Combine(Path.GetDirectoryName(destination)!, ".meowchan-media-" + Guid.NewGuid().ToString("N") + ".part");
        Directory.CreateDirectory(target);
        byte[] bytes = Png(8, 4); await File.WriteAllBytesAsync(Path.Combine(target, "keep.bin"), bytes);
        string id = Guid.NewGuid().ToString("N"), journal = Path.Combine(stages, "stage-" + id + ".json");
        string image = Path.Combine(stages, "stage-" + id + ".bytes");
        await File.WriteAllBytesAsync(image, bytes);
        byte[] journalBytes = JsonSerializer.SerializeToUtf8Bytes(new {
            Owner = "MeowChan original filter stage v1", Id = id, Resource = "x", MediaId = "x", PluginId = "x", ExecutionRevision = "1",
            ConfigurationRevision = "1", GrantRevision = "1", Generation = 1, RuleRevision = "1",
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), Size = bytes.Length,
            Destination = destination, TargetTemporary = target
        });
        await File.WriteAllBytesAsync(journal, journalBytes);
        await using FilterStageCoordinator coordinator = new(root.Path, profile);
        Assert.Equal(0, coordinator.Snapshot.RecoveredStages);
        Assert.Equal(journalBytes, await File.ReadAllBytesAsync(journal));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(image));
        Assert.True(Directory.Exists(target)); Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(target, "keep.bin")));
        Assert.True(coordinator.Snapshot.StagedBytes > new FilterStageOptions().MaximumTemporaryBytes);
        Assert.False(File.Exists(destination));
    }

    private static bool Alive(int pid)
    {
        try { using Process process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    internal static byte[] Png(int width, int height)
    {
        using MemoryStream image = new(); image.Write(new byte[] {137,80,78,71,13,10,26,10});
        void Chunk(string kind, byte[] data)
        {
            byte[] length = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(length, data.Length); image.Write(length);
            byte[] name = Encoding.ASCII.GetBytes(kind); image.Write(name); image.Write(data);
            uint crc = 0xffffffff; foreach (byte value in name.Concat(data)) { crc ^= value; for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0); }
            BinaryPrimitives.WriteUInt32BigEndian(length, ~crc); image.Write(length);
        }
        byte[] header = new byte[13]; BinaryPrimitives.WriteInt32BigEndian(header, width); BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height); header[8] = 8; header[9] = 6;
        Chunk("IHDR", header); using MemoryStream compressed = new();
        using (ZLibStream zip = new(compressed, CompressionLevel.Fastest, true)) { for (int y = 0; y < height; y++) zip.Write(new byte[1 + width * 4]); }
        Chunk("IDAT", compressed.ToArray()); Chunk("IEND", Array.Empty<byte>()); return image.ToArray();
    }

    private sealed class Harness : IAsyncDisposable, IPluginHostServices
    {
        public TempDirectory Root { get; } = new();
        public ProfileLease Profile { get; }
        public ThreadContentRuntime Content { get; }
        public FilterStageCoordinator Stage { get; }
        public PluginWorkerManager Manager { get; }
        private readonly bool _resourceFilter;
        public IPluginWorkerClient Worker { get; private set; } = null!;
        public byte[] Bytes { get; }
        public int Transfers, ImageReads, Evaluations;
        public bool Current = true;
        public Action? OnRead, OnResult;
        public Func<Task>? BeforeResult;
        public bool CheckReadAuthorization;
        public Func<byte[], HttpContent>? ContentFactory;
        public string? LastToken;
        public PluginOperationContext? Operation;
        public ResourceId Resource { get; } = new("stub", "g", "123");
        private readonly DelegateHandler _transport;
        private readonly StubImageBoard _board;
        private readonly ContentThread _thread;
        public ContentThread Thread => _thread;
        private Harness(byte[] bytes, FilterStageOptions? options, bool resourceFilter, PluginWorkerOptions? workerOptions)
        {
            Bytes = bytes; _resourceFilter = resourceFilter; Profile = ProfileLease.Acquire(Root.Path); Content = new(Root.Path, Profile);
            Manager = new((workerOptions ?? new()) with { ExternalTemporaryBytes = () => Stage?.Snapshot.StagedBytes ?? 0 });
            Stage = new(Root.Path, Profile, (options ?? new()) with { WorkerTemporaryBytes = Manager.GetTemporaryBytes });
            _transport = new((_, _) => { Transfers++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = ContentFactory?.Invoke(Bytes) ?? new ByteArrayContent(Bytes) }); });
            _board = new(_transport);
            _thread = new(_board.Board, new Uri("https://stub.test/g/thread/123"));
        }
        public static async Task<Harness> StartAsync(byte[] bytes, FilterStageOptions? options = null, bool resourceFilter = false, PluginWorkerOptions? workerOptions = null, string? filterAssembly = null)
        {
            Harness h = new(bytes, options, resourceFilter, workerOptions);
            await h.Content.InitializeAsync();
            string dir = StorageLayout.GetThreadDirectory(h.Root.Path, "stub", "g", "123");
            await h.Content.Catalog.RegisterThreadAsync(new(h.Resource, h._thread.Url, "test", dir, true));
            await h.Content.Catalog.CaptureAsync(new(h.Resource, h._thread.Url, "test", ThreadSourceState.Active, DateTimeOffset.UtcNow, dir,
                new[] { new CapturedPost("123", 0, PostFieldPresence.All, Html: "preserve capture") }));
            string workerPath = WorkerTestBinaries.WorkerExecutable();
            string assembly = filterAssembly ?? (resourceFilter ? typeof(ResourceFilter).Assembly.Location : typeof(ImageDimensionsFilter).Assembly.Location);
            string helperRoot = resourceFilter ? WorkerTestBinaries.ResourceHelperDirectory() : string.Empty;
            List<PluginArtifactResource> resources = new();
            if (resourceFilter) foreach (string file in Directory.EnumerateFiles(helperRoot))
            {
                if (Path.GetExtension(file) == ".pdb") continue;
                string name = Path.GetFileName(file);
                resources.Add(new(name == "MeowChan.PluginFilters.Helper" + (OperatingSystem.IsWindows() ? ".exe" : "") ? "helper" : name,
                    name, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file)))));
            }
            PluginArtifact artifact = new("build", "execution", assembly, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(assembly))), "sdk", "compiler", resources, resourceFilter ? helperRoot : null);
            h.Worker = await h.Manager.StartAsync(new(workerPath, Array.Empty<string>(), Path.Combine(h.Root.Path, "workers")), artifact,
                new("configuration", new("1", Array.Empty<SettingValue>()), new Dictionary<string, SettingsSnapshot>()), h, filterWorker: true);
            h.Stage.Attach(h.Content, (request, _) => {
                h.Operation = new(request.Item.Thread.Url, 1, request.Decision.Selection.EffectiveRule.Revision, "grant-1");
                SettingsSnapshot settings = FilterRuleSettings.Create(request.Decision.Selection.EffectiveRule.ImageFilter, h.Worker.Description.Filters.Single());
                return Task.FromResult<FilterPluginBinding?>(new(h.Worker.Description.PluginId, "execution", "configuration", "grant-1", h.Operation,
                    settings, () => h.Current, async (filterRequest, operation, token) => {
                        h.LastToken = filterRequest.AssetToken; h.Evaluations++;
                        ImageFilterResult result = await h.Worker.EvaluateAsync(filterRequest, operation, token);
                        if (h.BeforeResult != null) await h.BeforeResult();
                        h.OnResult?.Invoke(); return result;
                    }));
            });
            return h;
        }
        public async Task<DownloadItem> ItemAsync(Dictionary<string, string> values, string? expectedSha1 = null,
            bool mismatch = false, ISourceMediaIntegrityPolicy? integrityPolicy = null, string? originalName = "original.png")
        {
            MediaImageFilterRule filter = new(MediaImageFilterMode.Plugin, Worker.Description.PluginId, Worker.Description.Filters.Single().Key, parameters: values);
            await Content.Rules.SaveAsync(new[] { new MediaRule(MediaRuleScope.Global) { ImageFilter = filter } });
            string path = StorageLayout.GetMediaPath(Root.Path, "stub", "g", "123", "456", ".png");
            MediaProviderMetadata provider = new("456", "original", "https://stub.test/456.png", originalName,
                Bytes.Length + (mismatch ? 1 : 0), Convert.ToBase64String(mismatch ? new byte[16] : MD5.HashData(Bytes)), null)
                { ExpectedSha1 = expectedSha1 };
            AttachmentRevisionReference[] references = integrityPolicy == null ? [] :
                [new(Resource, "123", 0, MediaRevisionKeys.CreateAttachmentKey(Resource, "123", 0, provider))];
            if (integrityPolicy != null)
                await Content.Catalog.CaptureAsync(new(Resource, _thread.Url, "test", ThreadSourceState.Active, DateTimeOffset.UtcNow,
                    Path.GetDirectoryName(path)!, [new CapturedPost("123", 0, PostFieldPresence.All, Html: "preserve capture",
                        Attachments: [new CapturedAttachment(0, "456", Url: provider.Url, OriginalFileName: originalName, PlannedPath: path,
                            ExpectedSize: provider.ExpectedSize, ExpectedMd5: provider.ExpectedMd5)
                            { ExpectedSha1 = expectedSha1, AttachmentRevisionKey = references[0].RevisionKey }])]));
            DownloadItem item = new(new Uri(provider.Url), path, _board, _thread, "456", provider.ExpectedSize, provider.ExpectedMd5, originalName)
                { FilterPostId = "123", ExpectedSha1 = expectedSha1, MediaIntegrityPolicy = integrityPolicy,
                    AcquisitionRevisionKey = MediaRevisionKeys.CreateAcquisitionKey(Resource, provider), AttachmentReferences = references };
            CandidateDecision decision = await Content.Catalog.GetOrCreateDecisionAsync(new(new(Resource, "456"), item.DownloadUri, path, item.ExpectedSize, item.ExpectedMd5, originalName, extension: ".png")
                { ExpectedSha1 = expectedSha1, AcquisitionRevisionKey = item.AcquisitionRevisionKey, AttachmentReferences = references }, Content.Rules);
            item.Filter = ((IOriginalMediaFilterFactory)Stage).Create(item, decision, () => Current && Content.Rules.Current.Revision == decision.Selection.EffectiveRule.Revision,
                async (_, noMatch, reason, token) => { await Content.Catalog.RecordFilterOmissionAsync(decision, noMatch, reason, token); });
            return item;
        }
        public Task RunAsync(DownloadItem item, MediaStore? store = null) => new DownloadWorker(item, new BandwidthLimiter(long.MaxValue), store ?? new MediaStore()).ExecuteAsync(CancellationToken.None);
        public Task<HostHttpResult> SendHttpAsync(HostHttpRequest request, PluginOperationContext operation, CancellationToken token) => throw new InvalidOperationException("No filter HTTP allowed.");
        public async Task<ImageAssetChunk> ReadImageAsync(string token, long offset, int count, PluginOperationContext operation, CancellationToken cancellationToken)
        {
            ImageReads++;
            if (CheckReadAuthorization)
            {
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Stage.ReadImageAsync("wrong-plugin", token, offset, count, operation, cancellationToken));
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Stage.ReadImageAsync(Worker.Description.PluginId, token, offset, count, operation with { Generation = operation.Generation + 1 }, cancellationToken));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Stage.ReadImageAsync(Worker.Description.PluginId, token, 0, 65537, operation, cancellationToken));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Stage.ReadImageAsync(Worker.Description.PluginId, token, Bytes.Length + 1, 1, operation, cancellationToken));
            }
            ImageAssetChunk chunk = await Stage.ReadImageAsync(Worker.Description.PluginId, token, offset, count, operation, cancellationToken);
            OnRead?.Invoke(); return chunk;
        }
        public async ValueTask DisposeAsync() { await Manager.DisposeAsync(); await Stage.DisposeAsync(); await Content.DisposeAsync(); _board.Dispose(); _transport.Dispose(); Profile.Dispose(); Root.Dispose(); }
    }
}
