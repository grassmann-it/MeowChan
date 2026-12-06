using System;
using System.Collections.Generic;
using System.Linq;
using MeowChan.Desktop;
using MeowChan.Desktop.Feedback;
using MeowChan.Desktop.Localization;
using MeowChan.Downloader;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsProjectionFeedbackTests : IDisposable
{
    public DownloadsProjectionFeedbackTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void BannerModelReturnsNullForNoWaitingTargets() =>
        Assert.Null(DownloadTargetWaitBannerModel.From(Array.Empty<DownloadTargetWaitState>()));

    [Theory]
    [InlineData("disk-full", "targets.diskFull")]
    [InlineData("free-space-reserve", "targets.freeSpace")]
    [InlineData("target-unavailable", "targets.unavailable")]
    public void BannerModelMapsEachReasonToItsLocalizedText(string reason, string textKey)
    {
        DownloadTargetWaitBannerModel model = DownloadTargetWaitBannerModel.From(
            [new DownloadTargetWaitState("/srv/downloads", reason, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero))])!;

        Assert.NotNull(model);
        Assert.Equal(1, model.Count);
        Assert.Contains("/srv/downloads", model.Message);
        Assert.Contains(Texts.T(textKey), model.Message);
        Assert.Contains(model.Message, model.AccessibleName);
    }

    [Fact]
    public void BannerModelDeduplicatesIdenticalTargetsAndBundlesDistinctOnes()
    {
        DateTimeOffset next = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        DownloadTargetWaitState first = new(@"C:\Users\Cat\Downloads", "disk-full", next);
        DownloadTargetWaitState duplicate = new(@"C:\Users\Cat\Downloads", "disk-full", next);
        DownloadTargetWaitState second = new(@"D:\Media", "free-space-reserve", next);
        DownloadTargetWaitState third = new(@"E:\Backup", "target-unavailable", next);

        DownloadTargetWaitBannerModel model =
            DownloadTargetWaitBannerModel.From([first, duplicate, second, third])!;

        Assert.Equal(3, model.Count);
        Assert.Contains(@"C:\Users\Cat\Downloads", model.Message);
        Assert.Contains(Texts.T("targets.diskFull"), model.Message);
        Assert.Contains(Texts.Count("downloads.targetWait.more", 2), model.Message);
    }

    [Fact]
    public void BannerModelUsesTheActiveLanguageForReasonsAndBundledText()
    {
        DownloadTargetWaitState state = new("/srv/downloads", "disk-full", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));

        Texts.SetLanguage("en");
        DownloadTargetWaitBannerModel english = DownloadTargetWaitBannerModel.From([state])!;
        Assert.Contains("Waiting: target is full", english.Message);
        Assert.Equal("1 more waiting target", Texts.Count("downloads.targetWait.more", 1));
        Assert.Equal("1 thread finished", Texts.Count("downloads.completed.notice", 1));
        Assert.Equal("2 threads finished", Texts.Count("downloads.completed.notice", 2));

        Texts.SetLanguage("de");
        DownloadTargetWaitBannerModel german = DownloadTargetWaitBannerModel.From([state])!;
        Assert.Contains("Warten: Ziel ist voll", german.Message);
    }

    [Fact]
    public void TargetWaitStateTransitionWakesThePrompt()
    {
        DownloadTargetWaitState[] waiting = [new DownloadTargetWaitState("/srv", "disk-full", DateTimeOffset.Now)];
        IReadOnlyList<DownloadTargetWaitState> empty = Array.Empty<DownloadTargetWaitState>();

        Assert.False(DesktopSessionProjection.RequiresPrompt(Projection(empty), Projection(empty)));
        Assert.True(DesktopSessionProjection.RequiresPrompt(Projection(empty), Projection(waiting)));
        Assert.True(DesktopSessionProjection.RequiresPrompt(Projection(waiting), Projection(empty)));
        Assert.False(DesktopSessionProjection.RequiresPrompt(Projection(waiting), Projection(waiting)));
    }

    [Fact]
    public void CompletedWorkAlreadyPresentAtReadyProducesNoNotice()
    {
        CompletedThreadsTracker tracker = new();
        DesktopThreadEntry[] threads = [Thread(1), Thread(2)];
        tracker.Initialize(threads);

        IReadOnlyList<CompletedThreadNotice> added = tracker.Observe(threads, () => [Completed(1), Completed(2)]);

        Assert.Empty(added);
        Assert.Equal(0, tracker.Sequence);
        Assert.Empty(tracker.Recent);
    }

    [Fact]
    public void OneCompletedThreadProducesOneNotice()
    {
        CompletedThreadsTracker tracker = new();
        tracker.Initialize([Thread(1), Thread(2)]);

        IReadOnlyList<CompletedThreadNotice> added = tracker.Observe([Thread(2)], () => [Completed(1)]);

        CompletedThreadNotice notice = Assert.Single(added);
        Assert.Equal(1, tracker.Sequence);
        Assert.Equal(Url(1), notice.Url);
        Assert.Equal(Thread(1).Snapshot.Id, notice.Id);
    }

    [Fact]
    public void TwoThreadsCompletingInOneStepAreBundled()
    {
        CompletedThreadsTracker tracker = new();
        tracker.Initialize([Thread(1), Thread(2)]);

        IReadOnlyList<CompletedThreadNotice> added =
            tracker.Observe(Array.Empty<DesktopThreadEntry>(), () => [Completed(1), Completed(2)]);

        Assert.Equal(2, added.Count);
        Assert.Equal(2, tracker.Sequence);
        Assert.Equal(new[] { Url(1), Url(2) }, added.Select(notice => notice.Url));
        Assert.Equal(new[] { 1L, 2L }, added.Select(notice => notice.Sequence));
    }

    [Fact]
    public void ManuallyRemovedThreadProducesNoNotice()
    {
        CompletedThreadsTracker tracker = new();
        tracker.Initialize([Thread(1)]);

        IReadOnlyList<CompletedThreadNotice> added =
            tracker.Observe(Array.Empty<DesktopThreadEntry>(), () => [Suppressed(1)]);

        Assert.Empty(added);
        Assert.Equal(0, tracker.Sequence);
        Assert.Empty(tracker.Recent);
    }

    [Fact]
    public void CoalescedObservationReportsAllCompletionsOnce()
    {
        CompletedThreadsTracker tracker = new();
        tracker.Initialize([Thread(1), Thread(2), Thread(3)]);

        IReadOnlyList<CompletedThreadNotice> added =
            tracker.Observe([Thread(3)], () => [Completed(1), Completed(2)]);

        Assert.Equal(2, added.Count);
        Assert.Equal(2, tracker.Sequence);
        Assert.Empty(tracker.Observe([Thread(3)], () => [Completed(1), Completed(2)]));
        Assert.Equal(2, tracker.Sequence);
    }

    [Fact]
    public void InformationPopupsRespectShowInformationNotifications()
    {
        Assert.False(SessionFeedbackStore.ShowsPopup(
            new Config { ShowInformationNotifications = false }, FeedbackCategory.Information, essential: false));
        Assert.True(SessionFeedbackStore.ShowsPopup(
            new Config { ShowInformationNotifications = true }, FeedbackCategory.Information, essential: false));
    }

    private static DesktopSessionProjection Projection(IReadOnlyList<DownloadTargetWaitState> waits) =>
        new(1, 1, new DesktopSessionView(Array.Empty<DesktopThreadEntry>(), Array.Empty<DesktopBoardEntry>(),
            Array.Empty<string>(), DesktopSessionState.Ready, null), false, false, 0, null)
        { TargetWaitStates = waits };

    private static DesktopThreadEntry Thread(long id) => DownloadWindowFixture.Thread(id);
    private static string Url(long id) => "https://downloads.invalid/a/thread/" + id;

    private static ThreadWorkSnapshot Completed(long id) =>
        new(Url(id), WorkIntent.Completed, ThreadSourceStateValue.Active, null, false, Array.Empty<MediaWork>());

    private static ThreadWorkSnapshot Suppressed(long id) =>
        new(Url(id), WorkIntent.Suppressed, ThreadSourceStateValue.Active, null, false, Array.Empty<MediaWork>());
}
