using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Secrets;

namespace MeowChan;

internal sealed partial class BooruAccountsPanel
{
    private readonly BooruAccountBinding? _localAccounts;
    private readonly StackPanel _cleanup = new() { Spacing = 8, IsVisible = false };
    private readonly TextBlock _cleanupStatus = Paragraph();
    private readonly Button _retryCleanup = new() { Classes = { "stretch-action" } };
    private BooruAccountCleanupStatus _pendingCleanup;
    private int _cleanupRequest;
    private bool _cleanupCompleted;

    private void AddCleanupControls()
    {
        AutomationProperties.SetAutomationId(_cleanupStatus, "BooruKeyringCleanupStatus");
        AutomationProperties.SetAutomationId(_retryCleanup, "BooruRetryKeyringCleanup");
        CommandBindings.EnsureIconBeforeText(_retryCleanup, "refresh-cw", wrapLabel: true);
        AutomationProperties.SetLiveSetting(_cleanupStatus, AutomationLiveSetting.Polite);
        _retryCleanup.Click += (_, _) => OpenActions.Start(RetryCleanupAsync, "booru.accounts.retry-cleanup");
        _cleanup.Children.AddRange([_cleanupStatus, _retryCleanup]);
        Children.Add(_cleanup);
    }

    private async Task RefreshCleanupAsync()
    {
        if (_closed || _busy || _localAccounts is not { } accounts) return;
        int request = ++_cleanupRequest;
        BooruAccountCleanupStatus status = await accounts.GetCleanupStatusAsync(_lifetime.Token);
        if (_closed || request != _cleanupRequest) return;
        _pendingCleanup = status;
        UpdateCleanup();
    }

    private async Task RetryCleanupAsync()
    {
        if (_closed || _busy || _testing || _localAccounts is not { } accounts) return;
        ++_cleanupRequest;
        _busy = true;
        _cleanupCompleted = false;
        UpdateActions();
        try
        {
            _pendingCleanup = await accounts.RetryCleanupAsync(_lifetime.Token);
            _cleanupCompleted = _pendingCleanup is { PendingSlots: 0, Unavailable: false };
        }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                await RefreshStatusAsync();
                if (!_closed) UpdateActions();
            }
        }
    }

    private void UpdateCleanup()
    {
        bool pending = _pendingCleanup.PendingSlots != 0;
        bool unavailable = _pendingCleanup.Unavailable;
        _cleanup.IsVisible = pending || unavailable || _cleanupCompleted;
        if (!_cleanup.IsVisible) return;
        _cleanupStatus.Text = pending ? Texts.Count("booru.accounts.cleanupPending", _pendingCleanup.PendingSlots)
            : unavailable ? T("cleanupUnavailable") : T("cleanupComplete");
        if (pending && unavailable) _cleanupStatus.Text += " " + T("cleanupUnavailable");
        _retryCleanup.IsVisible = pending || unavailable;
        _retryCleanup.IsEnabled = !_busy && !_testing;
        Label(_retryCleanup, "retryCleanup");
    }
}
