using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Storage;

namespace MeowChan;

public partial class MainWindow
{
    private const int InspectorOpeningThumbnailSize = 64;
    private const int InspectorExpandedTextMaxHeight = 144;
    private readonly record struct InspectorPostStamp(InspectorThreadStamp Media, int Limit, ReaderDateStyle DateStyle, ReaderSpoilerMode Spoilers, string Language, bool MediaOnly, bool HideMedia);
    private sealed record InspectorPostRead(ArchivedThreadView Thread, InspectorPostProjection Projection,
        ReaderPostVerdict[]? Verdicts, GalleryEntry? Thumbnail);

    private InspectorPostStamp? _inspectorPostStamp;
    private InspectorPostRead? _inspectorPostResult;
    private CancellationTokenSource? _inspectorPostRead;
    private CancellationTokenSource? _inspectorOpeningGalleryRequest;
    private string? _inspectorPostNoticeKey;

    private void InitializeInspectorPosts(ThumbnailDecodeGate gate)
    {
        InspectorOpeningMedia.UseDecodeGate(gate);
        InspectorOpeningMedia.SetTileSize(InspectorOpeningThumbnailSize);
        InspectorOpeningMedia.Width = InspectorOpeningMedia.Height = InspectorOpeningThumbnailSize + 4;
        InspectorOpeningMedia.OpenRequested += OpenInspectorOpeningMedia;
        InspectorPostCount.Minimum = Config.InspectorPostLimitMinimum;
        InspectorPostCount.Maximum = Config.InspectorPostLimitMaximum;
        ReaderBodyTextBlock.SetFoldThresholdLines(InspectorPostText, ReaderDisplayLimits.FoldLinesMinimum);
        InspectorPostText.QuoteInvoked += OnInspectorQuoteInvoked;
        InspectorPostText.LinkInvoked += OnInspectorLinkInvoked;
        InspectorRecentList.AddHandler(KeyDownEvent, OnInspectorRecentKey, RoutingStrategies.Tunnel);
        InspectorRecentList.Tapped += OnInspectorRecentTapped;
    }

    private void LocalizeInspectorPosts()
    {
        AutomationProperties.SetName(InspectorRecentList, Texts.T("detail.recentPosts"));
        AutomationProperties.SetName(InspectorOpeningMedia, Texts.T("detail.openingMedia"));
        InspectorOpeningMedia.RefreshTileNames();
        SetInspectorPostNotice(_inspectorPostNoticeKey);
    }

    private void RefreshInspectorPosts(InspectorThreadStamp media, CompiledPostFilters filters)
    {
        InspectorPostStamp stamp = new(media, _config.InspectorPostLimit,
            ReaderSettingsPreferences.DateStyle(_config), ReaderSettingsPreferences.Spoilers(_config), Texts.Language,
            _archivePage?.ReaderView.MediaOnly == true, _archivePage?.ReaderView.HideMedia == true);
        if (_inspectorPostStamp == stamp)
        {
            InspectorOpeningMedia.SetDecodePaused(false);
            return;
        }
        ClearInspectorPosts();
        InspectorOpeningMedia.SetDecodePaused(false);
        _inspectorPostStamp = stamp;
        SetInspectorPostNotice("detail.postsLoading");
        _inspectorPostRead = new CancellationTokenSource();
        _ = LoadInspectorPostsAsync(stamp, filters, _inspectorPostRead.Token);
    }

