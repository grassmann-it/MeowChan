using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Interfaces;

namespace MeowChan;

public partial class ArchivePage
{
    private DesktopSessionHost? _readerDownloadSession;
    private Button? _readerDownloadChip;
    private TextBlock? _readerDownloadLabel;
    private MenuItem? _readerDownloadNote;
    private long? _readerDownloadMenuWatchId;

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
            string source = Texts.T(thread.Summary.SourceState switch
            {
                ThreadSourceState.Archived => "archive.sourceArchived",
                ThreadSourceState.NotFound => "archive.sourceMissing",
                _ => "archive.sourceActive"
            });
            string exact = captured is { } timestamp
                ? Texts.Count("archive.captured", count, TimestampText.Detail(timestamp), count)
                : Texts.T("archive.mediaOnly");
            detail = exact + " · " + source + viewStatus;
            ArchiveReaderStatus.Text = "· " + ReaderHeaderMetadata(count, captured, now) + viewStatus;
        }
        else
        {
            ArchiveReaderStatus.Text = string.Empty;
        }
        ReaderHeaderMetadataLine.IsVisible = detail != null;
        ToolTip.SetTip(ArchiveReaderStatus, detail == null ? null : detail + Environment.NewLine + Texts.T("archive.partial"));
        AutomationProperties.SetHelpText(ArchiveReaderStatus, detail ?? string.Empty);
        RefreshReaderDownloadStatus();
        RefreshReaderWindowThreadTitle();
    }

    private void InitializeReaderDownloadStatus()
    {
        TextBlock label = new() { TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
        label.Classes.Add("tnum");
        Button chip = new()
        {
            Classes = { "chip", "chip-compact" },
            Content = WorkspaceIcons.WithFlyoutChevron(label, compact: true),
            Margin = new Thickness(WorkspaceMetrics.Space4, 0, 0, 0),
            IsVisible = false
        };
        PopupToggle.Prepare(chip, "ReaderDownloadStatus");
        chip.Focusable = true;
        chip.Click += OnReaderDownloadStatusClick;
        DockPanel.SetDock(chip, Dock.Right);
        // Measure the chip before the passive text so it remains reachable when the header is narrow.
        ReaderHeaderMetadataLine.Children.Insert(0, chip);
        _readerDownloadChip = chip;
        _readerDownloadLabel = label;

        ArchiveReaderPane.AttachedToVisualTree += (_, _) =>
        {
            if (_ended || TopLevel.GetTopLevel(ArchiveReaderPane) is not MainWindow owner) return;
            _readerDownloadSession = owner.SessionHost;
            _readerDownloadSession.ProjectionPublished += OnProjectionPublished;
            RefreshReaderDownloadStatus();
        };
        ArchiveReaderPane.DetachedFromVisualTree += (_, _) => Detach();
        _lifetime.Token.Register(Detach);

        void OnProjectionPublished() => Dispatcher.UIThread.Post(RefreshReaderDownloadStatus, DispatcherPriority.Background);

        void Detach()
        {
            if (_readerDownloadSession != null) _readerDownloadSession.ProjectionPublished -= OnProjectionPublished;
            _readerDownloadSession = null;
            chip.IsVisible = false;
            CloseReaderDownloadMenu();
        }
    }

    private DesktopThreadEntry? ReadReaderDownloadWatch(out bool paused)
    {
        DesktopSessionProjection? projection = _readerDownloadSession?.Projection;
        paused = projection?.IsPaused == true;
        return !_ended && _thread?.Summary.Id is { } id
            ? projection?.View.Threads.FirstOrDefault(entry => entry.Snapshot.Id == id)
            : null;
    }

    private void RefreshReaderDownloadStatus()
    {
        if (_readerDownloadChip is not { } chip || _readerDownloadLabel is not { } label) return;
        DesktopThreadEntry? watch = ReadReaderDownloadWatch(out bool paused);
        chip.IsVisible = watch != null;
        if (_readerDownloadMenuWatchId != null && _readerDownloadMenuWatchId != watch?.WatchId) CloseReaderDownloadMenu();
        if (watch == null) return;

        ThreadSnapshot snapshot = watch.Snapshot;
        string progress = Texts.T("reader.download.progress", snapshot.Work?.SavedMedia ?? snapshot.CompletedMedia,
            snapshot.Work?.ActiveMediaCount ?? snapshot.SelectedMedia);
        if (label.Text != progress)
        {
            label.Text = progress;
            AutomationProperties.SetName(chip, progress);
            ToolTip.SetTip(chip, progress);
        }
        if (_readerDownloadNote is not { Header: TextBlock note } item) return;
        string last = TimestampText.Detail(snapshot.LastCheckAtUtc) ?? Texts.T("readerThreadInfo.fact.never");
        string? next = ThreadRow.FormatNextCheck(snapshot, paused, DateTimeOffset.UtcNow).Length > 0
            ? TimestampText.Detail(snapshot.NextCheckAtUtc) : null;
        string details = string.Join(Environment.NewLine, progress, Texts.T("detail.infoLastCheck") + " · " + last,
            Texts.T("detail.infoNextCheck") + " · " + (next ?? "—"));
        if (note.Text == details) return;
        note.Text = details;
        AutomationProperties.SetName(item, details);
        ToolTip.SetTip(item, details);
    }

    private bool CloseReaderDownloadMenu() => _readerDownloadChip is { } chip && PopupToggle.Close(chip);

    private void OnReaderDownloadStatusClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button chip || PopupToggle.ConsumeActivation(chip) || !ThreadMenuReady
            || ReadReaderDownloadWatch(out _) is not { } watch) return;

        CloseReaderThreadMenu();
        MenuItem note = MediaMenuBuilder.Note(string.Empty);
        _readerDownloadNote = note;
        _readerDownloadMenuWatchId = watch.WatchId;
        ContextMenu menu = new()
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            ItemsSource = new Control[] { note, new Separator() }.Concat(BuildReaderDownloadMenuItems(watch)).ToArray()
        };
        AutomationProperties.SetName(menu, Texts.T("detail.infoDownloadStatus"));
        RefreshReaderDownloadStatus();
        chip.ContextMenu = menu;
        PopupToggle.Track(chip, menu);
        menu.Closed += (_, _) =>
        {
            _readerDownloadNote = null;
            _readerDownloadMenuWatchId = null;
            if (ReferenceEquals(chip.ContextMenu, menu)) chip.ContextMenu = null;
            ReturnFocusFromToolbarPopup(chip, ReaderToolbar, ArchiveReaderPane, () => FocusReaderThreadMenu(chip));
        };
        menu.Open(chip);
    }
}
