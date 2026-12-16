using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Interactivity;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Rules;
using MeowChan.Storage;
using Microsoft.Data.Sqlite;

namespace MeowChan;

public partial class MainWindow
{
    private static readonly StringComparer InspectorDirectoryComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly record struct InspectorThreadInfoKey(InspectorThreadStamp Thread, bool IncludePosts, ReaderSpoilerMode Spoilers);
    private sealed record InspectorOpening(ArchiveThreadSummary Summary, long DatabaseEpoch, CapturedPost Post,
        IReadOnlyList<string> Directories, string? ProfileDirectory, (string Id, string Text)[] Replies);
    private InspectorThreadInfoKey? _inspectorThreadInfoKey;
    private InspectorOpening? _inspectorOpening;
    internal int InspectorOpeningFullReads { get; private set; }
    private CancellationTokenSource? _inspectorThreadInfoRead;
    internal Task InspectorThreadInfoReadTask { get; private set; } = Task.CompletedTask;
    private ArchivedThreadFacts? _inspectorThreadFacts;
    private double? _inspectorStoredBytes;
    private string? _inspectorOpeningExcerpt;
    private InspectorThreadInfoKey? _openingPreviewKey;
    private int _openingPreviewVisit;
    private QuotePreviewMedia? _openingPreviewMedia;
    private bool _openingPreviewReady;
    private bool _openingPreviewUnavailable;
    private bool _arrangingInspectorOpening;
    private double _openingPreviewAspect = 4d / 3;
    private (string Id, string Text)[] _openingReplies = [];
    private int _openingRepliesShown = -1;

    private void InitializeInspectorOpeningPreview()
    {
        InspectorInfoOpening.IsExpanded = _config.DownloadsOpeningPostExpanded;
        InspectorInfoOpening.EffectiveViewportChanged += (_, _) => RefreshOpeningPreview();
        _openingPreviewReady = true;
    }

    private void OnInspectorOpeningChanged(object? sender, RoutedEventArgs e)
    {
        if (!_openingPreviewReady || _isClosing || !ReferenceEquals(e.Source, InspectorInfoOpening)) return;
        bool expanded = InspectorInfoOpening.IsExpanded;
        if (!_arrangingInspectorOpening && _config.DownloadsOpeningPostChoice != expanded)
        {
            _config.DownloadsOpeningPostChoice = expanded;
            OpenActions.Start(() => _session.SaveViewPreferencesAsync(config => config.DownloadsOpeningPostChoice = expanded),
                "inspector.opening-preview");
        }
        RefreshOpeningPreview();
        QueueInspectorInfoLayout();
    }

    private void RefreshOpeningPreview()
    {
        if (_isClosing || !InspectorInfoOpening.IsExpanded || !InspectorInfoOpening.IsEffectivelyVisible
            || !CanShowInspectorPreviews() || _inspectorThreadInfoKey is not { IncludePosts: true } key
            || _inspectorThreadInfoRead is not { IsCancellationRequested: false } read)
        {
            _openingPreviewKey = null;
            _openingPreviewMedia?.Clear();
            InspectorInfoOpeningMedia.IsVisible = InspectorInfoOpeningMedium.IsVisible = InspectorInfoOpeningGallery.IsVisible = false;
            return;
        }
        if (_openingPreviewKey == key) return;
        _openingPreviewKey = key;
        int visit = ++_openingPreviewVisit;
        OpenActions.Start(() => ReadOpeningPreviewMediaAsync(key, visit, read.Token), "inspector.opening-preview.media");
    }

