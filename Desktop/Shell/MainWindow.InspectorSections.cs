using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public partial class MainWindow
{
    private void ConfigureInspectorSections(ReaderMediaSidebar view, bool posts)
    {
        view.ReadTagDockPreferences = () => _session.Config.TagDock;
        view.ConfigureStageSections(posts ? _config.DownloadPostSections : _config.DownloadMediaSections, preferences =>
            OpenActions.Start(() => _session.SaveViewPreferencesAsync(config =>
            {
                if (posts) config.DownloadPostSections = preferences;
                else config.DownloadMediaSections = preferences;
            }), "downloads.media.sections"));
    }

    private (bool Known, string? Color) PublishedSectionLabel(FavoriteAssetKey key)
    {
        try { return (true, _session.GetMediaLabel(key)); }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or ObjectDisposedException)
        { return (false, null); }
    }

    private void RefreshInspectorTags()
    {
        PresentInspectorStageBar();
        UpdateInspectorStagePost(refresh: true);
        if (InspectorMediaStage is { } stage && _inspectorStagedEntry is { } staged && InspectorStageIsCurrent(staged))
            PresentInspectorTags(stage, staged, () => InspectorStageIsCurrent(staged));
        RefreshInspectorSplitRateAndTag();
        if (InspectorSplitCurrent is { } post && InspectorSplitIsCurrent(post))
            PresentInspectorTags(InspectorSplitMedia, post, () => InspectorSplitIsCurrent(post));
    }

    private void PresentInspectorTags(ReaderMediaSidebar view, GalleryEntry entry, Func<bool> current)
    {
        MediaTagSubject? subject = MediaTagSubjects.Of(entry);
        view.SetTags(subject == null ? null : _session.GetPublishedPrivateTagSnapshot().Snapshot?.TagsOf(subject)
            .Select(tag => tag.Name.Display).ToArray(), null);
        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        var (known, color) = PublishedSectionLabel(key);
        view.SetSectionTagTarget(current, known ? color : null);
    }

    private void PresentInspectorSections(ReaderMediaSidebar view, MediaInfoSection? postSection, GalleryEntry entry, Func<bool> current)
    {
        PresentInspectorTags(view, entry, current);
        view.SetSectionExposureCallback(exposed =>
        {
            if (postSection == null) return;
            if (!exposed || entry.Post is not { } post || !current())
            {
                postSection.Clear();
                return;
            }
            string body = InspectorPostProjection.VisibleText(post.Html, ReaderSettingsPreferences.Spoilers(_config));
            string? threadTitle = _inspectorPostResult is { } loaded && loaded.Thread.Summary.Id == entry.Key.Thread
                ? loaded.Thread.Summary.Title : null;
            bool hasReplies = CachedInspectorReplyRows(entry, post).Any();
            bool autoReady = hasReplies || MediaStagePostSection.HasAutomaticBodyText(body, entry.Key.Thread.Board, threadTitle, post.PostId, post.Subject);
            postSection.Present(() =>
            {
                string currentBody = InspectorPostProjection.VisibleText(post.Html, ReaderSettingsPreferences.Spoilers(_config));
                StackPanel content = new();
                Button number = new() { Content = "#" + post.PostId, Classes = { "link" } };
                number.Click += (_, _) =>
                {
                    if (current() && view.CanExposeStageSections)
                        OpenActions.Start(() => RunInspectorPostActionAsync(InspectorPreviewAction.Reader, post.PostId, entry, number),
                            "downloads.media.sections.post");
                };
                content.Children.Add(number);
                content.Children.Add(new TextBlock { Text = currentBody, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-post-body" } });
                if (CachedInspectorReplies(entry, post, postSection, () => current() && view.CanExposeStageSections) is { } replies)
                    content.Children.Add(replies);
                return content;
            }, "#" + post.PostId, autoReady: autoReady);
        });
    }

    private IEnumerable<InspectorRecentPost> CachedInspectorReplyRows(GalleryEntry entry, CapturedPost post)
    {
        if (_inspectorPostResult is not { } loaded || loaded.Stamp != _inspectorPostStamp
            || loaded.Thread.Summary.Id != entry.Key.Thread || loaded.Stamp.Spoilers != ReaderSettingsPreferences.Spoilers(_config))
            return [];
        ArchivePostId target = new(entry.Key.Thread, post.PostId);
        return loaded.Projection.Recent.Where(row =>
        {
            int index = loaded.Thread.FindPostIndex(row.Id);
            return index >= 0 && InspectorPostProjection.IsShown(loaded.Verdicts, index)
                && ArchiveQuoteParser.Parse(entry.Key.Thread, entry.ThreadUrl, loaded.Thread.Posts[index])
                    .Any(quote => !quote.IsExternal && quote.Target == target);
        });
    }

    private Control? CachedInspectorReplies(GalleryEntry entry, CapturedPost post, MediaInfoSection postSection, Func<bool> current)
    {
        InspectorRecentPost[] rows = CachedInspectorReplyRows(entry, post).ToArray();
        if (rows.Length == 0) return null;
        InspectorRecentPostList list = new() { MaxHeight = 320, CompactReplies = true, Classes = { "inspector-recent-posts" } };
        list.SetPosts(rows);
        list.ExtentChanged += () =>
        {
            list.InvalidateMeasure();
            if (postSection.Expanded) postSection.InvalidateBodyMeasure();
        };
        list.OpenRequested += (reply, origin) =>
        {
            if (current())
                OpenActions.Start(() => RunInspectorPostActionAsync(InspectorPreviewAction.Reader, reply.Id, null, origin),
                    "downloads.media.sections.reply");
        };
        return new StackPanel
        {
            Children =
            {
                new TextBlock { Text = Texts.Count("media.post.replyCount", rows.Length), Classes = { "workspace-meta" } },
                list
            }
        };
    }
}
