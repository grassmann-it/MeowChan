using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace MeowChan.Desktop;

/// <summary>Loads a title for a mounted row and discards results from recycled or hidden rows.</summary>
[SuppressMessage("Design", "CA1001", Justification = "The view cancels on detach. The asynchronous read owns and disposes its source.")]
internal sealed class ThreadTitleSlot
{
    private bool _visible;
    private CancellationTokenSource? _request;
    private Func<CancellationToken, Task<string?>>? _read;
    private readonly Action<string?> _present;

    internal ThreadTitleSlot(Control owner, Action<string?> present)
        : this(present)
    {
        ThumbnailViewport.Track(owner, SetVisible, resumeAfterInput: true);
    }

    internal ThreadTitleSlot(Action<string?> present) => _present = present;

    internal void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        Restart();
    }

    internal void Bind(Func<CancellationToken, Task<string?>>? read)
    {
        _read = read;
        Restart();
    }

    internal void Restart()
    {
        _request?.Cancel();
        _request = null;
        _present(null);
        if (!_visible || _read is not { } read) return;
        OpenActions.Start(async () =>
        {
            using var request = _request = new CancellationTokenSource();
            try
            {
                string? title = await read(request.Token);
                if (!request.IsCancellationRequested && title != null) _present(title);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (!request.IsCancellationRequested) Serilog.Log.Debug(error, "Could not read the thread title.");
            }
            finally
            {
                if (ReferenceEquals(_request, request)) _request = null;
            }
        }, "thread.title");
    }
}
