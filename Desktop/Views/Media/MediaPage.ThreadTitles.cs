using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly ThreadTitleLookup _threadTitles;
    private CancellationTokenSource? _panelTitleRequest;
    private MediaLibraryEntry? _panelTitleEntry;
    private string? _panelThreadTitle;

    private async Task<string?> ReadMediaThreadTitleAsync(MediaLibraryEntry entry, CancellationToken token)
    {
        if (!AllowsPanelPostThread(entry.Thread)) return null;
        MediaPostReadingOptions? options = PanelPostOptions();
        string? title = await _threadTitles.ReadAsync(entry, options, token);
        return options == PanelPostOptions() && AllowsPanelPostThread(entry.Thread) ? title : null;
    }

    private void ResetPanelThreadTitle()
    {
        _panelTitleRequest?.Cancel();
        _panelTitleRequest = null;
        _panelTitleEntry = null;
        _panelThreadTitle = null;
    }

    private void RefreshMediaThreadTitles()
    {
        ResetPanelThreadTitle();
        if (_panel is { } panel && _panelRow is { } row && CanRunPanel && !_panelObscured)
            DescribePanelThread(panel, PanelEntry(row));
        foreach (Control container in _grid.GetRealizedContainers())
            if (container is ContentControl { Presenter.Child: MediaLibraryTileView tile }) tile.RefreshThreadTitle();
        _occurrences?.RefreshThreadTitles();
    }

    private void DescribePanelThread(ReaderMediaSidebar panel, MediaLibraryEntry entry)
    {
        if (_panelTitleEntry != entry)
        {
            ResetPanelThreadTitle();
            _panelTitleEntry = entry;
            if (entry.SourceKind == MediaSourceKind.Imageboard && string.IsNullOrWhiteSpace(entry.ThreadTitle))
            {
                OpenActions.Start(async () =>
                {
                    using var request = _panelTitleRequest = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
                    try
                    {
                        string? title = await ReadMediaThreadTitleAsync(entry, request.Token);
                        if (request.IsCancellationRequested || !CanRunPanel || _panelObscured || _panel != panel
                            || _panelRow is not { } current || entry != PanelEntry(current) || !AllowsPanelPostThread(entry.Thread)) return;
                        _panelThreadTitle = title;
                        if (panel.IsLocalPictureExposed)
                            panel.DescribeMediaHeader(ThreadTitlePresentation.MediaHeader(entry, title));
                        RefreshPanelPost();
                    }
                    catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        if (!request.IsCancellationRequested) Serilog.Log.Debug(error, "Could not read the media sidebar thread title.");
                    }
                    finally
                    {
                        if (ReferenceEquals(_panelTitleRequest, request)) _panelTitleRequest = null;
                    }
                }, "media.sidebar.threadTitle");
            }
        }
        panel.DescribeMediaHeader(panel.IsLocalPictureExposed ? ThreadTitlePresentation.MediaHeader(entry, _panelThreadTitle) : null);
    }
}
