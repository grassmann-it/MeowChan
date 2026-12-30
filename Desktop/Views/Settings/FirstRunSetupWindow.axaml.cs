using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>Only the explicit accept action may submit a completion. Browse/Check/Later/X never do.
/// Enter inside one of the three inputs is the keyboard form of the Accept button; Escape is the keyboard form of Later.</summary>
internal partial class FirstRunSetupWindow : Window
{
    // Both footer actions carry an icon before the label. The L step's 480 dip minimum is
    // narrower than the pair in German, French, Polish, Portuguese and Russian, so the
    // WrapPanel used to move the primary action onto a second row and shift the footer.
    // This dialog's own minimum keeps both actions on one line in every bundled language;
    // it stays below the width at which the wrapped destination error would lose its
    // second line. The preferred 760 x 640 opening size is unchanged.
    internal const double FooterActionsMinimumWidth = 576;
    private readonly Config _baseline;
    // Keep the numeric draft's culture for this dialog's lifetime: relabeling
    // must not reinterpret a pending decimal or rewrite text under the caret.
    private readonly CultureInfo _inputCulture;
    private readonly Func<FirstRunSetupValues, Task<FirstRunSetupCommitResult>> _accept;
    private readonly DownloadDestinationValidator _validator;
    private CancellationTokenSource? _checkWait;
    private Task<FirstRunSetupCommitResult>? _commitTask;
    private FirstRunSetupRunResult _result = new(FirstRunSetupOutcome.Deferred);
    private bool _initializing = true, _closed, _busy, _committing, _accepting;
    private readonly FirstRunSetupDraftState _draft;
    private long _revision => _draft.Revision;
    private bool _hasAction;
    internal long DraftRevision => _revision;
    private DownloadDestinationStatus? _checkStatus;
    // Retain host-owned message identities, never infer them from rendered text
    // or another operation's status. Draft values and activation warnings are raw.
    private string? _errorKey;
    private string? _pathErrorKey;
    internal bool IsWorking => _busy;
    internal bool IsCommitting => _committing;

    // Designer only: no host, IO or automatic save/probe is constructed here.
    public FirstRunSetupWindow() : this(new Config(), _ => Task.FromResult(new FirstRunSetupCommitResult(false))) { }

    internal FirstRunSetupWindow(Config baseline, Func<FirstRunSetupValues, Task<FirstRunSetupCommitResult>> accept,
        DownloadDestinationValidator? validator = null,
        IReadOnlyList<BundledSourceInfo>? bundledSources = null,
        Func<Window, Task>? openContentSettings = null)
    {
        InitializeComponent();
        SetupEmptyState.IsCompact = true;
        DialogFooter.Fill(DialogFrameFooter, SetupAcceptButton, [SetupLaterButton], SetupStatus);
        CommandBindings.ShowIconBeforeText(SetupBrowseButton, "folder");
        CommandBindings.ShowIconBeforeText(SetupCheckButton, "check");
        CommandBindings.ShowIconBeforeText(SetupCancelCheckButton, "x-circle", wrapLabel: true);
        CommandBindings.ShowIconBeforeText(SetupLaterButton, "skip-forward", wrapLabel: true);
        CommandBindings.ShowIconBeforeText(SetupAcceptButton, "check", wrapLabel: true);
        WindowChrome.Apply(this);
        DialogSize size = bundledSources is { Count: > 0 } ? DialogSize.XL : DialogSize.L;
        MeowChan.Desktop.Controls.DialogWindow.Configure(this, size, modal: true, maximize: false);
        MinWidth = Math.Max(MinWidth, FooterActionsMinimumWidth);
        AppCaption.OmitMaximizeButton = true;
        AppCaption.Kind = MeowChan.Desktop.Controls.DialogWindow.KindFor(modal: true);
        AppCaption.Attach(this);
        ThemeLogo.Follow(this);
        _baseline = baseline.Clone();
        _inputCulture = Texts.Culture;
        _accept = accept;
        _validator = validator ?? DownloadDestinationValidator.Shared;
        SetupFolderInput.Text = baseline.DownloadPath;
        SetupBandwidthInput.Text = ((decimal)baseline.BandwidthLimiter / Config.BytesPerMiB).ToString(_inputCulture);
        SetupParallelInput.Text = baseline.MaxParallelDownloads.ToString(_inputCulture);
        _draft = new(ReadRawDraft());
        InitializeSourceStep(bundledSources, openContentSettings);
        _initializing = false;
        RefreshLabels();
        RefreshPreview();
        Texts.Changed += OnLanguageChanged;
        DownloadDestinationValidator.Shared.CleanupFailed += OnCleanupFailure;
        Opened += (_, _) => { if (!_closed && !_hasAction) SetupFolderInput.Focus(); };
        KeyDown += OnWindowKeyDown;
        // Escape cancels a running destination check first (MD1); when idle it is the keyboard form of Later and never commits, and it is ignored while an admitted write runs.
        MeowChan.Desktop.Controls.DialogEscape.Attach(this,
            tryCancelLocal: () =>
            {
                // A cancelled check stays registered until CheckAsync unwinds; Escape must not close the dialog in that window.
                if (_checkWait is { } wait)
                {
                    if (!wait.IsCancellationRequested) wait.Cancel();
                    return true;
                }
                return false;
            },
            isBusy: () => _committing,
            close: () => { if (!_closed) Close(); });
    }

