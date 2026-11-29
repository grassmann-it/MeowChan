using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Desktop;
using Serilog;

namespace MeowChan;

public partial class MainWindow
{
    private StackPanel? _admissionLinkStrip;
    private readonly AdmissionReveal _admissionReveal = new();
    // How long a just added watch may take to appear in the rows (the projection is applied in slices); after that nothing is moved.
    private const int RevealWindowMilliseconds = 8000;

    internal StackPanel? AdmissionLinkStripForTests => _admissionLinkStrip;

    private void RefreshAdmissionDuplicateLinks(bool problemsOnly)
    {
        if (_admissionLinkStrip == null) return;
        _admissionLinkStrip.Children.Clear();
        foreach (AdmissionFeedback known in _admissionResults
                     .Where(item => !problemsOnly && item.Status == AdmissionStatus.AlreadyPresent && item.WatchId != null).Take(MaxDuplicateLinks))
            _admissionLinkStrip.Children.Add(CreateShowInListLink(known));
        _admissionLinkStrip.IsVisible = _admissionLinkStrip.Children.Count > 0;
    }

    // ---- DL-02: the new row ---------------------------------------------------------------------------------------------------

    /// <summary>Remembers the first watch the finished Add created, so its row is selected and shown as soon as the rows have it.</summary>
    private void RequestAdmissionReveal()
    {
        long? first = _admissionResults.FirstOrDefault(item => item.Status == AdmissionStatus.Added && item.WatchId != null)?.WatchId;
        _admissionReveal.Request(first, Environment.TickCount64, RevealWindowMilliseconds);
        TryRevealAdmittedWatch();
    }

    /// <summary>
    /// Selects the pending watch's row and scrolls it into view; called when an Add finishes and after every completed row frame (the
    /// projection reaches the rows in slices, so the row often is not there yet). The keyboard focus is never moved: the user
    /// adds the next address from the same field.
    /// </summary>
    private void TryRevealAdmittedWatch()
    {
        // Called from the end of a row frame: a failing reveal must never abandon that frame.
        try { RevealAdmittedWatch(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _admissionReveal.Cancel();
            Log.Warning(error, "The row of the new watch could not be shown.");
        }
    }

    private void RevealAdmittedWatch()
    {
        if (_admissionReveal.WatchId is not long id) return;
        bool pageReady = !_isClosing && _selectedPage == WorkspacePage.Downloads && !_largeReaderOpen && (_gallery == null || _gallerySuspended);
        bool isThread = _threadRows.TryGetValue(id, out ThreadRow? thread);
        BoardRow? board = null;
        bool isBoard = !isThread && _boardRows.TryGetValue(id, out board);
        // Only a row that exists is looked up in the (linear) visible lists.
        bool visible = isThread ? VisibleThreads.Contains(thread!) : isBoard && VisibleBoards.Contains(board!);
        AdmissionRevealStep step = _admissionReveal.Next(Environment.TickCount64, pageReady, _sessionRowsApplying, isThread, isBoard, visible);
        if (step is not (AdmissionRevealStep.ShowThread or AdmissionRevealStep.ShowBoard)) return;
        bool showThread = step == AdmissionRevealStep.ShowThread;
        bool fieldHadFocus = UrlInput.IsKeyboardFocusWithin;
        object row = showThread ? thread! : board!;
        DownloadsTabs.SelectedIndex = showThread ? 0 : 1;
        DataGrid grid = DownloadList(!showThread);
        grid.SelectedItem = row;
        grid.ScrollIntoView(row, null);
        // The grid of a tab that was just switched to may not be measured yet: once more after layout.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isClosing && ReferenceEquals(grid.SelectedItem, row)) grid.ScrollIntoView(row, null);
        }, DispatcherPriority.Background);
        if (fieldHadFocus && !UrlInput.IsKeyboardFocusWithin) UrlInput.Focus();
    }
}
