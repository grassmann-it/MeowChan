using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.PluginSdk;
using Serilog;

namespace MeowChan.Desktop.Booru;

/// <summary>
/// Inline activation card shown inside a Booru search tab when the selected source (from the source picker,
/// "Search in another source", Reader link or restored tab) is installed but currently disabled.
/// </summary>
internal sealed partial class BooruWorkbenchView
{
    internal const string DisabledSourcePanelName = "BooruDisabledSourcePanel";
    internal const string DisabledSourceTextName = "BooruDisabledSourceText";
    internal const string DisabledSourceEnableName = "BooruEnableDisabledSource";
    internal const string DisabledSourceErrorName = "BooruDisabledSourceError";

    private readonly Border _disabledSourceHost = new()
    {
        Name = DisabledSourcePanelName,
        Classes = { "workspace-status", "workspace-warning-surface" },
        IsVisible = false
    };
    private readonly TextBlock _disabledSourceText = new()
    {
        Name = DisabledSourceTextName, Classes = { "workspace-status-warning" }, TextWrapping = TextWrapping.Wrap
    };
    private readonly TextBlock _disabledSourceAccountNote = new() { Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _disabledSourceEnable = new() { Name = DisabledSourceEnableName, Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _disabledSourceError = new() { Name = DisabledSourceErrorName, Classes = { "workspace-error" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private bool _enablingDisabledSource;
    private string? _disabledSourceErrorMessage;
    private string? _disabledSourceErrorTarget;
    private int? _autoSubmitOnEnableTabId;

    private Func<BooruDisabledSourceInfo, BooruInputMode, string, bool, Task<SourceToggleResult>>? _enableDisabledSource;

    /// <summary>Host callback wired to the shared source activation path (Plugins/Sources).</summary>
    internal Func<BooruDisabledSourceInfo, BooruInputMode, string, bool, Task<SourceToggleResult>>? EnableDisabledSource
    {
        get => _enableDisabledSource;
        set
        {
            _enableDisabledSource = value;
            BooruSearchView current = _model.Search.View;
            RenderDisabledSourcePanel(current);
            if (_newTabState.IsVisible) UpdateNewTabSourceStates(current);
        }
    }

    private Control BuildDisabledSourcePanel()
    {
        AutomationProperties.SetAutomationId(_disabledSourceHost, DisabledSourcePanelName);
        AutomationProperties.SetAutomationId(_disabledSourceText, DisabledSourceTextName);
        AutomationProperties.SetAutomationId(_disabledSourceEnable, DisabledSourceEnableName);
        AutomationProperties.SetAutomationId(_disabledSourceError, DisabledSourceErrorName);
        AutomationProperties.SetLiveSetting(_disabledSourceText, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_disabledSourceError, AutomationLiveSetting.Assertive);
        CommandBindings.EnsureIconBeforeText(_disabledSourceEnable, "check");
        _disabledSourceEnable.Click += (_, _) =>
        {
            if (_closed || _enablingDisabledSource) return;
            BooruSearchView view = _model.Search.View;
            if (_model.FindDisabledSource(view.ProviderId, view.InstanceId) is { } disabled)
                OpenActions.Start(() => EnableDisabledSourceInTabAsync(disabled), "booru.disabled-source.enable");
        };
        StackPanel content = new()
        {
            Spacing = 8,
            Children = { _disabledSourceText, _disabledSourceAccountNote, _disabledSourceEnable, _disabledSourceError }
        };
        _disabledSourceHost.Child = content;
        return _disabledSourceHost;
    }

    private void RenderDisabledSourcePanel(BooruSearchView view)
    {
        BooruDisabledSourceInfo? disabled = _model.FindDisabledSource(view.ProviderId, view.InstanceId);
        if (disabled is null)
        {
            if (_model.FindStartingSource(view.ProviderId, view.InstanceId) is { } starting)
            {
                string startingText = Texts.T("booru.startingSource.banner", starting.Source.Name);
                _disabledSourceHost.Classes.Set("workspace-warning-surface", false);
                _disabledSourceText.Classes.Set("workspace-status-warning", false);
                _disabledSourceText.Text = startingText;
                AutomationProperties.SetName(_disabledSourceText, startingText);
                _disabledSourceAccountNote.IsVisible = false;
                _disabledSourceEnable.IsVisible = false;
                _disabledSourceError.IsVisible = false;
                _disabledSourceHost.IsVisible = true;
                return;
            }
            _disabledSourceHost.IsVisible = false;
            _disabledSourceError.IsVisible = false;
            return;
        }
        if (_disabledSourceErrorTarget != disabled.Source.SourceId)
        {
            _disabledSourceErrorTarget = disabled.Source.SourceId;
            _disabledSourceErrorMessage = null;
        }
        _disabledSourceHost.Classes.Set("workspace-warning-surface", true);
        _disabledSourceText.Classes.Set("workspace-status-warning", true);
        string bannerText = Texts.T("booru.disabledSource.banner", disabled.Source.Name);
        string buttonLabel = Texts.T(_enablingDisabledSource
            ? "booru.disabledSource.enabling"
            : "booru.disabledSource.enable");
        _disabledSourceText.Text = bannerText;
        _disabledSourceAccountNote.Text = disabled.RequiresAccount
            ? Texts.T("booru.disabledSource.accountSeparate")
            : string.Empty;
        _disabledSourceAccountNote.IsVisible = disabled.RequiresAccount;
        _disabledSourceEnable.IsVisible = true;
        _disabledSourceEnable.Content = buttonLabel;
        _disabledSourceEnable.IsEnabled = !_enablingDisabledSource && EnableDisabledSource != null;
        AutomationProperties.SetName(_disabledSourceText, bannerText);
        AutomationProperties.SetName(_disabledSourceEnable, Texts.T("booru.disabledSource.enableNamed", disabled.Source.Name));
        ToolTip.SetTip(_disabledSourceEnable, Texts.T("booru.disabledSource.enableTip", disabled.Source.Name));
        bool hasError = !string.IsNullOrWhiteSpace(_disabledSourceErrorMessage);
        _disabledSourceError.Text = _disabledSourceErrorMessage ?? string.Empty;
        _disabledSourceError.IsVisible = hasError;
        _disabledSourceHost.IsVisible = true;
    }

    private async Task EnableDisabledSourceInTabAsync(BooruDisabledSourceInfo disabled)
    {
        if (_closed || _enablingDisabledSource || EnableDisabledSource is not { } enable) return;
        BooruSearchView current = _model.Search.View;
        BooruInputMode mode = current.Mode;
        string input = _input.Text ?? current.Input;
        bool autoSubmit = _autoSubmitOnEnableTabId is { } id && id == SearchTabs.ActiveId && !string.IsNullOrWhiteSpace(input);
        _enablingDisabledSource = true;
        _disabledSourceErrorTarget = disabled.Source.SourceId;
        _disabledSourceErrorMessage = null;
        Render(force: false);
        SourceToggleResult result;
        try
        {
            result = await enable(disabled, mode, input, autoSubmit);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warning(error, "Could not enable Booru source {Source} inline.", disabled.Source.SourceId);
            result = new SourceToggleResult(false, Texts.T("sources.inline.failed", error.Message));
        }
        finally
        {
            _enablingDisabledSource = false;
        }
        if (_closed) return;
        if (!result.Succeeded)
        {
            _disabledSourceErrorTarget = disabled.Source.SourceId;
            _disabledSourceErrorMessage = result.ErrorMessage ?? Texts.T("sources.inline.unavailable");
            Render(force: false);
            return;
        }
        _autoSubmitOnEnableTabId = null;
        Render(force: true);
    }

    internal bool TryShowDisabledSourceInNewTab(BooruDisabledSourceInfo disabled, string query,
        BooruInputMode mode = BooruInputMode.Tags, bool autoSubmitOnEnable = false)
    {
        ArgumentNullException.ThrowIfNull(disabled);
        if (!disabled.Matches(_model.FindDisabledSource(disabled.Source.SourceId, BooruPostKey.DefaultInstance))) return false;
        if (!OpenSearchTab()) return false;
        SearchTabs.SelectDisabledSource(disabled.Source);
        _tabs.SelectedItem = ActiveSearchItem;
        _model.Search.SetMode(mode);
        _input.Text = query;
        _model.Search.SetInput(query);
        _autoSubmitOnEnableTabId = autoSubmitOnEnable ? SearchTabs.ActiveId : null;
        Render(force: true);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closed && _disabledSourceEnable.IsEffectivelyVisible && _disabledSourceEnable.IsEffectivelyEnabled)
                _disabledSourceEnable.Focus();
        }, DispatcherPriority.Loaded);
        return true;
    }

    internal void SelectEnabledSourceAfterActivation(string sourceId, BooruInputMode mode, string input, bool autoSubmit)
    {
        if (_closed) return;
        BooruWorkbenchServices? target = _model.Sources.FirstOrDefault(item => item.Search.ProviderId == sourceId);
        if (target is null) return;
        if (_model.Search.View.ProviderId != sourceId)
            SearchTabs.SelectSource(target.Search.ProviderId, target.Search.InstanceId);
        _tabs.SelectedItem = ActiveSearchItem;
        _model.Search.SetMode(mode);
        _input.Text = input;
        _model.Search.SetInput(input);
        Render(force: true);
        if (autoSubmit && !string.IsNullOrWhiteSpace(input) && _model.Search.CanSubmit)
            OpenActions.Start(() => SubmitSearchAsync(), "booru.search.after-enable");
        else
            FocusSearchInput();
    }

    private void SearchOtherDisabledSource(string query, BooruDisabledSourceInfo disabled)
    {
        BooruQueryPortability portable = BooruQueryPortability.ForOtherSource(query);
        if (!TryShowDisabledSourceInNewTab(disabled, portable.Query, BooruInputMode.Tags,
            autoSubmitOnEnable: portable.Query.Length > 0)) return;
        if (portable.RemovedTerms.Length > 0 && SearchTabs.ActiveId is { } id)
        {
            _portableDisabledQueries[id] = (disabled.Source.SourceId, portable);
            RenderPortabilityNotice(_model.Search.View);
        }
    }

    private readonly System.Collections.Generic.Dictionary<int, (string SourceId, BooruQueryPortability Query)> _portableDisabledQueries = new();
}
