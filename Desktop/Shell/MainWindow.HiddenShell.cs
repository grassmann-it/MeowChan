using System;
using Avalonia;
using Avalonia.Controls;
using MeowChan.Desktop;

namespace MeowChan;

/// <summary>
/// P-008: while the shell is hidden in the tray or minimized nobody sees the download lists, so a published projection
/// only feeds the tray, its tooltip statistics and urgent notifications. The rows, the counts, the inspector and the
/// side pages are reconciled once with the newest projection when the window is shown again. Selection, focus and
/// scroll position survive because the rows are simply not touched in the meantime.
/// </summary>
public partial class MainWindow
{
    private bool _shellHidden;
    private bool _sessionDirtyWhileHidden;

    /// <summary>Projections the hidden shell skipped instead of reconciling rows (diagnostics and tests).</summary>
    internal int HiddenSessionProjectionsSkipped { get; private set; }

    /// <summary>Row reconciliation frames that were begun (diagnostics and tests).</summary>
    internal int SessionRowFramesBegun { get; private set; }

    internal bool ShellHidden => _shellHidden;

    private void InitializeHiddenShell()
    {
        PropertyChanged += OnHiddenShellPropertyChanged;
        Deactivated += OnPreferenceShellDeactivated;
        PropertyChanged += OnPixelBufferVisibilityChanged;
    }

    private void DisposeHiddenShell()
    {
        PropertyChanged -= OnHiddenShellPropertyChanged;
        Deactivated -= OnPreferenceShellDeactivated;
        PropertyChanged -= OnPixelBufferVisibilityChanged;
        PixelBufferRelease.Shared.SetWindowHidden(false);
    }

    // A window that has never been opened keeps the earlier behavior: the startup restore and headless callers that
    // construct the shell without showing it still get their rows.
    private bool ShellHiddenNow => _hasOpened && (!IsVisible || WindowState == WindowState.Minimized);

    private void OnHiddenShellPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty && e.Property != WindowStateProperty) return;
        UpdateShellHidden();
    }

    private void OnPreferenceShellDeactivated(object? sender, EventArgs e)
    {
        if (!_shellHidden) FlushPendingWorkspacePage();
    }

    private void UpdateShellHidden()
    {
        bool hidden = ShellHiddenNow;
        if (hidden == _shellHidden) return;
        _shellHidden = hidden;
        if (_isClosing) return;
        // P-096 and the tray-only maintenance lane follow every hidden form (tray and taskbar minimize), so a window
        // nobody sees stops hashing completed media and folder sources.
        _session.SetWindowHiddenInTray(hidden);
        UpdatePerformanceSamplingState();
        if (hidden)
        {
            CancelPendingMediaGalleryResolution();
            FlushPendingWorkspacePage();
            return;
        }
        ResumeDownloadsWatcherClock(); // P-090
        if (!_sessionDirtyWhileHidden) return;
        // Exactly one reconciliation with whatever projection is newest by then.
        _sessionDirtyWhileHidden = false;
        _sessionRefresh.RequestImmediate();
    }

    /// <summary>
    /// Restores the main window when the platform asks the running application to reopen (for example a macOS Dock
    /// click after the window was closed, hidden to the tray or minimized). A duplicate process also activates an already
    /// visible window. Never revives a window that has not opened yet or is already closing or shutting down.
    /// </summary>
    internal bool RestoreFromReopen(bool activateVisible = false)
    {
        if (!_hasOpened || _isClosing || _shutdownRunning || _allowClose) return false;
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            if (activateVisible) Activate();
            return activateVisible;
        }
        RestoreWindow();
        return true;
    }

    /// <summary>
    /// Called by <see cref="RefreshSession"/> after the tray and the warnings are current. Returns true when the
    /// hidden shell defers the rest of the frame. A frame that is already being applied finishes (it is bounded and
    /// row commands must not stay blocked), but no further frame is queued behind it.
    /// </summary>
    private bool DeferSessionWhileHidden()
    {
        if (!_shellHidden) return false;
        _sessionDirtyWhileHidden = true;
        HiddenSessionProjectionsSkipped++;
        if (_sessionRowsApplying) PostSessionRowSlice();
        return true;
    }
}
