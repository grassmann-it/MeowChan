using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginHost.Sources.Booru;
using MeowChan.PluginSdk;
using MeowChan.Secrets;

namespace MeowChan;

internal sealed partial class BooruAccountsPanel : StackPanel, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ComboBox _sources = new() { MaxWidth = 400, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _origin = Paragraph();
    private readonly TextBlock _status = Paragraph();
    private readonly TextBlock _result = Paragraph();
    private readonly TextBlock _feedback = Paragraph();
    private readonly StackPanel _fields = new()
    {
        Spacing = WorkspaceMetrics.Space8, MaxWidth = 400, HorizontalAlignment = HorizontalAlignment.Left
    };
    private readonly Button _help = new() { Classes = { "link", "wrap-action-text" }, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _save = new();
    private readonly Button _test = new();
    private readonly Button _foreground = new();
    private readonly Button _watcher = new();
    private readonly Button _revoke = new();
    private readonly StackPanel _actions = new() { Spacing = WorkspaceMetrics.Space8 };
    private readonly Dictionary<string, (BooruAccountTestResult Result, DateTimeOffset When)> _tests = new(StringComparer.Ordinal);
    private readonly Dictionary<BooruAccountField, (TextBlock Label, TextBox Input)> _inputs = new();
    private BooruAccountManagement? _selected;
    private BooruAccountStatus? _current;
    private string? _feedbackKey;
    private int _statusRequest;
    private int _testGeneration;
    private bool _busy;
    private bool _testing;
    private bool _closed;

    internal BooruAccountsPanel(BooruAccountBinding? accounts = null)
    {
        _localAccounts = accounts;
        Spacing = WorkspaceMetrics.Space12;
        SizeChanged += (_, e) => _fields.Width = Math.Min(400, e.NewSize.Width);
        _revoke.Classes.Add("subtle");
        ConfigureAction(_test, "Test", "check-square");
        ConfigureAction(_save, "Save", "save");
        ConfigureAction(_foreground, "Grant", "check");
        ConfigureAction(_watcher, "GrantWatcher", "check");
        ConfigureAction(_revoke, "Revoke", "x");
        AutomationProperties.SetAutomationId(_help, "BooruAccountHelp");
        _actions.Children.Add(new UniformGrid
        {
            Columns = 2,
            MaxWidth = 340,
            HorizontalAlignment = HorizontalAlignment.Right,
            ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { _test, _save }
        });
        var permissions = new UniformGrid
        {
            Rows = 1,
            ColumnSpacing = WorkspaceMetrics.Space8,
            RowSpacing = WorkspaceMetrics.Space8,
            Children = { _foreground, _watcher, _revoke }
        };
        permissions.SizeChanged += (_, e) =>
        {
            double columnWidth = WorkspaceMetrics.FormFieldMinWidth + WorkspaceMetrics.Space16;
            bool stack = e.NewSize.Width < 3 * columnWidth + 2 * permissions.ColumnSpacing;
            permissions.Rows = stack ? 0 : 1;
            permissions.Columns = stack ? 1 : 0;
        };
        _actions.Children.Add(permissions);
        ToolTip.SetShowOnDisabled(_test, true);
        ToolTip.SetShowOnDisabled(_foreground, true);
        ToolTip.SetShowOnDisabled(_watcher, true);
        _feedback.IsVisible = false;
        Children.AddRange([_sources, _origin, _status, _fields, _actions, _result, _feedback]);
        AddCleanupControls();
        AutomationProperties.SetAutomationId(_sources, "BooruAccountSource");
        AutomationProperties.SetAutomationId(_status, "BooruAccountStatus");
        AutomationProperties.SetAutomationId(_result, "BooruAccountTestResult");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_result, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_feedback, AutomationLiveSetting.Polite);
        _sources.SelectionChanged += (_, _) => SelectSource((_sources.SelectedItem as SourceChoice)?.Entry);
        _help.Click += (_, _) => OpenActions.Start(OpenHelpAsync, "booru.accounts.help");
        _save.Click += (_, _) => OpenActions.Start(SaveAsync, "booru.accounts.save");
        _test.Click += (_, _) => OpenActions.Start(TestAsync, "booru.accounts.test");
        _foreground.Click += (_, _) => OpenActions.Start(() => GrantAsync(BooruAccountGrant.Foreground), "booru.accounts.grant");
        _watcher.Click += (_, _) => OpenActions.Start(() => GrantAsync(BooruAccountGrant.Watcher), "booru.accounts.grant-watcher");
        _revoke.Click += (_, _) => OpenActions.Start(RevokeAsync, "booru.accounts.revoke");
        RefreshText();
        UpdateActions();
    }

