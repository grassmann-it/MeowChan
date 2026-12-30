using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Desktop.WorkViews;
using MeowChan.Diagnostics;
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
    public void SelectedPreviewCoalescesChangesAndReleasesAStaleDecodeWithinTheSharedGate() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using WriteableBitmap stale = CreateBitmap();
            using WriteableBitmap latest = CreateBitmap();
            CancellationToken deadline = BooruComponentDispatcher.Cancellation;
            MediaLibraryEntry first = ChanPhoto("m1", "first.jpg", "42", "p10");
            MediaLibraryEntry second = ChanPhoto("m2", "second.jpg", "42", "p11");
            MediaLibraryEntry last = ChanPhoto("m3", "last.jpg", "42", "p12");
            TaskCompletionSource<CancellationToken> firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<Bitmap?> firstResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
            List<MediaLibraryEntry> stageDecodes = [];
            List<Bitmap> released = [];
            bool stagePhase = false;
            using SimilarPhotosWindow window = new(new SimilarPhotosServices(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1,
                    [new(first, 1, 1), new(second, 2, 1), new(last, 3, 1)], 3, 3)),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null, AllowsEntry: null, PreviewTreatment: null,
                DecodeThumbnailAsync: (entry, _, token) =>
                {
                    if (!stagePhase) return Task.FromResult<Bitmap?>(null);
                    stageDecodes.Add(entry);
                    if (entry == first)
                    {
                        firstStarted.TrySetResult(token);
                        return firstResult.Task;
                    }
                    return Task.FromResult<Bitmap?>(latest);
                },
                ReleaseThumbnail: released.Add, OpenEntryAsync: null, ShowInThreadAsync: null, OpenSettings: null,
                PreviewParallelism: 1));
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(deadline);
                window.UpdateLayout();
                await window.ActiveThumbnailTasks.WaitAsync(deadline);
                var list = ByName<ListBox>(window, "SimilarPhotosRows");
                var stage = ByName<ReaderMediaSidebar>(window, "SimilarPhotosStage");
                stagePhase = true;
                list.SelectedIndex = 0;
                Assert.True(firstStarted.Task.IsCompletedSuccessfully);
                CancellationToken firstToken = await firstStarted.Task.WaitAsync(deadline);

                list.SelectedIndex = 1;
                list.SelectedIndex = 2;
                await BooruTestSupport.WaitAsync(() => firstToken.IsCancellationRequested, "latest selection to supersede the first preview");
                Assert.Equal(0, window.ThumbnailGateAvailableForTests);
                Assert.Equal(first, Assert.Single(stageDecodes));

                firstResult.SetResult(stale);
                await BooruTestSupport.WaitAsync(() => ReferenceEquals(stage.Shown, latest) && released.Contains(stale),
                    "latest selected picture and stale bitmap release");
                Assert.Equal(new[] { first, last }, stageDecodes);
                Assert.Equal(stale, Assert.Single(released));
                await BooruTestSupport.WaitAsync(() => window.ThumbnailGateAvailableForTests == 1, "preview slot to return");

                window.RefreshContentBoundary();
                Assert.Null(stage.Shown);
                Assert.False(stage.IsEffectivelyVisible);
                Assert.Equal(new Bitmap[] { stale, latest }, released);
            }
            finally
            {
                firstResult.TrySetResult(null);
                window.Close();
            }
        });

    [Theory]
    [InlineData("de", true)]
    [InlineData("ru", false)]
    [InlineData("ko", true)]
    public void PreviewDocksBelow640AndEnterComparesTheSelectedRowAcrossThemesAndLanguages(string language, bool dark) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.SetLanguage(language);
            ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            Application.Current!.RequestedThemeVariant = theme;
            MediaLibraryEntry first = ChanPhoto("m1", "first.jpg", "42", "p10");
            MediaLibraryEntry second = ChanPhoto("m2", "second.jpg", "42", "p11");
            List<(MediaLibraryEntry Entry, long Generation)> compared = [];
            using SimilarPhotosWindow window = new(new SimilarPhotosServices(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 7,
                    [new(first, 1, 1), new(second, 2, 1)], 2, 2)),
                ReadContentGeneration: () => 7,
                SubscribeContentChanged: null, AllowsEntry: null, PreviewTreatment: null,
                DecodeThumbnailAsync: (_, _, _) => Task.FromResult<Bitmap?>(MediaPictureHoverTests.SolidPicture()),
                ReleaseThumbnail: thumbnail => thumbnail.Dispose(), OpenEntryAsync: null, ShowInThreadAsync: null, OpenSettings: null,
                CompareEntryAsync: (entry, generation, _) =>
                {
                    compared.Add((entry, generation));
                    return Task.CompletedTask;
                }));
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                window.UpdateLayout();
                var list = ByName<ListBox>(window, "SimilarPhotosRows");
                var stage = ByName<ReaderMediaSidebar>(window, "SimilarPhotosStage");
                var grip = ByName<GridSplitter>(window, "SimilarPhotosStageGrip");
                Assert.True(stage.IsEffectivelyVisible);
                Assert.Equal(theme, stage.ActualThemeVariant);
                Assert.Equal(Texts.T("phash.stage.title"), AutomationProperties.GetName(stage));
                Assert.Equal(Texts.T("phash.stage.compareHint"), AutomationProperties.GetHelpText(list));
                Assert.Equal(Texts.T("phash.stage.resize"), AutomationProperties.GetName(grip));

                list.SelectedIndex = 1;
                list.ScrollIntoView(1);
                window.UpdateLayout();
                var selected = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1));
                Assert.True(selected.Focus());

                BooruReviewTestPlatform.Resize(window, 639);
                Assert.True(stage.TranslatePoint(default, window)!.Value.Y > list.TranslatePoint(default, window)!.Value.Y);
                Assert.Same(selected, window.FocusManager?.GetFocusedElement());
                Assert.Equal(1, list.SelectedIndex);

                var enter = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
                selected.RaiseEvent(enter);
                Assert.True(enter.Handled);
                Assert.Equal((second, 7L), Assert.Single(compared));

                BooruReviewTestPlatform.Resize(window, 640);
                Assert.True(stage.TranslatePoint(default, window)!.Value.X > list.TranslatePoint(default, window)!.Value.X);
                Assert.Equal(1, list.SelectedIndex);
                await BooruTestSupport.WaitAsync(() => stage.Shown != null, "the selected similar photo preview");
                MediaPictureHoverTests.AssertPictureSurvivesHover(window, stage.Picture, SKColors.Cyan);
                await window.ActiveThumbnailTasks.WaitAsync(BooruComponentDispatcher.Cancellation);
                var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1));
                var thumbnail = Assert.Single(row.GetVisualDescendants().OfType<Image>(), image => image.Source is Bitmap);
                MediaPictureHoverTests.AssertPictureSurvivesHover(window, thumbnail, SKColors.Cyan);
            }
            finally { window.Close(); }
        });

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
            string readySkipped = SimilarPhotoFormatting.IndexStatusText(PhotoHashSearchStatus.Ready, 88, 120, 32);
            string indexingSkipped = SimilarPhotoFormatting.IndexStatusText(PhotoHashSearchStatus.Indexing, 45, 120, 12);
            Assert.Contains("120", readyStatus, StringComparison.Ordinal);
            Assert.Contains("45", indexingStatus, StringComparison.Ordinal);
            Assert.Contains("120", indexingStatus, StringComparison.Ordinal);
            Assert.NotEqual(readyStatus, indexingStatus);
            Assert.Contains("88", readySkipped, StringComparison.Ordinal);
            Assert.Contains("120", readySkipped, StringComparison.Ordinal);
            Assert.Contains("32", readySkipped, StringComparison.Ordinal);
            Assert.Contains("45", indexingSkipped, StringComparison.Ordinal);
            Assert.Contains("120", indexingSkipped, StringComparison.Ordinal);
            Assert.Contains("12", indexingSkipped, StringComparison.Ordinal);
            Assert.NotEqual(readyStatus, readySkipped);
            Assert.NotEqual(indexingStatus, indexingSkipped);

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
    public void RapidVisibleRequestsCoalesceAndHidingCancelsTheActiveSearch() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            CancellationToken deadline = BooruComponentDispatcher.Cancellation;
            TaskCompletionSource<CancellationToken> running = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            SimilarPhotosServices services = new(
                SearchAsync: async token =>
                {
                    if (++calls == 2)
                    {
                        running.TrySetResult(token);
                        await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    }
                    return new(PhotoHashSearchStatus.Ready, 1, [], 0, 0);
                },
                ReadContentGeneration: () => 1, SubscribeContentChanged: null, AllowsEntry: null, PreviewTreatment: null,
                DecodeThumbnailAsync: null, ReleaseThumbnail: null, OpenEntryAsync: null, ShowInThreadAsync: null, OpenSettings: null);

            using SimilarPhotosWindow window = new(services);
            await window.StartSearch();
            Assert.Equal(0, calls);
            try
            {
                window.Show();
                var first = window.StartSearch();
                var second = window.StartSearch();
                var latest = window.StartSearch();
                await Task.WhenAll(first, second, latest).WaitAsync(deadline);
                Assert.Equal(1, calls);

                var active = window.StartSearch();
                CancellationToken token = await running.Task.WaitAsync(deadline);
                window.Hide();
                await active.WaitAsync(deadline);
                Assert.True(token.IsCancellationRequested);
                await window.StartSearch();
                Assert.Equal(2, calls);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void PresentationDenialWithdrawsCountsEvenBeforeTheGenerationEvent() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaLibraryEntry denied = BooruPhoto("b9", "900", "private.jpg");
            MediaLibraryEntry allowed = ChanPhoto("c1", "allowed.jpg", "9", "p1");
            using SimilarPhotosWindow window = new(new SimilarPhotosServices(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Indexing, 1,
                    [new(denied, 0, 2), new(allowed, 1, 1)], 42, 100)),
                ReadContentGeneration: () => 1, SubscribeContentChanged: null, AllowsEntry: null, PreviewTreatment: null,
                DecodeThumbnailAsync: null, ReleaseThumbnail: null, OpenEntryAsync: null, ShowInThreadAsync: null, OpenSettings: null,
                CreatePresentationPolicy: () => new(entry => entry == denied ? null : BooruPreviewTreatment.Show)));
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Assert.Equal(SimilarPhotosViewState.Withdrawn, window.ViewState);
                Assert.Equal(0, window.DisplayedRowCount);
                Assert.False(ByName<ProgressBar>(window, "SimilarPhotosIndexProgress").IsVisible);
            }
            finally { window.Close(); }
        });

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
                TextBlock summary = ByName<TextBlock>(window, "SimilarPhotosSummary");
                ProgressBar progress = ByName<ProgressBar>(window, "SimilarPhotosIndexProgress");
                TextBlock emptyMessage = ByName<TextBlock>(window, "SimilarPhotosEmptyMessage");

                Assert.Equal(SimilarPhotosViewState.Indexing, window.ViewState);
                Assert.Equal(0, window.DisplayedRowCount);
                Assert.False(summary.IsVisible);
                Assert.Equal(string.Empty, summary.Text);
                Assert.True(progress.IsVisible);
                Assert.Equal(12d, progress.Value);
                Assert.Equal(100d, progress.Maximum);
                Assert.Equal(Texts.T("phash.status.indexing", 12, 100), indexStatus.Text);
                Assert.Equal(Texts.T("phash.results.indexingEmpty"), emptyMessage.Text);

                phase = 1;
                await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Equal(SimilarPhotosViewState.Indexing, window.ViewState);
                Assert.Equal(2, window.DisplayedRowCount);
                Assert.True(summary.IsVisible);
                Assert.Equal(SimilarPhotoFormatting.ResultSummaryText(PhotoHashSearchStatus.Indexing, 2), summary.Text);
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
                Assert.False(summary.IsVisible);
                Assert.Equal(string.Empty, summary.Text);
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

    [Fact]
    public void SkippedPhotosAppearInIndexStatusAndProgressAcrossStates() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.SetLanguage("en");
            int phase = 0;
            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(phase == 0
                    ? new PhotoHashSearchResult(PhotoHashSearchStatus.Indexing, 1, [], IndexedCount: 500, EligibleCount: 993, SkippedCount: 12)
                    : new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1, [], IndexedCount: 961, EligibleCount: 993, SkippedCount: 32)),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: null,
                PreviewTreatment: null,
                DecodeThumbnailAsync: null,
                ReleaseThumbnail: null,
                OpenEntryAsync: (_, _, _) => Task.CompletedTask,
                ShowInThreadAsync: (_, _, _) => Task.CompletedTask,
                OpenSettings: () => { },
                SourceName: "Henry.jpg");

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                TextBlock indexStatus = ByName<TextBlock>(window, "SimilarPhotosIndexStatus");
                ProgressBar progress = ByName<ProgressBar>(window, "SimilarPhotosIndexProgress");
                Assert.Equal(SimilarPhotosViewState.Indexing, window.ViewState);
                Assert.Equal(Texts.T("phash.status.indexingWithSkipped", 500, 993, 12), indexStatus.Text);
                Assert.True(progress.IsVisible);
                Assert.Equal(512d, progress.Value);
                Assert.Equal(993d, progress.Maximum);

                phase = 1;
                await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(SimilarPhotosViewState.Ready, window.ViewState);
                Assert.Equal(Texts.T("phash.status.readyWithSkipped", 961, 993, 32), indexStatus.Text);
                Assert.False(progress.IsVisible);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void VideoPosterResultShowsCoverageAndNeverRequestsANewThumbnail() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaLibraryEntry video = ChanPhoto("a1", "clip.webm", "42", "p10") with { Kind = SavedMediaKind.Video };
            bool missing = false;
            int decodes = 0;
            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(missing
                    ? new PhotoHashSearchResult(PhotoHashSearchStatus.NoPoster, 1, [], 0, 0, new(0, 0, 4))
                    : new PhotoHashSearchResult(PhotoHashSearchStatus.Indexing, 1, [new(video, 0, 1)], 2, 2, new(1, 2, 3))),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null, AllowsEntry: null, PreviewTreatment: null,
                DecodeThumbnailAsync: (_, _, _) => { Interlocked.Increment(ref decodes); return Task.FromResult<Bitmap?>(null); },
                ReleaseThumbnail: null, OpenEntryAsync: null, ShowInThreadAsync: null, OpenSettings: null,
                SourceName: "source.webm", SourceIsVideo: true);
            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                window.RefreshPreviewPresentation();
                Dispatcher.UIThread.RunJobs();
                TextBlock status = ByName<TextBlock>(window, "SimilarPhotosIndexStatus");
                Assert.Contains(Texts.T("phash.status.videoCoverage", 1, 2, 3), status.Text!, StringComparison.Ordinal);
                var file = ByName<TextBlock>(window, "SimilarPhotoFile");
                Assert.Contains(Texts.T("phash.match.videoPoster"), file.Text!, StringComparison.Ordinal);
                Assert.Contains(Texts.T("phash.match.videoPoster"), window.Title!, StringComparison.Ordinal);
                Assert.Equal(0, Volatile.Read(ref decodes));

                missing = true;
                await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                Assert.Equal(0, window.DisplayedRowCount);
                Assert.StartsWith(Texts.T("phash.status.noPoster"), status.Text!, StringComparison.Ordinal);
                Assert.Contains(Texts.T("phash.status.videoCoverage", 0, 0, 4), status.Text!, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void RejectedPosterMatchWithdrawsRowsAndCoverageBeforeContentChangedArrives() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaLibraryEntry photo = ChanPhoto("a1", "visible.png", "42", "p10");
            MediaLibraryEntry video = BooruPhoto("b9", "900", "blocked.webm") with { Kind = SavedMediaKind.Video };
            PhotoHashSearchResult result = new(PhotoHashSearchStatus.Indexing, 1,
                [new(photo, 0, 1), new(video, 0, 1)], 2, 4, new(1, 2, 3));
            TaskCompletionSource<PhotoHashSearchResult> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource refreshStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            bool allowVideo = true;
            bool refresh = false;
            int decodeCalls = 0;
            SimilarPhotosServices services = new(
                SearchAsync: _ =>
                {
                    if (!refresh) return Task.FromResult(result);
                    refreshStarted.TrySetResult();
                    return pending.Task;
                },
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: entry => entry.BooruPostId == null || Volatile.Read(ref allowVideo),
                PreviewTreatment: null,
                DecodeThumbnailAsync: (_, _, _) => { Interlocked.Increment(ref decodeCalls); return Task.FromResult<Bitmap?>(null); },
                ReleaseThumbnail: null, OpenEntryAsync: null, ShowInThreadAsync: null, OpenSettings: null,
                SourceName: "source.png");
            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                window.UpdateLayout();
                await window.ActiveThumbnailTasks.WaitAsync(BooruComponentDispatcher.Cancellation);
                ProgressBar progress = ByName<ProgressBar>(window, "SimilarPhotosIndexProgress");
                TextBlock status = ByName<TextBlock>(window, "SimilarPhotosIndexStatus");
                Assert.Equal(2, window.DisplayedRowCount);
                Assert.True(progress.IsVisible);
                Assert.Equal(3d, progress.Value);
                Assert.Contains(Texts.T("phash.status.videoCoverage", 1, 2, 3), status.Text!, StringComparison.Ordinal);
                Assert.Equal(1, Volatile.Read(ref decodeCalls));

                refresh = true;
                Task search = window.StartSearch();
                await refreshStarted.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                // Revoke authorization while the search response is in flight, before publication, without ContentChanged.
                Volatile.Write(ref allowVideo, false);
                pending.SetResult(result);
                await search.WaitAsync(BooruComponentDispatcher.Cancellation);
                window.UpdateLayout();
                await window.ActiveThumbnailTasks.WaitAsync(BooruComponentDispatcher.Cancellation);

                Assert.Equal(SimilarPhotosViewState.Withdrawn, window.ViewState);
                Assert.Null(window.ActiveContentGeneration);
                Assert.Equal(0, window.DisplayedRowCount);
                Assert.Equal(0, window.DecodedPreviewCount);
                Assert.Equal(Texts.T("phash.status.withdrawn"), status.Text);
                Assert.Empty(ByName<TextBlock>(window, "SimilarPhotosSummary").Text!);
                Assert.False(progress.IsVisible);
                Assert.Equal(0d, progress.Value);
                Assert.Equal(1d, progress.Maximum);
                Assert.Equal(1, Volatile.Read(ref decodeCalls));
            }
            finally
            {
                pending.TrySetCanceled();
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyStateAvoidsDuplicateTextAndCentersVerticallyInBodyAcrossThemesAndLanguages(bool dark) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            Application.Current!.RequestedThemeVariant = theme;

            PhotoHashSearchStatus status = PhotoHashSearchStatus.Ready;
            MediaLibraryEntry match = ChanPhoto("m1", "match.jpg", "42", "p10");
            IReadOnlyList<PhotoHashMatch> matches = [];

            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(status, 1, matches, IndexedCount: 5, EligibleCount: 5)),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: null,
                PreviewTreatment: null,
                DecodeThumbnailAsync: null,
                ReleaseThumbnail: null,
                OpenEntryAsync: null,
                ShowInThreadAsync: null,
                OpenSettings: () => { },
                SourceName: "query.png");

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Equal(theme, window.ActualThemeVariant);

                ScrollViewer bodyScroll = ByName<ScrollViewer>(window, DialogFrame.BodyName);
                Grid body = ByName<Grid>(window, "SimilarPhotosBody");
                ListBox rows = ByName<ListBox>(window, "SimilarPhotosRows");
                StackPanel emptyPanel = ByName<StackPanel>(window, "SimilarPhotosEmptyPanel");
                TextBlock indexStatus = ByName<TextBlock>(window, "SimilarPhotosIndexStatus");
                TextBlock summary = ByName<TextBlock>(window, "SimilarPhotosSummary");
                TextBlock emptyMessage = ByName<TextBlock>(window, "SimilarPhotosEmptyMessage");

                void AssertCenteredWithoutDuplicates()
                {
                    window.UpdateLayout();
                    Assert.True(emptyPanel.IsVisible);
                    Assert.False(rows.IsVisible);
                    Assert.False(summary.IsVisible);
                    Assert.Equal(string.Empty, summary.Text);
                    if (indexStatus.IsVisible)
                        Assert.NotEqual(indexStatus.Text, emptyMessage.Text);

                    Assert.True(bodyScroll.Bounds.Height > 200);
                    Assert.True(body.Bounds.Height > 200);
                    Assert.True(emptyPanel.Bounds.Width > 0 && emptyPanel.Bounds.Height > 0);
                    Point bodyOrigin = body.TranslatePoint(default, window)!.Value;
                    Point emptyOrigin = emptyPanel.TranslatePoint(default, window)!.Value;
                    double bodyCenterX = bodyOrigin.X + body.Bounds.Width / 2;
                    double emptyCenterX = emptyOrigin.X + emptyPanel.Bounds.Width / 2;
                    double bodyCenterY = bodyOrigin.Y + body.Bounds.Height / 2;
                    double emptyCenterY = emptyOrigin.Y + emptyPanel.Bounds.Height / 2;
                    Assert.InRange(Math.Abs(emptyCenterX - bodyCenterX), 0, 2);
                    Assert.InRange(Math.Abs(emptyCenterY - bodyCenterY), 0, 2);
                }

                // Ready + empty across every language pack
                foreach (LanguageInfo language in Texts.Languages)
                {
                    Texts.SetLanguage(language.Code);
                    await BooruTestSupport.WaitAsync(
                        () => emptyMessage.Text == Texts.T("phash.results.empty"),
                        $"empty message localization for {language.Code}");
                    AssertCenteredWithoutDuplicates();
                }

                Texts.SetLanguage("en");
                await BooruTestSupport.WaitAsync(
                    () => emptyMessage.Text == Texts.T("phash.results.empty"),
                    "English empty message restoration");

                // Indexing + empty, Disabled, SourceUnavailable, IndexUnavailable, Withdrawn
                foreach (PhotoHashSearchStatus emptyStatus in new[]
                {
                    PhotoHashSearchStatus.Indexing,
                    PhotoHashSearchStatus.Disabled,
                    PhotoHashSearchStatus.SourceUnavailable,
                    PhotoHashSearchStatus.IndexUnavailable
                })
                {
                    status = emptyStatus;
                    await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                    Dispatcher.UIThread.RunJobs();
                    AssertCenteredWithoutDuplicates();
                }

                window.RefreshContentBoundary();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(SimilarPhotosViewState.Withdrawn, window.ViewState);
                AssertCenteredWithoutDuplicates();

                // Matches restore the list view and summary while hiding the empty state
                status = PhotoHashSearchStatus.Ready;
                matches = [new PhotoHashMatch(match, Distance: 2, OccurrenceCount: 1)];
                await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.False(emptyPanel.IsVisible);
                Assert.True(rows.IsVisible);
                Assert.True(summary.IsVisible);
                Assert.Equal(SimilarPhotoFormatting.ResultSummaryText(PhotoHashSearchStatus.Ready, 1), summary.Text);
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
    [InlineData(nameof(PhotoHashSearchStatus.NoPoster), nameof(SimilarPhotosViewState.NoPoster))]
    [InlineData(nameof(PhotoHashSearchStatus.VideoPostersDisabled), nameof(SimilarPhotosViewState.VideoPostersDisabled))]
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
            bool closed = false;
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
                OpenSettings: () =>
                {
                    Assert.True(closed);
                    settingsOpened++;
                },
                SourceName: "target.jpg");

            using SimilarPhotosWindow window = new(services);
            window.Closed += (_, _) => closed = true;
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
                Assert.Equal(status is PhotoHashSearchStatus.Disabled or PhotoHashSearchStatus.VideoPostersDisabled, openSettings.IsVisible);
                if (status is PhotoHashSearchStatus.Disabled or PhotoHashSearchStatus.VideoPostersDisabled)
                {
                    Assert.False(ByName<TextBlock>(window, "SimilarPhotosIndexStatus").IsVisible);
                    Assert.False(ByName<Button>(window, "SimilarPhotosRefresh").IsEnabled);
                    Assert.Single(window.GetLogicalDescendants().OfType<Button>(), button =>
                        AutomationProperties.GetName(button) == Texts.T("phash.action.openSettings"));
                    openSettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(1, settingsOpened);
                    Assert.False(window.IsVisible);
                }
                if (status == PhotoHashSearchStatus.SourceUnavailable)
                {
                    string neutral = Texts.T("phash.window.titleUnnamed");
                    ListBox rowsPanel = ByName<ListBox>(window, "SimilarPhotosRows");
                    Assert.Equal(neutral, window.Title);
                    Assert.Equal(neutral, AutomationProperties.GetName(window));
                    Assert.Equal(neutral, AutomationProperties.GetName(rowsPanel));
                    Assert.DoesNotContain("target.jpg", window.Title ?? string.Empty, StringComparison.Ordinal);
                }
            }
            finally
            {
                if (!closed) window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void LargeResultProjectsOffDispatcherAndDecodesOnlyRealizedRows() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using WriteableBitmap preview = CreateBitmap();
            var matches = Enumerable.Range(1, 500).Select(i =>
                new PhotoHashMatch(BooruPhoto("b" + i, i.ToString(CultureInfo.InvariantCulture), "match.jpg"), 1, 1)).ToArray();
            HashSet<string> decoded = [];
            int policySnapshots = 0, checkedOnDispatcher = 0, released = 0;
            using SimilarPhotosWindow window = new(new SimilarPhotosServices(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1, matches, 500, 500)),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: _ =>
                {
                    if (Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref checkedOnDispatcher);
                    return true;
                },
                PreviewTreatment: null,
                DecodeThumbnailAsync: (entry, _, _) =>
                {
                    decoded.Add(entry.AssetId!);
                    return Task.FromResult<Bitmap?>(preview);
                },
                ReleaseThumbnail: _ => released++,
                OpenEntryAsync: null,
                ShowInThreadAsync: null,
                OpenSettings: null,
                CreatePresentationPolicy: () =>
                {
                    Interlocked.Increment(ref policySnapshots);
                    return new(_ =>
                    {
                        if (Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref checkedOnDispatcher);
                        return BooruPreviewTreatment.Show;
                    });
                }));
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                await BooruTestSupport.WaitAsync(() => decoded.Contains("b1"), "first visible thumbnail");
                var list = ByName<ListBox>(window, "SimilarPhotosRows");
                Assert.IsType<VirtualizingStackPanel>(list.ItemsPanelRoot);
                Assert.Equal(500, window.DisplayedRowCount);
                Assert.InRange(decoded.Count, 1, 49);
                Assert.DoesNotContain("b500", decoded);
                Assert.Equal(1, Volatile.Read(ref policySnapshots));
                Assert.Equal(0, Volatile.Read(ref checkedOnDispatcher));

                list.ScrollIntoView(499);
                await BooruTestSupport.WaitAsync(() => decoded.Contains("b500") && released > 0, "recycled previews to be released");
                Assert.InRange(window.DecodedPreviewCount, 1, 49);
            }
            finally { window.Close(); }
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
                AssertWithdrawn(window);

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
            TaskCompletionSource searchStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            MediaLibraryEntry booru = BooruPhoto("b9", "900", "stale.jpg");

            SimilarPhotosServices services = new(
                SearchAsync: _ =>
                {
                    searchStarted.TrySetResult();
                    return pending?.Task ?? Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, Volatile.Read(ref generation),
                        [new PhotoHashMatch(booru, 1, 1)], 10, 10));
                },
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
                await searchStarted.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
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
                window.UpdateLayout();
                Assert.Equal(1, window.DisplayedRowCount);

                Interlocked.Increment(ref generation);
                Button open = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "SimilarPhotoOpen");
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
    public void ExternalBooruProfileReplacementStopsAThumbnailAfterItsManifestWasRead() =>
        WithShellBooruPhoto(async (host, shell, photo, replaceProfile) =>
        {
            using var diagnostics = PerformanceDiagnostics.BeginRun("phash-profile-revocation", "", "", countEveryEvent: true);
            TaskCompletionSource manifestRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            shell.AfterSimilarPhotoManifestForTests = async (_, token) =>
            {
                manifestRead.TrySetResult();
                await release.Task.WaitAsync(token);
            };
            using SimilarPhotosWindow window = OpenShellSimilarPhotos(host, shell, photo);
            try
            {
                await manifestRead.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                Assert.Equal(1, window.DisplayedRowCount);
                Assert.Equal(0, window.DecodedPreviewCount);
                Task thumbnail = window.ActiveThumbnailTasks;
                replaceProfile(false);
                release.TrySetResult();
                await thumbnail.WaitAsync(BooruComponentDispatcher.Cancellation);
                await BooruTestSupport.WaitAsync(() => window.ViewState == SimilarPhotosViewState.Withdrawn, "external profile revocation");
                AssertWithdrawn(window);
                Assert.DoesNotContain(diagnostics.Snapshot().Events,
                    item => item.Phase == "media.original.verify" && item.Asset == photo.Asset.AssetId);
                Assert.Null(MediaTileThumbnails.Cache.TryAcquire(MediaLibraryGrouping.ByteKey(photo.Entry)!));
                string diskCache = ImageTileDiskCache.DirectoryFor(photo.Manifest);
                Assert.True(!Directory.Exists(diskCache) || Directory.GetFiles(diskCache).Length == 0);
            }
            finally
            {
                release.TrySetResult();
                window.Close();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExternalBooruProfileReplacementBeforePublicationNeverShowsDecodedPixels(bool unreadable) =>
        WithShellBooruPhoto(async (host, shell, photo, replaceProfile) =>
        {
            using SimilarPhotosWindow window = OpenShellSimilarPhotos(host, shell, photo);
            Image? preview = null;
            bool published = false;
            int reachedPublication = 0;
            window.BeforeThumbnailPublicationForTests = entry =>
            {
                Assert.Equal(photo.Entry, entry);
                reachedPublication++;
                Image image = ShellPhotoPreview(window);
                preview = image;
                image.PropertyChanged += (_, change) =>
                {
                    if (change.Property == Image.SourceProperty && image.Source != null) published = true;
                };
                replaceProfile(unreadable);
            };
            try
            {
                await BooruTestSupport.WaitAsync(() => reachedPublication != 0, "decoded production thumbnail");
                await BooruTestSupport.WaitAsync(() => window.ViewState == SimilarPhotosViewState.Withdrawn, "external profile revocation");
                Assert.Equal(1, reachedPublication);
                Assert.False(published);
                Assert.Null(preview!.Source);
                AssertWithdrawn(window);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ExternalBooruProfileReplacementWithdrawsAnAlreadyVisibleProductionThumbnail() =>
        WithShellBooruPhoto(async (host, shell, photo, replaceProfile) =>
        {
            using SimilarPhotosWindow window = OpenShellSimilarPhotos(host, shell, photo);
            try
            {
                await BooruTestSupport.WaitAsync(() => window.DecodedPreviewCount == 1, "visible production thumbnail");
                Image preview = ShellPhotoPreview(window);
                Assert.NotNull(preview.Source);
                replaceProfile(false);
                await BooruTestSupport.WaitAsync(() => window.ViewState == SimilarPhotosViewState.Withdrawn, "external profile revocation");
                Assert.Null(preview.Source);
                AssertWithdrawn(window);
            }
            finally { window.Close(); }
        });

    private static Image ShellPhotoPreview(SimilarPhotosWindow window) =>
        Assert.Single(Assert.Single(ByName<ListBox>(window, "SimilarPhotosRows").GetVisualDescendants().OfType<BooruPreviewPresentation>())
            .GetVisualDescendants().OfType<Image>());

    [Fact]
    public void LocalPrivacyBlursSimilarPhotoRowsAndStageAndPreventsClearComparison() =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, shell) =>
        {
            MediaPage media = await ImportAndShowPhotoAsync(host, shell);
            MediaLibraryEntry match = Assert.IsType<MediaLibraryTileRow>(media.Grid.SelectedItem).Entry;
            MediaLibraryEntry source = ChanPhoto("source", "source.jpg", "1", "1");
            using SimilarPhotosWindow window = OpenShellSimilarPhotos(shell, source, _ => Task.FromResult(new PhotoHashSearchResult(
                PhotoHashSearchStatus.Ready, host.PhotoHashContentGeneration, [new PhotoHashMatch(match, 1, 1)], 1, 1)));
            try
            {
                await BooruTestSupport.WaitAsync(() => window.DisplayedRowCount == 1, "similar photo result displayed");
                ByName<ListBox>(window, "SimilarPhotosRows").SelectedIndex = 0;
                var stage = ByName<Control>(window, "SimilarPhotosStage");
                BooruPreviewPresentation stagePreview = Assert.Single(stage.GetVisualDescendants().OfType<BooruPreviewPresentation>());
                await BooruTestSupport.WaitAsync(() => window.DecodedPreviewCount == 1 && stagePreview.Treatment == BooruPreviewTreatment.Blur,
                    "local privacy applied to the row and selected stage");
                Assert.Equal(BooruPreviewTreatment.Blur, window.RowPreviewTreatmentForTests(0));
                Assert.False(stagePreview.IsPictureExposed);
                Assert.NotNull(ShellPhotoPreview(window).Source);

                ByName<Button>(window, "SimilarPhotoCompare").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await BooruTestSupport.WaitAsync(() => ByName<TextBlock>(window, "SimilarPhotosActionStatus").Text
                    == Texts.T("booru.previewPrivacy.hidden"), "clear comparison withheld while privacy is active");
                Assert.Empty(window.OwnedWindows.OfType<MediaComparisonDialog>());

                shell.LocalMediaPreviewPrivacy.ToggleSession(LocalPreviewArea.Media);
                await BooruTestSupport.WaitAsync(() => window.DecodedPreviewCount == 1 && stagePreview.Treatment == BooruPreviewTreatment.Show
                    && window.RowPreviewTreatmentForTests(0) == BooruPreviewTreatment.Show, "live privacy change refreshes both surfaces");
            }
            finally { window.Close(); }
        }, configure: config =>
        {
            config.LocalMediaPreviewPrivacyEnabled = true;
            config.LocalMediaPreviewPrivacyMedia = true;
        });

    private static void WithShellBooruPhoto(
        Func<DesktopSessionHost, MainWindow, DiskPhotoFixture, Action<bool>, Task> test) =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, shell) =>
        {
            var store = new BooruContentProfileStore(host.ProfileLeaseForTests);
            BooruContentProfileSnapshot profile;
            using (var writer = host.ProfileLeaseForTests.Admission.EnterOrdinaryWriter())
                profile = store.SaveAdmitted(new(BooruPostClaimRating.Explicit, string.Empty, []), store.Load().Revision, writer);
            host.LocalMediaContent.Publish(profile);

            var photo = await SeedDiskBooruPhotoAsync(host.ProfileDirectory, "downloads/401", "401", "private.png", UniquePngBytes());
            BooruCatalogStore catalog = Assert.IsType<BooruCatalogStore>(host.LocalMediaCatalog);
            catalog.UpsertPost(new("danbooru", "401", BooruPostClaimPresence.Rating, Rating: BooruPostClaimRating.Explicit,
                RawRating: "e"), DateTimeOffset.UtcNow);
            catalog.LinkLocalAsset("danbooru", "401", photo.Asset.AssetId, photo.FilePath);

            await test(host, shell, photo, unreadable =>
            {
                // Simulate an external editor: replace the actual file without calling Publish or changing its declared revision.
                string path = Path.Combine(host.ProfileDirectory, BooruContentProfileStore.FileName);
                string replacement = path + ".replacement";
                File.WriteAllText(replacement, unreadable ? "{" : JsonSerializer.Serialize(new
                {
                    schemaVersion = 1,
                    revision = profile.Revision,
                    settings = new { maximumRating = "general", globalBlacklist = "", sourceBlacklists = Array.Empty<object>() }
                }));
                // Windows refuses the replacement while the app is reading the file; an editor tries again.
                DateTime end = DateTime.UtcNow.AddSeconds(10);
                while (true)
                {
                    try { File.Move(replacement, path, overwrite: true); break; }
                    catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException
                        && DateTime.UtcNow < end) { Thread.Sleep(10); }
                }
            });
        });

    private static SimilarPhotosWindow OpenShellSimilarPhotos(DesktopSessionHost host, MainWindow shell, DiskPhotoFixture photo)
    {
        Task<PhotoHashSearchResult> Search(CancellationToken _) => Task.FromResult(new PhotoHashSearchResult(
            PhotoHashSearchStatus.Ready, host.PhotoHashContentGeneration, [new PhotoHashMatch(photo.Entry, 0, 1)], 1, 1));

        return OpenShellSimilarPhotos(shell, photo.Entry, Search);
    }

    private static SimilarPhotosWindow OpenShellSimilarPhotos(MainWindow shell, MediaLibraryEntry source,
        Func<CancellationToken, Task<PhotoHashSearchResult>> search, bool sourceIsVideo = false)
    {
        MethodInfo open = typeof(MainWindow).GetMethod("OpenSimilarPhotosWindow", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Type sourceType = open.GetParameters()[3].ParameterType;
        object comparisonSource = Activator.CreateInstance(sourceType, source, null, (Func<bool>)(() => true))!;
        open.Invoke(shell, [source.Name, sourceIsVideo, search, comparisonSource, null]);
        return Assert.IsType<SimilarPhotosWindow>(shell.SimilarPhotosWindowForTests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpenSettingsFromMediaOrGalleryClosesTheWindowAndRevealsThePhotoIndex(bool gallery) =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, shell) =>
        {
            MediaPage media = await ImportAndShowPhotoAsync(host, shell);
            SimilarPhotosWindow window;
            ContentControl galleryHost = shell.FindControl<ContentControl>("GalleryHost")!;
            if (gallery)
            {
                await media.OpenSelectedAsync();
                var viewer = Assert.IsType<GalleryViewer>(galleryHost.Content);
                viewer.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent, Source = viewer });
                window = InvokeFindSimilar(shell, Assert.IsType<ContextMenu>(viewer.MediaMenu));
            }
            else
            {
                Control tile = Assert.IsAssignableFrom<Control>(media.Grid.ContainerFromIndex(media.Grid.SelectedIndex));
                ContextGestures.RightClick(tile);
                window = InvokeFindSimilar(shell, Assert.IsType<ContextMenu>(media.MediaMenu));
            }

            await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.Equal(SimilarPhotosViewState.Disabled, window.ViewState);
            if (gallery) Assert.True(galleryHost.IsVisible);
            ByName<Button>(window, "SimilarPhotosOpenSettings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.False(window.IsVisible);
            Assert.Null(shell.SimilarPhotosWindowForTests);
            Assert.False(galleryHost.IsVisible);
            Assert.True(shell.SettingsPageVisible);
            Assert.IsType<StartupPagePlaceholder>(shell.FindControl<ContentControl>("SettingsPageHost")!.Content);
            await AssertPhotoIndexSettingRevealedAsync(shell, SettingsFieldId.PhotoHashEnabled);
        });

    [Fact]
    public void OpenSettingsFromVideoPostersDisabledRevealsTheVideoPosterOption() =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, shell) =>
        {
            MediaLibraryEntry video = ChanPhoto("source", "clip.webm", "1", "1") with { Kind = SavedMediaKind.Video };
            SimilarPhotosWindow window = OpenShellSimilarPhotos(shell, video, _ => Task.FromResult(
                new PhotoHashSearchResult(PhotoHashSearchStatus.VideoPostersDisabled, host.PhotoHashContentGeneration, [], 0, 0)),
                sourceIsVideo: true);
            await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.Equal(SimilarPhotosViewState.VideoPostersDisabled, window.ViewState);
            ByName<Button>(window, "SimilarPhotosOpenSettings").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.False(window.IsVisible);
            Assert.True(shell.SettingsPageVisible);
            Assert.IsType<StartupPagePlaceholder>(shell.FindControl<ContentControl>("SettingsPageHost")!.Content);
            await AssertPhotoIndexSettingRevealedAsync(shell, SettingsFieldId.PhotoHashVideoPostersEnabled);
        }, configure: config => config.PhotoHashEnabled = true);

    [Fact]
    public void NavigatingAwayBeforeDeferredSettingsDeepLinkCancelsEditorMountAndReveal() =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (_, shell) =>
        {
            ContentControl settingsHost = shell.FindControl<ContentControl>("SettingsPageHost")!;
            MethodInfo showAt = typeof(MainWindow).GetMethod("ShowSettingsAt", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo editorField = typeof(MainWindow).GetField("_settingsEditor", BindingFlags.Instance | BindingFlags.NonPublic)!;

            showAt.Invoke(shell, [SettingsFieldId.PhotoHashEnabled]);
            Assert.True(shell.SettingsPageVisible);
            Assert.IsType<StartupPagePlaceholder>(settingsHost.Content);
            Assert.Null(editorField.GetValue(shell));

            shell.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.CommitRender(shell);
            ContextGestures.Settle(shell);
            await Task.Delay(25);
            ContextGestures.Settle(shell);

            Assert.Equal(MainWindow.WorkspacePage.Downloads, shell.SelectedPage);
            Assert.Null(settingsHost.Content);
            Assert.Null(editorField.GetValue(shell));
        });

    [Fact]
    public void LatestSettingsDeepLinkWinsWhilePlaceholderIsStillLoading() =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (_, shell) =>
        {
            ContentControl settingsHost = shell.FindControl<ContentControl>("SettingsPageHost")!;
            MethodInfo showAt = typeof(MainWindow).GetMethod("ShowSettingsAt", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo showTab = typeof(MainWindow).GetMethod("ShowTabSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;
            string gelbooruKey = BooruTabTitles.SourceKey("gelbooru", BooruPostKey.DefaultInstance);

            showAt.Invoke(shell, [SettingsFieldId.PhotoHashEnabled]);
            StartupPagePlaceholder placeholder = Assert.IsType<StartupPagePlaceholder>(settingsHost.Content);

            showTab.Invoke(shell, [SettingsFieldId.BooruTabSourcePrefix, gelbooruKey]);
            Assert.Same(placeholder, settingsHost.Content);

            ContextGestures.CommitRender(shell);
            SettingsEditor? editor = null;
            Control? target = null;
            await BooruTestSupport.WaitAsync(() =>
            {
                if (settingsHost.Content is not SettingsEditor ready)
                {
                    ContextGestures.CommitRender(shell);
                    return false;
                }
                editor = ready;
                shell.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                target = ready.GetLogicalDescendants().OfType<Control>()
                    .SingleOrDefault(control => control.Name == SettingsFieldId.InputName(SettingsFieldId.BooruTabSourcePrefix));
                return target is { IsEffectivelyVisible: true, IsKeyboardFocusWithin: true }
                    && ready.BooruTabSourceSelection.SourceId == "gelbooru"
                    && target.GetSelfAndLogicalAncestors().OfType<Control>()
                        .Any(control => control.Classes.Contains("settings-search-hit"));
            }, "the superseding Booru tab source prefix setting");

            Assert.NotNull(editor);
            // Selecting the Booru category can leave the superseded field unmounted.
            string supersededInput = SettingsFieldId.InputName(SettingsFieldId.PhotoHashEnabled);
            Assert.DoesNotContain(editor!.GetLogicalDescendants().OfType<Control>(),
                control => control.Name == supersededInput && control.IsEffectivelyVisible);
        });

    [Fact]
    public void CompetingTargetedSettingsEntriesUseSharedRevisionAndRunOnlyLatestTarget() =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (_, shell) =>
        {
            const BindingFlags nonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
            ContentControl settingsHost = shell.FindControl<ContentControl>("SettingsPageHost")!;
            MethodInfo showLinkFolder = typeof(MainWindow).GetMethod("ShowLinkFolderFlow", nonPublic)!;
            MethodInfo showStats = typeof(MainWindow).GetMethod("ShowStatisticsSettings", nonPublic)!;
            MethodInfo openWorkView = typeof(MainWindow).GetMethod("OpenWorkViewOverviewAsync", nonPublic)!;

            // Cold open: Link folder -> Statistics settings before placeholder loads; only Statistics runs, zero folder dialog.
            showLinkFolder.Invoke(shell, null);
            StartupPagePlaceholder placeholder = Assert.IsType<StartupPagePlaceholder>(settingsHost.Content);
            showStats.Invoke(shell, null);
            Assert.Same(placeholder, settingsHost.Content);

            ContextGestures.CommitRender(shell);
            SettingsEditor? editor = null;
            ComboBox? statsInput = null;
            await BooruTestSupport.WaitAsync(() =>
            {
                if (settingsHost.Content is not SettingsEditor ready)
                {
                    ContextGestures.CommitRender(shell);
                    return false;
                }
                editor = ready;
                shell.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                statsInput = ready.GetLogicalDescendants().OfType<ComboBox>()
                    .SingleOrDefault(control => control.Name == "StatsHeaderGraphInput");
                return statsInput is { IsEffectivelyVisible: true, IsKeyboardFocusWithin: true };
            }, "the superseding Statistics header graph setting");

            Assert.NotNull(editor);
            Assert.NotNull(statsInput);
            Assert.Empty(shell.OwnedWindows.OfType<FolderSourceDialog>());

            // Warm open: Link folder -> WorkView overview before the next Dispatcher pass; only WorkView overview runs.
            shell.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(shell);
            DiffSummary diff = WorkViewPolicy.Diff(WorkView.Advanced, WorkView.Barebones);
            showLinkFolder.Invoke(shell, null);
            await (Task)openWorkView.Invoke(shell, [diff])!;
            await BooruTestSupport.WaitAsync(() =>
            {
                shell.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                return editor!.GetVisualDescendants().OfType<Control>()
                    .Any(control => control.Name == "WorkViewOverviewTextFilter" && control.IsEffectivelyVisible && control.IsKeyboardFocusWithin);
            }, "the superseding WorkView overview target");

            Assert.Empty(shell.OwnedWindows.OfType<FolderSourceDialog>());
        });

    [Fact]
    public void MinimizingDuringColdOrWarmSettingsRevealPreservesTargetUntilRestoreAndDiscardsOnPageChange()
    {
        // Case 1: Cold open minimized before background editor activation -> restore runs reveal once.
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (_, shell) =>
        {
            const BindingFlags nonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
            ContentControl settingsHost = shell.FindControl<ContentControl>("SettingsPageHost")!;
            MethodInfo showAt = typeof(MainWindow).GetMethod("ShowSettingsAt", nonPublic)!;
            MethodInfo showLinkFolder = typeof(MainWindow).GetMethod("ShowLinkFolderFlow", nonPublic)!;

            showAt.Invoke(shell, [SettingsFieldId.PhotoHashEnabled]);
            Assert.IsType<StartupPagePlaceholder>(settingsHost.Content);
            shell.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            shell.WindowState = WindowState.Minimized;
            Assert.IsType<StartupPagePlaceholder>(settingsHost.Content);

            SettingsEditor? editor = null;
            await BooruTestSupport.WaitAsync(() =>
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                if (settingsHost.Content is not SettingsEditor ready) return false;
                editor = ready;
                return true;
            }, "SettingsEditor constructed while minimized");
            ContextGestures.Settle(shell);
            string photoInput = SettingsFieldId.InputName(SettingsFieldId.PhotoHashEnabled);
            Assert.DoesNotContain(editor!.GetLogicalDescendants().OfType<Control>(),
                control => control.Name == photoInput && control.IsEffectivelyVisible);

            shell.WindowState = WindowState.Normal;
            await AssertPhotoIndexSettingRevealedAsync(shell, SettingsFieldId.PhotoHashEnabled);

            // Warm open minimized before Loaded runs: does not open folder dialog while minimized, then opens once on restore.
            shell.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(shell);
            showLinkFolder.Invoke(shell, null);
            shell.WindowState = WindowState.Minimized;
            ContextGestures.Settle(shell);
            Assert.Empty(shell.OwnedWindows.OfType<FolderSourceDialog>());

            shell.WindowState = WindowState.Normal;
            FolderSourceDialog? dialog = null;
            await BooruTestSupport.WaitAsync(() =>
            {
                shell.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                dialog = shell.OwnedWindows.OfType<FolderSourceDialog>().FirstOrDefault();
                return dialog != null;
            }, "deferred folder dialog after restoring from minimized warm deep link");
            dialog!.Close();
            ContextGestures.Settle(shell);

            // Minimizing and restoring a second time must not re-run the already consumed reveal.
            shell.WindowState = WindowState.Minimized;
            ContextGestures.Settle(shell);
            shell.WindowState = WindowState.Normal;
            ContextGestures.Settle(shell);
            Assert.Empty(shell.OwnedWindows.OfType<FolderSourceDialog>());
        });

        // Case 2: Cold open minimized + intermediate page change -> restoring discards the pending target.
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (_, shell) =>
        {
            const BindingFlags nonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
            ContentControl settingsHost = shell.FindControl<ContentControl>("SettingsPageHost")!;
            MethodInfo showLinkFolder = typeof(MainWindow).GetMethod("ShowLinkFolderFlow", nonPublic)!;

            showLinkFolder.Invoke(shell, null);
            Assert.IsType<StartupPagePlaceholder>(settingsHost.Content);
            shell.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            shell.WindowState = WindowState.Minimized;
            Assert.IsType<StartupPagePlaceholder>(settingsHost.Content);

            await BooruTestSupport.WaitAsync(() =>
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                return settingsHost.Content is SettingsEditor;
            }, "SettingsEditor constructed while minimized before page change");
            Assert.Empty(shell.OwnedWindows.OfType<FolderSourceDialog>());

            shell.FindControl<Button>("DownloadsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(shell);
            shell.WindowState = WindowState.Normal;
            ContextGestures.Settle(shell);
            Assert.Equal(MainWindow.WorkspacePage.Downloads, shell.SelectedPage);
            Assert.Empty(shell.OwnedWindows.OfType<FolderSourceDialog>());

            // Even returning to Settings normally later must not fire the discarded deep link.
            shell.FindControl<Button>("SettingsNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(shell);
            Assert.Empty(shell.OwnedWindows.OfType<FolderSourceDialog>());
        });
    }

    [Fact]
    public void UnavailableSettingsRevealSkipsFollowUpActionAndFallsBackToDefaultFocus() =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (_, shell) =>
        {
            const BindingFlags nonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
            ContentControl settingsHost = shell.FindControl<ContentControl>("SettingsPageHost")!;
            MethodInfo openField = typeof(MainWindow).GetMethod("OpenSettingsField", nonPublic)!;

            // Cold open targeting an unavailable field with a follow-up action (BeginAddFolderSource):
            // RevealSetting returns false -> no FolderSourceDialog opens, and default Settings focus runs.
            Assert.True((bool)openField.Invoke(shell, ["UnavailableSettingField", null, true, true, false, false, null])!);
            Assert.IsType<StartupPagePlaceholder>(settingsHost.Content);

            ContextGestures.CommitRender(shell);
            SettingsEditor? editor = null;
            await BooruTestSupport.WaitAsync(() =>
            {
                if (settingsHost.Content is not SettingsEditor ready)
                {
                    ContextGestures.CommitRender(shell);
                    return false;
                }
                editor = ready;
                shell.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                return ready.IsKeyboardFocusWithin;
            }, "fallback default focus after unavailable Settings field reveal");

            Assert.NotNull(editor);
            Assert.Empty(shell.OwnedWindows.OfType<FolderSourceDialog>());
            Control? focused = shell.FocusManager?.GetFocusedElement() as Control;
            Assert.NotNull(focused);
            Assert.True(editor!.FindControl<ComboBox>("WorkspaceModeInput")?.IsKeyboardFocusWithin == true
                || editor.GetVisualDescendants().OfType<Control>()
                    .Any(control => control.Name == "SettingsSearchBox" && control.IsKeyboardFocusWithin));
        });

    [Fact]
    public void EnablingTheIndexFromTheMediaContextMenuSavesAndSearchesInPlaceThenReturnsPointerFocus() =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, shell) =>
        {
            SettingsEditor editor = shell.SettingsEditor;
            editor.RecheckTimer = host.Config.RecheckTimer + 1;
            MediaPage media = await ImportAndShowPhotoAsync(host, shell);
            Control tile = Assert.IsAssignableFrom<Control>(media.Grid.ContainerFromIndex(media.Grid.SelectedIndex));
            ContextGestures.RightClick(tile);
            SimilarPhotosWindow window = InvokeFindSimilar(shell, Assert.IsType<ContextMenu>(media.MediaMenu));
            await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
            Assert.Equal(SimilarPhotosViewState.Disabled, window.ViewState);
            Button refresh = ByName<Button>(window, "SimilarPhotosRefresh");
            Task disabledSearch = window.ActiveSearchTask;
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(disabledSearch, window.ActiveSearchTask);

            ToggleSwitch enable = ByName<ToggleSwitch>(window, "SimilarPhotosEnableIndex");
            Assert.True(enable.IsEffectivelyVisible && enable.IsEnabled);
            enable.IsChecked = true;
            await BooruTestSupport.WaitAsync(() => window.ViewState is SimilarPhotosViewState.Indexing or SimilarPhotosViewState.Ready,
                "similarity progress or results after opting in");

            Assert.True(host.Config.PhotoHashEnabled);
            Assert.True(editor.RevealSetting(SettingsFieldId.PhotoHashEnabled));
            Assert.True(ByName<ToggleSwitch>(editor, SettingsFieldId.InputName(SettingsFieldId.PhotoHashEnabled)).IsChecked == true);
            Assert.Equal((decimal)host.Config.RecheckTimer + 1, editor.RecheckTimer);
            Assert.False(host.Config.PhotoHashVideoPostersEnabled);
            Assert.True(window.IsVisible);
            Assert.Same(window, shell.SimilarPhotosWindowForTests);
            Assert.Equal(MainWindow.WorkspacePage.Media, shell.SelectedPage);
            Assert.True(refresh.IsEnabled);
            Assert.False(enable.IsEffectivelyVisible);
            Assert.True(ByName<TextBlock>(window, "SimilarPhotosIndexStatus").IsEffectivelyVisible);

            Assert.True(shell.FindControl<Button>("MediaNavigationButton")!.Focus(NavigationMethod.Tab));
            ByName<Button>(window, "SimilarPhotosClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ContextGestures.Settle(shell);
            Control returnTile = Assert.IsAssignableFrom<Control>(media.Grid.ContainerFromIndex(media.Grid.SelectedIndex));
            Assert.Same(returnTile, shell.FocusManager?.GetFocusedElement());
            Assert.DoesNotContain(":focus-visible", returnTile.Classes);
        }, afterShutdown: profile => Assert.True(Config.LoadConfig(profile).PhotoHashEnabled));

    private static async Task<MediaPage> ImportAndShowPhotoAsync(DesktopSessionHost host, MainWindow shell)
    {
        using TempDirectory source = new();
        await PhotoHashSessionTests.ImportPhotosAsync(host, source.Path, count: 1, BooruComponentDispatcher.Cancellation);
        shell.FindControl<Button>("MediaNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        MediaPage page = Assert.IsType<MediaPage>(shell.MediaPageForTests);
        await page.BuildTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        await page.PresentTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        MediaLibraryTileRow row = Assert.Single(page.Grid.Items.OfType<MediaLibraryTileRow>());
        page.Grid.SelectedItem = row;
        ContextGestures.Settle(shell);
        return page;
    }

    private static SimilarPhotosWindow InvokeFindSimilar(MainWindow shell, ContextMenu menu)
    {
        MenuItem command = MediaSimilarCommandTests.OpenSimilarMenuItem(menu, shell);
        Assert.True(command.IsEnabled);
        command.Command!.Execute(command.CommandParameter);
        menu.Close();
        Dispatcher.UIThread.RunJobs();
        return Assert.IsType<SimilarPhotosWindow>(shell.SimilarPhotosWindowForTests);
    }

    private static async Task AssertPhotoIndexSettingRevealedAsync(MainWindow shell, string id)
    {
        Assert.True(shell.SettingsPageVisible);
        ContentControl host = shell.FindControl<ContentControl>("SettingsPageHost")!;
        ContextGestures.CommitRender(shell);
        await BooruTestSupport.WaitAsync(() =>
        {
            if (host.Content is not SettingsEditor editor)
            {
                ContextGestures.CommitRender(shell);
                return false;
            }
            shell.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            ToggleSwitch? setting = editor.GetLogicalDescendants().OfType<ToggleSwitch>()
                .SingleOrDefault(control => control.Name == SettingsFieldId.InputName(id));
            return setting is { IsEffectivelyVisible: true }
                && ReferenceEquals(setting, shell.FocusManager?.GetFocusedElement())
                && setting.GetSelfAndLogicalAncestors().OfType<Control>()
                    .Any(control => control.Classes.Contains("settings-search-hit"));
        }, $"the revealed and focused setting {id}");
    }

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

                window.UpdateLayout();
                Button open = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "SimilarPhotoOpen");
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SearchWithdrawsOnSessionCancellationOrStaleReadFailure(bool generationChanged) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            long generation = 1;
            TaskCompletionSource<PhotoHashSearchResult> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<CancellationToken> searchStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using SimilarPhotosWindow window = new(new SimilarPhotosServices(
                SearchAsync: token => { searchStarted.TrySetResult(token); return response.Task; },
                ReadContentGeneration: () => Volatile.Read(ref generation), SubscribeContentChanged: null, AllowsEntry: null,
                PreviewTreatment: null, DecodeThumbnailAsync: null, ReleaseThumbnail: null,
                OpenEntryAsync: null, ShowInThreadAsync: null, OpenSettings: null, SourceName: "source.jpg"));
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                CancellationToken windowToken = await searchStarted.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                Assert.True(windowToken.CanBeCanceled);
                Assert.False(windowToken.IsCancellationRequested);
                if (generationChanged)
                {
                    Interlocked.Increment(ref generation);
                    response.SetException(new IOException("Catalog lost"));
                }
                else response.SetException(new OperationCanceledException());

                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Assert.True(windowToken.IsCancellationRequested);
                AssertWithdrawn(window);
            }
            finally
            {
                response.TrySetCanceled();
                window.Close();
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RowActionWithdrawsWhenAuthorizationChangesWithoutNotification(bool actionThrows) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            bool allowed = true;
            MediaLibraryEntry booru = BooruPhoto("b9", "900", "match.jpg");
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using SimilarPhotosWindow window = new(new SimilarPhotosServices(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1, [new(booru, 0, 1)], 1, 1)),
                ReadContentGeneration: () => 1, SubscribeContentChanged: null, AllowsEntry: _ => Volatile.Read(ref allowed),
                PreviewTreatment: null, DecodeThumbnailAsync: null, ReleaseThumbnail: null,
                OpenEntryAsync: async (_, _, token) =>
                {
                    entered.SetResult();
                    await release.Task;
                    Assert.False(token.IsCancellationRequested);
                    if (actionThrows) throw new OperationCanceledException(token);
                },
                ShowInThreadAsync: null, OpenSettings: null, SourceName: "source.jpg"));
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                window.UpdateLayout();
                Assert.Equal(1, window.DisplayedRowCount);
                Button open = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "SimilarPhotoOpen");
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await entered.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                Volatile.Write(ref allowed, false);
                release.SetResult();

                await BooruTestSupport.WaitAsync(() => window.ViewState == SimilarPhotosViewState.Withdrawn, "row authorization withdrawal");
                AssertWithdrawn(window);
                Assert.Equal(Texts.T("phash.action.entryUnavailable"), ByName<TextBlock>(window, "SimilarPhotosActionStatus").Text);
            }
            finally
            {
                release.TrySetResult();
                window.Close();
            }
        });

    private static void AssertWithdrawn(SimilarPhotosWindow window)
    {
        Assert.Equal(SimilarPhotosViewState.Withdrawn, window.ViewState);
        Assert.Equal(0, window.DisplayedRowCount);
        Assert.Null(window.ActiveContentGeneration);
        string neutral = Texts.T("phash.window.titleUnnamed");
        Assert.Equal(neutral, window.Title);
        Assert.Equal(neutral, AutomationProperties.GetName(window));
        Assert.Equal(neutral, AutomationProperties.GetName(ByName<ListBox>(window, "SimilarPhotosRows")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShellClosesSimilarPhotosBeforeQuiescingTheProfileEvenWhenHidden(bool hidden) =>
        HiddenShellAndPreferenceFlushTests.RunWithShell(async (host, shell) =>
        {
            const BindingFlags instancePrivate = BindingFlags.Instance | BindingFlags.NonPublic;
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ProfileAdmissionPhase? cancelledAt = null;
            async Task<PhotoHashSearchResult> Search(CancellationToken token)
            {
                using var registration = token.Register(() => cancelledAt = host.ProfileLeaseForTests.Admission.Phase);
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException("The search should only end by cancellation.");
            }

            MediaLibraryEntry source = ChanPhoto("source", "source.jpg", "1", "1");
            using SimilarPhotosWindow window = OpenShellSimilarPhotos(shell, source, Search);
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            try
            {
                await entered.Task.WaitAsync(BooruComponentDispatcher.Cancellation);
                if (hidden)
                {
                    shell.Hide();
                    Assert.False(window.IsVisible);
                }
                Task shutdown = (Task)typeof(MainWindow).GetMethod("CloseApplicationAsync", instancePrivate)!.Invoke(shell, null)!;
                await shutdown.WaitAsync(BooruComponentDispatcher.Cancellation);
                Assert.Equal<ProfileAdmissionPhase?>(ProfileAdmissionPhase.Ready, cancelledAt);
                Assert.True(closed);
                Assert.Null(shell.SimilarPhotosWindowForTests);
            }
            finally { if (!closed) window.Close(); }
        });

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

                ListBox rowsPanel = ByName<ListBox>(window, "SimilarPhotosRows");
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

                window.UpdateLayout();
                TextBlock indexStatus = ByName<TextBlock>(window, "SimilarPhotosIndexStatus");
                TextBlock distance = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
                    block => block.Name == "SimilarPhotoDistance");
                Assert.Equal("5 of 10 photos indexed", indexStatus.Text);
                Assert.Contains("4 bits", distance.Text, StringComparison.Ordinal);

                Texts.SetLanguage("de");
                await BooruTestSupport.WaitAsync(() => indexStatus.Text == "5 von 10 Fotos indiziert", "German live language refresh");
                Assert.Equal("Ähnliche finden: origin.jpg", window.Title);
                Assert.Contains("4 Bit", distance.Text, StringComparison.Ordinal);
                Assert.Equal(1, Volatile.Read(ref searches));
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Theory]
    [InlineData("io", "SimilarPhotoOpen", "error.cause.io")]
    [InlineData("access", "SimilarPhotoOpen", "error.cause.access")]
    [InlineData("data", "SimilarPhotoOpen", "error.cause.other")]
    [InlineData("io", "SimilarPhotoShowInThread", "error.cause.io")]
    public void RowActionFailuresShowLocalizedCauseWithoutRawExceptionMessageAndRefreshOnLanguageSwitch(
        string failureKind, string buttonName, string expectedCauseKey) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            const string rawSecret = "Raw OS detail for /private/secret-profile/match.jpg";
            MediaLibraryEntry match = ChanPhoto("c7", "match.jpg", "7", "p7");
            Exception CreateFailure() => failureKind switch
            {
                "access" => new UnauthorizedAccessException(rawSecret),
                "data" => new InvalidDataException(rawSecret),
                _ => new IOException(rawSecret)
            };

            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1,
                    [new PhotoHashMatch(match, 2, 1)], 10, 10)),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: null,
                PreviewTreatment: null,
                DecodeThumbnailAsync: null,
                ReleaseThumbnail: null,
                OpenEntryAsync: (_, _, _) => Task.FromException(CreateFailure()),
                ShowInThreadAsync: (_, _, _) => Task.FromException(CreateFailure()),
                OpenSettings: null,
                SourceName: "origin.jpg");

            using SimilarPhotosWindow window = new(services);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                await window.ActiveSearchTask.WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();

                TextBlock actionStatus = ByName<TextBlock>(window, "SimilarPhotosActionStatus");
                Button actionButton = Assert.Single(window.GetLogicalDescendants().OfType<Button>(),
                    button => button.Name == buttonName);
                actionButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                string englishCause = Texts.T(expectedCauseKey);
                await BooruTestSupport.WaitAsync(() => actionStatus.IsVisible && actionStatus.Text == englishCause,
                    "localized row action error status");
                Assert.DoesNotContain(rawSecret, actionStatus.Text ?? string.Empty, StringComparison.Ordinal);
                Assert.DoesNotContain("/private/secret-profile", actionStatus.Text ?? string.Empty, StringComparison.Ordinal);

                Texts.SetLanguage("de");
                string germanCause = Texts.T(expectedCauseKey);
                Assert.NotEqual(englishCause, germanCause);
                await BooruTestSupport.WaitAsync(() => actionStatus.Text == germanCause,
                    "German row action error status after live language switch");
                Assert.True(actionStatus.IsVisible);
                Assert.DoesNotContain(rawSecret, actionStatus.Text ?? string.Empty, StringComparison.Ordinal);

                await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();
                Assert.False(actionStatus.IsVisible);
                Assert.Equal(string.Empty, actionStatus.Text);

                Texts.SetLanguage("en");
                await BooruTestSupport.WaitAsync(() => window.Title == Texts.T("phash.window.title", "origin.jpg"),
                    "English title refresh after cleared action status");
                Assert.False(actionStatus.IsVisible);
                Assert.Equal(string.Empty, actionStatus.Text);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void UnavailableRowActionStatusRefreshesOnLiveLanguageSwitchAndClearsOnRefresh() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            long generation = 1;
            MediaLibraryEntry match = ChanPhoto("c8", "stale_match.jpg", "8", "p8");

            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready,
                    Volatile.Read(ref generation), [new PhotoHashMatch(match, 1, 1)], 10, 10)),
                ReadContentGeneration: () => Volatile.Read(ref generation),
                SubscribeContentChanged: null,
                AllowsEntry: null,
                PreviewTreatment: null,
                DecodeThumbnailAsync: null,
                ReleaseThumbnail: null,
                OpenEntryAsync: (_, _, _) => Task.CompletedTask,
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

                TextBlock actionStatus = ByName<TextBlock>(window, "SimilarPhotosActionStatus");
                Interlocked.Increment(ref generation);
                Button open = Assert.Single(window.GetLogicalDescendants().OfType<Button>(), b => b.Name == "SimilarPhotoOpen");
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                string englishUnavailable = Texts.T("phash.action.entryUnavailable");
                Assert.True(actionStatus.IsVisible);
                Assert.Equal(englishUnavailable, actionStatus.Text);

                Texts.SetLanguage("de");
                string germanUnavailable = Texts.T("phash.action.entryUnavailable");
                Assert.NotEqual(englishUnavailable, germanUnavailable);
                await BooruTestSupport.WaitAsync(() => actionStatus.Text == germanUnavailable,
                    "German entry-unavailable status after live language switch");
                Assert.True(actionStatus.IsVisible);

                await window.StartSearch().WaitAsync(BooruComponentDispatcher.Cancellation);
                Dispatcher.UIThread.RunJobs();
                Assert.False(actionStatus.IsVisible);
                Assert.Equal(string.Empty, actionStatus.Text);

                Texts.SetLanguage("en");
                await BooruTestSupport.WaitAsync(() => window.Title == Texts.T("phash.window.titleUnnamed"),
                    "English title refresh after cleared unavailable status");
                Assert.False(actionStatus.IsVisible);
                Assert.Equal(string.Empty, actionStatus.Text);
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });

    [Fact]
    public void ThumbnailPlaceholdersRefreshOnLiveLanguageSwitchAndClearWhenResolvedOrHidden() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using WriteableBitmap preview = CreateBitmap();
            MediaLibraryEntry loadingMatch = ChanPhoto("c9a", "loading.jpg", "9", "p91");
            MediaLibraryEntry unavailableMatch = ChanPhoto("c9b", "broken.jpg", "9", "p92");
            BooruPreviewTreatment unavailableTreatment = BooruPreviewTreatment.Show;
            TaskCompletionSource decodeEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<Bitmap?> pendingDecode = new(TaskCreationOptions.RunContinuationsAsynchronously);

            SimilarPhotosServices services = new(
                SearchAsync: _ => Task.FromResult(new PhotoHashSearchResult(PhotoHashSearchStatus.Ready, 1,
                    [new PhotoHashMatch(loadingMatch, 1, 1), new PhotoHashMatch(unavailableMatch, 3, 1)], 10, 10)),
                ReadContentGeneration: () => 1,
                SubscribeContentChanged: null,
                AllowsEntry: _ => true,
                PreviewTreatment: entry => entry.AssetId == unavailableMatch.AssetId
                    ? unavailableTreatment
                    : BooruPreviewTreatment.Show,
                DecodeThumbnailAsync: async (entry, _, _) =>
                {
                    if (entry.AssetId == loadingMatch.AssetId)
                    {
                        decodeEntered.TrySetResult();
                        return await pendingDecode.Task;
                    }
                    return null;
                },
                ReleaseThumbnail: _ => { },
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
                await decodeEntered.Task.WaitAsync(BooruComponentDispatcher.Cancellation);

                TextBlock[] placeholders = window.GetLogicalDescendants().OfType<TextBlock>()
                    .Where(block => block.Name == "SimilarPhotoPlaceholder").ToArray();
                Assert.Equal(2, placeholders.Length);
                TextBlock loadingPlaceholder = placeholders[0];
                TextBlock unavailablePlaceholder = placeholders[1];

                string englishLoading = Texts.T("archive.loadingThumbnail");
                string englishUnavailable = Texts.T("archive.previewUnavailable");
                await BooruTestSupport.WaitAsync(
                    () => loadingPlaceholder.IsVisible && loadingPlaceholder.Text == englishLoading
                        && unavailablePlaceholder.IsVisible && unavailablePlaceholder.Text == englishUnavailable,
                    "initial English thumbnail placeholders");

                Texts.SetLanguage("de");
                string germanLoading = Texts.T("archive.loadingThumbnail");
                string germanUnavailable = Texts.T("archive.previewUnavailable");
                Assert.NotEqual(englishLoading, germanLoading);
                Assert.NotEqual(englishUnavailable, germanUnavailable);
                await BooruTestSupport.WaitAsync(
                    () => loadingPlaceholder.Text == germanLoading && unavailablePlaceholder.Text == germanUnavailable,
                    "German thumbnail placeholders after live language switch");
                Assert.True(loadingPlaceholder.IsVisible);
                Assert.True(unavailablePlaceholder.IsVisible);

                pendingDecode.TrySetResult(preview);
                await BooruTestSupport.WaitAsync(() => window.DecodedPreviewCount == 1, "loading thumbnail to resolve");
                Assert.False(loadingPlaceholder.IsVisible);
                Assert.Equal(string.Empty, loadingPlaceholder.Text);

                unavailableTreatment = BooruPreviewTreatment.Hide;
                window.RefreshPreviewPresentation();
                Dispatcher.UIThread.RunJobs();
                Assert.False(unavailablePlaceholder.IsVisible);
                Assert.Equal(string.Empty, unavailablePlaceholder.Text);

                Texts.SetLanguage("en");
                await BooruTestSupport.WaitAsync(() => window.Title == Texts.T("phash.window.title", "origin.jpg"),
                    "English title after placeholders cleared");
                Assert.False(loadingPlaceholder.IsVisible);
                Assert.Equal(string.Empty, loadingPlaceholder.Text);
                Assert.False(unavailablePlaceholder.IsVisible);
                Assert.Equal(string.Empty, unavailablePlaceholder.Text);
            }
            finally
            {
                pendingDecode.TrySetResult(null);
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
        Assert.Equal((false, Texts.T("phash.menu.reason.notPhoto")), PhotoSimilarityMenu.Evaluate(
            GalleryEntryFor("clip.webm", variant: "original", previewOnly: true), wired: true));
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
        [nameof(Config.PhotoHashStartupSeconds)] = new(c => c.PhotoHashStartupSeconds, (c, v) => c.PhotoHashStartupSeconds = v),
        [nameof(Config.PhotoHashBatchSize)] = new(c => c.PhotoHashBatchSize, (c, v) => c.PhotoHashBatchSize = v),
        [nameof(Config.PhotoHashFailureEntries)] = new(c => c.PhotoHashFailureEntries, (c, v) => c.PhotoHashFailureEntries = v),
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
        { nameof(Config.PhotoHashStartupSeconds), 300, 0, 600 },
        { nameof(Config.PhotoHashBatchSize), 128, 1, 512 },
        { nameof(Config.PhotoHashFailureEntries), 4096, 1, 32768 },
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
            Assert.True(editor.RevealSetting(name));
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

    [Theory]
    [InlineData(SettingsFieldId.PhotoHashEnabled)]
    [InlineData(SettingsFieldId.PhotoHashVideoPostersEnabled)]
    public void SettingsEditorTogglesSavesRevealsAndResetsPhotoHashEnabled(string id) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory directory = new();
            Config? saved = null;
            Config config = new() { DownloadPath = Path.Combine(directory.Path, "media"), PhotoHashEnabled = false };

            using SettingsEditor editor = new(config, candidate => { saved = candidate; return Task.CompletedTask; }) { IsAvailable = true };
            Assert.True(editor.HasSetting(id));
            Assert.True(editor.HasSetting(SettingsFieldId.FolderSourceHashReadMiBPerMinute));
            Assert.True(editor.RevealSetting(id));

            ToggleSwitch toggle = Assert.Single(editor.GetLogicalDescendants().OfType<ToggleSwitch>(),
                control => AutomationProperties.GetAutomationId(control) == id + "Input");
            Assert.False(toggle.IsChecked == true);
            Assert.Contains(id + "Input", editor.ResettableInputNames);

            toggle.IsChecked = true;
            ClickSave(editor);
            BooruComponentDispatcher.Wait(BooruTestSupport.WaitAsync(() => !editor.IsBusy, "photo hash toggle save"));
            Assert.False(editor.HasError, editor.ErrorMessage);
            Config stored = Assert.IsType<Config>(saved);
            Assert.Equal(id == SettingsFieldId.PhotoHashEnabled, stored.PhotoHashEnabled);
            Assert.Equal(id == SettingsFieldId.PhotoHashVideoPostersEnabled, stored.PhotoHashVideoPostersEnabled);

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

        // The size probe hands only the bounded stream and the caller's token to the codec.
        SyntaxNode shell = CSharpSource.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "Desktop", "Shell", "MainWindow.PerceptualHash.cs")));
        MethodDeclarationSyntax readDimensions = shell.Method(nameof(MainWindow.ReadSimilarPhotoDimensionsCoreAsync));
        InvocationExpressionSyntax codec = Assert.Single(readDimensions.Calls(nameof(ImageOrientation.CreateCodec), nameof(ImageOrientation)));
        Assert.Equal(new[] { "header", "token" }, codec.ArgumentList.Arguments.Select(argument => argument.Expression.ToString()));
        VariableDeclarationSyntax reservation = Assert.Single(readDimensions.DescendantNodes().OfType<VariableDeclarationSyntax>(),
            declaration => declaration.Type.ToString() == "ReaderPreviewHeaderProbe.HeaderWindowStream");
        var header = Assert.IsType<ImplicitObjectCreationExpressionSyntax>(Assert.Single(reservation.Variables).Initializer?.Value);
        Assert.Equal(new[] { "stream", "ReaderPreviewReservation.HeaderReadCeilingBytes" },
            header.ArgumentList.Arguments.Select(argument => argument.Expression.ToString()));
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
