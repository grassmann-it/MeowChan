using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan;

public partial class MainWindow
{
    private DisabledSourceMatch? _downloadsDisabledSource;
    private string? _downloadsDisabledSourceInput;
    private bool _downloadsDisabledSourceActivating;
    private bool _downloadsDisabledSourceSticky;
    private string? _downloadsDisabledSourceError;
    private bool _admissionDisabledSourceOffered;

    /// <summary>Optional test/smoke seam to resolve a URL to a disabled source without starting real plugin workers.</summary>
    internal Func<string, DisabledSourceMatch?>? FindDisabledSourceForUrlOverrideForTests { get; set; }

    /// <summary>Optional test/smoke seam to substitute the shared source activation call.</summary>
    internal Func<string, string, bool, Task<SourceToggleResult>>? SetSourceEnabledOverrideForTests { get; set; }

    private void InitializeDownloadsDisabledSourceBar()
    {
        DownloadsDisabledSourceIcon.Content = WorkspaceIcons.Create(WorkspaceIcons.SeverityWarning);
        DownloadsDisabledSourceBar.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && IsIntakeEscape(e) && !_downloadsDisabledSourceActivating)
            {
                e.Handled = true;
                HideDownloadsDisabledSourceBar(focusUrlInput: true);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        LocalizeDownloadsDisabledSourceBar();
    }

    private void LocalizeDownloadsDisabledSourceBar()
    {
        WorkspaceIcons.MakeSquare(DownloadsDisabledSourceDismiss, WorkspaceIcons.Close, Texts.T("action.close"));
        RefreshDownloadsDisabledSourceBar();
    }

    private DisabledSourceMatch? FindInlineDisabledSource(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        return FindDisabledSourceForUrlOverrideForTests != null
            ? FindDisabledSourceForUrlOverrideForTests(url)
            : _session.FindDisabledSourceForUrl(url);
    }

