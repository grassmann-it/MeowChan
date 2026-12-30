using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan;

// Quick settings popovers (R7): the shell's side of QuickSettingsHost. A change from a popover takes the path every direct
// preference takes (the view-preferences write: merged into the confirmed configuration, coalesced, persisted, retried), is
// applied to the reader and gallery at once, and the settings page, when it exists, shows the confirmed value in that editor.
public partial class MainWindow
{
    private QuickSettingsHost CreateQuickSettingsHost(bool reader = false) => new()
    {
        CurrentConfig = () => _config,
        SaveAsync = SaveQuickSettingsAsync,
        // A change saved while closing (S4 F3) refreshes nothing: the settings page has ended its lifetime.
        Applied = ids => { if (!_isClosing) _settingsEditor?.RefreshConfirmedSettings(ids); },
        ShowAllSettings = reader ? ShowReaderSettingsAt : ShowSettingsAt
    };

    // S4 F3: a change still waiting when the app quits (the popover flushes when it closes, CloseApplicationAsync flushes both reader
    // appliers) is saved while closing too: the session takes view-preference writes until it seals its final writes (session-stop),
    // which comes after the final preferences were awaited. Only applying it to the closing gallery is left out. After the seal the
    // session itself refuses the write, and the applier reports and drops it as any failed save.
    private async Task SaveQuickSettingsAsync(Action<Config> change)
    {
        await _session.SaveViewPreferencesAsync(change);
        if (_isClosing) return;
        // The Booru bar saves its state, view and height through here: an open Settings page follows them where its boxes are untouched.
        _settingsEditor?.RefreshConfirmedBooruGalleryDock();
        if (ThemeRuntime.NeedsApply(_config)) ThemeRuntime.TryApplyConfiguration(_config, out _);
        ApplyGalleryPreferences();
        ConfigureMediaPanel();
    }

    private sealed record PendingSettingsTarget(int Revision, Func<SettingsEditor, bool> Apply);
    private int _settingsRevealRevision;
    private int _scheduledSettingsRevealRevision;
    private bool _navigatingWithSettingsTarget;
    private bool _settingsActivationPendingWhileHidden;
    private PendingSettingsTarget? _pendingSettingsReveal;

    private bool IsSettingsSurfaceActive() =>
        !_isClosing && IsVisible && WindowState != WindowState.Minimized
        && _selectedPage == WorkspacePage.Settings && SettingsPageHost.IsEffectivelyVisible;

    /// <summary>
    /// "Link folder…" of the empty Media page: the settings page at the media folders group (Storage and limits), with the dialog of "Add folder…"
    /// opened. The folder flow itself is the group's own; this only takes the person there and starts it.
    /// </summary>
    private void ShowLinkFolderFlow() =>
        OpenSettingsField(SettingsFieldId.MediaFolders, beginAddFolderSource: true);

    /// <summary>"All settings" of a popover: the settings page, with the control of the setting <paramref name="fieldId"/> revealed.</summary>
    private void ShowSettingsAt(string? fieldId) => OpenSettingsAt(fieldId, null);

    /// <summary>Booru tab-title settings deep link: opens Settings through the same deferred placeholder path and selects the source.</summary>
    private void ShowTabSettings(string? fieldId, string? booruSourceKey) => OpenSettingsAt(fieldId, booruSourceKey);

    private void OpenSettingsAt(string? fieldId, string? booruSourceKey) =>
        OpenSettingsField(fieldId, booruSourceKey);

    private bool OpenSettingsField(string? fieldId, string? booruSourceKey = null, bool beginAddFolderSource = false,
        bool activateArchive = true, bool preserveReader = false, bool ignoreReaderOverlay = false, Action? onOpened = null) =>
        OpenSettingsWithTarget(
            fieldId == null ? null : editor => ApplySettingsFieldReveal(editor, fieldId, booruSourceKey, beginAddFolderSource),
            activateArchive: activateArchive, preserveReader: preserveReader, ignoreReaderOverlay: ignoreReaderOverlay, onOpened: onOpened);

    private bool OpenSettingsWithAction(Func<SettingsEditor, bool> apply, bool activateArchive = true,
        bool preserveReader = false, bool ignoreReaderOverlay = false, Action? onOpened = null) =>
        OpenSettingsWithTarget(apply, activateArchive: activateArchive, preserveReader: preserveReader,
            ignoreReaderOverlay: ignoreReaderOverlay, onOpened: onOpened);