    // Escape never commits and is ignored while an admitted write runs; Enter in an input accepts only when idle.
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || _closed) return;
        if (e.Key == Key.Enter && e.Source is TextBox && !_busy && !_accepting
            && _result.Outcome != FirstRunSetupOutcome.Completed) { e.Handled = true; OnAcceptClick(this, new RoutedEventArgs()); }
    }

    internal async Task<FirstRunSetupRunResult> ShowAsync(Window owner)
    {
        await ShowDialog(owner);
        // Owner/application shutdown can close the UI during an admitted atomic
        // commit. Reconcile its result; closing is not proof that a write was cancelled.
        if (_commitTask != null)
        {
            try
            {
                FirstRunSetupCommitResult completion = await _commitTask;
                if (completion.Persisted) return new(FirstRunSetupOutcome.Completed, completion.ActivationWarning);
            }
            catch { /* no completion confirmation; don't invent success */ }
        }
        return _result;
    }

    private FirstRunSetupRawDraft ReadRawDraft()
        => new(SetupFolderInput.Text, SetupBandwidthInput.Text, SetupParallelInput.Text);

    // Avalonia TextChanged can be delivered after an immediate routed Accept/Check.
    // Current raw text, not notification count/order, is the draft authority. All
    // three fields are captured together; duplicate deferred events have no effects.
    private FirstRunSetupRawDraft SynchronizeDraft()
    {
        if (_initializing || _closed) return _draft.Current;
        long folderRevision = _draft.FolderRevision;
        if (_draft.Synchronize(ReadRawDraft()))
        {
            if (folderRevision != _draft.FolderRevision || (_accepting && _checkWait != null))
            {
                _checkWait?.Cancel();
                _checkStatus = null;
                SetupPathError.IsVisible = false;
                RefreshFolderStatus();
            }
            SetupLimitsError.IsVisible = SetupError.IsVisible = false;
            RefreshPreview();
        }
        return _draft.Current;
    }

    private void OnDraftChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_initializing && !_closed) SynchronizeDraft();
    }

    private void RefreshPreview()
    {
        DownloadDestinationResult syntax = DownloadDestinationValidator.Normalize(_draft.Current.Folder, _baseline.DownloadPathBaseDirectory);
        SetupNormalizedPath.Text = syntax.NormalizedPath == null ? Texts.T("setup.folderPreviewInvalid")
            : Texts.T("setup.folderPreview", syntax.NormalizedPath);
        RefreshParallelLimitPreview();
        // A-FR: the compact welcome band is the empty state of the path draft. It yields as
        // soon as a path text exists, so the empty path keeps exactly one focusable entry to
        // fill it (the auto-focused input) beside the named Browse and Check actions.
        SetupEmptyState.IsVisible = string.IsNullOrWhiteSpace(_draft.Current.Folder);
    }

    private void RefreshParallelLimitPreview()
    {
        SetupEffectiveParallelLimit.Text = FormatParallelLimitHint(SetupParallelInput.Text,
            _baseline.ParallelDownloadsSafetyLimit, _inputCulture);
        AutomationProperties.SetHelpText(SetupParallelInput, Texts.T("setup.positiveLimits") + " "
            + SetupEffectiveParallelLimit.Text + " " + Texts.T("setup.parallelSafetyHint"));
    }

    internal static string FormatParallelLimitHint(string? parallel, int safetyLimit, IFormatProvider inputCulture) =>
        FormatParallelLimitPreview(parallel, safetyLimit, inputCulture) + " "
        + Texts.T("setup.parallelRange", Config.MaxParallelDownloadsDefault, Config.MaxParallelDownloadsMinimum, Config.MaxParallelDownloadsMaximum);

    // Presentation only: share the accept parser's parallel-number rules without
    // depending on a valid bandwidth/path draft or changing either raw input.
    internal static string FormatParallelLimitPreview(string? parallel, int safetyLimit, IFormatProvider inputCulture)
    {
        if (!FirstRunSetupCoordinator.TryParseLimits("1", parallel, inputCulture, out _, out int requested))
            return Texts.T("setup.parallelEffectiveInvalid", safetyLimit);
        return Texts.Count("setup.parallelEffective", Math.Min(requested, safetyLimit), Math.Min(requested, safetyLimit), requested, safetyLimit);
    }

    private void RefreshLabels()
    {
        Title = Texts.T("setup.title");
        SetupIntroduction.Text = Texts.T("setup.intro");
        SetupEmptyState.Title = Texts.T("emptyState.welcome.title");
        SetupEmptyDescription.Text = Texts.T("emptyState.welcome.description");
        SetupEmptyState.RefreshAutomation();
        SetupFolderLabel.Text = Texts.T("settings.downloadPath");
        SetupBandwidthLabel.Text = Texts.T("setup.bandwidth");
        SetupBandwidthHint.Text = Texts.T("settings.bandwidthHint", Config.BandwidthLimiterDefaultMiB, Config.BandwidthLimiterMinimumMiB, Config.BandwidthLimiterMaximumMiB);
        SetupDetails.Header = Texts.T("action.details");
        SetupParallelLabel.Text = Texts.T("setup.parallelRequested");
        SetupParallelSafetyHint.Text = Texts.T("setup.parallelSafetyHint");
        SetActionLabel(SetupBrowseButton, "settings.browse");
        SetActionLabel(SetupCheckButton, "destination.check");
        SetActionLabel(SetupAcceptButton, "setup.accept");
        RefreshLaterLabel();
        SetActionLabel(SetupCancelCheckButton, "destination.cancel");
        SetupReserveHint.Text = Texts.T("setup.reserve", _baseline.MinimumFreeSpaceGiB);
        SetupScopeHint.Text = Texts.T("destination.scope");
        SetupProbePolicy.Text = Texts.T("setup.destinationPolicy", Texts.T("setup.accept"), Texts.T("setup.later"));
        RefreshCommitStatus();
        RefreshFolderStatus();
        if (SetupLimitsError.IsVisible) SetupLimitsError.Text = Texts.T("setup.positiveLimits");
        if (SetupPathError.IsVisible && _pathErrorKey != null) SetupPathError.Text = Texts.T(_pathErrorKey);
        if (SetupError.IsVisible && _errorKey != null) SetupError.Text = Texts.T(_errorKey);
        AutomationProperties.SetName(SetupFolderInput, SetupFolderLabel.Text);
        AutomationProperties.SetName(SetupBandwidthInput, SetupBandwidthLabel.Text + " (MiB/s)");
        AutomationProperties.SetName(SetupParallelInput, SetupParallelLabel.Text);
        AutomationProperties.SetHelpText(SetupFolderInput, SetupProbePolicy.Text);
        AutomationProperties.SetHelpText(SetupBandwidthInput, SetupBandwidthHint.Text);
        RefreshSourceStepLabels();
        RefreshCleanupWarning();
    }

    private static void SetActionLabel(Button button, string key)
    {
        string label = Texts.T(key);
        button.Content = label;
        AutomationProperties.SetName(button, label);
    }

    private void RefreshLaterLabel()
    {
        bool completed = _result.Outcome == FirstRunSetupOutcome.Completed;
        SetActionLabel(SetupLaterButton, completed ? "setup.close" : "setup.later");
        if (completed && IconButtons.KeyOf(SetupLaterButton) != "x")
            CommandBindings.ShowIconBeforeText(SetupLaterButton, "x", wrapLabel: true);
    }

    private void RefreshFolderStatus() => SetupFolderStatus.Text = _checkWait is { IsCancellationRequested: false }
        ? Texts.T("setup.checking")
        : _checkStatus is { } status ? Texts.T("destination." + status) : Texts.T("setup.folderHint");

    private void RefreshCommitStatus() => SetupStatus.Text = _result.Outcome == FirstRunSetupOutcome.Completed
        ? Texts.T("setup.savedWithWarning", _result.Message)
        : _committing ? Texts.T("setup.saving") : string.Empty;

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_closed) return;
        RefreshLabels();
        RefreshPreview(); // labels only; preserve every raw draft
    });
    private void OnCleanupFailure() => Dispatcher.UIThread.Post(() => { if (!_closed) RefreshCleanupWarning(); });
    private void RefreshCleanupWarning() => SetupCleanupWarning.Text = DownloadDestinationValidator.Shared.HasCleanupFailure
        ? Texts.T("destination.cleanupWarning", DownloadDestinationValidator.Shared.LastCleanupFailurePath ?? Texts.T("destination.unknownProbe")) : string.Empty;

    private void SetWorking(bool busy, bool checking = false)
    {
        _busy = busy;
        if (_closed) return;
        SetupFields.IsEnabled = !busy || checking;
        SetupBrowseButton.IsEnabled = SetupCheckButton.IsEnabled = SetupAcceptButton.IsEnabled = !busy;
        SetupLaterButton.IsEnabled = !_committing;
        SetupCancelCheckButton.IsVisible = checking;
        SetupCheckButton.IsVisible = !checking;
    }

    private bool TryReadDraft(FirstRunSetupRawDraft raw, out FirstRunSetupValues? values)
    {
        values = null;
        DownloadDestinationResult syntax = DownloadDestinationValidator.Normalize(raw.Folder, _baseline.DownloadPathBaseDirectory);
        if (syntax.NormalizedPath == null)
        {
            ReportInvalidFolder();
            return false;
        }
        if (!FirstRunSetupCoordinator.TryParseLimits(raw.Bandwidth, raw.Parallel,
            _inputCulture, out long rate, out int parallel))
        {
            SetupLimitsError.Text = Texts.T("setup.positiveLimits");
            SetupLimitsError.IsVisible = true;
            bool bandwidthValid = FirstRunSetupCoordinator.TryParseBandwidth(raw.Bandwidth, _inputCulture, out _);
            Reveal(bandwidthValid ? SetupParallelInput : SetupBandwidthInput);
            return false;
        }
        values = new(syntax.NormalizedPath, rate, parallel);
        return true;
    }

    private void ReportInvalidFolder()
    {
        ShowPathError("settings.pathInvalid");
        Reveal(SetupFolderInput);
    }

    private void Reveal(Control input)
    {
        long revision = _revision;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            SynchronizeDraft();
            if (revision != _revision) return;
            input.BringIntoView(); input.Focus();
        }, DispatcherPriority.Loaded);
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        _hasAction = true;
        FirstRunSetupRawDraft raw = SynchronizeDraft();
        long revision = _revision;
        SetupError.IsVisible = false;
        SetWorking(true);
        try
        {
            LocalFolderPickResult result = await LocalFolderPicker.PickAsync(StorageProvider, Texts.T("settings.pickerTitle"),
                DownloadDestinationValidator.Normalize(raw.Folder, _baseline.DownloadPathBaseDirectory).NormalizedPath);
            if (_closed) return;
            SynchronizeDraft();
            if (revision != _revision) return;
            switch (result.Status)
            {
                case LocalFolderPickStatus.Selected:
                    SetupFolderInput.Text = result.Path;
                    SynchronizeDraft();
                    break;
                case LocalFolderPickStatus.Unavailable: ShowError("settings.pickerUnavailable"); break;
                case LocalFolderPickStatus.NonLocal: ShowError("settings.pickerLocalOnly"); break;
                case LocalFolderPickStatus.Failed: ShowError("setup.pickerFailed"); break;
            }
        }
        finally { SetWorking(false); }
    }

    private async Task<DownloadDestinationResult?> CheckAsync(string path, bool createSuggestedFolder = false)
    {
        long folderRevision = _draft.FolderRevision;
        long revision = _revision;
        bool fromCheckButton = SetupCheckButton.IsFocused;
        using var wait = new CancellationTokenSource();
        _checkWait = wait;
        _checkStatus = null;
        SetupPathError.IsVisible = false;
        SetWorking(true, checking: true);
        RefreshFolderStatus();
        if (fromCheckButton) SetupCancelCheckButton.Focus(NavigationMethod.Tab);
        SetupCancelCheckButton.BringIntoView();
        try
        {
            long reserve = checked((long)_baseline.MinimumFreeSpaceGiB * (1L << 30));
            TimeSpan timeout = TimeSpan.FromSeconds(5);
            string baseDirectory = _baseline.DownloadPathBaseDirectory;
            DownloadDestinationResult result = createSuggestedFolder
                ? await _validator.CheckOrCreateSuggestedFolderAsync(path, baseDirectory, reserve, timeout, wait.Token)
                : await _validator.CheckAsync(path, baseDirectory, reserve, timeout, wait.Token);
            if (_closed) return null;
            SynchronizeDraft();
            if (folderRevision != _draft.FolderRevision || (_accepting && revision != _revision)) return null;
            if (wait.IsCancellationRequested) result = new(DownloadDestinationStatus.Cancelled, path);
            _checkStatus = result.Status;
            if (!result.CanApply)
            {
                ShowPathError("destination." + result.Status);
                // A cancelled check is the user's own choice: the focus goes back to the Check button (finally), not into the field.
                if (result.Status != DownloadDestinationStatus.Cancelled) Reveal(SetupFolderInput);
            }
            return result;
        }
        finally
        {
            _checkWait = null;
            bool restoreFocus = !_closed && SetupCancelCheckButton.IsFocused;
            SetWorking(_accepting);
            if (!_closed)
            {
                RefreshFolderStatus();
                if (restoreFocus && !_accepting) SetupCheckButton.Focus(NavigationMethod.Tab);
            }
        }
    }

    private async void OnCheckClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        _hasAction = true;
        FirstRunSetupRawDraft raw = SynchronizeDraft();
        DownloadDestinationResult syntax = DownloadDestinationValidator.Normalize(raw.Folder, _baseline.DownloadPathBaseDirectory);
        if (syntax.NormalizedPath is { } path) await CheckAsync(path);
        else ReportInvalidFolder();
    }

    private async void OnAcceptClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _accepting || _closed || _result.Outcome == FirstRunSetupOutcome.Completed) return;
        _hasAction = true;
        FirstRunSetupRawDraft raw = SynchronizeDraft();
        ClearActionErrors();
        if (!TryReadDraft(raw, out FirstRunSetupValues? values)) return;
        _accepting = true;
        long revision = _revision;
        bool focusLater = false;
        try
        {
            bool suggested = string.Equals(values!.DownloadPath, Config.GetDefaultDownloadPath(),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            DownloadDestinationResult? check = await CheckAsync(values.DownloadPath, createSuggestedFolder: suggested);
            if (check?.CanApply != true || _closed) return;
            SynchronizeDraft();
            if (revision != _revision) return;
            _committing = true;
            SetWorking(true);
            RefreshCommitStatus();
            values = values! with { VerifiedRoot = check.VerifiedRoot };
            if (CaptureSourceChoices() is { Count: > 0 } sourceChoices)
                values = values with { SourceChoices = sourceChoices };
            _commitTask = _accept(values);
            FirstRunSetupCommitResult completion = await _commitTask;
            if (!completion.Persisted)
            {
                if (!_closed) ShowError("setup.saveUnconfirmed");
                return;
            }
            _result = new(FirstRunSetupOutcome.Completed, completion.ActivationWarning);
            _committing = false;
            if (_closed) return;
            if (completion.ActivationWarning == null) Close();
            else
            {
                // The atomic snapshot is already durable. Do NOT offer Accept/retry.
                SetupAcceptButton.IsVisible = false;
                SetupFields.IsVisible = false;
                RefreshLaterLabel();
                focusLater = true;
            }
        }
        catch (Exception) { if (!_closed) ShowError("setup.saveUnconfirmed"); }
        finally
        {
            _accepting = false;
            _committing = false;
            SetWorking(false);
            if (!_closed)
            {
                RefreshCommitStatus();
                if (focusLater) SetupLaterButton.Focus(NavigationMethod.Tab);
            }
        }
    }

    private void ClearActionErrors() => SetupError.IsVisible = SetupLimitsError.IsVisible = false;
    private void ShowPathError(string key)
    {
        _pathErrorKey = key;
        SetupPathError.Text = Texts.T(key);
        SetupPathError.IsVisible = true;
    }
    private void ShowError(string key)
    {
        _errorKey = key;
        SetupError.Text = Texts.T(key);
        SetupError.IsVisible = true;
        SetupError.BringIntoView();
    }
    private void OnCancelCheckClick(object? sender, RoutedEventArgs e) => _checkWait?.Cancel();
    private void OnLaterClick(object? sender, RoutedEventArgs e) { if (!_committing) Close(); }
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_committing && e.CloseReason == WindowCloseReason.WindowClosing) e.Cancel = true;
    }
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _checkWait?.Cancel(); // ends the caller wait, not physical IO or an admitted commit
        Texts.Changed -= OnLanguageChanged;
        KeyDown -= OnWindowKeyDown;
        DownloadDestinationValidator.Shared.CleanupFailed -= OnCleanupFailure;
        base.OnClosed(e);
    }
}

/// <summary>Exact raw snapshots; no parsing, normalization, controls or filesystem work.</summary>
internal readonly record struct FirstRunSetupRawDraft(string? Folder, string? Bandwidth, string? Parallel);

internal sealed class FirstRunSetupDraftState(FirstRunSetupRawDraft initial)
{
    internal FirstRunSetupRawDraft Current { get; private set; } = initial;
    internal long Revision { get; private set; }
    internal long FolderRevision { get; private set; }

    internal bool Synchronize(FirstRunSetupRawDraft current)
    {
        if (Current == current) return false;
        if (Current.Folder != current.Folder) FolderRevision++;
        Current = current;
        Revision++;
        return true;
    }
}
