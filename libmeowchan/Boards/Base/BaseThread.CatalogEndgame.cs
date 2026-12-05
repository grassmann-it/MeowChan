using System;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Interfaces;

namespace MeowChan.Boards.Base;

public abstract partial class BaseThread
{
    private readonly object _endgameGate = new();
    private ThreadEndgame? _endgame;
    private TaskCompletionSource _endgameChanged = NewCatalogSignal();

    private static TaskCompletionSource NewCatalogSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal void ObserveEndgame(ThreadEndgame? observation)
    {
        lock (_endgameGate)
        {
            ThreadEndgame? previous = _endgame;
            if (previous == observation) return;
            Volatile.Write(ref _endgame, observation);
            if ((previous == null) != (observation == null))
            {
                TaskCompletionSource changed = _endgameChanged;
                _endgameChanged = NewCatalogSignal();
                changed.TrySetResult();
            }
        }
        OnPropertyChanged();
    }

    internal bool IsInCatalogEndgame => Volatile.Read(ref _endgame) != null
        && _sourceState == ThreadSourceState.Active && _activity is not (ThreadActivity.SourceUnavailable or ThreadActivity.Stopped);

    // Re-evaluate only a normal, successful wait. A change to the catalog evidence is not
    // an explicit check: the elapsed portion, provider floor, and provider's delay still apply.
    private async Task WaitWithCatalogEndgameAsync(DownloadQueue queue, TimeSpan adaptiveInterval,
        TimeSpan providerMinimum, CancellationToken token)
    {
        TimeProvider clock = queue.Clock;
        long started = clock.GetTimestamp();
        while (true)
        {
            Task changed;
            bool endgame;
            lock (_endgameGate)
            {
                changed = _endgameChanged.Task;
                endgame = _endgame != null;
            }
            TimeSpan interval = endgame && queue.AdaptiveRecheck is { } settings ? settings.Minimum : adaptiveInterval;
            if (interval < providerMinimum) interval = providerMinimum;
            TimeSpan remaining = interval - clock.GetElapsedTime(started);
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
            SetNextCheck(queue.UtcNow + remaining);

            using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task delay = WaitForNextCheckAsync(remaining, waiting.Token);
            if (await Task.WhenAny(changed, delay).ConfigureAwait(false) == delay)
            {
                await delay.ConfigureAwait(false);
                if (!changed.IsCompleted) return;
                continue;
            }

            waiting.Cancel();
            try { await delay.ConfigureAwait(false); }
            catch (OperationCanceledException) when (waiting.IsCancellationRequested) { }
            token.ThrowIfCancellationRequested();
        }
    }
}
