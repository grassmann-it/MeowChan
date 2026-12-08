using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;

namespace MeowChan.Desktop;

/// <summary>Publishes only the current read, after the notice delay if it failed.</summary>
internal sealed class MediaDetailsRead
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private CancellationTokenSource? _request;

    internal void Cancel()
    {
        CancellationTokenSource? request = _request;
        _request = null;
        request?.Cancel();
    }

    internal Task RunAsync<T>(Func<CancellationToken, Task<T>> read, Func<T, bool> available,
        Action<T?> present, int failureDelayMs, CancellationToken lifetime = default,
        DispatcherPriority? presentationPriority = null) where T : class =>
        PublishAsync(token => ReadAsync(read, token), available, present, failureDelayMs, lifetime, presentationPriority);

    // Combined reads keep each result and timeout independently, but publish them together.
    internal async Task PublishAsync<T>(Func<CancellationToken, Task<T?>> read, Func<T, bool> available,
        Action<T?> present, int failureDelayMs, CancellationToken lifetime,
        DispatcherPriority? presentationPriority = null) where T : class
    {
        Cancel();
        using CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _request = request;
        CancellationToken token = request.Token;
        try
        {
            T? result = await read(token);
            if (result == null || !available(result))
                await Task.Delay(Math.Clamp(failureDelayMs, Config.MediaUnavailableDelayMsMinimum, Config.MediaUnavailableDelayMsMaximum), token);
            token.ThrowIfCancellationRequested();
            if (presentationPriority is { } priority)
                await Dispatcher.UIThread.InvokeAsync(() => present(result), priority, token);
            else present(result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_request, request)) _request = null;
        }
    }

    internal static async Task<T?> ReadAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken token) where T : class
    {
        using CancellationTokenSource work = CancellationTokenSource.CreateLinkedTokenSource(token);
        work.CancelAfter(Timeout);
        CancellationToken readToken = work.Token;
        Task<T> reading = Task.Run(() => read(readToken), readToken);
        try { return await reading.WaitAsync(readToken).ConfigureAwait(false); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            token.ThrowIfCancellationRequested();
            Serilog.Log.Debug(error, "Media information could not be read");
            return null;
        }
        finally
        {
            // A synchronous provider may finish after timeout. Observe a late failure as well.
            _ = reading.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}
