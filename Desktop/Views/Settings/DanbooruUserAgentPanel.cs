using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Http;

namespace MeowChan;

internal sealed class DanbooruUserAgentPanel : StackPanel, IDisposable
{
    private readonly DanbooruUserAgentPreference _preference;
    private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-field-label" } };
    private readonly TextBlock _hint = Paragraph();
    private readonly TextBlock _status = Paragraph();
    private readonly TextBlock _feedback = Paragraph();
    private readonly TextBox _input = new() { MaxLength = 64, IsUndoEnabled = false };
    private readonly Button _enable = new();
    private readonly Button _disable = new();
    private bool _confirming;
    private bool _closed;

    internal DanbooruUserAgentPanel(DanbooruUserAgentPreference preference)
    {
        _preference = preference;
        Spacing = 8;
        AutomationProperties.SetAutomationId(_input, "DanbooruUserAgentId");
        AutomationProperties.SetAutomationId(_status, "DanbooruUserAgentStatus");
        AutomationProperties.SetAutomationId(_enable, "DanbooruUserAgentEnable");
        AutomationProperties.SetAutomationId(_disable, "DanbooruUserAgentDisable");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_feedback, AutomationLiveSetting.Polite);
        _enable.Click += (_, _) => OpenActions.Start(EnableAsync, "booru.accounts.danbooru-ua-enable");
        _disable.Click += (_, _) => SetUserId(null);
        Children.AddRange([_title, _hint, _status, _input, _enable, _disable, _feedback]);
        RefreshText();
    }

    internal void RefreshText()
    {
        _title.Text = T("uaTitle");
        _hint.Text = T("uaHint", BooruUserAgent.DanbooruMetadataHost);
        _input.Watermark = T("userId");
        AutomationProperties.SetName(_input, T("userId"));
        AutomationProperties.SetHelpText(_input, _hint.Text ?? string.Empty);
        _enable.Content = T("uaEnable");
        _disable.Content = T("uaDisable");
        UpdateControls();
    }

    private async Task EnableAsync()
    {
        if (_closed || _confirming || _preference.UserId is not null || TopLevel.GetTopLevel(this) is not Window owner) return;
        _feedback.Text = null;
        string? id = _input.Text;
        if (!BooruUserAgent.IsValidUserId(id))
        {
            _feedback.Text = T("uaInvalid");
            return;
        }

        _confirming = true;
        UpdateControls();
        try
        {
            if (await DialogPrompt.ConfirmAsync(owner, T("uaTitle"), T("uaConfirm", id, BooruUserAgent.DanbooruMetadataHost),
                T("allow"), Texts.T("action.cancel"), danger: false, automationId: "DanbooruUserAgentConsent") && !_closed)
                SetUserId(id);
        }
        finally
        {
            _confirming = false;
            if (!_closed) UpdateControls();
        }
    }

    private void SetUserId(string? id)
    {
        if (_closed) return;
        _feedback.Text = null;
        try
        {
            _preference.SetUserId(id);
            _input.Text = null;
            UpdateControls();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            _feedback.Text = T("uaSaveFailed");
        }
    }

    private void UpdateControls()
    {
        bool enabled = _preference.UserId is not null;
        _status.Text = T(enabled ? "uaOn" : "uaOff");
        _input.IsVisible = _enable.IsVisible = !enabled;
        _input.IsEnabled = _enable.IsEnabled = !_confirming;
        _disable.IsVisible = enabled;
    }

    private static TextBlock Paragraph() => new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-body-text" } };

    private static string T(string key, params object?[] values) => Texts.T("booru.accounts." + key, values);

    public void Dispose()
    {
        _closed = true;
        _input.Text = null;
    }
}
