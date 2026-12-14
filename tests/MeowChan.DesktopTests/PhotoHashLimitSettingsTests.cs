using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Updates;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class PhotoHashLimitSettingsTests : IDisposable
{
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");

    private readonly string _language = Texts.Language;

    public PhotoHashLimitSettingsTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    private sealed record IntSetting(Func<Config, int> Get, Action<Config, int> Set);

    private static readonly Dictionary<string, IntSetting> NewLimitSettings = new(StringComparer.Ordinal)
    {
        [nameof(Config.PhotoHashWarmCacheMiB)] = new(c => c.PhotoHashWarmCacheMiB, (c, v) => c.PhotoHashWarmCacheMiB = v),
        [nameof(Config.PhotoHashPosterBufferMiB)] = new(c => c.PhotoHashPosterBufferMiB, (c, v) => c.PhotoHashPosterBufferMiB = v),
        [nameof(Config.PhotoHashPosterMemoEntries)] = new(c => c.PhotoHashPosterMemoEntries, (c, v) => c.PhotoHashPosterMemoEntries = v),
        [nameof(Config.BackgroundOriginalMiB)] = new(c => c.BackgroundOriginalMiB, (c, v) => c.BackgroundOriginalMiB = v),
        [nameof(Config.BackgroundDecodeMiB)] = new(c => c.BackgroundDecodeMiB, (c, v) => c.BackgroundDecodeMiB = v),
        [nameof(Config.ThumbnailCacheMiB)] = new(c => c.ThumbnailCacheMiB, (c, v) => c.ThumbnailCacheMiB = v),
        [nameof(Config.PhotoHashManifestCacheMiB)] = new(c => c.PhotoHashManifestCacheMiB, (c, v) => c.PhotoHashManifestCacheMiB = v),
        [nameof(Config.PhotoHashManifestCacheViews)] = new(c => c.PhotoHashManifestCacheViews, (c, v) => c.PhotoHashManifestCacheViews = v),
        [nameof(Config.PhotoHashMemoEntries)] = new(c => c.PhotoHashMemoEntries, (c, v) => c.PhotoHashMemoEntries = v),
        [nameof(Config.PhotoHashPassIntervalSeconds)] = new(c => c.PhotoHashPassIntervalSeconds, (c, v) => c.PhotoHashPassIntervalSeconds = v),
        [nameof(Config.PhotoHashCandidateBatchSize)] = new(c => c.PhotoHashCandidateBatchSize, (c, v) => c.PhotoHashCandidateBatchSize = v),
        [nameof(Config.PhotoHashPreviewParallelism)] = new(c => c.PhotoHashPreviewParallelism, (c, v) => c.PhotoHashPreviewParallelism = v),
    };

    public static TheoryData<string, int, int, int> NewLimitRanges => new()
    {
        { nameof(Config.PhotoHashWarmCacheMiB), Config.PhotoHashWarmCacheMiBDefault, Config.PhotoHashWarmCacheMiBMinimum, Config.PhotoHashWarmCacheMiBMaximum },
        { nameof(Config.PhotoHashPosterBufferMiB), Config.PhotoHashPosterBufferMiBDefault, Config.PhotoHashPosterBufferMiBMinimum, Config.PhotoHashPosterBufferMiBMaximum },
        { nameof(Config.PhotoHashPosterMemoEntries), Config.PhotoHashPosterMemoEntriesDefault, Config.PhotoHashPosterMemoEntriesMinimum, Config.PhotoHashPosterMemoEntriesMaximum },
        { nameof(Config.BackgroundOriginalMiB), Config.BackgroundOriginalMiBDefault, Config.BackgroundOriginalMiBMinimum, Config.BackgroundOriginalMiBMaximum },
        { nameof(Config.BackgroundDecodeMiB), Config.BackgroundDecodeMiBDefault, Config.BackgroundDecodeMiBMinimum, Config.BackgroundDecodeMiBMaximum },
        { nameof(Config.ThumbnailCacheMiB), Config.ThumbnailCacheMiBDefault, Config.ThumbnailCacheMiBMinimum, Config.ThumbnailCacheMiBMaximum },
        { nameof(Config.PhotoHashManifestCacheMiB), Config.PhotoHashManifestCacheMiBDefault, Config.PhotoHashManifestCacheMiBMinimum, Config.PhotoHashManifestCacheMiBMaximum },
        { nameof(Config.PhotoHashManifestCacheViews), Config.PhotoHashManifestCacheViewsDefault, Config.PhotoHashManifestCacheViewsMinimum, Config.PhotoHashManifestCacheViewsMaximum },
        { nameof(Config.PhotoHashMemoEntries), Config.PhotoHashMemoEntriesDefault, Config.PhotoHashMemoEntriesMinimum, Config.PhotoHashMemoEntriesMaximum },
        { nameof(Config.PhotoHashPassIntervalSeconds), Config.PhotoHashPassIntervalSecondsDefault, Config.PhotoHashPassIntervalSecondsMinimum, Config.PhotoHashPassIntervalSecondsMaximum },
        { nameof(Config.PhotoHashCandidateBatchSize), Config.PhotoHashCandidateBatchSizeDefault, Config.PhotoHashCandidateBatchSizeMinimum, Config.PhotoHashCandidateBatchSizeMaximum },
        { nameof(Config.PhotoHashPreviewParallelism), Config.PhotoHashPreviewParallelismDefault, Config.PhotoHashPreviewParallelismMinimum, Config.PhotoHashPreviewParallelismMaximum },
    };

    private static readonly string[] NewCatalogKeys =
    [
        "budgets.photoHashWarmCacheMiB",
        "budgets.photoHashWarmCacheMiBHint",
        "budgets.photoHashPosterBufferMiB",
        "budgets.photoHashPosterBufferMiBHint",
        "budgets.photoHashPosterMemoEntries",
        "budgets.photoHashPosterMemoEntriesHint",
        "budgets.backgroundOriginalMiB",
        "budgets.backgroundOriginalMiBHint",
        "budgets.backgroundDecodeMiB",
        "budgets.backgroundDecodeMiBHint",
        "budgets.thumbnailCacheMiB",
        "budgets.thumbnailCacheMiBHint",
        "budgets.photoHashManifestCacheMiB",
        "budgets.photoHashManifestCacheMiBHint",
        "budgets.photoHashManifestCacheViews",
        "budgets.photoHashManifestCacheViewsHint",
        "budgets.photoHashMemoEntries",
        "budgets.photoHashMemoEntriesHint",
        "budgets.photoHashPassIntervalSeconds",
        "budgets.photoHashPassIntervalSecondsHint",
        "budgets.photoHashCandidateBatchSize",
        "budgets.photoHashCandidateBatchSizeHint",
        "budgets.photoHashPreviewParallelism",
        "budgets.photoHashPreviewParallelismHint",
    ];

    [Fact]
    public async Task PhotoManifestViewsRespectsConfiguredViewBudgetAndEvictsImmediatelyWhenLowered()
    {
        using TempDirectory root = new();
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(TinyPng));
        MediaStore store = new();
        string[] directories = new string[20];
        for (int i = 0; i < directories.Length; ++i)
        {
            directories[i] = Path.Combine(root.Path, $"thread-{i:D2}");
            using MemoryStream image = new(TinyPng);
            await store.CommitLocalFileAsync(directories[i], "original.png", $"m-{i}", "original.png",
                image, sha256, TinyPng.Length, CancellationToken.None);
        }

        PhotoManifestViews views = new(maxViews: 20, maxBytes: 64L * 1048576L);
        Assert.Equal(20, views.MaxViews);
        Assert.Equal(64L * 1048576L, views.MaxBytes);

        int parses = 0;
        foreach (string directory in directories)
            await views.ReadAsync(directory, root.Path, open => open(), () => parses++, CancellationToken.None, (_, _) => Task.CompletedTask);

        Assert.Equal(20, views.Count);
        Assert.Equal(20, parses);

        // Promote directory 0 to most-recently-used so lowering to 16 evicts directories 1..4 instead.
        await views.ReadAsync(directories[0], root.Path, open => open(), () => parses++, CancellationToken.None, (_, _) => Task.CompletedTask);
        Assert.Equal(20, parses);

        views.Configure(maxViews: 16, maxBytes: 64L * 1048576L);
        Assert.Equal(16, views.MaxViews);
        Assert.Equal(16, views.Count);

        await views.ReadAsync(directories[0], root.Path, open => open(), () => parses++, CancellationToken.None, (_, _) => Task.CompletedTask);
        Assert.Equal(20, parses);

        // Directory 1 was evicted, so reading it reparses and evicts the next oldest view to stay at 16.
        await views.ReadAsync(directories[1], root.Path, open => open(), () => parses++, CancellationToken.None, (_, _) => Task.CompletedTask);
        Assert.Equal(21, parses);
        Assert.Equal(16, views.Count);

        views.Configure(maxViews: 1, maxBytes: -1);
        Assert.Equal(Config.PhotoHashManifestCacheViewsMinimum, views.MaxViews);
        Assert.Equal(Config.PhotoHashManifestCacheMiBMinimum * 1048576L, views.MaxBytes);
        Assert.Equal(0, views.Count);
        Assert.Equal(0L, views.TotalBytes);

        views.Configure(maxViews: 99_999, maxBytes: long.MaxValue);
        Assert.Equal(Config.PhotoHashManifestCacheViewsMaximum, views.MaxViews);
        Assert.Equal(Config.PhotoHashManifestCacheMiBMaximum * 1048576L, views.MaxBytes);
    }

    [Fact]
    public void PhotoManifestViewsRespectsConfiguredByteBudgetAndDropsAnOversizedManifestAfterUse()
    {
        using TempDirectory root = new();
        MediaAssetSnapshot snap1 = CreateSizedSnapshot(Path.Combine(root.Path, "d1"), assetCount: 6_000);
        MediaAssetSnapshot snap2 = CreateSizedSnapshot(Path.Combine(root.Path, "d2"), assetCount: 6_000);
        MediaAssetSnapshot snap3 = CreateSizedSnapshot(Path.Combine(root.Path, "d3"), assetCount: 6_000);
        long one = snap1.EstimatedBytes; // ~4.4 MiB: two fit in 10 MiB, only one fits in 8 MiB.
        Assert.InRange(one, 4L * 1048576L, 5L * 1048576L);

        PhotoManifestViews views = new(maxViews: 256, maxBytes: 10L * 1048576L);
        views.StoreForTests(snap1.Directory, snap1);
        views.StoreForTests(snap2.Directory, snap2);
        Assert.Equal(2, views.Count);
        Assert.Equal(2 * one, views.TotalBytes);

        // Adding a third ~4.4 MiB snapshot exceeds 10 MiB and evicts the oldest view.
        views.StoreForTests(snap3.Directory, snap3);
        Assert.Equal(2, views.Count);
        Assert.Equal(2 * one, views.TotalBytes);

        // Lowering the byte limit to 8 MiB immediately evicts down to 1 view (~4.4 MiB <= 8 MiB).
        views.Configure(maxViews: 256, maxBytes: 8L * 1048576L);
        Assert.Equal(8L * 1048576L, views.MaxBytes);
        Assert.Equal(1, views.Count);
        Assert.Equal(one, views.TotalBytes);

        MediaAssetSnapshot huge = CreateSizedSnapshot(Path.Combine(root.Path, "huge"), assetCount: 12_000);
        Assert.True(huge.EstimatedBytes > 8L * 1048576L);
        using (views.BeginUse())
        {
            views.StoreForTests(huge.Directory, huge);
            Assert.Equal(huge.EstimatedBytes, views.ActiveBytesForTests);
            Assert.Equal(1, views.Count);
            Assert.Equal(one, views.TotalBytes);
        }
        Assert.Equal(0, views.ActiveBytesForTests);
        views.Configure(maxViews: 256, maxBytes: 0);
        Assert.Equal(0, views.TotalBytes);
        Assert.Equal(0, views.Count);
    }

    [Fact]
    public void BoundedPhotoSkipMemoEvictsOldestWithoutInsertionStopAndTrimsOnCapacityReduction()
    {
        PhotoHashKey a = new(new string('a', 64), 100);
        PhotoHashKey b = new(new string('b', 64), 200);
        PhotoHashKey c = new(new string('c', 64), 300);
        PhotoHashKey d = new(new string('d', 64), 400);

        BoundedPhotoSkipMemo memo = new(capacity: 3);
        Assert.Equal(3, memo.Capacity);
        memo.Add(a);
        memo.Add(b);
        memo.Add(c);
        Assert.Equal(3, memo.Count);

        // Exceeding capacity evicts oldest (a) and retains b, c, d instead of stopping inserts.
        memo.Add(d);
        Assert.Equal(3, memo.Count);
        Assert.False(memo.Contains(a));
        Assert.True(memo.Contains(b));
        Assert.True(memo.Contains(c));
        Assert.True(memo.Contains(d));

        // Lowering capacity immediately trims down to the 2 newest entries (c and d).
        memo.Capacity = 2;
        Assert.Equal(2, memo.Capacity);
        Assert.Equal(2, memo.Count);
        Assert.False(memo.Contains(b));
        Assert.True(memo.Contains(c));
        Assert.True(memo.Contains(d));

        // Re-adding c moves it to newest, so trimming to 1 retains c.
        memo.Add(c);
        memo.Capacity = 0; // Clamps to minimum 1.
        Assert.Equal(1, memo.Capacity);
        Assert.Equal(1, memo.Count);
        Assert.True(memo.Contains(c));
        Assert.False(memo.Contains(d));

        memo.Clear();
        Assert.Equal(0, memo.Count);
        Assert.False(memo.Contains(c));
    }

    [Fact]
    public void SimilarPhotosWindowClampsAndEnforcesConfiguredPreviewParallelism() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();

            static SimilarPhotosServices EmptyServices(int? previewParallelism = null) => previewParallelism is { } p
                ? new SimilarPhotosServices(
                    SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1, [], 0, 0)),
                    ReadContentGeneration: () => 1,
                    SubscribeContentChanged: null,
                    AllowsEntry: null,
                    PreviewTreatment: null,
                    DecodeThumbnailAsync: null,
                    ReleaseThumbnail: null,
                    OpenEntryAsync: null,
                    ShowInThreadAsync: null,
                    OpenSettings: null,
                    PreviewParallelism: p)
                : new SimilarPhotosServices(
                    SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1, [], 0, 0)),
                    ReadContentGeneration: () => 1,
                    SubscribeContentChanged: null,
                    AllowsEntry: null,
                    PreviewTreatment: null,
                    DecodeThumbnailAsync: null,
                    ReleaseThumbnail: null,
                    OpenEntryAsync: null,
                    ShowInThreadAsync: null,
                    OpenSettings: null);

            using (SimilarPhotosWindow defaultWindow = new(EmptyServices()))
            {
                Assert.Equal(Config.PhotoHashPreviewParallelismDefault, defaultWindow.PreviewParallelismForTests);
                Assert.Equal(Config.PhotoHashPreviewParallelismDefault, defaultWindow.ThumbnailGateAvailableForTests);
            }
            using (SimilarPhotosWindow customWindow = new(EmptyServices(3)))
            {
                Assert.Equal(3, customWindow.PreviewParallelismForTests);
                Assert.Equal(3, customWindow.ThumbnailGateAvailableForTests);
            }
            using (SimilarPhotosWindow highWindow = new(EmptyServices(99)))
            {
                Assert.Equal(Config.PhotoHashPreviewParallelismMaximum, highWindow.PreviewParallelismForTests);
                Assert.Equal(Config.PhotoHashPreviewParallelismMaximum, highWindow.ThumbnailGateAvailableForTests);
            }
            using (SimilarPhotosWindow lowWindow = new(EmptyServices(0)))
            {
                Assert.Equal(Config.PhotoHashPreviewParallelismMinimum, lowWindow.PreviewParallelismForTests);
                Assert.Equal(Config.PhotoHashPreviewParallelismMinimum, lowWindow.ThumbnailGateAvailableForTests);
            }

            // Runtime check: with PreviewParallelism = 2 and 5 rows, at most 2 decodes enter concurrently.
            PhotoHashMatch[] matches = Enumerable.Range(1, 5)
                .Select(i => new PhotoHashMatch(ChanPhoto($"a{i}", $"photo_{i}.jpg", "42", $"p{i}"), Distance: i, OccurrenceCount: 1))
                .ToArray();
            int active = 0, maxActive = 0;
            ConcurrentQueue<MediaLibraryEntry> completed = new();
            TaskCompletionSource twoActive = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

            SimilarPhotosServices gatedServices = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1, matches, 5, 5)),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: null,
                PreviewTreatment: null,
                DecodeThumbnailAsync: async (entry, _, token) =>
                {
                    int now = Interlocked.Increment(ref active);
                    int observed;
                    do { observed = Volatile.Read(ref maxActive); }
                    while (now > observed && Interlocked.CompareExchange(ref maxActive, now, observed) != observed);
                    if (now == 2) twoActive.TrySetResult();
                    try
                    {
                        await release.Task.WaitAsync(token);
                        completed.Enqueue(entry);
                        return null;
                    }
                    finally
                    {
                        Interlocked.Decrement(ref active);
                    }
                },
                ReleaseThumbnail: null,
                OpenEntryAsync: null,
                ShowInThreadAsync: null,
                OpenSettings: null,
                SourceName: "source.jpg",
                PreviewParallelism: 2);

            // The results list starts work only for realized rows. Fit all five into the test viewport.
            using SimilarPhotosWindow gatedWindow = new(gatedServices) { Width = 1200, Height = 820 };
            try
            {
                gatedWindow.Show();
                ContextGestures.Settle(gatedWindow);
                await gatedWindow.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                ContextGestures.Settle(gatedWindow);
                await twoActive.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                ContextGestures.Settle(gatedWindow);
                Assert.Equal(matches.Select(match => match.Entry), gatedWindow.DisplayedEntries);

                Assert.Equal(2, gatedWindow.PreviewParallelismForTests);
                Assert.Equal(0, gatedWindow.ThumbnailGateAvailableForTests);
                Assert.Equal(2, Volatile.Read(ref active));
                Assert.Equal(2, Volatile.Read(ref maxActive));

                release.TrySetResult();
                await gatedWindow.ActiveThumbnailTasks.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(matches.Select(match => match.Entry).OrderBy(entry => entry.AssetId),
                    completed.OrderBy(entry => entry.AssetId));
                Assert.Equal(2, Volatile.Read(ref maxActive));
                Assert.Equal(2, gatedWindow.ThumbnailGateAvailableForTests);
            }
            finally
            {
                release.TrySetResult();
                gatedWindow.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public async Task DesktopSessionHostAppliesAndUpdatesPhotoHashCacheLimitsLive()
    {
        using TempDirectory profile = new();
        new Config
        {
            DownloadPath = Path.Combine(profile.Path, "downloads"),
            SaveUrlsOnExit = false,
            PhotoHashEnabled = false,
            PhotoHashManifestCacheMiB = 32,
            PhotoHashManifestCacheViews = 128,
            PhotoHashMemoEntries = 4096,
        }.SaveConfig(profile.Path);

        await using DesktopSessionHost host = new(profile.Path, [],
            updateSessionFactory: (directory, config) => new UpdateSession(directory, config, disableEnvironment: () => "1"));
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(DesktopSessionState.Ready, host.State);

        Assert.Equal(128, host.PhotoManifestCacheMaxViewsForTests);
        Assert.Equal(32L * 1048576L, host.PhotoManifestCacheMaxBytesForTests);
        Assert.Equal(4096, host.PhotoVerifiedCapacityForTests);
        Assert.Equal(4096, host.PhotoSkippedCapacityForTests);

        Config updated = host.Config.Clone();
        updated.PhotoHashManifestCacheMiB = 16;
        updated.PhotoHashManifestCacheViews = 64;
        updated.PhotoHashMemoEntries = 2048;
        updated.PhotoHashPassIntervalSeconds = 45;
        updated.PhotoHashCandidateBatchSize = 256;
        updated.PhotoHashPreviewParallelism = 3;
        await host.ApplySettingsAsync(updated).WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(64, host.PhotoManifestCacheMaxViewsForTests);
        Assert.Equal(16L * 1048576L, host.PhotoManifestCacheMaxBytesForTests);
        Assert.Equal(2048, host.PhotoVerifiedCapacityForTests);
        Assert.Equal(2048, host.PhotoSkippedCapacityForTests);
        Assert.Equal(45, host.Config.PhotoHashPassIntervalSeconds);
        Assert.Equal(256, host.Config.PhotoHashCandidateBatchSize);
        Assert.Equal(3, host.Config.PhotoHashPreviewParallelism);
    }

    [Theory]
    [MemberData(nameof(NewLimitRanges))]
    public void NewPhotoHashLimitSettingsHaveExpectedDefaultsClampValidateCloneCopyAndTransfer(
        string name, int defaultValue, int minimum, int maximum)
    {
        IntSetting setting = NewLimitSettings[name];

        Assert.Equal(defaultValue, setting.Get(new Config()));
        Assert.Equal(defaultValue, setting.Get(JsonSerializer.Deserialize("{}", ConfigJsonContext.Default.Config)!));

        Config clampedLow = JsonSerializer.Deserialize($$"""{"{{name}}":{{minimum - 1}}}""", ConfigJsonContext.Default.Config)!;
        Config clampedHigh = JsonSerializer.Deserialize($$"""{"{{name}}":{{maximum + 1}}}""", ConfigJsonContext.Default.Config)!;
        Assert.Equal(minimum, setting.Get(clampedLow));
        Assert.Equal(maximum, setting.Get(clampedHigh));

        Config valid = new() { DownloadPath = Path.GetTempPath() };
        setting.Set(valid, minimum);
        valid.Validate();
        setting.Set(valid, maximum);
        valid.Validate();

        Config clone = valid.Clone();
        Config fullCopy = new();
        fullCopy.CopyFrom(valid);
        Config settingsCopy = new();
        settingsCopy.CopySettingsFieldsFrom(valid);
        Config exported = SettingsTransfer.Export(valid, "1.2.0").Deserialize(ConfigJsonContext.Default.Config)!;
        foreach (Config copy in new[] { clone, fullCopy, settingsCopy, exported })
            Assert.Equal(maximum, setting.Get(copy));

        Config tooLow = new() { DownloadPath = Path.GetTempPath() };
        setting.Set(tooLow, minimum - 1);
        Assert.Throws<ArgumentOutOfRangeException>(tooLow.Validate);

        Config tooHigh = new() { DownloadPath = Path.GetTempPath() };
        setting.Set(tooHigh, maximum + 1);
        Assert.Throws<ArgumentOutOfRangeException>(tooHigh.Validate);
    }

    [Fact]
    public void PhotoHashOptionsComputesBinaryManifestCacheBytesAndPreservesLegacyConstructorDefaults()
    {
        Config.PhotoHashOptions legacy = new(Enabled: true, Distance: 8, MaxResults: 100, CpuPercent: 50,
            Parallelism: 1, FileMiB: 32, Megapixels: 24, DecodeMiB: 32, CacheMiB: 64);
        Assert.Equal(Config.PhotoHashManifestCacheMiBDefault, legacy.ManifestCacheMiB);
        Assert.Equal(Config.PhotoHashManifestCacheMiBDefault * 1048576L, legacy.ManifestCacheBytes);
        Assert.Equal(Config.PhotoHashManifestCacheViewsDefault, legacy.ManifestCacheViews);
        Assert.Equal(Config.PhotoHashMemoEntriesDefault, legacy.MemoEntries);
        Assert.Equal(Config.PhotoHashPassIntervalSecondsDefault, legacy.PassIntervalSeconds);
        Assert.Equal(Config.PhotoHashCandidateBatchSizeDefault, legacy.CandidateBatchSize);
        Assert.Equal(Config.PhotoHashPreviewParallelismDefault, legacy.PreviewParallelism);
    }

    [Theory]
    [MemberData(nameof(NewLimitRanges))]
    public void SettingsEditorShowsValidatesSavesAndResetsNewPhotoHashLimits(
        string name, int defaultValue, int minimum, int maximum) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory directory = new();
            IntSetting setting = NewLimitSettings[name];
            Config? saved = null;
            Config config = new() { DownloadPath = Path.Combine(directory.Path, "media") };
            setting.Set(config, maximum);

            using SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
            Assert.True(editor.RevealSetting(name));
            NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
                control => AutomationProperties.GetAutomationId(control) == name + "Input");
            Assert.Equal(((decimal)minimum, (decimal)maximum, (decimal?)maximum), (input.Minimum, input.Maximum, input.Value));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(input)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(input)));
            Assert.Contains(name + "Input", editor.ResettableInputNames);
            Assert.NotEmpty(SettingsSearchAliases.For(name, "settings.worker-budgets"));

            input.Text = (maximum + 1).ToString(CultureInfo.InvariantCulture);
            ClickSave(editor);
            Assert.True(editor.HasError);
            Assert.Null(saved);

            editor.ComposeRowMenu(input)!.ToModel().Entries.Single(entry => entry.CommandId == "settings.reset-default").Invoke!();
            Assert.Equal((decimal?)defaultValue, input.Value);

            ClickSave(editor);
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "new photo hash limit save"));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.Equal(defaultValue, setting.Get(Assert.IsType<Config>(saved)));

            input.Value = maximum;
            editor.ResetDraft(name is nameof(Config.BackgroundOriginalMiB) or nameof(Config.BackgroundDecodeMiB) or nameof(Config.ThumbnailCacheMiB)
                ? SettingsEditor.SettingsResetScope.LimitsPreviews : SettingsEditor.SettingsResetScope.LimitsArchiveIndex);
            Assert.Equal((decimal?)defaultValue, input.Value);
        });

    [Fact]
    public void NewPhotoHashLimitCatalogTextsExistAndFormatInAllTwelveLanguagesWithBinaryUnitsOnly()
    {
        Regex decimalUnits = new(@"\b(KB|MB|GB)\b", RegexOptions.CultureInvariant);

        foreach (string key in NewCatalogKeys)
        {
            Assert.True(BuiltInCatalog.English.TryGetValue(key, out string? english), $"en missing {key}");
            Assert.True(BuiltInCatalog.German.TryGetValue(key, out string? german), $"de missing {key}");
            Assert.False(string.IsNullOrWhiteSpace(english), $"en/{key} is empty");
            Assert.False(string.IsNullOrWhiteSpace(german), $"de/{key} is empty");
            Assert.DoesNotMatch(decimalUnits, english);
            Assert.DoesNotMatch(decimalUnits, german);
        }

        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream packStream = Texts.OpenBundledPack(code);
            using JsonDocument pack = JsonDocument.Parse(packStream);
            JsonElement strings = pack.RootElement.GetProperty("strings");
            foreach (string key in NewCatalogKeys)
            {
                Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code} missing {key}");
                string text = value.GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(text), $"{code}/{key} is empty");
                Assert.NotEqual(BuiltInCatalog.English[key], text);
                Assert.DoesNotMatch(decimalUnits, text);
            }
        }

        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            foreach (string key in NewCatalogKeys)
            {
                string formatted = Texts.T(key, 64, 8, 512);
                Assert.NotEqual(key, formatted);
                Assert.DoesNotContain("{0}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2}", formatted, StringComparison.Ordinal);
            }
        }
        Assert.Empty(Texts.Warnings);
    }

    [Fact]
    public void PerceptualHashHostAndSimilarPhotosUseConfiguredLimitsWithoutHardcodedConstants()
    {
        string hostSource = File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop", "DesktopSessionHost.PerceptualHash.cs"));
        Assert.DoesNotContain("131_072", hostSource, StringComparison.Ordinal);
        Assert.DoesNotContain(".Chunk(128)", hostSource, StringComparison.Ordinal);
        Assert.DoesNotContain("? 30 : 1", hostSource, StringComparison.Ordinal);
        Assert.Contains("_photoManifests.Configure(options.ManifestCacheViews, options.ManifestCacheBytes);", hostSource, StringComparison.Ordinal);
        Assert.Contains("_photoVerified.Capacity = options.MemoEntries;", hostSource, StringComparison.Ordinal);
        Assert.Contains("_photoSkipped.Capacity = options.MemoEntries;", hostSource, StringComparison.Ordinal);
        Assert.Contains("options.PassIntervalSeconds", hostSource, StringComparison.Ordinal);
        Assert.Contains("int pageSize = _photoIndexRequested ? Math.Min(32, options.CandidateBatchSize) : options.CandidateBatchSize",
            hostSource, StringComparison.Ordinal);
        Assert.Contains("frame.Index.ReadPage(after, pageSize, probePosters, token)", hostSource, StringComparison.Ordinal);
        Assert.Contains("index.ReadGroups(video, cursor, exclude, options.CandidateBatchSize", hostSource, StringComparison.Ordinal);

        string windowSource = File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop", "Views", "Media", "SimilarPhotosWindow.cs"));
        Assert.DoesNotContain("new(4, 4)", windowSource, StringComparison.Ordinal);

        string mainWindowSource = File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop", "Shell", "MainWindow.PerceptualHash.cs"));
        Assert.Contains("PreviewParallelism:", mainWindowSource, StringComparison.Ordinal);
    }

    private static MediaAssetSnapshot CreateSizedSnapshot(string directory, int assetCount)
    {
        string sha = new('a', 64);
        MediaAssetReference[] assets = new MediaAssetReference[assetCount];
        for (int i = 0; i < assetCount; ++i)
        {
            string id = $"a{i:D6}";
            assets[i] = new MediaAssetReference(id, id, "original", $"{id}.png", Path.Combine(directory, $"{id}.png"),
                1024, sha, "https://example.invalid/" + id, $"{id}.png", IsCurrent: true);
        }
        return new MediaAssetSnapshot(directory, MediaManifestStatus.Available, 1, "gen", assets);
    }

    private static MediaLibraryEntry ChanPhoto(string assetId, string name, string thread, string postId) =>
        new(new ResourceId("chan", "g", thread), "Thread " + thread, 1,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            postId, 1, DateTimeOffset.UnixEpoch, 0, null,
            "fixture", assetId, new string('a', 64), 2048,
            assetId, "original", name, SavedMediaKind.Image,
            MediaLibraryPresence.Present, Unassigned: false, Historical: false);

    private static void ClickSave(SettingsEditor editor)
    {
        Button save = Assert.Single(editor.GetLogicalDescendants().OfType<Button>(), button =>
            ControlAutomationPeer.CreatePeerForElement(button)?.GetAutomationId() == "SaveSettingsButton");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static string RepositoryRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../.."));
}