    private static void ConfigureAction(Button button, string id, string icon)
    {
        button.Classes.Add("stretch-action");
        CommandBindings.EnsureIconBeforeText(button, icon, wrapLabel: true);
        AutomationProperties.SetAutomationId(button, "BooruAccount" + id);
    }

    private static void Label(Button button, string key)
    {
        string label = T(key);
        button.Content = label;
        AutomationProperties.SetName(button, label);
    }

    internal void ShowSources(IReadOnlyList<BooruAccountManagement> entries)
    {
        if (_closed) return;
        OpenActions.Start(RefreshCleanupAsync, "booru.accounts.cleanup-status");
        SourceChoice[] current = _sources.Items.OfType<SourceChoice>().ToArray();
        if (current.Select(choice => choice.Entry).SequenceEqual(entries))
        {
            OpenActions.Start(RefreshStatusAsync, "booru.accounts.status");
            return;
        }

        BooruAccountScope? previous = _selected?.Scope;
        SourceChoice[] choices = entries.Select(entry => new SourceChoice(entry)).ToArray();
        _sources.ItemsSource = choices;
        _sources.SelectedItem = choices.FirstOrDefault(choice => choice.Entry.Scope == previous) ?? choices.FirstOrDefault();
        if (choices.Length == 0) SelectSource(null);
    }

