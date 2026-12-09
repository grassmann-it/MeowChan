using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginHost.Http;

namespace MeowChan.Desktop.Booru;

// The inline gallery asks the same preview port for the sample of the open post, if that port can deliver samples (the production one does).
internal sealed partial class BooruSearchModel
{
    /// <summary>The sample source of the gallery; null when the preview port has none (the gallery then shows the preview only).</summary>
    internal IBooruSamplePort? Samples => BindingFor(View)?.Previews as IBooruSamplePort;

    internal bool IsPlaybackCurrent(BooruResultTarget target)
    {
        lock (_gate)
            return VisibleResultRow(target)?.Post.Playback is { } media
                && BindingFor(_view)?.Previews is IBooruPlaybackPort
                && AllowedPost(target.Post)?.Playback == media;
    }

    internal async Task<BooruPlaybackDownload> LoadPlaybackAsync(BooruResultTarget target, long autoplayBytes,
        bool manual, long? confirmedLength, CancellationToken cancellationToken)
    {
        IBooruPlaybackPort? port;
        lock (_gate)
            port = IsPlaybackCurrent(target) ? BindingFor(_view)?.Previews as IBooruPlaybackPort : null;
        if (port is null) return default;

        BooruPlaybackDownload result = await port.LoadPlaybackAsync(target.Post, autoplayBytes, manual, confirmedLength,
            cancellationToken).ConfigureAwait(false);
        lock (_gate)
            if (!cancellationToken.IsCancellationRequested && IsPlaybackCurrent(target)
                && ReferenceEquals(port, BindingFor(_view)?.Previews)) return result;
        result.File?.Dispose();
        return default;
    }
}
