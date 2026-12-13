using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class TaggingPage
{
    private MediaStagePostSection? _taggingPost;
    private (TagQueueKey Key, ArchivePostId Post, MediaPostReadingOptions Options)? _taggingPostTarget;
    private CancellationTokenSource? _taggingPostRead;

    private MediaStagePostSection CreateTaggingPostSection(ReaderMediaSidebar panel)
    {
        bool Allows(ResourceId thread) => AllowsThreadTitle?.Invoke(thread) == true;
        MediaPostReader reader = new(_host.OpenArchiveReaderAsync, OpenPanelManifestAsync, Allows);
        MediaPostRepliesView replies = new(includeOpening: true)
        {
            Reader = reader, Options = () => ReadThreadTitleOptions?.Invoke(),
            AllowsMedia = entry => Allows(entry.Key.Thread),
            Loaded = () => _taggingPost?.OnRepliesLoaded(),
            ReadRequested = capture =>
            {
                if (_panelRow is { } row && row.Item.Thread == capture.Thread.Summary.Id && ShowInThread is { } show)
                    OpenActions.Start(() => show(row.Item), "tagging.sidebar.readPost");
            }
        };
        MediaStagePostSection post = _taggingPost = new(panel, replies);
        post.ExpandedChanged = _ => UpdateTaggingPostRead();
        post.Read.Click += (_, _) =>
        {
            if (_panelRow is { } row && Current() && ShowInThread is { } show)
                OpenActions.Start(() => show(row.Item), "tagging.sidebar.readPost");
        };
        panel.SetSectionExposureCallback(exposed =>
        {
            if (exposed) RefreshTaggingPost(panel);
            else ClearTaggingPost();
        });
        return post;

        bool Current() => panel.CanExposeStageSections && _taggingPostTarget is { } target
            && _panelRow?.Key == target.Key && (PendingPanelCursorKey ?? target.Key) == target.Key && Allows(target.Post.Thread);
    }

    private void ClearTaggingPost()
    {
        _taggingPostRead?.Cancel();
        _taggingPostRead = null;
        _taggingPostTarget = null;
        _taggingPost?.Clear();
    }

    private void RefreshTaggingPost(ReaderMediaSidebar panel)
    {
        if (_taggingPost is not { } dock || !panel.CanExposeStageSections || panel.IsBottomDock
            || _panelRow is not { } row || (PendingPanelCursorKey ?? row.Key) != row.Key
            || ReadThreadTitleOptions?.Invoke() is not { } options || AllowsThreadTitle?.Invoke(row.Item.Thread) != true
            || EntryOf(row.Item) is not { SourceKind: MediaSourceKind.Imageboard, PostId: { } id } entry)
        {
            ClearTaggingPost();
            return;
        }
        // Queue entries carry the saved post identity. The archive read establishes whether its capture exists.
        var target = (row.Key, Post: new ArchivePostId(entry.Thread, id), Options: options);
        if (_taggingPostTarget == target) return;
        ClearTaggingPost();
        _taggingPostTarget = target;
        if (dock.Replies.Reader is not { } reader) return;
        var request = _taggingPostRead = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        OpenActions.Start(async () =>
        {
            try
            {
                CancellationToken token = request.Token;
                await Task.Delay(MediaPostRepliesView.FollowDelayMs, token);
                var (count, body, capture) = await Task.Run(() => reader.SummaryAsync(target.Post, options, token), token);
                if (token.IsCancellationRequested || _taggingPostTarget != target || _panelRow?.Key != target.Key
                    || (PendingPanelCursorKey ?? target.Key) != target.Key || !panel.CanExposeStageSections
                    || AllowsThreadTitle?.Invoke(entry.Thread) != true || capture == null) return;
                dock.Describe(id);
                dock.SetSummary(count);
                dock.PresentAutomaticText(panel.UsingAutomaticSections, body, capture);
                UpdateTaggingPostRead();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (!request.IsCancellationRequested) Serilog.Log.Debug(error, "Could not read the tagging sidebar post.");
            }
            finally
            {
                if (ReferenceEquals(_taggingPostRead, request)) _taggingPostRead = null;
                request.Dispose();
            }
        }, "tagging.sidebar.postSummary");
    }

    private void UpdateTaggingPostRead()
    {
        if (_taggingPost is not { HasPost: true } dock || _taggingPostTarget is not { } target
            || _taggingPanel?.CanExposeStageSections != true) return;
        MediaTagDockPreferences preferences = _host.Config.TagDock;
        dock.UpdateReading(target.Post, _taggingPanel.UsingAutomaticSections, preferences.FillFreeSpace ? preferences : null);
    }
}
