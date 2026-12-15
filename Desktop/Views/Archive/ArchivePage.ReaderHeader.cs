using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;

namespace MeowChan;

public partial class ArchivePage
{
    private MainWindow? _readerStatusOwner;
    private ThreadRow? _readerStatusRow;
    private string? _readerStatusLanguage;
    private IReadOnlyList<LanguageInfo>? _readerStatusLanguages;
    private string _readerCaptureText = string.Empty;

    internal Action? MediaReturn { get; set; }
    private string _mediaReturnLabelKey = "nav.media";
    internal string MediaReturnLabel => Texts.T(_mediaReturnLabelKey);

    internal void ShowMediaReturn(bool visible, string labelKey = "nav.media")
    {
        ArchiveMediaReturn.IsVisible = visible;
        UpdateReaderOriginChrome();
        if (_mediaReturnLabelKey == labelKey) return;
        _mediaReturnLabelKey = labelKey;
        ApplyMediaReturnLabel();
    }

    private void ApplyMediaReturnLabel()
    {
        CommandBindings.ApplyLabeled(ArchiveMediaReturn, "media.return", MediaReturnLabel);
        if (ArchiveMediaReturn.Content is IconLabel label) label.LabelGap = WorkspaceMetrics.IconTextGapCompact;
    }

    private Button ReaderOriginButton => ArchiveGalleryReturn.IsVisible ? ArchiveGalleryReturn
        : ArchiveMediaReturn.IsVisible ? ArchiveMediaReturn : ArchiveCloseReader;

