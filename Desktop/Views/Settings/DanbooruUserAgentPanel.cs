using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Http;

namespace MeowChan;

internal sealed class DanbooruUserAgentPanel : Border, IDisposable
{
    private const double InputMinWidth = 320;
    private const double InputMaxWidth = 400;
    private readonly DanbooruUserAgentPreference _preference;
    private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-field-label" } };
    private readonly TextBlock _hint = Paragraph();
    private readonly TextBlock _status = Paragraph();
    private readonly TextBlock _feedback = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-error" }, IsVisible = false };
    private readonly TextBox _input = new() { MaxLength = 64, IsUndoEnabled = false };
    private readonly Button _enable = new() { Classes = { "stretch-action" } };
    private readonly Button _disable = new() { Classes = { "stretch-action" } };
    private readonly StackPanel _controls = new()
    {
        Spacing = WorkspaceMetrics.Space8,
        HorizontalAlignment = HorizontalAlignment.Left,
        MinWidth = InputMinWidth,
        MaxWidth = InputMaxWidth
    };
    private string? _feedbackKey;
    private bool _confirming;
    private bool _closed;

    internal DanbooruUserAgentPanel(DanbooruUserAgentPreference preference)
    {
        _preference = preference;
        BorderThickness = new Thickness(0, 1, 0, 0);
        Padding = new Thickness(0, WorkspaceMetrics.Space12, 0, 0);
        this[!BorderBrushProperty] = new DynamicResourceExtension("Workspace.Divider");
        AutomationProperties.SetAutomationId(_input, "DanbooruUserAgentId");
        AutomationProperties.SetAutomationId(_status, "DanbooruUserAgentStatus");
        AutomationProperties.SetAutomationId(_enable, "DanbooruUserAgentEnable");
        AutomationProperties.SetAutomationId(_disable, "DanbooruUserAgentDisable");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_feedback, AutomationLiveSetting.Polite);
        _input.KeyDown += (_, e) =>
        {
            if (!ItemActivation.IsPrimaryKey(e) || !_enable.IsVisible || !_enable.IsEnabled || ItemActivation.IsComposing(_input)) return;
            e.Handled = true;
            OpenActions.Start(EnableAsync, "booru.accounts.danbooru-ua-enable");
        };
        _enable.Click += (_, _) => OpenActions.Start(EnableAsync, "booru.accounts.danbooru-ua-enable");
        _disable.Click += (_, _) => SetUserId(null);
        CommandBindings.EnsureIconBeforeText(_enable, "check", wrapLabel: true);
        CommandBindings.EnsureIconBeforeText(_disable, "x", wrapLabel: true);
        _controls.Children.AddRange([_input, _enable, _disable]);
        Child = new StackPanel
        {
            Spacing = WorkspaceMetrics.Space8,
            Children = { _title, _hint, _status, _controls, _feedback }
        };
        SizeChanged += (_, e) => _controls.MinWidth = Math.Min(InputMinWidth, Math.Max(0, e.NewSize.Width));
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
        if (_feedbackKey is not null) _feedback.Text = T(_feedbackKey);
        UpdateControls();
    }

    private async Task EnableAsync()
    {
        if (_closed || _confirming || _preference.UserId is not null || TopLevel.GetTopLevel(this) is not Window owner) return;
        SetFeedback(null);
        string? id = _input.Text?.Trim();
        if (!BooruUserAgent.IsValidUserId(id))
        {
            SetFeedback("uaInvalid");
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
        SetFeedback(null);
        try
        {
            _preference.SetUserId(id);
            _input.Text = null;
            UpdateControls();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetFeedback("uaSaveFailed");
        }
    }

    private void SetFeedback(string? key)
    {
        _feedbackKey = key;
        _feedback.Text = key is null ? null : T(key);
        _feedback.IsVisible = key is not null;
    }

    private void UpdateControls()
    {
        string? userId = _preference.UserId;
        bool enabled = userId is not null;
        _status.Text = enabled ? T("uaOn") + " (" + T("userId") + ": " + userId + ")" : T("uaOff");
        _input.IsVisible = _enable.IsVisible = !enabled;
        _input.IsEnabled = _enable.IsEnabled = !_confirming;
        _disable.IsVisible = enabled;
    }

    private static TextBlock Paragraph() => new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-body-text" } };

    private static string T(string key, params object?[] values) => Texts.T("booru.accounts." + key, values);

    internal void ResetDraft()
    {
        if (_closed || _confirming) return;
        _input.Text = null;
        if (_feedbackKey is "uaInvalid") SetFeedback(null);
    }

    public void Dispose()
    {
        _closed = true;
        _input.Text = null;
    }
}
