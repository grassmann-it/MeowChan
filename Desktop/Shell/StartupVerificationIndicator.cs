using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal enum StartupVerificationPhase
{
    Hidden,
    Catalog,
    Plugins,
    Downloads,
    RecoveryFailed
}

internal sealed record StartupVerificationSnapshot(
    bool IsVisible,
    StartupVerificationPhase Phase,
    bool IsError,
    string Label,
    string Tooltip);

/// <summary>
/// Global header chip showing live startup verification progress (Catalog -> Plugins -> Downloads) and recovery failures.
/// Lives inside the fixed-height title bar so hiding immediately on Ready causes zero vertical layout shift.
/// </summary>
internal sealed class StartupVerificationIndicator : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    private IconLabel _content = null!;
    private bool _showingErrorIcon;

    internal StartupVerificationSnapshot Current { get; private set; } =
        new(false, StartupVerificationPhase.Hidden, false, string.Empty, string.Empty);

    internal StartupVerificationIndicator()
    {
        Name = "StartupVerificationIndicator";
        Classes.Add("subtle");
        Classes.Add("header-graph");
        MinWidth = 0;
        VerticalAlignment = VerticalAlignment.Center;
        IsVisible = false;
        AutomationProperties.SetAutomationId(this, "StartupVerificationIndicator");
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        ToolTip.SetShowOnDisabled(this, true);
        SetContent(isError: false, text: string.Empty);
    }

    internal static StartupVerificationSnapshot Resolve(
        DesktopSessionState state,
        bool catalogReadable,
        bool pluginsReady,
        bool closing,
        string? startupError = null)
    {
        if (closing || state is DesktopSessionState.Ready or DesktopSessionState.Stopping or DesktopSessionState.Stopped)
            return new StartupVerificationSnapshot(false, StartupVerificationPhase.Hidden, false, string.Empty, string.Empty);

        if (state == DesktopSessionState.RecoveryFailed)
        {
            string label = SettingsStatusEarlyCatalog.T("status.early.recoveryFailed");
            string baseTip = SettingsStatusEarlyCatalog.T("status.early.recoveryFailedTooltip");
            string tooltip = string.IsNullOrWhiteSpace(startupError)
                ? baseTip
                : baseTip + Environment.NewLine + startupError;
            return new StartupVerificationSnapshot(true, StartupVerificationPhase.RecoveryFailed, true, label, tooltip);
        }

        StartupVerificationPhase phase = !catalogReadable ? StartupVerificationPhase.Catalog
            : !pluginsReady ? StartupVerificationPhase.Plugins
            : StartupVerificationPhase.Downloads;
        string phaseText = SettingsStatusEarlyCatalog.T(phase switch
        {
            StartupVerificationPhase.Catalog => "status.early.phase.catalog",
            StartupVerificationPhase.Plugins => "status.early.phase.plugins",
            _ => "status.early.phase.downloads"
        });
        return new StartupVerificationSnapshot(
            IsVisible: true,
            Phase: phase,
            IsError: false,
            Label: SettingsStatusEarlyCatalog.T("status.early.verifying", phaseText),
            Tooltip: SettingsStatusEarlyCatalog.T("status.early.verifyingTooltip", phaseText));
    }

    internal void Apply(StartupVerificationSnapshot snapshot)
    {
        if (snapshot == Current) return;
        Current = snapshot;
        IsVisible = snapshot.IsVisible;
        if (!snapshot.IsVisible)
        {
            Classes.Set("has-problems", false);
            return;
        }
        if (_showingErrorIcon != snapshot.IsError)
            SetContent(snapshot.IsError, snapshot.Label);
        else if (_content.Text != snapshot.Label)
            _content.Text = snapshot.Label;
        Classes.Set("has-problems", snapshot.IsError);
        ToolTip.SetTip(this, snapshot.Tooltip);
        AutomationProperties.SetName(this, snapshot.Label);
        AutomationProperties.SetHelpText(this, snapshot.Tooltip);
        AutomationProperties.SetLiveSetting(this, snapshot.IsError ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
    }

    private void SetContent(bool isError, string text)
    {
        _showingErrorIcon = isError;
        var label = new TextBlock
        {
            Text = text,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 180
        }.CaptionText();
        string iconKey = isError ? "x-circle" : "activity";
        Control glyph = CommandBindings.FollowLabel(CommandBindings.NamedIcon(iconKey, (int)WorkspaceMetrics.IconCompact), label);
        _content = new IconLabel(glyph, label)
        {
            LabelGap = WorkspaceMetrics.IconTextGapCompact,
            IsHitTestVisible = false
        };
        AutomationProperties.SetAccessibilityView(_content, AccessibilityView.Raw);
        Content = _content;
    }
}