    private void UpdateReaderOriginChrome()
    {
        ReaderHeaderBar.UseOriginLayout = _largeReader;
        ReaderHeaderBar.Classes.Set("reader-origin-header", _largeReader);
        ArchiveCloseReader.IsVisible = _largeReader && !ArchiveMediaReturn.IsVisible && !ArchiveGalleryReturn.IsVisible;
    }
    private void OnMediaReturnClick(object? sender, RoutedEventArgs e) => MediaReturn?.Invoke();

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
            string source = ReaderSourceLabel(thread.Summary.SourceState);
            string exact = captured is { } timestamp
                ? Texts.Count("archive.captured", count, TimestampText.Detail(timestamp), count)
                : Texts.T("archive.mediaOnly");
            detail = exact + " · " + source + viewStatus;
            _readerCaptureText = ReaderHeaderMetadata(count, captured, now) + viewStatus;
        }
        else
        {
            _readerCaptureText = string.Empty;
        }
        RefreshLargeReaderPosition();
        ReaderHeaderMetadataLine.IsVisible = detail != null;
        ArchiveReaderTitle.TipSuffix = detail == null ? null : "· " + _readerCaptureText + Environment.NewLine + detail;
        ToolTip.SetTip(ArchiveReaderStatus, detail == null ? null : detail + Environment.NewLine + Texts.T("archive.partial"));
        AutomationProperties.SetHelpText(ArchiveReaderStatus, detail ?? string.Empty);
        RefreshReaderDownloadStatus();
        RefreshReaderWindowThreadTitle();
    }

    private static string ReaderSourceLabel(ThreadSourceState state) => Texts.T(state switch
    {
        ThreadSourceState.Archived => "archive.sourceArchived",
        ThreadSourceState.NotFound => "archive.sourceMissing",
        _ => "archive.sourceActive"
    });

    private void RefreshLargeReaderPosition()
    {
        string position = _largeReader && _readerPostId is { } id ? "#" + id + " · " : string.Empty;
        string metadata = _readerCaptureText.Length == 0 ? string.Empty : "· " + position + _readerCaptureText;
        if (ArchiveReaderStatus.Text != metadata) ArchiveReaderStatus.Text = metadata;
    }

    private void InitializeReaderDownloadStatus()
    {
        ThreadStatus status = ArchiveReaderThreadStatus;
        AutomationProperties.SetAutomationId(status.MenuButton, "ReaderDownloadStatus");
        status.CreateMenu = BuildReaderDownloadMenu;
        status.BeforeOpenMenu = () => CloseReaderThreadMenu();
        bool observing = false;
        int refreshQueued = 0;
        List<Visual> ancestors = new();
        ArchiveReaderPane.AttachedToVisualTree += (_, _) =>
        {
            if (_ended || TopLevel.GetTopLevel(ArchiveReaderPane) is not MainWindow owner) return;
            _readerStatusOwner = owner;
            foreach (Visual ancestor in ArchiveReaderPane.GetSelfAndVisualAncestors())
            {
                ancestors.Add(ancestor);
                ancestor.PropertyChanged += VisibilityChanged;
            }
            Observe();
        };
        ArchiveReaderPane.DetachedFromVisualTree += (_, _) => Detach();
        _lifetime.Token.Register(Detach);

        void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty) Observe();
        }

        void OnProjectionPublished()
        {
            if (Interlocked.Exchange(ref refreshQueued, 1) != 0) return;
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref refreshQueued, 0);
                if (observing) RefreshReaderDownloadStatus();
            }, DispatcherPriority.Background);
        }

        void Observe()
        {
            if (_readerStatusOwner is not { } owner) return;
            bool visible = !_ended && ArchiveReaderPane.IsEffectivelyVisible;
            if (visible == observing) return;
            observing = visible;
            if (visible)
            {
                owner.SessionHost.ProjectionPublished += OnProjectionPublished;
                RefreshReaderDownloadStatus();
            }
            else owner.SessionHost.ProjectionPublished -= OnProjectionPublished;
        }

        void Detach()
        {
            foreach (Visual ancestor in ancestors) ancestor.PropertyChanged -= VisibilityChanged;
            ancestors.Clear();
            if (observing && _readerStatusOwner is { } owner) owner.SessionHost.ProjectionPublished -= OnProjectionPublished;
            observing = false;
            _readerStatusOwner = null;
            status.CloseMenu();
        }
    }

    private ThreadRow? ReaderStatusRow(DesktopSessionProjection? projection)
    {
        var entry = !_ended && _thread?.Summary.Id is { } id
            ? projection?.View.Threads.FirstOrDefault(watch => watch.Snapshot.Id == id) : null;
        if (entry == null)
        {
            _readerStatusRow = null;
            return null;
        }
        if (_readerStatusOwner?.FindPublishedThreadStatusRow(entry) is { } published) return published;
        if (_readerStatusRow?.WatchId != entry.WatchId) _readerStatusRow = new ThreadRow(entry, showsNextCheck: false);
        else if (!ReferenceEquals(_readerStatusRow.Snapshot, entry.Snapshot)
            || _readerStatusLanguage != Texts.Language || !ReferenceEquals(_readerStatusLanguages, Texts.Languages))
            _readerStatusRow.UpdateSnapshot(entry);
        _readerStatusLanguage = Texts.Language;
        _readerStatusLanguages = Texts.Languages;
        return _readerStatusRow;
    }

    private void RefreshReaderDownloadStatus()
    {
        if (_ended || !ArchiveReaderPane.IsEffectivelyVisible) return;
        DesktopSessionProjection? projection = _readerStatusOwner?.SessionHost.Projection;
        ThreadRow? row = ReaderStatusRow(projection);
        var summary = _thread?.Summary;
        bool loading = projection?.View.State == DesktopSessionState.Starting;
        ArchiveReaderThreadStatus.Present(row != null ? (summary?.Id, row.WatchId) : (summary?.Id, 0L), summary == null ? null
            : ThreadStatusPresenter.Present(row, projection?.IsPaused == true, summary.SourceState, summary.LastCapturedAt, loading));
    }

    private bool CloseReaderDownloadMenu() => ArchiveReaderThreadStatus.CloseMenu();
}
