using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

// F2/R1: the gallery suspended for the reader ("Show in thread", T) must hand the playback to the reader again and take it back on return.
public sealed class GalleryReaderPlaybackHandoffTests
{
    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative)));

    [Fact]
    public async Task ReleasedSuspendedGalleryLetsTheReaderPlayAndANewClaimTakesItBackWithoutDoubleRelease()
    {
        PlaybackArbitrationGate gate = new();
        int releases = 0;
        Task Release() { releases++; return Task.CompletedTask; }

        await gate.EnterGalleryAsync(Release, out long open);
        long suspended = gate.GalleryClaimVersion;
        Assert.Equal(open, suspended);
        Assert.True(gate.GalleryOwnsPlayback);

        gate.ExitGallery(suspended); // the native stop of the suspended gallery has finished
        Assert.False(gate.GalleryOwnsPlayback);

        await gate.EnterGalleryAsync(Release, out long back); // return to the gallery: the reader's players are released again
        Assert.True(gate.GalleryOwnsPlayback);
        Assert.Equal(2, releases);
        Assert.NotEqual(open, back);

        gate.ExitGallery(suspended); // a late release of the older suspension must not free the returned gallery
        Assert.True(gate.GalleryOwnsPlayback);
    }

    // Behavior, not source text: the state must stand before the release can start (image/GIF stops are done at once).
    [Fact]
    public async Task AnAlreadyFinishedNativeStopStillReleasesThePlaybackToTheReader()
    {
        bool suspended = false;
        int released = 0;
        Task run = MainWindow.StartPlaybackReleaseAfterStop(Task.CompletedTask, () => suspended = true, () => suspended, () => released++);
        await run;
        Assert.True(suspended);
        Assert.Equal(1, released);
    }

    [Fact]
    public async Task ADelayedNativeStopReleasesOnlyAfterItHasFinished()
    {
        bool suspended = false;
        int released = 0;
        TaskCompletionSource stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task run = MainWindow.StartPlaybackReleaseAfterStop(stop.Task, () => suspended = true, () => suspended, () => released++);
        Assert.True(suspended);
        Assert.Equal(0, released);
        stop.SetResult();
        await run;
        Assert.Equal(1, released);
    }

    [Fact]
    public async Task AFailedStopOrAReturnBeforeTheReleaseKeepsTheGalleryClaim()
    {
        int released = 0;
        TaskCompletionSource stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task failed = MainWindow.StartPlaybackReleaseAfterStop(Task.FromException(new InvalidOperationException()), () => { }, () => true, () => released++);
        await failed;
        bool returned = false;
        Task back = MainWindow.StartPlaybackReleaseAfterStop(stop.Task, () => { }, () => !returned, () => released++);
        returned = true;
        stop.SetResult();
        await back;
        Assert.Equal(0, released);
    }

    [Fact]
    public void ReturnClaimsBeforeResuming()
    {
        string gallery = Source("Desktop/Shell/MainWindow.Gallery.cs");
        Assert.Contains("TrackGalleryCleanup(ResumeGalleryMediaAfterClaimAsync(_gallery, readerRelease));", gallery);
        Assert.DoesNotContain("TrackGalleryCleanup(_gallery.ResumeMediaAfterReaderAsync());", gallery);
    }
}
