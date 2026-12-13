using System;
using Avalonia.Controls;
using MeowChan.Desktop;

namespace MeowChan;

// Reader values that used to be fixed constants. Each is an internal property that clamps to the range in
// ReaderDisplayLimits; the call sites keep their names. The settings page (a later package) maps its fields onto these.
public partial class ArchivePage
{
    private int _quotePreviewMaxLines = ReaderDisplayLimits.PreviewLinesDefault;
    private int _quotePreviewDelayMilliseconds = ReaderDisplayLimits.PreviewDelayDefault;
    private int _inlineReplyPageSize = ReaderDisplayLimits.ReplyStepDefault;
    private int _replyCardMaxLines = ReaderDisplayLimits.ReplyLinesDefault;
    private int _readerFoldLines = ReaderDisplayLimits.FoldLinesDefault;
    private double _readerLineHeightFactor = ReaderBodyTextBlock.DefaultLineHeightFactor;
    private ReaderSpoilerMode _readerSpoilerMode = ReaderSpoilerMode.Hide;
    private int _archivePageSizePreference = Config.ArchivePageSizeDefault;
    private int _archivePageSize => _threadStripApplied && _stripPageSize > 0 ? _stripPageSize : _archivePageSizePreference;
    private ReaderFindLimits _readerFindLimits = new();

    /// <summary>Lines of the quoted post in the hover preview.</summary>
    internal int QuotePreviewMaxLines
    {
        get => _quotePreviewMaxLines;
        set => _quotePreviewMaxLines = ReaderDisplayLimits.ClampPreviewLines(value);
    }

    /// <summary>Characters of the hover preview; grows with <see cref="QuotePreviewMaxLines"/>.</summary>
    internal int QuotePreviewMaxCharacters => ReaderDisplayLimits.PreviewCharacters(_quotePreviewMaxLines);

    /// <summary>Milliseconds the pointer rests on a reference before the preview opens.</summary>
    internal int QuotePreviewDelayMilliseconds
    {
        get => _quotePreviewDelayMilliseconds;
        set
        {
            _quotePreviewDelayMilliseconds = ReaderDisplayLimits.ClampPreviewDelay(value);
            if (_quotePreviewTimer != null) _quotePreviewTimer.Interval = QuotePreviewDelay;
        }
    }

    internal TimeSpan QuotePreviewDelay => TimeSpan.FromMilliseconds(_quotePreviewDelayMilliseconds);

    /// <summary>Reply cards shown at once under a post; "Show more replies" adds this many again.</summary>
    internal int InlineReplyPageSize
    {
        get => _inlineReplyPageSize;
        set => _inlineReplyPageSize = ReaderDisplayLimits.ClampReplyStep(value);
    }

    /// <summary>Lines of a reply card's excerpt.</summary>
    internal int ReplyCardMaxLines
    {
        get => _replyCardMaxLines;
        set => _replyCardMaxLines = ReaderDisplayLimits.ClampReplyLines(value);
    }

    /// <summary>Characters of a reply card's excerpt; grows with <see cref="ReplyCardMaxLines"/>.</summary>
    internal int ReplyCardMaxCharacters => ReaderDisplayLimits.ReplyCharacters(_replyCardMaxLines);

    /// <summary>Posts over this many wrapped lines are folded (the reader shows three quarters of it). Reaches every body through inheritance.</summary>
    internal int ReaderFoldLinesPreference
    {
        get => _readerFoldLines;
        set
        {
            _readerFoldLines = ReaderDisplayLimits.ClampFoldLines(value);
            ArchivePosts.SetValue(ReaderBodyTextBlock.FoldThresholdLinesProperty, _readerFoldLines);
        }
    }

    /// <summary>Reader post body line-height factor (1.15–1.85; default 1.45). Reaches every body through inheritance.</summary>
    internal double ReaderLineHeightFactorPreference
    {
        get => _readerLineHeightFactor;
        set
        {
            _readerLineHeightFactor = ReaderBodyTextBlock.ClampLineHeightFactor(value);
            ArchivePosts.SetValue(ReaderBodyTextBlock.LineHeightFactorProperty, _readerLineHeightFactor);
            ReaderReferenceBody.SetValue(ReaderBodyTextBlock.LineHeightFactorProperty, _readerLineHeightFactor);
        }
    }

    /// <summary>How spoilers are painted in the reader. Reaches every body through inheritance.</summary>
    internal ReaderSpoilerMode ReaderSpoilerModePreference
    {
        get => _readerSpoilerMode;
        set
        {
            ReaderSpoilerMode next = ReaderDisplayLimits.ClampSpoilerMode(value);
            if (_readerSpoilerMode == next) return;
            DismissReaderThreadInfo();
            _readerSpoilerMode = next;
            ArchivePosts.SetValue(ReaderBodyTextBlock.SpoilerModeProperty, _readerSpoilerMode);
            ReaderReferenceBody.SetValue(ReaderBodyTextBlock.SpoilerModeProperty, _readerSpoilerMode);
            RefreshThreadFindVisibility();
            RefreshArchiveTitleRules();
        }
    }

    internal static int AlignListOffset(int offset, int total, int pageSize)
    {
        if (total <= 0 || offset <= 0) return 0;
        int effective = Math.Max(1, pageSize);
        int clamped = Math.Min(offset, total - 1);
        return clamped / effective * effective;
    }

    private int CurrentListAnchorOffset()
    {
        if ((_selectedThread ?? _archiveLeadId) is { } target)
        {
            ArchiveThreadRow[] rows = ArchiveVisibleRows;
            for (int i = 0; i < rows.Length; i++)
                if (rows[i].Summary.Id == target)
                    return _listOffset + i;
        }
        return _listOffset;
    }

    /// <summary>Number of archive threads loaded per result page.</summary>
    internal int ArchivePageSizePreference
    {
        get => _archivePageSizePreference;
        set
        {
            int next = Math.Clamp(value, Config.ArchivePageSizeMinimum, Config.ArchivePageSizeMaximum);
            if (_archivePageSizePreference == next) return;
            _archivePageSizePreference = next;
            if (_threadStripApplied) return;
            if (_ended) return;
            bool readReady = CanRead && !_busy && !_ended && !IsFilenameSearchOpen;
            UpdateSearchActions(readReady);
            NextThreadsButton.IsEnabled = readReady && _listOffset + _archivePageSize < _listTotal;
            if (_listLoaded && _appliedSearch != null && readReady && _openReader != null)
            {
                int aligned = AlignListOffset(CurrentListAnchorOffset(), _listTotal, next);
                OpenActions.Start(() => LoadListAsync(new ListLoad(_appliedSearch, aligned, _appliedWork, ReloadShownThread: false)), "archive.reader.reload-list");
            }
        }
    }

    /// <summary>Maximum posts, hits and UTF-16 text budget scanned by Find in thread.</summary>
    internal ReaderFindLimits ReaderFindLimitsPreference
    {
        get => _readerFindLimits;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            ReaderFindLimits next = new(
                Math.Clamp(value.MaxPosts, Config.ReaderFindMaxPostsMinimum, Config.ReaderFindMaxPostsMaximum),
                Math.Clamp(value.MaxHits, Config.ReaderFindMaxHitsMinimum, Config.ReaderFindMaxHitsMaximum),
                Math.Clamp(value.MaxTextBytes,
                    Config.ReaderFindMaxTextMiBMinimum * 1024L * 1024L,
                    Config.ReaderFindMaxTextMiBMaximum * 1024L * 1024L));
            if (_readerFindLimits == next) return;
            _readerFindLimits = next;
            RefreshThreadFindVisibility();
        }
    }
}
