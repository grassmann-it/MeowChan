using System.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan.DesktopTests;

/// <summary>BD-07: the dock thumbnail rules — queue priority, open-post-only large decode, shared and cancellable loads.</summary>
public sealed class BottomDockThumbnailsTests
{
    private sealed class FakePreview : IDisposable
    {
        internal bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    [Theory]
    [InlineData(true, (int)ThumbnailDecodePriority.Image)]
    [InlineData(false, (int)ThumbnailDecodePriority.Prefetch)]
    public void VisiblePreviewsAreServedBeforeSpeculativeWork(bool visible, int expected) =>
        Assert.Equal((ThumbnailDecodePriority)expected, BottomDockThumbnails.Priority(visible));

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void OnlyTheOpenPostMayDecodeLarge(bool isOpenPost, bool expected) =>
        Assert.Equal(expected, BottomDockThumbnails.AllowsLargeDecode(isOpenPost));

    [Fact]
    public async Task TheLoaderHandsTheOpenPostDecisionToTheDecode()
    {
        MediaThumbnailCache<FakePreview> cache = new();
        ThumbnailInflight<FakePreview> inflight = new(cache);
        ThumbnailDecodeGate gate = new(ThumbnailDecodeGate.ArchiveSlots);
        List<bool> seen = [];

        Task<FakePreview?> Load(string key, bool isOpenPost) => BottomDockThumbnails.LoadAsync(cache, inflight, gate,
            visible: true, isOpenPost, key,
            (large, token) =>
            {
                seen.Add(large);
                return Task.FromResult<FakePreview?>(new FakePreview());
            }, CancellationToken.None);

        await Load("post-1", isOpenPost: true);
        await Load("post-2", isOpenPost: false);
        Assert.Equal(new[] { true, false }, seen);
    }

    [Fact]
    public async Task RowsMissingTheSameKeyShareOneDecodeAndEachViewKeepsItsOwnLease()
    {
        MediaThumbnailCache<FakePreview> cache = new();
        ThumbnailInflight<FakePreview> inflight = new(cache);
        ThumbnailDecodeGate gate = new(ThumbnailDecodeGate.ArchiveSlots);
        TaskCompletionSource decode = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int decodes = 0;

        Task<FakePreview?> Load() => BottomDockThumbnails.LoadAsync(cache, inflight, gate,
            visible: true, isOpenPost: false, "post-07",
            async (large, token) =>
            {
                Interlocked.Increment(ref decodes);
                await decode.Task.WaitAsync(token);
                return new FakePreview();
            }, CancellationToken.None);

        Task<FakePreview?> first = Load();
        Task<FakePreview?> second = Load();
        decode.SetResult();
        FakePreview? a = await first;
        FakePreview? b = await second;

        Assert.Equal(1, decodes);
        Assert.Same(a, b);
        Assert.Equal(1, cache.Count);
        cache.Release(a!);
        cache.Release(b!);
    }

    [Fact]
    public async Task CancellingALoadStopsItAndTheQueueSlotGoesOn()
    {
        MediaThumbnailCache<FakePreview> cache = new();
        ThumbnailInflight<FakePreview> inflight = new(cache);
        ThumbnailDecodeGate gate = new(1);
        TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource cancelled = new();

        Task<FakePreview?> first = BottomDockThumbnails.LoadAsync(cache, inflight, gate,
            visible: true, isOpenPost: false, "held",
            async (large, token) =>
            {
                await held.Task.WaitAsync(token);
                return new FakePreview();
            }, CancellationToken.None);
        Task<FakePreview?> second = BottomDockThumbnails.LoadAsync(cache, inflight, gate,
            visible: true, isOpenPost: false, "queued",
            (large, token) => Task.FromResult<FakePreview?>(new FakePreview()), cancelled.Token);

        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.False(first.IsCompleted);

        held.SetResult();
        Assert.NotNull(await first);
        Assert.Equal(1, gate.Free);
    }
}
