using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private const string ThreadListCommandId = "archive.thread-list.toggle";
    private bool _threadListHidden;
    private bool _largeListShown;
    private bool _largeListRevealPending;
    private CancellationTokenSource? _largeListReveal;

    /// <summary>Saves the switch (Config.ArchiveThreadListHidden); set by the window.</summary>
    internal Func<bool, Task>? SaveThreadListHiddenAsync { get; set; }
    internal Func<bool, Task>? SaveLargeReaderThreadListShownAsync { get; set; }
    internal Action<ResourceId, ThreadReveal>? LargeReaderListRevealed { get; set; }

    internal bool ReaderLargeThreadListShownPreference
    {
        get => _largeListShown;
        set { if (_largeListShown == value) return; _largeListShown = value; UpdateLayoutMode(); }
    }

    /// <summary>The stored state of the switch; applying it relays the layout.</summary>
    internal bool ArchiveThreadListHiddenPreference
    {
        get => _threadListHidden;
        set { if (_threadListHidden == value) return; _threadListHidden = value; UpdateLayoutMode(); }
    }

    private bool ThreadListHiddenNow => _largeReader ? !_largeListShown : _threadListHidden;
    private bool LargeReaderListWanted => _largeListShown && CanShowArchivePreviewBesideList;
    private bool LargeReaderListBlocked => _largeReader && !LargeReaderListWanted;
    internal bool IsThreadListVisible => ArchiveListPane.IsEffectivelyVisible && !LargeReaderListBlocked;
    internal bool IsThreadListHiddenBySwitch => ThreadListHiddenNow && CanShowArchivePreviewBesideList;

    /// <summary>Whether the reader is wide enough for the thread list and the posts.</summary>
    internal bool CanToggleThreadList => !_ended && CanShowArchivePreviewBesideList;

    private void InitializeThreadListToggle()
    {
        CommandBindings.ShowIconBeforeText(ArchiveThreadListToggle, CommandCatalog.Get(ThreadListCommandId).Icon);
        ArchiveThreadListToggle.Click += (_, e) => { e.Handled = true; ToggleThreadList(); };
    }

    internal void ToggleThreadList()
    {
        if (!CanToggleThreadList) return;
        SetThreadListHidden(!ThreadListHiddenNow);
    }

    /// <summary>The search field and the filter surface live in the list column: a request for either shows the list again.</summary>
    private void ShowThreadListForListCommand()
    {
        if (!_largeReader && _threadListHidden && CanToggleThreadList) SetThreadListHidden(false);
    }

    private void SetThreadListHidden(bool hidden)
    {
        if (ThreadListHiddenNow == hidden) return;
        // The focus leaves a column that is about to collapse: it goes to the reader.
        bool focusInList = hidden && TopLevel.GetTopLevel(ArchiveListPane)?.FocusManager?.GetFocusedElement() is Visual focused
            && focused.GetSelfAndVisualAncestors().Any(visual => ReferenceEquals(visual, ArchiveListPane));
        Func<Task>? keepPosition = _largeReader && !ArchiveMediaTab.IsSelected ? CaptureReaderCountLayoutCorrection() : null;
        if (_largeReader) _largeListShown = !hidden;
        else _threadListHidden = hidden;
        UpdateLayoutMode();
        if (_largeReader) LayoutMediaSidebar(force: true);
        if (keepPosition != null) _ = keepPosition();
        if (focusInList) FocusSelectedPostOrList();
        if (_largeReader && SaveLargeReaderThreadListShownAsync is { } saveLarge)
            OpenActions.Start(() => saveLarge(!hidden), "reader.threadList.save");
        else if (!_largeReader && SaveThreadListHiddenAsync is { } save)
            OpenActions.Start(() => save(hidden), "archive.threadList.save");
    }

    /// <summary>Visibility, state, tooltip and name of the switch; called by the layout and by the language refresh.</summary>
    private void RefreshThreadListToggle()
    {
        DescribeThreadListHeader();
        if (ArchiveThreadListToggle is not { } button) return;
        bool offered = CanToggleThreadList;
        bool listShown = !IsThreadListHiddenBySwitch;
        if (button.IsVisible != offered) button.IsVisible = offered;
        if (button.IsChecked != listShown) button.IsChecked = listShown;
        string label = CommandCatalog.Label(ThreadListCommandId);
        string compact = Texts.T("archive.threadList.compact");
        if (!Equals(button.Content, compact)) button.Content = compact;
        string tip = CommandBindings.Tooltip(ThreadListCommandId, null, Texts.T(listShown ? "archive.threadList.hide" : "archive.threadList.show"));
        ReaderSidebarToggles.Describe(button, label, tip);
    }

    /// <summary>The command of the switch (a user shortcut); the window registers it for the embedded archive.</summary>
    internal void ToggleThreadListByShortcut() => ToggleThreadList();

    private void RequestLargeReaderListReveal()
    {
        _largeListRevealPending = true;
        QueueLargeReaderListReveal();
    }

    private void QueueLargeReaderListReveal()
    {
        if (!_largeListRevealPending || _largeListReveal != null || _ended || !_largeReader || LargeReaderListBlocked || _busy || _runningList != null
            || _contentCancellation != null) return;
        _largeListRevealPending = false;
        Dispatcher.UIThread.Post(() => OpenActions.Start(RevealLargeReaderListAsync, "reader.threadList.reveal"), DispatcherPriority.Loaded);
    }

    private async Task RevealLargeReaderListAsync()
    {
        if (_ended || !_largeReader || LargeReaderListBlocked || _largeListReveal != null) return;
        if (_busy || _runningList != null || _contentCancellation != null) { _largeListRevealPending = true; return; }
        using CancellationTokenSource reveal = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _largeListReveal = reveal;
        try
        {
            if (_selectedThread is { } thread)
            {
                if (!SelectOnlyThread(thread))
                {
                    ThreadReveal result = await RevealThreadInListAsync(thread, reveal.Token, () => _selectedThread == thread, preserveReader: true);
                    if (!reveal.IsCancellationRequested)
                    {
                        if (_selectedThread == thread) LargeReaderListRevealed?.Invoke(thread, result);
                        else _largeListRevealPending = true;
                    }
                }
            }
            else if (!_listLoaded) await LoadListAsync(applicationToken: reveal.Token, preserveReader: true);
            if (!reveal.IsCancellationRequested) NotifyArchiveMediaCountsChanged();
        }
        finally
        {
            if (ReferenceEquals(_largeListReveal, reveal))
            {
                _largeListReveal = null;
                QueueLargeReaderListReveal();
            }
        }
    }

    private void CancelLargeReaderListReveal()
    {
        _largeListRevealPending = false;
        _largeListReveal?.Cancel();
        _largeListReveal = null;
    }
}
