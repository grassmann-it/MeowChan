using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class TaggingPage
{
    private readonly ThreadTitleLookup _taggingThreadTitles;
    [SuppressMessage("Usage", "CA2213", Justification = "The running title read owns and disposes its source.")]
    private CancellationTokenSource? _taggingPanelTitleRead;
    private (TaggingQueueRow Row, MediaPostReadingOptions? Options)? _taggingPanelTitleTarget;
    private string? _taggingPanelTitle;
    internal Func<MediaPostReadingOptions?>? ReadThreadTitleOptions { get; set; }
    internal Func<ResourceId, bool>? AllowsThreadTitle { get; set; }

    private Task<string?> ReadTaggingThreadTitleAsync(TagQueueItem item, CancellationToken token)
    {
        if (item.ToLibraryEntry().SourceKind != MediaSourceKind.Imageboard
            || AllowsThreadTitle?.Invoke(item.Thread) != true) return Task.FromResult<string?>(null);
        return _taggingThreadTitles.ReadAsync(item.Thread, null, ReadThreadTitleOptions?.Invoke(), token);
    }

    internal void RefreshTaggingThreadTitles()
    {
        ResetTaggingThreadTitle();
        if (_taggingPanel is { } panel && _panelRow is { } row && IsPanelShown)
        {
            DescribeTaggingThreadTitle(panel, row);
            RefreshTaggingPost(panel);
        }
        foreach (Control container in _list.GetRealizedContainers())
            if (container is ContentControl { Presenter.Child: TaggingQueueRowView view }) view.RefreshThreadTitle();
    }

    private void ResetTaggingThreadTitle()
    {
        _taggingPanelTitleRead?.Cancel();
        _taggingPanelTitleTarget = null;
        _taggingPanelTitle = null;
    }

    private void DescribeTaggingThreadTitle(ReaderMediaSidebar panel, TaggingQueueRow row)
    {
        MediaPostReadingOptions? options = ReadThreadTitleOptions?.Invoke();
        if (_taggingPanelTitleTarget != (row, options))
        {
            _taggingPanelTitleRead?.Cancel();
            _taggingPanelTitleTarget = (row, options);
            _taggingPanelTitle = null;
            if (AllowsThreadTitle?.Invoke(row.Item.Thread) == true)
            {
                OpenActions.Start(async () =>
                {
                    using var request = _taggingPanelTitleRead = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    try
                    {
                        string? title = await ReadTaggingThreadTitleAsync(row.Item, request.Token);
                        if (!request.IsCancellationRequested && _panelRow?.Key == row.Key && IsPanelShown
                            && AllowsThreadTitle?.Invoke(row.Item.Thread) == true)
                        {
                            _taggingPanelTitle = title;
                            PresentTaggingSource(panel, TaggingQueueView.SourceText(row.Item, title));
                        }
                    }
                    catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        if (!request.IsCancellationRequested) Serilog.Log.Debug(error, "Could not read the tagging sidebar thread title.");
                    }
                    finally
                    {
                        if (ReferenceEquals(_taggingPanelTitleRead, request)) _taggingPanelTitleRead = null;
                    }
                }, "tagging.sidebar.threadTitle");
            }
        }
        PresentTaggingSource(panel, TaggingQueueView.SourceText(row.Item, _taggingPanelTitle));
    }

    internal static void PresentTaggingSource(ReaderMediaSidebar panel, string source)
    {
        panel.DescribeMediaHeader(source);
        panel.SetSourceLocation(source);
    }
}
