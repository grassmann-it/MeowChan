using System.Collections.ObjectModel;
using MeowChan.Desktop;
using MeowChan.Downloader;
using MeowChan.Interfaces;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

/// <summary>Neon #4: a recheck's routine activity flip must not bypass the progress spacing of the shell.</summary>
public sealed class DesktopProjectionPromptTests
{
    private static readonly IReadOnlyDictionary<string, FailureInfo> NoFailures =
        new ReadOnlyDictionary<string, FailureInfo>(new Dictionary<string, FailureInfo>());

    [Theory]
    [InlineData(ThreadActivity.Finished, ThreadActivity.Checking)]
    [InlineData(ThreadActivity.Checking, ThreadActivity.Finished)]
    [InlineData(ThreadActivity.Checking, ThreadActivity.Downloading)]
    [InlineData(ThreadActivity.Pending, ThreadActivity.Checking)]
    public void ARoutineRecheckFlipIsSpacedProgress(ThreadActivity before, ThreadActivity after) =>
        Assert.False(DesktopSessionProjection.RequiresPrompt(Projection(Thread(before)), Projection(Thread(after))));

    [Theory]
    [InlineData(ThreadActivity.Checking, ThreadActivity.Error)]
    [InlineData(ThreadActivity.Error, ThreadActivity.Finished)]
    [InlineData(ThreadActivity.Checking, ThreadActivity.NotFound)]
    [InlineData(ThreadActivity.Finished, ThreadActivity.Stopped)]
    [InlineData(ThreadActivity.Checking, ThreadActivity.SourceUnavailable)]
    public void EnteringOrLeavingAnErrorGoneOrStoppedStateIsPrompt(ThreadActivity before, ThreadActivity after) =>
        Assert.True(DesktopSessionProjection.RequiresPrompt(Projection(Thread(before)), Projection(Thread(after))));

    [Fact]
    public void ANewOrChangedDurableMediaFailureIsPromptButReorderedOrEqualWorkIsNot()
    {
        MediaWork first = Media("a", null), second = Media("b", "HTTP 500");
        ThreadSnapshot baseline = Thread(ThreadActivity.Finished) with { Work = Work(first, second) };

        Assert.False(DesktopSessionProjection.RequiresPrompt(Projection(baseline),
            Projection(baseline with { Activity = ThreadActivity.Checking, Work = Work(second, first) })));
        Assert.True(DesktopSessionProjection.RequiresPrompt(Projection(baseline),
            Projection(baseline with { Work = Work(first, second with { Failure = "HTTP 503" }) })));
        Assert.True(DesktopSessionProjection.RequiresPrompt(Projection(baseline),
            Projection(baseline with { Work = Work(first with { Status = MediaWorkStatus.NeedsIntervention }, second) })));
        Assert.True(DesktopSessionProjection.RequiresPrompt(Projection(baseline),
            Projection(baseline with { Work = Work(first) })));
        Assert.Equal(DesktopSessionProjection.WorkFailureFingerprint(Work(first, second)),
            DesktopSessionProjection.WorkFailureFingerprint(Work(second, first)));
    }

    private static ThreadWorkSnapshot Work(params MediaWork[] media) =>
        new("https://fixture.invalid/board/thread/1", WorkIntent.Watching, ThreadSourceStateValue.Active, null, false, media);

    private static MediaWork Media(string id, string? failure) => new()
    {
        ResourceUrl = "https://fixture.invalid/board/thread/1", Generation = 1, MediaIdentifier = id,
        DestinationPath = "/fixture/" + id, DownloadUrl = "https://fixture.invalid/media/" + id,
        Status = failure == null ? MediaWorkStatus.Succeeded : MediaWorkStatus.Waiting, Failure = failure
    };

    private static ThreadSnapshot Thread(ThreadActivity activity) => new(new("fixture", "board", "1"),
        "https://fixture.invalid/board/thread/1", "Thread", "/fixture", activity, ThreadSourceState.Active, null,
        10, 5, NoFailures, null, new DownloadCounts(0, 0));

    private static DesktopSessionProjection Projection(ThreadSnapshot thread) => new(1, 1,
        new DesktopSessionView(Array.AsReadOnly(new[] { new DesktopThreadEntry(7, thread, "Offline fixture", "/board/") }),
            Array.AsReadOnly(Array.Empty<DesktopBoardEntry>()), Array.AsReadOnly(Array.Empty<string>()), DesktopSessionState.Ready, null),
        false, false, 0, null);
}
