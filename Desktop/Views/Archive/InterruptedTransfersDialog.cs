using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Archive;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>
/// Shown during startup when native imports or merges stopped before their commit (crash, power loss,
/// full disk). Nothing of them was published. Discarding opens a separate confirmation section naming
/// count and size with focus on Cancel; Keep, Escape or closing leaves everything as it is, and
/// startup then stops with the recovery error.
/// </summary>
internal sealed class InterruptedTransfersDialog : Window
{
    private readonly IReadOnlyList<InterruptedNativeMediaOperation> _operations;
    private readonly TextBlock _explanation = new() { Name = "InterruptedTransfersExplanation", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Border _confirmPanel = new() { Name = "InterruptedTransfersConfirmPanel", Classes = { "workspace-section" }, IsVisible = false };
    private readonly TextBlock _confirmText = new() { Name = "InterruptedTransfersConfirmText", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _cancelConfirm = new() { Name = "InterruptedTransfersCancelConfirm", Classes = { "stretch-action" } };
    private readonly Button _confirmDiscard = new() { Name = "InterruptedTransfersConfirmDiscard", Classes = { "danger", "stretch-action" } };
    private readonly StackPanel _rows = new() { Name = "InterruptedTransfersRows", Spacing = WorkspaceMetrics.Space8 };
    private readonly Button _discard = new() { Name = "InterruptedTransfersDiscard" };
    private readonly Button _keep = new() { Name = "InterruptedTransfersKeep" };
    private readonly TaskCompletionSource<bool> _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _confirming;
    private bool _closed;

    internal InterruptedTransfersDialog(IReadOnlyList<InterruptedNativeMediaOperation> operations)
    {
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        Name = "InterruptedTransfersDialog";
        // Modals plan MD2: a modal form-step dialog; the title stands in the title bar only.
        DialogWindow.Configure(this, DialogSize.M, modal: true, maximize: false);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        DialogSections.Subtitle(_explanation);
        // One loud thing: Discard is the destructive action (danger); Keep is the safe way out in the primary slot and stays neutral.
        _discard.Classes.Add("danger");
        AutomationProperties.SetLiveSetting(_confirmText, AutomationLiveSetting.Polite);
        _discard.Click += (_, _) => OnDiscard();
        _cancelConfirm.Click += (_, _) => OnCancelConfirm();
        _confirmDiscard.Click += (_, _) => OnConfirmDiscard();
        _keep.Click += (_, _) => Close();
        // Separate confirmation section in the body, away from the footer's Discard button: a double-click
        // or double-Enter at Discard never confirms, and focus lands on Cancel first.
        EqualWidthWrapPanel confirmActions = new() { MinColumns = 2, Children = { _cancelConfirm, _confirmDiscard } };
        _confirmPanel.Child = new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { _confirmText, confirmActions } };
        StackPanel body = new() { Spacing = WorkspaceMetrics.Space12, Children = { _confirmPanel, _rows } };
        DialogWindow.Frame(this, DialogFrame.Build(_explanation, DialogFrame.Body(body),
            DialogFooter.Build(_keep, new Control[] { _discard })), modal: true);
        Opened += (_, _) => _keep.Focus();
        Closed += (_, _) => { _closed = true; Texts.Changed -= OnLanguageChanged; _decision.TrySetResult(false); };
        // Escape first withdraws the separate confirmation, then closes like Keep.
        DialogEscape.Attach(this, () =>
        {
            if (!_confirming) return false;
            OnCancelConfirm();
            return true;
        });
        Texts.Changed += OnLanguageChanged;
        Render();
        RenderStep();
    }

    /// <summary>True only after confirming via the separate confirmation button; false for Keep, Escape or closing.</summary>
    internal Task<bool> Decision => _decision.Task;

    private void OnLanguageChanged(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (!_closed) Render();
    });

    private void OnDiscard()
    {
        if (_confirming) return;
        _confirming = true;
        RenderStep();
        _cancelConfirm.Focus();
    }

    private void OnCancelConfirm()
    {
        if (!_confirming) return;
        _confirming = false;
        RenderStep();
        _keep.Focus();
    }

    private void OnConfirmDiscard()
    {
        if (!_confirming) return;
        _decision.TrySetResult(true);
        Close();
    }

    private void Render()
    {
        Title = Texts.T("transfer.interrupted.title");
        _explanation.Text = Texts.T("transfer.interrupted.explanation");
        RenderQuestion();
        _discard.Content = Texts.T("transfer.interrupted.discard");
        _keep.Content = Texts.T("transfer.interrupted.keep");
        _cancelConfirm.Content = Texts.T("action.cancel");
        _confirmDiscard.Content = Texts.T("transfer.interrupted.confirmDiscard");
        // Accessible names follow the visible button words; the polite confirmation text keeps its own text.
        AutomationProperties.SetName(_discard, (string)_discard.Content);
        AutomationProperties.SetName(_keep, (string)_keep.Content);
        AutomationProperties.SetName(_cancelConfirm, (string)_cancelConfirm.Content);
        AutomationProperties.SetName(_confirmDiscard, (string)_confirmDiscard.Content);
        AutomationProperties.SetName(_rows, Texts.T("transfer.interrupted.list"));
        _rows.Children.Clear();
        foreach (InterruptedNativeMediaOperation operation in _operations)
        {
            string resource = operation.Resource.Source + "/" + operation.Resource.Board + "/" + operation.Resource.Thread;
            string at = TimestampText.Detail(operation.ImportedAtUtc);
            TextBlock row = new()
            {
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Text = Texts.T(operation.Merge ? "transfer.interrupted.row.mergeWithSize" : "transfer.interrupted.row.importWithSize",
                     resource, at, SizeText.Format(operation.CandidateBytes))
            };
            // Each entry is named by its own line (what, where, when, how much), never by the list.
            AutomationProperties.SetName(row, row.Text);
            _rows.Children.Add(DialogSections.Section(null, row));
        }
    }

    private void RenderStep()
    {
        _discard.IsEnabled = _discard.IsVisible = !_confirming;
        _rows.IsVisible = !_confirming;
        _confirmPanel.IsVisible = _confirming;
        _cancelConfirm.IsEnabled = _confirmDiscard.IsEnabled = _confirming;
        RenderQuestion();
    }

    private void RenderQuestion() => _confirmText.Text = _confirming
        ? Texts.T("transfer.interrupted.confirmWithSize",
            _operations.Count, SizeText.Format(_operations.Sum(operation => operation.CandidateBytes)))
        : string.Empty;
}
