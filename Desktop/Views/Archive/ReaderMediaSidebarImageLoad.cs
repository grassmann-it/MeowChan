using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

// A result owns one bitmap lease until the current request hands it to the view. A stale result gives that lease back, even if its
// producer ignored cancellation. The decoder/cache and their size limits remain the host's; this owns only presentation lifetime.
internal abstract record ReaderMediaSidebarContent
{
    internal sealed record Picture(Bitmap Bitmap, Action<Bitmap> Release, bool Playable, PixelSize? Source = null,
        GalleryEntry? Gif = null) : ReaderMediaSidebarContent;
    internal sealed record Unavailable(string TextKey, string? Message = null) : ReaderMediaSidebarContent;
}

/// <summary>
/// One request's presentation, shared by the reader sidebar and Media panel. Its loading timer ends when this medium is answered, not
/// when neighbour preloads finish. Every callback belongs to this request; an old completion or queued timer cannot change the next one.
/// UI thread only, including continuations of <see cref="RunAsync"/>.
/// </summary>
internal sealed class ReaderMediaSidebarImageLoad
{
    private readonly ReaderMediaSidebar _view;
    private readonly string _key;
    private readonly ReaderMediaLoadTicket _ticket;
    private readonly GalleryFitPreferences _fit;
    private readonly Func<bool> _available;
    private readonly CancellationToken _token;
    private DispatcherTimer? _placeholder;
    private bool _finished;

    internal ReaderMediaSidebarImageLoad(ReaderMediaSidebar view, string key, ReaderMediaLoadTicket ticket,
        GalleryFitPreferences fit, Func<bool> available, CancellationToken token)
    {
        _view = view;
        _key = key;
        _ticket = ticket;
        _fit = fit;
        _available = available;
        _token = token;
    }

    private bool Current => _available() && _view.Load.IsCurrent(_ticket.Request);

    // The timer and deterministic delayed-completion tests use the same callback. It never clears a ready same-medium preview.
    internal void ShowLoading()
    {
        if (!_finished && Current && !_token.IsCancellationRequested)
            _view.ShowLoading(_view.Load.LoadingLook(_ticket.Request), Texts.T("reader.sidebar.loading"));
    }

    private void Finish()
    {
        _finished = true;
        _placeholder?.Stop();
        _view.Load.Finished(_ticket.Request);
    }

    private void Unavailable(string textKey, bool keepPicture = true, string? message = null)
    {
        if (!Current) return;
        Finish();
        // Resolution, decoding and poster failures all obey the same rule: keep a valid preview of THIS medium, never another post's.
        if (!keepPicture || !string.Equals(_view.Load.ShownKey, _key, StringComparison.Ordinal))
            _view.ShowPlaceholder(message ?? Texts.T(textKey));
    }

    internal async Task<ReaderMediaSidebarContent.Picture> ReadImageAsync(GalleryEntry entry, GalleryDecodeRequest.Fit target,
        CancellationToken token, Action<bool>? verificationChanged = null,
        Func<GalleryEntry, GalleryDecodeRequest, CancellationToken, Task<(Bitmap Bitmap, GalleryImageInfo Info)>>? decodeForTests = null, ThumbnailDecodeGate? gate = null)
    {
        bool verified = false;
        int maximumPixels = _fit.PreviewMaximumPixels;
        try
        {
            (Bitmap bitmap, GalleryImageInfo info) = decodeForTests != null
                ? await decodeForTests(entry, target, token)
                : await GalleryImageCache.DecodeThrough(GalleryImageCache.Shared,
                    (saved, request, ct) => gate == null ? Decode(saved, request, ct)
                        : gate.RunAsync(ThumbnailDecodePriority.Image, () => Decode(saved, request, ct), ct),
                    entry, target, token);
            // A cache hit proves the requested occurrence. Apply the sidebar's setting to cached images too.
            verified = true;
            if (info.Pixels > maximumPixels)
            {
                GalleryImageCache.Shared.Release(bitmap);
                throw new GalleryPreviewTooLargeException();
            }
            bool gif = string.Equals(info.Format, "GIF", StringComparison.OrdinalIgnoreCase);
            return new(bitmap, GalleryImageCache.Shared.Release, info.StillFrame && !gif,
                new PixelSize(info.Width, info.Height), gif ? entry : null);
        }
        finally
        {
            if (Current && !token.IsCancellationRequested)
            {
                _view.SetImageVerification(verified, verified ? entry : null);
                verificationChanged?.Invoke(verified);
            }
        }

        Task<(Bitmap, GalleryImageInfo)> Decode(GalleryEntry saved, GalleryDecodeRequest request, CancellationToken ct) =>
            GalleryImageDecoder.DecodePreviewAsync(saved, request, maximumPixels, () => verified = true, ct);
    }

    internal async Task RunAsync(Func<CancellationToken, Task<ReaderMediaSidebarContent>> load,
        Action<ReaderMediaSidebarContent.Picture>? presented = null, Func<Task>? preload = null,
        Func<CancellationToken, Task<bool>>? authorizePicture = null)
    {
        if (!Current) return;
        if (!_ticket.SameMedium)
        {
            // The header now describes the new medium. An older picture must not masquerade as it, even during the placeholder delay.
            if (_view.Load.HasPicture) ShowLoading();
            _placeholder = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ReaderMediaSidebarRules.PlaceholderDelayMs) };
            _placeholder.Tick += (_, _) => { _placeholder.Stop(); ShowLoading(); };
            _placeholder.Start();
        }
        bool shown = false;
        bool keepPicture = true;
        try
        {
            ReaderMediaSidebarContent content = await load(_token);
            if (content is ReaderMediaSidebarContent.Picture picture)
            {
                bool handedOff = false;
                try
                {
                    if (authorizePicture != null && Current && !_token.IsCancellationRequested)
                    {
                        keepPicture = false;
                        keepPicture = await authorizePicture(_token) && Current && !_token.IsCancellationRequested;
                    }
                    if (!keepPicture || !Current || _token.IsCancellationRequested)
                    {
                        Unavailable("reader.sidebar.unavailable", keepPicture);
                        return;
                    }
                    Finish();
                    handedOff = true;
                    _view.ShowPicture(picture.Bitmap, picture.Release, picture.Playable,
                        picture.Source is { } source ? ReaderMediaSidebarRules.MaximumDisplay(source.Width, _fit) : double.PositiveInfinity,
                        picture.Source is { } size ? ReaderMediaSidebarRules.MaximumDisplay(size.Height, _fit) : double.PositiveInfinity,
                        _key, picture.Source, picture.Gif);
                    presented?.Invoke(picture);
                    shown = true;
                }
                finally { if (!handedOff) picture.Release(picture.Bitmap); }
            }
            else if (content is ReaderMediaSidebarContent.Unavailable missing) Unavailable(missing.TextKey, message: missing.Message);
        }
        catch (GalleryPreviewTooLargeException) { Unavailable("archive.tooLarge", keepPicture: false); }
        catch (OperationCanceledException) { Unavailable("reader.sidebar.unavailable", keepPicture); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Serilog.Log.Warning(error, "Showing a media sidebar item failed");
            Unavailable("reader.sidebar.unavailable", keepPicture);
        }
        finally { _placeholder?.Stop(); }

        // Presentation is already complete. Neighbour work may be slow, cancelled or fail; none of it owns the shown image or loader.
        if (shown && Current && !_token.IsCancellationRequested && preload != null)
        {
            try { await preload(); }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is not OutOfMemoryException)
            { Serilog.Log.Debug(error, "The media sidebar's neighbours could not be preloaded"); }
        }
    }
}
