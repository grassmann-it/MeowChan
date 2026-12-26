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

    [Fact]
    public void SuspendReleasesAfterTheNativeStopAndReturnClaimsBeforeResuming()
    {
        string gallery = Source("Desktop/Shell/MainWindow.Gallery.cs");
        Assert.Contains("_ = ReleasePlaybackToReaderAfterAsync(nativeStop, _gallery, _playbackGate.GalleryClaimVersion);", gallery);
        Assert.Contains("_playbackGate.ExitGallery(claim);", gallery);
        Assert.Contains("TrackGalleryCleanup(ResumeGalleryMediaAfterClaimAsync(_gallery, readerRelease));", gallery);
        Assert.DoesNotContain("TrackGalleryCleanup(_gallery.ResumeMediaAfterReaderAsync());", gallery);
    }
}
