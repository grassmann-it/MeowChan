using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Persistence;

namespace MeowChan;

public partial class ArchivePage
{
    private readonly ThreadTitleLookup? _archiveThreadTitles;
    private CancellationTokenSource? _archiveTitleRead;
    private (ArchivedThreadView View, ReaderSpoilerMode Spoilers, string Text)? _readerOpeningTitle;

    private MediaPostReadingOptions? ArchiveTitleOptions() =>
        _postFilters == null || _postFilters.CurrentForSettings is { State: PostFilterStoreState.Ready }
            ? new(_postFilter.Filters, default, ReaderSpoilerModePreference) : null;

    private async Task<string?> ReadArchiveDialogTitleAsync(ResourceId thread, long? revision, CancellationToken token)
    {
        bool Allowed() => CanShowArchiveDialogMedia && SnapshotArchiveDialogContent?.Invoke()?.Invoke(thread) != false;
        if (_archiveThreadTitles == null || !Allowed()) return null;
        MediaPostReadingOptions? options = ArchiveTitleOptions();
        string? title = await _archiveThreadTitles.ReadAsync(thread, revision, options, token);
        return options == ArchiveTitleOptions() && Allowed() ? title : null;
    }

    private string ReaderTitleOf(ArchivedThreadView thread)
    {
        string? text = null;
        if (string.IsNullOrWhiteSpace(thread.Summary.Title) && ArchiveTitleOptions() is { } options
            && (!options.Filters.AppliesTo(thread.Summary.Id)
                || ArchivePostOrder.OpeningPostId(thread) is { } post && _postFilter.VerdictOf(thread, post) is { Visibility: ReaderPostVisibility.Shown }))
        {
            if (_readerOpeningTitle is not { } last || last.View != thread || last.Spoilers != options.Spoilers)
                _readerOpeningTitle = (thread, options.Spoilers,
                    ThreadTitlePresentation.OpeningText(thread, verdicts: null, options.Spoilers));
            text = _readerOpeningTitle.Value.Text;
        }
        return ThreadTitlePresentation.Display(thread.Summary.Id, thread.Summary.Title, text);
    }

    private void PresentReaderTitle()
    {
        if (_readerOpeningTitle?.View != _thread) _readerOpeningTitle = null;
        string? title = _thread is { } thread ? ReaderTitleOf(thread) : null;
        ArchiveReaderTitle.Text = _largeReader && title != null && _thread is { } shown
            ? ThreadTitlePresentation.WithBoard(shown.Summary.Id, title) : title ?? string.Empty;
        AutomationProperties.SetName(ArchiveReaderTitle, ArchiveReaderTitle.Text);
    }

    internal string TitleForThreadNotice(ResourceId thread) =>
        _thread is { } current && current.Summary.Id == thread ? ReaderTitleOf(current)
        : ArchiveVisibleRows.FirstOrDefault(row => row.Summary.Id == thread)?.TitleOrId ?? ThreadTitlePresentation.Display(thread, null);

    private void RefreshArchiveTitleRules()
    {
        PresentReaderTitle();
        RefreshReaderWindowThreadTitle();
        PresentSidebarStagePosition();
        RefreshArchiveRowTitles(onlyFiltered: false);
    }

    private void RefreshArchiveRowTitles(bool onlyFiltered)
    {
        _archiveTitleRead?.Cancel();
        _archiveTitleRead = null;
        if (_ended || _archiveThreadTitles == null) return;
        MediaPostReadingOptions? options = ArchiveTitleOptions();
        ArchiveThreadRow[] rows = ArchiveVisibleRows.Where(row => string.IsNullOrWhiteSpace(row.Title)
            && !row.IsIndexPreview && (!onlyFiltered || options?.Filters.AppliesTo(row.Summary.Id) == true)).ToArray();
        foreach (ArchiveThreadRow row in rows) row.UpdateOpeningTitle(null);
        if (options == null || rows.Length == 0) return;
        OpenActions.Start(async () =>
        {
            using var request = _archiveTitleRead = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            try
            {
                foreach (ArchiveThreadRow row in rows)
                {
                    string? title = await _archiveThreadTitles.ReadAsync(row.Summary.Id, row.Summary.Revision, options, request.Token);
                    if (request.IsCancellationRequested || ArchiveTitleOptions() != options) return;
                    row.UpdateOpeningTitle(title);
                }
                UpdateArchiveSelectHint();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (!request.IsCancellationRequested) Serilog.Log.Debug(error, "Could not read the archive row titles.");
            }
            finally
            {
                if (ReferenceEquals(_archiveTitleRead, request)) _archiveTitleRead = null;
            }
        }, "archive.list.threadTitles");
    }
}
