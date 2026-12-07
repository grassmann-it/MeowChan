using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace MeowChan.Desktop.Booru;

/// <summary>Bounds background thumbnail decoding and transfers ownership on the originating dispatcher.</summary>
internal static class BooruPreviewWork
{
    private static readonly SemaphoreSlim DecodeSlot = new(1, 1);
    private static int _pending, _inFlight;
    internal static (int Waiting, int InFlight) Usage => (Volatile.Read(ref _pending), Volatile.Read(ref _inFlight));

    internal static async Task RunAsync<T>(Dispatcher dispatcher,
        Func<T> decode, Func<T, bool> publish, Action<T> release, CancellationToken token)
    {
        try
        {
            Interlocked.Increment(ref _pending);
            try { await DecodeSlot.WaitAsync(token).ConfigureAwait(false); }
            finally { Interlocked.Decrement(ref _pending); }
            Interlocked.Increment(ref _inFlight);
            try
            {
                T decoded = await Task.Run(decode, token).ConfigureAwait(false);
                bool adopted = false;
                try { await dispatcher.InvokeAsync(() => adopted = publish(decoded), DispatcherPriority.Background, token); }
                finally { if (!adopted) release(decoded); }
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
                DecodeSlot.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    internal static void Cancel(ref CancellationTokenSource? source)
    {
        CancellationTokenSource? previous = source;
        source = null;
        previous?.Cancel();
        previous?.Dispose();
    }
}