    private async Task ReadOpeningPreviewMediaAsync(InspectorThreadInfoKey key, int visit, CancellationToken token)
    {
        bool Current() => !token.IsCancellationRequested && !_isClosing && visit == _openingPreviewVisit && _openingPreviewKey == key
            && _inspectorThreadInfoKey == key && CanShowInspectorPreviews() && InspectorInfoOpening.IsExpanded
            && InspectorInfoOpening.IsEffectivelyVisible && AllowsInspectorThread(key.Thread.Thread)
            && CanIncludeInspectorInfoPosts(key.Thread.Thread) && key.Spoilers == ReaderSettingsPreferences.Spoilers(_config);
        if (!Current()) return;

        InspectorOpening? opening = _inspectorOpening;
        await using (ArchiveReader reader = await _session.OpenArchiveReaderAsync(token))
        {
            bool reusable = false;
            if (opening != null && reader.DatabaseEpoch == opening.DatabaseEpoch)
            {
                var state = await reader.ReadThreadSummaryAndDirectoriesAsync(key.Thread.Thread, token);
                reusable = state.Summary == opening.Summary;
                if (reusable) opening = opening with { Directories = state.Directories };
            }
            if (!reusable)
            {
                if (!Current()) return;
                InspectorOpeningFullReads++;
                ArchivedThreadView? thread = await reader.ReadThreadAsync(key.Thread.Thread, token);
                opening = thread == null ? null : await Task.Run(
                    () => ProjectInspectorOpening(thread, reader.DatabaseEpoch, key.Spoilers, token), token);
            }
        }
        if (!Current()) return;
        _inspectorOpening = key.Thread.Content.Revision != null ? opening : null;
        if (opening == null) return;
        CapturedPost post = opening.Post;
        _openingReplies = opening.Replies;
        _openingRepliesShown = -1;
        InspectorInfoOpeningByline.Text = string.Join(" · ", new[] { "#" + post.PostId,
            string.IsNullOrWhiteSpace(post.Author) ? Texts.T("theme.studio.sample.author") : post.Author,
            TimestampText.Detail(post.PostedAt) }.OfType<string>());
        InspectorInfoOpeningCounts.Text = string.Join(" · ", Texts.T("media.post.replyCount", Math.Max(0, opening.Summary.PostCount - 1)),
            Texts.Count("media.count.media", post.Attachments?.Count ?? 0));
        QueueInspectorInfoLayout();
        if (QuotePreviewMediaRules.FirstMedium(post.Attachments) is not { } attachment) return;
        _openingPreviewUnavailable = false;
        _openingPreviewAspect = attachment is { Width: > 0 and int width, Height: > 0 and int height }
            ? (double)width / height : 4d / 3;
        InspectorInfoOpeningFile.Text = string.Join(" · ", new[] { attachment.OriginalFileName,
            attachment is { Width: int w, Height: int h } ? $"{w} × {h}" : null,
            attachment.ExpectedSize is long bytes ? SizeText.FormatScaled(bytes, fixedMebibytes: false) : null }.OfType<string>());

        ArchiveAttachmentRow medium = MiniReaderQuoteContent.SavedMedium(key.Thread.Thread, post, attachment, InspectorRecentList.PreviewGate,
            ct => InspectorThreadReads.ReadManifestSetAsync(opening.Directories, opening.ProfileDirectory,
                (directory, _, readToken) => MediaAssetReader.OpenForBudgetedPreviewAsync(directory, readToken), ct),
            allowSavedVersions: true);
        _openingPreviewMedia ??= new QuotePreviewMedia(clearWhenHidden: false)
        {
            Autoplay = false, ReadFavorite = _session.IsFavorite, AllowsMedia = entry => AllowsInspectorThread(entry.Key.Thread) && AllowsInspectorPixels(entry.Key.Thread),
            OpenGalleryAsync = async (entry, origin) =>
            {
                bool Visible() => InspectorInfoOpeningMedia.IsEffectivelyVisible && AllowsInspectorPixels(entry.Key.Thread)
                    && _openingPreviewKey?.Thread.Thread == entry.Key.Thread;
                if (Visible()) await OpenGalleryAsync(entry.Key.Thread, entry.EntryKey, origin, stillRequested: Visible);
            }
        };
        InspectorInfoOpeningMedia.Content = _openingPreviewMedia.View;
        InspectorInfoOpeningMedia.IsVisible = InspectorInfoOpeningMedium.IsVisible = true;
        InspectorInfoOpeningGallery.IsVisible = false;
        ArrangeInspectorOpening();
        _openingPreviewMedia.Show(medium, 0,
            _openingPreviewMedia.FixedFrame ?? new Size(160, 136), RenderScaling, ReaderInlineVideoOptions.Default);
        await _openingPreviewMedia.LoadTask;
        if (!Current()) return;
        _openingPreviewUnavailable = !_openingPreviewMedia.ShowsMedium;
        InspectorInfoOpeningGallery.IsVisible = !_openingPreviewUnavailable;
        if (_openingPreviewUnavailable) InspectorInfoOpeningMedia.Height = double.NaN;
        else if ((attachment.Width is not > 0 || attachment.Height is not > 0) && _openingPreviewMedia.Shown is { } bitmap)
            _openingPreviewAspect = (double)bitmap.PixelSize.Width / bitmap.PixelSize.Height;
        QueueInspectorInfoLayout();
    }

