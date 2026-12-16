using System;
using System.Threading.Tasks;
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
        if (ThemeRuntime.NeedsApply(_config)) ThemeRuntime.TryApplyConfiguration(_config, out _);
        ApplyGalleryPreferences();
        ConfigureMediaPanel();
    }

    private sealed record PendingSettingsReveal(int Revision, string FieldId, string? BooruSourceKey, bool BeginAddFolderSource = false);
    private int _settingsRevealRevision;
    private PendingSettingsReveal? _pendingSettingsReveal;

    /// <summary>
    /// "Link folder…" of the empty Media page: the settings page at the media folders group (Storage and limits), with the dialog of "Add folder…"
    /// opened. The folder flow itself is the group's own; this only takes the person there and starts it.
    /// </summary>
    private void ShowLinkFolderFlow()
    {
        if (!OpenSettingsPage()) return;
        RevealSettingsField(SettingsFieldId.MediaFolders, beginAddFolderSource: true);
    }

    /// <summary>"All settings" of a popover: the settings page, with the control of the setting <paramref name="fieldId"/> revealed.</summary>
    private void ShowSettingsAt(string? fieldId) => OpenSettingsAt(fieldId, null);

    /// <summary>Booru tab-title settings deep link: opens Settings through the same deferred placeholder path and selects the source.</summary>
    private void ShowTabSettings(string? fieldId, string? booruSourceKey) => OpenSettingsAt(fieldId, booruSourceKey);

    private void OpenSettingsAt(string? fieldId, string? booruSourceKey)
    {
        if (!OpenSettingsPage()) return;
        RevealSettingsField(fieldId, booruSourceKey);
    }

    private void ClearPendingSettingsReveal()
    {
        ++_settingsRevealRevision;
        _pendingSettingsReveal = null;
    }

    private void RevealSettingsField(string? fieldId, string? booruSourceKey = null, bool beginAddFolderSource = false)
    {
        int revision = ++_settingsRevealRevision;
        if (fieldId == null)
        {
            _pendingSettingsReveal = null;
            return;
        }
        if (_settingsEditor == null)
        {
            _pendingSettingsReveal = new PendingSettingsReveal(revision, fieldId, booruSourceKey, beginAddFolderSource);
            return;
        }
        _pendingSettingsReveal = null;
        // The page takes its own first focus while it is shown; the reveal comes after it.
        Dispatcher.UIThread.Post(() =>
        {
            if (_isClosing || _selectedPage != WorkspacePage.Settings || revision != _settingsRevealRevision
                || _settingsEditor is not { } editor) return;
            ApplySettingsFieldReveal(editor, fieldId, booruSourceKey, beginAddFolderSource);
        }, DispatcherPriority.Loaded);
    }

    private bool TryApplyPendingSettingsReveal(SettingsEditor editor)
    {
        if (_pendingSettingsReveal is not { } pending || pending.Revision != _settingsRevealRevision) return false;
        _pendingSettingsReveal = null;
        // Attach the newly constructed editor to the visual tree before RevealSetting captures its TopLevel/focus.
        SettingsPageHost.UpdateLayout();
        ApplySettingsFieldReveal(editor, pending.FieldId, pending.BooruSourceKey, pending.BeginAddFolderSource);
        return true;
    }

    private static void ApplySettingsFieldReveal(SettingsEditor editor, string fieldId, string? booruSourceKey,
        bool beginAddFolderSource = false)
    {
        if (booruSourceKey != null) editor.SelectBooruTabSource(booruSourceKey);
        editor.RevealSetting(fieldId,
            temporaryHighlight: fieldId is SettingsFieldId.PhotoHashEnabled or SettingsFieldId.PhotoHashVideoPostersEnabled);
        if (beginAddFolderSource) editor.BeginAddFolderSource();
    }
}
