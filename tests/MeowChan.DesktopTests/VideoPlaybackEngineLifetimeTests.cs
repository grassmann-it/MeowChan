using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class VideoPlaybackEngineLifetimeTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public void ProductionMediaDrainLeavesEngineOwnershipToTerminalRelease()
    {
        // Wiring guard: coordinator-only tests cannot catch a native engine disposal
        // accidentally inserted inside its per-medium cleanup callback (27526f0659).
        string source = File.ReadAllText(DesktopSourcePath("GalleryVideoPlayer.cs"));
        string Between(string start, string end)
        {
            int first = source.IndexOf(start, StringComparison.Ordinal);
            Assert.True(first >= 0, start);
            int last = source.IndexOf(end, first + start.Length, StringComparison.Ordinal);
            Assert.True(last > first, end);
            return source[first..last];
        }
        string drain = Between("private async Task ClearPlaybackAsync", "private void RetainCleanupFailure");
        Assert.DoesNotContain("_engine.Dispose", drain);
        Assert.DoesNotContain("_engine?.Dispose", drain);
        Assert.DoesNotContain("_engine =", drain);
        int stop = drain.IndexOf("playback.Player.Stop();", StringComparison.Ordinal);
        int detach = drain.IndexOf("playback.Events.DetachAll();", StringComparison.Ordinal);
        int dispose = drain.IndexOf("playback.Player.Dispose();", StringComparison.Ordinal);
        Assert.True(stop >= 0 && stop < detach && detach < dispose);
        Assert.Contains("playback.Surface?.Dispose();", drain);
        Assert.Contains("playback.Stream?.Dispose();", drain);
        Assert.Contains("playback.NativeFile?.Dispose();", drain);
        Assert.Contains("_engine ??=", Between("private async Task ShowCoreAsync", "private bool IsCurrent"));
        Assert.Contains("_engine?.Dispose(); _engine = null;", Between("private async Task ReleaseEngineAsync", "public ValueTask DisposeAsync"));
    }

    [Fact]
    public void AllPersistentSubscriptionsBelongToThePlaybackUsedByPartialStartCleanup()
    {
        string source = File.ReadAllText(DesktopSourcePath("GalleryVideoPlayer.cs"));
        string[] events = ["Playing", "Paused", "Stopped", "SeekableChanged", "LengthChanged", "TimeChanged",
            "ESAdded", "ESDeleted", "ESSelected", "EndReached", "EncounteredError"];
        int create = source.IndexOf("Playback playback = startingPlayback = new(", StringComparison.Ordinal);
        Assert.True(create >= 0);
        int publish = source.IndexOf("_playback = playback;", create, StringComparison.Ordinal);
        Assert.True(publish > create);
        string wiring = source[create..publish];
        Assert.Equal(events.Length, wiring.Split("playback.Events.Attach<", StringSplitOptions.None).Length - 1);
        foreach (string name in events)
            Assert.Contains($"h => ownedPlayer.{name} += h, h => ownedPlayer.{name} -= h", wiring);
        int partial = source.IndexOf("_playback = startingPlayback ?? new Playback(", publish, StringComparison.Ordinal);
        int end = source.IndexOf("private LibVLC GetVideoEngine(", publish, StringComparison.Ordinal);
        Assert.True(partial > publish && partial < end);
        Assert.Contains("await ClearPlaybackAsync(generation)", source[partial..end]);

        string fallback = File.ReadAllText(DesktopSourcePath("GalleryVideoPlayer.Decoding.cs"));
        int clear = fallback.IndexOf("await ClearPlaybackAsync(generation)", StringComparison.Ordinal);
        int retry = fallback.IndexOf("await StartPlaybackAsync(playback.Entry", StringComparison.Ordinal);
        Assert.True(clear >= 0 && clear < retry);
    }

    [Theory]
    [InlineData(11)] // A complete playback is retired after end, cancellation or failure.
    [InlineData(5)]  // A later registration fails during start.
    public void EverySuccessfulRegistrationIsReleasedOnceBeforeTheNextAttempt(int successfulRegistrations)
    {
        CountedVlcEvent<EventArgs>[] events = Enumerable.Range(0, 11).Select(_ => new CountedVlcEvent<EventArgs>()).ToArray();
        var playback = new VlcEventSubscriptions();
        for (int index = 0; index < successfulRegistrations; index++)
            playback.Attach<EventArgs>(events[index].Add, events[index].Remove, (_, _) => { });
        if (successfulRegistrations < events.Length)
        {
            Assert.Throws<InvalidOperationException>(() => playback.Attach<EventArgs>(
                _ => throw new InvalidOperationException("Synthetic attach failure"), events[successfulRegistrations].Remove, (_, _) => { }));
        }

        playback.DetachAll();
        playback.DetachAll();
        for (int index = 0; index < events.Length; index++)
            events[index].AssertBalanced(index < successfulRegistrations ? 1 : 0);

        // The fallback registers on a new native player. Its bindings are independent of the old attempt.
        var fallback = new VlcEventSubscriptions();
        var fallbackEvent = new CountedVlcEvent<EventArgs>();
        fallback.Attach<EventArgs>(fallbackEvent.Add, fallbackEvent.Remove, (_, _) => { });
        playback.DetachAll();
        fallbackEvent.Raise(EventArgs.Empty);
        fallback.DetachAll();
        fallbackEvent.AssertBalanced(expected: 1);
    }

    [Fact]
    public void ADetachFailureStillAttemptsTheRemainingHandlersAndSurfacesTheFailure()
    {
        var playback = new VlcEventSubscriptions();
        var playing = new CountedVlcEvent<EventArgs>();
        var stopped = new CountedVlcEvent<EventArgs>();
        var failure = new InvalidOperationException("Synthetic detach failure");
        playback.Attach<EventArgs>(playing.Add, playing.Remove, (_, _) => { });
        playback.Attach<EventArgs>(stopped.Add, h => { stopped.Remove(h); throw failure; }, (_, _) => { });

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(playback.DetachAll));
        playback.DetachAll();
        playing.AssertBalanced(expected: 1);
        stopped.AssertBalanced(expected: 1);
    }

    private static string DesktopSourcePath(string filename)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Desktop", filename))) root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root.FullName, "Desktop", filename);
    }

    [Fact]
    public async Task MediaTransitionsCompleteWithoutEngineJoinButOwnerDisposalStillWaitsForIt()
    {
        TaskCompletionSource engineEntered = Signal(), releaseEngine = Signal();
        int retiredMedia = 0, engineReleases = 0;
        VideoPlaybackLifetime lifetime = new(_ =>
        {
            Interlocked.Increment(ref retiredMedia);
            Assert.Equal(0, engineReleases); // Native media must retire before engine release starts.
            return Task.CompletedTask;
        }, async () =>
        {
            Interlocked.Increment(ref engineReleases);
            engineEntered.TrySetResult();
            await releaseEngine.Task;
        });
        try
        {
            // Video -> image -> video, twice. Each Stop joins its real media drain,
            // but none can be stalled by the intentionally non-returning engine join.
            for (int i = 0; i < 2; i++)
            {
                var show = Assert.IsType<VideoPlaybackLifetime.ShowRequest>(lifetime.AcceptShow(CancellationToken.None));
                await show.PreviousCleanup.WaitAsync(Deadline);
                lifetime.FinishShow(show);
                await lifetime.StopAsync().WaitAsync(Deadline);
                Assert.False(engineEntered.Task.IsCompleted);
                Assert.Equal(i + 1, retiredMedia);
            }
            var last = Assert.IsType<VideoPlaybackLifetime.ShowRequest>(lifetime.AcceptShow(CancellationToken.None));
            lifetime.FinishShow(last);
            Task disposing = lifetime.DisposeAsync();
            await engineEntered.Task.WaitAsync(Deadline);
            Assert.Equal(3, retiredMedia);
            Assert.Equal(1, engineReleases);
            Assert.False(disposing.IsCompleted);
            Assert.Null(lifetime.AcceptShow(CancellationToken.None));
            Assert.Same(disposing, lifetime.DisposeAsync());
            releaseEngine.TrySetResult();
            await disposing.WaitAsync(Deadline);
        }
        finally
        {
            releaseEngine.TrySetResult();
            await lifetime.DisposeAsync().WaitAsync(Deadline);
        }
    }
}
