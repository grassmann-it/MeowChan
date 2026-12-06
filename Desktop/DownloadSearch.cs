using System;
using System.Collections.Generic;

namespace MeowChan.Desktop;

internal enum DownloadStatusFilter { All, Active, Waiting, Problems }

/// <summary>Literal, local-only search over values already present in session snapshots.</summary>
internal static class DownloadSearch
{
    internal static DownloadStatusFilter StatusOf(ThreadRow row) =>
        row.HasProblem ? DownloadStatusFilter.Problems
        : row.IsWaitingStatus ? DownloadStatusFilter.Waiting
        : DownloadStatusFilter.Active;

    internal static DownloadStatusFilter StatusOf(BoardRow row) =>
        row.HasProblem ? DownloadStatusFilter.Problems
        : row.IsWaitingStatus ? DownloadStatusFilter.Waiting
        : DownloadStatusFilter.Active;

    internal static bool MatchesStatus(ThreadRow row, DownloadStatusFilter filter) =>
        filter == DownloadStatusFilter.All || StatusOf(row) == filter;

    internal static bool MatchesStatus(BoardRow row, DownloadStatusFilter filter) =>
        filter == DownloadStatusFilter.All || StatusOf(row) == filter;

    internal static (int All, int Active, int Waiting, int Problems) CountByStatus(IEnumerable<ThreadRow> rows)
    {
        int all = 0, active = 0, waiting = 0, problems = 0;
        if (rows is IReadOnlyList<ThreadRow> list)
        {
            for (int index = 0; index < list.Count; index++)
            {
                all++;
                switch (StatusOf(list[index]))
                {
                    case DownloadStatusFilter.Problems: problems++; break;
                    case DownloadStatusFilter.Waiting: waiting++; break;
                    default: active++; break;
                }
            }
            return (all, active, waiting, problems);
        }
        foreach (ThreadRow row in rows)
        {
            all++;
            switch (StatusOf(row))
            {
                case DownloadStatusFilter.Problems: problems++; break;
                case DownloadStatusFilter.Waiting: waiting++; break;
                default: active++; break;
            }
        }
        return (all, active, waiting, problems);
    }

    internal static (int All, int Active, int Waiting, int Problems) CountByStatus(IEnumerable<BoardRow> rows)
    {
        int all = 0, active = 0, waiting = 0, problems = 0;
        if (rows is IReadOnlyList<BoardRow> list)
        {
            for (int index = 0; index < list.Count; index++)
            {
                all++;
                switch (StatusOf(list[index]))
                {
                    case DownloadStatusFilter.Problems: problems++; break;
                    case DownloadStatusFilter.Waiting: waiting++; break;
                    default: active++; break;
                }
            }
            return (all, active, waiting, problems);
        }
        foreach (BoardRow row in rows)
        {
            all++;
            switch (StatusOf(row))
            {
                case DownloadStatusFilter.Problems: problems++; break;
                case DownloadStatusFilter.Waiting: waiting++; break;
                default: active++; break;
            }
        }
        return (all, active, waiting, problems);
    }

    // Prepare once per capture/search revision, then reuse for every row in a bounded filter pass.
    // The row overloads avoid a params-array allocation and repeated Trim for every progress refresh.
    internal readonly struct Query
    {
        private readonly string _text;
        internal DownloadStatusFilter Status { get; }

        internal Query(string? text) : this(text, DownloadStatusFilter.All) { }

        internal Query(string? text, DownloadStatusFilter status)
        {
            _text = text?.Trim() ?? string.Empty;
            Status = status;
        }

        private bool Contains(string? value) => value?.Contains(_text, StringComparison.OrdinalIgnoreCase) == true;

        // The source name ("8kun", "4chan") is the first word of the Source / board column; a source whose URL uses another
        // host name is found by it as well.
        private bool MatchesText(ThreadRow row) => string.IsNullOrEmpty(_text) || Contains(row.Title) || Contains(row.HostName)
            || Contains(row.BoardName) || Contains(row.Snapshot.Id.Board) || Contains(row.ThreadId) || Contains(row.Url)
            // Status words find the problem rows ("error", "archived"); the compact text adds the hint and pause.
            || Contains(row.Status) || Contains(row.CompactStatus);

        private bool MatchesText(BoardRow row) => string.IsNullOrEmpty(_text) || Contains(row.NiceName) || Contains(row.HostName)
            || Contains(row.Snapshot.Name) || Contains(row.BoardCode) || Contains(row.Url) || Contains(row.Status);

        internal bool Matches(ThreadRow row) => MatchesStatus(row, Status) && MatchesText(row);
        internal bool Matches(BoardRow row) => MatchesStatus(row, Status) && MatchesText(row);
    }
    internal static bool Matches(ThreadRow row, string? query) => new Query(query).Matches(row);
    internal static bool Matches(BoardRow row, string? query) => new Query(query).Matches(row);
    internal static bool Matches(string? query, params string?[] values)
    {
        string text = query?.Trim() ?? string.Empty;
        if (text.Length == 0) return true;
        foreach (string? value in values)
            if (value?.Contains(text, StringComparison.OrdinalIgnoreCase) == true) return true;
        return false;
    }
}
