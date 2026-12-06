using System;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;

namespace MeowChan;

public partial class ArchivePage
{
    internal static string ReaderHeaderMetadata(int postCount, DateTimeOffset? captured, DateTimeOffset now) =>
        captured is { } time
            ? Texts.Count("archive.reader.header.posts", postCount) + " · " + TimestampText.List(time, now)
            : Texts.T("archive.mediaOnly");

    private void RefreshReaderHeaderMetadata(string viewStatus, DateTimeOffset now)
    {
        string? detail = null;
        if (_thread is { } thread)
        {
            int count = thread.PostCount;
            DateTimeOffset? captured = thread.Summary.LastCapturedAt;
            _headerThreadMetadata = captured is { } time
                ? Texts.Count("archive.captured", count, TimestampText.List(time, now), count)
                : Texts.T("archive.mediaOnly");
            string source = Texts.T(thread.Summary.SourceState switch
            {
                ThreadSourceState.Archived => "archive.sourceArchived",
                ThreadSourceState.NotFound => "archive.sourceMissing",
                _ => "archive.sourceActive"
            });
            string exact = captured is { } timestamp
                ? Texts.Count("archive.captured", count, TimestampText.Detail(timestamp), count)
                : _headerThreadMetadata;
            detail = exact + " · " + source + viewStatus;
            ArchiveReaderStatus.Text = "· " + ReaderHeaderMetadata(count, captured, now) + viewStatus;
        }
        else
        {
            _headerThreadMetadata = string.Empty;
            ArchiveReaderStatus.Text = string.Empty;
        }
        ToolTip.SetTip(ArchiveReaderStatus, detail == null ? null : detail + Environment.NewLine + Texts.T("archive.partial"));
        AutomationProperties.SetHelpText(ArchiveReaderStatus, detail ?? string.Empty);
        RefreshArchiveHeaderContext();
    }
}