    private void OnUrlInputTextChangedForDisabledSource()
    {
        if (_isClosing || _clearingAcceptedInput || _downloadsDisabledSourceActivating) return;
        string text = UrlInput.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            if (!_downloadsDisabledSourceSticky) HideDownloadsDisabledSourceBar();
            return;
        }
        DisabledSourceMatch? match = null;
        foreach (string entry in AddInput.Split(text))
        {
            if (FindInlineDisabledSource(entry) is { } found) { match = found; break; }
        }
        if (match is not null)
        {
            _downloadsDisabledSourceSticky = false;
            ShowDownloadsDisabledSourceBar(match, text);
        }
        else
        {
            HideDownloadsDisabledSourceBar();
        }
    }

    private void ShowDownloadsDisabledSourceBar(DisabledSourceMatch match, string pendingInput, bool sticky = false)
    {
        _downloadsDisabledSource = match;
        _downloadsDisabledSourceInput = pendingInput;
        _downloadsDisabledSourceSticky = sticky;
        _downloadsDisabledSourceError = null;
        RefreshDownloadsDisabledSourceBar();
    }

    private void HideDownloadsDisabledSourceBar(bool focusUrlInput = false)
    {
        bool wasFocused = DownloadsDisabledSourceBar.IsKeyboardFocusWithin;
        _downloadsDisabledSource = null;
        _downloadsDisabledSourceInput = null;
        _downloadsDisabledSourceSticky = false;
        _downloadsDisabledSourceError = null;
        RefreshDownloadsDisabledSourceBar();
        if (focusUrlInput || wasFocused) UrlInput.Focus();
    }

    private void RefreshDownloadsDisabledSourceBar()
    {
        bool visible = _downloadsDisabledSource is not null;
        DownloadsDisabledSourceBar.IsVisible = visible;
        if (!visible || _downloadsDisabledSource is not { } match)
        {
            DownloadsDisabledSourceText.Text = string.Empty;
            DownloadsDisabledSourceError.Text = string.Empty;
            DownloadsDisabledSourceError.IsVisible = false;
            return;
        }
        string hint = Texts.T("downloads.disabledSource.hint", match.DisplayName);
        string actionLabel = Texts.T(_downloadsDisabledSourceActivating
            ? "downloads.disabledSource.enabling"
            : "downloads.disabledSource.enable");
        DownloadsDisabledSourceText.Text = hint;
        DownloadsDisabledSourceActivate.Content = actionLabel;
        DownloadsDisabledSourceActivate.IsEnabled = !_downloadsDisabledSourceActivating && !_importing && !_isClosing;
        DownloadsDisabledSourceDismiss.IsEnabled = !_downloadsDisabledSourceActivating;
        AutomationProperties.SetName(DownloadsDisabledSourceText, hint);
        AutomationProperties.SetName(DownloadsDisabledSourceActivate,
            Texts.T("downloads.disabledSource.enableNamed", match.DisplayName));
        ToolTip.SetTip(DownloadsDisabledSourceActivate,
            Texts.T("downloads.disabledSource.enableTip", match.DisplayName));
        bool hasError = !string.IsNullOrWhiteSpace(_downloadsDisabledSourceError);
        DownloadsDisabledSourceError.Text = _downloadsDisabledSourceError ?? string.Empty;
        DownloadsDisabledSourceError.IsVisible = hasError;
    }

    private void OnDownloadsDisabledSourceDismiss(object? sender, RoutedEventArgs e)
    {
        if (_downloadsDisabledSourceActivating) return;
        HideDownloadsDisabledSourceBar(focusUrlInput: true);
    }

    private void OnDownloadsDisabledSourceActivate(object? sender, RoutedEventArgs e)
    {
        if (_downloadsDisabledSourceActivating || _importing || _isClosing || _downloadsDisabledSource is not { } match) return;
        OpenActions.Start(() => ActivateDownloadsDisabledSourceAsync(match), "downloads.disabled-source.enable");
    }

    private async Task ActivateDownloadsDisabledSourceAsync(DisabledSourceMatch match)
    {
        if (!_restoreCompleted || _downloadsDisabledSourceActivating || _importing || _applyingPreferences || _isClosing) return;
        string? pendingInput = _downloadsDisabledSourceInput ?? UrlInput.Text;
        if (string.IsNullOrWhiteSpace(pendingInput)) return;
        int inputRevision = _urlInputRevision;
        _downloadsDisabledSourceActivating = true;
        _importing = true;
        _downloadsDisabledSourceError = null;
        SourceToggleResult result;
        var beforeActivation = new Dictionary<string, ExperimentalSourceActivationProjection>(StringComparer.Ordinal);
        ExperimentalSourceActivationTarget? confirmedTarget = null;
        try
        {
            UpdateInteractionState();
            RefreshDownloadsDisabledSourceBar();
            // The master switch can enable other sites in the same input. Read their consent requirements first.
            string[] entries = AddInput.Split(pendingInput).ToArray();
            var booru = RecognizeBooruAddresses(entries);
            for (int index = 0; index < entries.Length; index++)
            {
                if (_isClosing) return;
                string url = entries[index];
                if (!booru.ContainsKey(index) && !beforeActivation.ContainsKey(url))
                    beforeActivation.Add(url, await ReadExperimentalProjectionAsync(url));
            }
            if (_isClosing) return;
            if (match.IsExperimental)
            {
                var projection = beforeActivation.GetValueOrDefault(match.MatchedUrl);
                result = await ConfirmInlineExperimentalSourceAsync(match, projection);
                confirmedTarget = projection?.Target;
            }
            else if (SetSourceEnabledOverrideForTests is { } enable)
                result = await enable(match.PluginId, match.SourceId, true);
            else
                result = await _session.SetSourceEnabledAsync(match.PluginId, match.SourceId, true);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warning(error, "Could not enable disabled source {Source} ({Plugin}) from Downloads intake.", match.SourceId, match.PluginId);
            result = new SourceToggleResult(false, Texts.T("sources.inline.failed", error.Message));
        }
        finally
        {
            _downloadsDisabledSourceActivating = false;
            _importing = false;
            if (!_isClosing) UpdateInteractionState();
        }
        if (_isClosing) return;
        if (_urlInputRevision != inputRevision)
        {
            HideDownloadsDisabledSourceBar();
            OnUrlInputTextChangedForDisabledSource();
            return;
        }
        if (!result.Succeeded)
        {
            _downloadsDisabledSourceError = result.ErrorMessage ?? Texts.T("sources.inline.unavailable");
            RefreshDownloadsDisabledSourceBar();
            return;
        }
        HideDownloadsDisabledSourceBar();
        await SubmitUrlFieldAsync(pendingInput, new(beforeActivation, confirmedTarget));
    }

    private async Task<SourceToggleResult> ConfirmInlineExperimentalSourceAsync(DisabledSourceMatch match,
        ExperimentalSourceActivationProjection? before)
    {
        ExperimentalSourceActivationProjection projection = await ReadExperimentalProjectionAsync(match.MatchedUrl);
        if (projection.Status != ExperimentalSourceActivationProjectionStatus.ConfirmationRequired
            || projection.Target is not { } target || target.PluginOwnerId != match.PluginId || target.SourceId != match.SourceId
            || before?.Target is not { } frozen || !IsSameExperimentalAdmissionTarget(frozen, target))
            return new(false, Texts.T("activation.unavailable", projection.Error ?? Texts.T("activation.targetChanged")));

        string? error = await ConfirmExperimentalAdmissionAsync(target);
        return new(error == null, error);
    }
}
