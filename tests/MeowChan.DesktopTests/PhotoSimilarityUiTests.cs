using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tests.Shared;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SkiaSharp;

namespace MeowChan.DesktopTests;

/// <summary>
/// Zuschnitt B UI &amp; content-boundary tests for local photo similarity search (pHash):
/// window states, index coverage display, Booru boundary revocation with waiting decoders,
/// preview hide/blur policy, context menu eligibility, SettingsEditor rows, and all language packs.
/// </summary>
[Collection("Localization")]
public sealed class PhotoSimilarityUiTests : IDisposable
{
    private readonly string _language = Texts.Language;

    public PhotoSimilarityUiTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    [Fact]
    public void FormattingShowsDistanceSimilarityAndDistinguishesIndexingFromEmptyReadyAcrossLanguages()
    {
        Assert.Equal(100, SimilarPhotoFormatting.SimilarityPercent(0));
        Assert.Equal(88, SimilarPhotoFormatting.SimilarityPercent(8));
        Assert.Equal(50, SimilarPhotoFormatting.SimilarityPercent(32));
        Assert.Equal(0, SimilarPhotoFormatting.SimilarityPercent(64));
        Assert.Equal(100, SimilarPhotoFormatting.SimilarityPercent(-5));
        Assert.Equal(0, SimilarPhotoFormatting.SimilarityPercent(99));

        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            string readyStatus = SimilarPhotoFormatting.IndexStatusText(PhotoHashSearchStatus.Ready, 120, 120);
            string indexingStatus = SimilarPhotoFormatting.IndexStatusText(PhotoHashSearchStatus.Indexing, 45, 120);
            Assert.Contains("120", readyStatus, StringComparison.Ordinal);
            Assert.Contains("45", indexingStatus, StringComparison.Ordinal);
            Assert.Contains("120", indexingStatus, StringComparison.Ordinal);
            Assert.NotEqual(readyStatus, indexingStatus);

            string emptyReady = SimilarPhotoFormatting.ResultSummaryText(PhotoHashSearchStatus.Ready, 0);
            string emptyIndexing = SimilarPhotoFormatting.ResultSummaryText(PhotoHashSearchStatus.Indexing, 0);
            Assert.False(string.IsNullOrWhiteSpace(emptyReady));
            Assert.False(string.IsNullOrWhiteSpace(emptyIndexing));
            Assert.NotEqual(emptyReady, emptyIndexing);

            string distanceZero = SimilarPhotoFormatting.DistanceText(0);
            string distanceOne = SimilarPhotoFormatting.DistanceText(1);
            string distanceEight = SimilarPhotoFormatting.DistanceText(8);
            Assert.Contains("0", distanceZero, StringComparison.Ordinal);
            Assert.Contains("100", distanceZero, StringComparison.Ordinal);
            Assert.Contains("1", distanceOne, StringComparison.Ordinal);
            Assert.Contains("8", distanceEight, StringComparison.Ordinal);
            Assert.Contains("88", distanceEight, StringComparison.Ordinal);
        }
        Assert.Empty(Texts.Warnings);
    }

    [Fact]
    public void WindowDistinguishesIndexingFromEmptyReadyShowsPartialResultsAndProgress() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            int phase = 0;
            MediaLibraryEntry matchA = ChanPhoto("a1", "cat_copy.jpg", "42", "p10");
            MediaLibraryEntry matchB = ChanPhoto("a2", "cat_crop.jpg", "43", "p20");

            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(phase switch
                {
                    0 => new PhotoHashSearchResult(PhotoHashSearchStatus.Indexing, 1, [], IndexedCount: 12, EligibleCount: 100),
                    1 => new PhotoHashSearchResult(PhotoHashSearchStatus.Indexing, 1,
                        [new PhotoHashMatch(matchA, Distance: 0, OccurrenceCount: 3), new PhotoHashMatch(matchB, Distance: 6, OccurrenceCount: 1)],
                        IndexedCount: 40, EligibleCount: 100),
                    _ => new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1, [], IndexedCount: 100, EligibleCount: 100)
                }),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: null,
                PreviewTreatment: null,
                DecodeThumbnailAsync: null,
                ReleaseThumbnail: null,
                OpenEntryAsync: (_, _, _) => Task.CompletedTask,
                ShowInThreadAsync: (_, _, _) => Task.CompletedTask,
                OpenSettings: () => { },
                SourceName: "source.jpg");

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                TextBlock indexStatus = ByName<TextBlock>(window, "SimilarPhotosIndexStatus");
                ProgressBar progress = ByName<ProgressBar>(window, "SimilarPhotosIndexProgress");
                TextBlock emptyMessage = ByName<TextBlock>(window, "SimilarPhotosEmptyMessage");

                Assert.Equal(SimilarPhotosViewState.Indexing, window.ViewState);
                Assert.Equal(0, window.DisplayedRowCount);
                Assert.True(progress.IsVisible);
                Assert.Equal(12d, progress.Value);
                Assert.Equal(100d, progress.Maximum);
                Assert.Equal(Texts.T("phash.status.indexing", 12, 100), indexStatus.Text);
                Assert.Equal(Texts.T("phash.results.indexingEmpty"), emptyMessage.Text);

                phase = 1;
                await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(SimilarPhotosViewState.Indexing, window.ViewState);
                Assert.Equal(2, window.DisplayedRowCount);
                Assert.Equal(40d, progress.Value);
                TextBlock[] distances = window.GetLogicalDescendants().OfType<TextBlock>()
                    .Where(block => block.Name == "SimilarPhotoDistance").ToArray();
                Assert.Equal(2, distances.Length);
                Assert.Equal(SimilarPhotoFormatting.DistanceText(0), distances[0].Text);
                Assert.Equal(SimilarPhotoFormatting.DistanceText(6), distances[1].Text);
                TextBlock[] occurrences = window.GetLogicalDescendants().OfType<TextBlock>()
                    .Where(block => block.Name == "SimilarPhotoOccurrences").ToArray();
                Assert.True(occurrences[0].IsVisible);
                Assert.Equal(Texts.Count("phash.match.occurrences", 3), occurrences[0].Text);
                Assert.False(occurrences[1].IsVisible);

                phase = 2;
                await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(SimilarPhotosViewState.Ready, window.ViewState);
                Assert.Equal(0, window.DisplayedRowCount);
                Assert.False(progress.IsVisible);
                Assert.Equal(Texts.T("phash.status.ready", 100, 100), indexStatus.Text);
                Assert.Equal(Texts.T("phash.results.empty"), emptyMessage.Text);
                Assert.NotEqual(Texts.T("phash.results.indexingEmpty"), emptyMessage.Text);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Theory]
    [InlineData(nameof(PhotoHashSearchStatus.Disabled), nameof(SimilarPhotosViewState.Disabled))]
    [InlineData(nameof(PhotoHashSearchStatus.SourceUnavailable), nameof(SimilarPhotosViewState.SourceUnavailable))]
    [InlineData(nameof(PhotoHashSearchStatus.IndexUnavailable), nameof(SimilarPhotosViewState.IndexUnavailable))]
    public void NonSearchableStatesLoadZeroPreviewsAndDisabledOffersSettingsAction(
        string statusName, string expectedStateName) =>
        BooruComponentDispatcher.Run(async () =>
        {
            PhotoHashSearchStatus status = Enum.Parse<PhotoHashSearchStatus>(statusName);
            SimilarPhotosViewState expectedState = Enum.Parse<SimilarPhotosViewState>(expectedStateName);
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using WriteableBitmap unused = CreateBitmap();
            int decodeCalls = 0;
            int settingsOpened = 0;
            MediaLibraryEntry unexpected = BooruPhoto("b1", "777", "blocked.jpg");

            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(status, 1,
                    [new PhotoHashMatch(unexpected, 0, 1)], IndexedCount: 0, EligibleCount: 10)),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: null,
                PreviewTreatment: null,
                DecodeThumbnailAsync: (_, _, _) =>
                {
                    Interlocked.Increment(ref decodeCalls);
                    return Task.FromResult<Bitmap?>(unused);
                },
                ReleaseThumbnail: _ => { },
                OpenEntryAsync: null,
                ShowInThreadAsync: null,
                OpenSettings: () => settingsOpened++,
                SourceName: "target.jpg");

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(expectedState, window.ViewState);
                Assert.Equal(0, window.DisplayedRowCount);
                Assert.Equal(0, window.DecodedPreviewCount);
                Assert.Equal(0, Volatile.Read(ref decodeCalls));

                Button openSettings = ByName<Button>(window, "SimilarPhotosOpenSettings");
                Assert.Equal(status == PhotoHashSearchStatus.Disabled, openSettings.IsVisible);
                if (status == PhotoHashSearchStatus.Disabled)
                {
                    openSettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(1, settingsOpened);
                }
                if (status == PhotoHashSearchStatus.SourceUnavailable)
                {
                    string neutral = Texts.T("phash.window.titleUnnamed");
                    StackPanel rowsPanel = ByName<StackPanel>(window, "SimilarPhotosRows");
                    Assert.Equal(neutral, window.Title);
                    Assert.Equal(neutral, AutomationProperties.GetName(window));
                    Assert.Equal(neutral, AutomationProperties.GetName(rowsPanel));
                    Assert.DoesNotContain("target.jpg", window.Title ?? string.Empty, StringComparison.Ordinal);
                }
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void ContentBoundaryChangeWithWaitingDecoderCancelsImmediatelyWithdrawsDisplayedResultsAndOpensZeroNewFiles() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using WriteableBitmap booruReadyBitmap = CreateBitmap();
            using WriteableBitmap booruLateBitmap = CreateBitmap();
            using WriteableBitmap safeChanBitmap = CreateBitmap();
            MediaLibraryEntry booruReady = BooruPhoto("b1", "101", "booru_ready.jpg");
            MediaLibraryEntry booruWaiting = BooruPhoto("b2", "102", "booru_waiting.jpg");
            MediaLibraryEntry safeChan = ChanPhoto("c1", "chan_ok.jpg", "9", "p1");

            long generation = 1;
            bool allowBooru = true;
            Action? contentChanged = null;
            int decodeCallsForBooru = 0;
            List<Bitmap> released = [];
            object releaseLock = new();

            TaskCompletionSource waitingDecoderEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource waitingDecoderCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<Bitmap?> lateDecodeResult = new(TaskCreationOptions.RunContinuationsAsynchronously);

            SimilarPhotosServices services = new(
                SearchAsync: _ =>
                {
                    long current = Volatile.Read(ref generation);
                    IReadOnlyList<PhotoHashMatch> matches = Volatile.Read(ref allowBooru)
                        ? [new PhotoHashMatch(booruReady, 1, 1), new PhotoHashMatch(booruWaiting, 2, 1)]
                        : [new PhotoHashMatch(safeChan, 3, 1)];
                    return Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, current, matches, 20, 20));
                },
                ReadContentGeneration: () => Volatile.Read(ref generation),
                SubscribeContentChanged: handler =>
                {
                    contentChanged += handler;
                    return new CallbackDisposable(() => contentChanged -= handler);
                },
                AllowsEntry: entry => entry.BooruPostId == null || Volatile.Read(ref allowBooru),
                PreviewTreatment: _ => BooruPreviewTreatment.Show,
                DecodeThumbnailAsync: async (entry, _, token) =>
                {
                    if (entry.BooruPostId != null) Interlocked.Increment(ref decodeCallsForBooru);
                    if (entry.AssetId == booruReady.AssetId)
                        return booruReadyBitmap;
                    if (entry.AssetId == booruWaiting.AssetId)
                    {
                        using CancellationTokenRegistration reg = token.Register(() => waitingDecoderCancelled.TrySetResult());
                        waitingDecoderEntered.TrySetResult();
                        // Even if a decoder ignores cancellation and returns a late bitmap, the UI must discard and release it.
                        return await lateDecodeResult.Task;
                    }
                    return safeChanBitmap;
                },
                ReleaseThumbnail: bitmap => { lock (releaseLock) released.Add(bitmap); },
                OpenEntryAsync: (_, _, _) => Task.CompletedTask,
                ShowInThreadAsync: null,
                OpenSettings: null,
                SourceName: "query.jpg");

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                await waitingDecoderEntered.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                await BooruTestSupport.WaitAsync(() => window.DecodedPreviewCount == 1, "the first Booru preview to render");

                Assert.Equal(SimilarPhotosViewState.Ready, window.ViewState);
                Assert.Equal(2, window.DisplayedRowCount);
                Assert.Equal(2, Volatile.Read(ref decodeCallsForBooru));
                int callsBeforeBlock = Volatile.Read(ref decodeCallsForBooru);

                // Block Booru entries and fire PhotoHashContentChanged from a background thread while decoder #2 is waiting.
                Volatile.Write(ref allowBooru, false);
                Interlocked.Increment(ref generation);
                await Task.Run(() => contentChanged?.Invoke(), BooruComponentDispatcher.Cancellation);

                await waitingDecoderCancelled.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                await BooruTestSupport.WaitAsync(
                    () => window.ViewState == SimilarPhotosViewState.Withdrawn
                        && window.DisplayedRowCount == 0
                        && window.DecodedPreviewCount == 0,
                    "displayed results and previews to withdraw on boundary change");

                lock (releaseLock) Assert.Contains(booruReadyBitmap, released);
                Assert.Equal(callsBeforeBlock, Volatile.Read(ref decodeCallsForBooru));

                // Late bitmap returned after boundary revocation must be released immediately and never shown.
                lateDecodeResult.TrySetResult(booruLateBitmap);
                await BooruTestSupport.WaitAsync(() => { lock (releaseLock) return released.Contains(booruLateBitmap); },
                    "the late revoked bitmap to be released");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, window.DisplayedRowCount);
                Assert.Equal(0, window.DecodedPreviewCount);
                Assert.Equal(callsBeforeBlock, Volatile.Read(ref decodeCallsForBooru));

                // Explicit refresh under the new generation shows only the still-allowed entry; zero new Booru decodes.
                await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                await BooruTestSupport.WaitAsync(() => window.DisplayedRowCount == 1 && window.DecodedPreviewCount == 1,
                    "the allowed post-refresh result");
                Assert.Equal(safeChan.AssetId, Assert.Single(window.DisplayedEntries).AssetId);
                Assert.Equal(callsBeforeBlock, Volatile.Read(ref decodeCallsForBooru));
            }
            finally
            {
                lateDecodeResult.TrySetResult(null);
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void StaleSearchResultAndRowActionAfterBoundaryShiftAreRefused() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using WriteableBitmap preview = CreateBitmap();
            long generation = 1;
            int decodeCalls = 0;
            int openCalls = 0;
            TaskCompletionSource<PhotoHashSearchResult>? pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            MediaLibraryEntry booru = BooruPhoto("b9", "900", "stale.jpg");

            SimilarPhotosServices services = new(
                SearchAsync: _ => pending != null
                    ? pending.Task
                    : Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, Volatile.Read(ref generation),
                        [new PhotoHashMatch(booru, 1, 1)], 10, 10)),
                ReadContentGeneration: () => Volatile.Read(ref generation),
                SubscribeContentChanged: null,
                AllowsEntry: _ => true,
                PreviewTreatment: _ => BooruPreviewTreatment.Show,
                DecodeThumbnailAsync: (_, _, _) =>
                {
                    Interlocked.Increment(ref decodeCalls);
                    return Task.FromResult<Bitmap?>(preview);
                },
                ReleaseThumbnail: _ => { },
                OpenEntryAsync: (_, _, _) => { Interlocked.Increment(ref openCalls); return Task.CompletedTask; },
                ShowInThreadAsync: null,
                OpenSettings: null,
                SourceName: "query.jpg");

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(SimilarPhotosViewState.Searching, window.ViewState);

                // Generation advances before the in-flight search finishes.
                Interlocked.Increment(ref generation);
                pending.TrySetResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, ContentGeneration: 1,
                    [new PhotoHashMatch(booru, 1, 1)], 10, 10));
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(SimilarPhotosViewState.Withdrawn, window.ViewState);
                Assert.Equal(0, window.DisplayedRowCount);
                Assert.Equal(0, Volatile.Read(ref decodeCalls));

                // Refresh under generation 2 succeeds; advancing generation before clicking Open refuses the open and withdraws rows.
                pending = null;
                await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, window.DisplayedRowCount);

                Interlocked.Increment(ref generation);
                Button open = Assert.Single(window.GetLogicalDescendants().OfType<Button>(), b => b.Name == "SimilarPhotoOpen");
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(0, Volatile.Read(ref openCalls));
                Assert.Equal(SimilarPhotosViewState.Withdrawn, window.ViewState);
                Assert.Equal(0, window.DisplayedRowCount);
                Assert.Equal(Texts.T("phash.action.entryUnavailable"), ByName<TextBlock>(window, "SimilarPhotosActionStatus").Text);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void AuthorizedThumbnailLoadRevokedAfterManifestReadNeverOpensOriginalFile() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            byte[] pngBytes = UniquePngBytes();
            DiskPhotoFixture fixture = await SeedDiskBooruPhotoAsync(temp.Path, "booru-101", "101", "secret.png", pngBytes);
            string byteKey = Assert.IsType<string>(MediaLibraryGrouping.ByteKey(fixture.Entry));
            string diskCacheDirectory = ImageTileDiskCache.DirectoryFor(fixture.Manifest);

            // 1. Revocation right after openManifest returns (before original file open): zero decode, zero cache, zero disk tile.
            bool allowed = true;
            Bitmap? revoked = await MediaTileThumbnails.LoadAuthorizedImageAsync(
                fixture.Entry,
                async (directory, token) =>
                {
                    MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory, temp.Path, token);
                    Volatile.Write(ref allowed, false);
                    return snapshot;
                },
                () => Volatile.Read(ref allowed),
                CancellationToken.None);
            Assert.Null(revoked);
            Assert.Null(MediaTileThumbnails.Cache.TryAcquire(byteKey));
            Assert.True(!Directory.Exists(diskCacheDirectory) || Directory.GetFiles(diskCacheDirectory).Length == 0);

            // 2. Delete the original file on disk so any OS open throws FileNotFoundException.
            //    Revoking after manifest load (or directly in DecodeThumbnailAsync) must return null without touching the file.
            File.Delete(fixture.FilePath);
            Volatile.Write(ref allowed, true);
            Bitmap? revokedMissing = await MediaTileThumbnails.LoadAuthorizedImageAsync(
                fixture.Entry,
                async (directory, token) =>
                {
                    MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory, temp.Path, token);
                    Volatile.Write(ref allowed, false);
                    return snapshot;
                },
                () => Volatile.Read(ref allowed),
                CancellationToken.None);
            Assert.Null(revokedMissing);

            VerifiedFileMemo memo = new();
            ArchiveAssetRow row = new(fixture.Manifest, fixture.Asset);
            Assert.Null(await ArchivePage.DecodeThumbnailAsync(row, CancellationToken.None, verifiedFiles: memo, persistTile: true, allowsMedia: () => false));
            Assert.Equal(0, memo.Count);
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                ArchivePage.DecodeThumbnailAsync(row, CancellationToken.None, verifiedFiles: memo, persistTile: true, allowsMedia: () => true));

            // 3. Positive control: restoring the valid original and keeping authorization decodes a real bitmap.
            await File.WriteAllBytesAsync(fixture.FilePath, pngBytes);
            Bitmap? loaded = await MediaTileThumbnails.LoadAuthorizedImageAsync(
                fixture.Entry,
                (directory, token) => MediaAssetReader.OpenAsync(directory, temp.Path, token),
                () => true,
                CancellationToken.None);
            Assert.NotNull(loaded);
            try
            {
                Assert.True(loaded.PixelSize.Width > 0 && loaded.PixelSize.Height > 0);
            }
            finally
            {
                MediaTileThumbnails.Release(loaded);
            }
        });

    [Fact]
    public void DialogTokenCancellationStopsOccurrenceDecodeEvenWhileSecondViewWaitsOnIdenticalBytes() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            byte[] sharedBytes = UniquePngBytes();
            DiskPhotoFixture booru = await SeedDiskBooruPhotoAsync(temp.Path, "booru-202", "202", "booru_202.png", sharedBytes);
            DiskPhotoFixture chan = await SeedDiskChanPhotoAsync(temp.Path, "chan-202", "chan_202.png", sharedBytes);
            string sharedKey = Assert.IsType<string>(MediaLibraryGrouping.ByteKey(booru.Entry));
            Assert.Equal(sharedKey, MediaLibraryGrouping.ByteKey(chan.Entry));

            // Delete the Booru original on disk while keeping the identical Chan file valid:
            // any OS open of the Booru occurrence after revocation throws FileNotFoundException and fails the test.
            File.Delete(booru.FilePath);

            TaskCompletionSource secondViewWaiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource releaseSecondView = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource booruManifestRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource releaseBooruManifest = new(TaskCreationOptions.RunContinuationsAsynchronously);

            Task<Bitmap?> secondViewTask = MediaTileThumbnails.KeepGatedAsync(
                null,
                ThumbnailDecodePriority.Image,
                sharedKey,
                async sharedToken =>
                {
                    secondViewWaiting.TrySetResult();
                    await releaseSecondView.Task.WaitAsync(sharedToken);
                    return await ArchivePage.DecodeThumbnailAsync(
                        new ArchiveAssetRow(chan.Manifest, chan.Asset),
                        sharedToken,
                        verifiedFiles: MediaTileThumbnails.Verified,
                        persistTile: false);
                },
                CancellationToken.None);

            await secondViewWaiting.Task.WaitAsync(BooruComponentDispatcher.Cancellation);

            long generation = 1;
            bool allowBooru = true;
            Action? contentChanged = null;
            Exception? unexpectedDecodeError = null;

            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(
                    PhotoHashSearchStatus.Ready,
                    Volatile.Read(ref generation),
                    [new PhotoHashMatch(booru.Entry, 0, 1)],
                    10,
                    10)),
                ReadContentGeneration: () => Volatile.Read(ref generation),
                SubscribeContentChanged: handler =>
                {
                    contentChanged += handler;
                    return new CallbackDisposable(() => contentChanged -= handler);
                },
                AllowsEntry: entry => entry.BooruPostId == null || Volatile.Read(ref allowBooru),
                PreviewTreatment: _ => BooruPreviewTreatment.Show,
                DecodeThumbnailAsync: async (entry, expectedGeneration, token) =>
                {
                    try
                    {
                        return await Task.Run(() => MediaTileThumbnails.LoadAuthorizedImageAsync(
                            entry,
                            async (directory, innerToken) =>
                            {
                                MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory, temp.Path, innerToken);
                                booruManifestRead.TrySetResult();
                                // Return the manifest right after revocation to exercise the post-manifest file-open boundary.
                                await releaseBooruManifest.Task;
                                return snapshot;
                            },
                            () => !token.IsCancellationRequested
                                && Volatile.Read(ref generation) == expectedGeneration
                                && Volatile.Read(ref allowBooru),
                            token), token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception error)
                    {
                        unexpectedDecodeError = error;
                        throw;
                    }
                },
                ReleaseThumbnail: MediaTileThumbnails.Release,
                OpenEntryAsync: null,
                ShowInThreadAsync: null,
                OpenSettings: null,
                SourceName: "query.jpg");

            using SimilarPhotosWindow window = new(services);
            Bitmap? secondBitmap = null;
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                await booruManifestRead.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                Task pendingThumbnails = window.ActiveThumbnailTasks;

                // Revoke while the second view is still waiting on the identical byte key in MediaTileThumbnails.Inflight.
                Volatile.Write(ref allowBooru, false);
                Interlocked.Increment(ref generation);
                await Task.Run(() => contentChanged?.Invoke(), BooruComponentDispatcher.Cancellation);
                releaseBooruManifest.TrySetResult();

                await pendingThumbnails.WaitAsync(BooruComponentDispatcher.Cancellation);
                await BooruTestSupport.WaitAsync(
                    () => window.ViewState == SimilarPhotosViewState.Withdrawn
                        && window.DisplayedRowCount == 0
                        && window.DecodedPreviewCount == 0,
                    "withdrawal with a second view waiting on identical bytes");
                Assert.Null(unexpectedDecodeError);

                // The second view waiting on the allowed Chan occurrence must remain uncancelled and complete cleanly.
                Assert.False(secondViewTask.IsCompleted);
                releaseSecondView.TrySetResult();
                secondBitmap = await secondViewTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Assert.NotNull(secondBitmap);

                // Reverse order: View 1 enters decode BEFORE View 2 joins the same byte key.
                // Cancelling View 1's dialog token must cancel View 1's decode token immediately even while View 2 keeps waiting.
                byte[] sharedBytes2 = UniquePngBytes();
                DiskPhotoFixture booru2 = await SeedDiskBooruPhotoAsync(temp.Path, "booru-203", "203", "booru_203.png", sharedBytes2);
                string sharedKey2 = Assert.IsType<string>(MediaLibraryGrouping.ByteKey(booru2.Entry));
                MediaThumbnailCache<PreviewStub> isolatedCache = new(16);
                ThumbnailInflight<PreviewStub> isolatedInflight = new(isolatedCache);
                TaskCompletionSource view1EnteredDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource view1DecodeCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource view2EnteredDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource<PreviewStub?> releaseView2 = new(TaskCreationOptions.RunContinuationsAsynchronously);

                using CancellationTokenSource dialogCts = new();
                try
                {
                    Task<PreviewStub?> view1 = MediaTileThumbnails.LoadAuthorizedImageAsync(
                        isolatedCache,
                        booru2.Entry,
                        (directory, ct) => MediaAssetReader.OpenAsync(directory, temp.Path, ct),
                        () => !dialogCts.IsCancellationRequested,
                        async (_, _, decodeToken) =>
                        {
                            using CancellationTokenRegistration reg = decodeToken.Register(() => view1DecodeCancelled.TrySetResult());
                            view1EnteredDecode.TrySetResult();
                            await Task.Delay(Timeout.InfiniteTimeSpan, decodeToken);
                            return new PreviewStub();
                        },
                        dialogCts.Token);

                    await view1EnteredDecode.Task.WaitAsync(BooruComponentDispatcher.Cancellation);

                    Task<PreviewStub?> view2 = MediaTileThumbnails.KeepGatedAsync(
                        isolatedCache,
                        isolatedInflight,
                        null,
                        ThumbnailDecodePriority.Image,
                        sharedKey2,
                        sharedToken =>
                        {
                            view2EnteredDecode.TrySetResult();
                            return releaseView2.Task.WaitAsync(sharedToken);
                        },
                        CancellationToken.None);

                    await view2EnteredDecode.Task.WaitAsync(BooruComponentDispatcher.Cancellation);

                    dialogCts.Cancel();
                    await view1DecodeCancelled.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => view1).WaitAsync(BooruComponentDispatcher.Cancellation);

                    using PreviewStub chanPreview = new();
                    releaseView2.TrySetResult(chanPreview);
                    PreviewStub? resolvedView2 = await view2.WaitAsync(BooruComponentDispatcher.Cancellation);
                    Assert.Same(chanPreview, resolvedView2);
                    isolatedCache.Release(chanPreview);
                }
                finally
                {
                    dialogCts.Cancel();
                    releaseView2.TrySetResult(null);
                }
            }
            finally
            {
                releaseBooruManifest.TrySetResult();
                releaseSecondView.TrySetResult();
                if (secondBitmap != null) MediaTileThumbnails.Release(secondBitmap);
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void GalleryResolutionCancelsAndRefusesManifestOpenOnContentBoundaryRevocation() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            lease.Admission.CompleteStartup();
            BooruContentProfileStore profileStore = new(lease);
            using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter())
                profileStore.SaveAdmitted(new BooruContentSettings(BooruPostClaimRating.General, string.Empty, []), profileStore.Load().Revision, writer);

            byte[] pngBytes = UniquePngBytes();
            DiskPhotoFixture fixture = await SeedDiskBooruPhotoAsync(temp.Path, "downloads/303", "303", "booru_303.png", pngBytes);
            BooruCatalogStore catalogStore = new(temp.Path, lease);
            catalogStore.UpsertPost(
                new BooruPostClaim(BooruMediaIdentity.Source, "303", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g"),
                DateTimeOffset.UnixEpoch);
            catalogStore.LinkLocalAsset(BooruMediaIdentity.Source, "303", fixture.Asset.AssetId, fixture.FilePath);

            // 1. Positive control: resolves a real Booru GalleryEntry when allowed.
            IReadOnlyList<GalleryEntry> resolved = await MainWindow.ResolveSimilarMatchGalleryAsync(
                fixture.Entry,
                () => true,
                _ => throw new InvalidOperationException("Archive reader must not be opened for a Booru entry."),
                (directory, ct) => MediaAssetReader.OpenAsync(directory, temp.Path, ct),
                () => catalogStore.Read(),
                () => null,
                CancellationToken.None);
            Assert.Equal(fixture.Asset.AssetId, Assert.Single(resolved).Asset.AssetId);

            // 2. Revocation right before manifest open (during catalog read) prevents opening the manifest at all.
            bool preManifestAllowed = true;
            int preManifestOpens = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MainWindow.ResolveSimilarMatchGalleryAsync(
                fixture.Entry,
                () => Volatile.Read(ref preManifestAllowed),
                _ => throw new InvalidOperationException("Archive reader must not be opened."),
                (directory, ct) =>
                {
                    Interlocked.Increment(ref preManifestOpens);
                    return MediaAssetReader.OpenAsync(directory, temp.Path, ct);
                },
                () =>
                {
                    BooruCatalogSnapshot snapshot = catalogStore.Read();
                    Volatile.Write(ref preManifestAllowed, false);
                    return snapshot;
                },
                () => null,
                CancellationToken.None));
            Assert.Equal(0, Volatile.Read(ref preManifestOpens));

            // 3. End-to-end from SimilarPhotosWindow Open button: revocation cancels the live token passed into gallery resolution.
            long generation = 1;
            bool allowBooru = true;
            Action? contentChanged = null;
            int galleryOpenedCount = 0;
            TaskCompletionSource enteredManifest = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource manifestTokenCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource releaseManifest = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource resolveFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);

            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(
                    PhotoHashSearchStatus.Ready,
                    Volatile.Read(ref generation),
                    [new PhotoHashMatch(fixture.Entry, 0, 1)],
                    10,
                    10)),
                ReadContentGeneration: () => Volatile.Read(ref generation),
                SubscribeContentChanged: handler =>
                {
                    contentChanged += handler;
                    return new CallbackDisposable(() => contentChanged -= handler);
                },
                AllowsEntry: entry => entry.BooruPostId == null || Volatile.Read(ref allowBooru),
                PreviewTreatment: _ => BooruPreviewTreatment.Hide,
                DecodeThumbnailAsync: null,
                ReleaseThumbnail: null,
                OpenEntryAsync: async (entry, expectedGen, token) =>
                {
                    try
                    {
                        IReadOnlyList<GalleryEntry> entries = await MainWindow.ResolveSimilarMatchGalleryAsync(
                            entry,
                            () => !token.IsCancellationRequested
                                && Volatile.Read(ref generation) == expectedGen
                                && Volatile.Read(ref allowBooru),
                            _ => throw new InvalidOperationException("Archive reader must not be opened."),
                            async (_, innerToken) =>
                            {
                                Assert.True(innerToken.CanBeCanceled);
                                using CancellationTokenRegistration reg = innerToken.Register(() => manifestTokenCancelled.TrySetResult());
                                enteredManifest.TrySetResult();
                                // Return a manifest late despite cancellation to exercise post-await refusal as well.
                                await releaseManifest.Task;
                                return fixture.Manifest;
                            },
                            () => catalogStore.Read(),
                            () => null,
                            token);
                        if (entries.Count > 0) Interlocked.Increment(ref galleryOpenedCount);
                    }
                    finally
                    {
                        resolveFinished.TrySetResult();
                    }
                },
                ShowInThreadAsync: null,
                OpenSettings: null,
                SourceName: "query.jpg");

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                Button open = Assert.Single(window.GetLogicalDescendants().OfType<Button>(), b => b.Name == "SimilarPhotoOpen");
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await enteredManifest.Task.WaitAsync(BooruComponentDispatcher.Cancellation);

                Volatile.Write(ref allowBooru, false);
                Interlocked.Increment(ref generation);
                await Task.Run(() => contentChanged?.Invoke(), BooruComponentDispatcher.Cancellation);

                await manifestTokenCancelled.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                releaseManifest.TrySetResult();
                await resolveFinished.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                await BooruTestSupport.WaitAsync(
                    () => window.ViewState == SimilarPhotosViewState.Withdrawn && window.DisplayedRowCount == 0,
                    "withdrawal during gallery resolution");
                Assert.Equal(0, Volatile.Read(ref galleryOpenedCount));
            }
            finally
            {
                releaseManifest.TrySetResult();
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void MainWindowPerceptualHashWiringUsesAuthorizedImageLoaderAndPropagatesCancellationToGallery()
    {
        SyntaxNode shell = CSharpSource.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop", "Shell", "MainWindow.PerceptualHash.cs")));

        MethodDeclarationSyntax decode = shell.Method("DecodeSimilarPhotoThumbnailAsync");
        Assert.Single(decode.Calls(nameof(MediaTileThumbnails.LoadAuthorizedImageAsync), nameof(MediaTileThumbnails)));
        Assert.Empty(decode.Calls(nameof(MediaTileThumbnails.LoadAsync), nameof(MediaTileThumbnails)));

        MethodDeclarationSyntax openGallery = shell.Method("OpenSimilarMatchInGalleryAsync");
        Assert.Single(openGallery.Calls(nameof(MainWindow.ResolveSimilarMatchGalleryAsync)));
        Assert.DoesNotContain(openGallery.DescendantNodes().OfType<MemberAccessExpressionSyntax>(),
            access => access.Expression is IdentifierNameSyntax { Identifier.ValueText: nameof(CancellationToken) }
                && access.Name.Identifier.ValueText == nameof(CancellationToken.None));

        MethodDeclarationSyntax resolveGallery = shell.Method(nameof(MainWindow.ResolveSimilarMatchGalleryAsync));
        InvocationExpressionSyntax resolveCall = Assert.Single(resolveGallery.Calls(nameof(MediaLibraryGallery.ResolveAsync), nameof(MediaLibraryGallery)));
        Assert.DoesNotContain(resolveCall.ArgumentList.DescendantNodes().OfType<MemberAccessExpressionSyntax>(),
            access => access.Expression is IdentifierNameSyntax { Identifier.ValueText: nameof(CancellationToken) }
                && access.Name.Identifier.ValueText == nameof(CancellationToken.None));
    }

    [Fact]
    public void RevocationReplacesSourceFilenameInWindowTitleAndAccessibilityNameAcrossLanguageSwitches() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            const string sourceFileName = "restricted_source_42.jpg";
            long generation = 1;
            bool allowSource = true;
            Action? contentChanged = null;
            MediaLibraryEntry booru = BooruPhoto("b42", "4242", "match_42.jpg");

            SimilarPhotosServices services = new(
                SearchAsync: _ =>
                {
                    long current = Volatile.Read(ref generation);
                    return Task.FromResult(Volatile.Read(ref allowSource)
                        ? new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, current, [new PhotoHashMatch(booru, 1, 1)], 10, 10)
                        : new PhotoHashSearchResult(PhotoHashSearchStatus.SourceUnavailable, current, [], 10, 10));
                },
                ReadContentGeneration: () => Volatile.Read(ref generation),
                SubscribeContentChanged: handler =>
                {
                    contentChanged += handler;
                    return new CallbackDisposable(() => contentChanged -= handler);
                },
                AllowsEntry: _ => Volatile.Read(ref allowSource),
                PreviewTreatment: _ => BooruPreviewTreatment.Hide,
                DecodeThumbnailAsync: null,
                ReleaseThumbnail: null,
                OpenEntryAsync: null,
                ShowInThreadAsync: null,
                OpenSettings: null,
                SourceName: sourceFileName);

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                StackPanel rowsPanel = ByName<StackPanel>(window, "SimilarPhotosRows");
                string namedEnglish = Texts.T("phash.window.title", sourceFileName);
                Assert.Equal(namedEnglish, window.Title);
                Assert.Equal(namedEnglish, AutomationProperties.GetName(window));
                Assert.Equal(namedEnglish, AutomationProperties.GetName(rowsPanel));

                // Revoke from a background thread: window title and accessibility names must switch to the neutral title.
                Volatile.Write(ref allowSource, false);
                Interlocked.Increment(ref generation);
                await Task.Run(() => contentChanged?.Invoke(), BooruComponentDispatcher.Cancellation);

                string neutralEnglish = Texts.T("phash.window.titleUnnamed");
                await BooruTestSupport.WaitAsync(
                    () => window.ViewState == SimilarPhotosViewState.Withdrawn && window.Title == neutralEnglish,
                    "neutral title on withdrawal");
                Assert.Equal(neutralEnglish, AutomationProperties.GetName(window));
                Assert.Equal(neutralEnglish, AutomationProperties.GetName(rowsPanel));
                Assert.DoesNotContain(sourceFileName, window.Title ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain(sourceFileName, AutomationProperties.GetName(window) ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain(sourceFileName, AutomationProperties.GetName(rowsPanel) ?? string.Empty, StringComparison.Ordinal);

                // Live language switch after withdrawal must localize the neutral title and never restore the revoked filename.
                Texts.SetLanguage("de");
                string neutralGerman = Texts.T("phash.window.titleUnnamed");
                Assert.NotEqual(neutralEnglish, neutralGerman);
                await BooruTestSupport.WaitAsync(() => window.Title == neutralGerman, "German neutral title after withdrawal");
                Assert.Equal(neutralGerman, AutomationProperties.GetName(window));
                Assert.Equal(neutralGerman, AutomationProperties.GetName(rowsPanel));
                Assert.DoesNotContain(sourceFileName, window.Title ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain(sourceFileName, AutomationProperties.GetName(window) ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain(sourceFileName, AutomationProperties.GetName(rowsPanel) ?? string.Empty, StringComparison.Ordinal);

                // Refreshing into SourceUnavailable must keep the neutral title and accessibility names.
                await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(SimilarPhotosViewState.SourceUnavailable, window.ViewState);
                Assert.Equal(neutralGerman, window.Title);
                Assert.Equal(neutralGerman, AutomationProperties.GetName(window));
                Assert.Equal(neutralGerman, AutomationProperties.GetName(rowsPanel));
                Assert.DoesNotContain(sourceFileName, window.Title ?? string.Empty, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void PreviewTreatmentHidePreventsDecodeBlurPermitsDecodeAndSwitchingBackToHideReleasesBitmap() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using WriteableBitmap preview = CreateBitmap();
            BooruPreviewTreatment treatment = BooruPreviewTreatment.Hide;
            int decodeCalls = 0;
            List<Bitmap> released = [];
            MediaLibraryEntry booru = BooruPhoto("b5", "505", "sensitive.jpg");

            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1,
                    [new PhotoHashMatch(booru, 2, 1)], 10, 10)),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: _ => true,
                PreviewTreatment: _ => treatment,
                DecodeThumbnailAsync: (_, _, _) =>
                {
                    Interlocked.Increment(ref decodeCalls);
                    return Task.FromResult<Bitmap?>(preview);
                },
                ReleaseThumbnail: released.Add,
                OpenEntryAsync: null,
                ShowInThreadAsync: null,
                OpenSettings: null,
                SourceName: "query.jpg");

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(1, window.DisplayedRowCount);
                Assert.Equal(BooruPreviewTreatment.Hide, window.RowPreviewTreatmentForTests(0));
                Assert.Equal(0, window.DecodedPreviewCount);
                Assert.Equal(0, Volatile.Read(ref decodeCalls));

                treatment = BooruPreviewTreatment.Blur;
                window.RefreshPreviewPresentation();
                await BooruTestSupport.WaitAsync(() => window.DecodedPreviewCount == 1, "blurred preview to load");
                Assert.Equal(BooruPreviewTreatment.Blur, window.RowPreviewTreatmentForTests(0));
                Assert.Equal(1, Volatile.Read(ref decodeCalls));

                treatment = BooruPreviewTreatment.Hide;
                window.RefreshPreviewPresentation();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(BooruPreviewTreatment.Hide, window.RowPreviewTreatmentForTests(0));
                Assert.Equal(0, window.DecodedPreviewCount);
                Assert.Single(released, preview);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void LiveLanguageSwitchUpdatesWindowAndRowsWithoutRerunningSearch() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            int searches = 0;
            MediaLibraryEntry match = ChanPhoto("c2", "photo.jpg", "7", "p9");
            SimilarPhotosServices services = new(
                SearchAsync: _ =>
                {
                    Interlocked.Increment(ref searches);
                    return Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1,
                        [new PhotoHashMatch(match, 4, 2)], 5, 10));
                },
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: null,
                PreviewTreatment: null,
                DecodeThumbnailAsync: null,
                ReleaseThumbnail: null,
                OpenEntryAsync: null,
                ShowInThreadAsync: null,
                OpenSettings: null,
                SourceName: "origin.jpg");

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                TextBlock indexStatus = ByName<TextBlock>(window, "SimilarPhotosIndexStatus");
                TextBlock distance = Assert.Single(window.GetLogicalDescendants().OfType<TextBlock>(),
                    block => block.Name == "SimilarPhotoDistance");
                Assert.Equal("5 of 10 photos indexed", indexStatus.Text);
                Assert.Contains("4 bits", distance.Text, StringComparison.Ordinal);

                Texts.SetLanguage("de");
                await BooruTestSupport.WaitAsync(() => indexStatus.Text == "5 von 10 Fotos indiziert", "German live language refresh");
                Assert.Equal("Ähnliche Fotos: origin.jpg", window.Title);
                Assert.Contains("4 Bit", distance.Text, StringComparison.Ordinal);
                Assert.Equal(1, Volatile.Read(ref searches));
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void ContextMenuEligibilityCoversStaticPhotosVideosMissingPreviewOnlyAndMultiSelection()
    {
        MediaLibraryEntry photo = ChanPhoto("a1", "photo.jpg", "1", "p1");
        MediaLibraryEntry missing = photo with { Presence = MediaLibraryPresence.Missing };
        MediaLibraryEntry video = photo with { Kind = SavedMediaKind.Video, Name = "clip.webm" };
        MediaLibraryEntry previewOnly = photo with { Variant = ArchivePreviewMedia.Variant };

        Assert.Equal((true, (string?)null), PhotoSimilarityMenu.Evaluate(photo, several: false, wired: true));
        Assert.Equal((false, MediaMenuReasons.Unavailable), PhotoSimilarityMenu.Evaluate(photo, several: false, wired: false));
        Assert.Equal((false, MediaMenuReasons.SeveralSelected), PhotoSimilarityMenu.Evaluate(photo, several: true, wired: true));
        Assert.Equal((false, MediaMenuReasons.NotSaved), PhotoSimilarityMenu.Evaluate(missing, several: false, wired: true));
        Assert.Equal((false, Texts.T("phash.menu.reason.notPhoto")), PhotoSimilarityMenu.Evaluate(video, several: false, wired: true));
        Assert.Equal((false, Texts.T("phash.menu.reason.notPhoto")), PhotoSimilarityMenu.Evaluate(previewOnly, several: false, wired: true));

        GalleryEntry galleryPhoto = GalleryEntryFor("photo.jpg", variant: "original", previewOnly: false);
        GalleryEntry galleryVideo = GalleryEntryFor("clip.webm", variant: "original", previewOnly: false);
        GalleryEntry galleryPreviewFlag = GalleryEntryFor("thumb.jpg", variant: "original", previewOnly: true);
        GalleryEntry galleryPreviewVariant = GalleryEntryFor("thumb.jpg", variant: ArchivePreviewMedia.Variant, previewOnly: false);

        Assert.Equal((true, (string?)null), PhotoSimilarityMenu.Evaluate(galleryPhoto, wired: true));
        Assert.Equal((false, MediaMenuReasons.Unavailable), PhotoSimilarityMenu.Evaluate(galleryPhoto, wired: false));
        Assert.Equal((false, Texts.T("phash.menu.reason.notPhoto")), PhotoSimilarityMenu.Evaluate(galleryVideo, wired: true));
        Assert.Equal((false, Texts.T("phash.menu.reason.notPhoto")), PhotoSimilarityMenu.Evaluate(galleryPreviewFlag, wired: true));
        Assert.Equal((false, Texts.T("phash.menu.reason.notPhoto")), PhotoSimilarityMenu.Evaluate(galleryPreviewVariant, wired: true));
    }

    private sealed record IntSetting(Func<Config, int> Get, Action<Config, int> Set);

    private static readonly Dictionary<string, IntSetting> NumericSettings = new(StringComparer.Ordinal)
    {
        [nameof(Config.PhotoHashDistance)] = new(c => c.PhotoHashDistance, (c, v) => c.PhotoHashDistance = v),
        [nameof(Config.PhotoHashMaxResults)] = new(c => c.PhotoHashMaxResults, (c, v) => c.PhotoHashMaxResults = v),
        [nameof(Config.PhotoHashCpuPercent)] = new(c => c.PhotoHashCpuPercent, (c, v) => c.PhotoHashCpuPercent = v),
        [nameof(Config.PhotoHashParallelism)] = new(c => c.PhotoHashParallelism, (c, v) => c.PhotoHashParallelism = v),
        [nameof(Config.PhotoHashFileMiB)] = new(c => c.PhotoHashFileMiB, (c, v) => c.PhotoHashFileMiB = v),
        [nameof(Config.PhotoHashMegapixels)] = new(c => c.PhotoHashMegapixels, (c, v) => c.PhotoHashMegapixels = v),
        [nameof(Config.PhotoHashDecodeMiB)] = new(c => c.PhotoHashDecodeMiB, (c, v) => c.PhotoHashDecodeMiB = v),
        [nameof(Config.PhotoHashCacheMiB)] = new(c => c.PhotoHashCacheMiB, (c, v) => c.PhotoHashCacheMiB = v),
        [nameof(Config.FolderSourceHashReadMiBPerMinute)] = new(c => c.FolderSourceHashReadMiBPerMinute, (c, v) => c.FolderSourceHashReadMiBPerMinute = v),
    };

    public static TheoryData<string, int, int, int> PhotoHashNumericRanges => new()
    {
        { nameof(Config.PhotoHashDistance), 8, 0, 64 },
        { nameof(Config.PhotoHashMaxResults), 100, 1, 500 },
        { nameof(Config.PhotoHashCpuPercent), 50, 5, 100 },
        { nameof(Config.PhotoHashParallelism), 1, 1, 2 },
        { nameof(Config.PhotoHashFileMiB), 32, 1, 64 },
        { nameof(Config.PhotoHashMegapixels), 24, 1, 40 },
        { nameof(Config.PhotoHashDecodeMiB), 32, 8, 128 },
        { nameof(Config.PhotoHashCacheMiB), 64, 8, 512 },
        { nameof(Config.FolderSourceHashReadMiBPerMinute), 64, 1, 4096 },
    };

    [Theory]
    [MemberData(nameof(PhotoHashNumericRanges))]
    public void SettingsEditorShowsValidatesSavesAndResetsPhotoHashLimits(string name, int defaultValue, int minimum, int maximum) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory directory = new();
            IntSetting setting = NumericSettings[name];
            Config? saved = null;
            Config config = new() { DownloadPath = Path.Combine(directory.Path, "media") };
            setting.Set(config, maximum);

            using SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
            NumericUpDown input = Assert.Single(editor.GetLogicalDescendants().OfType<NumericUpDown>(),
                control => AutomationProperties.GetAutomationId(control) == name + "Input");
            Assert.Equal(((decimal)minimum, (decimal)maximum, (decimal?)maximum), (input.Minimum, input.Maximum, input.Value));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(input)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(input)));
            Assert.Contains(name + "Input", editor.ResettableInputNames);

            input.Text = (maximum + 1).ToString(CultureInfo.InvariantCulture);
            ClickSave(editor);
            Assert.True(editor.HasError);
            Assert.Null(saved);

            editor.ComposeRowMenu(input)!.ToModel().Entries.Single(entry => entry.CommandId == "settings.reset-default").Invoke!();
            Assert.Equal((decimal?)defaultValue, input.Value);

            ClickSave(editor);
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "photo hash setting save"));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.Equal(defaultValue, setting.Get(Assert.IsType<Config>(saved)));

            input.Value = maximum;
            editor.ResetDraft(SettingsEditor.SettingsResetScope.WorkerBudgets);
            Assert.Equal((decimal?)defaultValue, input.Value);
        });

    [Fact]
    public void SettingsEditorTogglesSavesRevealsAndResetsPhotoHashEnabled() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory directory = new();
            Config? saved = null;
            Config config = new() { DownloadPath = Path.Combine(directory.Path, "media"), PhotoHashEnabled = false };

            using SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
            Assert.True(editor.HasSetting(SettingsFieldId.PhotoHashEnabled));
            Assert.True(editor.HasSetting(SettingsFieldId.FolderSourceHashReadMiBPerMinute));
            Assert.True(editor.RevealSetting(SettingsFieldId.PhotoHashEnabled));

            ToggleSwitch toggle = Assert.Single(editor.GetLogicalDescendants().OfType<ToggleSwitch>(),
                control => AutomationProperties.GetAutomationId(control) == nameof(Config.PhotoHashEnabled) + "Input");
            Assert.False(toggle.IsChecked == true);
            Assert.Contains(nameof(Config.PhotoHashEnabled) + "Input", editor.ResettableInputNames);

            toggle.IsChecked = true;
            ClickSave(editor);
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "photo hash toggle save"));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Assert.True(Assert.IsType<Config>(saved).PhotoHashEnabled);

            editor.ResetDraft(SettingsEditor.SettingsResetScope.LimitsArchiveIndex);
            Assert.False(toggle.IsChecked == true);
        });

    [Fact]
    public void PhotoHashCatalogTextsExistAndFormatInEveryBuiltInAndBundledLanguage()
    {
        string[] countedBases = ["phash.results.count", "phash.results.partial", "phash.match.distance", "phash.match.occurrences"];
        foreach (string code in Texts.BundledPackCodes())
        {
            using Stream packStream = Texts.OpenBundledPack(code);
            using JsonDocument pack = JsonDocument.Parse(packStream);
            JsonElement strings = pack.RootElement.GetProperty("strings");
            bool hasSingular = PluralRules.Category(code, 1) != PluralRules.Other;
            foreach ((string key, string english, _) in PhotoHashCatalog.Entries)
            {
                if (key.EndsWith(".one", StringComparison.Ordinal) && !hasSingular)
                {
                    Assert.False(strings.TryGetProperty(key, out _), $"{code} must omit singular key {key}");
                    continue;
                }
                Assert.True(strings.TryGetProperty(key, out JsonElement value), $"{code} missing {key}");
                Assert.False(string.IsNullOrWhiteSpace(value.GetString()), $"{code}/{key} is empty");
                Assert.False(string.IsNullOrWhiteSpace(english));
            }
        }

        foreach (LanguageInfo language in Texts.Languages)
        {
            Texts.SetLanguage(language.Code);
            foreach ((string key, _, _) in PhotoHashCatalog.Entries)
            {
                if (key.EndsWith(".one", StringComparison.Ordinal)) continue;
                string formatted = Array.IndexOf(countedBases, key) >= 0
                    ? Texts.Count(key, 3, 3, 88)
                    : Texts.T(key, 8, 0, 64);
                Assert.NotEqual(key, formatted);
                Assert.DoesNotContain("{0}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{1}", formatted, StringComparison.Ordinal);
                Assert.DoesNotContain("{2}", formatted, StringComparison.Ordinal);
            }
        }
        Assert.Empty(Texts.Warnings);
    }

    [Fact]
    public void MetricsFormattingCombinesSizeAndDimensionsWithoutInventingMissingValues()
    {
        Texts.SetLanguage("en");
        MediaLibraryEntry twoKiB = ChanPhoto("m1", "cat.jpg", "1", "p1");
        Assert.Equal("2 KiB · 1920 × 1080", SimilarPhotoFormatting.MetricsText(twoKiB, new PixelSize(1920, 1080)));
        Assert.Equal("2 KiB", SimilarPhotoFormatting.MetricsText(twoKiB));
        Assert.Equal("2 KiB", SimilarPhotoFormatting.MetricsText(twoKiB, new PixelSize(0, 1080)));
        Assert.Equal(string.Empty, SimilarPhotoFormatting.MetricsText(twoKiB with { Length = null }));
        Assert.Equal(string.Empty, SimilarPhotoFormatting.MetricsText(twoKiB with { Length = 0 }));
        Assert.Equal("1920 × 1080", SimilarPhotoFormatting.MetricsText(twoKiB with { Length = null }, new PixelSize(1920, 1080)));

        MediaLibraryEntry threeHalfMiB = twoKiB with { Length = 3_670_016L };
        Assert.Equal("3.5 MiB · 1920 × 1080", SimilarPhotoFormatting.MetricsText(threeHalfMiB, new PixelSize(1920, 1080)));

        Texts.SetLanguage("de");
        Assert.Equal("3,5 MiB · 1920 × 1080", SimilarPhotoFormatting.MetricsText(threeHalfMiB, new PixelSize(1920, 1080)));
    }

    [Fact]
    public void RowDisplaysFileSizeAndDimensionsRespectsHideTreatmentAndUpdatesOnLanguageSwitch() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaLibraryEntry chan = ChanPhoto("c10", "large.jpg", "12", "p1") with { Length = 3_670_016L };
            MediaLibraryEntry booru = BooruPhoto("b10", "510", "sensitive.jpg");
            BooruPreviewTreatment booruTreatment = BooruPreviewTreatment.Hide;
            int chanReads = 0;
            int booruReads = 0;

            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(
                    PhotoHashSearchStatus.Ready,
                    1,
                    [new PhotoHashMatch(chan, 1, 1), new PhotoHashMatch(booru, 2, 1)],
                    10,
                    10)),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: _ => true,
                PreviewTreatment: entry => entry.BooruPostId != null ? booruTreatment : BooruPreviewTreatment.Show,
                DecodeThumbnailAsync: null,
                ReleaseThumbnail: null,
                OpenEntryAsync: (_, _, _) => Task.CompletedTask,
                ShowInThreadAsync: null,
                OpenSettings: null,
                SourceName: "query.jpg",
                ReadDimensionsAsync: (entry, _, _) =>
                {
                    if (entry.AssetId == chan.AssetId)
                    {
                        Interlocked.Increment(ref chanReads);
                        return Task.FromResult<PixelSize?>(new PixelSize(1920, 1080));
                    }
                    Interlocked.Increment(ref booruReads);
                    return Task.FromResult<PixelSize?>(new PixelSize(1600, 900));
                },
                CompareEntryAsync: (_, _, _) => Task.CompletedTask);

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                await window.ActiveThumbnailTasks.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                Border[] rows = window.GetLogicalDescendants().OfType<Border>()
                    .Where(border => border.Name == "SimilarPhotoRow").ToArray();
                TextBlock[] metrics = window.GetLogicalDescendants().OfType<TextBlock>()
                    .Where(block => block.Name == "SimilarPhotoMetrics").ToArray();
                Button[] compareButtons = window.GetLogicalDescendants().OfType<Button>()
                    .Where(button => button.Name == "SimilarPhotoCompare").ToArray();
                Assert.Equal(2, rows.Length);
                Assert.Equal(2, metrics.Length);
                Assert.Equal(2, compareButtons.Length);

                Assert.Equal(1, Volatile.Read(ref chanReads));
                Assert.Equal(0, Volatile.Read(ref booruReads));
                Assert.True(metrics[0].IsVisible);
                Assert.Equal("3.5 MiB · 1920 × 1080", metrics[0].Text);
                Assert.Contains("3.5 MiB · 1920 × 1080", AutomationProperties.GetName(rows[0]) ?? string.Empty, StringComparison.Ordinal);

                Assert.True(metrics[1].IsVisible);
                Assert.Equal("4 KiB", metrics[1].Text);
                Assert.DoesNotContain("1600", metrics[1].Text ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain("1600", AutomationProperties.GetName(rows[1]) ?? string.Empty, StringComparison.Ordinal);

                // Switching from Hide to Blur loads and shows dimensions.
                booruTreatment = BooruPreviewTreatment.Blur;
                window.RefreshPreviewPresentation();
                await BooruTestSupport.WaitAsync(() => metrics[1].Text == "4 KiB · 1600 × 900", "blurred row dimensions to load");
                Assert.Equal(1, Volatile.Read(ref booruReads));
                Assert.Contains("1600 × 900", AutomationProperties.GetName(rows[1]) ?? string.Empty, StringComparison.Ordinal);

                // Switching back to Hide immediately clears dimensions from text and accessibility name.
                booruTreatment = BooruPreviewTreatment.Hide;
                window.RefreshPreviewPresentation();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("4 KiB", metrics[1].Text);
                Assert.DoesNotContain("1600", AutomationProperties.GetName(rows[1]) ?? string.Empty, StringComparison.Ordinal);

                // Live language switch updates decimal formatting and Compare label.
                Texts.SetLanguage("de");
                await BooruTestSupport.WaitAsync(() => metrics[0].Text == "3,5 MiB · 1920 × 1080", "German metrics formatting refresh");
                Assert.Equal(Texts.T("phash.action.compare"), compareButtons[0].Content);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void CompareButtonInvokesCallbackWithGenerationHiddenWhenUnwiredAndWithdrawnAfterBoundaryShift() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaLibraryEntry match = ChanPhoto("c20", "candidate.jpg", "20", "p20");

            // 1. Without CompareEntryAsync, the Compare button stays hidden and disabled.
            SimilarPhotosServices unwiredServices = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(
                    PhotoHashSearchStatus.Ready,
                    1,
                    [new PhotoHashMatch(match, 2, 1)],
                    5,
                    5)),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: null,
                PreviewTreatment: null,
                DecodeThumbnailAsync: null,
                ReleaseThumbnail: null,
                OpenEntryAsync: (_, _, _) => Task.CompletedTask,
                ShowInThreadAsync: null,
                OpenSettings: null,
                SourceName: "source.jpg");

            using (SimilarPhotosWindow unwiredWindow = new(unwiredServices))
            {
                try
                {
                    unwiredWindow.Show();
                    Dispatcher.UIThread.RunJobs();
                    await unwiredWindow.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                    Dispatcher.UIThread.RunJobs();

                    Button compare = Assert.Single(unwiredWindow.GetLogicalDescendants().OfType<Button>(),
                        button => button.Name == "SimilarPhotoCompare");
                    Assert.False(compare.IsVisible);
                    Assert.False(compare.IsEnabled);
                }
                finally
                {
                    unwiredWindow.Close();
                    Dispatcher.UIThread.RunJobs();
                }
            }

            // 2. With CompareEntryAsync wired, click forwards (entry, generation) and refuses after boundary shift.
            long generation = 7;
            int compareCalls = 0;
            MediaLibraryEntry? comparedEntry = null;
            long comparedGeneration = -1;
            bool comparedTokenCanCancel = false;
            TaskCompletionSource compareInvoked = new(TaskCreationOptions.RunContinuationsAsynchronously);

            SimilarPhotosServices wiredServices = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(
                    PhotoHashSearchStatus.Ready,
                    Volatile.Read(ref generation),
                    [new PhotoHashMatch(match, 2, 1)],
                    5,
                    5)),
                ReadContentGeneration: () => Volatile.Read(ref generation),
                SubscribeContentChanged: null,
                AllowsEntry: _ => true,
                PreviewTreatment: _ => BooruPreviewTreatment.Show,
                DecodeThumbnailAsync: null,
                ReleaseThumbnail: null,
                OpenEntryAsync: (_, _, _) => Task.CompletedTask,
                ShowInThreadAsync: null,
                OpenSettings: null,
                SourceName: "source.jpg",
                CompareEntryAsync: (entry, expectedGen, token) =>
                {
                    Interlocked.Increment(ref compareCalls);
                    comparedEntry = entry;
                    comparedGeneration = expectedGen;
                    comparedTokenCanCancel = token.CanBeCanceled;
                    compareInvoked.TrySetResult();
                    return Task.CompletedTask;
                });

            using SimilarPhotosWindow window = new(wiredServices);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                Button compare = Assert.Single(window.GetLogicalDescendants().OfType<Button>(),
                    button => button.Name == "SimilarPhotoCompare");
                Assert.True(compare.IsVisible);
                Assert.True(compare.IsEnabled);
                Assert.Equal(Texts.T("phash.action.compare"), compare.Content);
                Assert.Equal("SimilarPhotoCompare", AutomationProperties.GetAutomationId(compare));

                compare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await compareInvoked.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                Assert.Equal(1, Volatile.Read(ref compareCalls));
                Assert.Same(match, comparedEntry);
                Assert.Equal(7, comparedGeneration);
                Assert.True(comparedTokenCanCancel);

                // Advancing content generation before clicking Compare withdraws rows without invoking CompareEntryAsync.
                Interlocked.Increment(ref generation);
                compare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(1, Volatile.Read(ref compareCalls));
                Assert.Equal(SimilarPhotosViewState.Withdrawn, window.ViewState);
                Assert.Equal(0, window.DisplayedRowCount);
                Assert.Equal(Texts.T("phash.action.entryUnavailable"), ByName<TextBlock>(window, "SimilarPhotosActionStatus").Text);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void ComparisonPairAndResolutionAlwaysPlaceSearchImageLeftAndRespectBoundary() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            lease.Admission.CompleteStartup();
            BooruContentProfileStore profileStore = new(lease);
            using (ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter())
                profileStore.SaveAdmitted(new BooruContentSettings(BooruPostClaimRating.General, string.Empty, []), profileStore.Load().Revision, writer);

            DiskPhotoFixture source = await SeedDiskBooruPhotoAsync(temp.Path, "downloads/401", "401", "source_401.png", UniquePngBytes());
            DiskPhotoFixture match = await SeedDiskBooruPhotoAsync(temp.Path, "downloads/402", "402", "match_402.png", UniquePngBytes());
            BooruCatalogStore catalogStore = new(temp.Path, lease);
            catalogStore.UpsertPost(
                new BooruPostClaim(BooruMediaIdentity.Source, "401", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g"),
                DateTimeOffset.UnixEpoch);
            catalogStore.LinkLocalAsset(BooruMediaIdentity.Source, "401", source.Asset.AssetId, source.FilePath);
            catalogStore.UpsertPost(
                new BooruPostClaim(BooruMediaIdentity.Source, "402", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.General, RawRating: "g"),
                DateTimeOffset.UnixEpoch);
            catalogStore.LinkLocalAsset(BooruMediaIdentity.Source, "402", match.Asset.AssetId, match.FilePath);

            MediaLibraryEntry[] pair = MainWindow.BuildSimilarComparisonPair(source.Entry, match.Entry);
            Assert.Equal(2, pair.Length);
            Assert.Same(source.Entry, pair[0]);
            Assert.Same(match.Entry, pair[1]);

            // 1. From MediaLibraryEntry source (fixedSourceEntry == null): search image left [0], match right [1].
            IReadOnlyList<GalleryEntry> resolvedFromLibrary = await MainWindow.ResolveSimilarComparisonPairAsync(
                source.Entry,
                fixedSourceEntry: null,
                match.Entry,
                () => true,
                _ => throw new InvalidOperationException("Archive reader must not be opened for Booru entries."),
                (directory, ct) => MediaAssetReader.OpenAsync(directory, temp.Path, ct),
                () => catalogStore.Read(),
                () => null,
                CancellationToken.None);
            Assert.Equal(2, resolvedFromLibrary.Count);
            Assert.Equal(source.Asset.AssetId, resolvedFromLibrary[0].Asset.AssetId);
            Assert.Equal(match.Asset.AssetId, resolvedFromLibrary[1].Asset.AssetId);

            // 2. From GalleryEntry source (fixedSourceEntry != null): fixed search image left [0], match right [1].
            GalleryEntry gallerySource = resolvedFromLibrary[0];
            MediaLibraryEntry displayFromGallery = MainWindow.DisplayEntryForSimilarSource(gallerySource);
            Assert.Equal("source_401.png", displayFromGallery.Name);
            Assert.Equal(source.Asset.AssetId, displayFromGallery.AssetId);
            Assert.Equal("401", displayFromGallery.BooruPostId);

            IReadOnlyList<GalleryEntry> resolvedFromGallery = await MainWindow.ResolveSimilarComparisonPairAsync(
                displayFromGallery,
                fixedSourceEntry: gallerySource,
                match.Entry,
                () => true,
                _ => throw new InvalidOperationException("Archive reader must not be opened for Booru entries."),
                (directory, ct) => MediaAssetReader.OpenAsync(directory, temp.Path, ct),
                () => catalogStore.Read(),
                () => null,
                CancellationToken.None);
            Assert.Equal(2, resolvedFromGallery.Count);
            Assert.Same(gallerySource, resolvedFromGallery[0]);
            Assert.Equal(match.Asset.AssetId, resolvedFromGallery[1].Asset.AssetId);

            Assert.Empty(MainWindow.BuildSimilarComparisonGalleryPair(gallerySource, null));
            Assert.Empty(MainWindow.BuildSimilarComparisonGalleryPair(null, resolvedFromGallery[1]));

            // 3. Disallowed boundary opens zero manifests and returns empty.
            int manifestOpens = 0;
            IReadOnlyList<GalleryEntry> denied = await MainWindow.ResolveSimilarComparisonPairAsync(
                source.Entry,
                fixedSourceEntry: null,
                match.Entry,
                () => false,
                _ => throw new InvalidOperationException("Archive reader must not be opened."),
                (directory, ct) =>
                {
                    Interlocked.Increment(ref manifestOpens);
                    return MediaAssetReader.OpenAsync(directory, temp.Path, ct);
                },
                () => catalogStore.Read(),
                () => null,
                CancellationToken.None);
            Assert.Empty(denied);
            Assert.Equal(0, Volatile.Read(ref manifestOpens));
        });

    [Fact]
    public async Task HeaderDimensionReaderAppliesExifOrientationCachesResultAndRefusesWhenRevoked()
    {
        using TempDirectory temp = new();
        // ExifOrientationTests.Jpeg(6) is a 64x32 JPEG with EXIF 90-degree clockwise rotation -> 32x64 displayed.
        byte[] rotatedJpeg = ExifOrientationTests.Jpeg(6);
        DiskPhotoFixture rotated = await SeedDiskChanPhotoAsync(temp.Path, "chan-rot", "rotated.jpg", rotatedJpeg);
        ConcurrentDictionary<(string Sha256, long Length), PixelSize> cache = new();

        PixelSize? first = await MainWindow.ReadSimilarPhotoDimensionsCoreAsync(
            rotated.Entry,
            (directory, ct) => MediaAssetReader.OpenAsync(directory, temp.Path, ct),
            () => true,
            cache,
            CancellationToken.None);
        Assert.Equal(new PixelSize(32, 64), first);

        // Removing the file proves a warm cache hit neither reopens the manifest nor touches the file.
        File.Delete(rotated.FilePath);
        PixelSize? cached = await MainWindow.ReadSimilarPhotoDimensionsCoreAsync(
            rotated.Entry,
            (_, _) => throw new InvalidOperationException("Warm dimension cache must not reopen the manifest."),
            () => true,
            cache,
            CancellationToken.None);
        Assert.Equal(new PixelSize(32, 64), cached);

        // Even with a warm cache, a revoked or hidden entry must return null.
        PixelSize? deniedCached = await MainWindow.ReadSimilarPhotoDimensionsCoreAsync(
            rotated.Entry,
            (_, _) => throw new InvalidOperationException("Revoked lookup must not open the manifest."),
            () => false,
            cache,
            CancellationToken.None);
        Assert.Null(deniedCached);

        // Revocation right after manifest load returns null without caching even when the original file exists on disk.
        DiskPhotoFixture booru = await SeedDiskBooruPhotoAsync(temp.Path, "booru-dim", "610", "hidden.png", UniquePngBytes());
        ConcurrentDictionary<(string Sha256, long Length), PixelSize> booruCache = new();
        bool allowed = true;
        PixelSize? revokedAfterManifest = await MainWindow.ReadSimilarPhotoDimensionsCoreAsync(
            booru.Entry,
            async (directory, ct) =>
            {
                MediaAssetSnapshot snapshot = await MediaAssetReader.OpenAsync(directory, temp.Path, ct);
                Volatile.Write(ref allowed, false);
                return snapshot;
            },
            () => Volatile.Read(ref allowed),
            booruCache,
            CancellationToken.None);
        Assert.Null(revokedAfterManifest);
        Assert.Empty(booruCache);

        // Positive control: when still permitted, the same Booru original reads its 8x8 header and populates the cache.
        Volatile.Write(ref allowed, true);
        PixelSize? allowedBooru = await MainWindow.ReadSimilarPhotoDimensionsCoreAsync(
            booru.Entry,
            (directory, ct) => MediaAssetReader.OpenAsync(directory, temp.Path, ct),
            () => Volatile.Read(ref allowed),
            booruCache,
            CancellationToken.None);
        Assert.Equal(new PixelSize(8, 8), allowedBooru);
        Assert.Single(booruCache);

        // Static wiring checks: header-only SKCodec + ImageOrientation.DisplaySize, zero pixel decodes, no CancellationToken.None.
        SyntaxNode shell = CSharpSource.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop", "Shell", "MainWindow.PerceptualHash.cs")));
        MethodDeclarationSyntax readDimensions = shell.Method(nameof(MainWindow.ReadSimilarPhotoDimensionsCoreAsync));
        Assert.Single(readDimensions.Calls(nameof(SKCodec.Create), nameof(SKCodec)));
        Assert.Single(readDimensions.Calls(nameof(ImageOrientation.DisplaySize), nameof(ImageOrientation)));
        Assert.Empty(readDimensions.Calls(nameof(SKBitmap.Decode)));
        Assert.Empty(readDimensions.Calls(nameof(ImageOrientation.DecodeOriginal)));
        Assert.Empty(readDimensions.Calls(nameof(ImageOrientation.DecodeScaled)));
        Assert.Empty(readDimensions.Calls(nameof(ImageOrientation.DecodeToWidth)));
        Assert.DoesNotContain(readDimensions.DescendantNodes().OfType<MemberAccessExpressionSyntax>(),
            access => access.Expression is IdentifierNameSyntax { Identifier.ValueText: nameof(CancellationToken) }
                && access.Name.Identifier.ValueText == nameof(CancellationToken.None));

        foreach (string methodName in new[] { "ReadSimilarPhotoDimensionsAsync", "CompareSimilarMatchAsync", nameof(MainWindow.ResolveSimilarComparisonPairAsync) })
        {
            MethodDeclarationSyntax method = shell.Method(methodName);
            Assert.DoesNotContain(method.DescendantNodes().OfType<MemberAccessExpressionSyntax>(),
                access => access.Expression is IdentifierNameSyntax { Identifier.ValueText: nameof(CancellationToken) }
                    && access.Name.Identifier.ValueText == nameof(CancellationToken.None));
        }
    }

    [Fact]
    public void CompareActionLocalizationExistsAndDiffersFromEnglishInAllBundledPacks()
    {
        Texts.SetLanguage("en");
        Assert.Equal("Compare", Texts.T("phash.action.compare"));
        Texts.SetLanguage("de");
        Assert.Equal("Vergleichen", Texts.T("phash.action.compare"));

        foreach (string code in Texts.BundledPackCodes())
        {
            Texts.SetLanguage(code);
            string translated = Texts.T("phash.action.compare");
            Assert.False(string.IsNullOrWhiteSpace(translated), $"{code} missing phash.action.compare");
            Assert.NotEqual("phash.action.compare", translated);
            Assert.NotEqual("Compare", translated);
        }
        Assert.Empty(Texts.Warnings);
    }

    private static MediaLibraryEntry ChanPhoto(string assetId, string name, string thread, string postId) =>
        new(new ResourceId("chan", "g", thread), "Thread " + thread, 1,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            postId, 1, DateTimeOffset.UnixEpoch, 0, null,
            "fixture", assetId, new string('a', 64), 2048,
            assetId, "original", name, SavedMediaKind.Image,
            MediaLibraryPresence.Present, Unassigned: false, Historical: false);

    private static MediaLibraryEntry BooruPhoto(string assetId, string postId, string name)
    {
        BooruPostKey key = BooruPostKey.FromLegacy(BooruMediaIdentity.Source, postId);
        return new MediaLibraryEntry(BooruMediaIdentity.Thread(key), "Danbooru #" + postId, 1,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            null, null, null, null, null,
            "fixture", assetId, new string('b', 64), 4096,
            assetId, "original", name, SavedMediaKind.Image,
            MediaLibraryPresence.Present, Unassigned: true, Historical: false)
        {
            BooruPostId = postId
        };
    }

    private static GalleryEntry GalleryEntryFor(string fileName, string variant, bool previewOnly)
    {
        ResourceId thread = new("chan", "g", "1");
        MediaAssetReference asset = new("a1", "m1", variant, fileName, "/tmp/" + fileName, 1024,
            new string('c', 64), "https://example.invalid/" + fileName, fileName, IsCurrent: true)
        {
            PreviewOnly = previewOnly
        };
        MediaAssetSnapshot manifest = new("fixture", MediaManifestStatus.Available, 1, "generation", [asset]);
        return new GalleryEntry(new GalleryAssetKey(thread, "fixture", asset.AssetId), manifest, asset,
            Post: null, Attachment: null, Historical: false, Unassigned: false);
    }

    private static WriteableBitmap CreateBitmap() =>
        new(new PixelSize(8, 8), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    private static T ByName<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetLogicalDescendants().OfType<T>(), control => control.Name == name);

    private static void ClickSave(SettingsEditor editor)
    {
        Button save = Assert.Single(editor.GetLogicalDescendants().OfType<Button>(), button =>
            ControlAutomationPeer.CreatePeerForElement(button)?.GetAutomationId() == "SaveSettingsButton");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private sealed class CallbackDisposable(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }

    private sealed class PreviewStub : IDisposable
    {
        internal int Disposals;

        public void Dispose() => Interlocked.Increment(ref Disposals);
    }

    private sealed record DiskPhotoFixture(
        string Directory,
        string FilePath,
        MediaAssetSnapshot Manifest,
        MediaAssetReference Asset,
        MediaLibraryEntry Entry);

    private static byte[] UniquePngBytes()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR4nGMQMgnDihiGlgQALKknAeyzZJgAAAAASUVORK5CYII=");
        return [.. png, .. Guid.NewGuid().ToByteArray()];
    }

    private static async Task<DiskPhotoFixture> SeedDiskBooruPhotoAsync(
        string profileRoot, string relativeDir, string postId, string fileName, byte[] bytes)
    {
        string directory = Path.GetFullPath(Path.Combine(profileRoot, relativeDir));
        Directory.CreateDirectory(directory);
        string filePath = Path.Combine(directory, fileName);
        await File.WriteAllBytesAsync(filePath, bytes);
        BooruPostKey identity = BooruPostKey.FromLegacy(BooruMediaIdentity.Source, postId);
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        string md5 = Convert.ToBase64String(MD5.HashData(bytes));
        var item = new
        {
            MediaIdentifier = BooruMediaKey.Original(identity).StorageId,
            Variant = BooruOriginalDownloadPlan.Variant,
            SourceUrl = "https://offline.invalid/posts/" + postId,
            FileName = fileName,
            OriginalFileName = fileName,
            Length = bytes.Length,
            Sha256 = sha256,
            Md5 = md5
        };
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [fileName] = item } }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory, profileRoot, CancellationToken.None);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        MediaLibraryEntry entry = new(
            BooruMediaIdentity.Thread(identity),
            "Danbooru #" + postId,
            0,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            null, null, null, null, null,
            directory,
            asset.AssetId,
            sha256,
            bytes.Length,
            asset.MediaIdentifier,
            asset.Variant,
            fileName,
            SavedMediaKind.Image,
            MediaLibraryPresence.Present,
            Unassigned: true,
            Historical: false,
            LocalSlot: asset.RequestedFileName)
        {
            BooruPostId = postId
        };
        return new DiskPhotoFixture(directory, filePath, manifest, asset, entry);
    }

    private static async Task<DiskPhotoFixture> SeedDiskChanPhotoAsync(
        string profileRoot, string relativeDir, string fileName, byte[] bytes)
    {
        string directory = Path.GetFullPath(Path.Combine(profileRoot, relativeDir));
        Directory.CreateDirectory(directory);
        string filePath = Path.Combine(directory, fileName);
        await File.WriteAllBytesAsync(filePath, bytes);
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        string md5 = Convert.ToBase64String(MD5.HashData(bytes));
        var item = new
        {
            MediaIdentifier = "chan-img-1",
            Variant = "original",
            SourceUrl = "https://offline.invalid/chan/" + fileName,
            FileName = fileName,
            OriginalFileName = fileName,
            Length = bytes.Length,
            Sha256 = sha256,
            Md5 = md5
        };
        await File.WriteAllTextAsync(Path.Combine(directory, ".meowchan-manifest.json"),
            JsonSerializer.Serialize(new { Version = 1, Entries = new Dictionary<string, object> { [fileName] = item } }));
        MediaAssetSnapshot manifest = await MediaAssetReader.OpenAsync(directory, profileRoot, CancellationToken.None);
        MediaAssetReference asset = Assert.Single(manifest.GetPage());
        MediaLibraryEntry entry = new(
            new ResourceId("chan", "g", "202"),
            "Thread 202",
            1,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            "p202", 1, DateTimeOffset.UnixEpoch, 0, null,
            directory,
            asset.AssetId,
            sha256,
            bytes.Length,
            asset.MediaIdentifier,
            asset.Variant,
            fileName,
            SavedMediaKind.Image,
            MediaLibraryPresence.Present,
            Unassigned: false,
            Historical: false);
        return new DiskPhotoFixture(directory, filePath, manifest, asset, entry);
    }

    private static string RepositoryRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../.."));
}