    private static InspectorOpening? ProjectInspectorOpening(ArchivedThreadView thread, long databaseEpoch,
        ReaderSpoilerMode spoilers, CancellationToken token)
    {
        if (ArchivePresentation.OpeningPostId(thread) is not { } postId) return null;
        int index = thread.FindPostIndex(postId);
        if (index < 0) return null;
        CapturedPost post = thread.Posts[index];
        List<(string Id, string Text)> replies = new();
        foreach (CapturedPost reply in thread.Posts)
        {
            token.ThrowIfCancellationRequested();
            if (reply.PostId == post.PostId || reply.IsDeleted
                || !ArchiveQuoteParser.Parse(thread.Summary.Id, thread.Summary.Url, reply)
                    .Any(quote => quote.Target is { } target && target.Thread == thread.Summary.Id && target.PostId == post.PostId))
                continue;
            if (InspectorPostProjection.VisibleText(reply.Html, spoilers) is not { } text || string.IsNullOrWhiteSpace(text)) continue;
            replies.Add((reply.PostId, text));
            if (replies.Count == DownloadsInfoLayoutSettings.ReplyLimitMaximum) break;
        }
        return new(thread.Summary, databaseEpoch, post, thread.MediaDirectories, thread.ProfileDirectory, replies.ToArray());
    }

    private void ArrangeInspectorOpeningReplies(int limit)
    {
        int count = Math.Min(limit, _openingReplies.Length);
        if (count == _openingRepliesShown) return;
        _openingRepliesShown = count;
        var panel = InspectorInfoOpeningReplies;
        panel.Children.Clear();
        for (int i = 0; i < count; i++)
        {
            var reply = _openingReplies[i];
            panel.Children.Add(new TextBlock { Text = $"#{reply.Id} · {reply.Text}", TextWrapping = TextWrapping.Wrap, MaxLines = 3 });
        }
        InspectorInfoOpeningReplyHost.IsVisible = count > 0;
    }

    private void OnInspectorInfoAllPostsClick(object? sender, RoutedEventArgs e)
    {
        if (InspectorPostTab.IsVisible) InspectorPreviewTabs.SelectedItem = InspectorPostTab;
    }

    private void OnInspectorOpeningGalleryClick(object? sender, RoutedEventArgs e) => _openingPreviewMedia?.OpenCurrent();

