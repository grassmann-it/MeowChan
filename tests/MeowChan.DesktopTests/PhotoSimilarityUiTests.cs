using System.Globalization;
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
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Storage;
using MeowChan.Tests.Shared;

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
                OpenEntryAsync: _ => Task.CompletedTask,
                ShowInThreadAsync: _ => Task.CompletedTask,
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
                DecodeThumbnailAsync: (_, _) =>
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
                DecodeThumbnailAsync: async (entry, token) =>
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
                OpenEntryAsync: _ => Task.CompletedTask,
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
                DecodeThumbnailAsync: (_, _) =>
                {
                    Interlocked.Increment(ref decodeCalls);
                    return Task.FromResult<Bitmap?>(preview);
                },
                ReleaseThumbnail: _ => { },
                OpenEntryAsync: _ => { Interlocked.Increment(ref openCalls); return Task.CompletedTask; },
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
                DecodeThumbnailAsync: (_, _) =>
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
}