    private bool OpenSettingsWithTarget(Func<SettingsEditor, bool>? apply, bool activateArchive = true,
        bool preserveReader = false, bool ignoreReaderOverlay = false, Action? onOpened = null)
    {
        int previousRevision = _settingsRevealRevision;
        PendingSettingsTarget? previousTarget = _pendingSettingsReveal;
        int revision = ++_settingsRevealRevision;
        _pendingSettingsReveal = apply == null ? null : new PendingSettingsTarget(revision, apply);
        bool opened;
        bool wasNavigatingWithTarget = _navigatingWithSettingsTarget;
        _navigatingWithSettingsTarget = true;
        try
        {
            opened = OpenSettingsPage(activateArchive: activateArchive, preserveReader: preserveReader,
                ignoreReaderOverlay: ignoreReaderOverlay);
        }
        finally { _navigatingWithSettingsTarget = wasNavigatingWithTarget; }
        if (!opened)
        {
            if (_settingsRevealRevision == revision)
            {
                _settingsRevealRevision = previousRevision;
                _pendingSettingsReveal = previousTarget;
            }
            return false;
        }
        onOpened?.Invoke();
        if (IsSettingsSurfaceActive() && _settingsEditor is { } editor
            && _pendingSettingsReveal is { Revision: int pendingRevision } && pendingRevision == revision)
            SchedulePendingSettingsReveal(editor, revision);
        return true;
    }

    private void ClearPendingSettingsReveal()
    {
        ++_settingsRevealRevision;
        _scheduledSettingsRevealRevision = 0;
        _pendingSettingsReveal = null;
        _settingsActivationPendingWhileHidden = false;
    }

    private void ResumeDeferredSettingsActivation()
    {
        if (!_settingsActivationPendingWhileHidden && _pendingSettingsReveal == null) return;
        if (!IsSettingsSurfaceActive() || _settingsEditor == null) return;
        _settingsActivationPendingWhileHidden = false;
        ActivateSettingsEditor();
    }

    private bool TrySchedulePendingSettingsReveal(SettingsEditor editor)
    {
        if (_pendingSettingsReveal is not { } pending || pending.Revision != _settingsRevealRevision) return false;
        SchedulePendingSettingsReveal(editor, pending.Revision);
        return true;
    }

    private void SchedulePendingSettingsReveal(SettingsEditor editor, int revision)
    {
        if (_scheduledSettingsRevealRevision == revision) return;
        _scheduledSettingsRevealRevision = revision;
        IInputElement? originFocus = FocusManager?.GetFocusedElement();
        // Plan after attach/layout with revision and focus checks so SettingsPageHost needs no extra synchronous UpdateLayout.
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || _selectedPage != WorkspacePage.Settings || _settingsEditor is not { } current
                || !ReferenceEquals(current, editor) || _pendingSettingsReveal is not { } pending
                || pending.Revision != revision || revision != _settingsRevealRevision) return;
            if (!IsSettingsSurfaceActive())
            {
                // Keep the pending target until the first visible, active visit on Settings.
                _scheduledSettingsRevealRevision = 0;
                _settingsActivationPendingWhileHidden = true;
                return;
            }
            _pendingSettingsReveal = null;
            _settingsActivationPendingWhileHidden = false;
            IInputElement? currentFocus = FocusManager?.GetFocusedElement();
            if (currentFocus != null && !ReferenceEquals(currentFocus, originFocus) && current.IsKeyboardFocusWithin) return;
            if (!pending.Apply(current))
                FocusDefaultSettingsControl(current);
        }, DispatcherPriority.Loaded);
    }

    private static bool ApplySettingsFieldReveal(SettingsEditor editor, string fieldId, string? booruSourceKey,
        bool beginAddFolderSource = false)
    {
        if (booruSourceKey != null) editor.SelectBooruTabSource(booruSourceKey);
        if (!editor.RevealSetting(fieldId,
            temporaryHighlight: fieldId is SettingsFieldId.PhotoHashEnabled or SettingsFieldId.PhotoHashVideoPostersEnabled))
            return false;
        if (beginAddFolderSource) editor.BeginAddFolderSource();
        return true;
    }
}