    internal void FocusSource(BooruAccountScope scope)
    {
        if (_closed || _sources.Items.OfType<SourceChoice>().FirstOrDefault(choice => choice.Entry.Scope == scope) is not { } choice) return;
        _sources.SelectedItem = choice;
        // The first reveal creates the panel. Wait for its content presenter to attach the picker.
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || !_sources.IsEffectivelyVisible || !ReferenceEquals(_sources.SelectedItem, choice)) return;
            _sources.BringIntoView();
            _sources.Focus();
        }, DispatcherPriority.Loaded);
    }

    internal void RefreshText()
    {
        AutomationProperties.SetName(_sources, T("source"));
        Label(_help, "help");
        Label(_save, "save");
        Label(_test, "test");
        Label(_foreground, "grant");
        Label(_watcher, "grantWatcher");
        Label(_revoke, "revoke");
        foreach (var (field, controls) in _inputs)
        {
            string label = FieldLabel(field);
            controls.Label.Text = label;
            AutomationProperties.SetName(controls.Input, label);
        }
        if (_feedbackKey is not null) _feedback.Text = T(_feedbackKey);
        UpdateReadout();
        UpdateActionToolTips();
        UpdateCleanup();
    }

    private void SelectSource(BooruAccountManagement? entry)
    {
        if (_closed) return;
        ClearInputs();
        _inputs.Clear();
        if (_help.Parent is Panel helpHost) helpHost.Children.Remove(_help);
        _fields.Children.Clear();
        _current = null;
        _selected = entry;
        SetFeedback(null);
        if (entry is not null)
        {
            foreach (BooruAccountField field in entry.Descriptor.Fields)
            {
                var label = Paragraph();
                label.VerticalAlignment = VerticalAlignment.Center;
                bool secret = field.Kind == BooruAccountFieldKind.ApiKey;
                var input = new TextBox
                {
                    PasswordChar = secret ? '●' : default,
                    IsUndoEnabled = !secret,
                    MaxLength = 512
                };
                input.KeyDown += (_, e) =>
                {
                    if (!ItemActivation.IsPrimaryKey(e) || !_save.IsEnabled || ItemActivation.IsComposing(input)) return;
                    e.Handled = true;
                    OpenActions.Start(SaveAsync, "booru.accounts.save");
                };
                AutomationProperties.SetAutomationId(input, "BooruAccountField-" + field.Id);
                AutomationProperties.SetLabeledBy(input, label);
                AutomationProperties.SetIsRequiredForForm(input, field.Required);
                _inputs.Add(field, (label, input));
                if (secret && entry.Descriptor.HelpUri is not null && _help.Parent is null)
                    _fields.Children.Add(new WrapPanel
                    {
                        ItemSpacing = WorkspaceMetrics.Space8,
                        Children = { label, _help }
                    });
                else
                    _fields.Children.Add(label);
                _fields.Children.Add(input);
            }
            if (entry.Descriptor.HelpUri is not null && _help.Parent is null) _fields.Children.Add(_help);
        }
        RefreshText();
        UpdateActions();
        OpenActions.Start(RefreshStatusAsync, "booru.accounts.status");
    }

    private async Task RefreshStatusAsync()
    {
        int request = ++_statusRequest;
        if (_closed || _selected is not { } entry) return;
        try
        {
            BooruAccountStatus status = await entry.StatusAsync(_lifetime.Token);
            if (_closed || request != _statusRequest) return;
            _current = status;
            UpdateReadout();
            UpdateActions();
        }
        catch (Exception)
        {
            if (_closed || request != _statusRequest) return;
            _current = new(BooruAccountState.ProfileUnavailable, BooruAccountGrant.None, false);
            UpdateReadout();
            UpdateActions();
        }
    }

    private Task SaveAsync() => RunAsync(async entry =>
    {
        var values = _inputs.Where(pair => pair.Value.Input.Text is { Length: > 0 })
            .ToDictionary(pair => pair.Key.Id,
                pair => pair.Key.Kind == BooruAccountFieldKind.LoginName ? pair.Value.Input.Text!.Trim() : pair.Value.Input.Text!,
                StringComparer.Ordinal);
        BooruAccountChange change = await entry.SaveAsync(values, _lifetime.Token);
        if (_closed) return;
        if (change.State == BooruAccountState.Saved)
        {
            ClearInputs();
            _tests.Remove(entry.Scope.Slot);
            SetFeedback(change.Cleanup is null ? null : "deletionPending", isError: change.Cleanup is not null);
        }
        else ShowChange(change);
    });

    private Task GrantAsync(BooruAccountGrant grant) => RunAsync(async entry =>
    {
        string prompt = grant != BooruAccountGrant.Watcher ? "confirmGrant"
            : entry.Source.SourceId == "gelbooru" ? "confirmGelbooruWatcher" : "confirmWatcher";
        if (!await ConfirmAsync(entry, prompt, "allow")) return;
        ShowChange(await entry.GrantAsync(grant, _lifetime.Token));
    });

    private async Task TestAsync()
    {
        if (_closed || _busy || _testing || _selected is not { } entry) return;
        int generation = ++_testGeneration;
        _testing = true;
        try
        {
            UpdateActions();
            if (!await ConfirmAsync(entry, "confirmTest", "test")) return;
            SetFeedback("testing");
            BooruAccountTestResult outcome = await entry.TestAsync(_lifetime.Token);
            if (_closed || generation != _testGeneration) return;
            _tests[entry.Scope.Slot] = (outcome, DateTimeOffset.Now);
            SetFeedback(null);
            UpdateReadout();
        }
        catch (Exception)
        {
            if (!_closed && generation == _testGeneration) SetFeedback("testFailed", isError: true);
        }
        finally
        {
            _testing = false;
            if (!_closed) UpdateActions();
        }
    }

    private Task RevokeAsync() => RunAsync(async entry =>
    {
        ++_testGeneration;
        _tests.Remove(entry.Scope.Slot);
        BooruAccountChange change = await entry.RevokeAsync();
        if (_closed) return;
        ClearInputs();
        ShowChange(change);
    });

    private async Task RunAsync(Func<BooruAccountManagement, Task> action)
    {
        if (_closed || _busy || _selected is not { } entry) return;
        _busy = true;
        try
        {
            SetFeedback(null);
            UpdateActions();
            await action(entry);
        }
        catch (ArgumentException) { if (!_closed) SetFeedback("invalidFields", isError: true); }
        catch (Exception) { if (!_closed) SetFeedback("unavailable", isError: true); }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                await RefreshStatusAsync();
                await RefreshCleanupAsync();
                if (!_closed) UpdateActions();
            }
        }
    }

    private async Task<bool> ConfirmAsync(BooruAccountManagement entry, string prompt, string accept)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        string fields = string.Join(", ", entry.Descriptor.Fields.Select(FieldLabel));
        bool confirmed = await DialogPrompt.ConfirmAsync(owner, T("title"),
            T(prompt, fields, new Uri(entry.Scope.Origin).IdnHost), T(accept), Texts.T("action.cancel"),
            danger: false, automationId: "BooruAccountConsent");
        return confirmed && !_closed && ReferenceEquals(_selected, entry);
    }

    private async Task OpenHelpAsync()
    {
        if (_selected?.Descriptor.HelpUri is not { } help || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            if (!await top.Launcher.LaunchUriAsync(help) && !_closed) SetFeedback("helpFailed", isError: true);
        }
        catch (Exception) when (!_closed) { SetFeedback("helpFailed", isError: true); }
    }

    private void ShowChange(BooruAccountChange change)
    {
        if (_closed) return;
        if (change.Cleanup is SecretStoreStatus.Locked or SecretStoreStatus.Unavailable or SecretStoreStatus.Disabled)
            SetFeedback("deletionPending", isError: true);
        else if (change.State is BooruAccountState.Ready or BooruAccountState.Anonymous)
            SetFeedback(null);
        else
            SetFeedback(StateKey(change.State), isError: change.State != BooruAccountState.Saved);
    }

    private void SetFeedback(string? key, bool isError = false)
    {
        _feedbackKey = key;
        _feedback.Text = key is null ? null : T(key);
        _feedback.IsVisible = key is not null;
        _feedback.Classes.Set("workspace-error", isError && key is not null);
    }

    private void UpdateActions()
    {
        bool available = _selected is not null;
        bool idle = !_busy && !_testing;
        bool saved = _current?.State is BooruAccountState.Saved or BooruAccountState.Ready;
        BooruAccountGrant grants = _current?.Grants ?? BooruAccountGrant.None;
        var ops = _selected?.Descriptor.Operations ?? BooruAccountOperations.None;
        _sources.IsVisible = _sources.ItemCount != 0;
        _sources.IsEnabled = idle;
        foreach (var controls in _inputs.Values) controls.Input.IsEnabled = idle;
        _actions.IsVisible = available;
        _help.IsVisible = _selected?.Descriptor.HelpUri is not null;
        _save.IsEnabled = available && idle;
        _test.IsEnabled = saved && idle;
        _foreground.IsVisible = (ops & (BooruAccountOperations.Search | BooruAccountOperations.ReadPost)) != 0;
        _foreground.IsEnabled = saved && idle && !grants.HasFlag(BooruAccountGrant.Foreground);
        _watcher.IsVisible = ops.HasFlag(BooruAccountOperations.Watcher);
        _watcher.IsEnabled = saved && idle && !grants.HasFlag(BooruAccountGrant.Watcher);
        _revoke.IsEnabled = !_busy && _current is { } status
            && (status.DeletionPending || status.State is not BooruAccountState.Anonymous);
        UpdateActionToolTips();
        UpdateCleanup();
    }

    private void UpdateActionToolTips()
    {
        ToolTip.SetTip(_help, _selected?.Descriptor.HelpUri?.AbsoluteUri);
        if (_selected is null)
        {
            ToolTip.SetTip(_test, null);
            ToolTip.SetTip(_foreground, null);
            ToolTip.SetTip(_watcher, null);
            return;
        }

        bool saved = _current?.State is BooruAccountState.Saved or BooruAccountState.Ready;
        BooruAccountGrant grants = _current?.Grants ?? BooruAccountGrant.None;
        string? unavailableReason = !saved ? UnavailableAccountReason()
            : _testing ? T("testing") : null;
        string? awaitingApproval = _current?.State == BooruAccountState.Saved && !_busy && !_testing
            ? T("saved") : null;

        ToolTip.SetTip(_test, unavailableReason);
        ToolTip.SetTip(_foreground, saved && grants.HasFlag(BooruAccountGrant.Foreground)
            ? T("foregroundOn") : unavailableReason ?? awaitingApproval);
        ToolTip.SetTip(_watcher, saved && grants.HasFlag(BooruAccountGrant.Watcher)
            ? T("watcherOn") : unavailableReason ?? awaitingApproval);
    }

    private string UnavailableAccountReason() => _current is not { } status ? T("checking")
        : status.State == BooruAccountState.Anonymous ? T("requiredMissing")
        : StateText(status.State);

    private void UpdateReadout()
    {
        _origin.Text = _selected is { } entry
            ? T(entry.Descriptor.Access == BooruAccountAccess.Required ? "required" : "optional", entry.Scope.Origin) : null;
        _origin.IsVisible = _origin.Text is not null;
        _status.Text = _selected is null ? T("empty")
            : _current is { State: BooruAccountState.Anonymous, DeletionPending: false }
                && _selected.Descriptor.Access == BooruAccountAccess.Required ? T("requiredMissing")
            : _current is { } status ? StatusText(status) : T("checking");
        _result.Text = _selected is { } current && _tests.TryGetValue(current.Scope.Slot, out var test)
            ? T("testAt", test.When.LocalDateTime, TestText(test.Result)) : null;
        _result.IsVisible = _result.Text is not null;
    }

    private static string StatusText(BooruAccountStatus status)
    {
        string text = status.State == BooruAccountState.Ready
            ? T(status.Grants switch
            {
                BooruAccountGrant.Foreground => "foregroundOn",
                BooruAccountGrant.Watcher => "watcherOn",
                _ => "bothOn"
            }) : StateText(status.State);
        return status.DeletionPending ? text + Environment.NewLine + T("deletionPending") : text;
    }

    private static string StateKey(BooruAccountState state) => state switch
    {
        BooruAccountState.Anonymous => "anonymous",
        BooruAccountState.Saved => "saved",
        BooruAccountState.ConfirmationRequired => "reenter",
        BooruAccountState.StoreLocked => "locked",
        BooruAccountState.StoreUnavailable or BooruAccountState.StoreDisabled => "storeUnavailable",
        _ => "unavailable"
    };

    private static string StateText(BooruAccountState state) => T(StateKey(state));

    private static string TestText(BooruAccountTestResult test) => test.State switch
    {
        BooruAccountTestState.Verified => T("verified"),
        BooruAccountTestState.Reachable => T("reachable"),
        BooruAccountTestState.Rejected => T("rejected"),
        BooruAccountTestState.Throttled => T("throttled", test.RetryAt?.LocalDateTime),
        BooruAccountTestState.Unavailable => T("unavailable"),
        _ => T("testFailed")
    };

    private static string FieldLabel(BooruAccountField field)
    {
        if (field.Translations?.TryGetValue(Texts.Language, out string? translated) == true) return translated;
        return (field.Kind, field.Label) switch
        {
            (BooruAccountFieldKind.LoginName, "Username") => T("username"),
            (BooruAccountFieldKind.ApiKey, "API key") => T("apiKey"),
            (BooruAccountFieldKind.UserId, "User ID") => T("userId"),
            _ => field.Label
        };
    }

    private void ClearInputs()
    {
        foreach (var controls in _inputs.Values) controls.Input.Text = null;
    }

    internal void ResetDraft()
    {
        if (_closed || _busy || _testing) return;
        ClearInputs();
        if (_feedbackKey is "invalidFields") SetFeedback(null);
    }

    private static TextBlock Paragraph() => new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-body-text" } };

    private static string T(string key, params object?[] values) => Texts.T("booru.accounts." + key, values);

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        ClearInputs();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private sealed record SourceChoice(BooruAccountManagement Entry)
    {
        public override string ToString() => Entry.Source.Name + " · " + new Uri(Entry.Scope.Origin).IdnHost;
    }
}