    private void PresentInspectorOpeningText(string? text)
    {
        var excerpt = InspectorInfoExcerpt;
        excerpt.Inlines = null;
        excerpt.Text = text;
        if (text is null || !text.Split('\n').Any(line => ArchiveText.IsGreentextLine(line.AsSpan()))) return;
        excerpt.Text = null;
        var inlines = new InlineCollection();
        foreach (var (index, line) in text.Split('\n').Index())
        {
            if (index > 0) inlines.Add(new LineBreak());
            Run run = new(line);
            if (ArchiveText.IsGreentextLine(line.AsSpan()))
                run[!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.ReaderGreentext");
            inlines.Add(run);
        }
        excerpt.Inlines = inlines;
    }

    internal static string FormatBoardSource(string site, string? board, string? rawBoardTitle)
    {
        board = board?.Trim().Trim('/');
        if (string.IsNullOrEmpty(board)) return site;
        string label = $"/{board}/";
        string title = rawBoardTitle?.Trim() ?? string.Empty;
        if (title.StartsWith(label, StringComparison.OrdinalIgnoreCase))
            title = title[label.Length..].TrimStart(' ', '\t', '-', '–', '—').TrimEnd();
        if (title.Length == 0 || string.Equals(title, board, StringComparison.OrdinalIgnoreCase))
            return $"{site} · {label}";
        return $"{site} · {label} — {title}";
    }

    private void RefreshInspectorThreadInfo(ThreadRow? row)
    {
        InspectorInfoWatchCard.IsVisible = InspectorInfoWatchSettings.IsVisible = row != null;
        InspectorInfoSourceName.Text = row is null ? null : FormatBoardSource(row.HostName, row.Snapshot.Id.Board, row.BoardName);
        SetInspectorInfoValue(InspectorInfoBoardStatus, InspectorInfoBoardStatus, null);
        if (row == null)
        {
            ClearInspectorThreadInfo();
            SetInspectorInfoFact(InspectorInfoLastCheck, null);
            SetInspectorInfoFact(InspectorInfoNextCheck, null);
            InspectorInfoChecks.IsVisible = false;
            SetInspectorInfoFact(InspectorInfoInterval, null);
            SetInspectorInfoFact(InspectorInfoCapture, null);
            SetInspectorInfoFact(InspectorInfoRulesSummary, null);
            ApplyInspectorThreadFacts(null);
            return;
        }

        ThreadSnapshot snapshot = row.Snapshot;
        SetInspectorInfoFact(InspectorInfoLastCheck, snapshot.LastCheckAtUtc?.ToLocalTime().ToString("T", Texts.Culture));
        SetInspectorTip(InspectorInfoLastCheck, TimestampText.Detail(snapshot.LastCheckAtUtc, includeSeconds: true));
        SetInspectorInfoFact(InspectorInfoNextCheck, _session.Projection.IsPaused ? null
            : row.NextCheckText.Length == 0 ? null : TimestampText.Detail(snapshot.NextCheckAtUtc));
        InspectorInfoChecks.IsVisible = InspectorInfoLastCheck.Parent is Control { IsVisible: true }
            || InspectorInfoNextCheck.Parent is Control { IsVisible: true };
        string intervalText = snapshot.Content != null && _config.GetAdaptiveRecheckSettings() is { } interval
            ? Texts.T("detail.infoAdaptiveInterval", interval.Minimum.TotalSeconds, FormatSeconds(interval.Maximum.TotalSeconds))
            : FormatSeconds(_config.RecheckTimer);
        SetInspectorInfoFact(InspectorInfoInterval, Texts.T("detail.infoSessionInterval", intervalText));
        SetInspectorInfoFact(InspectorInfoRulesSummary, FormatInspectorRules(snapshot.Id));
        bool includePosts = CanIncludeInspectorInfoPosts(snapshot.Id);
        SetInspectorInfoFact(InspectorInfoCapture, snapshot.Content is { } content
            ? Texts.T(content.CaptureEnabled ? "readerThreadInfo.capture.on" : "readerThreadInfo.capture.off") : null);
        InspectorThreadInfoKey key = new(new(new(row.WatchId, snapshot.Id, snapshot.Content?.CaptureRevision),
            snapshot.DownloadDirectory, row.CompletedMedia, snapshot.CompletedMedia), includePosts, ReaderSettingsPreferences.Spoilers(_config));
        bool changed = _inspectorThreadInfoKey != key;
        if (changed)
        {
            if (_inspectorThreadInfoKey?.Thread.Watch != row.WatchId) InspectorInfoBody.Offset = default;
            bool sameOpening = _inspectorThreadInfoKey is { IncludePosts: true } previous && key.IncludePosts
                && key.Thread.Content.Revision != null && previous.Thread.Content == key.Thread.Content
                && previous.Spoilers == key.Spoilers;
            InspectorOpening? opening = sameOpening ? _inspectorOpening : null;
            ClearInspectorThreadInfo();
            _inspectorOpening = opening;
            _inspectorThreadInfoKey = key;
        }
        ApplyInspectorThreadFacts(row);
        if (!changed) return;
        _inspectorThreadInfoRead = new CancellationTokenSource();
        CancellationToken token = _inspectorThreadInfoRead.Token;
        InspectorThreadInfoReadTask = OpenActions.StartObserved(() => ReadInspectorThreadInfoAsync(key, token), "inspector.thread-info");
    }

    private void RefreshInspectorBoardInfo(BoardRow board)
    {
        SetInspectorInfoValue(InspectorInfoBoardStatus, InspectorInfoBoardStatus,
            _session.Projection.IsPaused && board.Snapshot.LastCheckFailure == null ? Texts.T("detail.infoPaused") : board.Status);
        SetInspectorInfoFact(InspectorInfoRulesSummary, FormatInspectorRules(board.Snapshot.Id));
        InspectorInfoWatchCard.IsVisible = true;
        InspectorInfoWatchSettings.IsVisible = false;
    }

    private bool CanIncludeInspectorInfoPosts(ResourceId id) => InspectorPostFiltersReady
        && !BooruMediaIdentity.IsProviderNamespace(id) && !InspectorPostFilters.AppliesTo(id);

    private async Task ReadInspectorThreadInfoAsync(InspectorThreadInfoKey key, CancellationToken token)
    {
        ArchivedThreadFacts? facts = null;
        double? bytes = null;
        string? excerpt = null;
        try
        {
            await using (ArchiveReader reader = await _session.OpenArchiveReaderAsync(token))
                facts = await reader.ReadThreadFactsAsync(key.Thread.Thread, key.IncludePosts, token);
            string[] directories = facts.MediaDirectories.Append(key.Thread.Directory)
                .Where(path => !string.IsNullOrWhiteSpace(path)).Select(Path.GetFullPath).Distinct(InspectorDirectoryComparer).ToArray();
            string? html = facts.OpeningHtml;
            bytes = await Task.Run(async () =>
            {
                excerpt = InspectorPostProjection.VisibleText(html, key.Spoilers);
                return await ReadInspectorStoredBytesAsync(directories, key.Thread.Saved, token).ConfigureAwait(false);
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException or FormatException or ArgumentException)
        {
            Serilog.Log.Debug("Could not read the Downloads thread info ({FailureType}).", error.GetType().Name);
        }
        if (token.IsCancellationRequested || _isClosing || _inspectorThreadInfoKey != key
            || key.IncludePosts != CanIncludeInspectorInfoPosts(key.Thread.Thread)
            || key.Spoilers != ReaderSettingsPreferences.Spoilers(_config)) return;
        _inspectorThreadFacts = facts;
        _inspectorStoredBytes = bytes;
        _inspectorOpeningExcerpt = excerpt;
        // A sliced Downloads row update can temporarily withhold the selection. Its final refresh will apply the same facts.
        if (GetWorkspaceSelection() is ThreadRow row && row.WatchId == key.Thread.Watch && row.Snapshot.Id == key.Thread.Thread)
            ApplyInspectorThreadFacts(row);
    }

    private static async Task<double?> ReadInspectorStoredBytesAsync(string[] directories, int saved, CancellationToken token)
    {
        InspectorManifestSet set = await InspectorThreadReads.ReadManifestSetAsync(directories, null,
            (directory, _, cancellation) => MediaAssetReader.OpenForBudgetedPreviewAsync(directory, cancellation), token).ConfigureAwait(false);
        if (set.Failure != null || set.Manifests.Any(manifest => manifest.Status == MediaManifestStatus.Corrupt)) return null;
        if (!set.Manifests.Any(manifest => manifest.Status == MediaManifestStatus.Available)) return null;

        double bytes = 0;
        long assets = 0;
        foreach (MediaAssetSnapshot manifest in set.Manifests)
        {
            assets += manifest.Count;
            for (int offset = 0; offset < manifest.Count; offset += 500)
            {
                token.ThrowIfCancellationRequested();
                foreach (MediaAssetReference asset in manifest.GetPage(offset, 500))
                    bytes += asset.Length;
            }
        }
        // A manifest set with fewer assets than the watch already recorded cannot explain its storage use.
        return assets < saved ? null : bytes;
    }

    private void ApplyInspectorThreadFacts(ThreadRow? row)
    {
        ArchivedThreadFacts? facts = _inspectorThreadInfoKey is { IncludePosts: true } ? _inspectorThreadFacts : null;
        SetInspectorInfoFact(InspectorInfoCreated, TimestampText.Detail(facts?.CreatedAt));
        SetInspectorInfoFact(InspectorInfoLastPost, TimestampText.Detail(facts?.LastPostAt));
        int? posts = facts is { } knownPosts && (knownPosts.PostCount > 0 || row?.Snapshot.Content?.LastCapturedAt != null)
            ? knownPosts.PostCount : null;
        SetInspectorInfoCount(InspectorInfoPostsTile, InspectorInfoPosts, posts, "archive.reader.header.posts", "detail.infoShowPosts");
        int? media = row is { } current && (current.KnownMedia > 0 || current.Activity == ThreadActivity.NoMedia
            || current.Snapshot.LastCheckAtUtc != null && current.Snapshot.LastCheckFailure == null
                && current.SourceState == ThreadSourceState.Active)
            ? current.KnownMedia : null;
        SetInspectorInfoCount(InspectorInfoMediaTile, InspectorInfoMedia, media, "media.count.media", "detail.infoShowMedia");
        string? bytes = _inspectorStoredBytes switch
        {
            double size when size < 1024 => (size / 1024).ToString("0.###", Texts.Culture) + " KiB",
            double size => SizeText.FormatScaled(size, fixedMebibytes: false),
            _ => null
        };
        SetInspectorInfoValue(InspectorInfoStorage, InspectorInfoStorage, bytes);
        AutomationProperties.SetName(InspectorInfoStorage, bytes == null ? null : Texts.T("detail.infoUsedBytes", bytes));
        InspectorThreadInfo.IsVisible = InspectorInfoPostsTile.IsVisible || InspectorInfoMediaTile.IsVisible || InspectorInfoStorage.IsVisible;
        InspectorInfoFiltered.IsVisible = row != null && InspectorPostFiltersReady && InspectorPostFilters.AppliesTo(row.Snapshot.Id);
        PresentInspectorOpeningText(_inspectorOpeningExcerpt);
        InspectorInfoOpening.IsVisible = facts is { PostCount: > 0 };
        RefreshOpeningPreview();
        UpdateInspectorInfoSectionsLayout();
    }

    private static void SetInspectorInfoCount(Button button, TextBlock value, int? count, string key, string tipKey)
    {
        string? text = count is { } known ? Texts.Count(key, known) : null;
        if (AutomationProperties.GetName(value) != text)
        {
            value.Inlines = null;
            value.Text = null;
            string? number = count?.ToString("N0", Texts.Culture);
            int offset = text != null && number != null ? text.IndexOf(number, StringComparison.Ordinal) : -1;
            if (offset >= 0)
            {
                value.Inlines = new Avalonia.Controls.Documents.InlineCollection
                {
                    new Avalonia.Controls.Documents.Run(text![..offset]),
                    new Run(number!)
                    {
                        [!Run.FontSizeProperty] = new DynamicResourceExtension(WorkspaceTokens.TextSubtitle),
                        FontWeight = FontWeight.SemiBold
                    },
                    new Avalonia.Controls.Documents.Run(text[(offset + number!.Length)..])
                };
            }
            else value.Text = text;
            AutomationProperties.SetName(value, text);
            SetInspectorTip(value, text);
        }
        button.IsVisible = !string.IsNullOrWhiteSpace(text);
        string tip = Texts.T(tipKey);
        SetInspectorControlText(button, text == null ? tip : tip + " · " + text, tip);
    }

    private static void SetInspectorInfoFact(TextBlock value, string? text) =>
        SetInspectorInfoValue((Control)value.Parent!, value, text);

    private static void SetInspectorInfoValue(Control container, TextBlock value, string? text)
    {
        SetInspectorText(value, text);
        SetInspectorTip(value, text);
        container.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    private void RefreshInspectorInfoNotice(object? selected, InspectorProblem[] problems)
    {
        ThreadRow? row = selected as ThreadRow;
        BoardRow? board = selected as BoardRow;
        string? text = null;
        string? action = null;
        NotificationType severity = NotificationType.Information;
        bool checkOffered = InspectorCheckButton.IsEnabled && ActionLabelRow.GetOffered(InspectorCheckButton);
        bool showProblems = problems.Length > 0;
        bool paused = _session.Projection.IsPaused;
        if (row is { NeedsLocationConfirmation: true, Snapshot.Work: { } storage })
        {
            text = Texts.T("work.confirmLocationSummary", storage.UnconfirmedTargets);
            action = "work.confirmLocation";
            severity = NotificationType.Warning;
        }
        else if ((row?.Snapshot.LastCheckFailure ?? board?.Snapshot.LastCheckFailure) is { } failure)
        {
            DiagnosticOperation operation = board == null ? DiagnosticOperation.Thread : DiagnosticOperation.Board;
            text = Texts.T("status.checkFailed", DiagnosticFailurePresentation.Headline(failure, operation));
            if (checkOffered) action = board == null ? "check.action" : "check.boardAction";
            severity = NotificationType.Error;
        }
        else if (row?.Snapshot.Work is { CapturePending: true, ArchiveOnce: false })
        {
            text = Texts.T("work.capturePending");
            if (checkOffered) action = "check.action";
            severity = NotificationType.Warning;
        }
        else if (row is { HasProblem: true })
        {
            text = problems.FirstOrDefault()?.Cause ?? row.Status;
            severity = NotificationType.Warning;
        }
        else if (selected != null && paused)
        {
            text = Texts.T("detail.infoSessionPaused");
            showProblems = false;
        }
        else if (row is { SourceState: not ThreadSourceState.Active })
        {
            text = Texts.T(row.SourceState == ThreadSourceState.Archived ? "detail.infoSourceArchived" : "work.sourceRemoved");
            showProblems = false;
        }

        // If a warning replaces the pause explanation, keep the short state by the next check.
        if (row != null && paused && text != Texts.T("detail.infoSessionPaused"))
        {
            SetInspectorInfoFact(InspectorInfoNextCheck, Texts.T("detail.infoPaused"));
            InspectorInfoChecks.IsVisible = true;
        }
        InspectorInfoNotice.Type = severity;
        SetInspectorText(InspectorInfoNoticeText, text);
        InspectorInfoNotice.IsVisible = text != null;
        InspectorInfoNoticeAction.IsVisible = action != null;
        if (action != null)
        {
            string label = Texts.T(action);
            InspectorInfoNoticeAction.Content = label;
            SetInspectorControlText(InspectorInfoNoticeAction, label, label);
            InspectorInfoNoticeAction.IsEnabled = action != "work.confirmLocation"
                || _restoreCompleted && !WorkspaceCommandBusy && !_selectionCommandRunning && !_confirmingStorage;
        }
        InspectorInfoNoticeProblems.IsVisible = showProblems;
        if (showProblems)
        {
            string label = Texts.T("detail.problemsTab", problems.Length);
            InspectorInfoNoticeProblems.Content = label;
            SetInspectorControlText(InspectorInfoNoticeProblems, label, label);
        }
        InspectorInfoNoticeActions.IsVisible = action != null || showProblems;
        UpdateInspectorInfoSectionsLayout();
    }

    private string? InspectorThreadInfoContext(ThreadRow row)
    {
        if (row.SourceState == ThreadSourceState.Active) return row.ContextDetails;
        ThreadWorkSnapshot? work = row.Snapshot.Work;
        bool transfersOpen = row.Active > 0 || row.Queued > 0 || work?.NextDueAt != null;
        return string.Join(Environment.NewLine, new[]
        {
            row.HasProblem || _session.Projection.IsPaused
                ? Texts.T(row.SourceState == ThreadSourceState.Archived ? "detail.infoSourceArchived" : "work.sourceRemoved") : null,
            transfersOpen ? Texts.T("detail.infoLocalTransfers", row.Active, row.Queued) : null,
            work?.NextDueAt is { } due && !_session.Projection.IsPaused ? Texts.T("work.nextDue", TimestampText.Detail(due)) : null,
            transfersOpen && work?.Deadline is { } deadline && deadline > DateTimeOffset.UtcNow
                ? Texts.T("work.deadline", TimestampText.Detail(deadline)) : null,
            work is { HasArchivePreviewFallbacks: true }
                ? Texts.T(work.IsArchivedThumbnailsOnly ? "archive.thumbnailsOnly" : "archive.someThumbnailsOnly") : null
        }.OfType<string>());
    }

    private void OnInspectorInfoNoticeActionClick(object? sender, RoutedEventArgs e)
    {
        if (!InspectorInfoNoticeAction.IsEffectivelyVisible || !InspectorInfoNoticeAction.IsEffectivelyEnabled
            || WorkspaceCommandBusy || CaptureInspectorMenuSelection() is not { Target.WatchIds.Length: 1 } menu
            || !CanUseInspectorMenu(menu)) return;
        if (SingleSelectedThread() is { NeedsLocationConfirmation: true })
        {
            if (!_confirmingStorage)
                OpenActions.Start(() => ConfirmStorageAsync([menu.Target.Url]), "downloads.confirmLocation");
        }
        else if (InspectorCheckButton.IsEnabled)
            OnCheckSelectionClick(sender, e);
    }

    private void OnInspectorInfoNoticeProblemsClick(object? sender, RoutedEventArgs e)
    {
        if (!InspectorInfoNoticeProblems.IsEffectivelyVisible || !InspectorProblemsTab.IsEffectivelyVisible) return;
        InspectorPreviewTabs.SelectedItem = InspectorProblemsTab;
        FocusInspectorPreviewTabs();
    }

    private static string FormatSeconds(double seconds) =>
        Texts.T("perf.duration.seconds", seconds.ToString("N0", Texts.Culture));

    private string FormatInspectorRules(ResourceId id)
    {
        MediaRuleScope scope = id.Thread is { } thread ? MediaRuleScope.ForThread(id.Source, id.Board, thread)
            : MediaRuleScope.ForBoard(id.Source, id.Board);
        EffectiveMediaRule rule = _session.ResolveRules(scope);
        string? activeFilter = rule.ImageFilter.Mode == MediaImageFilterMode.Plugin
            ? Texts.T("rules.overview.filter", rule.ImageFilter.FilterKey) : null;
        return string.Join(" · ", new[] { RulesOverviewModel.TypesChip(rule.Types),
            RulesOverviewModel.SizeChip(rule.SizeLimit), activeFilter }.OfType<string>());
    }

    private void OnInspectorInfoRulesClick(object? sender, RoutedEventArgs e)
    {
        if (InspectorInfoRules.IsEffectivelyVisible && CaptureInspectorMenuSelection() is { Target.WatchIds.Length: 1 } selection
            && CanUseInspectorMenu(selection) && !WorkspaceCommandBusy)
            EditFrozenRules(selection.Target.Lead);
    }

    private void OnInspectorInfoWatchSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (InspectorInfoWatchSettings.IsEffectivelyVisible && !WorkspaceCommandBusy)
            ShowSettingsAt(SettingsFieldId.RecheckTimer);
    }

    /// <summary>The Posts and Media counts open their tab: the mini reader or the media tiles of this thread.</summary>
    private void OnInspectorInfoTileClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) return;
        InspectorPreviewTabs.SelectedItem = ReferenceEquals(sender, InspectorInfoMediaTile) ? InspectorMediaTab : InspectorPostTab;
        FocusInspectorPreviewTabs();
    }

    private void OnInspectorInfoOpenPostClick(object? sender, RoutedEventArgs e) =>
        OpenActions.Start(OpenInspectorOriginalPostAsync, "inspector.read-opening-post");

    private async Task OpenInspectorOriginalPostAsync()
    {
        if (_inspectorThreadInfoKey is not { IncludePosts: true } key || _inspectorThreadInfoRead is not { } read
            || CaptureDownloadMenu(false) is not { Threads.Length: 1 } target
            || target.LeadWatch != key.Thread.Watch || target.Lead != key.Thread.Thread) return;

        CancellationToken token = read.Token;
        var filters = InspectorPostFilters;
        bool FiltersCurrent() => ReferenceEquals(filters, InspectorPostFilters) && CanIncludeInspectorInfoPosts(key.Thread.Thread)
            && AllowsInspectorThread(key.Thread.Thread) && key.Spoilers == ReaderSettingsPreferences.Spoilers(_config);
        bool Current() => !token.IsCancellationRequested && CanShowInspectorPreviews()
            && InspectorInfoOpenPost.IsEffectivelyVisible && _inspectorThreadInfoKey == key && FiltersCurrent()
            && SingleSelectedThread() is { } row && row.WatchId == key.Thread.Watch && row.Snapshot.Id == key.Thread.Thread
            && InspectorLocalActionReason(row) == null;

        if (!Current()) return;
        ArchivedThreadView? thread = await ReadInspectorArchiveThreadAsync(key.Thread.Thread, token);
        if (!Current() || thread == null || ArchivePresentation.OpeningPostId(thread) is not { } post) return;
        await ArchivePage.OpenReaderAtPostAsync(thread, post, () =>
        {
            OpenLargeReader(InspectorInfoOpenPost, target.Scope);
            return _largeReaderOpen;
        }, FiltersCurrent);
    }

    private void ClearInspectorThreadInfo()
    {
        _inspectorThreadInfoRead?.Cancel();
        _inspectorThreadInfoRead?.Dispose();
        _inspectorThreadInfoRead = null;
        _inspectorThreadInfoKey = null;
        _inspectorOpening = null;
        _inspectorThreadFacts = null;
        _openingReplies = [];
        _openingRepliesShown = -1;
        InspectorInfoOpeningReplies.Children.Clear();
        InspectorInfoOpeningReplyHost.IsVisible = false;
        InspectorInfoOpeningByline.Text = InspectorInfoOpeningFile.Text = InspectorInfoOpeningCounts.Text = null;
        _inspectorStoredBytes = null;
        _inspectorOpeningExcerpt = null;
        _openingPreviewKey = null;
        _openingPreviewMedia?.Clear();
        InspectorInfoOpeningMedia.IsVisible = InspectorInfoOpeningMedium.IsVisible = InspectorInfoOpeningGallery.IsVisible = false;
    }
}