    private async Task LoadInspectorPostsAsync(InspectorPostStamp stamp, CompiledPostFilters filters, CancellationToken token)
    {
        bool Current() => !token.IsCancellationRequested && CanShowInspectorPreviews() && InspectorPostBody.IsVisible
            && _inspectorPostStamp == stamp && InspectorPostSettingsCurrent(stamp, filters);
        try
        {
            await Task.Delay(InspectorPreviewDebounce, token);
            InspectorPostRead? result = await Task.Run(async () =>
            {
                if (!AllowsInspectorThread(stamp.Media.Thread)) return null;
                await using ArchiveReader reader = await _session.OpenArchiveReaderAsync(token).ConfigureAwait(false);
                ArchivedThreadView? thread = await reader.ReadThreadAsync(stamp.Media.Thread, token).ConfigureAwait(false);
                if (thread == null) return null;
                ReaderPostVerdict[]? verdicts = InspectorPostProjection.Classify(thread, filters, token, stamp.MediaOnly);
                InspectorPostProjection projection = InspectorPostProjection.Build(thread, verdicts, stamp.Limit,
                    stamp.DateStyle, stamp.Spoilers, token);
                GalleryEntry? thumbnail = !stamp.HideMedia && projection.Opening is { Post.Attachments.Count: > 0 } opening
                    ? await ReadInspectorOpeningThumbnailAsync(thread, opening.Post, token).ConfigureAwait(false) : null;
                return new InspectorPostRead(thread, projection, verdicts, thumbnail);
            }, token);
            if (!Current()) return;
            _inspectorPostRead?.Dispose();
            _inspectorPostRead = null;
            _inspectorPostResult = result;
            ApplyInspectorPosts(result, stamp.Spoilers);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!Current()) return;
            _inspectorPostRead?.Dispose();
            _inspectorPostRead = null;
            Serilog.Log.Warning(error, "Could not read Downloads posts for watch {Watch}.", stamp.Media.Watch);
            SetInspectorPostNotice("detail.postsError");
        }
    }

    private static async Task<GalleryEntry?> ReadInspectorOpeningThumbnailAsync(ArchivedThreadView thread,
        CapturedPost opening, CancellationToken token)
    {
        try
        {
            List<MediaAssetSnapshot> manifests = new();
            foreach (string directory in thread.MediaDirectories)
                manifests.Add(await MediaAssetReader.OpenAsync(directory, token).ConfigureAwait(false));
            foreach (CapturedAttachment attachment in opening.Attachments!.Where(ThreadMediaPositions.Includes).OrderBy(item => item.Position))
            {
                token.ThrowIfCancellationRequested();
                if (MediaAttachmentResolver.Resolve(manifests, thread.Summary.Id, opening.PostId, attachment) is not { } match) continue;
                GalleryAssetKey key = new(thread.Summary.Id, match.Snapshot.Directory, match.Asset.AssetId);
                GalleryEntry entry = new(key, match.Snapshot, match.Asset, opening, attachment, !match.Asset.IsCurrent, false)
                {
                    ThreadUrl = thread.Summary.Url,
                    AttachmentResolution = match
                };
                if (entry.Kind == SavedMediaKind.Image) return entry;
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Serilog.Log.Debug(error, "Could not read the opening post thumbnail for {Thread}.", thread.Summary.Id);
        }
        return null;
    }

    private void ApplyInspectorPosts(InspectorPostRead? result, ReaderSpoilerMode spoilers)
    {
        InspectorOpeningPost? opening = result?.Projection.Opening;
        InspectorOpeningPost.IsVisible = opening != null;
        if (opening != null)
        {
            InspectorPostSubject.Text = opening.Post.Subject;
            InspectorPostSubject.IsVisible = !string.IsNullOrWhiteSpace(opening.Post.Subject);
            InspectorPostMetadata.Text = opening.Metadata;
            ToolTip.SetTip(InspectorPostMetadata, opening.PostedFull);
            InspectorPostScroll.IsVisible = opening.Body.Text.Length > 0;
            ReaderBodyTextBlock.SetSpoilerMode(InspectorPostText, spoilers);
            InspectorPostText.Document = opening.Body;
        }
        if (result?.Thumbnail is { } thumbnail)
        {
            InspectorOpeningMedia.SetEntries([thumbnail], 1);
            InspectorOpeningMedia.IsVisible = true;
        }
        InspectorRecentList.ItemsSource = result?.Projection.Recent;
        InspectorRecentPosts.IsVisible = result?.Projection.Recent.Count > 0;

        SetInspectorPostNotice(opening == null
            ? InspectorRecentPosts.IsVisible ? "detail.openingPostUnavailable" : "detail.postsEmpty"
            : null);
        InspectorRecentHeading.Text = InspectorRecentPosts.IsVisible ? Texts.T("detail.recentPosts") : string.Empty;
    }

    private void SetInspectorPostNotice(string? key)
    {
        _inspectorPostNoticeKey = key;
        string text = key == null ? string.Empty : Texts.T(key);
        if (InspectorPostNotice.Text == text) return;
        InspectorPostNotice.IsVisible = key != null;
        InspectorPostNotice.Text = text;
    }

    private void PauseInspectorPosts()
    {
        InspectorOpeningMedia.SetDecodePaused(true);
        CancelInspectorOpeningGallery();
        if (_inspectorPostRead == null) return;
        _inspectorPostRead.Cancel();
        _inspectorPostRead.Dispose();
        _inspectorPostRead = null;
        _inspectorPostStamp = null;
    }

    private void ClearInspectorPosts()
    {
        PauseInspectorPosts();
        if (_inspectorPostStamp == null && _inspectorPostResult == null && _inspectorPostNoticeKey == null) return;
        _inspectorPostStamp = null;
        _inspectorPostResult = null;
        InspectorOpeningPost.IsVisible = false;
        InspectorOpeningMedia.IsVisible = false;
        InspectorOpeningMedia.ClearEntries();
        InspectorPostText.Document = null;
        InspectorPostText.Expanded = InspectorPostText.SpoilersRevealed = false;
        InspectorPostScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        InspectorPostScroll.MaxHeight = double.PositiveInfinity;
        InspectorPostScroll.Offset = default;
        InspectorRecentPosts.IsVisible = false;
        InspectorRecentHeading.Text = string.Empty;
        InspectorRecentList.ItemsSource = null;
        (InspectorRecentList.Scroll as ScrollViewer)?.ScrollToHome();
        SetInspectorPostNotice(null);
    }

    private void OnInspectorPostMoreClick(object? sender, RoutedEventArgs e)
    {
        InspectorPostText.Expanded = !InspectorPostText.Expanded;
        InspectorPostScroll.VerticalScrollBarVisibility = InspectorPostText.Expanded ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        InspectorPostScroll.MaxHeight = InspectorPostText.Expanded ? InspectorExpandedTextMaxHeight : double.PositiveInfinity;
        if (!InspectorPostText.Expanded) InspectorPostScroll.Offset = default;
    }

    private void OnInspectorRecentKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Enter or Key.Space)
            || InspectorRecentList.SelectedItem is not InspectorRecentPost post) return;
        e.Handled = true;
        Control origin = InspectorRecentList.ContainerFromIndex(InspectorRecentList.SelectedIndex) ?? InspectorRecentList;
        OpenActions.Start(() => OpenInspectorPostAsync(post.Id, origin), "inspector.read-post");
    }

    private void OnInspectorRecentTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual visual || visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not
            { DataContext: InspectorRecentPost post } item) return;
        e.Handled = true;
        OpenActions.Start(() => OpenInspectorPostAsync(post.Id, item), "inspector.read-post");
    }

    private bool CanActivateInspectorPost(InspectorPostStamp stamp) => InspectorPostBody.IsVisible
        && _inspectorPostStamp == stamp && CanActivateInspectorThread(stamp.Media);

    private bool InspectorPostSettingsCurrent(InspectorPostStamp stamp, CompiledPostFilters filters) =>
        ReferenceEquals(filters, InspectorPostFilters)
        && stamp.MediaOnly == (_archivePage?.ReaderView.MediaOnly == true)
        && stamp.HideMedia == (_archivePage?.ReaderView.HideMedia == true);

    private async Task<bool> OpenInspectorPostAsync(string post, Control origin)
    {
        if (_inspectorPostStamp is not { } stamp || !CanActivateInspectorPost(stamp)
            || _inspectorPostResult is not { } result || CaptureDownloadMenu(false) is not { } target
            || !InspectorPostProjection.IsShown(result.Verdicts, result.Thread.FindPostIndex(post))) return false;
        CompiledPostFilters filters = InspectorPostFilters;
        if (!InspectorPostSettingsCurrent(stamp, filters)) return false;
        return await ArchivePage.OpenReaderAtPostAsync(result.Thread, post, () =>
        {
            OpenLargeReader(origin, target.Scope);
            return _largeReaderOpen;
        }, () => InspectorPostSettingsCurrent(stamp, filters));
    }

    private void OnInspectorQuoteInvoked(object? sender, ReaderQuoteInvokedEventArgs e)
    {
        e.Handled = true;
        if (e.Quote.IsDead || e.Quote.Quote.Target is not { } target
            || _inspectorPostResult?.Projection.Opening is not { } opening) return;
        if (target.Thread == e.Quote.Quote.Origin.Thread)
            OpenActions.Start(() => OpenInspectorPostAsync(target.PostId, InspectorPostText), "inspector.read-quote");
        else
            OpenActions.Start(async () =>
            {
                if (await OpenInspectorPostAsync(opening.Post.PostId, InspectorPostText))
                    await ArchivePage.NavigateQuoteAsync(e.Quote, reveal: false);
            }, "inspector.read-quote");
    }

    private void OnInspectorLinkInvoked(object? sender, ReaderLinkInvokedEventArgs e)
    {
        e.Handled = true;
        if (_inspectorPostResult?.Projection.Opening is not { } opening) return;
        OpenActions.Start(async () =>
        {
            if (await OpenInspectorPostAsync(opening.Post.PostId, InspectorPostText)) ArchivePage.RequestExternalLink(e.Uri);
        }, "inspector.open-link");
    }

    private async void OpenInspectorOpeningMedia(GalleryEntry entry, ListBoxItem origin)
    {
        if (_inspectorPostStamp is not { HideMedia: false } stamp || !CanActivateInspectorPost(stamp)
            || _inspectorPostResult is not { } result || _inspectorOpeningGalleryRequest != null) return;
        using CancellationTokenSource request = new();
        _inspectorOpeningGalleryRequest = request;
        CancellationToken token = request.Token;
        bool Current() => !token.IsCancellationRequested && CanActivateInspectorPost(stamp);
        try
        {
            GalleryEntry[] entries = await Task.Run(() => ReadInspectorGalleryAsync(result.Thread, result.Verdicts, token), token);
            if (Current() && Array.Exists(entries, item => item.EntryKey == entry.EntryKey))
                await OpenMediaGalleryAsync(entries, entry.EntryKey, origin, stillRequested: Current);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, "inspector.opening-gallery")) { }
        finally { if (ReferenceEquals(_inspectorOpeningGalleryRequest, request)) _inspectorOpeningGalleryRequest = null; }
    }

    private void CancelInspectorOpeningGallery()
    {
        _inspectorOpeningGalleryRequest?.Cancel();
        _inspectorOpeningGalleryRequest = null;
    }
}
