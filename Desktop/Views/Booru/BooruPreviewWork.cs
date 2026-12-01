using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using MeowChan.Diagnostics;

namespace MeowChan.Desktop.Booru;

/// <summary>Bounds background thumbnail decoding and transfers ownership on the originating dispatcher.</summary>
internal static class BooruPreviewWork
{
    private static readonly SemaphoreSlim DecodeSlot = new(1, 1);

    internal static async Task RunAsync<T>(Dispatcher dispatcher, string phase,
        Func<T> decode, Func<T, bool> publish, Action<T> release, CancellationToken token)
    {
        try
        {
            await DecodeSlot.WaitAsync(token).ConfigureAwait(false);
            T decoded;
            try
            {
                decoded = await Task.Run(() =>
                {
                    using var measurement = PerformanceDiagnostics.Measure(phase);
                    return decode();
                }, token).ConfigureAwait(false);
            }
            finally { DecodeSlot.Release(); }

            bool adopted = false;
            try
            {
                await dispatcher.InvokeAsync(() =>
                {
                    adopted = publish(decoded);
                    if (adopted) PerformanceDiagnostics.Record(phase, "published");
                }, DispatcherPriority.Background, token);
            }
            finally
            {
                if (!adopted)
                {
                    release(decoded);
                    PerformanceDiagnostics.Record(phase, "discarded");
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            PerformanceDiagnostics.Record(phase, "cancelled");
        }
    }

    internal static void Cancel(ref CancellationTokenSource? source)
    {
        CancellationTokenSource? previous = source;
        source = null;
        previous?.Cancel();
        previous?.Dispose();
    }
}
