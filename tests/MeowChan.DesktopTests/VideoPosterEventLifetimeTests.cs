using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using MeowChan.Desktop;

namespace MeowChan.DesktopTests;

public sealed class VideoPosterEventLifetimeTests
{
    [Theory]
    [InlineData("end", true)]
    [InlineData("end", false)]
    [InlineData("cancel", true)]
    [InlineData("error", true)]
    [InlineData("invalid clip", true)]
    [InlineData("partial start", true)]
    public async Task DisposalReleasesEachRegisteredHandlerAndTheSession(string outcome, bool observeLength)
    {
        var error = new CountedVlcEvent<EventArgs>();
        var end = new CountedVlcEvent<EventArgs>();
        var length = new CountedVlcEvent<MediaPlayerLengthChangedEventArgs>();
        var diagnostics = new VideoPosterAttemptDiagnostics();
        (WeakReference session, WeakReference? pixels) = await FinishSessionAsync(outcome, observeLength, error, end, length, diagnostics);

        error.AssertBalanced(expected: 1);
        end.AssertBalanced(expected: 1);
        length.AssertBalanced(expected: observeLength && outcome != "partial start" ? 1 : 0);
        Assert.Equal("complete", diagnostics.ReadCleanup!().Phase);

        for (int attempt = 0; attempt < 5 && (session.IsAlive || pixels?.IsAlive == true); attempt++)
        {
            await Task.Yield();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(session.IsAlive);
        Assert.False(pixels?.IsAlive ?? false);
        // Keep the simulated event sources and the retained diagnostics alive during collection.
        GC.KeepAlive(error);
        GC.KeepAlive(end);
        GC.KeepAlive(length);
        GC.KeepAlive(diagnostics);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference Session, WeakReference? Pixels)> FinishSessionAsync(string outcome, bool observeLength,
        CountedVlcEvent<EventArgs> error, CountedVlcEvent<EventArgs> end, CountedVlcEvent<MediaPlayerLengthChangedEventArgs> length,
        VideoPosterAttemptDiagnostics diagnostics)
    {
        // Use the real session, managed callbacks and disposal without calling into LibVLC.
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        Type type = typeof(VideoPosterDecoder).GetNestedType("DecodeSession", BindingFlags.NonPublic)!;
        var ctor = type.GetConstructor(members, null,
            [typeof(Stream), typeof(string), typeof(TimeSpan), typeof(int), typeof(int),
                typeof(VideoPosterAttemptDiagnostics), typeof(VideoDecodeContext), typeof(bool), typeof(long)], null)!;
        using var stream = new MemoryStream();
        await using var session = (IAsyncDisposable)ctor.Invoke([stream, null, TimeSpan.Zero, 1, 1, diagnostics, null, false, 0L]);
        var subscriptions = (VlcEventSubscriptions)type.GetField("_playerEvents", members)!.GetValue(session)!;
        EventHandler<EventArgs> Callback(string name) => type.GetMethod(name, members)!.CreateDelegate<EventHandler<EventArgs>>(session);
        type.GetField("_root", members)!.SetValue(session, GCHandle.Alloc(session));
        subscriptions.Attach(error.Add, error.Remove, Callback("OnError"));
        subscriptions.Attach(end.Add, end.Remove, Callback("OnEnd"));

        if (outcome == "partial start")
        {
            Assert.Throws<InvalidOperationException>(() => subscriptions.Attach<MediaPlayerLengthChangedEventArgs>(
                _ => throw new InvalidOperationException("Synthetic attach failure"), length.Remove, (_, _) => { }));
            return (new WeakReference(session), null);
        }
        if (observeLength)
            subscriptions.Attach<MediaPlayerLengthChangedEventArgs>(length.Add, length.Remove, (_, _) => GC.KeepAlive(session));

        VideoPosterDecoder.Frame? frame = outcome == "invalid clip" ? null : new(new byte[4], 1, 1, 4);
        type.GetField("_last", members)!.SetValue(session, frame);
        var completion = (TaskCompletionSource<VideoPosterDecoder.Frame>)type.GetField("_frame", members)!.GetValue(session)!;
        switch (outcome)
        {
            case "end":
                end.Raise(EventArgs.Empty);
                Assert.Same(frame, await completion.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                break;
            case "cancel":
                using (var cancellation = new CancellationTokenSource())
                {
                    Task waiting = completion.Task.WaitAsync(cancellation.Token);
                    cancellation.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
                }
                break;
            case "error":
                error.Raise(EventArgs.Empty);
                await Assert.ThrowsAsync<InvalidDataException>(() => completion.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                break;
            case "invalid clip":
                end.Raise(EventArgs.Empty);
                await Assert.ThrowsAsync<InvalidDataException>(() => completion.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                break;
        }

        await session.DisposeAsync(); // The await using later repeats disposal of the same session.
        return (new WeakReference(session), frame == null ? null : new WeakReference(frame.Pixels));
    }
}

internal sealed class CountedVlcEvent<TEventArgs> where TEventArgs : EventArgs
{
    private EventHandler<TEventArgs>? _handler;
    private int _adds, _removes;

    internal void Add(EventHandler<TEventArgs> handler)
    {
        Assert.Null(_handler);
        _handler = handler;
        _adds++;
    }

    internal void Remove(EventHandler<TEventArgs> handler)
    {
        Assert.Same(_handler, handler);
        _handler = null;
        _removes++;
    }

    internal void Raise(TEventArgs args) => _handler!(this, args);

    internal void AssertBalanced(int expected)
    {
        Assert.Equal(expected, _adds);
        Assert.Equal(expected, _removes);
        Assert.Null(_handler);
    }
}
